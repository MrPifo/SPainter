using System.IO.Hashing;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using SPainter.Core.Document;
using SPainter.Core.Geometry;
using SPainter.Core.Parameters;
using SPainter.IO.Mesh;

namespace SPainter.IO.ProjectFiles;

/// <summary>Everything a save writes, detached from the document.</summary>
public sealed record ProjectSnapshot(string Json, string MeshPath, string[] Textures, IReadOnlyCollection<PaintData> Paint, IReadOnlyCollection<BakeData> Bakes);
/// <summary>Painted pixels of one paint layer (4 RGBA16F textures) or paint mask (1 R16F), tightly packed rows.</summary>
public sealed record PaintData(Guid Target, int Size, bool IsMask, byte[][] Textures);

/// <summary>
/// The .spt project file: SQLite with the document as JSON and an embedded copy of the mesh file (plan E6).
/// Saving writes a temp file and moves it into place. Opening prefers the original mesh path (keeps auto-reload)
/// and falls back to the embedded copy when the original is gone or different.
/// </summary>
public static class ProjectFile
{
    public const string Extension = ".spt";
    /// <summary>2: the paint of a target is one row (texture -1), packed with <see cref="PaintCodec"/>.</summary>
    public const int SchemaVersion = 2;
    const int Packed = -1;

    public static void Save(Project project, string path) => Save(project, path, []);

    public static void Save(Project project, string path, IReadOnlyCollection<PaintData> paint, IReadOnlyCollection<BakeData>? bakes = null)
        => Write(Snapshot(project, paint, bakes), path);
    /// <summary>Takes what a save needs from the document (on its owner thread). <see cref="Write"/> may then run on any thread.</summary>
    public static ProjectSnapshot Snapshot(Project project, IReadOnlyCollection<PaintData> paint, IReadOnlyCollection<BakeData>? bakes = null)
        => new(DocumentJson.Write(project), project.Mesh.SourcePath, [.. TexturePaths(project)], paint, bakes ?? []);
    public static void Write(ProjectSnapshot snapshot, string path)
    {
        Parallel.ForEach(snapshot.Bakes, b => _ = b.Maps);
        var tmp = path + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);
        using (var db = Open(tmp))
        {
            Exec(db, "CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL)");
            Exec(db, "CREATE TABLE document(id INTEGER PRIMARY KEY, json TEXT NOT NULL)");
            Exec(db, "CREATE TABLE mesh(id INTEGER PRIMARY KEY, name TEXT NOT NULL, path TEXT NOT NULL, hash TEXT NOT NULL, data BLOB NOT NULL)");
            Exec(db, "CREATE TABLE resources(path TEXT PRIMARY KEY, hash TEXT NOT NULL, name TEXT NOT NULL, data BLOB NOT NULL)");
            Exec(db, "CREATE TABLE paint(target TEXT NOT NULL, texture INTEGER NOT NULL, size INTEGER NOT NULL, mask INTEGER NOT NULL, data BLOB NOT NULL, PRIMARY KEY(target, texture))");
            Exec(db, "CREATE TABLE bake_ref(set_name TEXT PRIMARY KEY, size INTEGER NOT NULL, gain REAL NOT NULL, settings TEXT NOT NULL, id TEXT NOT NULL)");
            using var tx = db.BeginTransaction();
            Exec(db, "INSERT INTO meta VALUES('schema', $v)", ("$v", SchemaVersion.ToString()));
            Exec(db, "INSERT INTO meta VALUES('app', $v)", ("$v", "SPainter " + typeof(ProjectFile).Assembly.GetName().Version?.ToString(3)));
            Exec(db, "INSERT INTO meta VALUES('saved', $v)", ("$v", DateTime.UtcNow.ToString("O")));
            Exec(db, "INSERT INTO document VALUES(1, $v)", ("$v", snapshot.Json));
            var src = snapshot.MeshPath;
            if (src.Length > 0 && File.Exists(src))
            {
                var data = File.ReadAllBytes(src);
                Exec(db, "INSERT INTO mesh VALUES(1, $n, $p, $h, $d)", ("$n", Path.GetFileName(src)), ("$p", src), ("$h", Hash(data)), ("$d", data));
            }
            // Images used by fill layers and masks travel with the project (hash-deduplicated by path).
            foreach (var file in snapshot.Textures.Where(File.Exists))
            {
                var data = File.ReadAllBytes(file);
                Exec(db, "INSERT INTO resources VALUES($p, $h, $n, $d)", ("$p", file), ("$h", Hash(data)), ("$n", Path.GetFileName(file)), ("$d", data));
            }
            foreach (var p in snapshot.Paint)
            {
                void Row(int texture, byte[] data) => Exec(db, "INSERT INTO paint VALUES($t, $i, $s, $m, $d)", ("$t", p.Target.ToString()), ("$i", texture), ("$s", p.Size), ("$m", p.IsMask ? 1 : 0), ("$d", data));
                if (PaintCodec.Pack(p.Size, p.Textures) is { } packed) Row(Packed, packed);
                else for (var i = 0; i < p.Textures.Length; i++) Row(i, Compress(p.Textures[i]));
            }
            foreach (var b in snapshot.Bakes)
            {
                BakeCache.Write(b);
                Exec(db, "INSERT INTO bake_ref VALUES($n, $s, $g, $j, $i)", ("$n", b.Set), ("$s", b.Size), ("$g", b.CurvatureGain), ("$j", b.Settings), ("$i", b.Id.ToString()));
            }
            tx.Commit();
        }
        SqliteConnection.ClearAllPools();
        File.Move(tmp, path, true);
    }

    /// <summary>Loads the document and the mesh. <paramref name="meshCache"/> receives the embedded mesh when the original is missing.</summary>
    public static Project Load(string path, string meshCache, ICollection<string>? warnings = null) => LoadWithPaint(path, meshCache, warnings).Project;

    public static (Project Project, List<PaintData> Paint) LoadWithPaint(string path, string meshCache, ICollection<string>? warnings = null)
    {
        var paint = new List<PaintData>();
        string json;
        (string Name, string Path, string Hash, byte[] Data)? mesh = null;
        using (var db = Open(path, readOnly: true))
        {
            var schema = int.Parse(Scalar(db, "SELECT value FROM meta WHERE key='schema'") ?? "0");
            if (schema > SchemaVersion) throw new InvalidDataException($"'{System.IO.Path.GetFileName(path)}' was saved by a newer SPainter (schema {schema}). Please update.");
            json = Scalar(db, "SELECT json FROM document WHERE id=1") ?? throw new InvalidDataException("The project file has no document.");
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT name, path, hash, data FROM mesh WHERE id=1";
            using var r = cmd.ExecuteReader();
            if (r.Read()) mesh = (r.GetString(0), r.GetString(1), r.GetString(2), (byte[])r["data"]);
            r.Close();
            if (Scalar(db, "SELECT name FROM sqlite_master WHERE type='table' AND name='paint'") != null)
            {
                using var pc = db.CreateCommand();
                pc.CommandText = "SELECT target, texture, size, mask, data FROM paint ORDER BY target, texture";
                using var pr = pc.ExecuteReader();
                var rows = new List<(Guid T, int I, int S, bool M, byte[] D)>();
                while (pr.Read()) rows.Add((Guid.Parse(pr.GetString(0)), pr.GetInt32(1), pr.GetInt32(2), pr.GetInt32(3) != 0, (byte[])pr["data"]));
                paint.AddRange(rows.GroupBy(x => x.T).Select(g => new PaintData(g.Key, g.First().S, g.First().M,
                    g.First().I == Packed ? PaintCodec.Unpack(g.First().S, g.First().D) : g.OrderBy(x => x.I).Select(x => Decompress(x.D)).ToArray())));
            }
        }
        SqliteConnection.ClearAllPools();
        var project = DocumentJson.Read(json, warnings);
        RestoreTextures(project, path, Path.Combine(meshCache, "textures"));
        if (mesh is { } m)
        {
            var meshPath = m.Path;
            if (!File.Exists(meshPath) || Hash(File.ReadAllBytes(meshPath)) != m.Hash)
            {
                Directory.CreateDirectory(meshCache);
                meshPath = System.IO.Path.Combine(meshCache, $"{m.Hash[..12]}_{m.Name}");
                if (!File.Exists(meshPath)) File.WriteAllBytes(meshPath, m.Data);
            }
            project.Mesh.Model = MeshImporter.Load(meshPath);
            project.Mesh.SourcePath = meshPath;
        }
        return (project, paint);
    }

    /// <summary>The baked mesh maps the file refers to. Maps that are not in the <see cref="BakeCache"/> come back empty.</summary>
    public static List<BakeData> LoadBakes(string path)
    {
        var bakes = new List<BakeData>();
        using (var db = Open(path, readOnly: true))
        {
            if (Scalar(db, "SELECT name FROM sqlite_master WHERE type='table' AND name='bake_ref'") == null) return bakes;
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT set_name, size, gain, settings, id FROM bake_ref";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var id = Guid.Parse(r.GetString(4));
                bakes.Add(new BakeData(r.GetString(0), r.GetInt32(1), r.GetFloat(2), r.GetString(3), BakeCache.Read(id)) { Id = id });
            }
        }
        SqliteConnection.ClearAllPools();
        return bakes;
    }

    static IEnumerable<string> TexturePaths(Project p) => p.Descendants().OfType<IParameterOwner>()
        .SelectMany(o => o.Parameters.Schema.Parameters.Where(d => d.Type == ParameterType.Texture).Select(d => o.Parameters.Get<string>(d.Id)))
        .Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>Images whose file is gone are written from the embedded copy into the cache, and the parameters point there.</summary>
    static void RestoreTextures(Project project, string sptPath, string cache)
    {
        var missing = TexturePaths(project).Where(f => !File.Exists(f)).ToList();
        if (missing.Count == 0) return;
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var db = Open(sptPath, readOnly: true))
        {
            if (Scalar(db, "SELECT name FROM sqlite_master WHERE type='table' AND name='resources'") == null) return;
            foreach (var f in missing)
            {
                using var cmd = db.CreateCommand();
                cmd.CommandText = "SELECT hash, name, data FROM resources WHERE path=$p";
                cmd.Parameters.AddWithValue("$p", f);
                using var r = cmd.ExecuteReader();
                if (!r.Read()) continue;
                Directory.CreateDirectory(cache);
                var target = Path.Combine(cache, $"{r.GetString(0)[..12]}_{r.GetString(1)}");
                if (!File.Exists(target)) File.WriteAllBytes(target, (byte[])r["data"]);
                map[f] = target;
            }
        }
        SqliteConnection.ClearAllPools();
        foreach (var o in project.Descendants().OfType<IParameterOwner>())
            foreach (var d in o.Parameters.Schema.Parameters.Where(d => d.Type == ParameterType.Texture))
                if (map.TryGetValue(o.Parameters.Get<string>(d.Id), out var to)) o.Parameters.Set(d.Id, to);
    }

    static byte[] Compress(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(ms, System.IO.Compression.CompressionLevel.Fastest)) z.Write(data);
        return ms.ToArray();
    }

    static byte[] Decompress(byte[] data)
    {
        using var z = new System.IO.Compression.ZLibStream(new MemoryStream(data), System.IO.Compression.CompressionMode.Decompress);
        using var ms = new MemoryStream();
        z.CopyTo(ms);
        return ms.ToArray();
    }

    static string Hash(byte[] data) => Convert.ToHexString(XxHash3.Hash(data));

    static SqliteConnection Open(string path, bool readOnly = false)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString());
        db.Open();
        return db;
    }

    static void Exec(SqliteConnection db, string sql, params (string Name, object Value)[] args)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        cmd.ExecuteNonQuery();
    }

    static string? Scalar(SqliteConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar() as string;
    }
}

/// <summary>Document as JSON. Parameters are stored by id with typed values; unknown ids from newer versions are ignored.</summary>
public static class DocumentJson
{
    public static string Write(Project p)
    {
        var root = new JsonObject
        {
            ["name"] = p.Name,
            ["exportFolder"] = p.ExportFolder,
            ["exportTemplate"] = p.ExportTemplateId,
            ["workflow"] = p.Workflow.ToString(),
            ["bake"] = new JsonObject
            {
                ["highPoly"] = p.Bake.HighPolyPath, ["front"] = p.Bake.Front, ["rear"] = p.Bake.Rear, ["aoSamples"] = p.Bake.AoSamples, ["aoDistance"] = p.Bake.AoDistance,
                ["aoBias"] = p.Bake.AoBias, ["aoUniform"] = p.Bake.AoUniform, ["ignoreBackfaces"] = p.Bake.IgnoreBackfaces,
                ["curvatureRadius"] = p.Bake.CurvatureRadius, ["curvatureGain"] = p.Bake.CurvatureGain, ["smooth"] = p.Bake.Smooth,
            },
            ["mesh"] = new JsonObject
            {
                ["path"] = p.Mesh.SourcePath,
                ["parts"] = new JsonArray([.. p.Mesh.Parts.Select(x => (JsonNode)new JsonObject { ["name"] = x.Name, ["visible"] = x.Visible })]),
            },
            ["textureSets"] = new JsonArray([.. p.TextureSets.Select(s => (JsonNode)new JsonObject
            {
                ["name"] = s.Name, ["resolution"] = s.Resolution, ["orphaned"] = s.IsOrphaned, ["layers"] = Layers(s.Stack),
            })]),
        };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>A detached copy of a layer (with everything in it) or a mask effect, all with new ids. The map says which id became which.</summary>
    public static (T Copy, IReadOnlyDictionary<Guid, Guid> Ids) Clone<T>(T node) where T : Node
    {
        var holder = GroupLayer.Create("clone");
        JsonNode json = node is Layer layer ? LayerJson(layer) : Mask((MaskEffect)(Node)node);
        var ids = new Dictionary<Guid, Guid>();
        Walk(json, (o, key, id) => { if (key == "id") ids[id] = Guid.NewGuid(); });
        Walk(json, (o, key, id) => { if (key is "id" or "source" or "linkOf" && ids.TryGetValue(id, out var to)) o[key] = to.ToString(); });
        var warnings = new List<string>();
        if (node is MaskEffect) return ((T)(Node)ReadMask(json, holder, holder.Name, warnings)!, ids);
        ReadLayers(new JsonArray(json), holder, holder, warnings);
        var copy = holder.Layers[0];
        holder.Layers.Clear();
        copy.Parent = null;
        return ((T)(Node)copy, ids);
    }
    static void Walk(JsonNode? node, Action<JsonObject, string, Guid> visit)
    {
        if (node is JsonArray a) foreach (var x in a) Walk(x, visit);
        if (node is not JsonObject o) return;
        foreach (var (key, value) in o.ToList())
            if (value is JsonValue v && v.TryGetValue<string>(out var text) && Guid.TryParse(text, out var id)) visit(o, key, id);
            else Walk(value, visit);
    }

    static JsonArray Layers(ILayerContainer c) => new([.. c.Layers.Select(l => (JsonNode)LayerJson(l))]);
    static JsonObject LayerJson(Layer l)
    {
        var o = new JsonObject
        {
            ["id"] = l.Id.Value.ToString(), ["type"] = l.TypeId, ["name"] = l.Name, ["visible"] = l.Visible, ["anchor"] = l.IsAnchor, ["opacity"] = l.Opacity, ["blend"] = l.Blend.ToString(),
            ["masks"] = new JsonArray([.. l.Masks.Select(m => (JsonNode)Mask(m))]),
        };
        if (l is IParameterOwner owner) o["parameters"] = Params(owner.Parameters);
        if (l is GroupLayer g) o["layers"] = Layers(g);
        if (l is InstanceLayer inst) o["source"] = inst.SourceId.Value.ToString();
        if (l is ObjectLayer ol) o["objects"] = new JsonArray([.. ol.Objects.Select(x => (JsonNode)ObjectJson(x))]);
        return o;
    }

    /// <summary>One surface object (project file and decal library).</summary>
    public static JsonObject ObjectJson(SurfaceObject x) => new()
    {
        ["id"] = x.Id.Value.ToString(), ["name"] = x.Name, ["parameters"] = Params(x.Parameters),
        ["position"] = Vec(x.Placement.Position), ["normal"] = Vec(x.Placement.Normal),
        ["points"] = new JsonArray([.. x.Placement.Points.Select(p => (JsonNode)new JsonObject { ["p"] = Vec(p.Position), ["n"] = Vec(p.Normal) })]),
    };

    public static SurfaceObject ReadObject(JsonNode n, ICollection<string> warnings)
    {
        var o = new SurfaceObject { Name = (string?)n["name"] ?? "Object" };
        if (Guid.TryParse((string?)n["id"], out var id)) o.Id = new EntityId(id);
        ReadParams(n["parameters"]?.AsObject(), o.Parameters, $"Object '{o.Name}'", warnings);
        o.Placement = new Placement(ReadVec(n["position"]), ReadVec(n["normal"]),
            n["points"]?.AsArray().Select(p => new PathPoint(ReadVec(p!["p"]), ReadVec(p["n"]))).ToArray() ?? []);
        return o;
    }

    static JsonArray Vec(Vector3 v) => new(v.X, v.Y, v.Z);
    static Vector3 ReadVec(JsonNode? n) => n is JsonArray a ? new((float)a[0]!, (float)a[1]!, (float)a[2]!) : default;

    static JsonObject Mask(MaskEffect m)
    {
        var o = new JsonObject
        {
            ["id"] = m.Id.Value.ToString(), ["type"] = m.Type.TypeId, ["name"] = m.Name, ["visible"] = m.Visible, ["opacity"] = m.Opacity, ["blend"] = m.Blend.ToString(),
            ["parameters"] = m.LinkOf == null ? Params(m.Parameters) : [],
        };
        if (m.LinkOf is { } link) o["linkOf"] = link.Value.ToString();
        if (m.Breakup != null) o["breakup"] = Mask(m.Breakup);
        return o;
    }

    static JsonObject Params(ParameterBag bag)
    {
        var o = new JsonObject();
        foreach (var d in bag.Schema.Parameters)
            o[d.Id] = bag[d.Id] switch
            {
                ColorRgba c => new JsonArray(c.R, c.G, c.B, c.A),
                float f => f,
                int i => i,
                bool b => b,
                string s => s,
                _ => null,
            };
        return o;
    }

    public static Project Read(string json, ICollection<string>? warnings = null)
    {
        var root = JsonNode.Parse(json)!.AsObject();
        var p = new Project { Name = (string?)root["name"] ?? "Untitled", ExportFolder = (string?)root["exportFolder"] ?? "", ExportTemplateId = (string?)root["exportTemplate"] ?? "unity-urp-lit",
            Workflow = Enum.TryParse<MaterialWorkflow>((string?)root["workflow"], out var workflow) ? workflow : MaterialWorkflow.Metallic };
        if (root["bake"] is JsonObject bk)
        {
            p.Bake.HighPolyPath = (string?)bk["highPoly"] ?? "";
            p.Bake.Front = (float?)bk["front"] ?? 0.01f; p.Bake.Rear = (float?)bk["rear"] ?? 0.01f;
            p.Bake.AoSamples = (int?)bk["aoSamples"] ?? 48; p.Bake.AoDistance = (float?)bk["aoDistance"] ?? 0.25f;
            p.Bake.AoBias = (float?)bk["aoBias"] ?? 0.0002f; p.Bake.AoUniform = (bool?)bk["aoUniform"] ?? false; p.Bake.IgnoreBackfaces = (bool?)bk["ignoreBackfaces"] ?? false;
            p.Bake.CurvatureRadius = (float?)bk["curvatureRadius"] ?? 0.012f; p.Bake.CurvatureGain = (float?)bk["curvatureGain"] ?? 0;
            p.Bake.Smooth = (int?)bk["smooth"] ?? 1;
        }
        var mesh = root["mesh"]!;
        p.Mesh.SourcePath = (string?)mesh["path"] ?? "";
        foreach (var part in mesh["parts"]!.AsArray())
            p.Mesh.Parts.Add(new MeshPartNode { Name = (string)part!["name"]!, Visible = (bool)part["visible"]!, Parent = p.Mesh });
        if (p.Mesh.SourcePath.Length == 0) p.Mesh.Model = ModelData.Default();
        foreach (var s in root["textureSets"]!.AsArray())
        {
            var set = new TextureSet { Name = (string)s!["name"]!, Resolution = (int)s["resolution"]!, IsOrphaned = (bool)s["orphaned"]!, Parent = p };
            ReadLayers(s["layers"]!.AsArray(), set.Stack, set.Stack, warnings ?? []);
            p.TextureSets.Add(set);
        }
        if (!p.ActiveSets.Any()) throw new InvalidDataException("The project has no texture set.");
        return p;
    }

    static void ReadLayers(JsonArray arr, ILayerContainer container, Node parent, ICollection<string> warnings)
    {
        foreach (var n in arr)
        {
            var type = (string)n!["type"]!;
            Layer layer = type switch
            {
                FillLayer.TypeIdValue => FillLayer.Create((string)n["name"]!),
                GroupLayer.TypeIdValue => GroupLayer.Create((string)n["name"]!),
                PaintLayer.TypeIdValue => PaintLayer.Create((string)n["name"]!),
                ObjectLayer.TypeIdValue => ObjectLayer.Create((string)n["name"]!),
                AdjustLayer.TypeIdValue => AdjustLayer.Create((string)n["name"]!),
                InstanceLayer.TypeIdValue => new InstanceLayer { Name = (string)n["name"]!, SourceId = new EntityId(Guid.Parse((string)n["source"]!)) },
                _ => throw new InvalidDataException($"Unknown layer type '{type}'. The file may come from a newer SPainter."),
            };
            layer.Parent = parent;
            if (Guid.TryParse((string?)n["id"], out var lid)) layer.Id = new EntityId(lid);
            layer.Visible = (bool)n["visible"]!;
            layer.IsAnchor = (bool?)n["anchor"] ?? false;
            layer.Opacity = (float)n["opacity"]!;
            layer.Blend = ReadEnum(n["blend"], layer.Blend, $"Layer '{layer.Name}'", warnings);
            if (layer is IParameterOwner owner) ReadParams(n["parameters"]?.AsObject(), owner.Parameters, $"Layer '{layer.Name}'", warnings);
            foreach (var m in n["masks"]!.AsArray())
                if (ReadMask(m!, layer, layer.Name, warnings) is { } mask) layer.Masks.Add(mask);
            if (layer is ObjectLayer ol)
                foreach (var x in n["objects"]?.AsArray() ?? [])
                {
                    var obj = ReadObject(x!, warnings);
                    obj.Parent = ol;
                    ol.Objects.Add(obj);
                }
            if (layer is GroupLayer g) ReadLayers(n["layers"]!.AsArray(), g, g, warnings);
            container.Layers.Add(layer);
        }
    }

    static MaskEffect? ReadMask(JsonNode m, Node parent, string layerName, ICollection<string> warnings)
    {
        var maskType = (string)m["type"]!;
        if (!MaskTypes.All.Any(t => t.TypeId == maskType)) { warnings.Add($"Layer '{layerName}': unknown mask effect '{maskType}' was skipped."); return null; }
        var mask = MaskEffect.Create(maskType);
        if (Guid.TryParse((string?)m["id"], out var mid)) mask.Id = new EntityId(mid);
        mask.Name = (string)m["name"]!;
        mask.Visible = (bool)m["visible"]!;
        mask.Opacity = (float)m["opacity"]!;
        mask.Blend = ReadEnum(m["blend"], mask.Blend, $"Mask '{mask.Name}'", warnings);
        mask.Parent = parent;
        ReadParams(m["parameters"]?.AsObject(), mask.Parameters, $"Mask '{mask.Name}'", warnings);
        mask.Breakup = m["breakup"] is JsonObject b ? ReadMask(b, mask, layerName, warnings) : null;
        if (Guid.TryParse((string?)m["linkOf"], out var original)) mask.LinkOf = new EntityId(original);
        return mask;
    }

    static T ReadEnum<T>(JsonNode? node, T fallback, string owner, ICollection<string> warnings) where T : struct, Enum
    {
        if (Enum.TryParse<T>((string?)node, out var value) && Enum.IsDefined(value)) return value;
        warnings.Add($"{owner}: unknown value '{node}' was replaced by {fallback}.");
        return fallback;
    }

    static void ReadParams(JsonObject? o, ParameterBag bag, string owner, ICollection<string> warnings)
    {
        if (o == null) return;
        foreach (var d in bag.Schema.Parameters)
        {
            if (o[d.Id] is not { } v) continue;
            object? value = d.Type switch
            {
                ParameterType.Color => v.AsArray() is var a ? new ColorRgba((float)a[0]!, (float)a[1]!, (float)a[2]!, (float)a[3]!) : null,
                ParameterType.Float => (float)v,
                ParameterType.Int or ParameterType.Seed => (int)v,
                ParameterType.Bool => (bool)v,
                ParameterType.Enum or ParameterType.Texture => (string)v!,
                _ => null,
            };
            if (value == null) continue;
            try { bag.Set(d.Id, value); }
            catch (ParameterException e) { warnings.Add($"{owner}: {e.Message}"); }
        }
    }
}
