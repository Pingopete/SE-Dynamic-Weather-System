// 3D snow, the sheet itself (SnowDeepDraw.cs). Owner: the drawing part. Taken over from the trial (SnowDeep.hlsl, tools\snow-deep-check.ps1) and put on the maps and numbers of the contract (SnowDeep.hlsli).
//   CSSnowTop   how high the snow stands: eight squares of 1024 heights round the camera, 5 mm apart in the first and twice as far in each next one. The squares stand still in the world and
//               wrap round, so only the strips that come into sight, and what somebody has touched (SnowDeep.Touched), have to be worked out.
//   VSSheet     the sheet: patches of a grid, finer near by, each size melting into the next before it ends (after Strugar's CDLOD), so that there are no steps and no gaps.
//   PSSheet     its surface, straight into the game's three pictures of surfaces.
//   PSShade     its own shadow, and how much snow the sun has to come through.
//   PSThrough   that light, added to what is lit.
#include "SnowDeep.hlsli"
#include "SnowPressed.hlsli"
cbuffer Part : register(b1) { int4 part; int4 span_; };    // xy = first cell, z = slice; span_.xy: how many cells
StructuredBuffer<float4> Patches : register(t7);
Texture2D<float> DepthAt : register(t8);
Texture2D<float4> NormalAt : register(t9);      // (the game's second picture of surfaces)
Texture2D<float4> MarkAt : register(t10);       // (and its third)
Texture2D<float4> ShadeAt : register(t11);
Texture2D<float4> SnowNormal : register(t12);   // (the game's own picture of snow, only read: its crust, too fine for the heights)

// How much of a pattern so many metres across a square with cells of `t` can hold.
float Holds(float across, float t) { return saturate(across / (t * 3.0) - 1.0); }

float Snow(float2 p, float t)
{
    float2 given = SnowLies(p), drift = SnowDrift(p);
    float deep = given.x;
    if (deep + drift.x < 0.0005) return 0.0;
    float2 wind = s_wind.xy, w = float2(dot(p, wind), dot(p, float2(-wind.y, wind.x)));
    float blows = s_wind.z;
    // What fell, less where the wind has it away, and what it has carried up behind and before things.
    float lies = deep * drift.y + min(drift.x, deep * 2.6);
    float open = lies;

    // Drifts in the open: long tails down the wind with a sharper lee side.
    w.y += SnowLumps(w / 7.0) * 1.3;
    float a = SnowLumps(w / float2(11.0, 3.6) + 5.0), more = SnowLumps(w / float2(5.0, 1.7) + 17.0);
    float shape = (1.0 - sqrt(a * a + 0.01)) * (0.6 + 0.4 * SnowLumps(p / 21.0)) - 0.42 + 0.2 * more;
    lies += min(deep * 1.15, 0.42) * shape * blows * Holds(1.7, t);

    // Ripples cut by the wind, in some places; others are smooth.
    float cuts = smoothstep(-0.25, 0.45, SnowLumps(p / 3.7 + 3.0) + 0.35 * more), thick = saturate(lies / 0.08);
    if (t < 0.12)
    {
        float cut = SnowLumps(w / float2(1.5, 0.33) + 31.0);
        lies += 0.030 * (1.0 - sqrt(cut * cut + 0.006) - 0.55) * cuts * thick * blows * Holds(0.33, t) * saturate(1.0 - drift.x / (deep + 0.05));
    }
    if (t < 0.02)
        lies += (0.0032 * SnowLumps(w / float2(0.11, 0.05)) * lerp(0.35, 1.0, cuts) * Holds(0.05, t) + 0.0012 * SnowLumps(p / 0.021) * Holds(0.021, t)) * thick;
    // (Never less than nothing, no edge where it comes to that, and nothing of all this where next to nothing lies.)
    lies = lerp(open, lies, saturate(deep / 0.03));
    lies = 0.5 * (lies + sqrt(lies * lies + 0.0001)) - 0.005;
    return lies + SnowPressed(p, t, lies);
}

RWTexture2DArray<float> TopTo : register(u0);
[numthreads(8, 8, 1)] void CSSnowTop(uint3 id : SV_DispatchThreadID)
{
    if (any((int2)id.xy >= span_.xy)) return;
    int2 cell = part.xy + (int2)id.xy;
    float t = SNOW_FINEST * exp2((float)part.z), sure;
    float2 p = ((float2)cell + 0.5) * t;
    float mesh = SnowGround(p, sure), lies = sure > 0.0 ? Snow(p, t) * sure : 0.0;
    // (Snow evens out the ground's own edges: the mean of the ground 40 cm round about, as far as snow lies to fill it. Where it runs out it dips under the ground, so that it ends in a ragged line and not in a step.)
    float bed = mesh;
    [branch] if (lies > 0.002)
    {
        float s0, s1, s2, s3, even = SnowGroundHigh(p + float2(0.4, 0.15), s0) + SnowGroundHigh(p + float2(-0.15, 0.4), s1) + SnowGroundHigh(p - float2(0.4, 0.15), s2) + SnowGroundHigh(p - float2(-0.15, 0.4), s3);
        if (min(min(s0, s1), min(s2, s3)) > 0.0) bed = lerp(mesh, max(0.25 * even, mesh - 0.6 * lies), saturate(lies / 0.10));
    }
    // (Where the ground is not known there is no telling: a place well under everything, which the sheet has gone down from long before.)
    if (sure <= 0.0) mesh = bed = mesh - 0.2;
    TopTo[int3(cell & (SNOW_TOP_CELLS - 1), part.z)] = bed + lies - 0.03 * smoothstep(0.016, 0.0, lies);
}

// By how far off a place is: which square, and how far on to the next.
float LevelAt(float far)
{
    float l = log2(max(far / s_ends.w, 1.0)), whole = floor(l), end = s_ends.w * exp2(whole);
    float k = far <= s_ends.w ? 0.0 : whole + 1.0, reach = far <= s_ends.w ? s_ends.w : 2.0 * end;
    return min(k + saturate((far / reach - 0.74) / 0.24), SNOW_TOP_SLICES - 1.001);
}
float Far(float2 p) { float2 d = p - s_eye.xy; return sqrt(dot(d, d) + max(s_east.w, 0.3) * max(s_east.w, 0.3)); }

// ---- drawn ------------------------------------------------------------------------------------
struct Drawn { float4 at : SV_Position; float3 p : PLACE; };
float Top(float2 p, float level) { return SnowTopIn(p, level); }

Drawn VSSheet(uint id : SV_VertexID, uint which : SV_InstanceID)
{
    uint many = (uint)s_ends.z + 1u;
    float4 patch_ = Patches[which];
    float2 c = float2(id % many, id / many), p = patch_.xy + c * patch_.z;
    float reach = s_ends.w * exp2(patch_.w), a = saturate((Far(p) / reach - 0.74) / 0.24);
    p -= frac(c * 0.5) * 2.0 * patch_.z * a;
    float high = lerp(Top(p, patch_.w), Top(p, min(patch_.w + 1.0, SNOW_TOP_SLICES - 1.0)), a), sure, ground = SnowGroundHigh(p, sure), far = Far(p);
    // At its end it goes down through the painted snow; and so all of it does while it comes or goes (s_fade.x).
    float ends = max(smoothstep(s_ends.x, s_ends.y, far), 1.0 - s_fade.x);
    high = lerp(high, ground, ends * sure) - 0.06 * smoothstep(0.7, 1.0, ends);
    Drawn o;
    o.p = float3(p, high);
    o.at = mul(float4(o.p - s_eye.xyz, 1.0), s_clip);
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
        slope += (k == 0 ? 1.0 - next : next) * float2(Top(p + float2(t, 0), l) - Top(p - float2(t, 0), l), Top(p + float2(0, t), l) - Top(p - float2(0, t), l)) / (2.0 * t);
    }
    return normalize(float3(-slope, 1.0));
}

struct Kept { float4 a : SV_Target0, b : SV_Target1, c : SV_Target2; };
Kept PSSheet(Drawn i)
{
    float far = Far(i.p.xy);
    float3 n = SnowWay(i.p.xy, far, ddx(i.p.xy), ddy(i.p.xy));
    float3 crust = SnowNormal.Sample(SnowRound, i.p.xy / 2.0).xyz * 2.0 - 1.0;
    n = normalize(n + float3(-crust.x, crust.y, 0.0) * 0.45 / max(crust.z, 0.3));
    // What a hollow loses of the sky: how much higher it stands round about, at two distances.
    float shut = 0.0;
    float near_ = LevelAt(far);
    [branch] if (near_ < 4.0)
    {
        [unroll] for (int r = 0; r < 2; r++)
        {
            float away = (r == 0 ? 0.07 : 0.24) * exp2(max(near_ - 1.0, 0.0)), l = min(ceil(near_) + 1.0 + r, SNOW_TOP_SLICES - 1.0), up = 0.0;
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
    float3 v = float3(dot(n, s_right.xyz), dot(n, s_above.xyz), -dot(n, s_ahead.xyz));
    Kept o;
    o.a = float4(s_look.rgb, 0.0);
    o.b = float4(v.xy / sqrt(v.z * 8.0 + 8.0) + 0.5, ao, 1.0);
    o.c = float4(0.0, s_look.a, 0.0, 15.0 / 255.0);
    return o;
}

// ---- the sun on it ----------------------------------------------------------------------------
float4 VSFull(uint i : SV_VertexID) : SV_Position { return float4(float2((i << 1) & 2, i & 2) * float2(2, -2) + float2(-1, 1), 0, 1); }

float3 PlaceAt(float2 at, float depth)
{
    float4 v = mul(float4(at.x * s_screen.z * 2.0 - 1.0, 1.0 - at.y * s_screen.w * 2.0, depth, 1.0), s_back);
    return s_eye.xyz + v.xyz / v.w;
}
#ifndef STEPS
#define STEPS 15
#endif
float4 PSShade(float4 at : SV_Position) : SV_Target
{
    float depth = DepthAt.Load(int3(at.xy, 0));
    if (depth <= 0.0) return float4(1, 0, 0, 0);
    float3 p = PlaceAt(at.xy, depth);
    float far = Far(p.xy), clear = 1.0;
    // Along to the sun over the squares of heights: what stands over the line shades it, and how much snow lies on the line.
    float lit = 1.0, inside = 0.0, last = 0.0, s = 0.008 + 0.0012 * far, was = 0.0, base = LevelAt(far);
    // (Where the sheet is on its way down into the painted snow, the light is that of the snow as it would lie there.)
    [branch] if (far > s_ends.x) p.z = max(p.z, Top(p.xy, floor(base + 0.5)));
    [branch] if (far < s_ends.y * 1.5 && clear > 0.0)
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
            s = s * 1.33 + 0.007;
            if (inside > 0.32) break;
        }
    // The light that comes through: where the sun itself falls it counts for little, and the less of the sun there is the more, up to somewhat over what level snow has of it. It goes by how
    // the place lies at large: so it begins gradually over a crest, with no line where the one ends and the other begins.
    float l0 = min(ceil(base) + 1.0, SNOW_TOP_SLICES - 1.0), t = SNOW_FINEST * exp2(l0);
    float3 n = normalize(float3(Top(p.xy - float2(t, 0), l0) - Top(p.xy + float2(t, 0), l0), Top(p.xy - float2(0, t), l0) - Top(p.xy + float2(0, t), l0), 2.0 * t));
    float faced = dot(n, s_sun.xyz), level = max(s_sun.z, 0.12);
    float much = max(1.0 + 0.45 * smoothstep(0.0, 0.5, -faced) - saturate(faced) * lit / level, 0.0) * lerp(0.65, 1.0, 1.0 - lit);
    return float4(lerp(1.0, lit * clear, s_fade.x), exp(-inside / 0.08), s_fade.x * much * clear / 1.5, 0.0);
}
// (Its colour: the red goes first. Kept as one number, how much is left if 8 cm took all but the e-th part.)
float4 PSThrough(float4 at : SV_Position) : SV_Target
{
    uint mark = (uint)(MarkAt.Load(int3(at.xy, 0)).a * 255.0 + 0.5);
    float4 kept = NormalAt.Load(int3(at.xy, 0));
    if (mark < 2u || kept.a < 0.5) discard;
    float4 shade = ShadeAt.Load(int3(at.xy, 0));
    if (shade.y * shade.z < 0.01) discard;
    float3 left = pow(shade.y, 0.08 / float3(0.045, 0.054, 0.068));
    return float4(s_sunLight.rgb * left * (s_sunLight.w * shade.z * 1.5 * max(s_sun.z, 0.12)), 0.0);
}
