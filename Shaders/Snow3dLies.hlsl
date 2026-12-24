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
    float4 l_was;           // xy = where this frame's origin lies in the frame of measure before it, z = how far the layer on the planet's own snow has a border of its own (OwnRise; 0: thin, it goes by the ground alone), w = 1 if what stood there is handed over (SnowStoodAt)
    float4 l_wasWays;       // and its east and north, along the axes of that one
    float4 l_piece[64];     // the pieces of 16 by 16 cells to be made: xy = first cell, z = slice + 8 x how (1: this map does not know what stood there, 2: the frame before or the coarser slice may, 4: its holes are carved, and it is whole again without them, 8: what covered it was only guessed at), w = metres of new and blown snow since it was last made
};
Texture3D<float4> SnowTable : register(t7);         // x = metres of snow, y = how whole the paint is, z = how fresh it is
Texture2DArray<uint> SnowStoodAt : register(t9);    // what stood where by the frame of measure before
RWTexture2DArray<float2> SnowLiesTo : register(u0);
RWTexture2DArray<uint> SnowStandsTo : register(u1); // SNOW_STANDS_* (SnowDeep.hlsli)
Texture2D<float4> SnowWorked : register(t8);        // the table's places again: xy = the way the wind went that worked the snow, along the frame's own axes, times how far; z = how far it has thawed
RWTexture2DArray<float4> SnowFaceTo : register(u2); // SnowFaceAt (SnowFace.hlsli)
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
            // (Of a grid that stands upright, or nearly, the line runs along the parts of its cells. Right on the border between two of them it found neither the one nor the other, and a lone heap lay
            // under a sound roof: it goes straight then, and a little beside the border.)
            float3 cell = FallInCells(e, from);
            bool3 straight = abs(up) < 0.002;
            cell = straight ? (floor(cell * 4.0) + clamp(frac(cell * 4.0), 0.01, 0.99)) * 0.25 : cell;
            up = straight ? 0.0 : up;
            float shut = FallSolidOnLine(e, cell, up, 0.0, 1e5);
            open *= 1.0 - shut;
            if (shut > 0.0) LiesSince = max(LiesSince, fallStands[e].w);
        }
    }
    return open;
}
// (A post or a rail that lets half of it by takes little away.)
float LiesClear(float open) { return smoothstep(0.35, 0.65, open); }

// How much of its whole depth the layer on the planet's own snow has at a place, 0 to 1. The ground's snow comes in triangles a metre or two wide; this goes by how much of it there is up to four metres
// round about, which knows nothing of those and gives a narrow strip less. Its line wanders by two sizes of bumps, with tongues, thin patches and bare spots; from there it rises over half a metre here
// and three or four there, round at the foot and at the shoulder. It gives itself more way the deeper it is: by itself nowhere much over 35 degrees (scratch border.js worked that out).
#define OWN_ROUND 4.0                                       // metres (SnowDeepLies.OwnRound: what changes in the ground changes this so far round it)
#define OWN_LOOKS 24
float OwnBumps(float2 q, float t) { return 1.3 * SnowLumps(q / 6.0 + 11.3) + (t < 2.0 ? 0.9 * SnowLumps(q / 1.7 + 2.9) : 0.0); }
float OwnRise(float2 p, float2 q, float much, float t)
{
    float next, sum = 0.0;
    float2 way = 0.0;
    int k = s_have.x < 0.5 ? -1 : SnowGroundSlice(p, OWN_ROUND, next);
    if (k < 0) return 0.0;
    [loop] for (int n = 0; n < OWN_LOOKS; n++)
    {
        float out2 = (n + 0.5) / OWN_LOOKS;
        float2 to;
        sincos(n * 2.3999632, to.y, to.x);
        to *= sqrt(out2);
        float own = SnowMarkIn(p + to * OWN_ROUND, k).y * (1.0 - out2);
        sum += own;
        way += to * own;
    }
    float u = sum * (4.0 / OWN_LOOKS) - 1.0;
    if (u <= -0.99) return 0.0;
    if (u >= 0.99) return 1.0;
    // Metres within the line, and how fast that changes, along the pattern's axes.
    float u2 = u * u, within = OWN_ROUND * u * (0.59 + 0.41 * u2 * u2 * u2), bumps = OwnBumps(q, t), holds = (1.0 - u2 * u2) * min(1.0, 0.25 / much);
    way = (way.x * l_grain.xy + way.y * l_grain.zw) / max(length(way), 1e-4) + holds * (float2(OwnBumps(q + float2(0.1, 0.0), t), OwnBumps(q + float2(0.0, 0.1), t)) - bumps) / 0.1;
    float over = lerp(0.9, 3.4, smoothstep(-0.45, 0.45, SnowLumps(q / 11.0 + 5.1)));
    over = min(max(over, max(3.75 * much * length(way), 6.0 * much - 0.5)), 3.6);
    // (Cells wider than that way hold the mean of it.)
    return smoothstep(0.0, 1.0, (within + holds * bumps + 0.4 - 0.5 * over) / sqrt(over * over + 0.5 * t * t) + 0.5);
}

// What the weather has done to the surface at a place: more on a crest and on ground that rises before the wind, less in a hollow and to lee, where it lies smooth; and with quiet stretches between, until it has blown hard for long.
float4 LiesFace(float2 p, float2 q, float high, float t, float2 at)
{
    float4 face = SnowWorked.SampleLevel(SnowClamped, (at + 0.5) / LIES_ACROSS, 0);
    float much = length(face.xy);
    [branch] if (much > 0.004)
    {
        float2 way = face.xy / much * max(4.0, 2.0 * t), aside = float2(-way.y, way.x);
        float a, b, c, d, r = length(way), before = SnowGroundHigh(p - way, a), after = SnowGroundHigh(p + way, b), left = SnowGroundHigh(p + aside, c), right_ = SnowGroundHigh(p - aside, d);
        float open = min(min(a, b), min(c, d)) < 0.5 ? 1.0 : clamp(1.0 + (12.0 * (high - 0.25 * (before + after + left + right_)) + 1.6 * (high - before)) / r, 0.15, 1.5);
        float quiet = smoothstep(-0.50, 0.25, SnowLumps(q / 26.0 + 1.7) + 0.6 * SnowLumps(q / 9.5 + 4.2));
        face.xy *= open * lerp(lerp(0.15, 1.0, quiet), 1.0, smoothstep(0.55, 1.0, much));
        face.xy /= max(length(face.xy), 1.0);
    }
    return float4(face.xyz, 0.0);
}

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
        SnowFaceTo[to] = 0.0;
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

    // The planet's own snow is snow whatever the weather does: a settled layer of it, and what has fallen on top (a hand's breadth of that, and nothing of the old is seen).
    float2 q = p.x * l_grain.xy + p.y * l_grain.zw + l_high.zw;
    float own = 0.0;
    [branch] if (l_much.y > 0.0 && holds > 0.78)
    {
        own = l_was.z < 1.0 ? smoothstep(0.6, 1.0, SnowOwn(p)) * holds * smoothstep(0.78, 0.88, holds) : 0.0;
        [branch] if (l_was.z > 0.0) own = lerp(own, OwnRise(p, q, l_much.y, t) * smoothstep(0.78, 1.0, holds), l_was.z);
        own *= l_much.y;
    }
    fresh = own > 0.0 ? lerp(0.3, fresh, saturate(depth / min(own, 0.08))) : fresh;
    depth += own;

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

    SnowFaceTo[to] = lies.x > 0.0 ? LiesFace(p, q, high, t, at.xy) : 0.0;
    SnowStandsTo[to] = stood;
    SnowBareTo[to] = max(bare, covered);
    SnowLiesTo[to] = lies;
}
