using SPainter.Core.Geometry;
using SPainter.Gpu;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace SPainter.Rendering;

/// <summary>Small helpers to create and upload GPU resources (blocking uploads, fine for load-time data).</summary>
public static unsafe class Upload
{
    public static ID3D12Resource Buffer(GpuDevice gpu, ReadOnlySpan<byte> data, ResourceStates finalState)
    {
        var dst = gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None, ResourceDescription.Buffer((ulong)data.Length), ResourceStates.Common);
        using var staging = gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Upload), HeapFlags.None, ResourceDescription.Buffer((ulong)data.Length), ResourceStates.GenericRead);
        void* p;
        staging.Map(0, null, &p);
        data.CopyTo(new Span<byte>(p, data.Length));
        staging.Unmap(0);
        var size = (ulong)data.Length;
        OneShot(gpu, list =>
        {
            list.ResourceBarrierTransition(dst, ResourceStates.Common, ResourceStates.CopyDest);
            list.CopyBufferRegion(dst, 0, staging, 0, size);
            list.ResourceBarrierTransition(dst, ResourceStates.CopyDest, finalState);
        });
        return dst;
    }

    /// <summary>Uploads tightly packed RGBA32F pixels into a new texture.</summary>
    public static ID3D12Resource TextureRgba32F(GpuDevice gpu, ReadOnlySpan<float> rgba, int width, int height)
    {
        var desc = ResourceDescription.Texture2D(Format.R32G32B32A32_Float, (uint)width, (uint)height, 1, 1);
        var dst = gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None, desc, ResourceStates.CopyDest);
        PlacedSubresourceFootPrint fp; uint rows; ulong rowSize, total;
        gpu.Device.GetCopyableFootprints(desc, 0, 1, 0, &fp, &rows, &rowSize, out total);
        using var staging = gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Upload), HeapFlags.None, ResourceDescription.Buffer(total), ResourceStates.GenericRead);
        void* p;
        staging.Map(0, null, &p);
        fixed (float* src = rgba)
            for (var y = 0; y < height; y++)
                System.Buffer.MemoryCopy(src + y * width * 4, (byte*)p + y * (long)fp.Footprint.RowPitch, width * 16, width * 16);
        staging.Unmap(0);
        var footprint = fp;
        OneShot(gpu, list =>
        {
            list.CopyTextureRegion(new TextureCopyLocation(dst, 0), 0, 0, 0, new TextureCopyLocation(staging, footprint));
            list.ResourceBarrierTransition(dst, ResourceStates.CopyDest, ResourceStates.AllShaderResource);
        });
        return dst;
    }

    public static void OneShot(GpuDevice gpu, Action<ID3D12GraphicsCommandList4> record)
    {
        using var alloc = gpu.Device.CreateCommandAllocator(CommandListType.Direct);
        using var list = gpu.Device.CreateCommandList<ID3D12GraphicsCommandList4>(0, CommandListType.Direct, alloc);
        list.SetDescriptorHeaps(gpu.Bindless.Heap);
        record(list);
        list.Close();
        gpu.Queue.WaitCpu(gpu.Queue.Execute(list));
    }
}

/// <summary>Mesh on the GPU: vertex structured buffer (bindless SRV) + index buffer. Both are also ray tracing inputs.</summary>
public sealed unsafe class GpuMesh : IDisposable
{
    readonly GpuDevice _gpu;
    readonly ID3D12Resource _vb, _ib;
    public uint VertexSrv { get; }
    public uint IndexCount { get; }
    public uint VertexCount { get; }
    public IndexBufferView IndexView { get; }
    public ID3D12Resource VertexBuffer => _vb;
    public ID3D12Resource IndexBuffer => _ib;
    public MeshData Source { get; }

    public GpuMesh(GpuDevice gpu, MeshData mesh)
    {
        _gpu = gpu;
        Source = mesh;
        VertexCount = (uint)mesh.Vertices.Length;
        var stride = (uint)sizeof(MeshVertex);
        fixed (MeshVertex* v = mesh.Vertices)
            _vb = Upload.Buffer(gpu, new ReadOnlySpan<byte>(v, mesh.Vertices.Length * (int)stride), ResourceStates.AllShaderResource);
        fixed (uint* i = mesh.Indices)
            _ib = Upload.Buffer(gpu, new ReadOnlySpan<byte>(i, mesh.Indices.Length * 4), ResourceStates.IndexBuffer | ResourceStates.NonPixelShaderResource);
        VertexSrv = gpu.Bindless.CreateSrv(_vb, new ShaderResourceViewDescription
        {
            Format = Format.Unknown, ViewDimension = Vortice.Direct3D12.ShaderResourceViewDimension.Buffer, Shader4ComponentMapping = ShaderComponentMapping.Default,
            Buffer = new BufferShaderResourceView { NumElements = (uint)mesh.Vertices.Length, StructureByteStride = stride }
        });
        IndexCount = (uint)mesh.Indices.Length;
        IndexView = new IndexBufferView(_ib.GPUVirtualAddress, (uint)mesh.Indices.Length * 4, Format.R32_UInt);
    }

    public void Dispose() { _gpu.Bindless.Free(VertexSrv); _vb.Dispose(); _ib.Dispose(); }
}

/// <summary>All parts of a model on the GPU.</summary>
public sealed class GpuModel : IDisposable
{
    public ModelData Source { get; }
    public IReadOnlyList<GpuMesh> Parts { get; }

    public GpuModel(GpuDevice gpu, ModelData model)
    {
        Source = model;
        Parts = model.Parts.Where(p => p.Indices.Length > 0).Select(p => new GpuMesh(gpu, p)).ToList();
    }

    public void Dispose() { foreach (var p in Parts) p.Dispose(); }
}
