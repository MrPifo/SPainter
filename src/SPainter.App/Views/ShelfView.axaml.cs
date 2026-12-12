using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SPainter.App.ViewModels;

namespace SPainter.App.Views;

public partial class ShelfView : UserControl
{
    public ShelfView() => InitializeComponent();

    ShelfToolViewModel? Vm => DataContext as ShelfToolViewModel;

    void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Vm?.Selected is { } item) Vm.ApplyCommand.Execute(item);
    }

    async void OnImportFolder(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } sp || Vm == null) return;
        var folders = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder with PBR images", AllowMultiple = false });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path) Vm.ImportFolder(path);
    }
}
