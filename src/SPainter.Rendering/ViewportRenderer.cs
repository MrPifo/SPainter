using SPainter.Core.Config;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using SPainter.Core.Geometry;
using SPainter.Core.Parameters;
using SPainter.Gpu;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.Dxc;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace SPainter.Rendering;

public enum Tonemapper : uint { None = 0, Neutral = 1, Aces = 2 }

/// <summary>What the viewport shows: the lit material or one channel / bake map unlit.</summary>
public enum ViewMode : uint { Material = 0, BaseColor, Roughness, Metallic, Normal, Height, Emission, AmbientOcclusion, Curvature, Thickness, Id, BentNormal, WorldNormal, BakedNormal, BakedHeight }

/// <summary>Orbit camera. Right-handed, Y up.</summary>
/// <summary>
/// Orbit camera with smooth follow: input moves a goal, <see cref="Step"/> eases the view towards it.
/// Setting a property directly (MCP, frame model) jumps there without easing.
/// </summary>
public sealed class OrbitCamera
{
    Vector3 _target, _goalTarget;
    static CameraBehavior Cfg => AppConfig.Behavior.Camera;
    float _yaw = Cfg.StartYaw, _goalYaw = Cfg.StartYaw, _pitch = Cfg.StartPitch, _goalPitch = Cfg.StartPitch, _distance = Cfg.StartDistance, _goalDistance = Cfg.StartDistance;

    public Vector3 Target { get => _target; set => _target = _goalTarget = value; }
    public float Yaw { get => _yaw; set => _yaw = _goalYaw = value; }
    public float Pitch { get => _pitch; set => _pitch = _goalPitch = Math.Clamp(value, -Cfg.PitchLimit, Cfg.PitchLimit); }
    public float Distance { get => _distance; set => _distance = _goalDistance = value; }
    public float FovY { get; set; } = Cfg.FieldOfView;
    /// <summary>How fast the view follows the goal (1/s). Higher = snappier.</summary>
    public float Sharpness { get; set; } = Cfg.Smoothing;

    public Vector3 Position => _target + _distance * Dir(_yaw, _pitch);
    public Matrix4x4 View => Matrix4x4.CreateLookAt(Position, _target, Vector3.UnitY);
    public Matrix4x4 Projection(float aspect) => Matrix4x4.CreatePerspectiveFieldOfView(FovY, aspect, _distance * 0.01f, _distance * 100f);

    static Vector3 Dir(float yaw, float pitch) => new(MathF.Cos(pitch) * MathF.Sin(yaw), MathF.Sin(pitch), MathF.Cos(pitch) * MathF.Cos(yaw));

    /// <summary>World ray through a viewport pixel (pixel coordinates, top-left origin).</summary>
    public (Vector3 Origin, Vector3 Direction) Ray(float px, float py, float width, float height)
    {
        var vp = View * Projection(width / height);
        Matrix4x4.Invert(vp, out var inv);
        float x = px / width * 2 - 1, y = 1 - py / height * 2;
        var near = Vector4.Transform(new Vector4(x, y, 0, 1), inv);
        var far = Vector4.Transform(new Vector4(x, y, 1, 1), inv);
        var a = new Vector3(near.X, near.Y, near.Z) / near.W;
        var b = new Vector3(far.X, far.Y, far.Z) / far.W;
        return (Position, Vector3.Normalize(b - a));
    }

    /// <summary>Camera axes (right, up, forward) in world space.</summary>
    public (Vector3 Right, Vector3 Up, Vector3 Forward) Axes()
    {
        var fwd = Vector3.Normalize(_target - Position);
        var right = Vector3.Normalize(Vector3.Cross(fwd, Vector3.UnitY));
        return (right, Vector3.Cross(right, fwd), fwd);
    }

    public void Orbit(float dx, float dy) { _goalYaw -= dx; _goalPitch = Math.Clamp(_goalPitch + dy, -Cfg.PitchLimit, Cfg.PitchLimit); }
    public void Zoom(float factor) => _goalDistance = Math.Clamp(_goalDistance * factor, Cfg.MinDistance, Cfg.MaxDistance);

    public void Pan(float dx, float dy)
    {
        var fwd = -Dir(_goalYaw, _goalPitch);
        var right = Vector3.Normalize(Vector3.Cross(fwd, Vector3.UnitY));
        var up = Vector3.Cross(right, fwd);
        _goalTarget += (-right * dx + up * dy) * _goalDistance;
    }

    /// <summary>Eases to a new pivot (double-click focus).</summary>
    public void FocusOn(Vector3 point) => _goalTarget = point;

    /// <summary>Moves the view towards the goal. Returns true while it is still moving.</summary>
    public bool Step(float seconds)
    {
        var k = 1 - MathF.Exp(-Sharpness * Math.Clamp(seconds, 0, 0.1f));
        _yaw += (_goalYaw - _yaw) * k;
        _pitch += (_goalPitch - _pitch) * k;
        _distance *= MathF.Pow(_goalDistance / _distance, k);
        _target += (_goalTarget - _target) * k;
        var moving = MathF.Abs(_goalYaw - _yaw) > 1e-4f || MathF.Abs(_goalPitch - _pitch) > 1e-4f
                     || MathF.Abs(_goalDistance / _distance - 1) > 1e-4f || (_goalTarget - _target).Length() > 1e-4f * _distance;
        if (!moving) { _yaw = _goalYaw; _pitch = _goalPitch; _distance = _goalDistance; _target = _goalTarget; }
        return moving;
    }
}

/// <summary>Viewport look settings (not part of the document, not undoable).</summary>
public sealed class ViewportSettings
{
    public float Exposure { get; set; }
    public Tonemapper Tonemapper { get; set; } = Tonemapper.Neutral;
    public float EnvIntensity { get; set; } = 1f;
    public float EnvRotation { get; set; }
    public float SkyBlur { get; set; } = 0.6f;
    public ViewMode View { get; set; }
    /// <summary>2D UV view: pan (UV center) and zoom (1 = the 0..1 square fills the height).</summary>
    public System.Numerics.Vector2 UvPan { get; set; } = new(0.5f, 0.5f);
    public float UvZoom { get; set; } = AppConfig.Behavior.View2d.StartZoom;
    public bool UvWireframe { get; set; } = true;
    /// <summary>Sun: direct light with ray-traced shadows.</summary>
    public bool SunEnabled { get; set; } = true;
    public float SunIntensity { get; set; } = 1.5f;
    /// <summary>Height above the horizon and azimuth offset (radians).</summary>
    public float SunElevation { get; set; } = 0.9f;
    public float SunAzimuth { get; set; } = 0.9f;
    /// <summary>Half angle of the sun disk for soft ground shadows (radians).</summary>
    public float SunSoftness { get; set; } = 0.06f;
    public Vector3 LightColor { get; set; } = new(1f, 0.97f, 0.92f);
    /// <summary>Invisible ground under the model that shows its shadow and contact darkening.</summary>
    public bool ShadowCatcher { get; set; } = true;
    /// <summary>FXAA after tonemapping (on top of 4x MSAA): smooths shading and specular edges.</summary>
    public bool Fxaa { get; set; } = true;
    /// <summary>How much the baked mesh AO darkens the ambient light in the viewport (0 = off). Export is not affected.</summary>
    public float AoStrength { get; set; } = 1f;

    /// <summary>Direction towards the sun (world space).</summary>
    public Vector3 ToSun
    {
        get
        {
            var az = SunAzimuth;
            return Vector3.Normalize(new Vector3(MathF.Cos(SunElevation) * MathF.Sin(az), MathF.Sin(SunElevation), MathF.Cos(SunElevation) * MathF.Cos(az)));
        }
    }

    public Vector3 LightDirection => -ToSun;
    public float LightIntensity => SunEnabled ? SunIntensity : 0;
}

/// <summary>Constant material for parts whose texture set has no composited maps yet.</summary>
public record struct PreviewMaterial(ColorRgba BaseColor, float Roughness, float Metallic, float Specular, float Occlusion, ColorRgba Emission)
{
    public static PreviewMaterial Default => new(new ColorRgba(0.5f, 0.5f, 0.5f), 0.5f, 0, 0.5f, 1, ColorRgba.Black);
}

/// <summary>Bindless indices of a texture set's composited maps (see SPainter.Engine).</summary>
public readonly record struct MaterialMaps(uint Color, uint Material, uint Normal, uint Emission, uint Height, uint Bake, uint Thickness, uint Id, uint Bent, uint Baked, uint Specular)
{
    public const uint None = uint.MaxValue;
    public static MaterialMaps Empty => new(None, None, None, None, None, None, None, None, None, None, None);
}

/// <summary>Shadow catcher data from the engine: ground texture (sun shadow, AO), TLAS for shadow rays, ground square.</summary>
public sealed record GroundInfo(uint ShadowSrv, uint Tlas, Vector3 Center, float Extent, float ModelSize);

/// <summary>One submesh to draw with the maps of its texture set.</summary>
public readonly record struct DrawItem(GpuMesh Mesh, Submesh Range, MaterialMaps Maps);

[StructLayout(LayoutKind.Sequential)]
struct FrameData
{
    public Matrix4x4 ViewProj, InvViewProj;
    public Vector3 CameraPos; public float Exposure;
    public Vector3 LightDir; public float LightIntensity;
    public Vector3 LightColor; public float EnvIntensity;
    public float EnvRotation; public uint EnvSpecular, EnvIrradiance, SpecularMips;
    public uint Tonemapper, FrameIndex; public float SkyBlur; public uint ViewMode;
    public uint SceneTlas, GroundShadow; public float GroundY, GroundExtent;
    public float GroundCenterX, GroundCenterZ; public uint ShadowFlags; public float ShadowBias;
    public float AoStrength, Pad0, Pad1, Pad2;
}

/// <summary>
/// Renders the 3D viewport: MSAA HDR scene (sky + mesh) -> resolve -> tonemap into the shared 8-bit image.
/// Pipelines rebuild automatically when shaders hot-reload.
/// </summary>
public sealed unsafe class ViewportRenderer : IDisposable
{
    static readonly int Msaa = AppConfig.Limits.Viewport.Msaa, FrameSlots = AppConfig.Limits.Viewport.FrameSlots;
    const Format HdrFormat = Format.R16G16B16A16_Float;
    readonly GpuDevice _gpu;
    readonly ShaderLibrary _shaders;
    readonly ILogger _log;
    readonly ID3D12Resource _frameCb;
    readonly uint[] _frameCbv = new uint[FrameSlots];
    readonly byte* _frameCbPtr;
    ID3D12RootSignature? _rs;
    ID3D12PipelineState? _meshPso, _skyPso, _tonemapPso, _fxaaPso, _uvBackPso, _uvWirePso;
    int _shaderStamp = -1;
    ID3D12Resource? _msaaColor, _depth, _resolved, _ldr;
    CpuDescriptorHandle _msaaRtv, _dsv, _ldrRtv;
    uint _resolvedSrv, _ldrSrv;
    readonly Dictionary<ID3D12Resource, CpuDescriptorHandle> _targetRtvs = [];
    int _width, _height;
    uint _frame;

    public OrbitCamera Camera { get; } = new();
    public ViewportSettings Settings { get; set; } = new();
    public EnvironmentLight? Environment { get; set; }
    public IReadOnlyList<DrawItem> Draws { get; set; } = [];
    /// <summary>When set, the renderer shows the 2D UV view of these maps instead of the 3D scene.</summary>
    public MaterialMaps? UvMaps { get; set; }
    /// <summary>Position bake of the UV view's texture set (coverage), and the submeshes for the wireframe.</summary>
    public uint UvPosition { get; set; } = MaterialMaps.None;
    public IReadOnlyList<DrawItem> UvDraws { get; set; } = [];
    public PreviewMaterial Material { get; set; } = PreviewMaterial.Default;
    /// <summary>Shadow data for the 3D view (null = no shadows).</summary>
    public GroundInfo? Ground { get; set; }

    public ViewportRenderer(GpuDevice gpu, ShaderLibrary shaders, ILogger logger)
    {
        _gpu = gpu;
        _shaders = shaders;
        _log = logger;
        var slot = (sizeof(FrameData) + 255) & ~255;
        _frameCb = gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Upload), HeapFlags.None, ResourceDescription.Buffer((ulong)(slot * FrameSlots)), ResourceStates.GenericRead);
        void* p;
        _frameCb.Map(0, null, &p);
        _frameCbPtr = (byte*)p;
        for (var i = 0; i < FrameSlots; i++)
        {
            _frameCbv[i] = gpu.Bindless.Allocate();
            gpu.Device.CreateConstantBufferView(new ConstantBufferViewDescription(_frameCb.GPUVirtualAddress + (ulong)(i * slot), (uint)slot), gpu.Bindless.Cpu(_frameCbv[i]));
        }
        BuildPipelines();
    }

    void BuildPipelines()
    {
        var meshVs = _shaders.Get("viewport_mesh.hlsl", "VSMain", DxcShaderStage.Vertex);
        var meshPs = _shaders.Get("viewport_mesh.hlsl", "PSMain", DxcShaderStage.Pixel);
        var fsVs = _shaders.Get("viewport_fullscreen.hlsl", "VSFullscreen", DxcShaderStage.Vertex);
        var skyPs = _shaders.Get("viewport_fullscreen.hlsl", "PSSky", DxcShaderStage.Pixel);
        var tmPs = _shaders.Get("viewport_fullscreen.hlsl", "PSTonemap", DxcShaderStage.Pixel);
        var fxaaPs = _shaders.Get("viewport_fullscreen.hlsl", "PSFxaa", DxcShaderStage.Pixel);
        var uvVs = _shaders.Get("viewport_uv.hlsl", "VSUvBackground", DxcShaderStage.Vertex);
        var uvPs = _shaders.Get("viewport_uv.hlsl", "PSUvBackground", DxcShaderStage.Pixel);
        var wireVs = _shaders.Get("viewport_uv.hlsl", "VSUvWire", DxcShaderStage.Vertex);
        var wirePs = _shaders.Get("viewport_uv.hlsl", "PSUvWire", DxcShaderStage.Pixel);
        var stamp = meshVs.Version + meshPs.Version + fsVs.Version + skyPs.Version + tmPs.Version + uvVs.Version + uvPs.Version + wireVs.Version + wirePs.Version + fxaaPs.Version;
        if (stamp == _shaderStamp) return;
        _gpu.Queue.Flush();
        _meshPso?.Dispose(); _skyPso?.Dispose(); _tonemapPso?.Dispose(); _fxaaPso?.Dispose(); _uvBackPso?.Dispose(); _uvWirePso?.Dispose(); _rs?.Dispose();
        _rs = _gpu.Device.CreateRootSignature(0, meshVs.Bytecode.AsSpan());
        _uvBackPso = Pso(uvVs.Bytecode, uvPs.Bytecode, HdrFormat, Msaa, true, RasterizerDescription.CullNone, depthWrite: false);
        _uvWirePso = Pso(wireVs.Bytecode, wirePs.Bytecode, HdrFormat, Msaa, true, new RasterizerDescription(CullMode.None, FillMode.Wireframe) { AntialiasedLineEnable = true }, depthWrite: false);
        _meshPso = Pso(meshVs.Bytecode, meshPs.Bytecode, HdrFormat, Msaa, true, new RasterizerDescription(CullMode.None, FillMode.Solid) { FrontCounterClockwise = true });
        _skyPso = Pso(fsVs.Bytecode, skyPs.Bytecode, HdrFormat, Msaa, true, RasterizerDescription.CullNone, depthWrite: false);
        _tonemapPso = Pso(fsVs.Bytecode, tmPs.Bytecode, Format.R8G8B8A8_UNorm, 1, false, RasterizerDescription.CullNone);
        _fxaaPso = Pso(fsVs.Bytecode, fxaaPs.Bytecode, Format.R8G8B8A8_UNorm, 1, false, RasterizerDescription.CullNone);
        _shaderStamp = stamp;
        _log.LogInformation("Viewport pipelines built (shader stamp {Stamp})", stamp);
    }

    ID3D12PipelineState Pso(byte[] vs, byte[] ps, Format rt, int samples, bool depth, RasterizerDescription raster, bool depthWrite = true)
    {
        var desc = new GraphicsPipelineStateDescription
        {
            RootSignature = _rs,
            VertexShader = vs,
            PixelShader = ps,
            SampleMask = uint.MaxValue,
            RasterizerState = raster,
            BlendState = BlendDescription.Opaque,
            DepthStencilState = depth
                ? new DepthStencilDescription(true, depthWrite ? DepthWriteMask.All : DepthWriteMask.Zero, depthWrite ? ComparisonFunction.Less : ComparisonFunction.LessEqual)
                : DepthStencilDescription.None,
            PrimitiveTopologyType = PrimitiveTopologyType.Triangle,
            RenderTargetFormats = [rt],
            DepthStencilFormat = depth ? Format.D32_Float : Format.Unknown,
            SampleDescription = new SampleDescription((uint)samples, 0)
        };
        return _gpu.Device.CreateGraphicsPipelineState<ID3D12PipelineState>(desc);
    }

    void EnsureTargets(int w, int h)
    {
        if (w == _width && h == _height && _msaaColor != null) return;
        _gpu.Queue.Flush();
        FreeTargets();
        _width = w; _height = h;
        _msaaColor = _gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None,
            ResourceDescription.Texture2D(HdrFormat, (uint)w, (uint)h, 1, 1, (uint)Msaa, 0, ResourceFlags.AllowRenderTarget), ResourceStates.RenderTarget, new ClearValue(HdrFormat, new Color4(0, 0, 0, 1)));
        _depth = _gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None,
            ResourceDescription.Texture2D(Format.D32_Float, (uint)w, (uint)h, 1, 1, (uint)Msaa, 0, ResourceFlags.AllowDepthStencil), ResourceStates.DepthWrite, new ClearValue(Format.D32_Float, 1f, 0));
        _resolved = _gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None,
            ResourceDescription.Texture2D(HdrFormat, (uint)w, (uint)h, 1, 1), ResourceStates.PixelShaderResource);
        _ldr = _gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None,
            ResourceDescription.Texture2D(Format.R8G8B8A8_UNorm, (uint)w, (uint)h, 1, 1, flags: ResourceFlags.AllowRenderTarget), ResourceStates.PixelShaderResource);
        _ldrRtv = _gpu.Rtv.Allocate();
        _gpu.Device.CreateRenderTargetView(_ldr, null, _ldrRtv);
        _ldrSrv = _gpu.Bindless.CreateSrv(_ldr);
        _msaaRtv = _gpu.Rtv.Allocate();
        _gpu.Device.CreateRenderTargetView(_msaaColor, null, _msaaRtv);
        _dsv = _gpu.Dsv.Allocate();
        _gpu.Device.CreateDepthStencilView(_depth, null, _dsv);
        _resolvedSrv = _gpu.Bindless.CreateSrv(_resolved);
    }

    void FreeTargets()
    {
        if (_msaaColor == null) return;
        _gpu.Rtv.Free(_msaaRtv); _gpu.Dsv.Free(_dsv); _gpu.Bindless.Free(_resolvedSrv);
        _gpu.Rtv.Free(_ldrRtv); _gpu.Bindless.Free(_ldrSrv);
        _msaaColor.Dispose(); _depth!.Dispose(); _resolved!.Dispose(); _ldr!.Dispose();
        _msaaColor = null;
    }

    CpuDescriptorHandle TargetRtv(ID3D12Resource target)
    {
        if (_targetRtvs.TryGetValue(target, out var h)) return h;
        h = _gpu.Rtv.Allocate();
        _gpu.Device.CreateRenderTargetView(target, null, h);
        return _targetRtvs[target] = h;
    }

    /// <summary>Call when a shared target image is disposed.</summary>
    public void ForgetTarget(ID3D12Resource target)
    {
        if (_targetRtvs.Remove(target, out var h)) _gpu.Rtv.Free(h);
    }

    /// <summary>Records the frame. <paramref name="target"/> must be in COMMON state; it is returned to COMMON.</summary>
    public void Record(ID3D12GraphicsCommandList4 list, ID3D12Resource target, int width, int height, GpuTimer? timer = null)
    {
        BuildPipelines();
        EnsureTargets(width, height);
        WriteFrameData(width, height);
        var cbv = _frameCbv[_frame % FrameSlots];
        list.SetDescriptorHeaps(_gpu.Bindless.Heap);
        list.SetGraphicsRootSignature(_rs);
        list.RSSetViewport(new Viewport(0, 0, width, height));
        list.RSSetScissorRect(new RectI(0, 0, width, height));
        list.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);

        using (timer?.Measure(list, "Scene"))
        {
            list.OMSetRenderTargets(_msaaRtv, _dsv);
            list.ClearRenderTargetView(_msaaRtv, new Color4(0.02f, 0.02f, 0.024f, 1));
            list.ClearDepthStencilView(_dsv, ClearFlags.Depth, 1, 0);
            if (UvMaps is { } uv)
            {
                var k = stackalloc uint[20];
                var f = (float*)k;
                k[0] = cbv; k[1] = uv.Color; k[2] = uv.Material; k[3] = uv.Normal; k[4] = uv.Emission; k[5] = uv.Height; k[6] = uv.Bake; k[7] = uv.Thickness;
                k[8] = uv.Id; k[9] = UvPosition; k[11] = (uint)Settings.View; k[16] = uv.Bent; k[17] = uv.Baked; k[18] = uv.Specular;
                f[12] = Settings.UvPan.X; f[13] = Settings.UvPan.Y; f[14] = Settings.UvZoom; f[15] = width / (float)height;
                list.SetGraphicsRoot32BitConstants(0, 20, k, 0);
                list.SetPipelineState(_uvBackPso);
                list.DrawInstanced(3, 1, 0, 0);
                if (Settings.UvWireframe)
                {
                    list.SetPipelineState(_uvWirePso);
                    foreach (var d in UvDraws)
                    {
                        k[10] = d.Mesh.VertexSrv;
                        list.SetGraphicsRoot32BitConstants(0, 20, k, 0);
                        list.IASetIndexBuffer(d.Mesh.IndexView);
                        list.DrawIndexedInstanced((uint)d.Range.IndexCount, 1, (uint)d.Range.IndexStart, 0, 0);
                    }
                }
            }
            else if (Draws.Count > 0)
            {
                var m = Material;
                var k = stackalloc uint[24];
                var f = (float*)k;
                f[8] = m.BaseColor.R; f[9] = m.BaseColor.G; f[10] = m.BaseColor.B; f[11] = m.Metallic;
                f[12] = m.Roughness; f[13] = m.Specular; f[14] = m.Occlusion;
                f[16] = m.Emission.R; f[17] = m.Emission.G; f[18] = m.Emission.B;
                list.SetPipelineState(_meshPso);
                foreach (var d in Draws)
                {
                    k[0] = cbv; k[1] = d.Mesh.VertexSrv;
                    k[2] = d.Maps.Color; k[3] = d.Maps.Material; k[4] = d.Maps.Normal; k[5] = d.Maps.Emission; k[6] = d.Maps.Height; k[7] = d.Maps.Bake;
                    k[15] = d.Maps.Specular; k[20] = d.Maps.Thickness; k[21] = d.Maps.Id; k[22] = d.Maps.Bent; k[23] = d.Maps.Baked;
                    list.SetGraphicsRoot32BitConstants(0, 24, k, 0);
                    list.IASetIndexBuffer(d.Mesh.IndexView);
                    list.DrawIndexedInstanced((uint)d.Range.IndexCount, 1, (uint)d.Range.IndexStart, 0, 0);
                }
            }
            if (Environment != null && UvMaps == null)
            {
                var k = stackalloc uint[] { cbv, 0, 0, 0 };
                list.SetGraphicsRoot32BitConstants(0, 4, k, 0);
                list.SetPipelineState(_skyPso);
                list.DrawInstanced(3, 1, 0, 0);
            }
        }
        using (timer?.Measure(list, "Resolve+Tonemap"))
        {
            list.ResourceBarrierTransition(_msaaColor!, ResourceStates.RenderTarget, ResourceStates.ResolveSource);
            list.ResourceBarrierTransition(_resolved!, ResourceStates.PixelShaderResource, ResourceStates.ResolveDest);
            list.ResolveSubresource(_resolved!, 0, _msaaColor!, 0, HdrFormat);
            list.ResourceBarrierTransition(_msaaColor!, ResourceStates.ResolveSource, ResourceStates.RenderTarget);
            list.ResourceBarrierTransition(_resolved!, ResourceStates.ResolveDest, ResourceStates.PixelShaderResource);
            // Tonemap into the LDR image (luma in alpha), then FXAA (or a plain copy) into the shared target.
            list.ResourceBarrierTransition(_ldr!, ResourceStates.PixelShaderResource, ResourceStates.RenderTarget);
            list.OMSetRenderTargets(_ldrRtv);
            var k = stackalloc uint[] { cbv, _resolvedSrv, 0, 0 };
            list.SetGraphicsRoot32BitConstants(0, 4, k, 0);
            list.SetPipelineState(_tonemapPso);
            list.DrawInstanced(3, 1, 0, 0);
            list.ResourceBarrierTransition(_ldr!, ResourceStates.RenderTarget, ResourceStates.PixelShaderResource);
            list.ResourceBarrierTransition(target, ResourceStates.Common, ResourceStates.RenderTarget);
            list.OMSetRenderTargets(TargetRtv(target));
            k[1] = _ldrSrv; k[2] = Settings.Fxaa && UvMaps == null ? 1u : 0u;
            list.SetGraphicsRoot32BitConstants(0, 4, k, 0);
            list.SetPipelineState(_fxaaPso);
            list.DrawInstanced(3, 1, 0, 0);
            list.ResourceBarrierTransition(target, ResourceStates.RenderTarget, ResourceStates.Common);
        }
        _frame++;
    }

    /// <summary>Renders the current draws offscreen and returns RGBA8 rows top to bottom (opaque).</summary>
    public byte[] RenderToRgba(int width, int height)
    {
        using var target = _gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None,
            ResourceDescription.Texture2D(Format.R8G8B8A8_UNorm, (uint)width, (uint)height, 1, 1, flags: ResourceFlags.AllowRenderTarget), ResourceStates.Common);
        var desc = target.Description;
        PlacedSubresourceFootPrint fp; uint rows; ulong rowSize, total;
        _gpu.Device.GetCopyableFootprints(desc, 0, 1, 0, &fp, &rows, &rowSize, out total);
        using var readback = _gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Readback), HeapFlags.None, ResourceDescription.Buffer(total), ResourceStates.CopyDest);
        var footprint = fp;
        Upload.OneShot(_gpu, list =>
        {
            Record(list, target, width, height);
            list.ResourceBarrierTransition(target, ResourceStates.Common, ResourceStates.CopySource);
            list.CopyTextureRegion(new TextureCopyLocation(readback, footprint), 0, 0, 0, new TextureCopyLocation(target, 0));
            list.ResourceBarrierTransition(target, ResourceStates.CopySource, ResourceStates.Common);
        });
        ForgetTarget(target);
        var rgba = new byte[width * height * 4];
        void* p;
        readback.Map(0, null, &p);
        fixed (byte* dst = rgba)
            for (var y = 0; y < height; y++)
                // The tonemap pass writes rows flipped for the compositor (ANGLE); flip back.
                Buffer.MemoryCopy((byte*)p + y * (long)footprint.Footprint.RowPitch, dst + (height - 1 - y) * (long)width * 4, width * 4, width * 4);
        readback.Unmap(0);
        for (var i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
        return rgba;
    }

    void WriteFrameData(int w, int h)
    {
        var view = Camera.View;
        var proj = Camera.Projection(w / (float)h);
        var vp = view * proj;
        Matrix4x4.Invert(vp, out var inv);
        var s = Settings;
        var d = new FrameData
        {
            ViewProj = vp, InvViewProj = inv, CameraPos = Camera.Position, Exposure = s.Exposure,
            LightDir = s.LightDirection, LightIntensity = s.LightIntensity, LightColor = s.LightColor, EnvIntensity = Environment == null ? 0 : s.EnvIntensity,
            EnvRotation = s.EnvRotation, EnvSpecular = Environment?.SpecularSrv ?? 0, EnvIrradiance = Environment?.IrradianceSrv ?? 0,
            SpecularMips = (uint)EnvironmentLight.SpecularMips, Tonemapper = (uint)s.Tonemapper, FrameIndex = _frame, SkyBlur = s.SkyBlur, ViewMode = (uint)s.View,
            SceneTlas = Ground?.Tlas ?? uint.MaxValue, GroundShadow = Ground?.ShadowSrv ?? uint.MaxValue,
            GroundY = Ground?.Center.Y ?? 0, GroundExtent = Ground?.Extent ?? 1, GroundCenterX = Ground?.Center.X ?? 0, GroundCenterZ = Ground?.Center.Z ?? 0,
            // 1 = sun shadows on the model, 2 = shadow catcher
            ShadowFlags = Ground == null ? 0u : (s.SunEnabled ? 1u : 0u) | (s.ShadowCatcher ? 2u : 0u),
            ShadowBias = (Ground?.ModelSize ?? 1) * 2e-4f,
            AoStrength = s.AoStrength
        };
        var slot = (sizeof(FrameData) + 255) & ~255;
        *(FrameData*)(_frameCbPtr + (_frame % FrameSlots) * slot) = d;
    }

    public void Dispose()
    {
        _gpu.Queue.Flush();
        FreeTargets();
        foreach (var h in _targetRtvs.Values) _gpu.Rtv.Free(h);
        foreach (var c in _frameCbv) _gpu.Bindless.Free(c);
        _frameCb.Unmap(0);
        _frameCb.Dispose();
        _meshPso?.Dispose(); _skyPso?.Dispose(); _tonemapPso?.Dispose(); _fxaaPso?.Dispose(); _uvBackPso?.Dispose(); _uvWirePso?.Dispose(); _rs?.Dispose();
    }
}
