using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace SPainter.Gpu;

/// <summary>
/// Zero-copy hand-off of D3D12 frames to a D3D11 consumer (Avalonia/ANGLE). D3D11 owns keyed-mutex textures,
/// D3D12 opens and renders into them, a shared fence orders both queues. See Spike S1.
/// </summary>
public sealed class SharedTextureBridge : IDisposable
{
    public ID3D11Device5 Device11 { get; }
    public ID3D11DeviceContext4 Context11 { get; }
    readonly GpuDevice _gpu;
    readonly ID3D11Fence _fence11;

    public SharedTextureBridge(GpuDevice gpu)
    {
        _gpu = gpu;
        D3D11.D3D11CreateDevice(gpu.Adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, [Vortice.Direct3D.FeatureLevel.Level_11_1], out ID3D11Device d11, out ID3D11DeviceContext c11).CheckError();
        Device11 = d11.QueryInterface<ID3D11Device5>();
        Context11 = c11.QueryInterface<ID3D11DeviceContext4>();
        d11.Dispose(); c11.Dispose();
        var h = gpu.Device.CreateSharedHandle(gpu.Queue.Fence, null, null!);
        _fence11 = Device11.OpenSharedFence<ID3D11Fence>(h);
        CloseHandle(h);
    }

    /// <summary>Creates one swapchain image: D3D11 texture (keyed mutex, NT handle) plus the same memory opened in D3D12.</summary>
    public SharedImage CreateImage(int width, int height)
    {
        var tex = Device11.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1, Format = Format.R8G8B8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
            BindFlags = Vortice.Direct3D11.BindFlags.RenderTarget | Vortice.Direct3D11.BindFlags.ShaderResource,
            MiscFlags = ResourceOptionFlags.SharedNTHandle | ResourceOptionFlags.SharedKeyedMutex
        });
        nint handle;
        using (var res = tex.QueryInterface<IDXGIResource1>())
            handle = res.CreateSharedHandle(null, Vortice.DXGI.SharedResourceFlags.Read | Vortice.DXGI.SharedResourceFlags.Write, null);
        var r12 = _gpu.Device.OpenSharedHandle<ID3D12Resource>(handle);
        return new SharedImage(this, tex, tex.QueryInterface<IDXGIKeyedMutex>(), handle, r12, width, height);
    }

    /// <summary>Before D3D12 writes: wait for D3D11 (consumer reads done after AcquireSync).</summary>
    internal void BeforeRender()
    {
        var v = _gpu.Queue.Reserve();
        Context11.Signal(_fence11, v);
        Context11.Flush();
        _gpu.Queue.Native.Wait(_gpu.Queue.Fence, v);
    }

    /// <summary>After D3D12 submitted: make D3D11 wait for it.</summary>
    internal void AfterRender(ulong d12FenceValue) => Context11.Wait(_fence11, d12FenceValue);

    public void Dispose() { _fence11.Dispose(); Context11.Dispose(); Device11.Dispose(); }

    [DllImport("kernel32.dll")] internal static extern bool CloseHandle(nint handle);
}

public sealed class SharedImage : IDisposable
{
    readonly SharedTextureBridge _bridge;
    readonly ID3D11Texture2D _tex11;
    readonly IDXGIKeyedMutex _mutex;
    public nint NtHandle { get; }
    public ID3D12Resource Resource { get; }
    public int Width { get; }
    public int Height { get; }

    internal SharedImage(SharedTextureBridge bridge, ID3D11Texture2D tex11, IDXGIKeyedMutex mutex, nint handle, ID3D12Resource r12, int w, int h)
    {
        _bridge = bridge; _tex11 = tex11; _mutex = mutex; NtHandle = handle; Resource = r12; Width = w; Height = h;
    }

    /// <summary>Acquire for writing (key 0, consumer released it) and order D3D12 after D3D11.</summary>
    public void BeginWrite()
    {
        _mutex.AcquireSync(0, int.MaxValue);
        _bridge.BeforeRender();
    }

    /// <summary>After the D3D12 submit: D3D11 waits for the fence, then releases key 1 for the consumer.</summary>
    public void EndWrite(ulong d12FenceValue)
    {
        _bridge.AfterRender(d12FenceValue);
        _mutex.ReleaseSync(1);
        _bridge.Context11.Flush();
    }

    public void Dispose()
    {
        Resource.Dispose(); _mutex.Dispose(); _tex11.Dispose();
        SharedTextureBridge.CloseHandle(NtHandle);
    }
}
