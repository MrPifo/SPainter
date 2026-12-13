using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace SPainter.App.Controls;

/// <summary>
/// Standard number row: label, slider and number box. Slider drags raise Thumb.DragStarted/DragCompleted,
/// so a parent can turn one drag into one undo step. Template in Theme/Controls.axaml.
/// The slider only writes back values the user set: its range clamp (e.g. while a recycled row gets new limits) never reaches the document.
/// </summary>
public class ParameterRow : TemplatedControl
{
    public static readonly StyledProperty<string?> LabelProperty = AvaloniaProperty.Register<ParameterRow, string?>(nameof(Label));
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<ParameterRow, double>(nameof(Value), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<double> MinimumProperty = AvaloniaProperty.Register<ParameterRow, double>(nameof(Minimum));
    public static readonly StyledProperty<double> MaximumProperty = AvaloniaProperty.Register<ParameterRow, double>(nameof(Maximum), 1);

    /// <summary>Optional explanation, shown as (i) icon with tooltip after the label.</summary>
    public static readonly StyledProperty<string?> TipProperty = AvaloniaProperty.Register<ParameterRow, string?>(nameof(Tip));
    /// <summary>Whole numbers only (slider snaps, typed values are rounded).</summary>
    public static readonly StyledProperty<bool> IsIntegerProperty = AvaloniaProperty.Register<ParameterRow, bool>(nameof(IsInteger));
    public static readonly DirectProperty<ParameterRow, double> StepProperty = AvaloniaProperty.RegisterDirect<ParameterRow, double>(nameof(Step), r => r.IsInteger ? 1 : 0.001);

    Slider? _slider;
    bool _pressed;

    public string? Tip { get => GetValue(TipProperty); set => SetValue(TipProperty, value); }
    public bool IsInteger { get => GetValue(IsIntegerProperty); set => SetValue(IsIntegerProperty, value); }
    /// <summary>Slider tick spacing (1 for integers).</summary>
    public double Step => IsInteger ? 1 : 0.001;

    static ParameterRow()
    {
        ValueProperty.Changed.AddClassHandler<ParameterRow>((r, e) =>
        {
            if (r.IsInteger && e.NewValue is double v && v != Math.Round(v)) r.Value = Math.Round(v);
            r.PushToSlider();
        });
        IsIntegerProperty.Changed.AddClassHandler<ParameterRow>((r, _) => { r.RaisePropertyChanged(StepProperty, 0, r.Step); if (r.IsInteger) r.Value = Math.Round(r.Value); });
    }

    public string? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (_slider != null)
        {
            _slider.PropertyChanged -= OnSliderChanged;
            _slider.RemoveHandler(PointerPressedEvent, OnSliderPressed);
            _slider.RemoveHandler(PointerReleasedEvent, OnSliderReleased);
            _slider.RemoveHandler(PointerCaptureLostEvent, OnSliderCaptureLost);
        }
        _slider = e.NameScope.Find<Slider>("PART_Slider");
        if (_slider == null) return;
        _slider.PropertyChanged += OnSliderChanged;
        _slider.AddHandler(PointerPressedEvent, OnSliderPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        _slider.AddHandler(PointerReleasedEvent, OnSliderReleased, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        _slider.AddHandler(PointerCaptureLostEvent, OnSliderCaptureLost, RoutingStrategies.Bubble, handledEventsToo: true);
        PushToSlider();
    }

    void PushToSlider() { if (_slider != null) _slider.Value = Value; }
    void OnSliderPressed(object? sender, PointerPressedEventArgs e) => _pressed = true;
    void OnSliderReleased(object? sender, PointerReleasedEventArgs e) => _pressed = false;
    void OnSliderCaptureLost(object? sender, PointerCaptureLostEventArgs e) => _pressed = false;

    void OnSliderChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == RangeBase.MinimumProperty || e.Property == RangeBase.MaximumProperty) { PushToSlider(); return; }
        if (e.Property != RangeBase.ValueProperty || _slider == null) return;
        // Only drags, clicks and arrow keys count; a clamp to the slider's range does not.
        if ((_pressed || _slider.IsKeyboardFocusWithin) && _slider.Value != Value) Value = _slider.Value;
    }
}
