using System.Runtime.InteropServices;
using SPainter.Gpu;
using SPainter.Rendering;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace SPainter.Engine;

/// <summary>Ray tracing scene of the whole model (all parts, hidden ones too): one BLAS per part, one TLAS. Used by inline ray queries.</summary>
public sealed unsafe class RayScene : IDisposable
{
    readonly GpuDevice _gpu;
    readonly List<ID3D12Resource> _keep = [];
    public uint TlasSrv { get; }
    /// <summary>StructuredBuffer&lt;uint2&gt; per instance: (vertex SRV, index SRV), for picking.</summary>
    public uint TableSrv { get; }
    readonly List<uint> _srvs = [];

    [StructLayout(LayoutKind.Sequential)]
    struct InstanceDesc
    {
        public fixed float Transform[12];
        public uint IdAndMask;
        public uint HitGroupAndFlags;
        public ulong AccelerationStructure;
    }

    public RayScene(GpuDevice gpu, GpuModel model)
    {
        _gpu = gpu;
        var device = gpu.Device;
        var blases = new List<ID3D12Resource>();
        var scratch = new List<ID3D12Resource>();
        var blasInputs = model.Parts.Select(p => new BuildRaytracingAccelerationStructureInputs
        {
            Type = RaytracingAccelerationStructureType.BottomLevel,
            Flags = RaytracingAccelerationStructureBuildFlags.PreferFastTrace,
            Layout = ElementsLayout.Array,
            DescriptorsCount = 1,
            GeometryDescriptions =
            [
                new RaytracingGeometryDescription(new RaytracingGeometryTrianglesDescription(
                    new GpuVirtualAddressAndStride(p.VertexBuffer.GPUVirtualAddress, 48), Format.R32G32B32_Float, p.VertexCount, 0,
                    p.IndexBuffer.GPUVirtualAddress, Format.R32_UInt, p.IndexCount), RaytracingGeometryFlags.Opaque)
            ]
        }).ToList();
        foreach (var input in blasInputs)
        {
            var info = device.GetRaytracingAccelerationStructurePrebuildInfo(input);
            blases.Add(Keep(Buffer(info.ResultDataMaxSizeInBytes, ResourceStates.RaytracingAccelerationStructure)));
            scratch.Add(Buffer(info.ScratchDataSizeInBytes, ResourceStates.UnorderedAccess));
        }

        var count = blases.Count;
        var instanceBuffer = Keep(device.CreateCommittedResource(new HeapProperties(HeapType.Upload), HeapFlags.None,
            ResourceDescription.Buffer((ulong)Math.Max(1, count) * (ulong)sizeof(InstanceDesc)), ResourceStates.GenericRead));
        void* mapped;
        instanceBuffer.Map(0, null, &mapped);
        var instances = (InstanceDesc*)mapped;
        for (var i = 0; i < count; i++)
        {
            var d = new InstanceDesc { IdAndMask = (uint)i | 0xFFu << 24, AccelerationStructure = blases[i].GPUVirtualAddress };
            d.Transform[0] = 1; d.Transform[5] = 1; d.Transform[10] = 1;
            instances[i] = d;
        }
        instanceBuffer.Unmap(0);

        var tlasInput = new BuildRaytracingAccelerationStructureInputs
        {
            Type = RaytracingAccelerationStructureType.TopLevel,
            Flags = RaytracingAccelerationStructureBuildFlags.PreferFastTrace,
            Layout = ElementsLayout.Array,
            DescriptorsCount = (uint)count,
            InstanceDescriptions = instanceBuffer.GPUVirtualAddress,
        };
        var tlasInfo = device.GetRaytracingAccelerationStructurePrebuildInfo(tlasInput);
        var tlas = Keep(Buffer(tlasInfo.ResultDataMaxSizeInBytes, ResourceStates.RaytracingAccelerationStructure));
        var tlasScratch = Buffer(Math.Max(tlasInfo.ScratchDataSizeInBytes, 256), ResourceStates.UnorderedAccess);

        Upload.OneShot(gpu, list =>
        {
            for (var i = 0; i < count; i++)
                list.BuildRaytracingAccelerationStructure(new BuildRaytracingAccelerationStructureDescription(blases[i].GPUVirtualAddress, blasInputs[i], 0, scratch[i].GPUVirtualAddress));
            list.ResourceBarrierUnorderedAccessView(null!);
            list.BuildRaytracingAccelerationStructure(new BuildRaytracingAccelerationStructureDescription(tlas.GPUVirtualAddress, tlasInput, 0, tlasScratch.GPUVirtualAddress));
            list.ResourceBarrierUnorderedAccessView(null!);
        });
        foreach (var s in scratch) s.Dispose();
        tlasScratch.Dispose();

        var table = new uint[Math.Max(1, count) * 2];
        for (var i = 0; i < count; i++)
        {
            var part = model.Parts[i];
            var ib = gpu.Bindless.CreateSrv(part.IndexBuffer, new ShaderResourceViewDescription
            {
                Format = Format.Unknown, ViewDimension = ShaderResourceViewDimension.Buffer, Shader4ComponentMapping = ShaderComponentMapping.Default,
                Buffer = new BufferShaderResourceView { NumElements = part.IndexCount, StructureByteStride = 4 },
            });
            _srvs.Add(ib);
            table[i * 2] = part.VertexSrv; table[i * 2 + 1] = ib;
        }
        var tableBuffer = Keep(Upload.Buffer(gpu, System.Runtime.InteropServices.MemoryMarshal.AsBytes(table.AsSpan()), ResourceStates.AllShaderResource));
        TableSrv = gpu.Bindless.CreateSrv(tableBuffer, new ShaderResourceViewDescription
        {
            Format = Format.Unknown, ViewDimension = ShaderResourceViewDimension.Buffer, Shader4ComponentMapping = ShaderComponentMapping.Default,
            Buffer = new BufferShaderResourceView { NumElements = (uint)Math.Max(1, count), StructureByteStride = 8 },
        });
        _srvs.Add(TableSrv);

        TlasSrv = gpu.Bindless.Allocate();
        device.CreateShaderResourceView(null, new ShaderResourceViewDescription
        {
            Format = Format.Unknown,
            ViewDimension = ShaderResourceViewDimension.RaytracingAccelerationStructure,
            Shader4ComponentMapping = ShaderComponentMapping.Default,
            RaytracingAccelerationStructure = new RaytracingAccelerationStructureShaderResourceView { Location = tlas.GPUVirtualAddress },
        }, gpu.Bindless.Cpu(TlasSrv));
    }

    ID3D12Resource Buffer(ulong size, ResourceStates state) => _gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None,
        ResourceDescription.Buffer(Math.Max(size, 256), ResourceFlags.AllowUnorderedAccess), state);

    ID3D12Resource Keep(ID3D12Resource r) { _keep.Add(r); return r; }

    public void Dispose()
    {
        _gpu.Bindless.Free(TlasSrv);
        foreach (var srv in _srvs) _gpu.Bindless.Free(srv);
        foreach (var r in _keep) r.Dispose();
    }
}
