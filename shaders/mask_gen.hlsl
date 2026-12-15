// Procedural and image mask generators. Compiled once per category (define MASK_NOISE, MASK_GRUNGE, ...), on first use.
#include "common.hlsli"
#include "noise.hlsli"
#include "mask_common.hlsli"

#if defined(MASK_NOISE)
#include "mask_noise.hlsli"
#elif defined(MASK_GRUNGE)
#include "mask_grunge.hlsli"
#elif defined(MASK_SCRATCHES)
#include "mask_scratches.hlsli"
#elif defined(MASK_PATTERNS)
#include "mask_patterns.hlsli"
#elif defined(MASK_IMAGES)
#include "mask_image.hlsli"
#endif

#if defined(MASK_SCRATCHES) || defined(MASK_PATTERNS)
// Flat features would look sliced as a 3D volume: they are projected from three sides instead.
float Projected(float3 p, float3 n)
{
    float scale = Prm(0);
    uint seed = (uint)Prm(1);
    float3 w = PlaneWeights(n);
    float v = 0;
    if (w.x > 0.002) v += w.x * Pattern(M.Op, Domain2(p.zy, scale, seed) * scale, seed);
    if (w.y > 0.002) v += w.y * Pattern(M.Op, Domain2(p.xz, scale, seed) * scale, seed + 7);
    if (w.z > 0.002) v += w.z * Pattern(M.Op, Domain2(p.xy, scale, seed) * scale, seed + 13);
    return v;
}
#endif

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSMaskGen(uint3 id : SV_DispatchThreadID)
{
    id.xy += RegionOrigin;
    if (id.x >= M.Size || id.y >= M.Size) return;
    RWTexture2D<float> dst = ResourceDescriptorHeap[M.Dst];
    Texture2D<float4> posMap = ResourceDescriptorHeap[M.Pos];
    Texture2D<float4> nrmMap = ResourceDescriptorHeap[M.Nrm];
    CurrentPx = id.xy;
    LoadShared();
    float3 p = posMap[id.xy].xyz;
    float3 n = normalize(nrmMap[id.xy].xyz + 1e-6);
    float3 pn = (p - M.BoundsMin) * M.InvExtent;
    // UV mapping: the texel is its own position on a flat plane (row 0 on top, like the previews).
    if (S.Uv != 0)
    {
        float2 uv = (id.xy + 0.5) / M.Size;
        pn = float3(uv.x, 1 - uv.y, 0);
        n = float3(0, 0, 1);
    }
#if defined(MASK_GRUNGE)
    GenNormal = n;
#endif
#if defined(MASK_NOISE) || defined(MASK_GRUNGE)
    float v = Volume(M.Op, Domain3(pn, Prm(0), (uint)Prm(1)), (uint)Prm(1));
#elif defined(MASK_IMAGES)
    float v = ImageMask(p, pn, n);
#else
    float v = Projected(pn, n);
#endif
    dst[id.xy] = BlendMask(dst[id.xy], Finish(saturate(v), false), M.Blend, M.Opacity);
}
