// Painting: picking (ray queries), brush dabs and fills in UV space, resampling.
// Dabs are world-space spheres around the brush center: every texel knows its world position (position bake), so a
// stroke crosses UV seams without gaps. Dilated border texels carry the neighbor's position and get painted too.
#include "common.hlsli"

struct Vertex { float3 Pos; float3 Normal; float4 Tangent; float2 Uv; };
static const uint NoTexture = 0xFFFFFFFF;

// ---------- Picking ----------
struct PickRay { float3 Origin; float Pad0; float3 Dir; float Pad1; };
struct PickHit { float3 Pos; float T; float3 Normal; uint Instance; float2 Uv; uint Primitive; uint Hit; };
struct PickConstants { uint Rays; uint Hits; uint Tlas; uint Table; uint Count; uint Pad0; uint Pad1; uint Pad2; };
ConstantBuffer<PickConstants> PK : register(b0);

[RootSignature(SP_RS)] [numthreads(64, 1, 1)]
void CSPick(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= PK.Count) return;
    StructuredBuffer<PickRay> rays = ResourceDescriptorHeap[PK.Rays];
    RWStructuredBuffer<PickHit> hits = ResourceDescriptorHeap[PK.Hits];
    RaytracingAccelerationStructure tlas = ResourceDescriptorHeap[PK.Tlas];
    StructuredBuffer<uint2> table = ResourceDescriptorHeap[PK.Table];
    PickRay r = rays[id.x];
    RayQuery<RAY_FLAG_FORCE_OPAQUE> q;
    RayDesc ray; ray.Origin = r.Origin; ray.Direction = r.Dir; ray.TMin = 0; ray.TMax = 1e30;
    q.TraceRayInline(tlas, RAY_FLAG_NONE, 0xFF, ray);
    q.Proceed();
    PickHit h = (PickHit)0;
    if (q.CommittedStatus() == COMMITTED_TRIANGLE_HIT)
    {
        uint inst = q.CommittedInstanceIndex(), prim = q.CommittedPrimitiveIndex();
        float2 b = q.CommittedTriangleBarycentrics();
        StructuredBuffer<Vertex> vb = ResourceDescriptorHeap[table[inst].x];
        StructuredBuffer<uint> ib = ResourceDescriptorHeap[table[inst].y];
        Vertex v0 = vb[ib[prim * 3]], v1 = vb[ib[prim * 3 + 1]], v2 = vb[ib[prim * 3 + 2]];
        float w = 1 - b.x - b.y;
        h.Pos = r.Origin + r.Dir * q.CommittedRayT();
        h.T = q.CommittedRayT();
        float3 n = normalize(v0.Normal * w + v1.Normal * b.x + v2.Normal * b.y);
        h.Normal = dot(n, r.Dir) > 0 ? -n : n;
        h.Uv = v0.Uv * w + v1.Uv * b.x + v2.Uv * b.y;
        h.Instance = inst; h.Primitive = prim; h.Hit = 1;
    }
    hits[id.x] = h;
}

// ---------- Brush ----------
struct Dab { float3 Center; float Radius; float Flow; float Angle; float Pad0; float Pad1; };

struct BrushParams
{
    uint Pos; uint Nrm; uint Tlas; uint Cov;
    uint T0; uint T1; uint T2; uint T3;
    uint S0; uint S1; uint S2; uint S3;
    uint Flags; uint Size; uint TileSize; uint TilesPerRow;
    uint DabCount; uint Mode; uint Channels; uint Alpha;
    float3 Color; float Opacity;
    float Rough; float Metal; float Height; float Hardness;
    float3 Emission; uint Occlusion;
    float3 CamPos; float Bias;
    float3 CamRight; float OpacityValue;
    float3 CamUp; uint UvSpace;
    float3 CamFwd; float Pad1;
    // Fill
    uint Ids; uint Nearest; uint Islands; uint FillMode;
    uint FillPart; uint FillTriangle; uint FillIsland; uint Pad2;
};
struct BrushConstants { uint Brush; uint Dabs; uint Pad0; uint Pad1; };
ConstantBuffer<BrushConstants> BC : register(b0);

float4 Over(float4 s, float3 v, float k) // straight-alpha "over": new value with coverage k on top of s
{
    float a = k + s.a * (1 - k);
    return a > 1e-5 ? float4((v * k + s.rgb * s.a * (1 - k)) / a, a) : float4(s.rgb, 0);
}
float2 Over1(float2 s, float v, float k)
{
    float a = k + s.y * (1 - k);
    return a > 1e-5 ? float2((v * k + s.x * s.y * (1 - k)) / a, a) : float2(s.x, 0);
}

/// Writes the brush material with strength k into the paint textures at px (start values from the stroke-start copies).
void Apply(BrushParams B, uint2 px, float k)
{
    if (B.Mode >= 2) // paint mask
    {
        Texture2D<float> s0 = ResourceDescriptorHeap[B.S0];
        RWTexture2D<float> t0 = ResourceDescriptorHeap[B.T0];
        t0[px] = lerp(s0[px], B.Mode == 2 ? 1.0 : 0.0, k);
        return;
    }
    Texture2D<float4> s0 = ResourceDescriptorHeap[B.S0];
    Texture2D<float4> s1 = ResourceDescriptorHeap[B.S1];
    Texture2D<float4> s2 = ResourceDescriptorHeap[B.S2];
    Texture2D<float4> s3 = ResourceDescriptorHeap[B.S3];
    RWTexture2D<float4> t0 = ResourceDescriptorHeap[B.T0];
    RWTexture2D<float4> t1 = ResourceDescriptorHeap[B.T1];
    RWTexture2D<float4> t2 = ResourceDescriptorHeap[B.T2];
    RWTexture2D<float4> t3 = ResourceDescriptorHeap[B.T3];
    float4 c = s0[px], m = s1[px], h = s2[px], e = s3[px];
    bool erase = B.Mode == 1;
    if (B.Channels & 1) c = erase ? float4(c.rgb, c.a * (1 - k)) : Over(c, B.Color, k);
    if (B.Channels & 2) m.xy = erase ? float2(m.x, m.y * (1 - k)) : Over1(m.xy, B.Rough, k);
    if (B.Channels & 4) m.zw = erase ? float2(m.z, m.w * (1 - k)) : Over1(m.zw, B.Metal, k);
    if (B.Channels & 8) h.xy = erase ? float2(h.x, h.y * (1 - k)) : Over1(h.xy, B.Height, k);
    if (B.Channels & 32) h.zw = erase ? float2(h.z, h.w * (1 - k)) : Over1(h.zw, B.OpacityValue, k);
    if (B.Channels & 16) e = erase ? float4(e.rgb, e.a * (1 - k)) : Over(e, B.Emission, k);
    t0[px] = c; t1[px] = m; t2[px] = h; t3[px] = e;
}

void MarkTile(BrushParams B, uint2 px)
{
    RWByteAddressBuffer flags = ResourceDescriptorHeap[B.Flags];
    uint tile = (px.y / B.TileSize) * B.TilesPerRow + px.x / B.TileSize;
    flags.Store(tile * 4, 1);
}

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSDabs(uint3 id : SV_DispatchThreadID)
{
    StructuredBuffer<BrushParams> bp = ResourceDescriptorHeap[BC.Brush];
    BrushParams B = bp[0];
    uint2 px = id.xy;
    if (px.x >= B.Size || px.y >= B.Size) return;
    Texture2D<float4> posMap = ResourceDescriptorHeap[B.Pos];
    float4 p = posMap[px];
    if (p.w <= 0) return;
    Texture2D<float4> nrmMap = ResourceDescriptorHeap[B.Nrm];
    float3 n = normalize(nrmMap[px].xyz + 1e-6);
    float3 toCam = B.CamPos - p.xyz;
    float camDist = length(toCam);
    // 2D UV view: dabs live in UV space (center.xy = UV, radius in UV units), no facing or occlusion test.
    float2 texUv = float2((px.x + 0.5) / B.Size, 1 - (px.y + 0.5) / B.Size);
    if (!B.UvSpace && dot(n, toCam / camDist) < 0.02) return; // only surfaces facing the camera
    StructuredBuffer<Dab> dabs = ResourceDescriptorHeap[BC.Dabs];
    RWTexture2D<float> covTex = ResourceDescriptorHeap[B.Cov];
    float cov = covTex[px], start = cov;
    int visible = -1; // -1 unknown, 0 hidden, 1 visible
    for (uint i = 0; i < B.DabCount; i++)
    {
        Dab d = dabs[i];
        float3 v = B.UvSpace ? float3(texUv - d.Center.xy, 0) : p.xyz - d.Center;
        if (dot(v, v) > d.Radius * d.Radius) continue;
        float2 xy = B.UvSpace ? v.xy / d.Radius : float2(dot(v, B.CamRight), dot(v, B.CamUp)) / d.Radius;
        float sa = sin(d.Angle), ca = cos(d.Angle);
        xy = float2(ca * xy.x - sa * xy.y, sa * xy.x + ca * xy.y);
        float a;
        if (B.Alpha != NoTexture)
        {
            Texture2D<float> alpha = ResourceDescriptorHeap[B.Alpha];
            float2 uv = float2(xy.x, -xy.y) * 0.5 + 0.5;
            a = any(uv < 0) || any(uv > 1) ? 0 : alpha.SampleLevel(LinearClamp, uv, 0);
        }
        else a = saturate((1 - length(xy)) / max(1 - B.Hardness, 1e-3));
        if (a <= 0) continue;
        if (B.Occlusion && !B.UvSpace && visible < 0)
        {
            RaytracingAccelerationStructure tlas = ResourceDescriptorHeap[B.Tlas];
            RayQuery<RAY_FLAG_FORCE_OPAQUE | RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH> q;
            RayDesc ray; ray.Origin = p.xyz + n * B.Bias; ray.Direction = toCam / camDist; ray.TMin = B.Bias; ray.TMax = camDist - B.Bias;
            q.TraceRayInline(tlas, RAY_FLAG_NONE, 0xFF, ray);
            q.Proceed();
            visible = q.CommittedStatus() == COMMITTED_TRIANGLE_HIT ? 0 : 1;
        }
        if (visible == 0) return;
        cov = cov + (1 - cov) * saturate(a * d.Flow);
    }
    if (cov == start) return;
    covTex[px] = cov;
    Apply(B, px, B.Opacity * cov);
    MarkTile(B, px);
}

// ---------- Fill (polygon fill tool): part, UV island, triangle or the whole set ----------
[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSFill(uint3 id : SV_DispatchThreadID)
{
    StructuredBuffer<BrushParams> bp = ResourceDescriptorHeap[BC.Brush];
    BrushParams B = bp[0];
    uint2 px = id.xy;
    if (px.x >= B.Size || px.y >= B.Size) return;
    Texture2D<float4> posMap = ResourceDescriptorHeap[B.Pos];
    if (posMap[px].w <= 0) return;
    Texture2D<uint> nearest = ResourceDescriptorHeap[B.Nearest];
    Texture2D<uint> ids = ResourceDescriptorHeap[B.Ids];
    uint nn = nearest[px];
    uint2 src = nn == 0xFFFFFFFF ? px : uint2(nn & 0xFFFF, nn >> 16);
    uint idv = ids[src];
    if (idv == 0) return;
    uint part = (idv >> 24) - 1, tri = idv & 0xFFFFFF;
    bool match;
    switch (B.FillMode)
    {
        case 0: match = part == B.FillPart; break;
        case 1: match = part == B.FillPart && tri == B.FillTriangle; break;
        case 2: { StructuredBuffer<uint> islands = ResourceDescriptorHeap[B.Islands]; match = part == B.FillPart && islands[tri] == B.FillIsland; break; }
        default: match = true; break;
    }
    if (!match) return;
    Apply(B, px, B.Opacity);
    MarkTile(B, px);
}

// ---------- Resample (resolution change) and clear ----------
struct ResampleConstants { uint Src; uint Dst; uint Size; uint Pad0; };
ConstantBuffer<ResampleConstants> RS : register(b0);

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSResample(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= RS.Size || id.y >= RS.Size) return;
    Texture2D<float4> src = ResourceDescriptorHeap[RS.Src];
    RWTexture2D<float4> dst = ResourceDescriptorHeap[RS.Dst];
    dst[id.xy] = src.SampleLevel(LinearClamp, (id.xy + 0.5) / RS.Size, 0);
}

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSClearPaint(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= RS.Size || id.y >= RS.Size) return;
    RWTexture2D<float4> dst = ResourceDescriptorHeap[RS.Dst];
    dst[id.xy] = 0;
}
