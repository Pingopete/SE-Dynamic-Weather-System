using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace WeatherSurfaces
{
    // How unequal the outcomes are at each value of one of the weather's controls (tools\marks-count.ps1). The thin marks beside a slider's
    // handle (SliderMarks.cs) stand where half of the outcomes lie and where nearly all of them do; what they say is counted here, over
    // days of the model, and held against the table the menu has. Nothing here runs in the game.
    internal static partial class ClimateCheck
    {
        /// <summary>What is counted, in the order of the lines it gives.</summary>
        private static readonly string[] Outcomes = { "lows at a time", "a low's size", "a low's strongest", "wind at a place", "fall where it falls", "water in the air", "degrees", "cloud over a place", "a place's high cloud" };

        /// <summary>
        /// The weather of one planet run for so many of its hours at each value of a control ("" for none, then one run), several of them side by
        /// side. One line for each value and each outcome, parted by tabs: control, value, outcome, how many, the mean, and the 2.5th, 25th, 50th, 75th
        /// and 97.5th in a hundred. Sizes are in middling lows' (AirRules.LowSize), strengths in theirs (AirRules.LowWind), wind in m/s, water in g/kg.
        /// </summary>
        public static string Marks(string asked, string control, string values, double hours, int seeds, int threads)
        {
            _asked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in asked.Split('\n'))
            {
                int at = line.IndexOf('=');
                if (at > 0)
                    _asked[line.Substring(0, at).Trim()] = line.Substring(at + 1).Trim();
            }

            FieldInfo field = control.Length > 0 ? typeof(WeatherState).GetField("Model" + control, BindingFlags.Public | BindingFlags.Static) : null;
            if (control.Length > 0 && field == null)
                throw new ArgumentException("no control is called " + control);
            float was = field != null ? (float)field.GetValue(null) : 1f;
            var runs = new List<KeyValuePair<float, ICountedWeather>>();
            var all = new List<float>();
            try
            {
                foreach (string one in values.Split(','))
                    for (int seed = 1; seed <= seeds; seed++)
                    {
                        float at = float.Parse(one, NumberStyles.Float, Plain);
                        field?.SetValue(null, at);
                        _asked["seed"] = seed.ToString(Plain);
                        ICountedWeather weather = WeatherMap.CountedNew(Planet(), false);
                        WeatherMap.ModelOf(weather).Threads = 1;
                        runs.Add(new KeyValuePair<float, ICountedWeather>(at, weather));
                        if (!all.Contains(at))
                            all.Add(at);
                    }
            }
            finally
            {
                field?.SetValue(null, was);
            }

            var found = new List<double>[runs.Count][];
            Parallel.For(0, runs.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(threads, 1) }, n => { found[n] = Outcome(runs[n].Value, hours); });

            var said = new StringBuilder();
            foreach (float at in all)
                for (int k = 0; k < Outcomes.Length; k++)
                {
                    var those = new List<double>();
                    for (int n = 0; n < runs.Count; n++)
                        if (runs[n].Key == at)
                            those.AddRange(found[n][k]);
                    double[] row = those.ToArray();
                    Array.Sort(row);
                    double Part(double share) => row.Length == 0 ? 0.0 : row[(int)Math.Min(share * row.Length, row.Length - 1)];
                    said.Append(control).Append('\t').Append(N(at, "0.##")).Append('\t').Append(Outcomes[k]).Append('\t').Append(row.Length).Append('\t').Append(N(row.Length > 0 ? row.Average() : 0.0, "0.####"));
                    foreach (double share in new[] { 0.025, 0.25, 0.5, 0.75, 0.975 })
                        said.Append('\t').Append(N(Part(share), "0.####"));
                    said.Append('\n');
                }

            return said.ToString();
        }

        private static List<double>[] Outcome(ICountedWeather weather, double hours)
        {
            AirModel air = WeatherMap.ModelOf(weather);
            var found = new List<double>[Outcomes.Length];
            for (int k = 0; k < found.Length; k++)
                found[k] = new List<double>();
            for (int n = weather.RunIn; n > 0; n--)
                weather.Step();

            // (A low is counted once, when it has gone: how wide it was, and how hard it blew at the hardest. One that never grew to anything is none that anybody saw.)
            air.Died = low =>
            {
                if (low.Best < 0.35f * low.Want)
                    return;
                found[1].Add(low.Size * Math.Max(air.By.LowsSize, 0.1f) / AirRules.LowSize);
                found[2].Add(low.Best * air.By.LowsStrength / AirRules.LowWind);
            };

            var chance = new Random(5);
            double next = weather.Clock, end = next + hours * 3600.0;
            while (weather.Clock < end)
            {
                weather.Step();
                if (weather.Clock < next)
                    continue;
                next += 1800.0;
                found[0].Add(air.LowCount);
                // (Places drawn evenly over the ball, others each time.)
                for (int n = 0; n < 300; n++)
                {
                    int x = chance.Next(Globe.W), y = (int)((0.5 - Math.Asin(2.0 * chance.NextDouble() - 1.0) / Math.PI) * Globe.H), at = x + Math.Min(Math.Max(y, 0), Globe.H - 1) * Globe.W;
                    found[3].Add(Math.Sqrt(air.GroundE[at] * air.GroundE[at] + air.GroundN[at] * air.GroundN[at]));
                    float falls = Math.Max(Math.Max(air.Steady[at], 0.35f * air.Drizzle[at]), AirModel.Sat(6f * air.Showers[at])) * air.By.Rain;
                    if (falls > 0.02f)
                        found[4].Add(falls);
                    found[5].Add(air.Damp[at]);
                    found[6].Add(air.Ts[at]);
                    found[7].Add(air.Cover[at]);
                }
            }

            return found;
        }
    }
}
