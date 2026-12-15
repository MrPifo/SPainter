using SPainter.Core.Document;

namespace SPainter.Core.Commands;

/// <summary>
/// Before an original mask leaves the document it moves to the place of one of its links, so the other links keep working.
/// The painted pixels stay with it, because it keeps its id.
/// </summary>
sealed class MaskPromotion
{
    readonly MaskEffect _source, _link;
    readonly Layer _from, _to;
    readonly int _fromIndex, _toIndex;
    readonly (bool Visible, float Opacity, MaskBlend Blend) _old;

    MaskPromotion(MaskEffect source, MaskEffect link)
    {
        (_source, _link) = (source, link);
        (_from, _to) = ((Layer)source.Parent!, (Layer)link.Parent!);
        _fromIndex = _from.Masks.IndexOf(source);
        _toIndex = _to.Masks.IndexOf(link);
        if (_to == _from && _fromIndex < _toIndex) _toIndex--;
        _old = (source.Visible, source.Opacity, source.Blend);
    }

    /// <summary>Moves every original of <paramref name="leaving"/> that has a link which stays.</summary>
    public static List<MaskPromotion> Run(CommandContext ctx, IReadOnlyCollection<MaskEffect> leaving)
    {
        var done = new List<MaskPromotion>();
        foreach (var source in leaving.Where(m => m.LinkOf == null).ToList())
            if (MaskLinks.LinksTo(ctx.Project, source).FirstOrDefault(l => l.Parent is Layer && !leaving.Contains(l)) is { } link)
            {
                var promotion = new MaskPromotion(source, link);
                promotion.Execute(ctx);
                done.Add(promotion);
            }
        return done;
    }

    public static void Revert(CommandContext ctx, List<MaskPromotion> done)
    {
        for (var i = done.Count - 1; i >= 0; i--) done[i].Undo(ctx);
    }

    void Execute(CommandContext ctx)
    {
        _from.Masks.Remove(_source);
        ctx.Report(new NodeRemoved(_source, _from, _fromIndex));
        _to.Masks.Remove(_link);
        ctx.Report(new NodeRemoved(_link, _to, _toIndex));
        _to.Masks.Insert(_toIndex, _source);
        _source.Parent = _to;
        (_source.Visible, _source.Opacity, _source.Blend) = (_link.Visible, _link.Opacity, _link.Blend);
        _from.Touch(); _to.Touch();
        ctx.Report(new NodeAdded(_source, _to, _toIndex));
    }

    void Undo(CommandContext ctx)
    {
        _to.Masks.RemoveAt(_toIndex);
        ctx.Report(new NodeRemoved(_source, _to, _toIndex));
        (_source.Visible, _source.Opacity, _source.Blend) = _old;
        _to.Masks.Insert(_toIndex, _link);
        ctx.Report(new NodeAdded(_link, _to, _toIndex));
        _from.Masks.Insert(_fromIndex, _source);
        _source.Parent = _from;
        _from.Touch(); _to.Touch();
        ctx.Report(new NodeAdded(_source, _from, _fromIndex));
    }
}
