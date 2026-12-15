namespace SPainter.Core.Layout;

/// <summary>One window area: a rectangle in 0..1 of the work space and what it shows.</summary>
public sealed class Area
{
    public string View { get; set; } = "";
    public double L { get; set; }
    public double T { get; set; }
    public double R { get; set; } = 1;
    public double B { get; set; } = 1;
}

public enum AreaSide { Left, Right, Up, Down }

/// <summary>A line between areas that can be dragged: everything before it and everything after it.</summary>
public sealed record AreaBorder(bool Vertical, double Position, double From, double To, IReadOnlyList<Area> Before, IReadOnlyList<Area> After);

/// <summary>
/// Areas that tile the unit square, as in Blender: an area can be split, two areas with a whole common edge can be joined,
/// and dragging a border moves every edge on that line.
/// </summary>
public sealed class AreaLayout(List<Area> areas)
{
    const double Eps = 1e-6;
    public List<Area> Areas { get; } = areas;
    static bool Same(double a, double b) => Math.Abs(a - b) < Eps;

    /// <summary>Cuts <paramref name="area"/> at <paramref name="at"/> (0..1 of its size); the new part is right or below.</summary>
    public Area Split(Area area, bool sideBySide, double at, string view)
    {
        at = Math.Clamp(at, 0.05, 0.95);
        var other = new Area { View = view, L = area.L, T = area.T, R = area.R, B = area.B };
        if (sideBySide) area.R = other.L = area.L + (area.R - area.L) * at;
        else area.B = other.T = area.T + (area.B - area.T) * at;
        Areas.Add(other);
        return other;
    }

    public static bool CanJoin(Area a, Area b) => a != b &&
        ((Same(a.T, b.T) && Same(a.B, b.B) && (Same(a.R, b.L) || Same(a.L, b.R))) ||
         (Same(a.L, b.L) && Same(a.R, b.R) && (Same(a.B, b.T) || Same(a.T, b.B))));

    /// <summary><paramref name="keep"/> takes over the space of <paramref name="other"/>.</summary>
    public bool Join(Area keep, Area other)
    {
        if (!CanJoin(keep, other)) return false;
        (keep.L, keep.T, keep.R, keep.B) = (Math.Min(keep.L, other.L), Math.Min(keep.T, other.T), Math.Max(keep.R, other.R), Math.Max(keep.B, other.B));
        Areas.Remove(other);
        return true;
    }

    /// <summary>
    /// The area grows over what lies next to it on one side, as in Blender. The edges need not match: what the growing
    /// area does not cover of a neighbor stays as an area of its own.
    /// </summary>
    /// <param name="copyView">View for a further piece of a cut neighbor (some views exist only once).</param>
    /// <param name="minW">Smallest width a remaining piece may have (0..1); <paramref name="minH"/> the height.</param>
    public bool JoinToward(Area keep, AreaSide side, Func<string, string> copyView, double minW = 0, double minH = 0)
    {
        // Everything is computed as if the neighbor were on the right.
        (double L, double T, double R, double B) In(Area a) => side switch
        {
            AreaSide.Right => (a.L, a.T, a.R, a.B),
            AreaSide.Left => (1 - a.R, a.T, 1 - a.L, a.B),
            AreaSide.Down => (a.T, a.L, a.B, a.R),
            _ => (1 - a.B, a.L, 1 - a.T, a.R),
        };
        void Out(Area a, (double L, double T, double R, double B) x) => (a.L, a.T, a.R, a.B) = side switch
        {
            AreaSide.Right => (x.L, x.T, x.R, x.B),
            AreaSide.Left => (1 - x.R, x.T, 1 - x.L, x.B),
            AreaSide.Down => (x.T, x.L, x.B, x.R),
            _ => (x.T, 1 - x.R, x.B, 1 - x.L),
        };
        var k = In(keep);
        var next = Areas.Where(a => a != keep && Same(In(a).L, k.R) && In(a).T < k.B - Eps && In(a).B > k.T + Eps).ToList();
        if (next.Count == 0) return false;
        var depth = next.Min(a => In(a).R);
        var (min1, min2) = side is AreaSide.Left or AreaSide.Right ? (minW, minH) : (minH, minW);
        var cuts = next.Select(a =>
        {
            var n = In(a);
            var pieces = new List<(double L, double T, double R, double B)>();
            if (n.T < k.T - Eps) pieces.Add((n.L, n.T, n.R, k.T));
            if (n.B > k.B + Eps) pieces.Add((n.L, k.B, n.R, n.B));
            if (n.R > depth + Eps) pieces.Add((depth, Math.Max(n.T, k.T), n.R, Math.Min(n.B, k.B)));
            return (Area: a, Pieces: pieces.OrderByDescending(p => (p.R - p.L) * (p.B - p.T)).ToList());
        }).ToList();
        if (cuts.Any(c => c.Pieces.Any(p => p.R - p.L < min1 - Eps || p.B - p.T < min2 - Eps))) return false;
        Out(keep, (k.L, k.T, depth, k.B));
        foreach (var (area, pieces) in cuts)
        {
            if (pieces.Count == 0) { Areas.Remove(area); continue; }
            Out(area, pieces[0]); // the largest piece keeps the view
            foreach (var piece in pieces.Skip(1))
            {
                var extra = new Area { View = copyView(area.View) };
                Out(extra, piece);
                Areas.Add(extra);
            }
        }
        return true;
    }

    /// <summary>Copies, for undo and saving.</summary>
    public static List<Area> Copy(IEnumerable<Area> areas) => [.. areas.Select(a => new Area { View = a.View, L = a.L, T = a.T, R = a.R, B = a.B })];

    /// <summary>Removes an area; the neighbors on one of its sides grow into the gap.</summary>
    public bool Close(Area a)
    {
        if (Areas.Count < 2) return false;
        foreach (var side in new[] { 0, 1, 2, 3 })
        {
            var next = Areas.Where(n => n != a && side switch
            {
                0 => Same(n.R, a.L) && n.T > a.T - Eps && n.B < a.B + Eps,
                1 => Same(n.L, a.R) && n.T > a.T - Eps && n.B < a.B + Eps,
                2 => Same(n.B, a.T) && n.L > a.L - Eps && n.R < a.R + Eps,
                _ => Same(n.T, a.B) && n.L > a.L - Eps && n.R < a.R + Eps,
            }).ToList();
            var covered = side < 2 ? next.Sum(n => n.B - n.T) : next.Sum(n => n.R - n.L);
            if (!Same(covered, side < 2 ? a.B - a.T : a.R - a.L)) continue;
            foreach (var n in next)
                if (side == 0) n.R = a.R; else if (side == 1) n.L = a.L; else if (side == 2) n.B = a.B; else n.T = a.T;
            Areas.Remove(a);
            return true;
        }
        return false;
    }

    public List<AreaBorder> Borders()
    {
        var result = new List<AreaBorder>();
        foreach (var vertical in new[] { true, false })
        {
            double Start(Area a) => vertical ? a.L : a.T;
            double End(Area a) => vertical ? a.R : a.B;
            double Low(Area a) => vertical ? a.T : a.L;
            double High(Area a) => vertical ? a.B : a.R;
            var lines = new List<double>();
            foreach (var a in Areas) if (End(a) < 1 - Eps && !lines.Any(x => Same(x, End(a)))) lines.Add(End(a));
            foreach (var line in lines)
            {
                var touching = Areas.Where(a => Same(End(a), line) || Same(Start(a), line)).OrderBy(Low).ToList();
                // Pieces of the line that do not overlap move on their own.
                for (var i = 0; i < touching.Count;)
                {
                    var group = new List<Area> { touching[i] };
                    var (from, to) = (Low(touching[i]), High(touching[i]));
                    for (i++; i < touching.Count && Low(touching[i]) < to - Eps; i++) { group.Add(touching[i]); to = Math.Max(to, High(touching[i])); }
                    result.Add(new AreaBorder(vertical, line, from, to, [.. group.Where(a => Same(End(a), line))], [.. group.Where(a => Same(Start(a), line))]));
                }
            }
        }
        return result;
    }

    /// <summary>Drags a border; no area on either side gets smaller than <paramref name="min"/> (0..1).</summary>
    public static AreaBorder Move(AreaBorder border, double to, double min)
    {
        var low = border.Before.Max(a => border.Vertical ? a.L : a.T) + min;
        var high = border.After.Min(a => border.Vertical ? a.R : a.B) - min;
        if (low > high) return border;
        to = Math.Clamp(to, low, high);
        foreach (var a in border.Before) if (border.Vertical) a.R = to; else a.B = to;
        foreach (var a in border.After) if (border.Vertical) a.L = to; else a.T = to;
        return border with { Position = to };
    }

    /// <summary>True when the areas cover the square without gaps or overlaps (a stored layout can be damaged).</summary>
    public bool IsValid() => Areas.Count > 0
        && Areas.All(a => a.L >= -Eps && a.T >= -Eps && a.R <= 1 + Eps && a.B <= 1 + Eps && a.R > a.L + Eps && a.B > a.T + Eps)
        && Math.Abs(Areas.Sum(a => (a.R - a.L) * (a.B - a.T)) - 1) < 1e-4
        && !Areas.Any(a => Areas.Any(b => a != b && a.L < b.R - Eps && b.L < a.R - Eps && a.T < b.B - Eps && b.T < a.B - Eps));
}
