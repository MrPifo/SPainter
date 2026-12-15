// Shared root signature and helpers. All shaders are bindless (SM 6.6): resources come from ResourceDescriptorHeap[index].
#ifndef SP_COMMON
#define SP_COMMON

#define SP_RS "RootFlags(CBV_SRV_UAV_HEAP_DIRECTLY_INDEXED), " \
    "RootConstants(num32BitConstants=32, b0), " \
    "RootConstants(num32BitConstants=2, b1), " \
    "StaticSampler(s0, filter=FILTER_MIN_MAG_MIP_LINEAR, addressU=TEXTURE_ADDRESS_WRAP, addressV=TEXTURE_ADDRESS_CLAMP, addressW=TEXTURE_ADDRESS_CLAMP), " \
    "StaticSampler(s1, filter=FILTER_MIN_MAG_MIP_LINEAR, addressU=TEXTURE_ADDRESS_CLAMP, addressV=TEXTURE_ADDRESS_CLAMP, addressW=TEXTURE_ADDRESS_CLAMP), " \
    "StaticSampler(s2, filter=FILTER_ANISOTROPIC, maxAnisotropy=8, addressU=TEXTURE_ADDRESS_WRAP, addressV=TEXTURE_ADDRESS_WRAP, addressW=TEXTURE_ADDRESS_WRAP), " \
    "StaticSampler(s3, filter=FILTER_ANISOTROPIC, maxAnisotropy=16, addressU=TEXTURE_ADDRESS_CLAMP, addressV=TEXTURE_ADDRESS_CLAMP, addressW=TEXTURE_ADDRESS_CLAMP)"

// Where a compositing dispatch starts: while painting only the changed part of the maps is computed again.
cbuffer RegionConstants : register(b1) { uint2 RegionOrigin; };

SamplerState LinearWrapU : register(s0);
SamplerState LinearClamp : register(s1);
SamplerState AnisoWrap : register(s2);
SamplerState AnisoClamp : register(s3);

static const float PI = 3.14159265359;

struct FrameData
{
    row_major float4x4 ViewProj;
    row_major float4x4 InvViewProj;
    float3 CameraPos; float Exposure;
    float3 LightDir; float LightIntensity;
    float3 LightColor; float EnvIntensity;
    float EnvRotation; uint EnvSpecular; uint EnvIrradiance; uint SpecularMips;
    uint Tonemapper; uint FrameIndex; float SkyBlur; uint ViewMode;
    uint SceneTlas; uint GroundShadow; float GroundY; float GroundExtent;
    float GroundCenterX; float GroundCenterZ; uint ShadowFlags; float ShadowBias;
    float AoStrength; float Pad0; float Pad1; float Pad2;
};

float3 SrgbToLinear(float3 c) { return select(c <= 0.04045, c / 12.92, pow((c + 0.055) / 1.055, 2.4)); }
float3 LinearToSrgb(float3 c) { return select(c <= 0.0031308, c * 12.92, 1.055 * pow(c, 1.0 / 2.4) - 0.055); }

float3 RotateY(float3 v, float a) { float s = sin(a), c = cos(a); return float3(c * v.x + s * v.z, v.y, -s * v.x + c * v.z); }

// Direction for a cubemap texel (D3D face order +X -X +Y -Y +Z -Z).
float3 CubeDir(uint face, float2 uv)
{
    float2 p = uv * 2 - 1; p.y = -p.y;
    switch (face)
    {
        case 0: return normalize(float3(1, p.y, -p.x));
        case 1: return normalize(float3(-1, p.y, p.x));
        case 2: return normalize(float3(p.x, 1, -p.y));
        case 3: return normalize(float3(p.x, -1, p.y));
        case 4: return normalize(float3(p.x, p.y, 1));
        default: return normalize(float3(-p.x, p.y, -1));
    }
}

float2 Hammersley(uint i, uint n) { return float2((i + 0.5) / n, reversebits(i) * 2.3283064365386963e-10); }

#endif
