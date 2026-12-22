// The opaque pass needs the sun before any exposure or tint at the camera.
// Share the sky's table. A missing buffer leaves the game's existing sunlight intact.
cbuffer WS_SurfaceLight : register(b13)
{
    float4 wsWorldCentre; // planet centre relative to this eye, low radius
    float4 wsWorldSun;    // direction, air depth
    float4 wsWorldTab;
    float4 wsWorldTune;   // the record's two raises, twilight length, negative terrain reference radius (positive in legacy frames)
    float4 wsWorldRaw;    // game light before camera tint, share of planet weather
    float4 wsGives;       // white in full sun, cloud brightness
    float4 wsVolUp, wsVolEast, wsVolNorth;
    float4 wsWeather;     // radius at slab floor, fade depth, log scale, cloud picture available
    float4 wsGrey;        // cloud desaturation, brightness under cloud, air brightness, how strong light off the ground is, less 1 (Bounce light)
    float4 wsFlashAt[2], wsFlashHue[2];     // (w of the colours: how strong the colours of soft light are, less 1 (Shade colour), and how dark corners are, less 1 (Corner shade))
};
Texture2D<float4> WS_CloudLets : register(t121);
Texture2DArray<float4> WS_SunTable : register(t120);
SamplerState WS_SunClamp : register(s13);

#include "TerrainHeight.hlsli"

float3 WS_SurfacePoint(float3 position, bool terrain)
{
    float3 rel = position - wsWorldCentre.xyz;
    // Only planet vertices move. Use the same inverse as the snow line.
    float radius = -wsWorldTune.w;
    [branch] if (terrain && radius > 0.0 && dot(position, position) > 30000.0 * 30000.0)
        rel *= (radius + WS_Relief(position, rel, radius)) / max(length(rel), 1.0);
    return rel;
}

// The directional and ambient calls shade the same point. Invert the game's
// distant terrain flattening once, even when the ambient call runs first.
static bool wsPointAsked = false;
static float3 wsRelative = 0.0;
static float3 wsTint = 1.0;
static uint wsSlices = 0;

void WS_AskPoint(float3 position, bool terrain)
{
    if (wsPointAsked)
        return;
    wsPointAsked = true;
    [branch] if (wsWorldRaw.w <= 0.0 || wsWorldCentre.w <= 0.0 || wsWorldSun.w <= 0.0)
        return;

    // Another pass can clear the table without clearing our constants.
    uint wide, tall, layers;
    WS_SunTable.GetDimensions(wide, tall, layers);
    [branch] if (wide != (uint)wsWorldTab.x || tall != (uint)wsWorldTab.y || layers == 0)
        return;

    wsSlices = layers;
    wsRelative = WS_SurfacePoint(position, terrain);
    wsTint = WS_RecordSun(wsRelative, wsWorldSun.xyz, float2(wsWorldSun.w, wsWorldCentre.w),
        wsWorldTab, wsWorldTune.xy, wsWorldTune.z, WS_SunTable, WS_SunClamp);
}

float3 WS_SurfaceSun(float3 position, float3 fallback, bool terrain)
{
    WS_AskPoint(position, terrain);
    return wsSlices > 0 ? wsWorldRaw.rgb * lerp(1.0, wsTint, wsWorldRaw.w) : fallback;
}

// Project the site into the existing PSLets picture, as VolPlace and LetsDown
// do for the air. The border loses its influence before the last valid texel.
float3 WS_Cover(float3 up, float radius)
{
    const float3 clear = float3(1.0, 0.0, 1.0);
    [branch] if (wsWeather.w < 0.5 || wsVolNorth.w < 0.5)
        return clear;
    uint width, height;
    WS_CloudLets.GetDimensions(width, height);
    [branch] if (width == 0 || height != width || wsVolUp.w <= 0.0 || wsVolEast.w <= 0.0)
        return clear;

    float2 flat = float2(dot(up, wsVolEast.xyz), dot(up, wsVolNorth.xyz));
    float sine = length(flat);
    float along = atan2(sine, dot(up, wsVolUp.xyz)) * wsWeather.x;
    float rho = wsWeather.z > 0.0 ? log(1.0 + along / wsVolEast.w) * wsWeather.z
        : along / (along + wsVolEast.w) * (1.0 + wsVolEast.w / wsVolUp.w);
    [branch] if (rho >= 1.0)
        return clear;
    float2 uv = 0.5 + 0.48 * rho * flat / max(sine, 1e-6);
    float4 lets = WS_CloudLets.SampleLevel(WS_SunClamp, uv, 0);
    float below = WS_CloudBelow(radius - wsWeather.x, lets.a, wsWeather.y);
    return lerp(clear, lets.rgb, below * (1.0 - smoothstep(0.95, 1.0, rho)));
}

// Sky and ground irradiance at the surface, before the two lighting paths'
// separate strength settings. The probe still provides reflections and rooms.
// Normal alpha is 0 for ordinary objects, 1/3 for foliage, 1 for terrain.
// Leaves sample the same irradiance as their slope at their own elevation.
bool WS_LocalSky(float3 position, float kind, out float3 up, out float3 sky, out float3 groundLight, out float day)
{
    up = sky = groundLight = 0.0;
    day = 1.0;
    [branch] if (kind < 0.15 || wsWeather.x <= 0.0 || wsWeather.w < 0.0)
        return false;
    WS_AskPoint(position, kind > 0.5);
    [branch] if (wsSlices < 4)
        return false;

    float radius = length(wsRelative);
    up = wsRelative / max(radius, 1.0);
    float2 at = WS_RecordAtSun(wsRelative, wsWorldSun.xyz, float2(wsWorldSun.w, wsWorldCentre.w), wsWorldTab);
    sky = WS_RecordRead(at, 2, wsWorldTab, wsWorldTune.xy, WS_SunTable, WS_SunClamp);
    groundLight = WS_RecordRead(at, 3, wsWorldTab, wsWorldTune.xy, WS_SunTable, WS_SunClamp);
    const float3 luma = float3(0.2126, 0.7152, 0.0722);
    day = dot(sky, luma);

    // Same cloud transmission, scattered sunlight and overcast tint as
    // RecUnder. Moon and star light are added separately by WS_NightLight.
    float3 lets = WS_Cover(up, radius);
    [branch] if (lets.r < 1.0 || lets.b < 1.0 || lets.g > 0.0)
    {
        float high = max(at.y, 0.0);
        float3 sunOn = wsTint * high;
        float covered = saturate(1.0 - (lets.b * (0.2 + high) + lets.r * 0.2) / (0.4 + high));
        float3 tint = lerp(1.0, sky / max(day, 1e-9), 0.35 * (1.0 - smoothstep(0.0, 0.35, at.y)));
        float white = wsGrey.x * covered;
        float3 under = sunOn * lets.g + sky * lets.r;
        under = lerp(under, dot(under, luma) * tint, white) * lerp(1.0, wsGrey.y, covered);
        groundLight *= (under + sunOn * lets.b) / max(sky + sunOn, 1e-9);
        groundLight = lerp(groundLight, dot(groundLight, luma) * tint, 0.5 * white);
        sky = under;
    }
    sky *= wsGives.rgb * wsGrey.z;
    groundLight *= wsGives.rgb * wsGrey.z * max(1.0 + wsGrey.w, 0.0);
    return true;
}

// Match the directional and diffuse terms in PSGather, measuring both
// strikes from the receiving surface. Lightning has its own brightness.
float3 WS_LocalFlash(float3 position, float3 facing)
{
    float3 light = 0.0;
    [unroll] for (int i = 0; i < 2; i++)
    {
        [branch] if (wsFlashAt[i].w > 0.0)
        {
            float3 to = wsFlashAt[i].xyz - position;
            float far2 = max(dot(to, to), 1.0);
            light += wsFlashHue[i].rgb * (wsFlashAt[i].w * (0.75 * max(dot(facing, to * rsqrt(far2)), 0.0) + 0.25) / (1.0 + far2 / 6250000.0));
        }
    }
    return light * (0.5 * max(wsGives.r, max(wsGives.g, wsGives.b)) * wsGives.w);
}
