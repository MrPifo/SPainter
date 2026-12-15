using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using SPainter.App.Services;

namespace SPainter.App.Controls;

/// <summary>
/// A card that floats over a view: moved at its top grip, widened at its lower right corner, double click on the grip puts
/// it back. Its height always follows the content. The place is remembered (state.json). A smaller view only shows it further in, the wish stays as it was.
/// Template and limits in Theme/Controls.axaml.
/// </summary>
public class FloatingPanel : ContentControl
{
    PanelPlace? _place;
    /// <summary>Where the panel sits when the user never moved it.</summary>
    public Func<Point> Home { get; set; } = () => default;

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        var move = e.NameScope.Find<Thumb>("PART_Move")!;
        var size = e.NameScope.Find<Thumb>("PART_Size")!;
        move.DragStarted += (_, _) => Take();
        move.DragDelta += (_, d) => Drag(p => { p.X += d.Vector.X; p.Y += d.Vector.Y; });
        move.DragCompleted += (_, _) => Keep();
        move.DoubleTapped += (_, _) => { AppState.Change(s => s.ToolPanel = null); Place(); };
        size.DragStarted += (_, _) => Take();
        size.DragDelta += (_, d) => Drag(p => p.Width += d.Vector.X);
        size.DragCompleted += (_, _) => Keep();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Parent is Control host) host.SizeChanged += OnHostResized;
    }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (Parent is Control host) host.SizeChanged -= OnHostResized;
        base.OnDetachedFromVisualTree(e);
    }
    void OnHostResized(object? sender, SizeChangedEventArgs e) => Place();
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (!e.HeightChanged) return;
        if (_place != null) Show(_place); else Place(); // another tool, other content: stay inside the view
    }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && IsVisible) Place(); // the other view may have moved it
    }

    /// <summary>Starts from what is on screen, so a drag never jumps.</summary>
    void Take() => _place = new PanelPlace { X = Margin.Left, Y = Margin.Top, Width = Bounds.Width };
    void Drag(Action<PanelPlace> change)
    {
        if (_place == null) return;
        change(_place);
        Show(_place);
    }
    void Keep()
    {
        if (_place == null) return;
        var kept = new PanelPlace { X = Margin.Left, Y = Margin.Top, Width = Width };
        AppState.Change(s => s.ToolPanel = kept);
        _place = null;
    }

    /// <summary>Puts the panel where it was last (or home).</summary>
    public void Place()
    {
        if (_place != null) return;
        if (AppState.Current.ToolPanel is { } saved) Show(saved);
        else { var home = Home(); Show(new PanelPlace { X = home.X, Y = home.Y, Width = MinWidth }); }
    }

    void Show(PanelPlace p)
    {
        if (Parent is not Control { Bounds: { Width: > 0, Height: > 0 } area }) return;
        var width = Math.Clamp(p.Width, MinWidth, Math.Max(MinWidth, Math.Min(MaxWidth, area.Width)));
        var x = Math.Clamp(p.X, 0, Math.Max(0, area.Width - width));
        // Moved up as far as needed to show all of it; it only scrolls when the view is lower than the content.
        var y = Math.Clamp(p.Y, 0, Math.Max(0, area.Height - Bounds.Height));
        Margin = new Thickness(x, y, 0, 0);
        Width = width;
        MaxHeight = area.Height;
    }
}
