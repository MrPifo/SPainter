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
        EnvBox.SelectionChanged += async (_, _) =>
        {
            if (EnvBox.SelectedItem is not EnvironmentEntry entry || AppServices.Gpu is not { } gpu) return;
            ViewportPrefs.Change(p => p.Environment = entry.Name);
            await gpu.SetEnvironmentAsync(entry);
            Viewport.RequestFrame();
        };
        ToneBox.ItemsSource = Enum.GetNames<Tonemapper>();
        ViewBox.ItemsSource = Enum.GetNames<ViewMode>();
        ViewBox.SelectedIndex = System.Environment.GetEnvironmentVariable("SPAINTER_VIEW") is { } v && Enum.TryParse<ViewMode>(v, out var vm) ? (int)vm : 0;
        Viewport.Edit(s => s.View = (ViewMode)ViewBox.SelectedIndex);
        ApplyPrefs(ViewportPrefs.Current);
        ToneBox.SelectionChanged += (_, _) =>
        {
            var t = Enum.Parse<Tonemapper>((string)ToneBox.SelectedItem!);
            Viewport.Edit(s => s.Tonemapper = t);
            ViewportPrefs.Change(p => p.Tonemapper = t.ToString());
        };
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
        ExposureSlider.ValueChanged += (_, e) => { Viewport.Edit(s => s.Exposure = (float)e.NewValue); ViewportPrefs.Change(p => p.Exposure = (float)e.NewValue); };
        SunRotSlider.ValueChanged += (_, e) => { Viewport.Edit(s => s.SunAzimuth = (float)e.NewValue); ViewportPrefs.Change(p => p.SunAzimuth = (float)e.NewValue); };
        SunToggle.PropertyChanged += (_, e) =>
        {
            if (e.Property != AccentButton.IsCheckedProperty) return;
            Viewport.Edit(s => s.SunEnabled = SunToggle.IsChecked);
            ViewportPrefs.Change(p => p.SunEnabled = SunToggle.IsChecked);
        };
        SunSlider.ValueChanged += (_, e) => { Viewport.Edit(s => s.SunIntensity = (float)e.NewValue); ViewportPrefs.Change(p => p.SunIntensity = (float)e.NewValue); };
        FxaaToggle.PropertyChanged += (_, e) =>
        {
            if (e.Property != AccentButton.IsCheckedProperty) return;
            Viewport.Edit(s => s.Fxaa = FxaaToggle.IsChecked);
            ViewportPrefs.Change(p => p.Fxaa = FxaaToggle.IsChecked);
        };
        AoToggle.PropertyChanged += (_, e) =>
        {
            if (e.Property != AccentButton.IsCheckedProperty) return;
            Viewport.Edit(s => s.AoStrength = AoToggle.IsChecked ? 1 : 0);
            ViewportPrefs.Change(p => p.AoEnabled = AoToggle.IsChecked);
        };
        ShadowToggle.PropertyChanged += (_, e) =>
        {
            if (e.Property != AccentButton.IsCheckedProperty) return;
            Viewport.Edit(s => s.ShadowCatcher = ShadowToggle.IsChecked);
            ViewportPrefs.Change(p => p.ShadowCatcher = ShadowToggle.IsChecked);
        };
        _perfTimer.Tick += (_, _) =>
        {
            var vm = (TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel);
            PerfPanel.IsVisible = vm?.PerfVisible ?? false;
            if (PerfPanel.IsVisible) PerfText.Text = Viewport.PerfReport();
        };
    }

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
        ExposureSlider.Value = p.Exposure;
        SunToggle.IsChecked = p.SunEnabled;
        SunSlider.Value = p.SunIntensity;
        SunRotSlider.Value = p.SunAzimuth;
        ShadowToggle.IsChecked = p.ShadowCatcher;
        AoToggle.IsChecked = p.AoEnabled;
        FxaaToggle.IsChecked = p.Fxaa;
        Viewport.Edit(s =>
        {
            s.Tonemapper = tone; s.Exposure = p.Exposure; s.SunEnabled = p.SunEnabled; s.SunIntensity = p.SunIntensity;
            s.SunAzimuth = p.SunAzimuth; s.ShadowCatcher = p.ShadowCatcher; s.AoStrength = p.AoEnabled ? 1 : 0; s.Fxaa = p.Fxaa;
        });
    }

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
