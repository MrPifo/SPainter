using System.Numerics;
using SPainter.Core.Geometry;

namespace SPainter.IO.Mesh;

/// <summary>
/// Loads FBX/OBJ (Assimp) and glTF/GLB (SharpGLTF) into world-space parts with MikkTSpace tangents.
/// Rules from spike S3: tangents per part over all material submeshes, weld by (pos, normal, uv),
/// glTF V flipped, FBX UnitScaleFactor applied by hand. Parts are computed in parallel.
/// </summary>
public static class MeshImporter
{
    public static readonly string[] Extensions = [".fbx", ".obj", ".gltf", ".glb"];

    public static bool IsSupported(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static ModelData Load(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var raw = ext is ".gltf" or ".glb" ? GltfReader.Read(path) : AssimpReader.Read(path);
        if (raw.Count == 0) throw new InvalidDataException($"'{Path.GetFileName(path)}' contains no triangle meshes.");
        var parts = new MeshData[raw.Count];
        Parallel.For(0, raw.Count, i => parts[i] = raw[i].Build());
        return new ModelData { SourcePath = Path.GetFullPath(path), Parts = parts };
    }
}

/// <summary>One mesh node while importing: welded vertices shared by all material submeshes.</summary>
internal sealed class RawPart(string name, Matrix4x4 world)
{
    public string Name { get; } = name;
    readonly List<Vector3> _pos = [], _nrm = [];
    readonly List<Vector2> _uv = [];
    readonly List<int> _idx = [];
    readonly List<int> _subOfTri = [];
    readonly List<string> _materials = [];
    readonly Dictionary<(Vector3, Vector3, Vector2), int> _weld = [];
    /// <summary>Adds one material submesh. Readers must supply normals (Assimp generates missing ones, glTF uses flat ones).</summary>
    public void AddSubmesh(string material, IReadOnlyList<Vector3> pos, IReadOnlyList<Vector3> nrm, IReadOnlyList<Vector2>? uv, IReadOnlyList<int> idx)
    {
        var sub = _materials.IndexOf(material);
        if (sub < 0) { sub = _materials.Count; _materials.Add(material); }
        var remap = new int[pos.Count];
        for (var i = 0; i < pos.Count; i++)
        {
            var key = (pos[i], nrm[i], uv?[i] ?? Vector2.Zero);
            if (!_weld.TryGetValue(key, out var v))
            {
                v = _pos.Count; _weld[key] = v;
                _pos.Add(key.Item1); _nrm.Add(key.Item2); _uv.Add(key.Item3);
            }
            remap[i] = v;
        }
        foreach (var i in idx) _idx.Add(remap[i]);
        for (var t = 0; t < idx.Count / 3; t++) _subOfTri.Add(sub);
    }

    /// <summary>World transform, MikkTSpace, split vertices by tangent, sort triangles by material.</summary>
    public MeshData Build()
    {
        Matrix4x4.Invert(world, out var inv);
        var normalMatrix = Matrix4x4.Transpose(inv);
        var pos = _pos.Select(p => Vector3.Transform(p, world)).ToArray();
        var nrm = _nrm.Select(n => SafeNormalize(Vector3.TransformNormal(n, normalMatrix))).ToArray();
        var uv = _uv.ToArray();
        // A mirrored transform flips the winding; keep counter-clockwise front faces.
        var mirrored = world.GetDeterminant() < 0;

        var triCount = _idx.Count / 3;
        var order = Enumerable.Range(0, triCount).OrderBy(t => _subOfTri[t]).ToArray();
        var corners = new int[_idx.Count];
        for (var k = 0; k < triCount; k++)
        {
            var t = order[k];
            corners[k * 3] = _idx[t * 3];
            corners[k * 3 + 1] = _idx[t * 3 + (mirrored ? 2 : 1)];
            corners[k * 3 + 2] = _idx[t * 3 + (mirrored ? 1 : 2)];
        }

        var tangents = Tangents.Compute(pos, nrm, uv, corners, Name);

        // Split vertices where corners of the same welded vertex got different tangents.
        var vertices = new List<MeshVertex>(pos.Length);
        var map = new Dictionary<(int, Vector4), uint>();
        var indices = new uint[corners.Length];
        for (var c = 0; c < corners.Length; c++)
        {
            var key = (corners[c], tangents[c]);
            if (!map.TryGetValue(key, out var vi))
            {
                vi = (uint)vertices.Count;
                map[key] = vi;
                vertices.Add(new MeshVertex(pos[corners[c]], nrm[corners[c]], tangents[c], uv[corners[c]]));
            }
            indices[c] = vi;
        }

        var subs = new List<Submesh>();
        for (int k = 0, start = 0; k <= triCount; k++)
            if (k == triCount || (k > 0 && _subOfTri[order[k]] != _subOfTri[order[k - 1]]))
            {
                if (k > start) subs.Add(new Submesh(_materials[_subOfTri[order[start]]], start * 3, (k - start) * 3));
                start = k;
            }
        return new MeshData { Name = Name, Vertices = [.. vertices], Indices = indices, Submeshes = [.. subs] };
    }

    internal static Vector3 SafeNormalize(Vector3 v) => v.LengthSquared() > 1e-20f ? Vector3.Normalize(v) : Vector3.UnitY;
}
