using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using SPainter.App.Services;
using SPainter.Application.Painting;
using SPainter.Core.Commands;
using SPainter.Core.Document;
using SPainter.Engine;

namespace SPainter.App.Viewport;

/// <summary>
/// Paint input: pointer samples (with pen pressure) are spaced along the screen path, picked on the GPU in one batch,
/// turned into world-space dabs (plus symmetry copies) and sent to the engine. Release ends the stroke and puts one
/// undo step on the bus. Fill and color picker are single clicks.
/// </summary>
public sealed partial class ViewportControl
{
    bool _painting, _erasing;
    Vector2 _paintPos, _smoothed;
    float _carry;
    float _strokeAngle;
    readonly Random _rng = new();

    /// <summary>Raised with the cursor position (control coordinates) and brush radius in pixels, or null to hide it.</summary>
    public event Action<Point?, double>? BrushCursorMoved;

    bool PaintToolActive => AppServices.Brush.CurrentTool != PaintTool.Navigate;

    double Scale => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

    /// <summary>Returns true when the press was used by a paint tool.</summary>
    bool PaintPressed(PointerPressedEventArgs e)
    {
        var p = e.GetCurrentPoint(this);
        if (!PaintToolActive || !p.Properties.IsLeftButtonPressed || e.KeyModifiers.HasFlag(KeyModifiers.Alt) || _gpu == null || _renderer == null || Session == null) return false;
        var brush = AppServices.Brush;
        var pos = ToPixels(e.GetPosition(this));
        switch (brush.CurrentTool)
        {
            case PaintTool.Picker: PickColor(pos); return true;
            case PaintTool.Fill: FillAt(pos); return true;
        }
        if (!BeginStroke()) return true;
        _painting = true;
        _erasing = brush.CurrentTool == PaintTool.Erase;
        _paintPos = _smoothed = pos;
        _carry = float.MaxValue; // first sample paints at once
        e.Pointer.Capture(this);
        PaintTo(pos, Pressure(p));
        return true;
    }

    void PaintMoved(PointerEventArgs e)
    {
        var pos = e.GetPosition(this);
        BrushCursorMoved?.Invoke(PaintToolActive ? pos : null, AppServices.Brush.Size / 2 / Scale);
        if (!_painting) return;
        var p = e.GetCurrentPoint(this);
        foreach (var pt in e.GetIntermediatePoints(this)) PaintTo(ToPixels(pt.Position), Pressure(pt));
        if (e.GetIntermediatePoints(this).Count == 0) PaintTo(ToPixels(pos), Pressure(p));
    }

    bool PaintReleased(PointerReleasedEventArgs e)
    {
        if (!_painting) return false;
        _painting = false;
        e.Pointer.Capture(null);
        EndStroke(_erasing ? "Erase Stroke" : "Paint Stroke");
        return true;
    }

    /// <summary>Scripted stroke (MCP): points in normalized viewport coordinates (0..1, top-left), with pressure.</summary>
    public string ScriptStroke(IReadOnlyList<(float X, float Y, float Pressure)> points, bool erase)
    {
        if (_gpu == null || _renderer == null || Session == null) return "The viewport is not ready yet.";
        if (points.Count == 0) return "No points.";
        if (!BeginStroke()) return "Nothing to paint on: select a paint layer or a paint mask first.";
        _erasing = erase;
        var w = (float)(Bounds.Width * Scale); var h = (float)(Bounds.Height * Scale);
        var first = new Vector2(points[0].X * w, points[0].Y * h);
        _paintPos = _smoothed = first;
        _carry = float.MaxValue;
        // Smoothing off for scripted strokes: the caller gives the exact path.
        var keep = AppServices.Brush.Smoothing;
        AppServices.Brush.Smoothing = 0;
        try { foreach (var p in points) PaintTo(new Vector2(p.X * w, p.Y * h), p.Pressure); }
        finally { AppServices.Brush.Smoothing = keep; }
        EndStroke(erase ? "MCP: Erase Stroke" : "MCP: Paint Stroke");
        return $"Stroke with {points.Count} points on '{Session.PaintTarget?.Name}'.";
    }

    /// <summary>Scripted fill (MCP) at a normalized viewport point.</summary>
    public string ScriptFill(float x, float y)
    {
        if (_gpu == null || _renderer == null || Session == null) return "The viewport is not ready yet.";
        var w = (float)(Bounds.Width * Scale); var h = (float)(Bounds.Height * Scale);
        var hit = PickAt(new Vector2(x * w, y * h));
        if (!hit.Hit) return "Nothing under that point.";
        FillAt(new Vector2(x * w, y * h));
        return $"Filled {AppServices.Brush.FillMode} at part {hit.Part}.";
    }

    Vector2 ToPixels(Point p) => new((float)(p.X * Scale), (float)(p.Y * Scale));

    static float Pressure(PointerPoint p) => p.Pointer.Type == PointerType.Pen ? Math.Clamp(p.Properties.Pressure, 0.02f, 1f) : 1f;

    bool BeginStroke()
    {
        var target = Session!.PaintTarget;
        if (target == null || Project.SetOf(target) is not { } set)
        {
            Session.ReportStatus("Nothing to paint on: select a paint layer, or a paint mask (Properties > Mask > Add Effect > Paint).");
            return false;
        }
        _gpu!.Engine.BeginStroke(target, set);
        return true;
    }

    void EndStroke(string label)
    {
        var (before, after, target) = _gpu!.Engine.EndStroke();
        if (after.Count > 0) Session!.Bus.Execute(new PaintStrokeCommand(target, _gpu.Engine, MaterialEngine.TileSize, before, after, label));
        RequestFrame();
    }

    /// <summary>Lazy mouse, then dabs every spacing along the path from the last dab.</summary>
    void PaintTo(Vector2 target, float pressure)
    {
        var brush = AppServices.Brush.ToSettings();
        var smoothing = Math.Clamp(brush.Smoothing, 0, 0.95f);
        _smoothed = Vector2.Lerp(_smoothed, target, 1 - smoothing);
        var sizePx = brush.Size * (brush.PressureSize ? pressure : 1);
        var step = Math.Max(1f, brush.Spacing * brush.Size);
        var samples = new List<(Vector2 Pos, float Size)>();
        var from = _paintPos;
        var to = _smoothed;
        var len = Vector2.Distance(from, to);
        if (_carry == float.MaxValue) { samples.Add((to, sizePx)); _carry = 0; _paintPos = to; }
        else if (len > 0)
        {
            var dir = (to - from) / len;
            _strokeAngle = MathF.Atan2(dir.Y, dir.X);
            var d = step - _carry;
            while (d <= len) { samples.Add((from + dir * d, sizePx)); d += step; }
            _carry = len - (d - step);
            _paintPos = to;
        }
        if (samples.Count == 0) return;
        var w = (float)(Bounds.Width * Scale); var h = (float)(Bounds.Height * Scale);
        if (Is2D)
        {
            var uvDabs = samples.Select(sm =>
            {
                var uv = ScreenToUv(sm.Pos);
                var r = sm.Size * 0.5f * (1 + (_rng.NextSingle() * 2 - 1) * brush.SizeJitter) / (h * Settings.UvZoom);
                var ang = (brush.FollowStroke ? -_strokeAngle : 0) + (_rng.NextSingle() * 2 - 1) * MathF.PI * brush.AngleJitter;
                return new BrushDab(new Vector3(uv, 0), Math.Max(r, 1e-5f), brush.Flow * (brush.PressureFlow ? pressure : 1), ang);
            }).ToArray();
            _gpu!.Engine.StrokeDabs(uvDabs, AppServices.Brush.ToMaterial(_erasing) with { UvSpace = true }, default);
            RequestFrame();
            return;
        }
        var cam = _renderer!.Camera;
        var rays = samples.Select(s => { var (o, dir) = cam.Ray(s.Pos.X, s.Pos.Y, w, h); return new PickRequest(o, dir); }).ToArray();
        var hits = _gpu!.Engine.Pick(rays);
        var dabs = new List<BrushDab>();
        var (bmin, bmax) = Session!.Project.Mesh.Model.Bounds();
        var center = (bmin + bmax) * 0.5f;
        var axis = AppServices.Brush.SymmetryAxis;
        var flow = brush.Flow * (brush.PressureFlow ? pressure : 1);
        for (var i = 0; i < hits.Length; i++)
        {
            if (!hits[i].Hit) continue;
            var pxRadius = samples[i].Size * 0.5f * (1 + (_rng.NextSingle() * 2 - 1) * brush.SizeJitter);
            var worldPerPixel = 2 * hits[i].Distance * MathF.Tan(cam.FovY * 0.5f) / h;
            var angle = (brush.FollowStroke ? _strokeAngle : 0) + (_rng.NextSingle() * 2 - 1) * MathF.PI * brush.AngleJitter;
            var dab = new BrushDab(hits[i].Position, Math.Max(pxRadius * worldPerPixel, 1e-5f), flow, angle);
            dabs.Add(dab);
            if (axis != SymmetryAxis.None)
            {
                var m = dab.Center;
                m = axis switch { SymmetryAxis.X => m with { X = 2 * center.X - m.X }, SymmetryAxis.Y => m with { Y = 2 * center.Y - m.Y }, _ => m with { Z = 2 * center.Z - m.Z } };
                dabs.Add(dab with { Center = m, Angle = -dab.Angle });
            }
        }
        if (dabs.Count == 0) return;
        var (right, up, fwd) = cam.Axes();
        _gpu.Engine.StrokeDabs(dabs.ToArray(), AppServices.Brush.ToMaterial(_erasing), new StrokeCamera(cam.Position, right, up, fwd));
        RequestFrame();
    }

    PickResult PickAt(Vector2 pos)
    {
        if (Is2D) return _gpu!.Engine.PickUv(Session!.ActiveTextureSet, ScreenToUv(pos));
        var w = (float)(Bounds.Width * Scale); var h = (float)(Bounds.Height * Scale);
        var (o, d) = _renderer!.Camera.Ray(pos.X, pos.Y, w, h);
        return _gpu!.Engine.Pick([new PickRequest(o, d)])[0];
    }

    void FillAt(Vector2 pos)
    {
        var hit = PickAt(pos);
        if (!hit.Hit) return;
        var brush = AppServices.Brush;
        var scope = brush.FillMode switch { FillMode.Part => FillScope.Part, FillMode.Triangle => FillScope.Triangle, FillMode.TextureSet => FillScope.TextureSet, _ => FillScope.Island };
        if (!BeginStroke()) return;
        _gpu!.Engine.StrokeFill(scope, hit, brush.ToMaterial(false));
        EndStroke($"Fill {scope}");
    }

    void PickColor(Vector2 pos)
    {
        var hit = PickAt(pos);
        if (!hit.Hit) return;
        var slot = Is2D ? Session!.ActiveTextureSet.Name : _gpu!.Engine.MaterialAt(hit);
        if (slot == null) return;
        var set = Session!.Project.ActiveSets.FirstOrDefault(s => s.Name.Equals(slot, StringComparison.OrdinalIgnoreCase));
        if (set == null) return;
        AppServices.Brush.SetPickedColor(_gpu!.Engine.SampleColor(set, hit.Uv));
        Session.ReportStatus($"Picked color {AppServices.Brush.ColorHex}");
    }

    /// <summary>Tool shortcuts: N navigate, B paint, E erase, G fill, I picker, [ ] size.</summary>
    bool PaintKey(KeyEventArgs e)
    {
        var b = AppServices.Brush;
        if (Shortcuts.Matches("tool.navigate", e)) b.Tool = PaintTool.Navigate;
        else if (Shortcuts.Matches("tool.paint", e)) b.Tool = PaintTool.Paint;
        else if (Shortcuts.Matches("tool.erase", e)) b.Tool = PaintTool.Erase;
        else if (Shortcuts.Matches("tool.fill", e)) b.Tool = PaintTool.Fill;
        else if (Shortcuts.Matches("tool.picker", e)) b.Tool = PaintTool.Picker;
        else if (Shortcuts.Matches("brush.smaller", e)) b.Size = Math.Max(1, b.Size / 1.15);
        else if (Shortcuts.Matches("brush.bigger", e)) b.Size = Math.Min(500, b.Size * 1.15);
        else return false;
        return true;
    }
}
