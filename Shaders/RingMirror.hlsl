// The small copy of the finished picture that rained-on puddles mirror far off (RingMirror.cs; read in SurfaceSky.hlsli, WS_ShownSpread). Rings too fine to be seen draw what is
// mirrored out up and down, and by a lot: a few readings of the sharp picture so far apart miss a bright window or hit it, by the pixel. So the picture is kept a quarter as wide, and
// six times over, one below the other, each half as tall as the one before (4 rows of the screen to a row of the first, 128 to a row of the last): what lies between two readings has
// been added up already. Not made narrower from one to the next, so posts and railings stay as wide as they are.
//
//   CSRingCopy    makes all six in one go, 16 by 128 pixels of the screen to a group.
//   CSRingSeek    how many of the places looked at, every 16 pixels, are water that rain falls on: the copy is made only while there are some (RingMirror.Wanted).

cbuffer RingMirror : register(b0)
{
    float4 ringSize;        // xy: one over the picture's width and height; z: rows of the first; w: places looked at for a row of them (CSRingSeek)
};
Texture2D<float4> RingFrom : register(t0);      // the finished picture; for CSRingSeek the game's GBuffer2, y: gloss
SamplerState RingSmooth : register(s0);
RWTexture2D<float3> RingInto : register(u0);
RWByteAddressBuffer RingFound : register(u1);

#define RING_ROWS 32
groupshared float3 ringRows[4 * RING_ROWS];

[numthreads(4, RING_ROWS, 1)]
void CSRingCopy(uint3 id : SV_DispatchThreadID, uint3 own : SV_GroupThreadID, uint3 group : SV_GroupID)
{
    // (Four smooth readings are the sixteen pixels.)
    float3 sum = 0.0;
    [unroll] for (int n = 0; n < 4; n++)
        sum += min(max(RingFrom.SampleLevel(RingSmooth, (id.xy * 4.0 + 1.0 + 2.0 * float2(n & 1, n >> 1)) * ringSize.xy, 0).rgb, 0.0), 1e4);
    sum *= 0.25;
    RingInto[id.xy] = sum;
    ringRows[own.y * 4 + own.x] = sum;

    uint from = (uint)ringSize.z, tall = RING_ROWS / 2;
    [unroll] for (uint step = 1; step < RING_ROWS; step *= 2)
    {
        GroupMemoryBarrierWithGroupSync();
        if (own.y % (step * 2) == 0)
        {
            float3 two = (ringRows[own.y * 4 + own.x] + ringRows[(own.y + step) * 4 + own.x]) * 0.5;
            ringRows[own.y * 4 + own.x] = two;
            RingInto[uint2(id.x, from + group.y * tall + own.y / (step * 2))] = two;
        }
        from += (uint)ringSize.z / (step * 2);
        tall /= 2;
    }
}

[numthreads(8, 8, 1)]
void CSRingSeek(uint3 id : SV_DispatchThreadID)
{
    // (The gloss of water in the rain, as WS_ShownSpread knows it. Out of the picture: nought.)
    float gloss = RingFrom.Load(int3(id.xy * 16 + 8, 0)).y;
    if (gloss > 0.9450 && gloss < 0.9590)
        RingFound.InterlockedAdd(0, 1);
}
