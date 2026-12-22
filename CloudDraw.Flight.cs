using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    internal static unsafe partial class Sky
    {
        // Moving pictures as the game makes them (tools\near-far-flight-check.ps1). All off as they stand.
        //   TestFlight        over 0: the camera goes by one of the flights below (1 to 7) in place of TestMove, TestSide and TestPan, for TestFlicker frames. The game moves the camera sixty times a second and the
        //                     card draws at a pace of its own (VRage.Render: MyUpdateData.GetRenderFrame gives the newest update there is, the same one twice if no new one has come): so from one picture to the
        //                     next the camera goes no step, or one, or two, and the time between two pictures is not even either. Here too, by a fixed rule, the same in every run.
        //   TestFlightPace    pictures a second, on the average.  TestFlightRough  how uneven the time between two of them is (0.2: a fifth of it either way).
        //   TestFlightSeen    1: what is seen is also written to <name>.seen, a mean of the light for each 4 x 4 pixels of every picture, for FlightCompare.
        //   TestKeepFrom, TestKeepTo   with TestKeep: only these pictures are saved.
        // The weather's clock goes on with the flight's own time if TestClockRate is over 0.
        public static float TestFlight = 0f, TestFlightPace = 57f, TestFlightRough = 0.2f, TestFlightSeen = 0f, TestKeepFrom = 0f, TestKeepTo = 1e6f;

        /// <summary>The flights of TestFlight, by number.</summary>
        internal static readonly string[] FlightNames = { "", "start, fly, stop", "walk and look round", "jetpack", "a jump to another place", "standing still", "steady at 100 m/s" };

        /// <summary>One picture of a flight: how far the camera has gone (to the right, up, ahead over the ground; metres), how far it has turned (degrees), and when it is.</summary>
        private struct FlightMoment
        {
            public double Right, Up, Ahead, Turned, Time, Passed;
        }

        // How fast the camera goes at a moment of a flight: to the right, up and ahead (m/s), and how fast it turns (degrees a second).
        private static void FlightSpeed(int flight, double t, out double right, out double up, out double ahead, out double turn)
        {
            right = up = ahead = turn = 0.0;
            switch (flight)
            {
                case 1:     // a ship: at rest, up to 100 m/s in two seconds, a little on, and stopped in one; at rest for the last seven tenths (245 pictures)
                    ahead = t < 0.3 ? 0.0 : t < 2.3 ? (t - 0.3) / 2.0 * 100.0 : t < 2.6 ? 100.0 : t < 3.6 ? (3.6 - t) * 100.0 : 0.0;
                    break;
                case 2:     // on foot: stands, walks, stands, looks round, runs
                    ahead = t < 0.4 ? 0.0 : t < 1.4 ? 3.0 : t < 2.8 ? 0.0 : t < 3.8 ? 7.0 : 0.0;
                    turn = t > 1.6 && t < 2.6 ? 35.0 : 0.0;
                    break;
                case 3:     // with a jetpack: ahead at 10, at 30, to the side, up
                    ahead = t < 0.7 ? 10.0 : t < 1.4 ? 10.0 + 30.0 * (t - 0.7) : t < 1.9 ? 31.0 : t < 2.4 ? (2.4 - t) * 62.0 : 0.0;
                    right = t < 2.1 ? 0.0 : t < 2.6 ? (t - 2.1) * 40.0 : t < 3.0 ? 20.0 : t < 3.4 ? (3.4 - t) * 50.0 : 0.0;
                    up = t < 3.2 ? 0.0 : t < 3.7 ? (t - 3.2) * 30.0 : 15.0;
                    break;
                case 4:     // carried off 6 km at once after half a second, and flying on from there
                    ahead = t < 0.6 ? 0.0 : 40.0;
                    break;
                case 6:
                    ahead = 100.0;
                    break;
                case 7:     // straight up at a kilometre a second: past 9 km the unit the rain's distance is kept in (Sky.RainUnit) is another in every picture
                    up = 1000.0;
                    break;
            }
        }

        // All the pictures of a flight: the game's sixty steps a second worked out one by one, and for each picture the newest step there is.
        private static FlightMoment[] FlightMake(int flight, int pictures)
        {
            var made = new FlightMoment[pictures];
            double right = 0, up = 0, ahead = 0, turned = 0, time = 0.004;
            long steps = 0;
            bool jumped = false;
            uint chance = 20261216;
            for (int n = 0; n < pictures; n++)
            {
                double passed = 0.0;
                if (n > 0)
                {
                    chance = chance * 1664525u + 1013904223u;
                    passed = (1.0 + TestFlightRough * ((chance >> 8 & 0xFFFF) / 32768.0 - 1.0)) / Math.Max(TestFlightPace, 5f);
                    time += passed;
                }

                while ((steps + 1) / 60.0 <= time)
                {
                    steps++;
                    double vr, vu, va, turn;
                    FlightSpeed(flight, steps / 60.0, out vr, out vu, out va, out turn);
                    turned += turn / 60.0;
                    double a = turned * Math.PI / 180.0;
                    right += (vr * Math.Cos(a) + va * Math.Sin(a)) / 60.0;      // (ahead is where it looks: turned to the right about straight up)
                    ahead += (va * Math.Cos(a) - vr * Math.Sin(a)) / 60.0;
                    up += vu / 60.0;
                    if (flight == 4 && !jumped && steps >= 30)
                    {
                        jumped = true;
                        ahead += 6000.0;
                        right += 1000.0;
                    }
                }

                made[n] = new FlightMoment { Right = right, Up = up, Ahead = ahead, Turned = turned, Time = time, Passed = passed };
            }

            return made;
        }

        // ---- what is seen, kept small ----

        private const int SeenCell = 4, SeenMark = 0x4E454553;      // ("SEEN")

        private static FileStream _seenInto;

        private static void SeenBegin(string path, int wide, int tall, int pictures)
        {
            _seenInto?.Dispose();
            _seenInto = new FileStream(Path.ChangeExtension(path, ".seen"), FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20);
            foreach (int one in new[] { SeenMark, wide / SeenCell, tall / SeenCell, pictures })
                _seenInto.Write(BitConverter.GetBytes(one), 0, 4);
        }

        // One picture (four bytes a pixel, red first): the mean of the light of each 4 x 4 pixels, in 256ths of a step of 255.
        private static void SeenPut(byte* from, int pitch, int wide, int tall)
        {
            int across = wide / SeenCell, down = tall / SeenCell;
            var row = new byte[across * down * 2];
            fixed (byte* into = row)
            {
                ushort* to = (ushort*)into;
                for (int y = 0; y < down; y++)
                {
                    for (int x = 0; x < across; x++)
                    {
                        int sum = 0;
                        for (int j = 0; j < SeenCell; j++)
                        {
                            byte* p = from + (y * SeenCell + j) * (long)pitch + x * SeenCell * 4;
                            for (int i = 0; i < SeenCell; i++, p += 4)
                                sum += p[0] * 3 + p[1] * 6 + p[2];
                        }

                        to[x + y * across] = (ushort)(sum * 256 / (10 * SeenCell * SeenCell));
                    }
                }
            }

            _seenInto.Write(row, 0, row.Length);
        }

        private static void SeenEnd()
        {
            _seenInto?.Dispose();
            _seenInto = null;
        }

        private sealed class Seen : IDisposable
        {
            public readonly int Across, Down, Pictures;
            private readonly FileStream _from;
            private readonly byte[] _raw;

            public Seen(string path)
            {
                _from = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
                var head = new byte[16];
                if (_from.Read(head, 0, 16) != 16 || BitConverter.ToInt32(head, 0) != SeenMark)
                    throw new InvalidDataException("not a .seen file: " + path);
                Across = BitConverter.ToInt32(head, 4);
                Down = BitConverter.ToInt32(head, 8);
                Pictures = BitConverter.ToInt32(head, 12);
                _raw = new byte[Across * Down * 2];
            }

            public bool Next(float[] into)
            {
                int got = 0;
                while (got < _raw.Length)
                {
                    int some = _from.Read(_raw, got, _raw.Length - got);
                    if (some <= 0) return false;
                    got += some;
                }

                fixed (byte* p = _raw)
                    for (int n = 0; n < into.Length; n++)
                        into[n] = ((ushort*)p)[n] / 256f;
                return true;
            }

            public void Dispose() => _from.Dispose();
        }

        /// <summary>
        /// What a moving picture has wrong against the same one with a ray for every pixel, square by square (16 pixels wide), in steps of 255. The fault of one square is the mean of the one less the other;
        /// it JUMPS when that changes by more than four steps from one picture to the next (what the cloud itself does is in both, and cancels), and it STANDS APART when it is more than five steps off the
        /// middle one of the eight squares round it, though the true picture is even there (all of those nine squares within twenty steps: among lumps every drawing that is softer than the truth stands
        /// apart, today's too). Says both as squares to a thousand, on the average over the pictures and in the worst of them.
        /// </summary>
        internal static string FlightCompare(string truthPath, string seenPath, bool lines)
        {
            var inv = CultureInfo.InvariantCulture;
            var said = new StringBuilder();
            using (var truth = new Seen(truthPath))
            using (var seen = new Seen(seenPath))
            {
                if (truth.Across != seen.Across || truth.Down != seen.Down)
                    return "not the same size";
                int across = truth.Across, down = truth.Down, sx = across / 4, sy = down / 4, squares = sx * sy, pictures = 0;
                float[] a = new float[across * down], b = new float[across * down], off = new float[squares], was = new float[squares], real = new float[squares], round = new float[8];
                float[] fine = new float[across * down], fineWas = new float[across * down];
                double jumps = 0, apart = 0, error = 0, shimmer = 0;
                double most = 0, mostApart = 0;
                int worst = 0, worstApart = 0;
                int[] heat = new int[squares], heatApart = new int[squares];
                while (pictures < Math.Min(truth.Pictures, seen.Pictures) && truth.Next(a) && seen.Next(b))
                {
                    double sum = 0, moved = 0;
                    for (int n = 0; n < a.Length; n++)
                    {
                        fine[n] = b[n] - a[n];
                        sum += Math.Abs(fine[n]);
                        moved += Math.Abs(fine[n] - fineWas[n]);
                    }

                    for (int y = 0; y < sy; y++)
                        for (int x = 0; x < sx; x++)
                        {
                            float s = 0f, r = 0f;
                            for (int j = 0; j < 4; j++)
                                for (int i = 0; i < 4; i++)
                                {
                                    s += fine[x * 4 + i + (y * 4 + j) * across];
                                    r += a[x * 4 + i + (y * 4 + j) * across];
                                }

                            off[x + y * sx] = s / 16f;
                            real[x + y * sx] = r / 16f;
                        }

                    int jumped = 0, stood = 0;
                    for (int y = 0; y < sy; y++)
                        for (int x = 0; x < sx; x++)
                        {
                            int n = x + y * sx;
                            if (pictures > 0 && Math.Abs(off[n] - was[n]) > 4f)
                            {
                                jumped++;
                                heat[n]++;
                            }

                            if (x == 0 || y == 0 || x == sx - 1 || y == sy - 1) continue;
                            int k = 0;
                            float low = real[n], high = real[n];
                            for (int j = -1; j <= 1; j++)
                                for (int i = -1; i <= 1; i++)
                                    if (i != 0 || j != 0)
                                    {
                                        round[k++] = off[n + i + j * sx];
                                        low = Math.Min(low, real[n + i + j * sx]);
                                        high = Math.Max(high, real[n + i + j * sx]);
                                    }

                            if (high - low > 20f) continue;
                            Array.Sort(round);
                            if (Math.Abs(off[n] - 0.5f * (round[3] + round[4])) > 5f)
                            {
                                stood++;
                                heatApart[n]++;
                            }
                        }

                    double j1000 = jumped * 1000.0 / squares, s1000 = stood * 1000.0 / squares;
                    if (lines)
                        said.AppendFormat(inv, "  {0,4}: off {1:0.00}, jump {2:0.0}, apart {3:0.0}\n", pictures, sum / a.Length, j1000, s1000);
                    if (pictures > 0)
                    {
                        jumps += j1000;
                        shimmer += moved / a.Length;
                        if (j1000 > most) { most = j1000; worst = pictures; }
                    }

                    apart += s1000;
                    if (s1000 > mostApart) { mostApart = s1000; worstApart = pictures; }
                    error += sum / a.Length;
                    float[] swap = was; was = off; off = swap;
                    swap = fineWas; fineWas = fine; fine = swap;
                    pictures++;
                }

                // (Where it was, for whoever looks for the cause: a small picture beside the file, a pixel for a square, jumps above and standing apart below, the brighter the more often.)
                if (lines)
                    using (var map = new FileStream(Path.ChangeExtension(seenPath, ".pgm"), FileMode.Create))
                    {
                        byte[] head = Encoding.ASCII.GetBytes("P5 " + sx + " " + 2 * sy + " 255\n");
                        map.Write(head, 0, head.Length);
                        foreach (int[] of in new[] { heat, heatApart })
                            foreach (int one in of)
                                map.WriteByte((byte)Math.Min(one * 12, 255));
                    }

                double many = Math.Max(pictures - 1, 1);
                said.AppendFormat(inv, "{0} pictures, {1} squares: JUMP {2:0.00} of 1,000 squares a picture (worst {3:0.0}, picture {4}); STAND APART {5:0.00} of 1,000 (worst {6:0.0}, picture {7}); off by {8:0.00} steps, changing by {9:0.00} a picture",
                    pictures, squares, jumps / many, most, worst, apart / Math.Max(pictures, 1), mostApart, worstApart, error / Math.Max(pictures, 1), shimmer / many);
            }

            return said.ToString();
        }
    }
}
