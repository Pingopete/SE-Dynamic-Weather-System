// 3D snow, how much lies where: the planet's record (GroundRecord.Deep.cs, handed over as a small table round the camera), made less by what stands over a place and by how steep it is, into SnowLiesAt
// (SnowDeepLies.cs says when and which pieces). Owner: the depth part.
#include "SnowDeep.hlsli"
#include "FallShadow.hlsl"

cbuffer SnowLiesJob : register(b1)
{
    float4 l_table;         // xy = the table's first place, in steps from the frame's origin, along the table's own axes; z = its first height, in steps over the low ground; w = 1 / metres of a step up
    float4 l_high;          // x = metres that the frame's origin lies over the low ground; y = 1 / the planet's radius there; zw = where the frame's origin is in the pattern of the unevenness, metres: so that this stays where it is when the frame is laid anew
    float4 l_much;          // x = the owner's dial; y = metres of snow on the planet's own snow, the dial in it; zw = how steep ground can be that snow lies on (ws_slopes.xy of the painted snow)
    float4 l_ways;          // the frame's east and north, along the table's axes
    float4 l_grain;         // and along the pattern's
    float4 l_piece[64];     // the pieces of 16 by 16 cells to be made: xy = first cell, z = slice
};
Texture3D<float4> SnowTable : register(t7);         // x = metres of snow, y = how whole the paint is, z = how fresh it is
RWTexture2DArray<float2> SnowLiesTo : register(u0);

#define LIES_ACROSS 41.0
#define LIES_UP 16.0
#define LIES_STEP 32.0

// How open a place on the ground is straight up, past the grids that stand there. One that is only passing over does not count, and one that has come down counts by how long ago (fallStands).
float LiesOpen(float3 from)
{
    float open = 1.0;
    int count = (int)(fallHead.x + 0.5);
    [loop] for (int e = 0; e < count && open > 0.0; e++)
    {
        [branch] if (fallStands[e].w > 0.05)
        {
            float3 up = FallTurned(e, s_up.xyz);
            up /= max(max(abs(up.x), max(abs(up.y), abs(up.z))), 1e-6);
            open *= 1.0 - fallStands[e].w * FallSolidOnLine(e, FallInCells(e, from), up, 0.0, 1e5);
        }
    }
    return open;
}

[numthreads(8, 8, 1)] void CSSnowLies(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID)
{
    float4 piece = l_piece[group.z];
    int2 cell = (int2)piece.xy + (int2)id.xy;
    int slice = (int)piece.z;
    float t = SNOW_LIES_CELL(slice);
    float2 p = ((float2)cell + 0.5) * t, lies = 0.0;
    int3 to = int3(cell & (SNOW_LIES_CELLS - 1), slice);
    float known;
    float high = SnowGroundHigh(p, known);
    [branch] if (known < 0.5)
    {
        // (How high and how steep it is nobody knows: no snow with a shape.)
        SnowLiesTo[to] = 0.0;
        return;
    }

    // How steep, over the breadth of one of the ground's own triangles. By the paint's rule, against what is up just there.
    float away = max(0.5, 0.5 * t), w, e_, s_, n_;
    float2 slope = float2(SnowGroundHigh(p + float2(away, 0), e_) - SnowGroundHigh(p - float2(away, 0), w), SnowGroundHigh(p + float2(0, away), n_) - SnowGroundHigh(p - float2(0, away), s_)) / (2.0 * away) + p * l_high.y;
    float holds = min(min(e_, w), min(n_, s_)) < 0.5 ? 0.0 : saturate((rsqrt(1.0 + dot(slope, slope)) - l_much.z) * l_much.w);

    float over = l_high.x + high + 0.5 * dot(p, p) * l_high.y;
    float3 at = float3((p.x * l_ways.xy + p.y * l_ways.zw) / LIES_STEP - l_table.xy, over * l_table.w - l_table.z);
    float4 table = SnowTable.SampleLevel(SnowClamped, (at + 0.5) / float3(LIES_ACROSS, LIES_ACROSS, LIES_UP), 0);

    // No depth where the paint has holes, by the slope as by the thaw (GroundRecord.Seen), and less of it the steeper it is.
    float depth = table.x * l_much.x * holds * smoothstep(0.78, 0.88, table.y * holds), fresh = table.z;

    // The planet's own snow is white whatever the weather does: a thin layer, or what has fallen on it if that is more.
    float own = l_much.y * smoothstep(0.6, 1.0, SnowOwn(p)) * holds * smoothstep(0.78, 0.88, holds);
    fresh = own > depth ? lerp(0.3, fresh, depth / own) : fresh;
    depth = max(depth, own);

    [branch] if (depth > 0.0005)
    {
        // Nowhere does it lie quite even: some metres wide, a tenth or two.
        float2 q = p.x * l_grain.xy + p.y * l_grain.zw + l_high.zw;
        depth *= max(1.0 + 0.14 * SnowLumps(q / 23.0 + 7.7) + 0.10 * SnowLumps(q / 6.1 + 3.1) + (t < 2.0 ? 0.06 * SnowLumps(q / 2.2 + 5.3) : 0.0), 0.4);

        // Under a roof none, and it runs out just before the edge of one, not after.
        [branch] if (fallHead.x > 0.5)
        {
            float3 from = SnowFromCamera(float3(p, high + 0.12));
            float side = max(0.35, 0.4 * t);
            float3 a = s_east.xyz * side, b = s_north.xyz * side;
            float open = LiesOpen(from) + LiesOpen(from + a) + LiesOpen(from - a) + LiesOpen(from + b) + LiesOpen(from - b);
            depth *= smoothstep(0.55, 1.0, open * 0.2);
        }

        lies = float2(depth, fresh);
    }

    SnowLiesTo[to] = lies;
}
