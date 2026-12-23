using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    // Test code: every low from its birth to its death, what the weather is on the mean in its own frame, and what a place sees as one goes over (tools\lows-watch.ps1). The game never asks for it.
    // It stands by itself, so that it can be built against another copy's model as well (WS_OLD_MODEL: one without the join's rule for storms).
    internal sealed partial class WeatherMap
    {
        private const int LwGrid = 45, LwFields = 30, LwKinds = 3, LwStages = 3, LwPlace = 24;
        private const float LwCell = 0.2f;        // sizes of the low from one cell of its own grid to the next
        internal static readonly string[] LwNames = { "any cloud", "low cloud", "closed grey", "layered", "high cloud", "sheet km", "steady rain", "steady rain falls", "drizzle falls", "shower share", "thunder share x100", "wind at the ground", "wind along", "wind across", "warmth off the mean",
            "water off the mean", "front", "cold front line", "brings colder K/x", "lift", "sinking", "high air full", "top full", "runs together", "clear", "pressure", "rising", "unstable", "deep grey", "area" };

        private static int LwCellOf(float lat, float lon) { int y = Math.Min(Math.Max((int)((0.5 - lat / Math.PI) * Globe.H), 0), Globe.H - 1), x = (int)((lon / (2 * Math.PI) + 0.5) * Globe.W) & (Globe.W - 1); return x + y * Globe.W; }
        private static int LwCellOf(Vector3 w) { return LwCellOf((float)Math.Asin(MathHelper.Clamp(w.Y, -1f, 1f)), (float)Math.Atan2(w.Z, w.X)); }

        public static string LowsWatch(string asked)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var plan = new Planned(asked);
            string into = plan.Word("into");
            double days = plan.Number("days", 12f), runIn = plan.Number("runin", 12f);
            int seed = (int)plan.Number("seed", 5f), every = (int)plan.Number("every", 5f), maps = (int)plan.Number("maps", 0f);
            var watch = Stopwatch.StartNew();
            Resolved.Fresh();
            WeatherMap map = MadeUpNew();
            _now = map;
            AirModel air = map._air;
            air.Threads = (int)plan.Number("threads", 1f);
            air.Begin((ulong)seed, 0.0);
            if (seed != 5) map._seed ^= (ulong)seed * 0x9E3779B97F4A7C15UL;
            air.Pace(true, 0f);
            for (int n = (int)Math.Ceiling(runIn * air.Crossing / air.Dt); n > 0; n--) map.Followed(1, 1);
            air.Pace(false, 0f);
            double day = map._sky.Day > 0.0 ? map._sky.Day : 7200.0;
            for (int n = (int)Math.Ceiling(day / air.Dt); n > 0; n--) map.Followed(1, 1);
            CellRule rule;
            using (ConditionsView view = map.SatToldL()) rule = SatRuleL(view);
            var field = new CellField(); var set = new CellSet(); float[] reach = { 1e-3f, 1e6f, 1e6f };
            var sums = new double[LwKinds * LwStages, LwFields, LwGrid * LwGrid]; var looksOf = new int[LwKinds * LwStages]; var flash = new double[LwKinds * LwStages, LwGrid * LwGrid]; var began = new double[LwKinds * LwStages, LwGrid * LwGrid];
            var lows = new StringBuilder("look,id,lat,lon,size,want,grown,turns,age,way,contrast,moist,heat,fed,vE,vN,steerE,steerN,blows,best,bornlat,bornlon\n");
            var flashes = new StringBuilder("look,key,lat,lon,charge,front,cold,low,x,y,new\n");
            var ids = new Dictionary<Vector3, int>(); var was = new Dictionary<int, Vector3>(); var known = new HashSet<long>();
            // places: spread evenly over 35 to 60 degrees on both sides, and as many over 10 to 30
            var places = new List<Vector3>(); int all = 2600;
            for (int pass = 0; pass < 2; pass++)
                for (int n = 0; n < all; n++) { Vector3 w = Lattice2(n, all); double lat = Math.Abs(Math.Asin(w.Y)) * 57.29578; if (pass == 0 ? lat >= 35 && lat < 60 : lat >= 12 && lat < 28 && n % 2 == 0) places.Add(w); }
            var here = new float[places.Count * LwPlace]; var hereBytes = new byte[here.Length * 4];
            var placeFile = new BufferedStream(File.Create(Path.Combine(into, "places.f32"))); var mapFile = maps > 0 ? new BufferedStream(File.Create(Path.Combine(into, "maps.u8"))) : null;
            float hear = KindLimit.Hearing * air.Depth / air.Land.Radius;
            int steps = (int)Math.Round(days * day / air.Dt), looks = 0, mapped = 0;
            double stormsAll = 0, lineAll = 0; var lineSum = new double[20];
            for (int n = 1; n <= steps; n++)
            {
                for (int k = 0; k < air.LowCount; k++) if (!ids.ContainsKey(air.Lows[k].Born)) ids[air.Lows[k].Born] = ids.Count;
                if (n % every == 0) { was.Clear(); for (int k = 0; k < air.LowCount; k++) was[ids[air.Lows[k].Born]] = air.Lows[k].At; }
                map.Followed(1, 1);
                if (n % every != 0) continue;
                looks++;
                using (ConditionsView view = map.SatToldL())
                {
                    Condition[] told = view.New.Cells;
                    field.Make(view, air.Clock);
                    rule.Find(field, Vector3.Up, reach, set);
#if !WS_OLD_MODEL
                    // What the air is worth along the cold fronts of 35 to 60 degrees, and what of it is missing for a storm.
                    for (int i = 0; i < Globe.N; i++)
                    {
                        float la = Math.Abs(Globe.Lat[i / Globe.W]) * 57.3f; if (la < 35f || la > 60f) continue;
                        float cold = air.Comes[i] > 0f ? air.Comes[i] / AirRules.ComesBy : 0f; cold *= cold; cold = cold * cold / (1f + cold * cold); float line = cold * AirModel.Sat(0.5f - 1.5f * air.Under[i]); double area = Globe.Cos[i / Globe.W];
                        lineAll += area; if (line < 0.3f) continue;
                        float q = air.Damp[i] * air.Thins[i] * air.Richer[i];
                        double[] v = { area, line, air.Warm[i], q, 2.5 * q, AirRules.FrontFeeds * line * q, air.HighWarmF[i], 2.125 * AirModel.Full(air.HighWarmF[i]), air.Chill[i], air.HighDampF[i], air.Breaks[i], air.Rises[i], told[i].Unstable, (told[i].Lid - told[i].Base) / 1000.0, (told[i].Top - told[i].Base) / 1000.0, told[i].Steady, told[i].Low, air.Breaks[i] > 0.3f ? 1 : 0, air.Heat[i], (told[i].Freeze - told[i].Base) / 1000.0 };
                        for (int k = 0; k < v.Length; k++) lineSum[k] += k == 0 ? area : v[k] * area;
                    }
#endif
                    int lowsNow = air.LowCount; var ax = new Vector3[lowsNow]; var ay = new Vector3[lowsNow]; var clas = new int[lowsNow]; var idOf = new int[lowsNow];
                    for (int k = 0; k < lowsNow; k++)
                    {
                        ref Low low = ref air.Lows[k];
                        if (!ids.TryGetValue(low.Born, out int id)) ids[low.Born] = id = ids.Count;
                        idOf[k] = id;
                        Globe.Axes(low.At, out Vector3 east, out Vector3 north);
                        Vector3 v = was.TryGetValue(id, out Vector3 old) ? (low.At - old) * (air.R / air.Dt) : Vector3.Zero;
                        float vE = Vector3.Dot(v, east), vN = Vector3.Dot(v, north), sE = Globe.At(air.CSteerE, Globe.CW, Globe.CH, low.At), sN = Globe.At(air.CSteerN, Globe.CW, Globe.CH, low.At);
                        // Its own frame: x the way it goes (turned round for one that goes west, so that east is always on the right), y to the pole's side.
                        float ue = vE, un = vN, l = (float)Math.Sqrt(ue * ue + un * un); if (l < 0.3f) { ue = 1f; un = 0f; } else { ue /= l; un /= l; } if (ue < 0f) { ue = -ue; un = -un; }
                        ax[k] = east * ue + north * un; ay[k] = (north * ue - east * un) * (low.At.Y >= 0f ? 1f : -1f);
                        int kind = low.Moist > 0.5f ? 1 : Math.Abs(low.At.Y) > 0.5f ? 0 : 2, stage = low.Turns < 0.8f ? 0 : low.Turns < 2.4f ? 1 : 2;
                        clas[k] = kind * LwStages + stage;
                        float blows = low.Want * AirModel.Ease(0f, 1f, low.Grown) * air.By.LowsStrength;
                        lows.Append(string.Format(c, "{0},{1},{2:0.0},{3:0.0},{4:0.0000},{5:0.0},{6:0.000},{7:0.00},{8:0},{9},{10:0.00},{11:0.00},{12:0.00},{13:0.00},{14:0.00},{15:0.00},{16:0.00},{17:0.00},{18:0.0},{19:0.0},{20:0.0},{21:0.0}\n", looks, id, Math.Asin(low.At.Y) * 57.29578, Math.Atan2(low.At.Z, low.At.X) * 57.29578, low.Size * Math.Max(air.By.LowsSize, 0.1f), low.Want, low.Grown, low.Turns, low.Age, low.Way, low.Contrast, low.Moist, low.Heat, low.Fed, vE, vN, sE, sN, blows, low.Best, Math.Asin(low.Born.Y) * 57.29578, Math.Atan2(low.Born.Z, low.Born.X) * 57.29578));
                        if (looks % 2 == 0) LwTake(air, told, ref low, ax[k], ay[k], clas[k], sums, looksOf);
                    }

                    for (int kind = 1; kind < 3; kind++)
                        for (int m = 0; m < set.Count[kind]; m++)
                        {
                            ref Cell cell = ref set.Cells[kind][m];
                            if (cell.Charge <= 0.03f || cell.Radius < 9f) continue;
                            stormsAll++;
                            long key = ((long)kind << 61) ^ ((long)cell.Patch << 28) ^ (cell.Round & 0xFFFFFFF); bool first = known.Add(key);
                            int best = -1; float near = 4.5f, bx = 0f, by = 0f;
                            for (int k = 0; k < lowsNow; k++)
                            {
                                float size = air.Lows[k].Size * Math.Max(air.By.LowsSize, 0.1f); Vector3 off = (cell.Way - air.Lows[k].At) / size; float d = off.Length();
                                if (d >= 4.5f) continue;
                                float x = Vector3.Dot(off, ax[k]), y = Vector3.Dot(off, ay[k]); int gx = (int)Math.Round(x / LwCell) + LwGrid / 2, gy = (int)Math.Round(y / LwCell) + LwGrid / 2;
                                if (looks % 2 == 0 && gx >= 0 && gy >= 0 && gx < LwGrid && gy < LwGrid) { flash[clas[k], gx + gy * LwGrid]++; }
                                if (first && gx >= 0 && gy >= 0 && gx < LwGrid && gy < LwGrid) began[clas[k], gx + gy * LwGrid]++;
                                if (d < near) { near = d; best = k; bx = x; by = y; }
                            }
                            int at = LwCellOf(cell.Way);
                            flashes.Append(string.Format(c, "{0},{1},{2:0.00},{3:0.00},{4:0.00},{5:0.00},{6:0.00},{7},{8:0.00},{9:0.00},{10}\n", looks, key, Math.Asin(cell.Way.Y) * 57.29578, Math.Atan2(cell.Way.Z, cell.Way.X) * 57.29578, cell.Charge, air.Front[at], air.Comes[at], best < 0 ? -1 : idOf[best], bx, by, first ? 1 : 0));
                        }

                    for (int p = 0; p < places.Count; p++)
                    {
                        Vector3 w = places[p]; int at = LwCellOf(w); ref Condition t = ref told[at]; int o = p * LwPlace;
                        float wet = 0f, loud = 0f, over = 0f;
                        for (int kind = 1; kind < 3; kind++)
                            for (int m = 0; m < set.Count[kind]; m++)
                            {
                                ref Cell cell = ref set.Cells[kind][m];
                                if (cell.Rain <= 0.05f && cell.Charge <= 0.03f) continue;
                                float d = (cell.Way - w).Length();
                                if (cell.Rain > 0.05f && d * air.R < 0.7f * cell.Radius) wet = Math.Max(wet, cell.Rain);
                                if (cell.Charge > 0.03f && cell.Radius >= 9f) { if (d < hear) loud = Math.Max(loud, cell.Charge); if (d * air.R < 1.5f * cell.Radius) over = 1f; }
                            }
                        int best = -1; float near = 1e9f, bx = 0f, by = 0f, blow2 = 0f;
                        for (int k = 0; k < lowsNow; k++)
                        {
                            float size = air.Lows[k].Size * Math.Max(air.By.LowsSize, 0.1f); Vector3 off = (w - air.Lows[k].At) / size; float d = off.Length();
                            if (d < near) { near = d; best = k; bx = Vector3.Dot(off, ax[k]); by = Vector3.Dot(off, ay[k]); blow2 = air.Lows[k].Want * AirModel.Ease(0f, 1f, air.Lows[k].Grown) * air.By.LowsStrength; }
                        }
                        here[o] = t.Low; here[o + 1] = t.High; here[o + 2] = LwClosed(ref t) ? 1f : 0f; here[o + 3] = t.Layered; here[o + 4] = t.Steady; here[o + 5] = t.Drizzle; here[o + 6] = wet; here[o + 7] = loud; here[o + 8] = over; here[o + 9] = air.Showers[at];
                        here[o + 10] = (float)Math.Sqrt(air.GroundE[at] * air.GroundE[at] + air.GroundN[at] * air.GroundN[at]); here[o + 11] = air.GroundE[at]; here[o + 12] = air.GroundN[at]; here[o + 13] = air.Ts[at]; here[o + 14] = air.Damp[at]; here[o + 15] = near; here[o + 16] = best < 0 ? -1 : idOf[best]; here[o + 17] = bx; here[o + 18] = by; here[o + 19] = blow2; here[o + 20] = air.Warm[at]; here[o + 21] = t.Press; here[o + 22] = air.Fog[at]; here[o + 23] = air.Comes[at];
                    }
                    Buffer.BlockCopy(here, 0, hereBytes, 0, hereBytes.Length); placeFile.Write(hereBytes, 0, hereBytes.Length);
                    if (maps > 0 && looks % maps == 0) { LwMap(air, told, mapFile); mapped++; }
                }
            }
            placeFile.Dispose(); mapFile?.Dispose();
            File.WriteAllText(Path.Combine(into, "lows.csv"), lows.ToString()); File.WriteAllText(Path.Combine(into, "flashes.csv"), flashes.ToString());
            using (var w = new BinaryWriter(File.Create(Path.Combine(into, "frame.f32"))))
                for (int k = 0; k < LwKinds * LwStages; k++)
                {
                    for (int f = 0; f < LwFields; f++) for (int g = 0; g < LwGrid * LwGrid; g++) w.Write((float)(sums[k, f, g] / Math.Max(looksOf[k], 1)));
                    for (int g = 0; g < LwGrid * LwGrid; g++) w.Write((float)(flash[k, g] / Math.Max(looksOf[k], 1)));
                    for (int g = 0; g < LwGrid * LwGrid; g++) w.Write((float)(began[k, g] / Math.Max(looksOf[k], 1)));
                }
            var info = new StringBuilder("{\"looks\":" + looks + ",\"every\":" + every + ",\"dt\":" + air.Dt.ToString(c) + ",\"day\":" + day.ToString(c) + ",\"radius\":" + air.R.ToString(c) + ",\"grid\":" + LwGrid + ",\"cell\":" + LwCell.ToString(c) + ",\"kinds\":" + LwKinds + ",\"stages\":" + LwStages + ",\"mapped\":" + mapped + ",\"maps\":" + maps + ",\"looksOf\":[" + string.Join(",", looksOf) + "],\"storms\":" + (stormsAll / looks).ToString("0.000", c) + ",\"fields\":[\"" + string.Join("\",\"", LwNames) + "\",\"flashing\",\"storms begun\"],\"places\":[");
            for (int p = 0; p < places.Count; p++) info.Append(p > 0 ? "," : "").Append(string.Format(c, "[{0:0.0},{1:0.0}]", Math.Asin(places[p].Y) * 57.29578, Math.Atan2(places[p].Z, places[p].X) * 57.29578));
            File.WriteAllText(Path.Combine(into, "info.json"), info.Append("]}").ToString());
            string end = "looks " + looks + ", lows seen " + ids.Count + ", " + watch.Elapsed.TotalSeconds.ToString("0", c) + " s; ms a step by part: " + string.Join(" ", Array.ConvertAll(air.Ms, v => (v / Math.Max(air.Steps, 1)).ToString("0.0", c)));
            File.WriteAllText(Path.Combine(into, "numbers.csv"), end);
            end += "\nalong the cold fronts of 35-60 (" + (100 * lineSum[0] / Math.Max(lineAll, 1e-9)).ToString("0.00", c) + " % of the ground):"; string[] what = { "", "line", "low air C", "its water g/kg", "worth of that K", "and at a front K", "air above C", "worth of that K", "chill", "air above full", "unstable", "rising", "told unstable", "lid km", "top km", "steady", "low cloud", "unstable over .3", "sun heat", "freezing over base km" };
            for (int k = 1; k < 20; k++) end += " " + what[k] + " " + (lineSum[k] / Math.Max(lineSum[0], 1e-9)).ToString("0.00", c) + ";";
            File.WriteAllText(Path.Combine(into, "numbers.csv"), end);
            Conditions.Clear();
            return end;
        }

        private static Vector3 Lattice2(int n, int of)
        {
            double y = 1.0 - (2.0 * n + 1.0) / of, turn = n * 0.6180339887498949; turn -= Math.Floor(turn);
            double flat = Math.Sqrt(Math.Max(1.0 - y * y, 0.0)), lon = turn * 2.0 * Math.PI - Math.PI;
            return new Vector3((float)(flat * Math.Cos(lon)), (float)y, (float)(flat * Math.Sin(lon)));
        }

        // Closed grey as Satellite.cs counts it: a rain sheet, a layered deck over half the sky, or cloud over seven eighths.
        private static bool LwClosed(ref Condition c) { return c.Steady > 0.05f && c.Low > 0.5f || c.Low > 0.5f && c.Layered > 0.5f || c.Low > 0.875f; }

        private static void LwTake(AirModel air, Condition[] told, ref Low low, Vector3 ax, Vector3 ay, int clas, double[,,] sums, int[] looksOf)
        {
            looksOf[clas]++;
            float size = low.Size * Math.Max(air.By.LowsSize, 0.1f); int half = LwGrid / 2;
            var at = new int[LwGrid * LwGrid]; double warm = 0, damp = 0; int all = 0;
            for (int gy = 0; gy < LwGrid; gy++)
                for (int gx = 0; gx < LwGrid; gx++)
                {
                    float x = (gx - half) * LwCell, y = (gy - half) * LwCell;
                    at[gx + gy * LwGrid] = LwCellOf(Vector3.Normalize(low.At + (ax * x + ay * y) * size));
                    if (x * x + y * y < 16f) { warm += air.Warm[at[gx + gy * LwGrid]]; damp += air.Damp[at[gx + gy * LwGrid]]; all++; }
                }
            warm /= all; damp /= all;
            for (int g = 0; g < at.Length; g++)
            {
                int i = at[g]; ref Condition t = ref told[i];
                Globe.Axes(Globe.Way(i % Globe.W, i / Globe.W), out Vector3 e, out Vector3 n);
                Vector3 wind = e * t.WindE + n * t.WindN; float cold = air.Comes[i] > 0f ? air.Comes[i] / AirRules.ComesBy : 0f; cold *= cold; cold = cold * cold / (1f + cold * cold); bool closed = LwClosed(ref t);
                sums[clas, 0, g] += 1.0 - (1.0 - t.Low) * (1.0 - t.High); sums[clas, 1, g] += t.Low; sums[clas, 2, g] += closed ? 1 : 0; sums[clas, 3, g] += t.Layered * t.Low; sums[clas, 4, g] += t.High; sums[clas, 5, g] += t.Low * Math.Max(t.Deck, 0f) / 1000f;
                sums[clas, 6, g] += t.Steady; sums[clas, 7, g] += t.Steady > 0.05f ? 1 : 0; sums[clas, 8, g] += t.Drizzle > 0.1f ? 1 : 0; sums[clas, 9, g] += air.Showers[i]; sums[clas, 10, g] += 100f * air.Thunder[i];
                sums[clas, 11, g] += Math.Sqrt(air.GroundE[i] * air.GroundE[i] + air.GroundN[i] * air.GroundN[i]); sums[clas, 12, g] += Vector3.Dot(wind, ax); sums[clas, 13, g] += Vector3.Dot(wind, ay); sums[clas, 14, g] += air.Warm[i] - warm; sums[clas, 15, g] += air.Damp[i] - damp;
                sums[clas, 16, g] += air.Front[i] / (air.Front[i] + 3f); sums[clas, 17, g] += cold * AirModel.Sat(0.5f - 1.5f * air.Under[i]); sums[clas, 18, g] += air.Comes[i]; sums[clas, 19, g] += air.Lift[i]; sums[clas, 20, g] += air.Sinks[i]; sums[clas, 21, g] += air.HighDampF[i]; sums[clas, 22, g] += air.TopFull[i]; sums[clas, 23, g] += air.Conv[i];
                sums[clas, 24, g] += t.Low < 0.08f && t.High < 0.1f ? 1 : 0; sums[clas, 25, g] += t.Press; sums[clas, 26, g] += t.Rising; sums[clas, 27, g] += t.Unstable; sums[clas, 28, g] += closed && t.Deck > 900f ? 1 : 0; sums[clas, 29, g] += 1;
            }
        }

        // The whole planet at a moment, a byte a cell: low cloud, high cloud, steady rain, drizzle, showers, thunder's share, warmth, cold line, front, closed and layered, brings
        private static void LwMap(AirModel air, Condition[] told, Stream to)
        {
            byte B(float v) { return (byte)Math.Max(Math.Min(v * 255f + 0.5f, 255f), 0f); }
            var row = new byte[Globe.N * 12];
            for (int i = 0; i < Globe.N; i++)
            {
                ref Condition t = ref told[i];
                row[i] = B(t.Low); row[Globe.N + i] = B(t.High); row[2 * Globe.N + i] = B(t.Steady); row[3 * Globe.N + i] = B(t.Drizzle); row[4 * Globe.N + i] = B(3f * air.Showers[i]); row[5 * Globe.N + i] = B((float)Math.Sqrt(10f * air.Thunder[i])); row[6 * Globe.N + i] = B((air.Warm[i] + 40f) / 100f);
                row[7 * Globe.N + i] = B(0.5f + air.Comes[i] / 200f); row[8 * Globe.N + i] = B(air.Front[i] / (air.Front[i] + 3f)); row[9 * Globe.N + i] = LwClosed(ref t) ? (byte)255 : (byte)0; row[10 * Globe.N + i] = B(t.Deck / 4000f); row[11 * Globe.N + i] = B(air.Damp[i] / 25f);
            }
            to.Write(row, 0, row.Length);
        }

        private ConditionsView SatToldL() { Conditions.Clear(); ConditionsNow(); return Conditions.Take(); }
        private static CellRule SatRuleL(ConditionsView view)
        {
            Resolved use = Resolved.Now;
            var rule = new CellRule(view.LowGround, view.Depth, (uint)(view.Seed ^ (view.Seed >> 32)), MathHelper.Clamp(use.WxCellSize, 0.25f, 4f), MathHelper.Clamp(use.WxCellLife, 0.1f, 10f)).Raining(use.ModelRain);
#if WS_OLD_MODEL
            return rule;
#else
            return rule.Storming(CellRule.StormsOf(use.ModelInstability));
#endif
        }
    }
}
