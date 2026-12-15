// Adjustment layers: hue, saturation, brightness, contrast, blur and sharpen over everything below.
// Each map is copied first; the pass reads the copy and writes the map. Blur works in UV space and only takes covered texels.
#include "common.hlsli"
#include "noise.hlsli"

static const uint NoTexture = 0xFFFFFFFF;

struct AdjustConstants
{
    uint Src; uint Dst; uint Mask; uint Pos;
    uint Size; uint Map; float Opacity; float Blur; // Map: 0 = base color, 1 = material, 2 = height, 3 = specular color (filters only)
    float Sharpen; float Hue; float Saturation; float Brightness;
    float Contrast; float Roughness; float Warp; float WarpScale; // WarpScale = waves per model size
    float InvExtent; float Pad0; float Pad1; float Pad2;
};
ConstantBuffer<AdjustConstants> K : register(b0);

float4 Average(Texture2D<float4> src, Texture2D<float4> pos, uint2 px, float radius)
{
    float4 sum = src[px];
    float weight = 1;
    for (uint i = 0; i < 48; i++) // golden angle disk
    {
        float r = radius * sqrt((i + 0.5) / 48), a = i * 2.39996323;
        int2 q = clamp(int2(px) + int2(round(float2(cos(a), sin(a)) * r)), 0, int(K.Size) - 1);
        if (pos[q].w <= 0) continue;
        float w = 1 - 0.5 * r / radius;
        sum += src[q] * w;
        weight += w;
    }
    return sum / weight;
}

float3 HueShift(float3 c, float angle)
{
    float3 k = 0.57735;
    float s = sin(angle), co = cos(angle);
    return c * co + cross(k, c) * s + k * dot(k, c) * (1 - co);
}

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSAdjust(uint3 id : SV_DispatchThreadID)
{
    id.xy += RegionOrigin;
    if (id.x >= K.Size || id.y >= K.Size) return;
    Texture2D<float4> pos = ResourceDescriptorHeap[K.Pos];
    if (pos[id.xy].w <= 0) return;
    float a = K.Opacity;
    if (K.Mask != NoTexture) { Texture2D<float> mask = ResourceDescriptorHeap[K.Mask]; a *= mask[id.xy]; }
    if (a <= 0) return;
    Texture2D<float4> src = ResourceDescriptorHeap[K.Src];
    float4 v = src[id.xy];
    uint2 from = id.xy;
    if (K.Warp > 0)
    {
        float3 q = pos[id.xy].xyz * K.InvExtent * K.WarpScale;
        float2 shift = float2(Perlin(q, 31), Perlin(q, 47)) * K.Warp * K.Size / 2048.0;
        int2 w = clamp(int2(id.xy) + int2(round(shift)), 0, int(K.Size) - 1);
        if (pos[w].w > 0) from = w;
    }
    float4 r = src[from];
    float radius = K.Blur * K.Size / 2048.0; // blur is given in texels of a 2K map
    if (radius >= 0.5) r = Average(src, pos, from, radius);
    else if (K.Sharpen > 0) r = r + (r - Average(src, pos, from, max(2.0 * K.Size / 2048.0, 1.0))) * K.Sharpen;
    if (K.Map == 0)
    {
        float3 c = LinearToSrgb(saturate(r.rgb)); // adjust what the eye sees
        c = HueShift(c, radians(K.Hue));
        c = lerp(dot(c, float3(0.299, 0.587, 0.114)).xxx, c, K.Saturation);
        c = (c - 0.5) * K.Contrast + 0.5 + K.Brightness;
        r = float4(SrgbToLinear(saturate(c)), r.a);
    }
    else if (K.Map == 1) r.x = r.x + K.Roughness;
    if (K.Map == 2)
    {
        RWTexture2D<float> h = ResourceDescriptorHeap[K.Dst];
        h[id.xy] = clamp(lerp(v.x, r.x, a), -1, 1);
        return;
    }
    RWTexture2D<float4> dst = ResourceDescriptorHeap[K.Dst];
    dst[id.xy] = lerp(v, saturate(r), a);
}
