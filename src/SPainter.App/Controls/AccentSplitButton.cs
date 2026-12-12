using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;

namespace SPainter.App.Controls;

/// <summary>
/// Button with a dropdown arrow built in (two joined <see cref="AccentButton"/>s). The left part runs the action at once,
/// the arrow on the right opens <see cref="Flyout"/> (usually a MenuFlyout with the options).
/// Same look properties as AccentButton: Content, Icon, Size, Accent, IsFilled.
/// </summary>
public class AccentSplitButton : Decorator
{
    public static readonly RoutedEvent<RoutedEventArgs> ClickEvent = RoutedEvent.Register<AccentSplitButton, RoutedEventArgs>(nameof(Click), RoutingStrategies.Bubble);
    public static readonly StyledProperty<object?> ContentProperty = AvaloniaProperty.Register<AccentSplitButton, object?>(nameof(Content));
    public static readonly StyledProperty<string?> IconProperty = AvaloniaProperty.Register<AccentSplitButton, string?>(nameof(Icon));
    public static readonly StyledProperty<AccentButtonSize> SizeProperty = AvaloniaProperty.Register<AccentSplitButton, AccentButtonSize>(nameof(Size), AccentButtonSize.Medium);
    public static readonly StyledProperty<Avalonia.Media.Color?> AccentProperty = AvaloniaProperty.Register<AccentSplitButton, Avalonia.Media.Color?>(nameof(Accent));
    public static readonly StyledProperty<bool> IsFilledProperty = AvaloniaProperty.Register<AccentSplitButton, bool>(nameof(IsFilled));
    public static readonly StyledProperty<ICommand?> CommandProperty = AvaloniaProperty.Register<AccentSplitButton, ICommand?>(nameof(Command));
    /// <summary>Opened by the arrow. Typically a MenuFlyout.</summary>
    public static readonly StyledProperty<FlyoutBase?> FlyoutProperty = AvaloniaProperty.Register<AccentSplitButton, FlyoutBase?>(nameof(Flyout));
    /// <summary>Tooltip of the arrow part.</summary>
    public static readonly StyledProperty<string?> ArrowTipProperty = AvaloniaProperty.Register<AccentSplitButton, string?>(nameof(ArrowTip), "Options");

    readonly AccentButton _main = new() { Group = AccentButtonGroup.Start };
    readonly AccentButton _arrow = new() { Group = AccentButtonGroup.End, Icon = "chevron-down" };

    public event EventHandler<RoutedEventArgs>? Click { add => AddHandler(ClickEvent, value); remove => RemoveHandler(ClickEvent, value); }
    public object? Content { get => GetValue(ContentProperty); set => SetValue(ContentProperty, value); }
    public string? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public AccentButtonSize Size { get => GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public Avalonia.Media.Color? Accent { get => GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    public bool IsFilled { get => GetValue(IsFilledProperty); set => SetValue(IsFilledProperty, value); }
    public ICommand? Command { get => GetValue(CommandProperty); set => SetValue(CommandProperty, value); }
    public FlyoutBase? Flyout { get => GetValue(FlyoutProperty); set => SetValue(FlyoutProperty, value); }
    public string? ArrowTip { get => GetValue(ArrowTipProperty); set => SetValue(ArrowTipProperty, value); }

    public AccentSplitButton()
    {
        // Spacing -1 lets the two edges overlap into one line (the button group rule).
        Child = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = -1, Children = { _main, _arrow } };
        _main.Click += (_, _) => RaiseEvent(new RoutedEventArgs(ClickEvent));
        _arrow.Click += (_, _) => Flyout?.ShowAt(this);
        Sync();
    }

    static AccentSplitButton()
    {
        ContentProperty.Changed.AddClassHandler<AccentSplitButton>((b, _) => b.Sync());
        IconProperty.Changed.AddClassHandler<AccentSplitButton>((b, _) => b.Sync());
        SizeProperty.Changed.AddClassHandler<AccentSplitButton>((b, _) => b.Sync());
        AccentProperty.Changed.AddClassHandler<AccentSplitButton>((b, _) => b.Sync());
        IsFilledProperty.Changed.AddClassHandler<AccentSplitButton>((b, _) => b.Sync());
        CommandProperty.Changed.AddClassHandler<AccentSplitButton>((b, _) => b.Sync());
        ArrowTipProperty.Changed.AddClassHandler<AccentSplitButton>((b, _) => b.Sync());
    }

    void Sync()
    {
        foreach (var b in new[] { _main, _arrow }) { b.Size = Size; b.Accent = Accent; b.IsFilled = IsFilled; }
        _main.Content = Content; _main.Icon = Icon; _main.Command = Command;
        ToolTip.SetTip(_arrow, ArrowTip);
    }
}
