// What a fall has left on a surface: how much of it landed just here, past the blocks and the ground that stand over the place. Asked where
// a surface is drawn, of the one shared shadow (FallShadow.hlsl, which this goes with): so the wetting of floors and ground, and the puddles,
// end where the rain ends, along the same slant the drops are seen to fall by. Nothing is kept place by place: what lies there at all is
// kept by object and by area as before (Deposit.cs, GroundRecord.cs), and this is the share of it that this one place had.
// (But for the blocks of the grids near by: there the share itself is summed place by place over the last minutes, WetField.cs, and FallKeptHere below reads it.)
//
// What lies there has been falling for minutes. So it goes by FALL_LASTING, a slow mean of the fall in the wind without its gusts, and not by the gust of the
// moment; by how each grid went over the same time; and what stands over a place counts by how long it has stood there. Its edge is soft, the
// wider the further up the roof is, as no two drops fall alike, and ragged like the edge of anything that has been splashed on.
//
// It is of no one material: what lasts of the rain's way is what is falling. Snow or dust with a way of its own, kept the same way, can ask the same.

#define FALL_LEFT_WAVERS 0.18   // how far the drops swing about the mean way: metres to each side for one along it
#define FALL_LEFT_ALONG 0.18    // a face turned from the rain, or all but along it, gets what runs and blows along it: how much a line from it leaves it by, at the least

// Where the lines of one place are laid round the mean way: three along the rim at first, and the six within only where those do not agree. Spread so that seen from
// any side no two lie close behind one another.
static const float2 FallLeftLines[9] = { float2(0.17, 0.98), float2(-0.94, -0.34), float2(0.77, -0.64), float2(0.60, 0.23), float2(-0.50, 0.50), float2(-0.10, -0.64), float2(0.28, -0.22), float2(-0.10, 0.22), float2(-0.18, -0.09) };

// RainPaths.cs packs axis proofs, empty/solid flags and eight octant proofs.
// Only the material comparison changes the selector. Other consumers have
// no dependency on the overlay constants.
#ifndef WS_SHELTER_TEST
#define WS_SHELTER_TEST 0
#endif
// The spare w of the lasting fall marks the grids ready in this frame.
#ifndef FALL_PATHS
#define FALL_PATHS
Texture3D<uint> FallPaths : register(t86);
#endif

// What the maps of the ground are gathered through (FallLeftGround). Any sampler does: a Gather takes four places as they are. The surfaces name one that the plugin
// binds (Overlay.hlsli); elsewhere it is a slot that neither the game (0 to 5, 15) nor the plugin (12, 13) puts anything in, and an empty slot reads the same.
// (A slot of its own, so that a text of the overlay from before this, which names none, still builds with it.)
#ifndef FALL_GATHER_SAMPLER
SamplerState FallPlacesAsTheyAre : register(s11);
#define FALL_GATHER_SAMPLER FallPlacesAsTheyAre
#endif

#ifdef WS_FACE_TEST
// Only /ws perf faces and pixels bind these. The first word identifies the owner,
// followed by a dense cell-to-page index (zero means no page).
StructuredBuffer<uint> FallPages : register(t87);
StructuredBuffer<float> FallFaces : register(t89);

// /ws perf pixels. Bits 0..3 record the first decision, bits 4..5 the
// most detailed ray bundle actually used. Only the spare output reads
// these, so compute, glass and terrain compile them out.
static uint wsFaceReason = 1u; // opaque, no rain query
static uint wsFaceRays = 0u;

float FallReadFace(int e, float3 place, float3 normal)
{
    if (FallPages[0] != (uint)e + 1u)
        return -5.0; // different grid
    float3 n = FallTurned(e, normal) / fallSpeed[e].w;
    float3 a = abs(n);
    uint axis = a.x > a.y ? (a.x > a.z ? 0u : 2u) : (a.y > a.z ? 1u : 2u);
    float3 at = FallInCells(e, place);
    // Check both boundaries in floating point before conversion. On WARP
    // the signed check could let a negative coordinate reach the page read.
    float3 cell = at - n * 0.0625;
    int3 dims = (int3)(fallBox[e].xyz + 0.5);
    if (any(cell < 0.0) || any(cell >= dims))
        return -6.0;
    int3 c = (int3)cell;
    float3 p = at - c;
    float eye = fallRow[e * 3 + axis].w - c[axis];
    float signFace = eye >= 0.5 ? 1.0 : -1.0;
    // Only planes on a cell boundary, facing the camera. Bevels, slopes,
    // recessed panels and the back side still use the individual rays.
    if (signFace * n[axis] < 0.99999)
        return -7.0;
    if (abs(p[axis] - (0.5 + signFace * 0.5)) > 0.002)
        return -8.0;
    uint page = FallPages[1 + c.x + dims.x * (c.y + dims.y * c.z)];
    if (page == 0u)
        return -9.0;
    float2 uv = axis == 0u ? p.yz : axis == 1u ? p.zx : p.xy;
    // Fall back at a cell seam or a sharp wet/dry transition. A single
    // averaged texel here could put a wet strip on the dry side of a wall.
    if (any(abs(uv - 0.5) > 0.5 - 0.5 / 32.0))
        return -10.0;
    float2 uv32 = clamp(uv * 32.0 - 0.5, 0.0, 31.0);
    uint2 ij = min((uint2)uv32, 30u);
    uint first = ((page - 1u) * 3u + axis) * 1024u + ij.x + ij.y * 32u;
    float4 taps = float4(FallFaces[first], FallFaces[first + 1u], FallFaces[first + 32u], FallFaces[first + 33u]);
    float lo = min(min(taps.x, taps.y), min(taps.z, taps.w));
    float hi = max(max(taps.x, taps.y), max(taps.z, taps.w));
    if (lo < 0.0)
        return -11.0;
    if (lo == 0.0 && hi > 0.0)
        return -12.0;
    if (hi - lo > 0.4)
        return -13.0;
    float2 f = uv32 - ij;
    return lerp(lerp(taps.x, taps.y, f.x), lerp(taps.z, taps.w, f.x), f.y);
}
#endif

// The offset disk has radius extent. The difference of any two absolute
// components changes by at most sqrt(2) * extent. Only reuse one answer
// when every one of the nine rays stays inside the same cone.
// The octants alone: what stands anywhere in the part of the box that lies the way the bundle goes, from the cell on. 1: nothing at all.
uint FallOctantAnswer(uint paths, float3 way, float extent)
{
    float3 a = abs(way);
    // When the bundle straddles a sign plane, intersect both octants.
    uint oct = (way.x < 0.0 ? 1u : 0u) | (way.y < 0.0 ? 2u : 0u) | (way.z < 0.0 ? 4u : 0u);
    uint signs = paths >> 16;
    if (a.x <= extent) signs &= ((signs & 0x3333u) << 2) | ((signs & 0xccccu) >> 2);
    if (a.y <= extent) signs &= ((signs & 0x0f0fu) << 4) | ((signs & 0xf0f0u) >> 4);
    if (a.z <= extent) signs &= (signs << 8) | (signs >> 8);
    return (signs >> (oct * 2u)) & 3u;
}

uint FallPathAnswer(uint paths, float3 way, float extent)
{
    float3 a = abs(way);
    // Leave a margin for nearly tied crossings and the offsets used by FallSolidOnLine.
    uint shift = a.x > a.y ? (a.x > a.z ? 0u : 8u) : (a.y > a.z ? 4u : 8u);
    float along = shift == 0u ? way.x : (shift == 4u ? way.y : way.z);
    float across = max(min(a.x, a.y), min(max(a.x, a.y), a.z));
    uint answer = (paths >> (shift + (along < 0.0 ? 2u : 0u))) & 3u;
    return FallOctantAnswer(paths, way, extent) | (across + 1.42 * extent < 0.98 * abs(along) ? answer : 0u);
}

// The lasting rain can reuse static space all the way along a ray, even if
// its origin was ambiguous. A sign never changes on a straight line. An
// empty octant or clear dominant cone therefore ends the walk. The sampling
// positions and attenuation inside partial cells match FallSolidOnLine.
float FallTrace(int e, float3 cell, float3 way, bool cached)
{
    float3 box = fallBox[e].xyz;
    int3 last = (int3)(box + 0.5) - 1, starts = int3((int)(fallBox[e].w + 0.5), 0, 0);
    bool3 straight = abs(way) < 0.002;          // (beside the border between two parts, not on it: FallSolidOnLine)
    cell = straight ? (floor(cell * 4.0) + clamp(frac(cell * 4.0), 0.01, 0.99)) * 0.25 : cell;
    way = straight ? 0.0 : way;
    float3 per = 1.0 / (straight ? 1e-7 : way);
    float3 ahead = per > 0.0 ? 1.0 : 0.0;       // which side of a cell the line leaves it by
    float3 one = -cell * per, other = (box - cell) * per, goesIn = min(one, other), goesOut = max(one, other);
    float t = max(max(goesIn.x, goesIn.y), max(goesIn.z, 0.0)), end = min(min(goesOut.x, goesOut.y), min(goesOut.z, 1e5));
    float through = 1.0;
    float3 aw = abs(way);
    uint major = aw.x > aw.y ? (aw.x > aw.z ? 0u : 8u) : (aw.y > aw.z ? 4u : 8u);
    float side = max(min(aw.x, aw.y), min(max(aw.x, aw.y), aw.z));
    float axis = major == 0u ? way.x : major == 4u ? way.y : way.z;
    uint axisBit = side < 0.98 * abs(axis) ? 1u << (major + (axis < 0.0 ? 2u : 0u)) : 0u;
    uint shift = 16u + (way.x < 0.0 ? 2u : 0u) + (way.y < 0.0 ? 4u : 0u) + (way.z < 0.0 ? 8u : 0u);
    uint clear = axisBit | (1u << shift);
    [loop] for (int n = 0; n < 500 && t < end; n++)
    {
        int3 c = clamp((int3)floor(cell + way * (t + 5e-4)), 0, last);
        uint data = cached ? FallPaths.Load(int4(c + starts, 0)) : 0;
        if ((data & clear) != 0u)
            break;
        float3 edges = (c + ahead - cell) * per;
        float leaves = min(edges.x, min(edges.y, edges.z));
        [branch] if ((data & 4096u) == 0)
        {
            if (t < leaves && (data & 8192u) != 0)
                return 1.0;
            uint4 full = FallBlocks.Load(int4(c + starts, 0));
            if (!cached && !any(full))
            {
                t = max(leaves, t + 1e-3);
                continue;
            }
            [loop] for (int k = 0; k < 12 && t < min(leaves, end); k++)
            {
                int3 p = clamp((int3)floor((cell + way * (t + 5e-4) - c) * 4.0), 0, 3);
                int part = p.x + p.y * 4 + p.z * 16;
                uint word = part < 32 ? (part < 16 ? full.x : full.y) : (part < 48 ? full.z : full.w);
                uint level = (word >> ((part & 15) * 2)) & 3;
                if (level == 3)
                    return 1.0;
                edges = (c + (p + ahead) * 0.25 - cell) * per;
                float next = max(min(edges.x, min(edges.y, edges.z)), t + 1e-3);
                through *= exp2(FallLetsLog[level] * 4.0 * (min(next, end) - t));
                t = next;
            }

            if (through < 0.02)
                return 1.0;
        }

        t = max(leaves, t + 1e-3);
    }

    return 1.0 - through;
}

// The share past the blocks. `lands`: the ground, which is no grid's. `knows`: false for a block that is of no grid known here, and then nothing is said of it.
// Whose surface a place is on (-1: of no grid known here): of the grids whose box it is in, the one that has something just behind it. It stands in its own way in full,
// however fast it goes; another by how long the two have stood.
int FallOwner(float3 place, float3 normal, int count)
{
    int own = -1;
    bool held = false;
    [loop] for (int g = 0; g < count && !held; g++)
    {
        float3 cell = FallInCells(g, place);
        [branch] if (all(cell > -0.4) && all(cell < fallBox[g].xyz + 0.4))
        {
            held = FallLevelAt(g, cell - normalize(FallTurned(g, normal)) * 0.0625) > 0;
            own = own < 0 || held ? g : own;
        }
    }
    return own;
}

#ifdef FALL_BY_MAPS
// For the game's own shaders (Overlay.hlsli): by the maps of the fall, or, in a frame that has none, only by what is kept of each grid. The lines through the blocks that
// were gone along before there were maps are left out of the text itself, and not only passed by. They were never run, but a shader is given room for the most it could ever
// need at once: with them it held 40 registers where it now holds 28, the card could keep so many fewer pixels at work, and all that is done to blocks took 1.27 ms where it
// takes 0.90 (tools\wet-check.ps1, 22 Dec 2026). The checks still hold them against the maps, by the text below.
//
// With no maps (WS_SHELTER_TEST 32 and over, RainDirections.Safe) a place is in the rain only where what is kept of each grid proves the way to it clear; anywhere else something
// may stand over it, and it is dry. And nothing is said to be known of the thing it is on, so that whatever the maps of the rooms have under a roof stays dry as they have it.
float FallLeftProved(float3 place, float3 normal, bool lands, int own, int count)
{
    bool free = lands || own < 0;
    float stands = free ? 1.0 : fallStands[max(own, 0)].w;
    float3 up = (free ? float3(0.0, 0.0, 0.0) : fallStands[max(own, 0)].xyz) - fallGoes[FALL_LASTING].xyz;
    up /= max(length(up), 1e-3);
    float leans = dot(up, normal), through = 1.0;
    float3 centreWay = up + normal * max(FALL_LEFT_ALONG - leans, 0.0);
    [loop] for (int e = 0; e < count && through > 0.0; e++)
    {
        float counts = e == own ? 1.0 : min(stands, fallStands[e].w);
        [branch] if (counts > 0.01)
        {
            float3 cell = FallInCells(e, place), centre = FallTurned(e, centreWay), box = fallBox[e].xyz;
            float extent = fallSpeed[e].w * (FALL_LEFT_WAVERS + 0.01);
            [branch] if (all(cell > -0.4) && all(cell < box + 0.4))
            {
                float3 leaves = normalize(FallTurned(e, normal));
                cell += leaves * 0.03125;
                [loop] for (int k = 0; k < 3 && FallLevelAt(e, cell) > 0; k++)
                    cell += leaves * 0.125;
                cell += leaves * (leans < 0.5 ? 0.125 : 0.0);
            }
            bool outside = any(cell < 0.0) || any(cell > box), misses = false;
            if (outside)
            {
                float3 arrival = max(-cell, cell - box) / (abs(centre) + extent);
                float first = max(arrival.x, max(arrival.y, arrival.z));
                misses = any((cell < 0.0) && (centre < -extent)) || any((cell > box) && (centre > extent))
                    || any(cell + (centre + extent) * first < -0.01 && centre < -extent) || any(cell + (centre - extent) * first > box + 0.01 && centre > extent);
            }
            [branch] if (!misses)
            {
                // From outside its box the fall comes in by the cell of its rim nearest the place: whether anything at all stands in the part of the box it comes through.
                bool clear = false;
                [branch] if ((((uint)fallGoes[FALL_LASTING].w >> e) & 1u) != 0)
                {
                    uint paths = FallPaths.Load(int4(clamp((int3)floor(cell), 0, (int3)(box + 0.5) - 1) + int3((int)(fallBox[e].w + 0.5), 0, 0), 0));
                    clear = (any(cell < 0.0) || any(cell >= box) ? FallOctantAnswer(paths, centre, extent) : FallPathAnswer(paths, centre, extent)) == 1u;
                }
                through *= clear ? 1.0 : 1.0 - counts;
            }
        }
    }

    return through;
}

float FallLeftBlocks(float3 place, float3 normal, bool lands, bool near, out bool knows)
{
    int count = (int)(fallHead.x + 0.5), own = -1;
    [branch] if (!lands)
        own = FallOwner(place, normal, count);
    bool mapped = WS_SHELTER_TEST >= 16 && WS_SHELTER_TEST < 32;
    knows = mapped && (lands || own >= 0);
    [branch] if (mapped)
        return FallProjectedExposure(place, normal, own, count);
    return FallLeftProved(place, normal, lands, own, count);
}
#else
float FallLeftBlocks(float3 place, float3 normal, bool lands, bool near, out bool knows)
{
    int count = (int)(fallHead.x + 0.5);

    // Whose surface it is: of the grids whose box it is in, the one that has something just behind it. It stands in its own way in full, however
    // fast it goes; another by how long the two have stood. (The ground stands always. A ship that goes by under a bridge keeps its wet.)
    int own = -1;
    bool held = false;
    [loop] for (int g = 0; g < count && !lands && !held; g++)
    {
        float3 cell = FallInCells(g, place);
        [branch] if (all(cell > -0.4) && all(cell < fallBox[g].xyz + 0.4))
        {
            held = FallLevelAt(g, cell - normalize(FallTurned(g, normal)) * 0.0625) > 0;
            own = own < 0 || held ? g : own;
        }
    }

    knows = lands || own >= 0;
    // 32 and over (RainDirections.Safe): the maps of the fall were wanted in this frame and are not to be had. No line is ever gone along through the blocks
    // for that. A place is in the rain only where what is kept of each grid proves the way to it clear; anywhere else something may stand over it, and it is
    // dry. And nothing is said to be known of the thing it is on, so that whatever the maps of the rooms have under a roof stays dry as they have it.
    bool safe = WS_SHELTER_TEST >= 32;
#ifdef WS_FACE_TEST
    [branch] if (!safe && WS_SHELTER_TEST >= 16)
        return FallProjectedExposure(place, normal, own, count);
#endif
    if (!knows && !safe)
        return 1.0;
    bool free = lands || own < 0;       // (of no grid here: the ground, and when nothing is traced anything else that is of none)
    knows = knows && !safe;
#ifdef WS_FACE_TEST
    wsFaceReason = 4u; // known receiver beyond the near radius
    [branch] if (!lands && near && WS_SHELTER_TEST == 15)
    {
        float share = FallReadFace(own, place, normal);
        wsFaceReason = share >= 0.0 ? 14u : (uint)abs(share);
        if (share >= 0.0)
            return share;
    }
#endif
    if (!lands && WS_SHELTER_TEST == 12)
        return 1.0;
    float stands = free ? 1.0 : fallStands[max(own, 0)].w;
    float3 slowly = free ? float3(0.0, 0.0, 0.0) : fallStands[max(own, 0)].xyz;

    // Each candidate uses the velocity of the surface receiving the rain.
    float3 up = slowly - fallGoes[FALL_LASTING].xyz;
    up /= max(length(up), 1e-3);
    float leans = dot(up, normal);
    float3 side = normalize(cross(up, abs(up.x) < 0.7 ? float3(1.0, 0.0, 0.0) : float3(0.0, 1.0, 0.0))), other = cross(up, side);
    float3 centreWay = up + normal * max(FALL_LEFT_ALONG - leans, 0.0);

    float3 through = 1.0, more = 1.0, rest = 1.0;       // what gets past, line by line
    [loop] for (int e = 0; e < count; e++)
    {
        float counts = e == own ? 1.0 : min(stands, fallStands[e].w);
        [branch] if (counts > 0.01)
        {
            // (Moved out of the part its own face lies in, as FallPastBlocksOn does it. A line that goes along a slanting face begins a part further out: the face is known here as steps.)
            float3 cell = FallInCells(e, place);
            float3 centre = FallTurned(e, centreWay);
            float extent = fallSpeed[e].w * (FALL_LEFT_WAVERS + 0.01);
            bool cached = (((uint)fallGoes[FALL_LASTING].w >> e) & 1u) != 0 && (lands || WS_SHELTER_TEST != 10);
            float3 box = fallBox[e].xyz;
            [branch] if (all(cell > -0.4) && all(cell < fallBox[e].xyz + 0.4))
            {
                float3 leaves = normalize(FallTurned(e, normal));
                cell += leaves * 0.03125;
                [loop] for (int k = 0; k < 3 && FallLevelAt(e, cell) > 0; k++)
                    cell += leaves * 0.125;
                cell += leaves * (leans < 0.5 ? 0.125 : 0.0);
                [branch] if (cached && all(cell >= 0.0) && all(cell < box))
                {
                    uint paths = FallPaths.Load(int4((int3)cell + int3((int)(fallBox[e].w + 0.5), 0, 0), 0));
                    if (!lands && WS_SHELTER_TEST == 9)
                        paths &= 0xffffu;
                    uint answer = FallPathAnswer(paths, centre, extent);
                    if (answer == 1u)
                        continue;
                    // A moving or newly parked grid can count fractionally. Keep
                    // its original per-ray weighting and partial-shadow rules.
                    // Stay clear of first-step rounding and the 500-cell limit.
                    if (answer == 2u && counts == 1.0 && all(abs(frac(cell) - 0.5) < 0.498) && all(box <= 96.0))
                        return 0.0;
                }
            }
            [branch] if (any(cell < 0.0) || any(cell > box))
            {
                // All nine offsets fit a unit disk. Projecting onto the allowed
                // half-space cannot increase their distance from the centre ray.
                // Pad the bound for rounding and the nearly-parallel ray guard.
                if (any((cell < 0.0) && (centre < -extent)) || any((cell > box) && (centre > extent)))
                    continue;

                // Earliest possible arrival, allowing the fastest component of any
                // ray on each axis. If even the slowest has already left on a
                // different axis, the entire bundle misses this grid.
                float3 arrival = max(-cell, cell - box) / (abs(centre) + extent);
                float first = max(arrival.x, max(arrival.y, arrival.z));
                if (any(cell + (centre + extent) * first < -0.01 && centre < -extent) ||
                    any(cell + (centre - extent) * first > box + 0.01 && centre > extent))
                    continue;
            }

            // (The six others only where the first do not agree: most of a floor is wholly in the rain or wholly out of it.)
            if (!lands && WS_SHELTER_TEST == 11)
                continue;
            [branch] if (safe)
            {
                // Nothing has proved the way clear from inside this grid's box. From outside it the fall comes in by the cell of its rim nearest the place, and
                // the octants of that cell say whether anything at all stands in the part of the box it comes through. Failing that its blocks stand over the place.
                bool clear = false;
                [branch] if (cached && (any(cell < 0.0) || any(cell >= box)))
                    clear = FallOctantAnswer(FallPaths.Load(int4(clamp((int3)floor(cell), 0, (int3)(box + 0.5) - 1) + int3((int)(fallBox[e].w + 0.5), 0, 0), 0)), centre, extent) == 1u;
                if (clear)
                    continue;
                through *= 1.0 - counts;
                if (through.x <= 0.0)
                    return 0.0;
                continue;
            }
            int lines = near ? 3 : 1;
            [loop] for (int n = 0; n < lines; n++)
            {
                float2 swings = near ? FallLeftLines[n] * FALL_LEFT_WAVERS : 0.0;
                float3 way = up + side * swings.x + other * swings.y;
                way += normal * max(FALL_LEFT_ALONG - dot(way, normal), 0.0);
                way = FallTurned(e, way);
                way /= max(max(abs(way.x), max(abs(way.y), abs(way.z))), 1e-6);
                float past = 1.0 - counts * FallTrace(e, cell, way, cached && (lands || WS_SHELTER_TEST != 9));
                int which = n % 3;
                float3 its = float3(which == 0 ? past : 1.0, which == 1 ? past : 1.0, which == 2 ? past : 1.0);
                through *= n < 3 ? its : 1.0;
                more *= n >= 3 && n < 6 ? its : 1.0;
                rest *= n >= 6 ? its : 1.0;
                if (n == 2 && (lands || WS_SHELTER_TEST != 14) && any(through < 0.98) && any(through > 0.02))
                    lines = 9;
            }
#ifdef WS_FACE_TEST
            // A rejected lookup can still be answered without walking any rays.
            wsFaceRays = max(wsFaceRays, lines == 9 ? 32u : 16u);
#endif
            // The primary rays determine whether the rest count. Once all are
            // blocked, subsequent grids cannot reopen them.
            if (through.x == 0.0 && (!near || all(through == 0.0)))
                return 0.0;
        }
    }

    if (!near || safe)
        return through.x;
    float first = dot(through, 1.0 / 3.0);
    return all(through > 0.98) || all(through < 0.02) ? first : dot(through + more + rest, 1.0 / 9.0);
}
#endif

// The share past the ground alone, along one of the ways there are maps for, with no step anywhere: the fine map goes over into the coarse one, and
// that into nothing known, over some way before each ends.
float FallLeftGround(float3 place, float3 normal, uint way)
{
    float said = 0.0, rest = 1.0;       // (what has been said so far, and how much is left to be said by the maps after)
    [loop] for (uint map = way * 2; map < way * 2 + 2 && rest > 0.0; map++)
    {
        [branch] if (fallLies[map].x > 0.5)
        {
            float4 from = float4(place + normal * fallLies[map].y, 1.0);
            float3 at = float3(dot(fallMap[map * 3], from), dot(fallMap[map * 3 + 1], from), dot(fallMap[map * 3 + 2], from));
            float2 in_ = min(at.xy, FALL_PLACES - at.xy);
            float trust = saturate((min(in_.x, in_.y) - 1.0) * 0.1) * rest;
            [branch] if (trust > 0.0)
            {
                // (The nine places round about, each by how near it is, going to nothing at a place and a half: so the edge is two or three places wide and has no corners.)
                int2 middle = (int2)at.xy;
                float2 off = at.xy - middle - 0.5;
                float3 x = float3(0.5 * (0.5 - off.x) * (0.5 - off.x), 0.75 - off.x * off.x, 0.5 * (0.5 + off.x) * (0.5 + off.x));
                float3 y = float3(0.5 * (0.5 - off.y) * (0.5 - off.y), 0.75 - off.y * off.y, 0.5 * (0.5 + off.y) * (0.5 + off.y));
                // (Read by four Gathers, each the four places round one corner of the middle place, as they are: the same nine heights as nine Loads gave. The
                // corners lie half a place from every middle, and all nine are inside the map wherever it is trusted at all, so nothing is blended and nothing goes round.)
                float3 corner = float3(middle * (1.0 / FALL_PLACES), map);
                float4 low = FallGround.Gather(FALL_GATHER_SAMPLER, corner), east = FallGround.Gather(FALL_GATHER_SAMPLER, corner, int2(1, 0));
                float4 north = FallGround.Gather(FALL_GATHER_SAMPLER, corner, int2(0, 1)), far = FallGround.Gather(FALL_GATHER_SAMPLER, corner, int2(1, 1));
                float got = 0.0;
                [unroll] for (int n = 0; n < 3; n++)
                {
                    float3 tops = n == 0 ? float3(low.wz, east.z) : n == 1 ? float3(low.xy, east.y) : float3(north.xy, far.y);
                    got += dot(tops > at.z ? 0.0 : x, 1.0) * (n == 0 ? y.x : n == 1 ? y.y : y.z);
                }

                said += trust * got;
                rest -= trust;
            }
        }
    }

    return said + max(rest, 0.0);
}

// How much of what has fallen landed on this place of a surface, 0 to 1: of the share that a surface facing so has, what nothing over it kept
// off. (How a face's own turn to the fall counts is in what is kept of it, and is not counted here again.) `normal`: the way out of the flat
// face, length 1. `lands`: it is the ground. `knows`: whether the blocks of the grid it is part of are known here; if not it is 1.
float FallLeft(float3 place, float3 normal, bool lands, out bool knows)
{
    knows = false;
    [branch] if (fallHead.y < 0.5 || dot(fallGoes[FALL_LASTING].xyz, fallGoes[FALL_LASTING].xyz) < 1e-6)
        return 1.0;

    float blocks = FallLeftBlocks(place, normal, lands, dot(place, place) < 150.0 * 150.0, knows);
    [branch] if (blocks == 0.0)
        return 0.0;

    // The ground over it. Of a slope that is turned from the rain the map says that the hill itself stands in the way. But no hillside stays dry in the rain for
    // its slant alone: water runs down it, and the wet side of a hill and its lee are in the record already, as far as they are to be seen. So such a slope keeps
    // half, where nothing stands right over it. (Flat ground in the lee of a cliff is dry: there the drops are seen not to fall either.)
    float3 goes = fallGoes[FALL_LASTING].xyz;
    float turned = lands ? saturate(-4.0 * dot(normal, goes) / max(length(goes), 1e-3)) : 1.0;
    float past = turned > 0.0 ? FallLeftGround(place, normal, FALL_LASTING) : 0.0;
    [branch] if (past < 1.0 && turned < 1.0)
        past = lerp(max(past, 0.5 * FallLeftGround(place, normal, FALL_STRAIGHT)), past, turned);

    return past * blocks;
}

#ifdef FALL_BY_MAPS
// How much of the rain of the last minutes landed at each place of the air about a grid's blocks (WetField.cs, WetField.hlsl): what a surface of that grid asks before anything of
// the above. The number is a byte: nought, a block; one and up to 254 more, the share.
Buffer<float> FallKeptShares : register(t127);

// `e`: the grid the place is part of; one for which this is kept (fallKept[e].y over nought). Of the eight places of air round about, each by how near it is, those that are not taken
// up by a block. So nothing of the far side of a wall comes through it, nor of what is over a roof. `own`: the place in the grid's own metres, for a pattern that goes with it.
float FallKeptHere(int e, float3 place, float3 normal, out float3 own)
{
    float4 kept = fallKept[e];
    float3 n = FallTurned(e, normal) / fallSpeed[e].w, cell = FallInCells(e, place), most = (fallBox[e].xyz + 2.0) * kept.y - 1.001;
    // (From the grid's own middle, not from the corner of its box: that one moves when a block is put up past it, and the pattern must not.)
    uint first3 = (uint)kept.w, row = (uint)kept.z, layer = row * (uint)((fallBox[e].y + 2.0) * kept.y + 0.5);
    own = (cell + float3(first3 & 255u, first3 >> 8 & 255u, first3 >> 16) - 128.0) / fallSpeed[e].w;
    cell += n * 0.03125;
    float sum = 0.0, weight = 0.0;
    // (The part that a face lies in may be taken up by the very block that has the face: then a place further out, as FallProjectedExposure does.)
    [loop] for (int go = 0; go < 3 && weight < 0.05; go++)
    {
        float3 at = clamp((cell + 1.0) * kept.y - 0.5, 0.0, most), low = floor(at), part = at - low;
        uint first = (uint)kept.x + (uint)low.x + (uint)low.y * row + (uint)low.z * layer;
        float4 a = float4(FallKeptShares[first], FallKeptShares[first + 1], FallKeptShares[first + row], FallKeptShares[first + row + 1]);
        first += layer;
        float4 b = float4(FallKeptShares[first], FallKeptShares[first + 1], FallKeptShares[first + row], FallKeptShares[first + row + 1]);
        float4 flat = float4((1.0 - part.x) * (1.0 - part.y), part.x * (1.0 - part.y), (1.0 - part.x) * part.y, part.x * part.y);
        float4 wa = a > 0.0 ? flat * (1.0 - part.z) : 0.0, wb = b > 0.0 ? flat * part.z : 0.0;
        weight = dot(wa, 1.0) + dot(wb, 1.0);
        sum = dot(wa, a) + dot(wb, b);
        cell += n * 0.1875;
    }
    // (With no air at all to be found the place is shut in: dry.)
    return weight < 0.05 ? 0.0 : saturate((sum / weight * 255.0 - 1.0) / 254.0);
}
#endif
