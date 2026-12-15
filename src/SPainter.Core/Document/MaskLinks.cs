namespace SPainter.Core.Document;

/// <summary>
/// A linked mask effect (<see cref="MaskEffect.LinkOf"/>) takes type, parameters, breakup and painted pixels from its
/// original. Visibility, opacity and blend mode belong to each place.
/// </summary>
public static class MaskLinks
{
    /// <summary>The effect that holds the settings: the original of a link, else the effect itself.</summary>
    public static MaskEffect Source(MaskEffect mask)
    {
        if (mask.LinkOf is not { } id || ProjectOf(mask) is not { } project) return mask;
        return project.Find(id) as MaskEffect ?? mask;
    }

    /// <summary>A new link to the effect (to its original when it is a link itself), not yet on a layer.</summary>
    public static MaskEffect CreateLink(MaskEffect target)
    {
        var source = Source(target);
        var link = MaskEffect.Create(source.Type.TypeId);
        link.Breakup = null;
        link.LinkOf = source.Id;
        link.Name = source.Name;
        link.Blend = target.Blend;
        link.Opacity = target.Opacity;
        return link;
    }

    internal static IEnumerable<MaskEffect> LinksTo(Project project, MaskEffect source) =>
        project.Descendants().OfType<MaskEffect>().Where(m => m.LinkOf == source.Id);

    static Project? ProjectOf(Node? node)
    {
        while (node != null && node is not Project) node = node.Parent;
        return node as Project;
    }
}
