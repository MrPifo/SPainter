using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SPainter.App.ViewModels;
using SPainter.IO.Mesh;

namespace SPainter.App.Views;

/// <summary>Covers the window at startup: new, open, or one of the known projects.</summary>
public partial class StartView : UserControl
{
    readonly StartViewModel _model = new();
    public event Action? OpenRequested;
    public event Action<NewProjectOptions>? CreateRequested;
    public event Action<StartProjectViewModel>? ProjectRequested;

    public StartView()
    {
        InitializeComponent();
        DataContext = _model;
    }

    public void Show() { _model.Load(); IsVisible = true; }

    void OnNew(object? s, RoutedEventArgs e) { _model.Select(null); _model.IsNew = true; }
    void OnCancelNew(object? s, RoutedEventArgs e) { _model.IsNew = false; _model.Select(_model.Recent.FirstOrDefault()); }
    void OnCreate(object? s, RoutedEventArgs e) => CreateRequested?.Invoke(_model.NewProject);
    void OnOpen(object? s, RoutedEventArgs e) => OpenRequested?.Invoke();
    void OnClose(object? s, RoutedEventArgs e) => IsVisible = false;
    void OnSelect(object? s, TappedEventArgs e)
    {
        if ((s as Control)?.DataContext is StartProjectViewModel p) _model.Select(p);
    }
    void OnOpenItem(object? s, TappedEventArgs e)
    {
        if ((s as Control)?.DataContext is StartProjectViewModel p) ProjectRequested?.Invoke(p);
    }
    void OnOpenSelected(object? s, RoutedEventArgs e)
    {
        if (_model.Selected is { } p) ProjectRequested?.Invoke(p);
    }
    void OnForget(object? s, RoutedEventArgs e) => _model.Forget();
    void OnShowFile(object? s, RoutedEventArgs e)
    {
        if (_model.Selected is { } p) Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + p.Path + "\"") { UseShellExecute = true });
    }
    void OnDefaultMesh(object? s, RoutedEventArgs e) => _model.MeshPath = null;
    async void OnChooseMesh(object? s, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose Mesh",
            FileTypeFilter = [new FilePickerFileType("Meshes") { Patterns = MeshImporter.Extensions.Select(x => "*" + x).ToList() }],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) _model.MeshPath = path;
    }
}
