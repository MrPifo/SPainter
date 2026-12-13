using SPainter.Core.Config;
using SPainter.Gpu;
using Vortice.Direct3D12;
using Vortice.Dxc;
using Vortice.DXGI;

namespace SPainter.Rendering;

/// <summary>Image based lighting from an equirect HDR: source cube with mips, GGX-prefiltered specular cube, diffuse irradiance cube.</summary>
public sealed class EnvironmentLight : IDisposable
{
    static readonly int CubeSize = AppConfig.Limits.Environment.CubeSize, SpecSize = AppConfig.Limits.Environment.SpecularSize, IrrSize = AppConfig.Limits.Environment.IrradianceSize;
    public static int SpecularMips { get; } = AppConfig.Limits.Environment.SpecularMips;
    readonly GpuDevice _gpu;
    readonly List<ID3D12Resource> _resources = [];
    readonly List<uint> _descriptors = [];
    public uint SpecularSrv { get; }
    public uint IrradianceSrv { get; }
    public string Name { get; }

    public EnvironmentLight(GpuDevice gpu, ShaderLibrary shaders, string name, float[] equirectRgba, int width, int height)
    {
        _gpu = gpu;
        Name = name;
        var cubeMips = (int)Math.Log2(CubeSize) + 1;
        // The equirect image and the source cube are only needed to build the two cubes the viewport samples.
        using var src = Upload.TextureRgba32F(gpu, equirectRgba, width, height);
        using var cube = Cube(CubeSize, cubeMips);
        var temp = new List<uint>();
        uint Temp(uint d) { temp.Add(d); return d; }
        var srcSrv = Temp(gpu.Bindless.CreateSrv(src));
        var spec = Keep(Cube(SpecSize, SpecularMips));
        var irr = Keep(Cube(IrrSize, 1));
        var cubeUav = Enumerable.Range(0, cubeMips).Select(m => Temp(gpu.Bindless.CreateUav(cube, ArrayUav(m)))).ToArray();
        var specUav = Enumerable.Range(0, SpecularMips).Select(m => Temp(gpu.Bindless.CreateUav(spec, ArrayUav(m)))).ToArray();
        var irrUav = Temp(gpu.Bindless.CreateUav(irr, ArrayUav(0)));
        var cubeSrv = Temp(gpu.Bindless.CreateSrv(cube, CubeSrv(cubeMips)));
        SpecularSrv = Desc(gpu.Bindless.CreateSrv(spec, CubeSrv(SpecularMips)));
        IrradianceSrv = Desc(gpu.Bindless.CreateSrv(irr, CubeSrv(1)));

        var (rs, toCube) = Compute(shaders, "CSEquirectToCube");
        var (_, down) = Compute(shaders, "CSDownsample");
        var (_, prefilter) = Compute(shaders, "CSPrefilter");
        var (_, irradiance) = Compute(shaders, "CSIrradiance");
        Upload.OneShot(gpu, list =>
        {
            list.SetComputeRootSignature(rs);
            Run(list, toCube, srcSrv, cubeUav[0], CubeSize);
            for (var m = 1; m < cubeMips; m++) Run(list, down, cubeUav[m - 1], cubeUav[m], CubeSize >> m);
            list.ResourceBarrierTransition(cube, ResourceStates.UnorderedAccess, ResourceStates.AllShaderResource);
            for (var m = 0; m < SpecularMips; m++)
                Run(list, prefilter, cubeSrv, specUav[m], SpecSize >> m, cubeMips, m / (float)(SpecularMips - 1), m == 0 ? 1u : (uint)AppConfig.Limits.Environment.SpecularSamples);
            Run(list, irradiance, cubeSrv, irrUav, IrrSize, cubeMips, 0, (uint)AppConfig.Limits.Environment.IrradianceSamples);
            list.ResourceBarrierTransition(spec, ResourceStates.UnorderedAccess, ResourceStates.AllShaderResource);
            list.ResourceBarrierTransition(irr, ResourceStates.UnorderedAccess, ResourceStates.AllShaderResource);
        });
        foreach (var p in new[] { toCube, down, prefilter, irradiance }) p.Dispose();
        rs.Dispose();
        foreach (var d in temp) gpu.Bindless.Free(d);
    }

    static unsafe void Run(ID3D12GraphicsCommandList4 list, ID3D12PipelineState pso, uint src, uint dst, int size, int mips = 1, float roughness = 0, uint samples = 0)
    {
        list.SetPipelineState(pso);
        var k = stackalloc uint[] { src, dst, (uint)size, (uint)mips, BitConverter.SingleToUInt32Bits(roughness), samples, 0, 0 };
        list.SetComputeRoot32BitConstants(0, 8, k, 0);
        var g = (uint)(size + 7) / 8;
        list.Dispatch(g, g, 6);
        list.ResourceBarrierUnorderedAccessView(null!);
    }

    (ID3D12RootSignature, ID3D12PipelineState) Compute(ShaderLibrary shaders, string entry)
    {
        var bc = shaders.Get("environment.hlsl", entry, DxcShaderStage.Compute).Bytecode;
        var rs = _gpu.Device.CreateRootSignature(0, bc.AsSpan());
        return (rs, _gpu.Device.CreateComputePipelineState<ID3D12PipelineState>(new ComputePipelineStateDescription { RootSignature = rs, ComputeShader = bc }));
    }

    ID3D12Resource Cube(int size, int mips) => _gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None,
        ResourceDescription.Texture2D(Format.R16G16B16A16_Float, (uint)size, (uint)size, 6, (ushort)mips, flags: ResourceFlags.AllowUnorderedAccess), ResourceStates.UnorderedAccess);

    static UnorderedAccessViewDescription ArrayUav(int mip) => new()
    {
        Format = Format.R16G16B16A16_Float, ViewDimension = UnorderedAccessViewDimension.Texture2DArray,
        Texture2DArray = new Texture2DArrayUnorderedAccessView { MipSlice = (uint)mip, FirstArraySlice = 0, ArraySize = 6 }
    };

    static ShaderResourceViewDescription CubeSrv(int mips) => new()
    {
        Format = Format.R16G16B16A16_Float, ViewDimension = Vortice.Direct3D12.ShaderResourceViewDimension.TextureCube, Shader4ComponentMapping = ShaderComponentMapping.Default,
        TextureCube = new TextureCubeShaderResourceView { MipLevels = (uint)mips }
    };

    ID3D12Resource Keep(ID3D12Resource r) { _resources.Add(r); return r; }
    uint Desc(uint d) { _descriptors.Add(d); return d; }

    public void Dispose()
    {
        foreach (var d in _descriptors) _gpu.Bindless.Free(d);
        foreach (var r in _resources) r.Dispose();
    }
}

/// <summary>Procedural equirect skies until HDRI files are imported. Linear RGBA float, width = 2 * height.</summary>
public static class EnvironmentPresets
{
    public static readonly string[] Names = ["Studio", "Sunset", "Overcast"];

    public static float[] Create(string name, int width = 1024)
    {
        var h = width / 2;
        var px = new float[width * h * 4];
        Parallel.For(0, h, y =>
        {
            var theta = (y + 0.5f) / h * MathF.PI;
            for (var x = 0; x < width; x++)
            {
                var phi = (x + 0.5f) / width * MathF.Tau - MathF.PI;
                var d = new System.Numerics.Vector3(MathF.Sin(theta) * MathF.Cos(phi), MathF.Cos(theta), MathF.Sin(theta) * MathF.Sin(phi));
                var c = name switch { "Sunset" => Sunset(d), "Overcast" => Overcast(d), _ => Studio(d) };
                var i = (y * width + x) * 4;
                px[i] = c.X; px[i + 1] = c.Y; px[i + 2] = c.Z; px[i + 3] = 1;
            }
        });
        return px;
    }

    static System.Numerics.Vector3 V(float r, float g, float b) => new(r, g, b);

    static System.Numerics.Vector3 Studio(System.Numerics.Vector3 d)
    {
        // Dark floor, soft grey ceiling and large soft boxes (key, fill, top, rim): metals need wide bright areas to reflect.
        var c = System.Numerics.Vector3.Lerp(V(0.03f, 0.03f, 0.033f), V(0.3f, 0.3f, 0.31f), Math.Clamp(d.Y * 0.6f + 0.45f, 0, 1));
        c += Box(d, V(0.6f, 0.6f, 0.5f), 0.5f, 5f) + Box(d, V(-0.8f, 0.35f, -0.2f), 0.45f, 2.2f) + Box(d, V(0f, 1f, 0f), 0.6f, 2f) + Box(d, V(0.1f, 0.25f, -0.95f), 0.3f, 3f);
        return c;
    }

    static System.Numerics.Vector3 Sunset(System.Numerics.Vector3 d)
    {
        var sun = System.Numerics.Vector3.Normalize(V(0.8f, 0.12f, 0.3f));
        var sky = d.Y > 0
            ? System.Numerics.Vector3.Lerp(V(1.4f, 0.55f, 0.25f), V(0.15f, 0.25f, 0.6f), MathF.Pow(d.Y, 0.5f))
            : V(0.08f, 0.06f, 0.05f);
        var s = System.Numerics.Vector3.Dot(d, sun);
        return sky + (s > 0.9995f ? V(800, 500, 250) : V(2f, 1f, 0.4f) * MathF.Pow(MathF.Max(s, 0), 64));
    }

    static System.Numerics.Vector3 Overcast(System.Numerics.Vector3 d)
        => d.Y > 0 ? V(0.9f, 0.92f, 0.95f) * (0.6f + 0.6f * d.Y) : V(0.18f, 0.17f, 0.16f);

    static System.Numerics.Vector3 Box(System.Numerics.Vector3 d, System.Numerics.Vector3 dir, float size, float intensity)
    {
        // Soft edge over the outer 20 % of the angle, like a diffuser.
        var angle = MathF.Acos(Math.Clamp(System.Numerics.Vector3.Dot(d, System.Numerics.Vector3.Normalize(dir)), -1, 1));
        var k = 1 - Math.Clamp((angle - size * 0.8f) / (size * 0.2f), 0, 1);
        return V(intensity, intensity, intensity * 0.97f) * k;
    }
}
