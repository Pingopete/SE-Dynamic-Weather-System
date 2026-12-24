using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using VRageMath;
using static WeatherSurfaces.Globe;

namespace WeatherSurfaces
{
    // Test code: the budget of heat, of what low air is worth and of storms, by belt, height, kind of ground and hour (tools\heat-budget.ps1). The game never asks for it.
    internal sealed unsafe partial class AirModel
    {
        internal sealed class Tallied
        {
            public const int Belts = 6, Groups = 1 + Belts + 1 + Belts + 5;     // all; low ground and hills by belt; mountains (all); (everything by belt); kinds of ground within 35 degrees
            public static readonly string[] Terms =
            {
                "area", "t", "ts", "q", "fullness rs", "fullness ra", "upper warmth", "upper fullness", "chill", "sun heat", "mixed/depth", "rising", "cover", "worth K", "worth > 0 %", "unstable", "goes on %", "unstable > 0.3 %",
                "lid/depth", "pours %", "thunder %", "feeds", "front line", "arid", "ground warms K/x", "chill K/x", "ground gives g/x", "rain takes g/x", "heaps take g/x", "dry air takes g/x", "low worth", "over1", "moist part K", "upper worth", "fully ready %", "steady %", "lid K",
            };
            public static readonly string[] CTerms = { "area", "relaxes K/x", "storms warm K/x", "sinking warms K/x", "lifting cools K/x", "upper warmth", "low warmth smooth" };
            public readonly double[,,] Sum = new double[Groups, 24, Terms.Length];
            public readonly double[,] CSum = new double[Belts, 7];
            public readonly int[] GroupOf = new int[N * 4];
            public readonly float[] HourOf = new float[N];
            public int Steps;

            public static string Name(int g)
            {
                string[] belts = { "0-10", "10-20", "20-35", "35-50", "50-65", "65-90" }, kinds = { "ice lakes", "snow/ice", "desert", "dry land", "damp land" };
                if (g == 0) return "planet";
                if (g <= Belts) return belts[g - 1] + " low";
                if (g == Belts + 1) return "mountains";
                if (g < Belts + 2 + Belts) return belts[g - Belts - 2];
                return "<35 " + kinds[g - 2 * Belts - 2];
            }

            public static int Belt(float lat) { lat = Math.Abs(lat) * 57.29578f; return lat < 10 ? 0 : lat < 20 ? 1 : lat < 35 ? 2 : lat < 50 ? 3 : lat < 65 ? 4 : 5; }

            public Tallied(AirModel air)
            {
                AirGround land = air.Land;
                for (int i = 0; i < N; i++)
                {
                    int belt = Belt(Globe.Lat[i / W]);
                    bool high = land.Height[i] > 0.3f * air.Depth;
                    int kind = land.Frozen[i] > 0.5f ? !high && land.Rough[i] < 0.25f ? 0 : 1 : land.Water[i] < 0.15f ? 2 : land.Water[i] < 0.35f ? 3 : 4;
                    GroupOf[i * 4] = 0;
                    GroupOf[i * 4 + 1] = high ? Belts + 1 : 1 + belt;
                    GroupOf[i * 4 + 2] = Belts + 2 + belt;
                    GroupOf[i * 4 + 3] = belt <= 2 && !high ? 2 * Belts + 2 + kind : -1;
                }
            }

            public void Put(int i, int hour, float* v)
            {
                double area = v[0];
                for (int k = 0; k < 4; k++)
                {
                    int g = GroupOf[i * 4 + k];
                    if (g < 0) continue;
                    Sum[g, hour, 0] += area;
                    for (int n = 1; n < Terms.Length; n++) Sum[g, hour, n] += v[n] * area;
                }
            }
        }

        internal Tallied Tally;
    }

    internal sealed partial class WeatherMap
    {
        public static string HeatBudget(string asked)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var plan = new Planned(asked);
            string into = plan.Word("into"), name = plan.Word("name", "run");
            double days = plan.Number("days", 21f), runIn = plan.Number("runin", 12f);
            var watch = Stopwatch.StartNew();
            Resolved.Fresh();
            WeatherMap map = MadeUpNew();
            _now = map;
            AirModel air = map._air;
            air.Threads = 1;
            air.Begin((ulong)plan.Number("seed", 5f), 0.0);
            if (plan.Number("seed", 5f) != 5f) map._seed ^= (ulong)plan.Number("seed", 5f) * 0x9E3779B97F4A7C15UL;      // (as in Satellite: each weather its own cells)
            air.Pace(true, 0f);
            for (int n = (int)Math.Ceiling(runIn * air.Crossing / air.Dt); n > 0; n--) map.Followed(1, 1);
            air.Pace(false, 0f);
            double day = map._sky.Day > 0.0 ? map._sky.Day : 7200.0;
            for (int n = (int)Math.Ceiling(day / air.Dt); n > 0; n--) map.Followed(1, 1);
            var places = new SatPlaces(air);
            var count = new SatCount();
            var field = new CellField();
            var set = new CellSet();
            CellRule rule;
            using (ConditionsView view = map.SatTold()) rule = SatRule(view);
            float scale = MathHelper.Clamp(Resolved.Now.WxCellSize, 0.25f, 4f);
            float[] reach = { 1e-3f, 1e6f, 1e6f };
            var flashing = new SatFollow();
            var tally = new AirModel.Tallied(air);
            int steps = (int)Math.Round(days * day / air.Dt), looks = 0, every = 3;
            // of the large cells: how many, strong enough for the lid, in air that goes on, both, and flashing; by belt
            var cells = new double[AirModel.Tallied.Belts, 6];
            // storms: on a front's line, in a low, on mountains, within one large patch and two hours of where another storm began
            double onFront = 0, inLow = 0, onHigh = 0, storms = 0, again = 0, begun = 0;
            var starts = new List<KeyValuePair<double, Vector3>>();
            var known = new HashSet<long>(); var equator = new double[2, 3]; var bare = new double[18, 2, 3]; var begins = new StringBuilder("clock,x,y,z,kind,patch,round,radius,gust\n");
            double budgetTime = 0;
            var daily = new List<double>();     // thunder heard at 0-10 day by day
            double lowCount = 0;
            // (day by day, how much of the sky low cloud, high cloud and grey sheet hide at each place of the coarse map: place.py asks how much of that the place alone tells)
            var dayMean = new float[3 * Globe.CN]; int dayLooks = 0, dayAt = 0; var dayFile = File.Create(Path.Combine(into, "days.f32"));
            var means = new double[13]; double lowsSeen = 0, lowsFull = 0; var course = new StringBuilder("day damp warm soil highdamp highwarm cover highcover lows breaks>1.35 rises>2.9 damp0-15 damp15-35 damp35-90\n");
            for (int n = 1; n <= steps; n++)
            {
                air.Tally = n % 7 == 0 ? tally : null;       // (these steps go in the plain form, which takes three times as long; a day is 120 steps, so every hour of it comes round)
                map.Followed(1, 1);
                air.Tally = null;
                {
                    double a0 = 0, q0 = 0, w0 = 0, s0 = 0, b0 = 0, r0 = 0, c0 = 0, hq = 0, hw = 0, ha = 0, hc = 0; var bq = new double[3]; var ba = new double[3];
                    for (int i = 0; i < Globe.N; i++) { double a = Globe.Cos[i / Globe.W]; a0 += a; q0 += a * air.Damp[i]; w0 += a * air.Warm[i]; s0 += a * air.Soil[i]; b0 += air.Breaks[i] > 1.35f ? a : 0; r0 += air.Rises[i] > 2.9f ? a : 0; c0 += a * air.Cover[i]; hc += a * air.HighCover[i]; double la = Math.Abs(Globe.Lat[i / Globe.W]) * 57.3; int z = la < 15 ? 0 : la < 35 ? 1 : 2; ba[z] += a; bq[z] += a * air.Damp[i]; }
                    for (int i = 0; i < Globe.CN; i++) { double a = Globe.CCos[i / Globe.CW]; ha += a; hq += a * air.HighDamp[i]; hw += a * air.HighWarm[i]; }
                    var v = new[] { q0 / a0, w0 / a0, s0 / a0, hq / ha, hw / ha, c0 / a0, hc / a0, air.LowCount, b0 / a0, r0 / a0, bq[0] / ba[0], bq[1] / ba[1], bq[2] / ba[2] };
                    for (int k = 0; k < v.Length; k++) means[k] += v[k];
                    for (int l = 0; l < air.LowCount; l++) { lowsSeen++; if (air.Lows[l].Size >= 0.1599f * AirRules.TryRoom) lowsFull++; }
                    int perDay = Math.Max((int)Math.Round(day / air.Dt), 1);
                    if (n % perDay == 0) { course.Append(n / perDay); for (int k = 0; k < means.Length; k++) { course.Append(' ').Append((means[k] / perDay).ToString(k == 2 || k == 8 || k == 9 ? "0.0000" : "0.000", c)); means[k] = 0; } course.Append('\n'); File.WriteAllText(Path.Combine(into, "course.txt"), course.ToString()); }
                }
                if (n % every != 0) continue;
                looks++;
                lowCount += air.LowCount;
                Vector3 sunNow = Vector3.Normalize(map._sky.At(air.Clock));
                using (ConditionsView view = map.SatTold())
                {
                    Condition[] told = view.New.Cells;
                    if ((int)(n * air.Dt / day) != dayAt)
                    {
                        for (int i = 0; i < dayMean.Length; i++) dayMean[i] /= Math.Max(dayLooks, 1) * 16f;
                        var bytes = new byte[dayMean.Length * 4]; Buffer.BlockCopy(dayMean, 0, bytes, 0, bytes.Length); dayFile.Write(bytes, 0, bytes.Length); Array.Clear(dayMean, 0, dayMean.Length); dayLooks = 0; dayAt = (int)(n * air.Dt / day);
                    }
                    dayLooks++;
                    for (int i = 0; i < Globe.N; i++) { int ci = (i / Globe.W >> 2) * Globe.CW + (i % Globe.W >> 2); dayMean[ci] += told[i].Low; dayMean[Globe.CN + ci] += told[i].High; dayMean[2 * Globe.CN + ci] += told[i].Low > 0.5f && told[i].Layered > 0.5f || told[i].Low > 0.875f ? 1f : 0f; }
                    if (looks % 3 == 0) SatFields(air, told, places, count, sunNow);
                    if (looks % 3 == 0) for (int i = 0; i < Globe.N; i++) { double la = Math.Abs(Globe.Lat[i / Globe.W]) * 57.29578; double a = Globe.Cos[i / Globe.W]; int k = air.Arid[i] < 0.2f ? 0 : 1, band = Math.Min((int)(la / 5), 17); bare[band, k, 0] += a; bare[band, k, 1] += a * (1.0 - (1.0 - told[i].Low) * (1.0 - told[i].High)); bare[band, k, 2] += a * told[i].Low; if (la >= 10) continue; equator[k, 0] += a; equator[k, 1] += a * (1.0 - (1.0 - told[i].Low) * (1.0 - told[i].High)); equator[k, 2] += a * told[i].Low; }
                    field.Make(view, air.Clock);
                    rule.Find(field, Vector3.Up, reach, set);
                    SatCellsOf(air, told, set, places, count, scale, sunNow);
                    count.Listen(set, KindLimit.Hearing * air.Depth / air.Land.Radius);
                    for (int kind = 1; kind < 3; kind++)
                        for (int k = 0; k < set.Count[kind]; k++)
                        {
                            ref Cell cell = ref set.Cells[kind][k];
                            int at = SatPlaces.Cell(cell.Way), belt = AirModel.Tallied.Belt((float)Math.Asin(cell.Way.Y));
                            if (kind == 2)
                            {
                                bool goes = CellRule.GoesOn(told[at].Unstable) > 0.5f;
                                cells[belt, 0]++;
                                if (cell.Strength > 1.2f) cells[belt, 1]++;
                                if (goes) cells[belt, 2]++;
                                if (goes && cell.Strength > 1.2f) cells[belt, 3]++;
                            }
                            if (cell.Charge <= 0.03f || cell.Radius < 9f) continue;
                            if (kind == 2) cells[belt, 4]++;
                            storms++;
                            float cold = air.Comes[at] > 0f ? air.Comes[at] / AirRules.ComesBy : 0f;
                            if (cold > 0.7f || air.Front[at] > 1.5f) onFront++;
                            if (air.Land.Height[at] > 0.3f * air.Depth) onHigh++;
                            for (int l = 0; l < air.LowCount; l++)
                                if ((air.Lows[l].At - cell.Way).Length() < 3f * air.Lows[l].Size * Math.Max(air.By.LowsSize, 0.1f)) { inLow++; break; }
                            long key = ((long)kind << 61) ^ ((long)cell.Patch << 28) ^ (cell.Round & 0xFFFFFFF);
                            flashing.Look(key, cell.Way, air.Clock, every * air.Dt, Vector3.Zero);
                            if (known.Add(key))
                            {
                                Vector3 where = cell.Way;
                                begins.Append(FormattableString.Invariant($"{air.Clock:0},{where.X:0.00000},{where.Y:0.00000},{where.Z:0.00000},{kind},{cell.Patch},{cell.Round},{cell.Radius:0},{air.Gust[at]:0.00}\n"));
                                begun++;
                                if (starts.Any(s => air.Clock - s.Key < 3600.0 && (s.Value - where).Length() * map._radius < 9000f)) again++;
                                starts.Add(new KeyValuePair<double, Vector3>(air.Clock, cell.Way));
                            }
                        }
                }
            }

            dayFile.Dispose(); File.WriteAllText(Path.Combine(into, "begins.csv"), begins.ToString());
            // How often a storm would begin beside another if storms had nothing to do with each other: the same storms, looked for among those that began at the same hour of other days.
            double chance = 0; int chances = 0;
            foreach (var one in starts)
            {
                double p = 0; int asked1 = 0;
                for (int k = -(int)days; k <= (int)days; k++)
                {
                    double at = one.Key + k * day; if (k == 0 || at < starts[0].Key || at > starts[starts.Count - 1].Key) continue;
                    asked1++; if (starts.Any(s => at - s.Key >= 0 && at - s.Key < 3600.0 && (s.Value - one.Value).Length() * map._radius < 9000f)) p++;
                }
                if (asked1 > 0) { chance += p / asked1; chances++; }
            }
            string challenge = "\nchallenge: lows at the cap of size % " + (100 * lowsFull / Math.Max(lowsSeen, 1)).ToString("0.0", c) + "\n";
            var csv = new StringBuilder("run,place,what,value\n");
            var text = new StringBuilder();
            string F(double v) => double.IsNaN(v) ? "-" : Math.Abs(v) >= 100 ? v.ToString("0", c) : Math.Abs(v) >= 10 ? v.ToString("0.0", c) : v.ToString("0.00", c);
            void Put(string place, string what, double v) { csv.Append(name + "," + place + "," + what + "," + v.ToString("0.####", c) + "\n"); }
            void Both(string what, double v) { Put("planet", what, v); text.Append(what.PadRight(44)).Append(F(v)).Append('\n'); }
            Both("thunder heard at 0-10 %", count.Hears(0, 10)); Both("thunder heard at 0-10 %, middling place", count.Loudest(0, 10, 2.0)); Both("thunder heard at 0-10 %, loudest place in 10", count.Loudest(0, 10, 10.0));
            Both("thunder heard at 10-25 %", count.Hears(10, 25)); Both("thunder heard at 25-35 %", count.Hears(25, 35)); Both("thunder heard at 35-50 %", count.Hears(35, 50)); Both("thunder heard at 50-60 %", count.Hears(50, 60));
            Both("storms at a time", storms / looks); Both("anvils at a time", (count.Cells[0, 5] + count.Cells[0, 6]) / looks);
            double hAll = 0, hNight = 0, hDeep = 0, h1517 = 0, h911 = 0; var hs = new double[24];
            for (int h = 0; h < 24; h++) { double v = hs[h] = count.Hour[h, 8]; hAll += v; if (h >= 18 || h < 6) hNight += v; if (h >= 21 || h < 6) hDeep += v; if (h >= 15 && h <= 17) h1517 += v; if (h >= 9 && h <= 11) h911 += v; }
            Both("storms at 18-6, share %", 100 * hNight / hAll); Both("storms at 21-6, share %", 100 * hDeep / hAll); Both("storms at 15-17 over 9-11", h1517 / Math.Max(h911, 1e-9));
            int peak = Enumerable.Range(0, 24).OrderByDescending(h => hs[h] * 2 + hs[(h + 1) % 24] + hs[(h + 23) % 24]).First();
            Both("storms' hour of most", peak);
            double heaps = count.Dry + count.Wet + count.Flash;
            Both("of 100 heaps dry", 100 * count.Dry / heaps); Both("of 100 heaps shower", 100 * count.Wet / heaps); Both("of 100 heaps thunder", 100 * count.Flash / heaps);
            Both("lightning lasts min", flashing.Life(one => true) / 60.0);
            Both("storms on fronts %", 100 * onFront / storms); Both("storms in lows %", 100 * inLow / storms); Both("storms on mountains %", 100 * onHigh / storms);
            Both("storms begun within 9 km and an hour of another %", 100 * again / Math.Max(begun, 1)); Both("chance of that %", 100 * chance / Math.Max(chances, 1)); Both("any cloud at 0-10 off the desert %", 100 * equator[0, 1] / equator[0, 0]); Both("any cloud at 0-10 over desert %", 100 * equator[1, 1] / Math.Max(equator[1, 0], 1e-9)); Both("low cloud at 0-10 off the desert %", 100 * equator[0, 2] / equator[0, 0]); Both("desert at 0-10 %", 100 * equator[1, 0] / (equator[0, 0] + equator[1, 0]));
            for (int band = 0; band < 18; band++) { Put("lat " + 5 * band, "desert %", 100 * bare[band, 1, 0] / (bare[band, 0, 0] + bare[band, 1, 0])); Put("lat " + 5 * band, "any cloud off the desert %", 100 * bare[band, 0, 1] / Math.Max(bare[band, 0, 0], 1e-9)); Put("lat " + 5 * band, "any cloud over desert %", 100 * bare[band, 1, 1] / Math.Max(bare[band, 1, 0], 1e-9)); Put("lat " + 5 * band, "low cloud off the desert %", 100 * bare[band, 0, 2] / Math.Max(bare[band, 0, 0], 1e-9)); }
            Both("storms begun a day", begun / days); Both("lows at a time", lowCount / looks);
            text.Append("storms at a time by hour: ").Append(string.Join(" ", hs.Select(v => (v / looks).ToString("0.00", c)))).Append('\n');
            for (int h = 0; h < 24; h++) Put("hour " + h, "storms at a time", hs[h] / looks);
            foreach (int k in new[] { 9, 8, 10, 12, 13, 0, 1, 2, 3, 4, 5, 6 }) Both(SatShares[k] + " %", 100.0 * count.Share[0, k] / places.Area[0] / count.Looks);
            text.Append("\nany cloud % by 5 degrees: ").Append(string.Join(" ", Enumerable.Range(0, 18).Select(b => (100 * count.Narrow[b, 1] / count.Narrow[b, 0]).ToString("0", c))));
            text.Append("\nhigh cloud % by 5 degrees: ").Append(string.Join(" ", Enumerable.Range(0, 18).Select(b => (100 * count.Narrow[b, 2] / count.Narrow[b, 0]).ToString("0", c))));
            text.Append("\nstorms at a time by 5 degrees: ").Append(string.Join(" ", Enumerable.Range(0, 18).Select(b => (count.Narrow[b, 7] / looks).ToString("0.00", c)))).Append('\n');
            for (int b = 0; b < 18; b++) { Put("lat " + 5 * b, "any cloud %", 100 * count.Narrow[b, 1] / count.Narrow[b, 0]); Put("lat " + 5 * b, "high cloud %", 100 * count.Narrow[b, 2] / count.Narrow[b, 0]); Put("lat " + 5 * b, "low cloud %", 100 * count.Narrow[b, 8] / count.Narrow[b, 0]); Put("lat " + 5 * b, "storms at a time", count.Narrow[b, 7] / looks); }
            text.Append("\nstorms per 1000 km2, by scope: ").Append(string.Join("; ", Enumerable.Range(0, SatScopes).Where(k => k == 0 || k > SatBelts).Select(k => SatScopeName(k) + " " + (1000.0 * count.Cells[k, 4] / Math.Max(places.Area[k], 1e-6) / looks).ToString("0.000", c)))).Append('\n');
            foreach (int k in Enumerable.Range(1 + SatBelts + SatBelts / 2, SatHeights + SatGrounds)) { Put(SatScopeName(k), "storms per 1000 km2", 1000.0 * count.Cells[k, 4] / Math.Max(places.Area[k], 1e-6) / looks); Put(SatScopeName(k), "storms' share %", 100.0 * count.Cells[k, 4] / Math.Max(count.Cells[0, 4], 1e-6)); }
            text.Append("\nlarge cells by belt: all | strong enough for the lid % | air goes on % | both % | flashing %\n");
            for (int b = 0; b < 6; b++)
            {
                string belt = AirModel.Tallied.Name(AirModel.Tallied.Belts + 2 + b); double all = cells[b, 0];
                text.Append(belt.PadRight(8)).Append(string.Join(" | ", new[] { all / looks, 100 * cells[b, 1] / all, 100 * cells[b, 2] / all, 100 * cells[b, 3] / all, 100 * cells[b, 4] / all }.Select(F))).Append('\n');
                Put(belt, "cells strong %", 100 * cells[b, 1] / all); Put(belt, "cells in air that goes on %", 100 * cells[b, 2] / all); Put(belt, "cells both %", 100 * cells[b, 3] / all); Put(belt, "cells flashing %", 100 * cells[b, 4] / all);
            }
            int G = AirModel.Tallied.Groups, T = AirModel.Tallied.Terms.Length;
            text.Append("\n").Append("term".PadRight(20)); for (int g = 0; g < G; g++) text.Append(AirModel.Tallied.Name(g).PadLeft(14)); text.Append('\n');
            for (int k = 1; k < T; k++)
            {
                text.Append(AirModel.Tallied.Terms[k].PadRight(20));
                for (int g = 0; g < G; g++)
                {
                    double v = 0, a = 0; for (int h = 0; h < 24; h++) { v += tally.Sum[g, h, k]; a += tally.Sum[g, h, 0]; }
                    double m = v / a * (AirModel.Tallied.Terms[k].EndsWith("%") ? 100 : 1); text.Append(F(m).PadLeft(14)); Put(AirModel.Tallied.Name(g), AirModel.Tallied.Terms[k], m);
                }
                text.Append('\n');
            }
            foreach (int g in new[] { 2 * AirModel.Tallied.Belts + 4, AirModel.Tallied.Belts + 2, AirModel.Tallied.Belts + 3, AirModel.Tallied.Belts + 4, AirModel.Tallied.Belts + 5, 2 * AirModel.Tallied.Belts + 6 })
            {
                text.Append("\nby hour: ").Append(AirModel.Tallied.Name(g)).Append('\n');
                foreach (string term in new[] { "ts", "q", "low worth", "upper worth", "worth K", "worth > 0 %", "goes on %", "mixed/depth", "lid/depth", "rising", "upper fullness", "lid K", "thunder %" })
                {
                    int k = Array.IndexOf(AirModel.Tallied.Terms, term);
                    text.Append(term.PadRight(16));
                    for (int h = 0; h < 24; h += 2) { double v = (tally.Sum[g, h, k] + tally.Sum[g, h + 1, k]) / (tally.Sum[g, h, 0] + tally.Sum[g, h + 1, 0]) * (term.EndsWith("%") ? 100 : 1); text.Append((term == "thunder %" ? v.ToString("0.000", c) : F(v)).PadLeft(8)); }
                    text.Append('\n');
                }
            }
            text.Append("\nthe upper air, K a crossing: ").Append(string.Join(" | ", AirModel.Tallied.CTerms)).Append('\n');
            for (int b = 0; b < 6; b++)
            {
                text.Append(AirModel.Tallied.Name(AirModel.Tallied.Belts + 2 + b).PadRight(8));
                for (int k = 1; k < 7; k++) { double v = tally.CSum[b, k] / tally.CSum[b, 0]; text.Append(F(v).PadLeft(12)); Put(AirModel.Tallied.Name(AirModel.Tallied.Belts + 2 + b), "upper: " + AirModel.Tallied.CTerms[k], v); }
                text.Append('\n');
            }
            text.Append("\ntime ").Append(F(watch.Elapsed.TotalSeconds)).Append(" s; ms a step by part: ").Append(string.Join(" ", air.Ms.Select(v => F(v / Math.Max(air.Steps, 1))))).Append("; storms' own work ms ").Append(F(air.Took / Math.Max(air.Taken, 1))).Append('\n');
            text.Append(challenge);
            File.WriteAllText(Path.Combine(into, "budget.txt"), text.ToString());
            File.WriteAllText(Path.Combine(into, "numbers.csv"), csv.ToString());
            Conditions.Clear();
            return text.ToString();
        }
    }
}
