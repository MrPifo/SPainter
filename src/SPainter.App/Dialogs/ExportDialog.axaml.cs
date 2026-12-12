using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SPainter.App.Controls;
using SPainter.Export;

namespace SPainter.App.Dialogs;

public sealed record ExportChoice(ExportTemplate Template, string Folder);

/// <summary>Export settings: template and target folder. Returns null on cancel.</summary>
public partial class ExportDialog : Window
{
    IReadOnlyList<ExportTemplate> _templates = [];

    public ExportDialog() => InitializeComponent();

    public static async Task<ExportChoice?> AskAsync(Window owner, IReadOnlyList<ExportTemplate> templates, string templateId, string folder)
    {
        var d = new ExportDialog { _templates = templates };
        d.TemplateBox.ItemsSource = templates.Select(t => t.Name).ToList();
        d.TemplateBox.PropertyChanged += (_, e) => { if (e.Property.Name == nameof(ChoiceField.SelectedItem)) d.ShowInfo(); };
        d.TemplateBox.SelectedItem = (templates.FirstOrDefault(t => t.Id == templateId) ?? templates[0]).Name;
        d.FolderBox.Text = folder;
        return await d.ShowDialog<ExportChoice?>(owner);
    }

    ExportTemplate? Selected => _templates.FirstOrDefault(t => t.Name == (string?)TemplateBox.SelectedItem);

    void ShowInfo() => TemplateInfo.Text = Selected is { } t ? $"{t.Description}\nMaps: {string.Join(", ", t.Maps.Select(m => m.Name))}" : "";

    async void OnBrowse(object? s, RoutedEventArgs e)
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Export folder", AllowMultiple = false });
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path) FolderBox.Text = path;
    }

    void OnExport(object? s, RoutedEventArgs e)
    {
        var folder = FolderBox.Text?.Trim() ?? "";
        if (Selected is not { } t) { Error("Choose a template."); return; }
        if (folder.Length == 0 || !Path.IsPathFullyQualified(folder)) { Error(@"Enter a full folder path, for example C:\MyGame\Assets\Textures\Crate."); return; }
        Close(new ExportChoice(t, folder));
    }

    void Error(string text) { ErrorText.Text = text; ErrorText.IsVisible = true; }
    void OnCancel(object? s, RoutedEventArgs e) => Close(null);
}
