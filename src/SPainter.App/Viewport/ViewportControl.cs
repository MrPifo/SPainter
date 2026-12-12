using Avalonia.Threading;
using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Microsoft.Extensions.Logging;
using SPainter.App.Services;
using SPainter.Application;
using SPainter.Core.Commands;
using SPainter.Gpu;
using SPainter.Rendering;

namespace SPainter.App.Viewport;

/// <summary>
/// 3D viewport. D3D12 renders into D3D11 keyed-mutex textures that Avalonia's compositor imports (zero copy, Spike S1).
/// Renders only on demand: camera, document or settings change, resize, shader reload.
/// </summary>
public sealed partial class ViewportControl : Control
{
    public static readonly StyledProperty<EditorSession?> SessionProperty = AvaloniaProperty.Register<ViewportControl, EditorSession?>(nameof(Session));
    public EditorSession? Session { get => GetValue(SessionProperty); set => SetValue(SessionProperty, value); }
    public static readonly StyledProperty<bool> Is2DProperty = AvaloniaProperty.Register<ViewportControl, bool>(nameof(Is2D));
    /// <summary>2D UV view of the active texture set instead of the 3D scene.</summary>
    public bool Is2D { get => GetValue(Is2DProperty); set => SetValue(Is2DProperty, value); }

    readonly ILogger _log = AppServices.Log<ViewportControl>();
    readonly List<Slot> _slots = [];
    readonly Action _update;
    CompositionSurfaceVisual? _visual;
    Compositor? _compositor;
    CompositionDrawingSurface? _surface;
    ICompositionGpuInterop? _interop;
    GpuContext? _gpu;
    ViewportRenderer? _renderer;
    CommandRing? _ring;
    GpuTimer? _timer;
    bool _queued, _ready, _interacting;
    Point _lastPointer;
    PointerAction _action;
    // stats
    readonly Stopwatch _statClock = Stopwatch.StartNew();
    int _frames, _framesLast;
    double _cpuMs, _cpuLast;
    PixelSize _size;

    enum PointerAction { None, Orbit, Pan, Zoom }

    sealed class Slot(SharedImage image)
    {
        public SharedImage Image { get; } = image;
        public ICompositionImportedGpuImage? Imported;
        public Task? LastPresent;
        public bool Done => LastPresent == null || LastPresent.Status == TaskStatus.RanToCompletion;
    }

    public ViewportControl()
    {
        _update = UpdateFrame;
        ClipToBounds = true;
        Focusable = true;
    }

    /// <summary>The image is a composition child visual; a transparent fill makes the control hit-testable for mouse input.</summary>
    public override void Render(Avalonia.Media.DrawingContext context) => context.FillRectangle(Avalonia.Media.Brushes.Transparent, new Rect(Bounds.Size));

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty) RequestFrame();
        if (change.Property == SessionProperty)
        {
            if (change.OldValue is EditorSession o) { o.Bus.Changed -= OnDocumentChanged; o.SelectionChanged -= RequestFrame; }
            if (change.NewValue is EditorSession n) { n.Bus.Changed += OnDocumentChanged; n.SelectionChanged += RequestFrame; }
            RequestFrame();
        }
    }

    void OnDocumentChanged(ChangeSet set)
    {
        if (set.Changes.Any(c => c is MeshReplaced)) _frameModel = true;
        RequestFrame();
    }

    bool _frameModel;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _ = InitializeAsync();
    }

    protected override void OnDetachedFromLogicalTree(LogicalTreeAttachmentEventArgs e)
    {
        _ready = false;
        if (AppServices.Viewport == this) AppServices.Viewport = null;
        if (AppServices.UvView == this) AppServices.UvView = null;
        var slots = _slots.ToList();
        _slots.Clear();
        _ = TeardownAsync(slots, _surface, _renderer, _ring, _timer);
        _surface = null; _renderer = null; _ring = null; _timer = null;
        if (_gpu != null) _gpu.ResourcesChanged -= RequestFrame;
        base.OnDetachedFromLogicalTree(e);
    }

    async Task InitializeAsync()
    {
        try
        {
            var self = ElementComposition.GetElementVisual(this)!;
            _compositor = self.Compositor;
            _surface = _compositor.CreateDrawingSurface();
            _visual = _compositor.CreateSurfaceVisual();
            _visual.Size = new Vector(Bounds.Width, Bounds.Height);
            _visual.Surface = _surface;
            ElementComposition.SetElementChildVisual(this, _visual);
            _interop = await _compositor.TryGetCompositionGpuInterop();
            if (_interop == null || !_interop.SupportedImageHandleTypes.Contains(KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureNtHandle))
            {
                _log.LogError("Compositor does not support D3D11 NT-handle import. Viewport disabled.");
                return;
            }
            _gpu = AppServices.EnsureGpu(_interop.DeviceLuid);
            _gpu.ResourcesChanged += RequestFrame;
            _renderer = new ViewportRenderer(_gpu.Device, _gpu.Shaders, AppServices.Log<ViewportRenderer>()) { Settings = Settings };
            _ring = new CommandRing(_gpu.Device.Device, _gpu.Device.Queue);
            _timer = new GpuTimer(_gpu.Device.Device, _gpu.Device.Queue);
            _ready = true;
            if (!Is2D) AppServices.Viewport = this; else AppServices.UvView = this;
            _frameModel = !Session?.Project.Mesh.IsDefaultMesh ?? false;
            RequestFrame();
        }
        catch (Exception ex) { _log.LogError(ex, "Viewport init failed"); }
    }

    static async Task TeardownAsync(List<Slot> slots, CompositionDrawingSurface? surface, ViewportRenderer? renderer, CommandRing? ring, GpuTimer? timer)
    {
        foreach (var s in slots)
        {
            if (s.LastPresent != null) try { await s.LastPresent; } catch { }
            if (s.Imported != null) await s.Imported.DisposeAsync();
        }
        ring?.Dispose();
        foreach (var s in slots) { renderer?.ForgetTarget(s.Image.Resource); s.Image.Dispose(); }
        timer?.Dispose();
        renderer?.Dispose();
        surface?.Dispose();
    }

    public void RequestFrame()
    {
        // Shader hot reload and GPU events come from worker threads.
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(RequestFrame); return; }
        if (_ready && !_queued && _compositor != null) { _queued = true; _compositor.RequestCompositionUpdate(_update); }
    }

    /// <summary>Changes viewport settings (not undoable) and redraws.</summary>
    /// <summary>Look settings. Kept here so changes before the GPU is ready are not lost.</summary>
    public ViewportSettings Settings { get; } = new();

    public void Edit(Action<ViewportSettings> change)
    {
        change(Settings);
        RequestFrame();
    }

    void UpdateFrame()
    {
        _queued = false;
        if (!_ready || _gpu == null || _renderer == null || Session == null) return;
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;
        _visual!.Size = new Vector(Bounds.Width, Bounds.Height);
        var size = PixelSize.FromSize(Bounds.Size, top.RenderScaling);
        if (size.Width < 8 || size.Height < 8) return;
        _size = size;
        var sw = Stopwatch.StartNew();
        var cameraMoving = false;
        try
        {
            var slot = NextSlot(size);
            slot.Image.BeginWrite();
            _renderer.Environment = _gpu.Environment;
            _renderer.Draws = _gpu.BuildDraws(Session.Project);
            _renderer.Ground = Is2D ? null : _gpu.Ground(Settings);
            if (Is2D) Setup2D();
            if (_frameModel) { _frameModel = false; FrameModel(); }
            var now = _frameClock.Elapsed.TotalSeconds;
            cameraMoving = _renderer.Camera.Step((float)(now - _lastFrameTime));
            _lastFrameTime = now;
            var list = _ring!.Begin();
            _timer!.BeginFrame();
            using (_timer.Measure(list, "Frame")) _renderer.Record(list, slot.Image.Resource, size.Width, size.Height, _timer);
            _timer.Resolve(list);
            var fence = _ring.Submit();
            _timer.Submitted(fence);
            slot.Image.EndWrite(fence);
            slot.Imported ??= _interop!.ImportImage(new PlatformHandle(slot.Image.NtHandle, KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureNtHandle),
                new PlatformGraphicsExternalImageProperties { Width = size.Width, Height = size.Height, Format = PlatformGraphicsExternalImageFormat.R8G8B8A8UNorm });
            slot.LastPresent = _surface!.UpdateWithKeyedMutexAsync(slot.Imported, 1, 0);
            _slots.Add(slot);
        }
        catch (Exception ex)
        {
            _ready = false;
            _log.LogError(ex, "Viewport frame failed. Viewport stopped.");
            return;
        }
        _cpuMs += sw.Elapsed.TotalMilliseconds;
        _frames++;
        if (_interacting || cameraMoving) RequestFrame();
    }

    readonly Stopwatch _frameClock = Stopwatch.StartNew();
    double _lastFrameTime;

    /// <summary>Reuse an image whose last present finished (keep at least one other in flight), else create one. Like Avalonia's SwapchainBase.</summary>
    Slot NextSlot(PixelSize size)
    {
        Slot? first = null;
        var multiple = false;
        for (var i = _slots.Count - 1; i >= 0; i--)
        {
            var s = _slots[i];
            var matches = s.Image.Width == size.Width && s.Image.Height == size.Height;
            if (s.LastPresent?.IsFaulted == true || (!matches && s.Done))
            {
                _slots.RemoveAt(i);
                _ = DisposeSlotAsync(s);
                continue;
            }
            if (matches && s.Done) { if (first == null) first = s; else multiple = true; }
        }
        if (multiple && first != null) { _slots.Remove(first); return first; }
        return new Slot(_gpu!.Bridge.CreateImage(size.Width, size.Height));
    }

    async Task DisposeSlotAsync(Slot s)
    {
        if (s.Imported != null) await s.Imported.DisposeAsync();
        _gpu?.Device.Queue.Flush();
        _renderer?.ForgetTarget(s.Image.Resource);
        s.Image.Dispose();
    }

    public string PerfReport()
    {
        var secs = _statClock.Elapsed.TotalSeconds;
        if (secs >= 0.5)
        {
            _framesLast = (int)Math.Round(_frames / secs);
            _cpuLast = _frames > 0 ? _cpuMs / _frames : 0;
            _frames = 0; _cpuMs = 0; _statClock.Restart();
        }
        var sb = new StringBuilder();
        sb.AppendLine($"{_size.Width}x{_size.Height}  {_framesLast} fps (on demand)");
        sb.AppendLine($"CPU frame   {_cpuLast,6:0.00} ms");
        if (_timer != null) foreach (var (k, v) in _timer.Last) sb.AppendLine($"GPU {k,-15} {v,6:0.00} ms");
        if (_gpu != null)
        {
            using var a3 = _gpu.Device.Adapter.QueryInterface<Vortice.DXGI.IDXGIAdapter3>();
            var mem = a3.QueryVideoMemoryInfo(0, Vortice.DXGI.MemorySegmentGroup.Local);
            sb.AppendLine($"VRAM        {mem.CurrentUsage / 1048576.0,6:0} MB / {mem.Budget / 1048576.0:0}");
            sb.Append(_gpu.Device.AdapterName);
        }
        return sb.ToString();
    }

    // --- Input: orbit / pan / zoom ---

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (PaintPressed(e)) return;
        var p = e.GetCurrentPoint(this).Properties;
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var navLeft = p.IsLeftButtonPressed && (!PaintToolActive || alt);
        // Double-click: new pivot at the surface under the cursor (eased).
        if (navLeft && e.ClickCount == 2 && !Is2D && _renderer != null && _gpu != null)
        {
            if (PickAt(ToPixels(e.GetPosition(this))) is { Hit: true } hit) { _renderer.Camera.FocusOn(hit.Position); RequestFrame(); }
            return;
        }
        // Middle: orbit, Shift = pan, Ctrl = zoom (Blender style). In 2D the middle button pans.
        _action = p.IsMiddleButtonPressed ? (shift || Is2D ? PointerAction.Pan : ctrl ? PointerAction.Zoom : PointerAction.Orbit)
            : p.IsRightButtonPressed && alt ? PointerAction.Zoom
            : navLeft ? (shift ? PointerAction.Pan : PointerAction.Orbit) : PointerAction.None;
        if (_action == PointerAction.None) return;
        _lastPointer = e.GetPosition(this);
        e.Pointer.Capture(this);
        _interacting = true;
        RequestFrame();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        PaintMoved(e);
        if (_action == PointerAction.None || _renderer == null) return;
        var pos = e.GetPosition(this);
        var d = pos - _lastPointer;
        _lastPointer = pos;
        if (Is2D)
        {
            var hpx = (float)Bounds.Height;
            if (_action == PointerAction.Zoom) Settings.UvZoom = Math.Clamp(Settings.UvZoom * MathF.Exp((float)(d.X - d.Y) * 0.005f), 0.05f, 200);
            else Settings.UvPan -= new System.Numerics.Vector2((float)d.X, -(float)d.Y) / (hpx * Settings.UvZoom);
            return;
        }
        var cam = _renderer.Camera;
        switch (_action)
        {
            case PointerAction.Orbit: cam.Orbit((float)d.X * 0.008f, (float)d.Y * 0.008f); break;
            case PointerAction.Pan: cam.Pan((float)(d.X / Bounds.Height), (float)(d.Y / Bounds.Height)); break;
            case PointerAction.Zoom: cam.Zoom(MathF.Exp((float)(d.X - d.Y) * 0.005f)); break;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (PaintReleased(e)) return;
        _action = PointerAction.None;
        _interacting = false;
        e.Pointer.Capture(null);
        RequestFrame();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        BrushCursorMoved?.Invoke(null, 0);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Is2D)
        {
            // Zoom around the cursor.
            var px = ToPixels(e.GetPosition(this));
            var before = ScreenToUv(px);
            Settings.UvZoom = Math.Clamp(Settings.UvZoom * MathF.Pow(1.15f, (float)e.Delta.Y), 0.05f, 200);
            Settings.UvPan += before - ScreenToUv(px);
            RequestFrame();
            return;
        }
        _renderer?.Camera.Zoom(MathF.Pow(0.88f, (float)e.Delta.Y));
        RequestFrame();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (PaintKey(e)) { e.Handled = true; return; }
        if (Shortcuts.Matches("view.frame", e) && _renderer != null)
        {
            FrameModel();
            RequestFrame();
            e.Handled = true;
        }
    }

    public OrbitCamera? Camera => _renderer?.Camera;

    /// <summary>2D view: maps and wireframe of the active texture set.</summary>
    void Setup2D()
    {
        var set = Session!.ActiveTextureSet;
        var maps = _gpu!.Engine.Peek(set);
        _renderer!.UvMaps = maps?.Maps ?? MaterialMaps.Empty;
        _renderer.UvPosition = maps?.Position.Srv ?? MaterialMaps.None;
        var draws = _renderer.Draws.Where(d => d.Range.Material.Equals(set.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        // Dense meshes: the wireframe would hide the map.
        _renderer.UvDraws = draws.Sum(d => d.Range.IndexCount / 3) > 60000 ? [] : draws;
    }

    /// <summary>Viewport pixel to UV (v up) in the 2D view.</summary>
    System.Numerics.Vector2 ScreenToUv(System.Numerics.Vector2 px)
    {
        var w = (float)(Bounds.Width * Scale); var h = (float)(Bounds.Height * Scale);
        var s = new System.Numerics.Vector2(px.X / w * 2 - 1, 1 - px.Y / h * 2);
        return Settings.UvPan + s * new System.Numerics.Vector2(w / h, 1) * 0.5f / Settings.UvZoom;
    }

    /// <summary>Renders the current view into an offscreen image and returns it as PNG (MCP screenshots).</summary>
    public byte[]? RenderPng(int width, int height, bool uv = false)
    {
        if (!_ready || _gpu == null || _renderer == null || Session == null) return null;
        _renderer.Draws = _gpu.BuildDraws(Session.Project);
        _renderer.Environment = _gpu.Environment;
        _renderer.Ground = uv || Is2D ? null : _gpu.Ground(Settings);
        if (uv || Is2D) Setup2D();
        var rgba = _renderer.RenderToRgba(width, height);
        if (!Is2D) _renderer.UvMaps = null;
        using var ms = new MemoryStream();
        SPainter.Export.Encoders.WritePng(ms, rgba, width, height, 4, 1, System.IO.Compression.CompressionLevel.Fastest, 1);
        RequestFrame();
        return ms.ToArray();
    }

    /// <summary>Centers the camera on the model bounds.</summary>
    public void FrameModel()
    {
        if (_renderer == null || Session == null) return;
        if (Is2D) { Settings.UvPan = new(0.5f, 0.5f); Settings.UvZoom = 0.9f; return; }
        var (min, max) = Session.Project.Mesh.Model.Bounds();
        var radius = MathF.Max((max - min).Length() * 0.5f, 0.01f);
        _renderer.Camera.Target = (min + max) * 0.5f;
        _renderer.Camera.Distance = radius / MathF.Tan(_renderer.Camera.FovY * 0.5f) * 1.15f;
    }
}
