// The game's lighting, when the light from all round has been worked out for one pixel in four (the PERFORMANCE page): LightFew.cs puts this into SurfaceSky.hlsli in
// front of WS_AskSky, and has it ask here instead of the lattices. Without the reading of the lattices in it (LLAsk) the shader is short, and all of it runs much the quicker.
#include "LightFew.hlsli"

Texture2D<uint2> WS_Few : register(t122);
Texture2D<uint4> WS_FewWays : register(t123);
ByteAddressBuffer WS_FewOwn : register(t125);
static int2 wsPixel = 0;

// A pixel that has not asked goes by the two on either side of it, unless it is marked: then they lie on another surface, or in other light, and it has been asked after
// all and has an answer of its own. So nothing leaks round a railing or a thin wall. Grass and leaves may go by one of the two alone.
LLLight WS_FewAsk(float3 normal)
{
    int2 at = wsPixel, odd = LLFewPair(at);
    // (All three are fetched at once, so that nothing waits for anything. For a pixel that asked in any case the two are itself.)
    uint4 tile = WS_FewWays.Load(int3(at.x >> 3, at.y >> 2, 0));
    uint2 a = WS_Few.Load(int3((at - odd) >> 1, 0)), b = WS_Few.Load(int3((at + odd) >> 1, 0));
    uint own, way = LLFewWay(tile, at, own);
    [branch] if (way == 3)
        a = b = WS_FewOwn.Load2(own * 8);
    a = way == 2 ? b : a;
    b = way == 1 ? a : b;
    // (Only where the list had no room for a pixel, LightFew.hlsl: one of the two may be open sky, or both. Then as if in the open.)
    a = a.y != 0 ? a : b.y != 0 ? b : LLFewPack(1.0, 1.0, 0.0);
    b = b.y != 0 ? b : a;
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
