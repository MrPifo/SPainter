using SPainter.Core.Document;

namespace SPainter.Core.Commands;

/// <summary>Pixels of one square tile of one paint texture (raw texel bytes, row by row).</summary>
public sealed record TileSnapshot(int Texture, int TileX, int TileY, byte[] Data);

/// <summary>Where paint pixels live (the GPU paint store). Implemented outside Core.</summary>
public interface IPixelSurface
{
    void WriteTiles(EntityId target, int tileSize, IReadOnlyList<TileSnapshot> tiles);
}

/// <summary>
/// One brush stroke or fill as an undo step. The pixels are already on the GPU when the command is executed the first
/// time; undo and redo write the tile snapshots back. Memory: only the tiles the stroke touched.
/// </summary>
public sealed class PaintStrokeCommand(Node target, IPixelSurface surface, int tileSize, IReadOnlyList<TileSnapshot> before, IReadOnlyList<TileSnapshot> after, string label) : ICommand
{
    bool _applied = true;
    public string Label => label;
    public Node Target => target;
    public long Bytes => before.Sum(t => (long)t.Data.Length) + after.Sum(t => (long)t.Data.Length);

    public void Execute(CommandContext ctx)
    {
        if (!_applied) surface.WriteTiles(target.Id, tileSize, after);
        _applied = false;
        ctx.Report(new PixelsChanged(target));
    }

    public void Undo(CommandContext ctx)
    {
        surface.WriteTiles(target.Id, tileSize, before);
        ctx.Report(new PixelsChanged(target));
    }
}
