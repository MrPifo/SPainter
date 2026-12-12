using SPainter.Gpu;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace SPainter.Engine;

/// <summary>2D texture with bindless SRV and UAV and a tracked resource state.</summary>
public sealed class GpuTexture : IDisposable
{
    readonly GpuDevice _gpu;
    public ID3D12Resource Resource { get; }
    public uint Srv { get; }
    public uint Uav { get; }
    public int Size { get; }
    public Format Format { get; }
    public ResourceStates State { get; private set; }
    /// <summary>Number of mip levels (1 = none). The SRV covers all levels, <see cref="Uav"/> is level 0.</summary>
    public int MipLevels { get; }
    readonly uint[] _mipUavs;

    public GpuTexture(GpuDevice gpu, Format format, int size, string name, ResourceFlags extra = ResourceFlags.None, bool mips = false)
    {
        _gpu = gpu;
        Size = size;
        Format = format;
        MipLevels = mips ? (int)Math.Log2(size) + 1 : 1;
        State = ResourceStates.AllShaderResource;
        Resource = gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None,
            ResourceDescription.Texture2D(format, (uint)size, (uint)size, 1, (ushort)MipLevels, flags: ResourceFlags.AllowUnorderedAccess | extra), State);
        Resource.Name = name;
        Srv = gpu.Bindless.CreateSrv(Resource);
        Uav = gpu.Bindless.CreateUav(Resource);
        _mipUavs = new uint[MipLevels];
        _mipUavs[0] = Uav;
        for (var i = 1; i < MipLevels; i++)
            _mipUavs[i] = gpu.Bindless.CreateUav(Resource, new UnorderedAccessViewDescription
            {
                Format = format, ViewDimension = UnorderedAccessViewDimension.Texture2D, Texture2D = new Texture2DUnorderedAccessView { MipSlice = (uint)i },
            });
    }

    /// <summary>UAV of one mip level.</summary>
    public uint MipUav(int level) => _mipUavs[level];

    /// <summary>Records a transition if the state differs.</summary>
    public void To(ID3D12GraphicsCommandList4 list, ResourceStates state)
    {
        if (State == state) return;
        list.ResourceBarrierTransition(Resource, State, state);
        State = state;
    }

    public void ToUav(ID3D12GraphicsCommandList4 list) => To(list, ResourceStates.UnorderedAccess);
    public void ToSrv(ID3D12GraphicsCommandList4 list) => To(list, ResourceStates.AllShaderResource);

    public void Dispose()
    {
        _gpu.Bindless.Free(Srv);
        foreach (var u in _mipUavs) _gpu.Bindless.Free(u);
        Resource.Dispose();
    }
}
