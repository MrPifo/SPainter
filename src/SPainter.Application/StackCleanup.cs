using SPainter.Core.Commands;
using SPainter.Core.Document;

namespace SPainter.Application;

/// <summary>Finds layers and effects without any visible result. Anchor layers and instance sources always stay.</summary>
public static class StackCleanup
{
    public sealed record Item(Node Node, string Reason);

    public static IReadOnlyList<Item> Find(Project project, TextureSet set)
    {
        var sources = project.Descendants().OfType<InstanceLayer>().Select(i => i.SourceId).ToHashSet();
        var items = new List<Item>();
        // True when the layer has to stay because something else reads it.
        bool Needed(Layer l) => l.IsAnchor || sources.Contains(l.Id) || l is GroupLayer g && g.Layers.Any(Needed);
        string? Dead(Layer l)
        {
            if (!l.Visible) return "hidden";
            if (l.Opacity <= 0) return "opacity 0";
            if (l is FillLayer or PaintLayer && l is IParameterOwner o && o.Parameters.Schema.Parameters.Where(d => d.Id.StartsWith("use")).All(d => !o.Parameters.Get<bool>(d.Id))) return "writes no channel";
            if (l is InstanceLayer i && Instances.Find(project, i.SourceId) == null) return "instance without source";
            return null;
        }
        // True when the layer is listed for removal.
        bool Visit(Layer l)
        {
            var needed = Needed(l);
            if (!needed && Dead(l) is { } reason) { items.Add(new(l, reason)); return true; }
            if (l is GroupLayer g)
            {
                var start = items.Count;
                var gone = g.Layers.Count(Visit);
                if (!needed && gone == g.Layers.Count)
                {
                    items.RemoveRange(start, items.Count - start);
                    items.Add(new(l, "empty group"));
                    return true;
                }
            }
            items.AddRange(l.Masks.Where(m => !m.Visible).Select(m => new Item(m, "hidden effect")));
            return false;
        }
        foreach (var l in set.Stack.Layers) Visit(l);
        // A texture set keeps at least one layer.
        if (items.Count(i => i.Node is Layer l && l.Parent == set.Stack) == set.Stack.Layers.Count && set.Stack.Layers.Count > 0)
            items.RemoveAll(i => i.Node == set.Stack.Layers[0]);
        return items;
    }

    public static void Apply(CommandBus bus, IReadOnlyList<Item> items, CommandOrigin origin = CommandOrigin.Ui)
    {
        using var _ = bus.BeginGroup("Clean Up Stack");
        foreach (var item in items)
            bus.Execute(item.Node is MaskEffect m ? new RemoveMaskCommand(m) : new RemoveLayerCommand((Layer)item.Node), origin);
    }
}
