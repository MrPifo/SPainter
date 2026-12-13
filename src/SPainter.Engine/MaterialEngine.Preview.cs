using SPainter.Core.Document;
using SPainter.Rendering;
using Vortice.Direct3D12;

namespace SPainter.Engine;

/// <summary>
/// Preview resolution: sets larger than <see cref="PreviewLimit"/> are computed at that size and only the export uses the set resolution.
/// Sets with hand paint stay full size, so no stroke loses detail. Mesh maps are baked at the preview size and scaled when the size changes.
/// </summary>
public sealed partial class MaterialEngine
{
    TextureSet? _full;
    SetMaps? _parked;
    /// <summary>Largest map size of the viewport, 0 = always the set resolution.</summary>
    public int PreviewLimit { get; set; }
    public int SizeOf(TextureSet set) => _full == set || PreviewLimit <= 0 || set.Resolution <= PreviewLimit || HasPaintNodes(set, set.Stack, []) ? set.Resolution : PreviewLimit;
    bool HasPaintNodes(TextureSet set, ILayerContainer container, HashSet<Layer> seen) => container.Layers.Any(l => HasPaintNode(set, l, seen));
    bool HasPaintNode(TextureSet set, Layer l, HashSet<Layer> seen) =>
        seen.Add(l) && (l is PaintLayer
            || l.Masks.Any(m => m.Type.TypeId == "sp.mask.paint")
            || l is GroupLayer g && HasPaintNodes(set, g, seen)
            || l is InstanceLayer i && FindLayer(set, i.SourceId) is { } source && HasPaintNode(set, source, seen));
    /// <summary>For the export: the set's maps at full resolution until disposed. The preview maps stay as they are. Null when they already are full size.</summary>
    public IDisposable? FullResolution(TextureSet set)
    {
        if (_model == null || SizeOf(set) == set.Resolution) return null;
        var preview = Update(set, true)!;
        _sets.Remove(set);
        (_full, _parked) = (set, preview);
        return new Scope(() =>
        {
            _gpu.Queue.Flush();
            if (_sets.Remove(set, out var full)) full.Dispose();
            _sets[set] = preview;
            (_full, _parked) = (null, null);
            TrimScratch();
        });
    }
    sealed class Scope(Action end) : IDisposable { public void Dispose() => end(); }
    /// <summary>Takes over a finished bake from maps of another size. False when there is none to take.</summary>
    bool CarryBake(SetMaps? from, SetMaps to)
    {
        if (from is not { Baked: true, BakeIncomplete: false } || from.Resolution != to.Resolution || from.StructKey != StructKey()) return false;
        var source = MeshMapTextures(from);
        var target = MeshMapTextures(to);
        for (var i = 0; i < source.Length; i++)
            if (source[i] == from.IdMap) CopyNearest(source[i], target[i]);
            else Resample(source[i], target[i]);
        (to.CurvatureGain, to.BakeStamp, to.Baked) = (from.CurvatureGain, from.BakeStamp, true);
        return true;
    }
    void Resample(GpuTexture source, GpuTexture target) => Upload.OneShot(_gpu, list =>
    {
        list.SetComputeRootSignature(_rs);
        list.SetPipelineState(_resample);
        source.ToSrv(list); target.ToUav(list);
        Dispatch(list, target.Size, source.Srv, target.Uav, (uint)target.Size, 0);
        target.ToSrv(list);
    });
    /// <summary>ID colors must not blend: part borders would turn into other parts.</summary>
    void CopyNearest(GpuTexture source, GpuTexture target)
    {
        var bpp = BytesPerTexel(source);
        var pixels = Readback.Texture(_gpu, source, bpp);
        var scaled = new byte[(long)target.Size * target.Size * bpp];
        for (var y = 0; y < target.Size; y++)
            for (var x = 0; x < target.Size; x++)
                Array.Copy(pixels, ((long)(y * source.Size / target.Size) * source.Size + x * source.Size / target.Size) * bpp, scaled, ((long)y * target.Size + x) * bpp, bpp);
        UploadTexture(target, scaled);
    }
}
