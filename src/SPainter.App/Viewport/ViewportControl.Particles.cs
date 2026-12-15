using System.Numerics;
using Avalonia.Threading;
using SPainter.App.Services;
using SPainter.Application.Painting;
using SPainter.Engine;

namespace SPainter.App.Viewport;

/// <summary>
/// Particle brush: particles are born inside the brush and live on for a while. They are moved a little in every tick, run
/// down the surface under gravity and paint where they go, also after the button is released. All of it is one stroke.
/// </summary>
public sealed partial class ViewportControl
{
    const int ParticleChunk = 512, MovesPerTick = 3, MostParticles = 600;
    static readonly TimeSpan ParticleTick = TimeSpan.FromMilliseconds(33);
    DispatcherTimer? _spray;
    Vector2 _sprayPos;
    float _sprayPressure = 1;
    double _toBear;
    object? _sprayTarget;
    readonly List<Particle> _particles = [];
    readonly List<BrushDab> _particleDabs = [];

    sealed class Particle
    {
        public Vector3 Position, Normal, Direction;
        public float Radius, Flow, Speed, Carry;
        public int Age, Life;
        public bool Dead;
    }

    void ParticlesPressed(Vector2 pos, float pressure)
    {
        (_sprayPos, _sprayPressure, _toBear, _sprayTarget) = (pos, pressure, 0, Session?.PaintTarget);
        // The first ones come at once, the rest while the button is held.
        Bear(pos, pressure, AppServices.Brush.ParticleKind == ParticleKind.Spray ? (int)AppServices.Brush.ParticleAmount : Math.Max(1, (int)AppServices.Brush.ParticleAmount / 3));
        _spray = new DispatcherTimer { Interval = ParticleTick };
        _spray.Tick += (_, _) => Tick();
        _spray.Start();
        Draw();
    }

    void ParticlesMoved(Vector2 pos, float pressure) => (_sprayPos, _sprayPressure) = (pos, pressure);

    void Tick()
    {
        // Another layer or project: what is still on the way stays where it is.
        if (_gpu == null || !_gpu.Engine.IsStroking || Session?.PaintTarget != _sprayTarget) { ParticlesFinish(); return; }
        var brush = AppServices.Brush;
        if (_painting)
        {
            // Amount = particles per second (spray: per puff, a dozen puffs a second).
            var perSecond = brush.ParticleKind switch { ParticleKind.Spray => 12.0, ParticleKind.Rain => 3, ParticleKind.Sparks => 4, _ => 1 } * brush.ParticleAmount;
            _toBear += perSecond * _sprayPressure * ParticleTick.TotalSeconds;
            var count = (int)_toBear;
            _toBear -= count;
            if (count > 0) Bear(_sprayPos, _sprayPressure, count);
        }
        Step();
        Draw();
        if (!_painting && _particles.Count == 0) ParticlesFinish();
    }

    /// <summary>Ends the stroke now; particles still alive are dropped.</summary>
    void ParticlesFinish()
    {
        if (_spray == null) return;
        _spray.Stop();
        _spray = null;
        _particles.Clear();
        _particleDabs.Clear();
        _painting = false;
        if (_gpu?.Engine.IsStroking == true) EndStroke("Particle Stroke");
    }

    /// <summary>New particles around a screen point. Spray only leaves its dots, the others start to move.</summary>
    void Bear(Vector2 pos, float pressure, int count)
    {
        if (Is2D || _renderer == null) return;
        var start = PickAt(pos);
        if (!start.Hit) return;
        var brush = AppServices.Brush;
        var kind = brush.ParticleKind;
        var h = (float)(Bounds.Height * Scale);
        var area = Math.Max((float)brush.Size * 0.5f * 2 * start.Distance * MathF.Tan(_renderer.Camera.FovY * 0.5f) / h, 1e-5f);
        var size = area * kind switch { ParticleKind.Spray => 0.05f, ParticleKind.Rain => 0.06f, ParticleKind.Drips => 0.13f, _ => 0.04f };
        var length = Math.Clamp((int)brush.ParticleLength, 1, 80);
        var life = kind switch { ParticleKind.Drips => length * 6, ParticleKind.Rain => length * 2, _ => length };
        var (t, b) = Tangents(start.Normal);
        count = Math.Min(Math.Clamp(count, 1, 400), MostParticles - _particles.Count);
        var born = new List<Particle>(Math.Max(0, count));
        var rays = new List<PickRequest>(born.Capacity);
        for (var i = 0; i < count; i++)
        {
            var (sin, cos) = MathF.SinCos(_rng.NextSingle() * MathF.Tau);
            var outward = t * cos + b * sin;
            var distance = MathF.Sqrt(_rng.NextSingle()) * area * (kind == ParticleKind.Sparks ? 0.3f : 1);
            var p = new Particle
            {
                Position = start.Position + outward * distance, Normal = start.Normal, Direction = kind == ParticleKind.Sparks ? outward : Vector3.Zero,
                Radius = size * (0.6f + _rng.NextSingle() * 0.8f), Flow = 0.65f + _rng.NextSingle() * 0.35f,
                Speed = 0.3f + _rng.NextSingle() * 1.4f, Life = (int)(life * (0.5f + _rng.NextSingle())),
            };
            born.Add(p);
            rays.Add(new PickRequest(p.Position + p.Normal * area, -p.Normal));
        }
        if (born.Count == 0) return;
        var hits = _gpu!.Engine.Pick(rays.ToArray());
        for (var i = 0; i < born.Count; i++)
        {
            if (!hits[i].Hit) continue;
            var p = born[i];
            (p.Position, p.Normal) = (hits[i].Position, hits[i].Normal);
            Mark(p, p.Radius);
            if (kind != ParticleKind.Spray) _particles.Add(p);
        }
    }

    void Mark(Particle p, float radius) => _particleDabs.Add(new BrushDab(p.Position, radius, p.Flow * (float)AppServices.Brush.Flow, 0));

    /// <summary>One tick: every particle moves up to a few small steps along the surface and paints each of them.</summary>
    void Step()
    {
        var kind = AppServices.Brush.ParticleKind;
        var gravity = (float)AppServices.Brush.ParticleGravity;
        var down = -Vector3.UnitY;
        foreach (var p in _particles)
        {
            // Stick and slip: a drop hangs, then runs on.
            p.Speed = Math.Clamp(p.Speed + (_rng.NextSingle() - 0.5f) * 0.5f, 0.1f, 2.4f);
            var steep = (down - p.Normal * Vector3.Dot(down, p.Normal)).Length();
            p.Carry += kind == ParticleKind.Sparks ? 2 : p.Speed * (0.25f + 0.75f * steep) * MathF.Min(gravity, 2);
        }
        for (var move = 0; move < MovesPerTick; move++)
        {
            var moving = _particles.Where(p => !p.Dead && p.Carry >= 1).ToList();
            if (moving.Count == 0) break;
            var rays = new PickRequest[moving.Count];
            var falling = new bool[moving.Count];
            for (var i = 0; i < moving.Count; i++)
            {
                var p = moving[i];
                p.Carry -= 1;
                // Under an overhang a drop lets go and lands on whatever is below.
                if (kind != ParticleKind.Sparks && p.Normal.Y < -0.4f && _rng.NextSingle() < 0.15f)
                {
                    falling[i] = true;
                    rays[i] = new PickRequest(p.Position + down * p.Radius * 3, down);
                    continue;
                }
                var (t, b) = Tangents(p.Normal);
                var slope = down - p.Normal * Vector3.Dot(down, p.Normal);
                var wander = (t * (_rng.NextSingle() - 0.5f) + b * (_rng.NextSingle() - 0.5f)) * (kind == ParticleKind.Drips ? 0.75f : 0.6f);
                var direction = p.Direction * 0.7f + slope * gravity * 0.8f + wander;
                direction -= p.Normal * Vector3.Dot(direction, p.Normal);
                if (direction.LengthSquared() < 1e-8f) direction = t;
                p.Direction = Vector3.Normalize(direction);
                p.Position += p.Direction * p.Radius * (kind == ParticleKind.Sparks ? 1.1f : 0.6f);
                rays[i] = new PickRequest(p.Position + p.Normal * p.Radius * 4, -p.Normal);
            }
            var hits = _gpu!.Engine.Pick(rays);
            var edge = new List<(Particle P, PickRequest Ray)>();
            for (var i = 0; i < moving.Count; i++)
            {
                var p = moving[i];
                if (falling[i])
                {
                    if (!hits[i].Hit) { Die(p); continue; }
                    Mark(p, p.Radius * 1.4f); // the drop left behind where it let go
                    (p.Position, p.Normal, p.Direction) = (hits[i].Position, hits[i].Normal, Vector3.Zero);
                    Mark(p, p.Radius * 1.8f); // and the splash below
                }
                else if (hits[i].Hit && hits[i].Distance <= p.Radius * 9) Land(p, hits[i].Position, hits[i].Normal);
                // Past an edge: look back for the side face, so the drop runs around the corner.
                else edge.Add((p, new PickRequest(p.Position - p.Normal * p.Radius * 1.5f + p.Direction * p.Radius, -p.Direction)));
            }
            if (edge.Count == 0) continue;
            var sides = _gpu.Engine.Pick(edge.Select(e => e.Ray).ToArray());
            for (var i = 0; i < edge.Count; i++)
            {
                var p = edge[i].P;
                if (!sides[i].Hit || sides[i].Distance > p.Radius * 4) { p.Dead = true; continue; }
                p.Direction = -p.Normal;
                Land(p, sides[i].Position, sides[i].Normal);
            }
        }
        foreach (var p in _particles) if (!p.Dead && ++p.Age > p.Life) Die(p);
        _particles.RemoveAll(p => p.Dead);

        void Land(Particle p, Vector3 position, Vector3 normal)
        {
            (p.Position, p.Normal) = (position, normal);
            // The trail is thinner than the drop and gets narrower as the drop loses paint.
            var left = 1 - 0.55f * Math.Min(1, (float)p.Age / p.Life);
            Mark(p, p.Radius * left * (0.7f + _rng.NextSingle() * 0.2f));
        }
        void Die(Particle p)
        {
            p.Dead = true;
            if (kind == ParticleKind.Drips) Mark(p, p.Radius * 1.15f); // the bead a drop ends in
        }
    }

    /// <summary>Sends the collected dots to the graphics card.</summary>
    void Draw()
    {
        if (_particleDabs.Count == 0 || _gpu == null || _renderer == null) return;
        var camera = _renderer.Camera;
        var (right, up, forward) = camera.Axes();
        // Drops run round the back of the model too: they paint whether the camera sees the place or not.
        var material = AppServices.Brush.ToMaterial(false) with { Alpha = null, Occlusion = false };
        var all = _particleDabs.ToArray();
        _particleDabs.Clear();
        for (var i = 0; i < all.Length; i += ParticleChunk)
            _gpu.Engine.StrokeDabs(all.AsSpan(i, Math.Min(ParticleChunk, all.Length - i)), material, new StrokeCamera(camera.Position, right, up, forward));
        RedrawStroke();
    }

    static (Vector3, Vector3) Tangents(Vector3 n)
    {
        var t = Vector3.Normalize(Vector3.Cross(MathF.Abs(n.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX, n));
        return (t, Vector3.Cross(n, t));
    }

    /// <summary>Scripted bursts (MCP) at normalized viewport points, run to the end, one undo step.</summary>
    public string ScriptSpray(IReadOnlyList<(float X, float Y)> points)
    {
        if (_gpu == null || _renderer == null || Session == null) return "The viewport is not ready yet.";
        if (!BeginStroke()) return "Nothing to paint on: select a paint layer or a paint mask first.";
        foreach (var (x, y) in points) Bear(new Vector2(x * (float)(Bounds.Width * Scale), y * (float)(Bounds.Height * Scale)), 1, (int)AppServices.Brush.ParticleAmount);
        while (_particles.Count > 0) { Step(); Draw(); }
        Draw();
        EndStroke("MCP: Particles");
        return $"{points.Count} particle bursts on '{Session.PaintTarget?.Name}'.";
    }
}
