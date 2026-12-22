// The light from all round worked out for one pixel in so many (the PERFORMANCE page's "Bounce and sky light"): what both sides of it share. Shaders\LightFew.hlsl works it
// out before the game lights the world; the lighting (SurfaceFew.hlsli) takes it from there. LightRead.hlsli stands before this.
#ifndef LL_FEW
#define LL_FEW

// llOrder[3].w: 0 every pixel reads the lattices for itself, 2 every second one does (as on a chessboard), 4 one in each square of four.
#define LL_FEW_IS (llOrder[3].w)

// How far on each side of a pixel the two lie that answer for it (nought: it has asked for itself).
int2 LLFewPair(int2 pixel, uint few) { return few == 2 ? int2((pixel.x ^ pixel.y) & 1, 0) : pixel & 1; }

// Where a pixel's answer is kept in a picture of the screen's size: those that ask lie close together at its low corner, for the card reads what lies together quickest.
// Beside and above them the others have places of their own, for those that must ask after all.
int3 LLFewCell(int2 pixel, uint few, float2 size)
{
    int2 low = ((int2)(size + 0.5) + 1) >> 1, odd = LLFewPair(pixel, few);
    return int3((pixel.x >> 1) + odd.x * low.x, few == 2 ? pixel.y : (pixel.y >> 1) + odd.y * low.y, 0);
}

// An answer in two whole numbers. x: the light over the open sky's light on the same face, three colours of nine bits with one exponent. y: the share of the open sky's light from
// the way it mirrors (7, 8 and 7 bits with an exponent of three), and in the highest seven how far it is a grid's own answer, from 1 on: nought there is no answer at all.
uint2 LLFewPack(float3 share, float3 mirror, float room)
{
    share = clamp(share, 0.0, 65408.0);
    mirror = clamp(mirror, 0.0, 7.9);
    float most = max(max(share.r, share.g), max(share.b, 1.6e-5));
    int e = clamp((int)floor(log2(most)) + 16, 0, 31);
    float by = exp2((float)(24 - e));
    if (most * by >= 511.5)
    {
        e = min(e + 1, 31);
        by *= 0.5;
    }

    uint3 s = min((uint3)(share * by + 0.5), 511);
    float mostM = max(mirror.r, max(mirror.g, mirror.b));
    int f = clamp((int)ceil(log2(max(mostM, 1e-3))) + 4, 0, 7);
    uint3 m = (uint3)(saturate(mirror * exp2((float)(4 - f))) * float3(127.0, 255.0, 127.0) + 0.5);
    return uint2(s.r | s.g << 9 | s.b << 18 | (uint)e << 27, m.r | m.g << 7 | m.b << 15 | (uint)f << 22 | (uint)(saturate(room) * 126.0 + 1.5) << 25);
}

void LLFewOpen(uint2 v, out float3 share, out float3 mirror, out float room)
{
    share = float3(v.x & 511, v.x >> 9 & 511, v.x >> 18 & 511) * exp2((float)(v.x >> 27) - 24.0);
    mirror = float3(v.y & 127, v.y >> 7 & 255, v.y >> 15 & 127) * float3(1.0 / 127.0, 1.0 / 255.0, 1.0 / 127.0) * exp2((float)(v.y >> 22 & 7) - 4.0);
    room = ((float)(v.y >> 25) - 1.0) * (1.0 / 126.0);
}

#endif
