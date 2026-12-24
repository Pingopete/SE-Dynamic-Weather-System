// 3D snow, the shape of its surface as the weather has left it (docs-research/refactor/snow-surface/BRIEF.md). Read by the drawing part where it makes the finished heights (Snow3dSheet.hlsl).
//
// The ground record remembers two things of the snow at a place (GroundRecord.Worked.cs): how far the wind has worked it and which way that went, and how far it has thawed. The depth part lays them out round
// the camera (SnowFaceAt, by Snow3dLies.hlsl), made more on crests and windward slopes and less in hollows, with smooth stretches between. All shapes here follow from these numbers and from how much snow
// lies; there is no list of kinds of weather:
//   little wind         soft and gently uneven, small hollows where it has settled
//   some                ripples across the wind and low drifts
//   much, for long      tongues along the wind, steep to windward and running out to lee (sastrugi), and longer drifts
//   thaw                all of that rounded away, and round dimples
// Nothing here goes by the camera or by the time: a place has the same shape however it is looked at. What is finer than a cell (`t`, metres) is left out.
//
// The lines between [both] and [end] are read by tools\snow-face-check.ps1 too, which turns them into C#: plain sums, no swizzles but .x .y .z .w, no out, every number with a point in it.
#include "SnowDeep.hlsli"
Texture2DArray<float4> SnowFaceAt : register(t14);      // xy = the way the wind went that worked it, times how far, 0 to 1; z = how far it has thawed, 0 to 1. As t2 is laid out. (depth)

// s_spare[2].x = the owner's dial, y = 1 while the map is there. (Without it, in the checks that make up their maps: as a wind that has blown for long.)
float4 SnowFace(float2 p)
{
    if (s_spare[2].y < 0.5) return float4(s_wind.xy * s_wind.z, 0.0, 0.0);
    [loop] for (int k = 0; k < SNOW_LIES_SLICES; k++)
    {
        float t = SNOW_LIES_CELL(k), out_ = SnowOut(p, SNOW_LIES_CELLS, t);
        if (out_ >= 1.0) continue;
        float4 face = SnowFaceAt.SampleLevel(SnowRound, float3(p / (SNOW_LIES_CELLS * t), k), 0);
        float next = saturate((out_ - 0.9) / 0.1);
        [branch] if (next > 0.0 && k + 1 < SNOW_LIES_SLICES)
            face = lerp(face, SnowFaceAt.SampleLevel(SnowRound, float3(p / (SNOW_LIES_CELLS * SNOW_LIES_CELL(k + 1)), k + 1), 0), next);
        return face;
    }
    return 0.0;
}

// [both]
// How much of a pattern so many metres across a square with cells of `t` can hold.
float FaceHolds(float across, float t) { return saturate(across / (t * 3.0) - 1.0); }

// What is laid on or taken off stays within the snow that is there: never more than 72 parts in 100 of it away, so that no ground looks out.
float FaceKept(float lies, float more)
{
    float down = 0.72 * max(lies, 0.0001), up = 0.90 * max(lies, 0.0001);
    return more < 0.0 ? down * (exp(more / down) - 1.0) : up * (1.0 - exp(-more / up));
}

// The shapes of one wind, metres. It comes from one of sixteen sides (`side`), so that a pattern never turns under one's eyes: where the wind has turned the next side's comes in, here sooner and there later.
float FaceBlown(float2 q, float side, float much, float deep, float t, float smooth, float fine)
{
    float a = side * 0.39269908;
    float2 wind = float2(cos(a), sin(a)), w = float2(dot(q, wind), dot(q, float2(-wind.y, wind.x))) + side * 37.0;
    float ripples = smoothstep(0.03, 0.30, much) * (1.0 - 0.55 * smoothstep(0.45, 0.90, much)), tongues = smoothstep(0.28, 0.85, much), drifts = smoothstep(0.02, 0.52, much);

    // Drifts: long tails down the wind with a sharper lee side; the harder it has blown the longer ones come to them.
    w.y += SnowLumps(w / 7.0) * 1.3;
    float b = SnowLumps(w / float2(11.0, 3.6) + 5.0), more = SnowLumps(w / float2(5.0, 1.7) + 17.0);
    float shape = (1.0 - sqrt(b * b + 0.01)) * (0.6 + 0.4 * SnowLumps(q / 21.0)) - 0.42 + 0.2 * more;
    float laid = min(deep * 1.05, 0.42) * shape * drifts * FaceHolds(1.7, t);
    laid += min(deep * 0.35, 0.16) * SnowLumps(w / float2(27.0, 8.0) + 41.0) * tongues;

    if (t < 0.12)
    {
        // Lines scoured along the wind, in some places; others are smooth.
        float cuts = smoothstep(-0.25, 0.45, smooth + 0.35 * more);
        float cut = SnowLumps(w / float2(1.5, 0.33) + 31.0);
        laid += min(deep * 0.12, 0.030) * (0.45 - sqrt(cut * cut + 0.006)) * cuts * drifts * fine * FaceHolds(0.33, t);
        // Tongues: every place has the height of one farther down the wind the higher that stands, which brings the tops forward against the wind: a steep face there, a long tail to lee.
        if (tongues > 0.0)
        {
            float first = SnowLumps(w / float2(2.6, 0.46) + 71.0), s = SnowLumps(float2(w.x + 0.62 * first, w.y) / float2(2.6, 0.46) + 71.0);
            laid += min(deep * 0.36, 0.125) * (smoothstep(-0.10, 0.62, s) - 0.30) * tongues * lerp(0.25, 1.0, cuts) * fine * FaceHolds(0.46, t);
        }
        // Ripples across the wind, a hand's breadth or two from one to the next.
        if (t < 0.05)
        {
            float r = SnowLumps(float2(w.x + 0.10 * more, w.y) / float2(0.27, 1.10) + 13.0);
            laid += min(deep * 0.07, 0.014) * (0.42 - sqrt(r * r + 0.012)) * ripples * lerp(0.15, 1.0, cuts) * fine * FaceHolds(0.17, t);
        }
    }
    return laid;
}

// All that the surface is higher or lower by than snow that lies even, metres. `deep`: what the weather has laid; `lies`: with what the drifts behind things have in it; `face`: SnowFace; `fine`: 0 to 1, how much of the finer shapes there.
float FaceShape(float2 q, float t, float deep, float lies, float4 face, float fine)
{
    float much = min(sqrt(face.x * face.x + face.y * face.y), 1.0), thaw = saturate(face.z);
    float smooth = SnowLumps(q / 3.7 + 3.0), some = SnowLumps(q / 8.3 + 1.1);
    // As it fell and settled: soft swells a pace or two wide, and small hollows here and there.
    float calm = 1.0 - 0.75 * smoothstep(0.15, 0.60, much), laid = 0.0;
    laid += min(deep * 0.16, 0.045) * (0.65 * SnowLumps(q / 3.1 + 8.8) * FaceHolds(3.1, t) + 0.45 * SnowLumps(q / 1.35 + 2.2) * FaceHolds(1.35, t)) * calm;
    if (t < 0.2)
        laid -= min(deep * 0.08, 0.018) * smoothstep(-0.35, 0.95, SnowLumps(q / 0.92 + 6.6)) * smoothstep(-0.25, 0.35, some) * calm * (1.0 - thaw) * FaceHolds(0.92, t);      // (wide and without a rim: with one they look like old footprints)

    if (much > 0.01)
    {
        // (Which of the sixteen sides, a fraction where two meet; the line between them goes in and out by some metres.)
        float at = atan2(face.y, face.x) * 2.5464791 + 16.0 + 0.8 * some, side = floor(at), next = smoothstep(0.36, 0.64, at - side), blown = 0.0;
        if (next < 1.0) blown += (1.0 - next) * FaceBlown(q, fmod(side, 16.0), much, deep, t, smooth, fine);
        if (next > 0.0) blown += next * FaceBlown(q, fmod(side + 1.0, 16.0), much, deep, t, smooth, fine);
        laid += blown;
    }

    // Thawed: round dimples a foot or so wide.
    if (thaw > 0.01 && t < 0.2)
    {
        float hollow = smoothstep(-0.35, 0.70, SnowLumps(q / 0.43 + 14.2) + 0.45 * SnowLumps(q / 1.10 + 3.9));
        laid += min(deep * 0.15, 0.030) * (0.38 - hollow) * thaw * lerp(0.45, 1.0, smoothstep(-0.3, 0.4, some)) * FaceHolds(0.43, t);
    }
    laid *= FACE_DIAL;

    // The grain, weaker and stronger by place; a thaw takes it.
    if (t < 0.02)
    {
        float grain = lerp(0.30, 1.0, smoothstep(-0.25, 0.45, smooth)) * (1.0 - 0.6 * thaw) * saturate(lies / 0.08);
        laid += (0.0022 + 0.0014 * much) * grain * SnowLumps(q / float2(0.083, 0.061)) * FaceHolds(0.05, t) + 0.0012 * grain * SnowLumps(q / 0.021) * FaceHolds(0.021, t);
    }
    return FaceKept(lies, laid);
}

// The game's picture of a crust is two metres wide, and laid out like tiles it is the one thing that is seen again and again on even snow. So a place takes it from somewhere else in the picture, and turned
// by quarters, by a number that goes up and down over some metres (FaceTile), and goes over into the next number's piece before the line between them.
// `n`: the number. Gives where in the picture, a turn (0 to 3) aside from it.
float FaceTile(float2 q) { return 5.0 * SnowLumps(q / 2.6 + 23.0) + 1.6 * SnowLumps(q / 1.2 + 5.0) + 16.0; }
float FaceTurn(float n) { return floor(frac(n * 0.3819660 + 0.13) * 4.0); }
float2 FaceTurned(float2 v, float turn) { return turn < 0.5 ? v : turn < 1.5 ? float2(-v.y, v.x) : turn < 2.5 ? -v : float2(v.y, -v.x); }
float2 FacePlace(float2 u, float n) { return FaceTurned(u, FaceTurn(n)) + float2(frac(n * 0.7548777), frac(n * 0.5698403)); }
float FaceNext(float n) { return smoothstep(0.25, 0.75, frac(n)); }
// [end]
