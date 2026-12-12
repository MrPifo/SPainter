// Mask from an image (texture in Parent). Parameters: 1 projection (0 UV, 1 triplanar), 2 tiling.
float Sample(Texture2D<float4> t, float2 uv, float footprint)
{
    uint w, h, mips; t.GetDimensions(0, w, h, mips);
    return t.SampleLevel(AnisoWrap, uv, log2(max(w * footprint, 1e-4))).r;
}

float ImageMask(float3 p, float3 pn, float3 n)
{
    if (M.Parent == 0xFFFFFFFF) return 0;
    Texture2D<float4> t = ResourceDescriptorHeap[M.Parent];
    float tiling = Prm(2);
    if ((uint)Prm(1) == 0)
    {
        float2 uv = float2((CurrentPx.x + 0.5) / M.Size, 1 - (CurrentPx.y + 0.5) / M.Size);
        return Sample(t, Domain2(uv, tiling, 0) * tiling * float2(1, -1), tiling / M.Size);
    }
    // Texel world size from the position bake, for the mip level.
    Texture2D<float4> pos = ResourceDescriptorHeap[M.Pos];
    uint2 next = uint2(min(CurrentPx.x + 1, M.Size - 1), CurrentPx.y);
    float footprint = max(length(pos[next].xyz - p), 1e-6) * tiling * M.InvExtent;
    float3 w = PlaneWeights(n);
    float v = 0;
    if (w.x > 0.002) v += w.x * Sample(t, Domain2(pn.zy, tiling, 0) * tiling, footprint);
    if (w.y > 0.002) v += w.y * Sample(t, Domain2(pn.xz, tiling, 0) * tiling, footprint);
    if (w.z > 0.002) v += w.z * Sample(t, Domain2(pn.xy, tiling, 0) * tiling, footprint);
    return v;
}
