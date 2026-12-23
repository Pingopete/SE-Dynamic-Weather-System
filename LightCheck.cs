using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// The check of the light from all round (tools\light-check.ps1; the game never runs this). A made-up place, a base with a hangar, a room with a window and a
    /// closed room, and a ship, each lying its own way, on level ground, is given to LightLattice as the game gives it its own. At places on floors, walls and ground the answer the
    /// game's lighting would get (LightRead.hlsli) is held against the truth: light followed path by path with a tracer of its own, here, on the processor, that shares nothing with the shaders.
    /// What differs is the method, not the shapes: both see the same parts of 0.6 m. (How near those come to the real blocks was measured on the bench: papers 6 and 8.)
    ///
    /// LightCheck.Draw.cs runs the game's own lighting shader, as it is patched, on the same place: what it costs and how it looks.
    /// </summary>
    internal static partial class LightCheck
    {
        // ---- the made-up place ----------------------------------------------------------------------------------------

        /// <summary>One thing made of cells, lying its own way.</summary>
        internal sealed class Thing
        {
            public long Id;
            public double Size;
            public Vector3I Min, Dims;
            public MatrixD World, Inv;
            public ulong[] Cells;
            public uint[] Bright;
            public bool Away;
            public Vector3 Velocity;

            public Thing(long id, double size, Vector3I min, Vector3I dims, MatrixD world)
            {
                Id = id;
                Size = size;
                Min = min;
                Dims = dims;
                Cells = new ulong[2 * dims.X * dims.Y * dims.Z];
                Bright = new uint[dims.X * dims.Y * dims.Z];
                Place(world);
            }

            public void Place(MatrixD world)
            {
                World = world;
                Inv = MatrixD.Invert(world);
            }

            // Fills parts (four to a cell each way), counted from the lowest cell's side, from a to b without b.
            public void Fill(int x0, int y0, int z0, int x1, int y1, int z1, int level, uint colour)
            {
                for (int z = z0; z < z1; z++)
                    for (int y = y0; y < y1; y++)
                        for (int x = x0; x < x1; x++)
                        {
                            int cell = (x >> 2) + Dims.X * ((y >> 2) + Dims.Y * (z >> 2)), part = (x & 3) + 4 * (y & 3) + 16 * (z & 3);
                            int shift = (part & 31) * 2, word = cell * 2 + (part >> 5);
                            Cells[word] = Cells[word] & ~(3UL << shift) | (ulong)level << shift;
                            if (level > 0)
                                Bright[cell] = colour;
                        }
            }

            public int Level(int x, int y, int z)
            {
                int cell = (x >> 2) + Dims.X * ((y >> 2) + Dims.Y * (z >> 2)), part = (x & 3) + 4 * (y & 3) + 16 * (z & 3);
                return (int)(Cells[cell * 2 + (part >> 5)] >> (part & 31) * 2) & 3;
            }

            /// <summary>A place on or in it, in parts from its lowest corner, as a place in the world.</summary>
            public Vector3D At(double x, double y, double z) => Vector3D.Transform((new Vector3D(x, y, z) / 4.0 + (Vector3D)Min - 0.5) * Size, World);
            public Vector3D Way(double x, double y, double z) => Vector3D.TransformNormal(new Vector3D(x, y, z), World);
        }

        internal static uint Colour(double r, double g, double b) => (uint)(r * 255.0 + 0.5) | (uint)(g * 255.0 + 0.5) << 8 | (uint)(b * 255.0 + 0.5) << 16 | 0xff000000u;

        internal static Thing Base, Ship;
        internal static readonly List<Thing> Things = new List<Thing>();
        internal static Vector3 Sun, Beam, GroundGives;
        internal static int Weather;                    // 0 a clear noon, 1 a closed sheet, 2 a low red sun, 3 a moon without air with an orange planet in its black sky
        internal static bool Fog;

        // The base: 24 x 6 x 20 cells, its floor slab on the ground. West a hangar of 12 x 4 x 14 cells open to the south, beside it a room with a pane to the
        // south, and behind that a closed one. The ship stands in front of the hangar on two skids, a cell over the ground.
        internal static void Build(bool shipNear = true)
        {
            uint grey = Colour(0.45, 0.45, 0.45), red = Colour(0.5, 0.12, 0.08), pale = Colour(0.62, 0.6, 0.55), dark = Colour(0.2, 0.22, 0.25);
            Things.Clear();
            Base = new Thing(11, 2.5, new Vector3I(-3, 2, -5), new Vector3I(24, 6, 20), Laid(new Vector3D(1000.0, 0.0, -300.0), 20.0, (2 - 0.5) * 2.5));
            Base.Fill(0, 0, 0, 96, 4, 80, 3, grey);                 // the slab
            Base.Fill(0, 20, 0, 96, 22, 60, 3, pale);               // the roof, half a cell thick (1.25 m)
            Base.Fill(0, 4, 0, 2, 20, 60, 3, pale);                 // west wall
            Base.Fill(94, 4, 0, 96, 20, 60, 3, pale);               // east wall
            Base.Fill(0, 4, 0, 96, 20, 2, 3, pale);                 // north wall (its back)
            Base.Fill(50, 4, 0, 52, 20, 60, 3, red);                // between hangar and rooms
            Base.Fill(52, 4, 58, 94, 20, 60, 3, pale);              // the rooms' south wall
            Base.Fill(60, 8, 58, 84, 16, 60, 1, dark);              // with a pane of 15 x 5 m in it
            Base.Fill(52, 4, 24, 94, 20, 26, 3, pale);              // and behind it a closed room
            Things.Add(Base);
            if (!shipNear)
                return;
            Ship = new Thing(12, 2.5, new Vector3I(0, 0, 0), new Vector3I(8, 4, 12), Laid(Vector3D.Zero, 62.0, 0.5 * 2.5));
            Ship.Fill(0, 4, 0, 32, 12, 48, 3, dark);
            Ship.Fill(8, 12, 8, 24, 16, 40, 3, dark);
            Ship.Fill(4, 0, 4, 6, 4, 44, 3, dark);
            Ship.Fill(26, 0, 4, 28, 4, 44, 3, dark);
            Ship.Place(Laid(Base.At(30, 0, 116), 62.0, 0.5 * 2.5));
            Things.Add(Ship);
        }

        private static MatrixD Laid(Vector3D at, double turn, double up)
        {
            MatrixD world = MatrixD.CreateRotationY(turn * Math.PI / 180.0);
            world.Translation = new Vector3D(at.X, up, at.Z);
            return world;
        }

        // ---- its sky ----------------------------------------------------------------------------------------------------

        internal static void Light(int weather)
        {
            Weather = weather;
            GroundGives = new Vector3(0.175f, 0.16f, 0.085f);
            double high = (weather == 2 ? 8.0 : 50.0) * Math.PI / 180.0, round = 200.0 * Math.PI / 180.0;
            Sun = new Vector3((float)(Math.Cos(high) * Math.Sin(round)), (float)Math.Sin(high), (float)(Math.Cos(high) * -Math.Cos(round)));
            Beam = weather == 0 ? new Vector3(3.14f, 3.0f, 2.85f) * 16f : weather == 2 ? new Vector3(2.2f, 1.0f, 0.35f) * 16f : Vector3.Zero;      // (the moon's is its night: only the planet)
        }

        // The planet in the moon's sky: twenty degrees to each side of its middle, thirty-five over the ground.
        private static readonly Vector3 Ball = Vector3.Normalize(new Vector3(0.35f, 0.62f, 0.72f));
        private static readonly double BallCos = Math.Cos(20.0 * Math.PI / 180.0);
        private static readonly Vector3 BallGives = new Vector3(0.40f, 0.20f, 0.09f);

        internal static Vector3D SkyFrom(Vector3D d)
        {
            if (Weather == 3)
                return Vector3D.Dot(d, (Vector3D)Ball) > BallCos ? (Vector3D)BallGives : Vector3D.Zero;
            double up = Math.Max(d.Y, 0.0), near = Math.Max(Vector3D.Dot(d, (Vector3D)Sun), 0.0);
            if (Weather == 1)
                return new Vector3D(0.95, 0.98, 1.0) * (4.5 * (1.0 + 2.0 * up) / 3.0);
            if (Weather == 2)
                return new Vector3D(0.28, 0.42, 0.75) * (1.2 * (0.5 + 0.5 * up)) + new Vector3D(2.6, 1.0, 0.25) * (3.0 * Math.Pow(near, 5.0) * Math.Exp(-3.0 * up));
            return new Vector3D(0.35, 0.62, 1.25) * (2.2 * (1.0 + 1.2 * Math.Exp(-4.0 * up))) + new Vector3D(1.0, 0.95, 0.85) * (5.0 * Math.Pow(near, 12.0));
        }

        internal static Vector3D ProbeWay(double u, double v)
        {
            double lon = (u - 0.5) * 2.0 * Math.PI, lat = (0.5 - v) * Math.PI;
            return new Vector3D(Math.Cos(lat) * Math.Cos(lon), Math.Sin(lat), Math.Cos(lat) * Math.Sin(lon));
        }

        private static Texture2D _sky;
        private static ShaderResourceView _skyView;

        internal static double SkyTimes = 1.0;          // (what the sky that is sent is multiplied by: LightCheck.Often.cs)

        internal static void SendSky(Device device)
        {
            var texels = new VRageMath.PackedVector.HalfVector4[128 * 64];
            for (int y = 0; y < 64; y++)
                for (int x = 0; x < 128; x++)
                {
                    Vector3D way = ProbeWay((x + 0.5) / 128.0, (y + 0.5) / 64.0), l = way.Y > 0.0 ? SkyFrom(way) * SkyTimes : Vector3D.Zero;
                    texels[x + 128 * y] = new VRageMath.PackedVector.HalfVector4((float)l.X, (float)l.Y, (float)l.Z, 1f);
                }

            if (_sky == null)
            {
                _sky = new Texture2D(device, new Texture2DDescription { Width = 128, Height = 64, ArraySize = 1, MipLevels = 1, Format = Format.R16G16B16A16_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource });
                _skyView = new ShaderResourceView(device, _sky);
            }

            device.ImmediateContext.UpdateSubresource(texels, _sky, 0, 128 * 8);
        }

        // ---- the truth ----------------------------------------------------------------------------------------------------

        private static readonly double[] Lets = { 1.0, 0.85, 0.4, 0.0 };

        // The nearest thing solid along a line through one thing's parts, part by part. `through`: what the half open ones on the way let by.
        private static bool Meets(Thing thing, Vector3D from, Vector3D way, double most, out double far, out Vector3D normal, out uint colour, ref double through)
        {
            Vector3D p = (Vector3D.Transform(from, thing.Inv) / thing.Size - (Vector3D)thing.Min + 0.5) * 4.0, d = Vector3D.TransformNormal(way, thing.Inv);
            double part = thing.Size / 4.0;
            Vector3I dims = thing.Dims * 4;
            double enter = 0.0, leave = most / part;
            int side = -1;
            far = most;
            normal = default;
            colour = 0;
            for (int k = 0; k < 3; k++)
            {
                double dk = d.GetDim(k), pk = p.GetDim(k);
                if (Math.Abs(dk) < 1e-12)
                {
                    if (pk < 0.0 || pk >= Dim(dims, k))
                        return false;
                    continue;
                }

                double a = -pk / dk, b = (Dim(dims, k) - pk) / dk;
                if (a > b)
                    (a, b) = (b, a);
                if (a > enter)
                {
                    enter = a;
                    side = k;
                }

                leave = Math.Min(leave, b);
            }

            if (enter >= leave)
                return false;
            double t = enter;
            Vector3D at = p + d * (t + 1e-7);
            var c = new int[3];
            var next = new double[3];
            var step = new double[3];
            var go = new int[3];
            for (int k = 0; k < 3; k++)
            {
                c[k] = Math.Min(Math.Max((int)Math.Floor(at.GetDim(k)), 0), Dim(dims, k) - 1);
                double dk = d.GetDim(k);
                go[k] = dk > 0.0 ? 1 : -1;
                step[k] = Math.Abs(dk) < 1e-12 ? double.PositiveInfinity : 1.0 / Math.Abs(dk);
                next[k] = Math.Abs(dk) < 1e-12 ? double.PositiveInfinity : ((dk > 0.0 ? c[k] + 1 : c[k]) - p.GetDim(k)) / dk;
            }

            while (t < leave)
            {
                int level = thing.Level(c[0], c[1], c[2]);
                int axis = next[0] < next[1] ? next[0] < next[2] ? 0 : 2 : next[1] < next[2] ? 1 : 2;
                if (level == 3)
                {
                    far = t * part;
                    Vector3D n = Vector3D.Zero;
                    if (side < 0)
                        n = -d;
                    else
                        n.SetDim(side, -go[side]);
                    normal = Vector3D.Normalize(Vector3D.TransformNormal(n, thing.World));
                    colour = thing.Bright[(c[0] >> 2) + thing.Dims.X * ((c[1] >> 2) + thing.Dims.Y * (c[2] >> 2))];
                    return true;
                }

                if (level > 0)
                    through *= Math.Pow(Lets[level], Math.Min(next[axis], leave) - t);
                t = next[axis];
                next[axis] += step[axis];
                c[axis] += go[axis];
                side = axis;
                if (c[axis] < 0 || c[axis] >= Dim(dims, axis))
                    return false;
            }

            return false;
        }

        private static int Dim(Vector3I v, int k) => k == 0 ? v.X : k == 1 ? v.Y : v.Z;

        internal static bool Nearest(Vector3D from, Vector3D way, double most, out double far, out Vector3D normal, out Vector3D gives, ref double through)
        {
            bool hit = false;
            far = most;
            normal = default;
            gives = default;
            if (way.Y < -1e-9 && -from.Y / way.Y < most)
            {
                hit = true;
                far = -from.Y / way.Y;
                normal = new Vector3D(0, 1, 0);
                gives = (Vector3D)GroundGives;
            }

            foreach (Thing thing in Things)
            {
                double by = 1.0;
                if (!thing.Away && Meets(thing, from, way, far, out double t, out Vector3D n, out uint colour, ref by) && t < far)
                {
                    hit = true;
                    far = t;
                    normal = n;
                    gives = new Vector3D(colour & 255, colour >> 8 & 255, colour >> 16 & 255) / 255.0;
                }

                if (!thing.Away)
                    through *= by;
            }

            return hit;
        }

        private static readonly ThreadLocal<Random> Dice = new ThreadLocal<Random>(() => new Random(Interlocked.Increment(ref _seed)));
        private static int _seed = 7;

        /// <summary>The light falling on a surface from all round (over pi: as a white one would show it), by following `paths` paths. Without what the sun gives it straight.</summary>
        internal static Vector3D Truth(Vector3D at, Vector3D normal, int paths)
        {
            Vector3D sum = Vector3D.Zero;
            Random dice = Dice.Value;
            for (int n = 0; n < paths; n++)
            {
                Vector3D p = at + normal * 1e-3, facing = normal, carries = Vector3D.One;
                for (int bounce = 0; bounce < 10; bounce++)
                {
                    Vector3D way = Cosine(facing, dice, n, paths, bounce == 0);
                    double through = 1.0;
                    if (!Nearest(p, way, 2000.0, out double far, out Vector3D wall, out Vector3D gives, ref through))
                    {
                        sum += carries * (way.Y > 0.0 ? SkyFrom(way) : Vector3D.Zero) * through;
                        break;
                    }

                    carries *= gives * through;
                    p += way * far + wall * 1e-3;
                    facing = wall;
                    double lit = Vector3D.Dot(wall, (Vector3D)Sun);
                    if (lit > 0.0 && Beam.X > 0f)
                    {
                        double by = 1.0;
                        if (!Nearest(p, (Vector3D)Sun, 2000.0, out _, out _, out _, ref by))
                            sum += carries * (Vector3D)Beam * (lit * by / Math.PI);
                    }

                    if (Math.Max(carries.X, Math.Max(carries.Y, carries.Z)) < 1e-4)
                        break;
                }
            }

            return sum / paths;
        }

        private static Vector3D Cosine(Vector3D n, Random dice, int k, int of, bool first)
        {
            double u = first ? (k + dice.NextDouble()) / of : dice.NextDouble(), a = first ? k * 2.39996323 + dice.NextDouble() * 0.3 : dice.NextDouble() * 2.0 * Math.PI, r = Math.Sqrt(u);
            Vector3D side = Vector3D.Normalize(Math.Abs(n.X) < 0.5 ? Vector3D.Cross(n, new Vector3D(1, 0, 0)) : Vector3D.Cross(n, new Vector3D(0, 1, 0))), other = Vector3D.Cross(n, side);
            return side * (Math.Cos(a) * r) + other * (Math.Sin(a) * r) + n * Math.Sqrt(Math.Max(1.0 - u, 0.0));
        }

        // ---- the places it is held against the truth at -------------------------------------------------------------------

        internal sealed class Spot
        {
            public string Where;
            public Vector3D At, Normal;
            public Vector3D True;
        }

        private static List<Spot> Spots()
        {
            var all = new List<Spot>();
            var dice = new Random(3);
            Action<string, Thing, double, double, double, double, double, double, double, double, double> over = (where, thing, x0, x1, y0, y1, z0, z1, nx, ny, nz) =>
            {
                for (int n = 0; n < 10; n++)
                    all.Add(new Spot { Where = where, At = thing.At(x0 + (x1 - x0) * dice.NextDouble(), y0 + (y1 - y0) * dice.NextDouble(), z0 + (z1 - z0) * dice.NextDouble()), Normal = thing.Way(nx, ny, nz) });
            };
            over("open ground", Base, 20, 80, 0, 0, 170, 220, 0, 1, 0);
            over("ground by a wall", Base, -14, -1, 0, 0, 10, 50, 0, 1, 0);
            over("outer wall", Base, 0, 0, 6, 18, 8, 50, -1, 0, 0);
            over("roof", Base, 6, 90, 22, 22, 6, 54, 0, 1, 0);
            over("before the hangar", Base, 8, 44, 4, 4, 62, 78, 0, 1, 0);
            over("hangar floor, front", Base, 6, 46, 4, 4, 36, 58, 0, 1, 0);
            over("hangar floor, back", Base, 6, 46, 4, 4, 4, 22, 0, 1, 0);
            over("hangar wall", Base, 2, 2, 6, 18, 8, 50, 1, 0, 0);
            over("hangar ceiling", Base, 6, 46, 20, 20, 10, 50, 0, -1, 0);
            over("window room, floor", Base, 56, 90, 4, 4, 30, 56, 0, 1, 0);
            over("window room, wall", Base, 56, 90, 6, 18, 26, 26, 0, 0, 1);
            over("closed room", Base, 56, 90, 4, 4, 4, 22, 0, 1, 0);
            if (Things.Count > 1 && !Ship.Away)
            {
                foreach (Spot spot in UnderShip(dice, "under the ship", 6, 26, 6, 42))
                    all.Add(spot);
                foreach (Spot spot in UnderShip(dice, "beside the ship", -16, -2, 6, 42))
                    all.Add(spot);
                over("ship's belly", Ship, 8, 24, 4, 4, 6, 42, 0, -1, 0);
                over("ship's side", Ship, 0, 0, 5, 11, 6, 42, -1, 0, 0);
            }

            // (Slanted, as a person's shoulder is: in the open middle of the hangar and of the window room.)
            for (int n = 0; n < 10; n++)
            {
                double a = dice.NextDouble() * 6.283, y = dice.NextDouble() * 1.6 - 0.8, r = Math.Sqrt(1.0 - y * y);
                all.Add(new Spot { Where = "a person in the hangar", At = Base.At(26 + n, 7, 24 + 2 * n), Normal = Base.Way(Math.Cos(a) * r, y, Math.Sin(a) * r) });
                all.Add(new Spot { Where = "a person in the room", At = Base.At(60 + 2 * n, 7, 34 + n), Normal = Base.Way(Math.Cos(a) * r, y, Math.Sin(a) * r) });
            }

            return all;
        }

        private static IEnumerable<Spot> UnderShip(Random dice, string where, double x0, double x1, double z0, double z1)
        {
            for (int n = 0; n < 10; n++)
            {
                Vector3D at = Ship.At(x0 + (x1 - x0) * dice.NextDouble(), 0, z0 + (z1 - z0) * dice.NextDouble());
                at.Y = 0.0;
                yield return new Spot { Where = where, At = at, Normal = new Vector3D(0, 1, 0) };
            }
        }

        // ---- what the plugin is told ------------------------------------------------------------------------------------

        internal static LightLattice.Told Tell(Vector3D camera, LightLattice.Told had = null)
        {
            var told = new LightLattice.Told { Camera = camera, CameraThen = camera - Lags, Sky = _skyView, Sun = Sun, Up = new Vector3(0f, 1f, 0f), Beam = Beam, Ground = GroundGives };
            int wide = Things.Sum(t => t.Dims.X), high = Things.Max(t => t.Dims.Y), deep = Things.Max(t => t.Dims.Z), x0 = 0;
            var blocks = new FallShadow.Blocks { X = wide, Y = high, Z = deep, Light = new ulong[2 * wide * high * deep], Bright = new uint[wide * high * deep] };
            foreach (Thing thing in Things)
            {
                for (int z = 0; z < thing.Dims.Z; z++)
                    for (int y = 0; y < thing.Dims.Y; y++)
                    {
                        int from = thing.Dims.X * (y + thing.Dims.Y * z), to = x0 + wide * (y + high * z);
                        Array.Copy(thing.Cells, 2 * from, blocks.Light, 2 * to, 2 * thing.Dims.X);
                        Array.Copy(thing.Bright, from, blocks.Bright, to, thing.Dims.X);
                    }

                if (!thing.Away)
                    told.Grids[told.Count++] = new FallShadow.Grid { Id = thing.Id, WorldInv = thing.Inv, Size = thing.Size, Min = thing.Min, Dims = thing.Dims, AtX = x0, Velocity = thing.Velocity };
                x0 += thing.Dims.X;
            }

            blocks.Cells = blocks.Light;
            told.Blocks = blocks;
            if (WithLand)
                told.Land = Ground(camera);
            if (Weather == 3)
            {
                told.Sky = null;
                told.Bare = true;
                told.DiscCount = 1;
                told.Discs[0] = new Vector4(Ball, (float)BallCos);
                told.Discs[1] = new Vector4(BallGives, 0f);
            }

            // (WS_LIGHT_BOUNCE: "Bounce light" and "Bounce colour" as set, the second left out: 1.)
            float[] bounce = Set("WS_LIGHT_BOUNCE");
            told.Bounce = bounce.Length > 0 ? bounce[0] : 1f;
            told.BounceColour = bounce.Length > 1 ? bounce[1] : 1f;
            return told;
        }

        // How much the game's corner darkening finds open, the third number of WS_LIGHT_SHADE (left out: all of it).
        private static byte Open
        {
            get
            {
                float[] shade = Set("WS_LIGHT_SHADE");
                return (byte)(shade.Length > 2 ? 255f * shade[2] : 255f);
            }
        }

        private static float[] Set(string name)
        {
            string said = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrEmpty(said) ? new float[0] : said.Split(',').Select(s => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        }

        internal static bool WithLand = true;
        internal static double GroundTurn = 0.6;        // how the land's axes lie, and which set of axes it is (another number: all of the land is begun anew)
        internal static long GroundFrame = 1;
        internal static Vector3D Lags;                  // how far the camera has gone since the grids were placed (the same check)
        private static LightLattice.LandBox _ground;

        // The level ground as the plugin reads rock: parts that are solid where their middle lies under it, in axes of its own turned against everything else.
        private static LightLattice.LandBox Ground(Vector3D camera)
        {
            const double size = 2.5;
            MatrixD world = MatrixD.CreateRotationY(GroundTurn);
            world.Translation = new Vector3D(900.0, 0.37, -200.0);
            MatrixD inv = MatrixD.Invert(world);
            Vector3D at = Vector3D.Transform(camera, inv) / size;
            var min = new Vector3I((int)Math.Floor(at.X / 4.0) * 4 - 32, (int)Math.Floor(at.Y / 4.0) * 4 - 14, (int)Math.Floor(at.Z / 4.0) * 4 - 32);
            if (_ground != null && _ground.Min == min && _ground.Frame == GroundFrame)
            {
                _ground.Focus = camera;
                return _ground;
            }

            var dims = new Vector3I(64, 28, 64);
            var parts = new FallShadow.Blocks { X = dims.X, Y = dims.Y, Z = dims.Z, Light = new ulong[2 * dims.X * dims.Y * dims.Z], Bright = new uint[dims.X * dims.Y * dims.Z] };
            uint colour = Colour(GroundGives.X, GroundGives.Y, GroundGives.Z);
            // (The check of every cube, LightCheck.Cubes.cs: hills, so that the ground lies slanting through the cubes of the lattices and comes up into what stands on it.)
            if (GroundRelief != 0.0)
            {
                for (int z = 0; z < dims.Z * 4; z++)
                    for (int y = 0; y < dims.Y * 4; y++)
                        for (int x = 0; x < dims.X * 4; x++)
                        {
                            Vector3D part = Vector3D.Transform((new Vector3D(x + 0.5, y + 0.5, z + 0.5) / 4.0 + (Vector3D)min - 0.5) * size, world);
                            bool rock = part.Y < GroundRelief * (Math.Sin(part.X * 0.55) * Math.Cos(part.Z * 0.43) + 0.4 * Math.Sin(part.X * 1.9 + part.Z * 1.3));
                            // (And what is dug out of it and heaped on it, each a ball of three metres.)
                            if (GroundPit.HasValue && (part - GroundPit.Value).LengthSquared() < 9.0)
                                rock = false;
                            if (GroundHeap.HasValue && (part - GroundHeap.Value).LengthSquared() < 9.0)
                                rock = true;
                            if (!rock)
                                continue;
                            int cell = (x >> 2) + dims.X * ((y >> 2) + dims.Y * (z >> 2)), one = (x & 3) + 4 * (y & 3) + 16 * (z & 3);
                            parts.Light[2 * cell + (one >> 5)] |= 3UL << (one & 31) * 2;
                            parts.Bright[cell] = colour;
                        }

                return _ground = new LightLattice.LandBox { Parts = parts, Frame = GroundFrame, WorldInv = inv, Size = size, Min = min, Focus = camera };
            }

            for (int y = 0; y < dims.Y * 4; y++)
            {
                if (((y + 0.5) / 4.0 + min.Y - 0.5) * size + world.Translation.Y >= 0.0)
                    break;
                for (int z = 0; z < dims.Z; z++)
                    for (int x = 0; x < dims.X; x++)
                    {
                        int cell = x + dims.X * (y / 4 + dims.Y * z);
// (A layer: four parts in a row, in each of the four rows of z.)
                        for (int part = (y & 3) * 4; part < 64; part += 16)
                            parts.Light[2 * cell + (part >> 5)] |= 0xffUL << (part & 31) * 2;
                        parts.Bright[cell] = colour;
                    }
            }

            return _ground = new LightLattice.LandBox { Parts = parts, Frame = GroundFrame, WorldInv = inv, Size = size, Min = min, Focus = camera };
        }

        // ---- asking the plugin's own shader at the places ---------------------------------------------------------------

        private const string AskText = "SamplerState LinearSampler : register(s2);\n#include \"LightRead.hlsli\"\n"
            + "StructuredBuffer<float4> Places : register(t0);\nRWStructuredBuffer<float4> Says : register(u0);\n"
            + "[numthreads(64, 1, 1)] void main(uint3 i : SV_DispatchThreadID)\n{\n    uint n, w; Places.GetDimensions(n, w); if (i.x * 2 >= n) return;\n"
            + "    LLLight l = LLAsk(Places[i.x * 2].xyz, Places[i.x * 2 + 1].xyz, Places[i.x * 2 + 1].xyz);\n"
            + "    Says[i.x * 2] = float4(l.falls, l.room); Says[i.x * 2 + 1] = float4(LLOpenSky(Places[i.x * 2 + 1].xyz), l.open);\n}\n";

        internal static Vector4[] Answers(Device device, Vector3D camera, List<Spot> spots)
        {
            DeviceContext c = device.ImmediateContext;
            var places = new Vector4[spots.Count * 2];
            for (int n = 0; n < spots.Count; n++)
            {
                places[n * 2] = new Vector4((Vector3)(spots[n].At - camera), 0f);
                places[n * 2 + 1] = new Vector4((Vector3)spots[n].Normal, 0f);
            }

            using (ShaderBin.Built built = ShaderBin.Compile(ShaderText.Whole(AskText), "main", "cs_5_0"))
            using (var shader = new ComputeShader(device, built.Bytecode))
            using (Buffer given = Buffer.Create(device, places, new BufferDescription(places.Length * 16, ResourceUsage.Default, BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16)))
            using (var givenView = new ShaderResourceView(device, given))
            using (var says = new Buffer(device, new BufferDescription(places.Length * 16, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16)))
            using (var saysTo = new UnorderedAccessView(device, says))
            using (var back = new Buffer(device, new BufferDescription(places.Length * 16, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.BufferStructured, 16)))
            using (var smooth = new SamplerState(device, new SamplerStateDescription { Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp, MaximumLod = float.MaxValue }))
            {
                LightLattice.Bind(c.ComputeShader);
                c.ComputeShader.SetSampler(2, smooth);
                c.ComputeShader.SetShaderResource(0, givenView);
                c.ComputeShader.SetUnorderedAccessView(0, saysTo);
                c.ComputeShader.Set(shader);
                c.Dispatch((spots.Count + 63) / 64, 1, 1);
                c.ClearState();
                c.CopyResource(says, back);
                var got = new Vector4[places.Length];
                SharpDX.DataBox box = c.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                SharpDX.Utilities.Read(box.DataPointer, got, 0, got.Length);
                c.UnmapSubresource(back, 0);
                return got;
            }
        }

        internal static double Lum(Vector3D c) => 0.2126 * c.X + 0.7152 * c.Y + 0.0722 * c.Z;
        private static double Lum(Vector4 c) => 0.2126 * c.X + 0.7152 * c.Y + 0.0722 * c.Z;

        // ---- the check itself -------------------------------------------------------------------------------------------

        private static Action<string> _say;
        private static string F(double v, string how = "0.00") => v.ToString(how, CultureInfo.InvariantCulture);

        internal static void Follow(Spot[] spots, int paths)
        {
            Parallel.ForEach(spots, new ParallelOptions { MaxDegreeOfParallelism = 4 }, spot =>
            {
                Thread.CurrentThread.Priority = System.Threading.ThreadPriority.BelowNormal;
                spot.True = Truth(spot.At, spot.Normal, paths);
            });
        }

        // Runs frames until every point has had all its goes. Says how many.
        internal static int Settle(Device device, Vector3D camera, int most = 4000)
        {
            LightLattice.Told told = Tell(camera);
            int frames = 0;
            do
            {
                LightLattice.Run(device, told);
                device.ImmediateContext.Flush();
                frames++;
            }
            while ((LightLattice.Waiting > 0 || frames < 60) && frames < most);
            return frames;
        }

        // How far off the truth, in stops, over the spots of each kind; with a floor of a thousandth of the open sky's light under both, so that black is not endlessly far off.
        private static double Compare(string title, List<Spot> spots, Vector4[] got, double open, double most)
        {
            double floor = open * 0.001, all = 0.0, allOpen = 0.0;
            int wrong = 0;
            _say(title);
            foreach (IGrouping<string, int> kind in Enumerable.Range(0, spots.Count).GroupBy(n => spots[n].Where))
            {
                double off = 0.0, lean = 0.0, without = 0.0, truth = 0.0, ours = 0.0, hue = 0.0;
                int count = 0;
                foreach (int n in kind)
                {
                    double t = Lum(spots[n].True), g = Lum(got[n * 2]), o = Lum(got[n * 2 + 1]), e = Math.Log((g + floor) / (t + floor), 2.0);
                    off += Math.Abs(e);
                    lean += e;
                    without += Math.Abs(Math.Log((o + floor) / (t + floor), 2.0));
                    truth += t;
                    ours += g;
                    hue += Math.Abs(got[n * 2].X / Math.Max(g, 1e-9) - spots[n].True.X / Math.Max(t, 1e-9));
                    if (Each != null && kind.Key.Contains(Each))
                        _say("      " + F(Vector3D.Transform(spots[n].At, Ship.Inv).X) + " " + F(Vector3D.Transform(spots[n].At, Ship.Inv).Y) + " " + F(Vector3D.Transform(spots[n].At, Ship.Inv).Z) + "  truth " + F(t / open, "0.0000") + "  ours " + F(g / open, "0.0000") + "  of grids " + F(got[n * 2].W));
                    count++;
                    wrong += double.IsNaN(g) ? 1 : 0;
                }

                all += off;
                allOpen += without;
                _say("   " + kind.Key.PadRight(24) + " truth " + F(truth / count / open, "0.0000") + "  ours " + F(ours / count / open, "0.0000") + "   off " + F(off / count) + " stops (leans " + F(lean / count, "+0.00;-0.00") + "), without lattice " + F(without / count)
                    + ", red off by " + F(hue / count));
            }

            all /= spots.Count;
            _say("   ALL: " + F(all, "0.000") + " stops off; with the open sky everywhere " + F(allOpen / spots.Count, "0.000") + (wrong > 0 ? "; NOT A NUMBER at " + wrong : "") + (all > most || wrong > 0 ? "   TOO FAR OFF (at most " + F(most) + ")" : ""));
            if (all > most || wrong > 0)
                _failed = true;
            return all;
        }

        private static bool _failed;
        private static readonly string Each = Environment.GetEnvironmentVariable("WS_LIGHT_EACH");      // (a kind of place: its answers one by one)

        /// <summary>From tools\light-check.ps1. `what`: "points" (against the truth), "draw" (the game's lighting shader: cost and pictures) or both.</summary>
        public static bool Run(string what, bool hardware, string vanilla, string folder, int paths, Action<string> say)
        {
            _say = say;
            _failed = false;
            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None, FeatureLevel.Level_11_0))
            {
                say("on " + (hardware ? "the graphics card" : "the processor standing in for the card") + ", feature level " + device.FeatureLevel);
                if (what.Contains("points"))
                    Points(device, paths);
                if (what.Contains("cost"))
                    Cost(device);
                if (what.Contains("land"))
                    Land();
                if (what.Contains("draw"))
                    Draw(device, hardware, vanilla, folder);
                if (what.Contains("moves"))
                    Moves(device);
                if (what.Contains("swap"))
                    Swap(device, paths);
                if (what.Contains("pace"))
                    Paced(device);
                if (what.Contains("same"))
                    Same(device);
                if (what.Contains("cubes"))
                    Cubes(device);
                if (what.Contains("often"))
                    Often(device);
                if (what.Contains("few"))
                    FewPixels(device, hardware, vanilla, folder);
                if (what.Contains("bolt"))
                    Bolts(device, hardware, vanilla, folder);
                if (what.Contains("links"))
                    Links(device);
                if (what.Contains("lean"))
                    Leaned(device, vanilla, folder);
                if (what.Contains("pictures"))
                    Pictures(device, vanilla, folder);
                if (what.Contains("edge"))
                    Edges(device, hardware, vanilla, folder, what);
                if (what.Contains("mirror"))
                    Mirrors(device, hardware, vanilla, folder);
                if (what.Contains("puddles"))
                    PuddlePictures(device, hardware, vanilla, folder);
                if (what.Contains("ringcopy"))
                    RingCopy(device, vanilla);
                if (what.Contains("puddlecost"))
                    PuddleCost(device, vanilla);
                LightLattice.Release();
                _ground = null;
                _skyView?.Dispose();
                _sky?.Dispose();
                _skyView = null;
                _sky = null;
            }

            say(_failed ? "LIGHT CHECK FAILED" : "LIGHT CHECK PASSED");
            return !_failed;
        }

        // What it takes of the card in a frame while there is much to ask, from nothing known to all worked out; and then with nothing to ask.
        private static void Cost(Device device)
        {
            Build();
            Light(0);
            SendSky(device);
            Vector3D camera = Base.At(48, 10, 90);
            LightLattice.Release();
            LightLattice.Told told = Tell(camera);
            LightLattice.Run(device, told);
            var all = new List<double>();
            for (int n = 0; n < 30; n++)
                all.Add(Timed(device, 7, () => LightLattice.Run(device, told), null));
            Settle(device, camera);
            double still = Timed(device, 30, () => LightLattice.Run(device, told), null);
            _say("   a frame of the lattices: " + F(all.Min(), "0.000") + " to " + F(all.Max(), "0.000") + " ms while points are being asked (" + told.Budget + " points a frame at the most; the middle " + F(all.OrderBy(v => v).ElementAt(15), "0.000") + "), " + F(still, "0.000") + " ms with nothing to ask");
        }

        // A body of rock made up of numbers, laid slanting in its own axes: hilly ground with a cave in it, and whatever is dug.
        private sealed class MadeRock : RainGround
        {
            public int Reads;
            public Vector3D Hole = new Vector3D(0, -1e6, 0);
            private readonly MatrixD _out;

            public MadeRock()
            {
                MatrixD world = MatrixD.CreateFromYawPitchRoll(0.4, 0.7, -0.3);
                world.Translation = new Vector3D(31.7, -11.2, 8.9);
                _out = MatrixD.Invert(MatrixD.CreateTranslation(-world.Translation) * MatrixD.Transpose(world.GetOrientation()) * MatrixD.CreateTranslation(new Vector3D(512.0)));
                Into = MatrixD.Invert(_out);
                Low = Vector3I.Zero;
                Top = new Vector3I(1024);
            }

            // Metres under the rock's face (more than nought: in it).
            public double Deep(Vector3D at)
            {
                double ground = 4.0 * Math.Sin(at.X * 0.07) * Math.Cos(at.Z * 0.05) - at.Y;
                double cave = new Vector2D(at.Y + 6.0, at.Z - 10.0).Length() - 5.0;
                return Math.Min(Math.Min(ground, cave), (at - Hole).Length() - 6.0);
            }

            public override bool Read(int lod, Vector3I first, byte[] into)
            {
                Reads++;
                for (int z = 0, n = 0; z < 16; z++)
                    for (int y = 0; y < 16; y++)
                        for (int x = 0; x < 16; x++, n++)
                            into[n] = (byte)MathHelper.Clamp(127.5 + 127.5 * Deep(Vector3D.Transform((Vector3D)(first + new Vector3I(x, y, z)), _out)), 0.0, 255.0);
                return true;
            }
        }

        private static void Land()
        {
            void Must(bool good, string what)
            {
                _say((good ? "   ok     " : "   WRONG  ") + what);
                _failed |= !good;
            }

            var rock = new MadeRock();
            MatrixD world = MatrixD.CreateRotationY(0.8);
            world.Translation = new Vector3D(5.0, 2.0, -3.0);
            LightLand.Plan Plan(Vector3I min, bool afresh) => new LightLand.Plan { Frame = 1, World = world, Inv = MatrixD.Invert(world), Min = min, Grounds = new RainGround[] { rock }, Trees = new LightLand.Tree[0], Colour = 0xff203040u, Afresh = afresh };
            (int wrong, int off, int solid) Against(LightLattice.LandBox box)
            {
                int wrong = 0, off = 0, solid = 0;
                for (int z = 0; z < box.Parts.Z * 4; z += 3)
                    for (int y = 0; y < box.Parts.Y * 4; y++)
                        for (int x = 0; x < box.Parts.X * 4; x += 3)
                        {
                            Vector3D at = Vector3D.Transform(((new Vector3D(x, y, z) + 0.5) / 4.0 + (Vector3D)box.Min - 0.5) * box.Size, world);
                            double deep = rock.Deep(at);
                            int word = 2 * ((x >> 2) + box.Parts.X * ((y >> 2) + box.Parts.Y * (z >> 2))), part = (x & 3) + 4 * (y & 3) + 16 * (z & 3);
                            bool full = (box.Parts.Light[word + (part >> 5)] >> (part & 31) * 2 & 3) == 3;
                            solid += full ? 1 : 0;
                            if (full != deep > 0.0)
                            {
                                wrong++;
                                off += Math.Abs(deep) > 0.3 ? 1 : 0;
                            }
                        }

                return (wrong, off, solid);
            }

            bool Alike(LightLattice.LandBox a, LightLattice.LandBox b) => a.Parts.Light.SequenceEqual(b.Parts.Light) && a.Parts.Bright.SequenceEqual(b.Parts.Bright);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var at0 = new Vector3I(-32, -14, -32);
            LightLattice.LandBox first = LightLand.Maker.Make(Plan(at0, true), null);
            double took = watch.Elapsed.TotalMilliseconds;
            var said = Against(first);
            Must(said.off == 0 && said.solid > 10000, "rock with a cave, slanting in its own axes: of " + said.solid + " solid parts looked at " + said.wrong + " are not as they should be, " + said.off + " of them more than 0.3 m from the rock's face; " + F(took, "0") + " ms and " + rock.Reads + " pieces read the first time");
            Vector3I next = at0 + new Vector3I(4, 0, -4);
            watch.Restart();
            LightLattice.LandBox gone = LightLand.Maker.Make(Plan(next, false), first);
            took = watch.Elapsed.TotalMilliseconds;
            Must(Alike(gone, LightLand.Maker.Make(Plan(next, true), null)), "gone on by ten metres it is the same as made afresh there (" + F(took, "0") + " ms)");
            rock.Hole = new Vector3D(3.0, 1.0, -4.0);
            Vector3D hole = Vector3D.Transform(rock.Hole, rock.Into);
            rock.Changed.Enqueue(new BoundingBoxI(Vector3I.Floor(hole - 8.0), Vector3I.Ceiling(hole + 8.0)));
            LightLattice.LandBox dug = LightLand.Maker.Make(Plan(next, true), gone);
            var after = Against(dug);
            Must(!Alike(dug, gone) && after.off <= 4, "a hole dug in it is in it: " + after.off + " parts wrong by more than 0.3 m (at the sharp edge it leaves, which the rock's own samples a metre apart round off)");
            LightLand.Plan wood = Plan(next, true);
            var tree = new LightLand.Tree { Foot = new Vector3D(20, 4.0, 5), Up = Vector3.Up, Tall = 14f, Half = 4f };
            wood.Trees = new[] { tree };
            LightLattice.LandBox grown = LightLand.Maker.Make(wood, null);
            int leaves = 0;
            double low = 1e9, high = -1e9;
            for (int cell = 0; cell < grown.Parts.Bright.Length; cell++)
                for (int part = 0; part < 64; part++)
                    if ((grown.Parts.Light[2 * cell + (part >> 5)] >> (part & 31) * 2 & 3) == 1)
                    {
                        leaves++;
                        var c = new Vector3I(cell % grown.Parts.X, cell / grown.Parts.X % grown.Parts.Y, cell / (grown.Parts.X * grown.Parts.Y));
                        double y = Vector3D.Transform(((new Vector3D(part & 3, part >> 2 & 3, part >> 4) + 0.5) / 4.0 + (Vector3D)c + (Vector3D)grown.Min - 0.5) * grown.Size, world).Y - tree.Foot.Y;
                        low = Math.Min(low, y);
                        high = Math.Max(high, y);
                    }

            // (An egg 9.1 m high and 6.4 wide.)
            double ought = 4.0 / 3.0 * Math.PI * 4.55 * 3.2 * 3.2 / Math.Pow(grown.Size / 4.0, 3.0);
            Must(Math.Abs(leaves / ought - 1.0) < 0.15 && low > 4.0 && high < 14.0, "a tree 14 m high has a crown of " + leaves + " parts (" + F(ought, "0") + " thought), from " + F(low, "0.0") + " to " + F(high, "0.0") + " m over its foot");
        }

        private static void Points(Device device, int paths)
        {
            Vector3D camera = Vector3D.Zero;
            string[] skies = { "clear noon", "closed sheet of cloud", "low red sun", "night on a moon without air, an orange planet in its sky" };
            Build();
            camera = Base.At(48, 10, 90);
            List<Spot> spots = Spots();
            foreach (int weather in new[] { 1, 0, 2, 3 })
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                Light(weather);
                SendSky(device);
                Follow(spots.ToArray(), paths);
                double traced = watch.Elapsed.TotalSeconds;
                int frames = Settle(device, camera);
                Vector4[] got = Answers(device, camera, spots);
                double open = Lum(Truth(new Vector3D(-900.0, 0.0, 900.0), new Vector3D(0, 1, 0), 20000));
                Compare("== " + skies[weather] + " (" + LightLattice.Status2 + ", settled after " + frames + " frames; traced in " + F(traced, "0") + " s; open ground gets " + F(open) + ")", spots, got, open,
                    weather == 3 ? 0.65 : 0.25);      // (One narrow light and nothing else: nine numbers a side cannot draw its edge, and its light runs over into the shade. Measured 0.58; this limit only holds it there.)
            }
        }
    }
}
