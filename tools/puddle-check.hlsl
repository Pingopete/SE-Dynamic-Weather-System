// The made-up place of the check of puddles (LightCheck.Puddles.cs; not in the plugin's own drawing): a landing deck with a wide puddle, a base with lit windows, lamps on
// posts, a lander, hills and a sky with cloud. PSPlace lays it into pictures as the game lays its own; the game's lighting shader, as the plugin patches it, lights
// those; PSOver puts the lamps, all that glows, the haze and the sky over it.
cbuffer Place : register(b0)
{
    float4 eye;         // w: 1 by night
    float4 right_;      // w: the tangent of half the view's width
    float4 up_;         // w: of half its height
    float4 back_;       // w: the near plane
    float4 size;        // xy: the picture; z: a ship that goes by: how far along; w: 1 it is there
    float4 rings;       // as ws_ripples (Overlay.hlsli)
    float4 sun;         // w: how bright
    float4 roof;        // x: 1 a roof stands over a part of the puddle; y: 1 no puddle at all; z: for the timing: 1 the puddle covers the lower half of the view; w: for measuring: 1 the ground under the water is black, so that only what it mirrors is seen
};
#include "Ripples.hlsli"

float Hash1(float3 c) { uint h = asuint((int)c.x) * 73856093u ^ asuint((int)c.y) * 19349663u ^ asuint((int)c.z) * 83492791u; h ^= h >> 13; h *= 0x5bd1e995u; h ^= h >> 15; return (h & 0xffffffu) / 16777215.0; }
float Noise(float3 p)
{
    float3 i = floor(p), f = p - i;
    f = f * f * (3 - 2 * f);
    return lerp(lerp(lerp(Hash1(i), Hash1(i + float3(1, 0, 0)), f.x), lerp(Hash1(i + float3(0, 1, 0)), Hash1(i + float3(1, 1, 0)), f.x), f.y),
        lerp(lerp(Hash1(i + float3(0, 0, 1)), Hash1(i + float3(1, 0, 1)), f.x), lerp(Hash1(i + float3(0, 1, 1)), Hash1(i + float3(1, 1, 1)), f.x), f.y), f.z);
}
float Fbm(float3 p, int n) { float s = 0, a = 0.5; for (int k = 0; k < n; k++) { s += a * Noise(p); p = p * 2.03 + 17.1; a *= 0.5; } return s; }

struct Met { float t; float3 n; float3 at; uint kind; float3 box; };      // kind: 0 nothing, 1 deck, 2 grey ribbed wall, 3 orange, 4 bare steel, 5 lamp's head, 6 window, 7 ground, 8 yellow, 9 red light, 10 dark

struct Box { float3 low, high; uint kind; };
static const Box Boxes[] =
{
    { float3(-14, -0.6, -34), float3(14, 0, 8), 1 },
    // the base at the far end
    { float3(-11, 0, -33), float3(-1, 5, -24), 2 }, { float3(-9, 5, -33), float3(-3, 7.6, -26), 2 }, { float3(-1, 0, -33), float3(4, 3.2, -26), 3 }, { float3(4, 0, -33), float3(6.5, 12.5, -29), 2 },
    { float3(5.05, 12.5, -31.2), float3(5.25, 17, -31), 4 }, { float3(4.95, 17, -31.3), float3(5.35, 17.4, -30.9), 9 }, { float3(3.4, 13.2, -31.2), float3(6.9, 13.35, -31.05), 4 },
    { float3(-10, 1.6, -24.02), float3(-6.6, 3.1, -23.95), 6 }, { float3(-5.6, 1.6, -24.02), float3(-2.2, 3.1, -23.95), 6 }, { float3(4.6, 8.8, -29.02), float3(5.9, 10.2, -28.95), 6 }, { float3(0.2, 0, -26.05), float3(1.9, 2.3, -25.95), 10 },
    { float3(-11.3, 5, -33.2), float3(-0.7, 5.25, -23.7), 10 }, { float3(-8.9, 6.0, -26.02), float3(-7.1, 7.0, -25.95), 6 },
    // lamps on posts
    { float3(-7.06, 0, -10.06), float3(-6.94, 3.6, -9.94), 4 }, { float3(-7.2, 3.6, -10.25), float3(-6.8, 3.78, -9.75), 5 }, { float3(6.94, 0, -13.06), float3(7.06, 3.6, -12.94), 4 }, { float3(6.8, 3.6, -13.25), float3(7.2, 3.78, -12.75), 5 },
    { float3(-3.06, 0, -21.06), float3(-2.94, 3.6, -20.94), 4 }, { float3(-3.2, 3.6, -21.25), float3(-2.8, 3.78, -20.75), 5 },
    // boxes and a lander
    { float3(8.2, 0, -21), float3(10.7, 2.5, -18.5), 3 }, { float3(8.4, 2.5, -20.8), float3(10.4, 4.2, -18.8), 2 }, { float3(8.0, 0, -17.6), float3(9.25, 1.25, -16.35), 8 },
    { float3(-11.5, 1.1, -19), float3(-7.5, 3.1, -13), 2 }, { float3(-10.7, 3.1, -16), float3(-8.3, 4.1, -13.4), 6 }, { float3(-12.6, 1.4, -18.6), float3(-6.4, 1.8, -16.6), 3 }, { float3(-11.3, 0, -18.7), float3(-11.0, 1.1, -13.4), 4 }, { float3(-8.0, 0, -18.7), float3(-7.7, 1.1, -13.4), 4 },
    { float3(-7.44, 2.0, -14.4), float3(-7.40, 2.3, -14.1), 9 }, { float3(-10.2, 1.7, -12.98), float3(-8.8, 2.3, -12.9), 5 },
    // rails along the deck's far edge and its sides
    { float3(10, 1.0, -33.9), float3(14, 1.07, -33.83), 8 }, { float3(13.86, 1.0, -34), float3(13.93, 1.07, 8), 8 }, { float3(13.86, 0.5, -34), float3(13.93, 0.55, 8), 8 }, { float3(-13.93, 1.0, -34), float3(-13.86, 1.07, 8), 8 }, { float3(-13.93, 0.5, -34), float3(-13.86, 0.55, 8), 8 },
};
static const int BoxMany = 35;

bool Slab(float3 o, float3 inv, float3 low, float3 high, inout float best, out float3 n)
{
    float3 a = (low - o) * inv, b = (high - o) * inv, lo = min(a, b), hi = max(a, b);
    float s = max(lo.x, max(lo.y, lo.z)), e = min(hi.x, min(hi.y, hi.z));
    n = s == lo.x ? float3(-sign(inv.x), 0, 0) : s == lo.y ? float3(0, -sign(inv.y), 0) : float3(0, 0, -sign(inv.z));
    if (s > e || s <= 1e-3 || s >= best)
        return false;
    best = s;
    return true;
}

float Hill(float2 p)
{
    float far = length(p);
    return -4.0 + 3.0 * Noise(float3(p / 40, 1)) + smoothstep(120, 1500, far) * (Fbm(float3(p / 700, 3), 5) * 420 - 110) + smoothstep(1500, 4000, far) * (Fbm(float3(p / 1900, 9), 5) * 900 - 260);
}

Met Look(float3 o, float3 d, float most, bool hills)
{
    Met m = (Met)0;
    m.t = most;
    float3 inv = 1.0 / (abs(d) < 1e-6 ? 1e-6 : d), n;
    for (int k = 0; k < BoxMany; k++)
        if (Slab(o, inv, Boxes[k].low, Boxes[k].high, m.t, n))
        {
            m.n = n;
            m.kind = Boxes[k].kind;
            m.box = (Boxes[k].low + Boxes[k].high) * 0.5;
        }
    // (Posts of the rails, one each 2 m.)
    for (int side = -1; side <= 1; side += 2)
    {
        float t = (side * 13.9 - o.x) * inv.x;
        if (t > 0 && t < m.t)
        {
            float z = o.z + d.z * t, y = o.y + d.y * t, at = round(z / 2) * 2;
            if (y > 0 && y < 1.07 && z > -34 && z < 8 && Slab(o, inv, float3(side * 13.9 - 0.04, 0, at - 0.04), float3(side * 13.9 + 0.04, 1.05, at + 0.04), m.t, n)) { m.n = n; m.kind = 8; }
        }
    }
    if (roof.x > 0.5 && Slab(o, inv, float3(1.5, 3.4, -15), float3(12, 3.6, -5), m.t, n)) { m.n = n; m.kind = 10; }
    if (size.w > 0.5)
    {
        float3 at = float3(size.z, 5.5, -40);
        if (Slab(o, inv, at - float3(4, 1.3, 1.6), at + float3(4, 1.3, 1.6), m.t, n)) { m.n = n; m.kind = 3; }
        if (Slab(o, inv, at + float3(-4.6, 0.6, -0.6), at + float3(-3.8, 2.8, 0.6), m.t, n)) { m.n = n; m.kind = 2; }
        if (Slab(o, inv, at + float3(3.98, -0.6, -1), at + float3(4.05, 0.5, 1), m.t, n)) { m.n = n; m.kind = 5; }
    }
    [branch] if (hills)
    {
        float s = d.y < 0 ? max((o.y - 700) / -d.y, 0.5) : 0.5, was = 0;
        [loop] for (int j = 0; j < 220 && s < min(m.t, 9000); j++)
        {
            float3 p = o + d * s;
            float over = p.y - Hill(p.xz);
            if (over < 0)
            {
                float a = was, b = s;
                for (int r = 0; r < 9; r++) { float c = (a + b) * 0.5; float3 q = o + d * c; if (q.y < Hill(q.xz)) b = c; else a = c; }
                if (b < m.t)
                {
                    m.t = b;
                    float2 q = (o + d * b).xz;
                    float e = max(0.02 * b, 0.3);
                    m.n = normalize(float3(Hill(q - float2(e, 0)) - Hill(q + float2(e, 0)), 2 * e, Hill(q - float2(0, e)) - Hill(q + float2(0, e))));
                    m.kind = 7;
                }
                break;
            }
            if (d.y > 0 && p.y > 700)
                break;
            was = s;
            s += max(over * 0.45, 0.3 + s * 0.008);
        }
    }
    m.at = o + d * m.t;
    return m;
}

// The sky, as bright as it is seen.
float3 SkyOf(float3 d)
{
    bool night = eye.w > 0.5;
    float up = max(d.y, 0.0), near = saturate(dot(d, sun.xyz));
    float3 clear = night ? lerp(float3(0.0035, 0.0055, 0.011), float3(0.0014, 0.0024, 0.0060), saturate(up * 2)) : lerp(float3(0.75, 0.86, 1.0), float3(0.16, 0.32, 0.72), pow(saturate(up), 0.45)) * 1.3;
    clear += (night ? float3(0.02, 0.022, 0.03) : float3(1.0, 0.85, 0.6)) * (pow(near, 6) * 0.6 + pow(near, 60) * 1.4);
    // Two sheets of cloud.
    float3 col = clear;
    [unroll] for (int k = 0; k < 2; k++)
    {
        float2 p = d.xz / (up + (k ? 0.10 : 0.16)) * (k ? 0.9 : 1.7);
        float f = Fbm(float3(p * 1.4 + 3 * k, 5.0 + k * 7), 6), toSun = Fbm(float3((p + normalize(sun.xz) * 0.16) * 1.4 + 3 * k, 5.0 + k * 7), 4);
        float cover = smoothstep(k ? 0.40 : 0.50, k ? 0.66 : 0.70, f), thick = saturate((f - 0.45) * 3.5), lit = saturate(0.55 + (f - toSun) * 5.0) * (1 - 0.55 * thick);
        float3 cloud = night ? lerp(float3(0.0030, 0.0036, 0.0050), float3(0.016, 0.019, 0.026), lit) : lerp(float3(0.34, 0.38, 0.45), float3(1.75, 1.62, 1.45), lit);
        col = lerp(col, cloud, cover * smoothstep(0.0, 0.05, up + 0.01) * 0.94);
    }
    if (night)
    {
        float3 s = d * 220;
        float star = Hash1(floor(s));
        col += step(0.9975, star) * saturate(1 - 2.2 * length(frac(s) - 0.5)) * 0.10 * saturate(1 - 60 * (dot(col, 0.33) - 0.003));
    }
    float3 low = night ? float3(0.0045, 0.0058, 0.0085) : float3(0.86, 0.90, 0.97);
    return lerp(low, col, smoothstep(-0.02, 0.10, d.y));
}

float3 RayOf(float2 uv) { return right_.xyz * ((2 * uv.x - 1) * right_.w) + up_.xyz * ((1 - 2 * uv.y) * up_.w) - back_.xyz; }

float Water(float3 at)
{
    if (roof.y > 0.5)
        return 0;
    // (As the plugin has its hollows, Overlay.hlsli, and one of them large.)
    float hollows = 0.65 * Noise(at / 3.2 + float3(3, 0, 1)) + 0.35 * Noise(at / 0.8);
    float in1 = 1 - smoothstep(0.7, 1.0, length((at.xz - float2(0.0, -5.6)) / float2(9.5, 8.4)));
    return smoothstep(0.5, 0.55, hollows * 0.35 + in1 * 0.62);
}

float Kept(float3 at) { return roof.x > 0.5 ? 1 - smoothstep(1.2, 1.5, at.x) * smoothstep(12.3, 12, at.x) * smoothstep(-15.3, -15, at.z) * smoothstep(-4.7, -5, at.z) : 1; }

struct Laid { float depth : SV_Target0; float4 colour : SV_Target1; float4 normal : SV_Target2; float4 more : SV_Target3; float sunlit : SV_Target4; };

float2 Packed(float3 n)
{
    float3 v = float3(dot(n, right_.xyz), dot(n, up_.xyz), dot(n, back_.xyz));
    return v.xy / sqrt(max(v.z, -0.999) * 8 + 8) + 0.5;
}

Laid PSPlace(float4 pos : SV_Position, float2 uv : TEXCOORD0)
{
    Laid o = (Laid)0;
    float3 way = RayOf(uv);
    float len = length(way);
    way /= len;
    Met m = Look(eye.xyz, way, 9000, true);
    if (m.kind == 0)
        return o;
    float pixel = m.t * 2 * up_.w / size.y;
    float3 c = 0.2, n = m.n, p = m.at;
    float gloss = 0.35, metal = 0, wear = Fbm(p * 1.7, 4), fine = 1 / (1 + pow(pixel / 0.01, 2));
    float2 face = abs(n.y) > 0.5 ? p.xz : abs(n.x) > 0.5 ? p.zy : p.xy;
    if (m.kind == 1 || m.kind == 4)
    {
        c = lerp(0.055, 0.095, wear) * float3(1, 0.99, 0.96);
        float2 cell = frac(face / 2.5) * 2.5, off = min(cell, 2.5 - cell);
        float line_ = min(off.x, off.y);
        c *= lerp(0.35, 1, smoothstep(0.008, 0.02 + pixel, line_));
        float2 bolt = abs(off - 0.14);
        c *= lerp(1, 0.6, fine * smoothstep(0.03, 0.02, length(bolt)));
        gloss = lerp(0.4, 0.6, wear);
        if (abs(p.x) > 10.6 && abs(p.x) < 10.85 && m.kind == 1) c = float3(0.62, 0.40, 0.03) * (0.7 + 0.3 * wear);
    }
    else if (m.kind == 2 || m.kind == 3)
    {
        c = m.kind == 3 ? float3(0.62, 0.22, 0.02) : float3(0.155, 0.16, 0.165);
        float rib = face.y / 0.25, lean = sin(rib * 6.2832) / (1 + pow(pixel / 0.06, 2));
        c *= (0.75 + 0.3 * wear) * (1 + 0.22 * lean);
        if (abs(n.y) < 0.5) n = normalize(n + float3(0, 0.35 * lean, 0));
        gloss = 0.5;
    }
    else if (m.kind == 8) c = float3(0.60, 0.42, 0.03);
    else if (m.kind == 10) c = 0.035;
    else if (m.kind == 6) { c = 0.03; gloss = 0.8; }
    else if (m.kind == 7)
    {
        float g = Fbm(p * 0.35, 5), tall = saturate((p.y - 60) / 200);
        c = lerp(lerp(float3(0.10, 0.095, 0.028), float3(0.19, 0.155, 0.05), g), float3(0.13, 0.125, 0.12), saturate(tall + (1 - n.y) * 3));
        gloss = 0.15;
    }

    // Wet all over by the rain, and the puddle.
    if (m.kind == 1 && n.y > 0.5)
    {
        float water = roof.z > 0.5 ? 1 : Water(p);
        c *= lerp(0.6, 0.6 * 0.85, water) * (1 - water * roof.w);
        gloss = lerp(max(gloss, 0.53), 0.96, water);
        n = normalize(lerp(n, float3(0, 1, 0), water * 0.97));
        [branch] if (rings.x > 0 && water > 0.02)
        {
            // (Word for word what WS_RainRings does, on a deck that lies level.)
            float3 rel = p - eye.xyz;
            float rain = saturate(rings.y) * Kept(p), far = length(rel), across = far * 2 * up_.w / size.y;
            gloss -= WS_RIP_GLOSS * saturate(rain * 8) * smoothstep(0.5, 0.9, water);
            [branch] if (across <= 0.02 && rain > 0.02)
            {
                float2 seen = rel.xz / max(abs(rel.y), 0.02 * far);
                float2 lean = WS_RippleLean(p.xz, rings.z, rain, min((uint)(rings.w + 0.5), 2u), seen * across, across);
                n = normalize(n - float3(lean.x, 0, lean.y) * (rings.x * water));
            }
        }
    }

    o.depth = back_.w * len / m.t;
    o.colour = float4(c, 0);
    o.normal = float4(Packed(n), 1, 0);
    o.more = float4(metal, gloss, 0, 1);
    float ndl = dot(m.n, sun.xyz);
    o.sunlit = ndl > 0 && sun.w > 0 ? (Look(p + m.n * 0.004, sun.xyz, 400, false).kind ? 0 : 1) : 0;
    return o;
}

Texture2D<float> Depth : register(t0);
Texture2D<float4> Colour : register(t1);
Texture2D<float4> Normal : register(t2);
Texture2D<float4> More : register(t3);
Texture2D<float3> Lit : register(t4);

static const float4 Lamps[] = { float4(-7, 3.58, -10, 9), float4(7, 3.58, -13, 9), float4(-3, 3.58, -21, 9), float4(-9.5, 1.95, -12.7, 5), float4(-7.3, 2.15, -14.25, 1.2), float4(5.15, 17.2, -31.1, 2) };
static const float3 Hues[] = { float3(1, 0.80, 0.55), float3(0.72, 0.86, 1.0), float3(1, 0.80, 0.55), float3(0.8, 0.9, 1.0), float3(1, 0.05, 0.03), float3(1, 0.05, 0.03) };

float3 PSOver(float4 pos : SV_Position, float2 uv : TEXCOORD0) : SV_Target0
{
    int3 at = int3(pos.xy, 0);
    float3 way = RayOf(uv);
    float len = length(way), depth = Depth.Load(at);
    way /= len;
    if (depth <= 0)
        return SkyOf(way);
    float far = back_.w * len / depth;
    float3 p = eye.xyz + way * far, lit = Lit.Load(at), albedo = Colour.Load(at).rgb;
    float2 e = Normal.Load(at).xy * 4 - 2;
    float ff = dot(e, e);
    float3 v = float3(e * sqrt(1 - ff / 4), 1 - ff / 2), n = normalize(right_.xyz * v.x + up_.xyz * v.y + back_.xyz * v.z);
    float gloss = More.Load(at).g, a = max((1 - gloss) * (1 - gloss), 0.002), nv = saturate(abs(dot(n, way))) + 1e-4;
    bool night = eye.w > 0.5;
    // The lamps, with what they glint in.
    [branch] if (far < 200)
        for (int k = 0; k < 6; k++)
        {
            float3 to = Lamps[k].xyz - p;
            float d2 = dot(to, to), d = sqrt(d2), nl;
            to /= d;
            nl = dot(n, to);
            if (nl <= 0 || (k < 3 && to.y < 0.12))
                continue;
            float3 h = normalize(to - way);
            float nh = saturate(dot(n, h)), vh = saturate(-dot(way, h)), q = nh * nh * (a * a - 1) + 1, D = a * a / (3.14159 * q * q), kk = a * 0.5;
            float G = 1 / ((nl * (1 - kk) + kk) * (nv * (1 - kk) + kk) * 4), F = 0.04 + 0.96 * pow(1 - vh, 5);
            float3 power = Hues[k] * (Lamps[k].w * (night ? 0.55 : 0.25) / (d2 + 0.05));
            float blocked = Look(p + n * 0.01, to, d - 0.35, false).kind ? 0 : 1;
            lit += power * nl * blocked * (albedo / 3.14159 + min(D * G * F, 60));
        }
    // What glows of itself.
    Met m = Look(eye.xyz, way, far * 1.001 + 0.01, false);
    if (m.kind == 5) lit = m.n.y > 0.5 ? lit : (night ? 7 : 4.5) * (m.box.x > 5 || m.box.x < -8 ? float3(0.72, 0.86, 1) : float3(1, 0.8, 0.55));
    if (m.kind == 6) lit += (night ? 0.35 : 0.22) * float3(1, 0.72, 0.38) * (0.6 + 0.4 * step(0.08, frac((m.at.x + m.at.z) / 0.85)));
    if (m.kind == 9) lit = float3(3.5, 0.12, 0.08);
    // Haze.
    float3 haze = night ? float3(0.0045, 0.0058, 0.0085) : float3(0.80, 0.86, 0.95);
    return lerp(haze, lit, exp(-far / 2600.0));
}

// The sky by direction, for what lies beyond the picture's edge (Sky.PSProbe's in the plugin), with the ground under it.
float4 PSProbe(float4 pos : SV_Position, float2 uv : TEXCOORD0) : SV_Target0
{
    float lon = (uv.x - 0.5) * 6.2831853, lat = (0.5 - uv.y) * 3.1415927;
    float3 d = float3(cos(lat) * cos(lon), sin(lat), cos(lat) * sin(lon));
    return float4(d.y > 0 ? SkyOf(d) : eye.w > 0.5 ? 0.0012 : float3(0.12, 0.11, 0.07), 1);
}

// Only the rings, over the lower half of a picture: what they cost by themselves (roof.w: how much of it all is worked out; 0 nothing but the place).
Texture2D<float4> Before : register(t5);
float4 PSRings(float4 pos : SV_Position, float2 uv : TEXCOORD0) : SV_Target0
{
    float3 way = RayOf(uv), p;
    float4 out_ = Before.Load(int3(pos.xy, 0));
    if (way.y > -1e-4)
        return out_;
    way = normalize(way);
    p = eye.xyz + way * (eye.y / -way.y);
    float3 n = float3(0, 1, 0), rel = p - eye.xyz;
    float gloss = 0.96;
    [branch] if (rings.x > 0)
    {
        float rain = saturate(rings.y), far = length(rel), across = far * 2 * up_.w / size.y;
        gloss -= WS_RIP_GLOSS * saturate(rain * 8);
        [branch] if (across <= 0.02)
        {
            float2 seen = rel.xz / max(abs(rel.y), 0.02 * far);
            float2 lean = WS_RippleLean(p.xz, rings.z, rain, min((uint)(rings.w + 0.5), 2u), seen * across, across);
            n = normalize(n - float3(lean.x, 0, lean.y) * rings.x);
        }
    }
    return float4(Packed(n), gloss, 1) + out_ * 1e-6;
}

struct Corner { float4 p : SV_Position; float2 uv : TEXCOORD0; };
Corner VSWhole(uint i : SV_VertexID) { Corner v; v.uv = float2((i << 1) & 2, i & 2); v.p = float4(v.uv * float2(2, -2) + float2(-1, 1), 0, 1); return v; }
