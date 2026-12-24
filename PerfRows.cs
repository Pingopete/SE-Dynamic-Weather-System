using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// THE ONE WAY IN for whoever wants something of theirs in the test (OneTest.cs): one line in one of the two lists below, and nothing anywhere else.
    ///
    ///   Rows: numbers, up to six, recorded in the two parts of the test that record everything. The columns are named once, by commas; the numbers are given
    ///         in that order. Asked on the drawing thread as a frame begins, every frame or once a second; a line that throws is left out from then on.
    ///   Says: a text, asked once on the game thread when the test is over. All of it goes into the data file; the report shows it only if `Shown`.
    ///
    /// (Work that knows its numbers only in the middle of what it does can still hand them over there: if (PerfTrace.On) PerfTrace.Put("kind", "column,column", a, b).)
    /// </summary>
    internal static class PerfRows
    {
        internal sealed class Row
        {
            internal readonly string Kind, Columns;
            internal readonly bool EachSecond;
            internal readonly Action<double[]> Fill;
            internal bool Failed;

            internal Row(string kind, string columns, Action<double[]> fill, bool eachSecond = false)
            {
                Kind = kind;
                Columns = columns;
                Fill = fill;
                EachSecond = eachSecond;
            }
        }

        internal sealed class Text
        {
            internal readonly string About;
            internal readonly Func<string> Say;
            internal readonly bool Shown;

            internal Text(string about, bool shown, Func<string> say)
            {
                About = about;
                Shown = shown;
                Say = say;
            }
        }

        internal static readonly List<Row> Rows = new List<Row>
        {
            new Row("wind", "speed_m_s,here_m_s,steady_m_s,gust_strength,gust_here,angle_deg", v => { v[0] = WeatherState.WindSpeedNow; v[1] = WeatherState.WindSpeedLocal; v[2] = WeatherState.WindSpeedSteady;
                v[3] = Gusts.Strength; v[4] = Gusts.Here; v[5] = WeatherState.WindAngleNow; }),
            new Row("wind_way", "x,y,z,air_x,air_y,air_z", v => { Vector3 way = WeatherState.WindDirection, air = WeatherState.Air; v[0] = way.X; v[1] = way.Y; v[2] = way.Z; v[3] = air.X; v[4] = air.Y; v[5] = air.Z; }),
            new Row("outflow", "strength,x,y,z,rising,cover", v => { Sky.HereNew here = Sky.NewHere; if (here == null) return; v[0] = here.Outflow; v[1] = here.OutflowWay.X; v[2] = here.OutflowWay.Y; v[3] = here.OutflowWay.Z; v[4] = here.Rising; v[5] = here.Cover; }),
            new Row("rain", "as_drawn,strength,on_the_ground,drop_size,falls_m_s,indoors", v => { Sky.HereNew here = Sky.NewHere; v[0] = WeatherState.RainHere; v[1] = WeatherState.StrengthHere; v[4] = WeatherState.FallSpeedNow; v[5] = WeatherState.IndoorsHere ? 1 : 0;
                if (here == null) return; v[2] = here.GroundRain; v[3] = here.Drops; }),
            new Row("falls_here", "rain,snow,on_glass,on_visor,cloud", v => { v[0] = WeatherState.LocalRain; v[1] = WeatherState.LocalSnow; v[2] = ShelterFeed.DropsWanted; v[3] = ShelterFeed.VisorWanted; v[4] = Sky.CloudHere; }, true),
            // (How far the moment that is shown is behind the frame's own, and what goes over evenly from one answer to the next: AsShown.cs. Which way the wind blows, 0 to the north, 90 to the east.)
            new Row("weather_shown", "behind_ms,wind_ms,wind_way_deg,gust_strength,cold_air,rain_here", v => { v[0] = AsShown.BehindMs; v[1] = WeatherState.WindSpeedSteady;
                v[2] = Math.Atan2(Vector3.Dot(WeatherState.WindDirection, WeatherState.East), Vector3.Dot(WeatherState.WindDirection, WeatherState.North)) * 180.0 / Math.PI; v[3] = Gusts.Strength;
                v[4] = Sky.NewHere?.Outflow ?? 0f; v[5] = WeatherState.RainHere; }),
            new Row("clock", "speed", v => v[0] = WeatherState.SpeedNow, true),
        };

        internal static readonly List<Text> Says = new List<Text>
        {
            new Text("weather", true, WeatherWords.Line),
            new Text("planet", true, Planets.Line),
            new Text("faults", true, Faults.Status),
            new Text("test switches", true, () => string.Join("; ", Faults.TestSwitchesOn())),
            new Text("card", false, () => GpuMemory.Tell(GpuMemory.Last)),
            new Text("shelter", false, () => Scene.Status() + "\n" + ShelterFeed.RoomStatus + "\n" + RainStops.Status + "\n" + RainTops.Status + "\n" + EdgeDrips.Status + "\n" + Sky.FallsStatus),
            new Text("ground", false, ShelterFeed.GroundStatus),
            new Text("clouds", false, () => Sky.Status + "\n" + Sky.VolumeStatus + "\n" + Sky.SkyLightStatus()),
            new Text("bounce light", false, () => LightFew.Said),
            new Text("3D snow", false, SnowDeep.Tell),
        };

        private static readonly double[] Values = new double[6];

        /// <summary>Drawing thread, once a frame of the parts that record everything.</summary>
        internal static void Frame(long now, ref long second)
        {
            bool each = now - second >= Stopwatch.Frequency;
            if (each) second = now;
            foreach (Row row in Rows)
            {
                if (row.Failed || (row.EachSecond && !each)) continue;
                for (int n = 0; n < Values.Length; n++) Values[n] = double.NaN;
                try
                {
                    row.Fill(Values);
                    PerfTrace.Put(row.Kind, row.Columns, Values[0], Values[1], Values[2], Values[3], Values[4], Values[5]);
                }
                catch (Exception ex)
                {
                    row.Failed = true;
                    PerfTrace.Put("missing", row.Kind + ": " + ex.Message.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '));
                }
            }
        }
    }
}
