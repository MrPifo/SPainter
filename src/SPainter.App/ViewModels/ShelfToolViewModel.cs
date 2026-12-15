using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SPainter.App.Services;
using SPainter.Application;
using SPainter.Application.Library;
using SPainter.Application.Painting;
using SPainter.Core.Commands;
using SPainter.Core.Document;

namespace SPainter.App.ViewModels;

public sealed partial class ShelfItemViewModel(LibraryItem item) : ObservableObject
{
    public LibraryItem Item { get; } = item;
    public string Name => Item.Name;
    public string Description => Item.Description.Length > 0 ? Item.Description : Item.Kind.ToString();
    [ObservableProperty] public partial Bitmap? Thumbnail { get; set; }
}

/// <summary>Shelf: browse and search the library, apply entries (double-click), import texture folders, save smart materials.</summary>
public sealed partial class ShelfToolViewModel : ObservableObject
{
    static readonly (string Label, LibraryKind Kind)[] Kinds =
    [
        ("Smart Materials", LibraryKind.SmartMaterial), ("Materials", LibraryKind.Material), ("Texture Sets", LibraryKind.TextureSet),
        ("Brushes", LibraryKind.Brush), ("Alphas", LibraryKind.Alpha), ("HDRIs", LibraryKind.Hdri), ("Decals", LibraryKind.Decal),
    ];
    public static IReadOnlyList<string> Categories { get; } = Kinds.Select(k => k.Label).ToList();

    readonly LibraryIndex _index;
    int _generation;
    public ObservableCollection<ShelfItemViewModel> Items { get; } = [];
    [ObservableProperty] public partial string? Category { get; set; } = Categories[0];
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial ShelfItemViewModel? Selected { get; set; }
    [ObservableProperty] public partial string Count { get; set; } = "";

    public ShelfToolViewModel(LibraryIndex index)
    {
        _index = index;
        index.Changed += () => Dispatcher.UIThread.Post(Refresh);
        AppServices.GpuReady += () => Dispatcher.UIThread.Post(Refresh);
        Refresh();
    }

    static EditorSession Session => AppServices.Session;
    LibraryKind Kind => Kinds.FirstOrDefault(k => k.Label == Category).Kind;

    partial void OnCategoryChanged(string? value) => Refresh();
    partial void OnSearchChanged(string value) => Refresh();

    void Refresh()
    {
        var gen = ++_generation;
        Items.Clear();
        foreach (var i in _index.Search(Kind, Search)) Items.Add(new ShelfItemViewModel(i));
        Count = $"{Items.Count} items";
        // Thumbnails load one by one in the background of the UI thread (GPU previews must run there).
        var queue = new Queue<ShelfItemViewModel>(Items);
        void Next()
        {
            if (gen != _generation || queue.Count == 0) return;
            var vm = queue.Dequeue();
            vm.Thumbnail = Thumbnails.Get(vm.Item);
            Dispatcher.UIThread.Post(Next, DispatcherPriority.Background);
        }
        Dispatcher.UIThread.Post(Next, DispatcherPriority.Background);
    }

    /// <summary>Applies an entry: materials become layers on the active texture set, brushes/alphas go to the brush, HDRIs to the viewport.</summary>
    [RelayCommand]
    Task Apply(ShelfItemViewModel? vm) => Apply((vm ?? Selected)?.Item, null);

    /// <summary>The same for an entry dropped on the model: materials go to the texture set under the mouse.</summary>
    public async Task Apply(LibraryItem? item, TextureSet? target)
    {
        if (item == null) return;
        var s = Session;
        try
        {
            switch (item.Kind)
            {
                case LibraryKind.SmartMaterial or LibraryKind.Material or LibraryKind.TextureSet:
                {
                    var spec = item.LayerSpec("UV") ?? throw new InvalidOperationException("Entry has no layers.");
                    var set = target ?? s.ActiveTextureSet;
                    if (set != s.ActiveTextureSet) s.SelectTextureSet(set);
                    using (s.Bus.BeginGroup($"Apply {item.Name}")) s.Select(StackSpec.AddLayer(s.Bus, set.Stack, spec, CommandOrigin.Ui));
                    break;
                }
                case LibraryKind.Decal:
                    AppServices.Brush.ReloadShapes();
                    AppServices.Brush.NewShape = item.Source;
                    AppServices.Brush.Tool = PaintTool.Object;
                    s.ReportStatus($"Click on the model to place {item.Name}");
                    return;
                case LibraryKind.Brush:
                    AppServices.Brush.Preset = item.Name;
                    if (AppServices.Brush.Tool == PaintTool.Navigate) AppServices.Brush.Tool = PaintTool.Paint;
                    break;
                case LibraryKind.Alpha:
                    AppServices.Brush.ReloadPresets();
                    if (AppServices.Brush.Presets.Contains(item.Name)) AppServices.Brush.Preset = item.Name;
                    else AppServices.Brush.Alpha = item.Name;
                    break;
                case LibraryKind.Hdri:
                    if (AppServices.Gpu is { } gpu && AppServices.Environments.Find(item.Name) is { } env) { await gpu.SetEnvironmentAsync(env); AppServices.Viewport?.RequestFrame(); }
                    break;
            }
            s.ReportStatus($"Applied {item.Name}");
        }
        catch (Exception e) { s.ReportStatus($"Could not apply {item.Name}: {e.Message}"); }
    }

    /// <summary>Saves the selected layer (or the whole stack) as a smart material.</summary>
    [RelayCommand]
    void SaveSmartMaterial()
    {
        var s = Session;
        var layers = s.ActiveLayer is { } l ? new[] { l } : s.ActiveTextureSet.Stack.Layers.ToArray();
        var name = s.ActiveLayer?.Name ?? s.ActiveTextureSet.Name;
        var file = StackSpec.SaveSmartMaterial(name, $"Saved from {s.DisplayName}", layers);
        s.ReportStatus($"Smart material saved: {Path.GetFileName(file)}");
        Category = Categories[0];
        _index.Rescan();
    }

    /// <summary>Saves the selected texture set entry as a material (fill layer spec with its images).</summary>
    [RelayCommand]
    void SaveMaterial()
    {
        if (Selected?.Item is not { Kind: LibraryKind.TextureSet } item) { Session.ReportStatus("Select a texture set to save it as a material."); return; }
        Directory.CreateDirectory(LibraryPaths.Materials);
        var file = Path.Combine(LibraryPaths.Materials, item.Name + ".json");
        File.WriteAllText(file, new JsonObject { ["name"] = item.Name, ["description"] = item.Description, ["layer"] = TextureSetScanner.ToLayerSpec(item, "UV") }.ToJsonString(StackSpec.Indented));
        _index.Rescan();
        Session.ReportStatus($"Material saved: {item.Name}");
    }

    public void ImportFolder(string folder)
    {
        var target = LibraryIndex.ImportFolder(folder);
        _index.Rescan();
        Category = "Texture Sets";
        Session.ReportStatus($"Imported {Path.GetFileName(target)}: {TextureSetScanner.Scan(target).Count()} texture sets");
    }
}
