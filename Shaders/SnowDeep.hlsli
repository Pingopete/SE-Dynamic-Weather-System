// What all parts of the 3D snow share (docs-research/refactor/snow3d/CONTRACT.md): the numbers of a frame, the maps they hand each other, and how those are read. Every other Snow3d*.hlsl includes this.
//
// A place is metres along the common frame's own axes: x east, y north, z straight up at the frame's origin, all from the origin (SnowFrame, SnowDeep.cs). The frame stands still in the world. A cell `i` of
// a map with cells of `t` metres is i * t to (i + 1) * t; it is kept at texel i & (cells - 1), so the maps wrap round and only what comes into reach has to be made anew.
cbuffer Snow3d : register(b0)
{
    row_major float4x4 s_clip;      // a place less the eye, to the game's own clip space (row vectors): mul(float4(p - s_eye.xyz, 1), s_clip)
    row_major float4x4 s_back;      // and back again: from clip space to a place less the eye
    float4 s_eye;                   // where the camera is; w = seconds since the frame before (0 while the game stands still)
    float4 s_right, s_above, s_ahead;   // the camera's own axes; w: how wide and how high the view is (tangents), and 1 while the picture is of the depth that is 0 far off (it always is, so far)
    float4 s_east, s_north, s_up;   // the frame's axes in the world; w: the eye's height over the ground under it, metres, or 1e6; 0; 0
    float4 s_screen;                // the picture: wide, high, 1 / wide, 1 / high
    float4 s_have;                  // 1 where a part gives its map in this frame: ground, depth, drifts, prints
    float4 s_dials;                 // the owner's own, 1 = natural: footprints, drifts, light through snow, distance (the depth's is in SnowLies already)
    float4 s_fade;                  // x = how far the sheet has come up, 0 to 1 (the drawing goes by it, the maps do not); y = the most snow there is about, metres; z = seconds the snow has run, to 1000 and round; w = free
    float4 s_sun;                   // the way to the sun; w = how sharp its shadows are                                                        (drawing)
    float4 s_sunLight;              // what it gives a white face square to it; w = how strong the light through the snow is, the dial in it    (drawing)
    float4 s_look;                  // colour and gloss of lying snow, as the painted snow has them                                             (drawing)
    float4 s_ends;                  // from where to where the sheet goes down into the painted snow, metres; z = quads along a patch; w = how far the first size of patch reaches   (drawing)
    float4 s_wind;                  // xy = where the wind goes, z = how strongly it shapes the snow, 0 to 1; w = free                           (prints and drifts)
    float4 s_ground[5];             // the squares of the ground, finest first: xy = first cell, z = metres to a cell, w = 1 if it is there                                (ground)
    // (depth, s_spare[2]: x = the dial of the shapes of the surface, y = 1 while their map is there: SnowFace.hlsli)
    float4 s_spare[4];              // one for each part: ground, drawing, depth, carving (SnowCarved.hlsli)
};

SamplerState SnowRound : register(s0);          // linear, wraps
SamplerState SnowClamped : register(s1);        // linear, does not

// ---- the maps, one maker each -----------------------------------------------------------------
Texture2DArray<float> SnowGroundAt : register(t0);      // ground: how high the ground the game draws stands, metres. R32_FLOAT
Texture2DArray<float2> SnowMarkAt : register(t1);       // ground: x = 1 where that is known, y = how much of it is the planet's own snow. R8G8_UNORM
Texture2DArray<float2> SnowLiesAt : register(t2);       // depth: x = how much snow lies, metres, with shelter, slope, the planet's own snow and the depth dial in it; y = how fresh, 1 powder, 0 settled hard. R16G16_FLOAT
Texture2D<float2> SnowDriftAt : register(t3);           // drifts: x = metres laid on top of that, y = times what lies there (drift dial in it; 0 and 1: nothing). R16G16_FLOAT
Texture2D<uint> SnowBinsAt : register(t4);              // prints: for each half metre, first print << 8 | how many. R32_UINT
struct SnowPrint { float4 where_, how; };               // xy = its middle, zw = the way it points times half its length; how: x = half its width, y = how deep it was pressed, metres, z = kind (0 foot, 1 wheel, 2 pad), w = how sharp still, 1 to 0
StructuredBuffer<SnowPrint> SnowPrintList : register(t5);
Texture2DArray<float> SnowTopAt : register(t6);         // drawing: how high the snow stands, the finished thing. R32_FLOAT

#define SNOW_GROUND_CELLS 512.0
#define SNOW_GROUND_SLICES 5                                // 5 cm for 25.6 m, twice as much in each next one, the last 80 cm for 410 m; where each lies: s_ground
#define SNOW_SURE_OVER 1.2                                  // metres over which the snow runs out before ground that is not known
#define SNOW_LIES_CELLS 256
#define SNOW_LIES_SLICES 3
#define SNOW_LIES_CELL(k) (0.25 * exp2(2.0 * (k)))          // 25 cm for 64 m, 1 m for 256 m, 4 m for 1024 m
#define SNOW_DRIFT_CELLS 512
#define SNOW_DRIFT_CELL 0.125                               // 64 m
#define SNOW_BINS 256
#define SNOW_BIN 0.5                                        // 128 m
#define SNOW_FINEST 0.005
#define SNOW_TOP_CELLS 1024
#define SNOW_TOP_SLICES 8                                   // 5 mm for 5 m ... 64 cm for 655 m
#define SNOW_REACH 0.46                                     // of a map's width, how far from the eye it may be asked (each way): its maker keeps that much filled in

// Off by how much of a slice of so many cells of `t` a place is from the eye, 0 to 1 at the end of its reach.
float SnowOut(float2 p, float cells, float t)
{
    float2 d = abs(p - s_eye.xy) / (cells * t * SNOW_REACH);
    return max(d.x, d.y);
}

// Which slice of the ground has a place `rim` metres inside its edge, the finest first; -1: none. `next`: how far it is on its way into the next one, 0 to 1, over the last tenth.
int SnowGroundSlice(float2 p, float rim, out float next)
{
    next = 0.0;
    [loop] for (int k = 0; k < SNOW_GROUND_SLICES; k++)
    {
        float4 square = s_ground[k];
        if (square.w < 0.5) continue;
        float2 in_ = min(p - square.xy * square.z, (square.xy + SNOW_GROUND_CELLS) * square.z - p);     // metres inside
        float least = min(in_.x, in_.y) - rim - square.z;
        if (least <= 0.0) continue;
        next = 1.0 - saturate(least / (0.05 * SNOW_GROUND_CELLS * square.z));
        return k;
    }
    return -1;
}
float SnowGroundIn(float2 p, int k) { return SnowGroundAt.SampleLevel(SnowRound, float3(p / (SNOW_GROUND_CELLS * s_ground[k].z), k), 0); }
// (Cells that are not known hold 0 in both maps: so the height by the mark is the mean of those that are known. Without that a place a hundredth of the way into such a cell leaned to the frame's own nought.)
float SnowGroundBy(float2 p, int k, float mark) { return SnowGroundIn(p, k) / max(mark, 0.5); }
float2 SnowMarkIn(float2 p, int k) { return SnowMarkAt.SampleLevel(SnowRound, float3(p / (SNOW_GROUND_CELLS * s_ground[k].z), k), 0); }

// How high the ground stands. `known`: 1 only where all four cells round the place are known; else do not go by it.
float SnowGroundHigh(float2 p, out float known)
{
    known = 0.0;
    float next;
    int k = s_have.x < 0.5 ? -1 : SnowGroundSlice(p, 0.0, next);
    if (k < 0) return 0.0;
    float mark = SnowMarkIn(p, k).x, high = SnowGroundBy(p, k, mark);
    known = mark > 0.99 ? 1.0 : 0.0;
    // (Into the next coarser one before it ends, or the sheet would have a step there.)
    [branch] if (next > 0.0 && k + 1 < SNOW_GROUND_SLICES && s_ground[k + 1].w > 0.5)
    {
        mark = SnowMarkIn(p, k + 1).x;
        if (mark > 0.99) high = lerp(high, SnowGroundBy(p, k + 1, mark), next);
    }
    return high;
}

// The same with `sure`, 0 to 1: what the snow is to be made less by near ground that is not known, and near the end of the last square.
float SnowGround(float2 p, out float sure)
{
    float high = SnowGroundHigh(p, sure), next;
    [branch] if (sure > 0.5)
    {
        int k = SnowGroundSlice(p, SNOW_SURE_OVER, next);
        if (k < 0) sure = 0.0;
        else
        {
            float least = 1.0;
            [unroll] for (int n = 1; n < 3; n++)
            {
                float away = SNOW_SURE_OVER * n * 0.5;
                float4 there = float4(SnowMarkIn(p + float2(away, 0), k).x, SnowMarkIn(p - float2(away, 0), k).x, SnowMarkIn(p + float2(0, away), k).x, SnowMarkIn(p - float2(0, away), k).x);
                least -= 0.125 * dot(1.0 - there, 1.0);
            }
            sure = saturate(least * 2.0 - 1.0) * (k + 1 == SNOW_GROUND_SLICES || s_ground[k + 1].w < 0.5 ? 1.0 - next : 1.0);
        }
    }
    return high;
}

// The mean of the ground up to 90 cm round about (the game's ground is flat pieces about a metre wide: thinly covered, their edges would show in low light), by square `k`; `own` is how high it stands at the place itself.
// By twos that lie opposite, and only where both are known: a place that is not known holds no height, and one such cell among eight looks once stood as four spikes in the snow round it.
float SnowGroundPair(float2 p, float2 to, int k, float own)
{
    float a = SnowMarkIn(p + to, k).x, b = SnowMarkIn(p - to, k).x;
    return min(a, b) > 0.99 ? SnowGroundBy(p + to, k, a) + SnowGroundBy(p - to, k, b) : 2.0 * own;
}
float SnowGroundRound(float2 p, int k, float own)
{
    return 0.14 * (SnowGroundPair(p, float2(0.42, 0.16), k, own) + SnowGroundPair(p, float2(-0.16, 0.42), k, own)) + 0.11 * (SnowGroundPair(p, float2(0.52, 0.73), k, own) + SnowGroundPair(p, float2(-0.73, 0.52), k, own));
}
// What so much snow really lies on: it evens out the ground's own edges as far as there is snow to fill them; never so low that the ground would look out, and no edge where that begins. And whatever the maps
// say, never higher over the ground than as much again as lies there, and 20 cm: this is what no fault in them can get past.
float SnowBedUnder(float ground, float even, float lies)
{
    float least = ground - 0.65 * lies, over = even - least;
    return min(lerp(ground, least + 0.5 * (over + sqrt(over * over + 0.16 * lies * lies)), saturate(lies / 0.045)), ground + lies + 0.2);
}

// How much of the ground there is the planet's own snow, 0 to 1.
float SnowOwn(float2 p)
{
    float next;
    int k = s_have.x < 0.5 ? -1 : SnowGroundSlice(p, 0.0, next);
    return k < 0 ? 0.0 : SnowMarkIn(p, k).y;
}

// What lies there: x = metres of snow, y = how fresh it is.
float2 SnowLies(float2 p)
{
    if (s_have.y < 0.5) return float2(0.0, 0.0);
    float2 lies = 0.0;
    [loop] for (int k = 0; k < SNOW_LIES_SLICES; k++)
    {
        float t = SNOW_LIES_CELL(k), out_ = SnowOut(p, SNOW_LIES_CELLS, t);
        if (out_ >= 1.0) continue;
        lies = SnowLiesAt.SampleLevel(SnowRound, float3(p / (SNOW_LIES_CELLS * t), k), 0);
        float next = saturate((out_ - 0.9) / 0.1);
        [branch] if (next > 0.0 && k + 1 < SNOW_LIES_SLICES)
            lies = lerp(lies, SnowLiesAt.SampleLevel(SnowRound, float3(p / (SNOW_LIES_CELLS * SNOW_LIES_CELL(k + 1)), k + 1), 0), next);
        break;
    }
    lies.y = max(lies.y, 0.0);
    return lies;
}

// How far a place is closed off by what stands on or over it, a hand's breadth or more in from its edge: there lies nothing, and no drift reaches in. (The depth's map says it by a freshness of -1.)
float SnowShut(float2 p)
{
    return s_have.y < 0.5 || SnowOut(p, SNOW_LIES_CELLS, SNOW_LIES_CELL(0)) >= 0.97 ? 0.0 : saturate(-1.6 * SnowLiesAt.SampleLevel(SnowRound, float3(p / (SNOW_LIES_CELLS * SNOW_LIES_CELL(0)), 0), 0).y);
}

// What wind and what stands about lay on top of it (x, metres) and take from it (y, times). Past its reach: nothing.
float2 SnowDrift(float2 p)
{
    if (s_have.z < 0.5) return float2(0.0, 1.0);
    float out_ = SnowOut(p, SNOW_DRIFT_CELLS, SNOW_DRIFT_CELL);
    if (out_ >= 1.0) return float2(0.0, 1.0);
    // (A curve through sixteen cells by four looks between them: its cells are far wider than the sheet's, and straight lines between them would be seen as facets.)
    float2 at = p / SNOW_DRIFT_CELL, i = floor(at - 0.5) + 0.5, f = at - i, g = 1.0 - f;
    float2 w0 = g * g * g / 6.0, w1 = (4.0 - 6.0 * f * f + 3.0 * f * f * f) / 6.0, w3 = f * f * f / 6.0, a = w0 + w1, b = 1.0 - a;
    float2 lo = (i - 1.0 + w1 / a) / SNOW_DRIFT_CELLS, hi = (i + 1.0 + w3 / b) / SNOW_DRIFT_CELLS;
    float2 laid = (SnowDriftAt.SampleLevel(SnowRound, lo, 0) * a.x + SnowDriftAt.SampleLevel(SnowRound, float2(hi.x, lo.y), 0) * b.x) * a.y
        + (SnowDriftAt.SampleLevel(SnowRound, float2(lo.x, hi.y), 0) * a.x + SnowDriftAt.SampleLevel(SnowRound, hi, 0) * b.x) * b.y;
    return lerp(float2(0.0, 1.0), laid, saturate((1.0 - out_) / 0.1) * (1.0 - SnowShut(p)));
}

// The finished height of the snow, in the slice asked for (a whole number: with a fraction it looks in the wrong place).
float SnowTopIn(float2 p, float slice)
{
    return SnowTopAt.SampleLevel(SnowRound, float3(p / (SNOW_TOP_CELLS * SNOW_FINEST * exp2(slice)), slice), 0);
}

// What the depth remembers of each of its cells (SnowDeepLies.StandsView, R32_UINT, laid out as t2 is): how much stands there without the dial, metres, and how. For whoever binds it: the carving.
#define SNOW_STANDS_OPEN 1u         // open to the sky: as much as the weather has laid
#define SNOW_STANDS_COVERED 2u      // under cover, wholly or in part
#define SNOW_STANDS_HOLE 3u         // what covered it is gone: so much was left, and it fills with new and blown snow only
#define SNOW_STANDS_MOST 4.0        // metres
uint SnowStandsPut(float metres, uint how) { return (uint)(saturate(metres / SNOW_STANDS_MOST) * 16777215.0 + 0.5) | how << 24; }
float SnowStandsHigh(uint v) { return (v & 0xFFFFFFu) * (SNOW_STANDS_MOST / 16777215.0); }
uint SnowStandsHow(uint v) { return v >> 24; }

// ---- small things ------------------------------------------------------------------------------
// Bumps, about -1 to 1, a unit apart; the same at the same place for ever.
float SnowLumps(float2 p)
{
    float2 i = floor(p), f = p - i, s = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    uint2 u = (uint2)((int2)i + 1000000);
    uint4 h = (uint4(u.x, u.x + 1u, u.x, u.x + 1u) * 73856093u) ^ (uint4(u.y, u.y, u.y + 1u, u.y + 1u) * 19349663u);
    h ^= h >> 13; h *= 0x5bd1e995u; h ^= h >> 15;
    float4 a, b;
    sincos((h & 0xFFFFFFu) / 16777215.0 * 6.2831853, a, b);
    float4 v = a * (f.x - float4(0, 1, 0, 1)) + b * (f.y - float4(0, 0, 1, 1));
    return 1.5 * lerp(lerp(v.x, v.y, s.x), lerp(v.z, v.w, s.x), s.y);
}

// Between the frame and the world: a way, and a place as metres from the camera along the world's axes (what FallShadow.hlsl, Gusts.hlsli and the overlay ask by).
float3 SnowWorldWay(float3 v) { return v.x * s_east.xyz + v.y * s_north.xyz + v.z * s_up.xyz; }
float3 SnowFromCamera(float3 p) { return SnowWorldWay(p - s_eye.xyz); }
float3 SnowFrameWay(float3 v) { return float3(dot(v, s_east.xyz), dot(v, s_north.xyz), dot(v, s_up.xyz)); }

// ---- how high the snow stands, for everything else that goes by a height ------------------------
// The one answer for all effects that have to follow the snow (docs-research/refactor/snow3d/EFFECTS.md): in the frame's own shaders by SnowStands below, in all others by the picture that
// Snow3dStands.hlsl makes of it (SnowStands.hlsli reads it), on the processor by SnowDeepStands.Over. It has the sheet's own fading in it: `share` is 1 where the sheet stands as high as the snow
// lies, and goes to 0 as the sheet goes down into the painted snow with distance, near ground that is not known, and while it comes or goes. Whoever asks goes by its own height for the rest.
#ifdef SNOW_TOP_READ
// How far off a place counts as (Far and EndAt of Snow3dSheet.hlsl, line for line).
float SnowOff(float2 p) { float2 d = p - s_eye.xy; return sqrt(dot(d, d) + max(s_east.w, 0.3) * max(s_east.w, 0.3)); }
float SnowUp(float2 p) { return 1.0 - max(smoothstep(s_ends.x, s_ends.y, SnowOff(p)), 1.0 - s_fade.x); }
// The finest square that is sure to be filled in there, no finer than `least`.
float SnowTopSlice(float2 p, float least)
{
    float2 d = abs(p - s_eye.xy);
    return min(max(floor(log2(max(max(d.x, d.y) / s_ends.w, 0.5))) + 1.0, max(least, ceil(s_spare[1].x))), SNOW_TOP_SLICES - 1.0);
}
float SnowTopHere(float2 p, float least) { return SnowTopIn(p, SnowTopSlice(p, least)); }
float SnowStands(float2 p, float least, out float share)
{
    share = SnowUp(p);
    [branch] if (share > 0.0)
    {
        float sure;
        SnowGround(p, sure);
        share *= sure;
    }
    return SnowTopHere(p, least);
}
#endif
