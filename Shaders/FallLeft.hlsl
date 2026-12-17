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

#define FALL_LEFT_WAVERS 0.15   // how far the drops swing about the mean way: metres to each side for one along it
#define FALL_LEFT_ALONG 0.18    // a face turned from the rain, or all but along it, gets what runs and blows along it: how much a line from it leaves it by, at the least

// Where the lines of one place are laid round the mean way: three at first, and the other three only where those do not agree. An even spread within a circle.
static const float2 FallLeftLines[6] = { float2(0.0, -0.45), float2(0.75, 0.55), float2(-0.75, 0.55), float2(0.0, 1.0), float2(0.85, -0.5), float2(-0.85, -0.5) };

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

    float3 through[2] = { float3(1.0, 1.0, 1.0), float3(1.0, 1.0, 1.0) };
    [loop] for (int e = 0; e < count; e++)
    {
        float counts = e == own ? 1.0 : min(stands, fallStands[e].w);
        [branch] if (counts > 0.01)
        {
            // Back up the way it came: past this grid for its own faces, and past the thing that got it for what stands over that.
            float3 up = (e == own ? fallStands[e].xyz : slowly) - fallGoes[FALL_LASTING].xyz;
            up /= max(length(up), 1e-3);
            float leans = dot(up, normal);
            float3 side = normalize(cross(up, abs(up.x) < 0.7 ? float3(1.0, 0.0, 0.0) : float3(0.0, 1.0, 0.0))), other = cross(up, side);

            // (Moved out of the part its own face lies in, as FallPastBlocksOn does it. A line that goes along a slanting face begins a part further out: the face is known here as steps.)
            float3 cell = FallInCells(e, place);
            [branch] if (all(cell > -0.4) && all(cell < fallBox[e].xyz + 0.4))
            {
                float3 leaves = normalize(FallTurned(e, normal));
                cell += leaves * 0.03125;
                [loop] for (int k = 0; k < 3 && FallLevelAt(e, cell) > 0; k++)
                    cell += leaves * 0.125;
                cell += leaves * (leans < 0.5 ? 0.125 : 0.0);
            }

            [loop] for (int round = 0; round < 2; round++)
            {
                // (The second three only where the first do not agree: most of a floor is wholly in the rain or wholly out of it.)
                float3 got = through[0];
                bool agree = round == 1 && (all(got > 0.98) || all(got < 0.02));
                [loop] for (int n = 0; n < (near ? 3 : 1) && !agree; n++)
                {
                    float2 swings = near ? FallLeftLines[round * 3 + n] * FALL_LEFT_WAVERS : 0.0;
                    float3 way = up + side * swings.x + other * swings.y;
                    way += normal * max(FALL_LEFT_ALONG - dot(way, normal), 0.0);
                    way = FallTurned(e, way);
                    way /= max(max(abs(way.x), max(abs(way.y), abs(way.z))), 1e-6);
                    through[round][n] *= 1.0 - counts * FallSolidOnLine(e, cell, way, 0.0, 1e5);
                }
            }
        }
    }

    if (!near)
        return through[0].x;
    float first = dot(through[0], 1.0 / 3.0);
    return all(through[0] > 0.98) || all(through[0] < 0.02) ? first : 0.5 * first + dot(through[1], 1.0 / 6.0);
}

// The share past the ground alone, along one of the ways there are maps for, with no step anywhere: the fine map goes over into the coarse one, and
// that into nothing known, over some way before each ends.
float FallLeftGround(float3 place, float3 normal, uint way)
{
    float says[2] = { 1.0, 1.0 }, trust[2] = { 0.0, 0.0 };
    [loop] for (uint m = 0; m < 2 && trust[0] < 1.0; m++)
    {
        uint map = way * 2 + m;
        [branch] if (fallLies[map].x > 0.5)
        {
            float4 from = float4(place + normal * fallLies[map].y, 1.0);
            float3 at = float3(dot(fallMap[map * 3], from), dot(fallMap[map * 3 + 1], from), dot(fallMap[map * 3 + 2], from));
            float2 in_ = min(at.xy, FALL_PLACES - at.xy);
            trust[m] = saturate((min(in_.x, in_.y) - 1.0) * 0.1);
            [branch] if (trust[m] > 0.0)
            {
                int2 low = (int2)(at.xy - 0.5);
                float2 part = at.xy - 0.5 - low;
                float4 tops = float4(FallGround.Load(int4(low, map, 0)), FallGround.Load(int4(low + int2(1, 0), map, 0)), FallGround.Load(int4(low + int2(0, 1), map, 0)), FallGround.Load(int4(low + int2(1, 1), map, 0)));
                says[m] = dot(tops > at.z ? 0.0 : 1.0, float4((1.0 - part.x) * (1.0 - part.y), part.x * (1.0 - part.y), (1.0 - part.x) * part.y, part.x * part.y));
            }
        }
    }

    return lerp(lerp(1.0, says[1], trust[1]), says[0], trust[0]);
}

// How much of what has fallen landed on this place of a surface, 0 to 1: of the share that a surface facing so has, what nothing over it kept
// off. (How a face's own turn to the fall counts is in what is kept of it, and is not counted here again.) `normal`: the way out of the flat
// face, length 1. `lands`: it is the ground. `knows`: whether the blocks of the grid it is part of are known here; if not it is 1.
float FallLeft(float3 place, float3 normal, bool lands, out bool knows)
{
    knows = false;
    [branch] if (fallHead.y < 0.5 || dot(fallGoes[FALL_LASTING].xyz, fallGoes[FALL_LASTING].xyz) < 1e-6)
        return 1.0;

    // The ground over it. Of a slope that is turned from the rain the map says that the hill itself stands in the way. But the wet side of a
    // hill and its lee are in the record of the ground already, as far as they are to be seen: so there it is only asked what stands right over the place.
    float3 goes = fallGoes[FALL_LASTING].xyz;
    float turned = lands ? saturate(-4.0 * dot(normal, goes) / max(length(goes), 1e-3)) : 1.0;
    float past = turned > 0.0 ? FallLeftGround(place, normal, FALL_LASTING) : 0.0;
    [branch] if (past < 1.0 && turned < 1.0)
        past = lerp(max(past, FallLeftGround(place, normal, FALL_STRAIGHT)), past, turned);

    float blocks = FallLeftBlocks(place, normal, lands, dot(place, place) < 150.0 * 150.0, knows);
    return past * blocks;
}
