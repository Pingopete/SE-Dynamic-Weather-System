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

        /// <summary>The factors of the stock planet: nothing changed.</summary>
        public static readonly PlanetFactors One = new PlanetFactors { AirDepth = 1f, AirDepthTwoThirds = 1f, AirDepthThird = 1f, Horizon = 1f, Relief = 1f, Fall = 1f };

        /// <summary>
        /// The factors of the planet the sky is of. For now every planet is given the stock planet's: nothing is
        /// scaled yet. The scale stages of the refactor work them out here, from the planet's facts in `frame`, and
        /// nothing else has to change for a setting to follow the planet.
        /// </summary>
        public static PlanetFactors For(PlanetFrame frame)
        {
            return One;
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
                && Horizon.Equals(other.Horizon) && Relief.Equals(other.Relief) && Fall.Equals(other.Fall);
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
            SnowFlakeFar, SnowFlakeSpeed, SnowFlakeShow, SnowFlakeLamp, SnowSharp, SnowDetail, SnowRipple, SnowFallSpeed, SnowDensity, IceOpacity, IceDistortion,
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
                bool changed = now == null || !now.Planet.SameAs(factors);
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
