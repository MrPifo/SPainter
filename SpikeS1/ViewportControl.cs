using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;

namespace SpikeS1;

public class ViewportControl : Control
{
    CompositionSurfaceVisual? _visual;
    Compositor? _compositor;
    CompositionDrawingSurface? _surface;
    ICompositionGpuInterop? _interop;
    GpuBridge? _gpu;
    readonly List<SharedImage> _pending = [];
    readonly Action _update;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly Stopwatch _statWindow = Stopwatch.StartNew();
    bool _queued, _ready;
    string _info = "";
    int _frames, _created;
    double _cpuMs, _cpuMax, _acquireMs;
    public bool CopyMode { get; set; } = Environment.GetEnvironmentVariable("S1_COPY") == "1";
    public bool Continuous { get; set; } = true;
    public bool HeavyLoad { get; set; }
    public event Action<string>? StatsChanged;

    public ViewportControl() => _update = UpdateFrame;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _ = Initialize();
    }

    protected override void OnDetachedFromLogicalTree(LogicalTreeAttachmentEventArgs e)
    {
        _ready = false;
        var images = _pending.ToList();
        _pending.Clear();
        _ = Teardown(images, _surface, _gpu);
        _surface = null; _gpu = null;
        base.OnDetachedFromLogicalTree(e);
    }

    static async Task Teardown(List<SharedImage> images, CompositionDrawingSurface? surface, GpuBridge? gpu)
    {
        var sw = Stopwatch.StartNew();
        foreach (var img in images) await img.DisposeAsync();
        surface?.Dispose();
        gpu?.Dispose();
        Program.Log?.WriteLine($"Teardown done in {sw.Elapsed.TotalMilliseconds:0.0} ms");
    }

    async Task Initialize()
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
            if (_interop == null) { Report("No GPU interop for this backend"); return; }
            var luid = _interop.DeviceLuid;
            _gpu = new GpuBridge(luid);
            _info = $"Image types: {string.Join(", ", _interop.SupportedImageHandleTypes)}\n" +
                    $"Semaphore types: {string.Join(", ", _interop.SupportedSemaphoreTypes)}\n" +
                    $"Sync NtHandle: {_interop.GetSynchronizationCapabilities(KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureNtHandle)}\n" +
                    $"Avalonia LUID: {(luid == null ? "null" : Convert.ToHexString(luid))}\n" +
                    $"D3D12 adapter: {_gpu.AdapterName} (LUID match: {_gpu.LuidMatched})";
            Report("");
            _ready = true;
            QueueNextFrame();
        }
        catch (Exception ex) { Report(ex.ToString()); }
    }

    void UpdateFrame()
    {
        _queued = false;
        if (!_ready || _gpu == null) return;
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;
        _visual!.Size = new Vector(Bounds.Width, Bounds.Height);
        var size = PixelSize.FromSize(Bounds.Size, top.RenderScaling);
        if (size.Width < 1 || size.Height < 1) return;
        var sw = Stopwatch.StartNew();
        try
        {
            var img = NextImage(size);
            var a = Stopwatch.StartNew();
            img.BeginDraw();
            _acquireMs += a.Elapsed.TotalMilliseconds;
            img.Draw(_clock.Elapsed.TotalSeconds, HeavyLoad);
            img.Present();
            _pending.Add(img);
        }
        catch (Exception ex) { _ready = false; Report(ex.ToString()); return; }
        var ms = sw.Elapsed.TotalMilliseconds;
        _cpuMs += ms; _cpuMax = Math.Max(_cpuMax, ms); _frames++;
        if (_statWindow.ElapsedMilliseconds >= 500)
        {
            var s = _statWindow.Elapsed.TotalSeconds;
            Report($"Mode: {(CopyMode ? "B copy" : "Zero-copy")}  Size: {size.Width}x{size.Height} @ {top.RenderScaling:0.##}x\n" +
                   $"FPS: {_frames / s:0.0}  CPU/frame: {_cpuMs / _frames:0.000} ms (max {_cpuMax:0.000})  AcquireSync: {_acquireMs / _frames:0.000} ms\n" +
                   $"Images in ring: {_pending.Count}  Created total: {_created}");
            _frames = 0; _cpuMs = 0; _cpuMax = 0; _acquireMs = 0; _statWindow.Restart();
        }
        if (Continuous) QueueNextFrame();
    }

    /// <summary>Ring logic like Avalonia's internal SwapchainBase: reuse only images whose last present finished.</summary>
    SharedImage NextImage(PixelSize size)
    {
        SharedImage? first = null;
        var multiple = false;
        for (var i = _pending.Count - 1; i >= 0; i--)
        {
            var img = _pending[i];
            var done = img.LastPresent == null || img.LastPresent.Status == TaskStatus.RanToCompletion;
            var broken = img.LastPresent?.IsFaulted == true;
            var matches = img.Size == size && img.CopyMode == CopyMode;
            if (broken || (!matches && done)) { _ = img.DisposeAsync(); _pending.RemoveAt(i); continue; }
            if (matches && done) { if (first == null) first = img; else multiple = true; }
        }
        if (multiple && first != null) { _pending.Remove(first); return first; }
        _created++;
        return new SharedImage(_gpu!, _interop!, _surface!, size, CopyMode);
    }

    void QueueNextFrame()
    {
        if (_ready && !_queued && _compositor != null) { _queued = true; _compositor.RequestCompositionUpdate(_update); }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty) QueueNextFrame();
    }

    int _traced;
    void T(string s) { if (_traced < 40) { _traced++; Program.Log?.WriteLine("T " + s); } }
    void Report(string stats) => StatsChanged?.Invoke(_info + (stats.Length > 0 ? "\n" + stats : ""));
}
