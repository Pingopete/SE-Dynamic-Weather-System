using System;
using System.Globalization;
using System.Runtime.InteropServices;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;
using Vector3 = VRageMath.Vector3;
using Vector4 = VRageMath.Vector4;

namespace WeatherSurfaces
{
    /// <summary>
    /// For pictures drawn outside the game only (Sky.Picture with TestBench at 1): ground and a ship to stand in for the game's own, lit as the game lights them
    /// with the plugin in it: by the sun at its angle, with the colour it has at that place (SunTintAt), and by the plugin's own small picture of the sky's light.
    /// So a picture of evening has its ground, its ship and its air in one light, as it will be seen. Never called in the game.
    /// </summary>
    internal static unsafe partial class Sky
    {
        /// <summary>For the checks: 1 = pictures have a ground that is lit, and a ship (TestBenchShip 0: no ship). TestBenchSky: how strong the sky's light on them is, as the slider Sky light reaches. TestBenchShare 1: the sky's light on ground far off is by its own place's sun.</summary>
        public static float TestBench = 0f, TestBenchShip = 1f, TestBenchSky = 0.0198f, TestBenchShare = 1f;
        internal static string LightBenchSaid = "";
        private static Vector3[] _shipSize = { new Vector3(22f, 4f, 5f), new Vector3(4f, 3f, 3.5f), new Vector3(8f, 2.6f, 2.6f), new Vector3(8f, 2.6f, 2.6f), new Vector3(1f, 7f, 3f) };
        private static Vector3[] _shipAt = { Vector3.Zero, new Vector3(10f, 6f, 0f), new Vector3(-12f, 1f, 8f), new Vector3(-12f, 1f, -8f), new Vector3(-18f, 8f, 0f) };
        private static float[] _shipWay;        // for each pixel of the ship: which way it looks (three numbers) and how white it is

        private static void BenchShip(float[] depths, int wide, int tall, float lensX, float lensY, Vector3 right, Vector3 up, Vector3 forward, Vector3 out_)
        {
            _shipWay = new float[wide * tall * 4];
            if (TestBenchShip < 0.5f) return;
            Vector3 top = Math.Abs(Vector3.Dot(forward, out_)) > 0.9f ? up : out_, flat = Vector3.Normalize(forward - top * Vector3.Dot(forward, top)), side = Vector3.Cross(flat, top);
            Vector3 x = Vector3.Normalize(side * 0.9f + flat * 0.45f), y = top, z = Vector3.Cross(x, y);
            float off = 150f; Vector3 mid = forward * off + right * (off * lensX * 0.52f) - up * (off * lensY * 0.58f); float size = lensX / 0.9f * 0.75f;
            for (int j = tall / 2; j < tall; j++)
                for (int i = wide / 2; i < wide; i++)
                {
                    Vector3 line = right * (((i + 0.5f) / wide * 2f - 1f) * lensX) + up * ((1f - (j + 0.5f) / tall * 2f) * lensY) + forward;
                    Vector3 o = -mid / size, oo = new Vector3(Vector3.Dot(o, x), Vector3.Dot(o, y), Vector3.Dot(o, z)), d = new Vector3(Vector3.Dot(line, x), Vector3.Dot(line, y), Vector3.Dot(line, z)) / size;
                    float best = 1e9f, white = 0f; Vector3 way = Vector3.Zero;
                    for (int n = 0; n < _shipSize.Length; n++)
                    {
                        float near = -1e9f, far = 1e9f; Vector3 q = oo - _shipAt[n]; Vector3 face = Vector3.Zero;
                        for (int a = 0; a < 3; a++)
                        {
                            float oa = a == 0 ? q.X : a == 1 ? q.Y : q.Z, da = a == 0 ? d.X : a == 1 ? d.Y : d.Z, s = a == 0 ? _shipSize[n].X : a == 1 ? _shipSize[n].Y : _shipSize[n].Z;
                            if (Math.Abs(da) < 1e-9f) da = 1e-9f;
                            float t0 = (-s - oa) / da, t1 = (s - oa) / da; if (t0 > t1) { float t = t0; t0 = t1; t1 = t; }
                            if (t0 > near) { near = t0; face = (a == 0 ? x : a == 1 ? y : z) * -Math.Sign(da); }
                            far = Math.Min(far, t1);
                        }
                        if (near < far && near > 0f && near < best) { best = near; way = face; white = 0.35f; }
                    }
                    {
                        Vector3 q = oo - new Vector3(8f, 17f, 0f); float a = d.LengthSquared(), b = Vector3.Dot(q, d), c = q.LengthSquared() - 36f, k = b * b - a * c;
                        if (k > 0f) { float t = (-b - (float)Math.Sqrt(k)) / a; if (t > 0f && t < best) { best = t; Vector3 w = Vector3.Normalize(q + d * t); way = x * w.X + y * w.Y + z * w.Z; white = 0.8f; } }
                    }
                    if (best < 1e8f) { int n = i + j * wide; depths[n] = 1f / best; _shipWay[n * 4] = way.X; _shipWay[n * 4 + 1] = way.Y; _shipWay[n * 4 + 2] = way.Z; _shipWay[n * 4 + 3] = white; }
                }
        }

        // The light on a white surface facing each way (8 by 4), as PSProbe and PSGather give it in the game, all of it (the plugin's slider at 1).
        private static float[] BenchLight(Device device, DeviceContext context, Vector3 middle, float low, float depth)
        {
            Target(device, 128, 64, Format.R32G32B32A32_Float, out Texture2D probeTex, out RenderTargetView probeTarget, out ShaderResourceView probeView);
            Target(device, 8, 8, Format.R32G32B32A32_Float, out Texture2D lightTex, out RenderTargetView lightTarget, out ShaderResourceView lightView);
            Constants around = _testData;
            around.TuneC = new Vector4(_testData.TuneC.X, _testData.TuneC.Y, _testData.TuneC.Z, 0f);
            around.Falls3 = new Vector4(_testData.Falls3.X, _testData.Falls3.Y, TestBenchSky, 0f);
            bool bare = Planets.Now.Bare != null;
            float high = middle.Length(), most = low + 1500f * Resolved.Now.Planet.AirDepth;
            if (high > most && !bare)
            {
                Vector3 m = middle / high * most;
                around.Planet = new Vector4(m, _testData.Planet.W);
                FromHere(ref around, -(Vector3D)m);
                around.Falls4 = new Vector4(m - middle, 0f);
            }
            BodiesSet(device, context, -(Vector3D)middle, bare ? 0f : 1f);
            around.FarOff.Z = 0f;
            context.UpdateSubresource(ref around, _constants);
            context.OutputMerger.SetBlendState(null);
            context.PixelShader.SetShaderResource(0, _mapView); context.PixelShader.SetShaderResource(9, _liftView); context.PixelShader.SetShaderResource(26, _keptView);
            context.PixelShader.SetShaderResource(27, _nearView); context.PixelShader.SetShaderResource(2, _puffView); context.PixelShader.SetShaderResource(10, _blueView);
            context.OutputMerger.SetRenderTargets(probeTarget); context.Rasterizer.SetViewport(0, 0, 128, 64); context.PixelShader.Set(_probeShader); context.Draw(3, 0);
            context.OutputMerger.SetRenderTargets(lightTarget); context.Rasterizer.SetViewport(0, 0, 8, 8); context.PixelShader.Set(_gatherShader);
            context.PixelShader.SetShaderResource(14, probeView); context.Draw(3, 0); context.PixelShader.SetShaderResource(14, null);
            context.OutputMerger.SetRenderTargets((RenderTargetView)null);
            Texture2DDescription d = lightTex.Description; d.Usage = ResourceUsage.Staging; d.BindFlags = BindFlags.None; d.CpuAccessFlags = CpuAccessFlags.Read;
            var all = new float[8 * 8 * 4];
            using (var staged = new Texture2D(device, d))
            {
                context.CopyResource(lightTex, staged);
                DataBox got = context.MapSubresource(staged, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                for (int y = 0; y < 8; y++) Marshal.Copy(got.DataPointer + y * got.RowPitch, all, y * 32, 32);
                context.UnmapSubresource(staged, 0);
            }
            { Vector3 u = BenchLightAt(all, Vector3.Normalize(-middle)), d1 = BenchLightAt(all, Vector3.Normalize(middle)); LightBenchSaid += string.Format(CultureInfo.InvariantCulture, "\r\ngathered from the sky as drawn (a white sheet in the sun 1, all of it): looking up {0:0.0000} {1:0.0000} {2:0.0000}, looking down {3:0.0000} {4:0.0000} {5:0.0000}", u.X / 0.8f, u.Y / 0.8f, u.Z / 0.8f, d1.X / 0.8f, d1.Y / 0.8f, d1.Z / 0.8f); }
            probeView.Dispose(); probeTarget.Dispose(); probeTex.Dispose(); lightView.Dispose(); lightTarget.Dispose(); lightTex.Dispose();
            context.UpdateSubresource(ref _testData, _constants);
            return all;
        }

        private static Vector3 BenchLightAt(float[] all, Vector3 n)
        {
            float u = (float)(Math.Atan2(n.Z, n.X) / (2.0 * Math.PI) + 0.5) * 8f - 0.5f, v = MathHelper.Clamp((float)(0.5 - Math.Asin(MathHelper.Clamp(n.Y, -1f, 1f)) / Math.PI) * 4f - 0.5f, 0f, 3f);
            int x = (int)Math.Floor(u), y = Math.Min((int)v, 2); float fx = u - x, fy = v - y;
            Func<int, int, Vector3> at = (i, j) => { int k = (((i % 8) + 8) % 8 + j * 8) * 4; return new Vector3(all[k], all[k + 1], all[k + 2]); };
            return Vector3.Lerp(Vector3.Lerp(at(x, y), at(x + 1, y), fx), Vector3.Lerp(at(x, y + 1), at(x + 1, y + 1), fx), fy);
        }

        private static Vector3 BallSeen(Vector3 look, Vector3 sun)
        {
            if (TestBall <= 0f)
                return Vector3.Zero;
            var way = new Vector3(_testBall.X, _testBall.Y, _testBall.Z);
            double off = Math.Acos(MathHelper.Clamp(Vector3.Dot(look, way), -1f, 1f)), half = TestBall * Math.PI / 180.0;
            if (off >= half)
                return Vector3.Zero;
            float s = (float)(Math.Sin(off) / Math.Sin(half));
            Vector3 side = look - way * Vector3.Dot(look, way), outward = (side.Length() > 1e-6f ? Vector3.Normalize(side) * s : Vector3.Zero) - way * (float)Math.Sqrt(Math.Max(1f - s * s, 0f));
            return (TestBallOrange > 0.5f ? new Vector3(0.45f, 0.15f, 0.045f) : new Vector3(0.36f, 0.35f, 0.33f)) * Math.Max(Vector3.Dot(outward, sun), 0f);
        }

        private static float BenchDaylight(double s) { double t = MathHelper.Clamp((s + 0.14) / 0.36, 0.0, 1.0); return (float)(t * t * (3.0 - 2.0 * t)); }

        /// <summary>What the game would have drawn of ground and ship before our air and cloud go over it: four floats a pixel.</summary>
        private static float[] BenchPaint(float[] probe, float[] depths, float[] shade, int wide, int tall, float lensX, float lensY, Vector3 right, Vector3 up, Vector3 forward, Vector3 middle, float low, float depth, Vector3 sun)
        {
            var to = new float[wide * tall * 4];
            var night = new Vector4[8];
            for (int k = 0; k < 8; k++)
                night[k] = new Vector4(probe[(56 + k) * 4], probe[(56 + k) * 4 + 1], probe[(56 + k) * 4 + 2], probe[(56 + k) * 4 + 3]);
            Vector3 gives = Planets.Now.Sky.Air.SunAt(1f) * 0.8f, upHere = Vector3.Normalize(-middle);
            float high = middle.Length(), most = low + 1500f * Resolved.Now.Planet.AirDepth;
            Vector3D probeAt = -(Vector3D)middle * (Math.Min(high, most) / high);
            RecCopy table = LightCopy;
            Vector3 probeSky = table != null ? RecLightAt(table, probeAt, low, depth, sun, 2) : Vector3.One;
            System.Threading.Tasks.Parallel.For(0, tall, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 }, j =>
            {
                for (int i = 0; i < wide; i++)
                {
                    int n = i + j * wide; to[n * 4 + 3] = 1f;
                    if (depths[n] <= 0f)
                    {
                        // (The planets and moons themselves, as the game draws them: lit balls.)
                        Vector3 look = Vector3.Normalize(right * (((i + 0.5f) / wide * 2f - 1f) * lensX) + up * ((1f - (j + 0.5f) / tall * 2f) * lensY) + forward);
                        Vector3 ball = BallSeen(look, sun) * gives;
                        to[n * 4] = ball.X; to[n * 4 + 1] = ball.Y; to[n * 4 + 2] = ball.Z;
                        continue;
                    }

                    Vector3 p = (right * (((i + 0.5f) / wide * 2f - 1f) * lensX) + up * ((1f - (j + 0.5f) / tall * 2f) * lensY) + forward) / depths[n];
                    Vector3D q = (Vector3D)p - (Vector3D)middle; Vector3 outward = (Vector3)(q / q.Length());
                    bool ship = _shipWay != null && _shipWay[n * 4 + 3] > 0f;
                    Vector3 way = ship ? new Vector3(_shipWay[n * 4], _shipWay[n * 4 + 1], _shipWay[n * 4 + 2]) : outward, white = ship ? new Vector3(_shipWay[n * 4 + 3]) : new Vector3(0.17f, 0.16f, 0.12f);
                    // (Hills face the way they slope: told from the two pixels beside this one.)
                    if (!ship && TestTerrain > 1.5f && i + 1 < wide && j > 0 && depths[n + 1] > 0f && depths[n - wide] > 0f)
                    {
                        Vector3 p1 = (right * (((i + 1.5f) / wide * 2f - 1f) * lensX) + up * ((1f - (j + 0.5f) / tall * 2f) * lensY) + forward) / depths[n + 1], p2 = (right * (((i + 0.5f) / wide * 2f - 1f) * lensX) + up * ((1f - (j - 0.5f) / tall * 2f) * lensY) + forward) / depths[n - wide];
                        Vector3 slope = Vector3.Cross(p1 - p, p2 - p);
                        if (slope.Length() > 1e-6f && Math.Abs(depths[n + 1] / depths[n] - 1f) < 0.1f && Math.Abs(depths[n - wide] / depths[n] - 1f) < 0.1f)
                            way = Vector3.Normalize(slope) * (Vector3.Dot(slope, outward) < 0f ? -1f : 1f);
                    }

                    Vector3 s = SunTintAt(q, low, sun);
                    float noon = Math.Max(Vector3.Dot(way, sun), 0f) * (shade != null && !ship ? shade[n] : 1f);
                    Vector3 share;
                    if (table != null && TestBenchShare > 0.5f) { Vector3 here = RecLightAt(table, q, low, depth, sun, 2); share = new Vector3(here.X / Math.Max(probeSky.X, 1e-7f), here.Y / Math.Max(probeSky.Y, 1e-7f), here.Z / Math.Max(probeSky.Z, 1e-7f)); share = Vector3.Min(share, new Vector3(30f)); }
                    else share = new Vector3(Math.Min((BenchDaylight(Vector3D.Dot(q / q.Length(), (Vector3D)sun)) + 0.02f) / (BenchDaylight(Vector3.Dot(upHere, sun)) + 0.02f), 3f));
                    Vector3 sky = BenchLightAt(probe, way) * share;
                    float level = table != null ? Vector3.Dot(RecLightAt(table, outward * low, low, depth, sun, 2), new Vector3(0.2126f, 0.7152f, 0.0722f)) : 1f;
                    Vector3 lit = white * (s * gives * noon + sky + NightOn(night, way, outward, level));
                    to[n * 4] = lit.X; to[n * 4 + 1] = lit.Y; to[n * 4 + 2] = lit.Z;
                }
            });
            return to;
        }
    }
}
