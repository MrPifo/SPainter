using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace SPainter.App.Controls;

public enum HeaderKind { Section, Title }

/// <summary>
/// Standard heading inside panels and dialogs. Section: 11, bold, UPPERCASE, muted (AditoHub rule).
/// Title: 13, semibold, strong text (for example the selected layer name). Template in Theme/Controls.axaml.
/// </summary>
public class SectionHeader : TemplatedControl
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<SectionHeader, string?>(nameof(Text));
    public static readonly StyledProperty<HeaderKind> KindProperty = AvaloniaProperty.Register<SectionHeader, HeaderKind>(nameof(Kind));

    string? _shown;
    public static readonly DirectProperty<SectionHeader, string?> ShownTextProperty = AvaloniaProperty.RegisterDirect<SectionHeader, string?>(nameof(ShownText), h => h._shown);

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public HeaderKind Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public string? ShownText => _shown;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty || change.Property == KindProperty)
        {
            PseudoClasses.Set(":title", Kind == HeaderKind.Title);
            SetAndRaise(ShownTextProperty, ref _shown, Kind == HeaderKind.Section ? Text?.ToUpperInvariant() : Text);
        }
    }
}
