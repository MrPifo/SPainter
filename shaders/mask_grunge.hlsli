// Grunge category: 3D, built from Perlin and Voronoi. Parameters: 0 scale, 1 seed, then per type.
/// x = distance to the nearest point, y = distance to the second, z = random value of the nearest cell.
float3 Voronoi(float3 p, uint seed)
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
        float3 d = c + float3(Rand(h), Rand(Hash(h)), Rand(Hash(h + 1))) - f;
        float dist = dot(d, d);
        if (dist < first) { second = first; first = dist; value = Rand(Hash(h + 2)); }
        else second = min(second, dist);
    }
    return float3(sqrt(first), sqrt(second), value);
}

float3 Bend(float3 q, uint seed) { return float3(Perlin(q, seed + 11), Perlin(q + 4.7, seed + 12), Perlin(q + 8.3, seed + 13)); }

static float3 GenNormal = float3(0, 0, 1); // surface normal of the texel, set by the mask pass

/// Thin runs that start at a random point and flow straight down the surface, narrower and fainter towards the end.
/// Each cell holds at most one run; it is measured across the surface (horizontal tangent), so it bends with round shapes.
float Drips(float3 q, uint seed, float density, float runLength)
{
    float3 n = GenNormal;
    float side = 1 - smoothstep(0.55, 0.85, abs(n.y)); // walls only: no runs on tops or undersides
    if (side <= 0) return 0;
    float3 h = normalize(cross(float3(0, 1, 0), n) + 1e-5);
    int3 i = (int3)floor(q);
    float maxLen = 0.5 + runLength * 3.5;
    float v = 0;
    for (int y = 0; y <= 4; y++)
    for (int z = -1; z <= 1; z++)
    for (int x = -1; x <= 1; x++)
    {
        int3 c = i + int3(x, y, z);
        uint hc = Hash3(c, seed);
        if (Rand(hc) > density) continue;
        float3 a = c + float3(Rand(Hash(hc + 1)), Rand(Hash(hc + 2)), Rand(Hash(hc + 3)));
        float3 rel = q - a;
        rel -= n * dot(rel, n);
        float down = -rel.y, len = maxLen * (0.3 + 0.7 * Rand(Hash(hc + 4)));
        if (down < -0.08 || down > len) continue;
        float k = saturate(down / len);
        float u = dot(rel, h) + Perlin(float3(down * 1.5, a.x, a.z), seed + 3) * 0.04;
        float w = (0.02 + 0.04 * Rand(Hash(hc + 5))) * lerp(1, 0.45, k);
        float d = length(float2(u, min(down, 0))); // round head where the run starts
        float fade = pow(1 - k, 0.7) * (0.6 + 0.4 * Rand(Hash(hc + 6)));
        v = max(v, (1 - smoothstep(w * 0.4, w, d)) * fade);
    }
    return v * side;
}

float Volume(uint op, float3 p, uint seed)
{
    float3 q = p * Prm(0);
    switch (op)
    {
        case 60: // clouds
        {
            float n = Fbm(q, 6, 0.55, seed);
            float t = lerp(0.75, 0.25, Prm(2));
            return smoothstep(t - 0.22, t + 0.22, n);
        }
        case 61: // stains: blotches with a dried rim
        {
            float n = Fbm(q + Bend(q * 1.7, seed) * 0.7, 5, 0.6, seed);
            float t = lerp(0.68, 0.34, Prm(2)), w = 0.004 + Prm(3) * 0.12;
            float body = smoothstep(t - w, t + w, n);
            return body * (0.55 + 0.45 * (1 - smoothstep(t + w, t + w + 0.09, n)));
        }
        case 62: // smudges: noise dragged along a slowly turning direction
        {
            float3 dir = normalize(Bend(q * 0.35, seed + 5) + 1e-4);
            float3 r = q + Bend(q * 0.8, seed) * 0.5;
            r -= dir * dot(r, dir) * Prm(2) * 0.85;
            float blot = smoothstep(0.45, 0.72, Fbm(r * 1.6, 4, 0.6, seed));
            return blot * (0.55 + 0.45 * Fbm(r * 7, 3, 0.6, seed + 2));
        }
        case 63: // dust specks
        {
            float3 v = Voronoi(q, seed);
            if (v.z > Prm(2)) return 0;
            float radius = Prm(3) * 0.75 * (0.35 + 0.65 * frac(v.z * 17.3));
            return 1 - smoothstep(radius * 0.6, radius, v.x + Perlin(q * 3, seed + 4) * 0.12);
        }
        case 64: return Drips(q, seed, Prm(2), Prm(3));
        default: // cracks
        {
            float3 r = q + Bend(q * 1.9, seed) * 0.45 + Bend(q * 6, seed + 3) * 0.08;
            float3 v = Voronoi(r, seed);
            float crack = 1 - smoothstep(Prm(2) * 0.5, Prm(2), v.y - v.x);
            return crack * lerp(1, smoothstep(0.42, 0.56, Fbm(q * 1.4, 3, 0.5, seed + 9)), Prm(3));
        }
    }
}
