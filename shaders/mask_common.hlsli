// Shared by every mask pass: constants, the settings all generators carry and the blend into the mask so far.
#ifndef SP_MASK_COMMON
#define SP_MASK_COMMON

#include "noise.hlsli"

struct MaskConstants
{
    uint Pos; uint Nrm; uint Bake; uint Dst;
    uint Size; uint Op; uint Blend; float Opacity;
    float3 BoundsMin; float InvExtent;
    float4 Params[3];
    uint Parent; float3 InvSize;
    uint ThickMap; uint IdMap; uint Extra; uint Slot;
};
ConstantBuffer<MaskConstants> M : register(b0);

/// Same layout as MaterialEngine.MaskShared.
struct MaskShared
{
    uint Invert; float Contrast; float Balance; float Breakup;
    uint BreakupMap; float Warp; float Rotation; float Stretch;
    uint Axis; uint Pad0; uint Pad1; uint Pad2;
};

static uint2 CurrentPx;
static MaskShared S;

// Root constants pack arrays tightly only as float4, so parameters are read through this helper.
float Prm(uint i) { return M.Params[i >> 2][i & 3]; }

/// M.Extra is 0xFFFFFFFF for passes without the shared block (filters, fill, breakup noise).
void LoadShared()
{
    MaskShared none = { 0, 0, 0, 0, 0xFFFFFFFF, 0, 0, 1, 1, 0, 0, 0 };
    S = none;
    if (M.Extra == 0xFFFFFFFF) return;
    StructuredBuffer<MaskShared> settings = ResourceDescriptorHeap[M.Extra];
    S = settings[M.Slot];
}

float BreakupNoise()
{
    Texture2D<float> map = ResourceDescriptorHeap[S.BreakupMap];
    return map[CurrentPx];
}

/// Contrast, balance, invert and breakup. usedBreakup: the generator already applied the breakup noise itself.
float Finish(float v, bool usedBreakup)
{
    if (M.Extra == 0xFFFFFFFF) return v;
    v = ContrastBalance(v, S.Contrast, S.Balance);
    if (S.Invert != 0) v = 1 - v;
    if (!usedBreakup && S.BreakupMap != 0xFFFFFFFF) v *= lerp(1, smoothstep(0.35, 0.65, BreakupNoise()), S.Breakup);
    return v;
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

float2 Rotate2(float2 p, float angle)
{
    float s, c;
    sincos(angle, s, c);
    return float2(c * p.x - s * p.y, s * p.x + c * p.y);
}

/// Warp, rotation and stretch of a 3D domain. scale is the feature count of the generator.
float3 Domain3(float3 p, float scale, uint seed)
{
    if (S.Warp > 0)
    {
        float3 q = p * scale * 0.7;
        p += S.Warp * 1.5 / scale * float3(Perlin(q + 13.1, seed + 101), Perlin(q + 31.7, seed + 102), Perlin(q + 57.3, seed + 103));
    }
    if (S.Rotation != 0)
    {
        if (S.Axis == 0) p.yz = Rotate2(p.yz, S.Rotation);
        else if (S.Axis == 1) p.zx = Rotate2(p.zx, S.Rotation);
        else p.xy = Rotate2(p.xy, S.Rotation);
    }
    p[(S.Axis + 2) % 3] /= S.Stretch;
    return p;
}

/// Same for a 2D projection plane.
float2 Domain2(float2 uv, float scale, uint seed)
{
    if (S.Warp > 0)
    {
        float3 q = float3(uv * scale * 0.7, 0.5);
        uv += S.Warp * 1.5 / scale * float2(Perlin(q + 13.1, seed + 101), Perlin(q + 31.7, seed + 102));
    }
    if (S.Rotation != 0) uv = Rotate2(uv, S.Rotation);
    uv.x /= S.Stretch;
    return uv;
}

/// Weights of the three projection planes, sharp so patterns do not double much at the transitions.
float3 PlaneWeights(float3 n)
{
    float3 w = pow(abs(n), 8);
    return w / max(w.x + w.y + w.z, 1e-5);
}

#endif
