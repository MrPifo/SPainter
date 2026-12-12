using Microsoft.Extensions.Logging;
using SPainter.Core.Document;

namespace SPainter.Engine;

/// <summary>The mesh maps of a bake, in bake order. The values are the shader's bake modes (bake_high.hlsl).</summary>
public enum MeshMap { Normal, Height, AmbientOcclusion, BentNormal, Curvature, Thickness, Id }

/// <summary>Complete mesh maps of a set: normal+height, AO+curvature, thickness, ID, bent normal (tight rows). The stamp changes when they do.</summary>
public sealed record BakedSet(float CurvatureGain, byte[][] Maps, long Stamp);

/// <summary>
/// The bake as a process: <see cref="StartBake"/> queues it, the app calls <see cref="PumpBake"/> (one GPU step per call) and shows
/// the progress of every map. It is the only thing that bakes: nothing starts by itself (not on open, not on a resolution change).
/// </summary>
public sealed partial class MaterialEngine
{
    static readonly MeshMap[] Maps = Enum.GetValues<MeshMap>();
    readonly float[] _mapProgress = new float[Enum.GetValues<MeshMap>().Length];
    IEnumerator<bool>? _bake;
    List<(TextureSet Set, SetMaps Maps)> _baking = [];

    long _bakeStamp;

    /// <summary>Stored mesh maps for a set that gets its maps for the first time (set by the app from the opened file).</summary>
    public Func<TextureSet, int, BakedSet?>? BakeSource { get; set; }
    static GpuTexture[] MeshMapTextures(SetMaps m) => [m.BakedNormal, m.Bake, m.Thickness, m.IdMap, m.Bent];
    SetMaps? Complete(TextureSet set) => _sets.TryGetValue(set, out var m) && m.Size == set.Resolution && m.Baked && !m.BakeIncomplete && !IsBaking ? m : null;
    /// <summary>Identifies the current bake of a set, or null when it has no complete one.</summary>
    public long? BakeStamp(TextureSet set) => Complete(set)?.BakeStamp;
    public BakedSet? ExportBake(TextureSet set) => Complete(set) is not { } m ? null
        : new BakedSet(m.CurvatureGain, [.. MeshMapTextures(m).Select(t => Readback.Texture(_gpu, t, BytesPerTexel(t)))], m.BakeStamp);
    void RestoreBake(TextureSet set, SetMaps maps)
    {
        if (BakeSource?.Invoke(set, maps.Size) is not { } bake) return;
        var textures = MeshMapTextures(maps);
        for (var i = 0; i < textures.Length; i++) UploadTexture(textures[i], bake.Maps[i]);
        maps.CurvatureGain = bake.CurvatureGain;
        maps.BakeStamp = bake.Stamp;
        maps.Baked = true;
    }

    /// <summary>A bake is running.</summary>
    public bool IsBaking => _bake != null;

    /// <summary>The map that is baking (or was finished last).</summary>
    public MeshMap CurrentMap { get; private set; }

    /// <summary>0..1 per map (index = <see cref="MeshMap"/>), over all texture sets.</summary>
    public IReadOnlyList<float> MapProgress => _mapProgress;

    /// <summary>True right after the step that finished <see cref="CurrentMap"/> (the app pauses there).</summary>
    public bool MapFinished { get; private set; }

    string StructKey() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_model!.Source).ToString();

    /// <summary>Queues a bake of all mesh maps of these sets. The old mesh maps are cleared first.</summary>
    public void StartBake(IEnumerable<TextureSet> sets)
    {
        if (_model == null || IsBaking) return;
        _baking = sets.Select(s => (s, Ensure(s))).ToList();
        if (_baking.Count == 0) return;
        foreach (var (_, maps) in _baking) ResetMeshMaps(maps);
        Array.Clear(_mapProgress);
        CurrentMap = MeshMap.Normal;
        _bake = BakeSteps().GetEnumerator();
    }

    /// <summary>Map after map, set after set, in row bands. Yields true when a map is done for all sets.</summary>
    IEnumerable<bool> BakeSteps()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var scene = HighPolyScene() ?? _scene;
        if (scene == null) yield break;
        foreach (var map in Maps)
        {
            CurrentMap = map;
            for (var i = 0; i < _baking.Count; i++)
            {
                var (set, maps) = _baking[i];
                var size = maps.Size;
                var band = BandRows(map, size);
                for (var row = 0; row < size; row += band)
                {
                    RayBandStep(maps, scene, scene != _scene, map, row, Math.Min(band, size - row));
                    _mapProgress[(int)map] = (i + 0.95f * Math.Min(size, row + band) / size) / _baking.Count;
                    yield return false;
                }
                if (map == MeshMap.Curvature) { Denoise(maps, thickness: false); NormalizeCurvature(maps); }
                if (map == MeshMap.Thickness) Denoise(maps, thickness: true);
                Refresh(set, maps);
                _mapProgress[(int)map] = (i + 1f) / _baking.Count;
                yield return i == _baking.Count - 1;
            }
        }
        _log.LogInformation("Baked {Sets} set(s): AO {Samples} rays, {Ms:0} ms", _baking.Count, Bake.AoSamples, sw.Elapsed.TotalMilliseconds);
    }

    /// <summary>Recomposites, so normal channel, masks and viewport mips use the map that just finished.</summary>
    void Refresh(TextureSet set, SetMaps maps)
    {
        SyncPaintSizes(set, maps.Size);
        Composite(set, maps);
        maps.CompositedSignature = Signature(set);
    }

    /// <summary>One GPU step of the running bake. False when the bake is over.</summary>
    public bool PumpBake()
    {
        MapFinished = false;
        if (_bake == null) return false;
        try
        {
            if (_bake.MoveNext()) { MapFinished = _bake.Current; return true; }
            End(incomplete: false);
        }
        catch (Exception e)
        {
            _log.LogError(e, "Bake failed at {Map}", CurrentMap);
            End(incomplete: true);
        }
        return false;
    }

    /// <summary>Runs the bake to the end without pauses (scripts need finished maps).</summary>
    public void FinishBake() { while (PumpBake()) { } }

    /// <summary>Stops the bake. The maps stay partly filled and count as not baked.</summary>
    public void CancelBake() { if (_bake != null) End(incomplete: true); }

    void End(bool incomplete)
    {
        _bake!.Dispose();
        _bake = null;
        foreach (var (_, maps) in _baking)
        {
            maps.Baked = true;
            maps.BakeIncomplete = incomplete;
            maps.CompositedSignature = -1;
            maps.BakeStamp = ++_bakeStamp;
        }
        _baking = [];
    }

    /// <summary>True when a set has no complete bake: never baked (new project, model or resolution), cancelled or failed.</summary>
    public bool NeedsBake(IEnumerable<TextureSet> sets) => sets.Any(s => !_sets.TryGetValue(s, out var m) || m.Size != s.Resolution || !m.Baked || m.BakeIncomplete);
}
