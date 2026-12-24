using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The check of the rain on windows, without the game and without a graphics card (tools\window-check.ps1): each way rain went missing from glass, or
    /// was long in coming, is tried here on the drops as they are worked out in the game. What the drawing does with them (a pane that looks away
    /// from the rain shows fewer) is in the pictures of tools\overlay-check.ps1.
    /// </summary>
    internal static partial class WindowCheck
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
                    {
                        Measure();
                        return;
                    }

                    if (what == "shadow")
                    {
                        Shadows();
                        return;
                    }

                    if (what != null && what.StartsWith("list:"))
                    {
                        Lists(what.Substring(5));
                        return;
                    }

                    if (what != null && what.StartsWith("gusts"))
                    {
                        GustBursts(what.Length > 6 ? what.Substring(6) : null);
                        return;
                    }

                    if (what == "same")
                    {
                        Say(Drops(null));
                        return;
                    }

                    if (what == "near")
                    {
                        Near();
                        return;
                    }

                    if (what == "sizes")
                    {
                        Sizes();
                        return;
                    }

                    if (what == "blocks")
                    {
                        Blocks(true);
                        return;
                    }

                    Drips();
                    Soaked();
                    Slanted();
                    Panes();
                    Near();
                    Moves();
                    Adds();
                    Shadows();
                    SeenThrough();
                    GlassTurns();
                    Blocks(false);
                    Sizes();
                    GustBursts(null);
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

        private static readonly bool[] WallOnly = { true, false, false, false, false, false, false, false, false };

        private static void Rain(ref DropSim.Inputs input, float seconds)
        {
            for (int i = 0; i < (int)(seconds * 60f + 0.5f); i++)
                DropSim.Move(DropSim.Main, ref input);
        }

        private static DropSim.Plane Wall => DropSim.Main.Planes[0];

        // ---- how long until the first drip ---------------------------------------------------------------------------

        private static void Drips()
        {
            Say("How long a dry pane stands in the rain before a drop runs down it:");
            foreach (float strength in new[] { 1f, 0.3f, 0.1f })
            foreach (float wind in new[] { 0f, 4f, 12f })
            {
                DropSim.Main.Clear();
                DropSim.Inputs input = Owner(strength, Onto(wind));
                float at = 0f;
                int ran = 0, before = 0;
                for (int i = 1; i <= 60 * 15; i++)
                {
                    DropSim.Move(DropSim.Main, ref input);
                    if (Wall.MovingCount > before)
                        ran += Wall.MovingCount - before;
                    before = Wall.MovingCount;
                    if (ran >= 3 && at == 0f)
                        at = i / 60f;       // (the square is four metres by four: three on it is one on a window of two and a half by two and a half)
                }

                // (In the lightest drizzle what lands dries before it has grown: a drip now and then is all there is.)
                Judge(at > 0f && at < (strength < 0.2f ? 15f : 8f), "rain of strength " + N(strength) + ", wind onto the pane " + N(wind) + " m/s: the third drip on the square after " + N(at, "0.0") + " s");
            }
        }

        // ---- glass one comes up to --------------------------------------------------------------------------------------

        private static void Count(DropSim.Plane plane, out float sitting, out float water)
        {
            double sum = 0;
            for (int i = 0; i < plane.Used; i++)
                sum += plane.Sitting[i].R * (double)plane.Sitting[i].R * plane.Sitting[i].R;
            sitting = plane.Count;
            water = (float)(sum * 1e9);
        }

        private static void Soaked()
        {
            Say("A pane come up to after so long in the rain, against one the rain was run through on:");
            foreach (float[] way in new[] { new[] { 1f, 0f, 30f }, new[] { 1f, 0f, 120f }, new[] { 1f, 12f, 60f }, new[] { 0.3f, 4f, 20f }, new[] { 0.3f, 4f, 100f } })
            {
                DropSim.Inputs input = Owner(way[0], Onto(way[1]));
                DropSim.Main.Clear();
                Rain(ref input, way[2]);
                Count(Wall, out float sits, out float water);
                int runs = Wall.MovingCount;

                DropSim.Main.Clear();
                float amount = 0f;
                for (int i = 0; i < (int)(way[2] * 60f); i++)
                    amount = DropSim.Soaking(amount, 1f / 60f, input.Level, input.Amount);
                input.Soaked = amount;
                DropSim.Move(DropSim.Main, ref input);
                Count(Wall, out float sits2, out float water2);
                int runs2 = Wall.MovingCount;
                bool good = sits2 > sits * 0.7f && sits2 < sits * 1.45f && water2 > water * 0.6f && water2 < water * 1.6f && (runs < 100 || runs2 > runs * 0.3f && runs2 < runs * 1.6f);
                Judge(good, "strength " + N(way[0]) + ", wind " + N(way[1]) + " m/s, " + N(way[2]) + " s: at the first step " + N(sits2) + " drops sit (run through: " + N(sits) + "), " + N(runs2) + " run (" + N(runs) + "), water " + N(water2 / water, "0.00") + " of it");

                // And it goes on from there without filling up or falling away.
                Rain(ref input, 5f);
                Count(Wall, out float later, out _);
                if (way[2] >= 60f)
                    Judge(later > sits * 0.7f && later < sits * 1.45f, "      five seconds later: " + N(later));
            }
        }

        // Glass that slants, as most windscreens and roofs do: the drops let go later on it and run more slowly.
        private static void Slanted()
        {
            foreach (float tilt in new[] { 60f, 45f, 30f, 10f })
            {
                DropSim.Inputs input = Owner(1f, new Vector3(0f, -8f, 0f));
                float t = tilt * (float)Math.PI / 180f;
                input.Up = new Vector3((float)Math.Sin(t), (float)Math.Cos(t), 0f);
                input.Wanted = new[] { false, true, false, false, false, false, false, false, false };
                DropSim.Plane roof = DropSim.Main.Planes[1];
                DropSim.Main.Clear();
                Rain(ref input, 60f);
                Count(roof, out float sits, out float water);
                DropSim.Main.Clear();
                input.Soaked = 60f * input.Amount;
                DropSim.Move(DropSim.Main, ref input);
                Count(roof, out float sits2, out float water2);
                Judge(sits2 > sits * 0.7f && sits2 < sits * 1.45f && water2 > water * 0.6f && water2 < water * 1.6f, "glass lying at " + N(tilt) + " degrees, a minute of the heaviest: " + N(sits2) + " drops sit (run through: " + N(sits) + "), water " + N(water2 / water, "0.00") + " of it");
                DropSim.Main.Clear();
            }
        }

        // ---- panes that share a place, and panes built the other way round ----------------------------------------------------

        // Half of the square holds panes whose model gives the face towards the rain first, the other half the one away from it.
        private static Scene.SurfaceMap[] BothWays()
        {
            const int n = 128;
            float cell = DropSim.Period / n;
            var normals = new Vector3[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                    normals[x + y * n] = y < n / 2 ? Vector3.Right : Vector3.Left;
            return new[] { new Scene.SurfaceMap { Grid = 5, N = n, Cell = cell, Normals = new[] { normals, null, null } }, null, null };
        }

        private static void Panes()
        {
            Say("Panes side by side whose models give one face first and the other, in rain driven onto them:");
            foreach (bool even in new[] { true, false })
            {
                DropSim.Main.Clear();
                DropSim.Inputs input = Owner(1f, Onto(8f));
                input.Surfaces = BothWays();
                input.Even = even;
                Rain(ref input, 8f);
                int one = 0, other = 0;
                float half = DropSim.Period * 0.5f;
                for (int i = 0; i < Wall.Used; i++)
                {
                    if (Wall.Sitting[i].R <= 0f)
                        continue;
                    float y = Wall.Sitting[i].Y / DropSim.Period;
                    if (y - Math.Floor(y) < 0.5) one++; else other++;
                }

                float ratio = Math.Min(one, other) / (float)Math.Max(Math.Max(one, other), 1);
                // (The square in use is not quite the whole of what repeats, so the halves are not quite alike.)
                if (even)
                    Judge(ratio > 0.7f, "as it is now: " + one + " drops on the one kind, " + other + " on the other");
                else
                    Judge(ratio < 0.3f, "by the rule as it was, this check finds the fault: " + one + " and " + other);
            }
        }

        // ---- which maps are worked out ------------------------------------------------------------------------------------

        private static Scene.GlassItem Pane(Vector3 at, Vector3 facing, float radius = 1.8f)
        {
            return new Scene.GlassItem { Centre = at, Radius = radius, Faces = new[] { Vector3.Normalize(facing) } };
        }

        private static string Maps(bool[] want)
        {
            string said = "";
            for (int i = 0; i < want.Length; i++)
                if (want[i])
                    said += (said.Length > 0 ? ", " : "") + "XYZ"[i % 3] + (i / 3 + 1);
            return said.Length > 0 ? said : "none";
        }

        private static string Ask(Scene.GlassItem[] items, Vector3 eye, bool[] had, Matrix? toSim = null)
        {
            var want = new bool[9];
            Matrix m = toSim ?? Matrix.Identity;
            Scene.GlassIn(items, toSim == null, ref m, eye, had, want);
            return Maps(want);
        }

        private static void Near()
        {
            Say("Which maps are worked out for the glass near by (X, Y, Z: the axis; 1 the near one to 3 the far one):");
            var none = new bool[9];
            float blend = WeatherState.RainDropBlend;
            WeatherState.RainDropBlend = 0.1f;      // (with a short way over from one set to the next, as it was before that could be set)
            Judge(Ask(new Scene.GlassItem[0], Vector3.Zero, none) == "none", "no glass: none");
            Judge(Ask(new[] { Pane(new Vector3(40f, 0f, 0f), Vector3.Right) }, Vector3.Zero, none) == "none", "a window forty metres off: none");
            Judge(Ask(new[] { Pane(new Vector3(16f, 16f, 0f), Vector3.Right, 0.5f) }, Vector3.Zero, none) == "none", "a diagonal pane outside the rain and warm-up sphere: none");
            Judge(Ask(new[] { Pane(new Vector3(16f, 16f, 0f), Vector3.Right, 8f) }, Vector3.Zero, none) == "X3", "a large diagonal pane reaching into view retains the outer map");
            Judge(Ask(new[] { Pane(new Vector3(1.7f, 1.7f, 1.7f), Vector3.Left, 0.1f) }, Vector3.Zero, none) == "X1, X2", "inner map corners still read both levels");
            Say("      a window twelve metres off: " + Ask(new[] { Pane(new Vector3(12f, 0f, 0f), Vector3.Right) }, Vector3.Zero, none));
            Judge(Ask(new[] { Pane(new Vector3(12f, 0f, 0f), Vector3.Right) }, Vector3.Zero, none) == "X3", "that is the far one alone, along the way it faces");
            Judge(Ask(new[] { Pane(new Vector3(0.5f, 0f, 0f), Vector3.Left, 0.6f) }, Vector3.Zero, none) == "X1", "the pane of a cockpit before one's face: the near one alone");
            string slant = Ask(new[] { Pane(new Vector3(0.5f, 0f, 0f), new Vector3(1f, 1f, 0f), 0.6f) }, Vector3.Zero, none);
            Judge(slant == "X1, Y1", "one that slants half way between two axes: " + slant);
            string other = Ask(new[] { Pane(new Vector3(0f, 0f, 0f), Vector3.Right, 0.6f) }, Vector3.Zero, none, Matrix.CreateRotationY((float)Math.PI / 2f) * Matrix.CreateTranslation(0f, 0f, 0.5f));
            Judge(other == "Z1", "a pane on another grid that stands turned by a quarter: " + other + ", in the axes of the grid the maps belong to");

            // With a long way over the next set is read, and so worked out, for glass that much nearer.
            WeatherState.RainDropBlend = 0.6f;
            string close = Ask(new[] { Pane(new Vector3(0.5f, 0f, 0f), Vector3.Left, 0.1f) }, Vector3.Zero, none), nears = Ask(new[] { Pane(new Vector3(1.2f, 0f, 0f), Vector3.Left, 0.1f) }, Vector3.Zero, none);
            Judge(close == "X1" && nears == "X1, X2", "with drops that change size over most of the way: a small pane at half a metre " + close + ", at 1.2 m " + nears);
            WeatherState.RainDropBlend = blend;

            // At the edge of reach it is not taken up and left off by turns.
            var items = new[] { Pane(new Vector3(0f, 0f, 0f), Vector3.Right, 0f) };
            var had = new bool[9];
            int changes = 0;
            for (int i = 0; i < 200; i++)
            {
                var want = new bool[9];
                Matrix m = Matrix.Identity;
                Scene.GlassIn(items, true, ref m, new Vector3(15f * 1.15f + 0.3f * (float)Math.Sin(i), 0f, 0f), had, want);
                if (Maps(want) != Maps(had)) changes++;
                had = want;
            }

            Judge(changes <= 2, "swaying to and fro at the edge of reach, it changes " + changes + " times in two hundred steps");

            // What is not wanted is not worked out.
            DropSim.Main.Clear();
            DropSim.Inputs input = Owner(1f, Onto(4f));
            input.Wanted = new bool[9];
            input.Soaked = 5000f;
            var watch = Stopwatch.StartNew();
            Rain(ref input, 10f);
            double spent = watch.Elapsed.TotalMilliseconds / 600;
            Judge(DropSim.DropCount == 0 && spent < 0.02, "in the rain with no glass near: " + DropSim.DropCount + " drops, " + N(spent * 1000) + " millionths of a second a step");
            input.Wanted = WallOnly;
            DropSim.Move(DropSim.Main, ref input);
            Judge(Wall.Count > 5000, "and the moment a window comes into reach: " + Wall.Count + " drops");
        }

        private static void GlassTurns()
        {
            Matrix lens = Matrix.Identity;
            lens.M44 = 0f;
            lens.M34 = -1f;
            lens.M22 = 2f;
            var view = new Scene.GlassView(Matrix.Identity, lens, MatrixD.Identity);
            Judge(view.Sees(new Vector3(0, 0, -8), 1) && !view.Sees(new Vector3(0, 0, 8), 1), "glass in front stays live and glass behind pauses");
            Judge(!view.Sees(new Vector3(0, 9, -8), 0.2f) && !view.Sees(new Vector3(14, 0, -8), 0.2f), "separate vertical and horizontal field of view");
            Judge(view.Sees(new Vector3(11, 0, -8), 2) && view.Sees(Vector3.Zero, 1), "edge of a large window and the canopy around the eye stay live");
            var rotated = new Scene.GlassView(Matrix.Identity, lens, MatrixD.CreateRotationY(Math.PI));
            Judge(rotated.Sees(new Vector3(0, 0, 8), 1) && !rotated.Sees(new Vector3(0, 0, -8), 1), "the render view turns into the grid's frame");
            var frame = new Scene.Frame { Count = 1 };
            frame.Entries[0].Id = 123;
            var rear = Pane(new Vector3(0, 0, 8), Vector3.Left, 0.2f);
            var front = Pane(new Vector3(0, 0, -8), Vector3.Right, 0.2f);
            var list = new Scene.GlassList { Grid = 123, Items = new[] { rear } };
            frame.Glass = new[] { list };
            var wanted = new bool[9];
            bool any = Scene.GlassNear(frame, 0, Vector3.Zero, wanted, view, out int hidden);
            Judge(any && hidden == (1 << 6) && wanted[6], "rear window stays in range without stepping");
            Scene.GlassNear(frame, 0, Vector3.Zero, wanted, default, out hidden);
            Judge(hidden == 0, "missing camera keeps all in-range glass active");
            list.Items = new[] { rear, front };
            Scene.GlassNear(frame, 0, Vector3.Zero, wanted, view, out hidden);
            Judge(hidden == 0 && wanted[6], "a visible pane overrides a hidden pane on the same water map");
            list.Items = new[] { Pane(new Vector3(0, 0, -16), Vector3.Right, 0.2f) };
            Scene.GlassNear(frame, 0, Vector3.Zero, wanted, view, out hidden);
            Judge(hidden == (1 << 6), "no simulation beyond the outer fade despite range hysteresis");
            list.Unknown = true;
            Scene.GlassNear(frame, 0, Vector3.Zero, wanted, view, out hidden);
            Judge(hidden == 0 && Array.TrueForAll(wanted, x => x), "unknown models keep all maps active");

            DropSim.Main.Clear();
            DropSim.Inputs input = Owner(1f, Onto(4f));
            input.Soaked = 4000f;
            Rain(ref input, 1f);
            int count = Wall.Count, running = Wall.MovingCount, cursor = Wall.Cursor;
            DropSim.Main.Wipe[0] = false; // Render normally consumes this after seeding.
            input.Hidden = 1;
            Rain(ref input, 2f);
            Judge(!DropSim.Main.Stepped[0] && !DropSim.Main.Wipe[0] && count > 0 && Wall.Count == count &&
                Wall.MovingCount == running && Wall.Cursor == cursor, "turning away retains the drops and texture without advancing");
            input.Hidden = 0;
            DropSim.Move(DropSim.Main, ref input);
            Judge(DropSim.Main.Stepped[0] && !DropSim.Main.Wipe[0] && Wall.Cursor != cursor, "turning back resumes without re-seeding");
            input.Hidden = 1;
            Rain(ref input, PaneShadow.Dries + 0.1f);
            input.Hidden = 0;
            DropSim.Move(DropSim.Main, ref input);
            Judge(DropSim.Main.Wipe[0] && Wall.Count > 0, "stale details rebuild from the current water supply");
            input.Wanted = new bool[9];
            input.Hidden = 1;
            DropSim.Move(DropSim.Main, ref input);
            Judge(!Wall.Placed && Wall.Count == 0 && Wall.MovingCount == 0, "leaving range retires detailed drops even when facing away");
        }

        // ---- moving about -------------------------------------------------------------------------------------------------------

        private static void Moves()
        {
            Say("The camera moved, in rain that has gone on for a while (drops on the near wall map; standing still it has some 13 to 16 thousand):");
            DropSim.Inputs input = Owner(1f, Onto(4f));
            input.Soaked = 4000f;
            DropSim.Main.Clear();
            Rain(ref input, 3f);
            int still = Wall.Count;
            Judge(still > 9000 && still < 22000, "standing still: " + still);

            input.Camera += new Vector3(0f, 12f, 30f);
            DropSim.Move(DropSim.Main, ref input);
            Judge(Wall.Count > still * 0.6f, "the step after it jumps thirty metres (into a seat, to another camera): " + Wall.Count);

            for (int i = 0; i < 240; i++)
            {
                input.Camera += new Vector3(0f, 0f, 1.5f / 60f);
                DropSim.Move(DropSim.Main, ref input);
            }

            Judge(Wall.Count > still * 0.6f && Wall.Count < still * 1.45f, "walking along the windows for four seconds: " + Wall.Count);

            int least = int.MaxValue;
            for (int i = 0; i < 240; i++)
            {
                input.Camera += new Vector3(0f, 0f, 80f / 60f);
                DropSim.Move(DropSim.Main, ref input);
                least = Math.Min(least, Wall.Count);
            }

            DropSim.Move(DropSim.Main, ref input);
            DropSim.Move(DropSim.Main, ref input);
            Judge(Wall.Count > still * 0.6f, "flying past at eighty metres a second and stopping: at the least " + least + " on the way, " + Wall.Count + " two steps after stopping");

            // A frame drawn between two updates of the game finds the camera where it was. That is not rest: the map, short of drops as it is at that speed,
            // is filled as it goes, as a map begun anew is filled, and is not begun anew. (One such frame used to begin it anew.) Once it has gone further
            // than it is wide it holds nothing else, and there is nothing to begin anew when the camera stops.
            DropSim.Main.Wipe[0] = false;       // (Render takes this back after a map has begun)
            least = int.MaxValue;
            for (int i = 0; i < 120; i++)
            {
                if (i % 6 != 5)
                    input.Camera += new Vector3(0f, 0f, 80f / 60f);
                DropSim.Move(DropSim.Main, ref input);
                least = Math.Min(least, Wall.Count);
            }

            Judge(Wall.Thin && !DropSim.Main.Wipe[0] && least > still * 0.6f, "the same with every sixth frame drawn before the game has moved the camera on: "
                + (DropSim.Main.Wipe[0] ? "the map was begun anew on the way" : "the map is not begun anew on the way") + ", and holds at the least " + least);
            for (int i = 0; i < 15; i++)
                DropSim.Move(DropSim.Main, ref input);
            Judge(!DropSim.Main.Wipe[0] && !Wall.Thin && Wall.Count > still * 0.6f, "and stopped: " + (DropSim.Main.Wipe[0] ? "begun anew" : "not begun anew, as all of it was filled on the way")
                + ", with " + Wall.Count + " a quarter of a second on");

            // One hop too far to fill at a step, and no further than the map is wide: part of it is as it was, and it is begun anew, but only once the
            // camera has stood for a fifth of a second.
            DropSim.Main.Wipe[0] = false;
            input.Camera += new Vector3(0f, 0f, 1.5f);
            DropSim.Move(DropSim.Main, ref input);
            bool marked = Wall.Thin;
            for (int i = 0; i < 6; i++)
                DropSim.Move(DropSim.Main, ref input);
            bool early = DropSim.Main.Wipe[0];
            for (int i = 0; i < 9; i++)
                DropSim.Move(DropSim.Main, ref input);
            Judge(marked && !early && DropSim.Main.Wipe[0] && !Wall.Thin && Wall.Count > still * 0.6f, "one hop of a metre and a half and a stop: " + (marked ? "short of drops, " : "not found short, ")
                + (early ? "begun anew within a tenth of a second" : "not begun anew within a tenth of a second") + (DropSim.Main.Wipe[0] ? ", begun anew" : ", not begun anew") + " after a quarter, with " + Wall.Count);
            DropSim.Main.Wipe[0] = false;

            input.Grid = 77;
            input.Up = Vector3.Backward;
            input.Fall = new Vector3(-4f, 0f, -8f);
            DropSim.Move(DropSim.Main, ref input);
            Judge(Wall.Count > still * 0.5f, "over to another grid, which stands another way: " + Wall.Count);

            // Nine maps wanted at once: they are begun one a step, the near ones first, and all are there within an eighth of a second.
            DropSim.Main.Clear();
            input.Wanted = null;
            input.Soaked = 4000f;
            double longest = 0;
            int steps = 0;
            var watch = new Stopwatch();
            for (; steps < 12; steps++)
            {
                watch.Restart();
                DropSim.Move(DropSim.Main, ref input);
                longest = Math.Max(longest, watch.Elapsed.TotalMilliseconds);
                bool whole = true;
                foreach (DropSim.Plane plane in DropSim.Main.Planes)
                    whole &= plane.Count > 1000;
                if (whole)
                    break;
            }

            Judge(steps < 10 && longest < 25, "all nine maps begun at once are full after " + (steps + 1) + " steps; the longest step took " + N(longest) + " ms");

            // The rain over, they dry.
            input.Level = 0f;
            input.Wanted = WallOnly;
            Rain(ref input, 30f);
            Judge(DropSim.DropCount < 50, "thirty seconds after the rain: " + DropSim.DropCount + " drops");
            DropSim.Main.Clear();
        }

        // ---- the rain added up ---------------------------------------------------------------------------------------------------

        private static void Adds()
        {
            Say("The rain added up while no glass is near:");
            float sum = 0f;
            for (int i = 0; i < 60 * 60; i++)
                sum = DropSim.Soaking(sum, 1f / 60f, 1f, 15f);
            Judge(Math.Abs(sum - 900f) < 30f, "a minute of the heaviest: " + N(sum));
            float dry = sum;
            int gone = 0;
            while (dry > 1f && gone < 3600)
            {
                dry = DropSim.Soaking(dry, 1f / 60f, 0f, 0f);
                gone++;
            }

            Judge(gone / 60f > 4f && gone / 60f < 40f, "the rain over, glass is taken to be dry after " + N(gone / 60f, "0") + " s");

            // Loading a world, or coming from far off, into rain.
            float soaked = 0f, ask = 10f;
            Vector3D place = Vector3D.Zero, camera = Vector3D.Zero;
            bool anew = ShelterFeed.SoakHere(ref soaked, ref ask, ref place, camera, 0.016f, 0.5f, 0.6f);
            Judge(anew && soaked > 5000f, "a world entered in the middle of a storm, the ground wet: " + N(soaked));
            soaked = 0f; ask = 0f;
            ShelterFeed.SoakHere(ref soaked, ref ask, ref place, camera, 0.016f, 0.5f, 0.6f);
            Judge(soaked == 0f, "rain that begins where one has stood a while, the ground still wet from before: " + N(soaked));
            camera = new Vector3D(5000, 0, 0);
            ShelterFeed.SoakHere(ref soaked, ref ask, ref place, camera, 0.016f, 0f, 0.6f);
            Judge(soaked == 0f, "flown five kilometres to a wet place where it does not rain now: " + N(soaked));
            ShelterFeed.SoakHere(ref soaked, ref ask, ref place, camera, 0.016f, 0.5f, 0.2f);
            Judge(soaked > 2000f, "and where it does: " + N(soaked));
        }

        // ---- which glass one sees through ------------------------------------------------------------------------------------------

        private static void Quad(List<Scene.ModelTriangle> into, Vector3 middle, Vector3 u, Vector3 v, bool glass)
        {
            Vector3 a = middle - u - v, b = middle + u - v, c = middle + u + v, d = middle - u + v;
            into.Add(Scene.TriangleOf(a, b, c, glass));
            into.Add(Scene.TriangleOf(a, c, d, glass));
        }

        private static void SeenThrough()
        {
            var glass = new List<Scene.ModelTriangle>();
            var solid = new List<Scene.ModelTriangle>();
            Vector3 up = Vector3.Up * 0.5f, along = Vector3.Forward * 0.5f;
            Quad(glass, Vector3.Zero, up, along, true);
            Quad(glass, Vector3.Right * 0.02f, along, up, true);
            float bare = Scene.ClearGlass(glass, solid);
            Quad(solid, Vector3.Right * 0.5f + Vector3.Up * 0.75f, up * 0.5f, along, false);
            float framed = Scene.ClearGlass(glass, solid);
            Quad(solid, Vector3.Right * 0.5f, up, along, false);
            float backed = Scene.ClearGlass(glass, solid);
            Judge(Math.Abs(bare - 1f) < 0.05f && framed > 0.9f && backed < 0.02f, "a pane of a square metre lets one see through " + N(bare) + " m2 of it, with a frame " + N(framed) + ", with a wall behind it " + N(backed));
        }

        // ---- the game's own blocks ----------------------------------------------------------------------------------------------------

        private const string GameAt = @"H:\SteamLibrary\steamapps\common\SpaceEngineers\";

        // The models of every block of the game that has glass in it, read as the game reads them.
        private static void Blocks(bool list)
        {
            string content = GameAt + "Content";
            if (!System.IO.Directory.Exists(content))
            {
                Say("The game's own blocks: not looked at (no game found at " + GameAt + ").");
                return;
            }

            Type log = typeof(VRage.Utils.MyLog);
            System.Reflection.PropertyInfo standard = log.GetProperty("Default");
            if (standard.GetValue(null) == null)
            {
                object one = Activator.CreateInstance(log, new object[] { false });
                if (standard.CanWrite) standard.SetValue(null, one);
                else log.GetField("<Default>k__BackingField", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).SetValue(null, one);
            }

            VRage.FileSystem.MyFileSystem.Init(content, System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ws-window-check"), "Mods", null, null);

            double longest = 0;
            string at = "";
            double outerLongest = 0;
            int outerMost = 0, outerNone = 0;
            int withGlass = 0, byName = 0, byLook = 0, unread = 0;
            var found = new Dictionary<string, bool>();
            foreach (string file in System.IO.Directory.GetFiles(System.IO.Path.Combine(content, "Data", "CubeBlocks"), "CubeBlocks_*.sbc"))
            {
                var blocks = new System.Xml.XmlDocument();
                blocks.Load(file);
                foreach (System.Xml.XmlNode block in blocks.SelectNodes("//Definition"))
                {
                    string model = block.SelectSingleNode("Model")?.InnerText.Trim(), name = block.SelectSingleNode("Id/SubtypeId")?.InnerText.Trim() ?? "", size = block.SelectSingleNode("CubeSize")?.InnerText.Trim();
                    if (string.IsNullOrEmpty(model))
                        continue;

                    var glass = new List<Scene.ModelTriangle>();
                    var solid = new List<Scene.ModelTriangle>();
                    try { Take(model, Matrix.Identity, glass, solid, 0); }
                    catch { unread++; continue; }
                    if (glass.Count == 0)
                        continue;

                    withGlass++;
                    bool named = Scene.NamedPane(name);
                    float metres = size == "Small" ? 0.5f : 2.5f;
                    float enough = Scene.PaneShare * metres * metres;
                    var watch = Stopwatch.StartNew();
                    bool seen = named || Scene.ClearGlass(glass, solid, enough) > enough;
                    if (watch.Elapsed.TotalMilliseconds > longest)
                    {
                        longest = watch.Elapsed.TotalMilliseconds;
                        at = name;
                    }

                    if (named) byName++;
                    else if (seen) byLook++;
                    found[name] = seen;

                    // Where rain can land on it (Splashes.Panes.cs): against its two broad sides, each square metre of the pane once and not once for each face of it.
                    var clock = Stopwatch.StartNew();
                    Scene.GlassFace[] outer = Scene.OuterOf(glass);
                    outerLongest = Math.Max(outerLongest, clock.Elapsed.TotalMilliseconds);
                    outerMost = Math.Max(outerMost, glass.Count);
                    if (outer == null) { outerNone++; continue; }
                    Vector3 broad = Vector3.Zero;
                    float largest = 0f, whole = 0f, one1 = 0f, other1 = 0f;
                    foreach (Scene.GlassFace face in outer) if (face.Area > largest) { largest = face.Area; broad = face.Normal; }
                    foreach (Scene.ModelTriangle t in glass) whole += Math.Abs(Vector3.Dot(Vector3.Cross(t.B - t.A, t.C - t.A), broad)) * 0.5f;
                    foreach (Scene.GlassFace face in outer)
                    {
                        float along = Vector3.Dot(face.Normal, broad);
                        if (along > 0f ? face.Along : face.Against) one1 += face.Area * Math.Abs(along);
                        if (along > 0f ? face.Against : face.Along) other1 += face.Area * Math.Abs(along);
                    }

                    if (list)
                        Say("      rain lands on " + N(one1) + " m2 of it from one side and " + N(other1) + " from the other, of " + N(whole) + " m2 of faces in " + glass.Count + " triangles");
                    if (name == "Window1x1Flat" || name == "LargeWindowSquare" || name == "Window1x2Flat")
                        Judge(one1 > 0.35f * whole && one1 < 0.65f * whole && other1 > 0.35f * whole && other1 < 0.65f * whole, "rain lands once on each square metre of " + name + ": " + N(one1) + " m2 from one side, " + N(other1) + " from the other, of " + N(whole) + " m2 of faces");
                    if (list)
                        Say((named ? "name  " : seen ? "look  " : "no    ") + size + " " + name + ": " + N(Scene.ClearGlass(glass, solid), "0.000") + " m2 seen through");
                }
            }

            Say("The game's own blocks: " + withGlass + " with glass; " + byName + " are known as panes by name, " + byLook + " more because one sees through them, " + (withGlass - byName - byLook) + " are not panes; " + unread + " not read. The longest to tell: " + N(longest) + " ms, once (" + at + ").");
            Judge(outerNone == 0 && outerLongest < 30.0, "which faces of a block's glass are outermost: found once for each kind, " + N(outerLongest) + " ms at the longest; the most triangles of glass in one " + outerMost + "; too many to look at in " + outerNone);
            foreach (string one in new[] { "LargeBlockNarrowViewport1", "BulletproofGlassHalf" })
                if (found.ContainsKey(one))
                    Judge(found[one], one + " is a pane");
            Judge(byLook > 20, "blocks with a pane that no name gives away are found: " + byLook);
        }

        private static void Take(string asset, Matrix at, List<Scene.ModelTriangle> glass, List<Scene.ModelTriangle> solid, int deep)
        {
            var model = new VRage.Game.Models.MyModel(asset);
            model.LoadData();
            int count = model.GetTrianglesCount();
            for (int t = 0; t < count; t++)
            {
                bool clear = model.GetDrawTechnique(t) == VRageRender.Import.MyMeshDrawTechnique.GLASS;
                VRage.Game.Models.MyTriangleVertexIndices corners = model.GetTriangle(t);
                (clear ? glass : solid).Add(Scene.TriangleOf(Vector3.Transform(model.GetVertex(corners.I0), at), Vector3.Transform(model.GetVertex(corners.I1), at), Vector3.Transform(model.GetVertex(corners.I2), at), clear));
            }

            if (deep >= 2 || model.Dummies == null)
                return;
            foreach (KeyValuePair<string, VRageRender.Import.MyModelDummy> dummy in model.Dummies)
            {
                if (!dummy.Key.StartsWith("subpart_", StringComparison.OrdinalIgnoreCase) || dummy.Value.CustomData == null || !dummy.Value.CustomData.TryGetValue("file", out object file))
                    continue;
                string part = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(asset), file + ".mwm");
                if (System.IO.File.Exists(System.IO.Path.Combine(GameAt, "Content", part)))
                    Take(part, dummy.Value.Matrix * at, glass, solid, deep + 1);
            }
        }

        // Rain run through, and rain only added up, side by side: what is on the glass after so long.
        private static void Measure()
        {
            var ways = new List<KeyValuePair<string, DropSim.Inputs>>();
            foreach (float strength in new[] { 1f, 0.3f })
                foreach (float wind in new[] { 0f, 4f, 12f })
                    ways.Add(new KeyValuePair<string, DropSim.Inputs>("wall, strength " + N(strength) + ", wind onto it " + N(wind) + " m/s", Owner(strength, Onto(wind))));
            foreach (float tilt in new[] { 0f, 5f, 10f, 20f, 30f, 45f, 60f })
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
