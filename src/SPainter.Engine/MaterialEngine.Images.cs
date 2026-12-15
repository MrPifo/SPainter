using System.Numerics;
using SPainter.Core.Config;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using SPainter.Core.Parameters;
using SPainter.Rendering;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace SPainter.Engine;

/// <summary>Image files used by fill layers and image masks: RGBA8 with a full mip chain, cached by path.</summary>
public sealed unsafe partial class MaterialEngine
{
    sealed class ImageTexture(ID3D12Resource resource, uint srv) { public ID3D12Resource Resource = resource; public uint Srv = srv; }

    [StructLayout(LayoutKind.Sequential)]
    struct FillExtra
    {
        public uint ColorMap, RoughMap, MetalMap, NormalMap, HeightMap, AoMap, EmissionMap, OpacityMap;
        public uint Projection; public float Tiling, Sharpness, NormalStrength, OpacityValue; public uint NormalFlipY; public float Variation, VariationScale;
        public Vector3 SpecularColor; public uint SpecularMap;
    }

    static readonly int FillSlots = AppConfig.Limits.Engine.FillSlots;
    readonly Dictionary<string, ImageTexture?> _images = new(StringComparer.OrdinalIgnoreCase);
    UploadBuffer? _fillExtra;
    uint _fillExtraSrv = uint.MaxValue;
    int _fillSlot;

    /// <summary>Decodes an image file to RGBA8 (top row first). Set by the app (the engine does not reference image codecs).</summary>
    public Func<string, (int Width, int Height, byte[] Rgba)?>? ImageLoader { get; set; }

    /// <summary>Bindless SRV of an image, or NoTexture when empty or not loadable (logged once).</summary>
    uint ImageSrv(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return NoTexture;
        if (_images.TryGetValue(path, out var cached)) return cached?.Srv ?? NoTexture;
        ImageTexture? tex = null;
        try
        {
            if (ImageLoader?.Invoke(path) is { } img) tex = UploadImage(img.Width, img.Height, img.Rgba);
            else _log.LogWarning("Image not found or not readable: {Path}", path);
        }
        catch (Exception e) { _log.LogWarning(e, "Image could not be loaded: {Path}", path); }
        _images[path] = tex;
        return tex?.Srv ?? NoTexture;
    }

    /// <summary>Forgets cached images (call when files changed).</summary>
    public void ReloadImages()
    {
        _gpu.Queue.Flush();
        foreach (var t in _images.Values) if (t != null) { _gpu.Bindless.Free(t.Srv); t.Resource.Dispose(); }
        _images.Clear();
        foreach (var s in _sets.Values) s.ForceComposite = true;
    }

    ImageTexture UploadImage(int w, int h, byte[] rgba)
    {
        // CPU box mips (images are loaded once).
        var levels = new List<(int W, int H, byte[] Px)> { (w, h, rgba) };
        while (levels[^1].W > 1 || levels[^1].H > 1)
        {
            var (pw, ph, pp) = levels[^1];
            int nw = Math.Max(1, pw / 2), nh = Math.Max(1, ph / 2);
            var np = new byte[nw * nh * 4];
            for (var y = 0; y < nh; y++)
                for (var x = 0; x < nw; x++)
                    for (var c = 0; c < 4; c++)
                    {
                        int x0 = Math.Min(x * 2, pw - 1), x1 = Math.Min(x * 2 + 1, pw - 1), y0 = Math.Min(y * 2, ph - 1), y1 = Math.Min(y * 2 + 1, ph - 1);
                        np[(y * nw + x) * 4 + c] = (byte)((pp[(y0 * pw + x0) * 4 + c] + pp[(y0 * pw + x1) * 4 + c] + pp[(y1 * pw + x0) * 4 + c] + pp[(y1 * pw + x1) * 4 + c] + 2) / 4);
                    }
            levels.Add((nw, nh, np));
        }
        var desc = ResourceDescription.Texture2D(Format.R8G8B8A8_UNorm, (uint)w, (uint)h, 1, (ushort)levels.Count);
        var res = _gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None, desc, ResourceStates.CopyDest);
        var fps = new PlacedSubresourceFootPrint[levels.Count];
        var rows = new uint[levels.Count];
        var rowSizes = new ulong[levels.Count];
        ulong total;
        fixed (PlacedSubresourceFootPrint* f = fps) fixed (uint* r = rows) fixed (ulong* rs = rowSizes)
            _gpu.Device.GetCopyableFootprints(desc, 0, (uint)levels.Count, 0, f, r, rs, out total);
        using var staging = _gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Upload), HeapFlags.None, ResourceDescription.Buffer(total), ResourceStates.GenericRead);
        void* p;
        staging.Map(0, null, &p);
        for (var m = 0; m < levels.Count; m++)
            fixed (byte* src = levels[m].Px)
                for (var y = 0; y < levels[m].H; y++)
                    Buffer.MemoryCopy(src + (long)y * levels[m].W * 4, (byte*)p + (long)fps[m].Offset + y * (long)fps[m].Footprint.RowPitch, levels[m].W * 4, levels[m].W * 4);
        staging.Unmap(0);
        Rendering.Upload.OneShot(_gpu, list =>
        {
            for (var m = 0; m < levels.Count; m++)
                list.CopyTextureRegion(new TextureCopyLocation(res, (uint)m), 0, 0, 0, new TextureCopyLocation(staging, fps[m]));
            list.ResourceBarrierTransition(res, ResourceStates.CopyDest, ResourceStates.AllShaderResource);
        });
        return new ImageTexture(res, _gpu.Bindless.CreateSrv(res));
    }

    /// <summary>Writes the image settings of a fill layer into the next slot of the pass (StructuredBuffer).</summary>
    int WriteFillExtra(ParameterBag v)
    {
        if (_fillExtra == null)
        {
            _fillExtra = new UploadBuffer(_gpu.Device, FillSlots * sizeof(FillExtra), "fill images");
            _fillExtraSrv = _fillExtra.Srv(_gpu, sizeof(FillExtra), FillSlots);
        }
        var slot = _fillSlot++ % FillSlots;
        var specular = v.GetColor("specularColor");
        ((FillExtra*)_fillExtra.Ptr)[slot] = new FillExtra
        {
            ColorMap = ImageSrv(v.Get<string>("baseColorMap")), RoughMap = ImageSrv(v.Get<string>("roughnessMap")), MetalMap = ImageSrv(v.Get<string>("metallicMap")),
            NormalMap = ImageSrv(v.Get<string>("normalMap")), HeightMap = ImageSrv(v.Get<string>("heightMap")), AoMap = ImageSrv(v.Get<string>("aoMap")),
            EmissionMap = ImageSrv(v.Get<string>("emissionMap")), OpacityMap = ImageSrv(v.Get<string>("opacityMap")),
            Projection = v.Get<string>("projection") == "Triplanar" ? 1u : 0u, Tiling = v.GetFloat("tiling"), Sharpness = v.GetFloat("triplanarBlend"),
            NormalStrength = v.GetFloat("normalStrength"), OpacityValue = v.GetFloat("opacityValue"), NormalFlipY = v.Get<bool>("normalFlipY") ? 1u : 0u,
            Variation = v.GetFloat("roughnessVariation"), VariationScale = v.GetFloat("variationScale"),
            SpecularColor = new(specular.R, specular.G, specular.B), SpecularMap = ImageSrv(v.Get<string>("specularMap")),
        };
        return slot;
    }

    void DisposeImages()
    {
        foreach (var t in _images.Values) if (t != null) { _gpu.Bindless.Free(t.Srv); t.Resource.Dispose(); }
        _images.Clear();
        if (_fillExtra != null) { _gpu.Bindless.Free(_fillExtraSrv); _fillExtra.Dispose(); }
    }
}
