using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SPainter.App.Services;

namespace SPainter.App.Controls;

/// <summary>
/// Shows a key combination. A click starts listening; the next key (with Ctrl, Shift, Alt) is the new one. Nothing can be
/// typed into it. Esc or a click elsewhere keeps the old value, Delete or Backspace clears it.
/// </summary>
public class ShortcutField : AccentButton
{
    protected override Type StyleKeyOverride => typeof(AccentButton);

    string _gesture = "";
    IDisposable? _accent;
    bool _swallowKeyUp;

    /// <summary>The stored gesture ("Ctrl+S"), empty = not set.</summary>
    public string Gesture { get => _gesture; set { _gesture = value; Content = Shortcuts.Display(value); } }
    public bool IsListening { get; private set; }
    /// <summary>The user pressed a new combination (or cleared it).</summary>
    public event Action<ShortcutField>? Captured;

    public ShortcutField()
    {
        Size = AccentButtonSize.Small;
        Classes.Add("noScale");
        AddHandler(KeyDownEvent, OnCaptureKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnCaptureKeyUp, RoutingStrategies.Tunnel);
        LostFocus += (_, _) => StopListening();
    }

    protected override void OnClick()
    {
        base.OnClick();
        StartListening();
    }

    public void StartListening()
    {
        Focus();
        IsListening = true;
        _accent ??= Bind(AccentProperty, this.GetResourceObservable("AccentColor"));
        Content = "Press keys…";
    }

    public void StopListening()
    {
        if (!IsListening) return;
        IsListening = false;
        _accent?.Dispose();
        _accent = null;
        Content = Shortcuts.Display(_gesture);
    }

    static KeyModifiers ModifierOf(Key key) => key switch
    {
        Key.LeftCtrl or Key.RightCtrl => KeyModifiers.Control, Key.LeftShift or Key.RightShift => KeyModifiers.Shift,
        Key.LeftAlt or Key.RightAlt => KeyModifiers.Alt, Key.LWin or Key.RWin => KeyModifiers.Meta, _ => KeyModifiers.None,
    };

    void OnCaptureKeyDown(object? sender, KeyEventArgs e)
    {
        if (!IsListening || e.Key == Key.Tab) return;
        e.Handled = true;
        _swallowKeyUp = true;
        if (ModifierOf(e.Key) != KeyModifiers.None) { ShowHeld(e.KeyModifiers | ModifierOf(e.Key)); return; }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Meta)) return; // the Windows key belongs to the system
        if (e.Key != Key.Escape)
        {
            _gesture = e.Key is Key.Delete or Key.Back ? "" : new KeyGesture(e.Key, e.KeyModifiers).ToString();
            StopListening();
            Captured?.Invoke(this);
        }
        else StopListening();
    }

    void OnCaptureKeyUp(object? sender, KeyEventArgs e)
    {
        if (IsListening) ShowHeld(e.KeyModifiers & ~ModifierOf(e.Key));
        // Space would click the button again on release and restart listening.
        if (_swallowKeyUp) e.Handled = true;
        if (!IsListening) _swallowKeyUp = false;
    }

    /// <summary>Held modifiers while waiting for the key.</summary>
    void ShowHeld(KeyModifiers held)
    {
        var parts = new[] { (KeyModifiers.Control, "Ctrl"), (KeyModifiers.Shift, "Shift"), (KeyModifiers.Alt, "Alt") }.Where(m => held.HasFlag(m.Item1)).Select(m => m.Item2).ToList();
        Content = parts.Count == 0 ? "Press keys…" : string.Join("+", parts) + "+…";
    }
}
