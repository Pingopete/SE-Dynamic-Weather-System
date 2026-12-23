using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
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
    // The check of the light of lightning on the world (BoltShadow.cs; tools\light-check.ps1 -What bolt): the base and the ship at night, with a man, trees and hills round about, lit by a flash
    // through the plugin's own lighting shader and the lattices, as before (the shader of the other frames, and the light by distance alone) and as now. The shadow is held against lines followed
    // through the same place on the processor. And what it costs, and what is left of a far storm's light on the ground.
    internal static partial class LightCheck
    {
        // (Metres from the planet's middle to its ground; $env:WS_LIGHT_BALL for another planet, whose storms are then as much smaller as Resolved.cs has it.)
        private static readonly double BoltBall = double.TryParse(Environment.GetEnvironmentVariable("WS_LIGHT_BALL"), out double ball) && ball > 0.0 ? ball : 60000.0;
        private static double Bump(double x, double z, double at, double bt, double high, double wide)
        {
            double a = (x - at) / wide, b = (z - bt) / wide, d = a * a + b * b;
            return d > 16.0 ? 0.0 : high * Math.Exp(-d);
        }

        // The land: level round the base, hills from three hundred metres on, all of it on a planet of sixty kilometres.
        private static double BoltLand(double x, double z)
        {
            double dx = x - Base.World.Translation.X, dz = z - Base.World.Translation.Z, far2 = dx * dx + dz * dz, far = Math.Sqrt(far2);
            double high = -far2 / (2.0 * BoltBall);
            if (far > 90.0)
                high += Math.Min((far - 90.0) / 200.0, 1.0) * (3.0 * Math.Sin(dx * 0.021 + 1.0) * Math.Sin(dz * 0.017) + 0.7 * Math.Sin(dx * 0.09) * Math.Cos(dz * 0.11));
            high += Bump(dx, dz, 560, -470, 120, 150) + Bump(dx, dz, 760, -260, 90, 130) + Bump(dx, dz, -900, -1300, 480, 380) + Bump(dx, dz, 300, 1500, 180, 300) + Bump(dx, dz, -1500, 500, 160, 280);
            return high;
        }

        private static bool BoltSeen(Vector3D from, Vector3D way, double most, out double far, out Vector3D normal, out Vector3D gives, out int kind)
        {
            bool hit = false;
            far = most;
            normal = default;
            gives = default;
            kind = 0;
            foreach (Thing thing in Things)
            {
                double by = 1.0;
                if (Meets(thing, from, way, far, out double t, out Vector3D n, out uint colour, ref by) && t < far)
                {
                    hit = true;
                    far = t;
                    normal = n;
                    gives = new Vector3D(colour & 255, colour >> 8 & 255, colour >> 16 & 255) / 255.0;
                    kind = 1;
                }
            }

            foreach (Bars bars in Fine)
            {
                Vector3D p = Vector3D.Transform(from, bars.On.Inv), d = Vector3D.TransformNormal(way, bars.On.Inv);
                if (!Slab(p, d, bars.Low - 1e-3, bars.High + 1e-3, far, out _, out _) && !Within(p, bars.Low, bars.High))
                    continue;
                foreach (BoundingBoxD bar in bars.All)
                    if (Slab(p, d, bar.Min, bar.Max, far, out double t, out int axis) && t < far)
                    {
                        hit = true;
                        far = t;
                        Vector3D n = Vector3D.Zero;
                        n.SetDim(axis, d.GetDim(axis) > 0.0 ? -1.0 : 1.0);
                        normal = Vector3D.TransformNormal(n, bars.On.World);
                        gives = bars.Gives;
                        kind = 2;
                    }
            }

            double s = 0.02, last = 0.0;
            for (int go = 0; go < 4000 && s < far; go++)
            {
                Vector3D at = from + way * s;
                if (at.Y > 500.0 && way.Y > 0.0)
                    break;
                double over = at.Y - BoltLand(at.X, at.Z);
                if (over < 0.0)
                {
                    double a = last, b = s;
                    for (int k = 0; k < 26; k++)
                    {
                        double m = (a + b) * 0.5;
                        Vector3D x = from + way * m;
                        if (x.Y < BoltLand(x.X, x.Z)) b = m; else a = m;
                    }

                    if (b < far)
                    {
                        hit = true;
                        far = b;
                        Vector3D x = from + way * b;
                        const double e = 0.05;
                        normal = Vector3D.Normalize(new Vector3D(BoltLand(x.X - e, x.Z) - BoltLand(x.X + e, x.Z), 2.0 * e, BoltLand(x.X, x.Z - e) - BoltLand(x.X, x.Z + e)));
                        gives = (Vector3D)GroundGives * (0.85 + 0.3 * Noise(x / 2.3));
                        kind = 0;
                    }

                    break;
                }

                last = s;
                s += Math.Max(Math.Max(0.02, 0.003 * s), 0.45 * over);
            }

            return hit;
        }

        private static bool Within(in Vector3D p, in Vector3D low, in Vector3D high) => p.X > low.X && p.Y > low.Y && p.Z > low.Z && p.X < high.X && p.Y < high.Y && p.Z < high.Z;

        // A man, and trees, of boxes, standing on the land.
        private static void BoltThings()
        {
            Bars Of(Vector3D at, double turn, Vector3D gives)
            {
                var on = new Thing(50, 1.0, Vector3I.Zero, Vector3I.One, MatrixD.Identity);
                MatrixD world = MatrixD.CreateRotationY(turn);
                world.Translation = new Vector3D(at.X, BoltLand(at.X, at.Z), at.Z);
                on.Place(world);
                var bars = new Bars { On = on, Gives = gives };
                Fine.Add(bars);
                return bars;
            }

            void Put(Bars into, double x, double y, double z, double hx, double hy, double hz)
            {
                into.All.Add(new BoundingBoxD(new Vector3D(x - hx, y - hy, z - hz), new Vector3D(x + hx, y + hy, z + hz)));
                into.Low = Vector3D.Min(into.Low, new Vector3D(x - hx, y - hy, z - hz));
                into.High = Vector3D.Max(into.High, new Vector3D(x + hx, y + hy, z + hz));
            }

            foreach (Vector3D at in new[] { Base.At(4, 0, 112), Base.At(66, 0, 108) })
            {
                Bars man = Of(at, 0.6, new Vector3D(0.55, 0.42, 0.18));
                foreach (int s in new[] { -1, 1 })
                {
                    Put(man, 0.12 * s, 0.42, 0, 0.09, 0.42, 0.11);
                    Put(man, 0.33 * s, 1.12, 0, 0.07, 0.34, 0.08);
                }

                Put(man, 0, 1.14, 0, 0.24, 0.32, 0.15);
                Put(man, 0, 1.66, 0, 0.13, 0.15, 0.14);
            }

            var any = new Random(5);
            for (int n = 0; n < 16; n++)
            {
                double round = any.NextDouble() * 6.283, off = 75.0 + 130.0 * any.NextDouble(), tall = 8.0 + 7.0 * any.NextDouble();
                Bars tree = Of(Base.World.Translation + new Vector3D(Math.Cos(round) * off, 0, Math.Sin(round) * off), round, new Vector3D(0.10, 0.17, 0.07));
                Put(tree, 0, tall * 0.4, 0, 0.16, tall * 0.4, 0.16);
                for (int k = 0; k < 60; k++)
                {
                    double up = any.NextDouble(), a = any.NextDouble() * 6.283, r = tall * 0.25 * (1.0 - up) * Math.Sqrt(any.NextDouble()), half = tall * 0.035;
                    Put(tree, r * Math.Cos(a), tall * (0.22 + 0.76 * up), r * Math.Sin(a), half, half * 0.6, half);
                }
            }
        }

        private sealed class Strike
        {
            public string Name, File;
            public Vector3D Eye, To;
            public double Wide = 75.0;
            public Vector3D Foot;                   // over the land, from the base's middle
            public double High = 1900.0;            // of the flash in its cloud
            public bool Bolt = true, Cloud;         // comes out of its cloud; and a bank of cloud lies between
            public double Power = 0.52;             // as LightDiscs.SurfaceFlashes hands it on: a middling bolt's first stroke at the owner's settings
            public bool Time, Many;                 // measure what it costs; with six grids near by
            public double Night = 0.02;             // the light of the night's sky, by an overcast day's
            public Func<Bars, Vector3D> Near;       // something close to the eye: put into that, standing where it says
            public Vector3D Goes;                   // what the camera goes on by from one frame to the next, metres
            public double Turns;                    // and turns by, degrees: some frames of it are held against one another
        }

        private static MethodInfo _nowSetter;

        private static void Bolts(Device device, bool hardware, string vanilla, string folder)
        {
            _say("== lightning on the world (" + FewWide + " x " + FewHigh + ")");
            Directory.CreateDirectory(folder);
            BoltFar();
            BoltBalls();
            Build();
            Base.Place(Laid(Base.World.Translation, 20.0, -3.75));     // (down on the ground: elsewhere it stands three cells over it)
            Light(1);
            SkyTimes = 0.02;
            SendSky(device);
            Fine.Clear();
            BoltThings();
            object hadNow = typeof(Planets).GetField("_now", All).GetValue(null);
            var body = new PlanetFacts { Centre = Base.World.Translation * new Vector3D(1, 0, 1) - new Vector3D(0, BoltBall, 0), Radius = (float)BoltBall, MinRadius = (float)BoltBall - 500f, MaxRadius = (float)BoltBall + 2000f, HasAir = true };
            typeof(Planets).GetField("_now", All).SetValue(null, new PlanetFrame { Sky = body, Ground = body, OnSkyPlanet = true, GroundKnown = true, LowGround = (float)BoltBall - 100f, Sun = new Vector3(0.1f, -1f, 0f) });
            var pictured = new Pictured();
            var owned = new List<IDisposable>();
            try
            {
                Vector3D eye = new Vector3D(0, 1.75, 0);
                // (The bolt behind what is looked at, so that the shadows come towards the one who looks; or to the side.)
                Vector3D front = Base.At(-14, 0, 175) + new Vector3D(0, 7, 0), house = Base.At(40, 0, 50), craft = Ship.At(16, 0, 22);
                Vector3D Beyond(Vector3D from, Vector3D over, double far, double aside)
                {
                    Vector3D way = (over - from) * new Vector3D(1, 0, 1);
                    return Vector3D.Transform(Vector3D.Normalize(way) * far, MatrixD.CreateRotationY(aside * Math.PI / 180.0));
                }

                Vector3D shipEye = Ship.At(16, 0, 100) + new Vector3D(0, 5, 0);
                var strikes = new List<Strike>
                {
                    new Strike { Name = "a base, a bolt 300 m off", File = "base-300m", Eye = front, To = house, Foot = Beyond(front, house, 300, -14), Time = true },
                    new Strike { Name = "a base, a bolt 1500 m off", File = "base-1500m", Eye = front, To = house, Foot = Beyond(front, house, 1500, -62), Time = true },
                    new Strike { Name = "a ship on the ground, a bolt 300 m off", File = "ship-300m", Eye = shipEye, To = craft + new Vector3D(0, 1, 0), Foot = Beyond(shipEye, craft, 300, 16) },
                    new Strike { Name = "in the hangar, a bolt 300 m off", File = "hangar", Eye = Base.At(12, 4, 8) + eye, To = Base.At(32, 6, 60), Foot = Beyond(front, house, 300, -14) },
                    new Strike { Name = "a bolt behind a hill, 2 km off", File = "hill-between", Eye = Base.World.Translation * new Vector3D(1, 0, 1) + new Vector3D(95, 30, 150), To = Base.World.Translation * new Vector3D(1, 0, 1) + new Vector3D(-20, 34, -30), Foot = new Vector3D(-1160, 0, -1680) },
                    new Strike { Name = "a bolt behind the hills, 1 km off", File = "hills", Eye = Base.At(-60, 0, 190) + new Vector3D(0, 26, 0), To = Base.At(70, 0, 0) + new Vector3D(0, 6, 0), Foot = new Vector3D(860, 0, -640), Wide = 60 },
                    new Strike { Name = "cloud between the bolt and the ground", File = "cloud-between", Eye = front + new Vector3D(0, 14, 0), To = house, Foot = Beyond(front, house, 700, -14), Cloud = true },
                    new Strike { Name = "a flash inside the cloud, 2 km off", File = "in-cloud", Eye = front, To = house, Foot = new Vector3D(1500, 0, -1300), Bolt = false, Time = true },
                    new Strike { Name = "a storm under the horizon, 28 km off", File = "horizon-28km", Eye = front, To = house, Foot = new Vector3D(23000, 0, -16000), High = 4000, Bolt = false, Night = 0.001, Time = true },
                    new Strike { Name = "a man before the camera, a bolt 1200 m behind it", File = "behind-man", Eye = Base.At(4, 0, 118) + new Vector3D(0.7, 2.3, 0), To = Base.At(4, 0, 60) + new Vector3D(0, 1.5, 0), Foot = Base.At(4, 0, 112) * new Vector3D(1, 0, 1) - Base.World.Translation * new Vector3D(1, 0, 1) - Beyond(Base.At(4, 0, 118), Base.At(4, 0, 60), 1200, 8), Time = true },
                    new Strike { Name = "from a cockpit with struts, a bolt 1500 m behind it", File = "struts", Eye = Base.At(-14, 0, 175) + new Vector3D(0, 9, 0), To = house, Foot = Beyond(house, front, 1500, 12), Near = bars => Struts(bars, Base.At(-14, 0, 175) + new Vector3D(0, 9, 0), house) },
                    new Strike { Name = "a bolt 12 m beside the camera", File = "beside", Eye = front, To = house, Foot = front * new Vector3D(1, 0, 1) - Base.World.Translation * new Vector3D(1, 0, 1) + Vector3D.Normalize(Vector3D.Cross((house - front) * new Vector3D(1, 0, 1), Vector3D.Up)) * 12.0 },
                    new Strike { Name = "in the hangar with the bolt before its open door, 300 m off", File = "hangar-open", Eye = Base.At(12, 4, 8) + eye, To = Base.At(32, 6, 60), Foot = Beyond(house, front, 300, 20), Time = true },
                    new Strike { Name = "by day, a bolt 300 m off", File = "day", Eye = front, To = house, Foot = Beyond(front, house, 300, -14), Night = 1.0 },
                    new Strike { Name = "a ship, a bolt 300 m off, walking and turning", File = "moves", Eye = shipEye, To = craft + new Vector3D(0, 1, 0), Foot = Beyond(shipEye, craft, 300, 16), Goes = new Vector3D(0.35, 0, 0.1), Turns = 0.6 },
                    new Strike { Name = "six grids, a bolt 300 m off", File = "six-grids", Eye = front, To = house, Foot = Beyond(front, house, 300, -14), Time = true, Many = true },
                };
                byte[] asking, struck, fetching, struckFetching, snowing, struckSnowing, struckSnowingFetching;
                byte[] Of(int which)
                {
                    using (ShaderBin.Built built = ShaderBin.Compile(LightFew.LightingText(vanilla, which), "__pixel_shader", "ps_5_0"))
                    {
                        using (var reader = new SharpDX.D3DCompiler.ShaderReflection(built.Bytecode))
                            _say("   lighting shader " + which + ": " + reader.Description.InstructionCount + " instructions, " + reader.Description.TempRegisterCount + " registers");
                        return built.Bytecode.Data;
                    }
                }

                fetching = Of(0);
                asking = Of(1);
                struckFetching = Of(4);
                struck = Of(5);
                // (And with the light in lying snow as well: the two were made apart, and each has its lines in the same text.)
                snowing = Of(3);
                struckSnowing = Of(7);
                struckSnowingFetching = Of(6);
                _boltSnow = new[] { snowing, struckSnowing, struckSnowingFetching };
                for (int n = 0; n < 600 && !BoltShadow.Ready(device); n++)
                    Thread.Sleep(50);
                BoltShadow.TestGround = at =>
                {
                    // (The place over the level ground, brought down or up to the land.)
                    Vector3D way = Vector3D.Normalize(at - body.Centre) * BoltBall + body.Centre;
                    return new Vector3D(way.X, BoltLand(way.X, way.Z), way.Z);
                };
                string only = Environment.GetEnvironmentVariable("WS_LIGHT_VIEW");
                Resolved.Fresh();
                if (BoltBall != 60000.0)
                    _say("   a planet of " + F(BoltBall / 1000.0, "0.0") + " km to its ground: its weather is " + F(Resolved.Now.Planet.AirDepthLess, "0.00") + " as deep, storms are in reach to " + F(Resolved.Now.Planet.LightningReach / 1000.0, "0.0") + " km");
                if (only == null || only.Split(',').Contains("breaks"))
                    BoltBreaks(device);
                if (only == null || only.Split(',').Contains("flicker"))
                {
                    BoltFlicker(device, 2);
                    BoltFlicker(device, 8);
                }

                foreach (Strike strike in strikes)
                    if ((only == null || only.Split(',').Contains(strike.File)) && strike.Turns != 0.0)
                        BoltMoves(device, strike, pictured, asking, struck, fetching, struckFetching, folder, hardware);
                    else if (only == null || only.Split(',').Contains(strike.File))
                        BoltOne(device, strike, pictured, asking, struck, fetching, struckFetching, folder, hardware);
            }
            finally
            {
                typeof(Planets).GetField("_now", All).SetValue(null, hadNow);
                BoltShadow.TestBox = null;
                BoltShadow.TestGround = null;
                BoltShadow.Release();
                SkyTimes = 1.0;
                Fine.Clear();
                foreach (IDisposable one in owned)
                    one.Dispose();
                LightLattice.Release();
            }
        }

        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

        // The frame of a cockpit, a metre before the eye: thin bars over the whole picture.
        private static Vector3D Struts(Bars into, Vector3D eye, Vector3D to)
        {
            MatrixD on = MatrixD.CreateWorld(eye, Vector3D.Normalize(to - eye), Vector3D.Up);
            on.Translation = eye;
            into.On.Place(on);
            into.Gives = new Vector3D(0.2, 0.2, 0.22);
            foreach (double x in new[] { -0.62, -0.05, 0.62 })
            {
                var bar = new BoundingBoxD(new Vector3D(x - 0.03, -0.7, -1.05), new Vector3D(x + 0.03, 0.7, -1.0));
                into.All.Add(bar);
                into.Low = Vector3D.Min(into.Low, bar.Min);
                into.High = Vector3D.Max(into.High, bar.Max);
            }

            var dash = new BoundingBoxD(new Vector3D(-1.2, -0.6, -1.0), new Vector3D(1.2, -0.42, -0.8));
            into.All.Add(dash);
            into.Low = Vector3D.Min(into.Low, dash.Min);
            into.High = Vector3D.Max(into.High, dash.Max);
            return eye;
        }

        private static bool _boltGoesOn;            // the bolt of the frame before is still lit
        private static Vector3[] _boltBefore, _boltAfter;

        // Some frames one after another with the camera going on and turning: what share of its light each place on the ground keeps in the shade, held against the same place a frame before. Nothing in the world moves, so whatever changes there crawls.
        private static void BoltMoves(Device device, Strike strike, Pictured p, byte[] asking, byte[] struck, byte[] fetching, byte[] struckFetching, string folder, bool hardware)
        {
            int w = FewWide, h = FewHigh;
            double tanX = Math.Tan(strike.Wide * Math.PI / 360.0), tanY = tanX * h / w;
            float[] had = null, hadDepth = null;
            Vector3D hadEye = default;
            MatrixD hadLook = default;
            string name = strike.File;
            Vector3D way = strike.To - strike.Eye;
            for (int k = 0; k < 5; k++)
            {
                strike.File = name + "-" + k;
                _boltGoesOn = k > 0;
                BoltOne(device, strike, p, asking, struck, fetching, struckFetching, folder, hardware);
                MatrixD look = MatrixD.CreateWorld(strike.Eye, Vector3D.Normalize(strike.To - strike.Eye), new Vector3D(0, 1, 0));
                var share = new float[w * h];
                for (int i = 0; i < share.Length; i++)
                    share[i] = (float)(Lum((Vector3D)_boltAfter[i]) / Math.Max(Lum((Vector3D)_boltBefore[i]), 1e-6));
                if (had != null)
                {
                    double sum = 0.0;
                    long many = 0, plain = 0, much = 0;
                    var gate = new object();
                    Parallel.For(0, h, new ParallelOptions { MaxDegreeOfParallelism = 8 }, y =>
                    {
                        double s = 0.0;
                        long n = 0, a = 0, b = 0;
                        for (int x = 0; x < w; x++)
                        {
                            int i = x + w * y;
                            if (p.Depth[i] <= 0f)
                                continue;
                            Vector3D q = strike.Eye + Ray(look, tanX, tanY, (x + 0.5) / w, (y + 0.5) / h) * (0.05 / p.Depth[i]) - hadEye;
                            double deep = Vector3D.Dot(q, hadLook.Forward), u = (Vector3D.Dot(q, hadLook.Right) / deep / tanX * 0.5 + 0.5) * w - 0.5, v = (0.5 - Vector3D.Dot(q, hadLook.Up) / deep / tanY * 0.5) * h - 0.5;
                            int iu = (int)Math.Floor(u), iv = (int)Math.Floor(v);
                            if (deep < 0.1 || iu < 0 || iv < 0 || iu >= w - 1 || iv >= h - 1)
                                continue;
                            double fu = u - iu, fv = v - iv, was = 0.0;
                            bool fits = true;
                            for (int c = 0; c < 4; c++)
                            {
                                int j = iu + (c & 1) + w * (iv + (c >> 1));
                                fits &= hadDepth[j] > 0f && Math.Abs(0.05 / hadDepth[j] - deep) < 0.02 * deep;
                                was += had[j] * ((c & 1) == 1 ? fu : 1.0 - fu) * ((c >> 1) == 1 ? fv : 1.0 - fv);
                            }

                            if (!fits)
                                continue;
                            double off = Math.Abs(share[i] - was);
                            s += off;
                            n++;
                            a += off > 0.05 ? 1 : 0;
                            b += off > 0.15 ? 1 : 0;
                        }

                        lock (gate)
                        {
                            sum += s;
                            many += n;
                            plain += a;
                            much += b;
                        }
                    });
                    _say("      frame " + k + " against the one before it, place by place: changes by " + F(sum / Math.Max(many, 1), "0.0000") + " in the mean; by more than 0.05 on " + F(100.0 * plain / Math.Max(many, 1), "0.00") + "% of the places, by more than 0.15 on " + F(100.0 * much / Math.Max(many, 1), "0.00") + "%");
                }

                had = share;
                hadDepth = (float[])p.Depth.Clone();
                hadEye = strike.Eye;
                hadLook = look;
                strike.Eye += strike.Goes;
                way = Vector3D.TransformNormal(way, MatrixD.CreateRotationY(strike.Turns * Math.PI / 180.0));
                strike.To = strike.Eye + way;
            }

            _boltGoesOn = false;
            strike.File = name;
        }

        // Two bolts at once, each with strokes of its own and the second begun while the first blazes, as Lightning.cs has them: the shadow has to be that of the brighter, with its hills there, and not to go to and fro without need.
        // And eight in a second and a half, of which the two brightest are handed on: a storm with "lightning" at 100, as the owner has it.
        private static void BoltFlicker(Device device, int bolts)
        {
            var any = new Random(11);
            int frames = 0, wrong = 0, turns = 0, bare = 0, bareBright = 0, needed = 0;
            double longest = 0.0;
            BoltShadow.TestSkyWaited = 0.0;
            using (var depth = new Texture2D(device, new Texture2DDescription { Width = 64, Height = 64, ArraySize = 1, MipLevels = 1, Format = Format.R32_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource }))
            using (var seen = new ShaderResourceView(device, depth))
            {
                double Bright(double age, double leader, int strokes, double power, double seed)
                {
                    if (age < 0.0 || age > leader + 0.25 + 0.08 * strokes)
                        return 0.0;
                    if (age < leader)
                        return power * (0.05 + 0.03 * Math.Abs(Math.Sin(age * 90.0 + seed)));
                    age -= leader;
                    double sum = 0.0;
                    for (int i = 0; i < strokes; i++)
                    {
                        double at = i * 0.075 + 0.02 * Math.Abs(Math.Sin(seed * (i + 1) * 12.9898));
                        if (age >= at)
                            sum += (i == 0 ? 1.0 : 0.35 + 0.6 * Math.Abs(Math.Sin(seed * (i + 3) * 78.233))) * Math.Exp(-(age - at) / 0.05);
                    }

                    return power * sum;
                }

                Vector3D camera = Base.World.Translation + new Vector3D(0, 5, 0);
                Matrix view = Matrix.Identity;
                var projection = new Matrix(1f, 0, 0, 0, 0, 1f, 0, 0, 0, 0, 0, -1f, 0f, 0f, 0.05f, 0f);
                for (int go = 0; go < 12; go++)
                {
                    BoltShadow.TestForget();
                    double[] Some(Func<int, double> of) => Enumerable.Range(0, bolts).Select(of).ToArray();
                    double[] leader = Some(n => 0.05 + 0.2 * any.NextDouble()), begins = Some(n => n == 0 ? 0.0 : (bolts == 2 ? 0.35 : 1.2) * any.NextDouble()), power = Some(n => 0.5 + any.NextDouble()), seed = Some(n => 3.0 + 800.0 * any.NextDouble());
                    int[] strokes = Some(n => 2 + any.Next(4)).Select(n => (int)n).ToArray();
                    var foot = new Vector3D[bolts];
                    for (int n = 0; n < bolts; n++)
                    {
                        double round = any.NextDouble() * 6.283, off = 400.0 + 2500.0 * any.NextDouble();
                        foot[n] = new Vector3D(Math.Cos(round) * off, -5.0, Math.Sin(round) * off);
                    }

                    float had = 0f;
                    double last = 0.0;
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    for (int f = 0; f < (bolts == 2 ? 60 : 100); f++)
                    {
                        double age = clock.Elapsed.TotalSeconds;
                        longest = Math.Max(longest, age - last);
                        last = age;
                        var at = new Vector4[bolts];
                        Vector4[] to = Enumerable.Repeat(new Vector4(0, 0, 0, -1), bolts).ToArray(), hue = Enumerable.Repeat(Vector4.One, bolts).ToArray();
                        double[] now = new double[bolts];
                        BoltShadow.Coming.Clear();
                        for (int n = 0; n < bolts; n++)
                        {
                            double lit = Bright(age - begins[n], leader[n], strokes[n], power[n], seed[n]);
                            if (lit <= 0.002)
                                continue;
                            Vector3D flash = foot[n] + new Vector3D(0, 1900, 0);
                            BoltShadow.Coming.Add(new KeyValuePair<Vector4, Vector4>(new Vector4((Vector3)flash, 1f), new Vector4((Vector3)foot[n], (float)seed[n])));
                            at[n] = new Vector4((Vector3)flash, (float)lit);
                            to[n] = new Vector4((Vector3)foot[n], (float)seed[n]);
                            hue[n] = new Vector4(1f, 1f, 1f, age - begins[n] < leader[n] ? 0.5f : 1.5f);
                            now[n] = lit / (1.0 + flash.LengthSquared() / 6250000.0);
                        }

                        // (The brighter of the two first, as Lightning.Fill hands them over.)
                        int[] first = Enumerable.Range(0, bolts).OrderByDescending(n => now[n]).ToArray();
                        int a = first[0], b = first[1];
                        BoltShadow.Cast(device, device.ImmediateContext, seen, camera, view, projection, at[a], to[a], hue[a], at[b], to[b], hue[b]);
                        if (now[a] > 0.0)
                        {
                            float throws = BoltShadow.TestSeed;
                            int which = throws == (float)seed[a] ? a : throws == (float)seed[b] && now[b] > 0.0 ? b : -1;
                            frames++;
                            wrong += which < 0 || now[which] * 1.5001 < now[a] ? 1 : 0;
                            if (had != 0f && had != throws)
                            {
                                turns++;
                                int was = Array.FindIndex(seed, s => (float)s == had);
                                needed += which == a && (was != b || now[a] > 1.4999 * now[was]) ? 1 : 0;
                            }

                            had = throws;
                            if (!BoltShadow.TestSkyReady)
                            {
                                bare++;
                                bareBright += which >= 0 && now[which] > 0.15 ? 1 : 0;
                                if (which >= 0 && now[which] > 0.15)
                                    _say("      round " + go + ", frame " + f + ": bolt " + which + " blazes without its hills, " + F(1000.0 * (age - begins[which]), "0") + " ms after it began");
                            }
                        }

                        Thread.Sleep(15);
                    }
                }

                BoltShadow.Coming.Clear();
            }

            _say("   " + (bolts == 2 ? "two bolts at once" : bolts + " bolts in a second and a half") + ", 12 times: " + frames + " frames; the shadow not of the brighter in " + wrong + "; it went over to the other " + turns + " times, " + needed + " of them because that was more than 1.5 times as bright; without its hills in " + bare + " frames, " + bareBright + " of them while it blazed; the longest wait for the hills of one " + F(BoltShadow.TestSkyWaited, "0") + " ms, the longest frame " + F(1000.0 * longest, "0"));
            if (wrong > 0 || turns != needed || bareBright > frames / 100)
            {
                _failed = true;
                _say("      WRONG");
            }
        }

        // What may come in the middle of a flash: the slider put to nought and back, the plugin let go of and loaded again, a bolt that is flown towards, a second one far away that is the brighter here, and a shader that cannot be made.
        private static void BoltBreaks(Device device)
        {
            Vector3D camera = Base.World.Translation + new Vector3D(0, 5, 0);
            Matrix view = Matrix.Identity;
            var projection = new Matrix(1f, 0, 0, 0, 0, 1f, 0, 0, 0, 0, 0, -1f, 0f, 0f, 0.05f, 0f);
            Vector4 none = new Vector4(0, 0, 0, -1);
            float had = WeatherState.LightningShadows;
            bool nearWas = Lightning.Near;
            void Hold(bool right, string what)
            {
                _failed |= !right;
                _say("      " + (right ? "right" : "WRONG") + ": " + what);
            }

            using (var depth = new Texture2D(device, new Texture2DDescription { Width = 64, Height = 64, ArraySize = 1, MipLevels = 1, Format = Format.R32_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource }))
            using (var seen = new ShaderResourceView(device, depth))
            {
                DeviceContext c = device.ImmediateContext;
                // The two flashes lit, each by where its foot is from the base; how strong the shadow is that the lighting is told of, and whether it is that of the second one.
                float Cast(Vector3D eye, Vector3D foot0, float power0, Vector3D foot1, float power1, out bool second, out bool asks, out float light)
                {
                    Vector4 At(Vector3D foot, float power) => power <= 0f ? Vector4.Zero : new Vector4((Vector3)(Base.World.Translation + foot + new Vector3D(0, 1900, 0) - eye), power);
                    Vector4 To(Vector3D foot, float power, float seed) => power <= 0f ? none : new Vector4((Vector3)(Base.World.Translation + foot - eye), seed);
                    Vector4 at0 = At(foot0, power0), at1 = At(foot1, power1), to0 = To(foot0, power0, 11f), to1 = To(foot1, power1, 22f);
                    BoltShadow.Coming.Clear();
                    BoltShadow.Cast(device, c, seen, eye, view, projection, at0, to0, Vector4.One, at1, to1, Vector4.One);
                    BoltShadow.Behind behind0 = BoltShadow.Planet(eye, at0), behind1 = BoltShadow.Planet(eye, at1);
                    asks = BoltShadow.Tell(c, eye, at0, to0, Vector4.One, at1, to1, Vector4.One, behind0, behind1, 1f, out BoltShadow.ForLighting told);
                    second = told.Here.W < 0f;
                    light = Math.Abs(told.Here.W);
                    return told.At.W;
                }

                void Slider(float to)
                {
                    WeatherState.LightningShadows = to;
                    Resolved.Fresh();
                }

                Vector3D close = new Vector3D(900, -5, -700), away = new Vector3D(8000, -100, -9000);
                Slider(1f);
                BoltShadow.TestForget();
                float whole = 0f;
                bool two = false;
                float Till(Func<float> cast)
                {
                    float it = 0f;
                    for (int n = 0; n < 300 && !(it > 0f && BoltShadow.TestSkyWhole); n++)
                    {
                        it = cast();
                        Thread.Sleep(5);
                    }

                    return it;
                }

                whole = Till(() => Cast(camera, close, 0.5f, default, 0f, out _, out _, out _));
                Hold(whole > 0.99f, "a bolt 1.1 km off throws its whole shadow (" + F(whole) + ")");
                Slider(0f);
                int made = BoltShadow.Made;
                float gone = Cast(camera, close, 0.5f, default, 0f, out _, out bool asked, out _);
                for (int n = 0; n < 5; n++)
                    Cast(camera, close, 0.5f, default, 0f, out _, out _, out _);
                Hold(gone == 0f && BoltShadow.Made == made && !asked, "the slider at 0 in the middle of a flash: no shadow in the next frame, no picture of it, and the shader of every other frame");
                Slider(1f);
                float back = Cast(camera, close, 0.5f, default, 0f, out _, out _, out _);
                Hold(back > 0.99f, "and back at 1 in the middle of it: the shadow is there in the next frame");

                BoltShadow.Release();
                float again = Till(() => Cast(camera, close, 0.5f, default, 0f, out _, out _, out _));
                Hold(again > 0.99f && BoltShadow.TestSkyWhole, "let go of in the middle of a flash and begun again: the shadow comes back, with its hills");
                // (While the drawing goes on, as at a hot reload.)
                Exception fault = null;
                int turns = 0;
                using (var other = new ManualResetEvent(false))
                {
                    var lets = new Thread(() =>
                    {
                        try
                        {
                            for (int n = 0; n < 200; n++)
                            {
                                BoltShadow.Release();
                                Thread.Sleep(1);
                                turns++;
                            }
                        }
                        catch (Exception ex)
                        {
                            fault = ex;
                        }

                        other.Set();
                    });
                    lets.Start();
                    try
                    {
                        while (!other.WaitOne(0))
                            Cast(camera, close, 0.5f, default, 0f, out _, out _, out _);
                    }
                    catch (Exception ex)
                    {
                        fault = ex;
                    }

                    lets.Join();
                }

                again = Till(() => Cast(camera, close, 0.5f, default, 0f, out _, out _, out _));
                Hold(fault == null && again > 0.99f, "let go of " + turns + " times while another thread draws: no fault, and the shadow is there after it" + (fault == null ? "" : ": " + fault));

                // Two at once: the near one as it blazes and as it dies away, beside one twelve kilometres off (seen, but too far off to throw a shadow here).
                foreach (bool turned in new[] { false, true })
                {
                    BoltShadow.TestForget();
                    float Both(float power, out float light) => turned ? Cast(camera, away, 1.2f, close, power, out two, out _, out light).Equals(0f) ? 0f : 1f : Cast(camera, close, power, away, 1.2f, out two, out _, out light);
                    float throws = Till(() => Both(0.5f, out _));
                    Hold(throws > 0.99f && (turned ? BoltShadow.TestSeed == 22f : BoltShadow.TestSeed == 11f) && two == turned, "a near bolt and one 12 km off, the near one " + (turned ? "second" : "first") + ": the shadow is the near one's, and the lighting is told which of the two it is");
                    float last = 1f, lost = 0f;
                    for (float power = 0.5f; power > 0.001f; power *= 0.8f)
                    {
                        float it = Both(power, out _);
                        if (it < 0.99f && last > 0.99f)
                            lost = power;
                        last = it;
                    }

                    Hold(lost < 0.02f, "it dies away: " + (lost > 0f ? "its shadow goes when it has " + F(100.0 * lost / 0.5, "0.0") + "% of its light" : "its shadow stays to the end"));
                }

                // Begun far off and flown towards, 40 m from one frame to the next (two and a half kilometres a second): the shadow comes by degrees.
                BoltShadow.TestForget();
                float before = 0f, jump = 0f, first = 0f;
                Vector3D from = new Vector3D(-7000, 1000, 8000);
                double comes = (from - close).Length();
                for (double off = comes; off > 1500.0; off -= 40.0)
                {
                    Vector3D eye = Base.World.Translation + close + (from - close) * (off / comes);
                    float it = Cast(eye, close, 0.5f, default, 0f, out _, out _, out _);
                    if (off == comes)
                        first = it;
                    jump = Math.Max(jump, Math.Abs(it - before));
                    before = it;
                    Thread.Sleep(3);
                }

                Hold(first == 0f && before > 0.99f && jump < 0.05f && BoltShadow.TestSkyReady, "a bolt that begins " + F(comes / 1000.0, "0.0") + " km off and is flown towards: none at first, whole at the end, with its hills, by steps of " + F(jump, "0.000") + " at the most");

                // A shader that cannot be made (memory runs out while it is built): the frame goes on.
                BoltShadow.Release();
                FieldInfo making = typeof(BoltShadow).GetField("_making", All);
                object makes = making.GetValue(null);
                making.SetValue(null, Task.FromException<byte[]>(new OutOfMemoryException("made up by the check")));
                fault = null;
                try
                {
                    Lightning.Active = false;
                    Lightning.Near = true;
                    for (int n = 0; n < 3; n++)
                        BoltShadow.Draw(device, c, seen, view, projection);
                }
                catch (Exception ex)
                {
                    fault = ex;
                }

                Lightning.Near = nearWas;
                making.SetValue(null, makes);
                BoltShadow.Release();
                Hold(fault == null, "its shader cannot be made while the storm comes: the lighting goes on without it" + (fault == null ? "" : ", " + fault.GetType().Name + " thrown into it"));
                Slider(had);
                BoltShadow.TestForget();
                c.ClearState();
            }
        }

        private static byte[][] _boltSnow;

        private static void BoltOne(Device device, Strike strike, Pictured p, byte[] asking, byte[] struck, byte[] fetching, byte[] struckFetching, string folder, bool hardware)
        {
            const double near = 0.05;
            int wide = FewWide, high = FewHigh;
            int hadThings = Things.Count;
            if (strike.Many)
                foreach (Vector3D at in new[] { Base.At(-40, 0, 60), Base.At(-30, 0, 120), Base.At(120, 0, 110), Base.At(70, 0, 160) })
                {
                    var more = new Thing(20 + Things.Count, 2.5, new Vector3I(0, 0, 0), new Vector3I(8, 4, 12), Laid(at, 62.0 + 40.0 * Things.Count, 0.5 * 2.5));
                    more.Fill(0, 4, 0, 32, 12, 48, 3, Colour(0.3, 0.3, 0.33));
                    more.Fill(8, 12, 8, 24, 16, 40, 3, Colour(0.3, 0.3, 0.33));
                    more.Fill(4, 0, 4, 6, 4, 44, 3, Colour(0.3, 0.3, 0.33));
                    more.Fill(26, 0, 4, 28, 4, 44, 3, Colour(0.3, 0.3, 0.33));
                    Things.Add(more);
                }
            int hadFine = Fine.Count;
            if (strike.Near != null)
            {
                var bars = new Bars { On = new Thing(51, 1.0, Vector3I.Zero, Vector3I.One, MatrixD.Identity) };
                strike.Near(bars);
                Fine.Add(bars);
            }

            SkyTimes = strike.Night;
            SendSky(device);
            strike.Eye.Y = Math.Max(strike.Eye.Y, BoltLand(strike.Eye.X, strike.Eye.Z) + 1.5);
            double tanX = Math.Tan(strike.Wide * Math.PI / 360.0), tanY = tanX * high / wide;
            MatrixD look = MatrixD.CreateWorld(strike.Eye, Vector3D.Normalize(strike.To - strike.Eye), new Vector3D(0, 1, 0));
            Vector3D mid = Base.World.Translation * new Vector3D(1, 0, 1), foot = mid + strike.Foot, camera = strike.Eye;
            double fromMid = strike.Foot.Length();
            foot.Y = fromMid < 5000.0 ? BoltLand(foot.X, foot.Z) : Math.Sqrt(Math.Max(BoltBall * BoltBall - fromMid * fromMid, 0.0)) - BoltBall;
            Vector3D up = Vector3D.Normalize(foot - (mid - new Vector3D(0, BoltBall, 0))), flash = foot + up * strike.High;
            var at0 = new Vector4((Vector3)(flash - camera), (float)strike.Power);
            var to0 = new Vector4((Vector3)((strike.Bolt ? foot : flash) - camera), strike.Bolt ? 0.05f + 0.9f * (Math.Abs(strike.File.Split('-')[0].GetHashCode()) % 997) / 997f : -1f);
            var hue0 = new Vector4(0.92f, 0.97f, 1.25f, 1f);
            const float bright = 0.5f * 16f * 1.3f * 2.0333f;

            BoltPicture(strike, look, tanX, tanY, near, p);
            DeviceContext c = device.ImmediateContext;
            var owned = new List<IDisposable>();
            T Own<T>(T one) where T : IDisposable
            {
                owned.Add(one);
                return one;
            }

            try
            {
                ShaderResourceView Sent<T>(T[] from, int w, int h, Format format, int each) where T : struct
                {
                    Texture2D texture = Own(new Texture2D(device, new Texture2DDescription { Width = w, Height = h, ArraySize = 1, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource }));
                    c.UpdateSubresource(from, texture, 0, w * each);
                    return Own(new ShaderResourceView(device, texture));
                }

                Vector4[] cells = SkyCells();
                for (int k = 0; k < 32; k++)
                    cells[k] = new Vector4(cells[k].X * (float)SkyTimes, cells[k].Y * (float)SkyTimes, cells[k].Z * (float)SkyTimes, cells[k].W);
                var pictures = new Dictionary<int, ShaderResourceView>
                {
                    [0] = Sent(p.Depth, wide, high, Format.R32_Float, 4), [1] = Sent(p.Colour, wide, high, Format.R8G8B8A8_UNorm_SRgb, 4), [2] = Sent(p.Normal, wide, high, Format.R10G10B10A2_UNorm, 4), [3] = Sent(p.More, wide, high, Format.R8G8B8A8_UNorm, 4),
                    [4] = Sent(new ushort[wide * high], wide, high, Format.R8G8_UInt, 2), [12] = Sent(new byte[] { 255 }, 1, 1, Format.R8_UNorm, 1), [19] = Sent(new byte[wide * high], wide, high, Format.R8_UNorm, 1),
                    [15] = Sent(Lut(), 64, 64, Format.R32G32_Float, 8), [ShaderOverride.SkyLightSlot] = Sent(cells, 8, 7, Format.R32G32B32A32_Float, 16), [ShaderOverride.SkySeenSlot] = _skyView,
                };
                using (Buffer spare = World(device, out ShaderResourceView table))
                    pictures[120] = Own(table);
                VertexShader whole;
                using (ShaderBin.Built built = ShaderBin.Compile("struct V { float4 p : SV_Position; float2 uv : TEXCOORD0; }; V main(uint i : SV_VertexID) { V v; v.uv = float2((i << 1) & 2, i & 2); v.p = float4(v.uv * float2(2, -2) + float2(-1, 1), 0, 1); return v; }", "main", "vs_5_0"))
                    whole = Own(new VertexShader(device, built.Bytecode));
                PixelShader asks = Own(new PixelShader(device, asking)), with = Own(new PixelShader(device, struck));
                PixelShader fetches = Own(new PixelShader(device, fetching)), withFetching = Own(new PixelShader(device, struckFetching));
                SamplerState smooth = Own(new SamplerState(device, new SamplerStateDescription { Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp, MaximumLod = float.MaxValue }));
                Texture2D target = Own(new Texture2D(device, new Texture2DDescription { Width = wide, Height = high, ArraySize = 1, MipLevels = 1, Format = Format.R11G11B10_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource }));
                RenderTargetView into = Own(new RenderTargetView(device, target));
                Buffer frame = Own(Buffer.Create(device, Frame(look, tanX, tanY, near, wide, high), new BufferDescription(2048, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));
                Matrix view = (Matrix)MatrixD.Transpose(MatrixD.CreateWorld(Vector3D.Zero, look.Forward, look.Up));
                var projection = new Matrix((float)(1.0 / tanX), 0, 0, 0, 0, (float)(1.0 / tanY), 0, 0, 0, 0, 0, -1f, 0f, 0f, (float)near, 0f);

                // The blocks and the ground near by, as the rain's shadow has them.
                LightLattice.Told things = Tell(camera);
                var falls = new FallShadow.State { Camera = camera, CameraThen = camera, Blocks = things.Blocks, Count = things.Count };
                Array.Copy(things.Grids, falls.Grids, Math.Min(things.Grids.Length, falls.Grids.Length));
                for (int way = 0; way < FallShadow.Ways; way++)
                    falls.Goes[way] = new Vector3(0f, -8f, 0f);
                foreach (int m in new[] { 0, 1 })
                {
                    float place = m == 0 ? 1f : 4f;
                    var tall = new float[RainTops.Side * RainTops.Side];
                    // (As RainTopsMaker lays them: heights over the camera, places counted east and north of it.)
                    for (int y = 0; y < RainTops.Side; y++)
                        for (int x = 0; x < RainTops.Side; x++)
                            tall[x + RainTops.Side * y] = (float)(BoltLand(camera.X + (x - RainTops.Side / 2 + 0.5) * place, camera.Z - (y - RainTops.Side / 2 + 0.5) * place) - camera.Y);
                    falls.Grounds[FallShadow.Straight * 2 + m] = new FallShadow.Ground { High = tall, Place = place, At = camera, East = Vector3.Right, North = Vector3.Forward, Up = Vector3.Up, FirstX = -RainTops.Side / 2, FirstY = -RainTops.Side / 2 };
                }

                FallShadow.Send(device, c, falls);
                if (strike.Cloud)
                    BoltShadow.TestBox = BoltCloud(device, flash, foot, mid, owned);

                Buffer plain = null, longer = null;
                BoltShadow.Behind behind = BoltShadow.Behind.Nothing;
                bool told = false;
                Vector4[] Numbers(Vector4 at)
                {
                    var v = new Vector4[23];
                    v[0] = new Vector4((Vector3)(mid - new Vector3D(0, BoltBall, 0) - camera), (float)BoltBall - 1000f);
                    v[1] = new Vector4(0.2f, 0.5f, 0.1f, 8000f);
                    v[2] = new Vector4(64, 32, 12f, 7.5f);
                    v[3] = new Vector4(0f, 12f, 1f, 0f);
                    v[4] = new Vector4(0f, 0f, 0f, 1f);
                    v[5] = new Vector4(16f, 16f, 16f, 1.3f * 2.0333f);
                    v[9] = new Vector4((float)BoltBall, 1000f, 0f, 0f);
                    v[10] = new Vector4(0f, 1f, 0.4f * (float)SkyTimes, 0.1f);
                    v[11] = at;
                    v[13] = hue0;
                    return v;
                }

                // Before: by distance alone, from the flash in its cloud. Now: as the plugin hands it over.
                void Ready(bool now)
                {
                    Vector4 at = at0;
                    behind = BoltShadow.Behind.Nothing;
                    told = false;
                    plain?.Dispose();
                    longer?.Dispose();
                    longer = null;
                    LightLattice.Told all = Tell(camera);
                    if (now)
                    {
                        if (!_boltGoesOn)
                            BoltShadow.TestForget();
                        BoltShadow.Cast(device, c, pictures[0], camera, view, projection, at0, to0, hue0, Vector4.Zero, new Vector4(0, 0, 0, -1), Vector4.One);
                        for (int n = 0; strike.Bolt && n < 1000 && !BoltShadow.TestSkyWhole; n++)
                        {
                            Thread.Sleep(10);
                            BoltShadow.Cast(device, c, pictures[0], camera, view, projection, at0, to0, hue0, Vector4.Zero, new Vector4(0, 0, 0, -1), Vector4.One);
                        }

                        if (strike.Bolt)
                            _say("      the skyline worked out in " + F(BoltShadow.TestSkyTook, "0.0") + " ms on its thread");
                        behind = BoltShadow.Here(camera, ref at, to0);
                        told = BoltShadow.Tell(c, camera, at0, to0, hue0, Vector4.Zero, new Vector4(0, 0, 0, -1), Vector4.One, behind, BoltShadow.Behind.Nothing, bright, out BoltShadow.ForLighting more);
                        Vector4[] v = Numbers(new Vector4(at0.X, at0.Y, at0.Z, at0.W * behind.Both));
                        plain = Buffer.Create(device, v.Take(15).ToArray(), new BufferDescription(15 * 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
                        v[15] = more.Seen0; v[16] = more.Seen1; v[17] = more.At; v[18] = more.Here; v[19] = more.Shift; v[20] = more.Across; v[21] = more.Down; v[22] = more.Deep;
                        longer = Buffer.Create(device, v, new BufferDescription(23 * 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
                    }
                    else
                        plain = Buffer.Create(device, Numbers(at0).Take(15).ToArray(), new BufferDescription(15 * 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
                    LightDiscs.AddFlash(all, at, hue0, bright, behind.Straight, behind.Round);
                    for (int n = 0; n < 40; n++)
                    {
                        LightLattice.Run(device, all);
                        c.Flush();
                    }
                }

                void Lit(PixelShader by, bool few = false)
                {
                    c.Rasterizer.SetViewport(0, 0, wide, high);
                    c.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                    c.VertexShader.Set(whole);
                    c.PixelShader.Set(by);
                    c.PixelShader.SetConstantBuffer(0, frame);
                    for (int s = 0; s < 4; s++)
                        c.PixelShader.SetSampler(s, smooth);
                    foreach (KeyValuePair<int, ShaderResourceView> one in pictures)
                        c.PixelShader.SetShaderResource(one.Key, one.Value);
                    LightLattice.Bind(c.PixelShader, false);
                    LightLattice.BindLean(c.PixelShader, false);
                    c.PixelShader.SetConstantBuffer(13, longer ?? plain);
                    c.PixelShader.SetSampler(13, smooth);
                    c.PixelShader.SetShaderResource(126, BoltShadow.TestSees);
                    if (few)
                    {
                        LightFew.Always = true;
                        LightFew.Work(device, c, pictures[0], pictures[2], frame, wide, high);
                        LightFew.Always = false;
                    }

                    c.OutputMerger.SetRenderTargets(into);
                    c.Draw(3, 0);
                }

                LightLattice.Release();
                _ground = null;
                int hadStep = WeatherState.PerfLightPixels;
                WeatherState.PerfLightPixels = 0;
                Settle(device, camera);
                Ready(false);
                Lit(asks);
                c.ClearState();
                Vector3[] before = Read(device, target, wide, high);
                Ready(true);
                Lit(told ? with : asks);
                c.ClearState();
                Vector3[] after = Read(device, target, wide, high);
                _boltBefore = before;
                _boltAfter = after;
                double shown = 0.2 / Math.Max(Mean(before, p), 1e-6);
                BoltSave(Path.Combine(folder, strike.File + "-before.ppm"), before, p, shown, strike, look, tanX, tanY, near, flash, foot);
                BoltSave(Path.Combine(folder, strike.File + "-now.ppm"), after, p, shown, strike, look, tanX, tanY, near, flash, foot);
                _say("   " + strike.Name + ": the light on what is seen, now against before " + F(Mean(after, p) / Math.Max(Mean(before, p), 1e-9), "0.0000") + " (straight " + F(behind.Straight) + ", thrown about " + F(behind.Round) + "); the shader " + (told ? "for a flash" : "of every other frame")
                    + (told || strike.Bolt ? "" : "; " + before.Zip(after, (a, b) => a != b).Count(d => d) + " pixels differ"));
                // With the light in lying snow: asked for nothing it is the same picture; asked for something ($env:WS_LIGHT_SNOW, which lays snow in the view as well) the shadow is there all the same.
                Buffer SnowNumbers(float[] ask)
                {
                    var numbers = new float[ShelterFeed.FloatCount];
                    Array.Copy(ask, 0, numbers, ShelterFeed.SnowLightIndex, 3);
                    numbers[ShelterFeed.SnowLightIndex + 3] = 1f;
                    return Own(Buffer.Create(device, numbers, new BufferDescription(numbers.Length * 4, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));
                }

                PixelShader snowy = Own(new PixelShader(device, _boltSnow[0])), withSnowy = Own(new PixelShader(device, _boltSnow[1])), withSnowyFetching = Own(new PixelShader(device, _boltSnow[2]));
                Buffer noSnow = SnowNumbers(new float[3]), snowAsked = SnowNumbers(SnowAsked ?? new float[3]);
                void Snowed(PixelShader by, Buffer numbers, bool few = false)
                {
                    c.PixelShader.SetConstantBuffer(ShelterFeed.ConstantSlot, numbers);
                    Lit(by, few);
                }

                if (told)
                {
                    Snowed(withSnowy, noSnow);
                    c.ClearState();
                    Vector3[] idle = Read(device, target, wide, high);
                    int off = 0;
                    float most = 0f;
                    for (int k = 0; k < idle.Length; k++)
                        if (idle[k] != after[k])
                        {
                            off++;
                            most = Math.Max(most, (idle[k] - after[k]).AbsMax() / Math.Max(after[k].AbsMax(), 1e-6f));
                        }
                    _say("      with the light in lying snow, asked for nothing: " + off + " pixels differ, by " + F(100.0 * most, "0.00") + "% at the most");
                    _failed |= off > 2e-5 * idle.Length || most > 0.03f;
                    if (SnowAsked != null)
                    {
                        Buffer had = longer;
                        longer = null;
                        Lit(asks);
                        c.ClearState();
                        Vector3[] bare = Read(device, target, wide, high);
                        Snowed(snowy, snowAsked);
                        c.ClearState();
                        Vector3[] lies = Read(device, target, wide, high);
                        longer = had;
                        Snowed(withSnowy, snowAsked);
                        c.ClearState();
                        Vector3[] both = Read(device, target, wide, high);
                        BoltSave(Path.Combine(folder, strike.File + "-snow-now.ppm"), both, p, shown, strike, look, tanX, tanY, near, flash, foot);
                        // (Where the shadow takes most of the light off without the snow's, it has to with it.)
                        long dark = 0, kept = 0;
                        for (int k = 0; k < both.Length; k++)
                            if (Lum((Vector3D)after[k]) < 0.5 * Lum((Vector3D)bare[k]))
                            {
                                dark++;
                                kept += Lum((Vector3D)both[k]) < 0.65 * Lum((Vector3D)lies[k]) ? 1 : 0;
                            }
                        _say("      asked for " + string.Join(":", SnowAsked.Select(v => F(v, "0.##"))) + ": " + F(100.0 * both.Where((v, k) => v != after[k]).Count() / both.Length, "0.0") + "% of the pixels have light in snow; of " + dark + " in the shadow " + F(100.0 * kept / Math.Max(dark, 1), "0.0") + "% are in it with that too; "
                            + both.Count(v => !v.IsValid() || v.Min() < 0f) + " out of range");
                        _failed |= dark > 1000 && kept < 0.9 * dark || both.Any(v => !v.IsValid() || v.Min() < 0f);
                    }
                }

                if (strike.Bolt)
                    BoltTruth(device, strike, look, tanX, tanY, near, p, flash, foot, folder);
                if (hardware && strike.Time)
                {
                    // In turns, the quickest of the middles.
                    double was = 1e9, now = 1e9, wasFew = 1e9, nowFew = 1e9, pass = 1e9, calm = 1e9, snowWas = 1e9, snowNow = 1e9;
                    void Again()
                    {
                        BoltShadow.TestForget();
                        BoltShadow.Cast(device, c, pictures[0], camera, view, projection, at0, to0, hue0, Vector4.Zero, new Vector4(0, 0, 0, -1), Vector4.One);
                    }

                    for (int round = 0; round < 8; round++)
                    {
                        Buffer had = longer;
                        longer = null;
                        was = Math.Min(was, Timed(device, 20, () => Lit(asks), () => c.ClearState()));
                        WeatherState.PerfLightPixels = 1;
                        wasFew = Math.Min(wasFew, Timed(device, 20, () => Lit(fetches, true), () => c.ClearState()));
                        WeatherState.PerfLightPixels = 0;
                        longer = had;
                        if (SnowAsked != null)
                        {
                            snowNow = Math.Min(snowNow, Timed(device, 20, () => Snowed(told ? withSnowy : snowy, snowAsked), () => c.ClearState()));
                            longer = null;
                            snowWas = Math.Min(snowWas, Timed(device, 20, () => Snowed(snowy, snowAsked), () => c.ClearState()));
                            longer = had;
                        }

                        now = Math.Min(now, Timed(device, 20, () => Lit(told ? with : asks), () => c.ClearState()));
                        WeatherState.PerfLightPixels = 1;
                        nowFew = Math.Min(nowFew, Timed(device, 20, () => Lit(told ? withFetching : fetches, true), () => c.ClearState()));
                        WeatherState.PerfLightPixels = 0;
                        pass = Math.Min(pass, Timed(device, 20, Again, () => c.ClearState()));
                        calm = Math.Min(calm, Timed(device, 20, () => { }, null));
                    }

                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    for (int k = 0; k < 200; k++)
                        Again();
                    double hand = watch.Elapsed.TotalMilliseconds / 200.0;
                    watch.Restart();
                    for (int k = 0; k < 200; k++)
                    {
                        BoltShadow.TestForget(true);
                        BoltShadow.Cast(device, c, pictures[0], camera, view, projection, at0, to0, hue0, Vector4.Zero, new Vector4(0, 0, 0, -1), Vector4.One);
                    }

                    double goesOn = watch.Elapsed.TotalMilliseconds / 200.0;
                    _say("      cost: the picture of the shadow " + F(pass, "0.000") + " ms (" + F(calm, "0.000") + " for nothing); the lighting " + F(was, "0.000") + " ms before, " + F(now, "0.000") + " now; with bounce light for half the pixels " + F(wasFew, "0.000") + " and " + F(nowFew, "0.000")
                        + "; the drawing thread " + F(goesOn, "0.000") + " ms to hand it over, " + F(hand, "0.000") + " in the first frame of a bolt" + (SnowAsked != null ? "; the lighting with the light in snow " + F(snowWas, "0.000") + " before, " + F(snowNow, "0.000") + " now" : ""));
                }

                WeatherState.PerfLightPixels = hadStep;
                plain?.Dispose();
                longer?.Dispose();
            }
            finally
            {
                BoltShadow.TestBox = null;
                Things.RemoveRange(hadThings, Things.Count - hadThings);
                Fine.RemoveRange(hadFine, Fine.Count - hadFine);
                c.ClearState();
                for (int k = owned.Count - 1; k >= 0; k--)
                    owned[k].Dispose();
            }
        }

        private static double Mean(Vector3[] of, Pictured p)
        {
            double sum = 0.0;
            int many = 0;
            for (int k = 0; k < of.Length; k += 5)
                if (p.Depth[k] > 0f)
                {
                    sum += Lum((Vector3D)of[k]);
                    many++;
                }
            return sum / Math.Max(many, 1);
        }

        private static void BoltPicture(Strike strike, MatrixD look, double tanX, double tanY, double near, Pictured into)
        {
            Parallel.For(0, FewHigh, new ParallelOptions { MaxDegreeOfParallelism = int.Parse(Environment.GetEnvironmentVariable("WS_LIGHT_THREADS") ?? "8") }, y =>
            {
                Thread.CurrentThread.Priority = System.Threading.ThreadPriority.BelowNormal;
                for (int x = 0; x < FewWide; x++)
                {
                    Vector3D way = Ray(look, tanX, tanY, (x + 0.5) / FewWide, (y + 0.5) / FewHigh);
                    double length = way.Length();
                    way /= length;
                    int k = x + FewWide * y;
                    into.Depth[k] = 0f;
                    into.Colour[k] = into.Normal[k] = into.More[k] = 0;
                    if (!BoltSeen(strike.Eye, way, 9000.0, out double far, out Vector3D n, out Vector3D gives, out int kind))
                        continue;
                    into.Depth[k] = (float)(near / (far / length));
                    into.Colour[k] = Srgb(gives.X) | Srgb(gives.Y) << 8 | Srgb(gives.Z) << 16;
                    Vector3D v = new Vector3D(Vector3D.Dot(n, look.Right), Vector3D.Dot(n, look.Up), Vector3D.Dot(n, look.Backward));
                    double q = Math.Sqrt(Math.Max(v.Z, -0.999) * 8.0 + 8.0);
                    into.Normal[k] = (uint)Math.Min(Math.Max((v.X / q + 0.5) * 1023.0 + 0.5, 0), 1023) | (uint)Math.Min(Math.Max((v.Y / q + 0.5) * 1023.0 + 0.5, 0), 1023) << 10 | 1023u << 20 | (kind == 0 ? 3u << 30 : 0u);
                    into.More[k] = 90u << 8;
                    if (SnowAsked != null)
                    {
                        // (And as in a hollow, a good third of the light from round about kept off: without a sun or a moon in the sky that is all there is for the light in snow to change.)
                        SnowOn(into, k, strike.Eye + way * far, n, kind);
                        into.Normal[k] = into.Normal[k] & ~(1023u << 20) | 640u << 20;
                    }
                }
            });
        }

        // The picture of the shadow against lines followed to the same four heights of the channel, a place of it at a time.
        private static void BoltTruth(Device device, Strike strike, MatrixD look, double tanX, double tanY, double near, Pictured p, Vector3D flash, Vector3D foot, string folder)
        {
            int across = FewWide / 8, down = FewHigh / 8;
            var got = new VRageMath.PackedVector.HalfVector2[across * down];
            using (var made = BoltShadow.TestSees.ResourceAs<Texture2D>())
            {
                Texture2DDescription d = made.Description;
                d.BindFlags = BindFlags.None;
                d.Usage = ResourceUsage.Staging;
                d.CpuAccessFlags = CpuAccessFlags.Read;
                d.OptionFlags = ResourceOptionFlags.None;
                using (var back = new Texture2D(device, d))
                {
                    device.ImmediateContext.CopyResource(made, back);
                    SharpDX.DataBox box = device.ImmediateContext.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                    for (int y = 0; y < down; y++)
                        SharpDX.Utilities.Read(box.DataPointer + y * box.RowPitch, got, y * across, across);
                    device.ImmediateContext.UnmapSubresource(back, 0);
                }
            }

            Vector3D light = BoltShadow.TestLight, rises = BoltShadow.TestTall;
            int seen = 0, dark = 0, lit = 0, leaks = 0, lost = 0;
            double off = 0.0, lean = 0.0;
            var both = new byte[3 * across * down * 2];         // (the picture of the shadow and, under it, what the lines say)
            var gate = new object();
            Parallel.For(0, down, new ParallelOptions { MaxDegreeOfParallelism = 8 }, y =>
            {
                for (int x = 0; x < across; x++)
                {
                    Vector2 has = got[x + across * y].ToVector2();
                    if (has.X < 0f)
                        continue;
                    int k = (x * 8 + 4) + FewWide * (y * 8 + 4);
                    Vector3D way = Ray(look, tanX, tanY, (x * 8 + 4.5) / FewWide, (y * 8 + 4.5) / FewHigh);
                    double sees = 0.0;
                    if (!BoltSeen(strike.Eye, Vector3D.Normalize(way), 9000.0, out double far, out Vector3D n, out _, out _))
                        continue;
                    Vector3D at = strike.Eye + Vector3D.Normalize(way) * far + n * 0.02;
                    if (Vector3D.Dot(n, light - at) <= 0.0)
                        continue;
                    for (double h = -0.875; h < 1.0; h += 0.25)
                    {
                        Vector3D to = light + rises * h - at;
                        double most = to.Length();
                        if (!BoltSeen(at, to / most, most, out _, out _, out _, out _))
                            sees += 0.125;
                    }

                    lock (gate)
                    {
                        seen++;
                        off += Math.Abs(sees - has.X);
                        lean += has.X - sees;
                        for (int j = 0; j < 3; j++)
                        {
                            both[3 * (x + across * y) + j] = (byte)(255 * MathHelper.Clamp(has.X, 0f, 1f));
                            both[3 * (x + across * (y + down)) + j] = (byte)(255 * sees);
                        }
                        dark += sees == 0.0 ? 1 : 0;
                        lit += sees == 1.0 ? 1 : 0;
                        leaks += sees == 0.0 && has.X > 0.5 ? 1 : 0;
                        lost += sees == 1.0 && has.X < 0.5 ? 1 : 0;
                    }
                }
            });
            using (FileStream to = File.Create(Path.Combine(folder, strike.File + "-shadow.ppm")))
            {
                byte[] head = System.Text.Encoding.ASCII.GetBytes("P6\n" + across + " " + 2 * down + "\n255\n");
                to.Write(head, 0, head.Length);
                to.Write(both, 0, both.Length);
            }

            _say("      the shadow against lines followed: " + seen + " places face the bolt, " + dark + " of them dark and " + lit + " lit; off by " + F(off / Math.Max(seen, 1), "0.000") + " in the mean (" + (lean < 0.0 ? "too dark by " : "too bright by ") + F(Math.Abs(lean) / Math.Max(seen, 1), "0.000") + "); lit where it is dark " + F(100.0 * leaks / Math.Max(dark, 1), "0.0") + "%, dark where it is lit " + F(100.0 * lost / Math.Max(lit, 1), "0.0") + "%"
                + (strike.Cloud ? " (the lines know nothing of the cloud)" : ""));
        }

        private static void BoltSave(string file, Vector3[] of, Pictured p, double shown, Strike strike, MatrixD look, double tanX, double tanY, double near, Vector3D flash, Vector3D foot)
        {
            int wide = FewWide, high = FewHigh;
            var bytes = new byte[3 * wide * high];
            var glow = new float[wide * high];
            if (strike.Bolt)
            {
                // (The bolt itself is not part of this check: a line is drawn where it stands, so that one sees where the light comes from.)
                var any = new Random(3);
                Vector3D had = foot, side = Vector3D.Normalize(Vector3D.Cross(flash - foot, look.Forward));
                double wander = 0.0;
                for (int k = 1; k <= 60; k++)
                {
                    wander = k == 60 ? 0.0 : wander * 0.8 + (any.NextDouble() - 0.5) * 60.0;
                    Vector3D next = foot + (flash - foot) * (k / 60.0) + side * wander;
                    for (int j = 0; j < 160; j++)
                    {
                        Vector3D q = had + (next - had) * (j / 160.0) - strike.Eye;
                        double deep = Vector3D.Dot(q, look.Forward);
                        if (deep < 1.0)
                            continue;
                        int px = (int)((Vector3D.Dot(q, look.Right) / deep / tanX * 0.5 + 0.5) * wide), py = (int)((0.5 - Vector3D.Dot(q, look.Up) / deep / tanY * 0.5) * high);
                        for (int dy = -14; dy <= 14; dy++)
                            for (int dx = -14; dx <= 14; dx++)
                            {
                                int x = px + dx, y = py + dy;
                                if (x < 0 || y < 0 || x >= wide || y >= high || p.Depth[x + wide * y] > 0f && near / p.Depth[x + wide * y] < deep)
                                    continue;
                                float r = (float)Math.Sqrt(dx * dx + dy * dy);
                                glow[x + wide * y] = Math.Max(glow[x + wide * y], r < 3f ? 1f : 0.45f * (float)Math.Exp(-(r - 3f) / 4f));
                            }
                    }

                    had = next;
                }
            }

            for (int k = 0; k < of.Length; k++)
            {
                bool sky = p.Depth[k] <= 0f;
                double fade = (k / wide) / (double)high;
                var v = sky ? new Vector3D(0.022, 0.026, 0.042) * (0.7 + 0.8 * fade) : (Vector3D)of[k] * shown;
                v += new Vector3D(0.8, 0.85, 1.2) * glow[k] * 1.5;
                bytes[3 * k] = (byte)(Tone(v.X) + 0.5);
                bytes[3 * k + 1] = (byte)(Tone(v.Y) + 0.5);
                bytes[3 * k + 2] = (byte)(Tone(v.Z) + 0.5);
            }

            using (FileStream to = File.Create(file))
            {
                byte[] head = System.Text.Encoding.ASCII.GetBytes("P6\n" + wide + " " + high + "\n255\n");
                to.Write(head, 0, head.Length);
                to.Write(bytes, 0, bytes.Length);
            }
        }

        // A bank of cloud with a gap in it, in the box's own measures (CloudDrawFlashBox.hlsl): how thick it is between the channel and each place.
        private static ShaderResourceView BoltCloud(Device device, Vector3D flash, Vector3D foot, Vector3D mid, List<IDisposable> owned)
        {
            const int w = 48, h = 48, d = 32;
            var cells = new float[w * h * d * 2];
            Vector3D up = Vector3D.Normalize(flash - (mid - new Vector3D(0, BoltBall, 0))), by = Math.Abs(up.Y) < 0.9 ? new Vector3D(0, 1, 0) : new Vector3D(1, 0, 0);
            Vector3D east = Vector3D.Normalize(Vector3D.Cross(by, up)), north = Vector3D.Cross(up, east), ab = foot - flash;
            Vector3D side = Vector3D.Normalize(Vector3D.Cross(foot - mid, up));
            double Out(double v, double half) => Math.Sinh((v * 2.0 - 1.0) * 1.8) / Math.Sinh(1.8) * half;
            Parallel.For(0, d, z =>
            {
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        Vector3D m = east * Out((x + 0.5) / w, 13000) + north * Out((y + 0.5) / h, 13000) + up * Out((z + 0.5) / d, 9000), at = flash + m;
                        Vector3D on = flash + ab * MathHelper.Clamp(Vector3D.Dot(m, ab) / ab.LengthSquared(), 0.0, 1.0), way = at - on;
                        double far = way.Length(), thick = 0.0;
                        for (int k = 0; k < 64; k++)
                        {
                            Vector3D q = on + way * ((k + 0.5) / 64.0) - mid;
                            // (A low bank a good third of the way to the bolt, before half of the base.)
                            Vector3D c = (q - (foot - mid) * 0.45 - side * 60.0 - new Vector3D(0, 60, 0)) / new Vector3D(70, 90, 70);
                            thick += far / 64.0 * 0.012 * MathHelper.Clamp(2.0 * (1.0 - c.LengthSquared()), 0.0, 1.0);
                        }

                        cells[x + w * (y + h * z)] = (float)(thick / Math.Max(0.001 * far, 1e-4));
                    }
            });
            var texture = new Texture3D(device, new Texture3DDescription { Width = w, Height = h, Depth = d * 2, MipLevels = 1, Format = Format.R32_Float, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource });
            device.ImmediateContext.UpdateSubresource(cells, texture, 0, w * 4, w * h * 4);
            var seen = new ShaderResourceView(device, texture);
            owned.Add(texture);
            owned.Add(seen);
            return seen;
        }

        // On planets of every size, places and flashes at random: all the light where the straight line clears the ground by more than the glow is wide there, none where it goes as deep under it; and never more than there was.
        private static void BoltBalls()
        {
            var any = new Random(17);
            foreach (double r in new[] { 9500.0, 30000.0, 60000.0, 120000.0, 6371000.0 })
            {
                double small = Math.Min(r / 60000.0, 1.0);
                int wrong = 0, open = 0, shut = 0, unasked = 0;
                for (int n = 0; n < 200000; n++)
                {
                    // (From the ground to orbit, half of them near the ground; the flash one to nine kilometres up, less on a small one.)
                    double high = any.Next(2) == 0 ? 2.0 + 30.0 * any.NextDouble() : 0.8 * r * Math.Pow(any.NextDouble(), 4.0) + 2.0, turn = Math.PI * Math.Pow(any.NextDouble(), 3.0), up = small * (1000.0 + 8000.0 * any.NextDouble());
                    var rel = new Vector3D(0, r + high, 0);
                    Vector3D to = new Vector3D(Math.Sin(turn) * (r + up), Math.Cos(turn) * (r + up), 0) - rel;
                    double t = MathHelper.Clamp(-Vector3D.Dot(rel, to) / to.LengthSquared(), 0.0, 1.0), over = (rel + to * t).Length() - r;
                    BoltShadow.Behind it = BoltShadow.Planet(rel, to, r, small);
                    if (t <= 0.0 || over > 800.0 * small * t + 3.0)
                    {
                        open++;
                        wrong += it.Straight < 0.999f ? 1 : 0;
                    }
                    else if (over < -2500.0 * small * t - 3.0)
                    {
                        shut++;
                        wrong += it.Straight > 0f || it.Round > 0f ? 1 : 0;
                    }

                    // (What is not asked place by place must have all of it at the camera, and on level ground as far again as half the way to the horizon of the flash.)
                    unasked += !it.Asks && it.Both < 0.9999f ? 1 : 0;
                }

                _say("   the planet in the way, " + F(r / 1000.0, "0.0") + " km to its ground: " + open + " places in the open and " + shut + " behind it, " + wrong + " wrong, " + unasked + " made darker without being asked place by place");
                _failed |= wrong > 0 || unasked > 0;
            }
        }

        // What is left of a storm's flash on the ground, by how far off it is, from the ground, a hilltop and a ship; and how bright it was before.
        private static void BoltFar()
        {
            _say("   a flash 4 km up in its cloud over a planet of 60 km: how much of its light gets here (straight / thrown about), and how bright it is on level ground against a flash 1 km off, before and now");
            const double r = 60000.0;
            double Falls(double d) => 1.0 / (1.0 + d * d / 6250000.0);
            double Level(Vector3D rel, Vector3D to, double a, double b) => (0.75 * a * Math.Max(Vector3D.Dot(Vector3D.Normalize(rel), Vector3D.Normalize(to)), 0.0) + 0.25 * b) * Falls(to.Length());
            var from = new[] { ("the ground", 2.0), ("a hill of 400 m", 400.0), ("a ship 3 km up", 3000.0) };
            var near = new Vector3D(0, r + 2, 0);
            double one = Level(near, new Vector3D(Math.Sin(1000 / r) * (r + 4000), Math.Cos(1000 / r) * (r + 4000), 0) - near, 1, 1);
            foreach ((string name, double high) in from)
                foreach (double km in new[] { 5.0, 15.0, 22.0, 30.0, 45.0 })
                {
                    var rel = new Vector3D(0, r + high, 0);
                    double turn = km * 1000.0 / r;
                    Vector3D to = new Vector3D(Math.Sin(turn) * (r + 4000), Math.Cos(turn) * (r + 4000), 0) - rel;
                    BoltShadow.Behind it = BoltShadow.Planet(rel, to, r, 1.0);
                    _say("      from " + name + ", " + F(km, "0") + " km: " + F(it.Straight) + " / " + F(it.Round) + "; before " + F(100.0 * Level(rel, to, 1, 1) / one, "0.00") + "%, now " + F(100.0 * Level(rel, to, it.Straight, it.Round) / one, "0.00") + "%" + (it.Asks ? " (the ground in view is asked place by place)" : ""));
                }
        }
    }
}
