using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SPainter.App.Controls;
using Avalonia.VisualTree;
using SPainter.App.ViewModels;
using SPainter.Core.Document;

namespace SPainter.App.Views;

/// <summary>Layer list: add menu, context menu and moving layers and masks by dragging.</summary>
public partial class LayersView : UserControl
{
    const double DragThreshold = 5;
    LayerItemViewModel? _pressed;
    Point _start;
    bool _dragging;
    ListBoxItem? _marked;
    LayerItemViewModel? _target;
    DropPlace _place;

    public LayersView()
    {
        InitializeComponent();
        // A fresh, already filled menu per click: entries added while a flyout opens never reach its presenter.
        AddButton.Click += (_, _) =>
        {
            var add = new MenuFlyout();
            Fill(add.Items, AddItems());
            add.ShowAt(AddButton);
        };
        var context = new ContextMenu();
        context.Opening += (_, _) => Fill(context.Items, ContextItems());
        List.ContextMenu = context;
        // Before the list selects: remember the row. After it selected: take the pointer.
        List.AddHandler(PointerPressedEvent, Pressed, RoutingStrategies.Tunnel);
        List.AddHandler(PointerPressedEvent, (_, e) => { if (_pressed != null) e.Pointer.Capture(List); }, RoutingStrategies.Bubble, handledEventsToo: true);
        List.AddHandler(PointerMovedEvent, Moved, RoutingStrategies.Bubble, handledEventsToo: true);
        List.AddHandler(PointerReleasedEvent, Released, RoutingStrategies.Bubble, handledEventsToo: true);
        List.PointerCaptureLost += (_, _) => End();
    }

    LayersToolViewModel? Vm => DataContext as LayersToolViewModel;

    static void Fill(ItemCollection items, IEnumerable<Control> entries)
    {
        items.Clear();
        foreach (var e in entries) items.Add(e);
    }

    static MenuItem Item(string header, Action action, bool enabled = true)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        item.Click += (_, _) => action();
        return item;
    }

    IEnumerable<Control> AddItems()
    {
        if (Vm is not { } vm) yield break;
        yield return Item("Fill Layer", () => vm.AddFillCommand.Execute(null));
        yield return Item("Paint Layer", () => vm.AddPaintCommand.Execute(null));
        yield return Item("Object Layer", () => vm.AddObjectsCommand.Execute(null));
        yield return Item("Adjustment Layer", () => vm.AddAdjustmentCommand.Execute(null));
        yield return Item("Instance of Selected", () => vm.AddInstanceCommand.Execute(null), vm.Selected?.Layer is { } source && Instances.CanBeSource(source));
        yield return Item("Group", () => vm.AddGroupCommand.Execute(null));
        yield return Item("Ambient Occlusion", () => vm.AddOcclusionCommand.Execute(null));
        yield return new Separator();
        yield return Item("Mask...", () => Pick(MaskPickerMode.Generator, vm.SetGenerator), vm.Selected != null);
        yield return Item("Mask Effect...", () => Pick(MaskPickerMode.Effect, type => { if (type != null) vm.AddMask(type.TypeId); }), vm.Selected != null);
    }

    /// <summary>After the menu has closed: the picker opens at the add button.</summary>
    void Pick(MaskPickerMode mode, Action<MaskType?> picked) =>
        Dispatcher.UIThread.Post(() => MaskPickerPanel.Show(AddButton, mode, false, picked));

    IEnumerable<Control> ContextItems()
    {
        if (Vm is not { } vm) yield break;
        var add = new MenuItem { Header = "Add" };
        foreach (var entry in AddItems()) add.Items.Add(entry);
        yield return add;
        if (vm.Selected is not { } row) yield break;
        yield return new Separator();
        yield return Item("Cut", vm.Cut);
        yield return Item("Copy", vm.Copy);
        yield return Item("Paste", vm.Paste, vm.CanPaste);
        yield return Item("Paste as Link", vm.PasteLink, vm.CanPasteLink);
        yield return Item("Duplicate", vm.Duplicate);
        if (row.Mask == null) yield return Item("Create Link", vm.CreateLink, Instances.CanBeSource(row.Layer));
        else if (vm.LinkTargets is { Count: > 0 } targets)
        {
            var link = new MenuItem { Header = "Link To" };
            foreach (var layer in targets) link.Items.Add(Item(layer.Name, () => vm.LinkMask(row.Mask, layer)));
            yield return link;
        }
        yield return new Separator();
        if (row.Mask is { Type.TypeId: "sp.mask.paint" }) yield return Item("Paint Into Mask", vm.PaintIntoMask);
        yield return Item(row.Visible ? "Hide" : "Show", () => row.Visible = !row.Visible);
        if (row.CanCollapse) yield return Item(row.IsCollapsed ? "Expand" : "Collapse", () => row.ToggleCommand.Execute(null));
        if (row.Mask == null && Instances.CanBeSource(row.Layer) && vm.OtherSets is { Count: > 0 } sets)
        {
            var into = new MenuItem { Header = "Instance In Set" };
            foreach (var set in sets) into.Items.Add(Item(set.Name, () => vm.InstanceInto(set)));
            yield return into;
        }
        yield return new Separator();
        var delete = Item("Delete", () => vm.RemoveCommand.Execute(null));
        delete.Classes.Add("danger");
        yield return delete;
    }

    // ---------- Drag and drop ----------

    void Pressed(object? sender, PointerPressedEventArgs e)
    {
        _pressed = null;
        if (!e.GetCurrentPoint(List).Properties.IsLeftButtonPressed || e.Source is not Visual v) return;
        if (v.FindAncestorOfType<Button>(true) != null || v.FindAncestorOfType<CheckBox>(true) != null) return;
        if (v.FindAncestorOfType<ListBoxItem>(true)?.DataContext is not LayerItemViewModel row) return;
        _pressed = row;
        _start = e.GetPosition(List);
    }

    void Moved(object? sender, PointerEventArgs e)
    {
        if (_pressed == null || Vm is not { } vm) return;
        var pos = e.GetPosition(List);
        if (!_dragging && Math.Abs(pos.Y - _start.Y) < DragThreshold) return;
        _dragging = true;
        Mark(null);
        _target = null;
        if ((List.InputHitTest(pos) as Visual)?.FindAncestorOfType<ListBoxItem>(true) is not { DataContext: LayerItemViewModel row } item) return;
        var share = e.GetPosition(item).Y / Math.Max(1, item.Bounds.Height);
        if (_pressed.Mask is { } mask)
        {
            // Onto a layer: the mask goes there. Between effects: it changes the order.
            if (row.Mask == mask || (row.Mask == null && row.Layer == _pressed.Layer)) return;
            _place = row.Mask == null ? DropPlace.Into : share < 0.5 ? DropPlace.Above : DropPlace.Below;
        }
        else
        {
            if (!vm.CanDrop(_pressed.Layer, row)) return;
            _place = row.IsGroup && share is > 0.3 and < 0.7 ? DropPlace.Into : share < 0.5 ? DropPlace.Above : DropPlace.Below;
            // A mask row stands for the layer above it in the list.
            if (row.Mask != null) _place = DropPlace.Below;
        }
        _target = row;
        Mark(item);
    }

    void Released(object? sender, PointerReleasedEventArgs e)
    {
        var (row, target, place) = (_dragging ? _pressed : null, _target, _place);
        End();
        e.Pointer.Capture(null);
        if (row == null || target == null) return;
        if (row.Mask != null) Vm?.DropMask(row.Mask, target, place);
        else Vm?.Drop(row.Layer, target, place);
    }

    void Mark(ListBoxItem? item)
    {
        if (_marked != null) foreach (var c in new[] { "dropAbove", "dropBelow", "dropInto" }) _marked.Classes.Remove(c);
        _marked = item;
        item?.Classes.Add("drop" + _place);
    }

    void End()
    {
        Mark(null);
        _pressed = null;
        _target = null;
        _dragging = false;
    }
}
