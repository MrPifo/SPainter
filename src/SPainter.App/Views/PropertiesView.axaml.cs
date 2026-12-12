using Avalonia.Controls;
using Avalonia;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using SPainter.App.ViewModels;

namespace SPainter.App.Views;

public partial class PropertiesView : UserControl
{
    public PropertiesView()
    {
        InitializeComponent();
        // A drag anywhere on a number field becomes one undo step: preview live, commit on release.
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<Slider>(true) is not { DataContext: IDragEdit edit }) return;
            _drag = edit;
            edit.BeginDrag();
        }, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, (_, _) => EndDrag(), RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, (_, _) => EndDrag(), RoutingStrategies.Bubble, handledEventsToo: true);
    }

    IDragEdit? _drag;
    void EndDrag()
    {
        var edit = _drag;
        _drag = null;
        edit?.EndDrag();
    }
}
