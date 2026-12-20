using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using Vector2 = VRageMath.Vector2;
using Vector3 = VRageMath.Vector3;
using Vector4 = VRageMath.Vector4;

namespace WeatherSurfaces
{
    // Keep one sun direction while the GPU builds a light volume or shadow map
    // over several frames. On a sudden change, discard only the partial result.
    // Allow one restart per result so that a continuous sweep still produces light.
    internal struct CloudSun
    {
        private Vector3 _previous;
        private double _clock;
        private bool _restarted;
        public Vector3 Direction { get; private set; }

        internal static bool ClockJump(double elapsed) => elapsed < 0.0 || elapsed > 600.0;

        // Squared chord for half a degree, as for the far cloud pictures.
        internal static bool Matches(Vector3 a, Vector3 b) => (a - b).LengthSquared() <= 0.000076154f;

        public bool Begin(Vector4 sun, double clock, bool fresh)
        {
            var current = new Vector3(sun.X, sun.Y, sun.Z);
            bool jumped = !Matches(current, _previous) || ClockJump(clock - _clock);
            _previous = current;
            _clock = clock;
            if (!fresh && (!jumped || _restarted)) return false;
            _restarted = !fresh;
            Direction = current;
            return true;
        }
    }

    internal static unsafe partial class Sky
    {
        /// <summary>For the checks: 1 = no pictures of the light on far ground (CloudShade), the shadow is read from the light volume everywhere, as before.</summary>
        public static float TestShadeOff = 0f;

        /// <summary>For the checks: the longest step through low cloud in working the pictures out, metres where the weather is as deep as the stock planet's (0: as set, 120); the shortest is a fifth of it.</summary>
        public static float TestShadeStep = 0f;
    }

    /// <summary>
    /// The cloud's shadow on far ground: for each of the cloud maps' squares but the innermost, a picture as many places across as
    /// the maps of how much sunlight comes down through the cloud at each place (Shaders\CloudShade.hlsl works it out,
    /// Shaders\CloudShadeRead.hlsl reads it for the shadow on the ground, PSShade in Sky.cs). Near the camera the light volume
    /// has the shadow as it always had; further out its cells are wider than a small cloud, and the shadow read from them was a
    /// grey smear, a quarter to two fifths too dark.
    ///
    /// Each picture has a frame of its own on the planet: a middle and two axes, as the cloud maps' squares have, and how far the
    /// wind has carried it since. It is renewed a few rows a frame, one picture after another, with smaller copies for far pixels,
    /// and then shown whole in the place of the last. It is moved to stay under the camera by whole places only, so that one
    /// picture's places lie where the last one's did and nothing shimmers from one to the next.
    ///
    /// Render thread only. An error is the caller's to catch (Faults.cs); Release lets go of everything.
    /// </summary>
    internal static unsafe class CloudShade
    {
        public const int Maps = 4;                  // pictures for the cloud maps' squares 1 to 4 (the innermost is all within reach of the light volume's finest cells)
        private const int First = 1, Texels = 512, Copies = 10, Rows = 64, ReadNumbers = 4 * Maps + 1;

        private struct Frame
        {
            public Vector3 Middle, East, North;     // its middle (a way out from the planet's middle) and its own axes
            public Vector3 Sun;                    // direction used to draw all rows
            public int Began;                      // update at which the first row was drawn
            public Vector2 Drift;                   // how far the wind has carried its places from where they were laid out, metres along its axes
            public float Half, Key;                 // half its width, metres; the radius the light is taken at
            public bool Good;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WorkData
        {
            public Vector4 E, N, C, D, S, Sun;
        }

        private static readonly Frame[] Shown = new Frame[Maps], Work = new Frame[Maps];
        private static readonly Vector4[] Read = new Vector4[ReadNumbers];
        private static Texture2D _shown, _work;
        private static ShaderResourceView _shownView, _workView;
        private static RenderTargetView _workTarget;
        private static PixelShader _ps;
        private static Buffer _read, _workData;
        private static Device _device;
        private static int _working = -1, _row, _turn, _update;
        private static bool _bindingDiscarded;

        // For an offline sequence, count from the first row of the published map, including build latency.
        internal static int PictureAge(int k, out bool usable)
        {
            usable = Read[k].W > 0f;
            return Shown[k].Good ? unchecked(_update - Shown[k].Began) : -1;
        }
        private static CloudSun _sun;
        private static double _clock = double.NaN;

        private static string Text => Sky.NewText + "\n" + ShaderText.Get("CloudShade.hlsl");

        /// <summary>The shaders this draws with, for building ahead of time (Sky.Shaders).</summary>
        internal static void Shaders(List<string[]> into)
        {
            into.Add(new[] { Text, "PSShadeMap", "ps_5_0" });
        }

        /// <summary>
        /// Brings the pictures on by a few rows (all of them if `all`). To be called after the cloud maps are drawn and bound, with the
        /// sky's constants (`data`: as handed to the card), samplers and vertex shader set on `context`. `puff`: the sky's block of noise.
        /// Leaves the target and the viewport changed: the caller sets its own again.
        /// </summary>
        public static void Run(Device device, DeviceContext context, Vector4 planet, Vector4 sun, ShaderResourceView puff, bool all)
        {
            if (!CloudMaps.Ready || Sky.TestShadeOff > 0.5f)
                return;
            using (ConditionsView view = Conditions.Take())
            {
                if (!view.Weather)
                    return;
                if (!ReferenceEquals(device, _device) || _shown == null)
                    Make(device);

                unchecked { _update++; }
                float radius = view.LowGround, big = CloudMaps.Big;
                var foot = Vector3.Normalize(new Vector3(-planet.X, -planet.Y, -planet.Z));

                if (!Advance(view, all))
                {
                    // ShadeFar gives the light volume full weight while scrubbing.
                    PutRead(context, radius, big, sun);
                    return;
                }

                if (all)
                    _working = -1;
                int levels = all ? Maps : 1;
                for (int done = 0; done < levels; done++)
                {
                    if (_sun.Begin(sun, view.Clock, _working < 0))
                    {
                        int k = _working >= 0 ? _working : all ? done : Next(foot, radius);
                        Begin(k, foot, radius, planet.W, view);
                    }
                    int rows = all ? Texels : Rows;
                    Draw(context, puff, radius, big, _row, Math.Min(rows, Texels - _row));
                    _row += rows;
                    if (_row >= Texels)
                        Finish(context);
                }

                PutRead(context, radius, big, sun);
            }
        }

        // The wind carries every picture, including the one being drawn. A clock
        // discontinuity invalidates both sets. During repeated jumps there is no
        // point drawing the first 64 rows over and over. Resume on the first
        // steady frame, or immediately if the caller builds whole maps at once.
        private static bool Advance(ConditionsView view, bool all)
        {
            double since = double.IsNaN(_clock) ? 0.0 : view.Clock - _clock;
            _clock = view.Clock;
            if (CloudSun.ClockJump(since))
            {
                Array.Clear(Shown, 0, Maps);
                Array.Clear(Work, 0, Maps);
                _working = -1;
                return all;
            }
            for (int k = 0; k < Maps; k++)
            {
                Carry(ref Shown[k], view, (float)since);
                Carry(ref Work[k], view, (float)since);
            }
            return true;
        }

        // Which picture is renewed next: one that is not there or has fallen behind the camera first, else each in its turn.
        private static int Next(Vector3 foot, float radius)
        {
            int worst = -1;
            float most = 0.2f;
            for (int k = 0; k < Maps; k++)
            {
                float half = CloudMaps.Half * (1 << (First + k)), off = Shown[k].Good && Shown[k].Half == half ? Behind(Shown[k], foot, radius) / half : 9f;
                if (off > most)
                {
                    most = off;
                    worst = k;
                }
            }

            if (worst >= 0)
                return worst;
            _turn = (_turn + 1) % Maps;
            return _turn;
        }

        // How far the camera's foot is from the middle of what a picture covers, metres along its axes (the greater of the two).
        private static float Behind(Frame f, Vector3 foot, float radius)
        {
            float e = Vector3.Dot(foot, f.East) * radius - f.Drift.X, n = Vector3.Dot(foot, f.North) * radius - f.Drift.Y;
            return Vector3.Dot(foot, f.Middle) <= 0f ? float.MaxValue : Math.Max(Math.Abs(e), Math.Abs(n));
        }

        private static void Carry(ref Frame f, ConditionsView view, float since)
        {
            if (!f.Good || since <= 0f)
                return;
            Condition air = view.At(f.Middle);
            Vector3 wind = Conditions.Along(f.Middle, air.WindE, air.WindN);
            f.Drift += new Vector2(Vector3.Dot(wind, f.East), Vector3.Dot(wind, f.North)) * since;
        }

        // A picture begun: laid out where the last one of that square was, moved by whole places to be centred under the camera.
        private static void Begin(int k, Vector3 foot, float radius, float key, ConditionsView view)
        {
            float half = CloudMaps.Half * (1 << (First + k)), texel = 2f * half / Texels;
            Frame f = Shown[k];
            if (!f.Good || f.Half != half || Vector3.Dot(foot, f.Middle) < 0.5f)
            {
                f.Middle = foot;
                f.East = Conditions.East(foot);
                f.North = Vector3.Cross(f.East, foot);
                f.Drift = Vector2.Zero;
            }

            // (Its places over the camera's foot: the frame's own offset moves by whole places. Then its middle is put there too, and the offset given back, also by whole places.)
            float e = Vector3.Dot(foot, f.East) * radius, n = Vector3.Dot(foot, f.North) * radius;
            f.Drift += new Vector2((float)Math.Round((e - f.Drift.X) / texel), (float)Math.Round((n - f.Drift.Y) / texel)) * texel;
            var by = new Vector2((float)Math.Round(f.Drift.X / texel), (float)Math.Round(f.Drift.Y / texel)) * texel;
            if (by.LengthSquared() > 0f)
            {
                float be = by.X / radius, bn = by.Y / radius;
                Vector3 middle = Vector3.Normalize(f.Middle * (float)Math.Sqrt(Math.Max(1f - be * be - bn * bn, 0f)) + f.East * be + f.North * bn);
                f.East = Vector3.Normalize(f.East - middle * Vector3.Dot(f.East, middle));
                f.North = Vector3.Cross(f.East, middle);
                f.Middle = middle;
                f.Drift -= by;
            }

            f.Half = half;
            f.Key = key;
            f.Sun = _sun.Direction;
            f.Began = _update;
            f.Good = true;
            Work[k] = f;
            _working = k;
            _row = 0;
        }

        private static void Draw(DeviceContext context, ShaderResourceView puff, float radius, float big, int from, int rows)
        {
            Frame f = Work[_working];
            var data = new WorkData
            {
                Sun = new Vector4(f.Sun, 0f),
                E = new Vector4(f.East, f.Half),
                N = new Vector4(f.North, 2f * f.Half / Texels),
                C = new Vector4(f.Middle, f.Key),
                D = new Vector4(f.Drift.X, f.Drift.Y, radius, Texels),
                // (Steps through low cloud of 12 to 60 m where the weather is as deep as the stock planet's; at most 64 looks at it and 4 at the high sheet. With steps
                // twice as long the shadow from 40 km up came out 5 % too dark, with steps half as long 3 % too light, against the truth worked out from 1,024 looks.)
                S = Sky.TestShadeStep > 0f ? new Vector4(0.2f * Sky.TestShadeStep * big, Sky.TestShadeStep * big, 400f, 4f) : new Vector4(12f * big, 60f * big, 64f, 4f),
            };
            context.UpdateSubresource(ref data, _workData);
            context.PixelShader.SetConstantBuffer(9, _workData);
            context.PixelShader.SetShaderResource(2, puff);
            context.PixelShader.SetShaderResource(67, null);
            context.OutputMerger.SetBlendState(null);
            context.OutputMerger.SetTargets((DepthStencilView)null, _workTarget);
            context.Rasterizer.SetViewport(0, from, Texels, rows);
            context.PixelShader.Set(_ps);
            context.Draw(3, 0);
            context.OutputMerger.SetTargets((DepthStencilView)null, (RenderTargetView)null);
        }

        // The picture is whole: its smaller copies made, and it is shown in the place of the last of its square.
        private static void Finish(DeviceContext context)
        {
            context.GenerateMips(_workView);
            for (int m = 0; m < Copies; m++)
                context.CopySubresourceRegion(_work, m, null, _shown, _working * Copies + m);
            Shown[_working] = Work[_working];
            Work[_working].Good = false;
            _working = -1;
        }

        private static void PutRead(DeviceContext context, float radius, float big, Vector4 sun)
        {
            for (int k = 0; k < Maps; k++)
            {
                Frame f = Shown[k];
                Read[k] = new Vector4(f.East, 0f);
                Read[Maps + k] = new Vector4(f.North, 2f * f.Half / Texels);
                Read[2 * Maps + k] = new Vector4(f.Middle, f.Key);
                Read[3 * Maps + k] = new Vector4(f.Drift.X, f.Drift.Y, radius, Copies - 1);
            }

            // (It takes over from the light volume between 4 and 6 km from under the camera where the weather is as deep as the stock planet's: the volume's cells are some hundred metres wide there.)
            Read[4 * Maps] = new Vector4(4000f * big, 6000f * big, 0f, 0f);
            Visibility(context, sun, true);
        }

        private static void Visibility(DeviceContext context, Vector4 sun, bool upload)
        {
            var current = new Vector3(sun.X, sun.Y, sun.Z);
            bool any = false;
            for (int k = 0; k < Maps; k++)
            {
                Frame f = Shown[k];
                float half = f.Good && CloudSun.Matches(f.Sun, current) ? f.Half : 0f;
                any |= half > 0f;
                upload |= Read[k].W != half;
                Read[k].W = half;
            }
            Read[4 * Maps].Z = any ? 1f : 0f;
            if (upload || _bindingDiscarded)
            {
                fixed (Vector4* p = Read)
                    context.UpdateSubresource(new DataBox((IntPtr)p), _read);
                _bindingDiscarded = false;
            }
        }

        // A discarded deferred list never uploaded its change to Read.
        internal static void BindingDiscarded() => _bindingDiscarded = true;

        // The directional pass can see a newer sun than the last cloud draw.
        // Recheck each scale at consumption, keeping its rows and refresh order.
        internal static void BindForSun(DeviceContext context, Vector4 sun)
        {
            if (_read == null)
                return;
            Visibility(context, sun, false);
            Bind(context.PixelShader);
        }

        /// <summary>Puts the pictures where PSShade reads them. Whatever is bound when there are none says so (shadeK.z = 0).</summary>
        public static void Bind(PixelShaderStage stage)
        {
            if (_read == null)
                return;
            stage.SetConstantBuffer(8, _read);
            stage.SetShaderResource(67, _shownView);
        }

        public static void Unbind(PixelShaderStage stage)
        {
            stage.SetConstantBuffer(8, null);
            stage.SetShaderResource(67, null);
        }

        // ---- making and letting go --------------------------------------------------------------------------------------

        private static void Make(Device device)
        {
            Release();
            _device = device;
            try
            {
                var wanted = new List<string[]>();
                Shaders(wanted);
                string failed = ShaderBin.CompileEach(wanted);
                if (failed != null)
                    throw new InvalidOperationException("the shadow on far ground: " + failed);
                using (ShaderBin.Built built = ShaderBin.Compile(Text, "PSShadeMap", "ps_5_0"))
                    _ps = new PixelShader(device, built.Bytecode);
                _shown = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                {
                    Width = Texels, Height = Texels, ArraySize = Maps, MipLevels = Copies, Format = Format.R16_Float, SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                }), "CloudShade.shown");
                _shownView = new ShaderResourceView(device, _shown);
                _work = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                {
                    Width = Texels, Height = Texels, ArraySize = 1, MipLevels = Copies, Format = Format.R16_Float, SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget, OptionFlags = ResourceOptionFlags.GenerateMipMaps,
                }), "CloudShade.work");
                _workView = new ShaderResourceView(device, _work);
                _workTarget = new RenderTargetView(device, _work, new RenderTargetViewDescription
                {
                    Format = Format.R16_Float, Dimension = RenderTargetViewDimension.Texture2D, Texture2D = { MipSlice = 0 },
                });
                _read = GpuMemory.Made(new Buffer(device, 16 * ReadNumbers, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "CloudShade.read");
                _workData = GpuMemory.Made(new Buffer(device, sizeof(WorkData), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "CloudShade.workData");
            }
            catch
            {
                Release();
                throw;
            }
        }

        private static void Dispose<T>(ref T what) where T : class, IDisposable
        {
            what?.Dispose();
            what = null;
        }

        public static void Release()
        {
            Array.Clear(Shown, 0, Maps);
            Array.Clear(Work, 0, Maps);
            Array.Clear(Read, 0, Read.Length);
            _working = -1;
            _update = 0;
            _bindingDiscarded = false;
            _row = 0;
            _clock = double.NaN;
            Dispose(ref _workTarget); Dispose(ref _workView); Dispose(ref _work);
            Dispose(ref _shownView); Dispose(ref _shown);
            Dispose(ref _ps); Dispose(ref _read); Dispose(ref _workData);
            _device = null;
        }
    }
}
