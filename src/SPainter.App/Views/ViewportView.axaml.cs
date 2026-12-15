using SPainter.Core.Config;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Threading;
using SPainter.App.Controls;
using SPainter.App.Services;
using SPainter.App.ViewModels;
using SPainter.App.Viewport;
using SPainter.Application.Library;
using SPainter.Engine;
using SPainter.Rendering;

namespace SPainter.App.Views;

public partial class ViewportView : UserControl
{
    readonly DispatcherTimer _perfTimer = new() { Interval = TimeSpan.FromMilliseconds(AppConfig.Behavior.App.StatsRefreshMs) };

    /// <summary>UV view: only the channel dropdown; environment and performance belong to the 3D side.</summary>
    public bool Is2D
    {
        get => Viewport.Is2D;
        set { Viewport.Is2D = value; LookButton.IsVisible = CameraTip.IsVisible = !value; ShowTools(); }
    }

    public ViewportView()
    {
        InitializeComponent();
        FillEnvironments();
        Tools.DataContext = BrushBar.DataContext = AppServices.Brush;
        // Home: beside the tools, under the channel list.
        BrushCard.Home = () => new Point(ToolCard.Bounds.Right + ToolCard.Margin.Right - 2, ViewCard.Bounds.Bottom + ViewCard.Margin.Bottom + 8);
        Viewport.BrushCursorMoved += (pos, radius) =>
        {
            BrushCursor.IsVisible = pos != null;
            if (pos is not { } p) return;
            BrushCursor.Width = BrushCursor.Height = radius * 2;
            Canvas.SetLeft(BrushCursor, p.X - radius);
            Canvas.SetTop(BrushCursor, p.Y - radius);
        };
        AppServices.Brush.Changed += ShowStencil;
        AppServices.Brush.Changed += Viewport.RequestFrame;
        Viewport.GizmoChanged += ShowGizmo;
        Viewport.OutlineChanged += outline =>
        {
            SelectionOutline.IsVisible = outline != null;
            if (outline != null) SelectionOutline.Points = [.. outline];
        };
        Viewport.SizeChanged += (_, _) => ShowStencil();
        AppServices.Environments.Changed += () => Dispatcher.UIThread.Post(FillEnvironments);
        EnvBox.PropertyChanged += async (_, change) =>
        {
            if (change.Property != ChoiceField.SelectedItemProperty) return;
            if (EnvBox.SelectedItem is not EnvironmentEntry entry || AppServices.Gpu is not { } gpu) return;
            ViewportPrefs.Change(p => p.Environment = entry.Name);
            await gpu.SetEnvironmentAsync(entry);
            Viewport.RequestFrame();
            AppServices.UvView?.RequestFrame();
        };
        ToneBox.ItemsSource = Enum.GetNames<Tonemapper>();
        ViewBox.ItemsSource = ViewNames();
        ViewBox.SelectedIndex = System.Environment.GetEnvironmentVariable("SPAINTER_VIEW") is { } v && Enum.TryParse<ViewMode>(v, out var vm) ? (int)vm : 0;
        Viewport.Edit(s => s.View = (ViewMode)ViewBox.SelectedIndex);
        ApplyPrefs(ViewportPrefs.Current);
        ViewportPrefs.Changed += () => ApplyLook(ViewportPrefs.Current);
        ViewportPrefs.ChangedOutside += () => ApplyPrefs(ViewportPrefs.Current);
        ToneBox.PropertyChanged += (_, e) => { if (e.Property == ChoiceField.SelectedItemProperty && ToneBox.SelectedItem is string tone) ViewportPrefs.Change(p => p.Tonemapper = tone); };
        ViewBox.SelectionChanged += (_, _) => { if (ViewBox.SelectedItem is string name) Viewport.Edit(s => s.View = ViewNamed(name)); };
        // The channel list names what the project's workflow has.
        AppServices.WorkflowChanged += () => Dispatcher.UIThread.Post(() =>
        {
            var view = ViewBox.SelectedItem is string name ? ViewNamed(name) : ViewMode.Material;
            ViewBox.ItemsSource = ViewNames();
            ViewBox.SelectedItem = NameOf(view);
        });
        AppServices.ViewRequested += m => Dispatcher.UIThread.Post(() => ViewBox.SelectedItem = NameOf(m));
        // During a bake the views follow the map that is baking, afterwards they return to what the user had chosen.
        object? beforeBake = null;
        void ShowBakingMap()
        {
            if (AppServices.Gpu?.Engine is { IsBaking: true } engine) ViewBox.SelectedItem = NameOf(ViewOf(engine.CurrentMap));
        }
        AppServices.BakeActiveChanged += active => Dispatcher.UIThread.Post(() =>
        {
            Tools.IsEnabled = BrushBar.IsEnabled = !active;
            if (active) { beforeBake = ViewBox.SelectedItem; ShowBakingMap(); }
            else if (beforeBake != null) { ViewBox.SelectedItem = beforeBake; beforeBake = null; }
        });
        AppServices.BakeProgressChanged += () => Dispatcher.UIThread.Post(ShowBakingMap);
        Bind(ExposureRow, (p, v) => p.Exposure = (float)v);
        Bind(SunRow, (p, v) => p.SunIntensity = (float)v);
        Bind(SunRotRow, (p, v) => p.SunAzimuth = (float)double.DegreesToRadians(v));
        SunToggle.PropertyChanged += (_, e) => { if (e.Property == AccentButton.IsCheckedProperty) ViewportPrefs.Change(p => p.SunEnabled = SunToggle.IsChecked); };
        FxaaToggle.PropertyChanged += (_, e) => { if (e.Property == AccentButton.IsCheckedProperty) ViewportPrefs.Change(p => p.Fxaa = FxaaToggle.IsChecked); };
        AoToggle.PropertyChanged += (_, e) => { if (e.Property == AccentButton.IsCheckedProperty) ViewportPrefs.Change(p => p.AoEnabled = AoToggle.IsChecked); };
        ShadowToggle.PropertyChanged += (_, e) => { if (e.Property == AccentButton.IsCheckedProperty) ViewportPrefs.Change(p => p.ShadowCatcher = ShadowToggle.IsChecked); };
        _perfTimer.Tick += (_, _) =>
        {
            ShowTools();
            var vm = (TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel);
            PerfPanel.IsVisible = !Is2D && (vm?.PerfVisible ?? false);
            if (PerfPanel.IsVisible) PerfText.Text = Viewport.PerfReport();
        };
    }

    /// <summary>The tools sit in the 3D view; the UV view only takes them over while the 3D view is closed.</summary>
    void ShowTools() => ToolCard.IsVisible = BrushCard.IsVisible = !Is2D || AppServices.Viewport is not { IsEffectivelyVisible: true };

    /// <summary>A library entry was dragged here: decals go to the spot, materials to the texture set under the mouse.</summary>
    public async void Drop(ShelfToolViewModel shelf, LibraryItem item, Avalonia.Input.PointerEventArgs e)
    {
        var point = e.GetPosition(Viewport);
        if (item.Kind == LibraryKind.Decal)
        {
            if (!Viewport.DropDecal(item.Source, point)) AppServices.Session.ReportStatus(Is2D ? "Drop decals on the 3D view." : "Drop the decal on the model.");
            return;
        }
        var set = Viewport.SetAt(point);
        if (set == null && !Is2D) { AppServices.Session.ReportStatus("Drop the material on the model."); return; }
        await shelf.Apply(item, set);
    }

    void ShowGizmo(ObjectGizmo? g)
    {
        foreach (var part in new Control[] { GizmoLine, GizmoHandle, GizmoCenter, GizmoAcross, GizmoUp, GizmoAcrossTip, GizmoUpTip, GizmoProjector, GizmoDirection, GizmoTilt }) part.IsVisible = g != null;
        if (g == null) return;
        (GizmoLine.StartPoint, GizmoLine.EndPoint) = (g.Center, g.Handle);
        Place(GizmoHandle, g.Handle);
        Place(GizmoCenter, g.Center);
        Place(GizmoTilt, g.Tilt);
        (GizmoDirection.StartPoint, GizmoDirection.EndPoint) = (g.Center, g.Tilt);
        GizmoProjector.Points = [.. g.Projector];
        Arrow(GizmoAcross, GizmoAcrossTip, g.Center, g.Across);
        Arrow(GizmoUp, GizmoUpTip, g.Center, g.Up);
        static void Place(Control dot, Point at) { Canvas.SetLeft(dot, at.X - dot.Width / 2); Canvas.SetTop(dot, at.Y - dot.Height / 2); }
        static void Arrow(Line line, Polygon head, Point from, Point to)
        {
            var d = to - from;
            var direction = d / Math.Max(1, Math.Sqrt(d.X * d.X + d.Y * d.Y));
            var side = new Point(-direction.Y, direction.X) * 5;
            var neck = to - direction * 11;
            (line.StartPoint, line.EndPoint) = (from, neck);
            head.Points = [to, neck + side, neck - side];
        }
    }

    static void Bind(ParameterRow row, Action<ViewportPrefs, double> set) =>
        row.PropertyChanged += (_, e) => { if (e.Property == ParameterRow.ValueProperty) ViewportPrefs.Change(p => set(p, row.Value)); };
    static string[] ViewNames() => [.. Enum.GetValues<ViewMode>().Select(NameOf)];
    static string NameOf(ViewMode mode) => !AppServices.Brush.IsSpecular ? mode.ToString() : mode switch { ViewMode.Metallic => "Specular", ViewMode.Roughness => "Smoothness", _ => mode.ToString() };
    static ViewMode ViewNamed(string name) => name switch { "Specular" => ViewMode.Metallic, "Smoothness" => ViewMode.Roughness, _ => Enum.Parse<ViewMode>(name) };
    static ViewMode ViewOf(MeshMap map) => map switch
    {
        MeshMap.Normal => ViewMode.BakedNormal, MeshMap.Height => ViewMode.BakedHeight, MeshMap.AmbientOcclusion => ViewMode.AmbientOcclusion,
        MeshMap.BentNormal => ViewMode.BentNormal, MeshMap.Curvature => ViewMode.Curvature, MeshMap.Thickness => ViewMode.Thickness, _ => ViewMode.Id,
    };

    /// <summary>Puts the saved look into the controls and the viewport (before the change handlers are attached).</summary>
    void ApplyPrefs(ViewportPrefs p)
    {
        var tone = Enum.TryParse<Tonemapper>(p.Tonemapper, out var t) ? t : Tonemapper.Neutral;
        ToneBox.SelectedItem = tone.ToString();
        ExposureRow.Value = p.Exposure;
        SunToggle.IsChecked = p.SunEnabled;
        SunRow.Value = p.SunIntensity;
        SunRotRow.Value = double.RadiansToDegrees(p.SunAzimuth);
        ShadowToggle.IsChecked = p.ShadowCatcher;
        AoToggle.IsChecked = p.AoEnabled;
        FxaaToggle.IsChecked = p.Fxaa;
        ApplyLook(p);
    }

    void ApplyLook(ViewportPrefs p) => Viewport.Edit(s =>
    {
        s.Tonemapper = Enum.TryParse<Tonemapper>(p.Tonemapper, out var t) ? t : Tonemapper.Neutral;
        s.Exposure = p.Exposure; s.SunEnabled = p.SunEnabled; s.SunIntensity = p.SunIntensity; s.SunAzimuth = p.SunAzimuth;
        s.ShadowCatcher = p.ShadowCatcher; s.AoStrength = p.AoEnabled ? 1 : 0; s.Fxaa = p.Fxaa;
    });

    /// <summary>Built-in skies plus the .hdr files of the HDRI folder. Keeps the current choice when the folder changes.</summary>
    string _stencilShown = "";
    /// <summary>The stencil lies over the view where the brush will reveal it (same units as the engine: half view heights).</summary>
    void ShowStencil()
    {
        var brush = AppServices.Brush;
        if (brush.Stencil != _stencilShown)
        {
            _stencilShown = brush.Stencil;
            try { StencilPreview.Source = File.Exists(brush.Stencil) ? new Avalonia.Media.Imaging.Bitmap(brush.Stencil) : null; }
            catch (Exception) { StencilPreview.Source = null; } // formats the brush reads but Avalonia does not show
        }
        StencilPreview.IsVisible = brush.IsPaint && StencilPreview.Source != null;
        if (StencilPreview.Source is not { } image) return;
        var half = Viewport.Bounds.Height / 2;
        StencilPreview.Height = 2 * half * brush.StencilScale;
        StencilPreview.Width = StencilPreview.Height * image.Size.Width / Math.Max(1, image.Size.Height);
        Canvas.SetLeft(StencilPreview, Viewport.Bounds.Width / 2 + brush.StencilX * half - StencilPreview.Width / 2);
        Canvas.SetTop(StencilPreview, half - brush.StencilY * half - StencilPreview.Height / 2);
    }
    void FillEnvironments()
    {
        var current = (EnvBox.SelectedItem as EnvironmentEntry)?.Name ?? AppServices.Gpu?.EnvironmentName
            ?? System.Environment.GetEnvironmentVariable("SPAINTER_ENV") ?? ViewportPrefs.Current.Environment ?? EnvironmentPresets.Names[0];
        var entries = AppServices.Environments.Entries;
        EnvBox.ItemsSource = entries;
        EnvBox.SelectedItem = entries.FirstOrDefault(e => e.Name == current) ?? entries[0];
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); _perfTimer.Start(); }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { _perfTimer.Stop(); base.OnDetachedFromVisualTree(e); }
}
