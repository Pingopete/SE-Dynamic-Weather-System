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
    float4 l_stand;         // x = a bit for each grid that stands here (SnowDeepLies.SeeGrids)
    float4 l_was;           // xy = where this frame's origin lies in the frame of measure before it, w = 1 if what stood there is handed over (SnowStoodAt)
    float4 l_wasWays;       // and its east and north, along the axes of that one
    float4 l_piece[64];     // the pieces of 16 by 16 cells to be made: xy = first cell, z = slice + 8 x how (1: this map does not know what stood there, 2: the frame before or the coarser slice may, 4: its holes are carved, and it is whole again without them, 8: what covered it was only guessed at), w = metres of new and blown snow since it was last made
};
Texture3D<float4> SnowTable : register(t7);         // x = metres of snow, y = how whole the paint is, z = how fresh it is
Texture2DArray<uint> SnowStoodAt : register(t9);    // what stood where by the frame of measure before
RWTexture2DArray<float2> SnowLiesTo : register(u0);
RWTexture2DArray<uint> SnowStandsTo : register(u1); // SNOW_STANDS_* (SnowDeep.hlsli)
Texture2DArray<float> SnowBareWas : register(t10);  // the next one by the frame of measure before
RWTexture2DArray<float> SnowBareTo : register(u3);  // how bare the painted snow of the ground is to be here (WS_Bare, Overlay.hlsli), 0 to 1: under cover, and where that is gone until new snow has come

// Metres of new or blown snow that hide the ground again.
#define LIES_HIDES 0.01

#define LIES_ACROSS 41.0
#define LIES_UP 16.0
#define LIES_STEP 32.0

// How open a place on the ground is straight up, past the grids that stand there; one that is only passing over does not count. And how long that which covers any of it has stood, 0 to 1 (fallStands).
static float LiesSince;
float LiesOpen(float3 from)
{
    float open = 1.0;
    int count = (int)(fallHead.x + 0.5);
    [loop] for (int e = 0; e < count && open > 0.0; e++)
    {
        [branch] if (((uint)(l_stand.x + 0.5) >> e & 1u) && fallStands[e].w > 0.05)
        {
            float3 up = FallTurned(e, s_up.xyz);
            up /= max(max(abs(up.x), max(abs(up.y), abs(up.z))), 1e-6);
            float shut = FallSolidOnLine(e, FallInCells(e, from), up, 0.0, 1e5);
            open *= 1.0 - shut;
            if (shut > 0.0) LiesSince = max(LiesSince, fallStands[e].w);
        }
    }
    return open;
}
// (A post or a rail that lets half of it by takes little away.)
float LiesClear(float open) { return smoothstep(0.35, 0.65, open); }

[numthreads(8, 8, 1)] void CSSnowLies(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID)
{
    float4 piece = l_piece[group.z];
    int2 cell = (int2)piece.xy + (int2)id.xy;
    int slice = (int)piece.z & 7;
    uint how = (uint)piece.z >> 3, stood = 0u;
    float t = SNOW_LIES_CELL(slice);
    float2 p = ((float2)cell + 0.5) * t, lies = 0.0;
    int3 to = int3(cell & (SNOW_LIES_CELLS - 1), slice);
    float known;
    float high = SnowGroundHigh(p, known);
    [branch] if (known < 0.5)
    {
        // (How high and how steep it is nobody knows: no snow with a shape.)
        SnowLiesTo[to] = 0.0;
        SnowStandsTo[to] = 0u;
        SnowBareTo[to] = 0.0;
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

    // How bare it was, and how much of that has been snowed over since. (Of the coarser slice only what is open: how far a cover reaches is better seen from here.)
    float bare = how & 9u ? 0.0 : saturate(SnowBareTo[to] - piece.w / LIES_HIDES), covered = 0.0;
    [branch] if (how & 2u)
    {
        [branch] if (l_was.w > 0.5) { if (SnowOut(p, SNOW_LIES_CELLS, t) < 0.97) bare = SnowBareWas.Load(int4((int2)floor((l_was.xy + p.x * l_wasWays.xy + p.y * l_wasWays.zw) / t) & (SNOW_LIES_CELLS - 1), slice, 0)); }
        else if (slice < SNOW_LIES_SLICES - 1)
        {
            int3 over_ = int3((int2)floor(p / SNOW_LIES_CELL(slice + 1)) & (SNOW_LIES_CELLS - 1), slice + 1);
            if (SnowStandsHow(SnowStandsTo[over_]) != SNOW_STANDS_COVERED) bare = SnowBareTo[over_];
        }
    }

    [branch] if (depth > 0.0005)
    {
        // Nowhere does it lie quite even: some metres wide, a tenth or two.
        float2 q = p.x * l_grain.xy + p.y * l_grain.zw + l_high.zw;
        depth *= max(1.0 + 0.14 * SnowLumps(q / 23.0 + 7.7) + 0.10 * SnowLumps(q / 6.1 + 3.1) + (t < 2.0 ? 0.06 * SnowLumps(q / 2.2 + 5.3) : 0.0), 0.4);

        float open = 1.0;
        // Where something really covers the ground there is none, and it does not stand upright round that: the slope the trails' walls have too (Snow3dCarve), 82 degrees in settled snow and about 60 in new.
        [branch] if (fallHead.x > 0.5)
        {
            float3 from = SnowFromCamera(float3(p, high + 0.12));
            float side = max(0.35, 0.4 * t);
            float3 a = s_east.xyz * side, b = s_north.xyz * side;
            LiesSince = 0.0;
            float leans = lerp(6.0, 1.75, saturate(fresh)) / depth, here = LiesOpen(from);
            open = here;
            [branch] if (here <= 0.0)
            {
                // Closed off, a hand's breadth in from every edge: no drift reaches in either (SnowShut).
                float by = 0.0;
                [unroll] for (int s = 0; s < 4; s++) by = max(by, LiesOpen(from + ((s & 1 ? a : -a) + (s & 2 ? b : -b)) * 0.6));
                if (by < 0.999 && LiesSince > 0.95) fresh = -1.0;
            }
            else
            {
                // Straight round it. Where all of what is not closed lets only half by it is a grating, and as good as a floor; a rail has open air beside it.
                float sum = LiesClear(here), all = here, some = 1.0, freest = here;
                [unroll] for (int k = 0; k < 4; k++)
                {
                    float by = LiesOpen(from + (k < 2 ? a : b) * (k & 1 ? 1.0 : -1.0));
                    sum += LiesClear(by);
                    all += by;
                    some += by > 0.0 ? 1.0 : 0.0;
                }
                [branch] if (here < 0.999)
                    [unroll] for (int f = 0; f < 4; f++)
                    {
                        float by = LiesOpen(from + (f < 2 ? a : b) * (f & 1 ? 2.0 : -2.0));
                        all += by;
                        some += by > 0.0 ? 1.0 : 0.0;
                        freest = max(freest, by);
                    }
                open = saturate(sum * 0.25 - 0.25) * smoothstep(0.62, 0.80, all / some);
                if (freest < 0.999 && open <= 0.0 && LiesSince > 0.95) fresh = -1.0;      // (well within a grating: closed off as under a floor)
                [loop] for (float r = side + 0.25; r * leans < 1.0 && r < 1.2 && t < 1.0; r += 0.25)
                    [unroll] for (int w8 = 0; w8 < 8; w8++)
                    {
                        float2 way = w8 & 4 ? float2(0.924, 0.383) : float2(0.383, 0.924);
                        way = way * float2(w8 & 1 ? 1.0 : -1.0, w8 & 2 ? 1.0 : -1.0) * r;
                        open = min(open, LiesClear(LiesOpen(from + s_east.xyz * way.x + s_north.xyz * way.y)) + r * leans);
                    }
            }

            open = lerp(1.0, open, LiesSince);
            covered = 1.0 - saturate(open * max(depth / LIES_HIDES, 1.0));
        }

        // What stood here until now, if anybody knows: this map, that of the frame of measure before, or roughly the coarser slice.
        uint had = how & 1u ? 0u : SnowStandsTo[to];
        [branch] if (how & 2u)
        {
            float2 before = l_was.xy + p.x * l_wasWays.xy + p.y * l_wasWays.zw;
            [branch] if (l_was.w > 0.5) { if (SnowOut(p, SNOW_LIES_CELLS, t) < 0.97) had = SnowStoodAt.Load(int4((int2)floor(before / t) & (SNOW_LIES_CELLS - 1), slice, 0)); }
            else if (slice < SNOW_LIES_SLICES - 1)
            {
                // (Of that only its holes: how far a cover reaches is better seen from here.)
                had = SnowStandsTo[int3((int2)floor(p / SNOW_LIES_CELL(slice + 1)) & (SNOW_LIES_CELLS - 1), slice + 1)];
                if (SnowStandsHow(had) != SNOW_STANDS_HOLE) had = 0u;
            }
        }
        uint was = SnowStandsHow(had);
        if (((how & 4u) && was == SNOW_STANDS_HOLE) || ((how & 8u) && was == SNOW_STANDS_COVERED)) was = 0u;

        // What covers a place clears it at once. When that is gone the place stays as it was left, and fills with what falls and blows in. (In metres without the dial, so that turning that changes nothing of what is kept.)
        float dial = max(l_much.x, 0.01), whole = depth / dial, stands = whole * open;
        if (was > SNOW_STANDS_OPEN) stands = min(stands, SnowStandsHigh(had) + piece.w);
        if (stands > whole - 0.004) stands = whole;
        stood = SnowStandsPut(stands, stands >= whole ? SNOW_STANDS_OPEN : open < 0.999 ? SNOW_STANDS_COVERED : SNOW_STANDS_HOLE);
        lies = float2(stands * dial, fresh);
    }
    else [branch] if (fallHead.x > 0.5 && table.y > 0.002)
    {
        // (Too little for a shape, and yet to be seen.)
        LiesSince = 0.0;
        covered = 1.0 - LiesOpen(SnowFromCamera(float3(p, high + 0.12)));
        covered *= LiesSince;
    }

    SnowStandsTo[to] = stood;
    SnowBareTo[to] = max(bare, covered);
    SnowLiesTo[to] = lies;
}
