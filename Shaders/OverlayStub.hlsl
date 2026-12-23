// The game round the surface overlay, stood in for, so that the overlay (Overlay.hlsli) can be drawn and measured
// without the game. Used by tools\overlay-check.ps1 alone (OverlayCheck.cs); the game never sees this file.
//
// The overlay is a piece of the game's own material shaders: it takes a surface the game has already worked out (its
// colour, how it faces, where it is) and changes it. So what is stood in for is, first, the few things of the game's the
// overlay uses by name (below: the fields of frame_, the two interfaces, the sky, the sun and the shadow for glass), and
// second, surfaces for it to work on: a scene made by formula, with a floor, walls, a room with window panes, a slanted
// pane, a ramp, a tank, a small ship standing at an angle, a figure the size of a person, and hilly ground out to the
// horizon of a planet.
//
// It is drawn in steps, each a shader of its own, for one reason: the scene must not pass through the same compile as the
// overlay. The compiler may put the sums of one shader together differently when another part of it changes, and then two
// overlays being compared would not have been given the same surfaces. So the scene is worked out once, kept in pictures of
// whole 32-bit numbers, and every overlay reads those:
//   PSScene, PSPane     the surfaces, solid and glass                      (the overlay is not in these)
//   PSSolid             the overlay on the solid ones, one kind of surface at a time: every number it hands on is kept
//   PSLight             the solid surfaces lit, which is also the picture glass shows behind it       (not in this)
//   PSGlass             the overlay on the glass: the colour, how opaque, and how much say it has
//   PSFinal             the two put together, for looking at                                          (not in this)

cbuffer StubFrame : register(b0)
{
    float4 stub_eye;        // xy = the tangents of half the view's width and height, zw = the picture's size in pixels
    float4 stub_right;      // the camera's axes in the world; w of this first one = how many seconds the game has run
    float4 stub_above;      // w = overcast: 0 a clear sky with the sun out, 1 grey all over
    float4 stub_ahead;      // w = the exposure the finished picture is shown at
    float4 stub_up;         // straight up where the camera is; w = the planet's radius
    float4 stub_east;       // the way along the ground; w = how high the level ground lies under the base's middle (less than nothing)
    float4 stub_north;      // w = what the plugin sends for the material in use (0 snow, 1 dust, 2 rain)
    float4 stub_sun;        // the way to the sun; w = how strong it is
    float4 stub_wind;       // which way the wind goes (what the plugin sends); w = the one amount for everything, used when the plugin's buffer is not there
    float4 stub_wrapped;    // xyz = where the camera is in the world, wrapped to 256 m
    float4 stub_base[4];    // the base: its three axes, then where its middle is from the camera
    float4 stub_ship[4];    // the small ship, the same
    float4 stub_man[4];     // the figure, the same
};

Texture2D<float4> StubPlace : register(t0);     // which way the flat face looks, and how far off along the view
Texture2D<float4> StubFine : register(t1);      // which way the surface looks with its fine detail, and what kind it is
Texture2D<float4> StubLook : register(t2);      // its colour, and how much of a metal it is
Texture2D<float4> StubRest : register(t3);      // how glossy, how much of the light all round reaches it, how much it glows
Texture2D<float4> StubPaneWay : register(t4);   // the nearest pane: which way it looks, and how far off along the view (0 = there is none)
Texture2D<float4> StubPaneLook : register(t5);  // and its colour as the game would have shaded it, already times how opaque it is
Texture2D<float4> StubMade0 : register(t6);     // what the overlay made of the solid surfaces (see StubKept)
Texture2D<float4> StubMade1 : register(t7);
Texture2D<float4> StubMade2 : register(t8);
Texture2D<float4> StubGlass0 : register(t9);    // and of the glass
Texture2D<float4> TextureRefraction : register(t18);
Texture2D<float> TextureDepth : register(t21);
SamplerState PointSampler : register(s0);
SamplerState LinearSampler : register(s1);

static const float STUB_SOLID = 1.0, STUB_SKIN = 2.0, STUB_LAND = 3.0;

// ---- the game's own things, by the names the overlay knows them by -----------------------------------------------------

struct StubEnvironment { float4x4 projection_matrix; float4x4 view_projection_matrix; float __pad0; float __pad1; };
struct StubScreen { float2 resolution; float __pad0; float __pad1; float __pad2; };
struct StubFoliage { float __pad; };
struct StubLight { float ambientDiffuseFactor; float SkipIBLevels; };
struct StubPost { float Res0; float Res1; };
struct StubFog { float __pad1; };
struct StubVoxels { float __pad1; float __pad2; float __pad3; };
struct StubFrameConstants
{
    StubEnvironment Environment;
    StubScreen Screen;
    StubFoliage Foliage;
    StubLight Light;
    StubPost Post;
    StubFog Fog;
    StubVoxels Voxels;
    float frameTime;
};

static StubFrameConstants frame_;

// (Filled from the plain numbers above at the start of each shader that has the overlay in it.)
void StubBegin()
{
    frame_.Environment.projection_matrix = 0.0;
    frame_.Environment.projection_matrix._22 = 1.0 / stub_eye.y;     // (how large things are on the screen; the rings in puddles go by it)
    // (A place from the camera, written as a row, times this gives its place on the screen times how far off it is.)
    frame_.Environment.view_projection_matrix = float4x4(
        stub_right.x / stub_eye.x, stub_above.x / stub_eye.y, 0.0, stub_ahead.x,
        stub_right.y / stub_eye.x, stub_above.y / stub_eye.y, 0.0, stub_ahead.y,
        stub_right.z / stub_eye.x, stub_above.z / stub_eye.y, 0.0, stub_ahead.z,
        0.0, 0.0, 1.0, 0.0);
    frame_.Environment.__pad0 = stub_up.x;
    frame_.Environment.__pad1 = stub_up.y;
    frame_.Foliage.__pad = stub_up.z;
    frame_.Screen.resolution = stub_eye.zw;
    frame_.Screen.__pad0 = stub_wrapped.x;
    frame_.Screen.__pad1 = stub_wrapped.y;
    frame_.Screen.__pad2 = stub_wrapped.z;
    frame_.Light.ambientDiffuseFactor = 1.0;
    frame_.Light.SkipIBLevels = 0.0;
    frame_.Post.Res0 = stub_north.w;
    frame_.Post.Res1 = 0.0;
    frame_.Fog.__pad1 = stub_wind.w;
    frame_.Voxels.__pad1 = stub_wind.x;
    frame_.Voxels.__pad2 = stub_wind.y;
    frame_.Voxels.__pad3 = stub_wind.z;
    frame_.frameTime = stub_right.w;
}

struct MaterialVertexPayload { float3 normal; float3 positionw; };
struct PixelInterface { float3 screen_position; float2 custom_alpha; MaterialVertexPayload custom; };
struct MaterialOutputInterface { float3 base_color; float3 normal; float gloss; float metalness; float ao; float emissive; uint coverage; };

float2 screen_to_uv(float2 at)
{
    return at / stub_eye.zw;
}

float3 get_camera_position()
{
    return 0.0;
}

float3 StubRay(float2 uv)
{
    return stub_ahead.xyz + stub_right.xyz * ((uv.x * 2.0 - 1.0) * stub_eye.x) + stub_above.xyz * ((1.0 - uv.y * 2.0) * stub_eye.y);
}

// (The depth a surface is kept at is one over how far off it is, so that nearer is larger, as in the game; and worked
// back it is less than nothing, as there.)
float linearize_depth(float depth, float4x4 projection)
{
    return -1.0 / max(depth, 1e-36);
}

float3 ReconstructWorldPosition(float depth, float2 uv)
{
    return StubRay(uv) / max(depth, 1e-36);
}

// ---- noise, the sky, and light --------------------------------------------------------------------------------------

float StubHash(float3 c)
{
    uint3 u = (uint3)((int3)floor(c + 0.5) + 100000);
    uint h = (u.x * 73856093u) ^ (u.y * 19349663u) ^ (u.z * 83492791u);
    h ^= h >> 13;
    h *= 0x5bd1e995u;
    h ^= h >> 15;
    return (float)(h & 0x00FFFFFFu) / 16777215.0;
}

float StubNoise(float3 p)
{
    float3 i = floor(p), f = p - i;
    f = f * f * (3.0 - 2.0 * f);
    float a = lerp(StubHash(i), StubHash(i + float3(1, 0, 0)), f.x), b = lerp(StubHash(i + float3(0, 1, 0)), StubHash(i + float3(1, 1, 0)), f.x);
    float c = lerp(StubHash(i + float3(0, 0, 1)), StubHash(i + float3(1, 0, 1)), f.x), d = lerp(StubHash(i + float3(0, 1, 1)), StubHash(i + float3(1, 1, 1)), f.x);
    return lerp(lerp(a, b, f.y), lerp(c, d, f.y), f.z);
}

// The light that comes from a direction: a sky with some cloud in it and dull ground below. `blur`: 0 as sharp as it is,
// 1 evened out altogether.
float3 StubSky(float3 way, float blur)
{
    float high = dot(way, stub_up.xyz);
    float3 clear = lerp(float3(0.62, 0.72, 0.86), float3(0.16, 0.32, 0.72), saturate(high * 1.3));
    float3 grey = lerp(float3(0.46, 0.49, 0.53), float3(0.62, 0.64, 0.67), saturate(high));
    float lumps = StubNoise(way * 7.0) * 0.6 + StubNoise(way * 17.0) * 0.4;
    lumps = lerp(smoothstep(0.35, 0.75, lumps), 0.45, saturate(blur * 1.5));
    clear = lerp(clear, 0.95, lumps * 0.7);
    grey *= lerp(0.72, 1.25, lumps);
    float3 sky = lerp(clear, grey, stub_above.w);
    float3 ground = float3(0.17, 0.16, 0.14) * lerp(1.0, 0.8, stub_above.w);
    float edge = lerp(0.02, 0.8, blur);
    return lerp(ground, sky, smoothstep(-edge, edge, high));
}

float3 SampleIBL(float3 way, float level, float far)
{
    way.x = -way.x;     // (the game's sky pictures are the other way round along this axis, and the overlay allows for it)
    return StubSky(way, saturate(level / 8.0));
}

float3 AmbientDiffuse(float3 n, float far)
{
    return StubSky(n, 1.0);
}

float4 AmbientDiffuseT(float4 albedo, float3 n, float far)
{
    return albedo * float4(AmbientDiffuse(n, far), 1.0);
}

float GetAmbientFarFactor(float depth)
{
    return saturate(depth / 1000.0);
}

float CalculateShadow(float3 place, int fine)
{
    return 1.0;
}

// How much of a lamp's or the sun's light a surface throws to the eye: matt, and the glint of a surface of this gloss.
float2 StubShine(float gloss, float f0, float3 n, float3 toLight, float3 toEye)
{
    float3 h = normalize(toLight + toEye);
    float nl = saturate(dot(n, toLight)), nv = max(dot(n, toEye), 1e-3), nh = saturate(dot(n, h)), vh = saturate(dot(toEye, h));
    float rough = max((1.0 - gloss) * (1.0 - gloss), 0.002), r2 = rough * rough;
    float spread = nh * nh * (r2 - 1.0) + 1.0;
    float d = r2 / (3.14159265 * spread * spread);
    float k = rough * 0.5;
    float g = 1.0 / ((nl * (1.0 - k) + k) * (nv * (1.0 - k) + k) * 4.0);
    float f = f0 + (1.0 - f0) * pow(1.0 - vh, 5.0);
    return float2(nl / 3.14159265, min(d * g * f * nl, 40.0));
}

float4 MainDirectionalLightT(float4 albedo, float4 mirrored, float gloss, float3 n, float3 toEye)
{
    float2 shine = StubShine(gloss, 0.04, n, stub_sun.xyz, toEye);
    return float4((albedo.rgb * shine.x + mirrored.rgb * shine.y) * stub_sun.w * 3.14159265, albedo.a);
}

// ---- the overlay itself, and what is done with it -------------------------------------------------------------------

#ifdef STUB_WITH_OVERLAY

#include "Overlay"

struct StubKept
{
    float4 a : SV_Target0;      // colour; how much of a metal
    float4 b : SV_Target1;      // which way it looks; how glossy
    float4 c : SV_Target2;      // how much of the light all round reaches it; how much it glows; how far off; what kind it is
};

#if defined(STUB_KIND)

#ifdef STUB_FOLIAGE
// Two untracked surfaces below and above the same snow line, a downward
// facing branch, and a tracked hull whose snow must stay on the ship.
float4 PSFoliage(float4 at : SV_Position) : SV_Target
{
    StubBegin();
    float3 up = stub_up.xyz;
    float3 p = ws_planet.xyz + up * (stub_up.w + (at.x < 1 ? 100 : 1200));
    float3 n = at.x > 2 ? -up : up;
    if (at.x > 3)
    {
        p = stub_ship[3].xyz;
        n = stub_ship[1].xyz;
    }
    float3 laid, most, shelter;
    float2 loose;
    WS_Amount(p, n, n, false, laid, most, loose, shelter);
    return float4(laid.y, most.y, loose.x, wsLocalPlant ? 1.0 : 0.0);
}
#endif

StubKept PSSolid(float4 at : SV_Position)
{
    StubBegin();
    int3 here = int3((int2)at.xy, 0);
    float4 place = StubPlace.Load(here), fine = StubFine.Load(here), look = StubLook.Load(here), rest = StubRest.Load(here);
    if (abs(fine.w - STUB_KIND) > 0.5)
        discard;

    PixelInterface pixel;
    pixel.screen_position = float3(at.xy, 1.0 / place.w);
    pixel.custom_alpha = 0.0;
    pixel.custom.normal = place.xyz;
    pixel.custom.positionw = StubRay(screen_to_uv(at.xy)) * place.w;

    MaterialOutputInterface made;
    made.base_color = look.rgb;
    made.metalness = look.a;
    made.normal = fine.xyz;
    made.gloss = rest.x;
    made.ao = rest.y;
    made.emissive = rest.z;
    made.coverage = 1u;

#if STUB_KIND == 3
    WS_ApplyTerrain(pixel, made, place.xyz);
#else
    WS_ApplyOverlay(pixel, made, place.xyz);
#endif

    StubKept kept;
    kept.a = float4(made.base_color, made.metalness);
    kept.b = float4(made.normal, made.gloss);
    kept.c = float4(made.ao, made.emissive, place.w, fine.w);
    return kept;
}

#ifdef STUB_GAME

// For tools\snow-light-check.ps1 (OverlayCheck.Snow.cs): the overlay on the surfaces of Shaders\SnowStub.hlsl, handed on as the game keeps them (GBufferWrite.hlsli), for the game's own
// lighting shader to light. STUB_GAME is the kind of surface there: 1 a block, 3 ground that our snow lies on, 4 the planet's own ground.
struct StubGame { float4 a : SV_Target0, b : SV_Target1, c : SV_Target2; };

StubGame PSGame(float4 at : SV_Position)
{
    StubBegin();
    int3 here = int3((int2)at.xy, 0);
    float4 place = StubPlace.Load(here), fine = StubFine.Load(here), look = StubLook.Load(here), rest = StubRest.Load(here);
    if (abs(fine.w - STUB_GAME) > 0.5)
        discard;

    PixelInterface pixel;
    pixel.screen_position = float3(at.xy, 1.0 / place.w);
    pixel.custom_alpha = 0.0;
    pixel.custom.normal = place.xyz;
    pixel.custom.positionw = StubRay(screen_to_uv(at.xy)) * place.w;
    MaterialOutputInterface made;
    made.base_color = look.rgb;
    made.metalness = look.a;
    made.normal = fine.xyz;
    made.gloss = rest.x;
    made.ao = rest.y;
    made.emissive = 0.0;
    made.coverage = 1u;
#if STUB_KIND == 3
    WS_ApplyTerrain(pixel, made, place.xyz);
    WS_MarkGround(made, rest.w);
#else
    WS_ApplyOverlay(pixel, made, place.xyz);
#endif
    float3 n = normalize(made.normal), v = float3(dot(n, stub_right.xyz), dot(n, stub_above.xyz), -dot(n, stub_ahead.xyz));
    StubGame kept;
    kept.a = float4(made.base_color, 0.0);
    kept.b = float4(v.xy / sqrt(v.z * 8.0 + 8.0) + 0.5, made.ao, STUB_KIND == 3 ? 1.0 : 0.0);
    kept.c = float4(made.metalness, made.gloss, made.emissive, made.coverage / 255.0);
    return kept;
}

#endif

#if STUB_KIND == 3 && defined(STUB_PLANET)

// For tools\ground-check.ps1 (GroundCheck.cs), two that have nothing to do with the scene below. (Only when they are asked
// for: an overlay from before there was a record of the ground has not got what they ask of it.)
//
// What the overlay finds in the record of the ground at a list of places, each given from the camera in StubPlace: how wet,
// how much snow, how much dust; and how much of it the ground would hold if it lay level to the camera.
float4 PSRecord(float4 at : SV_Position) : SV_Target
{
    StubBegin();
    float3 place = StubPlace.Load(int3((int2)at.xy, 0)).xyz;
    return float4(WS_Landed(place), WS_Holds(place, stub_up.xyz).x);
}

// And a whole planet seen from anywhere, with the overlay on its ground: a ball with hilly country drawn on it (only in
// which way the ground faces), by the light of the sun. Its radius is stub_up.w and its middle is the overlay's own ws_planet.
float4 PSBall(float4 at : SV_Position) : SV_Target
{
    StubBegin();
    float3 d = StubRay(at.xy / stub_eye.zw), middle = ws_planet.xyz, o = -middle;
    float radius = stub_up.w, far = length(o);
    float a = dot(d, d), b = dot(o, d), c = (far - radius) * (far + radius), root = b * b - a * c;
    if (root <= 0.0 || b >= 0.0)
        return float4(0.02, 0.03, 0.05, 1.0);

    // (This way about, and not the usual one, since close over the ground that is the difference of two numbers nearly alike.)
    float t = c / (-b + sqrt(root));
    float3 way = normalize(o + d * t);
    float country = StubNoise(way * 5.0 + 30.0) * 0.6 + StubNoise(way * 13.0 + 70.0) * 0.4, hills = smoothstep(0.5, 0.62, StubNoise(way * 7.0 + 11.0) * 0.7 + StubNoise(way * 19.0 + 5.0) * 0.3);
    float3 spare = abs(way.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0);
    float3 e1 = normalize(cross(way, spare)), e2 = cross(way, e1);
    // (Hills on hills, each lot a few times smaller than the one before, and none finer than a pixel of the picture.)
    float pixelWide = t * 2.0 * stub_eye.x / (stub_eye.z * radius), many = 28.0, much = 0.62;
    float2 tip = 0.0;
    [unroll]
    for (int lot = 0; lot < 4; lot++)
    {
        float3 p = way * many + 17.0 * lot;
        tip += (float2(StubNoise(p + 40.0), StubNoise(p + 90.0)) - 0.5) * much * saturate(1.6 - pixelWide * many * 2.0);
        many *= 3.7;
        much *= 0.62;
    }

    float3 n = normalize(way + (e1 * tip.x + e2 * tip.y) * lerp(0.12, 2.2, hills));

    PixelInterface pixel;
    pixel.screen_position = float3(at.xy, 1.0 / t);
    pixel.custom_alpha = 0.0;
    pixel.custom.normal = n;
    pixel.custom.positionw = d * t;

    MaterialOutputInterface made;
    made.base_color = lerp(lerp(float3(0.07, 0.11, 0.04), float3(0.24, 0.17, 0.10), smoothstep(0.42, 0.6, country)), float3(0.2, 0.19, 0.18), hills * 0.8);
    made.metalness = 0.0;
    made.normal = n;
    made.gloss = 0.2;
    made.ao = 1.0;
    made.emissive = 0.0;
    made.coverage = 1u;
    WS_ApplyTerrain(pixel, made, n);

    float light = 0.12 + 0.95 * saturate(dot(normalize(made.normal), stub_sun.xyz)) * smoothstep(-0.05, 0.15, dot(way, stub_sun.xyz));
    float3 toEye = normalize(-d);
    float2 shine = StubShine(made.gloss, 0.04, normalize(made.normal), stub_sun.xyz, toEye);
    return float4(pow(saturate(made.base_color * light + shine.y * 0.6), 1.0 / 2.2), 1.0);
}

#endif

#else

// (The game's transparent shader takes the overlay in twice: its first part with everything else, and the part for glass
// once the game's lighting is there to be used. So does this.)
#define WS_GLASS_PART
#include "Overlay"

void PSGlass(float4 at : SV_Position, out float4 colour : SV_Target0, out float4 more : SV_Target1)
{
    StubBegin();
    int3 here = int3((int2)at.xy, 0);
    float4 way = StubPaneWay.Load(here), look = StubPaneLook.Load(here);
    float solid = StubPlace.Load(here).w;
    if (way.w <= 0.0 || (solid > 0.0 && solid < way.w))
        discard;

    PixelInterface pixel;
    pixel.screen_position = float3(at.xy, 1.0 / way.w);
    pixel.custom_alpha = 0.0;
    pixel.custom.normal = way.xyz;
    pixel.custom.positionw = StubRay(screen_to_uv(at.xy)) * way.w;

    float weight;
    WS_ApplyGlass(pixel, look, weight);
    colour = look;
    more = float4(weight, way.w, 0.0, 1.0);
}

#endif

#else

// ---- the scene ------------------------------------------------------------------------------------------------------

float4 VSFull(uint n : SV_VertexID) : SV_Position
{
    return float4(n == 1 ? 3.0 : -1.0, n == 2 ? -3.0 : 1.0, 0.0, 1.0);
}

struct StubHit
{
    float t;            // how far along the ray (the ray is as long as one metre ahead, so this is the distance along the view)
    float3 local;       // where, in the thing's own frame
    float3 n;           // which way its face looks there, in that frame
    int thing;          // 0 nothing, 1 the base, 2 the ship, 3 the figure, 4 the ground
    int part;
};

void StubBox(float3 o, float3 d, float3 low, float3 high, int thing, int part, inout StubHit hit)
{
    float3 inv = 1.0 / (abs(d) < 1e-7 ? 1e-7 : d);
    float3 a = (low - o) * inv, b = (high - o) * inv;
    float3 near = min(a, b), far = max(a, b);
    float t0 = max(near.x, max(near.y, near.z)), t1 = min(far.x, min(far.y, far.z));
    if (t0 > 0.02 && t0 <= t1 && t0 < hit.t)
    {
        hit.t = t0;
        hit.local = o + d * t0;
        hit.n = t0 == near.x ? float3(-sign(d.x), 0, 0) : t0 == near.y ? float3(0, -sign(d.y), 0) : float3(0, 0, -sign(d.z));
        hit.thing = thing;
        hit.part = part;
    }
}

void StubBall(float3 o, float3 d, float3 middle, float radius, int thing, int part, inout StubHit hit)
{
    float3 m = o - middle;
    float a = dot(d, d), b = dot(m, d), c = dot(m, m) - radius * radius, root = b * b - a * c;
    if (root <= 0.0)
        return;
    float t = (-b - sqrt(root)) / a;
    if (t > 0.02 && t < hit.t)
    {
        hit.t = t;
        hit.local = o + d * t;
        hit.n = (hit.local - middle) / radius;
        hit.thing = thing;
        hit.part = part;
    }
}

// An upright rod with round ends, from one height to another.
void StubRod(float3 o, float3 d, float low, float high, float radius, int thing, int part, inout StubHit hit)
{
    float a = dot(d.xz, d.xz), b = dot(o.xz, d.xz), c = dot(o.xz, o.xz) - radius * radius, root = b * b - a * c;
    if (root > 0.0 && a > 1e-9)
    {
        float t = (-b - sqrt(root)) / a;
        float y = o.y + d.y * t;
        if (t > 0.02 && t < hit.t && y > low && y < high)
        {
            hit.t = t;
            hit.local = o + d * t;
            hit.n = float3(hit.local.x, 0.0, hit.local.z) / radius;
            hit.thing = thing;
            hit.part = part;
        }
    }

    StubBall(o, d, float3(0, low, 0), radius, thing, part, hit);
    StubBall(o, d, float3(0, high, 0), radius, thing, part, hit);
}

// The base is built of blocks two and a half metres wide, as the game's large ones are: cell 0 is the one its middle is in.
// (OverlayCheck.cs lays out its map of what is solid, sealed or a pane to match: keep the two alike.)
static const int STUB_BLOCKS = 11;
static const float3 STUB_LOW[STUB_BLOCKS] =
{
    float3(-13.75, -3.75, -13.75),      // the deck
    float3(11.25, -1.25, -6.25),        // the room: its back wall
    float3(3.75, -1.25, -6.25),         //   one side
    float3(3.75, -1.25, 1.25),          //   the other
    float3(3.75, 3.75, -6.25),          //   its roof
    float3(-3.75, -1.25, -1.25),        // the cabin with the slanted pane: its back wall
    float3(-8.75, -1.25, -1.25),        //   one side
    float3(-8.75, -1.25, 6.25),         //   the other
    float3(-6.25, 1.25, -1.25),         //   its roof
    float3(8.75, -1.25, -13.75),        // a tall block standing by itself at the deck's corner
    float3(-13.75, -1.25, 8.75)         // a low one
};
static const float3 STUB_HIGH[STUB_BLOCKS] =
{
    float3(16.25, -1.25, 11.25),
    float3(13.75, 3.75, 3.75),
    float3(11.25, 3.75, -3.75),
    float3(11.25, 3.75, 3.75),
    float3(13.75, 6.25, 3.75),
    float3(-1.25, 1.25, 8.75),
    float3(-3.75, 1.25, 1.25),
    float3(-3.75, 1.25, 8.75),
    float3(-1.25, 3.75, 8.75),
    float3(11.25, 6.25, -11.25),
    float3(-11.25, 1.25, 11.25)
};

// How high the ground lies, in metres over the level ground, by metres east and north of the base: nearly flat by the
// base, with shallow hollows in it, and hills to a few hundred metres some kilometres off.
float StubLand(float2 p)
{
    float out_ = length(p);
    float flat = (StubNoise(float3(p / 5.0, 3.0)) - 0.5) * 0.22 + (StubNoise(float3(p / 23.0, 7.0)) - 0.5) * 1.1;
    float hills = StubNoise(float3(p / 4100.0, 11.0)) * 0.55 + StubNoise(float3(p / 1700.0, 12.0)) * 0.28 + StubNoise(float3(p / 610.0, 13.0)) * 0.12 + StubNoise(float3(p / 190.0, 14.0)) * 0.05;
    float rise = smoothstep(120.0, 3500.0, out_);
    return flat * (1.0 - 0.6 * rise) + 1500.0 * rise * pow(saturate(hills * 1.35 - 0.18), 1.7);
}

struct StubSurfaces
{
    float4 place : SV_Target0;
    float4 fine : SV_Target1;
    float4 look : SV_Target2;
    float4 rest : SV_Target3;
    float depth : SV_Target4;
};

StubSurfaces PSScene(float4 at : SV_Position)
{
    float3 d = StubRay(at.xy / stub_eye.zw);
    StubHit hit;
    hit.t = 1e9;
    hit.local = 0.0;
    hit.n = 0.0;
    hit.thing = 0;
    hit.part = 0;

    // The base.
    float3 o = -float3(dot(stub_base[0].xyz, stub_base[3].xyz), dot(stub_base[1].xyz, stub_base[3].xyz), dot(stub_base[2].xyz, stub_base[3].xyz));
    float3 l = float3(dot(stub_base[0].xyz, d), dot(stub_base[1].xyz, d), dot(stub_base[2].xyz, d));
    for (int i = 0; i < STUB_BLOCKS; i++)
        StubBox(o, l, STUB_LOW[i], STUB_HIGH[i], 1, i, hit);
    StubBall(o, l, float3(-9.0, 0.0, -7.0), 1.25, 1, 20, hit);

    // The ramp: a plate on the deck, lying at twenty five degrees. (Worked out level, and its place and face turned back.)
    {
        float c = 0.9063078, s = 0.4226183;
        float3 m = float3(-1.5, -0.35, -10.5), ro = o - m;
        float3 to = float3(ro.x * c + ro.y * s, ro.y * c - ro.x * s, ro.z), td = float3(l.x * c + l.y * s, l.y * c - l.x * s, l.z);
        StubHit ramp = hit;
        StubBox(to, td, float3(-2.5, -0.1, -1.7), float3(2.5, 0.1, 1.7), 1, 21, ramp);
        if (ramp.t < hit.t)
        {
            hit = ramp;
            hit.local = o + l * hit.t;
            hit.n = float3(ramp.n.x * c - ramp.n.y * s, ramp.n.x * s + ramp.n.y * c, ramp.n.z);
        }
    }

    float3 ao = stub_base[0].xyz, bo = stub_base[1].xyz, co = stub_base[2].xyz;

    // The small ship.
    {
        float3 so = -float3(dot(stub_ship[0].xyz, stub_ship[3].xyz), dot(stub_ship[1].xyz, stub_ship[3].xyz), dot(stub_ship[2].xyz, stub_ship[3].xyz));
        float3 sl = float3(dot(stub_ship[0].xyz, d), dot(stub_ship[1].xyz, d), dot(stub_ship[2].xyz, d));
        StubHit was = hit;
        StubBox(so, sl, float3(-0.25, -0.25, -0.25), float3(4.75, 0.75, 2.75), 2, 0, hit);
        StubBox(so, sl, float3(1.25, 0.75, 0.75), float3(3.25, 1.75, 1.75), 2, 1, hit);
        StubBall(so, sl, float3(4.0, 0.75, 0.45), 0.5, 2, 2, hit);
        if (hit.t < was.t)
        {
            ao = stub_ship[0].xyz;
            bo = stub_ship[1].xyz;
            co = stub_ship[2].xyz;
        }
    }

    // The figure: a suit, a helmet.
    {
        float3 mo = -float3(dot(stub_man[0].xyz, stub_man[3].xyz), dot(stub_man[1].xyz, stub_man[3].xyz), dot(stub_man[2].xyz, stub_man[3].xyz));
        float3 ml = float3(dot(stub_man[0].xyz, d), dot(stub_man[1].xyz, d), dot(stub_man[2].xyz, d));
        StubHit was = hit;
        StubRod(mo, ml, 0.27, 1.30, 0.27, 3, 0, hit);
        StubBall(mo, ml, float3(0, 1.62, 0), 0.19, 3, 1, hit);
        if (hit.t < was.t)
        {
            ao = stub_man[0].xyz;
            bo = stub_man[1].xyz;
            co = stub_man[2].xyz;
        }
    }

    float3 n = ao * hit.n.x + bo * hit.n.y + co * hit.n.z;

    // The ground: stepped along the ray, in steps that grow with how far off it is, then closed in on.
    {
        float3 from = -stub_base[3].xyz;
        float2 start = float2(dot(from, stub_east.xyz), dot(from, stub_north.xyz)), along = float2(dot(d, stub_east.xyz), dot(d, stub_north.xyz));
        float height = dot(from, stub_up.xyz) - stub_east.w, climb = dot(d, stub_up.xyz);
        float last = 0.0, t = 0.3;
        bool struck = false;
        [loop]
        for (int step = 0; step < 420 && t < 60000.0 && t < hit.t * 1.05; step++)
        {
            float2 p = start + along * t;
            float over = height + climb * t - (StubLand(p) - dot(p, p) / (2.0 * stub_up.w));
            if (over < 0.0)
            {
                struck = true;
                break;
            }

            last = t;
            t += max(0.02 + t * 0.012, min(over * 0.35, t * 0.5));
        }

        if (struck)
        {
            [loop]
            for (int close = 0; close < 24; close++)
            {
                float mid = 0.5 * (last + t);
                float2 p = start + along * mid;
                if (height + climb * mid - (StubLand(p) - dot(p, p) / (2.0 * stub_up.w)) < 0.0)
                    t = mid;
                else
                    last = mid;
            }

            if (t < hit.t)
            {
                float2 p = start + along * t;
                float e = max(0.08, t * 0.0025);
                float2 slope = float2(StubLand(p + float2(e, 0)) - StubLand(p - float2(e, 0)), StubLand(p + float2(0, e)) - StubLand(p - float2(0, e))) / (2.0 * e) - p / stub_up.w;
                n = normalize(stub_up.xyz - stub_east.xyz * slope.x - stub_north.xyz * slope.y);
                hit.t = t;
                hit.local = float3(p.x, StubLand(p), p.y);
                hit.thing = 4;
                hit.part = 0;
            }
        }
    }

    StubSurfaces made;
    made.place = 0.0;
    made.fine = 0.0;
    made.look = 0.0;
    made.rest = 0.0;
    made.depth = 0.0;
    if (hit.thing == 0)
        return made;

    // What it is like to look at: paint with bare metal showing, joins between the blocks, cloth, earth, rock and grass.
    float3 base = 0.5, q = hit.local;
    float metal = 0.0, gloss = 0.4, reached = 1.0, bumps = 0.06, grain = 25.0, glows = 0.0;
    if (hit.thing <= 2)
    {
        float cell = hit.thing == 1 ? 2.5 : 0.5;
        float3 side = abs(hit.n);
        float2 flat = side.y > 0.7 ? q.xz : side.x > side.z ? q.zy : q.xy;
        float2 inCell = abs(frac(flat / cell) - 0.5) * cell;        // (blocks are centred on whole cells, so their edges are at the halves: nought here)
        float join = min(inCell.x, inCell.y);
        float2 which = floor(flat / cell + 0.5);
        float worn = smoothstep(0.62, 0.7, StubNoise(q * 2.3) * 0.6 + StubNoise(q * 9.0) * 0.4);
        base = (hit.thing == 1 ? float3(0.20, 0.24, 0.28) : float3(0.42, 0.30, 0.10)) * lerp(0.8, 1.15, StubHash(float3(which, 5.0)));
        base = lerp(base, float3(0.55, 0.55, 0.56), worn);
        metal = worn * 0.95;
        gloss = lerp(0.42, 0.62, worn);
        float groove = 1.0 - smoothstep(0.0, hit.thing == 1 ? 0.045 : 0.015, join);
        reached = lerp(1.0, 0.35, groove) * lerp(0.9, 1.0, StubNoise(q * 14.0));
        base *= lerp(1.0, 0.6, groove);
        if (hit.part == 20)
            base = lerp(float3(0.45, 0.07, 0.05), float3(0.55, 0.55, 0.56), worn);
        if (hit.thing == 1 && hit.part == 9)
            glows = step(abs(frac(q.y / 2.5) - 0.5), 0.05) * 0.8;       // (a strip of light round the tall block)
    }
    else if (hit.thing == 3)
    {
        base = hit.part == 1 ? float3(0.62, 0.62, 0.64) : lerp(float3(0.62, 0.22, 0.04), float3(0.20, 0.20, 0.22), step(0.75, frac(q.y * 1.7)));
        gloss = hit.part == 1 ? 0.7 : 0.25;
        bumps = hit.part == 1 ? 0.01 : 0.12;
        grain = 60.0;
        reached = lerp(0.75, 1.0, StubNoise(q * 22.0));
    }
    else
    {
        float slope = 1.0 - dot(n, stub_up.xyz), patches = StubNoise(float3(q.xz / 9.0, 2.0)) * 0.6 + StubNoise(float3(q.xz / 2.1, 4.0)) * 0.4;
        float3 grass = float3(0.10, 0.14, 0.05) * lerp(0.8, 1.2, patches), earth = float3(0.20, 0.15, 0.10), rock = float3(0.27, 0.26, 0.25);
        base = lerp(lerp(grass, earth, smoothstep(0.45, 0.62, patches)), rock, smoothstep(0.10, 0.24, slope));
        // (The game's own snow, part of the planet's ground: a dull light grey on the highest hills.)
        base = lerp(base, float3(0.55, 0.57, 0.60), smoothstep(430.0, 520.0, q.y + patches * 60.0) * (1.0 - smoothstep(0.2, 0.35, slope)));
        gloss = 0.22;
        bumps = 0.22;
        grain = 9.0;
        reached = lerp(0.55, 1.0, StubNoise(float3(q.xz * 3.1, 6.0)));
    }

    // The fine detail: the face tipped a little this way and that, less and less from further off.
    float3 spare = abs(n.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0);
    float3 e1 = normalize(cross(n, spare)), e2 = cross(n, e1);
    float fades = saturate(1.0 - hit.t / 60.0);
    float3 bumped = normalize(n + (e1 * (StubNoise(q * grain + 40.0) - 0.5) + e2 * (StubNoise(q * grain + 90.0) - 0.5)) * (2.0 * bumps * fades));

    made.place = float4(normalize(n), hit.t);
    made.fine = float4(bumped, hit.thing == 4 ? STUB_LAND : hit.thing == 3 ? STUB_SKIN : STUB_SOLID);
    made.look = float4(base, metal);
    made.rest = float4(gloss, reached, glows, 0.0);
    made.depth = 1.0 / hit.t;
    return made;
}

// A flat pane: the part of a plane that lies inside a box.
void StubSheet(float3 o, float3 d, float3 n, float3 on, float3 low, float3 high, float3 x, float3 y, float3 z, inout float4 way)
{
    n = normalize(n);
    float across = dot(n, d);
    if (abs(across) < 1e-6)
        return;
    float t = dot(n, on - o) / across;
    float3 p = o + d * t;
    if (t > 0.02 && (way.w <= 0.0 || t < way.w) && all(p >= low - 0.001) && all(p <= high + 0.001))
    {
        // (The game draws the face of a pane that looks at the camera.)
        n = across > 0.0 ? -n : n;
        way = float4(x * n.x + y * n.y + z * n.z, t);
    }
}

struct StubPanes
{
    float4 way : SV_Target0;
    float4 look : SV_Target1;
};

StubPanes PSPane(float4 at : SV_Position)
{
    float3 d = StubRay(at.xy / stub_eye.zw);
    float4 way = 0.0;
    float3 x = stub_base[0].xyz, y = stub_base[1].xyz, z = stub_base[2].xyz;
    float3 o = -float3(dot(x, stub_base[3].xyz), dot(y, stub_base[3].xyz), dot(z, stub_base[3].xyz)), l = float3(dot(x, d), dot(y, d), dot(z, d));
#ifdef STUB_ROW
    // (For OverlayCheck.DropRows.cs: panes in the open above the roofs, seen from (-15, 5.5, 4), the side that the rain comes from. 1: four that face the eye side by side, each a quarter of the picture wide, 1, 6, 12
    // and 3 m off. 2: a long wall of windows to the right of the eye, looked along.)
#if STUB_ROW == 1
    static const float away[4] = { 0.846, 5.73, 10.15, 2.55 };
    [loop] for (int k = 0; k < 4; k++)
    {
        float d0 = away[k], left = (-1.0 + k * 0.5 + 0.01) * stub_eye.x * d0, right = (-0.5 + k * 0.5 - 0.01) * stub_eye.x * d0, tall = 0.95 * stub_eye.y * d0;
        StubSheet(o, l, float3(-1, 0, 0), float3(d0 - 15.0, 5.5, 0), float3(d0 - 15.0, max(5.5 - tall, 3.9), 4.0 + left), float3(d0 - 15.0, min(5.5 + tall, 8.7), 4.0 + right), x, y, z, way);
    }
#else
    [loop] for (int k = 0; k < 8; k++)
        StubSheet(o, l, float3(-1, 0, 0), float3(-13.6, 5.5, 0), float3(-13.6, 3.9, 0.55 - k * 2.5), float3(-13.6, 7.3, 2.95 - k * 2.5), x, y, z, way);
#endif
#else
    // The front of the room: upright, on the outer face of its cells. The front of the cabin: slanted across its cells.
    StubSheet(o, l, float3(-1, 0, 0), float3(3.75, 0, 0), float3(3.75, -1.25, -3.75), float3(3.75, 3.75, 1.25), x, y, z, way);
    StubSheet(o, l, float3(-1, 1, 0), float3(-8.75, -1.25, 0), float3(-8.75, -1.25, 1.25), float3(-6.25, 1.25, 6.25), x, y, z, way);
#endif

    // The ship's windscreen. (Its grid has no map, so the plugin does not know this for a pane.)
    x = stub_ship[0].xyz;
    y = stub_ship[1].xyz;
    z = stub_ship[2].xyz;
    o = -float3(dot(x, stub_ship[3].xyz), dot(y, stub_ship[3].xyz), dot(z, stub_ship[3].xyz));
    l = float3(dot(x, d), dot(y, d), dot(z, d));
    StubSheet(o, l, float3(-1.0, 0.75, 0), float3(0.5, 0.75, 0), float3(0.5, 0.75, 0.75), float3(1.25, 1.75, 1.75), x, y, z, way);

    StubPanes made;
    made.way = way;
    made.look = 0.0;
    if (way.w > 0.0)
    {
        // As the game shades a clear pane: a little of its own tint, and the sky mirrored in it at a glancing angle.
        float3 toEye = normalize(-d);
        float glance = pow(1.0 - saturate(dot(way.xyz, toEye)), 5.0);
        float3 mirrored = reflect(-toEye, way.xyz);
        made.look = float4(float3(0.30, 0.38, 0.42) * StubSky(way.xyz, 1.0) * 0.16 + StubSky(mirrored, 0.1) * (0.03 + 0.6 * glance), 0.16 + 0.4 * glance);
    }

    return made;
}

// The solid surfaces lit by the sun and the sky, as the overlay left them.
float4 PSLight(float4 at : SV_Position) : SV_Target
{
    int3 here = int3((int2)at.xy, 0);
    float3 d = StubRay(at.xy / stub_eye.zw), toEye = normalize(-d);
    float4 a = StubMade0.Load(here), b = StubMade1.Load(here), c = StubMade2.Load(here);
    if (c.w < 0.5)
        return float4(StubSky(-toEye, 0.0), 1.0);

    float3 n = normalize(b.xyz);
    float gloss = saturate(b.w), metal = saturate(a.w);
    float3 f0 = lerp(0.04, a.rgb, metal), matt = a.rgb * (1.0 - metal);
    float2 sun = StubShine(gloss, 1.0, n, stub_sun.xyz, toEye) * stub_sun.w * 3.14159265;
    float3 h = normalize(stub_sun.xyz + toEye);
    float3 lit = matt * sun.x + sun.y * (f0 + (1.0 - f0) * pow(1.0 - saturate(dot(toEye, h)), 5.0));
    lit += matt * StubSky(n, 1.0) * c.x;
    float glance = pow(1.0 - saturate(dot(n, toEye)), 5.0);
    lit += StubSky(reflect(-toEye, n), 1.0 - gloss) * (f0 + (max(gloss, f0) - f0) * glance) * c.x;
    lit += a.rgb * c.y * 4.0;

    // (Far ground goes over to the colour of the air, so that distance can be read.)
    float far = 1.0 - exp(-c.z / 14000.0);
    return float4(lerp(lit, StubSky(normalize(d - stub_up.xyz * dot(d, stub_up.xyz)), 1.0), far), 1.0);
}

// The glass laid over it, and the whole put in the range of a screen.
float4 PSFinal(float4 at : SV_Position) : SV_Target
{
    int3 here = int3((int2)at.xy, 0);
    float4 glass = StubGlass0.Load(here);
    float3 seen = TextureRefraction.Load(here).rgb * (1.0 - glass.a) + glass.rgb;
    return float4(pow(saturate(1.0 - exp(-seen * stub_ahead.w)), 1.0 / 2.2), 1.0);
}

#endif
