// 3D snow, the sheet itself (SnowDeepDraw.cs). Owner: the drawing part. Taken over from the trial (SnowDeep.hlsl, tools\snow-deep-check.ps1) and put on the maps and numbers of the contract (SnowDeep.hlsli).
//   CSSnowTop   how high the snow stands: eight squares of 1024 heights round the camera, 5 mm apart in the first and twice as far in each next one. The squares stand still in the world and
//               wrap round, so only the strips that come into sight, and what somebody has touched (SnowDeep.Touched), have to be worked out.
//   VSSheet     the sheet: patches of a grid, finer near by, each size melting into the next before it ends (after Strugar's CDLOD), so that there are no steps and no gaps.
//   PSSheet     its surface, straight into the game's three pictures of surfaces.
//   PSNear      the same where something has pressed or carved it near by: each pixel is moved along its line of sight on to the heights themselves, and says how far off that is.
//   PSShade     its own shadow, and how much snow the light has to come through: for one pixel in four, into a picture of half the size.
//   PSLay       that shadow, spread to every pixel by its depth, multiplied into the picture of where the sun (or the moon) reaches.
//   PSThrough   the light through the snow, spread likewise, added to what is lit.
// The one spare row: s_spare[1].x = the finest slice of the heights that is filled in (a fraction while a finer one comes in), yz = SnowFrame.Shift: the shapes in the open and the crust go by places so shifted, and lie as they lay when the frame of measure is laid anew.
#include "SnowDeep.hlsli"
#include "SnowPressed.hlsli"
cbuffer Part : register(b1) { int4 part; int4 span_; };    // xy = first cell, z = slice; span_.xy: how many cells
StructuredBuffer<float4> Patches : register(t7);
Texture2D<float> DepthAt : register(t8);
Texture2D<float> ReachAt : register(t10);       // where the light reaches, as the game's shadow maps and the clouds have it
Texture2D<float4> ShadeAt : register(t11);
Texture2D<float4> SnowNormal : register(t12);   // (the game's own picture of snow, only read: its crust, too fine for the heights)

// How much of a pattern so many metres across a square with cells of `t` can hold.
float Holds(float across, float t) { return saturate(across / (t * 3.0) - 1.0); }

// (A map's cells show as flat facets with edges between them once light falls low over the snow. A cubic through sixteen of them has none: four looks between texels.)
float4 Even(float2 at, out float2 lo, out float2 hi)
{
    float2 i = floor(at - 0.5) + 0.5, f = at - i, g = 1.0 - f;
    float2 w0 = g * g * g / 6.0, w1 = (4.0 - 6.0 * f * f + 3.0 * f * f * f) / 6.0, w3 = f * f * f / 6.0, w2 = 1.0 - w0 - w1 - w3;
    lo = i - 1.0 + w1 / (w0 + w1);
    hi = i + 1.0 + w3 / (w2 + w3);
    return float4(w0 + w1, w2 + w3);
}
float LiesEven(float2 p)
{
    [branch] if (s_have.y < 0.5 || SnowOut(p, SNOW_LIES_CELLS, SNOW_LIES_CELL(0)) > 0.88) return SnowLies(p).x;
    float2 lo, hi;
    float4 w = Even(p / SNOW_LIES_CELL(0), lo, hi);
    lo /= SNOW_LIES_CELLS; hi /= SNOW_LIES_CELLS;
    return (SnowLiesAt.SampleLevel(SnowRound, float3(lo.x, lo.y, 0), 0).x * w.x + SnowLiesAt.SampleLevel(SnowRound, float3(hi.x, lo.y, 0), 0).x * w.z) * w.y
        + (SnowLiesAt.SampleLevel(SnowRound, float3(lo.x, hi.y, 0), 0).x * w.x + SnowLiesAt.SampleLevel(SnowRound, float3(hi.x, hi.y, 0), 0).x * w.z) * w.w;
}

#define NONE -20000.0       // no ground is known there

float Snow(float2 p, float t)
{
    float2 drift = SnowDrift(p);      // (a cubic by itself)
    float deep = LiesEven(p);
    if (deep + drift.x < 0.0005) return 0.0;
    float2 wind = dot(s_wind.xy, s_wind.xy) > 0.5 ? s_wind.xy : float2(1, 0), q = p + s_spare[1].yz, w = float2(dot(q, wind), dot(q, float2(-wind.y, wind.x)));
    float blows = s_wind.z;
    // What fell, less where the wind has it away, and what it has carried up behind and before things (which knows by itself how much there is to carry).
    float lies = deep * drift.y + drift.x;
    float open = lies;

    // Drifts in the open: long tails down the wind with a sharper lee side.
    w.y += SnowLumps(w / 7.0) * 1.3;
    float a = SnowLumps(w / float2(11.0, 3.6) + 5.0), more = SnowLumps(w / float2(5.0, 1.7) + 17.0);
    float shape = (1.0 - sqrt(a * a + 0.01)) * (0.6 + 0.4 * SnowLumps(q / 21.0)) - 0.42 + 0.2 * more;
    lies += min(deep * 1.15, 0.42) * shape * blows * Holds(1.7, t);

    // Ripples cut by the wind, in some places; others are smooth.
    float cuts = smoothstep(-0.25, 0.45, SnowLumps(q / 3.7 + 3.0) + 0.35 * more), thick = saturate(lies / 0.08);
    if (t < 0.12)
    {
        float cut = SnowLumps(w / float2(1.5, 0.33) + 31.0);
        lies += 0.030 * (1.0 - sqrt(cut * cut + 0.006) - 0.55) * cuts * thick * blows * Holds(0.33, t) * saturate(1.0 - drift.x / (deep + 0.05));
    }
    if (t < 0.02)
        lies += (0.0032 * SnowLumps(w / float2(0.11, 0.05)) * lerp(0.35, 1.0, cuts) * Holds(0.05, t) + 0.0012 * SnowLumps(q / 0.021) * Holds(0.021, t)) * thick;
    // (Never less than nothing, no edge where it comes to that, and nothing of all this where next to nothing lies.)
    lies = lerp(open, lies, saturate(deep / 0.03));
    lies = 0.5 * (lies + sqrt(lies * lies + 0.0001)) - 0.005;
    // (Pressed snow stays snow: a thin hard layer is left under a foot, or the smooth painted ground would look out with an edge round it.)
    return max(lies + SnowPressed(p, t, lies), min(lies * 0.45, 0.024));
}

RWTexture2DArray<float> TopTo : register(u0);
[numthreads(8, 8, 1)] void CSSnowTop(uint3 id : SV_DispatchThreadID)
{
    if (any((int2)id.xy >= span_.xy)) return;
    int2 cell = part.xy + (int2)id.xy;
    float t = SNOW_FINEST * exp2((float)part.z), sure;
    float2 p = ((float2)cell + 0.5) * t;
    float mesh = SnowGround(p, sure), lies = sure > 0.0 ? Snow(p, t) * sure : 0.0;
    // (Snow evens out the ground's own edges: the mean of the ground up to 90 cm round about, as far as snow lies to fill it. Where it runs out it dips under the ground, so that it ends in a ragged line and not in a step.)
    float bed = mesh;
    [branch] if (lies > 0.002)
    {
        float next;
        int k = SnowGroundSlice(p, 0.9, next);
        [branch] if (k >= 0)
        {
            float even = SnowGroundRound(p, k, mesh);
            [branch] if (next > 0.0 && k + 1 < SNOW_GROUND_SLICES && s_ground[k + 1].w > 0.5) even = lerp(even, SnowGroundRound(p, k + 1, mesh), next);
            bed = SnowBedUnder(mesh, even, lies);
        }
    }
    // (Where the ground is not known there is no telling: a place far under everything, NONE, by which the sheet is cut off. It has gone down under the ground before that.)
    [branch] if (sure <= 0.0)
    {
        float known, high = SnowGroundHigh(p, known);
        bed = known > 0.5 ? high - 0.2 : NONE;
    }
    TopTo[int3(cell & (SNOW_TOP_CELLS - 1), part.z)] = bed + lies - 0.03 * smoothstep(0.016, 0.0, lies);
}

// By how far off a place is: which square, and how far on to the next.
float LevelAt(float far)
{
    float l = log2(max(far / s_ends.w, 1.0)), whole = floor(l), end = s_ends.w * exp2(whole);
    float k = far <= s_ends.w ? 0.0 : whole + 1.0, reach = far <= s_ends.w ? s_ends.w : 2.0 * end;
    return min(max(k + saturate((far / reach - 0.74) / 0.24), s_spare[1].x), SNOW_TOP_SLICES - 1.001);
}
// How far the sheet is on its way down into the painted snow: at its end, and while all of it comes or goes.
float EndAt(float far) { return max(smoothstep(s_ends.x, s_ends.y, far), 1.0 - s_fade.x); }
float Far(float2 p) { float2 d = p - s_eye.xy; return sqrt(dot(d, d) + max(s_east.w, 0.3) * max(s_east.w, 0.3)); }

// ---- drawn ------------------------------------------------------------------------------------
struct Drawn { float4 at : SV_Position; float3 p : PLACE; };
struct Cut { Drawn it; float cut : SV_ClipDistance0; float fits : FITS; };      // (fits: 1 where the sheet stands as high as the heights say, 0 where it was put elsewhere)
float Top(float2 p, float level) { return SnowTopIn(p, level); }

Cut VSSheet(uint id : SV_VertexID, uint which : SV_InstanceID)
{
    uint many = (uint)s_ends.z + 1u;
    float4 patch_ = Patches[which];
    float2 c = float2(id % many, id / many), p = patch_.xy + c * patch_.z;
    float reach = s_ends.w * exp2(patch_.w), a = saturate((Far(p) / reach - 0.74) / 0.24);
    p -= frac(c * 0.5) * 2.0 * patch_.z * a;
    float level = min(max(patch_.w + a, s_spare[1].x), SNOW_TOP_SLICES - 1.0), finer = min(floor(level), SNOW_TOP_SLICES - 2.0);
    float high = lerp(Top(p, finer), Top(p, finer + 1.0), level - finer), far = Far(p), ends = EndAt(far), sure = 0.0, ground = 0.0;
    [branch] if (ends > 0.0) ground = SnowGroundHigh(p, sure);
    high = lerp(high, ground, ends * sure) - 0.06 * smoothstep(0.7, 1.0, ends);
    float fits = saturate(1.0 - 8.0 * ends);
    // (An eye that lies in the snow has a hollow about it, or it would look at the sheet from beneath: down to the ground at the most. One in a cave under the snow is not in it, nor one before a slope.)
    float off = length(p - s_eye.xy), hollow = s_eye.z - 0.12 + 0.4 * off;
    [branch] if (off < 4.0 && high > hollow)
    {
        float under, there, bed = SnowGroundHigh(s_eye.xy, under), here = SnowGroundHigh(p, there);
        float lies = min(under, there) * step(bed - 0.1, s_eye.z) * smoothstep(0.35, 0.2, s_eye.z - Top(s_eye.xy, finer)) * smoothstep(4.0, 2.5, off);
        high = lerp(high, max(min(high, hollow), min(high, here - 0.03)), lies);
        fits *= saturate(1.0 - 20.0 * lies);
    }
    Cut o;
    o.it.p = float3(p, high);
    o.it.at = mul(float4(o.it.p - s_eye.xyz, 1.0), s_clip);
    o.cut = high < s_eye.z - 2000.0 ? -1.0 : 1.0;
    o.fits = fits;
    return o;
}

// Which way the snow turns at a place, no finer than the pixel can show.
float3 SnowWay(float2 p, float far, float2 dx, float2 dy)
{
    float wide = sqrt(max(dot(dx, dx), dot(dy, dy))), thin = sqrt(min(dot(dx, dx), dot(dy, dy)));
    float level = max(LevelAt(far), log2(max(max(thin, wide * 0.35) / SNOW_FINEST, 1.0)));
    level = min(level, SNOW_TOP_SLICES - 1.001);
    float whole = floor(level), next = level - whole;
    float2 slope = 0.0;
    [unroll] for (int k = 0; k < 2; k++)
    {
        float l = whole + k, t = SNOW_FINEST * exp2(l);
        // (One and a half cells to each side, where each look is the mean of two: with one a steep rim goes in teeth.)
        float d = 1.5 * t;
        slope += (k == 0 ? 1.0 - next : next) * float2(Top(p + float2(d, 0), l) - Top(p - float2(d, 0), l), Top(p + float2(0, d), l) - Top(p - float2(0, d), l)) / (2.0 * d);
    }
    return normalize(float3(-slope, 1.0));
}

struct Kept { float4 a : SV_Target0, b : SV_Target1, c : SV_Target2; };
Kept Surface(Drawn i, float4 along)
{
    float far = Far(i.p.xy);
    float3 n = SnowWay(i.p.xy, far, along.xy, along.zw);
    // (Where it ends the painted snow goes on, which lies as the ground does.)
    float ends = EndAt(far);
    [branch] if (ends > 0.0)
    {
        float next, wide = max(0.4, far * 0.01);
        int g = SnowGroundSlice(i.p.xy, wide, next);
        [branch] if (g >= 0)
        {
            float3 lies = normalize(float3(SnowGroundIn(i.p.xy - float2(wide, 0), g) - SnowGroundIn(i.p.xy + float2(wide, 0), g), SnowGroundIn(i.p.xy - float2(0, wide), g) - SnowGroundIn(i.p.xy + float2(0, wide), g), 2.0 * wide));
            // (Steeper than any snow lies: one of the four is not known.)
            if (lies.z > 0.2) n = normalize(lerp(n, lies, ends));
        }
    }
    // (Read somewhat softer than it could be, and the fainter the farther: at its sharpest it flickers under a camera that walks.)
    float3 crust = SnowNormal.SampleBias(SnowRound, i.p.xy / 2.0 + frac(s_spare[1].yz / 2.0), 0.8).xyz * 2.0 - 1.0;
    n = normalize(n + float3(-crust.x, crust.y, 0.0) * ((1.0 - ends) * lerp(0.45, 0.2, saturate(far / 15.0))) / max(crust.z, 0.3));
    // What a hollow loses of the sky: how much higher it stands round about, at two distances.
    // (By heights no coarser than 4 cm: feet are not in the next ones, and a trodden place would go dark at once where those begin.)
    float shut = 0.0;
    float near_ = LevelAt(far);
    [branch] if (near_ < 4.0)
    {
        [unroll] for (int r = 0; r < 2; r++)
        {
            float away = (r == 0 ? 0.07 : 0.24) * exp2(max(near_ - 1.0, 0.0)), l = min(floor(near_) + r, 3.0), up = 0.0;
            [unroll] for (int k = 0; k < 4; k++)
            {
                float2 to = (k < 2 ? float2(0.92, 0.38) : float2(-0.38, 0.92)) * (k & 1 ? 1.0 : -1.0);
                float rise = (Top(i.p.xy + to * away, l) - i.p.z) / away + dot(n.xy, to) / n.z;
                up += saturate(rise / sqrt(1.0 + rise * rise));
            }
            shut = max(shut, up / 4.0);
        }
        shut *= saturate(4.0 - near_);
    }
    float ao = max(1.0 - 0.9 * shut, 0.15);
    // (White walls throw the light on to each other: no hole in snow is black.)
    ao /= 1.0 - 0.7 * (1.0 - ao);
    float3 v = float3(dot(n, s_right.xyz), dot(n, s_above.xyz), -dot(n, s_ahead.xyz));
    Kept o;
    o.a = float4(s_look.rgb, 0.0);
    o.b = float4(v.xy / sqrt(v.z * 8.0 + 8.0) + 0.5, ao, 1.0);
    o.c = float4(0.0, s_look.a, 0.0, 15.0 / 255.0);
    return o;
}

Kept PSSheet(Drawn i) { return Surface(i, float4(ddx(i.p.xy), ddy(i.p.xy))); }

// Where a line of sight really meets the snow, begun from where it met the sheet. The sheet is flat pieces, 1 cm wide near by and more farther off: a steep wall in it goes in teeth as wide as they are, which no light on it
// can hide, since the game darkens corners by how far off each pixel is. The heights are finer and even. A few steps along the line, held between a place over the snow and one under it.
float HighAt(float2 p, float whole, float next)
{
    float high = Top(p, whole);
    [branch] if (next > 0.0) high = lerp(high, Top(p, whole + 1.0), next);
    return high;
}
bool Settle(inout float3 p, float weight)
{
    float level = LevelAt(Far(p.xy)), whole = floor(level), next = level - whole;
    weight *= saturate(4.0 - level);
    float over = p.z - HighAt(p.xy, whole, next), off = length(p - s_eye.xyz);
    // (Nothing to be seen of so little; and a metre is no fold in a flat piece but the edge of what is known.)
    [branch] if (weight <= 0.0 || abs(over) < 0.0003 + 0.0004 * off || abs(over) > 1.0) return false;
    float3 way = (p - s_eye.xyz) / off;
    float most = 0.025 * exp2(ceil(level)), a = 0.0, overA = over, b = 0.0, overB = 0.0, best = 0.0, least = abs(over);
    float s = sign(over) * clamp(abs(over) / max(-way.z, 0.25), 0.1 * most, most);
    bool held = false;
    [unroll] for (int n = 0; n < 4; n++)
    {
        float3 q = p + way * s;
        float now = q.z - HighAt(q.xy, whole, next);
        if (abs(now) < least) { least = abs(now); best = s; }
        if (now * over < 0.0) { b = s; overB = now; held = true; } else { a = s; overA = now; }
        s = held ? a + (b - a) * clamp(overA / (overA - overB), 0.1, 0.9) : clamp(2.2 * s, -most, most);
    }
    p += way * (best * weight);
    return true;
}
struct KeptAt { float4 a : SV_Target0, b : SV_Target1, c : SV_Target2; float depth : SV_Depth; };
KeptAt PSNear(Cut i)
{
    float4 along = float4(ddx(i.it.p.xy), ddy(i.it.p.xy));
    Drawn it = i.it;
    KeptAt o;
    o.depth = it.at.z;
    [branch] if (Settle(it.p, i.fits))
    {
        float4 at = mul(float4(it.p - s_eye.xyz, 1.0), s_clip);
        o.depth = at.z / at.w;
    }
    Kept k = Surface(it, along);
    o.a = k.a; o.b = k.b; o.c = k.c;
    return o;
}

// ---- the light on it --------------------------------------------------------------------------
float4 VSFull(uint i : SV_VertexID) : SV_Position { return float4(float2((i << 1) & 2, i & 2) * float2(2, -2) + float2(-1, 1), 0, 1); }

float3 PlaceAt(float2 at, float depth)
{
    float4 v = mul(float4(at.x * s_screen.z * 2.0 - 1.0, 1.0 - at.y * s_screen.w * 2.0, depth, 1.0), s_back);
    return s_eye.xyz + v.xyz / v.w;
}
// How far off a pixel is, as one byte: steps of three parts in a hundred, a quarter of a metre to 500 m. (The game's depth is near over far.)
float Off(float3 p) { return saturate((log2(max(dot(p - s_eye.xyz, s_ahead.xyz), 0.25)) + 2.0) / 11.0); }

#define STEPS 18
float4 PSShade(float4 at : SV_Position) : SV_Target
{
    int2 pixel = min((int2)at.xy * 2, (int2)s_screen.xy - 1);
    float depth = DepthAt.Load(int3(pixel, 0));
    if (depth <= 0.0) return float4(1, 0, 0, 1);
    float3 p = PlaceAt(pixel + 0.5, depth);
    float off = Off(p), far = Far(p.xy), base = LevelAt(far);
    [branch] if (far > s_ends.y * 1.5) return float4(1, 0, 0, off);
    // What stands high over the snow has none between it and the light, and what lies deep under it (a cave, a cellar) is not in it either.
    float here = Top(p.xy, floor(base + 0.5)), deep = max(s_fade.y, 0.05), reach = clamp(2.0 * deep, 0.1, 0.6);
    [branch] if (p.z - here > reach || p.z - here < -1.0 - 2.0 * deep) return float4(1, 0, 0, off);
    // (Where the sheet is on its way down into the painted snow, the light is that of the snow as it would lie there.)
    float ends = EndAt(far);
    [branch] if (ends > 0.0) p.z = max(p.z, here);
    // Along to the light over the squares of heights: what stands over the line shades it, and how much snow lies on the line.
    float lit = 1.0, inside = 0.0, last = 0.0, s = 0.008 + 0.0012 * far, was = 0.0;
    [loop] for (int i = 0; i < STEPS; i++)
    {
        float3 q = p + s_sun.xyz * s;
        float l = min(floor(max(base, log2(max(s * 0.03 / SNOW_FINEST, 1.0))) + 0.5), SNOW_TOP_SLICES - 1.0);
        float over = q.z - Top(q.xy, l);
        lit = min(lit, smoothstep(-0.5, 0.5, (over + 0.002 + 0.0006 * far) * s_sun.w * 0.6 / (s + 0.12)));
        // (How much of this step lies in the snow: where it comes out is found between the two looks, or the light would lie in bands.)
        float a = last - 0.001, b = over - 0.001;
        inside += (s - was) * (a <= 0.0 ? (b <= 0.0 ? 1.0 : a / (a - b)) : (b <= 0.0 ? b / (b - a) : 0.0));
        last = over;
        was = s;
        s = s * 1.27 + 0.006;
        if (inside > 0.32 || over > reach) break;
    }
    // The light that comes through: where the sun itself falls it counts for little, and the less of the sun there is the more, up to somewhat over what level snow has of it. It goes by how
    // the place lies at large: so it begins gradually over a crest, with no line where the one ends and the other begins. None on what stands in the snow.
    float left = exp(-inside / 0.08), much = 0.0;
    [branch] if (s_sunLight.w > 0.0 && left > 0.02 && p.z - here < 0.012 + 0.0025 * far)
    {
        float l0 = min(ceil(base) + 1.0, SNOW_TOP_SLICES - 1.0), t = SNOW_FINEST * exp2(l0);
        float3 n = normalize(float3(Top(p.xy - float2(t, 0), l0) - Top(p.xy + float2(t, 0), l0), Top(p.xy - float2(0, t), l0) - Top(p.xy + float2(0, t), l0), 2.0 * t));
        float faced = dot(n, s_sun.xyz), level = max(s_sun.z, 0.12);
        much = max(1.0 + 0.45 * smoothstep(0.0, 0.5, -faced) - saturate(faced) * lit / level, 0.0) * lerp(0.65, 1.0, 1.0 - lit);
        much *= ReachAt.Load(int3(pixel, 0)) * (1.0 - ends) * s_fade.w * saturate(2.0 - (p.z - here) / (0.006 + 0.00125 * far));
    }
    return float4(lerp(1.0, lit, (1.0 - ends) * s_fade.w), left, much / 1.5, off);
}

// From the one pixel in four to each: those round it that lie as far off as it does, by how near they are.
float3 Spread(int2 pixel)
{
    int2 b = pixel >> 1, odd = pixel & 1;
    float4 a0 = ShadeAt.Load(int3(b, 0));
    [branch] if (!any(odd)) return a0.xyz;
    int2 last = ((int2)s_screen.xy + 1) / 2 - 1;
    float4 a1 = ShadeAt.Load(int3(min(b + int2(odd.x, 0), last), 0)), a2 = ShadeAt.Load(int3(min(b + int2(0, odd.y), last), 0)), a3 = ShadeAt.Load(int3(min(b + odd, last), 0));
    // (Where they are of one mind it is no matter which of them lies as far off.)
    float3 apart = max(abs(a1.xyz - a0.xyz), max(abs(a2.xyz - a0.xyz), abs(a3.xyz - a0.xyz)));
    [branch] if (max(apart.x, max(apart.y, apart.z)) < 0.03) return 0.25 * (a0.xyz + a1.xyz + a2.xyz + a3.xyz);
    float depth = DepthAt.Load(int3(pixel, 0));
    [branch] if (depth <= 0.0) return float3(1, 0, 0);
    float off = Off(PlaceAt(pixel + 0.5, depth));
    float4 w = exp2(-abs(float4(a0.w, a1.w, a2.w, a3.w) - off) * 180.0) + 1e-6;
    return (a0.xyz * w.x + a1.xyz * w.y + a2.xyz * w.z + a3.xyz * w.w) / dot(w, 1.0);
}
float4 PSLay(float4 at : SV_Position) : SV_Target
{
    float lit = Spread((int2)at.xy).x;
    if (lit > 0.998) discard;
    return lit;
}
// (Its colour: the red goes first. Kept as one number, how much is left if 8 cm took all but the e-th part.)
float4 PSThrough(float4 at : SV_Position) : SV_Target
{
    float3 shade = Spread((int2)at.xy);
    if (shade.y * shade.z < 0.01) discard;
    float3 left = pow(shade.y, 0.08 / float3(0.045, 0.054, 0.068));
    return float4(s_sunLight.rgb * left * (s_sunLight.w * shade.z * 1.5 * max(s_sun.z, 0.12)), 0.0);
}
