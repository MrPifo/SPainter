using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using SPainter.Core.Config;

namespace SPainter.App.Controls;

/// <summary>
/// The app's color picker: thin hue ring with a saturation/value square inside, hex box, screen pipette
/// and slim RGB or HSV sliders with number boxes.
/// </summary>
public class ColorPickerPanel : StackPanel
{
    const double PanelWidth = 220;
    static bool _rgb;
    readonly HueSquare _square = new();
    readonly TextBox _hex = new() { Classes = { "compact" } };
    readonly AccentButton _rgbButton, _hsvButton;
    readonly Channel[] _channels;
    HsvColor _hsv;
    bool _syncing, _alphaEnabled = true;

    /// <summary>The user changed the color (not raised by <see cref="Show"/>).</summary>
    public event Action<HsvColor>? Changed;

    public ColorPickerPanel()
    {
        Width = PanelWidth;
        Spacing = 8;
        Margin = Thickness.Parse(AppConfig.Style.Space.Picker);
        // The panel takes the focus: no blinking caret on open, and a click beside a box ends typing.
        Focusable = true;
        FocusAdorner = null;
        AddHandler(PointerPressedEvent, (_, e) => { if ((e.Source as Visual)?.FindAncestorOfType<TextBox>(true) == null) Focus(); }, RoutingStrategies.Tunnel);
        _channels = [new(this, 0), new(this, 1), new(this, 2), new(this, 3)];
        _square.Changed += Apply;
        _hex.TextChanged += (_, _) => { if (!_syncing && ColorField.TryParseHex(_hex.Text) is { } c) Apply(c.ToHsv()); };
        var pipette = new AccentButton { Size = AccentButtonSize.Small, Icon = "pipette", Cursor = new Cursor(StandardCursorType.Cross) };
        ToolTip.SetTip(pipette, "Pick a color from the screen: hold the button and release over a color");
        pipette.AddHandler(PointerReleasedEvent, Picked, RoutingStrategies.Bubble, handledEventsToo: true);
        if (!OperatingSystem.IsWindows()) pipette.IsVisible = false;
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        Grid.SetColumn(pipette, 1);
        head.Children.AddRange([_hex, pipette]);
        _rgbButton = ModeButton("RGB", AccentButtonGroup.Start, true);
        _hsvButton = ModeButton("HSV", AccentButtonGroup.End, false);
        var modes = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = -1, Children = { _rgbButton, _hsvButton } };
        Children.AddRange([_square, head, modes]);
        Children.AddRange(_channels.Select(c => c.Row));
    }
    AccentButton ModeButton(string text, AccentButtonGroup group, bool rgb)
    {
        var button = new AccentButton { Content = text, Size = AccentButtonSize.Small, Group = group, IsToggle = true, ToggleOnClick = false };
        button.Click += (_, _) => { _rgb = rgb; Refresh(); };
        return button;
    }
    public bool IsAlphaEnabled { get => _alphaEnabled; set { _alphaEnabled = value; _channels[3].Row.IsVisible = value; } }
    /// <summary>Shows a color that came from outside (opening, typed hex, undo).</summary>
    public void Show(HsvColor color)
    {
        _hsv = color;
        Refresh();
    }
    public Color Current => _hsv.ToRgb();
    void Apply(HsvColor color)
    {
        _hsv = color;
        Refresh();
        Changed?.Invoke(color);
    }
    void Refresh()
    {
        _syncing = true;
        try
        {
            var rgb = _hsv.ToRgb();
            _square.Color = _hsv;
            // The box being typed in keeps its text.
            if (!_hex.IsFocused || ColorField.TryParseHex(_hex.Text) != rgb) _hex.Text = ColorField.ToHex(rgb, _alphaEnabled);
            _rgbButton.IsChecked = _rgb;
            _hsvButton.IsChecked = !_rgb;
            foreach (var c in _channels) c.Refresh(_hsv);
        }
        finally { _syncing = false; }
    }
    void Picked(object? sender, PointerReleasedEventArgs e)
    {
        var button = (Control)sender!;
        if (!OperatingSystem.IsWindows() || new Rect(button.Bounds.Size).Contains(e.GetPosition(button)) || !GetCursorPos(out var p)) return;
        var screen = GetDC(0);
        var bgr = GetPixel(screen, p.X, p.Y);
        _ = ReleaseDC(0, screen);
        if (bgr == 0xFFFFFFFF) return;
        Apply(Color.FromArgb(_hsv.ToRgb().A, (byte)bgr, (byte)(bgr >> 8), (byte)(bgr >> 16)).ToHsv());
    }
    [StructLayout(LayoutKind.Sequential)] struct ScreenPoint { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out ScreenPoint point);
    [DllImport("user32.dll")] static extern nint GetDC(nint window);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] static extern uint GetPixel(nint dc, int x, int y);

    /// <summary>One slider row: letter, gradient track, number. Which value it edits depends on RGB or HSV.</summary>
    sealed class Channel
    {
        readonly ColorPickerPanel _owner;
        readonly int _index;
        readonly TextBlock _label = new() { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Classes = { "muted" } };
        readonly GradientTrack _track = new();
        readonly TextBox _number = new() { Classes = { "number", "centered" } };
        public Grid Row { get; } = new() { ColumnDefinitions = new ColumnDefinitions("12,*,40"), ColumnSpacing = 6 };
        double Max => _index == 3 || (!_rgb && _index > 0) ? 100 : _rgb ? 255 : 360;
        public Channel(ColorPickerPanel owner, int index)
        {
            _owner = owner; _index = index;
            Grid.SetColumn(_track, 1);
            Grid.SetColumn(_number, 2);
            Row.Children.AddRange([_label, _track, _number]);
            _track.Changed += v => Set(v * Max);
            _number.TextChanged += (_, _) =>
            {
                if (!_owner._syncing && double.TryParse(_number.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var v)) Set(Math.Clamp(v, 0, Max));
            };
        }
        double Get(HsvColor hsv)
        {
            if (_index == 3) return hsv.A * 100;
            if (_rgb) { var c = hsv.ToRgb(); return _index == 0 ? c.R : _index == 1 ? c.G : c.B; }
            return _index == 0 ? hsv.H : (_index == 1 ? hsv.S : hsv.V) * 100;
        }
        HsvColor With(HsvColor hsv, double value)
        {
            if (_index == 3) return new HsvColor(value / 100, hsv.H, hsv.S, hsv.V);
            if (!_rgb) return new HsvColor(hsv.A, _index == 0 ? Math.Min(value, 359.9) : hsv.H, _index == 1 ? value / 100 : hsv.S, _index == 2 ? value / 100 : hsv.V);
            var c = hsv.ToRgb();
            var b = (byte)Math.Round(value);
            var next = Color.FromArgb(c.A, _index == 0 ? b : c.R, _index == 1 ? b : c.G, _index == 2 ? b : c.B).ToHsv();
            // Gray has no hue: keep the old one so the ring does not jump.
            return next.S == 0 ? new HsvColor(next.A, hsv.H, 0, next.V) : next;
        }
        void Set(double value) => _owner.Apply(With(_owner._hsv, value));
        public void Refresh(HsvColor hsv)
        {
            _label.Text = _index == 3 ? "A" : (_rgb ? "RGB" : "HSV").Substring(_index, 1);
            var value = Get(hsv);
            var text = Math.Round(value).ToString(CultureInfo.CurrentCulture);
            if (!_number.IsFocused) _number.Text = text;
            var opaque = new HsvColor(1, hsv.H, hsv.S, hsv.V);
            var stops = !_rgb && _index == 0 ? HueSquare.Hues()
                : _index == 3 ? [Color.FromArgb(0, opaque.ToRgb().R, opaque.ToRgb().G, opaque.ToRgb().B), opaque.ToRgb()]
                : new[] { With(opaque, 0).ToRgb(), With(opaque, Max).ToRgb() };
            _track.Show(stops, value / Max, _index == 3);
        }
    }

    /// <summary>Thin slider with a color gradient as its track.</summary>
    sealed class GradientTrack : Control
    {
        Color[] _stops = [];
        double _value;
        bool _checker;
        public event Action<double>? Changed;
        public GradientTrack() { Height = 14; Cursor = new Cursor(StandardCursorType.Hand); }
        public void Show(Color[] stops, double value, bool checker) { (_stops, _value, _checker) = (stops, value, checker); InvalidateVisual(); }
        public override void Render(DrawingContext context)
        {
            context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
            var bar = new Rect(0, Bounds.Height / 2 - 3, Bounds.Width, 6);
            if (_checker)
                for (var x = 0.0; x < bar.Width; x += 3)
                    context.FillRectangle(Brushes.Gray, new Rect(x, bar.Y + ((int)(x / 3) % 2) * 3, Math.Min(3, bar.Width - x), 3), 0);
            context.DrawRectangle(HueSquare.Gradient(_stops, new RelativePoint(1, 0, RelativeUnit.Relative)), null, bar, 2, 2);
            var handle = new Rect(Math.Clamp(_value, 0, 1) * (Bounds.Width - 4), Bounds.Height / 2 - 7, 4, 14);
            context.DrawRectangle(Brushes.White, new Pen(Brushes.Black, 1), handle, 1, 1);
        }
        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            e.Pointer.Capture(this);
            Move(e);
        }
        protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); if (e.Pointer.Captured == this) Move(e); }
        protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); e.Pointer.Capture(null); }
        void Move(PointerEventArgs e) => Changed?.Invoke(Math.Clamp((e.GetPosition(this).X - 2) / Math.Max(1, Bounds.Width - 4), 0, 1));
    }

    /// <summary>Hue ring around a saturation (left to right) and value (bottom to top) square.</summary>
    sealed class HueSquare : Control
    {
        HsvColor _color;
        bool _ringDrag;
        public event Action<HsvColor>? Changed;
        public HsvColor Color { set { _color = value; InvalidateVisual(); } }
        static double Ring => AppConfig.Style.Size.PickerRing;
        public HueSquare()
        {
            Width = Height = AppConfig.Style.Size.Picker;
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
            Cursor = new Cursor(StandardCursorType.Cross);
        }
        public static Color[] Hues() => [.. Enumerable.Range(0, 7).Select(i => new HsvColor(1, i == 6 ? 0 : i * 60, 1, 1).ToRgb())];
        public static LinearGradientBrush Gradient(Color[] stops, RelativePoint end)
        {
            var brush = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = end };
            for (var i = 0; i < stops.Length; i++) brush.GradientStops.Add(new GradientStop(stops[i], stops.Length == 1 ? 0 : (double)i / (stops.Length - 1)));
            return brush;
        }
        Rect Square
        {
            get
            {
                var side = Math.Floor((Width / 2 - Ring - 7) * Math.Sqrt(2));
                return new Rect((Width - side) / 2, (Height - side) / 2, side, side);
            }
        }
        public override void Render(DrawingContext context)
        {
            context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
            var center = new Point(Width / 2, Height / 2);
            var radius = Width / 2 - Ring / 2 - 1;
            var hues = new ConicGradientBrush { Center = RelativePoint.Center };
            var stops = Hues();
            for (var i = 0; i < stops.Length; i++) hues.GradientStops.Add(new GradientStop(stops[i], i / 6.0));
            context.DrawEllipse(null, new Pen(hues, Ring), center, radius, radius);
            var square = Square;
            var right = new RelativePoint(1, 0, RelativeUnit.Relative);
            var down = new RelativePoint(0, 1, RelativeUnit.Relative);
            context.DrawRectangle(Gradient([Colors.White, new HsvColor(1, _color.H, 1, 1).ToRgb()], right), null, square, 2, 2);
            context.DrawRectangle(Gradient([Avalonia.Media.Color.FromArgb(0, 0, 0, 0), Colors.Black], down), null, square, 2, 2);
            var angle = _color.H * Math.PI / 180;
            Dot(context, center + new Vector(Math.Sin(angle), -Math.Cos(angle)) * radius);
            Dot(context, new Point(square.X + _color.S * square.Width, square.Bottom - _color.V * square.Height));
        }
        static void Dot(DrawingContext context, Point at)
        {
            context.DrawEllipse(null, new Pen(Brushes.Black, 3.5), at, 5, 5);
            context.DrawEllipse(null, new Pen(Brushes.White, 1.5), at, 5, 5);
        }
        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            _ringDrag = !Square.Inflate(4).Contains(e.GetPosition(this));
            e.Pointer.Capture(this);
            Move(e);
        }
        protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); if (e.Pointer.Captured == this) Move(e); }
        protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); e.Pointer.Capture(null); }
        void Move(PointerEventArgs e)
        {
            var p = e.GetPosition(this);
            if (_ringDrag)
            {
                var hue = Math.Atan2(p.X - Width / 2, Height / 2 - p.Y) * 180 / Math.PI;
                Changed?.Invoke(new HsvColor(_color.A, Math.Min((hue + 360) % 360, 359.9), _color.S, _color.V));
                return;
            }
            var square = Square;
            Changed?.Invoke(new HsvColor(_color.A, _color.H, Math.Clamp((p.X - square.X) / square.Width, 0, 1), Math.Clamp((square.Bottom - p.Y) / square.Height, 0, 1)));
        }
    }
}
