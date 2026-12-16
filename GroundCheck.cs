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
    internal static unsafe class GroundCheck
    {
        private static List<string> _said;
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
                    Rule();
                    ByHand();
                    Reading();
                    byte[] lies = Weather(folder);
                    Falls();
                    Card(stub, overlay, folder, hardware, lies);
                }
                catch (Exception ex)
                {
                    Judge(false, "the check itself stopped: " + ex);
                }
                finally
                {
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
                Store = store, Player = store.Player, Planet = store.Planet, Camera = camera, Far = far, LowRadius = frame.LowGround, MaxRadius = frame.Sky.MaxRadius,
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

            // And back on the planet as it was left, for the pictures.
            GroundRecord.Ask shown = AskOn(store, Vector3.Up, store.Radius * 2.0);
            shown.Coming = true;
            GroundRecord.PassNow(shown);
            GroundRecord.Picture lies = GroundRecord.Take();
            try
            {
                if (!string.IsNullOrEmpty(folder))
                {
                    Save(Map(lies.Bytes), Path.Combine(folder, "ground-map.png"));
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

        // The record laid out flat: snow white, wet blue, dust orange, on dark grey.
        private static Bitmap Map(byte[] held)
        {
            var map = new Bitmap(GroundRecord.Wide * 2, GroundRecord.Tall * 2, PixelFormat.Format32bppRgb);
            for (int y = 0; y < map.Height; y++)
            for (int x = 0; x < map.Width; x++)
            {
                int at = (x / 2 + y / 2 * GroundRecord.Wide) * 4;
                float wet = held[at] / 255f, snow = held[at + 1] / 255f, dust = held[at + 2] / 255f;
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
                        off = Math.Max(off, Math.Abs((lies.Coming[at * 4] + lies.Coming[at * 4 + 1]) / 255.0 - right));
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
                        Filled((x, y, way) => Chance(x, y));
                        GroundRecord.Send(device);

                        // (A camera standing on the ground; half of the places within two cells of it, half anywhere on the planet, with the poles and the date line among them.)
                        Vector3D stands = Vector3D.Normalize(new Vector3D(-0.83, 0.31, 0.002)), camera = planet.Sky.Centre + stands * (radius + 2.0);
                        Vector3D[] ways = Ways(Asked, 9);
                        var dice = new Random(3);
                        double cell = Math.PI / GroundRecord.Tall;
                        for (int n = Asked / 2; n < Asked; n++)
                            ways[n] = Vector3D.Normalize(stands + (RandomWay(dice) * cell * 2.0));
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
                        Planets_(device, context, vs, ball, frameBuffer, extraBuffer, folder, lies);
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
        }

        // Planets of three sizes with what the weather above left on their ground, from far out, from over a pole and from low
        // down at the edge of its snow, its dust and its wet ground; then the ground fault views; and whether each kind shows from orbit.
        private static void Planets_(Device device, DeviceContext context, VertexShader vs, byte[] ball, Buffer frameBuffer, Buffer extraBuffer, string folder, byte[] lies)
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
                string[] says = { "as it is drawn", "1: the layer ran here", "2: the planet level, and its cells", "3: what is stored", "4: what took snow away", "5: what is coming down" };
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
            }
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
                    Func<int, int, float> held = (i, j) => lies.Bytes[((i + GroundRecord.Wide) % GroundRecord.Wide + j * GroundRecord.Wide) * 4 + kind] / 255f;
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
            Pass(ask, _generation);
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
            var store = new Store { Key = 4242L, Radius = 61750f, Begun = true };
            var dice = new Random(7);
            foreach (KeyValuePair<string, float[]> field in Kept(store))
                for (int at = 0; at < Cells; at++)
                    field.Value[at] = (float)dice.NextDouble();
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
            foreach (Store store in Stores.Values)
                foreach (byte one in Pack(store))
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
