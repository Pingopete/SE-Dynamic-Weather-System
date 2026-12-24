// 3D snow, the carved map: how it is read. Made by Snow3dCarve.hlsl (SnowDeepCarve.Map.cs); read by SnowPressed.hlsli, and so by the drawing where it makes the finished heights. Owner: CARVING.
//
// t13, R16G16_FLOAT (written through a view of R32_UINT, f32tof16: so it can be read and written in place), 1024 x 1024 x 4, wraps like every map (cell i at texel i & 1023) and reaches SNOW_REACH of its width from the eye:
//   x = how much snow may lie there at the most, metres OVER THE GROUND (t0), with its leaning walls in it already; SNOW_CARVED_NONE: nothing has been there
//   y = what is heaped there on top of what lies, metres (never higher than x lets it)
// Over the ground, not over the frame: so it keeps when the frame of measure is laid anew, and when the ground's heights get finer.
Texture2DArray<float2> SnowCarvedAt : register(t13);
#define SNOW_CARVED_CELLS 1024
#define SNOW_CARVED_SLICES 4
#define SNOW_CARVED_CELL(k) (0.04 * exp2(k))                // 4 cm for 41 m, 8 cm for 82 m, 16 cm for 164 m, 32 cm for 328 m
#define SNOW_CARVED_NONE 8.0
// s_spare[3]: x = 1 if the carved map is there; y = 1 if people's bodies are carved

// How far a body has taken over from the prints of its boots, by how much snow lies there: 0 up to 30 cm, 1 from 60 cm on.
float SnowWades(float lies) { return s_spare[3].y * smoothstep(0.30, 0.60, lies); }

// The map at a place, for cells `t` wide: from the slice whose cells are as wide or wider, one that reaches so far.
float2 SnowCarvedLook(float2 p, float t)
{
    [loop] for (int k = clamp((int)ceil(log2(t / SNOW_CARVED_CELL(0)) - 0.01), 0, SNOW_CARVED_SLICES - 1); k < SNOW_CARVED_SLICES; k++)
    {
        float out_ = SnowOut(p, SNOW_CARVED_CELLS, SNOW_CARVED_CELL(k));
        if (out_ >= 1.0) continue;
        float2 had = SnowCarvedAt.SampleLevel(SnowRound, float3(p / (SNOW_CARVED_CELLS * SNOW_CARVED_CELL(k)), k), 0);
        float next = saturate((out_ - 0.95) / 0.05);
        [branch] if (next > 0.0 && k + 1 < SNOW_CARVED_SLICES)
            had = lerp(had, SnowCarvedAt.SampleLevel(SnowRound, float3(p / (SNOW_CARVED_CELLS * SNOW_CARVED_CELL(k + 1)), k + 1), 0), next);
        return had;
    }
    return float2(SNOW_CARVED_NONE, 0.0);
}

// The same for cells far finer than the map's, through sixteen of its cells: straight lines between them would show as steps along a wall that goes across them.
float2 SnowCarvedEven(float2 p, float t)
{
    float2 at = p / SNOW_CARVED_CELL(0), i = floor(at - 0.5) + 0.5, f = at - i, g = 1.0 - f;
    float2 w0 = g * g * g / 6.0, w1 = (4.0 - 6.0 * f * f + 3.0 * f * f * f) / 6.0, w3 = f * f * f / 6.0, w2 = 1.0 - w0 - w1 - w3;
    float2 lo = (i - 1.0 + w1 / (w0 + w1)) * SNOW_CARVED_CELL(0), hi = (i + 1.0 + w3 / (w2 + w3)) * SNOW_CARVED_CELL(0), a = w0 + w1, b = w2 + w3;
    return (SnowCarvedLook(lo, t) * a.x + SnowCarvedLook(float2(hi.x, lo.y), t) * b.x) * a.y + (SnowCarvedLook(float2(lo.x, hi.y), t) * a.x + SnowCarvedLook(hi, t) * b.x) * b.y;
}

// What stands there of it, by what is heaped and what may lie. (The dial of the footprints: at half of it things press half as deep. The lip where a wall comes out of the snow is worn round, over eight centimetres of height.)
float SnowCarvedStands(float2 had, float lies)
{
    float up = had.y * s_dials.x, left = lerp(0.0, had.x - lies, min(s_dials.x, 1.0)), lip = min(0.08, 0.4 * lies), near_ = max(lip - abs(up - left), 0.0);
    return min(up, left) - 0.25 * near_ * near_ / lip;
}

// How much higher or lower the snow stands for it, metres, where `lies` lies without it.
float SnowCarved(float2 p, float t, float lies)
{
    if (s_spare[3].x < 0.5 || lies < 0.004) return 0.0;
    float2 had = SnowCarvedLook(p, t);
    [branch] if (had.x > (t < 0.03 ? lies + had.y : SNOW_CARVED_NONE - 1.0) && had.y < 0.001) return 0.0;
    // (It crumbles: no edge is a clean line, no bank smooth, as with the prints. Its cells are far wider than that. At the bottom only downwards: snow must never lie on what goes through it.)
    [branch] if (t < 0.03)
    {
        float fine = saturate(0.016 / t - 1.0), some = saturate(0.045 / t - 1.0);
        float2 q = p + some * float2(0.005 * SnowLumps(p / 0.13 + 2.0) + 0.002 * fine * SnowLumps(p / 0.025), 0.005 * SnowLumps(p / 0.13 + 11.0) + 0.002 * fine * SnowLumps(p / 0.025 + 7.0));
        had = SnowCarvedEven(q, t);
        float clods = 0.55 * SnowLumps(p / 0.085 + 3.0) + 0.4 * SnowLumps(p / 0.04 + 5.0) + 0.3 * fine * SnowLumps(p / 0.02 + 8.0);
        had.y = max(had.y * (1.0 + 0.2 * some * clods) + 0.022 * some * clods * saturate(had.y / 0.06), 0.0);
        had.x -= some * min(0.18 * had.x, 0.012) * saturate(0.5 + clods);
    }
    // (A cell as wide as a wall is thick holds the mean of what stands in it and half way into the next: or a wall that runs aslant goes in steps of whole cells, and from low down each is metres long.)
    else
        return 0.25 * (SnowCarvedStands(SnowCarvedLook(p + t * float2(0.5, 0.5), t), lies) + SnowCarvedStands(SnowCarvedLook(p + t * float2(-0.5, 0.5), t), lies)
            + SnowCarvedStands(SnowCarvedLook(p + t * float2(0.5, -0.5), t), lies) + SnowCarvedStands(SnowCarvedLook(p - t * 0.5, t), lies));
    return SnowCarvedStands(had, lies);
}
