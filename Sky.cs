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
    internal static unsafe partial class Sky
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
    float4 weatherLook; // x = ground wind view (1 speed, 2 lift), y = solar glare, z = snow glints
    float4 tuneB;       // silver lining intensity, inverse squared angular scale, fractional growth of local blowing snow, unused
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
    float4 rise;        // x = the most high ground raises the cloud base, y = the most dry air does, z = how far the planet's average radius is over the low ground (all metres; 0, never less, where it is under it: see Stood), w = what a full measure of rising air on the map stands for
    float4 reach;       // how far in from the edge each of the four sizes of noise cuts (see Reach)
    float4 form;        // x, y = how rounded the first and second sizes of noise are (0 smooth, 1 rounded cells), z = the width of the block of noise for the towers, w = how far cloud between towers drops
    float4 stormy;      // the first noise that bites into the sides of towers: x = the width of its block, y = how strongly, z = how far in it reaches, w = which kind of noise
    float4 stormy2;     // the second, the same
    float4 airy;        // x = how much less the air counts looked straight through than looked along (1 = the same), y = the height over which the mist near the ground thins to about a third, metres, z = how much of the way the cloud base follows broad high ground up, w = which kind of noise the second edge of regular cloud is made of
    float4 sunHere;     // solar disc gain, glare radius, ray intensity, local atmospheric density
    float4 eyes;        // x = how far the eye has closed down for what is bright in view (0 not at all, 1 fully: no stars), y = 1 if stars are to fade in bright light at all, z = how sharply the haze near the ground falls off with height (1 = steadily), w = one more than how much humidity counts for where that haze is
    float4 hazy;        // x = how much the haze near the ground comes and goes in drifting patches (0 = even), y = made-up offline scene with no model humidity
    float4 tall;        // x = how much rising it takes to get a tower from a low heap to the top of the weather, y = how thick falling rain is in the air (0 = none is drawn), z = how much of the wind slants it, w = how far an anvil streams downwind (0 to 1)
    float4 lasts;       // x = how many times further off than usual the second noise on a tower's sides is still worked out, y = how sharp the edge of falling rain is, z = how much the gusts show in it, w = how much rain falls in cores with gaps between
    float4 gusty;       // xyz = how far the gusty air near the ground has been carried (metres, brought into 4096), w = how gusty it is (see Gusts.cs)
    float4 herePos;     // xyz = where the camera is (metres, brought into 4096)
    float4 falls;       // rain and snow seen falling close to the camera (RainDrops.hlsl): x, y = how far it is carried east and north for each metre it comes down, z = 1 if how many drops there are goes by the rain where each is (RainMap), w = how many there are where it rains hardest (0 = none drawn)
    float4 falls2;      // y = how sharply a dull surface mirrors the sky (a scale), w = how brightly falling drops show (x and z are free)
    float4 falls3;      // x = how thick a drop's streak is (a scale), y = how strongly the streaks show at all (a scale), z = how much of the sky's light is given to the game to light surfaces with, w = how much of the game's own even light is kept beside it
    float4 fallsSide;   // xyz = which way east is where the camera is, w = how bright the sky is mirrored in glossy surfaces (a scale)
    float4 fallsNorth;  // xyz = which way north is, w = how sharply (1 = by the surface's own gloss)
    float4 fallsUp;     // (w = how wide a far drop is drawn, a scale on about a pixel: see RainDrops.cs)     // xyz = which way up is
    float4 fallsAt;     // w = how far off falling drops are drawn, metres (xyz is free: where the camera is among them is kept by RainDrops.cs)
    float4 rainWay;     // xyz = which way the rain is going through the world (its fall and the wind), whatever the camera is doing; w = how strongly lamps light the drops (1 = as worked out)
    float4 rooms;       // x = how many times its own thickness is added to the rain past where the drops end (Filled; 0 for snow), y = how many steps the far air is walked in, z = at the camera's height, what share of the wind the rain is being left behind by for each metre it falls (see Trails), w = 1 if the air has been built up over frames and is to be taken from what is kept (see PSKeep)
    float4 roomRow[12]; // for each of up to four: the three rows that turn a place from the camera into a cell of its map
    float4 roomBox[4];  // and its box: xyz = how many cells it is each way, w = where its map starts in the picture of all of them
    float4 falls4;      // x = how far a falling drop bends the view behind it (a scale; 0 = not at all), y = how many lamps follow, w = how far blown snow has drifted on this frame
    float4 lampAt[8];   // lamps near the camera (Lights.cs): xyz = where each is from the camera, w = how far it reaches
    float4 lampHue[8];  // rgb = its colour times its strength, w = cosine of half its beam (-1: shines all round)
    float4 lampAim[8];  // xyz = which way a beam points
    float4 flashAt[2];  // lightning (Lightning.cs), the two brightest flashes lit: xyz = where each is in the cloud, from the camera, w = how bright it is this instant (0 = none)
    float4 flashTo[2];  // xyz = where its bolt comes to ground, from the camera, w = a number of its own for the bolt's shape (under 0: it has no bolt)
    float4 flashHue[2]; // rgb = its colour, w = how far down its bolt has grown, 0 to 1; then, once it has reached the ground, 1 and how much is left of its branches, to 2
    float4 trust;       // for finding faults in what is built up over frames, and how far it is trusted: x = 1: the picture of the cloud is not built up (each frame's is used as it comes), y = 1: nor is the cloud and rain in front of solid things, z = how much of what is seen falling close by is snow (0 rain, 1 snow), w = how much less what was kept is trusted the further things have shifted on the screen since (0: no less)
    float4 trust2;      // x = how many times as thick falling snow is to look through as rain falling as hard, w = how fast snow falls, m/s (rain: 8), y = how much a thick overcast dims the light from all round in the air and rain under it (see UnderCloud), z = how much far rain is made soft (see PSSoft)
    float4 drifty;      // snow blown along the ground: x = how much of it (0 = none), y = how deep the layer is, metres, z = the wind it begins at, m/s, w = how far from the camera it is drawn, metres (all of it out to half that, none beyond it)
    float4 drifty2;     // x = how high the camera is over the ground, metres, w = how white blown snow is (0 the colour of the light on it, 1 white), y = the wind near the ground where the camera is, m/s, as the weather has it (steady: its gusts are added place by place), z = how readily that wind lifts snow (a scale on it: 1 as it is)
    float4 nearAt;      // the ground round the camera, as the game has it (NearGround): xyz = the middle of that square from the camera, w = half its side in metres (0 = there is none)
    float4 nearEast;    // xyz = which way east runs along it, w = the level its heights are over (metres from the planet's middle)
    float4 nearNorth;   // xyz = which way north runs along it, w = how bright blown snow is (a scale)
    float4 snowLook;    // x = how many times brighter than white snow on the ground is lit (1 = no brighter): handed on to the game's lighting, y = diffuse correction for airborne snow
    float4 snowy;       // snow's own, where rain has lasts.y, lasts.w and lasts.z: x = how sharp the edge of falling snow is, y = how much of it falls in cores with gaps between, z = how much the gusts show in it; and w = how much far cloud and rain are reddened by the air in front of them (0 not at all, 1 in full)
    float4 volUp;       // the light volume (see VolShade): xyz = which way up is at its middle (from the planet's middle), w = how far out from there it reaches, metres along the cloud base
    float4 volEast;     // xyz = which way east runs at its middle, w = the distance over which its cells are about twice as wide as at the middle, metres
    float4 volNorth;    // xyz = which way north runs, w = 1 if there is one to read (0: every place works out its own shadow, as before)
    float4 real;        // the walk goes through real pixels of the screen (see Mine): x = how many pixels each way one cell of the small picture stands for (0: the old way, lines nudged anywhere in the cell), y, z = which of them across and down this frame's lines go through, w = how much of this frame's joined-up picture a pixel that was not walked takes all the same (0 where every pixel gets its turn)
    float4 volFill;     // x = which of its levels is being worked out (only while it is being filled), y = how many levels it has, z = how many cells across it is, w = 1 if the shadow of cloud on the ground is read from it too (softer, and far cheaper)
    float4 shape2;      // the tops of ordinary cloud: x = how much their height varies from place to place (0: one level top), y = how wide each rise and dip is (the width of the block of noise, metres), z = how much of the edge erosion (the third and fourth sizes of noise) the top takes (1: as the rest of the cloud does); and w = how much of their colour the light of the sky and of the ground give the cloud (0: none, they light it white; 1: as they are)
    float4 drive;       // how much the weather where a cloud is shapes ordinary cloud (0: not at all, it is the same everywhere): x = rising air (taller, firmer heaps where the air rises; flat and soft where it is still), y = dry air (more eroded where the air is dry, fuller where it is moist), z = wind (more ragged in strong wind)
    float4 cells;       // the cells that towers grow from (see CellTry): x = how many of them round the planet, y = how far apart they are, metres, z = how wide a tower is as a share of that, w = how readily small ones gather round a large one (0: none)
    float4 cells2;      // x = how much they differ in size (0 all alike), y = how much high ground favours them, z = how far the wind carries one in its life (a scale), w = how far a tower leans with the wind
    float4 cellFill;    // (only while the table of them is worked out) x = 1 for the large ones, 3 for the small
    float4 airGrid;     // the air grid (see AirGrid): x = which of its sheets is being worked out (only while it is being filled), y = 1 if there is one to read (2: made for another camera than this frame's, airRight; 0: the air is walked on every line, as before), z = how many sheets it has; and, nothing to do with the air grid (it is a place that was free), w = 1: for finding a fault, the cloud base and the rain are not moved by the game's flattening of far ground (see `flat` in Cloud)
    float4 testWalk;    // for trying the walk outside the game (all 0 in the game): x = the shortest a short step of the walk that finds the cloud's face may be, metres; y = if over 0, a short step is this share of how far off the face is; z = and no longer than this, metres; w = 1: the walk hands back, in place of its picture, how much work each line of sight took (see `tally`)
    float4 span;        // the map of where cloud can be (see PSSpan): x = 1 the walk strides over clear air above the cloud by it (2: it does not, and counts where it would have been wrong to: for checking), y = how wide one place of it is, metres, z = how many smaller copies it has; w = 1: the cloud's outline is smoothed as it is laid over the world (see Outlined); 2: the outline of thin cloud, and of cloud in front of other cloud, as well
    float4 mend;        // x = 1: where the kept picture joins up this frame's small picture, each cell is taken to be where its line of sight really went this frame, not at the cell's middle (see PSKeep); y = 1: with the camera still, what is kept is not pulled in to this frame's answers; z = how much firmer the cloud's smoothed outline is drawn (0: as it comes; see Outlined), w = how much of the smoothing of the outline is taken (1: all of it; over 1, wider as well)
    float4 shapeMid;    // the block of sky the cloud's shape is kept in (see Shape; all 0 in the game): xyz = the way out from the planet's middle to the middle of it, w = half its width on the ground, metres (0: there is none)
    float4 shapeEast;   // xyz = which way east is across it, w = how tall it is from the cloud base's own radius, metres
    float4 shapeNorth;  // xyz = which way north is across it, w = how the walk uses it: 1 to look for cloud, 2 for the light's looks towards the sun as well, 3 not at all but checked against the cloud itself
    float4 shapeFill;   // xyz = one cell of it as a share of its width, depth and height, w = (only while it is being filled) how far up the sheet being filled is
    float4 scaled;      // lengths that were fixed in metres and now go with the size of the planet (PlanetFactors; each is today's figure on a 60 km planet): x = how many times further the caps on distance reach than on a 60 km planet (never under 1), y = how much longer a step through falling rain gets for each metre further off, z = how many metres one unit of the rain's kept distance stands for, w = how many times further the looks for a mountain's shadow go
    float4 mapFine;     // which copies of the weather's maps are read (PlanetFactors.MapFiner: the maps' cells are a share of the planet, so on a large one a finer copy stands for the same few kilometres): x = the copy read where a 60 km planet reads the third (2 there), y = where it reads the fifth (4), z = how many times more cells each way those two have than on a 60 km planet (1), w = the copy read where it reads the second (1)
    float4 scaled2;     // x = how many blocks of the haze banks' noise there are to a metre of ground, y = how many times greater the two allowances in height are that a mountain's shadow is given for the map's coarseness, z = the radius the light on the ground under a cloud is read at, as a multiple of the cloud base's, w = how many times further the air under the base is walked for shafts without our own air
    float4 scaled3;     // the lengths that were fixed in metres and go with how deep the planet's weather is (PlanetFactors; each is today's figure on a 60 km planet): x = how many times as long the lengths are that light is looked for over in cloud, y = how many times as long the heights by the cloud base are that rain goes by (never over 1), z = one over that; and w = 1: which sizes of noise the walk can find goes by how long its step really is, 0: by the step as it is set (see Found)
    float4 hereUp;      // where the camera is, as planet.xyz has it but the other way about: xyz = which way is up there (away from the planet's middle), w = how far the camera is from the middle, metres
    float4 farOff;      // x = how high the camera is over the cloud base's own radius (planet.w), metres, worked out in doubles: the one figure of where it is that is exact on a planet of any size; y = 1 on a large planet: crossings and heights go by it (see MeetsBy); z = how far the planet's average radius is UNDER its low ground, metres (0 where it is not): the game draws far ground too low by a share of that (see Stood); w = on a large planet, one over the logarithm of how many times wider the light volume's cells are at its rim than at its middle (0: the older layout, see VolPlace)
    // What the planet's own sky is made of (PlanetAir.cs, Sky.AirConstants). On the stock Earth-like planet, where our air was set by eye, these are those very figures.
    float4 airStops;    // rgb = what the clean air takes out of light, per metre at the ground in air 8 km deep, w = what the fine dust and damp all through it do
    float4 airTakes;    // rgb = how much stands overhead between a place and the sun, which is what tints sunlight, w = what the mist near the ground takes, per metre
    float4 airOver;     // rgb = how much of the clean air stands overhead, which is what the light of the whole sky goes by, w = how far this sky is from that planet's blue (0 on the stock planet: not at all): so much of the colour the air gives to what is seen through it is left out (see Evened), and so much of the rim of the haze's glow round the sun is rounded off (see HazeWay)
    float4 airAlbedo;   // rgb = how much the clean air sends on of what it stops (1 on the stock planet)
    float4 airGives;    // rgb = how bright the planet's author has his sky beside that (1), for everything besides the air itself that is lit by the sky
    float4 airMore;     // rgb = how much more the clean air sends on than it stops, with both of those in it, per metre (0 on the stock planet; under 0: less)
    float4 airDust;     // rgb = the same of the fine dust and damp
    float4 airMist;     // rgb = the same of the mist near the ground
    float4 airGlow;     // rgb = what the planet's own wide haze round the sun sends on, per metre (0: it has none), w = how tightly that is sent forward
    float4 airFar;      // rgb = the colour far cloud fades into where our own air is off and the game's is seen
    float4 roomsLit;    // x = how many grids have a map in roomRow and roomBox, for the game's lighting (PSGather); y = how much of what we draw of the planet's sky is held back, seen from far off, while the game's own air and cloud come in by as much (FarPlanets.cs): 0 none; z = how strong the sun is on the world (Sun on the world); w = how far the sun's beam under cloud goes by paper 7's rule (LightLattice.Flat)
    float4 dusty;       // dust in the air (DustAir.hlsl, DustAir.cs): x = how much of it is drawn (0 = none, and nothing of it is worked out), y = how deep the sheets blowing along the ground are, metres, z = how high the haze goes, metres, w = how far off the sheets are drawn, metres
    float4 dusty2;      // rgb = the colour dust sends light on in, times how bright it is set, w = how thick the sheets are (a scale)
    float4 localWeather; // close shadow range and cloud interior depth
    float4 ridgeFlow;    // local snow range, centre lift in plume half-heights, unused, visible plume count
    float4 dusty3;      // x = the radius of the planet's low ground, metres, which the weather's heights are over
    // The air grid's own camera, where the grid is not of this frame's (airGrid.y 2: Sky.AirRun, the row Air and haze of the PERFORMANCE page).
    float4 airRight;    // xyz = its direction to the right, w = how far to the side its view reaches, for each metre ahead
    float4 airUp;       // xyz = up, w = how far up it reaches
    float4 airBack;     // xyz = back
    float4 airFrom;     // xyz = where it stood, from where the camera is now, metres
#ifdef SMALL_GUSTS
    float4 gustSmall;   // the smallest gusts (GustsSmall.hlsli): xyz = where the camera is in their noise, metres, w = how much they add (0: there are none)
    float4 gustAlong;   // xyz = which way the wind blows, level, length 1
    float4 gustUp;      // xyz = up, as they have it
    float4 gustFoot;    // xyz = from the camera to where the sheet of rain it is in meets the ground, as the weather has the ground, metres: a sheet takes its gust from where it passes the camera's height instead
#endif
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
Texture2D<float4> WasFar : register(t16);   // kept with it, full size: x = how far off what is solid is, y = how far off the middle of the cloud and rain in front of it is (0: none)
Texture2D<float4> Kept : register(t26); // from the weather model, at each place on the map: r = how much of what falls there is snow (0 rain, 1 snow), g = how much snow lies on the ground, b = how wet the ground is
Texture2D<float4> NearGround : register(t27);   // height above nearEast.w, available snow, terrain wind gain
Texture2D<float4> Lift : register(t9);  // r = ground height, g = dry rise, b = rising air, a = relative humidity at the ground (0 to 1)
Texture2D<float2> Lit : register(t7);   // small: cloud shadow on what the game drew, for the game's own sunlight (x: the shadow where there is ground, y: 1 + eye depth / 16 on ground, zero for sky)
Texture2D<float4> RainNow : register(t23);     // small, this frame's: the rain falling under the cloud on each line, as far as whatever is solid (see PSRain): rgb = its light, a = how much it hides
Texture2D<float4> RainFar : register(t24);     // with it: rgb = lightning's light on that rain (never kept), a = how far off the middle of the rain is (0: none)
Texture2D<float4> WasRain : register(t25);     // kept, full size: the rain, built up over frames (see PSKeep)
Texture2D<float2> RainMost : register(t22);     // smaller still: the most rain anywhere near each place of RainMap (see PSRainMost)
Texture2D<float4> RainMap : register(t15);     // small: how hard it is raining round the camera at the camera's height, as drawn, and the snow blown along the ground under each place of it (see PSRainMap), for the drops seen falling to go by
Texture2D<float4> ProbeSky : register(t14);    // tiny: the light of the whole sky and the ground by direction (see PSProbe), for adding up into the light that falls on a surface
Texture2D<float4> BehindRain : register(t13);  // a copy of the finished picture, sky and cloud and all, as it is before the falling drops go over it: what they bend (RainDrops.hlsl)
Texture2D<float4> Behind : register(t11);   // small: with our own air, the air beyond the cloud on each line: rgb = its light, a = how much of what is behind it shows
Texture2D<float4> Air : register(t6);   // small: r = cloud shadow on what is seen, g = shadowed air in front of it, b = lit air in front of it
Texture3D<float4> LightVol : register(t28);    // the light volume, for each place in the weather: r = how much cloud there is between it and the sun, g = how much straight over it, b = how much the ground stands between it and the sun, 0 to 1, a = how much of the sun's light comes past the cloud, 0 to 1 (see VolShade)
Texture2D<float4> LightAbove : register(t29);   // while it is being filled: the level above the one being worked out
Texture3D<float4> AirLight : register(t30);    // the air grid, for each place in view: rgb = the light the air between the camera and there sends to the eye
Texture3D<float4> AirShows : register(t31);    // rgb = how much of what is behind that air shows through it
Texture3D<float4> AirFlash : register(t32);    // rgb = lightning's light on that air
Texture3D<float4> AirPrevLight : register(t33);    // while it is being filled: the sheet in front of the one being worked out
Texture3D<float4> AirPrevShows : register(t34);
Texture3D<float4> AirPrevFlash : register(t35);
Texture2D<float4> BlockCloud : register(t43);  // the kept cloud by blocks (see PSBlocks): for each block of pixels the walk goes through one of, the mean of the kept picture over it
Texture2D<float4> BlockUp : register(t44);     // the same of the cloud in front of what is solid
Texture2D<float4> BlockFar : register(t45);    // and how far off the nearest (r) and the furthest (g) solid thing in the block is
Texture3D<float4> Shape : register(t42);       // (only outside the game so far) the cloud's shape kept in a block of the sky, worked out once and read by the walk (see PSShapeFill): r = how much cloud, without its finest bites, g = over 0 wherever there may be any cloud at all, b = how much rain is in it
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

// The two places t where a * t * t + 2 * b * t + c comes to nothing (a over 0), the lesser first; x > y if there are none.
// The one that would be a large number less another nearly as large is found by dividing by the other instead, and loses nothing.
float2 Roots(float a, float b, float c)
{
    float inside = b * b - a * c;
    if (inside < 0.0)
        return float2(1.0, -1.0);
    float root = sqrt(inside);
    return b >= 0.0 ? float2((-b - root) / a, -c / max(b + root, 1e-6)) : float2(c / (root - b), (root - b) / a);
}

// Where a line meets a sphere round the planet, by how high the line begins over the sphere (`over`, metres; under nought
// inside it) and how it climbs (`climbs`: how far from the planet's middle it begins, times the cosine between the line
// and straight up).
//
// The plain way, in Meets below, takes the square of how far the camera is from the middle from the square of the sphere's
// radius. A number here has about seven figures. The two squares are the same in nearly all of theirs, and the little
// that is left is the whole of the answer. On a planet of 60 km that is good enough. On one of 1,000 km both squares are 280
// times larger and the answer is not: for a line that only just touches the sphere, towards the edge of the world, it was out
// by up to forty metres along the line, and by six tenths of a metre on average (a thirtieth of that on 60 km). Here the height is
// handed over as it is (farOff.x), and no large number is taken from another: one metre at the worst, five centimetres on
// average. (tools\meets-check.ps1 measures both.)
float2 MeetsBy(float climbs, float over, float radius)
{
    return Roots(1.0, climbs, over * (2.0 * radius + over));
}

// The nearer and the further place a line from the camera meets a sphere round the planet; x > y if it misses.
float2 Meets(float3 dir, float radius)
{
    // (On a large planet only. The rest keep the sum they have always had, to its last figure.)
    [branch] if (farOff.y > 0.5)
        return MeetsBy(hereUp.w * dot(hereUp.xyz, dir), farOff.x - (radius - planet.w), radius);
    float along = dot(planet.xyz, dir);
    float inside = along * along - dot(planet.xyz, planet.xyz) + radius * radius;
    if (inside < 0.0)
        return float2(1.0, -1.0);
    float root = sqrt(inside);
    return float2(along - root, along + root);
}

// How high a place is over the cloud base's own radius, metres (`p`: from the camera; `r`: how far it is from the planet's
// middle). On a large planet it is worked out from the camera's own height and how far above or below the camera the place
// is: `r` by itself goes in steps of six centimetres at 1,000 km, and near the camera those steps can be seen.
float OverBase(float3 p, float r)
{
    [branch] if (farOff.y > 0.5)
        return farOff.x + (2.0 * hereUp.w * dot(hereUp.xyz, p) + dot(p, p)) / (r + hereUp.w);
    return r - planet.w;
}

// The same, for a line from anywhere (a place from the camera).
float2 MeetsFrom(float3 origin, float3 dir, float radius)
{
    float3 middle = planet.xyz - origin;
    [branch] if (farOff.y > 0.5)
        return MeetsBy(hereUp.w * dot(hereUp.xyz, dir) + dot(origin, dir), OverBase(origin, length(middle)) - (radius - planet.w), radius);
    float along = dot(middle, dir);
    float inside = along * along - dot(middle, middle) + radius * radius;
    if (inside < 0.0)
        return float2(1.0, -1.0);
    float root = sqrt(inside);
    return float2(along - root, along + root);
}

// The far world as the game lets it down.
//
// The game draws every point of the ground that is more than 30 km off pulled towards the planet's average radius, by more
// the further off it is, up to four fifths of the way from 70 km on (see Cloud). Where that average is over the low ground the
// cloud base is moved up with it. But on most planets it is UNDER the low ground: by some 700 m on the stock Earth-like
// planet, and by some 12 km on one of 1,000 km made the same way. There all the far ground, hills and hollows alike, is
// drawn that much too low. The figure used to be held at nought, so the cloud was not let down with the ground: it stood
// far too high over the ground as drawn, and its shadow lay kilometres from where it belonged.
//
// The cloud cannot be moved down in the sum for its base, as it is moved up. The slab, the light volume and the map of where
// cloud can be all begin at the lowest a base can be, and cloud let down below that would be outside all of them. So it is
// done the other way about: each place on a line of sight is put back up, by as much as the game has let the world down
// there, before anything is asked about it. Cloud, rain, air and shadow are then worked out in the world as it stands, where
// nothing is let down, and are only seen lower.
//
// `dir`: the line of sight; `t`: how far along it the place is seen. Handed back: the line turned (and drawn out) so that the
// same `t` along it is where the place stands, from the camera. (It is the line that is put up, and not the place, so that where
// nothing is let down every sum that follows is the very one it always was: a place that had been through a choice would
// be rounded another way.) farOff.z is how far the average is under the low ground, metres: 0 where it is not, and nothing is
// then done. The game goes by how far off a point was BEFORE it was moved, and that is not how far off it is seen: the two
// differ by how steeply the line of sight goes up or down there.
float3 Stood(float3 dir, float t)
{
    [branch] if (farOff.z > 0.0 && t > 30000.0)
    {
        float3 upward = normalize(dir * t - planet.xyz);
        dir += upward * (farOff.z * clamp((t - 30000.0) / (50000.0 - farOff.z * dot(dir, upward)), 0.0, 0.8) / t);
    }

    return dir;
}

// The same for a place by itself, from the camera.
float3 StandsAt(float3 p)
{
    float off = length(p);
    return Stood(p / off, off) * off;
}

// The other way: where something that stands at a place (from the camera) is seen, let down with the ground under it.
float3 AsDrawn(float3 p)
{
    [branch] if (farOff.z > 0.0)
        p -= normalize(p - planet.xyz) * (farOff.z * clamp((length(p) - 30000.0) / 50000.0, 0.0, 0.8));
    return p;
}

// Where a line of sight meets a sphere round the planet as that sphere is SEEN, let down with the far ground (see Stood).
// Out to 30 km it is the sphere itself, and from where it has come down all the way it is a sphere that much smaller. In
// between it comes down evenly with distance along the line, and where the line meets it is still a sum of the second degree.
float2 MeetsDrawn(float3 dir, float radius)
{
    float2 met = Meets(dir, radius);
    [branch] if (farOff.z > 0.0 && met.y >= met.x && met.y > 30000.0)
    {
        float2 far = Meets(dir, radius - 0.8 * farOff.z);
        float3 p = dir * 30000.0, rel = p - planet.xyz;
        float r = length(rel), climbs = dot(dir, rel), over = OverBase(p, r) - (radius - planet.w);
        float room = 50000.0 - farOff.z * climbs / r, falls = farOff.z / room, ends = 0.8 * room;       // (how far on from 30 km it comes down over, for the whole of farOff.z; how far it comes down for each metre; and where it stops)
        float2 mid = Roots(1.0 - falls * falls, climbs + radius * falls, over * (2.0 * radius + over));
        bool comes = mid.y >= mid.x;
        if (met.x > 30000.0)
            met.x = comes && mid.x > 0.0 && mid.x < ends ? 30000.0 + mid.x : far.y >= far.x ? far.x : 1e9;
        met.y = comes && mid.y > 0.0 && mid.y < ends ? 30000.0 + mid.y : far.y;
        if (met.y < met.x)
            met = float2(1.0, -1.0);
    }

    return met;
}

//@LightRecord.hlsl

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
    [branch] if (recOn.x > 0.5)
        return RecSun(rel);
    float here;
    float through = SunAir(rel, here);
    return exp(-airTakes.rgb * tuneE.w * max(through - here, 0.0));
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
//
// (AirAllRound is for the air itself, whose own numbers already say how bright its author has made it. Everything else that
// is lit by the sky asks AllRound.)
void AirAllRound(float3 rel, out float3 fromSky, out float3 fromGround)
{
    float r = length(rel);
    float3 up = rel / r;
    float here, above;
    SunAir(rel, here);
    float through = SunAir(rel + up * tuneF.x, above);
    float3 reaches = exp(-airTakes.rgb * tuneE.w * max(through - above, 0.0));
    fromSky = reaches * (1.0 - exp(-airOver.rgb * here * min(through / max(above, 1e-5), 200.0))) * airAlbedo.rgb * 0.5;
    // (And from the air below, which high up is nearly all of it: the side of a tower looks out on the bright air along the horizon.)
    fromSky += reaches * (1.0 - exp(-airOver.rgb * max(1.0 - here, 0.0) * min(through / max(above, 1e-5), 200.0))) * airAlbedo.rgb * 0.3;
    fromGround = Sunlight(up * tuneF.y) * max(dot(up, sun.xyz), 0.0) * 0.25;
}

float AllRound(float3 rel, out float3 fromSky, out float3 fromGround)
{
    [branch] if (recOn.x > 0.5)
    {
        // (The record: what falls on a sheet that looks up, and on one that looks down.)
        float3 mean;
        float daylight = RecAmbient(rel, RecAt(rel), fromSky, fromGround, mean);
        fromSky *= airGives.rgb;
        fromGround *= airGives.rgb;
        return daylight;
    }

    AirAllRound(rel, fromSky, fromGround);
    fromSky *= airGives.rgb;
    return 1.0;
}

// What the planet's own colours change in what a stretch of air sends to the eye, for one line of sight: so much more (or
// less) for each metre at the thickness of the air there, and for each at the thickness of the mist. `airSent` and `mistSent`
// of the light straight from the sun, sent the two ways given; `airEven` and `mistEven` of the light from all round.
// The clean air and the dust of the stock Earth-like planet send on just what they stop, and all four are nothing there. They
// are added to the sums as those always were, not multiplied into them, so that its picture stays the same to the last bit.
//
// The planet's own wide haze is in it as well, if its author gave it one: a glow round the sun that the stock Earth-like
// planet has not (its haze is a needle of light, seen nowhere but in the sun's own disc). What that haze takes out of the
// light is in airStops already.
void AirColours(float towards, float blueWay, float greyWay, float thin, out float3 airSent, out float3 airEven, out float3 mistSent, out float3 mistEven)
{
    airEven = (airMore.rgb + airDust.rgb) * thin;
    airSent = (airMore.rgb * blueWay + airDust.rgb * greyWay) * thin;
    mistEven = airMist.rgb * tuneG.y;
    mistSent = mistEven * greyWay;
    [branch] if (airGlow.w > 0.0)
    {
        // (Brought in softly under sixteen times the even share: cut off there it was a disc with a hard rim about the sun.)
        float g = airGlow.w, way = (1.0 - g * g) / pow(max(1.0 + g * g - 2.0 * g * towards, 0.002), 1.5);
        airSent += airGlow.rgb * (way * 16.0 / (way + 16.0) * thin);
    }
}

// How much of the light that dust and mist send on goes the way of a line of sight, against its even share (1): most of it
// goes on nearly the way it came, which is the glow round the sun. It is cut off at twelve times, and that is a disc some
// fifteen degrees out from the sun with a rim to it. In the Earth-like planet's sky the rim is lost in the blaze, and there
// it stays as it has always been. In a dark sky, or one of another colour, it showed: so the less like that blue the planet's
// sky is, the more the rim is rounded off.
float HazeWay(float towards)
{
    float way = 0.4224 / pow(max(1.5776 - 1.52 * towards, 0.002), 1.5);
    return lerp(min(way, 12.0), way / sqrt(1.0 + way * way / 144.0), airOver.w);
}

// What a stretch of air lets through of what is seen behind it, colour by colour, made more even. The stock Earth-like
// planet's air takes the blue out first, and far cloud and ground go cream and then pink through it, as they do in life: there
// it is left as it is. The same sum on Mars takes out the red: its ground was blue grey from orbit and its far cloud lilac,
// under a tan sky. The game's own sky never colours what is behind it, it only lays its light over it, and that is how the
// planet's author saw it. So the less a planet's sky is like that blue, the more evenly its air dims what is behind it. The
// light of the air itself is not touched: that is worked out with each colour's own figure.
float3 Evened(float3 shows)
{
    return shows + (dot(shows, float3(0.3, 0.5, 0.2)) - shows) * airOver.w;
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
    float2 above = MeetsDrawn(dir, top), below = MeetsDrawn(dir, base);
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
    // Longitude is arbitrary at the pole. Keep atan2(0, 0) out of the texture coordinates.
    float x = abs(spot.x) + abs(spot.z) < 1e-9 ? 1.0 : spot.x;
    return float2(atan2(spot.z, x) / 6.2831853 + 0.5, 0.5 - asin(clamp(spot.y, -1.0, 1.0)) / 3.1415927);
}

// Whether the walk's steps are short enough at a distance to find noise of a size (cellFill.y: how strictly; 0: not
// asked, always). A step of the walk gets longer the further off it is. Noise whose lumps are smaller than a step is
// not seen by the walk as shapes at all: each line of sight lands in a lump or between two by chance, a different way
// every frame, and the thin edge of a cloud, which is all such noise, came out as a crawling stipple that no building up
// over frames could settle. So a size of noise has its shapes in full only where a step is no longer than one of its
// lumps, and none of them where a step is two lumps long.
//
// What is left then is not nothing but the noise's middling value, the same everywhere: the cloud is cut back by as
// much as the noise cuts it on the whole, evenly. So far cloud is as big as it is near to, with a plainer edge that
// keeps still. (This is what reading a blurred copy of the noise would give.)
//
// (stepHere: how long a step the walk takes where it is now, in metres; 0 where nothing is being walked. The step as it is
// set is not always the step taken: a line with more cloud ahead of it than it may have steps for is given longer ones, and
// a line through a thin layer shorter ones. On a planet many times the stock one's size nearly every long line is of the
// first kind, and the rule went on asking for lumps its steps were many times too long to find. Away from the stock planet
// it goes by the step taken (scaled3.w); on the stock planet by the step as set, so that what is drawn there stays as it was.)
static float stepHere = 0.0;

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

//@Gusts.hlsli
#ifdef SMALL_GUSTS
//@GustsSmall.hlsli
#endif

// Fine detail belongs to the lifted material, independent of wind speed.
float DriftBillow(float3 p)
{
#ifdef SMALL_GUSTS
    // The larger billows are the small gusts themselves: snow and dust go up in puffs where the wind gets hold of them. (As the wind was asked for at this very place just before.)
    [branch] if (gustSmall.w > 0.0)
    {
        float share = saturate(gustSmall.w / 0.475), large = wsPocket;
        [branch] if (share < 1.0)
            large = lerp(WsGustNoise(p / 16.0, 256u), wsPocket, share);
        // (A little less of it: where the puffs stand in the gusts that raise them, more would fly on the whole than before.)
        return 0.62 * (large - 0.08 * share) + 0.38 * WsGustNoise(p / 4.0, 1024u);
    }
#endif
    return 0.62 * WsGustNoise(p / 16.0, 256u) + 0.38 * WsGustNoise(p / 4.0, 1024u);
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
    return lerp(WsGustHash(float3(whole, seed, lane), 4096u), WsGustHash(float3(whole + 1.0, seed, lane), 4096u), part) - 0.5;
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
            float begins = 0.1 + 0.62 * WsGustHash(float3(fork, seed, 3.0), 4096u);
            if (down <= begins)
                continue;

            float turn = 6.2831853 * WsGustHash(float3(fork, seed, 5.0), 4096u);
            float3 goes = ab * (0.16 + 0.2 * WsGustHash(float3(fork, seed, 7.0), 4096u))
                + (side * cos(turn) + other * sin(turn)) * (span * (0.12 + 0.16 * WsGustHash(float3(fork, seed, 9.0), 4096u)));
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
// (`snow`: how much of what falls there is snow, 0 to 1. Snow has its own settings for the edge and the cores.)
// ---- The cells that towers grow from ----
//
// A tower is a body of air going up from one place. Those places are laid out here: a grid round the planet, with one
// place somewhere in each square of it, always the same place. Each asks the weather how hard the air is rising where
// it is, and by that it has a tower or none, and how tall and how wide. Each has a life of its own: it grows, stands,
// and sinks again, out of step with its neighbours, and is carried a little way downwind as it does. All of that is
// worked out once a frame for every place of the grid, into a small picture (PSCells), and read from it here.
//
// (Towers used to be whatever part of a rising place a drifting pattern of noise stood above a set level: no one of
// them was a thing of its own, they joined and parted as the noise drifted, and their outline was the noise's.)

// Three numbers from 0 to 1 that belong to a square of the grid, always the same ones.
//@CloudSky.hlsl

// The place (from the camera) of somewhere in the block.
float3 ShapeSpot(float3 at)
{
    float2 across = (at.xy - 0.5) * 2.0 * shapeMid.w;
    float3 way = normalize(shapeMid.xyz * planet.w + shapeEast.xyz * across.x + shapeNorth.xyz * across.y);
    return way * (planet.w + at.z * shapeEast.w) + planet.xyz;
}

// One sheet of the block. For each cell: how much cloud there is at its middle (r; without the finest bites, which the
// walk puts in for itself where it is in cloud), the rain in it (b), and whether there may be any cloud anywhere in the
// cell: g for a line of sight at any distance, a for one near enough that the walk's steps find all of the cloud's second
// size of noise (how much of that noise is worked out goes by how far off the camera is; near by, the gaps it cuts are
// gaps for certain, and further off they may be partly filled). Each is asked at the cell's middle and its eight
// corners, and the most of the nine kept. Read between cells, the answer is over 0 wherever any cell round about has
// cloud: it may say cloud where there is none (the walk then looks closely and finds none), never none where there is
// cloud. (Good only out to where that noise begins to be left out altogether: the walk does not read the block beyond.)
float4 PSShapeFill(VOut i) : SV_Target
{
    float3 at = float3(i.uv, shapeFill.w);
    float thick = 0.0, rainy = 0.0, any = 0.0, anyNear = 0.0;
    [loop] for (int n = 0; n < 9; n++)
    {
        float3 by = n == 8 ? 0.0 : (float3(n & 1, (n >> 1) & 1, (n >> 2) & 1) - 0.5) * shapeFill.xyz;
        float h2, r2, o2;
        // (From any distance: see where the cloud is asked from a distance under 0.)
        any = max(any, Cloud(ShapeSpot(at + by), false, -1.0, h2, r2, o2));
        // (And from near by, where all of that noise is found: its gaps are then gaps for certain.)
        float near = Cloud(ShapeSpot(at + by), false, 0.0, h2, r2, o2);
        anyNear = max(anyNear, near);
        if (n == 8)
        {
            thick = near;
            rainy = r2;
        }
    }

    return float4(thick, any > 0.002 ? max(any, 0.02) : 0.0, rainy, anyNear > 0.002 ? max(anyNear, 0.02) : 0.0);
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
    // (With the sun more than about forty-five degrees up, no ground throws a shadow far enough to matter here. It used
    // to be left out from twenty-seven degrees: a mountain a kilometre and a half high still throws its shadow three
    // kilometres then, through the rain and the haze beside it, and none was drawn.)
    if (dot(rel, sun.xyz) > 0.7 * length(rel))
        return 0.0;

    // (Forty kilometres and the two hundred metres of the first look are a 60 km planet's. They are the same share of any
    // planet (scaled.w): the map's cells are, so the looks fall on the same cells of the map whatever the planet's size.
    // `reach` and `gone` are kept in the 60 km planet's metres, as plain numbers the compiler works out once as it always
    // has, and the size of the planet is put on where they are used: on the way to the sun, and on how much softer a far
    // ridge's shadow is. Worked the other way, with the first look itself made longer, the 60 km planet's own shadows
    // came out different in the last place. The two allowances in height, 120 m and 300 m, go with the planet less
    // steeply (scaled2.y): made the same share of the planet, on a 1,000 km one they shaded all the cloud within four
    // kilometres of flat ground.)
    float3 sunward = sun.xyz * scaled.w;
    float further = pow(200.0, 1.0 / looks);        // so that the last look is forty kilometres off whatever their number
    // (The edge of the shadow is soft, and softer the further off the ridge that throws it: the
    // map is too coarse to say just where a far ridge's top is, and a hard edge from it, asked
    // for from a slightly different place in every pixel, came out as a scatter of dark specks.)
    float blocked = 0.0, reach = 200.0, gone = 0.0, allowed = 120.0 * scaled2.y, softest = 300.0 * scaled2.y;
    // (Fog lies on the ground, and a valley can be lower than the map has it. So a place low down is asked about from as far over the ground there as the two allowances reach: with the sun
    // lower than forty-five degrees level ground threw a shadow on everything within 270 m of itself, and in fog by day it was as dark as at dusk.)
    float from0 = length(rel);
    q += rel / from0 * max(Lift.SampleLevel(Round, MapPlace(rel / from0), 0.0).r * rise.x + allowed + 0.5 * softest - (from0 - tuneF.y), 0.0);
    [loop] for (int j = 0; j < looks; j++)
    {
        gone += reach * (further - 1.0);
        q += sunward * reach * (further - 1.0);
        rel = q - planet.xyz;
        float r = length(rel);
        float ground = Lift.SampleLevel(Round, MapPlace(rel / r), 0.0).r * rise.x + allowed;
        blocked = max(blocked, saturate((ground - (r - tuneF.y)) / (softest + gone * 0.08 * scaled.w) + 0.5));
        if (blocked > 0.99)
            break;
        reach *= further;
    }

    return blocked;
}

// The other way about from Passes, below: how thick the cloud is that so much light comes through.
float Thickness(float passed)
{
    return (1.0 / max(passed, 0.01) - 1.0) / 0.144;
}

// The light volume. How much cloud there is between a place and the sun is wanted everywhere: at every step of the walk
// through the cloud, in the air, in the rain, in snow blown along the ground, on the ground itself. Each of those used to
// find it for itself, by looking at the cloud at so many places along the line to the sun, every time: most of what a step
// in cloud cost, and each with its own number of looks, so that no two of them quite agreed about where the shadow was.
//
// It is now worked out once, for every place in a coarse grid that fills the weather all round the camera, and kept in a
// picture with depth (LightVol). Anything that wants to know reads it there, blended smoothly between the grid's places:
// one reading, and the same answer for all of them.
//
// The grid is laid out round the place on the cloud base straight over (or under) the camera. Across, a cell is some
// tens of metres wide there and wider the further out, in proportion: it reaches as far as cloud can be seen at all, and
// most of its cells are spent near by. Up and down it goes from the cloud base to the top of the weather, in levels that
// are close together low down, where most of the cloud is, and further apart higher up. It is fixed to the planet, not to
// the camera, and is laid out afresh only when the camera has gone some way: so it does not swim as the camera moves.
//
// Under the cloud base there is no cloud: a place there is in the shadow of wherever the line from it to the sun comes up
// through the base, and is read there.
static const float VolEdge = 0.96;      // (how much of the picture's width the grid takes up: the rest is a margin)
static const float VolBow = 0.6;        // (how much closer together the low levels are: 1 = evenly spaced)

// Where in the light volume a place is (`rel`: from the planet's middle). `inside`: 0 if it is further out than the grid reaches.
float3 VolPlace(float3 rel, out float inside)
{
    float r = length(rel);
    float3 n = rel / r;
    float2 flat = float2(dot(n, volEast.xyz), dot(n, volNorth.xyz));
    float sine = length(flat);
    float along = atan2(sine, dot(n, volUp.xyz)) * planet.w;
    float rho = along / (along + volEast.w) * (1.0 + volEast.w / volUp.w);
    // (On a large planet the cells widen by the same share from each to the next, all the way out. Laid out as above they
    // widen faster and faster: there the volume has to reach hundreds of kilometres, and two thirds of the way out a cell
    // was already wider than the cloud in it. See VolumeRun.)
    [branch] if (farOff.w > 0.0)
        rho = log(1.0 + along / volEast.w) * farOff.w;
    inside = rho < 1.0 ? 1.0 : 0.0;
    float2 uv = 0.5 + 0.5 * VolEdge * min(rho, 1.0) * flat / max(sine, 1e-6);
    float h = saturate((r - planet.w) / (more.x + sunGives.w));
    return float3(uv, (pow(h, VolBow) * (volFill.y - 1.0) + 0.5) / volFill.y);
}

// How much cloud is between a place (from the camera) and the sun, read from the light volume: the same measure as ShadeAt
// gives. Less than nothing if the place is further out than the volume reaches (and the asker must find it another way).
// `laid`: it is wanted for the shadow on the ground. That is made from how much LIGHT comes past the cloud (PSVolume keeps it
// in a), and not from how much cloud there is (r). Between one place of the grid in the open and the next
// under a thick cloud, the mean of the two amounts of cloud is still a thick cloud, and dark: so every shadow was dark for a
// whole cell further out than it should be, all round. Near the camera that is nothing. But far out a cell is a kilometre or
// two wide, and the shadows of small clouds there came out a third to a half too large. The mean of the light is what is wanted.
// (On every planet: it was on large ones only at first, and from high over the stock planet broken cloud threw shadows a
// quarter to two fifths too dark.)
float VolShade(float3 p, bool laid)
{
    float3 rel = p - planet.xyz;
    float r = length(rel);
    float high = dot(rel, sun.xyz) / r;
    if (high < 0.02 || r >= planet.w + more.x + sunGives.w)
        return 0.0;
    if (r < planet.w)
        rel += sun.xyz * MeetsFrom(p, sun.xyz, planet.w).y;
    float inside;
    float3 at = VolPlace(rel, inside);
    if (inside < 0.5)
        return -1.0;
    float4 kept = LightVol.SampleLevel(Smooth, at, 0);
    float thick = kept.r * ground.w;
    [branch] if (laid)
        thick = Thickness(kept.a);
    return thick * saturate(high * 8.0);
}

float VolShade(float3 p)
{
    return VolShade(p, false);
}

// All that the light volume holds for a place in the weather (`rel`: from the planet's middle), as it is kept: r = the
// cloud between it and the sun and g = the cloud straight over it (both to be multiplied by how dense cloud is set to be,
// ground.w), b = how much the ground stands between it and the sun (as Ridge has it). (a is for the ground alone: see
// VolShade.) `inside`: 0 if the volume does not reach that far.
float4 VolRead(float3 rel, out float inside)
{
    float3 at = VolPlace(rel, inside);
    return LightVol.SampleLevel(Smooth, at, 0);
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
    // (From the light volume where there is one, unless the very finest of the cloud's shape is wanted, which it does not hold.)
    if ((!whole || volFill.w > 0.5) && volNorth.w > 0.5)
    {
        float kept = VolShade(p, whole);
        if (kept >= 0.0)
            return kept;
    }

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
        LookWide = all * 2.0 * along / samples;      // (the stretch of the line that this look stands for)
        LookRise = LookWide * abs(high);
        sum += Cloud(q, whole, length(q), h, rainy, open) * (1.0 + 1.2 * rainy) * (2.0 * along / samples);
    }

    LookWide = 0.0;
    LookRise = 0.0;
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
    // (The new cloud takes light as soon as real cloud does, three times and more as soon as the old: the same cloud measures so much thicker, and lets as much through as it did.)
    return 1.0 / (1.0 + 0.144 * thick);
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
float VolumeSun(float3 p, bool filterEdges)
{
    // (Each of the game's shadow maps covers a box of the world. What a map says counts for less and less towards the
    // sides of its box, and the next wider map, or past the widest the open sun, is taken for the rest. A map used to be
    // believed whole, right up to the side of its box, and nothing believed past it: so in thick mist or falling snow
    // the end of the shadow maps was a flat wall across the air, shadowed on this side and sunlit on that.)
    float lit = 1.0, left = 1.0;
    [loop] for (int n = 0; n < min(CascadeCount, 8); n++)
    {
        if ((ValidCascades & (1u << n)) == 0)
            continue;
        float4 at = mul(float4(p, 1.0), CascadeMatrix[n]);
        float3 place = at.xyz / at.w;
        if (all(place == saturate(place)))
        {
            float2 side = min(place.xy, 1.0 - place.xy);
            // (The box is some forty kilometres deep, whatever its width: the game draws it so far towards the sun. The ends of
            // its depth are faded over a twelfth of its WIDTH, therefore. Over a twelfth of the depth the maps close by counted for
            // next to nothing with the view towards the sun, where the camera is at the box's far end: the shade of a roof
            // came from the maps of far country, in squares of 7 and 38 metres, and light shone through the roof between them.)
            float deep = length(CascadeMatrix[n]._11_21_31) / max(length(CascadeMatrix[n]._13_23_33), 1e-12);
            float counts = saturate(min(side.x, side.y) * 8.0) * saturate(min(place.z, 1.0 - place.z) * deep * 12.0);
            // Compare depths before filtering visibility, so foreground rocks do not
            // interpolate their depth into unrelated terrain behind them.
            float here;
            if (filterEdges)
            {
                float4 hits = step(place.z, Maps.GatherRed(Exact, float3(place.xy, n)));
                uint width, height, slices;
                Maps.GetDimensions(width, height, slices);
                float2 f = frac(place.xy * float2(width, height) - 0.5);
                here = lerp(lerp(hits.w, hits.z, f.x), lerp(hits.x, hits.y, f.x), f.y);
            }
            else
                here = place.z <= Maps.SampleLevel(Exact, float3(place.xy, n), 0) ? 1.0 : 0.0;
            lit -= left * counts * (1.0 - here);
            left *= 1.0 - counts;
            if (left < 0.01)
                break;
        }
    }

    return lit;
}

float SunReaches(float3 p) { return VolumeSun(p, false); }

// Shared visibility in the existing medium. Only direct sunlight sees the
// caster. Query the current cascades at the sample itself, without baking
// moving grids into a volume a frame behind the viewer.
float LocalWeight(float t)
{
    return localWeather.x > 0.0 ? 1.0 - smoothstep(0.36, 1.0, t / max(localWeather.x, 1.0)) : 0.0;
}

float WeatherSun(float3 p, float t, float3 dir, float span)
{
    float focus = LocalWeight(t);
    [branch] if (focus <= 0.0)
        return SunReaches(p);
    // Resolve up to three positions in an occupied interval. Keep the
    // flanking samples inside the segment, including a clipped last step.
    float reach = min(2.5, min(t, span * 0.32)) * focus;
    float lit = 0.0;
    int taps = reach > 0.08 ? 3 : 1;
    [loop] for (int i = 0; i < taps; ++i)
        lit += VolumeSun(p + dir * (reach * (i == 0 ? 0 : i == 1 ? -1 : 1)), true)
            * (taps == 1 ? 1.0 : (i == 0 ? 0.5 : 0.25));
    return lit;
}

// Weight indirect light by actual cloud depth. The variation travels with
// the gust field, with no frame counter, speed multiplier or global flash.
float InteriorFill(float3 p, float t, float deep, float density, float over, float direct)
{
    float mix = LocalWeight(t) * localWeather.y;
    [branch] if (mix <= 0.0 || deep <= 0.0 || density <= 0.0)
        return 1.0;
    float pocket = WsGustNoise((p + herePos.xyz - gusty.xyz) / 64.0, 64u);
    float lid = 1.0 - exp(-max(over, 0.0) * 0.55);
    float mass = smoothstep(0.0, 42.0, deep) * saturate(density * 1.6);
    float enclosed = mass * (0.30 + 0.70 * lid) * (1.0 - 0.75 * saturate(direct));
    return exp2(-mix * enclosed * (0.45 + 1.05 * smoothstep(0.24, 0.76, pocket)));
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
// (How much of what RainIn last found falling was snow, 0 to 1: for whoever asked, to light it as snow.)
static float snowHere = 0.0;

// What falls from a cloud is falling inside the cloud as well: it forms there, through the lower third or so of the cloud's
// depth, and comes out of the base at its full strength. The curtain that is DRAWN begins at the base, since the cloud
// hides what is above that. But what is asked about the camera's own place and the places round it (whether there are
// drops or flakes to be seen falling here, and how hard it is coming down on things) has to be right inside the cloud
// too: on a mountain the camera is in the cloud more often than under it, and there it was dry, with nothing falling,
// in the middle of a snowstorm. `rainNearToo`: set by whoever is asking for that. `rainRamp`: what RainSetsOut found.
static bool rainNearToo = false;
static float rainRamp = 0.0;
// (The curtain that is drawn is at its full strength from the base level down. It used to come in gradually over the
// hundred and fifty metres under that, which left a gap of clear air between a cloud and its curtain.)
// `rainAbove`: how far above the base level the place asked about is (0 below it).
static float rainAbove = 0.0;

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
// The first part of RainIn: how hard it is raining out of the cloud that the drops at a place set out from (0 to 1; none,
// above the cloud base), with where that is (`from`), how far below the base the place is (`fallen`), how much the drops
// dry up on the way down (`dries`), and how much of what falls is snow (`snow`).
//@CloudRain.hlsl
//@LightUnder.hlsl
//@LightBodies.hlsl

// How much rain or snow is in the air at a place, roughly: as RainIn has it, but without asking the cloud as drawn and
// without the gusts' sheets, and with snow already counted as thicker than rain. For the shadow a curtain throws on itself.
float RainRough(float3 rel, float t)
{
    float3 from;
    float fallen, dries, snow;
    float3 landing;
    float rate = RainSetsOut(rel, t, from, fallen, dries, snow, landing);
    if (rate <= 0.0)
        return 0.0;

    return rate * 1.2e-3 * tall.y * rainRamp * exp(-fallen * dries / 400.0 * scaled3.z) * lerp(1.0, trust2.x, snow);
}

float RainIn(float3 rel, float t, float pace, float3 along)
{
    float3 from;
    float fallen, dries;
    float3 landing;
    float rate = RainSetsOut(rel, t, from, fallen, dries, snowHere, landing);
    if (rate <= 0.0)
        return 0.0;

    // Rain falls out of cloud that is there to be seen, and out of nothing else. Rains goes by
    // the weather's map and the pattern of the cells, which say where a shower belongs; the cloud
    // as it is drawn has been bitten into and broken up after that, and a shower placed by the
    // map alone came down through the gaps as well: in the clear middle of a ring of towers,
    // beside a cloud and not under it. So the cloud itself is asked, as drawn with all its
    // edges, low in it over where the drops set out: no cloud there, no rain from there.
    // (The new cloud's rain goes by the cells that are drawn, and its rule has that in it already: see Rains in CloudSky.hlsl.
    // The processor's has it too, so that what is seen falling, heard, and left on the ground is the same rain.)

    float ramp = rainRamp;      // (kept here: the looks at the cloud below ask nothing of the rain, but it is as well not to count on that)
    float rain = rate * 1.2e-3 * tall.y * ramp * exp(-fallen * dries / 400.0 * scaled3.z);

    // Every height in a slanted rain sheet samples the gust at its foot.
    float ripples = gusty.w * lerp(lasts.z, snowy.z, snowHere) * saturate(2.0 - pace / 80.0);
    if (ripples > 0.001)
    {
        // (Taken at places all along the step, no more than sixteen metres apart, and the mean used. A step of the walk
        // close to the camera is as long as it is set, ninety metres as it stands, and the sheets are thirty and a hundred and
        // thirty metres from one to the next: looked for at one place in a step, a sheet was caught whole or missed by where the
        // step happened to fall, which is different in every pixel and every frame. Standing beside a curtain of rain it
        // boiled. The mean over the step is what the step really holds, and is the same wherever the step falls.)
        int places = (int)clamp(ceil(length(along) / 16.0), 1.0, 6.0);
        float signal = 0.0;
        float3 set = landing + planet.xyz + herePos.xyz - gusty.xyz;
        float3 up = normalize(rel);
        float3 across = along - up * dot(along, up);
#ifdef SMALL_GUSTS
        set -= gustFoot.xyz;       // (nothing with the small gusts off)
        [loop] for (int g = 0; g < places; g++)
            signal += WsGustLarge(set + across * ((g + 0.5) / places - 0.5));
        // (The smallest gusts close by, where a step is about as long as a pocket; their mean from 220 m on, where many pockets lie behind one another in a line of sight and
        // nothing is to be seen of them. By the distance and not by the step, whose last one before a wall is short. The map of the rain round the camera has them everywhere: its pace is 1.)
        // (Once for a step, on the mean of the larger ones: asked for with each of them it made this pass a tenth dearer.)
        float fine = pace == 1.0 ? 1.0 : saturate(1.0 - t * t / 48400.0) * saturate(2.0 - pace / 40.0);
        [branch] if (gustSmall.w > 0.0 && fine > 0.004)
            signal = places * WsGustPut(signal / places, set, fine);
#else
        [loop] for (int s = 0; s < places; s++)
            signal += WsGustSignal(set + across * ((s + 0.5) / places - 0.5));
#endif
        rain *= max(1.0 + ripples * 1.6 * signal / places, 0.0);
    }

    return rain;
}

// How much of the light from all round (the sky above, the lit ground below) reaches the air at a place under the cloud:
// all of it under an open sky, a good deal less under a thick overcast. By the cloud on the weather's map over the place,
// counted as the game's own light near the camera is counted (WeatherState.Overcast: nothing up to about a third cover,
// full from about four fifths), and by the same setting (Overcast dimming). Above the cloud base the sky is open.
//
// (The air and the rain were lit by the whole sky as if it were clear, wherever they were. Under a dark overcast the haze
// in front of a far mountain was as bright as on a fine day: the mountain stood out pale and glowing against the cloud
// behind it, lit by a sky that was not there.)
// (UnderCloud and UnderBase: in CloudRain.hlsl)

// Only the ground mist follows humidity. Keep its placement identical in the air grid and the direct walk.
float GroundMist(float3 way, float damp)
{
    if (tuneG.y <= 0.01)
        return damp;
    float contrast = eyes.w > 0.5 ? eyes.w - 1.0 : 1.0;
    if (contrast > 0.0)
    {
        float wet = saturate((AirDamp(way) - 0.3) / 0.65);
        damp *= pow(max(wet, 1e-4), 2.0 * contrast);
    }

    // Optional drifting banks modulate the same layer.
    if (hazy.x > 0.001)
    {
        float turned = sun.w * (6.2831853 / 64.0);
        float3 under = way * (tuneF.y * scaled2.x) + float3(0.13, 0.57, 0.31) + float3(cos(turned), sin(turned), cos(turned * 2.0)) * 0.3;
        float4 slow = Puff.SampleLevel(Tile, under, 0);
        float banks = saturate((slow.r * 0.6 + slow.a * 0.4 - 0.3) * 2.6);
        damp *= lerp(1.0, banks * banks * 2.0, hazy.x);
    }
    return damp;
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

    float thin = 8000.0 / tuneF.x * tuneE.z;                        // a small planet's thin skin of air made up for
    float3 blue = airStops.rgb * thin;                              // what clean air scatters, per metre at the ground (blue, that is, on an Earth-like planet)
    float grey = airStops.w * thin;                                 // what dust and damp scatter, all colours alike
    float mist = airTakes.w * tuneG.y;                              // and more of it close to the ground

    float towards = dot(dir, sun.xyz);
    float blueWay = 0.75 * (1.0 + towards * towards);
    float greyWay = HazeWay(towards);
    // The same sun as lights the cloud and the ground. The quarter is not a setting: the two ways
    // of scattering above are written as four pi times the share of light sent each way, and a white
    // surface in sunlight that reads 1 is being given pi, so pi over four pi of it is what air sends on.
    float3 strength = tuneG.x * 0.25 * sunGives.rgb;
    float rays = saturate(tuneE.y), raysOver = max(tuneE.y, 1.0);
    float3 airSent, airEven, mistSent, mistEven;
    AirColours(towards, blueWay, greyWay * raysOver, thin, airSent, airEven, mistSent, mistEven);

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
    float overhead = SunPast(Shade(float3(0.0, 0.0, 0.0), 3)), overHalf = overhead, overEnd = overhead;
    if (rays > 0.001 && begin < 1.0 && close > 50.0)
    {
        overHalf = SunPast(ShadeAt(dir * (close * 0.5), 2, false, 0.3));
        overEnd = SunPast(ShadeAt(dir * close, 2, false, 0.7));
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

        float3 p = Stood(dir, t) * t, rel = p - planet.xyz;
        float r = length(rel), height = max(r - tuneF.y, 0.0);

        // How thick the air and the mist are over this step: the true average from one end of the
        // step to the other, not what they are at one place in it. Mist lies in a thin layer on
        // the ground, and a step of a line coming down on it from above is often longer than the
        // layer is deep: going by one place in the step, the mist was missed altogether (so it
        // vanished from the ground near by as soon as the camera rose a little above it) or
        // counted for the whole step.
        float low0 = max(length(Stood(dir, t0) * t0 - planet.xyz) - tuneF.y, 0.0), low1 = max(length(Stood(dir, t1) * t1 - planet.xyz) - tuneF.y, 0.0);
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
        float lit = (near ? (tuneC.w > 0.5 ? WeatherSun(p, t, dir, 0.0) : 1.0) * overNear : SunPast(ShadeAt(p, 2, false, frac(0.5 + n * 0.618)))) * (1.0 - Ridge(p, 6));
        lit = 1.0 - (1.0 - lit) * rays;

        damp = GroundMist(rel / r, damp);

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
                rain += RainIn(Stood(dir, tr) * tr - planet.xyz, tr, pace / looks, float3(0.0, 0.0, 0.0));
            }
            rain /= looks;
        }

        // The mist and dust are what a shaft of light shows up in. Shafts set past 1 are pushed
        // further than life by having the sunlit mist and dust send on more of the sun's light
        // towards the eye: the beams are brighter. Nothing is taken from the air in shadow and
        // there is no more or less mist than before; only the lit part of it is brighter.
        float3 scatter = (grey * thick + mist * damp + rain) * greyWay * raysOver + airSent * thick + mistSent * damp;
        float3 stops = blue * thick + (grey * thick + mist * damp + rain) * 1.1;
        // Light the air sends on a second time: what comes at it from all round (the sky above, the lit
        // ground below), sent on evenly. (Twice their sum is their mean over all directions, in the measure `strength` is in.)
        float3 glow = ((Sunlight(rel) * scatter + SunOnBlue(rel) * (blue * thick * blueWay)) * lit + AirLitEvenly(rel, Map.SampleLevel(Round, MapPlace(rel / r), mapFine.x).r) * (blue * thick + grey * thick + mist * damp + rain + airEven * thick + mistEven * damp)) * strength;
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

// 0. The rain falling under the cloud, walked by itself, on a small picture of its own.
//
// Rain is not cloud. Cloud is far off, up in the sky, behind everything solid, in big soft shapes: it can be walked in
// long steps, and its picture kept and built up over a great many frames by where the middle of it is. Rain comes down
// to the ground at the camera's feet, in front of hills and ships, in sheets a few tens of metres through. For a while
// it was walked with the cloud, in the same steps and into the same picture, and nearly every fault of that time came of
// it: the cloud's walk had to be carried on past whatever was solid and a second picture kept of what lay in front,
// which showed hills through the cloud and left ghosts; steps of ninety metres made a sheet boil; and a picture built up
// over sixty frames smeared it.
//
// So here it is walked on its own: from the camera (or from where the line comes down under the highest any cloud base
// can be) to whatever is solid on the line, or the ground, or where the line goes up out through that height; in short
// steps close by, longer in proportion further off; and it is kept over frames by itself, briefly (PSKeep). What rain
// there is at a place is still the one sum everything goes by (RainIn): it falls only from cloud that is drawn, trails
// behind it with the wind, and comes in sheets with the gusts.
// ---- The air grid ----
//
// The air used to be walked on every line of sight, forty steps or more of it, each starting a different part of a step
// in so that shadow in the air came out soft: which made the air grainy, and the grain had then to be built up over
// frames and joined across the outlines of things, where it showed. But air is smooth. What it sends to the eye changes
// slowly from one line to the next and along a line; only the shadows in it have edges, and those are soft.
//
// So the air is now worked out once a frame for a coarse grid that fills the view: so many places across and down the
// screen, and so many sheets going away from the camera, close together near by and further apart far off (as the steps
// of the walk were). Each sheet is the one in front of it and the stretch of air between: so the grid holds, for every
// place in view, all the air between the camera and there. A line of sight reads it at the distance it ends at, blended
// smoothly between the grid's places. The same sums as the walk did, stretch for stretch; every stretch is at the same
// place in every frame, so there is no grain in it at all, and nothing to build up.
//
// It takes its shadow from the light volume, as the cloud and the rain do: one record of where the sun reaches.

// How far out from the planet's middle the air is counted.
float AirTop()
{
    return tuneF.y + max(tuneF.x, tuneG.y > 0.01 ? airy.y : 0.0) * 8.0;
}

// One stretch of air on a line of sight, from `t0` to `t1` along it (looked at `at` of the way along, 0 to 1): the light
// it sends to the eye, lightning's light on it, and how much of what is behind it passes. As a step of AirWalk has it.
void AirPiece(float3 dir, float t0, float t1, float at, out float3 given, out float3 givenFlash, out float3 passes)
{
    float thin = 8000.0 / tuneF.x * tuneE.z;
    float3 blue = airStops.rgb * thin;
    float grey = airStops.w * thin;
    float mist = airTakes.w * tuneG.y;
    float towards = dot(dir, sun.xyz);
    float blueWay = 0.75 * (1.0 + towards * towards);
    float greyWay = HazeWay(towards);
    float3 strength = tuneG.x * 0.25 * sunGives.rgb;
    float rays = saturate(tuneE.y), raysOver = max(tuneE.y, 1.0);
    float3 airSent, airEven, mistSent, mistEven;
    AirColours(towards, blueWay, greyWay * raysOver, thin, airSent, airEven, mistSent, mistEven);

    float t = lerp(t0, t1, at), pace = t1 - t0;
    float3 p = Stood(dir, t) * t, rel = p - planet.xyz;
    float r = length(rel);
    float low0 = max(length(Stood(dir, t0) * t0 - planet.xyz) - tuneF.y, 0.0), low1 = max(length(Stood(dir, t1) * t1 - planet.xyz) - tuneF.y, 0.0);
    float thick = Layer(low0, low1, tuneF.x), damp = Layer(low0, low1, airy.y);
    float sharp = eyes.z > 0.01 ? eyes.z : 1.0;
    if (abs(sharp - 1.0) > 0.02)
        damp = (exp(-pow(low0 / airy.y, sharp)) + 4.0 * exp(-pow((low0 + low1) * 0.5 / airy.y, sharp)) + exp(-pow(low1 / airy.y, sharp))) / 6.0;

    float level = 1.0 - abs(dot(dir, rel) / r);
    float counts = lerp(1.0 / airy.x, 1.0, level * level);
    thick *= counts;
    damp *= counts;

    // (Whether the sun reaches the place: past the cloud, from the light volume; past ships and hills near by, from the
    // game's own shadow maps; past far ridges, from the map of the ground.)
    float lit = (recOn.w > 0.5 ? SunBeam(p) : Passes(max(VolShade(p), 0.0))) * (1.0 - Ridge(p, 6));
    // (The game's shadow maps end there. They go out over the last of the way, or there was a step where the map of the ground has to go on by itself.)
    if (tuneC.w > 0.5 && t < 1500.0)
        lit *= lerp(1.0, WeatherSun(p, t, dir, 0.0), saturate((1500.0 - t) / 400.0));
    lit = 1.0 - (1.0 - lit) * rays;

    damp = GroundMist(rel / r, damp);

    float3 scatter = (grey * thick + mist * damp) * greyWay * raysOver + airSent * thick + mistSent * damp;
    float3 stops = blue * thick + (grey * thick + mist * damp) * 1.1;
    float3 glow = ((Sunlight(rel) * scatter + SunOnBlue(rel) * (blue * thick * blueWay)) * lit + AirLitEvenly(rel, Map.SampleLevel(Round, MapPlace(rel / r), mapFine.x).r) * (blue * thick + grey * thick + mist * damp + airEven * thick + mistEven * damp)) * strength;
    float3 struck = 0.0;
    if (flashAt[0].w + flashAt[1].w > 0.0)
        struck = Flashes(p) * ((grey * thick + mist * damp) * (tuneG.x * 0.75));

    passes = exp(-stops * pace);
    given = glow * (1.0 - passes) / max(stops, 1e-9);
    givenFlash = struck * (1.0 - passes) / max(stops, 1e-9);
}

// Where in the grid a place `far` along the line through `uv` stands. The grid is made for the camera as it is, and that is `uv` itself; or, worked out
// less often, for where it stood and which way it looked some frames ago, and then the place is looked for as it was seen from there. (Not nearer
// than thirty metres: there is no air to speak of before that, and what the camera has gone since would turn the line about.)
float2 AirPlace(float2 uv, float far)
{
    [branch] if (airGrid.y < 1.5)
        return uv;
    float3 inView = float3((uv.x * 2.0 - 1.0) * lens.x, (1.0 - uv.y * 2.0) * lens.y, -1.0);
    float3 p = normalize(right.xyz * inView.x + up.xyz * inView.y + back.xyz * inView.z) * max(far, 30.0) - airFrom.xyz;
    float ahead = -dot(p, airBack.xyz);
    return ahead > 0.1 ? float2(dot(p, airRight.xyz) / airRight.w, -dot(p, airUp.xyz) / airUp.w) / ahead * 0.5 + 0.5 : uv;
}

// What the grid has for a place on the screen, `u` of the way along its line's air (as the sheets are spaced: 0 to 1), `far` metres off.
void AirRead(float2 uv, float u, float far, out float3 light, out float3 shows, out float3 flash)
{
    float f = u * airGrid.z, first = saturate(f);
    float3 at = float3(AirPlace(uv, far), (max(f, 1.0) - 0.5) / airGrid.z);
    light = AirLight.SampleLevel(Smooth, at, 0).rgb * first;
    shows = Evened(lerp(1.0, AirShows.SampleLevel(Smooth, at, 0).rgb, first));
    flash = AirFlash.SampleLevel(Smooth, at, 0).rgb * first;
}

// All the air between the camera and a place `far` along a line of sight through `uv` on the screen, from the grid: its
// light, how much shows through it, and lightning's light on it. (`begin`, `span`: where the line comes into the air and
// how far it goes through it, as Meets has them for AirTop.)
void AirTo(float2 uv, float begin, float span, float far, out float3 light, out float3 shows, out float3 flash)
{
    light = 0.0;
    shows = 1.0;
    flash = 0.0;
    if (span > 1.0 && far > begin)
        AirRead(uv, sqrt(saturate((far - begin) / span)), far, light, shows, flash);
}

// How much of what is `far` along a line shows through the air in front of it, colour by colour, from the grid.
float3 AirShowsTo(float3 dir, float2 uv, float far)
{
    float2 air = Meets(dir, AirTop());
    if (air.y < air.x || air.y <= 0.0)
        return 1.0;
    float3 light, shows, flash;
    AirTo(uv, max(air.x, 0.0), air.y - max(air.x, 0.0), min(far, air.y), light, shows, flash);
    return shows;
}

struct Rained { float4 rain : SV_Target0; float4 more : SV_Target1; };

// What keeps off what falls: blocks and ground.
//@FallShadow.hlsl

// How much of the rain on a stretch of a line gets past them, the stretch `from` metres off and `far` long. Near the camera a stretch is
// twelve metres and more, as long as many a roof is wide: asked about at one place, the rain under a roof and the rain beside it came out
// mixed together as grain, or a whole stretch of it was caught or missed. So it is asked at two, in each half of the stretch, as far as
// forty metres off, and again where the veil is made thicker (Filled). More than that is not seen, and it is this that costs: `grain` is
// where in each half, another place in every pixel, and the mean over a few of them is right.
float FallenPast(float3 dir, float from, float far, float grain)
{
    [branch] if (fallHead.y < 0.5)
        return 1.0;
    int looks = from < 40.0 || from < 150.0 && from > 0.7 * fallsAt.w ? 2 : 1;
    float past = 0.0;
    [loop] for (int n = 0; n < looks; n++)
        past += FallReaches(dir * (from + far * (n + grain) / looks), FALL_NOW);
    return past / looks;
}

// How many times as thick the rain is drawn so far off. Close by there are drops to be seen falling, and they hide far more of what is
// behind them than this thin veil does; where they end (fallsAt.w: they go out over the last 22 hundredths of the way) there was only the
// veil, so heavy rain looked heavy for seventy metres and thin beyond. So just as the drops go out the veil grows thicker by as much, and
// over the next three hundred metres it comes back to its own thickness: a shower seen from outside, or far off, is what it was.
float Filled(float at)
{
    return 1.0 + rooms.x * saturate((at / fallsAt.w - 0.78) / 0.22) * (1.0 - smoothstep(fallsAt.w, fallsAt.w + 300.0, at));
}

#ifdef NEAR_RAYS
static float OneRainAt = -1.0;      // how far off the rain on the line begins (see CloudDrawNear.hlsl)
#endif
// The blowing snow is walked once before the rain. Its opacity becomes the visible
// share after the rain walk. Both drawing paths add its light in DriftOn.
struct DriftProfile { float at, hides, grain, sun; };
static DriftProfile blowingNow = (DriftProfile)0;

Rained RainWalk(VOut i, float3 dir, float solid)
{
    Rained o;
    o.rain = float4(0.0, 0.0, 0.0, blowingNow.hides);
    o.more = float4(0.0, 0.0, 0.0, blowingNow.at / scaled.z);
    if (tall.y <= 0.001)
        return o;

    // Under the highest any base can be (and as far above that as rain is drawn inside the cloud), and no further than
    // what is solid, or the planet taken as a smooth ball.
    float2 shell = Meets(dir, planet.w + sunGives.w);
    if (shell.y < shell.x || shell.y <= 0.0)
        return o;
    float from = max(shell.x, 0.0), to = min(shell.y, solid);
    float2 ball = Meets(dir, ground.x);
    if (ball.y >= ball.x && ball.x > 0.0)
        to = min(to, ball.x);
    to = min(to, from + 150000.0 * scaled.x);
    if (to <= from + 0.5)
        return o;

    float grain = frac(Blue.Load(int3((int2(i.pos.xy) + int2(5, 17)) & 63, 0)) + tuneD.y * 0.61803399);
    float grainToo = frac(Blue.Load(int3((int2(i.pos.xy) + int2(29, 47)) & 63, 0)) + tuneD.y * 0.75487767);
#ifdef NEAR_RAYS
    // (Where a step begins goes by the place in a square of four by four cells, and the mean is taken over every such square: CloudDrawNear.hlsl.)
    int2 cell4 = int2(i.pos.xy) & 3;
    grain = (((cell4.x ^ cell4.y) & 1) * 8 + (cell4.y & 1) * 4 + (((cell4.x ^ cell4.y) >> 1) & 1) * 2 + ((cell4.y >> 1) & 1) + 0.5) / 16.0;
    grainToo = 0.5;
#endif

    // (How light is thrown on by drops. Mist throws nearly all of it onwards, so it is bright only looked at towards the
    // sun. A raindrop is a thousand times the size and throws a good share of it out all round as well, off its faces and
    // back from inside: half of it is taken as going evenly every way. That is what lets a shaft of sunlight show in
    // falling rain from the side, sunlit rain bright against the rain in the cloud's shadow beside it.)
    float towards = dot(dir, sun.xyz);
    float dropWay = 0.5 + 0.5 * min(0.4224 / pow(max(1.5776 - 1.52 * towards, 0.002), 1.5), 12.0);
    float3 dropLight = tuneG.x * 0.25 * sunGives.rgb / 1.1;

    float3 light = 0.0, flashed = 0.0;
    float through = 1.0, reached = 0.0, counted = 0.0, t = from;
    [loop] for (int k = 0; k < 96; k++)
    {
        if (t >= to || through < 0.02)
            break;

        // A step twelve metres long at the camera, and six hundredths longer for each metre further off: a sheet thirty
        // metres through is stepped through properly out to half a kilometre, and beyond that each step takes the mean of
        // the sheets in it (RainIn). The last step is only as long as is left before whatever is solid.
        // (Six hundredths on a planet of 60 km or less, where the ninety-six steps reach fifty-three kilometres. On a larger
        // one the steps grow a little faster, scaled.y, so that they reach as much further as the horizon is further off.)
        float stride = 12.0 + scaled.y * t, length1 = min(stride, to - t);
        float at = t + length1 * lerp(grain, 0.5, LocalWeight(t));
        float3 p = Stood(dir, at) * at, rel = p - planet.xyz;

        // Rain needs either rain on the weather's map or air rising hard enough for a shower, somewhere within a few
        // kilometres: with neither, on in long strides.
        float2 place = MapPlace(normalize(rel));
        float4 round4 = 0.0;
        if (!CloudWet(rel))
        {
            t += stride * 4.0;
            continue;
        }

        float drops = RainIn(rel, at, length1, dir * length1);
        // (None under a roof: near the camera, the grids' own maps of what is solid in them say whether anything stands in
        // the rain's way, the same as for the drops seen falling. The rain in the air used to fill a hangar like the open.)
        if (drops > 0.0)
            drops *= FallenPast(dir, t, length1, grain);
        if (drops > 0.0)
        {
            // Snow. Falling as hard as rain, there is far more of it in the air at once (it falls so much slower) and each
            // flake stands in the way of far more light than the drop it would melt to: heavy snow can be seen through for
            // a few hundred metres where heavy rain can for a kilometre or two. And a flake throws light about much more
            // evenly than a drop, which sends most of it on forwards: so snow is white from every side, and does not
            // brighten towards the sun as rain does.
            float snowing = snowHere;
            drops *= lerp(1.0, trust2.x, snowing);
            float wayNow = lerp(dropWay, 0.5 + 0.5 * dropWay, snowing);
            // Lit by the sun where the sun gets to it past the cloud (so a shaft of sunlight shows in the rain), and by
            // the sky and the ground all round.
            // (The sun itself, as far as it gets through the cloud in its way: it is put out quickly, and under a thick cloud
            // there is none of it. It used to be taken as fading slowly with the thickness of the cloud, the way the whole
            // of the light that comes down through a cloud does, most of which has been thrown about inside it and comes
            // out of its underside evenly in all directions. But what was done with it was what is right for the sun's own
            // beam: thrown on mostly forwards by the drops, many times over looking towards the sun, and brightened again
            // by the setting for shafts. So rain under the darkest cloud shone as if a tenth of the sun were on it
            // straight, brighter than the cloud it fell from. The light that does come down through the cloud is in what
            // comes from all round, below, which is dimmed under cloud and sent on evenly.)
            float shade = ShadeAt(p, 6, false, grainToo);       // (six looks towards the sun: the edge of a shaft is the edge of a cloud, and wants finding; four missed too much cloud)
            // (What stands solid in the sun's way: hills, and near by, ships and slopes. Out to a kilometre and a half for
            // those, giving way to none over the last four hundred metres of that.)
            float open = 1.0;
            if (tuneC.w > 0.5 && at < 1500.0)
                open = lerp(1.0, WeatherSun(p, at, dir, 2.0 * min(at - t, t + length1 - at)), saturate((1500.0 - at) / 400.0));
            [branch] if (open != 0.0)
                open *= 1.0 - Ridge(p, 6);
            float sunOn = exp(-shade) * open;
            float selfThick = drops * 385.0;

            // And the curtain's own shadow. A heavy fall of rain, and far more a fall of snow, cannot be seen through: no more
            // can the sun get through it. Only the side of it that faces the sun, and its thin edges, are in sunlight; the
            // body of it and its far side are in its own shade, lit by the sky and the ground alone, as the underside of the
            // cloud over it is. (None of this was counted: every part of a curtain was lit as if it were the sunlit face of
            // it. So a thick white curtain of snow glowed evenly all through, under a cloud that was dark.) How much stands
            // in the sun's way is taken from what is falling here and what is falling a few hundred metres on towards the
            // sun: on the sunward face there is nothing further on, and deep inside there is as much again.
            if (sunOn > 0.01)
            {
                float beyond = RainRough(rel + sun.xyz * 350.0, at);
                selfThick = 1.1 * ((drops + beyond) * 175.0 + beyond * 350.0);
                sunOn *= exp(-selfThick);
            }

            // The sun does not stop at the face of a thick fall, or at the top of the cloud over it: it is thrown about
            // inside and a good share of it comes on through, from every side at once, white as it went in. That is the light
            // inside a snowstorm and under an overcast. It was left out: whatever the sun did not reach directly had only the
            // light of the open sky and the ground, and in a thick fall of snow that was nearly all of it. The whole body of
            // a snow curtain was lit by blue sky alone, and was blue. (How much comes through cloud and snow that thick
            // together is the same sum as for the cloud's own underside: see Passes. Not what a hill or a ship stops.)
            float spread = SpreadIn(shade, selfThick) * open;

            sunOn = 1.0 - (1.0 - sunOn) * saturate(tuneE.y);
            // (The setting for shafts brightens sunlit rain so that a shaft shows in it. That is for rain thin enough to see
            // through, where a shaft is a faint thing. Where the fall is thick enough to hide what is behind it there is no
            // shaft to pick out, only a lit white face, and brightened it was several times as bright as the sunlit cloud.)
            float shafts = lerp(1.0, max(tuneE.y, 1.0), exp(-drops * 330.0));

            // The light from all round, under the cloud that is really there. It was dimmed only by how much cloud the
            // weather's map has over the country round about, a figure for several kilometres: under one dark storm in a
            // broken sky that is not much, and the curtain hanging from the storm was lit by an open sky, pale and glowing
            // under a base that was nearly black. So it is also dimmed by the cloud found between this place and the sun, as
            // the ground under a cloud is: what comes down through a cloud that thick, thrown about inside it, is what there
            // is to light the rain under it (see Passes), and the ground round about that lights it from below is in the
            // same shadow. Whichever of the two is darker. The underside of the cloud and the top of its curtain then
            // match, as they do.
            // (With the record of light that is what the cloud over the place lets down, grey: LitUnder has both.)
            float daylight;
            float3 evenly = LitUnder(rel, round4.r, shade, daylight);
            [branch] if (snowing > 0.0)
            {
                float lying = saturate(Kept.SampleLevel(Round, place, 0.0).g * 2.5);
                evenly = SnowDiffuse(evenly, lying, snowing * daylight);
            }
            // (And a fall thick enough to hide what is behind it is lit from this side only: the light from beyond it has
            // the whole of it to come through. Half, at the most.)
            float inside = 0.5 + 0.5 * exp(-drops * 385.0);
            float3 lights = (Sunlight(rel) * (sunOn * wayNow * shafts + spread) + evenly * (2.0 * inside)) * dropLight;
            float taken = 1.0 - exp(-drops * 1.1 * length1 * (fallsAt.w > 1.0 ? Filled(at) : 1.0));
            // Attenuate only the part of this step behind the drift. Keep the raw
            // transmission for the next rain step and the total opacity.
            float visible = through * taken;
            [branch] if (blowingNow.hides > 0.0)
                visible *= 1.0 - blowingNow.hides * saturate((t + length1 - blowingNow.at) / length1);
            light += visible * lights;
            // (And lit by a flash: kept apart, because a flash is over in a few frames and this picture is built up over more.)
            if (flashAt[0].w + flashAt[1].w > 0.0)
                flashed += visible * (tuneG.x * 0.6) * FlashLit(p);
#ifdef NEAR_RAYS
            if ((OneRainAt < 0.0 || t < OneRainAt) && taken > 0.0005)
                OneRainAt = t;
#endif
            reached += visible * at;
            counted += visible;
            through *= 1.0 - taken;
        }

        t += stride;
    }

    o.rain = float4(light, 1.0 - saturate((through - 0.02) / 0.98));
    // (How far off the rain is goes into a picture of half-size numbers, which end at 65,504. So it is kept in units of
    // scaled.z metres, one metre on a planet of 60 km or less and more on a larger one, where rain is drawn further off;
    // whoever reads RainFar multiplies by it again.)
    o.more = float4(flashed, counted > 0.001 ? min(reached / counted / scaled.z, 60000.0) : 0.0);
    [branch] if (blowingNow.hides > 0.0)
    {
        // The existing opacity curve maps the first 0.98 of extinction to 0..1.
        // Apply that same scale to the visible rain and its distance moment.
        float scale = 1.0 / max(1.0 - through, 0.98);
        float rain = min(counted * scale, o.rain.a);
        float both = o.rain.a + (1.0 - o.rain.a) * blowingNow.hides;
        blowingNow.hides = both - rain;
        o.more.a = (min(reached * scale / scaled.z, 60000.0 * rain) + blowingNow.at / scaled.z * blowingNow.hides) / both;
        o.rain.a = both;
    }
    return o;
}

// And snow blown along the ground.
//
// Where snow lies and the wind is strong enough, the wind picks it up: a layer of it a few metres deep streaming over the
// ground, thick right on the snow and in rolling puffs above, coming in waves as the gusts come (the same gusts as make
// the sheets in falling rain and lay the grass over), deeper and thicker in each gust and nearly gone in the lull after.
// Seen along the ground it hides the ground a little way off and blurs the foot of everything; looked down on, it is
// faint. It is part of the air, lit and shadowed as the falling snow is, and drawn into the same picture.
//
// It lies on whatever ground is seen (the game's own picture of how far off things are says where that is), not on the
// weather's rough idea of the ground: so it follows every slope and hollow. Only what is between the eye and the ground
// it lies on is drawn: the last few metres of each line of sight that ends on snowy ground.
// How high a place (from the camera) is over the ground: the real ground, as the game has it, near the camera. A great
// height where that is not known (further off than the square of ground that is kept, or not asked about yet).
float OverLayer(float3 q, bool powder, out float loose, out float gain, out float age)
{
    loose = gain = age = 0.0;
    if (nearAt.w < 1.0)
        return 1e6;
    float3 d = q - nearAt.xyz;
    float2 at = float2(dot(d, nearEast.xyz), dot(d, nearNorth.xyz)) / (2.0 * nearAt.w) + 0.5;
    if (any(at < 0.01) || any(at > 0.99))
        return 1e6;
    // Top half stores the transported snow base. Dust and wind keep
    // measuring against the bottom half's real ground.
    at.y = (at.y + (powder ? 0.0 : 1.0)) * 0.5;
    float4 surface = NearGround.SampleLevel(Smooth, at, 0);
    age = saturate(surface.w / max(surface.y, 1e-5));
    float high = surface.x;
    if (high < -3000.0)
        return 1e6;
    loose = surface.y;
    gain = surface.z;
    float r = length(q - planet.xyz);
    // (On a large planet from the camera's own height: a layer of blown snow a few metres deep was cut into steps of six to twelve centimetres.)
    [branch] if (farOff.y > 0.5)
        return OverBase(q, r) - ((nearEast.w - planet.w) + high);
    return r - (nearEast.w + high);
}

float OverLayer(float3 q, bool powder, out float loose, out float gain)
{
    float age;
    return OverLayer(q, powder, loose, gain, age);
}

float OverGround(float3 q, out float loose, out float gain)
{
    return OverLayer(q, false, loose, gain);
}

// Terrain changes both the local speed and the share of short gusts.
// The same threshold drives the near flakes and the volume.
float GroundWind(float3 set, float gain)
{
    return drifty2.y * (1.0 + gain) * max(0.1, 1.0 + gusty.w * WsGustSignal(set, gain));
}

float LiftFrom(float speed)
{
    return smoothstep(drifty.z, drifty.z + max(drifty.z * 0.8, 2.0), speed * drifty2.z);
}

float DriftLifts(float3 set, float gain)
{
    return LiftFrom(GroundWind(set, gain));
}

// The powder mass decays exponentially. Recover the launch supply for
// thickness only, leaving the fading mass and the moving base independent.
float DriftDepth(float lift, float loose, float age, out float down)
{
    float growth = tuneB.z;
    float launch = saturate(loose * exp(3.0 * age));
    float start = drifty.y * (0.45 + 1.1 * lift * launch);
    down = 0.5 * start * growth * age;
    return start * (1.0 + growth * age);
}

float Drift(float3 q, float over, float loose, float gain, float age)
{
    float3 set = q + herePos.xyz - gusty.xyz;
    float lift = DriftLifts(set, gain);
    float lifts = lift * loose;
    if (lifts <= 0.01)
        return 0.0;
    // Keep the launch edge and upper shape. Let older billows taper below
    // the advected surface too, using the same noise without a second lookup.
    float down, depth = DriftDepth(lift, loose, age, down);
    float underside = max(-over - 0.25, 0.0) / (2.75 + down);
    float high = max(max(over, 0.0) / depth, underside * (down / (2.75 + down)));
    if (high >= 1.0 || underside >= 1.0)
        return 0.0;
    float edge = smoothstep(-3.0 - down, -0.25, over) * (1.0 - smoothstep(0.85, 1.0, high));
    return exp(-3.2 * high) * saturate((DriftBillow(set) - 0.28 - 0.36 * high) * 3.0) * lifts * edge;
}

//@DustAir.hlsl

// Fade what each stretch contributes, including its distance moment. Fading
// density instead leaves a long grazing ray opaque until the very last metres.
// Resolve occlusion inside the plume. Keep only the mass and first moment
// of the distant part for one final shadow lookup. Near shadows use the
// actual contributing locations, weighted by visible optical thickness.
void DriftGather(float t, float thick, float limit, inout float through, inout float gathered, inout float middle, inout float first, float3 dir, inout float3 lighting)
{
    float took = 1.0 - exp(-thick);
    float visible = through * took * (1.0 - smoothstep(0.5 * limit, limit, t));
    [branch] if (tuneC.w > 0.5 && visible > 0.0)
    {
        float end = max(64.0, localWeather.x);
        float detail = visible > 0.0001 ? 1.0 - smoothstep(0.80 * end, end, t) : 0.0;
        [branch] if (detail > 0.0)
            lighting.x += visible * detail * VolumeSun(dir * t, true);
        lighting.yz += visible * (1.0 - detail) * float2(1.0, t);
    }
    gathered += visible;
    middle += visible * t;
    if (first < 0.0 && gathered > 0.0005)
        first = t;
    through *= 1.0 - took;
}

void DriftWalk(VOut i, float3 dir, float solid)
{
    // (Only round the camera. It was drawn on all the ground in sight, and on a mountain some kilometres off each of its
    // billows, a few metres across, came out as a pale blotch the size of a field.)
    float limit = min(drifty.w, nearAt.w * 0.96), reach = min(solid, limit);
    if (reach < 0.25)
        return;

    float3 aloft = normalize(dir * min(reach, drifty.w * 0.5) - planet.xyz);
    float grain = frac(Blue.Load(int3((int2(i.pos.xy) + int2(41, 23)) & 63, 0)) + tuneD.y * 0.61803399);
    float thicken = 0.035 * drifty.x;
    float through = 1.0, gathered = 0.0, middle = 0.0, first = -1.0;
    float3 lighting = 0.0;
    float deepest = drifty.y * 1.55 * (1.0 + tuneB.z);
    float bottom = -3.0 - 0.5 * drifty.y * 1.55 * tuneB.z;

    // It is a real layer of the air, a few metres deep, lying on the real ground, and it is walked as one: all along the
    // line of sight, and wherever the line is within the layer's depth of the ground under it there is blown snow on
    // it. So it stands up from the ground against whatever is behind: a far mountain, the sky, the next rise; and it is
    // in front of a tree only as high up the tree as it reaches. (How high the ground is comes from the game itself, for
    // the ground all round the camera: see NearGround. It was guessed from what is on the screen, which knows nothing of
    // ground that is hidden behind a rise and takes a tree for ground: so there was none against the far hills, and the
    // trees were white to their tops.)
    // Let the fine stretch shrink continuously as the surface approaches the cutoff.
    float fine = min(min(deepest / max(abs(dot(dir, aloft)), 0.04), solid * 0.5), max(limit - solid, 0.0));
    float last = reach - fine;
    if (last > 0.0)
    {
        // Test each stratum against the snow layer before spending more
        // samples. At 570 m one stratum can be 43 m deep. One noisy sample
        // for its full thickness gave neighbouring rays very different mass.
        float unit = last / (26.0 * 26.0);
        [loop] for (int k = 0; k < 26 && through > 0.005; k++)
        {
            float pace = unit * (2.0 * k + 1.0);
            float start = unit * k * k;
            float loose, gain;
            float centreOver = OverLayer(dir * (start + 0.5 * pace), true, loose, gain);
            float margin = 0.8 * pace;
            if (centreOver > deepest + margin || centreOver < bottom - margin)
                continue;

            int parts = (int)clamp(ceil(pace / lerp(10.0, 2.2, LocalWeight(start))), 1.0, 4.0);
            float stepSize = pace / parts;
            [loop] for (int j = 0; j < parts && through > 0.005; ++j)
            {
                float t = start + (j + 0.25 + 0.50 * frac(grain + (k + j) * 0.61803399)) * stepSize;
                float3 q = dir * t;
                float age, over = OverLayer(q, true, loose, gain, age);
                if (loose <= 0.05 || over > deepest || over < bottom) continue;
                DriftGather(t, Drift(q - aloft * over, over, loose, gain, age) * thicken * stepSize, limit, through, gathered, middle, first, dir, lighting);
            }
        }
    }

    // And the last of a line that comes down onto something: walked finely, since the layer is thin.
    if (fine > 0.0)
    {
        int count = (int)clamp(ceil(fine / lerp(8.0, 2.0, LocalWeight(last))), 5.0, 12.0);
        [loop] for (int n = 0; n < count && through > 0.005; n++)
        {
            float t = last + fine * (n + 0.25 + 0.5 * frac(grain + n * 0.61803399)) / count;
            float3 q = dir * t;
            float loose, gain;
            float age, over = OverLayer(q, true, loose, gain, age);
            if (loose <= 0.05 || over > deepest || over < bottom)
                continue;

            DriftGather(t, Drift(q - aloft * over, over, loose, gain, age) * thicken * fine / count, limit, through, gathered, middle, first, dir, lighting);
        }
    }

    if (gathered <= 0.002)
        return;

    blowingNow.sun = 1.0;
    [branch] if (tuneC.w > 0.5)
    {
        [branch] if (lighting.y > 0.0)
            lighting.x += lighting.y * VolumeSun(dir * (lighting.z / lighting.y), true);
        blowingNow.sun = saturate(lighting.x / gathered);
    }
    blowingNow.at = middle / gathered;
    blowingNow.hides = saturate(gathered);
    blowingNow.grain = grain;
#ifdef NEAR_RAYS
    OneRainAt = min(first, blowingNow.at);
#endif
}


// Screen bins only bound the work. The plume lives in world space and
// follows its upwind source over a drop. Two rows of up to 64 ellipsoids,
// then 64 x 36 conservative tiles with four exact 16-bit masks per tile,
// then a row of phase, width, height and centre offset.
Texture2D<float4> RidgePlumes : register(t88);

float2 PlumeInterval(float3 eye, float3 ray, float solid)
{
    float a = max(dot(ray, ray), 1e-10);
    float focus = -dot(eye, ray) / a;
    float3 closest = eye + ray * focus;
    float halfSpan = sqrt(max(0.0, 1.0 - dot(closest, closest)) / a);
    return float2(max(focus - halfSpan, 0.0), min(focus + halfSpan, solid));
}

// PSOneRain and the classic pass share this walk, including the same depth lookup.
// DustOn then sees the combined opacity and puts dust behind both.
static float weatherEnd = 1e9;
Rained RainOnly(VOut i)
{
    blowingNow = (DriftProfile)0;
    bool blows = drifty.x > 0.001 && nearAt.w * 0.96 >= 3.0;
    if (tall.y <= 0.001 && !blows && dusty.x <= 0.0)
        return (Rained)0;

    float2 uv = i.uv + shift.xy;
    float stretch;
    float3 dir = Line(uv, stretch);
    float solid = Solid(dir, uv, stretch);
    // Every walk ends at its own surface, including empty samples. The
    // reconstruction keeps the two sides of silhouettes separate.
    weatherEnd = solid;
    [branch] if (blows)
        DriftWalk(i, dir, solid);
    return RainWalk(i, dir, solid);
}

void DriftOn(VOut i, inout Rained o)
{
    if (blowingNow.hides <= 0.0)
        return;

    float stretch;
    float3 dir = Line(i.uv + shift.xy, stretch);
    // Lit as falling snow is: by the sun where cloud and near things let it through, and by the sky and the ground.
    // (Not by the weather's own rough shape of the hills, which the falling snow is shaded by far off: that shape is
    // smoother than the ground, and a place right on the ground is as often as not just inside it, and in its shadow.)
    float where = blowingNow.at;
    float3 p = dir * where, relP = p - planet.xyz;
    float shade = ShadeAt(p, 4, false, blowingNow.grain);
    float sunOn = exp(-shade) * blowingNow.sun;
    // Total cover colours the light. Only the loose fraction supplies particles.
    float lying = saturate(Kept.SampleLevel(Round, MapPlace(normalize(relP)), 0.0).g * 2.5);
    float daylight;
    float3 evenly = LitUnder(relP, 0.0, shade, daylight);
    evenly = SnowDiffuse(evenly, lying, daylight);
    float way = 0.75 + 0.25 * min(0.4224 / pow(max(1.5776 - 1.52 * dot(dir, sun.xyz), 0.002), 1.5), 12.0);
    float spread = SpreadIn(shade, 0.0);
    // Neutralise only daylight bounce. The direct beam keeps its
    // atmospheric extinction even at maximum powder whiteness.
    evenly = lerp(evenly, dot(evenly, float3(0.3, 0.5, 0.2)), saturate(drifty2.w) * daylight);
    float3 lights = (Sunlight(relP) * (sunOn * way + spread) + evenly * 2.0) * (tuneG.x * 0.25 / 1.1) * sunGives.rgb * nearNorth.w;

    o.rain.rgb += blowingNow.hides * lights;
}

// Falling and blowing snow share the rain picture. Dust lies behind it (DustAir.hlsl).
Rained RainAndDrift(VOut i, bool dust)
{
    Rained o = RainOnly(i);
    if (dust)
        DustOn(i, o);
    DriftOn(i, o);
    return o;
}

Rained PSRain(VOut i) { return RainAndDrift(i, false); }

// (The same with the dust in the air, drawn in its place while there is dust in reach: DustAir.cs. PSRain is left without it, so
// that where there is none not a bit of the picture changes: with it in the same shader, even where it was not taken, the
// compiler laid out the rain's own sums a little differently, and a few pixels of rain came out a step or two apart.)
Rained PSRainDust(VOut i) { return RainAndDrift(i, true); }

//    upTo:   the cloud and rain as far as what the game drew and no further, for the pixels that have something solid on
//            them: rgb = their light, a = how much they hide. (`colour` is of the whole line, as if nothing solid were there.)
struct Walked { float4 colour : SV_Target0; float4 far : SV_Target1; float4 air : SV_Target2; float4 behind : SV_Target3; float4 upTo : SV_Target4; float4 flash : SV_Target5; };

// The light of the cloud on a line of sight, from the plain amounts the walk added up (`sums`: x = of the sun's own light,
// y = of the sky's, z = of the sunlight other cloud throws back, w = of the ground's; `hazed`: of haze in front of it, when
// the air is not walked) and where it came from (`where4`: see PSWalk). Sunlight has one colour where the cloud is, the
// sky's light another, the ground's a third: they go by where on the planet the cloud is and how low its sun, which is
// very nearly the same all along the part of one line that is in cloud. So they are worked out here once, for the middle
// of the cloud on the line, and not at every step.
float3 WalkTint(float4 sums, float hazed, float4 where4)
{
    if (where4.w <= 1e-6)
        return 0.0;
    float3 rel = where4.xyz / where4.w;
    float3 sunColour = Sunlight(rel);
    float3 fromSky, fromGround;
    [branch] if (recOn.x > 0.5)
    {
        // (The record: the sky's light and the ground's, each with a strength of its own, and the sky's with one for its colour. How much of each there is at
        // a place in the cloud goes by how much cloud stands over it and how much under it: see the walk.)
        float3 mean;
        RecAmbient(rel, RecAt(rel), fromSky, fromGround, mean);
        float strength = CloudSkyStrength(sunColour, fromSky);
        float3 greyed = GreyedTint(fromSky, dot(normalize(rel), sun.xyz)) * (dot(fromSky, RecSeen) * strength);
        fromSky = RecColoured(fromSky, recCloud.y) * (strength * airGives.rgb);
        fromGround *= recCloud.z * airGives.rgb;
        return (sunColour * (sums.x + airFar.rgb * (0.55 * hazed)) + fromSky * sums.y + greyed * sums.z + fromGround * sums.w) * ground.y * sunGives.rgb;
    }

    AllRound(rel, fromSky, fromGround);
    // (How much of their own colour the sky's light and the ground's give the cloud: shape2.w. At 0 they light it as
    // brightly, white; past 1 their colour is pushed further than it is.)
    float skyGrey = dot(fromSky, float3(0.3, 0.5, 0.2)), groundGrey = dot(fromGround, float3(0.3, 0.5, 0.2));
    fromSky = max(skyGrey + (fromSky - skyGrey) * shape2.w, 0.0);
    fromGround = max(groundGrey + (fromGround - groundGrey) * shape2.w, 0.0);
    float noon = dot(normalize(rel), sun.xyz);
    return (sunColour * (sums.x + sums.z * 0.14 * saturate(noon * 4.0)) + sunColour * airFar.rgb * (0.55 * hazed)
        + fromSky * sums.y + fromGround * sums.w) * ground.y * sunGives.rgb;
}

//@CloudSkyFill.hlsl
#ifdef NEAR_RAYS
//@CloudDraw.hlsl
//@CloudDrawLay.hlsl
//@CloudDrawNear.hlsl
#ifdef NEAR_STRUCK
//@CloudDrawFlash.hlsl
#endif
#endif
// The walk along one line of sight: for PSWalk, one line a pixel, and for the near rays of the new drawing (CloudDrawWalk.hlsl), one line a corner of
// their squares, from and to where their list says (NEAR_RAYS).
Walked WalkLine(VOut i)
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
#ifdef NEAR_RAYS
    // (The map's places have lines of their own, which go through no pixel: CloudDrawWalk.hlsl.)
    [flatten] if (NearOwnDir)
        dir = NearDir;
#endif

    float from, to, again, until;
    // (The cloud's own slab and nothing under it: the rain under it is walked by itself, in PSRain.)
    bool enters = Slab(dir, from, to, again, until);

    // What the game drew here, if anything, and how far off it is.
    float drawn = Depth.SampleLevel(Exact, uv, 0);
    float surface = drawn > 0.0 ? abs(lens.w / (drawn + lens.z)) * stretch : 1e9;

    // Cloud shadow on it, unless the game's own sunlight has already been given it.
    if (drawn > 0.0 && tuneE.x > 0.0 && tuneF.w < 0.5)
        o.far.g = 1.0 - Passes(ShadeBy(Stood(dir, surface) * surface, 8, true));

    // A different number for every pixel, and for every frame. Neighbouring pixels get numbers as
    // unlike as can be, so what the steps miss comes out as fine even grain and not as blotches,
    // and the picture kept over frames smooths it away quickly. (Moved on each frame by the
    // golden ratio, which goes round all the values without repeating.)
    float grain = frac(Blue.Load(int3(int2(i.pos.xy) & 63, 0)) + tuneD.y * 0.61803399);
    float grainToo = frac(Blue.Load(int3((int2(i.pos.xy) + int2(23, 41)) & 63, 0)) + tuneD.y * 0.75487767);
    // (For trying the walk without its chance numbers, outside the game. cellFill.x, which is 0 in the game: from 1 up
    // to 2, every pixel and every frame begins the same part of a step in, that much over 1; 3, each pixel keeps a
    // number of its own but the same one every frame.)
    //
    // From 5 up: the walk that finds the face of the cloud (see `anchored` in the walk below), with so many hundredths
    // over 5 as the number of short steps it takes in the length of one ordinary step.
    bool anchored = cellFill.x > 4.5;
    // (For counting the walk's work outside the game: x = looks for cloud at its smooth shape only, y = places the cloud is worked out in full,
    // z = times the light is worked out, each of which asks for the cloud two or three times more, w = turns of the loop.)
    float4 tally = 0.0;
    float shapeWrong = 0.0;     // (checking the kept shape: how many times there was cloud where it said there could be none)
    float seekSub = max(floor((cellFill.x - 5.0) * 100.0 + 0.001), 1.0);
    // (And so many ten-thousandths over that, times ten, as the most metres apart it looks for cloud: 0, as far apart as the ordinary steps.
    // The cloud's smallest lumps set it: looked for further apart than about one of them, thin parts of the cloud's outline are stepped over.
    // Never closer than the step by the camera, and further apart in proportion beyond 20 km. Cloud thinner than the spacing is found only
    // where a look lands in it, so on the whole there is less of it than there should be, by about its thickness over the spacing; and the
    // halving finds a face between two looks, which need not be the nearest if two bodies lie between them.)
    float seekCap = round(((cellFill.x - 5.0) * 100.0 - seekSub) * 100.0) * 10.0;
    if (anchored)
    {
        grain = 0.5;
        grainToo = 0.5;
    }
    else if (cellFill.x > 3.5)
        grainToo = 0.5;         // (4: chance in where the steps fall, as the game, but none in the lighting's looks: for a picture to compare the walk above with, lit the same way)
    else if (cellFill.x > 2.5)
    {
        grain = Blue.Load(int3(int2(i.pos.xy) & 63, 0));
        grainToo = Blue.Load(int3((int2(i.pos.xy) + int2(23, 41)) & 63, 0));
    }
    else if (cellFill.x > 0.5)
    {
        grain = cellFill.x - 1.0;
        grainToo = 0.5;
    }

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
        float2 under = MeetsDrawn(dir, planet.w);
        float airFrom = 0.0, airTo = 0.0, behind = 0.0;
        if (height < planet.w)
            airTo = min(surface, under.y);
        else if (under.y >= under.x && under.x > 0.0)
        {
            airFrom = under.x;
            airTo = min(surface, under.y);
            behind = 1.0;
        }

        airTo = min(airTo, airFrom + 60000.0 * scaled2.w);
        if (airTo > airFrom + 1.0 && dot(-planet.xyz, sun.xyz) > 0.03 * height)
        {
            float pace = (airTo - airFrom) / 12.0, litAir = 0.0, allAir = 0.0;
            float start = frac(52.9829189 * frac(dot(i.pos.xy, float2(0.06711056, 0.00583715))));
            [loop] for (int n = 0; n < 12; n++)
            {
                float off = airFrom + pace * (n + start);
                float3 p = Stood(dir, off) * off;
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
    // (No stretch is walked for more than a hundred and fifty kilometres on a planet of 60 km or less, and as much more
    // on a larger one as it is larger, scaled.x: a line can lie that much longer in its deeper, wider layer of cloud.)
    float longest = 150000.0 * scaled.x;
    float wholeNear = max(min(to, from + longest) - from, 0.0), wholeBeyond = max(min(until, again + longest) - again, 0.0);
    to = min(min(to, solid), from + longest);
    until = min(min(until, solid), again + longest);
#ifdef NEAR_RAYS
    from = max(from, OneFrom);
    again = max(again, OneFrom);
    [branch] if (OneTo > 0.0)
    {
        to = min(to, OneTo);
        until = min(until, OneTo);
    }
#endif
    float near = max(to - from, 0.0), beyond = max(until - again, 0.0);
    o.far.r = from + 0.5 * near;

    // (The walk goes on past whatever is solid, but what it had gathered by the time it got that far is set aside: the cloud
    // and rain in front of the solid thing, exactly. One walk gives both.)
    float3 lightTo = 0.0;
    float4 sumsTo = 0.0, whereTo = 0.0, warmTo = 0.0;       // (as `sums` and `where4` below, as far as the solid thing)
    float hazedTo = 0.0;
    float throughTo = 1.0, reachedTo = 0.0, countedTo = 0.0;
    float3 flashedTo = 0.0;     // (the flash's light as far as the solid thing, kept apart for the same reason as `flashed`)
    bool passed = false;
    float through = 1.0;        // how much of what is behind the cloud still shows
    float4 sums = 0.0, where4 = 0.0, warm4 = 0.0;

    // The air, with the air grid: put together with the cloud as the walk goes. The grid has all the air between the
    // camera and any place on the line. At each step in cloud, the air between the step before and this one is added,
    // by how much of what is behind still shows past the cloud gone through so far; and the cloud's own light at the
    // step is given what the air in front of it lets through. So air in front of cloud is in front of it and air behind
    // is behind it, at every depth of the line, however many bodies of cloud it goes through. (The air used to be
    // parted at one distance for the whole line, the middle of all its cloud. On a line through a thin veil near by and
    // a thick cloud far off that middle was far off: all the air this side of it was laid in front of the veil, and
    // the veil had a bright hole in it the shape of the far cloud.)
    //
    // What is handed on from this is not the air itself but how the cloud parts it: what share of all the air on the
    // line counts as in front of the cloud. That says where the cloud lies in the air, and nothing about how thick the
    // cloud is: so a pixel beside this one, with thinner cloud of its own on its line, can use the same share with its
    // own cloud and its own air and come out right. (The air itself was handed on at first, already dimmed by this
    // line's own cloud. Along the edge of every cloud, pixels with hardly any cloud took the air of a neighbour with a
    // lot, most of it hidden, and were short of air: a dark ragged outline round every cloud.)
    bool gridAir = airGrid.y > 0.5 && tuneC.z > 0.5;
    float3 airFront = 0.0, flashFront = 0.0, prevA = 0.0, prevF = 0.0, airFrontTo = 0.0, flashFrontTo = 0.0, prevATo = 0.0, prevFTo = 0.0;
    float airBegin = 0.0, airSpan = 0.0;
    if (gridAir)
    {
        float2 airs = Meets(dir, AirTop());
        if (airs.y >= airs.x && airs.y > 0.0)
        {
            airBegin = max(airs.x, 0.0);
            airSpan = airs.y - airBegin;
        }
    }
      // the cloud's light on this line as plain amounts (see WalkTint), and where it came from: xyz = the places, added up by how much each gave, w = how much that is
    float hazed = 0.0;
    float3 light = 0.0, flashed = 0.0;     // (flashed: the light of lightning on the cloud and rain of this line, not built up over frames)
    float reached = 0.0, counted = 0.0, began = -1.0;      // (began: how far off the first cloud or rain on this line is)
    if (near + beyond >= 1.0)
    {
#ifdef NEAR_RAYS
// (For the near rays every look of the walk goes past NearLook (CloudDrawNear.hlsl): it notes where the line's first body of cloud and the rest lie, what it went past
// closely, and ends a line that has had its share of looks. The walk itself is not changed by a letter.)
#define Cloud(P, W, A, H, R, O) NearLook((P), (W), (A), H, R, O, all((P) == p), icy, inside, edge, stride, looks, where4, through, reached, counted, sums, hazed, warm4)
#endif
//@CloudWalk.hlsl
#ifdef NEAR_RAYS
#undef Cloud
#endif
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
        sumsTo = sums;
        whereTo = where4;
        hazedTo = hazed;
        warmTo = warm4;
        airFrontTo = airFront; flashFrontTo = flashFront; prevATo = prevA; prevFTo = prevF;
        flashedTo = flashed;
        throughTo = through;
        reachedTo = reached;
        countedTo = counted;
    }

    light = WalkTint(sums, hazed, where4) * (warm4.w > 1e-7 ? warm4.rgb / warm4.w : 1.0);
    lightTo = WalkTint(sumsTo, hazedTo, whereTo) * (warmTo.w > 1e-7 ? warmTo.rgb / warmTo.w : 1.0);

    // (How far off the middle of the cloud and rain in front of what is solid is: handed on in the place of the shadow
    // that is only wanted when the game's own sunlight could not be given it. 0: there is none in front of it.)
    if (tuneF.w >= 0.5)
        o.far.g = countedTo > 0.001 ? reachedTo / countedTo : 0.0;

#ifdef NEAR_RAYS
    OneDone(where4, through, reached, counted, sums, hazed, warm4);
#endif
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
        // Where the air is parted, for the cloud and the rain to go between its two parts: at the middle of the two, each
        // counted by how much it hides (the rain is this frame's, from its own small picture, the same cell as this).
        //
        // (How much each hides, and how far off the rain is, are taken from the pictures kept and built up over the frames
        // before, where there are any: they are steady. They were taken from this frame's small rough pictures, which are
        // different in every pixel and every frame: so where the air was parted jumped between a few hundred metres, where
        // the rain is, and tens of kilometres, where the cloud is, from one pixel to the next. In thick haze nearly all
        // the air on the line is then in front in one pixel and behind in the next, and everything seen through rain was
        // covered in a stipple.)
        bool kept = rooms.w > 0.5 && tuneD.z > 0.5;
        float4 rained = kept ? WasRain.SampleLevel(Smooth, i.uv, 0) : RainNow.Load(int3(i.pos.xy, 0));
        float rainedAt = kept ? WasFar.SampleLevel(Exact, i.uv, 0).y : RainFar.Load(int3(i.pos.xy, 0)).a * scaled.z;
        float clouds = kept ? Was.SampleLevel(Smooth, i.uv, 0).a : (counted > 0.001 ? o.colour.a : 0.0);
        float byRain = rainedAt > 0.0 ? rained.a : 0.0, byCloud = !hidden ? clouds * (1.0 - byRain) : 0.0;
        bool parted = byRain + byCloud > 0.001;
        float partedAt = parted ? (byRain * rainedAt + byCloud * o.far.r) / (byRain + byCloud) : 1e9;
        [branch] if (airGrid.y > 0.5)
        {
            // (With the grid the air has been put together in the walk above, and is set down just below.)
            l0 = 0.0; s0 = 1.0; l1 = 0.0; s1 = 1.0; f0 = 0.0; f1 = 0.0;
        }
        else
            AirWalk(dir, really, partedAt, still, false, l0, s0, l1, s1, f0, f1);
        o.air = float4(l0, dot(s0, float3(0.3, 0.5, 0.2)));
        o.behind = float4(l1, dot(s1, float3(0.3, 0.5, 0.2)));
        // Lightning, on its own and fresh every frame: its light in the air in front of the cloud; its light on the cloud
        // and rain, seen through that air, as far as whatever is solid on this line and no further (so a flash behind a
        // hill does not show through the hill); and its light in the air beyond, seen through both. Nothing of it goes
        // into anything that is built up over frames: there every flash lingered and faded slowly.
        o.flash.rgb = f0 + s0 * (flashedTo + (1.0 - o.upTo.a) * f1);
        // (2 and a half: and some of what it is parted at is cloud, so the distance in `far.r` is a cloud's. With rain alone
        // on the line that distance is only where cloud would be if there were any, a long way off.)
        o.far.a = parted ? (byCloud > 0.001 ? 2.5 : 2.0) : 1.0;       // 2 = there is cloud on this line, and the air is split at it

        [branch] if (gridAir)
        {
            // All the air on the line as it is seen past this line's cloud (what the steps added, and the rest of it
            // from the last step in cloud to the end, seen past all the cloud); and from that, the share of the air that
            // counts as in front of the cloud: what would have to be in front, and the rest behind, for the same sum.
            float3 weigh = float3(0.3, 0.5, 0.2);
            float last = min(really, airBegin + airSpan);
            float past = saturate((throughTo - 0.02) / 0.98), hides = 1.0 - past;
            float3 eL, eT, eF;
            AirTo(uv, airBegin, airSpan, last, eL, eT, eF);
            float3 seen = airFrontTo + max(eL - prevATo, 0.0) * past;
            float share = hides > 0.01 ? saturate(dot(seen - past * eL, weigh) / max(hides * dot(eL, weigh), 1e-9)) : 0.5;
            o.air = float4(0.0, 0.0, 0.0, share);       // (a: the share; rgb not used)
            o.behind = float4(0.0, 0.0, 0.0, hides);    // (a: how much this line's cloud hides, which is how much its share is worth)
            o.flash.rgb = flashFrontTo + max(eF - prevFTo, 0.0) * past + flashedTo;
            o.far.a = counted > 0.001 ? 2.5 : (parted ? 2.0 : 1.0);
        }
    }

    if (testWalk.w > 0.5)
        o.colour = shapeNorth.w > 2.5 ? float4(shapeWrong, tally.yzw) : tally;

    return o;
}

Walked PSWalk(VOut i)
{
    return WalkLine(i);
}

// 1b. Far rain made soft: this frame's small picture of the rain, each cell taken with the cells round it, over a wider
// patch the further off the rain is.
//
// Rain a kilometre away, seen through the rain and mist in between, has no fine detail to keep: what matters there is that
// it is smooth. And each cell of the small picture is a rough reckoning from a handful of steps, different from the next:
// taken with its neighbours it is a great deal less rough, and all that is given up is sharpness nobody could see at that
// distance. Near by nothing is done: a sheet of rain beside the camera keeps its edge and the bands in it. From three
// hundred metres the patch widens, to five cells across by two kilometres (trust2.z scales how wide; at nothing this does
// nothing). Cells that saw something solid nearer or further than this one count for little, so rain in front of a ridge
// does not run on to the sky behind it, nor the other way.
float4 PSSoft(VOut i) : SV_Target
{
    int2 here = int2(i.pos.xy);
    float4 mid = RainNow.Load(int3(here, 0));
    if (trust2.z <= 0.001)
        return mid;

    int2 edge = int2(1.0 / shift.zw + 0.5) - 1;
    float hides = 0.0, away = 0.0;
    [loop] for (int n = 0; n < 25; n++)
    {
        int2 cell = clamp(here + int2(n - (n / 5) * 5, n / 5) - 2, int2(0, 0), edge);
        float far = RainFar.Load(int3(cell, 0)).a * scaled.z;
        float counts = far > 0.0 ? RainNow.Load(int3(cell, 0)).a : 0.0;
        hides += counts;
        away += counts * far;
    }

    if (hides < 1e-4)
        return mid;

    float wide = 0.35 + 2.2 * trust2.z * saturate((away / hides - 300.0) / 1700.0);
    float solid = min(Far.Load(int3(here, 0)).b, 1e6 * scaled.x);
    float4 sum = 0.0;
    float weights = 0.0;
    [loop] for (int m = 0; m < 25; m++)
    {
        int2 off = int2(m - (m / 5) * 5, m / 5) - 2;
        int2 cell = clamp(here + off, int2(0, 0), edge);
        float weight = exp(-dot((float2)off, (float2)off) / (2.0 * wide * wide));
        weight *= 0.03 / (0.03 + abs(min(Far.Load(int3(cell, 0)).b, 1e6 * scaled.x) - solid) / max(solid, 1.0));
        sum += RainNow.Load(int3(cell, 0)) * weight;
        weights += weight;
    }

    return sum / max(weights, 1e-6);
}

// Walking real pixels. The walk is done on a small picture, a cell of which stands for a block of pixels of the screen:
// two by two, or three by three. Its lines used to be nudged to anywhere in the cell, a different place each frame, and
// the full picture was made by joining up the cells round each pixel. A cell belonged to no pixel in particular: on the
// outline of a hill it stood for the pixel that sees the hill and the one beside it that sees the sky, and the joining
// had to guess. Cloud showed through the edges of solid things, and outlines were grainy.
//
// Now each frame's lines go through the middle of one pixel of each block, exactly, with that pixel's own depth: a
// different pixel of the block each frame, in an order that scatters them, so that after as many frames as the block has
// pixels every pixel of the screen has been walked itself. A pixel takes what was walked for it and nothing else; between
// its turns it keeps what it had, moved to where it now is on the screen. Nothing is joined across an outline.
//
// Whether this pixel is the one of its block that was walked this frame, and which cell of the small picture is its block's.
bool Mine(VOut i, out int2 cell)
{
    cell = int2(floor(i.uv / shift.zw));
    if (real.x < 0.5)
        return false;
    float wide, high;
    Was.GetDimensions(wide, high);
    float2 through = (cell + 0.5) * shift.zw + shift.xy;
    return all(int2(floor(through * float2(wide, high))) == int2(i.pos.xy));
}

// What was kept at a place on the screen, read sharply (five readings that together weigh the sixteen pixels round the
// place as a smooth curve through them does). Read the plain way, each pixel is a blend of the four round the place: and
// a picture that is kept by being read like that again and again, a little to one side each frame as the camera moves,
// goes softer every time until all the fine shape of the cloud is gone.
float4 WasSharp(float2 uv)
{
    float2 size;
    Was.GetDimensions(size.x, size.y);
    float2 pos = uv * size, middle = floor(pos - 0.5) + 0.5, f = pos - middle, f2 = f * f, f3 = f2 * f;
    float2 w0 = -0.5 * f3 + f2 - 0.5 * f, w1 = 1.5 * f3 - 2.5 * f2 + 1.0, w2 = -1.5 * f3 + 2.0 * f2 + 0.5 * f, w3 = 0.5 * f3 - 0.5 * f2;
    float2 w12 = w1 + w2, t12 = (middle + w2 / w12) / size, t0 = (middle - 1.0) / size, t3 = (middle + 2.0) / size;
    float4 sum = Was.SampleLevel(Smooth, float2(t12.x, t0.y), 0) * (w12.x * w0.y)
        + Was.SampleLevel(Smooth, float2(t0.x, t12.y), 0) * (w0.x * w12.y)
        + Was.SampleLevel(Smooth, t12, 0) * (w12.x * w12.y)
        + Was.SampleLevel(Smooth, float2(t3.x, t12.y), 0) * (w3.x * w12.y)
        + Was.SampleLevel(Smooth, float2(t12.x, t3.y), 0) * (w12.x * w3.y);
    float all = w12.x * w0.y + w0.x * w12.y + w12.x * w12.y + w3.x * w12.y + w12.x * w3.y;
    // The outer taps can have negative weights. At a thin gap they can push opacity above one,
    // making the transmitted light negative. Keep the full HDR range of the cloud's light.
    float4 history = max(sum / all, 0.0);
    history.a = min(history.a, 1.0);
    return history;
}

// Where a place (from the camera, now) was on the screen a frame ago. False if it was not on it.
bool WasPlace(float3 at, out float2 before)
{
    before = 0.0;
    float3 place = at - wasAt.xyz;
    float ahead = -dot(place, wasBack.xyz);
    if (ahead <= 0.05)
        return false;
    before = float2(dot(place, wasRight.xyz) / (ahead * lens.x), dot(place, wasUp.xyz) / (ahead * lens.y));
    before = float2(before.x * 0.5 + 0.5, 0.5 - before.y * 0.5);
    return all(before >= 0.0) && all(before <= 1.0);
}

// Where a bit of cloud that is at a place now was a frame ago: the wind carries the cloud's shapes along (see `carried`
// in Cloud), and at a fast time speed that is a long way in one frame. (falls4.w: how far the drifting has gone on this frame.)
float3 Drifted(float3 nowAt)
{
    float3 relNow = nowAt - planet.xyz;
    Spot spotNow = SpotOf(relNow);
    spotNow.m = clamp(spotNow.m, -spotNow.half, spotNow.half);
    return nowAt - WindAt(spotNow) * nestX.w;
}

// 2. The rebuild: the full picture made from this frame's walk and what was kept.
//
// Three things are kept for every pixel of the screen and built up over frames: the cloud on the whole of its line (for
// the sky), the cloud as far as whatever is solid on it (for in front of hills and ships), and the rain. All three by
// the one rule:
//
//   The pixel its block's line went through this frame takes that line's own answer, for a good share of what it keeps.
//   Any other pixel keeps what it had, found where it was on the screen a frame ago, and takes only a little of what
//   the cells round it have now.
//   Either way, what was kept is first held to what the cells round here that see the same thing as this pixel have
//   this frame: no less than the least of them, no more than the most. Whatever is kept that is not of this place
//   (a ship has moved off it, the camera has swung, cloud has gone) cannot be outside what is here now for longer than
//   that takes, which is at once.
//   Where nothing was kept that can be trusted, this frame's is used: this pixel's own if it has one, or the cells round
//   it that see the same thing, each by how near it is.
//
// The cells that see the same thing: those whose line met something solid at about the distance this pixel's does (or
// met nothing, if this one meets nothing). A cell that looked past a ridge at the sky has nothing to say about the ridge.
// If none of the nine does, their answers are given to this pixel only in the measure of its own distance to theirs.
//
// The air is not kept. With the air grid it is read from the grid here, for every pixel, to the very thing that is solid
// on its line; without, it is this frame's from the cells round about.
//
// Kept with them (`where`): x = how far off the solid thing is (a thousand million for none), made negative if there is
// cloud or rain on the line, when the air is parted at them; y = how far off the middle of the rain is (0: none).
struct KeptOut { float4 colour : SV_Target0; float4 where : SV_Target1; float4 up : SV_Target2; float4 air : SV_Target3; float4 behind : SV_Target4; float4 rain : SV_Target5; };

KeptOut PSKeep(VOut i)
{
    KeptOut o;
    float stretch;
    float3 dir = Line(i.uv, stretch);
    float solid = Solid(dir, i.uv, stretch);
    bool firm = solid < 1e8, ownAir = tuneC.z > 0.5;
    float near = min(solid, 1e6 * scaled.x);
    int2 cellAt;
    bool mine = Mine(i, cellAt);
    int2 last = int2(1.0 / shift.zw + 0.5) - 1;
    float2 part = i.uv / shift.zw - (cellAt + 0.5);

    // This frame's, from the nine cells round here.
    float4 cloudNow = 0.0, cloudLeast = 1e9, cloudMost = -1e9;
    float4 upNow = 0.0, upLeast = 1e9, upMost = -1e9, upAny = 0.0;
    float4 rainNow = 0.0, rainLeast = 1e9, rainMost = -1e9, rainAny = 0.0;
    float4 airNow = 0.0, airLeast = 1e9, airMost = -1e9, airAny = 0.0, behindNow = 0.0, behindLeast = 1e9, behindMost = -1e9, behindAny = 0.0;
    float all = 0.0, alike = 0.0, sawSolid = 0.0, cloudAt = 0.0, cloudAts = 0.0, rainAt = 0.0, rainAts = 0.0;
    // (And the same again weighed by how near, in pixels of the screen, the one pixel each cell walked this frame is to
    // this pixel: see where the cloud is built up, below.)
    float spreadSq = max(cellFill.w * cellFill.w, 0.01), block = max(real.x, 1.0), tightAll = 0.0, tightUpAll = 0.0;
    float4 tightCloud = 0.0, tightUp = 0.0;
    float upAt = 0.0, upAts = 0.0;      // how far off the cloud in front of what is solid is (handed on by the walk when the game's own sunlight is in use)
    [unroll] for (int n = 0; n < 9; n++)
    {
        int2 step = int2(n - (n / 3) * 3, n / 3) - 1;
        int3 c = int3(clamp(cellAt + step, int2(0, 0), last), 0);
        float4 seen = Far.Load(c);
        // (Each cell's line of sight goes through a different pixel of its block each frame: so the cell's answer belongs
        // to that pixel, up to nearly half a block from the block's middle, and it is from there that how near the cell
        // is to this pixel is measured (shift.xy: how far from the middle, as the drawing over the world has always taken
        // it). Measured from the middle of the block, the whole joined-up picture stood a little to one side of where it
        // should, a different way each frame, by nearly half a block at the most; and what is kept, which takes a little
        // of the joined-up picture every frame, was carried to and fro with it: with large blocks every cloud on the
        // screen was seen to bob, once for each round of the block.)
        float2 off = step - part + (mend.x > 0.5 ? shift.xy / shift.zw : 0.0);
        // (Each cell by how near it is, falling to nothing a cell and a half away, where the nine stop. Weighed by a
        // curve that was still an eighth of its most there, a cell came in or went out of the nine with a jump as a
        // pixel crossed from one block to the next: the edge of every cloud was stepped in blocks.)
        float near2 = saturate(1.0 - dot(off, off) / 2.25);
        float w = near2 * near2 + 1e-4;
        all += w;
        sawSolid += min(seen.b, 1e6 * scaled.x) * w;

        float2 away = (step + (real.yz + 0.5) / block - 0.5 - part) * block;
        float g = exp(-dot(away, away) / (2.0 * spreadSq));
        float4 cloud = Now.Load(c);
        cloudNow += cloud * w;
        tightCloud += cloud * g;
        tightAll += g;
        cloudLeast = min(cloudLeast, cloud);
        cloudMost = max(cloudMost, cloud);
        if (seen.r > 0.0)
        {
            cloudAt += seen.r * w * (cloud.a + 0.001);
            cloudAts += w * (cloud.a + 0.001);
        }

        float4 up = UpTo.Load(c), rain = RainNow.Load(c), airC = Air.Load(c), behindC = Behind.Load(c);
        airAny += airC * (w * behindC.a);
        behindAny += behindC * w;
        float rainFar = RainFar.Load(c).a * scaled.z;
        upAny += up * w;
        rainAny += rain * w;
        if (abs(min(seen.b, 1e6 * scaled.x) - near) <= 0.1 * near + 0.5)
        {
            alike += w;
            upNow += up * w;
            tightUp += up * g;
            tightUpAll += g;
            if (tuneF.w >= 0.5 && seen.g > 0.0)
            {
                upAt += seen.g * w * (up.a + 0.001);
                upAts += w * (up.a + 0.001);
            }
            upLeast = min(upLeast, up);
            upMost = max(upMost, up);
            rainNow += rain * w;
            rainLeast = min(rainLeast, rain);
            rainMost = max(rainMost, rain);
            airNow += airC * (w * behindC.a);
            airLeast = min(airLeast, airC);
            airMost = max(airMost, airC);
            behindNow += behindC * w;
            behindLeast = min(behindLeast, behindC);
            behindMost = max(behindMost, behindC);
        }

        if (rainFar > 0.0)
        {
            rainAt += rainFar * w * (rain.a + 0.001);
            rainAts += w * (rain.a + 0.001);
        }
    }

    cloudNow /= all;
    if (alike > 1e-4)
    {
        upNow /= alike;
        rainNow /= alike;
        airNow /= alike;
        behindNow /= alike;
    }
    else
    {
        float share = saturate(near / max(sawSolid / all, 1.0) * 1.5);
        // (What is solid here may be the ground at the very horizon, which none of the nine cells saw, with cloud and rain close by in front of it. All of them are in front of it then. Given the share
        // above, which is next to none, the planet's edge showed through every cloud in front of it as a dotted line that danced as the camera moved. So it goes by how far off they are too.)
        float upShare = max(share, cloudAts > 1e-6 ? saturate(2.0 * near / max(cloudAt / cloudAts, 1.0) - 1.0) : 0.0);
        float rainShare = max(share, rainAts > 1e-6 ? saturate(2.0 * near / max(rainAt / rainAts, 1.0) - 1.0) : 0.0);
        upNow = upAny / all * upShare;
        rainNow = rainAny / all * rainShare;
        upLeast = upNow; upMost = upNow;
        rainLeast = rainNow; rainMost = rainNow;
        airNow = airAny / all;
        behindNow = behindAny / all;
        airLeast = airNow; airMost = airNow;
        behindLeast = behindNow; behindMost = behindNow;
    }

    float cloudFar = cloudAts > 1e-6 ? cloudAt / cloudAts : 0.0, rainFar = rainAts > 1e-6 ? rainAt / rainAts : 0.0, upFar = upAts > 1e-6 ? upAt / upAts : 0.0;
    if (mine)
    {
        int3 c = int3(cellAt, 0);
        cloudNow = Now.Load(c);
        upNow = UpTo.Load(c);
        rainNow = RainNow.Load(c);
        upLeast = min(upLeast, upNow); upMost = max(upMost, upNow);
        rainLeast = min(rainLeast, rainNow); rainMost = max(rainMost, rainNow);
        float4 ownAir4 = Air.Load(c), ownBehind4 = Behind.Load(c);
        if (ownBehind4.a > 0.02)
        {
            airNow = ownAir4 * ownBehind4.a;
            behindNow = ownBehind4;
        }
        airLeast = min(airLeast, airNow); airMost = max(airMost, airNow);
        behindLeast = min(behindLeast, behindNow); behindMost = max(behindMost, behindNow);
        float mineFar = Far.Load(c).r, mineRain = RainFar.Load(c).a * scaled.z, mineUp = tuneF.w >= 0.5 ? Far.Load(c).g : 0.0;
        upFar = mineUp > 0.0 ? mineUp : upFar;
        cloudFar = mineFar > 0.0 ? mineFar : cloudFar;
        rainFar = mineRain > 0.0 ? mineRain : rainFar;
    }

    if (!firm)
        upNow = 0.0;

    // How much of the new is taken: by the pixel that was walked, as many times the share set as its block is pixels
    // wide; by any other, half that share.
    bool had = tuneD.z > 0.5;
    float take = mine ? saturate(tuneD.w * max(real.x, 1.0)) : 0.5 * tuneD.w;

    // For the cloud, a weighed average of every answer that lands on or right beside the pixel.
    //
    // One pixel of each block is walked each frame. Its answer is good for the very spot it was walked at, and nearly
    // as good a pixel away, and no good three pixels away. So each frame a pixel takes this frame's answers by how near
    // they landed (a bell curve, cellFill.w pixels wide): its own in full, its neighbour's at about half, and so on.
    // Over one round of the block a pixel gets its own answer once and, at a width of one pixel, the worth of five or
    // six more from right beside it, where it used to have the one. Each pixel keeps count of how much has gone into
    // what it holds (where.z for the cloud of the whole line, where.w for the cloud in front of what is solid), and a
    // new answer goes in as its weight against that count: what a pixel holds is the weighed average of all of them,
    // which is as steady as that many answers can be made. The count stops at a most (the build-up set), so the pixel
    // still follows the cloud as it changes, and it goes back towards none where what was kept had to be pulled in to
    // what is here now, which means it was not of this place. A fiftieth of the wide join of the nine cells goes in
    // too each frame, so a pixel with nothing kept is filled at once.
    //
    // (A pixel's own answer used to go in at a fixed share, 15% at a block of four, once in sixteen frames, and the
    // wide join, a blur of what was up to six pixels away, as a small share every frame between. On the thin edge of a
    // cloud, where one line of sight catches a wisp and the next misses it, that was a jolt of 15% of the difference
    // at every turn, each pixel at its own point of the round: a stipple that never settled.)
    float roundWorth = real.x > 1.5 ? max(1.0, 6.2832 * spreadSq) + 0.02 * block * block : 1.0;
    float most = max(roundWorth / max(tuneD.w, 1e-3) * max(1.0, block * 0.5) / (block * block), 2.0);
    most = lerp(most, min(most, max(roundWorth, 2.0)), saturate(tuneF.z));
    float gotCloud = min(tightAll, 1.0) + 0.02, gotUp = min(tightUpAll, 1.0) + 0.02;
    float4 cloudIn = ((tightAll > 1e-6 ? tightCloud / tightAll : cloudNow) * (gotCloud - 0.02) + cloudNow * 0.02) / gotCloud;
    float4 upIn = ((tightUpAll > 1e-6 ? tightUp / tightUpAll : upNow) * (gotUp - 0.02) + upNow * 0.02) / gotUp;
    if (!firm)
        upIn = 0.0;
    float cloudCount = gotCloud, upCount = gotUp;

    // The cloud on the whole line: found where that cloud was a frame ago.
    o.colour = cloudNow;
    float2 before, skyBefore = 0.0;
    bool skyHad = false;
    float4 airWas = 0.0, behindWas = 0.0;
    float foundFirm = 0.0;
    if (had && cloudFar > 0.0 && WasPlace(Drifted(dir * cloudFar), before))
    {
        skyHad = true;
        skyBefore = before;
        float4 room = (cloudMost - cloudLeast) * 0.1 + 0.005;
        // (With the camera still, what is kept is not pulled in at all (mend.y). The pulling in is there for when the
        // view moves and what was kept is no longer of this place. But this frame's nine answers are one line of sight
        // to a block each, through whichever pixel of the block is this frame's: a far cloud thinner than a block is
        // caught by them one frame and missed the next, and each frame it was missed, what was kept of it was pulled in
        // to no cloud at all. So thin cloud on the horizon came and went, and seemed to bob, once a round of the block.)
        // (Only with the camera as good as still: tuneF.z is 1 at fifteen metres or most of a degree a frame, and this is
        // done with by a two-hundredth of that. At first it went on, nearly whole, right up to that fifteen metres a
        // frame: so at any ordinary speed nothing kept was pulled in at all, and cloud that was no longer there was drawn
        // out across the sky behind every cloud as the view moved.)
        float still = saturate(1.0 - tuneF.z * 200.0);
        room += mend.y * still * still * 4.0;
        float4 raw = WasSharp(before), held = clamp(raw, cloudLeast - room, cloudMost + room), pulled = abs(held - raw);
        // (The count goes back towards none for having been pulled in only as far as the camera is moving. With the
        // camera still, on the thin edge of a cloud, what is kept is pulled in nearly every frame, by nothing but the
        // roughness of this frame's nine answers: the count was thrown away each time, the pixel took its next answer
        // whole, and measured, twice as many pixels jumped by a lot from frame to frame as with no counting at all.)
        float n = WasFar.SampleLevel(Exact, before, 0).z * (1.0 - saturate(max(max(pulled.r, pulled.g), max(pulled.b, pulled.a)) * 4.0) * saturate(tuneF.z));
        n = clamp(n, 0.0, most - gotCloud);
        o.colour = cellFill.z > 0.5 ? lerp(held, cloudNow, take) : lerp(held, cloudIn, gotCloud / (n + gotCloud));     // (cellFill.z: the old way, kept for measuring against)
        cloudCount = n + gotCloud;
    }

    // The cloud in front of what is solid: found where that cloud was a frame ago, if how far off it is is known, and
    // only from pixels that had something solid behind them then too, about as far off as here and beyond the cloud.
    // With no cloud to go by, found where that place on the solid thing was, and only from pixels that were of the same
    // thing then (as far off as this place should have been).
    //
    // (It was always found where the solid thing was. Cloud in front of a hillside is nearer than the hillside, and as
    // the camera moves it crosses the screen faster: what was kept went along with the ground behind and not with the
    // cloud, and every cloud over ground, or over a moon in the sky, which hardly crosses the screen at all, was drawn
    // out into a smudge for as long as the camera moved.)
    o.up = upNow;
    bool byCloud = upFar > 0.0 && upFar < solid * 0.98;
    if (had && firm && WasPlace(byCloud ? Drifted(dir * upFar) : dir * solid, before))
    {
        float wasFar = length(dir * solid - wasAt.xyz), wide, high;
        WasFar.GetDimensions(wide, high);
        float2 spot = before * float2(wide, high) - 0.5, low = floor(spot), across = spot - low;
        float4 upWas = 0.0;
        float found = 0.0, upTurns = 0.0;
        [unroll] for (int k = 0; k < 4; k++)
        {
            float2 pick = float2(k - (k / 2) * 2, k / 2);
            int2 c = clamp(int2(low + pick), int2(0, 0), int2(wide, high) - 1);
            float wasSolid = abs(WasFar.Load(int3(c, 0)).x);
            bool same = byCloud ? wasSolid < 1e8 && wasSolid > upFar && wasSolid >= 0.6 * solid : abs(wasSolid - wasFar) <= 0.04 * wasFar + 0.3;
            float w = same ? lerp(1.0 - across.x, across.x, pick.x) * lerp(1.0 - across.y, across.y, pick.y) : 0.0;
            found += w;
            upWas += WasUp.Load(int3(c, 0)) * w;
            upTurns += WasFar.Load(int3(c, 0)).w * w;
            airWas += WasAir.Load(int3(c, 0)) * w;
            behindWas += WasBehind.Load(int3(c, 0)) * w;
        }

        foundFirm = found;

        if (found > 0.01)
        {
            float4 room = (upMost - upLeast) * 0.1 + 0.005;
            room += mend.y * saturate(1.0 - tuneF.z * 200.0) * saturate(1.0 - tuneF.z * 200.0) * 4.0;       // (as for the cloud of the whole line, above)
            float4 raw = upWas / found, held = clamp(raw, upLeast - room, upMost + room), pulled = abs(held - raw);
            float n = upTurns / found * (1.0 - saturate(max(max(pulled.r, pulled.g), max(pulled.b, pulled.a)) * 4.0) * saturate(tuneF.z));
            n = clamp(n, 0.0, most - gotUp);
            o.up = cellFill.z > 0.5 ? lerp(held, upNow, take) : lerp(held, upIn, gotUp / (n + gotUp));
            upCount = n + gotUp;
        }
    }

    // The rain: found where the middle of the rain on this line was, if nothing solid stood nearer than that then.
    o.rain = rainNow;
    o.where.y = rainFar;
    float away = rainFar > 0.0 ? rainFar : min(solid, 1e5 * scaled.x);
    if (had && WasPlace(dir * away, before))
    {
        float2 kept = WasFar.SampleLevel(Exact, before, 0).xy;
        if (abs(kept.x) >= away * 0.9)
        {
            float4 room = (rainMost - rainLeast) * 0.1 + 0.005;
            o.rain = lerp(clamp(WasRain.SampleLevel(Smooth, before, 0), rainLeast - room, rainMost + room), rainNow, take);
            if (rainFar > 0.0 && kept.y > 0.0)
                o.where.y = lerp(kept.y, rainFar, take);
        }
    }

    // Whether there is cloud or rain on this line, as it will be asked when the whole is put over the world.
    float from, to, again, until;
    bool slabbed = Slab(dir, from, to, again, until);
    // (In front of something solid, the cloud that counts is the cloud as far as that thing, not the cloud of the whole
    // line: what lies beyond a hill is not on the line as it is seen.)
    float cloudSeen = firm ? o.up.a : o.colour.a;
    bool clouded = (slabbed && solid >= from && cloudSeen > 0.02) || o.rain.a > 0.02;
    o.where.x = (firm ? solid : 1e9) * (clouded ? -1.0 : 1.0);
    o.where.z = cloudCount;
    o.where.w = firm ? upCount : 0.0;

    // The air.
    o.air = float4(0.0, 0.0, 0.0, 1.0);
    o.behind = float4(0.0, 0.0, 0.0, 1.0);
    if (ownAir && airGrid.y > 0.5)
    {
        // All the air on this pixel's own line, to the very thing that is solid on it, straight from the grid; and then
        // how the cloud and the rain on the line part it.
        //
        // The cloud: by the share of the air that counts as in front of it, which the walk found (see PSWalk) for the
        // cells round here that had cloud, each counted by how much cloud it had; kept and built up over frames, like
        // the cloud. The rain: by how much of the air is this side of the middle of it, from the grid. So of all the
        // air: what is in front of both is seen as it is; what is between them, past the nearer of the two; what is
        // beyond both, past both. The first two are set down together as the air in front (`air`), with this pixel's
        // own cloud or rain taken off the second; the last apart (`behind`), to be seen past both when the whole is
        // put over the world.
        float3 weigh = float3(0.3, 0.5, 0.2);
        float partNow = behindNow.a > 0.003 ? saturate(airNow.a / behindNow.a) : -1.0, partWas = -1.0;
        if (had && firm && foundFirm > 0.01)
            partWas = airWas.a / foundFirm;
        else if (had && !firm && skyHad)
            partWas = WasAir.SampleLevel(Smooth, skyBefore, 0).a;
        float parts = partNow < 0.0 ? (partWas < 0.0 ? 0.5 : partWas) : (partWas < 0.0 ? partNow : lerp(partWas, partNow, take));
        parts = saturate(parts);

        float3 allLight = 0.0, allShows = 1.0, allFlash = 0.0, inRain = 1.0;
        float rainPasses = 1.0, airBegin = 0.0, airSpan = 0.0;
        float2 airs = Meets(dir, AirTop());
        if (airs.y >= airs.x && airs.y > 0.0)
        {
            airBegin = max(airs.x, 0.0);
            airSpan = airs.y - airBegin;
        }

        float last = min(solid, airBegin + airSpan);
        AirTo(i.uv, airBegin, airSpan, last, allLight, allShows, allFlash);
        if (rainFar > 0.0 && o.rain.a > 0.001)
        {
            float3 rL, rT, rF;
            AirTo(i.uv, airBegin, airSpan, min(rainFar, last), rL, rT, rF);
            inRain = saturate(rL / max(allLight, 1e-9));
            rainPasses = 1.0 - o.rain.a;
        }

        float cloudPasses = slabbed && solid >= from ? 1.0 - cloudSeen : 1.0;
        float3 nearer = min(parts, inRain), further = max(parts, inRain);
        float3 between = lerp(rainPasses, cloudPasses, step(parts, inRain));     // (past whichever of the two is the nearer)
        o.air = float4(allLight * (nearer + (further - nearer) * between), parts);       // (a: the share, kept for next frame; nothing is taken off what is behind the air for it any more)
        o.behind = float4(allLight * (1.0 - further), dot(allShows, weigh));
    }
    else if (ownAir)
    {
        // (No grid: this frame's walked air, from the cells that see the same thing and found cloud on their line or
        // none as this pixel does.)
        float4 air = 0.0, behind = 0.0;
        float aired = 0.0, sawTo = 0.0;
        [unroll] for (int m = 0; m < 9; m++)
        {
            int2 step = int2(m - (m / 3) * 3, m / 3) - 1;
            int3 c = int3(clamp(cellAt + step, int2(0, 0), last), 0);
            float4 seen = Far.Load(c);
            float2 off = step - part + (mend.x > 0.5 ? shift.xy / shift.zw : 0.0);
            // (Each cell by how near it is, falling to nothing a cell and a half away, where the nine stop. Weighed by a
        // curve that was still an eighth of its most there, a cell came in or went out of the nine with a jump as a
        // pixel crossed from one block to the next: the edge of every cloud was stepped in blocks.)
        float near2 = saturate(1.0 - dot(off, off) / 2.25);
        float w = near2 * near2 + 1e-4;
            w /= 0.03 + abs(min(seen.b, 1e6 * scaled.x) - near) / max(near, 1.0);
            w *= saturate(seen.a) * ((seen.a > 1.5) == clouded ? 1.0 : 0.03);
            air += Air.Load(c) * w;
            behind += Behind.Load(c) * w;
            sawTo += min(seen.b, 1e6 * scaled.x) * w;
            aired += w;
        }

        air /= max(aired, 1e-6);
        behind /= max(aired, 1e-6);
        float share = saturate(near / max(sawTo / max(aired, 1e-6), 1.0) * 1.5);
        air.rgb *= share;
        air.a = lerp(1.0, air.a, share);
        o.air = air;
        o.behind = behind;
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

    // Planets and moons in the sky (LightBodies.hlsl). On a body without air they are all there is.
    float3 bodies = bodyMore.z > 0.5 ? BodiesSeen(dir) : 0.0;
    [branch] if (bodyMore.y < 0.001)
        return float4(min(bodies, 1e4), 0.0);

    // The ground, where the look meets it.
    float2 lands = Meets(dir, tuneF.y);
    bool down = lands.y > lands.x && lands.x > 0.0;
    float reach = down ? lands.x : 1e9;
    float3 beyond = 0.0;
    if (down)
    {
        float3 place = dir * reach, rel = place - planet.xyz;
        float3 fromSky, fromGround;
        float3 mean;
        [branch] if (recOn.w > 0.5)
            RecUnder(rel, fromSky, fromGround, mean);
        else
            AllRound(rel, fromSky, fromGround);
        float noon = max(dot(normalize(rel), sun.xyz), 0.0);
        beyond = (Sunlight(rel) * noon * SunPast(Shade(place, 2)) * (1.0 - Ridge(place, 6)) + fromSky) * 0.18 * ground.y * sunGives.rgb;
    }

    // The cloud on the way.
    float3 light = 0.0;
    float through = 1.0, reached = 0.0, counted = 0.0;
    float from, to, again, until;
    if (Slab(dir, from, to, again, until) && from < reach)
    {
        to = min(to, reach);
//@CloudProbe.hlsl
    }

    // And the air, in front of the cloud and beyond it.
    float3 l0, s0, l1, s1;
    float3 f0, f1;
    AirWalk(dir, reach, counted > 0.001 ? reached / counted : 1e9, 0.5, true, l0, s0, l1, s1, f0, f1);
    // (Held to what a picture can hold: nothing less than none, nothing past ten thousand, and a sum that came to no number at
    // all counts as none. One such cell is added into the light on every surface, and all of that light is then no number either.)
    float3 all = min(max((l0 + f0 + s0 * (light + through * (l1 + f1 + s1 * beyond))) * bodyMore.y, 0.0), 1e4);
    bodies = down ? 0.0 : min(max(bodies * s0 * s1 * through, 0.0), 1e4);
    // (a: how much of it is the sky's and not a planet's or a moon's. The two go by sliders of their own: PSGather, and WS_SkySeenCell in the game's lighting.)
    float most = dot(all, RecSeen), other = dot(bodies, RecSeen);
    return float4(all + bodies, other > 0.0 ? most / (most + other) : 1.0);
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
    rainNearToo = true;
    float2 off = (i.uv - 0.5) * 2.0 * RainReach();
    float3 place = fallsSide.xyz * off.x + fallsNorth.xyz * off.y;
    float falling = RainIn(place - planet.xyz, length(off), 1.0, float3(0.0, 0.0, 0.0)) / 1.2e-3;

    // And snow blown along the ground, where the camera is low enough to be in it: the billows that are drawn streaming
    // over the snow are full of flying flakes, and those are seen as falling ones are, flake by flake, thick inside a
    // billow and none between. (By how high each place is over the real ground under it, where that is known; where it
    // is not, by the camera's own height over the ground.)
    //
    // The map is flat, at the camera's height, and the blown snow is not: it lies on the ground, which on a hillside is
    // well below that height on one side of the camera and above it on the other. So the map does not say how much blown
    // snow there is at its own height. It says what there is on the ground under each place (g: how far the wind lifts it
    // there, by how much snow lies; a: the billows it is in), and how high the map is over that ground (b, metres: less
    // than nothing where the ground rises above it). Each flake then works out how high it is itself over the ground
    // under it, and is there or not by that (RainWith). It used to be worked out here, for the map's own height: up a
    // slope the map is under the ground and counted as lying on it, and down the slope it is high in clear air. So on
    // a hillside the flakes were all up the slope from the camera, at every height there, and there were none at the
    // camera or below it, however the camera moved.
    float loose, gain;
    float over = OverLayer(place, true, loose, gain);
    if (over > 1e5)
        over = drifty2.x;
    float lifted = 0.0, billows = 0.0;
    if (drifty.x > 0.001 && loose > 0.05)
    {
        float3 onGround = place - normalize(place - planet.xyz) * over + herePos.xyz - gusty.xyz;
        lifted = DriftLifts(onGround, gain) * loose;
        if (lifted > 0.01)
            billows = DriftBillow(onGround);
        else
            lifted = 0.0;
    }

    return float4(falling, lifted, over, billows);
}

// What the map says there is at a place of it (`m`: the map there), `up` metres above the camera's height: what is falling,
// and the snow blown along the ground if the place is within that layer over the ground under it (as Drift has it).
// DropsFor deliberately suppresses mist below 12% rainfall. Map visible
// billows above that floor, even when precipitation density is set to zero.
float DriftFlakes(float density)
{
    float amount = saturate(max(density, 0.0) * min(drifty.x, 1.5));
    return (0.12 * smoothstep(0.0, 0.006, amount) + 0.88 * sqrt(amount)) * max(tall.y, 0.01);
}

float RainWith(float4 m, float up)
{
    if (m.g <= 0.01 || m.b + up < -3.0)
        return m.r;
    float deep = drifty.y * (0.45 + 1.1 * m.g), high = max(m.b + up, 0.0) / max(deep, 0.01);
    if (high >= 1.0)
        return m.r;
    return m.r + DriftFlakes(exp(-3.2 * high) * saturate((m.a - 0.28 - 0.36 * high) * 3.0) * m.g);
}

// And the most there can be at that place at any height: what is falling, and the blown snow as it is on the ground itself.
float RainFull(float4 m)
{
    return m.r + DriftFlakes(saturate((m.a - 0.28) * 3.0) * m.g);
}

// The most rain within some ten metres of each place on that map (as a share of how far drops are drawn), 48 by 48: each
// of its cells is the most over its own eight by eight of the map and the same again all round it. A brick of the field
// of drops (RainDrops.hlsl) asks this to know whether it can hold any drops at all; whether each drop is there is still asked of the
// map itself, at the drop's own place.
float4 PSRainMost(VOut i) : SV_Target
{
    int2 middle = int2(i.pos.xy) * 8 + 4;
    // Bound each particle field separately. A powder-only brick need
    // not enqueue any falling precipitation, or vice versa.
    float2 most = 0.0;
    [loop] for (int y = -12; y < 12; y++)
        [loop] for (int x = -12; x < 12; x++)
            {
            float4 m = RainMap.Load(int3(clamp(middle + int2(x, y), 0, 383), 0));
            float total = RainFull(m);
            most = max(most, float2(m.r, total > m.r ? total : 0.0));
        }
    return float4(most, 0.0, 0.0);
}

// (r: at the camera. g: the most anywhere on the map, so the plugin knows whether there are any drops to draw at all.)
float4 PSHere(VOut i) : SV_Target
{
    float most = 0.0;
    [loop] for (int y = 0; y < 384; y += 12)
        [loop] for (int x = 0; x < 384; x += 12)
            most = max(most, RainFull(RainMap.Load(int3(x, y, 0))));
    // (b: how thick the cloud is where the camera is, 0 to 1: flying through cloud wets a windscreen with no rain falling.)
    rainNearToo = true;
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
    // (Eighth row: the light of the night, for WS_NightLight in the game's lighting. The stars, weaker under cloud, and whether this is a body without air, and
    // then how much day it has; how bright white in the sun is, and how many planets and moons follow; and for each where it stands and its light down here, past air and cloud.)
    if (i.pos.y >= 7.0)
    {
        int k = (int)i.pos.x, n = (k - 2) / 2;
        bool bare = bodyMore.y <= 0.0;
        if (k == 1)
            return float4(sunGives.rgb, max(recStar.w - 1.0, 0.0));
        float3 here = -planet.xyz;
        float4 lets = !bare && recOn.w > 0.5 ? LetsDown(here) : float4(1.0, 0.0, 1.0, 0.0);
        if (k == 0)
            return float4(recStar.rgb * lets.r, bare ? smoothstep(-0.03, 0.03, dot(-normalize(bodyGround.xyz + float3(0.0, 1e-6, 0.0)), sun.xyz)) : -1.0);
        if (k >= 2 && (k & 1) == 0)
            return recMoonAt[n];
        float4 lit = recMoonLit[n];
        if (bare)
            lit.rgb *= bodyGround.w > 0.0 ? smoothstep(0.0, 1.0, 0.5 - 0.5 * dot(normalize(bodyGround.xyz), recMoonAt[n].xyz) / max(recMoonAt[n].w, 0.01)) : 1.0;
        else
        {
            float up = saturate(dot(normalize(here), recMoonAt[n].xyz)), thick = (1.0 / max(lets.r, 0.03) - 1.0) / 0.11;
            lit.rgb *= RecMoonThrough(RecAt(here).x, up) * CloudAll(thick / max(up, 0.3), max(up, 0.3));
        }

        return lit;
    }

    if (i.pos.y >= 5.0)
    {
        int k = ((int)i.pos.y - 5) * 8 + (int)i.pos.x;
        if (k < 12)
            return roomRow[k];
        return roomBox[k - 12];
    }

    // (And in what is left of the fifth row how much light there is on level ground with the sun at each of sixteen heights, five degrees apart from 24 under the
    // level up, by the record of light, as a power of two. All nought: the game's lighting goes by its own rule of thumb, WS_Daylight.)
    if (i.pos.y >= 4.0 && i.pos.x >= 4.0)
    {
        float4 kept = 0.0;
        [branch] if (recOn.x > 0.5)
        {
            [unroll] for (int n = 0; n < 4; n++)
                kept[n] = log2(max(dot(RecRead(float2(0.0, sin(radians(-24.0 + 5.0 * (((int)i.pos.x - 4) * 4 + n)))), 2), RecSeen), 1e-9));
        }

        return kept;
    }

    if (i.pos.y >= 4.0)
        return i.pos.x < 1.0 ? float4(planet.xyz + falls4.xyz, bodyMore.y > 0.0 ? tuneF.y : 0.0) : i.pos.x < 2.0 ? float4(sun.xyz, falls3.z) : i.pos.x < 3.0 ? float4(fallsSide.w, fallsNorth.w, falls2.y, 0.0) : float4(roomsLit.x, snowLook.x, 1.0 + roomsLit.z, 0.0);     // (third: how bright the sky is mirrored, and how sharply; fourth, z: one more than how strong the sun is on the world)

    float3 facing = ProbeWay(float2(i.uv.x, i.pos.y / 4.0));
    float3 sum = 0.0;
    [loop] for (int y = 0; y < 64; y++)
    {
        float lat = (0.5 - (y + 0.5) / 64.0) * 3.1415927;
        float patch = cos(lat) * (6.2831853 / 128.0) * (3.1415927 / 64.0);
        [loop] for (int x = 0; x < 128; x++)
        {
            float3 way = ProbeWay(float2((x + 0.5) / 128.0, (y + 0.5) / 64.0));
            float4 seen = ProbeSky.Load(int3(x, y, 0));
            sum += seen.rgb * (max(dot(facing, way), 0.0) * patch * (seen.a * falls3.z + (recStar.w > 0.5 ? 0.0 : 1.0 - seen.a)));      // (the planets' and moons' own light is in the eighth row where the record is in use)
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

    return float4(sum / 3.1415927 + flashed * (0.5 * max(sunGives.r, max(sunGives.g, sunGives.b)) * ground.y), 1.0 + saturate(falls3.w));
}

//@CloudShadeRead.hlsl

// Before the game lights the world: cloud shadow on everything it drew, on a small picture...
float2 PSShade(VOut i) : SV_Target
{
    float stretch;
    float3 dir = Line(i.uv, stretch);
    float drawn = Depth.SampleLevel(Exact, i.uv, 0);
    // (Where nothing was drawn, it says so, and is left out where the shadow is laid: the ground nearest the planet's rim is
    // seen from so far that a pixel there is a kilometre of it, and mixed with the sky beside it its shadow was lost.)
    if (drawn <= 0.0)
        return 0.0;

    // How thick the cloud between here and the sun is, is added up from ten looks along the way to the sun, each standing
    // for a stretch of that way: some hundreds of metres low down, a kilometre and more higher up. Taken at the same ten
    // places for every pixel, a look was in cloud or it was not, and one look in cloud counted as its whole stretch full
    // of cloud: enough, by itself, for a deep shadow. So the shadow of any cloud, thin or thick, was a deep one with a
    // hard outline (the outline of the cloud at one of ten heights), and nothing between that and none. A thin cloud was
    // either caught by a look, and threw the shadow of a thick one, or fell between two and threw none.
    //
    // So each pixel of a block of two by two takes its ten looks at different places along the way, a quarter of a
    // stretch on from its neighbour's, and the four are joined when the shadow is laid (PSLay, which takes exactly a
    // block of them). That is forty places: a cloud thinner than a stretch is caught by one or two of the four and
    // throws a quarter or a half of a shadow, a thick one is caught by all and throws all of it, and towards the edge of
    // any cloud the shadow thins out as the cloud does.
    int2 pixel = int2(i.pos.xy);
    float along = (pixel.x & 1) != 0 ? ((pixel.y & 1) != 0 ? 0.375 : 0.625) : ((pixel.y & 1) != 0 ? 0.875 : 0.125);
    float off = abs(lens.w / (drawn + lens.z)) * stretch;
    float3 p = Stood(dir, off) * off;
    // Further out, from the pictures of the light that comes down through the cloud (CloudShadeRead.hlsl), read about as
    // wide as a pixel is there on the ground: across, and stretched along the line of sight where it comes in low.
    float3 upHere = normalize(p - planet.xyz);
    float wide = off * 2.0 * lens.x * shift.z / sqrt(max(abs(dot(dir, upHere)), 0.05));
    float mapped;
    float farLight = ShadeFar(p, wide, mapped);
    // The conditional expression compiled to a select *after* the ten cloud samples.
    // Do no local march when the far pictures have already covered this pixel.
    float passes = farLight;
    [branch] if (mapped <= 0.999)
        passes = lerp(Passes(ShadeAt(p, 10, true, along)), farLight, mapped);
    // Under cloud, with the light from all round of the lattices shown (roomsLit.w, How flat overcast light is): only what the cloud does not throw about stays in the
    // sun's sharp beam (paper 7's rule, CloudBeam); the rest comes from the whole sky, and is in the sky's light there. (The cloud's thickness is had back from what
    // Passes made of it, so the far pictures are read the same way.)
    [branch] if (roomsLit.w > 0.0 && recOn.w > 0.5)
        passes = lerp(passes, CloudBeam((1.0 / max(passes, 1e-4) - 1.0) / 0.144), roomsLit.w);
    // The light lattice also reads saturate(y) as a valid-ground flag.
    return float2(1.0 - passes, 1.0 + min(off / stretch, 960000.0) * 0.0625);
}

// ...which is then multiplied into the game's own picture of where the sun reaches (1 lit, 0 in
// shadow). The game's lighting takes it from there: only sunlight is cut, lamps and the light of
// the sky are not, and the game's haze goes over the shadow as it does over everything else.
float4 PSLay(VOut i) : SV_Target
{
    // Filter on the receiving surface. At a ridge a low-resolution shadow sample
    // can belong to the slope kilometres behind it. Compare eye-space depths
    // before mixing. The two nearest samples on each side of the centre have
    // equal total weight per jitter phase on a flat surface.
    float raw = Depth.SampleLevel(Exact, i.uv, 0);
    [branch] if (raw <= 0.0)
        return 1.0;
    float depth = abs(lens.w / (raw + lens.z));
    float inverseRange = rcp(0.20 + 0.045 * depth);
    float2 pixel = i.uv / shift.zw;
    float2 centre = floor(pixel) + 0.5;
    float2 f = pixel - centre;
    float3 wx = float3(0.25 - 0.5 * f.x, 0.5, 0.25 + 0.5 * f.x);
    float3 wy = float3(0.25 - 0.5 * f.y, 0.5, 0.25 + 0.5 * f.y);
    float sum = 0.0, total = 0.0;
    [unroll] for (int y = 0; y < 3; ++y)
    [unroll] for (int x = 0; x < 3; ++x)
    {
        float2 tap = Lit.SampleLevel(Exact, (centre + float2(x - 1, y - 1)) * shift.zw, 0);
        float d = ((tap.y - 1.0) * 16.0 - depth) * inverseRange;
        float w = wx[x] * wy[y] * saturate(tap.y) / (1.0 + d * d);
        sum += tap.x * w;
        total += w;
    }
    float shade = saturate(sum / max(total, 0.001));
    return 1.0 - shade * tuneE.x * (1.0 - roomsLit.y);
}

// Only for the pictures made outside the game (Sky.TestShadow; the game never builds this): the shadow on the ground
// worked out the long way, to measure PSShade against. The cloud between each place on the ground and the sun is added
// up from many looks along the sun's line (shift.x: how many), at the same places in every pixel, and the light volume
// is not read whatever is set (the constants handed over say there is none). The line of sight goes by the pixel's own
// place (i.pos) and not by i.uv, so that the picture can be drawn a strip at a time: all of it at once keeps a graphics
// card busy for longer than Windows lets one drawing take.
// The place can also be moved straight up or down first, by so many metres (read from Lit, which nothing else here
// uses: a full-size picture, a number for each pixel). That is for asking what the shadow would be on the ground as it
// really stands, where the picture has it drawn pulled towards the average radius as the game draws far ground.
float PSTruth(VOut i) : SV_Target
{
    float stretch;
    float2 uv = i.pos.xy * shift.zw;
    float3 dir = Line(uv, stretch);
    float drawn = Depth.Load(int3(i.pos.xy, 0));
    if (drawn <= 0.0)
        return 0.0;

    float3 p = dir * (abs(lens.w / (drawn + lens.z)) * stretch);
    p += normalize(p - planet.xyz) * Lit.Load(int3(i.pos.xy, 0)).x;
    int looks = clamp(int(shift.x + 0.5), 8, 1024);
    // (Where the far world is let down, see Stood, this is the shadow of the cloud as it is SEEN on the ground as it is seen. So
    // the line to the sun goes through the world as drawn, and each place on it is put back up by itself before the cloud is
    // asked. PSShade does not do that: it puts the ground back up, once, and follows the line through the world as it
    // stands. How far the two are apart is part of what this is here to measure. The rest is the sum that ShadeAt does.)
    [branch] if (farOff.z > 0.0)
    {
        float3 rel = p - planet.xyz;
        float r = length(rel), high = dot(rel, sun.xyz) / r, least = planet.w - 0.8 * farOff.z;
        float enters = r < least ? MeetsFrom(p, sun.xyz, least).y : 0.0, leaves = MeetsFrom(p, sun.xyz, planet.w + more.x + sunGives.w).y;
        if (high < 0.02 || leaves <= enters)
            return 0.0;
        float all = leaves - enters, sum = 0.0;
        [loop] for (int j = 0; j < looks; j++)
        {
            float along = (j + 0.5) / looks, h, rainy, open;
            float3 q = StandsAt(p + sun.xyz * (enters + all * along * along));
            sum += Cloud(q, true, length(q), h, rainy, open) * (1.0 + 1.2 * rainy) * (2.0 * along / looks);
        }

        return 1.0 - Passes(sum * all * 0.008 * ground.w * saturate(high * 8.0));
    }

    return 1.0 - Passes(ShadeAt(p, looks, true, 0.5));
}

// 3. The kept picture put over the world.
// What is put over the game's picture: light to add to it, and how much of what is there still
// shows, colour by colour (the game's picture is multiplied by the second).
struct Drawn
{
    float4 light : SV_Target0;
    float4 shows : SV_Target1;
};

// One invalid HDR sample can spread across several levels of bloom. Test the stored bits
// so even fast-math builds catch NaN, both infinities and values beyond the packed target.
bool BadWeatherPixel(float4 value)
{
    return any((asuint(value) & 0x7fffffffu) > asuint(60000.0));
}

Drawn Lay(float3 light, float shows, float3 tint)
{
    // (Seen from far off only so much of it is laid over: the rest of the game's picture shows as it is, the game's own air
    // and cloud of the planet among it. Written so that with nothing held back it is exactly the whole.)
    float ours = 1.0 - roomsLit.y;
    Drawn o;
    o.light = float4(light * ours, (1.0 - shows) * ours);
    o.shows = float4(shows * tint * ours + (1.0 - ours), shows * ours + (1.0 - ours));
    // Dual-source blending is light + scene * shows. Reject both together so an
    // invalid ray leaves the original scene visible, even where the tint was valid.
    // This is a multiplier, not radiance. Reddens peaks at 2.5. A corrupt
    // finite gain can overflow the scene even when the gain itself fits.
    if (BadWeatherPixel(o.light) || any((asuint(o.shows) & 0x7fffffffu) > asuint(4.0)))
    {
        o.light = 0.0;
        o.shows = 1.0;
    }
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
    float3 left = exp(-airStops.rgb * (8000.0 / tuneF.x * tuneE.z) * min(between, 400000.0 * scaled.x));
    return Evened(clamp(left / max(dot(left, float3(0.3, 0.5, 0.2)), 1e-4), 0.25, 2.5));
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

// The kept cloud by blocks. With the walk going through one pixel in many (real.x each way), the kept picture is good
// in the body of a cloud, where one line of sight finds much what the next does. At the cloud's outline it is not: one
// block's line of sight catches the cloud and the next block's misses it, and the outline comes out in squares the size
// of a block. Here the kept picture is taken down to one value a block: the mean of it over the block. Where the cloud
// is laid over the world (see Outlined) the outline is then drawn from these, eased from each block to the next, which
// is a slope where the squares were.
struct Blocked
{
    float4 cloud : SV_Target0;
    float4 up : SV_Target1;
    float4 far : SV_Target2;
};

Blocked PSBlocks(VOut i)
{
    Blocked o;
    int block = max((int)(real.x + 0.5), 1);
    uint wide, tall;
    Was.GetDimensions(wide, tall);
    int2 first = int2(i.pos.xy) * block, most = int2(wide, tall) - 1;
    float4 sum = 0.0, sumUp = 0.0;
    float nearest = 1e30, furthest = 0.0, count = 0.0;
    [loop] for (int y = 0; y < block; y++)
    {
        [loop] for (int x = 0; x < block; x++)
        {
            int3 at = int3(min(first + int2(x, y), most), 0);
            sum += Was.Load(at);
            sumUp += WasUp.Load(at);
            float solid = abs(WasFar.Load(at).x);
            nearest = min(nearest, solid);
            furthest = max(furthest, solid);
            count += 1.0;
        }
    }

    o.cloud = sum / count;
    o.up = sumUp / count;
    o.far = float4(nearest, furthest, 0.0, 0.0);
    return o;
}

// The cloud's outline, drawn as a slope. Where the blocks round a pixel differ a good deal in how much their cloud
// hides (which they do at an outline, and nowhere in the body of a cloud), the pixel takes the blocks' values eased
// from one block to the next, in place of its own. The body is not touched.
// `up`: the picture of the cloud in front of what is solid. There it is done only where every block round about has
// its solid things about as far off as this pixel's (`solid`): on the edge of a ship or a ridge the blocks hold cloud
// in front of two different things, and eased together they would lay one's cloud on the other.
float4 Outlined(float2 at, float4 mid, bool up, float solid)
{
    uint wide, tall;
    BlockCloud.GetDimensions(wide, tall);
    float2 cell = 1.0 / float2(wide, tall);
    float2 uv = at / max(real.x, 1.0) * cell;        // (where the pixel is among the blocks)
    float low = mid.a, high = mid.a, dim = 1e30, bright = 0.0;
    bool alike = true;
    [loop] for (int n = 0; n < 4; n++)
    {
        float2 to = uv + (float2(n & 1, n >> 1) - 0.5) * cell;
        float4 one = up ? BlockUp.SampleLevel(Exact, to, 0) : BlockCloud.SampleLevel(Exact, to, 0);
        float hides = one.a, lit = dot(one.rgb, float3(0.3, 0.5, 0.2));
        low = min(low, hides);
        high = max(high, hides);
        dim = min(dim, lit);
        bright = max(bright, lit);
        if (up)
        {
            float2 range = BlockFar.SampleLevel(Exact, to, 0).rg;
            alike = alike && range.r >= solid * 0.75 - 1.0 && range.g <= solid * 1.25 + 1.0;
        }
    }

    float edge = saturate((high - low - 0.1) / 0.3);
    // Thin cloud, and cloud in front of other cloud (span.w at 2). A thin cloud hides a fifth of what is behind it and
    // its edge is a change of a fifth, which is an outline as plain to see as a thick cloud's: so the change is also
    // taken as a share of the most there is round about, and a change of half of that is a full outline. And where a
    // cloud stands in front of another, the cloud behind hides everything already and there is no change in how much
    // is hidden at all, only in how bright it is: so a change in brightness between the blocks counts as well, a
    // quarter of the brightest of them beginning to and six tenths in full. (Brightness under a twentieth of a sunlit
    // white counts as none: in the dark a change of nothing much is a great share of nothing much.)
    if (span.w > 1.5)
    {
        edge = max(edge, saturate(((high - low) / max(high, 0.02) - 0.2) / 0.3) * saturate(high / 0.02));
        float least = 0.05 * dot(sunGives.rgb, float3(0.3, 0.5, 0.2));
        edge = max(edge, saturate(((bright - dim) / max(bright, least) - 0.25) / 0.35));
    }

    if (!alike)
        edge = 0.0;
    // (mend.w: how much of the smoothing is taken. Up to 1, that share of it: at a half the pixel is half its own and
    // half the eased blocks. Over 1, all of it, and the blocks eased over a wider stretch besides: a softer, wider slope.)
    edge *= saturate(mend.w);
    [branch] if (edge > 0.0)
    {
        // (Four readings a quarter of a block apart, each itself eased between the blocks round it: smoother than one, which runs straight from block to block and shows where they join.)
        float4 eased = 0.0;
        [loop] for (int m = 0; m < 4; m++)
        {
            float2 to = uv + (float2(m & 1, m >> 1) - 0.5) * 0.5 * max(mend.w, 1.0) * cell;
            if (up)
                eased += BlockUp.SampleLevel(Smooth, to, 0);
            else
                eased += BlockCloud.SampleLevel(Smooth, to, 0);
        }

        eased *= 0.25;

        // The outline drawn firmer (mend.z: by how much; 0, as it comes). Eased from block to block, the outline is a
        // slope a whole block wide: soft, and against a dark sky plainly a blur. The slope itself is smooth and lies in
        // the right place, though; so the middle of it is kept where it is and the slope made steeper about that
        // middle: the outline stays as smooth and comes out narrower. (It is the way lettering kept small is drawn
        // large and still has a clean edge.) How far up the slope a pixel is, is told from the most and the least
        // there is a block away all round, each itself eased between blocks so that neither jumps from one pixel to
        // the next; how much the cloud hides and how bright it is are each done so, the brightness for where one cloud
        // stands in front of another and only that changes. Where there is next to no slope, nothing is done.
        [branch] if (mend.z > 0.0)
        {
            float3 weigh = float3(0.3, 0.5, 0.2);
            float lit = dot(eased.rgb, weigh);
            float lowS = eased.a, highS = eased.a, dimS = lit, brightS = lit;
            [loop] for (int k = 0; k < 8; k++)
            {
                float round1 = k * 0.7853982;
                float2 to = uv + float2(cos(round1), sin(round1)) * cell;
                float4 one;
                if (up)
                    one = BlockUp.SampleLevel(Smooth, to, 0);
                else
                    one = BlockCloud.SampleLevel(Smooth, to, 0);
                float oneLit = dot(one.rgb, weigh);
                lowS = min(lowS, one.a);
                highS = max(highS, one.a);
                dimS = min(dimS, oneLit);
                brightS = max(brightS, oneLit);
            }

            float steep = 1.0 + mend.z, much = saturate(mend.z);
            float rise = highS - lowS, firm = saturate((rise / max(highS, 0.02) - 0.1) / 0.2);
            if (rise > 1e-4)
            {
                float t = saturate((eased.a - lowS) / rise), s = saturate((t - 0.5) * steep + 0.5);
                eased.a = lowS + rise * lerp(t, s * s * (3.0 - 2.0 * s), firm * much);
            }

            float glow = brightS - dimS, least = 0.05 * dot(sunGives.rgb, weigh), firmLit = saturate((glow / max(brightS, least) - 0.1) / 0.2);
            if (glow > 1e-6 && lit > 1e-6)
            {
                float t = saturate((lit - dimS) / glow), s = saturate((t - 0.5) * steep + 0.5);
                eased.rgb *= (dimS + glow * lerp(t, s * s * (3.0 - 2.0 * s), firmLit * much)) / lit;
            }
        }

        mid = lerp(mid, eased, edge);
    }

    return mid;
}

#ifdef NEAR_RAYS
//@CloudDrawMapLine.hlsl
//@CloudDrawWalk.hlsl
#endif
// Evaluate the same gust at the foot of the visible ray as the drifting flakes.
// No colour beyond the measured height field or on objects above the surface.
float3 WindColours(float speed)
{
    float3 colour = lerp(float3(0.025, 0.045, 0.44), float3(0.0, 0.76, 1.0), saturate(speed / 4.0));
    colour = lerp(colour, float3(0.06, 0.95, 0.16), saturate((speed - 4.0) / 3.0));
    colour = lerp(colour, float3(1.0, 0.83, 0.01), saturate((speed - 7.0) / 5.0));
    colour = lerp(colour, float3(1.0, 0.035, 0.01), saturate((speed - 12.0) / 8.0));
    return lerp(colour, 1.0, saturate((speed - 20.0) * 0.1));
}

bool WindOnGround(float3 p, out float3 paint)
{
    paint = 0.0;
    float loose, gain;
    float over = OverGround(p, loose, gain);
    if (abs(over) > 2.5)
        return false;

    float3 foot = p - normalize(p - planet.xyz) * over;
    float3 set = foot + herePos.xyz - gusty.xyz;
    float speed = GroundWind(set, gain);
    // The filtered powder channel includes transported snow. Debug pickup
    // must use only the local source cell, even under a passing plume.
    float3 d = p - nearAt.xyz;
    float2 at = float2(dot(d, nearEast.xyz), dot(d, nearNorth.xyz)) / (2.0 * nearAt.w) + 0.5;
    float source = NearGround.SampleLevel(Exact, at * float2(1.0, 0.5) + float2(0, 0.5), 0).y;
    float lift = drifty.x > 0.001 ? LiftFrom(speed) * source : 0.0;
    float white = max(dot(sunGives.rgb, float3(0.3, 0.5, 0.2)), 0.15);
    paint = WindColours(weatherLook.x > 1.5 ? 30.0 * saturate(lift) : speed) * (0.52 * white);
    return true;
}

// Filter sky coverage for the optical halo only. The disc still
// respects the exact depth of each pixel. Never average depth values.
float SunCoverage(float4 depths, float2 f)
{
    float4 open = 1.0 - sign(saturate(depths));
    return lerp(lerp(open.w, open.z, f.x), lerp(open.x, open.y, f.x), f.y);
}

// Project the solar disc into the same buffers as the sky. The taps are
// fixed on the sun, so a ridge crossing cannot leave a halo on the sky above it.
float SunOpening(float2 uv)
{
    if (any(uv < 0.0) || any(uv > 1.0))
        return 0.0;
    float reach;
    float3 ray = Line(uv, reach);
#ifdef NEAR_RAYS
    float2 earth = Meets(ray, ground.x);
    if (earth.y >= earth.x && earth.x > 0.0) return 0.0;
    float2 pos = uv * oneSize.xy;
    float coverage = SunCoverage(Depth.GatherRed(Smooth, uv), frac(pos - 0.5));
    if (coverage <= 0.0) return 0.0;
    float2 at = ((pos + oneGrid.xy) / oneLast.z + 0.5) / oneLast.xy;
    float cloud = SkyOpacity(OneA.SampleLevel(Smooth, at, 0).a, pos, at);
    float rain = oneRain.x > 0.5 ? OneFall.SampleLevel(Smooth, pos / (oneRain.z * max(oneRain.xy, 1.0)), 0).a : 0.0;
#else
    float coverage = Solid(ray, uv, reach) < 1e8 ? 0.0 : 1.0;
    float cloud = Was.SampleLevel(Smooth, uv, 0).a;
    float rain = rooms.w > 0.5 ? WasRain.SampleLevel(Smooth, uv, 0).a : RainNow.SampleLevel(Smooth, uv - shift.xy, 0).a;
#endif
    return coverage * saturate(1.0 - cloud) * saturate(1.0 - rain);
}

float SunVisible(float3 v)
{
    float2 scale = float2(0.5, -0.5) / (max(v.z, 0.05) * lens.xy);
    float2 centre = 0.5 + v.xy * scale;
    float2 radius = 0.04472 * scale;
    // Equal area rings. All pixels in a wave ask for the same samples.
    float open = SunOpening(centre);
    [loop] for (int n = 0; n < 16; n++)
    {
        float angle = 2.39996323 * n;
        open += SunOpening(centre + radius * sqrt((n + 1.0) / 17.0) * float2(cos(angle), sin(angle)));
    }
    return open / 17.0;
}

// Optical veil over both foreground and sky. The disc has its own per-pixel
// occlusion and never shines through a solid. All light enters before bloom.
Drawn SunView(float3 light, float3 dir, float solid, float shows, float3 tint)
{
    float r2 = max(0.0, 1000.0 * (1.0 - dot(dir, sun.xyz)));
    float radius = max(0.25, sunHere.y);
    float halo2 = r2 / (radius * radius);
    [branch] if ((r2 >= 1.25 || sunHere.x <= 0.0 || solid < 1e8) && (halo2 >= 50.0 || weatherLook.y <= 0.0))
        return Lay(light, shows, tint);

    float3 transmission = saturate(Sunlight(-planet.xyz));
    float3 source = clamp(sunGives.rgb, 0.0, 128.0) * transmission;
    float3 added = 0.0;
    if (solid >= 1e8)
    {
        float disc = (1.0 - smoothstep(0.80, 1.25, r2)) * (1.0 - 0.24 * saturate(r2));
        added = source * float3(1.0, 0.991, 0.972) * (disc * 68.0 * sunHere.x * saturate(shows));
    }

    float3 v = float3(dot(sun.xyz, right.xyz), dot(sun.xyz, up.xyz), -dot(sun.xyz, back.xyz));
    [branch] if (weatherLook.y > 0.0 && v.z > 0.05 && halo2 < 50.0)
    {
        float open = SunVisible(v);
        float wet = saturate(AirDamp(normalize(-planet.xyz)));
        float air = saturate(sunHere.w);
        float mist = air * (0.35 + 0.65 * wet);
        float r = sqrt(halo2);
        float3 axis = normalize(right.xyz - sun.xyz * v.x);
        float phi = atan2(dot(dir, cross(sun.xyz, axis)), dot(dir, axis) + 1e-6);
        // Uneven angular spacing and fine paired rays. No animated noise.
        float bend = phi + 0.019 * sin(9.0 * phi) + 0.013 * sin(5.0 * phi);
        float strand = pow(abs(cos(17.0 * bend)), 30.0) * (0.62 + 0.38 * cos(26.0 * phi))
                     + 0.48 * pow(abs(sin(31.0 * phi)), 18.0);
        float glint = 4.0 * open * (1.0 - open);
        float rays = sunHere.z * strand * smoothstep(0.55, 1.05, r) * exp2(-1.42 * r)
                   * (1.65 + 3.0 * glint) * (1.0 - 0.55 * mist);
        float core = 10.0 / (0.72 + halo2 * halo2);
        float wide = (0.14 + 0.42 * mist) * exp2(-0.80 * r);
        float strength = weatherLook.y * open * (1.0 - smoothstep(29.0, 50.0, halo2));
        float veil = saturate(strength * (0.24 + 0.16 * mist) * exp2(-0.64 * r) * transmission.r);
        // Concentrate the sharp halo on open sky. Only the soft optical
        // veil crosses an occluding silhouette, and only while the sun shows.
        float path = solid < 1e8 ? 0.0 : saturate(shows);
        added += source * float3(1.0, 0.935, 0.82) * strength * ((core + rays) * path + wide);
        light *= 1.0 - veil;
        tint *= 1.0 - veil;
    }
    return Lay(light + added, shows, tint);
}

// Both depths are centres of visible opacity. When they overlap the rough depth can
// fluctuate between adjacent rays. Keep a dead band and use the local base only there.
float RainFrontWeight(float rainAt, float cloudAt, float below, bool powder)
{
    if (rainAt <= 0.0) return 0.0;
    float fallback = powder ? 1.0 : smoothstep(-90.0, 90.0, below);
    if (cloudAt <= 0.0) return fallback;
    float gap = cloudAt - rainAt;
    float width = max(32.0, 0.24 * min(cloudAt, rainAt));
    return lerp(fallback, step(0.0, gap), smoothstep(0.25, 1.0, abs(gap) / width));
}

Drawn PSDraw(VOut i)
{
    float stretch;
    float3 dir = Line(i.uv, stretch);
    float solid = Solid(dir, i.uv, stretch);

    [branch] if (weatherLook.x > 0.5 && solid < 5000.0 && nearAt.w > 1.0)
    {
        float3 paint;
        if (WindOnGround(dir * solid, paint))
            return Lay(paint, 0.22, 1.0);
    }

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

#ifdef NEAR_RAYS
    // (All of it from this frame's own rays, with nothing kept: CloudDrawNear.hlsl.)
    float4 cloud, rain, air, behind;
    float3 flash, rainFlash;
    float rainAt, driftOpacity, shadow = 0.0, cloudAt, cutBy = 0.0, plains = 0.0, middleAt = 0.0;
    OneTake(i.pos.xy, i.uv, dir, solid, cloud, rain, rainAt, air, behind, flash, rainFlash, cloudAt, driftOpacity);
    bool clouded = cloud.a > 0.02 || rain.a > 0.02;
#else
    // The cloud itself, unless something solid is nearer than it.
    float from, to, again, until;
    bool cloudy = Slab(dir, from, to, again, until) && solid >= from;
    float4 cloud = cloudy ? Was.Load(int3(i.pos.xy, 0)) : float4(0.0, 0.0, 0.0, 0.0);
    // (Its outline smoothed: see Outlined. Where something solid is in the way the cloud in front of it is drawn, further down, and that is smoothed there.)
    [branch] if (span.w > 0.5 && real.x > 1.5 && cloudy && solid >= 1e8)
        cloud = Outlined(i.pos.xy, cloud, false, solid);
    // The rain, from its own picture: as kept and built up (PSKeep), or where nothing is kept, this frame's as it comes.
    bool keptRain = rooms.w > 0.5;
    float4 rain = keptRain ? WasRain.Load(int3(i.pos.xy, 0)) : RainNow.SampleLevel(Smooth, i.uv - shift.xy, 0);
    float rainAt = keptRain ? WasFar.Load(int3(i.pos.xy, 0)).y : RainFar.SampleLevel(Exact, i.uv - shift.xy, 0).a * scaled.z;
    bool clouded = cloud.a > 0.02 || rain.a > 0.02;

    // The small picture's cells round here: the nearest and the eight about it, joined up into a
    // full-size one by how near each is. A cell only counts for much if what it saw was like
    // what is here: about as far off (so the air in front of a ship is not smeared with the sky
    // beside it), and with cloud on its line if there is cloud here, or without if there is
    // not (its air is split at the cloud, and is not the same thing as the air of a line with
    // none). Averaging nine is also what smooths the air, which is not built up over frames.
    float2 size = 1.0 / shift.zw, at = (i.uv - shift.xy) * size - 0.5, corner = floor(at + 0.5), part = at - corner;
    float4 air = 0.0, behind = 0.0, upTo = 0.0;
    float3 flash = 0.0, rainFlash = 0.0;
    float cut = 0.0;
    bool keptAir = tuneC.z > 0.5 && rooms.w > 0.5;      // the air built up over frames (PSKeep): then only the rest is joined up here
    float shadow = 0.0, weights = 0.0, aired = 0.0, cloudAt = 0.0, sawTo = 0.0, beganAt = 0.0, middleAt = 0.0, plains = 0.0;
    // The grid has already resolved air and extinction in PSKeep. With the shadow already laid
    // and neither flash lit, none of the nine Far, Flash or RainFar taps contribute. Keep the
    // original gather for unshaded receivers, light strikes and every non-grid path.
    bool resolved = keptAir && airGrid.y > 0.5 && (tuneF.w == 1.0 || tuneE.x == 0.0)
                    && flashAt[0].w <= 0.0 && flashAt[1].w <= 0.0;
    [branch] if (!resolved)
    {
        [unroll] for (int n = 0; n < 9; n++)
        {
            float2 step = float2(n - (n / 3) * 3, n / 3) - 1.0;
            float2 cell = (corner + step + 0.5) * shift.zw;
            float4 seen = Far.SampleLevel(Exact, cell, 0);
            float2 off = step - part;
            // (Each cell by how near it is, falling to nothing where the nine stop: see PSKeep.)
            float near2 = saturate(1.0 - dot(off, off) / 2.25);
            float weight = near2 * near2 + 1e-4;
            weight /= 0.03 + abs(min(seen.b, 1e6 * scaled.x) - min(solid, 1e6 * scaled.x)) / max(min(solid, 1e6 * scaled.x), 1.0);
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
            rainFlash += RainFar.SampleLevel(Exact, cell, 0).rgb * weight * has;
            cut += struck.a * weight;
            cloudAt += min(seen.r, 400000.0 * scaled.x) * weight * has;
            // (Where the cloud and rain on a line begin and where their middle is, for what a solid thing hides of them: joined
            // up between the cells by nearness alone, and only from cells that had any. The weights above lean hard towards the
            // cells that saw something as far off as what is here, which on a hillside is one cell or another by turns: taken
            // by those, a far slope in rain came out in square patches, rain on one and none on the next.)
            float plain = seen.a > 2.25 ? exp(-dot(off, off) * 0.45) : 0.0;
            beganAt += min(seen.g, 400000.0 * scaled.x) * plain;
            middleAt += min(seen.r, 400000.0 * scaled.x) * plain;
            plains += plain;
            sawTo += min(seen.b, 1e6 * scaled.x) * weight * has;
            aired += weight * has;
        }

        shadow /= weights;
    }
    bool haveAir = aired > weights * 0.0005;
    air /= max(aired, 1e-6);
    behind /= max(aired, 1e-6);
    flash /= max(aired, 1e-6);
    rainFlash /= max(aired, 1e-6);
    if (keptAir)
    {
        air = WasAir.Load(int3(i.pos.xy, 0));
        behind = WasBehind.Load(int3(i.pos.xy, 0));
        // (With the air grid, its fourth number is not how much shows through the air in front: that has been taken off
        // the cloud and the rain already, each for itself. See PSKeep.)
        if (airGrid.y > 0.5)
            air.a = 1.0;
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
    // (How much of the line's cloud lies beyond the solid thing is told from the two kept pictures themselves: by how much
    // less the cloud in front of the thing hides than the cloud of the whole line. Both have been built up over frames and
    // are steady. It was told from this frame's small rough picture, which is different in every pixel and every frame:
    // wherever the ground stands up into the cloud a little, each pixel took one picture or the other by turns, and a field
    // of fair-weather cloud over high ground was a mess of specks. A tenth of a difference counts for nothing, which is
    // about how far the two pictures differ of themselves; from four tenths the thing has its own picture outright.)
    float4 cloudTo = WasUp.Load(int3(i.pos.xy, 0));       // (built up over frames in PSKeep)
    [branch] if (span.w > 0.5 && real.x > 1.5 && solid < 1e8)
        cloudTo = Outlined(i.pos.xy, cloudTo, true, solid);
    // (And by how much less LIGHT the cloud in front of the thing gives than the cloud of the whole line, as well as by how
    // much less it hides. The very edge of a cloud hides next to nothing, a hundredth or two, but with the sun behind it
    // it is the brightest part of the cloud. Going by how much is hidden alone, and counting anything under a twenty-fifth
    // as too little to judge, that edge was never taken to be behind anything: the outline of every cloud beyond a hill,
    // a roof or the horizon was drawn on it as a thin bright line, plainest in a dark scene.)
    float lightAll = dot(cloud.rgb, float3(0.3, 0.5, 0.2)), lightTo = dot(cloudTo.rgb, float3(0.3, 0.5, 0.2));
    float least = 2e-5 * dot(sunGives.rgb, float3(0.3, 0.5, 0.2));
    // (In front of anything solid, the cloud as far as that thing, and nothing else: it is kept for every pixel now, with
    // that pixel's own depth. It used to be rough, and was only brought in where it differed from the cloud of the whole
    // line by more than an eighth: under that, the whole line's cloud was drawn over the solid thing, what lay beyond
    // it and all, and cloud past the horizon showed faintly through the ground.)
    float cutBy = solid < 1e8 ? 1.0 : 0.0;
    if (solid < 1e8)
        cloud = lerp(cloud, cloudTo, cutBy);

    // On the very edge of something near (a ridge against the sky, a ship) none of the small
    // picture's cells round about may have seen it: all of them looked past it at the sky. The
    // air they have is the air of a line that goes on for ever, bright at sunset, and laid on
    // the near thing it drew a glowing line round every dark outline. Where what is here is
    // much nearer than anything the cells saw, it gets no more of their air than its own
    // distance is of theirs: next to none, which is what a near thing has in front of it.
    if (tuneC.z > 0.5)
    {
        float share = saturate(min(solid, 1e6 * scaled.x) / max(sawTo, 1.0) * 1.5);
        if (share < 1.0)
        {
            if (!keptAir)       // (what is kept has had this done to it already)
            {
                air.rgb *= share;
                air.a = lerp(1.0, air.a, share);
            }

            flash *= share;
        }
    }
#endif

    // Resolve the order on this ray. Use the same premultiplied weights before
    // and after atmospheric extinction, including the near powder bank.
    float cloudOnly = cloud.a;
    float3 cloudLight = cloud.rgb;
#ifdef NEAR_RAYS
    bool localBank = driftOpacity > 0.001;
#else
    bool localBank = drifty.x > 0.001 && rainAt <= drifty.w;
#endif
    float frontRain = RainFrontWeight(rainAt, cloudAt, UnderBase(-planet.xyz), localBank);
    float showRain = 1.0 - cloudOnly * (1.0 - frontRain), showCloud = 1.0 - rain.a * frontRain;
    cloud = float4(rain.rgb * showRain + cloudLight * showCloud, 1.0 - (1.0 - rain.a) * (1.0 - cloudOnly));

#ifdef NEAR_STRUCK
    // (Only in the shader that draws frames with a flash in them: CloudDrawFlash.hlsl.)
    flash = Struck(i.pos.xy, i.uv, cloudAt, cloudOnly, cloudLight, showCloud, flash);
#endif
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
        // (How far off the cloud is, from the cells round here that have cloud on their lines and from no others. It was taken
        // from all of them, and at the edge of a cloud or of a sheet of rain most have none: what those hold for a distance is
        // not the cloud's at all, tens of kilometres, and the edge was reddened as if it were that far off. Every cloud seen
        // through rain, and every sheet of rain, had an orange fringe. With no such cell near, it is not reddened.)
        float cloudFar = plains > 1e-6 ? middleAt : 0.0;
        // (Where the solid thing is behind all of the cloud, the cloud is as far off as it is against the sky beside it, and is
        // reddened alike. It was taken as half the way to the solid thing wherever there was one: looked down on from high
        // up, the cloud over the ground was bluer than the same cloud past the edge of the planet, with a line between them
        // along the horizon.)
        float cloudDist = lerp(cloudFar, min(0.5 * solid, cloudFar), cutBy);
        // The rain is reddened by the air in front of the rain, the cloud by the air in front of the cloud, each by its own
        // distance, and then the nearer is put over the further. (They were joined first and the whole reddened by one
        // distance, the middle of the two, each counted by how much it hid. Where a cloud is seen through a sheet of rain
        // the rain is a few hundred metres off and the cloud tens of kilometres, and how much the rain hides is rough
        // from pixel to pixel: so that middle jumped about between near and far, and the cloud behind the rain was a
        // speckle of pink and white.)
        // (How much of that is wanted is set: snowy.w. In full it is what the air does, and with a good deal of haze set that
        // is a great deal: cloud forty kilometres off goes a flat orange-pink, each far cloud a blot of it.)
        // (The cloud's own light has been reddened already, step by step, in the walk. Only the air beyond the cloud is
        // still reddened here, and only when it was walked: read from the air grid, it is already as it is seen from
        // the camera, and reddened again it was an orange haze behind every thin edge of cloud.)
        float3 warmCloud = 1.0;
        float3 warmBehind = airGrid.y > 0.5 ? 1.0 : (cloudOnly > 0.001 ? lerp(1.0, Reddens(dir, cloudDist), snowy.w) : 1.0);
        // (With the air grid nothing is taken off the cloud and the rain here for the air in front of them as one number,
        // as it used to be: the cloud has had it done step by step in the walk, and the rain has it here, colour by
        // colour, from the grid.)
        float3 warmRain = rain.a > 0.001 && rainAt > 0.0 ? (airGrid.y > 0.5 ? AirShowsTo(dir, i.uv, rainAt) : lerp(1.0, Reddens(dir, rainAt), snowy.w)) : 1.0;
        float3 joined = rain.rgb * warmRain * showRain + cloudLight * warmCloud * showCloud;
        // (And what is beyond them both, by the air in front of the cloud if there is cloud, of the rain if not.)
        // (Only as far as they are in the way. A wisp of cloud an eighth solid used to give the whole of its colour to the
        // sky seen through it: the sky just round the edge of every far cloud was tinted as the cloud was, and the sky a
        // pixel further out, with no cloud on its line, was not. An outline, yellow or pink, round every far cloud.)
        float3 warmed = airGrid.y > 0.5 ? 1.0 : lerp(lerp(1.0, warmRain, saturate(rain.a)), warmBehind, saturate(cloudOnly));
#ifdef NEAR_STRUCK
        rainFlash *= warmRain;      // (through the air before the rain, like its own light: without it far rain stood out blue-white and square in brown haze)
#endif
        // (And lightning's light on all of it, this frame's: it is not in anything that is built up over frames.)
        // (On the rain as far as the rain shows past the cloud, like its own light: whole, the lit rain was seen through the top of the storm it falls from.)
        float3 added = air.rgb + flash + air.a * rainFlash * showRain + air.a * (joined + through * behind.rgb * warmed);
        float3 tinted = Reddens(dir, solid) * Stars(dir, solid, added);

        // Lightning: the bolt itself, where it is not behind anything solid; dimmed by the air it is seen through, and by
        // the cloud if it is beyond the cloud on this line.
        [unroll] for (int f = 0; f < 2; f++)
        {
            if (flashAt[f].w > 0.0 && flashTo[f].w >= 0.0)
            {
                float boltFar;
                float bolt = Bolt(dir, AsDrawn(flashAt[f].xyz), AsDrawn(flashTo[f].xyz), flashTo[f].w, flashHue[f].w, boltFar);
                if (bolt > 0.002 && boltFar < solid)
                    added += lerp(flashHue[f].rgb, 1.0, 0.5) * (bolt * flashAt[f].w * 8.0 * ground.y * max(sunGives.r, max(sunGives.g, sunGives.b)) * air.a * (clouded && boltFar > cloudAt ? through : 1.0));
            }
        }

        float showsHere = air.a * through * behind.a * shaded;
        return SunView(added, dir, solid, showsHere, tinted);
    }

    // The game's air: shafts as a dimming and brightening of the picture. Shadowed air is darker,
    // but never dark: the sky still lights it. Seen from above the base, the air under it is behind the cloud.
    float seen = lerp(1.0, 1.0 - cloud.a, saturate(air.a));
    float shafts = 1.0 - 0.55 * (1.0 - exp(-air.g * tuneE.y * 1.5)) * seen;
    float3 beams = Sunlight(-planet.xyz) * float3(1.0, 0.95, 0.85) * air.b * tuneE.y * ground.y * sunGives.rgb * 0.6 * seen;
    float shows = (1.0 - cloud.a) * shaded * shafts;
    return SunView(cloud.rgb * shafts + beams, dir, solid, shows, Stars(dir, solid, cloud.rgb * shafts + beams));
}

// Filling the light volume, a level at a time from the top of the weather down (volFill.x: which). Above the top there is
// no cloud, so the top level is all nothing. For a place on any other level: the cloud between it and where its line to
// the sun comes up through the level above, looked at a few times along that stretch, and then whatever that place on the
// level above has already been found to have over it (LightAbove). So every place is worked out from the one stretch
// below the next level, however far its line to the sun goes on through the cloud: with the sun low that is tens of
// kilometres, and looking all along it from every place in the grid would cost what the grid is there to save.
// (Kept as eight thousandths of the sum, as ShadeAt has it, so that it fits what the picture can hold.)
float4 PSVolume(VOut i) : SV_Target
{
    float count = volFill.y, level = volFill.x;
    float2 c = (i.uv - 0.5) * 2.0 / VolEdge;
    float rho = length(c);
    if (rho >= 1.0)
        return float4(0.0, 0.0, 0.0, 1.0);     // (all the light gets past: a place just inside the rim is read between it and this)
    float along = rho * volEast.w / max(1.0 + volEast.w / volUp.w - rho, 1e-4);
    [branch] if (farOff.w > 0.0)
        along = volEast.w * (exp(rho / farOff.w) - 1.0);        // (the cells of a large planet: see VolPlace, which this undoes)
    float turn = along / planet.w;
    float3 n = volUp.xyz * cos(turn) + (volEast.xyz * c.x + volNorth.xyz * c.y) / max(rho, 1e-5) * sin(turn);
    float deep = more.x + sunGives.w;
    float r = planet.w + pow(level / (count - 1.0), 1.0 / VolBow) * deep;
    float3 p = planet.xyz + n * r;

    // (Whether the ground stands between the place and the sun: the long shadow of a mountain across the cloud at
    // sunset. Asked here once for each place of the grid, and no longer at every step of every line through the cloud.)
    float ridge = Ridge(p, 12);
    if (level > count - 1.5)
        return float4(0.0, 0.0, ridge, 1.0);

    // Straight over it: the cloud up to the level above, and what that level has over it. (This is for the light of the
    // sky, which comes down from all round: how much cloud is over a place says how much open sky it has.)
    float next = planet.w + pow((level + 1.0) / (count - 1.0), 1.0 / VolBow) * deep;
    float4 over = LightAbove.SampleLevel(Smooth, i.uv, 0);
    int looksUp = clamp(int(ceil((next - r) / 250.0 / scaled3.x)), 1, 4);
    float up = 0.0;
    [loop] for (int k = 0; k < looksUp; k++)
    {
        float3 q = p + n * ((next - r) * (k + 0.5) / looksUp);
        float h, rainy, open;
        LookWide = (next - r) / looksUp;
        LookRise = LookWide;
        up += Cloud(q, false, length(q), h, rainy, open) * (1.0 + 1.2 * rainy);
    }

    up = up * ((next - r) / looksUp) * 0.008 + over.g;

    // Towards the sun, the same way: as far as the level above, and what the place where the line meets it has beyond.
    // (And how much of the sun's light comes past all that, for the shadow on the ground: see VolShade. What
    // the level above has is read between its cells here as well, and the same thing holds for it, so it goes on as light.)
    float toSun = 0.0, light = 1.0;
    float far = MeetsFrom(p, sun.xyz, next).y;
    if (dot(n, sun.xyz) >= 0.02 && far > 0.0)
    {
        int looks = clamp(int(ceil(far / 250.0 / scaled3.x)), 1, 8);
        [loop] for (int j = 0; j < looks; j++)
        {
            float3 q = p + sun.xyz * (far * (j + 0.5) / looks);
            float h, rainy, open;
            LookWide = far / looks;
            LookRise = LookWide * abs(dot(sun.xyz, n));
            toSun += Cloud(q, false, length(q), h, rainy, open) * (1.0 + 1.2 * rainy);
        }

        float inside;
        float3 at = VolPlace(p + sun.xyz * far - planet.xyz, inside);
        float4 beyond = LightAbove.SampleLevel(Smooth, at.xy, 0);
        light = Passes(toSun * (far / looks) * 0.008 * ground.w + (inside > 0.5 ? Thickness(beyond.a) : 0.0));
        toSun = toSun * (far / looks) * 0.008 + (inside > 0.5 ? beyond.r : 0.0);
    }

    return float4(toSun, up, ridge, light);
}

// Filling the air grid, a sheet at a time from the camera outwards (airGrid.x: which): the sheet in front, and the stretch
// of air between that one and this.
struct AirSheet { float4 light : SV_Target0; float4 shows : SV_Target1; float4 flash : SV_Target2; };

AirSheet AirStep(VOut i)
{
    AirSheet o;
    o.light = 0.0;
    o.shows = 1.0;
    o.flash = 0.0;
    float count = airGrid.z, sheet = airGrid.x;
    if (sheet > 0.5)
    {
        int4 c = int4(i.pos.xy, 0, 0);
        o.light = AirPrevLight.Load(c);
        o.shows = AirPrevShows.Load(c);
        o.flash = AirPrevFlash.Load(c);
    }

    float stretch;
    float3 dir = Line(i.uv, stretch);
    float2 air = Meets(dir, AirTop());
    if (air.y < air.x || air.y <= 0.0)
        return o;
    float begin = max(air.x, 0.0), span = air.y - begin;
    if (span <= 1.0)
        return o;

    float t0 = begin + span * (sheet / count) * (sheet / count), t1 = begin + span * ((sheet + 1.0) / count) * ((sheet + 1.0) / count);
    // (Each place of the grid looks a little way off the middle of its stretch, its own way and always the same: so the
    // edge of a shadow in the air does not come out as steps from one sheet to the next.)
    float at = 0.5 + (Blue.Load(int3(int2(i.pos.xy) & 63, 0)) - 0.5) * 0.5;
    float3 given, givenFlash, passes;
    AirPiece(dir, t0, t1, at, given, givenFlash, passes);
    o.light.rgb += o.shows.rgb * given;
    o.flash.rgb += o.shows.rgb * givenFlash;
    o.shows.rgb *= passes;
    return o;
}

// Write the grid and the next step's inputs together. Both round to the same half precision.
AirSheet PSAirFill(VOut i, out float4 nextLight : SV_Target3, out float4 nextShows : SV_Target4, out float4 nextFlash : SV_Target5)
{
    AirSheet o = AirStep(i);
    nextLight = o.light;
    nextShows = o.shows;
    nextFlash = o.flash;
    return o;
}

// The table of cells: for one square of the grid, what its cell is doing now. (cellFill.x: 1 for the large cells, 3 for
// the small ones, which are worked out after the large and take their rising from the large one they stand round.)
// (old weather only)

// With the table of cells: where each cell's tower stands now, and how wide it is. Worked out here once a frame for
// each cell, from the table itself as the cloud reads it, so the cloud has only to read the answer (see CellTry).
// (cellFill.x: 1 for the large cells, 3 for the small.)
// (old weather only)

// The map of where cloud can be: for one place on the planet, the lowest cloud can begin and the highest it can reach
// (see Span, and where the walk uses it). Worked out from what the cloud itself goes by (see Cloud): how far its base is
// raised here, over high ground and in dry air; how high the top of the layer can come by the settings; whether the map
// has any cloud here; and whether the air is rising, without which there is no tower. Every reading the cloud could take
// anywhere in this place or a little outside it is looked at (the cloud reads the maps eased from one of their cells to
// the next, so what it reads lies between the cells round about), and the widest answer is kept: the map must never say
// clear where there is cloud. Saying cloud where it is clear only costs the walk a few steps.
// (old weather only)

// And a level, once worked out, copied into its place in the volume.
float4 PSVolumeCopy(VOut i) : SV_Target
{
    return LightAbove.SampleLevel(Exact, i.uv, 0);
}";

        [StructLayout(LayoutKind.Sequential)]
        private struct Constants
        {
            public Vector4 Planet, Ground, Sun, Lens, Right, Up, Back, More, WeatherLook, TuneB, TuneC, TuneD, Shift, WasRight, WasUp, WasBack, WasAt, TuneE, TuneF, TuneG, TuneH, SunGives, Rise, Reach, Form, Stormy, Stormy2, Airy, SunHere, Eyes, Hazy, Tall, Lasts, Gusty, HerePos, Falls, Falls2, Falls3, FallsSide, FallsNorth, FallsUp, FallsAt, RainWay, Rooms, RoomA0, RoomA1, RoomA2, RoomB0, RoomB1, RoomB2, RoomC0, RoomC1, RoomC2, RoomD0, RoomD1, RoomD2, BoxA, BoxB, BoxC, BoxD, Falls4, LampAt0, LampAt1, LampAt2, LampAt3, LampAt4, LampAt5, LampAt6, LampAt7, LampHue0, LampHue1, LampHue2, LampHue3, LampHue4, LampHue5, LampHue6, LampHue7, LampAim0, LampAim1, LampAim2, LampAim3, LampAim4, LampAim5, LampAim6, LampAim7, FlashAt0, FlashAt1, FlashTo0, FlashTo1, FlashHue0, FlashHue1, Trust, Trust2, Drifty, DriftMore, NearAt, NearEast, NearNorth, SnowLook, Snowy, VolUp, VolEast, VolNorth, Real, VolFill, Shape2, Drive, Cells, Cells2, CellFill, AirCells, TestWalk, Span, Mend, ShapeMid, ShapeEast, ShapeNorth, ShapeFill, Scaled, MapFine, Scaled2, Scaled3, HereUp, FarOff, AirStops, AirTakes, AirOver, AirAlbedo, AirGives, AirMore, AirDust, AirMist, AirGlow, AirFar, RoomsLit, Dusty, Dusty2, LocalWeather, RidgeFlow, Dusty3, AirRight, AirUp, AirBack, AirFrom, GustSmall, GustAlong, GustUp, GustFoot;
        }

        private const int PuffSide = 128;

        private static Device _device;
        private static DeviceContext _context;
        private static VertexShader _vs;
        private static Task _shadersMaking;

        /// <summary>Every shader this draws with: its text, its name in the text, and what kind it is.</summary>
        internal static void Shaders(System.Collections.Generic.List<string[]> into)
        {
            foreach (string one in new[] { "VS:vs_5_0", "PSWalk:ps_5_0", "PSKeep:ps_5_0", "PSDraw:ps_5_0", "PSShade:ps_5_0", "PSLay:ps_5_0", "PSProbe:ps_5_0", "PSGather:ps_5_0", "PSHere:ps_5_0", "PSRainMap:ps_5_0", "PSRainMost:ps_5_0", "PSRain:ps_5_0", "PSSoft:ps_5_0", "PSVolume:ps_5_0", "PSVolumeCopy:ps_5_0", "PSAirFill:ps_5_0", "PSShapeFill:ps_5_0", "PSBlocks:ps_5_0" })
                ShadersOf(one, into);
            LightShaders(into);
            into.Add(new[] { GustText, "PSRainDust", "ps_5_0" });      // (the dust in the air: DustAir.hlsl)
            RainDrops.Shaders(GustText, into);
            EdgeDrips.Shaders(GustText, into);
            Splashes.Shaders(GustText, into);
            ConditionsCard.Shaders(into);
            CloudMaps.Shaders(into);
            CloudShade.Shaders(into);
            LightLattice.Shaders(into);     // (the light from all round: LightLattice.cs)
            MoonShaders(into);              // (the shadows by moonlight: MoonShadow.cs, SkyMoon.cs)
            Borders.Shaders(into);          // (the view of where one way of drawing ends and the next begins: Borders.cs)
            CloudDraw.Shaders(into);        // (the new drawing of the cloud: the near rays, the map and the cut, CloudDraw.cs)
        }
        private static PixelShader _walk, _keep, _draw, _shadeShader, _lay, _probeShader, _gatherShader, _rainShader, _rainDustShader;
        // The rain's own small picture and what goes with it (PSRain), and the two full-size pictures that take turns keeping it.
        private static Texture2D _rainNow, _rainFar, _rainSoft;
        private static RenderTargetView _rainNowTarget, _rainFarTarget, _rainSoftTarget;
        private static ShaderResourceView _rainNowView, _rainFarView, _rainSoftView;
        private static PixelShader _softShader;
        private static readonly Texture2D[] KeptRain = new Texture2D[2];
        private static readonly RenderTargetView[] KeptRainTarget = new RenderTargetView[2];
        private static readonly ShaderResourceView[] KeptRainView = new ShaderResourceView[2];
        private static Texture2D _probe, _skyLight;
        private static RenderTargetView _probeTarget, _skyLightTarget;
        private static ShaderResourceView _probeView, _skyLightView;
        private static int _probeTurn;
        private static Vector3D _probeCamera;           // where the camera was, which way the sun stood and what the weather's clock said when the sky's light was last worked out
        private static Vector3 _probeSun;
        private static double _probeClock;
        private static bool _probeFlashed;              // it was worked out while there was lightning

        /// <summary>
        /// Whether the sky's light for the world is worked out anew in this frame: one frame in four, or in eight, sixteen or thirty-two ("Sky light updates" of the PERFORMANCE page,
        /// PerfPage.SkyLight). Then still in the next of those one in four if the camera has gone two hundred metres since, the sun a quarter of a degree, or the weather ten of its seconds, and at once after a flash.
        /// </summary>
        private static bool SkyLightDue(Vector3D camera, Vector3 sun)
        {
            if (++_probeTurn % 4 != 0)
                return false;
            double clock = CloudMaps.DrawnClock;
            int longer = (int)PerfPage.Value(PerfPage.SkyLight);
            if (longer > 1 && _skyLightReady && !_probeFlashed && _probeTurn % (4 * longer) != 0 && Vector3D.DistanceSquared(camera, _probeCamera) < 40000.0
                && Vector3.DistanceSquared(sun, _probeSun) < 1.9e-5f && Math.Abs(clock - _probeClock) < 10.0)
                return false;
            _probeCamera = camera;
            _probeSun = sun;
            _probeClock = clock;
            return true;
        }

        // Rain and cloud at the camera come back through three staging textures.
        private static PixelShader _hereShader, _rainMapShader, _rainMostShader;
        private static Texture2D _rainMost;
        private static RenderTargetView _rainMostTarget;
        private static ShaderResourceView _rainMostView;
        private static Texture2D _rainMap;
        private static RenderTargetView _rainMapTarget;
        private static ShaderResourceView _rainMapView;
        private static volatile float _hereAround, _hereCloud;

        /// <summary>How thick the cloud is where the camera is, 0 (clear air) to 1, as drawn; 0 if it is not known just now, and where there is no air for cloud.</summary>
        public static float CloudHere => Planets.AirHere && _hereTicks != 0 && System.Diagnostics.Stopwatch.GetTimestamp() - _hereTicks < System.Diagnostics.Stopwatch.Frequency ? _hereCloud : 0f;
        private static Texture2D _here;
        private static RenderTargetView _hereTarget;
        private static ShaderResourceView _hereView;
        private static readonly Texture2D[] HereCopies = new Texture2D[3];
        private static readonly Query[] HereDone = new Query[HereCopies.Length];
        private static readonly Vector3D[] HereAskedAt = new Vector3D[HereCopies.Length];
        private static readonly long[] HereIssued = new long[HereCopies.Length];
        private static int _hereSlot;
        private static Vector3D _hereAt;
        private static volatile float _hereRain;
        private static long _hereTicks;
        // The copies are recorded on a deferred context. The immediate context must
        // see the event after the copy before it maps the staging resource. Poll once
        // without flushing. Some drivers reject a non-waiting Map even after a copy.
        private static bool CopyReady(DeviceContext reads, Query done)
        {
            return reads.GetData(done, AsynchronousFlags.DoNotFlush, out int ready) && ready != 0;
        }

        private static bool ReadHere(DeviceContext reads, int slot)
        {
            long issued = HereIssued[slot];
            if (issued == 0) return true;
            if (!CopyReady(reads, HereDone[slot])) return false;
            if (System.Diagnostics.Stopwatch.GetTimestamp() - issued >= System.Diagnostics.Stopwatch.Frequency)
                return true;

            Texture2D from = HereCopies[slot];
            DataBox box = reads.MapSubresource(from, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
            if (box.DataPointer == IntPtr.Zero) return true;
            try
            {
                float* sample = (float*)box.DataPointer;
                float rain = sample[0], around = sample[1], cloud = sample[2];
                if (!float.IsNaN(rain) && !float.IsInfinity(rain))
                {
                    _hereRain = Math.Max(rain, 0f);
                    _hereAround = float.IsNaN(around) || float.IsInfinity(around) ? 0f : Math.Max(around, 0f);
                    _hereCloud = float.IsNaN(cloud) || float.IsInfinity(cloud) ? 0f : MathHelper.Clamp(cloud, 0f, 1f);
                    _hereAt = HereAskedAt[slot];
                    _hereTicks = issued;
                }
            }
            finally
            {
                reads.UnmapSubresource(from, 0);
            }
            return true;
        }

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

            return "Sky light on the world: " + (WeatherState.SkyLight <= 0.00001f ? "off (set to 0)" : !WeatherState.OwnAir ? "off (needs \"Our own air\")" : Planets.Now.Bare != null ? "none, there is no air here and so no sky to give it" : "on")
                + "; worked out " + SkyLightMade + " times, handed to the game's lighting " + SkyLightHanded + " times; the game's lighting shader "
                + (patched ? "has our change in its folder (it is in use after a shader reload)." : "does NOT have our change: press Shaders.");
        }

        /// <summary>The light the sky sends to a surface facing each way (8 by 4, all round), for the game's lighting to use; null until there is one.</summary>
        /// <summary>The sky itself by direction (32 by 16, all round), for the game's lighting to mirror in glossy and wet surfaces; null until there is one.</summary>
        public static ShaderResourceView SkySeen => SkyLight != null ? _probeView : null;

        public static ShaderResourceView SkyLight => _skyLightReady && (_skyReaches > 0f && WeatherState.SkyLight > 0.00001f || _bodiesIn > 0) && !Faults.Clouds.Stopped && WeatherState.SkyModel && WeatherState.OwnAir ? _skyLightView : null;
        private static Buffer _constants, _shadeConstants;
        private static BlendState _blend, _multiply;
        private static DeviceContext _shadeContext;
        private static Texture2D _shade;
        private static RenderTargetView _shadeTarget;
        private static ShaderResourceView _shadeView;
        private static int _shadeWide, _shadeTall, _shadeVersion = -1;

        // Bound the two smooth screen-space lighting buffers by pixel count.
        // Preserve half resolution through 1440p. At UHD each shadow sample covers
        // 3x3 pixels. Use the same grid for the whole session at a fixed resolution.
        internal static int WeatherPixelStep(int width, int height)
        {
            return Math.Max(2, (int)Math.Round(Math.Sqrt((double)width * height / (1280.0 * 720.0))));
        }
        private static long _shadedTicks;       // when cloud shadow last went into the game's own sunlight

        /// <summary>The shadow of cloud on what was in view in the last frame (PSShade: red how much of the sun it keeps off, green how much there is there at all), for the light from all round; null: none was worked out.</summary>
        internal static ShaderResourceView ShadeSeen => System.Diagnostics.Stopwatch.GetTimestamp() - _shadedTicks < System.Diagnostics.Stopwatch.Frequency / 4 ? _shadeView : null;
        private static readonly object Gate = new object();
        private static RasterizerState _raster;
        private static DepthStencilState _noDepth;
        private static SamplerState _round, _exact, _tile, _smooth;
        private static Texture2D _map;
        private static ShaderResourceView _mapView;
        private static Texture2D _lift;                 // how far the cloud base is raised at each place on the map
        private static ShaderResourceView _liftView;
        private static Texture2D _near;                 // how high the ground really is round the camera (NearGround)
        private static ShaderResourceView _nearView;
        private static readonly VRageMath.Vector4[] NearHigh = new VRageMath.Vector4[2 * NearGround.Side * NearGround.Side];
        private static int _nearVersion = -1, _nearSent = -2;
        private static Texture2D _kept;                 // how much of what falls is snow at each place on the map, and what lies on the ground there
        private static ShaderResourceView _keptView;
        private static Texture2D _blue;                 // blue noise, for where each pixel's walk starts
        private static ShaderResourceView _blueView;
        private static Texture3D _puff;
        private static ShaderResourceView _puffView;
        private static Task<byte[]> _puffMaking;
        private static readonly byte[] Cells = new byte[WeatherMap.FineW * WeatherMap.FineH * 12];
        private static int _version = -1;
        private static bool _mapStale = true;

        // The weather model moves on in steps (two minutes of the planet's time each), and hands
        // over a new map at each. Shown as they come, everything the map drives (where the cloud
        // is, how high, the haze, the wind) jumps at each step, which shows plainly when the
        // planet's time is run fast. So the map that is drawn is not the newest one: it slides from
        // the one before to the newest over the time a step takes, and is level with the newest
        // just as the next arrives. It is one step behind the model, and never jumps.
        private static readonly byte[] Latest = new byte[WeatherMap.FineW * WeatherMap.FineH * 12];     // the newest from the model
        private static readonly byte[] From = new byte[WeatherMap.FineW * WeatherMap.FineH * 12];       // what was being shown when it arrived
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
            // (Eight numbers at a time, on this thread. Shared out among many threads it waited for the slowest of them, which on a
            // busy machine held the picture up for twenty milliseconds and more; this is a third of one, every time.)
            ulong share = (ulong)(to * 256f + 0.5f), rest = 256UL - share, every = 0x00FF00FF00FF00FFUL;
            fixed (byte* from = From, latest = Latest, shown = Cells)
            {
                ulong* a = (ulong*)from, b = (ulong*)latest, c = (ulong*)shown;
                for (int n = 0, count = Cells.Length / 8; n < count; n++)
                    c[n] = ((a[n] & every) * rest + (b[n] & every) * share >> 8 & every) | ((a[n] >> 8 & every) * rest + (b[n] >> 8 & every) * share & ~every);
            }

            if (to >= 1f)
                System.Buffer.BlockCopy(Latest, 0, Cells, 0, Latest.Length);    // exactly the newest at the end, with nothing lost to rounding
            _mapStale = true;
        }
        private static long _lastTicks;
        private static float _driftStep;   // how far that went on the last frame
        private static double _drift;      // rounds of the drifting of the lumps

        // The small picture of this frame's walk, how far off its cloud is, and the two full-size
        // pictures that take turns being the kept one and the one it is rebuilt into.
        private static Texture2D _now, _far, _air, _behind, _upTo, _flash;
        // (The kept cloud by blocks, for drawing the cloud's outline as a slope: see PSBlocks in the shader.)
        private static Texture2D _blockCloud, _blockUp, _blockFar;
        private static RenderTargetView _blockCloudTarget, _blockUpTarget, _blockFarTarget;
        private static ShaderResourceView _blockCloudView, _blockUpView, _blockFarView;
        private static PixelShader _blockShader;

        /// <summary>Takes the kept cloud down to one value a block, and hands it to the drawing over the world.</summary>
        private static void BlocksRun(DeviceContext context, ShaderResourceView was, ShaderResourceView wasFar, ShaderResourceView wasUp, int smallWide, int smallTall)
        {
            context.PixelShader.SetShaderResource(43, null);
            context.PixelShader.SetShaderResource(44, null);
            context.PixelShader.SetShaderResource(45, null);
            if (_blockShader == null || _blockCloudTarget == null)
                return;
            context.OutputMerger.SetBlendState(null);
            context.OutputMerger.SetRenderTargets((DepthStencilView)null, _blockCloudTarget, _blockUpTarget, _blockFarTarget);
            context.Rasterizer.SetViewport(0, 0, smallWide, smallTall);
            context.PixelShader.Set(_blockShader);
            context.PixelShader.SetShaderResource(5, was);
            context.PixelShader.SetShaderResource(16, wasFar);
            context.PixelShader.SetShaderResource(18, wasUp);
            context.Draw(3, 0);
            context.OutputMerger.SetRenderTargets((RenderTargetView)null);
            context.PixelShader.SetShaderResource(43, _blockCloudView);
            context.PixelShader.SetShaderResource(44, _blockUpView);
            context.PixelShader.SetShaderResource(45, _blockFarView);
        }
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
            SunFlare.Active = false;
            NoteFrame();
            Diag.Draw.At("Sky.Draw: waiting for Sky.Gate");
            lock (Gate)
            {
                Diag.Draw.At("Sky.DrawHeld");
                DrawHeld(device, target, width, height, view, projection);
            }

            Diag.Draw.At("Sky.Draw", true);
        }

        // The last lot of bytes of the map: how far the cloud base is raised and how hard the air is rising, four bytes a cell.
        private static void UploadLift(DeviceContext context)
        {
            fixed (byte* cells = Cells)
                context.UpdateSubresource(new DataBox((IntPtr)(cells + WeatherMap.FineW * WeatherMap.FineH * 4), WeatherMap.FineW * 4, 0), _lift, 0);
            context.GenerateMips(_liftView);
            fixed (byte* cells = Cells)
                context.UpdateSubresource(new DataBox((IntPtr)(cells + WeatherMap.FineW * WeatherMap.FineH * 8), WeatherMap.FineW * 4, 0), _kept, 0);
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
            Resolved use = Resolved.Now;
            if (!WeatherState.StarFade)
            {
                _eyesClosed = 0f;
                _eyes = new Vector4(0f, 0f, use.AirMistSharp, use.AirMistContrast + 1f);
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
            _eyes = new Vector4(_eyesClosed, 1f, use.AirMistSharp, use.AirMistContrast + 1f);
        }

        // The same sum as SunAir and Sunlight in the shader, for the one place the camera is at.
        private static void NoteSunTint(Vector3D toCentre, float lowRadius, Vector3 sun)
        {
            if (toCentre.Length() < 1.0)
                return;

            SunTint = SunTintAt(-toCentre, lowRadius, sun);
            SunTintTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        // And for any place, from the planet's middle.
        internal static Vector3 SunTintAt(Vector3D place, float lowRadius, Vector3 sun)
        {
            RecCopy record = LightCopy;
            if (record != null)
                return RecSunAt(record, place, lowRadius, Resolved.Now.AirDepth, sun);

            double r = place.Length();
            Resolved use = Resolved.Now;
            double depth = use.AirDepth, up = Math.Max(r - lowRadius, 0.0) / depth, ratio = RatioOut(WorldRatio(use, lowRadius), lowRadius / depth, up);
            double c = Vector3D.Dot(place, (Vector3D)sun) / r;
            double x = ratio + up, here = Math.Exp(-up), a = Math.Sqrt(1.5707963 * x);
            double through;
            if (c >= 0.0)
                through = here * a / ((a - 1.0) * c + 1.0);
            else
            {
                double s = Math.Sqrt(Math.Max(1.0 - c * c, 0.0)), lowest = x * s - ratio;
                through = Math.Max(2.0 * Math.Exp(-Math.Max(lowest, 0.0)) * Math.Sqrt(1.5707963 * x * s) - here * a / ((a - 1.0) * -c + 1.0), 0.0) + Math.Max(-lowest, 0.0) * 4000.0;
            }

            double more = Math.Max(through - here, 0.0) * use.CloudSunset;
            Vector3 takes = use.Air.Takes;
            return new Vector3((float)Math.Exp(-0.045 * takes.X * more), (float)Math.Exp(-0.11 * takes.Y * more), (float)Math.Exp(-0.26 * takes.Z * more));
        }

        /// <summary>
        /// How many times wider than its air is deep the world is taken to be, for sunlight coming in low.
        /// The Earth is 6371 km across its radius with air that thins to a third in about 8 km: 796.
        /// The setting is in Earths; it cannot be less than this planet really is.
        /// </summary>
        private static float WorldRatio(Resolved use, float lowRadius)
        {
            float own = lowRadius / use.AirDepth;
            return Math.Max(796f * use.SunsetWorld, own);
        }

        // What every pass needs to know: where the planet and the sun are, the camera, and the settings of the cloud.
        // ---- how far rain is left behind its cloud (the shader's Trails, kept alike) ----
        private const float WindShear = 0.14f;      // the wind rises with height as this power of the height: about a seventh, over open country

        /// <summary>What the shader is given for the slant: the share of the wind, set by hand; or, worked out, the power above made negative.</summary>
        private static float SlantNow(Resolved use)
        {
            return use.PrecipSlantAuto ? -WindShear : use.PrecipSlant;
        }

        /// <summary>Seconds of the wind's travel that rain so far below its cloud has been left behind by; `baseHigh` is how high the cloud base is over the ground.</summary>
        private static float Trails(Resolved use, float fallen, float baseHigh)
        {
            if (!use.PrecipSlantAuto)
                return fallen / 8f * use.PrecipSlant;

            // (As the shader has it: see Trails there. Here the ground is taken as the planet's low ground.)
            float high = Math.Max(baseHigh, 50f), over = high - fallen;
            float part = Math.Max(over, 10f) / high, under = Math.Max(10f - over, 0f);
            return (high * ((1f - part) - (1f - (float)Math.Pow(part, WindShear + 1f)) / (WindShear + 1f)) + under * (1f - (float)Math.Pow(10f / high, WindShear))) / 8f;
        }

        /// <summary>At a height so far below the base: what share of the wind the rain is being left behind by, for each metre it falls (the slope of Trails, times 8).</summary>
        private static float TrailShare(Resolved use, float fallen, float baseHigh)
        {
            if (!use.PrecipSlantAuto)
                return use.PrecipSlant;

            float high = Math.Max(baseHigh, 50f);
            return 1f - (float)Math.Pow(Math.Max(high - fallen, 10f) / high, WindShear);
        }

        /// <summary>For the menu: the share of the wind the foot of a shower is left behind by over its whole fall, as worked out for a cloud base at the usual height.</summary>
        public static float SlantWorkedOut()
        {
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
            // (One height for every planet, not the planet's base: a 10 km planet has its cloud a fifth as high, and by that the
            // wind on its ground would be nearly all the wind at the cloud. Winds are real, and the same on a planet of any size.)
            return (float)Math.Pow(MathHelper.Clamp(Math.Max(overGround, 10f) / Resolved.WindFoot, 0f, 1f), WindShear);
        }

        /// <summary>
        /// What a set of constants is made of besides the settings: where the planet, the sun and the camera are, and what
        /// the drawing knows of the frame. The game's drawing fills it from the game (GameFrame, FrameConstants); a picture
        /// drawn outside the game fills it with what it makes up (Picture). Whatever is left alone is nothing: 0, or false.
        /// </summary>
        private struct Frame
        {
            public Vector3 Middle;              // the planet's middle, from the camera
            public float LowRadius;             // the planet's low ground, metres from its middle
            public float BallRadius;            // the radius below which is taken for ground
            public Vector3D Out;                // the camera from the planet's middle, in doubles: what Middle is too coarse for on a large planet (see FromHere)
            public Vector3 Sun;                 // towards the sun
            public float Drift, DriftStep;      // how far through its rounds the drifting of the lumps is, and how far it went on this frame
            public Vector4 Lens;                // the tangent of half the field of view each way, and the two numbers that turn depth into distance
            public Vector3 Right, Up, Back;     // the camera's axes in the world
            public Vector3 SunGives;            // what a white surface square on to the sun reads in the picture
            public float LiftSpan, AverageUp;   // the most high ground raises a cloud base, and how far the planet's average radius is over its low ground, metres (less than 0: it is under it)
            public Vector4 Gusty, HerePos;      // the gusty air near the ground, and where the camera is in it (Gusts.cs)
            public Vector4 Falls, Falls2, FallsUp, FallsAt, RainWay;    // what is seen falling close to the camera (NoteFalls)
            public Vector3 FallsSide, FallsNorth;   // east and north where the camera is
            public float Flakes;                // how much of what is seen falling close by is drawn as snow, 0 to 1
            public float DropKind;              // how large the drops of it are against the setting (WeatherState.DropKind; 0: as set)
            public float TrustSnow;             // the share of snow in what falls, as the keeping is told it
            public Vector4 FlashAt0, FlashAt1, FlashTo0, FlashTo1, FlashHue0, FlashHue1;    // lightning (Lightning.Fill)
            public float RoomsLit;              // how many have a map for the game's lighting (ShelterFeed)
            public float OverGround, WindSteady;    // how high the camera is over the ground, and the wind there without its gusts
            public float NearLamps;             // how many lamps near the camera light the falling drops
            public float FrameNumber, KeepShare;    // which frame this is, and the share of each new picture taken into the kept one
            public bool Kept;                   // there is a kept picture to build on
            public Vector4 Shift, Real;         // this frame's nudge of the lines of sight, and which pixel of each block is walked
            public Vector3 WasRight, WasUp, WasBack, WasAt;     // last frame's camera: its axes, and where it was from this frame's
            public float Stirred;               // how much the camera moved or turned this frame, 0 to 1
            public bool Shaded;                 // cloud shadow has gone into the game's own sunlight this frame
            public bool CloudShown;             // the cloud is what is shown (not one of the model's fields)
            public bool Mapped;                 // the game's shadow maps are to hand
            public bool SnowBlows;              // the material in use lets lying snow blow about (dust does not: Materials.cs)
            public Vector4 NearAt, NearEast;    // the ground round the camera (NearGround), where it is known
            public Vector3 NearNorth;
            // For cloud shadow in the game's own sunlight (Shadow). That pass has never been handed the snow's settings, the
            // overcast setting, the softening of far rain or the blown snow: its constants were put together before those
            // were added to the frame's, and it is left exactly so here. (Whether its shader reads any of them was not gone into.)
            public bool ShadowOnly;
        }

        /// <summary>
        /// What a picture drawn outside the game has in place of a setting, each by name. A picture has always had its own
        /// fixed number of steps unless told otherwise (TestTrue), and there are settings it has never been
        /// handed at all. So that one function can put the constants together for the game and for a picture, the picture
        /// says here, where it can be seen, what it has instead; whatever is left null is the setting's own value. The
        /// game's drawing hands none of these over.
        /// </summary>
        private sealed class Instead
        {
            public float? Steps, StepNear, StepGrows;   // the most steps on a line, the step by the camera and how it grows with distance (the checks can draw finer: TestFine)
            public float? Show;                         // which of the model's fields is shown (0: the cloud)
            public float? SkyLight, SkyLightKeeps;      // the sky's light on the world: there is no game's lighting to give it to
            public float? SkyMirror, SkyMirrorSharp;    // and the sky mirrored in wet surfaces
            public float? AirStepsFar;                  // the steps the far air is walked in
            public float? StreakBend;                   // how much falling drops bend what is behind them
            public float? DriftWhite, DriftBright;      // how white and how bright blown snow is
            public float? SnowLit;                      // how many times brighter than white lying snow is lit
            public float? RainSoften;                   // how much far rain is softened
        }

        /// <summary>
        /// How many metres one unit of the rain's kept distance stands for (scaled.z), from this height. The walk of the rain holds that distance to 60,000 units, for the half-size numbers it is kept in. The planet's own
        /// unit (PlanetFactors.RainUnit) is made for a camera in the weather, which on a 60 km planet sees no rain further off than some 50 km. From high up all of it is further than 60 km and was taken to be at 60: kilometres in
        /// FRONT of the cloud it falls from, and so it was laid over the top of that cloud (RainFrontWeight), by more or less as each ray had looked deeper or less deep into the cloud: dark dots, or a grey smudge, on
        /// everything that rains. So the unit grows with the furthest rain there is to be seen: past the planet's rim, as far again behind it as the layer it falls in goes on. Up to some 9 km over the low ground it is
        /// the planet's own, and not a bit of the picture changes.
        /// </summary>
        internal static float RainUnit(float own, Vector3 middle, float low, float layer)
        {
            double far = Math.Sqrt(Math.Max((double)middle.LengthSquared() - (double)low * low, 0.0)) + Math.Sqrt(Math.Max(layer, 0f) * (2.0 * low + Math.Max(layer, 0f)));
            return (float)Math.Max(own, far / 60000.0);
        }

        /// <summary>
        /// Puts a set of the shaders' constants together: the one place it is done, for the game's drawing, for cloud
        /// shadow in the game's sunlight and for a picture drawn outside the game. `use` is every setting's value as used
        /// (Resolved: already held to its range, so nothing is held to a range again here); `frame` is everything else;
        /// `instead` is what a picture has in place of some settings, null for the game.
        /// What is near the camera (the rooms of grids, the lamps) is not a matter of settings and is left to the caller:
        /// the game has the real ones (Surroundings), a picture makes up a room of its own.
        /// And what depends on the maps of the cloud is put in last of all by NewPack (SkyNew.cs), once those are made: the
        /// cloud's lowest base and its depth, how bright, how dense and how coloured by the sky it is, and how far rain trails.
        /// </summary>
        private static Constants Pack(Resolved use, ref Frame frame, Instead instead)
        {
            var data = new Constants
            {
                Planet = new Vector4(frame.Middle, frame.LowRadius),
                Ground = new Vector4(frame.BallRadius, 0f, instead?.Show ?? use.SkyShow, 0f),         // (y and w, how bright and how dense the cloud is: NewPack)
                Sun = new Vector4(frame.Sun, frame.Drift),
                Lens = frame.Lens,
                Right = new Vector4(frame.Right, 0f),
                Up = new Vector4(frame.Up, 0f),
                Back = new Vector4(frame.Back, 0f),
                // (The places the old weather's cloud had in these are left at 0, here and below: no shader reads them.)
                More = new Vector4(0f, instead?.Steps ?? use.SkySteps, instead?.StepNear ?? use.StepNear, 0f),
                TuneB = new Vector4(use.SilverLining, 1f / (use.SilverSpread * use.SilverSpread), 0.01f * use.SnowDriftGrowth, 0f),
                TuneC = new Vector4(0f, 0f, use.OwnAir ? 1f : 0f, frame.Mapped ? 1f : 0f),
                SunGives = new Vector4(frame.SunGives, frame.LiftSpan + use.DryLift),
                // (An average radius under the low ground is not handed over here, as less than nothing, but in FarOff below: it is dealt with in another way.)
                Rise = new Vector4(frame.LiftSpan, use.DryLift, Math.Max(frame.AverageUp, 0f), WeatherMap.UpdraftSpan),
                Eyes = _eyes,
                Hazy = new Vector4(use.AirMistPatchy, instead != null && TestScene >= 0.5f ? 1f : 0f, 0f, 0f),
                Tall = new Vector4(0f, use.PrecipDensity, SlantNow(use), 0f),
                Lasts = new Vector4(0f, Materials.Rain.CurtainSharp(use), Materials.Rain.CurtainRipple(use), Materials.Rain.CurtainDetail(use)),
                Gusty = frame.Gusty,
                HerePos = frame.HerePos,
                GustSmall = Gusts.SmallHere, GustAlong = Gusts.SmallAlong, GustUp = Gusts.SmallUp, GustFoot = Gusts.SmallOn ? new Vector4(SheetFoot(), 0f) : Vector4.Zero,
                Falls = frame.Falls,
                Falls2 = frame.Falls2,
                Falls3 = new Vector4(Materials.Seen(use, frame.Flakes, m => m.Size) * MathHelper.Lerp(frame.DropKind > 0f ? frame.DropKind : 1f, 1f, frame.Flakes), Materials.Seen(use, frame.Flakes, m => m.Shown),
                    instead?.SkyLight ?? use.SkyLight, instead?.SkyLightKeeps ?? use.SkyLightKeeps),
                FallsSide = new Vector4(frame.FallsSide.X, frame.FallsSide.Y, frame.FallsSide.Z, instead?.SkyMirror ?? use.SkyMirror),
                FallsNorth = new Vector4(frame.FallsNorth.X, frame.FallsNorth.Y, frame.FallsNorth.Z, instead?.SkyMirrorSharp ?? use.SkyMirrorSharp),
                FallsUp = frame.FallsUp,
                FallsAt = frame.FallsAt,
                FlashAt0 = frame.FlashAt0, FlashAt1 = frame.FlashAt1, FlashTo0 = frame.FlashTo0, FlashTo1 = frame.FlashTo1, FlashHue0 = frame.FlashHue0, FlashHue1 = frame.FlashHue1,
                RainWay = frame.RainWay,
                RoomsLit = new Vector4(frame.RoomsLit, FarPlanets.Held, Math.Max(WeatherState.SunOnWorld, 0f), LightLattice.Flat),
                Rooms = new Vector4(Materials.Seen(use, frame.Flakes, m => m.Fills), instead?.AirStepsFar ?? use.AirStepsFar, 0f, frame.CloudShown ? 1f : 0f),
                Falls4 = new Vector4(instead?.StreakBend ?? use.RainStreakBend, frame.NearLamps, 0f, frame.DriftStep),
                Airy = new Vector4(use.AirHorizon, use.AirMistHeight, 0f, 0f),
                TuneG = new Vector4(use.AirBright, use.AirMist, instead?.StepGrows ?? StepGrows(use), WorldRatio(use, frame.LowRadius)),
                TuneD = new Vector4(0f, frame.FrameNumber, frame.Kept ? 1f : 0f, frame.KeepShare),
                TuneE = new Vector4(use.CloudGroundShadow, use.CloudRays, use.CloudHaze, use.CloudSunset),
                TuneF = new Vector4(use.AirDepth, frame.LowRadius, frame.Stirred, frame.Shaded ? 1f : 0f),
                Shift = frame.Shift,
                Real = frame.Real,
                WasRight = new Vector4(frame.WasRight, 0f),
                WasUp = new Vector4(frame.WasUp, 0f),
                WasBack = new Vector4(frame.WasBack, 0f),
                WasAt = new Vector4(frame.WasAt, 0f),
                // (The lengths that go with the size of the planet, and in the last with how deep its weather is: all worked out in
                // PlanetFactors, and all as they always were on a 60 km planet.)
                Scaled = new Vector4(use.Planet.CapsReach, use.Planet.RainGrows, RainUnit(use.Planet.RainUnit, frame.Middle, frame.LowRadius, frame.LiftSpan + use.DryLift), use.Planet.RidgeReach),
                Scaled2 = new Vector4(use.Planet.HazeBlocks, use.Planet.RidgeAllowance, use.Planet.GroundLightAt, use.Planet.ShaftReach),
                MapFine = new Vector4(2 - use.Planet.MapFiner, 4 - use.Planet.MapFiner, 1 << use.Planet.MapFiner, Math.Max(1 - use.Planet.MapFiner, 0)),
                Scaled3 = new Vector4(use.Planet.LightLooks, use.Planet.RainHeights, 1f / use.Planet.RainHeights, use.Planet.StepAsTaken ? 1f : 0f),
                FarOff = new Vector4(0f, use.Planet.Large ? 1f : 0f, MathHelper.Clamp(-frame.AverageUp, 0f, FarDownMost), 0f),
            };
            FromHere(ref data, frame.Out);
            WalkConstants(use, ref data);
            float localAir = Planets.Now.Sky?.DensityAt(frame.Middle.Length()) ?? 1f;
            AirConstants(use.Air, localAir, ref data);
            if (frame.ShadowOnly)
                return data;

            data.WeatherLook = new Vector4(WeatherState.WindMap, use.SunGlare, use.SnowSparkle, 0f);
            data.LocalWeather = new Vector4(use.LocalShadowRange, use.CloudInterior, 0f, 0f);
            data.SunHere = new Vector4(use.SunBrightness, use.SunSpread, use.SunRays, localAir);
            data.Trust = new Vector4(0f, 0f, frame.TrustSnow, 0f);
            // (Always: something solid has its own picture of the cloud only where it cuts the cloud short. It was a switch while
            // rain was walked with the cloud; with the rain in a pass of its own there is nothing left for the other way to be right about,
            // and switched off it drew the same cloud two ways, blurred over the ground and sharp against the sky.)
            // (Blown snow: none when the layer on surfaces is dust, which has its own storms to come.)
            data.Drifty = new Vector4(frame.SnowBlows ? use.SnowDrift : 0f, use.SnowDriftHeight, use.SnowDriftWind, use.SnowDriftFar);
            data.DriftMore = new Vector4(Math.Max(frame.OverGround, 0f), Math.Max(frame.WindSteady, 0f), use.SnowDriftLikely, instead?.DriftWhite ?? use.SnowDriftWhite);
            // (The ground round the camera, as the game has it: for the blown snow to lie on.)
            data.NearAt = frame.NearAt;
            data.NearEast = frame.NearEast;
            data.NearNorth = new Vector4(frame.NearNorth, instead?.DriftBright ?? use.SnowDriftBright);
            // (How bright snow on the ground is: up to 2.2 times goes into its colour, in the ground's own shader; the rest is lit brighter.)
            data.SnowLook = new Vector4(instead?.SnowLit ?? Math.Max(use.SnowBright / 2.2f, 1f), 1f, use.SnowDriftFlakes, use.SnowFlakeBright);
            DustAir.Pack(use, ref data.Dusty, ref data.Dusty2, ref data.Dusty3);
            data.Snowy = new Vector4(Materials.Snow.CurtainSharp(use), Materials.Snow.CurtainDetail(use), Materials.Snow.CurtainRipple(use), use.FarRedden);
            data.Trust2 = new Vector4(use.SnowDensity, use.CloudOvercast, instead?.RainSoften ?? use.RainSoften, Materials.Snow.CurtainFall(use));         // the air is built up over frames in the keeping, and taken from there
            return data;
        }

        // The furthest under its low ground a planet's average radius is taken to be, metres. (The stock Earth-like planet's is 700 m
        // under, and one of 1,000 km made the same way 12 km. The sums for a line of sight through the far world as the game lets it
        // down, MeetsDrawn and Stood in the shader, hold as long as it comes down less steeply than one in one, which up to here it does.)
        private const float FarDownMost = 20000f;

        /// <summary>
        /// Where the camera is over the planet, for the shaders' crossings on a large planet (MeetsBy): which way is up, how far
        /// off the middle is, and the height over the cloud base's own radius, worked out in doubles and only then made floats.
        /// `outward`: the camera from the planet's middle. To be called again wherever Planet is given another place; Planet.W
        /// has to be in already.
        /// </summary>
        private static void FromHere(ref Constants data, Vector3D outward)
        {
            double far = Math.Max(outward.Length(), 1.0);
            data.HereUp = new Vector4((Vector3)(outward / far), (float)far);
            data.FarOff.X = (float)(far - data.Planet.W);
        }

        /// <summary>For tools\shelter-check.ps1: the text of the sky's shaders.</summary>
        internal static string TextOfShaders => ShaderSource;

        /// <summary>What is near the camera in the game, added to a set of constants: the rooms of the grids near by, and the lamps.</summary>
        private static void Surroundings(ref Constants data, Vector3D camera)
        {
            data.RoomA0 = Room(0); data.RoomA1 = Room(1); data.RoomA2 = Room(2); data.BoxA = Room(3);
            data.RoomB0 = Room(4); data.RoomB1 = Room(5); data.RoomB2 = Room(6); data.BoxB = Room(7);
            data.RoomC0 = Room(8); data.RoomC1 = Room(9); data.RoomC2 = Room(10); data.BoxC = Room(11);
            data.RoomD0 = Room(12); data.RoomD1 = Room(13); data.RoomD2 = Room(14); data.BoxD = Room(15);
            data.LampAt0 = LampAt(0, camera); data.LampHue0 = LampHue(0); data.LampAim0 = LampAim(0);
            data.LampAt1 = LampAt(1, camera); data.LampHue1 = LampHue(1); data.LampAim1 = LampAim(1);
            data.LampAt2 = LampAt(2, camera); data.LampHue2 = LampHue(2); data.LampAim2 = LampAim(2);
            data.LampAt3 = LampAt(3, camera); data.LampHue3 = LampHue(3); data.LampAim3 = LampAim(3);
            data.LampAt4 = LampAt(4, camera); data.LampHue4 = LampHue(4); data.LampAim4 = LampAim(4);
            data.LampAt5 = LampAt(5, camera); data.LampHue5 = LampHue(5); data.LampAim5 = LampAim(5);
            data.LampAt6 = LampAt(6, camera); data.LampHue6 = LampHue(6); data.LampAim6 = LampAim(6);
            data.LampAt7 = LampAt(7, camera); data.LampHue7 = LampHue(7); data.LampAim7 = LampAim(7);
        }

        /// <summary>
        /// What the game's drawing knows wherever it puts a set of constants together: where the planet, the sun and the
        /// camera are, and the plugin's own state of the moment (the gusts, what is falling by the camera, lightning).
        /// </summary>
        private static Frame GameFrame(Vector3D centre, Vector3D camera, float groundRadius, float lowRadius, Vector3 sun, Matrix view, Matrix projection)
        {
            _rainKnown = true;
            var frame = new Frame
            {
                Middle = (Vector3)(centre - camera),
                LowRadius = lowRadius,
                BallRadius = groundRadius,
                Out = camera - centre,
                Sun = sun,
                Drift = (float)_drift,
                DriftStep = _driftStep,
                Lens = new Vector4(1f / Math.Abs(projection.M11), 1f / Math.Abs(projection.M22), projection.M33, projection.M43),
                Right = new Vector3(view.M11, view.M21, view.M31),
                Up = new Vector3(view.M12, view.M22, view.M32),
                Back = new Vector3(view.M13, view.M23, view.M33),
                SunGives = WeatherState.SunGives,
                LiftSpan = WeatherMap.GroundLift,
                AverageUp = WeatherMap.AverageUp,
                Gusty = new Vector4(Gusts.DriftWrapped(Gusts.Wrap), Gusts.Strength),
                HerePos = new Vector4(Gusts.Wrapped(camera, Gusts.Wrap), 0f),
                Falls = _falls,
                Falls2 = _falls2,
                FallsSide = new Vector3(_fallsSide.X, _fallsSide.Y, _fallsSide.Z),
                FallsNorth = new Vector3(_fallsNorth.X, _fallsNorth.Y, _fallsNorth.Z),
                FallsUp = _fallsUp,
                FallsAt = _fallsAt,
                RainWay = _rainWay,
                Flakes = _flakes,
                DropKind = WeatherState.DropKind,
                RoomsLit = ShelterFeed.SealedView != null ? ShelterFeed.RoomCount : 0,
                OverGround = WeatherState.OverGround,
                WindSteady = WeatherState.WindSpeedSteady,
                NearLamps = _nearLamps,
                KeepShare = 1f,
            };
            WeatherSurfaces.Lightning.Fill(camera, out frame.FlashAt0, out frame.FlashTo0, out frame.FlashHue0, out frame.FlashAt1, out frame.FlashTo1, out frame.FlashHue1);
            return frame;
        }

        /// <summary>
        /// The constants of one frame of the game's drawing: what the game knows, and on top of it what the drawing itself
        /// knows of the frame. `exact`, `scale`, `turn`: which pixel of each block is walked this frame. `moved`, `stirred`:
        /// how the camera has gone since the last frame. `nearKnown` and what follows: the ground round the camera, if it
        /// has been read.
        /// </summary>
        private static Constants FrameConstants(Vector3D centre, Vector3D camera, float groundRadius, float topRadius, Vector3 sun, Matrix view, Matrix projection, bool exact, int scale, int turn, float nudgeX, float nudgeY,
            int smallWide, int smallTall, Vector3D moved, float stirred, bool shaded, bool cloud, bool mapped, bool nearKnown, Vector3D nearMiddle, Vector3 nearEast, Vector3 nearNorth, float nearLevel)
        {
            Resolved use = Resolved.Now;
            float frames = use.CloudFrames;
            Frame frame = GameFrame(centre, camera, groundRadius, topRadius, sun, view, projection);
            frame.FrameNumber = _frame;
            frame.Kept = _keptGood;
            frame.KeepShare = 1f / frames;
            frame.Shift = new Vector4(nudgeX, nudgeY, 1f / smallWide, 1f / smallTall);
            // (w: between its turns a pixel still takes as much as it used to of each frame's joined-up picture. With none,
            // anything kept that was wrong stayed wrong until the pixel's next turn, sixteen frames at the coarsest scale:
            // flying past cloud drew it out into streaks.)
            frame.Real = exact ? new Vector4(scale, turn % scale, turn / scale, 1f / frames) : new Vector4(0f, 0f, 0f, 0f);
            frame.WasRight = _wasRight;
            frame.WasUp = _wasUp;
            frame.WasBack = _wasBack;
            frame.WasAt = (Vector3)moved;
            frame.Stirred = stirred;
            frame.Shaded = shaded;
            frame.CloudShown = cloud;
            frame.Mapped = mapped;
            frame.TrustSnow = _flakes;
            frame.SnowBlows = Materials.Now.SnowBlows;
            if (nearKnown)
            {
                frame.NearAt = new Vector4((Vector3)(nearMiddle - camera), NearGround.Side * NearGround.Cell * 0.5f);
                frame.NearEast = new Vector4(nearEast, nearLevel);
                frame.NearNorth = nearNorth;
            }

            Constants data = Pack(use, ref frame, null);
            Surroundings(ref data, camera);
            return data;
        }

        /// <summary>
        /// The game's shadow maps and the settings that go with them, as last seen at its lighting step
        /// (SunShadow.cs). With these the air can be asked whether a ship or a ridge stands between it and the sun.
        /// </summary>
        public static volatile ShaderResourceView ShadowMaps;
        public static volatile Buffer ShadowSettings;

        private static long _drawnTicks;

        /// <summary>True while the cloud and air are being drawn each frame: the game's own air may then be left out.</summary>
        public static bool Alive => !Faults.Clouds.Stopped && (System.Diagnostics.Stopwatch.GetTimestamp() - _drawnTicks) < System.Diagnostics.Stopwatch.Frequency / 2;

        /// <summary>The frame test (FrameTest.cs), in place of Shadow: no shadow is laid, and the marks for the card's clock stand where they do in other frames.</summary>
        internal static void ShadowRests(DeviceContext gameContext)
        {
            if (ShadeSeen == null)
                return;     // (there was none)
            GpuTime.Boundary(gameContext, "shadow start");
            GpuTime.Boundary(gameContext, "shadow end");
            _shadedTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        /// <summary>
        /// On whichever thread the game is setting its lighting down on, just before it lights the
        /// world: works out cloud shadow on everything the game drew and multiplies it into the game's
        /// own picture of where the sun reaches. `gameContext` is the list of drawing the game is
        /// writing; ours is written to a list of our own and played into it, which leaves the game's
        /// own settings as they were.
        /// </summary>
        public static void Shadow(Device device, DeviceContext gameContext, RenderTargetView mask, Matrix view, Matrix projection)
        {
            if (Faults.Clouds.Stopped || device == null || gameContext == null || mask == null)
                return;
            if (!WeatherState.SkyModel || !WeatherState.CloudSunShadow || WeatherState.SkyShow != 0 || WeatherState.CloudGroundShadow <= 0f)
                return;
            if (InPlanetsSky(Planets.Now) || FarPlanets.Ours <= 0f)
                return;
            // (Asked last, when everything else says it is to run: asking is what starts a stopped part again.)
            if (Faults.Holds(Faults.SunShadow))
                return;

            lock (Gate)
            {
                try
                {
                    Faults.Trip(Faults.SunShadow);
                    if (!ReferenceEquals(device, _device) || _puffView == null)
                        return;     // the cloud drawing has not set itself up yet
                    if (!WeatherMap.Read(null, ref _shadeVersion, out Vector3D centre, out float groundRadius, out float lowRadius, out Vector3 sun))      // (no cells asked for: they were copied, a megabyte and a half each time the map changed, and never read)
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

                    int step = WeatherPixelStep(wide, tall);
                    int smallWide = (wide + step - 1) / step, smallTall = (tall + step - 1) / step;
                    if (_shade == null || smallWide != _shadeWide || smallTall != _shadeTall)
                    {
                        Dispose(ref _shadeView);
                        Dispose(ref _shadeTarget);
                        Dispose(ref _shade);
                        Target(device, smallWide, smallTall, Format.R16G16_Float, out _shade, out _shadeTarget, out _shadeView);
                        _shadeWide = smallWide;
                        _shadeTall = smallTall;
                    }

                    Vector3D shadeCamera = ShelterFeed.CameraNow;
                    Frame shadeFrame = GameFrame(centre, shadeCamera, groundRadius, lowRadius, sun, view, projection);
                    shadeFrame.ShadowOnly = true;
                    Constants data = Pack(Resolved.Fresh(), ref shadeFrame, null);
                    Surroundings(ref data, shadeCamera);
                    NewPack(Resolved.Now, ref data, false);
                    // (The light volume, as it was left by the last frame's drawing: the shadow on the ground is read from
                    // it, if that is asked for and there is one.)
                    bool fromVolume = WeatherState.LightVolume && WeatherState.GroundShadowFromVolume && _volGood && VolView[_volNow] != null && TestNoVolume < 0.5f && WeatherState.FarShadowNoVolume < 0.5f;
                    if (fromVolume)
                    {
                        data.VolUp = new Vector4(_volUp, _volRange);
                        data.VolEast = new Vector4(_volEast, _volBend);
                        data.VolNorth = new Vector4(_volNorth, 1f);
                        data.VolFill = new Vector4(0f, _volDeep, _volSide, 1f);
                        data.FarOff.W = _volSpread;
                    }
                    data.Shift = new Vector4(0f, 0f, 1f / smallWide, 1f / smallTall);

                    DeviceContext context = _shadeContext;
                    if (PerfTrace.On)
                        PerfTrace.Put("shadow", "width,height,volume,sharp,eye_m,flat_off", smallWide, smallTall,
                            fromVolume ? 1 : 0, WeatherState.GroundShadowFromVolume ? 0 : 1,
                            (shadeCamera - centre).Length() - groundRadius, CloudMaps.FlatFadeOff(WeatherState.FlatFarCloud) ? 1 : 0);
                    context.UpdateSubresource(ref data, _shadeConstants);
                    context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                    context.InputAssembler.InputLayout = null;
                    context.VertexShader.Set(_vs);
                    context.PixelShader.SetConstantBuffer(0, _shadeConstants);
                    // PSShade checks recOn.w for the overcast beam. This deferred
                    // context does not inherit the sky pass's light record.
                    context.PixelShader.SetConstantBuffer(12, _recNow);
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
                    context.PixelShader.SetShaderResource(26, _keptView);
                    context.PixelShader.SetShaderResource(27, _nearView);
                    context.PixelShader.SetShaderResource(1, depth);
                    context.PixelShader.SetShaderResource(2, _puffView);
                    context.PixelShader.SetShaderResource(10, _blueView);
                    CloudMaps.Bind(context.PixelShader);       // (as the last frame's drawing left them)
                    CloudShade.BindForSun(context, data.Sun);
                    context.PixelShader.SetShaderResource(28, fromVolume ? VolView[_volNow] : null);
                    context.Draw(3, 0);
                    CloudMaps.Unbind(context.PixelShader);
                    CloudShade.Unbind(context.PixelShader);
                    context.PixelShader.SetShaderResource(28, null);
                    context.PixelShader.SetShaderResource(36, null);
                    context.PixelShader.SetShaderResource(37, null);
                    context.PixelShader.SetShaderResource(38, null);
                    context.PixelShader.SetShaderResource(39, null);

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

                    // Time submission on the consuming context. Timestamp queries recorded
                    // inside this deferred list never returned on the affected game build.
                    using (CommandList commands = context.FinishCommandList(false))
                    {
                        GpuTime.Boundary(gameContext, "shadow start");
                        GpuTime.Open(gameContext);
                        gameContext.ExecuteCommandList(commands, true);
                        GpuTime.Close(gameContext, "cloud shadow for the game's own sunlight");
                        GpuTime.Boundary(gameContext, "shadow end");
                    }

                    _shadedTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                }
                catch (Exception ex)
                {
                    CloudShade.BindingDiscarded();
                    // (Whatever of the pass was already recorded is thrown away. The part is tried again later, and what
                    // was left on the recording context would then be run ahead of the next good pass, with this frame's
                    // targets.)
                    try
                    {
                        DeviceContext recording = _shadeContext;
                        if (recording != null)
                        {
                            recording.ClearState();
                            using (recording.FinishCommandList(false)) { }
                        }
                    }
                    catch { }

                    // (Stopped, and tried again later: see Faults. No setting is touched.)
                    string then = Faults.Stop(Faults.SunShadow, ex);
                    Plugin.Log("Cloud shadow in the game's sunlight stopped (shadow will be laid over the finished picture instead). " + then + " " + ex);
                }
            }
        }

        private static void DrawHeld(Device device, RenderTargetView target, int width, int height, Matrix view, Matrix projection)
        {
            if (device == null || target == null || !WeatherState.SkyModel)
                return;
            if (Faults.Holds(Faults.Clouds))
            {
                Status = "Clouds: " + Faults.Says(Faults.Clouds);
                return;
            }

            try
            {
                // (Every setting's value as used, worked out once for this frame's drawing: what is called from here reads it.)
                Resolved.Fresh();
                Faults.Trip(Faults.Clouds);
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
                    _puffMaking = Task.Run(() =>
                    {
                        _blueMade = _blueMade ?? MakeBlue(64);
                        byte[] puff = MakePuff(PuffSide);
                        CloudMaps.MakeVeil(null, puff);
                        return puff;
                    });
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
                    _shadersMaking = Task.Run(() =>
                    {
                        ShaderBin.CompileEach(wanted);       // (each on a thread with a deep stack: see there)
                        ShaderBin.Meet(device, wanted);
                    });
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

                int scale = SelectPixelScale(Resolved.Now.CloudScale, width, height, out bool evenly);

                int smallWide = (width + scale - 1) / scale, smallTall = (height + scale - 1) / scale;
                if (width != _wide || height != _tall || smallWide != _smallWide || smallTall != _smallTall)
                    Pictures(device, width, height, smallWide, smallTall, false);

                Vector3D camera = ShelterFeed.CameraNow;

                // One round of the drift takes about 25 seconds at the usual time speed, and goes with it.
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                double passed = _lastTicks == 0 ? 0.0 : (now - _lastTicks) / (double)System.Diagnostics.Stopwatch.Frequency;
                _lastTicks = now;
                NoteFalls((float)Math.Min(passed, 0.1));
                if (!ShelterFeed.Ready)
                    FallShadow.OnFrame(device, ShelterFeed.CameraNow);      // (what blocks and ground keep them off: handed over before anything of the frame is drawn, ShelterFeed.OnFrame. Here only if its hooks could not be put in.)
                _driftStep = (float)(Math.Min(passed, 0.1) * MathHelper.Clamp(WeatherState.SpeedNow, 0f, 600f) / 120.0 / 25.0);
                _drift = (_drift + _driftStep) % 64.0;
                NoteBare((float)Math.Min(passed, 0.1));
                if (InPlanetsSky(Planets.Now))
                {
                    _driftHere = 0f;
                    RainDrops.TrimIdle(false, false, now);
                    // (Nothing is drawn, and the game's own air is kept out as it is when ours is drawn.)
                    _keptGood = false;
                    _drawnTicks = now;
                    Status = "Clouds: not drawn. " + Planets.NoAirSays() + " It stands in that planet's own sky, so none of that sky is drawn while you are at it.";
                    return;
                }

                // (From six of its radii out the game draws the planet's own air and cloud in place of ours: FarPlanets.cs.)
                if (FarPlanets.Ours <= 0f)
                {
                    _driftHere = 0f;
                    RainDrops.TrimIdle(false, false, now);
                    Status = "Clouds: not drawn this far out; the game's own air and cloud of the planet are seen.";
                    return;
                }

                // The camera's axes in the world are the rows of the view turned back (it only turns).
                var right = new Vector3(view.M11, view.M21, view.M31);
                var up = new Vector3(view.M12, view.M22, view.M32);
                var back = new Vector3(view.M13, view.M23, view.M33);
                if (PerfTrace.TestingFaces)
                    RainFaces.View(right, up, -back, 1f / Math.Abs(projection.M11), 1f / Math.Abs(projection.M22));

                // The kept picture is only built on if it is of the frame before this, from near enough the same place.
                Vector3D moved = _wasCamera - camera;
                int skyShow = Resolved.Now.SkyShow;
                bool cloud = skyShow == 0;
                if (passed > 0.5 || moved.LengthSquared() > 2000.0 * 2000.0 || !cloud)
                    _keptGood = false;

                // Advance to the centre of the next real pixel in each block.
                _frame = (_frame + 1) % 1024;
                int turn = PixelOrder[scale][_frame % (scale * scale)];
                float nudgeX = ((turn % scale + 0.5f) / scale - 0.5f) / smallWide;
                float nudgeY = ((turn / scale + 0.5f) / scale - 0.5f) / smallTall;

                float stirred = MathHelper.Clamp((1f - Vector3.Dot(back, _wasBack)) * 4000f + (float)moved.Length() / 15f, 0f, 1f);

                // Has cloud shadow gone into the game's own sunlight this frame? Then it is not laid over the picture as well.
                bool shaded = !Faults.SunShadow.Stopped && WeatherState.CloudSunShadow && (now - _shadedTicks) < System.Diagnostics.Stopwatch.Frequency / 4;
                ShadowStatus = shaded ? "in the game's own sunlight" : "laid over the finished picture";

                NoteSunTint(centre - camera, topRadius, sun);
                NoteEyes(centre - camera, topRadius, sun, view);
                if (!WeatherState.CloudDrawNew && ShelterFeed.MenuOpen())
                    PixelStatus = "one pixel in " + (scale * scale) + " walked each frame" + (evenly ? "" : " (the screen does not divide evenly by " + scale + ")");
                // (The ground round the camera, as the game has it: for the blown snow to lie on.)
                bool nearKnown = NearGround.Read(NearHigh, ref _nearVersion, out Vector3D nearMiddle, out Vector3 nearEast, out Vector3 nearNorth, out float nearLevel, out bool hasLooseSnow, out float maxGain) && _near != null;
                VRageMath.Vector4 surface = nearKnown && hasLooseSnow
                    ? NearGround.Sample(NearHigh, (Vector3)(camera - nearMiddle), nearEast, nearNorth) : VRageMath.Vector4.Zero;
                float above = surface.Y > 0f ? (float)((camera - centre).Length() - nearLevel) - surface.X : 0f;
                NoteDrift((float)Math.Min(passed, 0.1), surface.Y, above, surface.Z, surface.W);
                if (nearKnown && _nearVersion != _nearSent)
                {
                    _context.UpdateSubresource(NearHigh, _near, 0, NearGround.Side * 16);
                    _nearSent = _nearVersion;
                }

                ShaderResourceView maps = ShadowMaps;
                Buffer mapSettings = ShadowSettings;
                // (At night they may be drawn towards a moon: MoonShadow.cs. Then they say nothing of the sun, which is down for everything they reach.)
                bool mapped = maps != null && mapSettings != null && !maps.IsDisposed && !mapSettings.IsDisposed && !MoonShadow.Holds;
                Constants data = FrameConstants(centre, camera, groundRadius, topRadius, sun, view, projection, true, scale, turn, nudgeX, nudgeY, smallWide, smallTall, moved, stirred, shaded, cloud, mapped,
                    nearKnown, nearMiddle, nearEast, nearNorth, nearLevel);
                // Use the same field selection in PSDraw and in the history decision, even during a menu change.
                data.Ground.Z = skyShow;
                int peaks = cloud && CloudDraw.On ? PackPeaks(device, camera, ref data) : 0;
                // Skip the extra flake lookups too when even the strongest gust
                // cannot lift snow. Dust can still use the terrain heights.
                if (!nearKnown || !hasLooseSnow || data.DriftMore.Y * data.DriftMore.Z * (1f + maxGain) * (1f + data.Gusty.W) <= data.Drifty.Z)
                    data.Drifty.X = 0f;

                // (With the timings, what they are timings of: the same view at another size or with other settings costs another amount.)
                if (Perf.Enabled && (_frame & 63) == 0)
                    GpuTime.Note = width + "x" + height + ", cloud walked at " + smallWide + "x" + smallTall + " with up to " + ((int)data.More.Y) + " steps, camera "
                        + ((camera - centre).Length() - groundRadius).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " m over the planet's lowest ground, cloud at the camera "
                        + CloudHere.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                if (PerfTrace.On)
                {
                    var radial = camera - centre;
                    PerfTrace.Put("peaks", "range_km,visible", Resolved.Now.HorizonPlumeKm, peaks);
                    PerfTrace.Put("volume_light", "range_m,interior,ridge_m,plumes,shadow_maps,local_powder",
                        data.LocalWeather.X, data.LocalWeather.Y, Resolved.Now.HorizonPlumeKm * 1000f, peaks, mapped ? 1 : 0, data.Drifty.X);
                    PerfTrace.Put("view", "altitude_m,radius_m,speed_m_s,width,height,cloud_here",
                        radial.Length() - groundRadius, groundRadius, passed > 0 ? moved.Length() / passed : -1, width, height, CloudHere);
                    PerfTrace.Put("direction", "x,y,z,up_dot,sun_dot,weather_speed", -back.X, -back.Y, -back.Z,
                        -Vector3D.Dot(back, radial) / Math.Max(1, radial.Length()), -Vector3D.Dot(back, sun), WeatherState.SpeedNow);
                    PerfTrace.Put("weather", "cover,low,rain,damp,warmth,ground", WeatherMap.HereCloud,
                        WeatherMap.HereLow, WeatherMap.HereRain, WeatherMap.HereDamp, WeatherMap.HereWarmth, WeatherMap.HereGround);
                    PerfTrace.Put("settings", "detail,edges,sky_looks,sky_fill,lattice,air_sheets", WeatherState.DrawDetail,
                        CloudLooks.On ? 1 : 0, WeatherState.SkyFillLooks ? 1 : 0, WeatherState.SkyFillCloud,
                        WeatherState.Lattice ? 1 : 0, WeatherState.AirGrid ? WeatherState.AirGridSheets : 0);
                    PerfTrace.Put("drawing", "scale,slide,fixed_km,new,show,air_width", WeatherState.CloudScale, WeatherState.DrawSlide,
                        WeatherState.DrawFixed, CloudDraw.On ? 1 : 0, WeatherState.DrawShow, WeatherState.AirGridWide);
                }
                GpuTime.Boundary(device.ImmediateContext, "sky start");
                if (_drawnTicks != 0 && FrameTest.Skips(FrameTest.Picture))
                {
                    // The frame test (FrameTest.cs): nothing of ours is laid over the world. The pictures kept stay as the last drawn frame left them.
                    GpuTime.Boundary(device.ImmediateContext, "sky end");
                    _drawnTicks = now;
                    _wasCamera = camera;
                    _wasRight = right;
                    _wasUp = up;
                    _wasBack = back;
                    return;
                }

                GpuTime.Open(_context);
                _context.UpdateSubresource(ref data, _constants);
                if (_mapStale)
                {
                    _context.UpdateSubresource(Cells, _map, 0, WeatherMap.FineW * 4);
                    _context.GenerateMips(_mapView);
                    UploadLift(_context);
                    _mapStale = false;
                }

                GpuTime.Close(_context, "the weather map handed to the card (only when it has changed)");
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

                // The record of light: a piece more of its table if one is being made, and the table in use handed to everything below.
                LightRun(device, _context, ref data, false);
                GpuTime.Close(_context, "the table of light (only when the planet's air or the dusk's settings have changed)");
                // The maps of the weather's cloud, drawn from its own cells.
                CloudsRun(device, _context, ref data, false, false);
                GpuTime.Close(_context, "the maps of the new cloud");
                // The light volume: some more of it worked out, and the one in use handed to everything below.
                VolumeRun(device, _context, ref data, centre, camera, groundRadius, false);
                GpuTime.Close(_context, "the light volume: cloud between each place and the sun");
                LightUnder(device, _context);
                GpuTime.Close(_context, "what light the cloud lets down, for the air under it");
                AirRun(device, _context, ref data, mapped ? maps : null, mapped ? mapSettings : null, width, height);
                GpuTime.Close(_context, "the air grid: the air in view, worked out once");

                int into = 1 - _keptNow;
                // The new drawing of the cloud (cloudDrawNew; CloudDraw.cs): near rays of this frame and the planet's map, in place of the walk and the keeping.
                bool drawnNew = false;
                bool requested = CloudDraw.On;
                CloudDraw.KeepWhileRequested(requested);
                if (!cloud || !requested)
                    CloudDraw.Skipped();
                if (cloud && requested)
                {
                    var drawing = new DrawFrame
                    {
                        Device = device, Context = _context, Width = width, Height = height, CameraFromMiddle = camera - centre,
                        Ahead = -back, Right = right, Upward = up, Sun = sun, TanX = 1.0 / Math.Abs(projection.M11), TanY = 1.0 / Math.Abs(projection.M22),
                        Low = data.Planet.W, Depth = Math.Max(CloudMaps.SlabHigh - CloudMaps.SlabLow, 1000f),
                        Depth3D = depth, Maps = mapped ? maps : null, MapSettings = mapped ? mapSettings : null, Moved = (Vector3)moved, WasBack = _wasBack,
                    };
                    CloudDraw.Moves(ref drawing, moved, passed, CloudMaps.DrawnRate);
                    drawnNew = FrameTest.Skips(FrameTest.Clouds) && CloudDraw.Rests(ref drawing);
                    if (!drawnNew)
                        drawnNew = CloudDraw.Frame(ref drawing, ref data);
                    _context.UpdateSubresource(ref data, _constants);
                    _context.Rasterizer.SetViewport(0, 0, width, height);
                    GpuTime.Close(_context, "the new drawing of the cloud: near rays and the planet's map");
                }

                // Field views return in PSDraw before reading classic textures. Real fallbacks
                // still need the whole set immediately, including their first frame.
                bool classic = NeedsHistory(cloud, drawnNew);
                if (classic && FrameTest.Skips(FrameTest.Clouds))
                    FrameTest.Refused("cloud drawing");      // (the old drawing of the cloud has nothing to rest on)
                bool tracingHistory = PerfTrace.On;
                bool hadHistory = Kept[0] != null;
                long historyStart = tracingHistory ? Perf.Now() : 0;
                KeptPictures(device, classic);
                if (tracingHistory)
                    PerfTrace.Put("sky_history", "sky_show,requested,drawn_new,classic,change,ms",
                        skyShow, requested ? 1 : 0, drawnNew ? 1 : 0, classic ? 1 : 0,
                        (Kept[0] != null ? 1 : 0) - (hadHistory ? 1 : 0), PerfTrace.Ms(Perf.Now() - historyStart));
                if (classic)
                {
                    // 0. The rain, by itself (PSRain).
                    if (_rainShader != null)
                    {
                        _context.OutputMerger.SetBlendState(null);
                        _context.OutputMerger.SetRenderTargets((DepthStencilView)null, _rainNowTarget, _rainFarTarget);
                        _context.Rasterizer.SetViewport(0, 0, smallWide, smallTall);
                        bool dusty = data.Dusty.X > 0f && _rainDustShader != null;     // (the dust in the air with it: DustAir.hlsl)
                        _context.PixelShader.Set(dusty ? _rainDustShader : _rainShader);
                        FallShadow.Bind(_context.PixelShader);
                        _context.PixelShader.SetShaderResource(0, _mapView);
                        _context.PixelShader.SetShaderResource(9, _liftView);
                        _context.PixelShader.SetShaderResource(26, _keptView);
                        _context.PixelShader.SetShaderResource(27, _nearView);
                        _context.PixelShader.SetShaderResource(1, depth);
                        _context.PixelShader.SetShaderResource(2, _puffView);
                        _context.PixelShader.SetShaderResource(10, _blueView);
                        if (dusty)
                            ConditionsCard.Bind(_context.PixelShader);      // (the conditions' maps, for the dust in the air, which is there under a clear sky too, when the cloud's maps that bind them are not drawn: DustAir.hlsl)
                        if (mapped)
                        {
                            _context.PixelShader.SetConstantBuffer(4, mapSettings);
                            _context.PixelShader.SetShaderResource(8, maps);
                        }

                        _context.Draw(3, 0);
                        _context.PixelShader.SetShaderResource(8, null);
                        _context.PixelShader.SetConstantBuffer(4, null);
                        _context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                        GpuTime.Close(_context, "the rain: its own walk, on the small picture");
                    }

                    // 1. The walk.
                    _context.OutputMerger.SetBlendState(null);
                    _context.OutputMerger.SetRenderTargets((DepthStencilView)null, _nowTarget, _farTarget, _airTarget, _behindTarget, _upToTarget, _flashTarget);
                    _context.Rasterizer.SetViewport(0, 0, smallWide, smallTall);
                    _context.PixelShader.Set(_walk);
                    _context.PixelShader.SetShaderResource(23, _rainNowView);
                    _context.PixelShader.SetShaderResource(24, _rainFarView);
                    // (What was kept last frame of the cloud, the rain and how far off the rain is: for where the air is parted.)
                    _context.PixelShader.SetShaderResource(5, KeptView[_keptNow]);
                    _context.PixelShader.SetShaderResource(16, KeptFarView[_keptNow]);
                    _context.PixelShader.SetShaderResource(25, KeptRainView[_keptNow]);
                    _context.PixelShader.SetShaderResource(0, _mapView);
                    _context.PixelShader.SetShaderResource(9, _liftView);
                    _context.PixelShader.SetShaderResource(26, _keptView);
                    _context.PixelShader.SetShaderResource(27, _nearView);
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
                    GpuTime.Close(_context, "the walk: cloud and air, on the small picture");

                    // 1b. Far rain made soft (PSSoft): the rain's small picture, taken with its neighbours.
                    bool softened = _softShader != null && _rainShader != null;
                    if (softened)
                    {
                        _context.OutputMerger.SetRenderTargets(_rainSoftTarget);
                        _context.PixelShader.Set(_softShader);
                        _context.PixelShader.SetShaderResource(23, _rainNowView);
                        _context.PixelShader.SetShaderResource(24, _rainFarView);
                        _context.PixelShader.SetShaderResource(4, _farView);
                        _context.Draw(3, 0);
                        _context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                        GpuTime.Close(_context, "far rain made soft, on the small picture");
                    }

                    // 2. Laid into the kept picture.
                    _context.OutputMerger.SetRenderTargets((DepthStencilView)null, KeptTarget[into], KeptFarTarget[into], KeptUpTarget[into], KeptAirTarget[into], KeptBehindTarget[into], KeptRainTarget[into]);
                    _context.Rasterizer.SetViewport(0, 0, width, height);
                    _context.PixelShader.Set(_keep);
                    _context.PixelShader.SetShaderResource(16, KeptFarView[_keptNow]);
                    _context.PixelShader.SetShaderResource(17, _upToView);
                    _context.PixelShader.SetShaderResource(18, KeptUpView[_keptNow]);
                    _context.PixelShader.SetShaderResource(19, KeptAirView[_keptNow]);
                    _context.PixelShader.SetShaderResource(23, softened ? _rainSoftView : _rainNowView);
                    _context.PixelShader.SetShaderResource(25, KeptRainView[_keptNow]);
                    _context.PixelShader.SetShaderResource(20, KeptBehindView[_keptNow]);
                    _context.PixelShader.SetShaderResource(6, _airView);
                    _context.PixelShader.SetShaderResource(11, _behindView);
                    _context.PixelShader.SetShaderResource(1, depth);
                    _context.PixelShader.SetShaderResource(3, _nowView);
                    _context.PixelShader.SetShaderResource(0, _mapView);       // (the wind, for where the cloud was a frame ago)
                    _context.PixelShader.SetShaderResource(9, _liftView);
                    _context.PixelShader.SetShaderResource(26, _keptView);
                    _context.PixelShader.SetShaderResource(27, _nearView);
                    _context.PixelShader.SetShaderResource(4, _farView);
                    _context.PixelShader.SetShaderResource(5, KeptView[_keptNow]);
                    _context.Draw(3, 0);
                    _context.PixelShader.SetShaderResource(16, null);
                    _context.PixelShader.SetShaderResource(17, null);
                    _context.PixelShader.SetShaderResource(18, null);
                    _context.PixelShader.SetShaderResource(19, null);
                    _context.PixelShader.SetShaderResource(20, null);
                    _context.PixelShader.SetShaderResource(25, null);
                    GpuTime.Close(_context, "keeping: building the cloud, the rain and the air up over frames, at full size");
                }

                // 3. Over the world.
                // How hard it is raining round the camera, for the drops seen falling (PSRainMap).
                // (Every frame while there are any. With none, one frame in eight: it is only wanted then for the answer whether it rains anywhere on it, see PSHere.)
                if (_rainMapShader != null && (_rainMap == null || _falls.W > 0.001f || _frame % 8 == 0))
                {
                    if (_rainMap == null)
                        Target(device, 384, 384, Format.R16G16B16A16_Float, out _rainMap, out _rainMapTarget, out _rainMapView);
                    _context.OutputMerger.SetBlendState(null);
                    _context.OutputMerger.SetRenderTargets(_rainMapTarget);
                    _context.Rasterizer.SetViewport(0, 0, 384, 384);
                    _context.PixelShader.Set(_rainMapShader);
                    _context.PixelShader.SetShaderResource(0, _mapView);
                    _context.PixelShader.SetShaderResource(9, _liftView);
                    _context.PixelShader.SetShaderResource(26, _keptView);
                    _context.PixelShader.SetShaderResource(27, _nearView);
                    _context.PixelShader.SetShaderResource(2, _puffView);
                    _context.PixelShader.SetShaderResource(10, _blueView);
                    _context.Draw(3, 0);
                    _context.OutputMerger.SetRenderTargets((RenderTargetView)null);

                    // And the most rain near each place of it, for the bricks of the field of drops (PSRainMost).
                    if (_rainMostShader != null)
                    {
                        if (_rainMost == null)
                            Target(device, 48, 48, Format.R16G16_Float, out _rainMost, out _rainMostTarget, out _rainMostView);
                        _context.OutputMerger.SetRenderTargets(_rainMostTarget);
                        _context.Rasterizer.SetViewport(0, 0, 48, 48);
                        _context.PixelShader.Set(_rainMostShader);
                        _context.PixelShader.SetShaderResource(15, _rainMapView);
                        _context.Draw(3, 0);
                        _context.PixelShader.SetShaderResource(15, null);
                        _context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                    }
                }

                GpuTime.Close(_context, "the map of rain round the camera");
                // (The kept cloud by blocks, for the cloud's outline: only where the walk goes through one pixel in many.)
                if (classic && data.Span.W > 0.5f && data.Real.X > 1.5f)
                {
                    BlocksRun(_context, KeptView[into], KeptFarView[into], KeptUpView[into], smallWide, smallTall);
                    GpuTime.Close(_context, "the kept cloud by blocks, for the cloud's outline");
                }

                _context.OutputMerger.SetRenderTargets(target);
                _context.OutputMerger.SetBlendState(_blend);
                _context.Rasterizer.SetViewport(0, 0, width, height);
                _context.PixelShader.Set(drawnNew ? _nearRays.Draw : _draw);
                if (drawnNew)
                    CloudDraw.Lay(_context, true);
                _context.PixelShader.SetShaderResource(0, _mapView);
                    _context.PixelShader.SetShaderResource(9, _liftView);
                    _context.PixelShader.SetShaderResource(26, _keptView);
                    _context.PixelShader.SetShaderResource(27, _nearView);
                _context.PixelShader.SetShaderResource(1, depth);
                _context.PixelShader.SetShaderResource(5, KeptView[into]);
                _context.PixelShader.SetShaderResource(6, _airView);
                _context.PixelShader.SetShaderResource(11, _behindView);
                _context.PixelShader.SetShaderResource(17, _upToView);
                _context.PixelShader.SetShaderResource(4, _farView);
                _context.PixelShader.SetShaderResource(16, KeptFarView[into]);
                _context.PixelShader.SetShaderResource(18, KeptUpView[into]);
                _context.PixelShader.SetShaderResource(19, KeptAirView[into]);
                _context.PixelShader.SetShaderResource(20, KeptBehindView[into]);
                _context.PixelShader.SetShaderResource(21, _flashView);
                _context.PixelShader.SetShaderResource(24, _rainFarView);
                _context.PixelShader.SetShaderResource(25, KeptRainView[into]);
                // NearRun releases the game's sun maps before the final plume pass.
                bool plumeShadows = drawnNew && peaks > 0 && mapped;
                if (plumeShadows)
                {
                    _context.PixelShader.SetConstantBuffer(4, mapSettings);
                    _context.PixelShader.SetShaderResource(8, maps);
                }
                if (drawnNew && peaks > 0) _context.PixelShader.SetShaderResource(88, _peakView);
                _context.Draw(3, 0);
                if (drawnNew && peaks > 0) _context.PixelShader.SetShaderResource(88, null);
                if (plumeShadows)
                {
                    _context.PixelShader.SetShaderResource(8, null);
                    _context.PixelShader.SetConstantBuffer(4, null);
                }
                if (drawnNew)
                {
                    CloudDraw.Lay(_context, false);
                    _context.UpdateSubresource(ref data, _constants);
                }
                _context.PixelShader.SetShaderResource(16, null);
                _context.PixelShader.SetShaderResource(18, null);
                _context.PixelShader.SetShaderResource(19, null);
                _context.PixelShader.SetShaderResource(20, null);
                _context.PixelShader.SetShaderResource(21, null);
                _context.PixelShader.SetShaderResource(23, null);
                _context.PixelShader.SetShaderResource(24, null);
                _context.PixelShader.SetShaderResource(25, null);

                // Nothing of ours left bound: these are drawn into again next frame.
                _context.PixelShader.SetShaderResource(6, null);
                _context.PixelShader.SetShaderResource(11, null);
                _context.PixelShader.SetShaderResource(17, null);
                _context.PixelShader.SetShaderResource(3, null);
                _context.PixelShader.SetShaderResource(4, null);
                _context.PixelShader.SetShaderResource(5, null);

                GpuTime.Close(_context, "putting it over the world, with the bolts, at full size");

                // A copy of the finished picture, sky and cloud and all. For glossy surfaces to mirror next frame: the game's
                // lighting looks up in it whatever lies the way a surface mirrors (see ShaderOverride, WS_AmbientSpecular).
                // It is the picture already drawn, at its full size, so a puddle shows the clouds as sharply as the sky does.
                // And for the drops seen falling, which are drawn after it, to bend.
                bool drips = DripsWanted(device, data), dropping = DropsWanted(device) | drips, mirrored = WeatherState.SkyLight > 0.00001f && WeatherState.SkyMirror > 0.001f, copied = false;
                RainDrops.TrimIdle(dropping && _falls.W > 0.001f, drips, now);
                _shownReady = false;
                if ((mirrored || dropping) && !_shownFailed)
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
                                _shownTexture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                                {
                                    Width = d.Width, Height = d.Height, MipLevels = 1, ArraySize = 1, Format = d.Format,
                                    SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                                }), "Sky.shownTexture");
                                _shownView = new ShaderResourceView(device, _shownTexture);
                                _shownWide = d.Width;
                                _shownTall = d.Height;
                                _shownFormat = d.Format;
                                _shownFilled = false;
                            }

                            if (d.SampleDescription.Count == 1)
                            {
                                // (For the mirrors alone every other frame: a copy of the whole screen is not free, and what is
                                // mirrored in a wet floor a frame late cannot be told from what is mirrored on time.)
                                if ((dropping && !FrameTest.Skips(FrameTest.Falls)) || !_shownFilled || (_frame & 1) == 0)
                                {
                                    _context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                                    _context.CopyResource(world, _shownTexture);
                                    _shownFilled = true;
                                }

                                _shownReady = mirrored;
                                copied = true;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _shownFailed = true;
                        Plugin.Log("Sky reflections: the finished picture could not be copied (" + ex.Message + "); surfaces will mirror the coarse picture of the sky only, and no rain or snow is seen falling close by.");
                    }
                }

                GpuTime.Close(_context, "copy of the finished picture, for drops to bend and wet surfaces to mirror");

                // Rain and snow falling close by (RainDrops.cs).
                if (dropping && copied && !FrameTest.Skips(FrameTest.Falls))
                {
                    DropsFall(device, target, ref data, width, height, depth, mapped ? maps : null, mapped ? mapSettings : null, cloud && !drawnNew ? into : -1, drips);
                    GpuTime.Close(_context, "rain and snow falling close by");
                }

                BordersOver(device, _context, target, depth, data.SunGives);
                FlashGrid.Take(device, _context, target);

                // Keep the last sample while the oldest copy is still in flight.
                Diag.Draw.At("poll camera weather copy");
                bool takeSample = _hereShader != null && ReadHere(device.ImmediateContext, _hereSlot);
                Diag.Draw.At("poll camera weather copy", true);
                if (takeSample)
                {
                    if (_here == null)
                    {
                        Target(device, 1, 1, Format.R32G32B32A32_Float, out _here, out _hereTarget, out _hereView);
                        for (int n = 0; n < HereCopies.Length; n++)
                        {
                            HereCopies[n] = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                            {
                                Width = 1, Height = 1, ArraySize = 1, MipLevels = 1, Format = Format.R32G32B32A32_Float,
                                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read,
                            }), "Sky.HereCopies[]");
                            HereDone[n] = new Query(device, new QueryDescription { Type = QueryType.Event });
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
                    _context.CopyResource(_here, HereCopies[_hereSlot]);
                    _context.End(HereDone[_hereSlot]);
                    HereAskedAt[_hereSlot] = camera;
                    HereIssued[_hereSlot] = System.Diagnostics.Stopwatch.GetTimestamp();
                    _hereSlot = (_hereSlot + 1) % HereCopies.Length;
                }

                GpuTime.Close(_context, "rain and cloud at the camera, read back");

                // The light of the sky, all round, for the game to light surfaces with next frame: every fourth frame is plenty.
                // (None of the sky's at a moon or planet without air: see NoteBare. Only that of the planets and moons that stand in its sky: LightBodies.cs.)
                bool bare = Planets.Now.Bare != null;
                _bodiesOwn = bare && _bodiesIn > 0;
                bool nightly = _recData.Night.Star.W > 0.5f;
                if (WeatherState.OwnAir && (WeatherState.SkyLight > 0.00001f && _skyReaches > 0f || BodiesWanted || nightly) && (SkyLightDue(camera, sun) || WeatherSurfaces.Lightning.Active) && !(_skyLightReady && Math.Abs(WeatherState.SkyLightTest - 1f) < 0.5f))
                {
                    if (_probe == null)
                    {
                        Target(device, 128, 64, Format.R16G16B16A16_Float, out _probe, out _probeTarget, out _probeView);
                        Target(device, 8, 8, Format.R32G32B32A32_Float, out _skyLight, out _skyLightTarget, out _skyLightView);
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
                        // ground, not onto it: that on the stock planet, and as much less or more as the planet's weather is
                        // shallower or deeper. It used to be put on the ground as the weather model has it, whenever the camera was
                        // above that: but the model's ground is the country smoothed over some kilometres, and standing on a hill or
                        // a mountainside the camera is hundreds of metres above it. The sky was then being looked at from down inside
                        // the hill, where the model has every ridge round about standing between it and a low sun: at dusk the air
                        // it saw was all in shadow, and the ground got no light from a sky that was still plainly bright.)
                        double ground = topRadius + LiftEased(u, v, 4).X * WeatherMap.GroundLift + 1500.0 * Resolved.Now.Planet.AirDepth;
                        if (high > ground && !bare)
                            origin = centre + (Vector3D)way * ground;
                    }

                    around.Planet = new Vector4((Vector3)(centre - origin), data.Planet.W);
                    FromHere(ref around, origin - centre);
                    around.FarOff.Z = 0f;       // (the light is that of the world as it stands: only what is drawn over the game's picture is let down with its far ground)
                    around.Falls4 = new Vector4((Vector3)(origin - camera), 0f);
                    BodiesSet(device, _context, origin, WeatherState.SkyLight > 0.00001f ? _skyReaches : 0f);
                    around.Falls3.W += (1f - around.Falls3.W) * (1f - _skyReaches);
                    LightDiscs.SurfaceFlashes(ref around.FlashAt0, ref around.FlashAt1);
                    _context.UpdateSubresource(ref around, _constants);
                    _context.OutputMerger.SetBlendState(null);
                    _context.PixelShader.SetShaderResource(0, _mapView);
                    _context.PixelShader.SetShaderResource(9, _liftView);
                    _context.PixelShader.SetShaderResource(26, _keptView);
                    _context.PixelShader.SetShaderResource(27, _nearView);
                    _context.PixelShader.SetShaderResource(2, _puffView);
                    _context.PixelShader.SetShaderResource(10, _blueView);
                    _context.OutputMerger.SetRenderTargets(_probeTarget);
                    _context.Rasterizer.SetViewport(0, 0, 128, 64);
                    _context.PixelShader.Set(_probeShader);
                    _context.Draw(3, 0);
                    _context.OutputMerger.SetRenderTargets(_skyLightTarget);
                    _context.Rasterizer.SetViewport(0, 0, 8, 8);
                    _context.PixelShader.Set(_gatherShader);
                    _context.PixelShader.SetShaderResource(14, _probeView);
                    _context.Draw(3, 0);
                    _context.PixelShader.SetShaderResource(14, null);
                    _context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                    _skyLightReady = true;
                    SkyLightMade++;
                    _probeFlashed = WeatherSurfaces.Lightning.Active;
                }

                GpuTime.Close(_context, "the sky's light for the world (most frames none: it is worked out one frame in four)");
                using (CommandList commands = _context.FinishCommandList(false))
                    device.ImmediateContext.ExecuteCommandList(commands, true);
                SunFlare.Active = data.WeatherLook.Y > 0f && data.RoomsLit.Y < 0.5f && data.Ground.Z <= 0.5f;
                GpuTime.Boundary(device.ImmediateContext, "sky end");

                if (cloud)
                {
                    _keptNow = into;
                    _keptGood = classic;
                    _drawnTicks = now;
                }

                _wasCamera = camera;
                _wasRight = right;
                _wasUp = up;
                _wasBack = back;

                if (ShelterFeed.MenuOpen())
                    Status = "Clouds: drawn, base at " + (CloudMaps.BaseHere / 1000f).ToString("0.0") + " km over the low ground, you are "
                    + (((float)(camera - centre).Length() - (topRadius + CloudMaps.BaseHere)) / 1000f).ToString("0.0") + " km above the base." + "\n" + CloudMaps.Says() + "\nWalked at "
                    + smallWide + " by " + smallTall + ", shown at " + width + " by " + height + ".\nShadow on the ground: " + ShadowStatus + ".\nBrightness: " + WeatherState.SunStatus;
            }
            catch (Exception ex)
            {
                // Stopped, and tried again later (see Faults). Everything is let go and what is remembered of the map is
                // forgotten, as Reset does, so the next try sets itself up from nothing.
                // (Whichever weather is drawn: there is no other drawing to fall back on. The weather's own cloud, its maps and cells, stops
                // by itself in CloudsRun, and then the sky is drawn without cloud.)
                string then = Faults.Stop(Faults.Clouds, ex);
                // A failed command list can report device removal without saying
                // why. Ask the device before releasing the draw resources.
                string reason = "";
                if (ex is SharpDX.SharpDXException && !device.IsDisposed)
                {
                    try
                    {
                        var result = device.DeviceRemovedReason;
                        if (result.Failure)
                            reason = " Device removal reason 0x" + result.Code.ToString("X8") + ".";
                    }
                    catch (Exception) { } // Preserve the original failure if the device is unavailable.
                }
                Plugin.Log("Cloud drawing stopped. " + then + reason + " " + ex);
                Status = "Clouds: " + Faults.Says(Faults.Clouds);
                Forget();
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
                // Every shader, each on a thread with a deep stack (ShaderBin.CompileEach). Six of them used to be built
                // right here, on the thread of the script that asked: the largest needs more stack than the megabyte that
                // thread has, and the compiler running out of it put a Windows error box on the screen.
                var wanted = new System.Collections.Generic.List<string[]>();
                Shaders(wanted);
                string unbuilt = ShaderBin.CompileEach(wanted);
                if (unbuilt != null)
                    return "FAILED: " + unbuilt;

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
        public static float TestStormWide = 5000f, TestStormRain = 0.9f, TestStormLift = 0.9f, TestDrift = 0.3f, TestNight = 0f, TestRain = 0f, TestRoof = 0f, TestProbe = 0f, TestSnow = 0f, TestHeight = 0f, TestPitch = -999f, TestLying = 0f, TestBlown = 0f, TestFlicker = 0f, TestWarm = 160f, TestBlock = 0f, TestOldBlend = 0f;
        // Offline comparison of diffuse light on airborne snow (0 for the previous tint, 1 for play).
        public static float TestSnowDiffuse = 1f;
        // More for trying things without the game, all off as they stand (the pictures are then what they always were):
        //   TestHardware  1: drawn by the graphics card, not by the processor standing in for one (far quicker; not the same to the last bit).
        //   TestMove, TestSide  metres the camera goes forward / to its right between one measured frame and the next (TestFlicker frames).
        //   TestPan       degrees it turns (about straight up) between them.
        //   TestStart     the camera (and the new weather's clock) begins as far on as it gets in so many frames: what a frame of the moving picture ought to be, as a still (SkyNew.cs; TestParts and TestClockRate are there too).
        //   TestDriftStep how far the drifting goes on between them (the game: about 1/(64 * 50 * 60) a frame at its usual pace).
        //   TestKeep      1: every measured frame is saved, as <name>-000.png and so on, not the last alone.
        //   TestWall      metres: a flat solid wall that far in front of where the camera starts, facing it, standing still as the camera moves.
        //   TestWallTilt  degrees the wall leans back (90: lying flat, seen edge on).  TestWallEdge  metres: the wall ends that far to the right of the view's middle (0: no end).
        //   TestLens      the view made narrower by so many times (2: half as wide an angle, each pixel half as much).
        //   TestGain      over 0: the picture is kept as whole numbers' worth of light, not in 255 steps, and saved so many times brighter (for dusk and night).
        //   TestSteps     the most steps the walk takes, if set.  TestAway  metres from the middle of the made-up storm the camera stands, if set.  TestDusk  1: the sun low.
        public static float TestHardware = 0f, TestMove = 0f, TestSide = 0f, TestPan = 0f, TestDriftStep = 0f, TestKeep = 0f, TestWall = 0f, TestWallTilt = 0f, TestWallEdge = 0f, TestLens = 1f, TestGain = 0f, TestSteps = 0f, TestAway = 0f, TestDusk = 0f;
        //   TestGrain     0 to 1: the walk begins that part of a step in, in every pixel and every frame alike (no chance in it); 2: each pixel its own part, the same every frame; under 0: as the game.
        //   TestFine      the walk's steps made so many times shorter, and so many times more of them allowed; how much detail is found is kept as it was, so only the fineness of the walk differs.
        //   TestGrain 3: the walk that finds the face of the cloud and walks it from there in short steps, TestSub of them to the length of an ordinary step.
        //   TestSeek: that walk looks for cloud no further apart than so many tens of metres (0: as far apart as the ordinary steps; never closer than StepNear / TestFine; further apart in proportion beyond 20 km).  TestGrain 4: as the game, but no chance in the lighting's looks.
        //   TestBig: the picture so many times larger each way (at 1 the storm views are 960x540 and the others 640x360). With the block of pixels the game is
        //            played with, only a picture as large as the screen has as many lines of sight in it as the game's own.  TestTime 1: how long the card takes over the walk alone is measured, each frame, and said.
        public static float TestGrain = -1f, TestFine = 1f, TestSub = 8f, TestSeek = 0f, TestLit = 0f, TestFloor = 0f, TestStepBy = 0f, TestCeil = 30f, TestCount = 0f, TestEdge = -1f, TestMend = -1f, TestCalm = -1f, TestSharp = -1f, TestSoft = -1f, TestShape = 0f, TestShapeWide = 8000f, TestShapeUse = 2f, TestBig = 1f, TestTime = 0f;
        //   TestRadius    metres from the planet's middle to its low ground. 60 km is the planet every picture was of before this could be set, and with it left there the pictures are unchanged.
        //                 The orbit view stands one and a half radii up, and the other plain views as high as suits the depth of the planet's weather; the made-up storm keeps its size and its
        //                 distance in metres, so on a large planet it is a few cells of the map. (For the same view at each planet's own scale, set TestStormWide, TestAway and TestHeight to
        //                 what they are on the stock planet times the weather's depth, which is the factor in the planet's line that comes with the picture.)
        //   TestMountains metres from the made-up planet's low ground to the top of its highest. 7 km is what it has always had, at every size; a planet the game makes has hills in proportion to
        //                 its size, and on one of 10 km (1.2 km of them) 7 km lifts the cloud clean out of the weather.
        //   TestTrue      1: the cloud's base, depth and most steps, the size of block, the frames built up over and the sharing between pixels are the loaded settings', as the game would draw them,
        //                 not the fixed ones a picture has always had. (TestSteps and TestBlock still win if set.)
        //   TestDump      1: no picture is drawn. The constants its first frame would be handed are written to the picture's path with .constants on the end, as bytes,
        //                 and after them a few answers of the sums that are kept alike on the processor (see DumpMore). For checking that a change to how the constants are
        //                 put together changes none of them (tools\pack-check.ps1; DumpGame writes the same for the game's own drawing).
        public static float TestRadius = 60000f, TestMountains = 7000f, TestTrue = 0f, TestDump = 0f, TestWide = 0f;
        //   TestMoon      km from the planet's middle to the middle of a made-up moon without air, which the camera is then taken to be at (Planets.MadeUp): 0, there is none. The
        //                 picture is of the planet all the same, from the place it is always taken from: it has to be the same picture (tools\planet-check.ps1).
        public static float TestMoon = 0f;
        //   TestScene     what the weather is, for whatever is drawn from the conditions (Conditions.cs): 0 today's model as it stands, 1 to 18 the made-up scenes (ConditionScenes.Names).
        //   TestSceneClock  the weather's clock of a scene, seconds: the same scene so much later.  TestShow  over 0: that view of the conditions in false colour in place of the cloud (ConditionViews).
        public static float TestScene = 0f, TestSceneClock = 100000f, TestShow = 0f;
        // For checking what happens when a part stops on an error (Faults.cs; tools\fault-check.ps1). All off as they stand.
        //   TestFault       which part throws from inside its own work: 1 the light volume, 2 the air grid, 3 the cloud drawing, 4 cloud shadow in the game's sunlight,
        //                   5 the weather model's update, 6 the weather model's stepping thread, 11 the survey of the ground, 12 the new weather's cloud,
        //                   13 the new weather model's stepping, 14 the record of what lies on the ground, 16 the ground over the rain, 17 the blocks over the rain, 18 the falling drops,
        //                   22 the new drawing's near rays, 23 the new drawing's map of far cloud (with cloudDrawNew on; CloudDraw.cs).
        //   TestFaultTimes  how many times it throws; it counts down by one each time.
        //   TestFaultClock  above 0: the clock the waits before a retry are timed by reads this many seconds and stands still, so a check moves it on by hand.
        public static float TestFault = 0f, TestFaultTimes = 0f, TestFaultClock = 0f;
        // Ground to draw the cloud against and to lay its shadow on, made up (there is no terrain outside the game). All off as they stand.
        //   TestTerrain   0: no ground (the pictures as they always were).  1: a smooth ball at the low ground.  2: the ball with broad rounded hills on it, from a fixed rule.
        //   TestRelief    metres from the foot of those hills to their tops.  TestHillWide  metres from one hill to the next.
        //   TestFlatten   1: the ground is drawn as the game draws far ground: from 30 km off it is pulled towards the planet's average radius, by more the further off, up to four fifths of
        //                 the way at 80 km (the game's Geometry/VertexTemplateBase.hlsli; the cloud's own copy of the rule is `flat` in Cloud, which WeatherState.FarShiftOff leaves out).
        //   TestAverage   metres the average radius is above the low ground (under it: less than 0). The ground is drawn by this figure and the cloud is told it, whichever way it is;
        //                 only held to the most high ground raises a base, since no planet's average is over its highest ground.
        //   TestShadow    1 (with ground): the pass that lays cloud shadow on the ground in the game (PSShade and PSLay) is run on that ground and shown on it, plain and lit. Saved
        //                 beside the picture: <name>-shade.png, the shadow as laid; <name>-truth.png, the shadow worked out the long way for the same picture (TestTruthLooks looks
        //                 along the sun's line from every pixel of ground, no light volume); <name>-real.png, the same for the ground as it really stands and the cloud not moved to
        //                 follow far ground. And said in figures: how far the laid shadow is from each, by distance. (For the graphics card: Sky.TestHardware=1. In software it takes very long.)
        //   Place 8, the far-shadow view: a clear sky with four small separate clouds in a row away from the camera, TestFarFrom to TestFarTo metres off over the ground, each
        //                 TestFarWide across (0: half a cell of the map, and not under 2.5 km) and TestFarCover thick at its middle; the sun 30 degrees up, square to
        //                 the view; the camera TestHeight over the ground under it (5 km if not set), looking at the ground from the nearest of them to the horizon. Its hills are also what the map
        //                 says of the ground, a cell of the map at a time, as the weather model would have read them.
        //   TestSunUp     degrees the sun stands over the horizon where the camera is, if set; TestSunAside  degrees it stands to the right of straight ahead.
        //   TestRaw       1 (with TestGain): the light of the picture is also written as it is, before it is brought down to 255 steps: <name>.raw, three floats a pixel, and the ground
        //                 is lit by the sun as our air leaves it there, by the angle it comes in at, not evenly (tools\air-check.ps1 puts our sky beside the game's own from these).
        //   TestScreen    1: the picture as the player sees it, with the game's own exposure and its way of bringing light down to what a screen shows (TourScreen.cs). Otherwise it is the plain light, cut off
        //                 at the top: good for comparing two builds, and for telling how far apart two lights are, but far darker in the dark than the game.
        public static float TestScreen = 0f;
        public static float TestSunUp = -999f, TestSunAside = 90f, TestRaw = 0f;
        public static float TestTerrain = 0f, TestRelief = 2000f, TestHillWide = 20000f, TestFlatten = 0f, TestAverage = 0f, TestShadow = 0f, TestTruthLooks = 256f, TestFarFrom = 40000f, TestFarTo = 150000f, TestFarWide = 0f, TestFarCover = 0.9f;
        //   TestFlickerSays  1 (with TestFlicker and the new drawing): a line for every measured picture, of what the new drawing says of itself and the work the card last told.
        public static float TestFlickerSays = 0f;
        //   TestGameMaps  1 (with TestFlicker and TestTerrain): the game's shadow maps are there, laid out and marked by the game's own code each frame (MoonCheck.Maps.cs), with the made-up ground in them.
        //                 TestGameMapsNear: how many of the first maps stay in use whatever is looked at (the game's mirror picture sees the ground round the camera to 130 m). TestGameMapsLate: frames
        //                 the count of pixels takes to come back.
        //   TestTipTo     over -900: the view tips from TestPitch to this many degrees up, TestTip degrees a frame after the first TestTipFrom frames, standing for TestTipHold frames at every
        //                 whole TestTipEvery degrees (0: no stops).
        //   TestFlashGrid 1: the light in view, mean of each of 16 x 9 parts of the picture and frame by frame, goes to <name>.grid, with what the maps were.
        public static float TestGameMaps = 0f, TestGameMapsNear = 3f, TestGameMapsLate = 3f, TestTip = 1f, TestTipTo = -999f, TestTipFrom = 30f, TestTipHold = 0f, TestTipEvery = 0f, TestFlashGrid = 0f;
        //   TestPanEvery  over 1: the camera turns by TestPan on every so many-th picture only, as a picture drawn faster than the game steps. Of each picture whose view is that of the one before it is told
        //                 (TestFlickerSays) how much of it is another nevertheless.
        public static float TestPanEvery = 1f;
        //   TestGameMapsBeams  with TestGameMaps: a lattice of beams so many metres up the line to the sun, 40 m across, each half a metre wide and two metres from the next, is in the maps too (its shade
        //                 alone: it is not in the picture).
        public static float TestGameMapsBeams = 0f;

        private static Vector3[] BeamsMake(Vector3 sun, Vector3 right)
        {
            if (TestGameMapsBeams <= 0f)
                return null;
            var all = new System.Collections.Generic.List<Vector3>();
            Vector3 across = Vector3.Normalize(Vector3.Cross(sun, right)), along = Vector3.Cross(across, sun), mid = sun * TestGameMapsBeams;
            for (int n = -10; n <= 10; n++)
                for (int way = 0; way < 2; way++)
                {
                    Vector3 l = way == 0 ? across : along, w = way == 0 ? along : across;
                    Vector3 a = mid + w * (n * 2f - 0.25f) - l * 20f, b = a + w * 0.5f, c = b + l * 40f, d = a + l * 40f;
                    all.AddRange(new[] { a, b, c, a, c, d });
                }
            return all.ToArray();
        }
        internal static DepthStencilState TestNoDepth => _noDepth;

        private static float[] TipMake(int shots)
        {
            if (TestTipTo < -900f || TestPitch < -900f)
                return null;
            var by = new float[shots];
            float at = TestPitch, way = Math.Sign(TestTipTo - TestPitch);
            int hold = (int)TestTipFrom;
            for (int n = 0; n < shots; n++)
            {
                by[n] = MathHelper.ToRadians(at - TestPitch);
                if (hold-- > 0 || at == TestTipTo)
                    continue;
                float next = at + way * TestTip, stop = TestTipEvery > 0f ? (way > 0f ? (float)Math.Floor(at / TestTipEvery + 1.0001) : (float)Math.Ceiling(at / TestTipEvery - 1.0001)) * TestTipEvery : TestTipTo;
                if (way * (stop - TestTipTo) > 0f)
                    stop = TestTipTo;
                if (way * (next - stop) >= -1e-4f)
                {
                    next = stop;
                    hold = (int)TestTipHold;
                }
                at = next;
            }
            return by;
        }

        //   TestPerf      the steps of the PERFORMANCE page's rows that act on the sky, a digit for each: rain in the air, air and haze, cloud shadow, cloud refresh, cloud coarseness (30001: the first at 3, the last at 1; under 0: as the settings say).
        //   TestPerfFrom, TestPerfTo   the measured pictures they hold for; before and after, everything is at full quality. (A row changed in the middle of a moving picture.)
        //   TestPerfTurns (with TestTime) so many rounds, in each of which every step up to TestPerf's is timed in its turn, so that other work on the card falls on all of them alike; the quickest and the middle one of each are said.
        //   TestSmallGusts  the gusts blow (TestSplashStrength), with so much of the smallest size of them; 0: only the two larger. Under 0: none at all, as before.
        public static float TestSmallGusts = -1f;
        public static float TestPerf = -1f, TestPerfFrom = 0f, TestPerfTo = 1e6f, TestPerfTurns = 0f;
        //   TestFlash     how bright a flash of lightning is, three kilometres ahead and to the right, in the measured pictures TestFlashAt and the one after, and again half as bright three pictures on (0: none).
        //   TestWallBars  over 0: the wall (TestWall) is a railing of bars so many metres apart, each a tenth of that thick, and open between them.
        //   TestFlashFar  over -1: the flash is in the cloud so many metres on over the ground, TestFlashAside to the right of that, TestFlashHigh over the low ground, and comes down to it if TestFlashBolt is 1.
        //   TestFlashFor  it is lit in so many measured pictures on end (0: as told above).  TestFlashTwo  a second flash, half as bright and violet, so many metres to the right of the first (0: none).
        public static float TestFlash = 0f, TestFlashAt = 8f, TestWallBars = 0f, TestFlashFar = -1f, TestFlashAside = 0f, TestFlashHigh = 5000f, TestFlashBolt = 0f, TestFlashFor = 0f, TestFlashTwo = 0f;

        private static Vector3D _testFlashWay, _testFlashAside;

        private static void TestFlashNow(int shot, ref Constants data)
        {
            if (TestFlash <= 0f) return;
            int since = shot - (int)TestFlashAt;
            float bright = since == 0 || since == 1 ? TestFlash : since == 3 ? TestFlash * 0.5f : 0f;
            if (TestFlashFor > 0f)
                bright = since >= 0 && since < TestFlashFor ? TestFlash : 0f;
            WeatherSurfaces.Lightning.Active = bright > 0f;
            if (bright <= 0f) return;
            var ahead = -new Vector3(data.Back.X, data.Back.Y, data.Back.Z);
            var up = -Vector3.Normalize(new Vector3(data.Planet.X, data.Planet.Y, data.Planet.Z));
            Vector3 at = ahead * 3000f + new Vector3(data.Right.X, data.Right.Y, data.Right.Z) * 1000f;
            data.FlashAt0 = new Vector4(at + up * 1200f, bright);
            data.FlashTo0 = new Vector4(at, 0.37f);
            data.FlashHue0 = new Vector4(0.9f, 0.95f, 1.3f, 1f);
            if (TestFlashFar <= -1f) return;
            var middle = new Vector3D(data.Planet.X, data.Planet.Y, data.Planet.Z);
            var over = (Vector3D)up;
            Vector3D on = Vector3D.Normalize((Vector3D)ahead - over * Vector3D.Dot((Vector3D)ahead, over)), aside = Vector3D.Cross(on, over);
            double turn = TestFlashFar / data.Ground.X, turnAside = TestFlashAside / data.Ground.X;
            Vector3D way = Vector3D.Normalize(over * Math.Cos(turn) + on * Math.Sin(turn) + aside * Math.Tan(turnAside));
            // (It stands where it was put in its first picture, as in the game, however the camera goes and turns.)
            if (since == 0 || _testFlashWay == Vector3D.Zero) { _testFlashWay = way; _testFlashAside = aside; }
            way = _testFlashWay;
            var from = (Vector3)(middle + way * (data.Ground.X + TestFlashHigh));
            data.FlashAt0 = new Vector4(from, bright);
            data.FlashTo0 = TestFlashBolt > 0.5f ? new Vector4((Vector3)(middle + way * data.Ground.X), 0.37f) : new Vector4(from, -1f);
            if (TestFlashTwo == 0f) return;
            Vector3 second = from + (Vector3)_testFlashAside * TestFlashTwo;
            data.FlashAt1 = new Vector4(second, bright * 0.5f);
            data.FlashTo1 = new Vector4(second, -1f);
            data.FlashHue1 = new Vector4(1.1f, 0.7f, 1.6f, 1f);
        }
        private static string _turnsSaid = "";

        private static void TestPerfNow(int shot)
        {
            if (TestPerf < 0f) return;
            TestPerfSet(shot >= TestPerfFrom && shot < TestPerfTo ? (int)(TestPerf + 0.5f) : 0, 9);
        }

        private static void TestPerfTimed(Device device, DeviceContext context, Query done, int times, ref DrawFrame drawing)
        {
            int all = (int)(TestPerf + 0.5f), last = 0;
            for (int n = all; n > 0; n /= 10) last = Math.Max(last, n % 10);
            var ms = new System.Collections.Generic.List<double>[last + 1];
            for (int n = 0; n <= last; n++) ms[n] = new System.Collections.Generic.List<double>();
            for (int turn = 0; turn < (int)TestPerfTurns; turn++)
                for (int n = 0; n <= last; n++)
                {
                    TestPerfSet(all, n);
                    for (int lap = 0; lap < 2; lap++)       // (the first of the two lets it settle at the step)
                    {
                        context.End(done);
                        while (!context.GetData(done, out int before) || before == 0) { device.DeviceRemovedReason.CheckError(); }
                        long began = System.Diagnostics.Stopwatch.GetTimestamp();
                        for (int again = 0; again < (lap == 0 ? 8 : times); again++)
                            CloudDraw.Frame(ref drawing, ref _testData);
                        context.End(done);
                        while (!context.GetData(done, out int after) || after == 0) { device.DeviceRemovedReason.CheckError(); }
                        if (lap == 1)
                            ms[n].Add((System.Diagnostics.Stopwatch.GetTimestamp() - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency / times);
                    }
                }
            _turnsSaid = "\n  in turns";
            for (int n = 0; n <= last; n++)
            {
                ms[n].Sort();
                _turnsSaid += string.Format(System.Globalization.CultureInfo.InvariantCulture, "; step {0}: {1:0.000} ms, the middle one {2:0.000}", n, ms[n][0], ms[n][ms[n].Count / 2]);
            }
            TestPerfSet(all, 9);
        }

        // Every row at its digit of `steps`, and none lower than `most`.
        private static void TestPerfSet(int steps, int most)
        {
            WeatherState.PerfRain = Math.Min(most, steps / 10000 % 10);
            WeatherState.PerfAir = Math.Min(most, steps / 1000 % 10);
            WeatherState.PerfSkyLight = Math.Min(most, steps / 100 % 10);
            WeatherState.PerfCloudRefresh = Math.Min(most, steps / 10 % 10);
            WeatherState.PerfCloudCoarse = Math.Min(most, steps % 10);
        }
        private static readonly System.Text.StringBuilder _flickerLines = new System.Text.StringBuilder();
        private static double _walkMs;
        private static string _tallySaid = "";

        // A half-sized number as the card keeps it, as an ordinary one.
        internal static float HalfOf(ushort h) => FromHalf(h);
        private static float FromHalf(ushort h)
        {
            int e = (h >> 10) & 31, m = h & 1023;
            float v = e == 0 ? m / 1024f * (float)Math.Pow(2.0, -14.0) : e == 31 ? float.PositiveInfinity : (1f + m / 1024f) * (float)Math.Pow(2.0, e - 15);
            return (h & 0x8000) != 0 ? -v : v;
        }
        private static int _walkTimed;
        private static double _drawNewMs;        // (offline, TestTime: the new drawing's own passes, ms a frame)
        private static double _walkLeast;       // (the quickest of them: the card slows its clock down when it has little to do. TestTime over 1: the walk is drawn so many times over for each reading, which keeps it awake)

        // A direction turned about another by an angle.
        private static Vector3 TurnedAbout(Vector3 v, Vector3 about, float angle)
        {
            float c = (float)Math.Cos(angle), sn = (float)Math.Sin(angle);
            return v * c + Vector3.Cross(about, v) * sn + about * (Vector3.Dot(about, v) * (1f - c));
        }     // (TestSnow: how much of what falls in the made-up storm is snow. TestHeight, TestPitch: the camera's height over the ground and how far up it looks, if set. TestLying: how much snow lies on the ground everywhere. TestBlown: over 0, the ground round the camera is told of, smooth and level, so that lying snow blows over it, in a wind of so many m/s.)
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

        // Which planet the sums are done on is not kept here: it is the sky planet of the record every part goes by
        // (Planets.cs), its centre and the low ground the weather model measured, read in one piece each time. All that
        // is kept is whether the sky has been drawn yet, for until it has there is no map here to do the sums on.
        private static bool _rainKnown;

        private static bool RainPlanet(out Vector3D rainCentre, out float rainLow)
        {
            PlanetFrame frame = Planets.Now;
            rainCentre = frame.Sky != null ? frame.Sky.Centre : Vector3D.Zero;
            rainLow = frame.LowGround;
            return _rainKnown && frame.GroundKnown;
        }

        /// <summary>Whether the sky has been drawn yet, so that the rain on the ground can be told. For the ground fault view's words.</summary>
        internal static bool RainKnown => _rainKnown;

        private static float Sat(float v) { return v < 0f ? 0f : v > 1f ? 1f : v; }
        private static float Frac(float v) { return v - (float)Math.Floor(v); }
        private static float Smooth(float a, float b, float v) { float t = Sat((v - a) / (b - a)); return t * t * (3f - 2f * t); }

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

        /// <summary>How many times as far behind its cloud what falls is left for being that much snow (snow falls so much slower than rain's 8 m/s).</summary>
        private static float Slower(float snow)
        {
            Resolved use = Resolved.Now;
            return Materials.Rain.CurtainFall(use) / Materials.Seen(use, MathHelper.Clamp(snow, 0f, 1f), m => m.CurtainFall);
        }

        // The second map (ground height, dry rise, rising, ground humidity) as the shader reads it for
        // the rising: taken over blocks of four cells by four, and eased from one block to the next.
        // (Four by four on a 60 km planet. On a large one the shader reads a finer copy of the map, and so does this:
        // blocks half or a quarter as wide, PlanetFactors.MapFiner.)
        private static Vector4 LiftEased(float u, float v, int block = 4)
        {
            block = Math.Max(block >> Resolved.Now.Planet.MapFiner, 1);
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

        /// <summary>
        /// How much lightning a place can make, 0 to 1, with where the ground is under it and the middle of the base of the
        /// storm over it (the cells, CloudAsk.Storms).
        /// </summary>
        public static float ThunderAt(Vector3D place, out Vector3D ground, out Vector3D cloud)
        {
            ground = cloud = place;
            try
            {
                return NewThunderAt(place, out ground, out cloud);
            }
            catch
            {
                return 0f;
            }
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
                return NewRainAt(place, out rate);
            }
            catch
            {
                return false;
            }
        }

        // ---- rain seen falling close to the camera ---------------------------------------------------------------
        private static Texture2D _shownTexture;
        private static ShaderResourceView _shownView;
        private static bool _shownFilled;
        private static int _shownWide, _shownTall;
        private static Format _shownFormat;
        private static volatile bool _shownReady;
        private static bool _shownFailed;

        /// <summary>Last frame's finished picture, for glossy surfaces to mirror. Null when there is none.</summary>
        public static ShaderResourceView SkyShown => _shownReady && SkyLight != null && _skyReaches > 0f ? _shownView : null;
        private static readonly Lights.Lamp[] NearLamps = new Lights.Lamp[Lights.Max];
        private static int _nearLamps;
        private static Vector4 _falls, _falls2, _rainWay, _fallsSide = new Vector4(1f, 0f, 0f, 0f), _fallsNorth = new Vector4(0f, 0f, 1f, 0f), _fallsUp = new Vector4(0f, 1f, 0f, 0f), _fallsAt;
        private static Vector3D _fallsCamera;
        private static Vector2 _lean;
        private static float _fasterHere;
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
        /// <summary>
        /// How much blown snow there is where the camera is, 0 to 1: the very billows that are drawn streaming over the
        /// ground (Drift in the shader, the same sum), at the camera's own place. It comes and goes as each gust passes.
        /// What the wind throws at you is not only what is falling from the cloud: this is added to that, for what
        /// builds up on you, on things near by and on the visor.
        /// </summary>
        public static float DriftHere => Planets.AirHere ? _driftHere : 0f;
        private static volatile float _driftHere;

        // Match DriftDepth in the shader for powder reaching a visor or boots.
        internal static float DriftDepth(float height, float growth, float lift, float loose, float age)
        {
            float launch = Sat(loose * (float)Math.Exp(3f * age));
            return height * (0.45f + 1.1f * lift * launch) * (1f + growth * age);
        }

        internal static float DriftBelow(float start, float growth, float age) => 0.5f * start * growth * age;

        private static float DriftBottom(Resolved use) =>
            -3f - DriftBelow(1.55f * use.SnowDriftHeight, 0.01f * use.SnowDriftGrowth, 1f);

        private static float Airborne(Vector3D ground, float lying, float above, float gain, float ageMass)
        {
            Resolved use = Resolved.Now;
            if (!Materials.Now.SnowBlows || use.SnowDrift <= 0.001f || lying <= 0.05f || !WeatherMap.HereValid)
                return 0f;
            Vector3 set = Gusts.Wrapped(ground, Gusts.Wrap) - Gusts.DriftWrapped(Gusts.Wrap);
            float blows = Math.Max(WeatherState.WindSpeedSteady, 0f) * use.SnowDriftLikely;
            float speed = Gusts.Speed(blows * (1f + gain), Gusts.LocalSignal(set, gain));
            float begins = use.SnowDriftWind;
            float lift = Smooth(begins, begins + Math.Max(begins * 0.8f, 2f), speed);
            float lifts = lift * lying;
            float age = Sat(ageMass / lying), growth = 0.01f * use.SnowDriftGrowth;
            float start = DriftDepth(use.SnowDriftHeight, 0f, lift, lying, age);
            float down = DriftBelow(start, growth, age), deep = start * (1f + growth * age);
            float underside = Math.Max(-above - 0.25f, 0f) / (2.75f + down);
            float high = Math.Max(above / Math.Max(deep, 0.1f), underside * (down / (2.75f + down)));
            if (lifts <= 0.01f || high >= 1f || underside >= 1f)
                return 0f;
            float edge = Smooth(-3f - down, -0.25f, above) * (1f - Smooth(0.85f, 1f, high));
            return Sat((float)Math.Exp(-3.2f * high) * Sat((Gusts.Billow(set) - 0.28f - 0.36f * high) * 3f)
                * lifts * edge * Math.Min(use.SnowDrift, 1.5f));
        }

        internal static float PowderAtFeet(Vector3D feet)
        {
            if (!NearGround.PowderAt(feet, out Vector4 cell, out float level) || Planets.Now.Sky == null)
                return 0f;
            Vector3D radial = feet - Planets.Now.Sky.Centre;
            double height = radial.Length() - level - cell.X;
            if (height < DriftBottom(Resolved.Now) || height > 1.55 * Resolved.Now.SnowDriftHeight * (1.0 + 0.01 * Resolved.Now.SnowDriftGrowth))
                return 0f;
            return Airborne(feet - Vector3D.Normalize(radial) * height, cell.Y, (float)height, cell.Z, cell.W);
        }

        private static void NoteDrift(float seconds, float lying, float above, float gain, float ageMass)
        {
            float now = 0f;
            if (above >= DriftBottom(Resolved.Now) && !WeatherState.IndoorsHere && WeatherState.WeatherAir > 0.05f)
                now = Airborne(ShelterFeed.CameraNow - (Vector3D)WeatherState.Up * above, lying, above, gain, ageMass);
            _driftHere += (now - _driftHere) * Math.Min(1f, seconds * 4f);
        }

        private static bool _testingFall;
        private static float _flakes;       // how much of what is seen falling close by is snow, 0 to 1 (it changes over a few seconds as rain turns to snow)
        private static float _fallsShown;

        /// <summary>Whether anything would be seen falling within reach of the camera, if nothing kept it off. What finds out what does (FallShadow) works while this
        /// is so, and not while drops are drawn: indoors none are drawn until it is known which blocks stand round the camera.</summary>
        internal static volatile bool FallsNear;
        private static bool _fallsFollow;

        /// <summary>For the status page: what the drops seen falling are going by.</summary>
        public static string FallsStatus = "Falling drops: not worked out yet.";

        /// <summary>Once a frame: which way and how fast the rain is going past the camera, how hard it is raining here, and how far the drops have got.</summary>
        private static void NoteFalls(float seconds)
        {
            Resolved use = Resolved.Now;
            try
            {
                // How many: on auto, by how hard it is raining here (the heaviest rain is two drops to a
                // place); by hand, as set, whatever the weather is doing. Being indoors does not turn
                // it off: each drop is left out by itself if a grid's blocks stand in the rain's way
                // (FallShadow), so from inside, the rain is still seen falling outside. Only where
                // there is no map of the grid to go by is it turned off indoors.
                // (And where there is no air there is nothing falling round the camera to be drawn at all, whatever the map has for
                // the planet's ground far below.)
                bool bare = !Planets.AirHere, blind = bare || WeatherState.IndoorsHere && FallShadow.GridsNow == 0;
                Material falling = Materials.Now;
                // (Set by hand, for trying things out: so much everywhere round the camera, whatever the weather. WeatherState.Falls.cs.
                // A dust storm too: it is not seen falling by itself, and by hand the drops used to be put out by it.)
                bool byHand = WeatherState.FallingByHand(_flakes);
                float hand = WeatherState.FallingHand(_flakes);
                float want = blind ? 0f
                    : byHand ? hand * WeatherState.FallingMany(use, _flakes)
                    : falling.SeenFalling ? MathHelper.Clamp(WeatherState.StormHere, 0f, 1f) * WeatherState.FallingMany(use, _flakes) : 0f;
                WeatherState.RainStreaksNow = want;

                // Rain or snow: whichever is falling here (by how cold the ground is, or as picked). One figure drives both,
                // how hard it is coming down; what it comes down as changes how it looks and how it falls. Snow falls far
                // slower (the fall speed of the material, which the wind near the ground is set against: so the same wind
                // carries a flake several times as far sideways as a drop). And each has its own settings for how many there
                // are, how big, how far off they are drawn and the rest: what is used is the one's or the other's, or between
                // the two for the few seconds one is turning to the other.
                // (Near freezing some of each: the flakes' share of what falls, by the same rule as what lands, WeatherState.FlakesWanted.)
                // (Where one of the two is set by hand and the other is not, it is that one that falls, however warm or cold it is: rain by hand came to nothing
                // wherever the weather had it cold enough for snow.)
                bool inPowder = use.SnowDriftFlakes > 0f && DriftHere > 0.002f && falling.SnowBlows && WeatherState.FlakesAuto && WeatherState.DropsAuto;
                bool powderAlone = inPowder && WeatherState.RainHere < 0.002f;
                float flakesWanted = !WeatherState.FlakesAuto || powderAlone ? 1f : !WeatherState.DropsAuto ? 0f : WeatherState.FlakesWanted;
                bool snowing = flakesWanted > 0f;
                // Switch test modes immediately. Only natural rain/snow transitions need a crossfade.
                if (!WeatherState.FlakesAuto || !WeatherState.DropsAuto || _testingFall || powderAlone)
                    _flakes = flakesWanted;
                else
                    _flakes += (flakesWanted - _flakes) * Math.Min(1f, seconds * 0.7f);
                _testingFall = !WeatherState.FlakesAuto || !WeatherState.DropsAuto;
                if (_flakes < 0.003f && !snowing)
                    _flakes = 0f;
                float asMany = WeatherState.FallingMany(use, _flakes);
                byHand = WeatherState.FallingByHand(_flakes);
                hand = WeatherState.FallingHand(_flakes);

                // On auto, how many drops there are goes by the rain where each drop is, not where the camera is (the card's
                // map of the rain round the camera, PSRainMap): two to a place in the heaviest rain, as before. So what is
                // handed over is that scale, for as long as it is raining anywhere on the map; the card does the rest.
                // (Until the card has answered, by the rain at the camera, as it used to be.)
                bool follows = !blind && !byHand;     // (by the rain where each drop is; only the test control set by hand puts as many everywhere, whatever the weather)
                float scale = byHand && !blind ? hand * asMany : want;
                if (follows)
                {
                    bool asked = _hereTicks != 0 && System.Diagnostics.Stopwatch.GetTimestamp() - _hereTicks < System.Diagnostics.Stopwatch.Frequency;
                    // (Whether the card's answer has been read back only decides whether the drops are drawn at all. The drops go by
                    // the map on the card whether or not anything has been read back from it: they used to fall back to the rain at
                    // the camera whenever the answer was late or could not be read, which on some machines is always, and then they
                    // were all round the camera as before, curtain or no curtain.)
                    bool any = !asked || _hereAround > 0.002f;
                    scale = (inPowder || (falling.SeenFalling && any)) ? asMany : 0f;      // (the setting is the scale: so many drops to a place where the rain is at its heaviest)
                }

                WeatherState.RainStreaksAround = scale;
                FallsNear = !bare && asMany > 0f && (byHand ? hand > 0f : inPowder || falling.SeenFalling)
                    && (byHand || inPowder || _hereTicks == 0 || System.Diagnostics.Stopwatch.GetTimestamp() - _hereTicks >= System.Diagnostics.Stopwatch.Frequency || _hereAround > 0.002f);
                _nearLamps = scale > 0f || EdgeDrips.LivesNow > 0 ? Math.Min(Lights.Copy(NearLamps), 8) : 0;
                if (byHand || _fallsFollow != follows)
                    _fallsShown = scale;
                else
                    _fallsShown += (scale - _fallsShown) * Math.Min(1f, seconds * 3f);
                if (_fallsShown < 0.003f && scale <= 0f)
                    _fallsShown = 0f;
                _fallsFollow = follows;
                if (ShelterFeed.MenuOpen())
                    FallsStatus = bare ? "Falling drops: none, there is no air here."
                        : blind ? "Falling drops: off (indoors, with no map of the grid to go by)."
                        : byHand ? (_flakes >= 0.5f ? "Snow" : "Rain") + " test (AUTO off) " + hand.ToString("P0", System.Globalization.CultureInfo.InvariantCulture) + " around you."
                        : follows ? "Falling drops: each goes by the rain where it is. Rain at the camera " + _hereRain.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
                            + ", the most within reach " + _hereAround.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " (each includes the rain amount setting)."
                        : "Falling drops: by the rain at the camera only (the graphics card has not answered with its map of the rain).";

                // How far the camera has gone since the last frame, in metres east, north and up: RainDrops.Move adds
                // that up, and it is what the rain is fixed to. Counted this way, and not from the middle of the
                // world, nothing far off is used that could swing the rain about when east and north turn a little
                // as the camera goes round the planet.
                Vector3 east = WeatherState.East, north = WeatherState.North, up = WeatherState.Up;
                Vector3D camera = ShelterFeed.CameraNow;
                Vector3 moved = _fallsHad ? (Vector3)(camera - _fallsCamera) : Vector3.Zero;
                if (moved.LengthSquared() > 500f * 500f)
                    moved = Vector3.Zero;       // carried off somewhere else altogether
                _fallsCamera = camera;
                _fallsHad = true;

                // The rain's own fall and the wind, with its gusts: how fast it comes down, and how far it is carried sideways for each metre of that.
                // (By hand it may be another thing than the weather has falling: then by how fast that one falls.)
                float fallingSpeed = byHand || powderAlone ? WeatherState.FallOf(_flakes < 0.5f ? Materials.Rain : Materials.Snow) : WeatherState.FallSpeedNow;
                // (With the smallest gusts on, each drop goes with the gust where it is itself, and what they all share is the steady wind: RainDrops.Carried.)
                bool each = Gusts.SmallOn && Gusts.Strength > 0f;
                Vector3 through = WeatherState.WindDirection * (each ? WeatherState.WindSpeedLocal : Gusts.Speed(WeatherState.WindSpeedLocal, Gusts.Here)) - up * fallingSpeed;
                float down = Math.Max(-Vector3.Dot(through, up), 0.5f);
                var lean = new Vector2(Vector3.Dot(through, east) / down, Vector3.Dot(through, north) / down);
                // (The lean that the rain is looked up by, in the map of the rain and in what stands over a place, is held to
                // three across for one down. How the drops themselves go is not: snow falls at a metre and a half a second, and
                // held so it went sideways at four or five however hard it blew, flakes drifting down slowly in a gale. Every
                // flake goes sideways at the wind's own speed, and down at its own.)
                Vector2 leanWhole = lean;
                if (lean.LengthSquared() > 9f)
                    lean *= 3f / lean.Length();
                _lean += (lean - _lean) * Math.Min(1f, seconds * 1.5f);     // (a gust leans it over a second, not at once)
                _rainWay = new Vector4(through.LengthSquared() > 0.01f ? Vector3.Normalize(through) : -up,
                    Materials.Seen(use, _flakes, m => m.LampLit));
                RainDrops.Move(new Vector3(Vector3.Dot(moved, east), Vector3.Dot(moved, north), Vector3.Dot(moved, up)),
                    new Vector3(leanWhole.X, leanWhole.Y, -1f) * (down * Materials.Seen(use, _flakes, m => m.Pace)), seconds, Materials.Seen(use, _flakes, m => m.Pace), use.RainStreakSlide,
                WeatherState.FallOf(Materials.Snow) * use.SnowFlakeSpeed * use.SnowDriftFall,
                each ? new RainDrops.Carried
                {
                    Wind = WeatherState.WindSpeedLocal * Materials.Seen(use, _flakes, m => m.Pace), Strength = Gusts.Strength, Gain = WeatherState.WindGain, Over = WeatherState.OverGround,
                    Way = new Vector2(Vector3.Dot(WeatherState.WindDirection, east), Vector3.Dot(WeatherState.WindDirection, north)),
                } : default);
                // What keeps the drops off is found by going back up the very way they go, as they are moved (RainDrops.Flow, with its own
                // easing into a gust): so the edge of a dry place slants as the drops at it slant, in a gust too. (It used to be put together
                // apart from that, from the lean as the rain map has it, and in a gust the two differed for a second or so.)
                // (That is asked of what stands near the camera: so it goes with the gust at the camera, as those drops do.)
                Vector3 leans = RainDrops.Flow;
                if (each)
                {
                    float faster = (Gusts.Speed(WeatherState.WindSpeedLocal, Gusts.Here) - WeatherState.WindSpeedLocal) * Materials.Seen(use, _flakes, m => m.Pace);
                    _fasterHere += (faster - _fasterHere) * Math.Min(1f, seconds * 1.5f);
                    leans += new Vector3(Vector3.Dot(WeatherState.WindDirection, east), Vector3.Dot(WeatherState.WindDirection, north), 0f) * _fasterHere;
                }
                else
                    _fasterHere = 0f;
                RainDrops.Leans = leans;
                FallShadow.Give(leans);
                DripsWeather(bare, leans, RainDrops.Speed, east, north, up, seconds);


                _falls = new Vector4(_lean.X, _lean.Y, _fallsFollow ? 1f : 0f, _fallsShown);
                _falls2 = new Vector4(0f, use.SkyMirrorDull, 0f, use.RainStreakLight);
                _fallsSide = new Vector4(east, 0f);
                _fallsNorth = new Vector4(north, 0f);
                _fallsUp = new Vector4(up, Materials.Seen(use, _flakes, m => m.Grows));
                _fallsAt = new Vector4(0f, 0f, 0f, Materials.Seen(use, _flakes, m => m.Far));
            }
            catch
            {
                _falls = Vector4.Zero;
            }
        }

        // How much longer a step of the walk gets for each metre further off: from the step set for
        // right by the camera to the step set for the far distance, evenly, and on at the same rate beyond.
        // (By the step as it is set, not as it is on this planet: how fast steps grow is the same on every planet.)
        private static float StepGrows(Resolved use)
        {
            float near = use.StepNear / use.Planet.AirDepthLess;
            float far = MathHelper.Clamp(use.StepFar, near, 5000f);
            return Math.Max((far - near) / use.StepFarAt, 0.0005f);
        }

        public static string Picture(byte[] cloudAndRain, string path, int place)
        {
            // (The made-up planet first, and then every setting's value as used on it, worked out now: whoever asked for the picture
            // has just set them.)
            float low = Planets.MadeUp().LowGround;
            Resolved use = Resolved.Fresh();
            // The storm views are drawn larger and over more frames, to show the surface of the cloud.
            bool fine = place >= 5;
            int big = Math.Max((int)TestBig, 1);
            int wide = (fine ? 960 : 640) * big, tall = (fine ? 540 : 360) * big;
            if (TestWide > 0.5f)
            {
                wide = (int)TestWide;        // (the owner's window is 2736 x 1432)
                tall = (int)(TestWide * 1432f / 2736f + 0.5f);
            }

            int smallWide = wide / 2, smallTall = tall / 2, rounds = fine ? 28 : 12;
            // For measuring how much the picture flickers from frame to frame (TestFlicker: over how many frames, 0: not
            // measured). Then it is built up the way the game builds it, not the way that makes the best still: the size of
            // block the settings ask for (or TestBlock), each pixel's turn coming round once in so many frames, the same
            // fixed build-up, for TestWarm frames first; and then the finished picture is read after every frame.
            bool flicker = fine && TestFlicker > 1.5f;
            int block = 2, shots = 1;
            if (flicker)
            {
                block = MathHelper.Clamp((int)((TestBlock > 0.5f ? TestBlock : use.CloudScale) + 0.5f), 1, 8);
                while (block > 1 && (wide % block != 0 || tall % block != 0))
                    block--;
                smallWide = wide / block;
                smallTall = tall / block;
                rounds = Math.Max((int)TestWarm, 1);
                shots = (int)TestFlicker;
            }
            // Drawn as the settings say (TestTrue), a still is built the way the game builds its picture: the block the
            // game would pick for a screen of this size, and each frame given the share of the kept picture the settings
            // give it. It is left to settle for long enough that every pixel has had its turn twice and the build-up has
            // run three times its length (never more than 400 frames: this is drawn in software).
            bool settingsTrue = TestTrue > 0.5f;
            float trueFrames = use.CloudFrames;
            if (settingsTrue && !flicker)
            {
                block = SelectPixelScale(TestBlock > 0.5f ? TestBlock : use.CloudScale, wide, tall, out _);

                smallWide = (wide + block - 1) / block;
                smallTall = (tall + block - 1) / block;
                rounds = Math.Min(Math.Max(rounds, 2 * block * block + (int)(3f * trueFrames)), 400);
                if (Tour.Now != null && Tour.Rounds > 0)
                    rounds = Tour.Rounds;
            }
            float[] lightSum = flicker ? new float[wide * tall] : null, lightSquares = flicker ? new float[wide * tall] : null, lightLast = flicker ? new float[wide * tall] : null, lightMoved = flicker ? new float[wide * tall] : null;
            string flickerSaid = "", partsSaid = "", nearSaid = "";
            _drawNewMs = 0.0;
            bool dusk = place == 4;
            if (dusk)
                place = 2;
            try
            {
                // The shaders are built first, each on a thread with a deep stack, exactly as the game builds them. Create
                // below then only reads them back. Left to Create they were built on whatever thread asked for the picture,
                // and when that was a script's own thread with its one megabyte the compiler ran out of stack in the
                // largest of them: Windows put an error box on the screen and the run hung until it was clicked away.
                // (That only showed when the shaders were not already kept on disc, as with a build nobody had warmed.)
                var wanted = new System.Collections.Generic.List<string[]>();
                Shaders(wanted);
                // A classic sunset sweep never dispatches the optional near ray shader.
                if (TestSunset > 0.5f && !CloudDraw.On && TestNear < 0.5f)
                    wanted.RemoveAll(shader => shader[1] == "CSNear");
                // (The long way of working out ground shadow is built only for a picture that asks for it.)
                if (TestShadow > 0.5f && TestTerrain > 0.5f)
                    wanted.Add(new[] { NewText, "PSTruth", "ps_5_0" });
                string unbuilt = ShaderBin.CompileEach(wanted);
                if (unbuilt != null)
                    return "failed: the shaders did not build: " + unbuilt;

                using (var device = new Device(TestHardware > 0.5f ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
                {
                    Release();
                    byte[] puff = MakePuff(PuffSide);
                    Create(device, puff);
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
                    // (`low`: the made-up planet's low ground, in metres from its middle, from the made-up record of the planet: TestRadius,
                    // kept to a size the rest can be drawn at, not under a kilometre.)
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
                    // The made-up ground, if any is asked for (TestTerrain): how high it stands over the low ground, by direction from the planet's middle.
                    bool farView = place == 8, terrainOn = TestTerrain > 0.5f;
                    double hillSpan = TestTerrain > 1.5f ? Math.Max(TestRelief, 0f) : 0.0, hillTurns = 2.0 * Math.PI * low / Math.Max(TestHillWide, 100f);
                    Func<Vector3D, double> hill = toward => hillSpan <= 0.0 ? 0.0 : hillSpan * (0.5 + (Math.Sin(hillTurns * Vector3D.Dot(toward, HillA) + 0.7) + Math.Sin(hillTurns * 1.31 * Vector3D.Dot(toward, HillB) + 2.1) + Math.Sin(hillTurns * 0.73 * Vector3D.Dot(toward, HillC) + 4.4)) / 6.0);
                    // What the cloud is told of the ground. In the far-shadow view the map's ground is these hills, so a full byte of it stands for their height; and the average
                    // radius is the one set, over the low ground or under it. In every other view both are the weather model's, as they always were.
                    float liftSpan = farView && hillSpan > 0.0 ? (float)hillSpan : WeatherMap.GroundLift;
                    float averageUp = farView ? Math.Min(TestAverage, liftSpan) : WeatherMap.AverageUp;
                    // (The ball that is taken for ground where the picture has none: a little under the low ground, and under the far ground as it is drawn if that is let down further.)
                    // (The tour's pictures have the planet's own ground, and that can lie a good deal further down.)
                    float ballRadius = low + (Tour.Now != null ? Tour.Now.Lowest : Math.Min(averageUp, 0f) - 300f * Math.Min(use.Planet.Size, 1f));
                    _planetSaid = string.Format(System.Globalization.CultureInfo.InvariantCulture, "\n  {0} The picture was drawn with: low ground {1:R} m from the middle, most a base is raised by high ground {2:R} m, average radius {3:R} m over the low ground.\n  {4}",
                        Planets.Line(), low, liftSpan, averageUp, PlanetFactors.Line());
                    var farAt = new float[4];
                    for (int k = 0; k < farAt.Length; k++)
                        farAt[k] = Math.Max(TestFarFrom, 1000f) * (float)Math.Pow(Math.Max(TestFarTo, TestFarFrom + 1000f) / Math.Max(TestFarFrom, 1000f), k / (farAt.Length - 1.0));
                    if (farView)
                    {
                        // A clear sky with a few small clouds in a row going north from the camera, no rain and no rising air, a 15 m/s wind from the west.
                        // The ground the map tells of is the made-up hills, each cell of the map their mean height over that cell (a reading as coarse as the
                        // map, as the model's is of real ground: on a large planet one cell is wider than a hill).
                        Vector3 farEast = Vector3.Normalize(new Vector3(-stormWay.Z, 0f, stormWay.X)), farNorth = Vector3.Cross(farEast, stormWay);
                        float farWide = TestFarWide > 0f ? TestFarWide : Math.Max(2500f, 0.5f * MathHelper.TwoPi * low / fineW);
                        var farMid = new Vector3[farAt.Length];
                        for (int k = 0; k < farAt.Length; k++)
                        {
                            // (Each is put at the middle of the cell of the map it falls in, so that a cloud no wider than a cell is as thick as asked for
                            // wherever the row happens to lie on the map; how far off it then is, is what is said of it from here on.)
                            Vector3 mid = stormWay * (float)Math.Cos(farAt[k] / low) + farNorth * (float)Math.Sin(farAt[k] / low);
                            int row = MathHelper.Clamp((int)((0.5 - Math.Asin(MathHelper.Clamp(mid.Y, -1f, 1f)) / Math.PI) * fineH), 0, fineH - 1), col = MathHelper.Clamp((int)((Math.Atan2(mid.Z, mid.X) + Math.PI) / (2.0 * Math.PI) * fineW), 0, fineW - 1);
                            double la = (0.5 - (row + 0.5) / fineH) * Math.PI, lo = (col + 0.5) / fineW * 2.0 * Math.PI - Math.PI;
                            farMid[k] = new Vector3((float)(Math.Cos(la) * Math.Cos(lo)), (float)Math.Sin(la), (float)(Math.Cos(la) * Math.Sin(lo)));
                            farAt[k] = (float)Math.Atan2(Vector3.Dot(farMid[k], farNorth), Vector3.Dot(farMid[k], stormWay)) * low;
                        }

                        Parallel.For(0, fineH, row =>
                        {
                            for (int col = 0; col < fineW; col++)
                            {
                                int n = col + row * fineW;
                                float la = (0.5f - (row + 0.5f) / fineH) * MathHelper.Pi, lo = ((col + 0.5f) / fineW) * MathHelper.TwoPi - MathHelper.Pi;
                                var way = new Vector3((float)(Math.Cos(la) * Math.Cos(lo)), (float)Math.Sin(la), (float)(Math.Cos(la) * Math.Sin(lo)));
                                float cloud = 0f;
                                foreach (Vector3 mid in farMid)
                                {
                                    float off = (float)Math.Acos(MathHelper.Clamp(Vector3.Dot(way, mid), -1f, 1f)) * low;
                                    cloud = Math.Max(cloud, MathHelper.Clamp(TestFarCover, 0f, 1f) * (float)Math.Exp(-off * off / (farWide * farWide)));
                                }

                                double high = 0.0;
                                if (hillSpan > 0.0)
                                {
                                    for (int part = 0; part < 16; part++)
                                    {
                                        double la2 = (0.5 - (row + (part / 4 + 0.5) / 4.0) / fineH) * Math.PI, lo2 = ((col + (part % 4 + 0.5) / 4.0) / fineW) * 2.0 * Math.PI - Math.PI;
                                        high += hill(new Vector3D(Math.Cos(la2) * Math.Cos(lo2), Math.Sin(la2), Math.Cos(la2) * Math.Sin(lo2))) / 16.0;
                                    }
                                }

                                Cells[n * 4] = (byte)(cloud * 255f);
                                Cells[n * 4 + 1] = 0;
                                Cells[n * 4 + 2] = (byte)((0.5f + 15f / 80f) * 255f);
                                Cells[n * 4 + 3] = 128;
                                Cells[fineN * 4 + n * 4] = (byte)(MathHelper.Clamp((float)high / liftSpan, 0f, 1f) * 255f + 0.5f);
                                Cells[fineN * 4 + n * 4 + 1] = 0;
                                Cells[fineN * 4 + n * 4 + 2] = 0;
                                Cells[fineN * 4 + n * 4 + 3] = 0;
                                Cells[fineN * 8 + n * 4] = (byte)(MathHelper.Clamp(TestSnow, 0f, 1f) * 255f);
                                Cells[fineN * 8 + n * 4 + 1] = (byte)(MathHelper.Clamp(TestLying, 0f, 1f) * 255f);
                            }
                        });
                    }

                    if (place == 5 || place == 7)
                    {
                        // A round patch of deep cloud 5 km across its middle with rain at the heart of it, a
                        // thin field of small cloud all round, a 15 m/s wind from the west, level ground.
                        for (int n = 0; n < fineN; n++)
                        {
                            float la = (0.5f - (n / fineW + 0.5f) / fineH) * MathHelper.Pi, lo = ((n % fineW + 0.5f) / fineW) * MathHelper.TwoPi - MathHelper.Pi;
                            var way = new Vector3((float)(Math.Cos(la) * Math.Cos(lo)), (float)Math.Sin(la), (float)(Math.Cos(la) * Math.Sin(lo)));
                            float off = (float)Math.Acos(MathHelper.Clamp(Vector3.Dot(way, stormWay), -1f, 1f)) * low;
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
                            Cells[fineN * 8 + n * 4] = (byte)(MathHelper.Clamp(TestSnow, 0f, 1f) * 255f);
                            Cells[fineN * 8 + n * 4 + 1] = (byte)(MathHelper.Clamp(TestLying, 0f, 1f) * 255f);
                        }
                    }

                    DeviceContext context = device.ImmediateContext;
                    context.UpdateSubresource(Cells, _map, 0, WeatherMap.FineW * 4);
                    context.GenerateMips(_mapView);
                    UploadLift(context);
                    if (TestBlown > 0f)
                    {
                        var level = new VRageMath.Vector4[NearHigh.Length];
                        for (int n = 0; n < level.Length; n++)
                            level[n].Y = Sat(TestLying * 2.5f);
                        context.UpdateSubresource(level, _near, 0, NearGround.Side * 16);
                    }

                    // Where the camera is: over (or under) a spot on the planet, looking along its east.
                    int cell = place == 3 ? thickest : (WeatherMap.W / 3 + (WeatherMap.H * 2 / 5) * WeatherMap.W);
                    float lat = (0.5f - (cell / WeatherMap.W + 0.5f) / WeatherMap.H) * MathHelper.Pi, lon = ((cell % WeatherMap.W + 0.5f) / WeatherMap.W) * MathHelper.TwoPi - MathHelper.Pi;
                    var out_ = new Vector3((float)(Math.Cos(lat) * Math.Cos(lon)), (float)Math.Sin(lat), (float)(Math.Cos(lat) * Math.Sin(lon)));
                    Vector3 east = Vector3.Normalize(new Vector3(-out_.Z, 0f, out_.X)), north = Vector3.Cross(east, out_);
                    // (The weather the plain views have always been drawn with, as high and as deep as suits the made-up planet.)
                    float baseHeight = (stormView && !settingsTrue ? 1000f : 2000f) * use.Planet.AirDepth, depthOfCloud = (stormView && !settingsTrue ? 9000f : 3500f) * use.Planet.AirDepth;

                    // (From orbit: one and a half radii up, which is the 90 km it always was over the 60 km planet. From near the ground and from
                    // just above the tops: as much higher or lower than there as the planet's weather is deeper or shallower, or the view from the
                    // ground of a 10 km planet, whose cloud begins 10 m up, would be from well inside the cloud.)
                    float height = place == 0 ? 1.5f * low : place == 2 ? baseHeight + depthOfCloud + 1200f * use.Planet.AirDepth : 150f * use.Planet.AirDepth;
                    if (place == 0 && FarPlanets.TestRadii > 0f)
                        height = FarPlanets.TestRadii * Planets.Now.Sky.MaxRadius - low;
                    // (Under the weather's thickest cloud one stands on its own ground: 150 m over the low ground was inside the mountains the rain falls on, in the dark.)
                    if (place == 3)
                    {
                        WeatherMap.TourGround(out_, out float stands, out _);
                        height += Math.Max(stands, 0f);
                    }

                    float pitch = MathHelper.ToRadians(place == 0 ? -90f : place == 2 ? -12f : place == 3 ? 35f : 18f);
                    Vector3 forward = Vector3.Normalize(east * (float)Math.Cos(pitch) + out_ * (float)Math.Sin(pitch));
                    // (How many times narrower than its usual angle the view is.)
                    float lensBy = Math.Max(TestLens, 0.01f);
                    if (stormView)
                    {
                        // South of the storm, looking north at it: the wind (from the west) goes across the picture, left to right.
                        Vector3 stormEast = Vector3.Normalize(new Vector3(-stormWay.Z, 0f, stormWay.X)), stormNorth = Vector3.Cross(stormEast, stormWay);
                        float round = (TestAway > 0f ? TestAway : place == 7 ? 9000f : 13000f + (TestStormWide - 5000f) * 1.7f) / low;
                        out_ = Vector3.Normalize(stormWay * (float)Math.Cos(round) - stormNorth * (float)Math.Sin(round));
                        east = Vector3.Normalize(new Vector3(-out_.Z, 0f, out_.X));
                        north = Vector3.Cross(east, out_);
                        height = place == 7 ? 150f : baseHeight + 2500f;
                        pitch = MathHelper.ToRadians(place == 7 ? 26f : 7f);
                        if (farView)
                        {
                            // Over the south end of the row of clouds, looking north along it, at the middle of the ground the shadows fall on: from a little
                            // short of the nearest cloud to the horizon. The view is as narrow as still takes all of that in, but never so narrow that less
                            // than half as much ground to either side of the nearest cloud as it is far off is seen (unless TestLens is set).
                            out_ = stormWay;
                            east = Vector3.Normalize(new Vector3(-out_.Z, 0f, out_.X));
                            north = Vector3.Cross(east, out_);
                            // (Its height is over the made-up ground it stands above, hills and all: over the low ground it could be inside a hill.)
                            height = (TestHeight != 0f ? TestHeight : 5000f) + (float)hill(new Vector3D(out_.X, out_.Y, out_.Z));
                            double dip = Math.Acos(low / ((double)low + height)), near = 0.6 * farAt[0] / (double)low;
                            double nearDown = near < dip * 0.9 ? Math.Atan2(low + height - low * Math.Cos(near), low * Math.Sin(near)) : dip + MathHelper.ToRadians(2f);
                            double top = dip - 0.5 * (nearDown - dip), bottom = nearDown + 0.1 * (nearDown - dip);
                            pitch = (float)(-(top + bottom) * 0.5);
                            if (TestLens == 1f)
                                lensBy = (float)(0.675 / Math.Max(Math.Tan(Math.Min((bottom - top) * 0.5, 1.2)), 0.5 * tall / wide));
                        }

                        if (TestHeight != 0f && !farView)
                            height = TestHeight;
                        if (TestPitch > -900f)
                            pitch = MathHelper.ToRadians(TestPitch);
                        forward = Vector3.Normalize(north * (float)Math.Cos(pitch) + out_ * (float)Math.Sin(pitch));
                    }

                    // (A place of the tour: its own camera, the model's ground to stand on and the model's sun. See TourPlaces.cs.)
                    TourView tour = Tour.Now;
                    if (tour != null)
                    {
                        out_ = tour.Foot;
                        east = Vector3.Normalize(new Vector3(-out_.Z, 0f, out_.X));
                        north = Vector3.Cross(east, out_);
                        height = tour.Height;
                        forward = tour.Forward;
                        lensBy = tour.Lens;
                    }

                    // (Looking straight up or down there is no telling right from left by which way is up: north is used.)
                    float upness = Vector3.Dot(forward, out_);
                    Vector3 right = Vector3.Normalize(Vector3.Cross(forward, tour != null && tour.Up != Vector3.Zero ? tour.Up : place == 0 ? north : Math.Abs(upness) > 0.999999f ? north * -Math.Sign(upness) : out_));
                    Vector3 up = Vector3.Cross(right, forward);
                    // The weather for whatever is drawn from the conditions: a made-up scene round what the picture looks at (TestScene), or today's model.
                    ConditionScenes.ForPicture(stormView ? stormWay : out_, right, low, depthOfCloud);
                    if (ConditionViews.Paint((int)TestShow, Cells))
                    {
                        context.UpdateSubresource(Cells, _map, 0, WeatherMap.FineW * 4);
                        context.GenerateMips(_mapView);
                    }

                    Vector3 sun = dusk ? Vector3.Normalize(out_ * -0.04f + east * 1f + north * 0.25f) : Vector3.Normalize(out_ * 0.75f + east * 0.5f + north * 0.45f);
                    if (stormView)
                        sun = Vector3.Normalize(out_ * 0.7f - east * 0.55f - north * 0.45f);
                    if (farView)
                        sun = Vector3.Normalize(out_ * 0.5f - east * 0.8660254f);       // 30 degrees up and square to the view: in the picture each shadow lies to the left of its cloud
                    if (stormView && TestDusk > 0.5f)
                        sun = Vector3.Normalize(out_ * 0.05f - east * 0.9f - north * 0.3f);     // the sun nearly down
                    if (TestNight > 0.5f)
                        sun = Vector3.Normalize(out_ * -0.8f + east * 0.5f + north * 0.3f);     // the sun on the far side of the planet: night here
                    if (TestSunUp > -900f)
                    {
                        float sunUp = MathHelper.ToRadians(TestSunUp), aside = MathHelper.ToRadians(TestSunAside);
                        sun = Vector3.Normalize(out_ * (float)Math.Sin(sunUp) + (right * (float)Math.Sin(aside) + Vector3.Cross(out_, right) * (float)Math.Cos(aside)) * (float)Math.Cos(sunUp));
                    }

                    if (tour != null)
                        sun = tour.Sun;
                    bool sequence = TestSunset > 0.5f;
                    if (sequence && (!flicker || TestSunUp <= -900f || TestShadow < 0.5f || TestScene < 0.5f || TestStart != 0f))
                        throw new ArgumentException("Sunset sequence needs TestFlicker, TestSunUp, TestShadow, a held TestScene and TestStart=0.");

                    bool floaty = TestGain > 0f || TestScreen > 0.5f, wall = TestWall > 0f, solid = wall || terrainOn || tour != null || TestRoof > 2.5f;
                    // The block of sky the cloud's shape is kept in, if one is asked for: over the made-up storm, as tall as the weather.
                    bool shapeOn = stormView && TestShape > 0f;
                    float shapeHalf = Math.Max(TestShapeWide, 500f), shapeHigh = depthOfCloud + WeatherMap.GroundLift + use.DryLift;
                    int shapeCells = shapeOn ? MathHelper.Clamp((int)Math.Round(2f * shapeHalf / TestShape), 16, 640) : 16, shapeSheets = shapeOn ? MathHelper.Clamp((int)Math.Round(shapeHigh / TestShape), 16, 256) : 16;
                    Vector3 shapeEast = Vector3.Normalize(new Vector3(-stormWay.Z, 0f, stormWay.X)), shapeNorth = Vector3.Cross(shapeEast, stormWay);
                    float lensX = 0.9f * wide / tall * 0.75f / lensBy, lensY = 0.675f / lensBy;
                    Vector3 startRight = right, startUp = up, startForward = forward;

                    var colour = new Texture2DDescription
                    {
                        Width = wide, Height = tall, ArraySize = 1, MipLevels = 1, Format = floaty ? Format.R32G32B32A32_Float : Format.R8G8B8A8_UNorm,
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

                    using (var sunset = sequence ? new SunsetProbe(device, path, out_, right, low, shots) : null)
                    using (var picture = new Texture2D(device, colour))
                    using (var target = new RenderTargetView(device, picture))
                    using (var empty = new Texture2D(device, nothing))
                    using (var emptyView = new ShaderResourceView(device, empty))
                    using (var read = new Texture2D(device, copy))
                    using (var wallPicture = new Texture2D(device, new Texture2DDescription
                    {
                        Width = solid ? wide : 1, Height = solid ? tall : 1, ArraySize = 1, MipLevels = 1, Format = Format.R32_Float,
                        SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                    }))
                    using (var wallView = new ShaderResourceView(device, wallPicture))
                    using (GpuTime.Parts parts = TestParts > 0.5f ? new GpuTime.Parts(device) : null)
                    {
                        // (What is solid in view: nothing, or the made-up wall, or the made-up ground.)
                        ShaderResourceView solidView = solid ? wallView : emptyView;
                        var wallDepths = solid ? new float[wide * tall] : null;
                        // (Of the made-up ground, pixel by pixel: where it is, north and east of the camera over the ground, metres; how much ground the pixel
                        // covers; how far up its hill it is, 0 to 1; and how far the ground as it really stands is over the ground as drawn there, metres.)
                        float[] groundNorth = terrainOn ? new float[wide * tall] : null, groundEast = terrainOn ? new float[wide * tall] : null, groundArea = terrainOn ? new float[wide * tall] : null, groundHigh = terrainOn ? new float[wide * tall] : null, groundRaise = terrainOn ? new float[wide * tall] : null;
                        byte[] pix = floaty ? new byte[wide * tall * 4] : new byte[4];
                        Vector3 wasGone = Vector3.Zero, wasRightNow = right, wasUpNow = up, wasForwardNow = forward;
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

                        int kept = 0, round = 0;
                        _walkMs = 0.0;
                        _shadowSaid = "";
                        _tallySaid = "";
                        _shapeSaid = "";
                        _walkTimed = 0;
                        Vector3 oneWas = Vector3.Zero, oneForward = forward;
                        FlightMoment[] flight = TestFlight > 0.5f && flicker ? FlightMake((int)TestFlight, shots) : null;      // (as the game moves: CloudDraw.Flight.cs)
                        Vector3 flightAhead = Vector3.Normalize(startForward - out_ * Vector3.Dot(startForward, out_) + startUp * 1e-5f);
                        if (flight != null && TestFlightSeen > 0.5f)
                            SeenBegin(path, wide, tall, shots);
                        float[] tips = flicker ? TipMake(shots) : null;
                        System.Text.StringBuilder grid = flicker && TestFlashGrid > 0.5f ? new System.Text.StringBuilder() : null;
                        Vector3 stoodAt = new Vector3(float.NaN), stoodTo = new Vector3(float.NaN);
                        using (MoonCheck.GameMaps gameMaps = TestGameMaps > 0.5f && flicker && terrainOn
                            ? new MoonCheck.GameMaps(device, new Vector3D(out_.X, out_.Y, out_.Z) * ((double)low + height), low, hill, (int)TestGameMapsNear, (int)TestGameMapsLate, BeamsMake(sun, right)) : null)
                        for (int shot = 0; shot < shots; shot++)
                        {
                        TestPerfNow(shot);
                        // Where the camera has got to by this measured frame, and which way it has turned (it stands still while the picture is first built up).
                        Vector3 gone = startForward * (TestMove * (shot + TestStart)) + startRight * (TestSide * (shot + TestStart));
                        float turned = MathHelper.ToRadians(TestPan) * (TestPanEvery > 1.5f ? (float)Math.Floor((shot + TestStart) / TestPanEvery) : shot + TestStart);
                        if (flight != null)
                        {
                            gone = startRight * (float)flight[shot].Right + out_ * (float)flight[shot].Up + flightAhead * (float)flight[shot].Ahead;
                            turned = -MathHelper.ToRadians((float)flight[shot].Turned);
                        }
                        forward = TurnedAbout(startForward, out_, turned);
                        right = TurnedAbout(startRight, out_, turned);
                        up = TurnedAbout(startUp, out_, turned);
                        if (tips != null)
                        {
                            forward = TurnedAbout(forward, right, tips[shot]);
                            up = TurnedAbout(up, right, tips[shot]);
                        }
                        double seconds = flight != null && shot > 0 ? flight[shot].Passed : 1.0 / 60.0;
                        float weatherRate = Math.Max(TestClockRate, 0f);
                        if (sunset != null)
                        {
                            weatherRate = sunset.Step(shot, seconds, ref sun);
                            if (TestExcursion > 0f)
                                sunset.Move(height, ref gone, ref forward, ref right, ref up);
                        }
                        float stirredNow = shot == 0 || ((sunset == null || TestExcursion <= 0f) && flight == null && TestMove == 0f && TestSide == 0f && TestPan == 0f) ? 0f : MathHelper.Clamp((1f - Vector3.Dot(forward, wasForwardNow)) * 4000f + (wasGone - gone).Length() / 15f, 0f, 1f);
                        if (wall)
                        {
                            // The wall, as the game would hand it over: for each pixel, one over how far in front of the camera it is (0: nothing).
                            Vector3 lean = TurnedAbout(startForward, startRight, -MathHelper.ToRadians(TestWallTilt));
                            Vector3 foot = startForward * TestWall - gone;      // a place on it, from the camera
                            for (int y = 0; y < tall; y++)
                            {
                                for (int x = 0; x < wide; x++)
                                {
                                    Vector3 line = right * (((x + 0.5f) / wide * 2f - 1f) * lensX) + up * ((1f - (y + 0.5f) / tall * 2f) * lensY) + forward;
                                    float along = Vector3.Dot(line, lean), ahead = Math.Abs(along) > 1e-6f ? Vector3.Dot(foot, lean) / along : -1f;
                                    bool there = ahead > 0.05f && (TestWallEdge == 0f || Vector3.Dot(line * ahead + gone, startRight) < TestWallEdge);
                                    if (there && TestWallBars > 0f)
                                    {
                                        Vector3 on = line * ahead + gone;
                                        float across = Vector3.Dot(on, startRight) / TestWallBars, high = Vector3.Dot(on, startUp) / TestWallBars;
                                        there = across - (float)Math.Floor(across) < 0.1f || high - (float)Math.Floor(high) < 0.1f;
                                    }
                                    wallDepths[x + y * wide] = there ? 1f / ahead : 0f;
                                }
                            }

                            context.UpdateSubresource(wallDepths, wallPicture, 0, wide * 4);
                        }

                        // The planet's middle from the camera, worked out in doubles and only then made a float, as the game does
                        // it (Basics): on a planet of a thousand kilometres a float keeps a place to about six centimetres, and
                        // the two parts taken away from each other as floats would each have lost that much already.
                        var middleExact = new Vector3D(out_.X, out_.Y, out_.Z) * -((double)low + (double)height) - new Vector3D(gone.X, gone.Y, gone.Z);
                        var middle = new Vector3((float)middleExact.X, (float)middleExact.Y, (float)middleExact.Z);
                        if (terrainOn && (stoodAt != gone || stoodTo != forward || TestBench > 0.5f || wall || TestRoof > 2.5f))
                        {
                            stoodAt = gone;
                            stoodTo = forward;
                            // The made-up ground, as the game would hand it over: for each pixel, one over how far in front of the camera it is (0: sky).
                            if (!wall)
                                Array.Clear(wallDepths, 0, wallDepths.Length);
                            StandInGround(wide, tall, -middleExact, right, up, forward, lensX, lensY, low, hill, hillSpan, Math.PI * hillSpan / Math.Max(TestHillWide, 100f), TestFlatten > 0.5f, TestAverage,
                                new Vector3D(out_.X, out_.Y, out_.Z), new Vector3D(north.X, north.Y, north.Z), new Vector3D(east.X, east.Y, east.Z), wallDepths, groundNorth, groundEast, groundArea, groundHigh, groundRaise);
                            if (TestBench > 0.5f)
                                BenchShip(wallDepths, wide, tall, lensX, lensY, right, up, forward, out_);
                            context.UpdateSubresource(wallDepths, wallPicture, 0, wide * 4);
                        }

                        if (tour != null && shot == 0)
                        {
                            tour.Ground(wallDepths, wide, tall, lensX, lensY, low);
                            context.UpdateSubresource(wallDepths, wallPicture, 0, wide * 4);
                        }

                        if (TestRoof > 2.5f)
                        {
                            if (!wall && !terrainOn && tour == null)
                                Array.Clear(wallDepths, 0, wallDepths.Length);
                            TestRoofSeen(wallDepths, wide, tall, lensX, lensY, right, up, forward, gone, east, out_, north);
                            context.UpdateSubresource(wallDepths, wallPicture, 0, wide * 4);
                        }

                        for (int upTo = shot == 0 ? rounds : round + 1; round < upTo; round++)
                        {
                            // What a picture has in place of some of the settings (see Instead): its own steps, drawn finer if asked, its own cloud
                            // unless it is drawn as the settings say, and nothing of what only the game's lighting and the surfaces round the camera use.
                            float finer = Math.Max(TestFine, 1f);
                            var instead = new Instead
                            {
                                Steps = (TestSteps > 0f ? TestSteps : settingsTrue ? use.SkySteps : fine ? 96f : 48f) * finer,
                                StepNear = use.StepNear / finer,
                                StepGrows = StepGrows(use) / finer,
                                Show = TestShow, SkyLight = 0f, SkyLightKeeps = 0f, SkyMirror = 1f, SkyMirrorSharp = 1f, AirStepsFar = 0f, StreakBend = 0f,
                                DriftWhite = 0f, DriftBright = 0f, SnowLit = 0f, RainSoften = 0f,
                            };

                            var frame = new Frame
                            {
                                Middle = middle,
                                LowRadius = low,
                                BallRadius = ballRadius,
                                Out = -middleExact,
                                Sun = sun,
                                Drift = TestDrift + TestDriftStep * shot,
                                DriftStep = shot > 0 ? TestDriftStep : 0f,      // (how far the drifting went on this frame: the keeping looks for the cloud where it was)
                                Lens = new Vector4(lensX, lensY, 0f, 1f),
                                Right = right,
                                Up = up,
                                Back = -forward,
                                SunGives = new Vector3(0.8f, 0.8f, 0.8f) * Planets.Now.Sky.Air.SunAt(1f),       // no game here to say: a picture with no exposure step, so white is kept under 1
                                LiftSpan = liftSpan,
                                AverageUp = averageUp,
                                Falls = TestRain > 0f ? new Vector4(MathHelper.Lerp(0.35f, 2.2f, MathHelper.Clamp(TestSnow, 0f, 1f)), 0f, 0f, TestRain) : Vector4.Zero,
                                Falls2 = new Vector4(3.7f, 1f, 0.3f * use.RainStreakLength, 1f),
                                FallsSide = east,
                                FallsNorth = north,
                                FallsUp = new Vector4(out_, 1f),
                                FallsAt = new Vector4(13.3f, 7.1f, 4.9f, use.RainStreakFar),
                                RainWay = new Vector4(Vector3.Normalize(-out_ + east * 0.35f), 1f),
                                TrustSnow = MathHelper.Clamp(TestSnow, 0f, 1f),
                                SnowBlows = true,       // (the made-up frame has never been dust, whatever the material in use is: its pictures do not go by that)
                                RoomsLit = TestRoof > 0.5f ? 1f : 0f,
                                OverGround = 2f,
                                WindSteady = 12f,
                                FrameNumber = round,
                                Kept = round > 0,
                                KeepShare = 1f / Math.Min(round + 1, rounds),
                                Shift = new Vector4((Spread(round % 16 + 1, 2) - 0.5f) / smallWide, (Spread(round % 16 + 1, 3) - 0.5f) / smallTall, 1f / smallWide, 1f / smallTall),
                                WasRight = wasRightNow,
                                WasUp = wasUpNow,
                                WasBack = -wasForwardNow,
                                WasAt = wasGone - gone,
                                Stirred = stirredNow,
                                CloudShown = true,      // (the air and the rain are put together in the keeping, as in the game, and read from there)
                                Mapped = gameMaps != null,
                            };
                            gameMaps?.Step(-middleExact, right, up, forward, lensX, lensY, sun, wallDepths, wide, tall);
                            if (TestBlown > 0f)
                            {
                                frame.NearAt = new Vector4(0f, 0f, 0f, 400f);
                                frame.NearEast = new Vector4(east, low);
                                frame.NearNorth = north;
                                frame.WindSteady = TestBlown;
                                instead.DriftWhite = instead.DriftBright = null;
                            }

                            if (TestSmallGusts >= 0f)
                            {
                                Gusts.Put(new Vector3D(700.0, 0.0, 300.0), TestSplashStrength);
                                Gusts.PutSmall(Vector3D.Zero, east * 8f, out_, 0.0, TestSmallGusts);
                                frame.Gusty = new Vector4(700f, 0f, 300f, TestSplashStrength);
                                frame.HerePos = Vector4.Zero;
                            }
                            if (TestDropsTrue > 0.5f)
                                TestFalls(use, ref frame, instead);
                            Constants data = Pack(use, ref frame, instead);
                            data.SnowLook.Y = MathHelper.Clamp(TestSnowDiffuse, 0f, 1f);
                            TestLamps(ref data);
                            TestFlashNow(shot, ref data);
                            // For trying the rain's shadow without the game: a made-up grid of 2.5 m cells round the camera with a roof over one half of it.
                            data.RoomA0 = new Vector4(east / 2.5f, 8f);
                            data.RoomA1 = new Vector4(out_ / 2.5f, 4f);
                            data.RoomA2 = new Vector4(north / 2.5f, 8f);
                            data.BoxA = new Vector4(16f, 16f, 16f, 0f);
                            TestKeeps(device, context, east, out_, north, TestRain > 0f ? frame.Falls.X : 0.35f, forward);
                            // And what only the checks set: how the walk is counted, and the block of sky the cloud's shape is kept in.
                            data.TestWalk = new Vector4(TestFloor, TestStepBy, TestCeil, TestCount > 0.5f ? 1f : 0f);
                            data.ShapeMid = shapeOn ? new Vector4(stormWay, shapeHalf) : Vector4.Zero;
                            data.ShapeEast = new Vector4(shapeEast, shapeHigh);
                            data.ShapeNorth = new Vector4(shapeNorth, TestShapeUse);
                            data.ShapeFill = new Vector4(1f / shapeCells, 1f / shapeCells, 1f / shapeSheets, 0f);
                            if (TestNoExact < 0.5f)
                            {
                                int turn = PixelOrder[block][round % (block * block)];
                                data.Shift = new Vector4(((turn % block + 0.5f) / block - 0.5f) / smallWide, ((turn / block + 0.5f) / block - 0.5f) / smallTall, 1f / smallWide, 1f / smallTall);
                                data.Real = new Vector4(block, turn % block, turn / block, 0f);
                                if (flicker || settingsTrue)
                                {
                                    data.TuneD.W = 1f / trueFrames;
                                    data.Real.W = 1f / trueFrames;
                                }
                            }

                            if (TestDump > 0.5f)
                            {
                                // (Only the constants were asked for: see TestDump.)
                                Dump(path + ".constants", ref data, DumpMore(low));
                                Release();
                                return "dumped: " + path + ".constants";
                            }

                            parts?.Begin();
                            context.UpdateSubresource(ref data, _constants);
                            // (The weather's clock goes on from one measured frame to the next if it is asked to: TestClockRate. While it does, and while the camera moves, the maps are drawn turn by turn, as in the game.)
                            if (sunset != null)
                                Conditions.HoldClock(sunset.Clock, weatherRate);
                            else if (weatherRate > 0f)
                                Conditions.HoldClock(TestSceneClock + weatherRate * (flight != null ? flight[shot].Time : (shot + TestStart) / 60.0), weatherRate);
                            if (TestBall > 0f)
                            {
                                double ballUp = TestBallUp * Math.PI / 180.0, ballSide = TestBallSide * Math.PI / 180.0;
                                Vector3 ballAt = (east * (float)Math.Cos(ballSide) + north * (float)Math.Sin(ballSide)) * (float)Math.Cos(ballUp) + out_ * (float)Math.Sin(ballUp);
                                _testBall = new Vector4(ballAt, 1f);
                            }

                            LightRun(device, context, ref data, true);
                            CloudsRun(device, context, ref data, shot == 0 || !flicker, true);
                            if (TestRainAgree > 0.5f)
                            {
                                // (The maps are all that this one is for: see FallsCheck.Card.cs.)
                                string asked = FallsRun(device, context, out_, low);
                                Release();
                                return asked;
                            }
                            parts?.Mark("the cloud's maps");
                            // (The light volume, all of it at once on the first go: there are no frames here to spread it over.)
                            VolumeRun(device, context, ref data, new Vector3D(data.Planet.X, data.Planet.Y, data.Planet.Z), Vector3D.Zero, ballRadius, round == 0, sunset);
                            parts?.Mark("the light volume");
                            LightUnder(device, context);
                            parts?.Mark("what light the cloud lets down");
                            AirRun(device, context, ref data, gameMaps?.View, gameMaps?.Settings, wide, tall);
                            parts?.Mark("the air grid");
                            ShapeRun(device, context, ref data, round == 0 || TestDriftStep != 0f);
                            _testData = data;

                            int into = 1 - kept;
                            context.OutputMerger.SetBlendState(null);
                            context.PixelShader.SetConstantBuffer(4, gameMaps?.Settings);
                            context.PixelShader.SetShaderResource(8, gameMaps?.View);
                            if (_rainShader != null)
                            {
                                context.OutputMerger.SetRenderTargets((DepthStencilView)null, _rainNowTarget, _rainFarTarget);
                                context.Rasterizer.SetViewport(0, 0, smallWide, smallTall);
                                bool dusty = data.Dusty.X > 0f && _rainDustShader != null;     // (the dust in the air with it, as in the game's own frame)
                                context.PixelShader.Set(dusty ? _rainDustShader : _rainShader);
                                if (dusty)
                                    ConditionsCard.Bind(context.PixelShader);
                                context.PixelShader.SetShaderResource(0, _mapView);
                                context.PixelShader.SetShaderResource(9, _liftView);
                                context.PixelShader.SetShaderResource(26, _keptView);
                                context.PixelShader.SetShaderResource(27, _nearView);
                                context.PixelShader.SetShaderResource(1, solidView);
                                context.PixelShader.SetShaderResource(2, _puffView);
                                context.PixelShader.SetShaderResource(10, _blueView);
                                context.Draw(3, 0);
                                context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                            }

                            parts?.Mark("the rain");
                            context.OutputMerger.SetRenderTargets((DepthStencilView)null, _nowTarget, _farTarget, _airTarget, _behindTarget, _upToTarget, _flashTarget);
                            context.Rasterizer.SetViewport(0, 0, smallWide, smallTall);
                            context.PixelShader.Set(_walk);
                            context.PixelShader.SetShaderResource(23, _rainNowView);
                            context.PixelShader.SetShaderResource(24, _rainFarView);
                            // PSWalk uses last frame's cloud and rain to split the air, as in the live pass.
                            context.PixelShader.SetShaderResource(5, KeptView[kept]);
                            context.PixelShader.SetShaderResource(16, KeptFarView[kept]);
                            context.PixelShader.SetShaderResource(25, KeptRainView[kept]);
                            context.PixelShader.SetShaderResource(0, _mapView);
                    context.PixelShader.SetShaderResource(9, _liftView);
                    context.PixelShader.SetShaderResource(26, _keptView);
                    context.PixelShader.SetShaderResource(27, _nearView);
                            context.PixelShader.SetShaderResource(1, solidView);
                            context.PixelShader.SetShaderResource(2, _puffView);
                    context.PixelShader.SetShaderResource(10, _blueView);
                            if (TestTime > 0.5f)
                            {
                                // The card is waited for before and after, so the time is the walk's alone.
                                using (var done = new Query(device, new QueryDescription { Type = QueryType.Event }))
                                {
                                    context.End(done);
                                    while (!context.GetData(done, out int before) || before == 0) { device.DeviceRemovedReason.CheckError(); }
                                    long began = System.Diagnostics.Stopwatch.GetTimestamp();
                                    int times = Math.Max((int)TestTime, 1);
                                    for (int again = 0; again < times; again++)
                                        context.Draw(3, 0);
                                    context.End(done);
                                    while (!context.GetData(done, out int after) || after == 0) { device.DeviceRemovedReason.CheckError(); }
                                    double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency / times;
                                    _walkLeast = round <= 2 ? ms : Math.Min(_walkLeast, ms);
                                    if (round >= 2)
                                    {
                                        _walkMs += ms;
                                        _walkTimed++;
                                    }
                                }
                            }
                            else
                                context.Draw(3, 0);
                            parts?.Mark("the walk");

                            if (TestCount > 0.5f)
                            {
                                // What the walk handed back in place of its picture: its work, line of sight by line of sight. Added up.
                                var tallyDesc = new Texture2DDescription
                                {
                                    Width = smallWide, Height = smallTall, ArraySize = 1, MipLevels = 1, Format = Format.R16G16B16A16_Float,
                                    SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, BindFlags = BindFlags.None, CpuAccessFlags = CpuAccessFlags.Read,
                                };
                                using (var tallyCopy = new Texture2D(device, tallyDesc))
                                {
                                    context.CopyResource(_now, tallyCopy);
                                    DataBox tallyBox = context.MapSubresource(tallyCopy, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                                    double looks = 0.0, full = 0.0, lit = 0.0, turns = 0.0, most = 0.0;
                                    for (int y = 0; y < smallTall; y++)
                                    {
                                        ushort* row = (ushort*)((byte*)tallyBox.DataPointer + y * tallyBox.RowPitch);
                                        for (int x = 0; x < smallWide; x++)
                                        {
                                            looks += FromHalf(row[x * 4]);
                                            full += FromHalf(row[x * 4 + 1]);
                                            lit += FromHalf(row[x * 4 + 2]);
                                            float w = FromHalf(row[x * 4 + 3]);
                                            turns += w;
                                            most = Math.Max(most, w);
                                        }
                                    }

                                    context.UnmapSubresource(tallyCopy, 0);
                                    double lines = (double)smallWide * smallTall;
                                    _tallySaid = string.Format(System.Globalization.CultureInfo.InvariantCulture, "\n  the walk's work, a line of sight on average: {0:0.0} looks for cloud, {1:0.0} places worked out in full, {2:0.00} lightings, {3:0.0} turns of the loop (most on one line {4:0})", looks / lines, full / lines, lit / lines, turns / lines, most);
                                }
                            }

                            // (All of the keeping, as the game has it: the cloud, the cloud in front of what is solid, the
                            // air and the rain. It used to keep the cloud alone here, and the rest was laid over the world
                            // from the small pictures: which is not how the game does it any more, and showed nothing of
                            // how the air is put together.)
                            context.OutputMerger.SetRenderTargets((DepthStencilView)null, KeptTarget[into], KeptFarTarget[into], KeptUpTarget[into], KeptAirTarget[into], KeptBehindTarget[into], KeptRainTarget[into]);
                            context.Rasterizer.SetViewport(0, 0, wide, tall);
                            context.PixelShader.Set(_keep);
                            context.PixelShader.SetShaderResource(0, _mapView);
                            context.PixelShader.SetShaderResource(9, _liftView);
                            context.PixelShader.SetShaderResource(1, solidView);
                            context.PixelShader.SetShaderResource(3, _nowView);
                            context.PixelShader.SetShaderResource(4, _farView);
                            context.PixelShader.SetShaderResource(5, KeptView[kept]);
                            context.PixelShader.SetShaderResource(6, _airView);
                            context.PixelShader.SetShaderResource(11, _behindView);
                            context.PixelShader.SetShaderResource(16, KeptFarView[kept]);
                            context.PixelShader.SetShaderResource(17, _upToView);
                            context.PixelShader.SetShaderResource(18, KeptUpView[kept]);
                            context.PixelShader.SetShaderResource(19, KeptAirView[kept]);
                            context.PixelShader.SetShaderResource(20, KeptBehindView[kept]);
                            context.PixelShader.SetShaderResource(23, _rainNowView);
                            context.PixelShader.SetShaderResource(24, _rainFarView);
                            context.PixelShader.SetShaderResource(25, KeptRainView[kept]);
                            context.Draw(3, 0);
                            parts?.Mark("the keeping");
                            if (!flicker)
                                parts?.End(round >= 2);
                            else if (round + 1 < upTo)
                                parts?.End(false);  // Only the last warm-up round continues through the final draw.
                            foreach (int slot in new[] { 3, 4, 5, 6, 11, 16, 17, 18, 19, 20, 23, 24, 25 })
                                context.PixelShader.SetShaderResource(slot, null);
                            context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                            context.PixelShader.SetConstantBuffer(4, null);
                            context.PixelShader.SetShaderResource(8, null);
                            kept = into;
                            wasGone = gone;
                            wasRightNow = right;
                            wasUpNow = up;
                            wasForwardNow = forward;
                            stirredNow = 0f;
                        }

                        if (_testData.Span.W > 0.5f && _testData.Real.X > 1.5f)
                        {
                            BlocksRun(context, KeptView[kept], KeptFarView[kept], KeptUpView[kept], smallWide, smallTall);
                            context.Rasterizer.SetViewport(0, 0, wide, tall);
                        }
                        if (flicker)
                            parts?.Mark("the cloud in blocks");
                        // The shadow of the cloud on the made-up ground, as the game lays it on its own (Shadow), with the long way of working it out to measure it by.
                        float[] shadeLaid = null;
                        if (terrainOn && TestShadow > 0.5f)
                            shadeLaid = StandInShadow(device, context, solidView, wide, tall, shot == shots - 1 && TestBench < 0.5f ? path : null, farView ? farAt : null, wallDepths, groundNorth, groundEast, groundArea, groundRaise);

                        // The new drawing of the cloud (cloudDrawNew; CloudDraw.cs): near rays of this frame and the planet's map, as in the game.
                        bool drawnNew = false;
                        if (CloudDraw.On)
                        {
                            Vector3 sunNow = new Vector3(_testData.Sun.X, _testData.Sun.Y, _testData.Sun.Z);
                            var drawing = new DrawFrame
                            {
                                Device = device, Context = context, Width = wide, Height = tall, CameraFromMiddle = -middleExact,
                                Ahead = forward, Right = right, Upward = up, Sun = sunNow, TanX = lensX, TanY = lensY,
                                Low = _testData.Planet.W, Depth = Math.Max(CloudMaps.SlabHigh - CloudMaps.SlabLow, 1000f), Seconds = seconds, Rate = weatherRate,
                                Velocity = (Vector3D)(gone - oneWas) * 60.0, Wind = (Vector3D)right * TestDrawWind, Jumped = shot == 0,
                                Depth3D = solidView, Maps = gameMaps?.View, MapSettings = gameMaps?.Settings, Moved = oneWas - gone, WasBack = -oneForward,
                            };
                            if (flight != null || sunset != null)
                            {
                                CloudDraw.Moves(ref drawing, (Vector3D)(oneWas - gone), seconds, weatherRate);       // (the same sum as in the game)
                                drawing.Jumped |= shot == 0;
                            }

                            // (TestDrawWarm: frames before the first, standing, for the map to fill its store.)
                            for (int warm = shot == 0 ? (int)TestDrawWarm : 0; warm > 0; warm--)
                            {
                                CloudDraw.Frame(ref drawing, ref _testData);
                                drawing.Jumped = false;
                                drawing.Velocity = Vector3D.Zero;
                                drawing.Moved = Vector3.Zero;
                                drawing.WasBack = -forward;
                            }

                            // (TestTime: the new drawing's own passes, the lay over the world left out, timed on the card over so many frames after
                            // the picture's own, each with nothing waited for inside it. The map goes on taking photographs meanwhile, as in the game.)
                            if (TestTime > 0.5f && shot == shots - 1)
                            {
                                int times = Math.Max((int)TestTime, 1);
                                // (The camera stands still while it is timed, so nothing has moved: else the near rays' pattern of a frame ago would be carried a frame's way off in each.)
                                Vector3 went = drawing.Moved, wasBack = drawing.WasBack;
                                drawing.Moved = Vector3.Zero;
                                drawing.WasBack = -forward;
                                CloudDraw.Timing = true;
                                try
                                {
                                    using (var done = new Query(device, new QueryDescription { Type = QueryType.Event }))
                                    {
                                        if (TestPerfTurns > 0.5f)
                                            TestPerfTimed(device, context, done, times, ref drawing);
                                        for (int lap = 0; lap < 2; lap++)
                                        {
                                            context.End(done);
                                            while (!context.GetData(done, out int before) || before == 0) { device.DeviceRemovedReason.CheckError(); }
                                            long began = System.Diagnostics.Stopwatch.GetTimestamp();
                                            for (int again = 0; again < times; again++)
                                                CloudDraw.Frame(ref drawing, ref _testData);
                                            context.End(done);
                                            while (!context.GetData(done, out int after) || after == 0) { device.DeviceRemovedReason.CheckError(); }
                                            _drawNewMs = (System.Diagnostics.Stopwatch.GetTimestamp() - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency / times;
                                        }
                                    }
                                }
                                finally { CloudDraw.Timing = false; }
                                drawing.Moved = went;
                                drawing.WasBack = wasBack;
                            }
                            // (TestDrawWaits 0: as in the game, what the card found is read some frames later and nothing is waited for, so the parts' times are right.)
                            CloudDraw.Timing = TestDrawWaits < 0.5f;
                            if (flicker)
                                parts?.Mark("(between)");
                            CloudDraw.Marks = flicker && parts != null ? parts.Mark : (Action<string>)null;
                            drawnNew = CloudDraw.Frame(ref drawing, ref _testData);
                            CloudDraw.Marks = null;
                            if (shot == 0)
                                _flickerLines.Clear();      // (each picture says its own)
                            if (flicker && TestFlickerSays > 0.5f)
                                _flickerLines.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "\n  shot {0}: saw near {1:0} map {2:0} began inside {4:0} lots {5:0} bad {6:0} ride {7:0.0} corner {8:0.0} {9:0.0} air sheets {10}; {3}", shot, TestSawNear, TestSawMap, CloudDraw.Said, TestSawInside, TestSawBatches, TestSawBad, _nearRays?.Distance ?? 0f, _nearRays?.GridX ?? 0f, _nearRays?.GridY ?? 0f, AirDone);
                            CloudDraw.Timing = false;
                            if (flicker)
                                parts?.Mark("the map laid");
                            context.UpdateSubresource(ref _testData, _constants);
                            context.Rasterizer.SetViewport(0, 0, wide, tall);
                            oneWas = gone;
                            oneForward = forward;
                        }

                        // (For the checks: the cloud from this frame's rays alone, nothing kept. CloudDrawNear.cs.)
                        bool one = !drawnNew && NearReady(device, wide, tall);
                        if (one)
                        {
                            _nearRays.Waits = true;
                            NearRun(context, ref _testData, solidView, null, null, oneWas - gone, -oneForward, null);
                            context.Rasterizer.SetViewport(0, 0, wide, tall);
                            oneWas = gone;
                            oneForward = forward;
                        }

                        // Something to see the cloud against: black space from orbit, a blue sky otherwise.
                        var behindAll = TestRaw > 0.5f || TestScreen > 0.5f ? new SharpDX.Mathematics.Interop.RawColor4(0f, 0f, 0f, 1f) : TestNight > 0.5f ? new SharpDX.Mathematics.Interop.RawColor4(0.5f, 0.1f, 0.5f, 1f) : (place == 0 || WeatherState.OwnAir) ? new SharpDX.Mathematics.Interop.RawColor4(0.02f, 0.03f, 0.05f, 1f) : new SharpDX.Mathematics.Interop.RawColor4(0.16f, 0.32f, 0.62f, 1f);
                        context.OutputMerger.SetRenderTargets(target);
                        context.ClearRenderTargetView(target, behindAll);
                        if (tour != null && floaty)
                            context.UpdateSubresource(tour.PaintLight(wide, tall, 0.8f), picture, 0, wide * 16);
                        else if (tour != null)
                            context.UpdateSubresource(tour.Paint(wide, tall, new Vector3(0.02f, 0.03f, 0.05f)), picture, 0, wide * 4);
                        if (TestGain > 0f && TestRoof > 2.5f && !terrainOn && tour == null)
                            context.UpdateSubresource(TestRoofPaint(behindAll.R, behindAll.G, behindAll.B), picture, 0, wide * 16);
                        if (terrainOn && TestBench > 0.5f && floaty)
                        {
                            float[] sheets = BenchLight(device, context, middle, low, Resolved.Now.AirDepth);
                            context.UpdateSubresource(BenchPaint(sheets, wallDepths, shadeLaid, wide, tall, lensX, lensY, right, up, forward, middle, low, Resolved.Now.AirDepth, sun), picture, 0, wide * 16);
                            context.Rasterizer.SetViewport(0, 0, wide, tall);
                            context.OutputMerger.SetRenderTargets(target);
                        }
                        else if (terrainOn)
                        {
                            // And the made-up ground: plain, a little lighter up its hills, lit by the sun where the laid shadow lets it be. (Written
                            // straight into the picture, sky and all: there is no pass that draws ground.)
                            var back = new[] { behindAll.R, behindAll.G, behindAll.B };
                            var plain = new[] { 0.50f, 0.46f, 0.38f };
                            float[] asLight = floaty ? new float[wide * tall * 4] : null;
                            byte[] asBytes = floaty ? null : new byte[wide * tall * 4];
                            for (int n = 0; n < wide * tall; n++)
                            {
                                bool ground = wallDepths[n] > 0f && groundArea[n] > 0f;
                                float lit = ground ? (0.8f + 0.25f * groundHigh[n]) * (0.3f + 0.7f * (shadeLaid != null ? shadeLaid[n] : 1f)) : 0f;
                                Vector3 sunlit = Vector3.One;
                                if (TestRaw > 0.5f && ground)
                                {
                                    Vector3 from = (right * (((n % wide + 0.5f) / wide * 2f - 1f) * lensX) + up * ((1f - (n / wide + 0.5f) / tall * 2f) * lensY) + forward) / wallDepths[n] - middle;
                                    sunlit = (SunTintAt(from, low, sun) * Math.Max(Vector3.Dot(Vector3.Normalize(from), sun), 0f) + new Vector3(0.02f)) * Planets.Now.Sky.Air.SunAt(1f) * 0.8f / Math.Max(lit, 1e-4f);
                                }

                                for (int c = 0; c < 4; c++)
                                {
                                    float value = c == 3 ? 1f : ground ? plain[c] * lit * (c == 0 ? sunlit.X : c == 1 ? sunlit.Y : sunlit.Z) : back[c];
                                    if (floaty)
                                        asLight[n * 4 + c] = value;
                                    else
                                        asBytes[n * 4 + c] = (byte)(MathHelper.Clamp(value, 0f, 1f) * 255f + 0.5f);
                                }
                            }

                            if (floaty)
                                context.UpdateSubresource(asLight, picture, 0, wide * 16);
                            else
                                context.UpdateSubresource(asBytes, picture, 0, wide * 4);
                        }

                        context.OutputMerger.SetBlendState(_blend);
                        context.PixelShader.Set(_draw);
                        context.PixelShader.SetShaderResource(5, KeptView[kept]);
                        context.PixelShader.SetShaderResource(16, KeptFarView[kept]);
                        context.PixelShader.SetShaderResource(18, KeptUpView[kept]);
                        context.PixelShader.SetShaderResource(19, KeptAirView[kept]);
                        context.PixelShader.SetShaderResource(20, KeptBehindView[kept]);
                        context.PixelShader.SetShaderResource(25, KeptRainView[kept]);
                        context.PixelShader.SetShaderResource(17, _upToView);
                        context.PixelShader.SetShaderResource(6, _airView);
                        context.PixelShader.SetShaderResource(21, _flashView);
                        context.PixelShader.SetShaderResource(23, _rainNowView);
                        context.PixelShader.SetShaderResource(24, _rainFarView);
                context.PixelShader.SetShaderResource(11, _behindView);
                        context.PixelShader.SetShaderResource(4, _farView);
                        context.PixelShader.SetShaderResource(1, solidView);
                        TestBehind(device, context, picture, target);
                        if (flicker)
                            parts?.Mark("(between)");
                        if (one)
                        {
                            context.PixelShader.Set(_nearRays.Draw);
                            _nearRays.Show(context, true);
                        }
                        else if (drawnNew)
                        {
                            context.PixelShader.Set(_nearRays.Draw);
                            CloudDraw.Lay(context, true);
                        }

                        context.Draw(3, 0);
                        if (flicker)
                        {
                            parts?.Mark("laid over the world");
                            parts?.End(shot > 0);
                        }

                        if (one)
                        {
                            _nearRays.Show(context, false);
                            context.UpdateSubresource(ref _testData, _constants);
                        }
                        else if (drawnNew)
                        {
                            CloudDraw.Lay(context, false);
                            context.UpdateSubresource(ref _testData, _constants);
                        }

                        TestDropsRun(device, context, use, picture, target, solidView, kept, new Vector2(lensX, lensY), new[] { east, north, out_ }, shot);
                        BordersOver(device, context, target, solidView, _testData.SunGives);
                        context.PixelShader.SetShaderResource(4, null);
                        context.PixelShader.SetShaderResource(5, null);
                        context.PixelShader.SetShaderResource(6, null);
                        context.PixelShader.SetShaderResource(21, null);
                        context.PixelShader.SetShaderResource(23, null);
                        context.PixelShader.SetShaderResource(24, null);
                context.PixelShader.SetShaderResource(11, null);

                        // For trying the light of the sky without the game: the two small passes, and what comes out of them in figures.
                        if (TestProbe > 0.5f)
                        {
                            Target(device, 128, 64, Format.R32G32B32A32_Float, out Texture2D probeTex, out RenderTargetView probeTarget, out ShaderResourceView probeView);
                            Target(device, 8, 4, Format.R32G32B32A32_Float, out Texture2D lightTex, out RenderTargetView lightTarget, out ShaderResourceView lightView);
                            Constants around = _testData;
                            around.TuneC = new Vector4(_testData.TuneC.X, _testData.TuneC.Y, _testData.TuneC.Z, 0f);
                            around.Falls3 = new Vector4(_testData.Falls3.X, _testData.Falls3.Y, 1f, 0.15f);
                            around.FarOff.Z = 0f;       // (as in the game: see DrawHeld)
                            context.UpdateSubresource(ref around, _constants);
                            context.OutputMerger.SetBlendState(null);
                            context.PixelShader.SetShaderResource(0, _mapView);
                            context.PixelShader.SetShaderResource(9, _liftView);
                            context.PixelShader.SetShaderResource(26, _keptView);
                            context.PixelShader.SetShaderResource(27, _nearView);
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
                        fixed (byte* pixels = pix)
                        {
                        if (TestHash > 0.5f)
                            _flickerLines.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "\n  light {0} {1:x16}", shot, Hashed((byte*)box.DataPointer, box.RowPitch, wide * (floaty ? 16 : 4), tall));
                        if (TestHash > 1.5f)
                            HashAll(device, shot, _flickerLines);
                        if (floaty && TestRaw > 0.5f && shot == shots - 1)
                            RawLight(path, (byte*)box.DataPointer, box.RowPitch, wide, tall, wallDepths);
                        if (grid != null)
                        {
                            grid.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "{0}\t{1:0.###}\t{2}", shot, TestPitch + (tips != null ? MathHelper.ToDegrees(tips[shot]) : 0f), gameMaps != null ? gameMaps.Said : "-");
                            for (int gy = 0; gy < 9; gy++)
                                for (int gx = 0; gx < 16; gx++)
                                {
                                    double sum = 0.0;
                                    int x0 = wide * gx / 16, x1 = wide * (gx + 1) / 16, y0 = tall * gy / 9, y1 = tall * (gy + 1) / 9;
                                    for (int y = y0; y < y1; y++)
                                    {
                                        byte* line = (byte*)box.DataPointer + y * box.RowPitch;
                                        for (int x = x0; x < x1; x++)
                                            sum += floaty ? ((float*)line)[x * 4] * 0.3 + ((float*)line)[x * 4 + 1] * 0.6 + ((float*)line)[x * 4 + 2] * 0.1 : (line[x * 4] * 0.3 + line[x * 4 + 1] * 0.6 + line[x * 4 + 2] * 0.1) / 255.0;
                                    }
                                    grid.Append('\t').Append((sum / ((x1 - x0) * (y1 - y0))).ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture));
                                }
                            grid.Append('\n');
                            if (shot == shots - 1)
                                System.IO.File.WriteAllText(System.IO.Path.ChangeExtension(path, ".grid"), grid.ToString());
                        }

                        if (TestScreen > 0.5f)
                            flickerSaid += string.Format(System.Globalization.CultureInfo.InvariantCulture, "\n  as the game shows it: the light in view is {0:0.00} on the mean (a white surface in the sun: 16; from 0.5 up every view is shown equally bright)",
                                TourScreen.Show((byte*)box.DataPointer, box.RowPitch, wide, tall, 0.8f, solid ? wallDepths : null, pixels));
                        else if (floaty)
                        {
                            // (Light as whole numbers, made brighter and brought down to the 255 steps the rest of this works in.)
                            for (int y = 0; y < tall; y++)
                            {
                                float* lit = (float*)((byte*)box.DataPointer + y * box.RowPitch);
                                for (int n = 0; n < wide * 4; n++)
                                    pixels[y * wide * 4 + n] = (byte)(MathHelper.Clamp(lit[n] * TestGain, 0f, 1f) * 255f + 0.5f);
                            }
                        }

                        if (flicker)
                        {
                            int by16 = 0, by48 = 0;
                            for (int y = 0; y < tall; y++)
                            {
                                byte* from = floaty ? pixels + y * wide * 4 : (byte*)box.DataPointer + y * box.RowPitch;
                                for (int x = 0; x < wide; x++)
                                {
                                    float light = from[x * 4] * 0.3f + from[x * 4 + 1] * 0.6f + from[x * 4 + 2] * 0.1f;
                                    int n = x + y * wide;
                                    lightSum[n] += light;
                                    lightSquares[n] += light * light;
                                    if (shot > 0)
                                    {
                                        float by = Math.Abs(light - lightLast[n]);
                                        lightMoved[n] += by;
                                        by16 += by > 16f ? 1 : 0;
                                        by48 += by > 48f ? 1 : 0;
                                    }
                                    lightLast[n] = light;
                                }
                            }

                            if (TestFlickerSays > 0.5f && TestPanEvery > 1.5f && shot > 0)
                                _flickerLines.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "\n  shot {0}: {1} the view of the last: {2:0.00} of a thousand pixels differ by more than 16, {3:0.000} by more than 48", shot, (int)((shot + TestStart) % TestPanEvery) != 0 ? "STILL" : "turned from", by16 * 1000.0 / (wide * tall), by48 * 1000.0 / (wide * tall));
                        }

                        if (_seenInto != null)
                        {
                            SeenPut(floaty ? pixels : (byte*)box.DataPointer, floaty ? wide * 4 : box.RowPitch, wide, tall);
                            if (shot == shots - 1)
                                SeenEnd();
                        }

                        bool keepIt = TestKeep > 0.5f && shot >= (int)TestKeepFrom && shot <= (int)TestKeepTo;
                        if (shot == shots - 1 || keepIt)
                        using (var bitmap = new System.Drawing.Bitmap(wide, tall, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                        {
                            System.Drawing.Imaging.BitmapData bits = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, wide, tall), System.Drawing.Imaging.ImageLockMode.WriteOnly, bitmap.PixelFormat);
                            for (int y = 0; y < tall; y++)
                            {
                                byte* from = floaty ? pixels + y * wide * 4 : (byte*)box.DataPointer + y * box.RowPitch, to = (byte*)bits.Scan0 + y * bits.Stride;
                                for (int x = 0; x < wide; x++)
                                {
                                    to[x * 4] = from[x * 4 + 2];
                                    to[x * 4 + 1] = from[x * 4 + 1];
                                    to[x * 4 + 2] = from[x * 4];
                                    to[x * 4 + 3] = 255;
                                }
                            }

                            bitmap.UnlockBits(bits);
                            if (shot == shots - 1)
                                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                            if (keepIt)
                                bitmap.Save(System.IO.Path.ChangeExtension(path, null) + "-" + shot.ToString("000") + ".png", System.Drawing.Imaging.ImageFormat.Png);
                        }

                        }

                        context.UnmapSubresource(read, 0);
                        sunset?.Measure(device, context, wide, tall);
                        }

                        if (parts != null)
                            partsSaid = "\n  " + CloudMaps.Says() + parts.Said();
                        partsSaid += _fallsSaid;

                        if (flicker)
                        {
                            // In figures: over the pixels that changed at all, how far one moves from one frame to the next
                            // on average (in steps of 255), and how many move by more than one, two and four steps; and as a
                            // picture, white where it moves by eight steps or more.
                            int some = 0, one = 0, two = 0, four = 0;
                            double moved = 0.0;
                            using (var map = new System.Drawing.Bitmap(wide, tall, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                            {
                                System.Drawing.Imaging.BitmapData bits = map.LockBits(new System.Drawing.Rectangle(0, 0, wide, tall), System.Drawing.Imaging.ImageLockMode.WriteOnly, map.PixelFormat);
                                for (int y = 0; y < tall; y++)
                                {
                                    byte* to = (byte*)bits.Scan0 + y * bits.Stride;
                                    for (int x = 0; x < wide; x++)
                                    {
                                        float each = lightMoved[x + y * wide] / Math.Max(shots - 1, 1);
                                        if (each > 0.02f) { some++; moved += each; }
                                        if (each > 1f) one++;
                                        if (each > 2f) two++;
                                        if (each > 4f) four++;
                                        byte grey = (byte)Math.Min(each * 32f, 255f);
                                        to[x * 4] = to[x * 4 + 1] = to[x * 4 + 2] = grey;
                                        to[x * 4 + 3] = 255;
                                    }
                                }

                                map.UnlockBits(bits);
                                map.Save(System.IO.Path.ChangeExtension(path, null) + "-flicker.png", System.Drawing.Imaging.ImageFormat.Png);
                            }

                            flickerSaid = string.Format(System.Globalization.CultureInfo.InvariantCulture, "\n  flicker over {0} frames, block of {1}: {2} pixels change, by {3:0.000} a frame on average; by more than 1: {4}, more than 2: {5}, more than 4: {6}", shots, block, some, some > 0 ? moved / some : 0.0, one, two, four);
                        }
                    }

                    nearSaid = (_nearRays != null ? _nearRays.Said() : "") + (CloudDraw.On ? "\n  " + CloudDraw.Said : "")
                        + (CloudDraw.On && _drawNewMs > 0.0 ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "\n  the new drawing: {0:0.000} ms a frame for {1} x {2} pixels, its own passes without the lay over the world (mean of {3} frames{4})", _drawNewMs, wide, tall, Math.Max((int)TestTime, 1), TestHardware > 0.5f ? ", on the card" : ", on the processor standing in for the card: not the card's time") + _turnsSaid : "");
                    Release();
                }

                return "ok: " + path + _planetSaid + flickerSaid + _flickerLines + partsSaid + _shadowSaid + _tallySaid + _shapeSaid + nearSaid + (_walkTimed > 0 ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "\n  the walk: {0:0.000} ms a frame for {1} x {2} lines of sight (mean of {3} frames{4}), the quickest {5:0.000}", _walkMs / _walkTimed, smallWide, smallTall, _walkTimed, TestHardware > 0.5f ? ", on the card" : ", on the processor standing in for the card: not the card's time", _walkLeast) : "") + (TestProbe > 0.5f ? TestProbeSaid + "\n  (a white surface in the sun reads " + WeatherState.SunGives + ")" : "");
            }
            catch (Exception ex)
            {
                Release();
                return "FAILED: " + ex;
            }
        }

        // The light of a picture as it is (TestRaw): three floats a pixel, row by row, and after them a byte a pixel, 1 where something solid is seen.
        private static void RawLight(string path, byte* from, int pitch, int wide, int tall, float[] solid)
        {
            var light = new float[wide * tall * 3];
            var is_ = new byte[wide * tall];
            for (int y = 0; y < tall; y++)
            {
                float* row = (float*)(from + y * pitch);
                for (int x = 0; x < wide; x++)
                {
                    for (int c = 0; c < 3; c++)
                        light[(x + y * wide) * 3 + c] = row[x * 4 + c];
                    is_[x + y * wide] = (byte)(solid != null && solid[x + y * wide] > 0f ? 1 : 0);
                }
            }

            var bytes = new byte[light.Length * 4 + is_.Length];
            System.Buffer.BlockCopy(light, 0, bytes, 0, light.Length * 4);
            System.Buffer.BlockCopy(is_, 0, bytes, light.Length * 4, is_.Length);
            System.IO.File.WriteAllBytes(System.IO.Path.ChangeExtension(path, ".raw"), bytes);
        }

        // ---- the constants written out as bytes, for checking that they have not changed (Sky.TestDump, tools\pack-check.ps1) ----------------

        /// <summary>Writes a set of constants to a file as the bytes the shaders are handed, and after them the numbers given, four bytes each.</summary>
        private static void Dump(string path, ref Constants data, params float[][] more)
        {
            var bytes = new byte[Marshal.SizeOf(typeof(Constants))];
            fixed (byte* to = bytes)
                *(Constants*)to = data;
            using (var file = new System.IO.FileStream(path, System.IO.FileMode.Create))
            using (var writer = new System.IO.BinaryWriter(file))
            {
                writer.Write(bytes);
                foreach (float[] list in more)
                    foreach (float one in list)
                        writer.Write(one);
            }
        }

        /// <summary>A few answers of the sums that are worked out on the processor from the same settings as the constants: they must not change either.</summary>
        private static float[] DumpMore(float low)
        {
            Resolved use = Resolved.Now;
            return new[] { StepGrows(use), WorldRatio(use, low), SlantNow(use), Trails(use, 300f, 900f), TrailShare(use, 300f, 900f), SlantWorkedOut(), SurfaceShare(25f), Slower(0.4f), SunTint.X, SunTint.Y, SunTint.Z };
        }

        /// <summary>
        /// For the checks (tools\pack-check.ps1): the constants the game's own drawing would hand its shaders for one made-up
        /// frame, written to `path` as bytes. The frame is fixed: a camera 180 m over the low ground of a 60 km planet, part
        /// rain and part snow falling in a wind, the camera a little moved since the frame before. Everything the settings
        /// decide is as they are loaded. (It sets what it needs of the plugin's state and does not put it back: it is for a
        /// process that does nothing else.)
        /// </summary>
        public static string DumpGame(string path)
        {
            try
            {
                var centre = new Vector3D(120000.25, -45000.5, 30000.75);
                Vector3D outward = Vector3D.Normalize(new Vector3D(0.36, 0.48, 0.80));
                float low = 60000f, ground = 59400f;
                Vector3D camera = centre + outward * 60180.0;
                Vector3 up = (Vector3)outward, east = Vector3.Normalize(new Vector3(-up.Z, 0f, up.X)), north = Vector3.Cross(east, up);
                Vector3 sun = Vector3.Normalize(up * 0.7f - east * 0.55f - north * 0.45f);
                Matrix view = Matrix.CreateLookAt(Vector3.Zero, Vector3.Normalize(north + up * 0.2f), up);
                Matrix projection = Matrix.CreatePerspectiveFieldOfView(1.2f, 16f / 9f, 0.1f, 1000f);
                WeatherState.East = east;
                WeatherState.North = north;
                WeatherState.Up = up;
                WeatherState.GroundFlow = up * -7f + east * 4f + north * 1.5f;
                WeatherState.WindSpeedSteady = 9f;
                WeatherState.Intensity = 0.8f;
                WeatherState.AirPressure = 1f;
                Resolved.Fresh();
                _flakes = 0.37f;
                _drift = 1.25;
                _driftStep = 0.0004f;
                _frame = 7;
                _keptGood = true;
                _wasRight = Vector3.Normalize(east + north * 0.01f);
                _wasUp = Vector3.Normalize(up + north * 0.02f);
                _wasBack = Vector3.Normalize(north * -1f + up * 0.03f);
                NoteFalls(1f / 60f);
                NoteSunTint(centre - camera, low, sun);
                NoteEyes(centre - camera, low, sun, view);
                Constants data = FrameConstants(centre, camera, ground, low, sun, view, projection, true, 3, 5, 0.001f, -0.002f, 640, 360, new Vector3D(0.5, -0.25, 0.125), 0.3f, true, true, true,
                    true, camera + (Vector3D)(east * 4f - up * 180f), east, north, 60010f);
                Dump(path, ref data, DumpMore(low));
                return "dumped: " + path;
            }
            catch (Exception ex)
            {
                return "FAILED: " + ex;
            }
        }

        // ---- made-up ground for the pictures, and the cloud's shadow on it (Sky.TestTerrain, Sky.TestShadow) ----------------

        // (Three fixed directions the made-up hills run across: see the rule in Picture.)
        private static readonly Vector3D HillA = new Vector3D(0.36, 0.48, 0.80), HillB = new Vector3D(-0.60, 0.64, 0.48), HillC = new Vector3D(0.80, -0.36, 0.48);
        private static string _shadowSaid = "";

        /// <summary>For the pictures outside the game, with TestShadow: the pass for cloud before a moon (SkyMoon.cs) is run too, with the sun for the moon, and held against the sun's.</summary>
        public static float TestMoonCloud = 0f;
        private static string _planetSaid = "";     // the made-up planet's record and the figures the picture took from it, for the picture's report

        /// <summary>
        /// Draws the made-up ground as the game would hand its own over: for every pixel, one over how far in front of the
        /// camera the ground is, 0 where the line of sight meets none. Worked out in doubles, a line of sight at a time: the
        /// line is walked from where it comes under the highest the ground can stand, in steps no longer than its height
        /// over the ground allows, and where it goes under the ground the place is narrowed down by halving.
        /// `camera` is from the planet's middle. `hill` gives the ground's height over the low ground by direction; `slope`
        /// is the steepest it gets. With `flatten` the ground is drawn where the game draws far ground: moved towards the
        /// average radius (`average` metres over the low ground) by a share that grows from nothing at 30 km from the
        /// camera to four fifths at 70 km, measured to the ground where it really stands (the game moves the corners of
        /// its triangles so; here it is done for each pixel). Where the wall has already been drawn into `depths`, the
        /// nearer of the two is kept. The other lists are filled for every pixel of ground (see where they are made).
        /// </summary>
        private static void StandInGround(int wide, int tall, Vector3D camera, Vector3 right, Vector3 up, Vector3 forward, float lensX, float lensY, double low, Func<Vector3D, double> hill, double hillSpan, double slope, bool flatten, double average,
            Vector3D foot, Vector3D north, Vector3D east, float[] depths, float[] northOf, float[] eastOf, float[] area, float[] highOf, float[] raise)
        {
            Vector3D r = new Vector3D(right.X, right.Y, right.Z), u = new Vector3D(up.X, up.Y, up.Z), f = new Vector3D(forward.X, forward.Y, forward.Z);
            bool ball = hillSpan <= 0.0 && (!flatten || average == 0.0);
            // (No ground is drawn above the first of these radii or below the second.)
            double outer = low + Math.Max(hillSpan, flatten ? Math.Max(average, 0.0) : 0.0) + 1.0, inner = low + (flatten ? Math.Min(average, 0.0) : 0.0) - 1.0;
            Parallel.For(0, tall, y =>
            {
                for (int x = 0; x < wide; x++)
                {
                    int at = x + y * wide;
                    northOf[at] = eastOf[at] = area[at] = highOf[at] = raise[at] = 0f;
                    Vector3D line = r * (((x + 0.5) / wide * 2.0 - 1.0) * lensX) + u * ((1.0 - (y + 0.5) / tall * 2.0) * lensY) + f;
                    double stretch = line.Length();
                    Vector3D dir = line / stretch;
                    double along = Vector3D.Dot(camera, dir), fromMiddle = camera.LengthSquared();

                    // How far over the ground as drawn a place on the line is; and the ground's own height there, and by how much it was moved.
                    double high = 0.0, moved = 0.0;
                    Func<double, double> over = t =>
                    {
                        Vector3D p = camera + dir * t;
                        double radius = p.Length();
                        Vector3D way = p / radius;
                        high = hill(way);
                        moved = 0.0;
                        if (flatten)
                            moved = MathHelper.Clamp(((way * (low + high) - camera).Length() - 30000.0) / 50000.0, 0.0, 0.8) * (average - high);
                        return radius - low - high - moved;
                    };

                    double met = -1.0;
                    if (ball)
                    {
                        double inside = along * along - fromMiddle + low * low;
                        if (inside >= 0.0 && -along - Math.Sqrt(inside) > 0.05)
                            met = -along - Math.Sqrt(inside);
                    }
                    else
                    {
                        double insideOuter = along * along - fromMiddle + outer * outer, insideInner = along * along - fromMiddle + inner * inner;
                        if (insideOuter >= 0.0)
                        {
                            double t = Math.Max(-along - Math.Sqrt(insideOuter), 0.05), end = -along + Math.Sqrt(insideOuter);
                            // (A line that goes on down to the lowest the ground can be has met the ground by then.)
                            bool stops = insideInner >= 0.0 && -along - Math.Sqrt(insideInner) > t;
                            if (stops)
                                end = -along - Math.Sqrt(insideInner);
                            double height = end > t ? over(t) : 1.0;
                            if (end > t && height <= 0.0)
                                met = t;
                            for (int step = 0; step < 40000 && end > t && met < 0.0; step++)
                            {
                                double next = Math.Min(t + Math.Max(height / (1.0 + slope), 2.0 + 0.002 * t), end), heightNext = over(next);
                                if (heightNext <= 0.0)
                                {
                                    double above = t, under = next;
                                    for (int halving = 0; halving < 48; halving++)
                                    {
                                        double mid = 0.5 * (above + under);
                                        if (over(mid) <= 0.0)
                                            under = mid;
                                        else
                                            above = mid;
                                    }

                                    met = under;
                                }
                                else if (next >= end)
                                {
                                    if (stops)
                                        met = end;
                                    break;
                                }

                                t = next;
                                height = heightNext;
                            }
                        }
                    }

                    if (met <= 0.0)
                        continue;
                    over(met);
                    Vector3D place = camera + dir * met;
                    Vector3D out3 = place / place.Length();
                    float value = (float)(stretch / met);
                    if (value <= depths[at])
                        continue;       // (the wall is in front of it)
                    depths[at] = value;
                    northOf[at] = (float)(Math.Atan2(Vector3D.Dot(out3, north), Vector3D.Dot(out3, foot)) * low);
                    eastOf[at] = (float)(Math.Asin(MathHelper.Clamp(Vector3D.Dot(out3, east), -1.0, 1.0)) * low);
                    area[at] = (float)(met * met / Math.Max(Math.Abs(Vector3D.Dot(dir, out3)), 0.02));
                    highOf[at] = hillSpan > 0.0 ? (float)(high / hillSpan) : 0f;
                    raise[at] = (float)-moved;
                }
            });
        }

        /// <summary>The numbers of a picture that holds one number a pixel, row by row.</summary>
        private static float[] ReadNumbers(Device device, DeviceContext context, Texture2D from, int wide, int tall)
        {
            Texture2DDescription d = from.Description;
            d.Usage = ResourceUsage.Staging;
            d.BindFlags = BindFlags.None;
            d.CpuAccessFlags = CpuAccessFlags.Read;
            var numbers = new float[wide * tall];
            using (var staged = new Texture2D(device, d))
            {
                context.CopyResource(from, staged);
                DataBox got = context.MapSubresource(staged, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                for (int y = 0; y < tall; y++)
                    Marshal.Copy(got.DataPointer + y * got.RowPitch, numbers, y * wide, wide);
                context.UnmapSubresource(staged, 0);
            }

            return numbers;
        }

        /// <summary>Saves how much sunlight reaches the ground as a grey picture (white: all of it), with the sky a flat blue.</summary>
        private static void SaveLight(string path, float[] light, float[] depths, int wide, int tall)
        {
            using (var bitmap = new System.Drawing.Bitmap(wide, tall, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                System.Drawing.Imaging.BitmapData bits = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, wide, tall), System.Drawing.Imaging.ImageLockMode.WriteOnly, bitmap.PixelFormat);
                for (int y = 0; y < tall; y++)
                {
                    byte* to = (byte*)bits.Scan0 + y * bits.Stride;
                    for (int x = 0; x < wide; x++)
                    {
                        bool ground = depths[x + y * wide] > 0f;
                        byte grey = (byte)(MathHelper.Clamp(light[x + y * wide], 0f, 1f) * 255f + 0.5f);
                        to[x * 4] = ground ? grey : (byte)110;
                        to[x * 4 + 1] = ground ? grey : (byte)60;
                        to[x * 4 + 2] = ground ? grey : (byte)40;
                        to[x * 4 + 3] = 255;
                    }
                }

                bitmap.UnlockBits(bits);
                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        /// <summary>
        /// Lays the cloud's shadow on the made-up ground the way Shadow lays it on the game's: PSShade into a picture of
        /// half the size, from the light volume if the settings and the test switches have ground shadow read from it, and
        /// PSLay multiplying that into a full-size picture of where the sun reaches. Hands that picture back (1: full sun).
        /// The constants are those of the last frame of the picture (_testData), as Shadow's are the frame's own.
        ///
        /// With `path` (the last frame of a picture) the same is also worked out the long way, twice, saved as pictures
        /// beside the laid shadow, and the laid shadow measured against each (_shadowSaid):
        ///   the truth for the picture: the cloud exactly as it is drawn, on the ground as it is drawn;
        ///   the truth for the world: the ground where it really stands and the cloud not moved to follow far ground.
        /// The two are the same thing unless the ground is drawn flattened (TestFlatten) or the cloud is moved for it.
        /// `farAt`: how far off the clouds of the far-shadow view are, for finding each one's shadow; null in other views.
        /// </summary>
        private static float[] StandInShadow(Device device, DeviceContext context, ShaderResourceView solidView, int wide, int tall, string path, float[] farAt, float[] depths, float[] northOf, float[] eastOf, float[] area, float[] raise)
        {
            int smallWide = (wide + 1) / 2, smallTall = (tall + 1) / 2;
            Texture2D small = null, mask = null, truth = null, lift = null;
            RenderTargetView smallTarget = null, maskTarget = null, truthTarget = null;
            ShaderResourceView smallView = null, maskView = null, truthView = null, liftView = null;
            PixelShader truthShader = null;
            try
            {
                Target(device, smallWide, smallTall, Format.R16G16_Float, out small, out smallTarget, out smallView);
                Target(device, wide, tall, Format.R32_Float, out mask, out maskTarget, out maskView);
                Constants data = _testData;
                bool fromVolume = WeatherState.LightVolume && WeatherState.GroundShadowFromVolume && _volGood && VolView[_volNow] != null && TestNoVolume < 0.5f && WeatherState.FarShadowNoVolume < 0.5f;
                if (!fromVolume)
                    data.VolUp = data.VolEast = data.VolNorth = data.VolFill = Vector4.Zero;
                data.Shift = new Vector4(0f, 0f, 1f / smallWide, 1f / smallTall);
                context.UpdateSubresource(ref data, _constants);

                // The shadow, small.
                context.OutputMerger.SetBlendState(null);
                context.OutputMerger.SetRenderTargets(smallTarget);
                context.Rasterizer.SetViewport(0, 0, smallWide, smallTall);
                context.PixelShader.Set(_shadeShader);
                context.PixelShader.SetShaderResource(0, _mapView);
                context.PixelShader.SetShaderResource(9, _liftView);
                context.PixelShader.SetShaderResource(26, _keptView);
                context.PixelShader.SetShaderResource(27, _nearView);
                context.PixelShader.SetShaderResource(1, solidView);
                context.PixelShader.SetShaderResource(2, _puffView);
                context.PixelShader.SetShaderResource(10, _blueView);
                context.PixelShader.SetShaderResource(28, fromVolume ? VolView[_volNow] : null);
                CloudShade.BindForSun(context, data.Sun);
                context.Draw(3, 0);
                CloudShade.Unbind(context.PixelShader);

                // Multiplied into a picture of where the sun reaches: all of it, before this.
                context.ClearRenderTargetView(maskTarget, new SharpDX.Mathematics.Interop.RawColor4(1f, 1f, 1f, 1f));
                context.OutputMerger.SetRenderTargets(maskTarget);
                context.OutputMerger.SetBlendState(_multiply);
                context.Rasterizer.SetViewport(0, 0, wide, tall);
                context.PixelShader.Set(_lay);
                context.PixelShader.SetShaderResource(7, smallView);
                context.Draw(3, 0);
                context.PixelShader.SetShaderResource(7, null);
                context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                context.OutputMerger.SetBlendState(null);
                float[] laid = ReadNumbers(device, context, mask, wide, tall);

                if (path != null)
                {
                    using (ShaderBin.Built built = ShaderBin.Compile(Text, "PSTruth", "ps_5_0"))
                        truthShader = new PixelShader(device, built.Bytecode);
                    Target(device, wide, tall, Format.R32_Float, out truth, out truthTarget, out truthView);
                    lift = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                    {
                        Width = wide, Height = tall, ArraySize = 1, MipLevels = 1, Format = Format.R32_Float,
                        SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                    }), "Sky.lift");
                    liftView = new ShaderResourceView(device, lift);
                    float looks = MathHelper.Clamp(TestTruthLooks, 8f, 1024f), strength = data.TuneE.X;
                    var truths = new float[2][];
                    for (int which = 0; which < 2; which++)
                    {
                        Constants long_ = data;
                        long_.VolUp = long_.VolEast = long_.VolNorth = long_.VolFill = Vector4.Zero;
                        long_.Shift = new Vector4(looks, 0f, 1f / wide, 1f / tall);
                        if (which == 1)
                        {
                            // (The cloud not moved to follow far ground, up or down: see WalkConstants.)
                            long_.AirCells.W = 1f;
                            long_.FarOff.Z = 0f;
                        }

                        context.UpdateSubresource(ref long_, _constants);
                        context.UpdateSubresource(which == 1 ? raise : new float[wide * tall], lift, 0, wide * 4);
                        context.OutputMerger.SetRenderTargets(truthTarget);
                        context.PixelShader.Set(truthShader);
                        context.PixelShader.SetShaderResource(28, null);
                        context.PixelShader.SetShaderResource(7, liftView);
                        // (A strip of the picture at a time, and the card left to finish each: see PSTruth.)
                        for (int y = 0; y < tall; y += 16)
                        {
                            context.Rasterizer.SetViewport(0, y, wide, Math.Min(16, tall - y));
                            context.Draw(3, 0);
                            context.Flush();
                        }

                        context.PixelShader.SetShaderResource(7, null);
                        context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                        truths[which] = ReadNumbers(device, context, truth, wide, tall);
                        for (int n = 0; n < truths[which].Length; n++)
                            truths[which][n] = 1f - truths[which][n] * strength;
                    }

                    string stem = System.IO.Path.ChangeExtension(path, null);
                    SaveLight(stem + "-shade.png", laid, depths, wide, tall);
                    SaveLight(stem + "-truth.png", truths[0], depths, wide, tall);
                    SaveLight(stem + "-real.png", truths[1], depths, wide, tall);
                    _shadowSaid = ShadowFigures(laid, truths[0], truths[1], depths, northOf, eastOf, area, farAt, wide * tall, fromVolume, (int)looks);
                    if (TestMoonCloud > 0.5f)
                        _shadowSaid += MoonCloudBeside(device, context, solidView, data, ReadPairs(device, context, small, smallWide, smallTall), smallWide, smallTall);
                }

                // (Left as the drawing that follows expects them.)
                context.UpdateSubresource(ref _testData, _constants);
                context.PixelShader.SetShaderResource(28, _volGood ? VolView[_volNow] : null);
                context.Rasterizer.SetViewport(0, 0, wide, tall);
                return laid;
            }
            finally
            {
                truthShader?.Dispose();
                liftView?.Dispose(); lift?.Dispose();
                truthView?.Dispose(); truthTarget?.Dispose(); truth?.Dispose();
                maskView?.Dispose(); maskTarget?.Dispose(); mask?.Dispose();
                smallView?.Dispose(); smallTarget?.Dispose(); small?.Dispose();
            }
        }

        /// <summary>
        /// The laid shadow against the two worked out the long way, in figures. All three are sunlight reaching the ground,
        /// 1 for all of it. By distance over the ground from under the camera: how much the laid shadow darkens, and how far
        /// it is from each truth, on average and at the worst pixel. And for each cloud of the far-shadow view, taking as its
        /// shadow all the shadow that lies nearer to it than to the next cloud along the row: where the middle of the shadow
        /// is (each pixel counted by how dark it is and how much ground it covers), how much shadow there is in all, and how
        /// dark it is at its darkest.
        /// </summary>
        private static string ShadowFigures(float[] laid, float[] truth, float[] real, float[] depths, float[] northOf, float[] eastOf, float[] area, float[] farAt, int count, bool fromVolume, int looks)
        {
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            var said = new System.Text.StringBuilder();
            said.Append("\n  ground shadow, as sunlight reaching the ground (1: all of it). Laid: as the game lays it, ").Append(fromVolume ? "read from the light volume" : "by its own ten looks, no light volume")
                .Append(". Truth for the picture: ").Append(looks).Append(" looks from every pixel at the cloud as drawn. Truth for the world: the same from the ground where it really stands, the cloud not moved for far ground.");
            double[] edges = { 0.0, 30000.0, 70000.0, 110000.0, 150000.0, double.MaxValue };
            int bands = edges.Length - 1;
            var pixels = new int[bands];
            double[] dark = new double[bands], darkTruth = new double[bands], darkReal = new double[bands], offTruth = new double[bands], mostTruth = new double[bands], offReal = new double[bands], mostReal = new double[bands];
            for (int n = 0; n < count; n++)
            {
                if (depths[n] <= 0f || area[n] <= 0f)
                    continue;
                double far = Math.Sqrt((double)northOf[n] * northOf[n] + (double)eastOf[n] * eastOf[n]);
                int band = 0;
                while (band < bands - 1 && far >= edges[band + 1])
                    band++;
                pixels[band]++;
                dark[band] += 1.0 - laid[n];
                darkTruth[band] += 1.0 - truth[n];
                darkReal[band] += 1.0 - real[n];
                double a = Math.Abs(laid[n] - truth[n]), b = Math.Abs(laid[n] - real[n]);
                offTruth[band] += a;
                offReal[band] += b;
                mostTruth[band] = Math.Max(mostTruth[band], a);
                mostReal[band] = Math.Max(mostReal[band], b);
            }

            for (int band = 0; band < bands; band++)
            {
                string name = band == bands - 1 ? "beyond " + (edges[band] / 1000.0).ToString("0", culture) + " km" : (edges[band] / 1000.0).ToString("0", culture) + " to " + (edges[band + 1] / 1000.0).ToString("0", culture) + " km";
                if (pixels[band] == 0)
                {
                    said.Append("\n    ").Append(name).Append(": no ground in view");
                    continue;
                }

                double p = pixels[band];
                said.Append(string.Format(culture, "\n    {0}: {1} pixels of ground; mean darkening laid {2:0.0000}, truth for the picture {3:0.0000}, truth for the world {4:0.0000}; laid differs from the picture's truth by {5:0.0000} on average and {6:0.000} at most, from the world's by {7:0.0000} on average and {8:0.000} at most",
                    name, pixels[band], dark[band] / p, darkTruth[band] / p, darkReal[band] / p, offTruth[band] / p, mostTruth[band], offReal[band] / p, mostReal[band]));
            }

            if (farAt == null)
                return said.ToString();
            float[][] all = { laid, truth, real };
            for (int k = 0; k < farAt.Length; k++)
            {
                double from = k == 0 ? farAt[0] / Math.Sqrt(farAt[1] / farAt[0]) : Math.Sqrt((double)farAt[k - 1] * farAt[k]);
                double to = k == farAt.Length - 1 ? farAt[k] * Math.Sqrt(farAt[k] / farAt[k - 1]) : Math.Sqrt((double)farAt[k] * farAt[k + 1]);
                double[] weight = new double[3], north = new double[3], east = new double[3], deepest = new double[3];
                int ground = 0;
                for (int n = 0; n < count; n++)
                {
                    if (depths[n] <= 0f || area[n] <= 0f || northOf[n] < from || northOf[n] >= to)
                        continue;
                    ground++;
                    for (int which = 0; which < 3; which++)
                    {
                        double darkHere = 1.0 - all[which][n], w = Math.Max(darkHere - 0.02, 0.0) * area[n];
                        weight[which] += w;
                        north[which] += w * northOf[n];
                        east[which] += w * eastOf[n];
                        deepest[which] = Math.Max(deepest[which], darkHere);
                    }
                }

                said.Append(string.Format(culture, "\n    cloud {0:0} km off ({1} pixels of ground between {2:0} and {3:0} km north): ", farAt[k] / 1000.0, ground, from / 1000.0, to / 1000.0));
                if (ground == 0)
                {
                    said.Append("none of that ground is in view");
                    continue;
                }

                for (int which = 0; which < 3; which++)
                {
                    string name = which == 0 ? "laid" : which == 1 ? "; picture's truth" : "; world's truth";
                    if (weight[which] <= 0.0)
                        said.Append(name).Append(" no shadow");
                    else
                        said.Append(string.Format(culture, "{0} middle {1:0.00} km north {2:0.00} km east, darkest {3:0.000}", name, north[which] / weight[which] / 1000.0, east[which] / weight[which] / 1000.0, deepest[which]));
                }

                for (int which = 1; which < 3; which++)
                {
                    if (weight[0] > 0.0 && weight[which] > 0.0)
                    {
                        double dn = north[0] / weight[0] - north[which] / weight[which], de = east[0] / weight[0] - east[which] / weight[which];
                        said.Append(string.Format(culture, "; laid is {0:0} m from the {1} truth's middle ({2:0} m north, {3:0} m east) and has {4:0.00} times its shadow in all", Math.Sqrt(dn * dn + de * de), which == 1 ? "picture's" : "world's", dn, de, weight[0] / weight[which]));
                    }
                }
            }

            return said.ToString();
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

        // A block of noise half as fine, and half as fine again, down to one lump: one after the other.
        private static byte[] Halvings(byte[] block, int side)
        {
            int all = 0;
            for (int s = side / 2; s > 0; s /= 2)
                all += s * s * s * 4;
            var into = new byte[all];
            byte[] from = block;
            int fromAt = 0, at = 0;
            for (int wide = side, s = side / 2; s > 0; wide = s, s /= 2)
            {
                byte[] read = from;
                int readAt = fromAt, writeAt = at, half = s, row = wide * 4, sheet = wide * wide * 4;
                Parallel.For(0, half, z =>
                {
                    for (int y = 0; y < half; y++)
                    for (int x = 0; x < half; x++)
                    {
                        int one = readAt + 2 * (z * sheet + y * row + x * 4), to = writeAt + (x + (y + z * half) * half) * 4;
                        for (int c = 0; c < 4; c++, one++)
                            into[to + c] = (byte)((read[one] + read[one + 4] + read[one + row] + read[one + row + 4] + read[one + sheet] + read[one + sheet + 4] + read[one + sheet + row] + read[one + sheet + row + 4] + 4) >> 3);
                    }
                });
                from = into;
                fromAt = at;
                at += s * s * s * 4;
            }

            return into;
        }

        // Blue noise: the numbers 0 to 1 laid out on a square that repeats, so that numbers close in
        // value are far apart on the square. Made by putting them down one at a time, lowest
        // first, each in the emptiest place left (the place furthest, all told, from every one
        // already down).
        private static byte[] _blueMade;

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
            string text = Text;
            using (ShaderBin.Built vs = ShaderBin.Compile(text, "VS", "vs_5_0"))
            using (ShaderBin.Built walk = ShaderBin.Compile(text, "PSWalk", "ps_5_0"))
            using (ShaderBin.Built keep = ShaderBin.Compile(text, "PSKeep", "ps_5_0"))
            using (ShaderBin.Built draw = ShaderBin.Compile(GustText, "PSDraw", "ps_5_0"))
            using (ShaderBin.Built shade = ShaderBin.Compile(text, "PSShade", "ps_5_0"))
            using (ShaderBin.Built lay = ShaderBin.Compile(text, "PSLay", "ps_5_0"))
            using (ShaderBin.Built probe = ShaderBin.Compile(text, "PSProbe", "ps_5_0"))
            using (ShaderBin.Built gather = ShaderBin.Compile(text, "PSGather", "ps_5_0"))
            using (ShaderBin.Built here = ShaderBin.Compile(GustText, "PSHere", "ps_5_0"))
            using (ShaderBin.Built rainMap = ShaderBin.Compile(GustText, "PSRainMap", "ps_5_0"))
            using (ShaderBin.Built rainMost = ShaderBin.Compile(text, "PSRainMost", "ps_5_0"))
            using (ShaderBin.Built rain = ShaderBin.Compile(GustText, "PSRain", "ps_5_0"))
            using (ShaderBin.Built rainDust = ShaderBin.Compile(GustText, "PSRainDust", "ps_5_0"))
            using (ShaderBin.Built soft = ShaderBin.Compile(text, "PSSoft", "ps_5_0"))
            using (ShaderBin.Built volume = ShaderBin.Compile(text, "PSVolume", "ps_5_0"))
            using (ShaderBin.Built volumeCopy = ShaderBin.Compile(text, "PSVolumeCopy", "ps_5_0"))
            using (ShaderBin.Built airFill = ShaderBin.Compile(text, "PSAirFill", "ps_5_0"))
            using (ShaderBin.Built shapeBuilt = ShaderBin.Compile(text, "PSShapeFill", "ps_5_0"))
            using (ShaderBin.Built blocksBuilt = ShaderBin.Compile(text, "PSBlocks", "ps_5_0"))
            {
                _blockShader = new PixelShader(device, blocksBuilt.Bytecode);
                _shapeShader = new PixelShader(device, shapeBuilt.Bytecode);
                _airFillShader = new PixelShader(device, airFill.Bytecode);
                _volShader = new PixelShader(device, volume.Bytecode);
                _volCopyShader = new PixelShader(device, volumeCopy.Bytecode);
                _softShader = new PixelShader(device, soft.Bytecode);
                _rainShader = new PixelShader(device, rain.Bytecode);
                _rainDustShader = rainDust != null ? new PixelShader(device, rainDust.Bytecode) : null;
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

            DropsMake(device);

            _constants = GpuMemory.Made(new Buffer(device, new BufferDescription(sizeof(Constants), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "Sky.constants");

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
            _shadeConstants = GpuMemory.Made(new Buffer(device, new BufferDescription(sizeof(Constants), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "Sky.shadeConstants");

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

            _map = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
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
            }), "Sky.map");
            _mapView = new ShaderResourceView(device, _map);
            _lift = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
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
            }), "Sky.lift");
            _liftView = new ShaderResourceView(device, _lift);
            _kept = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = WeatherMap.FineW,
                Height = WeatherMap.FineH,
                ArraySize = 1,
                MipLevels = 1,
                Format = Format.R8G8B8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource,
            }), "Sky.kept");
            _keptView = new ShaderResourceView(device, _kept);
            _near = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = NearGround.Side,
                Height = 2 * NearGround.Side,
                ArraySize = 1,
                MipLevels = 1,
                Format = Format.R32G32B32A32_Float,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource,
            }), "Sky.near");
            _nearView = new ShaderResourceView(device, _near);
            _nearSent = -2;
            _mapStale = true;

            // (With smaller copies of itself, each half the last: the new cloud's edges read it as blurred as the cells of the picture are wide, see EdgeMoves. All else reads it as it is.)
            byte[] blurred = Halvings(puff, PuffSide);
            fixed (byte* start = puff, halves = blurred)
            {
                var boxes = new System.Collections.Generic.List<DataBox> { new DataBox((IntPtr)start, PuffSide * 4, PuffSide * PuffSide * 4) };
                byte* at = halves;
                for (int side = PuffSide / 2; side > 0; at += side * side * side * 4, side /= 2)
                    boxes.Add(new DataBox((IntPtr)at, side * 4, side * side * 4));
                _puff = GpuMemory.Made(new Texture3D(device, new Texture3DDescription
                {
                    Width = PuffSide,
                    Height = PuffSide,
                    Depth = PuffSide,
                    MipLevels = boxes.Count,
                    Format = Format.R8G8B8A8_UNorm,
                    Usage = ResourceUsage.Immutable,
                    BindFlags = BindFlags.ShaderResource,
                }, boxes.ToArray()), "Sky.puff");
            }

            _puffView = new ShaderResourceView(device, _puff);

            byte[] blue = _blueMade ?? (_blueMade = MakeBlue(64));      // (worked out once, off to the side with the block of noise: it takes fifty milliseconds, and all this is made again each time the weathers are switched)
            fixed (byte* pointer = blue)
            {
                _blue = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                {
                    Width = 64, Height = 64, ArraySize = 1, MipLevels = 1, Format = Format.R8_UNorm,
                    SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource,
                }, new DataRectangle((IntPtr)pointer, 64)), "Sky.blue");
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
        private static void Pictures(Device device, int wide, int tall, int smallWide, int smallTall, bool withKept = true)
        {
            ReleasePictures();
            if (withKept)
                MakeKept(device, wide, tall, smallWide, smallTall);    // Offline pictures always run the classic passes.

            _wide = wide;
            _tall = tall;
            _smallWide = smallWide;
            _smallTall = smallTall;
            _keptNow = 0;
            _keptGood = false;
        }

        // ---- The light volume (see VolShade in the shader) ----
        //
        // Two of them: the one in use, and the one being worked out, a few levels each frame from the top down. When the last
        // level is done they change places. Every slice uses the same layout and sun direction.
        // The weather maps themselves can move during the build.
        private static readonly Texture3D[] Vol = new Texture3D[2];
        private static readonly ShaderResourceView[] VolView = new ShaderResourceView[2];
        private static readonly RenderTargetView[][] VolLevel = new RenderTargetView[2][];
        private static readonly Texture2D[] VolFlat = new Texture2D[2];
        private static readonly RenderTargetView[] VolFlatTarget = new RenderTargetView[2];
        private static readonly ShaderResourceView[] VolFlatView = new ShaderResourceView[2];
        private static PixelShader _volShader, _volCopyShader;
        private static int _volSide, _volDeep, _volNow, _volNext = -1, _volFlatInto;
        private static bool _volGood;
        private static CloudSun _volSun;
        private static Vector3 _volUp, _volEast, _volNorth, _fillUp, _fillEast, _fillNorth;
        private static float _volRange, _volBend, _fillRange, _fillBend, _volSpread, _fillSpread;       // (the last two: how the cells of each widen on a large planet, 0 on any other: farOff.w in the shader)
        public static string VolumeStatus = "off";
        public static float TestNoExact;        // likewise: 1 = lines nudged anywhere in a cell, not through real pixels
        public static string PixelStatus = "off";

        // Preserve the order of the old tie break. If no scale fits, keep the requested
        // size and use the joined picture for the extra pixels at the edge.
        private static readonly int[] PixelScaleOffsets = { 0, 1, -1, 2, -2 };

        private static int SelectPixelScale(float requested, int width, int height, out bool evenly)
        {
            int scale = MathHelper.Clamp((int)(requested + 0.5f), 1, 8);
            foreach (int offset in PixelScaleOffsets)
            {
                int tried = scale + offset;
                if (tried >= 1 && tried <= 8 && width % tried == 0 && height % tried == 0)
                {
                    evenly = true;
                    return tried;
                }
            }
            evenly = false;
            return scale;
        }

        // Visit each pixel of the block once, with consecutive samples spaced apart.
        private static readonly int[][] PixelOrder = MakeOrders(8);

        private static int[][] MakeOrders(int most)
        {
            var orders = new int[most + 1][];
            orders[0] = new[] { 0 };
            for (int side = 1; side <= most; side++)
            {
                // The first pixel of the block, then each time the one furthest from all those taken so far (counting
                // the blocks on every side too, which are being gone through in step with this one).
                int count = side * side;
                var order = new int[count];
                var taken = new bool[count];
                taken[0] = true;
                for (int n = 1; n < count; n++)
                {
                    int best = 0;
                    double bestGap = -1.0;
                    for (int c = 0; c < count; c++)
                    {
                        if (taken[c])
                            continue;
                        double gap = 0.0;
                        for (int k = 0; k < n; k++)
                        {
                            int dx = Math.Abs(c % side - order[k] % side), dy = Math.Abs(c / side - order[k] / side);
                            dx = Math.Min(dx, side - dx);
                            dy = Math.Min(dy, side - dy);
                            // (Near ones count for far more than far ones, and the latest for more than the earlier.)
                            gap -= (1.0 + (double)k / n) / (dx * dx + dy * dy + 0.01);
                        }

                        if (bestGap < -0.5 || gap > bestGap)
                        {
                            best = c;
                            bestGap = gap;
                        }
                    }

                    order[n] = best;
                    taken[best] = true;
                }

                orders[side] = order;
            }

            return orders;
        }

        public static float TestNoVolume;       // for the checks: 1 = no light volume, whatever is set (to compare with and without)

        private static void VolumeRelease()
        {
            for (int n = 0; n < 2; n++)
            {
                if (VolLevel[n] != null)
                    for (int k = 0; k < VolLevel[n].Length; k++)
                        VolLevel[n][k]?.Dispose();
                VolLevel[n] = null;
                Dispose(ref VolView[n]);
                Dispose(ref Vol[n]);
                Dispose(ref VolFlatView[n]);
                Dispose(ref VolFlatTarget[n]);
                Dispose(ref VolFlat[n]);
            }

            _volGood = false;
            _volNext = -1;
            _volSide = _volDeep = 0;
        }

        // On a large planet, how far from the middle of the light volume its cells are twice as wide as there, metres for weather as
        // deep as the stock planet's. (With this the cells in the middle are as small beside the planet's clouds as they are on the
        // stock planet: 35 m there, 125 m at 1,000 km, where the clouds are 3.6 times as large. Twice and four times as much were
        // tried: far shadows came out no better.)
        private const float VolumeBend = 1400f;

        /// <summary>
        /// Works out some more of the light volume (all of it if there is none yet, or `all`), and sets what the shaders need
        /// to read the one in use. To be called with the cloud's constants, samplers and vertex shader already set on `context`.
        /// </summary>
        private static void VolumeRun(Device device, DeviceContext context, ref Constants data, Vector3D centre, Vector3D camera, float groundRadius, bool all, SunsetProbe sunset = null)
        {
            data.VolUp = data.VolEast = data.VolNorth = data.VolFill = new Vector4(0f, 0f, 0f, 0f);
            data.FarOff.W = 0f;
            context.PixelShader.SetShaderResource(28, null);
            // (The setting says whether the owner wants it; the registry of stopped parts says whether it is able. Asked
            // last, when everything else says it is to run: asking is what starts a stopped part again.)
            bool volumeWanted = WeatherState.LightVolume && TestNoVolume <= 0.5f && _volShader != null && _volCopyShader != null && WeatherState.SkyShow == 0;
            if (!volumeWanted || Faults.Holds(Faults.LightVolume))
            {
                _volGood = false;
                _volNext = -1;
                VolumeStatus = volumeWanted ? "stopped" : "off";
                context.UpdateSubresource(ref data, _constants);
                return;
            }

            try
            {
                Faults.Trip(Faults.LightVolume);
                int side = MathHelper.Clamp((int)(Resolved.Now.LightVolSide / 16f + 0.5f) * 16, 64, 384);
                int deep = MathHelper.Clamp((int)(Resolved.Now.LightVolLevels + 0.5f), 8, 64);
                if (Vol[0] == null || side != _volSide || deep != _volDeep)
                {
                    VolumeRelease();
                    for (int n = 0; n < 2; n++)
                    {
                        Vol[n] = GpuMemory.Made(new Texture3D(device, new Texture3DDescription
                        {
                            Width = side,
                            Height = side,
                            Depth = deep,
                            MipLevels = 1,
                            Format = Format.R16G16B16A16_Float,
                            Usage = ResourceUsage.Default,
                            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                        }), "Sky.Vol[]");
                        VolView[n] = new ShaderResourceView(device, Vol[n]);
                        VolLevel[n] = new RenderTargetView[deep];
                        for (int k = 0; k < deep; k++)
                        {
                            VolLevel[n][k] = new RenderTargetView(device, Vol[n], new RenderTargetViewDescription
                            {
                                Format = Format.R16G16B16A16_Float,
                                Dimension = RenderTargetViewDimension.Texture3D,
                                Texture3D = new RenderTargetViewDescription.Texture3DResource { MipSlice = 0, FirstDepthSlice = k, DepthSliceCount = 1 },
                            });
                        }

                        Target(device, side, side, Format.R16G16B16A16_Float, out VolFlat[n], out VolFlatTarget[n], out VolFlatView[n]);
                    }

                    _volSide = side;
                    _volDeep = deep;
                }

                float baseRadius = data.Planet.W, topRadius = baseRadius + data.More.X + data.SunGives.W;
                int levels = Math.Max(1, (int)Math.Ceiling(deep / Resolved.Now.LightVolFrames));
                if (all || !_volGood)
                {
                    _volNext = -1;
                    levels = deep;
                }

                context.OutputMerger.SetBlendState(null);
                context.Rasterizer.SetViewport(0, 0, side, side);
                context.PixelShader.SetShaderResource(0, _mapView);
                context.PixelShader.SetShaderResource(9, _liftView);
                context.PixelShader.SetShaderResource(26, _keptView);
                context.PixelShader.SetShaderResource(2, _puffView);
                context.PixelShader.SetShaderResource(10, _blueView);
                for (int n = 0; n < levels; n++)
                {
                    int into = 1 - _volNow;
                    if (_volSun.Begin(data.Sun, CloudMaps.DrawnClock, _volNext < 0))
                    {
                        sunset?.BeginVolume(_volSun.Direction);
                        // A new one begun. Laid out where the camera is now: as far out as cloud can be seen from there (the
                        // top of the weather, over the edge of the ground), and as the one in use is laid out if the camera
                        // has not gone far from that one's middle, so that its cells stay where they were on the planet.
                        Vector3D out3 = camera - centre;
                        double high = Math.Max(out3.Length(), 1.0), low = Math.Min(groundRadius, high);
                        var up = (Vector3)(out3 / high);
                        double sweep = Math.Acos(MathHelper.Clamp(low / high, 0.0, 1.0)) + Math.Acos(MathHelper.Clamp(low / Math.Max(topRadius, low), 0.0, 1.0));
                        // (The least reach, and the least and the most of the bend, are the stock planet's, where none of them is ever
                        // come to: the reach there is never under 45 km. On a smaller planet they go with its size. Left as they are in
                        // metres they were all that counted on a 10 km planet: the volume always reached 15 km there, a quarter of the
                        // way round, where from the ground cloud can be seen to 9 at the most, and its cells near the camera were twice
                        // as large beside the clouds as on the stock planet.)
                        double small = Math.Min(Resolved.Now.Planet.Size, 1f);
                        float range = (float)MathHelper.Clamp(baseRadius * sweep * 1.15, 15000.0 * small, baseRadius * Math.PI * 0.45);
                        float bend = MathHelper.Clamp(range / 8f, (float)(3000.0 * small), (float)(12000.0 * small)), spread = 0f;
                        bool near = _volGood && Vector3.Dot(up, _volUp) > Math.Cos(0.15 * _volBend / baseRadius);
                        if (Resolved.Now.Planet.Large)
                        {
                            // On a large planet the volume has to reach some hundreds of kilometres, and the cells are laid out
                            // another way: each wider than the one before it by the same share (VolPlace). `bend` is then the
                            // distance in which they come to be twice as wide as at the middle, and goes with the depth of the
                            // planet's weather, as the size of its clouds does.
                            bend = VolumeBend * Resolved.Now.Planet.AirDepth;
                            spread = (float)(1.0 / Math.Log(1.0 + range / (double)bend));
                            // (How far the camera has gone from the middle is taken from the difference of the two ways up: the
                            // cosine between them, in floats, cannot tell three hundred metres from none at 1,000 km.)
                            near = _volGood && (up - _volUp).Length() * baseRadius < 0.3f * _volBend && Math.Abs(bend - _volBend) < 0.1f * _volBend;
                        }

                        if (near && _volSpread > 0f == spread > 0f && Math.Abs(range - _volRange) < 0.1f * _volRange)
                        {
                            _fillUp = _volUp;
                            _fillEast = _volEast;
                            _fillNorth = _volNorth;
                            _fillRange = _volRange;
                            _fillBend = _volBend;
                            _fillSpread = _volSpread;
                        }
                        else
                        {
                            _fillUp = up;
                            _fillEast = Vector3.Normalize(Vector3.Cross(Math.Abs(up.Y) < 0.9f ? new Vector3(0f, 1f, 0f) : new Vector3(1f, 0f, 0f), up));
                            _fillNorth = Vector3.Cross(up, _fillEast);
                            _fillRange = range;
                            _fillBend = bend;
                            _fillSpread = spread;
                        }

                        _volNext = deep - 1;
                    }

                    Constants fill = data;
                    // PSVolume integrates the ray from the previous slice. Turning
                    // it here would join two different paths through the cloud.
                    fill.Sun = new Vector4(_volSun.Direction, data.Sun.W);
                    fill.VolUp = new Vector4(_fillUp, _fillRange);
                    fill.VolEast = new Vector4(_fillEast, _fillBend);
                    fill.VolNorth = new Vector4(_fillNorth, 0f);
                    fill.VolFill = new Vector4(_volNext, deep, side, 0f);
                    fill.FarOff.W = _fillSpread;
                    context.UpdateSubresource(ref fill, _constants);

                    context.PixelShader.SetShaderResource(29, null);
                    context.OutputMerger.SetRenderTargets(VolFlatTarget[_volFlatInto]);
                    context.PixelShader.Set(_volShader);
                    context.PixelShader.SetShaderResource(29, VolFlatView[1 - _volFlatInto]);
                    context.Draw(3, 0);

                    context.PixelShader.SetShaderResource(29, null);
                    context.OutputMerger.SetRenderTargets(VolLevel[into][_volNext]);
                    context.PixelShader.Set(_volCopyShader);
                    context.PixelShader.SetShaderResource(29, VolFlatView[_volFlatInto]);
                    context.Draw(3, 0);
                    context.PixelShader.SetShaderResource(29, null);
                    context.OutputMerger.SetRenderTargets((RenderTargetView)null);

                    _volFlatInto = 1 - _volFlatInto;
                    _volNext--;
                    if (_volNext < 0)
                    {
                        _volNow = into;
                        _volUp = _fillUp;
                        _volEast = _fillEast;
                        _volNorth = _fillNorth;
                        _volRange = _fillRange;
                        _volBend = _fillBend;
                        _volSpread = _fillSpread;
                        _volGood = true;
                        sunset?.ShowVolume();
                    }
                }

                data.VolUp = new Vector4(_volUp, _volRange);
                data.VolEast = new Vector4(_volEast, _volBend);
                data.VolNorth = new Vector4(_volNorth, _volGood ? 1f : 0f);
                data.VolFill = new Vector4(0f, deep, side, WeatherState.GroundShadowFromVolume && WeatherState.FarShadowNoVolume < 0.5f ? 1f : 0f);
                data.FarOff.W = _volSpread;
                context.UpdateSubresource(ref data, _constants);
                if (_volGood)
                    context.PixelShader.SetShaderResource(28, VolView[_volNow]);
                if (ShelterFeed.MenuOpen())
                    VolumeStatus = side + " by " + side + " by " + deep + ", out to " + (_volRange / 1000f).ToString("0") + " km, " + levels + " levels a frame";
            }
            catch (Exception ex)
            {
                // The setting is left as the owner has it: the part is marked stopped, and is tried again later (see Faults).
                string then = Faults.Stop(Faults.LightVolume, ex);
                Plugin.Log("The light volume stopped (every place works out its own cloud shadow meanwhile). " + then + " " + ex);
                VolumeStatus = "stopped";
                VolumeRelease();
                data.VolUp = data.VolEast = data.VolNorth = data.VolFill = new Vector4(0f, 0f, 0f, 0f);
                data.FarOff.W = 0f;
                context.UpdateSubresource(ref data, _constants);
            }
        }

        // ---- The cloud's shape, kept in a block of sky (see PSShapeFill in the shader; only outside the game so far) ----
        //
        // Sky.TestShape: the size of one cell of the block, metres (0: no block). Sky.TestShapeWide: half the block's width
        // on the ground, metres; it stands over the middle of the made-up storm and is as tall as the weather.
        // Sky.TestShapeUse: 1 the walk looks for cloud by it, 2 the light's looks towards the sun read it as well, 3 it is
        // not used but checked against the cloud itself (the count's first figure is then how many times it was wrong).
        private static Texture3D _shape;
        private static ShaderResourceView _shapeView;
        private static PixelShader _shapeShader;
        private static int _shapeWide, _shapeTall;
        private static string _shapeSaid = "";

        private static void ShapeRelease()
        {
            Dispose(ref _shapeView);
            Dispose(ref _shape);
            _shapeWide = _shapeTall = 0;
        }

        /// <summary>Fills the block, sheet by sheet, and hands it to the walk. `data` already says where the block is (ShapeMid and the rest).</summary>
        private static void ShapeRun(Device device, DeviceContext context, ref Constants data, bool fill)
        {
            if (_shapeShader == null || data.ShapeMid.W <= 0f)
            {
                context.PixelShader.SetShaderResource(42, null);
                return;
            }

            int wide = (int)Math.Round(1f / data.ShapeFill.X), tall = (int)Math.Round(1f / data.ShapeFill.Z);
            if (_shape == null || wide != _shapeWide || tall != _shapeTall)
            {
                ShapeRelease();
                _shape = GpuMemory.Made(new Texture3D(device, new Texture3DDescription
                {
                    Width = wide, Height = wide, Depth = tall, MipLevels = 1, Format = Format.R8G8B8A8_UNorm,
                    Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                }), "Sky.shape");
                _shapeView = new ShaderResourceView(device, _shape);
                _shapeWide = wide;
                _shapeTall = tall;
                fill = true;
            }

            if (fill)
            {
                long began = System.Diagnostics.Stopwatch.GetTimestamp();
                context.PixelShader.SetShaderResource(42, null);
                context.OutputMerger.SetBlendState(null);
                context.PixelShader.Set(_shapeShader);
                context.PixelShader.SetShaderResource(0, _mapView);
                context.PixelShader.SetShaderResource(9, _liftView);
                context.PixelShader.SetShaderResource(2, _puffView);
                context.Rasterizer.SetViewport(0, 0, wide, wide);
                for (int k = 0; k < tall; k++)
                {
                    Constants sheet = data;
                    sheet.ShapeFill.W = (k + 0.5f) / tall;
                    context.UpdateSubresource(ref sheet, _constants);
                    using (var target = new RenderTargetView(device, _shape, new RenderTargetViewDescription
                    {
                        Format = Format.R8G8B8A8_UNorm, Dimension = RenderTargetViewDimension.Texture3D, Texture3D = { MipSlice = 0, FirstDepthSlice = k, DepthSliceCount = 1 },
                    }))
                    {
                        context.OutputMerger.SetRenderTargets(target);
                        context.Draw(3, 0);
                        context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                    }
                }

                context.UpdateSubresource(ref data, _constants);
                context.Flush();
                _shapeSaid = string.Format(System.Globalization.CultureInfo.InvariantCulture, "\n  the cloud's shape kept in a block {0} x {0} x {1} cells of {2:0} x {2:0} x {3:0} m ({4:0} MB); handing the filling over took {5:0} ms (the card's own time not in that)",
                    wide, tall, 2f * data.ShapeMid.W / wide, data.ShapeEast.W / tall, wide * (double)wide * tall * 4 / 1048576.0, (System.Diagnostics.Stopwatch.GetTimestamp() - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            }

            context.PixelShader.SetShaderResource(42, _shapeView);
        }

        /// <summary>
        /// The planet's own sky, for the shaders (PlanetAir.cs): the figures our air was set by on the stock Earth-like planet,
        /// each times what this planet's is of it. There that is exactly 1. `density`: how dense the air is at the camera.
        /// </summary>
        private static void AirConstants(AirTint air, float density, ref Constants data)
        {
            Vector3 white = air.White(density), clean = new Vector3(5.8e-6f, 13.5e-6f, 33.1e-6f), over = new Vector3(0.045f, 0.11f, 0.26f);
            const float dust = 3.0e-6f, mist = 2.0e-5f;
            data.AirStops = new Vector4(clean * air.Stops, dust * air.DustStops);
            data.AirTakes = new Vector4(over * air.Takes, mist * air.MistStops);
            data.AirOver = new Vector4(over * air.Stops, air.Evens);
            data.AirAlbedo = new Vector4(air.Albedo, 0f);
            data.AirGives = new Vector4(white * air.Gives, 0f);
            data.AirMore = new Vector4(clean * air.Stops * (air.Albedo * air.Gives * white - Vector3.One), 0f);
            data.AirDust = new Vector4((air.Dust * white - new Vector3(air.DustStops)) * dust, 0f);
            data.AirMist = new Vector4((air.Mist - new Vector3(air.MistStops)) * mist, 0f);
            data.AirGlow = new Vector4(air.Glow * white, air.GlowForward);
            data.AirFar = new Vector4(air.Far, 0f);
        }

        /// <summary>How the walk through the cloud is done, and how its answers are put together into the picture: the sharing between pixels, the joining, the outlines.</summary>
        private static void WalkConstants(Resolved use, ref Constants data)
        {
            // (A fault-finding switch, in the one place of the air grid's four that the grid does not use: the far-ground shift left out.
            // Set here because this is called for every set of constants made, in the game and for a picture outside it.)
            data.AirCells.W = WeatherState.FarShiftOff > 0.5f ? 1f : 0f;
            if (WeatherState.FarShiftOff > 0.5f)
                data.FarOff.Z = 0f;     // (and the other half of the same shift: the far world is not taken to be let down either)
            data.CellFill = new Vector4(TestGrain < 0f ? 0f : TestGrain >= 3.5f ? 4f : TestGrain >= 3f ? 5f + MathHelper.Clamp((float)Math.Round(TestSub), 1f, 64f) / 100f + MathHelper.Clamp((float)Math.Round(TestSeek), 0f, 64f) / 10000f : TestGrain >= 2f ? 3f : 1f + Math.Min(TestGrain, 0.999f), 0f, TestOldBlend + MathHelper.Clamp(TestLit, 0f, 0.4f), use.PixelShare);
            data.Mend = new Vector4((TestMend >= 0f ? TestMend > 0.5f : use.SteadyJoin) ? 1f : 0f, (TestCalm >= 0f ? TestCalm > 0.5f : use.TrustKeptStill) ? 1f : 0f, MathHelper.Clamp(TestSharp >= 0f ? TestSharp : use.OutlineSharpness, 0f, 4f), MathHelper.Clamp(TestSoft >= 0f ? TestSoft : use.OutlineSoftness, 0f, 3f));
            data.Span = new Vector4(0f, 0f, 0f, TestEdge >= 0f ? TestEdge : !use.SmoothOutlines ? 0f : use.SmoothThinOutlines ? 2f : 1f);
        }

        // ---- The air grid ----
        //
        // Two pictures with depth (the air's light, how much shows through it), and a third for lightning's light on it while it is wanted,
        // worked out afresh every frame from the camera outwards. Each draw writes one slice of each grid and also
        // a one-slice texture for the next draw to read without binding a grid as both input and output.
        // (Until 22 December lightning's was there in all weathers, and one more for the grid that is worked out over several frames: 56 MB each at the finest. AirFlashRoom.
        // One number in four of the other two is empty. With the six in use kept in two pictures of four and two numbers, 28 MB less a grid, the picture was the same to the last
        // bit, but working the grid out took 0.06 ms longer at 3840 x 2160, measured in turns: not kept.)
        private static readonly Texture3D[] AirBox = new Texture3D[2];
        private static readonly ShaderResourceView[] AirBoxView = new ShaderResourceView[2];
        private static RenderTargetView[][] _airSheet;      // [sheet][0, 1 owned grid views, 3, 4 borrowed flat views; 2 and 5 lightning's, lent while there is a flash: AirSheets]
        // (The grid worked out over several frames, PerfPage.Air: the one being made, while the other is read. Made when first asked for.)
        private static readonly Texture3D[] AirNext = new Texture3D[2];
        private static readonly ShaderResourceView[] AirNextView = new ShaderResourceView[2];
        private static RenderTargetView[][] _airNextSheet;
        private static readonly Texture3D[][] AirFlat = { new Texture3D[2], new Texture3D[2] };
        private static readonly RenderTargetView[][] AirFlatTarget = { new RenderTargetView[2], new RenderTargetView[2] };
        private static readonly ShaderResourceView[][] AirFlatView = { new ShaderResourceView[2], new ShaderResourceView[2] };
        // (Lightning's light on the air. The grid that is worked out over several frames never has any: while a flash is lit all of the air is worked out at once, AirWork.)
        private const double AirFlashKept = 120.0;      // seconds without a thunderstorm in reach before it is let go of
        private static Texture3D _airFlashBox;
        private static ShaderResourceView _airFlashView;
        private static RenderTargetView[] _airFlashSheet;
        private static readonly Texture3D[] AirFlashFlat = new Texture3D[2];
        private static readonly RenderTargetView[] AirFlashFlatTarget = new RenderTargetView[2];
        private static readonly ShaderResourceView[] AirFlashFlatView = new ShaderResourceView[2];
        private static long _airFlashAsked, _airFlashFailed;
        private static PixelShader _airFillShader;
        private static int _airWide, _airTall, _airDeep;
        public static string AirStatus = "off";
        public static float TestNoAirGrid;      // for the checks: 1 = the air walked on every line, whatever is set

        private static bool _airFilled;     // the grid holds a whole frame's air

        // The camera a grid is made for.
        private struct AirCamera
        {
            public Vector3 Right, Up, Back, Middle;     // (Middle: the planet's, from there)
            public float LensX, LensY;
        }

        private static AirCamera _airSeen, _airNext;    // the grid's that is read, and that being made
        private static int _airMade, _airOver, _airIdle, _airTurns;    // sheets of the next one done; over how many frames; frames since it was last wanted
        private static bool _airFlashed;                // the grid has a flash in it
        internal static int AirDone;                    // sheets worked out in the last frame that did any
        private static readonly AirCamera[] AirWas = new AirCamera[6];      // the last frames' cameras, the newest at _airTurns - 1

        private static void AirNextRelease()
        {
            _airMade = _airIdle = 0;
            if (_airNextSheet != null)
                foreach (RenderTargetView[] sheet in _airNextSheet)
                    for (int n = 0; n < 2; n++)
                        sheet?[n]?.Dispose();
            _airNextSheet = null;
            for (int n = 0; n < 2; n++)
            {
                Dispose(ref AirNextView[n]);
                Dispose(ref AirNext[n]);
            }
        }

        private static void AirFlashRelease()
        {
            _airFlashed = false;
            if (_airFlashSheet != null)
                foreach (RenderTargetView sheet in _airFlashSheet)
                    sheet?.Dispose();
            _airFlashSheet = null;
            Dispose(ref _airFlashView);
            Dispose(ref _airFlashBox);
            for (int f = 0; f < 2; f++)
            {
                Dispose(ref AirFlashFlatView[f]);
                Dispose(ref AirFlashFlatTarget[f]);
                Dispose(ref AirFlashFlat[f]);
            }
        }

        // The picture for lightning's light: made when a thunderstorm comes into reach (Lightning.Near; at the latest with the flash itself), and let go of a while after
        // the last one has gone. False: it is wanted and the card would not give it. The air then goes without lightning's light on it for as long, and it is asked for again every ten
        // seconds: made in play as it is, an error in the making would otherwise stop the whole grid.
        private static bool AirFlashRoom(Device device, bool wanted)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (!wanted)
            {
                if (_airFlashBox != null && !_airFlashed && (now - _airFlashAsked) / (double)System.Diagnostics.Stopwatch.Frequency > AirFlashKept)
                    AirFlashRelease();
                return true;
            }

            _airFlashAsked = now;
            if (_airFlashBox != null)
                return true;
            if (_airFlashFailed != 0 && (now - _airFlashFailed) / (double)System.Diagnostics.Stopwatch.Frequency < 10.0)
                return false;
            long step = PerfTrace.On ? Perf.Now() : 0;
            try
            {
                _airFlashBox = AirPicture(device, _airWide, _airTall, _airDeep, "Sky.AirFlash");
                _airFlashView = new ShaderResourceView(device, _airFlashBox);
                _airFlashSheet = new RenderTargetView[_airDeep];
                for (int k = 0; k < _airDeep; k++)
                    _airFlashSheet[k] = AirInto(device, _airFlashBox, k);
                for (int f = 0; f < 2; f++)
                {
                    AirFlashFlat[f] = AirPicture(device, _airWide, _airTall, 1, "Sky.AirFlat[]");
                    AirFlashFlatTarget[f] = new RenderTargetView(device, AirFlashFlat[f]);
                    AirFlashFlatView[f] = new ShaderResourceView(device, AirFlashFlat[f]);
                }
            }
            catch (Exception ex)
            {
                AirFlashRelease();
                if (_airFlashFailed == 0)
                    Plugin.Log("No room on the graphics card for lightning's light on the air (" + ex.Message + "): the air goes without it, and it is asked for again every ten seconds.");
                _airFlashFailed = now;
                return false;
            }

            _airFlashFailed = 0;
            PerfTrace.Leg(ref step, "air: room for lightning");
            return true;
        }

        // The grid's pictures, for whoever reads it (AirRead, at t30 to t32). Lightning's only while there is some in it: nothing bound reads nought.
        private static ShaderResourceView AirSee(int n) => n < 2 ? AirBoxView[n] : _airFlashed ? _airFlashView : null;

        private static void AirRelease()
        {
            _airFilled = false;
            _airTurns = 0;
            AirNextRelease();
            AirFlashRelease();
            if (_airSheet != null)
                foreach (RenderTargetView[] sheet in _airSheet)
                    if (sheet != null)
                        for (int n = 0; n < 2; n++)
                            sheet[n]?.Dispose();
            _airSheet = null;
            for (int n = 0; n < 2; n++)
            {
                Dispose(ref AirBoxView[n]);
                Dispose(ref AirBox[n]);
                for (int f = 0; f < 2; f++)
                {
                    Dispose(ref AirFlatView[f][n]);
                    Dispose(ref AirFlatTarget[f][n]);
                    Dispose(ref AirFlat[f][n]);
                }
            }

            _airWide = _airTall = _airDeep = 0;
        }

        /// <summary>
        /// Works the air grid out for this frame's view, and sets what the shaders need to read it. After VolumeRun (it
        /// takes its shadow from the light volume, and there is no grid without one), with the same things set on `context`.
        /// `maps`, `mapSettings`: the game's shadow maps, if they are to hand.
        /// </summary>
        private static void AirRun(Device device, DeviceContext context, ref Constants data, ShaderResourceView maps, Buffer mapSettings, int width, int height)
        {
            data.AirCells = new Vector4(0f, 0f, 0f, data.AirCells.W);      // (w is not the air grid's: see WalkConstants)
            context.PixelShader.SetShaderResource(30, null);
            context.PixelShader.SetShaderResource(31, null);
            context.PixelShader.SetShaderResource(32, null);
            bool airWanted = WeatherState.AirGrid && TestNoAirGrid <= 0.5f && _volGood && data.VolNorth.W >= 0.5f && data.TuneC.Z >= 0.5f && _airFillShader != null;
            if (!airWanted || Faults.Holds(Faults.AirGrid))
            {
                AirStatus = !WeatherState.AirGrid ? "off" : airWanted ? "stopped" : "not in use (it needs the light volume and our own air)";
                _airFilled = false;     // (what it holds is of some time ago when it is next wanted: worked out whole then, and not read meanwhile, whatever "Air and haze" stands at)
                context.UpdateSubresource(ref data, _constants);
                return;
            }

            try
            {
                Faults.Trip(Faults.AirGrid);
                int wide = MathHelper.Clamp((int)(Resolved.Now.AirGridWide / 8f + 0.5f) * 8, 64, 320);
                int tall = Math.Max(8, (int)Math.Round(wide * (double)height / Math.Max(width, 1)));
                int deep = MathHelper.Clamp((int)(Resolved.Now.AirGridSheets + 0.5f), 16, 128);
                if (AirBox[0] == null || wide != _airWide || tall != _airTall || deep != _airDeep)
                {
                    AirRelease();
                    _airSheet = AirMake(device, wide, tall, deep, AirBox, AirBoxView);
                    for (int n = 0; n < 2; n++)
                    {
                        for (int f = 0; f < 2; f++)
                        {
                            AirFlat[f][n] = AirPicture(device, wide, tall, 1, "Sky.AirFlat[]");
                            AirFlatTarget[f][n] = new RenderTargetView(device, AirFlat[f][n]);
                            AirFlatView[f][n] = new ShaderResourceView(device, AirFlat[f][n]);
                        }

                        for (int k = 0; k < deep - 1; k++)
                            _airSheet[k][3 + n] = AirFlatTarget[k & 1][n];      // the final sheet has no successor
                    }

                    _airWide = wide;
                    _airTall = tall;
                    _airDeep = deep;
                }

                bool flash = WeatherSurfaces.Lightning.Active || data.FlashAt0.W + data.FlashAt1.W > 0f;      // (the one is set anew on this thread while the other is a frame's own: either)
                flash &= AirFlashRoom(device, flash || WeatherSurfaces.Lightning.Near);

                context.OutputMerger.SetBlendState(null);
                context.Rasterizer.SetViewport(0, 0, wide, tall);
                context.PixelShader.SetShaderResource(0, _mapView);
                context.PixelShader.SetShaderResource(9, _liftView);
                context.PixelShader.SetShaderResource(26, _keptView);
                context.PixelShader.SetShaderResource(2, _puffView);
                context.PixelShader.SetShaderResource(10, _blueView);
                if (maps != null && mapSettings != null)
                {
                    context.PixelShader.SetConstantBuffer(4, mapSettings);
                    context.PixelShader.SetShaderResource(8, maps);
                }

                context.PixelShader.Set(_airFillShader);
                bool rests = _airFilled && FrameTest.Skips(FrameTest.Air);        // (the frame test: the grid as it was last worked out is read)
                bool other = rests ? _airOver > 1 : AirWork(device, context, ref data, wide, tall, deep, flash);

                for (int n = 0; n < 3; n++)
                    context.PixelShader.SetShaderResource(33 + n, null);
                context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                context.PixelShader.SetShaderResource(8, null);
                context.PixelShader.SetConstantBuffer(4, null);

                _airFilled = true;
                data.AirCells = new Vector4(0f, other ? 2f : 1f, deep, data.AirCells.W);
                if (other)
                {
                    data.AirRight = new Vector4(_airSeen.Right, _airSeen.LensX);
                    data.AirUp = new Vector4(_airSeen.Up, _airSeen.LensY);
                    data.AirBack = new Vector4(_airSeen.Back, 0f);
                    data.AirFrom = new Vector4(new Vector3(data.Planet.X, data.Planet.Y, data.Planet.Z) - _airSeen.Middle, 0f);
                }
                context.UpdateSubresource(ref data, _constants);
                for (int n = 0; n < 3; n++)
                    context.PixelShader.SetShaderResource(30 + n, AirSee(n));
                if (ShelterFeed.MenuOpen())
                    AirStatus = wide + " by " + tall + " by " + deep + " sheets, " + (_airOver > 1 ? "worked out over " + _airOver + " frames" : "all of it each frame");
            }
            catch (Exception ex)
            {
                // The setting is left as the owner has it: the part is marked stopped, and is tried again later (see Faults).
                string then = Faults.Stop(Faults.AirGrid, ex);
                Plugin.Log("The air grid stopped (the air is walked on every line meanwhile). " + then + " " + ex);
                AirStatus = "stopped";
                AirRelease();
                data.AirCells = new Vector4(0f, 0f, 0f, data.AirCells.W);
                context.UpdateSubresource(ref data, _constants);
            }
        }

        private static Texture3D AirPicture(Device device, int wide, int tall, int deep, string name) => GpuMemory.Made(new Texture3D(device, new Texture3DDescription
        {
            Width = wide,
            Height = tall,
            Depth = deep,
            MipLevels = 1,
            Format = Format.R16G16B16A16_Float,
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
        }), name);

        private static RenderTargetView AirInto(Device device, Texture3D box, int sheet) => new RenderTargetView(device, box, new RenderTargetViewDescription
        {
            Format = Format.R16G16B16A16_Float,
            Dimension = RenderTargetViewDimension.Texture3D,
            Texture3D = new RenderTargetViewDescription.Texture3DResource { MipSlice = 0, FirstDepthSlice = sheet, DepthSliceCount = 1 },
        });

        // One grid's two pictures, and its sheets to draw into (their last three places are lent the flat ones: AirRun).
        private static RenderTargetView[][] AirMake(Device device, int wide, int tall, int deep, Texture3D[] box, ShaderResourceView[] see)
        {
            var sheets = new RenderTargetView[deep][];
            for (int k = 0; k < deep; k++)
                sheets[k] = new RenderTargetView[6];
            for (int n = 0; n < 2; n++)
            {
                box[n] = AirPicture(device, wide, tall, deep, "Sky.AirBox[]");
                see[n] = new ShaderResourceView(device, box[n]);
                for (int k = 0; k < deep; k++)
                    sheets[k][n] = AirInto(device, box[n], k);
            }

            return sheets;
        }

        /// <summary>
        /// This frame's work on the air grid. All of it, for this frame's camera; or, with "Air and haze" of the PERFORMANCE page below its top, so many of its sheets that it is done
        /// over two, three or four frames, in a second grid, while the last whole one is read where its own camera saw each place (AirPlace). Every frame so has the same work. The next one is made for the way
        /// the camera will look when it is read, by how it has been turning, and a little wider than the view. Where the view has all the same turned out of the one there is or is not in the one to come, after a jump, and
        /// while there is lightning, all of it is worked out at once. True: the grid is another camera's.
        /// </summary>
        private static bool AirWork(Device device, DeviceContext context, ref Constants data, int wide, int tall, int deep, bool flash)
        {
            var now = new AirCamera
            {
                Right = new Vector3(data.Right.X, data.Right.Y, data.Right.Z), Up = new Vector3(data.Up.X, data.Up.Y, data.Up.Z), Back = new Vector3(data.Back.X, data.Back.Y, data.Back.Z),
                Middle = new Vector3(data.Planet.X, data.Planet.Y, data.Planet.Z), LensX = data.Lens.X, LensY = data.Lens.Y,
            };
            int over = (int)PerfPage.Value(PerfPage.Air);
            bool cut = _airTurns > 0 && AirCut(ref now);
            if (cut)
                _airTurns = 0;
            AirWas[_airTurns++ % AirWas.Length] = now;
            if (over <= 1 && _airNextSheet != null && ++_airIdle > 1800)
                AirNextRelease();       // (its memory is let go of half a minute after it was last wanted)
            // (The next one is made for where the view was going when it was begun. A view that stopped or turned back meanwhile is not in it. It was read all the same, for one frame, and the sky at the
            // picture's edge flashed darker, by up to 28 % of its light. So it is only taken if it has this frame's view in it.)
            bool missed = _airMade > 0 && _airMade + (deep + over - 1) / Math.Max(over, 1) >= deep && !AirHolds(ref now, ref _airNext);
            if (over <= 1 || !_airFilled || cut || flash || _airFlashed || missed || !AirHolds(ref now, ref _airSeen))
            {
                // (Because the view has turned out of it, and with more turning to come: made for where that will be half way to the next one being done, or each of them would hold for one frame.)
                AirCamera seen = now;
                if (over > 1 && !cut && !flash)
                {
                    float frames = 0.5f * over;
                    do
                        seen = AirAhead(ref now, frames);
                    while (!AirHolds(ref now, ref seen) && (frames -= 0.5f) >= 0f);
                }

                AirSheets(context, ref data, seen, _airSheet, 0, deep, deep, flash);
                _airSeen = seen;
                _airFlashed = flash;
                _airMade = 0;
                _airOver = over > 1 && !cut && !flash ? over : 1;
                return _airOver > 1;
            }

            _airIdle = 0;
            if (_airNextSheet == null)
            {
                _airNextSheet = AirMake(device, wide, tall, deep, AirNext, AirNextView);
                for (int k = 0; k < deep; k++)
                    for (int n = 0; n < 2; n++)
                        _airNextSheet[k][3 + n] = _airSheet[k][3 + n];
                context.PixelShader.Set(_airFillShader);
            }

            if (_airMade <= 0)
                _airNext = AirAhead(ref now, 1.5f * (over - 1));
            int until = Math.Min(deep, Math.Max(_airMade, 0) + (deep + over - 1) / over);
            // (In a quick turn, where the grid that is read will not have the next frame's view in it any more, what is left of this one is done now: less than all of it then.)
            AirCamera then = AirAhead(ref now, 1f);
            then.LensX = now.LensX;
            then.LensY = now.LensY;
            if (!AirHolds(ref then, ref _airSeen) && AirHolds(ref then, ref _airNext) && AirHolds(ref now, ref _airNext))
                until = deep;
            AirSheets(context, ref data, _airNext, _airNextSheet, Math.Max(_airMade, 0), until, deep, false);
            _airMade = until;
            _airOver = over;
            if (until >= deep)
            {
                _airMade = 0;
                _airSeen = _airNext;
                RenderTargetView[][] sheets = _airSheet; _airSheet = _airNextSheet; _airNextSheet = sheets;
                for (int n = 0; n < 2; n++)
                {
                    Texture3D box = AirBox[n]; AirBox[n] = AirNext[n]; AirNext[n] = box;
                    ShaderResourceView see = AirBoxView[n]; AirBoxView[n] = AirNextView[n]; AirNextView[n] = see;
                }
            }

            return true;
        }

        // Sheets of the grid worked out one after the other, each from the one in front of it, for a camera that looks `seen`'s way from where this frame's stands.
        private static void AirSheets(DeviceContext context, ref Constants data, AirCamera seen, RenderTargetView[][] sheets, int from, int until, int deep, bool flash)
        {
            Constants fill = data;
            fill.Right = new Vector4(seen.Right, data.Right.W);
            fill.Up = new Vector4(seen.Up, data.Up.W);
            fill.Back = new Vector4(seen.Back, data.Back.W);
            fill.Lens.X = seen.LensX;
            fill.Lens.Y = seen.LensY;
            AirDone = until - from;
            for (int k = from; k < until; k++)
            {
                fill.AirCells = new Vector4(k, 0f, deep, data.AirCells.W);
                context.UpdateSubresource(ref fill, _constants);
                // The previous inputs become this draw's targets. Release them before switching.
                for (int n = 0; n < 3; n++)
                    context.PixelShader.SetShaderResource(33 + n, null);
                // (No flash: nothing is drawn of its light, and nothing read.)
                sheets[k][2] = flash ? _airFlashSheet[k] : null;
                sheets[k][5] = flash && k < deep - 1 ? AirFlashFlatTarget[k & 1] : null;
                context.OutputMerger.SetRenderTargets((DepthStencilView)null, sheets[k]);
                if (k > 0)
                    for (int n = 0; n < 3; n++)
                        context.PixelShader.SetShaderResource(33 + n, n < 2 ? AirFlatView[(k - 1) & 1][n] : flash ? AirFlashFlatView[(k - 1) & 1] : null);
                context.Draw(3, 0);
            }
        }

        // Whether the picture before this one was of another place or another view: turned by more than ten degrees at once, or gone much further than in the frame before.
        private static bool AirCut(ref AirCamera now)
        {
            AirCamera was = AirWas[(_airTurns - 1) % AirWas.Length];
            float went = Vector3.Distance(now.Middle, was.Middle), before = _airTurns > 1 ? Vector3.Distance(was.Middle, AirWas[(_airTurns - 2) % AirWas.Length].Middle) : 0f;
            return Vector3.Dot(now.Back, was.Back) < 0.985f || Vector3.Dot(now.Up, was.Up) < 0.985f || went > 20f + 3f * before;
        }

        // Whether a grid has the whole view in it, but for three hundredths of its width at a side.
        private static bool AirHolds(ref AirCamera now, ref AirCamera grid)
        {
            for (int corner = 0; corner < 4; corner++)
            {
                Vector3 line = now.Right * ((corner & 1) == 0 ? now.LensX : -now.LensX) + now.Up * ((corner & 2) == 0 ? now.LensY : -now.LensY) - now.Back;
                float ahead = -Vector3.Dot(line, grid.Back);
                if (ahead < 0.1f || Math.Abs(Vector3.Dot(line, grid.Right)) > 1.06f * grid.LensX * ahead || Math.Abs(Vector3.Dot(line, grid.Up)) > 1.06f * grid.LensY * ahead)
                    return false;
            }

            return true;
        }

        // The camera so many frames on, if it goes on turning as it has over the last few, and a twentieth wider than it is.
        private static AirCamera AirAhead(ref AirCamera now, float frames)
        {
            AirCamera ahead = now;
            ahead.LensX *= 1.05f;
            ahead.LensY *= 1.05f;
            int back = Math.Min(_airTurns, AirWas.Length) - 1;
            if (back < 1)
                return ahead;
            AirCamera was = AirWas[(_airTurns - 1 - back) % AirWas.Length];
            // (The turn between the two, as an axis and an angle: from how each of the three directions went. Small, so their cross products add up to twice the sine times the axis.)
            Vector3 turned = (Vector3.Cross(was.Right, now.Right) + Vector3.Cross(was.Up, now.Up) + Vector3.Cross(was.Back, now.Back)) * 0.5f;
            float sine = turned.Length();
            if (sine < 1e-6f)
                return ahead;
            float angle = Math.Min((float)Math.Asin(Math.Min(sine, 1f)) / back * frames, 0.35f);
            Vector3 axis = turned / sine;
            ahead.Right = TurnedAbout(now.Right, axis, angle);
            ahead.Up = TurnedAbout(now.Up, axis, angle);
            ahead.Back = TurnedAbout(now.Back, axis, angle);
            return ahead;
        }

        private static void Target(Device device, int wide, int tall, Format format, out Texture2D picture, out RenderTargetView target, out ShaderResourceView view)
        {
            picture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = wide,
                Height = tall,
                ArraySize = 1,
                MipLevels = 1,
                Format = format,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            }), "Sky.Target (render targets)");
            target = new RenderTargetView(device, picture);
            view = new ShaderResourceView(device, picture);
        }

        private static void ReleasePictures()
        {
            _skyLightReady = false;
            _shownReady = false;
            _shownView?.Dispose(); _shownTexture?.Dispose();
            _shownView = null; _shownTexture = null; _shownFilled = false;
            _hereSlot = 0;
            for (int n = 0; n < HereCopies.Length; n++)
            {
                Dispose(ref HereCopies[n]);
                Dispose(ref HereDone[n]);
                HereIssued[n] = 0;
            }
            _hereTicks = 0;
            _hereView?.Dispose(); _hereTarget?.Dispose(); _here?.Dispose();
            _rainMapView?.Dispose(); _rainMapTarget?.Dispose(); _rainMap?.Dispose();
            _rainMap = null; _rainMapTarget = null; _rainMapView = null;
            _rainMostView?.Dispose(); _rainMostTarget?.Dispose(); _rainMost?.Dispose();
            _rainMost = null; _rainMostTarget = null; _rainMostView = null;
            _hereAround = 0f;
            _here = null; _hereTarget = null; _hereView = null;
            _probeView?.Dispose(); _probeTarget?.Dispose(); _probe?.Dispose();
            _skyLightView?.Dispose(); _skyLightTarget?.Dispose(); _skyLight?.Dispose();
            _probe = null; _probeTarget = null; _probeView = null; _skyLight = null; _skyLightTarget = null; _skyLightView = null;
            ReleaseKept();

            _wide = _tall = _smallWide = _smallTall = 0;
            _keptGood = false;
        }

        private static void Release()
        {
            LightRelease();
            BodiesRelease();
            FlashGrid.Release();
            CloudDraw.Release();
            ReleasePictures();
            CloudMaps.Release();
            CloudShade.Release();
            Borders.Release();
            MoonCloudRelease();
            CloudCells.Clear();
            ConditionsCard.Release();
            TestBehindDone();
            RainDrops.Release();
            EdgeDrips.Release();
            Splashes.Release();
            VolumeRelease();
            ShapeRelease();
            Dispose(ref _shapeShader);
            Dispose(ref _blockShader);
            AirRelease();
            Dispose(ref _airFillShader);
            Dispose(ref _volShader);
            Dispose(ref _volCopyShader);
            Dispose(ref _softShader);
            Dispose(ref _rainShader);
            Dispose(ref _rainDustShader);
            Dispose(ref _rainMostShader);
            Dispose(ref _rainMapShader);
            Dispose(ref _hereShader);
            Dispose(ref _probeShader);
            Dispose(ref _gatherShader);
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
            Dispose(ref _peakView);
            Dispose(ref _peakTex);
            Dispose(ref _nearView);
            Dispose(ref _near);
            FallShadow.Release();
            Dispose(ref _keptView);
            Dispose(ref _kept);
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
                Forget();
                ClearFaults();
                _puffMaking = null;     // (eight megabytes, which an unloaded copy of the plugin would keep for good)
            }
        }

        /// <summary>On unload: leaves for the next copy of the plugin how far the cloud's lumps have drifted, so they do not jump back at a hot reload (ReloadRecord.cs).</summary>
        internal static void Leave()
        {
            ReloadRecord.Leave("sky drift", _drift);
        }

        /// <summary>On load: takes up what the copy before left.</summary>
        internal static void Arrive()
        {
            if (ReloadRecord.Take("sky drift", true) is double drift && drift >= 0.0 && drift < 64.0)
                _drift = drift;
        }

        /// <summary>Forgets that any of the drawing's parts ever stopped: on unload, and when the world is left (WeatherMap.Update).</summary>
        internal static void ClearFaults()
        {
            Faults.Clear(Faults.Clouds);
            Faults.Clear(Faults.SunShadow);
            Faults.Clear(Faults.LightVolume);
            Faults.Clear(Faults.AirGrid);
            Faults.Clear(Faults.NewClouds);
            Faults.Clear(Faults.Drops);
            Faults.Clear(Faults.EdgeDrips);
            Faults.Clear(Faults.Splashes);
            Faults.Clear(Faults.NearRays);
            Faults.Clear(Faults.CloudMap);
        }

        // Lets go of everything made on the graphics card, and of what is remembered of the weather map, so that the
        // drawing sets itself up again from nothing.
        private static void Forget()
        {
            Release();
            _version = -1;
            _anyMap = false;
            _slid = 1f;
            _shadeVersion = -1;
        }

        private static void Dispose<T>(ref T thing) where T : class, IDisposable
        {
            T old = thing;
            thing = null;
            try { old?.Dispose(); } catch { }
        }
    }
}
