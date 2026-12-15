// 2D UV view: one channel of the active texture set on a checker background, plus the UV wireframe on top.
#include "common.hlsli"

struct Vertex { float3 Pos; float3 Normal; float4 Tangent; float2 Uv; };
static const uint NoTexture = 0xFFFFFFFF;

struct UvConstants
{
    uint FrameCb; uint Color; uint Material; uint Normal;
    uint Emission; uint Height; uint Bake; uint Thick;
    uint Id; uint Pos; uint Vertices; uint Mode;
    float2 Pan; float Zoom; float Aspect;
    uint Bent; uint Baked; uint SpecularMap; uint Pad2;
};
ConstantBuffer<UvConstants> U : register(b0);

struct FsOut { float4 Pos : SV_Position; float2 Screen : TEXCOORD0; };

[RootSignature(SP_RS)]
FsOut VSUvBackground(uint id : SV_VertexID)
{
    FsOut o;
    float2 p = float2((id << 1) & 2, id & 2);
    o.Pos = float4(p * 2 - 1, 0, 1);
    o.Screen = p * 2 - 1; // -1..1, y up
    return o;
}

/// Screen (-1..1) to UV (0..1, v up).
float2 ScreenToUv(float2 s) { return U.Pan + s * float2(U.Aspect, 1) * 0.5 / U.Zoom; }
float2 UvToScreen(float2 uv) { return (uv - U.Pan) * 2 * U.Zoom / float2(U.Aspect, 1); }

[RootSignature(SP_RS)]
float4 PSUvBackground(FsOut i) : SV_Target
{
    float2 uv = ScreenToUv(i.Screen);
    float2 cell = floor(uv * 16);
    float checker = fmod(abs(cell.x + cell.y), 2) < 1 ? 0.035 : 0.05;
    if (any(uv < 0) || any(uv > 1) || U.Color == NoTexture) return float4(checker.xxx * 0.6, 1);
    float2 tc = float2(uv.x, 1 - uv.y);
    Texture2D<float4> pos = ResourceDescriptorHeap[U.Pos];
    uint w, h; pos.GetDimensions(w, h);
    if (pos.Load(int3(tc * float2(w, h), 0)).w <= 0) return float4(checker.xxx, 1);
    Texture2D<float4> color = ResourceDescriptorHeap[U.Color];
    Texture2D<float4> material = ResourceDescriptorHeap[U.Material];
    float4 m = material.Sample(LinearClamp, tc);
    switch (U.Mode)
    {
        case 2: return float4(U.SpecularMap != NoTexture ? 1 - m.xxx : m.xxx, 1);
        case 3:
            if (U.SpecularMap != NoTexture) { Texture2D<float4> s = ResourceDescriptorHeap[U.SpecularMap]; return float4(s.Sample(LinearClamp, tc).rgb, 1); }
            return float4(m.yyy, 1);
        case 4: { Texture2D<float4> n = ResourceDescriptorHeap[U.Normal]; return float4(n.Sample(LinearClamp, tc).xyz * 0.5 + 0.5, 1); }
        case 5: { Texture2D<float> ht = ResourceDescriptorHeap[U.Height]; return float4((ht.Sample(LinearClamp, tc) * 0.5 + 0.5).xxx, 1); }
        case 6: { Texture2D<float4> e = ResourceDescriptorHeap[U.Emission]; return float4(e.Sample(LinearClamp, tc).rgb, 1); }
        case 7: { Texture2D<float2> b = ResourceDescriptorHeap[U.Bake]; return float4(b.Sample(LinearClamp, tc).xxx, 1); }
        case 8: { Texture2D<float2> b = ResourceDescriptorHeap[U.Bake]; return float4(b.Sample(LinearClamp, tc).yyy, 1); }
        case 9: { Texture2D<float> t = ResourceDescriptorHeap[U.Thick]; return float4(t.Sample(LinearClamp, tc).xxx, 1); }
        case 10: { Texture2D<float4> d = ResourceDescriptorHeap[U.Id]; return float4(d.Sample(LinearClamp, tc).rgb, 1); }
        case 13: { Texture2D<float4> bk = ResourceDescriptorHeap[U.Baked]; return float4(bk.Sample(LinearClamp, tc).xyz * 0.5 + 0.5, 1); }
        case 14: { Texture2D<float4> bk = ResourceDescriptorHeap[U.Baked]; return float4((bk.Sample(LinearClamp, tc).w * 0.5 + 0.5).xxx, 1); }
        case 11: { Texture2D<float4> bn = ResourceDescriptorHeap[U.Bent]; return float4(bn.Sample(LinearClamp, tc).xyz * 0.5 + 0.5, 1); }
        case 12: { Texture2D<float4> n = ResourceDescriptorHeap[U.Normal]; return float4(n.Sample(LinearClamp, tc).xyz * 0.5 + 0.5, 1); } // no mesh here: the tangent space normal
        default: return float4(color.Sample(LinearClamp, tc).rgb, 1);
    }
}

struct WireOut { float4 Pos : SV_Position; };

[RootSignature(SP_RS)]
WireOut VSUvWire(uint id : SV_VertexID)
{
    StructuredBuffer<Vertex> vb = ResourceDescriptorHeap[U.Vertices];
    WireOut o;
    o.Pos = float4(UvToScreen(vb[id].Uv), 0, 1);
    return o;
}

[RootSignature(SP_RS)]
float4 PSUvWire(WireOut i) : SV_Target { return float4(0.30, 0.31, 0.34, 1) * 0.35; }
