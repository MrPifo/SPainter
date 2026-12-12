using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Data;

namespace SPainter.App.Controls;

/// <summary>
/// Standard number row: label, slider and number box. Slider drags raise Thumb.DragStarted/DragCompleted,
/// so a parent can turn one drag into one undo step. Template in Theme/Controls.axaml.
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

    public string? Tip { get => GetValue(TipProperty); set => SetValue(TipProperty, value); }
    public bool IsInteger { get => GetValue(IsIntegerProperty); set => SetValue(IsIntegerProperty, value); }
    /// <summary>Slider tick spacing (1 for integers).</summary>
    public double Step => IsInteger ? 1 : 0.001;

    static ParameterRow()
    {
        ValueProperty.Changed.AddClassHandler<ParameterRow>((r, e) =>
        {
            if (r.IsInteger && e.NewValue is double v && v != Math.Round(v)) r.Value = Math.Round(v);
        });
        IsIntegerProperty.Changed.AddClassHandler<ParameterRow>((r, _) => { r.RaisePropertyChanged(StepProperty, 0, r.Step); if (r.IsInteger) r.Value = Math.Round(r.Value); });
    }

    public string? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
}
