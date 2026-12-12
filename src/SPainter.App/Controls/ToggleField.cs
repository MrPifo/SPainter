using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Data;

namespace SPainter.App.Controls;

/// <summary>Standard on/off row: label and a check box. Template in Theme/Controls.axaml.</summary>
public class ToggleField : TemplatedControl
{
    public static readonly StyledProperty<string?> LabelProperty = AvaloniaProperty.Register<ToggleField, string?>(nameof(Label));
    public static readonly StyledProperty<bool> IsOnProperty = AvaloniaProperty.Register<ToggleField, bool>(nameof(IsOn), defaultBindingMode: BindingMode.TwoWay);

    public string? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public bool IsOn { get => GetValue(IsOnProperty); set => SetValue(IsOnProperty, value); }
}
