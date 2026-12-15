using System.Text.Json.Nodes;
using SPainter.Core.Document;
using SPainter.Core.Parameters;

namespace SPainter.Application.Library;

/// <summary>
/// Decal sets: one folder per set below Library/Decals, one JSON per decal (object settings without a place) with its
/// images next to it. A few simple decals ship built in.
/// </summary>
public static class DecalLibrary
{
    public sealed record Decal(string Set, string Name, JsonObject Spec, string Folder)
    {
        public string Key => $"{Set} / {Name}";
    }

    public const string DefaultSet = "My Decals";

    static IEnumerable<Decal> BuiltIn()
    {
        static Decal D(string name, string parameters) => new("Hardware", name, new JsonObject { ["name"] = name, ["parameters"] = JsonNode.Parse(parameters) }, "");
        yield return D("Rivet", """{"shape":"Circle","size":0.02,"color":"#B8BCC2","metallic":1,"roughness":0.3,"height":0.8,"bevel":0.9}""");
        yield return D("Bolt", """{"shape":"Polygon","sides":6,"size":0.035,"color":"#8A8E94","metallic":1,"roughness":0.4,"height":0.7,"bevel":0.25,"outline":0.08,"outlineColor":"#55585E"}""");
        yield return D("Port", """{"shape":"Ring","size":0.08,"inner":0.7,"color":"#9A9EA4","metallic":1,"roughness":0.35,"height":0.6,"bevel":0.15}""");
        yield return D("Vent Slot", """{"shape":"Line","size":0.08,"width":0.14,"color":"#141416","roughness":0.7,"height":-0.8,"bevel":0.1}""");
        yield return D("Washer", """{"shape":"Ring","size":0.045,"inner":0.5,"color":"#B0B4BA","metallic":1,"roughness":0.32,"height":0.4,"bevel":0.3}""");
        yield return D("Hole", """{"shape":"Circle","size":0.03,"color":"#101012","roughness":0.85,"height":-0.9,"bevel":0.35}""");
        yield return D("Panel Cut", """{"shape":"Rectangle","size":0.22,"stretch":0.65,"round":0.12,"fill":false,"outline":0.02,"outlineColor":"#2A2C30","roughness":0.6,"height":-0.6,"bevel":0.05}""");
        static Decal M(string name, string parameters) => new("Markings", name, new JsonObject { ["name"] = name, ["parameters"] = JsonNode.Parse(parameters) }, "");
        yield return M("Arrow", """{"shape":"Arrow","size":0.1,"width":0.18,"color":"#E8B020","roughness":0.5}""");
        yield return M("Star", """{"shape":"Star","sides":5,"inner":0.45,"size":0.08,"color":"#E6E8EC","roughness":0.5}""");
        yield return D("Warning Triangle", """{"shape":"Polygon","sides":3,"size":0.09,"round":0.08,"color":"#E8B020","outline":0.09,"outlineColor":"#141414","roughness":0.5}""");
    }

    public static IReadOnlyList<Decal> All()
    {
        var all = BuiltIn().ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(LibraryPaths.Decals))
            foreach (var folder in Directory.EnumerateDirectories(LibraryPaths.Decals))
                foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
                    try
                    {
                        if (JsonNode.Parse(File.ReadAllText(file)) is not JsonObject spec) continue;
                        var decal = new Decal(Path.GetFileName(folder), (string?)spec["name"] ?? Path.GetFileNameWithoutExtension(file), spec, folder);
                        all[decal.Key] = decal;
                    }
                    catch (System.Text.Json.JsonException) { /* broken files are skipped */ }
        return [.. all.Values.OrderBy(d => d.Key, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The decal as an object at a place. Image names are looked up next to the decal file.</summary>
    public static SurfaceObject Create(Decal decal, Placement placement)
    {
        var values = decal.Spec["parameters"]!.AsObject();
        var obj = SurfaceObject.Create((string?)values["shape"] ?? SurfaceObject.Circle, placement, decal.Name);
        var copy = (JsonObject)values.DeepClone();
        foreach (var d in SurfaceObject.Schema.Parameters.Where(d => d.Type == ParameterType.Texture))
            if ((string?)copy[d.Id] is { Length: > 0 } file && !Path.IsPathRooted(file)) copy[d.Id] = Path.Combine(decal.Folder, file);
        StackSpec.Initialize(obj, copy);
        return obj;
    }

    /// <summary>Saves an object as a decal; its images are copied into the set folder.</summary>
    public static string Save(SurfaceObject obj, string set, string name)
    {
        var folder = Path.Combine(LibraryPaths.Decals, Safe(set.Trim().Length == 0 ? DefaultSet : set.Trim()));
        Directory.CreateDirectory(folder);
        var spec = StackSpec.ObjectSpec(obj);
        foreach (var key in new[] { "position", "normal", "points" }) spec.Remove(key);
        spec["name"] = name;
        var values = spec["parameters"]!.AsObject();
        foreach (var d in SurfaceObject.Schema.Parameters.Where(d => d.Type == ParameterType.Texture))
        {
            var source = obj.Parameters.Get<string>(d.Id);
            if (source.Length == 0 || !File.Exists(source)) { values.Remove(d.Id); continue; }
            var file = $"{Safe(name)}.{d.Id}{Path.GetExtension(source)}";
            var target = Path.Combine(folder, file);
            if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) File.Copy(source, target, true);
            values[d.Id] = file;
        }
        var path = Path.Combine(folder, Safe(name) + ".json");
        File.WriteAllText(path, spec.ToJsonString(StackSpec.Indented));
        return path;
    }

    static string Safe(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
}
