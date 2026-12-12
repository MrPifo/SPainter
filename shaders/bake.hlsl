// Mesh attribute bakes per texture set: UV raster (position, normal, coverage), dilation, and ray traced AO + curvature.
// UV origin is bottom-left (internal convention); texture row 0 is the top, so v = 1 is row 0.
#include "common.hlsli"
#include "noise.hlsli"

struct Vertex { float3 Pos; float3 Normal; float4 Tangent; float2 Uv; };

// ---------- UV raster ----------
struct RasterConstants { uint Vertices; uint Part; uint TriOffset; uint Pad2; };
ConstantBuffer<RasterConstants> R : register(b0);

struct RasterOut { float4 Pos : SV_Position; float3 World : WORLD; float3 Normal : NORMAL; float4 Tangent : TANGENT; };

[RootSignature(SP_RS)]
RasterOut VSRaster(uint id : SV_VertexID)
{
    StructuredBuffer<Vertex> vb = ResourceDescriptorHeap[R.Vertices];
    Vertex v = vb[id];
    RasterOut o;
    o.Pos = float4(v.Uv * 2 - 1, 0, 1);
    o.World = v.Pos;
    o.Normal = v.Normal;
    o.Tangent = v.Tangent;
    return o;
}

struct RasterTargets { float4 Pos : SV_Target0; float4 Normal : SV_Target1; uint Id : SV_Target2; float4 Tangent : SV_Target3; };

[RootSignature(SP_RS)]
RasterTargets PSRaster(RasterOut i, uint prim : SV_PrimitiveID)
{
    RasterTargets t;
    t.Pos = float4(i.World, 1);
    t.Normal = float4(normalize(i.Normal), 1);
    t.Id = ((R.Part + 1) << 24) | ((prim + R.TriOffset) & 0xFFFFFF); // 0 = no triangle
    t.Tangent = float4(normalize(i.Tangent.xyz), i.Tangent.w >= 0 ? 1 : -1);
    return t;
}

// ---------- Dilation: uncovered texels copy the nearest covered texel (w = 0.5 marks them) ----------
struct DilateConstants { uint SrcPos; uint SrcNrm; uint DstPos; uint DstNrm; uint Size; int Radius; uint Pad0; uint Pad1; };
ConstantBuffer<DilateConstants> D : register(b0);

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSDilate(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= D.Size || id.y >= D.Size) return;
    Texture2D<float4> sp = ResourceDescriptorHeap[D.SrcPos];
    Texture2D<float4> sn = ResourceDescriptorHeap[D.SrcNrm];
    RWTexture2D<float4> dp = ResourceDescriptorHeap[D.DstPos];
    RWTexture2D<float4> dn = ResourceDescriptorHeap[D.DstNrm];
    float4 p = sp[id.xy];
    if (p.w > 0) { dp[id.xy] = p; dn[id.xy] = sn[id.xy]; return; }
    int best = 1 << 30; int2 at = int2(-1, -1);
    for (int r = 1; r <= D.Radius && best == 1 << 30; r++)
        for (int y = -r; y <= r; y++)
            for (int x = -r; x <= r; x++)
            {
                if (max(abs(x), abs(y)) != r) continue;
                int2 q = int2(id.xy) + int2(x, y);
                if (any(q < 0) || any(q >= int(D.Size))) continue;
                int d = x * x + y * y;
                if (d < best && sp[q].w > 0) { best = d; at = q; }
            }
    if (at.x < 0) { dp[id.xy] = 0; dn[id.xy] = 0; return; }
    dp[id.xy] = float4(sp[at].xyz, 0.5);
    dn[id.xy] = float4(sn[at].xyz, 0.5);
}

// ---------- Ray traced AO and curvature (inline ray queries) ----------
struct RayConstants
{
    uint Pos; uint Nrm; uint Tlas; uint Dst;
    uint Size; uint AoSamples; float AoDistance; float CurvRadius;
    float Bias; uint Seed; uint RowStart; uint RowCount;
};
ConstantBuffer<RayConstants> K : register(b0);

void Basis(float3 n, out float3 t, out float3 b)
{
    float3 up = abs(n.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0);
    t = normalize(cross(up, n));
    b = cross(n, t);
}

/// Distance to the first hit along the ray, or -1 for a miss.
float Trace(RaytracingAccelerationStructure tlas, float3 o, float3 d, float tmin, float tmax, bool anyHit)
{
    RayQuery<RAY_FLAG_FORCE_OPAQUE> q;
    RayDesc ray; ray.Origin = o; ray.Direction = d; ray.TMin = tmin; ray.TMax = tmax;
    q.TraceRayInline(tlas, anyHit ? RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH : RAY_FLAG_NONE, 0xFF, ray);
    q.Proceed();
    return q.CommittedStatus() == COMMITTED_TRIANGLE_HIT ? q.CommittedRayT() : -1;
}

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSRayBake(uint3 id : SV_DispatchThreadID)
{
    uint2 px = uint2(id.x, id.y + K.RowStart);
    if (px.x >= K.Size || px.y >= K.Size || id.y >= K.RowCount) return;
    Texture2D<float4> posMap = ResourceDescriptorHeap[K.Pos];
    Texture2D<float4> nrmMap = ResourceDescriptorHeap[K.Nrm];
    RWTexture2D<float2> dst = ResourceDescriptorHeap[K.Dst];
    RaytracingAccelerationStructure tlas = ResourceDescriptorHeap[K.Tlas];
    float4 p = posMap[px];
    if (p.w <= 0) { dst[px] = float2(1, 0.5); return; }
    float3 P = p.xyz, N = normalize(nrmMap[px].xyz), T, B;
    Basis(N, T, B);
    uint rng = Hash(px.x * 7919u + px.y * 104729u + K.Seed);

    // AO: cosine-weighted hemisphere, fraction of unoccluded rays.
    float open = 0;
    for (uint s = 0; s < K.AoSamples; s++)
    {
        float2 xi = frac(Hammersley(s, K.AoSamples) + float2(Rand(rng), Rand(Hash(rng + 1))));
        float r = sqrt(xi.x), a = 2 * PI * xi.y;
        float3 d = normalize(T * (r * cos(a)) + B * (r * sin(a)) + N * sqrt(saturate(1 - xi.x)));
        open += Trace(tlas, P + N * K.Bias, d, K.Bias, K.AoDistance, true) < 0 ? 1 : 0;
    }
    float ao = open / max(K.AoSamples, 1u);

    // Curvature: probe the surface height on a small circle around P. Surface falling away = convex, rising = concave.
    const uint Dirs = 12;
    float h = 0;
    for (uint k = 0; k < Dirs; k++)
    {
        float a = (k + Rand(rng)) * (2 * PI / Dirs);
        float3 q = P + (T * cos(a) + B * sin(a)) * K.CurvRadius + N * K.CurvRadius;
        float t = Trace(tlas, q, -N, 0, K.CurvRadius * 2, false);
        h += t < 0 ? -1 : (K.CurvRadius - t) / K.CurvRadius;
    }
    float curvature = saturate(0.5 - 0.5 * h / Dirs);
    dst[px] = float2(ao, curvature);
}

// ---------- Denoise: 3x3 bilateral blur, weighted by world distance so UV island borders stay sharp ----------
struct DenoiseConstants { uint Pos; uint Src; uint Dst; uint Size; float Sigma; uint Pad0; uint Pad1; uint Pad2; };
ConstantBuffer<DenoiseConstants> DN : register(b0);

float DenoiseWeight(float4 center, float4 other)
{
    float3 d = other.xyz - center.xyz;
    return other.w > 0 ? exp(-dot(d, d) / (2 * DN.Sigma * DN.Sigma)) : 0;
}

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSDenoise2(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= DN.Size || id.y >= DN.Size) return;
    Texture2D<float4> pos = ResourceDescriptorHeap[DN.Pos];
    Texture2D<float2> src = ResourceDescriptorHeap[DN.Src];
    RWTexture2D<float2> dst = ResourceDescriptorHeap[DN.Dst];
    float4 c = pos[id.xy];
    if (c.w <= 0) { dst[id.xy] = src[id.xy]; return; }
    float2 sum = 0; float wsum = 0;
    for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
        {
            int2 q = int2(id.xy) + int2(x, y);
            if (any(q < 0) || any(q >= int(DN.Size))) continue;
            float w = DenoiseWeight(c, pos[q]);
            sum += src[q] * w; wsum += w;
        }
    dst[id.xy] = wsum > 0 ? sum / wsum : src[id.xy];
}

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSDenoise1(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= DN.Size || id.y >= DN.Size) return;
    Texture2D<float4> pos = ResourceDescriptorHeap[DN.Pos];
    Texture2D<float> src = ResourceDescriptorHeap[DN.Src];
    RWTexture2D<float> dst = ResourceDescriptorHeap[DN.Dst];
    float4 c = pos[id.xy];
    if (c.w <= 0) { dst[id.xy] = src[id.xy]; return; }
    float sum = 0, wsum = 0;
    for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
        {
            int2 q = int2(id.xy) + int2(x, y);
            if (any(q < 0) || any(q >= int(DN.Size))) continue;
            float w = DenoiseWeight(c, pos[q]);
            sum += src[q] * w; wsum += w;
        }
    dst[id.xy] = wsum > 0 ? sum / wsum : src[id.xy];
}

// Curvature contrast normalization (gain from the 97th percentile, computed on the CPU after the bake).
[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSCurvatureGain(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= K.Size || id.y >= K.Size) return;
    RWTexture2D<float2> dst = ResourceDescriptorHeap[K.Dst];
    float2 v = dst[id.xy];
    dst[id.xy] = float2(v.x, saturate(0.5 + (v.y - 0.5) * K.CurvRadius));
}
