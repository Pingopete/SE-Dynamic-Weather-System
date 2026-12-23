using System;
using System.Collections.Generic;
using System.Diagnostics;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// The edge of puddles, the wet ground round them and the wind on them (Shaders\PuddleShore.hlsli, where it is told how): the numbers a frame hands its shaders for that, and the one small
    /// picture they read, 512 by 512 with its smaller sizes, 1.3 MB on the card, made here once and only when one of the three settings is first on. The wind's small waves are moved here:
    /// how far each layer of them has gone is added up by the wind there is where the camera is, and for each grid by the air that goes past it, in the grid's own frame.
    /// </summary>
    internal static unsafe class PuddleShore
    {
        internal const int Vectors = 23;            // ws_shore, ws_shoreAt[8], ws_shoreGone[8], ws_shoreWind[2], ws_shoreGust[4]
        internal const int Slot = 88;
        internal const int Side = 512;
        private const float WaveRange = 3.5f;       // WS_WAVE_RANGE
        private const double Round = 256.0;         // the ground's places are counted in, metres (Resolved.Now is not asked: the game's frame numbers have it)

        // As in the shader: how wide each layer is laid, metres, and how it is turned; and for the small waves how fast they go, metres a second for each root of a metre a second of wind.
        private static readonly double[] Wide = { 1.65, 4.4, 0.9, 1.34 };
        private static readonly Vector2D[] Turn = { new Vector2D(0.9191, 0.3939), new Vector2D(-0.6374, 0.7705), new Vector2D(1.0, 0.0), new Vector2D(-0.4472, 0.8944) };
        private const double Fast = 0.085, Slow = 0.055;

        private sealed class Gone
        {
            public Vector4 Far;         // rounds of each layer, u and v, 0 to 1
            public float Wind;          // how rough, eased
            public long Seen;
        }

        // Gusts: how much rougher or smoother than in the steady wind the water is at 4 by 4 places round the camera, so many metres apart (WS_SHORE_GUSTS).
        private const double Apart = 20.0;
        private static readonly float[] Gust = new float[16];
        private static bool _gusty;

        private static readonly Dictionary<long, Gone> Things = new Dictionary<long, Gone>();
        private static readonly Vector3[] Ground = new Vector3[8];
        private static Vector3 _up;
        private static long _last, _frames;
        private static Texture2D _picture;
        private static ShaderResourceView _view;
        private static SamplerState _sampler;
        private static bool _failed;

        /// <summary>For looking at: 0 as it is, 2 the surface's own unevenness alone, 3 ours alone.</summary>
        internal static float TestShows;

        /// <summary>For the checks that have no card at hand here: filled as if the picture were there.</summary>
        internal static bool TestFills;

        internal static ShaderResourceView View => _view;

        private static bool On
        {
            get
            {
                Resolved use = Resolved.Now;
                return use.Puddles > 0.001f && (use.PuddleEdge > 0f || use.PuddleMargin > 0f || use.WindRipples > 0f);
            }
        }

        /// <summary>How steep the small waves are in a wind of so many metres a second (the middle of it, as a tangent). None below about 1 m/s; a fresh wind makes some four times what a light one does.</summary>
        internal static float Rough(float wind)
        {
            float over = MathHelper.Clamp((wind - 0.8f) / 14f, 0f, 1.4f);
            return 0.044f * (float)Math.Pow(over, 0.8);
        }

        /// <summary>Two directions that are level where `up` is up, any two.</summary>
        internal static void Level(Vector3 up, out Vector3 s, out Vector3 t)
        {
            s = Vector3.Normalize(Vector3.Cross(up, Math.Abs(up.X) < 0.7f ? Vector3.UnitX : Vector3.UnitZ));
            t = Vector3.Cross(up, s);
        }

        // How the four layers lie on ground whose up is this: along each side of a layer, rounds to the metre in the world. Whole rounds to the 256 m the shader counts places in, or there would be a seam
        // every 256 m; that puts them out by less than a hundredth.
        internal static void Lay(Vector3 up, Vector3[] into)
        {
            Level(up, out Vector3 s, out Vector3 t);
            for (int n = 0; n < 4; n++)
            {
                Vector3D u = (Vector3D)s * Turn[n].X + (Vector3D)t * Turn[n].Y, v = (Vector3D)t * Turn[n].X - (Vector3D)s * Turn[n].Y;
                into[n * 2] = Whole(u / Wide[n]);
                into[n * 2 + 1] = Whole(v / Wide[n]);
            }
        }

        private static Vector3 Whole(Vector3D rounds) => (Vector3)(new Vector3D(Math.Round(rounds.X * Round), Math.Round(rounds.Y * Round), Math.Round(rounds.Z * Round)) / Round);

        private static float Part(double x) => (float)(x - Math.Floor(x));

        // (`calm`: what makes the steady wind of the gusty one; how rough the gusts make it, place by place, is Blow's.)
        // The waves of one thing go on: `along` and `across` are the wind along the two directions its places are given in, m/s. (Waves this small go with the root of the wind and slower by far than it.)
        private static void Goes(Gone one, double along, double across, float seconds, float calm)
        {
            double wind = Math.Sqrt(along * along + across * across), by = wind > 0.01 ? seconds / Math.Sqrt(wind) : 0.0;
            double a = along * by * Fast / Wide[2], b = across * by * Fast / Wide[2];
            one.Far.X = Part(one.Far.X + a * Turn[2].X + b * Turn[2].Y);
            one.Far.Y = Part(one.Far.Y - a * Turn[2].Y + b * Turn[2].X);
            // (The second layer goes slower and somewhat aside, so that the two slide through each other and no wave keeps its shape.)
            double c = (along * 0.94 - across * 0.34) * by * Slow / Wide[3], d = (across * 0.94 + along * 0.34) * by * Slow / Wide[3];
            one.Far.Z = Part(one.Far.Z + c * Turn[3].X + d * Turn[3].Y);
            one.Far.W = Part(one.Far.W - c * Turn[3].Y + d * Turn[3].X);
            float want = Rough((float)wind * calm);
            one.Wind += (want - one.Wind) * (one.Seen == 0 ? 1f : 1f - (float)Math.Exp(-seconds / 1.8f));
            one.Seen = _frames;
        }

        private static Gone Of(long id)
        {
            if (!Things.TryGetValue(id, out Gone one))
                Things[id] = one = new Gone();
            return one;
        }

        /// <summary>Once a frame, with all else that the surfaces' shaders are handed (ShelterFeed.Fill).</summary>
        internal static void Fill(float* f, Scene.Frame frame)
        {
            long now = Stopwatch.GetTimestamp();
            float seconds = _last == 0 ? 0f : (float)Math.Min((now - _last) / (double)Stopwatch.Frequency, 0.1);
            _last = now;
            if (!On)
                return;
            Vector3D drift = Gusts.Travel(out _, out float strength);
            Fill(f, frame, WeatherState.Held ? 0f : seconds, WeatherState.Up, WeatherState.Air, ShelterFeed.CameraNow - drift, strength, Gusts.Here);
        }

        // `air` is the wind at the camera, the gust there in it; `set` where the camera is in the gusty air, `strength` how gusty that is, `here` the gust at the camera.
        private static void Blow(float* f, Vector3 air, Vector3D set, float strength, float here, float seconds)
        {
            if (strength <= 0f)
            {
                _gusty = false;
                for (int n = 0; n < 16; n++)
                    f[n] = 1f;
                return;
            }

            float steady = air.Length() / Gusts.Speed(1f, here, strength), plain = Math.Max(Rough(steady), 1e-4f), ease = _gusty ? 1f - (float)Math.Exp(-seconds / 0.25f) : 1f;
            _gusty = true;
            Level(_up, out Vector3 s, out Vector3 t);
            for (int n = 0; n < 16; n++)
            {
                float signal = Gusts.Signal(Gusts.Wrapped(set + (Vector3D)s * ((n % 4 - 1.5) * Apart) + (Vector3D)t * ((n / 4 - 1.5) * Apart), Gusts.Wrap));
                Gust[n] += (Rough(Gusts.Speed(steady, signal, strength)) / plain - Gust[n]) * ease;
                f[n] = Gust[n];
            }
        }

        internal static void Fill(float* f, Scene.Frame frame, float seconds, Vector3 up, Vector3 air, Vector3D set = default, float gusty = 0f, float here = 0f)
        {
            Resolved use = Resolved.Now;
            f[0] = use.PuddleEdge;
            f[1] = use.PuddleMargin;
            f[2] = use.WindRipples;
            // (Until the picture is there, which is made when it is first to be bound, the settings do nothing.)
            f[3] = _view == null && !TestFills ? 0f : TestShows > 0f ? TestShows : 1f;

            // (Laid anew only when up has gone far from what it was laid for, some way round the planet: the pattern is another one then.)
            if (Vector3.Dot(up, _up) < 0.9f)
            {
                _up = Vector3.Normalize(up);
                Lay(_up, Ground);
            }

            _frames++;
            bool waves = use.WindRipples > 0f;
            Gone ground = Of(0);
            if (waves)
            {
                Level(_up, out Vector3 s, out Vector3 t);
                Goes(ground, Vector3.Dot(air, s), Vector3.Dot(air, t), seconds, 1f / Gusts.Speed(1f, here, gusty));
            }

            Blow(f + 76, waves ? air : Vector3.Zero, set, waves ? gusty : 0f, here, seconds);
            for (int n = 0; n < 8; n++)
            {
                f[4 + n * 4] = Ground[n].X;
                f[5 + n * 4] = Ground[n].Y;
                f[6 + n * 4] = Ground[n].Z;
            }

            f[7] = ground.Wind;
            f[4 + 4 * 4 + 3] = ground.Far.X;
            f[4 + 5 * 4 + 3] = ground.Far.Y;
            f[4 + 6 * 4 + 3] = ground.Far.Z;
            f[4 + 7 * 4 + 3] = ground.Far.W;
            float calm = 1f / Gusts.Speed(1f, here, gusty);
            for (int i = 0; waves && i < frame.Count && i < 8; i++)
            {
                ref Scene.Entry entry = ref frame.Entries[i];
                Vector3 high = Vector3.Abs(entry.UpLocal), wind = entry.AirLocal / WeatherState.AirScale;
                Gone one = Of(entry.Id == 0 ? -1 - i : entry.Id);
                // (The same two of the grid's axes as the shader takes, WS_ShoreLies.)
                if (high.Y >= Math.Max(high.X, high.Z)) Goes(one, wind.X, wind.Z, seconds, calm);
                else if (high.X >= high.Z) Goes(one, wind.Y, wind.Z, seconds, calm);
                else Goes(one, wind.X, wind.Y, seconds, calm);
                float* g = f + 36 + i * 4;
                g[0] = one.Far.X;
                g[1] = one.Far.Y;
                g[2] = one.Far.Z;
                g[3] = one.Far.W;
                f[68 + i] = one.Wind;
            }

            if (Things.Count > 64)
            {
                var old = new List<long>();
                foreach (KeyValuePair<long, Gone> one in Things)
                    if (_frames - one.Value.Seen > 600)
                        old.Add(one.Key);
                foreach (long id in old)
                    Things.Remove(id);
            }
        }

        internal static void Bind(PixelShaderStage stage)
        {
            if (_view == null && !_failed && On)
                Make();
            if (_view == null)
                return;
            stage.SetShaderResource(Slot, _view);
            // (The sampler is the one the drops' pictures are read by. It is there only once they have been.)
            if (DropSim.Sampler == null)
                stage.SetSampler(DropSim.SamplerSlot, _sampler);
        }

        private static readonly object Making = new object();

        private static void Make()
        {
            lock (Making)
            {
                if (_view != null || _failed)
                    return;
                try
                {
                    if (!(_drawn is byte[] drawn))
                    {
                        // (Worked out beside the game, a tenth of a second or so; nothing of it shows till it is done.)
                        if (_drawn == null)
                        {
                            _drawn = Making;
                            System.Threading.ThreadPool.QueueUserWorkItem(_ => { try { _drawn = Drawn(); } catch (Exception ex) { _failed = true; Plugin.Log("The picture for puddle edges could not be made: " + ex.Message); } });
                        }
                        return;
                    }

                    Make(ShelterFeed.CurrentDevice(), drawn);
                    _drawn = null;
                }
                catch (Exception ex)
                {
                    _failed = true;
                    Plugin.Log("The picture for puddle edges could not be made: " + ex.Message);
                }
            }
        }

        private static volatile object _drawn;

        internal static void Make(Device device, byte[] drawn)
        {
            int sizes = 1;
            while (Side >> sizes > 0)
                sizes++;
            var boxes = new SharpDX.DataBox[sizes];
            fixed (byte* p = drawn)
            {
                byte* at = p;
                for (int n = 0; n < sizes; n++)
                {
                    int side = Side >> n;
                    boxes[n] = new SharpDX.DataBox((IntPtr)at, side * 4, 0);
                    at += side * side * 4;
                }

                _picture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                {
                    Width = Side, Height = Side, ArraySize = 1, MipLevels = sizes, Format = Format.R8G8B8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource,
                }, boxes), "PuddleShore.picture");
            }

            _sampler = new SamplerState(device, new SamplerStateDescription
            {
                Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Wrap, AddressV = TextureAddressMode.Wrap, AddressW = TextureAddressMode.Wrap, MaximumLod = float.MaxValue,
            });
            _view = new ShaderResourceView(device, _picture);
        }

        internal static void Release()
        {
            ShaderResourceView view = _view;
            Texture2D picture = _picture;
            SamplerState sampler = _sampler;
            _view = null;
            _picture = null;
            _sampler = null;
            try { view?.Dispose(); } catch { }
            try { picture?.Dispose(); } catch { }
            try { sampler?.Dispose(); } catch { }
        }

        internal static SamplerState Sampler => _sampler;

        /// <summary>For the check: as if no wind had blown yet.</summary>
        internal static void Forget() => Things.Clear();

        // ---- the picture ----------------------------------------------------------------------------------------------------

        private static float Chance(int x, int y, int salt)
        {
            uint h = (uint)x * 374761393u + (uint)y * 668265263u + (uint)salt * 2246822519u;
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            h *= 2654435769u;
            return ((h ^ (h >> 15)) & 0xffffff) / 16777215f;
        }

        // Smooth noise by directions of chance, `many` cells across the picture and the same again beyond its edge.
        private static float Noise(float u, float v, int many, int salt)
        {
            float x = u * many, y = v * many;
            int i = (int)Math.Floor(x), j = (int)Math.Floor(y);
            float fx = x - i, fy = y - j, wx = fx * fx * fx * (fx * (fx * 6 - 15) + 10), wy = fy * fy * fy * (fy * (fy * 6 - 15) + 10);
            float At(int a, int b, float dx, float dy)
            {
                double way = Chance((((i + a) % many) + many) % many, (((j + b) % many) + many) % many, salt) * Math.PI * 2.0;
                return (float)Math.Cos(way) * dx + (float)Math.Sin(way) * dy;
            }

            float top = At(0, 0, fx, fy) + (At(1, 0, fx - 1, fy) - At(0, 0, fx, fy)) * wx, low = At(0, 1, fx, fy - 1) + (At(1, 1, fx - 1, fy - 1) - At(0, 1, fx, fy - 1)) * wx;
            return top + (low - top) * wy;
        }

        // Lumps on lumps, pushed about by wider ones so that they are not all of a kind; some of them creased, as trodden earth is.
        private static float[] Lumps(int first, int salt, float creased)
        {
            var h = new float[Side * Side];
            System.Threading.Tasks.Parallel.For(0, Side, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 }, y =>
            {
                for (int x = 0; x < Side; x++)
                {
                    float u = (x + 0.5f) / Side, v = (y + 0.5f) / Side;
                    float du = 0.5f / first * Noise(u, v, first, salt + 71), dv = 0.5f / first * Noise(u, v, first, salt + 72);
                    float sum = 0f, by = 1f;
                    int many = first;
                    for (int n = 0; n < 5; n++, many = (int)(many * 1.93f) + 1, by *= 0.56f)
                    {
                        float one = Noise(u + du, v + dv, many, salt + n);
                        sum += by * (one * (1f - creased) + (0.24f - Math.Abs(one)) * creased);
                    }

                    h[y * Side + x] = sum;
                }
            });
            // Every height as often as every other: how much of the ground lies under a given height is then known.
            var order = new int[h.Length];
            var key = (float[])h.Clone();
            for (int n = 0; n < order.Length; n++)
                order[n] = n;
            Array.Sort(key, order);
            for (int n = 0; n < order.Length; n++)
                h[order[n]] = (n + 0.5f) / order.Length;
            return h;
        }

        // The picture and all its smaller sizes, one after another.
        internal static byte[] Drawn()
        {
            float[] coarse = Lumps(5, 100, 0.45f), fine = Lumps(11, 200, 0.2f);
            // The small waves: some ninety plain ones of 3 to 14 cm (on the first layer's 0.9 m), every way at random; what is kept is how the sum of them leans, one = the middle of it.
            const int waves = 90;
            var kx = new int[waves];
            var ky = new int[waves];
            var phase = new double[waves];
            var steep = new double[waves];
            double all = 0.0;
            for (int n = 0; n < waves; n++)
            {
                double k = 6.5 * Math.Pow(30.0 / 6.5, Math.Pow((n + 0.5) / waves, 1.25)), way = Chance(n, 1, 7) * Math.PI * 2.0;
                kx[n] = (int)Math.Round(Math.Cos(way) * k);
                ky[n] = (int)Math.Round(Math.Sin(way) * k);
                phase[n] = Chance(n, 2, 7) * Math.PI * 2.0;
                steep[n] = Math.Pow(k, -0.55);
                all += steep[n] * steep[n] * 0.5;
            }

            double scale = 1.0 / Math.Sqrt(all * 0.5);
            var lean = new Vector2[Side * Side];
            System.Threading.Tasks.Parallel.For(0, Side, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 }, y =>
            {
                for (int x = 0; x < Side; x++)
                {
                    double u = 0.0, v = 0.0;
                    for (int n = 0; n < waves; n++)
                    {
                        double k = Math.Sqrt(kx[n] * kx[n] + ky[n] * ky[n]), c = Math.Cos((kx[n] * (x + 0.5) + ky[n] * (y + 0.5)) * (Math.PI * 2.0 / Side) + phase[n]) * steep[n] / k;
                        u += kx[n] * c;
                        v += ky[n] * c;
                    }

                    lean[y * Side + x] = new Vector2((float)(u * scale), (float)(v * scale));
                }
            });
            var held = new Vector4[Side * Side];
            for (int n = 0; n < held.Length; n++)
                held[n] = new Vector4(coarse[n], fine[n], lean[n].X / WaveRange * 0.5f + 0.5f, lean[n].Y / WaveRange * 0.5f + 0.5f);
            int total = 0;
            for (int side = Side; side > 0; side >>= 1)
                total += side * side * 4;
            var into = new byte[total];
            int to = 0;
            for (int side = Side; side > 0; side >>= 1)
            {
                for (int n = 0; n < side * side; n++)
                {
                    into[to++] = Byte(held[n].X);
                    into[to++] = Byte(held[n].Y);
                    into[to++] = Byte(held[n].Z);
                    into[to++] = Byte(held[n].W);
                }

                if (side == 1)
                    break;
                int half = side / 2;
                var less = new Vector4[half * half];
                for (int y = 0; y < half; y++)
                    for (int x = 0; x < half; x++)
                        less[y * half + x] = (held[2 * y * side + 2 * x] + held[2 * y * side + 2 * x + 1] + held[(2 * y + 1) * side + 2 * x] + held[(2 * y + 1) * side + 2 * x + 1]) * 0.25f;
                held = less;
            }

            return into;
        }

        private static byte Byte(float x) => (byte)(MathHelper.Clamp(x, 0f, 1f) * 255f + 0.5f);
    }
}
