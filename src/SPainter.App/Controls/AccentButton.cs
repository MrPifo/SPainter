using SPainter.Core.Config;
using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace SPainter.App.Controls;

public enum AccentButtonSize { Small, Medium, Big }

/// <summary>Position in a button group: joined corners. The container needs Spacing="-1".</summary>
public enum AccentButtonGroup { None, Start, Middle, End }

/// <summary>
/// The one button of the app (AditoHub standard). Without Content it is a square icon button.
/// Outline: edge, text and icon in the accent. Filled: solid, text #444 (light) or #EEE (dark).
/// Without Accent: quiet neutral gray. Template in Theme/Controls.axaml.
/// </summary>
public class AccentButton : Button
{
    private static Color Token(string name) => Color.Parse(AppConfig.Theme.Button[name]);
    private static ButtonStyle Look => AppConfig.Style.Button;
    private static readonly Color Neutral = Token("ButtonNeutral");
    private static readonly Color DarkText = Token("ButtonTextDark");
    private static readonly Color DarkerText = Token("ButtonTextDarker");
    private static readonly Color LightText = Token("ButtonTextLight");

    public static readonly StyledProperty<Color?> AccentProperty = AvaloniaProperty.Register<AccentButton, Color?>(nameof(Accent));
    public static readonly StyledProperty<bool> IsFilledProperty = AvaloniaProperty.Register<AccentButton, bool>(nameof(IsFilled));
    public static readonly StyledProperty<AccentButtonSize> SizeProperty = AvaloniaProperty.Register<AccentButton, AccentButtonSize>(nameof(Size), AccentButtonSize.Medium);
    /// <summary>File name without extension in Assets/icons.</summary>
    public static readonly StyledProperty<string?> IconProperty = AvaloniaProperty.Register<AccentButton, string?>(nameof(Icon));
    public static readonly StyledProperty<string?> AlternateIconProperty = AvaloniaProperty.Register<AccentButton, string?>(nameof(AlternateIcon));
    /// <summary>Outline button: text stays light gray instead of accent.</summary>
    public static readonly StyledProperty<bool> WhiteTextProperty = AvaloniaProperty.Register<AccentButton, bool>(nameof(WhiteText));
    /// <summary>Outline button: icon stays light gray instead of accent.</summary>
    public static readonly StyledProperty<bool> WhiteIconProperty = AvaloniaProperty.Register<AccentButton, bool>(nameof(WhiteIcon));
    /// <summary>Tints only the icon; edge, fill and text stay unchanged.</summary>
    public static readonly StyledProperty<Color?> IconTintProperty = AvaloniaProperty.Register<AccentButton, Color?>(nameof(IconTint));
    public static readonly StyledProperty<AccentButtonGroup> GroupProperty = AvaloniaProperty.Register<AccentButton, AccentButtonGroup>(nameof(Group));
    /// <summary>Shows a chevron on the right, for buttons that open a flyout or menu.</summary>
    public static readonly StyledProperty<bool> IsDropdownProperty = AvaloniaProperty.Register<AccentButton, bool>(nameof(IsDropdown));
    /// <summary>Busy state: spinner instead of icon, clicks are ignored.</summary>
    public static readonly StyledProperty<bool> IsBusyProperty = AvaloniaProperty.Register<AccentButton, bool>(nameof(IsBusy));
    /// <summary>Acts like a ToggleButton: a click flips IsChecked. On = accent, off = neutral.</summary>
    public static readonly StyledProperty<bool> IsToggleProperty = AvaloniaProperty.Register<AccentButton, bool>(nameof(IsToggle));
    /// <summary>false = only show IsChecked, do not flip it (state comes from outside).</summary>
    public static readonly StyledProperty<bool> ToggleOnClickProperty = AvaloniaProperty.Register<AccentButton, bool>(nameof(ToggleOnClick), true);
    public static readonly StyledProperty<bool> IsCheckedProperty = AvaloniaProperty.Register<AccentButton, bool>(nameof(IsChecked), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);
    /// <summary>After a click briefly show AlternateIcon in green (for example copy with a check).</summary>
    public static readonly StyledProperty<bool> ConfirmOnClickProperty = AvaloniaProperty.Register<AccentButton, bool>(nameof(ConfirmOnClick));
    public static readonly StyledProperty<bool> UseAlternateIconProperty = AvaloniaProperty.Register<AccentButton, bool>(nameof(UseAlternateIcon));

    private IBrush _fillBrush = Brushes.Transparent, _edgeBrush = Brushes.Transparent, _hoverFillBrush = Brushes.Transparent,
        _hoverEdgeBrush = Brushes.Transparent, _contentBrush = Brushes.White;
    private Color _iconColor = Neutral;
    private string? _iconPath, _labelText;
    private bool _hasIcon, _hasLabel, _showIcon;
    private string? _chevronPath;
    private double _iconSize = 14, _boxHeight = 28, _boxWidth = double.NaN, _fontSizeValue = 12;
    private Thickness _boxPadding = new(12, 0);
    private CornerRadius _boxCorner = new(4);
    private FontWeight _labelWeight = FontWeight.SemiBold;
    private bool _confirming;
    private DispatcherTimer? _confirmTimer;

    private bool _isOn;
    /// <summary>A switched-on toggle gets a line at the bottom: a shape, so it reads without telling colors apart.</summary>
    public static readonly DirectProperty<AccentButton, bool> IsOnProperty = AvaloniaProperty.RegisterDirect<AccentButton, bool>(nameof(IsOn), b => b._isOn);
    public bool IsOn => _isOn;
    private IBrush _markBrush = Brushes.Transparent;
    public static readonly DirectProperty<AccentButton, IBrush> MarkBrushProperty = AvaloniaProperty.RegisterDirect<AccentButton, IBrush>(nameof(MarkBrush), b => b._markBrush);
    public IBrush MarkBrush => _markBrush;
    public static readonly DirectProperty<AccentButton, IBrush> FillBrushProperty = AvaloniaProperty.RegisterDirect<AccentButton, IBrush>(nameof(FillBrush), b => b._fillBrush);
    public static readonly DirectProperty<AccentButton, IBrush> EdgeBrushProperty = AvaloniaProperty.RegisterDirect<AccentButton, IBrush>(nameof(EdgeBrush), b => b._edgeBrush);
    public static readonly DirectProperty<AccentButton, IBrush> HoverFillBrushProperty = AvaloniaProperty.RegisterDirect<AccentButton, IBrush>(nameof(HoverFillBrush), b => b._hoverFillBrush);
    public static readonly DirectProperty<AccentButton, IBrush> HoverEdgeBrushProperty = AvaloniaProperty.RegisterDirect<AccentButton, IBrush>(nameof(HoverEdgeBrush), b => b._hoverEdgeBrush);
    public static readonly DirectProperty<AccentButton, IBrush> ContentBrushProperty = AvaloniaProperty.RegisterDirect<AccentButton, IBrush>(nameof(ContentBrush), b => b._contentBrush);
    public static readonly DirectProperty<AccentButton, Color> IconColorProperty = AvaloniaProperty.RegisterDirect<AccentButton, Color>(nameof(IconColor), b => b._iconColor);
    public static readonly DirectProperty<AccentButton, string?> IconPathProperty = AvaloniaProperty.RegisterDirect<AccentButton, string?>(nameof(IconPath), b => b._iconPath);
    public static readonly DirectProperty<AccentButton, string?> LabelTextProperty = AvaloniaProperty.RegisterDirect<AccentButton, string?>(nameof(LabelText), b => b._labelText);
    public static readonly DirectProperty<AccentButton, string?> ChevronPathProperty = AvaloniaProperty.RegisterDirect<AccentButton, string?>(nameof(ChevronPath), b => b._chevronPath);
    public string? ChevronPath => _chevronPath;
    public static readonly DirectProperty<AccentButton, bool> ShowIconProperty = AvaloniaProperty.RegisterDirect<AccentButton, bool>(nameof(ShowIcon), b => b._showIcon);
    public bool ShowIcon => _showIcon;
    public static readonly DirectProperty<AccentButton, bool> HasIconProperty = AvaloniaProperty.RegisterDirect<AccentButton, bool>(nameof(HasIcon), b => b._hasIcon);
    public static readonly DirectProperty<AccentButton, bool> HasLabelProperty = AvaloniaProperty.RegisterDirect<AccentButton, bool>(nameof(HasLabel), b => b._hasLabel);
    public static readonly DirectProperty<AccentButton, double> IconSizeProperty = AvaloniaProperty.RegisterDirect<AccentButton, double>(nameof(IconSize), b => b._iconSize);
    public static readonly DirectProperty<AccentButton, double> BoxHeightProperty = AvaloniaProperty.RegisterDirect<AccentButton, double>(nameof(BoxHeight), b => b._boxHeight);
    public static readonly DirectProperty<AccentButton, double> BoxWidthProperty = AvaloniaProperty.RegisterDirect<AccentButton, double>(nameof(BoxWidth), b => b._boxWidth);
    public static readonly DirectProperty<AccentButton, double> LabelFontSizeProperty = AvaloniaProperty.RegisterDirect<AccentButton, double>(nameof(LabelFontSize), b => b._fontSizeValue);
    public static readonly DirectProperty<AccentButton, Thickness> BoxPaddingProperty = AvaloniaProperty.RegisterDirect<AccentButton, Thickness>(nameof(BoxPadding), b => b._boxPadding);

    public static readonly DirectProperty<AccentButton, CornerRadius> BoxCornerProperty = AvaloniaProperty.RegisterDirect<AccentButton, CornerRadius>(nameof(BoxCorner), b => b._boxCorner);
    public static readonly DirectProperty<AccentButton, FontWeight> LabelWeightProperty = AvaloniaProperty.RegisterDirect<AccentButton, FontWeight>(nameof(LabelWeight), b => b._labelWeight);
    public CornerRadius BoxCorner => _boxCorner;
    public FontWeight LabelWeight => _labelWeight;

    public Color? Accent { get => GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    public bool IsFilled { get => GetValue(IsFilledProperty); set => SetValue(IsFilledProperty, value); }
    public AccentButtonSize Size { get => GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public string? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public string? AlternateIcon { get => GetValue(AlternateIconProperty); set => SetValue(AlternateIconProperty, value); }
    public bool WhiteText { get => GetValue(WhiteTextProperty); set => SetValue(WhiteTextProperty, value); }
    public bool WhiteIcon { get => GetValue(WhiteIconProperty); set => SetValue(WhiteIconProperty, value); }
    public Color? IconTint { get => GetValue(IconTintProperty); set => SetValue(IconTintProperty, value); }
    public AccentButtonGroup Group { get => GetValue(GroupProperty); set => SetValue(GroupProperty, value); }
    public bool IsDropdown { get => GetValue(IsDropdownProperty); set => SetValue(IsDropdownProperty, value); }
    public bool IsBusy { get => GetValue(IsBusyProperty); set => SetValue(IsBusyProperty, value); }
    public bool IsToggle { get => GetValue(IsToggleProperty); set => SetValue(IsToggleProperty, value); }
    public bool ToggleOnClick { get => GetValue(ToggleOnClickProperty); set => SetValue(ToggleOnClickProperty, value); }
    public bool IsChecked { get => GetValue(IsCheckedProperty); set => SetValue(IsCheckedProperty, value); }
    public bool ConfirmOnClick { get => GetValue(ConfirmOnClickProperty); set => SetValue(ConfirmOnClickProperty, value); }
    public bool UseAlternateIcon { get => GetValue(UseAlternateIconProperty); set => SetValue(UseAlternateIconProperty, value); }

    public IBrush FillBrush => _fillBrush;
    public IBrush EdgeBrush => _edgeBrush;
    public IBrush HoverFillBrush => _hoverFillBrush;
    public IBrush HoverEdgeBrush => _hoverEdgeBrush;
    public IBrush ContentBrush => _contentBrush;
    public Color IconColor => _iconColor;
    public string? IconPath => _iconPath;
    public string? LabelText => _labelText;
    public bool HasIcon => _hasIcon;
    public bool HasLabel => _hasLabel;
    public double IconSize => _iconSize;
    public double BoxHeight => _boxHeight;
    public double BoxWidth => _boxWidth;
    public double LabelFontSize => _fontSizeValue;
    public Thickness BoxPadding => _boxPadding;

    static AccentButton()
    {
        AccentProperty.Changed.AddClassHandler<AccentButton>((b, _) => b.Recompute());
        IsFilledProperty.Changed.AddClassHandler<AccentButton>((b, _) => b.Recompute());
        SizeProperty.Changed.AddClassHandler<AccentButton>((b, _) => b.Recompute());
        IconProperty.Changed.AddClassHandler<AccentButton>((b, _) => b.Recompute());
        AlternateIconProperty.Changed.AddClassHandler<AccentButton>((b, _) => b.Recompute());
        UseAlternateIconProperty.Changed.AddClassHandler<AccentButton>((b, _) => b.Recompute());
        GroupProperty.Changed.AddClassHandler<AccentButton>((b, _) => b.Recompute());
        IsDropdownProperty.Changed.AddClassHandler<AccentButton>((b, _) => b.Recompute());
        IsBusyProperty.Changed.AddClassHandler<AccentButton>((b, _) => b.Recompute());
        IsToggleProperty.Changed.AddClassHandler<AccentButton>((b, _) => b.Recompute());
        IsCheckedProperty.Changed.AddClassHandler<AccentButton>((b, _) => b.Recompute());
        IsEnabledProperty.Changed.AddClassHandler<AccentButton>((b, _) => b.Recompute());
        WhiteTextProperty.Changed.AddClassHandler<AccentButton>((b, _) => b.Recompute());
        WhiteIconProperty.Changed.AddClassHandler<AccentButton>((b, _) => b.Recompute());
        IconTintProperty.Changed.AddClassHandler<AccentButton>((b, _) => b.Recompute());
        ContentProperty.Changed.AddClassHandler<AccentButton>((b, _) => b.Recompute());
    }

    public AccentButton()
    {
        Recompute();
    }

    // A checked toggle without its own Accent takes the app color in Recompute.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!IsToggle) return;
        SPainter.App.Services.AccentTheme.Changed += OnAccentChanged;
        Recompute();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        SPainter.App.Services.AccentTheme.Changed -= OnAccentChanged;
    }

    private void OnAccentChanged(string previous) => Recompute();

    protected override void OnClick()
    {
        if (IsBusy) return;
        if (IsToggle && ToggleOnClick) IsChecked = !IsChecked;
        base.OnClick();
        if (ConfirmOnClick && !string.IsNullOrEmpty(AlternateIcon))
        {
            _confirming = true;
            Recompute();
            _confirmTimer?.Stop();
            _confirmTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(AppConfig.Behavior.App.ConfirmIconMs) };
            _confirmTimer.Tick += (_, _) => { _confirmTimer?.Stop(); _confirming = false; Recompute(); };
            _confirmTimer.Start();
        }
    }

    private void Recompute()
    {
        var accent = Accent ?? Neutral;
        var filled = IsFilled;
        var enabled = IsEnabled;

        Color onFilled(Color bg) => Contrast(bg, DarkText) >= 4.5 ? DarkText : (Contrast(bg, DarkerText) >= Contrast(bg, LightText) ? DarkerText : LightText);
        // Matte: color only on filled buttons, the active tool (toggle with an Accent) and icons. Everything else is gray.
        var toolOn = IsToggle && IsChecked && Accent is not null;
        if (toolOn) filled = true;
        var chipOn = IsToggle && IsChecked && !filled;
        var ink = Token("ButtonQuietText");
        var quietFill = Token("ButtonQuietFill");
        IBrush fill, edge, content, hoverFill, hoverEdge2;
        Color iconColor;
        if (filled && (Accent is not null || IsChecked))
        {
            var text = onFilled(accent);
            iconColor = text;
            fill = edge = new SolidColorBrush(accent);
            content = new SolidColorBrush(text);
            hoverFill = hoverEdge2 = new SolidColorBrush(Hsl.Shift(accent, lightness: 1.15, saturation: 1));
        }
        else
        {
            var off = IsToggle && !chipOn;
            var text = off ? Token("ButtonQuietOff") : ink;
            iconColor = Accent is { } tone && !IsToggle ? EnsureContrast(tone, quietFill) : text;
            fill = chipOn ? new SolidColorBrush(Token("ButtonChipOn")) : new SolidColorBrush(Token(filled ? "ButtonQuietFilled" : "ButtonQuietFill"));
            // No Brushes.Transparent: fading from transparent white flashes.
            edge = chipOn ? new SolidColorBrush(Token("ButtonQuietHoverEdge"), 0) : new SolidColorBrush(Token("ButtonQuietEdge"));
            content = new SolidColorBrush(WhiteText || Accent is null || IsToggle ? text : iconColor);
            hoverFill = new SolidColorBrush(Token("ButtonQuietHoverFill"));
            hoverEdge2 = new SolidColorBrush(Token("ButtonQuietHoverEdge"));
        }
        if (IconTint is { } tint) iconColor = tint;
        if (_confirming && enabled) iconColor = Token("ButtonConfirm");

        SetAndRaise(IsOnProperty, ref _isOn, IsToggle && IsChecked);
        SetAndRaise(MarkBrushProperty, ref _markBrush, filled ? content : new SolidColorBrush(Token("ButtonMark")));
        SetAndRaise(FillBrushProperty, ref _fillBrush, fill);
        SetAndRaise(EdgeBrushProperty, ref _edgeBrush, edge);
        SetAndRaise(HoverFillBrushProperty, ref _hoverFillBrush, hoverFill);
        SetAndRaise(HoverEdgeBrushProperty, ref _hoverEdgeBrush, hoverEdge2);
        SetAndRaise(ContentBrushProperty, ref _contentBrush, content);
        SetAndRaise(IconColorProperty, ref _iconColor, iconColor);
        SetAndRaise(LabelWeightProperty, ref _labelWeight, filled ? FontWeight.SemiBold : FontWeight.Medium);
        SetAndRaise(BoxCornerProperty, ref _boxCorner, Group switch
        {
            AccentButtonGroup.Start => new CornerRadius(Look.Radius, 0, 0, Look.Radius),
            AccentButtonGroup.Middle => new CornerRadius(0),
            AccentButtonGroup.End => new CornerRadius(0, Look.Radius, Look.Radius, 0),
            _ => new CornerRadius(Look.Radius),
        });

        var iconName = (UseAlternateIcon || _confirming) && !string.IsNullOrEmpty(AlternateIcon) ? AlternateIcon : Icon;
        var asm = typeof(AccentButton).Assembly.GetName().Name;
        SetAndRaise(IconPathProperty, ref _iconPath, string.IsNullOrEmpty(iconName) ? null : $"avares://{asm}/Assets/icons/{iconName}.svg");
        SetAndRaise(HasIconProperty, ref _hasIcon, !string.IsNullOrEmpty(iconName) || IsBusy);
        SetAndRaise(ChevronPathProperty, ref _chevronPath, IsDropdown ? $"avares://{asm}/Assets/icons/chevron-down.svg" : null);
        SetAndRaise(ShowIconProperty, ref _showIcon, !string.IsNullOrEmpty(iconName) && !IsBusy);

        var label = Content as string ?? (Content is null ? null : Content.ToString());
        SetAndRaise(LabelTextProperty, ref _labelText, label);
        SetAndRaise(HasLabelProperty, ref _hasLabel, !string.IsNullOrEmpty(label));

        var (height, font, icon, pad) = Size switch
        {
            AccentButtonSize.Small => (Look.SmallHeight, Look.SmallFont, Look.SmallIcon, Look.SmallPadding),
            AccentButtonSize.Big => (Look.BigHeight, Look.BigFont, Look.BigIcon, Look.BigPadding),
            _ => (Look.Height, Look.Font, Look.Icon, Look.Padding),
        };
        SetAndRaise(BoxHeightProperty, ref _boxHeight, height);
        SetAndRaise(LabelFontSizeProperty, ref _fontSizeValue, font);
        SetAndRaise(IconSizeProperty, ref _iconSize, icon);
        var iconOnly = !_hasLabel;
        SetAndRaise(BoxWidthProperty, ref _boxWidth, iconOnly ? height : double.NaN);
        SetAndRaise(BoxPaddingProperty, ref _boxPadding, iconOnly ? new Thickness(0) : new Thickness(pad, 0));
    }

    private static double Rel(Color c)
    {
        static double L(byte v) { var x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
    }

    private static double Contrast(Color a, Color b)
    {
        var x = Rel(a); var y = Rel(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary>Lightens the color (same hue) until it reaches WCAG AA contrast (4.5) on the background.</summary>
    private static Color EnsureContrast(Color c, Color bg)
    {
        for (var i = 0; i < 20 && Contrast(c, bg) < 4.5; i++)
            c = Hsl.Shift(c, lightness: 1.12, saturation: 1.0);
        return c;
    }


    private static class Hsl
    {
        /// <summary>Scales lightness and saturation.</summary>
        public static Color Shift(Color c, double lightness, double saturation)
        {
            var (h, s, l) = ToHsl(c);
            return FromHsl(h, Math.Clamp(s * saturation + (saturation > 1 ? 0.05 : 0), 0, 1), Math.Clamp(l * lightness, 0, 1));
        }

        private static (double H, double S, double L) ToHsl(Color c)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            var max = Math.Max(r, Math.Max(g, b));
            var min = Math.Min(r, Math.Min(g, b));
            var l = (max + min) / 2;
            if (max == min) return (0, 0, l);
            var d = max - min;
            var s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            double h;
            if (max == r) h = (g - b) / d + (g < b ? 6 : 0);
            else if (max == g) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            return (h / 6, s, l);
        }

        private static Color FromHsl(double h, double s, double l)
        {
            if (s == 0) { var v = (byte)Math.Round(l * 255); return Color.FromRgb(v, v, v); }
            var q = l < 0.5 ? l * (1 + s) : l + s - l * s;
            var p = 2 * l - q;
            byte Channel(double t)
            {
                if (t < 0) t += 1;
                if (t > 1) t -= 1;
                var x = t < 1.0 / 6 ? p + (q - p) * 6 * t
                    : t < 0.5 ? q
                    : t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6
                    : p;
                return (byte)Math.Round(x * 255);
            }
            return Color.FromRgb(Channel(h + 1.0 / 3), Channel(h), Channel(h - 1.0 / 3));
        }
    }
}
