using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace SPainter.App.Controls;

public enum InfoTipKind { Info, Warning }

/// <summary>
/// Small (i) icon with the explanation as tooltip. The standard way to explain something in SPainter:
/// no running text in panels, only this icon where an explanation really helps. Warning = amber triangle, for hints
/// the user should notice (for example a rebake is needed). Template in Theme/Controls.axaml.
/// </summary>
public class InfoTip : TemplatedControl
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<InfoTip, string?>(nameof(Text));
    /// <summary>Optional bold first line of the tooltip.</summary>
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<InfoTip, string?>(nameof(Title));
    public static readonly StyledProperty<InfoTipKind> KindProperty = AvaloniaProperty.Register<InfoTip, InfoTipKind>(nameof(Kind));

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public InfoTipKind Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == KindProperty) PseudoClasses.Set(":warning", Kind == InfoTipKind.Warning);
        if (change.Property == TextProperty || change.Property == TitleProperty) Rebuild();
    }

    /// <summary>Tooltip content: optional bold title, then the text, wrapped at a readable width.</summary>
    void Rebuild()
    {
        if (string.IsNullOrWhiteSpace(Text) && string.IsNullOrWhiteSpace(Title)) { ToolTip.SetTip(this, null); return; }
        var panel = new StackPanel { Spacing = 3, MaxWidth = 300 };
        if (!string.IsNullOrWhiteSpace(Title)) panel.Children.Add(new TextBlock { Text = Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(Text)) panel.Children.Add(new TextBlock { Text = Text, TextWrapping = TextWrapping.Wrap, LineHeight = 17, HorizontalAlignment = HorizontalAlignment.Left });
        ToolTip.SetTip(this, panel);
        ToolTip.SetShowDelay(this, 250);
    }
}
