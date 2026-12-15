using System.Numerics;
using SPainter.App.Services;
using SPainter.Application.Painting;
using SPainter.Engine;
using SPainter.Rendering;

namespace SPainter.App.Viewport;

/// <summary>Stencil and clone: what the brush paints with when it is not one color.</summary>
public sealed partial class ViewportControl
{
    ScreenSource? _source;
    Vector2? _clonePoint;

    void SetCloneSource(Vector2 pos)
    {
        _clonePoint = pos;
        Session?.ReportStatus("Clone source set. Now paint where it should appear.");
    }

    /// <summary>Builds the source for the stroke that starts at <paramref name="start"/>. False = the stroke must not start.</summary>
    bool PrepareSource(Vector2 start)
    {
        _source?.Dispose();
        _source = null;
        var brush = AppServices.Brush;
        if (Is2D || _renderer == null) return brush.CurrentTool != PaintTool.Clone;
        if (brush.CurrentTool == PaintTool.Clone)
        {
            if (_clonePoint is not { } from) { Session!.ReportStatus("Clone: Ctrl+click the spot to copy from first."); return false; }
            var w = Math.Max(1, (int)(Bounds.Width * Scale));
            var h = Math.Max(1, (int)(Bounds.Height * Scale));
            _source = _gpu!.Engine.CaptureSource(w, h, CaptureView(ViewMode.BaseColor, w, h), CaptureView(ViewMode.Roughness, w, h), CaptureView(ViewMode.Metallic, w, h));
            // The capture covers the screen; shifted so the source point lands under the start of the stroke.
            var offset = (start - from) / h * 2;
            _source.Center = new Vector2(offset.X, -offset.Y);
        }
        else if (brush.CurrentTool != PaintTool.Erase && brush.Stencil.Length > 0)
        {
            _source = _gpu!.Engine.ImageSource(brush.Stencil);
            if (_source == null) return true;
            _source.Center = new Vector2((float)brush.StencilX, (float)brush.StencilY);
            _source.Half = new Vector2(_source.Aspect, 1) * (float)brush.StencilScale;
        }
        if (_source != null) _source.TanHalfFov = MathF.Tan(_renderer.Camera.FovY * 0.5f);
        return true;
    }

    /// <summary>One channel of the current view, unlit and without tone mapping, as RGBA.</summary>
    byte[] CaptureView(ViewMode view, int width, int height)
    {
        var (oldView, exposure, tone) = (Settings.View, Settings.Exposure, Settings.Tonemapper);
        (Settings.View, Settings.Exposure, Settings.Tonemapper) = (view, 0, Tonemapper.None);
        try
        {
            _renderer!.Draws = _gpu!.BuildDraws(Session!.Project);
            _renderer.Environment = _gpu.Environment;
            _renderer.Ground = null;
            var rgba = _renderer.RenderToRgba(width, height);
            for (var i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
            return rgba;
        }
        finally { (Settings.View, Settings.Exposure, Settings.Tonemapper) = (oldView, exposure, tone); }
    }

    /// <summary>Scripted clone (MCP): copy from one viewport point to a stroke.</summary>
    public string ScriptClone(float fromX, float fromY, IReadOnlyList<(float X, float Y, float Pressure)> points)
    {
        if (_gpu == null || _renderer == null || Session == null) return "The viewport is not ready yet.";
        var w = (float)(Bounds.Width * Scale); var h = (float)(Bounds.Height * Scale);
        var brush = AppServices.Brush;
        var tool = brush.Tool;
        brush.Tool = PaintTool.Clone;
        _clonePoint = new Vector2(fromX * w, fromY * h);
        try { return ScriptStroke(points, false); }
        finally { brush.Tool = tool; }
    }
}
