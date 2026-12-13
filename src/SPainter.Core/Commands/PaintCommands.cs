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
/// time; undo and redo write the tile snapshots back. Memory: only the tiles the stroke touched, compressed.
/// </summary>
public sealed class PaintStrokeCommand(Node target, IPixelSurface surface, int tileSize, IReadOnlyList<TileSnapshot> before, IReadOnlyList<TileSnapshot> after, string label) : ICommand
{
    readonly TileSnapshot[] _before = Pack(before), _after = Pack(after);
    bool _applied = true;
    public string Label => label;
    public Node Target => target;
    public long Bytes => _before.Sum(t => (long)t.Data.Length) + _after.Sum(t => (long)t.Data.Length);

    public void Execute(CommandContext ctx)
    {
        if (!_applied) surface.WriteTiles(target.Id, tileSize, Unpack(_after));
        _applied = false;
        ctx.Report(new PixelsChanged(target));
    }

    public void Undo(CommandContext ctx)
    {
        surface.WriteTiles(target.Id, tileSize, Unpack(_before));
        ctx.Report(new PixelsChanged(target));
    }

    /// <summary>Paint tiles are mostly empty or flat and shrink a lot (raw, one stroke kept about 10 MB in the history).</summary>
    static TileSnapshot[] Pack(IReadOnlyList<TileSnapshot> tiles)
    {
        var packed = new TileSnapshot[tiles.Count];
        Parallel.For(0, tiles.Count, i =>
        {
            using var ms = new MemoryStream();
            using (var z = new System.IO.Compression.ZLibStream(ms, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true)) z.Write(tiles[i].Data);
            packed[i] = tiles[i] with { Data = ms.ToArray() };
        });
        return packed;
    }
    static TileSnapshot[] Unpack(TileSnapshot[] tiles)
    {
        var raw = new TileSnapshot[tiles.Length];
        Parallel.For(0, tiles.Length, i =>
        {
            using var z = new System.IO.Compression.ZLibStream(new MemoryStream(tiles[i].Data), System.IO.Compression.CompressionMode.Decompress);
            using var ms = new MemoryStream();
            z.CopyTo(ms);
            raw[i] = tiles[i] with { Data = ms.ToArray() };
        });
        return raw;
    }
}
