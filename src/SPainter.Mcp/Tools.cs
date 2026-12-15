using SPainter.Core.Config;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using SPainter.Application;
using SPainter.Application.Library;
using SPainter.Core.Commands;
using SPainter.Core.Document;
using SPainter.Core.Parameters;
using SPainter.Export;
using SPainter.Rendering;

namespace SPainter.Mcp;

/// <summary>Shared helpers: UI-thread access, one undo group per call, ids, errors with hints.</summary>
public abstract class ToolBase(IAppBridge app)
{
    protected IAppBridge App { get; } = app;
    protected static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    protected Task<string> Read(Func<EditorSession, JsonNode> read) => App.OnUi(() => Wrap(() => read(App.Session).ToJsonString(Json)));

    /// <summary>Runs a change as one undo group ("MCP: label") and returns the JSON the callback builds.</summary>
    protected Task<string> Change(string label, Func<EditorSession, JsonNode> change) => App.OnUi(() => Wrap(() =>
    {
        var s = App.Session;
        using (s.Bus.BeginGroup("MCP: " + label)) return change(s).ToJsonString(Json);
    }));

    static string Wrap(Func<string> f)
    {
        try { return f(); }
        catch (ParameterException e) { throw new McpException(e.Message); }
        catch (InvalidOperationException e) { throw new McpException(e.Message); }
    }

    protected static T Find<T>(EditorSession s, string id, string what) where T : Node =>
        s.Project.Descendants().OfType<T>().FirstOrDefault(n => n.Id.Short == id || n.Id.Value.ToString() == id || n.Name.Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? throw new McpException($"No {what} '{id}'. Existing: {string.Join(", ", s.Project.Descendants().OfType<T>().Select(n => $"{n.Name} ({n.Id.Short})"))}. Use project_state for ids.");

    protected static TextureSet SetByName(EditorSession s, string? name) => name == null ? s.ActiveTextureSet
        : s.Project.ActiveSets.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
          ?? throw new McpException($"No texture set '{name}'. Sets: {string.Join(", ", s.Project.ActiveSets.Select(t => t.Name))}.");

    protected static JsonObject Obj(string json) => JsonNode.Parse(json) as JsonObject ?? throw new McpException("Expected a JSON object.");

    protected static JsonObject LayerJson(Layer l)
    {
        var o = StackSpec.FromLayer(l);
        o["id"] = l.Id.Short;
        if (o["masks"] is JsonArray masks)
            for (var i = 0; i < masks.Count; i++)
            {
                masks[i]!["id"] = l.Masks[i].Id.Short;
                if (l.Masks[i].Breakup is { } b) masks[i]!["breakup"]!["id"] = b.Id.Short;
            }
        if (l is GroupLayer g && o["layers"] is JsonArray kids) for (var i = 0; i < kids.Count; i++) kids[i] = LayerJson(g.Layers[i]);
        return o;
    }

    protected static JsonObject SchemaJson(ParameterSchema schema)
    {
        var o = new JsonObject();
        foreach (var d in schema.Parameters)
        {
            var p = new JsonObject { ["type"] = d.Type.ToString().ToLowerInvariant(), ["default"] = Default(d.Default), ["description"] = d.Description };
            if (d.Min != null) p["min"] = d.Min;
            if (d.Max != null) p["max"] = d.Max;
            if (d.EnumValues.Count > 0) p["values"] = new JsonArray([.. d.EnumValues.Select(v => (JsonNode)v)]);
            o[d.Id] = p;
        }
        return o;
    }

    static JsonNode? Default(object v) => v switch { ColorRgba c => c.ToSrgbHex(), float f => f, int i => i, bool b => b, string s => s, _ => null };
}

[McpServerToolType]
public sealed class ProjectTools(IAppBridge app) : ToolBase(app)
{
    [McpServerTool(Name = "app_capabilities", ReadOnly = true), Description("Everything you can build: layer types, mask generators and filters with their parameter schemas, blend modes, export templates, view modes. Call this first.")]
    public Task<string> Capabilities() => App.OnUi(() => new JsonObject
    {
        ["layerTypes"] = new JsonObject { ["fill"] = new JsonObject { ["parameters"] = SchemaJson(FillLayer.Schema), ["note"] = "use* booleans choose the channels the layer writes" }, ["group"] = "Folder. Children blend through the group's mask and opacity." },
        ["maskTypes"] = new JsonArray([.. MaskTypes.All.Where(t => t.Category != MaskCategory.Hidden).Select(t => (JsonNode)new JsonObject
        {
            ["type"] = t.TypeId, ["name"] = t.DisplayName, ["category"] = t.Category.ToString(), ["description"] = t.Description,
            ["parameters"] = SchemaJson(new ParameterSchema([.. t.Schema.Parameters.Where(d => !MaskTypes.SharedIds.Contains(d.Id))])),
            // Shared settings: listed once below, only the defaults that differ per type here.
            ["defaults"] = new JsonObject(t.Schema.Parameters.Where(d => d.Id is MaskTypes.Invert or MaskTypes.Contrast or MaskTypes.Breakup && d.Default is not (false or 0f)).Select(d => KeyValuePair.Create(d.Id, (JsonNode?)(d.Default is bool b ? JsonValue.Create(b) : JsonValue.Create((float)d.Default))))),
        })]),
        ["sharedMaskParameters"] = SchemaJson(new ParameterSchema([.. MaskTypes.Get("sp.mask.noise").Schema.Parameters.Where(d => MaskTypes.SharedIds.Contains(d.Id))])),
        ["layerBlendModes"] = new JsonArray([.. Enum.GetNames<BlendMode>().Select(n => (JsonNode)n)]),
        ["maskBlendModes"] = new JsonArray([.. Enum.GetNames<MaskBlend>().Select(n => (JsonNode)n)]),
        ["maskRules"] = "A layer without mask effects is fully visible. The first effect is the generator and defines the mask (its blend is ignored); further effects apply on top (Multiply, Subtract, Max, ...). Every generator has invert, contrast and balance built in; pattern generators also warp, rotation and stretch. Its breakup is another generator: set \"breakup\": {type, parameters} on the effect (all settings of that generator, also own images with sp.mask.texture) and breakupAmount for the strength. Use those instead of extra Invert or Levels effects.",
        ["rules"] = new JsonArray(
            "Keep the stack small: usually 4 to 8 layers per texture set. One layer per material or visible effect.",
            "No dead layers: nothing hidden, with opacity 0 or without a channel.",
            "Use the built-in invert, contrast, balance, breakup and warp of the generator instead of extra effects.",
            "Details shared by several texture sets: build them once in a group and add them with layer_instance.",
            "Finish with stack_cleanup (first as dry run)."),
        ["exportTemplates"] = new JsonArray([.. ExportTemplates.Load(LibraryPaths.ExportTemplates).Select(t => (JsonNode)new JsonObject { ["id"] = t.Id, ["name"] = t.Name, ["description"] = t.Description })]),
        ["viewModes"] = new JsonArray([.. Enum.GetNames<ViewMode>().Select(n => (JsonNode)n)]),
        ["specFormat"] = "Layer spec: {name, type: fill|group, visible, opacity, blend, parameters:{id:value}, masks:[{type, blend, opacity, parameters}], layers:[...]}. Colors as sRGB hex.",
    }.ToJsonString(Json));

    [McpServerTool(Name = "project_state", ReadOnly = true), Description("The open project: file, mesh and parts, texture sets with the full layer tree (ids, parameters, masks), selection, undo state.")]
    public Task<string> State([Description("Only the layers of this texture set (shorter answer).")] string? set = null) => Read(s => new JsonObject
    {
        ["file"] = s.FilePath, ["unsaved"] = s.IsDirty,
        ["mesh"] = new JsonObject
        {
            ["path"] = s.Project.Mesh.IsDefaultMesh ? "(default preview mesh)" : s.Project.Mesh.SourcePath,
            ["triangles"] = s.Project.Mesh.Model.Parts.Sum(p => p.Indices.Length / 3),
            ["parts"] = new JsonArray([.. s.Project.Mesh.Parts.Select(p => (JsonNode)new JsonObject { ["name"] = p.Name, ["visible"] = p.Visible })]),
        },
        ["textureSets"] = new JsonArray([.. s.Project.ActiveSets.Where(t => set == null || t == SetByName(s, set)).Select(t => (JsonNode)new JsonObject
        {
            ["name"] = t.Name, ["resolution"] = t.Resolution, ["active"] = t == s.ActiveTextureSet,
            ["layers"] = new JsonArray([.. Enumerable.Reverse(t.Stack.Layers).Select(l => (JsonNode)LayerJson(l))]),
        })]),
        ["layerOrder"] = "Layers are listed top first, like the Layers panel.",
        ["workflow"] = s.Project.Workflow.ToString(),
        ["selectedLayer"] = s.ActiveLayer?.Id.Short,
        ["undo"] = s.Bus.UndoLabel, ["redo"] = s.Bus.RedoLabel,
        ["export"] = new JsonObject { ["folder"] = s.Project.ExportFolder, ["template"] = s.Project.ExportTemplateId },
    });

    [McpServerTool(Name = "project_set_workflow"), Description("Switches the open project between the Metallic and the Specular material workflow. Layer values are converted; one undo step.")]
    public Task<string> SetWorkflow(MaterialWorkflow workflow) => App.OnUi(() =>
    {
        WorkflowCommands.Switch(App.Session.Bus, workflow, CommandOrigin.Mcp);
        return $"Workflow: {App.Session.Project.Workflow}";
    });

    [McpServerTool(Name = "project_new"), Description("Starts a new project on the default preview mesh. Unsaved changes are lost unless saved first.")]
    public Task<string> New([Description("Material workflow: Metallic (base color + metallic) or Specular (albedo + specular color).")] MaterialWorkflow workflow = MaterialWorkflow.Metallic) => App.OnUi(() =>
    {
        App.ReplaceSession(EditorSession.CreateDefault(workflow: workflow));
        return "New project on the default preview mesh.";
    });

    [McpServerTool(Name = "project_open"), Description("Opens a .spt project file.")]
    public async Task<string> Open([Description("Full path of the .spt file")] string path)
    {
        if (!File.Exists(path)) throw new McpException($"File not found: {path}");
        var loaded = await Task.Run(() => EditorSession.Read(path, App.MeshCacheDir));
        // The session (and its command bus) must be created on the UI thread.
        return await App.OnUi(() => { App.ReplaceSession(EditorSession.FromLoaded(path, loaded)); return loaded.Warnings.Count == 0 ? $"Opened {path}" : $"Opened {path}. Warnings: {string.Join(" ", loaded.Warnings)}"; });
    }

    [McpServerTool(Name = "project_save"), Description("Saves the project. Without a path it saves to the current file.")]
    public Task<string> Save([Description("Full path ending in .spt. Optional when the project has a file.")] string? path = null) => App.OnUiAsync(async () =>
    {
        if (path == null && App.Session.FilePath == null) throw new McpException("The project has no file yet. Pass a path ending in .spt.");
        await App.Session.SaveAsync(path);
        return $"Saved {App.Session.FilePath}";
    });

    [McpServerTool(Name = "mesh_load"), Description("Loads an FBX, OBJ, glTF or GLB mesh. Texture sets follow its material slots. The file is watched and reloads on change.")]
    public async Task<string> MeshLoad([Description("Full path of the mesh file")] string path)
    {
        var ok = await App.OnUiAsync(() => App.Session.ImportMeshAsync(path, "MCP: Load Mesh", CommandOrigin.Mcp));
        if (!ok) throw new McpException($"Could not load '{path}'. Check the app log for details.");
        App.FrameModel();
        return await State();
    }

    [McpServerTool(Name = "mesh_part_set_visible"), Description("Shows or hides a mesh part in the viewport.")]
    public Task<string> PartVisible(string part, bool visible) => Change("Part Visibility", s =>
    {
        var p = s.Project.Mesh.Parts.FirstOrDefault(x => x.Name.Equals(part, StringComparison.OrdinalIgnoreCase))
                ?? throw new McpException($"No part '{part}'. Parts: {string.Join(", ", s.Project.Mesh.Parts.Select(x => x.Name))}.");
        s.Bus.Execute(LayerCommands.SetPartVisible(p, visible), CommandOrigin.Mcp);
        return new JsonObject { ["part"] = p.Name, ["visible"] = p.Visible };
    });

    [McpServerTool(Name = "textureset_select"), Description("Makes a texture set active (the Layers panel shows it).")]
    public Task<string> SetSelect(string name) => App.OnUi(() => { var t = SetByName(App.Session, name); App.Session.SelectTextureSet(t); return $"Active texture set: {t.Name}"; });

    [McpServerTool(Name = "textureset_set_resolution"), Description("Map size of a texture set: 512, 1024, 2048, 4096 or 8192 (8192 needs about four times the video memory of 4096).")]
    public Task<string> SetResolution(int size, [Description("Texture set name. Default: active set.")] string? set = null) => Change("Resolution", s =>
    {
        var t = SetByName(s, set);
        s.Bus.Execute(LayerCommands.SetResolution(t, size), CommandOrigin.Mcp);
        return new JsonObject { ["set"] = t.Name, ["resolution"] = t.Resolution };
    });

    [McpServerTool(Name = "history_undo"), Description("Undoes the last step (an MCP call is one step).")]
    public Task<string> Undo() => App.OnUi(() => App.Session.Bus.Undo() ? $"Undone. Next undo: {App.Session.Bus.UndoLabel ?? "nothing"}" : "Nothing to undo.");

    [McpServerTool(Name = "history_redo"), Description("Redoes the last undone step.")]
    public Task<string> Redo() => App.OnUi(() => App.Session.Bus.Redo() ? "Redone." : "Nothing to redo.");

    [McpServerTool(Name = "history_list", ReadOnly = true), Description("Undo history, oldest first.")]
    public Task<string> History() => App.OnUi(() => string.Join("\n", App.Session.Bus.UndoLabels));
}

[McpServerToolType]
public sealed class LayerTools(IAppBridge app) : ToolBase(app)
{
    [McpServerTool(Name = "layer_add"), Description("Adds a layer from a spec (see app_capabilities.specFormat), including masks and children. Returns the new layer with ids.")]
    public Task<string> Add(
        [Description("Layer spec as JSON, e.g. {\"name\":\"Rust\",\"type\":\"fill\",\"parameters\":{\"baseColor\":\"#8B4513\",\"roughness\":0.8},\"masks\":[{\"type\":\"sp.mask.dirt\"}]}")] string spec,
        [Description("Texture set name. Default: active set.")] string? set = null,
        [Description("Id of a group to add into. Default: top level.")] string? parentId = null,
        [Description("Position from the bottom (0 = bottom). Default: top.")] int index = -1) => Change("Add Layer", s =>
    {
        ILayerContainer container = parentId != null ? Find<GroupLayer>(s, parentId, "group") : SetByName(s, set).Stack;
        return LayerJson(StackSpec.AddLayer(s.Bus, container, Obj(spec), CommandOrigin.Mcp, index));
    });

    [McpServerTool(Name = "stack_build"), Description("Builds a whole layer stack (a material) in one undo step. Layers are given bottom first. With replace=true the existing layers of the set are removed first.")]
    public Task<string> Build(
        [Description("JSON array of layer specs, bottom first.")] string layers,
        [Description("Texture set name. Default: active set.")] string? set = null,
        bool replace = false) => Change("Build Stack", s =>
    {
        var t = SetByName(s, set);
        var specs = JsonNode.Parse(layers) as JsonArray ?? throw new McpException("Expected a JSON array of layer specs.");
        if (replace) foreach (var l in t.Stack.Layers.ToList()) s.Bus.Execute(new RemoveLayerCommand(l), CommandOrigin.Mcp);
        var added = specs.OfType<JsonObject>().Select(spec => StackSpec.AddLayer(s.Bus, t.Stack, spec, CommandOrigin.Mcp)).ToList();
        var result = new JsonObject { ["set"] = t.Name, ["added"] = new JsonArray([.. added.Select(l => (JsonNode)LayerJson(l))]) };
        var orphans = s.Project.Descendants().OfType<InstanceLayer>().Where(i => Instances.Find(s.Project, i.SourceId) == null).Select(i => $"{i.Name} ({i.Id.Short})").ToList();
        if (orphans.Count > 0) result["warning"] = "These instances lost their source: " + string.Join(", ", orphans);
        return result;
    });

    [McpServerTool(Name = "layer_set"), Description("Changes a layer: any of name, visible, opacity, blend, parameters (partial). Example: {\"opacity\":0.5,\"parameters\":{\"roughness\":0.2}}")]
    public Task<string> Set(string layerId, [Description("Partial layer spec as JSON")] string changes) => Change("Set Layer", s =>
    {
        var l = Find<Layer>(s, layerId, "layer");
        StackSpec.ApplyLayer(s.Bus, l, Obj(changes), CommandOrigin.Mcp);
        return LayerJson(l);
    });

    [McpServerTool(Name = "layer_remove"), Description("Removes a layer (and its children).")]
    public Task<string> Remove(string layerId) => Change("Remove Layer", s =>
    {
        var l = Find<Layer>(s, layerId, "layer");
        s.Bus.Execute(new RemoveLayerCommand(l), CommandOrigin.Mcp);
        return new JsonObject { ["removed"] = l.Name };
    });

    [McpServerTool(Name = "layer_move"), Description("Moves a layer to a position inside its stack or group (0 = bottom).")]
    public Task<string> Move(string layerId, int index) => Change("Move Layer", s =>
    {
        var l = Find<Layer>(s, layerId, "layer");
        s.Bus.Execute(new MoveLayerCommand(l, index), CommandOrigin.Mcp);
        return LayerJson(l);
    });

    [McpServerTool(Name = "layer_select"), Description("Selects a layer in the UI (Properties panel shows it).")]
    public Task<string> Select(string layerId) => App.OnUi(() => { var l = Find<Layer>(App.Session, layerId, "layer"); App.Session.Select(l); return $"Selected {l.Name}"; });

    [McpServerTool(Name = "mask_add"), Description("Adds a mask effect on top of a layer's mask stack. Example spec: {\"type\":\"sp.mask.edgeWear\",\"blend\":\"Subtract\",\"parameters\":{\"amount\":0.6}}")]
    public Task<string> MaskAdd(string layerId, string spec) => Change("Add Mask", s =>
    {
        var l = Find<Layer>(s, layerId, "layer");
        StackSpec.AddMask(s.Bus, l, Obj(spec), CommandOrigin.Mcp);
        return LayerJson(l);
    });

    [McpServerTool(Name = "mask_set"), Description("Changes a mask effect: any of visible, opacity, blend, parameters (partial), breakup (a mask effect with type and parameters, or null).")]
    public Task<string> MaskSet(string maskId, string changes) => Change("Set Mask", s =>
    {
        var m = Find<MaskEffect>(s, maskId, "mask effect");
        StackSpec.ApplyMask(s.Bus, m, Obj(changes), CommandOrigin.Mcp);
        return LayerJson((Layer)(m.Parent is MaskEffect owner ? owner.Parent : m.Parent)!);
    });

    [McpServerTool(Name = "mask_remove"), Description("Removes a mask effect.")]
    public Task<string> MaskRemove(string maskId) => Change("Remove Mask", s =>
    {
        var m = Find<MaskEffect>(s, maskId, "mask effect");
        var owner = m.Parent as MaskEffect;
        var layer = (Layer)(owner != null ? owner.Parent : m.Parent)!;
        s.Bus.Execute(owner != null ? new SetBreakupCommand(owner, null) : new RemoveMaskCommand(m), CommandOrigin.Mcp);
        return LayerJson(layer);
    });

    [McpServerTool(Name = "smartmaterial_list", ReadOnly = true), Description("Smart materials in the user library.")]
    public Task<string> SmartList() => Task.FromResult(new JsonArray([.. StackSpec.ListSmartMaterials().Select(m => (JsonNode)new JsonObject { ["name"] = m.Name, ["description"] = m.Description })]).ToJsonString(Json));

    [McpServerTool(Name = "smartmaterial_save"), Description("Saves layers of a texture set as a smart material in the library (all layers, or the given ids).")]
    public Task<string> SmartSave(string name, string description = "", [Description("Comma-separated layer ids. Default: whole stack.")] string? layerIds = null, string? set = null) => Read(s =>
    {
        var t = SetByName(s, set);
        var layers = layerIds == null ? t.Stack.Layers : layerIds.Split(',').Select(id => Find<Layer>(s, id.Trim(), "layer")).ToList();
        return new JsonObject { ["saved"] = StackSpec.SaveSmartMaterial(name, description, layers) };
    });

    [McpServerTool(Name = "smartmaterial_apply"), Description("Adds the layers of a library smart material on top of a texture set.")]
    public Task<string> SmartApply(string name, string? set = null) => Change("Apply Smart Material", s =>
    {
        var t = SetByName(s, set);
        var added = StackSpec.LoadSmartMaterial(name).OfType<JsonObject>().Select(spec => StackSpec.AddLayer(s.Bus, t.Stack, spec, CommandOrigin.Mcp)).ToList();
        return new JsonObject { ["added"] = new JsonArray([.. added.Select(l => (JsonNode)LayerJson(l))]) };
    });
}

[McpServerToolType]
public sealed class LibraryTools(IAppBridge app) : ToolBase(app)
{
    [McpServerTool(Name = "library_search", ReadOnly = true), Description("Searches the library by name. kind: SmartMaterial, Material, TextureSet, Brush, Alpha or Hdri (omit for all). Returns name, kind, description and for texture sets the found maps.")]
    public Task<string> Search(string? query = null, string? kind = null, int limit = 50) => App.OnUi(() =>
    {
        LibraryKind? k = kind == null ? null : Enum.TryParse<LibraryKind>(kind, true, out var parsed) ? parsed : throw new McpException($"Unknown kind '{kind}'. Kinds: {string.Join(", ", Enum.GetNames<LibraryKind>())}.");
        var hits = App.Library.Items
            .Where(i => k == null || i.Kind == k)
            .Where(i => string.IsNullOrWhiteSpace(query) || i.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || i.Description.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(Math.Clamp(limit, 1, 500))
            .Select(i =>
            {
                var o = new JsonObject { ["name"] = i.Name, ["kind"] = i.Kind.ToString(), ["description"] = i.Description, ["builtIn"] = i.BuiltIn };
                if (i.Maps.Count > 0) o["maps"] = new JsonArray([.. i.Maps.Keys.Select(m => (JsonNode)m)]);
                return (JsonNode)o;
            });
        return new JsonArray([.. hits]).ToJsonString(Json);
    });

    [McpServerTool(Name = "library_apply"), Description("Applies a library entry. Smart materials, materials and texture sets become layers on top of a texture set (projection UV or Triplanar for texture sets); brushes and alphas go to the brush; HDRIs light the viewport.")]
    public async Task<string> Apply(string name, string? kind = null, string? set = null, string projection = "UV")
    {
        var item = await App.OnUi(() => App.Library.Items.FirstOrDefault(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && (kind == null || i.Kind.ToString().Equals(kind, StringComparison.OrdinalIgnoreCase))))
                   ?? throw new McpException($"No library entry '{name}'. Use library_search.");
        switch (item.Kind)
        {
            case LibraryKind.Brush or LibraryKind.Alpha:
                await App.OnUi(() => { App.SetBrush(new JsonObject { [item.Kind == LibraryKind.Brush ? "preset" : "alpha"] = item.Name }.ToJsonString()); return 0; });
                return App.BrushJson();
            case LibraryKind.Hdri:
                return await App.SetEnvironmentAsync(item.Name) ? $"Environment: {item.Name}" : throw new McpException("HDRI could not be loaded.");
            default:
                return await Change($"Apply {item.Name}", s =>
                {
                    var spec = item.LayerSpec(projection) ?? throw new McpException("Entry has no layers.");
                    return LayerJson(StackSpec.AddLayer(s.Bus, SetByName(s, set).Stack, spec, CommandOrigin.Mcp));
                });
        }
    }

    [McpServerTool(Name = "layer_instance"), Description("Adds an instance of a fill layer, paint layer or group on top of a texture set: same content (follows the source), own mask and opacity. Build shared details once as a group and instance it into every other texture set instead of rebuilding them.")]
    public Task<string> Instance(string sourceId, string? set = null) => Change("Add Instance", s =>
    {
        var src = Find<Layer>(s, sourceId, "layer");
        if (!Instances.CanBeSource(src)) throw new McpException("Only fill layers, paint layers and groups can be instanced.");
        var stack = SetByName(s, set).Stack;
        if (Instances.WouldRecurse(s.Project, src, stack)) throw new McpException("A group cannot contain an instance of itself.");
        var inst = InstanceLayer.Create(src);
        s.Bus.Execute(new AddLayerCommand(stack, inst, stack.Layers.Count), CommandOrigin.Mcp);
        var result = LayerJson(inst);
        if (Project.SetOf(src) != Project.SetOf(inst) && Instances.HasPainting(s.Project, src)) result["warning"] = "The source contains hand painting, which follows its own UVs and will not fit this texture set.";
        return result;
    });

    [McpServerTool(Name = "stack_cleanup"), Description("Lists layers and mask effects without any visible result (hidden, opacity 0, no channel, empty group, instance without source, hidden effect) and removes them with dryRun=false. Anchor layers and instance sources stay. Call it when you are done building.")]
    public Task<string> Cleanup([Description("Texture set name. Default: all sets.")] string? set = null, bool dryRun = true) => Change("Clean Up", s =>
    {
        var result = new JsonArray();
        foreach (var t in set == null ? [.. s.Project.ActiveSets] : new List<TextureSet> { SetByName(s, set) })
        {
            var items = StackCleanup.Find(s.Project, t);
            foreach (var i in items) result.Add((JsonNode)new JsonObject { ["set"] = t.Name, ["id"] = i.Node.Id.Short, ["name"] = i.Node.Name, ["reason"] = i.Reason });
            if (!dryRun) StackCleanup.Apply(s.Bus, items, CommandOrigin.Mcp);
        }
        return new JsonObject { ["removed"] = !dryRun, ["items"] = result };
    });
}

/// <summary>Read-only MCP resources: the project tree and the capabilities, for clients that prefer resources.</summary>
[McpServerResourceType]
public sealed class ProjectResources(IAppBridge app)
{
    [McpServerResource(UriTemplate = "spainter://project", Name = "project", MimeType = "application/json"), Description("The open project (same as project_state).")]
    public Task<string> Project() => new ProjectTools(app).State();

    [McpServerResource(UriTemplate = "spainter://capabilities", Name = "capabilities", MimeType = "application/json"), Description("Layer types, masks, blend modes, export templates (same as app_capabilities).")]
    public Task<string> Capabilities() => new ProjectTools(app).Capabilities();

    [McpServerResource(UriTemplate = "spainter://library", Name = "library", MimeType = "application/json"), Description("All library entries.")]
    public Task<string> Library() => new LibraryTools(app).Search(limit: 500);
}

[McpServerToolType]
public sealed class ViewportTools(IAppBridge app) : ToolBase(app)
{
    [McpServerTool(Name = "viewport_screenshot", ReadOnly = true), Description("Renders the 3D viewport offscreen and returns a PNG. Use it to check your material.")]
    public async Task<IEnumerable<AIContent>> Screenshot(int width = 768, int height = 512, [Description("true = the 2D UV view of the active texture set (open the 2D View tab once)")] bool uv = false)
    {
        width = Math.Clamp(width, 64, AppConfig.Limits.Images.ScreenshotMax); height = Math.Clamp(height, 64, AppConfig.Limits.Images.ScreenshotMax);
        var png = await App.OnUi(() => uv ? App.RenderUvPng(width, height) : App.RenderPng(width, height))
                  ?? throw new McpException(uv ? "The 2D view is not ready. Open the 2D View tab once." : "The viewport is not ready yet. Open the 3D View.");
        return [new TextContent($"Viewport {width}x{height}"), new DataContent(png, "image/png")];
    }

    [McpServerTool(Name = "viewport_set_camera"), Description("Orbit camera. Angles in degrees. Omit values to keep them. frame=true centers the model first.")]
    public Task<string> Camera(float? yaw = null, float? pitch = null, float? distance = null, bool frame = false) => App.OnUi(() =>
    {
        if (frame) App.FrameModel();
        var c = App.Camera ?? throw new McpException("The viewport is not ready yet.");
        if (yaw != null) c.Yaw = yaw.Value * MathF.PI / 180;
        if (pitch != null) c.Pitch = Math.Clamp(pitch.Value, -85, 85) * MathF.PI / 180;
        if (distance != null) c.Distance = Math.Clamp(distance.Value, 0.05f, 1000);
        App.RequestFrame();
        return $"yaw {c.Yaw * 180 / MathF.PI:0} pitch {c.Pitch * 180 / MathF.PI:0} distance {c.Distance:0.##}";
    });

    [McpServerTool(Name = "viewport_set_view"), Description("What the viewport shows: Material (lit) or one channel/bake map, e.g. Roughness, Curvature, AmbientOcclusion.")]
    public Task<string> View(string mode) => App.OnUi(() =>
    {
        if (!Enum.TryParse<ViewMode>(mode, true, out var m)) throw new McpException($"Unknown view '{mode}'. Use: {string.Join(", ", Enum.GetNames<ViewMode>())}.");
        (App.Viewport ?? throw new McpException("The viewport is not ready yet.")).View = m;
        App.RequestFrame();
        return $"View: {m}";
    });

    [McpServerTool(Name = "viewport_set_lighting"), Description("Viewport look (saved like the toolbar controls, viewport only, not exported): sun on/off, intensity and direction, exposure, tonemapper (None, Neutral, Aces), ground shadow and baked AO. Omitted values stay.")]
    public Task<string> Lighting(bool? sun = null, float? sunIntensity = null, [Description("Sun direction around the model in degrees.")] float? sunAzimuth = null,
        [Description("Exposure in stops.")] float? exposure = null, string? tonemapper = null, bool? shadowCatcher = null, bool? ao = null) => App.OnUi(() =>
    {
        try { return App.SetLighting(sun, sunIntensity, sunAzimuth, exposure, tonemapper, shadowCatcher, ao); }
        catch (ArgumentException e) { throw new McpException(e.Message); }
    });

    [McpServerTool(Name = "viewport_set_environment"), Description("Lighting environment: a built-in sky or an HDRI from the HDRI library folder.")]
    public async Task<string> Environment(string name)
    {
        var ok = await App.OnUiAsync(() => App.SetEnvironmentAsync(name));
        return ok ? $"Environment: {name}" : throw new McpException($"Unknown environment '{name}'. Available: {string.Join(", ", App.Environments)}.");
    }
}

[McpServerToolType]
public sealed class ExportTools(IAppBridge app) : ToolBase(app)
{
    [McpServerTool(Name = "export_run"), Description("Exports all texture sets with a template into a folder (for Unity: a folder inside Assets). Unchanged maps are skipped. Saves folder and template as the Quick Export settings.")]
    public Task<string> Run([Description("Template id, e.g. unity-urp-lit or basic-pbr. Default: project setting.")] string? template = null,
        [Description("Full target folder path. Default: project setting.")] string? folder = null) => App.OnUiAsync(async () =>
    {
        var s = App.Session;
        var id = template ?? s.Project.ExportTemplateId;
        var t = ExportTemplates.Load(LibraryPaths.ExportTemplates).FirstOrDefault(x => x.Id == id)
                ?? throw new McpException($"Unknown template '{id}'. Use: {string.Join(", ", ExportTemplates.Load(LibraryPaths.ExportTemplates).Select(x => x.Id))}.");
        if (t.Workflow != s.Project.Workflow) throw new McpException($"Template '{id}' is for the {t.Workflow} workflow, the project follows {s.Project.Workflow}.");
        var target = folder ?? s.Project.ExportFolder;
        if (string.IsNullOrWhiteSpace(target) || !Path.IsPathFullyQualified(target)) throw new McpException("Pass a full folder path (the project has no export folder yet).");
        using (s.Bus.BeginGroup("MCP: Export Settings"))
        {
            if (s.Project.ExportFolder != target) s.Bus.Execute(LayerCommands.SetExportFolder(s.Project, target), CommandOrigin.Mcp);
            if (s.Project.ExportTemplateId != t.Id) s.Bus.Execute(LayerCommands.SetExportTemplate(s.Project, t.Id), CommandOrigin.Mcp);
        }
        var engine = App.Engine ?? throw new McpException("The GPU is not ready yet. Open the 3D View.");
        var report = await new Exporter(engine, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance).ExportAsync(s.Project, t, target);
        return new JsonObject { ["folder"] = target, ["template"] = t.Id, ["report"] = report.ToString(), ["files"] = new JsonArray([.. report.Files.Select(f => (JsonNode)f)]) }.ToJsonString(Json);
    });
}

[McpServerToolType]
public sealed class PaintTools(IAppBridge app) : ToolBase(app)
{
    [McpServerTool(Name = "brush_get", ReadOnly = true), Description("Current brush: size (screen px), hardness, flow, opacity, spacing, alpha, color (sRGB hex), roughness, metallic, height, emission, use* channel switches, symmetry, fill mode.")]
    public Task<string> Get() => App.OnUi(App.BrushJson);

    [McpServerTool(Name = "brush_set"), Description("Changes the brush (partial JSON, same keys as brush_get), e.g. {\"size\":60,\"color\":\"#8B4513\",\"useHeight\":true,\"height\":0.5}.")]
    public Task<string> Set(string changes) => App.OnUi(() => { App.SetBrush(changes); return App.BrushJson(); });

    [McpServerTool(Name = "paint_stroke"), Description("Paints a stroke on the selected paint layer or paint mask (select one with layer_select or add a paint layer with layer_add type 'paint'). Points are viewport coordinates 0..1 from the top-left, as seen in viewport_screenshot. One undo step.")]
    public Task<string> Stroke(
        [Description("JSON array of [x, y] or [x, y, pressure], e.g. [[0.4,0.5],[0.5,0.5]]. Several strokes: an array of such arrays (one undo step).")] string points,
        bool erase = false,
        [Description("Brush changes for this and later strokes (partial JSON like brush_set).")] string? brush = null,
        [Description("true = points are UV coordinates (v up) of the active texture set; brush size = diameter in texels of a 1K map.")] bool uv = false) => App.OnUi(() =>
    {
        var arr = JsonNode.Parse(points) as JsonArray ?? throw new McpException("Expected a JSON array of points.");
        if (brush != null) App.SetBrush(brush);
        var strokes = arr.Count > 0 && arr[0] is JsonArray first && first.Count > 0 && first[0] is JsonArray ? arr.OfType<JsonArray>().ToList() : [arr];
        using var group = App.Session.Bus.BeginGroup("MCP: Paint Strokes");
        var result = "";
        foreach (var stroke in strokes)
            {
            List<(float, float, float)> line = [.. stroke.OfType<JsonArray>().Select(p => ((float)(double)p[0]!, (float)(double)p[1]!, p.Count > 2 ? (float)(double)p[2]! : 1f))];
            result = uv ? App.PaintUvStroke(line, erase) : App.PaintStroke(line, erase);
        }
        return strokes.Count > 1 ? $"{strokes.Count} strokes. {result}" : result;
    });

    [McpServerTool(Name = "paint_particles"), Description("Particle brush on the selected paint layer or mask: bursts at viewport points that run down the surface and leave trails. Brush size = burst area, brush color/material = what they leave. Set particles (Spray, Rain, Drips, Sparks), particleAmount, particleGravity, particleLength with brush.")]
    public Task<string> Particles([Description("JSON array of [x, y] points")] string points, [Description("Brush changes (partial JSON like brush_set), e.g. {\"particles\":\"Drips\",\"color\":\"#5A2A10\"}")] string? brush = null) => App.OnUi(() =>
    {
        var arr = JsonNode.Parse(points) as JsonArray ?? throw new McpException("Expected a JSON array of points.");
        if (brush != null) App.SetBrush(brush);
        return App.Spray([.. arr.OfType<JsonArray>().Select(p => ((float)(double)p[0]!, (float)(double)p[1]!))]);
    });

    [McpServerTool(Name = "paint_clone"), Description("Copies color, roughness and metallic from around one viewport point along a stroke (like Ctrl+click and paint with the clone tool). Needs a selected paint layer.")]
    public Task<string> Clone([Description("[x, y] to copy from")] string from, [Description("JSON array of [x, y] points to paint")] string points) => App.OnUi(() =>
    {
        var f = JsonNode.Parse(from) as JsonArray ?? throw new McpException("Expected [x, y].");
        var arr = JsonNode.Parse(points) as JsonArray ?? throw new McpException("Expected a JSON array of points.");
        return App.CloneStroke((float)(double)f[0]!, (float)(double)f[1]!, [.. arr.OfType<JsonArray>().Select(p => ((float)(double)p[0]!, (float)(double)p[1]!, 1f))]);
    });

    [McpServerTool(Name = "paint_smudge"), Description("Pulls the paint of the selected paint layer or mask along a stroke (smear).")]
    public Task<string> Smudge([Description("JSON array of [x, y] viewport points")] string points) => App.OnUi(() =>
    {
        var arr = JsonNode.Parse(points) as JsonArray ?? throw new McpException("Expected a JSON array of points.");
        return App.SmudgeStroke([.. arr.OfType<JsonArray>().Select(p => ((float)(double)p[0]!, (float)(double)p[1]!, 1f))]);
    });

    [McpServerTool(Name = "paint_stencil"), Description("Image fixed on the screen that later paint_stroke calls reveal. Position and height are in half viewport heights from the center (y up). Empty path removes it.")]
    public Task<string> Stencil(string path, float size = 0.5f, float x = 0, float y = 0) => App.OnUi(() => { App.SetStencil(path, size, x, y); return path.Length == 0 ? "Stencil removed." : "Stencil set."; });

    [McpServerTool(Name = "paint_fill"), Description("Polygon fill at a viewport point (0..1) with the brush material. The brush fill mode decides the scope: Part, Island, Triangle or TextureSet.")]
    public Task<string> Fill(float x, float y) => App.OnUi(() => App.PaintFill(x, y));
}

[McpServerToolType]
public sealed class ObjectTools(IAppBridge app) : ToolBase(app)
{
    [McpServerTool(Name = "object_add"), Description("Places an editable shape, decal or path on the model. Shapes: Rectangle, Circle, Polygon, Star, Ring, Line, Arrow, Image, Path. Points are viewport coordinates 0..1 (see viewport_screenshot); several points make several copies, or the corners of a Path. Without layerId every object gets a layer of its own.")]
    public Task<string> Add(
        [Description("JSON array of [x, y] viewport points")] string points,
        [Description("{\"name\":\"Rivet\",\"parameters\":{\"shape\":\"Circle\",\"size\":0.02,\"height\":0.4,\"metallic\":1,\"color\":\"#C0C0C0\"}}. Instead of a shape: {\"text\":\"07\"} or {\"decal\":\"Hardware / Rivet\"} (see decal_list). Parameters also: stretch, rotation, sides, round, inner, width, spacing, fill, outline, outlineColor, roughness, bevel, image, normalMap, mirror (None/X/Y/Z).")] string obj,
        [Description("Object layer id. Default: the selected or topmost object layer of the hit set, or a new one.")] string? layerId = null) => Change("Add Object", s =>
    {
        var arr = JsonNode.Parse(points) as JsonArray ?? throw new McpException("Expected a JSON array of points.");
        var hits = arr.OfType<JsonArray>().Select(p => App.PickSurface((float)(double)p[0]!, (float)(double)p[1]!)).ToList();
        if (hits.Count == 0 || hits.Any(h => h == null)) throw new McpException("A point does not hit the model (3D view).");
        var spec = Obj(obj);
        if ((string?)spec["decal"] is { } key)
        {
            var decal = DecalLibrary.All().FirstOrDefault(d => d.Key.Equals(key, StringComparison.OrdinalIgnoreCase) || d.Name.Equals(key, StringComparison.OrdinalIgnoreCase))
                ?? throw new McpException($"No decal '{key}'. Decals: {string.Join(", ", DecalLibrary.All().Select(d => d.Key))}.");
            var overrides = spec["parameters"] as JsonObject;
            var values = StackSpec.ObjectSpec(DecalLibrary.Create(decal, Placement.At(default, System.Numerics.Vector3.UnitY)))["parameters"]!.AsObject();
            foreach (var (id, value) in overrides ?? []) values[id] = value?.DeepClone();
            spec = new JsonObject { ["name"] = decal.Name, ["parameters"] = values.DeepClone() };
        }
        if ((string?)spec["text"] is { } text)
        {
            var (file, stretch) = App.RenderText(text);
            var values = spec["parameters"] as JsonObject ?? [];
            spec["parameters"] = values;
            values["shape"] = SurfaceObject.Image; values["image"] = file; values["stretch"] = stretch;
            spec["name"] ??= text;
        }
        var set = SetByName(s, hits[0]!.Value.Set);
        var target = layerId != null ? Find<ObjectLayer>(s, layerId, "object layer") : null;
        var path = (string?)spec["parameters"]?["shape"] == SurfaceObject.Path;
        var placements = path
            ? [new Placement(hits[0]!.Value.Position, hits[0]!.Value.Normal, [.. hits.Select(h => new PathPoint(h!.Value.Position, h.Value.Normal))])]
            : hits.Select(h => Placement.At(h!.Value.Position, h.Value.Normal)).ToList();
        // Without a layer every object gets one of its own.
        var added = placements.Select(at =>
        {
            var layer = target;
            if (layer == null)
            {
                layer = ObjectLayer.Create((string?)spec["name"] ?? (string?)spec["parameters"]?["shape"] ?? SurfaceObject.Circle);
                s.Bus.Execute(new AddLayerCommand(set.Stack, layer), CommandOrigin.Mcp);
            }
            return StackSpec.AddObject(s.Bus, layer, spec, CommandOrigin.Mcp, at);
        }).ToList();
        return new JsonObject { ["layer"] = ((ObjectLayer)added[^1].Parent!).Id.Short, ["set"] = set.Name, ["objects"] = new JsonArray([.. added.Select(o => (JsonNode)o.Id.Short)]) };
    });

    [McpServerTool(Name = "object_set"), Description("Changes parameters of an object (partial JSON, see object_add). With a point it also moves the object there.")]
    public Task<string> Set(string objectId, [Description("Parameters as JSON, e.g. {\"size\":0.05,\"rotation\":45}")] string? changes = null,
        [Description("[x, y] viewport point to move to")] string? moveTo = null) => Change("Set Object", s =>
    {
        var o = Find<SurfaceObject>(s, objectId, "object");
        if (changes != null) StackSpec.SetParameters(s.Bus, o, Obj(changes), CommandOrigin.Mcp);
        if (moveTo != null)
        {
            var p = JsonNode.Parse(moveTo) as JsonArray ?? throw new McpException("Expected [x, y].");
            var hit = App.PickSurface((float)(double)p[0]!, (float)(double)p[1]!) ?? throw new McpException("The point does not hit the model.");
            s.Bus.Execute(LayerCommands.SetPlacement(o, o.Placement with { Position = hit.Position, Normal = hit.Normal }), CommandOrigin.Mcp);
        }
        return StackSpec.ObjectSpec(o);
    });

    [McpServerTool(Name = "decal_list", ReadOnly = true), Description("Decal sets (built in and saved ones).")]
    public Task<string> Decals() => Task.FromResult(new JsonArray([.. DecalLibrary.All().Select(d => (JsonNode)d.Key)]).ToJsonString(Json));

    [McpServerTool(Name = "decal_save"), Description("Saves an object (with its images) as a decal in a set.")]
    public Task<string> SaveDecal(string objectId, string set, string? name = null) => App.OnUi(() =>
    {
        var o = Find<SurfaceObject>(App.Session, objectId, "object");
        return DecalLibrary.Save(o, set, name ?? o.Name);
    });

    [McpServerTool(Name = "object_remove"), Description("Removes an object from its layer.")]
    public Task<string> Remove(string objectId) => Change("Remove Object", s =>
    {
        var o = Find<SurfaceObject>(s, objectId, "object");
        s.Bus.Execute(new RemoveObjectCommand(o), CommandOrigin.Mcp);
        return new JsonObject { ["removed"] = o.Name };
    });

    [McpServerTool(Name = "layer_apply"), Description("Turns an object layer into a paint layer (same pixels, opacity, blend, masks), so it can be painted over. Undo brings the objects back.")]
    public Task<string> Apply(string layerId) => App.OnUi(() =>
    {
        var layer = Find<ObjectLayer>(App.Session, layerId, "object layer");
        var paint = App.ApplyObjects(layer) ?? throw new McpException("The viewport is not ready yet.");
        return new JsonObject { ["paintLayer"] = paint.Id.Short, ["name"] = paint.Name }.ToJsonString(Json);
    });
}

[McpServerToolType]
public sealed class BakeTools(IAppBridge app) : ToolBase(app)
{
    [McpServerTool(Name = "bake_run"), Description("Bakes mesh maps (normal, height, AO, bent normal, curvature, thickness, ID) for all texture sets. With highPoly the details come from that mesh; front/rear are cage distances in fractions of the model size (0.01 = 1%). aoDistance and curvatureRadius are fractions of the model size too. curvatureGain 0 = automatic contrast. smooth = denoise passes (0-4). Omitted values keep the project settings.")]
    public async Task<string> Run(string? highPoly = null, float? front = null, float? rear = null, int? aoSamples = null, float? aoDistance = null,
        float? aoBias = null, bool? aoUniform = null, bool? ignoreBackfaces = null, float? curvatureRadius = null, float? curvatureGain = null, int? smooth = null)
    {
        if (highPoly is { Length: > 0 } && !File.Exists(highPoly)) throw new McpException($"High poly not found: {highPoly}");
        await App.OnUi(() =>
        {
            var b = App.Session.Project.Bake;
            var v = b.Values;
            App.Session.Bus.Execute(LayerCommands.SetBake(b, new BakeValues(highPoly ?? v.HighPoly, front ?? v.Front, rear ?? v.Rear, aoSamples ?? v.AoSamples, aoDistance ?? v.AoDistance,
                aoBias ?? v.AoBias, aoUniform ?? v.AoUniform, ignoreBackfaces ?? v.IgnoreBackfaces, curvatureRadius ?? v.CurvatureRadius, curvatureGain ?? v.CurvatureGain, smooth ?? v.Smooth)), CommandOrigin.Mcp);
            App.StartBake();
            App.RequestFrame();
            return true;
        });
        // The high poly loads in the background; wait until the viewport has baked with it.
        for (var i = 0; i < 600 && await App.OnUi(() => App.BakeBusy); i++) await Task.Delay(100);
        await App.OnUi(() => { App.RenderPng(64, 64); return true; });
        return await App.OnUi(() => $"Baked. High poly: {(App.Session.Project.Bake.HighPolyPath.Length > 0 ? App.Session.Project.Bake.HighPolyPath : "none (low poly)")}. Check with viewport_set_view Normal, AmbientOcclusion, Thickness or Id.");
    }
}
