using SPainter.Core.Config;
using System.Numerics;
using System.Runtime.InteropServices;
using SPainter.Core.Commands;
using SPainter.Core.Document;
using Node = SPainter.Core.Document.Node;
using SPainter.Core.Geometry;
using SPainter.Rendering;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace SPainter.Engine;

public readonly record struct PickRequest(Vector3 Origin, Vector3 Direction);

/// <summary>Surface hit under the cursor. Part = index into the model parts, Triangle = index in that part.</summary>
public readonly record struct PickResult(bool Hit, Vector3 Position, Vector3 Normal, float Distance, int Part, int Triangle, Vector2 Uv);

/// <summary>One brush imprint: a world-space sphere. Flow scales how much one dab adds within the stroke.</summary>
public readonly record struct BrushDab(Vector3 Center, float Radius, float Flow, float Angle);

/// <summary>Camera axes for the brush stamp (alphas are projected along the view).</summary>
public readonly record struct StrokeCamera(Vector3 Position, Vector3 Right, Vector3 Up, Vector3 Forward);

public enum FillScope { Part, Triangle, Island, TextureSet }

[Flags]
public enum PaintChannels : uint { None = 0, Color = 1, Roughness = 2, Metallic = 4, Height = 8, Emission = 16, Opacity = 32 }

/// <summary>What the brush puts down. Colors are linear.</summary>
public sealed record BrushMaterial
{
    public Vector3 Color { get; init; } = new(0.8f, 0.8f, 0.8f);
    public float Roughness { get; init; } = 0.5f;
    public float Metallic { get; init; }
    /// <summary>Specular color (specular projects; the Metallic channel then stands for it).</summary>
    public Vector3 Specular { get; init; } = new(Workflows.Dielectric);
    public float Height { get; init; }
    public Vector3 Emission { get; init; }
    public float OpacityValue { get; init; } = 1;
    public PaintChannels Channels { get; init; } = PaintChannels.Color | PaintChannels.Roughness | PaintChannels.Metallic;
    /// <summary>Upper limit of one stroke (flow builds up to it).</summary>
    public float Opacity { get; init; } = 1;
    public float Hardness { get; init; } = 0.6f;
    public bool Erase { get; init; }
    /// <summary>Alpha (stamp shape) as a single-channel texture, or null for a round brush.</summary>
    public BrushAlpha? Alpha { get; init; }
    /// <summary>Skip texels hidden from the camera (ray query). Off = paint through.</summary>
    public bool Occlusion { get; init; } = true;
    /// <summary>Dabs are in UV space (2D view): center.xy = UV (v up), radius in UV units.</summary>
    public bool UvSpace { get; init; }
    /// <summary>Picture on the screen to paint with (stencil, clone) instead of the color.</summary>
    public ScreenSource? Source { get; init; }
    /// <summary>World movement since the last dab: the brush then pulls the painted pixels along instead of adding paint.</summary>
    public Vector3? Smudge { get; init; }
}

/// <summary>A brush alpha on the GPU (R8, square). Create through <see cref="MaterialEngine.CreateAlpha"/>.</summary>
public sealed class BrushAlpha(GpuTexture texture, string name) : IDisposable
{
    public string Name { get; } = name;
    internal GpuTexture Texture { get; } = texture;
    public void Dispose() => Texture.Dispose();
}

/// <summary>Painted pixels of one paint layer (4 textures; applied objects add normal and specular) or paint mask (1 texture), for saving.</summary>
public sealed record PaintBlob(EntityId Target, int Size, bool IsMask, byte[][] Textures);

/// <summary>
/// Paint store and brush engine. Paint layers keep color+a, (rough, a, metal, a), (height, a, opacity, a), emission+a
/// as RGBA16F; paint masks one R16F. A stroke copies the textures once at the start (GPU copy), dabs blend from that copy
/// with a coverage buffer (flow builds up to the opacity limit), and marks 64x64 tiles. At the end only those tiles are
/// read back for undo (plan 6: tile snapshots).
/// </summary>
public sealed unsafe partial class MaterialEngine : IPixelSurface
{
    public static int TileSize { get; } = AppConfig.Limits.Paint.TileSize;
    static readonly int MaxDabs = AppConfig.Limits.Paint.MaxDabs;

    sealed class PaintTextures(GpuTexture[] textures, int size, bool isMask) : IDisposable
    {
        public GpuTexture[] Textures { get; } = textures;
        public int Size { get; } = size;
        public bool IsMask { get; } = isMask;
        public void Dispose() { foreach (var t in Textures) t.Dispose(); }
    }

    /// <summary>
    /// Scratch textures of strokes. Kept between strokes and refilled after each one, so that pressing the brush does not
    /// wait for them to be created and copied.
    /// </summary>
    sealed class StrokeBuffers(GpuTexture[] start, GpuTexture cov) : IDisposable
    {
        public GpuTexture[] Start { get; } = start;
        public GpuTexture Cov { get; } = cov;
        /// <summary>Copy of the textures as they are right now, only for smudging.</summary>
        public GpuTexture[]? Smear;
        /// <summary>The paint that <see cref="Start"/> is a current copy of, null when outdated.</summary>
        public PaintTextures? CopyOf;
        public bool Fits(PaintTextures paint) => Start.Length == paint.Textures.Length && Cov.Size == paint.Size && Start[0].Format == paint.Textures[0].Format;
        public void Dispose()
        {
            foreach (var t in Start.Concat(Smear ?? [])) t.Dispose();
            Cov.Dispose();
        }
    }

    sealed class Stroke
    {
        public required Node Target;
        public required TextureSet Set;
        public required SetMaps Maps;
        public required PaintTextures Paint;
        public required StrokeBuffers Buffers;
        /// <summary>Tiles the brush has changed so far.</summary>
        public readonly HashSet<(int X, int Y)> Touched = [];
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BrushParams
    {
        public uint Pos, Nrm, Tlas, Cov, T0, T1, T2, T3, S0, S1, S2, S3, Flags, Size, TileSize, TilesPerRow, DabCount, Mode, Channels, Alpha;
        public Vector3 Color; public float Opacity;
        public float Rough, Metal, Height, Hardness;
        public Vector3 Emission; public uint Occlusion;
        public Vector3 CamPos; public float Bias;
        public Vector3 CamRight; public float OpacityValue;
        public Vector3 CamUp; public uint UvSpace;
        public Vector3 CamFwd; public uint T4;
        public uint Ids, Nearest, Islands, FillMode, FillPart, FillTriangle, FillIsland, S4;
        public uint T5, S5, SpecularFlow, Pad1;
        public Vector3 Specular; public float Pad2;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct GpuDab { public Vector3 Center; public float Radius, Flow, Angle, Pad0, Pad1; }

    [StructLayout(LayoutKind.Sequential)]
    struct GpuPickHit { public Vector3 Pos; public float T; public Vector3 Normal; public uint Instance; public Vector2 Uv; public uint Primitive, Hit; }

    readonly Dictionary<EntityId, PaintTextures> _paint = [];
    readonly Dictionary<(GpuMesh Part, int Unused), (int[] Islands, ID3D12Resource Buffer, uint Srv)> _islands = [];
    Stroke? _stroke;
    StrokeBuffers? _buffers;
    UploadBuffer? _brushBuffer, _dabBuffer, _rayBuffer, _zeroBuffer;
    ID3D12Resource? _flags, _hits;
    uint _flagsUav, _hitsUav;
    int _flagsCapacity, _hitsCapacity;

    /// <summary>Initial pixels for paint targets of a loaded project. Called once per target, when it is first needed; the engine keeps them from then on.</summary>
    public Func<EntityId, PaintBlob?>? PaintSource { get; set; }
    readonly HashSet<EntityId> _paintAsked = [];

    public bool IsStroking => _stroke != null;
    public bool HasPaint(EntityId id) => _paint.ContainsKey(id);

    // ---------- Store ----------

    static bool IsMaskTarget(Node n) => n is MaskEffect;

    /// <summary>True when the target has pixels: painted already, or stored in the opened file (then uploaded now, at the stored size).</summary>
    bool HasOrLoadsPaint(Node target)
    {
        if (_paint.ContainsKey(target.Id) || Unpark(target.Id, target.Name)) return true;
        if (!_paintAsked.Add(target.Id) || PaintSource?.Invoke(target.Id) is not { } blob) return false;
        var loaded = CreatePaint(blob.Size, IsMaskTarget(target), target.Name, blob.Textures.Length);
        if (blob.Textures.Length != loaded.Textures.Length) { loaded.Dispose(); return false; }
        for (var i = 0; i < blob.Textures.Length; i++) UploadTexture(loaded.Textures[i], blob.Textures[i]);
        _paint[target.Id] = loaded;
        return true;
    }

    PaintTextures EnsurePaint(Node target, int size, ID3D12GraphicsCommandList4? openList = null)
    {
        HasOrLoadsPaint(target);
        var isMask = IsMaskTarget(target);
        var needed = isMask ? 1 : IsSpecular(target) ? 6 : 4; // the sixth holds the specular color
        if (_paint.TryGetValue(target.Id, out var existing) && existing.Size == size && existing.Textures.Length >= needed) return existing;
        var created = CreatePaint(size, isMask, target.Name, Math.Max(existing?.Textures.Length ?? 4, needed));
        if (existing != null)
        {
            // Resolution changed: resample (bilinear). Runs in its own submission so the old textures can go.
            BuildPipelines();
            Upload.OneShot(_gpu, list =>
            {
                Bind(list);
                list.SetPipelineState(_resample);
                for (var i = 0; i < existing.Textures.Length; i++)
                {
                    existing.Textures[i].ToSrv(list); created.Textures[i].ToUav(list);
                    Dispatch(list, size, existing.Textures[i].Srv, created.Textures[i].Uav, (uint)size, 0);
                    created.Textures[i].ToSrv(list);
                }
            });
            existing.Dispose();
        }
        _paint[target.Id] = created;
        return created;
    }

    /// <param name="count">4 textures, 5 with a painted normal, 6 with painted specular too.</param>
    PaintTextures CreatePaint(int size, bool isMask, string name, int count = 4) => isMask
        ? new PaintTextures([new GpuTexture(_gpu, Format.R16_Float, size, name + " paint mask")], size, true)
        : new PaintTextures(Enumerable.Range(0, Math.Clamp(count, 4, 6)).Select(i => new GpuTexture(_gpu, Format.R16G16B16A16_Float, size, $"{name} paint {i}")).ToArray(), size, false);

    static int BytesPerTexel(GpuTexture t) => t.Format switch
    {
        Format.R16_Float or Format.R8G8_UNorm => 2,
        Format.R32_UInt or Format.R32_Float or Format.R8G8B8A8_UNorm or Format.R16G16_Float => 4,
        Format.R8_UNorm => 1,
        Format.R32G32B32A32_Float => 16,
        _ => 8,
    };

    /// <summary>Resizes the paint of every target in the set to the set resolution (before compositing).</summary>
    void SyncPaintSizes(TextureSet set, int size)
    {
        void Visit(Layer l, int target)
        {
            if (l is PaintLayer && HasOrLoadsPaint(l)) EnsurePaint(l, target);
            foreach (var m in l.Masks)
                if (m.Type.TypeId == "sp.mask.paint" && MaskLinks.Source(m) is var original && HasOrLoadsPaint(original)) EnsurePaint(original, target);
            if (l is GroupLayer g) foreach (var c in g.Layers) Visit(c, target);
        }
        foreach (var l in set.Stack.Layers) Visit(l, size);
        // Instance sources in other texture sets keep their own resolution.
        if (set.Parent is not Project project) return;
        foreach (var instance in project.Descendants().OfType<InstanceLayer>().Where(i => Project.SetOf(i) == set))
            if (Instances.Find(project, instance.SourceId) is { } source && Project.SetOf(source) is { } other && other != set) Visit(source, other.Resolution);
    }

    /// <summary>Drops all painted pixels (new or opened project).</summary>
    public void ResetPaint()
    {
        CancelStroke();
        ReleaseStrokeBuffers();
        foreach (var p in _paint.Values) p.Dispose();
        _paint.Clear();
        _parkedPaint.Clear();
        _paintAsked.Clear();
        foreach (var s in _sets.Values) s.ForceComposite = true;
    }

    /// <summary>Reads back all painted pixels of the given targets (save).</summary>
    public IEnumerable<PaintBlob> ExportPaint(IEnumerable<EntityId> targets)
    {
        foreach (var id in targets)
            if (_paint.TryGetValue(id, out var p))
                yield return new PaintBlob(id, p.Size, p.IsMask, p.Textures.Select(t => Readback.Texture(_gpu, t, BytesPerTexel(t))).ToArray());
            else if (Parked(id) is { } parked) yield return parked;
    }

    void UploadTexture(GpuTexture tex, byte[] tight)
    {
        var bpp = BytesPerTexel(tex);
        var desc = tex.Resource.Description;
        PlacedSubresourceFootPrint fp; uint rows; ulong rowSize, total;
        _gpu.Device.GetCopyableFootprints(desc, 0, 1, 0, &fp, &rows, &rowSize, out total);
        using var staging = _gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Upload), HeapFlags.None, ResourceDescription.Buffer(total), ResourceStates.GenericRead);
        void* p;
        staging.Map(0, null, &p);
        fixed (byte* src = tight)
            for (var y = 0; y < tex.Size; y++)
                Buffer.MemoryCopy(src + (long)y * tex.Size * bpp, (byte*)p + y * (long)fp.Footprint.RowPitch, tex.Size * bpp, tex.Size * bpp);
        staging.Unmap(0);
        var footprint = fp;
        Upload.OneShot(_gpu, list =>
        {
            tex.To(list, ResourceStates.CopyDest);
            list.CopyTextureRegion(new TextureCopyLocation(tex.Resource, 0), 0, 0, 0, new TextureCopyLocation(staging, footprint));
            tex.ToSrv(list);
        });
    }

    public BrushAlpha CreateAlpha(string name, byte[] gray, int size)
    {
        var tex = new GpuTexture(_gpu, Format.R8_UNorm, size, "Alpha " + name);
        var desc = tex.Resource.Description;
        PlacedSubresourceFootPrint fp; uint rows; ulong rowSize, total;
        _gpu.Device.GetCopyableFootprints(desc, 0, 1, 0, &fp, &rows, &rowSize, out total);
        using var staging = _gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Upload), HeapFlags.None, ResourceDescription.Buffer(total), ResourceStates.GenericRead);
        void* p;
        staging.Map(0, null, &p);
        fixed (byte* src = gray)
            for (var y = 0; y < size; y++) Buffer.MemoryCopy(src + (long)y * size, (byte*)p + y * (long)fp.Footprint.RowPitch, size, size);
        staging.Unmap(0);
        var footprint = fp;
        Upload.OneShot(_gpu, list =>
        {
            tex.To(list, ResourceStates.CopyDest);
            list.CopyTextureRegion(new TextureCopyLocation(tex.Resource, 0), 0, 0, 0, new TextureCopyLocation(staging, footprint));
            tex.ToSrv(list);
        });
        return new BrushAlpha(tex, name);
    }

    // ---------- Picking ----------

    public PickResult[] Pick(ReadOnlySpan<PickRequest> rays)
    {
        if (_scene == null || _model == null || rays.Length == 0) return new PickResult[rays.Length];
        BuildPipelines();
        var n = rays.Length;
        _rayBuffer = Ensure(_rayBuffer, n * 32, "pick rays");
        var dst = (float*)_rayBuffer.Ptr;
        for (var i = 0; i < n; i++)
        {
            var d = Vector3.Normalize(rays[i].Direction);
            dst[i * 8] = rays[i].Origin.X; dst[i * 8 + 1] = rays[i].Origin.Y; dst[i * 8 + 2] = rays[i].Origin.Z;
            dst[i * 8 + 4] = d.X; dst[i * 8 + 5] = d.Y; dst[i * 8 + 6] = d.Z;
        }
        var raySrv = _rayBuffer.Srv(_gpu, 32, n);
        EnsureHits(n);
        using var readback = _gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Readback), HeapFlags.None, ResourceDescription.Buffer((ulong)(n * 48)), ResourceStates.CopyDest);
        try
        {
            Upload.OneShot(_gpu, list =>
            {
                Bind(list);
                list.SetPipelineState(_pick);
                var k = stackalloc uint[] { raySrv, _hitsUav, _scene.TlasSrv, _scene.TableSrv, (uint)n, 0, 0, 0 };
                list.SetComputeRoot32BitConstants(0, 8, k, 0);
                list.Dispatch((uint)(n + 63) / 64, 1, 1);
                list.ResourceBarrierTransition(_hits!, ResourceStates.UnorderedAccess, ResourceStates.CopySource);
                list.CopyBufferRegion(readback, 0, _hits, 0, (ulong)(n * 48));
                list.ResourceBarrierTransition(_hits!, ResourceStates.CopySource, ResourceStates.UnorderedAccess);
            });
        }
        finally { _gpu.Bindless.Free(raySrv); }
        var result = new PickResult[n];
        void* p;
        readback.Map(0, null, &p);
        var hits = (GpuPickHit*)p;
        for (var i = 0; i < n; i++)
        {
            var h = hits[i];
            result[i] = h.Hit == 0 ? default : new PickResult(true, h.Pos, h.Normal, h.T, (int)h.Instance, (int)h.Primitive, h.Uv);
        }
        readback.Unmap(0);
        return result;
    }

    /// <summary>Part and triangle under a UV coordinate of a set (2D view fill), from the ID raster.</summary>
    public PickResult PickUv(TextureSet set, Vector2 uv)
    {
        var maps = Update(set, true);
        if (maps == null || uv.X < 0 || uv.Y < 0 || uv.X > 1 || uv.Y > 1) return default;
        var x = Math.Clamp((int)(uv.X * maps.Size), 0, maps.Size - 1);
        var y = Math.Clamp((int)((1 - uv.Y) * maps.Size), 0, maps.Size - 1);
        var tile = ReadTiles([maps.Ids], [(x / TileSize, y / TileSize)])[0].Data;
        var id = MemoryMarshal.Cast<byte, uint>(tile)[(y % TileSize) * TileSize + x % TileSize];
        return id == 0 ? default : new PickResult(true, default, default, 0, (int)(id >> 24) - 1, (int)(id & 0xFFFFFF), uv);
    }

    /// <summary>Material slot (texture set name) of a picked triangle.</summary>
    public string? MaterialAt(PickResult hit)
    {
        if (!hit.Hit || _model == null || hit.Part >= _model.Parts.Count) return null;
        var index = hit.Triangle * 3;
        return _model.Parts[hit.Part].Source.SubmeshesOrAll.FirstOrDefault(s => index >= s.IndexStart && index < s.IndexStart + s.IndexCount).Material;
    }

    void EnsureHits(int n)
    {
        if (_hits != null && _hitsCapacity >= n) return;
        _gpu.Queue.Flush();
        if (_hits != null) { _gpu.Bindless.Free(_hitsUav); _hits.Dispose(); }
        _hitsCapacity = Math.Max(n, 256);
        _hits = _gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None,
            ResourceDescription.Buffer((ulong)(_hitsCapacity * 48), ResourceFlags.AllowUnorderedAccess), ResourceStates.UnorderedAccess);
        _hitsUav = _gpu.Bindless.CreateUav(_hits, new UnorderedAccessViewDescription
        {
            Format = Format.Unknown, ViewDimension = UnorderedAccessViewDimension.Buffer,
            Buffer = new BufferUnorderedAccessView { NumElements = (uint)_hitsCapacity, StructureByteStride = 48 },
        });
    }

    /// <summary>Composited roughness and metallic of a set at a UV coordinate (eyedropper).</summary>
    public (float Roughness, float Metallic, Vector3 Specular) SampleMaterial(TextureSet set, Vector2 uv)
    {
        var maps = Update(set, true);
        if (maps == null) return (0.5f, 0, new(Workflows.Dielectric));
        var x = Math.Clamp((int)(uv.X * maps.Size), 0, maps.Size - 1);
        var y = Math.Clamp((int)((1 - uv.Y) * maps.Size), 0, maps.Size - 1);
        var halves = MemoryMarshal.Cast<byte, Half>(ReadTiles([maps.Material], [(x / TileSize, y / TileSize)])[0].Data);
        var i = ((y % TileSize) * TileSize + x % TileSize) * 4;
        var specular = new Vector3(Workflows.Dielectric);
        if (maps.HasSpecular)
        {
            var spec = MemoryMarshal.Cast<byte, Half>(ReadTiles([maps.Specular], [(x / TileSize, y / TileSize)])[0].Data);
            specular = new((float)spec[i], (float)spec[i + 1], (float)spec[i + 2]);
        }
        return ((float)halves[i], (float)halves[i + 1], specular);
    }

    /// <summary>Composited base color (linear RGBA) of a set at a UV coordinate (eyedropper).</summary>
    public Vector4 SampleColor(TextureSet set, Vector2 uv)
    {
        var maps = Update(set, true);
        if (maps == null) return Vector4.Zero;
        var x = Math.Clamp((int)(uv.X * maps.Size), 0, maps.Size - 1);
        var y = Math.Clamp((int)((1 - uv.Y) * maps.Size), 0, maps.Size - 1);
        var tile = ReadTiles([maps.Color], [(x / TileSize, y / TileSize)])[0].Data; // RGBA16F
        var halves = MemoryMarshal.Cast<byte, Half>(tile);
        var i = ((y % TileSize) * TileSize + x % TileSize) * 4;
        return new Vector4((float)halves[i], (float)halves[i + 1], (float)halves[i + 2], (float)halves[i + 3]);
    }

    // ---------- Strokes ----------

    /// <summary>Starts a stroke on a paint layer or paint mask of <paramref name="set"/>.</summary>
    public void BeginStroke(Node target, TextureSet set)
    {
        if (target is not (PaintLayer or MaskEffect { Type.TypeId: "sp.mask.paint" })) throw new InvalidOperationException("Paint only works on a paint layer or a paint mask.");
        CancelStroke();
        var (maps, paint, buffers) = PrepareStroke(target, set);
        var tilesPerRow = (maps.Size + TileSize - 1) / TileSize;
        EnsureFlags(tilesPerRow * tilesPerRow);
        Upload.OneShot(_gpu, list =>
        {
            list.ResourceBarrierTransition(_flags!, ResourceStates.UnorderedAccess, ResourceStates.CopyDest);
            list.CopyBufferRegion(_flags, 0, _zeroBuffer!.Resource, 0, (ulong)(tilesPerRow * tilesPerRow * 4));
            list.ResourceBarrierTransition(_flags!, ResourceStates.CopyDest, ResourceStates.UnorderedAccess);
        });
        _stroke = new Stroke { Target = target, Set = set, Maps = maps, Paint = paint, Buffers = buffers };
    }

    /// <summary>Does everything a stroke needs before its first dab. Cheap when nothing changed since the last call.</summary>
    public void PrepareStroke(Node? target, TextureSet? set, bool wanted)
    {
        if (!wanted) ReleaseStrokeBuffers();
        else if (!IsStroking && _model != null && set != null && target is PaintLayer or MaskEffect { Type.TypeId: "sp.mask.paint" }) PrepareStroke(target!, set);
    }

    (SetMaps Maps, PaintTextures Paint, StrokeBuffers Buffers) PrepareStroke(Node target, TextureSet set)
    {
        var maps = Update(set, true) ?? throw new InvalidOperationException("No model loaded.");
        var paint = EnsurePaint(target, maps.Size);
        if (_buffers?.Fits(paint) != true)
        {
            ReleaseStrokeBuffers();
            _buffers = new StrokeBuffers([.. paint.Textures.Select(t => new GpuTexture(_gpu, t.Format, maps.Size, "stroke start"))], new GpuTexture(_gpu, Format.R16_Float, maps.Size, "stroke coverage"));
        }
        if (_buffers.CopyOf != paint) Refill(_buffers, paint);
        return (maps, paint, _buffers);
    }

    /// <summary>Copies the paint into the stroke start textures and clears the coverage.</summary>
    void Refill(StrokeBuffers buffers, PaintTextures paint)
    {
        BuildPipelines();
        Upload.OneShot(_gpu, list =>
        {
            for (var i = 0; i < buffers.Start.Length; i++)
            {
                paint.Textures[i].To(list, ResourceStates.CopySource);
                buffers.Start[i].To(list, ResourceStates.CopyDest);
                list.CopyResource(buffers.Start[i].Resource, paint.Textures[i].Resource);
                paint.Textures[i].ToSrv(list); buffers.Start[i].ToSrv(list);
            }
            Bind(list);
            list.SetPipelineState(_clearPaint);
            buffers.Cov.ToUav(list);
            Dispatch(list, paint.Size, 0, buffers.Cov.Uav, (uint)paint.Size, 0);
        });
        buffers.CopyOf = paint;
    }

    /// <summary>Frees the video memory kept for strokes (no paint tool active).</summary>
    public void ReleaseStrokeBuffers()
    {
        if (_buffers == null || IsStroking) return;
        _gpu.Queue.Flush();
        _buffers.Dispose();
        _buffers = null;
    }

    public void StrokeDabs(ReadOnlySpan<BrushDab> dabs, BrushMaterial brush, StrokeCamera cam)
    {
        if (_stroke is not { } s || dabs.Length == 0) return;
        for (var offset = 0; offset < dabs.Length; offset += MaxDabs)
        {
            var chunk = dabs.Slice(offset, Math.Min(MaxDabs, dabs.Length - offset));
            _dabBuffer = Ensure(_dabBuffer, MaxDabs * 32, "dabs");
            var d = (GpuDab*)_dabBuffer.Ptr;
            for (var i = 0; i < chunk.Length; i++) d[i] = new GpuDab { Center = chunk[i].Center, Radius = chunk[i].Radius, Flow = chunk[i].Flow, Angle = chunk[i].Angle };
            // Sphere around all dabs: the shader skips every texel outside, which keeps many small dabs cheap.
            var middle = Vector3.Zero;
            foreach (var dab in chunk) middle += dab.Center;
            middle /= chunk.Length;
            var reach = 0f;
            foreach (var dab in chunk) reach = Math.Max(reach, Vector3.Distance(dab.Center, middle) + dab.Radius);
            Run(s, brush, cam, chunk.Length, _dabs!, null, new Vector4(middle, reach));
        }
    }

    public void StrokeFill(FillScope scope, PickResult hit, BrushMaterial brush)
    {
        if (_stroke is not { } s) return;
        Run(s, brush, default, 0, _fill!, (scope, hit));
    }

    void Run(Stroke s, BrushMaterial brush, StrokeCamera cam, int dabCount, ID3D12PipelineState pso, (FillScope Scope, PickResult Hit)? fill, Vector4 bounds = default)
    {
        var (bmin, bmax) = _model!.Source.Bounds();
        var size = s.Maps.Size;
        var tilesPerRow = (size + TileSize - 1) / TileSize;
        var t = s.Paint.Textures;
        if (brush.Smudge != null) s.Buffers.Smear ??= t.Select(x => new GpuTexture(_gpu, x.Format, size, "smudge source")).ToArray();
        var read = brush.Smudge != null ? s.Buffers.Smear! : s.Buffers.Start;
        var mode = s.Paint.IsMask ? (brush.Erase ? 3u : 2u) : (brush.Erase ? 1u : 0u);
        var bp = new BrushParams
        {
            Pos = s.Maps.Position.Srv, Nrm = s.Maps.Normal.Srv, Tlas = _scene?.TlasSrv ?? NoTexture, Cov = s.Buffers.Cov.Uav,
            T0 = t[0].Uav, T1 = t.Length > 1 ? t[1].Uav : 0, T2 = t.Length > 2 ? t[2].Uav : 0, T3 = t.Length > 3 ? t[3].Uav : 0,
            S0 = read[0].Srv, S1 = t.Length > 1 ? read[1].Srv : 0, S2 = t.Length > 2 ? read[2].Srv : 0, S3 = t.Length > 3 ? read[3].Srv : 0,
            Flags = _flagsUav, Size = (uint)size, TileSize = (uint)TileSize, TilesPerRow = (uint)tilesPerRow,
            DabCount = (uint)dabCount, Mode = mode, Channels = (uint)brush.Channels, Alpha = brush.Alpha?.Texture.Srv ?? NoTexture,
            Color = brush.Color, Opacity = brush.Opacity, Rough = brush.Roughness, Metal = brush.Metallic, Height = brush.Height, Hardness = brush.Hardness,
            Emission = brush.Emission, Occlusion = brush.Occlusion && _scene != null ? 1u : 0, CamPos = cam.Position, Bias = (bmax - bmin).Length() * 2e-4f,
            CamRight = cam.Right, OpacityValue = brush.OpacityValue, CamUp = cam.Up, CamFwd = cam.Forward, UvSpace = brush.UvSpace ? 1u : 0u,
            Ids = s.Maps.Ids.Srv, Nearest = s.Maps.Nearest.Srv, Islands = NoTexture,
            T4 = t.Length > 4 ? t[4].Uav : NoTexture, S4 = t.Length > 4 ? read[4].Srv : 0,
            T5 = t.Length > 5 ? t[5].Uav : NoTexture, S5 = t.Length > 5 ? read[5].Srv : 0,
            SpecularFlow = s.Maps.HasSpecular ? 1u : 0u, Specular = brush.Specular,
        };
        if (fill is { } f)
        {
            bp.FillMode = (uint)f.Scope;
            bp.FillPart = (uint)Math.Max(0, f.Hit.Part);
            bp.FillTriangle = (uint)Math.Max(0, f.Hit.Triangle);
            if (f.Scope == FillScope.Island && f.Hit.Hit && f.Hit.Part < _model.Parts.Count)
            {
                var isl = Islands(_model.Parts[f.Hit.Part]);
                bp.Islands = isl.Srv;
                bp.FillIsland = (uint)isl.Islands[f.Hit.Triangle];
            }
        }
        _brushBuffer = Ensure(_brushBuffer, sizeof(BrushParams), "brush");
        *(BrushParams*)_brushBuffer.Ptr = bp;
        var brushSrv = _brushBuffer.Srv(_gpu, sizeof(BrushParams), 1);
        var dabSrv = dabCount > 0 ? _dabBuffer!.Srv(_gpu, 32, dabCount) : NoTexture;
        var flagBytes = (ulong)(tilesPerRow * tilesPerRow * 4);
        using var flagsRead = _gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Readback), HeapFlags.None, ResourceDescription.Buffer(flagBytes), ResourceStates.CopyDest);
        try
        {
            Upload.OneShot(_gpu, list =>
            {
                if (brush.Smudge != null)
                    for (var i = 0; i < t.Length; i++)
                    {
                        t[i].To(list, ResourceStates.CopySource);
                        read[i].To(list, ResourceStates.CopyDest);
                        list.CopyResource(read[i].Resource, t[i].Resource);
                        read[i].ToSrv(list);
                    }
                Bind(list);
                foreach (var tex in t) tex.ToUav(list);
                s.Buffers.Cov.ToUav(list);
                list.SetPipelineState(pso);
                static uint F(float v) => BitConverter.SingleToUInt32Bits(v);
                var src = brush.Source;
                var k = stackalloc uint[] { brushSrv, dabSrv, src?.Color ?? NoTexture, src?.Rough ?? NoTexture, F(bounds.X), F(bounds.Y), F(bounds.Z), F(bounds.W),
                    src?.Metal ?? NoTexture, F(src?.TanHalfFov ?? 1), F(src?.Center.X ?? 0), F(src?.Center.Y ?? 0), F(src?.Half.X ?? 1), F(src?.Half.Y ?? 1),
                    brush.Smudge != null ? 1u : 0, 0, F(brush.Smudge?.X ?? 0), F(brush.Smudge?.Y ?? 0), F(brush.Smudge?.Z ?? 0) };
                list.SetComputeRoot32BitConstants(0, 19, k, 0);
                list.Dispatch((uint)(size + 7) / 8, (uint)(size + 7) / 8, 1);
                foreach (var tex in t) tex.ToSrv(list);
                // Which tiles this pass changed; cleared again for the next one.
                list.ResourceBarrierTransition(_flags!, ResourceStates.UnorderedAccess, ResourceStates.CopySource);
                list.CopyBufferRegion(flagsRead, 0, _flags, 0, flagBytes);
                list.ResourceBarrierTransition(_flags!, ResourceStates.CopySource, ResourceStates.CopyDest);
                list.CopyBufferRegion(_flags, 0, _zeroBuffer!.Resource, 0, flagBytes);
                list.ResourceBarrierTransition(_flags!, ResourceStates.CopyDest, ResourceStates.UnorderedAccess);
            });
            void* fp;
            flagsRead.Map(0, null, &fp);
            for (var i = 0; i < tilesPerRow * tilesPerRow; i++)
                if (((uint*)fp)[i] != 0) { var tile = (i % tilesPerRow, i / tilesPerRow); s.Touched.Add(tile); s.Maps.DirtyTiles.Add(tile); }
            flagsRead.Unmap(0);
        }
        finally
        {
            _gpu.Bindless.Free(brushSrv);
            if (dabSrv != NoTexture) _gpu.Bindless.Free(dabSrv);
        }
    }

    /// <summary>Ends the stroke: before/after pixels of the touched tiles, for the undo command. Empty when nothing changed.</summary>
    public (IReadOnlyList<TileSnapshot> Before, IReadOnlyList<TileSnapshot> After, Node Target) EndStroke()
    {
        if (_stroke is not { } s) return ([], [], null!);
        _stroke = null;
        try
        {
            var size = s.Maps.Size;
            var tilesPerRow = (size + TileSize - 1) / TileSize;
            var tileCount = tilesPerRow * tilesPerRow;
            var dirty = s.Touched.OrderBy(t => t.Y).ThenBy(t => t.X).ToList();
            if (dirty.Count == 0) return ([], [], s.Target);
            var result = (ReadTiles(s.Buffers.Start, dirty), ReadTiles(s.Paint.Textures, dirty), s.Target);
            s.Buffers.CopyOf = null;
            Refill(s.Buffers, s.Paint); // ready for the next press
            return result;
        }
        catch
        {
            s.Buffers.CopyOf = null;
            throw;
        }
    }

    public void CancelStroke()
    {
        if (_stroke is not { } s) return;
        _stroke = null;
        s.Buffers.CopyOf = null;
    }

    List<TileSnapshot> ReadTiles(GpuTexture[] textures, List<(int X, int Y)> tiles)
    {
        var result = new List<TileSnapshot>(tiles.Count * textures.Length);
        for (var ti = 0; ti < textures.Length; ti++)
        {
            var tex = textures[ti];
            var bpp = BytesPerTexel(tex);
            var pitch = (TileSize * bpp + 255) & ~255;
            var tileBytes = (ulong)(pitch * TileSize);
            using var buffer = _gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Readback), HeapFlags.None, ResourceDescription.Buffer(tileBytes * (ulong)tiles.Count), ResourceStates.CopyDest);
            Upload.OneShot(_gpu, list =>
            {
                var before = tex.State;
                tex.To(list, ResourceStates.CopySource);
                for (var i = 0; i < tiles.Count; i++)
                {
                    var (x, y) = tiles[i];
                    var fp = new PlacedSubresourceFootPrint { Offset = tileBytes * (ulong)i, Footprint = new SubresourceFootPrint(tex.Format, (uint)TileSize, (uint)TileSize, 1, (uint)pitch) };
                    list.CopyTextureRegion(new TextureCopyLocation(buffer, fp), 0, 0, 0, new TextureCopyLocation(tex.Resource, 0),
                        new Vortice.Mathematics.Box(x * TileSize, y * TileSize, 0, (x + 1) * TileSize, (y + 1) * TileSize, 1));
                }
                tex.To(list, before);
            });
            void* p;
            buffer.Map(0, null, &p);
            for (var i = 0; i < tiles.Count; i++)
            {
                var data = new byte[TileSize * TileSize * bpp];
                fixed (byte* dst = data)
                    for (var row = 0; row < TileSize; row++)
                        Buffer.MemoryCopy((byte*)p + (long)tileBytes * i + row * pitch, dst + row * TileSize * bpp, TileSize * bpp, TileSize * bpp);
                result.Add(new TileSnapshot(ti, tiles[i].X, tiles[i].Y, data));
            }
            buffer.Unmap(0);
        }
        return result;
    }

    /// <summary>Undo/redo: writes tile snapshots back into the paint textures.</summary>
    public void WriteTiles(EntityId target, int tileSize, IReadOnlyList<TileSnapshot> tiles)
    {
        if (tiles.Count == 0 || (!_paint.ContainsKey(target) && !Unpark(target, "paint"))) return;
        var paint = _paint[target];
        foreach (var group in tiles.GroupBy(t => t.Texture))
        {
            var tex = paint.Textures[group.Key];
            var bpp = BytesPerTexel(tex);
            var pitch = (tileSize * bpp + 255) & ~255;
            var tileBytes = pitch * tileSize;
            var list0 = group.ToList();
            using var staging = _gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Upload), HeapFlags.None, ResourceDescription.Buffer((ulong)(tileBytes * list0.Count)), ResourceStates.GenericRead);
            void* p;
            staging.Map(0, null, &p);
            for (var i = 0; i < list0.Count; i++)
                fixed (byte* src = list0[i].Data)
                    for (var row = 0; row < tileSize; row++)
                        Buffer.MemoryCopy(src + row * tileSize * bpp, (byte*)p + (long)tileBytes * i + row * pitch, tileSize * bpp, tileSize * bpp);
            staging.Unmap(0);
            Upload.OneShot(_gpu, list =>
            {
                tex.To(list, ResourceStates.CopyDest);
                for (var i = 0; i < list0.Count; i++)
                {
                    var fp = new PlacedSubresourceFootPrint { Offset = (ulong)(tileBytes * i), Footprint = new SubresourceFootPrint(tex.Format, (uint)tileSize, (uint)tileSize, 1, (uint)pitch) };
                    var (x, y) = (list0[i].TileX * tileSize, list0[i].TileY * tileSize);
                    if (x >= tex.Size || y >= tex.Size) continue; // tiles from an older resolution
                    list.CopyTextureRegion(new TextureCopyLocation(tex.Resource, 0), (uint)x, (uint)y, 0, new TextureCopyLocation(staging, fp));
                }
                tex.ToSrv(list);
            });
        }
        if (_buffers?.CopyOf == paint) Refill(_buffers, paint);
        foreach (var s in _sets.Values) s.ForceComposite = true;
    }

    // ---------- Helpers ----------

    void EnsureFlags(int tiles)
    {
        _zeroBuffer = Ensure(_zeroBuffer, Math.Max(tiles, 1) * 4, "zeros");
        new Span<byte>(_zeroBuffer.Ptr, tiles * 4).Clear();
        if (_flags != null && _flagsCapacity >= tiles) return;
        _gpu.Queue.Flush();
        if (_flags != null) { _gpu.Bindless.Free(_flagsUav); _flags.Dispose(); }
        _flagsCapacity = tiles;
        _flags = _gpu.Device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None,
            ResourceDescription.Buffer((ulong)tiles * 4, ResourceFlags.AllowUnorderedAccess), ResourceStates.UnorderedAccess);
        _flagsUav = _gpu.Bindless.CreateUav(_flags, new UnorderedAccessViewDescription
        {
            Format = Format.R32_Typeless, ViewDimension = UnorderedAccessViewDimension.Buffer,
            Buffer = new BufferUnorderedAccessView { NumElements = (uint)tiles, Flags = BufferUnorderedAccessViewFlags.Raw },
        });
    }

    UploadBuffer Ensure(UploadBuffer? b, int bytes, string name)
    {
        if (b != null && b.Capacity >= bytes) return b;
        _gpu.Queue.Flush();
        b?.Dispose();
        return new UploadBuffer(_gpu.Device, Math.Max(bytes, 256), name);
    }

    (int[] Islands, uint Srv) Islands(GpuMesh part)
    {
        if (_islands.TryGetValue((part, 0), out var e)) return (e.Islands, e.Srv);
        var islands = UvIslands.Compute(part.Source);
        var bytes = MemoryMarshal.AsBytes(islands.AsSpan());
        var buffer = Upload.Buffer(_gpu, bytes, ResourceStates.AllShaderResource);
        var srv = _gpu.Bindless.CreateSrv(buffer, new ShaderResourceViewDescription
        {
            Format = Format.Unknown, ViewDimension = ShaderResourceViewDimension.Buffer, Shader4ComponentMapping = ShaderComponentMapping.Default,
            Buffer = new BufferShaderResourceView { NumElements = (uint)Math.Max(1, islands.Length), StructureByteStride = 4 },
        });
        _islands[(part, 0)] = (islands, buffer, srv);
        return (islands, srv);
    }

    void DisposePaint()
    {
        CancelStroke();
        foreach (var p in _paint.Values) p.Dispose();
        _paint.Clear();
        foreach (var e in _islands.Values) { _gpu.Bindless.Free(e.Srv); e.Buffer.Dispose(); }
        _islands.Clear();
        foreach (var b in new[] { _brushBuffer, _dabBuffer, _rayBuffer, _zeroBuffer }) b?.Dispose();
        if (_flags != null) { _gpu.Bindless.Free(_flagsUav); _flags.Dispose(); }
        if (_hits != null) { _gpu.Bindless.Free(_hitsUav); _hits.Dispose(); }
    }
}

/// <summary>Persistently mapped upload-heap buffer (reused between waited submissions).</summary>
sealed unsafe class UploadBuffer : IDisposable
{
    public ID3D12Resource Resource { get; }
    public byte* Ptr { get; }
    public int Capacity { get; }

    public UploadBuffer(ID3D12Device device, int bytes, string name)
    {
        Capacity = bytes;
        Resource = device.CreateCommittedResource(new HeapProperties(HeapType.Upload), HeapFlags.None, ResourceDescription.Buffer((ulong)bytes), ResourceStates.GenericRead);
        Resource.Name = name;
        void* p;
        Resource.Map(0, null, &p);
        Ptr = (byte*)p;
    }

    /// <summary>A structured-buffer SRV over the first <paramref name="count"/> elements. Free it after use.</summary>
    public uint Srv(Gpu.GpuDevice gpu, int stride, int count) => gpu.Bindless.CreateSrv(Resource, new ShaderResourceViewDescription
    {
        Format = Format.Unknown, ViewDimension = ShaderResourceViewDimension.Buffer, Shader4ComponentMapping = ShaderComponentMapping.Default,
        Buffer = new BufferShaderResourceView { NumElements = (uint)Math.Max(1, count), StructureByteStride = (uint)stride },
    });

    public void Dispose() { Resource.Unmap(0); Resource.Dispose(); }
}

/// <summary>UV islands: triangles connected through shared UV coordinates get the same island id.</summary>
public static class UvIslands
{
    public static int[] Compute(MeshData mesh)
    {
        var tris = mesh.Indices.Length / 3;
        var parent = Enumerable.Range(0, tris).ToArray();
        int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
        var owner = new Dictionary<Vector2, int>();
        for (var t = 0; t < tris; t++)
            for (var k = 0; k < 3; k++)
            {
                var uv = mesh.Vertices[mesh.Indices[t * 3 + k]].Uv;
                if (owner.TryGetValue(uv, out var other)) parent[Find(t)] = Find(other);
                else owner[uv] = t;
            }
        var ids = new Dictionary<int, int>();
        var result = new int[tris];
        for (var t = 0; t < tris; t++)
        {
            var r = Find(t);
            if (!ids.TryGetValue(r, out var id)) ids[r] = id = ids.Count;
            result[t] = id;
        }
        return result;
    }
}
