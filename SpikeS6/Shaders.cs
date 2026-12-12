namespace SpikeS6;

public static class Shaders
{
    const string Common = """
        #define RS "RootFlags(CBV_SRV_UAV_HEAP_DIRECTLY_INDEXED), RootConstants(num32BitConstants=12, b0)"
        cbuffer C : register(b0) { uint Size; uint OffX; uint OffY; uint LayerIdx; uint Acc0; uint Acc1; uint Acc2; uint PosIdx; uint CurvIdx; uint LayersIdx; uint P10; uint P11; };
        uint hash3(int3 p) { uint h = (uint)p.x * 73856093u ^ (uint)p.y * 19349663u ^ (uint)p.z * 83492791u; h ^= h >> 13; h *= 0x5bd1e995u; h ^= h >> 15; return h; }
        float rnd(int3 p, uint seed) { return (hash3(p) ^ seed * 2654435761u) * (1.0 / 4294967296.0); }
        float vnoise(float3 x, uint seed)
        {
            int3 i = (int3)floor(x); float3 f = frac(x); f = f * f * (3 - 2 * f);
            return lerp(lerp(lerp(rnd(i, seed), rnd(i + int3(1,0,0), seed), f.x), lerp(rnd(i + int3(0,1,0), seed), rnd(i + int3(1,1,0), seed), f.x), f.y),
                        lerp(lerp(rnd(i + int3(0,0,1), seed), rnd(i + int3(1,0,1), seed), f.x), lerp(rnd(i + int3(0,1,1), seed), rnd(i + int3(1,1,1), seed), f.x), f.y), f.z);
        }
        float fbm(float3 p, uint seed, uint oct) { float v = 0, a = 0.5; for (uint o = 0; o < oct; o++) { v += a * vnoise(p, seed + o); p *= 2.02; a *= 0.5; } return v; }
        """;

    /// <summary>Attribute maps: object-space position (UV mapped to a sphere) and a fake curvature.</summary>
    public const string Attributes = Common + """
        [RootSignature(RS)] [numthreads(8, 8, 1)]
        void main(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= Size || id.y >= Size) return;
            RWTexture2D<float4> P = ResourceDescriptorHeap[Acc0];
            RWTexture2D<float4> K = ResourceDescriptorHeap[Acc1];
            float2 uv = (id.xy + 0.5) / Size;
            float th = uv.x * 6.2831853, ph = uv.y * 3.1415926;
            float3 pos = float3(sin(ph) * cos(th), cos(ph), sin(ph) * sin(th));
            P[id.xy] = float4(pos, 1);
            K[id.xy] = float4(saturate(0.5 + (fbm(pos * 12, 99, 4) - 0.5) * 3), 0, 0, 0);
        }
        """;

    /// <summary>One fill layer: evaluates its mask stack and blends all channels into the accumulators in place.</summary>
    public const string Layer = Common + """
        struct Layer { float4 color; float4 pbr; float4 mask0; float4 mask1; uint4 flags; };
        float maskItem(float4 m, float3 pos, float curv, uint seed, uint oct)
        {
            float v = 1;
            if (m.x == 1) v = fbm(pos * m.y, seed, oct);
            else if (m.x == 2) v = pos.y * 0.5 + 0.5;
            else if (m.x == 3) v = curv + (fbm(pos * m.y, seed, oct) - 0.5) * 0.4;
            return saturate((v - m.z) / max(m.w - m.z, 1e-4));
        }
        [RootSignature(RS)] [numthreads(8, 8, 1)]
        void main(uint3 id : SV_DispatchThreadID)
        {
            uint2 p = id.xy + uint2(OffX, OffY);
            if (p.x >= Size || p.y >= Size) return;
            StructuredBuffer<Layer> Ls = ResourceDescriptorHeap[LayersIdx];
            RWTexture2D<float4> A0 = ResourceDescriptorHeap[Acc0];
            RWTexture2D<float4> A1 = ResourceDescriptorHeap[Acc1];
            RWTexture2D<float4> A2 = ResourceDescriptorHeap[Acc2];
            Texture2D<float4> Pos = ResourceDescriptorHeap[PosIdx];
            Texture2D<float4> Curv = ResourceDescriptorHeap[CurvIdx];
            Layer L = Ls[LayerIdx];
            float3 pos = Pos[p].xyz; float curv = Curv[p].x;
            float m = maskItem(L.mask0, pos, curv, L.flags.z, L.flags.w);
            if (L.mask1.x > 0) m *= maskItem(L.mask1, pos, curv, L.flags.z + 17, L.flags.w);
            float a = L.color.a * m;
            uint mode = L.flags.x;
            float4 c0 = A0[p], c1 = A1[p], c2 = A2[p];
            if (mode == 2) { c0 = float4(L.color.rgb, 1); c1 = float4(0, 0, L.pbr.x, L.pbr.y); c2 = float4(L.pbr.w, L.pbr.z, 0.5, 0); }
            else if (mode == 1) { c0.rgb *= lerp(1, L.color.rgb, a); c2.x *= lerp(1, L.pbr.w, a); }
            else
            {
                c0.rgb = lerp(c0.rgb, L.color.rgb, a);
                c1.zw = lerp(c1.zw, L.pbr.xy, a);
                c2.y += L.pbr.z * a;
                c1.xy *= 1 - a * 0.5;
            }
            A0[p] = c0; A1[p] = c1; A2[p] = c2;
        }
        """;
}
