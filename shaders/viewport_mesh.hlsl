// Viewport mesh pass. Vertex pulling from a structured buffer. Material from the texture set's composited maps,
// or from constants when the set has no maps yet.
#include "pbr.hlsli"

struct Vertex { float3 Pos; float3 Normal; float4 Tangent; float2 Uv; };

static const uint NoTexture = 0xFFFFFFFF;

struct DrawConstants
{
    uint FrameCb; uint Vertices; uint ColorMap; uint MaterialMap;
    uint NormalMap; uint EmissionMap; uint HeightMap; uint BakeMap;
    float3 BaseColor; float Metallic;
    float Roughness; float Specular; float Occlusion; uint SpecularMap; // NoTexture in metallic projects
    float3 Emission; float Pad3;
    uint ThickMap; uint IdMap; uint BentMap; uint BakedMap;
};
ConstantBuffer<DrawConstants> Draw : register(b0);

struct VsOut { float4 Pos : SV_Position; float3 World : WORLD; float3 Normal : NORMAL; float4 Tangent : TANGENT; float2 Uv : TEXCOORD0; };

[RootSignature(SP_RS)]
VsOut VSMain(uint id : SV_VertexID)
{
    StructuredBuffer<Vertex> vb = ResourceDescriptorHeap[Draw.Vertices];
    ConstantBuffer<FrameData> f = ResourceDescriptorHeap[Draw.FrameCb];
    Vertex v = vb[id];
    VsOut o;
    o.World = v.Pos;
    o.Pos = mul(float4(v.Pos, 1), f.ViewProj);
    o.Normal = v.Normal;
    o.Tangent = v.Tangent;
    o.Uv = v.Uv;
    return o;
}

[RootSignature(SP_RS)]
float4 PSMain(VsOut i, bool front : SV_IsFrontFace) : SV_Target
{
    ConstantBuffer<FrameData> f = ResourceDescriptorHeap[Draw.FrameCb];
    Surface s;
    s.SpecColor = 0;
    float3 N = normalize(i.Normal) * (front ? 1 : -1);
    if (Draw.ColorMap != NoTexture)
    {
        float2 tc = float2(i.Uv.x, 1 - i.Uv.y); // internal UV origin bottom-left, texture row 0 top
        Texture2D<float4> colorMap = ResourceDescriptorHeap[Draw.ColorMap];
        Texture2D<float4> materialMap = ResourceDescriptorHeap[Draw.MaterialMap];
        Texture2D<float4> normalMap = ResourceDescriptorHeap[Draw.NormalMap];
        Texture2D<float4> emissionMap = ResourceDescriptorHeap[Draw.EmissionMap];
        float4 m = materialMap.Sample(AnisoClamp, tc);
        s.BaseColor = colorMap.Sample(AnisoClamp, tc).rgb;
        s.PerceptualRoughness = m.x; s.Metallic = m.y; s.Specular = m.z; s.Occlusion = m.w;
        if (Draw.SpecularMap != NoTexture)
        {
            Texture2D<float4> specularMap = ResourceDescriptorHeap[Draw.SpecularMap];
            s.SpecColor = float4(specularMap.Sample(AnisoClamp, tc).rgb, 1);
        }
        s.Emission = emissionMap.Sample(AnisoClamp, tc).rgb;
        // Baked mesh AO (bake map x) on top of the material AO, viewport only.
        if (Draw.BakeMap != NoTexture)
        {
            Texture2D<float2> bakeAo = ResourceDescriptorHeap[Draw.BakeMap];
            s.Occlusion *= lerp(1, bakeAo.Sample(AnisoClamp, tc).x, f.AoStrength);
        }
        float3 tn = normalMap.Sample(AnisoClamp, tc).xyz;
        float3 T = normalize(i.Tangent.xyz - N * dot(N, i.Tangent.xyz));
        float3 B = cross(N, T) * i.Tangent.w;
        N = normalize(T * tn.x + B * tn.y + N * tn.z);
        if (f.ViewMode != 0)
        {
            // Unlit channel views. Values are linear; the tonemap pass still applies (Exposure 0, tonemapper None shows them 1:1).
            Texture2D<float> heightMap = ResourceDescriptorHeap[Draw.HeightMap];
            Texture2D<float2> bakeMap = ResourceDescriptorHeap[Draw.BakeMap];
            float2 bake = bakeMap.Sample(LinearClamp, tc);
            switch (f.ViewMode)
            {
                case 1: return float4(s.BaseColor, 1);
                case 2: return float4(Draw.SpecularMap != NoTexture ? 1 - m.xxx : m.xxx, 1);
                case 3: return float4(Draw.SpecularMap != NoTexture ? s.SpecColor.rgb : m.yyy, 1);
                case 4: return float4(tn * 0.5 + 0.5, 1);
                case 5: return float4((heightMap.Sample(LinearClamp, tc) * 0.5 + 0.5).xxx, 1);
                case 6: return float4(s.Emission, 1);
                case 7: return float4(bake.xxx, 1);
                case 8: return float4(bake.yyy, 1);
                case 9: { Texture2D<float> th = ResourceDescriptorHeap[Draw.ThickMap]; return float4(th.Sample(LinearClamp, tc).xxx, 1); }
                case 11: { Texture2D<float4> bn = ResourceDescriptorHeap[Draw.BentMap]; return float4(bn.Sample(LinearClamp, tc).xyz * 0.5 + 0.5, 1); }
                case 12: return float4(N * 0.5 + 0.5, 1); // world space normal with the normal map applied
                case 13: { Texture2D<float4> bk = ResourceDescriptorHeap[Draw.BakedMap]; return float4(bk.Sample(LinearClamp, tc).xyz * 0.5 + 0.5, 1); }
                case 14: { Texture2D<float4> bk = ResourceDescriptorHeap[Draw.BakedMap]; return float4((bk.Sample(LinearClamp, tc).w * 0.5 + 0.5).xxx, 1); }
                default: { Texture2D<float4> ids = ResourceDescriptorHeap[Draw.IdMap]; return float4(ids.Sample(LinearClamp, tc).rgb, 1); }
            }
        }
    }
    else
    {
        s.BaseColor = Draw.BaseColor; s.Metallic = Draw.Metallic; s.PerceptualRoughness = Draw.Roughness;
        s.Specular = Draw.Specular; s.Occlusion = Draw.Occlusion; s.Emission = Draw.Emission;
    }
    s.N = N;
    s.V = normalize(f.CameraPos - i.World);
    float3 c = AmbientLight(s, f) + s.Emission;
    if (f.LightIntensity > 0)
    {
        float3 L = normalize(-f.LightDir);
        float3 Ng = normalize(i.Normal) * (front ? 1 : -1);
        float lit = 1;
        // Sun shadow: one ray from the surface (offset along the geometric normal) to the sun.
        if ((f.ShadowFlags & 1) != 0 && dot(Ng, L) > 0)
        {
            RaytracingAccelerationStructure tlas = ResourceDescriptorHeap[f.SceneTlas];
            RayQuery<RAY_FLAG_FORCE_OPAQUE | RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH> q;
            RayDesc ray; ray.Origin = i.World + Ng * f.ShadowBias * 4; ray.Direction = L; ray.TMin = f.ShadowBias; ray.TMax = 1e6;
            q.TraceRayInline(tlas, RAY_FLAG_NONE, 0xFF, ray);
            q.Proceed();
            // Fade the shadow in near the light terminator: there smooth normals and flat triangles disagree.
            if (q.CommittedStatus() == COMMITTED_TRIANGLE_HIT) lit = 1 - smoothstep(0.0, 0.2, dot(Ng, L));
        }
        c += DirectLight(s, L, f.LightColor * f.LightIntensity) * lit;
    }
    return float4(c, 1);
}
