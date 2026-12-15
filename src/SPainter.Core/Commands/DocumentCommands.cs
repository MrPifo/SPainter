using SPainter.Core.Document;
using SPainter.Core.Parameters;

namespace SPainter.Core.Commands;

/// <summary>Sets one parameter. Consecutive sets of the same parameter merge into one undo step.</summary>
public sealed class SetParameterCommand(IParameterOwner owner, string parameterId, object? value) : ICommand
{
    readonly IParameterOwner layer = owner;
    object _value = owner.Parameters.Schema[parameterId].Coerce(value);
    object? _old;
    public IParameterOwner Layer => layer;
    public string ParameterId => parameterId;
    public string Label => $"Set {layer.Parameters.Schema[parameterId].Label}";

    public void Execute(CommandContext ctx)
    {
        _old ??= layer.Parameters[parameterId];
        layer.Parameters.Set(parameterId, _value);
        ctx.Report(new ParameterChanged((Node)layer, parameterId));
    }

    public void Undo(CommandContext ctx)
    {
        layer.Parameters.Set(parameterId, _old);
        ctx.Report(new ParameterChanged((Node)layer, parameterId));
    }

    public bool TryMerge(ICommand next)
    {
        if (next is not SetParameterCommand n || n.Layer != layer || n.ParameterId != parameterId) return false;
        _value = n._value;
        return true;
    }
}

/// <summary>Generic property change on a node (name, visibility, opacity, blend, resolution).</summary>
public sealed class SetPropertyCommand<T>(Node node, string property, Func<T> get, Action<T> set, T value, string label) : ICommand
{
    T _old = default!;
    bool _captured;
    T _value = value;
    public string Label => label;

    public void Execute(CommandContext ctx)
    {
        if (!_captured) { _old = get(); _captured = true; }
        set(_value);
        ctx.Report(new PropertyChanged(node, property));
    }

    public void Undo(CommandContext ctx)
    {
        set(_old);
        ctx.Report(new PropertyChanged(node, property));
    }

    public bool TryMerge(ICommand next)
    {
        if (next is not SetPropertyCommand<T> n || !ReferenceEquals(n.Node, node) || n.Property != property) return false;
        _value = n._value;
        return true;
    }

    Node Node => node;
    string Property => property;
}

public static class LayerCommands
{
    public static ICommand Rename(Node n, string name) => new SetPropertyCommand<string>(n, nameof(Node.Name), () => n.Name, v => n.Name = v, name, $"Rename to '{name}'");
    public static ICommand SetVisible(Layer l, bool v) => new SetPropertyCommand<bool>(l, nameof(Layer.Visible), () => l.Visible, x => l.Visible = x, v, v ? "Show Layer" : "Hide Layer");
    public static ICommand SetOpacity(Layer l, float v) => new SetPropertyCommand<float>(l, nameof(Layer.Opacity), () => l.Opacity, x => l.Opacity = x, Math.Clamp(v, 0, 1), "Set Opacity");
    public static ICommand SetBlend(Layer l, BlendMode b) => new SetPropertyCommand<BlendMode>(l, nameof(Layer.Blend), () => l.Blend, x => l.Blend = x, b, $"Blend {b}");
    public static ICommand SetAnchor(Layer l, bool v) => new SetPropertyCommand<bool>(l, nameof(Layer.IsAnchor), () => l.IsAnchor, x => l.IsAnchor = x, v, v ? $"Anchor {l.Name}" : $"Remove Anchor {l.Name}");
    public static ICommand SetMaskVisible(MaskEffect m, bool v) => new SetPropertyCommand<bool>(m, nameof(MaskEffect.Visible), () => m.Visible, x => m.Visible = x, v, v ? "Show Mask Effect" : "Hide Mask Effect");
    public static ICommand SetMaskOpacity(MaskEffect m, float v) => new SetPropertyCommand<float>(m, nameof(MaskEffect.Opacity), () => m.Opacity, x => m.Opacity = x, Math.Clamp(v, 0, 1), "Set Mask Opacity");
    public static ICommand SetMaskBlend(MaskEffect m, MaskBlend b) => new SetPropertyCommand<MaskBlend>(m, nameof(MaskEffect.Blend), () => m.Blend, x => m.Blend = x, b, $"Mask Blend {b}");
    /// <summary>All bake settings in one undo step.</summary>
    public static ICommand SetBake(BakeSettingsNode b, BakeValues values) =>
        new SetPropertyCommand<BakeValues>(b, "Settings", () => b.Values, b.Apply, values, "Bake Settings");
    public static ICommand SetExportFolder(Project p, string folder) => new SetPropertyCommand<string>(p, nameof(Project.ExportFolder), () => p.ExportFolder, x => p.ExportFolder = x, folder, "Set Export Folder");
    public static ICommand SetExportTemplate(Project p, string id) => new SetPropertyCommand<string>(p, nameof(Project.ExportTemplateId), () => p.ExportTemplateId, x => p.ExportTemplateId = x, id, "Set Export Template");
    public static ICommand SetPlacement(SurfaceObject o, Placement value) => new SetPropertyCommand<Placement>(o, nameof(SurfaceObject.Placement), () => o.Placement, x => o.Placement = x, value, $"Move {o.Name}");
    public static ICommand SetPartVisible(MeshPartNode p, bool v) => new SetPropertyCommand<bool>(p, nameof(MeshPartNode.Visible), () => p.Visible, x => p.Visible = x, v, v ? $"Show {p.Name}" : $"Hide {p.Name}");
    public static ICommand SetResolution(TextureSet s, int size) => new SetPropertyCommand<int>(s, nameof(TextureSet.Resolution), () => s.Resolution, x => s.Resolution = x,
        size is 256 or 512 or 1024 or 2048 or 4096 or 8192 ? size : throw new Parameters.ParameterException($"Resolution {size} is not supported. Use 256, 512, 1024, 2048, 4096 or 8192."), $"Resolution {size}");
}

/// <summary>Adds an object to an object layer (index = position from bottom; -1 = top).</summary>
public sealed class AddObjectCommand(ObjectLayer layer, SurfaceObject obj, int index = -1) : ICommand
{
    int _index = index;
    public string Label => $"Add {obj.Name}";

    public void Execute(CommandContext ctx)
    {
        if (_index < 0 || _index > layer.Objects.Count) _index = layer.Objects.Count;
        layer.Objects.Insert(_index, obj);
        obj.Parent = layer;
        ctx.Report(new NodeAdded(obj, layer, _index));
    }

    public void Undo(CommandContext ctx)
    {
        layer.Objects.RemoveAt(_index);
        obj.Parent = null;
        ctx.Report(new NodeRemoved(obj, layer, _index));
    }
}

public sealed class RemoveObjectCommand(SurfaceObject obj) : ICommand
{
    readonly ObjectLayer _layer = obj.Parent as ObjectLayer ?? throw new InvalidOperationException("The object is not in a layer.");
    int _index;
    public string Label => $"Remove {obj.Name}";

    public void Execute(CommandContext ctx)
    {
        _index = _layer.Objects.IndexOf(obj);
        _layer.Objects.RemoveAt(_index);
        obj.Parent = null;
        ctx.Report(new NodeRemoved(obj, _layer, _index));
    }

    public void Undo(CommandContext ctx)
    {
        _layer.Objects.Insert(_index, obj);
        obj.Parent = _layer;
        ctx.Report(new NodeAdded(obj, _layer, _index));
    }
}

/// <summary>Inserts a layer into a stack or group (index = position from bottom; -1 = top).</summary>
public sealed class AddLayerCommand(ILayerContainer container, Layer layer, int index = -1) : ICommand
{
    readonly Node _parent = (Node)container;
    int _index = index;
    public Layer Layer => layer;
    public string Label => $"Add {layer.Name}";

    public void Execute(CommandContext ctx)
    {
        if (_index < 0 || _index > container.Layers.Count) _index = container.Layers.Count;
        container.Layers.Insert(_index, layer);
        layer.Parent = _parent;
        ctx.Report(new NodeAdded(layer, _parent, _index));
    }

    public void Undo(CommandContext ctx)
    {
        container.Layers.RemoveAt(_index);
        layer.Parent = null;
        ctx.Report(new NodeRemoved(layer, _parent, _index));
    }
}

public sealed class RemoveLayerCommand(Layer layer) : ICommand
{
    readonly ILayerContainer _container = layer.Parent as ILayerContainer ?? throw new InvalidOperationException("Layer is not in a stack.");
    readonly Node _parent = layer.Parent!;
    int _index;
    List<MaskPromotion> _promoted = [];
    public string Label => $"Remove {layer.Name}";

    public void Execute(CommandContext ctx)
    {
        _promoted = MaskPromotion.Run(ctx, Masks(layer).ToList());
        _index = _container.Layers.IndexOf(layer);
        _container.Layers.RemoveAt(_index);
        layer.Parent = null;
        ctx.Report(new NodeRemoved(layer, _parent, _index));
    }

    public void Undo(CommandContext ctx)
    {
        _container.Layers.Insert(_index, layer);
        layer.Parent = _parent;
        ctx.Report(new NodeAdded(layer, _parent, _index));
        MaskPromotion.Revert(ctx, _promoted);
    }
    static IEnumerable<MaskEffect> Masks(Layer l) => l is GroupLayer g ? l.Masks.Concat(g.Layers.SelectMany(Masks)) : l.Masks;
}

/// <summary>Moves a layer within its stack or into another stack or group. <paramref name="to"/> = position from bottom, counted without the layer.</summary>
public sealed class MoveLayerCommand(Layer layer, int to, ILayerContainer? into = null) : ICommand
{
    readonly ILayerContainer _source = layer.Parent as ILayerContainer ?? throw new InvalidOperationException("Layer is not in a stack.");
    int _from, _to;
    public string Label => $"Move {layer.Name}";

    public void Execute(CommandContext ctx)
    {
        var target = into ?? _source;
        for (var n = target as Node; n != null; n = n.Parent)
            if (n == layer) throw new InvalidOperationException("A group cannot be moved into itself.");
        _from = _source.Layers.IndexOf(layer);
        _to = Math.Clamp(to, 0, target.Layers.Count - (target == _source ? 1 : 0));
        Move(ctx, _source, _from, target, _to);
    }

    public void Undo(CommandContext ctx) => Move(ctx, into ?? _source, _to, _source, _from);

    void Move(CommandContext ctx, ILayerContainer source, int from, ILayerContainer target, int index)
    {
        source.Layers.RemoveAt(from);
        target.Layers.Insert(index, layer);
        layer.Parent = (Node)target;
        ctx.Report(new NodeMoved(layer, from, index));
    }
}

/// <summary>Inserts a mask effect into a layer's mask stack (index from bottom; -1 = top).</summary>
public sealed class AddMaskCommand(Layer layer, MaskEffect mask, int index = -1) : ICommand
{
    int _index = index;
    public MaskEffect Mask => mask;
    public string Label => $"Add {mask.Name}";

    public void Execute(CommandContext ctx)
    {
        if (_index < 0 || _index > layer.Masks.Count) _index = layer.Masks.Count;
        layer.Masks.Insert(_index, mask);
        mask.Parent = layer;
        ctx.Report(new NodeAdded(mask, layer, _index));
    }

    public void Undo(CommandContext ctx)
    {
        layer.Masks.RemoveAt(_index);
        mask.Parent = null;
        ctx.Report(new NodeRemoved(mask, layer, _index));
    }
}

public sealed class RemoveMaskCommand(MaskEffect mask) : ICommand
{
    readonly Layer _layer = mask.Parent as Layer ?? throw new InvalidOperationException("Mask effect is not on a layer.");
    int _index;
    List<MaskPromotion> _promoted = [];
    public string Label => $"Remove {mask.Name}";

    public void Execute(CommandContext ctx)
    {
        // An original with links only changes its place: one of the links goes instead.
        _promoted = MaskPromotion.Run(ctx, [mask]);
        if (_promoted.Count > 0) return;
        _index = _layer.Masks.IndexOf(mask);
        _layer.Masks.RemoveAt(_index);
        mask.Parent = null;
        ctx.Report(new NodeRemoved(mask, _layer, _index));
    }

    public void Undo(CommandContext ctx)
    {
        if (_promoted.Count > 0) { MaskPromotion.Revert(ctx, _promoted); return; }
        _layer.Masks.Insert(_index, mask);
        mask.Parent = _layer;
        ctx.Report(new NodeAdded(mask, _layer, _index));
    }
}

/// <summary>
/// Moves a mask effect to another layer or to another place on its own layer. The effect keeps its id, so painted pixels
/// stay. <paramref name="to"/> is the index from the bottom after the move (-1 = top).
/// </summary>
public sealed class MoveMaskCommand(MaskEffect mask, Layer target, int to = -1) : ICommand
{
    readonly Layer _source = mask.Parent as Layer ?? throw new InvalidOperationException("Mask effect is not on a layer.");
    int _from, _to;
    public string Label => $"Move {mask.Name}";

    public void Execute(CommandContext ctx)
    {
        _from = _source.Masks.IndexOf(mask);
        var count = target.Masks.Count - (target == _source ? 1 : 0);
        _to = to < 0 || to > count ? count : to;
        Move(ctx, _source, _from, target, _to);
    }

    public void Undo(CommandContext ctx) => Move(ctx, target, _to, _source, _from);

    void Move(CommandContext ctx, Layer source, int from, Layer into, int index)
    {
        source.Masks.RemoveAt(from);
        ctx.Report(new NodeRemoved(mask, source, from));
        into.Masks.Insert(index, mask);
        mask.Parent = into;
        source.Touch(); into.Touch();
        ctx.Report(new NodeAdded(mask, into, index));
    }
}

/// <summary>Sets the breakup generator of a mask effect, replacing the old one. Null removes it.</summary>
public sealed class SetBreakupCommand(MaskEffect effect, MaskEffect? breakup) : ICommand
{
    MaskEffect? _old;
    public string Label => breakup == null ? "Remove Breakup" : $"Set Breakup {breakup.Name}";

    public void Execute(CommandContext ctx)
    {
        if (breakup != null && !breakup.Type.CanBreakUp) throw new InvalidOperationException($"'{breakup.Type.DisplayName}' cannot be used as breakup.");
        _old = effect.Breakup;
        Swap(ctx, _old, breakup);
    }

    public void Undo(CommandContext ctx) => Swap(ctx, breakup, _old);

    void Swap(CommandContext ctx, MaskEffect? from, MaskEffect? to)
    {
        if (from != null)
        {
            effect.Breakup = null;
            from.Parent = null;
            ctx.Report(new NodeRemoved(from, effect, 0));
        }
        if (to == null) return;
        effect.Breakup = to;
        to.Parent = effect;
        // A breakup of its own is not supported: one level only.
        to.Breakup = null;
        ctx.Report(new NodeAdded(to, effect, 0));
    }
}

/// <summary>Sets the generator of a layer (bottom mask entry), replacing the old one. Null removes it.</summary>
public sealed class SetGeneratorCommand(Layer layer, MaskEffect? generator) : ICommand
{
    MaskEffect? _old;
    List<MaskEffect> _links = [];
    List<MaskPromotion> _promoted = [];
    public string Label => generator == null ? "Remove Generator" : $"Set Generator {generator.Name}";

    public void Execute(CommandContext ctx)
    {
        _old = layer.Generator;
        _links = [];
        _promoted = [];
        // Another type on an original: its links follow. Removing it: one link takes it over.
        if (_old is { LinkOf: null } && generator != null)
        {
            _links = MaskLinks.LinksTo(ctx.Project, _old).ToList();
            Retarget(ctx, generator);
        }
        else if (_old != null) _promoted = MaskPromotion.Run(ctx, [_old]);
        Swap(ctx, _promoted.Count > 0 ? null : _old, generator);
    }

    public void Undo(CommandContext ctx)
    {
        Swap(ctx, generator, _promoted.Count > 0 ? null : _old);
        if (_links.Count > 0) Retarget(ctx, _old!);
        MaskPromotion.Revert(ctx, _promoted);
    }

    void Retarget(CommandContext ctx, MaskEffect to)
    {
        foreach (var link in _links)
        {
            (link.LinkOf, link.Type, link.Name) = (to.Id, to.Type, to.Name);
            ctx.Report(new ParameterChanged(link, "link"));
        }
    }

    void Swap(CommandContext ctx, MaskEffect? from, MaskEffect? to)
    {
        if (from != null)
        {
            layer.Masks.RemoveAt(0);
            from.Parent = null;
            ctx.Report(new NodeRemoved(from, layer, 0));
        }
        if (to == null) return;
        layer.Masks.Insert(0, to);
        to.Parent = layer;
        ctx.Report(new NodeAdded(to, layer, 0));
    }
}
