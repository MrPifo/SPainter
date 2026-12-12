// Environment preprocessing: equirect HDR -> cube, mip downsample, GGX prefilter, diffuse irradiance.
#include "common.hlsli"

struct EnvConstants { uint Src; uint Dst; uint Size; uint MipCount; float Roughness; uint SampleCount; uint Pad0; uint Pad1; };
ConstantBuffer<EnvConstants> E : register(b0);

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSEquirectToCube(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= E.Size || id.y >= E.Size) return;
    Texture2D<float4> src = ResourceDescriptorHeap[E.Src];
    RWTexture2DArray<float4> dst = ResourceDescriptorHeap[E.Dst];
    float3 d = CubeDir(id.z, (id.xy + 0.5) / E.Size);
    float2 uv = float2(atan2(d.z, d.x) / (2 * PI) + 0.5, acos(clamp(d.y, -1, 1)) / PI);
    dst[id] = float4(min(src.SampleLevel(LinearWrapU, uv, 0).rgb, 64000), 1);
}

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSDownsample(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= E.Size || id.y >= E.Size) return;
    RWTexture2DArray<float4> src = ResourceDescriptorHeap[E.Src];
    RWTexture2DArray<float4> dst = ResourceDescriptorHeap[E.Dst];
    uint2 p = id.xy * 2;
    dst[id] = 0.25 * (src[uint3(p, id.z)] + src[uint3(p + uint2(1, 0), id.z)] + src[uint3(p + uint2(0, 1), id.z)] + src[uint3(p + 1, id.z)]);
}

float3 ImportanceGGX(float2 xi, float3 N, float a)
{
    float phi = 2 * PI * xi.x;
    float cosT = sqrt((1 - xi.y) / (1 + (a * a - 1) * xi.y));
    float sinT = sqrt(1 - cosT * cosT);
    float3 h = float3(sinT * cos(phi), sinT * sin(phi), cosT);
    float3 up = abs(N.z) < 0.999 ? float3(0, 0, 1) : float3(1, 0, 0);
    float3 tx = normalize(cross(up, N)), ty = cross(N, tx);
    return tx * h.x + ty * h.y + N * h.z;
}

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSPrefilter(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= E.Size || id.y >= E.Size) return;
    TextureCube<float4> src = ResourceDescriptorHeap[E.Src];
    RWTexture2DArray<float4> dst = ResourceDescriptorHeap[E.Dst];
    float3 N = CubeDir(id.z, (id.xy + 0.5) / E.Size);
    if (E.Roughness <= 0) { dst[id] = src.SampleLevel(LinearClamp, N, 0); return; }
    float a = E.Roughness * E.Roughness;
    float cubeSize = float(1u << (E.MipCount - 1)); // MipCount of the source cube
    float srcTexel = 4 * PI / (6 * cubeSize * cubeSize);
    float3 sum = 0; float w = 0;
    for (uint i = 0; i < E.SampleCount; i++)
    {
        float3 H = ImportanceGGX(Hammersley(i, E.SampleCount), N, a);
        float3 L = normalize(2 * dot(N, H) * H - N);
        float NoL = dot(N, L);
        if (NoL <= 0) continue;
        float NoH = saturate(dot(N, H));
        float d = (NoH * NoH * (a * a - 1) + 1);
        float D = a * a / (PI * d * d);
        float pdf = D / 4 + 1e-4;
        float lod = 0.5 * log2((1.0 / (E.SampleCount * pdf)) / srcTexel) + 1;
        // Clamp extreme radiance (sun disk) to avoid sparkle noise in the prefiltered mips.
        sum += min(src.SampleLevel(LinearClamp, L, clamp(lod, 0, E.MipCount - 1)).rgb, 64.0) * NoL;
        w += NoL;
    }
    dst[id] = float4(sum / max(w, 1e-4), 1);
}

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSIrradiance(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= E.Size || id.y >= E.Size) return;
    TextureCube<float4> src = ResourceDescriptorHeap[E.Src];
    RWTexture2DArray<float4> dst = ResourceDescriptorHeap[E.Dst];
    float3 N = CubeDir(id.z, (id.xy + 0.5) / E.Size);
    float3 up = abs(N.y) < 0.999 ? float3(0, 1, 0) : float3(1, 0, 0);
    float3 tx = normalize(cross(up, N)), ty = cross(N, tx);
    float3 sum = 0;
    for (uint i = 0; i < E.SampleCount; i++)
    {
        float2 xi = Hammersley(i, E.SampleCount);
        float phi = 2 * PI * xi.x, r = sqrt(xi.y);
        float3 L = tx * (r * cos(phi)) + ty * (r * sin(phi)) + N * sqrt(1 - xi.y); // cosine-weighted
        sum += min(src.SampleLevel(LinearClamp, L, 5).rgb, 16.0);
    }
    dst[id] = float4(sum / E.SampleCount, 1);
}
