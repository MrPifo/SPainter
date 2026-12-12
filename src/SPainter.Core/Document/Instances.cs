namespace SPainter.Core.Document;

/// <summary>Rules for instance layers: they show the content of another layer or group, also from another texture set.</summary>
public static class Instances
{
    public static bool CanBeSource(Layer layer) => layer is FillLayer or PaintLayer or GroupLayer;
    public static Layer? Find(Project project, EntityId id) => project.Descendants().OfType<Layer>().FirstOrDefault(l => l.Id == id);

    /// <summary>True when an instance of <paramref name="source"/> inside <paramref name="target"/> would show itself.</summary>
    public static bool WouldRecurse(Project project, Layer source, ILayerContainer target)
    {
        var chain = new HashSet<Node>();
        for (var n = (Node?)target; n != null; n = n.Parent) chain.Add(n);
        return Content(project, source).Any(chain.Contains);
    }

    /// <summary>Hand painting follows the UVs of its own texture set, so it does not fit onto other meshes.</summary>
    public static bool HasPainting(Project project, Layer source) =>
        Content(project, source).Any(l => l is PaintLayer || l.Masks.Any(m => m.Type.Category == MaskCategory.Paint));

    /// <summary>The layer and everything it shows: group children and the sources of instances.</summary>
    public static IEnumerable<Layer> Content(Project project, Layer layer)
    {
        var seen = new HashSet<Layer>();
        var open = new Stack<Layer>([layer]);
        while (open.TryPop(out var l))
        {
            if (!seen.Add(l)) continue;
            yield return l;
            if (l is GroupLayer g) foreach (var c in g.Layers) open.Push(c);
            if (l is InstanceLayer i && Find(project, i.SourceId) is { } s) open.Push(s);
        }
    }
}
