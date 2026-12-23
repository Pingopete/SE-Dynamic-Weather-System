// Falling rain and snow close to the camera, drawn as things.
#include "RainDirections.hlsl"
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
// That one motion is that of the steady wind. What the gusts do to it each drop finds out for itself: it asks the one field of the gusts (Gusts.hlsli) at its own place,
// and is moved from where the steady wind has it by what that gust has added over the last while (DropCarried). So a gust that crosses the view is seen in
// what falls just where it is, and nowhere else. (Where there are no smallest gusts, all go with the gust at the camera, as they did before there were any.)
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
#define DROP_LOT 256        // how many places one group of the second pass goes over (a power of two, 1024 at the most: CSDropBricks writes it in ten bits)

cbuffer DropFrame : register(b1)
{
    float4 dropGo;          // xyz: the way a drop goes past the camera, along the world's axes, length 1; w: how far off the full number of drops reaches, metres (as the far ones are reckoned; every drop close by is there out to dropReach[0].x, which can be more)
    float4 dropLong;        // how far a drop (x) and a flake (y) goes in one look, metres; how far a drop goes in one look for one who stands still (z), metres; how much fainter a flake (w) is for being drawn out so far
    float4 dropWide;        // half as wide as a drop (x) and a flake (y) is, metres; the least half width either is drawn with, for each metre it is off (z); how strongly they are drawn (w)
    float4 dropSway;        // xy: how far through their swaying the flakes are, as angles; zw: one over the size of the picture in pixels
    uint4 dropMost;         // how many drops (x) and how many lots (y) there is room for; z: how many levels; w: 1 if the pictures of the cloud, the rain and the air on each line are to hand, and 2 besides for the coloured view of what keeps the drops off
    float4 dropCrowd;       // x: how much of a line of sight the drops cover in the heaviest rain, one behind another (1: as much as there is of it); y: nearer than this, metres, a drop is one of the near ones, which are drawn last; z: how many of those there is room for; w: how far a flake's line lies across the way they all go, as a share of its length
    float4 dropFewer;       // what share of the drops (x) and of the flakes (y) is drawn: at speed each is a long line, and fewer of them say as much; z: how much stronger each is for those left out so that the picture is not drawn over too many times; w: the greater of the two shares in use
    float4 dropLight;       // x: what share of the drops is drawn for the speed alone (as dropFewer.x, before what is left out for the picture's sake); y: the faintest a drop drawn out long is made; z: how long at the most one further off is drawn, metres; w: how much of the light of a real drop it is given, 1 for two fifths of it
    float4 dropPowderGo;     // xyz direction past the camera, w streak length
    float4 dropPowderHere[3]; // independent vertical position within each brick
    int4 dropBrick[12];     // for each level: the brick of the field the camera is in
    float4 dropHere[12];    // xyz: where in that brick the camera is, metres east, north and up; w: the side of a brick, metres
    float4 dropReach[12];   // x: the nearest distance at which a drop of this level is given up, metres (the furthest is twice that); y: as far as any of it is looked for; z: how many places a brick has in the heaviest rain; w: how steeply they are given up with the distance (1: by its square. More in the first level, where every drop is there further out than that comes to)
    // Each drop goes with the gust where it is itself (DropCarried). All 0 with the setting for the smallest gusts at 0: then the whole field goes with the gust at the camera, and that is in its own motion.
    float4 dropGust;        // x: the wind they are carried by, m/s (0: as above); y: how far a drop well over the ground is set back for each m/s of its gust, metres; z: how high the camera is over the ground, metres; w: the furthest any is moved, metres
    float4 dropWind;        // xy: which way the wind blows, east and north; z: how long a flake goes before it is let begin again, seconds; w: how far through that time they are
    float4 dropPast;        // how a drop goes past the camera, m/s: x, y, z east, north and up; w: up, for blown powder
    float4 dropGust2;       // x: how much stronger the short gusts are where the camera is (as for the wind there); y: how much of its gust a drop close to the ground has taken on
};

// A drop to be drawn.
struct Drop
{
    float3 at;              // from the camera, metres along the world's axes
    uint shows;             // how strongly its middle shows (can be over 1: then more of it shows in full), and what distance and the rain in front of it leave of that; two halves
    uint light;             // the light it sends to the eye itself: red and green
    uint more;              // blue; and how much of what is straight behind it is seen through it
    uint kind;              // how long it is against the others, a half; then a bit, 1 for a flake; 7 bits for which way a flake slides while it falls; and 8 for how big it is against the others
    uint goes;              // how much faster than the mean wind it goes, m/s along the wind, a half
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
Texture2D<float4> DropWide : register(t74);         // see PSDropWide

// ---- the light that is the same for all of them ------------------------------------------------------------------------

// The GBA channels after the rain value hold direct sunlight for snow
// below, level with and above the camera. Share the expensive ridge and
// cloud tests across 16 x 16 sites, keeping local cascades per particle.
float FlakeSun(float3 p)
{
    float3 rel = p - planet.xyz;
    float r = max(length(rel), 1.0);
    float tangent = sqrt(max(0.0, (r - tuneF.y) * (r + tuneF.y)));
    float open = smoothstep(-0.005, 0.005, (dot(rel, sun.xyz) + tangent) / r);
    [branch] if (open <= 0.0) return 0.0;
    open *= 1.0 - Ridge(p, 12);
    [branch] if (open <= 0.0) return 0.0;
    // Same cloud detail and four sample offsets as PSShade. Diffuse
    // transmission is already present in the separately sampled sky.
    float direct = 0.0;
    [loop] for (int n = 0; n < 4; ++n)
        direct += CloudBeam(max(ShadeAt(p, 10, true, (n + 0.5) * 0.25), 0.0));
    return open * (0.25 * direct);
}

float FlakeVisibility(float3 light, float up, float radius)
{
    float h = clamp(up / max(0.6 * radius, 0.01), -1.0, 1.0);
    return lerp(light.y, h < 0.0 ? light.x : light.z, abs(h));
}

// The last row stores sunlight, sky light, ground light and diffuse light.
// Texel 3 of that row holds the mean diffuse light for all nearby flakes.
float4 PSDropSky(VOut i) : SV_Target
{
    int2 at = int2(i.pos.xy);
    if (at.y >= 16)
    {
        // (With the record of light: what the cloud over the camera lets down, grey, and not the light of a clear sky.)
        float daylight;
        float3 fromSky, fromGround, mean;
        [branch] if (recOn.w > 0.5)
        {
            daylight = RecUnder(-planet.xyz, fromSky, fromGround, mean);
            fromSky *= airGives.rgb;
            fromGround *= airGives.rgb;
        }
        else
            daylight = AllRound(-planet.xyz, fromSky, fromGround);
        if (at.x == 3)
        {
            float lying = saturate(Kept.SampleLevel(Round, MapPlace(normalize(-planet.xyz)), 0.0).g * 2.5);
            return float4(0.5 * SnowDiffuse(fromSky + fromGround, lying, daylight), 1.0);
        }
        return float4(at.x == 0 ? Sunlight(-planet.xyz) : at.x == 1 ? fromSky : fromGround, 1.0);
    }

    float2 off = ((at + 0.5) / 8.0 - 1.0) * fallsAt.w;
    float3 p = fallsSide.xyz * off.x + fallsNorth.xyz * off.y;
    float rain = Passes(Shade(p, 4));
    [branch] if (trust.z <= 0.0 && (drifty.x <= 0.001 || snowLook.z <= 0.0))
        return rain;
    float3 riseAt = fallsUp.xyz * (0.6 * fallsAt.w);
    return float4(rain, FlakeSun(p - riseAt), FlakeSun(p), FlakeSun(p + riseAt));
}

float3 DropSnowLight()
{
    // Keep the old half-float rounding for offline comparisons. In play this takes one read.
    [branch] if (snowLook.y <= 0.0)
        return DropSky.Load(int3(1, 16, 0)).rgb + DropSky.Load(int3(2, 16, 0)).rgb;
    return 2.0 * DropSky.Load(int3(3, 16, 0)).rgb;
}

// The picture behind the drops, made small (64 by 36): what a drop shows of the world round it is a wide cone of it, so
// it is read from this, a few times a drop, and not from the whole picture. Each place is the mean of 64 looks spread
// over its part of the picture, so that no small bright thing makes one place jump as the camera turns.
float4 PSDropWide(VOut i) : SV_Target
{
    float2 cell = 1.0 / float2(64.0, 36.0), corner = floor(i.pos.xy) * cell;
    float3 sum = 0.0;
    [unroll] for (int y = 0; y < 8; y++)
        [unroll] for (int x = 0; x < 8; x++)
            sum += BehindRain.SampleLevel(Smooth, corner + (float2(x, y) + 0.5) * (cell / 8.0), 0).rgb;
    float4 average = float4(sum / 64.0, 1.0);
    return BadWeatherPixel(average) ? float4(0.0, 0.0, 0.0, 1.0) : average;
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
float DropsFor(float there);
float DropRain(float3 p, out float driftShare, out float count)
{
    float scale = 1.0 / (2.0 * RainReach());
    float4 fallen = RainMap.SampleLevel(Smooth, saturate(0.5 + (p.xy - falls.xy * (p.z * 0.9 * rooms.z)) * scale), 0);
    float4 blown = RainMap.SampleLevel(Smooth, saturate(0.5 + p.xy * scale), 0);
    float total = RainWith(float4(fallen.r, blown.gba), p.z);
    float base = max(tall.y, 0.01);
    float shower = saturate(fallen.r / base), all = saturate(total / base);
    // Scale only the additional particle count. Density above 1x can
    // request more slots even where the normal count has saturated.
    float natural = DropsFor(shower);
    float powder = max(0.0, DropsFor(all) - natural) * snowLook.z;
    count = natural + powder;
    driftShare = powder / max(count, 1e-6);
    return all;
}

// Whether a grid's blocks stand between a lamp and a place its light would fall (both from the
// camera): 1 if so. A lamp shut in a building lights the room it is in, not the rain outside.
// Looked for from the lamp towards the place for up to 24 cells (the walls round a lamp are near
// the lamp), beginning a cell and a half out from the lamp: the lamp is a block itself and its own cell is solid.
float LampWalled(float3 lamp, float3 place)
{
    int count = (int)(fallHead.x + 0.5);
    [loop] for (int e = 0; e < count; e++)
    {
        float3 cell = FallInCells(e, lamp), along = FallInCells(e, place) - cell;
        float cells = max(abs(along.x), max(abs(along.y), abs(along.z)));
        if (cells > 1.5 && FallSolidOnLine(e, cell, along / cells, 1.5, min(cells, 25.5)) > 0.5)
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

// ---- the gust where a drop is --------------------------------------------------------------------------------------------
//
// The field goes with the steady wind, and the gusts, which that same wind carries along, stand still in it. So a drop stays in the gust it is in, and goes faster or slower than the field by one speed all its way down.
// Nothing need be kept for that: where it is, is where it would be without, and what that speed has made of it.
//   Rain comes down in a second or so from as high as it matters. It is set back upwind by as much as its gust will have carried it by the time it lands: it lands where it would have, and leans.
//   A flake is in the air far longer, and two in neighbouring gusts would drift apart without end. It goes at its own speed for a second or so, fades out, and begins again where it should be, each at another time.
// Rain takes on about half of the smallest gusts (it is heavy, and is through one in a second), snow most of them.
static const float DropTall = 6.0;      // the height a drop is set back over, metres (RainDrops.cs has it too)

float DropGust(float2 at, bool flake)
{
    float signal = WsGustSignal(fallsSide.xyz * at.x + fallsNorth.xyz * at.y + herePos.xyz - gusty.xyz, dropGust2.x, flake ? 0.8 : 0.5);
    return dropGust.x * (max(1.0 + gusty.w * signal, 0.1) - 1.0);
}

// `p`: moved to where it is. `faster`: how much faster than the steady wind it goes, m/s. Gives back how plainly it shows.
float DropCarried(inout float3 p, bool flake, float own, out float faster)
{
    float gust = DropGust(p.xy, flake), shows = 1.0, back;
    if (flake)
    {
        float through = frac(dropWind.w + own);
        faster = gust;
        back = gust * dropWind.z * (through - 0.5);
        // (Where the gust is the same as the steady wind it begins again at the very place it is, and there is nothing to hide.)
        shows = lerp(1.0, 1.18 * smoothstep(0.0, 0.18, min(through, 1.0 - through)), saturate(abs(gust) * dropWind.z * 3.0));
    }
    else
    {
        float high = tanh((p.z + dropGust.z) / DropTall);
        faster = gust * dropGust2.y * (1.0 - high * high);
        back = -gust * dropGust.y * high;
    }
    p.xy += dropWind.xy * back;
    return shows;
}

// Which way (gives back) and how far (`far`) a drop so much faster than the field goes past the camera in one look, along the world's axes. Without a gust of its own, as all the others.
float3 DropGoes(bool powder, bool flake, float faster, out float far)
{
    float3 go = powder ? dropPowderGo.xyz : dropGo.xyz;
    far = powder ? dropPowderGo.w : (flake ? dropLong.y : dropLong.x);
    [branch] if (dropGust.x > 0.0)
    {
        float3 past = float3(dropPast.xy, powder ? dropPast.w : dropPast.z), now = past + float3(dropWind.xy * faster, 0.0);
        go = (fallsSide.xyz * now.x + fallsNorth.xyz * now.y + fallsUp.xyz * now.z) / max(length(past), 0.5 * length(now) + 0.02);
    }
    return go;
}

// One brick of one level, a thread each.
void DropBricks(uint3 id, bool powder)
{
    uint level = id.y, n = id.x;
    if (n >= DROP_SIDE * DROP_SIDE * DROP_SIDE || level >= dropMost.z)
        return;

    uint3 place = uint3(n % DROP_SIDE, (n / DROP_SIDE) % DROP_SIDE, n / (DROP_SIDE * DROP_SIDE));
    float side = dropHere[level].w;
    float3 origin = dropHere[level].xyz;
    if (powder) origin.z = dropPowderHere[level >> 2][level & 3];
    float3 middle = (float3((int3)place - DROP_HALF) + 0.5) * side - origin;

    // Near enough? (A drop is taken to stand where its middle is, so a brick is given the length of one and its sway besides.)
    float round = side * 0.8661 + max(max(dropLong.x, dropLight.z), powder ? dropPowderGo.w : dropLong.y) * 0.7 + 0.1;
    // (Its drops are moved by the gust they are in: first as far as any can be, and for those bricks that might be seen then, as far as these are.)
    float moved = dropGust.x > 0.0 ? dropGust.w : 0.0;
    round += moved;
    if (length(middle) - round > dropReach[level].y)
        return;

    // In sight?
    float3 v = DropInView(fallsSide.xyz * middle.x + fallsNorth.xyz * middle.y + fallsUp.xyz * middle.z);
    float2 over = abs(v.xy) - lens.xy * v.z;
    if (v.z < -round || any(over > round * sqrt(1.0 + lens.xy * lens.xy)))
        return;

    [branch] if (moved > 0.0)
    {
        bool flakes = powder || trust.z > 0.0, drops = !powder && trust.z < 1.0;
        float gust = DropGust(middle.xy, flakes), back = drops ? -gust * dropGust.y * tanh((middle.z + dropGust.z) / DropTall) : 0.0;
        float apart = (flakes ? abs(gust) * dropWind.z * 0.5 + (drops ? abs(back) : 0.0) : 0.0) + min(0.8 * side, 2.0 * moved);
        if (!flakes || !drops)
        {
            middle.xy += dropWind.xy * back;
            moved = min(apart, moved + abs(back));
            round += moved - dropGust.w;
            v = DropInView(fallsSide.xyz * middle.x + fallsNorth.xyz * middle.y + fallsUp.xyz * middle.z);
            over = abs(v.xy) - lens.xy * v.z;
            if (length(middle) - round > dropReach[level].y || v.z < -round || any(over > round * sqrt(1.0 + lens.xy * lens.xy)))
                return;
        }
    }

    // And does it rain in it? By the map of the most rain anywhere near each place, asked over the whole of the brick: no
    // two of the looks are further apart than that map's own places reach (see PSRainMost).
    float have = 1.0;
    if (falls.z > 0.5)
    {
        float scale = 1.0 / (2.0 * RainReach()), most = 0.0;
        float2 here = powder ? middle.xy : middle.xy - falls.xy * (middle.z * 0.9 * rooms.z);
        [unroll] for (int y = -1; y <= 1; y++)
        [unroll] for (int x = -1; x <= 1; x++)
        {
            float2 upper = RainMost.SampleLevel(Exact, saturate(0.5 + (here + float2(x, y) * (side * 0.5)) * scale), 0);
            most = max(most, powder ? upper.y : upper.x);
        }
        have = DropsFor(saturate(most * 1.15 / max(tall.y, 0.01)));
        if (powder) have *= snowLook.z;
    }

    // (The places are in order of how hard it has to rain for a drop to be there: so only the first so many are looked at.)
    uint places = (uint)ceil(dropReach[level].z * have * (powder ? dropFewer.y : dropFewer.w));
    if (places == 0)
        return;

    uint lots = (places + DROP_LOT - 1) / DROP_LOT, first;
    DropCounts.InterlockedAdd(0, lots, first);
    uint which = place.x | (place.y << 6) | (place.z << 12) | (level << 18);
    [loop] for (uint k = 0; k < lots && first + k < dropMost.y; k++)
        DropLotsOut[first + k] = uint2(which | ((min(places - k * DROP_LOT, DROP_LOT) - 1) << 22), (powder ? 0x80000000u : 0u) | (k * DROP_LOT));
}

[numthreads(64, 1, 1)]
void CSDropBricks(uint3 id : SV_DispatchThreadID)
{
    DropBricks(id, false);
    [branch] if (falls.z > 0.5 && drifty.x > 0.001 && snowLook.z > 0.0)
        DropBricks(id, true);
}

// What was counted, as orders for the card: never more than there is room for.
[numthreads(1, 1, 1)]
void CSDropOrders()
{
    DropOrders.Store3(0, uint3(min(DropCounts.Load(0), dropMost.y), 1, 1));
    DropOrders.Store4(16, uint4(min(DropCounts.Load(4), dropMost.x) * 6, 1, 0, 0));
    DropOrders.Store4(32, uint4(min(DropCounts.Load(8), (uint)dropCrowd.z) * 6, 1, 0, 0));
}

// What a clear drop shows of the world round it, on the mean over the whole drop, apart from what lies straight behind it
// (which PSDrop reads itself, bent).
//
// A drop is a ball of water, and a ball of water is a lens that sees nearly half the world: a ray that meets it near its
// rim comes out turned by up to some eighty degrees. So the drop shows, small and turned over, a wide cone of what is
// behind it: its upper half shows the ground, its lower half the sky over it. Over the whole drop a quarter of what is
// seen lies within ten degrees of straight behind, two fifths about twenty degrees off, a quarter about forty, and the
// last tenth sixty and more. That is read from the small picture (PSDropWide) round where the drop is, four ways about
// each of those three rings; a way that leaves the picture above the horizon sees the sky, `sky`, and one that leaves it
// anywhere else sees what is at the picture's edge. (Each drop turns its four ways by an angle of its own, `turn`: no two
// gather quite the same, so before even grey some show a little brighter and some a little darker, as rain does.)
float3 DropLens(float3 dir, float turn, float3 sky)
{
    float3 upward = normalize(-planet.xyz);
    float3 e2 = upward - dir * dot(dir, upward);
    e2 = dot(e2, e2) > 1e-6 ? normalize(e2) : normalize(cross(dir, right.xyz));
    float3 e1 = cross(dir, e2);
    const float3 rings = float3(0.34, 0.73, 1.13);      // twenty, forty-two and sixty-five degrees, in radians
    const float3 weights = float3(0.39, 0.26, 0.10) / 0.75;
    float3 sum = 0.0;
    [unroll] for (int r = 0; r < 3; r++)
    {
        float3 ring = 0.0;
        [unroll] for (int k = 0; k < 4; k++)
        {
            float angle = turn + k * 1.5707963;
            float3 d = dir * cos(rings[r]) + (e1 * cos(angle) + e2 * sin(angle)) * sin(rings[r]);
            float3 v = DropInView(d);
            float2 uv = 0.5 + float2(0.5, -0.5) * v.xy / (max(v.z, 1e-3) * lens.xy);
            bool inside = v.z > 1e-3 && all(abs(uv - 0.5) <= 0.5);
            ring += !inside && dot(d, upward) > 0.0 ? sky : DropWide.SampleLevel(Smooth, saturate(uv), 0).rgb;
        }

        sum += ring * (0.25 * weights[r]);
    }

    return sum;
}

// How many times as long a drop so far off is drawn as one close by. It is drawn wider than it is, or it could not be seen; but it was drawn no longer. So
// twenty metres off, where the rain at the edges of a large roof is, each was a round speck and not a streak, and nobody saw rain falling there. It is
// drawn as much longer as it is wider, then: the same shape as the ones close by; but no longer than a drop going by is really seen drawn out, dropLight.z.
// And being longer it need not be so wide to be seen: `least`, the least half width for each metre off, is less for it. `own`: half its own width, metres.
float DropFar(float away, float own, out float least)
{
    float longer = clamp(min(dropWide.z * away / max(own, 1e-5), dropLight.z / max(dropLong.x, 1e-4)), 1.0, 100.0);
    least = dropWide.z * pow(longer, -0.3);
    return longer;
}

// What shines on a place `at` from the camera (`p`: the same, metres east, north and up of it).
struct DropShone
{
    float3 sunlight, fromSky, lamps;
    float passes, sunOn;        // how much of the sun's light comes past the cloud there, and past everything
};

DropShone DropLitAt(float3 at, float3 p, bool flake)
{
    float3 sunlight = DropSky.Load(int3(0, 16, 0)).rgb, fromSky = DropSky.Load(int3(1, 16, 0)).rgb;
    float4 sky = DropSky.SampleLevel(Smooth, clamp(8.0 + p.xy / fallsAt.w * 8.0, 0.5, 15.5) / float2(16.0, 17.0), 0);
    float passes = sky.r;
    float sunOn = flake ? FlakeVisibility(sky.gba, p.z, fallsAt.w) : passes;
    [branch] if (tuneC.w > 0.5)
        sunOn *= VolumeSun(at, true);

    float3 lamps = 0.0;
    int count = (int)(falls4.y + 0.5);
    [loop] for (int n = 0; n < count; n++)
    {
        float3 to = lampAt[n].xyz - at;
        float far = length(to), reach = saturate(1.0 - far / max(lampAt[n].w, 0.01));
        [branch] if (reach > 0.0)
        {
            float lights = reach * reach * (lampHue[n].w > -0.5 ? smoothstep(lampHue[n].w, lampHue[n].w + 0.12, dot(-to / max(far, 1e-3), lampAim[n].xyz)) : 1.0);
            [branch] if (lights > 0.001 && fallHead.x > 0.5)
                lights *= 1.0 - LampWalled(lampAt[n].xyz, at);
            lamps += lampHue[n].rgb * lights;
        }
    }

    DropShone on;
    on.sunlight = sunlight;
    on.fromSky = fromSky;
    on.lamps = lamps;
    on.passes = passes;
    on.sunOn = sunOn;
    return on;
}

// How much of what is seen at a place is left of it by the rain and the air between it and the eye. `rains`: how hard it rains there.
float DropLeft(float3 dir, float2 uv, float away, float rains)
{
    float thick = 0.0;
    [branch] if (falls.z > 0.5)
        thick = 0.5 * (rains + saturate(RainMap.SampleLevel(Smooth, 0.5, 0).r / max(tall.y, 0.01))) * tall.y * 1.2e-3 * 1.1 * lerp(1.0, trust2.x, trust.z);
    float left = exp(-thick * away);
    [branch] if (airGrid.y > 0.5)
        left *= dot(AirShowsTo(dir, saturate(uv), away), float3(0.3, 0.5, 0.2));
    return left;
}

// The light a drop of clear water sends to the eye. `turn`: a number of its own, 0 to 1; `plain`: how much of the light a drop so far off is given of its own (see below); `gathers`: how much of what is straight behind it is seen through it.
float3 DropWater(DropShone on, float3 dir, float turn, float plain, float3 flashes, out float gathers)
{
    // A drop is clear water, with no colour or light of its own: what it shows is the world round it, through itself as
    // through a lens (DropLens), and a little of it in its skin as in a mirror. Nearly all the light that comes to it goes
    // on, none is made: so before an evenly bright cloud or sky a drop is as bright as what is round it, a little darker
    // as often as a little brighter, and hard to see, which is how rain looks against grey. Before dark ground it shows
    // bright, for it carries the sky's light down to the eye; and with the sun behind it, it glints.
    //
    // Of what comes through, some 88 parts in a hundred, a third is what is straight behind the drop (PSDrop reads that
    // itself, bent and turned over) and the rest is the wide cone round it. Some 7 parts are the mirror in its skin,
    // which shows the sky and what is round about. What the sun lights in it besides is small, unless one looks nearly
    // towards the sun.
    //
    // The setting for how brightly drops show (falls2.w) goes between the view straight behind (0: the drop only bends
    // what is seen through it) and all of this (1: a real drop), and past 1 makes the drop's own share stronger. Lamps and
    // lightning are apart from it: a drop in a beam is lit from one side against the dark and throws the light back at the eye.
    float under = recOn.w > 0.5 ? 1.0 : 1.0 - 0.85 * trust2.y * (1.0 - on.passes);
    float3 sky = on.fromSky * sunGives.rgb * (tuneG.x * under * 0.6);
    float3 gathered = DropLens(dir, turn * 6.2831853, sky);
    float3 sunDir = normalize(sun.xyz), glint = on.sunlight * sunGives.rgb * (on.sunOn * (0.015 + 0.25 * pow(saturate(dot(dir, sunDir)), 12.0)));
    // (Drops close to are seen by what they bend, and how much light they carry is set low for them: falls2.w. Past eight metres the bending moves what is
    // behind a drop by next to nothing, and with so little light of its own it was the very colour of what it fell before: there it carries two fifths of what a drop
    // really does, all of that from twenty metres on, as much as far drops are to be seen: dropLight.w.)
    float s = max(max(falls2.w, 0.0), 0.4 * dropLight.w * plain);
    gathers = saturate(1.0 - s * (1.0 - 0.88 * 0.3));
    return (gathered * (0.88 * 0.7) + lerp(gathered, sky, 0.5) * 0.07 + glint) * s + on.lamps * (0.9 * rainWay.w) + flashes * 0.5;
}

// The drop at one place of the field, if there is one to be seen. The tests are in order of what they cost.
// Flakes tumble with the two continuous, wrapped sway phases. Integer
// harmonics avoid a flash at a clock wrap. No per-frame random numbers.
float SnowGlint(float3 direction, float3 sunlight, float sunOn, float2 seed, float2 phase, float away)
{
    float beam = smoothstep(0.12, 0.94, sunOn) * saturate(dot(sunlight, float3(0.3, 0.5, 0.2)) * 2.0);
    float facing = saturate(dot(direction, sun.xyz));
    float side = sin(phase.y + seed.y * 6.2831853);
    float turn = cos(phase.x * (2.0 + floor(seed.y * 3.0)) + seed.x * 6.2831853 + side * 0.65);
    float flash = smoothstep(0.944, 1.0, turn) * smoothstep(0.20, 0.85, side);
    return min(weatherLook.z, 2.0) * beam * flash * (0.30 + 2.10 * pow(facing, 10.0)) * (1.0 - smoothstep(18.0, 54.0, away));
}

bool DropThere(uint2 lot, uint number, out Drop drop)
{
    drop = (Drop)0;
    uint level = (lot.x >> 18) & 15;
    int3 off = int3(lot.x & 63, (lot.x >> 6) & 63, (lot.x >> 12) & 63) - DROP_HALF;
    // The high bit tags a powder lot. Keep its seeds and Z phase
    // independent even when a cloud shower overlaps a gust.
    bool powder = (lot.y & 0x80000000u) != 0u;
    int3 brick = dropBrick[level].xyz;
    float3 origin = dropHere[level].xyz;
    if (powder)
    {
        brick.z = dropBrick[level].w;
        origin.z = dropPowderHere[level >> 2][level & 3];
    }
    uint4 chance = DropChance(uint4(asuint(brick + off), number | (level << 24) | (lot.y & 0x80000000u)));
    float3 p = (off + (chance.xyz >> 8) * (1.0 / 16777216.0)) * dropHere[level].w - origin;
    float2 own = float2(chance.w & 0xFFFF, chance.w >> 16) * (1.0 / 65536.0);

    // Near enough: by this drop's own distance, and by how far off drops are drawn at all.
    float faster = 0.0, carried = 1.0;
    [branch] if (dropGust.x > 0.0)
    {
        float far = length(p), most = dropReach[level].x * pow(1.0 - (1.0 - exp2(-2.0 * dropReach[level].w)) * own.x, -0.5 / dropReach[level].w);
        if (far - dropGust.w > min(most, fallsAt.w))
            return false;
        float3 seen = DropInView(fallsSide.xyz * p.x + fallsNorth.xyz * p.y + fallsUp.xyz * p.z);
        float2 past = abs(seen.xy) - lens.xy * seen.z;
        if (any(past > (dropGust.w + dropLight.z + 0.3) * sqrt(1.0 + lens.xy * lens.xy)))
            return false;
        float4 first = (DropChance(chance.wxyz) >> 8) * (1.0 / 16777216.0);        // (`vary` below)
        carried = DropCarried(p, powder || first.x < trust.z, first.y, faster);
        if (carried <= 0.0)
            return false;
    }
    float away = length(p), steep = dropReach[level].w, gone = dropReach[level].x * pow(1.0 - (1.0 - exp2(-2.0 * steep)) * own.x, -0.5 / steep);
    float fades = saturate((1.0 - away / gone) / 0.15) * saturate((1.0 - away / fallsAt.w) / 0.22);
    if (fades <= 0.0 || away < 0.15)
        return false;

    uint4 more = DropChance(chance.wxyz);
    float4 vary = (more >> 8) * (1.0 / 16777216.0);
    // Wind-borne powder stays snow even if the local shower is rain.
    float rains = 1.0, driftShare = 0.0, many = 1.0;
    [branch] if (falls.z > 0.5)
        rains = DropRain(p, driftShare, many);
    many *= powder ? driftShare : 1.0 - driftShare;
    if (many <= 0.0) return false;
    bool flake = powder || vary.x < trust.z;
    // (A flake does not come straight down as a drop does: it is light and flat, and slides a few centimetres from side to side, each in its own time.)
    if (flake)
        p.xy += float2(sin(dropSway.x + vary.y * 6.2831853), cos(dropSway.y + vary.y * 6.2831853)) * 0.035;

    // In sight: not if both its ends are past the same side of the picture.
    float3 at = fallsSide.xyz * p.x + fallsNorth.xyz * p.y + fallsUp.xyz * p.z;
    float longer = 0.65 + 0.7 * vary.z;
    uint sized = more.x & 255;
    float own1 = (flake ? dropWide.y : dropWide.x) * DropSize(sized / 255.0, flake), least = dropWide.z, stretched = 1.0;
    if (!flake)
        stretched = DropFar(away, own1, least);
    longer *= stretched;
    float wide = max(own1, least * away);
    float goesFar;
    float3 v = DropInView(at), go = DropInView(DropGoes(powder, flake, faster, goesFar));
    go *= goesFar * longer * 0.5;
    float3 a = v - go, b = v + go;
    float2 spare = (wide * 1.5) * sqrt(1.0 + lens.xy * lens.xy);
    if (max(a.z, b.z) < 0.2 || any(min(abs(a.xy) * sign(a.xy * b.xy) - lens.xy * a.z, abs(b.xy) - lens.xy * b.z) > spare))
        return false;

    // How strongly it shows: less where it is drawn wider than it is, more for each that it stands for.
    // (That goes by how many there are without the dense rain close by: what that puts on top shows as plainly as the rest. It is asked for to see more rain.)
    float stands = max(away / dropGo.w, 1.0);
    float shows = min(own1 / wide * stands * stands * dropFewer.z, 1.0) / sqrt(stretched) * (0.4 + 0.6 * vary.w) * dropWide.w * (flake ? dropLong.w * carried : 1.0);

    // Whether it rains hard enough there for this one to be there.
    float places = dropReach[level].z * (flake ? dropFewer.y : dropFewer.x);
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

    // Ground over it: in a cave, under an overhang. (What keeps the drops off is the one shared shadow: FallShadow.hlsl.)
    // In the coloured view (dropMost.w & 2) nothing is left out for being sheltered: it is marked, and coloured further down.
    bool view = (dropMost.w & 2u) != 0;
    uint kept = 0;
    [branch] if (FallPastGround(at, 0.0, FALL_NOW) < 0.5)
    {
        if (!view)
            return false;
        kept = 2;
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

    // Under a roof, or in a room (the grids' own maps). Open work stops a share of the rain: girders what they cover, a grating as much as
    // it is solid. Which drops get by goes by a number of each drop's own, so they are spread evenly and the same ones stay seen as they fall.
    [branch] if (fallHead.x > 0.5)
    {
        float reaches;
        [branch] if (FallProjection[0].x != 0.0)
            reaches = FallProjectedDrops(at, fallsUp.xyz);
        else
            reaches = FallPastBlocks(at, fallGoes[FALL_NOW].xyz);
        if (1.0 - reaches > ((more.w & 255) + 0.5) / 256.0)
        {
            if (!view)
                return false;
            kept |= 1;
        }
    }

    // ---- its light, worked out where it is ----

    DropShone on = DropLitAt(at, p, flake);

    // What is between the drop and the eye: the rain itself (evenly, by how hard it falls here and there), and the air.
    float3 dir = at / away;
    fades *= DropLeft(dir, saturate(uv), away, rains);

    float3 flashes = Flashes(at) * ground.y, light;
    float gathers = 0.0;
    if (flake)
    {
        // Ice scatters the direct beam, sky bounce, lamps and lightning.
        float under = recOn.w > 0.5 ? 1.0 : 1.0 - 0.85 * trust2.y * (1.0 - on.passes);
        // Direct light tracks the visibility at the particle. Indirect light
        // remains in shade. Keep lamp and flash contributions independent.
        float3 beam = on.sunlight * sunGives.rgb;
        light = (beam * (1.25 * on.sunOn) + DropSnowLight() * sunGives.rgb * (1.65 * under))
            * (tuneG.x * 0.25 / 1.1) + on.lamps * (1.4 * rainWay.w) + flashes * 0.6;
        // Flakes can use the spare transmission channel in the water layout.
        [branch] if (weatherLook.z > 0.0 && on.sunOn > 0.12)
        {
            gathers = SnowGlint(dir, on.sunlight, on.sunOn, float2(own.y, vary.y), dropSway.xy, away);
            light += beam * (gathers * 2.8);
        }
        // A backlit crystal transmits part of the bright surroundings.
        // Use one local mean per flake so a sub-pixel edge does not flicker.
        // Preserve the colour of the shaded side and its darker silhouette.
        float3 local = DropWide.SampleLevel(Smooth, saturate(uv), 0).rgb;
        float3 luma = float3(0.3, 0.5, 0.2);
        float outside = max(dot(local, luma), 0.0);
        float contrast = saturate((outside - dot(light, luma)) / max(outside, 0.001));
        fades *= 1.0 - 0.72 * smoothstep(0.20, 0.96, contrast);

        // Keep the original 0-2x response for silhouette contrast and the
        // refraction mask. Beyond 2x only boost the sunlit facet's radiance.
        // gathers already includes the 2x gain, shadow and distance falloff.
        if (weatherLook.z > 2.0)
            light += beam * (gathers * (1.4 * (weatherLook.z - 2.0)));
    }
    else
    {
        light = DropWater(on, dir, vary.w, saturate((away - 8.0) / 12.0), flashes, gathers);
    }

    // The coloured view: green where it falls, red where blocks keep it off, blue where the ground does (magenta: both). Plainly seen against
    // anything (some times as bright as what is round it, and never quite dark), opaque, and drawn as a drop whether it is one or a flake.
    [branch] if (view)
    {
        float round = max(dot(DropWide.SampleLevel(Smooth, saturate(uv), 0).rgb, float3(0.3, 0.5, 0.2)), 0.0) * 3.0 + 0.05;
        light = (kept == 0 ? float3(0.1, 1.0, 0.1) : kept == 1 ? float3(1.0, 0.08, 0.05) : kept == 2 ? float3(0.1, 0.3, 1.0) : float3(1.0, 0.1, 1.0)) * round;
        gathers = 0.0;
        shows = max(shows, 0.9);
        fades = max(fades, 0.6);
        flake = false;
    }

    // Half-float packing happens before rasterization. Skip an invalid drop here
    // so interpolation cannot carry an infinity to the whole strip.
    if (BadWeatherPixel(float4(light, gathers)))
        return false;
    drop.at = at;
    drop.shows = f32tof16(shows) | (f32tof16(fades) << 16);

    drop.light = f32tof16(light.r) | (f32tof16(light.g) << 16);
    drop.more = f32tof16(light.b) | (f32tof16(gathers) << 16);
    // Length is positive, leaving the half's sign bit free for the source.
    drop.kind = f32tof16(longer) | (powder ? 0x8000 : 0) | (flake ? 0x10000 : 0) | ((more.y & 127) << 17) | (sized << 24);
    drop.goes = f32tof16(faster);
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
    [branch] if (one <= ((lot.x >> 22) & (DROP_LOT - 1)))
        there = DropThere(lot, (lot.y & 0x7fffffffu) + one, drop);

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
    nointerpolation float4 light : TEXCOORD1;           // the light it sends to the eye, and how much of what is straight behind it is seen through it
    nointerpolation float4 more : TEXCOORD2;            // how strongly its middle shows; what is left of that; how long it is, in half widths; 1 for a flake
    nointerpolation float4 bends : TEXCOORD3;           // a drop: how far it moves what is seen through it, for the side of its middle (xy) and for all of it (z), as shares of the picture.  Flakes carry the glint strength in light.w instead.
};

DropSeen VSDrop(uint id : SV_VertexID)
{
    DropSeen o;
    Drop drop = DropsIn[id / 6];
    uint corner = id % 6;
    corner = corner < 3 ? corner : corner == 3 ? 2 : corner == 4 ? 1 : 3;
    bool flake = (drop.kind & 0x10000) != 0, far = corner >= 2;
    bool powder = (drop.kind & 0x8000) != 0;
    float longer = f16tof32(drop.kind & 0x7FFF), away = length(drop.at), own = (flake ? dropWide.y : dropWide.x) * DropSize((drop.kind >> 24) / 255.0, flake);

    // Its two ends: where it is at the beginning and at the end of one look. (What of it is behind the eye is cut off.)
    float goesFar;
    float3 v = DropInView(drop.at), go = DropInView(DropGoes(powder, flake, f16tof32(drop.goes), goesFar));
    go *= goesFar * longer * 0.5;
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
    float least = dropWide.z;
    if (!flake)
        DropFar(away, own, least);
    float reach = length(way), halfA = max(own / a.z, least), halfB = max(own / b.z, least);
    way = reach > 1e-6 ? way / reach : float2(0.0, 1.0);
    float2 side = float2(way.y, -way.x);
    float across = (corner & 1) ? 1.0 : -1.0, wide = far ? halfB : halfA, z = far ? b.z : a.z, lengthNow = reach / max(0.5 * (halfA + halfB), 1e-6);
    float2 spot = (far ? to + way * halfB : from - way * halfA) + side * (across * wide);

    o.pos = float4(spot / lens.xy * z, 0.5 * z, z);
    o.on = float3(across, far ? lengthNow + 1.0 : -1.0, z);
    o.light = float4(f16tof32(drop.light & 0xFFFF), f16tof32(drop.light >> 16), f16tof32(drop.more & 0xFFFF), f16tof32(drop.more >> 16));
    o.more = float4(f16tof32(drop.shows & 0xFFFF), f16tof32(drop.shows >> 16), lengthNow, flake ? 1.0 : 0.0);
    if (!flake)
    {
        // The faster a drop crosses the picture, the thinner its light: each pixel along its line has it for only so much of
        // the look, as much as its width is of its length on the picture. Against how it looks to one standing still, and
        // made up for by how many fewer there are at speed (so the light of all of them stays what it was), never under the least.
        float still = dropLong.z * longer / max(own, 1e-5);
        o.more.x *= clamp((still + 2.0) / (lengthNow + 2.0) / max(dropLight.x, 0.05), dropLight.y, 1.0);
    }
    if (flake)
        o.bends = 0.0;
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
        // A shaded flake can silhouette against a lit slope. Its opacity
        // already transmits the scene, so don't force it above that scene.
        float hides = saturate(middle * middle * 1.35 * ends * i.more.x) * i.more.y * clear;
        float3 light = i.light.rgb;
        [branch] if (i.light.w > 0.01)
        {
            // Sample up to three pixels toward the sun on a glinting facet.
            // Bound the pickup by local illumination, including in HDR.
            float3 solar = float3(dot(sun.xyz, right.xyz), dot(sun.xyz, up.xyz), -dot(sun.xyz, back.xyz));
            float2 delta = float2(solar.x, -solar.y) / lens.xy - (2.0 * uv - 1.0) * solar.z;
            delta *= rsqrt(max(dot(delta, delta), 1e-6));
            float2 bent = saturate(uv + delta * dropSway.zw * (1.0 + 2.0 * middle));
            float3 incident = BehindRain.SampleLevel(Smooth, bent, 0).rgb;
            float3 behind = BehindRain.SampleLevel(Smooth, uv, 0).rgb;
            float pickup = saturate(i.light.w) * middle * saturate(solar.z);
            light += min(max(incident - behind, 0.0), light) * pickup;
        }
        // Scale final incident light after shade, glints and refraction.
        // Geometry, opacity and the adaptive silhouette remain unchanged.
        result = float4(light * (hides * ((dropMost.w & 2u) != 0 ? 1.0 : snowLook.w)), hides);
    }
    else
    {
        float hides = saturate(middle * ends * i.more.x) * i.more.y * clear;
        float3 seen = falls4.x > 0.001 ? BehindRain.SampleLevel(Smooth, uv + i.bends.xy * i.on.x + float2(0.0, i.bends.z), 0).rgb : BehindRain.SampleLevel(Smooth, uv, 0).rgb;
        result = float4((seen * i.light.w + i.light.rgb) * hides, hides);
    }

    // Premultiplied blending. A bad drop contributes neither light nor opacity.
    // Bounding light by coverage also keeps overlapping translucent drops in range.
    if (BadWeatherPixel(result))
        return 0.0;
    float alpha = saturate(result.a);
    return float4(clamp(result.rgb, 0.0, 60000.0 * alpha), alpha);
}
