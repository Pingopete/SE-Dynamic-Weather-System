using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The check of the rain on windows, without the game and without a graphics card (tools\window-check.ps1).
    /// </summary>
    internal static class WindowCheck
    {
        private static List<string> _said;
        private static CultureInfo Plain => CultureInfo.InvariantCulture;

        private static void Say(string line) { _said.Add(line); }

        private static void Judge(bool good, string line) { _said.Add((good ? "  ok     " : "  FAULT  ") + line); }

        private static string N(double value, string form = "0.##") { return value.ToString(form, Plain); }

        public static string Run(string what)
        {
            _said = new List<string>();
            var thread = new Thread(() =>
            {
                try
                {
                    WeatherState.AirPressure = 1f;
                    if (what == "measure")
                        Measure();
                }
                catch (Exception ex)
                {
                    Judge(false, "the check itself stopped: " + ex);
                }
            }, 64 * 1024 * 1024) { Priority = ThreadPriority.BelowNormal };
            thread.Start();
            thread.Join();
            return string.Join("\n", _said);
        }

        // The owner's own drop settings.
        private static DropSim.Inputs Owner(float strength, Vector3 fall)
        {
            return new DropSim.Inputs
            {
                Grid = 5, Camera = new Vector3(10.3f, 5.1f, -2.7f), Up = Vector3.Up, Air = new Vector3(0f, 0f, 0f), Seconds = 1f / 60f,
                Level = strength, Amount = WeatherState.AutoDropAmount(strength), Size = 0.5816f, Slip = 1f / 1.1222f, Wander = 1f, Vary = 1f, Spread = 0.4583f,
                SmallGrip = 1.7247f, Jag = 1f, Fall = fall, Lee = 0.1856f, Even = true,
                Wanted = new[] { true, false, false, false, false, false, false, false, false },
            };
        }

        // Rain falling past a wall that faces X, at this many metres a second of wind straight onto it.
        private static Vector3 Onto(float wind) { return new Vector3(-wind, -8f, 0f); }

        private static void Measure()
        {
            foreach (float strength in new[] { 1f, 0.3f })
            foreach (float wind in new[] { 0f, 4f, 12f })
            {
                DropSim.Set set = DropSim.Main;
                set.Clear();
                var input = Owner(strength, Onto(wind));
                input.Air = new Vector3(0, 0, 0);
                float first = -1f;
                var line = new System.Text.StringBuilder();
                var watch = Stopwatch.StartNew();
                int steps = 60 * 240;
                for (int i = 1; i <= steps; i++)
                {
                    DropSim.Move(set, ref input);
                    DropSim.Plane p = set.Planes[0];
                    if (first < 0f && p.MovingCount > 0) first = i / 60f;
                    int s = i / 60;
                    if (i % 60 == 0 && (s == 10 || s == 20 || s == 40 || s == 80 || s == 160 || s == 240))
                        line.Append("\n      ").Append(s).Append(" s: ").Append(DropSim.Sizes(p));
                }

                Say("strength " + N(strength) + ", wind onto it " + N(wind) + " m/s: first drip after " + N(first, "0.0") + " s; " + N(watch.Elapsed.TotalMilliseconds / steps, "0.000") + " ms a step" + line);
            }
        }
    }
}
