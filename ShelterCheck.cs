using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// The check of what keeps the falling drops off, without the game (tools\shelter-check.ps1): the map of the ground over
    /// the camera (RainTops.cs) on a made-up ground with a hill, a cave, an overhang, a pit and a tunnel that leads off it; and what
    /// the shader says of made-up grids (RainStops.cs, RainStopped in Sky.cs). Both are held against the plain truth, found by going
    /// from a place up the way the rain came in small steps and asking at each whether it is in something solid.
    /// </summary>
    internal static unsafe class ShelterCheck
    {
        private static List<string> _said;
        private static CultureInfo Plain => CultureInfo.InvariantCulture;

        private static void Say(string line) { _said.Add(line); }

        private static void Judge(bool good, string line) { _said.Add((good ? "  ok     " : "  FAULT  ") + line); }

        private static string N(double value, string form = "0.##") { return value.ToString(form, Plain); }

        public static string Run(bool hardware)
        {
            _said = new List<string>();
            var thread = new Thread(() =>
            {
                try
                {
                    Ground();
                    Shapes();
                    Blocks(hardware);
                }
                catch (Exception ex)
                {
                    Judge(false, "the check itself stopped: " + ex);
                }
            }, 64 * 1024 * 1024);
            thread.Start();
            thread.Join();
            return string.Join("\n", _said);
        }

        // ---- the ground -----------------------------------------------------------------------------------------

        // How far inside solid ground a place is, metres (less than 0: outside), for a place east, north and up of the made-up place's middle.
        private delegate double Inside(double e, double n, double u);

        private static bool _dug;       // a shaft is dug after the first look

        private static double Box(double x, double y, double z, double x0, double x1, double y0, double y1, double z0, double z1)
        {
            return Math.Min(Math.Min(Math.Min(x - x0, x1 - x), Math.Min(y - y0, y1 - y)), Math.Min(z - z0, z1 - z));
        }

        private static double Ball(double x, double y, double z, double cx, double cy, double cz, double r)
        {
            return r - Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy) + (z - cz) * (z - cz));
        }

        private static double Land(double e, double n, double u)
        {
            double solid = 1.5 * Math.Sin(e * 0.05) * Math.Cos(n * 0.04) - u;                                      // rolling ground
            solid = Math.Max(solid, Ball(e, n, u, -34, 30, -12, 28));                                             // a hill, sixteen metres high
            solid = Math.Max(solid, Box(e, n, u, -46, -22, -46, -24, 8, 12));                                     // a slab of rock eight metres up, four thick
            solid = Math.Max(solid, Box(e, n, u, -46, -42, -46, -24, -5, 12));                                    // on a wall along one side: an overhang
            solid = Math.Min(solid, -Ball(e, n, u, -34, 30, 1, 6));                                               // a cave in the hill, closed
            solid = Math.Min(solid, -Box(e, n, u, 12, 22, -32, -22, -24, 60));                                    // a pit ten metres across, open
            solid = Math.Min(solid, -Box(e, n, u, 22 - 0.5, 44, -29, -25, -24, -20));                             // a tunnel that leads off its bottom
            solid = Math.Min(solid, -Box(e, n, u, 24, 40, 24, 32, -4, 1.2));                                      // a cutting, and
            solid = Math.Max(solid, Box(e, n, u, 28, 36, 22, 34, -0.8, 1.4));                                     // a short bridge of ground two metres thick over it
            if (_dug)
                solid = Math.Min(solid, -Box(e, n, u, -38, -30, 26, 34, 0, 60));                                  // the cave opened to the sky
            return solid;
        }

        // A boulder of its own, apart from the planet: a flat stone held up four metres over the ground.
        private static double Stone(double e, double n, double u)
        {
            return Box(e, n, u, -4, 8, 8, 20, 5, 8);
        }

        private sealed class MadeUp : RainGround
        {
            private readonly Inside _solid;
            private readonly MatrixD _outOf;
            private readonly Vector3D _middle;
            private readonly Vector3 _east, _north, _up;
            public int Reads, CloseAfter = int.MaxValue;

            public MadeUp(Inside solid, MatrixD into, Vector3I low, Vector3I top, Vector3D middle, Vector3 east, Vector3 north, Vector3 up)
            {
                _solid = solid;
                Into = into;
                _outOf = MatrixD.Invert(into);
                Low = low;
                Top = top;
                _middle = middle;
                _east = east;
                _north = north;
                _up = up;
            }

            public override bool Read(int lod, Vector3I first, byte[] into)
            {
                if (++Reads > CloseAfter)
                    return false;
                int k = 0;
                for (int z = 0; z < 16; z++)
                    for (int y = 0; y < 16; y++)
                        for (int x = 0; x < 16; x++)
                        {
                            Vector3D from = Vector3D.Transform(new Vector3D((first.X + x) << lod, (first.Y + y) << lod, (first.Z + z) << lod), _outOf) - _middle;
                            double deep = _solid(Vector3D.Dot(from, (Vector3D)_east), Vector3D.Dot(from, (Vector3D)_north), Vector3D.Dot(from, (Vector3D)_up));
                            into[k++] = (byte)MathHelper.Clamp(127.5 + 127.5 * deep / (1 << lod), 0.0, 255.0);      // (full a sample's width in, nothing as far out: as the game has it)
                        }
                return true;
            }
        }

        private static bool Kept(double e, double n, double u, Vector2 lean)
        {
            for (double up = 0.0; up < 90.0; up += 0.2)
            {
                double x = e - lean.X * up, y = n - lean.Y * up, z = u + up;
                if (Land(x, y, z) > 0.0 || Stone(x, y, z) > 0.0)
                    return true;
            }

            return false;
        }

        private static void Ground()
        {
            Say("The ground over the camera (RainTops), against the plain truth:");
            var random = new Random(7);
            var middle = new Vector3D(1234567.25, -80321.5, 543210.75);
            int worstFar = 0;
            foreach (Vector2 lean in new[] { Vector2.Zero, new Vector2(0.35f, 0.1f), new Vector2(-0.9f, 0.5f), new Vector2(1.6f, -1.2f) })
            {
                // (Turned some other way each time: which way is up has nothing to do with the voxels' own axes.)
                Vector3 up = Vector3.Normalize(new Vector3((float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f));
                Vector3 east = Vector3.Normalize(Vector3.Cross(up, new Vector3(0.3f, 0.2f, 0.9f))), north = Vector3.Cross(up, east);
                MatrixD placed = MatrixD.CreateFromYawPitchRoll(random.NextDouble() * 3.0, random.NextDouble(), random.NextDouble());
                MatrixD into = MatrixD.Invert(placed);
                into.Translation = new Vector3D(2048) - Vector3D.TransformNormal(middle, into) + new Vector3D(0.37, 0.61, 0.13);
                _dug = false;
                var planet = new MadeUp(Land, into, Vector3I.Zero, new Vector3I(4096), middle, east, north, up);
                Vector3D stoneAt = Vector3D.Transform(middle + (Vector3D)(east * 2f + north * 14f + up * 6f), into);
                var stone = new MadeUp(Stone, into, Vector3I.Floor(stoneAt) - 16, Vector3I.Floor(stoneAt) + 16, middle, east, north, up);
                var grounds = new RainGround[] { planet, stone };
                var maker = new RainTopsMaker();
                var high = new float[RainTops.Side * RainTops.Side];

                // What the places are counted from, and the camera a little way off from that.
                Vector3D at = middle + (Vector3D)(east * -3.3f + north * 2.1f + up * 1.2f);
                var off = new Vector3D(4.6, -2.2, 2.4);
                Vector3D camera = at + (Vector3D)east * off.X + (Vector3D)north * off.Y + (Vector3D)up * off.Z;
                int firstX = (int)Math.Floor(off.X + lean.X * off.Z) - RainTops.Side / 2, firstY = (int)Math.Floor(off.Y + lean.Y * off.Z) - RainTops.Side / 2;
                int goes = 0;
                double most = 0.0, all = 0.0;
                bool whole = false;
                while (!whole && goes < 2000)
                {
                    long began = Stopwatch.GetTimestamp();
                    whole = maker.Make(grounds, at, east, north, up, lean, firstX, firstY, (float)off.Z, 0.005, high);
                    double ms = (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
                    most = Math.Max(most, ms);
                    all += ms;
                    goes++;
                }

                int reads = planet.Reads;
                double again = double.MaxValue;
                for (int n = 0; n < 5; n++)
                {
                    long began = Stopwatch.GetTimestamp();
                    maker.Make(grounds, at, east, north, up, lean, firstX, firstY, (float)off.Z, 0.005, high);
                    again = Math.Min(again, (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency);
                }

                Judge(whole, "rain leaning " + N(lean.X) + " east and " + N(lean.Y) + " north: the map is whole after " + goes + " goes of at most " + N(most, "0.0") + " ms (" + N(all, "0") + " ms in all, with the made-up ground's own sums), "
                    + reads + " pieces of ground read; made again with nothing new to read " + N(again, "0.00") + " ms");
                worstFar = Math.Max(worstFar, Truth(high, at, camera, middle, east, north, up, lean, firstX, firstY, random, "  as it was"));

                // Dug open: told of it, the map is right again, and only what was dug is read again.
                _dug = true;
                Vector3D dugAt = Vector3D.Transform(middle + (Vector3D)(east * -34f + north * 30f + up * 12f), into);
                planet.Changed.Enqueue(new BoundingBoxI(Vector3I.Floor(dugAt) - 22, Vector3I.Floor(dugAt) + 22));
                int before = planet.Reads;
                goes = 0;
                do
                {
                    goes++;
                }
                while (!maker.Make(grounds, at, east, north, up, lean, firstX, firstY, (float)off.Z, 0.005, high) && goes < 2000);
                Say("         (the cave's roof dug away: " + (planet.Reads - before) + " pieces read again in " + goes + " goes)");
                worstFar = Math.Max(worstFar, Truth(high, at, camera, middle, east, north, up, lean, firstX, firstY, random, "  dug open"));
            }

            Judge(worstFar == 0, "no drop more than a metre from the edge of a dry place is taken for the other kind");
            Closed();
        }

        // Drops taken by chance in the air round the camera: does the map say of each what is so? Gives back how many were wrong that were not at the edge of a dry place.
        private static int Truth(float[] high, Vector3D at, Vector3D camera, Vector3D middle, Vector3 east, Vector3 north, Vector3 up, Vector2 lean, int firstX, int firstY, Random random, string what)
        {
            // (As the shader has it: see the head of RainTops.cs.)
            Vector3D gone = camera - at;
            double ce = Vector3D.Dot(gone, (Vector3D)east), cn = Vector3D.Dot(gone, (Vector3D)north), cu = Vector3D.Dot(gone, (Vector3D)up);
            double whereX = firstX - (ce + lean.X * cu), whereY = firstY - (cn + lean.Y * cu);
            Vector3D from = camera - middle;
            double me = Vector3D.Dot(from, (Vector3D)east), mn = Vector3D.Dot(from, (Vector3D)north), mu = Vector3D.Dot(from, (Vector3D)up);
            int asked = 0, dry = 0, wrong = 0, far = 0, outside = 0;
            string first = null;
            while (asked < 20000)
            {
                double e = random.NextDouble() * 100.0 - 50.0, n = random.NextDouble() * 100.0 - 50.0, u = random.NextDouble() * 70.0 - 35.0;
                if (e * e + n * n + u * u > 2500.0 || Land(me + e, mn + n, mu + u) > -0.05 || Stone(me + e, mn + n, mu + u) > -0.05)
                    continue;
                asked++;
                bool kept = Kept(me + e, mn + n, mu + u, lean);
                dry += kept ? 1 : 0;
                int x = (int)Math.Floor(e + lean.X * u - whereX), y = (int)Math.Floor(n + lean.Y * u - whereY);
                bool says = false;
                if (x < 0 || y < 0 || x >= RainTops.Side || y >= RainTops.Side)
                {
                    outside++;
                    continue;
                }

                float top = high[y * RainTops.Side + x];
                says = top > RainTops.None && u < top - cu;
                if (says == kept)
                    continue;
                wrong++;

                // Near an edge? (Then one of the places up to a metre off is of the other kind.)
                bool edge = false;
                for (int k = 0; k < 125 && !edge; k++)
                    edge = Kept(me + e + (k % 5 - 2) * 0.5, mn + n + (k / 5 % 5 - 2) * 0.5, mu + u + (k / 25 - 2) * 0.5, lean) != kept;
                if (!edge)
                {
                    far++;
                    first = first ?? "at " + N(me + e) + " east, " + N(mn + n) + " north, " + N(mu + u) + " up the map says " + (says ? "dry" : "rain") + ", top " + N(top + mu - cu);
                }
            }

            Judge(wrong < asked / 50 && far == 0, what + ": of " + asked + " drops " + N(100.0 * dry / asked, "0.0") + "% are kept off, " + N(100.0 * wrong / asked, "0.00") + "% taken for the other kind, " + far
                + " of them not at an edge; " + N(100.0 * outside / asked, "0.0") + "% beyond the map" + (first != null ? " (" + first + ")" : ""));
            return far;
        }

        // The ground closes while it is being read: the rest of the map is made without it, and nothing falls over.
        private static void Closed()
        {
            _dug = false;
            MatrixD into = MatrixD.Identity;
            into.Translation = new Vector3D(2048);
            var planet = new MadeUp(Land, into, Vector3I.Zero, new Vector3I(4096), Vector3D.Zero, Vector3.Right, Vector3.Forward, Vector3.Up) { CloseAfter = 40 };
            var high = new float[RainTops.Side * RainTops.Side];
            var maker = new RainTopsMaker();
            bool whole = maker.Make(new RainGround[] { planet }, Vector3D.Zero, Vector3.Right, Vector3.Forward, Vector3.Up, Vector2.Zero, -64, -64, 2f, 10.0, high);
            Judge(whole && planet.Gone && planet.Reads == 41, "ground that closes while it is read is left at once and not asked again");
        }

        // ---- the shapes of blocks -------------------------------------------------------------------------------

        private static int Bits(ulong of)
        {
            int n = 0;
            for (; of != 0; of &= of - 1)
                n++;
            return n;
        }

        private static void Shapes()
        {
            Say("The parts of a cell that a block fills (RainStops):");
            var cube = new List<Vector3>();
            for (int n = 0; n < 8; n++)
                cube.Add(new Vector3((n & 1) * 2 - 1, (n >> 1 & 1) * 2 - 1, (n >> 2 & 1) * 2 - 1));
            var slope = new List<Vector3> { new Vector3(-1, 1, -1), new Vector3(1, 1, -1), new Vector3(1, -1, 1), new Vector3(-1, -1, 1), new Vector3(-1, -1, -1), new Vector3(1, -1, -1) };
            var half = new List<Vector3>();
            foreach (Vector3 corner in cube)
                half.Add(new Vector3(corner.X, corner.Y > 0f ? 0f : -1f, corner.Z));
            ulong full = RainStops.Hull(new VRage.Collections.ListReader<Vector3>(cube)), sloped = RainStops.Hull(new VRage.Collections.ListReader<Vector3>(slope)), halved = RainStops.Hull(new VRage.Collections.ListReader<Vector3>(half));
            Judge(full == ulong.MaxValue && Bits(halved) == 32 && Bits(sloped) == 40, "a cube fills " + Bits(full) + " of 64 parts, half a cube " + Bits(halved) + ", a slope " + Bits(sloped) + " (those its face goes through with it)");

            // A panel a quarter of a metre thick along the top of a cell of 2.5 metres; and a rail.
            var parts = new float[64];
            Slab(parts, new Vector3(0f, 3.6f, 0f), new Vector3(4f, 4f, 4f));
            int top = 0, other = 0;
            for (int n = 0; n < 64; n++)
            {
                if (parts[n] >= 0.2f)
                {
                    top += (n >> 2 & 3) == 3 ? 1 : 0;
                    other += (n >> 2 & 3) == 3 ? 0 : 1;
                }
            }

            Judge(top == 16 && other == 0, "a thin ceiling fills the " + top + " parts along the top of its cell and " + other + " others: no rain is seen more than 0.6 m under it, where it used to be 2.5");
            parts = new float[64];
            Slab(parts, new Vector3(0f, 2f, 1.9f), new Vector3(4f, 2.03f, 1.93f));
            int rail = 0;
            foreach (float part in parts)
                rail += part >= 0.2f ? 1 : 0;
            Judge(rail == 0, "a rail two centimetres thick keeps nothing off (" + rail + " parts)");
        }

        private static void Slab(float[] parts, Vector3 low, Vector3 high)
        {
            var corner = new Vector3[8];
            for (int n = 0; n < 8; n++)
                corner[n] = new Vector3((n & 1) == 0 ? low.X : high.X, (n & 2) == 0 ? low.Y : high.Y, (n & 4) == 0 ? low.Z : high.Z);
            int[] sides = { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };
            for (int n = 0; n < sides.Length; n += 3)
                RainStops.Cover(parts, Vector3I.One, corner[sides[n]], corner[sides[n + 1]], corner[sides[n + 2]]);
        }

        // ---- the blocks, as the shader finds them ---------------------------------------------------------------

        // A made-up grid: where it is, how large its cells, what it goes at, and which parts are solid.
        private sealed class Made
        {
            public string Name;
            public MatrixD World;
            public double Size;
            public Vector3I Min, Dims;
            public Vector3 Goes;
            public ulong[] Cells;
            public int AtX;

            public void Fill(Vector3I low, Vector3I high, ulong parts = ulong.MaxValue)
            {
                for (int z = low.Z; z <= high.Z; z++)
                    for (int y = low.Y; y <= high.Y; y++)
                        for (int x = low.X; x <= high.X; x++)
                            Cells[x + Dims.X * (y + Dims.Y * z)] |= parts;
            }

            // Whether a place in its cells is in something solid.
            public bool Solid(Vector3D cell)
            {
                int x = (int)Math.Floor(cell.X * 4.0), y = (int)Math.Floor(cell.Y * 4.0), z = (int)Math.Floor(cell.Z * 4.0);
                if (x < 0 || y < 0 || z < 0 || x >= Dims.X * 4 || y >= Dims.Y * 4 || z >= Dims.Z * 4)
                    return false;
                return (Cells[(x >> 2) + Dims.X * ((y >> 2) + Dims.Y * (z >> 2))] >> ((x & 3) + ((y & 3) << 2) + ((z & 3) << 4)) & 1) != 0;
            }
        }

        private static ulong TopLayer()
        {
            ulong top = 0;
            for (int n = 0; n < 64; n++)
                top |= (n >> 2 & 3) == 3 ? 1UL << n : 0;
            return top;
        }

        private static Made New(string name, Vector3D at, Vector3 turned, double size, Vector3I dims, Vector3 goes)
        {
            MatrixD world = MatrixD.CreateFromYawPitchRoll(turned.X, turned.Y, turned.Z);
            world.Translation = at;
            return new Made { Name = name, World = world, Size = size, Min = new Vector3I(-dims.X / 2, 0, -dims.Z / 2), Dims = dims, Goes = goes, Cells = new ulong[dims.X * dims.Y * dims.Z] };
        }

        private static void Blocks(bool hardware)
        {
            Say("The blocks over a drop, as the shader finds them (RainStopped), against the plain truth:");
            var camera = new Vector3D(-765432.5, 120987.25, 34567.75);
            Vector3 falls = new Vector3(3.5f, -8f, 1.2f);       // (the rain of a fresh wind; up is the world's here)

            // A hall with a roof of thin panels, open along one side.
            Made hall = New("hall", camera + new Vector3D(0, -2, 0), new Vector3(0.4f, 0f, 0f), 2.5, new Vector3I(16, 8, 16), Vector3.Zero);
            hall.Fill(new Vector3I(2, 0, 2), new Vector3I(13, 0, 13));
            hall.Fill(new Vector3I(2, 4, 2), new Vector3I(13, 4, 13), TopLayer());
            hall.Fill(new Vector3I(2, 1, 2), new Vector3I(2, 4, 13));
            hall.Fill(new Vector3I(2, 1, 2), new Vector3I(13, 4, 2));
            // A bridge sixty metres up.
            Made bridge = New("bridge", camera + new Vector3D(-20, 60, 10), new Vector3(1.1f, 0.1f, 0f), 2.5, new Vector3I(40, 3, 6), Vector3.Zero);
            bridge.Fill(new Vector3I(0, 1, 1), new Vector3I(39, 1, 4));
            // A small ship standing, with wings thinner than its cells.
            Made small = New("small ship", camera + new Vector3D(18, 3, -22), new Vector3(2.2f, 0.2f, 0.1f), 0.5, new Vector3I(40, 6, 24), Vector3.Zero);
            small.Fill(new Vector3I(17, 0, 2), new Vector3I(22, 5, 21));
            small.Fill(new Vector3I(0, 3, 8), new Vector3I(39, 3, 14), TopLayer());
            // And a large one going past overhead at a hundred metres a second.
            Made ship = New("ship under way", camera + new Vector3D(10, 22, 30), new Vector3(0.7f, 0f, 0.05f), 2.5, new Vector3I(12, 6, 30), new Vector3(60f, 2f, -80f));
            ship.Fill(new Vector3I(4, 1, 0), new Vector3I(7, 4, 29));
            ship.Fill(new Vector3I(0, 2, 10), new Vector3I(11, 2, 16));
            var made = new[] { hall, bridge, small, ship };

            int wide = 0, high = 1, deep = 1;
            foreach (Made one in made)
            {
                one.AtX = wide;
                wide += one.Dims.X;
                high = Math.Max(high, one.Dims.Y);
                deep = Math.Max(deep, one.Dims.Z);
            }

            var all = new ulong[wide * high * deep];
            foreach (Made one in made)
                for (int z = 0; z < one.Dims.Z; z++)
                    for (int y = 0; y < one.Dims.Y; y++)
                        Array.Copy(one.Cells, one.Dims.X * (y + one.Dims.Y * z), all, one.AtX + wide * (y + high * z), one.Dims.X);

            var random = new Random(11);
            var places = new Vector4[65536];
            for (int n = 0; n < places.Length; n++)
                places[n] = new Vector4((float)(random.NextDouble() * 100.0 - 50.0), (float)(random.NextDouble() * 60.0 - 8.0), (float)(random.NextDouble() * 100.0 - 50.0), 0f);

            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            {
                // Each by itself, and then all of them at once.
                for (int pass = 0; pass <= made.Length; pass++)
                {
                    Made[] now = pass < made.Length ? new[] { made[pass] } : made;
                    for (int n = 0; n < now.Length; n++)
                        RainStops.Lay(n, MatrixD.Invert(now[n].World), now[n].Size, now[n].Min, now[n].Dims, now[n].AtX, camera, falls - now[n].Goes);
                    float[] says = Ask(device, now.Length, all, wide, high, deep, places, 1, out _);

                    int dry = 0, wrong = 0, far = 0;
                    string first = null;
                    for (int n = 0; n < places.Length; n++)
                    {
                        var place = new Vector3D(places[n].X, places[n].Y, places[n].Z);
                        bool kept = KeptOff(now, camera, place, falls);
                        dry += kept ? 1 : 0;
                        if (kept == says[n] > 0.5f)
                            continue;
                        wrong++;

                        // (At the very edge of a part the steps of the plain way can go past a corner of it: is it otherwise a hand's breadth to one side?)
                        bool edge = false;
                        for (int k = 0; k < 6 && !edge; k++)
                            edge = KeptOff(now, camera, place + new Vector3D(k == 0 ? 0.05 : k == 1 ? -0.05 : 0, k == 2 ? 0.05 : k == 3 ? -0.05 : 0, k == 4 ? 0.05 : k == 5 ? -0.05 : 0), falls) != kept;
                        if (!edge)
                        {
                            far++;
                            first = first ?? "at " + place;
                        }
                    }

                    Judge(wrong < places.Length / 200 && far == 0 && dry > 50, (pass < made.Length ? made[pass].Name : "all four together") + ": of " + places.Length + " drops " + N(100.0 * dry / places.Length, "0.0") + "% are kept off, "
                        + N(100.0 * wrong / places.Length, "0.000") + "% taken for the other kind, " + far + " of them not at an edge" + (first != null ? " (" + first + ")" : ""));
                }

                // What a question costs: the four of them, a hundred thousand drops and some, over and over.
                for (int n = 0; n < made.Length; n++)
                    RainStops.Lay(n, MatrixD.Invert(made[n].World), made[n].Size, made[n].Min, made[n].Dims, made[n].AtX, camera, falls - made[n].Goes);
                int rounds = hardware ? 4000 : 100;
                Ask(device, 0, all, wide, high, deep, places, rounds, out double none);
                Ask(device, made.Length, all, wide, high, deep, places, rounds, out double took);
                Say("         a question of a drop with four grids near: " + N((took - none) * 1e6 / rounds / places.Length, "0.00") + " ns on " + (hardware ? "the graphics card" : "the processor standing in for the card")
                    + ", so " + N((took - none) / rounds * 100000.0 / places.Length, "0.0000") + " ms for 100,000 drops (" + N(took, "0.0") + " ms for " + rounds + " rounds of " + places.Length + ", " + N(none, "0.0") + " ms with no grid near)");
            }
        }

        // The plain truth: up the way the rain goes past each grid, a twentieth of a part at a time.
        private static bool KeptOff(Made[] grids, Vector3D camera, Vector3D place, Vector3 falls)
        {
            foreach (Made grid in grids)
            {
                MatrixD inverse = MatrixD.Invert(grid.World);
                Vector3D cell = Vector3D.Transform(camera + place, inverse) / grid.Size + 0.5 - (Vector3D)grid.Min;
                Vector3D up = -Vector3D.TransformNormal((Vector3D)(falls - grid.Goes), inverse);
                up /= up.AbsMax();

                // (Nothing of it is past the far side of its box.)
                double from = 0.0, to = 1e9;
                for (int k = 0; k < 3; k++)
                {
                    double by = up.GetDim(k), at = cell.GetDim(k), side = grid.Dims[k];
                    if (Math.Abs(by) < 1e-9)
                    {
                        if (at < 0 || at > side)
                            to = -1.0;
                        continue;
                    }

                    from = Math.Max(from, Math.Min(-at / by, (side - at) / by));
                    to = Math.Min(to, Math.Max(-at / by, (side - at) / by));
                }

                for (double t = from; t < to; t += 0.0125)
                {
                    if (grid.Solid(cell + up * t))
                        return true;
                }
            }

            return false;
        }

        private const string Question = @"
StructuredBuffer<float4> StopAsk : register(t70);
RWStructuredBuffer<float> StopSays : register(u0);
[numthreads(64, 1, 1)]
void CSStopCheck(uint3 id : SV_DispatchThreadID)
{
    StopSays[id.x] = RainStopped(StopAsk[id.x].xyz);
}
";

        // Has the sky's own RainStopped say of each place whether a block stands in the rain's way. `ms`: how long that took, from the first being asked to the last being done.
        private static float[] Ask(Device device, int grids, ulong[] cells, int wide, int high, int deep, Vector4[] places, int rounds, out double ms)
        {
            DeviceContext context = device.ImmediateContext;
            string text = Sky.TextOfShaders + Question;
            string failed = ShaderBin.CompileEach(new[] { new[] { text, "CSStopCheck", "cs_5_0" } });
            if (failed != null)
                throw new InvalidOperationException(failed);
            byte[] constants = Sky.StopConstants(grids);
            ComputeShader shader;
            using (ShaderBin.Built code = ShaderBin.Compile(text, "CSStopCheck", "cs_5_0"))
                shader = new ComputeShader(device, code.Bytecode);
            Texture3D rooms;
            fixed (ulong* from = cells)
                rooms = new Texture3D(device, new Texture3DDescription { Width = wide, Height = high, Depth = deep, MipLevels = 1, Format = Format.R32G32_UInt, Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource },
                    new[] { new SharpDX.DataBox((IntPtr)from, wide * 8, wide * high * 8) });
            Buffer ask, by, says, back;
            fixed (Vector4* from = places)
                ask = new Buffer(device, (IntPtr)from, new BufferDescription(places.Length * 16, ResourceUsage.Immutable, BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16));
            fixed (byte* from = constants)
                by = new Buffer(device, (IntPtr)from, new BufferDescription(constants.Length, ResourceUsage.Immutable, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
            says = new Buffer(device, new BufferDescription(places.Length * 4, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 4));
            back = new Buffer(device, new BufferDescription(places.Length * 4, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.None, 0));
            using (var roomsView = new ShaderResourceView(device, rooms))
            using (var askView = new ShaderResourceView(device, ask))
            using (var saysView = new UnorderedAccessView(device, says))
            {
                context.ComputeShader.Set(shader);
                context.ComputeShader.SetConstantBuffer(0, by);
                context.ComputeShader.SetShaderResource(12, roomsView);
                context.ComputeShader.SetShaderResource(70, askView);
                context.ComputeShader.SetUnorderedAccessView(0, saysView);

                // (Once before the clock is started: the first use of anything is the dearest.)
                context.Dispatch(places.Length / 64, 1, 1);
                context.CopyResource(says, back);
                context.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                context.UnmapSubresource(back, 0);
                long began = Stopwatch.GetTimestamp();
                for (int n = 0; n < rounds; n++)
                    context.Dispatch(places.Length / 64, 1, 1);
                context.CopyResource(says, back);
                SharpDX.DataBox box = context.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                ms = (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
                var said = new float[places.Length];
                System.Runtime.InteropServices.Marshal.Copy(box.DataPointer, said, 0, said.Length);
                context.UnmapSubresource(back, 0);
                context.ComputeShader.SetUnorderedAccessView(0, null);
                context.ComputeShader.SetShaderResource(70, null);
                context.ComputeShader.SetShaderResource(12, null);
                context.ComputeShader.Set(null);
                shader.Dispose();
                rooms.Dispose();
                ask.Dispose();
                by.Dispose();
                says.Dispose();
                back.Dispose();
                return said;
            }
        }
    }
}
