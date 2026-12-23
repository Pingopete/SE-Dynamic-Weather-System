// ---- Weather Surfaces: the light of the sky, for the lighting shader ----
#if defined(ENVAMBIENT_H__) && !defined(WS_SKYLIGHT_H__)
#define WS_SKYLIGHT_H__

Texture2D<float4> WS_SkyLight : register(t110);

float4 WS_SkyLightCell(int2 c)
{
    return WS_SkyLight.Load(int3((c.x % 8 + 8) % 8, clamp(c.y, 0, 3), 0));
}

// A face parallel to the world Y axis has no longitude. Guard atan2(0, 0)
// before sampling either the diffuse or the reflection map.
float2 WS_SkyCoord(float3 way, float2 size)
{
    float lon = atan2(way.z, abs(way.x) + abs(way.z) < 1e-5 ? 1.0 : way.x);
    float lat = asin(clamp(way.y, -1.0, 1.0));
    return float2(lon / 6.2831853 + 0.5, 0.5 - lat / 3.1415927) * size - 0.5;
}

float4 WS_SkyLightAt(float3 facing)
{
    float2 p = WS_SkyCoord(facing, float2(8.0, 4.0));
    int2 c = (int2)floor(p);
    float2 f = p - floor(p);
    return lerp(lerp(WS_SkyLightCell(c), WS_SkyLightCell(c + int2(1, 0)), f.x), lerp(WS_SkyLightCell(c + int2(0, 1)), WS_SkyLightCell(c + int2(1, 1)), f.x), f.y);
}

// (How much of the sky's light is used at all, set in the plugin: carried in the picture's fifth row.)
float WS_SkySeenScale()
{
    return WS_SkyLight.Load(int3(1, 4, 0)).w;
}

// PSGather stores log2 skylight on level ground at 16 sun elevations, from -24 to 51 degrees.
float WS_LogLevel(float sunUp)
{
    float at = clamp((asin(clamp(sunUp, -1.0, 1.0)) * 57.29578 + 24.0) / 5.0, 0.0, 15.0);
    int n = min((int)at, 14);
    float a = WS_SkyLight.Load(int3(4 + n / 4, 4, 0))[n % 4], b = WS_SkyLight.Load(int3(4 + (n + 1) / 4, 4, 0))[(n + 1) % 4];
    return lerp(a, b, at - n);
}

// One daylight ratio for diffuse light, indoor shade and reflections. Keep the
// absolute level from the same sample to weigh the moons against the local sky.
float WS_Daylight(float3 position, out float3 up, out float day)
{
    float4 planet = WS_SkyLight.Load(int3(0, 4, 0));
    up = 0.0;
    day = 1.0;
    if (planet.w <= 1.0)
        return 1.0;

    float3 sunWay = WS_SkyLight.Load(int3(1, 4, 0)).xyz;
    up = normalize(position - planet.xyz);
    float2 sine = float2(dot(up, sunWay), dot(normalize(-planet.xyz), sunWay));
    float reference = WS_SkyLight.Load(int3(7, 4, 0)).w;
    float2 lit;
    [branch] if (reference != 0.0)
    {
        float2 levels = float2(WS_LogLevel(sine.x), WS_LogLevel(sine.y));
        day = exp2(levels.x);
        lit = exp2(levels - reference);
    }
    else
        lit = smoothstep(-0.14, 0.22, sine);

    return min((lit.x + 0.02) / (lit.y + 0.02), 3.0);
}

// Snow set brighter than white (the plugin's setting for how bright snow on the ground is, past what its colour can
// give): by so many times, for whatever is white, or as near white as makes no difference, and has no colour. The
// ground shader has already made the snow that; this is the rest of what was asked for. (Carried in the picture's fifth row.)
float WS_SnowBoost(float3 albedo)
{
    float more = WS_SkyLight.Load(int3(3, 4, 0)).y;
    if (more <= 1.001)
        return 1.0;
    float pale = dot(albedo, float3(0.3, 0.5, 0.2)), most = max(albedo.r, max(albedo.g, albedo.b)), least = min(albedo.r, min(albedo.g, albedo.b));
    return lerp(1.0, more, smoothstep(0.86, 0.97, pale) * saturate(1.0 - (most - least) / max(most, 0.01) * 6.0));
}

// How much of the light of a planet or a moon at night gets to a pixel (MoonShadow.cs): all of it where there is no picture to ask.
Texture2D<float> WS_MoonShade : register(t119);

float WS_MoonReachesAt(float3 position)
{
    uint w, h;
    WS_MoonShade.GetDimensions(w, h);
    if (w == 0)
        return 1.0;
    float4 clip = mul(float4(position, 1.0), frame_.Environment.view_projection_matrix);
    if (clip.w <= 1e-4)
        return 1.0;
    float2 at = saturate(clip.xy / clip.w * float2(0.5, -0.5) + 0.5) * float2(w - 1, h - 1);
    return WS_MoonShade.Load(int3(at + 0.5, 0));
}

// The light of the night on a surface that faces `N` (the eighth row of the same picture, worked out in Sky.PSGather, where it is said what is in it): the
// stars from all over the sky, and up to three planets and moons, each from where it stands, soft by how wide it is, and under the edge of the ground gone. The first
// is the strongest; `shadow`: how much of its light gets here, past hills and blocks (1: all).
float3 WS_NightLight(float3 N, float3 up, float day, float shadow)
{
    uint w, h;
    WS_SkyLight.GetDimensions(w, h);
    if (h < 8)
        return 0.0;
    float4 star = WS_SkyLight.Load(int3(0, 7, 0)), white = WS_SkyLight.Load(int3(1, 7, 0));
    bool bare = star.w >= 0.0;
    day = bare ? star.w : day;
    float3 sum = star.rgb * (0.65 + 0.35 * dot(N, up));
    int count = min((int)(white.w + 0.5), 3);
    [loop] for (int k = 0; k < count; k++)
    {
        float4 at = WS_SkyLight.Load(int3(2 + k * 2, 7, 0)), lit = WS_SkyLight.Load(int3(3 + k * 2, 7, 0));
        float c = dot(N, at.xyz), faces = c >= at.w ? c : c <= -at.w ? 0.0 : (c + at.w) * (c + at.w) / (4.0 * at.w);
        float there = bare ? 1.0 : smoothstep(0.0, 1.0, 0.5 + 0.5 * dot(up, at.xyz) / max(at.w, 0.01));
        float bright = max(dot(lit.rgb, float3(0.2126, 0.7152, 0.0722)), 1e-9);
        sum += lit.rgb * (faces * there * max(lit.w, 1.0 / (1.0 + day / (8.0 * bright))) * (k == 0 ? shadow : 1.0));
    }

    return sum * white.rgb;
}

#include "WorldSun.hlsli"
#include "SurfaceSun.hlsli"
#if !defined(WS_PLANET_TERRAIN)
#define WS_SURFACE_KIND 0.0
#elif !defined(MS_SAMPLE_COUNT)
#define WS_SURFACE_KIND (Gbuffer1[uint2(vertex.position.xy)].a)
#elif defined(PIXEL_FREQ_PASS)
#define WS_SURFACE_KIND (Gbuffer1.Load(uint2(vertex.position.xy), 0).a)
#else
#define WS_SURFACE_KIND (Gbuffer1.Load(uint2(vertex.position.xy), sample_index).a)
#endif
#define WS_TERRAIN (WS_SURFACE_KIND > 0.5)

#include "LightRead.hlsli"

// Both ambient calls in LightDir concern the same surface. Either can be the first
// (or only) call in a variant. Sample the sky and the optional indoor lattice once.
static bool wsAsked = false;
static LLLight wsLattice = (LLLight)0;
static float4 wsSky = 0.0;
static float wsShare = 1.0;
static float wsMoon = 1.0;
static float3 wsNight = 0.0;

static bool wsLocal = false;
static float3 wsZenith = 0.0, wsLower = 0.0, wsUp = 0.0;
static float3 wsFlash = 0.0;

float3 WS_FacingSky(float3 normal)
{
    return lerp(wsLower, wsZenith, saturate(0.5 + 0.5 * dot(wsUp, normal)));
}

void WS_AskSky(float3 position, float3 normal, float3 view, float kind)
{
    if (wsAsked)
        return;

    wsAsked = true;
    // LightDir also asks for the direct beam on every opaque pixel.
    WS_AskPoint(position, kind > 0.5);
    // The probe's alpha is uniform. Keep its controls and night sources,
    // but never copy the colour of a cloud above the eye onto a mountain.
    wsSky.a = WS_SkyLight.Load(int3(0, 0, 0)).a;
    [branch] if (wsSky.a > 0.5)
    {
        // The moon shadow is a screen image. Project the drawn point.
        wsMoon = WS_MoonReachesAt(position);
        float day;
        wsLocal = WS_LocalSky(position, kind, wsUp, wsZenith, wsLower, day);
        [branch] if (wsLocal)
        {
            position = wsWorldCentre.xyz + wsRelative;
            wsFlash = WS_LocalFlash(position, normal);
            wsSky.rgb = WS_FacingSky(normal) * WS_SkySeenScale() + wsFlash;
        }
        else
        {
            wsSky.rgb = WS_SkyLightAt(normal).rgb;
            wsShare = WS_Daylight(position, wsUp, day);
        }
        wsNight = WS_NightLight(normal, wsUp, day, wsMoon);
    }

    [branch] if (llHead.x > 0.5 && (wsSky.a > 0.5 || llMore.w > 0.5))
        wsLattice = LLAsk(position, normal, reflect(-view, normal));
}

float WS_CornerLeft(float occluded)
{
    float left = max(saturate(1.0 - (1.0 - occluded) * frame_.Light.aoIndirectLight), 0.02), k = wsFlashHue[1].w;
    // ("Corner shade", less 1. In rooms and by walls the lattice finds the shade of corners and the game's is left out: there it can only be made more.)
    [branch] if (k != 0.0)
        return (k < 0.0 ? lerp(pow(left, 1.0 + k), 1.0, wsLattice.room) : lerp(left, 1.0, wsLattice.room) * pow(left, k)) / left;
    return lerp(left, 1.0, wsLattice.room) / left;
}

float3 WS_AmbientDiffuse(float3 albedo, float3 normal, float farFactor, float3 position, float3 view, float occluded, float kind)
{
    WS_AskSky(position, normal, view, kind);
    // The sky mix is uniform across the screen. At full replacement the
    // old environment probes have exactly zero weight, even on wet glass.
    float3 all = 0.0;
    [branch] if (wsSky.a <= 0.5 || wsSky.a > 1.001)
        all = AmbientDiffuse(normal, farFactor);
    if (wsSky.a > 0.5)
        all = (wsSky.a > 1.001 ? min(all, 1000.0) * (wsSky.a - 1.0) : 0.0)
            + (max(wsSky.rgb, 0.0) * wsShare + wsNight) / max(frame_.Light.ambientDiffuseFactor, 1e-3);

    [branch] if (llHead.x > 0.5 && (wsSky.a > 0.5 || llMore.w > 0.5))
    {
        // (Shade from the sky: as much of the shade the lattices find as is asked for, the rest the open sky's light for a surface facing so.)
        // On terrain and foliage the lattice supplies visibility. Its absolute irradiance
        // includes the camera's sky and strike discs, already replaced above.
        float3 falls;
        [branch] if (wsLocal)
            falls = (WS_FacingSky(normal) + wsFlash) * (lerp(1.0, wsLattice.open, saturate(llBeam.w)) * llMore.x);
        else
            falls = lerp(wsLattice.unobstructed, wsLattice.falls, saturate(llBeam.w)) * (wsShare * llMore.x);
        // (The night's own light, stars and planets and moons, is kept apart from the sky the lattice was told of, and comes in here by how open the place is;
        // the first of the bodies keeps its own shadow. With no air the lattice has them itself.)
        if (llMore.w < 0.5)
            falls += wsNight * wsLattice.open;
        falls = max(falls, llHead.z * wsLattice.room) * WS_CornerLeft(occluded);
        all = lerp(all, falls / max(frame_.Light.ambientDiffuseFactor, 1e-3), llHead.y);
    }
    else if (wsFlashHue[1].w != 0.0)
        all *= WS_CornerLeft(occluded);

    [branch] if (wsFlashHue[0].w != 0.0)        // ("Shade colour", less 1)
        all = max(all + (all - LLLum(all)) * wsFlashHue[0].w, 0.0);
    return albedo * all * WS_SnowBoost(albedo);
}

#define AmbientDiffuse(albedo, normal, farFactor) WS_AmbientDiffuse(albedo, normal, farFactor, input.position, input.V, input.ao, WS_SURFACE_KIND)
// (And the sun's own light on it likewise. The game's corner darkening is taken off it again where the light from all round is ours: a corner is dark
// because it sees little of the sky, and the sun either reaches it or does not.)
float3 WS_Direct(float3 lit, float occluded)
{
    float corner = llHead.x > 0.5 ? lerp(1.0, 1.0 / max(saturate(1.0 - (1.0 - occluded) * frame_.Light.aoDirLight), 0.02), llHead.y) : 1.0;
    float sunOn = WS_SkyLight.Load(int3(3, 4, 0)).z;
    return lit * (corner * (sunOn > 0.5 ? sunOn - 1.0 : 1.0));     // (and as strong as Sun on the world says)
}

#define MainDirectionalLight(surface) WS_Direct(CalculateLight((surface), -frame_.Light.directionalLightVec, WS_SurfaceSun((surface).position, frame_.Light.directionalLightColor, WS_TERRAIN), frame_.Light.directionalLightSpecularColor, frame_.Light.directionalLightGlossFactor, frame_.Light.directionalLightDiffuseFactor * WS_SnowBoost((surface).albedo), frame_.Light.directionalLightSpecularFactor), (surface).ao)

// And what a glossy surface mirrors. The game mirrors a blurred picture of its own background, which has none of this sky in it.
// So a surface is given the sky as it is drawn, in the direction it mirrors: sharp in still water and polished metal, more and
// more blurred the rougher the surface, until it is the same even light as above. (Sky and cloud and the lit ground only: not ships or hills.)
Texture2D<float4> WS_SkySeen : register(t111);

// Alpha separates the sky and the planets in the one probe. Weight each
// texel before interpolation so a bright crescent keeps its own contribution.
float3 WS_SkySeenCell(int2 c, bool bodies)
{
    float4 k = WS_SkySeen.Load(int3((c.x % 128 + 128) % 128, clamp(c.y, 0, 63), 0));
    return k.rgb * (bodies ? 1.0 - k.a : k.a);
}

float3 WS_SkySeenAt(float3 way, bool bodies)
{
    float2 p = WS_SkyCoord(way, float2(128.0, 64.0));
    int2 c = (int2)floor(p);
    float2 f = p - floor(p);
    return lerp(lerp(WS_SkySeenCell(c, bodies), WS_SkySeenCell(c + int2(1, 0), bodies), f.x),
                lerp(WS_SkySeenCell(c + int2(0, 1), bodies), WS_SkySeenCell(c + int2(1, 1), bodies), f.x), f.y);
}

// Last frame's finished picture, at its full size. What a glossy surface mirrors lies in some direction; if that
// direction is on the screen, the picture already holds it, drawn in full: the sky and its clouds, far hills. So it is
// looked up there, and a puddle shows the clouds as sharply as the sky itself does. (As if all of it were far off, which
// sky and hills are. Towards the edge of the screen it gives way to the coarse picture of the whole sky above.)
Texture2D<float4> WS_SkyShown : register(t112);
Texture2D<float4> WS_SkyShownSmall : register(t109);    // the same a quarter as wide, six times over, each half as tall as the one before (RingMirror.hlsl)

// That picture is one or two frames old, and the head may have turned since. So a direction is looked up where it lay in THAT picture, by the very numbers it was drawn with
// (Mirror.cs). By this frame's numbers, as it was, all that is mirrored slid over the water by as far as the head turned from one frame to the next (more than a hundred pixels at 4K
// in a quick turn), and sprang back when the head stood still.
cbuffer WS_ShownFrom : register(b7)
{
    float4 wsShownX, wsShownY, wsShownW;    // xyz: from a direction to its place in that picture, and what to divide by; w of the first: 1 when there is anything here;
                                            // w of the second: how much rain breaks the water up, 0 to 1 (Ripples.cs); w of the third: how high a pixel is at a metre off
    float4 wsShownSmall;                    // how the small copy lies: x: how much of its width is used, under 0 when it is there (else the big picture is in its place, and level nought is all of it);
                                            // y: rows of the first level that are used, z: and that there are; w: one over the rows of all of them
};

// Where a direction lies in that picture: xy, to be divided by z.
float3 WS_ShownPlace(float3 way)
{
    float4 clip = mul(float4(way, 0.0), frame_.Environment.view_projection_matrix);
    return wsShownX.w > 0.5 ? float3(dot(wsShownX.xyz, way), dot(wsShownY.xyz, way), dot(wsShownW.xyz, way)) : clip.xyw;
}

// What that picture holds in a direction, and how far it is to be gone by.
float4 WS_ShownAt(float3 way)
{
    float3 clip = WS_ShownPlace(way);
    float4 seen = 0.0;
    if (clip.z > 1e-4)
    {
        float2 at = clip.xy / clip.z * float2(0.5, -0.5) + 0.5;
        float2 rim = min(at, 1.0 - at);
        float on = saturate(min(rim.x, rim.y) * 10.0);
        if (on > 0.0)
            seen = float4(min(max(WS_SkyShown.SampleLevel(DefaultSampler, at, 0).rgb, 0.0), 1e4), on);
    }
    return seen;
}

// The small copy in a direction's place in the picture, `level` 0 to 5: a row of it stands for 4 to 128 of the screen's.
float3 WS_ShownSmallAt(float2 at, float level)
{
    float less = exp2(-level), rows = wsShownSmall.z * less;
    float row = clamp(at.y * wsShownSmall.y * less, 0.5, rows - 0.5) + 2.0 * (wsShownSmall.z - rows);
    return min(max(WS_SkyShownSmall.SampleLevel(DefaultSampler, float2(at.x * abs(wsShownSmall.x), row * wsShownSmall.w), 0).rgb, 0.0), 1e4);
}

// Rings of rain too fine for the picture to show (Ripples.hlsli) are not drawn, and what is mirrored is drawn out up and down instead, as it is in water that stirs: by how much.
// The gloss says that it rains on this water (WS_RIP_GLOSS); how much of the rings is lost goes by how much of the water a pixel covers.
float WS_ShownWide(float3 N, float3 V, float gloss, float3 position)
{
    float rained = saturate((0.9592 - gloss) / 0.0056) * saturate((gloss - 0.9445) / 0.0056) * wsShownY.w, wide = 0.0;
    [branch] if (rained > 0.01)
        wide = 0.13 * rained * smoothstep(0.006, 0.03, length(position) * wsShownW.w / max(dot(N, V), 0.03));
    return wide;
}

// And what is mirrored, drawn out by that much.
float4 WS_ShownSpread(float wide, float3 N, float3 V, float3 position)
{
    float3 lies = V - N * dot(N, V);
    lies /= max(length(lies), 1e-3);
    // (Where the few places looked at lie goes a little by the pixel, or the picture would stand in the water several times over.)
    float4 lands = mul(float4(position, 0.0), frame_.Environment.view_projection_matrix);
    float2 pixel = floor((lands.xy / max(lands.w, 1e-4) * 0.5 + 0.5) * frame_.Screen.resolution);
    float by = frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
    // (With the water's face leaned by k along "lies", what is mirrored lies the way a + k b + k k c. That is taken to its place in the picture once, not anew for each reading. They are
    // read from the small copy, from the level whose rows are about as tall as they lie apart: so nothing between two of them is missed, and a bright window far off is a smooth smear.
    // From the big picture it stood there as a pattern of dots, less so the more readings there were.)
    float nv = dot(N, V), lv = dot(lies, V);
    float3 a = WS_ShownPlace(2.0 * nv * N - V), b = WS_ShownPlace(2.0 * (nv * lies + lv * N)), c = WS_ShownPlace(2.0 * lv * lies - V), under = WS_ShownPlace(N);
    // (Leave the number of readings one that only the card knows: with a fixed one its compiler makes the whole lighting 0.07 ms dearer at 4K, on dry ground as well.)
    int reads = (int)clamp(4.0 + 60.0 * wide, 4.0, 8.0);
    float each = 1.0 / reads;
    float apart = abs(b.y - a.y / max(a.z, 1e-2) * b.z) / max(a.z, 1e-2) * wide * (1.5 * each) * wsShownSmall.y;
    float level = wsShownSmall.x < 0.0 ? clamp(floor(log2(max(apart, 1e-3)) + 0.5), 0.0, 5.0) : 0.0;
    float4 sum = 0.0;
    [loop] for (int n = 0; n < reads; n++)
    {
        float t = (n + by) * (2.0 * each) - 1.0, k = t * 1.5 * wide;
        // (What would lie under the water is turned up again.)
        float3 to = a + k * (b + k * c) - under * (2.0 * min(nv + k * (2.0 * lv - k * nv), 0.0));
        float2 at = to.xy / max(to.z, 1e-4) * float2(0.5, -0.5) + 0.5, rim = min(at, 1.0 - at);
        float on = to.z > 1e-4 ? saturate(min(rim.x, rim.y) * 10.0) : 0.0, much = on * (1.0 - t * t) * (1.5 * each);
        sum += float4(WS_ShownSmallAt(at, level) * much, much);
    }
    return float4(sum.rgb / max(sum.w, 1e-4), sum.w);
}

// Whether a grid stands the way a surface mirrors, by the maps of blocks of the grids near by (the same maps as keep
// the rain off: one cell to a block). Gone along a cell at a time for up to 24 cells, beginning a cell and a half out
// so that a surface does not find its own block. So where the finished picture cannot be used (what is mirrored is off
// the screen), a building still shows in a puddle as a dark shape against the sky, in blocks, and not as open sky.
Texture3D<float> WS_Rooms : register(t113);

float WS_GridInWay(float3 from, float3 facing, float3 way)
{
    uint rw, rh, rd;
    WS_Rooms.GetDimensions(rw, rh, rd);
    if (rw == 0)
        return 0.0;
    int count = min((int)(WS_SkyLight.Load(int3(3, 4, 0)).x + 0.5), 4);
    [loop] for (int e = 0; e < count; e++)
    {
        int k = e * 3;
        float4 r0 = WS_SkyLight.Load(int3(k % 8, 5 + k / 8, 0)), r1 = WS_SkyLight.Load(int3((k + 1) % 8, 5 + (k + 1) / 8, 0)), r2 = WS_SkyLight.Load(int3((k + 2) % 8, 5 + (k + 2) / 8, 0));
        float4 box = WS_SkyLight.Load(int3(4 + e, 6, 0));
        float3 cell = float3(dot(r0.xyz, from) + r0.w, dot(r1.xyz, from) + r1.w, dot(r2.xyz, from) + r2.w);
        // (Begun a little over half a cell out from the surface, the way it faces: a deck is the top of a row of blocks,
        // and a line setting out along it at a low angle, begun on the deck itself, ran along inside that row and found
        // block after block. Every puddle on a deck then mirrored a wall that was not there, and showed as nothing.)
        cell += float3(dot(r0.xyz, facing), dot(r1.xyz, facing), dot(r2.xyz, facing)) / max(length(r0.xyz), 1e-6) * 0.6;
        float3 along = float3(dot(r0.xyz, way), dot(r1.xyz, way), dot(r2.xyz, way));
        along /= max(max(abs(along.x), max(abs(along.y), abs(along.z))), 1e-4);
        // The entire segment misses if it stays on one side of a box face.
        // Keep a margin at the ends so rounding cannot lose a boundary hit.
        float3 endCell = cell + along * 25.0;
        [branch] if (any(max(cell, endCell) < -0.001) || any(min(cell, endCell) > box.xyz + 0.001))
            continue;
        [loop] for (int j = 0; j < 24; j++)
        {
            float3 c = cell + along * (1.5 + j);
            if (all(c >= 0.0) && all(c < box.xyz) && WS_Rooms.Load(int4((int3)c + int3((int)(box.w + 0.5), 0, 0), 0)) > 0.994)
                return 1.0;
        }
    }

    return 0.0;
}

float3 WS_AmbientSpecular(float3 f0, float gloss, float3 N, float3 V, float farFactor, float3 position, float occluded, float kind)
{
    WS_AskSky(position, N, V, kind);
    float3 all = 0.0;
    [branch] if (wsSky.a <= 0.5 || wsSky.a > 1.001)
        all = AmbientSpecular(f0, gloss, N, V, farFactor);
    if (wsSky.a > 0.5)
    {
        float3 mirrored = reflect(-V, N);
        // Standing water and the like mirror the sky brightly and sharply; everything duller (wet rock, paint, worn metal)
        // only dimly and blurred, by its own gloss. The two are set apart in the plugin: mirror.x and .y are for the first,
        // mirror.z for the second, and a surface is the first from a gloss of about 0.9 up.
        float3 mirror = WS_SkyLight.Load(int3(2, 4, 0)).xyz;
        float water = smoothstep(0.88, 0.95, gloss);
        float sharp = saturate(pow(max(gloss, 1e-3), 2.0 / max(lerp(1.0, mirror.y, water), 0.05)));
        mirror.x = lerp(mirror.z, mirror.x, water);
        float4 screen = 0.0;
        uint shownW, shownH;
        WS_SkyShown.GetDimensions(shownW, shownH);
        if (shownW > 8 && sharp > 0.05)
        {
            float wide = WS_ShownWide(N, V, gloss, position);
            [branch] if (wide > 0.002)
                screen = WS_ShownSpread(wide, N, V, position);
            else
                screen = WS_ShownAt(mirrored);
        }

        // Both reflection paths completely replace the offscreen grid walk
        // in the interior of the screen. Keep the full walk across the fade.
        float3 skyOnly = WS_SkySeenAt(mirrored, false);
        [branch] if (water > 0.01 && screen.w < 1.0)
        {
            if (WS_GridInWay(position, N, mirrored) > 0.5)
                skyOnly = WS_SkyLightAt(-mirrored).rgb / max(WS_SkySeenScale(), 1e-5) * 0.35;
        }
        float3 rough = wsLocal ? WS_FacingSky(mirrored) : 0.0;
        float3 bodies = WS_SkySeenAt(mirrored, true) * (sharp * wsMoon);
        float2 brdf = AmbientBRDFTex.Sample(DefaultSampler, float2(gloss, saturate(dot(N, V))));
        [branch] if (llHead.x <= 0.5 || llHead.y != 1.0)
        {
            float3 far3 = lerp(skyOnly, screen.rgb, screen.w);
            float3 soft = wsLocal ? rough * WS_SkySeenScale() + wsFlash : WS_SkyLightAt(mirrored).rgb;
            float3 seen = max(lerp(soft, far3 * (WS_SkySeenScale() * mirror.x), sharp), bodies);
            all = (wsSky.a > 1.001 ? min(all, 1000.0) * (wsSky.a - 1.0) : 0.0) + max(seen, 0.0) * wsShare * (f0 * brdf.x + brdf.y) / max(frame_.Light.ambientSpecularFactor, 1e-3);
        }
        // With the lattices: the sky the way it mirrors, by how much of it gets here from that way. Bare metal shows it as bright as it is; water and wet things as
        // their two sliders have it, which here no longer hang on how much of the sky's light is in use.
        [branch] if (llHead.x > 0.5)
        {
            float metal = saturate((max(f0.r, max(f0.g, f0.b)) - 0.08) * 5.0), bright = lerp(lerp(llMore.z, 1.0, metal), llMore.y, water);
            float3 clear = lerp(skyOnly * wsLattice.mirrored, screen.rgb * lerp(1.0, saturate(wsLattice.mirrored), wsLattice.room), screen.w) * bright;
            float3 shine = lerp((wsLocal ? rough + wsFlash : LLOpenSky(mirrored)) * wsLattice.mirrored * llMore.x, clear, sharp) * (wsShare * WS_CornerLeft(occluded));
            shine = max(shine, bodies * (wsShare * saturate(LLLum(wsLattice.mirrored))));
            all = lerp(all, max(shine, llHead.z * wsLattice.room) * (f0 * brdf.x + brdf.y) / max(frame_.Light.ambientSpecularFactor, 1e-3), llHead.y);
        }
    }

    // (No air here: the game's own picture of what stands in the sky, by how much of it gets here from that way.)
    [branch] if (wsSky.a <= 0.5 && llHead.x > 0.5 && llMore.w > 0.5)
    {
        all *= lerp(1.0, saturate(LLLum(wsLattice.mirrored)), llHead.y);
    }

    return all;
}

#define AmbientSpecular(f0, gloss, N, V, farFactor) WS_AmbientSpecular(f0, gloss, N, V, farFactor, input.position, input.ao, WS_SURFACE_KIND)

#endif
