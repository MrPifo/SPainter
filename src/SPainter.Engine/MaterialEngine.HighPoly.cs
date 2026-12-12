using SPainter.Rendering;

namespace SPainter.Engine;

/// <summary>High-poly source for mesh-map bakes (normal, height, AO, thickness, curvature, ID).</summary>
public sealed partial class MaterialEngine
{
    HighPolyBake? _highPoly;
    GpuModel? _highModel;
    RayScene? _highScene;

    /// <summary>Set to bake from a high poly; null bakes from the low poly. Takes effect with the next bake.</summary>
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

    void DisposeHighPoly() { _highScene?.Dispose(); _highModel?.Dispose(); }
}
