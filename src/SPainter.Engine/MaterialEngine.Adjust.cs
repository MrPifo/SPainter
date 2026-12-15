using SPainter.Core.Document;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace SPainter.Engine;

/// <summary>Adjustment layers: one filter pass per affected map, reading from a copy.</summary>
public sealed unsafe partial class MaterialEngine
{
    readonly Dictionary<(int Size, Format Format), GpuTexture> _adjustCopies = [];

    void AdjustOp(Pass p, AdjustLayer layer, GpuTexture? mask, float opacity)
    {
        var v = layer.Parameters;
        var blur = v.GetFloat("blur");
        var sharpen = v.GetFloat("sharpen");
        var warp = v.GetFloat("warp");
        var filtered = blur > 0 || sharpen > 0 || warp > 0;
        var color = v.Get<bool>("useColor") && (filtered || v.GetFloat("hue") != 0 || v.GetFloat("saturation") != 1 || v.GetFloat("brightness") != 0 || v.GetFloat("contrast") != 1);
        var material = v.Get<bool>("useRoughness") && (filtered || v.GetFloat("roughness") != 0);
        var height = v.Get<bool>("useHeight") && filtered;
        var k = stackalloc uint[20];
        var f = (float*)k;
        foreach (var (map, target, on) in new[] { (0u, p.Maps.Color, color), (1u, p.Maps.Material, material), (2u, p.Maps.Height, height), (3u, p.Maps.Specular, p.Maps.HasSpecular && filtered && v.Get<bool>("useColor")) })
        {
            if (!on) continue;
            if (!_adjustCopies.TryGetValue((p.Maps.Size, target.Format), out var copy))
                _adjustCopies[(p.Maps.Size, target.Format)] = copy = new GpuTexture(_gpu, target.Format, p.Maps.Size, "adjust copy");
            target.To(p.List, ResourceStates.CopySource);
            copy.To(p.List, ResourceStates.CopyDest);
            p.List.CopyResource(copy.Resource, target.Resource);
            target.ToUav(p.List);
            copy.ToSrv(p.List);
            k[0] = copy.Srv; k[1] = target.Uav; k[2] = mask?.Srv ?? NoTexture; k[3] = p.Maps.Position.Srv;
            k[4] = (uint)p.Maps.Size; k[5] = map; f[6] = opacity; f[7] = blur;
            f[8] = sharpen; f[9] = v.GetFloat("hue"); f[10] = v.GetFloat("saturation"); f[11] = v.GetFloat("brightness");
            f[12] = v.GetFloat("contrast"); f[13] = v.GetFloat("roughness"); f[14] = warp; f[15] = v.GetFloat("warpScale");
            f[16] = p.InvExtent;
            p.List.SetPipelineState(_adjust);
            p.List.SetComputeRoot32BitConstants(0, 20, k, 0);
            Groups(p.List, p.Maps.Size);
            p.List.ResourceBarrierUnorderedAccessView(null!);
        }
        p.Layers++;
    }

    void TrimAdjust(HashSet<int>? keep)
    {
        foreach (var key in _adjustCopies.Keys.Where(k => keep?.Contains(k.Size) != true).ToList()) { _adjustCopies[key].Dispose(); _adjustCopies.Remove(key); }
    }
}
