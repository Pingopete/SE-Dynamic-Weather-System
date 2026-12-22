using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using SharpDX.Direct3D11;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // The checker's own check that the reading of the light from all round gives what it gave in the installed build c493ca6 (tools\light-check.ps1 -What cubes).
    // It shares nothing with "same" but the made-up place: the reading as it was is taken from the build's own file (WS_LIGHT_OLD: Shaders\LightRead.hlsli as
    // git keeps it for c493ca6; without it tools\light-read-was.hlsli) and asked beside the reading of now, and every answer is held against the other bit for bit.
    //
    // "same" asks what a camera sees. This asks everything, whoever sees it:
    //   - every cube of every lattice in use, and one beyond on each side, at places on and beside its faces, the faces of the parts in it and its points, with ways
    //     to face and mirror of every kind (none at all, longer than one), of one lattice alone (LLField), with the part the place lies in as solid as the grid's
    //     own blocks make it and as its neighbours do;
    //   - every face of every part of every thing and of the land that has something less solid before it, as a surface there would ask (LLAsk), and places in the air.
    // And in states "same" has not: hilly ground, walls and posts one part thick, a grating, a doorway; six things, one of small blocks, one lying askew, one flying;
    // the lattices first asked WHILE the camera has gone on since the grids were placed, and looked at again while it has (walking with the land's box), and read
    // once it has not, or has gone on another way.
    internal static partial class LightCheck
    {
        internal static double GroundRelief;             // metres of hills in the made-up ground (nought: level, as every other check has it)
        internal static Vector3D? GroundPit, GroundHeap; // with the hills: a hole dug in the ground and a heap put on it, as places in the world

        private sealed class CubeSum
        {
            public long Cubes, Places, CubesDiffer, PlacesDiffer, Asked, AskedDiffer, Spared;
            public double Most, MostAsked;
            public int States, StatesDiffer, DoubtLeft;
            public readonly List<string> Shown = new List<string>();
        }

        private static ComputeShader _cubeShader, _askShader;

        private static string CubeText()
        {
            string old = Environment.GetEnvironmentVariable("WS_LIGHT_OLD"), was = Environment.GetEnvironmentVariable("WS_LIGHT_WAS"), text, to;
            if (!string.IsNullOrEmpty(old) && File.Exists(old))
            {
                // (The build's own file: its pictures are those of now, and what it shares with the lattices' side, LightLattice.hlsli, is the text of now, which
                // differs from the build's only in numbers added at the end. Its own names begin with OL.)
                text = File.ReadAllText(old);
                text = Regex.Replace(text, @"^\s*#include[^\n]*\n", "", RegexOptions.Multiline);
                text = Regex.Replace(text, @"^(Texture3D<float3> LLLit|Texture3D<uint> LLClear|StructuredBuffer<float4> LLSky)[^\n]*\n", "", RegexOptions.Multiline);
                text = Regex.Replace(text, @"\bLL(OpenSky|OpenAt|Field|StepOut|Ask|Light)\b", "OL$1").Replace("LL_READ", "OL_READ");
                to = "OL";
                if (!text.Contains("bool OLField(uint f, float3 p, float3 n, float3 r, out float3 l, out float3 lr)") || !text.Contains("OLLight OLAsk(float3 p, float3 n, float3 r)"))
                    throw new InvalidOperationException("WS_LIGHT_OLD is not the reading of c493ca6: " + old);
            }
            else if (!string.IsNullOrEmpty(was) && File.Exists(was))
            {
                text = File.ReadAllText(was);
                to = "LW";
            }
            else
                throw new InvalidOperationException("the reading as it was is not found (WS_LIGHT_OLD or WS_LIGHT_WAS)");

            // (WS_LIGHT_LEAN = 1: this plugin's own quicker reading, LightLean.hlsli, in the place of the reading of now.)
            string our = Environment.GetEnvironmentVariable("WS_LIGHT_LEAN") == "1" ? "Lean" : "";
            return ShaderText.Whole("SamplerState LinearSampler : register(s2);\n#include \"" + (our != "" ? "LightRead.hlsli\"\n#include \"LightLean.hlsli" : "LightRead.hlsli") + "\"\n") + "\n" + text + "\n"
                + "cbuffer XAsk : register(b0) { uint4 xAsk; };\nRWStructuredBuffer<uint4> XSays : register(u0);\nStructuredBuffer<float4> XPlaces : register(t0);\n"
                + "uint XHash(uint x) { x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16; return x; }\n"
                + "float XUnit(inout uint s) { s = XHash(s + 0x9e3779b9u); return (s >> 8) * (1.0 / 16777216.0); }\n"
                + "float3 XWay(inout uint s) { float y = XUnit(s) * 2.0 - 1.0, a = XUnit(s) * 6.2831853, r = sqrt(max(1.0 - y * y, 0.0)); return float3(cos(a) * r, y, sin(a) * r); }\n"
                // (Where in a cube: on a point, a hair beside it, on and beside a face between two parts, or anywhere.)
                + "float XFrac(inout uint s, float across)\n{\n    float u = XUnit(s);\n    uint pick = (uint)(XUnit(s) * 12.0);\n"
                + "    float tiny = ((int)(XUnit(s) * 5.0) - 2) * (XUnit(s) < 0.5 ? 1e-5 : 2e-3), face = (floor(XUnit(s) * across) + 0.5) / across;\n"
                + "    if (pick == 0) return 0.0;\n    if (pick == 1) return tiny;\n    if (pick == 2) return 1.0 + tiny;\n    if (pick <= 5) return face + tiny;\n    return u;\n}\n"
                + "[numthreads(64, 1, 1)] void mainCubes(uint3 i : SV_DispatchThreadID)\n{\n"
                + "    uint f = xAsk.x, g = f / 2;\n    int3 n = (int3)(llMany[f].xyz + 0.5) + 1;\n    if (i.x >= (uint)(n.x * n.y * n.z)) return;\n"
                + "    int3 c = int3(i.x % n.x, (i.x / n.x) % n.y, i.x / (n.x * n.y)) - 1;\n"
                + "    uint seed = XHash(i.x * 747796405u + xAsk.y), differ = 0;\n    float most = 0.0, across = llFrom[f].w / llSize[g].x;\n"
                + "    [loop] for (uint s = 0; s < xAsk.z; s++)\n    {\n"
                + "        float3 fr = float3(XFrac(seed, across), XFrac(seed, across), XFrac(seed, across));\n"
                + "        float3 p = llFrom[f].xyz + (c + fr) * llFrom[f].w, nn = XWay(seed), rr = XWay(seed);\n"
                + "        uint kind = (uint)(XUnit(seed) * 16.0);\n"
                + "        if (kind == 0) nn = 0.0;\n        if (kind == 1) rr = 0.0;\n        if (kind == 2) nn *= -3.0;\n        if (kind == 3) rr = -nn;\n"
                + "        if (kind == 4) nn = float3(0.0, 1.0, 0.0);\n        if (kind == 5) nn = float3(-1.0, 0.0, 0.0);\n"
                + "        uint level = LLLevelAt(g, (p - llLow[g].xyz) / llSize[g].x);\n"
                + "        if (kind >= 8) level = LLLevelOf(g, p, LLAbout(g, p, 3.0 * llSize[g].x));\n        level = level < 2 ? level : 3;\n"
                + "        float3 a, ar, b, br;\n        bool ga = LLField" + our + "(f, p, nn, rr, level, a, ar), gb = " + to + "Field(f, p, nn, rr, b, br);\n"
                + "        if (ga != gb || any(asuint(a) != asuint(b)) || any(asuint(ar) != asuint(br)))\n        {\n            differ++;\n"
                + "            float3 d = max(abs(a - b), abs(ar - br)) / max(max(abs(b), abs(br)), 1e-12);\n            most = max(most, max(d.x, max(d.y, d.z)));\n        }\n    }\n"
                + "    uint flag = LLClear.Load(int4(LLRing(f, clamp(c, 0, n - 2)) + int3(0, 0, (int)(llPlace[f].z + 0.5)), 0));\n"
                + "    XSays[i.x] = uint4(differ, asuint(most), flag, 0);\n}\n"
                + "[numthreads(64, 1, 1)] void mainAsk(uint3 i : SV_DispatchThreadID)\n{\n"
                + "    uint n, w; XPlaces.GetDimensions(n, w); if (i.x * 3 >= n) return;\n"
                + "    float3 p = XPlaces[i.x * 3].xyz, f = XPlaces[i.x * 3 + 1].xyz, r = XPlaces[i.x * 3 + 2].xyz;\n"
                + "    LLLight a = LLAsk" + our + "(p, f, r);\n    " + to + "Light b = " + to + "Ask(p, f, r);\n"
                + "    bool same = !any(asuint(a.unobstructed) != asuint(b.unobstructed)) && !any(asuint(a.falls) != asuint(b.falls)) && !any(asuint(a.mirrored) != asuint(b.mirrored))\n"
                + "        && asuint(a.open) == asuint(b.open) && asuint(a.room) == asuint(b.room);\n"
                + "    float3 d = max(abs(a.falls - b.falls) / max(abs(b.falls), 1e-12), abs(a.mirrored - b.mirrored) / max(abs(b.mirrored), 1e-12));\n"
                + "    XSays[i.x] = uint4(same ? 0 : 1, asuint(max(d.x, max(d.y, d.z))), 0, 0);\n}\n"
                // (Each reading by itself, for what it costs.)
                + "[numthreads(64, 1, 1)] void mainNow(uint3 i : SV_DispatchThreadID)\n{\n"
                + "    uint n, w; XPlaces.GetDimensions(n, w); if (i.x * 3 >= n) return;\n"
                + "    LLLight a = LLAsk" + our + "(XPlaces[i.x * 3].xyz, XPlaces[i.x * 3 + 1].xyz, XPlaces[i.x * 3 + 2].xyz);\n"
                + "    XSays[i.x] = uint4(asuint(a.falls.x + a.falls.y + a.falls.z), asuint(a.mirrored.x + a.mirrored.y + a.mirrored.z), asuint(a.open), asuint(a.room));\n}\n"
                + "[numthreads(64, 1, 1)] void mainWas(uint3 i : SV_DispatchThreadID)\n{\n"
                + "    uint n, w; XPlaces.GetDimensions(n, w); if (i.x * 3 >= n) return;\n"
                + "    " + to + "Light a = " + to + "Ask(XPlaces[i.x * 3].xyz, XPlaces[i.x * 3 + 1].xyz, XPlaces[i.x * 3 + 2].xyz);\n"
                + "    XSays[i.x] = uint4(asuint(a.falls.x + a.falls.y + a.falls.z), asuint(a.mirrored.x + a.mirrored.y + a.mirrored.z), asuint(a.open), asuint(a.room));\n}\n";
        }

        private static unsafe float FloatOf(uint v) => *(float*)&v;

        // Every face of every part that has something less solid before it: a place on it, the way it faces, and the way it mirrors for the camera.
        private static void Faces(ulong[] cells, Vector3I dims, Vector3I min, double size, MatrixD world, bool edges, Vector3D camera, Random dice, int every, List<Vector4> into)
        {
            int Level(int x, int y, int z)
            {
                if (x < 0 || y < 0 || z < 0 || x >= dims.X * 4 || y >= dims.Y * 4 || z >= dims.Z * 4)
                    return edges ? 0 : 3;
                int cell = (x >> 2) + dims.X * ((y >> 2) + dims.Y * (z >> 2)), part = (x & 3) + 4 * (y & 3) + 16 * (z & 3);
                return (int)(cells[cell * 2 + (part >> 5)] >> (part & 31) * 2) & 3;
            }

            for (int z = 0; z < dims.Z * 4; z++)
                for (int y = 0; y < dims.Y * 4; y++)
                    for (int x = 0; x < dims.X * 4; x++)
                    {
                        int level = Level(x, y, z);
                        if (level == 0)
                            continue;
                        for (int side = 0; side < 6; side++)
                        {
                            var to = new Vector3I(side == 0 ? 1 : side == 1 ? -1 : 0, side == 2 ? 1 : side == 3 ? -1 : 0, side == 4 ? 1 : side == 5 ? -1 : 0);
                            if (Level(x + to.X, y + to.Y, z + to.Z) >= level || dice.Next(every) != 0)
                                continue;
                            // (On the face itself, anywhere on it and at its very rim: which side of it a rounded number falls is the reading's to deal with.)
                            double a = dice.Next(6) == 0 ? (dice.Next(2) - 0.5) : (dice.NextDouble() - 0.5) * 0.98, b = dice.Next(6) == 0 ? (dice.Next(2) - 0.5) : (dice.NextDouble() - 0.5) * 0.98;
                            Vector3D on = new Vector3D(x + 0.5, y + 0.5, z + 0.5) + (Vector3D)to * 0.5 + (to.X != 0 ? new Vector3D(0, a, b) : to.Y != 0 ? new Vector3D(a, 0, b) : new Vector3D(a, b, 0));
                            Vector3D at = Vector3D.Transform((on / 4.0 + (Vector3D)min - 0.5) * size, world), faces = Vector3D.TransformNormal((Vector3D)to, world), p = at - camera;
                            Vector3D way = p / Math.Max(p.Length(), 1e-3);
                            int kind = dice.Next(8);
                            if (kind == 0)
                                faces = Vector3D.Normalize(faces + new Vector3D(dice.NextDouble() - 0.5, dice.NextDouble() - 0.5, dice.NextDouble() - 0.5) * 0.8);
                            Vector3D mirrors = Vector3D.Reflect(way, faces);
                            if (kind == 1)
                                mirrors = -faces;
                            into.Add(new Vector4((Vector3)p, 0f));
                            into.Add(new Vector4((Vector3)faces, 0f));
                            into.Add(new Vector4((Vector3)mirrors, 0f));
                        }
                    }
        }

        // One state of the lattices: every cube of every lattice in the list, and every face of everything.
        private static void CubesAt(Device device, Vector3D camera, string when, CubeSum sum, Random dice)
        {
            DeviceContext c = device.ImmediateContext;
            if (_cubeShader == null)
            {
                string text = CubeText();
                using (ShaderBin.Built built = ShaderBin.Compile(text, "mainCubes", "cs_5_0"))
                    _cubeShader = new ComputeShader(device, built.Bytecode);
                using (ShaderBin.Built built = ShaderBin.Compile(text, "mainAsk", "cs_5_0"))
                    _askShader = new ComputeShader(device, built.Bytecode);
            }

            long cubes = 0, places = 0, cubesDiffer = 0, placesDiffer = 0, spared = 0;
            int lattices = 0;
            double most = 0.0;
            string where = "";
            using (var smooth = new SamplerState(device, new SamplerStateDescription { Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp, MaximumLod = float.MaxValue }))
            {
                for (int f = 0; f < 14; f++)
                {
                    if (!LightLattice.LatticeNow(f, out Vector4 from, out Vector4 many, out float ready, out Vector4[] _) || ready <= 0f)
                        continue;
                    lattices++;
                    int nx = (int)many.X + 1, ny = (int)many.Y + 1, nz = (int)many.Z + 1, count = nx * ny * nz, each = f / 2 == 6 ? 5 : 12;
                    var ask = new[] { (uint)f, (uint)dice.Next(), (uint)each, 0u };
                    using (Buffer asks = Buffer.Create(device, BindFlags.ConstantBuffer, ask))
                    using (var said = new Buffer(device, new BufferDescription(count * 16, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16)))
                    using (var saidTo = new UnorderedAccessView(device, said))
                    {
                        LightLattice.Bind(c.ComputeShader);
                        LightLattice.BindLean(c.ComputeShader);
                        c.ComputeShader.SetSampler(2, smooth);
                        c.ComputeShader.SetConstantBuffer(0, asks);
                        c.ComputeShader.SetUnorderedAccessView(0, saidTo);
                        c.ComputeShader.Set(_cubeShader);
                        c.Dispatch((count + 63) / 64, 1, 1);
                        c.ClearState();
                        uint[] says = Back<uint>(device, said, count * 4, 4, 16);
                        long differ = 0;
                        for (int n = 0; n < count; n++)
                        {
                            cubes++;
                            places += each;
                            spared += (says[n * 4 + 2] & 12) == 12 ? 1 : 0;
                            if (says[n * 4] == 0)
                                continue;
                            differ++;
                            placesDiffer += says[n * 4];
                            double by = FloatOf(says[n * 4 + 1]);
                            most = Math.Max(most, double.IsNaN(by) ? double.PositiveInfinity : by);
                            if (where.Length == 0)
                                where = "lattice " + f + " cube " + (n % nx - 1) + "," + (n / nx % ny - 1) + "," + (n / (nx * ny) - 1) + " of " + (nx - 1) + "x" + (ny - 1) + "x" + (nz - 1) + " (LLClear says " + says[n * 4 + 2] + ")";
                        }

                        cubesDiffer += differ;
                    }
                }

                // What a surface asks: every face of every thing in the list and of the land, and places in the air out to beyond the reach.
                var given = new List<Vector4>();
                foreach (Thing thing in Things)
                    if (!thing.Away)
                        Faces(thing.Cells, thing.Dims, thing.Min, thing.Size, thing.World, true, camera, dice, thing.Size < 1.0 ? 2 : 1, given);
                if (WithLand && _ground != null)
                    Faces(_ground.Parts.Light, _ground.Dims, _ground.Min, _ground.Size, MatrixD.Invert(_ground.WorldInv), false, camera, dice, 2, given);
                float reach = LightLattice.ReachNow;
                for (int n = 0; n < 20000; n++)
                {
                    double y = dice.NextDouble() * 2.0 - 1.0, a = dice.NextDouble() * 2.0 * Math.PI, r = Math.Sqrt(1.0 - y * y), pick = dice.NextDouble();
                    double far = pick < 0.5 ? dice.NextDouble() * 150.0 : pick < 0.75 ? reach * (1.0 + (dice.NextDouble() - 0.5) * 0.003) : reach * (0.5 + dice.NextDouble());
                    var way = new Vector3((float)(Math.Cos(a) * r), (float)y, (float)(Math.Sin(a) * r));
                    given.Add(new Vector4(way * (float)far, 0f));
                    given.Add(new Vector4(n % 3 == 0 ? Vector3.Zero : -way, 0f));
                    given.Add(new Vector4(new Vector3(way.Z, way.X, way.Y), 0f));
                }

                int asked = given.Count / 3;
                long askedDiffer = 0;
                double mostAsked = 0.0;
                string whereAsked = "";
                using (Buffer placesOf = Buffer.Create(device, given.ToArray(), new BufferDescription(given.Count * 16, ResourceUsage.Default, BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16)))
                using (var placesView = new ShaderResourceView(device, placesOf))
                using (var said = new Buffer(device, new BufferDescription(asked * 16, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16)))
                using (var saidTo = new UnorderedAccessView(device, said))
                {
                    LightLattice.Bind(c.ComputeShader);
                    LightLattice.BindLean(c.ComputeShader);
                    c.ComputeShader.SetSampler(2, smooth);
                    c.ComputeShader.SetShaderResource(0, placesView);
                    c.ComputeShader.SetUnorderedAccessView(0, saidTo);
                    c.ComputeShader.Set(_askShader);
                    c.Dispatch((asked + 63) / 64, 1, 1);
                    c.ClearState();
                    uint[] says = Back<uint>(device, said, asked * 4, 4, 16);
                    for (int n = 0; n < asked; n++)
                    {
                        if (says[n * 4] == 0)
                            continue;
                        askedDiffer++;
                        double by = FloatOf(says[n * 4 + 1]);
                        mostAsked = Math.Max(mostAsked, double.IsNaN(by) ? double.PositiveInfinity : by);
                        if (whereAsked.Length == 0)
                            whereAsked = "at " + given[n * 3] + " from the camera, facing " + given[n * 3 + 1];
                    }
                }

                sum.Cubes += cubes;
                sum.Places += places;
                sum.CubesDiffer += cubesDiffer;
                sum.PlacesDiffer += placesDiffer;
                sum.Asked += asked;
                sum.AskedDiffer += askedDiffer;
                sum.Spared += spared;
                sum.Most = Math.Max(sum.Most, most);
                sum.MostAsked = Math.Max(sum.MostAsked, mostAsked);
                sum.States++;
                bool wrong = cubesDiffer != 0 || askedDiffer != 0;
                sum.StatesDiffer += wrong ? 1 : 0;
                string line = "   " + when.PadRight(64) + lattices.ToString().PadLeft(2) + " lattices, " + cubes.ToString().PadLeft(7) + " cubes (" + F(100.0 * spared / Math.Max(cubes, 1), "0") + "% plain), " + places.ToString().PadLeft(8) + " places in them: "
                    + (placesDiffer == 0 ? "all the same" : placesDiffer + " DIFFER in " + cubesDiffer + " cubes, by up to " + F(most, "0.0e+0") + " of the value") + "; " + asked.ToString().PadLeft(7) + " surfaces and places: "
                    + (askedDiffer == 0 ? "all the same" : askedDiffer + " DIFFER, by up to " + F(mostAsked, "0.0e+0") + " of the value");
                // (Once all is worked out and nothing stirs, nothing may be left in doubt: the lines would be gone along for good where they need not be.)
                int doubted = LightLattice.DoubtedNow;
                line += "; in doubt " + doubted;
                if (doubted != 0 && when.Contains("worked out") && Lags == Vector3D.Zero)
                {
                    sum.DoubtLeft++;
                    line += " (LEFT IN DOUBT)";
                }

                _say(line);
                if (wrong && sum.Shown.Count < 24)
                    sum.Shown.Add("      " + when + ": " + (where.Length > 0 ? where : "") + (whereAsked.Length > 0 ? "; a surface " + whereAsked : ""));
            }
        }

        private static void CubesAfter(Device device, Vector3D camera, string what, CubeSum sum, Random dice, int until = 8)
        {
            int at = 0;
            for (int next = 1; next <= until; next *= 2)
            {
                Frames(device, camera, next - at);
                at = next;
                CubesAt(device, camera, what + ", frame " + next, sum, dice);
            }

            int frames = Settle(device, camera);
            CubesAt(device, camera, what + ", worked out (" + (at + frames) + " frames)", sum, dice);
        }

        private static MatrixD Askew(Vector3D at, double yaw, double pitch, double roll)
        {
            MatrixD world = MatrixD.CreateFromYawPitchRoll(yaw, pitch, roll);
            world.Translation = at;
            return world;
        }

        // The made-up place with all that makes the reading's lines hard: thin things, half open things, posts, a doorway.
        private static void BuildHard()
        {
            Build();
            uint grey = Colour(0.45, 0.45, 0.45), dark = Colour(0.2, 0.22, 0.25);
            Base.Fill(20, 4, 40, 21, 14, 56, 3, grey);              // a wall one part thick in the hangar
            Base.Fill(10, 4, 62, 44, 6, 63, 1, dark);               // a railing of glass before it
            Base.Fill(10, 6, 62, 44, 7, 63, 2, dark);               // with a rail on it
            Base.Fill(36, 10, 30, 46, 11, 50, 2, dark);             // a grating overhead
            for (int x = 6; x < 18; x += 2)
                for (int z = 6; z < 18; z += 2)
                    Base.Fill(x, 4, z, x + 1, 12, z + 1, 3, grey);  // posts one part thick, every other part
            Base.Fill(50, 4, 40, 52, 12, 44, 0, 0);                 // a doorway from the hangar to the room
            Base.Fill(70, 20, 30, 74, 22, 34, 0, 0);                // and a hole in the roof over the room
        }

        private static void Cubes(Device device)
        {
            var sum = new CubeSum();
            var dice = new Random(11);
            _say("== every cube of every lattice and every face of everything: the reading of now against the reading as it was in c493ca6");
            GroundRelief = 1.6;
            try
            {
                BuildHard();
                Light(0);
                SendSky(device);
                LightLattice.Release();
                _ground = null;
                Lags = Vector3D.Zero;
                Vector3D camera = Base.At(48, 10, 90);

                // From nothing, the camera at rest.
                CubesAfter(device, camera, "first asked", sum, dice, 64);
                CostAt(device, camera, "cost, before the hangar", dice);
                Frames(device, Base.At(30, 9, 22), 90);
                CostAt(device, Base.At(30, 9, 22), "cost, in the hangar", dice);
                Frames(device, camera, 90);

                // From nothing again, while the camera has gone on since the grids were placed (it rises and goes along); then it has not; then another way.
                LightLattice.Release();
                _ground = null;
                Lags = new Vector3D(0.35, 1.1, -0.2);
                CubesAfter(device, camera, "first asked with the camera 1.2 m on", sum, dice, 4);
                Lags = Vector3D.Zero;
                CubesAfter(device, camera, "then not gone on", sum, dice, 2);
                Lags = new Vector3D(0.0, -0.22, 0.05);
                CubesAfter(device, camera, "then 0.23 m on, downward", sum, dice, 2);
                LightLattice.Release();
                _ground = null;
                Lags = new Vector3D(0.1, 0.2, 0.0);
                CubesAfter(device, camera, "first asked with the camera 0.22 m on", sum, dice, 4);
                Lags = new Vector3D(-0.1, -0.2, 0.0);
                CubesAfter(device, camera, "then 0.22 m on the other way", sum, dice, 2);
                Lags = Vector3D.Zero;
                CubesAfter(device, camera, "then not gone on", sum, dice, 2);

                // Walking: the land's box goes on with the camera, which is 0.2 m on from where the grids were placed all the while; then it stands; back, and stands.
                for (int n = 1; n <= 150; n++)
                {
                    Lags = new Vector3D(0.18, 0.02, 0.09);
                    Vector3D at = camera + Lags * n;
                    Frames(device, at, 1);
                    if (n % 30 == 0)
                        CubesAt(device, at, "walking, 0.2 m a frame, frame " + n, sum, dice);
                }

                camera += new Vector3D(0.18, 0.02, 0.09) * 150;
                Lags = Vector3D.Zero;
                CubesAfter(device, camera, "standing there", sum, dice, 4);
                for (int n = 1; n <= 150; n++)
                {
                    Lags = new Vector3D(-0.18, -0.02, -0.09);
                    Vector3D at = camera + Lags * n;
                    Frames(device, at, 1);
                    if (n % 50 == 0)
                        CubesAt(device, at, "walking back, frame " + n, sum, dice);
                }

                camera = Base.At(48, 10, 90);
                Lags = new Vector3D(0.2, 0.0, 0.1);
                CubesAfter(device, camera, "back, and 0.22 m on the first way", sum, dice, 2);
                Lags = Vector3D.Zero;
                CubesAfter(device, camera, "standing", sum, dice, 2);

                // Flying past at 60 m/s and stopping dead: the land's box takes in ground under the ship and the base while the camera is a metre on.
                for (int n = 1; n <= 60; n++)
                {
                    Lags = new Vector3D(-1.0, 0.25, 0.0);
                    Vector3D at = camera + new Vector3D(60.0, -15.0, 0.0) + Lags * n;
                    Frames(device, at, 1);
                    if (n % 30 == 0)
                        CubesAt(device, at, "flying in at 60 m/s, frame " + n, sum, dice);
                }

                Lags = Vector3D.Zero;
                CubesAfter(device, camera, "stopped dead", sum, dice, 4);

                // The lattices are not run while the camera goes on (the frame test's rest of them, FrameTest.LatticeRun): what stands is read from elsewhere.
                CubesAt(device, camera + new Vector3D(3.0, 1.0, -2.0), "the lattices left as they stand, the camera 3.7 m on", sum, dice);

                // The ground is dug under the ship and heaped against the base's wall, and put back.
                GroundPit = Ship.At(16, 0, 24) + new Vector3D(0.0, -1.0, 0.0);
                GroundHeap = Base.At(-3, 2, 30);
                _ground = null;
                CubesAfter(device, camera, "a hole dug under the ship, a heap against the wall", sum, dice, 16);
                GroundPit = GroundHeap = null;
                _ground = null;
                CubesAfter(device, camera, "the ground put back", sum, dice, 8);

                // Blocks: a thin wall and a post come, a pane, and go again.
                Base.Fill(30, 4, 20, 31, 16, 36, 3, Colour(0.5, 0.5, 0.5));
                Base.Fill(40, 4, 66, 41, 12, 67, 3, Colour(0.5, 0.5, 0.5));
                CubesAfter(device, camera, "a thin wall and a post built", sum, dice, 16);
                Base.Fill(26, 4, 26, 27, 14, 34, 1, Colour(0.2, 0.2, 0.2));
                CubesAfter(device, camera, "a pane beside it", sum, dice, 4);
                Base.Fill(26, 4, 20, 31, 16, 36, 0, 0);
                Base.Fill(40, 4, 66, 41, 12, 67, 0, 0);
                CubesAfter(device, camera, "all taken away", sum, dice, 16);

                // The ship: gone, back, driving into the hangar's mouth, stopped there (its lattice in the base's), creeping and turning where it rests, still.
                MatrixD home = Ship.World;
                Ship.Away = true;
                CubesAfter(device, camera, "the ship gone", sum, dice, 4);
                Ship.Away = false;
                CubesAfter(device, camera, "the ship back", sum, dice, 4);
                Ship.Velocity = (Vector3)Base.Way(0.0, 0.0, -12.0);
                for (int n = 1; n <= 40; n++)
                {
                    MatrixD at = home;
                    at.Translation += Base.Way(0.0, 0.0, -8.0 * n / 40.0);
                    Ship.Place(at);
                    Frames(device, camera, 1);
                    if (n % 10 == 0)
                        CubesAt(device, camera, "the ship driving, frame " + n, sum, dice);
                }

                Ship.Velocity = Vector3.Zero;
                for (int n = 1; n <= 96; n++)
                {
                    Frames(device, camera, 1);
                    if (n % 12 == 0)
                        CubesAt(device, camera, "the ship stopped, frame " + n, sum, dice);
                }

                CubesAfter(device, camera, "the ship at rest by the hangar", sum, dice, 4);
                MatrixD there = Ship.World;
                Ship.Velocity = (Vector3)Base.Way(0.1, 0.0, 0.0);
                for (int n = 1; n <= 200; n++)
                {
                    MatrixD at = MatrixD.CreateRotationY(0.0006 * n) * there;
                    at.Translation = there.Translation + Base.Way(0.1 * n / 60.0, 0.03 * n / 60.0, 0.0);
                    Ship.Place(at);
                    Frames(device, camera, 1);
                    if (n % 25 == 0)
                        CubesAt(device, camera, "the ship creeping and turning, frame " + n, sum, dice);
                }

                Ship.Velocity = Vector3.Zero;
                for (int n = 1; n <= 48; n++)
                {
                    Frames(device, camera, 1);
                    if (n % 8 == 0)
                        CubesAt(device, camera, "the ship still again, frame " + n, sum, dice);
                }

                CubesAfter(device, camera, "the ship still again", sum, dice, 2);
                // (Knocked a finger's breadth aside for three frames, and back exactly where it stood.)
                MatrixD stood = Ship.World, knocked = stood;
                knocked.Translation += Base.Way(0.012, 0.0, 0.005);
                Ship.Place(knocked);
                Frames(device, camera, 3);
                CubesAt(device, camera, "the ship knocked 13 mm aside", sum, dice);
                Ship.Place(stood);
                CubesAfter(device, camera, "the ship back where it stood", sum, dice, 2);

                // Six things, as many as there are places for: a rover of small blocks by the wall, a thing lying askew against the base, one far off, one flying over.
                var rover = new Thing(13, 0.5, new Vector3I(-2, 0, -3), new Vector3I(10, 6, 16), Askew(Base.At(-9, 0, 30) + new Vector3D(0.0, 0.2, 0.0), 0.4, 0.0, 0.0));
                rover.Fill(4, 4, 4, 36, 12, 60, 3, Colour(0.6, 0.5, 0.1));
                rover.Fill(8, 12, 20, 32, 20, 44, 1, Colour(0.2, 0.2, 0.2));
                rover.Fill(4, 0, 8, 8, 4, 16, 3, Colour(0.1, 0.1, 0.1));
                rover.Fill(32, 0, 8, 36, 4, 16, 3, Colour(0.1, 0.1, 0.1));
                rover.Fill(18, 20, 30, 19, 23, 31, 2, Colour(0.1, 0.1, 0.1));
                var askew = new Thing(14, 2.5, new Vector3I(1, -1, 2), new Vector3I(5, 4, 6), Askew(Base.At(104, 6, 20), 0.6, 0.25, 0.1));
                askew.Fill(0, 0, 0, 20, 4, 24, 3, Colour(0.4, 0.4, 0.45));
                askew.Fill(0, 4, 0, 1, 16, 24, 3, Colour(0.4, 0.4, 0.45));
                askew.Fill(8, 4, 8, 12, 12, 12, 2, Colour(0.4, 0.4, 0.45));
                var far = new Thing(15, 2.5, new Vector3I(0, 0, 0), new Vector3I(4, 3, 4), Askew(Base.At(48, 0, 90) + new Vector3D(130.0, 1.0, 40.0), 1.1, 0.0, 0.0));
                far.Fill(0, 0, 0, 16, 12, 16, 3, Colour(0.5, 0.3, 0.3));
                far.Fill(2, 2, 2, 14, 10, 14, 0, 0);
                far.Fill(6, 2, 0, 10, 8, 2, 0, 0);
                var flier = new Thing(16, 2.5, new Vector3I(0, 0, 0), new Vector3I(4, 2, 6), Askew(Base.At(48, 40, 30), 0.3, 0.1, 0.0));
                flier.Fill(0, 0, 0, 16, 8, 24, 3, Colour(0.3, 0.3, 0.3));
                flier.Velocity = (Vector3)Base.Way(0.0, 0.0, 20.0);
                Things.Add(rover);
                Things.Add(askew);
                Things.Add(far);
                Things.Add(flier);
                MatrixD flies = flier.World;
                for (int n = 1; n <= 120; n++)
                {
                    MatrixD at = flies;
                    at.Translation += Base.Way(0.0, -0.25 * n, 20.0 * n / 60.0);
                    flier.Place(at);
                    Frames(device, camera, 1);
                    if (n == 1 || n == 3 || n % 20 == 0)
                        CubesAt(device, camera, "six things, one flying down past the roof, frame " + n, sum, dice);
                }

                flier.Velocity = Vector3.Zero;
                CubesAfter(device, camera, "six things, the flier landed", sum, dice, 64);
                // (The rover rolls a hand's breadth and stands; a block is put on the thing askew.)
                MatrixD rolled = rover.World;
                rolled.Translation += Base.Way(0.11, 0.0, 0.07);
                rover.Place(rolled);
                askew.Fill(12, 4, 16, 13, 14, 17, 3, Colour(0.4, 0.4, 0.45));
                CubesAfter(device, camera, "the rover shifted, a post on the thing askew", sum, dice, 64);
                rover.Away = true;
                flier.Away = true;
                CubesAfter(device, camera, "rover and flier gone", sum, dice, 4);

                // Flying to the thing far off at 144 m/s, the camera 2.4 m on each frame: the land's box comes over it; standing there; and back the same way.
                Vector3D home2 = camera, away = Base.At(48, 0, 90) + new Vector3D(130.0, 6.0, 40.0) - camera;
                for (int n = 1; n <= 56; n++)
                {
                    Lags = away / 56.0;
                    Vector3D at = home2 + Lags * n;
                    Frames(device, at, 1);
                    if (n % 14 == 0)
                        CubesAt(device, at, "flying to the thing far off, frame " + n, sum, dice);
                }

                Lags = Vector3D.Zero;
                CubesAfter(device, home2 + away, "standing by the thing far off", sum, dice, 8);
                for (int n = 1; n <= 56; n++)
                {
                    Lags = -away / 56.0;
                    Vector3D at = home2 + away + Lags * n;
                    Frames(device, at, 1);
                    if (n % 28 == 0)
                        CubesAt(device, at, "flying back, frame " + n, sum, dice);
                }

                Lags = new Vector3D(0.05, 0.0, -0.2);
                CubesAfter(device, camera, "back, 0.2 m on", sum, dice, 4);
                Lags = Vector3D.Zero;
                CubesAfter(device, camera, "back, standing", sum, dice, 2);

                // The base grows: blocks are put on beyond its box, which is laid out anew two cells further west and one higher.
                var grown = new Thing(11, 2.5, Base.Min - new Vector3I(2, 0, 1), Base.Dims + new Vector3I(3, 1, 2), Base.World);
                for (int z = 0; z < Base.Dims.Z; z++)
                    for (int y = 0; y < Base.Dims.Y; y++)
                        for (int x = 0; x < Base.Dims.X; x++)
                        {
                            int was = x + Base.Dims.X * (y + Base.Dims.Y * z), now = x + 2 + grown.Dims.X * (y + grown.Dims.Y * (z + 1));
                            grown.Cells[2 * now] = Base.Cells[2 * was];
                            grown.Cells[2 * now + 1] = Base.Cells[2 * was + 1];
                            grown.Bright[now] = Base.Bright[was];
                        }

                grown.Fill(0, 4, 20, 8, 5, 40, 3, Colour(0.45, 0.45, 0.45));            // a ledge out from the west wall
                grown.Fill(0, 5, 20, 1, 9, 40, 1, Colour(0.2, 0.2, 0.2));               // with a pane at its rim
                grown.Fill(40, 30, 30, 41, 34, 31, 3, Colour(0.45, 0.45, 0.45));        // and a mast on the roof
                Things[Things.IndexOf(Base)] = grown;
                Base = grown;
                CubesAfter(device, camera, "the base grown beyond its box", sum, dice, 32);

                // A hall so large that its fine lattice is a box that goes along with the camera: walking through it, the camera 0.15 m on each frame.
                var hall = new Thing(17, 2.5, new Vector3I(0, 0, 0), new Vector3I(64, 8, 64), Askew(camera + new Vector3D(-40.0, -4.0, 260.0), 0.2, 0.0, 0.0));
                hall.Fill(0, 0, 0, 256, 4, 256, 3, Colour(0.45, 0.45, 0.45));
                hall.Fill(0, 28, 0, 256, 30, 256, 3, Colour(0.6, 0.6, 0.55));
                hall.Fill(0, 4, 0, 256, 28, 2, 3, Colour(0.6, 0.6, 0.55));
                hall.Fill(0, 4, 0, 2, 28, 256, 3, Colour(0.6, 0.6, 0.55));
                for (int x = 20; x < 240; x += 24)
                    for (int z = 20; z < 240; z += 24)
                    {
                        hall.Fill(x, 4, z, x + 2, 28, z + 2, 3, Colour(0.5, 0.5, 0.5));
                        hall.Fill(x + 2, 12, z, x + 12, 13, z + 1, 2, Colour(0.3, 0.3, 0.3));
                    }

                hall.Fill(100, 28, 100, 140, 30, 140, 1, Colour(0.2, 0.2, 0.2));
                far.Away = true;
                Things.Add(hall);
                Vector3D inHall = hall.At(40, 12, 40), along = hall.Way(0.12, 0.0, 0.09);
                CubesAfter(device, inHall, "in a hall whose fine lattice goes along with the camera", sum, dice, 64);
                for (int n = 1; n <= 300; n++)
                {
                    Lags = along;
                    Frames(device, inHall + along * n, 1);
                    if (n % 60 == 0)
                        CubesAt(device, inHall + along * n, "walking through the hall, frame " + n, sum, dice);
                }

                Lags = Vector3D.Zero;
                CubesAfter(device, inHall + along * 300, "standing in the hall", sum, dice, 4);
                hall.Away = true;
                far.Away = false;
                Frames(device, camera, 2);

                // The sun goes low and red: every point asks again, and what lies between them is looked at again where it has gone far.
                Light(2);
                SendSky(device);
                CubesAfter(device, camera, "the sun gone low", sum, dice, 4);
                Light(0);
                SendSky(device);

                // By the thing askew, in the room under the hole in the roof, in the hangar among the posts: other lattices come round the camera.
                camera = Base.At(100, 12, 24);
                CubesAfter(device, camera, "the camera by the thing askew", sum, dice, 4);
                camera = Base.At(12, 9, 12);
                CubesAfter(device, camera, "the camera among the posts", sum, dice, 4);

                // The land in other axes; and a moon without air.
                GroundTurn = 0.95;
                GroundFrame = 2;
                CubesAfter(device, camera, "the land laid in other axes", sum, dice, 16);
                Light(3);
                SendSky(device);
                CubesAfter(device, camera, "a moon without air", sum, dice, 2);
            }
            finally
            {
                GroundRelief = 0.0;
                GroundPit = GroundHeap = null;
                GroundTurn = 0.6;
                GroundFrame = 1;
                Lags = Vector3D.Zero;
                _cubeShader?.Dispose();
                _askShader?.Dispose();
                _cubeShader = _askShader = null;
            }

            _say("   ALL: " + sum.States + " states; " + sum.Cubes + " cubes (" + F(100.0 * sum.Spared / Math.Max(sum.Cubes, 1), "0") + "% of them plain) and " + sum.Places + " places in them, "
                + (sum.PlacesDiffer == 0 ? "every answer the same bit for bit" : sum.PlacesDiffer + " ANSWERS DIFFER in " + sum.CubesDiffer + " cubes, by up to " + F(sum.Most, "0.0e+0") + " of the value")
                + "; " + sum.Asked + " surfaces and places, " + (sum.AskedDiffer == 0 ? "every answer the same bit for bit" : sum.AskedDiffer + " ANSWERS DIFFER, by up to " + F(sum.MostAsked, "0.0e+0") + " of the value")
                + (sum.StatesDiffer == 0 ? "" : "; in " + sum.StatesDiffer + " states"));
            foreach (string one in sum.Shown)
                _say(one);
            if (sum.DoubtLeft != 0)
                _say("   IN " + sum.DoubtLeft + " STATES with all worked out and the camera at rest something was left in doubt");
            if (sum.PlacesDiffer != 0 || sum.AskedDiffer != 0 || sum.Places < 1000000 || sum.DoubtLeft != 0)
                _failed = true;
        }

        // What the reading costs the processor standing in for the card, as it was and as it is, on the faces of everything round a camera (no measure of the card's
        // own time: only whether less is done). The middle of `times` goes of each, turn and turn about.
        private static void CostAt(Device device, Vector3D camera, string when, Random dice)
        {
            DeviceContext c = device.ImmediateContext;
            string text = CubeText();
            var given = new List<Vector4>();
            foreach (Thing thing in Things)
                if (!thing.Away)
                    Faces(thing.Cells, thing.Dims, thing.Min, thing.Size, thing.World, true, camera, dice, 1, given);
            if (WithLand && _ground != null)
                Faces(_ground.Parts.Light, _ground.Dims, _ground.Min, _ground.Size, MatrixD.Invert(_ground.WorldInv), false, camera, dice, 2, given);
            int asked = given.Count / 3;
            using (ShaderBin.Built builtNow = ShaderBin.Compile(text, "mainNow", "cs_5_0"))
            using (ShaderBin.Built builtWas = ShaderBin.Compile(text, "mainWas", "cs_5_0"))
            using (var now = new ComputeShader(device, builtNow.Bytecode))
            using (var was = new ComputeShader(device, builtWas.Bytecode))
            using (var smooth = new SamplerState(device, new SamplerStateDescription { Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp, MaximumLod = float.MaxValue }))
            using (Buffer placesOf = Buffer.Create(device, given.ToArray(), new BufferDescription(given.Count * 16, ResourceUsage.Default, BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16)))
            using (var placesView = new ShaderResourceView(device, placesOf))
            using (var said = new Buffer(device, new BufferDescription(asked * 16, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16)))
            using (var saidTo = new UnorderedAccessView(device, said))
            {
                double Go(ComputeShader which, int times) => Timed(device, times, () =>
                {
                    LightLattice.Bind(c.ComputeShader);
                    LightLattice.BindLean(c.ComputeShader);
                    c.ComputeShader.SetSampler(2, smooth);
                    c.ComputeShader.SetShaderResource(0, placesView);
                    c.ComputeShader.SetUnorderedAccessView(0, saidTo);
                    c.ComputeShader.Set(which);
                    for (int n = 0; n < 4; n++)
                        c.Dispatch((asked + 63) / 64, 1, 1);
                    c.Flush();
                }, () => c.ClearState());
                Go(was, 2);
                Go(now, 2);
                var then = new List<double>();
                var today = new List<double>();
                for (int n = 0; n < 5; n++)
                {
                    then.Add(Go(was, 5));
                    today.Add(Go(now, 5));
                }

                then.Sort();
                today.Sort();
                _say("   " + when.PadRight(40) + asked.ToString().PadLeft(7) + " surfaces asked four times over: " + F(then[2], "0.0") + " ms as it was (" + F(then[0], "0.0") + " to " + F(then[4], "0.0") + "), " + F(today[2], "0.0") + " ms now ("
                    + F(today[0], "0.0") + " to " + F(today[4], "0.0") + "): " + F(100.0 * (1.0 - today[2] / then[2]), "0") + "% less");
            }
        }

        // Pictures: the game's lighting shader as the installed build patched it (WS_LIGHT_WAS_CODE) and as this build patches it draw the hard place from the same
        // lattices, inside, through a doorway and outside, in states of the lattices that have gone wrong before. Every pixel is held against the other (LightCheck.Draw.cs, One).
        private static void Pictures(Device device, string vanilla, string folder)
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WS_LIGHT_WAS_CODE")))
                throw new InvalidOperationException("WS_LIGHT_WAS_CODE is not set: the lighting shader as the installed build compiled it");
            _say("== pictures of the hard place: the lighting shader of the installed build against this build's, on the same lattices");
            Directory.CreateDirectory(folder);
            byte[] code = ShaderOverride.LightingAsPatched(vanilla, Path.Combine(folder, "staging"));
            GroundRelief = 1.6;
            try
            {
                BuildHard();
                Vector3D eye = new Vector3D(0.0, 1.75, 0.0);
                var views = new List<View>
                {
                    new View { Name = "inside among the posts", At = Base.At(30, 4, 22) + eye, To = Base.At(8, 8, 8), Wide = 85 },
                    new View { Name = "through the doorway", At = Base.At(34, 4, 46) + eye, To = Base.At(72, 7, 40), Wide = 75 },
                    new View { Name = "outside before the hangar", At = Base.At(20, 4, 150) + eye, To = Base.At(40, 10, 60), Wide = 80 },
                    new View { Name = "outside under the ship", At = Ship.At(-14, 0, -6) + new Vector3D(0, 2.4, 0), To = Ship.At(16, 2, 22), Wide = 70 },
                };
                var states = new List<KeyValuePair<string, Func<Device, Vector3D, int>>>
                {
                    new KeyValuePair<string, Func<Device, Vector3D, int>>("at rest", (d, at) =>
                    {
                        LightLattice.Release();
                        _ground = null;
                        return Settle(d, at);
                    }),
                    new KeyValuePair<string, Func<Device, Vector3D, int>>("first asked with the camera 1.2 m on, then at rest", (d, at) =>
                    {
                        LightLattice.Release();
                        _ground = null;
                        Lags = new Vector3D(0.35, 1.1, -0.2);
                        int frames = Settle(d, at);
                        Lags = Vector3D.Zero;
                        Frames(d, at, 2);
                        return frames + 2;
                    }),
                    new KeyValuePair<string, Func<Device, Vector3D, int>>("flown in at 60 m/s and stopped dead", (d, at) =>
                    {
                        LightLattice.Release();
                        _ground = null;
                        int frames = Settle(d, at + new Vector3D(60.0, -15.0, 0.0));
                        for (int n = 1; n <= 60; n++)
                        {
                            Lags = new Vector3D(-1.0, 0.25, 0.0);
                            Frames(d, at + new Vector3D(60.0, -15.0, 0.0) + Lags * n, 1);
                        }

                        Lags = Vector3D.Zero;
                        Frames(d, at, 2);
                        return frames + 62;
                    }),
                    new KeyValuePair<string, Func<Device, Vector3D, int>>("a thin wall and a pane built two frames ago", (d, at) =>
                    {
                        LightLattice.Release();
                        _ground = null;
                        Base.Fill(26, 4, 16, 27, 14, 30, 0, 0);
                        Base.Fill(56, 4, 36, 57, 12, 46, 0, 0);
                        Base.Fill(30, 4, 70, 31, 12, 78, 0, 0);
                        int frames = Settle(d, at);
                        Base.Fill(26, 4, 16, 27, 14, 30, 3, Colour(0.5, 0.5, 0.5));
                        Base.Fill(56, 4, 36, 57, 12, 46, 1, Colour(0.2, 0.2, 0.2));
                        Base.Fill(30, 4, 70, 31, 12, 78, 3, Colour(0.5, 0.5, 0.5));
                        Frames(d, at, 2);
                        return frames + 2;
                    }),
                    new KeyValuePair<string, Func<Device, Vector3D, int>>("the camera 0.2 m on", (d, at) =>
                    {
                        LightLattice.Release();
                        _ground = null;
                        int frames = Settle(d, at);
                        Lags = new Vector3D(0.15, 0.05, -0.12);
                        Frames(d, at, 2);
                        return frames + 2;
                    }),
                };
                string only = Environment.GetEnvironmentVariable("WS_LIGHT_VIEW"), which = Environment.GetEnvironmentVariable("WS_LIGHT_STATE");
                for (int state = 0; state < states.Count; state++)
                    foreach (int weather in state < 2 ? new[] { 1, 0 } : new[] { 1 })
                    {
                        if (which != null && !which.Contains((state + 1).ToString()))
                            continue;
                        Light(weather);
                        SendSky(device);
                        foreach (View view in views)
                        {
                            if (only != null && !view.Name.Contains(only))
                                continue;
                            // (The walls of the fourth state stand in the picture as well as in the lattices.)
                            if (state == 3)
                            {
                                Base.Fill(26, 4, 16, 27, 14, 30, 3, Colour(0.5, 0.5, 0.5));
                                Base.Fill(56, 4, 36, 57, 12, 46, 1, Colour(0.2, 0.2, 0.2));
                                Base.Fill(30, 4, 70, 31, 12, 78, 3, Colour(0.5, 0.5, 0.5));
                            }

                            _say("   -- " + states[state].Key + ":");
                            ViewReady = states[state].Value;
                            view.Weather = weather;
                            One(device, code, null, new View { Name = view.Name + " " + (state + 1), At = view.At, To = view.To, Wide = view.Wide, Weather = weather }, folder);
                            Lags = Vector3D.Zero;
                            if (state == 3)
                            {
                                Base.Fill(26, 4, 16, 27, 14, 30, 0, 0);
                                Base.Fill(56, 4, 36, 57, 12, 46, 0, 0);
                                Base.Fill(30, 4, 70, 31, 12, 78, 0, 0);
                            }
                        }
                    }
            }
            finally
            {
                ViewReady = null;
                GroundRelief = 0.0;
                Lags = Vector3D.Zero;
                _ground = null;
            }
        }
    }
}
