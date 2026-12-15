using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SPainter.App.ViewModels;

namespace SPainter.App.Views;

public partial class ShelfView : UserControl
{
    public ShelfView()
    {
        InitializeComponent();
        // Own drag like the layer list: the entry follows the mouse and is dropped on a view.
        AddHandler(PointerPressedEvent, Pressed, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerMovedEvent, Moved, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, Released, RoutingStrategies.Bubble, handledEventsToo: true);
        // Taking the capture over from the list item raises this too: only losing our own ends the drag.
        AddHandler(PointerCaptureLostEvent, (_, e) => { if (e.Source == this) EndDrag(); }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    const double DragStart = 6;
    ShelfItemViewModel? _pressed;
    Point _start;
    Image? _ghost;

    static bool Droppable(ShelfItemViewModel item) => item.Item.Kind is Application.Library.LibraryKind.SmartMaterial or Application.Library.LibraryKind.Material
        or Application.Library.LibraryKind.TextureSet or Application.Library.LibraryKind.Decal;

    void Pressed(object? sender, PointerPressedEventArgs e)
    {
        _pressed = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true)?.DataContext is ShelfItemViewModel item && Droppable(item) ? item : null;
        _start = e.GetPosition(this);
    }

    void Moved(object? sender, PointerEventArgs e)
    {
        if (_pressed == null || TopLevel.GetTopLevel(this) is not { } top || OverlayLayer.GetOverlayLayer(top) is not { } layer) return;
        if (_ghost == null)
        {
            var away = e.GetPosition(this) - _start;
            if (Math.Abs(away.X) + Math.Abs(away.Y) < DragStart) return;
            e.Pointer.Capture(this);
            _ghost = new Image { Source = _pressed.Thumbnail, Width = 56, Height = 56, Opacity = 0.85, IsHitTestVisible = false };
            layer.Children.Add(_ghost);
            Cursor = new Cursor(StandardCursorType.DragCopy);
        }
        var at = e.GetPosition(layer);
        Canvas.SetLeft(_ghost, at.X - 28);
        Canvas.SetTop(_ghost, at.Y - 28);
    }

    void Released(object? sender, PointerReleasedEventArgs e)
    {
        var item = _ghost != null ? _pressed : null;
        EndDrag();
        if (item == null || Vm == null || TopLevel.GetTopLevel(this) is not { } top) return;
        e.Pointer.Capture(null);
        if ((top.InputHitTest(e.GetPosition(top)) as Visual)?.FindAncestorOfType<ViewportView>(true) is { } view) view.Drop(Vm, item.Item, e);
    }

    void EndDrag()
    {
        _pressed = null;
        if (_ghost == null) return;
        (_ghost.Parent as Panel)?.Children.Remove(_ghost);
        _ghost = null;
        Cursor = null;
    }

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
