// 3D snow: how high it stands round the camera, as a small picture for the effects that are not the snow's own (SnowDeepStands.cs; read by SnowStands.hlsli). The blown snow asks for a height at some
// tens of places along each line of sight; here the sums for it are done once a frame, in three squares of 160 x 160 places round the camera, 12.5 cm, 50 cm and 2 m apart. Nothing is kept in it from one frame to the
// next, so it has the sheet's fading as it is in this frame.
//   x  how high the snow stands over the camera's own height, metres       y  the sheet's share (SnowStands), 0 to 1
//   z  how high over the snow the wind goes on that comes over a crest      w  how much stronger the wind is there than over level snow, as a share (added to the terrain's own gain)
// x, z and w are times y: so between a place that is known and one that is not the one that is known counts alone.
#define SNOW_TOP_READ 1
#include "SnowDeep.hlsli"
cbuffer StandsPart : register(b1)
{
    float4 n_wind;          // xy = the way the wind goes, along the frame's axes
    int4 n_low[3];          // xy = the first cell of each square
};
RWTexture2DArray<float4> StandsTo : register(u0);

static const float Skims[4] = { 0.5, 1.2, 2.4, 4.2 };

[numthreads(8, 8, 1)] void CSSnowStands(uint3 id : SV_DispatchThreadID)
{
    float t = 0.125 * exp2(2.0 * id.z), least = 3.0 + 2.0 * id.z, share = 0.0;
    float2 p = ((float2)(n_low[id.z].xy + (int2)id.xy) + 0.5) * t, w = n_wind.xy;
    float high = 0.0, wake = 0.0, gain = 0.0;
    [branch] if (SnowUp(p) > 0.0)
        high = SnowStands(p, least, share);
    // (From high up the sheet goes on further than this picture does: the effects are back on the survey before its edge.)
    if (id.z == 2)
    {
        float2 off = abs((float2)id.xy - 79.5);
        share *= saturate((78.0 - max(off.x, off.y)) * 0.1);
    }
    [branch] if (share > 0.002)
    {
        // Behind a crest the wind lets go of the snow and comes down on it again some way on: a line that falls one in five from every crest upwind, over how the ground itself falls (a hillside is no crest).
        float falls = max((SnowTopHere(p - 6.0 * w, least) - SnowTopHere(p + 6.0 * w, least)) / 12.0, 0.0);
        float before = 0.0;
        [unroll] for (int k = 0; k < 4; k++)
        {
            float over = SnowTopHere(p - w * Skims[k], least) - high;
            if (k == 1) before = over;
            // (Steeper than snow lies: the edge of ground that is not known.)
            if (over < 1.6 * Skims[k] + 0.3) wake = max(wake, over - Skims[k] * (0.2 + falls));
        }
        wake = min(wake, 1.0);
        // Faster over what stands out of the snow round about, slower in what lies lower: a drift's crest, its foot, a trodden hollow.
        // (Where there is no ground the heights are far under everything: no crest.)
        float after = max(SnowTopHere(p + Skims[1] * w, least) - high, -2.0), stands = -0.5 * (max(before, -2.0) + after);
        gain = clamp(1.2 * stands, -0.35, 0.3);
    }
    StandsTo[id] = float4(high - s_eye.z, 1.0, wake, gain) * share;
}
