using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using SPainter.App.Controls;
using SPainter.App.Services;

namespace SPainter.App.Dialogs;

/// <summary>App settings, one tab per topic. Changes apply with OK.</summary>
public partial class SettingsDialog : Window
{
    readonly Dictionary<string, ShortcutField> _keys = [];
    readonly Dictionary<string, AccentButton> _resets = [];

    public SettingsDialog()
    {
        InitializeComponent();
        foreach (var group in Shortcuts.All.GroupBy(a => a.Category))
        {
            var rows = new StackPanel();
            foreach (var a in group) rows.Children.Add(ShortcutRow(a));
            Rows.Children.Add(new Section { Title = group.Key, StateKey = "shortcuts." + group.Key, Content = rows });
        }
        UpdateResetAll();
    }

    /// <summary>Label, the field that listens for the new keys, and reset (only when changed).</summary>
    Border ShortcutRow(Shortcuts.Shortcut a)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,150,34") };
        grid.Children.Add(new TextBlock { Text = a.Label, VerticalAlignment = VerticalAlignment.Center });
        var reset = new AccentButton { Icon = "undo-2", Size = AccentButtonSize.Small, HorizontalAlignment = HorizontalAlignment.Right };
        ToolTip.SetTip(reset, "Reset to default");
        reset.Click += (_, _) => Assign(a.Id, a.Default);
        var field = new ShortcutField { Gesture = Shortcuts.GestureText(a.Id) };
        field.Captured += f => Assign(a.Id, f.Gesture);
        Grid.SetColumn(field, 1); Grid.SetColumn(reset, 2);
        grid.Children.Add(field);
        grid.Children.Add(reset);
        _keys[a.Id] = field;
        _resets[a.Id] = reset;
        reset.IsVisible = field.Gesture != a.Default;
        return new Border { Classes = { "settingRow" }, Child = grid };
    }

    /// <summary>Sets an action's keys. A combination that is in use moves over; the footer says from where.</summary>
    void Assign(string id, string gesture)
    {
        Note.Text = "";
        if (gesture.Length > 0)
            foreach (var other in Shortcuts.All.Where(o => o.Id != id && _keys[o.Id].Gesture == gesture))
            {
                _keys[other.Id].Gesture = "";
                _resets[other.Id].IsVisible = other.Default.Length > 0;
                Note.Text = $"{Shortcuts.Display(gesture)} removed from {other.Label}";
            }
        _keys[id].Gesture = gesture;
        _resets[id].IsVisible = gesture != Shortcuts.All.First(a => a.Id == id).Default;
        UpdateResetAll();
    }

    /// <summary>"Reset All" only does something when a shortcut differs from its default.</summary>
    void UpdateResetAll() => ResetAll.IsEnabled = Shortcuts.All.Any(a => _keys[a.Id].Gesture != a.Default);

    void OnOk(object? s, RoutedEventArgs e)
    {
        Shortcuts.Save(_keys.ToDictionary(kv => kv.Key, kv => kv.Value.Gesture));
        Close(true);
    }

    void OnReset(object? s, RoutedEventArgs e) { foreach (var a in Shortcuts.All) Assign(a.Id, a.Default); Note.Text = ""; }
    void OnCancel(object? s, RoutedEventArgs e) => Close(false);
}
