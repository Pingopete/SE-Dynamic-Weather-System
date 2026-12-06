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
    float4 more;        // x = depth of the slab in metres, y = steps, z = unused, w = metres the lumps are carried per m/s of wind (z = the length of a step of the walk right by the camera, metres)
    float4 tuneA;       // the sizes of the four lots of noise that cut the cloud down, largest first: the width of the block of noise in metres
    float4 tuneB;       // x = cover for the cloud on the map, y = how tall fair-weather cloud is (share of the depth), z = how fast it rises with the weather, w = share of rounded billows in the lumps (now: which kind of noise the first edge of regular cloud is made of)
    float4 tuneC;       // x = swirl, y = light on the underside, z = 1 if the air is ours to draw (the game's is hidden), w = 1 if the game's shadow maps are to hand
    float4 tuneD;       // x = how hard the edge is, y = frame number, z = 1 if there is a kept picture to build on, w = share of the new picture taken each frame
    float4 shift;       // xy = this frame's nudge of the lines of sight, as a share of the screen; zw = one cell of the small picture, as a share of the screen
    float4 wasRight;    // last frame's camera axes
    float4 wasUp;
    float4 wasBack;
    float4 wasAt;       // where last frame's camera was, from this frame's
    float4 tuneE;       // x = how dark cloud shadow on the ground is, y = how strong the shafts of light and shadow in the air are, z = how much haze, w = how strongly the air reddens low sunlight
    float4 tuneF;       // x = the height over which the air thins to about a third, y = the radius of the low ground, z = how much the camera moved or turned this frame (0 still, 1 a lot), w = 1 if cloud shadow has gone into the game's own sunlight this frame
    float4 tuneG;       // x = how bright the air is, y = how much mist there is close to the ground, z = how much longer a step of the walk gets for each metre further off, w = how many times wider than its air is deep the world is taken to be for low sunlight
    float4 tuneH;       // the strengths of those four, 0 to 1
    float4 sunGives;    // rgb = what a white surface square on to the game's sun reads in the game's picture: the one measure of brightness the cloud and the air are both lit by w = the most the cloud base is raised anywhere, in metres
    float4 rise;        // x = the most high ground raises the cloud base, y = the most dry air does, z = how far the planet's average radius is over the low ground (all metres), w = what a full measure of rising air on the map stands for
    float4 reach;       // how far in from the edge each of the four sizes of noise cuts (see Reach)
    float4 form;        // x, y = how rounded the first and second sizes of noise are (0 smooth, 1 rounded cells), z = the width of the block of noise for the towers, w = how far cloud between towers drops
    float4 stormy;      // the first noise that bites into the sides of towers: x = the width of its block, y = how strongly, z = how far in it reaches, w = which kind of noise
    float4 stormy2;     // the second, the same
    float4 airy;        // x = how much less the air counts looked straight through than looked along (1 = the same), y = the height over which the mist near the ground thins to about a third, metres, z = how much of the way the cloud base follows broad high ground up, w = which kind of noise the second edge of regular cloud is made of
    float4 sunHere;     // rgb = the colour the game's own sunlight has been given (what our air does to the sun where the camera is), a = 1 if it has been
    float4 eyes;        // x = how far the eye has closed down for what is bright in view (0 not at all, 1 fully: no stars), y = 1 if stars are to fade in bright light at all, z = how sharply the haze near the ground falls off with height (1 = steadily), w = one more than how much humidity counts for where that haze is
    float4 hazy;        // x = how much the haze near the ground comes and goes in drifting patches (0 = even), y = how many lives a convection cell has in one round of the drifting (0 = cells do not change), z = how far along the noise a cell reads its strength for each new life, w = how many times faster the noise on a tower's sides is carried up than the rest
    float4 tall;        // x = how much rising it takes to get a tower from a low heap to the top of the weather, y = how thick falling rain is in the air (0 = none is drawn), z = how much of the wind slants it, w = how far an anvil streams downwind (0 to 1)
    float4 lasts;       // x = how many times further off than usual the second noise on a tower's sides is still worked out, y = how sharp the edge of falling rain is, z = how much the gusts show in it, w = how much rain falls in cores with gaps between
    float4 gusty;       // xyz = how far the gusty air near the ground has been carried (metres, brought into 4096), w = how gusty it is (see Gusts.cs)
    float4 herePos;     // xyz = where the camera is (metres, brought into 4096)
    float4 falls;       // rain seen falling close to the camera: xyz = which way the drops are going past the camera (their own fall and the wind, less the camera's own speed), w = how hard it is raining here (0 = none drawn)
    float4 falls2;      // x = how far the drops have gone along that way (metres, brought into 1024), y = how many there are (a scale), z = how long a drop's streak is (metres), w = how bright
    float4 falls3;      // x = how thick a drop's streak is (a scale), y = how strongly the streaks show at all (a scale), z = how much of the sky's light is given to the game to light surfaces with, w = how much of the game's own even light is kept beside it
    float4 fallsSide;   // xyz = which way east is where the camera is, w = how bright the sky is mirrored in glossy surfaces (a scale)
    float4 fallsNorth;  // xyz = which way north is, w = how sharply (1 = by the surface's own gloss)
    float4 fallsUp;     // (w = how much wider than a pixel's worth a far drop is drawn, a scale: see RainSquares)     // xyz = which way up is
    float4 fallsAt;     // xyz = where the camera is, in metres east, north and up, counted from wherever it began and brought into 960: the place the rain is fixed to
    float4 rainWay;     // xyz = which way the rain is going through the world (its fall and the wind), whatever the camera is doing; w = how strongly lamps light the drops (1 = as worked out)
    float4 rooms;       // x = how many grids near by have a map of what is solid in them, y = how many steps the far air is walked in, z = at the camera's height, what share of the wind the rain is being left behind by for each metre it falls (see Trails), w = 1 if the air has been built up over frames and is to be taken from what is kept (see PSKeep)
    float4 roomRow[12]; // for each of up to four: the three rows that turn a place from the camera into a cell of its map
    float4 roomBox[4];  // and its box: xyz = how many cells it is each way, w = where its map starts in the picture of all of them
    float4 falls4;      // x = how far a falling drop bends the view behind it (a scale; 0 = not at all), y = how many lamps follow, z = 1 when there is a copy of the picture behind to bend
    float4 lampAt[8];   // lamps near the camera (Lights.cs): xyz = where each is from the camera, w = how far it reaches
    float4 lampHue[8];  // rgb = its colour times its strength, w = cosine of half its beam (-1: shines all round)
    float4 lampAim[8];  // xyz = which way a beam points
    float4 flashAt[2];  // lightning (Lightning.cs), the two brightest flashes lit: xyz = where each is in the cloud, from the camera, w = how bright it is this instant (0 = none)
    float4 flashTo[2];  // xyz = where its bolt comes to ground, from the camera, w = a number of its own for the bolt's shape (under 0: it has no bolt)
    float4 flashHue[2]; // rgb = its colour, w = how far down its bolt has grown, 0 to 1; then, once it has reached the ground, 1 and how much is left of its branches, to 2
    float4 trust;       // for finding faults in what is built up over frames, and how far it is trusted: x = 1: the picture of the cloud is not built up (each frame's is used as it comes), y = 1: nor is the cloud and rain in front of solid things, w = how much less what was kept is trusted the further things have shifted on the screen since (0: no less)
    float4 trust2;      // x = 1: something solid only has its own picture of the cloud and rain where it cuts them short (see PSDraw)
};

Texture2D<float4> Map : register(t0);
Texture2D<float> Depth : register(t1);
Texture2D<float> Blue : register(t10);   // 64 by 64 of numbers from 0 to 1 laid out so that neighbours are as unlike as can be (blue noise): for starting each pixel's walk a different part of a step in
Texture3D<float4> Puff : register(t2);  // r = soft noise, g = rounded billows, b = fine wisps, a = more soft noise; repeats
Texture2D<float4> Now : register(t3);   // this frame's walk, small
Texture2D<float4> Far : register(t4);   // small: r = how far off the cloud is, g = cloud shadow on what the game drew, b = how far off that is
Texture2D<float4> Was : register(t5);   // the kept picture
Texture2D<float4> WasUp : register(t18);    // kept, full size: the cloud and rain in front of what is solid, built up over frames (see PSKeep)
Texture2D<float4> WasAir : register(t19);   // kept, full size: the air in front of the cloud on each line, built up over frames (see PSKeep)
Texture2D<float4> WasBehind : register(t20);    // kept with it: the air beyond the cloud
Texture2D<float4> Flash : register(t21);    // small, this frame's: rgb = lightning's light on the cloud, the rain and the air of each line, as seen (never kept: see PSWalk); a = how much of the line's cloud and rain lies beyond what is solid on it
Texture2D<float4> UpTo : register(t17);     // small, this frame's: the cloud and rain as far as what the game drew (see PSWalk)
Texture2D<float2> WasFar : register(t16);   // kept with it, full size: x = how far off what is solid is, y = how far off the middle of the cloud and rain in front of it is (0: none)
Texture2D<float4> Lift : register(t9);  // from the weather model, at each place on the map: how far the cloud base is raised, r by high ground (a share of rise.x), g by dry air (a share of rise.y); and b = how hard the air is rising (a share of rise.w)
Texture2D<float> Lit : register(t7);    // small: cloud shadow on what the game drew, for the game's own sunlight
Texture2D<float> RainMost : register(t22);     // smaller still: the most rain anywhere near each place of RainMap (see PSRainMost)
Texture2D<float> RainMap : register(t15);      // small: how hard it is raining round the camera at the camera's height, as drawn (see PSRainMap), for the drops seen falling to go by
Texture2D<float4> ProbeSky : register(t14);    // tiny: the light of the whole sky and the ground by direction (see PSProbe), for adding up into the light that falls on a surface
Texture2D<float4> BehindRain : register(t13);  // a copy of the finished picture of the world as it was before the cloud and the rain went over it: what a falling drop bends
Texture3D<float> Rooms : register(t12);     // what is solid, and what is sealed, in the grids near by (the surface effects' own maps, ShelterFeed.cs): one number a cell, side by side for all the grids
Texture2D<float4> Behind : register(t11);   // small: with our own air, the air beyond the cloud on each line: rgb = its light, a = how much of what is behind it shows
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

// How much air sunlight has come through to reach a place (from the planet's middle), as a
// multiple of what is straight overhead at the low ground; `here` is what is straight overhead at
// the place itself.
//
// It is worked out as on a world tuneG.w times as wide as its air is deep (about 800 for the
// Earth), whatever this planet's own size. That one number is what sets how wide the band of
// colour at the edge of night is: on a big world a low sun's light runs almost level through the
// air for a very long way, so it reddens deeply and is gone within a few degrees of the edge; on a
// small one the ground curves away under it, the light is soon out of the air again, and the
// colour is weak and spread over a wide band. Height and the angle of the sun are the place's own.
float SunAir(float3 rel, out float here)
{
    float r = length(rel);
    float c = dot(rel, sun.xyz) / r;
    float up = max(r - tuneF.y, 0.0) / tuneF.x;     // height, in depths of air
    float X = tuneG.w + up;
    here = exp(-up);
    float a = sqrt(1.5707963 * X);
    if (c >= 0.0)
        return here * a / ((a - 1.0) * c + 1.0);

    // The sun is below level: its light has come down past the place's own height, through thicker air, and up again.
    float s = sqrt(max(1.0 - c * c, 0.0));
    float lowest = X * s - tuneG.w;                 // the lowest it came, over the low ground, in depths of air
    float through = max(2.0 * exp(-max(lowest, 0.0)) * sqrt(1.5707963 * X * s) - here * a / ((a - 1.0) * -c + 1.0), 0.0);
    return through + max(-lowest, 0.0) * 4000.0;    // below the ground: the world itself is in the way
}

// The sunlight that reaches a place: white from a high sun; yellow, orange and then deep red as it
// comes through more and more air near the edge of night (the air takes the blue out first), and
// then nothing. Only the air over and above what a sun straight overhead comes through counts, so noon stays white.
float3 Sunlight(float3 rel)
{
    float here;
    float through = SunAir(rel, here);
    return exp(-float3(0.045, 0.11, 0.26) * tuneE.w * max(through - here, 0.0));
}

// The light that reaches a place from all round, not straight from the sun. There are two lots,
// and both are sunlight at second hand, so both go with the sun: they redden and fail with it at
// the edge of night and have no colour of their own.
//
// From the sky: sunlight the air overhead has scattered, about half of which comes down. That air
// is lit by the sun as it stands higher up (taken one depth of air up, which is where the middle
// of the air overhead lies), where the sun sets later. So the sky goes on giving a little light
// after the sun has left the cloud itself: that is twilight, and how long it lasts comes out of the same sum.
//
// From the ground: sunlit ground under the place sends about a quarter of what falls on it back
// up. By day this is most of what lights the underside of cloud.
void AllRound(float3 rel, out float3 fromSky, out float3 fromGround)
{
    float r = length(rel);
    float3 up = rel / r;
    float here, above;
    SunAir(rel, here);
    float through = SunAir(rel + up * tuneF.x, above);
    float3 air = float3(0.045, 0.11, 0.26);
    float3 reaches = exp(-air * tuneE.w * max(through - above, 0.0));
    fromSky = reaches * (1.0 - exp(-air * here * min(through / max(above, 1e-5), 200.0))) * 0.5;
    fromGround = Sunlight(up * tuneF.y) * max(dot(up, sun.xyz), 0.0) * 0.25;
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
    float base = planet.w, top = planet.w + more.x + sunGives.w;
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

// The stretches of a line that the picture's walk goes over: the slab of cloud, and with it the
// air under the cloud base, where the rain is. Rain is walked with the cloud, by the same fine
// steps and built up over frames with it, as one thing: a curtain of rain is as sharp as the
// cloud it hangs from and joins it without a seam. (It used to be put into the air's walk, a
// dozen long steps that are not built up over frames: close to, a curtain was grainy and ringed
// with bands, each a step's shell round the camera, and it did not sit right against the cloud.)
// From under the base that is from the camera on, up into the slab; from above, where a line
// goes down through the base, on under it and up into the slab again beyond: one stretch.
bool Stretches(float3 dir, out float from, out float to, out float again, out float until)
{
    bool enters = Slab(dir, from, to, again, until);
    if (enters && tall.y > 0.001)
    {
        if (length(planet.xyz) < planet.w)
            from = 0.0;
        else if (until > 0.0)
        {
            to = until;
            again = 0.0;
            until = 0.0;
        }
    }

    return enters;
}

// (Lightning's own two sums are further down, after the gusts' noise, which the bolt's shape uses.)
// A place on a map for reading it smoothly. Read the ordinary way, a coarse map is flat between
// its cells and bends sharply at them, and anything shaped by it has facets and creases. This
// moves the place so that the reading eases in and out of each cell instead. (`cells`: how many the map has each way at the size it is read at.)
float2 Eased(float2 place, float2 cells)
{
    float2 at = place * cells - 0.5, whole = floor(at), part = at - whole;
    part = part * part * (3.0 - 2.0 * part);
    return (whole + part + 0.5) / cells;
}

float2 MapPlace(float3 spot)
{
    return float2(atan2(spot.z, spot.x) / 6.2831853 + 0.5, 0.5 - asin(clamp(spot.y, -1.0, 1.0)) / 3.1415927);
}

// The lumps of cloud from the block of noise: soft noise and rounded billows, in the shares set.
float Lumps(float4 s, float rounded)
{
    return saturate(((s.r * (1.0 - rounded) + s.g * rounded) * 1.15 - 0.5) * 1.9 + 0.5);
}

// How much of a cut is made, by how thick the cloud is there: only cloud thinner than the reach is
// cut into, less and less towards it. Short, and only the skin is nibbled and the middle stays
// solid; at 1 the cut gets to the middle, weakly; from 2 up it goes right through.
float Reach(float d, float reach)
{
    return saturate(1.0 - d / max(reach, 0.05) + max(reach - 1.0, 0.0));
}

// Two copies of the same noise taking turns (see where the wind carries the shapes): mixed so that
// the mix is as varied as either alone, about the noise's middle value.
float Turns(float first, float second, float turn, float middle)
{
    return saturate(middle + ((first - middle) * turn + (second - middle) * (1.0 - turn)) / sqrt(turn * turn + (1.0 - turn) * (1.0 - turn)));
}

// What bites into the side of a tower: one of four kinds of noise, 0 to 1 (1 = a full bite).
//   (By name: 0 is Worley (cell) noise with a ball-shaped profile, at small sizes, inverted; 1 the
//   same at larger sizes, not inverted; 2 value noise; 3 the difference of two value noises, ridged.)
//   0 puffy:   small rounded cells turned inside out, so what is left between the bites is
//              rounded heads packed together. The cauliflower look.
//   1 cells:   the same idea from larger, fewer cells: broad rounded lobes.
//   2 smooth:  soft drifting noise: gentle swells and hollows, no pattern to them.
//   3 streaks: thin curling cuts along the lines where two soft noises cross: stringy, torn.
float Bites(float4 s, float kind)
{
    if (kind < 0.5)
        return s.b;
    if (kind < 1.5)
        return saturate(1.15 - s.g * 1.25);
    if (kind < 2.5)
        return saturate((s.r - 0.2) * 1.5);
    return saturate(1.0 - abs(s.r - s.a) * 5.0);
}

// One cut: what the noise takes off, and what is left stretched back to full, so cloud is thinned from its edges inwards and stays solid where it is thick.
float Cut(float d, float taken)
{
    return saturate((d - taken) / max(1.0 - taken, 0.05));
}

// How much of a size of noise is worked out at a distance: all of it until its lumps get down to
// a pixel or two across, then less, then none (it could not be seen, and would only flicker).
float Seen(float away, float width)
{
    return saturate(2.0 - away / (width * 40.0));
}

// How much cloud there is at a place (from the camera), 0 to 1. Also how far up the slab it is and how hard it rains there.
// `away` is how far the place is from the camera: the finest detail is left out where it would be smaller than a step.
// How much of the rising a convection cell at a place (a direction from the planet's middle) makes
// use of. Rising air is not shared out evenly among the bubbles in it: most of them get a little
// way and give out, and now and then one takes off and goes all the way up. So this is low nearly
// everywhere (about a fifth), and high (up to twice) in a very few places: slow noise, a good deal
// wider than a cell so that a cell has much the same all across it, raised to the fifth power,
// which is what makes high values rare.
//
// And not for ever. A bubble of rising air has a life: it sets off, the cloud over it builds
// higher and higher for as long as the air keeps coming up, stands a while at whatever height that
// got it to, and sinks back when the rising gives out. Then another sets off, with a strength of
// its own. So each place goes round that again and again (hazy.y rounds to one round of the
// drifting; none at 0, when every cell keeps the height it has), each a different way through its
// round from its neighbours, and reads its strength afresh each time round (hazy.z further along
// the noise, which comes back to where it began when the drifting does). Only a strong one that
// lasts gets all the way up. The low heaps that most bubbles make are there all the time.
// `lingers`: 1 for the anvil, which is ice, and stays on a little after the tower that fed it has begun to sink.
// (`part` is how far through its life the cell there is, 0 to 1; 0.6, standing at its full height, where cells do not change.)
float VigourAt(float3 spot, float lingers, out float part)
{
    float3 at = spot * (planet.w / (form.z * 4.0)) + float3(0.33, 0.77, 0.11);
    float4 own4 = Puff.SampleLevel(Tile, at, 0);
    float life = 1.0;
    part = 0.6;
    if (hazy.y > 0.0)
    {
        float when = sun.w * hazy.y + own4.a * 2.0;
        part = frac(when);
        own4 = Puff.SampleLevel(Tile, at + floor(when) * hazy.z, 0);
        life = smoothstep(0.0, 0.4, part) * (1.0 - smoothstep(lerp(0.75, 0.82, lingers), 1.0, part));
    }

    float own = own4.r, twice = own * own;
    return 0.18 + 2.3 * twice * twice * own * life;
}

float Vigour(float3 spot, float lingers)
{
    float part;
    return VigourAt(spot, lingers, part);
}

// What a place (from the planet's middle) has to feed an anvil with. An anvil grows from a tower
// that has got to the top of the weather, and from nothing else: so this is worked out the same
// way as a tower's height is (the rising the model has there, the share of it the cell there makes
// use of, cloud on the map to make it of), and is how much rising the tower there has to spare
// beyond what got it to the top, 0 to 1. None, and there is no anvil. `outside` is how far the
// place is outside the side of that tower, in metres (less than nothing inside it), by the same
// pattern of cells that says where the towers stand.
// The flat top of the weather, where rising air is stopped and spreads into an anvil, is a little
// below the very top of the depth of cloud: the room over it is for the dome that the strongest
// towers push up through their own anvil before the air falls back.
static const float CeilingAt = 0.93;

float Feeds(float3 at, float3 carried, float one, float two, float turn, float evenly, out float outside)
{
    outside = 0.0;
    float3 way = normalize(at);
    float2 where = MapPlace(way);
    float got = Lift.SampleLevel(Round, Eased(where, float2(128.0, 64.0)), 2.0).b * rise.w * tuneB.z * lerp(Vigour(way, 0.0), 1.0, evenly);
    float spare = saturate((got - 0.15 - tall.x) / tall.x);
    if (spare <= 0.0)
        return 0.0;

    spare *= saturate(Map.SampleLevel(Round, where, 1.0).r * tuneB.x * 4.0);
    float4 one4 = Puff.SampleLevel(Tile, normalize(at - carried * (one - 0.5)) * planet.w / form.z + float3(0.47, 0.21, 0.89), 0);
    float4 two4 = Puff.SampleLevel(Tile, normalize(at - carried * (two - 0.5)) * planet.w / form.z + float3(0.91, 0.63, 0.15), 0);
    float lean = Turns(lerp(one4.r, one4.g, 0.8), lerp(two4.r, two4.g, 0.8), turn, 0.55) - lerp(1.0, 0.0, form.w);
    outside = -lean * form.z * 0.28;
    return spare;
}

// The gusts (the same pattern as Gusts.cs and the grass shader have): smooth noise, 0 to 1, that
// repeats every `period` of its cells.
float GustHash(float3 c, float period)
{
    c -= period * floor(c / period);
    uint3 u = (uint3)c;
    uint h = u.x * 374761393u + u.y * 668265263u + u.z * 2246822519u;
    h = (h ^ (h >> 13)) * 1274126177u;
    return ((h ^ (h >> 16)) & 0xFFFF) / 65535.0;
}

float GustNoise(float3 p, float period)
{
    float3 c = floor(p), f = p - c;
    f = f * f * (3.0 - 2.0 * f);
    float a = lerp(GustHash(c, period), GustHash(c + float3(1, 0, 0), period), f.x);
    float b = lerp(GustHash(c + float3(0, 1, 0), period), GustHash(c + float3(1, 1, 0), period), f.x);
    float d = lerp(GustHash(c + float3(0, 0, 1), period), GustHash(c + float3(1, 0, 1), period), f.x);
    float e = lerp(GustHash(c + float3(0, 1, 1), period), GustHash(c + float3(1, 1, 1), period), f.x);
    return lerp(lerp(a, b, f.y), lerp(d, e, f.y), f.z);
}

// ---- lightning -------------------------------------------------------------------------------------
// The light of the flashes lit just now at a place (from the camera). A flash is a channel of white-hot air, a line from
// where it starts in the cloud to where it ends (the ground, for a bolt; the same place, for one that stays in the cloud):
// the light at a place goes by how far it is from the nearest part of that line, falling off with the square of the distance
// once past the first few hundred metres, and lost a little more in the cloud and rain it has to cross.
float3 Flashes(float3 p)
{
    float3 sum = 0.0;
    [unroll] for (int f = 0; f < 2; f++)
    {
        if (flashAt[f].w > 0.0)
        {
            float3 a = flashAt[f].xyz, ab = (flashTo[f].w >= 0.0 ? flashTo[f].xyz : a) - a;
            float along = saturate(dot(p - a, ab) / max(dot(ab, ab), 1.0));
            float3 d = p - (a + ab * along);
            float far2 = dot(d, d);
            sum += flashHue[f].rgb * (flashAt[f].w / (1.0 + far2 / (700.0 * 700.0)) * exp(-sqrt(far2) / 6000.0));
        }
    }

    return sum * max(sunGives.r, max(sunGives.g, sunGives.b));
}

// A bolt as seen along a line of sight: how much of its light is on this line, 0 to 1, and how far off (`far`).
//
// The channel is not straight and not simple. It wanders: wide slow bends, with sharper kinks on those and fine jagged
// ones on those again, the same every time for the same flash (`seed`), and held to its two ends. And it forks: on the
// way down, side branches strike out and downwards from it and stop in the air, each as crooked as the channel.
//
// It is not all there at once. A bolt finds its way down from the cloud as a faint leader, the channel and its branches
// growing downwards together (`grown` from 0 to 1 is how far down it has got); when it touches the ground the whole
// channel blazes, and blazes again with each stroke after. The branches never reached the ground and carry none of
// that: they are left glowing from the first stroke and die away (`grown` past 1: by how much of them is left, 1 to 2).
float BoltNoise(float x, float seed, float lane)
{
    float whole = floor(x), part = x - whole;
    part = part * part * (3.0 - 2.0 * part);
    return lerp(GustHash(float3(whole, seed, lane), 4096.0), GustHash(float3(whole + 1.0, seed, lane), 4096.0), part) - 0.5;
}

float2 BoltWander(float s, float seed, float lane)
{
    return float2(0.55 * BoltNoise(s * 4.0, seed, lane) + 0.3 * BoltNoise(s * 11.0, seed, lane + 1.0) + 0.15 * BoltNoise(s * 31.0, seed, lane + 2.0),
                  0.55 * BoltNoise(s * 4.0 + 7.3, seed, lane + 3.0) + 0.3 * BoltNoise(s * 11.0 + 3.1, seed, lane + 4.0) + 0.15 * BoltNoise(s * 31.0 + 5.7, seed, lane + 5.0));
}

// How much of one straight piece of channel is on the line of sight, and how far off the nearest of it is.
float BoltPiece(float3 dir, float3 was, float3 now3, float thin, out float t)
{
    float3 seg = now3 - was;
    float sd = dot(seg, dir), ss = dot(seg, seg), wd = dot(was, dir), ws = dot(was, seg);
    float den = ss - sd * sd;
    float on = den > 1e-6 ? saturate((wd * sd - ws) / den) : 0.0;
    float3 at = was + seg * on;
    t = dot(at, dir);
    if (t <= 0.0)
        return 0.0;
    float miss = length(at - dir * t);
    float wide = (0.0007 * t + 0.25) * thin;
    return wide * wide / (miss * miss + wide * wide);
}

float Bolt(float3 dir, float3 a, float3 b, float seed, float grown, out float far)
{
    far = 1e9;
    float3 ab = b - a;
    float span = length(ab);

    // (Nowhere near this line of sight: nothing to work out.)
    float along = saturate(dot(-a, ab) / max(dot(ab, ab), 1.0)) ;
    float3 nearest = a + ab * saturate(dot(dir * dot(a + ab * 0.5, dir) - a, ab) / max(dot(ab, ab), 1.0));
    if (length(nearest - dir * max(dot(nearest, dir), 0.0)) > span * 0.75)
        return 0.0;

    seed = floor(seed);
    float3 side = normalize(cross(ab, float3(0.31, 1.0, 0.17)) + float3(1e-4, 0.0, 0.0)), other = normalize(cross(ab, side));
    float down = min(grown, 1.0), sum = 0.0, t;

    // The channel itself.
    float3 was = a;
    [loop] for (int k = 1; k <= 28; k++)
    {
        float s = min(k / 28.0, down);
        float2 off = BoltWander(s, seed, 0.0) * (span * 0.22 * saturate(s * 6.0) * saturate((1.0 - s) * 10.0));
        float3 now3 = a + ab * s + side * off.x + other * off.y;
        float glow = BoltPiece(dir, was, now3, 1.0, t);
        if (glow > sum)
        {
            sum = glow;
            far = t;
        }

        was = now3;
        if (k / 28.0 >= down)
            break;
    }

    // Its branches: while it is finding its way down, and for a moment after it has.
    float left = grown < 1.0 ? 1.0 : saturate(grown - 1.0);
    if (left > 0.01)
    {
        [loop] for (int fork = 0; fork < 5; fork++)
        {
            float lane = 10.0 + fork * 8.0;
            float begins = 0.1 + 0.62 * GustHash(float3(fork, seed, 3.0), 4096.0);
            if (down <= begins)
                continue;

            float turn = 6.2831853 * GustHash(float3(fork, seed, 5.0), 4096.0);
            float3 goes = ab * (0.16 + 0.2 * GustHash(float3(fork, seed, 7.0), 4096.0))
                + (side * cos(turn) + other * sin(turn)) * (span * (0.12 + 0.16 * GustHash(float3(fork, seed, 9.0), 4096.0)));
            float2 start2 = BoltWander(begins, seed, 0.0) * (span * 0.22 * saturate(begins * 6.0) * saturate((1.0 - begins) * 10.0));
            float3 root = a + ab * begins + side * start2.x + other * start2.y;
            float out1 = saturate((down - begins) / max(1.0 - begins, 0.05) * 1.6);       // how far along itself it has got
            float3 before = root;
            [loop] for (int j = 1; j <= 7; j++)
            {
                float u = min(j / 7.0, out1);
                float2 off = BoltWander(u * 0.6 + 0.2, seed, lane) * (span * 0.1 * u);
                float3 now3 = root + goes * u + side * off.x + other * off.y;
                float glow = BoltPiece(dir, before, now3, 0.6, t) * (0.5 * left * (1.0 - 0.5 * u));
                if (glow > sum)
                {
                    sum = glow;
                    far = t;
                }

                before = now3;
                if (j / 7.0 >= out1)
                    break;
            }
        }
    }

    return sum;
}

// How hard it is raining (or snowing) out of the cloud over a place (from the planet's middle), 0 to 1.
// Cloud droplets are far too small to fall. Rain comes of cloud deep enough, and going long
// enough, for them to grow, and that happens in two ways:
//   Out of a tower. Its rising air holds the drops up while they grow, so nothing falls while
//   it is building; it begins as the tower nears its full height, is heaviest while it stands,
//   and goes on as it sinks, until the cell is spent. It falls under the tower and nowhere else
//   (the same pattern of cells says where), and harder the taller the tower has got. Only out of a tower that has got at least half way up: a low heap of cloud has not the depth to make rain.
//   Out of thick layer cloud, lightly and widely: what the weather model has for rain, which is
//   what its cloud sheds where it has grown thick. Less of that where the air is rising hard,
//   since there the water is going up into the towers and comes down under them.
//
// And rain does not fall evenly out of the cloud that makes it. Under a raining cloud there are
// cores where it comes down hard, lighter rain round them, and gaps between with next to none:
// seen from the side, separate curtains hanging under the one cloud. That is a pattern of its
// own (cores some 600 m across, with bands of 150 m or so on them), carried along with the cloud;
// it is not the wind's gusts. (lasts.w: how much of it; none, and the rain is even under the cloud.)
//
// (Sky.RainAt works the same sum out on the processor, for the rain where the camera is. The two must be kept alike.)
float Rains(float3 at)
{
    float3 way = normalize(at);
    float2 where = MapPlace(way);
    float4 cell = Map.SampleLevel(Round, where, 0);
    float4 lifted = Lift.SampleLevel(Round, Eased(where, float2(128.0, 64.0)), 2.0);
    float rising = lifted.b * rise.w * tuneB.z;

    // How far up a tower can stand here at all. Over high ground and in dry air the base of the
    // cloud is raised and there is less room under the top of the weather: the cloud is drawn
    // squeezed into what room there is (see `lid` in Cloud), and a tower that has no room to
    // stand is not there to rain, however hard the air is rising.
    float broad = Lift.SampleLevel(Round, Eased(where, float2(32.0, 16.0)), 4.0).r * rise.x * airy.z;
    float raised = (broad + max(lifted.r * rise.x - broad, 0.0) * saturate(lifted.a * 1.8) + lifted.g * rise.y) / more.x;
    float room = saturate((1.0 - raised - (1.0 - CeilingAt) - tuneB.y) / max(CeilingAt - tuneB.y, 0.05));

    float3 east = normalize(float3(-way.z, 0.0, way.x) + float3(1e-5, 0.0, 0.0)), north = cross(east, way);
    float2 wind = (cell.ba - 0.5) * 80.0;
    float3 carried = (east * wind.x + north * wind.y) * more.w;
    float one = frac(sun.w), two = frac(sun.w + 0.5), turn = 1.0 - abs(one * 2.0 - 1.0);
    float3 seatOne = normalize(at - carried * (one - 0.5)) * planet.w, seatTwo = normalize(at - carried * (two - 0.5)) * planet.w;

    float shower = 0.0;
    if (rising > 0.1 && cell.r * tuneB.x > 0.02)
    {
        float part;
        float grown = rising * lerp(VigourAt(way, 0.0, part), 1.0, saturate((form.w - 0.8) / 0.2));
        float level = min(saturate((grown - 0.15) / tall.x), room);
        if (level > 0.5)
        {
            float4 one4 = Puff.SampleLevel(Tile, seatOne / form.z + float3(0.47, 0.21, 0.89), 0);
            float4 two4 = Puff.SampleLevel(Tile, seatTwo / form.z + float3(0.91, 0.63, 0.15), 0);
            float lean = Turns(lerp(one4.r, one4.g, 0.8), lerp(two4.r, two4.g, 0.8), turn, 0.55) - lerp(1.0, 0.0, form.w);
            float falling = smoothstep(0.3, 0.5, part) * (1.0 - smoothstep(0.92, 1.0, part));
            shower = saturate((level - 0.5) / 0.4) * saturate(lean * 8.0 * lasts.y) * falling * saturate(cell.r * tuneB.x * 4.0);
        }
    }

    // (Layer rain only out of cloud that covers the sky there altogether. Anything less is drawn
    // broken into separate clouds by the noise that shapes it, with clear air between, and the
    // rain would be falling out of the gaps as well as the clouds. Only cloud at full cover has no gaps.)
    float rate = max(cell.g * (1.0 - 0.7 * saturate(rising)) * saturate((cell.r * tuneB.x - 0.88) * 8.0), shower);
    if (rate <= 0.0)
        return 0.0;

    // The cores and the gaps.
    if (lasts.w > 0.001)
    {
        float cores = Turns(Puff.SampleLevel(Tile, seatOne / 3200.0 + float3(0.15, 0.55, 0.35), 0).g, Puff.SampleLevel(Tile, seatTwo / 3200.0 + float3(0.75, 0.05, 0.65), 0).g, turn, 0.5);
        float bands = Turns(Puff.SampleLevel(Tile, seatOne / 800.0 + float3(0.31, 0.83, 0.09), 0).r, Puff.SampleLevel(Tile, seatTwo / 800.0 + float3(0.59, 0.27, 0.71), 0).r, turn, 0.5);
        float heavy = saturate((0.65 * cores + 0.35 * bands - 0.38) * 3.2);
        rate = saturate(rate * lerp(1.0, heavy * 1.8, lasts.w));
    }

    // Rain has an edge: it is raining or it is not, and from a distance a shower is a curtain
    // with sides, not a haze that fades off. So however light the rain is at its edge, it shows:
    // it comes in over a small part of its range, and what there is of it is never drawn fainter
    // than a quarter of the heaviest. (lasts.y: how small a part. How hard it rains inside the
    // edge is left as it is.)
    float edge = saturate(rate * 4.0 * lasts.y);
    return edge * max(rate, 0.25 * edge);
}

// And how open the place is, 1 to 0: on the crown of a bulge, or down in a crease between bulges.
// The noise that shapes the cloud says which, for nothing: where it pushed the surface out is a
// crown, where it cut in is a crease.
float Cloud(float3 p, bool wisps, float away, out float h, out float rainy, out float open)
{
    float3 rel = p - planet.xyz;
    float r = length(rel);
    h = 0.0;
    rainy = 0.0;
    open = 1.0;
    if (r <= planet.w || r >= planet.w + more.x + sunGives.w)
        return 0.0;

    // The base is not at one height all round the planet: it rides up over high ground and where the
    // air is dry (worked out by the weather model), taken over a few kilometres so it follows the lie
    // of the land and not each peak. The whole depth of the cloud goes up with it.
    float3 spot = rel / r;
    //
    // The game draws far ground flatter than it is. Every point of the ground more than 30 km from
    // the camera is pulled towards the planet's average radius, by more the further off it is, up
    // to four fifths of the way at 70 km (Geometry/VertexTemplateBase.hlsli, its spherical effect
    // for a planet at a distance). The base over the ground is moved by the same rule, so the
    // cloud stays as far over the ground as drawn as it is over the ground as it really is.
    // How far the base is raised here.
    //
    // The level at which air turns to cloud is much the same height over a whole region: one
    // mountain does not move it, and a mountain taller than it simply stands in the cloud. Only
    // broad high country raises it, gently: so the base goes by the height of the ground over some
    // tens of kilometres round, and only part of the way up that (airy.z).
    //
    // But where the wind is being forced up a slope (the weather model says where, and how hard),
    // the air turns to cloud as it finishes its climb, at the height of the crest: cloud that
    // stands over a peak or streams off it. So there, by as much as the wind is climbing, the
    // base is lifted towards the height of the ground close by.
    float2 place = MapPlace(spot);
    float4 up = Lift.SampleLevel(Round, Eased(place, float2(128.0, 64.0)), 2.0);
    float broad = Lift.SampleLevel(Round, Eased(place, float2(32.0, 16.0)), 4.0).r * rise.x * airy.z;
    float high = broad + max(up.r * rise.x - broad, 0.0) * saturate(up.a * 1.8);
    float flat = clamp((length(p) - 30000.0) / 50000.0, 0.0, 0.8);
    // (The ground as drawn has moved by so much of the way from its own height to the average: the base moves by the same, so it stays as far over the ground as drawn as it is over the real ground.)
    float raised = (high + up.g * rise.y + flat * (rise.z - up.r * rise.x)) / more.x;
    h = (r - planet.w) / more.x - raised;
    if (h <= 0.0 || h >= 1.0)
        return 0.0;

    float4 cell = Map.SampleLevel(Round, MapPlace(spot), 0);
    rainy = cell.g;

    // How tall the cloud stands here goes by how hard the air is rising, which the weather model
    // works out (the great risings of the air, wind climbing a slope, warm ground setting off
    // rising of its own): sinking and still air has a shallow layer however much cloud is in it,
    // rising air heaps it up. Taken over a few kilometres round, not from the one cell here:
    // rising air is that wide, and going by one cell the tops stood up in thin spikes.
    // Rain has no say in it. Rain comes of deep cloud, in the model; it does not make cloud deep.
    float4 wider = Map.SampleLevel(Round, MapPlace(spot), 2.0);
    // Everything is carried by the wind, the same distance over the ground whatever its size: two
    // copies of each lot of noise, each pulled further downwind and then started again, taking
    // turns so the restart never shows.
    float3 east = normalize(float3(-spot.z, 0.0, spot.x) + float3(1e-5, 0.0, 0.0));
    float3 north = cross(east, spot);
    float2 wind = (cell.ba - 0.5) * 80.0;
    // And where the air is rising it carries them upwards as well (up to 5 m/s), so cloud in a
    // rising place is seen to well up.
    float3 carried = (east * wind.x + north * wind.y + spot * (saturate(up.b * rise.w * tuneB.z) * 5.0)) * more.w;     // metres
    float one = frac(sun.w), two = frac(sun.w + 0.5);
    float turn = 1.0 - abs(one * 2.0 - 1.0);
    float3 relOne = rel - carried * (one - 0.5), relTwo = rel - carried * (two - 0.5);
    // The bulges on the sides of a tower go up faster than the tower does: the air in it is
    // rising through it and turning over at its surface, so the surface is seen to boil upwards
    // while the tower itself only grows slowly. So the noise that bites into a tower's sides is
    // carried upwards more than everything else is, by so many times (hazy.w; the same at 1).
    float3 boils = spot * (saturate(up.b * rise.w * tuneB.z) * 5.0 * (hazy.w - 1.0) * more.w);
    float3 sideOne = relOne - boils * (one - 0.5), sideTwo = relTwo - boils * (two - 0.5);

    float rising = up.b * rise.w * tuneB.z;


    // The top of the weather is one height all round the planet, whatever the ground is doing:
    // where the base has been raised, the cloud has that much less room to grow into. (A shallow
    // layer keeps its own depth over its base even there.)
    float lid = 1.0 - raised;


    // Convection cells. Rising air does not go up as one mass over the whole of where it is
    // rising: it goes up in separate bubbles, each making a tower. The model says where the air
    // is rising and how hard; it is too coarse to say where each bubble is, so a pattern of noise
    // does, inside what the model allows: each cell of the pattern gets a share of the rising, a
    // full share in the middle of a cell and little between cells, and no two cells the same
    // (see Vigour). So a place where the air rises has mostly low and middling heaps, some towers,
    // and now and then one that goes all the way up; its skyline is uneven, not one wall and one flat top.
    // The pattern is read with height counting for only a half, so a tower swells and narrows on
    // the way up. (form.z is the width of the block of noise, four cells across; form.w how much
    // of a rising place gets a share.)
    // (How much of a rising place blooms runs smoothly from nearly none to all of it. Over its
    // last fifth the cells also stop differing in how much of the rising they make use of, until
    // at the very top every part of a rising place goes up as far as the rising will take it.
    // Before, that last state came all at once at the very end of the setting.)
    float evenly = saturate((form.w - 0.8) / 0.2);
    float grown = rising * lerp(Vigour(spot, 0.0), 1.0, evenly), lean = 10.0;
    if (rising > 0.1)
    {
        // Where a tower stands is settled once, looking down from above, and is the same all the
        // way up it: so whatever cloud there is at a height has cloud under it right down to the
        // base, and no piece of a tower hangs in the air with nothing beneath. (Read with height
        // counting as well, a cell could be there at three kilometres and not at one.) On top of
        // that the place the pattern is read at is pushed about a little, in all three
        // directions, by noise the size of the detail (the third size of the shape noise): less
        // than the soft edge of a tower is wide, so it makes the sides swell out and draw in
        // from one height to the next without ever cutting a piece off.
        float3 pushed = (Puff.SampleLevel(Tile, rel / tuneA.z + float3(0.07, 0.61, 0.29), 0).rga - 0.5) * (form.z * 0.24);
        float4 one4 = Puff.SampleLevel(Tile, (normalize(relOne) * planet.w + pushed) / form.z + float3(0.47, 0.21, 0.89), 0);
        float4 two4 = Puff.SampleLevel(Tile, (normalize(relTwo) * planet.w + pushed) / form.z + float3(0.91, 0.63, 0.15), 0);
        float first = lerp(one4.r, one4.g, 0.8), second = lerp(two4.r, two4.g, 0.8);        // mostly rounded cells, a little smooth noise so they are not all alike
        // How far up a cell gets is the same all across it (the rising, and how much of it the cell
        // makes use of); the pattern only says where the cell is. So a tower has steep sides and
        // a top of its own, and is not a cone that comes to a point.
        lean = Turns(first, second, turn, 0.55) - lerp(1.0, 0.0, form.w);      // how far inside its cell the place is, by the pattern: 0 at the edge of the cell, about a half at its middle, less than 0 outside
    }

    // How far up that gets the cloud: a little rising, a low heap; more, a tower; a lot, all the way to the top.
    // (tall.x is how much rising it takes to get from a low heap to the top.)
    float level = saturate((grown - 0.15) / tall.x);

    // How high the cell here gets: the top of its tower, if it has one. The same all across the cell.
    // A tower that gets to the top of the weather stops there. One with rising to spare pushes a
    // dome up through it, over the middle of its cell where the air comes up fastest, and its
    // anvil spreads out round that.
    float spareHere = saturate((grown - 0.15 - tall.x) / tall.x);
    float crown = min(lerp(tuneB.y, CeilingAt, level), max(lid - (1.0 - CeilingAt), tuneB.y))
        + (1.0 - CeilingAt) * saturate(spareHere * 3.0) * saturate(lean * 4.0);
    // Is there a tower in this cell at all, and cloud on the map to make it of. (The map is read
    // eased from one of its cells to the next for this, so where the cloud runs out part way
    // across a tower, the tower ends in a curve and not along the straight edges of the map's cells.)
    float towers = saturate((crown - tuneB.y - 0.02) / 0.08);
    if (towers > 0.0)
        towers *= saturate(Map.SampleLevel(Round, Eased(MapPlace(spot), float2(512.0, 256.0)), 0).r * tuneB.x * 4.0);

    // The side view. A low heap is widest at its base and rounds off to its top. A tower that has
    // got a little way up narrows all the way, like a cone with a round head. One that has got
    // half way or more is a bell: broad at the base where air is drawn in, drawn in to a waist a
    // third of the way up where the rising is fastest, then straight up, and widest of all near
    // the top where it slows and spreads. Which it is goes by how far up the rising has got it, the one shading into the next.
    float u = h / crown;
    float narrows = 1.0 - 0.3 * smoothstep(0.1, 0.9, u);
    float bell = 1.0 - 0.45 * saturate(1.0 - abs(u - 0.38) / 0.32) + 0.3 * saturate(1.0 - abs(u - 0.82) / 0.2);
    float tower = saturate(1.0 - abs(level - 0.3) / 0.25), core = saturate((level - 0.4) / 0.25);
    float sideShape = 1.0 + (narrows - 1.0) * tower * (1.0 - core) + (bell - 1.0) * core;

    // How far inside the tower the place is, in metres: the lesser of how far in from the tower's
    // side (by the cell's pattern, moved in or out by the side view) and how far down from its
    // top. Nothing at its surface, more inside, less than nothing outside. Everything that shapes
    // the tower's surface below is worked in these metres, so it does the same on a steep side as
    // on a gentle one and on the top as on the sides. (Worked on how thick the cloud is instead,
    // the noise showed where the cloud thinned away slowly and barely at all where it stopped
    // short, and came out in patches with the smooth shape showing between.)
    float cellHalf = form.z * 0.125;
    // (A tower that has got to the top of the weather has its anvil over it there, not a top of
    // its own to be bitten into: under the anvil only its sides count. Else the bites took the
    // top of the tower away and left the anvil hanging over a gap.)
    float capped = saturate(spareHere * 20.0) * saturate((CeilingAt - h - raised) / 0.02);
    float inTower = min((lean - (1.0 - sideShape) * 0.11) * form.z * 0.28, (crown - h) * more.x + capped * cellHalf * 4.0);
    float skin = max(cellHalf * 0.6 / tuneD.x, 20.0);       // how far in the cloud goes from nothing to solid: thinner with a harder edge

    // The shallow layer that all cloud starts as, and towers stand in. It is the same ordinary
    // cloud under a tower as anywhere else, shaped by the same noise: the tower reaches down to
    // the cloud base itself, so there is always cloud under it. (The layer used to be made solid
    // under a tower and kept clear of all the noise, which left each tower standing on a smooth block.)
    float body = saturate(cell.r * tuneB.x) * saturate((tuneB.y - h) / (0.3 * tuneB.y));

    // The anvil. Rising air cannot go on up for ever: at the top of the weather it meets air it
    // cannot rise through, and spreads out sideways under it into a flat sheet. So an anvil grows
    // from the top of a tower that has got all the way up, and from nothing else: it is joined to
    // that tower, and spreads out from the tower's sides by as much as the tower has rising to
    // spare, a cap hardly wider than the tower with a little to spare, a sheet joining up with
    // its neighbours' with a lot. It lies at the top of the weather, at one height all round the
    // planet whatever the ground below is doing. The wind up there draws it out downwind of its
    // tower in one unbroken trail, fainter the further it has gone.
    float anvil = 0.0;
    float top = h + raised;             // how far up to the top of the weather, the same over hill and plain
    if (top > 0.6 && top < CeilingAt)
    {
        // How far the sheet is drawn out: some minutes' worth of wind, and no more than a few
        // towers' widths, so that it is still joined to the tower it came from. (tall.w: how much of that.)
        float3 blows = east * wind.x + north * wind.y;
        float speed = length(blows);
        float3 along = blows / max(speed, 0.01);
        float stream = min(speed * 800.0, cellHalf * 6.0) * tall.w;
        if (Lift.SampleLevel(Round, MapPlace(normalize(rel - along * (stream * 0.5))), 5.0).b * rise.w * tuneB.z > 0.08)
        {
            // The towers that could have fed the sheet here: the one right here, and those at four
            // places upwind. Each gives a distance: how far the place there is outside the edge
            // of a tower's sheet (the tower's side, moved out by as much as the tower has to
            // spare; a long way outside where no tower has got to the top).
            float edges[5];
            // (An anvil spreads from its tower by so much all round, and a tower is round: so an anvil standing alone was a
            // perfect disc, with a ring for an edge when seen from below and a round shadow on the ground. Real ones are
            // lobed and lopsided, further out one way than another. So how far it spreads is made uneven round the tower,
            // by broad smooth noise laid over the country: wide lobes, with gentler ones on them. Not fine noise, which
            // cuts an anvil into ridges; this only moves its edge in and out.)
            float3 over3 = normalize(rel) * planet.w;
            float uneven = ((Puff.SampleLevel(Tile, over3 / (cellHalf * 11.0) + float3(0.21, 0.67, 0.43), 0).a - 0.5) * 1.7
                + (Puff.SampleLevel(Tile, over3 / (cellHalf * 4.0) + float3(0.73, 0.19, 0.58), 0).a - 0.5) * 0.8) * cellHalf * 2.2;
            float most = 0.0, nearest = 1e6;
            [loop] for (int k = 0; k < 5; k++)
            {
                float outside;
                float spare = Feeds(rel - along * (stream * (k * 0.25)), carried, one, two, turn, evenly, outside);
                float sure = saturate(spare * 4.0);
                edges[k] = outside * sure - spare * cellHalf * 3.0 + (1.0 - sure) * cellHalf * 4.0 + uneven * sure;
                nearest = min(nearest, edges[k]);
                most = max(most, spare);
            }

            // How far downwind of the nearest such tower this place is, as a share of how far the
            // sheet is drawn out: nothing over the tower itself; else worked out between the two
            // places it lies between, so that it changes evenly from one place to the next and
            // the sheet comes out as one smooth wedge, not a step for each place looked at.
            float gone = edges[0] < 0.0 ? 0.0 : -1.0;
            for (int n = 1; n < 5; n++)
                if (gone < 0.0 && edges[n] < 0.0)
                    gone = (n - 1 + edges[n - 1] / (edges[n - 1] - edges[n])) * 0.25;

            if (gone >= 0.0)
            {
                // Its shape from the side: flat on top, thickest over its tower, thinning evenly
                // to nothing at its far end; drawn out further the more the tower has to spare.
                // Thin at the edges and the underside. Smooth all over: it is ice spread out flat,
                // and nothing is cut out of it.
                //
                // And it thins towards its rim all the way round, not only at its far end: it
                // is as thick as it gets only well in from the edge, and comes down to nothing
                // at the edge itself, so from the side it is a lens with a flat top and never a
                // slab with a wall round it. (It was the same thickness right out to its edge,
                // three tenths of the whole depth of the weather, and stood up from the cloud
                // round it like something cut out with a pastry cutter.)
                float left = saturate(1.0 - gone / max(saturate(most * 2.0), 0.05));
                float inward = saturate(-nearest / (cellHalf * 3.0));
                inward = inward * (2.0 - inward);
                float thick = 0.18 * left * saturate(most * 2.5) * inward;
                anvil = saturate(most * 4.0) * saturate(-nearest / (cellHalf * 1.2)) * saturate(left / 0.15)
                    * saturate((top - (CeilingAt - thick)) / (thick * 0.6 + 0.01)) * saturate((CeilingAt - top) / 0.02);
            }
        }
    }

    float cover = max(body, anvil);
    if (cover < 0.02 && (towers < 0.01 || inTower < -skin))
        return 0.0;

    // The anvil is ice, smooth and streaky, not heaped: the noise cuts it much less.
    float sheet = saturate((anvil - max(body, towers * saturate(inTower / skin))) * 4.0);
    float heaped = 1.0 - sheet;

    // The cloud the weather model has here is cut down by noise at four sizes, one after another,
    // each working on what the one before left: clusters, then chunks out of the clusters, then
    // detail on the chunks, then fine detail on that. Each has its own size and its own strength,
    // and at no strength it is not there at all. (tuneA holds the four sizes, as the width of the
    // block of noise, which is about five of its lumps; tuneH the four strengths.)
    float d = cover;
    // (None of these touches a tower: a tower is worked out apart, further down, as one mass with
    // noise of its own that only ever bites in from the outside, and laid over what these leave.)
    float plain = heaped;

    // Swirl: the place the noise is read at is pushed about by more of the same noise, larger, which bends and curls the shapes.
    float3 bend = 0.0;
    if (tuneC.x > 0.001)
        bend = (Puff.SampleLevel(Tile, rel / tuneA.x * 0.37 + float3(0.19, 0.57, 0.43), 0).rga - 0.5) * tuneC.x;

    // 1. Clusters.
    if (tuneH.x * plain > 0.001)
    {
        float first = Lumps(Puff.SampleLevel(Tile, relOne / tuneA.x + bend, 0), form.x);
        float second = Lumps(Puff.SampleLevel(Tile, relTwo / tuneA.x + bend + float3(0.37, 0.11, 0.73), 0), form.x);
        d = Cut(d, (1.0 - Turns(first, second, turn, 0.5)) * tuneH.x * plain * Reach(d, reach.x));
    }

    // 2. Chunks, out of the clusters. (Bent by the same swirl, in proportion.)
    float seen = tuneH.y * plain * Seen(away, tuneA.y);
    if (seen > 0.001 && d > 0.0)
    {
        float3 bent = bend * (tuneA.x / tuneA.y) * 0.5;
        float first = Lumps(Puff.SampleLevel(Tile, relOne / tuneA.y + bent + float3(0.61, 0.29, 0.83), 0), form.y);
        float second = Lumps(Puff.SampleLevel(Tile, relTwo / tuneA.y + bent + float3(0.17, 0.93, 0.41), 0), form.y);
        float chunks = Turns(first, second, turn, 0.5);
        d = Cut(d, (1.0 - chunks) * seen * Reach(d, reach.y));
        open *= lerp(1.0, 0.45 + 0.55 * chunks, seen);
    }

    // The underside. It is not a flat floor: where the cloud is thick it hangs lower, where it is
    // thin its base is higher, so from below it rolls, and the parts that hang down are darker
    // because there is more cloud over them. (How thick is what the cuts above have left.)
    d *= saturate(h / (0.04 + 0.2 * (1.0 - d)));

    // How hard the edge is: at 1 the cloud thins away gradually towards its edge, higher and it is solid nearly to the edge.
    // It is not cut off
    // at solid yet: how far past solid it goes says roughly how far inside the cloud the place is.
    // (An anvil is left as thin as it was made, whatever the edge hardness: it is thin ice cloud all through.)
    float field = d * lerp(tuneD.x, 1.5, sheet);

    // 3 and 4. Detail and fine detail: rounded bites out of the outside of the body the first two
    // made, which leave the small rounded bumps of a heaped cloud between them. Each has its
    // reach: how far inside, past where the cloud turns solid, it can still bite. Out to there
    // the cloud is cut as ever (thin cloud is all outside, and is cut right through into wisps);
    // further in than that it is not touched at all, however strong the bite. So the outside is
    // carved and the inside stays whole. Too far inside for either, they are not worked out.
    if (wisps && d > 0.0)
    {
        float three = tuneH.z * heaped * Seen(away, tuneA.z), four = tuneH.w * heaped * Seen(away, tuneA.w);
        float rimThree = 1.0 + reach.z, rimFour = 1.0 + reach.w;
        if (three > 0.001 && field < rimThree)
        {
            float first = Bites(Puff.SampleLevel(Tile, relOne / tuneA.z + float3(0.13, 0.71, 0.47), 0), tuneB.w);
            float second = Bites(Puff.SampleLevel(Tile, relTwo / tuneA.z + float3(0.59, 0.07, 0.31), 0), tuneB.w);
            float bite = Turns(first, second, turn, 0.38);
            field = Cut(field / rimThree, bite * three) * rimThree;
            open *= 1.0 - 0.5 * bite * three;
        }

        if (four > 0.001 && field < rimFour && field > 0.0)
        {
            float first = Bites(Puff.SampleLevel(Tile, relOne / tuneA.w + float3(0.83, 0.29, 0.61), 0), airy.w);
            float second = Bites(Puff.SampleLevel(Tile, relTwo / tuneA.w + float3(0.23, 0.77, 0.05), 0), airy.w);
            field = Cut(field / rimFour, Turns(first, second, turn, 0.38) * four) * rimFour;
        }
    }

    // The tower itself, standing on the layer. Its sides and top are bitten into by noise at two
    // sizes one after the other, each with a size, a strength, a reach and a kind of noise of its
    // own. A bite moves the surface in, by so many metres: the reach is how many at the most,
    // as a share of the way from the tower's side to its middle (a third of the setting: at 1, a
    // third of the way; at 3, all of it), and the noise and the strength say how much of that
    // at each place. The noise is hardly ever nothing, so the whole surface is moved in, by an
    // amount that changes from place to place, and none of the smooth shape is left showing;
    // and no place is moved further in than the reach, so the middle of the tower is whole.
    // (stormy, stormy2: x the width of the block of noise, y how strongly it bites, z its reach,
    // w the kind of noise.) The first is worked out for the light as well as for what is seen,
    // so each head shades the next.
    if (towers > 0.01 && inTower > -skin)
    {
        float deep = saturate(stormy.z / 3.0) * cellHalf;
        // (The same all the way up, into the anvil as well. The bites used to be left off where
        // the anvil is, to keep the anvil smooth; but the anvil is worked out apart from the
        // tower and takes no harm from them, and what was left smooth was the top of the tower
        // itself: a plain drum with upright sides, the outline of its cell, standing up through
        // the cloud wherever a tower had got to the top.)
        float edging = stormy.y;
        if (edging > 0.001 && inTower < deep + skin)
        {
            float first = Bites(Puff.SampleLevel(Tile, sideOne / stormy.x + float3(0.29, 0.53, 0.07), 0), stormy.w);
            float second = Bites(Puff.SampleLevel(Tile, sideTwo / stormy.x + float3(0.71, 0.19, 0.67), 0), stormy.w);
            float bite = min(Turns(first, second, turn, 0.38) * edging, 1.0);
            inTower -= bite * deep * saturate((deep + skin - inTower) / skin);
            open *= 1.0 - 0.5 * bite;
        }

        deep = saturate(stormy2.z / 3.0) * cellHalf;
        edging = wisps ? stormy2.y * Seen(away / lasts.x, stormy2.x) : 0.0;
        if (edging > 0.001 && inTower > -skin && inTower < deep + skin)
        {
            float first = Bites(Puff.SampleLevel(Tile, sideOne / stormy2.x + float3(0.57, 0.13, 0.81), 0), stormy2.w);
            float second = Bites(Puff.SampleLevel(Tile, sideTwo / stormy2.x + float3(0.03, 0.69, 0.35), 0), stormy2.w);
            inTower -= min(Turns(first, second, turn, 0.38) * edging, 1.0) * deep * saturate((deep + skin - inTower) / skin);
        }

        field = max(field, towers * inTower / skin);
    }

    return saturate(field);
}

// How much the ground stands between a place (from the camera) and the sun: 0 not at all, 1
// wholly. With the sun low, a mountain throws its shadow a very long way (tens of kilometres as the
// sun sets), and cloud and air in that shadow are as dark as the far side of the mountain is. The
// game's shadow maps only reach a kilometre or two, so this goes by the weather model's own map
// of how high the ground is (one reading to 750 m): `looks` looks towards the sun, each a set
// share further than the last so that no ridge falls between two of them, out to forty
// kilometres, each asking whether the ground there stands higher than the line to the sun. (The
// map is of the ground between its peaks as much as of the peaks, so the ground is counted a
// little higher than it reads.) Not asked with the sun high, when nothing but a cliff throws
// shadow on what is above it.
float Ridge(float3 p, int looks)
{
    float3 q = p, rel = p - planet.xyz;
    if (dot(rel, sun.xyz) > 0.45 * length(rel))
        return 0.0;

    float further = pow(200.0, 1.0 / looks);        // so that the last look is forty kilometres off whatever their number
    // (The edge of the shadow is soft, and softer the further off the ridge that throws it: the
    // map is too coarse to say just where a far ridge's top is, and a hard edge from it, asked
    // for from a slightly different place in every pixel, came out as a scatter of dark specks.)
    float blocked = 0.0, reach = 200.0, gone = 0.0;
    [loop] for (int j = 0; j < looks; j++)
    {
        gone += reach * (further - 1.0);
        q += sun.xyz * reach * (further - 1.0);
        rel = q - planet.xyz;
        float r = length(rel);
        float ground = Lift.SampleLevel(Round, MapPlace(rel / r), 0.0).r * rise.x + 120.0;
        blocked = max(blocked, saturate((ground - (r - tuneF.y)) / (300.0 + gone * 0.08) + 0.5));
        if (blocked > 0.99)
            break;
        reach *= further;
    }

    return blocked;
}

// How much cloud is between a place (from the camera) and the sun, as the amount that stops light.
// `whole`: with every size of noise that shapes the cloud as it is seen, the finest included
// (for shadow on the ground, which should be the shadow of the cloud that is seen); without, the
// finest are left out (for light inside the air, where they would not show).
//
// The looks are not spread evenly from the bottom of the weather to the top: most cloud is in the
// shallow layer at the bottom, a small part of the whole height, and looks spread evenly mostly
// went over it, so that the shadow was the shadow of the towers and little else. They are close
// together low down and further apart higher up.
// `shift`: how far along its share of the line each look is taken, 0 to 1 (0.5, the middle, where
// nothing else is asked for). With only two or three looks, taken always at the same places, the
// same two or three heights of the weather were all that was ever asked about: cloud that lay
// between them threw no shadow into the air and cloud that lay on one of them threw too much.
// Given a different shift at each step of a walk, the looks between them cover every height.
float ShadeAt(float3 p, int samples, bool whole, float shift)
{
    float3 rel = p - planet.xyz;
    float r = length(rel);
    float high = dot(rel, sun.xyz) / r;
    if (high < 0.02 || r >= planet.w + more.x + sunGives.w)
        return 0.0;

    float enters = r < planet.w ? MeetsFrom(p, sun.xyz, planet.w).y : 0.0;
    float leaves = MeetsFrom(p, sun.xyz, planet.w + more.x + sunGives.w).y;
    if (leaves <= enters)
        return 0.0;

    float all = leaves - enters, sum = 0.0;
    [loop] for (int j = 0; j < samples; j++)
    {
        float along = (j + shift) / samples;
        float3 q = p + sun.xyz * (enters + all * along * along);
        float h, rainy;
        float open;
        sum += Cloud(q, whole, length(q), h, rainy, open) * (1.0 + 1.2 * rainy) * (2.0 * along / samples);
    }

    return sum * all * 0.008 * ground.w * saturate(high * 8.0);
}

// How much of the sun's light comes out of the underside of cloud that is so thick (as ShadeAt
// measures it) between a place and the sun: 1 with none in the way.
//
// Not what gets straight through. Hardly any light gets straight through a cloud: a few tens of
// metres of it is enough to hide the sun's disc. But cloud does not take light in, it throws it
// about, and a good deal of what goes in at the top comes out at the bottom after being thrown
// about many times: that is why it is light under an overcast, and why the shadow of a small
// cloud is only a dimming and the shadow of a storm is deep. How much comes through falls off
// slowly with how thick the cloud is, one over one plus so much for each unit of thickness,
// not by halves and halves again: so a thin cloud takes off a little, an ordinary heap about
// half, a deep tower most, and there is every shade between. (Taken as only what gets
// straight through, any real cloud's shadow was as dark as it could be, and the shadow was
// either all there or not there at all, whatever the cloud.)
float Passes(float thick)
{
    return 1.0 / (1.0 + 0.45 * thick);
}

float ShadeBy(float3 p, int samples, bool whole)
{
    return ShadeAt(p, samples, whole, 0.5);
}

float Shade(float3 p, int samples)
{
    return ShadeAt(p, samples, false, 0.5);
}

// The light of the flashes at a place in or near cloud (from the camera), with the cloud between the flash and the place
// taken into account. A flash is inside its cloud, and its light has to come out through the cloud: so the cloud round the
// channel glows from within, brightest near it and dimmer through more cloud, and the far side of a thick tower gets
// little; and another cloud near by is lit on the side that faces the flash and left dark where the first cloud, or its own
// bulk, is in the way. Three looks along the line from the place to the nearest part of the channel say how much cloud
// that is. Light in cloud is thrown about, not simply stopped, so it falls away slowly with thickness, as the sun's does:
// most of it is soon dimmed, but some gets a long way through.
float3 FlashLit(float3 p)
{
    float3 sum = 0.0;
    [loop] for (int f = 0; f < 2; f++)
    {
        if (flashAt[f].w > 0.0)
        {
            float3 a = flashAt[f].xyz, ab = (flashTo[f].w >= 0.0 ? flashTo[f].xyz : a) - a;
            float along = saturate(dot(p - a, ab) / max(dot(ab, ab), 1.0));
            float3 from3 = a + ab * along, d = p - from3;
            float far2 = dot(d, d);
            // How the light falls away with distance from the channel is one thing, and how bright the flash is at this
            // instant is another, and only the second changes as a stroke dies away: so the lit part of the cloud keeps
            // its size and its shape and simply dims. (Where the light was too faint to be worth working out used to be
            // judged by the two together. As a stroke faded, that edge closed in: the glow was seen to shrink to a point
            // each time, a circle of light drawing in on itself, when it should only have gone dark.) It is left out by
            // distance alone, well out where it is next to nothing at the brightest, and eased off there so there is no edge.
            float reach = 1.0 / (1.0 + far2 / (700.0 * 700.0));
            float gives = flashAt[f].w * reach * saturate((reach - 0.003) / 0.012);
            if (reach > 0.003)
            {
                float thick = 0.0;
                [loop] for (int j = 0; j < 3; j++)
                {
                    float3 q = from3 + d * ((j + 0.5) / 3.0);
                    float h2, r2, o2;
                    thick += Cloud(q, false, length(q), h2, r2, o2);
                }

                thick *= sqrt(far2) / 3.0 * 0.008 * ground.w;
                sum += flashHue[f].rgb * (gives * (0.55 * exp(-0.3 * thick) + 0.3 * exp(-0.08 * thick) + 0.15 * exp(-0.02 * thick)));
            }
        }
    }

    return sum * max(sunGives.r, max(sunGives.g, sunGives.b));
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

// The average over a stretch of something that thins with height (to about a third in `over`
// metres), given the heights at the two ends of the stretch.
float Layer(float low0, float low1, float over)
{
    float fall = (low1 - low0) / over;
    return abs(fall) < 1e-3 ? exp(-low0 / over) : (exp(-low0 / over) - exp(-low1 / over)) / fall;
}

// How far the rain is left behind its cloud by the time it has fallen so far below it, as so many seconds of the wind's
// travel (the wind as the weather has it, which is the wind up at the cloud: it is what the cloud is carried along by).
//
// (It was taken for the wind near the ground, and the cloud's for twice that: but the cloud is drawn going along at the
// weather's wind and no faster, so every curtain trailed twice as far behind its cloud as its own sum allowed. The wind
// near the ground is now worked out from the same rule, for everything near the camera: see SurfaceShare.)
//
// A cloud goes along with the wind up where it is. The wind is slower lower down, held back by the ground: it rises with
// height as a small power of the height (about a seventh over open country), so at a cloud base a kilometre and a half up
// it blows about twice as hard as at ten metres. A drop falling out of the cloud at 8 m/s is carried along by whatever
// wind it is in, always less than the cloud's, and less and less the lower it gets: so it drops behind, slowly at first,
// just under the base where the wind is nearly the cloud's own, and faster and faster towards the ground. Added up over
// the fall, that is the curtain's shape: nearly straight down from the cloud, then sweeping back towards the ground, its
// foot well behind the cloud. (tall.z under nought: worked out so, and the power is what it holds. Nought or over: by
// hand, that share of the wind for the whole of the fall, a straight slant.)
float Trails(float fallen, float baseOver)
{
    if (tall.z >= 0.0)
        return fallen / 8.0 * tall.z;       // (a raindrop falls at about 8 m/s)

    // `baseOver` is how high the cloud base is over the ground under the place (the ground as the weather model has it, taken
    // over a couple of kilometres). The wind falls off towards that ground by the rule above, down to ten metres over it and
    // no further: ten metres is where wind is measured, and there it is still about half the wind at the cloud. Lower than
    // that, and in any hollow of the ground below what the model has, it is taken as the same as at ten metres.
    //
    // (It was reckoned from one height for the whole planet, its lowest ground, and all the way down to nothing there. By
    // that rule the wind dies away faster and faster the nearer that height, and at it there is none at all: so a curtain
    // hung straight for most of its fall, turned sharply over in its last hundred metres, and below that height, over any
    // lower ground, was left behind by the whole of the wind and lay along the ground like smoke. A knee, at one height
    // everywhere.)
    float shear = -tall.z, high = max(baseOver, 50.0), over = high - fallen;
    float part = max(over, 10.0) / high, under = max(10.0 - over, 0.0);
    return (high * ((1.0 - part) - (1.0 - pow(part, shear + 1.0)) / (shear + 1.0)) + under * (1.0 - pow(10.0 / high, shear))) / 8.0;
}

// How much rain is in the air at a place (from the planet's middle), `t` from the camera, for a stretch of sight line `pace` long.
//   Where: below the base of the cloud there (worked out as the cloud works it out).
//   How hard: by the cloud the drops fell out of (see Rains). That is not straight overhead.
//   The cloud is carried along by the wind up where it is; nearer the ground the wind is
//   slower, so the drops are left behind as they fall, further the further they have fallen:
//   the curtain trails back from under its cloud, upwind (tall.z: by how much of the wind).
//   How far down: in damp air, to the ground; in dry air the drops dry up on the way
//   and the curtain fades out in mid air.
// (`along`: the step of the sight line this is asked for, as a length and a way; nothing, if it is asked for one place.)
float RainIn(float3 rel, float t, float pace, float3 along)
{
    float r = length(rel);
    if (r >= planet.w + sunGives.w)
        return 0.0;

    float3 spot = rel / r;
    float2 at = MapPlace(spot);
    float4 about = Map.SampleLevel(Round, at, 3.0);
    if (about.r * tuneB.x <= 0.03)
        return 0.0;

    float4 lifted = Lift.SampleLevel(Round, Eased(at, float2(128.0, 64.0)), 2.0);
    float broad = Lift.SampleLevel(Round, Eased(at, float2(32.0, 16.0)), 4.0).r * rise.x * airy.z;
    float high = broad + max(lifted.r * rise.x - broad, 0.0) * saturate(lifted.a * 1.8);
    float flat = clamp((t - 30000.0) / 50000.0, 0.0, 0.8);
    float fallen = planet.w + high + lifted.g * rise.y + flat * (rise.z - lifted.r * rise.x) - r;
    if (fallen <= 0.0)
        return 0.0;

    float3 east = normalize(float3(-spot.z, 0.0, spot.x) + float3(1e-5, 0.0, 0.0)), north = cross(east, spot);
    float2 wind = (about.ba - 0.5) * 80.0;
    float3 from = rel + (east * wind.x + north * wind.y) * Trails(fallen, r + fallen - tuneF.y - lifted.r * rise.x);
    float rate = Rains(from);
    if (rate <= 0.0)
        return 0.0;

    // Rain falls out of cloud that is there to be seen, and out of nothing else. Rains goes by
    // the weather's map and the pattern of the cells, which say where a shower belongs; the cloud
    // as it is drawn has been bitten into and broken up after that, and a shower placed by the
    // map alone came down through the gaps as well: in the clear middle of a ring of towers,
    // beside a cloud and not under it. So the cloud itself is asked, as drawn with all its
    // edges, low in it over where the drops set out: no cloud there, no rain from there.
    float3 over = normalize(from);
    float base = r + fallen;
    float h1, r1, o1;
    float above = Cloud(over * (base + more.x * tuneB.y * 0.35) + planet.xyz, true, t, h1, r1, o1);
    above = max(above, Cloud(over * (base + more.x * tuneB.y * 0.9) + planet.xyz, true, t, h1, r1, o1));
    rate *= saturate(above * 3.0);
    if (rate <= 0.0)
        return 0.0;

    float dries = saturate((lifted.g - 0.35) / 0.65);
    float rain = rate * 1.2e-3 * tall.y * saturate(fallen / 150.0) * exp(-fallen * dries / 400.0);

    // Gusts. A gust carries the rain it meets along with it and leaves the air behind
    // it thinner of rain: so rain does not fall evenly, it comes down in denser
    // sheets with lighter air between, which sweep along with the wind. The
    // pattern is the gusts' own, carried by the wind as they are. (Left out where
    // a step of the walk is too long to show it.)
    // (Read on the cloud base over where the drops set out, the same for every height they fall
    // through: a sheet is a curtain from the cloud to the ground, leaning as the rain leans.
    // It was read at the place itself, height and all, so it was denser in round patches
    // hanging in the air, like balls, and not in curtains.)
    float ripples = gusty.w * lasts.z * saturate(2.0 - pace / 80.0);
    if (ripples > 0.001)
    {
        // (Taken at places all along the step, no more than sixteen metres apart, and the mean used. A step of the walk
        // close to the camera is as long as it is set, ninety metres as it stands, and the sheets are thirty and a hundred and
        // thirty metres from one to the next: looked for at one place in a step, a sheet was caught whole or missed by where the
        // step happened to fall, which is different in every pixel and every frame. Standing beside a curtain of rain it
        // boiled. The mean over the step is what the step really holds, and is the same wherever the step falls.)
        int places = (int)clamp(ceil(length(along) / 16.0), 1.0, 6.0);
        float sheets = 0.0;
        [loop] for (int s = 0; s < places; s++)
        {
            float3 set = normalize(from + along * ((s + 0.5) / places - 0.5)) * planet.w + planet.xyz + herePos.xyz - gusty.xyz;
            sheets += 0.6 * GustNoise(set / 128.0, 32.0) + 0.4 * GustNoise(set / 32.0, 128.0);
        }

        sheets /= places;
        rain *= max(1.0 + ripples * 1.6 * (sheets * 2.0 - 1.0), 0.0);
    }

    return rain;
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
// (`nearFlash`, `farFlash`: lightning's light in the same two stretches of air, apart from the rest. The air is built up
// over frames now, and a flash is over in a few: built up with the rest it would linger in the haze after it was gone.)
void AirWalk(float3 dir, float end, float split, float start, bool rains, out float3 nearLight, out float3 nearShows, out float3 farLight, out float3 farShows, out float3 nearFlash, out float3 farFlash)
{
    nearFlash = 0.0; farFlash = 0.0;
    nearLight = 0.0; farLight = 0.0;
    nearShows = 1.0; farShows = 1.0;

    // Only inside the air: from where the line enters it (the camera, if the camera is in it) to where it leaves.
    // (Out to where there is next to none of it left: eight times the height it thins over, or the
    // mist's if the mist reaches higher. Stopped short of that, the air ended at a line against space.)
    float2 air = Meets(dir, tuneF.y + max(tuneF.x, tuneG.y > 0.01 ? airy.y : 0.0) * 8.0);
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
    // The same sun as lights the cloud and the ground. The quarter is not a setting: the two ways
    // of scattering above are written as four pi times the share of light sent each way, and a white
    // surface in sunlight that reads 1 is being given pi, so pi over four pi of it is what air sends on.
    float3 strength = tuneG.x * 0.25 * sunGives.rgb;
    float rays = saturate(tuneE.y), raysOver = max(tuneE.y, 1.0);

    // (A kilometre and a half, whatever the game's shadow maps say of themselves. It was tried as far as the furthest of
    // them in use reaches: but the game does not redraw its far maps every frame, it takes them in turn, and says from
    // frame to frame which are fit to use. So the stretch grew and shrank with every frame, and where it ended, where
    // the air stops asking those maps and goes by cloud alone, showed as a ring of shadow round the camera that flashed.
    // The near maps, which are drawn every frame, cover this much, and it is left at that.)
    float close = begin < 1.0 ? min(end, 1500.0) : begin;      // the near stretch only exists with the camera in the air

    // Cloud's shadow along the near stretch. It is asked for at the camera, half way along the
    // stretch and at its end, and taken evenly between those: three askings, not one at each of
    // the twelve steps. (It used to be asked for at the camera only, and that one answer used
    // for the whole stretch. So the air out to a kilometre and a half was all in shadow or all
    // in sun by what was over the camera, and beyond that it went by what was really over it:
    // the cloud's shadow in the air stopped short in a shell round the camera. Looking down, the
    // line of sight reached the ground inside the shell, so the shadow never came down to the
    // ground near by, and where the shell met the ground further off there was a line with dark
    // above it and light below.)
    float overhead = Passes(Shade(float3(0.0, 0.0, 0.0), 3)), overHalf = overhead, overEnd = overhead;
    if (rays > 0.001 && begin < 1.0 && close > 50.0)
    {
        overHalf = Passes(ShadeAt(dir * (close * 0.5), 2, false, 0.3));
        overEnd = Passes(ShadeAt(dir * close, 2, false, 0.7));
    }
    float3 shows = 1.0;
    bool beyond = false;
    // (rooms.y: how many steps the air beyond is walked in. More, and a shaft of light far off in the haze is found and
    // keeps its edges; each costs as much as any other.)
    float farSteps = rooms.y >= 4.0 ? min(rooms.y, 64.0) : 20.0;
    [loop] for (int n = 0; n < 76; n++)
    {
        // Twelve steps close by, and so many beyond; in each the steps lengthen with distance.
        bool near = n < 12;
        if (!near && n - 12 >= farSteps)
            break;
        if (near && close <= begin + 1.0)
            continue;
        float a = near ? begin : close, b = near ? close : end;
        if (b <= a + 1.0)
            continue;
        float k = near ? n : n - 12, of = near ? 12.0 : farSteps;
        float t0 = a + (b - a) * (k / of) * (k / of), t1 = a + (b - a) * ((k + 1.0) / of) * ((k + 1.0) / of);
        float t = lerp(t0, t1, start), pace = t1 - t0;

        float3 p = dir * t, rel = p - planet.xyz;
        float r = length(rel), height = max(r - tuneF.y, 0.0);

        // How thick the air and the mist are over this step: the true average from one end of the
        // step to the other, not what they are at one place in it. Mist lies in a thin layer on
        // the ground, and a step of a line coming down on it from above is often longer than the
        // layer is deep: going by one place in the step, the mist was missed altogether (so it
        // vanished from the ground near by as soon as the camera rose a little above it) or
        // counted for the whole step.
        float low0 = max(length(dir * t0 - planet.xyz) - tuneF.y, 0.0), low1 = max(length(dir * t1 - planet.xyz) - tuneF.y, 0.0);
        float thick = Layer(low0, low1, tuneF.x), damp = Layer(low0, low1, airy.y);

        // The haze near the ground need not thin steadily upwards. Its fall-off can be made sharper
        // (eyes.z over 1): nearly even up to its height and then gone quickly above, a layer with a
        // top to it; or slacker (under 1): thinning at once but trailing a long way up. (Averaged
        // over the step from its two ends and its middle, as there is no exact sum for it then.)
        float sharp = eyes.z > 0.01 ? eyes.z : 1.0;
        if (abs(sharp - 1.0) > 0.02)
            damp = (exp(-pow(low0 / airy.y, sharp)) + 4.0 * exp(-pow((low0 + low1) * 0.5 / airy.y, sharp)) + exp(-pow(low1 / airy.y, sharp))) / 6.0;

        // How much the air counts by which way the line is going through it. Along the air (out
        // towards the horizon, or across the rim of the planet from space) it counts in full;
        // straight through it (down at the ground below from above, or straight up) it can be
        // made to count for less, which clears the view straight down and leaves the haze out
        // at the edge. (airy.x: 1 = all alike, 4 = a quarter as much straight through.)
        float level = 1.0 - abs(dot(dir, rel) / r);
        float counts = lerp(1.0 / airy.x, 1.0, level * level);
        thick *= counts;
        damp *= counts;

        // (Near by, the game's shadow maps say where ships, blocks and near slopes shade the air; they
        // do not reach as far as a mountain's shadow at sunset, so the mountain is asked after as well.)
        float part = saturate(t / max(close, 1.0)) * 2.0;
        float overNear = part < 1.0 ? lerp(overhead, overHalf, part) : lerp(overHalf, overEnd, part - 1.0);
        // (Beyond: two looks through the cloud at each step, at places along the sun's line that differ from step to step, see ShadeAt.
        // From step to step only, the same in every pixel. They were made to differ from pixel to pixel as well, and the air is not
        // built up over frames to average that away: it showed as a stipple over shadowed air and cloud that stayed put on the screen.)
        float lit = (near ? (tuneC.w > 0.5 ? SunReaches(p) : 1.0) * overNear : Passes(ShadeAt(p, 2, false, frac(0.5 + n * 0.618)))) * (1.0 - Ridge(p, 6));
        lit = 1.0 - (1.0 - lit) * rays;

        float noon = dot(rel, sun.xyz) / r;
        // Mist is water in the air, and there is as much of it as the air is humid: none to speak
        // of in dry air, more and more quickly as the air nears its fill. How humid goes by the
        // weather model, taken over a wide patch of its map and read smoothly, so the mist
        // thickens and thins gradually across the country and has no edges.
        if (tuneG.y > 0.01)
        {
            // (Mostly from a close look at the model's map, three kilometres across, with a little
            // of a wide one to steady it. The wide one alone gave unbroken bands right round the
            // planet. The model has damper and drier air side by side within those bands: wet
            // ground and dry, air that has just given up its water as cloud and air that has
            // not, damp air carried in on the wind. Read closely, that is what makes the haze
            // lie in one valley and not the next, and come and go as the weather moves.)
            float2 where = MapPlace(rel / r);
            float humid = 1.0 - (0.25 * Lift.SampleLevel(Round, Eased(where, float2(32.0, 16.0)), 4.0).g + 0.75 * Lift.SampleLevel(Round, Eased(where, float2(128.0, 64.0)), 2.0).g);
            // How much the humidity counts (eyes.w, kept as one more than the setting): at nothing
            // the haze is the same everywhere; higher and it gathers more and more into the most
            // humid places and clears from the rest.
            float wet = saturate((humid - 0.3) / 0.65);
            damp *= pow(max(wet, 1e-4), 2.0 * (eyes.w > 0.5 ? eyes.w - 1.0 : 1.0));

            // On top of what the model gives, if wanted (it is off unless asked for): noise that
            // gathers the haze into banks some ten or twenty kilometres across, which drift and
            // change slowly. This is not from the weather model. (Soft noise on the ground under the
            // place, the same all the way up, taken slowly round a circle with time so it never jumps.)
            if (hazy.x > 0.001)
            {
                float turned = sun.w * (6.2831853 / 64.0);
                float3 under = (rel / r) * (tuneF.y / 60000.0) + float3(0.13, 0.57, 0.31) + float3(cos(turned), sin(turned), cos(turned * 2.0)) * 0.3;
                float4 slow = Puff.SampleLevel(Tile, under, 0);
                float banks = saturate((slow.r * 0.6 + slow.a * 0.4 - 0.3) * 2.6);
                damp *= lerp(1.0, banks * banks * 2.0, hazy.x);
            }
        }

        // Rain. Under cloud that is raining the air is full of falling drops, which scatter and
        // block light as mist does, only far more of them: a grey curtain hanging from the cloud
        // base, seen from as far off as the cloud is, and lit and shaded by the same sum as the
        // rest of the air, so a shaft of sunlight shows up in it brighter than in the air round it. (See RainIn.)
        // (Looked for at several places along a step where the step is long, and the mean taken.
        // A shower is a kilometre or two across and has sharp sides, and far off a step of this
        // walk is several kilometres: asked after at one place in the step, a whole step was full
        // of rain or had none, and the rain showed as great curved bands and layers, each a
        // step's shell round the camera, speckled where one pixel's step caught it and the next's did not.)
        float rain = 0.0;
        if (rains && tall.y > 0.001)
        {
            int looks = (int)clamp(ceil(pace / 100.0), 1.0, 6.0);       // (close by as well, where a step is a couple of hundred metres and a curtain's edge is far sharper than that)
            [loop] for (int look = 0; look < looks; look++)
            {
                float tr = t0 + pace * (look + start) / looks;
                rain += RainIn(dir * tr - planet.xyz, tr, pace / looks, float3(0.0, 0.0, 0.0));
            }
            rain /= looks;
        }

        // The mist and dust are what a shaft of light shows up in. Shafts set past 1 are pushed
        // further than life by having the sunlit mist and dust send on more of the sun's light
        // towards the eye: the beams are brighter. Nothing is taken from the air in shadow and
        // there is no more or less mist than before; only the lit part of it is brighter.
        float3 scatter = blue * thick * blueWay + (grey * thick + mist * damp + rain) * greyWay * raysOver;
        float3 stops = blue * thick + (grey * thick + mist * damp + rain) * 1.1;
        // Light the air sends on a second time: what comes at it from all round (the sky above, the lit
        // ground below), sent on evenly. (Twice their sum is their mean over all directions, in the measure `strength` is in.)
        float3 fromSky, fromGround;
        AllRound(rel, fromSky, fromGround);
        float3 glow = (Sunlight(rel) * lit * scatter + (fromSky + fromGround) * 2.0 * (blue * thick + grey * thick + mist * damp + rain)) * strength;
        // Lightning lights the air as well: the dust and damp in it and the mist near the ground glow round a flash and
        // along a bolt, as they do round any light. (Kept apart from the rest of the air's light, so it is gone when the flash is.)
        float3 struck = Flashes(p) * ((grey * thick + mist * damp + rain) * (tuneG.x * 0.75));

        // Each step: its light, dimmed by the air already passed; then it dims what is beyond it.
        float3 passes = exp(-stops * pace);
        float3 given = glow * (1.0 - passes) / max(stops, 1e-9);
        float3 givenFlash = struck * (1.0 - passes) / max(stops, 1e-9);
        if (!beyond && t >= split)
        {
            beyond = true;
            nearShows = shows;
            shows = 1.0;
        }

        if (beyond)
        {
            farLight += shows * given;
            farFlash += shows * givenFlash;
        }
        else
        {
            nearLight += shows * given;
            nearFlash += shows * givenFlash;
        }

        shows *= passes;
    }

    if (beyond)
        farShows = shows;
    else
        nearShows = shows;
}

//    upTo:   the cloud and rain as far as what the game drew and no further, for the pixels that have something solid on
//            them: rgb = their light, a = how much they hide. (`colour` is of the whole line, as if nothing solid were there.)
struct Walked { float4 colour : SV_Target0; float4 far : SV_Target1; float4 air : SV_Target2; float4 behind : SV_Target3; float4 upTo : SV_Target4; float4 flash : SV_Target5; };

// 1. The walk, on the small picture.
//    colour: the cloud and (with our own air) the air before and behind it, for lines that reach the cloud or the sky.
//    far:    r = how far off the cloud is, g = cloud shadow on what the game drew (only used if the game's own
//            sunlight could not be given it), b = how far off what the game drew is, a = 1 if `air` was worked out here.
//    air:    the air alone, as far as what the game drew, for lines stopped short of the cloud by something solid.
// How many steps the walk takes over one or two stretches of a line (the second `again` on from the
// camera, and none if it has no length), with a step `first` long by the camera that grows by `grow` for each metre further off.
float StepsFor(float grow, float first, float from, float one, float again, float two)
{
    float n = log((first + grow * (from + one)) / (first + grow * from));
    if (two > 0.0)
        n += log((first + grow * (again + two)) / (first + grow * again));
    return n / log(1.0 + grow);
}

Walked PSWalk(VOut i)
{
    Walked o;
    o.colour = 0.0;
    o.far = 0.0;
    o.air = float4(0.0, 0.0, 0.0, 1.0);
    o.behind = float4(0.0, 0.0, 0.0, 1.0);
    o.upTo = 0.0;
    o.flash = 0.0;

    float2 uv = i.uv + shift.xy;
    float stretch;
    float3 dir = Line(uv, stretch);

    float from, to, again, until;
    bool enters = Stretches(dir, from, to, again, until);

    // What the game drew here, if anything, and how far off it is.
    float drawn = Depth.SampleLevel(Exact, uv, 0);
    float surface = drawn > 0.0 ? abs(lens.w / (drawn + lens.z)) * stretch : 1e9;

    // Cloud shadow on it, unless the game's own sunlight has already been given it.
    if (drawn > 0.0 && tuneE.x > 0.0 && tuneF.w < 0.5)
        o.far.g = 1.0 - Passes(ShadeBy(dir * surface, 8, true));

    // A different number for every pixel, and for every frame. Neighbouring pixels get numbers as
    // unlike as can be, so what the steps miss comes out as fine even grain and not as blotches,
    // and the picture kept over frames smooths it away quickly. (Moved on each frame by the
    // golden ratio, which goes round all the values without repeating.)
    float grain = frac(Blue.Load(int3(int2(i.pos.xy) & 63, 0)) + tuneD.y * 0.61803399);
    float grainToo = frac(Blue.Load(int3((int2(i.pos.xy) + int2(23, 41)) & 63, 0)) + tuneD.y * 0.75487767);
    bool ownAir = tuneC.z > 0.5;

    // Anything solid that is nearer than the cloud hides all of it, and that is seen to at full
    // size when the picture is put over the world. Here it is left out of the cloud's picture, so
    // that the edge of a ship or a hand against the cloud is not blurred by the small picture or
    // dragged about by the kept one.
    float solid = Solid(dir, uv, stretch);
    bool hidden = enters && solid < from;
    o.far.b = solid;

    float really = solid;       // how far off what the game drew is, whatever is done with `solid` below
    if (!enters)
        o.far.r = 50000.0;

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
                litAir += amount * Passes(Shade(p, 2));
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

    // (A line that never meets the cloud's slab has no cloud on it, but it still has air: it is not
    // let go here, or the sky stopped dead at the top of the slab. Its two stretches are empty,
    // so the walk below does nothing, and the air is worked out at the end like any other line's.)
    if (!enters)
    {
        from = 0.0; to = 0.0; again = 0.0; until = 0.0;
    }

    // The cloud and the rain are walked as if nothing solid were in the way, on every line. What is solid is seen to at
    // full size when the picture is put over the world (PSDraw): there, a thing nearer than the cloud and rain on its line
    // takes its share of them off, by how far off it is. (The walk used to stop at whatever was solid, once rain was
    // walked with the cloud, so that rain in front of a thing should be right. But the picture this walk makes is small,
    // and kept and built up over many frames: every near thing left its outline in it. A tree against the rain had a
    // bright fringe of rain round it, where the small picture's cells had looked past it; a ship crossing the cloud
    // dragged a smear behind it and left raw grain where it had just been.)
    // (Only the planet itself still ends the walk, taken as a smooth ball: there is no weather under the ground.)
    float2 ball = Meets(dir, ground.x);
    solid = ball.y >= ball.x && ball.x > 0.0 ? ball.x : 1e9;

    // How long the two stretches are with nothing solid in the way, and then as they are.
    float wholeNear = max(min(to, from + 150000.0) - from, 0.0), wholeBeyond = max(min(until, again + 150000.0) - again, 0.0);
    to = min(min(to, solid), from + 150000.0);
    until = min(min(until, solid), again + 150000.0);
    float near = max(to - from, 0.0), beyond = max(until - again, 0.0);
    o.far.r = from + 0.5 * near;

    // (The walk goes on past whatever is solid, but what it had gathered by the time it got that far is set aside: the cloud
    // and rain in front of the solid thing, exactly. One walk gives both.)
    float3 lightTo = 0.0;
    float throughTo = 1.0, reachedTo = 0.0, countedTo = 0.0;
    float3 flashedTo = 0.0;     // (the flash's light as far as the solid thing, kept apart for the same reason as `flashed`)
    bool passed = false;
    float through = 1.0;        // how much of what is behind the cloud still shows
    float3 light = 0.0, flashed = 0.0;     // (flashed: the light of lightning on the cloud and rain of this line, not built up over frames)
    float reached = 0.0, counted = 0.0, began = -1.0;      // (began: how far off the first cloud or rain on this line is)
    if (near + beyond >= 1.0)
    {
        // Walk the two stretches, one after the other. A step is as long as it needs to be for how
        // far off it is: short close by, where the shapes of the cloud are large in the picture,
        // and longer in proportion further off, where they are small. (more.z is the length of a
        // step right by the camera, tuneG.z how much longer a step gets for each metre further
        // off.) That is by distance alone and not by how long the line happens to be: a line cut
        // short by a far ridge and the one next to it that clears the ridge are walked alike, so
        // the skyline does not show through the cloud.
        //
        // Where the weather model has no cloud for a few kilometres round, the walk strides on
        // without looking closely. Each pixel starts a different part of a step in, and a
        // different part each frame, so the steps show as fine grain that the kept picture
        // averages away.
        //
        // more.y is the most close looks one line may have. How many the line would take at the
        // lengths set is worked out first (from its whole length with nothing solid in the way,
        // so neighbouring lines agree). If that is more than it may have, the step by the camera
        // is kept as it is set and the steps are made to grow faster with distance, by just as
        // much as brings the line within what it may have: so cloud close by keeps its
        // fineness, and what is given up is far cloud. (Before, every step on the line was made
        // longer by the same share, the near ones too: with far cloud in view the step set for
        // near cloud was never the one used, and the most steps on a line was what decided how
        // fine everything was, near and far alike.) Only if no rate of growing is enough is
        // every step made longer.
        float steps = more.y, looks = 0.0;
        float stepNear = more.z, stepGrow = tuneG.z;
        float wanted = StepsFor(stepGrow, stepNear, from, wholeNear, again, wholeBeyond);
        if (wanted > steps)
        {
            float slow = stepGrow, fast = max(stepGrow, 1.0);
            [loop] for (int fit = 0; fit < 8; fit++)
            {
                float tried = sqrt(slow * fast);
                if (StepsFor(tried, stepNear, from, wholeNear, again, wholeBeyond) > steps)
                    slow = tried;
                else
                    fast = tried;
            }

            stepGrow = fast;
            float longer = max(StepsFor(fast, stepNear, from, wholeNear, again, wholeBeyond) / steps, 1.0);
            stepNear *= longer;
            stepGrow *= longer;
        }

        // The air between the camera and the cloud: how much there is out to space along this line, from the camera.
        float airHere = AirOut(-planet.xyz, dir);

        // Cloud throws light mostly onwards: it is brightest looked at towards the sun. And a
        // little of it goes on almost dead ahead: looked at with the sun right behind it, the
        // thin edge of a cloud, where there is hardly anything in the light's way, blazes. That is
        // the bright rim round a cloud that stands in front of the sun.
        float towards = dot(dir, sun.xyz);
        float onward = 0.64 / pow(max(1.36 - 1.2 * towards, 0.05), 1.5);
        float phase = 0.7 + 0.3 * min(onward / 0.4, 6.0);
        float rim = min(0.0975 / pow(max(1.9025 - 1.9 * towards, 0.0005), 1.5) * 0.02, 9.0);

        float baseOut = Meets(dir, planet.w).y;      // where the line leaves the air under the cloud base
        bool second = false;
        float t = from + (stepNear + stepGrow * from) * grain;
        float last = to;
        // (For the rain: how light is thrown on by drops. Mist throws nearly all of it onwards, so it is bright only looked at
        // towards the sun. A raindrop is a thousand times the size and throws a good share of it out all round as well, off
        // its faces and back from inside: half of it is taken as going evenly every way. That is what lets a shaft of
        // sunlight show in falling rain from the side, sunlit rain bright against the rain in the cloud's shadow beside it;
        // with the mist's rule alone the sun's part was next to nothing except towards the sun, and no shaft showed.)
        float dropWay = 0.5 + 0.5 * min(0.4224 / pow(max(1.5776 - 1.52 * towards, 0.002), 1.5), 12.0);
        float3 dropLight = tuneG.x * 0.25 * sunGives.rgb / 1.1;
        [loop] for (int k = 0; k < 320; k++)
        {
            if (!passed && t - (stepNear + stepGrow * t) * grain >= really)
            {
                passed = true;
                lightTo = light;
                flashedTo = flashed;
                throughTo = through;
                reachedTo = reached;
                countedTo = counted;
            }

            if (through < 0.02)
                break;

            if (t > last)
            {
                if (second || beyond <= 0.0)
                    break;
                second = true;
                last = until;
                t = again + (stepNear + stepGrow * again) * grain;
                if (t > last)
                    break;
            }

            float stride = stepNear + stepGrow * t;

            // How much of this step is in front of whatever is solid on the line. A step stands for a stretch of the line a
            // stride long that begins a part of a stride before the place it is looked at (`grain`: which part, different
            // in every pixel and frame); so the first begins at the camera, whatever the grain. When the solid thing is
            // inside that stretch, only the part of the stretch in front of it counts towards what is in front of it.
            // (A step used to count whole or not at all. In front of a ship three metres off, in cloud, with a first step
            // of twenty metres, one pixel got twenty metres of cloud over the ship and the next none: the ship was all
            // speckle, dancing from frame to frame.)
            float before = passed ? 1.0 : saturate((really - (t - stride * grain)) / stride);
            float3 p = dir * t;

            // Nothing on the map for a few kilometres round: on, in long strides.
            float3 rel = p - planet.xyz;
            float2 place = MapPlace(normalize(rel));
            float4 round4 = Map.SampleLevel(Round, place, 2.0);
            float lifts5 = Lift.SampleLevel(Round, place, 5.0).b * rise.w * tuneB.z;
            if (round4.r * tuneB.x < 0.015 && lifts5 < 0.015)
            {
                t += stride * 4.0;
                continue;
            }

            // Under the cloud base there is only rain to find, and rain needs either rain on the weather's map or air rising
            // hard enough for a shower, somewhere within a few kilometres: with neither, on in long strides (but never past where
            // the line comes up out through the base, into the cloud). Without this every line under a cloudy sky was looked
            // at closely all the way from the camera to the cloud, rain or no rain, which cost a great deal for nothing.
            if (dot(rel, rel) < planet.w * planet.w && (tall.y <= 0.001 || (round4.g < 0.002 && lifts5 < 0.004)))
            {
                // (Coming up to the base, the walk into the cloud begins a different part of a step in for every pixel and frame, as it
                // does from the camera: begun at the base itself in every pixel alike, the cloud above came out sliced into bands.)
                t = t + stride * 4.0 > baseOut && baseOut > t ? baseOut + stride * grain : t + stride * 4.0;
                continue;
            }

            // (Only looks inside the slab count against how many a line may have: the rain under it does not take from the cloud's fineness.)
            if (dot(rel, rel) >= planet.w * planet.w)
            {
                looks += 1.0;
                if (looks > steps * 1.5)
                    break;
            }

            float h, rainy, open;
            float d = Cloud(p, true, t, h, rainy, open);
            float flashes = 0.0;        // how much of a flash's light this step would send to the eye, cloud or rain (worked out once, below)

            // Rain, under the cloud. The air is full of falling drops, which throw light on and
            // stop it as mist does, only far more of them: lit by the sun where the sun gets to
            // them past the cloud (so a shaft of sunlight shows in the rain), and by the sky and
            // the ground all round.
            if (d <= 0.0 && h <= 0.0 && tall.y > 0.001)
            {
                float drops = RainIn(rel, t, stride, dir * stride);
                if (drops > 0.0)
                {
                    float sunOn = Passes(ShadeAt(p, 4, false, grainToo)) * (1.0 - Ridge(p, 6));       // (four looks towards the sun, not two: the edge of a shaft is the edge of a cloud, and wants finding)
                    if (tuneC.w > 0.5 && t < 1500.0)
                        sunOn *= SunReaches(p);
                    sunOn = 1.0 - (1.0 - sunOn) * saturate(tuneE.y);
                    float3 skyOn, groundOn;
                    AllRound(rel, skyOn, groundOn);
                    float3 lights = (Sunlight(rel) * sunOn * dropWay * max(tuneE.y, 1.0) + (skyOn + groundOn) * 2.0) * dropLight;
                    float taken = 1.0 - exp(-drops * 1.1 * stride);
                    if (!passed && before < 1.0)
                    {
                        float part = 1.0 - exp(-drops * 1.1 * stride * before);
                        lightTo = light + through * part * lights;
                        flashedTo = flashed;
                        throughTo = through * (1.0 - part);
                        reachedTo = reached + through * part * t;
                        countedTo = counted + through * part;
                        passed = true;
                    }

                    light += through * taken * lights;
                    flashes = through * taken * (tuneG.x * 0.6);       // (and the rain, lit by a flash: kept apart likewise)
                    reached += through * taken * t;
                    began = began < 0.0 ? t : began;
                    counted += through * taken;
                    through *= 1.0 - taken;
                }
            }

            t += stride;
            if (d > 0.002)
            {
                // How much cloud is between here and the sun. Nine looks, each nearly twice as far as
                // the last: the first only a hundred metres off, so one bulge shades the next, and
                // the last tens of kilometres, far enough for one cloud to shade another a long way
                // off when the sun is low.
                float between = 0.0, reach = 100.0 * (0.6 + 0.8 * grainToo);     // (not the same lengths in every pixel, or a flat sheet of cloud is shaded in bands)
                // (From deep in the cloud on this line, where three quarters of what is behind is already hidden, five looks
                // over the same distance: what such a step adds to the picture is a quarter or less of what a step at the
                // face does, and how finely its own shading is found shows a quarter as much. These looks are most of what a
                // step in cloud costs.)
                float3 q = p;
                int sunLooks = through < 0.25 ? 5 : 9;
                float further = through < 0.25 ? 4.1 : 1.9;
                [loop] for (int j = 0; j < sunLooks; j++)
                {
                    q += sun.xyz * reach;
                    float h2, r2, o2;
                    between += Cloud(q, false, t - stride, h2, r2, o2) * reach * (1.0 + 1.2 * r2);
                    reach *= further;
                }

                float thickness = 0.008 * ground.w * (1.0 + 1.2 * rainy);
                between *= 0.008 * ground.w;
                // Whether the sun gets here at all, past what is solid. Near by, the game's own shadow
                // maps say, the same ones that put the shadow of a ridge or a ship on the ground: so
                // their shadow falls across cloud as sharply as it falls across rock. They reach a
                // kilometre or two. Beyond that, the weather model's map of the ground says (see Ridge).
                // (Only cloud within a few kilometres: further off, and from space, the game's maps cover
                // great square patches of the planet coarsely, and those squares showed as straight-edged shadow across the cloud.)
                float gameShadow = tuneC.w > 0.5 && t - stride < 4000.0 ? lerp(1.0, SunReaches(p), saturate(2.0 - (t - stride) / 2000.0)) : 1.0;
                float sunShows = (1.0 - Ridge(p, 12)) * gameShadow;

                // Light straight from the sun dies away quickly inside cloud. Light that has bounced once
                // gets further in, twice further still, and so on, each fainter and each thrown about
                // more evenly. Added up, the light falls away smoothly all the way into the cloud, with
                // no depth at which it stops changing. (Taking only the brightest of them, as before, gave
                // dense cloud two flat tones: lit, and one even grey for everything deeper.)
                //
                // Most of the light that comes out of a cloud has been thrown about inside it many
                // times: that part is given three times the weight of the light straight from the
                // sun, and it comes out nearly evenly all round, a little more onwards and a little
                // back the way it came. The straight light keeps its strong push onwards and the rim.
                float soft = 0.9 + 0.1 * phase + 0.12 * max(-towards, 0.0);
                float sunlight = (exp(-between) * (phase + rim) * 0.5 + (0.5 * exp(-0.35 * between) + 0.25 * exp(-0.12 * between) + 0.08 * exp(-0.04 * between)) * soft * 1.4) / 1.66;

                sunlight *= sunShows;

                // Light that has been thrown about inside the cloud comes out again most where the
                // cloud bulges out, and least down in the creases between bulges, where what is
                // round about takes it back in. That is what shows the heaped shape of a cloud.
                sunlight *= 0.45 + 0.55 * open;

                float3 upWay = normalize(rel);
                float noon = dot(upWay, sun.xyz);
                float3 sunColour = Sunlight(rel);

                // How much open sky there is over this place. Not the same as whether the sun gets
                // here: a fold in the shadow of a tower can still have clear sky straight above it,
                // and then the sky lights it and its shape shows in the shadow. Two looks up and
                // outwards, a short one and a long one, along a line that leans a different way
                // round in every pixel and every frame, so that as the picture is built up over
                // frames it becomes a look all round the sky and not along one line.
                float lean = 6.2831853 * grainToo;
                float3 across = normalize(cross(upWay, sun.xyz) + float3(1e-4, 0.0, 0.0)), along = cross(upWay, across);
                float3 skyWay = normalize(upWay + (across * cos(lean) + along * sin(lean)) * 0.8);
                float h3, r3, o3;
                float over = Cloud(p + skyWay * (more.x * 0.05), false, t - stride, h3, r3, o3) * 0.1;
                over += Cloud(p + skyWay * (more.x * 0.22), false, t - stride, h3, r3, o3) * 0.26;
                over *= more.x * 0.008 * ground.w;
                float skyOpen = 0.6 * exp(-over) + 0.4 * exp(-0.2 * over);

                // Light from the sky all round, and off the ground below: this is what the underside of an overcast is lit by.
                // The top of the cloud has the whole sky over it and little sight of the ground; the base the other way about.
                // It too gets less far into thick cloud, so the folds are darker than the faces.
                float3 fromSky, fromGround;
                AllRound(rel, fromSky, fromGround);
                // The sky's light comes down from above, as far as there is open sky to come from; with it,
                // sunlight that other cloud all round has thrown back, which comes the same way.
                float3 fromAbove = (fromSky + sunColour * (0.14 * saturate(noon * 4.0)) * sunShows) * skyOpen * 1.3;
                float3 skyLight = (fromAbove * lerp(0.3, 1.0, h) + fromGround * lerp(1.0, 0.3, h)) * (1.0 - 0.3 * rainy) * (0.3 + 0.7 * open);
                float3 shade = (sunColour * sunlight + skyLight * tuneC.y) * ground.y * sunGives.rgb;

                // Haze, when the air is not being walked as well: the air between the camera and this
                // bit of cloud takes some of its light out and puts its own in.
                if (tuneE.z > 0.0 && !ownAir)
                {
                    float kept = exp(-abs(airHere - AirOut(rel, dir)) * tuneF.x * 2.3e-5 * tuneE.z);
                    float3 haze = (sunColour * float3(0.33, 0.5, 0.9) * 0.55 + (fromSky + fromGround) * 0.5) * ground.y * sunGives.rgb;
                    shade = shade * kept + haze * (1.0 - kept);
                }

                float stops = 1.0 - exp(-d * thickness * stride);
                if (!passed && before < 1.0)
                {
                    float part = 1.0 - exp(-d * thickness * stride * before);
                    lightTo = light + through * part * shade;
                    flashedTo = flashed;
                    throughTo = through * (1.0 - part);
                    reachedTo = reached + through * part * (t - stride);
                    countedTo = counted + through * part;
                    passed = true;
                }

                light += through * stops * shade;
                // Lightning lights the cloud from inside: brightest round the flash, through the bulges more than the creases.
                // Kept apart from the rest of the cloud's light, which is built up over many frames: a flash is over in a few
                // frames, and built up with the rest it lingered in the kept picture and faded out slowly over the whole sky
                // long after it was gone. It is handed on with the air instead, which is fresh every frame.
                flashes = through * stops * ((0.4 + 0.6 * open) * 3.0 * ground.y);
                reached += through * stops * (t - stride);
                began = began < 0.0 ? t - stride : began;
                counted += through * stops;
                through *= 1.0 - stops;
            }

            // (The one place in the walk the flash's light is asked for, for cloud and rain alike: the compiler writes the
            // whole of the cloud out afresh wherever it is asked for, and asked for in two places the walk took ten minutes to build.)
            if (flashes > 0.0 && flashAt[0].w + flashAt[1].w > 0.0)
                flashed += flashes * FlashLit(p);
        }

        if (counted > 0.001)
            o.far.r = reached / counted;


    }

    // The walk stops once only a fiftieth of what is behind still shows, and that fiftieth was
    // left showing. By day it is nothing. At dusk and at night the picture is brightened many
    // times over for the eye, and a fiftieth of a star or of a bright sky is plain to see: stars
    // shone through the thickest cloud. So what is left when the walk stops counts as nothing,
    // and the rest is stretched to match, so thin cloud is as it was.
    if (!passed)
    {
        lightTo = light;
        flashedTo = flashed;
        throughTo = through;
        reachedTo = reached;
        countedTo = counted;
    }

    // (How far off the middle of the cloud and rain in front of what is solid is: handed on in the place of the shadow
    // that is only wanted when the game's own sunlight could not be given it. 0: there is none in front of it.)
    if (tuneF.w >= 0.5)
        o.far.g = countedTo > 0.001 ? reachedTo / countedTo : 0.0;

    o.upTo = float4(lightTo, 1.0 - saturate((throughTo - 0.02) / 0.98));
    through = saturate((through - 0.02) / 0.98);
    o.colour = float4(light + (ownAir ? 0.0 : flashed), 1.0 - through);       // (without our own air there is nowhere fresh to put a flash, and it goes in with the rest)

    // How much of this line's cloud and rain lies beyond whatever is solid on it, 0 to 1: by how much more is hidden on the
    // whole line than as far as the solid thing, or by what share of the line's light comes from beyond it, whichever is
    // more. Nought: the solid thing is behind all of it (the ground under a deck of cloud seen from above, a moon), and the
    // picture of the whole line is the picture in front of it too. (See PSDraw.)
    float lit = dot(light, float3(0.3, 0.5, 0.2)), litTo = dot(lightTo, float3(0.3, 0.5, 0.2));
    o.flash.a = hidden ? 1.0 : passed ? saturate(max((1.0 - o.upTo.a) - through, (lit - litTo) / max(lit, 1e-5))) : 0.0;

    // Our own air, on every line: what is in front of the cloud on it, and what is beyond. It is
    // not put into the cloud's picture: it is handed on apart, and joined to the cloud when the
    // whole is put over the world. (Kept with the cloud, the sky, the haze and the shafts of light
    // all trailed behind anything that moved.) It is built up over frames in its own right, in
    // PSKeep, where what was kept is only used for the same thing as was there before.
    //
    // Each pixel starts its walk through the air a different part of a step in, and a different
    // part again each frame: so over the pixels round about and over the frames it is built up
    // from, a shadow in the air is found at a spread of distances and comes out soft. (All
    // started alike, every pixel looked for shadow at the same few distances, and shadow in
    // the air came out as hard-edged dark patches.)
    if (ownAir)
    {
        float3 l0, s0, l1, s1, f0, f1;
        float still = 0.5 + (frac(Blue.Load(int3((int2(i.pos.xy) + int2(11, 37)) & 63, 0)) + tuneD.y * 0.61803399) - 0.5) * 0.5;       // (half a step's spread: a whole step's left the air speckled where shadow lies in it)
        AirWalk(dir, really, counted > 0.001 && !hidden ? o.far.r : 1e9, still, false, l0, s0, l1, s1, f0, f1);
        o.air = float4(l0, dot(s0, float3(0.3, 0.5, 0.2)));
        o.behind = float4(l1, dot(s1, float3(0.3, 0.5, 0.2)));
        // Lightning, on its own and fresh every frame: its light in the air in front of the cloud; its light on the cloud
        // and rain, seen through that air, as far as whatever is solid on this line and no further (so a flash behind a
        // hill does not show through the hill); and its light in the air beyond, seen through both. Nothing of it goes
        // into anything that is built up over frames: there every flash lingered and faded slowly.
        o.flash.rgb = f0 + s0 * (flashedTo + (1.0 - o.upTo.a) * f1);
        o.far.a = counted > 0.001 && !hidden ? 2.0 : 1.0;       // 2 = there is cloud on this line, and the air is split at it
    }

    return o;
}

// How far, in pixels of the full picture, something `far` off has shifted against what is far behind it since last frame,
// by the camera's own moving. (`tall`: how many pixels high the picture is.)
//
// What was kept for a place is found by where that place was on the screen a frame ago, and that is only as good as the
// distance it is taken to be at: cloud and rain are deep, and one distance for a line of sight through them is a rough
// middle. Standing, walking, or turning on the spot, the error is a small part of a pixel and what was kept can be built on
// for many frames. Flying fast past cloud near by it is pixels a frame: what was kept is then of the wrong place, and built
// on, it smeared the cloud over what was behind it and left the shapes of hills and moons in it. So the further things
// shift, the more of this frame's own picture is taken: at a pixel or two a frame, a quarter of it; at seven, all of it. A
// fast-moving picture is a little grainier for it, and right.
float Shifts(float far, float tall)
{
    return length(wasAt.xyz) / max(far, 1.0) / max(abs(lens.y), 1e-3) * 0.5 * tall;
}

float Hurried(float far, float tall)
{
    return saturate(Shifts(far, tall) * 0.15) * trust.w;
}

// 2. This frame's small picture laid into the kept one, at full size.
// (The kept picture itself; PSKeep below hands it on together with where the cloud and rain are.)
float4 Keeps(VOut i)
{
    // The small picture was walked with its lines nudged, so what belongs here is a nudge back from here.
    float2 at = i.uv - shift.xy;
    float4 now = Now.SampleLevel(Smooth, at, 0);
    if (tuneD.z < 0.5 || trust.x > 0.5)
        return now;

    float far = Far.SampleLevel(Exact, at, 0).r;
    if (far <= 0.0)
        return now;

    // Where this bit of cloud was on the screen last frame.
    float stretch;
    float3 dir = Line(i.uv, stretch);
    // The cloud itself has moved since: the wind carries its shapes along (see `carried` in Cloud),
    // and at a fast time speed that is a long way in one frame. Looked for where the camera's
    // own moving puts it and no further, what was kept was of the cloud beside this bit, and
    // the cloud dragged a smear of itself along as it drifted. So it is looked for where the
    // wind had it a frame ago. (falls4.w: how far the drifting has gone on this frame.)
    float3 nowAt = dir * far;
    if (falls4.w > 0.0)
    {
        float3 spot = normalize(nowAt - planet.xyz);
        float2 where = MapPlace(spot);
        float4 cell = Map.SampleLevel(Round, where, 0);
        float3 east = normalize(float3(-spot.z, 0.0, spot.x) + float3(1e-5, 0.0, 0.0)), north = cross(east, spot);
        float2 wind = (cell.ba - 0.5) * 80.0;
        float lifts = saturate(Lift.SampleLevel(Round, Eased(where, float2(128.0, 64.0)), 2.0).b * rise.w * tuneB.z) * 5.0;
        nowAt -= (east * wind.x + north * wind.y + spot * lifts) * (more.w * falls4.w);
    }

    float3 place = nowAt - wasAt.xyz;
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
    // (With the camera still it used to be left almost alone, four times the spread round about
    // and half as much again: nothing was ever turned away, and cloud that changed, as it does
    // all the time, left its old self showing for as many frames as the picture is built up over.)
    float4 room = (most - least) * lerp(1.2, 0.25, tuneF.z) + lerp(0.08, 0.01, tuneF.z);

    // Beside anything solid that is nearer than the cloud (a ship, a tower, a ridge) what was kept
    // is not to be trusted: a moment ago that thing may have been in front of this bit of sky,
    // and what was kept for it then is nothing at all. Left to build up from that, the cloud
    // newly uncovered behind a moving ship came in over as many frames as the picture is built
    // up over, and showed as a pale trail drawn out behind it. So within two cells of such an
    // edge the kept picture is held hard to what is seen round about now.
    float edge = 0.0;
    [unroll] for (int n = 0; n < 8; n++)
    {
        float2 off = float2(n < 4 ? (n < 2 ? 1.0 : 2.0) * (n % 2 == 0 ? 1.0 : -1.0) : 0.0, n >= 4 ? (n < 6 ? 1.0 : 2.0) * (n % 2 == 0 ? 1.0 : -1.0) : 0.0);
        edge = max(edge, Far.SampleLevel(Exact, at + off * shift.zw, 0).b < far * 0.98 ? 1.0 : 0.0);
    }

    // (Not done any more: the walk now goes past near things, so what was kept behind one is as good as anywhere else,
    // and holding it hard to this frame's rough picture there only put grain along every outline.)
    room = lerp(room, 0.01, edge * 0.0);
    was = clamp(was, least - room, most + room);

    // (Held to what is seen now, but still built up over frames: replaced outright with this frame's rough picture, the edge of every window bar had a band of hatching along it.)
    return lerp(was, now, max(tuneD.w, Hurried(far, i.pos.y / max(i.uv.y, 1e-6))));
}

// 2 (as drawn). The kept picture; and, for the pixels that have something solid on them, the cloud and rain in front of
// that thing, kept and built up over frames in their own right; and the air on every line, likewise.
//
// The picture of the whole line (`colour`) is for the sky. In front of a hill or a ship what counts is only what the walk
// had gathered by the time it reached it (`UpTo`, this frame's, small and rough). Used as it comes, rain in front of a
// hillside was all grain, while the same rain against the sky beside it was smooth: so it is built up over frames as
// well. What was kept for a place is found by where that place on the solid thing was on the screen a frame ago, and it
// is only trusted if what was there then was as far off as this place should have been: the same hill, not a ship that
// has since moved off it or the sky that was behind it. Where it is not to be trusted, this frame's is used as it comes.
//
// The air (`air`, `behind`: in front of the cloud on the line, and beyond it) is done the same way. It used to be put
// over the world as it came, this frame's small picture joined up over nine cells and nothing more: the haze and the
// shafts of light in it shimmered, and over a ship flown through cloud they crawled. Air in front of something solid is
// found a frame ago by where that thing was, and trusted by the same test; air with nothing solid behind it is found by
// which way it lies (the sky is far off), and trusted if there was nothing solid there then either. So nothing is
// dragged along behind a ship or left on a hill when the camera moves: where a thing has moved on or off, the air
// starts again from this frame's. Lightning is not in it (see PSWalk).
//
// Kept with them (`where`): x = how far off the solid thing is (a thousand million for none), for that test next frame,
// made negative if there was cloud on the line, when the air was split at the cloud; y = how far off the middle of the
// cloud and rain in front of the solid thing is (0 if there are none), for the reddening of their light by the air.
struct KeptAll { float4 colour : SV_Target0; float2 where : SV_Target1; float4 up : SV_Target2; float4 air : SV_Target3; float4 behind : SV_Target4; };

KeptAll PSKeep(VOut i)
{
    KeptAll o;
    o.colour = Keeps(i);

    float stretch;
    float3 dir = Line(i.uv, stretch);
    float solid = Solid(dir, i.uv, stretch);
    bool firm = solid < 1e8, ownAir = tuneC.z > 0.5;
    // (Whether there is cloud on this line, as it will be asked when the whole is put over the world.)
    float from, to, again, until;
    bool clouded = Stretches(dir, from, to, again, until) && solid >= from && o.colour.a > 0.02;

    // This frame's, from the small picture's cells round here that saw something about as far off as what is here: and,
    // for the air, that had cloud on their line if there is cloud here, or none if there is none (its air is split at
    // the cloud, and is not the same thing as the air of a line without).
    float2 size = 1.0 / shift.zw, at = (i.uv - shift.xy) * size - 0.5, corner = floor(at + 0.5), part = at - corner;
    float4 up = 0.0, air = 0.0, behind = 0.0;
    float weights = 0.0, middle = 0.0, middles = 0.0, aired = 0.0, sawTo = 0.0;
    [unroll] for (int n = 0; n < 9; n++)
    {
        float2 step = float2(n - (n / 3) * 3, n / 3) - 1.0;
        float2 cell = (corner + step + 0.5) * shift.zw;
        float4 seen = Far.SampleLevel(Exact, cell, 0);
        float2 off = step - part;
        float weight = exp(-dot(off, off) * 0.45) + 0.01;
        weight /= 0.03 + abs(min(seen.b, 1e6) - min(solid, 1e6)) / max(min(solid, 1e6), 1.0);
        weights += weight;
        if (firm)
        {
            up += UpTo.SampleLevel(Exact, cell, 0) * weight;
            float has = tuneF.w >= 0.5 && seen.g > 0.0 ? weight : 0.0;
            middle += min(seen.g, 400000.0) * has;
            middles += has;
        }

        if (ownAir)
        {
            float fits = weight * saturate(seen.a) * ((seen.a > 1.5) == clouded ? 1.0 : 0.03);
            air += Air.SampleLevel(Exact, cell, 0) * fits;
            behind += Behind.SampleLevel(Exact, cell, 0) * fits;
            sawTo += min(seen.b, 1e6) * fits;
            aired += fits;
        }
    }

    up /= max(weights, 1e-6);
    middle = middles > 0.0 ? middle / middles : 0.0;
    if (ownAir)
    {
        air /= max(aired, 1e-6);
        behind /= max(aired, 1e-6);
        sawTo /= max(aired, 1e-6);

        // On the very edge of something near (a ridge against the sky, a ship) none of the small
        // picture's cells round about may have seen it: all of them looked past it at the sky. The
        // air they have is the air of a line that goes on for ever, bright at sunset, and laid on
        // the near thing it drew a glowing line round every dark outline. Where what is here is
        // much nearer than anything the cells saw, it gets no more of their air than its own
        // distance is of theirs: next to none, which is what a near thing has in front of it.
        float share = saturate(min(solid, 1e6) / max(sawTo, 1.0) * 1.5);
        air.rgb *= share;
        air.a = lerp(1.0, air.a, share);
    }

    o.where = float2((firm ? solid : 1e9) * (clouded ? -1.0 : 1.0), firm ? middle : 0.0);
    o.up = firm ? up : 0.0;
    o.air = air;
    o.behind = behind;
    if (tuneD.z < 0.5)
        return o;

    // Where this place was on the screen a frame ago: the place on the solid thing, or for the open sky a place a long
    // way off along the line.
    float3 place = dir * (firm ? solid : 1e5) - wasAt.xyz;
    float ahead = -dot(place, wasBack.xyz);
    if (ahead <= 0.05)
        return o;
    float2 before = float2(dot(place, wasRight.xyz) / (ahead * lens.x), dot(place, wasUp.xyz) / (ahead * lens.y));
    before = float2(before.x * 0.5 + 0.5, 0.5 - before.y * 0.5);
    if (any(before < 0.0) || any(before > 1.0))
        return o;

    // What was kept there, from the four pixels round the spot, each by how near it is, and each only if it was of the
    // same thing as is here now. (Joined up from all four whatever they were, the pixels along the outline of a hill or a
    // ship took a share of what was kept for the sky beside it, and the other way about.)
    float wasFar = length(place), wide, high;
    WasFar.GetDimensions(wide, high);
    float2 spot = before * float2(wide, high) - 0.5, low = floor(spot), across = spot - low;
    float4 upWas = 0.0, airWas = 0.0, behindWas = 0.0;
    float found = 0.0, foundAir = 0.0, middleWas = 0.0, middlesWas = 0.0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        float2 pick = float2(k - (k / 2) * 2, k / 2);
        int2 c = clamp(int2(low + pick), int2(0, 0), int2(wide, high) - 1);
        float2 had = WasFar.Load(int3(c, 0));
        bool same = firm ? abs(abs(had.x) - wasFar) <= 0.04 * wasFar + 0.3 : abs(had.x) >= 1e8;
        float w = same ? lerp(1.0 - across.x, across.x, pick.x) * lerp(1.0 - across.y, across.y, pick.y) : 0.0;
        found += w;
        upWas += WasUp.Load(int3(c, 0)) * w;
        middleWas += had.y > 0.0 ? had.y * w : 0.0;
        middlesWas += had.y > 0.0 ? w : 0.0;

        // The air that was kept there was split at the cloud, if there was cloud on the line then. If there is none
        // now, its two parts are put together into the one that a line without cloud has. If it is the other way about
        // (cloud now and none then) there is no telling the two parts apart, and what was kept is not used.
        float4 a = WasAir.Load(int3(c, 0)), b = WasBehind.Load(int3(c, 0));
        bool split = had.x < 0.0;
        if (split && !clouded)
        {
            a = float4(a.rgb + a.a * b.rgb, a.a * b.a);
            b = float4(0.0, 0.0, 0.0, 1.0);
        }

        float wa = !split && clouded ? 0.0 : w;
        airWas += a * wa;
        behindWas += b * wa;
        foundAir += wa;
    }

    if (firm && found > 0.01)
    {
        float hadMiddle = middlesWas > 0.0 ? middleWas / middlesWas : 0.0;
        float take = trust.y > 0.5 ? 1.0 : max(max(tuneD.w, 0.04), Hurried(middle > 0.0 ? middle : solid, i.pos.y / max(i.uv.y, 1e-6)));
        o.up = lerp(upWas / found, up, take);
        o.where.y = middle > 0.0 ? (hadMiddle > 0.0 ? lerp(hadMiddle, middle, take) : middle) : hadMiddle;
    }

    // (An eighth of the new each frame, or more if the cloud is being built up faster than that: the air changes slowly,
    // and shadow moving through it is a few frames behind at most.)
    if (ownAir && foundAir > 0.01)
    {
        float takes = max(max(tuneD.w, 0.12), Hurried(firm ? solid : 20000.0, i.pos.y / max(i.uv.y, 1e-6)));
        o.air = lerp(airWas / foundAir, air, takes);
        o.behind = lerp(behindWas / foundAir, behind, takes);
    }

    return o;
}

// ---- the light of the sky -------------------------------------------------------------------------
// The game lights a surface with its sun and with one even light from all round that knows nothing of
// this sky. At sunset its sun is gone and the ground is black, though a quarter of the sky may be
// blazing red cloud. So the sky as it is drawn here is looked at all round, coarsely, and what it
// sends is given to the game to light surfaces with in place of its own even light.
//
// First, the light coming from each direction: a picture 32 by 16 (fine enough to be seen mirrored in wet ground and in a ship's side as well), the whole sphere, east and west
// across and up and down the picture. Each is one rough look that way: the cloud in a few long
// steps with a simple sum for its light, the air as it is always walked, and for the half that
// looks down, the ground as the sun and the sky light it.
float3 ProbeWay(float2 uv)
{
    float lon = (uv.x - 0.5) * 6.2831853, lat = (0.5 - uv.y) * 3.1415927;
    return float3(cos(lat) * cos(lon), sin(lat), cos(lat) * sin(lon));
}

float4 PSProbe(VOut i) : SV_Target
{
    float3 dir = ProbeWay(i.uv);

    // The ground, where the look meets it.
    float2 lands = Meets(dir, tuneF.y);
    bool down = lands.y > lands.x && lands.x > 0.0;
    float reach = down ? lands.x : 1e9;
    float3 beyond = 0.0;
    if (down)
    {
        float3 place = dir * reach, rel = place - planet.xyz;
        float3 fromSky, fromGround;
        AllRound(rel, fromSky, fromGround);
        float noon = max(dot(normalize(rel), sun.xyz), 0.0);
        beyond = (Sunlight(rel) * noon * Passes(Shade(place, 2)) * (1.0 - Ridge(place, 6)) + fromSky) * 0.18 * ground.y * sunGives.rgb;
    }

    // The cloud on the way.
    float3 light = 0.0;
    float through = 1.0, reached = 0.0, counted = 0.0;
    float from, to, again, until;
    if (Slab(dir, from, to, again, until) && from < reach)
    {
        to = min(to, reach);
        float stride = (to - from) / 10.0;
        [loop] for (int k = 0; k < 10; k++)
        {
            float t = from + stride * (k + 0.5);
            float3 p = dir * t, rel = p - planet.xyz;
            float h, rainy, open;
            float d = Cloud(p, false, t, h, rainy, open);
            if (d > 0.002)
            {
                float between = ShadeAt(p, 2, false, 0.5);
                float sunlight = (0.45 * exp(-between) + 0.4 * exp(-0.35 * between) + 0.15 * exp(-0.1 * between)) * (1.0 - Ridge(p, 6));
                float3 fromSky, fromGround;
                AllRound(rel, fromSky, fromGround);
                float3 shade = (Sunlight(rel) * sunlight + (fromSky * lerp(0.3, 1.0, h) + fromGround * lerp(1.0, 0.3, h)) * tuneC.y) * ground.y * sunGives.rgb;
                float stops = 1.0 - exp(-d * 0.008 * ground.w * stride);
                light += through * stops * shade;
                reached += through * stops * t;
                counted += through * stops;
                through *= 1.0 - stops;
            }
        }
    }

    // And the air, in front of the cloud and beyond it.
    float3 l0, s0, l1, s1;
    float3 f0, f1;
    AirWalk(dir, reach, counted > 0.001 ? reached / counted : 1e9, 0.5, true, l0, s0, l1, s1, f0, f1);
    // (Held to what a picture can hold: nothing less than none, nothing past ten thousand, and a sum that came to no number at
    // all counts as none. One such cell is added into the light on every surface, and all of that light is then no number either.)
    return float4(min(max(l0 + f0 + s0 * (light + through * (l1 + f1 + s1 * beyond)), 0.0), 1e4), 1.0);
}

// How hard it is raining where the camera is, as drawn: the very sum the rain in the air is drawn
// by (RainIn), asked at the camera's own place, for the plugin to read back. So the rain that is felt
// (drops falling round the camera, on glass and the visor, the wet on surfaces, the sound) begins and
// ends where the curtain that is seen does. (As the rate times the amount, before it is held to 1.)
//
// And round the camera, as a map: 384 by 384 places at the camera's height, east and north of it out
// to two and a half times as far as falling drops are drawn (a cell a metre or two across). Each drop seen falling asks this map whether it
// is raining where the drop is, not where the camera is: so standing dry beside a curtain of rain
// the drops are seen inside the curtain and not round the camera, and walking into it they begin
// at its edge. (Rain varies across the country far more than up and down, so one height does.)
float RainReach()
{
    // (Two and a half times as far as drops are drawn: a drop well above or below the camera is looked up where the rain
    // it belongs to crosses the camera's height, and in a strong wind that is a long way to one side of it.)
    return max(fallsAt.w, 100.0) * 2.5;
}

float4 PSRainMap(VOut i) : SV_Target
{
    float2 off = (i.uv - 0.5) * 2.0 * RainReach();
    float3 place = fallsSide.xyz * off.x + fallsNorth.xyz * off.y;
    return RainIn(place - planet.xyz, length(off), 1.0, float3(0.0, 0.0, 0.0)) / 1.2e-3;
}

// The most rain within some ten metres of each place on that map (as a share of how far drops are drawn), 48 by 48: each
// of its cells is the most over its own eight by eight of the map and the same again all round it. A square of the raindrop
// field asks this once to know whether it can hold any drops at all; whether each drop is there is still asked of the map
// itself, at the drop's own place.
float4 PSRainMost(VOut i) : SV_Target
{
    int2 middle = int2(i.pos.xy) * 8 + 4;
    float most = 0.0;
    [loop] for (int y = -12; y < 12; y++)
        [loop] for (int x = -12; x < 12; x++)
            most = max(most, RainMap.Load(int3(clamp(middle + int2(x, y), 0, 383), 0)));
    return most;
}

// (r: at the camera. g: the most anywhere on the map, so the plugin knows whether there are any drops to draw at all.)
float4 PSHere(VOut i) : SV_Target
{
    float most = 0.0;
    [loop] for (int y = 0; y < 384; y += 12)
        [loop] for (int x = 0; x < 384; x += 12)
            most = max(most, RainMap.Load(int3(x, y, 0)));
    // (b: how thick the cloud is where the camera is, 0 to 1: flying through cloud wets a windscreen with no rain falling.)
    float hHere, rHere, oHere;
    return float4(RainIn(-planet.xyz, 0.0, 1.0, float3(0.0, 0.0, 0.0)) / 1.2e-3, most, Cloud(float3(0.0, 0.0, 0.0), true, 0.0, hHere, rHere, oHere), 0.0);
}

// Then the light that falls on a surface facing each way: a picture 8 by 4 of surfaces, each
// lit by all of the first picture that is on its side, most by what is square on to it. (As a
// white surface would show it: so much light, over pi.) falls3.z: how much of it is used;
// falls3.w: how much of the game's own even light is kept beside it (carried in the picture's
// fourth number as one more than that, which is also how the game's shaders know it is there).
//
// The picture has a fifth row that is not light: it carries where the planet's middle is from the
// camera and how big the planet is, and which way the sun is. With those the game's lighting can
// tell how much daylight there is at each surface it lights, against how much there was where
// the sky was looked at, and give a far hillside on the night side less of this light and one
// further into the day more. (falls4.xyz, in this go only: where the sky was looked at from, from the camera.)
float4 PSGather(VOut i) : SV_Target
{
    // (Sixth and seventh rows: the maps of the grids near by, as the falling rain has them: for each of up to four, the three
    // rows that turn a place from the camera into a cell of its map, twelve in all, and then the four boxes. With those the
    // game's lighting can tell whether a grid stands the way a surface mirrors. How many there are goes in the fifth row.)
    if (i.pos.y >= 5.0)
    {
        int k = ((int)i.pos.y - 5) * 8 + (int)i.pos.x;
        if (k < 12)
            return roomRow[k];
        return roomBox[k - 12];
    }

    if (i.pos.y >= 4.0)
        return i.pos.x < 1.0 ? float4(planet.xyz + falls4.xyz, tuneF.y) : i.pos.x < 2.0 ? float4(sun.xyz, falls3.z) : i.pos.x < 3.0 ? float4(fallsSide.w, fallsNorth.w, falls2.y, 0.0) : float4(rooms.x, 0.0, 0.0, 0.0);     // (third: how bright the sky is mirrored, and how sharply)

    float3 facing = ProbeWay(float2(i.uv.x, i.pos.y / 4.0));
    float3 sum = 0.0;
    [loop] for (int y = 0; y < 64; y++)
    {
        float lat = (0.5 - (y + 0.5) / 64.0) * 3.1415927;
        float patch = cos(lat) * (6.2831853 / 128.0) * (3.1415927 / 64.0);
        [loop] for (int x = 0; x < 128; x++)
        {
            float3 way = ProbeWay(float2((x + 0.5) / 128.0, (y + 0.5) / 64.0));
            sum += ProbeSky.Load(int3(x, y, 0)).rgb * (max(dot(facing, way), 0.0) * patch);
        }
    }

    // Lightning, on everything: each flash lit just now is a light in the sky, on the side of a surface that faces it and a
    // little all round (the cloud it lights is wide). This is not scaled by how much of the sky's light is in use: a flash
    // is as bright as it is.
    float3 flashed = 0.0;
    [unroll] for (int f = 0; f < 2; f++)
    {
        if (flashAt[f].w > 0.0)
        {
            float3 to = flashAt[f].xyz - falls4.xyz;
            float far2 = max(dot(to, to), 1.0);
            flashed += flashHue[f].rgb * (flashAt[f].w * (0.75 * max(dot(facing, to / sqrt(far2)), 0.0) + 0.25) / (1.0 + far2 / (2500.0 * 2500.0)));
        }
    }

    return float4(sum / 3.1415927 * falls3.z + flashed * (0.5 * max(sunGives.r, max(sunGives.g, sunGives.b)) * ground.y), 1.0 + saturate(falls3.w));
}

// Before the game lights the world: cloud shadow on everything it drew, on a small picture...
float PSShade(VOut i) : SV_Target
{
    float stretch;
    float3 dir = Line(i.uv, stretch);
    float drawn = Depth.SampleLevel(Exact, i.uv, 0);
    if (drawn <= 0.0)
        return 0.0;
    return 1.0 - Passes(ShadeBy(dir * (abs(lens.w / (drawn + lens.z)) * stretch), 10, true));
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
// What is put over the game's picture: light to add to it, and how much of what is there still
// shows, colour by colour (the game's picture is multiplied by the second).
struct Drawn
{
    float4 light : SV_Target0;
    float4 shows : SV_Target1;
};

Drawn Lay(float3 light, float shows, float3 tint)
{
    Drawn o;
    o.light = float4(light, 1.0 - shows);
    o.shows = float4(shows * tint, shows);
    return o;
}

// Air does not dim all colours alike: it takes the blue out of what is seen through it first,
// then the green, and the red last (the blue it takes out is the blue of the sky). So far white
// things, snow on a far range or a far ship in sunlight, go cream, then pink, then red, the more
// air they are seen through. The walk through the air keeps one figure for how much still shows;
// this is the colour to give it, from how much air there is between the camera and what was drawn.
float3 Reddens(float3 dir, float solid)
{
    if (solid > 1e8 || tuneC.z < 0.5)
        return 1.0;
    float between = abs(AirOut(-planet.xyz, dir) - AirOut(dir * solid - planet.xyz, dir)) * tuneF.x;
    float3 left = exp(-float3(5.8e-6, 13.5e-6, 33.1e-6) * (8000.0 / tuneF.x) * tuneE.z * min(between, 400000.0));
    return clamp(left / max(dot(left, float3(0.3, 0.5, 0.2)), 1e-4), 0.25, 2.5);
}

// The game lights everything in view with one sun of one colour, and that has been given the
// colour our air gives the sun where the camera is. That is right for what is near the camera
// and wrong for what is far from it: from high up or from space the camera is in clear sunlight,
// white, while the ground it looks down on near the edge of night is in red light, or none. So
// what the game drew far off is put right here, place by place: multiplied by the colour the
// sun really has there over the colour the game was given. Near things (ships, the ground under
// you, anything with lamps on it) are left as they are.
float3 SunFix(float3 dir, float solid)
{
    if (solid > 1e8 || sunHere.a < 0.5)
        return 1.0;
    float3 there = Sunlight(dir * solid - planet.xyz);
    return lerp(1.0, clamp(there / max(sunHere.rgb, 0.02), 0.0, 2.0), saturate((solid - 1500.0) / 3000.0));
}

// How much of the stars and the rest of the far sky is seen. An eye, or a camera, set for
// sunlit ground or cloud cannot see stars at all: they are many thousand times fainter. So the
// far sky is faded out, by two things. By what is bright in view as a whole (a sunlit planet
// filling the view, or the sun itself): the eye closes down, and every star goes. And, place by
// place, by the light of the air and cloud in front of it: a star is not seen through a lit sky
// or the glow at the rim of a planet, though it may be through the dark sky beside it.
// `added` is the light being put over this place. Not the sun's own disc.
float Stars(float3 dir, float solid, float3 added)
{
    if (solid < 1e8 || eyes.y < 0.5)
        return 1.0;
    float glare = dot(added, float3(0.3, 0.5, 0.2)) / max(dot(sunGives.rgb, float3(0.3, 0.5, 0.2)), 1e-3);
    float seen = (1.0 - eyes.x) * saturate(1.0 - glare / 0.02);
    return lerp(seen, 1.0, saturate((dot(dir, sun.xyz) - 0.995) / 0.004));
}

// Whether something stands in the rain's way before it gets to a place (from the camera): 1 if so.
// Rain comes down a slant, by the wind: so the dry place behind a wall is not straight under its
// top but leans downwind of it, there is no rain under a roof with open sides, and as a gust
// passes the dry place shifts. It is found by going back from the place the way the rain came,
// a cell at a time for up to ten cells, through the map each grid near by keeps of which of its
// cells are solid and which are in a sealed room (the surface effects use the same maps to keep
// rain off what is indoors). Only grids: the ground's own overhangs are not in any map.
float RainStopped(float3 place)
{
    int count = (int)(rooms.x + 0.5);
    [loop] for (int e = 0; e < count; e++)
    {
        float4 r0 = roomRow[e * 3], r1 = roomRow[e * 3 + 1], r2 = roomRow[e * 3 + 2], box = roomBox[e];
        float3 cell = float3(dot(r0.xyz, place) + r0.w, dot(r1.xyz, place) + r1.w, dot(r2.xyz, place) + r2.w);
        if (any(cell < -11.0) || any(cell > box.xyz + 11.0))
            continue;

        float3 upwind = float3(dot(r0.xyz, -rainWay.xyz), dot(r1.xyz, -rainWay.xyz), dot(r2.xyz, -rainWay.xyz));
        upwind /= max(max(abs(upwind.x), max(abs(upwind.y), abs(upwind.z))), 1e-4);     // a cell at a time along whichever way it goes fastest, so no cell is stepped over
        [loop] for (int j = 0; j < 10; j++)
        {
            // (From the next cell on, not the drop's own. The map has one answer for a whole cell, and a cell with a sloped block
            // or a half block in it counts as solid all through: so a drop falling through the open half of such a cell, just over
            // a sloping roof, was taken to be inside the block, and no rain fell near a roof of slopes. A drop that really is inside
            // a block cannot be seen anyway, and one in a sealed room still has the room, or its roof, in the next cell up.)
            float3 c = cell + upwind * (j + 1.0);
            if (all(c >= 0.0) && all(c < box.xyz) && Rooms.Load(int4((int3)c + int3((int)(box.w + 0.5), 0, 0), 0)) > 0.5)
                return 1.0;
        }
    }

    return 0.0;
}

// Whether a grid's blocks stand between a lamp and a place its light would fall (both from the
// camera): 1 if so. A lamp shut in a building lights the room it is in, not the rain outside.
// Gone through the same maps as RainStopped, a cell at a time from the lamp towards the place
// for up to 24 cells (the walls round a lamp are near the lamp), beginning a cell and a half
// out from the lamp: the lamp is a block itself and its own cell is solid.
float LampWalled(float3 lamp, float3 place)
{
    int count = (int)(rooms.x + 0.5);
    [loop] for (int e = 0; e < count; e++)
    {
        float4 r0 = roomRow[e * 3], r1 = roomRow[e * 3 + 1], r2 = roomRow[e * 3 + 2], box = roomBox[e];
        float3 cell = float3(dot(r0.xyz, lamp) + r0.w, dot(r1.xyz, lamp) + r1.w, dot(r2.xyz, lamp) + r2.w);
        if (any(cell < -2.0) || any(cell > box.xyz + 2.0))
            continue;

        float3 go = place - lamp;
        float3 along = float3(dot(r0.xyz, go), dot(r1.xyz, go), dot(r2.xyz, go));
        float cells = max(abs(along.x), max(abs(along.y), abs(along.z)));
        along /= max(cells, 1e-4);
        [loop] for (int j = 0; j < 24; j++)
        {
            float gone = 1.5 + j;
            if (gone >= cells)
                break;
            float3 c = cell + along * gone;
            if (all(c >= 0.0) && all(c < box.xyz) && Rooms.Load(int4((int3)c + int3((int)(box.w + 0.5), 0, 0), 0)) > 0.5)
                return 1.0;
        }
    }

    return 0.0;
}

// Rain seen falling close to the camera: how much of this pixel has a drop's streak across it, 0 to 1.
//
// The drops are in the world, not round the camera. The ground about the camera is ruled into
// squares, and over each square there is one line the drops come down, one after another, each
// a streak as long as it falls in the time of one look. The squares are fixed to the ground
// (counted in metres east and north from wherever the camera began, fallsAt), so walking past
// the rain it stays where it is and goes by like anything else that is standing there: near
// drops go by fast and far ones slowly, and turning or stopping does nothing to them. The wind
// leans the lines over (falls.xy: how far a drop is carried sideways for each metre it falls),
// about the height the camera is at, so a gust slants them without moving them along.
//
// A line of sight is followed across the squares one at a time, and in each the line of drops
// there is looked for: where the sight line passes nearest it, whether a drop is at that height
// just now, and whether the sight line goes through it. That place is a real place, so the drop
// is hidden by anything solid nearer, and is left out if a grid's blocks stand in the rain's way
// there (RainStopped). Small squares, 0.3 m, out to 6 m; larger ones, 1.2 m, from there to 35 m; and 2.4 m ones on to 100 m.
// (`lens` gathers, for whatever drops are on this line: x = which side of each drop's middle the line passes, -1 to 1; y = how much drop; z = how far off.)
// How many drops there are for how hard it is raining at a place (0 to 1 of the heaviest), as a share of the most.
//
// More than in step with the rain, so that they gather where it is heavy and are few where it is light; and none at all
// below a little rain, an eighth of the heaviest. Everything that can be seen as a column or a curtain of rain has drops
// in it, thinly in the faint parts and thickly in the dense: the faint even rain a shower is drawn with out to its edge
// has about one drop for every twenty a downpour has, and the gaps the gusts leave between the sheets have none.
// (The cut used to be at three tenths. That is above what most of a light or middling shower ever reaches: its columns
// were plain to see and had no drops in them at all, and drops appeared only in the few cores that got over the cut.)
float DropsFor(float there)
{
    float over = saturate((there - 0.12) / 0.88);
    return over * sqrt(over);
}

float RainSquares(float3 dir, float solid, float2 from2, float2 way2, float high, float climbs, float square, float begin, float finish, float salt, inout float3 lens)
{
    float run = dot(way2, way2);
    if (run < 1e-5)
        return 0.0;         // looking straight along the lines of drops: nothing to draw as a streak

    finish = min(finish, solid);
    float period = 960.0 / square, gap = 1.6 + square, sum = 0.0;
    float filled = min(max(falls2.z, 0.05) / gap, 0.6);       // how much of the way to the next drop a streak takes up
    float true1 = 0.0025 * falls3.x;
    // One line of drops is drawn to a square, but real rain has as many drops over every 0.3 m square as the nearest squares show:
    // a line of drops in a larger square stands for all the lines that would be in it, so many times over. Far off a drop is much
    // thinner than it can be drawn and is drawn fainter to make up; standing for so many, it is that many times less faint (never more than solid).
    float stands2 = (square / 0.3) * (square / 0.3);

    float2 at = from2 + way2 * begin, here = floor(at / square), turn = sign(way2);
    float2 each = square / max(abs(way2), 1e-6);
    float2 next = ((here + max(turn, 0.0)) * square - at) * turn / max(abs(way2), 1e-6);
    float t = begin;
    [loop] for (int n = 0; n < 26; n++)
    {
        if (t > finish)
            break;

        // How hard it is raining where the line of sight crosses this square (see PSRainMap), asked once for the square and
        // before any of its drops is looked for: so a square with no rain in it costs one look at the map and nothing more,
        // and one in light rain has only as many lots of drops looked for as it can hold. (It used to be asked for each drop
        // that the line of sight was found to pass through, after all the work of finding it: every square had every lot of
        // drops worked out, rain or no rain, and nearly all of that was thrown away.)
        //
        // By the rain itself there, 0 to 1 of the heaviest: not by how thick it is drawn, which the Amount setting scales.
        //
        // Where the place really is, not where its line of drops stands at the camera's height: the lines lean with the
        // wind, so a drop above the camera is upwind of that and one below is downwind, by the lean times its height. And
        // the rain itself is not straight up and down either: the curtain trails back from under its cloud as it falls (see
        // RainIn), by so much of the wind (tall.z), so the same curtain is somewhere else again at that height. Both are
        // allowed for, and the map, which is of the camera's height, is asked at the place that answers for this one. The
        // map is read cell by cell, not blended between cells: a curtain has a sharp edge and the drops keep it.
        //
        // A shower is drawn out to its edge no fainter than a quarter of the heaviest, so that its edge shows: that floor
        // is rain too thin to see drops falling in, and none are drawn in it. The drops are in the curtains.
        // (falls.z: whether the drops go by the rain at all, or are as many as set whatever the weather.)
        float most = falls.w;
        if (falls.z > 0.5)
        {
            // (Asked at the middle of the square, at the height the line of sight passes it, and blended between the map's
            // cells. It was asked at the point where the line of sight comes into the square, cell by cell: so two pixels on
            // the same drop could get different answers at the edge of a curtain, and as the gust sheets moved through the
            // map the drops there flickered on and off. A square now has one answer, and it changes smoothly as a curtain
            // moves across it. The curtain is no less sharp: a cell of the map is a metre or two.)
            //
            // (This is only to know how many lots of drops the square can need at most, so that an empty one is passed over
            // cheaply: the most rain found at its middle and its four corners. Whether each drop is there is settled for
            // that drop, at its own place, below. For a while the square's one answer was used for all its drops, to save
            // work: but a far square is some metres across, wider than a thin curtain, and its drops then went by the rain
            // at its middle and not where they were. They came and went as squares, not along the curtain.)
            float2 middle = (here + 0.5) * square - from2;
            float reaches = clamp(dot(middle, way2) / run, begin, finish);
            float2 placed = middle - falls.xy * (climbs * reaches * (1.0 + 0.9 * rooms.z));
            float2 scale2 = 1.0 / (2.0 * RainReach());
            // (One look, at a picture made for it of the most rain anywhere within some ten metres: see PSRainMost. It was
            // five looks at the map itself, at the middle of the square and its corners, for every square a line of sight
            // crosses: some hundreds of looks for every pixel of the screen before a single drop was drawn.)
            float there = RainMost.SampleLevel(Exact, saturate(0.5 + placed * scale2), 0);
            there = saturate(there * 1.15 / max(tall.y, 0.01));
            most = falls.w * DropsFor(there);
        }

        [loop] for (int lot = 0; lot < 12; lot++)       // (as many lots of drops to a square as it holds; each costs as much as the first)
        {
            float chance = saturate(most - lot);
            if (chance <= 0.0)
                break;

            // Where in its square this line of drops stands (not at the middle, or the rain would be in rows).
            float3 key = float3(here, salt + lot * 9.0);
            float2 stands = (here + 0.15 + 0.7 * float2(GustHash(key, period), GustHash(key + float3(0.0, 0.0, 3.0), period))) * square;
            float nearest = dot(stands - from2, way2) / run;
            if (nearest <= begin || nearest >= finish)
                continue;

            float wide = max(true1, 0.0011 * fallsUp.w * nearest);        // a drop is a couple of millimetres across, which further off is far less than a pixel: it is drawn no thinner than can be seen, and fainter for it
            float2 past = from2 + way2 * nearest - stands;
            float miss = length(past);
            if (miss >= wide)
                continue;

            float z = (high + climbs * nearest + falls2.x) / gap + GustHash(key + float3(0.0, 0.0, 5.0), period) * 37.0;
            float slot = floor(z), within = frac(z);

            // How hard it is raining where this drop is, at its own place and height (blended between the map's cells, which
            // are a metre or two: enough to keep a drop at a curtain's very edge from flickering, no more).
            if (falls.z > 0.5)
            {
                float2 mine = (stands - from2) - falls.xy * (climbs * nearest * (1.0 + 0.9 * rooms.z));
                float rains = saturate(RainMap.SampleLevel(Smooth, saturate(0.5 + mine / (2.0 * RainReach())), 0) / max(tall.y, 0.01));
                chance = saturate(falls.w * DropsFor(rains) - lot);
            }

            if (GustHash(float3(here, slot * 7.0 + salt + lot), period) >= chance)
                continue;

            float drop = (1.0 - miss / wide) * smoothstep(0.0, filled * 0.2, within) * (1.0 - smoothstep(filled * 0.8, filled, within)) * min(true1 / wide * stands2, 1.0);
            if (drop > 0.001 && rooms.x > 0.5)
                drop *= 1.0 - RainStopped(dir * nearest);
            drop *= 0.4 + 0.6 * GustHash(float3(here.yx, slot + salt), period);
            sum += drop;
            lens += float3(dot(past, float2(-way2.y, way2.x)) / (sqrt(run) * wide), 1.0, nearest) * drop;
        }

        // On to the next square the line of sight crosses.
        if (next.x < next.y)
        {
            t = begin + next.x;
            next.x += each.x;
            here.x += turn.x;
        }
        else
        {
            t = begin + next.y;
            next.y += each.y;
            here.y += turn.y;
        }
    }

    return sum;
}

float Streaks(float3 dir, float solid, out float3 lens)
{
    lens = 0.0;
    if (falls.w <= 0.001)
        return 0.0;

    // The line of sight in metres east, north and up, and then with the lean of the rain taken
    // out of it, so that the lines of drops stand straight up and only east and north are left to cross.
    float3 way = float3(dot(dir, fallsSide.xyz), dot(dir, fallsNorth.xyz), dot(dir, fallsUp.xyz));
    float2 way2 = way.xy + falls.xy * way.z;
    // (And squares of 2.4 m from 35 m out to about 100 m, for rain seen falling a good way off.)
    float sum = RainSquares(dir, solid, fallsAt.xy, way2, fallsAt.z, way.z, 0.3, 0.0, 6.0, 3.0, lens)
        + RainSquares(dir, solid, fallsAt.xy, way2, fallsAt.z, way.z, 1.2, 6.0, 35.0, 41.0, lens)
        + RainSquares(dir, solid, fallsAt.xy, way2, fallsAt.z, way.z, 2.4, 35.0, min(120.0, fallsAt.w), 83.0, lens);

    // And further still if asked for (fallsAt.w: how far), in squares as large as it takes to get there in the same number of them: the further, the fewer drops to the metre.
    if (fallsAt.w > 120.0)
        sum += RainSquares(dir, solid, fallsAt.xy, way2, fallsAt.z, way.z, max((fallsAt.w - 120.0) / 22.0, 4.8), 120.0, fallsAt.w, 127.0, lens);
    return saturate(sum * falls3.y);
}

Drawn PSDraw(VOut i)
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
        return Lay(shade * ground.y * sunGives.rgb * (0.25 + lit) * 0.8, 0.2, 1.0);
    }

    // The cloud itself, unless something solid is nearer than it.
    float from, to, again, until;
    bool cloudy = Stretches(dir, from, to, again, until) && solid >= from;
    float4 cloud = cloudy ? Was.Load(int3(i.pos.xy, 0)) : float4(0.0, 0.0, 0.0, 0.0);
    bool clouded = cloud.a > 0.02;

    // The small picture's cells round here: the nearest and the eight about it, joined up into a
    // full-size one by how near each is. A cell only counts for much if what it saw was like
    // what is here: about as far off (so the air in front of a ship is not smeared with the sky
    // beside it), and with cloud on its line if there is cloud here, or without if there is
    // not (its air is split at the cloud, and is not the same thing as the air of a line with
    // none). Averaging nine is also what smooths the air, which is not built up over frames.
    float2 size = 1.0 / shift.zw, at = (i.uv - shift.xy) * size - 0.5, corner = floor(at + 0.5), part = at - corner;
    float4 air = 0.0, behind = 0.0, upTo = 0.0;
    float3 flash = 0.0;
    float cut = 0.0;
    bool keptAir = tuneC.z > 0.5 && rooms.w > 0.5;      // the air built up over frames (PSKeep): then only the rest is joined up here
    float shadow = 0.0, weights = 0.0, aired = 0.0, cloudAt = 0.0, sawTo = 0.0, beganAt = 0.0, middleAt = 0.0, plains = 0.0;
    [unroll] for (int n = 0; n < 9; n++)
    {
        float2 step = float2(n - (n / 3) * 3, n / 3) - 1.0;
        float2 cell = (corner + step + 0.5) * shift.zw;
        float4 seen = Far.SampleLevel(Exact, cell, 0);
        float2 off = step - part;
        float weight = exp(-dot(off, off) * 0.45) + 0.01;
        weight /= 0.03 + abs(min(seen.b, 1e6) - min(solid, 1e6)) / max(min(solid, 1e6), 1.0);
        shadow += seen.g * weight;
        weights += weight;

        float has = 1.0;
        if (tuneC.z > 0.5)
            has = saturate(seen.a) * ((seen.a > 1.5) == clouded ? 1.0 : 0.03);
        if (!keptAir)
        {
            air += Air.SampleLevel(Exact, cell, 0) * weight * has;
            behind += Behind.SampleLevel(Exact, cell, 0) * weight * has;
        }

        float4 struck = Flash.SampleLevel(Exact, cell, 0);
        flash += struck.rgb * weight * has;
        cut += struck.a * weight;
        cloudAt += min(seen.r, 400000.0) * weight * has;
        // (Where the cloud and rain on a line begin and where their middle is, for what a solid thing hides of them: joined
        // up between the cells by nearness alone, and only from cells that had any. The weights above lean hard towards the
        // cells that saw something as far off as what is here, which on a hillside is one cell or another by turns: taken
        // by those, a far slope in rain came out in square patches, rain on one and none on the next.)
        float plain = seen.a > 1.5 ? exp(-dot(off, off) * 0.45) : 0.0;
        beganAt += min(seen.g, 400000.0) * plain;
        middleAt += min(seen.r, 400000.0) * plain;
        plains += plain;
        sawTo += min(seen.b, 1e6) * weight * has;
        aired += weight * has;
    }

    shadow /= weights;
    bool haveAir = aired > weights * 0.0005;
    air /= max(aired, 1e-6);
    behind /= max(aired, 1e-6);
    flash /= max(aired, 1e-6);
    if (keptAir)
    {
        air = WasAir.Load(int3(i.pos.xy, 0));
        behind = WasBehind.Load(int3(i.pos.xy, 0));
    }

    cloudAt /= max(aired, 1e-6);
    sawTo /= max(aired, 1e-6);
    beganAt = tuneF.w >= 0.5 ? beganAt / max(plains, 1e-6) : 0.0;
    middleAt = plains > 1e-6 ? middleAt / plains : cloudAt;

    // Something solid on this line: it hides what cloud and rain are beyond it. How much of them is in front of it is not
    // known exactly (the small picture only says where they begin on the line and where their middle is), so it is taken
    // as spread evenly from where they begin to as far again past their middle: none in front of a thing nearer than
    // where they begin, all of it in front of one beyond that far end, and in proportion between.
    // (By what has been kept of where they are, built up over frames: see PSKeep. `beganAt` and `middleAt` above are this
    // frame's alone and are only fallen back on where nothing has been kept yet.)
    // Something solid on this line: the cloud and rain in front of it are what the walk had gathered when it got that
    // far (`upTo`), taken from this frame's small picture by the cells that saw something about as far off as what is
    // here, as the air is. Not from the kept picture, which is of the whole line: that is for the sky. So cloud beyond a
    // hill is hidden by the hill exactly, and rain in front of it is all there; and since nothing kept is used on solid
    // things, nothing is left behind them when they move. (It was tried by rule of thumb, from where the cloud and rain on
    // a line begin and where their middle is: but a line can have rain close by and cloud far beyond the hill, and no rule
    // from two distances can tell those apart. Far cloud showed through the hills.)
    //
    // But only where the solid thing does hide some of them (`cut`: how much of the line lies beyond it, from the cells that
    // saw something about as far off). Where it hides none, the ground under a deck of cloud looked down on, or a moon beyond
    // all of it, the picture of the whole line is the picture in front of it, and that is used: the same picture as the sky
    // beside it has. (It used to get its own picture wherever anything solid was on the line. The two are joined up from
    // the small picture differently, this one by how far off the solid thing is: so the same cloud came out a little
    // different over every change in the ground behind it, and the hills and valleys under a cloud showed through it as
    // if pressed into it, with the line of the horizon across it.)
    if (solid < 1e8)
        cloud = lerp(cloud, WasUp.Load(int3(i.pos.xy, 0)), trust2.x > 0.5 ? saturate(cut / max(weights, 1e-6) * 6.0) : 1.0);       // (built up over frames in PSKeep)

    // On the very edge of something near (a ridge against the sky, a ship) none of the small
    // picture's cells round about may have seen it: all of them looked past it at the sky. The
    // air they have is the air of a line that goes on for ever, bright at sunset, and laid on
    // the near thing it drew a glowing line round every dark outline. Where what is here is
    // much nearer than anything the cells saw, it gets no more of their air than its own
    // distance is of theirs: next to none, which is what a near thing has in front of it.
    if (tuneC.z > 0.5)
    {
        float share = saturate(min(solid, 1e6) / max(sawTo, 1.0) * 1.5);
        if (share < 1.0)
        {
            if (!keptAir)       // (what is kept has had this done to it already)
            {
                air.rgb *= share;
                air.a = lerp(1.0, air.a, share);
            }

            flash *= share;
            if (solid < 1e8)
                cloud *= share;
        }
    }

    // Cloud shadow laid over the picture: only if the game's own sunlight could not be given it.
    float shaded = 1.0 - shadow * tuneE.x * (1.0 - tuneF.w);

    if (tuneC.z > 0.5)
    {
        // Our own air, fresh this frame, with the kept picture of the cloud put between the air
        // in front of it and the air beyond it.
        // (The air in front of the cloud takes the blue out of the cloud's light first, as it does
        // out of anything seen through it: far cloud goes cream, then pink.)
        float through = 1.0 - cloud.a;
        // (On something solid, the cloud and rain in front of it are nearer than it is: about half as far, taken evenly. Not as far
        // as the cloud on the whole line, which may be a bank far beyond the hill: reddened by all that air, the rain in front of a
        // hill came out red wherever there was cloud far behind the hill, in the shape of that cloud.)
        // (And by how far off they really are, which the walk says: the middle of what it had gathered by the time it got to
        // the solid thing. Half the way to the thing was tried, and is right for a hill; for a moon or a far range seen
        // through rain near by it was hundreds of kilometres, and reddened them as a sunset would.)
        float nearAt = solid < 1e8 ? WasFar.Load(int3(i.pos.xy, 0)).y : 0.0;
        // (How far off the cloud is, from the cells round here that have cloud on their lines and from no others. It was taken
        // from all of them, and at the edge of a cloud or of a sheet of rain most have none: what those hold for a distance is
        // not the cloud's at all, tens of kilometres, and the edge was reddened as if it were that far off. Every cloud seen
        // through rain, and every sheet of rain, had an orange fringe. With no such cell near, it is not reddened.)
        float cloudFar = plains > 1e-6 ? middleAt : 0.0;
        float3 warmed = cloud.a > 0.001 ? Reddens(dir, solid < 1e8 ? (nearAt > 0.0 ? nearAt : min(0.5 * solid, cloudFar)) : cloudFar) : 1.0;
        // (And lightning's light on all of it, this frame's: it is not in anything that is built up over frames.)
        float3 added = air.rgb + flash + air.a * warmed * (cloud.rgb + through * behind.rgb);
        float3 tinted = Reddens(dir, solid) * SunFix(dir, solid) * Stars(dir, solid, added);

        // Lightning: the bolt itself, where it is not behind anything solid; dimmed by the air it is seen through, and by
        // the cloud if it is beyond the cloud on this line.
        [unroll] for (int f = 0; f < 2; f++)
        {
            if (flashAt[f].w > 0.0 && flashTo[f].w >= 0.0)
            {
                float boltFar;
                float bolt = Bolt(dir, flashAt[f].xyz, flashTo[f].xyz, flashTo[f].w, flashHue[f].w, boltFar);
                if (bolt > 0.002 && boltFar < solid)
                    added += lerp(flashHue[f].rgb, 1.0, 0.5) * (bolt * flashAt[f].w * 8.0 * ground.y * max(sunGives.r, max(sunGives.g, sunGives.b)) * air.a * (clouded && boltFar > cloudAt ? through : 1.0));
            }
        }

        // Rain falling close by. A drop is clear water: it has no colour of its own, it gathers
        // light like a lens. So a streak mostly makes brighter whatever is seen through it (a
        // lamp, a lit window, a bright sky behind it lights it up; against the dark it hardly
        // shows), and adds a little of the daylight from all round that it scatters.
        //
        // Each drop is lit where it is. The sun's part of the daylight reaches it only if the
        // sun does: not in the shadow of a ship or a wall (the game's own shadow maps, which
        // reach a kilometre or so), and less under cloud. A lamp near by lights the drops in
        // its reach, and only those: rain falling through a spotlight's beam shows the beam.
        // And what is seen through a drop is not what is straight behind it: a drop bends the
        // view like a lens, turned over and pulled in from the sides (falls4.x: how far).
        float showsHere = air.a * through * behind.a * shaded;
        float3 lens;
        float streaked = Streaks(dir, solid, lens);
        if (streaked > 0.0)
        {
            float away = lens.z / max(lens.y, 1e-4);
            float3 where = dir * away;

            float3 fromSky, fromGround;
            AllRound(-planet.xyz, fromSky, fromGround);
            float sunOn = (tuneC.w > 0.5 && away < 1500.0 ? SunReaches(where) : 1.0) * Passes(Shade(where, 2));
            float3 daylight = (Sunlight(-planet.xyz) * 0.25 * sunOn + fromSky + fromGround) * ground.y * sunGives.rgb;

            float3 lamps = 0.0;
            int count = (int)(falls4.y + 0.5);
            [loop] for (int n = 0; n < count; n++)
            {
                float3 to = lampAt[n].xyz - where;
                float far = length(to);
                float reach = saturate(1.0 - far / max(lampAt[n].w, 0.01));
                float beam = lampHue[n].w > -0.5 ? smoothstep(lampHue[n].w, lampHue[n].w + 0.12, dot(-to / max(far, 1e-3), lampAim[n].xyz)) : 1.0;
                float lights = reach * reach * beam;
                if (lights > 0.001 && rooms.x > 0.5)
                    lights *= 1.0 - LampWalled(lampAt[n].xyz, where);
                lamps += lampHue[n].rgb * lights;
            }

            // How brightly a drop shows. As set (falls2.w), against anything dark: the ground, a hillside, a ship. But up
            // in the rain itself, or in cloud, what is behind a drop is the same even grey as what is round it, and a
            // clear drop over even grey is nothing at all: the drops were there and could not be seen, so rain seemed only
            // to fall near the ground. There a drop is seen by the light it throws itself, which is a good deal of what
            // falls on it from all round. So where the air and rain in front of what the game drew are themselves bright
            // (`veiled`: as bright as half the daylight, or more), a drop shows as if set to 1.6, whatever it is set to;
            // where they are not, exactly as set.
            float veiled = saturate(dot(added, float3(0.3, 0.5, 0.2)) / max(dot(daylight, float3(0.3, 0.5, 0.2)) * 0.5, 1e-5));
            float shown = max(falls2.w, 1.6 * veiled);
            float gathers = 1.0 + 0.9 * shown * streaked;
            if (falls4.z > 0.5 && falls4.x > 0.001)
            {
                // What the drop shows in place of what is straight behind it.
                float2 bent = float2(lens.x / max(lens.y, 1e-4) * 0.6, -1.0) * (falls4.x * 0.03 / max(away, 0.6));
                float3 seenThrough = BehindRain.SampleLevel(Smooth, i.uv + bent, 0).rgb;
                added = added * gathers + seenThrough * (streaked * showsHere) * tinted * gathers;
                tinted *= 1.0 - streaked;
            }
            else
            {
                added *= gathers;
                tinted *= gathers;
            }

            // (A lamp's light on a drop counts for a good deal more than the daylight's does, weight
            // for weight: a drop in a beam is lit from one side against the dark and throws the
            // light back at the eye, which is why rain shows so plainly in a headlamp. At what it
            // was given before, the same share as daylight, it could not be seen at all.)
            // (And it does not go by the setting for how brightly drops show against what is behind them: turned down, that took the lamps down with it.)
            added += (daylight * 0.06 * shown + lamps * 0.9 * rainWay.w) * streaked;
            // (And by lightning: the drops between the camera and a flash catch it, each where it is.)
            added += Flashes(where) * (0.5 * ground.y * streaked);
        }

        return Lay(added, showsHere, tinted);
    }

    // The game's air: shafts as a dimming and brightening of the picture. Shadowed air is darker,
    // but never dark: the sky still lights it. Seen from above the base, the air under it is behind the cloud.
    float seen = lerp(1.0, 1.0 - cloud.a, saturate(air.a));
    float shafts = 1.0 - 0.55 * (1.0 - exp(-air.g * tuneE.y * 1.5)) * seen;
    float3 beams = Sunlight(-planet.xyz) * float3(1.0, 0.95, 0.85) * air.b * tuneE.y * ground.y * sunGives.rgb * 0.6 * seen;
    float shows = (1.0 - cloud.a) * shaded * shafts;
    return Lay(cloud.rgb * shafts + beams, shows, Stars(dir, solid, cloud.rgb * shafts + beams));
}";

        [StructLayout(LayoutKind.Sequential)]
        private struct Constants
        {
            public Vector4 Planet, Ground, Sun, Lens, Right, Up, Back, More, TuneA, TuneB, TuneC, TuneD, Shift, WasRight, WasUp, WasBack, WasAt, TuneE, TuneF, TuneG, TuneH, SunGives, Rise, Reach, Form, Stormy, Stormy2, Airy, SunHere, Eyes, Hazy, Tall, Lasts, Gusty, HerePos, Falls, Falls2, Falls3, FallsSide, FallsNorth, FallsUp, FallsAt, RainWay, Rooms, RoomA0, RoomA1, RoomA2, RoomB0, RoomB1, RoomB2, RoomC0, RoomC1, RoomC2, RoomD0, RoomD1, RoomD2, BoxA, BoxB, BoxC, BoxD, Falls4, LampAt0, LampAt1, LampAt2, LampAt3, LampAt4, LampAt5, LampAt6, LampAt7, LampHue0, LampHue1, LampHue2, LampHue3, LampHue4, LampHue5, LampHue6, LampHue7, LampAim0, LampAim1, LampAim2, LampAim3, LampAim4, LampAim5, LampAim6, LampAim7, FlashAt0, FlashAt1, FlashTo0, FlashTo1, FlashHue0, FlashHue1, Trust, Trust2;
        }

        private const int PuffSide = 128;

        private static Device _device;
        private static DeviceContext _context;
        private static VertexShader _vs;
        private static Task _shadersMaking;

        /// <summary>Every shader this draws with: its text, its name in the text, and what kind it is.</summary>
        internal static void Shaders(System.Collections.Generic.List<string[]> into)
        {
            foreach (string one in new[] { "VS:vs_5_0", "PSWalk:ps_5_0", "PSKeep:ps_5_0", "PSDraw:ps_5_0", "PSShade:ps_5_0", "PSLay:ps_5_0", "PSProbe:ps_5_0", "PSGather:ps_5_0", "PSHere:ps_5_0", "PSRainMap:ps_5_0", "PSRainMost:ps_5_0" })
                into.Add(new[] { ShaderSource, one.Split(':')[0], one.Split(':')[1] });
        }
        private static PixelShader _walk, _keep, _draw, _shadeShader, _lay, _probeShader, _gatherShader;
        private static Texture2D _probe, _skyLight;
        private static RenderTargetView _probeTarget, _skyLightTarget;
        private static ShaderResourceView _probeView, _skyLightView;
        private static int _probeTurn;

        // The rain where the camera is, as the graphics card draws it, read back a frame late.
        private static PixelShader _hereShader, _rainMapShader, _rainMostShader;
        private static Texture2D _rainMost;
        private static RenderTargetView _rainMostTarget;
        private static ShaderResourceView _rainMostView;
        private static Texture2D _rainMap;
        private static RenderTargetView _rainMapTarget;
        private static ShaderResourceView _rainMapView;
        private static volatile float _hereAround, _hereCloud;

        /// <summary>How thick the cloud is where the camera is, 0 (clear air) to 1, as drawn; 0 if it is not known just now.</summary>
        public static float CloudHere => _hereTicks != 0 && System.Diagnostics.Stopwatch.GetTimestamp() - _hereTicks < System.Diagnostics.Stopwatch.Frequency ? _hereCloud : 0f;
        private static Texture2D _here, _hereCopy;
        private static RenderTargetView _hereTarget;
        private static ShaderResourceView _hereView;
        private static bool _hereAsked;
        private static Vector3D _hereAskedAt, _hereAt;
        private static volatile float _hereRain;
        private static long _hereTicks;
        private static volatile bool _skyLightReady;

        /// <summary>For the status page: how many times the sky's light has been worked out, and how many times it has been handed to the game's lighting.</summary>
        public static int SkyLightMade, SkyLightHanded;

        public static string SkyLightStatus()
        {
            bool patched = false;
            try
            {
                patched = System.IO.File.Exists(System.IO.Path.Combine(ShaderInstaller.LiveDir, ShaderOverride.PostBaseRelativePath));
            }
            catch
            {
            }

            return "Sky light on the world: " + (WeatherState.SkyLight <= 0.00001f ? "off (set to 0)" : !WeatherState.OwnAir ? "off (needs \"Our own air\")" : "on")
                + "; worked out " + SkyLightMade + " times, handed to the game's lighting " + SkyLightHanded + " times; the game's lighting shader "
                + (patched ? "has our change in its folder (it is in use after a shader reload)." : "does NOT have our change: press Shaders.");
        }

        /// <summary>The light the sky sends to a surface facing each way (8 by 4, all round), for the game's lighting to use; null until there is one.</summary>
        /// <summary>The sky itself by direction (32 by 16, all round), for the game's lighting to mirror in glossy and wet surfaces; null until there is one.</summary>
        public static ShaderResourceView SkySeen => SkyLight != null ? _probeView : null;

        public static ShaderResourceView SkyLight => _skyLightReady && !_failed && WeatherState.SkyLight > 0.00001f && WeatherState.SkyModel && WeatherState.OwnAir ? _skyLightView : null;
        private static Buffer _constants, _shadeConstants;
        private static BlendState _blend, _multiply;
        private static DeviceContext _shadeContext;
        private static Texture2D _shade;
        private static RenderTargetView _shadeTarget;
        private static ShaderResourceView _shadeView;
        private static int _shadeWide, _shadeTall, _shadeVersion = -1;
        private static readonly byte[] ShadeCells = new byte[WeatherMap.FineW * WeatherMap.FineH * 8];
        private static bool _shadeFailed;
        private static long _shadedTicks;       // when cloud shadow last went into the game's own sunlight
        private static readonly object Gate = new object();
        private static RasterizerState _raster;
        private static DepthStencilState _noDepth;
        private static SamplerState _round, _exact, _tile, _smooth;
        private static Texture2D _map;
        private static ShaderResourceView _mapView;
        private static Texture2D _lift;                 // how far the cloud base is raised at each place on the map
        private static ShaderResourceView _liftView;
        private static Texture2D _blue;                 // blue noise, for where each pixel's walk starts
        private static ShaderResourceView _blueView;
        private static Texture3D _puff;
        private static ShaderResourceView _puffView;
        private static Task<byte[]> _puffMaking;
        private static readonly byte[] Cells = new byte[WeatherMap.FineW * WeatherMap.FineH * 8];
        private static int _version = -1;
        private static bool _mapStale = true;

        // The weather model moves on in steps (two minutes of the planet's time each), and hands
        // over a new map at each. Shown as they come, everything the map drives (where the cloud
        // is, how high, the haze, the wind) jumps at each step, which shows plainly when the
        // planet's time is run fast. So the map that is drawn is not the newest one: it slides from
        // the one before to the newest over the time a step takes, and is level with the newest
        // just as the next arrives. It is one step behind the model, and never jumps.
        private static readonly byte[] Latest = new byte[WeatherMap.FineW * WeatherMap.FineH * 8];     // the newest from the model
        private static readonly byte[] From = new byte[WeatherMap.FineW * WeatherMap.FineH * 8];       // what was being shown when it arrived
        private static long _arrived, _before;      // when the newest arrived, and the one before it
        private static double _stepTakes = 1.0;     // seconds between the last two
        private static float _slid = 1f;            // how far from the one to the other the map that is drawn has got
        private static bool _anyMap;

        // Once a frame, on the render thread, after asking the model for its map. `fresh`: a new one has just come.
        private static void SlideMap(bool fresh)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            double frequency = System.Diagnostics.Stopwatch.Frequency;
            if (fresh)
            {
                if (!_anyMap)
                {
                    // The first: nothing to slide from.
                    System.Buffer.BlockCopy(Latest, 0, Cells, 0, Latest.Length);
                    _anyMap = true;
                    _slid = 1f;
                    _mapStale = true;
                    _arrived = _before = now;
                    return;
                }

                System.Buffer.BlockCopy(Cells, 0, From, 0, Cells.Length);     // from wherever the drawn map has got to, so even a step that comes early does not jump
                _before = _arrived;
                _arrived = now;
                _stepTakes = Math.Min(Math.Max((_arrived - _before) / frequency, 0.03), 300.0);
                _slid = 0f;
            }

            if (!_anyMap || _slid >= 1f)
                return;

            // Not every frame: when it has moved on by a sixtieth of the way (more often could not be told apart), and at the end.
            float to = (float)Math.Min((now - _arrived) / frequency / _stepTakes, 1.0);
            if (to < 1f && to - _slid < 1f / 60f)
                return;

            _slid = to;
            int share = (int)(to * 256f + 0.5f);
            byte[] from = From, latest = Latest, shown = Cells;
            Parallel.For(0, 64, part =>
            {
                int begin = (int)((long)shown.Length * part / 64), end = (int)((long)shown.Length * (part + 1) / 64);
                for (int n = begin; n < end; n++)
                    shown[n] = (byte)(from[n] + (((latest[n] - from[n]) * share) >> 8));
            });

            if (to >= 1f)
                System.Buffer.BlockCopy(Latest, 0, Cells, 0, Latest.Length);    // exactly the newest at the end, with nothing lost to rounding
            _mapStale = true;
        }
        private static bool _failed;
        private static long _lastTicks;
        private static float _driftStep;   // how far that went on the last frame
        private static double _drift;      // rounds of the drifting of the lumps

        // The small picture of this frame's walk, how far off its cloud is, and the two full-size
        // pictures that take turns being the kept one and the one it is rebuilt into.
        private static Texture2D _now, _far, _air, _behind, _upTo, _flash;
        private static RenderTargetView _nowTarget, _farTarget, _airTarget, _behindTarget, _upToTarget, _flashTarget;
        private static ShaderResourceView _nowView, _farView, _airView, _behindView, _upToView, _flashView;
        private static readonly Texture2D[] KeptAir = new Texture2D[2];         // kept: the air in front of the cloud on each line, built up over frames (see PSKeep)
        private static readonly RenderTargetView[] KeptAirTarget = new RenderTargetView[2];
        private static readonly ShaderResourceView[] KeptAirView = new ShaderResourceView[2];
        private static readonly Texture2D[] KeptBehind = new Texture2D[2];      // and the air beyond it
        private static readonly RenderTargetView[] KeptBehindTarget = new RenderTargetView[2];
        private static readonly ShaderResourceView[] KeptBehindView = new ShaderResourceView[2];
        private static readonly Texture2D[] Kept = new Texture2D[2];
        private static readonly Texture2D[] KeptFar = new Texture2D[2];         // kept with it: where the cloud and rain are on each line (see PSKeep)
        private static readonly RenderTargetView[] KeptFarTarget = new RenderTargetView[2];
        private static readonly ShaderResourceView[] KeptFarView = new ShaderResourceView[2];
        private static readonly Texture2D[] KeptUp = new Texture2D[2];          // kept: the cloud and rain in front of what is solid (see PSKeep)
        private static readonly RenderTargetView[] KeptUpTarget = new RenderTargetView[2];
        private static readonly ShaderResourceView[] KeptUpView = new ShaderResourceView[2];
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
        /// <summary>How fast the game is drawing, for the menu: frames a second now, the time the last frames took, the average over about ten seconds, and the slowest frame of the last few seconds.</summary>
        public static string FrameStatus = "Frames: not measured yet.";

        private static long _frameTicks, _frameTold;
        private static double _frameNow, _frameAverage, _frameSlowest;

        // Once a frame, on the render thread: how long since the last one.
        private static void NoteFrame()
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            double frequency = System.Diagnostics.Stopwatch.Frequency;
            double took = _frameTicks == 0 ? 0.0 : (now - _frameTicks) * 1000.0 / frequency;
            _frameTicks = now;
            if (took <= 0.0 || took > 2000.0)
                return;     // the first frame, or the game was held up (a menu, a load): not a frame time

            if (_frameNow <= 0.0)
                _frameNow = _frameAverage = _frameSlowest = took;

            _frameNow += (took - _frameNow) * Math.Min(1.0, took / 300.0);              // settles in about a third of a second
            _frameAverage += (took - _frameAverage) * Math.Min(1.0, took / 10000.0);    // and this in about ten seconds
            _frameSlowest = Math.Max(took, _frameSlowest - (_frameSlowest - _frameNow) * Math.Min(1.0, took / 5000.0));     // the slowest lately: let go of over about five seconds

            if ((now - _frameTold) / frequency > 0.25)
            {
                _frameTold = now;
                var culture = System.Globalization.CultureInfo.InvariantCulture;
                FrameStatus = "FPS " + (1000.0 / _frameNow).ToString("0", culture)
                    + "        frame " + _frameNow.ToString("0.0", culture) + " ms"
                    + "        average " + (1000.0 / _frameAverage).ToString("0", culture) + " FPS"
                    + "        slowest " + _frameSlowest.ToString("0.0", culture) + " ms";
            }
        }

        public static void Draw(Device device, RenderTargetView target, int width, int height, Matrix view, Matrix projection)
        {
            NoteFrame();
            lock (Gate)
                DrawHeld(device, target, width, height, view, projection);
        }

        // The last lot of bytes of the map: how far the cloud base is raised and how hard the air is rising, four bytes a cell.
        private static void UploadLift(DeviceContext context)
        {
            fixed (byte* cells = Cells)
                context.UpdateSubresource(new DataBox((IntPtr)(cells + WeatherMap.FineW * WeatherMap.FineH * 4), WeatherMap.FineW * 4, 0), _lift, 0);
            context.GenerateMips(_liftView);
        }

        // The settings give each size of noise as the size of one of its lumps; the block of noise is about five lumps across.
        private static Vector4 ShapeSizes()
        {
            return new Vector4(MathHelper.Clamp(WeatherState.Shape1Size, 200f, 20000f), MathHelper.Clamp(WeatherState.Shape2Size, 100f, 8000f),
                MathHelper.Clamp(WeatherState.Shape3Size, 20f, 2000f), MathHelper.Clamp(WeatherState.Shape4Size, 5f, 500f)) * 5f;
        }

        private static Vector4 ShapeReach()
        {
            return new Vector4(MathHelper.Clamp(WeatherState.Shape1Reach, 0.05f, 2f), MathHelper.Clamp(WeatherState.Shape2Reach, 0.05f, 2f),
                MathHelper.Clamp(WeatherState.Shape3Reach, 0.05f, 2f), MathHelper.Clamp(WeatherState.Shape4Reach, 0.05f, 2f));
        }

        // The convection setting is the width of one cell; the block of noise is four cells across.
        private static Vector4 ShapeForm()
        {
            return new Vector4(MathHelper.Clamp(WeatherState.Shape1Round, 0f, 1f), MathHelper.Clamp(WeatherState.Shape2Round, 0f, 1f),
                MathHelper.Clamp(WeatherState.ConvectionSize, 200f, 20000f) * 4f, MathHelper.Clamp(WeatherState.ConvectionAmount, 0.05f, 1f));
        }

        private static Vector4 ShapeStrengths()
        {
            return new Vector4(MathHelper.Clamp(WeatherState.Shape1Strength, 0f, 1f), MathHelper.Clamp(WeatherState.Shape2Strength, 0f, 1f),
                MathHelper.Clamp(WeatherState.Shape3Strength, 0f, 1f), MathHelper.Clamp(WeatherState.Shape4Strength, 0f, 1f));
        }

        /// <summary>What the air has done to the colour of sunlight by the time it reaches the camera (see Sunlight in the shader): white by day, yellow to red towards the edge of night, nothing past it. For the game's own sunlight (FrameFeed).</summary>
        public static Vector3 SunTint = Vector3.One;

        /// <summary>When SunTint was last worked out.</summary>
        public static long SunTintTicks;

        private static Vector4 _eyes;
        private static float _eyesClosed;

        // How far the eye has closed down for what is bright in view: a sunlit planet filling much
        // of the view, or the sun itself. It takes a second or so to close and to open again.
        private static void NoteEyes(Vector3D toCentre, float lowRadius, Vector3 sun, Matrix view)
        {
            if (!WeatherState.StarFade)
            {
                _eyesClosed = 0f;
                _eyes = new Vector4(0f, 0f, MathHelper.Clamp(WeatherState.AirMistSharp, 0.3f, 6f), MathHelper.Clamp(WeatherState.AirMistContrast, 0f, 6f) + 1f);
                return;
            }

            var forward = new Vector3(-view.M13, -view.M23, -view.M33);
            double far = toCentre.Length();
            float want = 0f;
            if (far > 1.0)
            {
                Vector3 toPlanet = (Vector3)(toCentre / far);
                float wide = far > lowRadius ? (float)Math.Asin(lowRadius / far) : MathHelper.PiOver2;       // how big the planet looks, as an angle from its middle to its edge
                float off = (float)Math.Acos(MathHelper.Clamp(Vector3.Dot(forward, toPlanet), -1f, 1f));
                float inView = MathHelper.Clamp((wide + 0.7f - off) / 0.7f, 0f, 1f) * MathHelper.Clamp(wide / 0.35f, 0f, 1f);
                float sunlit = MathHelper.Clamp(0.5f - 0.5f * Vector3.Dot(sun, toPlanet) + 0.15f, 0f, 1f);  // how much of the side that faces the camera the sun is on
                want = MathHelper.Clamp(inView * sunlit * 2.5f, 0f, 1f);
            }

            want = Math.Max(want, MathHelper.Clamp((Vector3.Dot(forward, sun) - 0.75f) / 0.2f, 0f, 1f));
            float step = (float)Math.Min(1.0, Math.Max(_frameNow, 1.0) / 1200.0);
            _eyesClosed += (want - _eyesClosed) * step;
            _eyes = new Vector4(_eyesClosed, 1f, MathHelper.Clamp(WeatherState.AirMistSharp, 0.3f, 6f), MathHelper.Clamp(WeatherState.AirMistContrast, 0f, 6f) + 1f);
        }

        // What the game's sunlight has been given this frame, for the drawing to put right place by place (see SunFix in the shader).
        private static Vector4 SunHereNow()
        {
            bool given = WeatherState.TintGameSun && WeatherState.OwnAir && WeatherState.SkyModel
                && System.Diagnostics.Stopwatch.GetTimestamp() - SunTintTicks < System.Diagnostics.Stopwatch.Frequency / 2;
            return given ? new Vector4(SunTint, 1f) : new Vector4(1f, 1f, 1f, 0f);
        }

        // The same sum as SunAir and Sunlight in the shader, for the one place the camera is at.
        private static void NoteSunTint(Vector3D toCentre, float lowRadius, Vector3 sun)
        {
            double r = toCentre.Length();
            if (r < 1.0)
                return;

            double depth = MathHelper.Clamp(WeatherState.AirDepth, 1000f, 12000f), ratio = WorldRatio(lowRadius);
            double c = -Vector3D.Dot(toCentre, (Vector3D)sun) / r;
            double up = Math.Max(r - lowRadius, 0.0) / depth, x = ratio + up, here = Math.Exp(-up), a = Math.Sqrt(1.5707963 * x);
            double through;
            if (c >= 0.0)
                through = here * a / ((a - 1.0) * c + 1.0);
            else
            {
                double s = Math.Sqrt(Math.Max(1.0 - c * c, 0.0)), lowest = x * s - ratio;
                through = Math.Max(2.0 * Math.Exp(-Math.Max(lowest, 0.0)) * Math.Sqrt(1.5707963 * x * s) - here * a / ((a - 1.0) * -c + 1.0), 0.0) + Math.Max(-lowest, 0.0) * 4000.0;
            }

            double more = Math.Max(through - here, 0.0) * MathHelper.Clamp(WeatherState.CloudSunset, 0f, 8f);
            SunTint = new Vector3((float)Math.Exp(-0.045 * more), (float)Math.Exp(-0.11 * more), (float)Math.Exp(-0.26 * more));
            SunTintTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        /// <summary>
        /// How many times wider than its air is deep the world is taken to be, for sunlight coming in low.
        /// The Earth is 6371 km across its radius with air that thins to a third in about 8 km: 796.
        /// The setting is in Earths; it cannot be less than this planet really is.
        /// </summary>
        private static float WorldRatio(float lowRadius)
        {
            float own = lowRadius / MathHelper.Clamp(WeatherState.AirDepth, 1000f, 12000f);
            return Math.Max(796f * MathHelper.Clamp(WeatherState.SunsetWorld, 0.01f, 4f), own);
        }

        // What every pass needs to know: where the planet and the sun are, the camera, and the settings of the cloud.
        // ---- how far rain is left behind its cloud (the shader's Trails, kept alike) ----
        private const float WindShear = 0.14f;      // the wind rises with height as this power of the height: about a seventh, over open country

        /// <summary>What the shader is given for the slant: the share of the wind, set by hand; or, worked out, the power above made negative.</summary>
        private static float SlantNow()
        {
            return WeatherState.PrecipSlantAuto ? -WindShear : MathHelper.Clamp(WeatherState.PrecipSlant, 0f, 1f);
        }

        /// <summary>Seconds of the wind's travel that rain so far below its cloud has been left behind by; `baseHigh` is how high the cloud base is over the ground.</summary>
        private static float Trails(float fallen, float baseHigh)
        {
            if (!WeatherState.PrecipSlantAuto)
                return fallen / 8f * MathHelper.Clamp(WeatherState.PrecipSlant, 0f, 1f);

            // (As the shader has it: see Trails there. Here the ground is taken as the planet's low ground.)
            float high = Math.Max(baseHigh, 50f), over = high - fallen;
            float part = Math.Max(over, 10f) / high, under = Math.Max(10f - over, 0f);
            return (high * ((1f - part) - (1f - (float)Math.Pow(part, WindShear + 1f)) / (WindShear + 1f)) + under * (1f - (float)Math.Pow(10f / high, WindShear))) / 8f;
        }

        /// <summary>At a height so far below the base: what share of the wind the rain is being left behind by, for each metre it falls (the slope of Trails, times 8).</summary>
        private static float TrailShare(float fallen, float baseHigh)
        {
            if (!WeatherState.PrecipSlantAuto)
                return MathHelper.Clamp(WeatherState.PrecipSlant, 0f, 1f);

            float high = Math.Max(baseHigh, 50f);
            return 1f - (float)Math.Pow(Math.Max(high - fallen, 10f) / high, WindShear);
        }

        /// <summary>For the menu: the share of the wind the foot of a shower is left behind by over its whole fall, as worked out for a cloud base at the usual height.</summary>
        public static float SlantWorkedOut()
        {
            float high = MathHelper.Clamp(WeatherState.SkyHeight, 50f, 30000f);
            return WindShear / (WindShear + 1f);
        }

        /// <summary>
        /// What share of the weather's wind blows so high over the ground. The weather's wind is the wind up at the cloud,
        /// which is what carries the cloud along; the ground holds the air near it back, and the wind falls off towards
        /// it as a small power of the height (the same rule the rain's trailing goes by). At ten metres, under a cloud
        /// base a kilometre and a half up, it is half the wind at the cloud. Never taken lower than ten metres: that is
        /// where wind is measured, and what is felt standing on the ground.
        /// </summary>
        public static float SurfaceShare(float overGround)
        {
            float high = MathHelper.Clamp(WeatherState.SkyHeight, 50f, 30000f);
            return (float)Math.Pow(MathHelper.Clamp(Math.Max(overGround, 10f) / high, 0f, 1f), WindShear);
        }

        private static Constants Basics(Vector3D centre, Vector3D camera, float groundRadius, float lowRadius, Vector3 sun, Matrix view, Matrix projection)
        {
            _rainCentre = centre;
            _rainLow = lowRadius;
            _rainKnown = true;
            WeatherSurfaces.Lightning.Fill(camera, out Vector4 flashAt0, out Vector4 flashTo0, out Vector4 flashHue0, out Vector4 flashAt1, out Vector4 flashTo1, out Vector4 flashHue1);
            return new Constants
            {
                Planet = new Vector4((Vector3)(centre - camera), lowRadius + MathHelper.Clamp(WeatherState.SkyHeight, 50f, 30000f)),
                Ground = new Vector4(groundRadius, MathHelper.Clamp(WeatherState.SkyBright, 0f, 8f), WeatherState.SkyShow, MathHelper.Clamp(WeatherState.SkyOpacity, 0.02f, 4f)),
                Sun = new Vector4(sun, (float)_drift),
                Lens = new Vector4(1f / Math.Abs(projection.M11), 1f / Math.Abs(projection.M22), projection.M33, projection.M43),
                Right = new Vector4(view.M11, view.M21, view.M31, 0f),
                Up = new Vector4(view.M12, view.M22, view.M32, 0f),
                Back = new Vector4(view.M13, view.M23, view.M33, 0f),
                More = new Vector4(MathHelper.Clamp(WeatherState.SkyDepth, 300f, 12000f), MathHelper.Clamp(WeatherState.SkySteps, 8f, 128f), MathHelper.Clamp(WeatherState.StepNear, 20f, 500f), MathHelper.Clamp(WeatherState.CloudDrift, 0f, 1f) * lowRadius / 35f),
                TuneA = ShapeSizes(),
                TuneB = new Vector4(MathHelper.Clamp(WeatherState.CloudCover, 0.1f, 10f), MathHelper.Clamp(WeatherState.CloudShallow, 0.05f, 1f), MathHelper.Clamp(WeatherState.CloudRise, 0f, 8f), MathHelper.Clamp(WeatherState.Shape3Kind, 0, 3)),
                TuneC = new Vector4(MathHelper.Clamp(WeatherState.CloudSwirl, 0f, 3f), MathHelper.Clamp(WeatherState.CloudUnderlight, 0f, 4f), WeatherState.OwnAir ? 1f : 0f, 0f),
                SunGives = new Vector4(WeatherState.SunGives, WeatherMap.GroundLift + WeatherMap.DryLift),
                Rise = new Vector4(WeatherMap.GroundLift, WeatherMap.DryLift, WeatherMap.AverageUp, WeatherMap.UpdraftSpan),
                Reach = ShapeReach(),
                Form = ShapeForm(),
                Stormy = new Vector4(MathHelper.Clamp(WeatherState.TowerEdgeSize, 50f, 5000f) * 5f, MathHelper.Clamp(WeatherState.TowerEdgeStrength, 0f, 3f), MathHelper.Clamp(WeatherState.TowerEdgeReach, 0.05f, 3f), MathHelper.Clamp(WeatherState.TowerEdgeKind, 0, 3)),
                Stormy2 = new Vector4(MathHelper.Clamp(WeatherState.TowerEdge2Size, 20f, 2000f) * 5f, MathHelper.Clamp(WeatherState.TowerEdge2Strength, 0f, 3f), MathHelper.Clamp(WeatherState.TowerEdge2Reach, 0.05f, 3f), MathHelper.Clamp(WeatherState.TowerEdge2Kind, 0, 3)),
                Eyes = _eyes,
                Hazy = new Vector4(MathHelper.Clamp(WeatherState.AirMistPatchy, 0f, 1f), CellLives(out float cellStep), cellStep, MathHelper.Clamp(WeatherState.TowerEdgeRise, 1f, 10f)),
                Tall = new Vector4(MathHelper.Clamp(WeatherState.CeilingNeeds, 0.2f, 4f), MathHelper.Clamp(WeatherState.PrecipDensity, 0f, 10f), SlantNow(), MathHelper.Clamp(WeatherState.AnvilStream, 0f, 1f)),
                Lasts = new Vector4(MathHelper.Clamp(WeatherState.TowerEdge2Far, 0.1f, 20f), MathHelper.Clamp(WeatherState.PrecipSharp, 0.25f, 20f), MathHelper.Clamp(WeatherState.PrecipRipple, 0f, 3f), MathHelper.Clamp(WeatherState.PrecipDetail, 0f, 1f)),
                Gusty = new Vector4(WeatherSurfaces.Gusts.DriftWrapped(4096.0), WeatherSurfaces.Gusts.Strength),
                HerePos = new Vector4(WeatherSurfaces.Gusts.Wrapped(camera, 4096.0), 0f),
                Falls = _falls,
                Falls2 = _falls2,
                Falls3 = new Vector4(MathHelper.Clamp(WeatherState.RainStreakWidth, 0.2f, 8f), MathHelper.Clamp(WeatherState.RainStreakShow, 0f, 4f), MathHelper.Clamp(WeatherState.SkyLight, 0f, 8f), MathHelper.Clamp(WeatherState.SkyLightKeeps, 0f, 1f)),
                FallsSide = new Vector4(_fallsSide.X, _fallsSide.Y, _fallsSide.Z, MathHelper.Clamp(WeatherState.SkyMirror, 0f, 100f)),
                FallsNorth = new Vector4(_fallsNorth.X, _fallsNorth.Y, _fallsNorth.Z, MathHelper.Clamp(WeatherState.SkyMirrorSharp, 0.1f, 8f)),
                FallsUp = _fallsUp,
                FallsAt = _fallsAt,
                FlashAt0 = flashAt0, FlashAt1 = flashAt1, FlashTo0 = flashTo0, FlashTo1 = flashTo1, FlashHue0 = flashHue0, FlashHue1 = flashHue1,
                RainWay = _rainWay,
                Rooms = new Vector4(ShelterFeed.RoomView != null ? ShelterFeed.RoomCount : 0, MathHelper.Clamp(WeatherState.AirStepsFar, 8f, 64f),
                    TrailShare(lowRadius + MathHelper.Clamp(WeatherState.SkyHeight, 50f, 30000f) - (float)(camera - centre).Length(),
                        Math.Max(lowRadius + MathHelper.Clamp(WeatherState.SkyHeight, 50f, 30000f) - (float)(camera - centre).Length(), 0f) + WeatherState.OverGround), 0f),
                RoomA0 = Room(0), RoomA1 = Room(1), RoomA2 = Room(2), BoxA = Room(3),
                RoomB0 = Room(4), RoomB1 = Room(5), RoomB2 = Room(6), BoxB = Room(7),
                RoomC0 = Room(8), RoomC1 = Room(9), RoomC2 = Room(10), BoxC = Room(11),
                RoomD0 = Room(12), RoomD1 = Room(13), RoomD2 = Room(14), BoxD = Room(15),
                Falls4 = new Vector4(MathHelper.Clamp(WeatherState.RainStreakBend, 0f, 8f), _nearLamps, _seenNow ? 1f : 0f, _driftStep),
                LampAt0 = LampAt(0, camera), LampHue0 = LampHue(0), LampAim0 = LampAim(0),
                LampAt1 = LampAt(1, camera), LampHue1 = LampHue(1), LampAim1 = LampAim(1),
                LampAt2 = LampAt(2, camera), LampHue2 = LampHue(2), LampAim2 = LampAim(2),
                LampAt3 = LampAt(3, camera), LampHue3 = LampHue(3), LampAim3 = LampAim(3),
                LampAt4 = LampAt(4, camera), LampHue4 = LampHue(4), LampAim4 = LampAim(4),
                LampAt5 = LampAt(5, camera), LampHue5 = LampHue(5), LampAim5 = LampAim(5),
                LampAt6 = LampAt(6, camera), LampHue6 = LampHue(6), LampAim6 = LampAim(6),
                LampAt7 = LampAt(7, camera), LampHue7 = LampHue(7), LampAim7 = LampAim(7),
                Airy = new Vector4(MathHelper.Clamp(WeatherState.AirHorizon, 1f, 20f), MathHelper.Clamp(WeatherState.AirMistHeight, 50f, 10000f), MathHelper.Clamp(WeatherState.BaseFollow, 0f, 1f), MathHelper.Clamp(WeatherState.Shape4Kind, 0, 3)),
                SunHere = SunHereNow(),
                TuneG = new Vector4(MathHelper.Clamp(WeatherState.AirBright, 0f, 50f), MathHelper.Clamp(WeatherState.AirMist, 0f, 40f), StepGrows(), WorldRatio(lowRadius)),
                TuneD = new Vector4(MathHelper.Clamp(WeatherState.CloudSharp, 1f, 16f), 0f, 0f, 1f),
                TuneH = ShapeStrengths(),
                TuneE = new Vector4(MathHelper.Clamp(WeatherState.CloudGroundShadow, 0f, 1f), MathHelper.Clamp(WeatherState.CloudRays, 0f, 12f), MathHelper.Clamp(WeatherState.CloudHaze, 0f, 8f), MathHelper.Clamp(WeatherState.CloudSunset, 0f, 8f)),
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
                    GpuTime.Open(context);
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
                    context.PixelShader.SetShaderResource(9, _liftView);
                    context.PixelShader.SetShaderResource(1, depth);
                    context.PixelShader.SetShaderResource(2, _puffView);
                    context.PixelShader.SetShaderResource(10, _blueView);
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

                    GpuTime.Close(context, "cloud shadow for the game's own sunlight");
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
                int had = _version;
                bool read = WeatherMap.Read(Latest, ref _version, out Vector3D centre, out float groundRadius, out float topRadius, out Vector3 sun);
                if (read)
                    SlideMap(_version != had);
                if (!read)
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

                // The shaders too, the first time after their text has changed: built off to the side, all
                // at once, and nothing is drawn until they are ready. (Built here, in turn, on the game's
                // drawing thread, they held the whole game still for most of a minute at every load.)
                // Once built they are kept on disc (ShaderBin), and this is over in a moment.
                if (_shadersMaking == null)
                {
                    var wanted = new System.Collections.Generic.List<string[]>();
                    Shaders(wanted);
                    _shadersMaking = Task.Run(() => ShaderBin.CompileEach(wanted));       // (each on a thread with a deep stack: see there)
                }

                if (!_shadersMaking.IsCompleted)
                {
                    Status = "Clouds: building the shaders (only after they have changed).";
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
                float cloudRadius = topRadius + MathHelper.Clamp(WeatherState.SkyHeight, 50f, 30000f);

                // One round of the drift takes about 25 seconds at the usual time speed, and goes with it.
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                double passed = _lastTicks == 0 ? 0.0 : (now - _lastTicks) / (double)System.Diagnostics.Stopwatch.Frequency;
                _lastTicks = now;
                NoteFalls((float)Math.Min(passed, 0.1));
                _driftStep = (float)(Math.Min(passed, 0.1) * MathHelper.Clamp(WeatherState.SpeedNow, 0f, 600f) / 120.0 / 25.0);
                _drift = (_drift + _driftStep) % 64.0;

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

                NoteSunTint(centre - camera, topRadius, sun);
                NoteEyes(centre - camera, topRadius, sun, view);
                Constants data = Basics(centre, camera, groundRadius, topRadius, sun, view, projection);
                data.TuneD = new Vector4(data.TuneD.X, _frame, _keptGood ? 1f : 0f, 1f / frames);
                data.Shift = new Vector4(nudgeX, nudgeY, 1f / smallWide, 1f / smallTall);
                data.WasRight = new Vector4(_wasRight, 0f);
                data.WasUp = new Vector4(_wasUp, 0f);
                data.WasBack = new Vector4(_wasBack, 0f);
                data.WasAt = new Vector4((Vector3)moved, 0f);
                data.TuneF.Z = stirred;
                data.TuneF.W = shaded ? 1f : 0f;
                data.Rooms.W = cloud && !WeatherState.KeepAirOff ? 1f : 0f;
                data.Trust = new Vector4(WeatherState.KeepCloudOff ? 1f : 0f, WeatherState.KeepSolidOff ? 1f : 0f, 0f, WeatherState.KeepByMotion ? 1f : 0f);
                data.Trust2 = new Vector4(WeatherState.KeepCutOnly ? 1f : 0f, 0f, 0f, 0f);         // the air is built up over frames in the keeping, and taken from there

                ShaderResourceView maps = ShadowMaps;
                Buffer mapSettings = ShadowSettings;
                bool mapped = maps != null && mapSettings != null && !maps.IsDisposed && !mapSettings.IsDisposed;
                data.TuneC.W = mapped ? 1f : 0f;

                GpuTime.NewFrame(device);
                GpuTime.Open(_context);
                _context.UpdateSubresource(ref data, _constants);
                if (_mapStale)
                {
                    _context.UpdateSubresource(Cells, _map, 0, WeatherMap.FineW * 4);
                    _context.GenerateMips(_mapView);
                    UploadLift(_context);
                    _mapStale = false;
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
                    _context.OutputMerger.SetRenderTargets((DepthStencilView)null, _nowTarget, _farTarget, _airTarget, _behindTarget, _upToTarget, _flashTarget);
                    _context.Rasterizer.SetViewport(0, 0, smallWide, smallTall);
                    _context.PixelShader.Set(_walk);
                    _context.PixelShader.SetShaderResource(0, _mapView);
                    _context.PixelShader.SetShaderResource(9, _liftView);
                    _context.PixelShader.SetShaderResource(1, depth);
                    _context.PixelShader.SetShaderResource(2, _puffView);
                    _context.PixelShader.SetShaderResource(10, _blueView);
                    if (mapped)
                    {
                        _context.PixelShader.SetConstantBuffer(4, mapSettings);
                        _context.PixelShader.SetShaderResource(8, maps);
                    }

                    _context.Draw(3, 0);
                    _context.PixelShader.SetShaderResource(8, null);
                    _context.PixelShader.SetConstantBuffer(4, null);
                    GpuTime.Close(_context, "the walk: cloud, rain and air, on the small picture");

                    // 2. Laid into the kept picture.
                    _context.OutputMerger.SetRenderTargets((DepthStencilView)null, KeptTarget[into], KeptFarTarget[into], KeptUpTarget[into], KeptAirTarget[into], KeptBehindTarget[into]);
                    _context.Rasterizer.SetViewport(0, 0, width, height);
                    _context.PixelShader.Set(_keep);
                    _context.PixelShader.SetShaderResource(16, KeptFarView[_keptNow]);
                    _context.PixelShader.SetShaderResource(17, _upToView);
                    _context.PixelShader.SetShaderResource(18, KeptUpView[_keptNow]);
                    _context.PixelShader.SetShaderResource(19, KeptAirView[_keptNow]);
                    _context.PixelShader.SetShaderResource(20, KeptBehindView[_keptNow]);
                    _context.PixelShader.SetShaderResource(6, _airView);
                    _context.PixelShader.SetShaderResource(11, _behindView);
                    _context.PixelShader.SetShaderResource(1, depth);
                    _context.PixelShader.SetShaderResource(3, _nowView);
                    _context.PixelShader.SetShaderResource(0, _mapView);       // (the wind, for where the cloud was a frame ago)
                    _context.PixelShader.SetShaderResource(9, _liftView);
                    _context.PixelShader.SetShaderResource(4, _farView);
                    _context.PixelShader.SetShaderResource(5, KeptView[_keptNow]);
                    _context.Draw(3, 0);
                    _context.PixelShader.SetShaderResource(16, null);
                    _context.PixelShader.SetShaderResource(17, null);
                    _context.PixelShader.SetShaderResource(18, null);
                    _context.PixelShader.SetShaderResource(19, null);
                    _context.PixelShader.SetShaderResource(20, null);
                    GpuTime.Close(_context, "keeping: building the picture and the air up over frames, at full size");
                }

                // 3. Over the world.
                // A copy of the picture as the game left it, for falling drops to bend (only while there are any).
                _seenAhead = false;
                if (_falls.W > 0.001f && WeatherState.RainStreakBend > 0.001f && !_seenFailed)
                {
                    try
                    {
                        using (Texture2D world = target.ResourceAs<Texture2D>())
                        {
                            Texture2DDescription d = world.Description;
                            if (_seenTexture == null || _seenWide != d.Width || _seenTall != d.Height || _seenFormat != d.Format)
                            {
                                _seenView?.Dispose();
                                _seenTexture?.Dispose();
                                _seenTexture = new Texture2D(device, new Texture2DDescription
                                {
                                    Width = d.Width, Height = d.Height, MipLevels = 1, ArraySize = 1, Format = d.Format,
                                    SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                                });
                                _seenView = new ShaderResourceView(device, _seenTexture);
                                _seenWide = d.Width;
                                _seenTall = d.Height;
                                _seenFormat = d.Format;
                            }

                            if (d.SampleDescription.Count == 1)
                            {
                                _context.CopyResource(world, _seenTexture);
                                _seenAhead = true;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _seenFailed = true;
                        Plugin.Log("Falling rain: the picture behind could not be copied (" + ex.Message + "); drops will brighten what is behind them but not bend it.");
                    }
                }

                // How hard it is raining round the camera, for the drops seen falling (PSRainMap).
                if (_rainMapShader != null)
                {
                    if (_rainMap == null)
                        Target(device, 384, 384, Format.R16_Float, out _rainMap, out _rainMapTarget, out _rainMapView);
                    _context.OutputMerger.SetBlendState(null);
                    _context.OutputMerger.SetRenderTargets(_rainMapTarget);
                    _context.Rasterizer.SetViewport(0, 0, 384, 384);
                    _context.PixelShader.Set(_rainMapShader);
                    _context.PixelShader.SetShaderResource(0, _mapView);
                    _context.PixelShader.SetShaderResource(9, _liftView);
                    _context.PixelShader.SetShaderResource(2, _puffView);
                    _context.PixelShader.SetShaderResource(10, _blueView);
                    _context.Draw(3, 0);
                    _context.OutputMerger.SetRenderTargets((RenderTargetView)null);

                    // And the most rain near each place of it, for the squares of the raindrop field (PSRainMost).
                    if (_rainMostShader != null)
                    {
                        if (_rainMost == null)
                            Target(device, 48, 48, Format.R16_Float, out _rainMost, out _rainMostTarget, out _rainMostView);
                        _context.OutputMerger.SetRenderTargets(_rainMostTarget);
                        _context.Rasterizer.SetViewport(0, 0, 48, 48);
                        _context.PixelShader.Set(_rainMostShader);
                        _context.PixelShader.SetShaderResource(15, _rainMapView);
                        _context.Draw(3, 0);
                        _context.PixelShader.SetShaderResource(15, null);
                        _context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                    }
                }

                GpuTime.Close(_context, "copy of the scene for drops to bend, and the map of rain round the camera");
                _seenNow = _seenAhead;
                _context.OutputMerger.SetRenderTargets(target);
                _context.OutputMerger.SetBlendState(_blend);
                _context.Rasterizer.SetViewport(0, 0, width, height);
                _context.PixelShader.Set(_draw);
                _context.PixelShader.SetShaderResource(0, _mapView);
                    _context.PixelShader.SetShaderResource(9, _liftView);
                _context.PixelShader.SetShaderResource(1, depth);
                _context.PixelShader.SetShaderResource(5, KeptView[into]);
                _context.PixelShader.SetShaderResource(6, _airView);
                _context.PixelShader.SetShaderResource(11, _behindView);
                _context.PixelShader.SetShaderResource(17, _upToView);
                _context.PixelShader.SetShaderResource(4, _farView);
                _context.PixelShader.SetShaderResource(12, ShelterFeed.RoomView);
                _context.PixelShader.SetShaderResource(13, _seenAhead ? _seenView : null);
                _context.PixelShader.SetShaderResource(15, _rainMapView);
                _context.PixelShader.SetShaderResource(22, _rainMostView);
                _context.PixelShader.SetShaderResource(16, KeptFarView[into]);
                _context.PixelShader.SetShaderResource(18, KeptUpView[into]);
                _context.PixelShader.SetShaderResource(19, KeptAirView[into]);
                _context.PixelShader.SetShaderResource(20, KeptBehindView[into]);
                _context.PixelShader.SetShaderResource(21, _flashView);
                _context.Draw(3, 0);
                _context.PixelShader.SetShaderResource(16, null);
                _context.PixelShader.SetShaderResource(18, null);
                _context.PixelShader.SetShaderResource(19, null);
                _context.PixelShader.SetShaderResource(20, null);
                _context.PixelShader.SetShaderResource(21, null);
                _context.PixelShader.SetShaderResource(22, null);
                _context.PixelShader.SetShaderResource(15, null);
                _context.PixelShader.SetShaderResource(12, null);
                _context.PixelShader.SetShaderResource(13, null);

                // Nothing of ours left bound: these are drawn into again next frame.
                _context.PixelShader.SetShaderResource(6, null);
                _context.PixelShader.SetShaderResource(11, null);
                _context.PixelShader.SetShaderResource(17, null);
                _context.PixelShader.SetShaderResource(3, null);
                _context.PixelShader.SetShaderResource(4, null);
                _context.PixelShader.SetShaderResource(5, null);

                GpuTime.Close(_context, "putting it over the world, with the falling drops and bolts, at full size");

                // A copy of the finished picture, sky and cloud and all, for glossy surfaces to mirror next frame: the game's
                // lighting looks up in it whatever lies the way a surface mirrors (see ShaderOverride, WS_AmbientSpecular).
                // It is the picture already drawn, at its full size, so a puddle shows the clouds as sharply as the sky does.
                _shownReady = false;
                if (WeatherState.SkyLight > 0.00001f && WeatherState.SkyMirror > 0.001f && !_shownFailed)
                {
                    try
                    {
                        using (Texture2D world = target.ResourceAs<Texture2D>())
                        {
                            Texture2DDescription d = world.Description;
                            if (_shownTexture == null || _shownWide != d.Width || _shownTall != d.Height || _shownFormat != d.Format)
                            {
                                _shownView?.Dispose();
                                _shownTexture?.Dispose();
                                _shownTexture = new Texture2D(device, new Texture2DDescription
                                {
                                    Width = d.Width, Height = d.Height, MipLevels = 1, ArraySize = 1, Format = d.Format,
                                    SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                                });
                                _shownView = new ShaderResourceView(device, _shownTexture);
                                _shownWide = d.Width;
                                _shownTall = d.Height;
                                _shownFormat = d.Format;
                            }

                            if (d.SampleDescription.Count == 1)
                            {
                                _context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                                _context.CopyResource(world, _shownTexture);
                                _shownReady = true;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _shownFailed = true;
                        Plugin.Log("Sky reflections: the finished picture could not be copied (" + ex.Message + "); surfaces will mirror the coarse picture of the sky only.");
                    }
                }

                GpuTime.Close(_context, "copy of the finished picture for reflections");

                // The rain where the camera is, as drawn: last frame's answer is read, and this frame's asked for.
                if (_hereShader != null)
                {
                    if (_here == null)
                    {
                        Target(device, 1, 1, Format.R32G32B32A32_Float, out _here, out _hereTarget, out _hereView);
                        _hereCopy = new Texture2D(device, new Texture2DDescription
                        {
                            Width = 1, Height = 1, ArraySize = 1, MipLevels = 1, Format = Format.R32G32B32A32_Float,
                            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read,
                        });
                    }

                    if (_hereAsked)
                    {
                        try
                        {
                            DataBox box = device.ImmediateContext.MapSubresource(_hereCopy, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);       // (waited for: it was asked for a frame ago, so it is there; asked for without waiting, some drivers refuse every time)
                            // (When the answer is not ready the card hands back nothing at all, with no error: nothing is read then.
                            // It was read regardless, which threw, and that stopped the clouds being drawn at all.)
                            float got = float.NaN, around = 0f;
                            if (box.DataPointer != IntPtr.Zero)
                            {
                                got = BitConverter.ToSingle(BitConverter.GetBytes(System.Runtime.InteropServices.Marshal.ReadInt32(box.DataPointer)), 0);
                                around = BitConverter.ToSingle(BitConverter.GetBytes(System.Runtime.InteropServices.Marshal.ReadInt32(box.DataPointer, 4)), 0);
                                float inCloud = BitConverter.ToSingle(BitConverter.GetBytes(System.Runtime.InteropServices.Marshal.ReadInt32(box.DataPointer, 8)), 0);
                                _hereCloud = float.IsNaN(inCloud) || float.IsInfinity(inCloud) ? 0f : MathHelper.Clamp(inCloud, 0f, 1f);
                                device.ImmediateContext.UnmapSubresource(_hereCopy, 0);
                            }

                            if (!float.IsNaN(got) && !float.IsInfinity(got))
                            {
                                _hereRain = Math.Max(got, 0f);
                                _hereAround = float.IsNaN(around) || float.IsInfinity(around) ? 0f : Math.Max(around, 0f);
                                _hereAt = _hereAskedAt;
                                _hereTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                            }
                        }
                        catch (Exception)
                        {
                            // (Not ready yet: the last answer stands.)
                        }
                    }

                    _context.OutputMerger.SetBlendState(null);
                    _context.OutputMerger.SetRenderTargets(_hereTarget);
                    _context.Rasterizer.SetViewport(0, 0, 1, 1);
                    _context.PixelShader.Set(_hereShader);
                    _context.PixelShader.SetShaderResource(15, _rainMapView);
                    _context.Draw(3, 0);
                    _context.PixelShader.SetShaderResource(15, null);
                    _context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                    _context.CopyResource(_here, _hereCopy);
                    _hereAsked = true;
                    _hereAskedAt = camera;
                }

                GpuTime.Close(_context, "rain and cloud at the camera, read back");

                // The light of the sky, all round, for the game to light surfaces with next frame: every fourth frame is plenty.
                if (WeatherState.SkyLight > 0.00001f && WeatherState.OwnAir && (++_probeTurn % 4 == 0 || WeatherSurfaces.Lightning.Active) && !(_skyLightReady && Math.Abs(WeatherState.SkyLightTest - 1f) < 0.5f))
                {
                    if (_probe == null)
                    {
                        Target(device, 128, 64, Format.R16G16B16A16_Float, out _probe, out _probeTarget, out _probeView);
                        Target(device, 8, 7, Format.R32G32B32A32_Float, out _skyLight, out _skyLightTarget, out _skyLightView);
                    }

                    // (Without the game's shadow maps, which only cover what is in front of the camera.)
                    //
                    // The sky is looked at from the ground under the camera, not from the camera: it
                    // is the ground and what stands on it that this light is for. (From the camera,
                    // flying high in clear air over country deep in haze or already in the planet's
                    // shadow, the ground below was lit as if it stood up there in the open.)
                    Constants around = data;
                    around.TuneC = new Vector4(data.TuneC.X, data.TuneC.Y, data.TuneC.Z, 0f);
                    Vector3D out3 = camera - centre;
                    double high = out3.Length();
                    Vector3D origin = camera;
                    if (high > 1.0)
                    {
                        var way = (Vector3)(out3 / high);
                        float u = (float)(Math.Atan2(way.Z, way.X) / (Math.PI * 2.0) + 0.5), v = (float)(0.5 - Math.Asin(MathHelper.Clamp(way.Y, -1f, 1f)) / Math.PI);
                        // (Only brought down when the camera is well up in the air, and then to a kilometre and a half over the
                        // ground, not onto it. It used to be put on the ground as the weather model has it, whenever the camera was
                        // above that: but the model's ground is the country smoothed over some kilometres, and standing on a hill or
                        // a mountainside the camera is hundreds of metres above it. The sky was then being looked at from down inside
                        // the hill, where the model has every ridge round about standing between it and a low sun: at dusk the air
                        // it saw was all in shadow, and the ground got no light from a sky that was still plainly bright.)
                        double ground = _rainLow + LiftEased(u, v, 4).X * WeatherMap.GroundLift + 1500.0;
                        if (high > ground)
                            origin = centre + (Vector3D)way * ground;
                    }

                    around.Planet = new Vector4((Vector3)(centre - origin), data.Planet.W);
                    around.Falls4 = new Vector4((Vector3)(origin - camera), 0f);
                    // (How much light lightning throws on the ground and everything on it is its own setting: the flashes are
                    // handed to this working-out, and to this one only, that much brighter or dimmer.)
                    float onWorld = MathHelper.Clamp(WeatherState.LightningGround, 0f, 20f);
                    around.FlashAt0.W *= onWorld;
                    around.FlashAt1.W *= onWorld;
                    _context.UpdateSubresource(ref around, _constants);
                    _context.OutputMerger.SetBlendState(null);
                    _context.PixelShader.SetShaderResource(0, _mapView);
                    _context.PixelShader.SetShaderResource(9, _liftView);
                    _context.PixelShader.SetShaderResource(2, _puffView);
                    _context.PixelShader.SetShaderResource(10, _blueView);
                    _context.OutputMerger.SetRenderTargets(_probeTarget);
                    _context.Rasterizer.SetViewport(0, 0, 128, 64);
                    _context.PixelShader.Set(_probeShader);
                    _context.Draw(3, 0);
                    _context.OutputMerger.SetRenderTargets(_skyLightTarget);
                    _context.Rasterizer.SetViewport(0, 0, 8, 7);
                    _context.PixelShader.Set(_gatherShader);
                    _context.PixelShader.SetShaderResource(14, _probeView);
                    _context.Draw(3, 0);
                    _context.PixelShader.SetShaderResource(14, null);
                    _context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                    _skyLightReady = true;
                    SkyLightMade++;
                }

                GpuTime.Close(_context, "the sky's light for the world (most frames none: it is worked out one frame in four)");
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
                    + smallWide + " by " + smallTall + ", shown at " + width + " by " + height + ".\nShadow on the ground: " + ShadowStatus + ".\nBrightness: " + WeatherState.SunStatus;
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
        /// <summary>The made-up storm of the storm views: how far across it is (metres, to where it has thinned to about a third) and how hard it rains at its middle (0 to 1).</summary>
        public static float TestStormWide = 5000f, TestStormRain = 0.9f, TestStormLift = 0.9f, TestDrift = 0.3f, TestNight = 0f, TestRain = 0f, TestRoof = 0f, TestProbe = 0f;
        private static string TestProbeSaid = "";
        private static Constants _testData;

        // How many lives a convection cell has in one round of the drifting (3000 seconds of the
        // planet's time), from how long one life is. The drifting starts again after 64 rounds, so
        // it is made a whole number of lives in 64 rounds, and the step along the noise from one
        // life to the next a whole number of widths of the noise in that many: then nothing jumps
        // when the drifting starts again.
        // ---- the rain at a place, worked out here as the shader works it out -----------------------------------------
        //
        // The surface effects near the camera (drops, wetting, the rain itself) go by how hard it
        // is raining where the camera is. That is the same rain as is drawn falling from the cloud:
        // the same cloud map, the same towers and the point each has got to in its life, the same
        // cores and gaps under them, the same slant on the wind. So it is the same sum, done here
        // for the one place. (Rains and the rain part of AirWalk, in the shader above: keep alike.)

        private static Vector3D _rainCentre;
        private static float _rainLow;
        private static bool _rainKnown;

        private static float Sat(float v) { return v < 0f ? 0f : v > 1f ? 1f : v; }
        private static float Frac(float v) { return v - (float)Math.Floor(v); }
        private static float Smooth(float a, float b, float v) { float t = Sat((v - a) / (b - a)); return t * t * (3f - 2f * t); }
        private static float TurnsOf(float first, float second, float turn, float middle)
        {
            return Sat(middle + ((first - middle) * turn + (second - middle) * (1f - turn)) / (float)Math.Sqrt(turn * turn + (1f - turn) * (1f - turn)));
        }

        // The block of noise at a place in it (it repeats), between its eight nearest values.
        private static Vector4 PuffAt(byte[] puff, Vector3 p)
        {
            int side = PuffSide;
            float x = Frac(p.X) * side - 0.5f, y = Frac(p.Y) * side - 0.5f, z = Frac(p.Z) * side - 0.5f;
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y), z0 = (int)Math.Floor(z);
            float fx = x - x0, fy = y - y0, fz = z - z0;
            var sum = Vector4.Zero;
            for (int k = 0; k < 8; k++)
            {
                int xi = ((x0 + (k & 1)) % side + side) % side, yi = ((y0 + ((k >> 1) & 1)) % side + side) % side, zi = ((z0 + (k >> 2)) % side + side) % side;
                float w = ((k & 1) != 0 ? fx : 1f - fx) * ((k & 2) != 0 ? fy : 1f - fy) * ((k & 4) != 0 ? fz : 1f - fz);
                int o = (xi + (yi + zi * side) * side) * 4;
                sum += new Vector4(puff[o], puff[o + 1], puff[o + 2], puff[o + 3]) * (w / 255f);
            }

            return sum;
        }

        // The weather map (cloud, rain, wind east, wind north) at a place on it, between its four nearest cells.
        private static Vector4 MapAt(float u, float v, int plane)
        {
            int wide = WeatherMap.FineW, tall = WeatherMap.FineH, start = plane * wide * tall * 4;
            float x = u * wide - 0.5f, y = MathHelper.Clamp(v * tall - 0.5f, 0f, tall - 1.001f);
            int x0 = (int)Math.Floor(x), y0 = (int)y;
            float fx = x - x0, fy = y - y0;
            var sum = Vector4.Zero;
            for (int k = 0; k < 4; k++)
            {
                int xi = ((x0 + (k & 1)) % wide + wide) % wide, yi = y0 + (k >> 1);
                float w = ((k & 1) != 0 ? fx : 1f - fx) * ((k & 2) != 0 ? fy : 1f - fy);
                int o = start + (xi + yi * wide) * 4;
                sum += new Vector4(Cells[o], Cells[o + 1], Cells[o + 2], Cells[o + 3]) * (w / 255f);
            }

            return sum;
        }

        // The second map (ground height, dry rise, rising, climbing) as the shader reads it for
        // the rising: taken over blocks of four cells by four, and eased from one block to the next.
        private static Vector4 LiftEased(float u, float v, int block = 4)
        {
            int wide = WeatherMap.FineW, tall = WeatherMap.FineH, start = wide * tall * 4;
            float x = u * (wide / block) - 0.5f, y = v * (tall / block) - 0.5f;
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            float fx = x - x0, fy = y - y0;
            fx = fx * fx * (3f - 2f * fx);
            fy = fy * fy * (3f - 2f * fy);
            var sum = Vector4.Zero;
            for (int k = 0; k < 4; k++)
            {
                int bx = ((x0 + (k & 1)) % (wide / block) + wide / block) % (wide / block), by = Math.Min(Math.Max(y0 + (k >> 1), 0), tall / block - 1);
                var total = Vector4.Zero;
                for (int j = 0; j < block; j++)
                {
                    for (int i = 0; i < block; i++)
                    {
                        int o = start + (bx * block + i + (by * block + j) * wide) * 4;
                        total += new Vector4(Cells[o], Cells[o + 1], Cells[o + 2], Cells[o + 3]);
                    }
                }

                sum += total * (((k & 1) != 0 ? fx : 1f - fx) * ((k & 2) != 0 ? fy : 1f - fy) / (block * block * 255f));
            }

            return sum;
        }

        // (What RainsHere found where it was last asked: how hard the air is rising there, and how far up a tower stands, 0 to 1 of the way to the top of the weather.)
        private static float _askedRising, _askedLevel;

        /// <summary>
        /// How much lightning a place can make, 0 to 1, with where the ground is under it and a place in the cloud over it.
        /// Lightning comes of air rising hard through a deep cloud: so it goes by how hard the weather model has the air
        /// rising there and by how near the top of the weather the tower stands that the rising makes (the same two things
        /// that give a cloud its anvil), and there has to be rain falling out of it. A shower from a low heap makes none.
        /// </summary>
        public static float ThunderAt(Vector3D place, out Vector3D ground, out Vector3D cloud)
        {
            ground = cloud = place;
            try
            {
                Task<byte[]> making = _puffMaking;
                if (!_rainKnown || making == null || making.Status != TaskStatus.RanToCompletion)
                    return 0f;

                Vector3D rel = place - _rainCentre;
                double r = rel.Length();
                if (r < 1.0)
                    return 0f;

                var way = (Vector3)(rel / r);
                float u = (float)(Math.Atan2(way.Z, way.X) / (Math.PI * 2.0) + 0.5), v = (float)(0.5 - Math.Asin(MathHelper.Clamp(way.Y, -1f, 1f)) / Math.PI);
                float planetW = _rainLow + MathHelper.Clamp(WeatherState.SkyHeight, 50f, 30000f), depth = MathHelper.Clamp(WeatherState.SkyDepth, 300f, 12000f);
                ground = _rainCentre + (Vector3D)way * (_rainLow + LiftEased(u, v, 4).X * WeatherMap.GroundLift);
                cloud = _rainCentre + (Vector3D)way * (planetW + depth * 0.4f);

                float rate = RainsHere(making.Result, way * planetW, planetW, (float)_drift);
                // (How readily: WeatherState.LightningReach. At 1 a tower has to stand seven tenths of the way to the top of the
                // weather before it makes any, and the air be rising a quarter as hard as it ever does. Higher, and both of those
                // come down in proportion, so lower and gentler convection counts and what already counted counts for more: at 2
                // a tower four tenths of the way up will do. Lower, and only the very tallest and hardest-rising are left.)
                float readily = MathHelper.Clamp(WeatherState.LightningReach, 0.25f, 8f);
                if (rate <= 0.05f / readily)
                    return 0f;
                return Sat((_askedLevel - Math.Max(1f - 0.3f * readily, 0f)) / 0.3f) * Sat((_askedRising - 0.25f / readily) / 0.75f);
            }
            catch
            {
                return 0f;
            }
        }

        private static float RainsHere(byte[] puff, Vector3 at, float planetW, float drift)
        {
            Vector3 way = Vector3.Normalize(at);
            float u = (float)(Math.Atan2(way.Z, way.X) / (Math.PI * 2.0) + 0.5), v = (float)(0.5 - Math.Asin(MathHelper.Clamp(way.Y, -1f, 1f)) / Math.PI);
            Vector4 cell = MapAt(u, v, 0);
            float cover = MathHelper.Clamp(WeatherState.CloudCover, 0.1f, 10f);
            Vector4 lifted = LiftEased(u, v, 4);
            float rising = lifted.Z * WeatherMap.UpdraftSpan * MathHelper.Clamp(WeatherState.CloudRise, 0f, 8f);
            _askedRising = rising;
            _askedLevel = 0f;
            float depth = MathHelper.Clamp(WeatherState.SkyDepth, 300f, 12000f), shallow = MathHelper.Clamp(WeatherState.CloudShallow, 0.05f, 1f);
            float broad = LiftEased(u, v, 16).X * WeatherMap.GroundLift * MathHelper.Clamp(WeatherState.BaseFollow, 0f, 1f);
            float raised = (broad + Math.Max(lifted.X * WeatherMap.GroundLift - broad, 0f) * Sat(lifted.W * 1.8f) + lifted.Y * WeatherMap.DryLift) / depth;
            float room = Sat((1f - raised - 0.07f - shallow) / Math.Max(0.93f - shallow, 0.05f));
            float formZ = MathHelper.Clamp(WeatherState.ConvectionSize, 200f, 20000f) * 4f, formW = MathHelper.Clamp(WeatherState.ConvectionAmount, 0.05f, 1f);
            float tallX = MathHelper.Clamp(WeatherState.CeilingNeeds, 0.2f, 4f), sharp = MathHelper.Clamp(WeatherState.PrecipSharp, 0.25f, 20f);

            Vector3 east = Vector3.Normalize(new Vector3(-way.Z, 0f, way.X) + new Vector3(1e-5f, 0f, 0f)), north = Vector3.Cross(east, way);
            Vector3 carried = (east * ((cell.Z - 0.5f) * 80f) + north * ((cell.W - 0.5f) * 80f)) * (MathHelper.Clamp(WeatherState.CloudDrift, 0f, 1f) * _rainLow / 35f);
            float one = Frac(drift), two = Frac(drift + 0.5f), turn = 1f - Math.Abs(one * 2f - 1f);
            Vector3 seatOne = Vector3.Normalize(at - carried * (one - 0.5f)) * planetW, seatTwo = Vector3.Normalize(at - carried * (two - 0.5f)) * planetW;

            float shower = 0f;
            if (rising > 0.1f && cell.X * cover > 0.02f)
            {
                // (VigourAt.)
                Vector3 spotAt = way * (planetW / (formZ * 4f)) + new Vector3(0.33f, 0.77f, 0.11f);
                Vector4 own4 = PuffAt(puff, spotAt);
                float life = 1f, part = 0.6f;
                float lives = CellLives(out float lifeStep);
                if (lives > 0f)
                {
                    float when = drift * lives + own4.W * 2f;
                    part = Frac(when);
                    own4 = PuffAt(puff, spotAt + new Vector3((float)Math.Floor(when) * lifeStep));
                    life = Smooth(0f, 0.4f, part) * (1f - Smooth(0.75f, 1f, part));
                }

                float own = own4.X, vigour = 0.18f + 2.3f * own * own * own * own * own * life;
                float evenly = Sat((formW - 0.8f) / 0.2f);
                float level = Math.Min(Sat((rising * (vigour + (1f - vigour) * evenly) - 0.15f) / tallX), room);
                _askedLevel = level;
                if (level > 0.5f)
                {
                    Vector4 one4 = PuffAt(puff, seatOne / formZ + new Vector3(0.47f, 0.21f, 0.89f)), two4 = PuffAt(puff, seatTwo / formZ + new Vector3(0.91f, 0.63f, 0.15f));
                    float lean = TurnsOf(one4.X + (one4.Y - one4.X) * 0.8f, two4.X + (two4.Y - two4.X) * 0.8f, turn, 0.55f) - (1f - formW);
                    float falling = Smooth(0.3f, 0.5f, part) * (1f - Smooth(0.92f, 1f, part));
                    shower = Sat((level - 0.5f) / 0.4f) * Sat(lean * 8f * sharp) * falling * Sat(cell.X * cover * 4f);
                }
            }

            float rate = Math.Max(cell.Y * (1f - 0.7f * Sat(rising)) * Sat((cell.X * cover - 0.88f) * 8f), shower);
            if (rate <= 0f)
                return 0f;

            float detail = MathHelper.Clamp(WeatherState.PrecipDetail, 0f, 1f);
            if (detail > 0.001f)
            {
                float cores = TurnsOf(PuffAt(puff, seatOne / 3200f + new Vector3(0.15f, 0.55f, 0.35f)).Y, PuffAt(puff, seatTwo / 3200f + new Vector3(0.75f, 0.05f, 0.65f)).Y, turn, 0.5f);
                float bands = TurnsOf(PuffAt(puff, seatOne / 800f + new Vector3(0.31f, 0.83f, 0.09f)).X, PuffAt(puff, seatTwo / 800f + new Vector3(0.59f, 0.27f, 0.71f)).X, turn, 0.5f);
                float heavy = Sat((0.65f * cores + 0.35f * bands - 0.38f) * 3.2f);
                rate = Sat(rate * (1f + (heavy * 1.8f - 1f) * detail));
            }

            float edge = Sat(rate * 4f * sharp);
            return edge * Math.Max(rate, 0.25f * edge);
        }

        /// <summary>
        /// How hard it is raining at a place in the world, 0 to 1, as drawn: what falls from the
        /// cloud the drops there set out from, less what has dried up on the way down. False if
        /// it cannot be said yet (no planet, or the noise is not made).
        /// </summary>
        public static bool RainAt(Vector3D place, out float rate)
        {
            rate = 0f;
            try
            {
                // Near the camera, the graphics card's own answer for the camera's place, if it is fresh: the very rain that is drawn.
                // (The sum below goes by the weather's map and cannot ask the cloud as it is finally drawn, so it rained in gaps the curtains leave.)
                long hereTicks = _hereTicks;
                if (hereTicks != 0 && System.Diagnostics.Stopwatch.GetTimestamp() - hereTicks < System.Diagnostics.Stopwatch.Frequency && Vector3D.DistanceSquared(place, _hereAt) < 60.0 * 60.0)
                {
                    rate = Sat(_hereRain);
                    return true;
                }

                Task<byte[]> making = _puffMaking;
                if (!_rainKnown || making == null || making.Status != TaskStatus.RanToCompletion)
                    return false;

                Vector3 rel = (Vector3)(place - _rainCentre);
                float r = rel.Length(), planetW = _rainLow + MathHelper.Clamp(WeatherState.SkyHeight, 50f, 30000f);
                if (r < 1f)
                    return false;

                // How far below the cloud base. (The base as it is over the country round about; the lift it gets over one hill is left out here.)
                Vector3 spot = rel / r;
                float u = (float)(Math.Atan2(spot.Z, spot.X) / (Math.PI * 2.0) + 0.5), v = (float)(0.5 - Math.Asin(MathHelper.Clamp(spot.Y, -1f, 1f)) / Math.PI);
                Vector4 lifted = LiftEased(u, v);
                float fallen = planetW + lifted.Y * WeatherMap.DryLift - r;
                if (fallen <= 0f)
                    return true;

                Vector4 about = MapAt(u, v, 0);
                Vector3 east = Vector3.Normalize(new Vector3(-spot.Z, 0f, spot.X) + new Vector3(1e-5f, 0f, 0f)), north = Vector3.Cross(east, spot);
                Vector3 blown = (east * ((about.Z - 0.5f) * 80f) + north * ((about.W - 0.5f) * 80f)) * Trails(fallen, planetW + lifted.Y * WeatherMap.DryLift - _rainLow);
                float dries = Sat((lifted.Y - 0.35f) / 0.65f);
                rate = RainsHere(making.Result, rel + blown, planetW, (float)_drift) * Sat(fallen / 150f) * (float)Math.Exp(-fallen * dries / 400f);

                // The gusts' sheets, as drawn (the rain part of AirWalk).
                float ripples = WeatherSurfaces.Gusts.Strength * MathHelper.Clamp(WeatherState.PrecipRipple, 0f, 3f);
                if (ripples > 0.001f && rate > 0f)
                {
                    Vector3 set = WeatherSurfaces.Gusts.Wrapped(place + (Vector3D)blown, 4096.0) - WeatherSurfaces.Gusts.DriftWrapped(4096.0);
                    float sheets = 0.6f * WeatherSurfaces.Gusts.Noise(set / 128f, 32) + 0.4f * WeatherSurfaces.Gusts.Noise(set / 32f, 128);
                    rate = Sat(rate * Math.Max(1f + ripples * 1.6f * (sheets * 2f - 1f), 0f));
                }

                // And the one scale on all the rain there is ("Amount"): as it is drawn thicker or thinner, so it is felt.
                rate = Sat(rate * MathHelper.Clamp(WeatherState.PrecipDensity, 0f, 10f));

                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// How hard it is raining on the ground under a place in the world (the place is put down
        /// onto the ground as the weather model has it there), and how warm that ground is, in
        /// degrees. False if it cannot be said yet.
        /// </summary>
        public static bool RainOnGround(Vector3D place, out float rate, out float warmth)
        {
            rate = 0f;
            warmth = 10f;
            if (!_rainKnown)
                return false;

            Vector3D rel = place - _rainCentre;
            double r = rel.Length();
            if (r < 1.0)
                return false;

            Vector3 way = (Vector3)(rel / r);
            float u = (float)(Math.Atan2(way.Z, way.X) / (Math.PI * 2.0) + 0.5), v = (float)(0.5 - Math.Asin(MathHelper.Clamp(way.Y, -1f, 1f)) / Math.PI);
            float ground = _rainLow + LiftEased(u, v, 4).X * WeatherMap.GroundLift;
            warmth = WeatherMap.WarmthAt(way);
            return RainAt(_rainCentre + (Vector3D)way * ground, out rate);
        }

        // ---- rain seen falling close to the camera ---------------------------------------------------------------
        private static Texture2D _seenTexture;
        private static ShaderResourceView _seenView;
        private static int _seenWide, _seenTall;
        private static Format _seenFormat;
        private static bool _seenAhead, _seenFailed, _seenNow;
        private static Texture2D _shownTexture;
        private static ShaderResourceView _shownView;
        private static int _shownWide, _shownTall;
        private static Format _shownFormat;
        private static volatile bool _shownReady;
        private static bool _shownFailed;

        /// <summary>Last frame's finished picture, for glossy surfaces to mirror. Null when there is none.</summary>
        public static ShaderResourceView SkyShown => _shownReady && SkyLight != null ? _shownView : null;
        private static readonly Lights.Lamp[] NearLamps = new Lights.Lamp[Lights.Max];
        private static int _nearLamps;
        private static Vector4 _falls, _falls2, _rainWay, _fallsSide = new Vector4(1f, 0f, 0f, 0f), _fallsNorth = new Vector4(0f, 0f, 1f, 0f), _fallsUp = new Vector4(0f, 1f, 0f, 0f), _fallsAt;
        private static Vector3D _walked, _fallsCamera;
        private static Vector2 _lean;
        private static bool _fallsHad;

        private static Vector4 LampAt(int n, Vector3D camera)
        {
            return n < _nearLamps ? new Vector4((Vector3)(NearLamps[n].Place - camera), NearLamps[n].Range) : Vector4.Zero;
        }

        private static Vector4 LampHue(int n)
        {
            return n < _nearLamps ? new Vector4(NearLamps[n].Color, NearLamps[n].Cone) : Vector4.Zero;
        }

        private static Vector4 LampAim(int n)
        {
            return n < _nearLamps ? new Vector4(NearLamps[n].Aim, 0f) : Vector4.Zero;
        }

        private static Vector4 Room(int n)
        {
            float[] d = ShelterFeed.RoomData;
            return new Vector4(d[n * 4], d[n * 4 + 1], d[n * 4 + 2], d[n * 4 + 3]);
        }
        private static double _fallen;
        private static float _fallsShown;
        private static bool _fallsFollow;

        /// <summary>For the status page: what the drops seen falling are going by.</summary>
        public static string FallsStatus = "Falling drops: not worked out yet.";

        /// <summary>Once a frame: which way and how fast the rain is going past the camera, how hard it is raining here, and how far the drops have got.</summary>
        private static void NoteFalls(float seconds)
        {
            try
            {
                // How many: on auto, by how hard it is raining here (the heaviest rain is two drops to a
                // place); by hand, as set, whatever the weather is doing. Being indoors does not turn
                // it off: each drop is left out by itself if a grid's blocks stand in the rain's way
                // (RainStopped), so from inside, the rain is still seen falling outside. Only where
                // there is no map of the grid to go by is it turned off indoors.
                bool blind = WeatherState.IndoorsHere && (ShelterFeed.RoomView == null || ShelterFeed.RoomCount == 0);
                float want = blind ? 0f
                    : WeatherState.Type == WeatherState.TypeRain ? MathHelper.Clamp(WeatherState.StormHere, 0f, 1f) * MathHelper.Clamp(WeatherState.RainStreaks, 0f, 12f) : 0f;
                WeatherState.RainStreaksNow = want;

                // On auto, how many drops there are goes by the rain where each drop is, not where the camera is (the card's
                // map of the rain round the camera, PSRainMap): two to a place in the heaviest rain, as before. So what is
                // handed over is that scale, for as long as it is raining anywhere on the map; the card does the rest.
                // (Until the card has answered, by the rain at the camera, as it used to be.)
                bool follows = !blind;     // (always by the rain where each drop is: there used to be a setting for as many everywhere whatever the weather, which was only ever in the way)
                float scale = want;
                if (follows)
                {
                    bool asked = _hereTicks != 0 && System.Diagnostics.Stopwatch.GetTimestamp() - _hereTicks < System.Diagnostics.Stopwatch.Frequency;
                    // (Whether the card's answer has been read back only decides whether the drops are drawn at all. The drops go by
                    // the map on the card whether or not anything has been read back from it: they used to fall back to the rain at
                    // the camera whenever the answer was late or could not be read, which on some machines is always, and then they
                    // were all round the camera as before, curtain or no curtain.)
                    bool any = asked ? _hereAround > 0.002f : true;
                    scale = WeatherState.Type == WeatherState.TypeRain && any ? MathHelper.Clamp(WeatherState.RainStreaks, 0f, 12f) : 0f;      // (the setting is the scale: so many drops to a place where the rain is at its heaviest)
                }

                WeatherState.RainStreaksAround = scale;
                _nearLamps = scale > 0f ? Math.Min(Lights.Copy(NearLamps), 8) : 0;
                _fallsShown += (scale - _fallsShown) * Math.Min(1f, seconds * 3f);
                if (_fallsShown < 0.003f && scale <= 0f)
                    _fallsShown = 0f;
                _fallsFollow = follows;
                FallsStatus = blind ? "Falling drops: off (indoors, with no map of the grid to go by)."
                    : follows ? "Falling drops: each goes by the rain where it is. Rain at the camera " + _hereRain.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
                        + ", the most within reach " + _hereAround.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " (each is the rain times Amount)."
                    : "Falling drops: by the rain at the camera only (the graphics card has not answered with its map of the rain).";

                // Where the camera has got to, in metres east, north and up, added up as it moves
                // (and kept within 960 m each way): what the rain is fixed to. Counted this way, and
                // not from the middle of the world, nothing far off is used that could swing the
                // rain about when east and north turn a little as the camera goes round the planet.
                Vector3 east = WeatherState.East, north = WeatherState.North, up = WeatherState.Up;
                Vector3D camera = ShelterFeed.CameraNow;
                Vector3 moved = _fallsHad ? (Vector3)(camera - _fallsCamera) : Vector3.Zero;
                if (moved.LengthSquared() > 500f * 500f)
                    moved = Vector3.Zero;       // carried off somewhere else altogether
                _fallsCamera = camera;
                _fallsHad = true;
                _walked += new Vector3D(Vector3.Dot(moved, east), Vector3.Dot(moved, north), Vector3.Dot(moved, up));
                _walked = new Vector3D(_walked.X - Math.Floor(_walked.X / 960.0) * 960.0, _walked.Y - Math.Floor(_walked.Y / 960.0) * 960.0, _walked.Z - Math.Floor(_walked.Z / 960.0) * 960.0);

                // The rain's own fall and the wind, with its gusts: how fast it comes down, and how far it is carried sideways for each metre of that.
                Vector3 through = WeatherState.GroundFlow;
                float down = Math.Max(-Vector3.Dot(through, up), 0.5f);
                var lean = new Vector2(Vector3.Dot(through, east) / down, Vector3.Dot(through, north) / down);
                if (lean.LengthSquared() > 9f)
                    lean *= 3f / lean.Length();
                _lean += (lean - _lean) * Math.Min(1f, seconds * 1.5f);     // (a gust leans it over a second, not at once)
                _fallen = (_fallen + down * MathHelper.Clamp(WeatherState.RainStreakSpeed, 0.05f, 4f) * seconds) % 1024.0;
                _rainWay = new Vector4(through.LengthSquared() > 0.01f ? Vector3.Normalize(through) : -up, MathHelper.Clamp(WeatherState.RainStreakLamp, 0f, 4f));

                // A drop is seen as a streak as long as it falls while the eye takes one look: about a thirtieth of a second.
                float length = MathHelper.Clamp(down * 0.033f, 0.15f, 3f) * MathHelper.Clamp(WeatherState.RainStreakLength, 0.1f, 6f);
                _falls = new Vector4(_lean.X, _lean.Y, _fallsFollow ? 1f : 0f, _fallsShown);
                _falls2 = new Vector4((float)_fallen, MathHelper.Clamp(WeatherState.SkyMirrorDull, 0f, 8f), length, MathHelper.Clamp(WeatherState.RainStreakLight, 0f, 4f));
                _fallsSide = new Vector4(east, 0f);
                _fallsNorth = new Vector4(north, 0f);
                _fallsUp = new Vector4(up, MathHelper.Clamp(WeatherState.RainStreakGrow, 0.1f, 6f));
                _fallsAt = new Vector4((Vector3)_walked, MathHelper.Clamp(WeatherState.RainStreakFar, 35f, 600f));
            }
            catch
            {
                _falls = Vector4.Zero;
            }
        }

        // How much longer a step of the walk gets for each metre further off: from the step set for
        // right by the camera to the step set for the far distance, evenly, and on at the same rate beyond.
        private static float StepGrows()
        {
            float near = MathHelper.Clamp(WeatherState.StepNear, 20f, 500f);
            float far = MathHelper.Clamp(WeatherState.StepFar, near, 5000f);
            return Math.Max((far - near) / MathHelper.Clamp(WeatherState.StepFarAt, 1000f, 200000f), 0.0005f);
        }

        private static float CellLives(out float step)
        {
            step = 0f;
            float minutes = WeatherState.CellLife;
            if (minutes < 1f)
                return 0f;

            float inAll = Math.Max(1f, (float)Math.Round(64.0 * 3000.0 / (minutes * 60.0)));
            step = Math.Max(1f, (float)Math.Round(0.23 * inAll)) / inAll;
            return inAll / 64f;
        }

        public static string Picture(byte[] cloudAndRain, string path, int place)
        {
            // The storm views are drawn larger and over more frames, to show the surface of the cloud.
            bool fine = place >= 5;
            int wide = fine ? 960 : 640, tall = fine ? 540 : 360, smallWide = wide / 2, smallTall = tall / 2, rounds = fine ? 28 : 12;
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
                        if (cloudAndRain[n * 2] > cloudAndRain[thickest * 2])
                            thickest = n;
                    }

                    // The map as the game would be given it: the model as it stands, taken up finer with structure in it.
                    WeatherMap.BuildNow(Cells);

                    // The storm views (tools\storm-check.ps1): 5 and 7 a made-up storm standing on its own, 6 the rainiest place the model has.
                    bool stormView = place >= 5;
                    int fineW = WeatherMap.FineW, fineH = WeatherMap.FineH, fineN = fineW * fineH;
                    int stormAt = fineW / 3 + (fineH * 2 / 5) * fineW;
                    if (place == 6)
                    {
                        for (int n = 0; n < fineN; n++)
                        {
                            int row = n / fineW;
                            if (row > fineH / 5 && row < fineH * 4 / 5 && Cells[n * 4 + 1] > Cells[stormAt * 4 + 1])
                                stormAt = n;
                        }
                    }

                    float stormLat = (0.5f - (stormAt / fineW + 0.5f) / fineH) * MathHelper.Pi, stormLon = ((stormAt % fineW + 0.5f) / fineW) * MathHelper.TwoPi - MathHelper.Pi;
                    var stormWay = new Vector3((float)(Math.Cos(stormLat) * Math.Cos(stormLon)), (float)Math.Sin(stormLat), (float)(Math.Cos(stormLat) * Math.Sin(stormLon)));
                    if (place == 5 || place == 7)
                    {
                        // A round patch of deep cloud 5 km across its middle with rain at the heart of it, a
                        // thin field of small cloud all round, a 15 m/s wind from the west, level ground.
                        for (int n = 0; n < fineN; n++)
                        {
                            float la = (0.5f - (n / fineW + 0.5f) / fineH) * MathHelper.Pi, lo = ((n % fineW + 0.5f) / fineW) * MathHelper.TwoPi - MathHelper.Pi;
                            var way = new Vector3((float)(Math.Cos(la) * Math.Cos(lo)), (float)Math.Sin(la), (float)(Math.Cos(la) * Math.Sin(lo)));
                            float off = (float)Math.Acos(MathHelper.Clamp(Vector3.Dot(way, stormWay), -1f, 1f)) * 60000f;
                            float cloud = Math.Max(0.1f, (float)Math.Exp(-off * off / (TestStormWide * TestStormWide)));
                            float rain = TestStormRain * (float)Math.Exp(-off * off / (TestStormWide * TestStormWide * 0.49f));
                            Cells[n * 4] = (byte)(cloud * 255f);
                            Cells[n * 4 + 1] = (byte)(rain * 255f);
                            Cells[n * 4 + 2] = (byte)((0.5f + 15f / 80f) * 255f);
                            Cells[n * 4 + 3] = 128;
                            Cells[fineN * 4 + n * 4] = 0;
                            Cells[fineN * 4 + n * 4 + 1] = 0;
                            Cells[fineN * 4 + n * 4 + 2] = (byte)(MathHelper.Clamp(TestStormLift * (float)Math.Exp(-off * off / (TestStormWide * TestStormWide * 0.7f)) / WeatherMap.UpdraftSpan, 0f, 1f) * 255f);
                            Cells[fineN * 4 + n * 4 + 3] = 0;
                        }
                    }

                    DeviceContext context = device.ImmediateContext;
                    context.UpdateSubresource(Cells, _map, 0, WeatherMap.FineW * 4);
                    context.GenerateMips(_mapView);
                    UploadLift(context);

                    // Where the camera is: over (or under) a spot on the planet, looking along its east.
                    int cell = place == 3 ? thickest : (WeatherMap.W / 3 + (WeatherMap.H * 2 / 5) * WeatherMap.W);
                    float lat = (0.5f - (cell / WeatherMap.W + 0.5f) / WeatherMap.H) * MathHelper.Pi, lon = ((cell % WeatherMap.W + 0.5f) / WeatherMap.W) * MathHelper.TwoPi - MathHelper.Pi;
                    var out_ = new Vector3((float)(Math.Cos(lat) * Math.Cos(lon)), (float)Math.Sin(lat), (float)(Math.Cos(lat) * Math.Sin(lon)));
                    Vector3 east = Vector3.Normalize(new Vector3(-out_.Z, 0f, out_.X)), north = Vector3.Cross(east, out_);
                    const float low = 60000f;
                    float baseHeight = stormView ? 1000f : 2000f, depthOfCloud = stormView ? 9000f : 3500f;
                    float height = place == 0 ? 90000f : place == 2 ? baseHeight + depthOfCloud + 1200f : 150f;
                    float pitch = MathHelper.ToRadians(place == 0 ? -90f : place == 2 ? -12f : place == 3 ? 35f : 18f);
                    Vector3 forward = Vector3.Normalize(east * (float)Math.Cos(pitch) + out_ * (float)Math.Sin(pitch));
                    if (stormView)
                    {
                        // South of the storm, looking north at it: the wind (from the west) goes across the picture, left to right.
                        Vector3 stormEast = Vector3.Normalize(new Vector3(-stormWay.Z, 0f, stormWay.X)), stormNorth = Vector3.Cross(stormEast, stormWay);
                        float round = (place == 7 ? 9000f : 13000f + (TestStormWide - 5000f) * 1.7f) / low;
                        out_ = Vector3.Normalize(stormWay * (float)Math.Cos(round) - stormNorth * (float)Math.Sin(round));
                        east = Vector3.Normalize(new Vector3(-out_.Z, 0f, out_.X));
                        north = Vector3.Cross(east, out_);
                        height = place == 7 ? 150f : baseHeight + 2500f;
                        pitch = MathHelper.ToRadians(place == 7 ? 26f : 7f);
                        forward = Vector3.Normalize(north * (float)Math.Cos(pitch) + out_ * (float)Math.Sin(pitch));
                    }

                    Vector3 right = Vector3.Normalize(Vector3.Cross(forward, place == 0 ? north : out_));
                    Vector3 up = Vector3.Cross(right, forward);
                    Vector3 sun = dusk ? Vector3.Normalize(out_ * -0.04f + east * 1f + north * 0.25f) : Vector3.Normalize(out_ * 0.75f + east * 0.5f + north * 0.45f);
                    if (stormView)
                        sun = Vector3.Normalize(out_ * 0.7f - east * 0.55f - north * 0.45f);
                    if (TestNight > 0.5f)
                        sun = Vector3.Normalize(out_ * -0.8f + east * 0.5f + north * 0.3f);     // the sun on the far side of the planet: night here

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
                                Ground = new Vector4(low - 300f, WeatherState.SkyBright, 0f, WeatherState.SkyOpacity),
                                SunGives = new Vector4(0.8f, 0.8f, 0.8f, WeatherMap.GroundLift + WeatherMap.DryLift),
                                Rise = new Vector4(WeatherMap.GroundLift, WeatherMap.DryLift, WeatherMap.AverageUp, WeatherMap.UpdraftSpan),     // no game here to say: a picture with no exposure step, so white is kept under 1
                                Reach = ShapeReach(),
                                Form = ShapeForm(),
                                Stormy = new Vector4(MathHelper.Clamp(WeatherState.TowerEdgeSize, 50f, 5000f) * 5f, MathHelper.Clamp(WeatherState.TowerEdgeStrength, 0f, 3f), MathHelper.Clamp(WeatherState.TowerEdgeReach, 0.05f, 3f), MathHelper.Clamp(WeatherState.TowerEdgeKind, 0, 3)),
                Stormy2 = new Vector4(MathHelper.Clamp(WeatherState.TowerEdge2Size, 20f, 2000f) * 5f, MathHelper.Clamp(WeatherState.TowerEdge2Strength, 0f, 3f), MathHelper.Clamp(WeatherState.TowerEdge2Reach, 0.05f, 3f), MathHelper.Clamp(WeatherState.TowerEdge2Kind, 0, 3)),
                Eyes = _eyes,
                Hazy = new Vector4(MathHelper.Clamp(WeatherState.AirMistPatchy, 0f, 1f), CellLives(out float cellStep), cellStep, MathHelper.Clamp(WeatherState.TowerEdgeRise, 1f, 10f)),
                Tall = new Vector4(MathHelper.Clamp(WeatherState.CeilingNeeds, 0.2f, 4f), MathHelper.Clamp(WeatherState.PrecipDensity, 0f, 10f), SlantNow(), MathHelper.Clamp(WeatherState.AnvilStream, 0f, 1f)),
                Lasts = new Vector4(MathHelper.Clamp(WeatherState.TowerEdge2Far, 0.1f, 20f), MathHelper.Clamp(WeatherState.PrecipSharp, 0.25f, 20f), MathHelper.Clamp(WeatherState.PrecipRipple, 0f, 3f), MathHelper.Clamp(WeatherState.PrecipDetail, 0f, 1f)),
                                Falls = TestRain > 0f ? new Vector4(0.35f, 0f, 0f, TestRain) : Vector4.Zero,
                                FallsSide = new Vector4(east, 1f),
                                FallsNorth = new Vector4(north, 1f),
                                FallsUp = new Vector4(out_, 1f),
                                FallsAt = new Vector4(13.3f, 7.1f, 4.9f, MathHelper.Clamp(WeatherState.RainStreakFar, 35f, 600f)),
                                Falls2 = new Vector4(3.7f, 1f, 0.3f * WeatherState.RainStreakLength, 1f),
                                // For trying the rain's shadow without the game: a made-up grid of 2.5 m cells round the camera with a roof over one half of it.
                                RainWay = new Vector4(Vector3.Normalize(-out_ + east * 0.35f), 1f),
                                Rooms = new Vector4(TestRoof > 0.5f ? 1f : 0f, 0f, 0f, 0f),
                                RoomA0 = new Vector4(east / 2.5f, 8f), RoomA1 = new Vector4(out_ / 2.5f, 4f), RoomA2 = new Vector4(north / 2.5f, 8f),
                                BoxA = new Vector4(16f, 16f, 16f, 0f),
                                Falls3 = new Vector4(MathHelper.Clamp(WeatherState.RainStreakWidth, 0.2f, 8f), MathHelper.Clamp(WeatherState.RainStreakShow, 0f, 4f), 0f, 0f),
                                Airy = new Vector4(MathHelper.Clamp(WeatherState.AirHorizon, 1f, 20f), MathHelper.Clamp(WeatherState.AirMistHeight, 50f, 10000f), MathHelper.Clamp(WeatherState.BaseFollow, 0f, 1f), MathHelper.Clamp(WeatherState.Shape4Kind, 0, 3)),
                                SunHere = SunHereNow(),
                                Sun = new Vector4(sun, TestDrift),
                                Lens = new Vector4(0.9f * wide / tall * 0.75f, 0.675f, 0f, 1f),
                                Right = new Vector4(right, 0f),
                                Up = new Vector4(up, 0f),
                                Back = new Vector4(-forward, 0f),
                                More = new Vector4(depthOfCloud, fine ? 96f : 48f, WeatherState.StepNear, WeatherState.CloudDrift * low / 35f),
                                TuneA = ShapeSizes(),
                                TuneB = new Vector4(WeatherState.CloudCover, WeatherState.CloudShallow, WeatherState.CloudRise, MathHelper.Clamp(WeatherState.Shape3Kind, 0, 3)),
                                TuneC = new Vector4(WeatherState.CloudSwirl, WeatherState.CloudUnderlight, WeatherState.OwnAir ? 1f : 0f, 0f),
                                TuneD = new Vector4(WeatherState.CloudSharp, round, round > 0 ? 1f : 0f, 1f / Math.Min(round + 1, rounds)),
                                Shift = new Vector4((Spread(round % 16 + 1, 2) - 0.5f) / smallWide, (Spread(round % 16 + 1, 3) - 0.5f) / smallTall, 1f / smallWide, 1f / smallTall),
                                WasRight = new Vector4(right, 0f),
                                WasUp = new Vector4(up, 0f),
                                WasBack = new Vector4(-forward, 0f),
                                WasAt = Vector4.Zero,
                                TuneE = new Vector4(WeatherState.CloudGroundShadow, WeatherState.CloudRays, WeatherState.CloudHaze, WeatherState.CloudSunset),
                                TuneF = new Vector4(WeatherState.AirDepth, low, 0f, 0f),
                                TuneG = new Vector4(WeatherState.AirBright, WeatherState.AirMist, StepGrows(), WorldRatio(low)),
                                TuneH = ShapeStrengths(),
                            };
                            context.UpdateSubresource(ref data, _constants);
                            _testData = data;

                            int into = 1 - kept;
                            context.OutputMerger.SetBlendState(null);
                            context.OutputMerger.SetRenderTargets((DepthStencilView)null, _nowTarget, _farTarget, _airTarget, _behindTarget, _upToTarget, _flashTarget);
                            context.Rasterizer.SetViewport(0, 0, smallWide, smallTall);
                            context.PixelShader.Set(_walk);
                            context.PixelShader.SetShaderResource(0, _mapView);
                    context.PixelShader.SetShaderResource(9, _liftView);
                            context.PixelShader.SetShaderResource(1, emptyView);
                            context.PixelShader.SetShaderResource(2, _puffView);
                    context.PixelShader.SetShaderResource(10, _blueView);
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
                        context.ClearRenderTargetView(target, TestNight > 0.5f ? new SharpDX.Mathematics.Interop.RawColor4(0.5f, 0.1f, 0.5f, 1f) : (place == 0 || WeatherState.OwnAir) ? new SharpDX.Mathematics.Interop.RawColor4(0.02f, 0.03f, 0.05f, 1f) : new SharpDX.Mathematics.Interop.RawColor4(0.16f, 0.32f, 0.62f, 1f));
                        context.OutputMerger.SetBlendState(_blend);
                        context.PixelShader.Set(_draw);
                        context.PixelShader.SetShaderResource(5, KeptView[kept]);
                        context.PixelShader.SetShaderResource(6, _airView);
                        context.PixelShader.SetShaderResource(21, _flashView);
                context.PixelShader.SetShaderResource(11, _behindView);
                        context.PixelShader.SetShaderResource(4, _farView);
                        context.PixelShader.SetShaderResource(1, emptyView);
                        Texture3D roof = null;
                        ShaderResourceView roofView = null;
                        if (TestRoof > 0.5f)
                        {
                            var cells = new byte[16 * 16 * 16];
                            for (int z = 0; z < 16; z++)
                                for (int x = 0; x < 9; x++)
                                    cells[x + 6 * 16 + z * 256] = 255;      // a roof two cells over the camera, over the half of the grid to one side
                            var handle = System.Runtime.InteropServices.GCHandle.Alloc(cells, System.Runtime.InteropServices.GCHandleType.Pinned);
                            try
                            {
                                roof = new Texture3D(device, new Texture3DDescription { Width = 16, Height = 16, Depth = 16, MipLevels = 1, Format = Format.R8_UNorm, Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource },
                                    new[] { new SharpDX.DataBox(handle.AddrOfPinnedObject(), 16, 256) });
                            }
                            finally
                            {
                                handle.Free();
                            }

                            roofView = new ShaderResourceView(device, roof);
                            context.PixelShader.SetShaderResource(12, roofView);
                        }

                        context.Draw(3, 0);
                        context.PixelShader.SetShaderResource(12, null);
                        roofView?.Dispose();
                        roof?.Dispose();
                        context.PixelShader.SetShaderResource(4, null);
                        context.PixelShader.SetShaderResource(5, null);
                        context.PixelShader.SetShaderResource(6, null);
                        context.PixelShader.SetShaderResource(21, null);
                context.PixelShader.SetShaderResource(11, null);

                        // For trying the light of the sky without the game: the two small passes, and what comes out of them in figures.
                        if (TestProbe > 0.5f)
                        {
                            Target(device, 128, 64, Format.R32G32B32A32_Float, out Texture2D probeTex, out RenderTargetView probeTarget, out ShaderResourceView probeView);
                            Target(device, 8, 4, Format.R32G32B32A32_Float, out Texture2D lightTex, out RenderTargetView lightTarget, out ShaderResourceView lightView);
                            Constants around = _testData;
                            around.TuneC = new Vector4(_testData.TuneC.X, _testData.TuneC.Y, _testData.TuneC.Z, 0f);
                            around.Falls3 = new Vector4(_testData.Falls3.X, _testData.Falls3.Y, 1f, 0.15f);
                            context.UpdateSubresource(ref around, _constants);
                            context.OutputMerger.SetBlendState(null);
                            context.PixelShader.SetShaderResource(0, _mapView);
                            context.PixelShader.SetShaderResource(9, _liftView);
                            context.PixelShader.SetShaderResource(2, _puffView);
                            context.PixelShader.SetShaderResource(10, _blueView);
                            context.OutputMerger.SetRenderTargets(probeTarget);
                            context.Rasterizer.SetViewport(0, 0, 128, 64);
                            context.PixelShader.Set(_probeShader);
                            context.Draw(3, 0);
                            context.OutputMerger.SetRenderTargets(lightTarget);
                            context.Rasterizer.SetViewport(0, 0, 8, 4);
                            context.PixelShader.Set(_gatherShader);
                            context.PixelShader.SetShaderResource(14, probeView);
                            context.Draw(3, 0);
                            context.PixelShader.SetShaderResource(14, null);
                            context.OutputMerger.SetRenderTargets((RenderTargetView)null);

                            var said = new System.Text.StringBuilder();
                            foreach (var pair in new[] { new System.Collections.Generic.KeyValuePair<string, Texture2D>("sky by direction (16x8)", probeTex), new System.Collections.Generic.KeyValuePair<string, Texture2D>("light on a surface (8x4)", lightTex) })
                            {
                                Texture2DDescription d = pair.Value.Description;
                                d.Usage = ResourceUsage.Staging;
                                d.BindFlags = BindFlags.None;
                                d.CpuAccessFlags = CpuAccessFlags.Read;
                                using (var staged = new Texture2D(device, d))
                                {
                                    context.CopyResource(pair.Value, staged);
                                    DataBox got = context.MapSubresource(staged, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                                    said.Append("\n  ").Append(pair.Key).Append(':');
                                    for (int y = 0; y < d.Height; y++)
                                    {
                                        float* row = (float*)((byte*)got.DataPointer + y * got.RowPitch);
                                        float r = 0f, g = 0f, b = 0f, a = 0f;
                                        for (int x = 0; x < d.Width; x++)
                                        {
                                            r += row[x * 4];
                                            g += row[x * 4 + 1];
                                            b += row[x * 4 + 2];
                                            a += row[x * 4 + 3];
                                        }

                                        said.Append("\n    row ").Append(y).Append(" mean rgb ").Append((r / d.Width).ToString("0.000")).Append(' ').Append((g / d.Width).ToString("0.000")).Append(' ')
                                            .Append((b / d.Width).ToString("0.000")).Append(" a ").Append((a / d.Width).ToString("0.00"));
                                    }

                                    context.UnmapSubresource(staged, 0);
                                }
                            }

                            TestProbeSaid = said.ToString();
                            probeView.Dispose(); probeTarget.Dispose(); probeTex.Dispose();
                            lightView.Dispose(); lightTarget.Dispose(); lightTex.Dispose();
                        }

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

                return "ok: " + path + (TestProbe > 0.5f ? TestProbeSaid + "\n  (a white surface in the sun reads " + WeatherState.SunGives + ")" : "");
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

        // Blue noise: the numbers 0 to 1 laid out on a square that repeats, so that numbers close in
        // value are far apart on the square. Made by putting them down one at a time, lowest
        // first, each in the emptiest place left (the place furthest, all told, from every one
        // already down).
        private static byte[] MakeBlue(int side)
        {
            int count = side * side;
            var crowd = new float[count];
            var done = new bool[count];
            var result = new byte[count];

            // How much one that is put down crowds each place round it, by how far off (the square repeats, so it wraps).
            var spread = new float[side * side];
            for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                int dx = Math.Min(x, side - x), dy = Math.Min(y, side - y);
                spread[x + y * side] = (float)Math.Exp(-(dx * dx + dy * dy) / (2.0 * 1.9 * 1.9));
            }

            var random = new Random(1234);
            for (int rank = 0; rank < count; rank++)
            {
                int best = -1;
                float least = float.MaxValue;
                if (rank == 0)
                    best = random.Next(count);
                else
                {
                    for (int n = 0; n < count; n++)
                    {
                        if (!done[n] && crowd[n] < least)
                        {
                            least = crowd[n];
                            best = n;
                        }
                    }
                }

                done[best] = true;
                result[best] = (byte)(rank * 255 / (count - 1));
                int bx = best % side, by = best / side;
                for (int y = 0; y < side; y++)
                {
                    int row = ((y - by + side) % side) * side;
                    for (int x = 0; x < side; x++)
                        crowd[x + y * side] += spread[(x - bx + side) % side + row];
                }
            }

            return result;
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

            // The profile of a ball, not of a cone: full and round on top, steep at the sides. This is what
            // gives heaped cloud its separate rounded bumps.
            return MathHelper.Clamp(((float)Math.Sqrt(MathHelper.Clamp(1f - nearest, 0f, 1f)) - 0.55f) / 0.45f, 0f, 1f);
        }

        // ---- the graphics card's side ---------------------------------------------------------------------------------

        private static void Create(Device device, byte[] puff)
        {
            _device = device;
            _context = new DeviceContext(device);
            using (ShaderBin.Built vs = ShaderBin.Compile(ShaderSource, "VS", "vs_5_0"))
            using (ShaderBin.Built walk = ShaderBin.Compile(ShaderSource, "PSWalk", "ps_5_0"))
            using (ShaderBin.Built keep = ShaderBin.Compile(ShaderSource, "PSKeep", "ps_5_0"))
            using (ShaderBin.Built draw = ShaderBin.Compile(ShaderSource, "PSDraw", "ps_5_0"))
            using (ShaderBin.Built shade = ShaderBin.Compile(ShaderSource, "PSShade", "ps_5_0"))
            using (ShaderBin.Built lay = ShaderBin.Compile(ShaderSource, "PSLay", "ps_5_0"))
            using (ShaderBin.Built probe = ShaderBin.Compile(ShaderSource, "PSProbe", "ps_5_0"))
            using (ShaderBin.Built gather = ShaderBin.Compile(ShaderSource, "PSGather", "ps_5_0"))
            using (ShaderBin.Built here = ShaderBin.Compile(ShaderSource, "PSHere", "ps_5_0"))
            using (ShaderBin.Built rainMap = ShaderBin.Compile(ShaderSource, "PSRainMap", "ps_5_0"))
            using (ShaderBin.Built rainMost = ShaderBin.Compile(ShaderSource, "PSRainMost", "ps_5_0"))
            {
                _rainMostShader = new PixelShader(device, rainMost.Bytecode);
                _rainMapShader = new PixelShader(device, rainMap.Bytecode);
                _hereShader = new PixelShader(device, here.Bytecode);
                _probeShader = new PixelShader(device, probe.Bytecode);
                _gatherShader = new PixelShader(device, gather.Bytecode);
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
                DestinationBlend = BlendOption.SecondarySourceColor,     // the game's picture times how much of it still shows, colour by colour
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
                Width = WeatherMap.FineW,
                Height = WeatherMap.FineH,
                ArraySize = 1,
                MipLevels = 6,      // smaller, smoother copies of itself, made each time it changes: for things that go by a wider look
                Format = Format.R8G8B8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                OptionFlags = ResourceOptionFlags.GenerateMipMaps,
            });
            _mapView = new ShaderResourceView(device, _map);
            _lift = new Texture2D(device, new Texture2DDescription
            {
                Width = WeatherMap.FineW,
                Height = WeatherMap.FineH,
                ArraySize = 1,
                MipLevels = 6,
                Format = Format.R8G8B8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                OptionFlags = ResourceOptionFlags.GenerateMipMaps,
            });
            _liftView = new ShaderResourceView(device, _lift);
            _mapStale = true;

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

            byte[] blue = MakeBlue(64);
            fixed (byte* pointer = blue)
            {
                _blue = new Texture2D(device, new Texture2DDescription
                {
                    Width = 64, Height = 64, ArraySize = 1, MipLevels = 1, Format = Format.R8_UNorm,
                    SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource,
                }, new DataRectangle((IntPtr)pointer, 64));
            }

            _blueView = new ShaderResourceView(device, _blue);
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
            Target(device, smallWide, smallTall, Format.R16G16B16A16_Float, out _behind, out _behindTarget, out _behindView);
            Target(device, smallWide, smallTall, Format.R16G16B16A16_Float, out _upTo, out _upToTarget, out _upToView);
            Target(device, smallWide, smallTall, Format.R16G16B16A16_Float, out _flash, out _flashTarget, out _flashView);
            for (int n = 0; n < 2; n++)
            {
                Target(device, wide, tall, Format.R16G16B16A16_Float, out Kept[n], out KeptTarget[n], out KeptView[n]);
                Target(device, wide, tall, Format.R32G32_Float, out KeptFar[n], out KeptFarTarget[n], out KeptFarView[n]);
                Target(device, wide, tall, Format.R16G16B16A16_Float, out KeptUp[n], out KeptUpTarget[n], out KeptUpView[n]);
                Target(device, wide, tall, Format.R16G16B16A16_Float, out KeptAir[n], out KeptAirTarget[n], out KeptAirView[n]);
                Target(device, wide, tall, Format.R16G16B16A16_Float, out KeptBehind[n], out KeptBehindTarget[n], out KeptBehindView[n]);
            }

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
            _skyLightReady = false;
            _shownReady = false;
            _shownView?.Dispose(); _shownTexture?.Dispose();
            _shownView = null; _shownTexture = null;
            _hereAsked = false;
            _hereTicks = 0;
            _hereView?.Dispose(); _hereTarget?.Dispose(); _here?.Dispose(); _hereCopy?.Dispose();
            _rainMapView?.Dispose(); _rainMapTarget?.Dispose(); _rainMap?.Dispose();
            _rainMap = null; _rainMapTarget = null; _rainMapView = null;
            _rainMostView?.Dispose(); _rainMostTarget?.Dispose(); _rainMost?.Dispose();
            _rainMost = null; _rainMostTarget = null; _rainMostView = null;
            _hereAround = 0f;
            _here = null; _hereTarget = null; _hereView = null; _hereCopy = null;
            _probeView?.Dispose(); _probeTarget?.Dispose(); _probe?.Dispose();
            _skyLightView?.Dispose(); _skyLightTarget?.Dispose(); _skyLight?.Dispose();
            _probe = null; _probeTarget = null; _probeView = null; _skyLight = null; _skyLightTarget = null; _skyLightView = null;
            Dispose(ref _nowView);
            Dispose(ref _nowTarget);
            Dispose(ref _now);
            Dispose(ref _farView);
            Dispose(ref _farTarget);
            Dispose(ref _far);
            Dispose(ref _behindView);
            Dispose(ref _behindTarget);
            Dispose(ref _behind);
            Dispose(ref _airView);
            Dispose(ref _airTarget);
            Dispose(ref _air);
            Dispose(ref _upToView);
            Dispose(ref _upToTarget);
            Dispose(ref _upTo);
            Dispose(ref _flashView);
            Dispose(ref _flashTarget);
            Dispose(ref _flash);
            for (int n = 0; n < 2; n++)
            {
                Dispose(ref KeptView[n]);
                Dispose(ref KeptTarget[n]);
                Dispose(ref Kept[n]);
                Dispose(ref KeptFarView[n]);
                Dispose(ref KeptFarTarget[n]);
                Dispose(ref KeptFar[n]);
                Dispose(ref KeptUpView[n]);
                Dispose(ref KeptUpTarget[n]);
                Dispose(ref KeptUp[n]);
                Dispose(ref KeptAirView[n]);
                Dispose(ref KeptAirTarget[n]);
                Dispose(ref KeptAir[n]);
                Dispose(ref KeptBehindView[n]);
                Dispose(ref KeptBehindTarget[n]);
                Dispose(ref KeptBehind[n]);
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
            Dispose(ref _blueView);
            Dispose(ref _blue);
            Dispose(ref _puffView);
            Dispose(ref _puff);
            Dispose(ref _liftView);
            Dispose(ref _lift);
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
                _anyMap = false;
                _slid = 1f;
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
