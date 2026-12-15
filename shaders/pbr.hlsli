// Metallic-roughness BRDF close to Unity URP Lit: GGX, height-correlated Smith (approx), Schlick Fresnel,
// URP-style environment BRDF approximation and perceptual roughness mip selection.
#ifndef SP_PBR
#define SP_PBR
#include "common.hlsli"

struct Surface
{
    float3 BaseColor; float Metallic;
    float PerceptualRoughness; float Specular; float Occlusion; float3 Emission;
    float3 N; float3 V;
    float4 SpecColor; // rgb used instead of metalness when a = 1 (specular workflow)
};

float3 F0Of(Surface s) { return s.SpecColor.a > 0 ? s.SpecColor.rgb : lerp(0.08 * s.Specular.xxx, s.BaseColor, s.Metallic); }
float3 DiffuseOf(Surface s)
{
    if (s.SpecColor.a > 0) return s.BaseColor * (1 - max(s.SpecColor.r, max(s.SpecColor.g, s.SpecColor.b)));
    return s.BaseColor * (1 - s.Metallic) * (1 - 0.04);
}

float3 DirectLight(Surface s, float3 L, float3 radiance)
{
    float3 H = normalize(L + s.V);
    float NoL = saturate(dot(s.N, L)), NoV = max(dot(s.N, s.V), 1e-4), NoH = saturate(dot(s.N, H)), LoH = saturate(dot(L, H));
    float r = max(s.PerceptualRoughness * s.PerceptualRoughness, 0.002);
    float r2 = r * r;
    float d = NoH * NoH * (r2 - 1) + 1.00001;
    // URP-style combined D*Vis term
    float spec = r2 / ((d * d) * max(0.1, LoH * LoH) * (r * 4 + 2));
    float3 f0 = F0Of(s);
    float3 diffuse = DiffuseOf(s);
    return (diffuse / PI * PI + f0 * spec) * radiance * NoL; // URP folds PI into light intensity
}

float3 EnvBRDFApprox(float3 specColor, float roughness, float NoV)
{
    // Lazarov-style analytic fit (as used by mobile/URP pipelines)
    const float4 c0 = float4(-1, -0.0275, -0.572, 0.022);
    const float4 c1 = float4(1, 0.0425, 1.04, -0.04);
    float4 r = roughness * c0 + c1;
    float a004 = min(r.x * r.x, exp2(-9.28 * NoV)) * r.x + r.y;
    float2 ab = float2(-1.04, 1.04) * a004 + r.zw;
    return specColor * ab.x + ab.y;
}

float3 AmbientLight(Surface s, FrameData f)
{
    TextureCube<float4> spec = ResourceDescriptorHeap[f.EnvSpecular];
    TextureCube<float4> irr = ResourceDescriptorHeap[f.EnvIrradiance];
    float3 R = reflect(-s.V, s.N);
    float pr = s.PerceptualRoughness;
    float mip = pr * (1.7 - 0.7 * pr) * (f.SpecularMips - 1);
    float3 prefiltered = spec.SampleLevel(LinearClamp, RotateY(R, -f.EnvRotation), mip).rgb;
    float3 irradiance = irr.SampleLevel(LinearClamp, RotateY(s.N, -f.EnvRotation), 0).rgb;
    float NoV = saturate(dot(s.N, s.V));
    float3 f0 = F0Of(s);
    float3 diffuse = DiffuseOf(s);
    float3 specular = prefiltered * EnvBRDFApprox(f0, pr, NoV);
    return (diffuse * irradiance + specular) * s.Occlusion * f.EnvIntensity;
}

#endif
