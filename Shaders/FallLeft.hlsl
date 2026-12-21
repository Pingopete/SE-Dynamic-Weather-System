// What a fall has left on a surface: how much of it landed just here, past the blocks and the ground that stand over the place. Asked where
// a surface is drawn, of the one shared shadow (FallShadow.hlsl, which this goes with): so the wetting of floors and ground, and the puddles,
// end where the rain ends, along the same slant the drops are seen to fall by. Nothing is kept place by place: what lies there at all is
// kept by object and by area as before (Deposit.cs, GroundRecord.cs), and this is the share of it that this one place had.
//
// What lies there has been falling for minutes. So it goes by FALL_LASTING, the mean of the fall over most of a minute, and not by the gust of the
// moment; by how each grid went over the same time; and what stands over a place counts by how long it has stood there. Its edge is soft, the
// wider the further up the roof is, as no two drops fall alike, and ragged like the edge of anything that has been splashed on.
//
// It is of no one material: what lasts of the rain's way is what is falling. Snow or dust with a way of its own, kept the same way, can ask the same.

#define FALL_LEFT_WAVERS 0.18   // how far the drops swing about the mean way: metres to each side for one along it
#define FALL_LEFT_ALONG 0.18    // a face turned from the rain, or all but along it, gets what runs and blows along it: how much a line from it leaves it by, at the least

// Where the lines of one place are laid round the mean way: three along the rim at first, and the six within only where those do not agree. Spread so that seen from
// any side no two lie close behind one another.
static const float2 FallLeftLines[9] = { float2(0.17, 0.98), float2(-0.94, -0.34), float2(0.77, -0.64), float2(0.60, 0.23), float2(-0.50, 0.50), float2(-0.10, -0.64), float2(0.28, -0.22), float2(-0.10, 0.22), float2(-0.18, -0.09) };

// Two bits for each of +X,-X,+Y,-Y,+Z,-Z in the grid's own frame (RainPaths.cs).
// The spare w of the lasting fall marks the grids ready in this frame.
Texture3D<uint> FallPaths : register(t86);

// The offset disk has radius extent. The difference of any two absolute
// components changes by at most sqrt(2) * extent. Only reuse one answer
// when every one of the nine rays stays inside the same cone.
uint FallPathAnswer(uint paths, float3 way, float extent)
{
    float3 a = abs(way);
    // Leave a margin for nearly tied crossings and the offsets used by FallSolidOnLine.
    uint shift = a.x > a.y ? (a.x > a.z ? 0u : 8u) : (a.y > a.z ? 4u : 8u);
    float along = shift == 0u ? way.x : (shift == 4u ? way.y : way.z);
    float across = max(min(a.x, a.y), min(max(a.x, a.y), a.z));
    uint answer = (paths >> (shift + (along < 0.0 ? 2u : 0u))) & 3u;
    return across + 1.42 * extent < 0.98 * abs(along) ? answer : 0u;
}

// The share past the blocks. `lands`: the ground, which is no grid's. `knows`: false for a block that is of no grid known here, and then nothing is said of it.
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
    if (!knows)
        return 1.0;
    float stands = lands ? 1.0 : fallStands[max(own, 0)].w;
    float3 slowly = lands ? float3(0.0, 0.0, 0.0) : fallStands[max(own, 0)].xyz;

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
            float3 box = fallBox[e].xyz;
            [branch] if (all(cell > -0.4) && all(cell < fallBox[e].xyz + 0.4))
            {
                float3 leaves = normalize(FallTurned(e, normal));
                cell += leaves * 0.03125;
                [loop] for (int k = 0; k < 3 && FallLevelAt(e, cell) > 0; k++)
                    cell += leaves * 0.125;
                cell += leaves * (leans < 0.5 ? 0.125 : 0.0);
                [branch] if ((((uint)fallGoes[FALL_LASTING].w >> e) & 1u) && all(cell >= 0.0) && all(cell < box))
                {
                    uint paths = FallPaths.Load(int4((int3)cell + int3((int)(fallBox[e].w + 0.5), 0, 0), 0));
                    uint answer = FallPathAnswer(paths, centre, extent);
                    if (answer == 1u)
                        continue;
                    // A moving or newly parked grid can count fractionally. Keep
                    // its original per-ray weighting and partial-shadow rules.
                    if (answer == 2u && counts == 1.0 && all(frac(cell) > 0.002))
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
            int lines = near ? 3 : 1;
            [loop] for (int n = 0; n < lines; n++)
            {
                float2 swings = near ? FallLeftLines[n] * FALL_LEFT_WAVERS : 0.0;
                float3 way = up + side * swings.x + other * swings.y;
                way += normal * max(FALL_LEFT_ALONG - dot(way, normal), 0.0);
                way = FallTurned(e, way);
                way /= max(max(abs(way.x), max(abs(way.y), abs(way.z))), 1e-6);
                float past = 1.0 - counts * FallSolidOnLine(e, cell, way, 0.0, 1e5);
                int which = n % 3;
                float3 its = float3(which == 0 ? past : 1.0, which == 1 ? past : 1.0, which == 2 ? past : 1.0);
                through *= n < 3 ? its : 1.0;
                more *= n >= 3 && n < 6 ? its : 1.0;
                rest *= n >= 6 ? its : 1.0;
                if (n == 2 && any(through < 0.98) && any(through > 0.02))
                    lines = 9;
            }
            // The primary rays determine whether the rest count. Once all are
            // blocked, subsequent grids cannot reopen them.
            if (through.x == 0.0 && (!near || all(through == 0.0)))
                return 0.0;
        }
    }

    if (!near)
        return through.x;
    float first = dot(through, 1.0 / 3.0);
    return all(through > 0.98) || all(through < 0.02) ? first : dot(through + more + rest, 1.0 / 9.0);
}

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
                float got = 0.0;
                [unroll] for (int n = 0; n < 3; n++)
                {
                    float3 tops = float3(FallGround.Load(int4(middle + int2(-1, n - 1), map, 0)), FallGround.Load(int4(middle + int2(0, n - 1), map, 0)), FallGround.Load(int4(middle + int2(1, n - 1), map, 0)));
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
