// Layer compositing in UV space, one dispatch per mask effect and per layer (interpreted, see plan E4).
// Accumulators: BaseColor (rgb), Material (roughness, metallic, specular, ao), Height (r), Emission (rgb).
#include "common.hlsli"
#include "noise.hlsli"

static const uint NoTexture = 0xFFFFFFFF;

// ---------- Clear ----------
struct ClearConstants { uint Color; uint Material; uint Height; uint Emission; uint Size; uint NormalDetail; uint Pad1; uint Pad2; };
ConstantBuffer<ClearConstants> CL : register(b0);

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSClear(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= CL.Size || id.y >= CL.Size) return;
    RWTexture2D<float4> c = ResourceDescriptorHeap[CL.Color];
    RWTexture2D<float4> m = ResourceDescriptorHeap[CL.Material];
    RWTexture2D<float> h = ResourceDescriptorHeap[CL.Height];
    RWTexture2D<float4> e = ResourceDescriptorHeap[CL.Emission];
    c[id.xy] = float4(0.5, 0.5, 0.5, 1);
    m[id.xy] = float4(0.5, 0, 0.5, 1);
    h[id.xy] = 0;
    e[id.xy] = 0;
    RWTexture2D<float4> nd = ResourceDescriptorHeap[CL.NormalDetail];
    nd[id.xy] = float4(0, 0, 1, 0);
}

// ---------- Image sampling for fills and image masks (UV or triplanar, mip from texel density) ----------
float2 TexelUv(uint2 px, uint size) { return float2((px.x + 0.5) / size, 1 - (px.y + 0.5) / size); }

/// Texel world size, from the position bake (for mip selection in triplanar mode).
float TexelWorld(uint posMap, uint2 px, uint size)
{
    Texture2D<float4> pos = ResourceDescriptorHeap[posMap];
    uint2 q = uint2(min(px.x + 1, size - 1), px.y);
    return max(length(pos[q].xyz - pos[px].xyz), 1e-6);
}

float3 TriWeights(float3 n, float sharpness)
{
    float3 w = pow(abs(n), lerp(1, 12, 1 - sharpness));
    return w / max(w.x + w.y + w.z, 1e-5);
}

float4 SampleImage(uint map, uint projection, float tiling, float sharpness, uint2 px, uint size, float3 p, float3 n, float3 bmin, float invExtent, float texelWorld)
{
    Texture2D<float4> t = ResourceDescriptorHeap[map];
    uint w, h, mips; t.GetDimensions(0, w, h, mips);
    if (projection == 0)
    {
        float lod = log2(max(w * tiling / size, 1e-4));
        return t.SampleLevel(AnisoWrap, TexelUv(px, size) * tiling * float2(1, -1), lod);
    }
    float s = tiling * invExtent;
    float3 q = (p - bmin) * s;
    float lod = log2(max(w * texelWorld * s, 1e-4));
    float3 wt = TriWeights(n, sharpness);
    return t.SampleLevel(AnisoWrap, q.zy, lod) * wt.x + t.SampleLevel(AnisoWrap, q.xz, lod) * wt.y + t.SampleLevel(AnisoWrap, q.xy, lod) * wt.z;
}

// ---------- Mask effects ----------
struct MaskConstants
{
    uint Pos; uint Nrm; uint Bake; uint Dst;
    uint Size; uint Op; uint Blend; float Opacity;
    float3 BoundsMin; float InvExtent;
    float4 Params[3];
    uint Parent; float3 InvSize;
    uint ThickMap; uint IdMap; uint Pad0; uint Pad1;
};
ConstantBuffer<MaskConstants> M : register(b0);

// Root constants pack arrays tightly only as float4, so parameters are read through this helper.
float Prm(uint i) { return M.Params[i >> 2][i & 3]; }

float Breakup(float3 pn, float scale, float amount, uint seed)
{
    return lerp(0.5, Fbm(pn * scale, 4, 0.55, seed), amount);
}

static uint2 CurrentPx;
float Generate(uint op, float3 P, float3 N, float2 bake, float3 pn, float current)
{
    switch (op)
    {
        case 1: return Prm(0);
        case 2: return ContrastBalance(Fbm(pn * Prm(0), (uint)Prm(1), Prm(2), (uint)Prm(5)), Prm(3), Prm(4));
        case 3: return ContrastBalance(1 - Cells(pn * Prm(0), (uint)Prm(3)), Prm(1), Prm(2));
        case 4: // Edge wear: convexity above a threshold driven by amount, broken up by noise.
        {
            float convex = saturate((bake.y - 0.5) * 2);
            float b = Breakup(pn, Prm(2), Prm(3), (uint)Prm(4));
            float threshold = 1 - Prm(0);
            float width = lerp(0.5, 0.02, Prm(1));
            return smoothstep(threshold - width, threshold + width, convex + (b - 0.5) * 0.6);
        }
        case 5: // Dirt: concavity and occlusion.
        {
            float concave = saturate((0.5 - bake.y) * 2);
            float occl = 1 - bake.x;
            float v = lerp(concave, occl, Prm(2));
            float b = Breakup(pn, Prm(3), Prm(4), (uint)Prm(5));
            float threshold = 1 - Prm(0);
            float width = lerp(0.5, 0.02, Prm(1));
            return smoothstep(threshold - width, threshold + width, v + (b - 0.5) * 0.6);
        }
        case 6: return ContrastBalance(bake.x, Prm(0), Prm(1));
        case 7: return ContrastBalance(bake.y, Prm(0), Prm(1));
        case 8: // Position gradient along X/Y/Z inside the model bounds.
        {
            float3 unit = (P - M.BoundsMin) * M.InvSize;
            float t = unit[(uint)Prm(0)];
            float a = Prm(1), b = Prm(2);
            return abs(b - a) < 1e-4 ? step(a, t) : saturate((t - a) / (b - a));
        }
        case 9: // World direction.
        {
            static const float3 dirs[6] = { float3(0, 1, 0), float3(0, -1, 0), float3(1, 0, 0), float3(-1, 0, 0), float3(0, 0, 1), float3(0, 0, -1) };
            float d = dot(N, dirs[(uint)Prm(0)]);
            float edge = 1 - Prm(1) * 2;
            float width = lerp(0.5, 0.01, Prm(2));
            return smoothstep(edge - width, edge + width, d);
        }
        case 10: // image (grunge) mask: texture in Parent
        {
            if (M.Parent == NoTexture) return 0;
            float tw = TexelWorld(M.Pos, CurrentPx, M.Size);
            float v = SampleImage(M.Parent, (uint)Prm(1), Prm(2), 0.5, CurrentPx, M.Size, P, N, M.BoundsMin, M.InvExtent, tw).r;
            return ContrastBalance(v, Prm(3), Prm(4));
        }
        case 11: // thickness bake (white = thick)
        {
            Texture2D<float> thick = ResourceDescriptorHeap[M.ThickMap];
            float v = thick[CurrentPx];
            return ContrastBalance(Prm(2) > 0.5 ? 1 - v : v, Prm(0), Prm(1));
        }
        case 12: // ID map: one part (index in the alpha of the ID bake)
        {
            Texture2D<float4> ids = ResourceDescriptorHeap[M.IdMap];
            return abs(ids[CurrentPx].a * 255 - Prm(0)) < 0.5 ? 1 : 0;
        }
        case 13: // anchor point: stack height (x) or color brightness (y) at an anchor below
        {
            if (M.Parent == NoTexture) return 0;
            Texture2D<float2> anchor = ResourceDescriptorHeap[M.Parent];
            float2 a = anchor[CurrentPx];
            return ContrastBalance(Prm(1) > 0.5 ? a.y : saturate(a.x), Prm(2), Prm(3));
        }
        case 20: // Levels on the mask below.
        {
            float v = saturate((current - Prm(0)) / max(Prm(1) - Prm(0), 1e-4));
            v = pow(v, 1 / max(Prm(2), 0.01));
            return lerp(Prm(3), Prm(4), v);
        }
        case 21: return 1 - current;
        case 22: // hand-painted mask (texture in Parent; none painted yet = black)
        {
            if (M.Parent == NoTexture) return 0;
            Texture2D<float> paint = ResourceDescriptorHeap[M.Parent];
            return paint[CurrentPx];
        }
        default: return current;
    }
}

float BlendMask(float dst, float src, uint mode, float opacity)
{
    float r;
    switch (mode)
    {
        case 1: r = dst * src; break;
        case 2: r = dst + src; break;
        case 3: r = dst - src; break;
        case 4: r = min(dst, src); break;
        case 5: r = max(dst, src); break;
        default: r = src; break;
    }
    return saturate(lerp(dst, r, opacity));
}

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSMaskOp(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= M.Size || id.y >= M.Size) return;
    RWTexture2D<float> dst = ResourceDescriptorHeap[M.Dst];
    if (M.Op == 0) { dst[id.xy] = Prm(0); return; } // init
    if (M.Op == 31) { dst[id.xy] = dst[id.xy] * Prm(0); return; } // scale (group opacity)
    if (M.Op == 30) // multiply with the parent (group) mask
    {
        Texture2D<float> parent = ResourceDescriptorHeap[M.Parent];
        dst[id.xy] = dst[id.xy] * parent[id.xy];
        return;
    }
    Texture2D<float4> posMap = ResourceDescriptorHeap[M.Pos];
    Texture2D<float4> nrmMap = ResourceDescriptorHeap[M.Nrm];
    Texture2D<float2> bakeMap = ResourceDescriptorHeap[M.Bake];
    float4 p = posMap[id.xy];
    float3 n = normalize(nrmMap[id.xy].xyz + 1e-6);
    float3 pn = (p.xyz - M.BoundsMin) * M.InvExtent;
    float current = dst[id.xy];
    CurrentPx = id.xy;
    float v = Generate(M.Op, p.xyz, n, bakeMap[id.xy], pn, current);
    dst[id.xy] = BlendMask(current, v, M.Blend, M.Opacity);
}

// ---------- Layers ----------
struct LayerConstants
{
    uint Color; uint Material; uint Height; uint Emission;
    uint Mask; uint Size; uint Blend; uint Channels;
    float3 BaseColor; float Opacity;
    float Roughness; float Metallic; float Specular; float Ao;
    float HeightValue; float3 EmissionColor;
    uint Extra; uint Slot; uint Pos; uint Nrm;
    uint Tan; uint NormalDetail; float InvExtent; float Pad0;
    float3 BMin; float Pad1;
};
ConstantBuffer<LayerConstants> L : register(b0);

/// Images of a fill layer (StructuredBuffer, one slot per layer of a composite pass).
struct FillExtra
{
    uint ColorMap; uint RoughMap; uint MetalMap; uint NormalMap;
    uint HeightMap; uint AoMap; uint EmissionMap; uint OpacityMap;
    uint Projection; float Tiling; float Sharpness; float NormalStrength;
    float OpacityValue; uint NormalFlipY; float Pad0; float Pad1;
};

float3 UnpackNormal(float4 v, FillExtra x)
{
    float3 n = v.xyz * 2 - 1;
    if (x.NormalFlipY) n.y = -n.y;
    n.xy *= x.NormalStrength;
    return normalize(float3(n.xy, max(n.z, 1e-3)));
}

/// Normal map in the texel's tangent space. UV: as stored. Triplanar: whiteout blend in world space, then into tangent space.
float3 LayerNormal(FillExtra x, uint2 px, float3 p, float3 n, float4 tan, float texelWorld)
{
    if (x.Projection == 0)
        return UnpackNormal(SampleImage(x.NormalMap, 0, x.Tiling, x.Sharpness, px, L.Size, p, n, L.BMin, L.InvExtent, texelWorld), x);
    Texture2D<float4> t = ResourceDescriptorHeap[x.NormalMap];
    uint w, h, mips; t.GetDimensions(0, w, h, mips);
    float s = x.Tiling * L.InvExtent;
    float3 q = (p - L.BMin) * s;
    float lod = log2(max(w * texelWorld * s, 1e-4));
    float3 tx = UnpackNormal(t.SampleLevel(AnisoWrap, q.zy, lod), x), ty = UnpackNormal(t.SampleLevel(AnisoWrap, q.xz, lod), x), tz = UnpackNormal(t.SampleLevel(AnisoWrap, q.xy, lod), x);
    float3 sg = select(n < 0, -1.0, 1.0);
    tx.x *= sg.x; ty.x *= sg.y; tz.x *= -sg.z;
    tx = float3(tx.xy + n.zy, abs(tx.z) * n.x);
    ty = float3(ty.xy + n.xz, abs(ty.z) * n.y);
    tz = float3(tz.xy + n.xy, abs(tz.z) * n.z);
    float3 wt = TriWeights(n, x.Sharpness);
    float3 wn = normalize(tx.zyx * wt.x + ty.xzy * wt.y + tz.xyz * wt.z);
    float3 T = tan.xyz;
    if (dot(T, T) < 0.25) T = normalize(cross(abs(n.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0), n));
    T = normalize(T - n * dot(n, T));
    float3 B = cross(n, T) * (tan.w < 0 ? -1 : 1);
    return normalize(float3(dot(wn, T), dot(wn, B), dot(wn, n)));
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

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSLayerFill(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= L.Size || id.y >= L.Size) return;
    float a = L.Opacity;
    if (L.Mask != NoTexture) { Texture2D<float> mask = ResourceDescriptorHeap[L.Mask]; a *= mask[id.xy]; }
    if (a <= 0) return;
    StructuredBuffer<FillExtra> extras = ResourceDescriptorHeap[L.Extra];
    FillExtra x = extras[L.Slot];
    Texture2D<float4> posMap = ResourceDescriptorHeap[L.Pos];
    Texture2D<float4> nrmMap = ResourceDescriptorHeap[L.Nrm];
    float3 p = posMap[id.xy].xyz, n = normalize(nrmMap[id.xy].xyz + 1e-6);
    float tw = TexelWorld(L.Pos, id.xy, L.Size);
    #define IMG(map) SampleImage(map, x.Projection, x.Tiling, x.Sharpness, id.xy, L.Size, p, n, L.BMin, L.InvExtent, tw)
    float3 color = L.BaseColor;
    if (x.ColorMap != NoTexture) color *= SrgbToLinear(IMG(x.ColorMap).rgb);
    float rough = x.RoughMap != NoTexture ? IMG(x.RoughMap).r : L.Roughness;
    float metal = x.MetalMap != NoTexture ? IMG(x.MetalMap).r : L.Metallic;
    float ao = L.Ao * (x.AoMap != NoTexture ? IMG(x.AoMap).r : 1);
    float height = x.HeightMap != NoTexture ? (IMG(x.HeightMap).r * 2 - 1) * (abs(L.HeightValue) > 1e-4 ? L.HeightValue : 1) : L.HeightValue;
    float3 emission = L.EmissionColor * (x.EmissionMap != NoTexture ? SrgbToLinear(IMG(x.EmissionMap).rgb) : 1);
    float opacity = x.OpacityValue * (x.OpacityMap != NoTexture ? IMG(x.OpacityMap).r : 1);
    if (L.Channels & 1) { RWTexture2D<float4> c = ResourceDescriptorHeap[L.Color]; float4 v = c[id.xy]; c[id.xy] = float4(saturate(Blend3(v.rgb, color, L.Blend, a)), v.a); }
    if (L.Channels & 256) { RWTexture2D<float4> c = ResourceDescriptorHeap[L.Color]; float4 v = c[id.xy]; c[id.xy] = float4(v.rgb, saturate(lerp(v.a, opacity, a))); }
    if (L.Channels & 30)
    {
        RWTexture2D<float4> m = ResourceDescriptorHeap[L.Material];
        float4 v = m[id.xy];
        if (L.Channels & 2) v.x = Blend1(v.x, rough, L.Blend, a);
        if (L.Channels & 4) v.y = Blend1(v.y, metal, L.Blend, a);
        if (L.Channels & 8) v.z = Blend1(v.z, L.Specular, L.Blend, a);
        if (L.Channels & 16) v.w = Blend1(v.w, ao, L.Blend, a);
        m[id.xy] = saturate(v);
    }
    if (L.Channels & 32) { RWTexture2D<float> h = ResourceDescriptorHeap[L.Height]; h[id.xy] = clamp(Blend1(h[id.xy], height, L.Blend, a), -1, 1); }
    if (L.Channels & 64) { RWTexture2D<float4> e = ResourceDescriptorHeap[L.Emission]; e[id.xy] = float4(max(Blend3(e[id.xy].rgb, emission, L.Blend, a), 0), 1); }
    if ((L.Channels & 128) && x.NormalMap != NoTexture)
    {
        Texture2D<float4> tanMap = ResourceDescriptorHeap[L.Tan];
        float3 ln = LayerNormal(x, id.xy, p, n, tanMap[id.xy], tw);
        RWTexture2D<float4> nd = ResourceDescriptorHeap[L.NormalDetail];
        nd[id.xy] = float4(normalize(lerp(nd[id.xy].xyz, ln, a)), 1);
    }
    #undef IMG
}

// ---------- Paint layers: per channel value + coverage, blended like fill layers ----------
struct PaintConstants
{
    uint Color; uint Material; uint Height; uint Emission;
    uint Mask; uint Size; uint Blend; uint Channels;
    uint P0; uint P1; uint P2; uint P3;
    float Opacity; uint Pad0; uint Pad1; uint Pad2;
};
ConstantBuffer<PaintConstants> PL : register(b0);

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSLayerPaint(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= PL.Size || id.y >= PL.Size) return;
    float a = PL.Opacity;
    if (PL.Mask != NoTexture) { Texture2D<float> mask = ResourceDescriptorHeap[PL.Mask]; a *= mask[id.xy]; }
    if (a <= 0) return;
    Texture2D<float4> p0 = ResourceDescriptorHeap[PL.P0];
    Texture2D<float4> p1 = ResourceDescriptorHeap[PL.P1];
    Texture2D<float4> p2 = ResourceDescriptorHeap[PL.P2];
    Texture2D<float4> p3 = ResourceDescriptorHeap[PL.P3];
    float4 c = p0[id.xy], m = p1[id.xy], h = p2[id.xy], e = p3[id.xy];
    if ((PL.Channels & 1) && c.a > 0) { RWTexture2D<float4> t = ResourceDescriptorHeap[PL.Color]; float4 v = t[id.xy]; t[id.xy] = float4(saturate(Blend3(v.rgb, c.rgb, PL.Blend, a * c.a)), v.a); }
    if ((PL.Channels & 32) && h.w > 0) { RWTexture2D<float4> t = ResourceDescriptorHeap[PL.Color]; float4 v = t[id.xy]; t[id.xy] = float4(v.rgb, saturate(lerp(v.a, h.z, a * h.w))); }
    if ((PL.Channels & 6) && (m.y > 0 || m.w > 0))
    {
        RWTexture2D<float4> t = ResourceDescriptorHeap[PL.Material];
        float4 v = t[id.xy];
        if (PL.Channels & 2) v.x = Blend1(v.x, m.x, PL.Blend, a * m.y);
        if (PL.Channels & 4) v.y = Blend1(v.y, m.z, PL.Blend, a * m.w);
        t[id.xy] = saturate(v);
    }
    if ((PL.Channels & 8) && h.y > 0) { RWTexture2D<float> t = ResourceDescriptorHeap[PL.Height]; t[id.xy] = clamp(Blend1(t[id.xy], h.x, PL.Blend, a * h.y), -1, 1); }
    if ((PL.Channels & 16) && e.a > 0) { RWTexture2D<float4> t = ResourceDescriptorHeap[PL.Emission]; float4 v = t[id.xy]; t[id.xy] = float4(max(Blend3(v.rgb, e.rgb, PL.Blend, a * e.a), 0), 1); }
}

// ---------- Anchor snapshot: height and color brightness of the stack so far ----------
struct AnchorConstants { uint Color; uint Height; uint Dst; uint Size; };
ConstantBuffer<AnchorConstants> AN : register(b0);

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSAnchor(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= AN.Size || id.y >= AN.Size) return;
    RWTexture2D<float4> c = ResourceDescriptorHeap[AN.Color];
    RWTexture2D<float> h = ResourceDescriptorHeap[AN.Height];
    RWTexture2D<float2> dst = ResourceDescriptorHeap[AN.Dst];
    dst[id.xy] = float2(h[id.xy], dot(c[id.xy].rgb, float3(0.2126, 0.7152, 0.0722)));
}

// ---------- Finalize: height -> tangent-space normal (OpenGL convention, +Y = +V) ----------
struct FinalConstants { uint Pos; uint Height; uint Normal; uint Size; float Depth; uint NormalDetail; uint Baked; uint Pad2; };
ConstantBuffer<FinalConstants> F : register(b0);

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSFinalize(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= F.Size || id.y >= F.Size) return;
    Texture2D<float4> pos = ResourceDescriptorHeap[F.Pos];
    Texture2D<float> height = ResourceDescriptorHeap[F.Height];
    RWTexture2D<float4> nrm = ResourceDescriptorHeap[F.Normal];
    int2 p = int2(id.xy);
    int mx = int(F.Size) - 1;
    int2 l = int2(max(p.x - 1, 0), p.y), r = int2(min(p.x + 1, mx), p.y);
    int2 u = int2(p.x, max(p.y - 1, 0)), d = int2(p.x, min(p.y + 1, mx));
    // World size of a texel step, from the position bake (keeps bumps consistent across UV scale).
    float su = max(length(pos[r].xyz - pos[l].xyz) * 0.5, 1e-6);
    float sv = max(length(pos[d].xyz - pos[u].xyz) * 0.5, 1e-6);
    float dhdu = (height[r] - height[l]) * 0.5 * F.Depth / su;
    float dhdv = (height[u] - height[d]) * 0.5 * F.Depth / sv; // row up = +V
    float3 hn = normalize(float3(-dhdu, -dhdv, 1));
    Texture2D<float4> detail = ResourceDescriptorHeap[F.NormalDetail];
    Texture2D<float4> baked = ResourceDescriptorHeap[F.Baked];
    float3 bn = baked[id.xy].xyz, ln = detail[id.xy].xyz;
    // Normal channel on top of the baked mesh normal.
    float3 bt = bn + float3(0, 0, 1), bu = ln * float3(-1, -1, 1);
    float3 dn = normalize(bt * dot(bt, bu) / bt.z - bu);
    // Reoriented normal mapping: height detail on top of the normal channel.
    float3 rt = hn + float3(0, 0, 1), ru = dn * float3(-1, -1, 1);
    nrm[id.xy] = float4(normalize(rt * dot(rt, ru) / rt.z - ru), 1);
}
