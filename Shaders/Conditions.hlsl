// What the weather is like at every place on the planet, for shaders to read: the conditions of Conditions.cs, eased
// from one step of the weather to the next (ConditionsCard.cs makes these maps, and puts them in the places below).
//
// A shader takes this in with one line,
//     #include "Conditions.hlsl"
// and its text is put together by ShaderText.Get. It needs no constants of anybody's. It takes six places for maps and
// one for a sampler; a shader that has those in use for something else gives CONDITIONS_T0 to CONDITIONS_T5 and
// CONDITIONS_S0 as other registers before the line (and ConditionsCard.Bind is then told of the first of them).
//
// `way` is always a direction from the planet's middle, in the world's axes, one long. Everything comes back in metres,
// metres a second and shares, as in Conditions.cs, whatever the maps keep it in.
//
// How to read it cheaply. ConditionAt reads all six maps, 24 looks. A shader that wants a few of the numbers reads the
// maps they are in, at 4 looks each: ConditionHeights, ConditionLow, ConditionRising, ConditionHigh, ConditionFalls,
// ConditionWinds. The weather changes over kilometres: read it once to a line of sight, or to a cell, or every few
// kilometres along a ray, and not at each step of a walk.

#ifndef CONDITIONS_HLSL
#define CONDITIONS_HLSL

#ifndef CONDITIONS_T0
#define CONDITIONS_T0 t50
#define CONDITIONS_T1 t51
#define CONDITIONS_T2 t52
#define CONDITIONS_T3 t53
#define CONDITIONS_T4 t54
#define CONDITIONS_T5 t55
#endif
#ifndef CONDITIONS_S0
#define CONDITIONS_S0 s5
#endif

// The maps: 512 cells round the planet by 256 from the north pole to the south, with five smaller copies. Half-sized
// numbers, which is why heights are kept in kilometres.
Texture2D<float4> CondHeights : register(CONDITIONS_T0);    // Base, Lid, Top, Freeze (kilometres)
Texture2D<float4> CondLow     : register(CONDITIONS_T1);    // Low, Layered, Deck (kilometres), Open
Texture2D<float4> CondRising  : register(CONDITIONS_T2);    // Rising, Unstable, Rows, Dry
Texture2D<float4> CondHigh    : register(CONDITIONS_T3);    // High, HighBase, HighDeep (both kilometres), Dust
Texture2D<float4> CondFalls   : register(CONDITIONS_T4);    // Steady, Drizzle, Snow, Air
Texture2D<float4> CondWinds   : register(CONDITIONS_T5);    // WindE, WindN, ShearE, ShearN
SamplerState CondRound : register(CONDITIONS_S0);           // round and round the planet, held at the poles, blended between cells and between copies

static const float2 CondCells = float2(512.0, 256.0);
static const float CondCopies = 5.0;        // the last of the smaller copies (16 by 8)
static const float CondPi = 3.14159265;

// The same numbers as Condition in Conditions.cs, and what each means is said there. (Press is not here: nothing is drawn by it.)
struct Condition
{
    float Base, Lid, Top, Freeze;           // metres over the low ground
    float Low, Layered, Deck, Open;         // Deck in metres
    float Rising, Unstable, Rows, Dry;
    float High, HighBase, HighDeep, Dust;   // HighBase in metres over the low ground, HighDeep in metres
    float Steady, Drizzle, Snow, Air;       // Air in degrees C
    float2 Wind, Shear;                     // metres a second: x towards the east, y towards the north
};

// Where a direction is on the maps. (Told by both sides of the triangle, so it is right at the poles too, where the
// height alone no longer tells one place from the next.)
float2 ConditionPlace(float3 way)
{
    float flat = length(way.xz);
    float turn = flat > 1e-9 ? atan2(way.z, way.x) : 0.0;
    return float2(turn / (2.0 * CondPi) + 0.5, 0.5 - atan2(way.y, flat) / CondPi);
}

// The direction of a place on the maps.
float3 ConditionWay(float2 place)
{
    float lat = (0.5 - place.y) * CondPi, lon = (place.x - 0.5) * 2.0 * CondPi;
    return float3(cos(lat) * cos(lon), sin(lat), cos(lat) * sin(lon));
}

// One map at a place, off a smooth curve through the nearest cell and the ones round it: the same sum as Conditions.Find
// (and why it is not a plain blend, nor the old maps' easing, is said there). Four looks: each takes in two cells one way
// and two the other, put just far enough between them that the card's own blending gives each its share.
float4 CondSpline(Texture2D<float4> map, float2 place, float copy)
{
    float2 cells = CondCells * exp2(-copy);
    float2 at = place * cells - 0.5, middle = floor(at + 0.5), t = at - middle;         // t: -0.5 to 0.5 from the middle of the nearest cell
    float2 before = 0.5 * (1.0 - t), after = 0.5 * (1.0 + t);                           // how much the look to each side counts
    float2 a = (middle + 0.5 - (0.5 - t) * (0.5 - t) / (1.0 - t)) / cells;
    float2 b = (middle + 0.5 + (0.5 + t) * (0.5 + t) / (1.0 + t)) / cells;
    return (map.SampleLevel(CondRound, float2(a.x, a.y), copy) * before.x + map.SampleLevel(CondRound, float2(b.x, a.y), copy) * after.x) * before.y
         + (map.SampleLevel(CondRound, float2(a.x, b.y), copy) * before.x + map.SampleLevel(CondRound, float2(b.x, b.y), copy) * after.x) * after.y;
}

// One map at a place, from a copy `copy` times halved (0: the full one, up to 5; between two, some of each).
//
// The first and the last row of the full map are one value all the way round, so whichever way a pole is crossed what is
// read runs on. Those of the smaller copies are not. So within their last row the smaller copies give way to the full one.
float4 CondRead(Texture2D<float4> map, float2 place, float copy)
{
    copy = clamp(copy, 0.0, CondCopies);
    [branch] if (copy < 0.01)
        return CondSpline(map, place, 0.0);

    float below = floor(copy), part = copy - below;
    float4 read = CondSpline(map, place, below);
    [branch] if (part > 0.01)
        read = lerp(read, CondSpline(map, place, below + 1.0), part);

    float rows = min(place.y, 1.0 - place.y) * CondCells.y * exp2(-ceil(copy));         // rows of that copy from the nearer pole
    [branch] if (rows < 1.0)
        read = lerp(CondSpline(map, place, 0.0), read, smoothstep(0.0, 1.0, rows));
    return read;
}

// Which copy has cells about so many metres wide, on a planet of that radius.
float ConditionCopy(float metres, float radius)
{
    return clamp(log2(max(metres, 1.0) * CondCells.x / (2.0 * CondPi * radius)), 0.0, CondCopies);
}

// ---- a few of the numbers at a place ----

float4 ConditionHeights(float2 place, float copy) { return CondRead(CondHeights, place, copy) * 1000.0; }                                  // Base, Lid, Top, Freeze, metres
float4 ConditionLow(float2 place, float copy) { return CondRead(CondLow, place, copy) * float4(1.0, 1.0, 1000.0, 1.0); }                  // Low, Layered, Deck in metres, Open
float4 ConditionRising(float2 place, float copy) { return CondRead(CondRising, place, copy); }                                            // Rising, Unstable, Rows, Dry
float4 ConditionHigh(float2 place, float copy) { return CondRead(CondHigh, place, copy) * float4(1.0, 1000.0, 1000.0, 1.0); }             // High, HighBase and HighDeep in metres, Dust
float4 ConditionFalls(float2 place, float copy) { return CondRead(CondFalls, place, copy); }                                              // Steady, Drizzle, Snow, Air
float4 ConditionWinds(float2 place, float copy) { return CondRead(CondWinds, place, copy); }                                              // WindE, WindN, ShearE, ShearN

// ---- all of them ----

Condition ConditionOf(float2 place, float copy)
{
    float4 a = ConditionHeights(place, copy), b = ConditionLow(place, copy), c = ConditionRising(place, copy);
    float4 d = ConditionHigh(place, copy), e = ConditionFalls(place, copy), f = ConditionWinds(place, copy);
    Condition here;
    here.Base = a.x; here.Lid = a.y; here.Top = a.z; here.Freeze = a.w;
    here.Low = b.x; here.Layered = b.y; here.Deck = b.z; here.Open = b.w;
    here.Rising = c.x; here.Unstable = c.y; here.Rows = c.z; here.Dry = c.w;
    here.High = d.x; here.HighBase = d.y; here.HighDeep = d.z; here.Dust = d.w;
    here.Steady = e.x; here.Drizzle = e.y; here.Snow = e.z; here.Air = e.w;
    here.Wind = f.xy; here.Shear = f.zw;
    return here;
}

// What the weather is like in a direction from the planet's middle: the same numbers Conditions.At gives.
Condition ConditionAt(float3 way)
{
    return ConditionOf(ConditionPlace(way), 0.0);
}

// The same, averaged over about so many metres round the place.
Condition ConditionOver(float3 way, float metres, float radius)
{
    return ConditionOf(ConditionPlace(way), ConditionCopy(metres, radius));
}

// So much towards the east and so much towards the north at a place, as one way in the world.
float3 ConditionAlong(float3 way, float2 eastNorth)
{
    float flat = length(way.xz);
    float3 east = flat > 1e-9 ? float3(-way.z, 0.0, way.x) / flat : float3(0.0, 0.0, 1.0);
    return east * eastNorth.x + cross(east, way) * eastNorth.y;
}

// ---- how the maps are made: the two steps of the weather that the moment lies between, mixed by how far it is from the one to the other ----

#ifdef CONDITIONS_MIX
Texture2D<float4> MixOld[6] : register(t0);
Texture2D<float4> MixNew[6] : register(t6);
cbuffer MixBy : register(b0)
{
    float4 mixShare;        // x = how far from the older step to the newer, 0 to 1
};

float4 VSConditions(uint corner : SV_VertexID) : SV_Position
{
    return float4(corner == 1 ? 3.0 : -1.0, corner == 2 ? -3.0 : 1.0, 0.5, 1.0);
}

struct MixOut
{
    float4 a : SV_Target0;
    float4 b : SV_Target1;
    float4 c : SV_Target2;
    float4 d : SV_Target3;
    float4 e : SV_Target4;
    float4 f : SV_Target5;
};

MixOut PSConditions(float4 pos : SV_Position)
{
    int3 at = int3(pos.xy, 0);
    MixOut o;
    o.a = lerp(MixOld[0].Load(at), MixNew[0].Load(at), mixShare.x);
    o.b = lerp(MixOld[1].Load(at), MixNew[1].Load(at), mixShare.x);
    o.c = lerp(MixOld[2].Load(at), MixNew[2].Load(at), mixShare.x);
    o.d = lerp(MixOld[3].Load(at), MixNew[3].Load(at), mixShare.x);
    o.e = lerp(MixOld[4].Load(at), MixNew[4].Load(at), mixShare.x);
    o.f = lerp(MixOld[5].Load(at), MixNew[5].Load(at), mixShare.x);
    return o;
}
#endif

// ---- for the check outside the game (tools\conditions-check.ps1): the numbers the card reads at a list of directions ----

#ifdef CONDITIONS_CHECK
Texture2D<float4> CheckWays : register(t0);     // one to a column: a direction, and a copy to read from

float4 VSCheck(uint corner : SV_VertexID) : SV_Position
{
    return float4(corner == 1 ? 3.0 : -1.0, corner == 2 ? -3.0 : 1.0, 0.5, 1.0);
}

// Six rows: the four numbers of each map, in order.
float4 PSCheck(float4 pos : SV_Position) : SV_Target0
{
    float4 asked = CheckWays.Load(int3(int(pos.x), 0, 0));
    Condition here = ConditionOf(ConditionPlace(asked.xyz), asked.w);
    int row = int(pos.y);
    if (row == 0) return float4(here.Base, here.Lid, here.Top, here.Freeze);
    if (row == 1) return float4(here.Low, here.Layered, here.Deck, here.Open);
    if (row == 2) return float4(here.Rising, here.Unstable, here.Rows, here.Dry);
    if (row == 3) return float4(here.High, here.HighBase, here.HighDeep, here.Dust);
    if (row == 4) return float4(here.Steady, here.Drizzle, here.Snow, here.Air);
    return float4(here.Wind, here.Shear);
}
#endif

#endif
