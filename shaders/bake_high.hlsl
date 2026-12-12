// Mesh-map bake from a source scene (the high poly, or the low poly itself): tangent-space normal, height, AO, bent normal,
// curvature, thickness and an ID color, per texel of the low-poly UV layout. One dispatch bakes one map (Mode), so the app can
// show them one after another.
// Rays start on a cage (low surface pushed out along the normal by Front) and look inward up to Front + Rear.
#include "common.hlsli"
#include "noise.hlsli"

struct Vertex { float3 Pos; float3 Normal; float4 Tangent; float2 Uv; };

struct HighConstants
{
    uint Pos; uint Nrm; uint Tan; uint Tlas;
    uint Table; uint NormalOut; uint BakeOut; uint ThickOut;
    uint IdOut; uint Size; uint RowStart; uint RowCount;
    float Front; float Rear; float AoDistance; uint AoSamples;
    float CurvRadius; float Bias; uint Seed; uint Flat;
    uint BentOut; uint Flags; uint Mode; uint Pad1; // Flags: 1 = uniform AO distribution, 2 = AO ignores back faces
};
ConstantBuffer<HighConstants> H : register(b0);
// Same order as MeshMap in C#. Reset writes the neutral value of every map (nothing baked yet).
static const uint ModeNormal = 0, ModeHeight = 1, ModeAo = 2, ModeBent = 3, ModeCurvature = 4, ModeThickness = 5, ModeId = 6, ModeReset = 7;

float Trace(RaytracingAccelerationStructure tlas, float3 o, float3 d, float tmin, float tmax, bool anyHit, uint extraFlags = 0)
{
    RayQuery<RAY_FLAG_FORCE_OPAQUE> q;
    RayDesc ray; ray.Origin = o; ray.Direction = d; ray.TMin = tmin; ray.TMax = tmax;
    q.TraceRayInline(tlas, (anyHit ? RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH : RAY_FLAG_NONE) | extraFlags, 0xFF, ray);
    q.Proceed();
    return q.CommittedStatus() == COMMITTED_TRIANGLE_HIT ? q.CommittedRayT() : -1;
}

void Basis(float3 n, out float3 t, out float3 b)
{
    float3 up = abs(n.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0);
    t = normalize(cross(up, n));
    b = cross(n, t);
}

float3 IdColor(uint id)
{
    uint h = Hash(id * 2654435761u + 17u);
    return float3((h & 255) / 255.0, ((h >> 8) & 255) / 255.0, ((h >> 16) & 255) / 255.0) * 0.8 + 0.2;
}

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSBakeHigh(uint3 id : SV_DispatchThreadID)
{
    uint2 px = uint2(id.x, id.y + H.RowStart);
    if (px.x >= H.Size || px.y >= H.Size || id.y >= H.RowCount) return;
    Texture2D<float4> posMap = ResourceDescriptorHeap[H.Pos];
    Texture2D<float4> nrmMap = ResourceDescriptorHeap[H.Nrm];
    Texture2D<float4> tanMap = ResourceDescriptorHeap[H.Tan];
    RWTexture2D<float4> normalOut = ResourceDescriptorHeap[H.NormalOut];
    RWTexture2D<float2> bakeOut = ResourceDescriptorHeap[H.BakeOut];
    RWTexture2D<float> thickOut = ResourceDescriptorHeap[H.ThickOut];
    RWTexture2D<float4> idOut = ResourceDescriptorHeap[H.IdOut];
    RWTexture2D<float4> bentOut = ResourceDescriptorHeap[H.BentOut];
    if (H.Mode == ModeReset)
    {
        normalOut[px] = float4(0, 0, 1, 0); bakeOut[px] = float2(1, 0.5); thickOut[px] = 1; idOut[px] = 0; bentOut[px] = float4(0, 0, 1, 0);
        return;
    }
    float4 p = posMap[px];
    if (p.w <= 0) return; // outside the UV islands the neutral values stay
    float3 P = p.xyz, N = normalize(nrmMap[px].xyz + 1e-6);
    RaytracingAccelerationStructure tlas = ResourceDescriptorHeap[H.Tlas];
    StructuredBuffer<uint2> table = ResourceDescriptorHeap[H.Table];

    // Find the source surface: from the cage inward. Flat mode (no high poly): the low surface itself.
    float3 S = P, SN = N, hitNormal = N;
    uint inst = 0;
    float height = 0;
    bool hit = false;
    {
        RayQuery<RAY_FLAG_FORCE_OPAQUE> q;
        RayDesc ray; ray.Origin = P + N * H.Front; ray.Direction = -N; ray.TMin = 0; ray.TMax = H.Front + H.Rear;
        q.TraceRayInline(tlas, RAY_FLAG_NONE, 0xFF, ray);
        q.Proceed();
        if (q.CommittedStatus() == COMMITTED_TRIANGLE_HIT)
        {
            hit = true;
            inst = q.CommittedInstanceIndex();
            uint prim = q.CommittedPrimitiveIndex();
            float2 b = q.CommittedTriangleBarycentrics();
            StructuredBuffer<Vertex> vb = ResourceDescriptorHeap[table[inst].x];
            StructuredBuffer<uint> ib = ResourceDescriptorHeap[table[inst].y];
            Vertex v0 = vb[ib[prim * 3]], v1 = vb[ib[prim * 3 + 1]], v2 = vb[ib[prim * 3 + 2]];
            hitNormal = normalize(v0.Normal * (1 - b.x - b.y) + v1.Normal * b.x + v2.Normal * b.y);
            if (dot(hitNormal, N) < 0) hitNormal = -hitNormal;
            float t = q.CommittedRayT();
            S = ray.Origin + ray.Direction * t;
            SN = hitNormal;
            height = clamp((H.Front - t) / max(max(H.Front, H.Rear), 1e-6), -1, 1);
        }
    }

    // Low poly tangent frame (OpenGL, like the rest of SPainter).
    float4 tan = tanMap[px];
    float3 T = tan.xyz;
    if (dot(T, T) < 0.25) { float3 b0; Basis(N, T, b0); }
    T = normalize(T - N * dot(N, T));
    float3 B = cross(N, T) * (tan.w < 0 ? -1 : 1);

    if (H.Mode == ModeNormal || H.Mode == ModeHeight)
    {
        float3 n = float3(0, 0, 1);
        if (!H.Flat && hit) n = normalize(float3(dot(hitNormal, T), dot(hitNormal, B), dot(hitNormal, N)));
        normalOut[px] = float4(n, H.Mode == ModeHeight && !H.Flat ? height : 0);
        return;
    }
    if (H.Mode == ModeId) { uint part = hit ? inst : 0; idOut[px] = float4(IdColor(part), min(part, 255u) / 255.0); return; } // alpha = part index for the ID mask

    // AO, bent normal and thickness on the source surface.
    float3 T2, B2;
    Basis(SN, T2, B2);
    uint rng = Hash(px.x * 7919u + px.y * 104729u + H.Seed);
    if (H.Mode == ModeCurvature)
    {
        const uint Dirs = 12;
        float hsum = 0;
        for (uint k = 0; k < Dirs; k++)
        {
            float a = (k + Rand(rng)) * (2 * PI / Dirs);
            float3 q = S + (T2 * cos(a) + B2 * sin(a)) * H.CurvRadius + SN * H.CurvRadius;
            float t = Trace(tlas, q, -SN, 0, H.CurvRadius * 2, false);
            hsum += t < 0 ? -1 : (H.CurvRadius - t) / H.CurvRadius;
        }
        bakeOut[px] = float2(bakeOut[px].x, saturate(0.5 - 0.5 * hsum / Dirs)); // keeps the AO baked before
        return;
    }
    bool uniformAo = (H.Flags & 1) != 0;
    // Meshes are counter-clockwise front, DXR treats clockwise as front: our back faces are DXR's "front facing".
    uint aoFlags = (H.Flags & 2) != 0 ? RAY_FLAG_CULL_FRONT_FACING_TRIANGLES : 0;
    float open = 0, weights = 0, thick = 0;
    float3 bent = 0;
    uint thickHits = 0;
    for (uint s = 0; s < H.AoSamples; s++)
    {
        float2 xi = frac(Hammersley(s, H.AoSamples) + float2(Rand(rng), Rand(Hash(rng + 1))));
        float cosT = uniformAo ? xi.x : sqrt(saturate(1 - xi.x)); // uniform hemisphere: cos = xi; cosine weighted: r = sqrt(xi)
        float r = uniformAo ? sqrt(saturate(1 - xi.x * xi.x)) : sqrt(xi.x), a = 2 * PI * xi.y;
        float3 d = normalize(T2 * (r * cos(a)) + B2 * (r * sin(a)) + SN * cosT);
        if (H.Mode == ModeThickness)
        {
            float th = Trace(tlas, S - SN * H.Bias, -d, H.Bias, H.AoDistance, false);
            if (th >= 0) { thick += th; thickHits++; }
            continue;
        }
        float w = uniformAo ? cosT : 1; // uniform samples are weighted by cosine afterwards
        bool visible = Trace(tlas, S + SN * H.Bias, d, H.Bias, H.AoDistance, true, aoFlags) < 0;
        open += visible ? w : 0;
        weights += w;
        if (visible) bent += d * w;
    }
    if (H.Mode == ModeThickness) thickOut[px] = thickHits > 0 ? saturate(thick / thickHits / H.AoDistance) : 1;
    else if (H.Mode == ModeAo) bakeOut[px] = float2(open / max(weights, 1e-4), 0.5);
    else
    {
        float3 bentWorld = dot(bent, bent) > 1e-8 ? normalize(bent) : SN;
        bentOut[px] = float4(dot(bentWorld, T), dot(bentWorld, B), dot(bentWorld, N), 1);
    }
}
