
// ---- added to SnowDeep.hlsl (the trial) for tools\snow3d-draw-check.ps1 (SnowDeepDrawCheck.cs): its made-up ground, drifts and blocks, handed to the 3D snow in the shape the contract has. Never used by the game.
// (span_.xy: where the frame of measure begins, in the scene.)
RWTexture2DArray<float2> GiveTwo : register(u1);
RWTexture2D<float2> GiveDrift : register(u2);
[numthreads(8, 8, 1)] void CSGiveGround(uint3 id : SV_DispatchThreadID)
{
    int2 cell = part.xy + (int2)id.xy;
    TopTo[int3(cell & 511, part.z)] = GroundMesh(((float2)cell + 0.5) * (0.05 * exp2((float)part.z)) + asfloat(span_.xy));
}
[numthreads(8, 8, 1)] void CSGiveMark(uint3 id : SV_DispatchThreadID)
{
    int2 cell = part.xy + (int2)id.xy;
    float2 p = ((float2)cell + 0.5) * (0.05 * exp2((float)part.z)) + asfloat(span_.xy);
    GiveTwo[int3(cell & 511, part.z)] = float2(length(p - float2(3.0, 24.0)) < 1.5 ? 0.0 : 1.0, OwnThere(p));       // (a piece nobody knows, to see the snow run out round it)
}
float Roofed(float4 drift) { return lerp(smoothstep(0.02, 0.75, drift.z), 1.0, saturate(drift.x * 5.0)); }
[numthreads(8, 8, 1)] void CSGiveLies(uint3 id : SV_DispatchThreadID)
{
    int2 cell = part.xy + (int2)id.xy;
    float2 p = ((float2)cell + 0.5) * (0.25 * exp2(2.0 * part.z)) + asfloat(span_.xy);
    float4 drift = max(abs(p.x), abs(p.y)) < 31.0 ? Drift(p) : float4(0, 1, 1, 0);
    float deep = d_wind.w, steep = saturate((GroundWay(p).z - 0.70) / 0.12);
    GiveTwo[int3(cell & 255, part.z)] = float2(deep * steep * clamp(1.0 + 2.2 * drift.w / (deep + 0.1), 0.4, 1.8) * Roofed(drift), 0.8);
}
[numthreads(8, 8, 1)] void CSGiveDrift(uint3 id : SV_DispatchThreadID)
{
    int2 cell = part.xy + (int2)id.xy;
    float2 p = ((float2)cell + 0.5) * DRIFT_CELL + asfloat(span_.xy);
    float4 drift = max(abs(p.x), abs(p.y)) < 31.0 ? Drift(p) : float4(0, 1, 1, 0);
    GiveDrift[cell & 511] = float2(min(drift.x, d_wind.w * 2.6) * Roofed(drift), drift.y);
}
// What the game's shadow maps give: where the sun gets past the blocks.
float4 PSClear(float4 at : SV_Position) : SV_Target
{
    float depth = DepthAt.Load(int3(at.xy, 0));
    if (depth <= 0.0) return 1.0;
    float3 p = PlaceAt(at.xy, depth), aside = normalize(cross(d_sun.xyz, float3(0, 0, 1))), above = cross(aside, d_sun.xyz);
    float clear = 0.0;
    [loop] for (int j = 0; j < 64; j++)
    {
        float2 r = (float2(j % 8, j / 8) - 3.5) / 3.5 / d_sun.w;
        clear += Through(p + d_sun.xyz * 0.02 + float3(0, 0, 0.01), normalize(d_sun.xyz + aside * r.x + above * r.y)) < 1e5 ? 0.0 : 1.0 / 64.0;
    }
    return clear;
}
// What blocks near by take of the sky, on the sheet, which has it from the game's own pass there. (The rest of the picture has it already.)
float4 PSCorner(float4 at : SV_Position) : SV_Target
{
    float depth = DepthAt.Load(int3(at.xy, 0));
    float4 was = NormalAt.Load(int3(at.xy, 0));
    if (depth <= 0.0 || abs(was.w - d_above.w / depth) < 0.00002 * was.w) discard;
    float3 p = PlaceAt(at.xy, depth);
    return float4(1.0, 1.0, max(1.0 - 0.95 * Shut(p, float3(0, 0, 1)), 0.12), 1.0);
}
// The game's own models as they stand in the snow (WS_DEEP_BLOCKS): two rows a corner, its place (w = 1 for what is cut out by a mask) and which way it looks.
StructuredBuffer<float4> ModelAt : register(t3);
struct Modelled { Drawn i; float cut : CUT; };
Modelled VSModels(uint id : SV_VertexID)
{
    float4 p = ModelAt[id * 2];
    Modelled o;
    o.i.p = p.xyz;
    o.i.n = ModelAt[id * 2 + 1].xyz;
    o.i.at = Screen(p.xyz);
    o.cut = p.w;
    return o;
}
Surfaces PSModels(Modelled v)
{
    float3 q = abs(frac(InBase(v.i.p) / 0.07) - 0.5);
    if (v.cut > 0.5 && min(q.x, q.z) > 0.12) discard;
    Drawn i = v.i;
    i.n = normalize(dot(i.n, i.p - d_eye.xyz) > 0.0 ? -i.n : i.n);
    return PSBlocks(i);
}
