// Surface objects (shapes, decals, paths): drawn texel by texel from their world position, so they cross UV seams and
// stay editable. CSObject blends one object into the composite, CSObjectPaint writes it into paint textures (apply).
#include "common.hlsli"

static const uint NoTexture = 0xFFFFFFFF;

struct ObjectData // matches MaterialEngine.ObjectData
{
    float3 Center; float HalfW;
    float3 Right; float HalfH;
    float3 Up; float Depth;
    float3 Normal; float Opacity;
    float3 Color; float Rough;
    float3 OutlineColor; float Outline;
    float Metal; float Height; float Bevel; float Specular;
    float3 Emission; float Round;
    float Inner; float Thick; uint Fill; float NormalStrength;
    uint Kind; uint Sides; uint Channels; uint ImageMap;
    uint NormalMap; uint RoughMap; uint MetalMap; uint SpecMap;
    uint HeightMap; uint PointStart; uint PointCount; float Spacing;
    float ImageHeight; float3 SpecularColor;
};
struct PathPointData { float4 Pos; float4 Normal; };

struct ObjectConstants
{
    uint Objects; uint Index; uint Points; uint Mask;
    uint Size; uint Blend; float Opacity; uint Pos;
    uint Nrm; uint Tan; uint Color; uint Material;
    uint Height; uint Emission; uint NormalDetail; uint P4;
    uint P5; // specular: color map while compositing, painted texture when applying
};
ConstantBuffer<ObjectConstants> K : register(b0);

// ---------- Shapes: signed distance in world units, negative inside ----------
float Mod(float x, float m) { return x - m * floor(x / m); }

float SdBox(float2 p, float2 half_, float r)
{
    float2 q = abs(p) - (half_ - r);
    return length(max(q, 0)) + min(max(q.x, q.y), 0) - r;
}

float SdEllipse(float2 p, float2 r)
{
    float k0 = length(p / r), k1 = length(p / (r * r));
    return k1 < 1e-9 ? -min(r.x, r.y) : k0 * (k0 - 1) / k1;
}

float SdPolygon(float2 p, float radius, uint n)
{
    float an = PI / n, bn = Mod(atan2(p.x, p.y), 2 * an) - an;
    float2 q = length(p) * float2(cos(bn), abs(sin(bn)));
    q -= radius * float2(cos(an), sin(an));
    q.y += clamp(-q.y, 0, radius * sin(an));
    return length(q) * sign(q.x);
}

float SdStar(float2 p, float radius, float inner, uint n)
{
    float an = PI / n, a = abs(Mod(atan2(p.x, p.y) + an, 2 * an) - an);
    float2 q = length(p) * float2(cos(a), sin(a));
    float2 tip = float2(radius, 0), e = radius * inner * float2(cos(an), sin(an)) - tip, w = q - tip;
    float d = length(w - e * saturate(dot(w, e) / dot(e, e)));
    return e.x * w.y - e.y * w.x > 0 ? -d : d;
}

float SdShape(ObjectData o, float2 l)
{
    float2 half_ = float2(o.HalfW, o.HalfH);
    float2 circle = float2(l.x, l.y * o.HalfW / o.HalfH); // polygon and star keep their form when stretched
    float round_ = o.Round * min(o.HalfW, o.HalfH);
    switch (o.Kind)
    {
        case 1: return SdEllipse(l, half_);
        case 2: return SdPolygon(circle, o.HalfW - round_, o.Sides) - round_;
        case 3: return SdStar(circle, o.HalfW, o.Inner, o.Sides);
        case 4: return max(SdEllipse(l, half_), -SdEllipse(l, half_ * o.Inner));
        case 5: return length(l - float2(clamp(l.x, -o.HalfW + o.Thick, max(o.HalfW - o.Thick, -o.HalfW + o.Thick)), 0)) - o.Thick;
        case 6:
        {
            float head = min(6 * o.Thick, o.HalfW), headHalf = 3 * o.Thick;
            float shaft = SdBox(l - float2(-head * 0.5, 0), float2(o.HalfW - head * 0.5, o.Thick), 0);
            float tri = max((o.HalfW - head) - l.x, dot(float2(l.x - o.HalfW, abs(l.y)), normalize(float2(headHalf, head))));
            return min(shaft, tri);
        }
        default: return SdBox(l, half_, o.Kind == 0 ? round_ : 0);
    }
}

/// Edge length of one texel on the surface: the closest neighbor with its own position (dilated borders repeat one).
float TexelSize(Texture2D<float4> posMap, uint2 px, float3 p, uint size)
{
    int2 offsets[4] = { int2(1, 0), int2(-1, 0), int2(0, 1), int2(0, -1) };
    float best = 1e30;
    for (uint i = 0; i < 4; i++)
    {
        float4 q = posMap[uint2(clamp(int2(px) + offsets[i], 0, int(size) - 1))];
        float d = length(q.xyz - p);
        if (q.w > 0 && d > 1e-7) best = min(best, d);
    }
    return best < 1e30 ? best : 0;
}

struct Sample { float A; float3 Color; float Rough; float Metal; float Specular; float Height; float3 Emission; float3 Normal; bool HasNormal; float3 SpecularColor; };

float4 Img(uint map, float2 uv, float lod)
{
    Texture2D<float4> t = ResourceDescriptorHeap[map];
    return t.SampleLevel(AnisoClamp, uv, lod);
}

/// What the object puts on the texel. A = coverage (0 = not touched).
Sample Evaluate(ObjectData o, uint2 px, float3 p, float3 n, float4 tan, float texel)
{
    Sample s = (Sample)0;
    s.Color = o.Color; s.Rough = o.Rough; s.Metal = o.Metal; s.Specular = o.Specular; s.SpecularColor = o.SpecularColor; s.Emission = o.Emission; s.Normal = float3(0, 0, 1);
    float aaWidth = max(1.5 * texel, 1e-6);
    float sd = 1e30, facing = 0, imageA = 1, relief = 0;
    float2 uv = 0;
    if (o.Kind == 8) // path: capsules (or dots) along the points, in 3D
    {
        StructuredBuffer<PathPointData> pts = ResourceDescriptorHeap[K.Points];
        float along = 0;
        for (uint i = 0; i + 1 < o.PointCount || (o.PointCount == 1 && i == 0); i++)
        {
            PathPointData a = pts[o.PointStart + i], b = pts[o.PointStart + min(i + 1, o.PointCount - 1)];
            float3 ab = b.Pos.xyz - a.Pos.xyz;
            float len = length(ab);
            float h = len > 1e-7 ? saturate(dot(p - a.Pos.xyz, ab) / (len * len)) : 0;
            float3 q = a.Pos.xyz + ab * h;
            float d;
            if (o.Spacing > 0)
            {
                // Dots are counted along the whole path; only those that lie on this segment.
                float first = ceil(along / o.Spacing - 1e-3), last = floor((along + len) / o.Spacing + 1e-3);
                d = 1e30;
                if (first <= last)
                {
                    float k = clamp(round((along + h * len) / o.Spacing), first, last) * o.Spacing;
                    d = length(p - (a.Pos.xyz + ab * (len > 1e-7 ? saturate((k - along) / len) : 0))) - o.Thick;
                }
            }
            else d = length(p - q) - o.Thick;
            float f = smoothstep(0.0, 0.3, dot(n, normalize(lerp(a.Normal.xyz, b.Normal.xyz, h))));
            if (f > 0 && d < sd) { sd = d; facing = f; }
            along += len;
        }
    }
    else
    {
        float3 v = p - o.Center;
        float2 l = float2(dot(v, o.Right), dot(v, o.Up));
        if (abs(dot(v, o.Normal)) > o.Depth) return s;
        facing = smoothstep(0.1, 0.35, dot(n, o.Normal));
        if (facing <= 0 || abs(l.x) > o.HalfW + o.HalfH + aaWidth || abs(l.y) > o.HalfW + o.HalfH + aaWidth) return s;
        sd = SdShape(o, l);
        uv = float2(l.x / (2 * o.HalfW) + 0.5, 0.5 - l.y / (2 * o.HalfH));
        if (o.ImageMap != NoTexture)
        {
            Texture2D<float4> t = ResourceDescriptorHeap[o.ImageMap];
            uint w, h_, mips; t.GetDimensions(0, w, h_, mips);
            float4 c = Img(o.ImageMap, uv, log2(max(w * texel / (2 * o.HalfW), 1e-4)));
            s.Color *= SrgbToLinear(c.rgb);
            imageA = c.a;
            relief = dot(c.rgb, float3(0.299, 0.587, 0.114)) * o.ImageHeight;
        }
    }
    if (facing <= 0) return s;
    float outer = saturate(0.5 - sd / aaWidth);
    if (outer <= 0) return s;
    bool shaped = o.Kind != 8;
    float outline = shaped ? (o.Fill ? o.Outline : max(o.Outline, 0.02 * o.HalfW)) : o.Outline;
    float inner = outline > 0 ? saturate(0.5 - (sd + outline) / aaWidth) : outer;
    float fillCov = (o.Fill || !shaped ? inner : 0) * imageA, lineCov = outer - inner;
    float total = fillCov + lineCov;
    if (total <= 0) return s;
    s.Color = (s.Color * fillCov + o.OutlineColor * lineCov) / total;
    s.A = total * facing * o.Opacity;
    float ramp = o.Bevel > 0 ? saturate(-sd / o.Bevel) : 1;
    float2 mapUv = o.Kind == 8 ? 0 : uv;
    float lod = 0;
    if (o.HeightMap != NoTexture) s.Height = (Img(o.HeightMap, mapUv, lod).r * 2 - 1) * (abs(o.Height) > 1e-4 ? o.Height : 1);
    else s.Height = o.Height * ramp + relief;
    if (o.RoughMap != NoTexture) s.Rough = Img(o.RoughMap, mapUv, lod).r;
    if (o.MetalMap != NoTexture) s.Metal = Img(o.MetalMap, mapUv, lod).r;
    if (o.SpecMap != NoTexture) { float4 spec = Img(o.SpecMap, mapUv, lod); s.Specular = spec.r; s.SpecularColor *= SrgbToLinear(spec.rgb); }
    if (o.NormalMap != NoTexture && o.Kind != 8)
    {
        float3 m = Img(o.NormalMap, uv, lod).xyz * 2 - 1;
        m.xy *= o.NormalStrength;
        // Decal frame -> world -> the texel's tangent space.
        float3 R = normalize(o.Right - n * dot(n, o.Right)), U = cross(n, R);
        float3 wn = normalize(R * m.x + U * m.y + n * max(m.z, 1e-3));
        float3 T = tan.xyz;
        if (dot(T, T) < 0.25) T = normalize(cross(abs(n.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0), n));
        T = normalize(T - n * dot(n, T));
        float3 B = cross(n, T) * (tan.w < 0 ? -1 : 1);
        s.Normal = normalize(float3(dot(wn, T), dot(wn, B), dot(wn, n)));
        s.HasNormal = true;
    }
    return s;
}

float3 Blend3(float3 d, float3 s, uint mode, float a)
{
    float3 r;
    switch (mode)
    {
        case 2: r = d * s; break;
        case 3: r = 1 - (1 - d) * (1 - s); break;
        case 4: r = select(d < 0.5, 2 * d * s, 1 - 2 * (1 - d) * (1 - s)); break;
        case 5: return d + s * a;
        case 6: return d - s * a;
        case 7: r = min(d, s); break;
        case 8: r = max(d, s); break;
        case 9: r = abs(d - s); break;
        default: r = s; break;
    }
    return lerp(d, r, a);
}
float Blend1(float d, float s, uint mode, float a) { return Blend3(d.xxx, s.xxx, mode, a).x; }

/// Loads the texel and evaluates the object. False = nothing to write.
bool Load(uint2 px, out ObjectData o, out Sample s)
{
    o = (ObjectData)0; s = (Sample)0;
    if (px.x >= K.Size || px.y >= K.Size) return false;
    Texture2D<float4> posMap = ResourceDescriptorHeap[K.Pos];
    float4 p = posMap[px];
    if (p.w <= 0) return false;
    float mask = K.Opacity;
    if (K.Mask != NoTexture) { Texture2D<float> m = ResourceDescriptorHeap[K.Mask]; mask *= m[px]; }
    if (mask <= 0) return false;
    Texture2D<float4> nrmMap = ResourceDescriptorHeap[K.Nrm];
    Texture2D<float4> tanMap = ResourceDescriptorHeap[K.Tan];
    StructuredBuffer<ObjectData> objects = ResourceDescriptorHeap[K.Objects];
    o = objects[K.Index];
    s = Evaluate(o, px, p.xyz, normalize(nrmMap[px].xyz + 1e-6), tanMap[px], TexelSize(posMap, px, p.xyz, K.Size));
    s.A *= mask;
    return s.A > 0;
}

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSObject(uint3 id : SV_DispatchThreadID)
{
    id.xy += RegionOrigin;
    ObjectData o; Sample s;
    if (!Load(id.xy, o, s)) return;
    float a = s.A;
    if (o.Channels & 1) { RWTexture2D<float4> c = ResourceDescriptorHeap[K.Color]; float4 v = c[id.xy]; c[id.xy] = float4(saturate(Blend3(v.rgb, s.Color, K.Blend, a)), v.a); }
    if (o.Channels & 14)
    {
        RWTexture2D<float4> m = ResourceDescriptorHeap[K.Material];
        float4 v = m[id.xy];
        if (o.Channels & 2) v.x = Blend1(v.x, s.Rough, K.Blend, a);
        if (o.Channels & 4) v.y = Blend1(v.y, s.Metal, K.Blend, a);
        if ((o.Channels & 8) && !(o.Channels & 512)) v.z = Blend1(v.z, s.Specular, K.Blend, a);
        m[id.xy] = saturate(v);
    }
    if ((o.Channels & 8) && (o.Channels & 512) && K.P5 != NoTexture)
    {
        RWTexture2D<float4> spec = ResourceDescriptorHeap[K.P5];
        spec[id.xy] = float4(saturate(Blend3(spec[id.xy].rgb, s.SpecularColor, K.Blend, a)), 1);
    }
    if (o.Channels & 32)
    {
        RWTexture2D<float> h = ResourceDescriptorHeap[K.Height];
        // Normal blending adds the relief on top of what is below (a rivet on a dent stays a rivet).
        h[id.xy] = clamp(K.Blend == 0 ? h[id.xy] + s.Height * a : Blend1(h[id.xy], s.Height, K.Blend, a), -1, 1);
    }
    if (o.Channels & 64) { RWTexture2D<float4> e = ResourceDescriptorHeap[K.Emission]; e[id.xy] = float4(max(Blend3(e[id.xy].rgb, s.Emission, K.Blend, a), 0), 1); }
    if ((o.Channels & 128) && s.HasNormal)
    {
        RWTexture2D<float4> nd = ResourceDescriptorHeap[K.NormalDetail];
        nd[id.xy] = float4(normalize(lerp(nd[id.xy].xyz, s.Normal, a)), 1);
    }
}

float4 Over(float4 s, float3 v, float k)
{
    float a = k + s.a * (1 - k);
    return a > 1e-5 ? float4((v * k + s.rgb * s.a * (1 - k)) / a, a) : float4(s.rgb, 0);
}
float2 Over1(float2 s, float v, float k)
{
    float a = k + s.y * (1 - k);
    return a > 1e-5 ? float2((v * k + s.x * s.y * (1 - k)) / a, a) : float2(s.x, 0);
}

/// Apply: the object becomes paint pixels (K.Color..K.Emission are the paint textures, K.P4 the painted normal).
[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSObjectPaint(uint3 id : SV_DispatchThreadID)
{
    ObjectData o; Sample s;
    if (!Load(id.xy, o, s)) return;
    float a = s.A;
    RWTexture2D<float4> t0 = ResourceDescriptorHeap[K.Color];
    RWTexture2D<float4> t1 = ResourceDescriptorHeap[K.Material];
    RWTexture2D<float4> t2 = ResourceDescriptorHeap[K.Height];
    RWTexture2D<float4> t3 = ResourceDescriptorHeap[K.Emission];
    float4 m = t1[id.xy], h = t2[id.xy];
    if (o.Channels & 1) t0[id.xy] = Over(t0[id.xy], s.Color, a);
    if (o.Channels & 2) m.xy = Over1(m.xy, s.Rough, a);
    if (o.Channels & 4) m.zw = Over1(m.zw, s.Metal, a);
    if ((o.Channels & 32) && abs(s.Height) > 1e-5) h.xy = Over1(h.xy, clamp(h.x * h.y + s.Height, -1, 1), a);
    if (o.Channels & 64 && any(s.Emission > 0)) t3[id.xy] = Over(t3[id.xy], s.Emission, a);
    t1[id.xy] = m; t2[id.xy] = h;
    if (K.P5 != NoTexture && (o.Channels & 8))
    {
        RWTexture2D<float4> t5 = ResourceDescriptorHeap[K.P5];
        t5[id.xy] = o.Channels & 512 ? Over(t5[id.xy], s.SpecularColor, a) : float4(Over1(t5[id.xy].xy, s.Specular, a), 0, 0);
    }
    if (K.P4 != NoTexture && (o.Channels & 128) && s.HasNormal)
    {
        RWTexture2D<float4> t4 = ResourceDescriptorHeap[K.P4];
        float4 v = t4[id.xy];
        float k = a + v.a * (1 - a);
        t4[id.xy] = float4(normalize(s.Normal * a + v.xyz * v.a * (1 - a) + float3(0, 0, 1e-5)), k);
    }
}
