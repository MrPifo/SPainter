using SPainter.Core.Config;
using System.Numerics;
using SPainter.Rendering;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace SPainter.Engine;

public sealed unsafe partial class MaterialEngine
{
    static readonly int GroundSize = AppConfig.Limits.Ground.Size, GroundSamples = AppConfig.Limits.Ground.Samples;
    GpuTexture? _groundTex;
    object? _groundModel;
    Vector4 _groundKey;
    GroundInfo? _groundInfo;

    /// <summary>
    /// Shadow catcher under the model: sun shadow (soft cone) and contact AO traced into a texture.
    /// Cached until the model, the sun direction or the softness change.
    /// </summary>
    public GroundInfo? Ground(Vector3 toSun, float softness)
    {
        if (_scene == null || _model == null) return null;
        toSun = Vector3.Normalize(toSun);
        var key = new Vector4(toSun, softness);
        if (_groundInfo != null && ReferenceEquals(_groundModel, _model) && Vector4.DistanceSquared(key, _groundKey) < 1e-8f) return _groundInfo;
        BuildPipelines();
        var (bmin, bmax) = _model.Source.Bounds();
        var size = bmax - bmin;
        // Long enough for shadows of a low sun, plus room for the fade at the edge.
        var extent = MathF.Max(size.X, size.Z) * 0.5f + size.Y * MathF.Min(2.5f, 1f / MathF.Max(0.25f, toSun.Y)) + 0.1f * size.Length();
        var center = (bmin + bmax) * 0.5f;
        _groundTex ??= new GpuTexture(_gpu, Format.R16G16_Float, GroundSize, "Ground shadow");
        var scene = _scene;
        Upload.OneShot(_gpu, list =>
        {
            _groundTex.ToUav(list);
            list.SetComputeRootSignature(_rs);
            list.SetPipelineState(_ground);
            var k = stackalloc uint[16];
            var f = (float*)k;
            k[0] = scene.TlasSrv; k[1] = _groundTex.Uav; k[2] = (uint)GroundSize; k[3] = (uint)GroundSamples;
            f[4] = center.X; f[5] = center.Z; f[6] = extent; f[7] = bmin.Y;
            f[8] = toSun.X; f[9] = toSun.Y; f[10] = toSun.Z; f[11] = softness;
            f[12] = size.Length() * 0.35f;
            list.SetComputeRoot32BitConstants(0, 16, k, 0);
            list.Dispatch((uint)GroundSize / 8, (uint)GroundSize / 8, 1);
            _groundTex.ToSrv(list);
        });
        _groundModel = _model;
        _groundKey = key;
        return _groundInfo = new GroundInfo(_groundTex.Srv, scene.TlasSrv, new Vector3(center.X, bmin.Y, center.Z), extent, size.Length());
    }

    /// <summary>Ray scene of the model for viewport shadows (bindless TLAS index), or none.</summary>
    public uint SceneTlas => _scene?.TlasSrv ?? uint.MaxValue;
}
