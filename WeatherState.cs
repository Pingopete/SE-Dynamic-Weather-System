using System;
using Sandbox.Game.Entities;
using Sandbox.Game.GameSystems;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using VRage.Game;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The inputs that drive the layer: how hard it is coming down, what it is, and the air it
    /// travels in. Set from the Alt+W menu and chat commands; the "auto" switches hand a value
    /// over to the game's weather (for now only loosely; a fuller weather model comes later).
    ///
    /// Everything that collects material works from one vector, the flow: the velocity of the
    /// particles as seen from the surface.
    ///     flow = wind velocity + fall velocity - the object's own velocity
    /// </summary>
    internal static partial class WeatherState
    {
        public const int TypeSnow = 0;
        public const int TypeDust = 1;
        public const int TypeRain = 2;

        // ---- set by hand ---------------------------------------------------------------------------------------

        /// <summary>Storm strength, 0 to 1. 0 means nothing new arrives and what is there fades.</summary>
        public static float Intensity;

        public static int Type = TypeRain;

        /// <summary>When true the wind direction comes from the game's weather; otherwise from <see cref="WindAngle"/>.</summary>
        public static bool WindDirectionAuto = true;

        /// <summary>Heading the wind blows towards, in degrees around the up axis, 0 to 360.</summary>
        public static float WindAngle = 232.4999f;

        /// <summary>When true the wind speed comes from the game's weather; otherwise from <see cref="WindSpeed"/>.</summary>
        public static bool WindSpeedAuto = true;

        /// <summary>Wind speed in m/s when set by hand.</summary>
        public static float WindSpeed = 19.8693f;

        /// <summary>How fast the particles fall in still air, m/s. Roughly 1.5 for snow, 8 for rain, under 1 for dust.</summary>
        public static float FallSpeed = 3.0065f;

        /// <summary>
        /// When true the fall speed is worked out: the material's usual terminal speed on Earth, scaled for
        /// this planet's gravity and air (see <see cref="AutoFallSpeed"/>). Otherwise <see cref="FallSpeed"/> is used.
        /// </summary>
        public static bool FallSpeedAuto = true;

        /// <summary>Seconds for a surface facing straight into a full-strength fall to become fully covered.</summary>
        public static float BuildSeconds = 59.3357f;

        /// <summary>Seconds for a fully covered surface to clear once nothing new arrives.</summary>
        public static float FadeSeconds = 120f;

        /// <summary>Amount of loose speckle on sides that are not collecting, 0 to 1.</summary>
        public static float Scatter = 0.3885f;

        /// <summary>How far in front of a surface the sealed-room test looks, in grid cells.</summary>
        public static float Probe = 0.3882f;

        /// <summary>Rain: size of the drops. 1 is the normal size.</summary>
        public static float RainDropSize = 0.5816f;

        /// <summary>Rain on windows: how many times larger than ever the drops of the nearest, the middle and the furthest set of water maps are (DropSim.PlanOf). 1 is as they are by themselves.</summary>
        public static float RainDropNear = 1f, RainDropMiddle = 1f, RainDropFar = 1f;

        /// <summary>And over how much of a set's reach its drops give way to those of the next, from its edge inwards (DropSim.Blends).</summary>
        public static float RainDropBlend = 0.6f;

        /// <summary>
        /// Rain: how strongly a surface holds on to drops. Every drop's speed is divided by it, and a drop
        /// needs that much more push to start moving at all. 1 is normal; higher is stickier and slower.
        /// </summary>
        public static float RainFriction = 1.1222f;

        /// <summary>Rain: how much a running drop's heading drifts from side to side. 1 is normal, 0 runs them dead straight.</summary>
        public static float RainWander = 0.3835f;

        /// <summary>Rain: how uneven a running drop's speed is, from drop to drop and over one drop's run. 1 is normal, 0 is even.</summary>
        public static float RainVary = 1.1005f;

        /// <summary>Rain: how far apart the smallest and largest drops are. 0 = all much alike (up to 3 mm), 2 = very unlike (up to 9 mm).</summary>
        public static float RainSpread = 0.4583f;

        /// <summary>Rain: how much harder small drops hold on than large ones. 1 is normal; 0 lets every drop go as easily as the largest; 2 pins small drops hard.</summary>
        public static float RainSmallGrip = 1.7247f;

        /// <summary>Rain: how sharply a running drop's path kinks. 1 is normal, 0 leaves only the smooth wander.</summary>
        public static float RainJag = 0.3426f;

        /// <summary>Rain: read which way nearby surfaces really face from the block models, so drops on slanted glass are driven along it.</summary>
        public static bool RainDetailedSurfaces = true;

        /// <summary>Rain: how many drops a fully wet surface carries. 1 is normal, 0 leaves only the wet sheen.</summary>
        public static float RainDropAmount = 15f;

        /// <summary>Rain: take the drop amount from the storm's intensity instead of the hand-set value.</summary>
        public static bool RainDropAmountAuto = true;

        /// <summary>Rain: how far a drop on glass bends the view through it. 1 is normal, 0 turns the bending off.</summary>
        public static float RainBend = 1.139f;

        /// <summary>Rain: how hard air moving across a surface pushes the drops on it. 1 is the realistic amount, 0 leaves gravity alone.</summary>
        public static float RainWindPush = 1f;

        /// <summary>
        /// The air speed across a surface, m/s, at which rain on it reaches its peak movement: the surface
        /// fully streaked. Everything wind does to drops is worked out against this one speed, so
        /// halving it makes the whole progression from sitting drops to streaks happen at half the speed.
        /// </summary>
        public static float RainPeakWind = 100f;

        /// <summary>What air speeds are multiplied by before they act on drops: the rules are tuned for a peak at 50 m/s.</summary>
        public static float AirScale => 50f / Math.Max(RainPeakWind, 5f);

        /// <summary>Rain on glass: how misted the pane is between drops, 0 to 1. Mist dims and blurs the view; drops and their trails are clear windows through it.</summary>
        public static float RainMist = 0.6574f;

        /// <summary>Rain: strength of the thin film of water that runs over a wet surface and warps what is seen through glass. 1 is normal, 0 turns it off.</summary>
        public static float RainFilm = 0f;

        /// <summary>Rain on glass: fine, rough distortion over the whole wet pane, like frosted glass. 0 to 1.</summary>
        public static float RainFrost = 0.1346f;

        /// <summary>Rain on glass: seconds for frost to build from bare to full in the heaviest rain at a rain rate of 1.</summary>
        public static float RainFrostSeconds = 9.4892f;

        /// <summary>Rain: draw drops on glass only. Other surfaces keep the wet look but skip the drops, which is cheaper.</summary>
        /// <summary>How well frost on glass holds against wind: the air speed that strips it is multiplied by this. 1 = normal.</summary>
        public static float RainFrostHold = 3.948f;

        public static bool RainGlassOnly = true;

        // ---- the planet-wide weather model (WeatherMap.cs) and how its map is shown (Sky.cs) ----
        public static bool SkyModel = true;
        public static bool HideStock = true;        // the game's own clouds and weather put out of sight (StockWeather.cs)
        public static float WindSpeedSteady;        // regional wind carrying the gust pattern, m/s
        internal static float WindGain { get; private set; }
        public static float WindSpeedLocal => WindSpeedSteady * (1f + WindGain);

        /// <summary>That, without its gusts, down on the ground under the camera however high over it the camera flies: what the wet on things goes by (FallShadow, Lasting).</summary>
        public static float WindSpeedLand => _windLand * (1f + WindGain);
        private static float _windLand;
        public static float Gustiness = 1.5559f;         // how gusty the wind near the camera is (0 = steady)
        public static float SmallGusts = 1f;            // how strong the smallest gusts are, pockets some ten metres wide that ride on the larger ones (0 = none)
        public static float GrassBend = 1.0164f;         // how far the wind lays the grass over
        public static float SkySpeed = 1f;        // planet time against the player's (1: the weather goes at its real pace, on a planet of any size)
        public static float WeatherDepth = 1f;      // how many times as deep as suits the planet its weather is (1: the planet's own depth, PlanetFactors.OwnDepth)
        public static int SkyShow;                  // 0 cloud; 1 ground wetness, 2 warmth, 3 humidity, 4 wind, 5 lift, 6 height; from 7 on the conditions (ConditionViews.All)
        public static bool SkyDrive = true;         // the model sets the storm strength and the wind where the camera is
        public static float IntensityHand;          // the strength set by hand, kept while the model has it
        private static bool _driving, _rainDriving;
        public static bool TypeAuto = true;         // what falls (rain or snow) goes by how cold it is where the camera is; off, it is the material picked by hand
        public static bool IntensityAuto = true;    // the strength comes from the rain where the camera is (while the model drives the weather here); off, it is as set by hand
        public static bool BuildAuto = true, FadeAuto = true;      // how fast surfaces get covered and clear again goes by the weather; off, as set by hand
        public static float LightningColour = 2f;       // how much of its own colour a flash has (0 = white, 1 = as lightning is, to 2 for more)
        public static float LightningGround = 0.567f;       // how much light a flash throws on the ground and what stands on it (a scale; 0 = none)
        public static float LightningReach = 1.3561f;        // how readily convection makes lightning (1 = only tall, hard-rising towers; higher lets lower and gentler ones)
        // Thunder made from each flash's own shape (ThunderSynth), not the game's recording; and how it is to sound.
        public static bool ThunderMade = true, ThunderHeadphones = true;
        public static float ThunderCrack = 1f, ThunderPeals = 1.0042f, ThunderWidth = 1.3557f;
        public static float LightningFar = 1f;             // how bright the lightning of storms a long way off is on their cloud (0: only the storms round about have any)
        public static float LightningLength = 0.6008f;       // how long flashes go on (a scale on the usual: 1 = a few tenths of a second)
        public static float LightningAcross = 0.4062f;     // of the flashes that do not come to ground, the share seen as a channel running across under the cloud
        public static float LightningBolts = 0.0569f;     // the share of flashes that come to ground as a bolt (the rest stay in the cloud)
        public static float Lightning = 2.8349f, LightningLight = 0.9294f, ThunderVolume = 2f;     // lightning: how often (a scale on what the weather gives; 0 = none), how bright, and how loud its thunder
        public static float AirStepsFar = 64f;      // how many steps the air beyond the nearest stretch is walked in
        public static volatile int WindMap;             // session only: 1 ground speed, 2 loose snow lifted
        public static float SunGlare = 1f;
        public static float SunBrightness = 1f;
        public static float SunSpread = 1f;
        public static float SunRays = 0.65f;
        public static float SilverLining = 1f;
        public static float SilverSpread = 1f;
        public static float SnowDriftFlakes = 1f;
        public static float SnowDriftFall = 1f;
        public static float SnowDriftLife = 1f;
        public static float SnowDriftGrowth = 20f;
        public static float SnowDriftFollow = 50f;
        public static float PlumeSize = 1f;
        public static float PlumeTail = 1f;
        public static float PlumeHeightOffset = 0f;
        public static float HorizonPlumeKm = 0f;
        public static float LocalShadowRange = 120f;
        public static float CloudInterior = 1f;
        public static float SnowFlakeBright = 1f;
        public static float SnowSparkle = 1f;
        public static float SnowVolume = 0.4f;
        public static float RainVolume = 0.6368f;      // light and heavy rain around the camera
        public static float LocalRainVolume = 0.6f;   // drops reaching the character
        public static float InteriorRainVolume = 1f;  // the same rain heard from under cover, times the above
        public static float InteriorRainGusts = 1f;   // how much it swells and sinks with the gusts at the character, the smallest of them above all (0 = even)
        public static int InteriorRainSound = 0;      // which recording of it: 0 with the echo of a large room, 1 the same without, 2 another dry one (LocalWeatherSound.InsideNames)
        public static float IndoorRainNear = 1f;       // how much the rain heard from under cover goes by how near the open is (RainNear; 0 = the same wherever there is cover)
        public static float RainSoundDirection = 1f;  // how far a passing sheet of rain is heard from its own side (0 = as recorded)
        public static float WindVolume = 0.6f;      // how loud the wind is (0 = no wind sound)

        /// <summary>The strength to save: the one set by hand, whoever has it just now.</summary>
        public static float IntensityToSave => _rainDriving ? IntensityHand : Intensity;

        /// <summary>
        /// Seconds for a surface facing straight into a full-strength fall to become fully covered.
        /// How hard it is falling already counts in what arrives (lighter rain takes longer in
        /// proportion), so left to the weather this is one figure: a downpour soaks a bare
        /// surface in about twenty seconds. This is the rain's and the snow's, which are what lands
        /// on the ground; for any one of the materials, <see cref="BuildOf"/>.
        /// </summary>
        public static float BuildNow => BuildOf(Materials.Rain);

        /// <summary>The same for one material: its own figure, left to the weather.</summary>
        public static float BuildOf(Material material) => BuildAuto ? material.BuildSeconds : BuildSeconds;

        /// <summary>
        /// Seconds for a fully covered surface to clear once nothing new arrives. Left to the
        /// weather: about a quarter of an hour in still air under an overcast sky, and sooner the
        /// more wind there is to carry the water off and the more sun gets through to it (a third
        /// of that in a stiff breeze under a clear sky).
        /// </summary>
        public static float DryingNow => FadeAuto
            ? 900f / (1f + MathHelper.Clamp(WindSpeedSteady / 10f, 0f, 2f) + 1.2f * (1f - MathHelper.Clamp(Overcast, 0f, 1f)))
            : FadeSeconds;

        /// <summary>
        /// The same for what one material has left, whichever of them is falling now. Rain: the drying above. Snow, left to
        /// the weather: as long as snow lasts on ground as warm as it is here (Land.SnowLasts), which is hours on warm
        /// ground and weeks on frozen, counted on the planet's clock; so snow on a ship parked in the cold stays on it.
        /// </summary>
        public static float FadeOf(Material material) => FadeAuto && material.Melts && WeatherMap.HereValid
            ? Math.Max(Land.SnowLasts(WeatherMap.HereWarmth) / Math.Max(SpeedNow, 1e-4f), DryingNow)
            : DryingNow;

        /// <summary>
        /// How fast rain takes snow and dust off what it lands on, as a scale: 1 is as each material's entry in the table
        /// has it (snow goes twice as fast as the same rain wets the surface), 0 leaves them to melt and thin away by
        /// themselves.
        /// </summary>
        public static float RainWashes = 1f;

        /// <summary>How much of the dust the wind carries is left lying on the ground, as a scale on what the weather gives: 1 is as worked out, 0 none. (Dust that is made to fall by hand is not scaled by it.)</summary>
        public static float GroundDust = 1f;

        /// <summary>
        /// How much of what is coming down where the camera is is this material, 0 to 1. Near freezing, where what falls is
        /// left to the temperature, some rain and some snow by the ground's own rule (SnowShare, WeatherState.Mix.cs); otherwise,
        /// and always for a material picked by hand, all of the material in use and none of the rest.
        /// </summary>
        public static float ShareOf(Material material) => !Mixes ? (material == Materials.Now ? 1f : 0f)
            : material == Materials.Snow ? SnowShare : material == Materials.Rain ? 1f - SnowShare : 0f;

        /// <summary>The same where a surface is this warm, which is not always as warm as it is where the camera is.</summary>
        public static float ShareAt(Material material, float warmth) => !Mixes ? ShareOf(material)
            : material == Materials.Snow ? Land.Cold(warmth) : material == Materials.Rain ? 1f - Land.Cold(warmth) : 0f;

        /// <summary>How fast a material falls here in still air, m/s: as set by hand, or worked out for this planet's gravity and air.</summary>
        public static float FallOf(Material material) => (FallSpeedAuto ? AutoFallSpeed(material.Number, Gravity, AirDensity) : Math.Max(0f, FallSpeed)) * (material == Materials.Rain ? DropPace : 1f);

        /// <summary>
        /// How large the drops are that come down here, against the setting (RainDropSize): the new weather's drizzle has fine drops,
        /// its showers large ones (CloudFalls.Drops). It changes over a few seconds, and stays as it was when the rain is over, for
        /// the drops that are still about.
        /// </summary>
        public static float DropKind = 1f;

        /// <summary>The size of drops in use: the setting, times the kind of rain. Whoever draws drops goes by this.</summary>
        public static float DropSizeNow => RainDropSize * DropKind;

        // Small drops fall slower: a drizzle's about half as fast as a shower's.
        private static float DropPace => DropKind == 1f ? 1f : (float)Math.Pow(DropKind, 0.8);

        // The edge of a storm's cold air going over, as a wind of its own along the ground, m/s: it comes and goes over three seconds.
        private static Vector3 _coldAir;

        // Ten times a second, after the cells have been asked about this place: the size of the drops and the cold air. (`jumped`: the camera has been put somewhere else. There nothing comes little by little.)
        private static void FollowNewWeather(bool jumped = false)
        {
            Sky.HereNew here = Sky.NewestHere;
            if (here == null)
            {
                _coldAir = Vector3.Zero;
                return;
            }

            if (here.Drops > 0f)
                ToldKind.Tell(jumped || !ToldKind.Known ? here.Drops : ToldKind.Last + (here.Drops - ToldKind.Last) * 0.05f);
            // (Eight metres a second under a storm of the stock planet's, and by the root of how high they get elsewhere: it has fallen that far. It lies along the ground, a few hundred metres deep.)
            float depth = Resolved.Now.Planet.AirDepth, over = MathHelper.Clamp(1.5f - _overGround / (570f * depth), 0f, 1f);
            _coldAir += (here.OutflowWay * (here.Outflow * over * 8f * (float)Math.Sqrt(depth)) - _coldAir) * (jumped ? 1f : 0.033f);
        }

        /// <summary>How a material goes past anything standing still: wind plus its fall, world axes, m/s. (<see cref="GroundFlow"/> is this for the material in use.)</summary>
        public static Vector3 FlowOf(Material material) => WindDirection * WindSpeedNow - Up * FallOf(material);

        /// <summary>What a white surface square on to the sun reads in the game's picture, from the game's own sun (FrameFeed). Cloud and air are both lit by it.</summary>
        public static VRageMath.Vector3 SunGives = new VRageMath.Vector3(16f, 16f, 16f);
        public static string SunStatus = "the game's sun has not been read yet.";

        public static float StepNear = 20f;         // the length of a step of the walk through the cloud right by the camera, metres
        public static float StepFar = 3000f, StepFarAt = 150000f;     // the length of a step at the far distance, and that distance, metres: steps grow evenly from the one to the other
        public static float RainStreakLength = 0.1f, RainStreakSpeed = 1f, RainStreakWidth = 3.241f, RainStreakShow = 1.6085f;     // scales on the falling drops: how long a streak is, how fast they go by, how thick, how strongly they show
        public static float RainStreakBend = 7.2366f;    // how far a falling drop bends the view behind it (0 = not at all)
        public static float RainStreaksNow;         // how many there are just now (1 = a drop to every place, up to 3)
        public static float RainStreakLamp = 1f;       // rain seen falling close to the camera: how strongly lamps light the drops (a scale on what is worked out; 0 = not at all)
        public static float RainStreaks = 3.9676f, RainStreakLight = 0.0807f;     // rain seen falling close to the camera: how many drops, and how brightly they show
        public static bool IndoorsHere;             // the camera is in a sealed room
        // Snow has its own of everything rain has that it also goes by: so one can be set up without undoing the other.
        public static float SnowDrift = 0f;         // snow blown along the ground: how much of it (0 = none)
        public static float SnowDriftHeight = 5f;   // how deep the layer of it is, metres, in a middling gust
        public static float SnowBright = 8f;      // how bright snow on the ground is: the game's own and what is laid over it (1 = the game's own colour for it)
        public static float SnowLightOurs = 0f, SnowLightPlanet = 0f, SnowLightSparkle = 0f;     // light in lying snow (SnowLight.hlsli): how much of it in the snow we lay and in the planet's own, and how strongly crystals on both glint (0 = none)
        public static float SnowDriftBright = 1f;   // how bright blown snow is, as a scale
        public static float SnowDriftWhite = 0.6f;  // how much of the diffuse sky colour to neutralise
        public static float SnowDriftLikely = 1f;   // how readily a given wind near the ground lifts snow: a scale on that wind as it is counted for this (1 = as it is)
        public static float SnowDriftFar = 300f;    // how far from the camera it is drawn, metres
        public static float SnowDriftWind = 7f;     // the wind near the ground it begins at, m/s
        public static float FarRedden = 0.1877f;       // how much far cloud and rain are reddened by the air they are seen through (1 = all that the air does)
        public static float PlanetSky = 1f;         // how much of the planet's own sky our air takes: its colours, thickness and height as its author wrote them (1 = all, 0 = the Earth-like planet's everywhere)
        public static float SnowFlakes = 0.7323f;        // how many flakes are seen falling close by, where it snows hardest (the rain's is RainStreaks)
        public static float SnowFlakeSize = 1f;     // how big a flake is drawn, as a scale
        public static float SnowFlakeGrow = 1f;     // how much bigger far flakes are drawn than they are
        public static float SnowFlakeFar = 85.637f;    // how far off flakes are drawn, metres
        public static float SnowFlakeSpeed = 1f;    // how fast flakes are seen to go by, as a scale
        public static float SnowFlakeShow = 1f;     // how solid a flake is
        public static float SnowFlakeLamp = 4f;     // how strongly lamps light flakes
        public static float SnowSharp = 3f;         // falling snow seen from a distance: how sharp its edge is
        public static float SnowDetail = 0.8f;      // how much of it falls in cores with gaps between
        public static float SnowRipple = 1f;      // how much the gusts show in it
        public static float SnowFallSpeed = 1.5f;   // how fast snow falls, m/s (rain falls at 8): sets how far a curtain of snow is left behind its cloud
        public static float SnowDensity = 3f;       // how many times as thick falling snow is to look through as rain falling as hard
        public static float RainSoften = 0.3018f;        // how much rain far off is made soft, to be rid of its grain (0 = not at all)
        public static float PrecipDetail = 0.6779f;    // how much rain falls in cores with gaps between, under the one cloud (0 = evenly)
        public static float RainHere;               // how hard it is raining where the camera is, as drawn, 0 to 1
        public static float PrecipSharp = 15.4933f, PrecipRipple = 0.514f;        // falling rain seen from a distance: how sharp its edge is, and how much the gusts show in it
        public static bool PrecipSlantAuto = true;      // the rain's slant worked out from how the wind slackens towards the ground, not set by hand
        public static float PrecipDensity = 10f, PrecipSlant = 0.4573f;     // falling rain seen from a distance: how thick it is in the air (0 = not drawn), and how much of the wind slants it
        public static bool StarFade = true;         // stars and the far sky fade out when something bright is in view, or behind lit air and cloud

        // The record of light (LightRecord.cs): one table of light thrown about many times, that air, haze, rain, cloud and the sky's light on the world all read.
        public static bool LightRecord = true;      // off: the sums as they were before it
        public static float DuskLength = 3f;        // how many times longer the dusk is than in life
        public static float DuskBright = 1f;        // by how much the light of a low sun and of the dusk is raised (0 = not at all, as in life)
        public static float DuskColour = 1.25f;     // how strong the colours of a low sun and of the dusk are (1 = as in life, 0 = grey)
        public static float DuskPurple = 1f;        // how much thin haze there is high up, which is what turns the dusk purple after the sun is down (0 = none)
        public static float CloudSkyLight = 0.36f;   // how strongly the sky lights the cloud while the sun's light gets to it: its tops and sides by day and at sunset; after sunset and at night under a fifth of it (Sky.NightOnCloud, Sky.SunOnCloud). In the file: cloudSkyLevel (cloudSkyLight before 21 December 2026, one strength for day and night)
        public static float CloudSkyColour = 0.8f;  // how much of the sky's colour that light has (0 = white, 1 = all of it)
        public static float CloudGroundLight = 0.2f;    // how strongly the ground's light lights the cloud's underside
        public static bool CloudLetsDown = true;    // air, haze, rain and snow under cloud are lit by what the cloud lets down, and not by a clear sky's light made less
        public static float GreyUnderCloud = 0.85f;     // how grey that light is (0 = the colour the sums give it, 1 = no colour at all by day)
        public static float BrightUnderCloud = 1f;      // how bright it is (1 = as in life)
        /// <summary>How strongly planets and moons in the sky light what is here (x): 1 is as much as they really send. 0: not at all, and the game has its own way.</summary>
        public static float PlanetShine = 1f;
        public static float StarBright = 1f;            // the light of the stars at night, times the plugin's own measure of it (MoonLight.cs)
        public static float StarBlue = 0.5f;            // and how blue it is
        public static float MoonBright = 1f;            // the light of planets and moons at night, times the plugin's own measure of it
        // The sky's fill on cloud (CloudSkyFill.hlsl): the sky's light in the parts of the cloud the sun's light is kept off, shaded sides, hollows and creases.
        public static float SkyFillCloud = 1f;          // how strong it is there (0 = none, 1 = as it falls; what is over 1 goes evenly into hollows and creases too); sunlit crowns are not changed
        // Light in cloud: how much of it is scattered on inside, and how deep it goes before it fails (CloudSkyFill.hlsl); how much brighter thin cloud is towards the sun;
        // and how bright cloud is at night. Each 1 as built in, as those that follow.
        public static float CloudScatter = 1f, CloudScatterDepth = 1f, CloudGlow = 1f, CloudNight = 1f;
        // Light off ground and walls and how strong its colours are; the colours of all soft light on the world; the shade in corners in the open; haze towards the sun.
        public static float BounceLight = 1f, BounceColour = 1f, ShadeColour = 1f, CornerShade = 1f, HazeGlow = 1f;
        public static bool SkyFillLooks = true;         // found by short looks toward the sky (dearer, more shape); off: by how deep a place is in the cloud (cheaper)

        public static float CloudAmbientColour = 0.6444f;    // how much of their colour the light of the sky and of the ground give the cloud (0 white, 1 as they are)
        public static bool OwnAir = true;           // the air (sky colour, haze, shafts of light) is drawn by us and the game's own is left out
        public static bool TintGameSun = true;      // the game's own sunlight on the world is given the colour our air gives the sun where the camera is
        public static float AirBright = 1.55f;         // how bright our air is, as a multiple of what the game's sun gives it (1 = as lit by that sun)
        public static float AirMist = 9.7353f;           // mist close to the ground: what shafts of light past ships and ridges show up in
        public static float AirDepth = 3109.218f;       // the height over which the air thins to about a third
        public static float AirHorizon = 12f;        // how much less the air counts looked straight through than looked along: pushes haze out to the horizon (1 = the same)
        public static float AirMistHeight = 785.4349f;  // the height over the low ground over which the mist thins to about a third, metres
        public static float AirMistSharp = 1.3356f;      // how sharply the haze near the ground falls off with height: 1 steadily, more = even up to its height and then gone, less = a long thin tail
        public static float AirMistContrast = 5f;   // how much humidity counts for where the haze near the ground is: 0 the same everywhere, more = only in the most humid places
        public static float AirMistPatchy = 1f;          // extra, not from the weather model: how much noise gathers the haze near the ground into slowly drifting banks (0 = none, the model's humidity alone)
        public static bool AirGrid = true;              // the air is worked out once a frame for a coarse grid that fills the view, and read from it (off: walked on every line, as before)
        public static float AirGridWide = 320f;         // how many places across the screen that grid has
        public static float AirGridSheets = 128f;        // and how many sheets going away from the camera
        public static bool GroundShadowFromVolume = true;   // cloud shadow on the ground is read from the light volume (off: worked out for itself, finer and far dearer)
        public static bool TrustKeptStill = true;       // with the camera still, the kept cloud is not pulled in to what this frame's few lines of sight found (off: it always is; thin far cloud comes and goes at a large draw scale)
        public static bool SteadyJoin = true;           // each cell of the small picture is joined into the kept one from where its line of sight really went this frame (off: from the middle of its block, as it was: the cloud bobs at a large draw scale)
        public static float OutlineSoftness = 1f;       // how much of the smoothing of the cloud's outline is taken (0 none, 1 all of it, over 1 wider as well)
        public static float OutlineSharpness = 0.4565f;      // how much firmer the smoothed outline of the cloud is drawn (0: as soft as it comes, a block wide)
        public static bool SmoothThinOutlines = false;   // and the outline of thin cloud, and of cloud in front of other cloud (off: only where a thick cloud meets sky or ground)
        public static bool SmoothOutlines = true;       // the outline of the cloud is smoothed as it is laid over the world, where the walk goes through one pixel in many (off: drawn in squares the size of a block)
        public static float PixelShare = 0f;            // how far, in pixels of the screen, a walked pixel's answer is shared with the pixels beside it as the picture is built up (0: not at all)
        // ---- the new weather system (the whole of it: model, cells, cloud, rain, lightning). New settings all, so that no old value comes in under a new meaning. ----
        public static float WxCellSize = 1f;           // how large the cells of rising air are, against what is real for the depth of the weather
        public static float WxCloudSolid = 1f;         // how thick the cloud is: how soon light is lost in it
        public static float WxHighSolid = 1f;          // and the ice cloud high up, on top of that
        public static float WxCellLife = 1f;           // how long they live, the same
        public static float WxCloudBright = 0.88f;        // how bright the cloud is, against a white thing lit by the same sun (the old cloud's brightness was set for the old cloud, and is not used)
        public static float WxUnderlight = 1f;         // how much of the light from the sky and from the ground reaches it, against what is real
        public static bool WxEdges = true;             // the noise that makes the edges of the cloud: off, the bare shape is seen (what each kind of edge is like: CloudLooks)
        public static float FlatFarCloud = 1f;         // both ends of the fade from whole cells to even cloud, as shares of the planet's radius
        public static bool WxShowLooks;                // the cloud coloured by which look it has

        public static bool LightVolume = true;          // cloud shadow is worked out once, into a grid all round the camera, and read from there by the cloud, the air and the rain (off: each works out its own, as before)
        public static float LightVolSide = 384f;        // how many cells across that grid is
        public static float LightVolLevels = 64f;       // how many levels it has, from the cloud base to the top of the weather
        public static float LightVolFrames = 54.3852f;        // over how many frames all of it is worked out afresh
        public static bool CloudSunShadow = true;       // cloud shadow goes into the game's own sunlight (SunShadow.cs); off, it is laid over the finished picture
        public static float CloudOvercast = 1f;       // how much thick cloud overhead dims the light of the sky on everything near

        /// <summary>How much cloud is overhead, 0 to 1, eased. And what the game's sky light is multiplied by for it (render thread reads this).</summary>
        public static float Overcast;
        public static float AmbientDim = 1f;
        public static string OvercastStatus = "Overhead: not known yet.";
        public static bool MoonShadows = true;          // at night a planet or a moon in the sky throws shadows (MoonShadow.cs)
        public static float MoonShadowStrength = 1f;    // how dark they are: 1 none of its light is left in them
        public static float MoonShadowSharpness = 1f;   // how crisp their edges are, 0 to 2 (MoonShadow.Sharpness)
        public static float LightningShadows = 1f;      // how dark the shadows of a bolt of lightning outside the cloud are (BoltShadow.cs); 0: none of it is worked out
        public static float CloudGroundShadow = 1f;   // how dark cloud shadow on the ground is
        public static float CloudRays = 1.4681f;         // shafts of light and shadow in the air under the cloud
        public static float CloudHaze = 2.0742f;         // how much the air between pales far cloud
        public static float CloudSunset = 4f;       // how strongly the air reddens low sunlight (1 = clean air)
        public static float SunsetWorld = 0.02f;       // the size of world low sunlight is worked out for, in Earths: sets how wide the band of colour at the edge of night is

        // The new drawing of the cloud (near-far-plan.md section 7; CloudDraw.cs): rays of this frame near by, the planet's map far off.
        public static bool CloudDrawNew = false;    // on: the cloud is drawn the new way (on trial, off by itself; SETTINGS page, Drawing of the cloud)
        public static float DrawDetail = 1f;        // how much work the new way may do, in proportion: 1 = what today's draw scale 8 takes beside a cloud
        public static float DrawSlide = 1f;         // how near the map comes: 1 = where a piece of cloud would slide a pixel between two photographs; more: nearer
        public static float DrawFixed = 0f;         // the change at this distance instead, km (0: by itself, by how fast each piece slides)
        public static int DrawShow = 0;             // 0 the cloud; 1 who draws (near blue, map orange); 2 near borders of photographs: what the map and the near rays both have (green), the photograph's share of it (red), how much far cloud shows (blue); 3 the far cloud alone; 4 the map off; 5 no new photographs
        public static float CloudScale = 5.7879f;        // the walk is done on a picture this many times smaller each way
        public static float CloudFrames = 1f;      // frames the kept picture is built up over
        public static float SkySteps = 128f;         // steps along each line of sight through the cloud

        /// <summary>The share of the rain that gets round as fine spray to surfaces it does not fall on directly. See DropSim.Exposure.</summary>
        public static float RainLee = 0.1856f;

        /// <summary>Anything with a block somewhere above it is kept out of the weather, airtight room or not.</summary>
        public static bool RoofShelter = true;

        /// <summary>How strongly drops on glass glint from the suit light and nearby lamps. 0 = off. See Lights.cs.</summary>
        public static float RainGlint = 5f;

        /// <summary>Rain on the helmet visor in first person. See Visor.cs.</summary>
        public static bool RainVisor = true;

        /// <summary>How much rain the visor gets against everything else: 1 = normal, 0 = none.</summary>
        public static float RainVisorAmount = 5f;
        public static float VisorIce = 1.2904f;          // how much ice grows on the visor in the cold, as a scale on what the cold and the damp give (0 = none)
        public static float VisorIceSeconds = 60f;
        public static float VisorSnow = 3f;         // how much snow lands on the visor, as a scale (0 = none)
        public static float VisorSnowDeep = 2.1964f;     // how thickly each flake lies where it lands on the visor, as a scale
        public static float VisorSnowSize = 0.5711f;     // how big its flakes are, as a scale
        public static float VisorSnowSharp = 1f;  // how much of a flake is its solid white middle: 0 a soft round blur, 1 a small sharp spot
        public static float VisorSnowMelt = 600f;    // seconds a flake on the visor lasts, at freezing
        // Ice on glass (Ice.cs), the visor and panes alike.
        public static float IceOpacity = 0.7962f;      // how much ice clouds and whitens what is seen through it
        public static float IceDistortion = 1f;     // how far its relief bends the view
        public static float IceCrystal = 1f;        // the size of its crystals, as a scale
        public static float IcePatches = 1f;        // how much of the fine rime there is, which lies in patches and clouds the view
        public static int IceKind;                  // 0 = whatever the conditions give; 1 ferns only, 2 plates only, 3 rime only  // seconds for the ice to grow from nothing to all it can

        /// <summary>How much the visor shifts with footfalls and jolts: 1 = about 5% at a sprint, 0 = none.</summary>
        public static float RainVisorBob = 0.4448f;

        /// <summary>How large everything on the visor is seen: 1 = normal, 2 = twice the size (fewer in view), 0.55 = about half.</summary>
        public static float RainVisorScale = 0.9097f;

        /// <summary>The visor's own effects, shown whenever it is down. Each 1 = normal, 0 = off. See Visor.cs.</summary>
        public static float VisorGrime = 1.4619f, VisorGlare = 0.177f, VisorBreath = 2f, VisorFrame = 0.6216f;

        /// <summary>The picture of lens dirt the visor's grime is drawn from: a file name in Visor.DirtFolder, or "" for the built-in pattern.</summary>
        public static string VisorDirt = "Lens dirt 1.jpg";

        /// <summary>Colour fringing towards the edge of the visor. 1 = normal, 0 = none.</summary>
        public static float VisorFringe = 0.2076f;
        public static bool VisorBreathAuto = true;  // how heavily breath mists the visor goes by how damp the air is; off, as set by hand
        public static float VisorBreathNow = 1f;    // how heavily it is misting just now
        public static float VisorBreathSpread;      // how much of the visor breath mists: 0 only in front of the mouth, 1 all of it

        /// <summary>The mist and grain that rain leaves on the visor (VisorFilm.cs), apart from those on windows: how strong, and how grainy (1 = normal, 0 = none).</summary>
        public static float VisorFrost = 1f, VisorFrostGrain = 1f;

        /// <summary>Seconds in heavy rain from a bare visor to one nearly frosted over; and from there until it has gone, out of the rain.</summary>
        public static float VisorFrostBuild = 45f, VisorFrostFade = 40f;

        public static float WetShineFar = 600f;     // how far off wet ground still shines, metres (0 = any distance)
        public static float PuddleSize = 4.119f, PuddleCover = 0.4287f;   // puddles: how big (1 = hollows of some three metres), and how much of flat ground they come to cover at the wettest
        public static float WetSheen = 0.3551f;        // how glossy wet ground and wet surfaces get, short of standing water (0 a damp sheen, 1 nearly a mirror)
        public static float SkyMirrorDull = 2.5797f;     // how bright the sky is mirrored in surfaces that are not standing water (a scale)
        public static float Puddles = 1f;           // how much of flat wet ground stands in puddles (0 = none)
        public static float PuddleEdge = 1f;        // how uneven the edge of puddles is (PuddleShore.cs): 1 as worked out; 0 a plain smooth one
        public static float PuddleMargin = 1f;      // how wide the wet ground round puddles is, with its patches that mirror: 1 as worked out; 0 none
        public static float WindRipples = 1f;       // small waves the wind makes on puddles: how strong, 1 as worked out; 0 none. (All three at 1 as built in: the owner's word, 23 December)
        public static float PuddleRipples = 1f;     // rings of rain in puddles (Ripples.cs): how strong, 1 as worked out; 0 none. (At 1 as built in, and of the three looks that were tried this one alone: the owner's word, 23 December)
        public static float WetKeeps = 1f;          // how far wet ground and floors, and the puddles, keep to where the rain lands (1: dry under whatever stands over them; 0: ground is wet under anything, and floors dry under any roof)
        // Whether the weather goes on while the game is paused. Off, it is held: the model, the drift of the cloud, the gusts
        // and the lightning all stand still, and go on from where they were.
        public static bool RunWhilePaused;

        // Whether the weather is kept with the world: what the plugin's parts hand over goes into a file of ours in the world's
        // folder whenever the game saves, and is read back when the world is loaded (WorldStore.cs).
        public static bool KeepWithWorld = true;

        /// <summary>The weather is being held still just now, because the game is paused.</summary>
        public static bool Held
        {
            get
            {
                try { return !RunWhilePaused && Sandbox.MySandboxGame.IsPaused; }
                catch { return false; }
            }
        }

        /// <summary>How fast the planet's weather is running just now against the player's time: the setting, or nothing while it is held.</summary>
        public static float SpeedNow => Held ? 0f : SkySpeed;

        public static bool SkyBeforeGlass = false;   // the sky is drawn before the game's see-through things (glass, flames), not over them; not kept
        public static float SkyLightTest = 0f;      // for finding a fault, not kept: 1 = the sky's light is worked out once and then left as it is, 2 = it goes on being worked out but is not handed to the game
        public static float SkyLight = 0.0198f;          // how much of the light of the sky as drawn is given to the game to light surfaces with (0 = none: the game's own even light)
        public static bool Lattice = false;              // (off as built in until it has been seen in pictures and its cost on the card measured) the light from all round finds its way past walls, roofs, rock and trees (LightLattice.cs)
        public static float LatticeStrength = 1f;        // how much of it is used (1: as worked out)
        public static float LatticeFloor = 0.0005f;      // the least light of a closed room, as a share of what white paint shows in full sun
        public static float LatticeWork = 1f;            // how much is asked anew in a frame (1: some 900 thousand lines)
        public static float LatticeLand = 1f;            // 0: the rock and the trees are left out of it
        // The sun and the shade on the world (light build, stage 3; docs-research/refactor/light/5-plan.md): each a multiplier, 1 as worked out.
        public static float OvercastFlat = 1f;           // how much of the sun's beam cloud takes, by paper 7's rule (1), the rest being in the sky's light; 0: as before, all that passes keeps to the beam
        public static float SunOnWorld = 1f;             // how strong the sun's own light is on ground, ships and people
        public static float SkyShade = 1f;               // how much walls, roofs, ships, rock and trees keep the sky's light off (1: as the lattices find it; 0: everything open)
        public static float SkyMirror = 22.4427f, SkyMirrorSharp = 1.0985f;    // the sky as mirrored in glossy surfaces (puddles, wet ground, polished metal): how bright, and how sharply
        public static float SkyLightIndoors = 0.2755f;    // how much of the light from all round (and of the sky mirrored in glossy surfaces) is left to what is in a sealed room or under cover
        public static float SkyLightKeeps = 0f;  // how much of the game's own even light is kept beside it
        public static float RainStreakGrow = 2.2315f;    // how wide far drops are drawn: a scale on the least width a drop is given for its distance (1 = about a pixel)
        public static float RainStreaksAround;      // how many falling drops are being drawn round the camera just now (a scale; 0 = none anywhere near)
        public static float RainStreakFar = 75.2509f;   // how far off falling drops are drawn, metres
        public static float RainStreakClose = 5f;       // out to how far from you every falling drop is drawn, metres; further off there are fewer and fewer
        public static float RainStreakSlide = 1f;       // how much the drops slide past as you walk or hover: 1 = as much as they should for how fast they fall (RainDrops.SlidesBy)
        public static float RainStreakCrowd = 1f;       // and how many times as many of them there are out to there
        public static float VisorShake = 1.7556f;        // how much the air going past shakes the visor (0 = not at all)

        /// <summary>How far out of focus the water and grime on the visor are (the eye is set on the world beyond). 0 = sharp.</summary>
        public static float VisorFocus = 0.2439f;

        /// <summary>How far water on the visor bends the view. The visor's own; the Distortion setting is for glass panes.</summary>
        public static float RainVisorBend = 9.5948f;

        /// <summary>Keep the game's own weather particles (rain, snow, their mist) visible indoors and when seated. See VanillaWeather.cs.</summary>
        public static bool VanillaIndoors = true;

        /// <summary>Keep surfaces inside sealed rooms clear.</summary>
        public static bool ShelterEnabled = true;

        /// <summary>Draw the layer on planet and asteroid terrain as well.</summary>
        public static bool TerrainEnabled = true;

        /// <summary>Paint the sealed-room test result instead of the layer: red sealed, green open, blue outside any mapped grid.</summary>
        public static bool DebugView;

        /// <summary>
        /// The ground fault view: terrain painted in flat colours that say why snow lying on it is or is not drawn there
        /// (0 = off; 1 to 5: see WS_GroundShow in Overlay.hlsli, and ShelterFeed.GroundViewSays). For finding a fault, and
        /// not kept from one run to the next. It is not DebugView, and must never wake the tracking of the scene as that
        /// does (Scene.Update): the fault it was made for was there only while the tracking was asleep.
        /// </summary>
        public static int GroundView;
        public const int GroundViews = 5;

        /// <summary>
        /// Two switches for finding why, on a very large planet, the shadows of small far clouds drop below the ground
        /// (1 = on; numbers and not yes or no so that the offline pictures can set them as they set everything else).
        /// Neither is kept from one run to the next, and with both at 0 nothing is drawn differently.
        /// FarShadowNoVolume: cloud shadow on the ground is worked out for itself, by looks at the cloud along the sun's
        /// line, and not read from the light volume, whatever GroundShadowFromVolume says. The volume stays in use for
        /// everything else.
        /// FarShiftOff: the cloud base and the rain under it are not moved to follow the game's flattening of ground
        /// more than 30 km off (`flat` in the sky's shader is 0), nor is anything let down with it where the planet's
        /// average radius is under its low ground (farOff.z is 0).
        /// </summary>
        public static float FarShadowNoVolume = 0f, FarShiftOff = 0f;

        // ---- worked out each update ----------------------------------------------------------------------------

        /// <summary>World "up" at the camera (against natural gravity).</summary>
        public static Vector3 Up = Vector3.Up;

        /// <summary>Two horizontal world directions that with <see cref="Up"/> make the frame wind headings are measured in.</summary>
        public static Vector3 North = Vector3.Forward;
        public static Vector3 East = Vector3.Right;

        /// <summary>Heading in use right now (hand-set or auto), degrees.</summary>
        public static float WindAngleNow;

        /// <summary>Wind speed in use right now (hand-set or auto), m/s.</summary>
        public static float WindSpeedNow;

        /// <summary>Unit world direction the wind blows towards.</summary>
        public static Vector3 WindDirection = Vector3.Forward;

        /// <summary>Fall speed in use right now (hand-set or auto), m/s.</summary>
        public static float FallSpeedNow = 1.5f;

        /// <summary>Natural gravity at the camera, in g. 0 in open space.</summary>
        public static float Gravity = 1f;

        /// <summary>Air density at the camera relative to a full atmosphere. 0 where there is no air.</summary>
        public static float AirDensity = 1f;

        /// <summary>
        /// Air pressure at the camera, 0 in vacuum to 1 at a full atmosphere. This is the game's own air
        /// density there (the value that drives atmospheric thrusters and parachutes), the same reading
        /// Realistic Sound Plus muffles sound by at its default settings. It is the game's and stays so; what
        /// the weather goes by is <see cref="WeatherAir"/>.
        /// </summary>
        public static float AirPressure = 1f;

        // Weather needs air, and whether there is any is not for the pressure to say: that is the sky planet's where the camera
        // is, and a moon without an atmosphere can stand in it. The planet's record says it, from the planets' definitions
        // (Planets.AirHere). These four are what every effect goes by; nothing else asks Intensity, AirPressure or AirDensity
        // what the weather is doing. (tools\planet-check.ps1 reads the sources for that.)

        /// <summary>How much air there is here for weather to be in: the game's own pressure, and none where the record says there is no air.</summary>
        public static float WeatherAir => Planets.AirHere ? AirPressure : 0f;

        /// <summary>The same of the density (which goes over 1 on some planets): how hard air going by pushes on drops and snow.</summary>
        public static float WeatherDensity => Planets.AirHere ? AirDensity : 0f;

        /// <summary>
        /// The storm strength in use where the camera is: Intensity, and nothing where there is no air for weather, also when
        /// it has been set by hand. (Intensity itself is the setting, or what the model has put in its place: it is only shown
        /// and set.)
        /// </summary>
        public static float StrengthHere => Planets.AirHere ? _rainDriving && AsShown.Runs && ToldStrength.Known ? ToldStrength.Now : Intensity : 0f;

        // ---- as it is shown ----
        // What UpdateFromGame finds out ten times a second. The drawing gets it from the fields of the same names, which ShowFrame sets anew for every frame, on the way from one answer to the next: AsShown.
        private static readonly Told ToldWay = new Told(true), ToldSteady = new Told(), ToldGain = new Told(), ToldLand = new Told(), ToldFall = new Told(),
            ToldOvercast = new Told(), ToldRain = new Told(), ToldStrength = new Told(), ToldKind = new Told(), ToldDrops = new Told();

        /// <summary>The render thread, at the beginning of a frame (AsShown.Frame): the wind, the rain and the light of the sky here as they are at the moment it shows.</summary>
        internal static void ShowFrame()
        {
            if (ToldWay.Known)
            {
                WindDirection = ToldWay.NowWay;
                WindSpeedSteady = ToldSteady.Now;
                WindGain = ToldGain.Now;
                _windLand = ToldLand.Now;
                FallSpeedNow = ToldFall.Now;
                // (The wind just here is the steady wind made gusty: faster as a gust passes, slacker in the lull after it (see Gusts). Everything near the camera goes by the gusty one.)
                WindSpeedNow = Gusts.Speed(WindSpeedLocal, Gusts.Here);
                GroundFlow = WindDirection * WindSpeedNow - Up * FallSpeedNow;
            }

            if (ToldRain.Known)
                RainHere = ToldRain.Now;
            if (ToldKind.Known)
                DropKind = ToldKind.Now;
            if (ToldDrops.Known)
                RainDropAmountNow = ToldDrops.Now;
            if (ToldOvercast.Known)
            {
                Overcast = ToldOvercast.Now;
                AmbientDim = 1f - 0.85f * MathHelper.Clamp(CloudOvercast, 0f, 1f) * Overcast;
            }
        }

        // The game's thread: what blows here has been found out.
        internal static void TellWind(Vector3 way, float steady, float land, float gain, float falls)
        {
            ToldWay.Tell(way);
            ToldSteady.Tell(steady);
            ToldLand.Tell(land);
            ToldGain.Tell(gain);
            ToldFall.Tell(falls);
        }

        /// <summary>And how hard it rains, how hard the storm acts, and how overcast it is.</summary>
        internal static void TellRain(float rain, float strength, float overcast)
        {
            ToldRain.Tell(rain);
            ToldStrength.Tell(strength);
            ToldOvercast.Tell(overcast);
        }

        /// <summary>For the checks: nothing has been told.</summary>
        internal static void ForgetTold()
        {
            foreach (Told one in new[] { ToldWay, ToldSteady, ToldGain, ToldLand, ToldFall, ToldOvercast, ToldRain, ToldStrength, ToldKind, ToldDrops })
                one.Forget();
        }

        private static Vector3D _updateAt;
        private static long _updateOn;

        /// <summary>How hard the storm is acting here: its strength, less where the air is thin, nothing in vacuum.</summary>
        public static float StormHere => StrengthHere * AirPressure;

        /// <summary>
        /// What blows here of a wind of so many metres a second, the model's or one set by hand: all of it, and nothing where
        /// there is no air. Wind is air going by.
        /// </summary>
        internal static float Blows(float speed) => Planets.AirHere ? speed : 0f;

        /// <summary>
        /// How overcast it is here, 0 to 1, for the light of the sky that reaches everything near the camera. It goes by the same
        /// measure the cloud is drawn by (the model's cloud times "Cover from the model"), so that a sky that looks covered
        /// counts as covered: nothing up to about a third cover, full from about four fifths, and full wherever it rains.
        /// </summary>
        internal static float OverheadHere
        {
            get
            {
                if (!SkyModel || !WeatherMap.HereValid)
                    return 0f;

                // (With the new weather: the cloud that is overhead and the rain that falls here, as they are drawn. In the first
                // seconds of every start, and while the cloud stands stopped, the cells have nothing to say: then the conditions here.)
                Sky.HereNew here = Sky.NewestHere;
                float rain = AsShown.Runs && ToldRain.Known ? ToldRain.Last : RainHere;
                float cover = here != null ? here.Cover : WeatherMap.HereLow;
                float overhead = Math.Max(MathHelper.Clamp((cover - 0.3f) / 0.5f, 0f, 1f), MathHelper.Clamp((here != null ? rain : WeatherMap.HereRain) * 3f, 0f, 1f));
                return overhead * MathHelper.Clamp(WeatherAir * 4f, 0f, 1f);
            }
        }

        /// <summary>Flow seen by anything standing still: wind plus fall, m/s.</summary>
        public static Vector3 GroundFlow = Vector3.Down;

        /// <summary>Rain drop amount in use right now (hand-set or auto).</summary>
        public static float RainDropAmountNow = 1f;

        private static int _tick;
        private static bool _dropAmountStarted;

        /// <summary>
        /// The drop amount that goes with a storm intensity: a drizzle leaves a few drops, half
        /// intensity gives about the normal amount, a full downpour the most the shader draws.
        /// Some remain at intensity 0, so a surface that is still wet after the storm keeps a few
        /// drops until it dries.
        /// </summary>
        public static float AutoDropAmount(float intensity)
        {
            return 0.25f + 14.75f * MathHelper.Clamp(intensity, 0f, 1f);     // 15 in the heaviest rain
        }

        /// <summary>How fast gravity runs a drop down a wall at 1 g, m/s.</summary>
        public const float GravityPace = 0.35f;

        /// <summary>
        /// The wind's push on a drop is this times the square of the air's speed (times air density).
        /// Set so that air across a wall at 14 m/s (50 km/h) at sea level pushes as hard as gravity
        /// pulls: about what drops on a car's side window do.
        /// </summary>
        public const float WindPace = 0.0018f;

        /// <summary>The most the wind adds to a drop's speed, m/s: twice what gravity manages. Faster than that a drop is torn off.</summary>
        public const float MaxWindPace = 0.7f;

        /// <summary>The air's velocity where the camera is, world axes, m/s. (The falling material's own fall is not part of it.)</summary>
        public static Vector3 Air => WindDirection * WindSpeedNow;

        /// <summary>
        /// The velocity that carries a rain drop on an object: gravity's pull plus the push of the air
        /// past it. Both vectors in the same frame (the object's own); the result is in that frame too.
        /// A drop on a given surface gets the part of this that lies along the surface.
        /// </summary>
        public static Vector3 DropRate(Vector3 up, Vector3 airPastObject)
        {
            return DropRate(up, airPastObject, DropLarge);
        }

        // Drops come in three sizes, and size decides how they move. A drop sticks because its edge
        // grips the surface; the grip grows with the drop's width, gravity's pull with its volume and
        // the wind's push with its face. So big drops let go first and run fastest, medium ones need a
        // fair wind, and small ones stay put until it blows hard.
        public const int DropLarge = 0, DropMedium = 1, DropSmall = 2, DropSizes = 3;

        // Per size: speed down a wall at 1 g (m/s); wind push per (m/s) squared; the speed below which
        // the drop's grip holds it; the most the wind adds (m/s).
        private static readonly float[] SizeGravity = { GravityPace, 0.10f, 0.03f };
        private static readonly float[] SizeWind = { WindPace, 0.0012f, 0.0009f };
        private static readonly float[] SizeGrip = { 0.04f, 0.12f, 0.15f };
        private static readonly float[] SizeMaxWind = { MaxWindPace, 0.6f, 0.2f };

        /// <summary>The same for one size of drop. Returns zero while the drop's grip holds it.</summary>
        public static Vector3 DropRate(Vector3 up, Vector3 airPastObject, int size)
        {
            airPastObject *= AirScale;
            Vector3 pull = -up * (SizeGravity[size] * MathHelper.Clamp(Gravity, 0f, 1.5f));

            float airSpeed = airPastObject.Length();
            float push = airSpeed * SizeWind[size] * MathHelper.Clamp(WeatherDensity, 0f, 2f) * RainWindPush;
            Vector3 blown = airPastObject * push;
            float blownSpeed = airSpeed * push;
            if (blownSpeed > SizeMaxWind[size])
                blown *= SizeMaxWind[size] / blownSpeed;

            Vector3 rate = (pull + blown) / Math.Max(RainFriction, 0.1f);

            // Held below the grip speed, free above it, with a short run-in between so drops ease
            // into motion instead of all starting on the same frame.
            float grip = SizeGrip[size];
            float t = MathHelper.Clamp((rate.Length() - grip * 0.8f) / (grip * 0.45f), 0f, 1f);
            return rate * (t * t * (3f - 2f * t));
        }

        // The drop amount the weather here calls for. Thin air holds fewer drops; vacuum none. The amount is what falls, so
        // drops go one by one and shrink as they go, instead of all fading together.
        internal static float DropAmountWanted => (RainDropAmountAuto ? AutoDropAmount(Planets.AirHere ? Intensity : 0f) : RainDropAmount) * WeatherAir;

        // Called ten times a second. The automatic amount follows the intensity over a few
        // seconds instead of jumping with it.
        private static void UpdateDropAmount()
        {
            if (!RainDropAmountAuto)
            {
                ToldDrops.Tell(DropAmountWanted);
                _dropAmountStarted = false;
                return;
            }

            float target = DropAmountWanted;
            if (!_dropAmountStarted)
            {
                ToldDrops.Tell(target);
                _dropAmountStarted = true;
                return;
            }

            ToldDrops.Tell(ToldDrops.Last + MathHelper.Clamp(target - ToldDrops.Last, -0.25f, 0.25f));
        }

        // How hard it rains here when the drawn rain cannot be asked: none. Rain comes out of a cloud, and there is none yet.
        private const float RainUnknown = 0f;

        public static void UpdateFromGame()
        {
            long step = PerfTrace.On ? Perf.Now() : 0;
            WindSound.Update();
            RainSound.Update();
            LocalWeatherSound.Update();
            PerfTrace.Leg(ref step, "weather: audio");
            WeatherSurfaces.Lightning.Update(ShelterFeed.CameraNow);
            PerfTrace.Leg(ref step, "weather: lightning");
            var camera = MySector.MainCamera;
            bool there = camera != null && MySession.Static != null;
            Vector3D position = there ? camera.Position : Vector3D.Zero;
            // (Put to another place, by a jump drive, a spectator's camera or a tour: asked there at once, and not when the turn comes.)
            long on = Planets.Now.Sky?.Key ?? 0L;
            bool jumped = there && (Sky.Jumped(_updateAt, position) || on != _updateOn);
            if (there)
            {
                _updateAt = position;
                _updateOn = on;
            }
            if (jumped)
                _tick = 0;
            else if (++_tick % 6 != 0)
                return;

            if (!there)
            {
                UpdateDropAmount();
                return;
            }

            Vector3 gravity = MyGravityProviderSystem.CalculateNaturalGravityInPoint(position);
            if (gravity.LengthSquared() > 1e-6f)
                Up = -Vector3.Normalize(gravity);

            Gravity = gravity.Length() / 9.81f;
            AirDensity = ReadAirDensity(position);
            AirPressure = MathHelper.Clamp(AirDensity, 0f, 1f);
            PerfTrace.Leg(ref step, "weather: drops, gravity and air");
            Sky.NoteNewHere(position);
            PerfTrace.Leg(ref step, "weather: cloud pair including wait");
            FollowNewWeather(jumped);

            UpdateFrame();

            // The weather model, where it is running and allowed to, sets the storm strength here from
            // the rain on its map, and is what "auto" wind means. The strength set by hand is kept and
            // comes back when the model lets go.
            PerfTrace.Leg(ref step, "weather: wind and frame");
            IndoorsHere = Scene.SealedAt(position);
            PerfTrace.Leg(ref step, "weather: sealed space");
            bool driving = SkyDrive && SkyModel && WeatherMap.HereValid;

            // What falls is what the cold makes of it: snow where the ground is at freezing or
            // under, rain where it is warmer. (Changed over a little either side of freezing,
            // not at one figure, so it does not flick back and forth on a slope right at the
            // line: to snow under half a degree of frost, back to rain over a degree and a
            // half above.) Dust is a thing of its own, and is left as it is when picked.
            // (Which turns to which, and at what warmth, is each material's own entry in the table: Materials.cs.)
            if (driving && TypeAuto && Materials.Now.ByTemperature)
                Type = Materials.Now.At(WeatherMap.HereWarmth).Number;

            bool raining = driving && IntensityAuto;
            float rainHere = 0f;
            if (driving && !raining)
                rainHere = Sky.RainAt(position, out float seen) ? seen : RainUnknown;
            if (raining)
            {
                if (!_rainDriving)
                    IntensityHand = Intensity;
                // How hard it is raining just here: the rain that is drawn falling from the cloud,
                // worked out for this one place (its cores and gaps, its slant, its drying up on
                // the way down), so a sheet of rain seen coming is felt when it arrives. Only if
                // that cannot be had, the model's rain for the whole cell.
                float falling = Sky.RainAt(position, out float drawn) ? drawn : RainUnknown;
                rainHere = falling;
                // (And snow the wind is throwing about at ground level, where you are standing in it: it lands on you and on
                // what is round you as falling snow does, in bursts as each gust comes through. On top of what is falling.)
                float lands = Materials.Now.BlownLands;
                if (lands > 0f)
                    falling = MathHelper.Clamp(falling + lands * Sky.DriftHere, 0f, 1f);
                Intensity += (falling - Intensity) * (jumped ? 1f : 0.12f);     // ten times a second: eases over a second or so
                if (Intensity < 0.002f && falling <= 0f)
                    Intensity = 0f;
            }
            else if (_rainDriving)
            {
                Intensity = IntensityHand;
            }

            PerfTrace.Leg(ref step, "weather: precipitation at camera");
            _rainDriving = raining;
            _driving = driving;

            // Thick cloud overhead takes the light of the sky down with it, for everything near the camera.
            float overcast = ToldOvercast.Known ? ToldOvercast.Last : Overcast;
            TellRain(rainHere, Intensity, overcast + (OverheadHere - overcast) * (jumped ? 1f : 0.05f));
            if (jumped)
                _dropAmountStarted = false;
            UpdateDropAmount();
            OvercastStatus = "Overhead: the model has " + (Sky.NewestHere != null ? Sky.NewestHere.Cover : WeatherMap.HereValid ? WeatherMap.HereCloud : 0f).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
                + " cloud here, counted as " + (Overcast * 100f).ToString("0", System.Globalization.CultureInfo.InvariantCulture)
                + "% overcast; the light of the sky is at " + (AmbientDim * 100f).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%.";

            HeightOverGround(position, out float gain);
            PerfTrace.Leg(ref step, "weather: overcast and ground");
            float angle = WindAngle;
            float speed = WindSpeed, onLand = speed;
            if (driving)
            {
                // (At the moment that is shown. WeatherMap.HereWind is of the model's newest step, which is some way ahead, and is there for as long as nothing is shown yet.)
                if (!Sky.WindOver(position, OverGround, out Vector3 wind))
                    wind = WeatherMap.HereWind;
                wind -= Up * Vector3.Dot(wind, Up);
                float length = wind.Length();
                if (WindDirectionAuto && length > 0.05f)
                    angle = AngleFromDirection(wind / length);
                // (The model's wind is the wind up at the cloud. What blows where the camera is, is that held back by the ground:
                // about half of it standing on the ground, more the higher up, all of it at the cloud. It used to be taken
                // whole: a steady twelve metres a second at the cloud, an ordinary day, was a near gale on the ground, the
                // grass was always laid over and the wind was always loud.)
                if (WindSpeedAuto)
                {
                    WindShareHere = Sky.SurfaceShare(OverGround);
                    WindAloft = length;
                    speed = length * WindShareHere;
                    onLand = length * Sky.SurfaceShare(0f);
                }

                // (The edge of a storm's cold air is a wind of its own along the ground, on top of what the ground leaves of the weather's.)
                if (_coldAir.LengthSquared() > 1e-4f)
                {
                    Vector3 both = wind * Sky.SurfaceShare(OverGround) + _coldAir - Up * Vector3.Dot(_coldAir, Up);
                    length = both.Length();
                    if (WindDirectionAuto && length > 0.05f)
                        angle = AngleFromDirection(both / length);
                    if (WindSpeedAuto)
                    {
                        speed = length;
                        onLand = (wind * Sky.SurfaceShare(0f) + _coldAir - Up * Vector3.Dot(_coldAir, Up)).Length();
                    }
                }
            }
            else if (WindDirectionAuto || WindSpeedAuto)
            {
                ReadGameWeather(position, ref angle, ref speed);
                onLand = speed;
            }

            speed = Blows(speed);
            WindAngleNow = angle;
            TellWind(DirectionFromAngle(angle), Math.Max(0f, speed), Math.Max(0f, Blows(onLand)), gain, FallOf(Materials.Now));
            // (While nothing is being drawn nobody else sets them out.)
            if (!AsShown.Runs)
                ShowFrame();
            DustAir.Update(position, OverGround, 6f / 60f);     // (every sixth update of the game)
            PerfTrace.Leg(ref step, "weather: gusts and dust");
        }

        /// <summary>
        /// How fast a material falls once it has stopped speeding up. Terminal speed goes with the square
        /// root of gravity over air density, so the Earth figure is scaled by that. Thin air lets things fall
        /// faster; the density is held within sensible bounds so a wisp of atmosphere does not give silly numbers.
        /// Earth figures: a snowflake about 1.5 m/s, wind-blown dust about 0.5 m/s, a raindrop about 7 m/s.
        /// </summary>
        public static float AutoFallSpeed(int type, float gravity, float airDensity)
        {
            if (gravity <= 0.01f)
                return 0f; // nothing falls without gravity

            // (Each material's Earth figure is its entry in the table. Snow's is as set for it on the Precipitation page.)
            float earth = Materials.Of(type).FallOnEarth();
            float density = MathHelper.Clamp(airDensity, 0.25f, 2f);
            return earth * (float)Math.Sqrt(gravity / density);
        }

        /// <summary>The weather's own wind over the camera, at the cloud, m/s; and what share of it blows where the camera is.</summary>
        public static float WindAloft, WindShareHere = 1f;

        private static float _overGround = 2f;

        /// <summary>How high the camera is over the ground under it; and how high that ground is over the planet's low ground. Metres.</summary>
        public static float OverGround => _overGround;
        public static float GroundHigh;

        // Wind sound: the height of ground (over the planet's low ground) from which the wind over it is the open, high-country
        // one; it comes in over the next 1500 m.
        public static float WindHighGround = 3000f;

        // How high the camera is over the ground under it, metres.
        private static float HeightOverGround(Vector3D position, out float gain)
        {
            gain = 0f;
            try
            {
                // (On the body this update's record has the camera standing on; out of all gravity, on the sky planet;
                // with neither, the last figures stay.)
                MyPlanet planet = Planets.Under(Planets.Now)?.Planet;
                if (planet != null)
                {
                    Vector3D ground = planet.GetClosestSurfacePointGlobal(ref position);
                    Vector3D middle = planet.PositionComp.GetPosition();
                    double out0 = (position - middle).Length(), out1 = (ground - middle).Length();
                    _overGround = (float)Math.Max(out0 - out1, 0.0);
                    GroundHigh = (float)(out1 - planet.MinimumRadius);
                    if (_overGround < 150f && SkyModel && Planets.AirHere && WindSpeedSteady > 0f)
                        gain = NearGround.WindAt(planet, ground, middle, out1) * Math.Min(1f, (150f - _overGround) / 140f);
                }
            }
            catch
            {
            }

            return _overGround;
        }

        private static float ReadAirDensity(Vector3D position)
        {
            try
            {
                // The air is the sky planet's, by the game's own figure for the place. With no sky planet there is none.
                MyPlanet planet = Planets.Now.Sky?.Planet;
                return planet != null ? planet.GetAirDensity(position) : 0f;
            }
            catch
            {
                // (The last figure stays. It used to become full air on an error, which is as wrong in space as none is on the ground.)
                return AirDensity;
            }
        }

        /// <summary>Sets the hand heading so the wind blows the way the camera is looking.</summary>
        public static bool SetWindFromCamera()
        {
            var camera = MySector.MainCamera;
            if (camera == null)
                return false;

            Vector3 forward = camera.ForwardVector;
            WindAngle = AngleFromDirection(forward);
            WindDirectionAuto = false;
            return true;
        }

        public static Vector3 DirectionFromAngle(float degrees)
        {
            float radians = MathHelper.ToRadians(degrees);
            return Vector3.Normalize(North * (float)Math.Cos(radians) + East * (float)Math.Sin(radians));
        }

        public static float AngleFromDirection(Vector3 direction)
        {
            float degrees = MathHelper.ToDegrees((float)Math.Atan2(Vector3.Dot(direction, East), Vector3.Dot(direction, North)));
            return degrees < 0f ? degrees + 360f : degrees;
        }

        // A fixed world axis flattened onto the horizon stands in for north. It only has to stay
        // put, so that a heading means the same thing from one moment to the next.
        private static void UpdateFrame()
        {
            Vector3 reference = Math.Abs(Vector3.Dot(Up, Vector3.Up)) < 0.95f ? Vector3.Up : Vector3.Right;
            Vector3 north = reference - Up * Vector3.Dot(reference, Up);
            North = Vector3.Normalize(north);
            East = Vector3.Normalize(Vector3.Cross(Up, North));
        }

        // Interim "auto": the direction a storm is travelling stands in for the wind direction, and its
        // strength sets the speed. Outside any weather the hand-set heading is kept and the air is a light breeze.
        private static void ReadGameWeather(Vector3D position, ref float angle, ref float speed)
        {
            try
            {
                var weather = MySession.Static.GetComponent<MySectorWeatherComponent>();
                if (weather == null)
                    return;

                float autoSpeed = 3f * weather.GetWindMultiplier(position);
                if (weather.GetWeather(position, out MyObjectBuilder_WeatherEffect effect) && effect != null)
                {
                    autoSpeed += 12f * weather.GetWeatherIntensity(position);

                    Vector3 travel = (Vector3)effect.Velocity;
                    travel -= Up * Vector3.Dot(travel, Up);
                    if (WindDirectionAuto && travel.LengthSquared() > 1e-4f)
                        angle = AngleFromDirection(Vector3.Normalize(travel));
                }

                if (WindSpeedAuto)
                    speed = autoSpeed;
            }
            catch
            {
                // Weather data not ready (world still loading): keep the hand-set values.
            }
        }
    }
}
