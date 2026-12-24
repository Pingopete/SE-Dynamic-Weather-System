// The one shared shadow of what falls: how much of the rain, the snow or the dust that falls along a given way reaches a
// place, past the blocks of the grids near the camera and past the ground. FallShadow.cs fills it and binds it, and says
// the same on the processor; docs-research/refactor/shared-shadow.md is how to ask it.
//
// This text is in the sky's shaders and, word for word, in what is added to the game's own surface shaders
// (Overlay.hlsli), so every name in it begins with Fall. Its slots are its own in both (FallShadow.ConstantSlot and the
// two after it). Where nothing has been handed over the numbers are nought, and everything reaches everywhere.
//
// All places are metres from the camera along the axes of the world. All answers are shares: 1, all of it gets there; 0, none.

#define FALL_NOW 0u         // the way of whatever is falling now, gusts and all: what the drops in the air go by
#define FALL_LASTING 1u     // a slow mean of it over most of a minute, kept when nothing falls: for wet ground and whatever else a fall has left
#define FALL_STRAIGHT 2u    // straight down: what stands right over a place, whatever the wind does

cbuffer FallShadow : register(b11)
{
    float4 fallHead;        // x: how many grids there are; y: 1 if there is anything at all to ask (a grid or a map of the ground); z: how far from the camera the furthest corner of any of their boxes is, metres; w: how far what a fall has left keeps to where it lands, 0 to 1 (FallLeft.hlsl)
    float4 fallGoes[3];     // each way of falling: xyz how it goes through the world, metres a second
    float4 fallRow[18];     // for each grid, the three rows that turn a place into one of its cells
    float4 fallBox[6];      // its box: xyz how many cells it is each way, w where it starts in the picture of all of them
    float4 fallSpeed[6];    // xyz: how the grid itself goes through the world, metres a second; w: its cells to a metre
    float4 fallMap[18];     // for each map of the ground (two to a way, the fine one first), three rows that turn a place into: how many places along, how many across, and metres over where its heights are counted from
    float4 fallLies[6];     // and for each: x 1 if there is one; y metres from one place to the next
    float4 fallStands[6];   // for each grid, for what a fall has left: xyz a slow mean of how it goes through the world, as FALL_LASTING is one of the fall; w how long it has stood where it stands, 0 (under way, or just come to rest) to 1 (a minute and a half and more)
};

Texture3D<uint4> FallBlocks : register(t84);        // how much each part of the cells of the grids stops (RainStops.cs): 64 parts to a cell, four each way, two bits each, the lowest first; side by side for all the grids
Texture2DArray<float> FallGround : register(t85);   // the height of the highest solid ground over each place of each map, along its own way of falling (RainTops.cs)

#define FALL_PLACES 128     // places to a map each way (RainTops.Side)

// What each of the four levels of a part lets by (BlockCover.Levels, which must be the same), as log2 of it.
static const float FallLetsLog[4] = { 0.0, -0.4150375, -1.3219281, -100.0 };

// The level of the part of one grid's cells that a place in them is in, 0 to 3 (0 outside its box).
uint FallLevelAt(int e, float3 cell)
{
    if (any(cell < 0.0) || any(cell >= fallBox[e].xyz))
        return 0;
    int3 c = (int3)floor(cell), p = clamp((int3)floor((cell - c) * 4.0), 0, 3);
    uint4 full = FallBlocks.Load(int4(c.x + (int)(fallBox[e].w + 0.5), c.yz, 0));
    int part = p.x + p.y * 4 + p.z * 16;
    uint word = part < 32 ? (part < 16 ? full.x : full.y) : (part < 48 ? full.z : full.w);
    return (word >> ((part & 15) * 2)) & 3;
}

// How much of what goes along a line through the cells of one grid is stopped on the way: from a place in its cells, along `way`
// (the longest of whose three is 1, so that what is gone along it is counted in cells), between `from` and `to`. 1: all of it.
// Most lines never touch the box of the grid, and are done with after one look at that. The others go from cell to cell as the
// line crosses them, so that none is missed and an empty one costs one reading; a cell with something in it is gone
// through in quarters, which is how finely it is known what stops the rain there: each part passes on what its level lets by,
// to the power of how much of its depth along the way the line goes through (a slanting line through a grating that goes through
// two of its parts, a little of each, goes through it once).
float FallSolidOnLine(int e, float3 cell, float3 way, float from, float to)
{
    float3 box = fallBox[e].xyz;
    int3 last = (int3)(box + 0.5) - 1, starts = int3((int)(fallBox[e].w + 0.5), 0, 0);
    // Straight along the parts of its cells, or as good as: on the border between two of them it would find neither the one nor the other, for the little it goes to one side is lost in what a float holds
    // of the place (a lone wet spot under a sound roof). It goes straight then, a hundredth of a part beside the border. (Two thousandths: 10 cm in 50 m.)
    bool3 straight = abs(way) < 0.002;
    cell = straight ? (floor(cell * 4.0) + clamp(frac(cell * 4.0), 0.01, 0.99)) * 0.25 : cell;
    way = straight ? 0.0 : way;
    float3 per = 1.0 / (straight ? 1e-7 : way);
    float3 ahead = per > 0.0 ? 1.0 : 0.0;       // which side of a cell the line leaves it by
    float3 one = -cell * per, other = (box - cell) * per, goesIn = min(one, other), goesOut = max(one, other);
    float t = max(max(goesIn.x, goesIn.y), max(goesIn.z, from)), end = min(min(goesOut.x, goesOut.y), min(goesOut.z, to));
    float through = 1.0;
    [loop] for (int n = 0; n < 500 && t < end; n++)
    {
        int3 c = clamp((int3)floor(cell + way * (t + 5e-4)), 0, last);
        uint4 full = FallBlocks.Load(int4(c + starts, 0));
        float3 edges = (c + ahead - cell) * per;
        float leaves = min(edges.x, min(edges.y, edges.z));
        [branch] if (any(full != 0))
        {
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

// A place, in the cells of one grid.
float3 FallInCells(int e, float3 place)
{
    float4 r0 = fallRow[e * 3], r1 = fallRow[e * 3 + 1], r2 = fallRow[e * 3 + 2];
    return float3(dot(r0.xyz, place) + r0.w, dot(r1.xyz, place) + r1.w, dot(r2.xyz, place) + r2.w);
}

// A way through the world, in the cells of one grid.
float3 FallTurned(int e, float3 way)
{
    return float3(dot(fallRow[e * 3].xyz, way), dot(fallRow[e * 3 + 1].xyz, way), dot(fallRow[e * 3 + 2].xyz, way));
}

// Back up the way something comes past one grid, in its cells, the longest of the three 1. `goes`: how it goes through the world, metres
// a second. A ship under way meets it from ahead, and has its dry place behind it.
float3 FallUp(int e, float3 goes)
{
    float3 up = FallTurned(e, fallSpeed[e].xyz - goes);
    float most = max(abs(up.x), max(abs(up.y), abs(up.z)));
    return most < 1e-6 ? 0.0 : up / most;
}

// Past the blocks of the grids alone, for anything that goes through the world as `goes` says, metres a second: a way of falling of its own.
// What falls comes down a slant, by the wind: so the dry place behind a wall is not straight under its top but leans downwind of it, rain
// blows in under the windward side of a roof, and as a gust passes the dry place shifts. It is found by going back from the place the way
// the rain came, as far as the grid goes: a wing or a bridge keeps the rain off what is under it however high it is.
float FallPastBlocks(float3 place, float3 goes)
{
    int count = (int)(fallHead.x + 0.5);
    float through = 1.0;
    [loop] for (int e = 0; e < count && through > 0.0; e++)
        through *= 1.0 - FallSolidOnLine(e, FallInCells(e, place), FallUp(e, goes), 0.0, 1e5);
    return through;
}

// The same for a place on a surface, `normal` its way out (length 1). The parts of a cell are 0.6 m large on a large block, and the one a
// face lies in is taken up by the block that has the face, wholly or in part: so for each grid the place is first moved out along the normal
// to the first part that is open, no further than one part and a half. And a face that is turned away from the fall gets none of it: by the
// way it comes past the grid whose box the place is in, if there is one.
float FallPastBlocksOn(float3 place, float3 normal, float3 goes)
{
    int count = (int)(fallHead.x + 0.5);
    float through = 1.0;
    float3 past = goes;
    bool found = false;
    [loop] for (int e = 0; e < count && through > 0.0; e++)
    {
        float3 cell = FallInCells(e, place);
        [branch] if (all(cell > -0.4) && all(cell < fallBox[e].xyz + 0.4))
        {
            if (!found)
                past = goes - fallSpeed[e].xyz;
            found = true;
            float3 leaves = normalize(FallTurned(e, normal));
            cell += leaves * 0.03125;
            [loop] for (int k = 0; k < 3 && FallLevelAt(e, cell) > 0; k++)
                cell += leaves * 0.125;
        }

        through *= 1.0 - FallSolidOnLine(e, cell, FallUp(e, goes), 0.0, 1e5);
    }

    return through * saturate(-10.0 * dot(normal, past) / max(length(past), 1e-3));
}

// Past the ground alone, for one of the ways that there are maps for. `normal`: nought for a place in the air; for a place on a surface its
// way out, and the place is then moved out by one place of the map, so that a slope does not stand over itself. Where the fine map (a metre
// to a place, 64 m round the camera) ends the coarse one goes on (four metres, 256 m), and past that nothing is known and nothing kept off.
float FallPastGround(float3 place, float3 normal, uint way)
{
    [loop] for (uint m = way * 2; m < way * 2 + 2; m++)
    {
        [branch] if (fallLies[m].x > 0.5)
        {
            float4 from = float4(place + normal * fallLies[m].y, 1.0);
            float3 at = float3(dot(fallMap[m * 3], from), dot(fallMap[m * 3 + 1], from), dot(fallMap[m * 3 + 2], from));
            [branch] if (all(at.xy >= 0.0) && all(at.xy < (float)FALL_PLACES))
                return FallGround.Load(int4((int2)at.xy, m, 0)) > at.z ? 0.0 : 1.0;
        }
    }

    return 1.0;
}

// The same with a soft edge, a place of the map wide: the four places round about, each by how near it is.
float FallPastGroundSoft(float3 place, float3 normal, uint way)
{
    [loop] for (uint m = way * 2; m < way * 2 + 2; m++)
    {
        [branch] if (fallLies[m].x > 0.5)
        {
            float4 from = float4(place + normal * fallLies[m].y, 1.0);
            float3 at = float3(dot(fallMap[m * 3], from), dot(fallMap[m * 3 + 1], from), dot(fallMap[m * 3 + 2], from));
            [branch] if (all(at.xy >= 0.5) && all(at.xy < FALL_PLACES - 0.5))
            {
                int2 low = (int2)(at.xy - 0.5);
                float2 part = at.xy - 0.5 - low;
                float4 tops = float4(FallGround.Load(int4(low, m, 0)), FallGround.Load(int4(low + int2(1, 0), m, 0)), FallGround.Load(int4(low + int2(0, 1), m, 0)), FallGround.Load(int4(low + int2(1, 1), m, 0)));
                return dot(tops > at.z ? 0.0 : 1.0, float4((1.0 - part.x) * (1.0 - part.y), part.x * (1.0 - part.y), (1.0 - part.x) * part.y, part.x * part.y));
            }
        }
    }

    return 1.0;
}

// ---- what to ask ---------------------------------------------------------------------------------------------------

// How much of what falls reaches a place in the air, past blocks and ground together. `way`: FALL_NOW, FALL_LASTING or FALL_STRAIGHT.
float FallReaches(float3 place, uint way)
{
    [branch] if (fallHead.y < 0.5)
        return 1.0;
    float past = FallPastGround(place, 0.0, way);
    [branch] if (past > 0.0)
        past *= FallPastBlocks(place, fallGoes[way].xyz);
    return past;
}

// How much of it reaches a place on a surface. `normal`: the way out of the surface, length 1.
float FallReachesOn(float3 place, float3 normal, uint way)
{
    [branch] if (dot(fallGoes[way].xyz, fallGoes[way].xyz) < 1e-6)
        return 1.0;     // (nothing has been handed over)
    float past = FallPastGround(place, normal, way);
    [branch] if (past > 0.0)
        past *= FallPastBlocksOn(place, normal, fallGoes[way].xyz);
    return past;
}

// The same with a soft edge. `wavers`: how far the fall swings about its way, metres across for one along it (0.1 to 0.3): the further below
// the roof, the wider the edge, as it is for real rain. Four lines through the blocks in place of one: for a surface that is drawn, not for thousands of drops.
float FallReachesSoft(float3 place, float3 normal, uint way, float wavers)
{
    [branch] if (dot(fallGoes[way].xyz, fallGoes[way].xyz) < 1e-6)
        return 1.0;
    float past = FallPastGroundSoft(place, normal, way);
    [branch] if (past > 0.0)
    {
        float3 goes = fallGoes[way].xyz;
        [branch] if (fallHead.x < 0.5)
            return past * FallPastBlocksOn(place, normal, goes);
        float fast = max(length(goes), 1e-3);
        float3 side = normalize(cross(goes, abs(goes.x) < 0.7 * fast ? float3(1.0, 0.0, 0.0) : float3(0.0, 1.0, 0.0))) * (fast * wavers), other = cross(goes / fast, side);
        float sum = 0.0;
        [loop] for (int k = 0; k < 4; k++)
            sum += FallPastBlocksOn(place, normal, goes + (k < 2 ? side : other * 0.5) * ((k & 1) == 0 ? 1.0 : -1.0));
        past *= 0.25 * sum;
    }

    return past;
}
