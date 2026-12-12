using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.Direct3D12;
using Vortice.DXGI;
using Vortice.Mathematics;
using Vortice;
using Vortice.Direct3D12.Debug;

namespace SpikeS1;

/// <summary>D3D12 renderer plus D3D11 device on the same adapter that owns the keyed-mutex textures Avalonia (ANGLE) imports.</summary>
public sealed class GpuBridge : IDisposable
{
    const int FramesInFlight = 3;
    public ID3D12Device Device12 { get; }
    public ID3D12CommandQueue Queue { get; }
    public ID3D11Device5 Device11 { get; }
    public ID3D11DeviceContext4 Context11 { get; }
    public ID3D12Fence Fence12 { get; }
    public ID3D11Fence Fence11 { get; }
    public string AdapterName { get; }
    public bool LuidMatched { get; }
    readonly ID3D12CommandAllocator[] _allocators = new ID3D12CommandAllocator[FramesInFlight];
    readonly ulong[] _allocatorFence = new ulong[FramesInFlight];
    readonly ID3D12GraphicsCommandList _list;
    readonly ID3D12DescriptorHeap _rtvHeap;
    readonly AutoResetEvent _fenceEvent = new(false);
    ulong _fenceValue;
    readonly ID3D12InfoQueue? _info;
    void D(string step)
    {
        Program.Log?.WriteLine("R " + step);
        if (_info == null) return;
        for (ulong i = 0; i < _info.NumStoredMessages; i++) Program.Log?.WriteLine("  D3D12: " + _info.GetMessage(i).Description);
        _info.ClearStoredMessages();
    }
    int _frame;

    public GpuBridge(byte[]? avaloniaLuid)
    {
        using var factory = DXGI.CreateDXGIFactory2<IDXGIFactory6>(false);
        IDXGIAdapter1? chosen = null;
        for (uint i = 0; factory.EnumAdapters1(i, out var adapter).Success; i++)
        {
            var luid = adapter.Description1.Luid;
            var bytes = BitConverter.GetBytes(((ulong)(uint)luid.HighPart << 32) | luid.LowPart);
            if (avaloniaLuid != null && bytes.AsSpan().SequenceEqual(avaloniaLuid)) { chosen?.Dispose(); chosen = adapter; LuidMatched = true; break; }
            if (chosen == null && (adapter.Description1.Flags & AdapterFlags.Software) == 0) chosen = adapter; else adapter.Dispose();
        }
        if (chosen == null) throw new InvalidOperationException("No hardware adapter");
        AdapterName = chosen.Description1.Description;
        if (Environment.GetEnvironmentVariable("S1_DEBUG") == "1" && D3D12.D3D12GetDebugInterface(out ID3D12Debug? dbg).Success) { dbg!.EnableDebugLayer(); dbg.Dispose(); }
        Device12 = D3D12.D3D12CreateDevice<ID3D12Device>(chosen, FeatureLevel.Level_12_0);
        _info = Device12.QueryInterfaceOrNull<ID3D12InfoQueue>();
        Queue = Device12.CreateCommandQueue(new CommandQueueDescription(CommandListType.Direct));
        for (var i = 0; i < FramesInFlight; i++) _allocators[i] = Device12.CreateCommandAllocator(CommandListType.Direct);
        _list = Device12.CreateCommandList<ID3D12GraphicsCommandList>(0, CommandListType.Direct, _allocators[0]);
        _list.Close();
        _rtvHeap = Device12.CreateDescriptorHeap(new DescriptorHeapDescription(DescriptorHeapType.RenderTargetView, 1));
        D3D11.D3D11CreateDevice(chosen, DriverType.Unknown, DeviceCreationFlags.BgraSupport, [Vortice.Direct3D.FeatureLevel.Level_11_1], out ID3D11Device d11, out ID3D11DeviceContext c11).CheckError();
        Device11 = d11!.QueryInterface<ID3D11Device5>();
        Context11 = c11!.QueryInterface<ID3D11DeviceContext4>();
        d11.Dispose(); c11.Dispose(); chosen.Dispose();
        Fence12 = Device12.CreateFence(0, Vortice.Direct3D12.FenceFlags.Shared);
        var fenceHandle = Device12.CreateSharedHandle(Fence12, null, null);
        Fence11 = Device11.OpenSharedFence<ID3D11Fence>(fenceHandle);
        CloseHandle(fenceHandle);
    }

    /// <summary>Ensures Avalonia's reads of the previous content are finished on the GPU before D3D12 writes.</summary>
    public void D3D11ToD3D12Handoff()
    {
        var v = ++_fenceValue;
        Context11.Signal(Fence11, v);
        Context11.Flush();
        Queue.Wait(Fence12, v);
    }

    public void D3D12ToD3D11Handoff()
    {
        var v = ++_fenceValue;
        Queue.Signal(Fence12, v);
        _allocatorFence[_frame % FramesInFlight] = v;
        Context11.Wait(Fence11, v);
    }

    public void Render(ID3D12Resource target, PixelSize size, double time, bool heavy)
    {
        var slot = ++_frame % FramesInFlight;
        WaitFence(_allocatorFence[slot]);
        var alloc = _allocators[slot];
        alloc.Reset();
        _list.Reset(alloc);
        var rtv = _rtvHeap.GetCPUDescriptorHandleForHeapStart();
        Device12.CreateRenderTargetView(target, null, rtv);
        _list.ResourceBarrierTransition(target, ResourceStates.Common, ResourceStates.RenderTarget);
        var bg = new Color4(0.06f, 0.07f + 0.03f * (float)Math.Sin(time), 0.09f, 1f);
        _list.ClearRenderTargetView(rtv, bg);
        var w = size.Width; var h = size.Height;
        var cell = Math.Max(16, w / 32);
        var grid = new List<RawRect>();
        for (var x = 0; x < w; x += cell) grid.Add(new RawRect(x, 0, x + 1, h));
        for (var y = 0; y < h; y += cell) grid.Add(new RawRect(0, y, w, y + 1));
        Clear(rtv, new Color4(0.2f, 0.2f, 0.24f, 1f), grid.ToArray());
        var barX = (int)((Math.Sin(time * 1.5) * 0.5 + 0.5) * (w - 60));
        Clear(rtv, new Color4(0f, 0.573f, 0.58f, 1f), [new RawRect(barX, 0, barX + 60, h)]);
        var boxY = (int)((Math.Cos(time * 2.1) * 0.5 + 0.5) * (h - 80));
        Clear(rtv, new Color4(0.95f, 0.95f, 0.96f, 1f), [new RawRect(w / 2 - 40, boxY, w / 2 + 40, boxY + 80)]);
        if (heavy)
            for (var i = 0; i < 400; i++)
                Clear(rtv, new Color4(0f, 0f, 0f, 0f), [new RawRect(0, h - 2, w, h)]);
        _list.ResourceBarrierTransition(target, ResourceStates.RenderTarget, ResourceStates.Common);
        _list.Close();
        Queue.ExecuteCommandList(_list);
    }

    public static readonly int RectMode = int.Parse(Environment.GetEnvironmentVariable("S1_RECTS") ?? "1");
    unsafe void Clear(CpuDescriptorHandle rtv, Color4 color, RawRect[] rects)
    {
        if (RectMode == 0) return;
        if (RectMode == 1) { foreach (var r in rects) _list.ClearRenderTargetView(rtv, color, 1, [r]); return; }
        _list.ClearRenderTargetView(rtv, color, (uint)rects.Length, rects);
    }

    void WaitFence(ulong value)
    {
        if (value == 0 || Fence12.CompletedValue >= value) return;
        Fence12.SetEventOnCompletion(value, _fenceEvent);
        _fenceEvent.WaitOne();
    }

    public void WaitIdle()
    {
        var v = ++_fenceValue;
        Queue.Signal(Fence12, v);
        WaitFence(v);
    }

    public void Dispose()
    {
        WaitIdle();
        _list.Dispose(); _rtvHeap.Dispose();
        foreach (var a in _allocators) a.Dispose();
        Fence11.Dispose(); Fence12.Dispose(); Context11.Dispose(); Device11.Dispose(); Queue.Dispose(); Device12.Dispose();
        _fenceEvent.Dispose();
    }

    [DllImport("kernel32.dll")] internal static extern bool CloseHandle(IntPtr handle);
}

/// <summary>One swapchain image: D3D11 keyed-mutex texture shared to Avalonia and opened in D3D12.</summary>
public sealed class SharedImage : IAsyncDisposable
{
    readonly GpuBridge _gpu;
    readonly ICompositionGpuInterop _interop;
    readonly CompositionDrawingSurface _surface;
    readonly ID3D11Texture2D _tex11;
    readonly IDXGIKeyedMutex _mutex;
    readonly IntPtr _handle;
    readonly ID3D12Resource? _direct12;
    readonly ID3D12Resource? _copySrc12;
    readonly ID3D11Texture2D? _copySrc11;
    ICompositionImportedGpuImage? _imported;
    public PixelSize Size { get; }
    public bool CopyMode { get; }
    public Task? LastPresent { get; private set; }

    public SharedImage(GpuBridge gpu, ICompositionGpuInterop interop, CompositionDrawingSurface surface, PixelSize size, bool copyMode)
    {
        _gpu = gpu; _interop = interop; _surface = surface; Size = size; CopyMode = copyMode;
        _tex11 = gpu.Device11.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)size.Width, Height = (uint)size.Height, MipLevels = 1, ArraySize = 1,
            Format = Format.R8G8B8A8_UNorm, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
            BindFlags = Vortice.Direct3D11.BindFlags.RenderTarget | Vortice.Direct3D11.BindFlags.ShaderResource,
            MiscFlags = ResourceOptionFlags.SharedNTHandle | ResourceOptionFlags.SharedKeyedMutex
        });
        _mutex = _tex11.QueryInterface<IDXGIKeyedMutex>();
        using (var res = _tex11.QueryInterface<IDXGIResource1>())
            _handle = res.CreateSharedHandle(null, Vortice.DXGI.SharedResourceFlags.Read | Vortice.DXGI.SharedResourceFlags.Write, null);
        if (!copyMode)
            _direct12 = gpu.Device12.OpenSharedHandle<ID3D12Resource>(_handle);
        else
        {
            _copySrc12 = gpu.Device12.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.Shared,
                ResourceDescription.Texture2D(Format.R8G8B8A8_UNorm, (uint)size.Width, (uint)size.Height, 1, 1, flags: ResourceFlags.AllowRenderTarget | ResourceFlags.AllowSimultaneousAccess),
                ResourceStates.Common);
            var h = gpu.Device12.CreateSharedHandle(_copySrc12, null, null);
            _copySrc11 = gpu.Device11.OpenSharedResource1<ID3D11Texture2D>(h);
            GpuBridge.CloseHandle(h);
        }
    }

    public void BeginDraw() => _mutex.AcquireSync(0, int.MaxValue);

    public void Draw(double time, bool heavy)
    {
        _gpu.D3D11ToD3D12Handoff();
        _gpu.Render(CopyMode ? _copySrc12! : _direct12!, Size, time, heavy);
        _gpu.D3D12ToD3D11Handoff();
        if (CopyMode) _gpu.Context11.CopyResource(_tex11, _copySrc11!);
    }

    public void Present()
    {
        _mutex.ReleaseSync(1);
        _gpu.Context11.Flush();
        _imported ??= _interop.ImportImage(new PlatformHandle(_handle, KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureNtHandle),
            new PlatformGraphicsExternalImageProperties { Width = Size.Width, Height = Size.Height, Format = PlatformGraphicsExternalImageFormat.R8G8B8A8UNorm });
        LastPresent = _surface.UpdateWithKeyedMutexAsync(_imported, 1, 0);
    }

    public async ValueTask DisposeAsync()
    {
        if (LastPresent != null) try { await LastPresent; } catch { }
        if (_imported != null) await _imported.DisposeAsync();
        _gpu.WaitIdle();
        _direct12?.Dispose(); _copySrc12?.Dispose(); _copySrc11?.Dispose();
        _mutex.Dispose(); _tex11.Dispose();
        GpuBridge.CloseHandle(_handle);
    }
}
