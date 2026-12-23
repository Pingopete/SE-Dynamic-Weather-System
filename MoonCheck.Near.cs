using System;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    internal static partial class MoonCheck
    {
        /// <summary>
        /// Where the sun reaches in the air close by, as our cloud, rain and air ask it (VolumeSun in Sky.cs), against the truth: a roof in the sun, the game's own shadow maps of it (laid out by the game's
        /// code), and thousands of places behind the roof and beside it. Looked at from along the sun and across it. (moon-check.ps1 -What near, on the processor.)
        /// </summary>
        private static unsafe void Near()
        {
            const string ask = @"
StructuredBuffer<float4> Asked : register(t50);
RWStructuredBuffer<float> Told : register(u0);
[numthreads(64, 1, 1)] void CSSunCheck(uint3 id : SV_DispatchThreadID) { Told[id.x] = VolumeSun(Asked[id.x].xyz, false); }";
            const double low = 60000;
            const int many = 64 * 512;
            using (var device = new Device(Sky.TestHardware > 0.5f ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            using (ShaderBin.Built built = ShaderBin.Compile(Sky.NewText + ask, "CSSunCheck", "cs_5_0"))
            using (var shader = new ComputeShader(device, built.Bytecode))
            using (var exact = new SamplerState(device, new SamplerStateDescription { Filter = Filter.MinMagMipPoint, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp, ComparisonFunction = Comparison.Never, MaximumLod = float.MaxValue }))
            using (var asked = new Buffer(device, many * 16, ResourceUsage.Default, BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16))
            using (var askedView = new ShaderResourceView(device, asked))
            using (var told = new Buffer(device, many * 4, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 4))
            using (var toldView = new UnorderedAccessView(device, told))
            using (var read = new Buffer(device, many * 4, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.BufferStructured, 4))
            {
                DeviceContext c = device.ImmediateContext;
                Vector3 up = Vector3.Normalize(new Vector3(0.31f, 0.88f, 0.36f)), side = Vector3.Normalize(Vector3.Cross(up, new Vector3(0.2f, 0.1f, 1f))), ahead = Vector3.Cross(side, up);
                Vector3 sun = Vector3.Normalize(up * 0.8f + ahead * 0.6f), across = Vector3.Cross(sun, side);
                Vector3D camera = (Vector3D)up * (low + 60);
                double worst = 0;
                foreach (double far in new[] { 12.0, 60.0, 300.0 })
                {
                    // A roof square to the sun, so far up its line; as wide as a small house near by, as a base further off.
                    float half = far < 20 ? 3f : far < 100 ? 8f : 25f;
                    Vector3 mid = sun * (float)far;
                    Vector3 a = mid - side * half - across * half, b = mid + side * half - across * half, d = mid + side * half + across * half, e = mid - side * half + across * half;
                    using (var maps = new GameMaps(device, camera, low, way => 0.0, 6, 1, new[] { a, b, d, a, d, e }))
                    {
                        foreach (bool along in new[] { true, false })
                        {
                            Vector3 look = along ? sun : side, top = along ? across : up;
                            for (int f = 0; f < 24; f++)
                            {
                                maps.Step(camera, Vector3.Normalize(Vector3.Cross(look, top)), top, look, 1.24f, 0.7f, sun, null, 0, 0);
                                // (Waited for each time: Windows takes a long queue on the processor's stand-in for a card that hangs.)
                                using (var done = new Query(device, new QueryDescription { Type = QueryType.Event }))
                                {
                                    c.End(done);
                                    while (!c.GetData(done, out int ready) || ready == 0)
                                        System.Threading.Thread.Sleep(1);
                                }
                            }
                            // Places in the air behind the roof and beside it, within half as far again as it is off; none within a hand of the shadow's edge.
                            var any = new Random(7);
                            var places = new Vector4[many];
                            var lit = new bool[many];
                            for (int n = 0; n < many; n++)
                            {
                                double edge = 0.02 * far + 0.15, u, v;
                                do
                                {
                                    u = (any.NextDouble() * 2 - 1) * 2 * half;
                                    v = (any.NextDouble() * 2 - 1) * 2 * half;
                                }
                                while (Math.Abs(Math.Max(Math.Abs(u), Math.Abs(v)) - half) < edge);
                                double w = far * (0.3 + 0.6 * any.NextDouble());
                                places[n] = new Vector4(sun * (float)w + side * (float)u + across * (float)v, 0f);
                                lit[n] = Math.Max(Math.Abs(u), Math.Abs(v)) > half;
                            }

                            c.UpdateSubresource(places, asked);
                            c.ComputeShader.Set(shader);
                            c.ComputeShader.SetConstantBuffer(4, maps.Settings);
                            c.ComputeShader.SetShaderResource(8, maps.View);
                            c.ComputeShader.SetSampler(1, exact);
                            c.ComputeShader.SetShaderResource(50, askedView);
                            c.ComputeShader.SetUnorderedAccessView(0, toldView);
                            c.Dispatch(many / 64, 1, 1);
                            c.ComputeShader.SetShaderResource(8, null);
                            c.CopyResource(told, read);
                            SharpDX.DataBox box = c.MapSubresource(read, 0, MapMode.Read, MapFlags.None);
                            double wrong = 0, through = 0, shaded = 0, dark = 0;
                            for (int n = 0; n < many; n++)
                            {
                                double said = ((float*)box.DataPointer)[n];
                                wrong += Math.Abs(said - (lit[n] ? 1 : 0));
                                if (lit[n]) dark += 1 - said; else { shaded++; through += said; }
                            }

                            c.UnmapSubresource(read, 0);
                            worst = Math.Max(worst, Math.Max(through / shaded, dark / (many - shaded)));
                            Judge(through / shaded < 0.03 && dark / (many - shaded) < 0.03, "a roof of " + N(half * 2) + " m, " + N(far) + " m up the line to the sun, looking " + (along ? "at the sun" : "across it") + ": " + N(100 * through / shaded, "0.0")
                                + " % of the sunlight comes through it, " + N(100 * dark / (many - shaded), "0.0") + " % of the light beside it is lost");
                        }
                    }
                }
            }
        }
    }
}
