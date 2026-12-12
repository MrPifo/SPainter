// Noise category: 3D, seamless on any surface. Parameters: 0 scale, 1 seed, then per type.
float ValueNoise(float3 p, uint seed)
{
    int3 i = (int3)floor(p);
    float3 u = Fade(p - floor(p));
    float c[8];
    for (uint k = 0; k < 8; k++) c[k] = Rand(Hash3(i + int3(k & 1, (k >> 1) & 1, k >> 2), seed));
    return lerp(lerp(lerp(c[0], c[1], u.x), lerp(c[2], c[3], u.x), u.y), lerp(lerp(c[4], c[5], u.x), lerp(c[6], c[7], u.x), u.y), u.z);
}

float Simplex(float3 p, uint seed)
{
    int3 i = (int3)floor(p + dot(p, 1.0 / 3));
    float3 x0 = p - i + dot(float3(i), 1.0 / 6);
    float3 g = step(x0.yzx, x0.xyz), l = 1 - g;
    int3 i1 = (int3)min(g, l.zxy), i2 = (int3)max(g, l.zxy);
    float3 x1 = x0 - i1 + 1.0 / 6, x2 = x0 - i2 + 1.0 / 3, x3 = x0 - 0.5;
    float4 t = max(0.6 - float4(dot(x0, x0), dot(x1, x1), dot(x2, x2), dot(x3, x3)), 0);
    t *= t; t *= t;
    return 32 * dot(t, float4(dot(Gradient(i, seed), x0), dot(Gradient(i + i1, seed), x1), dot(Gradient(i + i2, seed), x2), dot(Gradient(i + 1, seed), x3)));
}

/// Octave sum of one basis: 0 simplex, 1 value, 2 ridged, 3 turbulence.
float Fractal(uint basis, float3 p, uint octaves, float persistence, uint seed)
{
    float sum = 0, amp = 1, norm = 0;
    for (uint o = 0; o < octaves; o++)
    {
        uint s = seed + o * 1013u;
        float v;
        if (basis == 0) v = Simplex(p, s) * 0.6 + 0.5;
        else if (basis == 1) v = ValueNoise(p, s);
        else if (basis == 2) { v = 1 - saturate(abs(Perlin(p, s)) * 2); v *= v; }
        else v = saturate(abs(Perlin(p, s)) * 2);
        sum += v * amp;
        norm += amp;
        amp *= persistence;
        p *= 2.03;
    }
    return saturate(sum / norm);
}

/// x = distance to the nearest point, y = distance to the second, z = random value of the nearest cell.
float3 Voronoi(float3 p, uint seed, float jitter)
{
    int3 i = (int3)floor(p);
    float3 f = p - floor(p);
    float first = 8, second = 8, value = 0;
    for (int z = -1; z <= 1; z++)
    for (int y = -1; y <= 1; y++)
    for (int x = -1; x <= 1; x++)
    {
        int3 c = int3(x, y, z);
        uint h = Hash3(i + c, seed);
        float3 fp = lerp(0.5, float3(Rand(h), Rand(Hash(h)), Rand(Hash(h + 1))), jitter);
        float3 d = c + fp - f;
        float dist = dot(d, d);
        if (dist < first) { second = first; first = dist; value = Rand(Hash(h + 2)); }
        else second = min(second, dist);
    }
    return float3(sqrt(first), sqrt(second), value);
}

float Volume(uint op, float3 p, uint seed)
{
    float3 q = p * Prm(0);
    uint octaves = (uint)Prm(2);
    switch (op)
    {
        case 2: return Fbm(q, octaves, Prm(3), seed);
        case 40: return Fractal(0, q, octaves, Prm(3), seed);
        case 41: return Fractal(1, q, octaves, Prm(3), seed);
        case 42: return Fractal(2, q, octaves, Prm(3), seed);
        case 43: return Fractal(3, q, octaves, Prm(3), seed);
        case 44:
        {
            float3 bend = float3(Fbm(q, octaves, 0.5, seed + 1), Fbm(q + 5.2, octaves, 0.5, seed + 2), Fbm(q + 9.7, octaves, 0.5, seed + 3)) - 0.5;
            return Fbm(q + bend * Prm(3) * 4, octaves, 0.5, seed);
        }
        case 3: return 1 - saturate(Voronoi(q, seed, Prm(2)).x);
        case 45:
        {
            float3 v = Voronoi(q, seed, Prm(2));
            return 1 - smoothstep(Prm(3) * 0.6, Prm(3), v.y - v.x);
        }
        case 46: return Voronoi(q, seed, Prm(2)).z;
        default: return ValueNoise(q, seed);
    }
}
