// Mip chains for the viewport maps (anisotropic filtering). Coverage-weighted 2x2 box filter.
#include "common.hlsli"

static const uint NoTexture = 0xFFFFFFFF;

struct MipConstants { uint Src; uint Dst; uint Weights; uint DstSize; uint Normalize; uint Pad0; uint Pad1; uint Pad2; };
ConstantBuffer<MipConstants> M : register(b0);

// Level 0 of the coverage chain: 1 where the UV raster covered the texel.
[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSCoverage(uint3 id : SV_DispatchThreadID)
{
    id.xy += RegionOrigin;
    if (id.x >= M.Weights || id.y >= M.Weights) return; // Weights = size here
    Texture2D<float4> pos = ResourceDescriptorHeap[M.Src];
    RWTexture2D<float> cov = ResourceDescriptorHeap[M.Dst];
    cov[id.xy] = pos[id.xy].w >= 1 ? 1 : 0;
}

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSMipDown(uint3 id : SV_DispatchThreadID)
{
    id.xy += RegionOrigin;
    if (id.x >= M.DstSize || id.y >= M.DstSize) return;
    RWTexture2D<float4> src = ResourceDescriptorHeap[M.Src];
    RWTexture2D<float4> dst = ResourceDescriptorHeap[M.Dst];
    uint2 p = id.xy * 2;
    float4 a = src[p], b = src[p + uint2(1, 0)], c = src[p + uint2(0, 1)], d = src[p + 1];
    float4 r = (a + b + c + d) * 0.25;
    if (M.Weights != NoTexture)
    {
        RWTexture2D<float> w = ResourceDescriptorHeap[M.Weights];
        float wa = w[p], wb = w[p + uint2(1, 0)], wc = w[p + uint2(0, 1)], wd = w[p + 1];
        float sum = wa + wb + wc + wd;
        if (sum > 1e-4) r = (a * wa + b * wb + c * wc + d * wd) / sum;
    }
    if (M.Normalize != 0) r.xyz = normalize(r.xyz + float3(0, 0, 1e-5));
    dst[id.xy] = r;
}
