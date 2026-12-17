using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace WeatherSurfaces
{
    // Where on a planet it freezes, low country against high (tools\marks-count.ps1 -Cold). Nothing here runs in the game.
    internal static partial class ClimateCheck
    {
        /// <summary>
        /// After so many hours of a planet's weather: for each ninth part of the way from the sun's equator to its poles, and for the lowest, the middle
        /// and the highest third of all land, how much of the ground has frost on its own valley floor, and how warm that is on the mean. The warmth is what the ground's
        /// record goes by (Conditions.Frost, WeatherMap.TellNew).
        /// </summary>
        public static string Cold(string asked, double hours)
        {
            _asked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in asked.Split('\n'))
            {
                int at = line.IndexOf('=');
                if (at > 0)
                    _asked[line.Substring(0, at).Trim()] = line.Substring(at + 1).Trim();
            }

            CountedPlanet planet = Planet();
            ICountedWeather weather = WeatherMap.CountedNew(planet, false);
            AirModel air = WeatherMap.ModelOf(weather);
            air.Threads = 3;
            for (double end = weather.Clock + weather.RunIn * weather.StepSeconds + hours * 3600.0; weather.Clock < end;)
                weather.Step();
            var told = Conditions.Blank();
            weather.Tell(told);
            GroundSurvey survey = planet.Ground;
            float[] height = survey != null ? survey.Height : air.Land.Height, relief = survey != null ? survey.Relief : new float[Globe.N];
            float[] sorted = height.Where((h, at) => at % 7 == 0).OrderBy(h => h).ToArray();
            float low = sorted[sorted.Length / 3], high = sorted[sorted.Length * 2 / 3], degree = Conditions.FreezeHeight(1f, air.Depth);
            var said = new StringBuilder("heights over the low ground: the lowest third under " + N(low, "0") + " m, the highest over " + N(high, "0") + " m; " + N(degree, "0") + " m make a degree\n");
            for (int band = 0; band < 9; band++)
            {
                said.Append(N(band * 10.0) + " to " + N(band * 10.0 + 10.0) + " degrees from the equator:");
                for (int third = 0; third < 3; third++)
                {
                    double whole = 0.0, frost = 0.0, warm = 0.0;
                    for (int at = 0; at < Globe.N; at++)
                    {
                        double latitude = Math.Abs(Math.Asin(Math.Max(Math.Min(VRageMath.Vector3.Dot(Globe.Way(at % Globe.W, at / Globe.W), air.Sun.Axis), 1f), -1f))) * 180.0 / Math.PI;
                        if ((int)Math.Min(latitude / 10.0, 8.0) != band || (height[at] < low ? 0 : height[at] < high ? 1 : 2) != third)
                            continue;
                        double area = Globe.Cos[at / Globe.W], floor = (told.Frost[at] - Math.Max(height[at] - relief[at], 0f)) / degree;
                        whole += area;
                        frost += floor < -0.5 ? area : 0.0;
                        warm += floor * area;
                    }

                    said.Append(third == 0 ? "  low " : third == 1 ? "  middle " : "  high ").Append(whole <= 0.0 ? "-" : N(100.0 * frost / whole, "0") + "% in frost (" + N(warm / whole, "0") + ")");
                }

                said.Append('\n');
            }

            return said.ToString();
        }
    }
}
