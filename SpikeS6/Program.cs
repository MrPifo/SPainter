using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.Dxc;
using Vortice.DXGI;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
using var b = new SpikeS6.Bench();
Console.WriteLine($"GPU: {b.AdapterName}, highest SM: {b.HighestShaderModel}");
foreach (var size in new[] { 2048, 4096 })
{
    b.Setup(size);
    foreach (var layers in new[] { 20, 50 })
    {
        b.UploadLayers(layers);
        Console.WriteLine($"{size} {layers} layers  full rebuild           GPU {b.Time(() => b.RecordFull(layers)),7:0.00} ms");
        Console.WriteLine($"{size} {layers} layers  edit layer {layers - 5,2} (prefix) GPU {b.Time(() => b.RecordPrefix(layers, layers - 5)),7:0.00} ms");
        Console.WriteLine($"{size} {layers} layers  edit layer  1 (prefix) GPU {b.Time(() => b.RecordPrefix(layers, 1)),7:0.00} ms");
        Console.WriteLine($"{size} {layers} layers  4 dirty tiles (512^2)  GPU {b.Time(() => b.RecordTiles(layers, 512)),7:0.00} ms");
    }
    var cpu = Stopwatch.StartNew();
    for (var i = 0; i < 100; i++) b.RecordAndSubmitOnly(20);
    Console.WriteLine($"{size} CPU cost record+submit 20 layers: {cpu.Elapsed.TotalMilliseconds / 100:0.000} ms");
    b.FreeSize();
}

namespace SpikeS6
{
    [StructLayout(LayoutKind.Sequential)]
    struct LayerData
    {
        public float R, G, B, Opacity, Rough, Metal, Height, Ao;
        public float M0Type, M0Scale, M0Lo, M0Hi, M1Type, M1Scale, M1Lo, M1Hi;
        public uint Blend, Channels, Seed, Octaves;
    }

    public sealed unsafe class Bench : IDisposable
    {
        readonly ID3D12Device _device;
        readonly ID3D12CommandQueue _queue;
        readonly ID3D12CommandAllocator _alloc;
        readonly ID3D12GraphicsCommandList _list;
        readonly ID3D12Fence _fence;
        readonly ID3D12DescriptorHeap _heap;
        readonly ID3D12QueryHeap _queries;
        readonly ID3D12Resource _queryReadback;
        readonly uint _inc;
        readonly (ID3D12RootSignature rs, ID3D12PipelineState pso) _attr, _layer;
        readonly ID3D12Resource _layerBuf;
        ID3D12Resource[] _acc = [], _cache = [], _attrTex = [];
        int _size;
        ulong _fv;
        public string AdapterName { get; }
        public string HighestShaderModel { get; }
        const int Acc0 = 0, Pos = 3, Curv = 4, LayersSrv = 5, AttrUav = 6;

        public Bench()
        {
            using var factory = DXGI.CreateDXGIFactory2<IDXGIFactory6>(false);
            factory.EnumAdapterByGpuPreference(0, GpuPreference.HighPerformance, out IDXGIAdapter1? adapter).CheckError();
            AdapterName = adapter!.Description1.Description;
            _device = D3D12.D3D12CreateDevice<ID3D12Device>(adapter, FeatureLevel.Level_12_0);
            adapter.Dispose();
            HighestShaderModel = _device.CheckHighestShaderModel(ShaderModel.Model6_8).ToString();
            _queue = _device.CreateCommandQueue(new CommandQueueDescription(CommandListType.Direct));
            _alloc = _device.CreateCommandAllocator(CommandListType.Direct);
            _list = _device.CreateCommandList<ID3D12GraphicsCommandList>(0, CommandListType.Direct, _alloc);
            _list.Close();
            _fence = _device.CreateFence(0);
            _heap = _device.CreateDescriptorHeap(new DescriptorHeapDescription(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView, 16, DescriptorHeapFlags.ShaderVisible));
            _inc = _device.GetDescriptorHandleIncrementSize(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
            _queries = _device.CreateQueryHeap<ID3D12QueryHeap>(new QueryHeapDescription(QueryHeapType.Timestamp, 2));
            _queryReadback = _device.CreateCommittedResource(new HeapProperties(HeapType.Readback), HeapFlags.None, ResourceDescription.Buffer(16), ResourceStates.CopyDest);
            _attr = Build(Shaders.Attributes);
            _layer = Build(Shaders.Layer);
            _layerBuf = _device.CreateCommittedResource(new HeapProperties(HeapType.Upload), HeapFlags.None, ResourceDescription.Buffer((ulong)(sizeof(LayerData) * 64)), ResourceStates.GenericRead);
            _device.CreateShaderResourceView(_layerBuf, new ShaderResourceViewDescription
            {
                Format = Format.Unknown, ViewDimension = Vortice.Direct3D12.ShaderResourceViewDimension.Buffer, Shader4ComponentMapping = ShaderComponentMapping.Default,
                Buffer = new BufferShaderResourceView { FirstElement = 0, NumElements = 64, StructureByteStride = (uint)sizeof(LayerData) }
            }, Cpu(LayersSrv));
        }

        (ID3D12RootSignature, ID3D12PipelineState) Build(string src)
        {
            using var result = DxcCompiler.Compile(DxcShaderStage.Compute, src, "main", new DxcCompilerOptions { ShaderModel = DxcShaderModel.Model6_6 });
            if (result.GetStatus().Failure) throw new Exception(result.GetErrors());
            var bc = result.GetObjectBytecodeArray();
            var rs = _device.CreateRootSignature(0, bc.AsSpan());
            return (rs, _device.CreateComputePipelineState<ID3D12PipelineState>(new ComputePipelineStateDescription { RootSignature = rs, ComputeShader = bc }));
        }

        CpuDescriptorHandle Cpu(int i) => _heap.GetCPUDescriptorHandleForHeapStart() + (int)(i * _inc);
        ID3D12Resource Tex(Format f, ResourceStates s) => _device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None,
            ResourceDescription.Texture2D(f, (uint)_size, (uint)_size, 1, 1, flags: ResourceFlags.AllowUnorderedAccess), s);

        public void Setup(int size)
        {
            _size = size;
            _acc = [.. Enumerable.Range(0, 3).Select(_ => Tex(Format.R16G16B16A16_Float, ResourceStates.UnorderedAccess))];
            _cache = [.. Enumerable.Range(0, 3).Select(_ => Tex(Format.R16G16B16A16_Float, ResourceStates.CopyDest))];
            _attrTex = [Tex(Format.R16G16B16A16_Float, ResourceStates.UnorderedAccess), Tex(Format.R16_Float, ResourceStates.UnorderedAccess)];
            for (var i = 0; i < 3; i++) _device.CreateUnorderedAccessView(_acc[i], null, null, Cpu(Acc0 + i));
            _device.CreateShaderResourceView(_attrTex[0], null, Cpu(Pos));
            _device.CreateShaderResourceView(_attrTex[1], null, Cpu(Curv));
            _device.CreateUnorderedAccessView(_attrTex[0], null, null, Cpu(AttrUav));
            _device.CreateUnorderedAccessView(_attrTex[1], null, null, Cpu(AttrUav + 1));
            Begin();
            Bind(_attr);
            Constants(0, 0, 0, AttrUav, AttrUav + 1);
            _list.Dispatch((uint)(size + 7) / 8, (uint)(size + 7) / 8, 1);
            _list.ResourceBarrierTransition(_attrTex[0], ResourceStates.UnorderedAccess, ResourceStates.NonPixelShaderResource);
            _list.ResourceBarrierTransition(_attrTex[1], ResourceStates.UnorderedAccess, ResourceStates.NonPixelShaderResource);
            End();
        }

        public void FreeSize() { foreach (var r in _acc.Concat(_cache).Concat(_attrTex)) r.Dispose(); }

        /// <summary>Layer 0 is the base fill (replace). Others alternate typical smart-material layers: dirt, edge wear, rust, dust.</summary>
        public void UploadLayers(int count)
        {
            var rnd = new Random(1);
            var data = new LayerData[count];
            data[0] = new LayerData { R = 0.5f, G = 0.5f, B = 0.52f, Opacity = 1, Rough = 0.4f, Metal = 1, Ao = 1, Blend = 2, Octaves = 1 };
            for (var i = 1; i < count; i++)
            {
                var kind = i % 4;
                data[i] = new LayerData
                {
                    R = (float)rnd.NextDouble(), G = (float)rnd.NextDouble(), B = (float)rnd.NextDouble(), Opacity = 0.8f,
                    Rough = (float)rnd.NextDouble(), Metal = kind == 1 ? 1 : 0, Height = 0.05f, Ao = 0.8f,
                    M0Type = kind == 1 ? 3 : kind == 3 ? 2 : 1, M0Scale = 4 + i, M0Lo = 0.4f, M0Hi = 0.6f,
                    M1Type = kind == 2 ? 1 : 0, M1Scale = 30, M1Lo = 0.3f, M1Hi = 0.7f,
                    Blend = kind == 0 ? 1u : 0u, Seed = (uint)i * 31, Octaves = 5
                };
            }
            void* p;
            _layerBuf.Map(0, null, &p);
            fixed (LayerData* src = data) Buffer.MemoryCopy(src, p, sizeof(LayerData) * 64, sizeof(LayerData) * count);
            _layerBuf.Unmap(0);
        }

        void Bind((ID3D12RootSignature rs, ID3D12PipelineState pso) s)
        {
            _list.SetDescriptorHeaps(_heap);
            _list.SetComputeRootSignature(s.rs);
            _list.SetPipelineState(s.pso);
        }

        void Constants(uint offX, uint offY, uint layer, int a0 = Acc0, int a1 = Acc0 + 1)
        {
            var k = stackalloc uint[] { (uint)_size, offX, offY, layer, (uint)a0, (uint)a1, Acc0 + 2, Pos, Curv, LayersSrv, 0, 0 };
            _list.SetComputeRoot32BitConstants(0, 12, k, 0);
        }

        void Layers(int from, int to, uint offX = 0, uint offY = 0, int region = 0)
        {
            var r = region == 0 ? _size : region;
            for (var l = from; l < to; l++)
            {
                Constants(offX, offY, (uint)l);
                _list.Dispatch((uint)(r + 7) / 8, (uint)(r + 7) / 8, 1);
                _list.ResourceBarrierUnorderedAccessView(null!);
            }
        }

        public void RecordFull(int count)
        {
            Bind(_layer);
            Layers(0, count);
        }

        /// <summary>Prefix cache holds the result below the edited layer: copy it back, then evaluate only edited..top.</summary>
        public void RecordPrefix(int count, int edited)
        {
            for (var i = 0; i < 3; i++)
            {
                _list.ResourceBarrierTransition(_acc[i], ResourceStates.UnorderedAccess, ResourceStates.CopyDest);
                _list.ResourceBarrierTransition(_cache[i], ResourceStates.CopyDest, ResourceStates.CopySource);
                _list.CopyResource(_acc[i], _cache[i]);
                _list.ResourceBarrierTransition(_acc[i], ResourceStates.CopyDest, ResourceStates.UnorderedAccess);
                _list.ResourceBarrierTransition(_cache[i], ResourceStates.CopySource, ResourceStates.CopyDest);
            }
            Bind(_layer);
            Layers(edited, count);
        }

        public void RecordTiles(int count, int region)
        {
            Bind(_layer);
            Layers(0, count, 768, 1024, region);
        }

        public void RecordAndSubmitOnly(int count)
        {
            Begin();
            RecordFull(count);
            End();
        }

        /// <summary>Median GPU time over 30 runs, measured with timestamp queries.</summary>
        public double Time(Action record)
        {
            _queue.GetTimestampFrequency(out ulong freq).CheckError();
            var times = new List<double>();
            for (var run = 0; run < 33; run++)
            {
                Begin();
                _list.EndQuery(_queries, QueryType.Timestamp, 0);
                record();
                _list.EndQuery(_queries, QueryType.Timestamp, 1);
                _list.ResolveQueryData(_queries, QueryType.Timestamp, 0, 2, _queryReadback, 0);
                End();
                ulong* t;
                _queryReadback.Map(0, null, (void**)&t);
                if (run >= 3) times.Add((t[1] - t[0]) * 1000.0 / freq);
                _queryReadback.Unmap(0);
            }
            times.Sort();
            return times[times.Count / 2];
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
            _layerBuf.Dispose(); _queryReadback.Dispose(); _queries.Dispose();
            _attr.pso.Dispose(); _attr.rs.Dispose(); _layer.pso.Dispose(); _layer.rs.Dispose();
            _heap.Dispose(); _fence.Dispose(); _list.Dispose(); _alloc.Dispose(); _queue.Dispose(); _device.Dispose();
        }
    }
}
