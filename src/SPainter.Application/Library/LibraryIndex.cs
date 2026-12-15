using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SPainter.Application.Painting;
using SPainter.IO.Images;

namespace SPainter.Application.Library;

public enum LibraryKind { SmartMaterial, Material, TextureSet, Brush, Alpha, Hdri, Decal }

/// <summary>One shelf entry. <see cref="Data"/> holds what applying needs (spec, map paths, preset name).</summary>
public sealed record LibraryItem(LibraryKind Kind, string Name, string Source, string Description)
{
    public IReadOnlyDictionary<string, string> Maps { get; init; } = new Dictionary<string, string>();
    /// <summary>Image to show as thumbnail when no generated one exists (color map, alpha, ...).</summary>
    public string? PreviewImage { get; init; }
    public bool BuiltIn { get; init; }
    public string Key => $"{Kind}:{Source}:{Name}";

    /// <summary>Layers of a smart material entry (built-in or file).</summary>
    public JsonArray? SmartLayers() => BuiltIn
        ? BuiltInSmartMaterials.All.FirstOrDefault(b => b.Name == Name)?.Layers
        : StackSpec.LoadSmartMaterial(Name);

    /// <summary>
    /// The layer spec this entry adds to a stack (smart material = group, material = its fill layer, texture set =
    /// fill layer with the images). Null for brushes, alphas and HDRIs.
    /// </summary>
    public JsonObject? LayerSpec(string projection = "UV") => Kind switch
    {
        LibraryKind.SmartMaterial => SmartLayers() is { } layers ? new JsonObject { ["name"] = Name, ["type"] = "group", ["layers"] = layers.DeepClone() } : null,
        LibraryKind.Material => (JsonNode.Parse(File.ReadAllText(Source))?["layer"] as JsonObject)?.DeepClone() as JsonObject,
        LibraryKind.TextureSet => TextureSetScanner.ToLayerSpec(this, projection),
        _ => null,
    };
}

/// <summary>
/// The library: smart materials, materials, texture sets (image folders grouped by naming rules), brushes, alphas
/// and HDRIs from the built-in and user folders. Rescans when the folders change; search is by name and kind.
/// </summary>
public sealed class LibraryIndex : IDisposable
{
    readonly List<FileSystemWatcher> _watchers = [];
    readonly Timer _debounce;
    public IReadOnlyList<LibraryItem> Items { get; private set; } = [];
    public event Action? Changed;

    public LibraryIndex()
    {
        _debounce = new Timer(_ => { Scan(); Changed?.Invoke(); });
        Scan();
        foreach (var folder in new[] { LibraryPaths.Root, LibraryPaths.BuiltInHdri }.Where(Directory.Exists))
        {
            var w = new FileSystemWatcher(folder) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
            w.Created += Poke; w.Deleted += Poke; w.Renamed += Poke; w.Changed += Poke;
            w.EnableRaisingEvents = true;
            _watchers.Add(w);
        }
    }

    void Poke(object? s, FileSystemEventArgs e) => _debounce.Change(500, Timeout.Infinite);

    public void Rescan() { Scan(); Changed?.Invoke(); }

    void Scan()
    {
        var items = new List<LibraryItem>();
        foreach (var (name, desc, file) in StackSpec.ListSmartMaterials()) items.Add(new LibraryItem(LibraryKind.SmartMaterial, name, file, desc));
        foreach (var b in BuiltInSmartMaterials.All) items.Add(new LibraryItem(LibraryKind.SmartMaterial, b.Name, "builtin", b.Description) { BuiltIn = true });
        if (Directory.Exists(LibraryPaths.Materials))
            foreach (var f in Directory.EnumerateFiles(LibraryPaths.Materials, "*.json", SearchOption.AllDirectories))
                try
                {
                    var o = JsonNode.Parse(File.ReadAllText(f))!;
                    var maps = (o["layer"]?["parameters"] as JsonObject)?.Where(kv => kv.Key.EndsWith("Map") && kv.Value is JsonValue)
                        .ToDictionary(kv => kv.Key, kv => (string)kv.Value!) ?? [];
                    items.Add(new LibraryItem(LibraryKind.Material, (string?)o["name"] ?? Path.GetFileNameWithoutExtension(f), f, (string?)o["description"] ?? "")
                    { Maps = maps, PreviewImage = maps.GetValueOrDefault("baseColorMap") });
                }
                catch (Exception) { /* unreadable material file: skipped */ }
        items.AddRange(TextureSetScanner.Scan(LibraryPaths.Textures));
        foreach (var b in BrushSettings.LoadPresets()) items.Add(new LibraryItem(LibraryKind.Brush, b.Name, "brush", $"Size {b.Size:0}, hardness {b.Hardness:0.##}, flow {b.Flow:0.##}") { BuiltIn = BrushSettings.BuiltIn.Any(x => x.Name == b.Name) });
        foreach (var a in BrushAlphas.Names()) items.Add(new LibraryItem(LibraryKind.Alpha, a, "alpha", "Brush alpha"));
        foreach (var folder in new[] { LibraryPaths.BuiltInHdri, LibraryPaths.Hdri }.Where(Directory.Exists))
            foreach (var f in Directory.EnumerateFiles(folder, "*.hdr", SearchOption.AllDirectories))
                items.Add(new LibraryItem(LibraryKind.Hdri, Path.GetFileNameWithoutExtension(f), f, folder == LibraryPaths.BuiltInHdri ? "Ships with SPainter" : "Your HDRI"));
        foreach (var d in DecalLibrary.All()) items.Add(new LibraryItem(LibraryKind.Decal, d.Name, d.Key, d.Set));
        Items = items;
    }

    public IEnumerable<LibraryItem> Search(LibraryKind? kind, string? text)
    {
        var words = (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Items.Where(i => (kind == null || i.Kind == kind) &&
                                words.All(w => i.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || i.Description.Contains(w, StringComparison.OrdinalIgnoreCase)))
                    .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Copies a folder of images into the Textures library (it is then scanned into texture sets).</summary>
    public static string ImportFolder(string folder)
    {
        var target = Path.Combine(LibraryPaths.Textures, Path.GetFileName(folder.TrimEnd('\\', '/')));
        Directory.CreateDirectory(target);
        foreach (var f in Directory.EnumerateFiles(folder).Where(ImageFile.IsSupported))
            File.Copy(f, Path.Combine(target, Path.GetFileName(f)), true);
        return target;
    }

    public void Dispose()
    {
        foreach (var w in _watchers) w.Dispose();
        _debounce.Dispose();
    }
}

/// <summary>
/// Groups image files into PBR texture sets by name: "Bricks_4K_Albedo.png" and "Bricks_4K_Normal.png" become one set
/// "Bricks". DirectX normals (normal_dx, nor_dx) are marked so the fill layer flips green.
/// </summary>
public static partial class TextureSetScanner
{
    static readonly (string Map, string[] Tokens)[] Rules =
    [
        ("normalMapDX", ["normaldx", "normal_dx", "nor_dx", "nrm_dx"]),
        ("normalMap", ["normalgl", "normal_gl", "nor_gl", "normal", "nrm", "nor", "norm"]),
        ("baseColorMap", ["basecolor", "base_color", "albedo", "diffuse", "diff", "color", "col"]),
        ("roughnessMap", ["roughness", "rough", "rgh"]),
        ("metallicMap", ["metallic", "metalness", "metal", "mtl"]),
        ("aoMap", ["ambientocclusion", "ambient_occlusion", "occlusion", "ao"]),
        ("heightMap", ["height", "displacement", "disp", "bump"]),
        ("emissionMap", ["emissive", "emission", "emit"]),
        ("opacityMap", ["opacity", "alpha"]),
    ];

    [GeneratedRegex(@"[_\-\s\.]?(\d+k|\d{3,4}px?)(?=[_\-\s\.]|$)", RegexOptions.IgnoreCase)] private static partial Regex ResolutionToken();

    public static IEnumerable<LibraryItem> Scan(string root) =>
        Directory.Exists(root) ? Group(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) : [];

    /// <summary>Texture sets among image files. With <paramref name="plainAsColor"/> a file without a map name counts as base color.</summary>
    public static IEnumerable<LibraryItem> Group(IEnumerable<string> files, bool plainAsColor = false)
    {
        var groups = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files.Where(ImageFile.IsSupported))
        {
            var name = Path.GetFileNameWithoutExtension(f);
            var (map, key) = Classify(name);
            if (map == null && plainAsColor) map = "baseColorMap";
            if (map == null) continue;
            var groupKey = Path.Combine(Path.GetDirectoryName(f)!, key);
            if (!groups.TryGetValue(groupKey, out var maps)) groups[groupKey] = maps = [];
            maps.TryAdd(map, f);
        }
        foreach (var (key, maps) in groups.Where(g => g.Value.Count > 0))
        {
            if (maps.Remove("normalMapDX", out var dx)) { maps.TryAdd("normalMap", dx); maps["normalFlipY"] = "true"; }
            var name = Path.GetFileName(key).Trim('_', '-', ' ', '.');
            if (name.Length == 0) name = Path.GetFileName(Path.GetDirectoryName(key)!);
            yield return new LibraryItem(LibraryKind.TextureSet, name, Path.GetDirectoryName(key)!, string.Join(", ", maps.Keys.Where(k => k.EndsWith("Map")).Select(k => k[..^3])))
            { Maps = maps, PreviewImage = maps.GetValueOrDefault("baseColorMap") ?? maps.Values.First() };
        }
    }

    /// <summary>Map kind and group key (name without the map token and resolution token).</summary>
    public static (string? Map, string Key) Classify(string fileName)
    {
        var lower = fileName.ToLowerInvariant();
        foreach (var (map, tokens) in Rules)
            foreach (var t in tokens)
            {
                var i = lower.LastIndexOf(t, StringComparison.Ordinal);
                if (i < 0) continue;
                var before = i == 0 || !char.IsLetter(lower[i - 1]);
                var after = i + t.Length == lower.Length || !char.IsLetter(lower[i + t.Length]);
                if (!before || !after) continue;
                var key = (fileName[..i] + fileName[(i + t.Length)..]).Trim('_', '-', ' ', '.');
                return (map, ResolutionToken().Replace(key, "").Trim('_', '-', ' ', '.'));
            }
        return (null, fileName);
    }

    /// <summary>A fill layer spec that uses the set's maps.</summary>
    public static JsonObject ToLayerSpec(LibraryItem item, string projection = "UV")
    {
        var p = new JsonObject { ["baseColor"] = "#FFFFFF", ["projection"] = projection, ["useNormal"] = true };
        foreach (var (k, v) in item.Maps)
            if (k == "normalFlipY") p[k] = true;
            else p[k] = v;
        if (item.Maps.ContainsKey("heightMap")) { p["useHeight"] = true; p["height"] = 0.5; } else p["useHeight"] = false;
        if (item.Maps.ContainsKey("aoMap")) p["useAo"] = true;
        if (item.Maps.ContainsKey("emissionMap")) { p["useEmission"] = true; p["emission"] = "#FFFFFF"; }
        return new JsonObject { ["name"] = item.Name, ["type"] = "fill", ["parameters"] = p };
    }
}
