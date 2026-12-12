using SPainter.Gpu;
using SPainter.Rendering;
using Vortice.Direct3D12;

namespace SPainter.Engine;

/// <summary>Blocking GPU to CPU copies (bake statistics, export).</summary>
public static unsafe class Readback
{
    /// <summary>Copies a texture into tightly packed rows (row 0 = top). <paramref name="bytesPerTexel"/> must match the format.</summary>
    public static byte[] Texture(GpuDevice gpu, GpuTexture tex, int bytesPerTexel)
    {
        var desc = tex.Resource.Description;
        PlacedSubresourceFootPrint fp; uint rows; ulong rowSize, total;
        gpu.Device.GetCopyableFootprints(desc, 0, 1, 0, &fp, &rows, &rowSize, out total);
        using var buffer = gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Readback), HeapFlags.None, ResourceDescription.Buffer(total), ResourceStates.CopyDest);
        var footprint = fp;
        Upload.OneShot(gpu, list =>
        {
            var before = tex.State;
            tex.To(list, ResourceStates.CopySource);
            list.CopyTextureRegion(new TextureCopyLocation(buffer, footprint), 0, 0, 0, new TextureCopyLocation(tex.Resource, 0));
            tex.To(list, before);
        });
        var size = tex.Size;
        var result = new byte[size * size * bytesPerTexel];
        void* p;
        buffer.Map(0, null, &p);
        fixed (byte* dst = result)
            for (var y = 0; y < size; y++)
                Buffer.MemoryCopy((byte*)p + y * (long)footprint.Footprint.RowPitch, dst + y * (long)size * bytesPerTexel, size * bytesPerTexel, size * bytesPerTexel);
        buffer.Unmap(0);
        return result;
    }
}
