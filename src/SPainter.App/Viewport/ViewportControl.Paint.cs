using SPainter.Core.Parameters;
using SPainter.Core.Config;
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
        if (AppServices.IsBaking || !PaintToolActive || !p.Properties.IsLeftButtonPressed || _gpu == null || _renderer == null || Session == null) return false;
        var brush = AppServices.Brush;
        var pos = ToPixels(e.GetPosition(this));
        switch (brush.CurrentTool)
        {
            case PaintTool.Picker: PickColor(pos); return true;
            case PaintTool.Fill: FillAt(pos); return true;
            case PaintTool.Object:
                if (e.ClickCount != 2 || !ResetTilt(pos)) { ObjectPressed(pos); e.Pointer.Capture(this); }
                return true;
            case PaintTool.Clone when e.KeyModifiers.HasFlag(KeyModifiers.Control): SetCloneSource(pos); return true;
        }
        if (!PrepareSource(pos)) return true;
        if (!BeginStroke()) return true;
        _painting = true;
        _smudgeFrom = null;
        _erasing = brush.CurrentTool == PaintTool.Erase;
        if (brush.CurrentTool == PaintTool.Particles) { e.Pointer.Capture(this); ParticlesPressed(pos, Pressure(p)); return true; }
        _paintPos = _smoothed = pos;
        _carry = float.MaxValue; // first sample paints at once
        e.Pointer.Capture(this);
        PaintTo(pos, Pressure(p));
        return true;
    }

    void PaintMoved(PointerEventArgs e)
    {
        var pos = e.GetPosition(this);
        BrushCursorMoved?.Invoke(PaintToolActive && AppServices.Brush.CurrentTool != PaintTool.Object ? pos : null, AppServices.Brush.Size / 2 / Scale);
        if (_dragObject != null) ObjectDragged(ToPixels(pos));
        if (!_painting) return;
        var p = e.GetCurrentPoint(this);
        if (AppServices.Brush.CurrentTool == PaintTool.Particles) { ParticlesMoved(ToPixels(pos), Pressure(p)); return; }
        foreach (var pt in e.GetIntermediatePoints(this)) PaintTo(ToPixels(pt.Position), Pressure(pt));
        if (e.GetIntermediatePoints(this).Count == 0) PaintTo(ToPixels(pos), Pressure(p));
    }

    bool PaintReleased(PointerReleasedEventArgs e)
    {
        if (_dragObject != null) { e.Pointer.Capture(null); ObjectReleased(); return true; }
        if (!_painting || e.InitialPressMouseButton != MouseButton.Left) return false;
        _painting = false;
        e.Pointer.Capture(null);
        if (_spray != null) return true; // the particles run on and end the stroke themselves
        EndStroke(_erasing ? "Erase Stroke" : "Paint Stroke");
        return true;
    }

    void PaintCaptureLost()
    {
        ObjectReleased();
        if (!_painting) return;
        _painting = false;
        if (_spray != null) return;
        EndStroke(_erasing ? "Erase Stroke" : "Paint Stroke");
    }

    Vector3? _smudgeFrom;

    /// <summary>Lazy mouse: the brush is pulled behind the cursor on a string of this length.</summary>
    public static Vector2 Leash(Vector2 brush, Vector2 cursor, float length)
    {
        var away = cursor - brush;
        var distance = away.Length();
        return distance <= length ? brush : cursor - away / distance * length;
    }

    /// <summary>Scripted stroke (MCP): points in normalized viewport coordinates (0..1, top-left), with pressure.</summary>
    public string ScriptStroke(IReadOnlyList<(float X, float Y, float Pressure)> points, bool erase)
    {
        if (_gpu == null || _renderer == null || Session == null) return "The viewport is not ready yet.";
        if (points.Count == 0) return "No points.";
        if (points.Count > 0 && !PrepareSource(new Vector2(points[0].X * (float)(Bounds.Width * Scale), points[0].Y * (float)(Bounds.Height * Scale)))) return "Set a clone source first.";
        if (!BeginStroke()) return "Nothing to paint on: select a paint layer or a paint mask first.";
        _erasing = erase;
        _smudgeFrom = null;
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

    /// <summary>Scripted stroke (MCP) in UV coordinates of the active texture set (v up); no camera involved.</summary>
    public string ScriptUvStroke(IReadOnlyList<(float X, float Y, float Pressure)> points, bool erase)
    {
        if (_gpu == null || Session == null) return "The viewport is not ready yet.";
        if (points.Count == 0) return "No points.";
        if (!BeginStroke()) return "Nothing to paint on: select a paint layer or a paint mask first.";
        var brush = AppServices.Brush.ToSettings();
        var radius = brush.Size / 2048f; // brush size = diameter in texels of a 1K map
        var step = Math.Max(1e-4f, brush.Spacing * radius * 2);
        var dabs = new List<BrushDab>();
        void Add(Vector2 uv, float pressure) => dabs.Add(new BrushDab(new Vector3(uv, 0), radius * (brush.PressureSize ? pressure : 1), brush.Flow * (brush.PressureFlow ? pressure : 1), 0));
        var last = new Vector2(points[0].X, points[0].Y);
        Add(last, points[0].Pressure);
        foreach (var p in points.Skip(1))
        {
            var next = new Vector2(p.X, p.Y);
            var count = (int)Math.Ceiling(Vector2.Distance(last, next) / step);
            for (var i = 1; i <= count; i++) Add(Vector2.Lerp(last, next, (float)i / count), p.Pressure);
            last = next;
        }
        _gpu.Engine.StrokeDabs(dabs.ToArray(), AppServices.Brush.ToMaterial(erase) with { UvSpace = true }, default);
        EndStroke(erase ? "MCP: Erase UV" : "MCP: Paint UV");
        return $"UV stroke with {points.Count} points on '{Session.PaintTarget?.Name}'.";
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

    /// <summary>Prepares the next stroke while idle, so that pressing the brush starts at once.</summary>
    void WarmStroke()
    {
        var tool = AppServices.Brush.CurrentTool;
        if (_painting || _spray != null || AppServices.IsBaking || tool is PaintTool.Object or PaintTool.Picker) return;
        var target = Session?.PaintTarget;
        _gpu?.Engine.PrepareStroke(target, target == null ? null : Project.SetOf(target), tool != PaintTool.Navigate);
    }

    bool BeginStroke()
    {
        ParticlesFinish(); // drops of the last stroke that are still running
        var target = Session!.PaintTarget;
        if (target == null || Project.SetOf(target) is not { } set)
        {
            Session.ReportStatus("Nothing to paint on: select a paint layer, or a paint mask (Properties > Mask > Add Effect > Paint).");
            return false;
        }
        ToolMemory.Flush(); // a brush change made just before belongs below this stroke in the history
        _gpu!.Engine.BeginStroke(target, set);
        return true;
    }

    void EndStroke(string label)
    {
        FlushDabs(); // what has not reached a frame yet
        var (before, after, target) = _gpu!.Engine.EndStroke();
        if (after.Count > 0) Session!.Bus.Execute(new PaintStrokeCommand(target, _gpu.Engine, MaterialEngine.TileSize, before, after, label));
        RequestFrame();
    }

    /// <summary>Lazy mouse, then dabs every spacing along the path from the last dab.</summary>
    void PaintTo(Vector2 target, float pressure)
    {
        var brush = AppServices.Brush.ToSettings();
        var smoothing = Math.Clamp(brush.Smoothing, 0, 0.95f);
        _smoothed = Leash(_smoothed, target, smoothing * smoothing * AppConfig.Behavior.Brush.LazyRadius * (float)Scale);
        var sizePx = brush.Size * (brush.PressureSize ? pressure : 1);
        var smudge = AppServices.Brush.CurrentTool == PaintTool.Smudge;
        // Smudging pulls from the previous dab, so the dabs must overlap; every one is its own pass.
        var step = Math.Max(1f, smudge ? brush.Size * 0.15f : brush.Spacing * brush.Size);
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
        foreach (var s in samples) _pending.Add((s.Pos, s.Size, pressure, _strokeAngle));
        RedrawStroke();
    }

    /// <summary>Dab positions collected from the pointer since the last frame.</summary>
    readonly List<(Vector2 Pos, float Size, float Pressure, float Angle)> _pending = [];

    /// <summary>
    /// Paints the collected positions with one ray query and one dab pass. A fast mouse delivers dozens of positions per
    /// frame; each on its own would wait for the graphics card again.
    /// </summary>
    void FlushDabs()
    {
        if (_pending.Count == 0 || _gpu == null) return;
        var brush = AppServices.Brush.ToSettings();
        var smudge = AppServices.Brush.CurrentTool == PaintTool.Smudge;
        var samples = _pending.ToArray();
        _pending.Clear();
        var w = (float)(Bounds.Width * Scale); var h = (float)(Bounds.Height * Scale);
        if (Is2D)
        {
            var uvDabs = samples.Select(sm =>
            {
                var uv = ScreenToUv(sm.Pos);
                var r = sm.Size * 0.5f * (1 + (_rng.NextSingle() * 2 - 1) * brush.SizeJitter) / (h * Settings.UvZoom);
                var ang = (brush.FollowStroke ? -sm.Angle : 0) + (_rng.NextSingle() * 2 - 1) * MathF.PI * brush.AngleJitter;
                return new BrushDab(new Vector3(uv, 0), Math.Max(r, 1e-5f), brush.Flow * (brush.PressureFlow ? sm.Pressure : 1), ang);
            }).ToArray();
            _gpu.Engine.StrokeDabs(uvDabs, AppServices.Brush.ToMaterial(_erasing) with { UvSpace = true }, default);
            RedrawOtherView();
            return;
        }
        var cam = _renderer!.Camera;
        var rays = samples.Select(s => { var (o, dir) = cam.Ray(s.Pos.X, s.Pos.Y, w, h); return new PickRequest(o, dir); }).ToArray();
        var hits = _gpu.Engine.Pick(rays);
        var dabs = new List<BrushDab>();
        var (bmin, bmax) = Session!.Project.Mesh.Model.Bounds();
        var center = (bmin + bmax) * 0.5f;
        var axis = AppServices.Brush.SymmetryAxis;
        for (var i = 0; i < hits.Length; i++)
        {
            if (!hits[i].Hit) continue;
            var pxRadius = samples[i].Size * 0.5f * (1 + (_rng.NextSingle() * 2 - 1) * brush.SizeJitter);
            var worldPerPixel = 2 * hits[i].Distance * MathF.Tan(cam.FovY * 0.5f) / h;
            var angle = (brush.FollowStroke ? samples[i].Angle : 0) + (_rng.NextSingle() * 2 - 1) * MathF.PI * brush.AngleJitter;
            var dab = new BrushDab(hits[i].Position, Math.Max(pxRadius * worldPerPixel, 1e-5f), brush.Flow * (brush.PressureFlow ? samples[i].Pressure : 1), angle);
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
        if (smudge)
        {
            var material = AppServices.Brush.ToMaterial(false);
            foreach (var dab in dabs.Take(1).Concat(axis == SymmetryAxis.None ? dabs.Skip(1) : dabs.Where((_, i) => i > 0 && i % 2 == 0)))
            {
                if (_smudgeFrom is { } last)
                    _gpu.Engine.StrokeDabs([dab], material with { Smudge = dab.Center - last }, new StrokeCamera(cam.Position, right, up, fwd));
                _smudgeFrom = dab.Center;
            }
            RedrawOtherView();
            return;
        }
        _gpu.Engine.StrokeDabs(dabs.ToArray(), AppServices.Brush.ToMaterial(_erasing) with { Source = _erasing ? null : _source }, new StrokeCamera(cam.Position, right, up, fwd));
        RedrawOtherView();
    }

    /// <summary>This view is being drawn right now; the other one has to follow.</summary>
    void RedrawOtherView() => (Is2D ? AppServices.Viewport : AppServices.UvView)?.RequestFrame();

    /// <summary>A stroke shows in both views at once.</summary>
    void RedrawStroke()
    {
        AppServices.Viewport?.RequestFrame();
        AppServices.UvView?.RequestFrame();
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
        var (rough, metal, specular) = _gpu.Engine.SampleMaterial(set, hit.Uv);
        AppServices.Brush.Roughness = Math.Round(rough, 3);
        if (Session.Project.Workflow == MaterialWorkflow.Specular)
        {
            AppServices.Brush.SpecularHex = new ColorRgba(specular.X, specular.Y, specular.Z).ToSrgbHex()[..7];
            Session.ReportStatus($"Picked {AppServices.Brush.ColorHex}, specular {AppServices.Brush.SpecularHex}, smoothness {1 - rough:0.##}");
            return;
        }
        AppServices.Brush.Metallic = Math.Round(metal, 3);
        Session.ReportStatus($"Picked {AppServices.Brush.ColorHex}, roughness {rough:0.##}, metallic {metal:0.##}");
    }
}
