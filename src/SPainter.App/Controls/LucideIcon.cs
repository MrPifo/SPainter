using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Serilog;

namespace SPainter.App.Controls;

/// <summary>
/// Draws a Lucide-style SVG icon (path, rect, circle, ellipse, line, polyline, polygon; stroke/fill "currentColor")
/// as native Avalonia geometry. Each file is parsed once per process and shared; a color change only re-renders.
/// Replaces Svg.Controls.Skia, which re-parsed on every Path/CurrentColor change and started a Task each time.
/// </summary>
public class LucideIcon : Control
{
    public static readonly StyledProperty<string?> PathProperty = AvaloniaProperty.Register<LucideIcon, string?>(nameof(Path));
    public static readonly StyledProperty<Color?> CurrentColorProperty = AvaloniaProperty.Register<LucideIcon, Color?>(nameof(CurrentColor));

    /// <summary>"/Assets/icons/x.svg" (this assembly) or a full "avares://" URI.</summary>
    public string? Path { get => GetValue(PathProperty); set => SetValue(PathProperty, value); }

    public Color? CurrentColor { get => GetValue(CurrentColorProperty); set => SetValue(CurrentColorProperty, value); }

    private static readonly Dictionary<string, IconData?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly string AssemblyName = typeof(LucideIcon).Assembly.GetName().Name!;

    private IconData? _icon;
    private Color _penColor;
    private ImmutablePen? _pen;
    private ImmutableSolidColorBrush? _fill;

    static LucideIcon()
    {
        AffectsRender<LucideIcon>(PathProperty, CurrentColorProperty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PathProperty)
        {
            _icon = Load(Path);
            _pen = null;
        }
        else if (change.Property == CurrentColorProperty)
        {
            _pen = null;
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var box = _icon?.ViewBox ?? new Rect(0, 0, 24, 24);
        return new Size(Math.Min(box.Width, availableSize.Width), Math.Min(box.Height, availableSize.Height));
    }

    public override void Render(DrawingContext context)
    {
        var icon = _icon;
        if (icon == null || icon.Parts.Count == 0) return;
        var box = icon.ViewBox;
        var size = Bounds.Size;
        var scale = Math.Min(size.Width / box.Width, size.Height / box.Height);
        if (!(scale > 0) || double.IsInfinity(scale)) return;

        var color = CurrentColor ?? Colors.Black;
        if (_pen == null || _penColor != color)
        {
            _penColor = color;
            _fill = new ImmutableSolidColorBrush(color);
            _pen = new ImmutablePen(_fill, icon.StrokeWidth, null, icon.LineCap, icon.LineJoin);
        }

        var dx = (size.Width - box.Width * scale) / 2 - box.X * scale;
        var dy = (size.Height - box.Height * scale) / 2 - box.Y * scale;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(dx, dy)))
        {
            foreach (var part in icon.Parts)
                context.DrawGeometry(part.Fill ? _fill : null, part.Stroke ? _pen : null, part.Geometry);
        }
    }

    private static IconData? Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        lock (Cache)
        {
            if (Cache.TryGetValue(path, out var cached)) return cached;
        }

        IconData? data;
        try
        {
            var uri = path.StartsWith("avares://", StringComparison.OrdinalIgnoreCase)
                ? new Uri(path)
                : new Uri($"avares://{AssemblyName}/{path.TrimStart('/')}");
            using var stream = AssetLoader.Open(uri);
            data = Parse(XDocument.Load(stream).Root!);
        }
        catch (Exception e)
        {
            Log.Warning("Icon {Path} could not be loaded: {Error}", path, e.Message);
            data = null;
        }

        lock (Cache) Cache[path] = data;
        return data;
    }

    private sealed record Part(Geometry Geometry, bool Stroke, bool Fill);

    private sealed record IconData(Rect ViewBox, double StrokeWidth, PenLineCap LineCap, PenLineJoin LineJoin, List<Part> Parts);

    private static IconData Parse(XElement root)
    {
        var box = new Rect(0, 0, Num(root, "width", 24), Num(root, "height", 24));
        if ((string?)root.Attribute("viewBox") is { } viewBox)
        {
            var v = viewBox.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(ParseNum).ToArray();
            if (v.Length == 4 && v[2] > 0 && v[3] > 0) box = new Rect(v[0], v[1], v[2], v[3]);
        }

        var parts = new List<Part>();
        Walk(root, (string?)root.Attribute("stroke") ?? "none", (string?)root.Attribute("fill") ?? "black", parts);

        return new IconData(box, Num(root, "stroke-width", 1),
            (string?)root.Attribute("stroke-linecap") switch { "round" => PenLineCap.Round, "square" => PenLineCap.Square, _ => PenLineCap.Flat },
            (string?)root.Attribute("stroke-linejoin") switch { "round" => PenLineJoin.Round, "bevel" => PenLineJoin.Bevel, _ => PenLineJoin.Miter },
            parts);
    }

    private static void Walk(XElement parent, string stroke, string fill, List<Part> parts)
    {
        foreach (var e in parent.Elements())
        {
            var s = (string?)e.Attribute("stroke") ?? stroke;
            var f = (string?)e.Attribute("fill") ?? fill;
            if (e.Name.LocalName == "g")
            {
                Walk(e, s, f, parts);
                continue;
            }

            Geometry? geometry = null;
            try
            {
                geometry = e.Name.LocalName switch
                {
                    "path" => (string?)e.Attribute("d") is { Length: > 0 } d ? Geometry.Parse(d) : null,
                    "rect" => RectGeometryOf(e),
                    "circle" => new EllipseGeometry(new Rect(Num(e, "cx") - Num(e, "r"), Num(e, "cy") - Num(e, "r"), 2 * Num(e, "r"), 2 * Num(e, "r"))),
                    "ellipse" => new EllipseGeometry(new Rect(Num(e, "cx") - Num(e, "rx"), Num(e, "cy") - Num(e, "ry"), 2 * Num(e, "rx"), 2 * Num(e, "ry"))),
                    "line" => new LineGeometry(new Point(Num(e, "x1"), Num(e, "y1")), new Point(Num(e, "x2"), Num(e, "y2"))),
                    "polyline" => Poly(e, close: false),
                    "polygon" => Poly(e, close: true),
                    _ => null,
                };
            }
            catch (Exception ex)
            {
                Log.Warning("Icon element <{Element}> skipped: {Error}", e.Name.LocalName, ex.Message);
            }

            if (geometry != null) parts.Add(new Part(geometry, s != "none", f != "none"));
        }
    }

    private static Geometry RectGeometryOf(XElement e)
    {
        var rx = Num(e, "rx", double.NaN);
        var ry = Num(e, "ry", double.NaN);
        if (double.IsNaN(rx)) rx = double.IsNaN(ry) ? 0 : ry;
        if (double.IsNaN(ry)) ry = rx;
        return new RectangleGeometry(new Rect(Num(e, "x"), Num(e, "y"), Num(e, "width"), Num(e, "height")), rx, ry);
    }

    private static Geometry? Poly(XElement e, bool close)
    {
        var n = ((string?)e.Attribute("points") ?? "").Split(new[] { ' ', ',', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(ParseNum).ToArray();
        if (n.Length < 4) return null;
        var d = new StringBuilder($"M {Fmt(n[0])},{Fmt(n[1])}");
        for (var i = 2; i + 1 < n.Length; i += 2) d.Append($" L {Fmt(n[i])},{Fmt(n[i + 1])}");
        if (close) d.Append(" Z");
        return Geometry.Parse(d.ToString());
    }

    private static double Num(XElement e, string name, double fallback = 0)
        => (string?)e.Attribute(name) is { } v && double.TryParse(v.Replace("px", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : fallback;

    private static double ParseNum(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static string Fmt(double d) => d.ToString(CultureInfo.InvariantCulture);
}
