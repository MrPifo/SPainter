using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SPainter.App.Dialogs;

public enum ConfirmResult { Primary, Secondary, Cancel }

/// <summary>The one confirmation dialog (AditoHub standard): real window, primary action first, cancel last.</summary>
public partial class ConfirmDialog : Window
{
    public ConfirmDialog() => InitializeComponent();

    public static async Task<ConfirmResult> AskAsync(Window owner, string title, string message, string primary, string? secondary = null, bool cancel = true)
    {
        var d = new ConfirmDialog { Title = title };
        d.TitleText.Text = title;
        d.MessageText.Text = message;
        d.PrimaryButton.Content = primary;
        d.SecondaryButton.Content = secondary;
        d.SecondaryButton.IsVisible = secondary != null;
        d.CancelButton.IsVisible = cancel;
        return await d.ShowDialog<ConfirmResult?>(owner) ?? ConfirmResult.Cancel;
    }

    void OnPrimary(object? s, RoutedEventArgs e) => Close(ConfirmResult.Primary);
    void OnSecondary(object? s, RoutedEventArgs e) => Close(ConfirmResult.Secondary);
    void OnCancel(object? s, RoutedEventArgs e) => Close(ConfirmResult.Cancel);
}
