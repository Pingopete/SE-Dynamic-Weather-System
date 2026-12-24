// How high the 3D snow stands, for the sky's shaders (put into their text between #ifdef SNOW_STANDS and #endif, and only drawn with while there is any: SnowDeepStands.cs). The picture is Snow3dStands.hlsl's.
cbuffer SnowStandsNow : register(b3)
{
    float4 st_east, st_north, st_up;    // the snow's axes in the world; st_east.w: how far from the camera there is any, metres each way
    float4 st_low[3];                   // each square: xy = where it begins, metres from the camera along those axes; z = one over its width
};
Texture2DArray<float4> SnowStandsAt : register(t61);

static float standsDice = 0.0;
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
    // (From one square to the next by the walk's own dice: one look is enough, and there is no line between them.)
    away *= 1.0 + 0.17 * standsDice;
    float4 m = SnowStandsIn(d.xy, away < 11.0 ? 0 : away < 44.5 ? 1 : 2);
    [branch] if (m.y < 0.004)
        return 0.0;
    m.xzw /= m.y;
    share = saturate(m.y);
    wake = m.z;
    gain = m.w;
    return d.z - m.x;
}
static float standsWake = 0.0, standsShare = 0.0;      // (of the place OverLayer was last asked for: Drift goes by them)

// How high a place is over the layer by the survey alone (OverLayer without the snow's own height), for DriftWalk to look by where it is worth looking closer.
float SurveyOver(float3 q)
{
    float3 d = q - nearAt.xyz;
    float2 at = float2(dot(d, nearEast.xyz), dot(d, nearNorth.xyz)) / (2.0 * nearAt.w) + 0.5;
    float high = NearGround.SampleLevel(Smooth, float2(at.x, 0.5 * at.y), 0).x;
    float r = length(q - planet.xyz), over = farOff.y > 0.5 ? OverBase(q, r) - ((nearEast.w - planet.w) + high) : r - (nearEast.w + high);
    return any(at < 0.01) || any(at > 0.99) || high < -3000.0 ? 1e6 : over;
}
static float standsSpan = 0.0;                         // how far up or down the walk goes in the step it is taking, metres
static const float StandsLow = 16.0;                   // how thick the lowest streamers are, against the blown snow over them
