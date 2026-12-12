using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using SPainter.App.Services;
using SPainter.App.ViewModels;

namespace SPainter.App.Controls;

/// <summary>
/// Standard color row: label, swatch and hex box, with an optional error line. A click on the swatch opens the
/// <see cref="ColorPickerPanel"/>. Template in Theme/Controls.axaml.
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
    bool _hasError;
    Border? _swatchPart;
    Flyout? _flyout;
    ColorPickerPanel? _picker;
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
        _picker.Show((TryParseHex(Hex) ?? Color).ToHsv());
        _flyout!.ShowAt(_swatchPart);
        return _picker;
    }

    void EnsureFlyout()
    {
        if (_flyout != null) return;
        _picker = new ColorPickerPanel();
        _picker.Changed += hsv => Hex = ToHex(hsv.ToRgb(), IsAlphaEnabled);
        var content = new Border { Child = _picker };
        // One drag in the picker is one undo step.
        content.AddHandler(PointerPressedEvent, (_, _) => (DataContext as IDragEdit)?.BeginDrag(), RoutingStrategies.Tunnel);
        content.AddHandler(PointerReleasedEvent, (_, _) => EndDrag(), RoutingStrategies.Bubble, handledEventsToo: true);
        content.AddHandler(PointerCaptureLostEvent, (_, _) => EndDrag(), RoutingStrategies.Bubble, handledEventsToo: true);
        _flyout = new Flyout
        {
            Content = content,
            Placement = PlacementMode.LeftEdgeAlignedTop,
            ShowMode = FlyoutShowMode.Standard,
        };
        // The popup is its own window: window shortcuts do not reach it, so Undo/Redo is passed on here.
        _flyout.Opened += (_, _) =>
        {
            // After the flyout focused its first box.
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _picker.Focus(), Avalonia.Threading.DispatcherPriority.Input);
            if (TopLevel.GetTopLevel(content) is not { } popup || popup == TopLevel.GetTopLevel(this)) return;
            popup.RemoveHandler(KeyDownEvent, OnPickerKey);
            popup.AddHandler(KeyDownEvent, OnPickerKey);
        };
        _flyout.Closed += (_, _) => EndDrag();
    }
    void EndDrag() => (DataContext as IDragEdit)?.EndDrag();
    void OnPickerKey(object? sender, KeyEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not IShortcutHandler window || Shortcuts.Find(window, e) is not { } id || id is not ("edit.undo" or "edit.redo")) return;
        window.RunShortcut(id);
        e.Handled = true;
    }

    /// <summary>"#RRGGBB" or "#RRGGBBAA" (sRGB), the format of the hex box and the document.</summary>
    internal static string ToHex(Color c, bool alpha) => alpha && c.A != 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}{c.A:X2}" : $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    internal static Color? TryParseHex(string? hex)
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
        else if (change.Property == HexProperty && _picker != null && _flyout?.IsOpen == true && TryParseHex(Hex) is { } c && c != _picker.Current)
            _picker.Show(c.ToHsv()); // typed into the row's hex box, or undo while the picker is open
    }
}
