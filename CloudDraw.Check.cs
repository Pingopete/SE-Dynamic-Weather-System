using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;

namespace WeatherSurfaces
{
    /// <summary>
    /// tools/cloud-draw-check.ps1: the contract's Ends and Over in C# (CloudDraw.Contract.cs, doubles) against the same in HLSL (Shaders/CloudDraw.hlsl, floats on
    /// the card's software stand-in), over 1,000 lines on planets of 10, 60, 1,000 and 6,371 km, from inside the cloud to 1,000 km up, moving and at rest.
    /// Owner: the joiner. Never run in the game.
    /// </summary>
    internal static class CloudDrawCheck
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Asked { public Vector4 Dir; public Vector4 Ts; }        // the line (xyz), distance for FarAll (w), and four distances to take Over at

        [StructLayout(LayoutKind.Sequential)]
        private struct Told { public Vector4 Ends; public Vector4 Over; }

        private const string Program = @"
//@CloudShape.hlsl
//@CloudDraw.hlsl
struct Asked { float4 dir; float4 ts; };
struct Told { float4 ends; float4 over; };
StructuredBuffer<Asked> Lines : register(t0);
RWStructuredBuffer<Told> Answers : register(u0);
[numthreads(64, 1, 1)]
void CSCheck(uint3 id : SV_DispatchThreadID)
{
    Asked a = Lines[id.x];
    float2 e = Ends(normalize(a.dir.xyz));
    Told t;
    t.ends = float4(e, FarAll(a.dir.w), 0.0);
    t.over = float4(Over(a.ts.x, e), Over(a.ts.y, e), Over(a.ts.z, e), Over(a.ts.w, e));
    Answers[id.x] = t;
}
";

        /// <summary>Runs the check; the last line says CLOUD DRAW CHECK PASSED or FAILED.</summary>
        public static string[] Run()
        {
            var said = new List<string>();
            var inv = CultureInfo.InvariantCulture;
            string text = Program.Replace("//@CloudShape.hlsl", ShaderText.Get("CloudShape.hlsl")).Replace("//@CloudDraw.hlsl", ShaderText.Get("CloudDraw.hlsl"));
            var random = new Random(20261216);
            double worstEnds = 0, worstOver = 0, worstFade = 0;
            float[] scales = { 0.25f, 0.5f, 1f, 1.5f, 2f };
            int lines = 0, wrong = 0;
            using (var turn = new System.Threading.Mutex(false, "WeatherSurfacesCard"))
            {
                // (That turn is for programs that draw in software. On the card itself the turn is card.ps1's.)
                bool software = Sky.TestHardware <= 0.5f;
                if (software)
                    turn.WaitOne();
                try
                {
                    using (var device = new Device(Sky.TestHardware > 0.5f ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None, FeatureLevel.Level_11_0))
                    using (ShaderBin.Built built = ShaderBin.Compile(text, "CSCheck", "cs_5_0"))
                    using (var shader = new ComputeShader(device, built.Bytecode))
                    {
                        DeviceContext c = device.ImmediateContext;
                        foreach (double planetKm in new[] { 10.0, 60.0, 1000.0, 6371.0 })
                        {
                            for (int set = 0; set < 5; set++)
                            {
                                // One camera and its motion for 50 lines: from inside the cloud to 1,000 km up; at rest, at 100 and 300 m/s; once at a fixed distance, once with the map off.
                                double low = planetKm * 1000.0, depth = 5700.0 * Math.Min(1.0, planetKm / 60.0) + 2000.0, rb = low + 0.2 * depth;
                                double[] ups = { 0.5 * depth, 2.0 * depth, 9000.0, 34000.0, 1000000.0 };
                                double height = ups[set];
                                Vector3D camera = new Vector3D(0.3, 0.9, 0.2);
                                camera = Vector3D.Normalize(camera) * (low + height);
                                Vector3D speed = set == 0 ? Vector3D.Zero : Vector3D.Normalize(new Vector3D(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5)) * (set % 2 == 0 ? 300.0 : 100.0);
                                double pace = 0.25 + 0.75 * random.NextDouble(), rate = set == 3 ? 4.0 : 1.0, w = 2.0 * Math.Tan(Math.PI / 6.0) / 1434.0, slide = set == 4 ? 2.0 : 1.0;
                                double fixedM = set == 2 && planetKm == 60.0 ? 5000.0 : 0.0;
                                bool mapOn = !(set == 1 && planetKm == 10.0);
                                Vector3D went = speed * pace, toMiddle = -camera;
                                double h = camera.Length() - rb, growth = 3.0 * pace * rate;
                                var k = new DrawConstants
                                {
                                    CutWent = new Vector4((Vector3)went, (float)growth),
                                    CutBall = new Vector4((Vector3)toMiddle, (float)h),
                                    CutMore = new Vector4((float)rb, (float)w, (float)slide, (float)fixedM),
                                    CutUse = new Vector4(0.15f, 0.22f, mapOn ? 1f : 0f, 0f),
                                    DrawGrid = new Vector4(173f, 91f, 16f, 1f),
                                };

                                var nest = new Vector4[CloudMaps.NestNumbers];
                                nest[1].X = (float)depth;
                                CloudMaps.PackFade(nest, CloudMaps.FarFade((float)low, scales[set]));
                                var asked = new Asked[64];
                                var dirs = new Vector3D[50];
                                var ts = new double[50, 4];
                                Vector3D down = Vector3D.Normalize(-camera);
                                for (int n = 0; n < 64; n++)
                                {
                                    if (n >= 50)
                                    {
                                        asked[n] = new Asked { Dir = new Vector4(0f, 0f, 1f, 0f), Ts = new Vector4(1f) };
                                        continue;
                                    }

                                    // Lines spread over the whole sphere, with many near the horizon and straight down.
                                    Vector3D d = Vector3D.Normalize(new Vector3D(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5));
                                    if (n % 3 == 0)
                                        d = Vector3D.Normalize(d - down * Vector3D.Dot(d, down) + down * (0.2 * random.NextDouble() - 0.05));
                                    if (n % 7 == 0)
                                        d = Vector3D.Normalize(down + d * 0.1);
                                    // (The line as the card gets it: made a float, and the C# side takes that same float line.)
                                    var f = new Vector3((float)d.X, (float)d.Y, (float)d.Z);
                                    d = Vector3D.Normalize(new Vector3D(f.X, f.Y, f.Z));
                                    dirs[n] = d;
                                    Vector2D e = DrawContract.Ends(d, went, growth, toMiddle, h, rb, w, slide, fixedM, mapOn);
                                    double s3 = e.X > 0 ? 1.0 / e.X : 1000.0, s1 = e.Y > 0 ? 1.0 / e.Y : 3000.0;
                                    // (Where S3 and S1 are one, at the ball, the share steps there: it is taken a little either side, not on the step itself.)
                                    double[] at = s1 - s3 > 1e-3 * s3 ? new[] { 0.7 * s3, s3 + 0.3 * (s1 - s3), s3 + 0.7 * (s1 - s3), 1.4 * s1 } : new[] { 0.7 * s3, 0.98 * s3, 1.02 * s1, 1.4 * s1 };
                                    for (int m = 0; m < 4; m++) ts[n, m] = (float)at[m];
                                    float away = (float)(n * 0.05 * low * scales[set]);
                                    asked[n] = new Asked { Dir = new Vector4(f, away), Ts = new Vector4((float)at[0], (float)at[1], (float)at[2], (float)at[3]) };
                                }

                                Told[] told = Dispatch(device, c, shader, k, nest, asked);
                                for (int n = 0; n < 50; n++)
                                {
                                    Vector2D e = DrawContract.Ends(dirs[n], went, growth, toMiddle, h, rb, w, slide, fixedM, mapOn);
                                    // The maximum is an off position. Test it past the former full fade too (up to 4.9 radii).
                                    double stock = set == 4 ? 0.0 : DrawContract.SmoothStep(0.016, 0.036, 0.0018 * (n * 0.05 * 60000.0) / 5700.0);
                                    worstFade = Math.Max(worstFade, Math.Abs(told[n].Ends.Z - stock));
                                    // How far apart S is by the two, as a share of S (S3 and S1 alike).
                                    double off = 0;
                                    if (e.X > 0 || told[n].Ends.X > 0)
                                        off = Math.Max(Math.Abs(told[n].Ends.X / e.X - 1.0), Math.Abs(told[n].Ends.Y / e.Y - 1.0));
                                    double offOver = 0;
                                    float[] o = { told[n].Over.X, told[n].Over.Y, told[n].Over.Z, told[n].Over.W };
                                    for (int m = 0; m < 4; m++)
                                        offOver = Math.Max(offOver, Math.Abs(o[m] - DrawContract.Over(ts[n, m], e)));
                                    if (double.IsNaN(off) || double.IsNaN(offOver) || off > 1e-4 || offOver > 1e-3)
                                    {
                                        wrong++;
                                        if (wrong <= 8)
                                            said.Add(string.Format(inv, "  off: planet {0} km, {1:0} m up, line {2}: S3 {3:0.0} m by C#, {4:0.0} by the card; S1 {5:0.0}, {6:0.0}; Over off by {7:0.00000}",
                                                planetKm, height, n, 1.0 / e.X, 1.0 / told[n].Ends.X, 1.0 / e.Y, 1.0 / told[n].Ends.Y, offOver));
                                    }

                                    if (!double.IsNaN(off)) worstEnds = Math.Max(worstEnds, off);
                                    if (!double.IsNaN(offOver)) worstOver = Math.Max(worstOver, offOver);
                                    lines++;
                                }
                            }
                        }
                    }
                }
                finally
                {
                    if (software)
                        turn.ReleaseMutex();
                }
            }

            said.Add(string.Format(inv, "{0} lines on planets of 10, 60, 1,000 and 6,371 km: S off by {1:0.0e0} of itself at the most (bar 1e-4), Over by {2:0.0e0} (bar 1e-3); {3} over a bar",
                lines, worstEnds, worstOver, wrong));
            said.Add(string.Format(inv, "Flat far cloud on four radii at 0.25, 0.5, 1, 1.5 and Off, greatest fade error {0:0.0e0} (bar 1e-5)", worstFade));
            bool edges = CheckEdges();
            said.Add("Cloud edges follow Detail for near rays and draw scale and build-up for classic rendering: " + (edges ? "ok" : "FAILED"));
            bool looks = CheckLooks();
            said.Add("Legacy ice presets, independent cirrus, crown and anvil controls, bare cloud switch: " + (looks ? "ok" : "FAILED"));
            bool sun = CheckSun();
            said.Add("One sun per light volume or shadow map, bounded restart on sun and clock jumps: " + (sun ? "ok" : "FAILED"));
            said.Add(wrong == 0 && lines >= 1000 && worstFade <= 1e-5 && edges && looks && sun ? "CLOUD DRAW CHECK PASSED" : "CLOUD DRAW CHECK FAILED");
            return said.ToArray();
        }

        private static Vector4[] PackedLooks()
        {
            Resolved.Fresh();
            var packed = new Vector4[CloudMaps.NestNumbers];
            CloudLooks.Put(packed, 22, CellRule.StockDepth);
            CloudLooks.PutHigh(packed, 45, 1f);
            CloudLooks.PutUnder(packed, 48);
            return packed;
        }

        private static bool CheckLooks()
        {
            string prior = Settings.Snapshot();
            try
            {
                const string old = "wxEdges=1\nwxEdgeIceSize=0.5\nwxEdgeIceStrength=0.75\nwxEdgeIceSoft=2\nwxEdgeIceLong=1.5";
                Settings.Restore(old);
                Vector4[] a = PackedLooks();
                if (a[45] != a[46] || a[45] != new Vector4(1200, 300, 0.75f, 10500)
                    || a[25].X != 1200 || a[47].X != 2 || a[47].Y != 2) return false;

                // Explicit keys win on either side of the old keys. A new
                // snapshot must restore exactly after loading an old preset.
                Settings.Restore("wxEdgeCrownSize=2\nwxEdgeAnvilSize=3\n" + old + "\nwxEdgeAnvilSoft=1");
                string saved = Settings.Snapshot();
                Settings.Restore(old);
                Settings.Restore(saved);
                Vector4[] b = PackedLooks();
                if (b[25].X != 4800 || b[45].X != 1200 || b[46].X != 7200 || b[47].Y != 1) return false;
                foreach (int k in CloudLooks.MenuOrder)
                {
                    if (k != CloudLooks.Crown && k != CloudLooks.Cirrus && k != CloudLooks.Anvil) continue;
                    for (int j = 0; j < CloudLooks.Sliders; j++)
                    {
                        if (!CloudLooks.Has(k, j)) continue;
                        float value = CloudLooks.Set[k][j];
                        CloudLooks.Set[k][j] = 0.35f;
                        Vector4[] changed = PackedLooks();
                        CloudLooks.Set[k][j] = value;
                        bool moved = false;
                        for (int i = 0; i < changed.Length; i++)
                        {
                            if (changed[i] == b[i]) continue;
                            if (k == CloudLooks.Crown ? (i != 25 && i != 30 && i != 35 && i != 54) :
                                (i != (k == CloudLooks.Cirrus ? 45 : 46) && i != 47)) return false;
                            moved = true;
                        }
                        if (!moved || (k == CloudLooks.Cirrus && changed[47].Y != b[47].Y)
                            || (k == CloudLooks.Anvil && changed[47].X != b[47].X)) return false;
                    }
                }
                Settings.Restore("wxEdges=0");
                Vector4[] bare = PackedLooks();
                return bare[45] == bare[46] && bare[45] == new Vector4(2400, 600, 1, 7000);
            }
            finally
            {
                Settings.Restore(prior);
                Resolved.Fresh();
            }
        }

        private static bool CheckSun()
        {
            // A slow sweep can invalidate an old map even when the individual
            // steps are small. Check the limit against the captured direction.
            Vector3 held = new Vector3(0f, 1f, 0f);
            if (!CloudSun.Matches(held, new Vector3(0.008f, 0.999968f, 0f))
                || CloudSun.Matches(held, new Vector3(0.009f, 0.9999595f, 0f))) return false;
            foreach (int steps in new[] { 8, 64 })
            {
                var build = new CloudSun();
                Vector4 high = new Vector4(0f, 1f, 0f, 0f), low = new Vector4(1f, 0f, 0f, 0f);
                if (!build.Begin(high, 10, true)) return false;
                // Ordinary motion and drift don't turn rays part way through a build.
                for (int n = 1; n < steps / 2; n++)
                    if (build.Begin(new Vector4(0.0001f * n, 1f, 0f, n), 10 + n, false)
                        || build.Direction != new Vector3(0f, 1f, 0f)) return false;
                if (!build.Begin(low, 50, false)) return false;
                for (int n = 1; n < steps; n++)
                    if (build.Begin(n % 2 == 0 ? low : high, 50 + n, false)
                        || build.Direction != new Vector3(1f, 0f, 0f)) return false;
                if (!build.Begin(high, 120, true) || !build.Begin(high, 100, false)) return false;
                if (!build.Begin(high, 100, true) || !build.Begin(high, 701, false)) return false;
                if (!build.Begin(high, 701, true) || build.Begin(high, 701, false)) return false;
            }
            return true;
        }

        private static bool CheckEdges()
        {
            foreach (int width in new[] { 1920, 2736, 3840 })
            foreach (int scale in new[] { 1, 4, 8 })
            foreach (int frames in new[] { 1, 4, 128 })
            foreach (float detail in new[] { 0f, 0.25f, 1f, 4f })
            {
                var shift = new Vector4(0f, 0f, 1f / (width / scale), 0f);
                var real = new Vector4(scale, 0f, 0f, 1f / frames);
                CloudLooks.SeenBy(0.5f, width, detail, shift, real);
                double pixels = detail == 0f ? scale / Math.Sqrt(Math.Min(frames, scale * scale))
                    : detail == 0.25f ? 16 : detail == 1f ? 8 : 4;
                if (!(Math.Abs(CloudLooks.Cell * width - pixels) < 0.00001))
                    return false;
            }
            return true;
        }

        private static Told[] Dispatch(Device device, DeviceContext c, ComputeShader shader, DrawConstants k, Vector4[] nest, Asked[] asked)
        {
            int n = asked.Length;
            using (var numbers = new Buffer(device, Marshal.SizeOf(typeof(DrawConstants)), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0))
            using (var shape = Buffer.Create<Vector4>(device, BindFlags.ConstantBuffer, nest))
            using (var lines = Buffer.Create(device, BindFlags.ShaderResource, asked, 0, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 32))
            using (var answers = new Buffer(device, new BufferDescription(n * 32, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 32)))
            using (var read = new Buffer(device, new BufferDescription(n * 32, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.None, 0)))
            using (var linesSee = new ShaderResourceView(device, lines))
            using (var answersTo = new UnorderedAccessView(device, answers))
            {
                c.UpdateSubresource(ref k, numbers);
                c.ComputeShader.Set(shader);
                c.ComputeShader.SetConstantBuffer(5, shape);
                c.ComputeShader.SetConstantBuffer(8, numbers);
                c.ComputeShader.SetShaderResource(0, linesSee);
                c.ComputeShader.SetUnorderedAccessView(0, answersTo);
                c.Dispatch((n + 63) / 64, 1, 1);
                c.ComputeShader.SetUnorderedAccessView(0, null);
                c.ComputeShader.SetShaderResource(0, null);
                c.ComputeShader.SetConstantBuffer(5, null);
                c.CopyResource(answers, read);
                var told = new Told[n];
                SharpDX.DataBox box = c.MapSubresource(read, 0, MapMode.Read, MapFlags.None);
                try
                {
                    for (int i = 0; i < n; i++)
                        told[i] = Marshal.PtrToStructure<Told>(box.DataPointer + i * 32);
                }
                finally
                {
                    c.UnmapSubresource(read, 0);
                }

                return told;
            }
        }
    }
}
