using System;
using System.Collections.Generic;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The kinds of weather that an hour and a day at a place are sorted into: to count what the weather comes to
    /// (tools\climate-check.ps1), and to say it in words (WeatherWords.cs). The weather itself knows nothing of them. They
    /// are names given afterwards to what came of it, and nothing that makes weather may read them.
    /// </summary>
    internal enum WeatherKind
    {
        Clear, Scattered, Broken, Overcast, Fog, Drizzle, Steady, Showers, Thunder, ManyThunder, Snow, Dust
    }

    /// <summary>
    /// Where one kind of weather ends and the next begins: every limit there is, in this one table. The tool that counts
    /// prints it with its counts, so that a share of "scattered cloud" can always be read with what was taken for scattered.
    ///
    /// The limits of the sky are the eighths that weather observers count in. Lengths and heights are shares of the weather
    /// depth, so they mean the same on a planet of any size; and an hour is a twenty-fourth of the planet's own day,
    /// however long that is.
    /// </summary>
    internal sealed class KindLimit
    {
        public readonly string Name, Means;
        public readonly float Value;

        private KindLimit(string name, float value, string means)
        {
            Name = name;
            Value = value;
            Means = means;
        }

        /// <summary>All of them, in the order they stand in below. (It is made first, for the rest to be put in.)</summary>
        public static readonly List<KindLimit> All = new List<KindLimit>();

        private static float Put(string name, float value, string means)
        {
            All.Add(new KindLimit(name, value, means));
            return value;
        }

        // ---- the sky, by how much of it cloud hides -----------------------------------------------------------------

        public static readonly float Scattered = Put("Scattered", 1f / 8f, "of the sky hidden: from here scattered cloud, under it clear");
        public static readonly float Broken = Put("Broken", 4f / 8f, "of the sky hidden: from here broken cloud");
        public static readonly float Overcast = Put("Overcast", 7f / 8f, "of the sky hidden: from here overcast");
        public static readonly float Veil = Put("Veil", 0.1f, "of the weather depth: a high sheet this deep hides two thirds of what is over it; a thinner one less");

        // ---- one place at one moment --------------------------------------------------------------------------------

        public static readonly float FogBase = Put("FogBase", 0.01f, "of the weather depth: a cloud whose base is no higher than this over the ground of the place is fog there (57 m on the stock planet)");
        public static readonly float Steady = Put("Steady", 0.05f, "of the heaviest: from here steady rain counts as falling");
        public static readonly float Drizzle = Put("Drizzle", 0.1f, "of the heaviest: from here drizzle counts as falling");
        public static readonly float Shower = Put("Shower", 0.12f, "of the heaviest: from here what comes out of a cell counts as a shower");
        public static readonly float Snow = Put("Snow", 0.5f, "of what falls: from here it counts as snow");
        public static readonly float Dust = Put("Dust", 0.15f, "of the most there can be: from here dust in the air counts");
        public static readonly float Hearing = Put("Hearing", 2f, "weather depths: how far off a storm is still heard (11 km on the stock planet)");
        public static readonly float FullStorm = Put("FullStorm", 6f, "flashes a minute from a storm at its strongest, and less in step with its charge: what the lightning is to give at a setting of 1");

        // ---- an hour ------------------------------------------------------------------------------------------------

        public static readonly float HourFalls = Put("HourFalls", 0.25f, "of an hour: if something falls for so long, the hour is one of rain or snow, of the kind that fell longest");
        public static readonly float Passes = Put("Passes", 300f, "seconds: and if something falls for so long that is enough, however long the hour is: as long as a shower takes to pass over");
        public static readonly float HourFills = Put("HourFills", 0.5f, "of an hour: if there is fog, or dust, for so long, and nothing falls, the hour is one of that");
        public static readonly float Heard = Put("Heard", 1f, "flashes within hearing in an hour: from here the hour is one of thunder, whatever else there is");
        public static readonly float Frequent = Put("Frequent", 3f, "flashes a minute within hearing: from here the thunder is frequent, under it sparse");

        // ---- a day --------------------------------------------------------------------------------------------------

        public static readonly float DayThunder = Put("DayThunder", 1f, "hours of thunder: from here the day is one of thunder (of frequent thunder, if so many hours were)");
        public static readonly float DayFalls = Put("DayFalls", 2f, "hours in which something falls: from here the day is one of rain or snow, of the kind that most of those hours were");
        public static readonly float DayFog = Put("DayFog", 6f, "hours of fog: from here, if nothing falls, the day is one of fog");
        public static readonly float DayDust = Put("DayDust", 3f, "hours of dust: from here, if nothing falls, the day is one of dust (a day that is none of these goes by how much cloud there was while the sun was up)");
    }

    /// <summary>
    /// What the cells of rising air give a stretch of country on the average: what share of it has rain out of a cell at any
    /// moment, and how many cells with lightning stand on it. It is worked out from the conditions alone, by the rule the
    /// cells themselves are to go by (how strong a cell is, how high and how wide it gets from that, when in its life it rains
    /// and when it makes lightning), taken over every strength and age there is. The numbers are those of the cloud's design
    /// of 15 December (CellRule: Spacing, Middling, Uneven, Tallest, Climb, Held, Wide, Shape).
    ///
    /// What it leaves out is what cells do to one another (a strong one holding down those round it, and the cold air it
    /// leaves behind), which makes showers rarer than this by some part.
    /// </summary>
    internal struct CellOdds
    {
        public float Rain;          // 0 to 1: the share of the ground that has rain from a cell
        public float Storms;        // how many cells with lightning stand on a square of one weather depth each way
        public float Flashes;       // how many times a minute one of those flashes, on the average

        // The three sizes of cell, small, medium and large: how far apart they stand (shares of the weather depth), how strong the
        // middling one is and how much they differ, and how many times as high as half its widest one can get.
        private static readonly float[] Spacing = { 0.16f, 0.45f, 1.1f }, Middling = { 0.55f, 0.85f, 0.95f }, Uneven = { 0.45f, 0.45f, 0.6f }, Tallest = { 1.7f, 2.2f, 2.4f };

        // The steps the sums are taken in: over how strong a cell is next to the middling one (a bell curve, as the cells draw it),
        // over how surely its patch has one, and over its life. (The least height a cell rains from is CellRule.RainsFrom, by how dry the air is.)
        private const float Strongest = 2.2f;

        // Cells are sized as if the air rose at least so hard, so that where it is still there is the cloud that was asked for (CellRule.Still).
        private const float Still = 0.35f;

        // The least charge a cell counts as a storm with (CloudAsk.Storms).
        private const float LeastCharge = 0.03f;
        private const int Bells = 11, Ages = 8, Keeps = 5;
        private static readonly float[] Bell = new float[Bells], BellShare = new float[Bells];
        private static readonly float[] Grown = new float[Ages], Widened = new float[Ages], Raining = new float[Ages];
        private static readonly float[] Keep = { 1f, 0.957f, 0.684f, 0.316f, 0.043f };
        private const float AgeFrom = 0.3f, AgeTo = 0.97f;

        static CellOdds()
        {
            double all = 0.0;
            for (int n = 0; n < Bells; n++)
            {
                Bell[n] = Strongest * (2f * n / (Bells - 1) - 1f);
                BellShare[n] = (float)Math.Exp(-0.5 * Bell[n] * Bell[n]);
                all += BellShare[n];
            }

            for (int n = 0; n < Bells; n++)
                BellShare[n] = (float)(BellShare[n] / all);
            for (int n = 0; n < Ages; n++)
            {
                float age = AgeFrom + (AgeTo - AgeFrom) * (n + 0.5f) / Ages;
                Grown[n] = Ease(-0.05f, 0.42f, age) * (1f - 0.8f * Ease(0.62f, 1f, age));
                Widened[n] = (float)Math.Sqrt(Ease(0f, 0.3f, age)) * (1f - Ease(0.78f, 1f, age));
                Raining[n] = Ease(0.3f, 0.42f, age) * (1f - Ease(0.8f, 0.97f, age));
            }
        }

        /// <summary>What the cells give where the conditions are these, in weather so deep (metres).</summary>
        public static CellOdds Of(ref Condition c, float depth)
        {
            var odds = new CellOdds();
            float low = Sat(c.Low), rising = Math.Max(c.Rising, Still);
            if (low <= 0.002f || !(depth > 0f))
                return odds;

            // (From here on every length is a share of the weather depth.)
            float lid = Math.Max((c.Lid - c.Base) / depth, 0.02f), room = Math.Max((c.Top - c.Base) / depth, lid), unstable = Math.Max(c.Unstable, 0f), rainsFrom = CellRule.RainsFrom(c.Dry);
            // Where the strongest cell there can be does not get high enough to rain there is nothing to add up. That is most places at most times.
            if (High(2, rising * Middling[2] * (float)Math.Exp(Uneven[2] * Strongest), lid, room, unstable) < rainsFrom)
                return odds;

            // How many of the patches have a cell, and how much wider than they would be by themselves the cells are, for the sky to be as full as it is.
            float natural = 0f;
            for (int k = 0; k < 3; k++)
            {
                float wide = Math.Min(Wide(High(k, rising * Middling[k], lid, room, CellRule.Goes(unstable, CellRule.StormsNow))), 0.45f * Spacing[k]) / Spacing[k];
                natural += 3.1416f * 0.42f * wide * wide;
            }

            float share = (1f - 0.3f * Sat(c.Open)) * (1f - 0.5f * Sat(c.Rows));
            float wanted = -(float)Math.Log(1f - Math.Min(low / share, 0.985f)), asked = wanted / Math.Max(natural, 0.01f);
            float active = 1f - (float)Math.Exp(-1.6f * asked), swollen = Math.Min((float)Math.Sqrt(Math.Max(asked / Math.Max(active, 0.05f), 1f)), 1.35f);
            float edge = active * 1.24f - 0.12f, ice = (c.Base - c.Freeze) / depth;

            // (Few of the cells that could become a storm do: CellRule.Few.cs. So each is taken twice over, once as one of those and once as one of the others.)
            double rain = 0.0, storms = 0.0, flashes = 0.0;
            float few = CellRule.StormsNow;
            for (int does = 0; does < 2; does++)
            {
                float part = does == 1 ? few : 1f - few, goes = CellRule.Goes(unstable, does);
                if (part <= 0f)
                    continue;
            for (int k = 1; k < 3; k++)     // (the small ones never get high enough to rain)
            {
                float perPatch = 1f / (Spacing[k] * Spacing[k]), widest = 0.45f * Spacing[k];
                for (int b = 0; b < Bells; b++)
                {
                    float drawn = rising * Middling[k] * (float)Math.Exp(Uneven[k] * Bell[b]);
                    for (int s = 0; s < Keeps; s++)
                    {
                        // (A patch has its cell for certain, or in part, or not at all: the four in between are the soft edge of that.)
                        float at = 0.09f - 0.06f * (s - 1), kept = s == 0 ? Sat(edge - 0.12f) : Sat(edge - at + 0.03f) - Sat(edge - at - 0.03f);
                        if (kept <= 0f)
                            continue;

                        float keep = Keep[s], strength = drawn * (0.5f + 0.5f * keep), high = High(k, strength, lid, room, goes);
                        float tall = high * (0.4f + 0.6f * keep);
                        if (tall < rainsFrom)
                            continue;

                        float radius = Math.Min(Wide(high), widest) * swollen * (float)Math.Sqrt(keep);
                        double counts = (double)part * BellShare[b] * kept * (AgeTo - AgeFrom) / Ages * perPatch;
                        for (int a = 0; a < Ages; a++)
                        {
                            float stands = tall * Grown[a], across = radius * Widened[a];
                            float falls = Ease(rainsFrom, rainsFrom + CellRule.RainsOver, stands) * Raining[a] * Sat(across / 0.1f);
                            // (Counted in part about the limit, so that a little more cloud gives a little more rain and not a step.)
                            rain += counts * Sat((falls - KindLimit.Shower) / (0.5f * KindLimit.Shower) + 0.5f) * Math.PI * 0.5625 * across * across;

                            // (It must stand well over its base and over the freezing height, tower clear of the lid with the height it has climbed itself,
                            // and have a good part of it in the cold. A freezing height under the base helps it no further than one at the base.)
                            if (does == 0)
                                continue;
                            float charge = Sat((stands + Math.Min(ice, 0f)) / 0.35f - 0.2f) * Sat((stands - 1.1f * lid) / 0.25f) * Sat(1f - ice / 0.3f) * CellRule.GoesOn(unstable) * CellRule.Flashes(AgeFrom + (AgeTo - AgeFrom) * (a + 0.5f) / Ages);
                            charge *= charge;
                            if (charge < LeastCharge)
                                continue;
                            storms += counts;
                            flashes += counts * charge * KindLimit.FullStorm;
                        }
                    }
                }
            }
            }

            odds.Rain = (float)Math.Min(rain, 1.0);
            odds.Storms = (float)storms;
            odds.Flashes = storms > 0.0 ? (float)(flashes / storms) : 0f;
            return odds;
        }

        /// <summary>How high the ordinary heap stands over its base here, as a share of the weather depth: a medium cell of middling strength.</summary>
        public static float Ordinary(ref Condition c, float depth)
        {
            float lid = Math.Max((c.Lid - c.Base) / depth, 0.02f), room = Math.Max((c.Top - c.Base) / depth, lid);
            return High(1, Math.Max(c.Rising, Still) * Middling[1], lid, room, CellRule.Goes(Math.Max(c.Unstable, 0f), CellRule.StormsNow));
        }

        /// <summary>How charged the strong ones among the large cells get here, 0 to 1: the one in twenty that is strongest, at its best. A quick question, for many places at once.</summary>
        public static float Charged(ref Condition c, float depth)
        {
            float strength = Math.Max(c.Rising, Still) * Middling[2] * 2.7f;       // (the 1.65 steps of a bell curve that one in twenty is over, at 0.6 a step)
            if (strength <= 1f)
                return 0f;
            float lid = Math.Max((c.Lid - c.Base) / depth, 0.02f), room = Math.Max((c.Top - c.Base) / depth, lid), stands = High(2, strength, lid, room, Math.Max(c.Unstable, 0f));
            float ice = (c.Base - c.Freeze) / depth, charge = Sat((stands + Math.Min(ice, 0f)) / 0.35f - 0.2f) * Sat((stands - 1.1f * lid) / 0.25f) * Sat(1f - ice / 0.3f) * CellRule.GoesOn(c.Unstable);
            return stands < CellRule.RainsFrom(c.Dry) ? 0f : charge * charge;
        }

        // How high a cell of a strength gets over its base, and half its width for that height: as the cells have it.
        private static float High(int kind, float strength, float lid, float room, float unstable)
        {
            float over = Math.Max(strength - 1f, 0f);
            float below = strength < 1f ? (1f - (float)Math.Exp(-1.3f * strength)) / 0.7275f : 1f + 0.08f * (1f - (float)Math.Exp(-2f * over));
            float climbs = lid * below + Math.Max(room - lid, 0f) * (1f - (float)Math.Exp(-1.6f * over * unstable));
            float part = climbs / (Tallest[kind] * 0.45f * Spacing[kind]);
            part *= part;
            return climbs / (float)Math.Sqrt(Math.Sqrt(1f + part * part));
        }

        private static float Wide(float height)
        {
            return 0.5f * height * (1.9f - 1.15f * Sat(height / 0.7f));
        }

        private static float Sat(float v) => v < 0f ? 0f : v > 1f ? 1f : v;

        private static float Ease(float from, float to, float v)
        {
            float t = Sat((v - from) / (to - from));
            return t * t * (3f - 2f * t);
        }
    }

    /// <summary>
    /// Three numbers from 0 to 1 that settle what is chance at a single place: whether one of the scattered clouds is there,
    /// whether one of the showers is, and how many of the storms about are near enough to be heard. The conditions say only how
    /// many of each there are over the country round.
    /// </summary>
    internal struct WeatherLots
    {
        public float Cloud, Shower, Storm;
    }

    /// <summary>What somebody who stands at a place has there at one moment.</summary>
    internal struct WeatherMoment
    {
        public float Cover;         // 0 to 1: how much of the sky cloud hides, the low and the high together
        public float BaseOver;      // metres from the ground of the place up to the cloud base (under 0: the place stands higher than that)
        public float Flashes;       // of lightning within hearing, a minute
        public float Wind;          // m/s at cloud height
        public float Air;           // degrees C at the height of the place
        public bool InCloud;        // fog, or a height that stands in the cloud
        public bool Steady, Drizzle, Shower;        // what falls on it
        public bool Snowy;          // and that is snow
        public bool Dusty;

        public bool Falls => Steady || Drizzle || Shower;
    }

    /// <summary>Sorting the weather: a moment from the conditions, an hour from its moments, and a day from its hours. Any thread.</summary>
    internal static class WeatherKinds
    {
        public const int Count = 12;

        /// <summary>What they are called, in the order of WeatherKind.</summary>
        public static readonly string[] Names =
        {
            "clear", "scattered cloud", "broken cloud", "overcast, dry", "fog", "drizzle", "steady rain", "showers", "thunder, sparse", "thunder, frequent", "snow", "dust",
        };

        /// <summary>One of the four kinds of sky that nothing falls from, by how much of it cloud hides.</summary>
        public static WeatherKind Sky(float cover)
        {
            return cover < KindLimit.Scattered ? WeatherKind.Clear : cover < KindLimit.Broken ? WeatherKind.Scattered : cover < KindLimit.Overcast ? WeatherKind.Broken : WeatherKind.Overcast;
        }

        public static bool Falls(WeatherKind kind) => kind >= WeatherKind.Drizzle && kind <= WeatherKind.Snow;

        /// <summary>How high the even part of the low cloud stands, metres over the low ground: the lid, or the top of the deep layer where that is what there is.</summary>
        public static float SheetTop(ref Condition c)
        {
            float lid = 0.86f * Math.Max(c.Lid - c.Base, 0f);
            return c.Base + lid + (Math.Max(lid, 0.88f * c.Deck) - lid) * MathHelper.Clamp(c.Layered, 0f, 1f);
        }

        /// <summary>How much of the sky the high sheet hides: a thin one lets the sun and the blue through and is hardly cloud to whoever stands under it.</summary>
        public static float HighHides(ref Condition c, float depth)
        {
            return MathHelper.Clamp(c.High, 0f, 1f) * (1f - (float)Math.Exp(-Math.Max(c.HighDeep, 0f) / (KindLimit.Veil * Math.Max(depth, 1f))));
        }

        /// <summary>
        /// What a place has at a moment. `ground`: how high its ground stands over the planet's low ground, metres; `depth`:
        /// the weather depth, metres; `odds`: what the cells give the country round it (CellOdds.Of).
        ///
        /// `odds` and `lots` stand in for the cells themselves, which are only known one by one round the camera. There a shower at a
        /// place is no chance: CloudAsk.Over(way, out here) says how hard it rains out of the cells over it (here.Shower, against
        /// KindLimit.Shower), and CloudAsk.Flashes how often it flashes within hearing (WeatherWords.Report sets both).
        /// </summary>
        public static WeatherMoment At(ref Condition c, ref CellOdds odds, float ground, float depth, ref WeatherLots lots)
        {
            var moment = new WeatherMoment();
            ground = Math.Max(ground, 0f);
            float top = SheetTop(ref c), low = MathHelper.Clamp(c.Low, 0f, 1f);
            // (From a height over the cloud one looks down on it: what is below hides nothing of the sky and nothing falls out of it.)
            bool below = ground < top + 0.01f * depth;
            if (!below)
                low = 0f;

            moment.Cover = low + (1f - low) * HighHides(ref c, depth);
            moment.BaseOver = c.Base - ground;
            moment.InCloud = below && moment.BaseOver < KindLimit.FogBase * depth && lots.Cloud < low;
            moment.Shower = lots.Shower < odds.Rain;
            moment.Steady = below && c.Steady >= KindLimit.Steady;
            moment.Drizzle = below && !moment.Steady && c.Drizzle >= KindLimit.Drizzle;
            moment.Snowy = moment.Falls && c.Snow >= KindLimit.Snow;
            moment.Flashes = Many(odds.Storms * MathHelper.Pi * KindLimit.Hearing * KindLimit.Hearing, lots.Storm) * odds.Flashes;
            moment.Dusty = c.Dust >= KindLimit.Dust;
            moment.Wind = (float)Math.Sqrt(c.WindE * c.WindE + c.WindN * c.WindN);
            moment.Air = c.Air - 65f * ground / Math.Max(depth, 1f);      // (as the height of freezing has it: Conditions.FreezeHeight)
            return moment;
        }

        // How many there are of something that there is so much of on the average, by a lot from 0 to 1. (Poisson's law: things strewn at random.)
        private static int Many(float mean, float lot)
        {
            if (!(mean > 0f))
                return 0;
            double part = Math.Exp(-mean), sum = part;
            int n = 0;
            while (lot > sum && n < 60)
            {
                n++;
                part *= mean / n;
                sum += part;
            }

            return n;
        }
    }

    /// <summary>The moments of one hour added up.</summary>
    internal struct HourTally
    {
        public float Seconds;
        private float _cover, _steady, _drizzle, _shower, _snow, _fog, _dust, _flashes;

        public float Cover => Seconds > 0f ? _cover / Seconds : 0f;

        /// <summary>A moment that stands for so many seconds of the hour.</summary>
        public void Add(ref WeatherMoment moment, float seconds)
        {
            Seconds += seconds;
            _cover += moment.Cover * seconds;
            _flashes += moment.Flashes * seconds / 60f;
            if (moment.Shower)
                _shower += seconds;
            else if (moment.Steady)
                _steady += seconds;
            else if (moment.Drizzle)
                _drizzle += seconds;
            if (moment.Snowy)
                _snow += seconds;
            if (moment.InCloud)
                _fog += seconds;
            if (moment.Dusty)
                _dust += seconds;
        }

        /// <summary>What kind of hour it was: the first of these that holds, what matters most to somebody out in it standing first.</summary>
        public WeatherKind Kind()
        {
            if (_flashes >= KindLimit.Heard)
                return _flashes * 60f >= KindLimit.Frequent * Seconds ? WeatherKind.ManyThunder : WeatherKind.Thunder;

            float falls = _steady + _drizzle + _shower;
            if (falls >= Math.Min(KindLimit.HourFalls * Seconds, KindLimit.Passes) && falls > 0f)
            {
                if (_snow >= 0.5f * falls)
                    return WeatherKind.Snow;
                return _shower >= _steady && _shower >= _drizzle ? WeatherKind.Showers : _steady >= _drizzle ? WeatherKind.Steady : WeatherKind.Drizzle;
            }

            if (_fog >= KindLimit.HourFills * Seconds && _fog > 0f)
                return WeatherKind.Fog;
            if (_dust >= KindLimit.HourFills * Seconds && _dust > 0f)
                return WeatherKind.Dust;
            return WeatherKinds.Sky(Cover);
        }
    }

    /// <summary>The hours of one day added up.</summary>
    internal sealed class DayTally
    {
        private readonly int[] _hours = new int[WeatherKinds.Count];
        private float _lit, _litCover, _cover;
        private int _all;

        /// <summary>How many hours are in it.</summary>
        public int Hours => _all;

        /// <summary>An hour: its kind, how much cloud there was, and whether the sun was up.</summary>
        public void Add(WeatherKind kind, float cover, bool sun)
        {
            _hours[(int)kind]++;
            _all++;
            _cover += cover;
            if (!sun)
                return;
            _lit++;
            _litCover += cover;
        }

        /// <summary>What kind of day it was. (A day that nothing much happened on goes by its sky while the sun was up, or at any hour where it never is.)</summary>
        public WeatherKind Kind()
        {
            int many = _hours[(int)WeatherKind.ManyThunder], thunder = many + _hours[(int)WeatherKind.Thunder];
            if (thunder >= KindLimit.DayThunder)
                return many >= KindLimit.DayThunder ? WeatherKind.ManyThunder : WeatherKind.Thunder;

            int snow = _hours[(int)WeatherKind.Snow], steady = _hours[(int)WeatherKind.Steady], showers = _hours[(int)WeatherKind.Showers], drizzle = _hours[(int)WeatherKind.Drizzle];
            if (snow + steady + showers + drizzle >= KindLimit.DayFalls)
            {
                int most = Math.Max(Math.Max(snow, steady), Math.Max(showers, drizzle));
                return most == snow ? WeatherKind.Snow : most == steady ? WeatherKind.Steady : most == showers ? WeatherKind.Showers : WeatherKind.Drizzle;
            }

            if (_hours[(int)WeatherKind.Fog] >= KindLimit.DayFog)
                return WeatherKind.Fog;
            if (_hours[(int)WeatherKind.Dust] >= KindLimit.DayDust)
                return WeatherKind.Dust;
            return WeatherKinds.Sky(_lit > 0f ? _litCover / _lit : _all > 0 ? _cover / _all : 0f);
        }

        /// <summary>A new day begins.</summary>
        public void Clear()
        {
            Array.Clear(_hours, 0, _hours.Length);
            _lit = _litCover = _cover = 0f;
            _all = 0;
        }
    }
}
