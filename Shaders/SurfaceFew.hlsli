// The game's lighting, when the light from all round has been worked out for one pixel in two or one in four (the PERFORMANCE page): LightFew.cs puts this into SurfaceSky.hlsli in
// front of WS_AskSky, and has it ask here instead of the lattices. Without the reading of the lattices in it (LLAsk) the shader is short, and all of it runs much the quicker.
#include "LightFew.hlsli"

Texture2D<uint2> WS_Few : register(t122);
Texture2D<uint> WS_FewAlone : register(t123);
static int2 wsPixel = 0;

// A pixel that has not asked goes by the two on either side of it, unless it is marked: then they lie on another surface, or in other light, and it has been asked after
// all and has an answer of its own. So nothing leaks round a railing or a thin wall.
LLLight WS_FewAsk(float3 normal)
{
    uint few = LL_FEW_IS;
    int2 at = wsPixel, odd = LLFewPair(at, few);
    const float2 size = frame_.Screen.resolution;
    // (All three are fetched at once, so that nothing waits for anything. For a pixel that asked in any case the two are itself.)
    bool alone = WS_FewAlone.Load(int3(at.x >> 3, at.y >> 2, 0)) >> ((at.y & 3) * 8 + (at.x & 7)) & 1;
    uint2 a = WS_Few.Load(LLFewCell(at - odd, few, size)), b = WS_Few.Load(LLFewCell(at + odd, few, size));
    [branch] if (alone)
        a = b = WS_Few.Load(LLFewCell(at, few, size));
    float3 shareA, shareB, mirrorA, mirrorB;
    float roomA, roomB;
    LLFewOpen(a, shareA, mirrorA, roomA);
    LLFewOpen(b, shareB, mirrorB, roomB);
    LLLight got;
    got.unobstructed = LLOpenSky(normal);
    got.falls = got.unobstructed * ((shareA + shareB) * 0.5);
    got.mirrored = (mirrorA + mirrorB) * 0.5;
    got.open = saturate(LLLum(got.falls) / max(LLLum(got.unobstructed), 1e-9));
    got.room = (roomA + roomB) * 0.5;
    return got;
}
