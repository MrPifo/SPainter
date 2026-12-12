namespace SpikeS4;

public static class Shaders
{
    /// <summary>Fills three channel textures with fbm noise so encoders see realistic, non-trivial content.</summary>
    public const string Generate = """
        #define RS "RootConstants(num32BitConstants=4, b0), DescriptorTable(UAV(u0, numDescriptors=3))"
        cbuffer C : register(b0) { uint Size; uint Seed; uint P2; uint P3; };
        RWTexture2D<float4> Ch0 : register(u0); // baseColor.rgb, opacity
        RWTexture2D<float4> Ch1 : register(u1); // normal.xy, roughness, metallic
        RWTexture2D<float4> Ch2 : register(u2); // ao, height, spec, unused
        float hash(float2 p) { p = frac(p * float2(123.34, 456.21) + Seed * 0.001); p += dot(p, p + 45.32); return frac(p.x * p.y); }
        float noise(float2 p) { float2 i = floor(p), f = frac(p); f = f * f * (3 - 2 * f);
            return lerp(lerp(hash(i), hash(i + float2(1,0)), f.x), lerp(hash(i + float2(0,1)), hash(i + float2(1,1)), f.x), f.y); }
        float fbm(float2 p) { float v = 0, a = 0.5; for (int o = 0; o < 6; o++) { v += a * noise(p); p *= 2.03; a *= 0.5; } return v; }
        [RootSignature(RS)] [numthreads(8, 8, 1)]
        void main(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= Size || id.y >= Size) return;
            float2 uv = (id.xy + 0.5) / Size;
            float h = fbm(uv * 24), r = fbm(uv * 9 + 17), m = step(0.55, fbm(uv * 4 + 3));
            float hx = fbm((uv + float2(1.0 / Size, 0)) * 24) - h, hy = fbm((uv + float2(0, 1.0 / Size)) * 24) - h;
            float2 n = clamp(-float2(hx, hy) * Size * 0.02, -1, 1);
            Ch0[id.xy] = float4(lerp(float3(0.35, 0.22, 0.12), float3(0.8, 0.8, 0.82), m) * (0.6 + 0.4 * h), 1);
            Ch1[id.xy] = float4(n, lerp(0.3, 0.9, r), m);
            Ch2[id.xy] = float4(saturate(0.4 + h), h, 0.5, 0);
        }
        """;

    /// <summary>Packs channels into one export map. Mode selects the template map.</summary>
    public const string Pack = """
        #define RS "RootConstants(num32BitConstants=4, b0), DescriptorTable(SRV(t0, numDescriptors=3)), DescriptorTable(UAV(u0))"
        cbuffer C : register(b0) { uint Size; uint Mode; uint P2; uint P3; };
        Texture2D<float4> Ch0 : register(t0);
        Texture2D<float4> Ch1 : register(t1);
        Texture2D<float4> Ch2 : register(t2);
        RWTexture2D<float4> Out : register(u0);
        float3 toSrgb(float3 c) { return c <= 0.0031308 ? c * 12.92 : 1.055 * pow(c, 1 / 2.4) - 0.055; }
        [RootSignature(RS)] [numthreads(8, 8, 1)]
        void main(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= Size || id.y >= Size) return;
            float4 a = Ch0[id.xy], b = Ch1[id.xy], c = Ch2[id.xy];
            float3 n = float3(b.xy, sqrt(saturate(1 - dot(b.xy, b.xy))));
            float4 o = 0;
            if (Mode == 0) o = float4(toSrgb(a.rgb), a.a);              // BaseMap / Diffuse
            else if (Mode == 1) o = float4(b.www, 1 - b.z);             // MetallicSmoothness (URP)
            else if (Mode == 2) o = float4(n * 0.5 + 0.5, 1);           // Normal (OpenGL Y+)
            else if (Mode == 3) o = c.xxxx;                             // AO (R8)
            else if (Mode == 4) o = c.yyyy;                             // Height (R16)
            else if (Mode == 5) o = b.zzzz;                             // Roughness (R8)
            else if (Mode == 6) o = b.wwww;                             // Metallic (R8)
            Out[id.xy] = o;
        }
        """;
}
