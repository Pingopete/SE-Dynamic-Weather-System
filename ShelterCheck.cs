using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRage.Voxels;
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
                    Storage();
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
            // (The last two lean as snow does in a fresh wind, and as rain in a gale: a flake falls at a metre and a half a second, so a wind of six leans it four across for one down.)
            foreach (Vector2 lean in new[] { Vector2.Zero, new Vector2(0.35f, 0.1f), new Vector2(-0.9f, 0.5f), new Vector2(1.6f, -1.2f), new Vector2(3.2f, 2.0f), new Vector2(-5.4f, 1.5f) })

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

        // ---- the game's own storage of voxels -------------------------------------------------------------------

        private sealed class Stored : RainGround
        {
            private readonly VRage.Game.Voxels.IMyStorage _storage;
            private MyStorageData _data;

            public Stored(VRage.Game.Voxels.IMyStorage storage, MatrixD into)
            {
                _storage = storage;
                Into = into;
                Top = storage.Size;
            }

            public override bool Read(int lod, Vector3I first, byte[] into) { return RainTops.ReadStored(_storage, ref _data, lod, first, into); }
        }

        private const int Held = 128;
        private static byte[] _held;

        private static byte HeldAt(int x, int y, int z)
        {
            return x < 0 || y < 0 || z < 0 || x >= Held || y >= Held || z >= Held ? (byte)0 : _held[x + Held * (y + Held * z)];
        }

        // Whether a place is in the ground, as the game itself has it (MyVoxelBase.CountPointsInside): between the eight samples round it, 127 and over.
        private static bool InHeld(Vector3D at)
        {
            Vector3I a = Vector3I.Floor(at);
            Vector3D f = at - (Vector3D)a;
            double full = 0.0;
            for (int c = 0; c < 8; c++)
                full += HeldAt(a.X + (c & 1), a.Y + (c >> 1 & 1), a.Z + (c >> 2)) * ((c & 1) == 0 ? 1.0 - f.X : f.X) * ((c >> 1 & 1) == 0 ? 1.0 - f.Y : f.Y) * ((c >> 2) == 0 ? 1.0 - f.Z : f.Z);
            return full >= 127.0;
        }

        private static bool KeptByHeld(Vector3D at, Vector3D rise)
        {
            for (double up = 0.0; up < 90.0; up += 0.1)
            {
                if (InHeld(at + rise * up))
                    return true;
            }

            return false;
        }

        // A boulder with a slab leaning out of it, put into a storage of the game's own and read from there as the game's ground is: are the samples where they are taken to be, also past the storage's
        // end, while another thread digs in it, and once it is closed?
        private static void Storage()
        {
            Say("The ground out of a storage of the game's own (MyOctreeStorage):");
            _held = new byte[Held * Held * Held];
            var data = new MyStorageData(MyStorageDataTypeFlags.Content);
            data.Resize(new Vector3I(Held));
            for (int z = 0; z < Held; z++)
                for (int y = 0; y < Held; y++)
                    for (int x = 0; x < Held; x++)
                    {
                        var p = new Vector3D(x, y, z);
                        double boulder = 17.3 - Vector3D.Distance(p, new Vector3D(50.2, 61.7, 70.4));
                        double slab = Math.Min(3.1 - Math.Abs(Vector3D.Dot(p - new Vector3D(72, 70, 58), Vector3D.Normalize(new Vector3D(0.3, 1.0, -0.2)))), 24.0 - Vector3D.Distance(p, new Vector3D(72, 70, 58)));
                        byte full = (byte)MathHelper.Clamp(127.5 + 127.5 * Math.Max(boulder, slab), 0.0, 255.0);
                        _held[x + Held * (y + Held * z)] = full;
                        var at = new Vector3I(x, y, z);
                        data.Set(MyStorageDataTypeEnum.Content, ref at, full);
                    }

            var storage = new Sandbox.Engine.Voxels.MyOctreeStorage(null, new Vector3I(Held));
            storage.WriteRange(data, MyStorageDataTypeFlags.Content, Vector3I.Zero, new Vector3I(Held - 1), false);

            // Every piece of it, and those round it: sample by sample.
            var piece = new byte[RainGround.Piece.Count];
            MyStorageData kept = null;
            int wrong = 0, read = 0, refused = 0;
            long began = Stopwatch.GetTimestamp();
            for (int z = -1; z <= 8; z++)
                for (int y = -1; y <= 8; y++)
                    for (int x = -1; x <= 8; x++)
                    {
                        if (!RainTops.ReadStored(storage, ref kept, 0, new Vector3I(x, y, z) * 16, piece))
                            refused++;
                        read++;
                        for (int k = 0; k < piece.Length; k++)
                            wrong += piece[k] == HeldAt(x * 16 + (k & 15), y * 16 + (k >> 4 & 15), z * 16 + (k >> 8)) ? 0 : 1;
                    }
            double ms = (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
            Judge(wrong == 0 && refused == 0, "its samples are where they are taken to be, also past its end: " + wrong + " of " + read * piece.Length + " are others (" + N(ms / read * 1000.0, "0") + " us a piece, with this comparing)");

            // And the map made from it, in rain from two sides, the storage turned some way.
            var random = new Random(11);
            foreach (Vector2 lean in new[] { Vector2.Zero, new Vector2(0.8f, -0.5f) })
            {
                MatrixD placed = MatrixD.CreateFromYawPitchRoll(random.NextDouble() * 3.0, random.NextDouble(), random.NextDouble());
                MatrixD into = MatrixD.Invert(placed);
                var middle = new Vector3D(-765432.1, 98765.4, 345678.9);
                into.Translation = new Vector3D(64.3, 63.8, 64.6) - Vector3D.TransformNormal(middle, into);
                Vector3 up = Vector3.Normalize(new Vector3(0.4f, 0.7f, -0.3f)), east = Vector3.Normalize(Vector3.Cross(up, new Vector3(0.3f, 0.2f, 0.9f))), north = Vector3.Cross(up, east);
                var high = new float[RainTops.Side * RainTops.Side];
                var maker = new RainTopsMaker();
                var ground = new Stored(storage, into);
                int firstX = -RainTops.Side / 2, firstY = -RainTops.Side / 2, goes = 1;
                while (!maker.Make(new RainGround[] { ground }, middle, east, north, up, lean, firstX, firstY, 0f, 0.005, high) && goes < 2000)
                    goes++;
                Vector3D rise = Vector3D.TransformNormal((Vector3D)up - (Vector3D)east * lean.X - (Vector3D)north * lean.Y, into);
                int dry = 0, other = 0, far = 0, beyond = 0;
                for (int n = 0; n < 6000; n++)
                {
                    var p = new Vector3D(random.NextDouble() * 60.0 - 30.0, random.NextDouble() * 60.0 - 30.0, random.NextDouble() * 60.0 - 30.0);
                    Vector3D at = Vector3D.Transform(middle + (Vector3D)east * p.X + (Vector3D)north * p.Y + (Vector3D)up * p.Z, into);
                    if (InHeld(at))
                        continue;
                    bool keeps = KeptByHeld(at, rise);
                    dry += keeps ? 1 : 0;
                    int x = (int)Math.Floor(p.X + lean.X * p.Z) - firstX, y = (int)Math.Floor(p.Y + lean.Y * p.Z) - firstY;
                    if (x < 0 || y < 0 || x >= RainTops.Side || y >= RainTops.Side)
                    {
                        beyond++;
                        continue;
                    }

                    if (p.Z < high[y * RainTops.Side + x] == keeps)
                        continue;
                    other++;
                    bool edge = false;
                    for (int k = 0; k < 125 && !edge; k++)
                        edge = KeptByHeld(at + Vector3D.TransformNormal((Vector3D)east * ((k % 5 - 2) * 0.5) + (Vector3D)north * ((k / 5 % 5 - 2) * 0.5) + (Vector3D)up * ((k / 25 - 2) * 0.5), into), rise) != keeps;
                    far += edge ? 0 : 1;
                }

                Judge(far == 0 && dry > 300 && other < 120, "the map made of it, rain leaning " + N(lean.X) + " east and " + N(lean.Y) + " north: of 6000 drops " + N(dry / 60.0, "0.0") + "% are kept off, " + N(other / 60.0, "0.00")
                    + "% taken for the other kind, " + far + " of them not at an edge (" + maker.Pieces + " pieces, " + goes + " goes, " + beyond + " beyond the map)");
            }

            // Dug in by one thread while another reads: no sample may be anything but what was there before or after, and the storage says what was changed.
            BoundingBoxI told = BoundingBoxI.CreateInvalid();
            int tellings = 0;
            storage.RangeChanged += (min, max, what) => { told.Include(min); told.Include(max); tellings++; };
            var hole = new MyStorageData(MyStorageDataTypeFlags.Content);
            hole.Resize(new Vector3I(9));
            hole.ClearContent(0);
            Exception fell = null;
            bool digging = true;
            int reads = 0, odd = 0;
            var reader = new Thread(() =>
            {
                try
                {
                    var mine = new byte[RainGround.Piece.Count];
                    MyStorageData own = null;
                    while (Volatile.Read(ref digging) || reads < 200)
                    {
                        var first = new Vector3I(reads % 4 + 2, reads / 4 % 4 + 2, reads / 16 % 4 + 2) * 16;
                        if (!RainTops.ReadStored(storage, ref own, 0, first, mine))
                            throw new InvalidOperationException("refused");
                        reads++;
                        for (int k = 0; k < mine.Length; k++)
                            odd += mine[k] == 0 || mine[k] == HeldAt(first.X + (k & 15), first.Y + (k >> 4 & 15), first.Z + (k >> 8)) ? 0 : 1;
                    }
                }
                catch (Exception ex)
                {
                    fell = ex;
                }
            });
            reader.Start();
            for (int n = 0; n < 300; n++)
            {
                var first = new Vector3I(36 + n % 30, 44 + n * 7 % 30, 50 + n * 13 % 30);
                storage.WriteRange(hole, MyStorageDataTypeFlags.Content, first, first + 8);
            }

            Volatile.Write(ref digging, false);
            reader.Join();
            Judge(fell == null && odd == 0 && tellings == 300 && told.Min == new Vector3I(36, 44, 50) && told.Max == new Vector3I(73, 81, 87),
                "dug in 300 times while it was read " + reads + " times: " + (fell == null ? "no read fell over" : "a read fell over, " + fell) + ", " + odd + " samples that were neither the old nor the new; it told of " + tellings
                + " changes, from " + told.Min + " to " + told.Max);

            // Closed: not while it is being read, and not read any more after that.
            bool during, after;
            using (VRage.Game.Voxels.StoragePin pin = storage.Pin())
            {
                storage.Close();
                during = !storage.Closed && pin.Valid;
                during &= !RainTops.ReadStored(storage, ref kept, 0, Vector3I.Zero, piece);
            }

            after = storage.Closed && !RainTops.ReadStored(storage, ref kept, 0, Vector3I.Zero, piece);
            Judge(during && after, "closed while it is held: it is not gone before it is let go of, and from then on every read is refused" + (during ? "" : " (NOT so while held)") + (after ? "" : " (NOT so after)"));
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

            // Every shape of armour there is, by the corners that the game itself has for it (they are found by name, which is tried here too): turned any way it fills as many parts.
            int kinds = 0, uneven = 0;
            var filled = new SortedDictionary<int, string>();
            foreach (VRage.Game.MyCubeTopology kind in Enum.GetValues(typeof(VRage.Game.MyCubeTopology)))
            {
                int least = 65, most = -1;
                foreach (Base6Directions.Direction forward in Base6Directions.EnumDirections)
                    foreach (Base6Directions.Direction up in Base6Directions.EnumDirections)
                    {
                        if (forward == up || Base6Directions.GetIntVector(forward) == -Base6Directions.GetIntVector(up))
                            continue;
                        int bits = Bits(RainStops.Hull(RainStops.Corners(kind, new MyBlockOrientation(forward, up))));
                        least = Math.Min(least, bits);
                        most = Math.Max(most, bits);
                    }
                kinds++;
                uneven += least == most ? 0 : 1;
                filled[most] = (filled.TryGetValue(most, out string others) ? others + ", " : "") + kind;
            }

            var list = new List<string>();
            foreach (KeyValuePair<int, string> one in filled)
                list.Add(one.Key + ": " + one.Value);
            Judge(kinds > 30 && uneven == 0 && !filled.ContainsKey(0), "the game's " + kinds + " shapes of armour, each turned 24 ways: " + uneven + " fill more parts one way than another, " + (filled.ContainsKey(0) ? "SOME FILL NONE" : "none fills nothing"));
            Say("         (parts of 64: " + string.Join("; ", list) + ")");

            // A panel a quarter of a metre thick along the top of a cell of 2.5 metres; a rail; a girder; a grating (BlockCover).
            ulong[] cell = Measured(m => Slab(m, new Vector3(0f, 3.6f, 0f), new Vector3(4f, 4f, 4f), null));
            int top = 0, other = 0;
            for (int n = 0; n < 64; n++)
            {
                int level = BlockCover.Get(cell, 0, n);
                top += (n >> 2 & 3) == 3 && level == 3 ? 1 : 0;
                other += (n >> 2 & 3) == 3 ? 0 : level;
            }

            Judge(top == 16 && other == 0, "a thin ceiling fills the " + top + " parts along the top of its cell and " + other + " others: no rain is seen more than 0.6 m under it, where it used to be 2.5");
            cell = Measured(m => Slab(m, new Vector3(0f, 2f, 1.9f), new Vector3(4f, 2.03f, 1.93f), null));
            Judge(Stops(cell) < 0.02, "a rail two centimetres thick stops " + N(100.0 * Stops(cell), "0.0") + "% of the rain through its cell's parts seen from above (its own share: 0.8% of a part's width on its row)");

            // Beams of ten centimetres every 0.6 m along the top of a cell: a sixth of the rain from above.
            cell = Measured(m =>
            {
                for (int k = 0; k < 4; k++)
                    Slab(m, new Vector3(0f, 3.7f, k + 0.42f), new Vector3(4f, 3.86f, k + 0.58f), null);
            });
            double beams = Through(cell);
            Judge(Math.Abs(beams - 5.0 / 6.0) < 0.08, "a girder roof whose beams cover a sixth lets " + N(100.0 * beams, "0") + "% of the rain from above by (it used to be none: a part with faces of a fifth of its area in it was solid)");

            // A plate of grating whose mask is 40% solid in fine bars, as the game's own Grating mask is: three fifths get by, evenly.
            var bars = new byte[256 * 256];
            for (int n = 0; n < bars.Length; n++)
                bars[n] = (n % 256) % 10 < 4 ? (byte)255 : (byte)0;
            var grating = new BlockCover.Mask(bars, 256, 256, 1f);
            cell = Measured(m => Slab(m, new Vector3(0f, 3.8f, 0f), new Vector3(4f, 3.82f, 4f), grating));
            double through = Through(cell);
            int lowest = 3, highest = 0;
            for (int n = 0; n < 64; n++)
            {
                if ((n >> 2 & 3) != 3)
                    continue;
                lowest = Math.Min(lowest, BlockCover.Get(cell, 0, n));
                highest = Math.Max(highest, BlockCover.Get(cell, 0, n));
            }

            Judge(Math.Abs(through - 0.6) < 0.08 && highest < 3, "a grating 40% solid lets " + N(100.0 * through, "0") + "% of the rain from above by, its parts at levels " + lowest + " to " + highest + " (it used to be a plate: none)");
        }

        // A cell measured as BlockCover has it.
        private static ulong[] Measured(Action<BlockCover.Measure> faces)
        {
            var measure = new BlockCover.Measure(Vector3I.One);
            faces(measure);
            return measure.Cells();
        }

        // Of the rain going straight down through a cell's columns of parts, how much gets by, on the whole.
        private static double Through(ulong[] cell)
        {
            double sum = 0.0;
            for (int z = 0; z < 4; z++)
                for (int x = 0; x < 4; x++)
                {
                    double pass = 1.0;
                    for (int y = 0; y < 4; y++)
                        pass *= 1.0 - BlockCover.Levels[BlockCover.Get(cell, 0, x + 4 * y + 16 * z)];
                    sum += pass;
                }

            return sum / 16.0;
        }

        private static double Stops(ulong[] cell) => 1.0 - Through(cell);

        private static void Slab(BlockCover.Measure measure, Vector3 low, Vector3 high, BlockCover.Mask mask)
        {
            var corner = new Vector3[8];
            for (int n = 0; n < 8; n++)
                corner[n] = new Vector3((n & 1) == 0 ? low.X : high.X, (n & 2) == 0 ? low.Y : high.Y, (n & 4) == 0 ? low.Z : high.Z);
            int[] sides = { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };
            for (int n = 0; n < sides.Length; n += 3)
            {
                Vector3 a = corner[sides[n]], b = corner[sides[n + 1]], c = corner[sides[n + 2]];
                // (On a mask, by where the corner is across the slab's top: the bars run one way.)
                measure.Add(a, b, c, mask, new Vector2(a.X, a.Z) * 0.25f, new Vector2(b.X, b.Z) * 0.25f, new Vector2(c.X, c.Z) * 0.25f);
            }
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
            public ulong[] Cells;       // two words a cell (BlockCover.Put)
            public int AtX;

            // `parts`: which of a cell's parts; `cover`: how much of the rain each of them stops (1: solid; less: by BlockCover.Level, part by part).
            public void Fill(Vector3I low, Vector3I high, ulong parts = ulong.MaxValue, float cover = 1f)
            {
                for (int z = low.Z; z <= high.Z; z++)
                    for (int y = low.Y; y <= high.Y; y++)
                        for (int x = low.X; x <= high.X; x++)
                        {
                            int cell = x + Dims.X * (y + Dims.Y * z);
                            for (int part = 0; part < 64; part++)
                            {
                                if ((parts >> part & 1) != 0)
                                    BlockCover.Put(Cells, cell, part, cover >= 1f ? 3 : BlockCover.Level(cover, cell * 64 + part));
                            }
                        }
            }

            // The level of the part a place in its cells is in, and which part that is (-1: outside).
            public int Level(Vector3D cell, out int which)
            {
                int x = (int)Math.Floor(cell.X * 4.0), y = (int)Math.Floor(cell.Y * 4.0), z = (int)Math.Floor(cell.Z * 4.0);
                which = -1;
                if (x < 0 || y < 0 || z < 0 || x >= Dims.X * 4 || y >= Dims.Y * 4 || z >= Dims.Z * 4)
                    return 0;
                int at = (x >> 2) + Dims.X * ((y >> 2) + Dims.Y * (z >> 2)), part = (x & 3) + ((y & 3) << 2) + ((z & 3) << 4);
                which = at * 64 + part;
                return BlockCover.Get(Cells, at, part);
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
            return new Made { Name = name, World = world, Size = size, Min = new Vector3I(-dims.X / 2, 0, -dims.Z / 2), Dims = dims, Goes = goes, Cells = new ulong[2 * dims.X * dims.Y * dims.Z] };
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
            // A roof of grating 40% solid, and one of girders that cover a sixth, each in the top quarter of its cells, side by side over a yard.
            Made grating = New("grating roof", camera + new Vector3D(-12, 5, -18), new Vector3(0.2f, 0f, 0f), 2.5, new Vector3I(8, 2, 8), Vector3.Zero);
            grating.Fill(new Vector3I(0, 1, 0), new Vector3I(7, 1, 7), TopLayer(), 0.40f);
            Made girders = New("girder roof", camera + new Vector3D(14, 6, 16), new Vector3(-0.3f, 0f, 0f), 2.5, new Vector3I(8, 2, 8), Vector3.Zero);
            girders.Fill(new Vector3I(0, 1, 0), new Vector3I(7, 1, 7), TopLayer(), 1f / 6f);
            var made = new[] { hall, bridge, small, ship, grating, girders };

            int wide = 0, high = 1, deep = 1;
            foreach (Made one in made)
            {
                one.AtX = wide;
                wide += one.Dims.X;
                high = Math.Max(high, one.Dims.Y);
                deep = Math.Max(deep, one.Dims.Z);
            }

            var all = new ulong[2 * wide * high * deep];
            foreach (Made one in made)
                for (int z = 0; z < one.Dims.Z; z++)
                    for (int y = 0; y < one.Dims.Y; y++)
                        Array.Copy(one.Cells, 2 * one.Dims.X * (y + one.Dims.Y * z), all, 2 * (one.AtX + wide * (y + high * z)), 2 * one.Dims.X);

            var random = new Random(11);
            var places = new Vector4[65536];
            for (int n = 0; n < places.Length; n++)
                places[n] = new Vector4((float)(random.NextDouble() * 100.0 - 50.0), (float)(random.NextDouble() * 60.0 - 8.0), (float)(random.NextDouble() * 100.0 - 50.0), 0f);

            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            {
                // Each by itself, and then all of them at once. (The shader takes six grids at most.)
                for (int pass = 0; pass <= made.Length; pass++)
                {
                    Made[] now = pass < made.Length ? new[] { made[pass] } : made;
                    for (int n = 0; n < now.Length; n++)
                        RainStops.Lay(n, MatrixD.Invert(now[n].World), now[n].Size, now[n].Min, now[n].Dims, now[n].AtX, camera, falls - now[n].Goes);
                    float[] says = Ask(device, now.Length, all, wide, high, deep, places, 1, out _);

                    int dry = 0, wrong = 0, far = 0, under = 0;
                    double kept = 0.0, said = 0.0;
                    string first = null;
                    for (int n = 0; n < places.Length; n++)
                    {
                        var place = new Vector3D(places[n].X, places[n].Y, places[n].Z);
                        double truth = KeptOff(now, camera, place, falls);
                        dry += truth > 0.99 ? 1 : 0;
                        if (truth > 0.01 && truth < 0.99)
                        {
                            under++;
                            kept += truth;
                            said += says[n];
                        }

                        if (Math.Abs(truth - says[n]) < 0.02)
                            continue;
                        wrong++;

                        // (At the very edge of a part the steps of the plain way can go past a corner of it: is it otherwise a hand's breadth to one side?)
                        bool edge = false;
                        for (int k = 0; k < 6 && !edge; k++)
                            edge = Math.Abs(KeptOff(now, camera, place + new Vector3D(k == 0 ? 0.05 : k == 1 ? -0.05 : 0, k == 2 ? 0.05 : k == 3 ? -0.05 : 0, k == 4 ? 0.05 : k == 5 ? -0.05 : 0), falls) - truth) > 0.02;
                        if (!edge)
                        {
                            far++;
                            first = first ?? "at " + place + " " + N(truth) + " against " + N(says[n]);
                        }
                    }

                    string name = pass < made.Length ? made[pass].Name : "all " + made.Length + " together";
                    Judge(wrong < places.Length / 200 && far == 0 && dry + under > 50, name + ": of " + places.Length + " drops " + N(100.0 * dry / places.Length, "0.0") + "% are kept off wholly, " + N(100.0 * under / places.Length, "0.0") + "% in part, "
                        + N(100.0 * wrong / places.Length, "0.000") + "% said otherwise, " + far + " of them not at an edge" + (first != null ? " (" + first + ")" : ""));
                    if (under > 50)
                        Say("         under open work there " + N(100.0 * (1.0 - kept / under), "0") + "% of the rain gets by (the shader: " + N(100.0 * (1.0 - said / under), "0") + "%)");
                }

                // What a question costs: all of them, a hundred thousand drops and some, over and over.
                for (int n = 0; n < made.Length; n++)
                    RainStops.Lay(n, MatrixD.Invert(made[n].World), made[n].Size, made[n].Min, made[n].Dims, made[n].AtX, camera, falls - made[n].Goes);
                int rounds = hardware ? 4000 : 100;
                Ask(device, 0, all, wide, high, deep, places, rounds, out double none);
                Ask(device, made.Length, all, wide, high, deep, places, rounds, out double took);
                Say("         a question of a drop with " + made.Length + " grids near: " + N((took - none) * 1e6 / rounds / places.Length, "0.00") + " ns on " + (hardware ? "the graphics card" : "the processor standing in for the card")
                    + ", so " + N((took - none) / rounds * 100000.0 / places.Length, "0.0000") + " ms for 100,000 drops (" + N(took, "0.0") + " ms for " + rounds + " rounds of " + places.Length + ", " + N(none, "0.0") + " ms with no grid near)");
            }
        }

        // The plain truth: up the way the rain goes past each grid, a twentieth of a part at a time; each part met lets by what its level does. How much is stopped.
        private static double KeptOff(Made[] grids, Vector3D camera, Vector3D place, Vector3 falls)
        {
            double through = 1.0;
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

                // (Each step goes through a twentieth of a part's depth along the way: so it lets by that power of what the part does.)
                for (double t = from; t < to; t += 0.0125)
                {
                    int level = grid.Level(cell + up * t, out int which);
                    if (level == 3)
                        return 1.0;
                    through *= Math.Pow(1.0 - BlockCover.Levels[level], 0.05);
                }
            }

            return 1.0 - through;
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
                rooms = new Texture3D(device, new Texture3DDescription { Width = wide, Height = high, Depth = deep, MipLevels = 1, Format = Format.R32G32B32A32_UInt, Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource },
                    new[] { new SharpDX.DataBox((IntPtr)from, wide * 16, wide * high * 16) });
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
