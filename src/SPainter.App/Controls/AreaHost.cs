using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using SPainter.Core.Config;
using SPainter.Core.Layout;

namespace SPainter.App.Controls;

/// <summary>What an area can show. <paramref name="Single"/>: at most one on screen (choosing it elsewhere swaps).</summary>
public sealed record AreaView(string Id, string Title, string Icon, Func<(Control Content, Control? Actions)> Create, bool Single = false);

/// <summary>
/// The work space: areas that the user splits, joins and fills as in Blender (see <see cref="AreaLayout"/>). The frames are
/// children for good, only shown, hidden and moved, so a view (also a 3D view) is never torn down by a layout change.
/// </summary>
public sealed class AreaHost : Panel
{
    const double Gap = 6;
    IReadOnlyList<AreaView> _views = [];
    AreaLayout _layout = new([new Area()]);
    readonly Dictionary<Area, Frame> _shown = [];
    readonly List<Frame> _frames = [];
    readonly List<(Thumb Thumb, AreaBorder Border)> _borders = [];
    bool _locked;
    Func<AreaView, bool> _usableWhileLocked = _ => true;
    /// <summary>Areas before and after a change the user made.</summary>
    public event Action<List<Area>, List<Area>>? LayoutChanged;
    List<Area> _before = [];
    readonly Canvas _overlay = new() { IsVisible = false, Background = Avalonia.Media.Brushes.Transparent, ZIndex = 10, Focusable = true, ClipToBounds = true };
    readonly Border _mark = new() { IsHitTestVisible = false };
    public IReadOnlyList<AreaView> Views => _views;

    public void Setup(IReadOnlyList<AreaView> views, List<Area> areas)
    {
        _views = views;
        _overlay.Children.Add(_mark);
        Children.Add(_overlay);
        SetupSplitMode();
        Show(areas);
    }

    public void Show(List<Area> areas)
    {
        _layout = new AreaLayout(AreaLayout.Copy(areas.Where(a => _views.Any(v => v.Id == a.View))));
        if (!_layout.IsValid()) _layout = new AreaLayout([new Area { View = _views[0].Id }]);
        _before = AreaLayout.Copy(_layout.Areas);
        Rebuild();
    }

    /// <summary>While baking: areas that could change the project are disabled.</summary>
    public void Lock(bool locked, Func<AreaView, bool> usable)
    {
        (_locked, _usableWhileLocked) = (locked, usable);
        ApplyLock();
    }
    void ApplyLock()
    {
        foreach (var f in _frames)
        {
            f.Content.IsEnabled = !_locked || _usableWhileLocked(f.View);
            f.Header.IsEnabled = !_locked;
        }
    }

    #region Frames
    sealed class Frame
    {
        public required AreaView View;
        public required Border Root;
        public required Control Header;
        public required Control Content;
        public required AccentComboBox Box;
        public Area? Area;
    }

    /// <summary>The icon of a view, as it shows in the area dropdown and the Window menu.</summary>
    public static LucideIcon Icon(AreaView view)
    {
        var icon = new LucideIcon { Path = $"avares://SPainter/Assets/icons/{view.Icon}.svg", Width = 14, Height = 14 };
        icon.Bind(LucideIcon.CurrentColorProperty, icon.GetResourceObservable("TextIconColor"));
        return icon;
    }
    static readonly FuncDataTemplate<AreaView> ViewRow = new((v, _) => v == null ? null
        : new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Icon(v), new TextBlock { Text = v.Title, VerticalAlignment = VerticalAlignment.Center } } });

    Frame Create(AreaView view)
    {
        var box = new AccentComboBox { Size = AccentButtonSize.Small, MinWidth = 0, MaxWidth = 160, HorizontalAlignment = HorizontalAlignment.Left, ItemsSource = _views, ItemTemplate = ViewRow };
        box.Classes.Add("flat");
        ToolTip.SetTip(box, "What this area shows");
        var more = new AccentButton { Size = AccentButtonSize.Small, Icon = "ellipsis-vertical" };
        more.Classes.Add("flat");
        ToolTip.SetTip(more, "Split, join or close this area (also: right click the bar or a border)");
        var (content, actions) = view.Create();
        DockPanel.SetDock(more, Dock.Right);
        var bar = new DockPanel { Children = { more } };
        if (actions != null) { DockPanel.SetDock(actions, Dock.Right); bar.Children.Add(actions); }
        bar.Children.Add(box); // side by side, never on top of each other
        var header = new Border { ClipToBounds = true, Child = bar };
        header.Classes.Add("areaHeader");
        var grip = new Thumb { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        grip.Classes.Add("areaCorner");
        ToolTip.SetTip(grip, "Drag into this area to split it, onto a neighbor to join");
        var body = new Panel { Children = { content, grip } };
        DockPanel.SetDock(header, Dock.Top);
        var root = new Border { Child = new DockPanel { Children = { header, body } } };
        root.Classes.Add("area");
        var frame = new Frame { View = view, Root = root, Header = header, Content = content, Box = box };
        more.Click += (_, _) => Open(more, AreaItems(frame), false);
        OnRightClick(header, _ => Open(header, AreaItems(frame), true));
        OnRightClick(grip, _ => Open(grip, AreaItems(frame), true));
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0 && frame.Area is { } a && _views[box.SelectedIndex].Id != a.View) Change(a, _views[box.SelectedIndex]); };
        Vector dragged = default;
        Point pressed = default;
        grip.DragStarted += (_, e) => { dragged = default; pressed = root.Bounds.BottomRight - new Point(10, 10); };
        grip.DragDelta += (_, e) => { dragged = e.Vector; Preview(frame, pressed + dragged, dragged); };
        grip.DragCompleted += (_, e) => { _overlay.IsVisible = false; Released(frame, pressed + dragged, dragged); };
        _frames.Add(frame);
        Children.Add(root);
        return frame;
    }

    /// <summary>The corner was let go: inside the area it splits, over a neighbor it takes that one over.</summary>
    void Released(Frame frame, Point at, Vector dragged)
    {
        if (frame.Area is not { } area || dragged.Length < 24) return;
        var (x, y) = (at.X / Bounds.Width, at.Y / Bounds.Height);
        if (x > area.L && x < area.R && y > area.T && y < area.B)
        {
            var sideBySide = Math.Abs(dragged.X) > Math.Abs(dragged.Y);
            Split(area, sideBySide, sideBySide ? (x - area.L) / (area.R - area.L) : (y - area.T) / (area.B - area.T));
            return;
        }
        if (Toward(area, x, y) is { } side) Join(frame, side);
    }

    /// <summary>The side of the area a point outside lies on (the one it is furthest beyond).</summary>
    static AreaSide? Toward(Area a, double x, double y)
    {
        var (left, right, up, down) = (a.L - x, x - a.R, a.T - y, y - a.B);
        var most = Math.Max(Math.Max(left, right), Math.Max(up, down));
        return most <= 0 ? null : most == left ? AreaSide.Left : most == right ? AreaSide.Right : most == up ? AreaSide.Up : AreaSide.Down;
    }

    /// <summary>Another area of a view that may exist only once gets something else.</summary>
    string CopyOf(string view) => !_views.First(v => v.Id == view).Single ? view
        : (_views.FirstOrDefault(v => v.Single && _layout.Areas.All(a => a.View != v.Id)) ?? _views.First(v => !v.Single)).Id;

    bool Joined(AreaLayout layout, Area area, AreaSide side) => Bounds.Width > 0 && Bounds.Height > 0 &&
        layout.JoinToward(area, side, CopyOf, AppConfig.Style.Size.AreaMin / Bounds.Width, AppConfig.Style.Size.AreaMin / Bounds.Height);

    /// <summary>Whether the join would work, tried on a copy.</summary>
    bool CanJoin(Area area, AreaSide side)
    {
        var copy = AreaLayout.Copy(_layout.Areas);
        return Joined(new AreaLayout(copy), copy[_layout.Areas.IndexOf(area)], side);
    }

    void Join(Frame frame, AreaSide side)
    {
        if (frame.Area is { } area && Joined(_layout, area, side)) Commit();
    }

    void Close(Frame frame)
    {
        if (frame.Area is { } a && _layout.Close(a)) Commit();
    }

    /// <summary>Puts a new area with this view on the screen: the largest area gives half of itself.</summary>
    public bool Add(string view)
    {
        var target = _views.First(v => v.Id == view);
        if (target.Single && _layout.Areas.Any(a => a.View == view)) return false;
        var largest = _layout.Areas.MaxBy(a => (a.R - a.L) * Bounds.Width * (a.B - a.T) * Bounds.Height)!;
        _layout.Split(largest, (largest.R - largest.L) * Bounds.Width > (largest.B - largest.T) * Bounds.Height, 0.5, view);
        Commit();
        return true;
    }

    #region Right click menus and split with a line under the mouse
    static void OnRightClick(Control control, Action<PointerReleasedEventArgs> open) => control.AddHandler(PointerReleasedEvent, (_, e) =>
    {
        if (e.InitialPressMouseButton != MouseButton.Right) return;
        e.Handled = true;
        open(e);
    }, RoutingStrategies.Bubble, handledEventsToo: true); // the thumbs mark their releases handled

    static void Open(Control at, List<Control> items, bool atPointer)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (var item in items) menu.Items.Add(item);
        menu.ShowAt(at, atPointer);
    }

    static MenuItem Item(string text, Action click, bool enabled = true)
    {
        var item = new MenuItem { Header = text, IsEnabled = enabled };
        item.Click += (_, _) => click();
        return item;
    }
    List<Control> SplitItems() => [Item("Split Vertical", () => StartSplit(true)), Item("Split Horizontal", () => StartSplit(false)), new Separator()];

    List<Control> AreaItems(Frame frame)
    {
        var items = SplitItems();
        foreach (var side in Enum.GetValues<AreaSide>()) items.Add(Item($"Join {side}", () => Join(frame, side), frame.Area is { } a && CanJoin(a, side)));
        items.Add(new Separator());
        items.Add(Item("Close Area", () => Close(frame), _layout.Areas.Count > 1));
        return items;
    }

    /// <summary>Menu of a line between areas: split, or let one side take over the other.</summary>
    List<Control> BorderItems(AreaBorder border, Point at)
    {
        var p = border.Vertical ? at.Y / Bounds.Height : at.X / Bounds.Width;
        Area? Under(IReadOnlyList<Area> side) => side.FirstOrDefault(a => border.Vertical ? p >= a.T && p <= a.B : p >= a.L && p <= a.R) ?? side.FirstOrDefault();
        MenuItem Take(Area? area, AreaSide side) => Item($"Join {side}", () => { if (area != null) Join(_shown[area], side); }, area != null && CanJoin(area, side));
        var items = SplitItems();
        items.Add(Take(Under(border.After), border.Vertical ? AreaSide.Left : AreaSide.Up));
        items.Add(Take(Under(border.Before), border.Vertical ? AreaSide.Right : AreaSide.Down));
        return items;
    }

    bool _sideBySide;

    void StartSplit(bool sideBySide)
    {
        _sideBySide = sideBySide;
        _mark.IsVisible = false;
        _overlay.IsHitTestVisible = true;
        _overlay.IsVisible = true;
        Dispatcher.UIThread.Post(() => _overlay.Focus(), DispatcherPriority.Input); // after the menu gave the focus back
    }

    Area? AreaAt(Point at) => _layout.Areas.FirstOrDefault(a => Place(a, Bounds.Size).Contains(at));

    void SetupSplitMode()
    {
        _mark.Classes.Add("areaMark");
        _overlay.PointerMoved += (_, e) =>
        {
            var at = e.GetPosition(this);
            if (AreaAt(at) is { } a) Line(a, _sideBySide, at);
        };
        _overlay.PointerPressed += (_, e) =>
        {
            var at = e.GetPosition(this);
            var left = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed;
            _overlay.IsVisible = false;
            if (left && AreaAt(at) is { } a) Split(a, _sideBySide, _sideBySide ? (at.X / Bounds.Width - a.L) / (a.R - a.L) : (at.Y / Bounds.Height - a.T) / (a.B - a.T));
            e.Handled = true;
        };
        _overlay.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) _overlay.IsVisible = false;
            else if (e.Key == Key.Tab) _sideBySide = !_sideBySide;
            else return;
            e.Handled = true;
        };
    }

    /// <summary>While the corner is dragged: the cut line inside, or the covered neighbor side outside.</summary>
    void Preview(Frame frame, Point at, Vector dragged)
    {
        if (frame.Area is not { } a) return;
        _overlay.IsHitTestVisible = false;
        _overlay.IsVisible = dragged.Length >= 24;
        var (x, y) = (at.X / Bounds.Width, at.Y / Bounds.Height);
        if (Toward(a, x, y) is not { } side) { Line(a, Math.Abs(dragged.X) > Math.Abs(dragged.Y), at); return; }
        var copy = AreaLayout.Copy(_layout.Areas);
        var grown = copy[_layout.Areas.IndexOf(a)];
        _mark.IsVisible = Joined(new AreaLayout(copy), grown, side);
        if (_mark.IsVisible) Mark(Place(grown, Bounds.Size));
    }

    void Line(Area a, bool sideBySide, Point at)
    {
        var r = Place(a, Bounds.Size);
        _mark.IsVisible = r.Contains(at);
        Mark(sideBySide ? new Rect(at.X - 1, r.Y, 2, r.Height) : new Rect(r.X, at.Y - 1, r.Width, 2));
    }

    void Mark(Rect r)
    {
        Canvas.SetLeft(_mark, r.X);
        Canvas.SetTop(_mark, r.Y);
        (_mark.Width, _mark.Height) = (r.Width, r.Height);
    }
    #endregion

    void Split(Area area, bool sideBySide, double at)
    {
        var min = AppConfig.Style.Size.AreaMin * 2;
        if ((sideBySide ? (area.R - area.L) * Bounds.Width : (area.B - area.T) * Bounds.Height) < min) return;
        var frame = _shown[area];
        // The same view again, or for single ones something not on screen yet.
        var view = !frame.View.Single ? frame.View : _views.FirstOrDefault(v => v.Single && _layout.Areas.All(a => a.View != v.Id)) ?? _views.First(v => !v.Single);
        _layout.Split(area, sideBySide, at, view.Id);
        Commit();
    }

    void Change(Area area, AreaView view)
    {
        if (view.Single && _layout.Areas.FirstOrDefault(a => a != area && a.View == view.Id) is { } other) other.View = area.View;
        area.View = view.Id;
        Commit();
    }
    #endregion

    void Commit()
    {
        var (before, after) = (_before, AreaLayout.Copy(_layout.Areas));
        if (Same(before, after)) return; // a click on a border moves nothing; its menu needs the border to stay
        Rebuild();
        _before = after;
        LayoutChanged?.Invoke(before, after);
    }

    static bool Same(List<Area> a, List<Area> b) => a.Count == b.Count && a.Zip(b).All(p => (p.First.View, p.First.L, p.First.T, p.First.R, p.First.B) == (p.Second.View, p.Second.L, p.Second.T, p.Second.R, p.Second.B));
    /// <summary>Gives every area a frame of its view (keeping the one it has) and rebuilds the borders.</summary>
    void Rebuild()
    {
        var keep = _shown.Where(p => _layout.Areas.Contains(p.Key) && p.Value.View.Id == p.Key.View).ToDictionary();
        _shown.Clear();
        foreach (var f in _frames) f.Area = null;
        foreach (var (a, f) in keep) { _shown[a] = f; f.Area = a; }
        foreach (var a in _layout.Areas.Where(a => !_shown.ContainsKey(a)))
        {
            var view = _views.First(v => v.Id == a.View);
            var frame = _frames.FirstOrDefault(f => f.Area == null && f.View == view) ?? Create(view);
            _shown[a] = frame;
            frame.Area = a;
        }
        foreach (var f in _frames)
        {
            f.Root.IsVisible = f.Area != null;
            f.Box.SelectedIndex = _views.ToList().IndexOf(f.View);
        }
        foreach (var (thumb, _) in _borders) Children.Remove(thumb);
        _borders.Clear();
        foreach (var border in _layout.Borders())
        {
            var thumb = new Thumb { Cursor = new Cursor(border.Vertical ? StandardCursorType.SizeWestEast : StandardCursorType.SizeNorthSouth) };
            thumb.Classes.Add(border.Vertical ? "areaBorderV" : "areaBorderH");
            var index = _borders.Count;
            thumb.DragDelta += (_, e) =>
            {
                var b = _borders[index].Border;
                var size = b.Vertical ? Bounds.Width : Bounds.Height;
                _borders[index] = (thumb, AreaLayout.Move(b, b.Position + (b.Vertical ? e.Vector.X : e.Vector.Y) / size, AppConfig.Style.Size.AreaMin / size));
                InvalidateArrange();
            };
            thumb.DragCompleted += (_, _) => Commit();
            OnRightClick(thumb, e => Open(thumb, BorderItems(_borders[index].Border, e.GetPosition(this)), true));
            _borders.Add((thumb, border));
            Children.Add(thumb);
        }
        ApplyLock();
        InvalidateMeasure();
        InvalidateArrange();
    }

    Rect Place(Area a, Size size)
    {
        double l = a.L * size.Width + (a.L > 0.001 ? Gap / 2 : 0), r = a.R * size.Width - (a.R < 0.999 ? Gap / 2 : 0);
        double t = a.T * size.Height + (a.T > 0.001 ? Gap / 2 : 0), b = a.B * size.Height - (a.B < 0.999 ? Gap / 2 : 0);
        return new Rect(l, t, Math.Max(0, r - l), Math.Max(0, b - t));
    }

    protected override Size MeasureOverride(Size available)
    {
        var size = new Size(double.IsFinite(available.Width) ? available.Width : 0, double.IsFinite(available.Height) ? available.Height : 0);
        foreach (var f in _frames) f.Root.Measure(f.Area is { } a ? Place(a, size).Size : default);
        foreach (var (thumb, _) in _borders) thumb.Measure(size);
        _overlay.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size size)
    {
        foreach (var f in _frames) if (f.Area is { } a) f.Root.Arrange(Place(a, size));
        _overlay.Arrange(new Rect(size));
        foreach (var (thumb, b) in _borders)
            thumb.Arrange(b.Vertical
                ? new Rect(b.Position * size.Width - Gap / 2, b.From * size.Height, Gap, (b.To - b.From) * size.Height)
                : new Rect(b.From * size.Width, b.Position * size.Height - Gap / 2, (b.To - b.From) * size.Width, Gap));
        return size;
    }
}
