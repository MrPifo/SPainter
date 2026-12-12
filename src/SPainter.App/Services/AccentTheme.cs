using Avalonia.Media;
using FluentAvalonia.Styling;

namespace SPainter.App.Services;

/// <summary>
/// The app accent color (same system as AditoHub). XAML reads it through DynamicResource keys
/// (AccentColor/AccentBrush and the tints below), code through <see cref="Color"/>. <see cref="Apply"/> swaps all of them live.
/// </summary>
public static class AccentTheme
{
    public const string DefaultHex = "#009294";

    /// <summary>16 rainbow accents, red to pink. Teal is the default.</summary>
    public static readonly IReadOnlyList<(string Name, string Hex)> Palette =
    [
        ("Red", "#E5534B"), ("Orange", "#F08A3C"), ("Amber", "#E8B339"), ("Lime", "#9CCB3B"),
        ("Green", "#3FB950"), ("Emerald", "#2FBF8F"), ("3HillsIT", DefaultHex), ("Cyan", "#22B8D6"),
        ("Sky", "#3B9EE8"), ("Blue", "#4C7DF0"), ("Indigo", "#6C63E8"), ("Violet", "#9B6BE8"),
        ("Purple", "#B565D9"), ("Magenta", "#D454B8"), ("Rose", "#EF5B8F"), ("Princess Peach", "#F7A1C4"),
    ];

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
        var panel = Avalonia.Media.Color.Parse("#111113");
        var gray = Avalonia.Media.Color.Parse("#A0A0A8");

        // The default keeps the exact AditoHub tones; other accents derive theirs.
        Set(app, "Accent", _color);
        Set(app, "AccentDark", isDefault ? Avalonia.Media.Color.Parse("#026C70") : Mix(_color, Colors.Black, 0.23));
        Set(app, "AccentTint", isDefault ? Avalonia.Media.Color.Parse("#0E2B2D") : Mix(panel, _color, 0.20));
        Set(app, "AccentTint2", isDefault ? Avalonia.Media.Color.Parse("#102A2C") : Mix(panel, _color, 0.19));
        Set(app, "AccentLine", isDefault ? Avalonia.Media.Color.Parse("#5FA3A4") : Mix(_color, gray, 0.5));
        Set(app, "AccentBright", isDefault ? Avalonia.Media.Color.Parse("#14A8AA") : Mix(_color, Colors.White, 0.15));
        Set(app, "AccentLight", isDefault ? Avalonia.Media.Color.Parse("#4FD1D4") : Mix(_color, Colors.White, 0.45));
        Set(app, "AccentA1A", Avalonia.Media.Color.FromArgb(0x1A, _color.R, _color.G, _color.B));
        Set(app, "AccentA38", Avalonia.Media.Color.FromArgb(0x38, _color.R, _color.G, _color.B));
        Set(app, "AccentA66", Avalonia.Media.Color.FromArgb(0x66, _color.R, _color.G, _color.B));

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
