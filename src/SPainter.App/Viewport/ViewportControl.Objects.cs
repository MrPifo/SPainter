using System.Numerics;
using SPainter.App.Services;
using SPainter.App.ViewModels;
using SPainter.Application.Library;
using SPainter.Application.Painting;
using SPainter.Core.Commands;
using SPainter.Core.Document;
using SPainter.Engine;

namespace SPainter.App.Viewport;

/// <summary>Handles of the selected object in control coordinates: the dot to move it, the arrow tips, the dot to size and turn it,
/// the end of the projection direction (to tilt it) and the projector as one line.</summary>
public sealed record ObjectGizmo(Avalonia.Point Center, Avalonia.Point Handle, Avalonia.Point Across, Avalonia.Point Up, Avalonia.Point Tilt, IReadOnlyList<Avalonia.Point> Projector);
/// <summary>Object tool: click places a shape or decal, drag moves it; with the Path shape every click adds a point.</summary>
public sealed partial class ViewportControl
{
    SurfaceObject? _dragObject;
    int _dragPoint;
    bool _dragStarted;
    Vector3 _dragOffset;

    /// <summary>Surface under a normalized viewport point (MCP).</summary>
    public (Vector3 Position, Vector3 Normal, string? Set)? PickSurface(float x, float y)
    {
        if (_gpu == null || _renderer == null || Session == null || Is2D) return null;
        var hit = PickAt(new Vector2(x * (float)(Bounds.Width * Scale), y * (float)(Bounds.Height * Scale)));
        return hit.Hit ? (hit.Position, hit.Normal, _gpu.Engine.MaterialAt(hit)) : null;
    }

    #region Handles of the selected object: move freely or along one axis of the surface, size and turn
    const int HandleDrag = -2, AxisDrag = -3, TiltDrag = -4;
    const float TiltPerPixel = 0.4f * MathF.PI / 180, MaxTilt = 80 * MathF.PI / 180;
    Vector3 _dragNormal, _dragSurface;
    bool _dragTilted;
    const float ArrowLength = 64;
    Vector2 _axisDirection, _axisStartMouse, _axisStartCenter;
    float _handleStartSize, _handleStartRotation, _handleStartAngle, _handleStartLength;
    (Vector2 Center, Vector2 Handle, Vector2 Across, Vector2 Up, Vector2 Tilt, Vector2[] Projector)? _gizmo;
    /// <summary>Null when no object shows handles.</summary>
    public event Action<ObjectGizmo?>? GizmoChanged;
    /// <summary>Frame around the selected object in control coordinates, with every tool; null when nothing is selected.</summary>
    public event Action<IReadOnlyList<Avalonia.Point>?>? OutlineChanged;
    const int OutlineSteps = 12;
    (SurfaceObject Object, Placement Place, float W, float H, float Rotation) _outlineKey;
    Vector3[] _outline = [];

    void UpdateGizmo()
    {
        UpdateOutline();
        _gizmo = null;
        if (!Is2D && AppServices.Brush.CurrentTool == PaintTool.Object && Session?.ActiveObject is { } obj && obj.Parameters.Get<string>("shape") != SurfaceObject.Path)
        {
            var normal = Vector3.Normalize(obj.Placement.Normal);
            var at = obj.Placement.Position;
            var (halfW, halfH) = HalfSize(obj);
            // The corner of the object, so that it stays clear of the arrows.
            var (right, up) = MaterialEngine.ObjectAxes(normal, obj.Parameters.GetFloat("rotation"));
            var corner = right * halfW + up * halfH;
            // The arrows ignore the rotation: sideways and upwards on the surface, for lining things up.
            var (across, upward) = MaterialEngine.ObjectAxes(normal, 0);
            if (ToScreen(at) is { } c && ToScreen(at + corner) is { } h && ArrowTip(c, at, across) is { } x && ArrowTip(c, at, upward) is { } y)
                _gizmo = (c, h, x, y, TiltPoint(c, at, normal, MathF.Max(halfW, halfH)), Projector(at, normal, right * halfW, up * halfH));
        }
        GizmoChanged?.Invoke(_gizmo is { } g ? new ObjectGizmo(Point(g.Center), Point(g.Handle), Point(g.Across), Point(g.Up), Point(g.Tilt), [.. g.Projector.Select(Point)]) : null);
        Avalonia.Point Point(Vector2 v) => new(v.X / Scale, v.Y / Scale);
    }

    /// <summary>Half width and height of what the object draws, in model units (as in shaders/objects.hlsl).</summary>
    (float W, float H) HalfSize(SurfaceObject obj)
    {
        var halfW = obj.Parameters.GetFloat("size") * Diagonal * 0.5f;
        var thick = obj.Parameters.GetFloat("width") * halfW;
        return (halfW, obj.Parameters.Get<string>("shape") switch
        {
            SurfaceObject.Line => thick,
            SurfaceObject.Arrow => thick * 3,
            _ => halfW * obj.Parameters.GetFloat("stretch"),
        });
    }

    void UpdateOutline()
    {
        var obj = Is2D ? null : Session?.ActiveObject;
        if (obj == null || _gpu == null) { OutlineChanged?.Invoke(null); return; }
        var (halfW, halfH) = HalfSize(obj);
        var key = (obj, obj.Placement, halfW, halfH, obj.Parameters.GetFloat("rotation"));
        if (key != _outlineKey) (_outlineKey, _outline) = (key, OutlineOf(obj, halfW, halfH));
        var points = _outline.Select(ToScreen).OfType<Vector2>().Select(p => new Avalonia.Point(p.X / Scale, p.Y / Scale)).ToList();
        OutlineChanged?.Invoke(points.Count > 1 ? points : null);
    }

    /// <summary>The border of the object laid onto the surface; a path is its own line.</summary>
    Vector3[] OutlineOf(SurfaceObject obj, float halfW, float halfH)
    {
        if (obj.Parameters.Get<string>("shape") == SurfaceObject.Path) return [.. obj.Placement.Points.Select(p => p.Position)];
        var normal = Vector3.Normalize(obj.Placement.Normal);
        var (right, up) = MaterialEngine.ObjectAxes(normal, obj.Parameters.GetFloat("rotation"));
        Vector2[] corners = [new(1, 1), new(-1, 1), new(-1, -1), new(1, -1)];
        var flat = new List<Vector3>();
        for (var c = 0; c < 4; c++)
            for (var i = 0; i < OutlineSteps; i++)
            {
                var at = Vector2.Lerp(corners[c], corners[(c + 1) % 4], (float)i / OutlineSteps);
                flat.Add(obj.Placement.Position + right * at.X * halfW + up * at.Y * halfH);
            }
        flat.Add(flat[0]);
        var reach = MathF.Max(halfW, halfH);
        var hits = _gpu!.Engine.Pick(flat.Select(p => new PickRequest(p + normal * reach, -normal)).ToArray());
        return [.. flat.Select((p, i) => hits[i].Hit && hits[i].Distance < reach * 2 ? hits[i].Position : p)];
    }

    /// <summary>End of the projection direction; seen head on it is pushed aside, so that it can still be grabbed.</summary>
    Vector2 TiltPoint(Vector2 center, Vector3 at, Vector3 normal, float size)
    {
        var end = ToScreen(at + normal * size * 3) ?? center;
        var away = end - center;
        var shortest = (ArrowLength + 26) * (float)Scale; // clear of the frame and the arrows
        if (away.Length() >= shortest) return end;
        return center + (away.LengthSquared() > 4 ? Vector2.Normalize(away) : Vector2.Normalize(new Vector2(-1, 1))) * shortest;
    }

    /// <summary>The frame the decal is projected from, with its edges down to the surface and a tick at the top.</summary>
    Vector2[] Projector(Vector3 at, Vector3 normal, Vector3 right, Vector3 up)
    {
        var lift = normal * MathF.Max(right.Length(), up.Length());
        Vector3 a = at - right + up, b = at + right + up, c = at + right - up, d = at - right - up;
        Vector3[] line = [a, a + lift, at + up * 1.3f + lift, b + lift, b, b + lift, c + lift, c, c + lift, d + lift, d, d + lift, a + lift];
        return [.. line.Select(ToScreen).OfType<Vector2>()];
    }

    /// <summary>Normal of the surface under the object (its own direction may be tilted against it), null when that cannot be told.</summary>
    Vector3? SurfaceNormal(SurfaceObject obj)
    {
        var at = obj.Placement.Position;
        var normal = Vector3.Normalize(obj.Placement.Normal);
        var eye = _renderer!.Camera.Position;
        // As seen on the screen first, which works for any tilt; from behind the model along the own direction.
        var hits = _gpu!.Engine.Pick([new PickRequest(eye, Vector3.Normalize(at - eye)), new PickRequest(at + normal * Diagonal * 0.01f, -normal)]);
        foreach (var hit in hits)
            if (hit.Hit && Vector3.Distance(hit.Position, at) < Diagonal * 0.01f) return Vector3.Normalize(hit.Normal);
        return null;
    }

    /// <summary>A direction that was set by hand stays; one that lies on the surface keeps following it.</summary>
    Vector3 MovedNormal(Vector3 surface) => _dragTilted ? _dragNormal : surface;

    /// <summary>Double click on the tilt handle: straight onto the surface again.</summary>
    bool ResetTilt(Vector2 pos)
    {
        if (_gizmo is not { } g || Session?.ActiveObject is not { } obj || Vector2.Distance(pos, g.Tilt) > 12 * Scale) return false;
        Session.Bus.Execute(LayerCommands.SetPlacement(obj, obj.Placement with { Normal = SurfaceNormal(obj) ?? obj.Placement.Normal }));
        RequestFrame();
        return true;
    }

    void TiltDragged(SurfaceObject obj, Vector2 pos)
    {
        // Left/right turns around the screen's up axis, up/down around its right axis: works from every side.
        var (right, up, _) = _renderer!.Camera.Axes();
        var moved = (pos - _axisStartMouse) * TiltPerPixel / (float)Scale;
        var normal = Vector3.Normalize(Vector3.Transform(_dragNormal, Quaternion.CreateFromAxisAngle(up, moved.X) * Quaternion.CreateFromAxisAngle(right, moved.Y)));
        if (MathF.Acos(Math.Clamp(Vector3.Dot(normal, _dragSurface), -1, 1)) > MaxTilt) return;
        if (!_dragStarted) { Session!.Bus.BeginInteraction($"Tilt {obj.Name}"); _dragStarted = true; }
        Session!.Bus.Execute(LayerCommands.SetPlacement(obj, obj.Placement with { Normal = normal }));
        RequestFrame();
    }

    /// <summary>An arrow has a fixed length on the screen.</summary>
    Vector2? ArrowTip(Vector2 center, Vector3 at, Vector3 axis)
    {
        if (ToScreen(at + axis * Diagonal * 0.01f) is not { } ahead || Vector2.DistanceSquared(ahead, center) < 1e-4f) return null;
        return center + Vector2.Normalize(ahead - center) * ArrowLength * (float)Scale;
    }

    Vector2? ToScreen(Vector3 world)
    {
        var cam = _renderer!.Camera;
        var (right, up, fwd) = cam.Axes();
        var rel = world - cam.Position;
        var depth = Vector3.Dot(rel, fwd) * MathF.Tan(cam.FovY * 0.5f);
        if (depth <= 1e-6f) return null;
        var (w, h) = ((float)(Bounds.Width * Scale), (float)(Bounds.Height * Scale));
        return new Vector2(w / 2 + Vector3.Dot(rel, right) / depth * h / 2, h / 2 - Vector3.Dot(rel, up) / depth * h / 2);
    }

    static float ScreenAngle(Vector2 from, Vector2 to) => MathF.Atan2(from.Y - to.Y, to.X - from.X) * 180 / MathF.PI;

    bool HandlePressed(Vector2 pos)
    {
        if (_gizmo is not { } g || Session?.ActiveObject is not { } obj) return false;
        if (Vector2.Distance(pos, g.Handle) > 12 * Scale)
        {
            if (Vector2.Distance(pos, g.Tilt) > 12 * Scale) return MovePressed(obj, pos, g.Center, g.Across, g.Up);
            _axisStartMouse = pos;
            StartDrag(obj, TiltDrag, Vector3.Zero);
            return true;
        }
        _handleStartSize = obj.Parameters.GetFloat("size");
        _handleStartRotation = obj.Parameters.GetFloat("rotation");
        _handleStartAngle = ScreenAngle(g.Center, pos);
        _handleStartLength = Math.Max(1, Vector2.Distance(g.Center, pos));
        StartDrag(obj, HandleDrag, Vector3.Zero);
        return true;
    }

    bool MovePressed(SurfaceObject obj, Vector2 pos, Vector2 center, Vector2 across, Vector2 up)
    {
        if (Vector2.Distance(pos, center) <= 11 * Scale)
        {
            var under = PickAt(pos);
            StartDrag(obj, -1, under.Hit ? obj.Placement.Position - under.Position : Vector3.Zero);
            return true;
        }
        foreach (var tip in new[] { across, up })
        {
            var along = Math.Clamp(Vector2.Dot(pos - center, tip - center) / Vector2.DistanceSquared(tip, center), 0, 1.15f);
            if (Vector2.Distance(pos, center + (tip - center) * along) > 8 * Scale) continue;
            (_axisDirection, _axisStartMouse, _axisStartCenter) = (Vector2.Normalize(tip - center), pos, center);
            StartDrag(obj, AxisDrag, Vector3.Zero);
            return true;
        }
        return false;
    }

    void HandleDragged(SurfaceObject obj, Vector2 pos)
    {
        if (_gizmo is not { } g) return;
        if (!_dragStarted) { Session!.Bus.BeginInteraction($"Size and turn {obj.Name}"); _dragStarted = true; }
        var rotation = _handleStartRotation + ScreenAngle(g.Center, pos) - _handleStartAngle;
        Session!.Bus.Execute(new SetParameterCommand(obj, "size", _handleStartSize * Math.Max(1, Vector2.Distance(g.Center, pos)) / _handleStartLength));
        Session.Bus.Execute(new SetParameterCommand(obj, "rotation", ((rotation + 900) % 360) - 180));
        RequestFrame();
    }
    #endregion

    void ObjectPressed(Vector2 pos)
    {
        if (Is2D) { Session!.ReportStatus("Place shapes and decals in the 3D view."); return; }
        if (HandlePressed(pos)) return;
        var hit = PickAt(pos);
        if (!hit.Hit) return;
        PlaceObject(hit);
    }

    /// <summary>Selects the object under the hit, or places a new one there.</summary>
    public SurfaceObject? PlaceObject(PickResult hit, bool alwaysNew = false)
    {
        var session = Session!;
        var slot = _gpu!.Engine.MaterialAt(hit);
        var set = session.Project.ActiveSets.FirstOrDefault(s => s.Name.Equals(slot, StringComparison.OrdinalIgnoreCase)) ?? session.ActiveTextureSet;
        if (set != session.ActiveTextureSet) session.SelectTextureSet(set);
        var shape = AppServices.Brush.NewShape ?? SurfaceObject.Circle;
        var selected = session.ActiveObject;
        // A path grows while it stays selected.
        if (shape == SurfaceObject.Path && selected?.Parent is ObjectLayer && selected.Parameters.Get<string>("shape") == SurfaceObject.Path)
        {
            var at = NearestPoint(selected, hit.Position);
            if (at < 0)
            {
                var points = selected.Placement.Points.Append(new PathPoint(hit.Position, hit.Normal)).ToArray();
                session.Bus.Execute(LayerCommands.SetPlacement(selected, selected.Placement with { Points = points }));
                RequestFrame();
                return selected;
            }
            StartDrag(selected, at, Vector3.Zero);
            return selected;
        }
        if (!alwaysNew && ObjectAt(set, hit.Position) is { } found)
        {
            session.SelectObject(found.Object);
            StartDrag(found.Object, found.Point, found.Point < 0 ? found.Object.Placement.Position - hit.Position : Vector3.Zero);
            return found.Object;
        }
        var choice = shape;
        var decal = DecalLibrary.All().FirstOrDefault(d => d.Key == choice);
        var placement = shape == SurfaceObject.Path
            ? new Placement(hit.Position, hit.Normal, [new PathPoint(hit.Position, hit.Normal)])
            : Placement.At(hit.Position, hit.Normal);
        // Same shape as the selected object: keep its settings (a row of rivets stays one look).
        var obj = decal != null ? DecalLibrary.Create(decal, placement)
            : choice == BrushToolViewModel.TextShape ? TextObject(AppServices.Brush.Text, placement)
            : selected != null && selected.Parameters.Get<string>("shape") == shape ? selected.Clone(placement) : SurfaceObject.Create(shape, placement);
        ObjectActions.Add(session, set, obj, session.ActiveLayer);
        RequestFrame();
        if (!alwaysNew) StartDrag(obj, shape == SurfaceObject.Path ? 0 : -1, Vector3.Zero);
        return obj;
    }

    /// <summary>The texture set of the surface at a point of this view, null = not on the model (or the UV view).</summary>
    public TextureSet? SetAt(Avalonia.Point point)
    {
        if (_gpu == null || _renderer == null || Session == null || Is2D) return null;
        var hit = PickAt(ToPixels(point));
        if (!hit.Hit) return null;
        var slot = _gpu.Engine.MaterialAt(hit);
        return Session.Project.ActiveSets.FirstOrDefault(s => s.Name.Equals(slot, StringComparison.OrdinalIgnoreCase)) ?? Session.ActiveTextureSet;
    }

    /// <summary>Places a decal of the library where it was dropped; false when that is not on the model.</summary>
    public bool DropDecal(string key, Avalonia.Point point)
    {
        if (_gpu == null || _renderer == null || Session == null || Is2D) return false;
        var hit = PickAt(ToPixels(point));
        if (!hit.Hit) return false;
        AppServices.Brush.ReloadShapes();
        AppServices.Brush.NewShape = key;
        AppServices.Brush.Tool = PaintTool.Object;
        if (PlaceObject(hit, alwaysNew: true) is { } placed) Session.SelectObject(placed);
        return true;
    }

    static SurfaceObject TextObject(string text, Placement placement)
    {
        var obj = SurfaceObject.Create(SurfaceObject.Image, placement, text.Trim().Length == 0 ? "Text" : text);
        var (file, stretch) = TextStamp.Render(obj.Name);
        StackSpec.Initialize(obj, new System.Text.Json.Nodes.JsonObject { ["image"] = file, ["stretch"] = stretch, ["size"] = 0.15, ["color"] = "#202020" });
        return obj;
    }

    /// <summary>With the object tool: Ctrl + wheel resizes the selected object, Shift + wheel turns it.</summary>
    bool ObjectWheel(Avalonia.Input.PointerWheelEventArgs e)
    {
        if (AppServices.Brush.CurrentTool != PaintTool.Object || Session?.ActiveObject is not { } obj) return false;
        var turn = e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift);
        if (!turn && !e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control)) return false;
        var notches = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X; // Shift turns the wheel into a sideways one
        var id = turn ? "rotation" : "size";
        var value = turn ? ((obj.Parameters.GetFloat(id) + (float)notches * 7.5f + 540) % 360) - 180 : obj.Parameters.GetFloat(id) * MathF.Pow(1.1f, (float)notches);
        Session.Bus.Execute(new SetParameterCommand(obj, id, value));
        RequestFrame();
        return true;
    }

    float Diagonal { get { var (a, b) = Session!.Project.Mesh.Model.Bounds(); return (b - a).Length(); } }

    int NearestPoint(SurfaceObject path, Vector3 at)
    {
        var reach = Math.Max(path.Parameters.GetFloat("width") * path.Parameters.GetFloat("size"), 0.01f) * Diagonal * 0.75f;
        var points = path.Placement.Points;
        for (var i = points.Count - 1; i >= 0; i--) if (Vector3.Distance(points[i].Position, at) <= reach) return i;
        return -1;
    }

    /// <summary>Topmost object under a surface point; Point = path point index, -1 for shapes.</summary>
    /// <summary>The topmost visible object of the set at a place.</summary>
    (SurfaceObject Object, int Point)? ObjectAt(TextureSet set, Vector3 at)
    {
        foreach (var o in Session!.Project.Descendants().OfType<SurfaceObject>().Reverse())
        {
            if (o.Parent is not ObjectLayer { Visible: true } layer || Project.SetOf(layer) != set) continue;
            if (o.Parameters.Get<string>("shape") == SurfaceObject.Path)
            {
                if (NearestPoint(o, at) is var p and >= 0) return (o, p);
                continue;
            }
            var half = o.Parameters.GetFloat("size") * Diagonal * 0.5f * Math.Max(1, o.Parameters.GetFloat("stretch"));
            if (Vector3.Distance(o.Placement.Position, at) <= half) return (o, -1);
        }
        return null;
    }

    void StartDrag(SurfaceObject obj, int point, Vector3 offset)
    {
        _dragObject = obj;
        _dragPoint = point;
        _dragOffset = offset;
        _dragStarted = false;
        _dragNormal = Vector3.Normalize(obj.Placement.Normal);
        var surface = SurfaceNormal(obj);
        (_dragSurface, _dragTilted) = (surface ?? _dragNormal, surface is not { } under || Vector3.Dot(_dragNormal, under) < 0.9995f);
    }

    void ObjectDragged(Vector2 pos)
    {
        if (_dragObject is not { } obj || Session == null) return;
        if (_dragPoint == HandleDrag) { HandleDragged(obj, pos); return; }
        if (_dragPoint == TiltDrag) { TiltDragged(obj, pos); return; }
        // Along an arrow: the point under the arrow's line, as far as the mouse went in that direction.
        var hit = PickAt(_dragPoint == AxisDrag ? _axisStartCenter + _axisDirection * Vector2.Dot(pos - _axisStartMouse, _axisDirection) : pos);
        if (!hit.Hit) return;
        var old = obj.Placement;
        var position = hit.Position + _dragOffset;
        Placement next;
        if (_dragPoint >= 0)
        {
            if (_dragPoint >= old.Points.Count) return;
            var points = old.Points.ToArray();
            points[_dragPoint] = new PathPoint(position, hit.Normal);
            next = old with { Points = points };
        }
        else next = old with { Position = position, Normal = MovedNormal(Vector3.Normalize(hit.Normal)) };
        if (!_dragStarted)
        {
            if (Vector3.Distance(position, _dragPoint >= 0 ? old.Points[_dragPoint].Position : old.Position) < Diagonal * 0.003f) return;
            Session.Bus.BeginInteraction($"Move {obj.Name}");
            _dragStarted = true;
        }
        Session.Bus.Execute(LayerCommands.SetPlacement(obj, next));
        RequestFrame();
    }

    void ObjectReleased()
    {
        if (_dragStarted) Session!.Bus.EndInteraction();
        _dragStarted = false;
        _dragObject = null;
    }
}
