// 3D snow, prints and drifts, outside the game only (SnowDeepPrintsCheck.cs): the finished heights and the blocks looked at along rays, by a plain light. Not the sheet as the game will draw it.
#include "SnowDeep.hlsli"
#include "FallShadow.hlsl"
cbuffer Look : register(b1) { float4 v_sun; float4 v_what; };       // xyz the way to it; v_what.x: 1 = seen from above, metres across in y

float High(float2 p, float t)
{
    float slice = clamp(log2(max(t, 0.005) / SNOW_FINEST), 0.0, 6.99);
    float2 d = abs(p - s_eye.xy);
    slice = max(slice, max(ceil(log2(max(max(d.x, d.y), 0.001) / (0.45 * SNOW_TOP_CELLS * SNOW_FINEST))), 0.0));
    float whole = floor(min(slice, 6.99));      // (SnowTopIn wants a whole one: with a fraction it looks in the wrong place)
    return lerp(SnowTopIn(p, whole), SnowTopIn(p, whole + 1.0), min(slice, 6.99) - whole);
}
float Block(float3 p)
{
    float3 at = SnowFromCamera(p);
    uint most = 0;
    int count = (int)(fallHead.x + 0.5);
    [loop] for (int e = 0; e < count; e++) most = max(most, FallLevelAt(e, FallInCells(e, at)));
    return most / 3.0;
}
float4 VSLook(uint i : SV_VertexID) : SV_Position { return float4(float2((i << 1) & 2, i & 2) * float2(2, -2) + float2(-1, 1), 0, 1); }

float Shadow(float3 p, float t)
{
    float lit = 1.0, s = 0.01 + t;
    [loop] for (int k = 0; k < 90 && s < 25.0; k++)
    {
        float3 q = p + v_sun.xyz * s;
        lit = min(lit, saturate(0.5 + (q.z - High(q.xy, max(t, s * 0.02))) / (0.010 * s + 0.002)));
        if (s > 0.1 && Block(q) > 0.3) return 0.0;
        s = s * 1.06 + 0.006;
    }
    return lit;
}

float4 PSLook(float4 at : SV_Position) : SV_Target
{
    float2 uv = at.xy * s_screen.zw;
    float3 eye = s_eye.xyz, way = normalize(s_ahead.xyz + s_right.xyz * ((uv.x * 2.0 - 1.0) * s_right.w) + s_above.xyz * ((1.0 - uv.y * 2.0) * s_above.w));
    float pixel = s_above.w * 2.0 * s_screen.w;
    if (v_what.x > 0.5)
    {
        eye = float3(s_eye.xy + (uv - 0.5) * float2(1, -1) * v_what.y * float2(s_screen.x * s_screen.w, 1.0), 40.0);
        way = float3(0, 0, -1);
        pixel = v_what.y * s_screen.w / 40.0;
    }
    if (v_what.x > 0.5) pixel = 0.09 / 40.0;
    float s = v_what.x > 0.5 ? 25.0 : 0.05, was = s;
    int hit = 0;
    [loop] for (int k = 0; k < 900 && s < 90.0; k++)
    {
        float3 q = eye + way * s;
        float over = q.z - High(q.xy, s * pixel);
        if (over < 0.0) { hit = 1; break; }
        if (Block(q) > 0.3) { hit = 2; break; }
        was = s;
        s += clamp(over * 0.35, 0.002 + s * 0.0006, 0.06 + s * 0.004);
    }
    float3 sky = lerp(float3(0.55, 0.66, 0.82), float3(0.25, 0.42, 0.72), saturate(way.z * 2.0));
    if (!hit) return float4(sqrt(sky), 1);
    [loop] for (int n = 0; n < 9; n++)
    {
        float m = 0.5 * (was + s);
        float3 q = eye + way * m;
        if (hit == 1 ? q.z < High(q.xy, m * pixel) : Block(q) > 0.3) s = m; else was = m;
    }
    float3 p = eye + way * s, n_ = float3(0, 0, 1), tint = float3(0.86, 0.89, 0.93);
    float t = max(s * pixel, 0.005);
    if (hit == 1)
    {
        n_ = normalize(float3(High(p.xy - float2(t, 0), t) - High(p.xy + float2(t, 0), t), High(p.xy - float2(0, t), t) - High(p.xy + float2(0, t), t), 2.0 * t));
        float known, ground = SnowGroundHigh(p.xy, known);
        tint = lerp(float3(0.16, 0.12, 0.08), tint, smoothstep(0.0, 0.008, p.z - ground));
    }
    else
    {
        float d = 0.03;
        n_ = -normalize(float3(Block(p + float3(d, 0, 0)) - Block(p - float3(d, 0, 0)), Block(p + float3(0, d, 0)) - Block(p - float3(0, d, 0)), Block(p + float3(0, 0, d)) - Block(p - float3(0, 0, d))) + 1e-4);
        tint = float3(0.33, 0.35, 0.38);
    }
    float shut = 0.0;
    [loop] for (int r = 0; r < 12; r++)
    {
        float2 to;
        sincos(r * 0.5236 * 2.0 + r * 0.3, to.y, to.x);
        float away = 0.05 * exp2(r * 0.45);
        shut += saturate((High(p.xy + to * away, away * 0.3) - p.z) / away) / 12.0;
        shut += Block(p + float3(to * away, away * 0.7)) > 0.3 ? 0.5 / 12.0 : 0.0;
    }
    float lit = saturate(dot(n_, v_sun.xyz)) * Shadow(p + n_ * 0.004, t);
    float3 light = float3(1.35, 1.2, 0.98) * lit + float3(0.30, 0.37, 0.50) * (0.6 + 0.4 * n_.z) * (1.0 - saturate(shut * 1.4));
    float3 c = lerp(tint * light, sky, 1.0 - exp(-s / 160.0));
    return float4(pow(saturate(c / (1.0 + 0.25 * c)), 1.0 / 2.2), 1);
}
