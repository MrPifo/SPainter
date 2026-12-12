using SPainter.Core.Config;
using Avalonia.Media;
using FluentAvalonia.Styling;

namespace SPainter.App.Services;

/// <summary>
/// The app accent color (same system as AditoHub). XAML reads it through DynamicResource keys
/// (AccentColor/AccentBrush and the tints below), code through <see cref="Color"/>. <see cref="Apply"/> swaps all of them live.
/// </summary>
public static class AccentTheme
{
    static string Token(string name) => AppConfig.Theme.Accent[name];
    public static string DefaultHex => Token("Accent");

    /// <summary>The accents to choose from (config/theme.toml).</summary>
    public static IReadOnlyList<(string Name, string Hex)> Palette { get; } = AppConfig.Theme.Palette.Select(p => (p.Key, p.Value)).ToList();

    static Color _color = Avalonia.Media.Color.Parse(DefaultHex);

    public static Color Color => _color;
    public static string Hex => $"#{_color.R:X2}{_color.G:X2}{_color.B:X2}";

    /// <summary>For code that read the color once. Argument: the previous hex.</summary>
    public static event Action<string>? Changed;

    /// <summary>Applies the accent (null, empty or unreadable = default) to every DynamicResource and the Fluent theme.</summary>
    public static void Apply(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex) || !Avalonia.Media.Color.TryParse(hex, out var accent)) accent = Avalonia.Media.Color.Parse(DefaultHex);
        var previous = Hex;
        _color = Avalonia.Media.Color.FromRgb(accent.R, accent.G, accent.B);
        if (Avalonia.Application.Current is not { } app) return;

        var isDefault = Hex.Equals(DefaultHex, StringComparison.OrdinalIgnoreCase);
        var panel = Avalonia.Media.Color.Parse(AppConfig.Theme.Surface["SurfaceInput"]);
        var gray = Avalonia.Media.Color.Parse(AppConfig.Theme.Text["TextIcon"]);

        // The default keeps the exact tones from theme.toml; other accents derive theirs.
        Color Tone(string name, Color derived) => isDefault ? Avalonia.Media.Color.Parse(Token(name)) : derived;
        Set(app, "Accent", _color);
        // Text on the accent: light on the muted tones, dark on bright ones.
        var bright = 0.299 * _color.R + 0.587 * _color.G + 0.114 * _color.B > 150;
        Set(app, "OnAccent", Avalonia.Media.Color.Parse(bright ? AppConfig.Theme.Button["ButtonTextDarker"] : AppConfig.Theme.Text["OnAccent"]));
        Set(app, "AccentDark", Tone("AccentDark", Mix(_color, Colors.Black, 0.23)));
        Set(app, "AccentTint", Tone("AccentTint", Mix(panel, _color, 0.20)));
        Set(app, "AccentTint2", Tone("AccentTint2", Mix(panel, _color, 0.19)));
        Set(app, "AccentLine", Tone("AccentLine", Mix(_color, gray, 0.5)));
        Set(app, "AccentBright", Tone("AccentBright", Mix(_color, Colors.White, 0.15)));
        Set(app, "AccentLight", Tone("AccentLight", Mix(_color, Colors.White, 0.45)));
        Set(app, "AccentA1A", Tone("AccentA1A", Avalonia.Media.Color.FromArgb(0x1A, _color.R, _color.G, _color.B)));
        Set(app, "AccentA38", Tone("AccentA38", Avalonia.Media.Color.FromArgb(0x38, _color.R, _color.G, _color.B)));
        Set(app, "AccentA66", Tone("AccentA66", Avalonia.Media.Color.FromArgb(0x66, _color.R, _color.G, _color.B)));

        foreach (var style in app.Styles)
            if (style is FluentAvaloniaTheme theme) theme.CustomAccentColor = _color;

        if (previous != Hex) Changed?.Invoke(previous);
    }

    static void Set(Avalonia.Application app, string name, Color color)
    {
        app.Resources[name + "Color"] = color;
        app.Resources[name + "Brush"] = new SolidColorBrush(color);
    }

    static Color Mix(Color from, Color to, double t) => Avalonia.Media.Color.FromRgb(
        (byte)Math.Round(from.R + (to.R - from.R) * t),
        (byte)Math.Round(from.G + (to.G - from.G) * t),
        (byte)Math.Round(from.B + (to.B - from.B) * t));
}
