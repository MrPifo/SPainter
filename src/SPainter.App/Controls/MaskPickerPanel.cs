using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SPainter.App.Services;
using SPainter.Core.Config;
using SPainter.Core.Document;

namespace SPainter.App.Controls;

/// <summary>What the picker offers: a layer's generator, an effect added on top (generators and filters) or the breakup of a generator.</summary>
public enum MaskPickerMode { Generator, Effect, Breakup }

/// <summary>Popup to choose a mask type: categories on the left, search on top, preview tiles.</summary>
public class MaskPickerPanel : DockPanel
{
    static string _lastCategory = "All";
    readonly TextBox _search = new() { Classes = { "compact" }, PlaceholderText = "Search" };
    readonly ListBox _categories = new() { Width = 120 };
    readonly WrapPanel _tiles = new();
    readonly IReadOnlyList<MaskType> _types;
    readonly bool _allowNone;
    int _generation;

    /// <summary>Null = remove the generator.</summary>
    public event Action<MaskType?>? Picked;

    public MaskPickerPanel(MaskPickerMode mode, bool allowNone = false)
    {
        _allowNone = allowNone;
        _types = [.. MaskTypes.All.Where(t => t.Category != MaskCategory.Hidden && mode switch
        {
            MaskPickerMode.Effect => true,
            MaskPickerMode.Breakup => t.CanBreakUp,
            _ => t.Kind == MaskKind.Generator,
        })];
        Width = AppConfig.Style.Size.MaskPicker;
        Height = AppConfig.Style.Size.MaskPickerHeight;
        Margin = Thickness.Parse(AppConfig.Style.Space.Picker);
        var names = new[] { "All" }.Concat(_types.Select(t => CategoryName(t.Category)).Distinct()).ToList();
        _categories.ItemsSource = names;
        _categories.SelectedItem = names.Contains(_lastCategory) ? _lastCategory : "All";
        _categories.SelectionChanged += (_, _) => { if (_categories.SelectedItem is string c) { _lastCategory = c; Fill(); } };
        _search.TextChanged += (_, _) => Fill();
        _search.Margin = new Thickness(0, 0, 0, 8);
        SetDock(_search, Dock.Top);
        SetDock(_categories, Dock.Left);
        _categories.Margin = new Thickness(0, 0, 8, 0);
        Children.AddRange([_search, _categories, new ScrollViewer { Content = _tiles, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }]);
        Fill();
    }

    public static string CategoryName(MaskCategory category) => category switch
    {
        MaskCategory.Images => "Own Images",
        MaskCategory.Filter => "Filters",
        _ => category.ToString(),
    };

    public static string IconFor(MaskType? type) => "/Assets/icons/" + (type?.Category switch
    {
        null => "plus",
        MaskCategory.Paint => "paintbrush",
        MaskCategory.Images => "folder",
        MaskCategory.Mesh => "view",
        MaskCategory.Filter => "contrast",
        _ => "layers",
    }) + ".svg";

    /// <summary>Opens the picker as a flyout at a control.</summary>
    public static MaskPickerPanel Show(Control anchor, MaskPickerMode mode, bool allowNone, Action<MaskType?> picked)
    {
        var panel = new MaskPickerPanel(mode, allowNone);
        var flyout = new Flyout { Content = panel, Placement = PlacementMode.LeftEdgeAlignedTop, FlyoutPresenterClasses = { "maskPicker" } };
        panel.Picked += type => { flyout.Hide(); picked(type); };
        flyout.Opened += (_, _) => Dispatcher.UIThread.Post(() => panel._search.Focus(), DispatcherPriority.Input);
        flyout.ShowAt(anchor);
        return panel;
    }

    void Fill()
    {
        _generation++;
        _tiles.Children.Clear();
        var text = _search.Text?.Trim() ?? "";
        var category = _categories.SelectedItem as string ?? "All";
        var queue = new Queue<(Image Image, LucideIcon Icon, MaskType Type)>();
        if (_allowNone && text.Length == 0 && category == "All") _tiles.Children.Add(Tile(null, out _, out _));
        foreach (var type in _types.Where(t => text.Length > 0
            ? t.DisplayName.Contains(text, StringComparison.OrdinalIgnoreCase) || CategoryName(t.Category).Contains(text, StringComparison.OrdinalIgnoreCase)
            : category == "All" || CategoryName(t.Category) == category))
        {
            _tiles.Children.Add(Tile(type, out var image, out var icon));
            queue.Enqueue((image, icon, type));
        }
        Load(queue, _generation);
    }

    /// <summary>One preview per dispatcher turn, so the popup opens at once.</summary>
    void Load(Queue<(Image Image, LucideIcon Icon, MaskType Type)> queue, int generation)
    {
        if (queue.Count == 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _generation) return;
            var (image, icon, type) = queue.Dequeue();
            if (MaskPreviews.Get(type) is { } bitmap) { image.Source = bitmap; icon.IsVisible = false; }
            Load(queue, generation);
        }, DispatcherPriority.Background);
    }

    Button Tile(MaskType? type, out Image image, out LucideIcon icon)
    {
        var size = AppConfig.Style.Size.MaskTile;
        image = new Image { Stretch = Stretch.UniformToFill };
        icon = new LucideIcon { Classes = { "maskIcon" }, Path = type == null ? "/Assets/icons/x.svg" : IconFor(type), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var preview = new Border { Classes = { "maskPreview" }, Width = size, Height = size, Child = new Panel { Children = { icon, image } } };
        var name = new TextBlock { Text = type?.DisplayName ?? "None", MaxWidth = size, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) };
        var tile = new Button { Classes = { "tile" }, Content = new StackPanel { Children = { preview, name } } };
        ToolTip.SetTip(tile, type == null ? "None" : $"{type.DisplayName}: {type.Description}");
        tile.Click += (_, _) => Picked?.Invoke(type);
        return tile;
    }
}
