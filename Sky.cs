using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using Matrix = VRageMath.Matrix;
using Vector3 = VRageMath.Vector3;
using Vector4 = VRageMath.Vector4;
using MathHelper = VRageMath.MathHelper;

namespace WeatherSurfaces
{
    /// <summary>
    /// Draws the weather model's map (WeatherMap.cs) as clouds with depth: a slab of air round the
    /// planet, from the cloud base up, in which the line of sight of each pixel is walked in steps.
    ///
    /// How much cloud there is at a spot comes from the map (cloud amount, rain, wind) and from a
    /// block of noise that repeats through space: where the map has a little cloud only the
    /// strongest lumps show, as separate heaps; where it has a lot they join into a sheet; where it
    /// rains the cloud stands the full depth of the slab and is thicker. Finer and finer noise then
    /// eats the edges of the lumps away, which is what gives them their small rounded bumps. The
    /// noise is carried along by the map's wind.
    ///
    /// Each step that is in cloud looks towards the sun through the cloud to see how much light
    /// gets there, so cloud is bright on the sunward side and grey underneath and in its folds.
    ///
    /// Walking every pixel every frame costs too much, so it is done in three goes:
    ///   1. the walk, on a picture a half (or a third, or a quarter) the size of the screen each
    ///      way, with every line of sight nudged a different part of a pixel each frame;
    ///   2. that small picture is laid into a full-size one that is kept from frame to frame: each
    ///      pixel takes a little of the new and keeps most of the old, the old being looked up
    ///      where that bit of cloud was on the screen last frame. Over a dozen frames the nudged
    ///      small pictures add up to a full-size one, and the grain of the steps averages away;
    ///   3. the kept picture is put over the world, cut exactly (at full size) by anything solid
    ///      that is nearer than the cloud.
    ///
    /// With a field of the model chosen to look at instead of cloud, that field is drawn flat on
    /// the sphere of the cloud base, in false colour.
    ///
    /// Drawn over the finished picture of the world, before the game works out exposure, like the
    /// visor (and before it).
    /// </summary>
    internal static unsafe class Sky
    {
        private const string ShaderSource = @"
cbuffer Sky : register(b0)
{
    float4 planet;      // xyz = the planet's middle from the camera, w = the radius of the cloud base
    float4 ground;      // x = the radius below which is ground, y = brightness, z = which field to show (0 = cloud), w = how dense
    float4 sun;         // xyz = towards the sun, w = how far through its round the drifting of the lumps is
    float4 lens;        // xy = tangent of half the field of view, z and w = the two numbers that turn depth into distance
    float4 right;       // the camera's axes in the world
    float4 up;
    float4 back;
    float4 more;        // x = depth of the slab in metres, y = steps, z = unused, w = metres the lumps are carried per m/s of wind
    float4 tuneA;       // x = size of the lumps in metres, y = size of the wisps, z = how much the wisps eat the edges, w = how much the lumps gather in groups
    float4 tuneB;       // x = cover for the cloud on the map, y = how tall fair-weather cloud is (share of the depth), z = how fast it rises with the weather, w = share of rounded billows in the lumps
    float4 tuneC;       // x = swirl, y = light on the underside, z = 1 if the air is ours to draw (the game's is hidden), w = 1 if the game's shadow maps are to hand
    float4 tuneD;       // x = how hard the edge is, y = frame number, z = 1 if there is a kept picture to build on, w = share of the new picture taken each frame
    float4 shift;       // xy = this frame's nudge of the lines of sight, as a share of the screen; zw = one cell of the small picture, as a share of the screen
    float4 wasRight;    // last frame's camera axes
    float4 wasUp;
    float4 wasBack;
    float4 wasAt;       // where last frame's camera was, from this frame's
    float4 tuneE;       // x = how dark cloud shadow on the ground is, y = how strong the shafts of light and shadow in the air are, z = how much haze, w = how strongly the air reddens low sunlight
    float4 tuneF;       // x = the height over which the air thins to about a third, y = the radius of the low ground, z = how much the camera moved or turned this frame (0 still, 1 a lot), w = 1 if cloud shadow has gone into the game's own sunlight this frame
    float4 tuneG;       // x = how bright the air is, y = how much mist there is close to the ground
};

Texture2D<float4> Map : register(t0);
Texture2D<float> Depth : register(t1);
Texture3D<float4> Puff : register(t2);  // r = soft noise, g = rounded billows, b = fine wisps, a = more soft noise; repeats
Texture2D<float4> Now : register(t3);   // this frame's walk, small
Texture2D<float4> Far : register(t4);   // small: r = how far off the cloud is, g = cloud shadow on what the game drew, b = how far off that is
Texture2D<float4> Was : register(t5);   // the kept picture
Texture2D<float> Lit : register(t7);    // small: cloud shadow on what the game drew, for the game's own sunlight
Texture2D<float4> Air : register(t6);   // small: r = cloud shadow on what is seen, g = shadowed air in front of it, b = lit air in front of it
SamplerState Round : register(s0);      // repeats round the planet, stops at the poles
SamplerState Exact : register(s1);
SamplerState Tile : register(s2);
SamplerState Smooth : register(s3);

struct VOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

VOut VS(uint id : SV_VertexID)
{
    VOut o;
    o.uv = float2((id << 1) & 2, id & 2);
    o.pos = float4(o.uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}

// The line of sight through a place on the screen. Also how much longer it is than its depth.
float3 Line(float2 uv, out float stretch)
{
    float3 inView = float3((uv.x * 2.0 - 1.0) * lens.x, (1.0 - uv.y * 2.0) * lens.y, -1.0);
    stretch = length(inView);
    return normalize(right.xyz * inView.x + up.xyz * inView.y + back.xyz * inView.z);
}

// The nearer and the further place a line from the camera meets a sphere round the planet; x > y if it misses.
float2 Meets(float3 dir, float radius)
{
    float along = dot(planet.xyz, dir);
    float inside = along * along - dot(planet.xyz, planet.xyz) + radius * radius;
    if (inside < 0.0)
        return float2(1.0, -1.0);
    float root = sqrt(inside);
    return float2(along - root, along + root);
}

// The same, for a line from anywhere (a place from the camera).
float2 MeetsFrom(float3 origin, float3 dir, float radius)
{
    float3 middle = planet.xyz - origin;
    float along = dot(middle, dir);
    float inside = along * along - dot(middle, middle) + radius * radius;
    if (inside < 0.0)
        return float2(1.0, -1.0);
    float root = sqrt(inside);
    return float2(along - root, along + root);
}

// How much air a line goes through from a place (from the planet's middle) out to space, as a
// multiple of what is straight overhead at the low ground. Air thins with height, and a line that
// goes off level, or down and past the planet, goes through far more of it than one going straight
// up: this is that sum, by a standard short cut (Chapman's function, as Schuler puts it).
float AirOut(float3 rel, float3 dir)
{
    float r = length(rel);
    float c = dot(rel, dir) / r;
    float X = r / tuneF.x;
    float here = exp(-max(r - tuneF.y, 0.0) / tuneF.x);
    float a = sqrt(1.5707963 * X);
    if (c >= 0.0)
        return here * a / ((a - 1.0) * c + 1.0);

    float s = sqrt(max(1.0 - c * c, 0.0));
    float lowest = exp(-max(r * s - tuneF.y, 0.0) / tuneF.x);
    return max(2.0 * lowest * sqrt(1.5707963 * X * s) - here * a / ((a - 1.0) * -c + 1.0), 0.0);
}

// The sunlight that reaches a place (from the planet's middle): white from a high sun; yellow,
// orange and then deep red as it comes through more and more air near the edge of night (the air
// takes the blue out first); nothing once the planet itself is in the way.
float3 Sunlight(float3 rel)
{
    float r = length(rel);
    float c = dot(rel, sun.xyz) / r;
    float lit = 1.0;
    if (c < 0.0)
        lit = saturate((r * sqrt(max(1.0 - c * c, 0.0)) - tuneF.y + 250.0) / 500.0);

    // Only the air over and above what a sun straight overhead comes through counts, so noon stays
    // white. The planet is small, so its air is a thin skin and a level line does not go through
    // nearly as much of it as on a full-sized world: it is made up for here, to give a full-sized sunset.
    float extra = max(AirOut(rel, sun.xyz) - exp(-max(r - tuneF.y, 0.0) / tuneF.x), 0.0);
    return exp(-float3(0.045, 0.11, 0.26) * 4.0 * tuneE.w * extra) * lit;
}

// The light of the sky itself on a place: blue by day, a dim purple for a while after the sun has gone, next to nothing at night.
float3 SkyLight(float noon)
{
    float3 day = float3(0.62, 0.68, 0.8), dusk = float3(0.5, 0.3, 0.72) * 0.3, night = float3(0.1, 0.12, 0.2) * 0.06;
    return lerp(night, lerp(dusk, day, smoothstep(-0.02, 0.3, noon)), smoothstep(-0.3, -0.02, noon));
}

// How far along a line there is something solid: the ground, or whatever the game drew.
float Solid(float3 dir, float2 uv, float stretch)
{
    float solid = 1e9;
    float2 earth = Meets(dir, ground.x);
    if (earth.y >= earth.x && earth.x > 0.0)
        solid = earth.x;
    float depth = Depth.SampleLevel(Exact, uv, 0);
    if (depth > 0.0)
        solid = min(solid, abs(lens.w / (depth + lens.z)) * stretch);
    return solid;
}

// The stretches of a line that are inside the slab of cloud. There can be two: a line that
// goes down through the cloud base and misses the ground comes up through the base again on the
// far side, into more cloud. False if it never enters the slab.
bool Slab(float3 dir, out float from, out float to, out float again, out float until)
{
    from = 0.0; to = 0.0; again = 0.0; until = 0.0;
    float base = planet.w, top = planet.w + more.x;
    float2 above = Meets(dir, top), below = Meets(dir, base);
    float height = length(planet.xyz);
    if (height < base)
    {
        from = below.y;
        to = above.y;
        return true;
    }

    if (height >= top)
    {
        if (above.y < above.x || above.x <= 0.0)
            return false;
        from = above.x;
    }

    bool dips = below.y >= below.x && below.x > 0.0;    // goes down through the base
    to = dips ? below.x : above.y;
    if (dips)
    {
        again = below.y;
        until = above.y;
    }

    return true;
}

float2 MapPlace(float3 spot)
{
    return float2(atan2(spot.z, spot.x) / 6.2831853 + 0.5, 0.5 - asin(clamp(spot.y, -1.0, 1.0)) / 3.1415927);
}

// The lumps of cloud from the block of noise: soft noise and rounded billows, in the shares set.
float Lumps(float4 s)
{
    return saturate(((s.r * (1.0 - tuneB.w) + s.g * tuneB.w) * 1.15 - 0.5) * 1.9 + 0.5);
}

// How much cloud there is at a place (from the camera), 0 to 1. Also how far up the slab it is and how hard it rains there.
// `away` is how far the place is from the camera: the finest detail is left out where it would be smaller than a step.
float Cloud(float3 p, bool wisps, float away, out float h, out float rainy)
{
    float3 rel = p - planet.xyz;
    float r = length(rel);
    h = (r - planet.w) / more.x;
    rainy = 0.0;
    if (h <= 0.0 || h >= 1.0)
        return 0.0;

    float3 spot = rel / r;
    float4 cell = Map.SampleLevel(Round, MapPlace(spot), 0);
    rainy = cell.g;

    // A little cloud on the map is a shallow layer of separate heaps; a lot is a deep sheet; rain goes to the top.
    float tall = lerp(tuneB.y, 1.0, saturate((cell.r - 0.15) * tuneB.z + cell.g));
    float shape = saturate(h / 0.07) * saturate((tall - h) / (0.3 * tall));
    float cover = saturate(cell.r * tuneB.x) * shape;
    if (cover < 0.02)
        return 0.0;

    // The lumps, carried by the wind: two copies, each pulled further downwind and then started
    // again, taking turns so the restart never shows.
    float3 east = normalize(float3(-spot.z, 0.0, spot.x) + float3(1e-5, 0.0, 0.0));
    float3 north = cross(east, spot);
    float2 wind = (cell.ba - 0.5) * 80.0;
    float3 flow = (east * wind.x + north * wind.y) * (more.w / tuneA.x);
    float one = frac(sun.w), two = frac(sun.w + 0.5);
    float turn = 1.0 - abs(one * 2.0 - 1.0);
    float3 q = rel / tuneA.x;

    // Swirl: the place the lumps are read at is pushed about by more of the same noise, larger, which bends and curls them.
    if (tuneC.x > 0.001)
        q += (Puff.SampleLevel(Tile, q * 0.37 + float3(0.19, 0.57, 0.43), 0).rga - 0.5) * tuneC.x;

    float first = Lumps(Puff.SampleLevel(Tile, q - flow * (one - 0.5), 0));
    float second = Lumps(Puff.SampleLevel(Tile, q - flow * (two - 0.5) + float3(0.37, 0.11, 0.73), 0));
    float lumps = 0.5 + ((first - 0.5) * turn + (second - 0.5) * (1.0 - turn)) / sqrt(turn * turn + (1.0 - turn) * (1.0 - turn));

    // The same lumps much larger, so heaps gather into groups with clear air between, and do not sit evenly like a pattern.
    float groups = Lumps(Puff.SampleLevel(Tile, q * 0.23 - flow * 0.1 + float3(0.61, 0.29, 0.83), 0));
    lumps = 0.5 + (lumps * (1.0 - tuneA.w) + groups * tuneA.w - 0.5) * 1.25;

    float d = saturate((lumps - (1.0 - cover)) / max(cover, 0.08));
    if (wisps && d > 0.0)
    {
        // The edges are eaten away by rounded noise at three sizes, each a good deal finer than the
        // last: what is left between the bites is the small rounded bumps of a heaped cloud. The
        // amount eaten is taken off and what remains is stretched back to full, so the middle of a
        // lump stays solid and only its skin is cut into.
        float3 w = rel / tuneA.y;
        float mid = saturate(2.0 - away / 20000.0), small = saturate(2.0 - away / 6000.0);
        float eaten = Puff.SampleLevel(Tile, w, 0).b * 0.5;
        float weight = 0.5;
        if (mid > 0.0)
        {
            eaten += Puff.SampleLevel(Tile, w * 2.7 + float3(0.13, 0.71, 0.47), 0).b * 0.3 * mid;
            weight += 0.3 * mid;
        }

        if (small > 0.0)
        {
            eaten += Puff.SampleLevel(Tile, w * 7.1 + float3(0.83, 0.29, 0.61), 0).b * 0.2 * small;
            weight += 0.2 * small;
        }

        eaten = eaten / weight * tuneA.z;
        d = saturate((d - eaten) / max(1.0 - eaten, 0.05));
    }

    // How hard the edge is: at 1 the cloud thins away gradually towards its edge, higher and it is solid nearly to the edge.
    return saturate(d * tuneD.x);
}

// How much cloud is between a place (from the camera) and the sun, as the amount that stops light.
float Shade(float3 p, int samples)
{
    float3 rel = p - planet.xyz;
    float r = length(rel);
    float high = dot(rel, sun.xyz) / r;
    if (high < 0.02 || r >= planet.w + more.x)
        return 0.0;

    float enters = r < planet.w ? MeetsFrom(p, sun.xyz, planet.w).y : 0.0;
    float leaves = MeetsFrom(p, sun.xyz, planet.w + more.x).y;
    if (leaves <= enters)
        return 0.0;

    float part = (leaves - enters) / samples, sum = 0.0;
    [loop] for (int j = 0; j < samples; j++)
    {
        float h, rainy;
        sum += Cloud(p + sun.xyz * (enters + part * (j + 0.5)), false, 0.0, h, rainy) * (1.0 + 1.2 * rainy);
    }

    return sum * part * 0.008 * ground.w * saturate(high * 8.0);
}

// ---- the game's own shadow maps: where ships, blocks and the ground stand between a place and the sun ----
// (The game's own settings for them, bound as the game binds them. Laid out as in the game's Shadows/Csm.hlsli.)
cbuffer CSM : register(b4)
{
    matrix CascadeMatrix[8];
    matrix CascadeMatrixExtruded[8];
    float4 SplitDist[2];
    float4 CascadeScale[8];
    float ResolutionInv;
    float ZBias;
    int CascadeCount;
    uint ValidCascades;
};

Texture2DArray<float> Maps : register(t8);

// 1 if the sun reaches a place (from the camera) past everything solid near by, 0 if not; 1 beyond where the game's shadow maps reach.
float SunReaches(float3 p)
{
    [loop] for (int n = 0; n < min(CascadeCount, 8); n++)
    {
        if ((ValidCascades & (1u << n)) == 0)
            continue;
        float4 at = mul(float4(p, 1.0), CascadeMatrix[n]);
        float3 place = at.xyz / at.w;
        if (all(place == saturate(place)))
            return place.z <= Maps.SampleLevel(Exact, float3(place.xy, n), 0) ? 1.0 : 0.0;
    }

    return 1.0;
}

// The air along a line of sight, from the camera out to `end`: the light it sends towards the
// camera (the blue of the sky, the paling of far things, the red of dusk) and how much of what
// is behind it still shows. It is one sum for all of those, and for shafts of light as well:
// at every step the air is only lit if the sun gets to it, past cloud and past anything solid.
//
// The first stretch, close to the camera, is walked finely and asks the game's shadow maps
// (ships, blocks, ridges). The rest is walked in longer and longer steps and asks the cloud.
// What is nearer than `split` (the cloud on this line, if any) and what is beyond it are handed
// back apart, so the cloud can be put between them.
void AirWalk(float3 dir, float end, float split, float start, out float3 nearLight, out float3 nearShows, out float3 farLight, out float3 farShows)
{
    nearLight = 0.0; farLight = 0.0;
    nearShows = 1.0; farShows = 1.0;

    // Only inside the air: from where the line enters it (the camera, if the camera is in it) to where it leaves.
    float2 air = Meets(dir, tuneF.y + tuneF.x * 8.0);
    if (air.y < air.x || air.y <= 0.0)
        return;
    float begin = max(air.x, 0.0);
    end = min(end, air.y);
    if (end <= begin + 1.0)
        return;

    float thin = 8000.0 / tuneF.x;                                  // a small planet's thin skin of air made up for
    float3 blue = float3(5.8e-6, 13.5e-6, 33.1e-6) * thin * tuneE.z;  // what clean air scatters, per metre at the ground
    float grey = 3.0e-6 * thin * tuneE.z;                           // what dust and damp scatter, all colours alike
    float mist = 2.0e-5 * tuneG.y;                                  // and more of it close to the ground

    float towards = dot(dir, sun.xyz);
    float blueWay = 0.75 * (1.0 + towards * towards);
    float greyWay = min(0.4224 / pow(max(1.5776 - 1.52 * towards, 0.002), 1.5), 12.0);
    float strength = ground.y * tuneG.x;
    float rays = saturate(tuneE.y);

    // Cloud over the camera, for the near stretch (asked once, not at every step).
    float overhead = exp(-Shade(float3(0.0, 0.0, 0.0), 3));

    float close = begin < 1.0 ? min(end, 1500.0) : begin;      // the near stretch only exists with the camera in the air
    float3 shows = 1.0;
    bool beyond = false;
    [loop] for (int n = 0; n < 24; n++)
    {
        // Twelve steps close by, twelve beyond; in each the steps lengthen with distance.
        bool near = n < 12;
        if (near && close <= begin + 1.0)
            continue;
        float a = near ? begin : close, b = near ? close : end;
        if (b <= a + 1.0)
            continue;
        float k = near ? n : n - 12;
        float t0 = a + (b - a) * (k / 12.0) * (k / 12.0), t1 = a + (b - a) * ((k + 1.0) / 12.0) * ((k + 1.0) / 12.0);
        float t = lerp(t0, t1, start), pace = t1 - t0;

        float3 p = dir * t, rel = p - planet.xyz;
        float r = length(rel), height = max(r - tuneF.y, 0.0);
        float thick = exp(-height / tuneF.x), damp = exp(-height / 1200.0);

        float lit = near ? (tuneC.w > 0.5 ? SunReaches(p) : 1.0) * overhead : exp(-Shade(p, 2));
        lit = 1.0 - (1.0 - lit) * rays;

        float noon = dot(rel, sun.xyz) / r;
        float3 scatter = blue * thick * blueWay + (grey * thick + mist * damp) * greyWay;
        float3 stops = blue * thick + (grey * thick + mist * damp) * 1.1;
        float3 glow = (Sunlight(rel) * lit * scatter + SkyLight(noon) * (blue * thick + mist * damp) * 0.6) * strength;

        // Each step: its light, dimmed by the air already passed; then it dims what is beyond it.
        float3 passes = exp(-stops * pace);
        float3 given = glow * (1.0 - passes) / max(stops, 1e-9);
        if (!beyond && t >= split)
        {
            beyond = true;
            nearShows = shows;
            shows = 1.0;
        }

        if (beyond)
            farLight += shows * given;
        else
            nearLight += shows * given;
        shows *= passes;
    }

    if (beyond)
        farShows = shows;
    else
        nearShows = shows;
}

struct Walked { float4 colour : SV_Target0; float4 far : SV_Target1; float4 air : SV_Target2; };

// 1. The walk, on the small picture.
//    colour: the cloud and (with our own air) the air before and behind it, for lines that reach the cloud or the sky.
//    far:    r = how far off the cloud is, g = cloud shadow on what the game drew (only used if the game's own
//            sunlight could not be given it), b = how far off what the game drew is, a = 1 if `air` was worked out here.
//    air:    the air alone, as far as what the game drew, for lines stopped short of the cloud by something solid.
Walked PSWalk(VOut i)
{
    Walked o;
    o.colour = 0.0;
    o.far = 0.0;
    o.air = float4(0.0, 0.0, 0.0, 1.0);

    float2 uv = i.uv + shift.xy;
    float stretch;
    float3 dir = Line(uv, stretch);

    float from, to, again, until;
    bool enters = Slab(dir, from, to, again, until);

    // What the game drew here, if anything, and how far off it is.
    float drawn = Depth.SampleLevel(Exact, uv, 0);
    float surface = drawn > 0.0 ? abs(lens.w / (drawn + lens.z)) * stretch : 1e9;

    // Cloud shadow on it, unless the game's own sunlight has already been given it.
    if (drawn > 0.0 && tuneE.x > 0.0 && tuneF.w < 0.5)
        o.far.g = 1.0 - exp(-Shade(dir * surface, 5));

    float grain = frac(52.9829189 * frac(dot(i.pos.xy + tuneD.y * 5.588238, float2(0.06711056, 0.00583715))));
    bool ownAir = tuneC.z > 0.5;

    // Anything solid that is nearer than the cloud hides all of it, and that is seen to at full
    // size when the picture is put over the world. Here it is left out of the cloud's picture, so
    // that the edge of a ship or a hand against the cloud is not blurred by the small picture or
    // dragged about by the kept one.
    float solid = Solid(dir, uv, stretch);
    bool hidden = enters && solid < from;
    o.far.b = solid;

    // The air alone, for lines stopped by something solid before the cloud, or that never meet the cloud's slab.
    if (ownAir && (hidden || !enters))
    {
        float3 l0, s0, l1, s1;
        AirWalk(dir, solid, 1e9, enters ? 0.5 : grain, l0, s0, l1, s1);
        o.air = float4(l0, dot(s0, float3(0.3, 0.5, 0.2)));
        o.far.a = 1.0;      // this cell has the air alone in it

        // A line that never meets the cloud's slab has only air on it: that goes into the kept
        // picture too, so open sky is built up over frames like the rest and joins on to it without a seam.
        if (!enters)
        {
            o.colour = float4(l0, 1.0 - o.air.a);
            o.far.r = 50000.0;
        }
    }

    if (!ownAir && tuneE.y > 0.0)
    {
        // Without our own air: shafts as a dimming and brightening of the game's picture. The air
        // that counts is the air under the cloud base: from under the base that is from the camera
        // on; from above, the stretch of the line that dips below it (hidden by cloud in the way).
        float height = length(planet.xyz);
        float2 under = Meets(dir, planet.w);
        float airFrom = 0.0, airTo = 0.0, behind = 0.0;
        if (height < planet.w)
            airTo = min(surface, under.y);
        else if (under.y >= under.x && under.x > 0.0)
        {
            airFrom = under.x;
            airTo = min(surface, under.y);
            behind = 1.0;
        }

        airTo = min(airTo, airFrom + 60000.0);
        if (airTo > airFrom + 1.0 && dot(-planet.xyz, sun.xyz) > 0.03 * height)
        {
            float pace = (airTo - airFrom) / 12.0, litAir = 0.0, allAir = 0.0;
            float start = frac(52.9829189 * frac(dot(i.pos.xy, float2(0.06711056, 0.00583715))));
            [loop] for (int n = 0; n < 12; n++)
            {
                float3 p = dir * (airFrom + pace * (n + start));
                float amount = exp(-max(length(p - planet.xyz) - tuneF.y, 0.0) / tuneF.x) * pace;
                litAir += amount * exp(-Shade(p, 2));
                allAir += amount;
            }

            float hazy = 1.0 - exp(-allAir * 2.3e-5 * max(tuneE.z, 0.2));
            float lit = litAir / max(allAir, 1.0);
            float sunward = saturate(dot(dir, sun.xyz));
            o.air = float4(0.0, (1.0 - lit) * hazy, lit * hazy * (0.25 + 2.0 * sunward * sunward * sunward * sunward), behind);
        }
        else
            o.air = float4(0.0, 0.0, 0.0, behind);
    }

    if (!enters)
        return o;

    if (hidden)
        solid = 1e9;

    to = min(min(to, solid), from + 150000.0);
    until = min(min(until, solid), again + 150000.0);
    float near = max(to - from, 0.0), beyond = max(until - again, 0.0);
    o.far.r = from + 0.5 * near;

    float through = 1.0;        // how much of what is behind the cloud still shows
    float3 light = 0.0;
    float reached = 0.0, counted = 0.0;
    if (near + beyond >= 1.0)
    {
        // Walk the two stretches as one length with the gap left out. Each pixel starts a different
        // part of a step in, and a different part each frame, so the steps show as fine grain that
        // the kept picture averages away.
        float steps = more.y;
        float stride = (near + beyond) / steps;
        float gone = stride * grain;

        // The air between the camera and the cloud: how much there is out to space along this line, from the camera.
        float airHere = AirOut(-planet.xyz, dir);

        // Cloud throws light mostly onwards: it is brightest looked at towards the sun.
        float towards = dot(dir, sun.xyz);
        float onward = 0.64 / pow(max(1.36 - 1.2 * towards, 0.05), 1.5);
        float phase = 0.7 + 0.3 * min(onward / 0.4, 6.0);

        [loop] for (int k = 0; k < 128; k++)
        {
            if (k >= steps || through < 0.02)
                break;

            float t = gone < near ? from + gone : again + (gone - near);
            float3 p = dir * t;
            float h, rainy;
            float d = Cloud(p, true, t, h, rainy);
            if (d > 0.002)
            {
                // How much cloud is between here and the sun. Six looks, each nearly twice as far as the
                // last, out to about four times the depth of the cloud: far enough for one cloud to
                // shade another a long way off when the sun is low.
                float between = 0.0, reach = more.x * 0.08;
                float3 q = p;
                [loop] for (int j = 0; j < 6; j++)
                {
                    q += sun.xyz * reach;
                    float h2, r2;
                    between += Cloud(q, false, t, h2, r2) * reach * (1.0 + 1.2 * r2);
                    reach *= 1.9;
                }

                float thickness = 0.008 * ground.w * (1.0 + 1.2 * rainy);
                between *= 0.008 * ground.w;

                // Light that has bounced about inside the cloud gets further in than light straight from the sun.
                float sunlight = max(max(exp(-between), 0.7 * exp(-0.25 * between)), 0.22 * exp(-0.05 * between));

                float3 rel = p - planet.xyz;
                float noon = dot(normalize(rel), sun.xyz);
                float3 sunColour = Sunlight(rel);

                // Light from the sky all round, and off the ground below: this is what the underside of an overcast is lit by.
                float3 skyLight = SkyLight(noon) * (0.34 + 0.4 * h) * (1.0 - 0.4 * rainy);
                float3 shade = (sunColour * sunlight * phase + skyLight * tuneC.y) * ground.y;

                // Haze, when the air is not being walked as well: the air between the camera and this
                // bit of cloud takes some of its light out and puts its own in.
                if (tuneE.z > 0.0 && !ownAir)
                {
                    float kept = exp(-abs(airHere - AirOut(rel, dir)) * tuneF.x * 2.3e-5 * tuneE.z);
                    float3 haze = (sunColour * float3(0.33, 0.5, 0.9) * 0.55 + SkyLight(noon) * 0.25) * ground.y;
                    shade = shade * kept + haze * (1.0 - kept);
                }

                float stops = 1.0 - exp(-d * thickness * stride);
                light += through * stops * shade;
                reached += through * stops * t;
                counted += through * stops;
                through *= 1.0 - stops;
            }

            gone += stride;
        }

        if (counted > 0.001)
            o.far.r = reached / counted;
    }

    o.colour = float4(light, 1.0 - through);

    // With our own air: the air in front of the cloud over it, the air behind it showing through it.
    if (ownAir)
    {
        float3 l0, s0, l1, s1;
        AirWalk(dir, solid, counted > 0.001 ? o.far.r : 1e9, grain, l0, s0, l1, s1);
        float before = dot(s0, float3(0.3, 0.5, 0.2)), after = dot(s1, float3(0.3, 0.5, 0.2));
        o.colour = float4(l0 + s0 * (light + through * l1), 1.0 - before * through * after);
    }

    return o;
}

// 2. This frame's small picture laid into the kept one, at full size.
float4 PSKeep(VOut i) : SV_Target
{
    // The small picture was walked with its lines nudged, so what belongs here is a nudge back from here.
    float2 at = i.uv - shift.xy;
    float4 now = Now.SampleLevel(Smooth, at, 0);
    if (tuneD.z < 0.5)
        return now;

    float far = Far.SampleLevel(Exact, at, 0).r;
    if (far <= 0.0)
        return now;

    // Where this bit of cloud was on the screen last frame.
    float stretch;
    float3 dir = Line(i.uv, stretch);
    float3 place = dir * far - wasAt.xyz;
    float ahead = -dot(place, wasBack.xyz);
    if (ahead <= 1.0)
        return now;
    float2 before = float2(dot(place, wasRight.xyz) / (ahead * lens.x), dot(place, wasUp.xyz) / (ahead * lens.y));
    before = float2(before.x * 0.5 + 0.5, 0.5 - before.y * 0.5);
    if (any(before < 0.0) || any(before > 1.0))
        return now;

    float4 was = Was.SampleLevel(Smooth, before, 0);

    // What was kept is held to what the small picture has round here now, so cloud that has gone does not linger as a ghost.
    float4 a = Now.SampleLevel(Smooth, at + float2(shift.z, 0.0), 0), b = Now.SampleLevel(Smooth, at - float2(shift.z, 0.0), 0);
    float4 c = Now.SampleLevel(Smooth, at + float2(0.0, shift.w), 0), d = Now.SampleLevel(Smooth, at - float2(0.0, shift.w), 0);
    float4 least = min(now, min(min(a, b), min(c, d))), most = max(now, max(max(a, b), max(c, d)));

    // How strictly: with the camera still there is nothing to go wrong, and the kept picture is
    // left nearly alone so it can go on smoothing for as many frames as are asked for (held hard,
    // small bits of cloud flicker, because each frame's nudged picture catches them differently).
    // The more the camera moves or turns, the harder it is held.
    float4 room = (most - least) * lerp(4.0, 0.25, tuneF.z) + lerp(0.5, 0.01, tuneF.z);
    was = clamp(was, least - room, most + room);

    return lerp(was, now, tuneD.w);
}

// Before the game lights the world: cloud shadow on everything it drew, on a small picture...
float PSShade(VOut i) : SV_Target
{
    float stretch;
    float3 dir = Line(i.uv, stretch);
    float drawn = Depth.SampleLevel(Exact, i.uv, 0);
    if (drawn <= 0.0)
        return 0.0;
    return 1.0 - exp(-Shade(dir * (abs(lens.w / (drawn + lens.z)) * stretch), 5));
}

// ...which is then multiplied into the game's own picture of where the sun reaches (1 lit, 0 in
// shadow). The game's lighting takes it from there: only sunlight is cut, lamps and the light of
// the sky are not, and the game's haze goes over the shadow as it does over everything else.
float4 PSLay(VOut i) : SV_Target
{
    float2 cell = shift.zw * 0.75;
    float shade = (Lit.SampleLevel(Smooth, i.uv + cell, 0) + Lit.SampleLevel(Smooth, i.uv - cell, 0)
        + Lit.SampleLevel(Smooth, i.uv + float2(cell.x, -cell.y), 0) + Lit.SampleLevel(Smooth, i.uv + float2(-cell.x, cell.y), 0)) * 0.25;
    return 1.0 - shade * tuneE.x;
}

// 3. The kept picture put over the world.
float4 PSDraw(VOut i) : SV_Target
{
    float stretch;
    float3 dir = Line(i.uv, stretch);
    float solid = Solid(dir, i.uv, stretch);

    if (ground.z > 0.5)
    {
        // A field of the model, flat on the sphere of the cloud base, in false colour: blue low, green middle, red high.
        float2 below = Meets(dir, planet.w);
        clip(below.y - max(below.x, 0.0));
        float far = below.x > 0.0 ? below.x : below.y;
        clip(far);
        if (solid < far * 0.995)
            discard;
        float3 spot = normalize(dir * far - planet.xyz);
        float v = Map.SampleLevel(Round, MapPlace(spot), 0).b;
        float lit = saturate(dot(spot, sun.xyz) * 1.4 + 0.2);
        float3 shade = saturate(float3(v * 2.0 - 0.8, 1.0 - abs(v * 2.0 - 1.0), 1.2 - v * 2.0));
        return float4(shade * ground.y * (0.25 + lit) * 0.8, 0.8);
    }

    // The small picture's cells round here. They are joined up into a full-size one by how near
    // each is, but a cell only counts if what it saw was about as far off as what is here: so the
    // air in front of a ship is not smeared with the sky beside it.
    float2 size = 1.0 / shift.zw, at = (i.uv - shift.xy) * size - 0.5, corner = floor(at), part = at - corner;
    float4 air = 0.0;
    float shadow = 0.0, weights = 0.0, aired = 0.0;
    [unroll] for (int n = 0; n < 4; n++)
    {
        float2 step = float2(n & 1, n >> 1);
        float2 cell = (corner + step + 0.5) * shift.zw;
        float4 seen = Far.SampleLevel(Exact, cell, 0);
        float weight = (step.x > 0.5 ? part.x : 1.0 - part.x) * (step.y > 0.5 ? part.y : 1.0 - part.y) + 0.01;
        weight /= 0.03 + abs(min(seen.b, 1e6) - min(solid, 1e6)) / max(min(solid, 1e6), 1.0);
        shadow += seen.g * weight;
        weights += weight;

        // With our own air, only cells that worked the air out alone have it (the others have it in the kept picture).
        float has = tuneC.z > 0.5 ? seen.a : 1.0;
        air += Air.SampleLevel(Exact, cell, 0) * weight * has;
        aired += weight * has;
    }

    shadow /= weights;
    bool haveAir = aired > weights * 0.02;
    air /= max(aired, 1e-6);

    // The cloud itself, unless something solid is nearer than it.
    float from, to, again, until;
    bool cloudy = Slab(dir, from, to, again, until) && solid >= from;
    float4 cloud = cloudy ? Was.Load(int3(i.pos.xy, 0)) : float4(0.0, 0.0, 0.0, 0.0);

    // Cloud shadow laid over the picture: only if the game's own sunlight could not be given it.
    float shaded = 1.0 - shadow * tuneE.x * (1.0 - tuneF.w);

    if (tuneC.z > 0.5)
    {
        // Our own air. Where the cloud or the sky is seen, the kept picture has the air in it already;
        // where something solid is nearer, the air in front of it comes from the small picture.
        // (Right at the edge of the cloud's slab the cells round here may have none of the one wanted: the other is as good there.)
        if (cloudy || solid > 1e8 || !haveAir)
        {
            float4 kept = Was.Load(int3(i.pos.xy, 0));
            return float4(kept.rgb, 1.0 - (1.0 - kept.a) * shaded);
        }

        return float4(air.rgb, 1.0 - air.a * shaded);
    }

    // The game's air: shafts as a dimming and brightening of the picture. Shadowed air is darker,
    // but never dark: the sky still lights it. Seen from above the base, the air under it is behind the cloud.
    float seen = lerp(1.0, 1.0 - cloud.a, saturate(air.a));
    float shafts = 1.0 - 0.55 * (1.0 - exp(-air.g * tuneE.y * 1.5)) * seen;
    float3 beams = Sunlight(-planet.xyz) * float3(1.0, 0.95, 0.85) * air.b * tuneE.y * ground.y * 0.6 * seen;
    float shows = (1.0 - cloud.a) * shaded * shafts;
    return float4(cloud.rgb * shafts + beams, 1.0 - shows);
}";

        [StructLayout(LayoutKind.Sequential)]
        private struct Constants
        {
            public Vector4 Planet, Ground, Sun, Lens, Right, Up, Back, More, TuneA, TuneB, TuneC, TuneD, Shift, WasRight, WasUp, WasBack, WasAt, TuneE, TuneF, TuneG;
        }

        private const int PuffSide = 128;

        private static Device _device;
        private static DeviceContext _context;
        private static VertexShader _vs;
        private static PixelShader _walk, _keep, _draw, _shadeShader, _lay;
        private static Buffer _constants, _shadeConstants;
        private static BlendState _blend, _multiply;
        private static DeviceContext _shadeContext;
        private static Texture2D _shade;
        private static RenderTargetView _shadeTarget;
        private static ShaderResourceView _shadeView;
        private static int _shadeWide, _shadeTall, _shadeVersion = -1;
        private static readonly byte[] ShadeCells = new byte[WeatherMap.W * WeatherMap.H * 4];
        private static bool _shadeFailed;
        private static long _shadedTicks;       // when cloud shadow last went into the game's own sunlight
        private static readonly object Gate = new object();
        private static RasterizerState _raster;
        private static DepthStencilState _noDepth;
        private static SamplerState _round, _exact, _tile, _smooth;
        private static Texture2D _map;
        private static ShaderResourceView _mapView;
        private static Texture3D _puff;
        private static ShaderResourceView _puffView;
        private static Task<byte[]> _puffMaking;
        private static readonly byte[] Cells = new byte[WeatherMap.W * WeatherMap.H * 4];
        private static int _version = -1, _uploaded = -2;
        private static bool _failed;
        private static long _lastTicks;
        private static double _drift;      // rounds of the drifting of the lumps

        // The small picture of this frame's walk, how far off its cloud is, and the two full-size
        // pictures that take turns being the kept one and the one it is rebuilt into.
        private static Texture2D _now, _far, _air;
        private static RenderTargetView _nowTarget, _farTarget, _airTarget;
        private static ShaderResourceView _nowView, _farView, _airView;
        private static readonly Texture2D[] Kept = new Texture2D[2];
        private static readonly RenderTargetView[] KeptTarget = new RenderTargetView[2];
        private static readonly ShaderResourceView[] KeptView = new ShaderResourceView[2];
        private static int _wide, _tall, _smallWide, _smallTall, _keptNow, _frame;
        private static bool _keptGood;
        private static Vector3D _wasCamera;
        private static Vector3 _wasRight, _wasUp, _wasBack;

        private static string ShadowStatus = "not yet";

        /// <summary>For the menu: whether the clouds are being drawn, and if not, what is in the way.</summary>
        public static string Status = "Clouds: not drawn yet.";

        /// <summary>Render thread, once a frame, when the picture of the world is finished.</summary>
        public static void Draw(Device device, RenderTargetView target, int width, int height, Matrix view, Matrix projection)
        {
            lock (Gate)
                DrawHeld(device, target, width, height, view, projection);
        }

        // What every pass needs to know: where the planet and the sun are, the camera, and the settings of the cloud.
        private static Constants Basics(Vector3D centre, Vector3D camera, float groundRadius, float lowRadius, Vector3 sun, Matrix view, Matrix projection)
        {
            return new Constants
            {
                Planet = new Vector4((Vector3)(centre - camera), lowRadius + MathHelper.Clamp(WeatherState.SkyHeight, 200f, 30000f)),
                Ground = new Vector4(groundRadius, MathHelper.Clamp(WeatherState.SkyBright, 0f, 50f), WeatherState.SkyShow, MathHelper.Clamp(WeatherState.SkyOpacity, 0.02f, 4f)),
                Sun = new Vector4(sun, (float)_drift),
                Lens = new Vector4(1f / Math.Abs(projection.M11), 1f / Math.Abs(projection.M22), projection.M33, projection.M43),
                Right = new Vector4(view.M11, view.M21, view.M31, 0f),
                Up = new Vector4(view.M12, view.M22, view.M32, 0f),
                Back = new Vector4(view.M13, view.M23, view.M33, 0f),
                More = new Vector4(MathHelper.Clamp(WeatherState.SkyDepth, 300f, 12000f), MathHelper.Clamp(WeatherState.SkySteps, 8f, 128f), 0f, MathHelper.Clamp(WeatherState.CloudDrift, 0f, 1f) * lowRadius / 35f),
                TuneA = new Vector4(MathHelper.Clamp(WeatherState.CloudLump, 500f, 60000f), MathHelper.Clamp(WeatherState.CloudWisp, 100f, 20000f), MathHelper.Clamp(WeatherState.CloudErode, 0f, 1f), MathHelper.Clamp(WeatherState.CloudGroups, 0f, 0.9f)),
                TuneB = new Vector4(MathHelper.Clamp(WeatherState.CloudCover, 0.1f, 10f), MathHelper.Clamp(WeatherState.CloudShallow, 0.05f, 1f), MathHelper.Clamp(WeatherState.CloudRise, 0f, 10f), MathHelper.Clamp(WeatherState.CloudBillow, 0f, 1f)),
                TuneC = new Vector4(MathHelper.Clamp(WeatherState.CloudSwirl, 0f, 3f), MathHelper.Clamp(WeatherState.CloudUnderlight, 0f, 4f), WeatherState.OwnAir ? 1f : 0f, 0f),
                TuneG = new Vector4(MathHelper.Clamp(WeatherState.AirBright, 0f, 20f), MathHelper.Clamp(WeatherState.AirMist, 0f, 40f), 0f, 0f),
                TuneD = new Vector4(MathHelper.Clamp(WeatherState.CloudSharp, 1f, 16f), 0f, 0f, 1f),
                TuneE = new Vector4(MathHelper.Clamp(WeatherState.CloudGroundShadow, 0f, 1f), MathHelper.Clamp(WeatherState.CloudRays, 0f, 8f), MathHelper.Clamp(WeatherState.CloudHaze, 0f, 8f), MathHelper.Clamp(WeatherState.CloudSunset, 0f, 8f)),
                TuneF = new Vector4(MathHelper.Clamp(WeatherState.AirDepth, 1000f, 12000f), lowRadius, 0f, 0f),
            };
        }

        /// <summary>
        /// The game's shadow maps and the settings that go with them, as last seen at its lighting step
        /// (SunShadow.cs). With these the air can be asked whether a ship or a ridge stands between it and the sun.
        /// </summary>
        public static volatile ShaderResourceView ShadowMaps;
        public static volatile Buffer ShadowSettings;

        private static long _drawnTicks;

        /// <summary>True while the cloud and air are being drawn each frame: the game's own air may then be left out.</summary>
        public static bool Alive => !_failed && (System.Diagnostics.Stopwatch.GetTimestamp() - _drawnTicks) < System.Diagnostics.Stopwatch.Frequency / 2;

        /// <summary>
        /// On whichever thread the game is setting its lighting down on, just before it lights the
        /// world: works out cloud shadow on everything the game drew and multiplies it into the game's
        /// own picture of where the sun reaches. `gameContext` is the list of drawing the game is
        /// writing; ours is written to a list of our own and played into it, which leaves the game's
        /// own settings as they were.
        /// </summary>
        public static void Shadow(Device device, DeviceContext gameContext, RenderTargetView mask, Matrix view, Matrix projection)
        {
            if (_shadeFailed || _failed || device == null || gameContext == null || mask == null)
                return;
            if (!WeatherState.SkyModel || !WeatherState.CloudSunShadow || WeatherState.SkyShow != 0 || WeatherState.CloudGroundShadow <= 0f)
                return;

            lock (Gate)
            {
                try
                {
                    if (!ReferenceEquals(device, _device) || _puffView == null)
                        return;     // the cloud drawing has not set itself up yet
                    if (!WeatherMap.Read(ShadeCells, ref _shadeVersion, out Vector3D centre, out float groundRadius, out float lowRadius, out Vector3 sun))
                        return;

                    ShaderResourceView depth = ShelterFeed.SceneDepth();
                    if (depth == null || Math.Abs(projection.M11) < 1e-4f || Math.Abs(projection.M22) < 1e-4f)
                        return;

                    int wide, tall;
                    using (var picture = mask.ResourceAs<Texture2D>())
                    {
                        wide = picture.Description.Width;
                        tall = picture.Description.Height;
                    }

                    int smallWide = (wide + 1) / 2, smallTall = (tall + 1) / 2;
                    if (_shade == null || smallWide != _shadeWide || smallTall != _shadeTall)
                    {
                        Dispose(ref _shadeView);
                        Dispose(ref _shadeTarget);
                        Dispose(ref _shade);
                        Target(device, smallWide, smallTall, Format.R16_Float, out _shade, out _shadeTarget, out _shadeView);
                        _shadeWide = smallWide;
                        _shadeTall = smallTall;
                    }

                    Constants data = Basics(centre, ShelterFeed.CameraNow, groundRadius, lowRadius, sun, view, projection);
                    data.Shift = new Vector4(0f, 0f, 1f / smallWide, 1f / smallTall);

                    DeviceContext context = _shadeContext;
                    context.UpdateSubresource(ref data, _shadeConstants);
                    context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                    context.InputAssembler.InputLayout = null;
                    context.VertexShader.Set(_vs);
                    context.PixelShader.SetConstantBuffer(0, _shadeConstants);
                    context.PixelShader.SetSampler(0, _round);
                    context.PixelShader.SetSampler(1, _exact);
                    context.PixelShader.SetSampler(2, _tile);
                    context.PixelShader.SetSampler(3, _smooth);
                    context.Rasterizer.State = _raster;
                    context.OutputMerger.SetDepthStencilState(_noDepth);

                    // The shadow, small.
                    context.OutputMerger.SetBlendState(null);
                    context.OutputMerger.SetRenderTargets(_shadeTarget);
                    context.Rasterizer.SetViewport(0, 0, smallWide, smallTall);
                    context.PixelShader.Set(_shadeShader);
                    context.PixelShader.SetShaderResource(0, _mapView);
                    context.PixelShader.SetShaderResource(1, depth);
                    context.PixelShader.SetShaderResource(2, _puffView);
                    context.Draw(3, 0);

                    // Multiplied into the game's picture of where the sun reaches.
                    context.OutputMerger.SetRenderTargets(mask);
                    context.OutputMerger.SetBlendState(_multiply);
                    context.Rasterizer.SetViewport(0, 0, wide, tall);
                    context.PixelShader.Set(_lay);
                    context.PixelShader.SetShaderResource(7, _shadeView);
                    context.Draw(3, 0);
                    context.PixelShader.SetShaderResource(7, null);
                    context.PixelShader.SetShaderResource(1, null);
                    context.OutputMerger.SetRenderTargets((RenderTargetView)null);

                    using (CommandList commands = context.FinishCommandList(false))
                        gameContext.ExecuteCommandList(commands, true);

                    _shadedTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                }
                catch (Exception ex)
                {
                    _shadeFailed = true;
                    Plugin.Log("Cloud shadow in the game's sunlight stopped (shadow will be laid over the finished picture instead): " + ex);
                }
            }
        }

        private static void DrawHeld(Device device, RenderTargetView target, int width, int height, Matrix view, Matrix projection)
        {
            if (_failed || device == null || target == null || !WeatherState.SkyModel)
                return;

            try
            {
                if (!WeatherMap.Read(Cells, ref _version, out Vector3D centre, out float groundRadius, out float topRadius, out Vector3 sun))
                {
                    Status = "Clouds: waiting for the weather model.";
                    return;
                }

                ShaderResourceView depth = ShelterFeed.SceneDepth();
                if (depth == null || Math.Abs(projection.M11) < 1e-4f || Math.Abs(projection.M22) < 1e-4f)
                {
                    Status = "Clouds: not drawn, the game's depth picture is not to hand.";
                    return;
                }

                // The block of noise takes a moment to work out: done once, off to the side, and nothing is drawn until it is ready.
                if (_puffMaking == null)
                    _puffMaking = Task.Run(() => MakePuff(PuffSide));
                if (!_puffMaking.IsCompleted)
                {
                    Status = "Clouds: working out the noise.";
                    return;
                }

                if (!ReferenceEquals(device, _device))
                {
                    Release();
                    Create(device, _puffMaking.Result);
                }

                int scale = MathHelper.Clamp((int)(WeatherState.CloudScale + 0.5f), 1, 4);
                int smallWide = (width + scale - 1) / scale, smallTall = (height + scale - 1) / scale;
                if (width != _wide || height != _tall || smallWide != _smallWide || smallTall != _smallTall)
                    Pictures(device, width, height, smallWide, smallTall);

                Vector3D camera = ShelterFeed.CameraNow;
                float cloudRadius = topRadius + MathHelper.Clamp(WeatherState.SkyHeight, 200f, 30000f);

                // One round of the drift takes about 25 seconds at the usual time speed, and goes with it.
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                double passed = _lastTicks == 0 ? 0.0 : (now - _lastTicks) / (double)System.Diagnostics.Stopwatch.Frequency;
                _lastTicks = now;
                _drift = (_drift + Math.Min(passed, 0.1) * MathHelper.Clamp(WeatherState.SkySpeed, 0f, 600f) / 120.0 / 25.0) % 64.0;

                // The camera's axes in the world are the rows of the view turned back (it only turns).
                var right = new Vector3(view.M11, view.M21, view.M31);
                var up = new Vector3(view.M12, view.M22, view.M32);
                var back = new Vector3(view.M13, view.M23, view.M33);

                // The kept picture is only built on if it is of the frame before this, from near enough the same place.
                Vector3D moved = _wasCamera - camera;
                bool cloud = WeatherState.SkyShow == 0;
                if (passed > 0.5 || moved.LengthSquared() > 2000.0 * 2000.0 || !cloud)
                    _keptGood = false;

                // A different nudge each frame, going round a set of sixteen that fill a pixel of the small picture evenly.
                _frame = (_frame + 1) % 1024;
                float nudgeX = (Spread(_frame % 16 + 1, 2) - 0.5f) / smallWide, nudgeY = (Spread(_frame % 16 + 1, 3) - 0.5f) / smallTall;
                float frames = MathHelper.Clamp(WeatherState.CloudFrames, 1f, 256f);
                float stirred = MathHelper.Clamp((1f - Vector3.Dot(back, _wasBack)) * 4000f + (float)moved.Length() / 15f, 0f, 1f);

                // Has cloud shadow gone into the game's own sunlight this frame? Then it is not laid over the picture as well.
                bool shaded = !_shadeFailed && WeatherState.CloudSunShadow && (now - _shadedTicks) < System.Diagnostics.Stopwatch.Frequency / 4;
                ShadowStatus = shaded ? "in the game's own sunlight" : "laid over the finished picture";

                Constants data = Basics(centre, camera, groundRadius, topRadius, sun, view, projection);
                data.TuneD = new Vector4(data.TuneD.X, _frame, _keptGood ? 1f : 0f, 1f / frames);
                data.Shift = new Vector4(nudgeX, nudgeY, 1f / smallWide, 1f / smallTall);
                data.WasRight = new Vector4(_wasRight, 0f);
                data.WasUp = new Vector4(_wasUp, 0f);
                data.WasBack = new Vector4(_wasBack, 0f);
                data.WasAt = new Vector4((Vector3)moved, 0f);
                data.TuneF.Z = stirred;
                data.TuneF.W = shaded ? 1f : 0f;

                ShaderResourceView maps = ShadowMaps;
                Buffer mapSettings = ShadowSettings;
                bool mapped = maps != null && mapSettings != null && !maps.IsDisposed && !mapSettings.IsDisposed;
                data.TuneC.W = mapped ? 1f : 0f;

                _context.UpdateSubresource(ref data, _constants);
                if (_uploaded != _version)
                {
                    _context.UpdateSubresource(Cells, _map, 0, WeatherMap.W * 4);
                    _uploaded = _version;
                }

                _context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                _context.InputAssembler.InputLayout = null;
                _context.VertexShader.Set(_vs);
                _context.PixelShader.SetConstantBuffer(0, _constants);
                _context.PixelShader.SetSampler(0, _round);
                _context.PixelShader.SetSampler(1, _exact);
                _context.PixelShader.SetSampler(2, _tile);
                _context.PixelShader.SetSampler(3, _smooth);
                _context.Rasterizer.State = _raster;
                _context.OutputMerger.SetDepthStencilState(_noDepth);

                int into = 1 - _keptNow;
                if (cloud)
                {
                    // 1. The walk.
                    _context.OutputMerger.SetBlendState(null);
                    _context.OutputMerger.SetRenderTargets((DepthStencilView)null, _nowTarget, _farTarget, _airTarget);
                    _context.Rasterizer.SetViewport(0, 0, smallWide, smallTall);
                    _context.PixelShader.Set(_walk);
                    _context.PixelShader.SetShaderResource(0, _mapView);
                    _context.PixelShader.SetShaderResource(1, depth);
                    _context.PixelShader.SetShaderResource(2, _puffView);
                    if (mapped)
                    {
                        _context.PixelShader.SetConstantBuffer(4, mapSettings);
                        _context.PixelShader.SetShaderResource(8, maps);
                    }

                    _context.Draw(3, 0);
                    _context.PixelShader.SetShaderResource(8, null);
                    _context.PixelShader.SetConstantBuffer(4, null);

                    // 2. Laid into the kept picture.
                    _context.OutputMerger.SetRenderTargets(KeptTarget[into]);
                    _context.Rasterizer.SetViewport(0, 0, width, height);
                    _context.PixelShader.Set(_keep);
                    _context.PixelShader.SetShaderResource(3, _nowView);
                    _context.PixelShader.SetShaderResource(4, _farView);
                    _context.PixelShader.SetShaderResource(5, KeptView[_keptNow]);
                    _context.Draw(3, 0);
                }

                // 3. Over the world.
                _context.OutputMerger.SetRenderTargets(target);
                _context.OutputMerger.SetBlendState(_blend);
                _context.Rasterizer.SetViewport(0, 0, width, height);
                _context.PixelShader.Set(_draw);
                _context.PixelShader.SetShaderResource(0, _mapView);
                _context.PixelShader.SetShaderResource(1, depth);
                _context.PixelShader.SetShaderResource(5, KeptView[into]);
                _context.PixelShader.SetShaderResource(6, _airView);
                _context.PixelShader.SetShaderResource(4, _farView);
                _context.Draw(3, 0);

                // Nothing of ours left bound: these are drawn into again next frame.
                _context.PixelShader.SetShaderResource(6, null);
                _context.PixelShader.SetShaderResource(3, null);
                _context.PixelShader.SetShaderResource(4, null);
                _context.PixelShader.SetShaderResource(5, null);

                using (CommandList commands = _context.FinishCommandList(false))
                    device.ImmediateContext.ExecuteCommandList(commands, true);

                if (cloud)
                {
                    _keptNow = into;
                    _keptGood = true;
                    _drawnTicks = now;
                }

                _wasCamera = camera;
                _wasRight = right;
                _wasUp = up;
                _wasBack = back;

                Status = "Clouds: drawn, base at " + ((cloudRadius - topRadius) / 1000f).ToString("0.0") + " km over the low ground, you are "
                    + (((float)(camera - centre).Length() - cloudRadius) / 1000f).ToString("0.0") + " km above the base.\nWalked at "
                    + smallWide + " by " + smallTall + ", shown at " + width + " by " + height + ".\nShadow on the ground: " + ShadowStatus + ".";
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Log("Cloud drawing stopped: " + ex);
                Status = "Clouds: stopped (" + ex.Message + ").";
                Release();
            }
        }

        // A number from 0 to 1 that, taken in order, fills the range evenly (a Halton sequence).
        private static float Spread(int index, int by)
        {
            float result = 0f, share = 1f / by;
            while (index > 0)
            {
                result += share * (index % by);
                index /= by;
                share /= by;
            }

            return result;
        }

        /// <summary>For running outside the game (tools\sim-check.ps1): do the shaders build, and is the noise sound?</summary>
        public static string SelfCheck()
        {
            try
            {
                using (ShaderBytecode.Compile(ShaderSource, "VS", "vs_5_0"))
                using (ShaderBytecode.Compile(ShaderSource, "PSWalk", "ps_5_0"))
                using (ShaderBytecode.Compile(ShaderSource, "PSKeep", "ps_5_0"))
                using (ShaderBytecode.Compile(ShaderSource, "PSDraw", "ps_5_0"))
                using (ShaderBytecode.Compile(ShaderSource, "PSShade", "ps_5_0"))
                using (ShaderBytecode.Compile(ShaderSource, "PSLay", "ps_5_0"))
                {
                }

                var watch = System.Diagnostics.Stopwatch.StartNew();
                byte[] puff = MakePuff(PuffSide);
                watch.Stop();
                double lumps = 0, wisps = 0;
                int low = 255, high = 0;
                for (int n = 0; n < puff.Length; n += 4)
                {
                    lumps += puff[n];
                    wisps += puff[n + 2];
                    low = Math.Min(low, puff[n]);
                    high = Math.Max(high, puff[n]);
                }

                int count = puff.Length / 4;
                return "ok: shaders build; noise made in " + watch.ElapsedMilliseconds + " ms, soft noise mean " + (lumps / count / 255.0).ToString("0.00")
                    + " (from " + (low / 255.0).ToString("0.00") + " to " + (high / 255.0).ToString("0.00") + "), wisps mean " + (wisps / count / 255.0).ToString("0.00");
            }
            catch (Exception ex)
            {
                return "FAILED: " + ex.Message;
            }
        }

        /// <summary>
        /// For looking at outside the game (tools\sim-check.ps1 -Clouds): draws the clouds of a map
        /// (two bytes a cell: cloud, rain) with the computer's own software drawing, from one of a few
        /// set places, and saves the picture. 0 from orbit, 1 from the ground, 2 from just above the tops,
        /// 3 from the ground under the thickest cloud. It goes through all three goes of the real
        /// drawing, a few frames over, at half size, so the picture is what the game would show.
        /// </summary>
        public static string Picture(byte[] cloudAndRain, string path, int place)
        {
            const int wide = 640, tall = 360, smallWide = 320, smallTall = 180, rounds = 12;
            bool dusk = place == 4;
            if (dusk)
                place = 2;
            try
            {
                using (var device = new Device(DriverType.Warp, DeviceCreationFlags.None))
                {
                    Release();
                    Create(device, MakePuff(PuffSide));
                    Pictures(device, wide, tall, smallWide, smallTall);
                    int thickest = 0;
                    for (int n = 0; n < WeatherMap.W * WeatherMap.H; n++)
                    {
                        Cells[n * 4] = cloudAndRain[n * 2];
                        Cells[n * 4 + 1] = cloudAndRain[n * 2 + 1];
                        Cells[n * 4 + 2] = 160;     // a steady wind to the east
                        Cells[n * 4 + 3] = 128;
                        if (cloudAndRain[n * 2] > cloudAndRain[thickest * 2])
                            thickest = n;
                    }

                    DeviceContext context = device.ImmediateContext;
                    context.UpdateSubresource(Cells, _map, 0, WeatherMap.W * 4);

                    // Where the camera is: over (or under) a spot on the planet, looking along its east.
                    int cell = place == 3 ? thickest : (WeatherMap.W / 3 + (WeatherMap.H * 2 / 5) * WeatherMap.W);
                    float lat = (0.5f - (cell / WeatherMap.W + 0.5f) / WeatherMap.H) * MathHelper.Pi, lon = ((cell % WeatherMap.W + 0.5f) / WeatherMap.W) * MathHelper.TwoPi - MathHelper.Pi;
                    var out_ = new Vector3((float)(Math.Cos(lat) * Math.Cos(lon)), (float)Math.Sin(lat), (float)(Math.Cos(lat) * Math.Sin(lon)));
                    Vector3 east = Vector3.Normalize(new Vector3(-out_.Z, 0f, out_.X)), north = Vector3.Cross(east, out_);
                    const float low = 60000f, baseHeight = 2000f, depthOfCloud = 3500f;
                    float height = place == 0 ? 90000f : place == 2 ? baseHeight + depthOfCloud + 1200f : 150f;
                    float pitch = MathHelper.ToRadians(place == 0 ? -90f : place == 2 ? -12f : place == 3 ? 35f : 18f);
                    Vector3 forward = Vector3.Normalize(east * (float)Math.Cos(pitch) + out_ * (float)Math.Sin(pitch));
                    Vector3 right = Vector3.Normalize(Vector3.Cross(forward, place == 0 ? north : out_));
                    Vector3 up = Vector3.Cross(right, forward);
                    Vector3 sun = dusk ? Vector3.Normalize(out_ * -0.04f + east * 1f + north * 0.25f) : Vector3.Normalize(out_ * 0.75f + east * 0.5f + north * 0.45f);

                    var colour = new Texture2DDescription
                    {
                        Width = wide, Height = tall, ArraySize = 1, MipLevels = 1, Format = Format.R8G8B8A8_UNorm,
                        SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget,
                    };
                    var nothing = new Texture2DDescription
                    {
                        Width = 1, Height = 1, ArraySize = 1, MipLevels = 1, Format = Format.R32_Float,
                        SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                    };
                    Texture2DDescription copy = colour;
                    copy.Usage = ResourceUsage.Staging;
                    copy.BindFlags = BindFlags.None;
                    copy.CpuAccessFlags = CpuAccessFlags.Read;

                    using (var picture = new Texture2D(device, colour))
                    using (var target = new RenderTargetView(device, picture))
                    using (var empty = new Texture2D(device, nothing))
                    using (var emptyView = new ShaderResourceView(device, empty))
                    using (var read = new Texture2D(device, copy))
                    {
                        context.UpdateSubresource(new[] { 0f }, empty);
                        context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                        context.VertexShader.Set(_vs);
                        context.PixelShader.SetConstantBuffer(0, _constants);
                        context.PixelShader.SetSampler(0, _round);
                        context.PixelShader.SetSampler(1, _exact);
                        context.PixelShader.SetSampler(2, _tile);
                        context.PixelShader.SetSampler(3, _smooth);
                        context.Rasterizer.State = _raster;
                        context.OutputMerger.SetDepthStencilState(_noDepth);

                        int kept = 0;
                        for (int round = 0; round < rounds; round++)
                        {
                            var data = new Constants
                            {
                                Planet = new Vector4(-out_ * (low + height), low + baseHeight),
                                Ground = new Vector4(low - 300f, 0.8f, 0f, WeatherState.SkyOpacity),
                                Sun = new Vector4(sun, 0.3f),
                                Lens = new Vector4(0.9f * wide / tall * 0.75f, 0.675f, 0f, 1f),
                                Right = new Vector4(right, 0f),
                                Up = new Vector4(up, 0f),
                                Back = new Vector4(-forward, 0f),
                                More = new Vector4(depthOfCloud, 48f, 0f, WeatherState.CloudDrift * low / 35f),
                                TuneA = new Vector4(WeatherState.CloudLump, WeatherState.CloudWisp, WeatherState.CloudErode, WeatherState.CloudGroups),
                                TuneB = new Vector4(WeatherState.CloudCover, WeatherState.CloudShallow, WeatherState.CloudRise, WeatherState.CloudBillow),
                                TuneC = new Vector4(WeatherState.CloudSwirl, WeatherState.CloudUnderlight, WeatherState.OwnAir ? 1f : 0f, 0f),
                                TuneD = new Vector4(WeatherState.CloudSharp, round, round > 0 ? 1f : 0f, 1f / Math.Min(round + 1, 12)),
                                Shift = new Vector4((Spread(round % 16 + 1, 2) - 0.5f) / smallWide, (Spread(round % 16 + 1, 3) - 0.5f) / smallTall, 1f / smallWide, 1f / smallTall),
                                WasRight = new Vector4(right, 0f),
                                WasUp = new Vector4(up, 0f),
                                WasBack = new Vector4(-forward, 0f),
                                WasAt = Vector4.Zero,
                                TuneE = new Vector4(WeatherState.CloudGroundShadow, WeatherState.CloudRays, WeatherState.CloudHaze, WeatherState.CloudSunset),
                                TuneF = new Vector4(WeatherState.AirDepth, low, 0f, 0f),
                                TuneG = new Vector4(WeatherState.AirBright, WeatherState.AirMist, 0f, 0f),
                            };
                            context.UpdateSubresource(ref data, _constants);

                            int into = 1 - kept;
                            context.OutputMerger.SetBlendState(null);
                            context.OutputMerger.SetRenderTargets((DepthStencilView)null, _nowTarget, _farTarget, _airTarget);
                            context.Rasterizer.SetViewport(0, 0, smallWide, smallTall);
                            context.PixelShader.Set(_walk);
                            context.PixelShader.SetShaderResource(0, _mapView);
                            context.PixelShader.SetShaderResource(1, emptyView);
                            context.PixelShader.SetShaderResource(2, _puffView);
                            context.Draw(3, 0);

                            context.OutputMerger.SetRenderTargets(KeptTarget[into]);
                            context.Rasterizer.SetViewport(0, 0, wide, tall);
                            context.PixelShader.Set(_keep);
                            context.PixelShader.SetShaderResource(3, _nowView);
                            context.PixelShader.SetShaderResource(4, _farView);
                            context.PixelShader.SetShaderResource(5, KeptView[kept]);
                            context.Draw(3, 0);
                            context.PixelShader.SetShaderResource(3, null);
                            context.PixelShader.SetShaderResource(4, null);
                            context.PixelShader.SetShaderResource(5, null);
                            kept = into;
                        }

                        // Something to see the cloud against: black space from orbit, a blue sky otherwise.
                        context.OutputMerger.SetRenderTargets(target);
                        context.ClearRenderTargetView(target, (place == 0 || WeatherState.OwnAir) ? new SharpDX.Mathematics.Interop.RawColor4(0.02f, 0.03f, 0.05f, 1f) : new SharpDX.Mathematics.Interop.RawColor4(0.16f, 0.32f, 0.62f, 1f));
                        context.OutputMerger.SetBlendState(_blend);
                        context.PixelShader.Set(_draw);
                        context.PixelShader.SetShaderResource(5, KeptView[kept]);
                        context.PixelShader.SetShaderResource(6, _airView);
                        context.PixelShader.SetShaderResource(4, _farView);
                        context.PixelShader.SetShaderResource(1, emptyView);
                        context.Draw(3, 0);
                        context.PixelShader.SetShaderResource(4, null);
                        context.PixelShader.SetShaderResource(5, null);
                        context.PixelShader.SetShaderResource(6, null);
                        context.CopyResource(picture, read);

                        DataBox box = context.MapSubresource(read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        using (var bitmap = new System.Drawing.Bitmap(wide, tall, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                        {
                            System.Drawing.Imaging.BitmapData bits = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, wide, tall), System.Drawing.Imaging.ImageLockMode.WriteOnly, bitmap.PixelFormat);
                            for (int y = 0; y < tall; y++)
                            {
                                byte* from = (byte*)box.DataPointer + y * box.RowPitch, to = (byte*)bits.Scan0 + y * bits.Stride;
                                for (int x = 0; x < wide; x++)
                                {
                                    to[x * 4] = from[x * 4 + 2];
                                    to[x * 4 + 1] = from[x * 4 + 1];
                                    to[x * 4 + 2] = from[x * 4];
                                    to[x * 4 + 3] = 255;
                                }
                            }

                            bitmap.UnlockBits(bits);
                            bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                        }

                        context.UnmapSubresource(read, 0);
                    }

                    Release();
                }

                return "ok: " + path;
            }
            catch (Exception ex)
            {
                Release();
                return "FAILED: " + ex;
            }
        }

        // ---- the block of noise -------------------------------------------------------------------------------------

        // Four bytes a cell: soft noise (the kind known as Perlin or value noise: smooth rises and
        // falls), rounded billows (the kind known as Worley or cell noise: the cauliflower look of
        // heaped cloud), wisps (smaller cells, turned inside out, for eating the edges), and a second
        // soft noise. All repeat exactly. How they are mixed is set in the menu and done when drawing.
        private static byte[] MakePuff(int side)
        {
            var data = new byte[side * side * side * 4];
            Parallel.For(0, side, z =>
            {
                float fz = (z + 0.5f) / side;
                for (int y = 0; y < side; y++)
                {
                    float fy = (y + 0.5f) / side;
                    for (int x = 0; x < side; x++)
                    {
                        float fx = (x + 0.5f) / side;
                        float soft = Soft(fx, fy, fz, 4, 0) * 0.5f + Soft(fx, fy, fz, 8, 0) * 0.3f + Soft(fx, fy, fz, 16, 0) * 0.2f;
                        float other = Soft(fx, fy, fz, 4, 77) * 0.5f + Soft(fx, fy, fz, 8, 77) * 0.3f + Soft(fx, fy, fz, 16, 77) * 0.2f;
                        float round = Rounds(fx, fy, fz, 4, 11) * 0.55f + Rounds(fx, fy, fz, 9, 23) * 0.3f + Rounds(fx, fy, fz, 19, 29) * 0.15f;
                        float wisps = 1f - (Rounds(fx, fy, fz, 6, 37) * 0.5f + Rounds(fx, fy, fz, 13, 51) * 0.3f + Rounds(fx, fy, fz, 27, 63) * 0.2f);
                        int at = (x + (y + z * side) * side) * 4;
                        data[at] = (byte)(MathHelper.Clamp(soft, 0f, 1f) * 255f);
                        data[at + 1] = (byte)(MathHelper.Clamp(round, 0f, 1f) * 255f);
                        data[at + 2] = (byte)(MathHelper.Clamp(wisps, 0f, 1f) * 255f);
                        data[at + 3] = (byte)(MathHelper.Clamp(other, 0f, 1f) * 255f);
                    }
                }
            });

            return data;
        }

        private static float Hash(int x, int y, int z, int seed)
        {
            uint h = (uint)(x * 374761393 + y * 668265263 + z * 1440662683 + seed * 362437);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / 16777215f;
        }

        private static int Wrap(int v, int period)
        {
            return ((v % period) + period) % period;
        }

        // Smooth noise that repeats after `period` cells. 0 to 1.
        private static float Soft(float fx, float fy, float fz, int period, int seed)
        {
            float x = fx * period, y = fy * period, z = fz * period;
            int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y), iz = (int)Math.Floor(z);
            float tx = x - ix, ty = y - iy, tz = z - iz;
            tx = tx * tx * (3f - 2f * tx);
            ty = ty * ty * (3f - 2f * ty);
            tz = tz * tz * (3f - 2f * tz);
            int x0 = Wrap(ix, period), x1 = Wrap(ix + 1, period), y0 = Wrap(iy, period), y1 = Wrap(iy + 1, period), z0 = Wrap(iz, period), z1 = Wrap(iz + 1, period);
            int s = period + seed;
            float a = MathHelper.Lerp(MathHelper.Lerp(Hash(x0, y0, z0, s), Hash(x1, y0, z0, s), tx), MathHelper.Lerp(Hash(x0, y1, z0, s), Hash(x1, y1, z0, s), tx), ty);
            float b = MathHelper.Lerp(MathHelper.Lerp(Hash(x0, y0, z1, s), Hash(x1, y0, z1, s), tx), MathHelper.Lerp(Hash(x0, y1, z1, s), Hash(x1, y1, z1, s), tx), ty);
            return MathHelper.Lerp(a, b, tz);
        }

        // Rounded cells: 1 at a cell's own point, falling away to 0 between points. Repeats after `period` cells.
        private static float Rounds(float fx, float fy, float fz, int period, int seed)
        {
            float x = fx * period, y = fy * period, z = fz * period;
            int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y), iz = (int)Math.Floor(z);
            float nearest = 9f;
            for (int dz = -1; dz <= 1; dz++)
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int cx = ix + dx, cy = iy + dy, cz = iz + dz;
                int wx = Wrap(cx, period), wy = Wrap(cy, period), wz = Wrap(cz, period);
                float px = cx + Hash(wx, wy, wz, seed), py = cy + Hash(wx, wy, wz, seed + 1), pz = cz + Hash(wx, wy, wz, seed + 2);
                float ex = px - x, ey = py - y, ez = pz - z;
                nearest = Math.Min(nearest, ex * ex + ey * ey + ez * ez);
            }

            return MathHelper.Clamp(1f - (float)Math.Sqrt(nearest), 0f, 1f);
        }

        // ---- the graphics card's side ---------------------------------------------------------------------------------

        private static void Create(Device device, byte[] puff)
        {
            _device = device;
            _context = new DeviceContext(device);
            using (CompilationResult vs = ShaderBytecode.Compile(ShaderSource, "VS", "vs_5_0"))
            using (CompilationResult walk = ShaderBytecode.Compile(ShaderSource, "PSWalk", "ps_5_0"))
            using (CompilationResult keep = ShaderBytecode.Compile(ShaderSource, "PSKeep", "ps_5_0"))
            using (CompilationResult draw = ShaderBytecode.Compile(ShaderSource, "PSDraw", "ps_5_0"))
            using (CompilationResult shade = ShaderBytecode.Compile(ShaderSource, "PSShade", "ps_5_0"))
            using (CompilationResult lay = ShaderBytecode.Compile(ShaderSource, "PSLay", "ps_5_0"))
            {
                _shadeShader = new PixelShader(device, shade.Bytecode);
                _lay = new PixelShader(device, lay.Bytecode);
                _vs = new VertexShader(device, vs.Bytecode);
                _walk = new PixelShader(device, walk.Bytecode);
                _keep = new PixelShader(device, keep.Bytecode);
                _draw = new PixelShader(device, draw.Bytecode);
            }

            _constants = new Buffer(device, new BufferDescription(sizeof(Constants), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));

            // What is drawn is the cloud's own light, already cut down by how much of it there is; what is behind is cut by the rest.
            BlendStateDescription blend = BlendStateDescription.Default();
            blend.RenderTarget[0] = new RenderTargetBlendDescription
            {
                IsBlendEnabled = true,
                SourceBlend = BlendOption.One,
                DestinationBlend = BlendOption.InverseSourceAlpha,
                BlendOperation = BlendOperation.Add,
                SourceAlphaBlend = BlendOption.Zero,
                DestinationAlphaBlend = BlendOption.One,
                AlphaBlendOperation = BlendOperation.Add,
                RenderTargetWriteMask = ColorWriteMaskFlags.Red | ColorWriteMaskFlags.Green | ColorWriteMaskFlags.Blue,
            };
            _blend = new BlendState(device, blend);

            // For cloud shadow into the game's picture of where the sun reaches: what is there is multiplied by what is drawn.
            BlendStateDescription multiply = BlendStateDescription.Default();
            multiply.RenderTarget[0] = new RenderTargetBlendDescription
            {
                IsBlendEnabled = true,
                SourceBlend = BlendOption.Zero,
                DestinationBlend = BlendOption.SourceColor,
                BlendOperation = BlendOperation.Add,
                SourceAlphaBlend = BlendOption.Zero,
                DestinationAlphaBlend = BlendOption.SourceAlpha,
                AlphaBlendOperation = BlendOperation.Add,
                RenderTargetWriteMask = ColorWriteMaskFlags.All,
            };
            _multiply = new BlendState(device, multiply);
            _shadeContext = new DeviceContext(device);
            _shadeConstants = new Buffer(device, new BufferDescription(sizeof(Constants), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));

            RasterizerStateDescription raster = RasterizerStateDescription.Default();
            raster.CullMode = CullMode.None;
            raster.IsDepthClipEnabled = false;
            _raster = new RasterizerState(device, raster);

            DepthStencilStateDescription depth = DepthStencilStateDescription.Default();
            depth.IsDepthEnabled = false;
            depth.DepthWriteMask = DepthWriteMask.Zero;
            _noDepth = new DepthStencilState(device, depth);

            _round = Sampler(device, Filter.MinMagMipLinear, TextureAddressMode.Wrap, TextureAddressMode.Clamp);
            _exact = Sampler(device, Filter.MinMagMipPoint, TextureAddressMode.Clamp, TextureAddressMode.Clamp);
            _tile = Sampler(device, Filter.MinMagMipLinear, TextureAddressMode.Wrap, TextureAddressMode.Wrap);
            _smooth = Sampler(device, Filter.MinMagMipLinear, TextureAddressMode.Clamp, TextureAddressMode.Clamp);

            _map = new Texture2D(device, new Texture2DDescription
            {
                Width = WeatherMap.W,
                Height = WeatherMap.H,
                ArraySize = 1,
                MipLevels = 1,
                Format = Format.R8G8B8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource,
            });
            _mapView = new ShaderResourceView(device, _map);
            _uploaded = -2;

            fixed (byte* start = puff)
            {
                _puff = new Texture3D(device, new Texture3DDescription
                {
                    Width = PuffSide,
                    Height = PuffSide,
                    Depth = PuffSide,
                    MipLevels = 1,
                    Format = Format.R8G8B8A8_UNorm,
                    Usage = ResourceUsage.Immutable,
                    BindFlags = BindFlags.ShaderResource,
                }, new[] { new DataBox((IntPtr)start, PuffSide * 4, PuffSide * PuffSide * 4) });
            }

            _puffView = new ShaderResourceView(device, _puff);
        }

        private static SamplerState Sampler(Device device, Filter filter, TextureAddressMode across, TextureAddressMode down)
        {
            return new SamplerState(device, new SamplerStateDescription
            {
                Filter = filter,
                AddressU = across,
                AddressV = down,
                AddressW = down,
                ComparisonFunction = Comparison.Never,
                MaximumLod = float.MaxValue,
            });
        }

        // The pictures the three goes pass between them, made again whenever the screen or the scale changes.
        private static void Pictures(Device device, int wide, int tall, int smallWide, int smallTall)
        {
            ReleasePictures();
            Target(device, smallWide, smallTall, Format.R16G16B16A16_Float, out _now, out _nowTarget, out _nowView);
            Target(device, smallWide, smallTall, Format.R32G32B32A32_Float, out _far, out _farTarget, out _farView);
            Target(device, smallWide, smallTall, Format.R16G16B16A16_Float, out _air, out _airTarget, out _airView);
            for (int n = 0; n < 2; n++)
                Target(device, wide, tall, Format.R16G16B16A16_Float, out Kept[n], out KeptTarget[n], out KeptView[n]);

            _wide = wide;
            _tall = tall;
            _smallWide = smallWide;
            _smallTall = smallTall;
            _keptNow = 0;
            _keptGood = false;
        }

        private static void Target(Device device, int wide, int tall, Format format, out Texture2D picture, out RenderTargetView target, out ShaderResourceView view)
        {
            picture = new Texture2D(device, new Texture2DDescription
            {
                Width = wide,
                Height = tall,
                ArraySize = 1,
                MipLevels = 1,
                Format = format,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            });
            target = new RenderTargetView(device, picture);
            view = new ShaderResourceView(device, picture);
        }

        private static void ReleasePictures()
        {
            Dispose(ref _nowView);
            Dispose(ref _nowTarget);
            Dispose(ref _now);
            Dispose(ref _farView);
            Dispose(ref _farTarget);
            Dispose(ref _far);
            Dispose(ref _airView);
            Dispose(ref _airTarget);
            Dispose(ref _air);
            for (int n = 0; n < 2; n++)
            {
                Dispose(ref KeptView[n]);
                Dispose(ref KeptTarget[n]);
                Dispose(ref Kept[n]);
            }

            _wide = _tall = _smallWide = _smallTall = 0;
            _keptGood = false;
        }

        private static void Release()
        {
            ReleasePictures();
            Dispose(ref _shadeView);
            Dispose(ref _shadeTarget);
            Dispose(ref _shade);
            Dispose(ref _shadeConstants);
            Dispose(ref _shadeContext);
            Dispose(ref _multiply);
            Dispose(ref _lay);
            Dispose(ref _shadeShader);
            Dispose(ref _puffView);
            Dispose(ref _puff);
            Dispose(ref _mapView);
            Dispose(ref _map);
            Dispose(ref _smooth);
            Dispose(ref _tile);
            Dispose(ref _round);
            Dispose(ref _exact);
            Dispose(ref _noDepth);
            Dispose(ref _raster);
            Dispose(ref _blend);
            Dispose(ref _constants);
            Dispose(ref _draw);
            Dispose(ref _keep);
            Dispose(ref _walk);
            Dispose(ref _vs);
            Dispose(ref _context);
            _device = null;
        }

        public static void Reset()
        {
            lock (Gate)
            {
                Release();
                _failed = false;
                _shadeFailed = false;
                _version = -1;
                _shadeVersion = -1;
            }
        }

        private static void Dispose<T>(ref T thing) where T : class, IDisposable
        {
            T old = thing;
            thing = null;
            try { old?.Dispose(); } catch { }
        }
    }
}
