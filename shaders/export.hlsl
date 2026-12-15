// Export: jump flood nearest-covered-texel map (dilation without limit) and channel packing into 8/16-bit maps.
#include "common.hlsli"

static const uint Empty = 0xFFFFFFFF;

// ---------- Jump flood ----------
struct JfaConstants { uint Pos; uint Src; uint Dst; uint Size; uint Step; uint Pad0; uint Pad1; uint Pad2; };
ConstantBuffer<JfaConstants> J : register(b0);

uint Pack2(uint2 p) { return p.x | (p.y << 16); }
uint2 Unpack2(uint v) { return uint2(v & 0xFFFF, v >> 16); }

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSJfaInit(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= J.Size || id.y >= J.Size) return;
    Texture2D<float4> pos = ResourceDescriptorHeap[J.Pos];
    RWTexture2D<uint> dst = ResourceDescriptorHeap[J.Dst];
    dst[id.xy] = pos[id.xy].w >= 1 ? Pack2(id.xy) : Empty; // only real (not dilated) texels are seeds
}

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSJfaStep(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= J.Size || id.y >= J.Size) return;
    Texture2D<uint> src = ResourceDescriptorHeap[J.Src];
    RWTexture2D<uint> dst = ResourceDescriptorHeap[J.Dst];
    uint best = src[id.xy];
    float bestD = best == Empty ? 1e20 : length(float2(Unpack2(best)) - float2(id.xy));
    for (int y = -1; y <= 1; y++)
    for (int x = -1; x <= 1; x++)
    {
        int2 q = int2(id.xy) + int2(x, y) * int(J.Step);
        if (any(q < 0) || any(q >= int(J.Size))) continue;
        uint c = src[q];
        if (c == Empty) continue;
        float d = length(float2(Unpack2(c)) - float2(id.xy));
        if (d < bestD) { bestD = d; best = c; }
    }
    dst[id.xy] = best;
}

// ---------- Pack ----------
struct PackConstants
{
    uint Color; uint Material; uint Height; uint Emission;
    uint Normal; uint Bake; uint Nearest; uint Dst;
    uint Size; uint Sources; uint Flags; uint Thick;
    uint Ids; uint Specular; uint Pad1; uint Pad2;
};
ConstantBuffer<PackConstants> P : register(b0);

// Source codes (see ExportSource in C#).
static float ThickV; static float4 IdV; static float3 SpecV;
float Fetch(uint code, float4 c, float4 m, float h, float3 e, float3 n, float2 bake)
{
    switch (code)
    {
        case 0: return 0;
        case 1: return 1;
        case 2: return c.r; case 3: return c.g; case 4: return c.b;
        case 5: return c.a;
        case 6: return m.x; case 7: return 1 - m.x;
        case 8: return m.y; case 9: return m.z;
        case 10: return m.w * bake.x;
        case 11: return saturate(h * 0.5 + 0.5);
        case 12: return n.x * 0.5 + 0.5; case 13: return n.y * 0.5 + 0.5; case 14: return n.z * 0.5 + 0.5;
        case 15: return e.r; case 16: return e.g; case 17: return e.b;
        case 18: return bake.y; case 19: return bake.x;
        case 20: return ThickV;
        case 21: return IdV.r; case 22: return IdV.g; case 23: return IdV.b;
        case 24: return SpecV.r; case 25: return SpecV.g; case 26: return SpecV.b;
        default: return 0;
    }
}
bool IsColor(uint code) { return (code >= 2 && code <= 4) || (code >= 15 && code <= 17) || (code >= 21 && code <= 26); }
float ToSrgb(float v) { return v <= 0.0031308 ? v * 12.92 : 1.055 * pow(v, 1 / 2.4) - 0.055; }

[RootSignature(SP_RS)] [numthreads(8, 8, 1)]
void CSPack(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= P.Size || id.y >= P.Size) return;
    Texture2D<uint> nearest = ResourceDescriptorHeap[P.Nearest];
    uint nn = nearest[id.xy];
    uint2 p = nn == Empty ? id.xy : Unpack2(nn); // dilation: read the nearest covered texel
    Texture2D<float4> colorMap = ResourceDescriptorHeap[P.Color];
    Texture2D<float4> materialMap = ResourceDescriptorHeap[P.Material];
    Texture2D<float> heightMap = ResourceDescriptorHeap[P.Height];
    Texture2D<float4> emissionMap = ResourceDescriptorHeap[P.Emission];
    Texture2D<float4> normalMap = ResourceDescriptorHeap[P.Normal];
    Texture2D<float2> bakeMap = ResourceDescriptorHeap[P.Bake];
    float4 c = colorMap[p], m = materialMap[p];
    float h = heightMap[p];
    float3 e = emissionMap[p].rgb, n = normalize(normalMap[p].xyz);
    if (P.Flags & 2) n.y = -n.y; // DirectX normal convention
    float2 bake = bakeMap[p];
    Texture2D<float> thickMap = ResourceDescriptorHeap[P.Thick];
    Texture2D<float4> idMap = ResourceDescriptorHeap[P.Ids];
    ThickV = thickMap[p]; IdV = idMap[p];
    SpecV = 0.04;
    if (P.Specular != Empty) { Texture2D<float4> specMap = ResourceDescriptorHeap[P.Specular]; SpecV = specMap[p].rgb; }
    float4 o;
    [unroll] for (uint i = 0; i < 4; i++)
    {
        uint code = (P.Sources >> (i * 8)) & 0xFF;
        float v = Fetch(code, c, m, h, e, n, bake);
        if ((P.Flags & 1) && IsColor(code)) v = ToSrgb(saturate(v));
        o[i] = saturate(v);
    }
    RWTexture2D<float4> dst = ResourceDescriptorHeap[P.Dst];
    dst[id.xy] = o;
}
