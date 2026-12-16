// Falling rain and snow close to the camera, drawn as things.
//
// (This text comes after the whole of the sky's own, of either weather: it goes by the sky's constants and uses a few of
// its sums. It is built apart from it, so that a change here builds none of the sky's shaders again. RainDrops.cs runs it.)
//
// The drops are one field that stands still. All of them fall, and are carried by the wind, with one and the same motion,
// so it is not the drops that are moved but the camera that goes through the field: up as they fall, against the wind as
// they are blown, and with its own steps. That is kept on the processor, in doubles (RainDrops.Move). A drop then is a
// place in the field, and where it is follows from nothing but its number: the field is cut into bricks, a brick has so
// many places in it, and each place is taken by chance from the brick's own count and the place's. Nothing is kept from
// one frame to the next and nothing is moved, and there are no rows, since no two places have anything to do with each other.
//
// How many. As many as fall near the camera cannot be drawn out to where they can still be told apart, and need not be: so
// from a few metres out there are fewer the further off, by the square of the distance, each standing for those left out.
// To have that without rings or swaps, every drop has a distance of its own at which it is given up, whatever way the
// camera came: it fades in over the last part of it and is there from then on. Drops that are given up early come from
// small bricks near the camera, those that last from larger bricks that reach further: level by level, each twice the
// last in size and reach. Near the camera the drops of all levels are there together, and make up the full number.
//
// What is done in a frame:
//   PSDropSky     the light that is the same for all of them, once: the sun, the sky, the ground, and the cloud's shadow on a few places round the camera.
//   CSDropBricks  looks at each brick of each level: is it in sight, near enough, and does it rain anywhere in it? One look at each. If so, its places are handed on in lots.
//   CSDropPlaces  goes over the places of those lots, throws out what is not there, not in sight, behind something or sheltered, lights the rest and writes them down.
//   VSDrop, PSDrop  put a thin strip on the screen for each, drawn out along the way it goes past the camera, and show in it what is behind it, bent.

#define DROP_SIDE 33        // bricks to a level each way, the camera's own in the middle of them
#define DROP_HALF 16
#define DROP_LOT 128        // how many places one group of the second pass goes over

cbuffer DropFrame : register(b1)
{
    float4 dropGo;          // xyz: the way a drop goes past the camera, along the world's axes, length 1; w: how far off the full number of drops reaches, metres
    float4 dropLong;        // how far a drop (x) and a flake (y) goes in one look, metres; how much fainter a drop (z) and a flake (w) is for being drawn out so far
    float4 dropWide;        // half as wide as a drop (x) and a flake (y) is, metres; the least half width either is drawn with, for each metre it is off (z); how strongly they are drawn (w)
    float4 dropSway;        // xy: how far through their swaying the flakes are, as angles; zw: one over the size of the picture in pixels
    float4 dropTops;        // the map of what stands over each place (RainTops.cs): xy where its first place is, metres east and north of the camera; z metres to a place; w over 0.5: there is one
    uint4 dropMost;         // how many drops (x) and how many lots (y) there is room for; z: how many levels; w: 1 when the pictures of the cloud, the rain and the air of each line are to hand
    float4 dropCrowd;       // x: how much of a line of sight the drops cover in the heaviest rain, one behind another (1: as much as there is of it); y: nearer than this, metres, a drop is one of the near ones, which are drawn last; z: how many of those there is room for; w: how far a flake's line lies across the way they all go, as a share of its length
    float4 dropFewer;       // what share of the drops (x) and of the flakes (y) is drawn: at speed each is a long line, and fewer of them say as much; z: how much stronger each is for those left out so that the picture is not drawn over too many times; w: the greater of the two shares in use
    int4 dropBrick[12];     // for each level: the brick of the field the camera is in
    float4 dropHere[12];    // xyz: where in that brick the camera is, metres east, north and up; w: the side of a brick, metres
    float4 dropReach[12];   // x: the nearest distance at which a drop of this level is given up, metres (the furthest is twice that); y: as far as any of it is looked for; z: how many places a brick has in the heaviest rain
};

// A drop to be drawn.
struct Drop
{
    float3 at;              // from the camera, metres along the world's axes
    uint shows;             // how strongly its middle shows (can be over 1: then more of it shows in full), and what distance and the rain in front of it leave of that; two halves
    uint light;             // the light it sends to the eye itself: red and green
    uint more;              // blue; and how much it brightens what is seen through it
    uint kind;              // how long it is against the others, a half; then a bit, 1 for a flake; 7 bits for which way a flake slides while it falls; and 8 for how big it is against the others
};

// How big a drop or a flake is against the others, from a number of its own (0 to 1). Most flakes are small, and a few are big soft ones.
float DropSize(float own, bool flake)
{
    return flake ? 0.55 + 1.1 * own * own : 0.7 + 0.6 * own;
}

RWByteAddressBuffer DropCounts : register(u0);      // at 0 how many lots there are, at 4 how many drops, at 8 how many near ones
RWByteAddressBuffer DropOrders : register(u1);      // what the card is told to do, written by itself: from 0 the groups of the second pass, from 16 the drawing, from 32 the drawing of the near ones
RWStructuredBuffer<uint2> DropLotsOut : register(u2);
RWStructuredBuffer<Drop> DropsOut : register(u3);
RWStructuredBuffer<Drop> DropsNearOut : register(u4);   // (apart, because they are the ones large enough to be looked at: drawn after all the others, no far speck is seen in front of them)
StructuredBuffer<uint2> DropLots : register(t70);
StructuredBuffer<Drop> DropsIn : register(t71);
Texture2D<float4> DropSky : register(t72);          // see PSDropSky
Texture2D<float> DropTops : register(t73);          // the height, over the camera, of the highest solid ground over each place, along the rain's way to the camera's height (-10000: none)

// ---- the light that is the same for all of them ------------------------------------------------------------------------

// Sixteen by sixteen places round the camera, as far out as drops are drawn: how much of the sun's light comes past the cloud. And in a row under them: the sunlight, the light of the sky, and the light off the ground.
float4 PSDropSky(VOut i) : SV_Target
{
    int2 at = int2(i.pos.xy);
    if (at.y >= 16)
    {
        float3 fromSky, fromGround;
        AllRound(-planet.xyz, fromSky, fromGround);
        return float4(at.x == 0 ? Sunlight(-planet.xyz) : at.x == 1 ? fromSky : fromGround, 1.0);
    }

    float2 off = ((at + 0.5) / 8.0 - 1.0) * fallsAt.w;
    return Passes(Shade(fallsSide.xyz * off.x + fallsNorth.xyz * off.y, 4));
}

// ---- where the drops are -----------------------------------------------------------------------------------------------

// Four numbers by chance from four: the same from the same, and nothing to see between neighbours. (M. Jarzynski and M. Olano, 'Hash Functions for GPU Rendering', 2020: pcg4d.)
uint4 DropChance(uint4 v)
{
    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.w;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    v.w += v.y * v.z;
    v ^= v >> 16u;
    v.x += v.y * v.w;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    v.w += v.y * v.z;
    return v;
}

// A place or a way along the world's axes, as the camera has it: to its right, up, and ahead.
float3 DropInView(float3 p)
{
    return float3(dot(p, right.xyz), dot(p, up.xyz), -dot(p, back.xyz));
}

// How far ahead of the camera whatever solid is drawn at a place of the picture is.
float DropSolid(float2 uv)
{
    float depth = Depth.SampleLevel(Exact, uv, 0);
    return depth > 0.0 ? abs(lens.w / (depth + lens.z)) : 1e9;
}

// How hard it rains or snows at a place `p` metres east, north and up of the camera, as a share of the hardest. What is
// falling is asked where the curtain it belongs to crosses the camera's height; snow blown along the ground is asked
// straight under the place itself, with how high the place is: it goes by the ground there.
float DropRain(float3 p)
{
    float scale = 1.0 / (2.0 * RainReach());
    float4 fallen = RainMap.SampleLevel(Smooth, saturate(0.5 + (p.xy - falls.xy * (p.z * 0.9 * rooms.z)) * scale), 0);
    float4 blown = RainMap.SampleLevel(Smooth, saturate(0.5 + p.xy * scale), 0);
    return saturate(RainWith(float4(fallen.r, blown.gba), p.z) / max(tall.y, 0.01));
}

// Whether a grid's blocks stand between a lamp and a place its light would fall (both from the
// camera): 1 if so. A lamp shut in a building lights the room it is in, not the rain outside.
// Looked for from the lamp towards the place for up to 24 cells (the walls round a lamp are near
// the lamp), beginning a cell and a half out from the lamp: the lamp is a block itself and its own cell is solid.
float LampWalled(float3 lamp, float3 place)
{
    int count = (int)(rooms.x + 0.5);
    [loop] for (int e = 0; e < count; e++)
    {
        float3 cell = InCells(e, lamp), along = InCells(e, place) - cell;
        float cells = max(abs(along.x), max(abs(along.y), abs(along.z)));
        if (cells > 1.5 && SolidOnLine(e, cell, along / cells, 1.5, min(cells, 25.5)) > 0.5)
            return 1.0;
    }

    return 0.0;
}

// How many drops there are for how hard it is raining at a place (0 to 1 of the heaviest), as a share of the most.
//
// More than in step with the rain, so that they gather where it is heavy and are few where it is light; and none at all
// below a little rain, an eighth of the heaviest. Everything that can be seen as a column or a curtain of rain has drops
// in it, thinly in the faint parts and thickly in the dense: the faint even rain a shower is drawn with out to its edge
// has about one drop for every twenty a downpour has, and the gaps the gusts leave between the sheets have none.
// (The cut used to be at three tenths. That is above what most of a light or middling shower ever reaches: its columns
// were plain to see and had no drops in them at all, and drops appeared only in the few cores that got over the cut.)
float DropsFor(float there)
{
    float over = saturate((there - 0.12) / 0.88);
    return over * sqrt(over);
}

// What is falling there, by itself: without the snow that is blown along the ground.
float DropFallen(float3 p)
{
    return saturate(RainMap.SampleLevel(Smooth, saturate(0.5 + (p.xy - falls.xy * (p.z * 0.9 * rooms.z)) / (2.0 * RainReach())), 0).r / max(tall.y, 0.01));
}

// One brick of one level, a thread each.
[numthreads(64, 1, 1)]
void CSDropBricks(uint3 id : SV_DispatchThreadID)
{
    uint level = id.y, n = id.x;
    if (n >= DROP_SIDE * DROP_SIDE * DROP_SIDE || level >= dropMost.z)
        return;

    uint3 place = uint3(n % DROP_SIDE, (n / DROP_SIDE) % DROP_SIDE, n / (DROP_SIDE * DROP_SIDE));
    float side = dropHere[level].w;
    float3 middle = (float3((int3)place - DROP_HALF) + 0.5) * side - dropHere[level].xyz;

    // Near enough? (A drop is taken to stand where its middle is, so a brick is given the length of one and its sway besides.)
    float round = side * 0.8661 + max(dropLong.x, dropLong.y) * 0.7 + 0.1;
    if (length(middle) - round > dropReach[level].y)
        return;

    // In sight?
    float3 v = DropInView(fallsSide.xyz * middle.x + fallsNorth.xyz * middle.y + fallsUp.xyz * middle.z);
    float2 over = abs(v.xy) - lens.xy * v.z;
    if (v.z < -round || any(over > round * sqrt(1.0 + lens.xy * lens.xy)))
        return;

    // And does it rain in it? By the map of the most rain anywhere near each place, asked over the whole of the brick: no
    // two of the looks are further apart than that map's own places reach (see PSRainMost).
    float have = 1.0;
    if (falls.z > 0.5)
    {
        float scale = 1.0 / (2.0 * RainReach()), most = 0.0;
        float2 here = middle.xy - falls.xy * (middle.z * 0.9 * rooms.z);
        [unroll] for (int y = -1; y <= 1; y++)
            [unroll] for (int x = -1; x <= 1; x++)
                most = max(most, RainMost.SampleLevel(Exact, saturate(0.5 + (here + float2(x, y) * (side * 0.5)) * scale), 0));
        [branch] if (drifty.x > 0.001)
        {
            [unroll] for (int y2 = -1; y2 <= 1; y2++)
                [unroll] for (int x2 = -1; x2 <= 1; x2++)
                    most = max(most, RainMost.SampleLevel(Exact, saturate(0.5 + (middle.xy + float2(x2, y2) * (side * 0.5)) * scale), 0));
        }

        have = DropsFor(saturate(most * 1.15 / max(tall.y, 0.01)));
    }

    // (The places are in order of how hard it has to rain for a drop to be there: so only the first so many are looked at.)
    uint places = (uint)ceil(dropReach[level].z * have * dropFewer.w);
    if (places == 0)
        return;

    uint lots = (places + DROP_LOT - 1) / DROP_LOT, first;
    DropCounts.InterlockedAdd(0, lots, first);
    uint which = place.x | (place.y << 6) | (place.z << 12) | (level << 18);
    [loop] for (uint k = 0; k < lots && first + k < dropMost.y; k++)
        DropLotsOut[first + k] = uint2(which | ((min(places - k * DROP_LOT, DROP_LOT) - 1) << 22), k * DROP_LOT);
}

// What was counted, as orders for the card: never more than there is room for.
[numthreads(1, 1, 1)]
void CSDropOrders()
{
    DropOrders.Store3(0, uint3(min(DropCounts.Load(0), dropMost.y), 1, 1));
    DropOrders.Store4(16, uint4(min(DropCounts.Load(4), dropMost.x) * 6, 1, 0, 0));
    DropOrders.Store4(32, uint4(min(DropCounts.Load(8), (uint)dropCrowd.z) * 6, 1, 0, 0));
}

// The drop at one place of the field, if there is one to be seen. The tests are in order of what they cost.
bool DropThere(uint2 lot, uint number, out Drop drop)
{
    drop = (Drop)0;
    uint level = (lot.x >> 18) & 15;
    int3 off = int3(lot.x & 63, (lot.x >> 6) & 63, (lot.x >> 12) & 63) - DROP_HALF;
    uint4 chance = DropChance(uint4(asuint(dropBrick[level].xyz + off), number | (level << 24)));
    float3 p = (off + (chance.xyz >> 8) * (1.0 / 16777216.0)) * dropHere[level].w - dropHere[level].xyz;      // metres east, north and up of the camera
    float2 own = float2(chance.w & 0xFFFF, chance.w >> 16) * (1.0 / 65536.0);

    // Near enough: by this drop's own distance, and by how far off drops are drawn at all.
    float away = length(p), gone = dropReach[level].x / sqrt(1.0 - 0.75 * own.x);
    float fades = saturate((1.0 - away / gone) / 0.15) * saturate((1.0 - away / fallsAt.w) / 0.22);
    if (fades <= 0.0 || away < 0.15)
        return false;

    uint4 more = DropChance(chance.wxyz);
    float4 vary = (more >> 8) * (1.0 / 16777216.0);
    bool flake = vary.x < trust.z;
    // (A flake does not come straight down as a drop does: it is light and flat, and slides a few centimetres from side to side, each in its own time.)
    if (flake)
        p.xy += float2(sin(dropSway.x + vary.y * 6.2831853), cos(dropSway.y + vary.y * 6.2831853)) * 0.035;

    // In sight: not if both its ends are past the same side of the picture.
    float3 at = fallsSide.xyz * p.x + fallsNorth.xyz * p.y + fallsUp.xyz * p.z;
    float longer = 0.65 + 0.7 * vary.z;
    float3 v = DropInView(at), go = DropInView(dropGo.xyz) * ((flake ? dropLong.y : dropLong.x) * longer * 0.5);
    float3 a = v - go, b = v + go;
    uint sized = more.x & 255;
    float own1 = (flake ? dropWide.y : dropWide.x) * DropSize(sized / 255.0, flake), wide = max(own1, dropWide.z * away);
    float2 spare = (wide * 1.5) * sqrt(1.0 + lens.xy * lens.xy);
    if (max(a.z, b.z) < 0.2 || any(min(abs(a.xy) * sign(a.xy * b.xy) - lens.xy * a.z, abs(b.xy) - lens.xy * b.z) > spare))
        return false;

    // How strongly it shows: less where it is drawn wider than it is, more for each that it stands for.
    float stands = max(away / dropGo.w, 1.0);
    float shows = min(own1 / wide * stands * stands * dropFewer.z, 1.0) * (0.4 + 0.6 * vary.w) * dropWide.w * (flake ? dropLong.w : dropLong.z);

    // Whether it rains hard enough there for this one to be there.
    float rains = 1.0;
    [branch] if (falls.z > 0.5)
        rains = DropRain(p);
    float places = dropReach[level].z * (flake ? dropFewer.y : dropFewer.x), many = falls.z > 0.5 ? DropsFor(rains) : 1.0;
    fades *= saturate((places * many - (number + own.y)) / max(places * 0.1, 1e-3));
    if (fades * shows <= 0.003)
        return false;

    // How crowded it is there. However many there are, they do not come to a wall: past a point each shows the less for all the
    // others. (It is the far ones that crowd. The few close by hide next to nothing, and are what is looked at: they stay plain.)
    // That goes by the rain all along the line of sight, looked up near by, half way out and far off: the drops of a shower
    // that stands across a field with clear air before it are few on any line, and are seen as plainly as any.
    float crowd = dropCrowd.x * saturate((away - 3.0) / 15.0);
    [branch] if (falls.z > 0.5 && crowd > 0.4)
    {
        float3 toFar = p * (fallsAt.w / away);
        crowd *= max((DropsFor(DropFallen(toFar * 0.12)) + DropsFor(DropFallen(toFar * 0.3)) + DropsFor(DropFallen(toFar * 0.7))) / 3.0, 0.2 * many);
    }

    shows *= pow(min(1.4 / max(crowd, 1e-3), 1.0), 0.8);
    if (fades * shows <= 0.003)
        return false;

    // Ground over it: in a cave, under an overhang. (The place it will fall to at the camera's height, or fell through, says which column of the map it is in.)
    [branch] if (dropTops.w > 0.5)
    {
        float2 foot = (p.xy + falls.xy * p.z - dropTops.xy) / dropTops.z;
        if (all(foot >= 0.0) && all(foot < 128.0) && DropTops.Load(int3((int2)foot, 0)) > p.z)
            return false;
    }

    // Behind something: its middle and both its ends.
    float2 uv = 0.5 + float2(0.5, -0.5) * v.xy / (max(v.z, 0.05) * lens.xy);
    float solid = DropSolid(saturate(uv));
    [branch] if (v.z > 0.1 && solid < v.z - 0.1)
    {
        float2 uvA = 0.5 + float2(0.5, -0.5) * a.xy / (max(a.z, 0.05) * lens.xy), uvB = 0.5 + float2(0.5, -0.5) * b.xy / (max(b.z, 0.05) * lens.xy);
        if (a.z > 0.1 && b.z > 0.1 && DropSolid(saturate(uvA)) < a.z - 0.1 && DropSolid(saturate(uvB)) < b.z - 0.1)
            return false;
    }

    // Under a roof, or in a room (the grids' own maps).
    [branch] if (rooms.x > 0.5)
    {
        if (RainStopped(at) > 0.5)
            return false;
    }

    // ---- its light, worked out where it is ----

    float3 sunlight = DropSky.Load(int3(0, 16, 0)).rgb, fromSky = DropSky.Load(int3(1, 16, 0)).rgb, fromGround = DropSky.Load(int3(2, 16, 0)).rgb;
    float passes = DropSky.SampleLevel(Smooth, clamp(8.0 + p.xy / fallsAt.w * 8.0, 0.5, 15.5) / float2(16.0, 17.0), 0).r;
    float sunOn = passes;
    [branch] if (tuneC.w > 0.5)
        sunOn *= SunReaches(at);

    float3 lamps = 0.0;
    int count = (int)(falls4.y + 0.5);
    [loop] for (int n = 0; n < count; n++)
    {
        float3 to = lampAt[n].xyz - at;
        float far = length(to), reach = saturate(1.0 - far / max(lampAt[n].w, 0.01));
        [branch] if (reach > 0.0)
        {
            float lights = reach * reach * (lampHue[n].w > -0.5 ? smoothstep(lampHue[n].w, lampHue[n].w + 0.12, dot(-to / max(far, 1e-3), lampAim[n].xyz)) : 1.0);
            [branch] if (lights > 0.001 && rooms.x > 0.5)
                lights *= 1.0 - LampWalled(lampAt[n].xyz, at);
            lamps += lampHue[n].rgb * lights;
        }
    }

    // What is between the drop and the eye: the rain itself (evenly, by how hard it falls here and there), and the air.
    float3 dir = at / away;
    float thick = 0.0;
    [branch] if (falls.z > 0.5)
        thick = 0.5 * (rains + saturate(RainMap.SampleLevel(Smooth, 0.5, 0).r / max(tall.y, 0.01))) * tall.y * 1.2e-3 * 1.1 * lerp(1.0, trust2.x, trust.z);
    float left = exp(-thick * away);
    [branch] if (airGrid.y > 0.5)
        left *= dot(AirShowsTo(dir, saturate(uv), away), float3(0.3, 0.5, 0.2));
    fades *= left;

    float3 flashes = Flashes(at) * ground.y, light;
    float gathers = 0.0;
    if (flake)
    {
        // A flake is not clear water and does nothing a lens does: it is white, it hides what is behind it, and it is seen by
        // the light that falls on it, from the sun where the sun reaches it and from the sky and the ground all round (less
        // under cloud), from lamps near by, and from lightning. Lit as the curtain of snow it is part of is lit, so the
        // flakes close by and the white wall they thicken into further off are one thing.
        float under = 1.0 - 0.85 * trust2.y * (1.0 - passes);
        light = (sunlight * (0.75 * sunOn) + (fromSky + fromGround) * (2.0 * under)) * (tuneG.x * 0.25 / 1.1) * sunGives.rgb + lamps * (1.4 * rainWay.w) + flashes * 0.6;
    }
    else
    {
        float3 daylight = (sunlight * (0.25 * sunOn) + fromSky + fromGround) * ground.y * sunGives.rgb;

        // How brightly a drop shows. As set (falls2.w), against anything dark: the ground, a hillside, a ship. But up in the
        // rain itself, or in cloud, what is behind a drop is the same even grey as what is round it, and a clear drop over
        // even grey is nothing at all: the drops were there and could not be seen, so rain seemed only to fall near the
        // ground. There a drop is seen by the light it throws itself, which is a good deal of what falls on it from all
        // round. So where the air, the rain and the cloud in front of what the game drew are themselves bright (`veiled`: as
        // bright as half the daylight, or more), a drop shows as if set to 1.6, whatever it is set to; where they are not,
        // exactly as set.
        float veiled = 0.0;
        [branch] if (dropMost.w > 0)
        {
            uint2 size;
            WasAir.GetDimensions(size.x, size.y);
            int3 pixel = int3(saturate(uv) * (size - 1.0) + 0.5, 0);
            float4 air = WasAir.Load(pixel), behind = WasBehind.Load(pixel), rain = WasRain.Load(pixel), cloud = solid < 1e8 ? WasUp.Load(pixel) : Was.Load(pixel);
            float3 added = air.rgb + (airGrid.y > 0.5 ? 1.0 : air.a) * (rain.rgb + (1.0 - rain.a) * (cloud.rgb + (1.0 - cloud.a) * behind.rgb));
            veiled = saturate(dot(added, float3(0.3, 0.5, 0.2)) / max(dot(daylight, float3(0.3, 0.5, 0.2)) * 0.5, 1e-5));
        }

        // A drop is clear water: it has no colour of its own, it gathers light like a lens. So it mostly makes brighter
        // whatever is seen through it, and adds a little of the daylight from all round that it scatters. (A lamp's light on
        // a drop counts for a good deal more than the daylight's does, weight for weight: a drop in a beam is lit from one
        // side against the dark and throws the light back at the eye, which is why rain shows so plainly in a headlamp.
        // And it does not go by the setting for how brightly drops show against what is behind them: turned down, that took the lamps down with it.)
        // And so a few drops here and there are all brighter than what is behind them. But where they are so many that they cover
        // most of it, that would make the whole picture brighter the harder it rains. There some gather light and others, which
        // have something darker in them, take it away: the rain is as plain to see, and no brighter on the whole.
        float shown = max(falls2.w, 1.6 * veiled), each = lerp(1.0, vary.w * 1.8 - 0.9, crowd / (crowd + 0.8));
        gathers = max(0.9 * shown * each, -0.45);
        light = daylight * (0.06 * shown * max(each, 0.0)) + lamps * (0.9 * rainWay.w) + flashes * 0.5;
    }

    drop.at = at;
    drop.shows = f32tof16(shows) | (f32tof16(fades) << 16);
    drop.light = f32tof16(light.r) | (f32tof16(light.g) << 16);
    drop.more = f32tof16(light.b) | (f32tof16(gathers) << 16);
    drop.kind = f32tof16(longer) | (flake ? 0x10000 : 0) | ((more.y & 127) << 17) | (sized << 24);
    return true;
}

groupshared uint DropKept, DropFrom, DropKeptNear, DropFromNear;

[numthreads(DROP_LOT, 1, 1)]
void CSDropPlaces(uint3 group : SV_GroupID, uint one : SV_GroupIndex)
{
    if (one == 0)
    {
        DropKept = 0;
        DropKeptNear = 0;
    }

    GroupMemoryBarrierWithGroupSync();

    uint2 lot = DropLots[group.x];
    Drop drop = (Drop)0;
    bool there = false;
    [branch] if (one <= ((lot.x >> 22) & 127))
        there = DropThere(lot, lot.y + one, drop);

    // (The drops of a group are counted among themselves first, and the group asks for room once: thousands of groups asking once each, not a million drops.)
    uint mine = 0;
    bool near = there && dot(drop.at, drop.at) < dropCrowd.y * dropCrowd.y;
    if (near)
        InterlockedAdd(DropKeptNear, 1, mine);
    else if (there)
        InterlockedAdd(DropKept, 1, mine);
    GroupMemoryBarrierWithGroupSync();
    if (one == 0)
    {
        DropCounts.InterlockedAdd(4, DropKept, DropFrom);
        DropCounts.InterlockedAdd(8, DropKeptNear, DropFromNear);
    }

    GroupMemoryBarrierWithGroupSync();
    if (near)
    {
        if (DropFromNear + mine < (uint)dropCrowd.z)
            DropsNearOut[DropFromNear + mine] = drop;
    }
    else if (there && DropFrom + mine < dropMost.x)
        DropsOut[DropFrom + mine] = drop;
}

// ---- the drawing -------------------------------------------------------------------------------------------------------

struct DropSeen
{
    float4 pos : SV_Position;
    float3 on : TEXCOORD0;                              // across the strip, -1 to 1; along it, in half widths from the drop's one end; how far ahead of the camera
    nointerpolation float4 light : TEXCOORD1;           // its own light, and how much it brightens what is seen through it
    nointerpolation float4 more : TEXCOORD2;            // how strongly its middle shows; what is left of that; how long it is, in half widths; 1 for a flake
    nointerpolation float4 bends : TEXCOORD3;           // a drop: how far it moves what is seen through it, for the side of its middle (xy) and for all of it (z), as shares of the picture.  A flake: how bright full daylight would make it (rgb), and how much brighter than what is behind it it is at least (w)
};

DropSeen VSDrop(uint id : SV_VertexID)
{
    DropSeen o;
    Drop drop = DropsIn[id / 6];
    uint corner = id % 6;
    corner = corner < 3 ? corner : corner == 3 ? 2 : corner == 4 ? 1 : 3;
    bool flake = (drop.kind & 0x10000) != 0, far = corner >= 2;
    float longer = f16tof32(drop.kind & 0xFFFF), away = length(drop.at), own = (flake ? dropWide.y : dropWide.x) * DropSize((drop.kind >> 24) / 255.0, flake);

    // Its two ends: where it is at the beginning and at the end of one look. (What of it is behind the eye is cut off.)
    float3 v = DropInView(drop.at), go = DropInView(dropGo.xyz) * ((flake ? dropLong.y : dropLong.x) * longer * 0.5);
    if (flake)
    {
        // (Each flake slides a way of its own as it comes down: no two go quite alike, unless they go past so fast that it does not show.)
        float slides = ((drop.kind >> 17) & 127) * (6.2831853 / 128.0);
        go += float3(cos(slides), sin(slides), 0.0) * (length(go) * dropCrowd.w);
    }

    float3 a = v - go, b = v + go;
    const float nearest = 0.12;
    if (a.z < nearest)
        a = lerp(b, a, saturate((b.z - nearest) / max(b.z - a.z, 1e-5)));
    else if (b.z < nearest)
        b = lerp(a, b, saturate((a.z - nearest) / max(a.z - b.z, 1e-5)));
    a.z = max(a.z, nearest);
    b.z = max(b.z, nearest);

    // On the picture, a metre ahead of the eye. The strip is never thinner than can be seen, and reaches half its width past both ends: a drop that comes straight at the eye is a dot and not nothing.
    float2 from = a.xy / a.z, to = b.xy / b.z, way = to - from;
    float reach = length(way), halfA = max(own / a.z, dropWide.z), halfB = max(own / b.z, dropWide.z);
    way = reach > 1e-6 ? way / reach : float2(0.0, 1.0);
    float2 side = float2(way.y, -way.x);
    float across = (corner & 1) ? 1.0 : -1.0, wide = far ? halfB : halfA, z = far ? b.z : a.z, lengthNow = reach / max(0.5 * (halfA + halfB), 1e-6);
    float2 spot = (far ? to + way * halfB : from - way * halfA) + side * (across * wide);

    o.pos = float4(spot / lens.xy * z, 0.5 * z, z);
    o.on = float3(across, far ? lengthNow + 1.0 : -1.0, z);
    o.light = float4(f16tof32(drop.light & 0xFFFF), f16tof32(drop.light >> 16), f16tof32(drop.more & 0xFFFF), f16tof32(drop.more >> 16));
    o.more = float4(f16tof32(drop.shows & 0xFFFF), f16tof32(drop.shows >> 16), lengthNow, flake ? 1.0 : 0.0);
    if (flake)
        o.bends = float4((DropSky.Load(int3(0, 16, 0)).rgb * 0.75 + (DropSky.Load(int3(1, 16, 0)).rgb + DropSky.Load(int3(2, 16, 0)).rgb) * 2.0) * (tuneG.x * 0.25 / 1.1) * sunGives.rgb,
            lerp(1.15, 1.5, saturate(1.0 - away / 50.0)));
    else
    {
        // What is seen through a drop is not what is straight behind it: a drop bends the view like a lens, turned over and pulled in from the sides (falls4.x: how far).
        float bend = falls4.x * 0.03 / max(away, 0.6);
        o.bends = float4(-0.6 * side.x * bend, 0.6 * side.y * bend, -bend, 0.0);
    }

    return o;
}

// What is drawn is laid over the picture by its fourth number: so much of the drop, and the rest of what was there.
float4 PSDrop(DropSeen i) : SV_Target
{
    // Where it is past something solid, it is hidden; and just in front of it, half seen, so that it is not cut off along a line.
    float2 uv = i.pos.xy * dropSway.zw;
    float clear = saturate((DropSolid(uv) - i.on.z) * 8.0) * saturate((i.on.z - 0.2) * 1.6);

    // Its shape: round at both ends, strongest along its middle, and if it is drawn out long, thin towards the ends.
    float past = i.on.y - clamp(i.on.y, 0.0, i.more.z), middle = 1.0 - length(float2(i.on.x, past));
    float along = (i.on.y + 1.0) / (i.more.z + 2.0);
    float ends = lerp(1.0, smoothstep(0.0, 0.25, along) * smoothstep(0.0, 0.25, 1.0 - along), saturate(i.more.z * 0.33));
    clip(min(middle, clear) - 0.002);

    float4 result;
    [branch] if (i.more.w > 0.5)
    {
        // A flake is never darker than what is behind it. It is white, and thin: under the same light as the ground it is seen
        // against it is the brighter of the two, and against a bright sky or a wall of lit mist the light comes on through it.
        // So it is at least a clear step brighter than what is behind it, the near ones most, up to what full daylight would
        // make it (and no dimmer than that background, however bright).
        float hides = saturate(middle * middle * 1.35 * ends * i.more.x) * i.more.y * clear;
        float3 behind = BehindRain.SampleLevel(Smooth, uv, 0).rgb;
        float3 lifted = max(behind * i.bends.w, min(behind * 1.7 + 0.0005, i.bends.rgb));
        result = float4(max(i.light.rgb, lifted) * hides, hides);
    }
    else
    {
        float hides = saturate(middle * ends * i.more.x) * i.more.y * clear;
        float3 seen = falls4.x > 0.001 ? BehindRain.SampleLevel(Smooth, uv + i.bends.xy * i.on.x + float2(0.0, i.bends.z), 0).rgb : BehindRain.SampleLevel(Smooth, uv, 0).rgb;
        result = float4((seen * (1.0 + i.light.w * hides) + i.light.rgb) * hides, hides);
    }

    return result;
}
