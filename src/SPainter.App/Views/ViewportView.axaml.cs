using SPainter.Core.Config;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using SPainter.App.Controls;
using SPainter.App.Services;
using SPainter.App.ViewModels;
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
        set { Viewport.Is2D = value; LookButton.IsVisible = CameraTip.IsVisible = !value; }
    }

    public ViewportView()
    {
        InitializeComponent();
        FillEnvironments();
        Viewport.BrushCursorMoved += (pos, radius) =>
        {
            BrushCursor.IsVisible = pos != null;
            if (pos is not { } p) return;
            BrushCursor.Width = BrushCursor.Height = radius * 2;
            Canvas.SetLeft(BrushCursor, p.X - radius);
            Canvas.SetTop(BrushCursor, p.Y - radius);
        };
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
        ViewBox.ItemsSource = Enum.GetNames<ViewMode>();
        ViewBox.SelectedIndex = System.Environment.GetEnvironmentVariable("SPAINTER_VIEW") is { } v && Enum.TryParse<ViewMode>(v, out var vm) ? (int)vm : 0;
        Viewport.Edit(s => s.View = (ViewMode)ViewBox.SelectedIndex);
        ApplyPrefs(ViewportPrefs.Current);
        ViewportPrefs.Changed += () => ApplyLook(ViewportPrefs.Current);
        ViewportPrefs.ChangedOutside += () => ApplyPrefs(ViewportPrefs.Current);
        ToneBox.PropertyChanged += (_, e) => { if (e.Property == ChoiceField.SelectedItemProperty && ToneBox.SelectedItem is string tone) ViewportPrefs.Change(p => p.Tonemapper = tone); };
        ViewBox.SelectionChanged += (_, _) => Viewport.Edit(s => s.View = Enum.Parse<ViewMode>((string)ViewBox.SelectedItem!));
        AppServices.ViewRequested += m => Dispatcher.UIThread.Post(() => ViewBox.SelectedItem = m.ToString());
        // During a bake the views follow the map that is baking, afterwards they return to what the user had chosen.
        object? beforeBake = null;
        void ShowBakingMap()
        {
            if (AppServices.Gpu?.Engine is { IsBaking: true } engine) ViewBox.SelectedItem = ViewOf(engine.CurrentMap).ToString();
        }
        AppServices.BakeActiveChanged += active => Dispatcher.UIThread.Post(() =>
        {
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
            var vm = (TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel);
            PerfPanel.IsVisible = !Is2D && (vm?.PerfVisible ?? false);
            if (PerfPanel.IsVisible) PerfText.Text = Viewport.PerfReport();
        };
    }

    static void Bind(ParameterRow row, Action<ViewportPrefs, double> set) =>
        row.PropertyChanged += (_, e) => { if (e.Property == ParameterRow.ValueProperty) ViewportPrefs.Change(p => set(p, row.Value)); };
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
