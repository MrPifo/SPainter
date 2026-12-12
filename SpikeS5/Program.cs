using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace SpikeS5;

public static class Program
{
    public static readonly Stopwatch Uptime = Stopwatch.StartNew();
    [STAThread]
    public static void Main(string[] args) => AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
}

public class App : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }
    public override async void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;
            var sw = Stopwatch.StartNew();
            var server = await McpHost.StartAsync(window, 47811);
            window.SetStatus($"MCP on {server.Url}  (start {sw.ElapsedMilliseconds} ms, app ready after {Program.Uptime.ElapsedMilliseconds} ms)");
            desktop.ShutdownRequested += async (_, _) => await server.DisposeAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }
}

public record Layer(string Id, string Name, string Color);

/// <summary>Stand-in for the document + command bus. Only touched on the UI thread.</summary>
public class MainWindow : Window
{
    public ObservableCollection<Layer> Layers { get; } = [];
    readonly TextBlock _status = new() { Foreground = Brushes.Gray, Margin = new Thickness(12, 8) };
    readonly ListBox _log = new() { Height = 180, FontFamily = new FontFamily("Consolas"), FontSize = 11 };
    readonly ObservableCollection<string> _logItems = [];
    int _next = 1;

    public MainWindow()
    {
        Title = "SPainter Spike S5 - MCP in app";
        Width = 900; Height = 620;
        Background = new SolidColorBrush(Color.Parse("#0B0B0D"));
        var list = new ItemsControl
        {
            ItemsSource = Layers,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<Layer>((l, _) => new Border
            {
                Margin = new Thickness(0, 2), Padding = new Thickness(10, 6), CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Color.Parse("#18181C")),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 10,
                    Children =
                    {
                        new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.Parse(l.Color)) },
                        new TextBlock { Text = l.Name, VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = l.Id, Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center }
                    }
                }
            })
        };
        _log.ItemsSource = _logItems;
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        grid.Children.Add(_status);
        var scroll = new ScrollViewer { Content = list, Margin = new Thickness(12, 0) };
        Grid.SetRow(scroll, 1); grid.Children.Add(scroll);
        Grid.SetRow(_log, 2); grid.Children.Add(_log);
        Content = grid;
    }

    public void SetStatus(string s) => _status.Text = s;

    public void Log(string line)
    {
        _logItems.Insert(0, $"{DateTime.Now:HH:mm:ss.fff} {line}");
        if (_logItems.Count > 200) _logItems.RemoveAt(_logItems.Count - 1);
    }

    public Layer AddLayer(string name, string color)
    {
        Color.Parse(color);
        var l = new Layer($"L{_next++}", name, color);
        Layers.Add(l);
        return l;
    }
}
