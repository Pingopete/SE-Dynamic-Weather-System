// The made-up place of the check of puddle edges (LightCheck.Edges.cs; not in the plugin's own drawing): a landing deck or open ground under a base, lamps, hills and a sky, after the one of the
// check of what puddles mirror. The ground near by has pictures of the game's own on it (colour, normal, gloss, ao), and the water on it is laid by the plugin's own PuddleShore.hlsli, with round it
// what WS_Apply (Overlay.hlsli) does. PSPlace lays it into pictures as the game lays its own; the game's lighting shader, as the plugin patches it, lights those; PSOver puts the lamps, all that
// glows, the haze and the sky over it.
cbuffer Place : register(b0)
{
    float4 eye;         // w: 0 day under cloud, 1 night, 2 sunset
    float4 right_;      // w: the tangent of half the view's width
    float4 up_;         // w: of half its height
    float4 back_;       // w: the near plane
    float4 size;        // xy: the picture; z: 1 the ground is land, 0 a deck; w: how many metres the ground's pictures are wide
    float4 sun;         // w: how bright
    float4 water;       // x: how wet; y: how much of the rain and wind gets here; z: 1 only the lay of the unevenness is shown; w: the ground's colour times this
    float4 shift;       // xyz: what is added to a place for the water's sums; w: 1 a dark roof stands over a part of it
    float4 ship;        // x: how wide a block of the deck is, metres; yz: the way the deck's own first axis runs over it; w: how far the deck leans against what is level, as the sine
};
cbuffer Shore : register(b1)
{
    float4 ws_wet;
    float4 ws_wet2;
    float4 ws_shore;
    float4 ws_shoreAt[8];
    float4 ws_shoreGone[8];
    float4 ws_shoreWind[2];
    float4 ws_shoreGust[4];
};
#define LAND (size.z > 0.5)
SamplerState Smooth : register(s0);
SamplerState Tiled : register(s4);
SamplerState WS_WaterSampler : register(s12);
Texture2D<float4> GroundColour : register(t8);
Texture2D<float4> GroundNormal : register(t9);
Texture2D<float4> GroundMore : register(t10);

// ---- what PuddleShore.hlsli needs of the game and of Overlay.hlsli ----
struct FrameEnvironment { float4x4 view_projection_matrix; };
struct FrameScreen { float2 resolution; };
struct FrameAll { FrameEnvironment Environment; FrameScreen Screen; };
static FrameAll frame_;
struct WS_EntryHere { float4 row0; };
static WS_EntryHere ws_entries[1];
#define SHIP_ENTRY ws_entries[0].row0 = float4(1.0 / ship.x, 0, 0, 0)
#define SHIP_UP normalize(float3(ship.w, sqrt(1.0 - ship.w * ship.w), 0))
struct MaterialOutputInterface { float3 base_color; float3 normal; float gloss; float metalness; float ao; float emissive; };
void WS_RainFrame(float3 camRel, bool terrain, out float3 pos, out float3 ax, out float3 ay, out float3 az, out int index)
{
    ax = float3(1, 0, 0); ay = float3(0, 1, 0); az = float3(0, 0, 1);
    if (!terrain) { ax = float3(ship.y, 0, ship.z); az = float3(-ship.z, 0, ship.y); }
    pos = float3(dot(camRel + eye.xyz, ax), camRel.y + eye.y, dot(camRel + eye.xyz, az)) + shift.xyz;
    index = terrain ? -1 : 0;
}
//WS_HASH
#ifndef TREAD
#define TREAD false    // the ground is the floor with a tread, of which only a corner without the mark of WS_DECK_TREAD is drawn
#endif
#ifndef METAL
#define METAL 0.3      // how much of its metalness the ground is drawn with
#endif
#include "PuddleShore.hlsli"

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
    for (int k = LAND ? 1 : 0; k < BoxMany; k++)
        if (Slab(o, inv, Boxes[k].low, Boxes[k].high, m.t, n))
        {
            m.n = n;
            m.kind = Boxes[k].kind;
            m.box = (Boxes[k].low + Boxes[k].high) * 0.5;
        }
    [branch] if (shift.w > 0.5)
    {
        static const float3 Roof[] = { float3(-5, 2.9, -9), float3(6, 3.15, -1.5), float3(-5, 0, -9), float3(-4.8, 2.9, -8.8), float3(5.8, 0, -9), float3(6, 2.9, -8.8), float3(-5, 0, -1.7), float3(-4.8, 2.9, -1.5), float3(5.8, 0, -1.7), float3(6, 2.9, -1.5) };
        for (int r = 0; r < 5; r++)
            if (Slab(o, inv, Roof[r * 2], Roof[r * 2 + 1], m.t, n)) { m.n = n; m.kind = 10; m.box = 0; }
    }
    // (Posts of the rails, one each 2 m.)
    for (int side = LAND ? 3 : -1; side <= 1; side += 2)
    {
        float t = (side * 13.9 - o.x) * inv.x;
        if (t > 0 && t < m.t)
        {
            float z = o.z + d.z * t, y = o.y + d.y * t, at = round(z / 2) * 2;
            if (y > 0 && y < 1.07 && z > -34 && z < 8 && Slab(o, inv, float3(side * 13.9 - 0.04, 0, at - 0.04), float3(side * 13.9 + 0.04, 1.05, at + 0.04), m.t, n)) { m.n = n; m.kind = 8; }
        }
    }
    if (LAND && d.y < 0 && o.y / -d.y < m.t) { m.t = o.y / -d.y; m.n = float3(0, 1, 0); m.kind = 1; }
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
    int hour = (int)(eye.w + 0.5);
    float up = max(d.y, 0.0), near = saturate(dot(d, sun.xyz));
    float3 clear, low;
    if (hour == 1) { clear = lerp(float3(0.0035, 0.0055, 0.011), float3(0.0014, 0.0024, 0.0060), saturate(up * 2)); clear += float3(0.02, 0.022, 0.03) * (pow(near, 6) * 0.6 + pow(near, 60) * 1.4); low = float3(0.0045, 0.0058, 0.0085); }
    else if (hour == 2)
    {
        float round = 0.5 + 0.5 * dot(normalize(d.xz + 1e-5), normalize(sun.xz));
        clear = lerp(lerp(float3(0.34, 0.26, 0.30), float3(1.05, 0.50, 0.20), round * round), float3(0.10, 0.15, 0.30), pow(saturate(up), 0.42));
        clear += float3(1.6, 0.75, 0.28) * (pow(near, 8) * 0.5 + pow(near, 90) * 2.0);
        low = lerp(float3(0.34, 0.27, 0.32), float3(1.10, 0.52, 0.22), round * round);
    }
    else { clear = float3(1.05, 1.08, 1.12); low = float3(0.72, 0.75, 0.80); }
    float3 col = clear;
    [unroll] for (int k = 0; k < 2; k++)
    {
        float2 p = d.xz / (up + (k ? 0.10 : 0.16)) * (k ? 0.9 : 1.7);
        float f = Fbm(float3(p * 1.4 + 3 * k, 5.0 + k * 7), 6), toSun = Fbm(float3((p + normalize(sun.xz) * 0.16) * 1.4 + 3 * k, 5.0 + k * 7), 4);
        float cover = smoothstep(k ? 0.40 : 0.50, k ? 0.66 : 0.70, f), thick = saturate((f - 0.45) * 3.5), lit = saturate(0.55 + (f - toSun) * 5.0) * (1 - 0.55 * thick);
        float3 cloud;
        if (hour == 1) cloud = lerp(float3(0.0030, 0.0036, 0.0050), float3(0.016, 0.019, 0.026), lit);
        else if (hour == 2) cloud = lerp(float3(0.13, 0.12, 0.17), float3(1.10, 0.52, 0.30), lit * lit);
        else { cloud = lerp(float3(0.42, 0.45, 0.50), float3(0.98, 0.99, 1.0), lit); cover = saturate(cover * 0.9 + 0.1); }
        col = lerp(col, cloud, cover * smoothstep(0.0, 0.05, up + 0.01) * 0.94);
    }
    if (hour == 1)
    {
        float3 s = d * 220;
        float star = Hash1(floor(s));
        col += step(0.9975, star) * saturate(1 - 2.2 * length(frac(s) - 0.5)) * 0.10 * saturate(1 - 60 * (dot(col, 0.33) - 0.003));
    }
    return lerp(low, col, smoothstep(-0.02, 0.10, d.y));
}

float3 RayOf(float2 uv) { return right_.xyz * ((2 * uv.x - 1) * right_.w) + up_.xyz * ((1 - 2 * uv.y) * up_.w) - back_.xyz; }

struct Laid { float depth : SV_Target0; float4 colour : SV_Target1; float4 normal : SV_Target2; float4 more : SV_Target3; float sunlit : SV_Target4; };

float2 Packed(float3 n)
{
    float3 v = float3(dot(n, right_.xyz), dot(n, up_.xyz), dot(n, back_.xyz));
    return v.xy / sqrt(max(v.z, -0.999) * 8 + 8) + 0.5;
}

Laid PSPlace(float4 pos : SV_Position, float2 uv : TEXCOORD0)
{
    Laid o = (Laid)0;
    frame_.Screen.resolution = size.xy;
    frame_.Environment.view_projection_matrix = float4x4(right_.x / right_.w, up_.x / up_.w, 0, -back_.x, right_.y / right_.w, up_.y / up_.w, 0, -back_.y, right_.z / right_.w, up_.z / up_.w, 0, -back_.z, 0, 0, back_.w, 0);
    float3 way = RayOf(uv);
    float len = length(way);
    way /= len;
    Met m = Look(eye.xyz, way, 9000, true);
    float pixel = m.t * 2 * up_.w / size.y;
    float3 c = 0.2, n = m.n, p = m.at;
    float gloss = 0.35, metal = 0, bare = 0, ao = 1, wear = Fbm(p * 1.7, 4);
    float2 face = abs(n.y) > 0.5 ? p.xz : abs(n.x) > 0.5 ? p.zy : p.xy, across = float2(dot(p.xz, ship.yz), dot(p.xz, float2(-ship.z, ship.y))) / size.w;
    bool floor_ = m.kind == 1 && n.y > 0.5;
    // (How the pictures of the ground shrink is worked out, not asked of the neighbouring pixels, which may show something else.)
    float3 stepX = right_.xyz * (2 * right_.w / size.x) * (m.t / len), stepY = up_.xyz * (-2 * up_.w / size.y) * (m.t / len);
    stepX -= way * (stepX.y / min(way.y, -1e-3));
    stepY -= way * (stepY.y / min(way.y, -1e-3));
    [branch] if (floor_)
    {
        float2 gx = float2(dot(stepX.xz, ship.yz), dot(stepX.xz, float2(-ship.z, ship.y))) / size.w, gy = float2(dot(stepY.xz, ship.yz), dot(stepY.xz, float2(-ship.z, ship.y))) / size.w;
        float4 cm = GroundColour.SampleGrad(Tiled, across, gx, gy), ng = GroundNormal.SampleGrad(Tiled, across, gx, gy), add = GroundMore.SampleGrad(Tiled, across, gx, gy);
        c = cm.rgb * (LAND ? 1 : 0.62) * water.w;
        bare = cm.a;
        metal = LAND ? 0 : cm.a * METAL;
        float3 q = ng.xyz * 2 - 1;
        n = normalize(float3(q.x * ship.y + q.y * ship.z, max(q.z, 0.05), q.x * ship.z - q.y * ship.y));      // (the pictures have green up)
        gloss = ng.a;
        ao = add.r;
    }
    else if (m.kind == 1 || m.kind == 4) { c = 0.2; }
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

    // What WS_Apply does with rain on it (without drops, and lying dead level).
    [branch] if (floor_)
    {
        // (Under the roof: dry from half a metre in, on the side the wind comes from, and shut in.)
        float2 under = min(p.xz - float2(-5, -9), float2(6, -1.5) - p.xz);
        float covered = shift.w > 0.5 ? smoothstep(0.1, 0.9, min(under.x, under.y)) : 0, lets = 1 - covered * saturate(shift.w - 1);
        float wet = water.x * lets, dryGloss = gloss, dryAo = ao;
        MaterialOutputInterface made;
        made.metalness = LAND ? 0 : bare; made.ao = ao; made.emissive = 0; made.normal = n;
        made.base_color = c * lerp(1, 0.6, wet * (1 - metal));
        made.gloss = lerp(gloss, max(gloss, lerp(0.35, 0.86, saturate(ws_wet2.z))), wet);
        float3 camRel = p - eye.xyz, up = float3(0, 1, 0), level = SHIP_UP;
        SHIP_ENTRY;
        [branch] if (ws_shore.w > 0.5)
        {
            float held = 0;
            [branch] if (water.z > 0.5)
            {
                // (Only what the surface tells of its own height, light for high; or ours.)
                float has;
                float own = WS_OwnUneven(n, up, normalize(float3(0.8, 0, 0.6)), dryAo, LAND, 0.004, has);
                made.base_color = (own * 0.5 + 0.5) * 0.3;
                made.gloss = 0;
                made.normal = up;
            }
            else
            {
#ifdef WS_DECK_ASKS
                WS_ownGloss = GroundNormal.SampleLevel(Tiled, across, 15.0).w;
#ifdef WS_DECK_TREAD
                WS_ownTread = TREAD || WS_DECK_TREAD(GroundNormal, Tiled, WS_DECK_MARK);
#endif
                [branch] if (WS_ownGloss <= WS_DECK_GLOSS) WS_ownMetal = GroundColour.SampleLevel(Tiled, across, 15.0).w;
#endif
                WS_Shore(camRel, up, n, level, LAND, saturate((dot(up, level) - 0.9945) / 0.004), wet, water.y * lets, dryGloss, dryAo, false, held, made);
            }
        }
        else
        {
            float lumps = ws_wet2.w > 0.5 ? clamp(round(80.0 / max(ws_wet2.x, 0.05)), 4.0, 640.0) : 80.0;
            float3 at = p + shift.xyz;
            float hollows = 0.65 * WS_Noise(at * (lumps / 256.0), lumps) + 0.35 * WS_Noise(at * (lumps / 64.0), lumps * 4.0);
            float fills = lerp(0.86, lerp(0.86, 0.2, saturate(ws_wet2.y)), saturate(wet * ws_wet.y)), puddle = smoothstep(fills, fills + 0.05, hollows);
            made.base_color *= lerp(1.0, LAND ? 0.55 : 0.85, puddle);
            made.gloss = lerp(made.gloss, 0.96, puddle);
            made.normal = normalize(lerp(made.normal, up, puddle * 0.97));
            made.ao = lerp(made.ao, 1.0, puddle * 0.5);
        }
        c = made.base_color; gloss = made.gloss; n = made.normal; ao = made.ao * lerp(1, 0.3, covered);
    }
    if (m.kind == 0)
        return o;

    o.depth = back_.w * len / m.t;
    o.colour = float4(c, 0);
    o.normal = float4(Packed(n), 1, 0);
    o.more = float4(metal, gloss, 0, ao);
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
    bool night = eye.w > 0.5 && eye.w < 1.5;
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
            float3 power = Hues[k] * (Lamps[k].w * (night ? 0.55 : eye.w > 1.5 ? 0.4 : 0.05) / (d2 + 0.05));
            float blocked = Look(p + n * 0.01, to, d - 0.35, false).kind ? 0 : 1;
            lit += power * nl * blocked * (albedo / 3.14159 + min(D * G * F, 60));
        }
    // What glows of itself.
    Met m = Look(eye.xyz, way, far * 1.001 + 0.01, false);
    if (m.kind == 5) lit = m.n.y > 0.5 ? lit : (night ? 7 : 4.5) * (m.box.x > 5 || m.box.x < -8 ? float3(0.72, 0.86, 1) : float3(1, 0.8, 0.55));
    if (m.kind == 6) lit += (night ? 0.35 : 0.22) * float3(1, 0.72, 0.38) * (0.6 + 0.4 * step(0.08, frac((m.at.x + m.at.z) / 0.85)));
    if (m.kind == 9) lit = float3(3.5, 0.12, 0.08);
    // Haze.
    float3 haze = night ? float3(0.0045, 0.0058, 0.0085) : eye.w > 1.5 ? float3(0.5, 0.33, 0.27) : float3(0.72, 0.75, 0.80);
    return lerp(haze, lit, exp(-far / 2600.0));
}

// The sky by direction, for what lies beyond the picture's edge (Sky.PSProbe's in the plugin), with the ground under it.
float4 PSProbe(float4 pos : SV_Position, float2 uv : TEXCOORD0) : SV_Target0
{
    float lon = (uv.x - 0.5) * 6.2831853, lat = (0.5 - uv.y) * 3.1415927;
    float3 d = float3(cos(lat) * cos(lon), sin(lat), cos(lat) * sin(lon));
    return float4(d.y > 0 ? SkyOf(d) : eye.w > 1.5 ? float3(0.05, 0.035, 0.03) : eye.w > 0.5 ? 0.0012 : float3(0.12, 0.11, 0.07), 1);
}

// Only what is worked out for puddles, over the lower part of a picture, on what PSPlace laid: water.z: 0 today's or ours, as ws_shore says; 2 none of it, for what reading and writing it takes.
float4 PSCost(float4 pos : SV_Position, float2 uv : TEXCOORD0) : SV_Target0
{
    frame_.Screen.resolution = size.xy;
    frame_.Environment.view_projection_matrix = float4x4(right_.x / right_.w, up_.x / up_.w, 0, -back_.x, right_.y / right_.w, up_.y / up_.w, 0, -back_.y, right_.z / right_.w, up_.z / up_.w, 0, -back_.z, 0, 0, back_.w, 0);
    float3 way = RayOf(uv), up = float3(0, 1, 0);
    int3 at = int3(pos.xy, 0);
    if (way.y > -1e-3)
        return 0;
    float3 camRel = way * (eye.y / -way.y), n = normalize(GroundNormal.Load(int3(at.xy & 1023, 0)).xzy * 2 - 1);
    SHIP_ENTRY;
    MaterialOutputInterface made;
    made.metalness = LAND ? 0 : 0.4; made.ao = 1; made.emissive = 0; made.normal = n; made.base_color = 0.2; made.gloss = 0.53;
    [branch] if (water.z < 1.5)
    {
        [branch] if (ws_shore.w > 0.5)
        {
            float held = 0;
#ifdef WS_DECK_ASKS
            WS_ownGloss = GroundNormal.SampleLevel(Tiled, camRel.xz, 15.0).w;
#ifdef WS_DECK_TREAD
            WS_ownTread = TREAD || WS_DECK_TREAD(GroundNormal, Tiled, WS_DECK_MARK);
#endif
            [branch] if (WS_ownGloss <= WS_DECK_GLOSS) WS_ownMetal = GroundColour.SampleLevel(Tiled, camRel.xz, 15.0).w;
#endif
            WS_Shore(camRel, up, n, up, LAND, 1.0, water.x, water.y, LAND ? 0.4 : 0.47, 1, false, held, made);
        }
        else
        {
            float lumps = ws_wet2.w > 0.5 ? clamp(round(80.0 / max(ws_wet2.x, 0.05)), 4.0, 640.0) : 80.0;
            float3 place = camRel + eye.xyz + shift.xyz;
            float hollows = 0.65 * WS_Noise(place * (lumps / 256.0), lumps) + 0.35 * WS_Noise(place * (lumps / 64.0), lumps * 4.0);
            float fills = lerp(0.86, lerp(0.86, 0.2, saturate(ws_wet2.y)), saturate(water.x * ws_wet.y)), puddle = smoothstep(fills, fills + 0.05, hollows);
            made.base_color *= lerp(1.0, LAND ? 0.55 : 0.85, puddle);
            made.gloss = lerp(made.gloss, 0.96, puddle);
            made.normal = normalize(lerp(made.normal, up, puddle * 0.97));
            made.ao = lerp(made.ao, 1.0, puddle * 0.5);
        }
    }
    return float4(Packed(made.normal), made.gloss, made.base_color.x + made.ao * 0.01);
}

struct Corner { float4 p : SV_Position; float2 uv : TEXCOORD0; };
Corner VSWhole(uint i : SV_VertexID) { Corner v; v.uv = float2((i << 1) & 2, i & 2); v.p = float4(v.uv * float2(2, -2) + float2(-1, 1), 0, 1); return v; }
