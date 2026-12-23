// How high the 3D snow stands, for the sky's shaders (put into their text between #ifdef SNOW_STANDS and #endif, and only drawn with while there is any: SnowDeepStands.cs). The picture is Snow3dStands.hlsl's.
cbuffer SnowStandsNow : register(b3)
{
    float4 st_east, st_north, st_up;    // the snow's axes in the world; st_east.w: how far from the camera there is any, metres each way
    float4 st_low[3];                   // each square: xy = where it begins, metres from the camera along those axes; z = one over its width
};
Texture2DArray<float4> SnowStandsAt : register(t61);

float4 SnowStandsIn(float2 d, int k) { return SnowStandsAt.SampleLevel(Smooth, float3((d - st_low[k].xy) * st_low[k].z, k), 0); }

// How high a place (from the camera, along the world's axes) is over the snow. `share`: how much of that is to be gone by, 0 to 1 (the rest is for whatever height the asker has by itself); `wake`: how high over the
// snow the wind goes there that has come over a crest; `gain`: how much stronger it is.
float SnowStandsOver(float3 q, out float share, out float wake, out float gain)
{
    share = wake = gain = 0.0;
    float3 d = float3(dot(q, st_east.xyz), dot(q, st_north.xyz), dot(q, st_up.xyz));
    float away = max(abs(d.x), abs(d.y));
    [branch] if (away >= st_east.w)
        return 0.0;
    int k = away < 14.8 ? 0 : away < 59.0 ? 1 : 2;
    float reach = k == 0 ? 14.8 : k == 1 ? 59.0 : 1e6;
    float4 m = SnowStandsIn(d.xy, k);
    float next = saturate((away / reach - 0.85) / 0.15);
    [branch] if (next > 0.0)
        m = lerp(m, SnowStandsIn(d.xy, k + 1), next);
    [branch] if (m.y < 0.004)
        return 0.0;
    m.xzw /= m.y;
    share = saturate(m.y);
    wake = m.z;
    gain = m.w;
    return d.z - m.x;
}
static float standsWake = 0.0, standsShare = 0.0;      // (of the place OverLayer was last asked for: Drift goes by them)
static bool standsNear = true;                         // (false while DriftWalk only looks where it is worth looking closer: by the survey alone, with more to spare)
static const float StandsLow = 9.0;                    // how thick the lowest streamers are, against the blown snow over them
