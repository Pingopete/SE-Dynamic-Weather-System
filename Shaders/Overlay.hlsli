// Weather Surfaces overlay.
//
// Included by the plugin's patched copies of
//   Geometry/Materials/PixelUtilsMaterials.hlsli   (blocks, characters, tools)
//   Geometry/TriplanarSampling.hlsli               (terrain)
//   Transparent/OIT/Globals.hlsli                  (glass panes; second part of this file)
// It runs after a surface's vanilla textures, skin and paint colour have been resolved, and
// lays what the weather has left there on top, in two parts: first what water does to the
// surface (darker, shinier, with drops on it), then the snow and dust that lie over it and
// hide it. Each is kept by itself, so snow is still snow on a ship it has begun to rain on.
// Nothing about the surface itself is changed: with nothing built up the output is exactly
// the vanilla result.

#ifndef WS_OVERLAY_HLSLI
#define WS_OVERLAY_HLSLI

// Opaque surfaces are handled in the G-buffer pass. Glass panes are drawn in the transparent
// pass; the plugin adds the WS_GLASS define when the game compiles the glass material.
#if defined(RENDERING_PASS) && (RENDERING_PASS == 0) && !defined(DEPTH_ONLY)
#define WS_OPAQUE_PASS
#endif
#if defined(RENDERING_PASS) && (RENDERING_PASS == 5) && defined(WS_GLASS) && !defined(DEPTH_ONLY)
#define WS_GLASS_PASS
#endif

#if defined(WS_OPAQUE_PASS) || defined(WS_GLASS_PASS)

// The plugin writes these into padding fields of the per-frame constants that the game
// leaves at zero.
#define WS_FALLBACK_AMOUNT (frame_.Fog.__pad1)
#define WS_TYPE     (frame_.Post.Res0)
#define WS_WIND     float3(frame_.Voxels.__pad1, frame_.Voxels.__pad2, frame_.Voxels.__pad3)
#define WS_UP       float3(frame_.Environment.__pad0, frame_.Environment.__pad1, frame_.Foliage.__pad)
#define WS_CAM_MOD  float3(frame_.Screen.__pad0, frame_.Screen.__pad1, frame_.Screen.__pad2)

// One tracked object: a grid or a character. A pixel belongs to it when its position falls
// inside the object's box.
struct WS_Entry
{
    float4 row0;        // camera-relative world position -> position in the object's box
    float4 row1;
    float4 row2;
    float4 box;         // xyz = box size (for a grid: cells), w = where its sealed-room map starts in the atlas, -1 = no map, -2 = a character
    float4 depthPos;    // build-up of the material in use on the +X, +Y, +Z sides of the object's own frame (not read here: see ws_wetOn and the two after it)
    float4 depthNeg;    // and on the -X, -Y, -Z sides
};

// How rain drops on one object are carried along its surfaces. The plugin adds the distance up
// frame by frame (see WS_Runners for why), in the object's own frame.
// A lamp near the camera, for glints in drops on glass (Lights.cs).
struct WS_Light
{
    float4 place;       // xyz = where it is from the camera, w = how far it reaches, metres
    float4 color;       // rgb = its colour times its strength, w = cosine of half its beam (-1: shines all round)
    float4 aim;         // xyz = which way a beam points, w = how wide it looks as an angle (0: by how far off it is; set for lightning, which is a lit patch of sky)
};

struct WS_Motion
{
    float4 moved;       // xyz = how far drops have been carried so far, metres (wrapped); w = the length of that path, metres (wrapped)
    float4 rate;        // xyz = how fast they are being carried now, m/s; w = 1 when set
};

// The plugin's own buffer and texture (ShelterFeed.cs), in slots the game does not use.
// When they are not bound everything here reads zero and the simple fallback is used.
// New fields go at the END (see ShelterFeed.cs).
cbuffer WS_Extra : register(b12)
{
    float4 ws_tune;         // x = scatter, y = probe distance in cells, z = number of entries, w = 1 when this buffer is fed
    float4 ws_misc;         // x = debug view, y = sealed-room test on, z = terrain on, w = deepest build-up anywhere
    float4 ws_groundRow0;   // world direction -> ground frame (east, up, north); w of this first row = which ground fault view is asked for (0 = none: see WS_GroundShow)
    float4 ws_groundRow1;   // w of this one = every how many frames a pixel of a block works out anew where the rain lands on it (0 or 1 = every frame: PerfPage.WetPixels, WetKept.cs)
    float4 ws_groundRow2;   // w of this one = 1 when there is a last frame to take the rest from
    float4 ws_groundPos;    // ground build-up of the material in use, + sides (not read here either)
    float4 ws_groundNeg;    // and - sides
    WS_Entry ws_entries[8];
    float4 ws_planet;       // planet the camera is on: xyz = centre relative to the camera, w = how far its terrain reaches (0 = none)
    float4 ws_flowGround;   // velocity of the falling material for anything standing still: wind + fall, world axes, m/s
    float4 ws_entryFlow[8]; // the same for each entry, less the entry's own velocity
    float4 ws_rain;         // rain drops: x = size (1 = normal), y = how many (1 = normal), z = how far drops on glass bend the view (1 = normal), w = 1 when set
    float4 ws_air;          // x = fall speed of the material (m/s), y = air density (1 = Earth at sea level, 0 = none), z = what air speeds are multiplied by before they act on drops (see the peak wind speed setting), w = 1 when set
    WS_Motion ws_motionGround;  // how rain drops are being carried on anything standing still (world axes)
    WS_Motion ws_motion[8];     // the same for each entry, in the entry's own frame
    WS_Motion ws_motionMGround; // the two above are for large drops; these are the same for medium ones
    WS_Motion ws_motionM[8];
    WS_Motion ws_motionSGround; // and for small ones
    WS_Motion ws_motionS[8];
    float4 ws_storm;            // x = the clock drops come and go on (seconds, faster in heavier rain, wrapped), y = storm intensity now, z = mist on glass, w = water film
    float4 ws_sim;              // rain drop simulation: xyz = middle of its square in the grid's own metres, w = which entry it belongs to (-1 none)
    float4 ws_simOrigin;        // xyz = what to take off a position in that entry's box to get the grid's own metres, w = how hard it is raining (eased)
    float4 ws_simInfo;          // x = metres the water maps repeat over, y = half the side of the square in use, z = metres per map pixel, w = frost on glass
    float4 ws_more;             // x = how well frost on glass holds against wind (1 normal), y = how many lamps follow, z = how strongly drops glint from them, w = how much mist has gathered on glass
    WS_Light ws_lights[8];
    float4 ws_last;             // y = how far frost has built up in full rain, z = how far mist has (both 0 to 1); x = the share of the rain that gets round as spray to surfaces it does not fall on (must match DropSim.Exposure), w = 1 when set
    float4 ws_landAt;           // x is reserved for /ws perf materials. Remaining fields preserve the old ground layout.
    float4 ws_landEast;
    float4 ws_landNorth;
    float4 ws_land[256];        // (the first 27: where a place was in the last frame's picture, three rows for each thing it can be on (WS_HadWet). The rest is not used.)
    float4 ws_wet;              // x = how far off wet ground still shines (metres; 0 = any distance), y = how much of flat wet ground stands in puddles (0 = none), z = how much of the light from all round is left to what is indoors, w = 1 when the sky's light is in use
    float4 ws_wet2;             // x = how big puddles are (1 = hollows of some three metres), y = how much of flat ground they can come to cover (0 to 1), z = how glossy wet ground and wet surfaces get short of a puddle (0 to 1), w = over a half when set, and then how bright snow on the ground is (1 = as it is)
    float4 ws_landAt2;          // where the 3D snow clears a place the painted snow goes too (WS_Bare): xy = where the camera is in its map, metres; z = 1 / the metres from which on it no longer does; w = how much of it, 0 = not at all (no 3D snow, or nothing that covers any)
    float4 ws_landEast2;        // that map's two ways, in the world
    float4 ws_landNorth2;
    float4 ws_land2[256];
    float4 ws_wetOn[18];        // how wet each thing is: a pair of vectors (its +X +Y +Z sides, then its -X -Y -Z ones) for the ground where the camera is, and then for each entry in turn
    float4 ws_snowOn[18];       // how much snow lies on it, the same way
    float4 ws_dustOn[18];       // and how much dust
    float4 ws_loose;            // loose rain, snow, dust (0 to 1); w >= 1 when set, 2 if no snow/dust layer can show on glass
    float4 ws_look[4];          // how snow looks lying on a surface, and then how dust does, two vectors each: colour and how glossy; x = how much of a surface a full cover hides, y = how much sooner creases fill, z = how much darker it is when wet
    float4 ws_lies;             // the record of what lies on the planet's ground (WS_Record): x = how many cells it has round the planet, y = how many from pole to pole, z = 1 when what is coming down on the ground is there to be read too (WS_Falling), w = (always 0: it said that there is a record, when that had no heights in it, and a shader from then must not read this one. Now ws_flat.w says so)
    float4 ws_near;             // the finer levels of that record, round the camera (WS_RecordNear): x = how many there are (0 = none), y = of how many of them what is coming down is there to be read too, z = which slice that begins at
    float4 ws_nearWay;          // where the camera is over the planet: the cosine and the sine of its longitude, and of its latitude
    float4 ws_nearAt[5];        // and its place in the cells of each level: the whole planet's first (x, y), then the finer ones', from the first cell of each one's square; z, w = which texel that first cell is kept in
    float4 ws_high;             // how the record writes heights, as parts of the way from the lowest ground of the planet to the highest: x = the radius where that begins, metres from the planet's middle, y = how much of the way a metre is, z = how many times the height goes into it that an edge of lying snow is spread over, w = how much of the way that height is
    float4 ws_flat;             // x = the radius that the game flattens far ground towards (WS_HighAt); w = 1 when there is a record of the ground of the planet given above
    float4 ws_slopes;           // how steep ground can be that snow lies on (x, y) and dust (z, w): the cosine of the slope at which none does any more, and what brings the cosine from there to 1 where all of it does
    float4 ws_snowLight;        // light in lying snow (SnowLight.hlsli): x = how much of it in the snow we lay, y = in the planet's own, z = sparkle; w = 1 while any of the three is asked for, and only then is what is snow marked for the lighting
    float4 ws_sets;             // the three sets of water maps (DropSim.Fill): xyz = how far each goes from the camera, metres (0 = there is none), w = where the last drops have faded out
    float4 ws_setPixel;         // xyz = metres per map pixel of each, in its own lengths (those are the grid's metres divided by its scale and by the next); w = 1 / the metres over which drops fade out
    float4 ws_setCoarser;       // xyz = how many times larger the drops of each are than its square is wider (ws_setWide)
    float4 ws_shore;            // the edge of puddles (PuddleShore.hlsli, PuddleShore.cs): x = how uneven, y = how wide the wet margin is, z = how strong the ripples of the wind are, w = 0 none of the three, 1 as it is (for looking at: 2 the surface's own unevenness alone, 3 ours alone)
    float4 ws_shoreAt[8];       // how its four pictures lie on the ground, two vectors each: what a metre is along them; w: of the first, how rough the wind makes water there; of the last four, how far the small waves have gone
    float4 ws_shoreGone[8];     // the last for each entry
    float4 ws_shoreWind[2];     // and how rough, the entries one after the other
    float4 ws_shoreGust[4];     // how much of that there is with the gusts, at 4 by 4 places 20 m apart round the camera (1: no more and no less)
    float4 ws_ripples;          // rings of rain in puddles (Ripples.hlsli): x = how strong (0: none, and whenever it does not rain), y = how hard it rains, z = their clock, seconds
    float4 ws_setWide;          // the sets of water maps again: xyz = how many times wider each one's square is than the first's, w = over how much of its reach a set goes over into the next, from its edge inwards
};

// Bit 4 enables projected shelter. The low bits select optional comparisons.
#define WS_MATERIAL_MODE     ((uint)ws_landAt.x & 15u)
#define WS_TEST_OBJECTS      (WS_MATERIAL_MODE == 1 || WS_MATERIAL_MODE == 8)
#define WS_TEST_RAIN_PATHS   (WS_MATERIAL_MODE == 2 || WS_MATERIAL_MODE == 3)
#define WS_TEST_ROOMS        (WS_MATERIAL_MODE == 3)
#define WS_TEST_WET_FINISH   (WS_MATERIAL_MODE == 4)
#define WS_TEST_LAYERS       (WS_MATERIAL_MODE == 5)
#define WS_TEST_TERRAIN      (WS_MATERIAL_MODE == 6 || WS_MATERIAL_MODE == 8)
#define WS_TEST_GLASS        (WS_MATERIAL_MODE == 7 || WS_MATERIAL_MODE == 8)

// Every sealed-room map side by side along X. One value per grid cell: how much of the
// build-up is kept out (1 in a sealed room or a solid block, 0 in the open).
Texture3D<float> WS_SealedMap : register(t40);

// The rain drop simulation's water maps (DropSim.cs): one looking along each axis of the grid the
// camera is in. Red = drops, green = where a drop has lately wiped, blue = the trails drops left.
// There are up to three sets of them, one round the other, and each may have its own number of pixels: so each is a picture of its own.
Texture2DArray<float4> WS_Water : register(t41);
Texture2DArray<float4> WS_WaterMiddle : register(t102);
Texture2DArray<float4> WS_WaterFar : register(t103);
SamplerState WS_WaterSampler : register(s12);

// How much of the rain reaches the glass near the camera, past whatever stands in its way (PaneShadow.cs): a net of cells of half a metre through the grid
// the water maps belong to, one after another for the glass that faces along each of its axes; going round again after 64 cells each way. Red: how much of the fall reaches
// the pane. Green: how much of fall and spray. Blue: 1 where there is glass that is known of (0 elsewhere, and everywhere when nothing is bound). Alpha: how much the
// best reached pane at that place of the water map gets.
Texture3D<float4> WS_Panes : register(t45);
#define WS_PANES_SIDE 64.0
#define WS_PANES_CELL 0.5

// What lies on the ground, the whole planet over (GroundRecord.cs). Four numbers of two bytes to a cell (WS_CellAt takes them
// apart): red = how wet it is and how much dust is on it, a byte each, green = how much snow lies on ground as high as the cell
// lies on the whole, blue = the height under which there is none of it, alpha = the height from which up the cover is whole.
// A cell to each of so many steps round the planet and from pole to pole; the first row is at the north pole, and the first
// column where the longitude is half a turn back from the world's X axis.
Texture2D<float4> WS_Record : register(t42);

// The same for what is coming down on it just now: rain as wet, snow, dust. Read by a ground fault view alone, and bound only
// while that view is on: at any other time there is nothing in this slot.
Texture2D<float4> WS_Falling : register(t43);

// The same record in smaller cells, for the country round the camera (GroundRecord.Near.cs): a slice to each level, the coarsest
// first, a square of 128 by 128 cells, each a quarter as wide as the level above has them. The cells lie on the planet's
// own lines, and each is kept at its number on them, going round again after 128: so when the square moves on with the camera
// the cells stay where they are. After the last of them come as many slices again, for what is coming down on them.
Texture2DArray<float4> WS_RecordNear : register(t44);

// Where the 3D snow has the ground bare, 0 to 1 (Snow3dLies.hlsl, SnowBareTo): three squares of 256 x 256 cells of 25 cm, 1 m and 4 m, each cell kept at its number, going round again.
// Bound, and asked, only while there is 3D snow and something near by that covers it or has covered it.
Texture2DArray<float> WS_BareAt : register(t50);
#define WS_NEAR_SIDE 128
#define WS_NEAR_MOST 4              // as many levels as the constants have room for (there are two: GroundRecord.NearMost)
#define WS_NEAR_WHOLE 44.0          // so many of its cells from the camera a level still counts whole,
#define WS_NEAR_ENDS 56.0           // and here it has gone over into the level above it. (GroundRecord.NearWhole and NearEnds: keep them alike.)

// What keeps off what falls, blocks and ground: the one shared shadow, the very text the sky's shaders have (FallShadow.cs; its own slots, b11, t84 and
// t85). The plugin puts the file in place of this line before the game is given any of this (ShaderText.Whole).
#include "FallShadow.hlsl"

// And how much of what has fallen landed on one place of a surface, which is asked of it: what the wet on floors and ground and the puddles go by.
#define WS_SHELTER_TEST ws_landAt.x
#define FALL_BY_MAPS
#define FALL_GATHER_SAMPLER WS_WaterSampler
#include "RainDirections.hlsl"
#include "FallLeft.hlsl"

// The camera offset the plugin sends is wrapped to this many metres, so every noise
// lattice below must repeat on a period that divides it (period = 256 * cells per metre).
float WS_Hash(float3 cell, float period)
{
    cell -= period * floor(cell / period);
    uint3 c = (uint3)(cell + 0.5);
    uint h = (c.x * 73856093u) ^ (c.y * 19349663u) ^ (c.z * 83492791u);
    h ^= h >> 13;
    h *= 0x5bd1e995u;
    h ^= h >> 15;
    return (float)(h & 0x00FFFFFFu) * (1.0 / 16777215.0);
}

float WS_Noise(float3 p, float period)
{
    float3 i = floor(p);
    float3 f = p - i;
    f = f * f * (3.0 - 2.0 * f);

    float x00 = lerp(WS_Hash(i + float3(0, 0, 0), period), WS_Hash(i + float3(1, 0, 0), period), f.x);
    float x10 = lerp(WS_Hash(i + float3(0, 1, 0), period), WS_Hash(i + float3(1, 1, 0), period), f.x);
    float x01 = lerp(WS_Hash(i + float3(0, 0, 1), period), WS_Hash(i + float3(1, 0, 1), period), f.x);
    float x11 = lerp(WS_Hash(i + float3(0, 1, 1), period), WS_Hash(i + float3(1, 1, 1), period), f.x);

    return lerp(lerp(x00, x10, f.y), lerp(x01, x11, f.y), f.z);
}

// WS_Noise(p, 512.0), the same numbers at a third of the work: for the three that move the edge of what has been rained on (WS_OpenToRain), which every wet
// pixel near by asks. A period of 512 goes round by `& 511` on the whole numbers themselves, which is what WS_Hash's own wrap comes to for every whole
// number; so each corner is wrapped and multiplied once for each axis (six products, not twenty-four) and the eight are mixed four at a time. The corners,
// their hashes and the order they are mixed in are WS_Noise's own: tools\shelter-check.ps1 holds the two against each other. Only for this period.
float WS_Noise512(float3 p)
{
    float3 i = floor(p);
    float3 f = p - i;
    f = f * f * (3.0 - 2.0 * f);

    int3 c = (int3)i;
    uint2 x = (uint2(c.x, c.x + 1) & 511u) * 73856093u, y = (uint2(c.y, c.y + 1) & 511u) * 19349663u, z = (uint2(c.z, c.z + 1) & 511u) * 83492791u;
    uint4 xy = uint4(x.x ^ y.x, x.y ^ y.x, x.x ^ y.y, x.y ^ y.y);
    uint4 low = xy ^ z.x, high = xy ^ z.y;
    low ^= low >> 13;
    low *= 0x5bd1e995u;
    low ^= low >> 15;
    high ^= high >> 13;
    high *= 0x5bd1e995u;
    high ^= high >> 15;
    float4 a = (float4)(low & 0x00FFFFFFu) * (1.0 / 16777215.0), b = (float4)(high & 0x00FFFFFFu) * (1.0 / 16777215.0);

    // (x00, x10, x01, x11 of WS_Noise, then along y, then along z.)
    float4 along = lerp(float4(a.xz, b.xz), float4(a.yw, b.yw), f.x);
    float2 across = lerp(along.xz, along.yw, f.y);
    return lerp(across.x, across.y, f.z);
}

// Build-up for a surface facing `nLocal` in an object's own frame, from that object's six
// side values. A surface facing between two sides gets a mix of them.
float WS_SideBlend(float3 nLocal, float3 depthPos, float3 depthNeg)
{
    float3 weights = nLocal * nLocal;
    float3 side = lerp(depthNeg, depthPos, step(0.0, nLocal));
    return dot(weights, side) / max(dot(weights, float3(1, 1, 1)), 1e-5);
}

// The same for each of the three things that can have built up, every one by itself: x = how wet, y = how much snow,
// z = how much dust. `which` is 0 for the ground where the camera is, and for an entry its number and one.
//   most = the deepest side of each
float3 WS_BuiltUp(int which, float3 nLocal, out float3 most)
{
    float3 wetPos = ws_wetOn[which * 2].xyz, wetNeg = ws_wetOn[which * 2 + 1].xyz;
    float3 snowPos = ws_snowOn[which * 2].xyz, snowNeg = ws_snowOn[which * 2 + 1].xyz;
    float3 dustPos = ws_dustOn[which * 2].xyz, dustNeg = ws_dustOn[which * 2 + 1].xyz;
    float3 wetMost = max(wetPos, wetNeg), snowMost = max(snowPos, snowNeg), dustMost = max(dustPos, dustNeg);
    most = float3(max(wetMost.x, max(wetMost.y, wetMost.z)), max(snowMost.x, max(snowMost.y, snowMost.z)), max(dustMost.x, max(dustMost.y, dustMost.z)));
    return float3(WS_SideBlend(nLocal, wetPos, wetNeg), WS_SideBlend(nLocal, snowPos, snowNeg), WS_SideBlend(nLocal, dustPos, dustNeg));
}

// A grid's map at a position given in that grid's cells. One byte per cell (see Scene.cs):
//   0..253 of 255  air, and how much of the build-up is kept out of it (253 = a sealed room; an even number above nought:
//                  open air under cover, 252 all of it. There the wet goes by where the rain lands: WS_OpenToRain)
//   254            a window pane's cell        255   solid block
// Outside the grid's box it reads as open air.
float WS_MapAt(WS_Entry e, float3 cell)
{
    float raw = 0.0;

    [branch]
    if (all(cell >= 0.0) && all(cell < e.box.xyz))
        raw = WS_SealedMap.Load(int4((int3)cell + int3((int)(e.box.w + 0.5), 0, 0), 0));

    return raw;
}

static const float WS_BLOCK_RAW = 253.5 / 255.0;    // at or above: a pane's cell or solid block
static const float WS_SOLID_RAW = 254.5 / 255.0;    // at or above: solid block

float WS_KeptOut(float raw)
{
    return saturate(raw * (255.0 / 253.0));
}

// Whether a cell whose build-up is kept out is open to the air round about, and has only a roof over it.
bool WS_OnlyCovered(float raw)
{
    uint held = (uint)(raw * 255.0 + 0.5);
    return held > 0 && held < 253 && (held & 1) == 0;
}

// (Whether that is all that keeps it out where WS_Lookup was last asked, 0 or 1.)
static float WS_onlyCovered = 0.0;

// (And whose surface that was: 0 = of nothing that is tracked, or else an entry's number and one.)
static int WS_whose = 0;

// A character's entry is only for the character's own (skinned) mesh. Its box also takes in
// the floor it stands on and the walls beside it, and those belong to the grid.
#ifdef USE_SKINNING
static const bool WS_SKINNED = true;
#else
static const bool WS_SKINNED = false;
#endif

// Finds the tracked object this pixel belongs to and returns its build-up for the direction
// the surface faces (x = wet, y = snow, z = dust). Terrain always uses the ground's build-up,
// where the camera is (and WS_Amount puts the planet's record in its place), but still asks a grid's map whether it is inside
// a sealed room.
//   shelter.x = how much of the build-up is kept out here: 1 inside a sealed room, 0 in the
//               open (or with no map), in between while a room is filling or clearing
//   shelter.y = 1 when inside a mapped grid
//   shelter.z = 1 when the surface is part of a window pane (its far side shows through)
//   most      = the deepest side of the same record, for each of the three
//   owned     = this point is inside a tracked object's bounds
float3 WS_Lookup(float3 camRel, float3 n, float3 geomN, float probe, bool terrain, bool shelterOn, out float3 shelter, out float3 most, out bool owned);

// Which way is up on the planet's ground at a place. The one the game gives (WS_UP) is up where the camera is, and the
// ground goes by its own: a kilometre off on a planet of ten it is already six degrees out, which is more than a puddle may
// lean, and from orbit the ground at the planet's edge stands upright to it.
float3 WS_UpAt(float3 camRel)
{
    // (With this set, for comparing only: up as it was, the same everywhere. tools/overlay-check.ps1.)
#ifndef WS_GROUND_AS_BEFORE
    if (ws_planet.w > 0.0)
        return normalize(camRel - ws_planet.xyz);
#endif
    return WS_UP;
}

// How far a place is from the one under the camera, as angles round the planet's middle: towards the east (x: the difference
// in longitude) and towards the north (y: in latitude). `from` = the place from the planet's middle, of any length.
//
// All the record's cells are found from this. The arc tangent the compiler makes is a short sum that is a hundred-thousandth
// out, and jumps by twice that where the two sides are alike: taken from the planet's axes that is ten or twenty metres on a planet
// of a thousand kilometres, which would show in small cells. Taken from the camera's place, the error is in proportion to how
// far off the ground is: a few thousandths of a cell. (The latitude comes of two sides of the triangle and not of one, since
// an arc sine taken near a pole is hundreds of metres out. Straight over a pole there is no longitude and any will do, but
// the arc tangent of nothing and nothing is not a number: the planet's X axis is taken, as the processor has it.)
float2 WS_Bearing(float3 from)
{
    float2 level = float2(from.x * ws_nearWay.x + from.z * ws_nearWay.y, from.z * ws_nearWay.x - from.x * ws_nearWay.y);
    float flat = length(level);
    if (flat < 1e-9)
        level = float2(ws_nearWay.x, -ws_nearWay.y);
    return float2(atan2(level.y, level.x), atan2(from.y * ws_nearWay.z - flat * ws_nearWay.w, flat * ws_nearWay.z + from.y * ws_nearWay.w));
}

// The same place in the cells of a level: 0 is the whole planet's, counted from the first of all of them, and the finer ones are
// counted from the first of their square. Whole numbers are the edges between the cells.
float2 WS_CellsAt(int level, float2 bearing)
{
    return ws_nearAt[level].xy + bearing * float2(ws_lies.x / 6.28318531, ws_lies.y / -3.14159265) * exp2(2.0 * level);
}

// How much a finer level counts at a place given in its cells: whole round the camera, and less and less where it goes over
// into the level above it, which holds the mean of the same ground. (It goes by the camera and not by where the square ends,
// which moves in steps. Only beside a pole, or when the camera has outrun the record, does the square's edge come first.)
float WS_NearCounts(int level, float2 at)
{
    float2 rim = min(at, WS_NEAR_SIDE - at);
    float part = saturate(min((WS_NEAR_ENDS - distance(at, ws_nearAt[level].xy)) / (WS_NEAR_ENDS - WS_NEAR_WHOLE), (min(rim.x, rim.y) - 1.5) / 8.0));
    return part * part * (3.0 - 2.0 * part);
}

// How much each of three cells in a row counts for, at so far through the middle one.
float3 WS_Three(float part)
{
    return float3(0.5 * (1.0 - part) * (1.0 - part), 0.75 - (part - 0.5) * (part - 0.5), 0.5 * part * part);
}

#include "TerrainHeight.hlsli"

// Relative to the ground record's range.
float WS_HighAt(float3 camRel, float3 from)
{
    float high = WS_Relief(camRel, from, ws_flat.x);
    high += ws_flat.x - ws_high.x;
    return clamp(high * ws_high.y, ws_high.w, 1.0 - ws_high.w);
}

// What lies in one cell of the record on ground so high (WS_HighAt): x = how wet, y = how much snow, z = how much dust, 0 to 1 each. Snow lies
// by height: none under the one of its two heights, as much as the cell says up to the other, and all of it over that.
// A cell holds wet, snow, the foot of the snow with the dust (a byte each) and the line of the snow (GroundRecord.PutCell).
// (GroundRecord.AddCell does the same, and GroundRecord.Heights.cs says what it is for.)
float3 WS_CellAt(float4 cell, float high)
{
    float both = floor(cell.z * 65535.0 + 0.5), foot = floor(both / 256.0);
    float2 over = saturate((high - float2(foot / 255.0, cell.w)) * ws_high.z + 0.5);
    return float3(cell.x, max(cell.y * over.x, over.y), (both - foot * 256.0) / 255.0);
}

// The planet's own cells at a place. They are read between the nine nearest, each counting for more the nearer it is, along the
// curve that three evenly spread weights make (a quadratic B-spline), which has no corner and no crease in it anywhere, so
// that the cells do not show: half a kilometre wide and more, they would. Over a pole the next row is the same row on the far
// side. Each of the nine is asked what lies at the height of the place, and not at its own.
float3 WS_RecordWhole(Texture2D<float4> record, float2 at, float high)
{
    int wide = (int)(ws_lies.x + 0.5);
    int tall = (int)(ws_lies.y + 0.5);
    int2 cell = (int2)floor(at);
    float3 columns = WS_Three(at.x - cell.x), rows = WS_Three(at.y - cell.y);
    float3 sum = float3(0.0, 0.0, 0.0);

    [unroll]
    for (int j = 0; j < 3; j++)
    {
        int row = cell.y + j - 1;
        int over = 0;
        if (row < 0 || row >= tall)
        {
            row = row < 0 ? -1 - row : 2 * tall - 1 - row;
            over = wide / 2;
        }

        [unroll]
        for (int i = 0; i < 3; i++)
            sum += WS_CellAt(record.Load(int3((cell.x + i - 1 + over + 2 * wide) & (wide - 1), row, 0)), high) * (columns[i] * rows[j]);
    }

    return sum;
}

// The same from a finer level's square, which is in slice `slice`.
float3 WS_RecordSquare(int level, int slice, float2 at, float high)
{
    int2 cell = (int2)floor(at), first = (int2)(ws_nearAt[level].zw + 0.5);
    float3 columns = WS_Three(at.x - cell.x), rows = WS_Three(at.y - cell.y);
    float3 sum = float3(0.0, 0.0, 0.0);
    [unroll]
    for (int n = 0; n < 9; n++)
        sum += WS_CellAt(WS_RecordNear.Load(int4((first + cell + int2(n % 3, n / 3) - 1) & (WS_NEAR_SIDE - 1), slice, 0)), high) * (columns[n % 3] * rows[n / 3]);
    return sum;
}

// The record at a place (`from`: from the planet's middle, any length; `high`: how high it lies): on the finest level there is of it there, and where that goes over into the one above
// it, between the two. Nine cells are read nearly everywhere, and eighteen where one level goes over into another.
// `whole` = the planet's own cells, `levels` = how many finer ones there are, `slice` = where they begin.
//
// The plugin itself reads it by the same formula (GroundRecord.At: keep the two alike; tools/ground-check.ps1 sets one against the other).
float3 WS_RecordAt(Texture2D<float4> whole, int levels, int slice, float3 from, float high)
{
    float2 bearing = WS_Bearing(from);
    float3 found = float3(0.0, 0.0, 0.0);
    float left = 1.0;

    [loop]
    for (int level = min(levels, WS_NEAR_MOST); level > 0 && left > 0.0; level--)
    {
        float2 at = WS_CellsAt(level, bearing);
        float counts = WS_NearCounts(level, at) * left;
        [branch]
        if (counts > 0.0)
        {
            found += WS_RecordSquare(level, slice + level - 1, at, high) * counts;
            left -= counts;
        }
    }

    [branch]
    if (left > 0.0)
        found += WS_RecordWhole(whole, WS_CellsAt(0, bearing), high) * left;
    return found;
}

// What lies on the ground at a place: x = how wet it is, y = how much snow is on it, z = how much dust, 0 to 1 each. As it
// is kept, with nothing taken off: no fade by distance and no edge, since it is the planet's and not the camera's. Nothing
// where there is no record.
float3 WS_Landed(float3 camRel)
{
    float3 landed = float3(0.0, 0.0, 0.0);
    [branch]
    if (ws_flat.w > 0.5 && ws_planet.w > 0.0)
    {
        float3 from = camRel - ws_planet.xyz;
        landed = WS_RecordAt(WS_Record, (int)(ws_near.x + 0.5), 0, from, WS_HighAt(camRel, from));
    }

    return landed;
}

// How much of what lies there a piece of ground holds, by how steep it is, snow (x) and dust (y), each by its own measure (Materials.cs): of snow
// all of it up to about forty degrees, less and less from there, and none on a face steeper than seventy. So a mountain
// is white on its shoulders and bare on its cliffs.
float2 WS_Holds(float3 camRel, float3 geomN)
{
    return saturate((dot(geomN, WS_UpAt(camRel)) - ws_slopes.xz) * ws_slopes.yw);
}

// How much of the painted snow is missing at a place of the ground because of what stands over it, or stood there until lately: as much as the 3D snow there has none of its depth. Where a roof or a block
// has been taken away the ground is bare until new snow has fallen or blown in, for the 3D snow and the paint alike.
float WS_Bare(float3 camRel)
{
    float bare = 0.0, counts = saturate(3.0 - 3.0 * length(camRel) * ws_landAt2.z) * ws_landAt2.w;
    [branch]
    if (counts > 0.0)
    {
        float2 off = float2(dot(camRel, ws_landEast2.xyz), dot(camRel, ws_landNorth2.xyz)), away = abs(off);
        int slice = max(away.x, away.y) < 29.0 ? 0 : 1;
        float2 at = (off + ws_landAt2.xy) * (slice == 0 ? 4.0 : 1.0) - 0.5, part = frac(at);
        int2 low = (int2)floor(at);
        float4 four = float4(WS_BareAt.Load(int4(low & 255, slice, 0)), WS_BareAt.Load(int4((low + int2(1, 0)) & 255, slice, 0)), WS_BareAt.Load(int4((low + int2(0, 1)) & 255, slice, 0)), WS_BareAt.Load(int4((low + 1) & 255, slice, 0)));
        float2 across = lerp(four.xz, four.yw, part.x);
        bare = lerp(across.x, across.y, part.y) * counts;
    }

    return bare;
}

float3 WS_Lookup(float3 camRel, float3 n, float3 geomN, float probe, bool terrain, bool shelterOn, out float3 shelter, out float3 most, out bool owned)
{
    shelter = float3(0, 0, 0);
    WS_onlyCovered = 1.0;

    // Whose build-up it is (0 = the ground's), and which way the surface faces in that thing's own frame.
    int whose = 0;
    float3 facing = float3(dot(ws_groundRow0.xyz, n), dot(ws_groundRow1.xyz, n), dot(ws_groundRow2.xyz, n));

    int count = (int)(ws_tune.z + 0.5);

    // The build-up comes from the first tracked object whose box the pixel is in. Shelter is asked
    // of every one whose box it is in, and the most sheltered answer stands. (It used to be asked
    // of the first only. Where boxes overlap, a part hung on a hinge or rotor inside a room, a
    // ship parked in a hangar, the answer then came from a grid that knows nothing of the room:
    // a screen on a subgrid indoors was rained on, and a pane of the base inside a subgrid's box
    // was not known to be a pane.)
    owned = false;

    [loop]
    for (int i = 0; i < count; i++)
    {
        WS_Entry e = ws_entries[i];
        bool hasMap = e.box.w >= 0.0;
        bool isCharacter = e.box.w < -1.5;

        if (isCharacter && !WS_SKINNED)
            continue;

        // Terrain is not part of a grid without a map.
        if (terrain && !hasMap)
            continue;

        float3 cell = float3(
            dot(e.row0.xyz, camRel) + e.row0.w,
            dot(e.row1.xyz, camRel) + e.row1.w,
            dot(e.row2.xyz, camRel) + e.row2.w);

        [branch]
        if (all(cell >= 0.0) && all(cell < e.box.xyz))
        {
            // The rows carry a scale; dividing it out leaves the direction in the object's frame.
            float3 nLocal = float3(
                dot(e.row0.xyz, n) / max(length(e.row0.xyz), 1e-6),
                dot(e.row1.xyz, n) / max(length(e.row1.xyz), 1e-6),
                dot(e.row2.xyz, n) / max(length(e.row2.xyz), 1e-6));

            if (!terrain && !owned)
            {
                whose = i + 1;
                facing = nLocal;
            }

            owned = true;

            [branch]
            if (hasMap && shelterOn)
            {
                shelter.y = 1;

                // Which space does this surface face? Use the flat face direction (not the bumpy
                // detail one) and ask the map:
                //   - just off the surface;
                //   - in every neighbouring cell the face looks towards: one cell for a face square
                //     to the grid, three for a face slanted one way, seven for a corner piece
                //     slanted all three ways.
                // The surface is open to the weather if any of those is. Asking the neighbours,
                // instead of following a single line out from the pixel, is what makes slanted and
                // corner-shaped window panes work. Such a pane crosses the middle of its block's
                // cell, the cell itself counts as solid, and a line from a point near the pane's edge
                // runs straight into the next window's cell, which is solid too. Every point on a
                // face looks towards the same neighbours, so the whole face gets one answer.
                float3 along = float3(dot(e.row0.xyz, geomN), dot(e.row1.xyz, geomN), dot(e.row2.xyz, geomN));
                float3 dir = along / max(length(along), 1e-6);

                // Start a hair behind the surface, so that a wall face lying exactly on a cell boundary
                // always counts as part of the wall's own cell.
                float3 home = floor(cell - dir * 0.02) + 0.5;
                float3 towards = sign(dir) * step(0.2, abs(dir));

                float rawOut = WS_MapAt(e, cell + dir * min(probe, 0.15)), keptOut = WS_KeptOut(rawOut);
                bool onlyCovered = WS_OnlyCovered(rawOut);

                // Visit only nonempty subsets of the axes the face leans along, in the
                // same ascending order (ties retain the first sample). On a flat wall
                // there is just one neighbour. Nothing can improve on fully open.
                uint axes = (uint)dot(abs(towards), float3(1, 2, 4));
                [loop]
                for (uint k = (0u - axes) & axes; k != 0u && keptOut > 0.0; k = (k - axes) & axes)
                {
                    float3 pick = float3(k & 1, (k >> 1) & 1, (k >> 2) & 1);

                    // (A cell under cover counts as a hair less shut than a sealed or a solid one, so beside those it is the one that stands.)
                    rawOut = WS_MapAt(e, home + pick * towards);
                    onlyCovered = WS_KeptOut(rawOut) < keptOut ? WS_OnlyCovered(rawOut) : onlyCovered;
                    keptOut = min(keptOut, WS_KeptOut(rawOut));
                }

                // (And of several grids a room of any of them.)
                if (keptOut > 0.002 && !onlyCovered)
                    WS_onlyCovered = 0.0;
                shelter.x = max(shelter.x, keptOut);

#ifdef WS_GLASS_PASS
                // Is this surface part of a window pane? A flat pane lies right on the boundary of its
                // block's cell, and its glass is only a few centimetres thick, so asking one spot
                // gives an answer that flips between the pane's cell and the one beside it as the
                // view turns (the position is worked back from the depth buffer and is never exact).
                // Ask on the surface and a little to either side, and take any yes.
                float isPane = 0.0;

                [unroll]
                for (int side = -1; side <= 1; side++)
                {
                    float rawOwn = WS_MapAt(e, cell + dir * (0.1 * side));
                    if (rawOwn >= WS_BLOCK_RAW && rawOwn < WS_SOLID_RAW)
                        isPane = 1.0;
                }

                shelter.z = max(shelter.z, isPane);
#endif
            }

            // The first owner stands. Further grids can only increase shelter or
            // identify a pane. Keep testing overlaps until both answers are final.
            bool sealedHere = shelter.x >= 1.0 && WS_onlyCovered < 0.5;
#ifdef WS_GLASS_PASS
            sealedHere = sealedHere && shelter.z > 0.5;
#endif
            if (!shelterOn || sealedHere)
                break;
        }
    }

    WS_whose = whose;
    return WS_BuiltUp(whose, facing, most);
}

// Is there anything to draw at all? Cheap test used before any of the real work.
bool WS_Active(bool terrain)
{
    bool fed = ws_tune.w > 0.5;
    float anything = fed ? ws_misc.w : saturate(WS_FALLBACK_AMOUNT);
    if (terrain && !(fed && ws_misc.z > 0.5))
        anything = 0.0;

    // (And whenever the sky's light is in use, on anything but the ground: what is indoors has to be found, to keep that light off it.)
    return anything > 0.001 || (fed && ws_misc.x > 0.5) || (fed && !terrain && ws_wet.w > 0.5 && ws_misc.y > 0.5);
}

// Step 1 of 2, shared by blocks, terrain and glass: how much has built up on a surface at
// this position facing this way.
//   camRel  = camera-relative world position of the pixel
//   n       = the direction the surface faces, detail included
//   geomN   = the flat face direction
//   laid    = the amounts, 0 to 1 each: x = wet, y = snow, z = dust
//   most    = the same on the deepest side of the same object
//   loose   = how much loose snow (x) and dust (y) there is about, for the specks on sides that are not collecting
//   shelter = see WS_Lookup
// (What WS_Amount found to lie on the ground at the pixel it was last asked about: x wet, y snow, z dust. Kept for WS_Apply,
// which draws what lies over the ground apart from the wet.)
static float3 WS_landNow = float3(0.0, 0.0, 0.0);

// The environment sector draws opaque trunks with both generic instances
// and distance fade. Leaves use the cutout path. Keep the ownership, planet
// and character tests below for both, including when grids have cutouts.
#if defined(WS_OPAQUE_PASS) && !defined(USE_VOXEL_DATA) && (defined(ALPHA_MASKED) || (defined(USE_GENERIC_INSTANCING) && defined(DISTANCE_FADE)))
#define WS_MARK_FOLIAGE
static bool wsLocalPlant = false;
#endif

// (And how wet it would be there with nothing to keep the rain off, x, and the deepest side of the same thing, y.)
static float2 WS_wetWhole = float2(0.0, 0.0);

void WS_Amount(float3 camRel, float3 n, float3 geomN, bool terrain, out float3 laid, out float3 most, out float2 loose, out float3 shelter)
{
    bool fed = ws_tune.w > 0.5;
    float tProbe = fed ? ws_tune.y : 0.6;
    bool shelterOn = fed && ws_misc.y > 0.5;
#ifdef WS_OPAQUE_PASS
    if (!terrain && WS_TEST_ROOMS) shelterOn = false;
#endif

    // The ground's build-up belongs to the planet the camera is on. Terrain of any other
    // body (a neighbouring planet or moon in the sky, an asteroid) gets nothing.
    float here = 1.0;
    if (terrain)
        here = (ws_planet.w > 0.0 && distance(camRel, ws_planet.xyz) < ws_planet.w) ? 1.0 : 0.0;

    shelter = float3(0, 0, 0);

    [branch]
    if (fed)
    {
        bool owned;
        laid = WS_Lookup(camRel, n, geomN, tProbe, terrain, shelterOn, shelter, most, owned);
        loose = ws_loose.yz;

        // The ground is as the planet's record has it, place by place: wet where a shower has passed and dry beside it,
        // white where snow has lain since a storm nobody saw, whatever is falling where the camera is.
        if (terrain)
        {
            WS_landNow = WS_Landed(camRel) * here;

            // How much of the snow and dust lies on a face goes by how steep that is, which WS_Apply works out. Wet ground is
            // wet on every face; but close by, where the rain that fell is the rain that fell on everything else here, the
            // faces that were turned to the wind took more of it: that share is from what has built up where the camera is.
            // It says nothing about ground far off, where the wind was another.
            float share = most.x > 0.02 ? saturate(laid.x / most.x) : 1.0;
#ifndef WS_GROUND_AS_BEFORE
            share = lerp(share, 1.0, saturate((length(camRel) - 500.0) / 1500.0));
#endif
            laid = float3(WS_landNow.x * share, 0.0, 0.0);
            most = float3(WS_landNow.x, 0.0, 0.0);
        }
#ifdef WS_OPAQUE_PASS
        // Trees and shrubs have no tracked accumulation. Slot zero follows the camera and
        // can still be snowbound after a flight into the desert. Use the planet's record at
        // this leaf or branch instead. Keep the upward side's squared weight (WS_SideBlend).
        else if (!owned && !WS_SKINNED && ws_planet.w > 0.0)
        {
            float snow = 0.0;
            [branch]
            if (distance(camRel, ws_planet.xyz) < ws_planet.w)
            {
#ifdef WS_MARK_FOLIAGE
                wsLocalPlant = true;
#endif
                snow = WS_Landed(camRel).y;
            }
            float facingUp = saturate(dot(n, WS_UpAt(camRel)));
            most.y = snow;
            laid.y = snow * facingUp * facingUp;
            loose.x = min(loose.x, snow);
        }
#endif
    }
    else
    {
        // The plugin's buffer is not reaching this shader: one amount for everything, of the
        // material in use, on the sides facing the sky or the wind.
        float facing = max(dot(n, WS_UP), dot(n, -WS_WIND));
        most = saturate(WS_FALLBACK_AMOUNT) * (WS_TYPE > 1.5 ? float3(1, 0, 0) : WS_TYPE > 0.5 ? float3(0, 0, 1) : float3(0, 1, 0));
        laid = most * smoothstep(-0.1, 0.9, facing);
        loose = most.yz;
    }

    // A sealed room, and terrain of another body, take their cut out of the AMOUNT, before the
    // patches are worked out. So a room that is opening fills by patches growing, and one that
    // is closing clears by patches shrinking, the same way everything else builds and fades.
    // Nothing is ever simply faded in or switched on.
    WS_wetWhole = float2(laid.x, most.x) * here;
    float reach = (1.0 - shelter.x) * here;
    laid *= reach;
    most *= reach;
    loose *= reach;

    // (For comparing only: the specks driven by how much has built up, as they were until it was kept by material. With
    // this set, a surface with one of the three on it must come out as it did then: tools/overlay-check.ps1.)
#ifdef WS_SPECKS_BY_RECORD
    loose = most.yz;
#endif
}

#ifdef WS_OPAQUE_PASS

// How open to the rain this one place of a surface is, 0 to 1, for the wet that lies there and the drops that land on it: where the rain comes down
// (FallLeft.hlsl), so dry under a canopy, a bridge or an overhang, and wet some way in under the windward side of one. The maps of the grids keep what
// falls out of every cell with a roof anywhere straight over it, as they go on doing for snow and dust; where the blocks round about are known, the wet
// is not kept out for that, but by where it lands. A room stays dry, and with nothing known of what stands there all is as the maps have it.
float WS_OpenToRain(float3 camRel, float3 geomN, bool terrain, float3 shelter)
{
    float open = 1.0 - shelter.x;
    [branch]
    if (fallHead.y > 0.5 && fallHead.w > 0.0 && !WS_SKINNED && ws_tune.w > 0.5 && (open > 0.002 || WS_onlyCovered > 0.5))
    {
        // A block of a grid for which it is kept how much of the rain of the last minutes has landed at each place about it (WetField.cs): that, and no more is asked. It has soft edges of its own and
        // nothing in it goes along: a wall stands wet or dry as it is, and gets wetter or drier over a minute or two when the wind goes round.
        int own = -1;
        [branch] if (!terrain)
            own = FallOwner(camRel, geomN, (int)(fallHead.x + 0.5));
        [branch] if (own >= 0 && WS_SHELTER_TEST >= 16 && WS_SHELTER_TEST < 32 && fallKept[max(own, 0)].y > 0.5)
        {
            float3 its;
            float kept = FallKeptHere(own, camRel, geomN, its);
            // (Where only a part of the rain comes, streaks: water that has run down from above, drawn out along the way down, and on a floor spots. By a pattern that goes with the grid.)
            [branch] if (kept > 0.01 && kept < 0.99)
            {
                float3 down = normalize(FallTurned(own, WS_UP));
                float along = dot(its, down);
                float runs = WS_Noise((its - down * along) * 4.0 + down * (along * 0.4) + 131.0, 4096.0) - 0.5;
                kept = saturate(kept + runs * lerp(2.0, 0.7, abs(dot(geomN, WS_UP))) * kept * (1.0 - kept) * saturate(1.5 - length(camRel) / 80.0));
            }
            if (WS_onlyCovered > 0.5)
                open = lerp(open, 1.0, fallHead.w);
            return open * lerp(1.0, kept, fallHead.w);
        }

        // (The place is moved by up to a hand's breadth, by a pattern that stays where it is in the world: the edge of what has been rained on is ragged, not ruled.)
        float3 p = camRel + WS_CAM_MOD;
        float close = saturate(1.0 - length(camRel) / 80.0);
        float3 stray = 0.0;
        [branch] if (close > 0.0)
            stray = (float3(WS_Noise512(p * 2.0), WS_Noise512(p.yzx * 2.0 + 61.0), WS_Noise512(p.zxy * 2.0 + 23.0)) - 0.5) * (0.5 * close);
        stray -= geomN * dot(stray, geomN);

        bool knows;
        float left = FallLeft(camRel + stray, geomN, terrain, knows);

        // (It comes in ninths, which showed as fine lines along the edge like those of a map. Splashes are spots: so the edge is broken up by spots of a few centimetres, as strong as a ninth or two.)
        [branch] if (left > 0.01 && left < 0.99)
        {
            float spots = lerp(0.5, WS_Noise(p * 8.0, 2048.0) * 0.5 + WS_Noise(p * 32.0 + 17.0, 8192.0) * 0.5, saturate(close * 2.0));
            left = saturate(left + (spots - 0.5) * (1.6 * left * (1.0 - left) + 0.15));
        }
        if (knows && WS_onlyCovered > 0.5)
            open = lerp(open, 1.0, fallHead.w);
        open *= lerp(1.0, left, fallHead.w);
    }

    return open;
}

#endif

// ---- what a pixel worked out a frame or a few ago (PerfPage.WetPixels, WetKept.cs) -----------------------------------------------------------
//
// Where the rain lands on a block, and where its puddles are, hardly changes from one frame to the next: the place in the picture does. So it can be worked out anew for a half
// or a quarter of the pixels in each frame, and taken for the others from where the same place was in the last picture. Each carries how many frames ago it was worked out, and is
// worked out again when that is up. They begin in squares of 16 by 16 at different counts, so as many come up in each frame. (Whole squares, since the card works on many pixels
// at once and all of them wait for the slowest: every second pixel for itself would save nothing. And not squares fixed to the screen that take their turn: a place that went
// across them as the view turned could miss its turn for ever, and was off by some pixels in the end.) A place is found in the last picture by how the
// camera went and how the thing it is on went, and what is there is only taken if it is of the same distance and faces the same way. Where it is not, behind something that
// has moved off, at the picture's edge, on a ship that goes by, the pixel works it out for itself at once. How wet a thing is, and that it is indoors, is never taken over.
//
// Each pixel hands what it has on in a fourth colour target, red: how open it is to the rain (8 bits), how much of a puddle (5), which way it faces (3: 1 to 6; 0 = there is nothing
// here); green: how far off it is, so many parts to each doubling (14), and how many frames ago that was (2). The plugin binds it (WetKept.Attach), or else what is written there goes nowhere.
#if !defined(USE_SKINNING) && !defined(USE_VOXEL_DATA)
#define WS_KEEPS_WET
static float2 wsWetKept = float2(0.0, 0.0);
static uint wsWetAge = 0u;      // what goes with it: how many frames ago it was worked out
Texture2D<float2> WS_KeptWet : register(t83);

float WS_KeptFar(float far)
{
    return saturate((log2(max(far, 0.0625)) + 4.0) / 20.0);
}

uint WS_KeptFace(float3 n)
{
    float3 a = abs(n);
    return a.x > a.y ? (a.x > a.z ? (n.x > 0.0 ? 1u : 2u) : (n.z > 0.0 ? 5u : 6u)) : (a.y > a.z ? (n.y > 0.0 ? 3u : 4u) : (n.z > 0.0 ? 5u : 6u));
}

void WS_KeepWet(float3 camRel, float3 geomN, float open, float puddle)
{
    uint held = (uint)(saturate(open) * 255.0 + 0.5) + 256u * (uint)(saturate(puddle) * 31.0 + 0.5) + 8192u * WS_KeptFace(geomN);
    float far = dot(float4(camRel, 1.0), float4(frame_.Environment.view_projection_matrix._m03_m13_m23_m33));
    wsWetKept = float2(held, (uint)(WS_KeptFar(far) * 16383.0 + 0.5) * 4u + wsWetAge) / 65535.0;
}

// Where a place, counted from the camera, was in the last frame's picture (x, y: 0 to 1) and how far off (z), if it is on what this surface is on.
float3 WS_KeptPlace(float3 camRel)
{
    float4 place = float4(camRel, 1.0);
    float3 was = float3(dot(ws_land[WS_whose * 3], place), dot(ws_land[WS_whose * 3 + 1], place), dot(ws_land[WS_whose * 3 + 2], place));
    return float3(was.xy / max(was.z, 1e-3) * float2(0.5, -0.5) + 0.5, was.z);
}

// Whether something of the last picture there was nearer than `far` (as WS_KeptFar has it).
bool WS_KeptBefore(float2 uv, float far)
{
    float2 had = WS_KeptWet.Load(int3((int2)(uv * frame_.Screen.resolution), 0));
    return had.x * 65535.0 > 8191.5 && had.y < far;
}

// What there is to go by from the last frame: 0 = nothing, it is to be worked out here; 1 = `open` and `puddle` are what this place had; 2 = something nearer stood here, and stands
// here still. Then something will be drawn over this (of all that the card works out for blocks a third to a half goes so), and it is left at what the maps of the rooms say.
// (That it stands here still has to be asked: what stood before a place is at another one in the picture now, and what it has just let go is in full view. Left at what the maps
// of the rooms say for its one frame, each bar of a railing drew a dull streak after it over a puddle as one walked by.)
uint WS_HadWet(float2 at, float3 camRel, float3 geomN, out float open, out float puddle)
{
    open = 0.0;
    puddle = 0.0;
    float3 was = WS_KeptPlace(camRel);
    float2 uv = was.xy;
    uint2 square = ((uint2)at >> 4) & 1u;
    uint found = 0u, every = (uint)(ws_groundRow1.w + 0.5);
    wsWetAge = every > 2u ? square.x * 2u + (square.x ^ square.y) : square.x ^ square.y;
    [branch]
    if (ws_groundRow2.w > 0.5 && was.z > 0.0625 && all(uv >= 0.0) && all(uv < 1.0))
    {
        float2 had = WS_KeptWet.Load(int3((int2)(uv * frame_.Screen.resolution), 0));
        uint held = (uint)(had.x * 65535.0 + 0.5), far = (uint)(had.y * 65535.0 + 0.5), age = far & 3u;
        open = (held & 255u) / 255.0;
        puddle = ((held >> 8) & 31u) / 31.0;
        // (How far apart the two may be: a pixel's width along the surface, which is a long way on one seen at a slant, and a little.)
        float slant = abs(dot(geomN, camRel)) / max(length(camRel), 1e-3);
        float apart = (0.004 + 2.5 / (frame_.Screen.resolution.y * max(slant, 0.01))) * 0.0721, nearer = WS_KeptFar(was.z) - (far >> 2) / 16383.0;
        bool same = (held >> 13) == WS_KeptFace(geomN) && abs(nearer) < apart;
        found = held < 8192u ? 0u : nearer > 4.0 * apart ? 2u : same && age + 1u < every ? 1u : 0u;
        wsWetAge = !same ? wsWetAge : found == 1u ? age + 1u : 0u;

        // What stood nearer, and is as much nearer or further now as this place is, would be here in the picture now if it was there in the last one; or here, if it goes with the camera. Both are asked.
        [branch]
        if (found == 2u)
        {
            float now = dot(float4(camRel, 1.0), float4(frame_.Environment.view_projection_matrix._m03_m13_m23_m33));
            float stands = exp2((far >> 2) / 16383.0 * 20.0 - 4.0) + now - was.z, behind = WS_KeptFar(was.z) - 4.0 * apart;
            float3 there = WS_KeptPlace(camRel * (stands / max(now, 1e-3)));
            // (That is where it was, if it is flat to the view and all goes slowly. Past a post at a hundred metres a second the two looks can meet two different things, and ground just come out from
            // behind the first was left as if it were hidden still. So what is found there is followed once more, and must be as far off as it would be if it stood on this line now.)
            float held = WS_KeptWet.Load(int3((int2)(there.xy * frame_.Screen.resolution), 0)).y;
            stands = exp2(held * 20.0 - 4.0) + now - was.z;
            there = WS_KeptPlace(camRel * (stands / max(now, 1e-3)));
            held = WS_KeptWet.Load(int3((int2)(there.xy * frame_.Screen.resolution), 0)).y;
            found = stands > 0.0625 && there.z > 0.0625 && all(there.xy >= 0.0) && all(there.xy < 1.0) && abs(held - WS_KeptFar(there.z)) < 0.004 && WS_KeptBefore(there.xy, behind) && WS_KeptBefore(at / frame_.Screen.resolution, behind) ? 2u : 0u;
        }
    }
    return found;
}
#endif

// How much of a mixture of snow (x) and dust (y) is dust, 0 to 1.
float WS_DustShare(float2 both)
{
    return both.y <= 0.0 ? 0.0 : both.x <= 0.0 ? 1.0 : both.y / (both.x + both.y);
}

// Each octave costs eight hashes. Once faded out, its value is exactly the mean.
float WS_LayerNoise(float3 p, float period, float fade)
{
    [branch]
    if (fade > 0.0)
        return lerp(0.5, WS_Noise(p, period), fade);
    return 0.5;
}

// Step 2 of 2, for what lies on a surface and hides it: turn the amounts of snow and dust into how covered this spot is
// (0 to 1), and what the cover looks like there. The two lie mixed, by how much there is of each: one layer, one pattern.
//   lies     = how much snow (x) and dust (y) lies here
//   loose    = how much of each there is about that is loose, for the specks
//   wet      = how wet the surface under it is (dust goes to mud)
//   crevice  = 0 to 1, how recessed the spot is (fills first)
//   snowFace = x = how many times as bright the snow is as its own colour, y = how light its face is here, z = how glossy;
//              x = 0: as the table has it (for snow lying on the ground, which is given the face of the ground's own snow)
float WS_Layer(float3 camRel, float3 n, float2 lies, float2 loose, float wet, float3 shelter, float crevice, float3 snowFace, out float3 layerColor, out float layerGloss)
{
    float depth = saturate(lies.x + lies.y);
    float around = saturate(loose.x + loose.y);
    bool fed = ws_tune.w > 0.5;
    bool debugView = fed && ws_misc.x > 0.5;
    float tScatter = fed ? saturate(ws_tune.x) : 0.3;
    float3 up = WS_UP;

    // Shifted by the wrapped camera position so the pattern stays put in the world while the camera moves.
    float3 p = camRel + WS_CAM_MOD;
    float dist = length(camRel);

    // Fine octaves fade to their average with distance so they do not shimmer.
    // (The larger ones too, further off: lumps of a metre and of four metres are less than a pixel on a hillside a
    // kilometre away. Left in, a far slope under snow was a shimmer of specks; faded to their average, it is covered
    // evenly from where enough has fallen, with a soft edge where less has.)
    float lumps = saturate(1.0 - (dist - 400.0) / 1200.0);
    float nLarge = WS_LayerNoise(p * 0.25, 64.0, lumps);
    float nMid = WS_LayerNoise(p, 256.0, saturate(1.0 - (dist - 150.0) / 450.0));
    float nFine = WS_LayerNoise(p * 4.0, 1024.0, saturate(1.0 - dist / 150.0));
    float nGrain = WS_LayerNoise(p * 16.0, 4096.0, saturate(1.0 - dist / 30.0));
    float noise = nLarge * 0.35 + nMid * 0.30 + nFine * 0.20 + nGrain * 0.15;

    // Finer detail: two more octaves, at twice and four times the resolution of the finest one
    // above (about 3 cm and 1.5 cm). They are added as wobble around zero, on top of the pattern
    // rather than mixed into it, so the shapes and sizes of the patches stay exactly where they
    // were and only their edges and surface gain detail. Both fade out with distance, where they
    // would be smaller than a pixel and would only shimmer.
    float nMicro = WS_LayerNoise(p * 32.0, 8192.0, saturate(1.0 - dist / 16.0));
    float nNano = WS_LayerNoise(p * 64.0, 16384.0, saturate(1.0 - dist / 8.0));

    float detail = (nMicro - 0.5) * 0.14 + (nNano - 0.5) * 0.07;

    // How the two of them look, as the plugin's table of materials has it. (Where its buffer does not reach this shader,
    // the same figures, which must be kept alike: Materials.cs.)
    bool told = ws_loose.w > 0.5;
    float4 snowLook = told ? ws_look[0] : float4(0.80, 0.84, 0.90, 0.35), dustLook = told ? ws_look[2] : float4(0.42, 0.30, 0.19, 0.08);
    float3 snowHow = told ? ws_look[1].xyz : float3(1.0, 0.3, 0.0), dustHow = told ? ws_look[3].xyz : float3(0.85, 0.3, 0.4);
    float isDust = WS_DustShare(lies);
    float sooner = lerp(snowHow.y, dustHow.y, isDust);

    // Patches appear where the pattern is strongest and spread until the surface is covered.
    float value = saturate(0.8 + crevice * sooner) * lerp(0.45, 1.0, saturate(noise + detail));
    float threshold = lerp(1.0, 0.03, saturate(depth));
    float cover = smoothstep(threshold, threshold + 0.12, value) * step(0.002, depth);

    // Far off, where the lumps of the pattern are smaller than a pixel and have been faded to their average, the sum above
    // has one value for a whole hillside, and the layer was there or not there at a single depth: a line across the ground,
    // however gradually what fell had thinned away towards it. What a pixel there shows is many patches at once, so it
    // is given the share of the ground the patches would have covered at this depth: nothing below a fifth, all of it from
    // about six tenths, and evenly more between. So the edge of a fall of snow seen on a far mountain is as soft as the edge
    // of the curtain that laid it.
    cover = lerp(smoothstep(0.2, 0.62, depth) * saturate(0.8 + crevice * sooner) / 0.8, cover, lumps);
    cover = saturate(cover);

    // Loose scatter on the sides that are not collecting: sparse specks that thicken as the storm does, and are gone soon
    // after it, whatever still lies on the sides that did collect. (Each speck is of what is falling, not of what lies.)
    float speckFade = saturate(1.0 - dist / 120.0) * step(0.001, tScatter) * step(0.002, around);
    [branch]
    if (speckFade > 0.0)
    {
        float nSpeck = WS_Noise(p * 3.0, 768.0) * 0.65 + nGrain * 0.35 + detail * 0.6;
        float speckFrom = lerp(0.95, 0.55, tScatter * saturate(around));
        float speck = smoothstep(speckFrom, speckFrom + 0.06, nSpeck);
        speck *= saturate(0.75 + 0.25 * dot(n, up)) * speckFade;
        isDust = speck * 0.8 > cover ? WS_DustShare(loose) : isDust;
        cover = max(cover, speck * 0.8);
    }

    // The layer's own surface texture gets the finer grain too.
    float grain = lerp(0.88, 1.0, saturate(nGrain * 0.55 + nMicro * 0.30 + nNano * 0.15));
    float3 snowColor = snowLook.rgb * grain;
    float snowGloss = snowLook.a;
    if (snowFace.x > 0.0)
    {
        snowColor = saturate(snowColor * snowFace.x * snowFace.y);
        snowGloss = snowFace.z;
    }

    layerColor = lerp(snowColor, dustLook.rgb * grain, isDust) * (1.0 - wet * lerp(snowHow.z, dustHow.z, isDust));
    layerGloss = lerp(snowGloss, dustLook.a, isDust);
    float opacity = cover * lerp(snowHow.x, dustHow.x, isDust);

    if (debugView)
    {
        // Red = sealed, green = open, blue = outside any mapped grid.
        layerColor = shelter.y > 0.5 ? lerp(float3(0.05, 0.60, 0.10), float3(0.80, 0.05, 0.05), shelter.x) : float3(0.08, 0.15, 0.70);
        layerGloss = 0.1;
        opacity = 0.85;
    }

    return opacity;
}

// The face of snow on whatever is not the ground (snowFace, above): the same snow, as bright as that on the ground is set to be. It was the table's bare colour, 0.8 of white: so it took
// none of what is set beyond white (WS_SnowBoost, SurfaceSky.hlsli, which asks for all but white), and with that at 8 the snow on a roof was a quarter as bright as the snow beside it.
// (No patches packed harder here: they lie still on the ground, and would slide over a ship under way. Their mean.)
float3 WS_SnowLaid()
{
    return ws_wet2.w > 0.5 ? float3(min(ws_wet2.w, 2.2), 0.99, 0.26) : float3(0.0, 0.0, 0.0);
}

// ---------------------------------------------------------------------------------------------
// Rain. Nothing piles up; a surface gets wet, and water beads and runs on it.
//
// The amount comes from per-object records like those of snow (how wet each side is). What is new
// is motion, and it is driven by one vector per surface, the slide:
//     slide = gravity's pull along the surface + the drag of the air moving across it
// A level surface in still air has no slide, so its drops sit still. A wall has gravity pulling
// straight down it. A ship's windscreen at speed has the air pushing drops back and up it.
// Everything is worked out afresh each frame from the position and the game's clock; nothing
// is stored per surface.
// ---------------------------------------------------------------------------------------------

// The view that shows what is sealed and what is open, in flat colours laid over everything (/ws debug).
bool WS_DebugView()
{
    return ws_tune.w > 0.5 && ws_misc.x > 0.5;
}

// Whether what water does to a surface is to be worked out for it: while it rains, since the drops are the rain arriving
// and come before anything is wet, and for as long after as the surface has not dried, whatever is falling by then.
// (Rain is material 2. Drops also land in cloud with no rain, and with the test control: ws_simOrigin.w says how hard. Not in the debug view, so its colours stay readable.)
bool WS_Watered(float wet)
{
    return (WS_TYPE > 1.5 || wet > 0.002 || ws_simOrigin.w > 0.005) && !WS_DebugView();
}

float WS_Hash2(float2 id, float seed)
{
    return WS_Hash(float3(id, seed), 65536.0);
}

// The frame a surface's water is worked out in: the object the pixel belongs to, so that drops
// stay put on a moving ship, or the world for the ground. Gives the pixel's position in metres
// in that frame, the frame's three axes in world space, and which entry it is (-1 = the ground).
void WS_RainFrame(float3 camRel, bool terrain, out float3 pos, out float3 ax, out float3 ay, out float3 az, out int index)
{
    pos = camRel + WS_CAM_MOD;
    ax = float3(1, 0, 0);
    ay = float3(0, 1, 0);
    az = float3(0, 0, 1);
    index = -1;

    [branch]
    if (!terrain && ws_tune.w > 0.5)
    {
        int count = (int)(ws_tune.z + 0.5);

        [loop]
        for (int i = 0; i < count; i++)
        {
            WS_Entry e = ws_entries[i];
            if (e.box.w < -1.5 && !WS_SKINNED)
                continue;

            float3 cell = float3(
                dot(e.row0.xyz, camRel) + e.row0.w,
                dot(e.row1.xyz, camRel) + e.row1.w,
                dot(e.row2.xyz, camRel) + e.row2.w);

            [branch]
            if (all(cell >= 0.0) && all(cell < e.box.xyz))
            {
                float3 scale = max(float3(length(e.row0.xyz), length(e.row1.xyz), length(e.row2.xyz)), 1e-6);
                ax = e.row0.xyz / scale.x;
                ay = e.row1.xyz / scale.y;
                az = e.row2.xyz / scale.z;
                pos = cell / scale;
                index = i;
                break;
            }
        }
    }
}

// The three rain settings from the menu: x = drop size, y = how many drops, z = how far drops
// on glass bend the view. All 1 when the plugin is not sending them.
float3 WS_RainTune()
{
    return ws_rain.w > 0.5 ? max(ws_rain.xyz, float3(0.25, 0.0, 0.0)) : float3(1, 1, 1);
}

// Smooth one- and two-dimensional noise, 0 to 1.
float WS_Noise1(float x, float lane, float salt)
{
    float i = floor(x);
    float f = x - i;
    f = f * f * (3.0 - 2.0 * f);
    return lerp(WS_Hash2(float2(i, lane), salt), WS_Hash2(float2(i + 1.0, lane), salt), f);
}

float WS_Noise2(float2 p, float salt)
{
    float2 i = floor(p);
    float2 f = p - i;
    f = f * f * (3.0 - 2.0 * f);
    return lerp(
        lerp(WS_Hash2(i, salt), WS_Hash2(i + float2(1, 0), salt), f.x),
        lerp(WS_Hash2(i + float2(0, 1), salt), WS_Hash2(i + float2(1, 1), salt), f.x), f.y);
}

// The storm as the plugin sends it: x = the clock drops come and go on (seconds, running faster
// the harder it rains), y = how hard it is raining now, z = mist on glass, w = water film.
float4 WS_Storm()
{
    return ws_motionMGround.rate.w > 0.5 ? ws_storm : float4(frame_.frameTime, 0.5, 0.0, 0.0);
}

// Everything below describes water in a flat picture of the surface, in metres. The picture's
// two axes are fixed on the surface; they do not turn with the wind. Water is returned as
//   x  = how much of this spot is under water (0 to 1)
//   yz = which way the water's surface slopes here, along the picture's two axes: 0 on top of a
//        drop, about 1 at its rim, pointing away from the drop's middle
//   w  = how high the water stands here (0 to 1)
float4 WS_AddWater(float4 drops, float4 more)
{
    return float4(max(drops.x, more.x), drops.yz + more.yz, max(drops.w, more.w));
}

// How drops of one size are being carried on this surface, laid into the picture.
//
// Where a drop is does NOT come from the clock times a speed: with that, the smallest change in
// speed (a gust, a ship picking up pace) moves every drop by that change times all the time that
// has passed, and they leap about. The plugin adds up, frame by frame, how far drops of each size
// have been carried on each object, and whole sheets of drops are slid that far.
struct WS_Carry
{
    float2 gone;    // how far they have been carried so far
    float2 dir;     // which way they are going now (unit length)
    float speed;    // how fast, m/s; 0 while their grip on the surface holds them
    float steady;   // that speed over the full carrying speed (which is not all along this surface)
    float path;     // the length of the whole way carried
};

WS_Carry WS_CarryOf(float4 moved, float4 rate, float3 nL, float3 e1, float3 e2)
{
    float3 slide = rate.xyz - nL * dot(rate.xyz, nL);
    float speed = length(slide);
    bool sliding = rate.w > 0.5 && speed > 0.004;

    WS_Carry c;
    c.gone = float2(dot(moved.xyz, e1), dot(moved.xyz, e2));
    c.dir = sliding ? float2(dot(slide, e1), dot(slide, e2)) / speed : float2(1, 0);
    c.speed = sliding ? speed : 0.0;
    c.steady = saturate(speed / max(length(rate.xyz), 1e-4));
    c.path = moved.w;
    return c;
}

// What one size of drop is like.
struct WS_Kind
{
    float cell;         // spacing of the places a drop can be, m
    float rMin, rMax;   // radius of a full-grown drop, m
    float jitter;       // how far from the middle of its place a drop may sit (0 to 0.5)
    float drawn;        // how much longer than wide once it moves at all
    float stretch;      // further lengthening per m/s
    float trail;        // seconds its streak holds water (0 = leaves none)
    float reachMax;     // and the longest that streak gets, m
    float wander;       // how far its path swings to either side, m
    float wanderLen;    // over what distance, m
    float stride;       // length of its fits and starts, m (0 = moves evenly)
    float lifeTime;     // seconds of rain one drop lasts
    float lifeRun;      // metres of travel one drop lasts
    float gain;         // how strongly its surface bends light (small drops are steeper)
    float salt;
    float streak;       // 1 = draws the streak it leaves, 0 = leaves it unseen (its swept path still counts)
};

// Large, medium, small, and specks (small ones that only show up close).
//                                   cell    rMin    rMax    jit  drawn stretch trail reach  wander wLen  stride life  run  gain  salt
static const WS_Kind WS_KINDS[4] =
{
    { 0.26,   0.0055, 0.0095, 0.2, 0.45, 0.6,    3.0,  0.7,   0.018, 0.14, 0.043, 45.0, 2.5, 1.0,   0.0, 1.0 },
    { 0.08,   0.0030, 0.0055, 0.2, 0.30, 1.5,    0.8,  0.06,  0.004, 0.04, 0.0,   35.0, 0.5, 1.2, 200.0, 1.0 },
    { 0.018,  0.0014, 0.0040, 0.1, 0.05, 0.4,    0.5,  0.08,  0.0035, 0.02, 0.03,  30.0, 0.2, 1.6, 400.0, 1.0 },
    { 0.0065, 0.0006, 0.0019, 0.1, 0.05, 0.5,    0.0,  0.0,   0.0013, 0.008, 0.012, 25.0, 0.1, 2.5, 600.0, 1.0 }
};

// The sheets of drops laid over one another. Listed large to small, because a larger drop's
// fresh path takes the smaller drops that were in it.
struct WS_SheetOf
{
    int kind;           // which row of WS_KINDS
    int size;           // which carrying it rides on: 0 large, 1 medium, 2 small
    float factor;       // its share of the distance carried, so drops of one size overtake one another
    float2 turned;      // cosine and sine of the lattice's own fixed angle, so sheets do not line up
    float2 shift;       // and its own offset
    float2 shiftSet;    // further offset for each extra set (see `total` in WS_RainDrops)
    int reach;          // how many places ahead to look for the drop whose streak this is
    int sets;           // how many sets it can be stacked to
    float share;        // how many of its places are taken when the surface is fully wet
};

static const WS_SheetOf WS_LAYERS[2] =
{
    //k  s  factor  turned             shift            shiftSet           reach sets share
    { 2, 2, 1.0,     1.0,    0.0,      0.0,    0.0,     0.0071, 0.0113,    1,    4,   1.0  },
    { 3, 2, 1.0,     0.9211, 0.3894,   0.0,    0.0,     0.0031, 0.0047,    1,    4,   0.75 }
};

// The drop in one place of a sheet, seen from a spot `q` on the sheet. `id` is the place.
//
// A drop has a life. It lands small, swells as more rain joins it, and at the end it is gone and
// a new small one takes the place. The life is measured in rain fallen (`clock`) and in distance
// carried, so drops turn over faster in heavy rain, and faster still when the wind is driving
// them off the surface.
//
// While its size is being carried, a drop runs: it stretches into a teardrop, follows a
// wandering path of its own (the calmer the air, the wider it swings), and leaves a streak
// behind it along that same path. The streak stays where it was laid, thins, parts into a
// line of small beads and dries. The path it has swept stays clear of smaller drops for longer.
//   factor  = this sheet's share of the distance carried
//   lumps   = noise fixed on the surface: where a drying streak holds on longest
//   cleared = raised to how freshly a drop has swept this spot (1 just now)
float4 WS_DropAt(float2 q, float2 id, WS_Kind k, WS_Carry c, float factor, float chance, float clock, float lumps, inout float cleared)
{
    float4 result = float4(0, 0, 0, 0);

    float2 perp = float2(-c.dir.y, c.dir.x);
    float pace = c.speed * factor;
    float moving = saturate(pace * 20.0);

    float2 home = (id + 0.5 + (float2(WS_Hash2(id, k.salt + 10.0), WS_Hash2(id, k.salt + 11.0)) - 0.5) * (2.0 * k.jitter)) * k.cell;
    float2 rel = q - home;
    float side = dot(rel, perp);
    float fromHome = dot(rel, c.dir);

    // Wind straightens a path; gravity alone lets it wander.
    float wanderNow = k.wander * c.steady * (1.0 - smoothstep(0.35, 0.9, pace));

    // Only spots near the drop's path can have any of its water.
    [branch]
    if (abs(side) < wanderNow + k.rMax * 1.6)
    {
        float life = frac(
            clock * (floor((0.6 + 0.8 * WS_Hash2(id, k.salt + 15.0)) / k.lifeTime * 1024.0 + 0.5) / 1024.0)
            + c.path * factor / k.lifeRun + WS_Hash2(id, k.salt + 16.0));
        float grown = smoothstep(0.0, 0.3, life);

        // Fades out at the end of its life, and shrinks away when there is less rain to keep it.
        float show = smoothstep(0.0, 0.12, chance - WS_Hash2(id, k.salt + 9.0)) * (1.0 - smoothstep(0.9, 1.0, life));
        float pick = WS_Hash2(id, k.salt + 12.0);
        // The faster it runs, the more of its water is strung out behind it and the smaller its head.
        float size = lerp(k.rMin, k.rMax, pick * pick) * (0.45 + 0.55 * grown) * (0.6 + 0.4 * show) * lerp(1.0, 0.4, saturate(pace * 4.0));

        // Fits and starts: over one stride the drop goes from standing still to three times its
        // sheet's pace, then catches; on average it keeps the sheet's pace.
        float rush = 0.5;
        float slip = 0.0;
        if (k.stride > 0.0)
        {
            float stride = k.stride * (0.6 + 0.8 * WS_Hash2(id, k.salt + 13.0));
            float f = frac(c.path * factor / stride + WS_Hash2(id, k.salt + 14.0));
            rush = f * f;
            slip = stride * c.steady * (f * rush - f);
        }

        float ahead = fromHome - slip;      // > 0 in front of the drop, < 0 behind it
        float behind = -ahead;

        // The wandering path. It is a function of where on the surface this spot is, so the
        // streak a drop has laid keeps its shape while the drop moves on along it.
        float aside = side;
        if (k.wander > 0.0)
        {
            float along = (c.path * factor + fromHome / max(c.steady, 0.25)) / k.wanderLen;
            aside -= (WS_Noise1(along, id.x * 31.0 + id.y * 57.0, k.salt + 18.0) - 0.5) * 2.0 * wanderNow;
        }

        // The drop. At rest: nearly round, squashed a little along a direction of its own.
        // Moving: a teardrop, round in front, drawn out and narrowing behind, longer the faster it goes.
        float len = 1.0 + moving * (k.drawn + k.stretch * pace + (k.stride > 0.0 ? 0.6 * rush : 0.0));
        float2 radii = float2(size * len, size);
        float taper = saturate(behind / (radii.x * 1.8)) * moving;
        float2 d = float2(ahead, aside) / (radii * float2(1.0 + 0.8 * moving * step(0.0, behind), 1.0 - 0.45 * taper));

        float turn = WS_Hash2(id, k.salt + 7.0) * 3.14159;
        float2 axis = float2(cos(turn), sin(turn));
        d += axis * dot(d, axis) * (0.6 * WS_Hash2(id, k.salt + 8.0) * (1.0 - moving));

        float r = dot(d, d);
        float drop = (1.0 - smoothstep(0.7, 1.0, r)) * show;

        float streak = 0.0;
        float across = 0.0;

        [branch]
        if (k.trail > 0.0 && moving > 0.0)
        {
            // `old` runs from 0 right behind the drop to 1 where the streak has dried. Whole for
            // the first fifth, then it parts at the thin spots first, leaving beads at the
            // lumps, and those shrink away in turn.
            float reach = min(k.reachMax, pace * k.trail);
            float old = saturate(behind / max(reach, 1e-4));
            float width = size * lerp(0.7, 0.4, old);
            across = aside / width;
            float held = smoothstep(0.0, 0.25, 0.25 + 0.75 * lumps - old * 1.5) * (1.0 - 0.5 * old);
            streak = saturate(1.0 - across * across) * held * step(0.0, behind) * step(behind, reach) * moving * show * k.streak;

            // The swept path is a little wider than the drop and stays clear for longer than the
            // streak lasts.
            float swept = min(k.reachMax * 1.1, pace * k.trail * 1.4);
            float fresh = step(-radii.x, behind) * (1.0 - smoothstep(swept * 0.5, swept, behind));
            cleared = max(cleared, fresh * (1.0 - smoothstep(size * 0.8, size * 1.2, abs(aside))) * moving * show);
        }

        float2 slope = c.dir * (d.x * drop) + perp * (d.y * drop + across * streak);
        result = float4(max(drop, streak * 0.7), slope * k.gain, max(saturate(1.0 - r) * show, streak * 0.4));
    }

    return result;
}

// One sheet of drops of one size: a lattice of places, slid across the surface by this sheet's
// share of the distance carried. However the wind or the ship changes, the sheet only ever moves
// on from where it was.
//   turned     = cosine and sine of the lattice's own fixed angle, so sheets do not line up
//   reachCells = how many places ahead to look for the drop whose streak or swept path this is
float4 WS_Sheet(float2 st, WS_Carry c, WS_Kind k, float factor, float2 turned, float2 shift, float chance, float clock, float lumps, int reachCells, inout float cleared)
{
    float2 p = st - c.gone * factor;
    float2 q = float2(p.x * turned.x + p.y * turned.y, p.y * turned.x - p.x * turned.y) + shift;

    WS_Carry cs = c;
    cs.dir = float2(c.dir.x * turned.x + c.dir.y * turned.y, c.dir.y * turned.x - c.dir.x * turned.y);

    // A streak lies behind its drop, so the drop that put water here is in this place or in one
    // of the places a line from here in the direction of travel passes through. Walk that line.
    float pace = c.speed * factor;
    float2 pos = q / k.cell;
    float2 id = floor(pos);
    float2 way = float2(cs.dir.x >= 0.0 ? 1.0 : -1.0, cs.dir.y >= 0.0 ? 1.0 : -1.0);
    float2 per = 1.0 / max(abs(cs.dir), 1e-4);
    float2 next = float2(way.x > 0.0 ? id.x + 1.0 - pos.x : pos.x - id.x, way.y > 0.0 ? id.y + 1.0 - pos.y : pos.y - id.y) * per;
    float limit = pace > 0.0025 ? (min(k.reachMax * 1.1, pace * k.trail * 1.4) + k.rMax * 6.0) / k.cell : -1.0;

    float4 result = float4(0, 0, 0, 0);

    [loop]
    for (int n = 0; n < reachCells; n++)
    {
        [branch]
        if (WS_Hash2(id, k.salt + 9.0) < chance)
            result = WS_AddWater(result, WS_DropAt(q, id, k, cs, factor, chance, clock, lumps, cleared));

        if (min(next.x, next.y) > limit)
            break;

        if (next.x < next.y)
        {
            next.x += per.x;
            id.x += way.x;
        }
        else
        {
            next.y += per.y;
            id.y += way.y;
        }
    }

    // Slopes back into the picture's own axes.
    result.yz = float2(result.y * turned.x - result.z * turned.y, result.z * turned.x + result.y * turned.y);
    return result;
}

// Drops where the water maps do not reach, and specks too fine for the maps to hold: a plain
// field of sitting drops worked out from position alone. They never move and have no settings
// of their own; they take their size and number from the same settings as the real drops, and
// only stand in for them. Near the camera the maps supply every drop big enough to matter.
//   amount = how much rain this surface is getting, 0 to 1
//   wiped  = how freshly a real drop has swept this spot
//   inside = how far inside the water maps' square this spot is (0 outside, 1 well inside)
float4 WS_RainDrops(float2 st, float amount, float wiped, float inside, float dist)
{
    float3 tune = WS_RainTune();
    float clock = WS_Storm().x;

    // Bigger drops: the same picture, drawn larger.
    st /= tune.x;

    // How many drops. Up to 1 this fills the first set of sheets; beyond that each further 1
    // switches in another set on top.
    float total = amount * 0.8 * tune.y;
    float fineFade = saturate(1.0 - dist / (5.0 * tune.x));

    WS_Carry still;
    still.gone = float2(0, 0);
    still.dir = float2(1, 0);
    still.speed = 0.0;
    still.steady = 0.0;
    still.path = 0.0;

    float4 drops = float4(0, 0, 0, 0);
    float unused = 0.0;

    [loop]
    for (int s = 0; s < 2; s++)
    {
        WS_SheetOf layer = WS_LAYERS[s];

        // Only where the water maps do not reach. Inside them every drop is a real one, which can move.
        float fade = (layer.kind == 3 ? fineFade : 1.0) * (1.0 - inside);

        [loop]
        for (int a = 0; a < layer.sets; a++)
        {
            float chance = saturate(total - (float)a) * layer.share;

            [branch]
            if (chance > 0.0 && fade > 0.0)
            {
                WS_Kind k = WS_KINDS[layer.kind];
                k.salt += 1000.0 * a + 50.0 * s;
                drops = WS_AddWater(drops, WS_Sheet(st, still, k, layer.factor, layer.turned, layer.shift + layer.shiftSet * a, chance, clock, 0.5, layer.reach, unused) * fade);
            }
        }
    }

    return drops * (1.0 - wiped);
}

// How far out rain on surfaces is drawn at all, metres, and the distance over which it fades
// out before that: in full to 10 m, gone at 15.
static const float WS_RAIN_RANGE = 15.0;
static const float WS_RAIN_FADE = 5.0;

// Glass grain and mist use the same map footprint and fade as the drops.

// The water maps come in three nested sets, each this many times wider than the first, with
// drops as many times larger. Must match DropSim.Scales. (That is at the most and as they are by themselves: the outermost
// is no wider than drops are seen, and the size of the drops in each can be set. ws_setWide and ws_setCoarser say.)
static const float3 WS_SIM_SCALES = float3(1.0, 2.85, 8.11);

// The water at a pixel. Returns how much of the spot is under water (0 to 1), and
//   lean  = which way the water's surface tilts there, in world space (0 on top of a drop,
//           about 1 at its rim)
//   extra = x: how much of this spot a drop or its fresh path has wiped clean (for mist and
//           frost on glass); y: strength of the film; z: grain before a wipe;
//           w: the share of the incoming mist that reaches this pane before a wipe
//   open  = how exposed the surface is: 0 in a sealed room, 1 in the open
//   frost = the frost setting, for glass; 0 for anything else
//
// Drops follow how hard it is raining NOW (eased over a few seconds), not how wet the surface
// has become: they are the rain arriving. The slow wetting of the surface is drawn separately.
// How much of the rain reaches a face that meets its fall at this angle: 1 square on, 0 side on, -1 turned away. Rain falls on it in proportion to how squarely
// it faces where the rain comes from; and a share gets round to every face as fine spray. The same sum as DropSim.Meets: keep the two alike.
float WS_Meets(float facing)
{
    float spray = ws_last.w > 0.5 ? saturate(ws_last.x) : 0.0;
    float falls = max(facing, 0.0);
    return saturate(falls + spray * (0.35 + 0.325 * (facing + 1.0)) * (1.0 - falls));
}

// How high the water of a water map is to be shown on a face that gets only a share of the rain the map was worked out for: what to take off it. With all of it, none.
// The smaller drops go first, as they would never have grown, and the larger are seen smaller.
//
// Whatever else keeps rain off a pane (something standing before it in the way the rain comes) goes into the same share, and then needs nothing more done.
float WS_RainLess(float share)
{
    // (ws_flowGround.w: the height of the tallest drop a map can hold. 0 leaves all of this out: for the check that nothing else has changed.)
    return ws_flowGround.w * (0.6 * pow(1.0 - share, 1.5) + 0.4 * (1.0 - smoothstep(0.0, 0.12, share)));
}

// Where one set of water maps passes over into the next: how far the water of each has sunk, with so much of the way still before the edge of the inner one (1 all of it, 0 none).
// All of it is 1, the highest water a map can hold. (The power: so that half way over, with both sets low, about as much of the glass is under water as at either end.)
float2 WS_SetSinks(float stays)
{
    return pow(saturate(float2(1.0 - stays, stays)), 2.3);
}

// The same for a pane that something stands before. `meets`: how squarely it lies to the fall, whichever of its faces; `falls`: how much of the fall reaches it, on the face that
// is turned to it; `sprays`: how much of the spray. Where the fall gets to it this is WS_Meets of the one face; where it does not (a window on the far side of a ship, with the ship before it), of the other.
float WS_MeetsPast(float meets, float falls, float sprays)
{
    float spray = ws_last.w > 0.5 ? saturate(ws_last.x) : 0.0;
    float direct = meets * falls;
    return saturate(direct + spray * sprays * (0.35 + 0.325 * (meets * (2.0 * falls - 1.0) + 1.0)) * (1.0 - direct));
}

// What is known of the rain shadow on the pane being drawn (WS_PaneKept): x = how much of the fall reaches it, y = of fall and spray, z = how far that is known, w = how much
// the water map has had at its place. Nothing known, as here, for everything that is not glass.
static float4 WS_pane = float4(1.0, 1.0, 0.0, 1.0);

float4 WS_PaneKept(float3 camRel, float3 n)
{
    [branch]
    if (ws_sim.w < -0.5 || ws_tune.w < 0.5)
        return float4(1.0, 1.0, 0.0, 1.0);

    // Where it is in the grid the water maps belong to, and which way it faces there.
    WS_Entry se = ws_entries[(int)(ws_sim.w + 0.5)];
    float3 turns = max(float3(length(se.row0.xyz), length(se.row1.xyz), length(se.row2.xyz)), 1e-6);
    float3 local = float3(dot(se.row0.xyz, camRel) + se.row0.w, dot(se.row1.xyz, camRel) + se.row1.w, dot(se.row2.xyz, camRel) + se.row2.w) / turns - ws_simOrigin.xyz;
    float3 facing = abs(float3(dot(se.row0.xyz, n), dot(se.row1.xyz, n), dot(se.row2.xyz, n)) / turns) * float3(1.0, 1.03, 1.06);
    float axis = (facing.x >= facing.y && facing.x >= facing.z) ? 0.0 : (facing.y >= facing.z ? 1.0 : 2.0);

    // Between the middles of the eight cells about it, by how many of those have glass in them.
    float3 at = local / WS_PANES_CELL;
    float low = floor(at.z - 0.5), part = at.z - 0.5 - low;
    float2 uv = at.xy / WS_PANES_SIDE;
    float2 deep = low + float2(0.0, 1.0);
    deep = (deep - WS_PANES_SIDE * floor(deep / WS_PANES_SIDE) + axis * WS_PANES_SIDE + 0.5) / (3.0 * WS_PANES_SIDE);
    float4 sum = lerp(WS_Panes.SampleLevel(WS_WaterSampler, float3(uv, deep.x), 0), WS_Panes.SampleLevel(WS_WaterSampler, float3(uv, deep.y), 0), part);

    // (Past the reach of the net it goes over into what is said of the cells of the grid itself: WS_Lookup.)
    float3 off = abs(local - ws_sim.xyz);
    float known = saturate(sum.z * 10.0) * saturate((15.0 - max(off.x, max(off.y, off.z))) / 2.0);
    return float4(saturate(sum.xy / max(sum.z, 1e-3)), known, saturate(sum.w / max(sum.z, 1e-3)));
}

// Maps whose pixels are wider than this, in their drops' own metres, are read softly: a drop there is hardly wider than two pixels, and read straight from one to the next it would be a lozenge that
// changes as it slides. (Only some of the smaller sizes of the maps are: Shaped.Soft in DropSim.Size.cs, which gives the drops there the extent and height that suit this.)
#define WS_SOFT_PIXEL 0.003
#define WS_SOFT_STEEPER 1.6

float4 WS_WaterOf(int set, float2 uv, float axis)
{
    [branch]
    if (set == 0)
        return WS_Water.SampleLevel(WS_WaterSampler, float3(uv, axis), 0);
    [branch]
    if (set == 1)
        return WS_WaterMiddle.SampleLevel(WS_WaterSampler, float3(uv, axis), 0);
    return WS_WaterFar.SampleLevel(WS_WaterSampler, float3(uv, axis), 0);
}

// The water at a place of one set's map, and a pixel of that map further on along each of its two ways.
void WS_WaterAt(int set, float2 uv, float axis, float texel, bool softly, out float4 here, out float4 alongU, out float4 alongV)
{
    [branch]
    if (softly)
    {
        // The mean of nine pixels, those nearest weighing most, with neither a corner nor a flat spot anywhere: four readings between pixels give it. Here and half a pixel on along each way.
        here = alongU = alongV = 0.0;
        [loop]
        for (int n = 0; n < 12; n++)
        {
            float2 at = uv + float2((n >> 2) == 1, (n >> 2) == 2) * (0.5 * texel);
            float2 part = frac(at / texel), apart = (part * (part - 1.0) + 0.5) * texel;
            float4 one = 0.25 * WS_WaterOf(set, at + apart * float2((n & 1) * 2 - 1, (n & 2) - 1), axis);
            if (n < 4) here += one;
            else if (n < 8) alongU += one;
            else alongV += one;
        }

        // (Twice for the half pixel. Water so softly read lies flatter than it is and bends the view less: WS_SOFT_STEEPER makes up for some of it. At 1 drops at a third and below were hardly seen against grass.)
        alongU = here + (2.0 * WS_SOFT_STEEPER) * (alongU - here);
        alongV = here + (2.0 * WS_SOFT_STEEPER) * (alongV - here);
    }
    else
    {
        here = WS_WaterOf(set, uv, axis);
        alongU = WS_WaterOf(set, uv + float2(texel, 0), axis);
        alongV = WS_WaterOf(set, uv + float2(0, texel), axis);
    }
}

float WS_Rain(float3 camRel, float3 geomN, bool terrain, float open, float frost, out float3 lean, out float4 extra)
{
    lean = float3(0, 0, 0);
    extra = float4(0, 0, 0, 0);
    float water = 0.0;
    float dist = length(camRel);
    float level = ws_simOrigin.w;
    float4 storm = WS_Storm();

    [branch]
    if (open > 0.02 && dist < WS_RAIN_RANGE && (level > 0.005 || frost > 0.0 || ws_sim.w > -0.5))
    {
        float3 pos, ax, ay, az;
        int index;
        WS_RainFrame(camRel, terrain, pos, ax, ay, az, index);

        // Everything in the object's own frame from here.
        float3 nL = float3(dot(ax, geomN), dot(ay, geomN), dot(az, geomN));

        float4 movedL = ws_motionGround.moved;
        float4 movedS = ws_motionSGround.moved, rateS = ws_motionSGround.rate;
        float3 flow = ws_flowGround.xyz;
        if (index >= 0)
        {
            movedL = ws_motion[index].moved;
            movedS = ws_motionS[index].moved;
            rateS = ws_motionS[index].rate;
            flow = ws_entryFlow[index].xyz;
        }

        // A flat picture of the surface. Its axes depend only on which way the surface faces.
        float3 spare = abs(nL.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0);
        float3 e1 = normalize(cross(nL, spare));
        float3 e2 = cross(nL, e1);
        float2 st = float2(dot(pos, e1), dot(pos, e2));

        // Rain reaches what does not face away from its fall.
        float3 flowL = float3(dot(ax, flow), dot(ay, flow), dot(az, flow));
        // Only a face turned well away from the fall is out of the rain. (The band used to end at a
        // face side-on to it, so a windscreen lost every drop the moment the ship reversed or dipped.)
        //
        // How much lands on it goes by the angle it meets the rain at. The drops of a water map are worked out as for the face along its axis that gets
        // the most; this face shows them thinned to its own share of that (below).
        float facingRain = dot(nL, -flowL) / max(length(flowL), 1e-3);
        float exposure = WS_Meets(facingRain);

        // A pane with something standing before it gets what comes past that. Its drops are those of the water map, which has had less itself where nothing at that place gets
        // all of the rain: so for them it is this pane's share of that, and a pane that has its place on the map to itself shows the map as it is, drying drops and all.
        float forDrops = exposure;
        float openDrops = open;
        [branch]
        if (WS_pane.z > 0.0)
        {
            float2 ofMap = saturate(WS_pane.xy / max(WS_pane.w, 0.02));
            forDrops = lerp(exposure, WS_MeetsPast(abs(facingRain), ofMap.x, ofMap.y), WS_pane.z);
            openDrops = lerp(open, 1.0, WS_pane.z);
            exposure = lerp(exposure, WS_MeetsPast(abs(facingRain), WS_pane.x, WS_pane.y), WS_pane.z);
        }

        float reached = open * smoothstep(0.0, 0.08, exposure);
        // Shear: how hard the air crossing this surface pulls at the water on it (the same measure the
        // drop simulation uses, here for something as fine as mist). `calm` falls smoothly from 1
        // in still air towards 0 as the air strips the surface clean; there are no speed bands.
        float3 airL = flowL + float3(dot(ax, WS_UP), dot(ay, WS_UP), dot(az, WS_UP)) * ws_air.x;
        float3 crossing = airL - nL * dot(airL, nL);
        float airScale = ws_air.w > 0.5 ? ws_air.z : 1.0;
        float shear = dot(crossing, crossing) * airScale * airScale * (ws_air.w > 0.5 ? ws_air.y : 1.0) / 1600.0;
        float calm = 1.0 / (1.0 + shear * shear);

        float standWind = shear * 4.0;
        float amount = reached * level / (1.0 + standWind * standWind);     // for the film of water only
        float close = saturate((WS_RAIN_RANGE - dist) / WS_RAIN_FADE);    // drops, trails, film
        float paneShare = 0.0;

        float2 slope = float2(0, 0);    // along e1, e2
        float3 leanL = float3(0, 0, 0); // extra tilt worked out in the object's axes
        float wiped = 0.0;

        // On the grid the camera is in or beside: the water maps (DropSim.cs). They hold real
        // drops and the trails those drops really left. A surface reads the map it faces most
        // squarely, from the finest set of maps that reaches it, and near that set's edge passes
        // over to the next.
        //
        // The maps are laid out in the frame of the one grid they belong to, so the spot is found in
        // that grid's frame directly. (It used to be taken from whichever tracked grid's box the
        // pixel fell in first, and the maps were read only if that was the right grid. Where the
        // boxes of two grids overlap, a parked ship or a part on a rotor beside a base, that
        // gave the base's panes to the other grid, and they lost their drops.) Anything inside the
        // grid's box reads the maps, whichever grid it is part of, except characters.
        //
        // And so does anything outside its box that is within the maps' reach and is not moving against
        // that grid: a parked ship beside a base, another building across the yard. A map of drops is
        // flat and covers the whole square round the camera, so there are drops in it for a pane
        // anywhere in that square; they are not that pane's own, only as many and as big as the rain
        // here keeps up, which is all that can be told by looking. (Outside the box nothing used to be
        // read, and the windows of every grid but one were bare until the camera went over to them.)
        // Something moving against the grid the maps belong to is left out, fading over half a metre a
        // second: the drops would stay where they are while its glass slid through them.
        bool mapsOwn = index >= 0 && abs(ws_sim.w - (float)index) < 0.5;
        float3 mapPos = pos, mapN = nL, mapX = ax, mapY = ay, mapZ = az;
        bool mapsHere = mapsOwn;
        float mapsStill = 1.0;
        float3 mapsFlow = flow;     // the fall the maps were worked out for

        [branch]
        if (!mapsOwn && !terrain && !WS_SKINNED && ws_sim.w > -0.5 && ws_tune.w > 0.5)
        {
            WS_Entry se = ws_entries[(int)(ws_sim.w + 0.5)];
            float3 seCell = float3(
                dot(se.row0.xyz, camRel) + se.row0.w,
                dot(se.row1.xyz, camRel) + se.row1.w,
                dot(se.row2.xyz, camRel) + se.row2.w);
            float3 seScale = max(float3(length(se.row0.xyz), length(se.row1.xyz), length(se.row2.xyz)), 1e-6);
            mapsFlow = ws_entryFlow[(int)(ws_sim.w + 0.5)].xyz;
            mapX = se.row0.xyz / seScale.x;
            mapY = se.row1.xyz / seScale.y;
            mapZ = se.row2.xyz / seScale.z;
            mapPos = seCell / seScale;
            mapN = float3(dot(mapX, geomN), dot(mapY, geomN), dot(mapZ, geomN));
            if (!(all(seCell >= 0.0) && all(seCell < se.box.xyz)))
                mapsStill = saturate(1.0 - (length(flow - mapsFlow) - 0.3) / 0.5);
            mapsHere = mapsStill > 0.0;
        }

        [branch]
        if (mapsHere)
        {
            float3 local = mapPos - ws_simOrigin.xyz;
            float3 off = abs(local - ws_sim.xyz);
            float furthest = max(off.x, max(off.y, off.z));

            // How far each set goes is in ws_sets (0 where there is none), and where the drops have faded out altogether. Mist and grain on the pane need no map: they go on as far as the
            // third set does, whether it is there or not, so that past the drops a pane is still wet glass.
            float scale = ws_setWide.x, reaches = ws_sets.x, begins = 0.0;
            int set = 0, next = ws_sets.y > 0.0 ? 1 : 2;
            if (furthest >= ws_sets.x) { scale = ws_setWide.y; reaches = ws_sets.y; begins = ws_sets.x; set = 1; next = 2; }
            if (furthest >= max(ws_sets.x, ws_sets.y)) { scale = ws_setWide.z; reaches = ws_sets.z; set = 2; next = 3; }
            float inside = saturate((reaches - furthest) / (0.2 * scale));
            float insidePane = saturate((ws_simInfo.y * WS_SIM_SCALES.z - furthest) / (0.2 * WS_SIM_SCALES.z));
            float closeDrops = saturate((ws_sets.w - dist) * ws_setPixel.w);
            // (The shadowed face already includes the rain that got past its roof. forDrops divides out the map's own shadow. Grain needs the absolute exposure.)
            paneShare = exposure * openDrops * insidePane * close * mapsStill;

            [branch]
            if (inside > 0.0 && closeDrops > 0.0)
            {
                // A slight preference among the axes: a pane at exactly 45 degrees, the commonest slant,
                // faces two maps equally, and without this it reads one or the other pixel by pixel.
                float3 facing = abs(mapN) * float3(1.0, 1.03, 1.06);
                float axis = (facing.x >= facing.y && facing.x >= facing.z) ? 0.0 : (facing.y >= facing.z ? 1.0 : 2.0);
                float2 flat = axis < 0.5 ? local.yz : (axis < 1.5 ? local.xz : local.xy);
                float3 mapU = axis < 0.5 ? float3(0, 1, 0) : float3(1, 0, 0);
                float3 mapV = axis > 1.5 ? float3(0, 1, 0) : float3(0, 0, 1);

                // This face's share of the rain the map was given. (A pane that gets all of it shows the map as it is.)
                float3 mapsDown = float3(dot(mapX, mapsFlow), dot(mapY, mapsFlow), dot(mapZ, mapsFlow));
                float along = abs(axis < 0.5 ? mapsDown.x : (axis < 1.5 ? mapsDown.y : mapsDown.z)) / max(length(mapsDown), 1e-3);
                float rainShare = saturate(forDrops / max(WS_Meets(along), 1e-3));
                float less = WS_RainLess(rainShare);

                float pixel = ws_setPixel[set], coarser = ws_setCoarser[set];
                float4 here, alongU, alongV;
                WS_WaterAt(set, flat / (ws_simInfo.x * scale), axis, pixel * coarser / ws_simInfo.x, pixel > WS_SOFT_PIXEL, here, alongU, alongV);

                // On the way out to the edge of this set of maps, pass over to the next one. (Past the last
                // there is nothing to pass to, and the water there has already faded with distance.) It is a long way,
                // and the drops of both sets change size along it: the further out, the lower this set's water stands and
                // the higher the next one's, and a drop that sinks into the glass gets narrower until it is gone. So walking
                // up to a window its large drops shrink, the smallest first, and more and more small ones come up among
                // them. (They used to change from one to the other within a step, each fading at the size it had.)
                // And never where the set inside this one is still passing over to it: a place is read from two sets at most.
                float stays = next < 3 && ws_sets[min(next, 2)] > 0.0 ? saturate((reaches - furthest) / max(min(ws_setWide.w * reaches, reaches - begins), 1e-3)) : 1.0;
                [branch]
                if (stays < 1.0)
                {
                    float pixelNext = ws_setPixel[next], coarserNext = ws_setCoarser[next];
                    float4 hereNext, alongUNext, alongVNext;
                    WS_WaterAt(next, flat / (ws_simInfo.x * ws_setWide[next]), axis, pixelNext * coarserNext / ws_simInfo.x, pixelNext > WS_SOFT_PIXEL, hereNext, alongUNext, alongVNext);
                    // (Where its pixels are of another width, against its drops, what the water rises by over one of them is put into this set's.)
                    if (pixelNext != pixel)
                    {
                        alongUNext = hereNext + (alongUNext - hereNext) * (pixel / pixelNext);
                        alongVNext = hereNext + (alongVNext - hereNext) * (pixel / pixelNext);
                    }
                    float2 sinks = WS_SetSinks(stays);
                    here = float4(max(here.r - sinks.x, hereNext.r - sinks.y), lerp(hereNext.g, here.g, stays), max(here.ba - sinks.x, hereNext.ba - sinks.y));
                    alongU.rba = max(alongU.rba - sinks.x, alongUNext.rba - sinks.y);
                    alongV.rba = max(alongV.rba - sinks.x, alongVNext.rba - sinks.y);
                    inside = lerp(saturate((ws_sets[next] - furthest) / (0.2 * ws_setWide[next])), 1.0, stays);
                }

                here.rba = max(here.rba - less, 0.0);
                alongU.rba = max(alongU.rba - less, 0.0);
                alongV.rba = max(alongV.rba - less, 0.0);

                // Red is the moving drops, alpha the sitting ones, blue the trails drops left. A trail does not stay a clean line
                // as it dries: it parts into beads, sooner where the surface holds it less.
                float grip = lerp(0.03, 0.14, WS_Noise2(flat * (110.0 / (scale * coarser)), 37.0));
                float fromDrops = smoothstep(0.02, 0.07, max(here.r, here.a));
                float fromTrail = smoothstep(grip, grip + 0.05, here.b);
                float mapped = max(fromDrops, fromTrail) * openDrops * smoothstep(0.0, 0.08, forDrops) * inside * closeDrops * mapsStill;

                // The water's slope from how its height changes to the next pixel. A drop's height
                // is drawn in proportion to its size, which makes the slope at its rim 1 for every size.
                // (The wider sets hold larger drops of the same shape, so the same sum serves them.)
                float height = max(max(here.r, here.b), here.a);
                float2 rise = float2(max(max(alongU.r, alongU.b), alongU.a) - height, max(max(alongV.r, alongV.b), alongV.a) - height) / pixel;
                leanL = (mapU * rise.x + mapV * rise.y) * (-0.004 * mapped);

                // That is in the axes of the grid the maps belong to; the rest here is in the axes of
                // the object the pixel is part of.
                if (!mapsOwn)
                {
                    float3 leanW = mapX * leanL.x + mapY * leanL.y + mapZ * leanL.z;
                    leanL = float3(dot(ax, leanW), dot(ay, leanW), dot(az, leanW));
                }

                water = mapped;
                wiped = here.g * smoothstep(0.0, 0.5, rainShare) * inside * closeDrops * mapsStill;
            }
        }

        // There are no stand-in drops any more: every drop drawn is one the simulation holds. (The
        // patterned ones that used to fill in beyond the maps are still in this file, WS_RainDrops,
        // not called.)

        // A thin film of water over the whole surface while it rains: slow, wide ripples that run
        // the way the large drops do. Off unless asked for.
        float film = storm.w * amount;

        [branch]
        if (film > 0.01)
        {
            float2 gone = float2(dot(movedL.xyz, e1), dot(movedL.xyz, e2));
            float2 wide = (st - gone * 0.7) * 7.0;
            float2 fine = (st - gone * 1.3) * 19.0 + 11.3;
            slope += (float2(WS_Noise2(wide, 51.0), WS_Noise2(wide, 52.0)) - 0.5
                + (float2(WS_Noise2(fine, 53.0), WS_Noise2(fine, 54.0)) - 0.5) * 0.5) * (0.3 * film * close);
        }

        // Grain follows the same incident water as the drops, including spray on a lee face.
        // Keep its pre-wipe amount for the even blend over billboards behind this pane.
        float frostHold = ws_more.x > 0.01 ? ws_more.x : 1.0;
        float frostWind = shear * 4.0 / (frostHold * frostHold);
        float grain = frost * paneShare / (1.0 + frostWind * frostWind);
        wiped = pow(saturate(wiped), max(exposure, 0.02));
        float frosted = grain * (1.0 - max(wiped, water));

        [branch]
        if (frosted > 0.01)
        {
            // The grain is about 2 mm across. From more than a few metres that is finer than a pixel
            // and the frost stops reading as frost, so with distance the grain is made coarser: twice
            // as coarse for each doubling of the distance past 2 m (which keeps it in step with the drops, larger on each wider set of maps). It goes in whole steps, each
            // faded into the next, because grain that grew smoothly would swim as the camera moved.
            float2 grainAt = st - float2(dot(movedS.xyz, e1), dot(movedS.xyz, e2)) * 0.5;
            float coarser = log2(max(dist / 2.0, 1.0));
            float step0 = floor(coarser);
            float2 grain0 = grainAt * (520.0 * exp2(-step0));
            float2 grain1 = grain0 * 0.5;
            float2 rough0 = float2(WS_Noise2(grain0, 61.0), WS_Noise2(grain0, 62.0));
            float2 rough1 = float2(WS_Noise2(grain1, 61.0), WS_Noise2(grain1, 62.0));
            slope += (lerp(rough0, rough1, coarser - step0) - 0.5) * (1.1 * frosted);
        }

        extra = float4(max(wiped, water), smoothstep(0.0, 0.15, film) * close, grain, paneShare);

        leanL += e1 * slope.x + e2 * slope.y;
        leanL -= nL * dot(leanL, nL);
        lean = ax * leanL.x + ay * leanL.y + az * leanL.z;
    }

    return water;
}

#endif // core

#ifdef WS_OPAQUE_PASS

// The face of lying snow, the ground's own and what is laid over it alike: x = how light it is here (about 1), y = how
// glossy. Snow throws light back in every direction and has next to no shine of its own: it is matt, the same all over.
// It is not quite one even white: the wind packs it hard in some places and leaves it loose in others, in patches some
// tens of metres across, and packed snow is a shade darker. The difference is a few parts in a hundred, and it is all
// there is: from far enough off a snowfield IS even, and so is this. (No pattern is put in how glossy it is.)
float2 WS_SnowFace(float3 camRel)
{
    float3 p = camRel + WS_CAM_MOD;
    float packed = WS_Noise(p / 64.0, 4.0) * 0.6 + WS_Noise(p / 16.0, 16.0) * 0.4;
    return float2(1.03 - 0.08 * packed, 0.26);
}

// What of a pixel is snow, for the lighting (SnowLight.hlsli): in the one number of the game's picture of surfaces that nothing reads without several samples to a pixel (where it is
// 1, or 0 for what is cut out by a mask). Four bits each: the lower, one more than how much snow of ours lies here, 0 to 14; the upper, how much of the planet's own snow is to be
// seen, 0 to 15, or, on anything but the ground, 15 for a character. Only while the lighting is asked for it: else the number is left as the game has it, to the bit.
static float wsLaidSnow = 0.0, wsLaidOver = 0.0;       // (our snow; and all we lay, dust too, which hides the planet's snow)

void WS_MarkSnow(inout MaterialOutputInterface output, float own, float planets, bool terrain)
{
#ifndef MS_SAMPLE_COUNT
    [branch]
    if (ws_snowLight.w > 0.5 && max(own, planets) > 0.02)
        output.coverage = 1 + (uint)(saturate(own) * 14.0 + 0.5) + 16 * (terrain ? (uint)(saturate(planets) * 15.0 + 0.5) : WS_SKINNED ? 15 : 0);
#endif
}
#include "Ripples.hlsli"
#include "PuddleShore.hlsli"

// How glossy a block's own picture is on the mean, and where that does not tell how much of a metal, for the look of water on metal (PuddleDeck.hlsli): the smallest size of the game's own pictures,
// only read. (Where they are not to be had: the metalness of the place itself.) The ground's materials have none of that name (they are known by what their declarations take in), nor has what is not the game's own material file.
#if defined(WS_OPAQUE_PASS) && defined(PIXEL_UTILS_MATERIALS_H) && !defined(USE_VOXEL_DATA) && !defined(TRIPLANAR_MATERIAL_CONSTANTS)
#ifdef USE_TEXTURE_INDICES
#define WS_OWN_TREAD(p) WS_DECK_TREAD(NormalGlossArrayTexture, TextureSampler, float3(WS_DECK_MARK, (p).custom.texIndices.y))
#define WS_OWN_GLOSS(p) NormalGlossArrayTexture.SampleLevel(TextureSampler, float3((p).custom.texcoord0, (p).custom.texIndices.y), 15.0).w
#define WS_OWN_METAL(p, here) ColorMetalArrayTexture.SampleLevel(TextureSampler, float3((p).custom.texcoord0, (p).custom.texIndices.x), 15.0).w
#else
#define WS_OWN_TREAD(p) WS_DECK_TREAD(NormalGlossTexture, TextureSampler, WS_DECK_MARK)
#define WS_OWN_GLOSS(p) NormalGlossTexture.SampleLevel(TextureSampler, (p).custom.texcoord0, 15.0).w
#define WS_OWN_METAL(p, here) ColorMetalTexture.SampleLevel(TextureSampler, (p).custom.texcoord0, 15.0).w
#endif
#else
#define WS_OWN_TREAD(p) false
#define WS_OWN_GLOSS(p) 0.0
#define WS_OWN_METAL(p, here) (here)
#endif

void WS_Apply(PixelInterface pixel, inout MaterialOutputInterface output, float3 geomNormal, bool terrain)
{
    // Nothing built up anywhere, or a hologram / projection (those carry a negative dither value).
    [branch]
    if (WS_Active(terrain) && pixel.custom_alpha.y >= 0)
    {
        float3 detailN = normalize(output.normal);
        float3 geomN = normalize(geomNormal);
        float3 n = normalize(lerp(geomN, detailN, 0.6));
        float dryGloss = output.gloss, dryAo = output.ao;

        float3 camRel = ReconstructWorldPosition(pixel.screen_position.z, screen_to_uv(pixel.screen_position.xy));

        float3 laid, most, shelter;
        float2 loose;
        WS_Amount(camRel, n, geomN, terrain, laid, most, loose, shelter);

        // (What rain does goes by where the rain lands, which the maps of the grids know only coarsely. Asked only while there is any.)
        float openToRain = 1.0 - shelter.x;
        bool had = false;       // whether that and the puddle here have been taken from the last frame's picture, and the puddle
        float hadPuddle = 0.0;
#ifdef WS_KEEPS_WET
        bool keeps = false;     // whether the next frame is to have them from here
#endif
        [branch]
        if ((terrain || !WS_TEST_RAIN_PATHS) && WS_Watered(WS_wetWhole.y))
        {
            // (And only where the answer comes to anything. It is multiplied by the wet that is held here, and but for that it reaches only the drops that land: on the
            // ground they are let in by how wet it is, on anything else they are left out with "drops on glass only". So where no wet is held and no drops are drawn,
            // dry ground in the rain and the ground of other bodies, nothing is asked, and all that follows comes out as it did.)
            [branch]
            if (max(WS_wetWhole.x, WS_wetWhole.y) > 0.0 || (!terrain && ws_rain.w < 1.5))
            {
#ifdef WS_KEEPS_WET
                keeps = !terrain && ws_groundRow1.w > 1.5;
                [branch]
                if (keeps)
                {
                    float hadOpen;
                    uint found = WS_HadWet(pixel.screen_position.xy, camRel, geomN, hadOpen, hadPuddle);
                    had = found != 0u;
                    keeps = found != 2u;
                    openToRain = found == 1u ? hadOpen : openToRain;
                    hadPuddle = found == 1u ? hadPuddle : 0.0;
                }
#endif
                [branch]
                if (!had)
                    openToRain = WS_OpenToRain(camRel, geomN, terrain, shelter);
            }
            laid.x = WS_wetWhole.x * openToRain;
            most.x = WS_wetWhole.y * openToRain;
        }

        float wet = saturate(laid.x * 1.25);

        // The sky's light does not come indoors. The game's lighting, which is given that light (and the sky to mirror in
        // glossy surfaces), knows nothing of rooms: every floor and wall inside a building mirrored the sky as if it stood
        // in the open, and looked wet. So what is in a sealed room or under cover is marked here as shut in, in the one
        // number the lighting takes for how much light from all round reaches a surface. (ws_wet.z: how much of it is left.)
        // (Under an open roof the rain blows in some way, and there the sky is to be seen too, as high as the rain comes from. The maps have whole cells: a
        // wet floor was cut in two along the line between two of them, bright on the one side and dark on the other.)
        float shut = saturate(shelter.x);
        [flatten]
        if (WS_onlyCovered > 0.5)
            shut *= 1.0 - saturate(openToRain * wet * 2.0);
        if (ws_wet.w > 0.5 && !terrain)
            output.ao *= lerp(1.0, ws_wet.z, shut);

        // The ground is drawn from the planet's record of it, place by place: wet where rain has landed, and (further down)
        // white where snow lies and brown where dust does, whichever of them is falling where the camera is. And by its own
        // up, not the camera's.
        bool mapped = terrain && ws_tune.w > 0.5;
        float3 up = mapped ? WS_UpAt(camRel) : WS_UP;

        // The first part: what water does.
        [branch]
        if ((terrain || !WS_TEST_WET_FINISH) && (mapped || WS_Watered(most.x)))
        {
            // Rain does not cover a surface, it changes it: darker where the material soaks it
            // up, shinier everywhere, with drops on top that catch the light.
            float3 lean;
            float4 extra;
            float open = openToRain * (terrain ? saturate(wet * 4.0) : 1.0);
            // With "drops on glass only" switched on, anything that is not glass skips the drops
            // altogether and keeps only the wet look below.
            float water = 0.0;
            lean = float3(0, 0, 0);

            [branch]
            if (ws_rain.w < 1.5)
                water = WS_Rain(camRel, geomN, terrain, open, 0.0, lean, extra);

            output.base_color *= lerp(1.0, 0.6, wet * (1.0 - saturate(output.metalness)));

            // Wet ground is dark from any distance, but it only shines close to: the shine is the
            // sky mirrored in a film of water, and from far off a hillside's countless small
            // faces mirror it every way at once and it comes to nothing. So on the ground the
            // shine fades out with distance (all there to half of ws_wet.x, gone by the whole
            // of it); the darkening does not. Ships and the like are left as they were.
            float shines = terrain && ws_wet.x > 1.0 ? saturate((ws_wet.x - length(camRel)) / (0.5 * ws_wet.x)) : 1.0;
            // (How glossy a wet surface gets, short of standing water: ws_wet2.z, from a damp sheen to nearly a mirror. Wet rock
            // and earth are dark, not bright: it is the puddles that mirror the sky. And on the ground the drops are not drawn
            // glossier than the wet ground is; a hillside is not a pane of glass, and with every drop on it as glossy as water
            // a wet mountain mirrored the sky like polished metal.)
            float sheen = ws_wet2.w > 0.5 ? lerp(0.35, 0.86, saturate(ws_wet2.z)) : 0.75;
            output.gloss = lerp(output.gloss, max(output.gloss, sheen), wet * shines);
            output.gloss = lerp(output.gloss, terrain ? max(output.gloss, sheen) : 0.96, water * shines);
            output.normal = normalize(detailN + lean * 0.9);

            // Puddles. Water runs off a slope and stands on the flat: where the ground is nearly
            // level and has had enough rain, hollows fill, a few at first and more and larger
            // the wetter it gets, and dry out again last. Where the hollows are is a pattern
            // fixed to the ground (lumps of three metres with smaller ones on them). A puddle
            // is flat water: level whatever the ground under it does, as glossy as water gets,
            // and darker than wet earth. That is what the sky is seen mirrored in.
            //
            // On a grid too: a deck, a roof, the flat top of a block. There the face has to be very
            // nearly level, as a built floor is: within about three degrees of it in full, and none
            // past six (a base set down by eye is seldom dead level, and that much is forgiven;
            // anything more is a slope, and water runs off it). The pattern is fixed to the grid,
            // so the puddles stay where they are on a ship that moves.
            if (ws_wet.y > 0.001 && wet > 0.05)
            {
                float flat = dot(geomN, up);
                // (On the ground as on a deck, only where it is very nearly level: in full within about four degrees, none
                // past eight. Water does not stand on the side of a hill. It used to be allowed out to some twenty degrees,
                // and whole slopes were dotted with pools.)
                float level = terrain ? saturate((flat - 0.9903) / 0.0073) : saturate((flat - 0.9945) / 0.004);
                [branch]
                if (ws_shore.w > 0.5 && !WS_SKINNED)
                {
                    [branch]
                    if (level > 0.0 && (!had || hadPuddle > 0.0))
                    {
                        // (How open it is, by the steps it is kept in for the next frame: the water's edge goes by it so finely that it stood a finger's breadth elsewhere in
                        // every second frame near a roof's edge, when the one was worked out and the next taken over.)
                        float even = terrain ? 1.0 : round(openToRain * 255.0) / (255.0 * max(openToRain, 1e-3));
                        WS_ownGloss = WS_OWN_GLOSS(pixel);
#ifdef WS_DECK_TREAD
                        WS_ownTread = WS_OWN_TREAD(pixel);
#endif
                        [branch]
                        if (!terrain && WS_ownGloss <= WS_DECK_GLOSS)
                            WS_ownMetal = WS_OWN_METAL(pixel, output.metalness);
                        WS_Shore(camRel, geomN, detailN, up, terrain, level, saturate(laid.x * 1.25 * even), openToRain, dryGloss, dryAo, had, hadPuddle, output);
                    }
                }
                else if (had ? hadPuddle > 0.0 : level > 0.0)
                {
                    float puddle = hadPuddle;
                    [branch]
                    if (!had)
                    {
                        float3 ground = camRel + WS_CAM_MOD;
                        if (!terrain)
                        {
                            float3 gx, gy, gz;
                            int which;
                            WS_RainFrame(camRel, false, ground, gx, gy, gz, which);
                        }

                        // (How big: ws_wet2.x. The pattern has to come round again in the 256 m the place is counted in, so its
                        // lumps are a whole number to that length: the nearest such size to the one asked for.)
                        float lumps = ws_wet2.w > 0.5 ? clamp(round(80.0 / max(ws_wet2.x, 0.05)), 4.0, 640.0) : 80.0;
                        float hollows = 0.65 * WS_Noise(ground * (lumps / 256.0), lumps) + 0.35 * WS_Noise(ground * (lumps / 64.0), lumps * 4.0);
                        // (How much of the flat they come to cover at the wettest: ws_wet2.y. How soon, as the ground wets: ws_wet.y.)
                        float most = ws_wet2.w > 0.5 ? lerp(0.86, 0.2, saturate(ws_wet2.y)) : 0.38;
                        float fills = lerp(0.86, most, saturate(wet * ws_wet.y));
                        // (Not faded with the shine of wet ground: a puddle is flat, so it mirrors the sky
                        // from any distance, which a rough wet hillside does not. It is only left out
                        // where a puddle has become too small on the screen to draw, a kilometre or so off.)
                        puddle = smoothstep(fills, fills + 0.05, hollows) * level * saturate((1200.0 - length(camRel)) / 600.0);
                        hadPuddle = puddle;
                    }
                    output.base_color *= lerp(1.0, terrain ? 0.55 : 0.85, puddle);      // (earth darkens as it soaks; paint and steel under water hardly do)
                    // (No glossier than the drops are, 0.96. At 0.985 the game's own lamps made a highlight in a puddle too bright
                    // for its picture to hold, and its bloom spread the broken pixel into black boxes that flashed on the screen.)
                    output.gloss = lerp(output.gloss, 0.96, puddle);
                    output.normal = normalize(lerp(output.normal, up, puddle * 0.97));
                    output.ao = lerp(output.ao, 1.0, puddle * 0.5);
                    [branch] if (ws_ripples.x > 0.0 && puddle > 0.02 && openToRain > 0.02)
                        WS_RainRings(camRel, up, terrain, puddle, openToRain, output.normal, output.gloss);
                }
            }
        }

#ifdef WS_KEEPS_WET
        [branch]
        if (keeps)
            WS_KeepWet(camRel, geomN, openToRain, hadPuddle);
#endif

        // The second part: the snow and dust lying over that, hiding it. On the ground they lie where they have fallen, where
        // it is not too steep for them. (The specks there go by how much lies, being the ragged edge of a cover and not flakes
        // blown against a wall.)
        float2 lies = laid.yz;
        if (mapped)
        {
            lies = WS_landNow.yz * WS_Holds(camRel, geomN);
            [branch]
            if (ws_landAt2.w > 0.0 && lies.x > 0.002)
                lies.x *= 1.0 - WS_Bare(camRel);
            loose = lies;
        }

        [branch]
        if ((terrain || !WS_TEST_LAYERS) && (max(lies.x + lies.y, loose.x + loose.y) > 0.002 || (WS_DebugView() && !mapped)))
        {
            // Creases and recesses fill first.
            float crevice = 1.0 - saturate(output.ao);

            // (Snow on the ground is as bright as the ground's own snow is set to be, and has its face: the two are the same stuff. So is what lies on a block or on
            // somebody: WS_SnowLaid.)
            float3 snowFace = float3(0, 0, 0);
            if (mapped && ws_wet2.w > 0.5)
                snowFace = float3(min(ws_wet2.w, 2.2), WS_SnowFace(camRel));
            else if (!terrain)
                snowFace = WS_SnowLaid();
#ifdef WS_MARK_FOLIAGE
            // (Trees and shrubs keep the table's: far ones are pictures of trees that nothing is laid on, and near ones would stand out against them.)
            if (wsLocalPlant)
                snowFace = float3(0, 0, 0);
#endif

            float3 layerColor;
            float layerGloss;
            float opacity = WS_Layer(camRel, n, lies, loose, wet, shelter, crevice, snowFace, layerColor, layerGloss);

            wsLaidOver = opacity;
            wsLaidSnow = opacity * (1.0 - WS_DustShare(lies));

            output.base_color = lerp(output.base_color, layerColor, opacity);
            output.metalness = lerp(output.metalness, 0.0, opacity);
            output.gloss = lerp(output.gloss, layerGloss, opacity);
            output.emissive = lerp(output.emissive, 0.0, opacity * 0.85);
            output.ao = lerp(output.ao, 1.0, opacity * 0.5);
            // A settled layer hides the surface detail underneath it.
            output.normal = normalize(lerp(normalize(output.normal), geomN, opacity * 0.7));
        }
    }
}

// ---- The ground fault view (/ws ground <1 to 5>, and Settings > Finding faults in the menu) ------------------------
//
// Snow a storm laid on far mountains was sometimes not drawn at all, and there are a dozen separate things that can
// leave a piece of ground bare whose store holds snow: this shader never ran on it, the plugin's buffer is not reaching
// it, it failed the test for being this planet's ground, there is no record of the planet, the record holds nothing there
// because nothing is coming down on it, or it was taken off by the slope, or it came in under the cover rule. From the look
// of the ground they cannot be told apart. Here each is given a flat colour of its own, on terrain only, in place of the
// ground's own colour. (There were two flat squares of ground round the camera once, with rims, and a fade by distance: five
// more ways for snow to go missing.)
//
// It does not go through WS_Active or WS_Amount, and it is not the switch for the sealed-room view (ws_misc.x): that
// one wakes the plugin's tracking of the scene, and the commonest of these faults was there only while the tracking was
// asleep. This one changes nothing but the colour, so what it shows is the state as it really is.
//
// Which view is asked for comes two ways: in the plugin's buffer, and in the frame constants the game itself sends,
// which reach a shader even when the plugin's buffer does not. (There it rides in the amount that is only used when
// the buffer is missing, as a number below nothing: a build of this shader from before the view takes that as none.)
float WS_GroundView()
{
    return ws_tune.w > 0.5 ? ws_groundRow0.w : max(-WS_FALLBACK_AMOUNT, 0.0);
}

// Lines along the edges of the record's cells, drawn dark: about two pixels wide however far off (by the distance, and
// not by how the place changes from pixel to pixel, which cannot be asked inside a branch), and never much of a cell.
float3 WS_GroundLines(float3 colour, float2 at, float2 cell, float dist)
{
    float2 edge = min(frac(at), 1.0 - frac(at)) * cell;
    float2 wide = min(max(dist * 0.0015, 0.05), cell * 0.08);
    return any(edge < wide) ? colour * 0.2 : colour;
}

// Three amounts in flat colours: snow red, rain or wet green, dust blue, mixed where there is more than one. Any amount at
// all shows plainly, and more is brighter; grey where there is nothing.
float3 WS_GroundAmounts(float3 held)
{
    float3 lit = step(0.002, held) * (0.2 + 0.8 * saturate(held));
    return dot(lit, 1.0) > 0.0 ? lit.yxz : float3(0.12, 0.12, 0.12);
}

void WS_GroundShow(PixelInterface pixel, inout MaterialOutputInterface output, float3 geomNormal, float view)
{
    float3 camRel = ReconstructWorldPosition(pixel.screen_position.z, screen_to_uv(pixel.screen_position.xy));
    float3 geomN = normalize(geomNormal);
    float dist = length(camRel);
    bool fed = ws_tune.w > 0.5;
    bool planet = ws_planet.w > 0.0;
    bool here = planet && distance(camRel, ws_planet.xyz) < ws_planet.w;

    // (In every view: the plugin's buffer is not reaching this shader, so none of the rest can be said.)
    float3 shown = float3(1.0, 0.0, 1.0);

    [branch]
    if (fed && view < 1.5)
    {
        // 1, did the layer run here and was this ground let through: yellow = the ground is switched off in the settings,
        // blue = left out as a projection (the dither number is below nothing), grey = no planet has been given out
        // (radius 0), red = a planet has, and this ground is not within its reach, green = let through; dark green = let
        // through, but the plugin holds nothing anywhere just now and the layer is not being run.
        if (ws_misc.z < 0.5)
            shown = float3(1.0, 0.85, 0.0);
        else if (pixel.custom_alpha.y < 0)
            shown = float3(0.05, 0.1, 1.0);
        else if (!planet)
            shown = float3(0.35, 0.35, 0.35);
        else if (!here)
            shown = float3(1.0, 0.03, 0.03);
        else
            shown = ws_misc.w > 0.001 ? float3(0.05, 0.9, 0.1) : float3(0.02, 0.3, 0.04);
    }
    else if (fed)
    {
        float3 from = camRel - ws_planet.xyz;
        float3 held = WS_Landed(camRel);

        // (In each of the views below: purple = there is no record of this ground.)
        if (ws_flat.w < 0.5 || !planet)
        {
            shown = float3(0.35, 0.08, 0.55);
        }
        else if (view < 2.5)
        {
            // 2, which level of the record this ground is read from: orange = the whole planet's cells, deep blue = the first of
            // the finer levels round the camera, light blue = the next, and between two where one goes over into the other; with
            // the edges of the cells drawn dark, of whichever level counts for most.
            float2 bearing = WS_Bearing(from);
            int mostly = 0;
            shown = float3(1.0, 0.45, 0.03);
            [loop]
            for (int level = 1; level <= min((int)(ws_near.x + 0.5), WS_NEAR_MOST); level++)
            {
                float counts = WS_NearCounts(level, WS_CellsAt(level, bearing));
                shown = lerp(shown, level == 1 ? float3(0.03, 0.16, 0.9) : level == 2 ? float3(0.1, 0.65, 1.0) : float3(0.6, 0.9, 1.0), counts);
                mostly = counts > 0.5 ? level : mostly;
            }

            float2 cell = float2(6.28318531 * length(from.xz) / max(ws_lies.x, 1.0), 3.14159265 * length(from) / max(ws_lies.y, 1.0)) * exp2(-2.0 * mostly);
            shown = WS_GroundLines(shown, WS_CellsAt(mostly, bearing), cell, dist);
        }
        else if (view < 3.5)
        {
            // 3, what the record holds here, before the planet test, the slope or the cover rule.
            shown = WS_GroundAmounts(held);
        }
        else if (view < 4.5)
        {
            // 4, what took stored snow away, a colour to each: red = the planet test, blue = the slope, cyan = the cover rule
            // (the amount is too thin for it, with nothing else much to blame); white = it is drawn, and between white and a
            // colour, drawn in part. Grey = the record holds no snow here.
            if (held.y <= 0.002)
            {
                shown = float3(0.12, 0.12, 0.12);
            }
            else if (!here)
            {
                shown = float3(1.0, 0.03, 0.03);
            }
            else
            {
                float slope = WS_Holds(camRel, geomN).x;
                float lying = held.y * slope;

                // (The cover is asked of the layer itself, as WS_Apply asks it: once for what is left, once for what was stored.)
                float3 n = normalize(lerp(geomN, normalize(output.normal), 0.6));
                float crevice = 1.0 - saturate(output.ao);
                float3 none = float3(0.0, 0.0, 0.0);
                float3 layerColor;
                float layerGloss;
                float drawn = 0.0;
                if (lying > 0.002)
                    drawn = WS_Layer(camRel, n, float2(lying, 0.0), float2(lying, 0.0), 0.0, none, crevice, none, layerColor, layerGloss);
                float alone = WS_Layer(camRel, n, float2(held.y, 0.0), float2(held.y, 0.0), 0.0, none, crevice, none, layerColor, layerGloss);

                float3 blame = alone >= 0.05 && slope <= 0.98 ? float3(0.05, 0.15, 1.0) : float3(0.0, 0.9, 0.9);
                shown = lerp(blame, float3(1.0, 1.0, 1.0), saturate(drawn));
            }
        }
        else if (ws_lies.z < 0.5)
        {
            // 5, what is coming down on the ground now, as the record takes it. Brown: that is not there to be read.
            shown = float3(0.3, 0.17, 0.04);
        }
        else
        {
            shown = WS_GroundAmounts(WS_RecordAt(WS_Falling, (int)(ws_near.y + 0.5), (int)(ws_near.z + 0.5), from, 0.5));
        }
    }

    // A flat matt colour: the ground's shape is left as it is, so the lie of the land can still be read under it.
    output.base_color = shown;
    output.metalness = 0.0;
    output.gloss = 0.05;
    output.emissive = 0.0;
    output.ao = 1.0;
}

void WS_ApplyOverlay(PixelInterface pixel, inout MaterialOutputInterface output, float3 geomNormal)
{
    [branch] if (WS_TEST_OBJECTS) return;
    WS_Apply(pixel, output, geomNormal, false);
    WS_MarkSnow(output, wsLaidSnow, 0.0, false);
}

// (Called after that one. `snow`: how much of the ground here is of a material that is snow, as the plugin has marked them, SnowGround.cs. Not by its colour, which ice and pale rock
// have as well.)
void WS_MarkGround(inout MaterialOutputInterface output, float snow)
{
    WS_MarkSnow(output, wsLaidSnow, snow * (1.0 - wsLaidOver), true);
}

void WS_ApplyTerrain(PixelInterface pixel, inout MaterialOutputInterface output, float3 geomNormal)
{
    // The ground fault view, while one is asked for, in place of everything else that is done to the ground here. (Off,
    // which is nearly always, it is this one test of a number the shader has already been sent.)
    [branch] if (WS_TEST_TERRAIN) return;
    float groundView = WS_GroundView();

    [branch]
    if (groundView > 0.5)
    {
        WS_GroundShow(pixel, output, geomNormal, groundView);
        return;
    }

    // The game's own snow, the snow that is part of the planet's ground: how bright it is can be set (ws_wet2.w, which
    // is 1 for as it is). Its own colour is a dull light grey, a good deal darker than snow is, and beside cloud lit as
    // cloud really is it looks dirty. What counts as snow is ground that is pale and has next to no colour: that is the
    // snow and the ice, and not rock, sand or grass. Only its colour is changed, not how it is lit: so it cannot be made
    // whiter than white, and in the low sun near the poles it is still in low sun.
    //
    // And it is given the same face as the snow that is laid over the ground here, so the two are one snow: see WS_SnowFace.
    if (ws_tune.w > 0.5 && ws_wet2.w > 0.5)
    {
        float3 own = output.base_color;
        float pale = dot(own, float3(0.3, 0.5, 0.2)), most = max(own.r, max(own.g, own.b)), least = min(own.r, min(own.g, own.b));
        float snowy = smoothstep(0.30, 0.55, pale) * saturate(1.0 - (most - least) / max(most, 0.01) * 4.0);
        [branch]
        if (snowy > 0.01)
        {
            float3 camRel = ReconstructWorldPosition(pixel.screen_position.z, screen_to_uv(pixel.screen_position.xy));
            float2 face = WS_SnowFace(camRel);
            // (Up to 2.2 times goes into its colour, which takes the game's grey snow to white. What is asked for beyond that
            // is given by the lighting, which lights what is white and colourless that many times brighter.)
            output.base_color = saturate(own * lerp(1.0, min(ws_wet2.w, 2.2) * face.x, snowy));
            output.gloss = lerp(output.gloss, face.y, snowy * 0.85);
            output.metalness = lerp(output.metalness, 0.0, snowy);
        }
    }

    WS_Apply(pixel, output, geomNormal, true);
}

#else

void WS_ApplyOverlay(PixelInterface pixel, inout MaterialOutputInterface output, float3 geomNormal)
{
}

void WS_ApplyTerrain(PixelInterface pixel, inout MaterialOutputInterface output, float3 geomNormal)
{
}

void WS_MarkGround(inout MaterialOutputInterface output, float snow)
{
}

#endif

#endif // WS_OVERLAY_HLSLI

// ---------------------------------------------------------------------------------------------
// Second part: glass panes. The patched Transparent/OIT/Globals.hlsli defines WS_GLASS_PART
// and includes this file again, at a point where the game's lighting and shadow functions
// are available. Glass is drawn already lit and blended, so the layer has to be lit here
// and laid over the pane's own colour, with the pane made opaque where it is covered.
// ---------------------------------------------------------------------------------------------
#if defined(WS_GLASS_PART) && defined(WS_GLASS_PASS) && !defined(WS_GLASS_PART_DONE)
#define WS_GLASS_PART_DONE

// `color` is the pane as the game has shaded it: rgb and how opaque it is.
// `weight` scales how much this pixel counts when the game mixes everything see-through that
// lies along the same line of sight. The game does not sort those by distance; it takes a
// weighted average. A covered pane is meant to hide what is behind it (smoke, storm
// billboards, other panes), so it is given a much larger say.
void WS_ApplyGlass(PixelInterface pixel, inout float4 color, out float weight)
{
    weight = 1.0;

    // Nothing built up anywhere, or a hologram / projection (those carry a negative dither value).
    [branch]
    if (!WS_TEST_GLASS && WS_Active(false) && pixel.custom_alpha.y >= 0)
    {
        float3 n = normalize(pixel.custom.normal);
        float3 camRel = ReconstructWorldPosition(pixel.screen_position.z, screen_to_uv(pixel.screen_position.xy));

        // WS_Rain returns zero for every channel outside its range. During pure
        // rain we can skip even the two grid lookups. Older feeds set w to 1.
        bool inRainRange = length(camRel) < WS_RAIN_RANGE;
        [branch]
        if (!inRainRange && ws_tune.w > 0.5 && ws_loose.w > 1.5 && !WS_DebugView())
            return;

        // A window pane is thin and see-through, so what has settled on its far side shows too:
        // from indoors you see the back of the snow on the outside of the window. For a pane,
        // work the amount out for both sides and draw whichever side has more.
        //
        // Only for a real pane, though (the plugin marks the cells of window blocks and cockpit
        // canopies). Plenty of other blocks have glass on their room side: a ceiling light's
        // diffuser, the inner window of an inset terrarium. Behind that glass is the block's own
        // insides, not the weather, so its far side must not count.
        float3 laidNear, mostNear, shelterNear;
        float2 looseNear;
        WS_Amount(camRel, n, n, false, laidNear, mostNear, looseNear, shelterNear);

        float3 laidFar = float3(0, 0, 0);
        float3 mostFar = float3(0, 0, 0);
        float2 looseFar = float2(0, 0);
        float3 shelterFar = float3(0, 0, 0);

        [branch]
        if (shelterNear.z > 0.5)
            WS_Amount(camRel, -n, -n, false, laidFar, mostFar, looseFar, shelterFar);

        // The first part: water on the pane.
        [branch]
        if (inRainRange && WS_Watered(max(mostNear.x, mostFar.x)))
        {
            // For rain, which side counts must not hang on which has the deeper build-up: the two are
            // often all but equal, the answer then changed from frame to frame, and with it whether
            // the pane was in the rain at all, so its drops flickered on and off. Rain is on the side
            // the weather can reach: the less sheltered one, and between two alike, the one facing
            // the fall.
            float openNear = 1.0 - shelterNear.x, openFar = 1.0 - shelterFar.x;
            bool farSide = shelterNear.z > 0.5 && (abs(openFar - openNear) > 0.1 ? openFar > openNear : dot(n, ws_flowGround.xyz) > 0.0);
            float3 side = farSide ? -n : n;
            float3 shelter = farSide ? shelterFar : shelterNear;

            // That is of the cells of the grid, with a roof straight above. What really stands in the way of the rain is asked of this pane itself, where it is known.
            WS_pane = WS_PaneKept(camRel, n);
            shelter.x = lerp(shelter.x, 1.0 - WS_pane.y, WS_pane.z);

            // Rain on glass. Water has no colour of its own; what shows is the scene behind the
            // pane, changed by the water on it in three ways:
            //   drops  each is a small lens: the scene taken from a little to one side, further
            //          the steeper the drop's surface. Small drops are steeper, so a bright light
            //          behind the pane scatters into sparkles in the specks around it.
            //   frost  fine, rough grain over the wet pane breaks the view up, like frosted glass.
            //   film   (off unless asked for) a thin sheet of water running over the pane warps
            //          the whole view in slow, wide ripples.
            //   mist   the pane between drops is fogged with droplets too fine to see: the view
            //          is dimmed and blurred there, and a drop, its streak and the path it has
            //          just swept are clear windows through it.
            // On top come the sky mirrored in the water and the sun's glint.
            float3 lean;
            float4 extra;
            float water = WS_Rain(camRel, side, false, 1.0 - shelter.x, ws_simInfo.w, lean, extra);

            // The game hands the glass shader the finished picture of everything solid, and its
            // depth. One of its two ways of drawing glass (the one used for the ship you are
            // seated in) does not; the plugin binds them there itself. Should neither have
            // happened, the picture reads as empty, and only drops are drawn, without a view
            // through them, instead of black.
            float2 size;
            TextureRefraction.GetDimensions(size.x, size.y);
            bool hasScene = size.x > 1.0;

            // Both effects share the water map's reach and this face's incoming rain. Never
            // extend a trace of grain on one exposed window to the whole ship.
            float mistFace = hasScene ? saturate(WS_Storm().z) * saturate(ws_more.w) * extra.w : 0.0;
            float mist = mistFace * (1.0 - extra.x);
            float film = hasScene ? extra.y : 0.0;
            float frost = hasScene ? smoothstep(0.0, 0.1, extra.z * (1.0 - extra.x)) : 0.0;

            // How much of this pixel the water takes over from the bare pane.
            float cover = saturate(max(max(water, frost), max(mist, film)));

            // The game does not draw see-through things in order of distance; it mixes all that lie
            // along a line of sight by weight. Where the water takes over the pane, a billboard behind
            // it (thruster flame, drill dust, a storm wall) is mostly lost; where it does not, the
            // billboard shows in full. With mist cleared in streaks, that printed the streaks onto
            // every billboard behind the glass, in reverse. So a pane that has mist, frost or film
            // anywhere on it is taken over by the same share all over, wiped paths included: the
            // billboard then shows evenly through it, dimmed, and the streaks are only in the mist.
            float wholePane = max(max(mistFace, smoothstep(0.0, 0.1, extra.z)), film);
            float even = hasScene ? 0.65 * wholePane : 0.0;
            cover = max(cover, even);

            [branch]
            if (cover > 0.001)
            {
                float paneDepth = linearize_depth(pixel.screen_position.z, frame_.Environment.projection_matrix);
                float3 view = normalize(get_camera_position() - pixel.custom.positionw);

                float3 wetPane = color.rgb;
                float solid = saturate(color.a + 0.3);

                [branch]
                if (hasScene)
                {
                    // Where the bent line of sight lands on screen.
                    float2 uv = pixel.screen_position.xy / size;
                    float3 shifted = camRel - lean * (0.09 * WS_RainTune().z * length(camRel));
                    float4 clipHere = mul(float4(camRel, 1), frame_.Environment.view_projection_matrix);
                    float4 clipBent = mul(float4(shifted, 1), frame_.Environment.view_projection_matrix);
                    float2 bend = (clipBent.xy / max(clipBent.w, 1e-4) - clipHere.xy / max(clipHere.w, 1e-4)) * float2(0.5, -0.5);
                    float2 uvLow = 0.5 / size;
                    float2 uvHigh = (frame_.Screen.resolution - 0.5) / size;
                    float2 uvBent = clamp(uv + bend * frame_.Screen.resolution / size, uvLow, uvHigh);

                    // Never pull in something that stands in front of the pane (depths are negative,
                    // nearer is larger).
                    float bentDepth = linearize_depth(TextureDepth.SampleLevel(PointSampler, uvBent, 0), frame_.Environment.projection_matrix);
                    if (bentDepth > paneDepth + 0.05)
                        uvBent = uv;

                    float3 behind = TextureRefraction.SampleLevel(LinearSampler, uvBent, 0).rgb;

                    // Mist: the same view blurred (six more looks in a ring around it), a little
                    // dimmer, with a little of the daylight scattered back.
                    float fog = mist * (1.0 - water);

                    [branch]
                    if (fog > 0.01)
                    {
                        static const float2 ring[6] =
                        {
                            float2(0.866, 0.5), float2(0.0, 1.0), float2(-0.866, 0.5),
                            float2(-0.866, -0.5), float2(0.0, -1.0), float2(0.866, -0.5)
                        };

                        float2 spread = frame_.Screen.resolution.y * 0.009 / size;
                        float3 blurred = behind;

                        [unroll]
                        for (int tap = 0; tap < 6; tap++)
                            blurred += TextureRefraction.SampleLevel(LinearSampler, clamp(uvBent + ring[tap] * spread, uvLow, uvHigh), 0).rgb;

                        float3 daylight = AmbientDiffuse(side, GetAmbientFarFactor(-paneDepth)) * frame_.Light.ambientDiffuseFactor;
                        behind = lerp(behind, blurred * (0.88 / 7.0) + daylight * 0.05, fog);
                    }

                    // Seen through the pane as well as the water, and darker towards a drop's rim,
                    // where the light is turned too far aside to reach the eye.
                    float rim = smoothstep(0.55, 1.0, saturate(length(lean))) * water;
                    wetPane = (behind * (1.0 - color.a) + color.rgb) * lerp(1.0, 0.8, rim);
                    solid = 1.0;
                }
                else
                {
                    cover = water;
                }

                // Mirror and glint only on the side the water is on: all of it on a drop, a
                // little on the film.
                [branch]
                if (dot(side, view) > 0.0)
                {
                    float3 dropN = normalize(side + lean * 0.9);
                    float ambientFar = GetAmbientFarFactor(-paneDepth);
                    float shadow = CalculateShadow(pixel.custom.positionw, 1);

                    // Water mirrors little of the sky face on and nearly all of it at a glancing angle.
                    float3 mirrored = 2.0 * dot(dropN, view) * dropN - view;
                    mirrored.x = -mirrored.x;   // the game's sky maps are flipped this way
                    float glance = 1.0 - saturate(dot(dropN, view));
                    float glance2 = glance * glance;
                    float3 shine = SampleIBL(mirrored, frame_.Light.SkipIBLevels + 0.5, ambientFar) * (0.02 + 0.98 * glance2 * glance2 * glance);
                    shine += MainDirectionalLightT(float4(0, 0, 0, 1), float4(1, 1, 1, 1), 0.92, dropN, view).rgb * shadow;
                    wetPane += shine * saturate(water + 0.25 * film);
                }

                // Glints from lamps: the suit light and the lighting blocks close by. The game never
                // lights glass with these, so the plugin hands over a few.
                //
                // A drop shows a lamp the same way it shows the world behind the pane: the line of
                // sight is bent by the water's tilt (the same tilt, the same amount, the same
                // Distortion setting), and where the bent line points at the lamp, the lamp is seen.
                // A lamp on the viewer's side of the pane is looked for at its mirror image in the
                // pane, as if its reflection were a light behind the glass. So a glint sits at one
                // spot inside a drop and slides across it as the eye or the lamp moves; flat water
                // bends nothing and shows a lamp only where its reflection in the pane would be.
                // No shadows (a lamp behind a wall still glints). Up close only: further out the
                // drops are too coarse to hold a point of light.
                float glintNear = saturate((8.0 - length(camRel)) / 4.0);

                [branch]
                if (ws_more.y > 0.5 && water + film > 0.01 && glintNear > 0.0)
                {
                    // (Three times the bend the picture behind gets: a lamp is a point, and at the
                    // same bend only the few drops right at its reflection caught it.)
                    float3 sight = normalize(camRel - lean * (0.27 * WS_RainTune().z * length(camRel)));
                    float eyeSide = dot(side, -camRel);

                    float3 glints = float3(0, 0, 0);
                    int lamps = min((int)(ws_more.y + 0.5), 8);

                    [loop]
                    for (int lamp = 0; lamp < lamps; lamp++)
                    {
                        WS_Light source = ws_lights[lamp];

                        // How much of the lamp's light reaches this spot of the pane.
                        float3 to = source.place.xyz - camRel;
                        float away = length(to);
                        float3 toward = to / max(away, 1e-3);
                        float reach = saturate(1.0 - away / max(source.place.w, 0.01));
                        float beam = source.color.w > -0.5 ? smoothstep(source.color.w, source.color.w + 0.12, dot(-toward, source.aim.xyz)) : 1.0;

                        // Where the lamp is seen: itself if it is beyond the pane, its mirror image if not.
                        float lampSide = dot(side, to);
                        float3 seenAt = source.place.xyz;
                        if (lampSide * eyeSide > 0.0)
                            seenAt -= side * (2.0 * lampSide);

                        // How nearly the bent line of sight points at it, against how large it looks.
                        float far = max(length(seenAt), 1e-3);
                        float wide = source.aim.w > 0.0 ? source.aim.w : clamp(0.16 / far, 0.01, 0.09);
                        float off = 2.0 * (1.0 - dot(sight, seenAt / far));
                        float spark = exp(-off / (wide * wide));

                        glints += source.color.rgb * (reach * reach * beam * spark);
                    }

                    wetPane += glints * (10.0 * ws_more.z * glintNear * saturate(water + 0.25 * film));
                }

                color.rgb = lerp(color.rgb, wetPane, cover);
                color.a = lerp(color.a, solid, cover);
                weight = lerp(1.0, 8.0, water);
            }
        }

        // The second part: snow and dust lying on it, over the water, on whichever side has more of them.
        bool farCover = laidFar.y + laidFar.z > laidNear.y + laidNear.z;
        float2 lies = farCover ? laidFar.yz : laidNear.yz;
        float2 loose = farCover ? looseFar : looseNear;
        float3 coverSide = farCover ? -n : n;
        float3 layerColor = float3(0, 0, 0);
        float layerGloss = 0.0;
        float opacity = 0.0;    // how much of the pane it hides

        [branch]
        if (max(lies.x + lies.y, loose.x + loose.y) > 0.002 || WS_DebugView())
            opacity = WS_Layer(camRel, coverSide, lies, loose, saturate((farCover ? laidFar.x : laidNear.x) * 1.25), farCover ? shelterFar : shelterNear, 0.0, WS_SnowLaid(), layerColor, layerGloss);

        [branch]
        if (opacity > 0.001)
        {
            // Light the layer with the same ambient, sun and shadow terms the pane uses, for the
            // side of the pane it lies on.
            float linearDepth = linearize_depth(pixel.screen_position.z, frame_.Environment.projection_matrix);
            float ambientFar = GetAmbientFarFactor(-linearDepth);
            float3 view = normalize(get_camera_position() - pixel.custom.positionw);
            float shadow = CalculateShadow(pixel.custom.positionw, 1);

            float4 albedo = float4(layerColor, 1);
            float3 lit = AmbientDiffuseT(albedo, coverSide, ambientFar).rgb * frame_.Light.ambientDiffuseFactor;
            lit += MainDirectionalLightT(albedo, float4(0, 0, 0, 0), layerGloss, coverSide, view).rgb * shadow;

            // (And what is set beyond white, which the lighting gives to all other snow by its colour: WS_SnowBoost. Glass is lit here.)
            if (ws_wet2.w > 2.2)
            {
                float most = max(layerColor.r, max(layerColor.g, layerColor.b)), least = min(layerColor.r, min(layerColor.g, layerColor.b));
                lit *= lerp(1.0, ws_wet2.w / 2.2, smoothstep(0.86, 0.97, dot(layerColor, float3(0.3, 0.5, 0.2))) * saturate(1.0 - (most - least) / max(most, 0.01) * 6.0));
            }

            // Seen from behind, through the layer and the glass: the same light, a good deal dimmer.
            if (dot(coverSide, view) < 0.0)
                lit *= 0.55;

            color.rgb = lerp(color.rgb, lit, opacity);
            color.a = lerp(color.a, 1.0, opacity);
            weight = lerp(weight, 48.0, opacity);
        }
    }
}

#endif
