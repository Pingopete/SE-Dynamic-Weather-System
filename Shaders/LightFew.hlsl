// The light from all round for one pixel in four: the same question the game's lighting would ask of the lattices for that pixel (LightRead.hlsli, LLAsk; here by the quicker LightLean.hlsli), asked
// before it, by itself. What is kept is not the light but what share of the open sky's light it comes to, so that a pixel that takes it from its neighbours still turns
// its own face to the sky. (LightFew.cs)
// LL_FEW_PART 1: the pixels that ask in any case. 2: which of the others cannot go by the two beside them. 3: those ask as well, one after another out of a list, with no gaps between
// them: asked by the lighting itself, scattered as they are, one in a hundred cost it as much as a quarter of the picture.
//
// Grass and leaves would nearly all have to ask: no two pixels of them lie on one surface. They go by where they are instead, and share one soft light with whatever grows or lies beside them:
// the lattices know nothing finer than a quarter of a block, so in the open what they say for one blade is as good for the next.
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


// The game marks what a surface is in the same picture (ShaderOverride.MarkFoliage, SurfaceSky.hlsli): 0 blocks and all else, a third grass and trees, 1 the ground.
bool FewGrows(float mark) { return mark > 0.15 && mark < 0.5; }
float FewFar(float depth) { return fewLens._43 / (depth + fewLens._33); }       // metres before the camera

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
RWByteAddressBuffer Count : register(u1);       // its second word: how much of the picture is surfaces, by one pixel in 16 x 16 (LightFew.Dearer)
[numthreads(8, 8, 1)]
void main(uint3 i : SV_DispatchThreadID, uint3 t : SV_GroupThreadID)
{
    int2 at = (int2)i.xy * 2;
    if (LL_FEW_IS == 0 || any(at >= (int2)fewSize))
        return;
    float depth = FewDepth.Load(int3(at, 0));
    uint2 says = 0;
    [branch] if (depth > 0.0)
    {
        says = FewAsk(at, depth);
        [branch] if (all(t.xy == 4))
            Count.InterlockedAdd(4, 1);
    }

    Few[i.xy] = says;
}
#endif

#if LL_FEW_PART == 2
#define LL_FEW_TURN 0.35        // how far each of the two may be turned from the pixel, about in radians, and
#define LL_FEW_MID 0.1          // how far the middle of the two
#define LL_FEW_STEP 0.12        // how much of the light the two may differ by
#define LL_FEW_SHINE 0.2        // and in the share of the sky they mirror
#define LL_FEW_NEAR 0.3         // metres: how much nearer or farther than grass and leaves what they go by may lie,
#define LL_FEW_NEARER 0.01      // and as much more of the way from the camera;
#define LL_FEW_APART 0.1        // how much of the light the two may then differ by;
#define LL_FEW_SHADED 0.9       // and with less than this of the open sky's light it matters how each blade is turned
Texture2D<uint2> Few : register(t2);
RWTexture2D<uint4> Ways : register(u0);         // LLFewWay's
RWByteAddressBuffer Own : register(u1);         // the pixels to be asked after all, one after another; each stands where its answer is to be, eight bytes to each
RWByteAddressBuffer Count : register(u2);       // how many they are
groupshared uint low[2];
groupshared uint high[2];

// Whether the two on either side can answer for a pixel: both lie on its own surface, face as it does, and say nearly the same. Over a flat surface the depth the card keeps goes
// evenly, so the two together tell whether this one lies between them. (Five centimetres count for nothing: the lattices know nothing so fine.)
bool FewBetween(int2 at, int2 odd, float depth, float dA, float dB, float2 n, float2 nA, float2 nB)
{
    float slack = depth * (0.05 * (depth + fewLens._33) / fewLens._43 + 0.002);
    // (The packed way a surface faces is as far apart as the angle is wide, nearly. What the two make of it together may be out by less than each.)
    nA = (nA - n) * 4.0;
    nB = (nB - n) * 4.0;
    float2 mid = (nA + nB) * 0.5;
    [branch] if (abs(dA + dB - depth * 2.0) > slack * 2.0 || max(abs(dA - depth), abs(dB - depth)) > depth * 0.05 + slack
        || max(dot(nA, nA), dot(nB, nB)) > LL_FEW_TURN * LL_FEW_TURN || dot(mid, mid) > LL_FEW_MID * LL_FEW_MID)
        return false;
    uint2 vA = Few.Load(int3((at - odd) >> 1, 0)), vB = Few.Load(int3((at + odd) >> 1, 0));
    float3 sA, sB, mA, mB;
    float rA, rB;
    LLFewOpen(vA, sA, mA, rA);
    LLFewOpen(vB, sB, mB, rB);
    float lA = LLLum(sA), lB = LLLum(sB);
    return vA.y != 0 && vB.y != 0 && abs(lA - lB) <= LL_FEW_STEP * max(lA, lB) + 0.002 && abs(LLLum(mA) - LLLum(mB)) <= LL_FEW_SHINE;
}

uint FewWay(int2 at, int2 odd, float depth)
{
    int3 a = int3(at - odd, 0), b = int3(at + odd, 0);
    float dA = FewDepth.Load(a), dB = FewDepth.Load(b);
    float4 n = FewNormal.Load(int3(at, 0)), nA = FewNormal.Load(a), nB = FewNormal.Load(b);
    [branch] if (n.a > 0.15 && (FewGrows(n.a) || FewGrows(nA.a) || FewGrows(nB.a)))
    {
        // (Grass, leaves, and the ground between them: by either of the two, or both, that grow or are ground as well and lie about as far off. Never by a block.)
        float far = FewFar(depth), about = LL_FEW_NEAR + LL_FEW_NEARER * far;
        bool byA = dA > 0.0 && nA.a > 0.15 && abs(FewFar(dA) - far) < about, byB = dB > 0.0 && nB.a > 0.15 && abs(FewFar(dB) - far) < about;
        [branch] if (!byA || !byB)
            return byA ? 1 : byB ? 2 : 3;
        // (In the open all blades have the same share of the sky's light, however they are turned. By a wall or in a hollow they have not: there a blade that is turned another way than both, or
        // stands where the two say different things, goes by one that faces just as it does, or asks.)
        nA.xy = (nA.xy - n.xy) * 4.0;
        nB.xy = (nB.xy - n.xy) * 4.0;
        float turnA = dot(nA.xy, nA.xy), turnB = dot(nB.xy, nB.xy), least = min(turnA, turnB);
        float3 sA, sB, m;
        float r;
        LLFewOpen(Few.Load(int3(a.xy >> 1, 0)), sA, m, r);
        LLFewOpen(Few.Load(int3(b.xy >> 1, 0)), sB, m, r);
        float lA = LLLum(sA), lB = LLLum(sB);
        [branch] if (abs(lA - lB) > LL_FEW_APART * max(lA, lB) + 0.002 || (min(lA, lB) < LL_FEW_SHADED && least > LL_FEW_TURN * LL_FEW_TURN))
            return least < 0.01 ? (turnA < turnB ? 1 : 2) : 3;
        return max(turnA, turnB) < LL_FEW_TURN * LL_FEW_TURN ? 0 : turnA * 4.0 < turnB ? 1 : turnB * 4.0 < turnA ? 2 : 0;
    }

    return FewBetween(at, odd, depth, dA, dB, n.xy, nA.xy, nB.xy) ? 0 : 3;
}

[numthreads(8, 8, 1)]
void main(uint3 i : SV_DispatchThreadID, uint3 g : SV_GroupID, uint3 t : SV_GroupThreadID, uint one : SV_GroupIndex)
{
    if (one < 2)
        low[one] = high[one] = 0;
    GroupMemoryBarrierWithGroupSync();
    int2 at = (int2)i.xy, odd = LLFewPair(at);
    [branch] if (any(odd) && all(at < (int2)fewSize))
    {
        float depth = FewDepth.Load(int3(at, 0));
        [branch] if (depth > 0.0)
        {
            uint way = FewWay(at, odd, depth), bit = (t.y & 3) * 8 + t.x, had;
            [branch] if (way & 1)
                InterlockedOr(low[t.y >> 2], 1u << bit, had);
            [branch] if (way & 2)
                InterlockedOr(high[t.y >> 2], 1u << bit, had);
        }
    }

    GroupMemoryBarrierWithGroupSync();
    [branch] if (one < 2)
    {
        uint left = low[one] & high[one], many = countbits(left), from = 0, room;
        uint4 ways = uint4(low[one], high[one], 0, 0);
        [branch] if (many != 0)
        {
            Count.InterlockedAdd(0, many, from);
            Own.GetDimensions(room);
            // (No room for the tile's: they go by the two beside them for the few frames until every pixel asks for itself again, LightFew.Crowded.)
            [branch] if ((from + many) * 8 > room)
            {
                ways.x &= ~left;
                ways.y &= ~left;
                left = 0;
            }

            ways.z = from;
        }

        Ways[uint2(g.x, g.y * 2 + one)] = ways;
        [loop] while (left != 0)
        {
            uint k = firstbitlow(left);
            left &= left - 1;
            Own.Store(from * 8, (g.x * 8 + (k & 7)) | (g.y * 8 + one * 4 + (k >> 3)) << 16);
            from++;
        }
    }
}
#endif

#if LL_FEW_PART == 3
RWByteAddressBuffer Own : register(u0);
ByteAddressBuffer Count : register(t3);
[numthreads(128, 1, 1)]
void main(uint3 i : SV_DispatchThreadID)
{
    uint room;
    Own.GetDimensions(room);
    // (Where the room ran out a tile's places at its end may never have been written: what stands there from a frame before is a pixel all the same.)
    if (i.x >= min(Count.Load(0), room / 8))
        return;
    uint v = Own.Load(i.x * 8);
    int2 at = min(int2(v & 0xffff, v >> 16), (int2)fewSize - 1);
    Own.Store2(i.x * 8, FewAsk(at, FewDepth.Load(int3(at, 0))));
}
#endif

#if LL_FEW_PART == 4
// How many groups the list comes to.
ByteAddressBuffer Count : register(t3);
ByteAddressBuffer Own : register(t2);
RWByteAddressBuffer Groups : register(u0);
[numthreads(1, 1, 1)]
void main()
{
    uint room;
    Own.GetDimensions(room);
    Groups.Store3(0, uint3((min(Count.Load(0), room / 8) + 127) / 128, 1, 1));
}
#endif
