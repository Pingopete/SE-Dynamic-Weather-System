using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// Trying the ground record outside the game (tools\ground-check.ps1): that what lies at a place builds up and goes as it
    /// should, that weather set by hand lands on the ground with no weather model, that the record runs the same twice and
    /// comes back from its bytes, that it is read right at every place by the processor and by the shader, on planets of
    /// several sizes; with how long a pass takes, and pictures of whole planets with the real overlay on their ground.
    /// Nothing here runs in the game.
    /// </summary>
    internal static unsafe partial class GroundCheck
    {
        private static List<string> _said;

        /// <summary>Only what is drawn: the shader against the processor, and the pictures. (So that the graphics card is not held for what does not need it.)</summary>
        internal static bool OnlyDrawn;

        // The parts to run, by the names of their methods (Rule, ByHand, Reading, Weather, Falls, NearFalls, Nearby, Kept, NoNumbers, Card), or all of them if empty.
        internal static string Only = string.Empty;

        private static bool Wants(string part) => Only.Length == 0 || ("," + Only.Replace(" ", string.Empty) + ",").IndexOf("," + part + ",", StringComparison.OrdinalIgnoreCase) >= 0;

        private static CultureInfo Plain => CultureInfo.InvariantCulture;

        private static void Say(string line) { _said.Add(line); }

        private static void Judge(bool good, string line) { _said.Add((good ? "  ok     " : "  FAULT  ") + line); }

        private static string N(double value, string form = "0.###") { return value.ToString(form, Plain); }

        private static double Ms(long began) { return (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency; }

        /// <summary>The whole check, on a thread of its own with a deep stack. The two texts are Shaders\OverlayStub.hlsl and Shaders\Overlay.hlsli; pictures go to `folder` (none if empty).</summary>
        public static string Run(string stub, string overlay, string folder, bool hardware)
        {
            _said = new List<string>();
            var thread = new Thread(() =>
            {
                try
                {
                    // (The new weather's showers: the map of them is made the moment a pass asks for it, not when there is time for it as in the game. So a run comes out the same every time.)
                    CloudShowers.AtOnce = true;
                    byte[] lies;
                    if (OnlyDrawn)
                    {
                        lies = HalfADay(120, out _, null, null, out _);
                    }
                    else
                    {
                        if (Wants("Rule"))
                            Rule();
                        if (Wants("ByHand"))
                            ByHand();
                        if (Wants("Reading"))
                            Reading();
                        lies = Wants("Weather") ? Weather(folder) : null;
                        if (Wants("Falls"))
                            Falls();
                        if (Wants("NearFalls"))
                            NearFalls(folder);
                        if (Wants("Nearby"))
                            Nearby();
                        if (Wants("Kept"))
                            Kept();
                        if (Wants("NoNumbers"))
                            NoNumbers();
                    }

                    if (Wants("Card"))
                        Card(stub, overlay, folder, hardware, lies ?? HalfADay(120, out _, null, null, out _));
                }
                catch (Exception ex)
                {
                    Judge(false, "the check itself stopped: " + ex);
                }
                finally
                {
                    Sky.GroundFalls.Pretend = null;
                    GroundRecord.Reset();
                    Conditions.Clear();
                }
            }, 64 * 1024 * 1024);
            thread.Start();
            thread.Join();
            return string.Join("\n", _said);
        }

        // ---- the rule for one place --------------------------------------------------------------------------------

        private static GroundRecord.Paces Paces(float seconds, float clock)
        {
            return new GroundRecord.Paces { Player = seconds, Planet = seconds * clock, BuildRain = 20f, BuildSnow = 20f, BuildDust = 60f, WashesSnow = 2f, WashesDust = 1f, LeavesWet = 10f };
        }

        // One place under one weather for so long, in steps of so many seconds.
        private static Lying After(Lying from, GroundRecord.Weather here, float seconds, float clock = 1f, float step = 0.5f)
        {
            GroundRecord.Paces by = Paces(step, clock);
            for (int n = 0, steps = (int)Math.Round(seconds / step); n < steps; n++)
                GroundRecord.Step(ref from.Wet, ref from.Snow, ref from.Dust, here, by);
            return from;
        }

        private static string Tell(Lying one) { return "wet " + N(one.Wet, "0.00") + ", snow " + N(one.Snow, "0.00") + ", dust " + N(one.Dust, "0.00"); }

        private static void Rule()
        {
            Say("One place:");
            var dry = new GroundRecord.Weather { Dries = 900f, Blows = 7200f, Warmth = 15f };
            GroundRecord.Weather frost = dry, rain = dry, drizzle = dry, flurry = dry, mild = dry, dusty = dry, gale = dry;
            frost.Warmth = -5f;
            flurry.Warmth = -5f;
            flurry.Snow = 0.05f;
            rain.Rain = 1f;
            drizzle.Rain = 0.1f;
            mild.Warmth = 5f;
            dusty.Dust = 0.6f;
            gale.Blows = 250f;
            GroundRecord.Weather blizzard = frost;
            blizzard.Snow = 1f;

            Lying covered = After(default, blizzard, 30f);
            Judge(covered.Snow >= 1f && covered.Wet <= 0f, "half a minute of the heaviest snow covers frozen ground: " + Tell(covered));
            Lying later = After(covered, frost, 1000f, 86.4f);
            Judge(later.Snow > 0.97f, "and a day of the planet's later it is still there at five degrees of frost: " + Tell(later));
            Lying light = After(default, flurry, 450f);
            Judge(light.Snow > 0.99f, "a twentieth of that covers it too, in twenty times as long: " + Tell(light));

            // Snow on ground at five degrees lasts half a day of the planet's time, whatever the player's clock does, and the ground is wet under it.
            float lasts = Land.SnowLasts(5f);
            Lying half = After(covered, mild, lasts * 0.5f / 24f, 24f), gone = After(covered, mild, lasts * 1.02f / 24f, 24f), slow = After(covered, mild, lasts * 0.5f / 240f, 240f);
            Judge(Math.Abs(half.Snow - 0.5f) < 0.02f && gone.Snow <= 0f && Math.Abs(slow.Snow - half.Snow) < 0.02f, "at five degrees it takes " + N(lasts / 3600f, "0.0") + " hours of the planet's to melt, at any pace of the clock: half way " + Tell(half) + ", at the end " + Tell(gone));
            Judge(half.Wet > 0.95f, "and the ground it melts on is wet");

            Lying washed = After(covered, rain, 11f), soaked = After(default, rain, 25f);
            Judge(washed.Snow <= 0f && washed.Wet > 0.5f && soaked.Wet >= 1f, "eleven seconds of a downpour take a cover of snow off, twice as fast as they soak bare ground: " + Tell(washed));
            Lying damp = After(default, drizzle, 3600f);
            Judge(Math.Abs(damp.Wet - Land.Reach(0.1f)) < 0.01f, "an hour of light rain leaves ground damp and no more: " + Tell(damp));
            Lying drying = After(soaked, dry, 450f), dried = After(soaked, dry, 901f);
            Judge(Math.Abs(drying.Wet - 0.5f) < 0.01f && dried.Wet <= 0f, "soaked ground dries in the quarter of an hour it is given: half way " + Tell(drying));

            GroundRecord.Weather hard = dry;
            hard.Dries = 1e9f;
            hard.Warmth = -10f;
            float freezes = Land.Freezes(-10f);
            Lying freezing = After(soaked, hard, freezes * 0.5f / 12f, 12f), frozenOver = After(soaked, hard, freezes * 1.02f / 12f, 12f);
            hard.Warmth = 0.5f;
            Judge(Math.Abs(freezing.Wet - 0.5f) < 0.01f && frozenOver.Wet <= 0f && frozenOver.Snow <= 0f && After(soaked, hard, freezes / 12f, 12f).Wet > 0.99f,
                "at ten degrees of frost soaked ground has frozen over in " + N(freezes / 3600f, "0.0") + " hours of the planet's, half way " + Tell(freezing) + "; half a degree above freezing it never does");

            Lying dusted = After(default, dusty, 600f), still = After(dusted, dry, 600f), blown = After(dusted, gale, 250f), rinsed = After(dusted, rain, 61f);
            Judge(Math.Abs(dusted.Dust - Land.Reach(0.6f)) < 0.01f && still.Dust > 0.6f && blown.Dust <= 0f && rinsed.Dust <= 0f && rinsed.Wet >= 1f,
                "dust settles, lies in still air, goes in a gale and is washed off by rain: " + Tell(dusted) + "; ten still minutes later " + Tell(still));

            // However long a pass is: a shower that comes and goes, then frost and snow.
            var ends = new List<Lying>();
            foreach (float step in new[] { 0.5f, 2f, 10f })
                ends.Add(After(After(After(default, drizzle, 60f, 1f, step), dry, 200f, 1f, step), flurry, 100f, 1f, step));
            float apart = ends.Max(e => Math.Max(Math.Abs(e.Wet - ends[0].Wet), Math.Abs(e.Snow - ends[0].Snow)));
            Judge(apart < 0.02f, "it comes to the same however long a pass is, half a second or ten: " + N(apart, "0.0000") + " apart at most (" + Tell(ends[0]) + ")");

            // How warm the ground is, worked back from what the conditions say of it.
            float worst = 0f;
            for (float warm = -30f; warm <= 30f; warm += 0.37f)
            {
                const float Depth = 12000f, Height = 900f;
                float got = GroundRecord.WarmthOn(Height + Conditions.FreezeHeight(warm, Depth), Land.Cold(warm), Height, Depth);
                worst = Math.Max(worst, Math.Abs(got - warm));
            }

            Judge(worst < 0.02f, "how warm the ground is comes back from the conditions as it went in: " + N(worst, "0.0000") + " degrees out at most");
            float frozen = GroundRecord.WarmthOn(-2000f, 0.9999999f, 500f, 12000f), thawed = GroundRecord.WarmthOn(6000f, 1e-7f, 500f, 12000f);
            Judge(frozen < -10f && thawed > 10f, "and a share of snow that is all but all or all but none is taken for what it is: " + N(frozen, "0.0") + " and " + N(thawed, "0.0") + " degrees");
        }

        // ---- weather set by hand, with no weather model ------------------------------------------------------------

        private static GroundRecord.Ask AskOn(GroundRecord.Store store, Vector3 camera, double far)
        {
            PlanetFrame frame = Planets.Now;
            var ask = new GroundRecord.Ask
            {
                Store = store, Player = store.Player, Planet = store.Planet, Camera = camera, Far = far, LowRadius = frame.LowGround, MinRadius = Math.Min(frame.Sky.MinRadius, frame.LowGround), MaxRadius = frame.Sky.MaxRadius,
            };
            GroundRecord.Settle(ask);
            return ask;
        }

        private static Vector3 Away(Vector3 from, float angle, float bearing)
        {
            Vector3 east = Conditions.East(from), north = Conditions.North(from);
            return from * (float)Math.Cos(angle) + (north * (float)Math.Cos(bearing) + east * (float)Math.Sin(bearing)) * (float)Math.Sin(angle);
        }

        // So many passes, half a second of the player's each.
        private static void Passes(GroundRecord.Store store, Vector3 camera, double far, GroundRecord.ByHand hand, float seconds, float clock, float dries)
        {
            for (int n = 0, passes = (int)(seconds * 2f); n < passes; n++)
            {
                GroundRecord.Ask ask = AskOn(store, camera, far);
                ask.Player += 0.5;
                ask.Planet += 0.5 * clock;
                ask.Hand = hand;
                ask.ByItself = false;
                ask.HandDries = dries;
                GroundRecord.PassNow(ask);
            }
        }

        private static void ByHand()
        {
            Say("Weather set by hand, the weather model off:");
            GroundRecord.Reset();
            Conditions.Clear();
            PlanetFrame frame = Planets.MadeUp();
            var store = new GroundRecord.Store { Key = frame.Sky.Key, Radius = frame.Sky.Radius };
            Vector3 camera = Vector3.Normalize(new Vector3(0.42f, 0.35f, -0.71f));
            double far = frame.Sky.Radius + 2.0;

            // (With nothing falling it is still weather set by hand: none of it.)
            var still = new GroundRecord.ByHand { On = true, Falls = Materials.Rain, Strength = 0f };
            Passes(store, camera, far, still, 5f, 1f, 120f);
            Judge(GroundRecord.At(camera).Wet <= 0f && GroundRecord.InSight <= 0f, "with nothing falling the ground stays bare, and there is nothing to draw");
            Passes(store, camera, far, new GroundRecord.ByHand { On = true, Falls = Materials.Rain, Strength = 0.8f }, 60f, 1f, 120f);
            float reach = Land.Reach(0.8f);
            Lying here = GroundRecord.At(camera), near = GroundRecord.At(Away(camera, 0.3f, 1f)), rim = GroundRecord.At(Away(camera, 0.45f, 2f)), beyond = GroundRecord.At(Away(camera, 0.56f, 3f));
            Judge(Math.Abs(here.Wet - reach) < 0.01f && Math.Abs(near.Wet - reach) < 0.01f && beyond.Wet <= 0f && here.Snow <= 0f, "a minute of rain wets the ground round the camera (" + N(here.Wet, "0.00") + "), as much 18 km off ("
                + N(near.Wet, "0.00") + "), less 27 km off (" + N(rim.Wet, "0.00") + "), and none 34 km off on a 60 km planet");
            Judge(Math.Abs(GroundRecord.InSight - reach) < 0.01f && Math.Abs(GroundRecord.HereWet - here.Wet) < 1e-4f, "the deepest in sight is said to be " + N(GroundRecord.InSight, "0.00"));

            // From the far side of the planet none of that can be seen; from far out over this side it can.
            Passes(store, -camera, far, still, 0.5f, 1f, 1e6f);
            float behind = GroundRecord.InSight;
            Passes(store, Away(camera, 1.2f, 0.5f), frame.Sky.Radius * 5.0, still, 0.5f, 1f, 1e6f);
            Judge(behind <= 0f && GroundRecord.InSight > 0.5f, "from the other side of the planet nothing of it is in sight (" + N(behind, "0.00") + "), from five radii out it is (" + N(GroundRecord.InSight, "0.00") + ")");

            Passes(store, camera, far, still, 60f, 1f, 120f);
            Lying going = GroundRecord.At(camera);
            Passes(store, camera, far, still, 60f, 1f, 120f);
            Lying gone = GroundRecord.At(camera);
            Judge(going.Wet > 0.2f && going.Wet < reach - 0.4f && gone.Wet <= 0f, "when it stops the ground dries in the two minutes that are set: " + N(going.Wet, "0.00") + " after one, " + N(gone.Wet, "0.00") + " after two");

            // And the same where the camera was and is not any more: nothing wet is left behind it for good, and its snow is.
            Passes(store, camera, far, new GroundRecord.ByHand { On = true, Falls = Materials.Rain, Strength = 0.8f }, 30f, 1f, 120f);
            Passes(store, Away(camera, 2f, 1f), far, still, 121f, 1f, 120f);
            Lying left = GroundRecord.At(camera);
            Passes(store, camera, far, new GroundRecord.ByHand { On = true, Falls = Materials.Snow, Strength = 1f }, 30f, 1f, 120f);
            Passes(store, Away(camera, 2f, 1f), far, still, 600f, 1f, 120f);
            Lying white = GroundRecord.At(camera);
            Passes(store, camera, far, still, 130f, 1f, 120f);
            Judge(left.Wet <= 0f && white.Snow > 0.99f && GroundRecord.At(camera).Snow <= 0f, "flown away from, the wet dries there too (" + Tell(left) + ") and the snow stays (" + Tell(white) + "), until somebody comes back to it and none is falling");

            Passes(store, camera, far, new GroundRecord.ByHand { On = true, Falls = Materials.Snow, Strength = 0.5f }, 60f, 1f, 120f);
            Lying snowed = GroundRecord.At(camera);
            Passes(store, camera, far, new GroundRecord.ByHand { On = true, Falls = Materials.Dust, Strength = 0.5f }, 60f, 1f, 1e6f);
            Lying dusted = GroundRecord.At(camera);
            Judge(snowed.Snow > 0.99f && dusted.Dust > 0.45f && dusted.Snow > 0.9f, "snow set by hand lies on it as snow, and dust on that as dust: " + Tell(snowed) + "; then " + Tell(dusted));
            GroundRecord.Reset();
        }

        // ---- reading it --------------------------------------------------------------------------------------------

        private static Vector3D RandomWay(Random dice)
        {
            double up = dice.NextDouble() * 2.0 - 1.0, round = dice.NextDouble() * Math.PI * 2.0, flat = Math.Sqrt(1.0 - up * up);
            return new Vector3D(flat * Math.Cos(round), up, flat * Math.Sin(round));
        }

        // Directions for trying a reading at: all over, and close about the poles and the date line.
        private static Vector3D[] Ways(int count, int seed)
        {
            var dice = new Random(seed);
            var ways = new Vector3D[count];
            for (int n = 0; n < count; n++)
            {
                Vector3D way = RandomWay(dice);
                if (n % 8 == 0)
                    way = Vector3D.Normalize(new Vector3D(way.X * 0.02, Math.Sign(way.Y), way.Z * 0.02));
                else if (n % 8 == 1)
                    way = Vector3D.Normalize(new Vector3D(-1.0, way.Y * 2.0, way.Z * 0.01));
                ways[n] = way;
            }

            ways[0] = Vector3D.Up;
            ways[1] = Vector3D.Down;
            ways[2] = -Vector3D.Right;
            return ways;
        }

        // What each cell holds, put in place and given out as a pass does it.
        private static GroundRecord.Store Filled(Func<int, int, Vector3, Vector3> what)
        {
            var store = new GroundRecord.Store { Key = Planets.Now.Sky.Key, Radius = Planets.Now.Sky.Radius, Begun = true };
            for (int y = 0; y < GroundRecord.Tall; y++)
            for (int x = 0; x < GroundRecord.Wide; x++)
            {
                int at = x + y * GroundRecord.Wide;
                Vector3 held = what(x, y, Conditions.Way(x, y));
                store.Wet[at] = held.X;
                store.Snow[at] = held.Y;
                store.Dust[at] = held.Z;
            }

            GroundRecord.Show(AskOn(store, Vector3.Up, store.Radius * 2.0), GroundRecord.Generation);
            return store;
        }

        private static float Worst(Lying one, Vector3 other) { return Math.Max(Math.Abs(one.Wet - other.X), Math.Max(Math.Abs(one.Snow - other.Y), Math.Abs(one.Dust - other.Z))); }

        // How much a cell counts for, so many cells off: written the other way about from how it is in the record and in the shader.
        private static double Counts(double off)
        {
            off = Math.Abs(off);
            return off < 0.5 ? 0.75 - off * off : off < 1.5 ? 0.5 * (1.5 - off) * (1.5 - off) : 0.0;
        }

        private static Vector3 Chance(int x, int y)
        {
            uint h = (uint)x * 73856093u ^ (uint)y * 19349663u;
            h ^= h >> 13;
            h *= 0x5bd1e995u;
            h ^= h >> 15;
            return new Vector3((h & 255) / 255f, (h >> 8 & 255) / 255f, (h >> 16 & 255) / 255f);
        }

        private static void Reading()
        {
            Say("Reading it:");
            GroundRecord.Reset();
            Planets.MadeUp();
            Vector3D[] ways = Ways(20000, 5);

            Filled((x, y, way) => new Vector3(0.2f, 1f, 0.6f));
            float worst = ways.Max(way => Worst(GroundRecord.At((Vector3)way), new Vector3(0.2f, 1f, 0.6f)));
            Judge(worst < 1e-5f, "ground with the same on it everywhere reads the same everywhere, at " + N(ways.Length, "#,0") + " places: " + N(worst, "0.0000000") + " out at most");

            // Cells with anything at all in them, each unlike the next: against the same sum worked out another way, over all the cells there are round about.
            Filled((x, y, way) => Chance(x, y));
            worst = 0f;
            foreach (Vector3D way in ways.Take(6000))
            {
                double u = (Math.Atan2(way.Z, way.X) / (Math.PI * 2.0) + 0.5) * GroundRecord.Wide, v = Math.Acos(MathHelper.Clamp(way.Y, -1.0, 1.0)) / Math.PI * GroundRecord.Tall;
                double wet = 0.0, snow = 0.0, dust = 0.0, whole = 0.0;
                for (int y = (int)v - 3; y <= (int)v + 3; y++)
                for (int x = (int)u - 3; x <= (int)u + 3; x++)
                {
                    double counts = Counts(u - x - 0.5) * Counts(v - y - 0.5);
                    bool over = y < 0 || y >= GroundRecord.Tall;
                    Vector3 held = Chance((x + (over ? GroundRecord.Wide / 2 : 0) + GroundRecord.Wide * 2) % GroundRecord.Wide, y < 0 ? -1 - y : y >= GroundRecord.Tall ? 2 * GroundRecord.Tall - 1 - y : y);
                    wet += held.X * counts;
                    snow += held.Y * counts;
                    dust += held.Z * counts;
                    whole += counts;
                }

                worst = Math.Max(worst, Worst(GroundRecord.At((Vector3)way), new Vector3((float)(wet / whole), (float)(snow / whole), (float)(dust / whole))));
            }

            Judge(worst < 1e-3f, "cells each unlike the next are read between as they should be: " + N(worst, "0.00000") + " out at most");

            // A field that has no poles and no date line in it, read all over: nothing shows where they are.
            Func<Vector3, Vector3> field = way => new Vector3(0.5f + 0.4f * (float)Math.Sin(5.0 * way.X + 2.0 * way.Z), 0.5f + 0.4f * (float)Math.Cos(4.0 * way.Y - 3.0 * way.X), 0.5f + 0.4f * (float)Math.Sin(6.0 * way.Z + way.Y));
            Filled((x, y, way) => field(way));
            worst = 0f;
            Vector3D where = Vector3D.Zero;
            foreach (Vector3D way in ways)
            {
                float off = Worst(GroundRecord.At((Vector3)way), field((Vector3)way));
                if (off > worst)
                {
                    worst = off;
                    where = way;
                }
            }

            Judge(worst < 0.004f, "a smooth field comes back as it is, over the poles and the date line too: " + N(worst, "0.0000") + " out at most, at " + where);
            GroundRecord.Reset();
        }

        // ---- under the weather -------------------------------------------------------------------------------------

        private static byte[] HalfADay(int steps, out GroundRecord.Store store, List<double> looks, List<double> passes, out string began)
        {
            GroundRecord.Reset();
            WeatherMap.SelfCheck(400, out _);
            PlanetFrame frame = Planets.Now;
            WeatherMap.ConditionsNow();
            store = new GroundRecord.Store { Key = frame.Sky.Key, Radius = frame.Sky.Radius };
            began = null;
            double gone = 0.0;
            for (int n = 0; gone < steps * 120.0; n++)
            {
                // (A step of today's weather is two minutes of the planet's, and here as long a pass: ten seconds of the player's, with the planet's clock twelve times as fast.)
                double more = n > 0 ? WeatherMap.Later(1) : 0.0;
                gone += more;
                GroundRecord.Ask ask = AskOn(store, Vector3.Up, frame.Sky.Radius * 2.0);
                ask.Player += more / 12.0;
                ask.Planet += more;
                ask.Coming = true;
                long started = Stopwatch.GetTimestamp();
                GroundRecord.PassNow(ask);
                (n == 0 ? looks : passes)?.Add(Ms(started));
                if (n == 0)
                    began = Extents(store);
            }

            return GroundRecord.Pack(store);
        }

        private static string Extents(GroundRecord.Store store)
        {
            double whole = 0.0, snowy = 0.0, deep = 0.0, wet = 0.0, dusty = 0.0;
            for (int y = 0; y < GroundRecord.Tall; y++)
            {
                double area = Math.Cos((0.5 - (y + 0.5) / GroundRecord.Tall) * Math.PI);
                for (int x = 0; x < GroundRecord.Wide; x++)
                {
                    int at = x + y * GroundRecord.Wide;
                    whole += area;
                    snowy += store.Snow[at] > 0.05f ? area : 0.0;
                    deep += store.Snow[at] > 0.5f ? area : 0.0;
                    wet += store.Wet[at] > 0.05f ? area : 0.0;
                    dusty += store.Dust[at] > 0.05f ? area : 0.0;
                }
            }

            return "snow on " + N(100.0 * snowy / whole, "0.0") + "% of the planet (over half a cover on " + N(100.0 * deep / whole, "0.0") + "%), wet on " + N(100.0 * wet / whole, "0.0") + "%, dust on " + N(100.0 * dusty / whole, "0.0") + "%";
        }

        // The row or the column that is least like the two on either side of it, on average along it. (Weather has edges, but not all the way round a planet.)
        private static string Stripe(GroundRecord.Store store, out double most)
        {
            most = 0.0;
            string where = "none";
            const int Wide = GroundRecord.Wide, Tall = GroundRecord.Tall;
            foreach (KeyValuePair<string, float[]> one in new[] { new KeyValuePair<string, float[]>("wet", store.Wet), new KeyValuePair<string, float[]>("snow", store.Snow), new KeyValuePair<string, float[]>("dust", store.Dust) })
            {
                float[] held = one.Value;
                for (int y = 1; y < Tall - 1; y++)
                {
                    double off = 0.0;
                    for (int x = 0, at = y * Wide; x < Wide; x++, at++)
                        off += held[at] - (held[at - Wide] + held[at + Wide]) * 0.5;
                    if (Math.Abs(off) / Wide > most)
                    {
                        most = Math.Abs(off) / Wide;
                        where = one.Key + " in row " + y;
                    }
                }

                for (int x = 0; x < Wide; x++)
                {
                    double off = 0.0;
                    for (int y = 0; y < Tall; y++)
                        off += held[x + y * Wide] - (held[(x + 1) % Wide + y * Wide] + held[(x + Wide - 1) % Wide + y * Wide]) * 0.5;
                    if (Math.Abs(off) / Tall > most)
                    {
                        most = Math.Abs(off) / Tall;
                        where = one.Key + " in column " + x;
                    }
                }
            }

            return where + " by " + N(most);
        }

        private static byte[] Weather(string folder)
        {
            const int Steps = 360;
            Say("Under " + (NewWeather.On ? "the new" : "today's") + " weather model, on its made-up planet, for half a day of the planet's:");
            List<double> looks = new List<double>(), passes = new List<double>();
            byte[] one = HalfADay(Steps, out GroundRecord.Store store, looks, passes, out string began);
            Say("  as the planet is first met: " + began);
            Say("  half a day later: " + Extents(store));
            passes.Sort();
            Say("  a pass takes " + N(passes[passes.Count / 2], "0.0") + " ms (the longest " + N(passes[passes.Count - 1], "0.0") + "), and the first, which looks at all of the planet at once, " + N(looks[0], "0.0") + " ms");

            // What lies is sensible: deep snow in the frost and none where it is warm, wet where it rains.
            GroundSurvey survey = GroundSurvey.Of(store.Key);
            int hotSnow = 0, coldWet = 0, broken = 0, rainy = 0, rainyWet = 0;
            using (ConditionsView now = Conditions.Take())
            {
                for (int at = 0; at < GroundRecord.Cells; at++)
                {
                    Condition here = now.New.Cells[at];
                    float warmth = GroundRecord.WarmthOn(here.Freeze, here.Snow, survey.Height[at], now.Depth);
                    hotSnow += warmth > 12f && store.Snow[at] > 0.02f ? 1 : 0;
                    coldWet += warmth < -8f && store.Wet[at] > 0.3f ? 1 : 0;
                    rainy += here.Steady > 0.15f && warmth > 3f ? 1 : 0;
                    rainyWet += here.Steady > 0.15f && warmth > 3f && store.Wet[at] > 0.1f ? 1 : 0;
                    foreach (float held in new[] { store.Wet[at], store.Snow[at], store.Dust[at] })
                        broken += held >= 0f && held <= 1f ? 0 : 1;
                }
            }

            Judge(broken == 0, "everything in it is between nothing and a full cover");
            string stripe = Stripe(store, out double most);
            Judge(most < 0.2, "no row and no column of it stands out from those on either side: " + stripe);
            Judge(hotSnow < GroundRecord.Cells / 200 && coldWet < GroundRecord.Cells / 200, "there is snow on " + hotSnow + " cells that are at twelve degrees or more, and " + coldWet + " soaked ones at eight degrees of frost, of " + N(GroundRecord.Cells, "#,0"));
            Judge(rainy > 0 && rainyWet > rainy * 0.9, "of " + N(rainy, "#,0") + " cells it is raining on, " + N(rainyWet, "#,0") + " are wet");

            byte[] other = HalfADay(Steps, out _, null, null, out _);
            Judge(one.SequenceEqual(other), "run again from the same beginning it is the same, bit for bit (" + N(one.Length / 1e6, "0.0") + " MB)");

            var packing = Stopwatch.StartNew();
            WorldFile.Section kept = WorldFile.Section.Of("ground", 1, one).Packed();
            Say("  it takes " + N(kept.Bytes.Length / 1024.0, "0") + " KB of the file that is kept with the world, made that small in " + N(packing.Elapsed.TotalMilliseconds, "0") + " ms of a worker's time at each save");

            GroundRecord.Store back = GroundRecord.Unpack(one, out string why);
            Judge(back != null && back.Key == store.Key && back.Begun && GroundRecord.Pack(back).SequenceEqual(one), "made into bytes and back it is the same" + (why != null ? " (NO: " + why + ")" : string.Empty));
            var cut = new byte[one.Length / 2];
            Array.Copy(one, cut, cut.Length);
            var strange = (byte[])one.Clone();
            strange[4] ^= 0x40;
            bool refused = GroundRecord.Unpack(cut, out string cutWhy) == null & GroundRecord.Unpack(strange, out string strangeWhy) == null;
            Judge(refused, "bytes cut short are refused (" + cutWhy + "), and bytes of another form (" + strangeWhy + ")");

            // A time away: two hours of the player's, the planet's clock at its own pace. The wet has dried wherever it is not raining, and the snow in the frost is there.
            GroundRecord.Ask away = AskOn(back, Vector3.Up, back.Radius * 2.0);
            away.Player += 7200.0;
            away.Planet += 7200.0;
            GroundRecord.PassNow(away);
            int stillWet = 0, dryNow = 0, left = 0, frozen = 0;
            using (ConditionsView now = Conditions.Take())
            {
                for (int at = 0; at < GroundRecord.Cells; at++)
                {
                    Condition here = now.New.Cells[at];
                    float warmth = GroundRecord.WarmthOn(here.Freeze, here.Snow, survey.Height[at], now.Depth);
                    if (here.Steady < 0.005f && here.Drizzle < 0.04f && warmth > 5f && store.Wet[at] > 0.2f && store.Snow[at] <= 0f)
                    {
                        dryNow++;
                        stillWet += back.Wet[at] > 0.05f ? 1 : 0;
                    }

                    if (warmth < -5f && store.Snow[at] > 0.9f)
                    {
                        frozen++;
                        left += back.Snow[at] > 0.85f ? 1 : 0;
                    }
                }
            }

            Judge(frozen > 0 && left == frozen && stillWet <= dryNow / 20, "come back to after two hours away, the snow is still on all " + N(frozen, "#,0") + " cells where it is freezing, and of " + N(dryNow, "#,0") + " wet ones with no rain on them now " + N(stillWet, "#,0") + " are wet");

            UnderWeather(one);

            // And back on the planet as it was left, for the pictures.
            GroundRecord.Ask shown = AskOn(store, Vector3.Up, store.Radius * 2.0);
            shown.Coming = true;
            GroundRecord.PassNow(shown);
            GroundRecord.Picture lies = GroundRecord.Take();
            try
            {
                if (!string.IsNullOrEmpty(folder))
                {
                    Save(Map(lies.Lies), Path.Combine(folder, "ground-map.png"));
                    if (lies.HasComing)
                        Save(Map(lies.Coming), Path.Combine(folder, "ground-map-falling.png"));
                    Say("  pictures: ground-map.png, the whole planet flat (snow white, wet blue, dust orange), and ground-map-falling.png, what is coming down on it");
                }
            }
            finally
            {
                GroundRecord.Give(lies);
            }

            return one;
        }

        // The finer squares under the model's own weather: where it is raining hardest at the snow line, so that some of it is snow.
        // Bare ground there for two minutes of the player's and twenty of the planet's, once with the squares and once without.
        private static void UnderWeather(byte[] lies)
        {
            Vector3 place = Vector3.Up;
            int middle = 0;
            using (ConditionsView now = Conditions.Take())
            {
                float most = -1f;
                for (int at = GroundRecord.Wide * 24; at < GroundRecord.Cells - GroundRecord.Wide * 24; at++)
                {
                    Condition here = now.New.Cells[at];
                    float much = here.Steady * (0.05f + here.Snow * (1f - here.Snow));
                    if (much <= most)
                        continue;
                    most = much;
                    middle = at;
                }

                place = Conditions.Way(middle % GroundRecord.Wide, middle / GroundRecord.Wide);
            }

            var stores = new GroundRecord.Store[2];
            for (int n = 0; n < 2; n++)
            {
                stores[n] = GroundRecord.Unpack(lies, out _);
                foreach (float[] field in new[] { stores[n].Wet, stores[n].Snow, stores[n].Dust, stores[n].FromE, stores[n].FromN })
                    Array.Clear(field, 0, field.Length);
                for (int at = 0; at < GroundRecord.Cells; at++)
                    stores[n].Foot[at] = stores[n].Line[at] = GroundRecord.Nowhere;     // (bare on every height)
                for (int pass = 0; pass < 240; pass++)
                {
                    GroundRecord.Ask ask = AskOn(stores[n], place, stores[n].Radius + 2.0);
                    ask.Near = n == 0 ? GroundRecord.NearMost : 0;
                    ask.Player += 0.5;
                    ask.Planet += 5.0;
                    GroundRecord.PassNow(ask);
                }
            }

            GroundRecord.Square outer = stores[0].Squares[0];
            double[] sums = new double[6], worst = new double[3];
            int unlike = 0;
            for (int j = 0; j < GroundRecord.Square.Parents; j++)
                for (int i = 0; i < GroundRecord.Square.Parents; i++)
                {
                    int at = (outer.X / 4 + i) % GroundRecord.Wide + (outer.Y / 4 + j) * GroundRecord.Wide;
                    unlike += Math.Abs(stores[0].Wet[at] - stores[1].Wet[at]) > 0.2f || Math.Abs(stores[0].Snow[at] - stores[1].Snow[at]) > 0.2f ? 1 : 0;
                    for (int kind = 0; kind < 3; kind++)
                    {
                        float a = (kind == 0 ? stores[0].Wet : kind == 1 ? stores[0].Snow : stores[0].Dust)[at], b = (kind == 0 ? stores[1].Wet : kind == 1 ? stores[1].Snow : stores[1].Dust)[at];
                        sums[kind] += a / 1024.0;
                        sums[kind + 3] += b / 1024.0;
                        worst[kind] = Math.Max(worst[kind], Math.Abs(a - b));
                    }
                }

            float apart = Apart(stores[0]);
            // (Single cells may come out unlike, those the snow line runs through: in half snow and half rain it goes by a hair whether snow
            // stays or is washed off, and a planet's cell is covered or bare as a whole where the finer ones have a line through it, which covers some part of it.)
            Judge(Math.Abs(sums[0] - sums[3]) < 0.01 && Math.Abs(sums[1] - sums[4]) < 0.01 && Math.Abs(sums[2] - sums[5]) < 0.01 && unlike <= 30 && worst.Max() < 0.7 && apart < 1e-5f && sums[3] + sums[4] > 0.02,
                "where it rains at the snow line the finer squares (" + stores[0].Squares.Length + ") leave as much as the planet's cells do by themselves, after twenty minutes of the planet's on bare ground: wet " + N(sums[0], "0.000") + " and " + N(sums[3], "0.000")
                + " on average, snow " + N(sums[1], "0.000") + " and " + N(sums[4], "0.000") + ", dust " + N(sums[2], "0.000") + " and " + N(sums[5], "0.000") + "; " + unlike + " of 1,024 cells are more than 0.2 apart, the worst " + N(worst.Max(), "0.00") + "; every cell above is the mean of its sixteen to " + N(apart, "0.0000000"));

            // What they add to what is kept with the world, there where the edge of the snow runs through them.
            GroundRecord.Store whole = GroundRecord.Unpack(lies, out _);
            GroundRecord.Ask there = AskOn(whole, place, whole.Radius + 2.0);
            there.Near = GroundRecord.NearMost;
            for (int pass = 0; pass < 60; pass++)
            {
                there = AskOn(whole, place, whole.Radius + 2.0);
                there.Near = GroundRecord.NearMost;
                there.Player += 0.5;
                there.Planet += 5.0;
                GroundRecord.PassNow(there);
            }

            int withThem = WorldFile.Section.Of("ground", 1, GroundRecord.Pack(whole)).Packed().Bytes.Length;
            whole.Squares = new GroundRecord.Square[0];
            int bare = WorldFile.Section.Of("ground", 1, GroundRecord.Pack(whole)).Packed().Bytes.Length;
            Say("  the finer squares add " + N((withThem - bare) / 1024.0, "0") + " KB to the " + N(bare / 1024.0, "0") + " KB that are kept with the world");
        }

        // The record laid out flat: snow white, wet blue, dust orange, on dark grey.
        private static Bitmap Map(ushort[] held)
        {
            var map = new Bitmap(GroundRecord.Wide * 2, GroundRecord.Tall * 2, PixelFormat.Format32bppRgb);
            for (int y = 0; y < map.Height; y++)
            for (int x = 0; x < map.Width; x++)
            {
                int at = (x / 2 + y / 2 * GroundRecord.Wide) * 4;
                float wet = GroundRecord.WetOf(held, at), snow = held[at + 1] / 65535f, dust = GroundRecord.DustOf(held, at);
                Vector3 colour = new Vector3(0.18f, 0.2f, 0.18f);
                colour = Vector3.Lerp(colour, new Vector3(0.1f, 0.35f, 0.9f), wet);
                colour = Vector3.Lerp(colour, new Vector3(0.9f, 0.55f, 0.2f), dust);
                colour = Vector3.Lerp(colour, new Vector3(1f, 1f, 1f), snow);
                map.SetPixel(x, y, System.Drawing.Color.FromArgb((int)(colour.X * 255f), (int)(colour.Y * 255f), (int)(colour.Z * 255f)));
            }

            return map;
        }

        private static void Save(Bitmap picture, string path)
        {
            using (picture)
                picture.Save(path, ImageFormat.Png);
        }

        // ---- what comes down, as it is drawn -----------------------------------------------------------------------

        private static void Falls()
        {
            long began;
            var store = new GroundRecord.Store { Key = Planets.Now.Sky.Key, Radius = Planets.Now.Sky.Radius };
            if (NewWeather.On)
            {
                // (The old cloud is not drawn, and is not to be asked though its maps are there. It is the new cloud's rule: the steady rain and the drizzle of the conditions as far as there is cloud over a cell, and the showers of the whole planet.)
                Say("What comes down under the new weather:");
                Sky.TryGroundFalls(4000, out _);
                Judge(new Sky.GroundFalls().Take(Resolved.Now), "the old cloud's maps are there to be asked, were it asked");
                GroundRecord.Reset();
                GroundRecord.Ask ask = AskOn(store, Vector3.Up, store.Radius * 2.0);
                ask.Coming = true;
                GroundRecord.PassNow(ask);
                GroundRecord.Picture lies = GroundRecord.Take();
                double off = 0.0;
                int some = 0, showers = 0;
                using (ConditionsView now = Conditions.Take())
                {
                    CloudShowers.Map map = CloudShowers.For(now);
                    for (int at = 0; at < GroundRecord.Cells; at++)
                    {
                        Condition a = now.Old.Cells[at], b = now.New.Cells[at];
                        float steady = MathHelper.Lerp(a.Steady, b.Steady, now.Share), drizzle = MathHelper.Lerp(a.Drizzle, b.Drizzle, now.Share), under = CloudFalls.UnderAll(MathHelper.Lerp(a.Low, b.Low, now.Share));
                        float shower = map != null ? map.Rain[at] : 0f;
                        double right = MathHelper.Clamp(Math.Max(Math.Max(0.6f * steady * under, shower), 0.2f * drizzle * under) * ask.Use.PrecipDensity, 0f, 1f);
                        // (What is coming down is kept as a cell of the record is: wet in the first number, snow in the second.)
                        off = Math.Max(off, Math.Abs(GroundRecord.WetOf(lies.Coming, at * 4) + lies.Coming[at * 4 + 1] / 65535.0 - right));
                        some += right > 0.02 ? 1 : 0;
                        showers += shower > 0.02f && right > 0.02 ? 1 : 0;
                    }
                }

                GroundRecord.Give(lies);
                Judge(some > 0 && showers > 0 && off < 1.1 / 255.0, "it is told the steady rain and the drizzle out of the cloud that is over it, and the showers, on " + N(some, "#,0") + " cells (showers on " + N(showers, "#,0") + "), and nothing anywhere else (furthest off "
                    + N(off, "0.0000") + ")");
            }
            else
            {
                Say("Rain taken as it is drawn:");
                string said = Sky.TryGroundFalls(4000, out bool good);
                Judge(good, said);

                // What that costs, by itself and in whole passes.
                Sky.GroundFalls falls = new Sky.GroundFalls();
                began = Stopwatch.GetTimestamp();
                bool there = falls.Take(Resolved.Now);
                double takes = Ms(began);
                began = Stopwatch.GetTimestamp();
                float sum = 0f;
                for (int y = 0; y < GroundRecord.Tall; y += 8)
                for (int x = 0; x < GroundRecord.Wide; x++)
                    sum += falls.On(Conditions.Way(x, y));
                Say("  taking up the maps " + N(takes, "0.0") + " ms, asking for an eighth of the planet's cells " + N(Ms(began), "0.0") + " ms (mean " + N(sum / (GroundRecord.Cells / 8), "0.000") + ")");
                Judge(there, "the sky's maps are there to be asked");
            }

            foreach (float speed in new[] { 1f, 12f, 120f, 1000f })
            {
                GroundRecord.Reset();
                var passes = new List<double>();
                for (int n = 0; n < 25; n++)
                {
                    GroundRecord.Ask ask = AskOn(store, Vector3.Up, store.Radius * 2.0);
                    ask.Player += n > 0 ? 0.5 : 0.0;
                    ask.Planet += n > 0 ? 0.5 * speed : 0.0;
                    began = Stopwatch.GetTimestamp();
                    GroundRecord.PassNow(ask);
                    passes.Add(Ms(began));
                }

                double first = passes[0];
                passes.RemoveAt(0);
                passes.Sort();
                Say("  a whole pass with " + (NewWeather.On ? "the new weather" : "that in it") + ", one each half second, at a time speed of " + N(speed, "0") + ": " + N(passes[passes.Count / 2], "0.0") + " ms of one thread (the longest " + N(passes[passes.Count - 1], "0.0")
                    + "); the first on a planet " + N(first, "0.0") + " ms");
            }
        }

        // ---- the finer squares round the camera --------------------------------------------------------------------
        //
        // Weather made up for it: an empty sky over mild or frozen ground, and one thing coming down that is known everywhere.

        private static PlanetFrame Planet(float radius)
        {
            Sky.TestRadius = radius;
            Sky.TestMountains = radius * 0.12f;
            return Planets.MadeUp();
        }

        private static void Empty(float snow)
        {
            PlanetFrame frame = Planets.Now;
            Conditions.Clear();
            Conditions made = Conditions.Blank();
            for (int at = 0; at < Conditions.Count; at++)
                made.Cells[at] = new Condition { Base = 1500f, Lid = 2500f, Top = 9000f, Freeze = snow > 0.5f ? -3000f : 5000f, Snow = snow, Dry = 0.3f, Air = snow > 0.5f ? -15f : 18f, HighBase = 8000f };
            made.Key = frame.Sky.Key;
            made.Seed = 1UL;
            made.Clock = 0.0;
            made.Radius = frame.Sky.Radius;
            made.LowGround = frame.LowGround;
            made.Depth = 6000f;
            Conditions.Publish(made);
        }

        private static GroundRecord.Store Bare() { return new GroundRecord.Store { Key = Planets.Now.Sky.Key, Radius = Planets.Now.Sky.Radius, Begun = true }; }

        // A pass, with or without the finer squares, so many seconds of the player's on (and as many times `clock` of the planet's). What is wet does not dry.
        private static void Pass(GroundRecord.Store store, Vector3 camera, bool near, float seconds, float clock = 1f)
        {
            GroundRecord.Ask ask = AskOn(store, camera, store.Radius + 2.0);
            ask.NewCloud = false;
            ask.Near = near ? GroundRecord.NearMost : 0;
            ask.Player += seconds;
            ask.Planet += seconds * clock;
            ask.ByItself = false;
            ask.HandDries = 1e9f;
            ask.Coming = true;
            GroundRecord.PassNow(ask);
        }

        // Metres east and north of a place, on the ground.
        private static Vector3 Beside(Vector3 place, double east, double north, float radius)
        {
            Vector3D way = place, e = Vector3D.Normalize((Vector3D)Conditions.East(place)), n = Vector3D.Cross(e, Vector3D.Normalize(way));
            return (Vector3)Vector3D.Normalize(Vector3D.Normalize(way) + (e * east + n * north) / radius);
        }

        // All that is wet on the planet's own cells, in square kilometres.
        private static double Soaked(GroundRecord.Store store)
        {
            double sum = 0.0, cell = Math.PI * store.Radius / GroundRecord.Tall / 1000.0;
            for (int y = 0; y < GroundRecord.Tall; y++)
                for (int x = 0; x < GroundRecord.Wide; x++)
                    sum += store.Wet[x + y * GroundRecord.Wide] * Math.Cos((0.5 - (y + 0.5) / GroundRecord.Tall) * Math.PI);
            return sum * cell * cell;
        }

        // How wide the edge of a track is (from eight tenths wet to two), and how wet its middle, on a line across it: so many metres north of the camera it runs from west to east.
        private static string Across(Vector3 camera, float radius, double off, out double edge, out double middle, out double wide)
        {
            middle = GroundRecord.At(Beside(camera, 0.0, off, radius)).Wet;
            double eight = double.NaN, two = double.NaN;
            for (double d = 0.0; d < 4000.0; d += 5.0)
            {
                float wet = GroundRecord.At(Beside(camera, 0.0, off + d, radius)).Wet;
                if (wet < 0.8 * middle && double.IsNaN(eight))
                    eight = d;
                if (wet < 0.2 * middle && double.IsNaN(two))
                    two = d;
            }

            edge = two - eight;
            wide = two + eight;
            return "wet " + N(middle, "0.00") + " in its middle, " + N(wide, "0") + " m wide, its edge " + N(edge, "0") + " m";
        }

        private const float ShowerWide = 600f, ShowerOff = 700f;

        // A shower that goes by north of the camera from west to east at fifteen metres a second, pouring in its middle.
        private static GroundRecord.Store Shower(Vector3 place, bool near, Func<int, Vector3> camera, float clock, out int passes, float snow = 0f, double until = 3500.0)
        {
            float radius = Planets.Now.Sky.Radius;
            GroundRecord.Reset();
            Empty(snow);
            GroundRecord.Store store = Bare();
            double at = -3500.0;
            passes = 0;
            for (; at < until; at += 7.5 * clock, passes++)
            {
                Vector3 middle = Beside(place, at, ShowerOff, radius);
                Sky.GroundFalls.Pretend = way => MathHelper.Clamp((ShowerWide * 0.5f + 40f - (way - middle).Length() * radius) / 80f, 0f, 1f);
                Pass(store, camera(passes), near, 0.5f, clock);
            }

            // (What comes down is eased over some looks: until the last of it is on the ground.)
            if (until >= 3500.0)
            {
                Sky.GroundFalls.Pretend = way => 0f;
                for (int n = 0; n < 80; n++)
                    Pass(store, camera(passes), near, 0.5f, 1f);
            }

            return store;
        }

        // The rain as it is drawn (the old cloud's), on the finer squares: where it comes down hardest, two minutes of it on bare ground, with them and without.
        private static void NearFalls(string folder)
        {
            var falls = new Sky.GroundFalls();
            if (NewWeather.On || !falls.Take(Resolved.Now))
                return;
            Vector3 place = Vector3.Up;
            float hardest = 0f;
            for (int y = 24; y < GroundRecord.Tall - 24; y++)
                for (int x = 0; x < GroundRecord.Wide; x += 2)
                {
                    Vector3 way = Conditions.Way(x, y);
                    float here = falls.On(way);
                    if (here <= hardest)
                        continue;
                    hardest = here;
                    place = way;
                }

            const int Wide = 360;
            const double Out = 11000.0;
            var stores = new GroundRecord.Store[2];
            var took = new double[2];
            var maps = new List<KeyValuePair<string, Bitmap>>();
            Action<string, Func<Vector3, Vector3>> map = (says, what) =>
            {
                if (string.IsNullOrEmpty(folder))
                    return;
                var made = new Bitmap(Wide, Wide, PixelFormat.Format32bppRgb);
                for (int y = 0; y < Wide; y++)
                    for (int x = 0; x < Wide; x++)
                    {
                        Vector3 held = what(Beside(place, (x + 0.5 - Wide / 2) * 2.0 * Out / Wide, (Wide / 2 - y - 0.5) * 2.0 * Out / Wide, Planets.Now.Sky.Radius)), colour = new Vector3(0.18f, 0.2f, 0.18f);
                        colour = Vector3.Lerp(Vector3.Lerp(colour, new Vector3(0.1f, 0.35f, 0.9f), held.X), new Vector3(1f, 1f, 1f), held.Y);
                        made.SetPixel(x, y, System.Drawing.Color.FromArgb((int)(colour.X * 255f), (int)(colour.Y * 255f), (int)(colour.Z * 255f)));
                    }

                maps.Add(new KeyValuePair<string, Bitmap>(says, made));
            };
            map("the rain as it is drawn coming down", way => new Vector3(Math.Min(falls.On(way) * 1.5f, 1f), 0f, 0f));
            long asked = 0;
            double coarse = 0.0, small = 0.0;
            for (int n = 0; n < 2; n++)
            {
                GroundRecord.Reset();
                stores[n] = Bare();
                var passes = new List<double>();
                for (int pass = 0; pass < 240; pass++)
                {
                    GroundRecord.Ask ask = AskOn(stores[n], place, stores[n].Radius + 2.0);
                    ask.Near = n == 1 ? GroundRecord.NearMost : 0;
                    ask.Player += 0.5;
                    ask.Planet += 0.5;
                    long was = GroundRecord.AskedFor, began = Stopwatch.GetTimestamp();
                    GroundRecord.PassNow(ask);
                    passes.Add(Ms(began));
                    asked = GroundRecord.AskedFor - was;
                    if (n == 1 && pass >= 40)
                    {
                        GroundRecord.TestRates(stores[n], out double onCells, out double onSmall);
                        coarse += onCells / 200.0;
                        small += onSmall / 200.0;
                    }
                }

                passes.RemoveRange(0, 8);
                passes.Sort();
                took[n] = passes[passes.Count / 2];
                map(n == 0 ? "wet after two minutes: the planet's cells alone" : "the same with the finer squares", way =>
                {
                    Lying lies = GroundRecord.At(way);
                    return new Vector3(lies.Wet, lies.Snow, lies.Dust);
                });
            }

            GroundRecord.Square outer = stores[1].Squares[0];
            double with = 0.0, without = 0.0;
            for (int j = 0; j < GroundRecord.Square.Parents; j++)
                for (int i = 0; i < GroundRecord.Square.Parents; i++)
                {
                    int at = (outer.X / 4 + i) % GroundRecord.Wide + (outer.Y / 4 + j) * GroundRecord.Wide;
                    with += (stores[1].Wet[at] + stores[1].Snow[at]) / 1024.0;
                    without += (stores[0].Wet[at] + stores[0].Snow[at]) / 1024.0;
                }

            // (What comes down is to be the same on every level. What it leaves is less by the small cells: a large one that is half under
            // the rain is told half of it all over, and the first of it wets the most.)
            float apart = Apart(stores[1]);
            Judge(coarse > 0.001 && Math.Abs(small / coarse - 1.0) < 0.08 && with / without > 0.6 && with / without < 1.2 && apart < 1e-5f, "where it is drawn coming down hardest (" + N(hardest, "0.00") + ") the finer squares are told as much of it as the planet's cells: "
                + N(small, "0.0000") + " and " + N(coarse, "0.0000") + " on average; after two minutes the ground under them is " + N(with, "0.000") + " wet, and " + N(without, "0.000") + " by the planet's cells alone; every cell above is the mean of its sixteen to " + N(apart, "0.0000000"));
            Say("  a whole pass there takes " + N(took[1], "0.0") + " ms of one thread, and " + N(took[0], "0.0") + " without the finer squares; " + asked + " places of theirs are asked about in each");
            if (maps.Count == 0)
                return;
            using (var sheet = new Bitmap(Wide * maps.Count, Wide, PixelFormat.Format32bppRgb))
            using (Graphics graphics = Graphics.FromImage(sheet))
            using (var font = new Font("Segoe UI", 11f))
            {
                for (int n = 0; n < maps.Count; n++)
                {
                    graphics.DrawImage(maps[n].Value, n * Wide, 0, Wide, Wide);
                    graphics.DrawString(maps[n].Key, font, Brushes.White, n * Wide + 6, 4);
                    maps[n].Value.Dispose();
                }

                sheet.Save(Path.Combine(folder, "ground-near-rain.png"), ImageFormat.Png);
                Say("  picture: ground-near-rain.png, the country round that place from above, 22 km across: the rain as it is drawn, and the wet ground it leaves");
            }
        }

        private static void Nearby()
        {
            float keptRadius = Sky.TestRadius, keptMountains = Sky.TestMountains;
            Say("The finer squares round the camera:");
            try
            {
                var sizes = new List<string>();
                foreach (float radius in new[] { 10000f, 60000f, 250000f, 1000000f })
                {
                    int levels = GroundRecord.LevelsFor(radius);
                    double cell = Math.PI * radius / GroundRecord.Tall;
                    sizes.Add(N(radius / 1000f, "#,0") + " km " + string.Join(" and ", Enumerable.Range(1, levels).Select(n => N(cell / Math.Pow(4.0, n), "0") + " m out to " + N(cell / Math.Pow(4.0, n) * 0.064, "0.0") + " km")));
                }

                Judge(GroundRecord.LevelsFor(10000f) == 1 && GroundRecord.LevelsFor(60000f) == Math.Min(2, GroundRecord.NearMost) && GroundRecord.LevelsFor(1000000f) == Math.Min(4, GroundRecord.NearMost), "cells by the size of the planet: " + string.Join("; ", sizes));

                // Carried about over snow that lies in hard-edged patches, with nothing falling and the planet's clock standing: steps, flights, jumps, over the poles and the date line.
                Planet(60000f);
                GroundRecord.Reset();
                Empty(1f);
                Sky.GroundFalls.Pretend = way => 0f;
                GroundRecord.Store store = Bare();
                for (int y = 0; y < GroundRecord.Tall; y++)
                for (int x = 0; x < GroundRecord.Wide; x++)
                {
                    Vector3 chance = Chance(x / 3, y / 2);
                    store.Snow[x + y * GroundRecord.Wide] = chance.X < 0.45f ? 0f : chance.X > 0.6f ? 1f : Chance(x, y).Y;
                }

                var before = (float[])store.Snow.Clone();
                var dice = new Random(11);
                Vector3 camera = Vector3.Normalize(new Vector3(0.6f, 0.2f, -0.5f));
                float worst = 0f, least = 1f, most = 0f;
                int laid = 0, nowX = -1, nowY = -1;
                for (int n = 0; n < 1000; n++)
                {
                    double kind = dice.NextDouble(), bearing = dice.NextDouble() * Math.PI * 2.0, far = kind < 0.6 ? dice.NextDouble() * 200.0 : kind < 0.95 ? dice.NextDouble() * 4000.0 : 0.0;
                    camera = kind < 0.95 ? Beside(camera, Math.Sin(bearing) * far, Math.Cos(bearing) * far, 60000f) : kind < 0.97 ? Vector3.Normalize(new Vector3((float)dice.NextDouble() * 0.04f, kind < 0.96 ? 1f : -1f, 0.02f)) : (Vector3)RandomWay(dice);
                    Pass(store, camera, true, 0.5f, 0f);
                    laid += store.Squares[store.Squares.Length - 1].X != nowX || store.Squares[store.Squares.Length - 1].Y != nowY ? 1 : 0;
                    nowX = store.Squares[store.Squares.Length - 1].X;
                    nowY = store.Squares[store.Squares.Length - 1].Y;
                    if (n % 10 != 0)
                        continue;
                    foreach (GroundRecord.Square one in store.Squares)
                        foreach (float held in one.Snow)
                        {
                            least = Math.Min(least, held);
                            most = Math.Max(most, held);
                        }

                    // (Read there with the squares, and as the planet's cells alone would have it.)
                    GroundRecord.Picture shown = GroundRecord.Take();
                    int there = shown.Near;
                    for (int m = 0; m < 20; m++)
                    {
                        Vector3 place = Beside(camera, (dice.NextDouble() - 0.5) * 20000.0, (dice.NextDouble() - 0.5) * 20000.0, 60000f);
                        shown.Near = there;
                        float with = GroundRecord.At(shown, place).Snow;
                        shown.Near = 0;
                        worst = Math.Max(worst, Math.Abs(with - GroundRecord.At(shown, place).Snow));
                    }

                    shown.Near = there;
                    GroundRecord.Give(shown);
                }

                Judge(store.Snow.SequenceEqual(before), "carried about a thousand times, over the poles and the date line too (laid anew " + laid + " times), they leave the planet's cells as they were, bit for bit");
                Judge(worst < 0.03f && least >= 0f && most <= 1f, "and country they come to is read as it was from far off: " + N(worst, "0.000") + " out at most, at the edges of snow that ends from one cell to the next");

                // A square moves on while the camera has gone a metre: nothing that was to be seen changes, whatever is on its cells.
                camera = Vector3.Normalize(new Vector3(0.6f, 0.2f, -0.5f));
                Pass(store, camera, true, 0f);
                foreach (GroundRecord.Square one in store.Squares)
                    for (int at = 0; at < GroundRecord.Square.Held; at++)
                        one.Snow[at] = Chance(at, 77 + one.Level).X;
                int first = store.Squares[store.Squares.Length - 1].X;
                var places = new Vector3[4000];
                for (int n = 0; n < places.Length; n++)
                    places[n] = Beside(camera, (dice.NextDouble() - 0.5) * 7000.0, (dice.NextDouble() - 0.5) * 7000.0, 60000f);
                float[] then = null;
                float step = 0f, jump = 0f;
                int steps = 0;
                for (; steps < 400; steps++)
                {
                    Pass(store, camera, true, 0f);
                    float[] now = places.Select(place => GroundRecord.At(place).Snow).ToArray();
                    float moved = then == null ? 0f : now.Zip(then, (a, b) => Math.Abs(a - b)).Max();
                    then = now;
                    if (store.Squares[store.Squares.Length - 1].X != first)
                    {
                        jump = moved;
                        break;
                    }

                    step = Math.Max(step, moved);
                    camera = Beside(camera, 2.0, 0.0, 60000f);
                }

                Judge(steps < 400 && jump < Math.Max(step * 1.5f, 0.01f), "with every cell unlike the next, what is read at " + places.Length + " places changes by " + N(jump, "0.0000") + " at most as a square moves on under somebody walking (two metres before, with none moving, by " + N(step, "0.0000") + ")");

                // A shower goes by, 700 m off.
                Vector3 stands = Vector3.Normalize(new Vector3(-0.5f, 0.3f, 0.65f));
                GroundRecord.Store coarse = Shower(stands, false, n => stands, 1f, out _);
                string coarsely = Across(stands, 60000f, ShowerOff, out double coarseEdge, out _, out _);
                double coarseAll = Soaked(coarse);
                GroundRecord.Store fine = Shower(stands, true, n => stands, 1f, out int passes);
                string finely = Across(stands, 60000f, ShowerOff, out double edge, out double middle, out double wide);
                double all = Soaked(fine);
                Judge(middle > 0.95 && Math.Abs(wide - ShowerWide) < 100.0 && edge < 130.0, "where a shower " + N(ShowerWide) + " m wide has gone by 700 m off, its track is " + finely + ". (On the planet's cells alone: " + coarsely + ".)");
                Judge(all / coarseAll > 0.6 && all / coarseAll < 1.5, "what it left is as much under the squares as where nobody is: " + N(all, "0.00") + " and " + N(coarseAll, "0.00") + " square km soaked (" + N(ShowerWide * 7000.0 / 1e6, "0.00") + " went under it)");
                float apart = Apart(fine);
                Judge(apart < 1e-5f, "every cell above is the mean of the sixteen it covers, all the way up: " + N(apart, "0.0000000") + " out at most");

                // Walked away from and come back to: a little way, and then right out of it.
                byte[] kept = GroundRecord.Pack(fine);
                all = Soaked(fine);
                for (int n = 0; n <= 40; n++)
                    Pass(fine, Beside(stands, 250.0 * (20 - Math.Abs(n - 20)), 0.0, 60000f), true, 0.5f);
                string shortly = Across(stands, 60000f, ShowerOff, out double shortEdge, out double shortMiddle, out _);
                for (int n = 0; n <= 80; n++)
                    Pass(fine, Beside(stands, 0.0, -1000.0 * (40 - Math.Abs(n - 40)), 60000f), true, 0.5f);
                string after = Across(stands, 60000f, ShowerOff, out _, out double backMiddle, out _);
                double back = Soaked(fine);
                Judge(shortMiddle > 0.8 && shortEdge < coarseEdge && backMiddle > 0.35 && Math.Abs(back / all - 1.0) < 1e-4, "after 5 km away and back it is " + shortly + "; after 40 km, " + after + "; and the planet's cells hold as much as before (" + N(back, "0.00") + ")");

                // The same walk through the same shower, twice; made into bytes and back; and looked at from elsewhere.
                Func<int, Vector3> walk = n => Beside(stands, -2500.0 + n * 6.0, 400.0 * Math.Sin(n * 0.02), 60000f);
                byte[] one1 = GroundRecord.Pack(Shower(stands, true, walk, 1f, out _)), two1 = GroundRecord.Pack(Shower(stands, true, walk, 1f, out _));
                double walked = Soaked(GroundRecord.Unpack(one1, out _));
                Judge(one1.SequenceEqual(two1), "walked through twice the same way it comes out the same, bit for bit; and as much is soaked as for somebody who stood still (" + N(walked, "0.00") + " square km)");

                // Somebody who stands still and somebody who wanders about, under the same shower: what they both have had under them all along is the same on every small cell.
                GroundRecord.Store stood = GroundRecord.Unpack(kept, out _), wandered = Shower(stands, true, n => Beside(stands, 700.0 * Math.Sin(n * 0.03), 500.0 * Math.Sin(n * 0.047), 60000f), 1f, out _);
                GroundRecord.Square mine = stood.Squares[stood.Squares.Length - 1], theirs = wandered.Squares[wandered.Squares.Length - 1];
                int alike = 0, unlike = 0, wetOnes = 0;
                for (int j = 24; j < GroundRecord.Square.Side - 24; j++)
                    for (int i = 24; i < GroundRecord.Square.Side - 24; i++)
                    {
                        if (!theirs.Has(mine.X + i, mine.Y + j))
                            continue;
                        int at = GroundRecord.Square.At(mine.X + i, mine.Y + j);
                        if (mine.Wet[at] == theirs.Wet[at])
                            alike++;
                        else
                            unlike++;
                        wetOnes += mine.Wet[at] > 0f ? 1 : 0;
                    }

                Judge(unlike == 0 && alike > 2000 && wetOnes > 300, "somebody who stands still and somebody who wanders 700 m to and fro have the same on all " + N(alike + unlike, "#,0") + " of the small cells they share, bit for bit (" + N(wetOnes, "#,0") + " of them wet): what lands does not go by where you are");
                GroundRecord.Store taken = GroundRecord.Unpack(kept, out string why);
                Judge(taken != null && taken.Squares.Length == fine.Squares.Length && taken.Squares.All(q => q.There) && GroundRecord.Pack(taken).SequenceEqual(kept), "the squares come back from the record's bytes as they were (" + N(kept.Length / 1e6, "0.0") + " MB in all)" + (why != null ? " (NO: " + why + ")" : string.Empty));

                // Two hours away from it, with nothing known of what fell: it has dried, on every level.
                // (What is known of the weather is let go first: up to here wet was told not to dry.)
                GroundRecord.Reset();
                GroundRecord.Ask later = AskOn(taken, stands, taken.Radius + 2.0);
                later.NewCloud = false;
                later.Near = GroundRecord.NearMost;
                later.Player += 7200.0;
                later.Planet += 7200.0;
                GroundRecord.PassNow(later);
                Judge(Soaked(taken) < all * 0.001 && taken.Squares.All(q => q.Wet.Max() < 0.01f), "come back to after two hours it has dried, on the planet's cells (" + N(Soaked(taken), "0.00") + " square km) and in the squares (the wettest " + N(taken.Squares.Max(q => q.Wet.Max()), "0.00") + ")");

                // With the planet's clock running fast the small cells cannot keep up, and take what the larger ones are getting.
                var fast = new List<string>();
                bool smooth = true;
                foreach (float clock in new[] { 6f, 30f, 120f })
                {
                    Shower(stands, true, n => stands, clock, out _);
                    float low = 1f, high = 0f;
                    for (double east = -2000.0; east <= 2000.0; east += 20.0)
                    {
                        float wet = GroundRecord.At(Beside(stands, east, ShowerOff, 60000f)).Wet;
                        low = Math.Min(low, wet);
                        high = Math.Max(high, wet);
                    }

                    fast.Add(N(clock) + " times: " + N(low, "0.00") + " to " + N(high, "0.00"));
                }

                Say("  how wet the middle of the track is along 4 km of it, with the planet's clock at " + string.Join(", at ", fast));

                // Rain everywhere, harder here and lighter there over some kilometres: from the camera outwards through every hand-over there is no step.
                GroundRecord.Reset();
                Empty(0f);
                Sky.GroundFalls.Pretend = way => 0.5f + 0.2f * (float)Math.Sin(way.X * 90.0) + 0.2f * (float)Math.Sin(way.Y * 70.0 + way.Z * 50.0);
                store = Bare();
                for (int n = 0; n < 24; n++)
                    Pass(store, stands, true, 0.5f);
                float jumps = 0f, bends = 0f, hold = 0f, held2 = 0f;
                for (int way = 0; way < 8; way++)
                    for (int n = 0; n < 900; n++)
                    {
                        float wet = GroundRecord.At(Beside(stands, Math.Sin(way * 0.785) * n * 20.0, Math.Cos(way * 0.785) * n * 20.0, 60000f)).Wet;
                        if (n > 0)
                            jumps = Math.Max(jumps, Math.Abs(wet - hold));
                        if (n > 1)
                            bends = Math.Max(bends, Math.Abs(wet - 2f * hold + held2));
                        held2 = hold;
                        hold = wet;
                    }

                Judge(jumps < 0.012f, "under rain that is harder here and lighter there, from the camera out to 18 km in eight directions nothing steps: " + N(jumps, "0.0000") + " at most from one place to the next 20 m on (and bends by " + N(bends, "0.0000") + ")");

                // The same over the whole country round: what the cells above would have had by themselves.
                GroundRecord.Store alone = Bare();
                for (int n = 0; n < 24; n++)
                    Pass(alone, stands, false, 0.5f);
                double with1 = 0.0, without = 0.0, farthest = 0.0;
                GroundRecord.Square outer = store.Squares[0];
                for (int j = 0; j < GroundRecord.Square.Parents; j++)
                    for (int i = 0; i < GroundRecord.Square.Parents; i++)
                    {
                        int at = (outer.X / 4 + i) % GroundRecord.Wide + (outer.Y / 4 + j) * GroundRecord.Wide;
                        with1 += store.Wet[at];
                        without += alone.Wet[at];
                        farthest = Math.Max(farthest, Math.Abs(store.Wet[at] - alone.Wet[at]));
                    }

                Judge(Math.Abs(with1 / without - 1.0) < 0.03, "and the country under the squares is as wet as it would be with nobody there: " + N(with1 / 1024.0, "0.000") + " and " + N(without / 1024.0, "0.000") + " on average, " + N(farthest, "0.000") + " apart at most on one cell");

                // What it costs: nothing to speak of in fair weather, and with it raining on all of both squares.
                foreach (bool rains in new[] { false, true })
                {
                    if (!rains)
                        Sky.GroundFalls.Pretend = way => 0f;
                    else
                        Sky.GroundFalls.Pretend = way => 0.5f + 0.2f * (float)Math.Sin(way.X * 90.0);
                    var took = new List<double>[] { new List<double>(), new List<double>() };
                    long asked = 0;
                    for (int n = 0; n < 2; n++)
                    {
                        store = Bare();
                        for (int m = 0; m < 40; m++)
                        {
                            long askedBefore = GroundRecord.AskedFor, began = Stopwatch.GetTimestamp();
                            Pass(store, stands, n == 1, 0.5f);
                            if (m >= 16)
                                took[n].Add(Ms(began));
                            asked = GroundRecord.AskedFor - askedBefore;
                        }

                        took[n].Sort();
                    }

                    Say("  " + (rains ? "raining on all of them" : "nothing falling") + ", a pass takes " + N(took[1][took[1].Count / 2], "0.0") + " ms, and " + N(took[0][took[0].Count / 2], "0.0") + " without them; " + asked + " places of theirs are asked about in each");
                }
            }
            finally
            {
                Sky.GroundFalls.Pretend = null;
                Sky.TestRadius = keptRadius;
                Sky.TestMountains = keptMountains;
                GroundRecord.Reset();
                Conditions.Clear();
            }
        }

        // What is not a number, as a way to ask about or in the weather: it reads as a number all the same (the cells are read by a pointer, and
        // past the end of them nobody could catch it), and leaves nothing behind in what lies on the ground.
        private static void NoNumbers()
        {
            const float None = float.NaN;
            var ways = new[]
            {
                new Vector3(None, None, None), new Vector3(0f, None, 0f), new Vector3(1f, 0f, None), Vector3.Zero, Vector3.Up, Vector3.Down, new Vector3(-1f, 0f, 0f), new Vector3(-1f, 0f, -0f),
                new Vector3(float.PositiveInfinity, float.NegativeInfinity, float.PositiveInfinity), new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), new Vector3(0f, float.PositiveInfinity, 0f)
            };
            float keptRadius = Sky.TestRadius, keptMountains = Sky.TestMountains;
            try
            {
                // (The old cloud's maps, if they are there, are those of the planet before this one: here it is only how they are read.)
                var falls = new Sky.GroundFalls();
                bool sound = true, drawn = falls.Take(Resolved.Now);
                Func<float, bool> number = v => v >= 0f && v <= 1f;
                if (drawn)
                    foreach (Vector3 way in ways)
                        falls.On(way);

                Planet(60000f);
                Empty(0f);
                GroundRecord.Reset();
                GroundRecord.Store store = Bare();
                int asked = 0;
                Sky.GroundFalls.Pretend = way => asked++ % 3 == 0 ? None : 0.5f;
                for (int n = 0; n < 20; n++)
                    Pass(store, n < 10 ? Vector3.Up : ways[n - 10], true, 0.5f);
                foreach (Vector3 way in ways)
                {
                    Lying lies = GroundRecord.At(way);
                    sound &= number(lies.Wet) && number(lies.Snow) && number(lies.Dust);
                }

                int wet = 0;
                foreach (float[] field in new[] { store.Wet, store.Snow, store.Dust, store.FromE, store.FromN }.Concat(store.Squares.SelectMany(one => new[] { one.Wet, one.Snow, one.Dust })))
                    foreach (float held in field)
                    {
                        sound &= !float.IsNaN(held) && !float.IsInfinity(held);
                        wet += held > 0f ? 1 : 0;
                    }

                // (And one place, with each thing in its weather none in turn.)
                GroundRecord.Paces paces = Paces(0.5f, 1f);
                for (int n = 0; n < 6; n++)
                {
                    var here = new GroundRecord.Weather
                    {
                        Rain = n == 0 ? None : 0.3f, Snow = n == 1 ? None : 0.2f, Dust = n == 2 ? None : 0.1f, Warmth = n == 3 ? None : 0.5f, Dries = n == 4 ? None : 900f, Blows = n == 5 ? None : 7200f
                    };
                    float isWet = 0.3f, isSnow = 0.4f, isDust = 0.5f;
                    for (int m = 0; m < 4; m++)
                        GroundRecord.Step(ref isWet, ref isSnow, ref isDust, here, paces);
                    sound &= number(isWet) && number(isSnow) && number(isDust);
                }

                Judge(sound && wet > 1000, "what is not a number, as a way asked about, as where the camera is, or in the weather, is read as one and leaves none on the ground (" + ways.Length + " ways" + (drawn ? ", of the rain that is drawn too" : "") + "; "
                    + N(asked, "#,0") + " places told of, every third with none; " + N(wet, "#,0") + " cells with something on them)");
            }
            finally
            {
                Sky.GroundFalls.Pretend = null;
                Sky.TestRadius = keptRadius;
                Sky.TestMountains = keptMountains;
                GroundRecord.Reset();
                Conditions.Clear();
            }
        }

        // The furthest that any cell is from the mean of the sixteen it covers.
        private static float Apart(GroundRecord.Store store)
        {
            float worst = 0f;
            for (int n = 0; n < store.Squares.Length; n++)
            {
                GroundRecord.Square one = store.Squares[n], above = n > 0 ? store.Squares[n - 1] : null;
                // (While the snow lies by height, that of the sixteen is read at the height of the cell over them: the record's own reckoning of it.)
                float[] means = GroundRecord.TestMeans(store, n);
                for (int j = 0; j < GroundRecord.Square.Parents; j++)
                for (int i = 0; i < GroundRecord.Square.Parents; i++)
                {
                    double wet = 0.0, dust = 0.0, snow = means[(i + j * GroundRecord.Square.Parents) * 3 + 1];
                    for (int c = 0; c < 16; c++)
                    {
                        int from = GroundRecord.Square.At(one.X + i * 4 + c % 4, one.Y + j * 4 + c / 4);
                        wet += one.Wet[from] / 16.0;
                        dust += one.Dust[from] / 16.0;
                    }

                    int x = one.X / 4 + i, y = one.Y / 4 + j, at = above == null ? x % GroundRecord.Wide + y * GroundRecord.Wide : GroundRecord.Square.At(x, y);
                    worst = Math.Max(worst, (float)Math.Max(Math.Abs((above == null ? store.Wet : above.Wet)[at] - wet), Math.Max(Math.Abs((above == null ? store.Snow : above.Snow)[at] - snow), Math.Abs((above == null ? store.Dust : above.Dust)[at] - dust))));
                }
            }

            return worst;
        }

        // ---- on the graphics card ----------------------------------------------------------------------------------

        private const int Asked = 4096, Shot = 480, ShotTall = 320;

        private static byte[] Compile(string stub, string overlay, string entry, string profile, bool ground)
        {
            var macros = new List<ShaderMacro> { new ShaderMacro("RENDERING_PASS", "0") };
            if (ground)
            {
                macros.Add(new ShaderMacro("STUB_WITH_OVERLAY", "1"));
                macros.Add(new ShaderMacro("STUB_KIND", "3"));
                macros.Add(new ShaderMacro("STUB_PLANET", "1"));
                macros.Add(new ShaderMacro("USE_VOXEL_DATA", "1"));
            }

            using (var include = new OverlayCheck.OverlayInclude { Text = overlay })
            using (CompilationResult result = ShaderBytecode.Compile(stub, entry, profile, ShaderFlags.None, EffectFlags.None, macros.ToArray(), include, "OverlayStub.hlsl"))
            {
                if (result == null || result.HasErrors || result.Bytecode == null)
                    throw new InvalidOperationException("the shader " + entry + " did not build: " + result?.Message);
                return result.Bytecode.Data;
            }
        }

        private static Texture2DDescription Flat(int wide, int tall, Format format, ResourceUsage usage, BindFlags bind)
        {
            return new Texture2DDescription
            {
                Width = wide, Height = tall, ArraySize = 1, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = usage, BindFlags = bind,
                CpuAccessFlags = usage == ResourceUsage.Staging ? CpuAccessFlags.Read : CpuAccessFlags.None,
            };
        }

        // The plugin's constants and the stand-in's, for a camera somewhere about the planet.
        private static void Constants(DeviceContext context, Buffer frameBuffer, Buffer extraBuffer, Vector3D camera, Vector3D looksAt, float lens, int wide, int tall, int view)
        {
            PlanetFrame planet = Planets.Now;
            Vector3 up = (Vector3)Vector3D.Normalize(camera - planet.Sky.Centre), ahead = (Vector3)Vector3D.Normalize(looksAt - camera);
            Vector3 right = Vector3.Cross(ahead, up);
            right = right.LengthSquared() < 1e-6f ? Vector3.Normalize(Vector3.Cross(ahead, new Vector3(0.3f, 0.5f, 0.8f))) : Vector3.Normalize(right);
            Vector3 above = Vector3.Cross(right, ahead);
            float tanX = (float)Math.Tan(MathHelper.ToRadians(lens) * 0.5);
            Vector3 sun = Vector3.Normalize(new Vector3(0.55f, 0.35f, 0.62f));

            var frame = new Scene.Frame { PlanetCentre = planet.Sky.Centre, PlanetRadius = planet.Sky.MaxRadius * 1.02f };
            var f = new float[ShelterFeed.FloatCount];
            WeatherState.GroundView = view;
            fixed (float* into = f)
                ShelterFeed.Fill(into, frame, camera, true, 0.01f);
            WeatherState.GroundView = 0;
            var g = new float[22 * 4];
            Action<int, Vector3, float> put = (row, v, w) => { g[row * 4] = v.X; g[row * 4 + 1] = v.Y; g[row * 4 + 2] = v.Z; g[row * 4 + 3] = w; };
            put(0, new Vector3(tanX, tanX * tall / wide, wide), tall);
            put(1, right, 10f);
            put(2, above, 0f);
            put(3, ahead, 1f);
            put(4, up, planet.Sky.Radius);
            put(5, Conditions.East(up), 0f);
            put(6, Conditions.North(up), 2f);
            put(7, sun, 1f);
            put(8, right, 0f);
            fixed (float* a = f, b = g)
            {
                context.UpdateSubresource(new SharpDX.DataBox((IntPtr)a), extraBuffer, 0);
                context.UpdateSubresource(new SharpDX.DataBox((IntPtr)b), frameBuffer, 0);
            }
        }

        private static void Card(string stub, string overlay, string folder, bool hardware, byte[] lies)
        {
            Say("The shader (" + (hardware ? "on the graphics card" : "the processor standing in for a graphics card") + "):");
            byte[] corners = Compile(stub, overlay, "VSFull", "vs_5_0", false), asks = Compile(stub, overlay, "PSRecord", "ps_5_0", true), ball = string.IsNullOrEmpty(folder) ? null : Compile(stub, overlay, "PSBall", "ps_5_0", true);
            float keptRadius = Sky.TestRadius, keptMountains = Sky.TestMountains;
            WeatherState.TerrainEnabled = true;
            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            using (var vs = new VertexShader(device, corners))
            using (var ps = new PixelShader(device, asks))
            using (var frameBuffer = new Buffer(device, new BufferDescription(22 * 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)))
            using (var extraBuffer = new Buffer(device, new BufferDescription(ShelterFeed.FloatCount * 4, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)))
            using (var ask = new Texture2D(device, Flat(Asked, 1, Format.R32G32B32A32_Float, ResourceUsage.Default, BindFlags.ShaderResource)))
            using (var askView = new ShaderResourceView(device, ask))
            using (var answer = new Texture2D(device, Flat(Asked, 1, Format.R32G32B32A32_Float, ResourceUsage.Default, BindFlags.RenderTarget)))
            using (var answerTarget = new RenderTargetView(device, answer))
            using (var copy = new Texture2D(device, Flat(Asked, 1, Format.R32G32B32A32_Float, ResourceUsage.Staging, BindFlags.None)))
            {
                DeviceContext context = device.ImmediateContext;
                try
                {
                    foreach (float radius in new[] { 10000f, 60000f, 250000f, 1000000f })
                    {
                        GroundRecord.Reset();
                        GroundRecord.Release();
                        Sky.TestRadius = radius;
                        Sky.TestMountains = radius * 0.12f;
                        PlanetFrame planet = Planets.MadeUp();
                        // (A camera standing on the ground; a quarter of the places within two cells of it, a quarter over the first of the finer squares and a quarter over the last, and a quarter anywhere on the planet, with the poles and the date line among them.)
                        Vector3D stands = Vector3D.Normalize(new Vector3D(-0.83, 0.31, 0.002)), camera = planet.Sky.Centre + stands * (radius + 2.0);
                        GroundRecord.Store held = Filled((x, y, way) => Chance(x, y));
                        GroundRecord.Ask here = AskOn(held, (Vector3)stands, radius + 2.0);
                        here.Near = GroundRecord.NearMost;
                        GroundRecord.LayNow(here);
                        foreach (GroundRecord.Square one in held.Squares)
                            for (int n = 0; n < GroundRecord.Square.Held; n++)
                            {
                                Vector3 chance = Chance(n, one.Level * 1000);
                                one.Wet[n] = chance.X;
                                one.Snow[n] = chance.Y;
                                one.Dust[n] = chance.Z;
                            }

                        GroundRecord.Show(here, GroundRecord.Generation);
                        GroundRecord.Send(device);
                        Vector3D[] ways = Ways(Asked, 9);
                        var dice = new Random(3);
                        double cell = Math.PI / GroundRecord.Tall;
                        for (int n = Asked / 4; n < Asked; n++)
                            ways[n] = Vector3D.Normalize(stands + (RandomWay(dice) * cell * (n % 3 == 0 ? 2.0 : n % 3 == 1 ? 22.0 : 22.0 / Math.Pow(4.0, held.Squares.Length - 1))));
                        Constants(context, frameBuffer, extraBuffer, camera, camera + Vector3D.Cross(stands, Vector3D.Up), 70f, Asked, 1, 0);
                        var places = new Vector4[Asked];
                        for (int n = 0; n < Asked; n++)
                            places[n] = new Vector4((Vector3)(planet.Sky.Centre + ways[n] * (radius + (n % 3) * radius * 0.03) - camera), 0f);
                        fixed (Vector4* from = places)
                            context.UpdateSubresource(new SharpDX.DataBox((IntPtr)from, Asked * 16, 0), ask, 0);

                        context.ClearState();
                        context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                        context.VertexShader.Set(vs);
                        context.PixelShader.Set(ps);
                        Bind(context, frameBuffer, extraBuffer);
                        context.PixelShader.SetShaderResource(0, askView);
                        context.Rasterizer.SetViewport(0, 0, Asked, 1);
                        context.OutputMerger.SetRenderTargets(answerTarget);
                        context.Draw(3, 0);
                        context.ClearState();
                        context.CopyResource(answer, copy);
                        var got = new float[Asked * 4];
                        SharpDX.DataBox box = context.MapSubresource(copy, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        Marshal.Copy(box.DataPointer, got, 0, got.Length);
                        context.UnmapSubresource(copy, 0);

                        float worst = 0f, worstHolds = 0f;
                        int at = 0;
                        for (int n = 0; n < Asked; n++)
                        {
                            Lying right = GroundRecord.At((Vector3)ways[n]);
                            float off = Worst(right, new Vector3(got[n * 4], got[n * 4 + 1], got[n * 4 + 2]));
                            if (!(off <= worst))
                            {
                                worst = float.IsNaN(off) ? 1e9f : off;
                                at = n;
                            }

                            float holds = MathHelper.Clamp(((float)Vector3D.Dot(stands, ways[n]) - 0.3f) / 0.45f, 0f, 1f);
                            worstHolds = Math.Max(worstHolds, Math.Abs(holds - got[n * 4 + 3]));
                        }

                        Judge(worst < 1f / 255f && worstHolds < 0.01f, "on a planet of " + N(radius / 1000f, "#,0") + " km the overlay finds what the processor finds, at " + Asked + " places near and far, cells each unlike the next: " + N(worst, "0.00000") + " out at most"
                            + (worst >= 1f / 255f ? " (at " + ways[at] + ")" : string.Empty) + ", and the ground's own up " + N(worstHolds, "0.0000"));

                        // Once more with the snow lying by height, every cell with a foot and a line of its own, at places as high and as low as the
                        // ground goes; and each drawn where the game draws it, which from thirty kilometres off is lower or higher, nearer to the
                        // planet's average radius (Geometry/VertexTemplateBase.hlsli). The overlay has to take that back (WS_HighAt).
                        held.Lined = true;
                        GroundRecord.TestDegree(held, Conditions.FreezeHeight(1f, 6000f));
                        var high = new Random(5);
                        float lowest = Math.Min(here.MinRadius, here.LowRadius) - here.LowRadius, highest = here.MaxRadius - here.LowRadius;
                        Action<float[], float[]> line = (foot, top) =>
                        {
                            for (int n = 0; n < foot.Length; n++)
                            {
                                foot[n] = lowest + (highest - lowest) * (float)high.NextDouble();
                                top[n] = foot[n] + (highest - lowest) * 0.1f * (float)high.NextDouble();
                            }
                        };
                        line(held.Foot, held.Line);
                        foreach (GroundRecord.Square one in held.Squares)
                            line(one.Foot, one.Line);
                        GroundRecord.Show(here, GroundRecord.Generation);
                        GroundRecord.Send(device);
                        Constants(context, frameBuffer, extraBuffer, camera, camera + Vector3D.Cross(stands, Vector3D.Up), 70f, Asked, 1, 0);
                        GroundRecord.Picture shown = GroundRecord.Take();
                        var tall = new float[Asked];
                        int flattened = 0;
                        // (Ground more than ten kilometres over the average radius the game folds over, 30 to 70 km off: two heights are drawn at one
                        // place, and nobody can say which it was. These made-up planets have mountains of an eighth of their radius; the places are kept
                        // to within 8 km of the average radius, where it can be taken back.)
                        float least = Math.Max(lowest, shown.By.Radius - here.LowRadius - 8000f), most = Math.Min(highest, shown.By.Radius - here.LowRadius + 8000f);
                        for (int n = 0; n < Asked; n++)
                        {
                            tall[n] = least + (most - least) * (float)high.NextDouble();
                            Vector3D truly = planet.Sky.Centre + ways[n] * (here.LowRadius + tall[n]);
                            double flat = MathHelper.Clamp(((truly - camera).Length() - 30000.0) / 50000.0, 0.0, 0.8);
                            flattened += flat > 0.0 ? 1 : 0;
                            Vector3D drawn = truly + (planet.Sky.Centre + ways[n] * shown.By.Radius - truly) * flat;
                            places[n] = new Vector4((Vector3)(drawn - camera), 0f);
                        }

                        fixed (Vector4* from = places)
                            context.UpdateSubresource(new SharpDX.DataBox((IntPtr)from, Asked * 16, 0), ask, 0);
                        context.ClearState();
                        context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                        context.VertexShader.Set(vs);
                        context.PixelShader.Set(ps);
                        Bind(context, frameBuffer, extraBuffer);
                        context.PixelShader.SetShaderResource(0, askView);
                        context.Rasterizer.SetViewport(0, 0, Asked, 1);
                        context.OutputMerger.SetRenderTargets(answerTarget);
                        context.Draw(3, 0);
                        context.ClearState();
                        context.CopyResource(answer, copy);
                        box = context.MapSubresource(copy, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        Marshal.Copy(box.DataPointer, got, 0, got.Length);
                        context.UnmapSubresource(copy, 0);
                        float worstHigh = 0f, snowy = 0f;
                        int atHigh = 0;
                        for (int n = 0; n < Asked; n++)
                        {
                            Lying right = GroundRecord.At(shown, (Vector3)ways[n], tall[n]);
                            snowy += right.Snow > 0.02f && right.Snow < 0.98f ? 1f : 0f;
                            float off = Worst(right, new Vector3(got[n * 4], got[n * 4 + 1], got[n * 4 + 2]));
                            if (!(off <= worstHigh))
                            {
                                worstHigh = float.IsNaN(off) ? 1e9f : off;
                                atHigh = n;
                            }
                        }

                        GroundRecord.Give(shown);
                        held.Lined = false;
                        Judge(worstHigh < 2f / 255f, "and with the snow by height, at " + Asked + " places from " + N(least, "0") + " to " + N(most, "0") + " m over the low ground (" + N(snowy, "0") + " on an edge of the snow, " + flattened + " drawn flatter, as the game draws far ground): "
                            + N(worstHigh, "0.00000") + " out at most" + (worstHigh >= 2f / 255f ? " (at " + ways[atHigh] + ", " + N(tall[atHigh], "0") + " m)" : string.Empty));
                    }

                    // How long it takes the thread that draws to hand a new copy to the card, as it does after every pass.
                    var sends = new List<double>();
                    GroundRecord.Store store = Filled((x, y, way) => Chance(x, y));
                    for (int n = 0; n < 30; n++)
                    {
                        GroundRecord.Show(AskOn(store, Vector3.Up, store.Radius * 2.0), GroundRecord.Generation);
                        long began = Stopwatch.GetTimestamp();
                        GroundRecord.Send(device);
                        sends.Add(Ms(began));
                        context.Flush();
                    }

                    sends.Sort();
                    Say("  sending it to the card takes " + N(sends[sends.Count / 2], "0.00") + " ms of the thread that draws, after each pass (the longest " + N(sends[sends.Count - 1], "0.00") + ")");

                    if (ball != null)
                        Planets_(device, context, vs, ball, frameBuffer, extraBuffer, folder, lies, hardware);
                }
                finally
                {
                    Sky.TestRadius = keptRadius;
                    Sky.TestMountains = keptMountains;
                    context.ClearState();
                    GroundRecord.Release();
                }
            }
        }

        private static void Bind(DeviceContext context, Buffer frameBuffer, Buffer extraBuffer)
        {
            context.PixelShader.SetConstantBuffer(0, frameBuffer);
            context.PixelShader.SetConstantBuffer(ShelterFeed.ConstantSlot, extraBuffer);
            context.PixelShader.SetShaderResource(ShelterFeed.RecordSlot, GroundRecord.View);
            context.PixelShader.SetShaderResource(ShelterFeed.ComingSlot, GroundRecord.ComingKept);
            context.PixelShader.SetShaderResource(ShelterFeed.NearSlot, GroundRecord.NearView);
        }

        // Planets of three sizes with what the weather above left on their ground, from far out, from over a pole and from low
        // down at the edge of its snow, its dust and its wet ground; then the ground fault views; and whether each kind shows from orbit.
        private static void Planets_(Device device, DeviceContext context, VertexShader vs, byte[] ball, Buffer frameBuffer, Buffer extraBuffer, string folder, byte[] lies, bool hardware)
        {
            using (var ps = new PixelShader(device, ball))
            using (var shown = new Texture2D(device, Flat(Shot, ShotTall, Format.B8G8R8A8_UNorm, ResourceUsage.Default, BindFlags.RenderTarget)))
            using (var target = new RenderTargetView(device, shown))
            using (var copy = new Texture2D(device, Flat(Shot, ShotTall, Format.B8G8R8A8_UNorm, ResourceUsage.Staging, BindFlags.None)))
            {
                Func<Vector3D, Vector3D, float, int, byte[]> shoot = (camera, looksAt, lens, view) =>
                {
                    Constants(context, frameBuffer, extraBuffer, camera, looksAt, lens, Shot, ShotTall, view);
                    context.ClearState();
                    context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                    context.VertexShader.Set(vs);
                    context.PixelShader.Set(ps);
                    Bind(context, frameBuffer, extraBuffer);
                    context.Rasterizer.SetViewport(0, 0, Shot, ShotTall);
                    context.OutputMerger.SetRenderTargets(target);
                    context.Draw(3, 0);
                    context.ClearState();
                    context.CopyResource(shown, copy);
                    var picture = new byte[Shot * ShotTall * 4];
                    SharpDX.DataBox box = context.MapSubresource(copy, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                    for (int y = 0; y < ShotTall; y++)
                        Marshal.Copy(box.DataPointer + y * box.RowPitch, picture, y * Shot * 4, Shot * 4);
                    context.UnmapSubresource(copy, 0);
                    return picture;
                };

                // Each kind by itself over all of a planet, seen from orbit, against the planet bare: how bright, and how far from it in colour.
                Vector3D orbit = Vector3D.Normalize(new Vector3D(0.75, 0.42, 0.55));
                foreach (float radius in new[] { 10000f, 60000f, 1000000f })
                {
                    var looks = new List<byte[]>();
                    foreach (Vector3 held in new[] { Vector3.Zero, new Vector3(1f, 0f, 0f), new Vector3(0f, 1f, 0f), new Vector3(0f, 0f, 1f) })
                    {
                        GroundRecord.Reset();
                        GroundRecord.Release();
                        Sky.TestRadius = radius;
                        Sky.TestMountains = radius * 0.12f;
                        Planets.MadeUp();
                        Filled((x, y, way) => held);
                        GroundRecord.Send(device);
                        looks.Add(shoot(orbit * (radius * 3.4), Vector3D.Zero, 60f, 0));
                    }

                    double[] bright = new double[4], apart = new double[4];
                    for (int n = 0; n < 4; n++)
                    for (int at = 0; at < looks[0].Length; at += 4)
                    {
                        for (int c = 0; c < 3; c++)
                        {
                            bright[n] += looks[n][at + c];
                            apart[n] += Math.Abs(looks[n][at + c] - looks[0][at + c]);
                        }
                    }

                    Judge(bright[2] > bright[0] * 1.5 && bright[1] < bright[0] * 0.95 && apart[3] > bright[0] * 0.08, "all of a " + N(radius / 1000f, "#,0") + " km planet seen from orbit under each: snow " + N(bright[2] / bright[0], "0.00")
                        + " times as bright as bare ground, wet " + N(bright[1] / bright[0], "0.00") + ", dust " + N(bright[3] / bright[0], "0.00") + " and " + N(100.0 * apart[3] / bright[0], "0") + "% from it in colour");
                }

                var sheet = new List<KeyValuePair<string, Bitmap>>();
                foreach (float radius in new[] { 10000f, 60000f, 1000000f })
                {
                    Lay(device, radius, lies);
                    string size = N(radius / 1000f, "#,0") + " km, ";
                    sheet.Add(new KeyValuePair<string, Bitmap>(size + "from 3.4 radii out", Whole(shoot(orbit * (radius * 3.4), Vector3D.Zero, 60f, 0))));
                    sheet.Add(new KeyValuePair<string, Bitmap>(size + "over a pole", Whole(shoot(Vector3D.Normalize(new Vector3D(0.35, 0.9, 0.3)) * (radius * 2.2), Vector3D.Zero, 60f, 0))));
                    for (int kind = 1; kind >= -1; kind--)
                    {
                        Vector3D[] from = Edge(kind < 0 ? 2 : kind);
                        if (from == null)
                        {
                            sheet.Add(new KeyValuePair<string, Bitmap>(size + "no " + (kind == 1 ? "snow" : kind == 0 ? "wet ground" : "dust") + " where the sun is", new Bitmap(Shot, ShotTall, PixelFormat.Format32bppRgb)));
                            continue;
                        }

                        sheet.Add(new KeyValuePair<string, Bitmap>(size + (kind == 1 ? "the edge of the snow" : kind == 0 ? "wet ground" : "the edge of the dust") + ", from a fiftieth of a radius up", Whole(shoot(from[0] * radius, from[1] * radius, 65f, 0))));
                    }
                }

                Sheet(sheet, 5, Path.Combine(folder, "ground-planets.png"));

                sheet = new List<KeyValuePair<string, Bitmap>>();
                Lay(device, 60000f, lies);
                string[] says = { "as it is drawn", "1: the layer ran here", "2: which level, and its cells", "3: what is stored", "4: what took snow away", "5: what is coming down" };
                for (int view = 0; view <= 5; view++)
                    sheet.Add(new KeyValuePair<string, Bitmap>(says[view], Whole(shoot(orbit * 204000.0, Vector3D.Zero, 60f, view))));
                for (int kind = 1; kind >= 0; kind--)
                {
                    Vector3D[] from = Edge(kind);
                    for (int view = 0; view <= 5 && from != null; view++)
                        sheet.Add(new KeyValuePair<string, Bitmap>(says[view], Whole(shoot(from[0] * 60000.0, from[1] * 60000.0, 65f, view))));
                }

                Sheet(sheet, 6, Path.Combine(folder, "ground-views.png"));
                Say("  pictures: ground-planets.png, three sizes of planet with the same on their ground; ground-views.png, the fault views, from far out and from low down at the edge of the snow and over wet ground");

                // How long the card takes over a screen full of ground. (The whole picture: the made-up country itself is most of it, so it is the differences that say something.)
                int wide = hardware ? 1920 : Shot, tall = hardware ? 1080 : ShotTall;
                using (var big = new Texture2D(device, Flat(wide, tall, Format.B8G8R8A8_UNorm, ResourceUsage.Default, BindFlags.RenderTarget)))
                using (var bigTarget = new RenderTargetView(device, big))
                using (var steady = new Query(device, new QueryDescription { Type = QueryType.TimestampDisjoint }))
                using (var first = new Query(device, new QueryDescription { Type = QueryType.Timestamp }))
                using (var last = new Query(device, new QueryDescription { Type = QueryType.Timestamp }))
                {
                    Func<Vector3D, Vector3D, string> time = (camera, looksAt) =>
                    {
                        Constants(context, frameBuffer, extraBuffer, camera, looksAt, 75f, wide, tall, 0);
                        var took = new List<double>();
                        for (int n = 0; n < (hardware ? 60 : 5); n++)
                        {
                            context.ClearState();
                            context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                            context.VertexShader.Set(vs);
                            context.PixelShader.Set(ps);
                            Bind(context, frameBuffer, extraBuffer);
                            context.Rasterizer.SetViewport(0, 0, wide, tall);
                            context.OutputMerger.SetRenderTargets(bigTarget);
                            context.Begin(steady);
                            context.End(first);
                            for (int again = 0; again < 8; again++)
                                context.Draw(3, 0);
                            context.End(last);
                            context.End(steady);
                            context.ClearState();
                            QueryDataTimestampDisjoint clock;
                            while (!context.GetData(steady, out clock))
                                Thread.Sleep(1);
                            long began, ended;
                            while (!context.GetData(first, out began) | !context.GetData(last, out ended))
                                Thread.Sleep(1);
                            if (!clock.Disjoint)
                                took.Add((ended - began) * 1000.0 / clock.Frequency / 8.0);
                        }

                        took.Sort();
                        return took.Count == 0 ? "no steady clock" : N(took[took.Count / 2], "0.000") + " ms a picture of " + wide + " by " + tall;
                    };
                    Near_(device, shoot, time, folder);
                }
            }
        }

        // The finer squares, seen from over the ground: a snow shower that has gone by, with the planet's cells alone and with them;
        // the same while it falls; come back to from 40 km off; and snow that lies in patches with hard edges, walked up to.
        private static void Near_(Device device, Func<Vector3D, Vector3D, float, int, byte[]> shoot, Func<Vector3D, Vector3D, string> time, string folder)
        {
            var cost = new List<string>();
            Sky.TestRadius = 60000f;
            Sky.TestMountains = 7200f;
            Planets.MadeUp();
            Vector3 stands = Vector3.Normalize(new Vector3(0.5f, 0.22f, 0.7f));
            Vector3D low = (Vector3D)Beside(stands, 0.0, -700.0, 60000f) * 60900.0, high = (Vector3D)Beside(stands, -500.0, -2500.0, 60000f) * 63000.0;
            Vector3D track = (Vector3D)Beside(stands, 250.0, ShowerOff, 60000f) * 60000.0, country = (Vector3D)Beside(stands, 300.0, 1500.0, 60000f) * 60000.0;
            var sheet = new List<KeyValuePair<string, Bitmap>>();
            try
            {
                GroundRecord.Store store = null;
                foreach (bool near in new[] { false, true })
                {
                    store = Shower(stands, near, n => stands, 1f, out _, 1f);
                    GroundRecord.Send(device);
                    sheet.Add(new KeyValuePair<string, Bitmap>(near ? "a snow shower has gone by: with the finer squares" : "a snow shower has gone by: the planet's cells alone", Whole(shoot(low, track, 60f, 0))));
                    sheet.Add(new KeyValuePair<string, Bitmap>("the same from 3 km up", Whole(shoot(high, country, 60f, 0))));
                    sheet.Add(new KeyValuePair<string, Bitmap>("2: which level", Whole(shoot(high, country, 60f, 2))));
                }

                for (int n = 0; n <= 80; n++)
                    Pass(store, Beside(stands, 0.0, -1000.0 * (40 - Math.Abs(n - 40)), 60000f), true, 0.5f);
                GroundRecord.Send(device);
                sheet.Add(new KeyValuePair<string, Bitmap>("gone 40 km off and come back", Whole(shoot(low, track, 60f, 0))));
                foreach (bool near in new[] { false, true })
                {
                    Shower(stands, near, n => stands, 1f, out _, 1f, 0.0);
                    GroundRecord.Send(device);
                    int kept = WeatherState.GroundView;
                    WeatherState.GroundView = 5;
                    sheet.Add(new KeyValuePair<string, Bitmap>("5: what comes down, in the middle of it: " + (near ? "the finer squares" : "the planet's cells"), Whole(shoot(high, country, 60f, 5))));
                    WeatherState.GroundView = kept;
                }

                GroundRecord.Reset();
                Empty(1f);
                Sky.GroundFalls.Pretend = way => 0f;
                store = Bare();
                for (int y = 0; y < GroundRecord.Tall; y++)
                    for (int x = 0; x < GroundRecord.Wide; x++)
                        store.Snow[x + y * GroundRecord.Wide] = Chance(x / 3, y / 2).X < 0.5f ? 0f : 1f;
                foreach (bool near in new[] { false, true })
                {
                    Pass(store, stands, near, 0.5f);
                    GroundRecord.Send(device);
                    cost.Add("  the ground from two metres up, with what lies on it read " + (near ? "on the finer squares too" : "on the planet's cells alone") + ": " + time((Vector3D)stands * 60002.0, (Vector3D)Beside(stands, 0.0, 60.0, 60000f) * 60000.0));
                    sheet.Add(new KeyValuePair<string, Bitmap>("snow that ends from one cell to the next: " + (near ? "walked up to" : "as it lies"), Whole(shoot(high, country, 60f, 0))));
                }

                sheet.Add(new KeyValuePair<string, Bitmap>("2: which level", Whole(shoot(low, track, 60f, 2))));
            }
            finally
            {
                Sky.GroundFalls.Pretend = null;
                Conditions.Clear();
            }

            Sheet(sheet, 3, Path.Combine(folder, "ground-near.png"));
            foreach (string line in cost)
                Say(line);
            Say("  ground-near.png, the finer squares: a snow shower that has gone by, what comes down in the middle of it, and the levels");
        }

        // Where to look at something from: from low over the ground beside the place, in the light, where most changes over a
        // few cells of what lies there (0 wet, 1 snow, 2 dust), towards more of it. The camera and the place, in radii of the planet; null if there is next to none of it in the light.
        private static Vector3D[] Edge(int kind)
        {
            GroundRecord.Picture lies = GroundRecord.Take();
            try
            {
                var sun = Vector3.Normalize(new Vector3(0.55f, 0.35f, 0.62f));
                float most = -1f;
                Vector3 place = Vector3.Up, towards = Vector3.Right;
                const int Off = 5;
                for (int y = GroundRecord.Tall / 8; y < GroundRecord.Tall * 7 / 8; y++)
                for (int x = 0; x < GroundRecord.Wide; x++)
                {
                    Vector3 way = Conditions.Way(x, y);
                    float lit = Vector3.Dot(way, sun);
                    if (lit < 0.6f)
                        continue;
                    Func<int, int, float> held = (i, j) =>
                    {
                        int from = ((i + GroundRecord.Wide) % GroundRecord.Wide + j * GroundRecord.Wide) * 4;
                        return kind == 1 ? lies.Lies[from + 1] / 65535f : kind == 0 ? GroundRecord.WetOf(lies.Lies, from) : GroundRecord.DustOf(lies.Lies, from);
                    };
                    float east = held(x + Off, y) - held(x - Off, y), north = held(x, y - Off) - held(x, y + Off), much = Math.Abs(east) + Math.Abs(north) + held(x, y) * 0.5f;
                    if (much <= most)
                        continue;
                    most = much;
                    place = way;
                    towards = Conditions.Along(way, east, north);
                }

                if (most < 0.05f)
                    return null;
                towards = towards.LengthSquared() > 1e-8f ? Vector3.Normalize(towards) : Conditions.North(place);
                return new[] { (Vector3D)Vector3.Normalize(place - towards * 0.09f) * 1.02, (Vector3D)place };
            }
            finally
            {
                GroundRecord.Give(lies);
            }
        }

        private static Bitmap Whole(byte[] picture)
        {
            var made = new Bitmap(Shot, ShotTall, PixelFormat.Format32bppRgb);
            BitmapData into = made.LockBits(new System.Drawing.Rectangle(0, 0, Shot, ShotTall), ImageLockMode.WriteOnly, made.PixelFormat);
            for (int y = 0; y < ShotTall; y++)
                Marshal.Copy(picture, y * Shot * 4, into.Scan0 + y * into.Stride, Shot * 4);
            made.UnlockBits(into);
            return made;
        }

        // The planet made up at a size, with what the weather left on its ground, sent to the card.
        private static void Lay(Device device, float radius, byte[] lies)
        {
            GroundRecord.Reset();
            GroundRecord.Release();
            Sky.TestRadius = radius;
            Sky.TestMountains = radius * 0.12f;
            PlanetFrame planet = Planets.MadeUp();
            GroundRecord.Store store = GroundRecord.Unpack(lies, out _);
            GroundRecord.Ask ask = AskOn(store, Vector3.Up, radius * 3.0);
            ask.LowRadius = planet.LowGround;
            ask.Coming = true;
            GroundRecord.PassNow(ask);
            GroundRecord.Send(device);
        }

        private static void Sheet(List<KeyValuePair<string, Bitmap>> pictures, int across, string path)
        {
            using (var sheet = new Bitmap(Shot * across, ShotTall * ((pictures.Count + across - 1) / across), PixelFormat.Format32bppRgb))
            using (Graphics graphics = Graphics.FromImage(sheet))
            using (var font = new Font("Segoe UI", 11f))
            {
                for (int n = 0; n < pictures.Count; n++)
                {
                    int x = n % across * Shot, y = n / across * ShotTall;
                    graphics.DrawImage(pictures[n].Value, x, y, Shot, ShotTall);
                    graphics.DrawString(pictures[n].Key, font, Brushes.Black, x + 7, y + 5);
                    graphics.DrawString(pictures[n].Key, font, Brushes.White, x + 6, y + 4);
                    pictures[n].Value.Dispose();
                }

                sheet.Save(path, ImageFormat.Png);
            }
        }
    }

    // What the checks need of the record itself.
    internal static partial class GroundRecord
    {
        /// <summary>
        /// One pass, here and now. (By the weather's newest step as it stands, and not as it is eased into view by the
        /// computer's clock: so it comes out the same however fast the computer is.)
        /// </summary>
        internal static void PassNow(Ask ask)
        {
            using (ConditionsView view = Conditions.Take(Stopwatch.GetTimestamp() + 86400L * Stopwatch.Frequency))
            {
                Work(ask, view, _generation);
                Show(ask, _generation);
            }
        }

        internal static int Generation => _generation;

        /// <summary>How many places of the finer squares have been asked about so far.</summary>
        internal static long AskedFor => _looks != null ? _looks.AskedFor : 0L;

        /// <summary>How hard it is coming down under the first of the finer squares, rain and snow, on the average: on the planet's cells there, and on its own.</summary>
        internal static void TestRates(Store store, out double onCells, out double onSmall)
        {
            Looks looks = _looks;
            Square one = store.Squares[0];
            onCells = onSmall = 0.0;
            for (int j = 0; j < Square.Parents; j++)
                for (int i = 0; i < Square.Parents; i++)
                {
                    int at = CellOf(null, one.X / Square.Finer + i, one.Y / Square.Finer + j);
                    onCells += (looks.Rain[at] + looks.Snow[at]) / (Square.Parents * Square.Parents);
                }

            for (int at = 0; at < Square.Held; at++)
                onSmall += (looks.Near[0].Rain[at] + looks.Near[0].Snow[at]) / Square.Held;
        }

        /// <summary>How many metres up make it a degree colder, as the last pass found it on the planet of this store: for the check of the shader, which has had no pass.</summary>
        internal static void TestDegree(Store store, float degree)
        {
            Looks looks = _looks ?? (_looks = new Looks());
            looks.Key = store.Key;
            looks.Degree = degree;
        }

        /// <summary>The finer squares laid where the camera of an ask is, and nothing else done.</summary>
        internal static void LayNow(Ask ask) { Accompany(ask, _looks ?? (_looks = new Looks())); }

        /// <summary>For tools\fault-check.ps1: a pass as the game's update has one done, but on the made-up planet and at once, with rain set by hand. None if the part is stopped.</summary>
        public static void TestPass()
        {
            TestFall(false);
        }

        /// <summary>The same for tools\store-check.ps1, with rain or with snow.</summary>
        internal static void TestFall(bool snows)
        {
            if (Faults.Holds(Faults.GroundRecord))
                return;
            _player += Every / 60.0;
            _planet += Every / 60.0;
            Ask ask = TestAsk();
            ask.Hand = new ByHand { On = true, Falls = snows ? Materials.Snow : Materials.Rain, Strength = 0.5f };
            Pass(ask, Conditions.Take(), _generation);
        }

        private static Ask TestAsk()
        {
            PlanetFrame frame = Planets.Now.Sky != null ? Planets.Now : Planets.MadeUp();
            return AskFor(frame, frame.Sky.Centre + new Vector3D(0.0, frame.Sky.Radius + 2.0, 0.0));
        }

        /// <summary>For tools\store-check.ps1: the made-up planet is come to, as the first update on a real one does it. Says what is then on its ground.</summary>
        internal static string TestMeet()
        {
            TestAsk();
            return TestTaken();
        }

        // (The check of the hot reload has no world, and without one what lies on the ground is let go of at the next update:
        // what it put there itself is kept until the next copy has it.)
        private static bool _testHeld;

        /// <summary>For tools\hotreload-check.ps1: puts something on the ground of a made-up planet, for the next copy to take up, and says what it is.</summary>
        public static string TestHold()
        {
            var store = new Store { Key = 4242L, Radius = 61750f, Begun = true, Lined = true, Player = -0.31, Planet = -3.7 };
            var looks = new Looks { Key = store.Key, NearKey = store.Key, Round = 5 };
            var dice = new Random(7);
            Action<float[], float> fill = (field, most) =>
            {
                for (int at = 0; at < field.Length; at++)
                    field[at] = (float)dice.NextDouble() * most;
            };
            foreach (KeyValuePair<string, float[]> field in Kept(store))
                fill(field.Value, 1f);
            foreach (KeyValuePair<string, float[]> field in KeptLines(store))
                fill(field.Value, 3000f);
            foreach (float[] field in new[] { looks.Rain, looks.Snow, looks.Dust })
                fill(field, 1f);
            store.Squares = new[] { new Square(1) { X = 1020, Y = 300, There = true }, new Square(2) { X = 4200, Y = 1232, There = true } };
            foreach (Square one in store.Squares)
            {
                foreach (float[] field in new[] { one.Wet, one.Snow, one.Dust })
                    fill(field, 1f);
                fill(one.Foot, 3000f);
                fill(one.Line, 3000f);
                SquareLooks seen = Near(looks)[one.Level - 1];
                seen.There = true;
                seen.X = one.X;
                seen.Y = one.Y;
                fill(seen.Rain, 1f);
                fill(seen.Snow, 1f);
            }

            store.Seen = looks;         // (what was coming down goes with it)

            Stores[store.Key] = store;
            _testHeld = true;
            return TestTaken();
        }

        /// <summary>What there is on the ground of all the planets: how many, and a number that is different if anything of it is.</summary>
        public static string TestTaken()
        {
            if (Stores.Count == 0)
                return "nothing";
            ulong sum = 14695981039346656037UL;
            // (Packed at each store's own clocks: what lies there, and not how long it has been left since. That time goes on
            // while the part is stopped, as it should; the checks of saving and resuming look at it on their own.)
            foreach (Store store in Stores.Values)
                foreach (byte one in Pack(store, store.Player, store.Planet))
                    sum = (sum ^ one) * 1099511628211UL;
            return Stores.Count + " planet, state " + sum.ToString("X16");
        }
    }

    internal static unsafe partial class Sky
    {
        /// <summary>
        /// For the check: the sum the ground record asks (GroundFalls) against the one the rest of the plugin asks (FallsAt on
        /// the maps that are drawn), at places all over the made-up planet with the weather model's own maps. They are the same
        /// sum, and must give the same.
        /// </summary>
        internal static string TryGroundFalls(int places, out bool good)
        {
            good = false;
            WeatherMap.BuildNow(Cells);
            _rainKnown = true;
            if (_puffMaking == null)
                _puffMaking = Task.Run(() => MakePuff(PuffSide));
            byte[] puff = _puffMaking.Result;
            Resolved use = Resolved.Now;
            var falls = new GroundFalls();
            if (!falls.Take(use))
                return "the sky's maps could not be taken up";

            RainPlanet(out _, out float low);
            var dice = new Random(17);
            float worst = 0f, most = 0f;
            int raining = 0;
            for (int n = 0; n < places; n++)
            {
                double up = dice.NextDouble() * 2.0 - 1.0, round = dice.NextDouble() * Math.PI * 2.0, flat = Math.Sqrt(1.0 - up * up);
                var way = new Vector3((float)(flat * Math.Cos(round)), (float)up, (float)(flat * Math.Sin(round)));
                float u = (float)(Math.Atan2(way.Z, way.X) / (Math.PI * 2.0) + 0.5), v = (float)(0.5 - Math.Asin(MathHelper.Clamp(way.Y, -1f, 1f)) / Math.PI);
                float ground = low + LiftEased(u, v, 4).X * WeatherMap.GroundLift;
                float right = Sat(FallsAt(default(MapsDrawn), use, puff, way * ground, low, (float)_drift, out _, out _) * use.PrecipDensity), got = falls.On(way);
                worst = Math.Max(worst, Math.Abs(right - got));
                most = Math.Max(most, right);
                raining += right > 0.01f ? 1 : 0;
            }

            good = worst < 1e-3f && raining > 0;
            return "at " + places + " places the ground record is told what is drawn coming down there: " + worst.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture) + " out at most (it falls on "
                + (100f * raining / places).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "% of them, " + most.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " at the hardest)";
        }
    }
}
