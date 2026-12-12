using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace SpikeS1;

public static class Program
{
    public static bool Auto;
    public static StreamWriter? Log;
    [STAThread]
    public static void Main(string[] args)
    {
        Auto = args.Contains("--auto");
        if (Auto) Log = new StreamWriter(Path.Combine(AppContext.BaseDirectory, "s1-log.txt")) { AutoFlush = true };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log?.WriteLine("UNHANDLED: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => Log?.WriteLine("UNOBSERVED: " + e.Exception);
        try { BuildApp().StartWithClassicDesktopLifetime(args); }
        catch (Exception ex) { Log?.WriteLine("MAIN: " + ex); throw; }
    }
    static AppBuilder BuildApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.AngleEgl] });
}

public class App : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}

public class MainWindow : Window
{
    readonly ViewportControl _viewport = new();
    readonly Grid _host = new();
    readonly TextBlock _stats = new() { FontFamily = new FontFamily("Consolas"), FontSize = 12, Foreground = Brushes.White };
    Window? _floating;

    public MainWindow()
    {
        Title = "SPainter Spike S1 - D3D12 to Avalonia";
        Width = 1280; Height = 800;
        Background = new SolidColorBrush(Color.Parse("#0B0B0D"));
        _host.Children.Add(_viewport);
        var overlay = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#B0121215")), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10), Margin = new Thickness(12), Child = _stats,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false
        };
        var copyMode = new CheckBox { Content = "Copy mode (B)" };
        copyMode.IsCheckedChanged += (_, _) => _viewport.CopyMode = copyMode.IsChecked == true;
        var continuous = new CheckBox { Content = "Continuous", IsChecked = true };
        continuous.IsCheckedChanged += (_, _) => _viewport.Continuous = continuous.IsChecked == true;
        var vsync = new CheckBox { Content = "Heavy GPU load", IsChecked = false };
        vsync.IsCheckedChanged += (_, _) => _viewport.HeavyLoad = vsync.IsChecked == true;
        var popOut = new Button { Content = "Pop out / back" };
        popOut.Click += (_, _) => TogglePopOut();
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(12),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            Children = { copyMode, continuous, vsync, popOut }
        };
        var root = new Grid();
        root.Children.Add(_host);
        root.Children.Add(overlay);
        root.Children.Add(new Border { Background = new SolidColorBrush(Color.Parse("#C0121215")), CornerRadius = new CornerRadius(6), Child = bar, Margin = new Thickness(12), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom });
        Content = root;
        _viewport.StatsChanged += s => { _stats.Text = s; Program.Log?.WriteLine($"[{_step}] {s.Replace("\n", " | ")}"); };
        if (Program.Auto) Opened += async (_, _) => await RunAuto(copyMode, continuous, vsync);
    }

    string _step = "start";

    async Task RunAuto(CheckBox copy, CheckBox cont, CheckBox heavy)
    {
        async Task Step(string name, Action act, int ms = 3000) { _step = name; act(); await Task.Delay(ms); }
        await Step("zero-copy", () => { }, 4000);
        await Step("copy", () => copy.IsChecked = true);
        await Step("zero-copy-heavy", () => { copy.IsChecked = false; heavy.IsChecked = true; });
        await Step("copy-heavy", () => copy.IsChecked = true);
        await Step("zero-copy-resize", () => { copy.IsChecked = false; heavy.IsChecked = false; }, 500);
        for (var i = 0; i < 20; i++) { _step = $"resize-{i}"; Width = 900 + (i % 5) * 120; Height = 600 + (i % 4) * 90; await Task.Delay(100); }
        await Step("after-resize", () => { WindowState = WindowState.Maximized; });
        await Step("popout", TogglePopOut);
        await Step("popback", TogglePopOut);
        await Step("popout-copy", () => { copy.IsChecked = true; TogglePopOut(); });
        await Step("popback-copy", TogglePopOut);
        await Step("idle", () => cont.IsChecked = false);
        Program.Log?.WriteLine("DONE");
        Close();
    }

    void TogglePopOut()
    {
        if (_floating == null)
        {
            _host.Children.Remove(_viewport);
            _floating = new Window { Title = "Floating viewport", Width = 800, Height = 600, Content = _viewport };
            _floating.Closing += (_, _) => { _floating!.Content = null; _floating = null; _host.Children.Add(_viewport); };
            _floating.Show(this);
        }
        else _floating.Close();
    }
}
