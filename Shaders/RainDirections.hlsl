// Wind-aligned depth maps. All coordinates are grid local. A moving
// grid reuses its maps across translations. No world/camera positions baked in.
// Two records per direction (lasting, instantaneous), then a temporary cover
// box for new blocks. See RainDirections.cs. Unbound without a valid map.
StructuredBuffer<float4> FallProjection : register(t122);
// Keep full cover independent of porous surfaces. A grate above a sealed
// roof must never replace it as the reason that rain cannot get through.
StructuredBuffer<uint2> FallHeights : register(t123);
#ifndef FALL_PATHS
#define FALL_PATHS
Texture3D<uint> FallPaths : register(t86);      // (FallLeft.hlsl)
#endif

// What a surface asks of the lasting maps, in numbers of its own (RainDirections.LaySeen): nine vectors a grid. Rows 0 to 2 turn a place (metres from the camera)
// straight into its texel along, its texel across and its depth in the grid's lasting map; rows 3 to 5 do the same for a place in the grid's cells; 6 is the map's
// width, height, depth and first texel; 7 and 8 are the box of blocks not yet surveyed, w of 7 over nought while there is one. So a grid that is nowhere near
// costs three products and no reading. The place rows change with the camera and with a ship under way: they are no part of the table above, nor of what decides
// whether a map is drawn again. The drops still go by the table.
cbuffer FallSeen : register(b9)
{
    float4 fallSeen[54];
    float4 fallKept[6];     // for each grid, where it is kept how much of the rain of the last minutes has landed at each place about its blocks (WetField.cs): x its first byte, y places to a cell each way (0: it is not kept), z bytes to a row, w which cell of the grid its box begins with, from -128 to 127 each way, in eight bits each
};
#define FALL_SEEN 9

float3 FallAxes(float3 p, float major)
{
    return abs(major) == 1.0 ? p.yzx : abs(major) == 2.0 ? p.zxy : p;
}

float2 FallProjectUV(float3 p, float4 wind)
{
    return p.xy - wind.xy * p.z + max(wind.xy, 0.0) * wind.z + 1.0;
}

// Pending additions can extend beyond the old box. Project their bounds
// directly until their batch is ready. Never open a hole while surveying.
bool FallInCover(float3 lo, float3 hi, float3 p, float3 up)
{
    float3 inv = rcp(abs(up) < 1e-6 ? 1e-6 : up);
    float3 a = (lo - p) * inv, b = (hi - p) * inv;
    float3 first = min(a,b), last = max(a,b);
    return max(0.0, max(first.x, max(first.y, first.z))) <= min(last.x, min(last.y, last.z));
}

bool FallNewCover(int e, float3 p, float3 up)
{
    float4 lo = FallProjection[e * 6 + 4];
    [branch] if (lo.w > 0.0)
        return FallInCover(lo.xyz, FallProjection[e * 6 + 5].xyz, p, up);
    return false;
}

// (`face`: the way out of the face the place is on, in the grid's cells, for the same step along it as in FallProjectedExposure below; nought: none is taken.)
float FallDepthOpen(int e, float3 cell, int which, float3 face)
{
    float4 tile = FallProjection[e * 6 + which], wind = FallProjection[e * 6 + which + 1];
    float3 q = FallAxes(cell * tile.y, tile.x);
    if (tile.x < 0.0) q.z = wind.z - q.z;
    if (q.z >= wind.z) return 1.0;
    float2 uv = FallProjectUV(q, wind);
    if (any(uv < 0.0) || any(uv >= float2(tile.w, wind.w))) return 1.0;
    uint index = (uint)tile.z + (uint)uv.x + (uint)uv.y * (uint)tile.w;
    uint2 roof = FallHeights[index];
    float3 n = FallAxes(face, tile.x) * float3(1.0, 1.0, tile.x < 0.0 ? -1.0 : 1.0);
    float rises = n.z + dot(n.xy, wind.xy);
    if (rises > 1e-4)
        q.z += dot(n.xy / rises, frac(uv) - (n.xy > 0.0 ? 0.0 : 1.0)) + 1.0 - min(abs(n.z), 1.0);
    // Zero denotes open sky even for receivers below the grid.
    if (roof.x != 0u && q.z < (float)roof.x) return 0.0;
    if (roof.y != 0u && q.z < (float)(roof.y >> 2))
        return (roof.y & 3u) == 1u ? 0.75 : 0.4;
    return 1.0;
}

// Whether nothing stands over a place on (or over) a level face of a ship, by what is kept of each cell (RainPaths.cs): nothing straight over it from the next cell up (nor, on a grid that
// lies on its side, in a cone about that), or else nothing at all on the whole side that the rain comes from. The step along the level in a map with a block to a texel passes over the walls close by, and would
// rain into a shut cabin: it counts only here. 0: something may stand over it, and the map's first word holds. 1: nothing does. 2: the rain comes to it past the grid's box.
// A ship that has pitched so far that its slopes lie level has no straight way up: there the cones about each axis that the face leans to must all be clear, from the next cell across the corner.
// `face`: the way out of the face, in the grid's cells, length 1. `up`: back up the rain's way (FallUp).
uint FallNothingOver(int e, float3 cell, float3 face, float3 up)
{
    float3 box = fallBox[e].xyz, a = abs(face);
    float3 over = a.x > max(a.y, a.z) ? float3(sign(face.x), 0.0, 0.0) : a.y > a.z ? float3(0.0, sign(face.y), 0.0) : float3(0.0, 0.0, sign(face.z)), more = a > 0.35 ? sign(face) : 0.0;
    bool slopes = dot(abs(more), 1.0) > 1.5;
    float3 next = cell + (slopes ? more : over);
    [branch] if (any((cell < 0.0 && up <= 0.0) || (cell >= box && up >= 0.0)))
        return 2u;
    bool clear = false;
    [branch] if (all(cell >= 0.0) && all(cell < box) && FallLevelAt(e, over != 0.0 ? floor(cell) + 0.5 + 0.375 * over : cell) == 0)
    {
        bool past = any(next < 0.0) || any(next >= box);
        clear = past && !slopes;
        [branch] if (!clear && (((uint)fallGoes[FALL_LASTING].w >> e) & 1u) != 0)
        {
            int3 first = int3((int)(fallBox[e].w + 0.5), 0, 0);
            uint above = past ? 0u : FallPaths.Load(int4((int3)next + first, 0));
            [branch] if (slopes)
                above = (more.x != 0.0 ? above >> (more.x < 0.0 ? 2u : 0u) : 1u) & (more.y != 0.0 ? above >> (more.y < 0.0 ? 6u : 4u) : 1u) & (more.z != 0.0 ? above >> (more.z < 0.0 ? 10u : 8u) : 1u);
            else
                above >>= over.y > 0.0 ? 14u : over.y < 0.0 ? 15u : (over.x != 0.0 ? 0u : 8u) + (over.x + over.z < 0.0 ? 2u : 0u);
            uint side = FallPaths.Load(int4((int3)cell + first, 0)) >> (16u + (up.x < 0.0 ? 2u : 0u) + (up.y < 0.0 ? 4u : 0u) + (up.z < 0.0 ? 8u : 0u));
            clear = ((above | side) & 1u) != 0;
        }
    }
    return clear ? 1u : 0u;
}

float FallProjectedExposure(float3 place, float3 normal, int own, int count)
{
    float through = 1.0;
    float stands = own < 0 ? 1.0 : fallStands[max(0,own)].w;
    [loop] for (int e = 0; e < count && through > 0.0; e++)
    {
        int s = e * FALL_SEEN;
        float4 lo = fallSeen[s + 7];
        bool mine = own >= 0 && e == own;
        float3 at;
        [branch] if (mine || lo.w > 0.0)
        {
            float3 cell = FallInCells(e, place);
            [branch] if (mine)
            {
                float3 n = FallTurned(e, normal) / fallSpeed[e].w;
                cell += n * 0.03125;
                // Step off the receiver only. A recessed or angled face needs
                // no face ID and never starts another search through the grid.
                [loop] for (int i = 0; i < 3 && FallLevelAt(e, cell) > 0; ++i)
                    cell += n * 0.125;
            }
            // New cover comes first: before what the grid counts for, and before
            // its old map is found to end short of a block that is not in it yet.
            [branch] if (lo.w > 0.0)
            {
                if (FallInCover(lo.xyz, fallSeen[s + 8].xyz, cell, FallUp(e, fallGoes[FALL_LASTING].xyz))) return 0.0;
            }
            at = float3(dot(fallSeen[s + 3].xyz, cell) + fallSeen[s + 3].w, dot(fallSeen[s + 4].xyz, cell) + fallSeen[s + 4].w, dot(fallSeen[s + 5].xyz, cell) + fallSeen[s + 5].w);
        }
        else
            at = float3(dot(fallSeen[s].xyz, place) + fallSeen[s].w, dot(fallSeen[s + 1].xyz, place) + fallSeen[s + 1].w, dot(fallSeen[s + 2].xyz, place) + fallSeen[s + 2].w);
        float weight = mine ? 1.0 : min(stands, fallStands[e].w);
        float4 map = fallSeen[s + 6];
        // A passing ship stops new drops but doesn't instantly dry a wet deck.
        // (Past the map's depth or its edge nothing of this grid stands over the place: nothing is read.)
        [branch] if (weight > 0.01 && at.z < map.z && all(at.xy >= 0.0) && all(at.xy < map.xy))
        {
            uint2 roof = FallHeights[(uint)map.w + (uint)at.x + (uint)at.y * (uint)map.x];
            // The map has one depth to a texel, and a face it looks along (a floor, once the rain leans more than it falls) changes in depth by whole blocks from one
            // side of a texel to the other. Asked as it lay, the floor stood in its own way: dry bars across it, which went along it with the wind and cut the puddles
            // into ridges. So a place said to be covered is asked again, gone along its own face to where the texel was taken (its middle; on a ship, whose map has all
            // that touches a texel, the corner furthest up the rain's way) and up by the one depth that a block is long. To a face square to the map's way that is
            // nothing. A ship's walls are left as they were: so rough a map would let the rain in under an overhang there.
            // So is any wall that the rain all but runs along: half a texel across is a long way up it, and out over a roof (ShelterCheck.Under.cs).
            // And a ship's floor takes the step only where nothing stands over it (FallNothingOver): asked where the step says another thing, and nowhere else.
            [branch] if (at.z < (float)max(roof.x, roof.y >> 2))
            {
                float3 n = FallTurned(e, normal) / fallSpeed[e].w, a = fallSeen[s + 3].xyz, b = fallSeen[s + 4].xyz, c = fallSeen[s + 5].xyz;
                float parts = dot(c, c), leaves = dot(n, c);
                float2 leans = float2(dot(a, c), dot(b, c)) / -parts, along = float2(dot(n, a), dot(n, b)) + leans * leaves;
                float rises = leaves + dot(leans, along);       // (how far off the face it leads: a texel along and across, and a depth up the rain's way)
                bool fine = parts > 4.0;
                if (rises > 1e-4 && (fine && rises > 0.15 * sqrt(parts) || dot(normal, fallGoes[FALL_STRAIGHT].xyz) < -0.97 * length(fallGoes[FALL_STRAIGHT].xyz)))
                {
                    float then = at.z;
                    at.z += dot(along / rises, frac(at.xy) - (fine ? 0.5 : along > 0.0 ? 0.0 : 1.0)) + 1.0 - min(abs(leaves) / sqrt(parts), 1.0);
                    float2 tops = float2(roof.x, roof.y >> 2);
                    [branch] if (!fine && any(then < tops && at.z >= tops))
                        at.z = FallNothingOver(e, FallInCells(e, place) + n * 0.03125, n, FallUp(e, fallGoes[FALL_LASTING].xyz)) > 0u ? at.z : then;
                }
            }
            // Zero denotes open sky even for receivers below the grid.
            float open = 1.0;
            if (roof.x != 0u && at.z < (float)roof.x)
                open = 0.0;
            else if (roof.y != 0u && at.z < (float)(roof.y >> 2))
                open = (roof.y & 3u) == 1u ? 0.75 : 0.4;
            through *= lerp(1.0, open, weight);
        }
    }
    return through;
}

// For a drop in the air (`normal`: straight up) or one that lands (the way out of what it lands on).
float FallProjectedDrops(float3 at, float3 normal)
{
    float through = 1.0;
    bool level = dot(normal, fallGoes[FALL_STRAIGHT].xyz) < -0.97 * length(fallGoes[FALL_STRAIGHT].xyz);
    [loop] for (int e = 0; e < (int)(fallHead.x + 0.5) && through > 0.0; e++)
    {
        float3 cell = FallInCells(e, at), up = FallUp(e, fallGoes[FALL_NOW].xyz);
        if (FallNewCover(e, cell, up)) return 0.0;
        [branch] if (FallProjection[e * 6 + 2].x != 0.0)
        {
            float open = FallDepthOpen(e, cell, 2, 0.0);
            // A map with a block to a texel has a deck stand in the way of all that is just over it, once the rain leans more than it falls: no splash on it, and no drop for a
            // metre or two over it. So a place that it says is covered is asked again by a step along the level, as the wet on that deck is, and like that only where nothing stands
            // over it: no map of the rooms is here to know a cabin by. Anywhere else it stays dry.
            [branch] if (open < 1.0 && level)
            {
                float3 face = FallTurned(e, normal) / fallSpeed[e].w;
                uint over = FallNothingOver(e, cell, face, up);
                [branch] if (over == 2u)
                    open = 1.0;
                else if (over == 1u)
                    open = FallDepthOpen(e, cell, 2, face);
            }
            through *= open;
        }
        else
            through *= 1.0 - FallSolidOnLine(e, cell, up, 0.0, 1e5);
    }
    return through;
}
