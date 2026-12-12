using SPainter.Rendering;

namespace SPainter.Engine;

/// <summary>High-poly source for mesh-map bakes (normal, height, AO, thickness, curvature, ID).</summary>
public sealed partial class MaterialEngine
{
    HighPolyBake? _highPoly;
    GpuModel? _highModel;
    RayScene? _highScene;

    /// <summary>Set to bake from a high poly; null bakes from the low poly. Changing it re-bakes all sets.</summary>
    public HighPolyBake? HighPoly
    {
        get => _highPoly;
        set
        {
            if (value == _highPoly) return;
            if (value?.Model != _highPoly?.Model)
            {
                _gpu.Queue.Flush();
                _highScene?.Dispose(); _highModel?.Dispose();
                _highScene = null; _highModel = null;
            }
            _highPoly = value;
        }
    }

    RayScene? HighPolyScene()
    {
        if (_highPoly == null) return null;
        if (_highScene == null)
        {
            _highModel = new GpuModel(_gpu, _highPoly.Model);
            _highScene = _highModel.Parts.Count > 0 ? new RayScene(_gpu, _highModel) : null;
        }
        return _highScene;
    }

    /// <summary>Identity of what the attribute bake depends on (model, high poly, settings).</summary>
    string BakeKey() => $"{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_model!.Source)}|{(_highPoly == null ? "low" : $"{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_highPoly.Model)}|{_highPoly.Front}|{_highPoly.Rear}|{_highPoly.AoSamples}|{_highPoly.AoDistance}")}|{Bake.AoSamples}|{Bake.AoDistance}|{Bake.CurvatureRadius}|{Bake.AoBias}|{Bake.AoUniform}|{Bake.IgnoreBackfaces}|{Bake.CurvatureGain}|{Bake.Smooth}";

    /// <summary>Forces a new attribute bake of every set on the next update.</summary>
    public void Rebake() { foreach (var m in _sets.Values) m.BakedFor = null; }

    void DisposeHighPoly() { _highScene?.Dispose(); _highModel?.Dispose(); }
}
