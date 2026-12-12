using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SPainter.App.Services;

namespace SPainter.App.Dialogs;

/// <summary>Shortcut editor: one row per action, the field captures the next key press.</summary>
public partial class ShortcutsDialog : Window
{
    readonly Dictionary<string, TextBox> _boxes = [];

    public ShortcutsDialog()
    {
        InitializeComponent();
        foreach (var a in Shortcuts.All)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,180") };
            grid.Children.Add(new TextBlock { Text = a.Label, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
            var box = new TextBox { Text = Shortcuts.GestureText(a.Id), IsReadOnly = true, Classes = { "compact" } };
            box.KeyDown += (_, e) =>
            {
                e.Handled = true;
                if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt) return;
                box.Text = e.Key is Key.Delete or Key.Back ? "" : new KeyGesture(e.Key, e.KeyModifiers).ToString();
            };
            Grid.SetColumn(box, 1);
            grid.Children.Add(box);
            Rows.Children.Add(grid);
            _boxes[a.Id] = box;
        }
    }

    void OnOk(object? s, RoutedEventArgs e)
    {
        Shortcuts.Save(_boxes.ToDictionary(kv => kv.Key, kv => kv.Value.Text ?? ""));
        Close(true);
    }

    void OnReset(object? s, RoutedEventArgs e) { foreach (var a in Shortcuts.All) _boxes[a.Id].Text = a.Default; }
    void OnCancel(object? s, RoutedEventArgs e) => Close(false);
}
