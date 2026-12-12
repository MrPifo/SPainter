// Shadow catcher: sun shadow and contact AO on an invisible ground plane under the model, traced once into a
// texture (recomputed when the model or the sun changes). The sky pass darkens the background with it.
#include "common.hlsli"

struct GroundConstants
{
    uint Tlas; uint Dst; uint Size; uint Samples;
    float CenterX; float CenterZ; float Extent; float GroundY;
    float3 ToSun; float Softness;
    float AoDistance; float Pad0; float Pad1; float Pad2;
};
ConstantBuffer<GroundConstants> G : register(b0);

bool Hit(RaytracingAccelerationStructure tlas, float3 o, float3 d, float tmax)
{
    RayQuery<RAY_FLAG_FORCE_OPAQUE | RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH> q;
    RayDesc ray; ray.Origin = o; ray.Direction = d; ray.TMin = 0; ray.TMax = tmax;
    q.TraceRayInline(tlas, RAY_FLAG_NONE, 0xFF, ray);
    q.Proceed();
    return q.CommittedStatus() == COMMITTED_TRIANGLE_HIT;
}

void Frame(float3 n, out float3 t, out float3 b)
{
    float3 up = abs(n.y) < 0.999 ? float3(0, 1, 0) : float3(1, 0, 0);
    t = normalize(cross(up, n)); b = cross(n, t);
}

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSGroundShadow(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= G.Size || id.y >= G.Size) return;
    RaytracingAccelerationStructure tlas = ResourceDescriptorHeap[G.Tlas];
    RWTexture2D<float2> dst = ResourceDescriptorHeap[G.Dst];
    float2 uv = (id.xy + 0.5) / G.Size * 2 - 1;
    float3 p = float3(G.CenterX + uv.x * G.Extent, G.GroundY + G.Extent * 1e-4, G.CenterZ + uv.y * G.Extent);
    // Per-texel rotation of the sample pattern (smooth result after the bilinear lookup).
    float rot = frac(52.9829189 * frac(dot(float2(id.xy), float2(0.06711056, 0.00583715)))) * 6.2831853;
    float3 st, sb; Frame(G.ToSun, st, sb);
    float sun = 0, ao = 0;
    for (uint i = 0; i < G.Samples; i++)
    {
        float2 xi = Hammersley(i, G.Samples);
        float a = xi.y * 6.2831853 + rot;
        // Sun: directions in a cone (soft penumbra).
        float r = sqrt(xi.x) * G.Softness;
        float3 ds = normalize(G.ToSun + (st * cos(a) + sb * sin(a)) * r);
        sun += Hit(tlas, p, ds, 1e6) ? 1 : 0;
        // AO: cosine-weighted hemisphere, limited distance.
        float s = sqrt(xi.x);
        float3 da = float3(s * cos(a), sqrt(1 - xi.x), s * sin(a));
        ao += Hit(tlas, p, da, G.AoDistance) ? 1 : 0;
    }
    dst[id.xy] = float2(sun, ao) / G.Samples;
}
