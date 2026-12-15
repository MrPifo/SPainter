using System.Numerics;
using System.Runtime.InteropServices;
using SPainter.Core.Config;
using SPainter.Core.Document;
using SPainter.Gpu;
using SPainter.Rendering;
using Vortice.Direct3D12;

namespace SPainter.Engine;

/// <summary>Object layers: every surface object is one dispatch over the set, during compositing or when it is applied to paint.</summary>
public sealed unsafe partial class MaterialEngine
{
    [StructLayout(LayoutKind.Sequential)]
    struct ObjectData // matches shaders/objects.hlsl
    {
        public Vector3 Center; public float HalfW;
        public Vector3 Right; public float HalfH;
        public Vector3 Up; public float Depth;
        public Vector3 Normal; public float Opacity;
        public Vector3 Color; public float Rough;
        public Vector3 OutlineColor; public float Outline;
        public float Metal, Height, Bevel, Specular;
        public Vector3 Emission; public float Round;
        public float Inner, Thick; public uint Fill; public float NormalStrength;
        public uint Kind, Sides, Channels, ImageMap, NormalMap, RoughMap, MetalMap, SpecMap, HeightMap, PointStart, PointCount;
        public float Spacing, ImageHeight;
        public Vector3 SpecularColor;
    }

    static readonly int ObjectSlots = AppConfig.Limits.Engine.ObjectSlots;
    static readonly int PathPointSlots = AppConfig.Limits.Engine.PathPointSlots;
    UploadBuffer? _objects, _points;
    uint _objectsSrv = uint.MaxValue, _pointsSrv = uint.MaxValue;
    int _objectSlot, _pointSlot;

    /// <summary>Writes an object and its mirror copy into the buffers; returns the slots to dispatch.</summary>
    List<int> WriteObject(SurfaceObject obj)
    {
        if (_objects == null)
        {
            _objects = new UploadBuffer(_gpu.Device, ObjectSlots * sizeof(ObjectData), "objects");
            _objectsSrv = _objects.Srv(_gpu, sizeof(ObjectData), ObjectSlots);
            _points = new UploadBuffer(_gpu.Device, PathPointSlots * 32, "path points");
            _pointsSrv = _points.Srv(_gpu, 32, PathPointSlots);
        }
        var v = obj.Parameters;
        var (bmin, bmax) = _model!.Source.Bounds();
        var center = (bmin + bmax) * 0.5f;
        var diagonal = Math.Max((bmax - bmin).Length(), 1e-4f);
        var width = v.GetFloat("size") * diagonal;
        var halfW = width * 0.5f;
        var halfH = halfW * v.GetFloat("stretch");
        var kind = Math.Max(0, Array.IndexOf(SurfaceObject.Shapes, v.Get<string>("shape")));
        uint channels = 0;
        if (v.Get<bool>("useColor")) channels |= 1;
        if (v.Get<bool>("useRoughness")) channels |= 2;
        var specularFlow = IsSpecular(obj);
        if (!specularFlow && v.Get<bool>("useMetallic")) channels |= 4;
        if (v.Get<bool>("useSpecular")) channels |= 8;
        if (specularFlow) channels |= 512; // specular color instead of level
        if (v.Get<bool>("useHeight")) channels |= 32;
        if (v.Get<bool>("useEmission")) channels |= 64;
        if (v.Get<bool>("useNormal")) channels |= 128;
        var color = v.GetColor("color"); var outline = v.GetColor("outlineColor"); var emission = v.GetColor("emission"); var specular = v.GetColor("specularColor");
        var thick = v.GetFloat("width") * halfW;
        var data = new ObjectData
        {
            HalfW = halfW, HalfH = halfH, Depth = v.GetFloat("depth") * width, Opacity = v.GetFloat("opacity"),
            Color = new(color.R, color.G, color.B), Rough = v.GetFloat("roughness"),
            OutlineColor = new(outline.R, outline.G, outline.B), Outline = v.GetFloat("outline") * width,
            Metal = v.GetFloat("metallic"), Height = v.GetFloat("height"), Bevel = v.GetFloat("bevel") * halfW, Specular = v.GetFloat("specular"),
            Emission = new(emission.R, emission.G, emission.B), Round = v.GetFloat("round"),
            Inner = v.GetFloat("inner"), Thick = thick, Fill = v.Get<bool>("fill") ? 1u : 0u, NormalStrength = v.GetFloat("normalStrength"),
            Kind = (uint)kind, Sides = (uint)v.Get<int>("sides"), Channels = channels,
            ImageMap = ImageSrv(v.Get<string>("image")), NormalMap = ImageSrv(v.Get<string>("normalMap")), RoughMap = ImageSrv(v.Get<string>("roughnessMap")),
            MetalMap = ImageSrv(v.Get<string>("metallicMap")), SpecMap = ImageSrv(v.Get<string>("specularMap")), HeightMap = ImageSrv(v.Get<string>("heightMap")),
            Spacing = v.GetFloat("spacing") * thick * 2, ImageHeight = v.GetFloat("imageHeight"), SpecularColor = new(specular.R, specular.G, specular.B),
        };
        var mirror = v.Get<string>("mirror") switch { "X" => 0, "Y" => 1, "Z" => 2, _ => -1 };
        var slots = new List<int>(2);
        for (var copy = 0; copy < (mirror < 0 ? 1 : 2); copy++)
        {
            Vector3 Point(Vector3 p) { if (copy == 1) p[mirror] = 2 * center[mirror] - p[mirror]; return p; }
            Vector3 Direction(Vector3 n) { if (copy == 1) n[mirror] = -n[mirror]; return n; }
            var normal = Vector3.Normalize(Direction(obj.Placement.Normal));
            var (right, up) = ObjectAxes(normal, v.GetFloat("rotation") * (copy == 1 ? -1 : 1));
            data.Center = Point(obj.Placement.Position);
            data.Normal = normal;
            data.Right = right;
            data.Up = up;
            var points = obj.Placement.Points;
            data.PointStart = (uint)_pointSlot;
            data.PointCount = (uint)Math.Min(points.Count, PathPointSlots - _pointSlot);
            var dst = (Vector4*)_points!.Ptr;
            for (var i = 0; i < data.PointCount; i++)
            {
                dst[_pointSlot * 2] = new Vector4(Point(points[i].Position), 0);
                dst[_pointSlot * 2 + 1] = new Vector4(Direction(points[i].Normal), 0);
                _pointSlot++;
            }
            if (_objectSlot >= ObjectSlots) break;
            ((ObjectData*)_objects.Ptr)[_objectSlot] = data;
            slots.Add(_objectSlot++);
        }
        return slots;
    }

    /// <summary>One object into the four composite maps (colorUav..) or, for apply, into the paint textures.</summary>
    void DispatchObject(ID3D12GraphicsCommandList4 list, SetMaps maps, int slot, uint mask, BlendMode blend, float opacity,
        uint color, uint material, uint height, uint emission, uint normal, uint extra, uint specular = NoTexture)
    {
        var k = stackalloc uint[17];
        k[0] = _objectsSrv; k[1] = (uint)slot; k[2] = _pointsSrv; k[3] = mask;
        k[4] = (uint)maps.Size; k[5] = (uint)blend; ((float*)k)[6] = opacity; k[7] = maps.Position.Srv;
        k[8] = maps.Normal.Srv; k[9] = maps.Tangent.Srv; k[10] = color; k[11] = material;
        k[12] = height; k[13] = emission; k[14] = normal; k[15] = extra; k[16] = specular;
        list.SetComputeRoot32BitConstants(0, 17, k, 0);
        Groups(list, maps.Size);
        list.ResourceBarrierUnorderedAccessView(null!);
    }

    void ObjectOp(Pass p, ObjectLayer layer, GpuTexture? mask, float opacity, BlendMode blend)
    {
        foreach (var obj in layer.Objects)
            foreach (var slot in WriteObject(obj))
            {
                p.List.SetPipelineState(_object);
                DispatchObject(p.List, p.Maps, slot, mask?.Srv ?? NoTexture, blend, opacity,
                    p.Maps.Color.Uav, p.Maps.Material.Uav, p.Maps.Height.Uav, p.Maps.Emission.Uav, p.NormalDetail.Uav, NoTexture, p.SpecularUav);
            }
        p.Layers++;
    }

    /// <summary>
    /// Writes the objects of a layer into a paint layer, so they can be painted over. The paint layer must already be in
    /// the set (that gives the maps their full size). Masks, opacity and blend stay with the layers, not the pixels.
    /// </summary>
    public void ApplyObjects(ObjectLayer source, TextureSet set, PaintLayer target)
    {
        var maps = Update(set, true) ?? throw new InvalidOperationException("No model loaded.");
        if (_paint.Remove(target.Id, out var old)) { _gpu.Queue.Flush(); old.Dispose(); }
        var withNormal = source.Objects.Any(o => o.Parameters.Get<bool>("useNormal") && o.Parameters.Get<string>("normalMap").Length > 0);
        var withSpecular = source.Objects.Any(o => o.Parameters.Get<bool>("useSpecular"));
        var paint = CreatePaint(maps.Size, false, target.Name, withSpecular || maps.HasSpecular ? 6 : withNormal ? 5 : 4);
        _paint[target.Id] = paint;
        _objectSlot = _pointSlot = 0;
        var slots = source.Objects.SelectMany(WriteObject).ToList();
        Upload.OneShot(_gpu, list =>
        {
            Bind(list);
            list.SetPipelineState(_clearPaint);
            foreach (var t in paint.Textures) { t.ToUav(list); Dispatch(list, maps.Size, 0, t.Uav, (uint)maps.Size, 0); }
            list.ResourceBarrierUnorderedAccessView(null!);
            list.SetPipelineState(_objectPaint);
            var t0 = paint.Textures;
            foreach (var slot in slots)
                DispatchObject(list, maps, slot, NoTexture, BlendMode.Normal, 1, t0[0].Uav, t0[1].Uav, t0[2].Uav, t0[3].Uav, 0, t0.Length > 4 ? t0[4].Uav : NoTexture, t0.Length > 5 ? t0[5].Uav : NoTexture);
            foreach (var t in paint.Textures) t.ToSrv(list);
        });
        maps.ForceComposite = true;
    }

    void DisposeObjects()
    {
        if (_objects == null) return;
        _gpu.Bindless.Free(_objectsSrv); _gpu.Bindless.Free(_pointsSrv);
        _objects.Dispose(); _points!.Dispose();
    }
    /// <summary>Right and top direction of an object on the surface. Rotation in degrees, counter-clockwise seen from outside.</summary>
    public static (Vector3 Right, Vector3 Up) ObjectAxes(Vector3 normal, float rotation)
    {
        // Upright on walls; on floors the top points to the back, on ceilings to the front. In between it turns
        // smoothly, so slightly tilted tops keep the direction. No direction only near a 25° slope facing back.
        var reference = new Vector3(0, 1, -MathF.Pow(normal.Y, 7));
        var up = reference - normal * Vector3.Dot(reference, normal);
        if (up.LengthSquared() < 1e-6f) up = normal * normal.Z - Vector3.UnitZ;
        up = Vector3.Normalize(up);
        var right = Vector3.Cross(up, normal);
        var (sin, cos) = MathF.SinCos(rotation * MathF.PI / 180);
        return (right * cos + up * sin, up * cos - right * sin);
    }
}
