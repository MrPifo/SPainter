using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SPainter.App.Controls;
using SPainter.App.Services;
using SPainter.Application;
using SPainter.Core.Commands;
using SPainter.Core.Document;
using SPainter.Core.Parameters;

namespace SPainter.App.ViewModels;

/// <summary>One row of the layer list: a layer, or (indented below it) one of its mask effects.</summary>
public sealed partial class LayerItemViewModel(Layer layer, MaskEffect? mask, int depth, EditorSession session, Action<Layer> toggle) : ObservableObject
{
    public Layer Layer { get; } = layer;
    public MaskEffect? Mask { get; } = mask;
    public string Name => Mask != null ? MaskLinks.Source(Mask).Name : Layer.Name;
    /// <summary>A linked mask or an instance layer: highlighted, the original stays as usual.</summary>
    public bool IsLink => Mask != null ? Mask.LinkOf != null : Layer is InstanceLayer;
    string? LinkTarget => Mask != null ? (MaskLinks.Source(Mask) is var s && s != Mask ? (s.Parent as Layer)?.Name : null)
        : Layer is InstanceLayer i ? session.Project.Descendants().FirstOrDefault(n => n.Id == i.SourceId)?.Name : null;
    /// <summary>A hidden layer or group above hides this row too; the own setting is kept.</summary>
    bool HiddenAbove
    {
        get
        {
            for (var n = Mask != null ? (Node?)Layer : Layer.Parent; n is Layer l; n = l.Parent)
                if (!l.Visible) return true;
            return false;
        }
    }
    public string Icon => "/Assets/icons/" + (Mask != null ? (IsLink ? "link" : "contrast") : Layer switch { GroupLayer => "folder", PaintLayer => "paintbrush", ObjectLayer => "layers", AdjustLayer => "activity", InstanceLayer => "link", _ => "paint-bucket" }) + ".svg";
    /// <summary>Only what differs from normal, so the list stays quiet.</summary>
    public string Detail
    {
        get
        {
            var opacity = Mask?.Opacity ?? Layer.Opacity;
            var text = opacity < 0.995f ? $"{opacity * 100:0}%" : "";
            if (LinkTarget is { } from) return $"→ {from} {text}".TrimEnd();
            // The generator defines the mask, its blend mode has no effect.
            if (Mask != null) return Mask == Layer.Generator ? text : $"{Mask.Blend} {text}".TrimEnd();
            return Layer.IsAnchor ? $"anchor {text}".TrimEnd() : text;
        }
    }
    public bool IsGroup => Mask == null && Layer is GroupLayer;
    public bool IsEffect => Mask != null;
    public bool CanCollapse => Mask == null && (Layer is GroupLayer || Layer.Masks.Count > 0);
    public bool IsCollapsed => CanCollapse && LayersToolViewModel.IsCollapsed(Layer);
    /// <summary>Indent for layers inside groups; effects hang below the eye of their layer.</summary>
    public Avalonia.Thickness Indent => new(IsEffect ? (depth - 1) * 16 + 11 : depth * 16, 0, 0, 0);
    [RelayCommand] void Toggle() { if (CanCollapse) toggle(Layer); }

    public bool Visible
    {
        get => (Mask?.Visible ?? Layer.Visible) && !HiddenAbove;
        set
        {
            if (value == Visible) return;
            if (!HiddenAbove) { session.Bus.Execute(Mask != null ? LayerCommands.SetMaskVisible(Mask, value) : LayerCommands.SetVisible(Layer, value)); return; }
            session.ReportStatus("Show the layer or group above first.");
            Avalonia.Threading.Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(Visible)));
        }
    }

    public void Refresh() { OnPropertyChanged(nameof(Name)); OnPropertyChanged(nameof(Visible)); OnPropertyChanged(nameof(Detail)); }
}

/// <summary>Where a dragged layer lands relative to the row under the pointer.</summary>
public enum DropPlace { Above, Below, Into }

/// <summary>Layer stack of the active texture set, top layer first (like Substance Painter). Groups and effects show indented and can be collapsed.</summary>
public sealed partial class LayersToolViewModel : ObservableObject
{
    readonly EditorSession _session;
    bool _syncing;
    public ObservableCollection<LayerItemViewModel> Items { get; } = [];
    [ObservableProperty] public partial LayerItemViewModel? Selected { get; set; }

    public LayersToolViewModel(EditorSession session)
    {
        _session = session;
        session.Bus.Changed += set =>
        {
            // A new effect must not stay hidden in a collapsed layer.
            foreach (var c in set.Changes) if (c is NodeAdded { Node: MaskEffect { Parent: Layer owner } }) SetCollapsed(owner, false);
            if (set.Changes.Any(c => c is NodeAdded or NodeRemoved or NodeMoved or MeshReplaced)) Rebuild();
            else foreach (var i in Items) i.Refresh();
        };
        // Only another texture set needs new rows: rebuilding on every click would break dragging.
        session.SelectionChanged += () => { if (_shown != session.ActiveTextureSet) Rebuild(); else SyncSelection(); };
        Rebuild();
    }

    TextureSet? _shown;
    static string CollapseKey(Layer l) => "layer:" + l.Id.Value;
    public static bool IsCollapsed(Layer l) => AppState.Current.Collapsed.Contains(CollapseKey(l));
    void SetCollapsed(Layer l, bool collapsed)
    {
        if (collapsed == IsCollapsed(l)) return;
        AppState.Change(s => { if (collapsed) s.Collapsed.Add(CollapseKey(l)); else s.Collapsed.Remove(CollapseKey(l)); });
        // A hidden effect cannot stay selected.
        if (collapsed && _session.ActiveMask is { } m && m.Parent == l) _session.SelectMask(null);
        Rebuild();
    }

    void Rebuild()
    {
        _shown = _session.ActiveTextureSet;
        _syncing = true;
        Items.Clear();
        void Add(ILayerContainer c, int depth)
        {
            foreach (var l in Enumerable.Reverse(c.Layers))
            {
                void Toggle(Layer layer) => SetCollapsed(layer, !IsCollapsed(layer));
                Items.Add(new LayerItemViewModel(l, null, depth, _session, Toggle));
                if (IsCollapsed(l)) continue;
                foreach (var m in Enumerable.Reverse(l.Masks)) Items.Add(new LayerItemViewModel(l, m, depth + 1, _session, Toggle));
                if (l is GroupLayer open) Add(open, depth + 1);
            }
        }
        Add(_session.ActiveTextureSet.Stack, 0);
        _syncing = false;
        SyncSelection();
    }

    void SyncSelection()
    {
        _syncing = true;
        Selected = Items.FirstOrDefault(i => i.Layer == _session.ActiveLayer && i.Mask == _session.ActiveMask);
        _syncing = false;
    }

    partial void OnSelectedChanged(LayerItemViewModel? value)
    {
        if (_syncing || value == null) return;
        if (value.Mask != null) { _session.SelectMask(value.Mask); return; }
        // Back from a mask to its layer: Select alone would keep the mask as paint target.
        _session.SelectMask(null);
        _session.Select(value.Layer);
    }

    /// <summary>New layers go above the selection, into the selected group, or on top.</summary>
    (ILayerContainer Container, int Index) InsertPoint()
    {
        if (Selected?.Layer is GroupLayer g) { SetCollapsed(g, false); return (g, -1); }
        if (Selected?.Layer.Parent is ILayerContainer c) return (c, c.Layers.IndexOf(Selected.Layer) + 1);
        return (_session.ActiveTextureSet.Stack, -1);
    }

    int Count => _session.Project.Descendants().OfType<Layer>().Count();

    [RelayCommand]
    void AddFill()
    {
        var (c, i) = InsertPoint();
        _session.Bus.Execute(new AddLayerCommand(c, FillLayer.Create($"Fill Layer {Count}"), i));
    }

    /// <summary>One click: the baked ambient occlusion darkens the base color (a black Multiply fill behind an AO mask).</summary>
    [RelayCommand]
    void AddOcclusion()
    {
        var (c, i) = InsertPoint();
        var fill = FillLayer.Create("Ambient Occlusion");
        using var _ = _session.Bus.BeginGroup("Add Ambient Occlusion");
        _session.Bus.Execute(new AddLayerCommand(c, fill, i));
        foreach (var (id, value) in new (string, object)[] { ("useColor", true), ("useRoughness", false), ("useMetallic", false), ("useSpecular", false), ("baseColor", new ColorRgba(0, 0, 0, 1)) })
            _session.Bus.Execute(new SetParameterCommand(fill, id, value));
        _session.Bus.Execute(LayerCommands.SetBlend(fill, BlendMode.Multiply));
        _session.Bus.Execute(LayerCommands.SetOpacity(fill, 0.6f));
        _session.Bus.Execute(new AddMaskCommand(fill, MaskEffect.Create("sp.mask.ao")));
    }

    [RelayCommand]
    void AddPaint()
    {
        var (c, i) = InsertPoint();
        _session.Bus.Execute(new AddLayerCommand(c, PaintLayer.Create($"Paint Layer {Count}"), i));
        Services.AppServices.Brush.Tool = SPainter.Application.Painting.PaintTool.Paint;
    }

    [RelayCommand]
    void AddObjects()
    {
        var (c, i) = InsertPoint();
        _session.Bus.Execute(new AddLayerCommand(c, ObjectLayer.Create($"Objects {Count}"), i));
        Services.AppServices.Brush.Tool = SPainter.Application.Painting.PaintTool.Object;
    }

    [RelayCommand]
    void AddAdjustment()
    {
        var (c, i) = InsertPoint();
        _session.Bus.Execute(new AddLayerCommand(c, AdjustLayer.Create($"Adjustment {Count}"), i));
    }

    /// <summary>Instance of the selected fill or paint layer (same content, own mask).</summary>
    [RelayCommand]
    void AddInstance()
    {
        if (Selected?.Layer is not { } source || !Instances.CanBeSource(source)) { _session.ReportStatus("Select a fill layer, paint layer or group to make an instance of it."); return; }
        var (c, i) = InsertPoint();
        if (Instances.WouldRecurse(_session.Project, source, c)) { _session.ReportStatus("A group cannot contain an instance of itself."); return; }
        _session.Bus.Execute(new AddLayerCommand(c, InstanceLayer.Create(source), i));
    }

    /// <summary>Texture sets an instance of the selected layer can be put into.</summary>
    public IReadOnlyList<TextureSet> OtherSets => _session.Project.ActiveSets.Where(t => t != _session.ActiveTextureSet).ToList();

    public void InstanceInto(TextureSet set)
    {
        if (Selected?.Layer is not { } source || !Instances.CanBeSource(source)) return;
        _session.Bus.Execute(new AddLayerCommand(set.Stack, InstanceLayer.Create(source), set.Stack.Layers.Count));
        var note = Instances.HasPainting(_session.Project, source) ? " Hand painting does not fit other UVs." : "";
        _session.ReportStatus($"Added an instance of {source.Name} to {set.Name}.{note}");
    }

    [RelayCommand]
    void AddGroup()
    {
        var (c, i) = InsertPoint();
        _session.Bus.Execute(new AddLayerCommand(c, GroupLayer.Create($"Group {Count}"), i));
    }

    [RelayCommand]
    void Remove()
    {
        if (Selected == null) return;
        if (Selected.Mask is { } mask) { _session.Bus.Execute(new RemoveMaskCommand(mask)); return; }
        if (Selected.Layer.Parent == _session.ActiveTextureSet.Stack && _session.ActiveTextureSet.Stack.Layers.Count == 1) return;
        _session.Bus.Execute(new RemoveLayerCommand(Selected.Layer));
    }

    public void SetGenerator(MaskType? type)
    {
        if (Selected?.Layer is { } layer) GeneratorViewModel.SetGenerator(_session, layer, type);
    }

    public void AddMask(string typeId)
    {
        if (Selected?.Layer is not { } layer) return;
        var mask = MaskEffect.Create(typeId);
        _session.Bus.Execute(new AddMaskCommand(layer, mask));
        _session.SelectMask(mask);
    }

    public void PaintIntoMask()
    {
        if (Selected?.Mask is not { } mask) return;
        _session.SelectMask(mask);
        Services.AppServices.Brush.Tool = SPainter.Application.Painting.PaintTool.Paint;
    }

    // ---------- Copy, paste, links ----------

    /// <summary>The copied layer or mask: the one it came from (for links) and a detached snapshot (for pasting).</summary>
    static (Project Project, Node Original, Node Snapshot)? _clip;
    Node? SelectedNode => Selected?.Mask ?? (Node?)Selected?.Layer;
    public bool CanPaste => _clip is { } c && c.Project == _session.Project && (c.Snapshot is Layer || Selected != null);
    public bool CanPasteLink => CanPaste && _clip is { } c && _session.Project.Find(c.Original.Id) != null && (c.Original is MaskEffect || Instances.CanBeSource((Layer)c.Original));

    /// <summary>A copy with new ids, painted pixels included.</summary>
    static T Clone<T>(T node) where T : Node
    {
        var (copy, ids) = SPainter.IO.ProjectFiles.DocumentJson.Clone(node);
        if (Services.AppServices.Gpu is { } gpu)
            foreach (var (from, to) in ids) gpu.Engine.CopyPaint(new EntityId(from), new EntityId(to));
        return copy;
    }

    public void Copy()
    {
        if (SelectedNode is not { } node) return;
        _clip = (_session.Project, node, node is Layer l ? Clone(l) : Clone((MaskEffect)node));
        _session.ReportStatus($"Copied {node.Name}.");
    }

    public void Cut()
    {
        Copy();
        Remove();
    }

    public void Paste()
    {
        if (!CanPaste || _clip is not { } clip) return;
        if (clip.Snapshot is MaskEffect mask) { AddMaskTo(Selected!.Layer, Clone(mask)); return; }
        var layer = (Layer)clip.Snapshot;
        var (c, i) = InsertPoint();
        if (layer is InstanceLayer inst && _session.Project.Find(inst.SourceId) is Layer source && Instances.WouldRecurse(_session.Project, source, c)) { _session.ReportStatus("A group cannot contain an instance of itself."); return; }
        _session.Bus.Execute(new AddLayerCommand(c, Clone(layer), i));
    }

    public void PasteLink()
    {
        if (!CanPasteLink || _clip is not { } clip) return;
        if (clip.Original is MaskEffect mask) { LinkMask(mask, Selected!.Layer); return; }
        var source = (Layer)clip.Original;
        var (c, i) = InsertPoint();
        if (Instances.WouldRecurse(_session.Project, source, c)) { _session.ReportStatus("A group cannot contain an instance of itself."); return; }
        _session.Bus.Execute(new AddLayerCommand(c, InstanceLayer.Create(source), i));
    }

    /// <summary>The same kind of thing right above the selected one.</summary>
    public void Duplicate()
    {
        if (Selected is not { } row) return;
        if (row.Mask is { } mask)
        {
            var copy = Clone(mask);
            _session.Bus.Execute(new AddMaskCommand(row.Layer, copy, row.Layer.Masks.IndexOf(mask) + 1));
            _session.SelectMask(copy);
            return;
        }
        if (row.Layer.Parent is not ILayerContainer c) return;
        var clone = Clone(row.Layer);
        using var _ = _session.Bus.BeginGroup($"Duplicate {row.Layer.Name}");
        _session.Bus.Execute(new AddLayerCommand(c, clone, c.Layers.IndexOf(row.Layer) + 1));
        _session.Bus.Execute(LayerCommands.Rename(clone, row.Layer.Name + " copy"));
    }

    /// <summary>An instance of the selected layer right above it.</summary>
    public void CreateLink()
    {
        if (Selected is not { Mask: null } row || !Instances.CanBeSource(row.Layer) || row.Layer.Parent is not ILayerContainer c) return;
        _session.Bus.Execute(new AddLayerCommand(c, InstanceLayer.Create(row.Layer), c.Layers.IndexOf(row.Layer) + 1));
    }

    /// <summary>Layers of this set the selected mask can be linked to.</summary>
    public IReadOnlyList<Layer> LinkTargets => Selected?.Mask == null ? [] : Items.Where(i => i.Mask == null && i.Layer != Selected.Layer).Select(i => i.Layer).ToList();

    public void LinkMask(MaskEffect original, Layer target)
    {
        var source = MaskLinks.Source(original);
        if (source.Type.TypeId == "sp.mask.paint" && Project.SetOf(source) != Project.SetOf(target)) { _session.ReportStatus("A painted mask only links within its texture set (other UVs)."); return; }
        if (source.Parent == target || target.Masks.Any(m => m.LinkOf == source.Id)) { _session.ReportStatus($"{target.Name} already has this mask."); return; }
        AddMaskTo(target, MaskLinks.CreateLink(original));
    }

    void AddMaskTo(Layer layer, MaskEffect mask)
    {
        SetCollapsed(layer, false);
        // A generator belongs below the effects when the layer has none yet.
        _session.Bus.Execute(new AddMaskCommand(layer, mask, mask.Type.Kind == MaskKind.Generator && layer.Generator == null ? 0 : -1));
        _session.SelectMask(mask);
        SyncSelection();
    }

    static bool Contains(Layer outer, Layer inner)
    {
        for (var n = (Node?)inner; n != null; n = n.Parent)
            if (n == outer) return true;
        return false;
    }

    public bool CanDrop(Layer layer, LayerItemViewModel target) => !Contains(layer, target.Layer);

    /// <summary>A mask dropped on a layer goes on top of its effects, dropped on an effect row right above or below it.</summary>
    public void DropMask(MaskEffect mask, LayerItemViewModel target, DropPlace place)
    {
        if (mask.Parent is not Layer source || target.Mask == mask) return;
        var into = target.Layer;
        var to = -1;
        if (target.Mask is { } other)
        {
            // The list shows the top effect first, the mask stack counts from the bottom.
            to = into.Masks.IndexOf(other) + (place == DropPlace.Above ? 1 : 0);
            if (into == source && source.Masks.IndexOf(mask) < to) to--;
        }
        // A generator belongs below the effects when the layer has none yet.
        else if (mask.Type.Kind == MaskKind.Generator && into != source && into.Generator == null) to = 0;
        if (into == source && (to < 0 ? source.Masks.Count - 1 : to) == source.Masks.IndexOf(mask)) return;
        SetCollapsed(into, false);
        _session.Bus.Execute(new MoveMaskCommand(mask, into, to));
        _session.SelectMask(mask);
        SyncSelection();
    }

    /// <summary>Drag and drop: the list shows the top layer first, the stack counts from the bottom.</summary>
    public void Drop(Layer layer, LayerItemViewModel target, DropPlace place)
    {
        if (!CanDrop(layer, target) || layer.Parent is not ILayerContainer source) return;
        var row = target.Layer;
        ILayerContainer into;
        int index;
        // Below an open group means: at the top inside it.
        if (row is GroupLayer g && (place == DropPlace.Into || (place == DropPlace.Below && target.Mask == null && !IsCollapsed(g) && g.Layers.Count > 0)))
        {
            SetCollapsed(g, false);
            (into, index) = (g, g.Layers.Count - (source == g ? 1 : 0));
        }
        else
        {
            if (row.Parent is not ILayerContainer c) return;
            into = c;
            index = c.Layers.IndexOf(row) + (place == DropPlace.Above && target.Mask == null ? 1 : 0);
            if (c == source && c.Layers.IndexOf(layer) < index) index--;
        }
        if (into == source && source.Layers.IndexOf(layer) == index) return;
        _session.Bus.Execute(new MoveLayerCommand(layer, index, into));
        _session.Select(layer);
        SyncSelection();
    }
}

/// <summary>Properties of the selected layer: layer settings, channels, mask effects. Generated from the schemas.</summary>
public sealed partial class PropertiesToolViewModel : ObservableObject
{
    readonly EditorSession _session;
    public ObservableCollection<PropertyRowViewModel> Rows { get; } = [];
    /// <summary>What the panel shows: the rows, those after a section header collected in a collapsible group.</summary>
    public ObservableCollection<object> Items { get; } = [];

    public PropertiesToolViewModel(EditorSession session)
    {
        _session = session;
        session.SelectionChanged += Rebuild;
        session.Bus.Changed += set =>
        {
            // Another shape shows other rows.
            if (_specular != IsSpecular || set.Changes.Any(c => c is NodeAdded or NodeRemoved or NodeMoved or MeshReplaced)) Rebuild();
            // The shape list is still handling the click that got us here: replacing its row now would crash it.
            else if (set.Changes.Any(c => c is ParameterChanged { ParameterId: "shape" })) Avalonia.Threading.Dispatcher.UIThread.Post(Rebuild);
            else foreach (var r in Rows) r.Sync();
        };
        Rebuild();
    }

    bool _specular;
    bool IsSpecular => _session.Project.Workflow == MaterialWorkflow.Specular;
    /// <summary>The parameters the project's workflow has: metallic or specular, never both.</summary>
    IEnumerable<ParameterDescriptor> Visible(IEnumerable<ParameterDescriptor> schema) => schema.Where(d => IsSpecular
        ? d.Id is not ("metallic" or "useMetallic" or "metallicMap" or "specular")
        : d.Id is not ("specular" or "useSpecular" or "specularColor" or "specularMap"));
    void Rebuild()
    {
        _specular = IsSpecular;
        Rows.Clear();
        AddRows();
        Group();
    }

    /// <summary>A section header with rows below it becomes a group; a header alone (title, note) stays a row.</summary>
    void Group()
    {
        Items.Clear();
        for (var i = 0; i < Rows.Count; i++)
        {
            if (Rows[i] is not SectionViewModel { Kind: HeaderKind.Section } header || i + 1 == Rows.Count || Rows[i + 1] is SectionViewModel) { Items.Add(Rows[i]); continue; }
            var rows = new List<PropertyRowViewModel>();
            while (i + 1 < Rows.Count && Rows[i + 1] is not SectionViewModel) rows.Add(Rows[++i]);
            Items.Add(new PropertyGroupViewModel(header.Title, rows, header.StartsCollapsed));
        }
    }

    void AddRows()
    {
        var layer = _session.ActiveLayer;
        var s = _session;
        if (layer != null && s.ActiveMask is { } effect && layer.Masks.Contains(effect))
        {
            var source = MaskLinks.Source(effect);
            Rows.Add(new SectionViewModel(source.Name, HeaderKind.Title));
            Rows.Add(new SectionViewModel(source == effect ? $"Effect on {layer.Name}" : $"Linked to {(source.Parent as Layer)?.Name}: changes affect both"));
            if (effect == layer.Generator) AddGeneratorRows(layer);
            else
            {
                AddEffectRows(effect);
                AddSharedRows(source);
            }
            return;
        }
        Rows.Add(new SectionViewModel(layer?.Name ?? "No layer selected", HeaderKind.Title));
        if (layer == null) return;
        Rows.Add(new SectionViewModel("Layer"));
        Rows.Add(new NumberViewModel(s, "Opacity", "Layer opacity.", 0, 1, () => layer.Opacity, v => LayerCommands.SetOpacity(layer, (float)v)));
        Rows.Add(new ToggleViewModel(s, "Anchor Point", "Masks of layers above can read the stack here (mask effect 'Anchor').", () => layer.IsAnchor, v => LayerCommands.SetAnchor(layer, v)));
        if (layer is InstanceLayer instance)
        {
            var src = s.Project.Descendants().OfType<Layer>().FirstOrDefault(l => l.Id == instance.SourceId);
            // A group instance has no blend mode of its own: the children blend through it, like a group.
            if (src is not GroupLayer) Rows.Add(ChoiceViewModel.ForEnum(s, "Blend", "How the layer combines with the layers below.", () => instance.Blend, b => LayerCommands.SetBlend(instance, b)));
            Rows.Add(new SectionViewModel(src == null ? "Source missing" : $"Instance of {src.Name}"));
        }
        if (layer is PaintLayer paintLayer)
        {
            Rows.Add(ChoiceViewModel.ForEnum(s, "Blend", "How the layer combines with the layers below.", () => paintLayer.Blend, b => LayerCommands.SetBlend(paintLayer, b)));
            Rows.Add(new ToggleGroupViewModel("Channels", Visible(paintLayer.Parameters.Schema.Parameters).Select(d => ToggleViewModel.ForParameter(s, paintLayer, d)).ToList()));
        }
        if (layer is FillLayer fill)
        {
            Rows.Add(ChoiceViewModel.ForEnum(s, "Blend", "How the layer combines with the layers below.", () => fill.Blend, b => LayerCommands.SetBlend(fill, b)));
            var schema = Visible(fill.Parameters.Schema.Parameters).ToList();
            Rows.Add(new ToggleGroupViewModel("Channels", schema.Where(d => d.Type == ParameterType.Bool && d.Id.StartsWith("use")).Select(d => ToggleViewModel.ForParameter(s, fill, d)).ToList()));
            string[] imageSettings = ["projection", "tiling", "triplanarBlend", "normalStrength", "normalFlipY"];
            Rows.Add(new SectionViewModel("Material"));
            foreach (var d in schema.Where(d => d.Type is not (ParameterType.Bool or ParameterType.Texture) && !imageSettings.Contains(d.Id))) Rows.Add(RowFor(fill, d));
            Rows.Add(new SectionViewModel("Images"));
            foreach (var d in schema.Where(d => d.Type == ParameterType.Texture || imageSettings.Contains(d.Id))) Rows.Add(RowFor(fill, d));
        }
        if (layer is ObjectLayer objects) AddObjectRows(objects);
        if (layer is GroupLayer group) AddQuickRows(group);
        if (layer is AdjustLayer adjust)
        {
            var schema = adjust.Parameters.Schema.Parameters;
            Rows.Add(new ToggleGroupViewModel("Channels", schema.Where(d => d.Type == ParameterType.Bool).Select(d => ToggleViewModel.ForParameter(s, adjust, d)).ToList()));
            Rows.Add(new SectionViewModel("Filter"));
            foreach (var d in schema.Where(d => d.Type != ParameterType.Bool)) Rows.Add(RowFor(adjust, d));
        }
        Rows.Add(new SectionViewModel("Mask"));
        AddGeneratorRows(layer);
        Rows.Add(new SectionViewModel("Effects"));
        foreach (var m in Enumerable.Reverse(layer.Masks).Where(m => m != layer.Generator)) AddEffectRows(m);
        Rows.Add(new AddEffectViewModel(s, layer));
    }

    /// <summary>A group (smart material) shows the few values one usually changes, per fill layer inside.</summary>
    void AddQuickRows(GroupLayer group)
    {
        foreach (var fill in Enumerable.Reverse(group.Layers).OfType<FillLayer>())
        {
            Rows.Add(new SectionViewModel(fill.Name));
            Rows.Add(new NumberViewModel(_session, "Opacity", "How much of this layer shows.", 0, 1, () => fill.Opacity, v => LayerCommands.SetOpacity(fill, (float)v)));
            foreach (var d in Visible(fill.Parameters.Schema.Parameters).Where(d => d.Id is "baseColor" or "specularColor" or "roughness")) Rows.Add(RowFor(fill, d));
        }
    }

    void AddObjectRows(ObjectLayer layer)
    {
        var s = _session;
        Rows.Add(ChoiceViewModel.ForEnum(s, "Blend", "How the layer combines with the layers below.", () => layer.Blend, b => LayerCommands.SetBlend(layer, b)));
        if (layer.Objects.Count == 0) return;
        Rows.Add(new ActionViewModel("Apply to Paint Layer", "Turns the object into paint, so you can paint over it and use paint effects. Undo brings it back.", () => ObjectActions.Apply(s, layer)));
        // Layers of older projects and scripts can hold several.
        if (layer.Objects.Count > 1) Rows.Add(new ActionViewModel("Split into Layers", "Gives every object of this layer a layer of its own.", () => ObjectActions.Split(s, layer)));
        var obj = s.ActiveObject is { } active && active.Parent == layer ? active : layer.Objects[^1];
        Rows.Add(new TextRowViewModel("Name", () => obj.Name, v => ObjectActions.Rename(s, obj, v)));
        Rows.Add(new TextRowViewModel("Decal Set", () => ObjectActions.DecalSet, v => ObjectActions.DecalSet = v));
        Rows.Add(new ActionViewModel("Save as Decal", "Keeps this object in a decal set, ready to place again in any project.", () => ObjectActions.SaveDecal(s, obj)));
        Rows.Add(new ActionViewModel("Duplicate", "A copy of the selected object, a little to the side.", () => ObjectActions.Duplicate(s, obj)));
        var schema = obj.Parameters.Schema.Parameters.Where(d => d.Id == "specularMap" || Visible([d]).Any()).ToList();
        string[] form = ["shape", "size", "stretch", "rotation", "sides", "round", "inner", "width", "spacing", "fill", "outline", "outlineColor", "mirror", "depth"];
        Rows.Add(new SectionViewModel("Shape"));
        var shape = obj.Parameters.Get<string>("shape");
        // Only the settings this shape reacts to.
        bool Fits(string id) => id switch
        {
            "sides" => shape is SurfaceObject.Polygon or SurfaceObject.Star,
            "round" => shape is SurfaceObject.Rectangle or SurfaceObject.Polygon,
            "inner" => shape is SurfaceObject.Star or SurfaceObject.Ring,
            "width" => shape is SurfaceObject.Line or SurfaceObject.Arrow or SurfaceObject.Path,
            "spacing" => shape == SurfaceObject.Path,
            "fill" => shape != SurfaceObject.Path,
            "stretch" or "rotation" => shape != SurfaceObject.Path,
            _ => true,
        };
        foreach (var id in form.Where(Fits)) Rows.Add(RowFor(obj, schema.First(d => d.Id == id)));
        Rows.Add(new SectionViewModel("Material"));
        foreach (var d in schema.Where(d => !form.Contains(d.Id) && !d.Id.StartsWith("use") && d.Type != ParameterType.Texture)) Rows.Add(RowFor(obj, d));
        Rows.Add(new ToggleGroupViewModel("Channels", schema.Where(d => d.Id.StartsWith("use")).Select(d => ToggleViewModel.ForParameter(s, obj, d)).ToList()));
        Rows.Add(new SectionViewModel("Images", collapsed: true));
        foreach (var d in schema.Where(d => d.Type == ParameterType.Texture)) Rows.Add(RowFor(obj, d));
    }

    /// <summary>The mask field and the generator's settings; no blend mode, the generator defines the mask.</summary>
    void AddGeneratorRows(Layer layer)
    {
        Rows.Add(new GeneratorViewModel(_session, layer));
        if (layer.Generator is not { } m) return;
        Rows.Add(new ToggleViewModel(_session, "Enabled", "Turns the generator on or off.", () => m.Visible, v => LayerCommands.SetMaskVisible(m, v)));
        AddOpacityRow(m);
        AddOwnRows(MaskLinks.Source(m));
        AddSharedRows(MaskLinks.Source(m));
    }

    void AddEffectRows(MaskEffect m)
    {
        Rows.Add(new MaskHeaderViewModel(_session, m));
        Rows.Add(ChoiceViewModel.ForEnum(_session, "Blend", "How this effect combines with the effects below.", () => m.Blend, b => LayerCommands.SetMaskBlend(m, b)));
        AddOpacityRow(m);
        AddOwnRows(MaskLinks.Source(m));
    }

    void AddOpacityRow(MaskEffect m) =>
        Rows.Add(new NumberViewModel(_session, "Opacity", "Strength of this effect.", 0, 1, () => m.Opacity, v => LayerCommands.SetMaskOpacity(m, (float)v)));
    void AddOwnRows(MaskEffect m)
    {
        foreach (var d in m.Parameters.Schema.Parameters.Where(d => !MaskTypes.SharedIds.Contains(d.Id) || d.Id == MaskTypes.Mapping)) Rows.Add(RowFor(m, d));
    }

    /// <summary>The settings every generator carries, closed until needed.</summary>
    void AddSharedRows(MaskEffect m)
    {
        if (!m.Type.HasSharedBlock) return;
        var shared = m.Parameters.Schema.Parameters.Where(d => MaskTypes.SharedIds.Contains(d.Id)).ToList();
        Rows.Add(new SectionViewModel("Mask Adjust", collapsed: true));
        foreach (var d in shared.Where(d => d.Id is not (MaskTypes.Breakup or MaskTypes.Mapping))) Rows.Add(RowFor(m, d));
        Rows.Add(new SectionViewModel("Breakup", collapsed: m.Breakup == null));
        Rows.Add(new BreakupViewModel(_session, m));
        if (m.Breakup is not { } b) return;
        Rows.Add(RowFor(m, shared.First(d => d.Id == MaskTypes.Breakup)));
        // The breakup is a generator of its own, with all its settings (it has no breakup itself).
        AddOwnRows(b);
        // Invert, contrast and friends of the breakup in their own group, so they do not look like a second copy of the mask's.
        Rows.Add(new SectionViewModel("Breakup Adjust", collapsed: true));
        foreach (var d in b.Parameters.Schema.Parameters.Where(d => MaskTypes.SharedIds.Contains(d.Id) && d.Id is not (MaskTypes.Breakup or MaskTypes.Mapping))) Rows.Add(RowFor(b, d));
    }

    /// <summary>Specular projects work in smoothness; the document keeps roughness.</summary>
    NumberViewModel Smoothness(IParameterOwner owner, ParameterDescriptor d) => new(_session, "Smoothness", "Microsurface smoothness. 1 = mirror, 0 = matte.", 0, 1,
        () => 1 - owner.Parameters.GetFloat(d.Id), v => new SetParameterCommand(owner, d.Id, (float)(1 - v)));
    PropertyRowViewModel RowFor(IParameterOwner owner, ParameterDescriptor d) => d.Id == "roughness" && IsSpecular ? Smoothness(owner, d)
        : d.Id == "baseColor" && IsSpecular ? new ColorViewModel(_session, owner, d with { DisplayName = "Albedo" }) : d.Type switch
    {
        ParameterType.Color => new ColorViewModel(_session, owner, d),
        ParameterType.Bool => ToggleViewModel.ForParameter(_session, owner, d),
        ParameterType.Enum => ChoiceViewModel.ForParameter(_session, owner, d),
        ParameterType.Texture => new TextureViewModel(_session, owner, d),
        _ => NumberViewModel.ForParameter(_session, owner, d),
    };
}

public sealed partial class TextureSetItemViewModel(TextureSet set, EditorSession session) : ObservableObject
{
    public TextureSet Set { get; } = set;
    public string Name => Set.Name;
    public string? Resolution
    {
        get => Set.Resolution.ToString();
        set { if (value != null && int.Parse(value) != Set.Resolution) session.Bus.Execute(LayerCommands.SetResolution(Set, int.Parse(value))); }
    }
    public void Refresh() { OnPropertyChanged(nameof(Name)); OnPropertyChanged(nameof(Resolution)); }
}

public sealed partial class PartItemViewModel(MeshPartNode part, EditorSession session) : ObservableObject
{
    public MeshPartNode Part { get; } = part;
    public string Name => Part.Name;
    public bool Visible
    {
        get => Part.Visible;
        set { if (value != Part.Visible) session.Bus.Execute(LayerCommands.SetPartVisible(Part, value)); }
    }
    public void Refresh() => OnPropertyChanged(nameof(Visible));
}

/// <summary>Texture sets (one per material slot) and mesh parts of the loaded model.</summary>
public sealed partial class TextureSetsToolViewModel : ObservableObject
{
    readonly EditorSession _session;
    bool _syncing;
    public static IReadOnlyList<string> Resolutions { get; } = ["512", "1024", "2048", "4096", "8192"];
    public ObservableCollection<TextureSetItemViewModel> Sets { get; } = [];
    public ObservableCollection<PartItemViewModel> Parts { get; } = [];
    [ObservableProperty] public partial TextureSetItemViewModel? Selected { get; set; }
    [ObservableProperty] public partial string MeshName { get; set; } = "";
    [ObservableProperty] public partial bool Single { get; set; }
    public static IReadOnlyList<string> WorkflowNames { get; } = Enum.GetNames<MaterialWorkflow>();
    [ObservableProperty] public partial string? Workflow { get; set; }

    public TextureSetsToolViewModel(EditorSession session)
    {
        _session = session;
        session.Bus.Changed += set =>
        {
            // Rows are only rebuilt when the sets change; a new size keeps them (the size box is inside the row).
            if (set.Changes.Any(c => c is MeshReplaced) || !Sets.Select(i => i.Set).SequenceEqual(_session.Project.ActiveSets)) Rebuild();
            else
            {
                foreach (var i in Sets) i.Refresh();
                foreach (var p in Parts) p.Refresh();
            }
            SyncSelection(); // the workflow may have changed
        };
        session.SelectionChanged += SyncSelection;
        Rebuild();
    }

    void Rebuild()
    {
        _syncing = true;
        Sets.Clear();
        foreach (var s in _session.Project.ActiveSets) Sets.Add(new TextureSetItemViewModel(s, _session));
        Parts.Clear();
        foreach (var p in _session.Project.Mesh.Parts) Parts.Add(new PartItemViewModel(p, _session));
        Single = Sets.Count == 1;
        var mesh = _session.Project.Mesh;
        MeshName = mesh.IsDefaultMesh ? "Default preview mesh" : Path.GetFileName(mesh.SourcePath);
        _syncing = false;
        SyncSelection();
    }

    void SyncSelection()
    {
        _syncing = true;
        Selected = Sets.FirstOrDefault(i => i.Set == _session.ActiveTextureSet);
        Workflow = _session.Project.Workflow.ToString();
        _syncing = false;
    }

    partial void OnWorkflowChanged(string? value)
    {
        if (!_syncing && Enum.TryParse<MaterialWorkflow>(value, out var workflow)) WorkflowCommands.Switch(_session.Bus, workflow);
    }
    partial void OnSelectedChanged(TextureSetItemViewModel? value) { if (!_syncing && value != null) _session.SelectTextureSet(value.Set); }

}

public sealed partial class HistoryToolViewModel : ObservableObject
{
    readonly EditorSession _session;
    public ObservableCollection<string> Entries { get; } = [];

    public HistoryToolViewModel(EditorSession session)
    {
        _session = session;
        session.Bus.HistoryChanged += Refresh;
        Refresh();
    }

    void Refresh()
    {
        Entries.Clear();
        Entries.Add("Open project");
        foreach (var l in _session.Bus.UndoLabels) Entries.Add(l);
    }
}

public sealed partial class LogToolViewModel : ObservableObject
{
    public ObservableCollection<string> Entries => AppServices.UiLog.Entries;
}
