using System.Numerics;
using MikkTSpaceSharp;
using SharpGLTF.Schema2;
using Silk.NET.Assimp;
using static MikkTSpaceSharp.MikkTSpace;
using AMesh = Silk.NET.Assimp.Mesh;
using ANode = Silk.NET.Assimp.Node;
using AScene = Silk.NET.Assimp.Scene;

namespace SPainter.IO.Mesh;

/// <summary>FBX and OBJ through Assimp. Applies the FBX UnitScaleFactor by hand (S3: the Assimp option had no effect).</summary>
internal static unsafe class AssimpReader
{
    static readonly Lazy<Assimp> Api = new(Assimp.GetApi);

    public static List<RawPart> Read(string path)
    {
        var api = Api.Value;
        var flags = PostProcessSteps.Triangulate | PostProcessSteps.JoinIdenticalVertices | PostProcessSteps.SortByPrimitiveType | PostProcessSteps.GenerateSmoothNormals;
        var scene = api.ImportFile(path, (uint)flags);
        if (scene == null || scene->MRootNode == null) throw new InvalidDataException($"Import failed: {api.GetErrorStringS()}");
        try
        {
            var unit = 1.0;
            var md = scene->MMetaData;
            for (var i = 0; md != null && i < md->MNumProperties; i++)
            {
                if (md->MKeys[i].AsString != "UnitScaleFactor") continue;
                var e = md->MValues[i];
                var val = e.MType == MetadataType.Double ? *(double*)e.MData : e.MType == MetadataType.Float ? *(float*)e.MData : double.NaN;
                if (!double.IsNaN(val) && val > 0) unit = val / 100.0;
            }
            var parts = new List<RawPart>();
            Walk(api, scene, scene->MRootNode, Matrix4x4.CreateScale((float)unit), parts);
            return parts;
        }
        finally { api.ReleaseImport(scene); }
    }

    static void Walk(Assimp api, AScene* scene, ANode* node, Matrix4x4 parent, List<RawPart> parts)
    {
        var world = Matrix4x4.Transpose(node->MTransformation) * parent;
        if (node->MNumMeshes > 0)
        {
            var part = new RawPart(UniqueName(parts, node->MName.AsString), world);
            var any = false;
            for (var i = 0; i < node->MNumMeshes; i++)
            {
                AMesh* m = scene->MMeshes[node->MMeshes[i]];
                if ((m->MPrimitiveTypes & (uint)Silk.NET.Assimp.PrimitiveType.Triangle) == 0) continue;
                var n = (int)m->MNumVertices;
                var pos = new Vector3[n]; var nrm = new Vector3[n]; Vector2[]? uv = m->MTextureCoords[0] != null ? new Vector2[n] : null;
                for (var v = 0; v < n; v++)
                {
                    pos[v] = m->MVertices[v];
                    nrm[v] = m->MNormals != null ? m->MNormals[v] : Vector3.UnitY;
                    if (uv != null) uv[v] = new Vector2(m->MTextureCoords[0][v].X, m->MTextureCoords[0][v].Y);
                }
                var idx = new List<int>((int)m->MNumFaces * 3);
                for (var f = 0; f < m->MNumFaces; f++)
                    if (m->MFaces[f].MNumIndices == 3)
                        for (var k = 0; k < 3; k++) idx.Add((int)m->MFaces[f].MIndices[k]);
                AssimpString name = default;
                api.GetMaterialString(scene->MMaterials[m->MMaterialIndex], Assimp.MaterialNameBase, 0, 0, ref name);
                part.AddSubmesh(MaterialName(name.AsString), pos, nrm, uv, idx);
                any = true;
            }
            if (any) parts.Add(part);
        }
        for (var c = 0; c < node->MNumChildren; c++) Walk(api, scene, node->MChildren[c], world, parts);
    }

    internal static string MaterialName(string? name) => string.IsNullOrWhiteSpace(name) ? "Default" : name.Trim();

    internal static string UniqueName(List<RawPart> parts, string? name)
    {
        var baseName = string.IsNullOrWhiteSpace(name) ? "Part" : name;
        var result = baseName;
        for (var i = 2; parts.Any(p => p.Name == result); i++) result = $"{baseName}.{i:000}";
        return result;
    }
}

/// <summary>glTF/GLB through SharpGLTF. glTF has V pointing down: flipped to the internal bottom-left origin.</summary>
internal static class GltfReader
{
    public static List<RawPart> Read(string path)
    {
        var model = ModelRoot.Load(path);
        var parts = new List<RawPart>();
        foreach (var node in model.LogicalNodes.Where(n => n.Mesh != null))
        {
            var part = new RawPart(AssimpReader.UniqueName(parts, node.Name ?? node.Mesh.Name), node.WorldMatrix);
            foreach (var prim in node.Mesh.Primitives)
            {
                if (prim.DrawPrimitiveType != SharpGLTF.Schema2.PrimitiveType.TRIANGLES) continue;
                var pos = prim.GetVertexAccessor("POSITION").AsVector3Array().ToArray();
                var nrmAcc = prim.GetVertexAccessor("NORMAL");
                var uvAcc = prim.GetVertexAccessor("TEXCOORD_0");
                var uv = uvAcc?.AsVector2Array().Select(t => new Vector2(t.X, 1 - t.Y)).ToArray();
                var idx = prim.GetTriangleIndices().SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
                var material = AssimpReader.MaterialName(prim.Material?.Name);
                if (nrmAcc != null)
                {
                    part.AddSubmesh(material, pos, nrmAcc.AsVector3Array().ToArray(), uv, idx);
                    continue;
                }
                // No normals: the glTF spec asks for flat shading, so unweld per triangle.
                var fp = idx.Select(i => pos[i]).ToArray();
                var fn = new Vector3[fp.Length];
                for (var t = 0; t + 2 < fp.Length; t += 3)
                    fn[t] = fn[t + 1] = fn[t + 2] = RawPart.SafeNormalize(Vector3.Cross(fp[t + 1] - fp[t], fp[t + 2] - fp[t]));
                part.AddSubmesh(material, fp, fn, uv == null ? null : idx.Select(i => uv[i]).ToArray(), Enumerable.Range(0, fp.Length).ToList());
            }
            parts.Add(part);
        }
        return parts;
    }
}

/// <summary>MikkTSpace per corner (same algorithm as Unity and Blender, checked in S3).</summary>
internal static class Tangents
{
    public static Vector4[] Compute(Vector3[] pos, Vector3[] nrm, Vector2[] uv, int[] corners, string name)
    {
        var result = new Vector4[corners.Length];
        var ctx = new SMikkTSpaceContext
        {
            m_getNumFaces = () => corners.Length / 3,
            m_getNumVerticesOfFace = _ => 3,
            m_getPosition = (f, v) => { var p = pos[corners[f * 3 + v]]; return new SVec3(p.X, p.Y, p.Z); },
            m_getNormal = (f, v) => { var n = nrm[corners[f * 3 + v]]; return new SVec3(n.X, n.Y, n.Z); },
            m_getTexCoord = (f, v) => { var t = uv[corners[f * 3 + v]]; return new SVec2(t.X, t.Y); },
            m_setTSpaceBasic = (t, sign, f, v) => result[f * 3 + v] = new Vector4(t.x, t.y, t.z, sign),
        };
        if (!genTangSpaceDefault(ctx)) throw new InvalidDataException($"Tangent generation failed for part '{name}'.");
        return result;
    }
}
