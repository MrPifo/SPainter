using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SPainter.App.Controls;

namespace SPainter.App.Services;

/// <summary>App-wide rule: a click anywhere outside the focused input field takes the focus from it.</summary>
static class FocusRelease
{
    public static void Install() => InputElement.PointerPressedEvent.AddClassHandler<Window>((window, e) =>
    {
        if (window.FocusManager?.GetFocusedElement() is not (Visual input and (TextBox or ShortcutField))) return;
        // Popups of the field (context menu) route their clicks here too; those are not "outside".
        if (e.Source is not Visual source || TopLevel.GetTopLevel(source) != window) return;
        if (source == input || input.IsVisualAncestorOf(source)) return;
        window.FocusManager.Focus(null);
    }, RoutingStrategies.Tunnel, handledEventsToo: true);
}
