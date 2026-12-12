using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using MikkTSpaceSharp;
using SharpGLTF.Schema2;
using Silk.NET.Assimp;
using static MikkTSpaceSharp.MikkTSpace;
using AMesh = Silk.NET.Assimp.Mesh;
using ANode = Silk.NET.Assimp.Node;
using Scene = Silk.NET.Assimp.Scene;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var dir = args.Length > 0 ? args[0] : ".";
var unityPath = Path.Combine(dir, "unity_ref.json");
var unity = JsonDocument.Parse(System.IO.File.ReadAllText(Path.Combine(dir, "unity_ref.json"))).RootElement;

foreach (var file in args.Length > 1 ? args[1..] : new[] { "test.fbx", "test.obj", "test.glb" })
{
    var sw = Stopwatch.StartNew();
    var parts = file.EndsWith(".glb") ? GltfLoader.Load(Path.Combine(dir, file)) : AssimpLoader.Load(Path.Combine(dir, file));
    var loadMs = sw.Elapsed.TotalMilliseconds;
    sw.Restart();
    foreach (var p in parts) p.ComputeTangents();
    Console.WriteLine($"\n=== {file}: {parts.Count} parts, load {loadMs:0.0} ms, MikkTSpace {sw.Elapsed.TotalMilliseconds:0.0} ms");
    foreach (var p in parts)
    {
        Console.WriteLine($"  {p.Name}: verts {p.Positions.Count} -> {p.FinalVertexCount} after tangent split, tris {p.Indices.Count / 3}, materials [{string.Join(", ", p.SubmeshMaterials)}]");
        var wb = p.Positions.Select(v => Vector3.Transform(v, p.World)).ToList();
        Console.WriteLine($"    world bounds {Fmt(wb.Aggregate(new Vector3(float.MaxValue), Vector3.Min))}..{Fmt(wb.Aggregate(new Vector3(float.MinValue), Vector3.Max))}");
        if (p.FileTangents != null) Compare.Report("    vs Blender glTF tangents", p, p.FileTangents);
    }
    var ext = Path.GetExtension(file).TrimStart('.');
    if (unity.TryGetProperty(ext, out var uFile))
        foreach (var um in uFile.EnumerateObject())
        {
            var part = parts.FirstOrDefault(x => x.Name == um.Name) ?? (parts.Count > 0 && ext == "obj" ? Part.Merge(parts) : null);
            if (part == null) { Console.WriteLine($"  Unity mesh {um.Name}: no matching part"); continue; }
            Compare.VsUnity(um.Name, part, um.Value);
        }
}

static string Fmt(Vector3 v) => $"({v.X:0.###}, {v.Y:0.###}, {v.Z:0.###})";

/// <summary>One mesh node: welded vertices shared by all material submeshes (like Unity), tangents per corner.</summary>
public class Part
{
    public string Name = "";
    public Matrix4x4 World = Matrix4x4.Identity;
    public List<Vector3> Positions = [], Normals = [];
    public List<Vector2> Uvs = [];
    public List<int> Indices = [];
    public List<int> SubmeshOfTri = [];
    public List<string> SubmeshMaterials = [];
    public Vector4[]? FileTangents;
    public Vector4[] CornerTangents = [];
    public int FinalVertexCount;
    public Vector3 BoundsMin => Positions.Aggregate(new Vector3(float.MaxValue), Vector3.Min);
    public Vector3 BoundsMax => Positions.Aggregate(new Vector3(float.MinValue), Vector3.Max);
    readonly Dictionary<(Vector3, Vector3, Vector2), int> _weld = [];

    public void AddSubmesh(string material, IReadOnlyList<Vector3> pos, IReadOnlyList<Vector3> nrm, IReadOnlyList<Vector2> uv, IReadOnlyList<int> idx)
    {
        var sub = SubmeshMaterials.IndexOf(material);
        if (sub < 0) { sub = SubmeshMaterials.Count; SubmeshMaterials.Add(material); }
        var remap = new int[pos.Count];
        for (var i = 0; i < pos.Count; i++)
        {
            var key = (pos[i], nrm[i], uv[i]);
            if (!_weld.TryGetValue(key, out var v)) { v = Positions.Count; _weld[key] = v; Positions.Add(pos[i]); Normals.Add(nrm[i]); Uvs.Add(uv[i]); }
            remap[i] = v;
        }
        foreach (var i in idx) Indices.Add(remap[i]);
        for (var t = 0; t < idx.Count / 3; t++) SubmeshOfTri.Add(sub);
    }

    public void ComputeTangents()
    {
        var corners = new Vector4[Indices.Count];
        var ctx = new SMikkTSpaceContext
        {
            m_getNumFaces = () => Indices.Count / 3,
            m_getNumVerticesOfFace = _ => 3,
            m_getPosition = (f, v) => { var p = Positions[Indices[f * 3 + v]]; return new SVec3(p.X, p.Y, p.Z); },
            m_getNormal = (f, v) => { var n = Normals[Indices[f * 3 + v]]; return new SVec3(n.X, n.Y, n.Z); },
            m_getTexCoord = (f, v) => { var t = Uvs[Indices[f * 3 + v]]; return new SVec2(t.X, t.Y); },
            m_setTSpaceBasic = (t, sign, f, v) => corners[f * 3 + v] = new Vector4(t.x, t.y, t.z, sign)
        };
        if (!genTangSpaceDefault(ctx)) throw new Exception("MikkTSpace failed for " + Name);
        CornerTangents = corners;
        var unique = new HashSet<(int, Vector4)>();
        for (var c = 0; c < corners.Length; c++) unique.Add((Indices[c], Compare.Q(corners[c])));
        FinalVertexCount = unique.Count;
    }

    public static Part Merge(List<Part> parts)
    {
        var m = new Part { Name = "merged" };
        foreach (var p in parts)
            for (var s = 0; s < p.SubmeshMaterials.Count; s++)
            {
                var idx = new List<int>();
                for (var t = 0; t < p.SubmeshOfTri.Count; t++)
                    if (p.SubmeshOfTri[t] == s) idx.AddRange([p.Indices[t * 3], p.Indices[t * 3 + 1], p.Indices[t * 3 + 2]]);
                m.AddSubmesh(p.SubmeshMaterials[s], p.Positions, p.Normals, p.Uvs, idx);
            }
        m.ComputeTangents();
        return m;
    }
}

public static unsafe class AssimpLoader
{
    static readonly Assimp Api = Assimp.GetApi();

    public static List<Part> Load(string path)
    {
        var flags = PostProcessSteps.Triangulate | PostProcessSteps.JoinIdenticalVertices | PostProcessSteps.SortByPrimitiveType;
        var store = Api.CreatePropertyStore();
        Api.SetImportPropertyInteger(store, "AI_CONFIG_FBX_CONVERT_TO_M", 1);
        var scene = Api.ImportFileExWithProperties(path, (uint)flags, null, store);
        Api.ReleasePropertyStore(store);
        if (scene == null || scene->MRootNode == null) throw new Exception(Api.GetErrorStringS());
        var parts = new List<Part>();
        var unit = 1.0;
        var md = scene->MMetaData;
        for (var i = 0; md != null && i < md->MNumProperties; i++)
        {
            var key = md->MKeys[i].AsString;
            var e = md->MValues[i];
            var val = e.MType == MetadataType.Double ? *(double*)e.MData : e.MType == MetadataType.Float ? *(float*)e.MData : double.NaN;
            if (key.Contains("UnitScale")) Console.WriteLine($"  meta {key} = {val}");
            if (key == "UnitScaleFactor" && !double.IsNaN(val)) unit = val / 100.0;
        }
        Walk(scene, scene->MRootNode, Matrix4x4.CreateScale((float)unit), parts);
        Api.ReleaseImport(scene);
        return parts;
    }

    static void Walk(Scene* scene, ANode* node, Matrix4x4 parent, List<Part> parts)
    {
        var world = Matrix4x4.Transpose(node->MTransformation) * parent;
        if (node->MNumMeshes > 0)
        {
            var part = new Part { Name = node->MName.AsString, World = world };
            for (var i = 0; i < node->MNumMeshes; i++)
            {
                AMesh* m = scene->MMeshes[node->MMeshes[i]];
                if ((m->MPrimitiveTypes & (uint)Silk.NET.Assimp.PrimitiveType.Triangle) == 0) continue;
                var pos = new Vector3[m->MNumVertices]; var nrm = new Vector3[m->MNumVertices]; var uv = new Vector2[m->MNumVertices];
                for (var v = 0; v < m->MNumVertices; v++)
                {
                    pos[v] = m->MVertices[v];
                    nrm[v] = m->MNormals != null ? m->MNormals[v] : Vector3.UnitY;
                    uv[v] = m->MTextureCoords[0] != null ? new Vector2(m->MTextureCoords[0][v].X, m->MTextureCoords[0][v].Y) : Vector2.Zero;
                }
                var idx = new List<int>();
                for (var f = 0; f < m->MNumFaces; f++)
                    for (var k = 0; k < 3; k++) idx.Add((int)m->MFaces[f].MIndices[k]);
                AssimpString name = default;
                Api.GetMaterialString(scene->MMaterials[m->MMaterialIndex], Assimp.MaterialNameBase, 0, 0, ref name);
                part.AddSubmesh(name.AsString, pos, nrm, uv, idx);
            }
            parts.Add(part);
        }
        for (var c = 0; c < node->MNumChildren; c++) Walk(scene, node->MChildren[c], world, parts);
    }
}

public static class GltfLoader
{
    public static List<Part> Load(string path)
    {
        var model = ModelRoot.Load(path);
        var parts = new List<Part>();
        foreach (var node in model.LogicalNodes.Where(n => n.Mesh != null))
        {
            var part = new Part { Name = node.Name, World = node.WorldMatrix };
            var fileTangents = new List<Vector4>();
            foreach (var prim in node.Mesh.Primitives)
            {
                var pos = prim.GetVertexAccessor("POSITION").AsVector3Array();
                var nrm = prim.GetVertexAccessor("NORMAL").AsVector3Array();
                var uv = prim.GetVertexAccessor("TEXCOORD_0").AsVector2Array().Select(t => new Vector2(t.X, 1 - t.Y)).ToArray();
                var tan = prim.GetVertexAccessor("TANGENT")?.AsVector4Array();
                var idx = prim.GetTriangleIndices().SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
                var before = part.Indices.Count;
                part.AddSubmesh(prim.Material?.Name ?? "none", pos, nrm, uv, idx);
                if (tan != null) foreach (var i in idx) fileTangents.Add(tan[i]);
            }
            if (fileTangents.Count == part.Indices.Count) part.FileTangents = [.. fileTangents];
            parts.Add(part);
        }
        return parts;
    }
}

public static class Compare
{
    public static Vector4 Q(Vector4 v) => new(MathF.Round(v.X, 3), MathF.Round(v.Y, 3), MathF.Round(v.Z, 3), v.W);
    static Vector3 Q3(Vector3 v) => new(MathF.Round(v.X, 3), MathF.Round(v.Y, 3), MathF.Round(v.Z, 3));
    static Vector2 Q2(Vector2 v) => new(MathF.Round(v.X, 3), MathF.Round(v.Y, 3));
    static double Angle(Vector3 a, Vector3 b) => Math.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b)), -1, 1)) * 180 / Math.PI;

    /// <summary>Per corner: our MikkTSpace result vs tangents stored in the file.</summary>
    public static void Report(string label, Part p, Vector4[] reference)
    {
        int ok = 0, signBad = 0; double max = 0;
        for (var c = 0; c < reference.Length; c++)
        {
            var a = Angle(new Vector3(p.CornerTangents[c].X, p.CornerTangents[c].Y, p.CornerTangents[c].Z), new Vector3(reference[c].X, reference[c].Y, reference[c].Z));
            if (Math.Sign(p.CornerTangents[c].W) != Math.Sign(reference[c].W)) signBad++;
            else if (a < 1) ok++;
            max = Math.Max(max, a);
        }
        Console.WriteLine($"{label}: {100.0 * ok / reference.Length:0.00}% corners within 1 deg, sign mismatches {signBad}, max angle {max:0.00} deg");
    }

    /// <summary>Unity stores per vertex. Find the axis mapping, then compare each Unity vertex with our corner tangents at the same (pos, normal, uv).</summary>
    public static void VsUnity(string name, Part p, JsonElement um)
    {
        var uv = um.GetProperty("verts").EnumerateArray().Select(e => e.EnumerateArray().Select(x => x.GetSingle()).ToArray()).ToArray();
        var mappings = new (string, Func<Vector3, Vector3>, float)[]
        {
            ("x->-x", v => new Vector3(-v.X, v.Y, v.Z), -1), ("x->-x (w kept)", v => new Vector3(-v.X, v.Y, v.Z), 1), ("identity", v => v, 1),
        };
        var ours = new Dictionary<(Vector3, Vector3, Vector2), List<Vector4>>();
        foreach (var (label, map, wSign) in mappings)
        {
            ours.Clear();
            for (var c = 0; c < p.Indices.Count; c++)
            {
                var vi = p.Indices[c];
                var key = (Q3(map(p.Positions[vi])), Q3(map(p.Normals[vi])), Q2(p.Uvs[vi]));
                var t = p.CornerTangents[c];
                var mt = map(new Vector3(t.X, t.Y, t.Z));
                if (!ours.TryGetValue(key, out var list)) ours[key] = list = [];
                list.Add(new Vector4(mt, t.W * wSign));
            }
            int found = 0, ok = 0; double max = 0;
            foreach (var v in uv)
            {
                var key = (Q3(new Vector3(v[0], v[1], v[2])), Q3(new Vector3(v[3], v[4], v[5])), Q2(new Vector2(v[6], v[7])));
                if (!ours.TryGetValue(key, out var cands)) continue;
                found++;
                var ut = new Vector3(v[8], v[9], v[10]);
                var best = cands.Where(c => Math.Sign(c.W) == Math.Sign(v[11])).Select(c => Angle(new Vector3(c.X, c.Y, c.Z), ut)).DefaultIfEmpty(180).Min();
                if (best < 1) ok++;
                max = Math.Max(max, best);
            }
            Console.WriteLine($"  Unity {name} [{label}]: matched {found}/{uv.Length} verts, tangent+sign within 1 deg: {100.0 * ok / Math.Max(1, found):0.00}%, worst {max:0.00} deg");
            if (found > uv.Length / 2) break;
        }
    }
}
