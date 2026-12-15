using SPainter.Core.Config;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;

namespace SPainter.App.Services;

/// <summary>Window placement and recent projects (%LOCALAPPDATA%\SPainter\state.json).</summary>
public sealed class AppState
{
    public WindowPlacement? Window { get; set; }
    public List<string> Recent { get; set; } = [];
    /// <summary>Every project ever opened or saved (start screen).</summary>
    public List<string> Projects { get; set; } = [];
    /// <summary>Sections the user collapsed (see Controls/Section.cs).</summary>
    public HashSet<string> Collapsed { get; set; } = [];

    /// <summary>Window areas as the user split them, null = default.</summary>
    public List<SPainter.Core.Layout.Area>? Areas { get; set; }
    public double UvShare { get; set; }
    /// <summary>The floating tool settings over the view, null = never moved.</summary>
    public PanelPlace? ToolPanel { get; set; }

    /// <summary>Bit depths chosen in Settings > Textures. 0 = default (export template, behavior.toml).</summary>
    public int ExportBits { get; set; }
    public int CacheColorBits { get; set; }
    public int CacheMonoBits { get; set; }
    /// <summary>Largest map size the viewport computes, 0 = the set resolution. The export always uses the set resolution.</summary>
    public int PreviewSize { get; set; } = 4096;
    /// <summary>Undo steps kept in Settings > Editing. 0 = default (limits.toml).</summary>
    public int UndoSteps { get; set; }

    public static int MaxRecent { get; } = AppConfig.Behavior.App.RecentFiles;
    static readonly JsonStore<AppState> Store = new("state.json");
    public static AppState Current => Store.Value;
    public static void Change(Action<AppState> change) => Store.Change(change);
    public static void SaveNow() => Store.Save();

    /// <summary>Moves a project to the top of the recent list.</summary>
    public static void AddRecent(string path)
    {
        var full = Path.GetFullPath(path);
        Change(s =>
        {
            s.Recent.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
            s.Recent.Insert(0, full);
            if (!s.Projects.Contains(full, StringComparer.OrdinalIgnoreCase)) s.Projects.Add(full);
            if (s.Recent.Count > MaxRecent) s.Recent.RemoveRange(MaxRecent, s.Recent.Count - MaxRecent);
        });
    }

    public static void RemoveRecent(string path) => Change(s => s.Recent.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)));
    /// <summary>Takes a project off the start screen and the recent list; the file stays.</summary>
    public static void Forget(string path) => Change(s =>
    {
        s.Recent.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        s.Projects.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
    });
}

/// <summary>Position and width of a floating panel inside its view; its height follows the content.</summary>
public sealed class PanelPlace
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
}

/// <summary>
/// Normal (not maximized) bounds in physical pixels plus the screen they were on and its scaling, and whether the
/// window was maximized. Physical pixels keep the place exact across monitors with different scaling.
/// </summary>
public sealed class WindowPlacement
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximized { get; set; }
    public string? Screen { get; set; }
    public double Scaling { get; set; } = 1;

    /// <summary>Applies the saved placement before the window shows. Falls back to centered when the screen is gone.</summary>
    public static void Restore(Window w)
    {
        if (AppState.Current.Window is not { Width: > 100, Height: > 100 } p) return;
        var screens = w.Screens.All;
        var rect = new PixelRect(p.X, p.Y, p.Width, p.Height);
        // The saved screen (by name), else any screen that still shows a good part of the window.
        var screen = screens.FirstOrDefault(s => s.DisplayName == p.Screen && s.WorkingArea.Intersects(rect))
                     ?? screens.FirstOrDefault(s => Overlap(s.WorkingArea, rect) > 0.3);
        if (screen == null) return;
        var area = screen.WorkingArea;
        // Keep it inside the working area (taskbar, monitor resized).
        var width = Math.Min(p.Width, area.Width);
        var height = Math.Min(p.Height, area.Height);
        var x = Math.Clamp(p.X, area.X, area.Right - width);
        var y = Math.Clamp(p.Y, area.Y, area.Bottom - height);
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Position = new PixelPoint(x, y);
        w.Width = width / screen.Scaling;
        w.Height = height / screen.Scaling;
        if (p.Maximized) w.WindowState = WindowState.Maximized;
    }

    /// <summary>Keeps the placement up to date while the window moves, resizes or maximizes.</summary>
    public static void Track(Window w)
    {
        void Update()
        {
            if (w.WindowState == WindowState.Minimized || !w.IsVisible) return;
            var max = w.WindowState is WindowState.Maximized or WindowState.FullScreen;
            var screen = w.Screens.ScreenFromWindow(w);
            AppState.Change(s =>
            {
                var p = s.Window ??= new WindowPlacement();
                p.Maximized = max;
                if (max && p.Width > 0) return; // keep the normal bounds for un-maximizing next time
                var scaling = screen?.Scaling ?? w.RenderScaling;
                p.X = w.Position.X; p.Y = w.Position.Y;
                p.Width = (int)Math.Round(w.ClientSize.Width * scaling); p.Height = (int)Math.Round(w.ClientSize.Height * scaling);
                p.Screen = screen?.DisplayName;
                p.Scaling = scaling;
            });
        }
        w.PositionChanged += (_, _) => Update();
        w.Resized += (_, _) => Update();
        w.PropertyChanged += (_, e) => { if (e.Property == Window.WindowStateProperty) Update(); };
    }

    static double Overlap(PixelRect a, PixelRect b)
    {
        var i = a.Intersect(b);
        return i.Width <= 0 || i.Height <= 0 ? 0 : (double)i.Width * i.Height / Math.Max(1, (double)b.Width * b.Height);
    }
}
