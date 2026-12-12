// 3D noise for mask generators. Hash-based, no textures, seamless because it runs on surface positions.
#ifndef SP_NOISE
#define SP_NOISE

uint Hash(uint x)
{
    x ^= x >> 16; x *= 0x7feb352d; x ^= x >> 15; x *= 0x846ca68b; x ^= x >> 16;
    return x;
}
uint Hash3(int3 p, uint seed) { return Hash(asuint(p.x) * 73856093u ^ Hash(asuint(p.y) * 19349663u ^ Hash(asuint(p.z) * 83492791u ^ seed))); }
float Rand(uint h) { return (h & 0x00FFFFFF) / 16777216.0; }

float3 Gradient(int3 c, uint seed)
{
    uint h = Hash3(c, seed);
    float z = Rand(h) * 2 - 1, a = Rand(Hash(h)) * 6.2831853;
    float r = sqrt(saturate(1 - z * z));
    return float3(r * cos(a), r * sin(a), z);
}

float3 Fade(float3 t) { return t * t * t * (t * (t * 6 - 15) + 10); }

/// Perlin gradient noise, about -0.7..0.7.
float Perlin(float3 p, uint seed)
{
    int3 i = (int3)floor(p);
    float3 f = p - floor(p), u = Fade(f);
    float n000 = dot(Gradient(i, seed), f);
    float n100 = dot(Gradient(i + int3(1, 0, 0), seed), f - float3(1, 0, 0));
    float n010 = dot(Gradient(i + int3(0, 1, 0), seed), f - float3(0, 1, 0));
    float n110 = dot(Gradient(i + int3(1, 1, 0), seed), f - float3(1, 1, 0));
    float n001 = dot(Gradient(i + int3(0, 0, 1), seed), f - float3(0, 0, 1));
    float n101 = dot(Gradient(i + int3(1, 0, 1), seed), f - float3(1, 0, 1));
    float n011 = dot(Gradient(i + int3(0, 1, 1), seed), f - float3(0, 1, 1));
    float n111 = dot(Gradient(i + int3(1, 1, 1), seed), f - float3(1, 1, 1));
    return lerp(lerp(lerp(n000, n100, u.x), lerp(n010, n110, u.x), u.y), lerp(lerp(n001, n101, u.x), lerp(n011, n111, u.x), u.y), u.z);
}

/// Fractal sum of Perlin octaves, mapped to about 0..1.
float Fbm(float3 p, uint octaves, float persistence, uint seed)
{
    float sum = 0, amp = 1, norm = 0;
    for (uint o = 0; o < octaves; o++)
    {
        sum += Perlin(p, seed + o * 1013u) * amp;
        norm += amp;
        amp *= persistence;
        p *= 2.03;
    }
    return saturate(sum / norm * 0.75 + 0.5);
}

/// Worley: distance to the nearest feature point, 0..~1.
float Cells(float3 p, uint seed)
{
    int3 i = (int3)floor(p);
    float3 f = p - floor(p);
    float best = 8;
    for (int z = -1; z <= 1; z++)
    for (int y = -1; y <= 1; y++)
    for (int x = -1; x <= 1; x++)
    {
        int3 c = int3(x, y, z);
        uint h = Hash3(i + c, seed);
        float3 fp = float3(Rand(h), Rand(Hash(h)), Rand(Hash(h + 1)));
        float3 d = c + fp - f;
        best = min(best, dot(d, d));
    }
    return saturate(sqrt(best));
}

/// Contrast around 0.5 plus a brightness shift. contrast 0..1, balance -1..1.
float ContrastBalance(float v, float contrast, float balance)
{
    v = saturate(v + balance * 0.5);
    float k = 1 / max(1 - contrast * 0.98, 0.02);
    return saturate((v - 0.5) * k + 0.5);
}

#endif
