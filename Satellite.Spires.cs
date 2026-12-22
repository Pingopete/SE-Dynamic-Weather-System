using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    // Looks for thin pillars of cloud that stand by themselves, among the very columns that are drawn (CellRule.Domes), and not by a cell's own figures: `spiky` and `tilted` in Satellite.cs go by a cell's
    // height, width and lean, which the rule itself holds, and so they can not find what a column of a cell or a lobe of a sheet does. Test code.
    internal sealed partial class WeatherMap
    {
        private struct SpireColumn
        {
            public Vector3 Foot, Lean;
            public float Wide, High, Base;
            public int Kind, Piece, Cell;

            // The height over the low ground of its surface over a place, or nothing.
            public float Over(Vector3 at, float low)
            {
                float z = Math.Max(High - Wide, 0f);
                Vector3 off = at - Foot;
                float along = Lean.LengthSquared() > 1e-8f ? MathHelper.Clamp(Vector3.Dot(off, Lean) / Lean.LengthSquared(), 0f, z) : z, d2 = (off - Lean * along).LengthSquared();
                return d2 >= Wide * Wide ? 0f : Base + along + Math.Min(High, Wide) * (float)Math.Sqrt(1f - d2 / (Wide * Wide));
            }
        }

        /// <summary>
        /// A kept weather, of this build or an older one, taken up as a world's is and gone on with under the settings as they are: does it jump, and how long does it take to come round to what this build makes of it?
        /// `asked`: state (a file), hours (of the weather's). A line at some moments: how much the low cloud, the rising air and the lid moved in the step before (a mean over the planet), and what there is of cloud and storms.
        /// </summary>
        public static string SatelliteTakenUp(string asked)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var plan = new Planned(asked);
            Resolved.Fresh();
            MadeUpNew();
            byte[] state;
            using (var file = File.OpenRead(plan.Word("state")))
            using (var packed = new GZipStream(file, CompressionMode.Decompress))
            using (var whole = new MemoryStream())
            {
                packed.CopyTo(whole);
                state = whole.ToArray();
            }

            WeatherMap map = Unpack(state, out string why);
            if (map == null)
                return "failed: " + why;
            _now = map;
            map.Ready();
            map._clock = map._air.Clock;
            map._toldClock = double.NaN;
            map._started = false;
            AirModel air = map._air;
            air.Threads = QuickThreads;
            double begins = air.Clock, ends = plan.Number("hours", 24f) * 3600.0;
            var said = new StringBuilder(string.Format(c, "{0}: a step is {1:0} s\n", Path.GetFileName(Path.GetDirectoryName(plan.Word("state"))), air.Dt));
            Condition[] before = null;
            int n = 0;
            var next = new Queue<double>(new[] { 0.0, 1.0, 2.0, 3.0, 30.0, 60.0, 120.0, 240.0, 480.0, 960.0, 1440.0, 2160.0, 2880.0 });     // (three steps, and then minutes)
            var set = new CellSet();
            var field = new CellField();
            while (next.Count > 0)
            {
                double gone = air.Clock - begins;
                bool now = next.Peek() < 4.0 ? n >= next.Peek() : gone >= next.Peek() * 60.0;
                if (gone > ends)
                    break;
                using (ConditionsView view = map.SatTold())
                {
                    Condition[] told = (Condition[])view.New.Cells.Clone();
                    if (now)
                    {
                        next.Dequeue();
                        double all = 0.0, low = 0.0, movesLow = 0.0, movesRising = 0.0, movesLid = 0.0, most = 0.0;
                        for (int at = 0; at < FN; at++)
                        {
                            double area = Math.Sqrt(Math.Max(1.0 - Math.Pow(Globe.Way(at % Globe.W, at / Globe.W).Y, 2.0), 0.0));
                            all += area;
                            low += area * told[at].Low;
                            if (before == null)
                                continue;
                            double moved = Math.Abs(told[at].Low - before[at].Low);
                            movesLow += area * moved;
                            most = Math.Max(most, moved);
                            movesRising += area * Math.Abs(told[at].Rising - before[at].Rising);
                            movesLid += area * Math.Abs(told[at].Lid - before[at].Lid);
                        }

                        CellRule rule = SatRule(view);
                        field.Make(view, air.Clock);
                        rule.Find(field, Vector3.Up, SatReach(rule, false), set);
                        int storms = 0, anvils = 0;
                        for (int k = 0; k < set.Count[2]; k++)
                        {
                            storms += set.Cells[2][k].Charge > 0.03f ? 1 : 0;
                            anvils += set.Cells[2][k].OwnAnvil.Amount > 0.3f ? 1 : 0;
                        }

                        said.Append(string.Format(c, "  {0,6:0.0} min  step {1,4}  low cloud {2:0.000}  storms {3,3}  anvils {4,3}  lows {5,3}   moved in this step: low {6:0.00000} (most {7:0.000}) rising {8:0.00000} lid {9:0.00} m\n",
                            gone / 60.0, n, low / all, storms, anvils, air.LowCount, movesLow / all, most, movesRising / all, movesLid / all));
                    }

                    before = told;
                }

                map.Followed(1, 1);
                n++;
            }

            Conditions.Clear();
            return said.ToString().TrimEnd();
        }

        /// <summary>`asked`: folder (of a run), tall (metres: only pillars as high as this; 500), slim (so many times as high as wide; 1.7). A line a kept moment, and the worst places added to the run's places.txt as spire1 and on.</summary>
        public static string SatelliteSpires(string asked)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var plan = new Planned(asked);
            string folder = plan.Word("folder");
            float tall = plan.Number("tall", 500f), slim = plan.Number("slim", 1.7f);
            Resolved.Fresh();
            MadeUpNew();
            var said = new StringBuilder();
            string places = Path.Combine(folder, "places.txt");
            List<string> lines = File.Exists(places) ? File.ReadAllLines(places).Where(line => !line.Contains(" spire")).ToList() : new List<string>();
            foreach (string which in new[] { "a", "b" })
            {
                string path = Path.Combine(folder, which + ".weather");
                if (!File.Exists(path))
                    continue;
                byte[] state;
                using (var file = File.OpenRead(path))
                using (var packed = new GZipStream(file, CompressionMode.Decompress))
                using (var whole = new MemoryStream())
                {
                    packed.CopyTo(whole);
                    state = whole.ToArray();
                }

                WeatherMap map = Unpack(state, out string why);
                if (map == null)
                    return "failed: " + why;
                _now = map;
                map.Ready();
                map._clock = map._air.Clock;
                map._toldClock = double.NaN;
                map._started = false;
                var all = new List<SpireColumn>();
                var boxes = new Dictionary<long, List<int>>();
                const float box = 1500f;
                float low;
                int cells = 0;
                long Box(int x, int y, int z) => (long)(x + 4096) << 40 | (long)(y + 4096) << 20 | (long)(uint)(z + 4096);
                using (ConditionsView view = map.SatTold())
                {
                    low = view.LowGround;
                    var field = new CellField();
                    var set = new CellSet();
                    CellRule rule = SatRule(view);
                    field.Make(view, map._clock);
                    rule.Find(field, Vector3.Up, SatReach(rule, false), set);
                    var domes = new Dome[CellRule.DomesMost];
                    for (int kind = 0; kind < 3; kind++)
                        for (int n = 0; n < set.Count[kind]; n++)
                        {
                            ref Cell cell = ref set.Cells[kind][n];
                            if (cell.Radius < 9f && cell.Spread < 9f)
                                continue;
                            cells++;
                            int many = rule.Domes(ref cell, 25f, 1e9f, domes);
                            for (int d = 0; d < many; d++)
                            {
                                Dome dome = domes[d];
                                if (dome.Radius < 25f || dome.Ball > 0.5f)
                                    continue;
                                var one = new SpireColumn { Foot = dome.At * low, Lean = dome.Leans, Wide = dome.Radius, High = dome.Height, Base = cell.Base, Kind = kind, Piece = d, Cell = cells };
                                int x0 = (int)Math.Floor(one.Foot.X / box), y0 = (int)Math.Floor(one.Foot.Y / box), z0 = (int)Math.Floor(one.Foot.Z / box);
                                long key = Box(x0, y0, z0);
                                if (!boxes.TryGetValue(key, out List<int> list))
                                    boxes[key] = list = new List<int>();
                                list.Add(all.Count);
                                all.Add(one);
                            }
                        }

                    var found = new List<KeyValuePair<float, string>>();
                    var belt = new int[3];
                    var of = new int[4];
                    int leaning = 0, slimAll = 0;
                    foreach (SpireColumn one in all)
                    {
                        float aspect = one.High / (2f * one.Wide);
                        if (one.High < tall || aspect < slim)
                            continue;
                        slimAll++;
                        // Its surroundings, at six tenths of its height: open on how many of twelve sides?
                        Vector3 at = one.Foot + one.Lean * (0.6f * one.High), up = Vector3.Normalize(at), east = Conditions.East(up), north = Vector3.Cross(east, up);
                        int open = 0;
                        for (int k = 0; k < 12; k++)
                        {
                            float turn = k * MathHelper.TwoPi / 12f;
                            Vector3 aside = Vector3.Normalize(at + (east * (float)Math.Cos(turn) + north * (float)Math.Sin(turn)) * (1.6f * one.Wide)) * low;
                            Condition there = view.At(Vector3.Normalize(aside));
                            float close = MathHelper.Clamp((there.Low - 0.93f) / 0.065f, 0f, 1f), top = close > 0f ? there.Base + CellRule.SheetTop(ref there, view.Depth) * close : 0f, high = one.Base + 0.6f * one.High;
                            int bx = (int)Math.Floor(aside.X / box), by = (int)Math.Floor(aside.Y / box), bz = (int)Math.Floor(aside.Z / box);
                            for (int m = 0; m < 125 && top < high; m++)
                                if (boxes.TryGetValue(Box(bx + m % 5 - 2, by + m / 5 % 5 - 2, bz + m / 25 - 2), out List<int> list))
                                    foreach (int j in list)
                                    {
                                        SpireColumn other = all[j];
                                        if (other.Cell == one.Cell && other.Piece == one.Piece || other.Base + other.High < high)
                                            continue;
                                        top = Math.Max(top, other.Over(aside, low));
                                    }

                            if (top < high)
                                open++;
                        }

                        if (open < 9)
                            continue;
                        float lat = MathHelper.ToDegrees((float)Math.Asin(MathHelper.Clamp(up.Y, -1f, 1f))), lon = MathHelper.ToDegrees((float)Math.Atan2(up.Z, up.X)), away = Math.Abs(lat);
                        belt[away < 30f ? 0 : away < 45f ? 1 : 2]++;
                        int columns = one.Kind == 0 ? 4 : one.Kind == 1 ? 9 : 12, piece = one.Piece == 0 ? 0 : one.Piece < columns ? 1 : 2;
                        of[piece]++;
                        if (one.Lean.Length() * one.High > 2f * one.Wide)
                            leaning++;
                        found.Add(new KeyValuePair<float, string>(one.High * aspect, string.Format(c, "{0:0.00} {1:0.00} base {2:0} height {3:0} half-width {4:0} times-as-high-as-wide {5:0.00} piece {6} kind {7} open {8} lean {9:0.000} {10:0.000} {11:0.000}",
                            lat, lon, one.Base, one.High, one.Wide, aspect, piece, one.Kind, open, one.Lean.X, one.Lean.Y, one.Lean.Z)));
                    }

                    string worst = found.Count == 0 ? "" : "; the most: " + found.OrderByDescending(p => p.Key).First().Value;
                    said.Append(string.Format(c, "{0} {1}: {2} cells, {3} columns; slim ones {4}; standing free {5} (under 30 deg {6}, 30-45 {7}, beyond {8}; middle columns {9}, side columns {10}, lobes of a sheet {11}; leaning by more than their width {12}){13}\n",
                        Path.GetFileName(folder), which, cells, all.Count, slimAll, found.Count, belt[0], belt[1], belt[2], of[0], of[1], of[2], leaning, worst));
                    int number = 0;
                    foreach (KeyValuePair<float, string> one in found.OrderByDescending(p => p.Key).Take(6))
                        lines.Add(which + " spire" + ++number + " " + one.Value);
                }

                Conditions.Clear();
            }

            File.WriteAllLines(places, lines);
            return said.ToString().TrimEnd();
        }
    }
}
