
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
// ---- things that go through the snow (SnowDeepDrawCheck.Carve.cs), drawn into the scene; and boxes that stand in for them where the sun and the sky are looked for.
struct ThingCorner { float4 at, look; };        // look: colour, gloss
StructuredBuffer<ThingCorner> ThingCorners : register(t20);
struct ThingBox { float4 row[4]; };
StructuredBuffer<ThingBox> ThingBoxes : register(t21);      // middle, and three half axes
struct ThingDrawn { float4 at : SV_Position; float3 p : PLACE; nointerpolation float3 n : WAY; nointerpolation float4 look : LOOK; };
ThingDrawn VSThing(uint id : SV_VertexID)
{
    uint a = id / 3 * 3;
    float3 u = ThingCorners[a].at.xyz, v = ThingCorners[a + 1].at.xyz, w = ThingCorners[a + 2].at.xyz;
    ThingDrawn o;
    o.p = ThingCorners[id].at.xyz;
    o.n = normalize(cross(v - u, w - u) + 1e-9);
    o.look = ThingCorners[id].look;
    o.at = Screen(o.p);
    return o;
}
float ThingIn(float3 p, float3 d)
{
    uint many, bytes;
    ThingBoxes.GetDimensions(many, bytes);
    float best = 1e6;
    [loop] for (uint k = 0; k < many; k++)
    {
        float3 m = ThingBoxes[k].row[0].xyz, o = p - m, inv, at;
        [unroll] for (int j = 0; j < 3; j++) { float3 h = ThingBoxes[k].row[j + 1].xyz; float hh = dot(h, h), w = dot(d, h) / hh; at[j] = dot(o, h) / hh; inv[j] = 1.0 / (abs(w) < 1e-6 ? 1e-6 : w); }
        float3 a = (-1.0 - at) * inv, b = (1.0 - at) * inv, lo = min(a, b), hi = max(a, b);
        float from = max(max(lo.x, max(lo.y, lo.z)), 0.0), to = min(hi.x, min(hi.y, hi.z));
        if (from < to) best = min(best, from);
    }
    return best;
}
float ThingShut(float3 p, float3 n)
{
    float shut = 0.0;
    [loop] for (int d = 0; d < 24; d++)
    {
        float2 to;
        sincos((d + 0.37) * 0.2617994, to.y, to.x);
        float high = d % 3 == 0 ? 0.15 : d % 3 == 1 ? 0.6 : 2.0;
        shut += saturate(1.0 - ThingIn(p + n * 0.02, normalize(float3(to, high))) / 2.0) / 24.0;
    }
    return shut;
}
Surfaces PSThing(ThingDrawn i)
{
    Surfaces o;
    float3 n = i.n;
    if (dot(n, i.p - d_eye.xyz) > 0.0) n = -n;
    o.place = float4(World(n), dot(i.p - d_eye.xyz, d_ahead.xyz));
    o.fine = float4(World(n), 1.0);
    o.look = float4(i.look.rgb, 0.0);
    // (What the snow round about throws back at its sides and from under it: nothing else here knows of that.)
    o.rest = float4(i.look.a, 0.9, 0.05 + 0.10 * saturate(0.7 - n.z), 0.0);
    return o;
}
float4 PSClearThings(float4 at : SV_Position) : SV_Target
{
    float depth = DepthAt.Load(int3(at.xy, 0));
    if (depth <= 0.0) return 1.0;
    float3 p = PlaceAt(at.xy, depth), aside = normalize(cross(d_sun.xyz, float3(0, 0, 1))), above = cross(aside, d_sun.xyz);
    float clear = 0.0;
    [loop] for (int j = 0; j < 16; j++)
    {
        float2 r = (float2(j % 4, j / 4) - 1.5) / 1.5 / d_sun.w;
        clear += ThingIn(p + d_sun.xyz * 0.06 + float3(0, 0, 0.01), normalize(d_sun.xyz + aside * r.x + above * r.y)) < 1e5 ? 0.0 : 1.0 / 16.0;
    }
    return clear;
}
float4 PSCornerThings(float4 at : SV_Position) : SV_Target
{
    float depth = DepthAt.Load(int3(at.xy, 0));
    if (depth <= 0.0) discard;
    float3 p = PlaceAt(at.xy, depth);
    return float4(1.0, 1.0, max(1.0 - 0.95 * ThingShut(p, float3(0, 0, 1)), 0.12), 1.0);
}

// About what the game's own darkening of corners (HBAO+, by its numbers in Environment.sbc: 2 m, bias 0.2, power 4, with the surfaces' own normals) makes of the sheet (WS_DEEP_GAMECORNERS). What stands round a pixel it
// knows only from the depths, which are those of flat pieces. Like the game's, not the game's own; without its blur.
Texture2D<float4> SidesAt : register(t22);
float4 PSCornerGame(float4 at : SV_Position) : SV_Target
{
    int2 a = (int2)at.xy;
    float depth = DepthAt.Load(int3(a, 0));
    if (depth <= 0.0) discard;
    float2 e = SidesAt.Load(int3(a, 0)).xy * 4.0 - 2.0;
    float f = dot(e, e), g = sqrt(saturate(1.0 - f / 4.0));
    float3 n = normalize(d_right.xyz * (e.x * g) + d_above.xyz * (e.y * g) - d_ahead.xyz * (1.0 - f / 2.0)), p = PlaceAt(at.xy, depth);
    float shut = 0.0, wide = 2.0, far = max(dot(p - d_eye.xyz, d_ahead.xyz), 0.1);
    float2 size;
    DepthAt.GetDimensions(size.x, size.y);
    float reach = min(wide / far / d_right.w * 0.5 * size.x, 0.25 * size.x);
    [loop] for (int k = 0; k < 8; k++)
    {
        float2 to;
        sincos((k + 0.37) * 0.785398, to.y, to.x);
        float sum = 0.0;
        [loop] for (int j = 1; j <= 8; j++)
        {
            float2 q = clamp(floor(at.xy + to * max(reach * j * j / 64.0, 1.5 * j)) + 0.5, 0.5, size - 0.5);
            float3 v = PlaceAt(q, DepthAt.Load(int3(q, 0))) - p;
            float l = max(length(v), 1e-4);
            sum = max(sum, saturate(dot(n, v) / l - 0.2) * saturate(1.0 - l * l / (wide * wide)));
        }
        shut += sum / 8.0;
    }
    float ao = saturate(1.0 - shut);
    return float4(1.0, 1.0, ao * ao * ao * ao, 1.0);
}
