// A TRIAL, outside the game only (tools\snow-deep-check.ps1, OverlayCheck.SnowDeep.cs): lying snow as a sheet of its own with real shape, over a piece of made-up ground.
//   CSGround  the ground as the game has it: one height to a metre, flat triangles between them (the game's own mesh is no finer).
//   CSDrift   where wind and shelter lay more or less, every 12.5 cm: worked out seldom.
//   CSTop     how high the snow stands: eight squares of 1024 heights round the camera, 5 mm apart in the first and twice as far in each next one. The squares stand still in the world and
//             wrap round, so only the strips that come into sight have to be worked out as the camera goes along.
//   VSSheet   the sheet: patches of a grid, finer near by, each size melting into the next before it ends (after Strugar's CDLOD), so that there are no steps and no gaps.
//   PSSheet   its surface, straight into the game's three pictures of surfaces.
//   PSShade   its own shadow, and how much snow the sun has to come through.
//   PSThrough that light, added to what is lit.
// Places are metres east, north and up from the base's middle.
cbuffer Deep : register(b0)
{
    float4 d_eye, d_right, d_above, d_ahead;        // w: how wide and high the view is (tangents), near, how high the eye is over the ground
    float4 d_sun;                                   // w = softness of its shadows' edges
    float4 d_wind;                                  // xy = where to, z = how strong (0 to 1), w = depth of the snow, metres
    float4 d_size;                                  // xy = the picture, z = 1 the sheet is drawn, w = first range
    float4 d_light;                                 // the sun on a white face square to it; w = how strong the light through the snow is
    float4 d_look;                                  // colour and gloss of the snow
    float4 d_end;                                   // x, y = from where to where the sheet goes down into the painted snow; z = quads along a patch
    float4 d_axis[3];                               // the base's own axes
    float4 d_east, d_north, d_up;                   // the world's axes
    float4 d_low[8], d_high[8];                     // the blocks, in the base's axes
};
cbuffer Part : register(b1) { int4 part; int4 span_; };    // xy = first cell, z = level; zw of span_: how many cells
Texture2D<float> GroundAt : register(t0);
Texture2D<float4> DriftAt : register(t1);
Texture2DArray<float> TopAt : register(t2);
StructuredBuffer<float4> Patches : register(t3);
Texture2D<float> DepthAt : register(t4);
Texture2D<float4> NormalAt : register(t5);
Texture2D<float4> MarkAt : register(t6);
Texture2D<float4> ShadeAt : register(t7);
Texture2D<float4> SoilColour : register(t8);
Texture2D<float4> SnowNormal : register(t9);      // (the game's own picture of snow, only read: its crust, too fine for the heights)
SamplerState Round : register(s0);
SamplerState Clamped : register(s1);

#define FINEST 0.005
#define LEVELS 8
#define WIDE 1024

float Lumps(float2 p)
{
    float2 i = floor(p), f = p - i, s = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    uint2 u = (uint2)((int2)i + 100000);
    uint4 h = (uint4(u.x, u.x + 1u, u.x, u.x + 1u) * 73856093u) ^ (uint4(u.y, u.y, u.y + 1u, u.y + 1u) * 19349663u);
    h ^= h >> 13; h *= 0x5bd1e995u; h ^= h >> 15;
    float4 a, b;
    sincos((h & 0xFFFFFFu) / 16777215.0 * 6.2831853, a, b);
    float4 v = a * (f.x - float4(0, 1, 0, 1)) + b * (f.y - float4(0, 0, 1, 1));
    return 1.5 * lerp(lerp(v.x, v.y, s.x), lerp(v.z, v.w, s.x), s.y);
}

float3 InBase(float3 p) { return float3(dot(p, d_axis[0].xyz), dot(p, d_axis[1].xyz), dot(p, d_axis[2].xyz)); }

// ---- the ground -------------------------------------------------------------------------------
#define GROUND 512
RWTexture2D<float> GroundTo : register(u0);
[numthreads(8, 8, 1)] void CSGround(uint3 id : SV_DispatchThreadID)
{
    float2 p = (float2)id.xy - GROUND / 2;
    float away = length(p - float2(1.0, 14.0)), level = smoothstep(6.0, 60.0, away);
    float h = -1.62 + level * (Lumps(p / 90.0 + 3.3) * 5.5 + Lumps(p / 34.0 + 9.1) * 1.8 + 1.2 * smoothstep(40.0, 260.0, away) * away * 0.02);
    h += 0.10 * Lumps(p / 5.3 + 2.0) + 0.05 * Lumps(p / 2.3 + 8.0) * smoothstep(3.0, 9.0, away);
    // (A bank, and a hole somebody has dug.)
    h += 0.9 * smoothstep(11.0, 15.5, p.x - 0.1 * p.y) - 0.75 * exp(-dot(p - float2(7.0, 5.0), p - float2(7.0, 5.0)) / 2.4);
    GroundTo[id.xy] = h;
}

float GroundMesh(float2 p)
{
    float2 at = p + GROUND / 2, i = floor(at), f = at - i;
    float a = GroundAt.Load(int3(i, 0)), b = GroundAt.Load(int3(i + float2(1, 0), 0)), c = GroundAt.Load(int3(i + float2(0, 1), 0)), d = GroundAt.Load(int3(i + 1.0, 0));
    return f.x + f.y < 1.0 ? a + (b - a) * f.x + (c - a) * f.y : d + (c - d) * (1.0 - f.x) + (b - d) * (1.0 - f.y);
}

// (Without the edges between the triangles: a cubic through sixteen of them, by four looks between.)
float4 Even(float2 at, out float2 lo, out float2 hi)
{
    float2 i = floor(at - 0.5) + 0.5, f = at - i, g = 1.0 - f;
    float2 w0 = g * g * g / 6.0, w1 = (4.0 - 6.0 * f * f + 3.0 * f * f * f) / 6.0, w3 = f * f * f / 6.0, w2 = 1.0 - w0 - w1 - w3;
    lo = i - 1.0 + w1 / (w0 + w1);
    hi = i + 1.0 + w3 / (w2 + w3);
    return float4(w0 + w1, w2 + w3);
}
float GroundSmooth(float2 p)
{
    float2 lo, hi;
    float4 w = Even(p + GROUND / 2 + 0.5, lo, hi);
    return (GroundAt.SampleLevel(Clamped, float2(lo.x, lo.y) / GROUND, 0) * w.x + GroundAt.SampleLevel(Clamped, float2(hi.x, lo.y) / GROUND, 0) * w.z) * w.y
        + (GroundAt.SampleLevel(Clamped, float2(lo.x, hi.y) / GROUND, 0) * w.x + GroundAt.SampleLevel(Clamped, float2(hi.x, hi.y) / GROUND, 0) * w.z) * w.w;
}
float3 GroundWay(float2 p)
{
    return normalize(float3(GroundSmooth(p - float2(0.5, 0)) - GroundSmooth(p + float2(0.5, 0)), GroundSmooth(p - float2(0, 0.5)) - GroundSmooth(p + float2(0, 0.5)), 1.0));
}

// ---- where wind and shelter lay it ------------------------------------------------------------
#define DRIFT 512
#define DRIFT_CELL 0.125
RWTexture2D<float4> DriftTo : register(u0);

// How high what stands at a place reaches over the ground, if it stands on it (what hangs in the air lets the wind through).
float Stands(float2 p, float ground)
{
    float3 q = InBase(float3(p, ground));
    float top = 0.0;
    for (int k = 0; k < 8; k++)
        if (q.x > d_low[k].x && q.x < d_high[k].x && q.z > d_low[k].z && q.z < d_high[k].z && d_low[k].y < q.y + 0.25)
            top = max(top, d_high[k].y - q.y);
    return top;
}
float Through(float3 p, float3 d)       // 0 where a line from `p` meets a block, and how far off
{
    float3 o = InBase(p), w = InBase(d), inv = 1.0 / (abs(w) < 1e-6 ? 1e-6 : w);
    float best = 1e6;
    for (int k = 0; k < 8; k++)
    {
        float3 a = (d_low[k].xyz - o) * inv, b = (d_high[k].xyz - o) * inv, lo = min(a, b), hi = max(a, b);
        float from = max(max(lo.x, max(lo.y, lo.z)), 0.0), to = min(hi.x, min(hi.y, hi.z));
        if (from < to) best = min(best, from);
    }
    return best;
}
float4 Laid(float2 p)
{
    float2 w = d_wind.xy;
    float ground = GroundSmooth(p), lee = 0.0, luff = 0.0, cut = 0.0, open = 0.0;
    [loop] for (int j = 0; j < 7; j++)
    {
        float turn = (j - 3) * 0.13, s, c;
        sincos(turn, s, c);
        float2 way = float2(w.x * c - w.y * s, w.x * s + w.y * c);
        float mostLee = 0.0, mostLuff = 0.0, mostCut = 0.0;
        float far = 0.06;
        [loop] for (int k = 0; k < 26; k++)
        {
            float high = Stands(p - way * far, ground);                  // (what stands up the wind)
            if (high > 0.05) { float x = far / high; mostLee = max(mostLee, high * lerp(0.72, 1.0, smoothstep(0.0, 0.8, x)) * exp(-pow(x / 2.7, 1.6))); }
            high = Stands(p + way * far, ground);                        // (and down the wind)
            if (high > 0.05) { float x = far / high; mostLuff = max(mostLuff, high * lerp(0.4, 1.0, smoothstep(0.0, 0.6, x)) * exp(-x * x / 1.1)); mostCut = max(mostCut, smoothstep(0.45, 0.05, x)); }
            far = far * 1.16 + 0.05;
        }
        lee += mostLee / 7.0; luff += mostLuff / 7.0; cut += mostCut / 7.0;
        // Falling, leaning with the wind: what has a roof over it that way gets none.
        float lean = 0.55 * d_wind.z + (j - 3) * 0.07;
        open += Through(float3(p, ground + 0.05), normalize(float3(-w * lean + float2(-w.y, w.x) * 0.10 * ((j * 3) % 7 - 3) / 3.0, 1.0))) < 1e5 ? 0.0 : 1.0 / 7.0;
    }
    // The wind is squeezed past the ends of a thing, and takes the snow away there.
    float2 aside = float2(-w.y, w.x);
    float ends = 0.0;
    [loop] for (int m = 0; m < 10; m++)
    {
        float far = 0.1 + m * 0.12;
        float high = max(Stands(p + aside * far, ground), Stands(p - aside * far, ground));
        if (high > 0.05) ends = max(ends, 1.0 - far / 1.3);
    }
    ends *= saturate(1.0 - lee * 3.0);
    // Hollows fill and crowns are blown bare.
    float hollow = (GroundSmooth(p + float2(1.5, 0)) + GroundSmooth(p - float2(1.5, 0)) + GroundSmooth(p + float2(0, 1.5)) + GroundSmooth(p - float2(0, 1.5))) * 0.25 - ground;
    float edge = smoothstep(1.0, 0.9, 2.0 * max(abs(p.x), abs(p.y)) / (DRIFT * DRIFT_CELL));
    float blows = d_wind.z;
    return lerp(float4(0, 1, 1, 0), float4((lee * 0.62 + luff * 0.42) * blows, (1.0 - 0.8 * cut * blows) * (1.0 - 0.25 * ends * blows), lerp(1.0, open, 1.0), hollow), edge);
}
[numthreads(8, 8, 1)] void CSDrift(uint3 id : SV_DispatchThreadID)
{
    // (Snow does not stand steeper than it holds: evened out over some 30 cm.)
    float2 p = ((float2)id.xy + 0.5 - DRIFT / 2) * DRIFT_CELL;
    float4 sum = 0.0;
    [loop] for (int k = 0; k < 9; k++)
    {
        float2 o = float2(k % 3 - 1, k / 3 - 1);
        sum += Laid(p + o * 0.30) * (o.x == 0.0 ? 0.5 : 0.25) * (o.y == 0.0 ? 0.5 : 0.25);
    }
    DriftTo[id.xy] = sum;
}
float4 Drift(float2 p)
{
    float2 lo, hi;
    float4 w = Even(p / DRIFT_CELL + DRIFT / 2, lo, hi);
    return (DriftAt.SampleLevel(Clamped, float2(lo.x, lo.y) / DRIFT, 0) * w.x + DriftAt.SampleLevel(Clamped, float2(hi.x, lo.y) / DRIFT, 0) * w.z) * w.y
        + (DriftAt.SampleLevel(Clamped, float2(lo.x, hi.y) / DRIFT, 0) * w.x + DriftAt.SampleLevel(Clamped, float2(hi.x, hi.y) / DRIFT, 0) * w.z) * w.w;
}

// ---- how high it stands -----------------------------------------------------------------------
RWTexture2DArray<float> TopTo : register(u0);

// How much of a pattern so many metres across a square with cells of `t` can hold.
float Holds(float across, float t) { return saturate(across / (t * 3.0) - 1.0); }

float Snow(float2 p, float t)
{
    float deep = d_wind.w;
    float4 drift = Drift(p);
    float2 wind = d_wind.xy, w = float2(dot(p, wind), dot(p, float2(-wind.y, wind.x)));
    float blows = d_wind.z;
    // What fell, less where the wind has it away, and what it has carried up behind and before things.
    float lies = deep * drift.y * clamp(1.0 + 2.2 * drift.w / (deep + 0.1), 0.4, 1.8) + min(drift.x, deep * 2.6);

    // Drifts in the open: long tails down the wind with a sharper lee side.
    w.y += Lumps(w / 7.0) * 1.3;
    float a = Lumps(w / float2(11.0, 3.6) + 5.0), more = Lumps(w / float2(5.0, 1.7) + 17.0);
    float shape = (1.0 - sqrt(a * a + 0.01)) * (0.6 + 0.4 * Lumps(p / 21.0)) - 0.42 + 0.2 * more;
    lies += min(deep * 1.15, 0.42) * shape * blows * Holds(1.7, t);

    // Ripples cut by the wind, in some places; others are smooth.
    float cuts = smoothstep(-0.25, 0.45, Lumps(p / 3.7 + 3.0) + 0.35 * more), thick = saturate(lies / 0.08);
    if (t < 0.12)
    {
        float cut = Lumps(w / float2(1.5, 0.33) + 31.0);
        lies += 0.030 * (1.0 - sqrt(cut * cut + 0.006) - 0.55) * cuts * thick * blows * Holds(0.33, t) * saturate(1.0 - drift.x / (deep + 0.05));
    }
    if (t < 0.02)
        lies += (0.0032 * Lumps(w / float2(0.11, 0.05)) * lerp(0.35, 1.0, cuts) * Holds(0.05, t) + 0.0012 * Lumps(p / 0.021) * Holds(0.021, t)) * thick;
    // (Nothing falls under a roof. In the lee of what stands on the ground nothing falls either, but there the wind lays it.)
    lies *= lerp(smoothstep(0.02, 0.75, drift.z + 0.12 * Lumps(p / 0.35) * saturate(drift.z * 4.0)), 1.0, saturate(drift.x * 5.0));
    // (Never less than nothing, and no edge where it comes to that.)
    lies = 0.5 * (lies + sqrt(lies * lies + 0.0001)) - 0.002;

    // Prints: two feet in turn, sinking in by what lies there.
    float2 q = p - float2(0.35, 1.0);
    q.x += 0.02 * q.y * q.y;
    if (t < 0.05 && abs(q.x) < 0.7 && q.y > -0.7 && q.y < 12.6)
    {
        float sink = min(0.68 * lies, 0.27), soft = 1.0 + 2.2 * sink, step0 = floor(q.y / 0.68 + 0.5), down = 0.0, rim = 0.0;
        [loop] for (float n = -1.0; n < 1.5; n += 1.0)
        {
            float step_ = clamp(step0 + n, 0.0, 17.0), side = fmod(step_, 2.0) * 2.0 - 1.0;
            float2 f = (q - float2(side * 0.13, step_ * 0.68)) / float2(0.062, 0.15);
            f.x += 0.18 * side * f.y * f.y;
            float d = pow(pow(abs(f.x), 2.6) + pow(abs(f.y), 2.6), 1.0 / 2.6) + (0.06 * Lumps(p / 0.03) + 0.05 * Lumps(p / 0.012 + 5.0) * Holds(0.012, t)) * Holds(0.03, t);
            float wide = t / 0.06;
            down = max(down, smoothstep(1.30 * soft + wide, 0.62, d));
            rim = max(rim, smoothstep(1.95 * soft + wide, 1.36 * soft, d) * smoothstep(1.0 * soft, 1.30 * soft, d) * saturate(0.55 + 1.3 * Lumps(p / 0.16 + 9.0)) * (1.0 + 0.7 * Lumps(p / 0.05) + 0.6 * Lumps(p / 0.022) + 0.4 * Lumps(p / 0.013)));
        }
        lies += min(sink, 0.1) * 0.20 * rim * (1.0 - down) - sink * down * down * (3.0 - 2.0 * down);
    }
    return lies;
}

[numthreads(8, 8, 1)] void CSTop(uint3 id : SV_DispatchThreadID)
{
    if (any((int2)id.xy >= span_.xy)) return;
    int2 cell = part.xy + (int2)id.xy;
    float t = FINEST * exp2((float)part.z);
    float2 p = ((float2)cell + 0.5) * t;
    float lies = d_wind.w > 0.0 ? Snow(p, t) : 0.0, mesh = GroundMesh(p);
    // (Snow evens out the ground's own edges; where it runs out it dips under the ground, so that it ends in a ragged line and not in a step.)
    float bed = lerp(mesh, max(GroundSmooth(p), mesh - 0.6 * lies), saturate(lies / 0.10));
    TopTo[int3(cell & (WIDE - 1), part.z)] = bed + lies - 0.03 * smoothstep(0.016, 0.0, lies);
}

float Top(float2 p, float level)
{
    return TopAt.SampleLevel(Round, float3(p / (WIDE * FINEST * exp2(level)), level), 0);
}
// By how far off a place is: which square, and how far on to the next.
float LevelAt(float far)
{
    float l = log2(max(far / d_size.w, 1.0)), whole = floor(l), end = d_size.w * exp2(whole);
    float k = far <= d_size.w ? 0.0 : whole + 1.0, reach = far <= d_size.w ? d_size.w : 2.0 * end;
    return min(k + saturate((far / reach - 0.74) / 0.24), LEVELS - 1.001);
}
float Far(float2 p) { float2 d = p - d_eye.xy; return sqrt(dot(d, d) + d_ahead.w * d_ahead.w); }

// ---- drawn ------------------------------------------------------------------------------------
struct Drawn { float4 at : SV_Position; float3 p : PLACE; float3 n : WAY; };

float4 Screen(float3 p)
{
    float3 v = p - d_eye.xyz;
    return float4(dot(v, d_right.xyz) / d_eye.w, dot(v, d_above.xyz) / d_right.w, d_above.w, dot(v, d_ahead.xyz));
}
Drawn VSGround(uint id : SV_VertexID)
{
    uint quad = id / 6, k = id % 6;
    float2 c = float2(quad % (GROUND - 3) + 1, quad / (GROUND - 3) + 1) + (k == 0 ? float2(0, 0) : k == 1 || k == 3 ? float2(1, 0) : k == 2 || k == 5 ? float2(0, 1) : float2(1, 1));
    float2 p = c - GROUND / 2;
    Drawn o;
    o.p = float3(p, GroundAt.Load(int3(c, 0)));
    o.n = GroundWay(p);
    o.at = Screen(o.p);
    return o;
}
Drawn VSBlocks(uint id : SV_VertexID)
{
    uint box = id / 36, face = id % 36 / 6, k = id % 6, axis = face / 2;
    float2 c = k == 0 ? float2(0, 0) : k == 1 || k == 3 ? float2(1, 0) : k == 2 || k == 5 ? float2(0, 1) : float2(1, 1);
    float3 u = axis == 0 ? float3(face & 1, c) : axis == 1 ? float3(c.x, face & 1, c.y) : float3(c, face & 1), q = lerp(d_low[box].xyz, d_high[box].xyz, u);
    Drawn o;
    o.p = q.x * d_axis[0].xyz + q.y * d_axis[1].xyz + q.z * d_axis[2].xyz;
    o.n = d_axis[axis].xyz * ((face & 1) ? 1.0 : -1.0);
    o.at = Screen(o.p);
    return o;
}
Drawn VSSheet(uint id : SV_VertexID, uint which : SV_InstanceID)
{
    uint many = (uint)d_end.z + 1u;
    float4 patch_ = Patches[which];
    float2 c = float2(id % many, id / many), p = patch_.xy + c * patch_.z;
    float reach = d_size.w * exp2(patch_.w), a = saturate((Far(p) / reach - 0.74) / 0.24);
    p -= frac(c * 0.5) * 2.0 * patch_.z * a;
    float high = lerp(Top(p, patch_.w), Top(p, min(patch_.w + 1.0, LEVELS - 1.0)), a), ground = GroundMesh(p), far = Far(p);
    // At its end it goes down through the painted snow.
    float ends = smoothstep(d_end.x, d_end.y, far);
    high = lerp(high, ground, ends) - 0.06 * smoothstep(0.7, 1.0, ends);
    Drawn o;
    o.p = float3(p, high);
    o.n = 0.0;
    o.at = Screen(o.p);
    return o;
}

float3 World(float3 v) { return v.x * d_east.xyz + v.y * d_north.xyz + v.z * d_up.xyz; }

// Which way the snow turns at a place, no finer than the pixel can show.
float3 SnowWay(float2 p, float far, float2 dx, float2 dy)
{
    float wide = sqrt(max(dot(dx, dx), dot(dy, dy))), thin = sqrt(min(dot(dx, dx), dot(dy, dy)));
    float level = max(LevelAt(far), log2(max(max(thin, wide * 0.35) / FINEST, 1.0)));
    level = min(level, LEVELS - 1.001);
    float whole = floor(level), next = level - whole;
    float2 slope = 0.0;
    [unroll] for (int k = 0; k < 2; k++)
    {
        float l = whole + k, t = FINEST * exp2(l);
        slope += (k == 0 ? 1.0 - next : next) * float2(Top(p + float2(t, 0), l) - Top(p - float2(t, 0), l), Top(p + float2(0, t), l) - Top(p - float2(0, t), l)) / (2.0 * t);
    }
    return normalize(float3(-slope, 1.0));
}

// (What blocks near by take of the sky: the game has that from its own pass, so it is left out of the timings.)
float Shut(float3 p, float3 n)
{
#ifdef TIMED
    return 0.0;
#else
    float shut = 0.0;
    [loop] for (int d = 0; d < 32; d++)
    {
        float2 to;
        sincos((d + 0.37) * 0.19634954, to.y, to.x);
        float wall = Through(p + n * 0.03, normalize(float3(to, 0.12))), roof = Through(p + n * 0.03, normalize(float3(to * 0.5, 1.0)));
        shut += (0.6 * saturate(1.0 - wall / 2.5) + 0.4 * saturate(1.0 - roof / 6.0)) / 32.0;
    }
    return shut;
#endif
}

struct Surfaces { float4 place : SV_Target0, fine : SV_Target1, look : SV_Target2, rest : SV_Target3; };
// How much of the made-up ground is the planet's own snow, while that is asked for (d_up.w): beyond a winding line and in a strip three metres wide, by corners a metre apart, as the game's ground has it.
float OwnCorner(float2 q) { return d_up.w > 0.5 && (q.y > 5.0 + 1.5 * sin(q.x / 7.0) + sin(q.x / 2.3) || abs(q.y + 12.0) < 1.5) ? 1.0 : 0.0; }
float OwnThere(float2 p)
{
    float2 i = floor(p), f = p - i;
    return lerp(lerp(OwnCorner(i), OwnCorner(i + float2(1, 0)), f.x), lerp(OwnCorner(i + float2(0, 1)), OwnCorner(i + 1.0), f.x), f.y);
}
Surfaces PSGround(Drawn i)
{
    Surfaces o;
    float3 n = normalize(i.n);
    float far = Far(i.p.xy), z = dot(i.p - d_eye.xyz, d_ahead.xyz);
    float2 dx = ddx(i.p.xy), dy = ddy(i.p.xy);
    o.place = float4(World(n), z);
    // Beyond the sheet the painted snow turns as the sheet would.
    if (d_size.z > 0.5)
        n = normalize(lerp(n, SnowWay(i.p.xy, far, dx, dy), smoothstep(d_end.x * 0.8, d_end.x, far)));
    o.fine = float4(World(n), 3.0);
    o.look = float4(lerp(SoilColour.Sample(Round, i.p.xy / 2.0).rgb, d_look.rgb, OwnThere(i.p.xy)), 0.0);
    o.rest = float4(0.16, max(1.0 - 0.95 * Shut(i.p, normalize(i.n)), 0.12), 0.0, 0.0);
    return o;
}
Surfaces PSBlocks(Drawn i)
{
    Surfaces o;
    float3 q = InBase(i.p), groove = abs(frac(q / 1.25) - 0.5) * 1.25, on = abs(InBase(i.n));
    float edge = min(on.x > 0.5 ? 9.0 : 0.625 - groove.x, min(on.y > 0.5 ? 9.0 : 0.625 - groove.y, on.z > 0.5 ? 9.0 : 0.625 - groove.z));
    o.place = float4(World(i.n), dot(i.p - d_eye.xyz, d_ahead.xyz));
    o.fine = float4(World(i.n), 1.0);
    o.look = float4(lerp(float3(0.05, 0.055, 0.06), float3(0.30, 0.33, 0.37), smoothstep(0.010, 0.022, edge)), 0.25);
    o.rest = float4(0.45, max(1.0 - 0.95 * Shut(i.p, i.n), 0.12), 0.0, 0.0);
    return o;
}

struct Kept { float4 a : SV_Target0, b : SV_Target1, c : SV_Target2; };
Kept PSSheet(Drawn i)
{
    float far = Far(i.p.xy);
    float3 n = SnowWay(i.p.xy, far, ddx(i.p.xy), ddy(i.p.xy));
    float3 crust = SnowNormal.Sample(Round, i.p.xy / 2.0).xyz * 2.0 - 1.0;
    n = normalize(n + float3(-crust.x, crust.y, 0.0) * 0.45 / max(crust.z, 0.3));
    // What a hollow loses of the sky: how much higher it stands round about, at two distances.
    float shut = 0.0;
    float near_ = LevelAt(far);
    [branch] if (near_ < 4.0)
    {
        [unroll] for (int r = 0; r < 2; r++)
        {
            float away = (r == 0 ? 0.07 : 0.24) * exp2(max(near_ - 1.0, 0.0)), l = min(ceil(near_) + 1.0 + r, LEVELS - 1.0), up = 0.0;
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
    float ao = max(1.0 - 0.9 * shut, 0.15) * max(1.0 - 0.95 * Shut(i.p, n), 0.12);
    float3 v = float3(dot(n, d_right.xyz), dot(n, d_above.xyz), -dot(n, d_ahead.xyz));
    Kept o;
    o.a = float4(d_look.rgb, 0.0);
    o.b = float4(v.xy / sqrt(v.z * 8.0 + 8.0) + 0.5, ao, 1.0);
    o.c = float4(0.0, d_look.a, 0.0, 15.0 / 255.0);
    return o;
}

// ---- the sun on it ----------------------------------------------------------------------------
float4 VSFull(uint i : SV_VertexID) : SV_Position { return float4(float2((i << 1) & 2, i & 2) * float2(2, -2) + float2(-1, 1), 0, 1); }

float3 PlaceAt(float2 at, float depth)
{
    float2 uv = at / d_size.xy;
    return d_eye.xyz + (d_ahead.xyz + d_right.xyz * ((uv.x * 2.0 - 1.0) * d_eye.w) + d_above.xyz * ((1.0 - uv.y * 2.0) * d_right.w)) * (d_above.w / depth);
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
#ifndef TIMED
    // (The blocks' own shadow, which in the game its shadow maps give.)
    float3 aside = normalize(cross(d_sun.xyz, float3(0, 0, 1))), above = cross(aside, d_sun.xyz);
    clear = 0.0;
    [loop] for (int j = 0; j < 64; j++)
    {
        float2 r = (float2(j % 8, j / 8) - 3.5) / 3.5 / d_sun.w;
        clear += Through(p + d_sun.xyz * 0.02 + float3(0, 0, 0.01), normalize(d_sun.xyz + aside * r.x + above * r.y)) < 1e5 ? 0.0 : 1.0 / 64.0;
    }
#endif
    // Along to the sun over the squares of heights: what stands over the line shades it, and how much snow lies on the line.
    float lit = 1.0, inside = 0.0, last = 0.0, s = 0.008 + 0.0012 * far, was = 0.0, base = LevelAt(far);
    // (Where the sheet is on its way down into the painted snow, the light is that of the snow as it would lie there.)
    [branch] if (far > d_end.x) p.z = max(p.z, Top(p.xy, floor(base + 0.5)));
    [branch] if (far < d_end.y * 1.5 && clear > 0.0)
        [loop] for (int i = 0; i < STEPS; i++)
        {
            float3 q = p + d_sun.xyz * s;
            float l = min(floor(max(base, log2(max(s * 0.03 / FINEST, 1.0))) + 0.5), LEVELS - 1.0);
            float over = q.z - Top(q.xy, l);
            lit = min(lit, smoothstep(-0.5, 0.5, (over + 0.002 + 0.0006 * far) * d_sun.w * 0.6 / (s + 0.12)));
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
    float l0 = min(ceil(base) + 1.0, LEVELS - 1.0), t = FINEST * exp2(l0);
    float3 n = normalize(float3(Top(p.xy - float2(t, 0), l0) - Top(p.xy + float2(t, 0), l0), Top(p.xy - float2(0, t), l0) - Top(p.xy + float2(0, t), l0), 2.0 * t));
    float faced = dot(n, d_sun.xyz), level = max(d_sun.z, 0.12);
    float much = max(1.0 + 0.45 * smoothstep(0.0, 0.5, -faced) - saturate(faced) * lit / level, 0.0) * lerp(0.65, 1.0, 1.0 - lit);
    return float4(lit * clear, exp(-inside / 0.08), much * clear / 1.5, 0.0);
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
    return float4(d_light.rgb * left * (d_light.w * shade.z * 1.5 * max(d_sun.z, 0.12)), 0.0);
}
