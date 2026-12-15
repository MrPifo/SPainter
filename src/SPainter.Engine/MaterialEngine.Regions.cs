using SPainter.Core.Document;
using Vortice.Direct3D12;

namespace SPainter.Engine;

/// <summary>
/// While painting, only the area the brush touched is composited again. Every compositing pass runs over the same list of
/// rectangles (cells of 64 texels, so thread groups never overlap), which keeps the passes that blend on top of each other
/// correct. Layers that read neighbouring texels need the whole map.
/// </summary>
public sealed unsafe partial class MaterialEngine
{
    const int Cell = 64;
    readonly record struct Region(int X, int Y, int Width, int Height);
    List<Region>? _regions;
    int _regionSize;

    /// <summary>The root signature for compositing and painting, with the dispatch origin at zero.</summary>
    void Bind(ID3D12GraphicsCommandList4 list)
    {
        list.SetComputeRootSignature(_rs);
        var zero = stackalloc uint[2];
        list.SetComputeRoot32BitConstants(1, 2, zero, 0);
    }

    /// <summary>Dispatches a pass over a square map of the given size: the whole map, or only the current regions.</summary>
    void Groups(ID3D12GraphicsCommandList4 list, int size)
    {
        if (_regions == null) { list.Dispatch((uint)(size + 7) / 8, (uint)(size + 7) / 8, 1); return; }
        var origin = stackalloc uint[2];
        var scale = size / (double)_regionSize; // smaller for mip levels
        foreach (var r in _regions)
        {
            var x = (int)(r.X * scale) & ~7; var y = (int)(r.Y * scale) & ~7;
            var right = Math.Min(size, (int)Math.Ceiling((r.X + r.Width) * scale)); var bottom = Math.Min(size, (int)Math.Ceiling((r.Y + r.Height) * scale));
            if (right <= x || bottom <= y) continue;
            (origin[0], origin[1]) = ((uint)x, (uint)y);
            list.SetComputeRoot32BitConstants(1, 2, origin, 0);
            list.Dispatch((uint)(right - x + 7) / 8, (uint)(bottom - y + 7) / 8, 1);
        }
        (origin[0], origin[1]) = (0, 0);
        list.SetComputeRoot32BitConstants(1, 2, origin, 0);
    }

    /// <summary>Rectangles around the painted tiles, a little larger (normals read the neighbours). Null = the whole map.</summary>
    static List<Region>? Regions(int size, IReadOnlyCollection<(int X, int Y)> tiles)
    {
        var cells = (size + Cell - 1) / Cell;
        var marked = new bool[cells, cells];
        var count = 0;
        foreach (var (tx, ty) in tiles)
            for (var y = Math.Max(0, (ty * TileSize - 8) / Cell); y <= Math.Min(cells - 1, ((ty + 1) * TileSize + 7) / Cell); y++)
                for (var x = Math.Max(0, (tx * TileSize - 8) / Cell); x <= Math.Min(cells - 1, ((tx + 1) * TileSize + 7) / Cell); x++)
                    if (!marked[x, y]) { marked[x, y] = true; count++; }
        if (count > cells * cells * 0.6) return null;
        // Runs per row; a run that repeats in the next row makes the rectangle taller.
        var done = new List<Region>();
        var open = new Dictionary<(int X, int Width), Region>();
        for (var y = 0; y <= cells; y++)
        {
            var row = new Dictionary<(int X, int Width), Region>();
            for (var x = 0; y < cells && x < cells; x++)
            {
                if (!marked[x, y]) continue;
                var start = x;
                while (x < cells && marked[x, y]) x++;
                var key = (start, x - start);
                row[key] = open.Remove(key, out var above) ? above with { Height = above.Height + Cell } : new Region(start * Cell, y * Cell, (x - start) * Cell, Cell);
            }
            done.AddRange(open.Values);
            open = row;
        }
        return done;
    }

    /// <summary>A pass that reads other texels than its own cannot run on a part of the map.</summary>
    bool NeedsNeighbours(TextureSet set, ILayerContainer container, int depth = 0)
    {
        foreach (var layer in container.Layers)
        {
            if (!layer.Visible || layer.Opacity <= 0) continue;
            var content = layer is InstanceLayer instance ? FindLayer(set, instance.SourceId) : layer;
            if (content is AdjustLayer adjust && (adjust.Parameters.GetFloat("blur") > 0 || adjust.Parameters.GetFloat("sharpen") > 0 || adjust.Parameters.GetFloat("warp") > 0)) return true;
            if (content is GroupLayer group && depth < MaxDepth && NeedsNeighbours(set, group, depth + 1)) return true;
        }
        return false;
    }
}
