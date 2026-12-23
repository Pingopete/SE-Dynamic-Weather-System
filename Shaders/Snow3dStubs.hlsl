// 3D snow, outside the game only (SnowDeepStubs.cs): made-up maps in the shape the contract has them, so that each part can be built and looked at without the others.
//   CSStubGround   rolling ground as a mesh of one metre has it, with a bank and a dug hole; not known beyond 6 m south-west of (-20, -20).
//   CSStubMark     where that is known, and that the planet's own snow lies north of 30 m
//   CSStubLies     so much snow (s_spare[2].x metres), less on steep ground, none under a roof of 5 by 4 m
//   CSStubDrift    a wall 6 m long lying across the wind: more behind it, less before it
#include "SnowDeep.hlsli"
cbuffer Stub : register(b1) { int4 u_part; float4 u_roof[12]; };       // xy = first cell, z = slice; more dry places: middle and one side's way, half of each side
RWTexture2DArray<float> StubGroundTo : register(u0);
RWTexture2DArray<float2> StubMarkTo : register(u1);
RWTexture2DArray<float2> StubLiesTo : register(u2);
RWTexture2D<float2> StubDriftTo : register(u3);

float StubCorner(float2 p)
{
    float away = length(p), level = smoothstep(6.0, 60.0, away);
    float h = level * (SnowLumps(p / 90.0 + 3.3) * 5.5 + SnowLumps(p / 34.0 + 9.1) * 1.8 + 1.2 * smoothstep(40.0, 260.0, away) * away * 0.02);
    h += 0.10 * SnowLumps(p / 5.3 + 2.0) + 0.05 * SnowLumps(p / 2.3 + 8.0) * smoothstep(3.0, 9.0, away);
    return h + 0.9 * smoothstep(11.0, 15.5, p.x - 0.1 * p.y) - 0.75 * exp(-dot(p - float2(7.0, 5.0), p - float2(7.0, 5.0)) / 2.4);
}
float StubGround(float2 p)
{
    float2 i = floor(p), f = p - i;
    float a = StubCorner(i), b = StubCorner(i + float2(1, 0)), c = StubCorner(i + float2(0, 1)), d = StubCorner(i + 1.0);
    return f.x + f.y < 1.0 ? a + (b - a) * f.x + (c - a) * f.y : d + (c - d) * (1.0 - f.x) + (b - d) * (1.0 - f.y);
}
float StubOff(float2 p) { return length(p - float2(-20.0, -20.0)) - 6.0; }      // metres outside of the piece that is not known

[numthreads(8, 8, 1)] void CSStubGround(uint3 id : SV_DispatchThreadID)
{
    int2 cell = u_part.xy + (int2)id.xy;
    float2 p = ((float2)cell + 0.5) * s_ground[u_part.z].z;
    StubGroundTo[int3(cell & 511, u_part.z)] = StubOff(p) < 0.0 ? 0.0 : StubGround(p);
}
[numthreads(8, 8, 1)] void CSStubMark(uint3 id : SV_DispatchThreadID)
{
    int2 cell = u_part.xy + (int2)id.xy;
    float2 p = ((float2)cell + 0.5) * s_ground[u_part.z].z;
    StubMarkTo[int3(cell & 511, u_part.z)] = float2(StubOff(p) < 0.0 ? 0.0 : 1.0, p.y > 30.0 ? 1.0 : 0.0);
}
[numthreads(8, 8, 1)] void CSStubLies(uint3 id : SV_DispatchThreadID)
{
    int2 cell = u_part.xy + (int2)id.xy;
    float t = SNOW_LIES_CELL(u_part.z);
    float2 p = ((float2)cell + 0.5) * t, slope = float2(StubGround(p + float2(0.5, 0)) - StubGround(p - float2(0.5, 0)), StubGround(p + float2(0, 0.5)) - StubGround(p - float2(0, 0.5)));
    float roof = max(abs(p.x + 7.0) - 2.5, abs(p.y - 9.0) - 2.0), flat_ = saturate((rsqrt(1.0 + dot(slope, slope)) - 0.70) / 0.12);
    [loop] for (int k = 0; k < 6; k++)
    {
        float4 a = u_roof[k * 2], b = u_roof[k * 2 + 1];
        float2 o = p - a.xy;
        if (b.x > 0.0) roof = min(roof, max(abs(dot(o, a.zw)) - b.x, abs(dot(o, float2(-a.w, a.z))) - b.y));
    }
    StubLiesTo[int3(cell & (SNOW_LIES_CELLS - 1), u_part.z)] = float2(s_spare[2].x * flat_ * smoothstep(-0.15, 0.25, roof), 0.8);
}
[numthreads(8, 8, 1)] void CSStubDrift(uint3 id : SV_DispatchThreadID)
{
    int2 cell = u_part.xy + (int2)id.xy;
    float2 q = ((float2)cell + 0.5) * SNOW_DRIFT_CELL - float2(4.6, 13.0), w = float2(dot(q, s_wind.xy), dot(q, float2(-s_wind.y, s_wind.x)));
    float along = smoothstep(3.4, 2.4, abs(w.y)), lee = w.x > 0.0 ? exp(-pow(w.x / 4.0, 1.6)) : 0.0, luff = w.x < 0.0 ? smoothstep(-1.2, -0.2, w.x) : 0.0;
    StubDriftTo[cell & (SNOW_DRIFT_CELLS - 1)] = lerp(float2(0.0, 1.0), float2(0.45 * lee, 1.0 - 0.8 * luff), along * s_wind.z);
}
