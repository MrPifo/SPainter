using SPainter.Core.Config;
using Microsoft.Extensions.Logging;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.Direct3D12.Debug;
using Vortice.DXGI;

namespace SPainter.Gpu;

/// <summary>D3D12 device on a chosen adapter, with the direct queue and the descriptor heaps.</summary>
public sealed class GpuDevice : IDisposable
{
    public ID3D12Device5 Device { get; }
    public IDXGIAdapter1 Adapter { get; }
    public GpuQueue Queue { get; }
    public BindlessHeap Bindless { get; }
    public CpuDescriptorHeap Rtv { get; }
    public CpuDescriptorHeap Dsv { get; }
    public string AdapterName { get; }
    public byte[] Luid { get; }
    public bool LuidMatched { get; }
    readonly ILogger _log;

    /// <param name="preferredLuid">Adapter LUID to match (Avalonia's compositor adapter). Null = high-performance GPU.</param>
    public GpuDevice(byte[]? preferredLuid, bool debug, ILogger logger)
    {
        _log = logger;
        if (debug && D3D12.D3D12GetDebugInterface(out ID3D12Debug? dbg).Success) { dbg!.EnableDebugLayer(); dbg.Dispose(); }
        using var factory = DXGI.CreateDXGIFactory2<IDXGIFactory6>(false);
        IDXGIAdapter1? chosen = null;
        for (uint i = 0; factory.EnumAdapterByGpuPreference(i, GpuPreference.HighPerformance, out IDXGIAdapter1? a).Success; i++)
        {
            if ((a!.Description1.Flags & AdapterFlags.Software) != 0) { a.Dispose(); continue; }
            if (preferredLuid != null && LuidOf(a).AsSpan().SequenceEqual(preferredLuid)) { chosen?.Dispose(); chosen = a; LuidMatched = true; break; }
            if (chosen == null) chosen = a; else a.Dispose();
        }
        Adapter = chosen ?? throw new InvalidOperationException("No hardware GPU found.");
        AdapterName = Adapter.Description1.Description;
        Luid = LuidOf(Adapter);
        Device = D3D12.D3D12CreateDevice<ID3D12Device5>(Adapter, FeatureLevel.Level_12_0);
        if (preferredLuid != null && !LuidMatched)
            _log.LogWarning("Compositor adapter not found. Viewport sharing may fail. Using {Adapter}", AdapterName);
        var sm = Device.CheckHighestShaderModel(ShaderModel.Model6_6);
        if (sm < ShaderModel.Model6_6) throw new NotSupportedException($"Shader Model 6.6 required (bindless). GPU supports {sm}.");
        Queue = new GpuQueue(Device, CommandListType.Direct, "Direct");
        Bindless = new BindlessHeap(Device, (uint)AppConfig.Limits.Gpu.BindlessDescriptors);
        Rtv = new CpuDescriptorHeap(Device, DescriptorHeapType.RenderTargetView, (uint)AppConfig.Limits.Gpu.RenderTargets);
        Dsv = new CpuDescriptorHeap(Device, DescriptorHeapType.DepthStencilView, (uint)AppConfig.Limits.Gpu.DepthTargets);
        _log.LogInformation("GPU: {Adapter}, SM {Sm}, debug {Debug}", AdapterName, sm, debug);
    }

    public static byte[] LuidOf(IDXGIAdapter1 a)
    {
        var l = a.Description1.Luid;
        return BitConverter.GetBytes(((ulong)(uint)l.HighPart << 32) | l.LowPart);
    }

    public void Dispose()
    {
        Queue.Flush();
        Rtv.Dispose(); Dsv.Dispose(); Bindless.Dispose(); Queue.Dispose();
        Device.Dispose(); Adapter.Dispose();
    }
}

/// <summary>Command queue with its own fence.</summary>
public sealed class GpuQueue : IDisposable
{
    public ID3D12CommandQueue Native { get; }
    public ID3D12Fence Fence { get; }
    readonly AutoResetEvent _event = new(false);
    readonly Lock _lock = new();
    ulong _value;

    public GpuQueue(ID3D12Device device, CommandListType type, string name)
    {
        Native = device.CreateCommandQueue(new CommandQueueDescription(type));
        Native.Name = name;
        Fence = device.CreateFence(0, FenceFlags.Shared);
    }

    public ulong Execute(ID3D12GraphicsCommandList list)
    {
        lock (_lock)
        {
            Native.ExecuteCommandList(list);
            Native.Signal(Fence, ++_value);
            return _value;
        }
    }

    public ulong Signal() { lock (_lock) { Native.Signal(Fence, ++_value); return _value; } }
    /// <summary>Reserves the next fence value for another device (D3D11) to signal on the shared fence.</summary>
    public ulong Reserve() { lock (_lock) return ++_value; }
    public bool IsDone(ulong value) => Fence.CompletedValue >= value;

    public void WaitCpu(ulong value)
    {
        if (value == 0 || Fence.CompletedValue >= value) return;
        lock (_event) { Fence.SetEventOnCompletion(value, _event); _event.WaitOne(); }
    }

    public void Flush() => WaitCpu(Signal());
    public double TimestampFrequency { get { Native.GetTimestampFrequency(out var f).CheckError(); return f; } }

    public void Dispose() { Fence.Dispose(); Native.Dispose(); _event.Dispose(); }
}
