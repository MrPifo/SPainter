using System.Numerics;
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

    public static JsonObject FromLayer(Layer l) => FromLayer(l, null)!;

    /// <param name="copyInstances">Set for specs that leave the project (smart materials): an instance becomes a copy of its source
    /// with the instance's own name, opacity, blend and mask. Null without a source.</param>
    static JsonObject? FromLayer(Layer l, HashSet<Layer>? copyInstances)
    {
        if (copyInstances != null && l is InstanceLayer i)
        {
            if (Project.SetOf(l)?.Parent is not Project p || Instances.Find(p, i.SourceId) is not { } source || !copyInstances.Add(source)) return null;
            var copy = FromLayer(source, copyInstances);
            copyInstances.Remove(source);
            if (copy == null) return null;
            foreach (var key in new[] { "name", "visible", "opacity", "blend", "anchor", "masks" }) copy.Remove(key);
            foreach (var (key, value) in Own(l)) copy[key] = value?.DeepClone();
            return copy;
        }
        var o = new JsonObject { ["type"] = l switch { GroupLayer => "group", PaintLayer => "paint", ObjectLayer => "object", AdjustLayer => "adjust", InstanceLayer => "instance", _ => "fill" } };
        foreach (var (key, value) in Own(l)) o[key] = value?.DeepClone();
        if (l is InstanceLayer inst) o["source"] = inst.SourceId.Short;
        if (l is IParameterOwner owner) o["parameters"] = Params(owner.Parameters);
        if (l is ObjectLayer ol) o["objects"] = new JsonArray([.. ol.Objects.Select(x => (JsonNode)ObjectSpec(x))]);
        if (l is GroupLayer g) o["layers"] = new JsonArray([.. g.Layers.Select(c => (JsonNode?)FromLayer(c, copyInstances)).OfType<JsonNode>()]);
        return o;
    }

    /// <summary>What a layer has of its own, also as an instance: name, visibility, opacity, blend, anchor and mask.</summary>
    static JsonObject Own(Layer l)
    {
        var o = new JsonObject { ["name"] = l.Name, ["visible"] = l.Visible, ["opacity"] = l.Opacity, ["blend"] = l.Blend.ToString() };
        if (l.IsAnchor) o["anchor"] = true;
        if (l.Masks.Count > 0)
            o["masks"] = new JsonArray([.. l.Masks.Select(m => (JsonNode)MaskJson(m))]);
        return o;
    }

    /// <summary>One mask effect. Generators always carry "breakup" (null = none), so the default breakup of a new effect does not come back.</summary>
    static JsonObject MaskJson(MaskEffect own)
    {
        var m = MaskLinks.Source(own); // a saved material holds the values, not the link
        var o = new JsonObject
        {
            ["type"] = m.Type.TypeId, ["name"] = own.Name, ["visible"] = own.Visible, ["opacity"] = own.Opacity, ["blend"] = own.Blend.ToString(), ["parameters"] = Params(m.Parameters, MaskTypes.SharedIds),
        };
        if (m.Type.HasSharedBlock && m.Parent is not MaskEffect) o["breakup"] = m.Breakup == null ? null : MaskJson(m.Breakup);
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
        var name = (string?)spec["name"] ?? (type.Contains("group") ? "Group" : type.Contains("paint") ? "Paint Layer" : type.Contains("object") ? "Objects" : type.Contains("adjust") ? "Adjustment" : "Fill Layer");
        Layer layer = type switch
        {
            "fill" or FillLayer.TypeIdValue => FillLayer.Create(name),
            "group" or GroupLayer.TypeIdValue => GroupLayer.Create(name),
            "paint" or PaintLayer.TypeIdValue => PaintLayer.Create(name),
            "object" or ObjectLayer.TypeIdValue => ObjectLayer.Create(name),
            "adjust" or AdjustLayer.TypeIdValue => AdjustLayer.Create(name),
            "instance" or InstanceLayer.TypeIdValue => throw new ParameterException("Instances are made with layer_instance (they need a source layer in the project)."),
            _ => throw new ParameterException($"Unknown layer type '{type}'. Use 'fill', 'paint', 'object', 'adjust' or 'group'."),
        };
        bus.Execute(new AddLayerCommand(container, layer, index), origin);
        ApplyLayer(bus, layer, spec, origin);
        if (spec["masks"] is JsonArray masks)
            foreach (var m in masks.OfType<JsonObject>()) AddMask(bus, layer, m, origin);
        if (layer is ObjectLayer ol && spec["objects"] is JsonArray objects)
            foreach (var o in objects.OfType<JsonObject>()) AddObject(bus, ol, o, origin);
        if (layer is GroupLayer g && spec["layers"] is JsonArray children)
            foreach (var c in children.OfType<JsonObject>()) AddLayer(bus, g, c, origin);
        return layer;
    }

    /// <summary>Applies name, visibility, opacity, blend and parameters that are present in the spec.</summary>
    public static void ApplyLayer(CommandBus bus, Layer layer, JsonObject spec, CommandOrigin origin)
    {
        if (spec["name"] is JsonValue n && (string?)n is { } name && name != layer.Name) bus.Execute(LayerCommands.Rename(layer, name), origin);
        if (spec["visible"] is JsonValue v) bus.Execute(LayerCommands.SetVisible(layer, (bool)v), origin);
        if (spec["opacity"] is JsonValue o) bus.Execute(LayerCommands.SetOpacity(layer, Num(o)), origin);
        if (spec["blend"] is JsonValue b) bus.Execute(LayerCommands.SetBlend(layer, ParseEnum<BlendMode>((string)b!, "blend mode")), origin);
        if (spec["anchor"] is JsonValue an) bus.Execute(LayerCommands.SetAnchor(layer, (bool)an), origin);
        if (spec["parameters"] is JsonObject p)
        {
            if (layer is not IParameterOwner owner) throw new ParameterException($"Layer '{layer.Name}' is a group and has no parameters.");
            SetParameters(bus, owner, p, origin);
            // Metals from the library or a script arrive in metallic terms.
            if (bus.Project.Workflow == MaterialWorkflow.Specular && p["metallic"] is JsonValue metal && Num(metal) > 0 && !p.ContainsKey("specularColor"))
                WorkflowCommands.Convert(bus, owner, MaterialWorkflow.Specular, origin);
            // A layer that leaves metalness alone leaves the specular color alone too.
            if (bus.Project.Workflow == MaterialWorkflow.Specular && p["useMetallic"] is JsonValue um && !(bool)um && !p.ContainsKey("useSpecular") && owner.Parameters.Schema.Parameters.Any(d => d.Id == "useSpecular"))
                bus.Execute(new SetParameterCommand(owner, "useSpecular", false), origin);
        }
    }

    // ---------- Surface objects ----------

    /// <summary>{ "name", "parameters": { "shape": "Circle", ... }, "position": [x,y,z], "normal": [x,y,z], "points": [{ "p", "n" }] }</summary>
    public static JsonObject ObjectSpec(SurfaceObject x) => new()
    {
        ["name"] = x.Name, ["parameters"] = Params(x.Parameters, SurfaceObject.Schema.Parameters.Select(d => d.Id).Where(id => id != "shape").ToHashSet()),
        ["position"] = Vec(x.Placement.Position), ["normal"] = Vec(x.Placement.Normal),
        ["points"] = new JsonArray([.. x.Placement.Points.Select(p => (JsonNode)new JsonObject { ["p"] = Vec(p.Position), ["n"] = Vec(p.Normal) })]),
    };
    public static SurfaceObject AddObject(CommandBus bus, ObjectLayer layer, JsonObject spec, CommandOrigin origin, Placement? placement = null)
    {
        var values = spec["parameters"] as JsonObject;
        var shape = (string?)values?["shape"] ?? SurfaceObject.Circle;
        if (!SurfaceObject.Shapes.Contains(shape)) throw new ParameterException($"Unknown shape '{shape}'. Use one of: {string.Join(", ", SurfaceObject.Shapes)}.");
        placement ??= new Placement(ReadVec(spec["position"], Vector3.Zero), ReadVec(spec["normal"], Vector3.UnitY),
            spec["points"] is JsonArray points ? [.. points.Select(p => new PathPoint(ReadVec(p!["p"], default), ReadVec(p["n"], Vector3.UnitY)))] : []);
        var obj = SurfaceObject.Create(shape, placement, (string?)spec["name"]);
        bus.Execute(new AddObjectCommand(layer, obj), origin);
        if (values != null) SetParameters(bus, obj, values, origin);
        return obj;
    }
    /// <summary>Sets the values of an object that is not in the document yet (no undo step needed).</summary>
    public static void Initialize(SurfaceObject obj, JsonObject values)
    {
        var project = Project.CreateDefault();
        var bus = new CommandBus(project);
        SetParameters(bus, obj, values, CommandOrigin.System);
    }
    static JsonArray Vec(Vector3 v) => new(Math.Round(v.X, 5), Math.Round(v.Y, 5), Math.Round(v.Z, 5));
    static Vector3 ReadVec(JsonNode? n, Vector3 fallback) => n is JsonArray { Count: 3 } a ? new(Num(a[0]!), Num(a[1]!), Num(a[2]!)) : fallback;

    public static MaskEffect AddMask(CommandBus bus, Layer layer, JsonObject spec, CommandOrigin origin)
    {
        var mask = MaskEffect.Create(TypeId(spec));
        bus.Execute(new AddMaskCommand(layer, mask), origin);
        ApplyMask(bus, mask, spec, origin);
        return mask;
    }

    public static void ApplyMask(CommandBus bus, MaskEffect mask, JsonObject spec, CommandOrigin origin)
    {
        if (spec["name"] is JsonValue n && (string?)n is { } name && name != mask.Name) bus.Execute(LayerCommands.Rename(mask, name), origin);
        if (spec["visible"] is JsonValue v) bus.Execute(LayerCommands.SetMaskVisible(mask, (bool)v), origin);
        if (spec["opacity"] is JsonValue o) bus.Execute(LayerCommands.SetMaskOpacity(mask, Num(o)), origin);
        if (spec["blend"] is JsonValue b) bus.Execute(LayerCommands.SetMaskBlend(mask, ParseEnum<MaskBlend>((string)b!, "mask blend")), origin);
        if (spec["parameters"] is JsonObject p) SetParameters(bus, MaskLinks.Source(mask), p, origin);
        if (spec.ContainsKey("breakup")) ApplyBreakup(bus, mask, spec["breakup"], origin);
    }

    /// <summary>"breakup": null removes it; an object with another type replaces it, otherwise it changes the existing one.</summary>
    static void ApplyBreakup(CommandBus bus, MaskEffect mask, JsonNode? node, CommandOrigin origin)
    {
        if (node == null) { if (mask.Breakup != null) bus.Execute(new SetBreakupCommand(mask, null), origin); return; }
        var spec = node as JsonObject ?? throw new ParameterException("'breakup' must be a mask effect object or null.");
        if (!mask.Type.HasSharedBlock || mask.Parent is MaskEffect) throw new ParameterException($"'{mask.Name}' takes no breakup.");
        if (spec["type"] != null && mask.Breakup?.Type.TypeId != TypeId(spec))
        {
            var breakup = MaskEffect.Create(TypeId(spec));
            if (!breakup.Type.CanBreakUp) throw new ParameterException($"'{breakup.Type.TypeId}' cannot be used as breakup.");
            bus.Execute(new SetBreakupCommand(mask, breakup), origin);
            // A breakup set on an effect without strength would be invisible.
            if (mask.Parameters.GetFloat(MaskTypes.Breakup) <= 0) bus.Execute(new SetParameterCommand(mask, MaskTypes.Breakup, 1f), origin);
        }
        ApplyMask(bus, mask.Breakup ?? throw new ParameterException("A breakup needs a 'type', for example 'sp.mask.noise'."), spec, origin);
    }

    static string TypeId(JsonObject spec)
    {
        var type = (string?)spec["type"] ?? throw new ParameterException("A mask effect needs a 'type', for example 'sp.mask.noise'.");
        return type.Contains('.') ? type : "sp.mask." + type;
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
        JsonArray a when d.Type == ParameterType.Color => new ColorRgba(Num(a[0]!), Num(a[1]!), Num(a[2]!), a.Count > 3 ? Num(a[3]!) : 1),
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        JsonValue v when v.TryGetValue<double>(out var x) => x,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        _ => node.ToJsonString(),
    };

    /// <summary>A number from parsed JSON (double) or from a spec built in memory (float, int).</summary>
    static float Num(JsonNode n) => n.AsValue() is var v && v.TryGetValue<double>(out var d) ? (float)d : v.TryGetValue<float>(out var f) ? f : v.TryGetValue<int>(out var i) ? i
        : throw new ParameterException($"Expected a number, got {n.ToJsonString()}.");

    static T ParseEnum<T>(string value, string what) where T : struct, Enum =>
        Enum.TryParse<T>(value, true, out var r) ? r : throw new ParameterException($"Unknown {what} '{value}'. Use one of: {string.Join(", ", Enum.GetNames<T>())}.");

    // ---------- Smart materials in the library ----------

    /// <summary>Layers as they go into a smart material: instances become copies of their source (an applied material has no source to point to).</summary>
    public static JsonArray SmartLayers(IEnumerable<Layer> layers) => new([.. layers.Select(l => (JsonNode?)FromLayer(l, [])).OfType<JsonNode>()]);

    /// <summary>Saves layers as a smart material: { name, description, layers: [...] }.</summary>
    public static string SaveSmartMaterial(string name, string description, IEnumerable<Layer> layers)
    {
        Directory.CreateDirectory(LibraryPaths.SmartMaterials);
        var file = Path.Combine(LibraryPaths.SmartMaterials, string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + ".json");
        var o = new JsonObject { ["name"] = name, ["description"] = description, ["layers"] = SmartLayers(layers) };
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
        // Older versions saved instances, which have no source outside their project.
        foreach (var instance in layers.OfType<JsonObject>().Where(l => (string?)l["type"] is "instance" or InstanceLayer.TypeIdValue).ToList()) layers.Remove(instance);
        foreach (var layer in layers.OfType<JsonObject>())
        {
            if (layer["layers"] is JsonArray children) DropOutdated(children);
            if (layer["masks"] is not JsonArray masks) continue;
            foreach (var mask in masks.OfType<JsonObject>().ToList())
                if (!DropOutdated(mask)) masks.Remove(mask);
        }
    }

    /// <summary>False if the mask type no longer exists.</summary>
    static bool DropOutdated(JsonObject mask)
    {
        var type = MaskTypes.All.FirstOrDefault(t => t.TypeId == (string?)mask["type"]);
        if (type == null) return false;
        if (mask["breakup"] is JsonObject breakup && !DropOutdated(breakup)) mask.Remove("breakup");
        if (mask["parameters"] is not JsonObject values) return true;
        foreach (var id in values.Select(v => v.Key).Where(id => !type.Schema.Contains(id)).ToList()) values.Remove(id);
        return true;
    }
}
