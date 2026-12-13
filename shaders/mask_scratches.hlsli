// Scratches category, evaluated in one projection plane (uv is already scaled). Parameters: 0 scale, 1 seed, 2 density, 3 length, 4 width.
float4 CellRandom(int2 c, uint seed)
{
    uint h = Hash3(int3(c, 0), seed);
    return float4(Rand(h), Rand(Hash(h)), Rand(Hash(h + 1)), Rand(Hash(h + 2)));
}

/// One random straight scratch per cell, thinner towards its ends.
float Lines(float2 uv, uint seed, float density, float halfLength, float width)
{
    int2 i = (int2)floor(uv);
    float v = 0;
    for (int y = -1; y <= 1; y++)
    for (int x = -1; x <= 1; x++)
    {
        int2 c = i + int2(x, y);
        float4 r = CellRandom(c, seed);
        if (r.w > density) continue;
        float angle = r.z * 3.14159265;
        float2 dir = float2(cos(angle), sin(angle));
        float2 rel = uv - (c + r.xy);
        float len = halfLength * (0.35 + 0.65 * frac(r.w * 31.7));
        float t = clamp(dot(rel, dir), -len, len);
        float taper = 1 - pow(abs(t) / max(len, 1e-4), 2);
        float w = width * (0.4 + 0.6 * frac(r.z * 13.1)) * max(taper, 0.15);
        float d = length(rel - dir * t + float2(-dir.y, dir.x) * (Perlin(float3(uv * 3, 0.5), seed) * 0.03));
        v = max(v, (1 - smoothstep(w * 0.45, w, d)) * (0.55 + 0.45 * frac(r.x * 7.9)));
    }
    return v;
}

float Scuffs(float2 uv, uint seed, float density, float len)
{
    int2 i = (int2)floor(uv);
    float v = 0;
    for (int y = -1; y <= 1; y++)
    for (int x = -1; x <= 1; x++)
    {
        int2 c = i + int2(x, y);
        float4 r = CellRandom(c, seed);
        if (r.w > density) continue;
        float2 rel = Rotate2(uv - (c + r.xy), r.z * 6.2831853);
        float fall = 1 - smoothstep(0.3, 0.8, length(rel * float2(0.8, 1.4)) + Perlin(float3(uv * 2.5, 0.5), seed + 1) * 0.35);
        if (fall <= 0) continue;
        float marks = Perlin(float3(rel.x * lerp(14, 2.5, len), rel.y * 30, r.x * 10), seed + 2);
        v = max(v, fall * smoothstep(0.08, 0.3, marks));
    }
    return v;
}

float Pattern(uint op, float2 uv, uint seed)
{
    switch (op)
    {
        case 80: // fine
        {
            float w = 0.006 + Prm(4) * 0.03, len = Prm(3) * 0.9;
            return max(Lines(uv, seed, Prm(2), len, w), max(Lines(uv * 1.7 + 3.3, seed + 1, Prm(2), len, w * 1.4), Lines(uv * 2.9 + 7.1, seed + 2, Prm(2), len, w * 1.8) * 0.7));
        }
        case 81: // coarse
        {
            float w = 0.02 + Prm(4) * 0.07, len = Prm(3) * 0.9;
            return max(Lines(uv, seed, Prm(2), len, w), Lines(uv * 1.8 + 5.7, seed + 1, Prm(2) * 0.6, len, w * 0.7));
        }
        case 82: return max(Scuffs(uv, seed, Prm(2), Prm(3)), Scuffs(uv * 1.9 + 4.2, seed + 3, Prm(2) * 0.7, Prm(3)));
        default: // brushed: many fine hairlines along x over a few softer bands
        {
            float along = lerp(5, 0.35, Prm(3)), across = lerp(12, 90, Prm(2));
            float n = 0, amp = 1, f = 1;
            for (uint o = 0; o < 4; o++)
            {
                n += amp * Perlin(float3(uv.x * along * f, uv.y * across * f, 0.5 + o * 3.7), seed + o);
                f *= 2.6; amp *= 0.7;
            }
            return smoothstep(-0.6, 0.6, n);
        }
    }
}
