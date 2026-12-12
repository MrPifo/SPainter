using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.Dxc;
using Vortice.DXGI;
using Feature = Vortice.Direct3D12.Feature;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var agility = args.Contains("--agility");
using var factory = DXGI.CreateDXGIFactory2<IDXGIFactory6>(false);
factory.EnumAdapterByGpuPreference(0, GpuPreference.HighPerformance, out IDXGIAdapter1? adapter).CheckError();
using var adapter3 = adapter!.QueryInterface<IDXGIAdapter3>();
ID3D12Device device;
if (agility)
{
    var clsid = new Guid("7cda6aca-a03e-49c8-9458-0334d20e07ce");
    using var cfg = D3D12.D3D12GetInterface<ID3D12SDKConfiguration1>(clsid);
    using var devFactory = cfg.CreateDeviceFactory(621, @".\D3D12\");
    device = devFactory.CreateDevice<ID3D12Device>(adapter, FeatureLevel.Level_12_0);
    Console.WriteLine("Device via Agility SDK 1.621.0 DeviceFactory (D3D12Core from .\\D3D12\\)");
}
else
{
    device = D3D12.D3D12CreateDevice<ID3D12Device>(adapter, FeatureLevel.Level_12_0);
    Console.WriteLine("Device via OS D3D12 runtime");
}
Console.WriteLine($"Adapter: {adapter.Description1.Description}");
Features.Print(device);
if (agility) { device.Dispose(); return; }

new Sparse(device, adapter3).Run();
device.Dispose();

static unsafe class Features
{
    static T Get<T>(ID3D12Device d, Feature f) where T : unmanaged => d.CheckFeatureSupport<T>(f);

    public static void Print(ID3D12Device d)
    {
        var o = Get<FeatureDataD3D12Options>(d, Feature.Options);
        var o5 = Get<FeatureDataD3D12Options5>(d, Feature.Options5);
        var o7 = Get<FeatureDataD3D12Options7>(d, Feature.Options7);
        var o12 = Get<FeatureDataD3D12Options12>(d, Feature.Options12);
        Console.WriteLine($"  TiledResourcesTier: {o.TiledResourcesTier}, ResourceHeapTier: {o.ResourceHeapTier}, ResourceBindingTier: {o.ResourceBindingTier}");
        Console.WriteLine($"  RaytracingTier: {o5.RaytracingTier}, MeshShaderTier: {o7.MeshShaderTier}, SamplerFeedbackTier: {o7.SamplerFeedbackTier}");
        Console.WriteLine($"  EnhancedBarriersSupported: {o12.EnhancedBarriersSupported}");
        Console.WriteLine($"  Highest shader model: {d.CheckHighestShaderModel(ShaderModel.Model6_9)}");
        try { var o21 = Get<FeatureDataD3D12Options21>(d, Feature.Options21); Console.WriteLine($"  WorkGraphsTier: {o21.WorkGraphsTier}"); }
        catch (Exception e) { Console.WriteLine($"  Options21 (work graphs): not available ({e.Message.Split('\n')[0]})"); }
    }
}

/// <summary>Sparse paint layer: 4K RGBA16F reserved texture, 256x256 logical tiles mapped on demand from a heap pool.</summary>
sealed unsafe class Sparse(ID3D12Device device, IDXGIAdapter3 adapter)
{
    const int Size = 4096, Logical = 256;
    const string Shader = """
        #define RS "RootFlags(CBV_SRV_UAV_HEAP_DIRECTLY_INDEXED), RootConstants(num32BitConstants=4, b0)"
        cbuffer C : register(b0) { uint OffX; uint OffY; float Value; uint Uav; };
        [RootSignature(RS)] [numthreads(8, 8, 1)]
        void main(uint3 id : SV_DispatchThreadID)
        {
            RWTexture2D<float4> T = ResourceDescriptorHeap[Uav];
            uint2 p = id.xy + uint2(OffX, OffY);
            T[p] = float4(Value, Value * 0.5, 0.25, 1) + T[p] * 0; // read + write like a real stroke merge
        }
        """;
    readonly ID3D12CommandQueue _queue = device.CreateCommandQueue(new CommandQueueDescription(CommandListType.Direct));
    readonly ID3D12CommandAllocator _alloc = device.CreateCommandAllocator(CommandListType.Direct);
    readonly ID3D12Fence _fence = device.CreateFence(0);
    readonly ID3D12DescriptorHeap _heap = device.CreateDescriptorHeap(new DescriptorHeapDescription(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView, 4, DescriptorHeapFlags.ShaderVisible));
    ID3D12GraphicsCommandList _list = null!;
    ID3D12RootSignature _rs = null!;
    ID3D12PipelineState _pso = null!;
    ulong _fv;

    long Vram() => (long)adapter.QueryVideoMemoryInfo(0, MemorySegmentGroup.Local).CurrentUsage;

    public void Run()
    {
        using var result = DxcCompiler.Compile(DxcShaderStage.Compute, Shader, "main", new DxcCompilerOptions { ShaderModel = DxcShaderModel.Model6_6 });
        if (result.GetStatus().Failure) throw new Exception(result.GetErrors());
        var bc = result.GetObjectBytecodeArray();
        _rs = device.CreateRootSignature(0, bc.AsSpan());
        _pso = device.CreateComputePipelineState<ID3D12PipelineState>(new ComputePipelineStateDescription { RootSignature = _rs, ComputeShader = bc });
        _list = device.CreateCommandList<ID3D12GraphicsCommandList>(0, CommandListType.Direct, _alloc);
        _list.Close();

        var v0 = Vram();
        var desc = ResourceDescription.Texture2D(Format.R16G16B16A16_Float, Size, Size, 1, 1, flags: ResourceFlags.AllowUnorderedAccess, layout: TextureLayout.UndefinedSwizzle64kb);
        using var tex = device.CreateReservedResource<ID3D12Resource>(desc, ResourceStates.UnorderedAccess);
        var v1 = Vram();
        uint numTiles = 0, subCount = 1;
        PackedMipInfo packed; TileShape shape;
        var subs = new SubresourceTiling[1];
        device.GetResourceTiling(tex, out numTiles, out packed, out shape, (nint)(&subCount), 0, subs);
        int tw = (int)shape.WidthInTexels, th = (int)shape.HeightInTexels;
        int hwPerLogical = (Logical / tw) * (Logical / th);
        Console.WriteLine($"\nS7 sparse 4K RGBA16F: {numTiles} HW tiles total, tile shape {tw}x{th}, {hwPerLogical} HW tiles per 256^2 logical tile");
        Console.WriteLine($"  VRAM: reserved texture created: +{(v1 - v0) / 1048576.0:0.0} MB (dense would be {Size * Size * 8 / 1048576} MB)");

        var poolTiles = (int)numTiles;
        using var pool = device.CreateHeap<ID3D12Heap>(new HeapDescription((ulong)poolTiles * 65536, new HeapProperties(HeapType.Default), 0, HeapFlags.AllowOnlyNonRenderTargetDepthStencilTextures));
        var v2 = Vram();
        Console.WriteLine($"  VRAM: tile pool for full layer: +{(v2 - v1) / 1048576.0:0.0} MB");
        device.CreateUnorderedAccessView(tex, null, null, _heap.GetCPUDescriptorHandleForHeapStart());

        // Strokes: each touches 4 new logical tiles (2x2 block = 512x512 texels). Cover the top half of the texture.
        var nextHeapTile = 0u;
        var mapCpu = new List<double>(); var strokeWall = new List<double>();
        var blocks = new List<(int x, int y)>();
        for (var by = 0; by < Size / Logical / 2; by += 2)
            for (var bx = 0; bx < Size / Logical; bx += 2) blocks.Add((bx, by));
        foreach (var (bx, by) in blocks)
        {
            var wall = Stopwatch.StartNew();
            var coords = new TiledResourceCoordinate[4];
            var sizes = new TileRegionSize[4];
            var flags = new TileRangeFlags[4];
            var starts = new int[4];
            var counts = new int[4];
            for (var i = 0; i < 4; i++)
            {
                var lx = bx + (i & 1); var ly = by + (i >> 1);
                coords[i] = new TiledResourceCoordinate((uint)(lx * Logical / tw), (uint)(ly * Logical / th), 0, 0);
                sizes[i] = new TileRegionSize { NumTiles = (uint)hwPerLogical, UseBox = true, Width = (uint)(Logical / tw), Height = (ushort)(Logical / th), Depth = 1 };
                flags[i] = TileRangeFlags.None; starts[i] = (int)nextHeapTile; counts[i] = hwPerLogical;
                nextHeapTile += (uint)hwPerLogical;
            }
            var m = Stopwatch.StartNew();
            _queue.UpdateTileMappings(tex, coords, sizes, pool, flags, starts, counts, TileMappingFlags.None);
            mapCpu.Add(m.Elapsed.TotalMilliseconds);
            Write(bx * Logical, by * Logical, 2 * Logical, 1f);
            strokeWall.Add(wall.Elapsed.TotalMilliseconds);
        }
        mapCpu.Sort(); strokeWall.Sort();
        Console.WriteLine($"  {blocks.Count} strokes (4 new logical tiles each): UpdateTileMappings CPU p50 {mapCpu[mapCpu.Count / 2]:0.000} ms, max {mapCpu[^1]:0.000} ms");
        Console.WriteLine($"  map + write 512^2 + GPU wait per stroke: p50 {strokeWall[strokeWall.Count / 2]:0.00} ms, max {strokeWall[^1]:0.00} ms");

        // Write 2.0 over the whole texture: only mapped tiles keep it, unmapped writes are dropped.
        var full = Stopwatch.StartNew();
        Write(0, 0, Size, 2f);
        Console.WriteLine($"  full-texture write pass (half mapped): {full.Elapsed.TotalMilliseconds:0.00} ms incl. wait");
        Check(tex, desc);

        // Bulk: map the remaining half in one call (e.g. fill a whole layer at once)
        var rest = (uint)poolTiles - nextHeapTile;
        var bulk = Stopwatch.StartNew();
        var c = new TiledResourceCoordinate(0, (uint)(Size / 2 / th), 0, 0);
        var s = new TileRegionSize { NumTiles = rest, UseBox = true, Width = (uint)(Size / tw), Height = (ushort)(Size / 2 / th), Depth = 1 };
        var f = TileRangeFlags.None; var st = nextHeapTile;
        _queue.UpdateTileMappings(tex, [c], [s], pool, [f], [(int)st], [(int)rest], TileMappingFlags.None);
        Flush();
        Console.WriteLine($"  bulk map {rest} HW tiles (half a 4K layer) in one call: {bulk.Elapsed.TotalMilliseconds:0.00} ms incl. wait");

        // Unmap a block (e.g. layer deleted / undo freed memory)
        var un = Stopwatch.StartNew();
        var uc = new TiledResourceCoordinate(0, 0, 0, 0);
        var us = new TileRegionSize { NumTiles = (uint)(hwPerLogical * 4), UseBox = true, Width = (uint)(2 * Logical / tw), Height = (ushort)(2 * Logical / th), Depth = 1 };
        var uf = TileRangeFlags.Null;
        _queue.UpdateTileMappings(tex, [uc], [us], null!, [uf], [0], [hwPerLogical * 4], TileMappingFlags.None);
        Flush();
        Console.WriteLine($"  unmap 4 logical tiles: {un.Elapsed.TotalMilliseconds:0.00} ms incl. wait");
        _pso.Dispose(); _rs.Dispose(); _list.Dispose(); _heap.Dispose(); _fence.Dispose(); _alloc.Dispose(); _queue.Dispose();
    }

    void Write(int x, int y, int size, float value)
    {
        _alloc.Reset(); _list.Reset(_alloc);
        _list.SetDescriptorHeaps(_heap);
        _list.SetComputeRootSignature(_rs);
        _list.SetPipelineState(_pso);
        var k = stackalloc uint[] { (uint)x, (uint)y, BitConverter.SingleToUInt32Bits(value), 0 };
        _list.SetComputeRoot32BitConstants(0, 4, k, 0);
        _list.Dispatch((uint)size / 8, (uint)size / 8, 1);
        _list.Close();
        _queue.ExecuteCommandList(_list);
        Flush();
    }

    void Flush()
    {
        _queue.Signal(_fence, ++_fv);
        if (_fence.CompletedValue < _fv) { using var e = new AutoResetEvent(false); _fence.SetEventOnCompletion(_fv, e); e.WaitOne(); }
    }

    /// <summary>Reads the whole texture back: mapped half must hold 2.0, unmapped half must read 0.</summary>
    void Check(ID3D12Resource tex, ResourceDescription desc)
    {
        PlacedSubresourceFootPrint fp; uint rows; ulong rowSize, total;
        device.GetCopyableFootprints(desc, 0, 1, 0, &fp, &rows, &rowSize, out total);
        using var rb = device.CreateCommittedResource(new HeapProperties(HeapType.Readback), HeapFlags.None, ResourceDescription.Buffer(total), ResourceStates.CopyDest);
        _alloc.Reset(); _list.Reset(_alloc);
        _list.ResourceBarrierTransition(tex, ResourceStates.UnorderedAccess, ResourceStates.CopySource);
        _list.CopyTextureRegion(new TextureCopyLocation(rb, fp), 0, 0, 0, new TextureCopyLocation(tex, 0));
        _list.ResourceBarrierTransition(tex, ResourceStates.CopySource, ResourceStates.UnorderedAccess);
        _list.Close();
        _queue.ExecuteCommandList(_list);
        Flush();
        void* p; rb.Map(0, null, &p);
        long topOk = 0, topBad = 0, botZero = 0, botBad = 0;
        for (var y = 0; y < Size; y += 7)
        {
            var row = (Half*)((byte*)p + y * (long)fp.Footprint.RowPitch);
            for (var x = 0; x < Size; x += 5)
            {
                var r = (float)row[x * 4];
                if (y < Size / 2) { if (r == 2f) topOk++; else topBad++; }
                else { if (r == 0f && (float)row[x * 4 + 3] == 0f) botZero++; else botBad++; }
            }
        }
        rb.Unmap(0);
        Console.WriteLine($"  check: mapped half = 2.0: {topOk} ok / {topBad} bad;  unmapped half reads 0: {botZero} ok / {botBad} bad");
    }
}
