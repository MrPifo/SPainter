using System.Numerics;

namespace SPainter.Core.Geometry;

/// <summary>Parts of one material slot that share texels. <paramref name="Share"/> is the part of all used texels.</summary>
public sealed record UvOverlap(string Material, string PartA, string PartB, float Share);

/// <summary>
/// Finds different parts that use the same UV space: paint, masks and height of one then show up on the other.
/// Overlap inside one part (mirrored halves) is usually wanted and not reported.
/// </summary>
public static class UvOverlaps
{
    const int Size = 512;

    public static List<UvOverlap> Find(ModelData model)
    {
        var result = new List<UvOverlap>();
        foreach (var slot in model.MaterialSlots)
        {
            var owner = new int[Size * Size];
            var pairs = new Dictionary<(int, int), int>();
            for (var p = 0; p < model.Parts.Count; p++)
            {
                var part = model.Parts[p];
                foreach (var sm in part.SubmeshesOrAll.Where(s => s.Material.Equals(slot, StringComparison.OrdinalIgnoreCase)))
                    for (var i = sm.IndexStart; i + 2 < sm.IndexStart + sm.IndexCount; i += 3)
                        Raster(owner, pairs, p + 1, part.Vertices[part.Indices[i]].Uv, part.Vertices[part.Indices[i + 1]].Uv, part.Vertices[part.Indices[i + 2]].Uv);
            }
            var used = owner.Count(o => o != 0);
            if (pairs.Count == 0) continue;
            var worst = pairs.MaxBy(x => x.Value);
            result.Add(new(slot, model.Parts[worst.Key.Item1 - 1].Name, model.Parts[worst.Key.Item2 - 1].Name, pairs.Values.Sum() / (float)used));
        }
        return result;
    }

    /// <summary>Texel centers clearly inside the triangle, so shared edges do not count. UVs outside 0..1 repeat.</summary>
    static void Raster(int[] owner, Dictionary<(int, int), int> pairs, int id, Vector2 a, Vector2 b, Vector2 c)
    {
        a *= Size; b *= Size; c *= Size;
        var d = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
        var min = Vector2.Min(a, Vector2.Min(b, c)); var max = Vector2.Max(a, Vector2.Max(b, c));
        if (!(MathF.Abs(d) > 1e-9f) || max.X - min.X > Size * 4 || max.Y - min.Y > Size * 4) return;
        for (var y = (int)MathF.Floor(min.Y); y <= (int)MathF.Ceiling(max.Y); y++)
            for (var x = (int)MathF.Floor(min.X); x <= (int)MathF.Ceiling(max.X); x++)
            {
                var t = new Vector2(x + 0.5f, y + 0.5f);
                var w1 = ((t.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (t.Y - a.Y)) / d;
                var w2 = ((b.X - a.X) * (t.Y - a.Y) - (t.X - a.X) * (b.Y - a.Y)) / d;
                if (w1 < 0.02f || w2 < 0.02f || w1 + w2 > 0.98f) continue;
                var k = (y % Size + Size) % Size * Size + (x % Size + Size) % Size;
                if (owner[k] != 0 && owner[k] != id) pairs[(owner[k], id)] = pairs.GetValueOrDefault((owner[k], id)) + 1;
                owner[k] = id;
            }
    }
}
