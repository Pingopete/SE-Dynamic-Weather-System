using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    // Offline check of the indoor rain by distance (RainNear.cs, RainNearSearch.cs): tools\rain-near-check.ps1 runs it. The
    // buildings are made up here, their maps by the plugin's own flood; the search, the weighing, the easing and the mix of the
    // voices are the plugin's own.
    internal static class RainNearCheck
    {
        private static readonly CultureInfo C = CultureInfo.InvariantCulture;
        private static StringBuilder _said;
        private static void Say(string text) => _said.Append(text).Append('\n');
        private static void Judge(bool good, string what) => Say((good ? "  Passed " : "  FAULT ") + what);
        private static string N(double v, string f) => v.ToString(f, C);
        private static double Db(double power) => 10.0 * Math.Log10(Math.Max(power, 1e-12));

        private const float Cell = 2.5f, Frame = 1f / 60f;

        // A building of whole blocks. y is up.
        private sealed class House
        {
            public Vector3I Dims;
            public bool[] Solid;
            public byte[] Map;
            public Func<Vector3I, byte> Walls;

            public House(int x, int y, int z)
            {
                Dims = new Vector3I(x, y, z);
                Solid = new bool[x * y * z];
                Walls = c => Solid[At(c)] ? (byte)63 : (byte)0;
            }

            public int At(Vector3I c) => c.X + Dims.X * (c.Y + Dims.Y * c.Z);

            public House Box(int x0, int y0, int z0, int x1, int y1, int z1, bool solid = true)
            {
                for (int z = z0; z <= z1; z++)
                for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                    Solid[At(new Vector3I(x, y, z))] = solid;
                return this;
            }

            // The map as Scene makes it: what the outside air does not reach, and what has a block over it.
            public House Made()
            {
                var flood = new ShelterFlood();
                flood.Begin(Vector3I.Zero, Dims);
                flood.Step((a, b) => Solid[At(a)] || Solid[At(b)], 0);
                Map = flood.BuildResult(out _);
                for (int z = 0; z < Dims.Z; z++)
                for (int x = 0; x < Dims.X; x++)
                {
                    bool covered = false;
                    for (int y = Dims.Y - 1; y >= 0; y--)
                    {
                        int at = At(new Vector3I(x, y, z));
                        covered |= Solid[at];
                        if (covered && Map[at] != ShelterFlood.Sealed)
                            Map[at] = ShelterFlood.Covered;
                    }
                }
                return this;
            }

            public byte Is(Vector3I c) => Map[At(c)];
        }

        private struct Beat
        {
            public float Time, Open, Drum, Way, Gain, Cutoff, Lean, Local, Inside, Loops, Total;
            public int Where;
        }

        private static Vector3I CellOf(Vector3 at) => new Vector3I((int)Math.Round(at.X), (int)Math.Round(at.Y), (int)Math.Round(at.Z));

        // What a place comes to, standing still.
        private static RainNear.Place Stand(House house, Vector3 at, out RainNearSearch search)
        {
            search = new RainNearSearch();
            Vector3I cell = CellOf(at);
            search.Begin(house.Map, house.Dims, cell, Cell, 2, house.Is(cell) == ShelterFlood.Sealed, house.Walls);
            search.Step(0);
            search.Weigh(at, out float open, out float clear, out Vector3 towards, out float nearest);
            return new RainNear.Place { Open = open, Clear = clear, Towards = towards, Way = nearest, Drum = RainNear.Drumming(search.RoofUp, search.Decks) };
        }

        // The powers of the recordings, measured by Listen's reading of them.
        private static double _localPower = 1, _insidePower = 1;

        // A walk, sixty updates a second, the measure twelve times: as LocalWeatherSound does it, in even rain. path(t): cells. change(t): the building may be changed (true: it was).
        private static List<Beat> Walk(House house, float seconds, float dial, Func<float, Vector3> path, Vector3 right, Vector3 forward, Func<float, House, bool> change = null, float dull = 0f)
        {
            RainNear.Stop();
            var beats = new List<Beat>();
            var search = new RainNearSearch();
            bool ready = false;
            var last = new Vector3I(int.MinValue, 0, 0);
            float level = 0f, mix = 0f, lightNow = 0f, heavyNow = 0f;
            const float rate = 0.6f;
            int where = 0;
            var seen = new RainNear.Place();
            for (int n = 0; n * Frame < seconds; n++)
            {
                float t = n * Frame;
                Vector3 at = path(t);
                Vector3I cell = CellOf(at);
                if (change != null && change(t, house))
                {
                    search.Forget();
                    last = new Vector3I(int.MinValue, 0, 0);
                }
                if (n % 5 == 0)
                {
                    where = house.Is(cell) == 0 ? 1 : 2;
                    if (dial > 0f)
                    {
                        if (where == 1)
                            RainNear.Take(seen = RainNear.Place.Outside, dial);
                        else
                        {
                            if (cell != last && !search.Running)
                            {
                                search.Begin(house.Map, house.Dims, cell, Cell, 2, house.Is(cell) == ShelterFlood.Sealed, house.Walls);
                                last = cell;
                            }
                            if (ready)
                            {
                                search.Weigh(at, out float open, out float clear, out Vector3 towards, out float nearest);
                                RainNear.Take(seen = new RainNear.Place { Open = open, Clear = clear, Towards = towards, Way = nearest, Drum = RainNear.Drumming(search.RoofUp, search.Decks) }, dial);
                            }
                        }
                    }
                }
                if (search.Running && search.Step(Stopwatch.Frequency / 33000))
                    ready = true;
                RainNear.Step(Frame, right, forward, 1f);
                float air = LocalWeatherSoundLeaves(dull);
                LocalWeatherSound.RainMixTo(ref level, ref mix, rate, air, where, RainNear.Under, Frame, out float local, out float inside);
                if (RainNear.On)
                {
                    local *= RainNear.Gain;
                    inside *= RainNear.InPlaceOf(air);
                }
                // (The game's two loops, at 0.45 of the rain under cover as today: their sum as one power, by the sound guard's levels.)
                float share = where == 1 ? 1f : RainNear.On ? MathHelper.Lerp(0.45f, 1f, RainNear.Lands) : 0.45f;
                RainSound.Loudness(rate * share, 1f, out float light, out float heavy);
                float near = RainNear.On ? RainNear.Rest(RainNear.Gain, 1f - dull) : 1f;
                lightNow = n == 0 ? light * near : lightNow + (light * near - lightNow) * 0.04f;       // (RainSound.Loop.Follow)
                heavyNow = n == 0 ? heavy * near : heavyNow + (heavy * near - heavyNow) * 0.04f;
                beats.Add(new Beat
                {
                    Time = t, Where = where, Open = seen.Open, Drum = seen.Drum, Way = seen.Way, Gain = RainNear.Gain, Cutoff = RainNear.Cutoff, Lean = RainNear.Sides(0f, 0.3f), Local = local, Inside = inside,
                    Loops = (float)Math.Sqrt(Math.Pow(lightNow * SoundGuard.LightLevel, 2) + Math.Pow(heavyNow * SoundGuard.HeavyLevel, 2)) * 0.8f,
                    Total = (float)(local * local * _localPower + inside * inside * _insidePower)
                });
            }
            return beats;
        }

        private static float LocalWeatherSoundLeaves(float dull) => 1f - 0.7f * dull;

        // The most the two voices together change in a tenth of a second, after the first two seconds, decibels.
        private static double Jump(List<Beat> beats, Func<Beat, double> power, out float when)
        {
            double most = 0;
            when = 0f;
            for (int n = 126; n < beats.Count; n++)
            {
                double by = Math.Abs(Db(power(beats[n])) - Db(power(beats[n - 6])));
                if (by > most) { most = by; when = beats[n].Time; }
            }
            return most;
        }

        // ---- the buildings ---------------------------------------------------------------------------------------------------

        // A hangar 25 m wide, 10 m high and 40 m deep, its whole front (towards low z) open. The mouth is at z = 3.5.
        private static House Hangar() => new House(20, 12, 28).Box(3, 1, 4, 14, 6, 20).Box(4, 2, 4, 13, 5, 19, false).Made();
        private static Vector3 InHangar(float metres) => new Vector3(8.5f, 2.2f, 3.5f + metres / Cell);

        // A corridor one cell wide: 20 m in from its door at low z, then a bend to the right (+x) and 15 m on.
        private static House Corridor()
        {
            House h = new House(24, 8, 24).Box(3, 1, 4, 16, 4, 14);
            h.Box(4, 2, 4, 4, 3, 12, false).Box(4, 2, 12, 11, 3, 12, false);
            return h.Made();
        }

        private static House SealedRoom() => new House(16, 9, 16).Box(3, 1, 3, 12, 6, 12).Box(4, 2, 4, 11, 5, 11, false).Made();

        // A roof 20 m square on posts, 7.5 m up, on a floor.
        private static House Posts()
        {
            House h = new House(18, 10, 18).Box(2, 1, 2, 15, 1, 15).Box(5, 5, 5, 12, 5, 12);
            foreach (int x in new[] { 5, 12 })
                foreach (int z in new[] { 5, 12 })
                    h.Box(x, 2, z, x, 4, z);
            return h.Made();
        }

        // A room 25 m long with a door at either end (low x and high x), one cell each.
        private static House TwoDoors() => new House(20, 9, 14).Box(3, 1, 3, 14, 5, 9).Box(4, 2, 4, 13, 4, 8, false).Box(3, 2, 6, 3, 2, 6, false).Box(14, 2, 6, 14, 2, 6, false).Made();

        // Closed with one door in the low-x wall; it opens at a moment.
        private static House OneDoor(bool open)
        {
            House h = new House(16, 9, 14).Box(3, 1, 3, 11, 5, 9).Box(4, 2, 4, 10, 4, 8, false);
            if (open)
                h.Box(3, 2, 6, 3, 3, 6, false);
            return h.Made();
        }

        public static string Run(string folder)
        {
            _said = new StringBuilder();
            float volume = WeatherState.LocalRainVolume, inside = WeatherState.InteriorRainVolume;
            try
            {
                Directory.CreateDirectory(folder);
                WeatherState.LocalRainVolume = WeatherState.InteriorRainVolume = 1f;
                Recordings();
                Places();
                Nothing();
                Walks(folder);
                Rsp();
                Cave();
                Cost();
                Listen(folder);
            }
            catch (Exception ex) { Say("  FAULT " + ex); }
            finally
            {
                RainNear.Stop();
                WeatherState.LocalRainVolume = volume;
                WeatherState.InteriorRainVolume = inside;
            }
            return _said.ToString();
        }

        private static byte[] Bytes(SharpDX.DataStream data)
        {
            using (data)
            {
                var all = new byte[data.Length];
                data.Position = 0;
                data.Read(all, 0, all.Length);
                return all;
            }
        }

        private static double Power(byte[] loop)
        {
            double sum = 0;
            for (int n = 0; n < loop.Length; n += 2)
            {
                double v = BitConverter.ToInt16(loop, n) / 32768.0;
                sum += v * v;
            }
            return sum / (loop.Length / 2);
        }

        private static byte[] _rain, _dry;

        private static void Recordings()
        {
            _rain = Bytes(LocalWeatherSound.Recording());
            _dry = Bytes(LocalWeatherSound.InteriorDryRecording());
            _localPower = Power(_rain);
            _insidePower = Power(_dry);
            Say("The recordings, mean level: local rain " + N(Db(_localPower), "0.0") + " dB, interior (dry) " + N(Db(_insidePower), "0.0") + " dB of full scale.");
        }

        private static void Tell(string name, RainNear.Place p, RainNearSearch s)
        {
            double all = Math.Min(p.Open + p.Drum, 1f), db = Math.Max(Db(all), RainNear.LeastDb);
            double clear = p.Open + p.Drum > 0 ? (p.Open * p.Clear + p.Drum * RainNear.DrumClear) / (p.Open + p.Drum) : 0;
            Say("  " + name.PadRight(44) + " open " + N(p.Open, "0.000") + "  way " + N(p.Way, "0.0").PadLeft(4) + " m  roof " + N(p.Drum, "0.000") + "  = " + N(db, "0.0").PadLeft(5) + " dB, "
                + N(RainNear.Dullest * Math.Pow(RainNear.Clearest / RainNear.Dullest, clear), "0").PadLeft(4) + " Hz, from (" + N(p.Towards.X, "0.00") + ", " + N(p.Towards.Y, "0.00") + ", " + N(p.Towards.Z, "0.00") + ")  [" + s.Cells + " cells, " + s.Faces + " pieces]");
        }

        private static void Places()
        {
            Say("Standing still, slider 1 (x right, y up, z in from the mouth):");
            House hangar = Hangar();
            var opens = new List<float>();
            foreach (float m in new[] { 0.3f, 2f, 5f, 10f, 25f, 37f })
            {
                RainNear.Place p = Stand(hangar, InHangar(m), out RainNearSearch s);
                Tell("hangar 25 x 10 m, " + N(m, "0.#") + " m in", p, s);
                opens.Add(p.Open);
                Judge(m > 30f ? p.Open < 0.03f : p.Towards.Z < -0.3f && Math.Abs(p.Towards.X) < 0.1f, m > 30f ? "  as good as nothing of the mouth left" : "  heard from the mouth");
                if (m == 10f)
                {
                    // The true solid angle of the mouth from there, with the echo's share for the mean way of 13 m or so.
                    double mouth = 0;
                    foreach (int sx in new[] { -1, 1 }) foreach (int sy in new[] { -1, 1 })
                    {
                        double a = 12.5, b = sy < 0 ? 2.2 * Cell - 1.5 * Cell : 5.5 * Cell - 2.2 * Cell;
                        mouth += Math.Atan(a * b / (10 * Math.Sqrt(a * a + b * b + 100)));
                    }
                    Judge(p.Open / (mouth / (2 * Math.PI)) > 1.4 && p.Open / (mouth / (2 * Math.PI)) < 1.8, "  against the mouth's true solid angle " + N(p.Open / (mouth / (2 * Math.PI)), "0.00") + " times (the echo's share there is 1.5 to 1.75)");
                }
            }
            bool falls = true;
            for (int n = 1; n < opens.Count; n++) falls &= opens[n] < opens[n - 1];
            Judge(falls && opens[0] > 0.9f, "loudest in the mouth, less with every metre in");

            House bend = Corridor();
            RainNear.Place before = Stand(bend, new Vector3(4, 2.2f, 10), out RainNearSearch s1), after = Stand(bend, new Vector3(6, 2.2f, 12), out RainNearSearch s2);
            Tell("corridor, 16 m in, the door in sight", before, s1);
            Tell("corridor, 5 m on round the bend", after, s2);
            Judge(before.Towards.Z < -0.9f && after.Towards.X < -0.8f && after.Open < before.Open * 0.6f && after.Clear < before.Clear * 0.7f, "round the bend: quieter, duller, and from the bend, not from the door through the wall");

            RainNear.Place shut = Stand(SealedRoom(), new Vector3(7.5f, 2.2f, 7.5f), out RainNearSearch s3);
            Tell("sealed room", shut, s3);
            Judge(shut.Open == 0f && shut.Drum > 0f && shut.Drum < 0.1f, "sealed: only the roof");

            RainNear.Place posts = Stand(Posts(), new Vector3(8.5f, 2.2f, 8.5f), out RainNearSearch s4), edge = Stand(Posts(), new Vector3(12.3f, 2.2f, 8.5f), out RainNearSearch s5);
            Tell("roof on posts, in the middle", posts, s4);
            Tell("roof on posts, 0.5 m from the +x edge", edge, s5);
            Judge(Math.Abs(posts.Towards.X) + Math.Abs(posts.Towards.Z) < 0.05f && posts.Open > 0.4f && edge.Towards.X > 0.2f && edge.Open > posts.Open, "open all round: no side in the middle, its own side at the edge");

            House doors = TwoDoors();
            RainNear.Place mid = Stand(doors, new Vector3(8.5f, 2.2f, 6), out RainNearSearch s6), one = Stand(doors, new Vector3(4.6f, 2.2f, 6), out RainNearSearch s7);
            Tell("two doors, midway", mid, s6);
            Tell("two doors, 4 m from the one at low x", one, s7);
            Judge(mid.Towards.Length() < 0.15f && one.Towards.X < -0.6f, "midway neither door pulls, near one of them it does");
        }

        private static void Nothing()
        {
            Say("Slider at 0:");
            House hangar = Hangar();
            Func<float, Vector3> path = t => InHangar(MathHelper.Clamp(20f - 2f * t, -5f, 20f));
            List<Beat> off = Walk(hangar, 14f, 0f, path, Vector3.Right, Vector3.Forward, null, 0.6f);
            float level = 0f, mix = 0f;
            bool same = true;
            foreach (Beat b in off)
            {
                LocalWeatherSound.RainMix(ref level, ref mix, 0.6f, LocalWeatherSoundLeaves(0.6f), b.Where, Frame, out float local, out float inside);
                same &= local == b.Local && inside == b.Inside && b.Cutoff == 0f && b.Lean == 0f && b.Gain == 1f;
            }
            Judge(same && RainNear.Under == 1f && RainNear.Sides(0.123f, 0.3f) == 0.123f, "every gain, side and low-pass is today's, bit for bit, all along a walk out of a hangar");
            RainNear.Take(RainNear.Place.Outside, float.NaN);
            Judge(!RainNear.On, "a setting that is not a number is 0");
        }

        private static void Walks(string folder)
        {
            Say("Walks at 1.4 m/s unless said, slider 1 (the two voices of our own together against the interior rain of today; the most they change in a tenth of a second):");
            double today = Math.Pow(LocalWeatherSound.RainGain(0.6f, 1f, true), 2) * _insidePower;
            var text = new StringBuilder("walk,time s,out (1) or under cover (2),way m,open,roof,interior dB,low-pass Hz,side,local voice gain,interior voice gain,game loops level,together dB against today's interior\r\n");
            House hangar = Hangar(), bend = Corridor(), posts = Posts(), doors = TwoDoors(), room = SealedRoom(), wall = OneDoor(false), opened = OneDoor(true);
            void One(string name, House house, float seconds, Func<float, Vector3> path, Vector3 right, Vector3 forward, Func<float, House, bool> change = null, float dial = 1f)
            {
                List<Beat> now = Walk(house, seconds, dial, path, right, forward, change), was = null;
                double jump = Jump(now, b => b.Total, out float when), inside = Jump(now, b => Math.Pow(b.Gain, 2), out _), loops = Jump(now, b => b.Loops * b.Loops, out _);
                double low = 99, high = -99, left = 0, rights = 0;
                for (int n = 120; n < now.Count; n++)
                {
                    double db = Db(now[n].Total / today);
                    low = Math.Min(low, db); high = Math.Max(high, db);
                    left = Math.Min(left, now[n].Lean); rights = Math.Max(rights, now[n].Lean);
                }
                Say("  " + name.PadRight(44) + " " + N(low, "0.0") + " to " + N(high, "+0.0;-0.0") + " dB, side " + N(left, "0.00") + " to " + N(rights, "+0.00") + ", at most " + N(jump, "0.00") + " dB in 0.1 s (at " + N(when, "0.0") + " s); interior alone " + N(inside, "0.00") + ", loops " + N(loops, "0.00"));
                if (change == null && path(0f) != path(seconds))
                {
                    was = Walk(house, seconds, 0f, path, right, forward);
                    Say("    (today the same walk: at most " + N(Jump(was, b => b.Total, out _), "0.00") + " dB in 0.1 s, the game's loops " + N(Jump(was, b => b.Loops * b.Loops, out _), "0.00") + ")");
                }
                Judge(jump <= 1.0, name + ": no jump over 1 dB in a tenth of a second");
                for (int n = 0; n < now.Count; n += 12)
                {
                    Beat b = now[n];
                    text.Append(name.Replace(',', ';')).Append(',').Append(N(b.Time, "0.0")).Append(',').Append(b.Where).Append(',').Append(N(b.Way, "0.0")).Append(',').Append(N(b.Open, "0.000")).Append(',').Append(N(b.Drum, "0.000")).Append(',')
                        .Append(N(Db(b.Gain * b.Gain), "0.0")).Append(',').Append(N(b.Cutoff, "0")).Append(',').Append(N(b.Lean, "0.00")).Append(',').Append(N(b.Local, "0.0000")).Append(',').Append(N(b.Inside, "0.0000")).Append(',').Append(N(b.Loops, "0.0000")).Append(',').Append(N(Db(b.Total / today), "0.0")).Append("\r\n");
                }
            }
            Vector3 r = Vector3.Right, f = Vector3.Forward;     // (forward is towards low z: to the mouth)
            One("out of the hangar from 30 m", hangar, 26f, t => InHangar(Math.Max(30f - 1.4f * t, -5f)), r, f);
            One("into the hangar, running at 6 m/s", hangar, 10f, t => InHangar(MathHelper.Clamp(-14f + 6f * t, -5f, 35f)), -r, -f);
            One("across the hangar at 10 m, looking in", hangar, 18f, t => InHangar(10f) + new Vector3((-11f + 1.25f * Math.Min(t, 17f)) / Cell, 0, 0), -r, -f);
            One("the corridor, in and round the bend", bend, 28f, t =>
            {
                float gone = -4f + 1.4f * t, first = 8.5f * Cell;
                return gone < first ? new Vector3(4, 2.2f, 3.5f + gone / Cell) : new Vector3(4 + Math.Min((gone - first) / Cell, 6f), 2.2f, 12);
            }, r, f);
            One("in the sealed room", room, 10f, t => new Vector3(5 + 0.4f * t, 2.2f, 7.5f), r, f);
            One("under the roof on posts, across", posts, 26f, t => new Vector3(2.5f + 1.4f * t / Cell * 0.9f, 2.2f, 8.5f), r, f);
            One("through the room with two doors", doors, 30f, t => new Vector3(1f + 1.4f * t / Cell, 2.2f, 6), r, f);
            int state = 0;
            House changes = OneDoor(false);
            One("a door opens at 5 s, 10 m off", changes, 14f, t => new Vector3(7.5f, 2.2f, 6), r, f, (t, house) =>
            {
                if (t < 5f || state != 0)
                    return false;
                state = 1;
                house.Solid = opened.Solid;
                house.Map = opened.Map;
                return true;
            });
            One("out of the hangar, slider 2", hangar, 26f, t => InHangar(Math.Max(30f - 1.4f * t, -5f)), r, f, null, 2f);
            GC.KeepAlive(wall);
            File.WriteAllText(Path.Combine(folder, "rain-near-walks.csv"), text.ToString());
        }

        private static void Rsp()
        {
            Say("With Realistic Sound Plus turning our level down by its own muffling as well (the interior voice alone against no RSP and slider 0, dB; RSP's share 1 - 0.7 x muffling):");
            House hangar = Hangar();
            bool once = true, off = true;
            foreach (float[] at in new[] { new[] { 2f, 0.3f }, new[] { 10f, 0.6f }, new[] { 25f, 0.85f } })
            {
                RainNear.Place p = Stand(hangar, InHangar(at[0]), out _);
                RainNear.Stop();
                RainNear.Take(p, 1f);
                RainNear.Step(1f, Vector3.Right, Vector3.Forward, 1f);
                float rsp = LocalWeatherSoundLeaves(at[1]), ours = RainNear.Gain, both = rsp * RainNear.InPlaceOf(rsp), loops = (1f - at[1]) * RainNear.Rest(ours, 1f - at[1]);
                once &= Math.Abs(both - ours) < 1e-5f && Math.Abs(loops - Math.Min(1f - at[1], ours)) < 1e-5f;
                RainNear.Take(p, 1e-4f);
                RainNear.Step(1f, Vector3.Right, Vector3.Forward, 1f);
                off &= Math.Abs(rsp * RainNear.InPlaceOf(rsp) - rsp) < 0.001f;
                Say("  " + N(at[0], "0") + " m in, muffling taken as " + N(at[1], "0.00") + ":  without RSP " + N(2 * Db(ours) , "0.0") + ";  with RSP today " + N(2 * Db(rsp), "0.0") + ", with the slider at 1 " + N(2 * Db(both), "0.0") + " (twice over it would be " + N(2 * Db(rsp * ours), "0.0") + "); the game's loops, RSP's own (1 - muffling): today " + N(2 * Db(1f - at[1]), "0.0") + ", at 1 " + N(2 * Db(loops), "0.0"));
            }
            Judge(once && off, "the interior voice goes by ours alone at slider 1, the game's loops by the lower of the two; near 0 the slider begins at today's");
        }

        private static void Cave()
        {
            Say("By the way in, where there is no map (a mouth taken for " + N(RainNear.Mouth, "0") + " square metres):");
            var line = new StringBuilder("  ");
            float last = 9f;
            bool falls = true;
            foreach (float m in new[] { 0f, 1f, 2f, 5f, 10f, 20f, 40f })
            {
                float open = RainNear.TrailOpen(m, 0, out _);
                falls &= open < last;
                last = open;
                line.Append(N(m, "0")).Append(" m ").Append(N(Db(open), "0.0")).Append(" dB, round a corner ").Append(N(Db(RainNear.TrailOpen(m, 1, out _)), "0.0")).Append(";  ");
            }
            Say(line.ToString());
            Judge(falls && RainNear.TrailOpen(0f, 0, out _) == 1f, "one in the mouth, and less with every metre");
        }

        private static void Cost()
        {
            Say("What it costs on the processor (this check's own building in place of the game's blocks):");
            // A base of 100 x 60 x 100 cells: halls 24 cells square and 12 high side by side with wide gates between them, open on one side: as much air within reach as there can be.
            var home = new House(100, 60, 100);
            home.Box(1, 1, 1, 98, 58, 98);
            for (int y = 2; y < 57; y += 14)
                for (int x = 2; x < 97; x += 25)
                    for (int z = 1; z < 97; z += 25)
                    {
                        home.Box(x, y, z, Math.Min(x + 23, 97), Math.Min(y + 12, 57), Math.Min(z + 23, 98), false);
                        home.Box(x + 8, y, z, x + 15, y + 6, Math.Min(z + 25, 98), false);
                    }
            home.Made();
            var search = new RainNearSearch();
            Vector3 at = new Vector3(14.2f, 18.3f, 12.4f);
            Vector3I cell = CellOf(at);
            void Begin(bool forget)
            {
                if (forget) search.Forget();
                search.Begin(home.Map, home.Dims, cell, Cell, 2, false, home.Walls);
            }
            for (int n = 0; n < 200; n++) { Begin(n % 2 == 0); search.Step(0); search.Weigh(at, out _, out _, out _, out _); }
            double fresh = 1e9, kept = 1e9, weigh = 1e9;
            var watch = new Stopwatch();
            for (int n = 0; n < 60; n++)
            {
                Begin(true); watch.Restart(); search.Step(0); fresh = Math.Min(fresh, watch.Elapsed.TotalMilliseconds);
                Begin(false); watch.Restart(); search.Step(0); kept = Math.Min(kept, watch.Elapsed.TotalMilliseconds);
                watch.Restart();
                for (int k = 0; k < 20; k++) search.Weigh(at, out _, out _, out _, out _);
                weigh = Math.Min(weigh, watch.Elapsed.TotalMilliseconds / 20);
            }
            Say("  a whole search " + N(fresh, "0.000") + " ms with no walls known, " + N(kept, "0.000") + " ms with them kept; " + search.Cells + " cells, " + search.Faces + " pieces; weighing them " + N(weigh * 1000, "0.0") + " us, twelve times a second.");

            long budget = Stopwatch.Frequency / 33000, made = GC.GetAllocatedBytesForCurrentThread();
            var slices = new List<double>(100000);
            made = GC.GetAllocatedBytesForCurrentThread();
            int updates = 0;
            for (int n = 0; n < 40; n++)
            {
                Begin(true);
                bool done = false;
                while (!done)
                {
                    watch.Restart();
                    done = search.Step(budget);
                    slices.Add(watch.Elapsed.TotalMilliseconds);
                    updates++;
                }
                search.Weigh(at, out _, out _, out _, out _);
                RainNear.Take(RainNear.Place.Outside, 1f);
                RainNear.Step(Frame, Vector3.Right, Vector3.Forward, 1f);
            }
            made = GC.GetAllocatedBytesForCurrentThread() - made;
            slices.Sort();
            Say("  in slices of 0.03 ms: " + N(updates / 40.0, "0") + " updates to a search (" + N(updates / 40.0 / 60.0, "0.00") + " s); half of the slices under " + N(slices[slices.Count / 2], "0.000") + " ms, 99 of 100 under " + N(slices[slices.Count * 99 / 100], "0.000") + ", the longest " + N(slices[slices.Count - 1], "0.000") + " (other work on the machine in it).");
            Judge(slices[slices.Count * 99 / 100] < 0.05, "under 0.05 ms at an update");
            Judge(updates / 40.0 / 60.0 < 1.0, "a search is through within a second");
            Judge(made == 0, "no memory made (" + made + " bytes in " + updates + " updates)");
        }

        // ---- to listen to ---------------------------------------------------------------------------------------------------

        private static void Listen(string folder)
        {
            Func<float, Vector3> path = t => InHangar(MathHelper.Clamp(30f - 1.4f * (t - 2f), -6f, 30f));
            // (Looking along the wall to the left of the mouth: the mouth is on the right.)
            List<Beat> now = Walk(Hangar(), 30f, 1f, path, -Vector3.UnitZ, -Vector3.UnitX), was = Walk(Hangar(), 30f, 0f, path, -Vector3.UnitZ, -Vector3.UnitX);
            Say("To listen to, in " + folder + ": hangar-walk-new.wav and hangar-walk-today.wav, 30 s, from 30 m inside to 6 m outside at 1.4 m/s, the mouth on the right; the two voices of our own alone, no gusts, no game loops, no RSP, slider 1 and 0. Peaks " + N(Wave(Path.Combine(folder, "hangar-walk-new.wav"), now), "0.00") + " and " + N(Wave(Path.Combine(folder, "hangar-walk-today.wav"), was), "0.00") + " of full scale.");
            for (int n = 0; n < now.Count; n += 180)
                Say("    " + N(now[n].Time, "0").PadLeft(2) + " s, " + N((path(now[n].Time).Z - 3.5f) * Cell, "0.0").PadLeft(5) + " m in: interior " + N(now[n].Inside, "0.000") + " (today " + N(was[n].Inside, "0.000") + "), local " + N(now[n].Local, "0.000") + " (" + N(was[n].Local, "0.000") + "), game loops " + N(now[n].Loops, "0.000") + " (" + N(was[n].Loops, "0.000") + "), " + N(now[n].Cutoff, "0") + " Hz, side " + N(now[n].Lean, "+0.00;-0.00;0"));
        }

        private static double Wave(string file, List<Beat> beats)
        {
            const int rate = LocalWeatherSound.Rate;
            const float loud = 2f;
            int frames = beats.Count * rate / 60;
            var low = new float[2];
            var band = new float[2];
            double peak = 0;
            using (var writer = new BinaryWriter(File.Create(file)))
            {
                writer.Write(Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(36 + frames * 4);
                writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)2);
                writer.Write(rate);
                writer.Write(rate * 4);
                writer.Write((short)4);
                writer.Write((short)16);
                writer.Write(Encoding.ASCII.GetBytes("data"));
                writer.Write(frames * 4);
                for (int n = 0; n < frames; n++)
                {
                    float at = n * 60f / rate, part = at - (int)at;
                    Beat a = beats[(int)at], b = beats[Math.Min((int)at + 1, beats.Count - 1)];
                    float f = a.Cutoff > 0f ? SoundGuard.Frequency(a.Cutoff, rate) : 1f, q = LocalWeatherSound.InsideOneOverQ(f);
                    float local = MathHelper.Lerp(a.Local, b.Local, part), inside = MathHelper.Lerp(a.Inside, b.Inside, part);
                    RainSides.Gains(MathHelper.Lerp(a.Lean, b.Lean, part), out float left, out float right);
                    for (int side = 0; side < 2; side++)
                    {
                        float x = BitConverter.ToInt16(_dry, (int)((n * 4L + side * 2) % _dry.Length)) / 32768f;
                        low[side] += f * band[side];
                        band[side] += f * (x - low[side] - q * band[side]);
                        float y = (low[side] * inside + BitConverter.ToInt16(_rain, (int)((n * 4L + side * 2) % _rain.Length)) / 32768f * local) * (side == 0 ? left : right) * loud;
                        peak = Math.Max(peak, Math.Abs(y));
                        writer.Write((short)MathHelper.Clamp(y * 32767f, -32767f, 32767f));
                    }
                }
            }
            return peak;
        }
    }
}
