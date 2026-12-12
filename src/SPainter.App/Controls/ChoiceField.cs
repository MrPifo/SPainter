using System.Collections;
using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Data;

namespace SPainter.App.Controls;

/// <summary>Standard choice row: label and an AccentComboBox. Template in Theme/Controls.axaml.</summary>
public class ChoiceField : TemplatedControl
{
    public static readonly StyledProperty<string?> LabelProperty = AvaloniaProperty.Register<ChoiceField, string?>(nameof(Label));
    public static readonly StyledProperty<IEnumerable?> ItemsSourceProperty = AvaloniaProperty.Register<ChoiceField, IEnumerable?>(nameof(ItemsSource));
    public static readonly StyledProperty<object?> SelectedItemProperty = AvaloniaProperty.Register<ChoiceField, object?>(nameof(SelectedItem), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<string?> PlaceholderTextProperty = AvaloniaProperty.Register<ChoiceField, string?>(nameof(PlaceholderText));

    /// <summary>Optional explanation, shown as (i) icon with tooltip after the label.</summary>
    public static readonly StyledProperty<string?> TipProperty = AvaloniaProperty.Register<ChoiceField, string?>(nameof(Tip));
    public string? Tip { get => GetValue(TipProperty); set => SetValue(TipProperty, value); }

    public string? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public IEnumerable? ItemsSource { get => GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }
    public object? SelectedItem { get => GetValue(SelectedItemProperty); set => SetValue(SelectedItemProperty, value); }
    public string? PlaceholderText { get => GetValue(PlaceholderTextProperty); set => SetValue(PlaceholderTextProperty, value); }
}
