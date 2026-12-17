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

        // Rain run through, and rain only added up, side by side: what is on the glass after so long.
        private static void Measure()
        {
            var ways = new List<KeyValuePair<string, DropSim.Inputs>>();
            foreach (float strength in new[] { 1f, 0.3f })
                foreach (float wind in new[] { 0f, 4f, 12f })
                    ways.Add(new KeyValuePair<string, DropSim.Inputs>("wall, strength " + N(strength) + ", wind onto it " + N(wind) + " m/s", Owner(strength, Onto(wind))));
            foreach (float tilt in new[] { 0f, 10f, 30f, 60f })
            {
                DropSim.Inputs flat = Owner(1f, new Vector3(0f, -8f, 0f));
                float t = tilt * (float)Math.PI / 180f;
                flat.Up = new Vector3((float)Math.Sin(t), (float)Math.Cos(t), 0f);
                flat.Wanted = new[] { false, true, false, false, false, false, false, false, false };
                ways.Add(new KeyValuePair<string, DropSim.Inputs>("glass lying at " + N(tilt) + " degrees, strength 1", flat));
            }

            DropSim.Set set = DropSim.Main;
            foreach (KeyValuePair<string, DropSim.Inputs> way in ways)
            {
                DropSim.Inputs input = way.Value;
                int map = input.Wanted[0] ? 0 : 1;
                var real = new List<string>();
                int[] at = { 5, 10, 20, 40, 80, 160 };
                set.Clear();
                input.Soaked = 0f;
                float first = -1f;
                var watch = Stopwatch.StartNew();
                for (int i = 1; i <= 60 * at[at.Length - 1]; i++)
                {
                    DropSim.Move(set, ref input);
                    if (first < 0f && set.Planes[map].MovingCount > 0) first = i / 60f;
                    if (Array.IndexOf(at, i / 60) >= 0 && i % 60 == 0)
                        real.Add(DropSim.Sizes(set.Planes[map]));
                }

                Say(way.Key + ": first drip after " + N(first, "0.0") + " s, " + N(watch.Elapsed.TotalMilliseconds / (60 * at[at.Length - 1]), "0.000") + " ms a step");
                for (int n = 0; n < at.Length; n++)
                {
                    set.Clear();
                    input.Soaked = at[n] * Math.Min(input.Level * 6f, 1f) * input.Amount;
                    watch.Restart();
                    DropSim.Move(set, ref input);
                    Say("      " + at[n].ToString().PadLeft(3) + " s  run through: " + real[n]);
                    Say("             added up: " + DropSim.Sizes(set.Planes[map]) + "  (" + N(watch.Elapsed.TotalMilliseconds, "0.0") + " ms)");
                }
            }
        }
    }
}
