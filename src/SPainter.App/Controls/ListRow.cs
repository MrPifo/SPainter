using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;

namespace SPainter.App.Controls;

/// <summary>
/// Standard list row (layers, texture sets, library items): optional on/off box, title, muted detail on the right.
/// Template in Theme/Controls.axaml.
/// </summary>
public class ListRow : TemplatedControl
{
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<ListRow, string?>(nameof(Title));
    public static readonly StyledProperty<string?> DetailProperty = AvaloniaProperty.Register<ListRow, string?>(nameof(Detail));
    public static readonly StyledProperty<bool> ShowToggleProperty = AvaloniaProperty.Register<ListRow, bool>(nameof(ShowToggle));
    public static readonly StyledProperty<bool> IsOnProperty = AvaloniaProperty.Register<ListRow, bool>(nameof(IsOn), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<string?> ToggleTipProperty = AvaloniaProperty.Register<ListRow, string?>(nameof(ToggleTip), "Visible");

    public static readonly StyledProperty<bool> UseEyeProperty = AvaloniaProperty.Register<ListRow, bool>(nameof(UseEye));
    /// <summary>Shows the on/off switch as an eye (layers) instead of a check box.</summary>
    public bool UseEye { get => GetValue(UseEyeProperty); set => SetValue(UseEyeProperty, value); }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == UseEyeProperty || change.Property == ShowToggleProperty) PseudoClasses.Set(":eye", UseEye && ShowToggle);
    }

    public static readonly StyledProperty<string?> IconProperty = AvaloniaProperty.Register<ListRow, string?>(nameof(Icon));
    /// <summary>Optional type icon before the title ("/Assets/icons/x.svg").</summary>
    public string? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }

    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Detail { get => GetValue(DetailProperty); set => SetValue(DetailProperty, value); }
    public bool ShowToggle { get => GetValue(ShowToggleProperty); set => SetValue(ShowToggleProperty, value); }
    public bool IsOn { get => GetValue(IsOnProperty); set => SetValue(IsOnProperty, value); }
    public string? ToggleTip { get => GetValue(ToggleTipProperty); set => SetValue(ToggleTipProperty, value); }
}
