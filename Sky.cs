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
    float4 hazy;        // x = how much the haze near the ground comes and goes in drifting patches (0 = even)
};

Texture2D<float4> Map : register(t0);
Texture2D<float> Depth : register(t1);
Texture2D<float> Blue : register(t10);   // 64 by 64 of numbers from 0 to 1 laid out so that neighbours are as unlike as can be (blue noise): for starting each pixel's walk a different part of a step in
Texture3D<float4> Puff : register(t2);  // r = soft noise, g = rounded billows, b = fine wisps, a = more soft noise; repeats
Texture2D<float4> Now : register(t3);   // this frame's walk, small
Texture2D<float4> Far : register(t4);   // small: r = how far off the cloud is, g = cloud shadow on what the game drew, b = how far off that is
Texture2D<float4> Was : register(t5);   // the kept picture
Texture2D<float4> Lift : register(t9);  // from the weather model, at each place on the map: how far the cloud base is raised, r by high ground (a share of rise.x), g by dry air (a share of rise.y); and b = how hard the air is rising (a share of rise.w)
Texture2D<float> Lit : register(t7);    // small: cloud shadow on what the game drew, for the game's own sunlight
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
float Vigour(float3 spot)
{
    float own = Puff.SampleLevel(Tile, spot * (planet.w / (form.z * 4.0)) + float3(0.33, 0.77, 0.11), 0).r;
    float twice = own * own;
    return 0.18 + 2.3 * twice * twice * own;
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
    float grown = rising * lerp(Vigour(spot), 1.0, evenly), lean = 10.0;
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
    float level = saturate((grown - 0.15) / 0.6);

    // How high the cell here gets: the top of its tower, if it has one. The same all across the cell.
    float crown = min(lerp(tuneB.y, 1.0, level), max(lid, tuneB.y));
    float towers = saturate((crown - tuneB.y - 0.02) / 0.08) * saturate(cell.r * tuneB.x * 4.0);     // is there a tower in this cell at all (and cloud on the map to make it of)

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
    float inTower = min((lean - (1.0 - sideShape) * 0.11) * form.z * 0.28, (crown - h) * more.x);
    float skin = max(cellHalf * 0.6 / tuneD.x, 20.0);       // how far in the cloud goes from nothing to solid: thinner with a harder edge
    float foot = towers * saturate(lean * 8.0 + 0.5);       // under a tower: the layer it stands on is solid too
    float towered = towers * saturate(inTower / skin + 1.0);

    // The shallow layer that all cloud starts as, and towers stand on.
    float body = saturate(cell.r * tuneB.x * (1.0 + 4.0 * foot)) * saturate((tuneB.y - h) / (0.3 * tuneB.y));

    // The anvil. Rising air cannot go on up for ever: at the top of the weather it meets air it
    // cannot rise through, and spreads out sideways under it into a flat sheet. So wherever cloud
    // gets to the top, an anvil grows from it, and the more of the cloud round about has got
    // there (the rising taken over a wide patch of the map), the thicker and wider it is. It lies
    // at the top of the weather, at one height all round the planet whatever the ground below is
    // doing. The wind carries it off, faster than the cloud beneath because the wind is stronger
    // up there, so it streams out downwind of what feeds it.
    float anvil = 0.0;
    float top = h + raised;             // how far up to the top of the weather, the same over hill and plain
    if (top > 0.6)
    {
        // How far the sheet is carried while its ice lasts. (Some minutes' worth of wind: a real
        // anvil lasts longer and goes further, but this planet is a hundredth the size of a real one.)
        float3 carriedOff = (east * wind.x + north * wind.y) * 800.0;
        float3 half = normalize(rel - carriedOff * 0.5);
        if (Lift.SampleLevel(Round, MapPlace(half), 5.0).b * rise.w * tuneB.z > 0.08)
        {
            // Over what feeds it, and trailing off downwind of it, fainter the further it has gone.
            // (Read a little to one side or another by soft noise, so its edge wanders and is not
            // the straight edges of the map's cells.) What feeds it is the towers that have got
            // to the top: the rising there, times how much of it the cells there make use of,
            // the same sum as gives a tower its height. So the anvil is over the tall towers and
            // nowhere else, one to a tower or a clump of them.
            float3 wander = (Puff.SampleLevel(Tile, spot * (planet.w / 90000.0) + float3(0.41, 0.09, 0.77), 0).rga - 0.5) * 3000.0;     // (the same all the way up, or the sheet comes out in shelves)
            float3 over = normalize(rel + wander), near = normalize(rel + wander - carriedOff * 0.5), off = normalize(rel + wander - carriedOff);
            float2 overAt = MapPlace(over), nearAt = MapPlace(near), offAt = MapPlace(off);
            float gotOver = Lift.SampleLevel(Round, overAt, 2.0).b * Vigour(over) * saturate(Map.SampleLevel(Round, overAt, 2.0).r * tuneB.x);
            float gotNear = Lift.SampleLevel(Round, nearAt, 2.0).b * Vigour(near) * saturate(Map.SampleLevel(Round, nearAt, 2.0).r * tuneB.x) * 0.85;
            float gotOff = Lift.SampleLevel(Round, offAt, 2.0).b * Vigour(off) * saturate(Map.SampleLevel(Round, offAt, 2.0).r * tuneB.x) * 0.7;

            // A tower gets to the top when that comes to 0.75 (see `level`). None until it does; from there the more there is to spare the further the sheet spreads.
            float reaches = saturate((max(gotOver, max(gotNear, gotOff)) * rise.w * tuneB.z - 0.75) / 0.6);
            float under = 1.0 - 0.3 * reaches * sqrt(reaches);      // thick over what feeds it, thinning to an edge
            anvil = reaches * saturate((top - under) / 0.03) * saturate((1.0 - top) / 0.03);
        }
    }

    float cover = max(body, anvil);
    if (cover < 0.02 && (towers < 0.01 || inTower < -skin))
        return 0.0;

    // The anvil is ice, smooth and streaky, not heaped: the noise cuts it much less.
    float sheet = saturate((anvil - max(body, towers * saturate(inTower / skin))) * 4.0);
    float heaped = 1.0 - 0.8 * sheet;

    // The cloud the weather model has here is cut down by noise at four sizes, one after another,
    // each working on what the one before left: clusters, then chunks out of the clusters, then
    // detail on the chunks, then fine detail on that. Each has its own size and its own strength,
    // and at no strength it is not there at all. (tuneA holds the four sizes, as the width of the
    // block of noise, which is about five of its lumps; tuneH the four strengths.)
    float d = cover;
    // A tower is one mass of cloud: rising air fills it from the base up. The two largest sizes
    // of noise, which cut right through ordinary cloud to part it into separate clouds, are kept
    // out of towers altogether, sides as well as middle: cutting through, they left a tower's
    // sides in loose pieces. A tower's sides get a noise of their own, further down, which only
    // ever bites in from the outside.
    float plain = heaped * (1.0 - foot);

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
    float field = d * tuneD.x;

    // 3 and 4. Detail and fine detail: rounded bites out of the outside of the body the first two
    // made, which leave the small rounded bumps of a heaped cloud between them. Each has its
    // reach: how far inside, past where the cloud turns solid, it can still bite. Out to there
    // the cloud is cut as ever (thin cloud is all outside, and is cut right through into wisps);
    // further in than that it is not touched at all, however strong the bite. So the outside is
    // carved and the inside stays whole. Too far inside for either, they are not worked out.
    if (wisps && d > 0.0)
    {
        // (Not in towers, which have edges of their own, above.)
        float three = tuneH.z * heaped * (1.0 - foot) * Seen(away, tuneA.z), four = tuneH.w * heaped * (1.0 - foot) * Seen(away, tuneA.w);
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
        float edging = stormy.y * (1.0 - sheet);
        if (edging > 0.001 && inTower < deep + skin)
        {
            float first = Bites(Puff.SampleLevel(Tile, relOne / stormy.x + float3(0.29, 0.53, 0.07), 0), stormy.w);
            float second = Bites(Puff.SampleLevel(Tile, relTwo / stormy.x + float3(0.71, 0.19, 0.67), 0), stormy.w);
            float bite = min(Turns(first, second, turn, 0.38) * edging, 1.0);
            inTower -= bite * deep * saturate((deep + skin - inTower) / skin);
            open *= 1.0 - 0.5 * bite;
        }

        deep = saturate(stormy2.z / 3.0) * cellHalf;
        edging = wisps ? stormy2.y * (1.0 - sheet) * Seen(away, stormy2.x) : 0.0;
        if (edging > 0.001 && inTower > -skin && inTower < deep + skin)
        {
            float first = Bites(Puff.SampleLevel(Tile, relOne / stormy2.x + float3(0.57, 0.13, 0.81), 0), stormy2.w);
            float second = Bites(Puff.SampleLevel(Tile, relTwo / stormy2.x + float3(0.03, 0.69, 0.35), 0), stormy2.w);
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
float ShadeBy(float3 p, int samples, bool whole)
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
        float along = (j + 0.5) / samples;
        float3 q = p + sun.xyz * (enters + all * along * along);
        float h, rainy;
        float open;
        sum += Cloud(q, whole, length(q), h, rainy, open) * (1.0 + 1.2 * rainy) * (2.0 * along / samples);
    }

    return sum * all * 0.008 * ground.w * saturate(high * 8.0);
}

float Shade(float3 p, int samples)
{
    return ShadeBy(p, samples, false);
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

    // Cloud over the camera, for the near stretch (asked once, not at every step).
    float overhead = exp(-Shade(float3(0.0, 0.0, 0.0), 3));

    float close = begin < 1.0 ? min(end, 1500.0) : begin;      // the near stretch only exists with the camera in the air
    float3 shows = 1.0;
    bool beyond = false;
    [loop] for (int n = 0; n < 32; n++)
    {
        // Twelve steps close by, twelve beyond; in each the steps lengthen with distance.
        bool near = n < 12;
        if (near && close <= begin + 1.0)
            continue;
        float a = near ? begin : close, b = near ? close : end;
        if (b <= a + 1.0)
            continue;
        float k = near ? n : n - 12, of = near ? 12.0 : 20.0;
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
        float lit = (near ? (tuneC.w > 0.5 ? SunReaches(p) : 1.0) * overhead : exp(-Shade(p, 2))) * (1.0 - Ridge(p, 6));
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

        // The mist and dust are what a shaft of light shows up in. Shafts set past 1 are pushed
        // further than life by having the sunlit mist and dust send on more of the sun's light
        // towards the eye: the beams are brighter. Nothing is taken from the air in shadow and
        // there is no more or less mist than before; only the lit part of it is brighter.
        float3 scatter = blue * thick * blueWay + (grey * thick + mist * damp) * greyWay * raysOver;
        float3 stops = blue * thick + (grey * thick + mist * damp) * 1.1;
        // Light the air sends on a second time: what comes at it from all round (the sky above, the lit
        // ground below), sent on evenly. (Twice their sum is their mean over all directions, in the measure `strength` is in.)
        float3 fromSky, fromGround;
        AllRound(rel, fromSky, fromGround);
        float3 glow = (Sunlight(rel) * lit * scatter + (fromSky + fromGround) * 2.0 * (blue * thick + mist * damp)) * strength;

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

struct Walked { float4 colour : SV_Target0; float4 far : SV_Target1; float4 air : SV_Target2; float4 behind : SV_Target3; };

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
    o.behind = float4(0.0, 0.0, 0.0, 1.0);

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
        o.far.g = 1.0 - exp(-ShadeBy(dir * surface, 8, true));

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

    // (A line that never meets the cloud's slab has no cloud on it, but it still has air: it is not
    // let go here, or the sky stopped dead at the top of the slab. Its two stretches are empty,
    // so the walk below does nothing, and the air is worked out at the end like any other line's.)
    if (!enters)
    {
        from = 0.0; to = 0.0; again = 0.0; until = 0.0;
    }

    if (hidden)
        solid = 1e9;

    // How long the two stretches are with nothing solid in the way, and then as they are.
    float wholeNear = max(min(to, from + 150000.0) - from, 0.0), wholeBeyond = max(min(until, again + 150000.0) - again, 0.0);
    to = min(min(to, solid), from + 150000.0);
    until = min(min(until, solid), again + 150000.0);
    float near = max(to - from, 0.0), beyond = max(until - again, 0.0);
    o.far.r = from + 0.5 * near;

    float through = 1.0;        // how much of what is behind the cloud still shows
    float3 light = 0.0;
    float reached = 0.0, counted = 0.0;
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
        // so neighbouring lines agree); if that is more than it may have, every step on the line
        // is made longer by the same share, the first included. (Lengthening only the later ones
        // put every pixel's far steps at the same few distances, and a thin sheet of cloud out
        // there came out as a stack of plates, one to each step.)
        float steps = more.y, looks = 0.0;
        float wanted = log((more.z + tuneG.z * (from + wholeNear)) / (more.z + tuneG.z * from)) / log(1.0 + tuneG.z);
        if (wholeBeyond > 0.0)
            wanted += log((more.z + tuneG.z * (again + wholeBeyond)) / (more.z + tuneG.z * again)) / log(1.0 + tuneG.z);
        float longer = max(wanted / steps, 1.0);
        float stepNear = more.z * longer, stepGrow = tuneG.z * longer;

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

        bool second = false;
        float t = from + (stepNear + stepGrow * from) * grain;
        float last = to;
        [loop] for (int k = 0; k < 224; k++)
        {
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
            float3 p = dir * t;

            // Nothing on the map for a few kilometres round: on, in long strides.
            float3 rel = p - planet.xyz;
            float2 place = MapPlace(normalize(rel));
            if (Map.SampleLevel(Round, place, 2.0).r * tuneB.x < 0.015 && Lift.SampleLevel(Round, place, 5.0).b * rise.w * tuneB.z < 0.015)
            {
                t += stride * 4.0;
                continue;
            }

            looks += 1.0;
            if (looks > steps * 1.5)
                break;

            float h, rainy, open;
            float d = Cloud(p, true, t, h, rainy, open);
            t += stride;
            if (d > 0.002)
            {
                // How much cloud is between here and the sun. Nine looks, each nearly twice as far as
                // the last: the first only a hundred metres off, so one bulge shades the next, and
                // the last tens of kilometres, far enough for one cloud to shade another a long way
                // off when the sun is low.
                float between = 0.0, reach = 100.0 * (0.6 + 0.8 * grainToo);     // (not the same lengths in every pixel, or a flat sheet of cloud is shaded in bands)
                float3 q = p;
                [loop] for (int j = 0; j < 9; j++)
                {
                    q += sun.xyz * reach;
                    float h2, r2, o2;
                    between += Cloud(q, false, t - stride, h2, r2, o2) * reach * (1.0 + 1.2 * r2);
                    reach *= 1.9;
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
                light += through * stops * shade;
                reached += through * stops * (t - stride);
                counted += through * stops;
                through *= 1.0 - stops;
            }

        }

        if (counted > 0.001)
            o.far.r = reached / counted;
    }

    o.colour = float4(light, 1.0 - through);

    // Our own air, on every line: what is in front of the cloud on it, and what is beyond. It is
    // not put into the cloud's picture, which is kept and built up over frames: it is handed on
    // as it is, fresh each frame, and joined to the cloud when the whole is put over the world.
    // (Kept with the cloud, the sky, the haze and the shafts of light all trailed behind anything
    // that moved.) Each pixel starts its walk through the air a different part of a step in, the
    // same in every frame, and the pixels round about are averaged when the whole is put over
    // the world: so a shadow in the air is found at a spread of distances and comes out soft.
    // (All started alike, every pixel looked for shadow at the same few distances, and shadow in
    // the air came out as hard-edged dark patches.)
    if (ownAir)
    {
        float3 l0, s0, l1, s1;
        float still = 0.5 + (Blue.Load(int3((int2(i.pos.xy) + int2(11, 37)) & 63, 0)) - 0.5) * 0.5;       // (half a step's spread: a whole step's left the air speckled where shadow lies in it)
        AirWalk(dir, really, counted > 0.001 && !hidden ? o.far.r : 1e9, still, l0, s0, l1, s1);
        o.air = float4(l0, dot(s0, float3(0.3, 0.5, 0.2)));
        o.behind = float4(l1, dot(s1, float3(0.3, 0.5, 0.2)));
        o.far.a = counted > 0.001 && !hidden ? 2.0 : 1.0;       // 2 = there is cloud on this line, and the air is split at it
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
    return 1.0 - exp(-ShadeBy(dir * (abs(lens.w / (drawn + lens.z)) * stretch), 10, true));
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
    bool cloudy = Slab(dir, from, to, again, until) && solid >= from;
    float4 cloud = cloudy ? Was.Load(int3(i.pos.xy, 0)) : float4(0.0, 0.0, 0.0, 0.0);
    bool clouded = cloud.a > 0.02;

    // The small picture's cells round here: the nearest and the eight about it, joined up into a
    // full-size one by how near each is. A cell only counts for much if what it saw was like
    // what is here: about as far off (so the air in front of a ship is not smeared with the sky
    // beside it), and with cloud on its line if there is cloud here, or without if there is
    // not (its air is split at the cloud, and is not the same thing as the air of a line with
    // none). Averaging nine is also what smooths the air, which is not built up over frames.
    float2 size = 1.0 / shift.zw, at = (i.uv - shift.xy) * size - 0.5, corner = floor(at + 0.5), part = at - corner;
    float4 air = 0.0, behind = 0.0;
    float shadow = 0.0, weights = 0.0, aired = 0.0, cloudAt = 0.0;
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
        air += Air.SampleLevel(Exact, cell, 0) * weight * has;
        behind += Behind.SampleLevel(Exact, cell, 0) * weight * has;
        cloudAt += min(seen.r, 400000.0) * weight * has;
        aired += weight * has;
    }

    shadow /= weights;
    bool haveAir = aired > weights * 0.0005;
    air /= max(aired, 1e-6);
    behind /= max(aired, 1e-6);
    cloudAt /= max(aired, 1e-6);

    // Cloud shadow laid over the picture: only if the game's own sunlight could not be given it.
    float shaded = 1.0 - shadow * tuneE.x * (1.0 - tuneF.w);

    if (tuneC.z > 0.5)
    {
        // Our own air, fresh this frame, with the kept picture of the cloud put between the air
        // in front of it and the air beyond it.
        // (The air in front of the cloud takes the blue out of the cloud's light first, as it does
        // out of anything seen through it: far cloud goes cream, then pink.)
        float through = 1.0 - cloud.a;
        float3 warmed = cloud.a > 0.001 ? Reddens(dir, cloudAt) : 1.0;
        float3 added = air.rgb + air.a * warmed * (cloud.rgb + through * behind.rgb);
        return Lay(added, air.a * through * behind.a * shaded, Reddens(dir, solid) * SunFix(dir, solid) * Stars(dir, solid, added));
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
            public Vector4 Planet, Ground, Sun, Lens, Right, Up, Back, More, TuneA, TuneB, TuneC, TuneD, Shift, WasRight, WasUp, WasBack, WasAt, TuneE, TuneF, TuneG, TuneH, SunGives, Rise, Reach, Form, Stormy, Stormy2, Airy, SunHere, Eyes, Hazy;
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
        private static int _version = -1, _uploaded = -2;
        private static bool _failed;
        private static long _lastTicks;
        private static double _drift;      // rounds of the drifting of the lumps

        // The small picture of this frame's walk, how far off its cloud is, and the two full-size
        // pictures that take turns being the kept one and the one it is rebuilt into.
        private static Texture2D _now, _far, _air, _behind;
        private static RenderTargetView _nowTarget, _farTarget, _airTarget, _behindTarget;
        private static ShaderResourceView _nowView, _farView, _airView, _behindView;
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
        private static Constants Basics(Vector3D centre, Vector3D camera, float groundRadius, float lowRadius, Vector3 sun, Matrix view, Matrix projection)
        {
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
                Hazy = new Vector4(MathHelper.Clamp(WeatherState.AirMistPatchy, 0f, 1f), 0f, 0f, 0f),
                Airy = new Vector4(MathHelper.Clamp(WeatherState.AirHorizon, 1f, 20f), MathHelper.Clamp(WeatherState.AirMistHeight, 50f, 10000f), MathHelper.Clamp(WeatherState.BaseFollow, 0f, 1f), MathHelper.Clamp(WeatherState.Shape4Kind, 0, 3)),
                SunHere = SunHereNow(),
                TuneG = new Vector4(MathHelper.Clamp(WeatherState.AirBright, 0f, 50f), MathHelper.Clamp(WeatherState.AirMist, 0f, 40f), MathHelper.Clamp(WeatherState.StepGrow, 0.05f, 30f) * 0.01f, WorldRatio(lowRadius)),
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
                float cloudRadius = topRadius + MathHelper.Clamp(WeatherState.SkyHeight, 50f, 30000f);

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

                ShaderResourceView maps = ShadowMaps;
                Buffer mapSettings = ShadowSettings;
                bool mapped = maps != null && mapSettings != null && !maps.IsDisposed && !mapSettings.IsDisposed;
                data.TuneC.W = mapped ? 1f : 0f;

                _context.UpdateSubresource(ref data, _constants);
                if (_uploaded != _version)
                {
                    _context.UpdateSubresource(Cells, _map, 0, WeatherMap.FineW * 4);
                    _context.GenerateMips(_mapView);
                    UploadLift(_context);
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
                    _context.OutputMerger.SetRenderTargets((DepthStencilView)null, _nowTarget, _farTarget, _airTarget, _behindTarget);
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
                    _context.PixelShader.SetShaderResource(9, _liftView);
                _context.PixelShader.SetShaderResource(1, depth);
                _context.PixelShader.SetShaderResource(5, KeptView[into]);
                _context.PixelShader.SetShaderResource(6, _airView);
                _context.PixelShader.SetShaderResource(11, _behindView);
                _context.PixelShader.SetShaderResource(4, _farView);
                _context.Draw(3, 0);

                // Nothing of ours left bound: these are drawn into again next frame.
                _context.PixelShader.SetShaderResource(6, null);
                _context.PixelShader.SetShaderResource(11, null);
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
        public static float TestStormWide = 5000f, TestStormRain = 0.9f, TestStormLift = 0.9f;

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
                Hazy = new Vector4(MathHelper.Clamp(WeatherState.AirMistPatchy, 0f, 1f), 0f, 0f, 0f),
                                Airy = new Vector4(MathHelper.Clamp(WeatherState.AirHorizon, 1f, 20f), MathHelper.Clamp(WeatherState.AirMistHeight, 50f, 10000f), MathHelper.Clamp(WeatherState.BaseFollow, 0f, 1f), MathHelper.Clamp(WeatherState.Shape4Kind, 0, 3)),
                                SunHere = SunHereNow(),
                                Sun = new Vector4(sun, 0.3f),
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
                                TuneG = new Vector4(WeatherState.AirBright, WeatherState.AirMist, WeatherState.StepGrow * 0.01f, WorldRatio(low)),
                                TuneH = ShapeStrengths(),
                            };
                            context.UpdateSubresource(ref data, _constants);

                            int into = 1 - kept;
                            context.OutputMerger.SetBlendState(null);
                            context.OutputMerger.SetRenderTargets((DepthStencilView)null, _nowTarget, _farTarget, _airTarget, _behindTarget);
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
                        context.ClearRenderTargetView(target, (place == 0 || WeatherState.OwnAir) ? new SharpDX.Mathematics.Interop.RawColor4(0.02f, 0.03f, 0.05f, 1f) : new SharpDX.Mathematics.Interop.RawColor4(0.16f, 0.32f, 0.62f, 1f));
                        context.OutputMerger.SetBlendState(_blend);
                        context.PixelShader.Set(_draw);
                        context.PixelShader.SetShaderResource(5, KeptView[kept]);
                        context.PixelShader.SetShaderResource(6, _airView);
                context.PixelShader.SetShaderResource(11, _behindView);
                        context.PixelShader.SetShaderResource(4, _farView);
                        context.PixelShader.SetShaderResource(1, emptyView);
                        context.Draw(3, 0);
                        context.PixelShader.SetShaderResource(4, null);
                        context.PixelShader.SetShaderResource(5, null);
                        context.PixelShader.SetShaderResource(6, null);
                context.PixelShader.SetShaderResource(11, null);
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
            Dispose(ref _behindView);
            Dispose(ref _behindTarget);
            Dispose(ref _behind);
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
