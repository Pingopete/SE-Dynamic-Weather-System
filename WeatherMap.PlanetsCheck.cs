using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    // The new weather on one planet after another, as the plugin runs it, outside the game (tools\weather-list.ps1): what weather each has, its first
    // seconds, and what becomes of them when the ground, first read coarsely, has been read in full.
    internal sealed partial class WeatherMap
    {
        // What was asked for, as name=value with ; between.
        private sealed class Planned
        {
            private readonly Dictionary<string, string> _asked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public Planned(string asked)
            {
                foreach (string one in asked.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                    _asked[one.Substring(0, one.IndexOf('=')).Trim()] = one.Substring(one.IndexOf('=') + 1).Trim();
            }

            public string Word(string name, string usual = "") => _asked.TryGetValue(name, out string word) && word.Length > 0 ? word : usual;

            public float Number(string name, float usual) => Word(name).Length > 0 ? float.Parse(Word(name), NumberStyles.Float, CultureInfo.InvariantCulture) : usual;
        }

        // A planet with the facts its definition gives it, on the ground that was read of it, given out as the record of where we are; and its new weather, not begun yet.
        private static WeatherMap OfPlanet(Planned asked, MadeUpTime time, string ground)
        {
            Setup();
            GroundSurvey survey = GroundSurvey.Open(ground, 0L);
            float radius = asked.Number("radius", survey.Radius), low = survey.LowGround * (radius / survey.Radius);
            string sky = asked.Word("sky");
            PlanetAir.Test = sky.Length > 0 ? sky.Split(' ').Select(one => float.Parse(one, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray() : null;
            PlanetFacts facts = Planets.MadeUpFacts(radius, 0f, asked.Number("gravity", 1f), asked.Number("density", 1f));
            facts.Key = survey.Key;
            facts.Name = facts.Kind = survey.Name;
            facts.Level = asked.Word("level", "Cozy");
            facts.HillMin = asked.Number("hillmin", -0.01f);
            facts.HillMax = asked.Number("hillmax", 0.12f);
            facts.MinRadius = radius * (1f + facts.HillMin);
            facts.MaxRadius = radius * (1f + facts.HillMax);
            facts.Span = facts.MaxRadius - facts.MinRadius;
            facts.AirLimit = asked.Number("limit", 2f) * facts.HillMax * radius;
            Planets.AirMadeWhole(facts, new List<string>());
            PlanetAir.Test = null;
            Planets.GivenOut(facts, SunPath.MadeUp, low);
            Resolved.Fresh();
            var made = new WeatherMap { _new = true, _radius = radius, _name = survey.Name, _seed = TestSeed ^ NewMark, _span = facts.Span, _lowGround = low, _lowShare = (low - facts.MinRadius) / Math.Max(facts.Span, 1f), _time = time };
            made.GroundKnown();
            time.Weather = made;
            time.Seed = made._seed;
            return made;
        }

        // The mean over the planet, by area.
        private static double Mean(Func<int, float> of)
        {
            double sum = 0.0, all = 0.0;
            for (int y = 0; y < FineH; y++)
            {
                double row = 0.0;
                for (int at = y * FineW, end = at + FineW; at < end; at++)
                    row += of(at);
                sum += row * FineCos[y];
                all += FineW * FineCos[y];
            }

            return sum / all;
        }

        // Every number of the conditions as they are now, put in order as for the drawing. How many of them were none, and were made whole.
        private int Broken(Conditions into)
        {
            FillNew(into);
            into.Finish();
            return into.Broken;
        }

        public static readonly string[] ShareNames = { "clear", "scattered", "broken", "overcast", "fog", "drizzle", "steady rain", "showers", "thunder" };

        // What the list calls desert: dry ground that is loose enough to blow away.
        private static bool Desert(AirGround land, int at) => land.Water[at] < 0.2f && land.Dust[at] > 0.3f;

        /// <summary>
        /// One planet's new weather, begun as the game begins it and run on for so many of the sun's days at time speed 1, step by step, and what share of the time
        /// each kind of weather has. (Dust blows besides: wherever the conditions have more than a tenth of it.) It is counted as in section 12 of docs-research\refactor\build-model.md, so that the two tables can be laid side by side: the first third is
        /// thrown away; at every seventh step each place has a share under showers and under thunder, and the rest of it is the first of these that fits: steady rain (over
        /// 0.1), fog (over 0.5), drizzle (over 0.2), overcast (cover over 0.85), broken (over 0.5), scattered (over 0.08), clear. `asked`: ground, radius, gravity, level,
        /// density, limit, hillmin, hillmax, sky, days. The first line it gives is the row of the table, and the rest what there is to say of it.
        /// </summary>
        public static string WeatherOf(string asked)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var said = new StringBuilder();
            var plan = new Planned(asked);
            float speed = WeatherState.SkySpeed;
            WeatherMap was = _now;
            try
            {
                WeatherState.SkySpeed = 1f;
                Conditions.Clear();
                var time = new MadeUpTime();
                WeatherMap weather = OfPlanet(plan, time, plan.Word("ground"));
                _now = weather;
                long began = Stopwatch.GetTimestamp();
                weather.Prepared(_generation);
                double took = (Stopwatch.GetTimestamp() - began) / (double)Stopwatch.Frequency;
                if (!time.All.Any())
                    time.Go(0.05);
                AirModel air = weather._air;
                PlanetFacts facts = Planets.Now.Sky;
                double first = Mean(at => air.Cover[at]);

                double day = 7200.0, days = plan.Number("days", 8f);
                int steps = (int)Math.Ceiling(days * day / air.Dt), broken = 0, looks = 0;
                Conditions told = Conditions.Blank();
                broken += weather.Broken(told);
                var share = new double[ShareNames.Length];
                double cover = 0.0, warm = 0.0, wind = 0.0, snow = 0.0, falls = 0.0, lows = 0.0, high = 0.0, coldest = 1e9, warmest = -1e9, hardest = 0.0, tallest = 0.0, dusty = 0.0, over = 0.0, lids = 0.0, blows = 0.0, desertWet = 0.0, desertClear = 0.0;
                double ends = facts.Radius + facts.AirLimit - weather._lowGround;     // how far over the low ground the game's air ends
                int tellings = 0;
                var row = new double[FineH][];
                for (int n = 1; n <= steps; n++)
                {
                    air.Threads = QuickThreads;
                    weather.Step();
                    if (n * 3 <= steps || n % 7 != 0)
                        continue;
                    looks++;
                    System.Threading.Tasks.Parallel.For(0, FineH, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = QuickThreads }, y =>
                    {
                        var sum = new double[20];
                        for (int at = y * FineW, end = at + FineW; at < end; at++)
                        {
                            float under = Math.Min(air.Thunder[at], air.Showers[at]), left = 1f - air.Showers[at], steady = air.Steady[at], drizzle = air.Drizzle[at], cloud = air.Cover[at];
                            sum[8] += under;
                            sum[7] += air.Showers[at] - under;
                            int kind = steady > 0.1f ? 6 : air.Fog[at] > 0.5f ? 4 : drizzle > 0.2f ? 5 : cloud > 0.85f ? 3 : cloud > 0.5f ? 2 : cloud > 0.08f ? 1 : 0;
                            sum[kind] += left;
                            if (Desert(weather._land, at))
                            {
                                sum[18] += air.Showers[at] + (kind == 5 || kind == 6 ? left : 0f);
                                sum[19] += kind == 0 ? left : 0f;
                            }

                            sum[9] += cloud;
                            sum[10] += air.Ts[at];
                            float ground = (float)Math.Sqrt(air.GroundE[at] * air.GroundE[at] + air.GroundN[at] * air.GroundN[at]);
                            sum[11] += ground;
                            sum[15] = Math.Max(sum[15], ground);
                            float fall = steady + 0.35f * drizzle + air.Showers[at];
                            sum[12] += fall;
                            sum[13] += fall * Land.Cold(air.Ts[at]);
                            sum[14] += air.HighCover[at];
                            sum[16] = Math.Min(at == y * FineW ? 1e9 : sum[16], air.Ts[at]);
                            sum[17] = Math.Max(at == y * FineW ? -1e9 : sum[17], air.Ts[at]);
                        }

                        row[y] = sum;
                    });
                    double all = 0.0;
                    for (int y = 0; y < FineH; y++)
                        all += FineCos[y] * FineW;
                    for (int y = 0; y < FineH; y++)
                    {
                        double area = FineCos[y] / all;
                        for (int k = 0; k < share.Length; k++)
                            share[k] += row[y][k] * area;
                        cover += row[y][9] * area;
                        warm += row[y][10] * area;
                        wind += row[y][11] * area;
                        falls += row[y][12] * area;
                        snow += row[y][13] * area;
                        high += row[y][14] * area;
                        desertWet += row[y][18] * area;
                        desertClear += row[y][19] * area;
                        hardest = Math.Max(hardest, row[y][15]);
                        coldest = Math.Min(coldest, row[y][16]);
                        warmest = Math.Max(warmest, row[y][17]);
                    }

                    lows += air.LowCount;
                    if (looks % 5 == 1)
                    {
                        broken += weather.Broken(told);
                        for (int at = 0; at < FN; at++)
                        {
                            tallest = Math.Max(tallest, told.Cells[at].Top);
                            dusty = Math.Max(dusty, told.Cells[at].Dust);
                        }

                        tellings++;
                        over += Mean(at => told.Cells[at].Top > ends ? 1f : 0f);
                        lids += Mean(at => told.Cells[at].Lid > ends ? 1f : 0f);
                        blows += Mean(at => told.Cells[at].Dust > 0.1f ? 1f : 0f);
                    }
                }

                broken += weather.Broken(told);
                double per = 1.0 / Math.Max(looks, 1), water = Mean(at => weather._land.Water[at]), dry = Mean(at => Desert(weather._land, at) ? 1f : 0f), ice = Mean(at => weather._land.Frozen[at] > 0.5f ? 1f : 0f);
                string P(double value) => (100.0 * value).ToString("0.0", c);
                said.Append("| " + weather._name + ", " + (weather._radius / 1000f).ToString("0.#", c) + " km | " + air.Air.ToString("0.##", c) + " | " + string.Join(" | ", share.Select(one => P(one * per))) + " | " + (warm * per).ToString("0", c) + " | " + (cover * per).ToString("0.00", c)
                    + " | " + (high * per).ToString("0.00", c) + " | " + P(blows / Math.Max(tellings, 1)) + " | " + (wind * per).ToString("0.0", c) + " | " + (100.0 * snow / Math.Max(falls, 1e-9)).ToString("0", c) + " | " + (lows * per).ToString("0", c) + " |\n");
                said.Append("  " + facts.Level + ", " + facts.SurfaceGravity.ToString("0.##", c) + " g, weather " + (air.Depth / 1000f).ToString("0.0", c) + " km deep (x" + Resolved.Now.Planet.AirDepth.ToString("0.00", c) + "); desert on " + P(dry) + "% of it, ice and snow on " + P(ice) + "%, the ground gives "
                    + water.ToString("0.00", c) + " of water; " + weather._runInWhole + " quick steps in " + took.ToString("0.0", c) + " s on " + QuickThreads + " threads, cover then " + first.ToString("0.00", c) + "; " + steps + " steps of " + air.Dt.ToString("0", c) + " s, " + looks + " looks; "
                    + coldest.ToString("0", c) + " to " + warmest.ToString("0", c) + " C, the hardest wind on the ground " + hardest.ToString("0", c) + " m/s, the highest top " + (tallest / 1000.0).ToString("0.0", c) + " km over the low ground, where the game's air ends " + (ends / 1000.0).ToString("0.0", c) + " km up (a storm could stand above it over " + P(over / Math.Max(tellings, 1)) + "% of the ground, ordinary cloud over "
                    + P(lids / Math.Max(tellings, 1)) + "%), dust at the most " + dusty.ToString("0.00", c) + "\n");

                void Line(bool holds, string what)
                {
                    if (!holds)
                        said.Append("  FAULT  ").Append(weather._name).Append(": ").Append(what).Append('\n');
                }

                double rains = (share[5] + share[6] + share[7] + share[8]) * per;
                if (dry > 0.02 && dry < 0.98)
                    said.Append("  the desert of it is clear for " + P(desertClear * per / dry) + "% of the time, with rain or snow for " + P(desertWet * per / dry) + "%; the rest is clear for " + P((share[0] * per - desertClear * per) / (1.0 - dry)) + "%, with rain or snow for " + P((rains - desertWet * per) / (1.0 - dry)) + "%\n");
                double thunder = share[8] * per, mean = cover * per, degrees = warm * per;
                Line(broken == 0, broken + " numbers of the conditions are none");
                Line((mean > 0.005 || blows > 0.005 * tellings) && mean < 0.85, "cover of " + mean.ToString("0.00", c) + " on the mean: " + (mean < 0.5 ? "no weather to speak of, and no dust either" : "never to be seen through"));
                Line(rains < 0.35, "it rains or snows for " + P(rains) + "% of the time");
                Line(rains > 0.0005 || dry > 0.9 || water < 0.1, "nothing ever falls");     // (where all of the ground is desert, or there is no water in it, nothing need fall)
                Line(degrees > -90.0 && degrees < 60.0, "it is " + degrees.ToString("0", c) + " degrees on the mean");
                Line(wind * per < 15.0, "the wind on the ground is " + (wind * per).ToString("0", c) + " m/s on the mean");
                for (int k = 2; k < share.Length; k++)
                    Line(share[k] * per < 0.5, ShareNames[k] + " for more than half of the time");
                Line(degrees > -20.0 || snow > 0.95 * falls && thunder < 0.003, "it is frozen, and yet " + (100.0 - 100.0 * snow / Math.Max(falls, 1e-9)).ToString("0", c) + "% of what falls is rain, and there is thunder for " + P(thunder) + "% of the time");
                // (The desert itself, not the planet: what falls on the damp land beside it is no fault.)
                Line(dry < 0.05 || desertClear * per / dry > 0.5 && desertWet * per / dry < 0.05, "its desert is clear for only " + P(desertClear * per / dry) + "% of the time, with rain or snow for " + P(desertWet * per / dry) + "%");
            }
            finally
            {
                WeatherState.SkySpeed = speed;
                _generation++;
                _now = was;
                Conditions.Clear();
                GroundSurvey.Reset();
            }

            return said.ToString();
        }

        /// <summary>
        /// The first seconds of a planet's weather: the quick start as the game takes it, how many steps it is and how long they take here; whether the weather is then what it goes on to be (the mean cover,
        /// against what it is five hundred quick steps later); and that its clock is the world's.
        /// </summary>
        public static string FirstSeconds(string asked)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var said = new StringBuilder();
            void Line(bool holds, string what) => said.Append(holds ? "  ok     " : "  FAULT  ").Append(what).Append('\n');
            var plan = new Planned(asked);
            float speed = WeatherState.SkySpeed;
            WeatherMap was = _now;
            try
            {
                WeatherState.SkySpeed = 1f;
                Conditions.Clear();
                var time = new MadeUpTime { StepTakes = 0.012 };
                WeatherMap weather = OfPlanet(plan, time, plan.Word("ground"));
                _now = weather;
                long began = Stopwatch.GetTimestamp();
                weather.Prepared(_generation);
                double took = (Stopwatch.GetTimestamp() - began) / (double)Stopwatch.Frequency;
                AirModel air = weather._air;

                // (How long it takes depends on what else the PC does. The quickest tenth of the steps had it to themselves, near enough: at their pace it takes what it takes on a PC left alone.)
                double[] each = time.Done.Skip(1).Zip(time.Done, (a, b) => (a - b) / (double)Stopwatch.Frequency).OrderBy(one => one).ToArray();
                double alone = each.Length > 0 ? each[each.Length / 10] * weather._runInWhole : took;
                time.Go(0.05);
                double off = weather._sky.WorldAt(time.All[0].Clock) - (time.World - time.Seconds + time.All[0].At);
                double first = Mean(at => air.Cover[at]), rain = Mean(at => air.Steady[at] > 0.1f ? 1f : 0f);
                float ordinary = air.Dt;
                air.Pace(true, 0f);
                air.Threads = QuickThreads;
                var later = new List<double>();
                var rains = new List<double>();
                for (int n = 1; n <= 500; n++)
                {
                    weather.Step();
                    if (n % 25 == 0)
                    {
                        later.Add(Mean(at => air.Cover[at]));
                        rains.Add(Mean(at => air.Steady[at] > 0.1f ? 1f : 0f));
                    }
                }

                Line(Math.Abs(first - later[later.Count - 1]) < 0.08 && Math.Min(took, alone) < 2.5, weather._name + " at " + (weather._radius / 1000f).ToString("0.#", c) + " km: " + weather._runInWhole + " quick steps of " + air.Dt.ToString("0", c) + " s (" + (weather._runInWhole * air.Dt / air.Crossing).ToString("0.0", c)
                    + " times over the air goes a radius) in " + took.ToString("0.00", c) + " s on " + QuickThreads + " threads, with whatever else this PC is doing (and in " + alone.ToString("0.00", c) + " s at the pace of the quickest tenth of them); cover over the planet is then " + first.ToString("0.00", c) + ", and " + later[later.Count - 1].ToString("0.00", c)
                    + " after 500 more (between " + later.Min().ToString("0.00", c) + " and " + later.Max().ToString("0.00", c) + " on the way); steady rain over " + (100.0 * rain).ToString("0.0", c) + "% and " + (100.0 * rains[rains.Count - 1]).ToString("0.0", c) + "%; a step is " + ordinary.ToString("0", c) + " s from then on");
                Line(Math.Abs(off) < 0.05, "and the moment shown first is the world's own to " + Math.Abs(off).ToString("0.000", c) + " s");
            }
            finally
            {
                WeatherState.SkySpeed = speed;
                _generation++;
                _now = was;
                Conditions.Clear();
                GroundSurvey.Reset();
            }

            return said.ToString();
        }

        /// <summary>
        /// The weather begins on the first, coarse reading of the ground, and the finer ones come in while it runs: what is shown may not jump. It is looked at ten times a second, at time speed 1 and at 120, at
        /// a few thousand places: how far the cloud there moves in a tenth of a second, against how far it moves when no finer reading comes.
        /// </summary>
        public static string GroundTaken(string asked)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var said = new StringBuilder();
            void Line(bool holds, string what) => said.Append(holds ? "  ok     " : "  FAULT  ").Append(what).Append('\n');
            var plan = new Planned(asked);
            float speed = WeatherState.SkySpeed;
            WeatherMap was = _now;
            string whole = plan.Word("ground"), stem = whole.Substring(0, whole.Length - ".ground".Length);
            try
            {
                var ways = new List<Vector3>();
                for (int n = 0; n < 3000; n++)
                {
                    double up = 1.0 - (n + 0.5) / 1500.0, round = n * 2.39996323, flat = Math.Sqrt(1.0 - up * up);
                    ways.Add(new Vector3((float)(flat * Math.Cos(round)), (float)up, (float)(flat * Math.Sin(round))));
                }

                foreach (float at in new[] { 1f, 120f })
                {
                    WeatherState.SkySpeed = at;
                    Conditions.Clear();
                    var time = new MadeUpTime();
                    WeatherMap weather = OfPlanet(plan, time, stem + ".coarse.ground");
                    _now = weather;
                    weather.Prepared(_generation);
                    weather.Passes(1.0);
                    float[] low = null, basis = null;

                    // So many seconds of play: the greatest mean change of the cover in a tenth of a second, the greatest at one place, the greatest of a base that has cloud over it, and the greatest move of the mean cover in ten steps or looks of the model.
                    string Play(double seconds, out double mean, out double one, out double height, out double tenSteps)
                    {
                        mean = one = height = tenSteps = 0.0;
                        var means = new List<double>();
                        for (int n = 0; n < (int)(seconds * 10.0); n++)
                        {
                            weather.Passes(0.1);
                            means.Add(Mean(cell => weather._air.Cover[cell]));
                            using (ConditionsView now = Conditions.Take(time.Now))
                            {
                                var cover = new float[ways.Count];
                                var bases = new float[ways.Count];
                                double sum = 0.0;
                                for (int k = 0; k < ways.Count; k++)
                                {
                                    Condition here = now.At(ways[k]);
                                    cover[k] = here.Low;
                                    bases[k] = here.Base;
                                    if (low == null)
                                        continue;
                                    double moved = Math.Abs(cover[k] - low[k]);
                                    sum += moved;
                                    one = Math.Max(one, moved);
                                    if (here.Low > 0.1f && low[k] > 0.1f)
                                        height = Math.Max(height, Math.Abs(bases[k] - basis[k]) / now.Depth);
                                }

                                mean = Math.Max(mean, sum / ways.Count);
                                low = cover;
                                basis = bases;
                            }
                        }

                        // (Ten steps of the model, or of its looks at the ground, which come twice a second where the steps are further apart.)
                        int ten = (int)Math.Ceiling(10.0 * 10.0 / Math.Max(at / weather._air.Dt, 2.0));
                        for (int n = ten; n < means.Count; n++)
                            tenSteps = Math.Max(tenSteps, Math.Abs(means[n] - means[n - ten]));
                        return mean.ToString("0.00000", c) + " on the mean, " + one.ToString("0.000", c) + " at one place, its base " + (100.0 * height).ToString("0.0", c) + "% of the weather's depth";
                    }

                    string quiet = Play(20.0, out double meanQuiet, out double oneQuiet, out double highQuiet, out double tenQuiet);
                    double before = Mean(cell => weather._air.Cover[cell]);
                    GroundSurvey.Open(stem + ".refining.ground", 0L);
                    // (Until it is taken up, and the step that did it has been shown to its end.)
                    double spell = EasedOver + 5.0 + 2.5 * weather._air.Dt / at;
                    string second = Play(spell, out double meanSecond, out double oneSecond, out double highSecond, out double tenSecond);
                    bool there = !weather._land.Moving;
                    double between = Mean(cell => weather._air.Cover[cell]);
                    GroundSurvey.Open(whole, 0L);
                    string third = Play(spell, out double meanThird, out double oneThird, out double highThird, out double tenThird);
                    there &= !weather._land.Moving;
                    double after = Mean(cell => weather._air.Cover[cell]);
                    Line(there && Math.Max(tenSecond, tenThird) < 0.03 && Math.Max(meanSecond, meanThird) < 2.0 * meanQuiet + 0.002 && Math.Max(oneSecond, oneThird) < 2.0 * oneQuiet + 0.05, weather._name + " at time speed " + at.ToString("0", c) + ": in a tenth of a second the cover that is shown moves by at the most "
                        + quiet + " while the ground stays as it is; " + second + " while the first full reading is taken up; " + third + " while the last is. Over the planet it was " + before.ToString("0.000", c) + ", then " + between.ToString("0.000", c) + ", then " + after.ToString("0.000", c)
                        + "; in any ten steps or looks it moved by " + tenQuiet.ToString("0.0000", c) + ", " + tenSecond.ToString("0.0000", c) + " and " + tenThird.ToString("0.0000", c));
                }
            }
            finally
            {
                WeatherState.SkySpeed = speed;
                _generation++;
                _now = was;
                Conditions.Clear();
                GroundSurvey.Reset();
            }

            return said.ToString();
        }
    }
}
