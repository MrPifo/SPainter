using SPainter.Core.Config;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SPainter.App.Controls;
using SPainter.App.Services;
using SPainter.Core.Commands;
using SPainter.Core.Document;
using SPainter.IO.Mesh;
using SPainter.Rendering;

namespace SPainter.App.Dialogs;

/// <summary>
/// Bake options. Stays open next to the viewport. The values go into the project when you press Bake or close the panel;
/// nothing is baked until you press Bake.
/// </summary>
public partial class BakePanel : Window
{
    static BakePanel? _open;
    static readonly int[] Rays = [8, 16, 32, 64, 128, 256, 512, 1024];
    readonly DispatcherTimer _hint = new() { Interval = TimeSpan.FromMilliseconds(AppConfig.Behavior.Bake.HintDelayMs) };

    /// <summary>The maps worth looking at after a bake, in the order of the preview buttons.</summary>
    static readonly (ViewMode Mode, string Label)[] Previews =
    [
        (ViewMode.Material, "Material"), (ViewMode.AmbientOcclusion, "AO"), (ViewMode.BentNormal, "Bent Normal"), (ViewMode.Curvature, "Curvature"),
        (ViewMode.Thickness, "Thickness"), (ViewMode.BakedNormal, "Normal"), (ViewMode.BakedHeight, "Height"), (ViewMode.WorldNormal, "World Normal"), (ViewMode.Id, "ID"),
    ];

    public BakePanel()
    {
        InitializeComponent();
        RaysBox.ItemsSource = Rays;
        foreach (var (mode, label) in Previews)
        {
            var b = new AccentButton { Content = label, Size = AccentButtonSize.Small, Margin = new Avalonia.Thickness(0, 0, 4, 4) };
            b.Click += (_, _) => AppServices.RequestView(mode);
            PreviewButtons.Children.Add(b);
        }
        _hint.Tick += (_, _) => OutdatedHint.IsVisible = AppServices.Gpu?.AppliedBake is { } applied && Read() != applied;
        Opened += (_, _) => _hint.Start();
        Closing += (_, _) => Commit();
        Closed += (_, _) => { _hint.Stop(); _open = null; };
        KeyDown += (_, e) => { if (Shortcuts.Gesture("mesh.bake") is { } g && g.Matches(e)) { OnBake(this, e); e.Handled = true; } };
    }

    /// <summary>Shows the panel (one instance) and loads the project's bake settings into it.</summary>
    public static void ShowFor(Window owner, BakeSettingsNode b)
    {
        if (_open != null) { _open.Activate(); return; }
        _open = new BakePanel();
        _open.Load(b);
        _open.Show(owner);
    }

    void Load(BakeSettingsNode b)
    {
        HighPolyBox.Text = b.HighPolyPath;
        FrontRow.Value = b.Front * 100; RearRow.Value = b.Rear * 100;
        RaysBox.SelectedItem = Rays.OrderBy(r => Math.Abs(r - b.AoSamples)).First();
        DistanceRow.Value = b.AoDistance * 100; BiasRow.Value = b.AoBias * 100;
        UniformToggle.IsChecked = b.AoUniform; BackfaceToggle.IsChecked = b.IgnoreBackfaces;
        CurvRadiusRow.Value = b.CurvatureRadius * 100; CurvGainRow.Value = b.CurvatureGain;
        SmoothRow.Value = b.Smooth;
    }

    BakeValues Read() => new(HighPolyBox.Text?.Trim() ?? "", (float)FrontRow.Value / 100, (float)RearRow.Value / 100, RaysBox.SelectedItem is int r ? r : 64, (float)DistanceRow.Value / 100,
        (float)BiasRow.Value / 100, UniformToggle.IsChecked, BackfaceToggle.IsChecked, (float)CurvRadiusRow.Value / 100, (float)CurvGainRow.Value, (int)Math.Round(SmoothRow.Value));

    /// <summary>Puts the panel's values into the project (one undo step), if they changed.</summary>
    void Commit()
    {
        var session = AppServices.Session;
        var v = Read();
        if (v != session.Project.Bake.Values) session.Bus.Execute(LayerCommands.SetBake(session.Project.Bake, v));
    }

    async void OnBrowse(object? s, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "High poly mesh",
            FileTypeFilter = [new FilePickerFileType("Meshes") { Patterns = MeshImporter.Extensions.Select(x => "*" + x).ToList() }],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } p) HighPolyBox.Text = p;
    }

    void OnClear(object? s, RoutedEventArgs e) => HighPolyBox.Text = "";

    void OnBake(object? s, RoutedEventArgs e)
    {
        var v = Read();
        if (v.HighPoly.Length > 0 && !File.Exists(v.HighPoly)) { AppServices.Session.ReportStatus($"High poly not found: {v.HighPoly}"); return; }
        if (AppServices.IsBaking || AppServices.Gpu is not { } gpu) return;
        Commit();
        gpu.StartBake(AppServices.Session.Project);
    }

    void OnClose(object? s, RoutedEventArgs e) => Close();
}
