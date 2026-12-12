using System.Text.Json;
using System.Text.Json.Nodes;
using SPainter.Core.Commands;
using SPainter.Core.Document;
using SPainter.Core.Parameters;

namespace SPainter.Application.Library;

/// <summary>
/// Layer stacks as JSON specs: smart materials in the library and the MCP "build a material" tools use the same format.
/// <code>{ "name": "Rust", "type": "fill", "opacity": 1, "blend": "Normal", "parameters": { "baseColor": "#8B4513" },
///   "masks": [ { "type": "sp.mask.noise", "blend": "Replace", "parameters": { "scale": 8 } } ], "layers": [ ...for groups... ] }</code>
/// Colors are sRGB hex strings (or linear [r,g,b,a] arrays). Unknown parameter ids give an error that lists the valid ones.
/// </summary>
public static class StackSpec
{
    public static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    // ---------- Document -> spec ----------

    public static JsonObject FromLayer(Layer l)
    {
        var o = new JsonObject { ["name"] = l.Name, ["type"] = l switch { GroupLayer => "group", PaintLayer => "paint", InstanceLayer => "instance", _ => "fill" }, ["visible"] = l.Visible, ["opacity"] = l.Opacity, ["blend"] = l.Blend.ToString() };
        if (l.IsAnchor) o["anchor"] = true;
        if (l is InstanceLayer inst) o["source"] = inst.SourceId.Short;
        if (l is IParameterOwner owner) o["parameters"] = Params(owner.Parameters);
        if (l.Masks.Count > 0)
            o["masks"] = new JsonArray([.. l.Masks.Select(m => (JsonNode)new JsonObject
            {
                ["type"] = m.Type.TypeId, ["name"] = m.Name, ["visible"] = m.Visible, ["opacity"] = m.Opacity, ["blend"] = m.Blend.ToString(), ["parameters"] = Params(m.Parameters, MaskTypes.SharedIds),
            })]);
        if (l is GroupLayer g) o["layers"] = new JsonArray([.. g.Layers.Select(c => (JsonNode)FromLayer(c))]);
        return o;
    }

    /// <param name="omitDefaults">Ids that are only written when they differ from the default (keeps mask specs short).</param>
    static JsonObject Params(ParameterBag bag, IReadOnlySet<string>? omitDefaults = null)
    {
        var o = new JsonObject();
        foreach (var d in bag.Schema.Parameters.Where(d => omitDefaults?.Contains(d.Id) != true || !Equals(bag[d.Id], d.Default)))
            o[d.Id] = bag[d.Id] switch
            {
                ColorRgba c => c.ToSrgbHex(),
                float v => Math.Round(v, 4),
                int i => i,
                bool b => b,
                string s => s,
                _ => null,
            };
        return o;
    }

    // ---------- Spec -> commands ----------

    /// <summary>Adds the layer described by <paramref name="spec"/> (and its children and masks) through the bus. Call inside a bus group.</summary>
    public static Layer AddLayer(CommandBus bus, ILayerContainer container, JsonObject spec, CommandOrigin origin, int index = -1)
    {
        var type = ((string?)spec["type"] ?? "fill").ToLowerInvariant();
        var name = (string?)spec["name"] ?? (type.Contains("group") ? "Group" : type.Contains("paint") ? "Paint Layer" : "Fill Layer");
        Layer layer = type switch
        {
            "fill" or FillLayer.TypeIdValue => FillLayer.Create(name),
            "group" or GroupLayer.TypeIdValue => GroupLayer.Create(name),
            "paint" or PaintLayer.TypeIdValue => PaintLayer.Create(name),
            "instance" or InstanceLayer.TypeIdValue => throw new ParameterException("Instances are made with layer_instance (they need a source layer in the project)."),
            _ => throw new ParameterException($"Unknown layer type '{type}'. Use 'fill', 'paint' or 'group'."),
        };
        bus.Execute(new AddLayerCommand(container, layer, index), origin);
        ApplyLayer(bus, layer, spec, origin);
        if (spec["masks"] is JsonArray masks)
            foreach (var m in masks.OfType<JsonObject>()) AddMask(bus, layer, m, origin);
        if (layer is GroupLayer g && spec["layers"] is JsonArray children)
            foreach (var c in children.OfType<JsonObject>()) AddLayer(bus, g, c, origin);
        return layer;
    }

    /// <summary>Applies name, visibility, opacity, blend and parameters that are present in the spec.</summary>
    public static void ApplyLayer(CommandBus bus, Layer layer, JsonObject spec, CommandOrigin origin)
    {
        if (spec["name"] is JsonValue n && (string?)n is { } name && name != layer.Name) bus.Execute(LayerCommands.Rename(layer, name), origin);
        if (spec["visible"] is JsonValue v) bus.Execute(LayerCommands.SetVisible(layer, (bool)v), origin);
        if (spec["opacity"] is JsonValue o) bus.Execute(LayerCommands.SetOpacity(layer, (float)(double)o), origin);
        if (spec["blend"] is JsonValue b) bus.Execute(LayerCommands.SetBlend(layer, ParseEnum<BlendMode>((string)b!, "blend mode")), origin);
        if (spec["anchor"] is JsonValue an) bus.Execute(LayerCommands.SetAnchor(layer, (bool)an), origin);
        if (spec["parameters"] is JsonObject p)
        {
            if (layer is not IParameterOwner owner) throw new ParameterException($"Layer '{layer.Name}' is a group and has no parameters.");
            SetParameters(bus, owner, p, origin);
        }
    }

    public static MaskEffect AddMask(CommandBus bus, Layer layer, JsonObject spec, CommandOrigin origin)
    {
        var type = (string?)spec["type"] ?? throw new ParameterException("A mask effect needs a 'type', for example 'sp.mask.noise'.");
        if (!type.Contains('.')) type = "sp.mask." + type;
        var mask = MaskEffect.Create(type);
        bus.Execute(new AddMaskCommand(layer, mask), origin);
        ApplyMask(bus, mask, spec, origin);
        return mask;
    }

    public static void ApplyMask(CommandBus bus, MaskEffect mask, JsonObject spec, CommandOrigin origin)
    {
        if (spec["name"] is JsonValue n && (string?)n is { } name && name != mask.Name) bus.Execute(LayerCommands.Rename(mask, name), origin);
        if (spec["visible"] is JsonValue v) bus.Execute(LayerCommands.SetMaskVisible(mask, (bool)v), origin);
        if (spec["opacity"] is JsonValue o) bus.Execute(LayerCommands.SetMaskOpacity(mask, (float)(double)o), origin);
        if (spec["blend"] is JsonValue b) bus.Execute(LayerCommands.SetMaskBlend(mask, ParseEnum<MaskBlend>((string)b!, "mask blend")), origin);
        if (spec["parameters"] is JsonObject p) SetParameters(bus, mask, p, origin);
    }

    public static void SetParameters(CommandBus bus, IParameterOwner owner, JsonObject values, CommandOrigin origin)
    {
        foreach (var (id, node) in values)
        {
            if (!owner.Parameters.Schema.Contains(id))
                throw new ParameterException($"'{owner.DisplayName}' has no parameter '{id}'. Valid: {string.Join(", ", owner.Parameters.Schema.Parameters.Select(p => p.Id))}.");
            bus.Execute(new SetParameterCommand(owner, id, ToValue(owner.Parameters.Schema[id], node)), origin);
        }
    }

    static object? ToValue(ParameterDescriptor d, JsonNode? node) => node switch
    {
        null => null,
        JsonArray a when d.Type == ParameterType.Color => new ColorRgba((float)(double)a[0]!, (float)(double)a[1]!, (float)(double)a[2]!, a.Count > 3 ? (float)(double)a[3]! : 1),
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        JsonValue v when v.TryGetValue<double>(out var x) => x,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        _ => node.ToJsonString(),
    };

    static T ParseEnum<T>(string value, string what) where T : struct, Enum =>
        Enum.TryParse<T>(value, true, out var r) ? r : throw new ParameterException($"Unknown {what} '{value}'. Use one of: {string.Join(", ", Enum.GetNames<T>())}.");

    // ---------- Smart materials in the library ----------

    /// <summary>Saves layers as a smart material: { name, description, layers: [...] }.</summary>
    public static string SaveSmartMaterial(string name, string description, IEnumerable<Layer> layers)
    {
        Directory.CreateDirectory(LibraryPaths.SmartMaterials);
        var file = Path.Combine(LibraryPaths.SmartMaterials, string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + ".json");
        var o = new JsonObject { ["name"] = name, ["description"] = description, ["layers"] = new JsonArray([.. layers.Select(l => (JsonNode)FromLayer(l))]) };
        File.WriteAllText(file, o.ToJsonString(Indented));
        return file;
    }

    public static IReadOnlyList<(string Name, string Description, string File)> ListSmartMaterials()
    {
        if (!Directory.Exists(LibraryPaths.SmartMaterials)) return [];
        return [.. Directory.EnumerateFiles(LibraryPaths.SmartMaterials, "*.json").Select(f =>
        {
            try { var o = JsonNode.Parse(File.ReadAllText(f))!; return ((string?)o["name"] ?? Path.GetFileNameWithoutExtension(f), (string?)o["description"] ?? "", f); }
            catch (Exception) { return (Path.GetFileNameWithoutExtension(f), "(unreadable)", f); }
        })];
    }

    public static JsonArray LoadSmartMaterial(string name)
    {
        var entry = ListSmartMaterials().FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (entry.File == null) throw new ParameterException($"Smart material '{name}' not found. Available: {string.Join(", ", ListSmartMaterials().Select(m => m.Name))}.");
        var layers = (JsonNode.Parse(File.ReadAllText(entry.File))!["layers"] as JsonArray) ?? throw new InvalidDataException($"Smart material '{name}' has no layers.");
        DropOutdated(layers);
        return layers;
    }

    /// <summary>Saved materials outlive mask types and parameters: whatever no longer exists is left out instead of failing.</summary>
    static void DropOutdated(JsonArray layers)
    {
        foreach (var layer in layers.OfType<JsonObject>())
        {
            if (layer["layers"] is JsonArray children) DropOutdated(children);
            if (layer["masks"] is not JsonArray masks) continue;
            foreach (var mask in masks.OfType<JsonObject>().ToList())
            {
                var type = MaskTypes.All.FirstOrDefault(t => t.TypeId == (string?)mask["type"]);
                if (type == null) { masks.Remove(mask); continue; }
                if (mask["parameters"] is not JsonObject values) continue;
                foreach (var id in values.Select(v => v.Key).Where(id => !type.Schema.Contains(id)).ToList()) values.Remove(id);
            }
        }
    }
}
