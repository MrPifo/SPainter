// Fullscreen passes: sky background and tonemapping into the shared 8-bit image.
#include "common.hlsli"

struct FsConstants { uint FrameCb; uint Source; uint Pad0; uint Pad1; };
ConstantBuffer<FsConstants> Fs : register(b0);

struct FsOut { float4 Pos : SV_Position; float2 Uv : TEXCOORD0; };

[RootSignature(SP_RS)]
FsOut VSFullscreen(uint id : SV_VertexID)
{
    FsOut o;
    o.Uv = float2((id << 1) & 2, id & 2);
    o.Pos = float4(o.Uv * float2(2, -2) + float2(-1, 1), 1, 1);
    return o;
}

[RootSignature(SP_RS)]
float4 PSSky(FsOut i) : SV_Target
{
    ConstantBuffer<FrameData> f = ResourceDescriptorHeap[Fs.FrameCb];
    TextureCube<float4> spec = ResourceDescriptorHeap[f.EnvSpecular];
    float4 clip = float4(i.Uv * float2(2, -2) + float2(-1, 1), 1, 1);
    float4 w = mul(clip, f.InvViewProj);
    float3 dir = normalize(w.xyz / w.w - f.CameraPos);
    float3 sky = spec.SampleLevel(LinearClamp, RotateY(dir, -f.EnvRotation), f.SkyBlur * (f.SpecularMips - 1)).rgb * f.EnvIntensity;
    // Shadow catcher: where the view ray meets the ground under the model, darken the background.
    if ((f.ShadowFlags & 2) != 0 && dir.y < -1e-4 && f.CameraPos.y > f.GroundY)
    {
        float t = (f.GroundY - f.CameraPos.y) / dir.y;
        float3 p = f.CameraPos + dir * t;
        float2 uv = (p.xz - float2(f.GroundCenterX, f.GroundCenterZ)) / f.GroundExtent;
        if (all(abs(uv) < 1))
        {
            Texture2D<float2> ground = ResourceDescriptorHeap[f.GroundShadow];
            float2 g = ground.SampleLevel(LinearClamp, uv * 0.5 + 0.5, 0);
            float fade = saturate((1 - length(uv)) * 4);
            float sun = f.LightIntensity > 0 ? g.x * 0.7 : 0;
            float shade = (1 - sun) * (1 - g.y * 0.55);
            sky *= lerp(1, shade, fade);
        }
    }
    return float4(sky, 1);
}

// Khronos PBR Neutral (open spec): keeps base colors close to the authored values.
float3 TonemapNeutral(float3 c)
{
    const float start = 0.8 - 0.04, desat = 0.15;
    float x = min(c.r, min(c.g, c.b));
    float offset = x < 0.08 ? x - 6.25 * x * x : 0.04;
    c -= offset;
    float peak = max(c.r, max(c.g, c.b));
    if (peak < start) return c;
    float d = 1 - start;
    float newPeak = 1 - d * d / (peak + d - start);
    c *= newPeak / peak;
    float g = 1 - 1 / (desat * (peak - newPeak) + 1);
    return lerp(c, newPeak.xxx, g);
}

// ACES fitted (Stephen Hill), close to the filmic ACES look in engines.
float3 TonemapAces(float3 c)
{
    static const float3x3 inM = float3x3(0.59719, 0.35458, 0.04823, 0.07600, 0.90834, 0.01566, 0.02840, 0.13383, 0.83777);
    static const float3x3 outM = float3x3(1.60475, -0.53108, -0.07367, -0.10208, 1.10813, -0.00605, -0.00327, -0.07276, 1.07602);
    c = mul(inM, c);
    float3 a = c * (c + 0.0245786) - 0.000090537;
    float3 b = c * (0.983729 * c + 0.4329510) + 0.238081;
    return saturate(mul(outM, a / b));
}

float Dither(float2 p, uint frame) { return frac(52.9829189 * frac(dot(p + frame * 5.588238, float2(0.06711056, 0.00583715)))) - 0.5; }

[RootSignature(SP_RS)]
float4 PSTonemap(FsOut i) : SV_Target
{
    ConstantBuffer<FrameData> f = ResourceDescriptorHeap[Fs.FrameCb];
    Texture2D<float4> src = ResourceDescriptorHeap[Fs.Source];
    uint w, h;
    src.GetDimensions(w, h);
    int2 p = int2(i.Pos.xy);
    float3 c = src.Load(int3(p, 0)).rgb * exp2(f.Exposure);
    c = f.Tonemapper == 1 ? TonemapNeutral(c) : f.Tonemapper == 2 ? TonemapAces(c) : saturate(c);
    c = LinearToSrgb(saturate(c)) + Dither(float2(p), f.FrameIndex) / 255.0;
    // Alpha = perceptual luma for FXAA.
    return float4(c, dot(saturate(c), float3(0.299, 0.587, 0.114)));
}

// FXAA (after Timothy Lottes' FXAA 3.11 quality, compact): finds edges by luma contrast, searches along the edge
// and blends across it. Input: the tonemapped image with luma in alpha. Fs.Pad0 = 1 enables it.
float FxaaLuma(Texture2D<float4> t, float2 uv) { return t.SampleLevel(LinearClamp, uv, 0).a; }

[RootSignature(SP_RS)]
float4 PSFxaa(FsOut i) : SV_Target
{
    Texture2D<float4> src = ResourceDescriptorHeap[Fs.Source];
    uint w, h;
    src.GetDimensions(w, h);
    // The shared image is shown through ANGLE (GL, bottom-left origin): write rows flipped.
    float2 px = float2(i.Pos.x, h - i.Pos.y);
    float2 rcp = 1.0 / float2(w, h);
    float2 uv = px * rcp;
    float4 center = src.SampleLevel(LinearClamp, uv, 0);
    if (Fs.Pad0 == 0) return float4(center.rgb, 1);

    float lM = center.a;
    float lN = FxaaLuma(src, uv + float2(0, -rcp.y)), lS = FxaaLuma(src, uv + float2(0, rcp.y));
    float lE = FxaaLuma(src, uv + float2(rcp.x, 0)), lW = FxaaLuma(src, uv + float2(-rcp.x, 0));
    float lMax = max(lM, max(max(lN, lS), max(lE, lW)));
    float lMin = min(lM, min(min(lN, lS), min(lE, lW)));
    float range = lMax - lMin;
    if (range < max(0.0312, lMax * 0.125)) return float4(center.rgb, 1);

    float lNW = FxaaLuma(src, uv - rcp), lSE = FxaaLuma(src, uv + rcp);
    float lNE = FxaaLuma(src, uv + float2(rcp.x, -rcp.y)), lSW = FxaaLuma(src, uv + float2(-rcp.x, rcp.y));
    // Sub-pixel blend amount.
    float avg = (2 * (lN + lS + lE + lW) + lNW + lNE + lSW + lSE) / 12;
    float sub = saturate(abs(avg - lM) / range);
    sub = smoothstep(0, 1, sub); sub = sub * sub * 0.75;
    // Edge direction.
    float edgeH = abs(lNW + lNE - 2 * lN) + 2 * abs(lW + lE - 2 * lM) + abs(lSW + lSE - 2 * lS);
    float edgeV = abs(lNW + lSW - 2 * lW) + 2 * abs(lN + lS - 2 * lM) + abs(lNE + lSE - 2 * lE);
    bool horz = edgeH >= edgeV;
    float l1 = horz ? lN : lW, l2 = horz ? lS : lE;
    float g1 = abs(l1 - lM), g2 = abs(l2 - lM);
    float step = horz ? rcp.y : rcp.x;
    float lLocal;
    float grad;
    if (g1 >= g2) { step = -step; lLocal = (l1 + lM) * 0.5; grad = g1; } else { lLocal = (l2 + lM) * 0.5; grad = g2; }
    float2 e = uv;
    if (horz) e.y += step * 0.5; else e.x += step * 0.5;
    float2 dir = horz ? float2(rcp.x, 0) : float2(0, rcp.y);
    // Search both ends of the edge.
    static const float steps[10] = { 1, 1, 1, 1, 1.5, 2, 2, 2, 4, 8 };
    float2 p1 = e - dir, p2 = e + dir;
    float d1 = FxaaLuma(src, p1) - lLocal, d2 = FxaaLuma(src, p2) - lLocal;
    float threshold = grad * 0.25;
    bool done1 = abs(d1) >= threshold, done2 = abs(d2) >= threshold;
    [unroll] for (int k = 0; k < 10 && !(done1 && done2); k++)
    {
        if (!done1) { p1 -= dir * steps[k]; d1 = FxaaLuma(src, p1) - lLocal; done1 = abs(d1) >= threshold; }
        if (!done2) { p2 += dir * steps[k]; d2 = FxaaLuma(src, p2) - lLocal; done2 = abs(d2) >= threshold; }
    }
    float dist1 = horz ? uv.x - p1.x : uv.y - p1.y;
    float dist2 = horz ? p2.x - uv.x : p2.y - uv.y;
    bool near1 = dist1 < dist2;
    float dist = min(dist1, dist2);
    float len = dist1 + dist2;
    bool centerSmaller = lM - lLocal < 0;
    bool correct = ((near1 ? d1 : d2) < 0) != centerSmaller;
    float edgeBlend = correct ? 0.5 - dist / len : 0;
    float blend = max(edgeBlend, sub);
    float2 fuv = uv;
    if (horz) fuv.y += blend * step; else fuv.x += blend * step;
    return float4(src.SampleLevel(LinearClamp, fuv, 0).rgb, 1);
}
