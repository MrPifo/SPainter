// Patterns category, evaluated in one projection plane (uv is already scaled). Parameters: 0 scale, 1 seed, then per type.
float CellValue(int2 c, uint seed) { return Rand(Hash3(int3(c, 0), seed)); }
float Element(float inside, int2 cell, uint seed, float variation) { return inside * lerp(1, CellValue(cell, seed), variation); }
/// 1 from the given distance to the element border on.
float Inside(float distance, float gap) { return smoothstep(gap * 0.5 - 0.006, gap * 0.5 + 0.006, distance); }

float Pattern(uint op, float2 uv, uint seed)
{
    int2 c = (int2)floor(uv);
    float2 f = uv - floor(uv);
    float2 edge = min(f, 1 - f);
    switch (op)
    {
        case 100: return Element(Inside(min(edge.x, edge.y), Prm(2)), c, seed, Prm(3));
        case 101: // bricks: two rows per cell, every second row shifted by half a brick
        {
            float row = floor(uv.y * 2);
            float x = uv.x + 0.5 * ((int)row & 1);
            float fx = frac(x), fy = frac(uv.y * 2);
            float d = min(min(fx, 1 - fx), min(fy, 1 - fy) * 0.5);
            return Element(Inside(d, Prm(2)), int2((int)floor(x), (int)row), seed, Prm(3));
        }
        case 102: // hexagons
        {
            float2 r = float2(1, 1.7320508), h = r * 0.5;
            float2 a = uv - r * floor(uv / r) - h;
            float2 b = (uv - h) - r * floor((uv - h) / r) - h;
            float2 g = dot(a, a) < dot(b, b) ? a : b;
            float2 q = abs(g);
            float d = 0.5 - max(q.x, dot(q, float2(0.5, 0.8660254)));
            return Element(Inside(d, Prm(2)), (int2)round((uv - g) * 2), seed, Prm(3));
        }
        case 103: // dots
        {
            float2 center = 0.5 + (float2(CellValue(c, seed), CellValue(c, seed + 1)) - 0.5) * Prm(4) * (1 - Prm(2));
            float radius = Prm(2) * 0.5;
            return 1 - smoothstep(radius * (1 - Prm(3)) - 0.006, radius + 0.006, length(f - center));
        }
        case 104: // stripes
        {
            float soft = 0.006 + Prm(3) * 0.25;
            return 1 - smoothstep(Prm(2) * 0.5 - soft, Prm(2) * 0.5 + soft, abs(f.x - 0.5));
        }
        case 105: return (c.x + c.y) & 1;
        case 106: return 1 - Inside(min(edge.x, edge.y), Prm(2));
        default: // weave
        {
            bool flat = ((c.x + c.y) & 1) == 0;
            float across = flat ? f.y : f.x, along = flat ? f.x : f.y;
            return Inside(min(across, 1 - across), Prm(2)) * (0.45 + 0.55 * sin(along * 3.14159265)) * (0.75 + 0.25 * sin(across * 3.14159265));
        }
    }
}
