using SPainter.Core.Config;
using System.Diagnostics;
using System.Numerics;
using Microsoft.Extensions.Logging;
using SPainter.Core.Document;
using SPainter.Core.Geometry;
using SPainter.Gpu;
using SPainter.Rendering;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.Dxc;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace SPainter.Engine;

/// <summary>GPU maps of one texture set: mesh attribute bakes and composited channels.</summary>
public sealed class SetMaps : IDisposable
{
    public int Size { get; }
    /// <summary>Resolution of the set these maps were made for; Size is smaller for a preview.</summary>
    internal int Resolution;
    public GpuTexture Position { get; }   // RGBA32F world position, w = coverage (1 inside, 0.5 dilated, 0 empty)
    public GpuTexture Normal { get; }     // RGBA16F smooth vertex normal
    public GpuTexture Bake { get; }       // RG16F x = AO, y = curvature (0.5 flat)
    public GpuTexture Color { get; }      // RGBA16F linear base color
    public GpuTexture Material { get; }   // RGBA16F roughness, metallic, specular, ao
    public GpuTexture Height { get; }     // R32F -1..1
    public GpuTexture Emission { get; }   // RGBA16F linear
    public GpuTexture Specular { get; }   // RGBA16F linear specular color; 1x1 and unused in metallic projects
    public bool HasSpecular { get; }
    public GpuTexture FinalNormal { get; } // RGBA16F tangent-space normal (OpenGL, -1..1)
    public GpuTexture Nearest { get; }    // R32_UINT packed x|y<<16 of the nearest covered texel (export dilation)
    public GpuTexture Ids { get; }        // R32_UINT (part+1)<<24 | triangle, 0 = empty (fill tool)
    public GpuTexture Tangent { get; }    // RGBA16F tangent + bitangent sign (normal maps, triplanar)
    public GpuTexture BakedNormal { get; } // RGBA16F baked tangent normal (xyz) + baked height (w), flat without high poly
    public GpuTexture Thickness { get; }  // R16F baked thickness (1 = thick)
    public GpuTexture IdMap { get; }      // RGBA8 ID color, alpha = part index / 255
    public GpuTexture Coverage { get; }   // R16F 1 = covered texel, with mips (weights for the viewport map mips)
    public GpuTexture Bent { get; }       // RGBA16F baked bent normal (tangent space, -1..1)
    /// <summary>Mesh maps were baked into this instance (they start neutral, see <see cref="MaterialEngine.StartBake"/>).</summary>
    public bool Baked { get; internal set; }
    /// <summary>Model the UV raster (position, normal, ids) belongs to.</summary>
    internal string? StructKey;
    /// <summary>The bake was cancelled before it finished: the maps are partly filled.</summary>
    public bool BakeIncomplete { get; internal set; }
    internal long BakeStamp { get; set; }
    internal long CompositedSignature = -1;
    internal int ShaderStamp = -1;
    /// <summary>Set while painting: the pixels changed but no document version did yet.</summary>
    internal bool ForceComposite;
    /// <summary>Tiles painted since the last composite: only they are computed again.</summary>
    internal readonly HashSet<(int X, int Y)> DirtyTiles = [];
    /// <summary>Contrast factor applied to the curvature bake (1 = raw).</summary>
    public float CurvatureGain { get; internal set; } = 1;

    internal SetMaps(GpuDevice gpu, int size, string name, bool specular)
    {
        Size = size;
        HasSpecular = specular;
        Specular = new(gpu, Format.R16G16B16A16_Float, specular ? size : 1, name + " Specular", mips: specular);
        Position = new(gpu, Format.R32G32B32A32_Float, size, name + " Position");
        Normal = new(gpu, Format.R16G16B16A16_Float, size, name + " Normal");
        Bake = new(gpu, Format.R16G16_Float, size, name + " AO+Curvature", mips: true);
        Color = new(gpu, Format.R16G16B16A16_Float, size, name + " Color", mips: true);
        Material = new(gpu, Format.R16G16B16A16_Float, size, name + " Material", mips: true);
        Height = new(gpu, Format.R32_Float, size, name + " Height");
        Emission = new(gpu, Format.R16G16B16A16_Float, size, name + " Emission", mips: true);
        FinalNormal = new(gpu, Format.R16G16B16A16_Float, size, name + " Final Normal", mips: true);
        Coverage = new(gpu, Format.R16_Float, size, name + " Coverage", mips: true);
        Nearest = new(gpu, Format.R32_UInt, size, name + " Nearest");
        Ids = new(gpu, Format.R32_UInt, size, name + " Ids", ResourceFlags.AllowRenderTarget);
        Tangent = new(gpu, Format.R16G16B16A16_Float, size, name + " Tangent", ResourceFlags.AllowRenderTarget);
        BakedNormal = new(gpu, Format.R16G16B16A16_Float, size, name + " Baked Normal");
        Thickness = new(gpu, Format.R16_Float, size, name + " Thickness");
        IdMap = new(gpu, Format.R8G8B8A8_UNorm, size, name + " ID");
        Bent = new(gpu, Format.R16G16B16A16_Float, size, name + " Bent Normal");
    }

    public MaterialMaps Maps => new(Color.Srv, Material.Srv, FinalNormal.Srv, Emission.Srv, Height.Srv, Bake.Srv, Thickness.Srv, IdMap.Srv, Bent.Srv, BakedNormal.Srv, HasSpecular ? Specular.Srv : MaterialMaps.None);

    public void Dispose()
    {
        foreach (var t in new[] { Position, Normal, Bake, Color, Material, Height, Emission, FinalNormal, Nearest, Ids, Tangent, BakedNormal, Thickness, IdMap, Coverage, Bent, Specular }) t.Dispose();
    }
}

/// <summary>
/// Bakes mesh attributes (UV raster, dilation, ray traced AO and curvature) and composites layer stacks on the GPU.
/// Runs on the UI thread; work is submitted and waited for (compositing a 2K set with 20 layers takes a few ms).
/// </summary>
public sealed unsafe partial class MaterialEngine : IDisposable
{
    const uint NoTexture = uint.MaxValue;
    static readonly int MaxDepth = AppConfig.Limits.Layers.MaxDepth;
    readonly GpuDevice _gpu;
    readonly ShaderLibrary _shaders;
    readonly ILogger _log;
    readonly Dictionary<TextureSet, SetMaps> _sets = [];
    readonly Dictionary<int, GpuTexture[]> _maskPool = [];
    ID3D12RootSignature? _rs;
    ID3D12PipelineState? _raster, _dilate, _ray, _clear, _mask, _layer, _final, _gain, _jfaInit, _jfaStep, _pack, _paintLayer, _object, _objectPaint, _adjust, _pick, _dabs, _fill, _resample, _clearPaint, _bakeHigh, _anchor, _ground, _coverage, _mipDown, _denoise2, _denoise1;
    int _stamp = -1;
    GpuModel? _model;
    RayScene? _scene;

    public BakeSettings Bake { get; } = new();
    public GpuModel? Model => _model;

    public MaterialEngine(GpuDevice gpu, ShaderLibrary shaders, ILogger logger)
    {
        _gpu = gpu;
        _shaders = shaders;
        _log = logger;
    }

    // ---------- Model ----------

    /// <summary>Uploads the model and builds the ray tracing scene. All bakes become stale.</summary>
    public void SetModel(ModelData model)
    {
        if (_model?.Source == model) return;
        _gpu.Queue.Flush();
        CancelStroke();
        CancelBake();
        foreach (var e in _islands.Values) { _gpu.Bindless.Free(e.Srv); e.Buffer.Dispose(); }
        _islands.Clear();
        _scene?.Dispose(); _model?.Dispose();
        var sw = Stopwatch.StartNew();
        _model = new GpuModel(_gpu, model);
        _scene = _model.Parts.Count > 0 ? new RayScene(_gpu, _model) : null;
        _log.LogInformation("Model on GPU: {Parts} parts, {Tris} triangles, ray scene in {Ms:0} ms",
            _model.Parts.Count, model.Parts.Sum(p => p.Indices.Length / 3), sw.Elapsed.TotalMilliseconds);
        foreach (var o in UvOverlaps.Find(model).Where(o => o.Share > 0.01f))
            _log.LogWarning("UV overlap in '{Set}': {Share:P0} of the texels are used twice, mostly by '{A}' and '{B}'. Paint, masks and height of one part show up on the other.",
                o.Material, o.Share, o.PartA, o.PartB);
    }

    /// <summary>Maps of a set, created on demand, composited if the stack changed. Null without a model. Never bakes: see <see cref="StartBake"/>.</summary>
    public SetMaps? Update(TextureSet set, bool finishBake = false)
    {
        if (_model == null) return null;
        var maps = Ensure(set);
        if (IsBaking)
        {
            if (!finishBake) return maps; // the viewport shows the maps while they fill up
            FinishBake();
        }
        SyncPaintSizes(set, maps.Size);
        var signature = Signature(set);
        if (signature != maps.CompositedSignature || maps.ForceComposite)
        {
            Composite(set, maps);
            maps.CompositedSignature = signature;
            maps.ForceComposite = false;
            maps.DirtyTiles.Clear();
        }
        else if (maps.DirtyTiles.Count > 0)
        {
            Composite(set, maps, NeedsNeighbours(set, set.Stack) ? null : Regions(maps.Size, maps.DirtyTiles));
            maps.DirtyTiles.Clear();
        }
        return maps;
    }

    /// <summary>The set's maps with a current UV raster. New maps have neutral mesh maps until they are baked.</summary>
    SetMaps Ensure(TextureSet set)
    {
        BuildPipelines();
        var size = SizeOf(set);
        SetMaps? old = null;
        var specular = IsSpecular(set);
        if (!_sets.TryGetValue(set, out var maps) || maps.Size != size || maps.HasSpecular != specular)
        {
            if (maps != null) { _gpu.Queue.Flush(); CancelBake(); old = maps; }
            maps = _sets[set] = new SetMaps(_gpu, size, set.Name, specular) { Resolution = set.Resolution };
        }
        var model = maps.StructKey != StructKey();
        if (model || maps.ShaderStamp != _stamp)
        {
            RasterStep(set, maps);
            BuildNearest(maps);
            if (model) { ResetMeshMaps(maps); if (!CarryBake(old ?? (_full == set ? _parked : null), maps)) RestoreBake(set, maps); }
            maps.StructKey = StructKey();
            maps.ShaderStamp = _stamp;
            maps.CompositedSignature = -1;
        }
        if (old != null) { _gpu.Queue.Flush(); old.Dispose(); TrimScratch(); }
        return maps;
    }

    public SetMaps? Peek(TextureSet set) => _sets.GetValueOrDefault(set);

    /// <summary>Drops GPU maps of sets that are not shown (removed or orphaned) and scratch textures of sizes no set uses.</summary>
    public void Retain(IEnumerable<TextureSet> sets)
    {
        var keep = sets.ToHashSet();
        var drop = _sets.Keys.Where(s => !keep.Contains(s)).ToList();
        if (drop.Count == 0) return;
        _gpu.Queue.Flush();
        if (_baking.Any(b => drop.Contains(b.Set))) CancelBake();
        foreach (var s in drop) { _sets[s].Dispose(); _sets.Remove(s); }
        TrimScratch();
    }

    /// <summary>Frees mask pools, anchors and normal scratch textures of sizes no set has any more (after a resolution change).</summary>
    void TrimScratch()
    {
        var sizes = _sets.Values.Select(m => m.Size).ToHashSet();
        foreach (var size in _maskPool.Keys.Where(s => !sizes.Contains(s)).ToList()) { foreach (var t in _maskPool[size]) t.Dispose(); _maskPool.Remove(size); }
        TrimAdjust(sizes);
        foreach (var key in _anchors.Keys.Where(k => !sizes.Contains(k.Item1)).ToList()) { _anchors[key].Dispose(); _anchors.Remove(key); }
        foreach (var size in _normalScratch.Keys.Where(s => !sizes.Contains(s)).ToList()) { _normalScratch[size].Dispose(); _normalScratch.Remove(size); }
    }

    /// <summary>Changes whenever any node of the set's stack changes (versions only grow, undo included; ids tell replaced nodes apart).</summary>
    long Signature(TextureSet set)
    {
        long sig = set.Version * 31 + set.Stack.Version;
        var expanded = new HashSet<Layer>();
        void Add(Layer l)
        {
            sig = sig * 17 + l.Id.GetHashCode() + l.Version + l.Masks.Count + (l.IsAnchor ? 3 : 0);
            if (l is ObjectLayer ol)
                foreach (var o in ol.Objects) sig = sig * 19 + o.Id.GetHashCode() + o.Version;
            foreach (var m in l.Masks)
            {
                sig = sig * 13 + m.Id.GetHashCode() + m.Version;
                if (m.Breakup is { } b) sig = sig * 11 + b.Id.GetHashCode() + b.Version;
                if (m.LinkOf != null && MaskLinks.Source(m) is var original && original != m)
                    sig = sig * 23 + original.Version + (original.Breakup?.Version ?? 0);
            }
            // The whole source tree counts: a change anywhere in it changes what the instance shows.
            if (l is InstanceLayer inst && FindLayer(set, inst.SourceId) is { } src && expanded.Add(src)) { Add(src); expanded.Remove(src); }
            if (l is GroupLayer g) Walk(g);
        }
        void Walk(ILayerContainer c)
        {
            foreach (var l in c.Layers) Add(l);
            sig = sig * 7 + c.Layers.Count;
        }
        Walk(set.Stack);
        return sig;
    }

    // ---------- Pipelines ----------

    void BuildPipelines()
    {
        var bakeVs = _shaders.Get("bake.hlsl", "VSRaster", DxcShaderStage.Vertex);
        var bakePs = _shaders.Get("bake.hlsl", "PSRaster", DxcShaderStage.Pixel);
        var cs = new[] { ("bake.hlsl", "CSDilate"), ("bake.hlsl", "CSRayBake"), ("composite.hlsl", "CSClear"), ("composite.hlsl", "CSMaskOp"), ("composite.hlsl", "CSPreviewPlane"), ("composite.hlsl", "CSLayerFill"), ("composite.hlsl", "CSFinalize"), ("bake.hlsl", "CSCurvatureGain"), ("export.hlsl", "CSJfaInit"), ("export.hlsl", "CSJfaStep"), ("export.hlsl", "CSPack"), ("composite.hlsl", "CSLayerPaint"), ("objects.hlsl", "CSObject"), ("objects.hlsl", "CSObjectPaint"), ("adjust.hlsl", "CSAdjust"), ("paint.hlsl", "CSPick"), ("paint.hlsl", "CSDabs"), ("paint.hlsl", "CSFill"), ("paint.hlsl", "CSResample"), ("paint.hlsl", "CSClearPaint"), ("bake_high.hlsl", "CSBakeHigh"), ("composite.hlsl", "CSAnchor"), ("ground.hlsl", "CSGroundShadow"), ("mips.hlsl", "CSCoverage"), ("mips.hlsl", "CSMipDown"), ("bake.hlsl", "CSDenoise2"), ("bake.hlsl", "CSDenoise1") }
            .Select(e => _shaders.Get(e.Item1, e.Item2, DxcShaderStage.Compute)).ToArray();
        var stamp = bakeVs.Version + bakePs.Version + cs.Sum(c => c.Version) + MaskShaderReloads();
        if (stamp == _stamp) return;
        _gpu.Queue.Flush();
        foreach (var p in AllPipelines) p?.Dispose();
        _rs?.Dispose();
        _rs = _gpu.Device.CreateRootSignature(0, bakeVs.Bytecode.AsSpan());
        _raster = RasterPso(bakeVs.Bytecode, bakePs.Bytecode);
        ID3D12PipelineState C(ShaderProgram p) => _gpu.Device.CreateComputePipelineState<ID3D12PipelineState>(new ComputePipelineStateDescription { RootSignature = _rs, ComputeShader = p.Bytecode });
        _dilate = C(cs[0]); _ray = C(cs[1]); _clear = C(cs[2]); _mask = C(cs[3]); _previewPlane = C(cs[4]); _layer = C(cs[5]); _final = C(cs[6]); _gain = C(cs[7]); _jfaInit = C(cs[8]); _jfaStep = C(cs[9]); _pack = C(cs[10]);
        _paintLayer = C(cs[11]); _object = C(cs[12]); _objectPaint = C(cs[13]); _adjust = C(cs[14]); _pick = C(cs[15]); _dabs = C(cs[16]); _fill = C(cs[17]); _resample = C(cs[18]); _clearPaint = C(cs[19]); _bakeHigh = C(cs[20]); _anchor = C(cs[21]); _ground = C(cs[22]); _coverage = C(cs[23]); _mipDown = C(cs[24]); _denoise2 = C(cs[25]); _denoise1 = C(cs[26]); _groundInfo = null;
        _stamp = stamp;
    }

    /// <summary>Blending fully off (BlendDescription.Opaque enables One/Zero blending, which integer targets reject).</summary>
    static BlendDescription NoBlend()
    {
        var b = new BlendDescription { AlphaToCoverageEnable = false, IndependentBlendEnable = false };
        b.RenderTarget[0] = new RenderTargetBlendDescription { BlendEnable = false, LogicOpEnable = false, RenderTargetWriteMask = ColorWriteEnable.All };
        return b;
    }

    /// <summary>Messages of the D3D12 debug layer (only with SPAINTER_GPU_DEBUG=1).</summary>
    string DebugMessages()
    {
        using var q = _gpu.Device.QueryInterfaceOrNull<Vortice.Direct3D12.Debug.ID3D12InfoQueue>();
        if (q == null) return "(debug layer off)";
        var sb = new System.Text.StringBuilder();
        for (ulong i = 0; i < q.NumStoredMessages; i++) sb.AppendLine(q.GetMessage(i).Description);
        q.ClearStoredMessages();
        return sb.ToString();
    }

    ID3D12PipelineState?[] AllPipelines => [_raster, _dilate, _ray, _clear, _mask, _previewPlane, _layer, _final, _gain, _jfaInit, _jfaStep, _pack, _paintLayer, _object, _objectPaint, _adjust, _pick, _dabs, _fill, _resample, _clearPaint, _bakeHigh, _anchor, _ground, _coverage, _mipDown, _denoise2, _denoise1];

    ID3D12PipelineState RasterPso(byte[] vs, byte[] ps)
    {
        // Conservative rasterization keeps thin UV triangles from dropping texels (falls back if unsupported).
        foreach (var conservative in new[] { true, false })
        {
            try
            {
                return _gpu.Device.CreateGraphicsPipelineState<ID3D12PipelineState>(new GraphicsPipelineStateDescription
                {
                    RootSignature = _rs, VertexShader = vs, PixelShader = ps, SampleMask = uint.MaxValue,
                    RasterizerState = new RasterizerDescription(CullMode.None, FillMode.Solid)
                    { ConservativeRaster = conservative ? ConservativeRasterizationMode.On : ConservativeRasterizationMode.Off },
                    BlendState = NoBlend(), DepthStencilState = DepthStencilDescription.None,
                    PrimitiveTopologyType = PrimitiveTopologyType.Triangle,
                    RenderTargetFormats = [Format.R32G32B32A32_Float, Format.R16G16B16A16_Float, Format.R32_UInt, Format.R16G16B16A16_Float],
                    SampleDescription = new SampleDescription(1, 0),
                });
            }
            catch (Exception) when (conservative) { _log.LogWarning("Conservative rasterization not available, UV bake without it: {Debug}", DebugMessages()); }
            catch (Exception) { _log.LogError("UV raster pipeline failed: {Debug}", DebugMessages()); throw; }
        }
        throw new InvalidOperationException("unreachable");
    }

    // ---------- Bakes ----------

    /// <summary>UV raster of position, normal, tangent and triangle ids, then dilation of the border texels.</summary>
    void RasterStep(TextureSet set, SetMaps maps)
    {
        var size = maps.Size;
        var rtvHeap = _gpu.Rtv;
        using var rasterPos = _gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None,
            ResourceDescription.Texture2D(Format.R32G32B32A32_Float, (uint)size, (uint)size, 1, 1, flags: ResourceFlags.AllowRenderTarget), ResourceStates.RenderTarget,
            new ClearValue(Format.R32G32B32A32_Float, new Color4(0, 0, 0, 0)));
        using var rasterNrm = _gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None,
            ResourceDescription.Texture2D(Format.R16G16B16A16_Float, (uint)size, (uint)size, 1, 1, flags: ResourceFlags.AllowRenderTarget), ResourceStates.RenderTarget,
            new ClearValue(Format.R16G16B16A16_Float, new Color4(0, 0, 0, 0)));
        var rtv0 = rtvHeap.Allocate(); var rtv1 = rtvHeap.Allocate(); var rtv2 = rtvHeap.Allocate(); var rtv3 = rtvHeap.Allocate();
        _gpu.Device.CreateRenderTargetView(maps.Tangent.Resource, null, rtv3);
        _gpu.Device.CreateRenderTargetView(rasterPos, null, rtv0);
        _gpu.Device.CreateRenderTargetView(rasterNrm, null, rtv1);
        _gpu.Device.CreateRenderTargetView(maps.Ids.Resource, null, rtv2);
        var srcPos = _gpu.Bindless.CreateSrv(rasterPos);
        var srcNrm = _gpu.Bindless.CreateSrv(rasterNrm);
        try
        {
            Upload.OneShot(_gpu, list =>
            {
                list.SetGraphicsRootSignature(_rs);
                Bind(list);
                list.ClearRenderTargetView(rtv0, new Color4(0, 0, 0, 0));
                list.ClearRenderTargetView(rtv1, new Color4(0, 0, 0, 0));
                maps.Ids.To(list, ResourceStates.RenderTarget);
                list.ClearRenderTargetView(rtv2, new Color4(0, 0, 0, 0));
                maps.Tangent.To(list, ResourceStates.RenderTarget);
                list.ClearRenderTargetView(rtv3, new Color4(0, 0, 0, 0));
                list.OMSetRenderTargets([rtv0, rtv1, rtv2, rtv3]);
                list.RSSetViewport(new Viewport(0, 0, size, size));
                list.RSSetScissorRect(new RectI(0, 0, size, size));
                list.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                list.SetPipelineState(_raster);
                var k = stackalloc uint[4];
                for (var pi = 0; pi < _model!.Parts.Count; pi++)
                    foreach (var sub in _model.Parts[pi].Source.SubmeshesOrAll.Where(s => s.Material.Equals(set.Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        var part = _model.Parts[pi];
                        k[0] = part.VertexSrv; k[1] = (uint)pi; k[2] = (uint)(sub.IndexStart / 3);
                        list.SetGraphicsRoot32BitConstants(0, 4, k, 0);
                        list.IASetIndexBuffer(part.IndexView);
                        list.DrawIndexedInstanced((uint)sub.IndexCount, 1, (uint)sub.IndexStart, 0, 0);
                    }
                list.ResourceBarrierTransition(rasterPos, ResourceStates.RenderTarget, ResourceStates.AllShaderResource);
                list.ResourceBarrierTransition(rasterNrm, ResourceStates.RenderTarget, ResourceStates.AllShaderResource);
                maps.Ids.ToSrv(list);
                maps.Tangent.ToSrv(list);
                maps.Position.ToUav(list); maps.Normal.ToUav(list);
                list.SetPipelineState(_dilate);
                var radius = Math.Max(4, size / 128);
                Dispatch(list, size, srcPos, srcNrm, maps.Position.Uav, maps.Normal.Uav, (uint)size, (uint)radius);
                maps.Position.ToSrv(list); maps.Normal.ToSrv(list);
            });
        }
        finally
        {
            _gpu.Bindless.Free(srcPos); _gpu.Bindless.Free(srcNrm);
            rtvHeap.Free(rtv0); rtvHeap.Free(rtv1); rtvHeap.Free(rtv2); rtvHeap.Free(rtv3);
        }
    }

    /// <summary>Rows per dispatch: small enough for the TDR limit and a moving progress bar.</summary>
    int BandRows(MeshMap map, int size) => map is MeshMap.AmbientOcclusion or MeshMap.BentNormal or MeshMap.Thickness
        ? Math.Max(32, AppConfig.Limits.Engine.AoBandPixels / size / Math.Max(1, Bake.AoSamples / 16))
        : Math.Max(64, AppConfig.Limits.Engine.BakeBandPixels / size);

    /// <summary>One mesh map for a band of rows.</summary>
    void RayBandStep(SetMaps maps, RayScene scene, bool high, MeshMap map, int start, int rows)
    {
        var (bmin, bmax) = _model!.Source.Bounds();
        var diag = Math.Max((bmax - bmin).Length(), 1e-4f);
        MeshMapDispatch(maps, (uint)map, scene.TlasSrv, scene.TableSrv, high, diag, start, rows);
    }

    /// <summary>Writes the neutral value of every mesh map (white AO, flat normal and curvature).</summary>
    void ResetMeshMaps(SetMaps maps)
    {
        MeshMapDispatch(maps, 7, 0, 0, false, 1, 0, maps.Size);
        maps.Baked = false;
        maps.BakeIncomplete = false;
        maps.CurvatureGain = 1;
    }

    void MeshMapDispatch(SetMaps maps, uint mode, uint tlas, uint table, bool high, float diag, int start, int rows)
    {
        var size = maps.Size;
        var flags = (Bake.AoUniform ? 1u : 0u) | (Bake.IgnoreBackfaces ? 2u : 0u);
        Upload.OneShot(_gpu, list =>
        {
            Bind(list);
            foreach (var t in new[] { maps.BakedNormal, maps.Bake, maps.Thickness, maps.IdMap, maps.Bent }) t.ToUav(list);
            list.SetPipelineState(_bakeHigh);
            var k = stackalloc uint[24];
            var f = (float*)k;
            k[0] = maps.Position.Srv; k[1] = maps.Normal.Srv; k[2] = maps.Tangent.Srv; k[3] = tlas;
            k[4] = table; k[5] = maps.BakedNormal.Uav; k[6] = maps.Bake.Uav; k[7] = maps.Thickness.Uav;
            k[8] = maps.IdMap.Uav; k[9] = (uint)size; k[10] = (uint)start; k[11] = (uint)rows;
            f[12] = high ? diag * HighPoly!.Front : diag * 1e-3f; f[13] = high ? diag * HighPoly!.Rear : diag * 1e-3f;
            f[14] = diag * Bake.AoDistance; k[15] = (uint)Bake.AoSamples; f[16] = diag * Bake.CurvatureRadius; f[17] = diag * Bake.AoBias; k[18] = 1234; k[19] = high ? 0u : 1u;
            k[20] = maps.Bent.Uav; k[21] = flags; k[22] = mode; k[23] = 0;
            list.SetComputeRoot32BitConstants(0, 24, k, 0);
            list.Dispatch((uint)(size + 7) / 8, (k[11] + 7) / 8, 1);
            foreach (var t in new[] { maps.BakedNormal, maps.Bake, maps.Thickness, maps.IdMap, maps.Bent }) t.ToSrv(list);
        });
    }

    /// <summary>Bilateral blur of AO+curvature or thickness (Smooth passes). It stops at UV island borders because it weighs by world distance.</summary>
    void Denoise(SetMaps maps, bool thickness)
    {
        if (Bake.Smooth <= 0) return;
        var size = maps.Size;
        var target = thickness ? maps.Thickness : maps.Bake;
        var pso = thickness ? _denoise1 : _denoise2;
        using var temp = new GpuTexture(_gpu, thickness ? Format.R16_Float : Format.R16G16_Float, size, "Denoise");
        var (bmin, bmax) = _model!.Source.Bounds();
        var diag = Math.Max((bmax - bmin).Length(), 1e-4f);
        var sigma = BitConverter.SingleToUInt32Bits(diag * 0.003f);
        Upload.OneShot(_gpu, list =>
        {
            Bind(list);
            void Blur(GpuTexture from, GpuTexture to)
            {
                from.ToSrv(list); to.ToUav(list);
                list.SetPipelineState(pso);
                Dispatch(list, size, maps.Position.Srv, from.Srv, to.Uav, (uint)size, sigma, 0, 0, 0);
            }
            for (var i = 0; i < Bake.Smooth; i++) { Blur(target, temp); Blur(temp, target); }
            target.ToSrv(list);
        });
    }

    /// <summary>Jump flood: for every texel the nearest really covered texel. Export reads through it, which dilates without limit.</summary>
    void BuildNearest(SetMaps maps)
    {
        var size = maps.Size;
        using var temp = new GpuTexture(_gpu, Format.R32_UInt, size, "JFA temp");
        Upload.OneShot(_gpu, list =>
        {
            Bind(list);
            var a = maps.Nearest; var b = temp;
            var steps = new List<int>();
            for (var step = size / 2; step >= 1; step /= 2) steps.Add(step);
            steps.Add(1);
            // Seeds go into the texture that is not the final one, so the last step lands in maps.Nearest.
            var (src, dst) = steps.Count % 2 == 0 ? (a, b) : (b, a);
            src.ToUav(list);
            list.SetPipelineState(_jfaInit);
            Dispatch(list, size, maps.Position.Srv, 0, src.Uav, (uint)size, 0, 0, 0, 0);
            list.SetPipelineState(_jfaStep);
            foreach (var step in steps)
            {
                src.ToSrv(list); dst.ToUav(list);
                Dispatch(list, size, 0, src.Srv, dst.Uav, (uint)size, (uint)step, 0, 0, 0);
                (src, dst) = (dst, src);
            }
            src.ToSrv(list); dst.ToSrv(list);
        });
    }

    /// <summary>Packs four source channels into an 8- or 16-bit RGBA map and reads it back (row 0 = top = V 1).</summary>
    public byte[] Pack(TextureSet set, ExportChannels sources, bool srgb, bool directXNormal, bool sixteenBit)
    {
        var maps = Update(set, true) ?? throw new InvalidOperationException("No model loaded.");
        var format = sixteenBit ? Format.R16G16B16A16_UNorm : Format.R8G8B8A8_UNorm;
        using var target = new GpuTexture(_gpu, format, maps.Size, "Export pack");
        Upload.OneShot(_gpu, list =>
        {
            Bind(list);
            target.ToUav(list);
            list.SetPipelineState(_pack);
            Dispatch(list, maps.Size, maps.Color.Srv, maps.Material.Srv, maps.Height.Srv, maps.Emission.Srv, maps.FinalNormal.Srv, maps.Bake.Srv, maps.Nearest.Srv,
                target.Uav, (uint)maps.Size, sources.Packed, (srgb ? 1u : 0) | (directXNormal ? 2u : 0), maps.Thickness.Srv, maps.IdMap.Srv, maps.HasSpecular ? maps.Specular.Srv : NoTexture, 0, 0);
            target.ToSrv(list);
        });
        return Readback.Texture(_gpu, target, sixteenBit ? 8 : 4);
    }

    /// <summary>
    /// The raw curvature of smooth meshes sits close to 0.5. Read the bake back, take the 97th percentile of the deviation
    /// and stretch it to the full range, so masks react the same on low-poly and high-poly models.
    /// </summary>
    void NormalizeCurvature(SetMaps maps)
    {
        var size = maps.Size;
        var data = Readback.Texture(_gpu, maps.Bake, 4);
        var deviations = new List<float>(size * size / 4);
        var halves = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Half>(data);
        for (var i = 0; i + 1 < halves.Length; i += 2)
        {
            var c = (float)halves[i + 1];
            if (c != 0.5f) deviations.Add(MathF.Abs(c - 0.5f));
        }
        if (deviations.Count < 16) return;
        deviations.Sort();
        var p97 = deviations[(int)(deviations.Count * 0.97)];
        var gain = Bake.CurvatureGain > 0 ? Bake.CurvatureGain : Math.Clamp(0.45f / Math.Max(p97, 1e-4f), 1f, 12f);
        maps.CurvatureGain = gain;
        Upload.OneShot(_gpu, list =>
        {
            Bind(list);
            maps.Bake.ToUav(list);
            list.SetPipelineState(_gain);
            var k = new uint[12];
            k[3] = maps.Bake.Uav; k[4] = (uint)size; k[7] = BitConverter.SingleToUInt32Bits(gain);
            Dispatch(list, size, k);
            maps.Bake.ToSrv(list);
        });
    }

    void Dispatch(ID3D12GraphicsCommandList4 list, int size, params uint[] constants)
    {
        fixed (uint* k = constants) list.SetComputeRoot32BitConstants(0, (uint)constants.Length, k, 0);
        Groups(list, size);
    }

    // ---------- Compositing ----------

    GpuTexture[] Masks(int size)
    {
        if (_maskPool.TryGetValue(size, out var pool)) return pool;
        pool = Enumerable.Range(0, MaxDepth + 2).Select(i => new GpuTexture(_gpu, Format.R16_Float, size, $"Mask {i} @{size}")).ToArray();
        return _maskPool[size] = pool;
    }
    /// <summary>Normal channel before height detail: only needed while compositing, so all sets of a size share it.</summary>
    GpuTexture NormalScratch(int size) => _normalScratch.TryGetValue(size, out var t) ? t : _normalScratch[size] = new GpuTexture(_gpu, Format.R16G16B16A16_Float, size, $"Normal Channel @{size}");
    readonly Dictionary<int, GpuTexture> _normalScratch = [];

    sealed class Pass(MaterialEngine e, ID3D12GraphicsCommandList4 list, SetMaps maps, Vector3 bmin, Vector3 bsize)
    {
        public readonly ID3D12GraphicsCommandList4 List = list;
        public readonly SetMaps Maps = maps;
        /// <summary>Target of the specular color, NoTexture in metallic projects.</summary>
        public uint SpecularUav => Maps.HasSpecular ? Maps.Specular.Uav : NoTexture;
        public readonly GpuTexture[] Pool = e.Masks(maps.Size);
        public readonly GpuTexture NormalDetail = e.NormalScratch(maps.Size);
        public float InvExtent => Space.InvExtent;
        public Vector3 BMin => Space.BMin;
        public int Layers, MaskOps;
        public readonly MaskSpace Space = new(maps.Position.Srv, maps.Normal.Srv, maps.Bake.Srv, maps.Thickness.Srv, maps.IdMap.Srv, maps.Size, bmin,
            1f / Math.Max(bsize.Length(), 1e-4f), new(1f / Math.Max(bsize.X, 1e-4f), 1f / Math.Max(bsize.Y, 1e-4f), 1f / Math.Max(bsize.Z, 1e-4f)));
        /// <summary>Anchor snapshots so far, oldest first.</summary>
        public readonly List<GpuTexture> Anchors = [];
        /// <summary>Groups being drawn right now.</summary>
        public readonly HashSet<GroupLayer> Expanding = [];
        public required TextureSet Set;
    }

    void Composite(TextureSet set, SetMaps maps, List<Region>? regions = null)
    {
        (_regions, _regionSize) = (regions, maps.Size);
        var sw = Stopwatch.StartNew();
        var (bmin, bmax) = _model!.Source.Bounds();
        Pass? pass = null;
        Upload.OneShot(_gpu, list =>
        {
            pass = new Pass(this, list, maps, bmin, bmax - bmin) { Set = set };
            Bind(list);
            foreach (var t in new[] { maps.Color, maps.Material, maps.Height, maps.Emission, pass.NormalDetail, maps.Specular }) t.ToUav(list);
            list.SetPipelineState(_clear);
            Dispatch(list, maps.Size, maps.Color.Uav, maps.Material.Uav, maps.Height.Uav, maps.Emission.Uav, (uint)maps.Size, pass.NormalDetail.Uav, pass.SpecularUav, 0);
            _fillSlot = 0;
            _objectSlot = _pointSlot = 0;
            _sharedSlot = 0;
            list.ResourceBarrierUnorderedAccessView(null!);
            Stack(pass, set.Stack, null, 0);
            maps.Height.ToSrv(list); pass.NormalDetail.ToSrv(list); maps.FinalNormal.ToUav(list);
            list.SetPipelineState(_final);
            var fd = new uint[8];
            fd[0] = maps.Position.Srv; fd[1] = maps.Height.Srv; fd[2] = maps.FinalNormal.Uav; fd[3] = (uint)maps.Size;
            fd[4] = BitConverter.SingleToUInt32Bits(Bake.HeightDepth / pass.InvExtent);
            fd[5] = pass.NormalDetail.Srv;
            fd[6] = maps.BakedNormal.Srv;
            Dispatch(list, maps.Size, fd);
            GenerateMips(list, maps);
            foreach (var t in new[] { maps.Color, maps.Material, maps.Emission, maps.FinalNormal, maps.Bake, maps.Specular }) t.ToSrv(list);
        });
        _regions = null;
        _log.LogDebug("Composited {Set}: {Layers} layers, {Masks} mask ops in {Ms:0.0} ms ({Area})", set.Name, pass!.Layers, pass.MaskOps, sw.Elapsed.TotalMilliseconds, regions == null ? "whole map" : "painted area");
    }

    /// <summary>
    /// Mip chains of the maps the viewport samples (anisotropic filtering needs them). Weighted by UV coverage so
    /// empty texels around islands do not bleed into the smaller levels. Normals are renormalized.
    /// </summary>
    void GenerateMips(ID3D12GraphicsCommandList4 list, SetMaps maps)
    {
        GpuTexture[] chain = [maps.Coverage, maps.Color, maps.Material, maps.Emission, maps.FinalNormal, maps.Bake, .. maps.HasSpecular ? new[] { maps.Specular } : []];
        foreach (var t in chain) t.ToUav(list);
        maps.Position.ToSrv(list);
        list.SetPipelineState(_coverage);
        Dispatch(list, maps.Size, maps.Position.Srv, maps.Coverage.Uav, (uint)maps.Size, 0, 0, 0, 0, 0);
        list.SetPipelineState(_mipDown);
        for (var level = 1; level < maps.Coverage.MipLevels; level++)
        {
            list.ResourceBarrierUnorderedAccessView(null!);
            var size = (uint)Math.Max(1, maps.Size >> level);
            foreach (var t in chain)
            {
                var weights = t == maps.Coverage ? NoTexture : maps.Coverage.MipUav(level - 1);
                var normalize = t == maps.FinalNormal ? 1u : 0u;
                Dispatch(list, (int)size, t.MipUav(level - 1), t.MipUav(level), weights, size, normalize, 0, 0, 0);
            }
        }
        list.ResourceBarrierUnorderedAccessView(null!);
        maps.Coverage.ToSrv(list);
    }

    void Stack(Pass p, ILayerContainer container, GpuTexture? parent, int depth)
    {
        foreach (var layer in container.Layers)
        {
            if (!layer.Visible || layer.Opacity <= 0) { if (layer.IsAnchor) Snapshot(p); continue; }
            StackLayer(p, layer, parent, depth);
            if (layer.IsAnchor) Snapshot(p);
        }
    }

    /// <summary>Copies height and color brightness of the stack so far (anchor point).</summary>
    void Snapshot(Pass p)
    {
        var key = (p.Maps.Size, p.Anchors.Count);
        if (!_anchors.TryGetValue(key, out var tex)) _anchors[key] = tex = new GpuTexture(_gpu, Format.R16G16_Float, p.Maps.Size, $"Anchor {p.Anchors.Count}");
        tex.ToUav(p.List);
        p.List.SetPipelineState(_anchor);
        var k = stackalloc uint[] { p.Maps.Color.Uav, p.Maps.Height.Uav, tex.Uav, (uint)p.Maps.Size };
        p.List.SetComputeRoot32BitConstants(0, 4, k, 0);
        Groups(p.List, p.Maps.Size);
        tex.ToSrv(p.List);
        p.Anchors.Add(tex);
    }

    readonly Dictionary<(int, int), GpuTexture> _anchors = [];

    /// <summary>A layer anywhere in the project (instance sources).</summary>
    /// <summary>The node belongs to a project that follows the specular workflow.</summary>
    static bool IsSpecular(SPainter.Core.Document.Node? node)
    {
        while (node != null && node is not Project) node = node.Parent;
        return node is Project { Workflow: MaterialWorkflow.Specular };
    }
    static Layer? FindLayer(TextureSet context, EntityId id) => context.Parent is Project project ? Instances.Find(project, id) : null;

    void StackLayer(Pass p, Layer layer, GpuTexture? parent, int depth)
    {
        // Instances draw their source's content with their own mask, opacity and blend.
        var content = layer is InstanceLayer inst ? FindLayer(p.Set, inst.SourceId) : layer;
        switch (content)
        {
            // p.Expanding stops an instance that ends up inside its own source.
            case GroupLayer g when depth < MaxDepth - 1 && p.Expanding.Add(g):
            {
                // Group mask = own effects x opacity x parent, then children blend through it (pass-through).
                var groupMask = parent;
                if (layer.Masks.Any(m => m.Visible) || layer.Opacity < 1)
                {
                    groupMask = p.Pool[depth + 1];
                    BuildMask(p, layer, groupMask, parent);
                    if (layer.Opacity < 1) MaskOp(p.List, p.Space, groupMask, 31, NoTexture, layer.Opacity);
                    groupMask.ToSrv(p.List);
                }
                Stack(p, g, groupMask, depth + 1);
                p.Expanding.Remove(g);
                break;
            }
            case FillLayer or PaintLayer or ObjectLayer or AdjustLayer:
            {
                var mask = parent;
                if (layer.Masks.Any(m => m.Visible))
                {
                    mask = p.Pool[0];
                    BuildMask(p, layer, mask, parent);
                    mask.ToSrv(p.List);
                }
                if (content is FillLayer fill) FillOp(p, fill, mask, layer.Opacity, layer.Blend);
                else if (content is AdjustLayer adjust) AdjustOp(p, adjust, mask, layer.Opacity);
                else if (content is ObjectLayer objects) ObjectOp(p, objects, mask, layer.Opacity, layer.Blend);
                else PaintOp(p, (PaintLayer)content, mask, layer.Opacity, layer.Blend);
                break;
            }
        }
    }

    void BuildMask(Pass p, Layer layer, GpuTexture dst, GpuTexture? parent)
    {
        var effects = layer.Masks.Where(m => m.Visible).ToList();
        dst.ToUav(p.List);
        InitMask(p.List, p.Space, dst, effects.Count == 0 ? 1f : 0f);
        for (var i = 0; i < effects.Count; i++)
        {
            var m = effects[i];
            var own = m;
            m = MaskLinks.Source(own); // a link shows the settings and pixels of its original
            // A paint mask reads its own texture (none yet = black).
            var tex = m.Type.TypeId == "sp.mask.paint" && _paint.TryGetValue(m.Id, out var pt) && pt.Size == p.Maps.Size ? pt.Textures[0] : null;
            tex?.ToSrv(p.List);
            var srv = m.Type.TypeId switch
            {
                "sp.mask.anchor" => AnchorSrv(p, m.Parameters.Get<int>("anchor")),
                "sp.mask.texture" => ImageSrv(m.Parameters.Get<string>("image")),
                _ => tex?.Srv ?? NoTexture,
            };
            // The first effect is the generator of the layer: it defines the mask, whatever its blend mode says.
            var breakup = m.Breakup;
            var breakupSrv = breakup?.Type.Category == MaskCategory.Images ? ImageSrv(breakup.Parameters.Get<string>("image")) : NoTexture;
            EffectOp(p.List, p.Space, dst, p.Pool[^1], m.Type, m.Parameters, i == 0 ? MaskBlend.Replace : own.Blend, own.Opacity, srv, breakup, breakupSrv);
            p.MaskOps++;
        }
        if (parent != null) { parent.ToSrv(p.List); MaskOp(p.List, p.Space, dst, 30, parent.Srv); }
    }

    static uint AnchorSrv(Pass p, int index) => index < p.Anchors.Count ? p.Anchors[p.Anchors.Count - 1 - index].Srv : NoTexture;

    void FillOp(Pass p, FillLayer l, GpuTexture? mask, float opacity, BlendMode blend)
    {
        var v = l.Parameters;
        uint channels = 0;
        if (v.Get<bool>("useColor")) channels |= 1;
        if (v.Get<bool>("useRoughness")) channels |= 2;
        if (!p.Maps.HasSpecular && v.Get<bool>("useMetallic")) channels |= 4;
        if (v.Get<bool>("useSpecular")) channels |= 8;
        if (v.Get<bool>("useAo")) channels |= 16;
        if (v.Get<bool>("useHeight")) channels |= 32;
        if (v.Get<bool>("useEmission")) channels |= 64;
        if (v.Get<bool>("useNormal")) channels |= 128;
        if (v.Get<bool>("useOpacity")) channels |= 256;
        var c = v.GetColor("baseColor"); var e = v.GetColor("emission");
        var slot = WriteFillExtra(v);
        var k = stackalloc uint[32];
        var f = (float*)k;
        k[0] = p.Maps.Color.Uav; k[1] = p.Maps.Material.Uav; k[2] = p.Maps.Height.Uav; k[3] = p.Maps.Emission.Uav;
        k[4] = mask?.Srv ?? NoTexture; k[5] = (uint)p.Maps.Size; k[6] = (uint)blend; k[7] = channels;
        f[8] = c.R; f[9] = c.G; f[10] = c.B; f[11] = opacity;
        f[12] = v.GetFloat("roughness"); f[13] = v.GetFloat("metallic"); f[14] = v.GetFloat("specular"); f[15] = v.GetFloat("ao");
        f[16] = v.GetFloat("height"); f[17] = e.R; f[18] = e.G; f[19] = e.B;
        k[20] = _fillExtraSrv; k[21] = (uint)slot; k[22] = p.Maps.Position.Srv; k[23] = p.Maps.Normal.Srv;
        k[24] = p.Maps.Tangent.Srv; k[25] = p.NormalDetail.Uav; f[26] = p.InvExtent; k[27] = p.SpecularUav;
        f[28] = p.BMin.X; f[29] = p.BMin.Y; f[30] = p.BMin.Z;
        p.List.SetPipelineState(_layer);
        p.List.SetComputeRoot32BitConstants(0, 32, k, 0);
        Groups(p.List, p.Maps.Size);
        p.List.ResourceBarrierUnorderedAccessView(null!);
        p.Layers++;
    }

    void PaintOp(Pass p, PaintLayer l, GpuTexture? mask, float opacity, BlendMode blend)
    {
        if (!_paint.TryGetValue(l.Id, out var paint)) return; // nothing painted yet
        if (paint.Size != p.Maps.Size)
        {
            // Painting of another texture set (instance) is left alone, resizing it here would damage it.
            if (Project.SetOf(l) != p.Set) return;
            paint = EnsurePaint(l, p.Maps.Size, p.List);
        }
        foreach (var t in paint.Textures) t.ToSrv(p.List);
        var v = l.Parameters;
        uint channels = 0;
        if (v.Get<bool>("useColor")) channels |= 1;
        if (v.Get<bool>("useRoughness")) channels |= 2;
        if (v.Get<bool>(p.Maps.HasSpecular ? "useSpecular" : "useMetallic")) channels |= 4;
        if (v.Get<bool>("useHeight")) channels |= 8;
        if (v.Get<bool>("useEmission")) channels |= 16;
        if (v.Get<bool>("useOpacity")) channels |= 32;
        var k = stackalloc uint[20];
        k[0] = p.Maps.Color.Uav; k[1] = p.Maps.Material.Uav; k[2] = p.Maps.Height.Uav; k[3] = p.Maps.Emission.Uav;
        k[4] = mask?.Srv ?? NoTexture; k[5] = (uint)p.Maps.Size; k[6] = (uint)blend; k[7] = channels;
        k[8] = paint.Textures[0].Srv; k[9] = paint.Textures[1].Srv; k[10] = paint.Textures[2].Srv; k[11] = paint.Textures[3].Srv;
        ((float*)k)[12] = opacity;
        // Applied decals keep their normal map in a fifth texture.
        k[13] = paint.Textures.Length > 4 ? paint.Textures[4].Srv : NoTexture; k[14] = p.NormalDetail.Uav; k[15] = paint.Textures.Length > 5 ? paint.Textures[5].Srv : NoTexture;
        k[16] = p.SpecularUav;
        p.List.SetPipelineState(_paintLayer);
        p.List.SetComputeRoot32BitConstants(0, 20, k, 0);
        Groups(p.List, p.Maps.Size);
        p.List.ResourceBarrierUnorderedAccessView(null!);
        p.Layers++;
    }

    public void Dispose()
    {
        _gpu.Queue.Flush();
        DisposePaint();
        DisposeImages();
        DisposeObjects();
        TrimAdjust(null);
        DisposeHighPoly();
        foreach (var m in _sets.Values) m.Dispose();
        foreach (var pool in _maskPool.Values) foreach (var t in pool) t.Dispose();
        foreach (var t in _anchors.Values) t.Dispose();
        foreach (var t in _normalScratch.Values) t.Dispose();
        DisposeMasks();
        _groundTex?.Dispose();
        _scene?.Dispose(); _model?.Dispose();
        foreach (var p in AllPipelines) p?.Dispose();
        _rs?.Dispose();
    }
}

/// <summary>What feeds the R, G, B and A channels of an exported map.</summary>
public enum ExportSource : byte
{
    Zero = 0, One = 1, BaseColorR = 2, BaseColorG = 3, BaseColorB = 4, Opacity = 5, Roughness = 6, Smoothness = 7, Metallic = 8,
    Specular = 9, AmbientOcclusion = 10, Height = 11, NormalX = 12, NormalY = 13, NormalZ = 14, EmissionR = 15, EmissionG = 16, EmissionB = 17,
    Curvature = 18, BakedAo = 19, Thickness = 20, IdR = 21, IdG = 22, IdB = 23, SpecularR = 24, SpecularG = 25, SpecularB = 26,
}

public readonly record struct ExportChannels(ExportSource R, ExportSource G, ExportSource B, ExportSource A)
{
    public uint Packed => (uint)R | (uint)G << 8 | (uint)B << 16 | (uint)A << 24;
}

/// <summary>Source for mesh maps: a high-poly model and the cage distances (fractions of the low model's diagonal).</summary>
public sealed record HighPolyBake(ModelData Model, float Front, float Rear, int AoSamples, float AoDistance);

/// <summary>Bake quality settings, relative to the model's bounding box diagonal.</summary>
public sealed class BakeSettings
{
    public int AoSamples { get; set; } = 48;
    public float AoDistance { get; set; } = 0.25f;
    public float CurvatureRadius { get; set; } = 0.012f;
    /// <summary>AO ray start offset (fraction of the diagonal).</summary>
    public float AoBias { get; set; } = 0.0002f;
    /// <summary>Uniform hemisphere (cosine weighted afterwards) instead of cosine distributed rays.</summary>
    public bool AoUniform { get; set; }
    /// <summary>AO rays pass through back faces (inside of thin or open geometry).</summary>
    public bool IgnoreBackfaces { get; set; }
    /// <summary>Curvature contrast, 0 = automatic.</summary>
    public float CurvatureGain { get; set; }
    /// <summary>Denoise passes over AO, curvature and thickness.</summary>
    public int Smooth { get; set; } = 1;
    /// <summary>Height range ±1 in model diagonals (0.004 = 0.4% of the model size).</summary>
    public float HeightDepth { get; set; } = 0.004f;
}
