using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;

namespace SPainter.App.Controls;

/// <summary>
/// Standard color row: label, swatch and hex box, with an optional error line. A click on the swatch opens the
/// color picker (wheel, RGB/HSV components, alpha, hex). Template in Theme/Controls.axaml.
/// </summary>
public class ColorField : TemplatedControl
{
    public static readonly StyledProperty<string?> LabelProperty = AvaloniaProperty.Register<ColorField, string?>(nameof(Label));
    public static readonly StyledProperty<Color> ColorProperty = AvaloniaProperty.Register<ColorField, Color>(nameof(Color));
    public static readonly StyledProperty<string?> HexProperty = AvaloniaProperty.Register<ColorField, string?>(nameof(Hex), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<string?> ErrorProperty = AvaloniaProperty.Register<ColorField, string?>(nameof(Error));
    /// <summary>Shows the alpha slider in the picker and writes #RRGGBBAA when alpha is not 1.</summary>
    public static readonly StyledProperty<bool> IsAlphaEnabledProperty = AvaloniaProperty.Register<ColorField, bool>(nameof(IsAlphaEnabled), true);

    IBrush _swatch = Brushes.Transparent;
    bool _hasError, _syncing;
    Border? _swatchPart;
    Flyout? _flyout;
    ColorView? _picker;
    public static readonly DirectProperty<ColorField, IBrush> SwatchBrushProperty = AvaloniaProperty.RegisterDirect<ColorField, IBrush>(nameof(SwatchBrush), f => f._swatch);
    public static readonly DirectProperty<ColorField, bool> HasErrorProperty = AvaloniaProperty.RegisterDirect<ColorField, bool>(nameof(HasError), f => f._hasError);

    public string? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public Color Color { get => GetValue(ColorProperty); set => SetValue(ColorProperty, value); }
    public string? Hex { get => GetValue(HexProperty); set => SetValue(HexProperty, value); }
    public string? Error { get => GetValue(ErrorProperty); set => SetValue(ErrorProperty, value); }
    public bool IsAlphaEnabled { get => GetValue(IsAlphaEnabledProperty); set => SetValue(IsAlphaEnabledProperty, value); }
    public IBrush SwatchBrush => _swatch;
    public bool HasError => _hasError;

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (_swatchPart != null) _swatchPart.PointerPressed -= OnSwatchPressed;
        _swatchPart = e.NameScope.Find<Border>("PART_Swatch");
        if (_swatchPart != null) _swatchPart.PointerPressed += OnSwatchPressed;
    }

    void OnSwatchPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || _swatchPart == null) return;
        e.Handled = true;
        OpenPicker();
    }

    /// <summary>Opens the color picker at the swatch. Returns the picker (for UI snapshots).</summary>
    public Control? OpenPicker()
    {
        if (_swatchPart == null) return null;
        EnsureFlyout();
        _picker!.IsAlphaEnabled = IsAlphaEnabled;
        _alpha!.IsVisible = IsAlphaEnabled;
        SetParts((TryParseHex(Hex) ?? Color).ToHsv());
        _flyout!.ShowAt(_swatchPart);
        return _picker;
    }

    void EnsureFlyout()
    {
        if (_flyout != null) return;
        // Wheel (hue/saturation) with value and alpha sliders on top, components (RGB/HSV, hex) below: all visible at once.
        _wheel = new ColorSpectrum { Shape = ColorSpectrumShape.Ring, Components = ColorSpectrumComponents.HueSaturation, Width = 220, Height = 220 };
        _value = new ColorSlider { Orientation = Avalonia.Layout.Orientation.Vertical, ColorComponent = ColorComponent.Component3, ColorModel = ColorModel.Hsva, IsAlphaVisible = false, IsPerceptive = false, Width = 18, Height = 220, Margin = new Thickness(10, 0, 0, 0) };
        _alpha = new ColorSlider { Orientation = Avalonia.Layout.Orientation.Vertical, ColorComponent = ColorComponent.Alpha, ColorModel = ColorModel.Hsva, Width = 18, Height = 220, Margin = new Thickness(8, 0, 0, 0) };
        _picker = new ColorView
        {
            IsColorSpectrumVisible = false,
            IsColorPaletteVisible = false,
            IsColorComponentsVisible = true,
            IsColorModelVisible = true,
            IsComponentTextInputVisible = true,
            IsHexInputVisible = true,
            IsAccentColorsVisible = false,
            IsColorPreviewVisible = true,
            MinWidth = 340,
        };
        var top = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, Children = { _wheel, _value, _alpha } };
        _wheel.ColorChanged += (_, _) => FromPart(_wheel.HsvColor);
        _value.ColorChanged += (_, _) => FromPart(_value.HsvColor);
        _alpha.ColorChanged += (_, _) => FromPart(_alpha.HsvColor);
        _picker.ColorChanged += (_, _) => FromPart(_picker.HsvColor);
        _flyout = new Flyout
        {
            Content = new StackPanel { Spacing = 10, Margin = new Thickness(4), Children = { top, _picker } },
            Placement = PlacementMode.LeftEdgeAlignedTop,
            ShowMode = FlyoutShowMode.Standard,
        };
    }

    ColorSpectrum? _wheel;
    ColorSlider? _value, _alpha;

    /// <summary>One part changed: update the others (HSV keeps the hue when saturation or value is 0) and the hex.</summary>
    void FromPart(HsvColor hsv)
    {
        if (_syncing) return;
        SetParts(hsv);
        Hex = ToHex(hsv.ToRgb(), IsAlphaEnabled);
    }

    void SetParts(HsvColor hsv)
    {
        _syncing = true;
        try
        {
            if (_wheel!.HsvColor != hsv) _wheel.HsvColor = hsv;
            if (_value!.HsvColor != hsv) _value.HsvColor = hsv;
            if (_alpha!.HsvColor != hsv) _alpha.HsvColor = hsv;
            if (_picker!.HsvColor != hsv) _picker.HsvColor = hsv;
        }
        finally { _syncing = false; }
    }

    /// <summary>"#RRGGBB" or "#RRGGBBAA" (sRGB), the format of the hex box and the document.</summary>
    static string ToHex(Color c, bool alpha) => alpha && c.A != 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}{c.A:X2}" : $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    static Color? TryParseHex(string? hex)
    {
        var s = hex?.Trim().TrimStart('#') ?? "";
        if (s.Length is not (6 or 8) || !uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return null;
        if (s.Length == 6) v = (v << 8) | 0xFF;
        return Color.FromArgb((byte)(v & 0xFF), (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ColorProperty) SetAndRaise(SwatchBrushProperty, ref _swatch, new SolidColorBrush(Color));
        else if (change.Property == ErrorProperty) SetAndRaise(HasErrorProperty, ref _hasError, !string.IsNullOrEmpty(Error));
        else if (change.Property == HexProperty && !_syncing && _picker != null && _flyout?.IsOpen == true && TryParseHex(Hex) is { } c && c != _picker.Color)
            SetParts(c.ToHsv()); // typed into the row's hex box while the picker is open
    }
}
