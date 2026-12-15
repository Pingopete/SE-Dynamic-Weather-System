using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Counts what kinds of weather a planet has (tools\climate-check.ps1). The weather model is run on for so many of the
    /// planet's days, with nothing drawn and as fast as it will go. At some five thousand places spread evenly over the planet
    /// every hour and every day is sorted into one of the kinds of WeatherKinds.cs, and the shares are held against what would be
    /// right for the climate of each place (ClimateKinds.cs). It only looks: nothing in the model knows that it is counted.
    /// Nothing here runs in the game.
    /// </summary>
    internal static partial class ClimateCheck
    {
        private static List<string> _said;
        private static Dictionary<string, string> _asked;
        private static CultureInfo Plain => CultureInfo.InvariantCulture;

        private static void Say(string line) { _said.Add(line); }

        private static void Judge(bool good, string line) { _said.Add((good ? "  ok     " : "  FAULT  ") + line); }

        private static string N(double value, string form = "0.#") { return value.ToString(form, Plain); }

        private static double Asked(string name, double otherwise)
        {
            return _asked.TryGetValue(name, out string value) && value.Length > 0 ? double.Parse(value, NumberStyles.Float, Plain) : otherwise;
        }

        private static string AskedWord(string name, string otherwise)
        {
            return _asked.TryGetValue(name, out string value) && value.Length > 0 ? value : otherwise;
        }

        /// <summary>
        /// The whole of it, on a thread of its own with a deep stack. `asked`: lines of name=value, as the tool puts them together
        /// (model, days, seed, radius, dayhours, speed, ground, air, gravity, mountains, hills). Files go to `folder`
        /// (none if empty), with `tag` in their names. `words`: only try the words and the kinds on the made-up scenes.
        /// </summary>
        public static string Run(string asked, string folder, string tag, bool words)
        {
            _said = new List<string>();
            _asked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in (asked ?? string.Empty).Split('\n'))
            {
                int at = line.IndexOf('=');
                if (at > 0)
                    _asked[line.Substring(0, at).Trim()] = line.Substring(at + 1).Trim();
            }

            var thread = new Thread(() =>
            {
                try
                {
                    if (words)
                        Words();
                    else
                        Count(folder ?? string.Empty, tag ?? string.Empty);
                }
                catch (Exception ex)
                {
                    Judge(false, "the count itself stopped: " + ex);
                }
            }, 64 * 1024 * 1024);
            thread.Start();
            thread.Join();
            return string.Join("\n", _said);
        }

        // ---- the planet and the model ---------------------------------------------------------------------------------

        // Whatever fills a Conditions at each step can be counted: it needs a class that is an ICountedWeather (ClimateToday.cs, ClimateNew.cs), and a line here.
        private static ICountedWeather Begin(string model, CountedPlanet planet)
        {
            switch (model)
            {
                case "today":
                    return WeatherMap.Counted(planet);
                case "new":
                case "new-short":
                    return WeatherMap.CountedNew(planet, model == "new-short");
                default:
                    throw new ArgumentException("there is no weather model called \"" + model + "\" to count: today, new, new-short");
            }
        }

        private static CountedPlanet Planet()
        {
            var planet = new CountedPlanet { Speed = Asked("speed", WeatherState.SpeedNow), Seed = (ulong)Math.Max(Asked("seed", 1.0), 1.0) };
            double hours = Asked("dayhours", 2.0);
            // (The line the sun goes round and where it begins are those of the made-up sun. A day of nought: it stands still.)
            planet.Sun = new SunPath(SunPath.MadeUp.Axis, SunPath.MadeUp.Start, Math.Max(hours, 0.0) * 3600.0);

            string ground = AskedWord("ground", "mixed");
            if (ground == "mixed" || ground == "desert" || ground == "ice")
            {
                float radius = (float)Asked("radius", 60000.0), mountains = (float)Asked("mountains", Math.Min(0.117 * radius, 15000.0));
                Sky.TestRadius = radius;
                Sky.TestMountains = mountains;
                planet.Surface = ground;
                planet.Facts = Planets.MadeUpFacts(radius, mountains, (float)Asked("gravity", 1.0), (float)Asked("air", 1.0));
                planet.LowGround = planet.Facts.MinRadius;
                planet.Called = ground == "mixed" ? "a made-up planet" : ground == "ice" ? "a planet of ice" : "a planet of sand";
                planet.Says = "a made-up planet" + (ground == "mixed" ? " with wet and dry country" : ground == "ice" ? " of ice all over" : " of sand all over") + ", mountains to " + N(mountains, "#,0") + " m";
                if (ground != "mixed")
                    planet.Facts.Level = ground == "ice" ? "ExtremeFreeze" : "Hot";
                return planet;
            }

            GroundSurvey survey = GroundSurvey.Open(ground, 0L);
            float size = (float)Asked("radius", survey.Radius), by = size / survey.Radius;
            if (Math.Abs(by - 1f) > 1e-5f)
            {
                // (The same ground on a planet of another size: its hills are so many times as high as it is larger, since that is how a planet's definition gives them.)
                for (int at = 0; at < GroundSurvey.Cells; at++)
                {
                    survey.Height[at] *= by;
                    survey.Relief[at] *= by;
                }

                survey.Radius = size;
                survey.LowGround *= by;
            }

            // (How low and how high its ground can be, its gravity, its air and its class of temperature go by its definition, which the tool reads from the game's
            // files: one of the game's own planets. For any other the lowest and the highest ground that were read will do, and the rest as on the stock planet.)
            float least = survey.LowGround + survey.Height.Min(), most = survey.LowGround + survey.Height.Max(), gravity = 1f, air = 1f;
            string level = null;
            foreach (string one in AskedWord("hills", string.Empty).Split('|'))
            {
                string[] parts = one.Split(':');
                if (parts.Length < 5 || parts[0] != survey.Kind)
                    continue;
                least = size * (1f + float.Parse(parts[1], NumberStyles.Float, Plain));
                most = size * (1f + float.Parse(parts[2], NumberStyles.Float, Plain));
                gravity = float.Parse(parts[3], NumberStyles.Float, Plain);
                air = float.Parse(parts[4], NumberStyles.Float, Plain);
                level = parts.Length > 5 ? parts[5] : null;
            }

            planet.Real = true;
            planet.Surface = "real";
            planet.Ground = survey;
            planet.LowGround = survey.LowGround;
            planet.Facts = Planets.MadeUpFacts(size, most - size, (float)Asked("gravity", gravity), (float)Asked("air", air));
            planet.Facts.Key = survey.Key;
            planet.Facts.Name = survey.Name;
            planet.Facts.Kind = survey.Kind;
            planet.Facts.Level = level ?? planet.Facts.Level;
            planet.Facts.MinRadius = least;
            planet.Facts.MaxRadius = most;
            planet.Facts.Span = most - least;
            planet.Facts.HillMin = least / size - 1f;
            planet.Facts.HillMax = most / size - 1f;
            planet.Called = "the ground of " + survey.Name;
            planet.Says = "the ground of " + survey.Name + " (" + survey.Kind + ") as it was surveyed, from " + N(least - survey.LowGround, "#,0") + " to " + N(most - survey.LowGround, "#,0") + " m over its low ground" + (planet.Facts.Level == "Cozy" ? string.Empty : ", class of temperature " + planet.Facts.Level);
            return planet;
        }

        // ---- the places -------------------------------------------------------------------------------------------------

        // So many rows of places from pole to pole, and so many in the row at the equator. Nearer the poles there are fewer to a row, so every place stands for about as much ground.
        private const int RowsOfPlaces = 64, InLongestRow = 128;

        // The spells that are timed: how long each lasts from its beginning to its end.
        private static readonly string[] SpellNames = { "fair weather (clear or scattered cloud)", "dry weather", "rain, snow or thunder", "thunder" };
        private const int Spells = 4;

        private sealed class Place
        {
            public int Cell;                // of the conditions and of the survey
            public int Row, At, InRow;      // where it stands on the flat maps
            public Vector3 Way;
            public double Later;            // how far its own day is on from that of the place under the sun at the beginning, in days
            public float Ground, Share;     // metres over the low ground; and its share of the planet
            public int Climate;

            public HourTally Hour;
            public long HourIs = long.MinValue;
            public int HoursSeen;           // hours begun
            public bool Sun;
            public readonly DayTally Day = new DayTally();
            public bool DayWhole;

            // What is chance at it, and until when each lot stands.
            public uint Chance;
            public WeatherLots Lots;
            public double CloudUntil, ShowerUntil, StormUntil;

            public bool Fell;
            public readonly int[] Run = new int[Spells];
            public readonly int[] Hours = new int[WeatherKinds.Count];
            public int Counted;
            public double Cover, Wind, Air, East, North;        // added up over all looks
            public long Looks, LooksFalling;

            public float Draw()
            {
                Chance ^= Chance << 13;
                Chance ^= Chance >> 17;
                Chance ^= Chance << 5;
                return (Chance >> 8) / 16777216f;
            }
        }

        // What is added up over all the places of one climate.
        private sealed class Tally
        {
            public int Places;
            public double Share;                                                        // of the planet
            public readonly double[] Hours = new double[WeatherKinds.Count], Days = new double[WeatherKinds.Count];
            public readonly double[][] Half = { new double[WeatherKinds.Count], new double[WeatherKinds.Count] };
            public double Looks, Falling, Hidden, Starts, DaysLooked;
            public double Never;                                                        // share of its places on which nothing fell at all
            public readonly Spread Cover = new Spread(0.0, 1.0, 200), Wind = new Spread(0.0, 80.0, 320), Air = new Spread(-150.0, 150.0, 600), Base = new Spread(0.0, 4.0, 400);
            public readonly Spread[] Spell = Enumerable.Range(0, ClimateCheck.Spells).Select(n => new Spread(-0.5, 3999.5, 4000)).ToArray();
            public readonly double[] Longest = new double[ClimateCheck.Spells];
            public double Flashes;

            public static double Sum(double[] of) => of.Sum();

            public double Percent(double[] of, params WeatherKind[] kinds)
            {
                double all = of.Sum();
                return all > 0.0 ? 100.0 * kinds.Sum(kind => of[(int)kind]) / all : 0.0;
            }
        }

        // How often a number was how much, in even steps: for its mean and for how much of it lies under what.
        private sealed class Spread
        {
            private readonly double _least, _step;
            private readonly double[] _bins;
            private double _sum;
            public double All;

            public Spread(double least, double most, int bins)
            {
                _least = least;
                _step = (most - least) / bins;
                _bins = new double[bins];
            }

            public void Add(double value, double weight)
            {
                int at = (int)Math.Floor((value - _least) / _step);
                _bins[at < 0 ? 0 : at >= _bins.Length ? _bins.Length - 1 : at] += weight;
                _sum += value * weight;
                All += weight;
            }

            public double Mean => All > 0.0 ? _sum / All : 0.0;

            /// <summary>The value that this share of all of them lies under.</summary>
            public double Under(double share)
            {
                double want = share * All, sum = 0.0;
                for (int n = 0; n < _bins.Length; n++)
                {
                    if (sum + _bins[n] >= want && _bins[n] > 0.0)
                        return _least + (n + (want - sum) / _bins[n]) * _step;
                    sum += _bins[n];
                }

                return All > 0.0 ? _least + _bins.Length * _step : 0.0;
            }

            public string Says(string form, double scale = 1.0)
            {
                return All > 0.0 ? N(Under(0.05) * scale, form) + " / " + N(Under(0.5) * scale, form) + " / " + N(Under(0.95) * scale, form) : "-";
            }
        }

        private static Place[] Places(CountedPlanet planet, float depth)
        {
            GroundSurvey ground = planet.Ground;
            SunPath sun = planet.Sun;
            Vector3D flat = sun.Start - sun.Axis * Vector3D.Dot(sun.Start, sun.Axis);
            flat = flat.LengthSquared() > 1e-9 ? Vector3D.Normalize(flat) : Vector3D.CalculatePerpendicularVector(sun.Axis);
            Vector3D across = Vector3D.Cross(sun.Axis, flat);
            var places = new List<Place>();
            for (int row = 0; row < RowsOfPlaces; row++)
            {
                int y = (int)((row + 0.5f) * Conditions.Tall / RowsOfPlaces);
                double cos = Math.Sin((y + 0.5) * Math.PI / Conditions.Tall);
                int many = Math.Max((int)Math.Round(InLongestRow * cos), 6);
                for (int at = 0; at < many; at++)
                {
                    int x = (int)((at + 0.5f) * Conditions.Wide / many);
                    var place = new Place { Cell = x + y * Conditions.Wide, Row = row, At = at, InRow = many, Way = Conditions.Way(x, y), Share = (float)(cos / many) };
                    // (The sun goes round the axis the way the axis turns by the right hand, so a place further on that way has its noon later.)
                    double turned = Math.Atan2(Vector3D.Dot(place.Way, across), Vector3D.Dot(place.Way, flat)) / (2.0 * Math.PI);
                    place.Later = sun.Moves ? 0.5 - turned : 0.0;
                    place.Ground = Math.Max(ground.Height[place.Cell], 0f);
                    place.Climate = ClimateKind.Of(planet.Facts, sun, place.Way, place.Ground, depth, ground.Water[place.Cell], ground.Frozen[place.Cell], ground.Steep[place.Cell]);
                    place.Chance = (uint)(places.Count + 1) * 2654435761u ^ (uint)planet.Seed * 40503u | 1u;
                    for (int n = 0; n < 8; n++)
                        place.Draw();
                    for (int n = 0; n < Spells; n++)
                        place.Run[n] = int.MinValue / 2;        // (one that was on at the beginning has no beginning to count from)
                    places.Add(place);
                }
            }

            float all = places.Sum(place => place.Share);
            foreach (Place place in places)
                place.Share /= all;
            return places.ToArray();
        }

        // ---- the count --------------------------------------------------------------------------------------------------

        private sealed class Life
        {
            public double Born, Seen;
            public bool Whole;              // it was born while this looked on
            public float Radius, Strongest;
        }

        private static void Count(string folder, string tag)
        {
            CountedPlanet planet = Planet();
            Planets.GivenOut(planet.Facts, planet.Sun, planet.LowGround);
            ICountedWeather model = Begin(AskedWord("model", "today"), planet);
            float depth = model.Depth;

            // (Under a sun that stands still there is no day to take an hour from: there an hour is what it is on a planet with a day of two hours.)
            double day = (planet.Sun.Moves ? planet.Sun.DaySeconds : 7200.0) * planet.Speed, hour = day / 24.0;
            double days = Asked("days", 100.0);
            long steps = (long)Math.Ceiling(days * day / model.StepSeconds);
            int every = Math.Max((int)(hour / 4.0 / model.StepSeconds), 1);
            double seconds = every * model.StepSeconds;

            Say("What is counted: " + model.Name + " on " + planet.Says + "; radius " + N(planet.Facts.Radius / 1000.0, "#,0.#") + " km, "
                + (planet.Sun.Moves ? "a day of " + N(planet.Sun.DaySeconds / 3600.0, "0.##") + " h" : "a sun that stands still") + ", gravity " + N(planet.Facts.SurfaceGravity, "0.##") + " g, air " + N(planet.Facts.SurfaceDensity, "0.##") + " of the stock planet's, weather "
                + N(depth, "#,0") + " m deep, its clock " + N(planet.Speed, "0.##") + " times the world's, seed " + planet.Seed + ".");
            Say("How: " + N(days) + " days = " + steps.ToString("#,0", Plain) + " steps of " + N(model.StepSeconds) + " s after " + model.RunIn.ToString("#,0", Plain) + " to run in; an hour is " + N(hour / 60.0, "0.#") + " min of the weather's clock; looked at every " + N(seconds) + " s.");

            Place[] places = Places(planet, depth);
            var tallies = ClimateKind.All.Select(kind => new Tally()).ToArray();
            foreach (Place place in places)
            {
                tallies[place.Climate].Places++;
                tallies[place.Climate].Share += place.Share;
            }

            var watch = Stopwatch.StartNew();
            for (int n = 0; n < model.RunIn; n++)
                model.Step();

            Conditions told = Conditions.Blank();
            var moments = new WeatherMoment[places.Length];
            var lows = new List<CountedLow>();
            var lives = new Dictionary<object, Life>();
            var many = new[] { new Spread(0.0, 60.0, 60), new Spread(0.0, 60.0, 60) };     // how many lows and highs at once
            double began = model.Clock;
            long stepping = 0, looking = 0, sorting = 0, looks = 0;
            for (long n = 1; n <= steps; n++)
            {
                long then = Stopwatch.GetTimestamp();
                model.Step();
                stepping += Stopwatch.GetTimestamp() - then;
                if (n % every != 0)
                    continue;

                then = Stopwatch.GetTimestamp();
                model.Tell(told);
                told.Finish();
                if (told.Broken > 0)
                    throw new InvalidOperationException(told.Broken + " numbers of the conditions are no numbers (" + told.FirstBroken + ") at step " + n);
                double clock = model.Clock;
                Look(places, moments, told, clock, seconds, depth);
                looking += Stopwatch.GetTimestamp() - then;
                then = Stopwatch.GetTimestamp();
                Sort(places, moments, tallies, planet, clock, seconds, day, n * 2 > steps ? 1 : 0);
                Lows(model, lows, lives, many, clock, looks == 0);
                sorting += Stopwatch.GetTimestamp() - then;
                looks++;
            }

            watch.Stop();
            foreach (Place place in places)
            {
                Tally of = tallies[place.Climate];
                of.Never += place.LooksFalling == 0 ? place.Share : 0.0;
                of.DaysLooked += place.Looks * seconds / day * place.Share;
                for (int n = 0; n < Spells; n++)
                    of.Longest[n] = Math.Max(of.Longest[n], place.Run[n] > 0 ? place.Run[n] : 0);
            }

            double ms = 1000.0 / Stopwatch.Frequency;
            Say("Cost: " + N(watch.Elapsed.TotalSeconds, "0") + " s in all; a step " + N(stepping * ms / steps, "0.0") + " ms, a look at the whole planet " + N(looking * ms / Math.Max(looks, 1), "0.0") + " ms, the sorting of it " + N(sorting * ms / Math.Max(looks, 1), "0.0") + " ms.");
            Say(string.Empty);
            Limits();
            Tell(tallies, places, planet, depth, day, hour, lives, many, began, model.Clock);
            Conditions.Publish(told);
            using (ConditionsView now = Conditions.Take())
            {
                Say("What is said of some places at the end of it (WeatherWords.cs):");
                foreach (IGrouping<int, Place> climate in places.GroupBy(place => place.Climate).OrderBy(group => group.Key))
                    foreach (Place place in climate.Where((place, n) => n % Math.Max(climate.Count() / 3, 1) == climate.Count() / 6).Take(3))
                        Say("  " + ClimateKind.All[climate.Key].Letter + "  " + WeatherWords.Say(now, place.Way, place.Ground, planet.Ground, planet.Sun, Vector3.Zero, 2) + ".");
            }

            Conditions.Clear();
            Say(string.Empty);
            if (folder.Length == 0)
                return;
            string named = Path.Combine(folder, "climate" + tag);
            Table(named + ".tsv", tallies);
            string pictures = string.Empty;
            if (AskedWord("pictures", "yes") != "no")
            {
                Draw(named, tallies, places, planet, model, days);
                pictures = "pictures: " + Path.GetFileName(named) + "-mix.png, " + Path.GetFileName(named) + "-maps.png; ";
            }

            Say(pictures + "figures: " + Path.GetFileName(named) + ".tsv");
        }

        // What each place has just now. (This is the dear part, and no place knows of another: so on many threads.)
        private static void Look(Place[] places, WeatherMoment[] moments, Conditions told, double clock, double seconds, float depth)
        {
            const int Batch = 128;
            Parallel.For(0, (places.Length + Batch - 1) / Batch, batch =>
            {
                for (int n = batch * Batch; n < Math.Min((batch + 1) * Batch, places.Length); n++)
                {
                    Place place = places[n];
                    ref Condition c = ref told.Cells[place.Cell];
                    CellOdds odds = CellOdds.Of(ref c, depth);
                    // A shower stays over a place for as long as it takes to pass, and no longer than it rains at all; a storm is heard for as long as it takes to cross the
                    // country it is heard from. A lot is good for so long and then drawn anew: so showers come and go, and are not a flicker from one look to the next.
                    double wind = Math.Max(Math.Sqrt(c.WindE * c.WindE + c.WindN * c.WindN), 2.0);
                    if (clock > place.CloudUntil)
                    {
                        place.Lots.Cloud = place.Draw();
                        place.CloudUntil = clock + Math.Min(0.5 * depth / wind, 1800.0);
                    }

                    if (clock > place.ShowerUntil)
                    {
                        place.Lots.Shower = place.Draw();
                        place.ShowerUntil = clock + Math.Min(0.25 * depth / wind, 900.0);
                    }

                    if (clock > place.StormUntil)
                    {
                        place.Lots.Storm = place.Draw();
                        place.StormUntil = clock + Math.Min(2.0 * KindLimit.Hearing * depth / wind, 1800.0);
                    }

                    moments[n] = WeatherKinds.At(ref c, ref odds, place.Ground, depth, ref place.Lots);
                    place.East += c.WindE;
                    place.North += c.WindN;
                }
            });
        }

        // The moments put into their hours, the hours into their days, and everything added up.
        private static void Sort(Place[] places, WeatherMoment[] moments, Tally[] tallies, CountedPlanet planet, double clock, double seconds, double day, int half)
        {
            double turns = clock / day;
            Vector3 sun = (Vector3)planet.Sun.At(clock / planet.Speed);
            for (int n = 0; n < places.Length; n++)
            {
                Place place = places[n];
                Tally of = tallies[place.Climate];
                ref WeatherMoment moment = ref moments[n];
                long hour = (long)Math.Floor((turns + place.Later) * 24.0);
                if (hour != place.HourIs)
                {
                    HourEnds(place, of, hour, half);
                    place.HourIs = hour;
                }

                place.Hour.Add(ref moment, (float)seconds);
                place.Sun = Vector3.Dot(place.Way, sun) > 0f;

                bool falls = moment.Falls;
                place.Looks++;
                if (falls)
                    place.LooksFalling++;
                if (falls && !place.Fell && place.Looks > 1)
                    of.Starts += place.Share;
                place.Fell = falls;
                place.Cover += moment.Cover;
                place.Wind += moment.Wind;
                place.Air += moment.Air;
                of.Looks += place.Share;
                of.Falling += falls ? place.Share : 0.0;
                of.Hidden += moment.Cover * place.Share;
                of.Flashes += moment.Flashes * place.Share;
                of.Cover.Add(moment.Cover, place.Share);
                of.Wind.Add(moment.Wind, place.Share);
                of.Air.Add(moment.Air, place.Share);
            }
        }

        private static void HourEnds(Place place, Tally of, long next, int half)
        {
            place.HoursSeen++;
            // (The hour that was on when the count began is not a whole one: nor is its day.)
            if (place.HoursSeen > 2)
            {
                WeatherKind kind = place.Hour.Kind();
                of.Hours[(int)kind] += place.Share;
                of.Half[half][(int)kind] += place.Share;
                place.Hours[(int)kind]++;
                place.Counted++;
                place.Day.Add(kind, place.Hour.Cover, place.Sun);

                bool falls = WeatherKinds.Falls(kind), thunder = kind == WeatherKind.Thunder || kind == WeatherKind.ManyThunder;
                Spell(place, of, 0, kind == WeatherKind.Clear || kind == WeatherKind.Scattered);
                Spell(place, of, 1, !falls && !thunder);
                Spell(place, of, 2, falls || thunder);
                Spell(place, of, 3, thunder);
            }

            place.Hour = new HourTally();
            long day = Day(next);
            if (place.HourIs != long.MinValue && day != Day(place.HourIs))
            {
                if (place.DayWhole)
                    of.Days[(int)place.Day.Kind()] += place.Share;
                place.Day.Clear();
                place.DayWhole = true;
            }
        }

        private static long Day(long hour) => (long)Math.Floor(hour / 24.0);

        private static void Spell(Place place, Tally of, int which, bool on)
        {
            if (on)
            {
                place.Run[which]++;
                return;
            }

            if (place.Run[which] > 0)
            {
                of.Spell[which].Add(place.Run[which], place.Share);
                of.Longest[which] = Math.Max(of.Longest[which], place.Run[which]);
            }

            place.Run[which] = 0;
        }

        private static void Lows(ICountedWeather model, List<CountedLow> lows, Dictionary<object, Life> lives, Spread[] many, double clock, bool first)
        {
            model.Lows(lows);
            int low = 0, high = 0;
            foreach (CountedLow one in lows)
            {
                if (!lives.TryGetValue(one.Id, out Life life))
                    lives[one.Id] = life = new Life { Born = clock, Whole = !first };
                life.Seen = clock;
                life.Radius = one.Radius;
                if (Math.Abs(one.Strength) > Math.Abs(life.Strongest))
                    life.Strongest = one.Strength;
                // (One that has hardly begun, or has all but gone, is not one yet or no more.)
                if (one.Strength >= 3f)
                    low++;
                else if (one.Strength <= -3f)
                    high++;
            }

            many[0].Add(low + 0.5, 1.0);
            many[1].Add(high + 0.5, 1.0);
        }

        // ---- what came of it --------------------------------------------------------------------------------------------

        private static void Limits()
        {
            Say("What counts as what (WeatherKinds.cs, KindLimit):");
            foreach (KindLimit limit in KindLimit.All)
                Say("  " + limit.Name.PadRight(11) + N(limit.Value, "0.###").PadLeft(6) + "  " + limit.Means);
            Say(string.Empty);
        }

        private const int NameWide = 26, CellWide = 16;

        private static void Row(string name, IEnumerable<string> cells)
        {
            Say("  " + name.PadRight(NameWide) + string.Concat(cells.Select(cell => cell.PadLeft(CellWide))));
        }

        private static string Against(double value, Wanted wanted, ref int inside, ref int all)
        {
            all++;
            bool holds = wanted.Holds(Math.Round(value, 2));
            if (holds)
                inside++;
            return N(value, value < 9.95 ? "0.00" : "0.0") + (holds ? "  " : value > wanted.Most ? " +" : " -");
        }

        private static void Tell(Tally[] tallies, Place[] places, CountedPlanet planet, float depth, double day, double hour, Dictionary<object, Life> lives, Spread[] many, double began, double ended)
        {
            int[] kinds = Enumerable.Range(0, tallies.Length).Where(n => tallies[n].Places > 0).ToArray();
            Say("The climates it has:");
            foreach (int n in kinds)
                Say("  " + ClimateKind.All[n].Letter + "  " + ClimateKind.All[n].Name.PadRight(15) + (N(100.0 * tallies[n].Share, "0.0") + "%").PadLeft(6) + " of the planet, " + tallies[n].Places.ToString("#,0", Plain) + " places: " + ClimateKind.All[n].Where);
            Say(string.Empty);

            int inside = 0, all = 0;
            Say("Of all hours, how many in a hundred were what. + is more and - less than is wanted there (the next table):");
            Row(string.Empty, kinds.Select(n => ClimateKind.All[n].Name + "  "));
            for (int k = 0; k < WeatherKinds.Count; k++)
                Row(WeatherKinds.Names[k], kinds.Select(n => Against(tallies[n].Percent(tallies[n].Hours, (WeatherKind)k), ClimateKind.All[n].Hours[k], ref inside, ref all)));
            Row("fair (the first two)", kinds.Select(n => Against(Fair(tallies[n], tallies[n].Hours), ClimateKind.All[n].Fair, ref inside, ref all)));
            Row("rain, snow or thunder", kinds.Select(n => Against(Falls(tallies[n], tallies[n].Hours), ClimateKind.All[n].Falls, ref inside, ref all)));
            Row("cloud hides, % of the sky", kinds.Select(n => Against(100.0 * tallies[n].Hidden / Math.Max(tallies[n].Looks, 1e-9), ClimateKind.All[n].Hidden, ref inside, ref all)));
            Say(string.Empty);
            Say("What is wanted (ClimateKinds.cs):");
            Row(string.Empty, kinds.Select(n => ClimateKind.All[n].Name + "  "));
            for (int k = 0; k < WeatherKinds.Count; k++)
                Row(WeatherKinds.Names[k], kinds.Select(n => Range(ClimateKind.All[n].Hours[k])));
            Row("fair (the first two)", kinds.Select(n => Range(ClimateKind.All[n].Fair)));
            Row("rain, snow or thunder", kinds.Select(n => Range(ClimateKind.All[n].Falls)));
            Row("cloud hides, % of the sky", kinds.Select(n => Range(ClimateKind.All[n].Hidden)));
            Say(string.Empty);

            Say("Of all days, how many in a hundred were what:");
            Row(string.Empty, kinds.Select(n => ClimateKind.All[n].Name + "  "));
            for (int k = 0; k < DayNames.Length; k++)
                Row(DayNames[k], kinds.Select(n => Against(OfDays(tallies[n], k), ClimateKind.All[n].Days[k], ref inside, ref all)));
            for (int k = 0; k < DayNames.Length; k++)
                Row("  wanted: " + DayNames[k], kinds.Select(n => Range(ClimateKind.All[n].Days[k])));
            for (int k = 0; k < WeatherKinds.Count; k++)
                Row("  by kind: " + WeatherKinds.Names[k], kinds.Select(n => N(tallies[n].Percent(tallies[n].Days, (WeatherKind)k), "0.0") + "  "));
            Say(string.Empty);
            Say("Hours misplaced (of a kind that there are more of than is wanted, in a hundred):");
            Row(string.Empty, kinds.Select(n => ClimateKind.All[n].Name + "  "));
            Row("misplaced", kinds.Select(n => N(Misplaced(tallies[n], ClimateKind.All[n]), "0.0") + "  "));
            Say(string.Empty);
            Say("INSIDE WHAT IS WANTED: " + inside + " of " + all + " figures; over the whole planet " + N(kinds.Sum(n => tallies[n].Share * Misplaced(tallies[n], ClimateKind.All[n])), "0.0") + " of 100 hours are misplaced.");
            // (How far the count can be trusted: the same for the first half of it and for the second.)
            double worst = 0.0;
            string where = string.Empty;
            foreach (int n in kinds.Where(n => tallies[n].Share >= 0.02))
            {
                for (int k = 0; k < WeatherKinds.Count; k++)
                {
                    double apart = Math.Abs(tallies[n].Percent(tallies[n].Half[0], (WeatherKind)k) - tallies[n].Percent(tallies[n].Half[1], (WeatherKind)k));
                    if (apart <= worst)
                        continue;
                    worst = apart;
                    where = WeatherKinds.Names[k] + ", " + ClimateKind.All[n].Name;
                }
            }

            Say("How settled it is: between the first half of the time and the second no share of hours differs by more than " + N(worst) + " points (" + where + ").");
            Say(string.Empty);

            double minutes = hour / planet.Speed / 60.0;        // (of the player's own time)
            Say("How it comes and goes (an hour is " + N(minutes, "0.##") + " min of the player's time):");
            Row(string.Empty, kinds.Select(n => ClimateKind.All[n].Name + "  "));
            Row("of the time it falls, %", kinds.Select(n => N(100.0 * tallies[n].Falling / Math.Max(tallies[n].Looks, 1e-9), "0.0") + "  "));
            Row("it begins to fall, a day", kinds.Select(n => N(tallies[n].Starts / Math.Max(tallies[n].DaysLooked, 1e-9), "0.00") + "  "));
            Row("places nothing fell on, %", kinds.Select(n => N(100.0 * tallies[n].Never / Math.Max(tallies[n].Share, 1e-9), "0.0") + "  "));
            for (int k = 0; k < Spells; k++)
            {
                int which = k;
                Say("  Spells of " + SpellNames[k] + ", hours: the middling one; nine in ten are no longer than; the longest");
                Row(string.Empty, kinds.Select(n => tallies[n].Spell[which].All > 0.0 || tallies[n].Longest[which] > 0.0
                    ? (tallies[n].Spell[which].All > 0.0 ? N(tallies[n].Spell[which].Under(0.5), "0") + "; " + N(tallies[n].Spell[which].Under(0.9), "0") : "-; -") + "; " + N(tallies[n].Longest[which], "0") + "  " : "none  "));
            }

            Say(string.Empty);
            Say("How much of it there is: one in twenty is under / the middling / one in twenty is over");
            Row(string.Empty, kinds.Select(n => ClimateKind.All[n].Name + "  "));
            Row("wind at the cloud, m/s", kinds.Select(n => tallies[n].Wind.Says("0.0") + "  "));
            Row("cloud hides, % of the sky", kinds.Select(n => tallies[n].Cover.Says("0", 100.0) + "  "));
            Row("degrees C at the ground", kinds.Select(n => tallies[n].Air.Says("0") + "  "));
            Say(string.Empty);

            Say("Lows and highs:");
            double turnOver = planet.Facts.Radius / 10.0;       // (how long air at 10 m/s takes over one radius)
            for (int sign = 1; sign >= -1; sign -= 2)
            {
                Life[] these = lives.Values.Where(life => life.Strongest * sign >= 3f).ToArray(), whole = these.Where(life => life.Whole && life.Seen < ended - 1.0).ToArray();
                Spread count = many[sign > 0 ? 0 : 1];
                string name = sign > 0 ? "lows " : "highs";
                if (these.Length == 0)
                {
                    Say("  " + name + ": none.");
                    continue;
                }

                double[] wide = these.Select(life => (double)life.Radius / planet.Facts.Radius).OrderBy(v => v).ToArray(), strong = these.Select(life => Math.Abs((double)life.Strongest)).OrderBy(v => v).ToArray(), old = whole.Select(life => life.Seen - life.Born).OrderBy(v => v).ToArray();
                Say("  " + name + ": " + N(count.Mean - 0.5) + " at once (from " + N(Math.Floor(count.Under(0.02)), "0") + " to " + N(Math.Floor(count.Under(0.98)), "0") + "); from the middle to the strongest wind " + Three(wide, 1.0, "0.00") + " of the planet's radius (" + Three(wide, planet.Facts.Radius / 1000.0, "0.#") + " km); strongest wind " + Three(strong, 1.0, "0") + " m/s;");
                Say("         " + these.Length + " in all, " + N(these.Length / ((ended - began) / day), "0.00") + " a day; they live " + (old.Length > 0 ? Three(old, 1.0 / hour, "0") + " hours of the planet's day, " + Three(old, 1.0 / 3600.0, "0.0") + " h of the weather's clock, " + Three(old, 1.0 / turnOver, "0.0") + " times what air at 10 m/s takes over one radius" : "longer than this count") + " (" + old.Length + " seen from beginning to end).");
            }

            Say(string.Empty);
        }

        private static string Three(double[] sorted, double scale, string form)
        {
            return N(sorted[(int)(0.1 * (sorted.Length - 1))] * scale, form) + " / " + N(sorted[sorted.Length / 2] * scale, form) + " / " + N(sorted[(int)(0.9 * (sorted.Length - 1) + 0.5)] * scale, form);
        }

        private static string Range(Wanted wanted) => N(wanted.Least, "0.##") + " to " + N(wanted.Most, "0.##") + "  ";

        private static readonly string[] DayNames = { "fair days", "grey, dry days", "wet, no thunder", "days with thunder", "with frequent thunder" };

        private static double Fair(Tally of, double[] all) => of.Percent(all, WeatherKind.Clear, WeatherKind.Scattered);

        // How many hours in a hundred are of a kind that the climate has more of than is wanted: one figure for how far off a climate is, and 0 where all twelve are inside.
        private static double Misplaced(Tally of, ClimateKind kind)
        {
            return Enumerable.Range(0, WeatherKinds.Count).Sum(k => Math.Max(of.Percent(of.Hours, (WeatherKind)k) - kind.Hours[k].Most, 0.0));
        }

        private static double Falls(Tally of, double[] all) => of.Percent(all, WeatherKind.Drizzle, WeatherKind.Steady, WeatherKind.Showers, WeatherKind.Thunder, WeatherKind.ManyThunder, WeatherKind.Snow);

        // The days by the five groups that are wanted so and so often.
        private static double OfDays(Tally of, int group)
        {
            switch (group)
            {
                case 0: return Fair(of, of.Days);
                case 1: return of.Percent(of.Days, WeatherKind.Broken, WeatherKind.Overcast, WeatherKind.Fog, WeatherKind.Dust);
                case 2: return of.Percent(of.Days, WeatherKind.Drizzle, WeatherKind.Steady, WeatherKind.Showers, WeatherKind.Snow);
                case 3: return of.Percent(of.Days, WeatherKind.Thunder, WeatherKind.ManyThunder);
                default: return of.Percent(of.Days, WeatherKind.ManyThunder);
            }
        }

        // The same figures for another program to read: one to a line, with what is wanted.
        private static void Table(string path, Tally[] tallies)
        {
            var lines = new List<string> { "climate\tof\twhat\tcounted\tleast\tmost\tholds" };
            for (int n = 0; n < tallies.Length; n++)
            {
                if (tallies[n].Places == 0)
                    continue;
                ClimateKind kind = ClimateKind.All[n];
                Tally of = tallies[n];
                for (int k = 0; k < WeatherKinds.Count; k++)
                    Put(lines, kind, "hours", WeatherKinds.Names[k], of.Percent(of.Hours, (WeatherKind)k), kind.Hours[k]);
                Put(lines, kind, "hours", "fair", Fair(of, of.Hours), kind.Fair);
                Put(lines, kind, "hours", "rain, snow or thunder", Falls(of, of.Hours), kind.Falls);
                Put(lines, kind, "sky", "cloud hides", 100.0 * of.Hidden / Math.Max(of.Looks, 1e-9), kind.Hidden);
                for (int k = 0; k < DayNames.Length; k++)
                    Put(lines, kind, "days", DayNames[k], OfDays(of, k), kind.Days[k]);
                for (int k = 0; k < WeatherKinds.Count; k++)
                    lines.Add(kind.Name + "\tdays by kind\t" + WeatherKinds.Names[k] + "\t" + N(of.Percent(of.Days, (WeatherKind)k), "0.000") + "\t\t\t");
            }

            File.WriteAllLines(path, lines);
        }

        private static void Put(List<string> lines, ClimateKind kind, string of, string what, double value, Wanted wanted)
        {
            lines.Add(kind.Name + "\t" + of + "\t" + what + "\t" + N(value, "0.000") + "\t" + N(wanted.Least, "0.###") + "\t" + N(wanted.Most, "0.###") + "\t" + (wanted.Holds(Math.Round(value, 2)) ? "yes" : value > wanted.Most ? "more" : "less"));
        }
    }
}
