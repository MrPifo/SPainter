using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using SPainter.Core.Config;

namespace SPainter.App.Controls;

public enum ToastKind { Success, Info, Error }

/// <summary>
/// Short messages that appear over the window and leave on their own (a click closes them early). Place one host per window
/// on top of its content and call <see cref="Show"/> from anywhere on the UI thread. Look: Border.toast in Theme/Styles.axaml.
/// </summary>
public class ToastHost : StackPanel
{
    static event Action<string, ToastKind>? Requested;

    public ToastHost()
    {
        Spacing = 8;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Bottom;
        Margin = new Thickness(0, 0, 16, 16);
    }
    public static void Show(string message, ToastKind kind = ToastKind.Success) => Requested?.Invoke(message, kind);
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); Requested += Add; }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { Requested -= Add; base.OnDetachedFromVisualTree(e); }
    void Add(string message, ToastKind kind)
    {
        var (icon, color) = kind switch { ToastKind.Success => ("check", "StatusOkColor"), ToastKind.Error => ("triangle-alert", "StatusErrorColor"), _ => ("info", "TextIconColor") };
        var glyph = new LucideIcon { Path = $"/Assets/icons/{icon}.svg", Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center };
        glyph[!LucideIcon.CurrentColorProperty] = this.GetResourceObservable(color).ToBinding();
        var text = new TextBlock { Text = message, VerticalAlignment = VerticalAlignment.Center };
        var toast = new Border
        {
            Classes = { "toast" }, HorizontalAlignment = HorizontalAlignment.Right,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { glyph, text } },
        };
        toast.PointerPressed += (_, _) => Leave(toast);
        Children.Add(toast);
        Dispatcher.UIThread.Post(() => toast.Classes.Add("shown"), DispatcherPriority.Background);
        // Errors stay longer: there is more to read.
        var time = AppConfig.Style.Motion.ToastMs * (kind == ToastKind.Error ? 2 : 1);
        DispatcherTimer.RunOnce(() => Leave(toast), TimeSpan.FromMilliseconds(time));
    }
    void Leave(Border toast)
    {
        if (!toast.Classes.Remove("shown")) return;
        DispatcherTimer.RunOnce(() => Children.Remove(toast), TimeSpan.FromMilliseconds(AppConfig.Style.Motion.PopupFadeMs));
    }
}
