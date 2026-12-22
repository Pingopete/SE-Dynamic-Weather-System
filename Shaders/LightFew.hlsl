// The light from all round for one pixel in two, or one in four: the same question the game's lighting would ask of the lattices for that pixel (LightRead.hlsli, LLAsk; here by the quicker LightLean.hlsli), asked
// before it, by itself. What is kept is not the light but what share of the open sky's light it comes to, so that a pixel that takes it from its neighbours still turns
// its own face to the sky. (LightFew.cs)
// LL_FEW_PART 1: the pixels that ask in any case. 2: which of the others cannot go by the two beside them. 3: those ask as well, one after another out of a list, with no gaps between
// them: asked by the lighting itself, scattered as they are, one in a hundred cost it as much as a quarter of the picture.
SamplerState LinearSampler : register(s2);
#include "LightRead.hlsli"
#include "LightLean.hlsli"
#include "LightFew.hlsli"

// The game's numbers for a frame, those of them that say where a pixel lies (Frame.hlsli).
cbuffer Frame : register(b0)
{
    float4x4 fewLens : packoffset(c4);          // Environment.projection_matrix
    float4x4 fewTurn : packoffset(c16);         // Environment.inv_view_matrix
    uint2 fewOff : packoffset(c35.x);           // Screen.offset
    float2 fewSize : packoffset(c35.z);         // Screen.resolution
};
Texture2D<float> FewDepth : register(t0);
Texture2D<float4> FewNormal : register(t1);     // the game's second picture of surfaces: the way they face, as the camera sees it, packed in x and y

uint2 FewAsk(int2 at, float depth)
{
    float2 across = 1.0 / fewSize, uv = ((float2)at - (float2)fewOff) * across + across * 0.5;
    float2 reach = 1.0 / float2(fewLens._11, fewLens._22);
    float3 ray = float3(fewLens._31 * reach.x, fewLens._32 * reach.y, 0.0) + float3(lerp(-reach.x, reach.x, uv.x), -lerp(-reach.y, reach.y, uv.y), -1.0);
    float3 way = mul(ray, (float3x3)fewTurn), p = way * (fewLens._43 / (depth + fewLens._33));
    float2 f = FewNormal.Load(int3(at, 0)).xy * 4.0 - 2.0;
    float ff = dot(f, f);
    float3 n = mul(float3(f * sqrt(max(1.0 - ff * 0.25, 0.0)), 1.0 - ff * 0.5), (float3x3)fewTurn);
    LLLight l = LLAskLean(p, n, reflect(normalize(way), n));
    return LLFewPack(l.falls / l.unobstructed, l.mirrored, l.room);
}

#if LL_FEW_PART == 1
RWTexture2D<uint2> Few : register(u0);
[numthreads(8, 8, 1)]
void main(uint3 i : SV_DispatchThreadID)
{
    uint few = LL_FEW_IS;
    int2 at = few == 2 ? int2(i.x * 2 + (i.y & 1), i.y) : (int2)i.xy * 2;
    if (few == 0 || any(at >= (int2)fewSize))
        return;
    float depth = FewDepth.Load(int3(at, 0));
    uint2 says = 0;
    [branch] if (depth > 0.0)
        says = FewAsk(at, depth);
    Few[LLFewCell(at, few, fewSize).xy] = says;
}
#endif

#if LL_FEW_PART == 2
#define LL_FEW_TURN 0.35        // how far each of the two may be turned from the pixel, about in radians, and
#define LL_FEW_MID 0.1          // how far the middle of the two
#define LL_FEW_STEP 0.12        // how much of the light the two may differ by
#define LL_FEW_SHINE 0.2        // and in the share of the sky they mirror
Texture2D<uint2> Few : register(t2);
RWTexture2D<uint> Alone : register(u0);         // a bit for each pixel of a tile of 8 x 4
RWByteAddressBuffer List : register(u1);        // the pixels to be asked after all, one after another
RWByteAddressBuffer Count : register(u2);       // how many they are
groupshared uint alone[2];

// Whether the two on either side can answer for a pixel: both lie on its own surface, face as it does, and say nearly the same. Over a flat surface the depth the card keeps goes
// evenly, so the two together tell whether this one lies between them. (Five centimetres count for nothing: the lattices know nothing so fine.)
bool FewBetween(int2 at, int2 odd, uint few, float depth)
{
    int3 a = int3(at - odd, 0), b = int3(at + odd, 0);
    float dA = FewDepth.Load(a), dB = FewDepth.Load(b), slack = depth * (0.05 * (depth + fewLens._33) / fewLens._43 + 0.002);
    [branch] if (abs(dA + dB - depth * 2.0) > slack * 2.0 || max(abs(dA - depth), abs(dB - depth)) > depth * 0.05 + slack)
        return false;
    // (The packed way a surface faces is as far apart as the angle is wide, nearly. What the two make of it together may be out by less than each.)
    float2 n = FewNormal.Load(int3(at, 0)).xy, nA = (FewNormal.Load(a).xy - n) * 4.0, nB = (FewNormal.Load(b).xy - n) * 4.0, mid = (nA + nB) * 0.5;
    [branch] if (max(dot(nA, nA), dot(nB, nB)) > LL_FEW_TURN * LL_FEW_TURN || dot(mid, mid) > LL_FEW_MID * LL_FEW_MID)
        return false;
    uint2 vA = Few.Load(LLFewCell(a.xy, few, fewSize)), vB = Few.Load(LLFewCell(b.xy, few, fewSize));
    float3 sA, sB, mA, mB;
    float rA, rB;
    LLFewOpen(vA, sA, mA, rA);
    LLFewOpen(vB, sB, mB, rB);
    float lA = LLLum(sA), lB = LLLum(sB);
    return vA.y != 0 && vB.y != 0 && abs(lA - lB) <= LL_FEW_STEP * max(lA, lB) + 0.002 && abs(LLLum(mA) - LLLum(mB)) <= LL_FEW_SHINE;
}

[numthreads(8, 8, 1)]
void main(uint3 i : SV_DispatchThreadID, uint3 g : SV_GroupID, uint3 t : SV_GroupThreadID, uint one : SV_GroupIndex)
{
    if (one < 2)
        alone[one] = 0;
    GroupMemoryBarrierWithGroupSync();
    uint few = LL_FEW_IS;
    int2 at = (int2)i.xy, odd = LLFewPair(at, few);
    [branch] if (any(odd) && all(at < (int2)fewSize))
    {
        float depth = FewDepth.Load(int3(at, 0));
        [branch] if (depth > 0.0 && !FewBetween(at, odd, few, depth))
        {
            uint had;
            InterlockedOr(alone[t.y >> 2], 1u << ((t.y & 3) * 8 + t.x), had);
        }
    }

    GroupMemoryBarrierWithGroupSync();
    if (one < 2)
        Alone[uint2(g.x, g.y * 2 + one)] = alone[one];
    [branch] if (one == 0 && (alone[0] | alone[1]) != 0)
    {
        uint many = countbits(alone[0]) + countbits(alone[1]), from;
        Count.InterlockedAdd(0, many, from);
        [loop] for (uint part = 0; part < 2; part++)
        {
            uint left = alone[part];
            [loop] while (left != 0)
            {
                uint k = firstbitlow(left);
                left &= left - 1;
                List.Store(from * 4, (g.x * 8 + (k & 7)) | (g.y * 8 + part * 4 + (k >> 3)) << 16);
                from++;
            }
        }
    }
}
#endif

#if LL_FEW_PART == 3
RWTexture2D<uint2> Few : register(u0);
ByteAddressBuffer List : register(t2);
ByteAddressBuffer Count : register(t3);
[numthreads(128, 1, 1)]
void main(uint3 i : SV_DispatchThreadID)
{
    if (i.x >= Count.Load(0))
        return;
    uint v = List.Load(i.x * 4);
    int2 at = int2(v & 0xffff, v >> 16);
    Few[LLFewCell(at, LL_FEW_IS, fewSize).xy] = FewAsk(at, FewDepth.Load(int3(at, 0)));
}
#endif

#if LL_FEW_PART == 4
// How many groups the list comes to.
ByteAddressBuffer Count : register(t3);
RWByteAddressBuffer Groups : register(u0);
[numthreads(1, 1, 1)]
void main()
{
    Groups.Store3(0, uint3((Count.Load(0) + 127) / 128, 1, 1));
}
#endif
