using System.Diagnostics;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.Dxc;
using Vortice.DXGI;

namespace SpikeS4;

public record MapSpec(string Name, int Mode, Format Format, int Channels, int BytesPerChannel);

/// <summary>Minimal D3D12 compute: generate test content, pack maps, read back to CPU.</summary>
public sealed unsafe class Gpu : IDisposable
{
    public readonly ID3D12Device Device;
    readonly ID3D12CommandQueue _queue;
    readonly ID3D12CommandAllocator _alloc;
    readonly ID3D12GraphicsCommandList _list;
    readonly ID3D12Fence _fence;
    readonly ID3D12DescriptorHeap _heap;
    readonly uint _inc;
    readonly (ID3D12RootSignature rs, ID3D12PipelineState pso) _gen, _pack;
    ulong _fv;
    public string AdapterName = "";

    public Gpu()
    {
        using var factory = DXGI.CreateDXGIFactory2<IDXGIFactory6>(false);
        factory.EnumAdapterByGpuPreference(0, GpuPreference.HighPerformance, out IDXGIAdapter1? adapter).CheckError();
        AdapterName = adapter!.Description1.Description;
        Device = D3D12.D3D12CreateDevice<ID3D12Device>(adapter, FeatureLevel.Level_12_0);
        adapter.Dispose();
        _queue = Device.CreateCommandQueue(new CommandQueueDescription(CommandListType.Direct));
        _alloc = Device.CreateCommandAllocator(CommandListType.Direct);
        _list = Device.CreateCommandList<ID3D12GraphicsCommandList>(0, CommandListType.Direct, _alloc);
        _list.Close();
        _fence = Device.CreateFence(0);
        _heap = Device.CreateDescriptorHeap(new DescriptorHeapDescription(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView, 64, DescriptorHeapFlags.ShaderVisible));
        _inc = Device.GetDescriptorHandleIncrementSize(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
        _gen = Build(Shaders.Generate);
        _pack = Build(Shaders.Pack);
    }

    (ID3D12RootSignature, ID3D12PipelineState) Build(string src)
    {
        using var result = DxcCompiler.Compile(DxcShaderStage.Compute, src, "main", new DxcCompilerOptions { ShaderModel = DxcShaderModel.Model6_0 });
        if (result.GetStatus().Failure) throw new Exception(result.GetErrors());
        var bytecode = result.GetObjectBytecodeArray();
        var rs = Device.CreateRootSignature(0, bytecode.AsSpan());
        var pso = Device.CreateComputePipelineState<ID3D12PipelineState>(new ComputePipelineStateDescription { RootSignature = rs, ComputeShader = bytecode });
        return (rs, pso);
    }

    CpuDescriptorHandle Cpu(int i) => _heap.GetCPUDescriptorHandleForHeapStart() + (int)(i * _inc);
    GpuDescriptorHandle GpuH(int i) => _heap.GetGPUDescriptorHandleForHeapStart() + (int)(i * _inc);

    ID3D12Resource Tex(int size, Format f) => Device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None,
        ResourceDescription.Texture2D(f, (uint)size, (uint)size, 1, 1, flags: ResourceFlags.AllowUnorderedAccess), ResourceStates.UnorderedAccess);

    public ID3D12Resource[] CreateChannels(int size)
    {
        var fmts = new[] { Format.R16G16B16A16_Float, Format.R16G16B16A16_Float, Format.R32G32B32A32_Float };
        var ch = fmts.Select(f => Tex(size, f)).ToArray();
        for (var i = 0; i < 3; i++)
        {
            Device.CreateUnorderedAccessView(ch[i], null, null, Cpu(i));
            Device.CreateShaderResourceView(ch[i], null, Cpu(3 + i));
        }
        Begin();
        _list.SetComputeRootSignature(_gen.rs);
        _list.SetPipelineState(_gen.pso);
        _list.SetDescriptorHeaps(_heap);
        var k = stackalloc uint[] { (uint)size, 7u, 0u, 0u };
        _list.SetComputeRoot32BitConstants(0, 4, (nint)k, 0);
        _list.SetComputeRootDescriptorTable(1, GpuH(0));
        _list.Dispatch((uint)(size + 7) / 8, (uint)(size + 7) / 8, 1);
        End();
        return ch;
    }

    /// <summary>Packs all maps on the GPU, copies to readback buffers, waits once. Returns tightly packed CPU bytes per map.</summary>
    public byte[][] PackAndReadback(int size, MapSpec[] maps, out double gpuMs, out double copyMs)
    {
        var sw = Stopwatch.StartNew();
        var outs = new ID3D12Resource[maps.Length];
        var readbacks = new ID3D12Resource[maps.Length];
        var footprints = new PlacedSubresourceFootPrint[maps.Length];
        Begin();
        _list.SetComputeRootSignature(_pack.rs);
        _list.SetPipelineState(_pack.pso);
        _list.SetDescriptorHeaps(_heap);
        _list.SetComputeRootDescriptorTable(1, GpuH(3));
        for (var m = 0; m < maps.Length; m++)
        {
            outs[m] = Tex(size, maps[m].Format);
            Device.CreateUnorderedAccessView(outs[m], null, null, Cpu(8 + m));
            var k = stackalloc uint[] { (uint)size, (uint)maps[m].Mode, 0u, 0u };
            _list.SetComputeRoot32BitConstants(0, 4, (nint)k, 0);
            _list.SetComputeRootDescriptorTable(2, GpuH(8 + m));
            _list.Dispatch((uint)(size + 7) / 8, (uint)(size + 7) / 8, 1);
            var desc = outs[m].Description;
            PlacedSubresourceFootPrint fp; uint rows; ulong rowSize, total;
            Device.GetCopyableFootprints(desc, 0, 1, 0, &fp, &rows, &rowSize, out total);
            footprints[m] = fp;
            readbacks[m] = Device.CreateCommittedResource(new HeapProperties(HeapType.Readback), HeapFlags.None, ResourceDescription.Buffer(total), ResourceStates.CopyDest);
            _list.ResourceBarrierTransition(outs[m], ResourceStates.UnorderedAccess, ResourceStates.CopySource);
            _list.CopyTextureRegion(new TextureCopyLocation(readbacks[m], fp), 0, 0, 0, new TextureCopyLocation(outs[m], 0));
        }
        End();
        gpuMs = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        var result = new byte[maps.Length][];
        Parallel.For(0, maps.Length, m =>
        {
            var rowBytes = size * maps[m].Channels * maps[m].BytesPerChannel;
            var gpuRow = maps[m].Format switch { Format.R8_UNorm => size, Format.R16_UNorm => size * 2, _ => size * 4 };
            var dst = new byte[size * rowBytes];
            void* p;
            readbacks[m].Map(0, null, &p);
            var pitch = (int)footprints[m].Footprint.RowPitch;
            fixed (byte* d = dst)
                for (var y = 0; y < size; y++)
                {
                    var src = (byte*)p + y * pitch;
                    var row = d + y * rowBytes;
                    if (gpuRow == rowBytes) Buffer.MemoryCopy(src, row, rowBytes, rowBytes);
                    else for (var x = 0; x < size; x++) { row[x * 3] = src[x * 4]; row[x * 3 + 1] = src[x * 4 + 1]; row[x * 3 + 2] = src[x * 4 + 2]; }
                }
            readbacks[m].Unmap(0);
            result[m] = dst;
        });
        copyMs = sw.Elapsed.TotalMilliseconds;
        foreach (var r in outs) r.Dispose();
        foreach (var r in readbacks) r.Dispose();
        return result;
    }

    void Begin() { _alloc.Reset(); _list.Reset(_alloc); }

    void End()
    {
        _list.Close();
        _queue.ExecuteCommandList(_list);
        _queue.Signal(_fence, ++_fv);
        if (_fence.CompletedValue < _fv) { using var e = new AutoResetEvent(false); _fence.SetEventOnCompletion(_fv, e); e.WaitOne(); }
    }

    public void Dispose()
    {
        _gen.pso.Dispose(); _gen.rs.Dispose(); _pack.pso.Dispose(); _pack.rs.Dispose();
        _heap.Dispose(); _fence.Dispose(); _list.Dispose(); _alloc.Dispose(); _queue.Dispose(); Device.Dispose();
    }
}
