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

// How high a place is over the layer by the survey alone (OverLayer without the snow's own height), for DriftWalk to look by where it is worth looking closer.
float SurveyOver(float3 q)
{
    float3 d = q - nearAt.xyz;
    float2 at = float2(dot(d, nearEast.xyz), dot(d, nearNorth.xyz)) / (2.0 * nearAt.w) + 0.5;
    float high = NearGround.SampleLevel(Smooth, float2(at.x, 0.5 * at.y), 0).x;
    float r = length(q - planet.xyz), over = farOff.y > 0.5 ? OverBase(q, r) - ((nearEast.w - planet.w) + high) : r - (nearEast.w + high);
    return any(at < 0.01) || any(at > 0.99) || high < -3000.0 ? 1e6 : over;
}
static const float StandsLow = 9.0;                    // how thick the lowest streamers are, against the blown snow over them

// The gust at a place, by the very sums of WsGustAll. Its two larger sizes (cells of 128 and 32 m) hardly change from one look to the next: a walk that takes three or more close together asks for them at its two ends
// (standsLarge) and has what lies between from there. The noise is the dearest thing in the walk, and this pays for looking up the snow's height.
static float2 standsLarge = 0.0;
static bool standsJoined = false;
float2 StandsLargeOf(float3 p) { return float2(WsGustFast(p / 128.0, 32u), WsGustFast(p / 32.0, 128u)); }
float StandsGust(float3 p, float gain)
{
    float2 two = standsLarge;
    [branch] if (!standsJoined)
        two = StandsLargeOf(p);
    float signal = clamp((0.6 * two.x + 0.4 * two.y + 0.8 * max(gain, 0.0) * (two.y - two.x) - 0.5) * 3.0, -1.0, 1.0);
    [branch] if (gustSmall.w > 0.0)
    {
        wsPocket = WsGustPocket(p - herePos.xyz + gusty.xyz, gustSmall.xyz, gustAlong.xyz, gustUp.xyz);
        signal = WsGustRide(signal, wsPocket, gustSmall.w);
    }
    return signal;
}
