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
    float4 s_spare[4];              // one for each part: ground, drawing, depth, prints and drifts
};

SamplerState SnowRound : register(s0);          // linear, wraps
SamplerState SnowClamped : register(s1);        // linear, does not

// ---- the maps, one maker each -----------------------------------------------------------------
Texture2DArray<float> SnowGroundAt : register(t0);      // ground: how high the ground the game draws stands, metres; SNOW_UNKNOWN where nothing is known. R32_FLOAT
Texture2DArray<float> SnowSureAt : register(t1);        // ground: 0 where it is not known, 1 from about a metre and a half inside of what is. A quarter as many cells of four times the size. R8_UNORM
Texture2DArray<float2> SnowLiesAt : register(t2);       // depth: x = how much snow lies, metres, with shelter, slope, the planet's own snow and the depth dial in it; y = how fresh, 1 powder, 0 settled hard. R16G16_FLOAT
Texture2D<float2> SnowDriftAt : register(t3);           // drifts: x = metres laid on top of that, y = times what lies there (drift dial in it; 0 and 1: nothing). R16G16_FLOAT
Texture2D<uint> SnowBinsAt : register(t4);              // prints: for each half metre, first print << 8 | how many. R32_UINT
struct SnowPrint { float4 where_, how; };               // xy = its middle, zw = the way it points times half its length; how: x = half its width, y = how deep it was pressed, metres, z = kind (0 foot, 1 wheel, 2 pad), w = how sharp still, 1 to 0
StructuredBuffer<SnowPrint> SnowPrintList : register(t5);
Texture2DArray<float> SnowTopAt : register(t6);         // drawing: how high the snow stands, the finished thing. R32_FLOAT

#define SNOW_UNKNOWN -100000.0
#define SNOW_GROUND_CELLS 1024
#define SNOW_GROUND_SLICES 3
#define SNOW_GROUND_CELL(k) (0.03125 * exp2(2.0 * (k)))     // 3.1 cm for 32 m, 12.5 cm for 128 m, 50 cm for 512 m
#define SNOW_LIES_CELLS 256
#define SNOW_LIES_SLICES 3
#define SNOW_LIES_CELL(k) (0.25 * exp2(2.0 * (k)))          // 25 cm for 64 m, 1 m for 256 m, 4 m for 1024 m
#define SNOW_DRIFT_CELLS 512
#define SNOW_DRIFT_CELL 0.125                               // 64 m
#define SNOW_BINS 128
#define SNOW_BIN 0.5                                        // 64 m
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

// The ground in one slice, between its four cells. `known` = 0 where any of them is not known (the height is then that of the highest that is, or unknown).
float SnowGroundIn(float2 p, int k, out float known)
{
    float t = SNOW_GROUND_CELL(k);
    float2 at = p / t - 0.5, i = floor(at), f = at - i;
    int2 c = (int2)i;
    float4 h;
    h.x = SnowGroundAt.Load(int4(c & (SNOW_GROUND_CELLS - 1), k, 0));
    h.y = SnowGroundAt.Load(int4((c + int2(1, 0)) & (SNOW_GROUND_CELLS - 1), k, 0));
    h.z = SnowGroundAt.Load(int4((c + int2(0, 1)) & (SNOW_GROUND_CELLS - 1), k, 0));
    h.w = SnowGroundAt.Load(int4((c + int2(1, 1)) & (SNOW_GROUND_CELLS - 1), k, 0));
    known = all(h > SNOW_UNKNOWN * 0.5) ? 1.0 : 0.0;
    return known > 0.5 ? lerp(lerp(h.x, h.y, f.x), lerp(h.z, h.w, f.x), f.y) : max(max(h.x, h.y), max(h.z, h.w));
}

// How high the ground stands. `sure`: 0 to 1, what the snow is to be made less by near where nothing is known; 0 there itself.
float SnowGround(float2 p, out float sure)
{
    sure = 0.0;
    float high = SNOW_UNKNOWN;
    if (s_have.x < 0.5) return high;
    [loop] for (int k = 0; k < SNOW_GROUND_SLICES; k++)
    {
        float out_ = SnowOut(p, SNOW_GROUND_CELLS, SNOW_GROUND_CELL(k));
        if (out_ >= 1.0) continue;
        float known;
        high = SnowGroundIn(p, k, known);
        sure = known * SnowSureAt.SampleLevel(SnowRound, float3(p / (SNOW_GROUND_CELLS * SNOW_GROUND_CELL(k)), k), 0);
        // (Into the next coarser one over the last tenth, or the sheet would have a step where the two begin and end.)
        float next = saturate((out_ - 0.9) / 0.1);
        [branch] if (next > 0.0 && k + 1 < SNOW_GROUND_SLICES && known > 0.5)
        {
            float known2, high2 = SnowGroundIn(p, k + 1, known2);
            if (known2 > 0.5) high = lerp(high, high2, next);
        }
        if (k + 1 == SNOW_GROUND_SLICES) sure *= saturate((1.0 - out_) / 0.1);
        break;
    }
    return high;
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
    return lies;
}

// What wind and what stands about lay on top of it (x, metres) and take from it (y, times). Past its reach: nothing.
float2 SnowDrift(float2 p)
{
    if (s_have.z < 0.5) return float2(0.0, 1.0);
    float out_ = SnowOut(p, SNOW_DRIFT_CELLS, SNOW_DRIFT_CELL);
    if (out_ >= 1.0) return float2(0.0, 1.0);
    return lerp(float2(0.0, 1.0), SnowDriftAt.SampleLevel(SnowRound, p / (SNOW_DRIFT_CELLS * SNOW_DRIFT_CELL), 0), saturate((1.0 - out_) / 0.1));
}

// The finished height of the snow, in the slice asked for (a fraction: between two).
float SnowTopIn(float2 p, float slice)
{
    return SnowTopAt.SampleLevel(SnowRound, float3(p / (SNOW_TOP_CELLS * SNOW_FINEST * exp2(slice)), slice), 0);
}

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
