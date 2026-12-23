using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using VRageMath;
using static WeatherSurfaces.Globe;

namespace WeatherSurfaces
{
    /// <summary>
    /// The books of the weather's water: what comes in, what moves and what goes out, at every place, summed over a run (tools\books.ps1). Test code: nothing in the game asks for it. It is kept by the
    /// plain form of the sums only (AirModel.Plain), on one thread.
    /// </summary>
    internal static class AirBooks
    {
        public static bool On;

        // Of the low air, g/kg a crossing; then what the place was like on the mean.
        public static readonly string[] Names =
        {
            "gives", "dew", "rainSteady", "rainPours", "rainDrizzle", "overTop", "driesAlways", "driesHeat", "driesSinks", "driesHighland", "heapsUp", "carried",          // 0-11: the low water's budget
            "q", "full", "rs", "ra", "top", "topMix", "topLift", "topSink", "topArid", "cover", "layered", "highCover", "high", "steady", "drizzle", "pours", "showers",       // 12-28
            "broad", "sink", "conv", "front", "climbs", "rises", "act", "mixed", "t", "climate", "under", "blow", "heat", "fog", "heapsLift", "broadLift", "worth", "breaks", "highWarm", "soil",    // 29-48
            "groundN", "cloudE", "cloudN", "upE", "upN", "holds",                                                                                              // 49-54
        };

        // Of the higher air (coarse map), shares of full a crossing.
        public static readonly string[] HighNames = { "hCarried", "hLift", "hDries", "hRain", "hSinks", "h", "alongE", "alongN", "steerE", "steerN", "backE", "backN", "conv", "vv", "hh", "hvN" };

        public static double[][] Sum;       // [term][cell]
        public static double[][] High;      // [term][coarse cell]
        public static double[] Hour;        // [hour x belt(6) x term]
        public static double[] HourArea;
        public static long Steps;
        public static float[] Before;       // the low water before it was carried
        public static float[] HighBefore;

        public static void Begin()
        {
            Sum = Names.Select(n => new double[N]).ToArray();
            High = HighNames.Select(n => new double[CN]).ToArray();
            Hour = new double[24 * 6 * Names.Length];
            HourArea = new double[24 * 6];
            Before = new float[N];
            HighBefore = new float[CN];
            Steps = 0;
            On = true;
        }

        [ThreadStatic] private static float[] _now;
        public static float[] Row => _now ?? (_now = new float[Names.Length]);

        public static void Put(int i, int hour)
        {
            float[] v = Row;
            int y = i / W, belt = Math.Min((int)(Math.Abs(Lat[y]) * 12.0 / Math.PI), 5), at = (hour * 6 + belt) * Names.Length;
            HourArea[hour * 6 + belt] += Cos[y];
            for (int k = 0; k < v.Length; k++)
            {
                Sum[k][i] += v[k];
                Hour[at + k] += v[k] * Cos[y];
            }
        }
    }

    internal sealed partial class WeatherMap
    {
        /// <summary>A run of the weather with its water's books kept. `asked` as for Satellite: into, days, seed, runin, every. Written: books.bin (numbers of 4 bytes, in the order books.txt names them).</summary>
        public static string Books(string asked)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew(); string spent = "";
            var plan = new Planned(asked);
            string into = plan.Word("into");
            double days = plan.Number("days", 21f), runIn = plan.Number("runin", 12f);
            int every = (int)plan.Number("every", 10f);
            Resolved.Fresh();
            AirModel.Plain = AirRules.TryPlain > 0f;
            WeatherMap map = MadeUpNew();
            _now = map;
            AirModel air = map._air;
            air.Threads = 1;
            spent += " made " + watch.ElapsedMilliseconds;
            air.Begin((ulong)plan.Number("seed", 5f), 0.0);
            air.Pace(true, 0f);
            for (int n = (int)Math.Ceiling(runIn * air.Crossing / air.Dt); n > 0; n--)
                map.Followed(1, 1);
            air.Pace(false, 0f);
            for (int n = (int)Math.Ceiling(3600.0 / air.Dt); n > 0; n--)
                map.Followed(1, 1);

            spent += " settled " + watch.ElapsedMilliseconds;
            double day = map._sky.Day > 0.0 ? map._sky.Day : 7200.0;
            int steps = (int)Math.Round(days * day / air.Dt), looks = 0;
            var kinds = Enumerable.Range(0, 9).Select(n => new float[FN]).ToArray();     // clear, veil, scattered, broken, sheet, rain, fog; and low, high as told
            var globe = new List<string>();
            AirBooks.Begin();
            for (int n = 1; n <= steps; n++)
            {
                AirModel.Plain = AirRules.TryPlain > 0f || n % 5 == 0; AirBooks.On = n % 5 == 0;      // (a step in five is written down: 24 to a day)
                map.Followed(1, 1);
                if (n % every != 0)
                    continue;
                looks++;
                using (ConditionsView view = map.SatTold())
                {
                    Condition[] told = view.New.Cells;
                    for (int at = 0; at < FN; at++)
                    {
                        ref Condition c = ref told[at];
                        int kind = air.Fog[at] > 0.5f ? 6 : c.Low < 0.08f ? c.High > 0.1f ? 1 : 0 : c.Steady > 0.05f && c.Low > 0.5f ? 5 : c.Low > 0.5f && c.Layered > 0.5f || c.Low > 0.875f ? 4 : c.Low > 0.5f ? 3 : 2;      // (as SatFields has it)
                        kinds[kind][at]++;
                        kinds[7][at] += c.Low;
                        kinds[8][at] += c.High;
                    }
                }
            }

            AirBooks.On = false;
            var names = new List<string>();
            using (var to = new BinaryWriter(File.Create(Path.Combine(into, "books.bin"))))
            {
                void Field(string name, Func<int, double> value, int many)
                {
                    names.Add(name + " " + many);
                    for (int i = 0; i < many; i++)
                        to.Write((float)value(i));
                }

                double per = AirBooks.Steps;
                for (int k = 0; k < AirBooks.Names.Length; k++) { int m = k; Field(AirBooks.Names[k], i => AirBooks.Sum[m][i] / per, Globe.N); }
                string[] kindNames = { "kClear", "kVeil", "kScattered", "kBroken", "kSheet", "kRain", "kFog", "toldLow", "toldHigh" };
                for (int k = 0; k < 9; k++) { int m = k; Field(kindNames[k], i => kinds[m][i] / (double)looks, Globe.N); }
                Field("height", i => air.Land.Height[i], Globe.N); Field("region", i => air.Region[i], Globe.N); Field("colder", i => air.Colder[i], Globe.N); Field("water", i => air.AirWater[i], Globe.N); Field("arid", i => air.Arid[i], Globe.N);
                Field("frozen", i => air.Land.Frozen[i], Globe.N); Field("clime", i => air.Clime[i], Globe.N);
                for (int k = 0; k < AirBooks.HighNames.Length; k++) { int m = k; Field("C." + AirBooks.HighNames[k], i => AirBooks.High[m][i] / per, Globe.CN); }
                Field("hours", i => AirBooks.Hour[i] / Math.Max(AirBooks.HourArea[i / AirBooks.Names.Length], 1e-9), AirBooks.Hour.Length);
                // The moment at the end, for looking at.
                Field("now.high", i => air.HighCover[i], Globe.N); Field("now.h", i => air.HighDampF[i], Globe.N); Field("now.low", i => air.Cover[i], Globe.N); Field("now.layered", i => air.Layer[i], Globe.N); Field("now.steady", i => air.Steady[i], Globe.N);
                Field("now.upE", i => air.CAlongE[i], Globe.CN); Field("now.upN", i => air.CAlongN[i], Globe.CN); Field("now.top", i => air.TopFull[i], Globe.N);
            }

            File.WriteAllLines(Path.Combine(into, "books.txt"), names);
            return "ok, " + steps + " steps of " + air.Dt.ToString("0", CultureInfo.InvariantCulture) + " s, " + looks + " looks, ms a step: carrying the high air " + (air.Ms[6] / Math.Max(air.Steps, 1)).ToString("0.000", CultureInfo.InvariantCulture) + " of " + (air.Ms.Sum() / Math.Max(air.Steps, 1)).ToString("0.00", CultureInfo.InvariantCulture) + ", lows " + air.LowCount + spent + " done " + watch.ElapsedMilliseconds + " ms";
        }
    }
}
