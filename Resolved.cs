using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// How a setting's value on the stock planet becomes its value on the planet the sky is of. A setting keeps, in
    /// the file and in WeatherState, the value it has on the stock planet (60 km, the game's own Earth-like); the
    /// value used is that times a factor worked out from the planet, and every factor is exactly 1 on the stock
    /// planet. Each setting that is a size or a rate of the weather names its rule in the settings table
    /// (SettingsTable.cs, ByPlanet); the rest have none and are used as they are.
    /// </summary>
    internal enum PlanetRule
    {
        None,               // not a thing that depends on the planet: used as it is
        Same,               // a size or a rate of the weather that is the same on every planet by decision: a real-world size, a real-world rate, or the player's own seconds
        AirDepth,           // goes with how deep the planet's air is
        AirDepthTwoThirds,  // the same, to the power two thirds (between the largest structure, which follows the air, and the finest, which does not)
        AirDepthThird,      // and to the power one third
        Horizon,            // goes with how far off the horizon is: the square root of the radius
        Relief,             // goes with how high the planet's mountains stand over its low ground
        Fall                // goes with how fast things fall through the air at the surface: gravity over the air's density
    }

    /// <summary>The factors of one planet, one for each rule. All are exactly 1 on the stock planet.</summary>
    internal struct PlanetFactors
    {
        public float AirDepth, AirDepthTwoThirds, AirDepthThird, Horizon, Relief, Fall;

        /// <summary>
        /// The two scales of the lengths that are not settings: the distances the drawing had fixed in metres, each
        /// tuned on the stock planet. Size is the planet's radius over the stock planet's 60 km (the game's average
        /// radius, which is exactly 60 km there). Sight is its square root: how far off the horizon is goes with that.
        /// Every such length is today's figure times one of the two, by the rule given with it below, and nowhere else.
        /// (They are kept apart from Horizon and Relief above, which are for settings and are still 1 everywhere.)
        /// </summary>
        public float Size, Sight;

        /// <summary>How much longer a step through falling rain gets for each metre further off (see For).</summary>
        public float RainGrows;

        /// <summary>The radius of the stock planet, metres: the planet every fixed length was tuned on.</summary>
        public const double StockRadius = 60000.0;

        /// <summary>
        /// The most cells that towers grow from there can be round a planet. Their four tables are rewritten every
        /// frame and take 120 bytes for each cell of the count squared, so 288 is 10 MB. (It was 1,024: 126 MB a frame,
        /// reached on any planet of 1,000 km. On the stock planet 288 is reached only with the spacing set under 1,310 m.)
        /// </summary>
        public const int CellsMost = 288;

        /// <summary>The factors of the stock planet: nothing changed.</summary>
        public static readonly PlanetFactors One = new PlanetFactors
        {
            AirDepth = 1f, AirDepthTwoThirds = 1f, AirDepthThird = 1f, Horizon = 1f, Relief = 1f, Fall = 1f, Size = 1f, Sight = 1f, RainGrows = RainGrowsStock
        };

        /// <summary>
        /// The factors of the planet the sky is of. The settings' factors are still the stock planet's on every planet:
        /// no setting is scaled yet. The two scales of the fixed lengths are worked out here from the planet's radius;
        /// with no planet they are the stock planet's.
        /// </summary>
        public static PlanetFactors For(PlanetFrame frame)
        {
            PlanetFactors factors = One;
            PlanetFacts sky = frame?.Sky;
            if (sky == null || !(sky.Radius > 0f))
                return factors;

            double size = sky.Radius / StockRadius;
            factors.Size = (float)size;
            factors.Sight = (float)Math.Sqrt(size);
            factors.RainGrows = RainGrowsFor(factors.Sight);
            return factors;
        }

        // ---- the lengths that were fixed in metres, each by one rule -------------------------------------------------
        //
        // In brackets: what each comes to on planets of 10, 60, 250 and 1,000 km. The 60 km figure is the one the code
        // had as a literal, and is given back exactly.

        /// <summary>
        /// How many times further the caps on distance reach: the longest stretch of cloud walked on a line (150 km),
        /// the furthest rain is looked for (150 km), the furthest cloud and air are taken to be where the pictures are
        /// put together (400 km), and the furthest anything solid is (1,000 km). Rule: times Size, never under 1. A line
        /// can lie in the cloud layer of a larger planet for longer in that proportion at the most, and from orbit
        /// everything is further off in that proportion; a small planet needs no shorter caps, which never act there.
        /// (The walk's cap: 150, 150, 625 and 2,500 km.)
        /// </summary>
        public float CapsReach => Math.Max(Size, 1f);

        /// <summary>
        /// How many metres one unit of the rain's kept distance stands for. The distance is kept in half-size numbers,
        /// which end at 65,504, and rain is looked for out to 53.5 km times Sight on a planet larger than the stock one
        /// (RainGrows). Rule: Sight, never under 1. (1, 1, 2.04 and 4.08 m: kept out to 60, 60, 122 and 245 km.)
        /// </summary>
        public float RainUnit => Math.Max(Sight, 1f);

        /// <summary>
        /// How many times further the looks for a mountain's shadow go (the first at 200 m and the last at 40 km on the
        /// stock planet). Rule: times Size. The map's cells are a share of the planet and so are the mountains of a
        /// planet made from the same definition, so the looks fall on the same cells of the map on any planet.
        /// (Reach 6.7, 40, 167 and 667 km; first look 33, 200, 833 and 3,333 m.)
        /// </summary>
        public float RidgeReach => Size;

        /// <summary>
        /// How many times greater the two allowances in height are that a mountain's shadow is given for the map's
        /// coarseness (120 m added to the ground, and an edge 300 m soft, on the stock planet). Rule: times Sight.
        /// They must stay a small share of the cloud's depth, which does not grow as fast as the planet: at Size they
        /// were 2 km and 5 km on a 1,000 km planet and shaded all the low cloud over flat ground.
        /// (49, 120, 245 and 490 m; 122, 300, 612 and 1,225 m.)
        /// </summary>
        public float RidgeAllowance => Sight;

        /// <summary>
        /// How many blocks of the haze banks' noise there are to a metre of ground: one block to 60 km on the stock
        /// planet. Rule: the block's width times Sight, as the distance seen is. (24, 60, 122 and 245 km. On a 10 km
        /// planet the whole world had a third of one block.)
        /// </summary>
        public float HazeBlocks => (float)(1.0 / (StockRadius * Sight));

        /// <summary>
        /// The radius the light on the ground under a cloud is read at, as a multiple of the cloud base's: 1.0002 on
        /// the stock planet, which stands for 12 m over the base. Rule: 12 m on every planet.
        /// </summary>
        public float GroundLightAt => (float)(1.0 + 0.0002 / Size);

        /// <summary>
        /// How many times further the air under the cloud base is walked for shafts of light when the air is the game's
        /// own (60 km on the stock planet). Rule: times Sight, never under 1. (60, 60, 122 and 245 km.)
        /// </summary>
        public float ShaftReach => Math.Max(Sight, 1f);

        /// <summary>
        /// How far from the camera lightning is looked for, metres: 30 km on the stock planet. Rule: times Sight, as
        /// far as a storm's top is in sight. (12, 30, 61 and 122 km. Thunder is sound and is heard to 30 km on every planet.)
        /// </summary>
        public double LightningReach => 30000.0 * Sight;

        /// <summary>
        /// How many copies finer the weather's maps are read where the drawing means "over a few kilometres" (the third
        /// copy down on the stock planet, 2.9 km to a cell) or "over some tens of kilometres" (the fifth, 11.8 km). A
        /// cell of the map is a share of the planet, so the same copy is 16.7 times wider on a 1,000 km planet: the
        /// cloud base would ignore every mountain range. Rule: one copy finer for each doubling of Size over how much
        /// deeper the weather is (AirDepth, which is 1 until the settings are scaled), to the nearest whole copy, from
        /// none to two. (0, 0, 2 and 2: the narrower read is 0.5, 2.9, 3.1 and 12.3 km to a cell.)
        /// </summary>
        public int MapFiner => (int)MathHelper.Clamp(Math.Round(Math.Log(Size / Math.Max(AirDepth, 0.01f), 2.0)), 0.0, 2.0);

        // The rain's walk is 96 steps, each 12 m and RainGrows longer for each metre it begins from the camera. At six
        // hundredths that reaches 53.5 km, which is what the stock planet has always had.
        private const float RainGrowsStock = 0.06f;
        private const int RainSteps = 96;

        private static double RainReach(double grows)
        {
            return 12.0 * (Math.Pow(1.0 + grows, RainSteps) - 1.0) / grows;
        }

        // Rule: on a planet larger than the stock one the same 96 steps reach Sight times as far, by growing a little
        // faster; on the stock planet and smaller ones they are left as they are. (0.06, 0.06, 0.0695 and 0.0786: reaching
        // 53.5, 53.5, 109 and 218 km. The price on a large planet is that the steps get longer sooner: a sheet of rain
        // 30 m through is stepped through properly out to 300 m on the stock planet and 229 m on a 1,000 km one.)
        private static float RainGrowsFor(float sight)
        {
            if (!(sight > 1f))
                return RainGrowsStock;

            double wanted = RainReach(RainGrowsStock) * sight, slow = RainGrowsStock, fast = 1.0;
            for (int n = 0; n < 48; n++)
            {
                double tried = 0.5 * (slow + fast);
                if (RainReach(tried) < wanted)
                    slow = tried;
                else
                    fast = tried;
            }

            return (float)fast;
        }

        public float Of(PlanetRule rule)
        {
            switch (rule)
            {
                case PlanetRule.AirDepth: return AirDepth;
                case PlanetRule.AirDepthTwoThirds: return AirDepthTwoThirds;
                case PlanetRule.AirDepthThird: return AirDepthThird;
                case PlanetRule.Horizon: return Horizon;
                case PlanetRule.Relief: return Relief;
                case PlanetRule.Fall: return Fall;
                default: return 1f;
            }
        }

        public bool SameAs(PlanetFactors other)
        {
            return AirDepth.Equals(other.AirDepth) && AirDepthTwoThirds.Equals(other.AirDepthTwoThirds) && AirDepthThird.Equals(other.AirDepthThird)
                && Horizon.Equals(other.Horizon) && Relief.Equals(other.Relief) && Fall.Equals(other.Fall) && Size.Equals(other.Size) && Sight.Equals(other.Sight);
        }
    }

    /// <summary>
    /// The value actually used for every setting, worked out in one place: the setting as it stands in WeatherState,
    /// held to the range the settings table gives it, and for a size or rate of the weather multiplied by the
    /// planet's factor. Code that used to hold a setting to its range wherever it read it reads it from here.
    ///
    /// A record is never changed once it has been handed out. Fresh works the values out again and hands out a new
    /// record only if one of them has changed, so whoever holds a record has one set of values that belong together
    /// for as long as it keeps hold of it. The game's update asks for a fresh one each time, and so does each thread
    /// at the start of a piece of work (a frame's drawing, a step of the weather model, a picture drawn outside the
    /// game); what is called from there reads Now, or is handed the record.
    ///
    /// The fields have the names of the WeatherState fields they are worked out from, and are filled by name from
    /// the settings table: a setting added to the table needs its field added here (the table's own check says so if
    /// it is forgotten). The strength of the weather is left out: it is not a setting while the model drives it.
    /// </summary>
    internal sealed class Resolved
    {
        /// <summary>The planet's factors these values were worked out with.</summary>
        public PlanetFactors Planet;

        /// <summary>The planet's own sky against the stock planet's, as much of it as is asked for (PlanetAir.cs): what the drawing of our air is handed. AirDepth below already has its share in it.</summary>
        public AirTint Air;

        // (The fields below are set by name through small compiled functions (Bind), which the compiler cannot see: it would
        // warn of every one that it is never given a value.)
#pragma warning disable 0649
        // The numbers.
        public float WindAngle, WindSpeed, FallSpeed, BuildSeconds, FadeSeconds, Scatter, Probe, RainDropSize, RainDropAmount, RainBend, RainWindPush, RainPeakWind,
            RainFriction, RainWander, RainVary, RainSpread, RainSmallGrip, RainJag, RainMist, RainFilm, RainFrost, RainFrostSeconds, RainFrostHold, VisorFocus,
            VisorShake, VisorFringe, VisorGrime, VisorGlare, VisorBreathSpread, WetShineFar, PuddleSize, PuddleCover, WetSheen, SkyMirrorDull, Puddles, SkyLight,
            SkyMirror, SkyMirrorSharp, SkyLightIndoors, SkyLightKeeps, RainStreakGrow, RainStreakFar, VisorBreath, VisorFrame, RainVisorBob, RainVisorScale,
            RainVisorBend, RainVisorAmount, RainGlint, RainLee, Lightning, LightningColour, LightningGround, LightningReach, LightningLength, LightningAcross,
            LightningBolts, LightningLight, WindHighGround, ThunderCrack, ThunderPeals, ThunderWidth, ThunderVolume, AirStepsFar, RainVolume, WindVolume,
            Gustiness, GrassBend, DailyHeating, SkySpeed, SkySystems, SkyHeight, SkyBright, SkyOpacity, SkyDepth, SkySteps, CloudGroundShadow, CloudRays,
            AirBright, AirMist, AirDepth, AirHorizon, BaseFollow, AirMistHeight, AirMistSharp, AirMistContrast, AirMistPatchy, OutlineSoftness, OutlineSharpness,
            PixelShare, DetailBySteps, AirGridWide, AirGridSheets, LightVolSide, LightVolLevels, LightVolFrames, CloudOvercast, CloudHaze, CloudSunset,
            SunsetWorld, CloudSharp, CloudScale, CloudFrames, Shape1Size, Shape1Strength, Shape2Size, Shape2Strength, Shape3Size, Shape3Strength, Shape4Size,
            Shape4Strength, CloudCover, TopSize, TopErosion, CloudAmbientColour, DriveRising, DriveDry, DriveWind, CellSpacing, CellWidth, CellVariety,
            CellTurrets, CellHighGround, CellDrift, CellLean, TopPuff, CloudShallow, CloudRise, Shape1Reach, Shape2Reach, Shape3Reach, Shape4Reach, Shape1Round,
            Shape2Round, StepNear, StepFar, StepFarAt, ConvectionSize, TowerEdgeRise, PrecipDensity, PrecipSharp, PrecipRipple, RainStreakBend, RainStreakLength,
            RainStreakSpeed, RainStreakWidth, RainStreakShow, RainStreaks, RainStreakLamp, RainStreakLight, SnowFlakes, SnowDrift, SnowDriftHeight, SnowPaintFar,
            SnowPaintFade, SnowBright, SnowDriftBright, SnowDriftWhite, SnowDriftLikely, SnowDriftFar, SnowDriftWind, FarRedden, SnowFlakeSize, SnowFlakeGrow,
            SnowFlakeFar, PlanetSky, SnowFlakeSpeed, SnowFlakeShow, SnowFlakeLamp, SnowSharp, SnowDetail, SnowRipple, SnowFallSpeed, SnowDensity, IceOpacity, IceDistortion,
            IceCrystal, IcePatches, VisorSnow, VisorSnowDeep, VisorSnowSize, VisorSnowSharp, VisorSnowMelt, VisorIce, VisorIceSeconds, RainSoften, PrecipDetail,
            PrecipSlant, TowerEdge2Far, AnvilStream, CeilingNeeds, CellLife, ConvectionAmount, TowerEdgeSize, TowerEdgeStrength, TowerEdgeReach, TowerEdge2Size,
            TowerEdge2Strength, TowerEdge2Reach, CloudSwirl, CloudDrift, CloudUnderlight;

        // The switches.
        public bool FallSpeedAuto, WindDirectionAuto, WindSpeedAuto, RainDropAmountAuto, RainDetailedSurfaces, RainVisor, VisorBreathAuto, RoofShelter, SkyModel,
            HideStock, TypeAuto, IntensityAuto, BuildAuto, FadeAuto, SkyBeforeGlass, RunWhilePaused, ThunderMade, ThunderHeadphones, SkyDrive, OwnAir,
            TintGameSun, CloudSunShadow, LightVolume, GroundShadowFromVolume, TrustKeptStill, SteadyJoin, SmoothThinOutlines, SmoothOutlines, SkipClearAir,
            AirGrid, PrecipSlantAuto, StarFade, RainGlassOnly, VanillaIndoors, ShelterEnabled, TerrainEnabled, DebugView;

        // The choices: which of a list, counted from 0. (Type is what is falling: WeatherState.TypeSnow and the rest.)
        public int SkyShow, Shape3Kind, Shape4Kind, IceKind, TowerEdgeKind, TowerEdge2Kind, Type;
#pragma warning restore 0649

        // Every value above again as a number, in the table's order: for telling whether anything has changed.
        private float[] _values;

        private static readonly object Gate = new object();
        private static volatile Resolved _now;
        private static Resolved _spare;             // worked out into, and kept for the next time if nothing had changed
        private static SettingDef[] _bound;         // the settings that have a field here
        private static List<string> _unbound;       // and what could not be matched, for the table's check

        /// <summary>The values as last worked out. (Worked out on the spot if they never have been.)</summary>
        public static Resolved Now => _now ?? Fresh();

        /// <summary>Works the values out again from the settings as they stand, and gives the record that holds them: the one already handed out, if nothing has changed.</summary>
        public static Resolved Fresh()
        {
            lock (Gate)
            {
                if (_bound == null)
                    Bind();

                Resolved now = _now, into = _spare ?? (_spare = new Resolved { _values = new float[_bound.Length] });
                PlanetFactors factors = PlanetFactors.For(Planets.Now);
                PlanetAir air = Planets.Now.Sky?.Air ?? PlanetAir.Stock;
                bool changed = now == null || !now.Planet.SameAs(factors) || !ReferenceEquals(now.Air.Of, air);
                into.Planet = factors;
                for (int n = 0; n < _bound.Length; n++)
                {
                    SettingDef def = _bound[n];
                    float value;
                    if (def.Kind == SettingKind.Number)
                    {
                        value = MathHelper.Clamp(def.GetNumber(), def.Min, def.Max);
                        // The one place a setting is multiplied by its planet's factor. (The range is the stock planet's, and
                        // is multiplied with the value: so on the stock planet exactly today's values can be reached, and on
                        // another planet the range moves with the factor.)
                        if (def.Rule != PlanetRule.None)
                            value *= factors.Of(def.Rule);
                        def.ResolveNumber(into, value);
                    }
                    else if (def.Kind == SettingKind.Switch)
                    {
                        bool on = def.GetSwitch();
                        value = on ? 1f : 0f;
                        def.ResolveSwitch(into, on);
                    }
                    else
                    {
                        int which = MathHelper.Clamp(def.GetWhole(), (int)def.Min, (int)def.Max);
                        value = which;
                        def.ResolveWhole(into, which);
                    }

                    into._values[n] = value;
                    changed |= now == null || !now._values[n].Equals(value);
                }

                if (!changed)
                    return now;

                into.Air = AirTint.For(air, into.PlanetSky);
                into.AirDepth *= into.Air.Depth;
                _spare = null;
                _now = into;
                return into;
            }
        }

        /// <summary>On unload: nothing is kept. (The next copy of the plugin builds its own; this one's records are let go of.)</summary>
        public static void Reset()
        {
            lock (Gate)
            {
                _now = null;
                _spare = null;
            }
        }

        /// <summary>For the table's check (Settings.TableFaults): settings that should have a field here and have none, or one of the wrong kind.</summary>
        internal static List<string> Unbound()
        {
            lock (Gate)
            {
                if (_bound == null)
                    Bind();
                return new List<string>(_unbound);
            }
        }

        // Matches each setting of the table to the field here that has the name of its WeatherState field, once, and
        // builds for each a small compiled function that sets that field. (Set through reflection instead, every value
        // would be boxed each time: a few hundred small objects an update.)
        private static void Bind()
        {
            var bound = new List<SettingDef>();
            var unbound = new List<string>();
            foreach (SettingDef def in Settings.Defs)
            {
                // (Not what the menu keeps for itself, nor an old name that sets other settings; not text; and not the strength of
                // the weather, which the model changes all the time and is read from WeatherState by whoever wants it.)
                if (def.Field == null || def.Kind == SettingKind.Words || def.WriteNumber != null)
                    continue;

                FieldInfo field = typeof(Resolved).GetField(def.Field, BindingFlags.Public | BindingFlags.Instance);
                Type wanted = def.Kind == SettingKind.Number ? typeof(float) : def.Kind == SettingKind.Switch ? typeof(bool) : typeof(int);
                if (field == null || field.FieldType != wanted)
                {
                    unbound.Add(def.Key + ": Resolved has no " + wanted.Name + " field named " + def.Field);
                    continue;
                }

                try
                {
                    ParameterExpression record = Expression.Parameter(typeof(Resolved), "record"), value = Expression.Parameter(wanted, "value");
                    BinaryExpression assign = Expression.Assign(Expression.Field(record, field), value);
                    if (def.Kind == SettingKind.Number)
                        def.ResolveNumber = Expression.Lambda<Action<Resolved, float>>(assign, record, value).Compile();
                    else if (def.Kind == SettingKind.Switch)
                        def.ResolveSwitch = Expression.Lambda<Action<Resolved, bool>>(assign, record, value).Compile();
                    else
                        def.ResolveWhole = Expression.Lambda<Action<Resolved, int>>(assign, record, value).Compile();
                    bound.Add(def);
                }
                catch (Exception ex)
                {
                    unbound.Add(def.Key + ": " + ex.Message);
                }
            }

            _unbound = unbound;
            _bound = bound.ToArray();
        }
    }
}
