using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Everything on the processor that goes by the new clouds, tried outside the game (tools\falls-check.ps1): that it finds the
    /// same rain at a place as the shaders draw there, and the storms where they are drawn; that the showers of the whole planet
    /// come to what the model has them come to; that what lies on the ground does not go by where the camera is; how often it
    /// flashes; and in what order a storm's gusts, rain and flashes come to somebody who stands in its way.
    ///
    /// It sets what it needs of the plugin's state and does not put it back: it is for a process that does nothing else.
    /// Nothing here runs in the game.
    /// </summary>
    internal static partial class FallsCheck
    {
        private static CultureInfo Plain => CultureInfo.InvariantCulture;
        private static List<string> _said;

        private static void Say(string line) { _said.Add(line); }

        private static void Judge(bool good, string line) { _said.Add((good ? "  ok     " : "  FAULT  ") + line); }

        private static string N(double value, string form = "0.###") { return value.ToString(form, Plain); }

        /// <summary>The parts asked for, each a word of `parts`: card, map, ground, flashes, often, order, heard, mixed. On a thread of its own with a deep stack.</summary>
        public static string Run(string parts)
        {
            _said = new List<string>();
            var thread = new Thread(() =>
            {
                foreach (string part in parts.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries))
                    try
                    {
                        Sky.TestScene = Sky.TestRainAgree = 0f;
                        Conditions.Clear();
                        CloudCells.Clear();
                        CloudShowers.Clear();
                        GroundRecord.Reset();
                        Resolved.Fresh();
                        long began = Stopwatch.GetTimestamp();
                        switch (part)
                        {
                            case "card": Card(); break;
                            case "pacing":
                                // (In software a sky with fewer domes, taken to be so much the dearer: as many pieces, in a time that can be waited for.)
                                Scene(Sky.TestHardware > 0.5f ? 3 : 8, Middle, CellRule.StockDepth);
                                MapWork.TestDear = Sky.TestHardware > 0.5f ? 1f : 6f;
                                Say(Sky.CheckPacing(Middle));
                                break;
                            case "maps": TheMaps(); break;
                            case "shown": TheShown(); break;
                            case "resize":
                                Scene(8, Middle, 0.3f * CellRule.StockDepth);
                                Say(Sky.CheckRims(Middle, true));
                                break;
                            case "rims":
                                Scene(3, Middle, CellRule.StockDepth);
                                Say(Sky.CheckRims(Middle));
                                break;
                            case "map": TheMap(); break;
                            case "ground": TheGround(); break;
                            case "flashes": Flashes(); break;
                            case "often": Often(); break;
                            case "order": Order(); break;
                            case "heard": Heard(); break;
                            case "mixed": Mixed(); break;
                            case "gusts": GustField(); break;
                            case "forecast":
                                Scene(Sky.TestHardware > 0.5f ? 3 : 8, Middle, CellRule.StockDepth);
                                MapWork.TestDear = Sky.TestHardware > 0.5f ? 1f : 6f;
                                Say(Sky.CheckForecast(Middle));
                                break;
                            default: Judge(false, "there is no part \"" + part + "\""); break;
                        }

                        Say("  (" + part + ": " + N((Stopwatch.GetTimestamp() - began) / (double)Stopwatch.Frequency, "0") + " s)");
                    }
                    catch (Exception ex)
                    {
                        Judge(false, "the check itself stopped in " + part + ": " + ex);
                    }
            }, 64 * 1024 * 1024);
            thread.Start();
            thread.Join();
            return string.Join("\n", _said);
        }

        // ---- the drawing of the cloud maps, shared out over the frames ----

        // What there is to draw under each kind of sky, and a minute of it: as it was done before 23 December 2026 and as it is done now. Nothing is drawn.
        private static void TheMaps()
        {
            const float half = 3200f, outward = 1249.17f, stands = 121f;       // the owner's edges of that evening
            Say("Rims of " + N(outward) + " m (any edge) and " + N(stands) + " m (heaps and towers). Millions of spots drawn over in the five squares, whole, with a rim of 131.6, 333.6 and 1249 m:");
            CloudInterval most;
            int which = 0, dearest = 0;
            foreach (int scene in new[] { 2, 3, 4, 8, 14 })
            {
                Scene(scene, Middle, CellRule.StockDepth);
                Conditions.HoldClock(Sky.TestSceneClock, 1.0);
                CloudInterval now;
                using (ConditionsView view = Conditions.Take())
                    now = CloudCells.Step(view, Middle, 0f, half, 5, true);
                string line = "";
                foreach (float edge in new[] { 131.63f, 333.58f, 1249.17f })
                {
                    line += "   ";
                    for (int level = 0; level < 5; level++)
                        line += " " + N(MapWork.Spots(now.Loads, level, half, CloudMaps.WideRim(half, level, edge)), "0.0");
                }

                Say("  " + ConditionScenes.Names[scene].PadRight(26) + " " + now.DomeCount.ToString().PadLeft(6) + " domes, planet " + N(Planets.Now.LowGround, "0") + " m:" + line);
                int spots = (int)(100 * MapWork.Spots(now.Loads, 0, half, CloudMaps.WideRim(half, 0, outward)));
                if (spots > dearest)
                {
                    dearest = spots;
                    which = scene;
                }
            }

            Scene(which, Middle, CellRule.StockDepth);
            Conditions.HoldClock(Sky.TestSceneClock, 1.0);
            using (ConditionsView view = Conditions.Take())
                most = CloudCells.Step(view, Middle, 0f, half, 5, true);
            Say("A minute under " + ConditionScenes.Names[which] + ":");
            MapWork.Minutes(Judge, most.Loads, half, outward, stands);
        }

        // ---- the processor beside the shaders ------------------------------------------------------------------------

        private static void Card()
        {
            byte[] map = WeatherMap.SelfCheck(1, out _);
            double off = 0.0, offAir = 0.0;
            int places = 0;
            foreach (int scene in new[] { 10, 3, 9, 8, 4, 14 })
            {
                Sky.TestScene = scene;
                Sky.TestRainAgree = 1f;
                Conditions.Clear();
                CloudCells.Clear();
                Say("Scene \"" + ConditionScenes.Names[scene] + "\":");
                string said = Sky.Picture(map, "", 7);
                Sky.FallsTold told = Sky.FallsSaid;
                if (told == null)
                {
                    Judge(false, "the shaders were not asked: " + said);
                    continue;
                }

                Judge(told.GustError < 0.0001f, "gusts, wind speed and billows match the shader at 256 places, worst difference " + N(told.GustError, "0.0000000"));
                Judge(told.FootError.X >= 0f && told.FootError.X < 4f, "the foot of the curtain a place is in, which the gusts of rain and splashes go by: " + N(told.FootError.X, "0.00") + " m from the shader's on the average, " + N(told.FootError.Y, "0.0") + " m at most (the gusts are 32 to 128 m wide)");
                foreach (string line in told.Lines)
                    Say("         " + line);
                // (In the game the processor is asked where the camera is. Far off, where a spot of the maps is a hundred metres wide, the edge of a shower or of the cores in it can be told otherwise: there a few may.)
                Sky.FallsTold.Group near = told.Near, far = told.Far;
                Judge(near.Mean < 0.03, "out of the cloud over " + near.Places + " places within 5 km: " + N(near.Mean, "0.0000") + " apart on the average, " + N(near.Worst, "0.000") + " at most; it rains at " + near.Wet + " of them");
                Judge(near.MeanAir < 0.03, "and near the ground there, with its slant and its drying: " + N(near.MeanAir, "0.0000") + " on the average, " + N(near.WorstAir, "0.000") + " at most");
                // (Rain has an edge: it goes from nothing to a quarter of the hardest within a few metres. A place right on it can be told otherwise, if the edge itself is told within some metres.)
                Judge(near.Over == 0, near.Edge == 0 && near.Over == 0 ? "none of them is over 0.15 apart" : "over 0.15 apart at " + (near.Edge + near.Over) + " of them: at " + near.Edge + " the edge of the rain is less than " + Sky.FallsTold.EdgeMost.ToString("0", Plain) + " m off (" + N(near.EdgeOff, "0") + " m at most), at " + near.Over + " it is not that");
                Judge(far.Mean < 0.03 && far.MeanAir < 0.03 && far.Over <= 0.05 * far.Places, "over " + far.Places + " places from there out to 14 km: " + N(far.Mean, "0.0000") + " and " + N(far.MeanAir, "0.0000") + " on the average; over 0.15 apart at " + far.Over + " of them, " + N(Math.Max(far.Worst, far.WorstAir), "0.000") + " at most; it rains at " + far.Wet);
                if (told.Storms > 0)
                    Judge(told.StormsOff < 300.0, told.Storms + " showers and storms that stand by themselves, each within " + N(told.StormsOff, "0") + " m of the middle of the rain that is drawn for it");
                off += near.Mean * near.Places + far.Mean * far.Places;
                offAir += near.MeanAir * near.Places + far.MeanAir * far.Places;
                places += near.Places + far.Places;
            }

            Sky.TestRainAgree = 0f;
            if (places > 0)
                Say("In all " + places + " places: " + N(off / places, "0.0000") + " apart on the average out of the cloud, " + N(offAir / places, "0.0000") + " near the ground.");
        }

        // ---- the showers of the whole planet ---------------------------------------------------------------------------

        private static double Area(int y) => Math.Cos((0.5 - (y + 0.5) / Conditions.Tall) * Math.PI);

        // From here the rain of a shower is seen and wets the ground. (The model has the share of the ground that has a shower on it; as one in the count of the kinds of weather it counts only from KindLimit.Shower on.)
        private const float Seen = 0.05f;

        // The model's weather as it stands now, given out and held there, so that everybody reads the one moment. (In the game a new step is eased into view by the computer's clock.)
        private static void NowHeld()
        {
            WeatherMap.ConditionsNow();
            Conditions.HoldClock(WeatherMap.ClockNow, 1.0);
        }

        private static void TheMap()
        {
            Say("The showers of the whole planet beside what the day count reckons of them, in three weathers:");
            WeatherMap.SelfCheck(400, out _);
            double all = 0.0, allModel = 0.0;
            for (int n = 0; n < 3; n++)
            {
                if (n > 0)
                    WeatherMap.Later(170);
                NowHeld();
                using (ConditionsView view = Conditions.Take())
                {
                    // (Some fifty cells rain on the whole planet at a time, and by chance a few more or less. So the same weather is looked at twelve times, forty minutes apart: each has other cells.)
                    const int looks = 12;
                    float[] model = WeatherMap.ShowersNow;
                    double share = 0.0, hard = 0.0, mean = 0.0, meant = 0.0, whole = 0.0, least = 1e9, most = 0.0, ms = 0.0;
                    int cells = 0;
                    for (int look = looks - 1; look >= 0; look--)
                    {
                        CloudShowers.Map one = CloudShowers.Make(new ConditionsView(view.Old, view.New, view.Share, view.Clock + 2400.0 * look, view.Rate));
                        ms = look == looks - 1 ? CloudShowers.TookMs : ms;
                        cells += one.Showers;
                        double under = 0.0, ground = 0.0;
                        for (int at = 0; at < Conditions.Count; at++)
                        {
                            double area = Area(at / Conditions.Wide);
                            ground += area;
                            under += one.Rain[at] > Seen ? area : 0.0;
                            hard += one.Rain[at] > KindLimit.Shower ? area / looks : 0.0;
                            mean += one.Rain[at] * area / looks;
                            meant += model[at] * area / looks;
                        }

                        whole = ground;
                        share += under / looks;
                        least = Math.Min(least, under / ground);
                        most = Math.Max(most, under / ground);
                    }

                    CloudShowers.Map map = CloudShowers.Make(view);

                    // What the day count reckons the cells give here (CellOdds, rain over the shower's limit), beside what the cells give over that limit: the two are to be the same rule.
                    double odds = 0.0;
                    for (int at = 0; at < Conditions.Count; at++)
                        odds += CellOdds.Of(ref view.New.Cells[at], view.Depth).Rain * Area(at / Conditions.Wide);
                    Say("         the day count reckons rain over " + N(KindLimit.Shower, "0.00") + " over " + N(100 * odds / whole, "0.00") + " % (the cells " + N(100 * hard / whole, "0.00") + " %)");

                    // (Beside the day count and not beside the model's own share (AirModel.Showers): that one is of the small heaps whose water the step itself takes out. What the large cells rain is
                    // taken where they stand (WeatherMap.StormsTake), so the model has no other sum of them than the cells.)
                    all += hard / whole;
                    allModel += odds / whole;
                    double by = hard / Math.Max(odds, 1e-9);
                    Judge(by > 1 / 1.5 && by < 1.5, "weather " + (n + 1) + ": showers over " + N(100 * share / whole, "0.00") + " % of the ground (one time and another " + N(100 * least, "0.00") + " to " + N(100 * most, "0.00") + "), the model's own small ones " + N(100 * meant / whole, "0.00")
                        + " %; rain over " + N(KindLimit.Shower, "0.00") + " over " + N(100 * hard / whole, "0.00") + " %, " + N(by, "0.00") + " times the day count's; " + cells / looks + " cells rain; mean rain " + N(mean / whole, "0.0000") + "; made in " + N(CloudShowers.TookMs, "0") + " ms (the first " + N(ms, "0") + ")");

                    // The same country asked of the drawn cells and of the map: the two are the same showers.
                    Vector3 foot = Vector3.Normalize(new Vector3(0.3f, 0.2f, 0.9f));
                    CloudCells.Step(view, foot, 500f, 3200f, 5, true);
                    double drawn = 0.0, laid = 0.0;
                    int count = 0;
                    var ways = new Vector3[2048];
                    var here = new CloudHere[ways.Length];
                    for (int k = 0; k < 48; k++)
                    {
                        for (int i = 0; i < ways.Length; i++)
                        {
                            float far = 0.28f * (float)Math.Sqrt((k * ways.Length + i + 0.5) / (48 * ways.Length)), turn = (k * ways.Length + i) * 2.3999632f;
                            ways[i] = Vector3.Normalize(foot + (Conditions.East(foot) * (float)Math.Cos(turn) + Conditions.North(foot) * (float)Math.Sin(turn)) * far);
                        }

                        CloudAsk.Over(ways, here, ways.Length);
                        for (int i = 0; i < ways.Length; i++)
                        {
                            drawn += here[i].Shower;
                            laid += CloudShowers.On(map, ways[i]);
                            count++;
                        }
                    }

                    Say("         within 17 km of one place the drawn showers come to " + N(drawn / count, "0.00000") + " on the average, and on the map to " + N(laid / count, "0.00000"));
                }
            }

            Judge(all / allModel > 1 / 1.5 && all / allModel < 1.5, "all three together " + N(all / allModel, "0.00") + " times the day count's");
        }

        // ---- what lies on the ground -------------------------------------------------------------------------------------

        private static void TheGround()
        {
            Say("What lies on the ground, with the camera at five places:");
            CloudShowers.AtOnce = true;
            var ways = new[] { new Vector3(0f, 1f, 0f), new Vector3(1f, 0.1f, 0f), new Vector3(-0.5f, 0.2f, 0.8f), new Vector3(0.1f, -0.7f, -0.6f), new Vector3(0.3f, 0f, -0.9f) };
            byte[] first = null;
            bool same = true;
            GroundRecord.Store store = null;
            for (int camera = 0; camera < ways.Length; camera++)
            {
                GroundRecord.Reset();
                CloudCells.Clear();
                CloudShowers.Clear();
                WeatherMap.SelfCheck(400, out _);
                PlanetFrame frame = Planets.Now;
                store = new GroundRecord.Store { Key = frame.Sky.Key, Radius = frame.Sky.Radius };
                Vector3 way = Vector3.Normalize(ways[camera]);
                for (int n = 0; n < 40; n++)
                {
                    double more = n > 0 ? WeatherMap.Later(1) : 0.0;
                    NowHeld();
                    using (ConditionsView view = Conditions.Take())
                        CloudCells.Step(view, way, camera * 700f, 3200f, 5, true);
                    var ask = new GroundRecord.Ask
                    {
                        Store = store, Player = store.Player + more / 12.0, Planet = store.Planet + more, Camera = way, Far = frame.Sky.Radius + 100.0 + camera * 4000.0, LowRadius = frame.LowGround, MaxRadius = frame.Sky.MaxRadius,
                    };
                    GroundRecord.Settle(ask);
                    GroundRecord.PassNow(ask);
                }

                byte[] lies = GroundRecord.Pack(store);
                if (first == null)
                    first = lies;
                else
                    same &= first.SequenceEqual(lies);
            }

            Judge(same, "the record is the same at all five, byte for byte (" + N(first.Length / 1e6, "0.0") + " MB, 40 passes)");

            // The showers are where the cells are: a piece of country that is told a hard shower has a raining cell within its own width.
            using (ConditionsView view = Conditions.Take())
            {
                CloudShowers.Map map = CloudShowers.For(view);
                List<Cell> raining = CloudShowers.RainingNow();
                float radius = view.LowGround, cell = (float)Math.PI * radius / Conditions.Tall, worst = 0f;
                int hard = 0, wet = 0;
                for (int at = 0; at < Conditions.Count; at++)
                {
                    if (map.Rain[at] <= 0.5f)
                        continue;
                    hard++;
                    wet += store.Wet[at] > 0.02f || store.Snow[at] > 0.02f ? 1 : 0;
                    Vector3 way = Conditions.Way(at % Conditions.Wide, at / Conditions.Wide);
                    float nearest = float.MaxValue;
                    foreach (Cell one in raining)
                        nearest = Math.Min(nearest, (one.Way - way).Length() * radius - one.Radius - one.Lean.Length() * one.Height);
                    worst = Math.Max(worst, nearest);
                }

                Judge(hard > 0 && worst < cell, "the " + hard + " cells of the map under the hardest showers are all within " + N(Math.Max(worst, 0f), "0") + " m of a raining cell's rim (a cell of the map is " + N(cell, "0") + " m)");
                Judge(wet > 0.7 * hard, wet + " of them are wet or white");
            }

            GroundRecord.Reset();
            CloudShowers.AtOnce = false;
        }

        // ---- how often it flashes -----------------------------------------------------------------------------------------

        // A made-up scene given out round a place, with the clock held where it is put.
        internal static void Scene(int scene, Vector3 middle, float depth)
        {
            Sky.TestScene = scene;
            PlanetFrame frame = Planets.MadeUp();
            Resolved.Fresh();
            CloudCells.Clear();
            ConditionScenes.ForPicture(middle, Conditions.East(middle), frame.LowGround, depth);
            Sky.TellRainPlanet();
        }

        internal static Vector3 Middle => Vector3.Normalize(new Vector3(0.55f, 0.31f, 0.77f));

        private static void Flashes()
        {
            Say("How often it flashes within reach, over ten minutes of the player's, by the sum the game goes by (Lightning.FlashRate):");
            Say("  kind of weather                       time speed   storms in reach   strength in all   flashes a minute at setting 1 / 2.83");
            foreach (int scene in new[] { 2, 5, 4, 8, 3, 6, 11, 10, 9 })
                foreach (double speed in new[] { 1.0, 120.0 })
                {
                    Scene(scene, Middle, CellRule.StockDepth);
                    Vector3D camera = (Vector3D)Middle * (Planets.Now.LowGround + 100.0);
                    double step = speed > 1.0 ? 6.0 : 20.0, flashes = 0.0, storms = 0.0, strong = 0.0;
                    int times = 0;
                    for (double t = 0.0; t < 600.0; t += step, times++)
                    {
                        Conditions.HoldClock(Sky.TestSceneClock + t * speed, speed);
                        using (ConditionsView view = Conditions.Take())
                            CloudCells.Step(view, Middle, 0f, 3200f, 5, true);
                        float all = Lightning.AllInReach(camera, out int found, out double rate);
                        flashes += Lightning.FlashRate(1f, all, rate) * step;
                        storms += found;
                        strong += all;
                    }

                    double minute = flashes / 10.0;
                    Say("  " + ConditionScenes.Names[scene].PadRight(36) + "  " + N(speed, "0").PadLeft(6) + "        " + N(storms / times, "0.0").PadLeft(6) + "            " + N(strong / times, "0.00").PadLeft(6) + "            " + N(minute, "0.00").PadLeft(6) + " / " + N(minute * 2.83, "0.00"));
                    if (scene == 2 || scene == 5)
                        Judge(flashes == 0.0, "none on a fair day");
                    if (scene == 4 || scene == 8)
                        Judge(minute * 2.83 < 0.5, "as good as none out of a grey sheet");
                    if (scene == 10)
                        Judge(minute * 2.83 > 1.0, "scattered storms flash");
                }

            Judge(1.0 / Lightning.FlashRate(2.83f, 1f, 1.0) < 6.0, "one ripe storm near by flashes every " + N(1.0 / Lightning.FlashRate(2.83f, 1f, 1.0), "0.0") + " s at the setting 2.83 and time speed 1, every " + N(1.0 / Lightning.FlashRate(1f, 1f, 1.0), "0.0")
                + " s at the setting 1; and at time speed 120 every " + N(1.0 / Lightning.FlashRate(2.83f, 1f, 120.0), "0.0") + " s");
            Judge(Lightning.FlashRate(2.83f, 5f, 0.0) == 0.0, "none while the weather's clock stands still");
        }

        // And in the model's own weather, at places taken anywhere on the planet: how often the owner would see one.
        private static void Often()
        {
            Say("How often it flashes in the model's own weather, at 80 places taken anywhere, in three weathers (time speed 1):");
            WeatherMap.SelfCheck(400, out _);
            Sky.TellRainPlanet();
            var dice = new Random(5);
            var rates = new List<double>();
            int rained = 0, rainedNone = 0;
            for (int n = 0; n < 3; n++)
            {
                if (n > 0)
                    WeatherMap.Later(170);
                NowHeld();
                for (int k = 0; k < 80; k++)
                {
                    Vector3 way;
                    do
                        way = new Vector3((float)dice.NextDouble() * 2f - 1f, (float)dice.NextDouble() * 2f - 1f, (float)dice.NextDouble() * 2f - 1f);
                    while (way.LengthSquared() > 1f || way.LengthSquared() < 0.01f);
                    way.Normalize();
                    using (ConditionsView view = Conditions.Take())
                        CloudCells.Step(view, way, 0f, 3200f, 5, true);
                    float all = Lightning.AllInReach((Vector3D)way * (Planets.Now.LowGround + 100.0), out _, out _);
                    double minute = Lightning.FlashRate(1f, all, 1.0) * 60.0;
                    rates.Add(minute);
                    CloudAsk.Over(way, out CloudHere here);
                    if (here.Air.Steady > 0.1f)
                    {
                        rained++;
                        rainedNone += minute * 10.0 < 1.0 ? 1 : 0;
                    }
                }
            }

            rates.Sort();
            int none = rates.Count(rate => rate * 2.83 * 10.0 < 1.0), often = rates.Count(rate => rate * 2.83 > 12.0), strobe = rates.Count(rate => rate * 2.83 > 60.0);
            Say("  at setting 1 / 2.83, flashes a minute: half the places under " + N(rates[rates.Count / 2], "0.00") + " / " + N(rates[rates.Count / 2] * 2.83, "0.00") + ", three quarters under " + N(rates[rates.Count * 3 / 4], "0.00") + " / " + N(rates[rates.Count * 3 / 4] * 2.83, "0.00")
                + ", nine tenths under " + N(rates[rates.Count * 9 / 10], "0.00") + " / " + N(rates[rates.Count * 9 / 10] * 2.83, "0.00") + ", the most " + N(rates[rates.Count - 1], "0.0") + " / " + N(rates[rates.Count - 1] * 2.83, "0.0"));
            Say("  at 2.83: none in ten minutes at " + N(100.0 * none / rates.Count, "0") + " % of the places, oftener than every five seconds at " + N(100.0 * often / rates.Count, "0") + " %, oftener than every second at " + N(100.0 * strobe / rates.Count, "0") + " %");
            Say("  under steady rain (" + rained + " places): none in ten minutes at the setting 1 at " + rainedNone);
            Judge(none > 0.25 * rates.Count && strobe < 0.05 * rates.Count, "there is weather without lightning, and hardly anywhere does it never stop");
        }

        // ---- the order things come in ---------------------------------------------------------------------------------------

        private static void Order()
        {
            Say("In what order a storm comes to a place in its way (scattered thunderstorms, a wind of " + N(Math.Sqrt(5 * 5 + 2 * 2), "0.0") + " m/s, time speed 1, 8 hours at 60 places, half a minute at a time):");
            Vector3 middle = Middle, east = Conditions.East(middle), north = Conditions.North(middle);
            Scene(10, middle, CellRule.StockDepth);
            float low = Planets.Now.LowGround;
            const int places = 60, moments = 960;
            var ways = new Vector3[places];
            for (int n = 0; n < places; n++)
            {
                float far = 14000f * (float)Math.Sqrt((n + 0.5f) / places) / low, turn = n * 2.3999632f;
                ways[n] = Vector3.Normalize(middle + (east * (float)Math.Cos(turn) + north * (float)Math.Sin(turn)) * far);
            }

            float[,] gust = new float[moments, places], rain = new float[moments, places], flash = new float[moments, places];
            var here = new CloudHere[places];
            var storms = new Storm[24];
            for (int t = 0; t < moments; t++)
            {
                Conditions.HoldClock(Sky.TestSceneClock + t * 30.0, 1.0);
                using (ConditionsView view = Conditions.Take())
                    CloudCells.Step(view, middle, 0f, 3200f, 5, true);
                CloudAsk.Over(ways, here, places);
                for (int n = 0; n < places; n++)
                {
                    gust[t, n] = here[n].Outflow;
                    rain[t, n] = here[n].Rain;
                    int found = CloudAsk.Storms(ways[n], 4000f, storms);
                    for (int k = 0; k < found; k++)
                        flash[t, n] += (storms[k].Way - ways[n]).Length() * low < storms[k].Radius + 300f ? storms[k].Charge : 0f;
                }
            }

            // Each time that a storm (one that flashes) rains on a place: when the last gust before it came, when the rain began, when it flashed overhead, and what the air did after. And the same
            // asked at any moment: with a storm every hour and a half at each place there is another's gust about often enough.
            int showers = 0, gustFirst = 0, flashAfter = 0, still = 0, moment = 0, gustAny = 0, stillAny = 0;
            List<double> lead = new List<double>(), later = new List<double>();
            for (int n = 0; n < places; n++)
                for (int t = 40; t < moments - 20; t += 7)
                {
                    bool gusty = false;
                    float mean = 0f;
                    for (int k = t - 30; k < t; k++)
                        gusty |= gust[k, n] > 0.15f;
                    for (int k = t + 4; k < t + 16; k++)
                        mean += gust[k, n] / 12f;
                    moment++;
                    gustAny += gusty ? 1 : 0;
                    stillAny += mean < 0.15f ? 1 : 0;
                }

            for (int n = 0; n < places; n++)
                for (int t = 40; t < moments - 80; t++)
                {
                    if (rain[t, n] < 0.12f || rain[t - 1, n] >= 0.12f)
                        continue;
                    int end = t;
                    while (end < moments - 60 && rain[end, n] >= 0.12f)
                        end++;
                    float most = 0f, sum = 0f, when = 0f;
                    for (int k = t - 20; k < end + 20; k++)
                    {
                        most = Math.Max(most, flash[k, n]);
                        sum += flash[k, n];
                        when += flash[k, n] * (k - t);
                    }

                    if (most < 0.2f)
                    {
                        t = end;
                        continue;
                    }

                    showers++;
                    int from = t - 1;
                    while (from > t - 30 && gust[from, n] <= 0.15f)
                        from--;
                    if (gust[from, n] > 0.15f)
                    {
                        gustFirst++;
                        lead.Add((t - from) * 0.5);
                    }

                    flashAfter += when >= 0f ? 1 : 0;
                    later.Add(when / sum * 0.5);
                    float after = 0f;
                    for (int k = end + 4; k < end + 16; k++)
                        after += gust[k, n] / 12f;
                    still += after < 0.15f ? 1 : 0;
                    t = end;
                }

            lead.Sort();
            later.Sort();
            Judge(showers >= 10, "a storm came over a place " + showers + " times");
            if (showers == 0)
                return;
            double byGust = gustFirst / (double)showers, byStill = still / (double)showers, anyGust = gustAny / (double)moment, anyStill = stillAny / (double)moment;
            Judge(byGust > 0.6 && byGust > 1.2 * anyGust, "a gust went before its rain " + N(100 * byGust, "0") + " % of the times, the last of it " + (lead.Count > 0 ? N(lead[lead.Count / 2], "0.0") + " minutes before as a rule (a tenth of them under " + N(lead[lead.Count / 10], "0.0")
                + ", a tenth over " + N(lead[lead.Count * 9 / 10], "0.0") + ")" : "") + "; in the quarter of an hour before any moment there was one " + N(100 * anyGust, "0") + " % of the times");
            Judge(flashAfter >= 0.6 * showers, "it flashed overhead once the rain had begun " + N(100.0 * flashAfter / showers, "0") + " % of the times, " + N(later[later.Count / 2], "0.0") + " minutes after that in the middle of it");
            Judge(byStill > 0.6, "from two to eight minutes after the rain the air was still " + N(100 * byStill, "0") + " % of the times; at any moment it is " + N(100 * anyStill, "0") + " %");

            // One of them, two minutes at a time.
            for (int n = 0; n < places; n++)
                for (int t = 60; t < moments - 80; t++)
                {
                    if (rain[t, n] < 0.3f || rain[t - 4, n] >= 0.12f)
                        continue;
                    float most = 0f, blew = 0f;
                    for (int k = t - 30; k < t + 30; k++)
                    {
                        most = Math.Max(most, flash[k, n]);
                        blew = k < t - 4 ? Math.Max(blew, gust[k, n]) : blew;
                    }

                    if (most < 0.4f || blew < 0.4f)
                        continue;
                    Say("  one of them, two minutes at a time (the edge of the cold air, the rain and the lightning overhead, 0 to 1):");
                    string a = "    minute ", b = "    gust   ", c = "    rain   ", d = "    flash  ";
                    for (int k = t - 24; k < t + 60; k += 4)
                    {
                        a += N((k - t) * 0.5, "0").PadLeft(5);
                        b += N(gust[k, n], "0.00").PadLeft(5);
                        c += N(rain[k, n], "0.00").PadLeft(5);
                        d += N(flash[k, n], "0.00").PadLeft(5);
                    }

                    Say(a);
                    Say(b);
                    Say(c);
                    Say(d);
                    return;
                }
        }

        // ---- sound and visor ---------------------------------------------------------------------------------------------------

        // What is heard and what runs down the visor, by the kind of rain that comes down at the camera. (How hard it rains there is the one number that all of them take: WeatherState.RainHere, from Sky.RainAt, which the part "card" compares with the drawn rain.)
        private static void Heard()
        {
            Say("What is heard and what lands on the visor, by the kind of rain (the drops' size against the owner's setting; how loud the light and the heavy rain are, 0 to 1):");
            float before = 0f;
            var loud = new float[4];
            var size = new float[4];
            string[] names = { "drizzle", "steady rain", "a light shower", "a hard shower" };
            for (int n = 0; n < 4; n++)
            {
                float steady = n == 1 ? CloudFalls.SteadyMost * 0.7f : 0f, shower = n == 2 ? 0.42f : n == 3 ? 1f : 0f, drizzle = n == 0 ? 1f : 0f;
                float rate = CloudFalls.Rate(steady, shower, drizzle);
                WeatherState.SettleForCheck(new Sky.HereNew { Steady = steady, Shower = shower, Drizzle = drizzle, Drops = CloudFalls.Drops(steady, shower, drizzle) });
                RainSound.Loudness(rate, WeatherState.DropKind, out float light, out float heavy);
                size[n] = WeatherState.DropSizeNow / WeatherState.RainDropSize;
                loud[n] = light + heavy;
                Say("         " + names[n] + ": " + N(rate, "0.00") + " hard, drops " + N(size[n], "0.00") + ", light " + N(light, "0.00") + ", heavy " + N(heavy, "0.00") + "; " + N(WeatherState.FallOf(Materials.Rain), "0.0") + " m/s down");
                if (n == 1)
                    before = heavy;
                if (n == 2)
                    Judge(heavy > before, "a shower no harder than steady rain drums more");
            }

            Judge(size[0] < 0.6f && size[1] > size[0] && size[2] > size[1] && size[3] > size[2] && size[3] <= 1.3f, "drizzle is fine, steady rain coarser, and a shower's drops are the largest, the larger the harder it comes down");
            Judge(loud[0] < 0.5f * loud[1] && loud[1] < loud[3], "a drizzle is hardly heard, and a hard shower is the loudest");
            WeatherState.SettleForCheck(new Sky.HereNew());
            Judge(Math.Abs(WeatherState.DropKind - size[3]) < 0.01f, "when the rain is over the drops that are still about keep their size");
        }

        // ---- the weather by itself ----------------------------------------------------------------------------------------

        // What the menu's line and /ws weather say: right under a shower, and beside it.
        private static void InWords()
        {
            Vector3 wet = Middle, dry = Middle;
            float most = 0f;
            bool found = false;
            using (ConditionsView view = Conditions.Take())
            {
                for (int n = 0; n < 900; n++)
                {
                    Vector3 way = Vector3.Normalize(Middle + (Conditions.East(Middle) * (n % 30 - 15) + Conditions.North(Middle) * (n / 30 - 15)) * (1000f / view.LowGround));
                    CloudAsk.Over(way, out CloudHere here);
                    if (here.Shower > most)
                    {
                        most = here.Shower;
                        wet = way;
                    }
                    else if (here.Shower <= 0f && !found)
                    {
                        dry = way;
                        found = true;
                    }
                }

                string under = WeatherWords.Say(view, wet, 0f, null, Planets.Now.Path, Vector3.Zero, 2), beside = WeatherWords.Say(view, dry, 0f, null, Planets.Now.Path, Vector3.Zero, 2);
                Say("         in words, under a shower: " + under);
                Say("         in words, beside it:      " + beside);
                Judge(under.Contains("shower here") && !beside.Contains("shower here") && under.Contains("thunderstorm") && beside.Contains("thunderstorm"), "the words know of the shower overhead and of the nearest storm");
            }
        }

        private static void CheckRidges()
        {
            Judge(NearGround.Ridges.Exposure(0, 0) == 0 && NearGround.Ridges.Exposure(-0.3f, 0.3f) == 0
                && NearGround.Ridges.Exposure(0.3f, -0.3f) == 0 && NearGround.Ridges.Exposure(0, 0.5f) > 0.99f,
                "only convex crests and lee drops qualify, never an unbroken slope");
            Vector4 original = PeakPlumes.Shape(100f, 1f), longer = PeakPlumes.Shape(100f, 2f);
            Judge(original == new Vector4(100f, 40f, 22f, 75f) &&
                longer.W - longer.X == original.W - original.X && longer.W + longer.X == 350f
                && longer.Y == original.Y && longer.Z == original.Z && PeakPlumes.Shape(200f, 1f) == original * 2f,
                "plume scale is uniform and doubling the tail leaves the crest, width and height fixed");
            Judge(PeakPlumes.CrestRange(100f) == 2400f && PeakPlumes.Fade(300f, 570f, 100000f) == 0f
                && PeakPlumes.Fade(1000f, 570f, 100000f) == 1f && PeakPlumes.Fade(2400f, 570f, 100000f) == 1f
                && PeakPlumes.Fade(30000f, 570f, 100000f) == 1f && PeakPlumes.Fade(100000f, 570f, 100000f) == 0f
                && PeakPlumes.Fade(600f, 570f, 0f) == 0f, "one range covers mid and far peaks, with a bounded terrain survey");
            var memory = new Sky.CrestHistory();
            var buffer = new NearGround.Crest[128 + Sky.CrestHistory.Capacity];
            Vector3D away = new Vector3D(10000, 0, 0);
            memory.Append(buffer, 0, 1, 10, away);
            var summit = new NearGround.Crest { Site = 9, Source = Vector3D.Zero, Powder = 0.9f };
            memory.Remember(summit);
            memory.Remember(summit);
            Judge(memory.Append(buffer, 0, 1, 10, Vector3D.Zero) == 0 &&
                memory.Append(buffer, 0, 1, 10, away) == 1 && buffer[0].Powder == 0.9f,
                "a drawn crest survives leaving the local survey and the live survey owns close returns");
            for (int p = 1; p <= 200; p++)
            {
                summit.Source = new Vector3D(0, p * 80, 0);
                memory.Remember(summit);
            }
            Judge(memory.Append(buffer, 128, 1, 10, away) == buffer.Length && buffer[128].Source == summit.Source
                && memory.Append(buffer, 0, 1, 11, away) == 0, "bounded world-space history, invalidated by edits");
            memory.Remember(summit);
            Judge(memory.Append(buffer, 0, 2, 11, away) == 0, "crests never follow the camera to another planet");
            Judge(RainDrops.PowderStep(0f, 1f, 0f, 2f) == 0 && RainDrops.PowderStep(0f, 1f, 1.5f, 2f) == 3
                && RainDrops.PowderStep(-2f, 0.5f, 0f, 2f) == -1, "level blowing flakes retain camera travel at zero fall");
            var rows = new Vector4[64 * 38];
            Vector3 a = Vector3.Right, b = Vector3.Up, c = Vector3.Backward;
            bool packed = true;
            for (int n = 0; n < 64; n++)
                packed &= Sky.BinRidge(rows, n, -c * 600, a * 80, b * 12, c * 30, a, b, c, 1, 1);
            int middle = 20 * 64 + 32;
            Judge(packed && rows[middle] == new Vector4(65535f) && rows[128] == Vector4.Zero
                && !Sky.BinRidge(rows, 0, c * 600, a, b, c, a, b, c, 1, 1)
                && !Sky.BinRidge(rows, 0, a * 800 - c * 600, a, b, c, a, b, c, 1, 1),
                "ridge tiles hold all 64 bits and reject offscreen and behind-camera boxes");
            Array.Clear(rows, 0, rows.Length);
            Judge(Sky.BinRidge(rows, 63, -c * 10, a * 5, b * 5, c * 30, a, b, c, 1, 1)
                && rows[middle].W == 32768f && rows[128].W == 32768f && rows[rows.Length - 1].W == 32768f,
                "near-plane straddlers cover the viewport including both corners");
        }

        private static void GustField()
        {
            CheckRidges();
            SheetsOnGlass();
            Scene(10, Middle, CellRule.StockDepth);
            var start = new Vector3D(4095.75, -32.5, 128.25);
            var wind = new Vector3(10f, 0f, 0f);
            var marker = start + (Vector3D)wind * 15.0;
            var air = new Sky.HereNew { Rising = 0.2f, GroundRain = 0.1f, Outflow = 0.1f };
            float rain = WeatherState.RainHere, ripple = WeatherState.PrecipRipple, gusts = WeatherState.Gustiness, small = WeatherState.SmallGusts;
            Sky.HereNew previous = Sky.NewHere;
            try
            {
                Sky.PretendNewHere(air);
                WeatherState.Gustiness = 1f;
                WeatherState.SmallGusts = 1f;
                WeatherState.RainHere = WeatherState.PrecipRipple = 0f;
                Conditions.HoldClock(100.0, 0.0);
                Gusts.Update(wind, start);
                var some = new Vector3D[40];
                for (int n = 0; n < some.Length; n++)
                    some[n] = start + new Vector3D(n * 7.3 - 140.0, n % 5, n * 3.1 - 60.0);
                float[] before = Array.ConvertAll(some, place => Gusts.At(place));
                Gusts.Update(wind, start + new Vector3D(90.0, 3.0, -40.0));
                float moved = 0f, went = 0f, twoWent = 0f;
                for (int n = 0; n < some.Length; n++)
                    moved = Math.Max(moved, Math.Abs(Gusts.At(some[n]) - before[n]));
                Judge(Gusts.SmallOn && moved < 0.002f, "with the smallest gusts too the field stays where it is as the camera moves (" + N(moved) + ")");
                float[] two = Array.ConvertAll(some, place => Gusts.SignalWithout(Gusts.Wrapped(place - Gusts.Travel(out _, out _), Gusts.Wrap)));
                Conditions.HoldClock(100.1, 1.0);
                Gusts.Update(wind, start);
                for (int n = 0; n < some.Length; n++)
                {
                    Vector3D place = some[n] + (Vector3D)wind * 0.1;
                    went = Math.Max(went, Math.Abs(Gusts.At(place) - before[n]));
                    twoWent = Math.Max(twoWent, Math.Abs(Gusts.SignalWithout(Gusts.Wrapped(place - Gusts.Travel(out _, out _), Gusts.Wrap)) - two[n]));
                }
                Judge(went < 0.15f && twoWent < 0.001f, "a tenth of a second on, all of it has gone a metre with the wind, and the smallest part has changed a little as it went (" + N(went) + ")");
                // (The rest goes with the two larger sizes alone, which only travel.)
                WeatherState.SmallGusts = 0f;
                Conditions.HoldClock(100.0, 0.0);
                Gusts.Update(wind, start);
                float here = Gusts.At(start), there = Gusts.At(marker), strength = Gusts.Strength;
                Judge(strength > 0f && Math.Abs(here - there) > 0.01f && here == Gusts.Here,
                    "the camera and a point 150 m away have distinct gusts");
                WeatherState.RainHere = WeatherState.PrecipRipple = 1f;
                Gusts.Update(wind, marker);
                Judge(Gusts.Strength == strength && Gusts.At(start) == here && Gusts.Here == there,
                    "moving the camera and changing the rain sheets leave the paused field fixed");
                Conditions.HoldClock(115.0, 1.0);
                Gusts.Update(wind, marker);
                Judge(Math.Abs(Gusts.Here - here) < 0.0001f && Math.Abs(Gusts.At(start) - here) > 0.01f,
                    "the gust travels 150 m in 15 weather seconds through the wrap boundary");
                Vector3 grass = Gusts.Wrapped(marker, 256.0) - Gusts.DriftFor(marker, 256.0);
                Judge(Math.Abs(Gusts.Signal(grass) - here) < 0.0001f &&
                    Math.Abs(Gusts.At(marker + new Vector3D(-4096, 4096, 0)) - here) < 0.0001f,
                    "grass and world coordinates agree across positive and negative repeats");
                WeatherState.Gustiness = 0f;
                Gusts.Update(wind, marker);
                Judge(Gusts.Speed(10f, -1f) == 10f && Gusts.Speed(10f, 1f) == 10f && Gusts.Forcing(false, air) == 0f,
                    "zero gusts give steady wind and airless worlds have no forcing");
                Judge(NearGround.Holds(0, 0, 0, 0) == 1f && NearGround.Holds(0, 100, 0, 0) == 0f
                    && NearGround.Holds(0, 0, NearGround.Unknown, 0) == 0f,
                    "level ground holds snow while cliffs and unsurveyed slopes cannot supply it");
                foreach (int step in new[] { 1, 3, 9, -1, -3, -9 })
                {
                    byte[] density = new byte[27], surface = new byte[27];
                    density[13 - step] = 255;
                    surface[13 - step] = 7;
                    bool good = NearGround.Surface(density, surface, step) == 7;
                    density[13] = 255;
                    surface[13] = 8;
                    good &= NearGround.Surface(density, surface, step) == 255;
                    surface[13] = 7;
                    good &= NearGround.Surface(density, surface, step) == 7;
                    density[13 + step] = 255;
                    surface[13 + step] = 7;
                    good &= NearGround.Surface(density, surface, step) == 255;
                    density[13 - step] = density[13] = density[13 + step] = 0;
                    density[0] = 255;
                    surface[0] = 7;
                    Judge(good && NearGround.Surface(density, surface, step) == 255,
                        "native snow needs an exposed, unmixed central crossing on storage axis " + step);
                }
                Judge(NearGround.IsSnow("Snow") && NearGround.IsSnow("AlienSnow") && !NearGround.IsSnow(null)
                    && !NearGround.IsSnow("Ice") && !NearGround.IsSnow("SnowyRock"),
                    "only recognized snow definitions can provide native powder");
                Judge(NearGround.Available(default, 1, true) == 1 && NearGround.Available(default, 1, false) == 0
                    && NearGround.Available(default, 0, true) == 0 && NearGround.Available(new Lying { Wet = 1 }, 1, true) == 0
                    && NearGround.Available(new Lying { Snow = 1 }, 1, true) == 0
                    && NearGround.Available(new Lying { Snow = 1, LooseSnow = 0.1f }, 1, true) == 0.25f,
                    "native supply respects slope, moisture and the top coat without double counting it");
                Judge(NearGround.InReach(61199.0 * 61199.0, 60000f) && !NearGround.InReach(66000.0 * 66000.0, 60000f)
                    && NearGround.Holds(-6500, -6500, -6500, -6500) == 1f,
                    "the survey starts before descent reaches the layer, skips orbit and recognizes measured valleys");
                Judge(NearGround.Supply(0.1f, 0.1f, 1f) == 0f && NearGround.Supply(1f, 0.1f, 1f) == 0.25f
                    && NearGround.Supply(1f, 1f, 0.1f) == 0f && NearGround.Supply(1f, 0f, 1f) == 0f,
                    "a trace of fresh powder can lift on deep cover but not on bare ground or a steep slope");
                var grid = new Vector4[NearGround.Side * NearGround.Side];
                for (int y = 0; y < NearGround.Side; y++)
                    grid[y * NearGround.Side + NearGround.Side / 2].Y = 1f;
                Vector3 half = Vector3.Right * (NearGround.Cell * 0.5f);
                Judge(NearGround.Sample(grid, half, Vector3.Right, Vector3.Up).Y == 1f
                    && NearGround.Sample(grid, -half, Vector3.Right, Vector3.Up).Y == 0f
                    && NearGround.Sample(grid, Vector3.Zero, Vector3.Right, Vector3.Up).Y == 0.5f
                    && NearGround.Sample(grid, half * 3f, Vector3.Right, Vector3.Up).Y == 0f,
                    "one snowy column has a smooth edge with bare ground on both sides");
                CheckTrail(grid);
                CheckExposure();
            }
            finally
            {
                WeatherState.RainHere = rain;
                WeatherState.PrecipRipple = ripple;
                WeatherState.Gustiness = gusts;
                WeatherState.SmallGusts = small;
                Sky.PretendNewHere(previous);
                Conditions.Clear();
            }
        }

        // The sheet of rain by which more lands on glass (GlassGusts.cs) is the very one in the rain that is drawn at that place: the rain there with the gusts against the rain there without.
        private static void SheetsOnGlass()
        {
            Scene(10, Middle, CellRule.StockDepth);
            using (ConditionsView view = Conditions.Take())
                CloudCells.Step(view, Middle, 0f, 3200f, 5, true);
            float gusts = WeatherState.Gustiness;
            Vector3 wind = Conditions.East(Middle) * 9f;
            int looked = 0, known = 0;
            float worst = 0f, least = 9f, most = 0f;
            try
            {
                for (int n = 0; n < 4000; n++)
                {
                    double turn = n * 2.399963, far = 40000.0 * Math.Sqrt((n + 0.5) / 4000.0);
                    Vector3D way = Vector3D.Normalize((Vector3D)Middle + ((Vector3D)Conditions.East(Middle) * Math.Cos(turn) + (Vector3D)Conditions.North(Middle) * Math.Sin(turn)) * (far / Planets.Now.LowGround));
                    Vector3D camera = way * (Planets.Now.LowGround + 2.0 + n % 7 * 15.0);
                    Sky.NoteNewHere(camera);
                    Sky.HereNew here = Sky.NewHere;
                    if (here == null) continue;
                    known++;
                    WeatherState.Gustiness = 0f;
                    Gusts.Update(wind, camera);
                    if (!Sky.RainAt(camera, out float plain) || plain < 0.02f || plain > 0.6f) continue;
                    WeatherState.Gustiness = 1.5f;
                    Gusts.Update(wind, camera);
                    Sky.RainAt(camera, out float gusty);
                    GlassGusts.Step(camera, 1f / 60f, plain, Gusts.Strength * here.Ripple, here.Foot, 1f);
                    if (gusty > 0.99f) continue;
                    looked++;
                    worst = Math.Max(worst, Math.Abs(gusty / plain - GlassGusts.Sheet));
                    least = Math.Min(least, GlassGusts.Sheet);
                    most = Math.Max(most, GlassGusts.Sheet);
                }
            }
            finally
            {
                WeatherState.Gustiness = gusts;
                Gusts.Update(Vector3.Zero, Vector3D.Zero);
                GlassGusts.Reset();
            }

            Judge(looked >= 20 && worst < 0.001f && most > least + 0.3f, "the sheets of rain on glass are the ones in the rain at that place: at " + looked + " places in the rain (of " + known + "), from " + N(least, "0.00") + " to " + N(most, "0.00")
                + " times the rain without gusts, at the most " + N(worst, "0.00000") + " apart");
        }

        private static void CheckExposure()
        {
            const int side = NearGround.Side, centre = (side / 2) * side + side / 2;
            var grid = new Vector4[side * side];
            var east = new WindExposure(Vector2.UnitX);
            var west = new WindExposure(-Vector2.UnitX);
            Judge(east.At(grid, centre) == 0f, "a flat plain has its prevailing wind");
            for (int i = 0; i < grid.Length; i++)
                grid[i].X = 100f - Math.Abs(i % side - side / 2) * NearGround.Cell * 0.5f;

            float face = east.At(grid, centre - 12), peak = east.At(grid, centre), lee = east.At(grid, centre + 12);
            Judge(peak > face && face > 0f && lee < 0f && west.At(grid, centre - 12) == lee && west.At(grid, centre + 12) == face
                && new WindExposure(Vector2.UnitY).At(grid, centre) == 0f,
                "reversing the wind swaps the two slopes. Speed factors on approach, crest and lee: "
                + N(1f + face) + ", " + N(1f + peak) + ", " + N(1f + lee));

            // Same incident wind through one full repeat. Count distinct gust
            // arrivals relative to the local mean as well as snow pickup.
            int Profile(float gain, out int lifts)
            {
                int count = 0;
                lifts = 0;
                bool was = false;
                for (int i = 0; i < 2048; i++)
                {
                    float signal = Gusts.LocalSignal(new Vector3(i * 2f, -32.5f, 128.25f), gain);
                    if (!was && signal > 0.4f) count++;
                    was = signal > 0.4f;
                    if (Gusts.Speed(6f * (1f + gain), signal, 0.5f) > 7f) lifts++;
                }
                return count;
            }

            int flat = Profile(0f, out int plain), exposed = Profile(peak, out int top);
            Profile(lee, out int sheltered);
            Judge(exposed > flat && top > plain && plain > sheltered,
                "over 4096 m, gusts exceeding local wind by 20%: " + flat + " plain, " + exposed
                + " crest. Above 7 m/s of 2048 samples: " + plain + " plain, " + top + " crest, " + sheltered + " lee");

            var trail = new PowderTrail();
            bool Lifts(float gain, float wind)
            {
                grid[centre].Y = 1f;
                grid[centre].Z = gain;
                trail.Clear();
                trail.Step(grid, true, 0, 0, Vector3.Right, Vector3.Up, Vector3D.Zero, 0, wind, 7f, 0f, Vector3D.Zero);
                return trail.Active;
            }
            Judge(Lifts(peak, 6f) && !Lifts(0f, 6f) && !Lifts(lee, 10f),
                "a crest can release a puff in a moderate breeze and a sheltered slope can keep it in a stronger one");
            grid[centre - 4].X = grid[centre - 12].X = NearGround.Unknown;
            Judge(east.At(grid, centre) == 0f, "missing upwind heights cannot accelerate the wind");
        }

        private static void CheckTrail(Vector4[] strip)
        {
            const int side = NearGround.Side, centre = (side / 2) * side + side / 2;
            var trail = new PowderTrail();
            var picture = new Vector4[strip.Length];
            var bare = new Vector4[strip.Length];
            float Sample(Vector4[] ground, int shift, float cells, double clock, float wind = 12.5f)
            {
                trail.Step(ground, ground == strip, shift, 0, Vector3.Right, Vector3.Up,
                    new Vector3D(cells * NearGround.Cell, 0, 0), clock, wind, 7f, 0f, Vector3D.Zero);
                Array.Copy(ground, picture, ground.Length);
                trail.AddTo(picture);
                return picture[centre - shift].Y;
            }

            Sample(strip, 0, 0, 0, 1f);
            Judge(!trail.Active && Sample(bare, 0, 1, 1) == 0f && picture[centre + 1].Y == 0f,
                "a lull crossing the snow strip leaves no material behind");
            // At the origin both noise bands give a lull despite possible
            // strong gusts nearby. New wind downwind cannot lift from bare rock.
            var spot = new Vector4[strip.Length];
            spot[centre] = new Vector4(NearGround.Unknown, 1f, 0f, 0f);
            trail.Step(spot, true, 0, 0, Vector3.Right, Vector3.Up, Vector3D.Zero, 0.5, 12f, 7f, 0f, Vector3D.Zero);
            Judge(!trail.Active, "an unmeasured cell cannot start a plume even with stale snow supply");
            spot[centre].X = 0f;
            trail.Step(spot, true, 0, 0, Vector3.Right, Vector3.Up, Vector3D.Zero, 1, 8f, 7f, 0.5f,
                new Vector3D(-NearGround.Cell / 2, -NearGround.Cell / 2, 0));
            Sample(bare, 0, 1, 2);
            Judge(!trail.Active && picture[centre + 1].Y == 0f, "a local lull cannot supply a later gust on bare ground");
            Sample(strip, 0, 0, 2);
            Judge(picture[centre].W == 0f, "fresh powder starts at age zero");
            float at = Sample(strip, 0, 1, 3);
            float passing = picture[centre + 1].Y;
            Judge(at == 1f && passing > 0.5f && passing < 0.52f && picture[centre - 1].Y == 0f && strip[centre + 1].Y == 0f,
                "powder crosses downwind onto bare terrain without depositing there or appearing upwind");
            float age = picture[centre + 1].W / passing;
            Judge(Math.Abs(age - 1f / 4.5f) < 1e-5f && picture[centre + 1].X == 0f &&
                Math.Abs(Sky.DriftDepth(10f, 3f, 1f, passing, age) - 15.5f * (1f + 3f * age)) < 1e-4f &&
                Math.Abs(Sky.DriftDepth(10f, 0.2f, 1f, passing, age) - 15.5f * (1f + 0.2f * age)) < 1e-4f &&
                Math.Abs(Sky.DriftDepth(10f, 0f, 1f, passing, age) - 15.5f) < 1e-4f &&
                Math.Abs(Sky.DriftDepth(10f, 0.01f, 1f, passing, age) - 15.5f * (1f + 0.01f * age)) < 1e-4f,
                "thickness grows from launch while the base stays put and zero growth holds the starting thickness");
            Judge(Sky.DriftBelow(10f, 3f, 0f) == 0f && Sky.DriftBelow(10f, 0f, 1f) == 0f &&
                Sky.DriftBelow(10f, 3f, 0.5f) == 7.5f && Sky.DriftBelow(10f, 3f, 1f) == 15f,
                "the underside starts firm and grows down by half the upward gain without lowering the path");
            Sample(bare, 2, 1, 3);
            Judge(Math.Abs(picture[centre - 1].W / passing - age) < 1e-5f, "a grid shift does not age paused powder");
            Judge(picture[centre - 1].Y == passing, "a paused puff stays in world space as the ground grid moves");
            Sample(bare, 2, 2, 4);
            Judge(picture[centre].Y > 0f && picture[centre].Y < passing,
                "a detached puff travels and thins after the source is gone");
            Sample(bare, 2, 7, 9);
            Judge(!trail.Active && picture[centre + 5].Y == 0f, "an old puff expires across a weather jump");
            Sample(strip, 0, 0, 10);
            Sample(bare, 0, -0.5f, 10.5);
            Judge(Math.Abs(picture[centre].Y - picture[centre - 1].Y) < 0.001f && picture[centre - 1].Y > 0.3f
                && picture[centre + 1].Y == 0f, "a half-cell westward step interpolates without reversing direction");
            trail.Clear();
            Sample(strip, 0, 0, 11);
            for (int step = 1; step <= 8; step++)
                Sample(bare, 0, step * 0.25f, 11.0 + step * 0.25);
            float mass = 0f, moment = 0f;
            for (int i = 0; i < side; i++)
            {
                float carried = picture[side * (side / 2) + i].Y;
                mass += carried;
                moment += carried * (i - side / 2);
            }
            float distance = moment * NearGround.Cell / Math.Max(mass, 0.001f);
            Judge(Math.Abs(distance - 25f) < 1.5f, "at quarter-second cadence the visible puff centre travels " + N(distance, "0.00") + " m in two seconds at 12.5 m/s");
            trail.Clear();
            Sample(strip, 0, 0, 12);
            Sample(bare, 0, 0.25f, 12.25);
            Array.Copy(bare, picture, bare.Length);
            trail.AddTo(picture, trail.Blend(12.375));
            Judge(trail.Blend(12.25) == 0f && trail.Blend(12.5) == 1f &&
                Math.Abs(picture[centre + 1].Y - 0.5f * trail.At(centre + 1)) < 1e-5f,
                "display interpolates transport between steps while the source stays unchanged");
            trail.Clear();
            Sample(strip, 0, 0, 14);
            for (int j = 0; j < side; j++)
                bare[j * side + side / 2 - 1].X = NearGround.Unknown;
            Sample(bare, 0, -1, 15);
            Judge(picture[centre - 1].Y == 0f && !trail.Active, "unknown terrain cannot receive or relay a puff");

            Vector4 CrossRidge(float life, float destination, float seconds, float follow = 0.5f)
            {
                var mountain = new Vector4[side * side];
                mountain[centre] = new Vector4(80f, 1f, 0.25f, 0f);
                mountain[centre + 1].X = destination;
                trail.Clear();
                trail.Step(mountain, true, 0, 0, Vector3.Right, Vector3.Up,
                    Vector3D.Zero, 0, 12.5f, 7f, 0f, Vector3D.Zero, lifetime: life);
                trail.Step(mountain, false, 0, 0, Vector3.Right, Vector3.Up,
                    new Vector3D(NearGround.Cell, 0, 0), seconds, 12.5f, 7f, 0f, Vector3D.Zero, lifetime: life, follow: follow);
                var layer = trail.Layer(centre + 1, mountain[centre + 1]);
                Judge(mountain[centre + 1].X == destination && mountain[centre + 1].Y == 0f,
                    "the drift never paints or raises ground below it");
                return layer;
            }
            var detached = CrossRidge(1f, 0f, 1f, 0f);
            Judge(Math.Abs(CrossRidge(1f, 0f, 1f).X - 76.155f) < 0.001f &&
                Math.Abs(CrossRidge(1f, 0f, 1f, 1f).X - 66.78f) < 0.001f,
                "half and full terrain following limit descent to a quarter and all of horizontal travel plus settling");
            var cliff = new Vector4[side * side];
            cliff[centre] = new Vector4(80f, 1f, 0f, 0f);
            cliff[centre + 1] = cliff[centre + 2] = cliff[centre + 3] = new Vector4(0f, 1f, 0f, 0f);
            PowderTrail.Feather(cliff);
            Judge(cliff[centre].Y == 1f && cliff[centre + 1].X == 80f && cliff[centre + 1].Y == 0f &&
                cliff[centre + 2].Y == 0f && cliff[centre + 3].Y == 1f, "no vertical ribbon between ridge and valley");
            Judge(detached.X > 79f && detached.X < 80f && detached.Y > 0.5f && detached.Y < 0.52f &&
                Math.Abs(detached.Z - 0.25f) < 0.001f, "powder leaves an 80 m cliff at ridge height with its exposure and settles slowly");
            Judge(CrossRidge(0.25f, 0f, 2f).Y == 0f && CrossRidge(4f, 0f, 2f).Y > 0.7f,
                "lifetime changes persistence across open air");
            Judge(CrossRidge(4f, 110f, 1f).Y == 0f, "a solid wall blocks the plume");
        }

        private static void Mixed()
        {
            Say("The weather is known at the camera, and nothing of it without air:");
            Scene(10, Middle, CellRule.StockDepth);
            using (ConditionsView view = Conditions.Take())
                CloudCells.Step(view, Middle, 0f, 3200f, 5, true);
            using (ConditionsView view = Conditions.Take())
            {
                bool exact = true;
                foreach (Vector3 way in new[] { Middle, Vector3.Normalize(Middle + Conditions.East(Middle) * 0.002f) })
                {
                    CloudAsk.CameraPair(view, Middle, view.At(Middle), way, out var over, out var comes);
                    CloudAsk.Over(Middle, out var direct);
                    CloudAsk.Over(way, out var source);
                    exact &= over.Equals(direct) && comes.Equals(source);
                }
                Judge(exact, "batched overhead and slanted cloud queries agree with the individual samples");
            }
            Vector3D camera = (Vector3D)Middle * (Planets.Now.LowGround + 2.0);
            Sky.NoteNewHere(camera);
            Judge(Sky.NewHere != null && Planets.AirHere, "with the new weather it is known at the camera what the weather does there");
            float all = Lightning.AllInReach(camera, out int storms, out _);
            Judge(storms > 0 && all > 0f, storms + " storms in reach, " + N(all, "0.00") + " strong in all");
            InWords();

            // The camera on a moon without air beside the planet.
            Sky.TestMoon = 130f;
            Planets.MadeUp();
            Sky.NoteNewHere(Planets.Now.Bare.Centre + new Vector3D(0.0, Planets.Now.Bare.Radius, 0.0));
            Judge(Sky.NewHere == null && !Planets.AirHere, "on a moon without air, in reach of the planet's storms, nothing of them is known");
            Sky.TestMoon = 0f;
            Planets.MadeUp();

            // A storm left over in the caller's array is not given out again (more in reach than there is room for, and the array used at another place before).
            var old = new Storm[24];
            for (int n = 0; n < old.Length; n++)
                old[n] = new Storm { Way = -Middle, Charge = 0.9f };
            Scene(10, Middle, CellRule.StockDepth);
            using (ConditionsView view = Conditions.Take())
                CloudCells.Step(view, Middle, 0f, 3200f, 5, true);
            int got = CloudAsk.Storms(Middle, 60000f, old);
            float furthest = 0f;
            bool falling = true;
            for (int n = 0; n < got; n++)
            {
                furthest = Math.Max(furthest, (old[n].Way - Middle).Length() * Planets.Now.LowGround);
                falling &= n == 0 || old[n].Charge <= old[n - 1].Charge;
            }

            Judge(got == old.Length && furthest <= 60000f && falling, got + " storms asked for with an old list in hand, the strongest first: the furthest is " + N(furthest / 1000f, "0") + " km off, and none is left over from before");
        }
    }

    internal static partial class WeatherState
    {
        /// <summary>For the check of what is heard: has this be what the cells say at the camera, for twenty seconds.</summary>
        internal static void SettleForCheck(Sky.HereNew here)
        {
            Sky.PretendNewHere(here);
            for (int n = 0; n < 200; n++)
                FollowNewWeather();
            ShowFrame();
        }
    }

    internal sealed partial class WeatherMap
    {
        /// <summary>For the check of the showers: the share of the ground that the new model has under showers, cell by cell.</summary>
        internal static float[] ShowersNow => _now._air.Showers;

        /// <summary>And the moment of its weather that it has come to.</summary>
        internal static double ClockNow => _now._clock;
    }
}
