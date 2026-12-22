using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    // Test code: the whole planet's weather written down hour by hour as it is, with nothing worked out from it, so that what is said of the lows can be tried by sums made elsewhere (tools\lows-watch.ps1 -Which LowsDoubt).
    // It shares nothing with LowsWatch.cs but the way a run is begun. The game never asks for it.
    internal sealed partial class WeatherMap
    {
        internal const int LdFields = 17;
        internal static readonly string[] LdNames = { "low", "high", "steady", "drizzle", "showers", "thunder", "layered", "deck", "warm", "damp", "windE", "windN", "raised", "glide", "comes", "conv", "highfull" };

        public static string LowsDoubt(string asked)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var plan = new Planned(asked); string into = plan.Word("into");
            double days = plan.Number("days", 12f), runIn = plan.Number("runin", 12f); int seed = (int)plan.Number("seed", 5f), every = (int)plan.Number("every", 5f);
            var watch = Stopwatch.StartNew();
            Resolved.Fresh();
            WeatherMap map = MadeUpNew(); _now = map; AirModel air = map._air; air.Threads = (int)plan.Number("threads", 1f);
            air.Begin((ulong)seed, 0.0); if (seed != 5) map._seed ^= (ulong)seed * 0x9E3779B97F4A7C15UL;
            air.Pace(true, 0f); for (int n = (int)Math.Ceiling(runIn * air.Crossing / air.Dt); n > 0; n--) map.Followed(1, 1);
            air.Pace(false, 0f);
            double day = map._sky.Day > 0.0 ? map._sky.Day : 7200.0;
            for (int n = (int)Math.Ceiling(day / air.Dt); n > 0; n--) map.Followed(1, 1);
            CellRule rule;
            Conditions.Clear(); ConditionsNow();
            using (ConditionsView view = Conditions.Take())
            {
                Resolved use = Resolved.Now;
                rule = new CellRule(view.LowGround, view.Depth, (uint)(view.Seed ^ (view.Seed >> 32)), MathHelper.Clamp(use.WxCellSize, 0.25f, 4f), MathHelper.Clamp(use.WxCellLife, 0.1f, 10f)).Raining(use.ModelRain).Storming(CellRule.StormsOf(use.ModelInstability));
            }
            var field = new CellField(); var set = new CellSet(); float[] reach = { 1e-3f, 1e6f, 1e6f };
            var lows = new StringBuilder("look,born,x,y,z,size,blows,turns,age,moist\n"); var storms = new StringBuilder("look,key,x,y,z,radius,charge,rain,kind\n");
            var row = new byte[Globe.N * LdFields]; int looks = 0, steps = (int)Math.Round(days * day / air.Dt);
            byte B(float v) { return (byte)Math.Max(Math.Min(v * 255f + 0.5f, 255f), 0f); }
            using (var to = new BufferedStream(File.Create(Path.Combine(into, "doubt.u8")), 1 << 22))
                for (int n = 1; n <= steps; n++)
                {
                    map.Followed(1, 1);
                    if (n % every != 0) continue;
                    looks++;
                    Conditions.Clear(); ConditionsNow();
                    using (ConditionsView view = Conditions.Take())
                    {
                        Condition[] told = view.New.Cells; int N = Globe.N;
                        for (int i = 0; i < N; i++)
                        {
                            ref Condition t = ref told[i];
                            row[i] = B(t.Low); row[N + i] = B(t.High); row[2 * N + i] = B(t.Steady); row[3 * N + i] = B(t.Drizzle); row[4 * N + i] = B(2f * air.Showers[i]); row[5 * N + i] = B((float)Math.Sqrt(air.Thunder[i])); row[6 * N + i] = B(t.Layered); row[7 * N + i] = B(t.Deck / 5000f);
                            row[8 * N + i] = B((air.Warm[i] + 50f) / 100f); row[9 * N + i] = B(air.Damp[i] / 30f); row[10 * N + i] = B(0.5f + air.GroundE[i] / 60f); row[11 * N + i] = B(0.5f + air.GroundN[i] / 60f);
                            row[12 * N + i] = B(air.Raised[i]); row[13 * N + i] = B(0.5f + 0.5f * air.Glides[i]); row[14 * N + i] = B(0.5f + air.Comes[i] / 400f); row[15 * N + i] = B(0.5f + air.Conv[i] / 60f); row[16 * N + i] = B(air.HighDampF[i] / 1.2f);
                        }
                        to.Write(row, 0, row.Length);
                        field.Make(view, air.Clock); rule.Find(field, Vector3.Up, reach, set);
                        for (int kind = 1; kind < 3; kind++)
                            for (int m = 0; m < set.Count[kind]; m++)
                            {
                                ref Cell cell = ref set.Cells[kind][m]; if (cell.Charge <= 0.03f || cell.Radius < 9f) continue;
                                storms.Append(string.Format(c, "{0},{1},{2:0.0000},{3:0.0000},{4:0.0000},{5:0},{6:0.00},{7:0.00},{8}\n", looks, ((long)kind << 61) ^ ((long)cell.Patch << 28) ^ (cell.Round & 0xFFFFFFF), cell.Way.X, cell.Way.Y, cell.Way.Z, cell.Radius, cell.Charge, cell.Rain, kind));
                            }
                    }
                    for (int k = 0; k < air.LowCount; k++)
                    {
                        ref Low low = ref air.Lows[k];
                        lows.Append(string.Format(c, "{0},{1:0.00000} {2:0.00000} {3:0.00000},{4:0.00000},{5:0.00000},{6:0.00000},{7:0.0000},{8:0.0},{9:0.00},{10:0},{11:0.00}\n", looks, low.Born.X, low.Born.Y, low.Born.Z, low.At.X, low.At.Y, low.At.Z, low.Size * Math.Max(air.By.LowsSize, 0.1f), low.Want * AirModel.Ease(0f, 1f, low.Grown) * air.By.LowsStrength * air.By.Wind, low.Turns, low.Age, low.Moist));
                    }
                }
            File.WriteAllText(Path.Combine(into, "lows.csv"), lows.ToString()); File.WriteAllText(Path.Combine(into, "storms.csv"), storms.ToString());
            using (var w = new BinaryWriter(File.Create(Path.Combine(into, "ground.f32")))) for (int i = 0; i < Globe.N; i++) { w.Write(air.Arid[i]); w.Write(air.Land.Water[i]); w.Write(air.Colder[i]); }
            string end = "{\"looks\":" + looks + ",\"every\":" + every + ",\"dt\":" + air.Dt.ToString(c) + ",\"day\":" + day.ToString(c) + ",\"R\":" + air.R.ToString(c) + ",\"depth\":" + air.Depth.ToString(c) + ",\"W\":" + Globe.W + ",\"H\":" + Globe.H + ",\"axis\":[" + string.Format(c, "{0},{1},{2}", air.Sun.Axis.X, air.Sun.Axis.Y, air.Sun.Axis.Z) + "],\"seconds\":" + watch.Elapsed.TotalSeconds.ToString("0", c) + ",\"ms\":[" + string.Join(",", Array.ConvertAll(air.Ms, v => (v / Math.Max(air.Steps, 1)).ToString("0.00", c))) + "],\"fields\":[\"" + string.Join("\",\"", LdNames) + "\"]}";
            File.WriteAllText(Path.Combine(into, "info.json"), end); File.WriteAllText(Path.Combine(into, "numbers.csv"), end);
            Conditions.Clear();
            return end;
        }
    }
}
