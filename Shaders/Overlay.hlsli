// Weather Surfaces overlay.
//
// Included by the plugin's patched copies of
//   Geometry/Materials/PixelUtilsMaterials.hlsli   (blocks, characters, tools)
//   Geometry/TriplanarSampling.hlsli               (terrain)
//   Transparent/OIT/Globals.hlsli                  (glass panes; second part of this file)
// It runs after a surface's vanilla textures, skin and paint colour have been resolved, and
// blends a snow or dust layer on top. Nothing about the surface itself is changed: with
// nothing built up the output is exactly the vanilla result.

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
    float4 depthPos;    // build-up on the +X, +Y, +Z sides of the object's own frame
    float4 depthNeg;    // build-up on the -X, -Y, -Z sides
};

// The plugin's own buffer and texture (ShelterFeed.cs), in slots the game does not use.
// When they are not bound everything here reads zero and the simple fallback is used.
// New fields go at the END (see ShelterFeed.cs).
cbuffer WS_Extra : register(b12)
{
    float4 ws_tune;         // x = scatter, y = probe distance in cells, z = number of entries, w = 1 when this buffer is fed
    float4 ws_misc;         // x = debug view, y = sealed-room test on, z = terrain on, w = deepest build-up anywhere
    float4 ws_groundRow0;   // world direction -> ground frame (east, up, north)
    float4 ws_groundRow1;
    float4 ws_groundRow2;
    float4 ws_groundPos;    // ground build-up, + sides
    float4 ws_groundNeg;    // ground build-up, - sides
    WS_Entry ws_entries[8];
    float4 ws_planet;       // planet the camera is on: xyz = centre relative to the camera, w = how far its terrain reaches (0 = none)
    float4 ws_flowGround;   // velocity of the falling material for anything standing still: wind + fall, world axes, m/s
    float4 ws_entryFlow[8]; // the same for each entry, less the entry's own velocity
};

// Every sealed-room map side by side along X. One value per grid cell: how much of the
// build-up is kept out (1 in a sealed room or a solid block, 0 in the open).
Texture3D<float> WS_SealedMap : register(t40);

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

// Build-up for a surface facing `nLocal` in an object's own frame, from that object's six
// side values. A surface facing between two sides gets a mix of them.
float WS_SideBlend(float3 nLocal, float3 depthPos, float3 depthNeg)
{
    float3 weights = nLocal * nLocal;
    float3 side = lerp(depthNeg, depthPos, step(0.0, nLocal));
    return dot(weights, side) / max(dot(weights, float3(1, 1, 1)), 1e-5);
}

// A grid's map at a position given in that grid's cells. One byte per cell (see Scene.cs):
//   0..253 of 255  air, and how much of the build-up is kept out of it (253 = a sealed room)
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

// A character's entry is only for the character's own (skinned) mesh. Its box also takes in
// the floor it stands on and the walls beside it, and those belong to the grid.
#ifdef USE_SKINNING
static const bool WS_SKINNED = true;
#else
static const bool WS_SKINNED = false;
#endif

// Finds the tracked object this pixel belongs to and returns its build-up for the direction
// the surface faces. Terrain always uses the ground's build-up, but still asks a grid's map
// whether it is inside a sealed room.
//   shelter.x = how much of the build-up is kept out here: 1 inside a sealed room, 0 in the
//               open (or with no map), in between while a room is filling or clearing
//   shelter.y = 1 when inside a mapped grid
//   shelter.z = 1 when the surface is part of a window pane (its far side shows through)
//   around    = the deepest side of the same record, for the loose scatter
float WS_Lookup(float3 camRel, float3 n, float3 geomN, float probe, bool terrain, bool shelterOn, out float3 shelter, out float around)
{
    shelter = float3(0, 0, 0);

    float3 groundN = float3(dot(ws_groundRow0.xyz, n), dot(ws_groundRow1.xyz, n), dot(ws_groundRow2.xyz, n));
    float depth = WS_SideBlend(groundN, ws_groundPos.xyz, ws_groundNeg.xyz);
    float3 groundMax = max(ws_groundPos.xyz, ws_groundNeg.xyz);
    around = max(groundMax.x, max(groundMax.y, groundMax.z));

    int count = (int)(ws_tune.z + 0.5);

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

            if (!terrain)
            {
                depth = WS_SideBlend(nLocal, e.depthPos.xyz, e.depthNeg.xyz);
                float3 entryMax = max(e.depthPos.xyz, e.depthNeg.xyz);
                around = max(entryMax.x, max(entryMax.y, entryMax.z));
            }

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

                float keptOut = WS_KeptOut(WS_MapAt(e, cell + dir * min(probe, 0.15)));

                [loop]
                for (int k = 1; k < 8; k++)
                {
                    float3 pick = float3(k & 1, (k >> 1) & 1, (k >> 2) & 1);
                    if (any(pick > abs(towards) + 0.5))
                        continue; // uses an axis this face does not lean along

                    keptOut = min(keptOut, WS_KeptOut(WS_MapAt(e, home + pick * towards)));
                }

                shelter.x = keptOut;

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

                shelter.z = isPane;
            }

            break;
        }
    }

    return depth;
}

// Is there anything to draw at all? Cheap test used before any of the real work.
bool WS_Active(bool terrain)
{
    bool fed = ws_tune.w > 0.5;
    float anything = fed ? ws_misc.w : saturate(WS_FALLBACK_AMOUNT);
    if (terrain && !(fed && ws_misc.z > 0.5))
        anything = 0.0;

    return anything > 0.001 || (fed && ws_misc.x > 0.5);
}

// Step 1 of 2, shared by blocks, terrain and glass: how much has built up on a surface at
// this position facing this way.
//   camRel  = camera-relative world position of the pixel
//   n       = the direction the surface faces, detail included
//   geomN   = the flat face direction
//   depth   = the amount, 0 to 1      around = the deepest side of the same object (for scatter)
//   shelter = see WS_Lookup
void WS_Amount(float3 camRel, float3 n, float3 geomN, bool terrain, out float depth, out float around, out float3 shelter)
{
    bool fed = ws_tune.w > 0.5;
    float tProbe = fed ? ws_tune.y : 0.6;
    bool shelterOn = fed && ws_misc.y > 0.5;

    // The ground's build-up belongs to the planet the camera is on. Terrain of any other
    // body (a neighbouring planet or moon in the sky, an asteroid) gets nothing.
    float here = 1.0;
    if (terrain)
        here = (ws_planet.w > 0.0 && distance(camRel, ws_planet.xyz) < ws_planet.w) ? 1.0 : 0.0;

    shelter = float3(0, 0, 0);

    [branch]
    if (fed)
    {
        depth = WS_Lookup(camRel, n, geomN, tProbe, terrain, shelterOn, shelter, around);
    }
    else
    {
        // The plugin's buffer is not reaching this shader: one amount for everything, on
        // the sides facing the sky or the wind.
        float facing = max(dot(n, WS_UP), dot(n, -WS_WIND));
        around = saturate(WS_FALLBACK_AMOUNT);
        depth = around * smoothstep(-0.1, 0.9, facing);
    }

    // A sealed room, and terrain of another body, take their cut out of the AMOUNT, before the
    // patches are worked out. So a room that is opening fills by patches growing, and one that
    // is closing clears by patches shrinking, the same way everything else builds and fades.
    // Nothing is ever simply faded in or switched on.
    float reach = (1.0 - shelter.x) * here;
    depth *= reach;
    around *= reach;
}

// Step 2 of 2: turn an amount into how covered this spot is (0 to 1), and what the layer
// looks like there.
//   crevice = 0 to 1, how recessed the spot is (fills first)
float WS_Layer(float3 camRel, float3 n, float depth, float around, float3 shelter, float crevice, out float3 layerColor, out float layerGloss)
{
    bool fed = ws_tune.w > 0.5;
    bool debugView = fed && ws_misc.x > 0.5;
    float tScatter = fed ? saturate(ws_tune.x) : 0.3;
    float3 up = WS_UP;

    // Shifted by the wrapped camera position so the pattern stays put in the world while the camera moves.
    float3 p = camRel + WS_CAM_MOD;
    float dist = length(camRel);

    // Fine octaves fade to their average with distance so they do not shimmer.
    float nLarge = WS_Noise(p * 0.25, 64.0);
    float nMid = WS_Noise(p, 256.0);
    float nFine = lerp(0.5, WS_Noise(p * 4.0, 1024.0), saturate(1.0 - dist / 150.0));
    float nGrain = lerp(0.5, WS_Noise(p * 16.0, 4096.0), saturate(1.0 - dist / 30.0));
    float noise = nLarge * 0.35 + nMid * 0.30 + nFine * 0.20 + nGrain * 0.15;

    // Finer detail: two more octaves, at twice and four times the resolution of the finest one
    // above (about 3 cm and 1.5 cm). They are added as wobble around zero, on top of the pattern
    // rather than mixed into it, so the shapes and sizes of the patches stay exactly where they
    // were and only their edges and surface gain detail. Both fade out with distance, where they
    // would be smaller than a pixel and would only shimmer.
    float microFade = saturate(1.0 - dist / 16.0);
    float nMicro = 0.5;
    float nNano = 0.5;

    [branch]
    if (microFade > 0.0)
    {
        nMicro = lerp(0.5, WS_Noise(p * 32.0, 8192.0), microFade);
        nNano = lerp(0.5, WS_Noise(p * 64.0, 16384.0), saturate(1.0 - dist / 8.0));
    }

    float detail = (nMicro - 0.5) * 0.14 + (nNano - 0.5) * 0.07;

    // Patches appear where the pattern is strongest and spread until the surface is covered.
    float value = saturate(0.8 + crevice * 0.3) * lerp(0.45, 1.0, saturate(noise + detail));
    float threshold = lerp(1.0, 0.03, saturate(depth));
    float cover = smoothstep(threshold, threshold + 0.12, value) * step(0.002, depth);

    // Loose scatter on the sides that are not collecting: sparse specks that thicken as the storm builds.
    float nSpeck = WS_Noise(p * 3.0, 768.0) * 0.65 + nGrain * 0.35 + detail * 0.6;
    float speckFrom = lerp(0.95, 0.55, tScatter * saturate(around));
    float speck = smoothstep(speckFrom, speckFrom + 0.06, nSpeck);
    speck *= saturate(0.75 + 0.25 * dot(n, up)) * saturate(1.0 - dist / 120.0) * step(0.001, tScatter) * step(0.002, around);
    cover = max(cover, speck * 0.8);

    // 0 = snow, 1 = dust.
    float isDust = step(0.5, WS_TYPE);
    layerColor = lerp(float3(0.80, 0.84, 0.90), float3(0.42, 0.30, 0.19), isDust);
    // The layer's own surface texture gets the finer grain too.
    layerColor *= lerp(0.88, 1.0, saturate(nGrain * 0.55 + nMicro * 0.30 + nNano * 0.15));
    layerGloss = lerp(0.35, 0.08, isDust);
    float opacity = cover * lerp(1.0, 0.85, isDust);

    if (debugView)
    {
        // Red = sealed, green = open, blue = outside any mapped grid.
        layerColor = shelter.y > 0.5 ? lerp(float3(0.05, 0.60, 0.10), float3(0.80, 0.05, 0.05), shelter.x) : float3(0.08, 0.15, 0.70);
        layerGloss = 0.1;
        opacity = 0.85;
    }

    return opacity;
}

// Both steps in one go, for a surface with a single side.
float WS_Cover(float3 camRel, float3 n, float3 geomN, float crevice, bool terrain, out float3 layerColor, out float layerGloss)
{
    float depth;
    float around;
    float3 shelter;
    WS_Amount(camRel, n, geomN, terrain, depth, around, shelter);
    return WS_Layer(camRel, n, depth, around, shelter, crevice, layerColor, layerGloss);
}

// ---------------------------------------------------------------------------------------------
// Rain. Nothing piles up; a surface gets wet, and water beads and runs on it.
//
// The amount comes from the same per-object records as snow (how wet each side is). What is new
// is motion, and it is driven by one vector per surface, the slide:
//     slide = gravity's pull along the surface + the drag of the air moving across it
// A level surface in still air has no slide, so its drops sit still. A wall has gravity pulling
// straight down it. A ship's windscreen at speed has the air pushing drops back and up it.
// Everything is worked out afresh each frame from the position and the game's clock; nothing
// is stored per surface.
// ---------------------------------------------------------------------------------------------

// Rain is material 2. The debug view always uses the snow path, so its colours stay readable.
bool WS_IsRain()
{
    return WS_TYPE > 1.5 && !(ws_tune.w > 0.5 && ws_misc.x > 0.5);
}

float WS_Hash2(float2 id, float seed)
{
    return WS_Hash(float3(id, seed), 65536.0);
}

// The frame a surface's water is worked out in: the object the pixel belongs to, so that drops
// stay put on a moving ship, or the world for the ground. Gives the pixel's position in metres
// in that frame, the frame's three axes in world space, and the flow past the object.
void WS_RainFrame(float3 camRel, bool terrain, out float3 pos, out float3 ax, out float3 ay, out float3 az, out float3 flow)
{
    pos = camRel + WS_CAM_MOD;
    ax = float3(1, 0, 0);
    ay = float3(0, 1, 0);
    az = float3(0, 0, 1);
    flow = ws_flowGround.xyz;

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
                flow = ws_entryFlow[i].xyz;
                break;
            }
        }
    }
}

// Water on a surface, in a flat picture of it: st.x runs the way the water slides, st.y across.
//   speed  = how fast drops slide, m/s (0 on a level surface in still air)
//   amount = how wet, 0 to 1
// Returns x = how much water is at this spot (0 to 1), yz = which way its surface leans there
// (along, across), for the light to catch.
float3 WS_RainDrops(float2 st, float speed, float amount, float dist)
{
    float3 result = float3(0, 0, 0);
    float time = frame_.frameTime;

    // Beads: small drops that sit where they landed, on every wet surface. Each lives for a
    // while, dries off, and another turns up somewhere else.
    {
        float size = 0.022;
        float2 id = floor(st / size);
        float life = frac(time * (0.03 + 0.05 * WS_Hash2(id, 2.0)) + WS_Hash2(id, 3.0));
        float alive = smoothstep(0.0, 0.08, life) * (1.0 - smoothstep(0.75, 1.0, life));
        float present = step(WS_Hash2(id, 1.0), amount * 0.55) * alive;

        float2 centre = (id + 0.5 + (float2(WS_Hash2(id, 4.0), WS_Hash2(id, 5.0)) - 0.5) * 0.55) * size;
        float radius = size * (0.14 + 0.26 * WS_Hash2(id, 6.0));
        float2 d = (st - centre) / radius;
        float bead = saturate(1.0 - dot(d, d)) * present;

        result = float3(bead, d * bead);
    }

    // Runners: drops heavy enough to slide. Each keeps to its own lane at its own speed, wanders
    // a little, and leaves a thin trail behind it.
    [branch]
    if (speed > 0.0)
    {
        float lane = 0.05;
        float column = floor(st.y / lane);
        float r1 = WS_Hash2(float2(column, 0.0), 7.0);

        float pace = speed * (0.35 + 1.3 * r1 * r1);
        float u = st.x - time * pace + r1 * 9.7;       // position in a picture that moves with the lane's drops
        float spacing = 0.45 + 0.5 * WS_Hash2(float2(column, 0.0), 8.0);
        float2 id = float2(column, floor(u / spacing));

        // Fewer runners when barely moving: on a nearly level surface most water just sits.
        float present = step(WS_Hash2(id, 9.0), amount * 0.6 * saturate(speed * 8.0));

        float head = (id.y + 0.3 + 0.4 * WS_Hash2(id, 10.0)) * spacing;
        float ahead = u - head;                         // > 0 in front of the drop, < 0 behind it
        float centre = (column + 0.5 + (WS_Hash2(id, 11.0) - 0.5) * 0.45) * lane + sin(u * 23.0 + r1 * 6.28) * lane * 0.08;
        float aside = st.y - centre;

        float2 radii = float2(0.013, 0.008) * (0.7 + 0.6 * WS_Hash2(id, 12.0));
        float2 d = float2(ahead, aside) / radii;
        float drop = saturate(1.0 - dot(d, d)) * present;

        float tail = clamp(0.10 + speed * 0.5, 0.10, 0.40);
        float width = radii.y * 0.55;
        float trail = saturate(1.0 - (aside * aside) / (width * width)) * saturate(1.0 + ahead / tail) * step(ahead, 0.0) * present * 0.45;

        result.x = max(result.x, max(drop, trail));
        result.yz += d * drop + float2(0.0, aside / width) * trail;
    }

    // Too small to see from far off, where they would only sparkle.
    return result * saturate(1.0 - dist / 25.0);
}

// The water at a pixel. Returns how much (0 to 1), and `lean`: which way the water's surface
// tilts there, in world space, to be added to the surface's normal.
float WS_Rain(float3 camRel, float3 geomN, bool terrain, float wet, out float3 lean)
{
    lean = float3(0, 0, 0);
    float water = 0.0;
    float dist = length(camRel);

    [branch]
    if (wet > 0.02 && dist < 25.0)
    {
        float3 pos, ax, ay, az, flow;
        WS_RainFrame(camRel, terrain, pos, ax, ay, az, flow);

        // Everything in the object's own frame from here.
        float3 nL = float3(dot(ax, geomN), dot(ay, geomN), dot(az, geomN));
        float3 upL = float3(dot(ax, WS_UP), dot(ay, WS_UP), dot(az, WS_UP));
        float3 flowL = float3(dot(ax, flow), dot(ay, flow), dot(az, flow));

        // What moves a drop: gravity's pull along the surface, and the air dragging across it.
        // The two factors set how fast a drop on a wall runs (about a third of a metre a second)
        // and how hard the air has to blow to match that (about 17 m/s).
        float3 pull = -upL + nL * dot(upL, nL);
        float3 drag = flowL - nL * dot(flowL, nL);
        float3 slide = pull * 0.35 + drag * 0.02;
        float speed = length(slide);

        // A flat picture of the surface: one axis along the slide, one across it.
        float3 spare = abs(nL.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0);
        float3 along = speed > 0.005 ? slide / speed : normalize(cross(nL, spare));
        float3 across = cross(nL, along);

        float3 drops = WS_RainDrops(float2(dot(pos, along), dot(pos, across)), speed > 0.005 ? speed : 0.0, wet, dist);
        water = drops.x;

        float3 leanL = along * drops.y + across * drops.z;
        lean = ax * leanL.x + ay * leanL.y + az * leanL.z;
    }

    return water;
}

#endif // core

#ifdef WS_OPAQUE_PASS

void WS_Apply(PixelInterface pixel, inout MaterialOutputInterface output, float3 geomNormal, bool terrain)
{
    // Nothing built up anywhere, or a hologram / projection (those carry a negative dither value).
    [branch]
    if (WS_Active(terrain) && pixel.custom_alpha.y >= 0)
    {
        float3 detailN = normalize(output.normal);
        float3 geomN = normalize(geomNormal);
        float3 n = normalize(lerp(geomN, detailN, 0.6));

        float3 camRel = ReconstructWorldPosition(pixel.screen_position.z, screen_to_uv(pixel.screen_position.xy));

        float depth;
        float around;
        float3 shelter;
        WS_Amount(camRel, n, geomN, terrain, depth, around, shelter);

        [branch]
        if (WS_IsRain())
        {
            // Rain does not cover a surface, it changes it: darker where the material soaks it
            // up, shinier everywhere, with drops on top that catch the light.
            float wet = saturate(depth * 1.25);
            float3 lean;
            float water = WS_Rain(camRel, geomN, terrain, wet, lean);

            output.base_color *= lerp(1.0, 0.6, wet * (1.0 - saturate(output.metalness)));
            output.gloss = lerp(output.gloss, max(output.gloss, 0.75), wet);
            output.gloss = lerp(output.gloss, 0.96, water);
            output.normal = normalize(detailN + lean * 0.9);
        }
        else
        {
            // Creases and recesses fill first.
            float crevice = 1.0 - saturate(output.ao);

            float3 layerColor;
            float layerGloss;
            float opacity = WS_Layer(camRel, n, depth, around, shelter, crevice, layerColor, layerGloss);

            output.base_color = lerp(output.base_color, layerColor, opacity);
            output.metalness = lerp(output.metalness, 0.0, opacity);
            output.gloss = lerp(output.gloss, layerGloss, opacity);
            output.emissive = lerp(output.emissive, 0.0, opacity * 0.85);
            output.ao = lerp(output.ao, 1.0, opacity * 0.5);
            // A settled layer hides the surface detail underneath it.
            output.normal = normalize(lerp(detailN, geomN, opacity * 0.7));
        }
    }
}

void WS_ApplyOverlay(PixelInterface pixel, inout MaterialOutputInterface output, float3 geomNormal)
{
    WS_Apply(pixel, output, geomNormal, false);
}

void WS_ApplyTerrain(PixelInterface pixel, inout MaterialOutputInterface output, float3 geomNormal)
{
    WS_Apply(pixel, output, geomNormal, true);
}

#else

void WS_ApplyOverlay(PixelInterface pixel, inout MaterialOutputInterface output, float3 geomNormal)
{
}

void WS_ApplyTerrain(PixelInterface pixel, inout MaterialOutputInterface output, float3 geomNormal)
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
    if (WS_Active(false) && pixel.custom_alpha.y >= 0)
    {
        float3 n = normalize(pixel.custom.normal);
        float3 camRel = ReconstructWorldPosition(pixel.screen_position.z, screen_to_uv(pixel.screen_position.xy));

        // A window pane is thin and see-through, so what has settled on its far side shows too:
        // from indoors you see the back of the snow on the outside of the window. For a pane,
        // work the amount out for both sides and draw whichever side has more.
        //
        // Only for a real pane, though (the plugin marks the cells of window blocks and cockpit
        // canopies). Plenty of other blocks have glass on their room side: a ceiling light's
        // diffuser, the inner window of an inset terrarium. Behind that glass is the block's own
        // insides, not the weather, so its far side must not count.
        float depthNear, aroundNear;
        float3 shelterNear;
        WS_Amount(camRel, n, n, false, depthNear, aroundNear, shelterNear);

        float depthFar = 0.0;
        float aroundFar = 0.0;
        float3 shelterFar = float3(0, 0, 0);

        [branch]
        if (shelterNear.z > 0.5)
            WS_Amount(camRel, -n, -n, false, depthFar, aroundFar, shelterFar);

        bool farSide = depthFar > depthNear;
        float3 side = farSide ? -n : n;
        float depth = farSide ? depthFar : depthNear;
        float around = farSide ? aroundFar : aroundNear;
        float3 shelter = farSide ? shelterFar : shelterNear;

        // What lies on the pane, how much of the pane it hides, and which way it faces the light.
        float3 layerColor;
        float layerGloss;
        float opacity;
        float through = 1.0;    // how much of the pane still shows where the layer is
        float boost = 48.0;
        float3 lightN = side;

        [branch]
        if (WS_IsRain())
        {
            // Drops on glass: each one a small bright lens. The pane stays see-through around
            // them and partly through them. (Bending the view through each drop comes later.)
            float3 lean;
            float water = WS_Rain(camRel, side, false, saturate(depth * 1.25), lean);

            layerColor = float3(0.62, 0.68, 0.74);
            layerGloss = 0.9;
            opacity = water * 0.5;
            through = 0.45;
            boost = 4.0;
            lightN = normalize(side + lean * 0.9);
        }
        else
        {
            opacity = WS_Layer(camRel, side, depth, around, shelter, 0.0, layerColor, layerGloss);
        }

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
            float3 lit = AmbientDiffuseT(albedo, lightN, ambientFar).rgb * frame_.Light.ambientDiffuseFactor;
            lit += MainDirectionalLightT(albedo, float4(0, 0, 0, 0), layerGloss, lightN, view).rgb * shadow;

            // Seen from behind, through the layer and the glass: the same light, a good deal dimmer.
            if (dot(side, view) < 0.0)
                lit *= 0.55;

            color.rgb = lerp(color.rgb, lit, opacity);
            color.a = lerp(color.a, 1.0, opacity * through);
            weight = lerp(1.0, boost, opacity);
        }
    }
}

#endif
