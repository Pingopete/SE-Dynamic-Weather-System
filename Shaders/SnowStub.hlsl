// The made-up snowfield of tools\snow-light-check.ps1 (OverlayCheck.Snow.cs); the game never sees this file. Drifts and wind ripples, a row of footprints, rocks and two blocks of a
// base; west of a wavy line the snow is the plugin's own over dark ground, east of it the planet's. Only the surfaces: what lies on them is the overlay's part, and how they are lit is
// the game's lighting shader's.
cbuffer StubFrame : register(b0)
{
    float4 stub_eye, stub_right, stub_above, stub_ahead, stub_up, stub_east, stub_north, stub_sun, stub_wind, stub_wrapped;
    float4 stub_base[4], stub_ship[4], stub_man[4];
};
cbuffer SnowScene : register(b1)
{
    float4 scene_sun;       // the way to what casts the shadows; w = 1 / half its width on the sky, softened as the game's shadows are
    float4 scene_what;      // x = 1: the ground is bare rock everywhere (the view with no snow), y = near over the distance is the depth: that number, z = 1: no blocks, w = 1: all the planet's snow
};
Texture2D<float4> SnowColour : register(t0);
Texture2D<float4> SnowNormal : register(t1);
Texture2D<float4> SnowFarColour : register(t2);
Texture2D<float4> SnowFarNormal : register(t3);
Texture2D<float4> SoilColour : register(t4);
Texture2D<float4> RockColour : register(t5);
Texture2D<float4> RockNormal : register(t6);
SamplerState Round : register(s0);

float2 Dice(float2 c)
{
    uint2 u = (uint2)((int2)c + 100000);
    uint h = (u.x * 73856093u) ^ (u.y * 19349663u);
    h ^= h >> 13; h *= 0x5bd1e995u; h ^= h >> 15;
    uint k = h * 1664525u + 1013904223u;
    k ^= k >> 16;
    return float2(h & 0xFFFFFFu, k & 0xFFFFFFu) / 16777215.0;
}

// Even in every direction, -1 to 1 or so. (Four corners at once.)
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

static const float2 ALONG = float2(0.82, 0.57);
static const float4 ROCKS[5] = { float4(3.6, 9.5, 1.15, 0.8), float4(5.3, 10.6, 0.6, 0.45), float4(-6.4, 13.0, 1.5, 0.9), float4(-15.0, 34.0, 3.4, 2.2), float4(19.0, 41.0, 4.2, 3.4) };

// How far the ground stands over the base's middle, metres. `fine`: 1 with everything on it down to `least` metres across.
float Ground(float2 p, float least, out float rock)
{
    float away = length(p - float2(1.0, 14.0)), level = smoothstep(6.0, 60.0, away);
    float h = -1.62 + level * (Lumps(p / 90.0 + 3.3) * 5.5 + Lumps(p / 34.0 + 9.1) * 1.8 + 1.2 * smoothstep(40.0, 260.0, away) * away * 0.02);
    float2 w = float2(dot(p, ALONG), dot(p, float2(-ALONG.y, ALONG.x)));

    // Drifts: long tails down the wind with a sharper lee side.
    w.y += Lumps(w / 7.0) * 1.3;
    float drift = Lumps(w / float2(11.0, 3.6) + 5.0), more = Lumps(w / float2(5.0, 1.7) + 17.0);
    h += 0.62 * (1.0 - sqrt(drift * drift + 0.01)) * (0.6 + 0.4 * Lumps(p / 21.0)) + 0.13 * more;
    // Ripples cut by the wind.
    if (least < 0.3)
    {
        float cut = Lumps(w / float2(1.5, 0.33) + 31.0);
        h += 0.028 * (1.0 - sqrt(cut * cut + 0.006)) * saturate(0.6 + Lumps(p / 3.0));
    }
    if (least < 0.03)
        h += 0.0035 * Lumps(w / float2(0.11, 0.05)) + 0.0016 * Lumps(p / 0.021);

    // Footprints: two feet in turn, going away from the eye and bending to the left.
    if (least < 0.12)
    {
        float2 q = p - float2(0.35, 1.0);
        q.x += 0.02 * q.y * q.y;
        float step_ = clamp(floor(q.y / 0.68 + 0.5), 0.0, 17.0), side = fmod(step_, 2.0) * 2.0 - 1.0;
        float2 f = (q - float2(side * 0.13, step_ * 0.68)) / float2(0.062, 0.15);
        f.x += 0.18 * side * f.y * f.y;
        float d = pow(pow(abs(f.x), 2.6) + pow(abs(f.y), 2.6), 1.0 / 2.6) + 0.05 * Lumps(p / 0.03) + 0.05 * Lumps(p / 0.012 + 5.0);
        h += -0.085 * smoothstep(1.40, 0.55, d) + 0.004 * Lumps(p / 0.018) * smoothstep(1.4, 1.1, d) + 0.014 * smoothstep(2.1, 1.35, d) * smoothstep(0.95, 1.35, d) * (1.0 + Lumps(p / 0.04));
    }

    // Rocks stand out of it, with snow blown up against them.
    rock = 0.0;
    [loop] for (int k = 0; k < 5; k++)
    {
        float2 q = (p - ROCKS[k].xy) / ROCKS[k].z;
        float far = dot(q, q);
        if (far < 6.0)
        {
            q += 0.16 * float2(Lumps(q * 1.9 + k), Lumps(q * 1.9 + k + 40.0));
            float2 facet = floor(q * 1.7 + 0.35 * Lumps(q * 2.0)) ;
            float dome = 1.0 - pow(length(q), 2.6) + 0.10 * Lumps(q * 3.1 + 7.0) + 0.045 * Lumps(q * 8.0) + 0.09 * (Dice(facet + k).x - 0.5);
            if (least < 0.1) dome += 0.018 * Lumps(q * 21.0) + 0.009 * Lumps(q * 47.0);
            float top = -1.55 + dome * ROCKS[k].w;
            h += 0.13 * ROCKS[k].w * exp(-0.9 * far);
            if (top > h) { h = top; rock = 1.0; }
        }
    }
    return h;
}

float High(float2 p, float least) { float rock; return Ground(p, least, rock); }

float3 InBase(float3 p) { return float3(dot(p, stub_base[0].xyz), dot(p, stub_base[1].xyz), dot(p, stub_base[2].xyz)); }

static const float3 BLOCK_LOW[2] = { float3(-1.25, -2.05, -11.25), float3(-3.75, -2.05, -11.25) }, BLOCK_HIGH[2] = { float3(1.25, 0.45, -8.75), float3(-1.25, -0.80, -8.75) };

// Where a line from `p` first meets a block; less than nothing: nowhere.
float Blocks(float3 p, float3 d, out float3 n)
{
    float best = -1.0;
    n = 0.0;
    if (scene_what.z > 0.5)
        return best;
    float3 o = InBase(p), w = InBase(d), inv = 1.0 / (abs(w) < 1e-6 ? 1e-6 : w);
    [unroll] for (int k = 0; k < 2; k++)
    {
        float3 a = (BLOCK_LOW[k] - o) * inv, b = (BLOCK_HIGH[k] - o) * inv, lo = min(a, b), hi = max(a, b);
        float from = max(lo.x, max(lo.y, lo.z)), to = min(hi.x, min(hi.y, hi.z));
        if (from < to && from > 1e-4 && (best < 0.0 || from < best))
        {
            best = from;
            float3 face = step(lo.yzx, lo) * step(lo.zxy, lo) * -sign(w);
            n = normalize(face.x * stub_base[0].xyz + face.y * stub_base[1].xyz + face.z * stub_base[2].xyz);
        }
    }
    return best;
}

float face_up(float3 n) { return dot(n, stub_up.xyz); }
float2 Flat(float3 p) { return float2(dot(p, stub_east.xyz), dot(p, stub_north.xyz)); }

struct Surfaces
{
    float4 place : SV_Target0, fine : SV_Target1, look : SV_Target2, rest : SV_Target3;
    float depth : SV_Target4;
    float shadow : SV_Target5;
};

float4 VSFull(uint i : SV_VertexID) : SV_Position { return float4(float2((i << 1) & 2, i & 2) * float2(2, -2) + float2(-1, 1), 0, 1); }

float3 GroundWay(float2 p, float e)
{
    float2 s = 0.0;
    [loop] for (int k = 0; k < 4; k++)
    {
        float2 to = float2(k & 1, 1 - (k & 1)) * (k < 2 ? 1.0 : -1.0);
        s += to * High(p + to * e, e);
    }
    s /= 2.0 * e;
    return normalize(stub_up.xyz - s.x * stub_east.xyz - s.y * stub_north.xyz);
}

Surfaces PSScene(float4 at : SV_Position)
{
    Surfaces o = (Surfaces)0;
    float2 uv = at.xy / stub_eye.zw;
    float3 way = stub_ahead.xyz + stub_right.xyz * ((uv.x * 2.0 - 1.0) * stub_eye.x) + stub_above.xyz * ((1.0 - uv.y * 2.0) * stub_eye.y);
    float3 from = -stub_base[3].xyz;        // (the eye, from the base's middle)
    float3 blockWay;
    float t = 0.15, met = -1.0, block = Blocks(from, way, blockWay), pixel = 2.0 * stub_eye.y / stub_eye.w;

    [loop] for (int k = 0; k < 700 && t < 900.0; k++)
    {
        float3 p = from + way * t;
        float over = dot(p, stub_up.xyz) - High(Flat(p), max(pixel * t, 0.05));
        if (over < 0.0)
        {
            met = t;
            break;
        }
        if (block > 0.0 && t > block)
            break;
        t += max(over * 0.45, (t > 50.0 ? 0.006 : 0.0025) * t + 0.002);
    }
    if (met > 0.0)
    {
        float a = max(met * 0.97 - 0.05, 0.01), b = met + 0.02 + 0.004 * met;
        float least = max(pixel * met, 0.004);
        // (Again from a little before, with all that is on it.)
        [loop] for (int j = 0; j < 60; j++)
        {
            float3 p = from + way * a;
            float over = dot(p, stub_up.xyz) - High(Flat(p), least);
            if (over < 0.0 || a > b) break;
            a += max(over * 0.5, 0.0004 + 0.0006 * met);
        }
        float lo = max(a - 0.006 - 0.001 * met, 0.01) , hi = a;
        [loop] for (int i = 0; i < 12; i++)
        {
            float mid = 0.5 * (lo + hi);
            float3 p = from + way * mid;
            if (dot(p, stub_up.xyz) - High(Flat(p), least) < 0.0) hi = mid; else lo = mid;
        }
        met = hi;
    }
    bool onBlock = block > 0.0 && (met < 0.0 || block < met);
    if (onBlock) met = block;
    if (met < 0.0)
        return o;

    float3 p = from + way * met;
    float2 f = Flat(p);
    float rock = 0.0, wide = pixel * met;
    float3 n, face;
    float line_ = f.x - 1.1 * Lumps(float2(f.y / 6.0, 3.0)) - 0.4 * Lumps(float2(f.y / 1.7, 8.0)) - 0.3;
    float planets = scene_what.w > 0.5 ? 1.0 : saturate(line_ / 0.5 + 0.5 + 0.5 * Lumps(f / 0.21)) > 0.5 ? 1.0 : 0.0;
    if (onBlock)
    {
        n = face = blockWay;
        float3 q = InBase(p);
        float3 groove = abs(frac(q / 1.25 + 0.0) - 0.5) * 1.25;       // (panels, with a dark line round each)
        float3 on = abs(float3(dot(n, stub_base[0].xyz), dot(n, stub_base[1].xyz), dot(n, stub_base[2].xyz)));
        float edge = min(on.x > 0.5 ? 9.0 : 0.625 - groove.x, min(on.y > 0.5 ? 9.0 : 0.625 - groove.y, on.z > 0.5 ? 9.0 : 0.625 - groove.z));
        o.look = float4(lerp(float3(0.05, 0.055, 0.06), float3(0.30, 0.33, 0.37), smoothstep(0.010, 0.022, edge)), 0.25);
        o.rest = float4(0.45, 1.0, 0.0, 0.0);
        o.fine.w = 1.0;
    }
    else
    {
        Ground(f, 0.004, rock);
        if (scene_what.x > 0.5) rock = 1.0;
        face = GroundWay(f, max(wide * 1.2, 0.02));
        n = GroundWay(f, max(wide * 0.8, 0.003));
        // The game's own textures, as its ground has them: two metres across up to five metres off, then four times as large for four times as far; others from fifty metres. (From above only.)
        float slant = max(-dot(normalize(way), face), 0.08), step_ = max(log2(met / 5.0) * 0.5, 0.0), whole = floor(step_), next = smoothstep(0.7, 1.0, step_ - whole), near = saturate((65.0 - met) / 20.0);
        float2 size = 2.0 * exp2(2.0 * float2(whole, whole + 1.0));
        float2 fine = max(log2(wide / size * 2048.0 / slant) - 0.5, 0.0), a = f / size.x, b = f / size.y;
        float4 look, bump;
        if (rock < 0.5 || planets < 0.5 || scene_what.x > 0.5) { }
        else if (face_up(face) > 0.72 + 0.16 * Lumps(f / 0.13) + 0.08 * Lumps(f / 0.031)) rock = 0.0;       // (the planet's snow lies on its rocks too)
        if (rock > 0.5)
        {
            look = lerp(RockColour.SampleLevel(Round, a, fine.x), RockColour.SampleLevel(Round, b, fine.y), next);
            look.rgb = look.rgb * 1.7 + 0.015;
            bump = lerp(RockNormal.SampleLevel(Round, a, fine.x), RockNormal.SampleLevel(Round, b, fine.y), next);
        }
        else if (planets > 0.5)
        {
            look = lerp(lerp(SnowColour.SampleLevel(Round, a, fine.x), SnowColour.SampleLevel(Round, b, fine.y), next), SnowFarColour.SampleLevel(Round, f / 300.0, max(log2(wide / 300.0 * 2048.0 / slant) - 0.5, 0.0)), 1.0 - near);
            bump = lerp(lerp(SnowNormal.SampleLevel(Round, a, fine.x), SnowNormal.SampleLevel(Round, b, fine.y), next), SnowFarNormal.SampleLevel(Round, f / 300.0, max(log2(wide / 300.0 * 2048.0 / slant) - 0.5, 0.0)), 1.0 - near);
        }
        else
        {
            look = SoilColour.SampleLevel(Round, a, fine.x);
            bump = float4(0.5, 0.5, 1.0, 0.2);
        }
        float2 tip = (bump.xy * 2.0 - 1.0) * float2(-1.0, 1.0) / max(bump.z * 2.0 - 1.0, 0.3);
        n = normalize(n + (tip.x * stub_east.xyz + tip.y * stub_north.xyz) * (rock > 0.5 ? 0.8 : 0.7));
        o.look = float4(look.rgb, 0.0);
        o.fine.w = 3.0;
        o.rest = float4(rock > 0.5 ? 0.25 : bump.a * 0.8, 1.0, 0.0, rock > 0.5 ? 0.0 : planets);
        // (Our own ground under the snow and the planet's rocks on its side are told apart by who has laid what on them, in PSGame.)
        o.fine.w = planets > 0.5 || scene_what.x > 0.5 ? 4.0 : 3.0;
    }

    // Shade from the sky: how high the ground stands round about, at four distances.
    float here = dot(p, stub_up.xyz), shut = 0.0;
    float3 tilt = float3(dot(face, stub_east.xyz), dot(face, stub_north.xyz), dot(face, stub_up.xyz));
    if (!onBlock || tilt.z > 0.5)
    {
        float3 side;
        [loop] for (int d = 0; d < 8; d++)
        {
            float2 to;
            sincos((d + 0.37) * 0.7853982, to.y, to.x);
            float lean = -dot(to, tilt.xy) / max(tilt.z, 0.2), sinks = lean / sqrt(1.0 + lean * lean), top = sinks;
            [loop] for (int r = 0; r < 4 && !onBlock; r++)
            {
                float far = max(r == 0 ? 0.07 : r == 1 ? 0.2 : r == 2 ? 0.55 : 1.5, wide * 2.0);
                float up = High(f + to * far, max(wide, 0.025)) - here;
                top = max(top, up / sqrt(up * up + far * far) * saturate(1.5 - far * 0.35));
            }
            float3 out_ = normalize(to.x * stub_east.xyz + to.y * stub_north.xyz + 0.12 * stub_up.xyz);
            float wall = Blocks(p + face * 0.02, out_, side);
            if (wall > 0.0 && wall < 2.5) top = max(top, lerp(0.75, sinks, wall / 2.5));
            shut += saturate(top - sinks) / 8.0;
        }
    }
    o.rest.y = max(1.0 - 0.95 * shut, 0.12);

    // The shadow, as wide at its edge as the game's own maps make it.
    float lit = saturate(dot(face, scene_sun.xyz) * 60.0), s = 0.03;
    if (lit > 0.0)
    {
        float3 start = p + face * (0.004 + 0.4 * wide), aside = normalize(cross(scene_sun.xyz, stub_up.xyz)), above = cross(aside, scene_sun.xyz), side;
        float clear = 0.0;
        [loop] for (int j = 0; j < 9; j++)
        {
            float2 r = float2(j % 3 - 1, j / 3 - 1) / scene_sun.w;
            clear += Blocks(start, normalize(scene_sun.xyz + aside * r.x + above * r.y), side) > 0.0 ? 0.0 : 1.0 / 9.0;
        }
        [loop] for (int i = 0; i < 160 && s < 260.0 && lit > 0.001; i++)
        {
            float3 q = start + scene_sun.xyz * s;
            float over = dot(q, stub_up.xyz) - High(Flat(q), max(wide, 0.03 + 0.004 * s));
            lit = min(lit, smoothstep(-0.5, 0.5, over * scene_sun.w / (s + 0.25)));
            s += max(over * 0.5, 0.012 + 0.02 * s);
        }
        lit *= clear;
    }
    o.shadow = lit;
    // (The game's ground has no shape as small as a footprint: which way it lies at large is what the overlay is told, and the small shapes are in the way the surface itself turns.)
    if (!onBlock && rock < 0.5)
        face = GroundWay(f, 0.35);
    o.place = float4(face, met);
    o.fine.xyz = n;
    o.depth = scene_what.y / met;
    return o;
}
