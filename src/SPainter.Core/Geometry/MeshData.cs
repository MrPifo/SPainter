using System.Numerics;
using System.Runtime.InteropServices;

namespace SPainter.Core.Geometry;

/// <summary>GPU vertex layout (48 bytes). Tangent.w = bitangent sign (MikkTSpace convention).</summary>
[StructLayout(LayoutKind.Sequential)]
public record struct MeshVertex(Vector3 Position, Vector3 Normal, Vector4 Tangent, Vector2 Uv);

/// <summary>Index range of one material slot inside a part.</summary>
public readonly record struct Submesh(string Material, int IndexStart, int IndexCount);

/// <summary>
/// Triangle mesh of one part, already in world space. Internal space: right-handed, Y up, meters, UV origin bottom-left.
/// Submeshes split the indices by material slot (one texture set per slot).
/// </summary>
public sealed class MeshData
{
    public required string Name { get; init; }
    public required MeshVertex[] Vertices { get; init; }
    public required uint[] Indices { get; init; }
    public Submesh[] Submeshes { get; init; } = [];

    /// <summary>Submeshes, or one covering all indices when the source had none.</summary>
    public IEnumerable<Submesh> SubmeshesOrAll => Submeshes.Length > 0 ? Submeshes : [new Submesh("Default", 0, Indices.Length)];

    public (Vector3 Min, Vector3 Max) Bounds()
    {
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        foreach (var v in Vertices) { min = Vector3.Min(min, v.Position); max = Vector3.Max(max, v.Position); }
        return (min, max);
    }
}

/// <summary>An imported model: one or more parts (mesh nodes). Material slots are shared across parts by name.</summary>
public sealed class ModelData
{
    public required string SourcePath { get; init; }
    public required IReadOnlyList<MeshData> Parts { get; init; }

    /// <summary>Slot names without case duplicates: texture sets, raster and viewport match slots ignoring case.</summary>
    public IEnumerable<string> MaterialSlots => Parts.SelectMany(p => p.SubmeshesOrAll.Select(s => s.Material)).Distinct(StringComparer.OrdinalIgnoreCase);

    public (Vector3 Min, Vector3 Max) Bounds()
    {
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        foreach (var p in Parts) { var b = p.Bounds(); min = Vector3.Min(min, b.Min); max = Vector3.Max(max, b.Max); }
        return (min, max);
    }

    /// <summary>Supplies the default preview mesh (set by the app from its shipped file). Null = built-in sphere.</summary>
    public static Func<ModelData?>? DefaultProvider { get; set; }

    /// <summary>Model of a new project: the shipped preview mesh, else a sphere. SourcePath stays empty (not watched).</summary>
    public static ModelData Default() => DefaultProvider?.Invoke() ?? Sphere();

    /// <summary>The built-in UV sphere (material thumbnails, fallback).</summary>
    public static ModelData Sphere() => new() { SourcePath = "", Parts = [Primitives.UvSphere()] };
}

public static class Primitives
{
    /// <summary>UV sphere with analytic tangents along +U. Counter-clockwise front faces.</summary>
    public static MeshData UvSphere(float radius = 1f, int segments = 96, int rings = 48)
    {
        var verts = new List<MeshVertex>((segments + 1) * (rings + 1));
        for (var r = 0; r <= rings; r++)
        {
            var v = (float)r / rings;
            var theta = v * MathF.PI;
            for (var s = 0; s <= segments; s++)
            {
                var u = (float)s / segments;
                var phi = u * MathF.Tau;
                var n = new Vector3(MathF.Sin(theta) * MathF.Cos(phi), MathF.Cos(theta), -MathF.Sin(theta) * MathF.Sin(phi));
                var t = Vector3.Normalize(new Vector3(-MathF.Sin(phi), 0, -MathF.Cos(phi)));
                verts.Add(new MeshVertex(n * radius, n, new Vector4(t, 1), new Vector2(u, 1 - v)));
            }
        }
        var idx = new List<uint>(segments * rings * 6);
        for (var r = 0; r < rings; r++)
            for (var s = 0; s < segments; s++)
            {
                var a = (uint)(r * (segments + 1) + s);
                var b = a + (uint)segments + 1;
                idx.AddRange([a, b, a + 1, a + 1, b, b + 1]);
            }
        return new MeshData { Name = "Sphere", Vertices = [.. verts], Indices = [.. idx], Submeshes = [new Submesh("Default", 0, idx.Count)] };
    }
}
