using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using SPainter.App.ViewModels;

namespace SPainter.App.Views;

public partial class PropertiesView : UserControl
{
    public PropertiesView()
    {
        InitializeComponent();
        // Slider drags become one undo step: preview live, commit on release.
        AddHandler(Thumb.DragStartedEvent, (_, e) => Drag(e, true), RoutingStrategies.Bubble);
        AddHandler(Thumb.DragCompletedEvent, (_, e) => Drag(e, false), RoutingStrategies.Bubble);
    }

    static void Drag(RoutedEventArgs e, bool start)
    {
        if ((e.Source as Control)?.DataContext is not { } dc) return;
        if (dc is not IDragEdit edit) return;
        if (start) edit.BeginDrag(); else edit.EndDrag();
    }
}
