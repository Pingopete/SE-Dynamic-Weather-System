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
    // The check that the reading of the light from all round gives what it gave in the installed build c493ca6 (tools\light-check.ps1 -What same): a change made to it
    // for speed must not change one bit of any answer. The reading as it was is kept beside the check (tools\light-read-was.hlsli, every name of its own begun with LW); one
    // shader asks both the same things, of the same lattices, and the answers are held against each other bit for bit. Each reading of a picture is counted as well, for
    // both: what a surface costs then and now.
    //
    // What is asked: surfaces of the made-up place as a camera there sees them (found by following lines on the processor), with the way they mirror and with ways of
    // their own; places anywhere in the air; places on and beside the borders of every lattice, on its points and where it fades; places beyond all lattices. And when:
    // while the lattices are first asked (not ready, fading in), worked out, after a block has come and gone, a pane, a ship gone from the list, back, driving, come to
    // rest, creeping where it rests, the camera going along with the land's lattices, in a room, high up, gone on since the grids were placed, and under a black sky.
    internal static partial class LightCheck
    {
        private sealed class SameSum
        {
            public long Cases, Differ;
            public double Most;
            public readonly long[] Kinds = new long[5], KindDiffer = new long[5];
            public readonly double[,] Reads = new double[5, 12];        // of surfaces seen only: by how many lattices they lie in; then and now, six kinds of reading each
            public readonly long[] Seen = new long[5];
            public readonly long[] Why = new long[6];
            public readonly List<string> Shown = new List<string>();
        }

        private static readonly string[] SameKinds = { "in no lattice", "in one lattice", "in two", "in three or more", "beyond them all" };
        private static ComputeShader _sameShader;
        private static Vector3D? SameTo;

        private static string SameText()
        {
            string was = Environment.GetEnvironmentVariable("WS_LIGHT_WAS");
            if (string.IsNullOrEmpty(was) || !File.Exists(was))
                throw new InvalidOperationException("the reading as it was is not found (WS_LIGHT_WAS: tools\\light-read-was.hlsli)");
            string Counted(string text, int who)
            {
                text = text.Replace("LLLit.Load(", "TLit(" + who + ", ").Replace("LLLit.SampleLevel(LinearSampler, ", "TLitS(" + who + ", ").Replace("LLClear.Load(", "TClear(" + who + ", ")
                    .Replace("LLBlocks.Load(", "TBlocks(" + who + ", ").Replace("LLLand.Load(", "TLand(" + who + ", ");
                return Regex.Replace(text, @"LLSky\[([^\]]*)\]", "TSky(" + who + ", $1)");
            }

            // (WS_LIGHT_LEAN = 1: this plugin's own quicker reading, LightLean.hlsli, in the place of the reading of now. What it asks of the open parts is not counted.)
            string our = Environment.GetEnvironmentVariable("WS_LIGHT_LEAN") == "1" ? "Lean" : "";
            string now = ShaderText.Whole("SamplerState LinearSampler : register(s2);\n#include \"LightRead.hlsli\"\n");
            // (And why the lines to the points are or are not spared, for each lattice read the long way: counted beside the reading, which is left as it is.)
            const string spared = "    bool plain = (flag & 12) == 12 && level == 0;";
            if (!now.Contains(spared))
                throw new InvalidOperationException("the reading no longer has the line the check counts at");
            now = now.Replace("    if (any(where != u) ||", "    uint said = flag;\n    if (any(where != u) ||").Replace(spared, spared
                + "\n    tWhy += 1u << (any(where != u) ? 0 : flag != said ? 4 : (said & 4) == 0 ? 8 : (said & 8) == 0 ? 12 : level != 0 ? 16 : 20);");
            if (our != "")
                now += ShaderText.Get("LightLean.hlsli");
            // (The pictures are declared in the text itself: the counted readings are promised before it and written out after it.)
            return "static uint tN[16];\nstatic uint tWhy;\nfloat3 TLit(int who, int4 c);\nfloat3 TLitS(int who, float3 at, int lod);\nuint TClear(int who, int4 c);\nuint4 TBlocks(int who, int4 c);\nuint4 TLand(int who, int4 c);\nfloat4 TSky(int who, uint k);\n"
                + Counted(now, 0) + "\n" + Counted(File.ReadAllText(was), 8) + "\n"
                + "float3 TLit(int who, int4 c) { tN[who]++; return LLLit.Load(c); }\nfloat3 TLitS(int who, float3 at, int lod) { tN[who + 1]++; return LLLit.SampleLevel(LinearSampler, at, lod); }\n"
                + "uint TClear(int who, int4 c) { tN[who + 2]++; return LLClear.Load(c); }\nuint4 TBlocks(int who, int4 c) { tN[who + 3]++; return LLBlocks.Load(c); }\n"
                + "uint4 TLand(int who, int4 c) { tN[who + 4]++; return LLLand.Load(c); }\nfloat4 TSky(int who, uint k) { tN[who + 5]++; return LLSky[k]; }\n"
                + "StructuredBuffer<float4> Places : register(t0);\nRWStructuredBuffer<float4> Says : register(u0);\nRWStructuredBuffer<uint4> Tally : register(u1);\n"
                + "[numthreads(64, 1, 1)] void main(uint3 i : SV_DispatchThreadID)\n{\n    uint n, w; Places.GetDimensions(n, w); if (i.x * 3 >= n) return;\n"
                + "    for (uint k = 0; k < 16; k++) tN[k] = 0;\n    tWhy = 0;\n"
                + "    float3 p = Places[i.x * 3].xyz, f = Places[i.x * 3 + 1].xyz, r = Places[i.x * 3 + 2].xyz;\n"
                + "    LLLight a = LLAsk" + our + "(p, f, r);\n    LWLight b = LWAsk(p, f, r);\n"
                + "    Says[i.x * 6] = float4(a.falls, a.room); Says[i.x * 6 + 1] = float4(a.mirrored, a.open); Says[i.x * 6 + 2] = float4(a.unobstructed, 0.0);\n"
                + "    Says[i.x * 6 + 3] = float4(b.falls, b.room); Says[i.x * 6 + 4] = float4(b.mirrored, b.open); Says[i.x * 6 + 5] = float4(b.unobstructed, 0.0);\n"
                + "    Tally[i.x * 4] = uint4(tN[0], tN[1], tN[2], tN[3]); Tally[i.x * 4 + 1] = uint4(tN[4], tN[5], tWhy, 0);\n"
                + "    Tally[i.x * 4 + 2] = uint4(tN[8], tN[9], tN[10], tN[11]); Tally[i.x * 4 + 3] = uint4(tN[12], tN[13], 0, 0);\n}\n";
        }

        private static T[] Back<T>(Device device, Buffer from, int count, int each, int stride) where T : struct
        {
            DeviceContext c = device.ImmediateContext;
            using (var back = new Buffer(device, new BufferDescription(count * each, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.BufferStructured, stride)))
            {
                c.CopyResource(from, back);
                var got = new T[count];
                SharpDX.DataBox box = c.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                SharpDX.Utilities.Read(box.DataPointer, got, 0, got.Length);
                c.UnmapSubresource(back, 0);
                return got;
            }
        }

        private static unsafe uint BitsOf(float v) => *(uint*)&v;

        // In how many of the lattices in the list a place lies, by the numbers the shader goes by (4: beyond the reach the list is cut short at).
        private static int LatticesAt(Vector3 p)
        {
            if (p.Length() >= LightLattice.ReachNow)
                return 4;
            int count = 0;
            for (int f = 0; f < 14; f++)
            {
                if (!LightLattice.LatticeNow(f, out Vector4 from, out Vector4 many, out float ready, out Vector4[] rows) || ready <= 0f)
                    continue;
                var l = new Vector3(Vector3.Dot(new Vector3(rows[0].X, rows[0].Y, rows[0].Z), p) + rows[0].W, Vector3.Dot(new Vector3(rows[1].X, rows[1].Y, rows[1].Z), p) + rows[1].W, Vector3.Dot(new Vector3(rows[2].X, rows[2].Y, rows[2].Z), p) + rows[2].W);
                Vector3 a = (l - new Vector3(from.X, from.Y, from.Z)) / from.W, b = new Vector3(many.X, many.Y, many.Z) - 1f - a;
                if (Math.Min(Math.Min(a.X, Math.Min(a.Y, a.Z)), Math.Min(b.X, Math.Min(b.Y, b.Z))) > 0f)
                    count++;
            }

            return Math.Min(count, 3);
        }

        // One state of the lattices: everything is asked of both readings. `seen`: how many surfaces the camera sees are among it.
        private static void SameAt(Device device, Vector3D camera, string when, SameSum sum, Random dice, int seen = 12000)
        {
            var places = new List<Vector4>();
            Vector3 Any()
            {
                double y = dice.NextDouble() * 2.0 - 1.0, a = dice.NextDouble() * 2.0 * Math.PI, r = Math.Sqrt(1.0 - y * y);
                return new Vector3((float)(Math.Cos(a) * r), (float)y, (float)(Math.Sin(a) * r));
            }

            void Put(Vector3 p, Vector3 n, Vector3 r)
            {
                places.Add(new Vector4(p, 0f));
                places.Add(new Vector4(n, 0f));
                places.Add(new Vector4(r, 0f));
            }

            // Surfaces as the camera sees them: as they face and mirror; and every fourth with a way of its own to face (a bumpy surface) and to mirror.
            int surfaces = 0;
            for (int n = 0; n < seen; n++)
            {
                Vector3D way = (Vector3D)Any();
                // (WS_LIGHT_SAME_TO: only what a camera looking that way has in view, some forty degrees to each side.)
                if (SameTo.HasValue && Vector3D.Dot(way, SameTo.Value) < 0.76)
                    continue;
                double by = 1.0;
                if (!Nearest(camera, way, 2000.0, out double far, out Vector3D wall, out _, ref by))
                    continue;
                Vector3 p = (Vector3)(way * far), face = (Vector3)wall, mirrors = (Vector3)Vector3D.Reflect(way, wall);
                if (n % 4 == 3)
                {
                    face = Vector3.Normalize(face + Any() * 0.4f);
                    mirrors = n % 8 == 7 ? Any() : (Vector3)Vector3D.Reflect(way, (Vector3D)face);
                }

                Put(p, face, mirrors);
                surfaces++;
            }

            // Anywhere in the air round the place.
            for (int n = 0; n < 4000; n++)
                Put(new Vector3((float)(dice.NextDouble() * 260.0 - 130.0), (float)(dice.NextDouble() * 90.0 - 30.0), (float)(dice.NextDouble() * 260.0 - 130.0)), Any(), Any());

            // On and beside the borders of every lattice, its points, and where it fades.
            for (int f = 0; f < 14; f++)
            {
                if (!LightLattice.LatticeNow(f, out Vector4 from, out Vector4 many, out float _, out Vector4[] rows))
                    continue;
                double Along(float most)
                {
                    double pick = dice.NextDouble(), tiny = (dice.Next(5) - 2) * (dice.Next(2) == 0 ? 1e-5 : 2e-3);
                    if (pick < 0.3) return dice.NextDouble() * (most + 1.0) - 1.0;
                    if (pick < 0.5) return dice.Next((int)most) + tiny;
                    if (pick < 0.6) return tiny;
                    if (pick < 0.7) return most - 1.0 + tiny;
                    if (pick < 0.8) return most - 1.001 + tiny;
                    if (pick < 0.9) return dice.NextDouble() * 8.5;
                    return most - 1.0 - dice.NextDouble() * 8.5;
                }

                for (int n = 0; n < 1500; n++)
                {
                    var l = new Vector3((float)(from.X + Along(many.X) * from.W), (float)(from.Y + Along(many.Y) * from.W), (float)(from.Z + Along(many.Z) * from.W));
                    l -= new Vector3(rows[0].W, rows[1].W, rows[2].W);
                    Vector3 p = new Vector3(rows[0].X, rows[0].Y, rows[0].Z) * l.X + new Vector3(rows[1].X, rows[1].Y, rows[1].Z) * l.Y + new Vector3(rows[2].X, rows[2].Y, rows[2].Z) * l.Z;
                    Put(p, Any(), Any());
                }
            }

            // Beyond them all, and just at the reach the list is cut short at.
            float reach = LightLattice.ReachNow;
            for (int n = 0; n < 1500; n++)
            {
                double pick = dice.NextDouble(), far = pick < 0.4 ? reach * (1.0 + (dice.NextDouble() - 0.5) * 0.004) : pick < 0.7 ? reach * (0.9 + dice.NextDouble() * 0.2) : reach + dice.NextDouble() * 4000.0;
                Put(Any() * (float)far, Any(), Any());
            }

            int count = places.Count / 3;
            DeviceContext c = device.ImmediateContext;
            if (_sameShader == null)
                using (ShaderBin.Built built = ShaderBin.Compile(SameText(), "main", "cs_5_0"))
                    _sameShader = new ComputeShader(device, built.Bytecode);
            Vector4[] says;
            uint[] tally;
            using (Buffer given = Buffer.Create(device, places.ToArray(), new BufferDescription(places.Count * 16, ResourceUsage.Default, BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16)))
            using (var givenView = new ShaderResourceView(device, given))
            using (var said = new Buffer(device, new BufferDescription(count * 6 * 16, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16)))
            using (var saidTo = new UnorderedAccessView(device, said))
            using (var counted = new Buffer(device, new BufferDescription(count * 4 * 16, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16)))
            using (var countedTo = new UnorderedAccessView(device, counted))
            using (var smooth = new SamplerState(device, new SamplerStateDescription { Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp, MaximumLod = float.MaxValue }))
            {
                LightLattice.Bind(c.ComputeShader);
                LightLattice.BindLean(c.ComputeShader);
                c.ComputeShader.SetSampler(2, smooth);
                c.ComputeShader.SetShaderResource(0, givenView);
                c.ComputeShader.SetUnorderedAccessView(0, saidTo);
                c.ComputeShader.SetUnorderedAccessView(1, countedTo);
                c.ComputeShader.Set(_sameShader);
                c.Dispatch((count + 63) / 64, 1, 1);
                c.ClearState();
                says = Back<Vector4>(device, said, count * 6, 16, 16);
                tally = Back<uint>(device, counted, count * 16, 4, 16);
            }

            // (Every reading of a picture the reading as it was makes, summed kind by kind over all that is asked: two builds that leave the same lattices behind in a
            // state show the same sums there, whatever each makes of them. So a build that changes how the lattices are kept can be held against one that does not,
            // state by state. The light itself is left out of it: it is asked along lines drawn afresh in each run.)
            var kept = new long[6];
            for (int n = 0; n < count; n++)
                for (int k = 0; k < 6; k++)
                    kept[k] += tally[n * 16 + 8 + k];
            string hash = string.Join(".", kept);
            long differ = 0;
            double most = 0.0;
            var kinds = new long[5];
            var why = new long[6];
            for (int n = 0; n < count; n++)
            {
                int kind = LatticesAt(new Vector3(places[n * 3].X, places[n * 3].Y, places[n * 3].Z));
                kinds[kind]++;
                sum.Kinds[kind]++;
                bool same = true;
                for (int k = 0; k < 3; k++)
                {
                    Vector4 a = says[n * 6 + k], b = says[n * 6 + 3 + k];
                    for (int j = 0; j < 4; j++)
                    {
                        float x = j == 0 ? a.X : j == 1 ? a.Y : j == 2 ? a.Z : a.W, y = j == 0 ? b.X : j == 1 ? b.Y : j == 2 ? b.Z : b.W;
                        if (BitsOf(x) == BitsOf(y))
                            continue;
                        same = false;
                        most = Math.Max(most, float.IsNaN(x) || float.IsNaN(y) ? double.PositiveInfinity : Math.Abs(x - y) / Math.Max(Math.Max(Math.Abs(x), Math.Abs(y)), 1e-12));
                    }
                }

                if (!same)
                {
                    differ++;
                    sum.KindDiffer[kind]++;
                    if (sum.Shown.Count < 12)
                        sum.Shown.Add("      " + when + ", " + (n < surfaces ? "a surface seen" : "a made-up place") + " at " + places[n * 3] + " facing " + places[n * 3 + 1] + ": now " + says[n * 6] + " " + says[n * 6 + 1] + ", was " + says[n * 6 + 3] + " " + says[n * 6 + 4]);
                }

                if (n < surfaces)
                {
                    sum.Seen[kind]++;
                    for (int k = 0; k < 6; k++)
                    {
                        why[k] += tally[n * 16 + 6] >> 4 * k & 15;
                        sum.Why[k] += tally[n * 16 + 6] >> 4 * k & 15;
                    }

                    for (int k = 0; k < 6; k++)
                    {
                        sum.Reads[kind, k] += tally[n * 16 + 8 + k];
                        sum.Reads[kind, 6 + k] += tally[n * 16 + k];
                    }
                }
            }

            sum.Cases += count;
            sum.Differ += differ;
            sum.Most = Math.Max(sum.Most, most);
            _say("   " + when.PadRight(58) + count.ToString().PadLeft(7) + " asked (" + surfaces + " surfaces seen; in no lattice " + kinds[0] + ", one " + kinds[1] + ", two " + kinds[2] + ", more " + kinds[3] + ", beyond " + kinds[4] + "): "
                + (differ == 0 ? "every answer the same bit for bit" : differ + " ANSWERS DIFFER, by up to " + F(most, "0.0e+0") + " of the value") + "; lattices " + hash + "; " + LightLattice.Status2);
            if (Environment.GetEnvironmentVariable("WS_LIGHT_SAME_WHY") != null)
                _say("      " + Whys(why));
        }

        private static readonly string[] WhyNames = { "the place is beyond the lattice's last points", "blocks may have changed there", "another thing is in the cube", "the open parts are no box", "the place is not in an open part", "spared" };

        private static string Whys(long[] why)
        {
            long all = Math.Max(why.Sum(), 1);
            return "of " + all + " lattices read the long way for surfaces seen: " + string.Join("; ", Enumerable.Range(0, 6).Select(k => WhyNames[k] + " " + F(100.0 * why[k] / all, "0.0") + "%"));
        }

        private static void Frames(Device device, Vector3D camera, int frames)
        {
            for (int n = 0; n < frames; n++)
            {
                LightLattice.Run(device, Tell(camera));
                device.ImmediateContext.Flush();
            }
        }

        // Frames after something has changed, asked at 1, 2, 4 ... frames after it and when all is worked out again.
        private static void SameAfter(Device device, Vector3D camera, string what, SameSum sum, Random dice, int until = 64)
        {
            int at = 0;
            for (int next = 1; next <= until; next *= 2)
            {
                Frames(device, camera, next - at);
                at = next;
                SameAt(device, camera, what + ", frame " + next, sum, dice, 6000);
            }

            int frames = Settle(device, camera);
            SameAt(device, camera, what + ", worked out (" + (at + frames) + " frames)", sum, dice);
        }

        private static void Reads(SameSum sum)
        {
            _say("   readings of pictures for one surface the camera sees, on average (the lit sides one by one, the lit sides blended, what lies between, blocks, land, the sky's numbers):");
            for (int k = 0; k < 5; k++)
            {
                if (sum.Seen[k] == 0)
                    continue;
                double was = 0.0, now = 0.0;
                string a = "", b = "";
                for (int j = 0; j < 6; j++)
                {
                    was += sum.Reads[k, j] / sum.Seen[k];
                    now += sum.Reads[k, 6 + j] / sum.Seen[k];
                    a += " " + F(sum.Reads[k, j] / sum.Seen[k], "0.0").PadLeft(5);
                    b += " " + F(sum.Reads[k, 6 + j] / sum.Seen[k], "0.0").PadLeft(5);
                }

                _say("      " + SameKinds[k].PadRight(18) + sum.Seen[k].ToString().PadLeft(8) + " surfaces: was " + F(was, "0.0").PadLeft(6) + " (" + a.Trim() + "), now " + F(now, "0.0").PadLeft(6) + " (" + b.Trim() + ")");
            }

        }

        private static void Same(Device device)
        {
            var sum = new SameSum();
            var dice = new Random(5);
            _say("== the reading of now against the reading as it was in c493ca6, the same things asked of both in one shader");
            Build();
            Light(0);
            SendSky(device);
            LightLattice.Release();
            _ground = null;
            Vector3D camera = Base.At(48, 10, 90);
            // (WS_LIGHT_SAME_WHY=stop with WS_LIGHT_SAME_CAMERA=x,y,z in the base's parts: only the first state, seen from there, and why lines are or are not spared.)
            string from = Environment.GetEnvironmentVariable("WS_LIGHT_SAME_CAMERA");
            if (from != null)
            {
                double[] at = from.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                camera = Base.At(at[0], at[1], at[2]) + new Vector3D(0.0, 1.75, 0.0);
                string to = Environment.GetEnvironmentVariable("WS_LIGHT_SAME_TO");
                if (to != null)
                {
                    at = to.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                    SameTo = Vector3D.Normalize(Base.At(at[0], at[1], at[2]) - camera);
                }
            }

            // From nothing: not ready, fading in, worked out.
            SameAfter(device, camera, "first asked", sum, dice, 256);

            if (Environment.GetEnvironmentVariable("WS_LIGHT_SAME_WHY") == "stop")
            {
                Reads(sum);
                SameTo = null;
                return;
            }

            // A pillar is built in the hangar, a pane beside it, a half open thing; and all are taken away again.
            Base.Fill(24, 4, 30, 28, 20, 34, 3, Colour(0.5, 0.5, 0.5));
            SameAfter(device, camera, "a pillar built in the hangar", sum, dice);
            Base.Fill(30, 4, 30, 31, 14, 44, 1, Colour(0.2, 0.2, 0.2));
            Base.Fill(34, 4, 40, 38, 8, 44, 2, Colour(0.3, 0.3, 0.3));
            SameAfter(device, camera, "a pane and a half open thing beside it", sum, dice);
            Base.Fill(24, 4, 30, 38, 20, 44, 0, 0);
            SameAfter(device, camera, "all three taken away", sum, dice);

            // The ship goes from the list, comes back, drives along the base, comes to rest; then creeps where it rests, slower than it is taken to be under way at.
            MatrixD home = Ship.World;
            Ship.Away = true;
            SameAfter(device, camera, "the ship gone from the list", sum, dice, 16);
            Ship.Away = false;
            SameAfter(device, camera, "the ship back", sum, dice, 16);
            Ship.Velocity = (Vector3)Base.Way(15.0, 0.0, 0.0);
            for (int n = 1; n <= 40; n++)
            {
                MatrixD at = home;
                at.Translation += Base.Way(10.0 * n / 40.0, 0.0, 0.0);
                Ship.Place(at);
                Frames(device, camera, 1);
                if (n % 8 == 0)
                    SameAt(device, camera, "the ship driving, frame " + n, sum, dice, 6000);
            }

            Ship.Velocity = Vector3.Zero;
            for (int n = 1; n <= 96; n++)
            {
                Frames(device, camera, 1);
                if (n % 16 == 0)
                    SameAt(device, camera, "the ship stopped, frame " + n, sum, dice, 6000);
            }

            SameAfter(device, camera, "the ship at rest there", sum, dice, 16);
            MatrixD there = Ship.World;
            Ship.Velocity = (Vector3)Base.Way(-0.15, 0.0, 0.0);
            for (int n = 1; n <= 240; n++)
            {
                MatrixD at = there;
                at.Translation += Base.Way(-0.15 * n / 60.0, 0.05 * n / 60.0, 0.0);
                Ship.Place(at);
                Frames(device, camera, 1);
                if (n % 40 == 0)
                    SameAt(device, camera, "the ship creeping at 0.15 m/s, frame " + n, sum, dice, 6000);
            }

            Ship.Velocity = Vector3.Zero;
            SameAfter(device, camera, "the ship still again", sum, dice, 16);

            // The camera goes along: the land's box and its lattices go with it.
            for (int n = 1; n <= 60; n++)
            {
                Vector3D at = camera + new Vector3D(0.5 * n, 0.0, 0.25 * n);
                Frames(device, at, 1);
                if (n % 10 == 0)
                    SameAt(device, at, "the camera going along, frame " + n, sum, dice, 6000);
            }

            camera += new Vector3D(30.0, 0.0, 15.0);
            SameAfter(device, camera, "the camera standing there", sum, dice, 8);

            // In the hangar; high over the base, where the land's box no longer reaches the ground; back down; under a black sky.
            camera = Base.At(30, 9, 30);
            SameAfter(device, camera, "the camera in the hangar", sum, dice, 8);
            camera = Base.At(48, 10, 90) + new Vector3D(0.0, 55.0, 0.0);
            SameAfter(device, camera, "the camera 55 m up", sum, dice, 8);
            camera = Base.At(48, 10, 90);
            SameAfter(device, camera, "the camera down again", sum, dice, 8);
            // The camera has gone on since the grids were placed, as it has in the game while it moves: within what LLClear's say of the blocks allows for, and beyond it.
            Lags = new Vector3D(0.13, 0.02, 0.09);
            SameAfter(device, camera, "the camera 0.16 m on from where the grids were placed", sum, dice, 2);
            Lags = new Vector3D(-0.2, 0.0, 0.13);
            SameAfter(device, camera, "0.24 m on", sum, dice, 2);
            Lags = new Vector3D(0.9, -0.1, 0.5);
            SameAfter(device, camera, "1.03 m on", sum, dice, 2);
            Lags = Vector3D.Zero;
            SameAfter(device, camera, "and none again", sum, dice, 2);
            // The land is laid in other axes, as it is after a kilometre and a half: what its parts are is new to every grid beside it.
            GroundTurn = 0.95;
            GroundFrame = 2;
            SameAfter(device, camera, "the land laid in other axes", sum, dice, 32);
            Light(3);
            SendSky(device);
            SameAfter(device, camera, "a moon without air", sum, dice, 4);
            Ship.Place(home);
            GroundTurn = 0.6;
            GroundFrame = 1;

            _say("   ALL: " + sum.Cases + " things asked, " + (sum.Differ == 0 ? "every answer the same bit for bit" : sum.Differ + " ANSWERS DIFFER, by up to " + F(sum.Most, "0.0e+0") + " of the value"));
            for (int k = 0; k < 5; k++)
                _say("      " + SameKinds[k].PadRight(18) + sum.Kinds[k].ToString().PadLeft(8) + " asked, " + sum.KindDiffer[k] + " differ");
            foreach (string one in sum.Shown)
                _say(one);
            Reads(sum);
            _say("   " + Whys(sum.Why));
            if (sum.Differ != 0 || sum.Cases < 100000)
                _failed = true;
            _sameShader?.Dispose();
            _sameShader = null;
        }
    }
}
