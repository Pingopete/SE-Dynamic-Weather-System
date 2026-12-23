using System;
using System.Collections.Generic;
using System.IO;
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
    // The check of "Bounce and sky light" on the PERFORMANCE page (LightFew.cs; tools\light-check.ps1 -What few): the hard place of LightCheck.Cubes.cs drawn at the owner's
    // size by the game's lighting shader, with the light from all round worked out for every pixel, for half of them and for a quarter. What is hard about it for neighbours to answer
    // for each other is in the picture only: hills, railings and a grating of thin bars, grooves and bumps in the way surfaces face, puddles. Said for each step: what the lighting
    // costs, how many pixels had to ask for themselves after all, and how many differ from the full picture by more than 1, 4 and 16 of the screen's 255 steps.
    internal static partial class LightCheck
    {
        private static readonly int FewWide = Environment.GetEnvironmentVariable("WS_LIGHT_SMALL") == "1" ? 1920 : 3840, FewHigh = FewWide * 9 / 16;       // (the owner's size; a quarter of it for the processor, which takes ten minutes over the whole)

        // Thin things that stand in the picture and not in the lattices (which know nothing finer than a quarter of a block): bars, laid in one thing's axes, metres.
        private sealed class Bars
        {
            public Thing On;
            public Vector3D Low = new Vector3D(1e9), High = new Vector3D(-1e9);
            public readonly List<BoundingBoxD> All = new List<BoundingBoxD>();
            public Vector3D Gives = new Vector3D(0.35, 0.33, 0.2);

            // (In parts from the thing's lowest corner, as Thing.At has it.)
            public void Add(double x0, double y0, double z0, double x1, double y1, double z1)
            {
                Vector3D a = (new Vector3D(x0, y0, z0) / 4.0 + (Vector3D)On.Min - 0.5) * On.Size, b = (new Vector3D(x1, y1, z1) / 4.0 + (Vector3D)On.Min - 0.5) * On.Size;
                All.Add(new BoundingBoxD(a, b));
                Low = Vector3D.Min(Low, a);
                High = Vector3D.Max(High, b);
            }
        }

        private static readonly List<Bars> Fine = new List<Bars>();

        private static bool Slab(in Vector3D p, in Vector3D d, in Vector3D low, in Vector3D high, double most, out double t, out int axis)
        {
            double enter = 0.0, leave = most;
            axis = -1;
            t = 0.0;
            for (int k = 0; k < 3; k++)
            {
                double dk = d.GetDim(k), pk = p.GetDim(k);
                if (Math.Abs(dk) < 1e-12)
                {
                    if (pk < low.GetDim(k) || pk > high.GetDim(k))
                        return false;
                    continue;
                }

                double a = (low.GetDim(k) - pk) / dk, b = (high.GetDim(k) - pk) / dk;
                if (a > b)
                    (a, b) = (b, a);
                if (a > enter)
                {
                    enter = a;
                    axis = k;
                }

                leave = Math.Min(leave, b);
            }

            t = enter;
            return enter < leave && axis >= 0;
        }

        private static double Hill(double x, double z) => GroundRelief * (Math.Sin(x * 0.55) * Math.Cos(z * 0.43) + 0.4 * Math.Sin(x * 1.9 + z * 1.3));

        // What a pixel shows: Nearest's things, the bars, and the ground with its hills. `kind`: 0 ground, 1 a thing, 2 a bar.
        private static bool Seen(Vector3D from, Vector3D way, double most, out double far, out Vector3D normal, out Vector3D gives, out int kind)
        {
            bool hit = false;
            far = most;
            normal = default;
            gives = default;
            kind = 0;
            foreach (Thing thing in Things)
            {
                double by = 1.0;
                if (!thing.Away && Meets(thing, from, way, far, out double t, out Vector3D n, out uint colour, ref by) && t < far)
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
                if (!Slab(p, d, bars.Low - 1e-3, bars.High + 1e-3, far, out _, out _))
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

            // (The hills go on for a hundred and fifty metres; then the ground is level.)
            double high = GroundRelief * 1.4, reach = Math.Min(far, 150.0), s = 0.0, had = from.Y - Hill(from.X, from.Z);
            if (way.Y < 0.0 || from.Y < high)
            {
                if (from.Y > high)
                    s = (from.Y - high) / -way.Y;
                double last = s;
                while (s < reach)
                {
                    s += Math.Max(0.04, 0.012 * s);
                    Vector3D at = from + way * s;
                    if (at.Y > high && way.Y > 0.0)
                        break;
                    double over = at.Y - Hill(at.X, at.Z);
                    if (over < 0.0)
                    {
                        double a = last, b = s;
                        for (int k = 0; k < 30; k++)
                        {
                            double m = (a + b) * 0.5;
                            Vector3D x = from + way * m;
                            if (x.Y < Hill(x.X, x.Z)) b = m; else a = m;
                        }

                        if (b < far)
                        {
                            hit = true;
                            far = b;
                            Vector3D x = from + way * b;
                            const double e = 0.02;
                            normal = Vector3D.Normalize(new Vector3D(Hill(x.X - e, x.Z) - Hill(x.X + e, x.Z), 2.0 * e, Hill(x.X, x.Z - e) - Hill(x.X, x.Z + e)));
                            gives = (Vector3D)GroundGives;
                            kind = 0;
                        }

                        return hit;
                    }

                    last = s;
                }
            }

            if (way.Y < -1e-9 && from.Y / -way.Y > 150.0 && from.Y / -way.Y < far)
            {
                hit = true;
                far = from.Y / -way.Y;
                normal = new Vector3D(0, 1, 0);
                gives = (Vector3D)GroundGives;
                kind = 0;
            }

            return hit;
        }

        private static double Grain(int x, int y, int z)
        {
            unchecked
            {
                uint h = (uint)x * 73856093u ^ (uint)y * 19349663u ^ (uint)z * 83492791u;
                h ^= h >> 13;
                h *= 0x5bd1e995u;
                h ^= h >> 15;
                return h / 4294967295.0 * 2.0 - 1.0;
            }
        }

        private static double Noise(Vector3D p)
        {
            int x = (int)Math.Floor(p.X), y = (int)Math.Floor(p.Y), z = (int)Math.Floor(p.Z);
            double u = p.X - x, v = p.Y - y, w = p.Z - z, sum = 0.0;
            u = u * u * (3.0 - 2.0 * u);
            v = v * v * (3.0 - 2.0 * v);
            w = w * w * (3.0 - 2.0 * w);
            for (int k = 0; k < 8; k++)
                sum += Grain(x + (k & 1), y + (k >> 1 & 1), z + (k >> 2)) * ((k & 1) != 0 ? u : 1.0 - u) * ((k >> 1 & 1) != 0 ? v : 1.0 - v) * (k >> 2 != 0 ? w : 1.0 - w);
            return sum;
        }

        // The way a surface faces once its texture has had its say: on blocks grooves between plates of 0.625 m and a fine unevenness of some four degrees, on the ground stones and
        // clods to some twenty. Finer than the pixels it goes away, as it does out of the game's smaller copies of its textures.
        private static Vector3D Bumped(Vector3D at, Vector3D n, int kind, double pixel, Thing on)
        {
            Vector3D push = Vector3D.Zero;
            void Wave(double size, double tilt)
            {
                tilt /= 1.0 + 4.0 * (pixel / size) * (pixel / size);
                if (tilt < 1e-3)
                    return;
                push += new Vector3D(Noise(at / size), Noise(at / size + 31.7), Noise(at / size - 17.3)) * tilt;
            }

            if (kind == 0)
            {
                Wave(0.35, 0.35);
                Wave(0.09, 0.3);
                Wave(0.025, 0.25);
            }
            else
            {
                Wave(0.05, 0.08);
                Wave(0.012, 0.08);
            }

            if (kind == 1 && on != null)
            {
                Vector3D p = Vector3D.Transform(at, on.Inv), local = Vector3D.TransformNormal(n, on.Inv);
                for (int k = 0; k < 3; k++)
                {
                    if (Math.Abs(local.GetDim(k)) > 0.5)
                        continue;
                    double cell = p.GetDim(k) / 0.625, off = (cell - Math.Round(cell)) * 0.625;
                    if (Math.Abs(off) > 0.012)
                        continue;
                    Vector3D side = Vector3D.Zero;
                    side.SetDim(k, off > 0.0 ? -0.8 : 0.8);
                    push += Vector3D.TransformNormal(side, on.World) / (1.0 + 4.0 * (pixel / 0.024) * (pixel / 0.024));
                }
            }

            push -= n * Vector3D.Dot(push, n);
            return Vector3D.Normalize(n + push);
        }

        private sealed class Pictured
        {
            public readonly float[] Depth = new float[FewWide * FewHigh];
            public readonly uint[] Colour = new uint[FewWide * FewHigh], Normal = new uint[FewWide * FewHigh], More = new uint[FewWide * FewHigh];
            public readonly byte[] Sunlit = new byte[FewWide * FewHigh];
        }

        private static void Picture(View view, MatrixD look, double tanX, double tanY, double near, Pictured into)
        {
            double pixelWide = 2.0 * tanX / FewWide;
            Thing on = Base;
            Parallel.For(0, FewHigh, new ParallelOptions { MaxDegreeOfParallelism = int.Parse(Environment.GetEnvironmentVariable("WS_LIGHT_THREADS") ?? "4") }, y =>
            {
                Thread.CurrentThread.Priority = System.Threading.ThreadPriority.BelowNormal;
                for (int x = 0; x < FewWide; x++)
                {
                    Vector3D way = Ray(look, tanX, tanY, (x + 0.5) / FewWide, (y + 0.5) / FewHigh);
                    double length = way.Length(), sees = 1.0;
                    way /= length;
                    int k = x + FewWide * y;
                    into.Depth[k] = 0f;
                    into.Colour[k] = into.Normal[k] = into.More[k] = 0;
                    into.Sunlit[k] = 0;
                    bool seen = Seen(view.At, way, 2000.0, out double far, out Vector3D n, out Vector3D gives, out int kind);
                    if (Meadow && Grass(view.At, way, far, out double blade, out Vector3D faces, out double shade))
                    {
                        seen = true;
                        far = blade;
                        n = faces;
                        gives = new Vector3D(0.16, 0.24, 0.07) * shade;
                        kind = 3;
                    }

                    if (!seen)
                        continue;
                    into.Depth[k] = (float)(near / (far / length));
                    Vector3D at = view.At + way * far, shown = kind == 3 ? n : Bumped(at, n, kind, far * pixelWide, on);
                    into.Colour[k] = Srgb(gives.X) | Srgb(gives.Y) << 8 | Srgb(gives.Z) << 16;
                    Vector3D v = new Vector3D(Vector3D.Dot(shown, look.Right), Vector3D.Dot(shown, look.Up), Vector3D.Dot(shown, look.Backward));
                    double p = Math.Sqrt(Math.Max(v.Z, -0.999) * 8.0 + 8.0);
                    into.Normal[k] = (uint)Math.Min(Math.Max((v.X / p + 0.5) * 1023.0 + 0.5, 0), 1023) | (uint)Math.Min(Math.Max((v.Y / p + 0.5) * 1023.0 + 0.5, 0), 1023) << 10 | 1023u << 20;
                    // (Puddles where the ground and the decks lie level, wet gloss round them, and dry walls.)
                    double wet = kind == 3 ? -0.5 : n.Y > 0.9 ? Noise(at / 1.7) : -1.0;
                    into.More[k] = 0u | (wet > 0.25 ? 240u : wet > -0.4 ? 180u : 90u) << 8;
                    if (wet > 0.25)
                    {
                        // (Water lies level.)
                        v = new Vector3D(Vector3D.Dot(n, look.Right), Vector3D.Dot(n, look.Up), Vector3D.Dot(n, look.Backward));
                        p = Math.Sqrt(Math.Max(v.Z, -0.999) * 8.0 + 8.0);
                        into.Normal[k] = (uint)Math.Min(Math.Max((v.X / p + 0.5) * 1023.0 + 0.5, 0), 1023) | (uint)Math.Min(Math.Max((v.Y / p + 0.5) * 1023.0 + 0.5, 0), 1023) << 10 | 1023u << 20;
                    }

                    if (SnowAsked != null)
                        SnowOn(into, k, at, n, kind);
                    if (Meadow)
                        into.Normal[k] |= kind == 3 ? 1u << 30 : kind == 0 ? 3u << 30 : 0u;
                    double lit = Vector3D.Dot(n, (Vector3D)Sun);
                    if (lit > 0.0 && Beam.X > 0f && !Nearest(at + n * 4e-3, (Vector3D)Sun, 2000.0, out _, out _, out _, ref sees))
                        into.Sunlit[k] = (byte)(255.0 * sees);
                }
            });
        }

        // Grass as the game stands it on the ground (Foliage\GrassFoliage.hlsli): upright cards a tuft wide, turned any way about, cut out to blades, leaning in the wind, and facing about as the
        // ground under them does with each blade's own roundness on it. ($env:WS_LIGHT_GRASS = 2. Marked as the game's grass is, and the ground as ground.)
        private static double Wind;                     // seconds
        private static readonly bool Meadow = Environment.GetEnvironmentVariable("WS_LIGHT_GRASS") == "2";

        private static bool Grass(Vector3D from, Vector3D way, double most, out double far, out Vector3D normal, out double shade)
        {
            const double cell = 0.2, tall = 0.42, wide = 0.42;
            far = Math.Min(most, 70.0);
            normal = default;
            shade = 0.0;
            bool hit = false;
            double high = GroundRelief * 1.4 + tall, s = 0.0, flat = Math.Max(Math.Sqrt(way.X * way.X + way.Z * way.Z), 0.3), reach = far;
            if (from.Y > high)
            {
                if (way.Y >= -1e-6)
                    return false;
                s = (from.Y - high) / -way.Y;
            }

            for (; s < reach && s < far + 2.0 * cell; s += cell / flat)
            {
                Vector3D at = from + way * s;
                double over = at.Y - Hill(at.X, at.Z);
                if (over < -0.6)
                    break;
                if (over > tall + cell)
                    continue;
                int cx = (int)Math.Floor(at.X / cell), cz = (int)Math.Floor(at.Z / cell);
                for (int k = 0; k < 9; k++)
                {
                    int x = cx + k % 3 - 1, z = cz + k / 3 - 1;
                    double turn = Grain(x, 1, z) * Math.PI, size = tall * (0.75 + 0.25 * Grain(x, 2, z));
                    var foot = new Vector3D((x + 0.5 + 0.5 * Grain(x, 3, z)) * cell, 0.0, (z + 0.5 + 0.5 * Grain(x, 4, z)) * cell);
                    foot.Y = Hill(foot.X, foot.Z) - 0.02;
                    double sway = 0.22 + 0.16 * Math.Sin(Wind * 2.3 + foot.X * 0.9 + foot.Z * 0.5) + 0.06 * Math.Sin(Wind * 7.1 + foot.X * 3.1);
                    Vector3D along = new Vector3D(Math.Cos(turn), 0.0, Math.Sin(turn)), up = new Vector3D(sway, 1.0, 0.4 * sway), plane = Vector3D.Cross(along, up);
                    double by = Vector3D.Dot(way, plane);
                    if (Math.Abs(by) < 1e-6)
                        continue;
                    double t = Vector3D.Dot(foot - from, plane) / by;
                    if (t <= 0.02 || t >= far)
                        continue;
                    Vector3D p = from + way * t - foot;
                    double v = p.Y / size;
                    if (v < 0.0 || v > 1.0)
                        continue;
                    double u = (Vector3D.Dot(p - up * p.Y, along) / wide + 0.5) * 16.0;
                    if (u < 0.0 || u >= 16.0)
                        continue;
                    int blade = (int)u;
                    double full = 0.7 + 0.3 * Grain(x * 16 + blade, 5, z), mid = u - blade - 0.5;
                    if (v > full || Math.Abs(mid) > 0.42 * (1.0 - v / full))
                        continue;
                    const double e = 0.05;
                    hit = true;
                    far = t;
                    shade = 0.6 + 0.4 * v + 0.15 * Grain(blade, 6, x + 31 * z);
                    normal = Vector3D.Normalize(Vector3D.Normalize(new Vector3D(Hill(foot.X - e, foot.Z) - Hill(foot.X + e, foot.Z), 2.0 * e, Hill(foot.X, foot.Z - e) - Hill(foot.X, foot.Z + e))) + along * (mid * 1.3) + plane * (0.3 * Grain(blade, 7, x - 17 * z)));
                }
            }

            return hit;
        }

        // The worst there can be for neighbours to answer for each other: blades of grass a pixel wide, each on a depth of its own and facing its own way.
        private static void Blades(Pictured p)
        {
            var any = new Random(7);
            var only = new Random(8);
            double share = double.Parse(Environment.GetEnvironmentVariable("WS_LIGHT_SHARE") ?? "1", System.Globalization.CultureInfo.InvariantCulture);
            bool[] rough = Enumerable.Range(0, (FewWide / 32 + 1) * (FewHigh / 32 + 1)).Select(n => only.NextDouble() < share).ToArray();
            for (int k = 0; k < p.Depth.Length; k++)
            {
                if (p.Depth[k] <= 0f || !rough[k % FewWide / 32 + k / FewWide / 32 * (FewWide / 32 + 1)])
                    continue;
                double round = any.NextDouble() * 2.0 * Math.PI, off = 0.3 * any.NextDouble();
                p.Depth[k] *= (float)(1.0 + 0.2 * any.NextDouble());
                p.Normal[k] = (uint)((0.5 + off * Math.Cos(round)) * 1023.0) | (uint)((0.5 + off * Math.Sin(round)) * 1023.0) << 10 | 1023u << 20;
            }
        }

        private static double Tone(double v)
        {
            v = Math.Max(v, 0.0);
            v = v * (2.51 * v + 0.03) / (v * (2.43 * v + 0.59) + 0.14);
            v = Math.Min(v, 1.0);
            return 255.0 * (v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1.0 / 2.4) - 0.055);
        }

        private static void FewPixels(Device device, bool hardware, string vanilla, string folder)
        {
            _say("== bounce and sky light for every pixel, for half and for a quarter (" + FewWide + " x " + FewHigh + ")");
            Directory.CreateDirectory(folder);
            byte[] code = ShaderOverride.LightingAsPatched(vanilla, Path.Combine(folder, "staging"));
            byte[] fetching, asking;
            using (ShaderBin.Built built = ShaderBin.Compile(LightFew.LightingText(vanilla, 0), "__pixel_shader", "ps_5_0"))
                fetching = built.Bytecode.Data;
            using (ShaderBin.Built built = ShaderBin.Compile(LightFew.LightingText(vanilla, 1), "__pixel_shader", "ps_5_0"))
                asking = built.Bytecode.Data;
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WS_LIGHT_DUMP")))
                foreach (int which in new[] { 0, 1 })
                    File.WriteAllText(Path.Combine(folder, "lighting-" + (which == 0 ? "few" : "lean") + ".hlsl"), LightFew.LightingText(vanilla, which));
            using (var reader = new SharpDX.D3DCompiler.ShaderReflection(fetching))
                _say("   the lighting shader that fetches: " + reader.Description.InstructionCount + " instructions, " + reader.Description.TempRegisterCount + " registers");
            using (var reader = new SharpDX.D3DCompiler.ShaderReflection(asking))
                _say("   the one that asks first of all: " + reader.Description.InstructionCount + " instructions, " + reader.Description.TempRegisterCount + " registers");
            using (var reader = new SharpDX.D3DCompiler.ShaderReflection(code))
                _say("   the game's own, as patched: " + reader.Description.InstructionCount + " instructions, " + reader.Description.TempRegisterCount + " registers");
            string only = Environment.GetEnvironmentVariable("WS_LIGHT_VIEW");
            int times = int.Parse(Environment.GetEnvironmentVariable("WS_LIGHT_TIMES") ?? "30"), sway = int.Parse(Environment.GetEnvironmentVariable("WS_LIGHT_SWAY") ?? "0");
            GroundRelief = 0.8;
            Fine.Clear();
            int hadStep = WeatherState.PerfLightPixels;
            var pictured = new Pictured();
            try
            {
                BuildHard();
                // A railing along the slab before the hangar (posts of 6 cm each 1.25 m, three rails of 4 cm), a catwalk of bars 4 cm wide each 12 cm over the hangar floor, and a ladder.
                var rail = new Bars { On = Base };
                for (double x = 4; x <= 48; x += 2)
                    rail.Add(x, 4, 78, x + 0.1, 5.7, 78.1);
                foreach (double y in new[] { 4.6, 5.15, 5.65 })
                    rail.Add(4, y, 78.02, 48, y + 0.065, 78.085);
                Fine.Add(rail);
                var walk = new Bars { On = Base, Gives = new Vector3D(0.3, 0.3, 0.3) };
                for (double x = 34; x <= 48; x += 0.2)
                    walk.Add(x, 7.0, 30, x + 0.065, 7.08, 50);
                for (double z = 30; z <= 50; z += 0.8)
                    walk.Add(34, 6.95, z, 48, 7.05, z + 0.065);
                Fine.Add(walk);
                var ladder = new Bars { On = Base };
                for (double y = 4.4; y < 20; y += 0.5)
                    ladder.Add(2.4, y, 30, 2.47, y + 0.07, 31);
                ladder.Add(2.38, 4, 29.9, 2.48, 20, 30);
                ladder.Add(2.38, 4, 31, 2.48, 20, 31.1);
                Fine.Add(ladder);

                Vector3D eye = new Vector3D(0.0, 1.75, 0.0);
                var views = new List<View>
                {
                    new View { Name = "among the posts", At = Base.At(30, 4, 22) + eye, To = Base.At(8, 8, 8), Wide = 85 },
                    new View { Name = "through the doorway", At = Base.At(34, 4, 46) + eye, To = Base.At(72, 7, 40), Wide = 75 },
                    new View { Name = "over the grating", At = Base.At(41, 7, 54) + eye, To = Base.At(40, 6, 34), Wide = 80 },
                    new View { Name = "at the railing", At = Base.At(24, 4, 70) + eye, To = Base.At(34, 4.5, 82), Wide = 85 },
                    new View { Name = "the room with a window", At = Base.At(90, 4, 30) + eye, To = Base.At(56, 8, 48), Wide = 85 },
                    new View { Name = "before the hangar", At = Base.At(20, 4, 150) + eye, To = Base.At(40, 10, 60), Wide = 80 },
                    new View { Name = "hills by the ship", At = Ship.At(-24, 0, -16) + new Vector3D(0, 3.4, 0), To = Ship.At(16, 2, 22), Wide = 75 },
                    new View { Name = "the ship under way", At = Ship.At(-24, 0, -16) + new Vector3D(0, 3.4, 0), To = Ship.At(16, 2, 22), Wide = 75 },
                };
                // (And where little or nothing can be saved, or grass is at its hardest. Only when asked for by name.)
                Vector3D On(Vector3D at, double up) => new Vector3D(at.X, Hill(at.X, at.Z) + up, at.Z);
                Vector3D field = Base.At(20, 4, 150) + eye, meadow = Ship.At(-24, 0, -16), wall = Base.At(-10, 0, 74), under = Ship.At(-5, 0, 2);
                if (only != null)
                    views.AddRange(new[]
                    {
                        new View { Name = "mostly sky", At = field, To = field + new Vector3D(0.1, 0.62, -1.0), Wide = 80 },
                        new View { Name = "nothing but sky", At = field, To = field + new Vector3D(0.1, 3.0, 1.0), Wide = 80 },
                        new View { Name = "high over the land", At = field + new Vector3D(0, 600, 0), To = field + new Vector3D(0, 100, -900), Wide = 80 },
                        new View { Name = "low in the grass", At = On(meadow, 0.3), To = On(meadow, 0.3) + (Ship.At(16, 2, 22) - meadow) * new Vector3D(1, 0, 1), Wide = 75 },
                        new View { Name = "down at the grass", At = On(meadow, 1.7), To = On(meadow, 0.0) + new Vector3D(1.2, 0, 0.8), Wide = 75 },
                        new View { Name = "along the wall", At = On(wall, 1.7), To = On(Base.At(-4, 0, 20), 0.3), Wide = 75 },
                        new View { Name = "below the ship", At = On(under, 0.9), To = On(Ship.At(16, 0, 12), 0.2), Wide = 75 },
                    });
                foreach (int weather in (Environment.GetEnvironmentVariable("WS_LIGHT_SKY") ?? "1,0").Split(',').Select(int.Parse))
                {
                    Light(weather);
                    SendSky(device);
                    foreach (View view in views)
                    {
                        view.Weather = weather;
                        // (Under way: its lattices go along with it, and what they say is multiplied into what the rest says.)
                        Ship.Velocity = view.Name.Contains("under way") ? new Vector3(0f, 0f, 12f) : Vector3.Zero;
                        if (only == null || view.Name.Contains(only))
                            FewOne(device, code, fetching, asking, view, pictured, folder, times, sway);
                    }
                }
            }
            finally
            {
                WeatherState.PerfLightPixels = hadStep;
                GroundRelief = 0.0;
                Fine.Clear();
                _ground = null;
                LightLattice.Release();
            }
        }

        // The finer rows of the LIGHTING page in those constants, as they stand or as set (WS_LIGHT_BOUNCE, WS_LIGHT_SHADE).
        private static void Dials(Vector4[] v)
        {
            float[] bounce = Set("WS_LIGHT_BOUNCE"), shade = Set("WS_LIGHT_SHADE");
            v[10] = new Vector4(0f, 1f, 1f, bounce.Length > 0 ? bounce[0] - 1f : 0f);
            v[13].W = shade.Length > 0 ? shade[0] - 1f : 0f;
            v[14].W = shade.Length > 1 ? shade[1] - 1f : 0f;
        }

        // Constants and a table of sunlight as Sky.BindWorldSun hands them over, made up: a planet of sixty kilometres under the camera, its sky worked out for each place.
        private static Buffer World(Device device, out ShaderResourceView table)
        {
            const int across = 64, up = 32;
            var v = new Vector4[13 + 4];
            v[0] = new Vector4(1234.5f, -60010.25f, 321.75f, 59000f);
            v[1] = new Vector4((Vector3)Sun, 8000f);
            v[2] = new Vector4(across, up, 12f, 7.5f);
            v[3] = new Vector4(0f, 12f, 1f, -60000f);
            v[4] = new Vector4(3f, 2.9f, 2.7f, 1f);
            v[5] = new Vector4(1f, 1f, 1f, 1f);
            v[9] = new Vector4(60000f, 1000f, 0f, 0f);
            v[11] = new Vector4(40f, 90f, -30f, 0.4f);
            v[13] = new Vector4(0.7f, 0.8f, 1f, 0f);
            Dials(v);
            using (var texture = new Texture2D(device, new Texture2DDescription { Width = across, Height = up, ArraySize = 4, MipLevels = 1, Format = Format.R32G32B32A32_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource }))
            {
                for (int s = 0; s < 4; s++)
                {
                    var cells = new Vector4[across * up];
                    for (int k = 0; k < cells.Length; k++)
                        cells[k] = new Vector4(0.2f + 0.7f * (k % across) / across, 0.3f + 0.5f * (k / across) / up, 0.5f + 0.1f * s, 1f);
                    device.ImmediateContext.UpdateSubresource(cells, texture, s, across * 16);
                }

                table = new ShaderResourceView(device, texture);
            }

            return Buffer.Create(device, v, new BufferDescription(17 * 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
        }

        private static void FewOne(Device device, byte[] code, byte[] fetching, byte[] asking, View view, Pictured p, string folder, int times, int sway)
        {
            const double near = 0.05;
            int wide = FewWide, high = FewHigh;
            double tanX = Math.Tan(view.Wide * Math.PI / 360.0), tanY = tanX * high / wide;
            DeviceContext c = device.ImmediateContext;
            var owned = new List<IDisposable>();
            T Own<T>(T one) where T : IDisposable
            {
                owned.Add(one);
                return one;
            }

            try
            {
                Texture2D Room(int w, int h, Format format) => Own(new Texture2D(device, new Texture2DDescription { Width = w, Height = h, ArraySize = 1, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource }));
                ShaderResourceView Still<T>(T[] from, int w, int h, Format format, int each) where T : struct
                {
                    Texture2D texture = Room(w, h, format);
                    c.UpdateSubresource(from, texture, 0, w * each);
                    return Own(new ShaderResourceView(device, texture));
                }

                Texture2D depth = Room(wide, high, Format.R32_Float), colour = Room(wide, high, Format.R8G8B8A8_UNorm_SRgb), normal = Room(wide, high, Format.R10G10B10A2_UNorm), more = Room(wide, high, Format.R8G8B8A8_UNorm), sunlit = Room(wide, high, Format.R8_UNorm);
                var pictures = new Dictionary<int, ShaderResourceView>
                {
                    [0] = Own(new ShaderResourceView(device, depth)), [1] = Own(new ShaderResourceView(device, colour)), [2] = Own(new ShaderResourceView(device, normal)), [3] = Own(new ShaderResourceView(device, more)),
                    [4] = Still(new ushort[wide * high], wide, high, Format.R8G8_UInt, 2), [12] = Still(new byte[] { Open }, 1, 1, Format.R8_UNorm, 1), [19] = Own(new ShaderResourceView(device, sunlit)),
                    [15] = Still(Lut(), 64, 64, Format.R32G32_Float, 8), [ShaderOverride.SkyLightSlot] = Still(SkyCells(), 8, 7, Format.R32G32B32A32_Float, 16), [ShaderOverride.SkySeenSlot] = _skyView,
                };
                VertexShader whole;
                using (ShaderBin.Built built = ShaderBin.Compile("struct V { float4 p : SV_Position; float2 uv : TEXCOORD0; }; V main(uint i : SV_VertexID) { V v; v.uv = float2((i << 1) & 2, i & 2); v.p = float4(v.uv * float2(2, -2) + float2(-1, 1), 0, 1); return v; }", "main", "vs_5_0"))
                    whole = Own(new VertexShader(device, built.Bytecode));
                PixelShader pixel = Own(new PixelShader(device, code)), fetches = Own(new PixelShader(device, fetching)), lean = Own(new PixelShader(device, asking));
                string wasCode = Environment.GetEnvironmentVariable("WS_LIGHT_WAS_CODE");
                PixelShader was = string.IsNullOrEmpty(wasCode) ? null : Own(new PixelShader(device, File.ReadAllBytes(wasCode)));
                SamplerState smooth = Own(new SamplerState(device, new SamplerStateDescription { Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp, MaximumLod = float.MaxValue }));
                Texture2D target = Own(new Texture2D(device, new Texture2DDescription { Width = wide, Height = high, ArraySize = 1, MipLevels = 1, Format = Format.R11G11B10_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource }));
                RenderTargetView into = Own(new RenderTargetView(device, target));

                Buffer frame = null;
                void Look(double turned)
                {
                    MatrixD look = MatrixD.CreateWorld(view.At, Vector3D.Transform(Vector3D.Normalize(view.To - view.At), MatrixD.CreateRotationY(turned)), new Vector3D(0, 1, 0));
                    Picture(view, look, tanX, tanY, near, p);
                    if (Environment.GetEnvironmentVariable("WS_LIGHT_GRASS") == "1")
                        Blades(p);
                    c.UpdateSubresource(p.Depth, depth, 0, wide * 4);
                    c.UpdateSubresource(p.Colour, colour, 0, wide * 4);
                    c.UpdateSubresource(p.Normal, normal, 0, wide * 4);
                    c.UpdateSubresource(p.More, more, 0, wide * 4);
                    c.UpdateSubresource(p.Sunlit, sunlit, 0, wide);
                    frame?.Dispose();
                    frame = Buffer.Create(device, Frame(look, tanX, tanY, near, wide, high), new BufferDescription(2048, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
                }

                bool noLattice = false, noDraw = false, noWork = false, asGame = false;
                Buffer world = null, dials = null;
                if (Set("WS_LIGHT_SHADE").Length > 0)
                {
                    // (With no planet's sky by place: these two alone, as Sky.BindDials hands them over.)
                    var alone = new Vector4[17];
                    Dials(alone);
                    alone[10] = Vector4.Zero;
                    dials = Own(Buffer.Create(device, alone, new BufferDescription(17 * 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));
                }

                void Light(DeviceContext to, int step, PixelShader with, bool given = false)
                {
                    to.Rasterizer.SetViewport(0, 0, wide, high);
                    to.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                    to.VertexShader.Set(whole);
                    to.PixelShader.Set(step > 0 && !given ? fetches : with);
                    to.PixelShader.SetConstantBuffer(0, frame);
                    for (int s = 0; s < 4; s++)
                        to.PixelShader.SetSampler(s, smooth);
                    foreach (KeyValuePair<int, ShaderResourceView> one in pictures)
                        to.PixelShader.SetShaderResource(one.Key, one.Value);
                    LightLattice.Bind(to.PixelShader, noLattice);
                    LightLattice.BindLean(to.PixelShader, noLattice);
                    to.PixelShader.SetConstantBuffer(13, world ?? dials);
                    to.PixelShader.SetSampler(13, smooth);
                    if (!noWork)
                    {
                        LightFew.Always = true;
                        LightFew.Work(device, to, pictures[0], pictures[2], frame, wide, high);
                        LightFew.Always = false;
                    }

                    if (asGame)
                    {
                        LightFew.Hear(c);
                        to.PixelShader.Set(LightFew.Work(device, to, pictures[0], pictures[2], frame, wide, high) ? fetches : lean);
                    }

                    to.OutputMerger.SetRenderTargets(into);
                    if (!noDraw)
                        to.Draw(3, 0);
                }

                double Shade(int step, PixelShader with, int count)
                {
                    WeatherState.PerfLightPixels = step;
                    LightLattice.Told told = Tell(view.At);
                    LightLattice.Run(device, told);
                    return Timed(device, count, () => Light(c, step, with), () => c.ClearState());
                }

                LightLattice.Release();
                _ground = null;
                Settle(device, view.At, SnowAsked != null ? 300 : 4000);
                Look(0.0);
                int lit = p.Depth.Count(d => d > 0f);
                string title = SkyNames[view.Weather] + ", " + view.Name;
                if (SnowAsked != null)
                {
                    SnowSteps(device, p, title, lean, fetches, (step, with, numbers, planet) =>
                    {
                        ShaderResourceView table = null;
                        world = planet ? World(device, out table) : null;
                        if (planet)
                            pictures[120] = table;
                        WeatherState.PerfLightPixels = step;
                        // (The first of each kind: the others are held against it, on the same lattices.)
                        if (with == lean || with == fetches)
                            LightLattice.Run(device, Tell(view.At));
                        void Drawn()
                        {
                            c.PixelShader.SetConstantBuffer(ShelterFeed.ConstantSlot, numbers);
                            Light(c, step, with, true);
                        }

                        double ms = times > 2 ? Timed(device, times, Drawn, () => c.ClearState()) : 0.0;
                        Drawn();
                        c.ClearState();
                        if (planet)
                        {
                            pictures.Remove(120);
                            table.Resource.Dispose();
                            table.Dispose();
                            world.Dispose();
                            world = null;
                        }

                        return (Read(device, target, wide, high), ms);
                    }, folder, "snow-" + (SkyNames[view.Weather] + "-" + view.Name).Replace(" ", "-"));
                    frame?.Dispose();
                    return;
                }

                string dump = Environment.GetEnvironmentVariable("WS_LIGHT_DUMP");
                if (!string.IsNullOrEmpty(dump))
                {
                    WeatherState.PerfLightPixels = 0;
                    LightLattice.Run(device, Tell(view.At));
                    Light(c, 0, pixel);
                    Dump(device, Path.Combine(dump, (SkyNames[view.Weather] + "-" + view.Name + (Environment.GetEnvironmentVariable("WS_LIGHT_GRASS") == "1" ? "-grass" : "")).Replace(" ", "-")));
                    c.ClearState();
                    _say("   " + title + ": written down");
                    frame?.Dispose();
                    return;
                }

                if (was != null)
                {
                    Shade(0, was, 3);
                    double then = Shade(0, was, times);
                    Vector3[] before = Read(device, target, wide, high);
                    Shade(0, pixel, 3);
                    double now = Shade(0, pixel, times);
                    Vector3[] after = Read(device, target, wide, high);
                    int differ = Enumerable.Range(0, before.Length).Count(k => before[k] != after[k]);
                    double again = Shade(0, was, times), now2 = Shade(0, pixel, times);
                    _say("   " + title + ": every pixel, against the shader as it was: " + (differ == 0 ? "the same to the last bit" : differ + " PIXELS DIFFER") + "; as it was " + F(then, "0.000") + " and " + F(again, "0.000") + " ms, now " + F(now, "0.000") + " and " + F(now2, "0.000"));
                    _failed |= differ != 0;
                }

                // The first step's own shader against the game's as patched, on the same lattices: not a bit may differ. And once more as over a planet, where the sky is worked out for each
                // place on terrain and plants, and a surface there asks from where the sum over the planet's middle puts it.
                void Alike(string how)
                {
                    WeatherState.PerfLightPixels = 0;
                    LightLattice.Run(device, Tell(view.At));
                    Vector3[] Of(PixelShader with)
                    {
                        Light(c, 0, with);
                        c.ClearState();
                        return Read(device, target, wide, high);
                    }

                    // (On the same lattices: between two frames their light may still move by a hair.)
                    Vector3[] own = Of(pixel), ours = Of(lean), again = Of(pixel);
                    int moved = Enumerable.Range(0, own.Length).Count(k => own[k] != again[k]);
                    if (moved != 0)
                        _say("   " + title + how + ": the game's own shader twice over differs in " + moved + " pixels");
                    int differ = 0;
                    float most = 0f;
                    for (int k = 0; k < own.Length; k++)
                        if (own[k] != ours[k])
                        {
                            differ++;
                            most = Math.Max(most, Vector3.Abs(own[k] - ours[k]).Max() / Math.Max(own[k].Max(), 1e-6f));
                        }

                    _failed |= differ != 0;
                    // (And what it costs so: the longest way through either shader is not the same with the sky by the camera and by place.)
                    double Took(PixelShader with) => Enumerable.Range(0, 2).Min(k => Timed(device, times, () => Light(c, 0, with), () => c.ClearState()));
                    if (world != null)
                        how += " (" + F(Took(pixel), "0.000") + " ms, asked first " + F(Took(lean), "0.000") + ")";
                    _say("   " + title + how + ": asked first of all, against the game's own shader: " + (differ == 0 ? "the same to the last bit" : differ + " PIXELS DIFFER, by up to " + F(100.0 * most, "0.00") + "%"));
                }

                Alike("");
                noLattice = true;
                Alike(", with no lattices to read");
                noLattice = false;
                {
                    ShaderResourceView level = pictures[2];
                    var kinds = new uint[wide * high];
                    for (int k = 0; k < kinds.Length; k++)
                        kinds[k] = p.Normal[k] & 0x3fffffff | (uint)((k % wide / 48 + k / wide / 48) % 4) << 30;
                    pictures[2] = Still(kinds, wide, high, Format.R10G10B10A2_UNorm, 4);
                    world = World(device, out ShaderResourceView table);
                    pictures[120] = table;
                    Alike(", as over a planet");
                    pictures.Remove(120);
                    pictures[2] = level;
                    world.Dispose();
                    world = null;
                    table.Resource.Dispose();
                    table.Dispose();
                }

                // (Others may be at work on the card: the steps take turns, and of each the quickest of the middles is taken.)
                int steps0 = PerfPage.LightPixels.Last;
                double[] best = Enumerable.Repeat(1e9, steps0 + 1).ToArray(), asks = (double[])best.Clone(), firsts = (double[])best.Clone(), looks = (double[])best.Clone();
                double none = 1e9, noneLean = 1e9, game = 1e9;
                for (int round = 0; round < 8 && times > 2; round++)
                {
                    for (int step = 0; step <= steps0; step++)
                        best[step] = Math.Min(best[step], Shade(step, lean, times));
                    game = Math.Min(game, Shade(0, pixel, times));
                    noDraw = true;
                    for (int step = 1; step <= steps0; step++)
                    {
                        asks[step] = Math.Min(asks[step], Shade(step, pixel, times));
                        LightFew.PartsDone = 1;
                        firsts[step] = Math.Min(firsts[step], Shade(step, pixel, times));
                        LightFew.PartsDone = 2;
                        looks[step] = Math.Min(looks[step], Shade(step, pixel, times));
                        LightFew.PartsDone = 4;
                    }

                    noDraw = false;
                    noLattice = true;
                    none = Math.Min(none, Shade(0, pixel, times));
                    noneLean = Math.Min(noneLean, Shade(0, lean, times));
                    noLattice = false;
                }

                Vector3[] full = null;
                double fullMs = 0.0, shown = 1.0;
                var shownFull = new float[3 * wide * high];
                for (int step = 0; step <= PerfPage.LightPixels.Last; step++)
                {
                    Shade(step, pixel, 1);
                    double ms = best[step];
                    int asked = LightFew.AskedAfterAll(c);
                    Vector3[] got = Read(device, target, wide, high);
                    if (step == 0)
                    {
                        full = got;
                        fullMs = ms;
                        double log = 0.0;
                        int many = 0;
                        for (int k = 0; k < full.Length; k += 7)
                            if (p.Depth[k] > 0f)
                            {
                                log += Math.Log(Math.Max(Lum((Vector3D)full[k]), 1e-4));
                                many++;
                            }

                        shown = 0.18 / Math.Exp(log / Math.Max(many, 1));
                        _say("   " + title + ": every pixel " + F(ms, "0.000") + " ms, by the game's own shader " + F(game, "0.000") + ", " + F(game - ms, "0.000") + " less (" + F(100.0 * lit / (wide * high), "0") + "% of the picture is surfaces); with no lattices to read " + F(noneLean, "0.000") + ", by the game's own " + F(none, "0.000") + "; " + F(LightLattice.OpenBytes / 1048576.0, "0.0") + " MB for the open parts");
                    }

                    var bytes = new byte[3 * wide * high];
                    var off = new byte[3 * wide * high];
                    long over1 = 0, over4 = 0, over16 = 0;
                    double worst = 0.0;
                    
                    for (int k = 0; k < got.Length; k++)
                    {
                        double most = 0.0;
                        for (int j = 0; j < 3; j++)
                        {
                            double v = Tone(got[k].GetDim(j) * shown);
                            bytes[3 * k + j] = (byte)(v + 0.5);
                            if (step == 0)
                                shownFull[3 * k + j] = (float)v;
                            most = Math.Max(most, Math.Abs(v - shownFull[3 * k + j]));
                        }

                        over1 += most > 1.0 ? 1 : 0;
                        over4 += most > 4.0 ? 1 : 0;
                        over16 += most > 16.0 ? 1 : 0;
                        worst = Math.Max(worst, most);
                        off[3 * k] = off[3 * k + 1] = off[3 * k + 2] = (byte)Math.Min(most * 12.0, 255.0);
                    }

                    string name = "few-" + SkyNames[view.Weather] + "-" + view.Name.Replace(" ", "-") + "-" + step;
                    void Save(string file, byte[] of)
                    {
                        using (FileStream to = File.Create(Path.Combine(folder, file + ".ppm")))
                        {
                            byte[] head = System.Text.Encoding.ASCII.GetBytes("P6\n" + wide + " " + high + "\n255\n");
                            to.Write(head, 0, head.Length);
                            to.Write(of, 0, of.Length);
                        }
                    }

                    Save(name, bytes);
                    if (step == 0)
                        continue;
                    int few = (int)PerfPage.LightPixels.Values[step];
                    Save(name + "-off", off);
                    _say("      one in " + few + ": " + F(ms, "0.000") + " ms, " + F(fullMs - ms, "0.000") + " less (asking first " + F(firsts[step], "0.000") + ", looking " + F(looks[step] - firsts[step], "0.000") + ", asking after all " + F(asks[step] - looks[step], "0.000") + ", lighting " + F(ms - asks[step], "0.000") + "); " + F(100.0 * asked / lit, "0.0") + "% of the surfaces were asked after all" + (LightFew.Dearer((double)asked / (wide * high), (double)lit / (wide * high)) ? " (TOO MANY: in the game every pixel asks for itself)" : "") + "; off by more than 1 step "
                        + F(100.0 * over1 / lit, "0.00") + "%, more than 4 " + F(100.0 * over4 / lit, "0.000") + "%, more than 16 " + F(100.0 * over16 / lit, "0.0000") + "% (" + over16 + " pixels), at the most " + F(worst, "0.0"));
                }

                // As the game has it, which goes by how many had to ask: where they are too many, every pixel asks for itself after a few frames, and the picture is the full one to the last bit;
                // and once they are few again (here: nothing in sight at all) it goes back.
                {
                    LightFew.Release();
                    WeatherState.PerfLightPixels = PerfPage.LightPixels.Last;
                    LightLattice.Run(device, Tell(view.At));
                    Query drawn = Own(new Query(device, new QueryDescription { Type = QueryType.Event }));
                    int Until(bool crowded, int most)
                    {
                        for (int n = 1; n <= most; n++)
                        {
                            Light(c, 0, lean);
                            LightFew.Work(device, c, pictures[0], pictures[2], frame, wide, high);
                            c.ClearState();
                            // (Until it is done: the processor standing in for the card would be seconds behind.)
                            c.End(drawn);
                            c.Flush();
                            while (!c.GetData(drawn, out int _))
                                Thread.Sleep(1);
                            LightFew.Hear(c);
                            if (LightFew.Crowded == crowded)
                                return n;
                        }

                        return -1;
                    }

                    noWork = true;
                    int gone = Until(true, 12);
                    int many = LightFew.AskedAfterAll(c);
                    double size = (double)wide * high;
                    bool tooMany = LightFew.Dearer(many / size, lit / size);
                    // (How much is surfaces it knows by one pixel in 256 only: close to the limit either may come out.)
                    _failed |= tooMany != gone > 0 && LightFew.Dearer(many / size * 1.03, lit / size * 0.97) == LightFew.Dearer(many / size * 0.97, lit / size * 1.03);
                    string said = "      in the game: " + F(100.0 * many / (wide * high), "0.0") + "% of the picture would have to ask after all, " + (tooMany ? "too many for what is in sight; " : "few enough; ")
                        + (gone > 0 ? "every pixel asks for itself from frame " + (gone + 1) + " on" : "it stays so");
                    if (gone > 0)
                    {
                        Light(c, 0, lean);
                        bool fetched = LightFew.Work(device, c, pictures[0], pictures[2], frame, wide, high);
                        c.ClearState();
                        if (times > 2)
                        {
                            // (Two whole rounds of looking again in each span.)
                            double Lot(bool game)
                            {
                                asGame = game;
                                double took = Timed(device, 3, () =>
                                {
                                    for (int n = 0; n < 240; n++)
                                        Light(c, 0, lean);
                                }, () => c.ClearState());
                                asGame = false;
                                return took / 240.0;
                            }

                            double plain = 1e9, looking = 1e9;
                            for (int round = 0; round < 4; round++)
                            {
                                plain = Math.Min(plain, Lot(false));
                                looking = Math.Min(looking, Lot(true));
                            }

                            _say("      240 frames so, looked at again twice: " + F(looking, "0.0000") + " ms a frame, every pixel for itself with no looking " + F(plain, "0.0000"));
                        }
                        c.UpdateSubresource(Enumerable.Repeat(0.01f, wide * high).ToArray(), depth, 0, wide * 4);
                        c.UpdateSubresource(Enumerable.Repeat(512u | 512u << 10 | 1023u << 20, wide * high).ToArray(), normal, 0, wide * 4);
                        int back = Until(false, 200);
                        c.UpdateSubresource(p.Depth, depth, 0, wide * 4);
                        c.UpdateSubresource(p.Normal, normal, 0, wide * 4);
                        _failed |= fetched || back < 0 || back > 130;
                        said += "; before a flat wall it goes back after " + back + " frames";
                    }

                    noWork = false;
                    _say(said);
                    LightFew.Release();
                }

                // As the game does it: into a list, which is played afterwards. (The answers are asked for in a list of their own inside it.)
                for (int step = 1; step <= PerfPage.LightPixels.Last; step++)
                {
                    Shade(step, pixel, 1);
                    Vector3[] straight = Read(device, target, wide, high);
                    c.ClearRenderTargetView(into, new SharpDX.Mathematics.Interop.RawColor4(0f, 0f, 0f, 0f));
                    using (var list = new DeviceContext(device))
                    {
                        Light(list, step, pixel);
                        using (CommandList commands = list.FinishCommandList(false))
                            c.ExecuteCommandList(commands, false);
                    }

                    Vector3[] listed = Read(device, target, wide, high);
                    int other = Enumerable.Range(0, listed.Length).Count(k => listed[k] != straight[k]);
                    // (Where more would have to ask than there is room for, which of them get it is any order the card works in; the game does not stay there.)
                    if (other == 0 || LightFew.AskedAfterAll(c) > wide * high / LightFew.OneIn)
                        continue;
                    _failed = true;
                    _say("      one in " + (int)PerfPage.LightPixels.Values[step] + " OUT OF A LIST: " + other + " PIXELS ARE NOT WHAT THEY ARE DRAWN STRAIGHT");
                }

                // Held up to a camera that turns a third of a pixel a frame: what is off at a pixel must not jump about from frame to frame.
                if (sway > 0)
                {
                    int steps = PerfPage.LightPixels.Last;
                    var had = new float[steps + 1][];
                    var sum = new double[steps + 1];
                    var jumps = new long[steps + 1];
                    var each = new double[steps + 1];
                    var hadNow = new float[steps + 1][];
                    float[] hadShown = null;
                    double own = 0.0, walk = double.Parse(Environment.GetEnvironmentVariable("WS_LIGHT_WALK") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
                    long ownLeaps = 0;
                    var leaps = new long[steps + 1];
                    Vector3D stood = view.At, looked = view.To, ahead = Vector3D.Normalize((looked - stood) * new Vector3D(1, 0, 1));
                    for (int n = 0; n < sway; n++)
                    {
                        Wind = n / 60.0;
                        view.At = stood + ahead * (walk * n);
                        view.To = looked + ahead * (walk * n);
                        Look(Environment.GetEnvironmentVariable("WS_LIGHT_WIND") == "1" ? 0.0 : n * 0.33 * 2.0 * tanX / wide);
                        float[] now0 = null;
                        for (int step = 0; step <= steps; step++)
                        {
                            Shade(step, pixel, 1);
                            Vector3[] got = Read(device, target, wide, high);
                            var now = new float[wide * high];
                            for (int k = 0; k < now.Length; k++)
                                now[k] = (float)Tone(Lum((Vector3D)got[k]) * shown);
                            if (step == 0)
                            {
                                now0 = now;
                                for (int k = 0; k < now.Length && hadShown != null; k++)
                                {
                                    own += (now[k] - hadShown[k]) * (now[k] - hadShown[k]);
                                    ownLeaps += Math.Abs(now[k] - hadShown[k]) > 16f ? 1 : 0;
                                }

                                hadShown = now;
                                continue;
                            }

                            var gap = new float[wide * high];
                            for (int k = 0; k < now.Length; k++)
                                gap[k] = now[k] - now0[k];
                            for (int k = 0; k < now.Length && had[step] != null; k++)
                            {
                                double d = gap[k] - had[step][k];
                                sum[step] += d * d;
                                each[step] += (now[k] - hadNow[step][k]) * (now[k] - hadNow[step][k]);
                                jumps[step] += Math.Abs(d) > 4.0 ? 1 : 0;
                                leaps[step] += Math.Abs(now[k] - hadNow[step][k]) > 16f ? 1 : 0;
                            }

                            had[step] = gap;
                            hadNow[step] = now;
                        }
                    }

                    view.At = stood;
                    view.To = looked;
                    double count = (double)lit * Math.Max(sway - 1, 1);
                    for (int step = 1; step <= steps; step++)
                        _say("      one in " + (int)PerfPage.LightPixels.Values[step] + ", " + (Environment.GetEnvironmentVariable("WS_LIGHT_WIND") == "1" ? "the grass moving in the wind" : walk > 0.0 ? "walking " + F(walk, "0.00") + " m a frame" : "the camera turning a third of a pixel a frame") + ": what is off changes by " + F(Math.Sqrt(sum[step] / count), "0.000") + " steps from frame to frame (this picture itself by " + F(Math.Sqrt(each[step] / count), "0.000") + ", the full one by " + F(Math.Sqrt(own / count), "0.000") + "), by more than 4 at " + F(100.0 * jumps[step] / count, "0.0000") + "% of the pixels; pixels that change by more than 16 from one frame to the next: " + F(100.0 * leaps[step] / count, "0.000") + "%, in the full one " + F(100.0 * ownLeaps / count, "0.000") + "%");
                }

                // The step moved up and down in flight, with the bounce light brought up to date every eighth frame: each picture must be what it would be had that step always been
                // set. (Drawn again with everything of LightFew's own made anew: what a frame before had left behind would show as a difference.)
                int flips = int.Parse(Environment.GetEnvironmentVariable("WS_LIGHT_FLIPS") ?? "0");
                if (flips > 0)
                {
                    int hadBounce = WeatherState.PerfBounce, left = 0;
                    Vector3D at = view.At, to = view.To, along = Vector3D.Normalize(to - at);
                    along.Y = 0.0;
                    var steps = new[] { 1, 2, 1, 0, 2, 2, 0, 1, 1 };
                    string worst16 = "";
                    try
                    {
                        for (int n = 0; n < flips; n++)
                        {
                            WeatherState.PerfBounce = PerfPage.Bounce.Last;
                            view.At = at + along * (0.4 * n);
                            view.To = to + along * (0.4 * n);
                            Look(n * 0.02);
                            int step = steps[n % steps.Length];
                            Shade(step, pixel, 1);
                            Vector3[] got = Read(device, target, wide, high);
                            LightFew.Release();
                            Light(c, step, pixel);
                            c.ClearState();
                            Vector3[] anew = Read(device, target, wide, high);
                            Shade(0, pixel, 1);
                            Vector3[] every = Read(device, target, wide, high);
                            int other = 0, far16 = 0;
                            for (int k = 0; k < got.Length; k++)
                            {
                                other += got[k] != anew[k] ? 1 : 0;
                                far16 += Math.Abs(Tone(Lum((Vector3D)got[k]) * shown) - Tone(Lum((Vector3D)every[k]) * shown)) > 16.0 ? 1 : 0;
                            }

                            left += other > 0 ? 1 : 0;
                            worst16 += " " + far16;
                        }
                    }
                    finally
                    {
                        WeatherState.PerfBounce = hadBounce;
                        view.At = at;
                        view.To = to;
                    }

                    _failed |= left > 0;
                    _say("      the step moved up and down in flight, bounce light every eighth frame: " + (left == 0 ? "nothing left over from a frame before in any of " + flips + " frames" : left + " OF " + flips + " FRAMES SHOW SOMETHING OF A FRAME BEFORE") + "; pixels off by more than 16 against every pixel asking, frame by frame:" + worst16);

                    // And the memory: given back once every pixel has asked for itself for so many frames.
                    Shade(PerfPage.LightPixels.Last, pixel, 1);
                    bool held = LightFew.Holds;
                    Shade(0, pixel, 1);
                    for (int n = 0; n < 700; n++)
                        LightFew.BeforeLighting(null);
                    bool still = LightFew.Holds;
                    _failed |= !held || still;
                    _say("      its pictures: " + (held && !still ? "given back 600 frames after the first step is set again" : "HELD " + held + ", STILL HELD " + still));
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    while (!(LightFew.LightingReady(device, 0) & LightFew.LightingReady(device, 1)) && watch.ElapsedMilliseconds < 60000)
                        Thread.Sleep(1);
                    _say("      its shader, kept from before, is ready " + watch.ElapsedMilliseconds + " ms after it is first asked for");
                }

                frame?.Dispose();
            }
            finally
            {
                c.ClearState();
                for (int k = owned.Count - 1; k >= 0; k--)
                    owned[k].Dispose();
            }
        }
    }
}
