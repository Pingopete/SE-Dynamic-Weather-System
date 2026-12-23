using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    internal static partial class WeatherState
    {
        // The small splashes where rain lands on ground, blocks and windows (Splashes.cs): how many for the same rain, 1: every drop close by makes one; 0: none. And how large.
        public static float Splashes = 1f;
        public static float SplashSize = 1f;

        // How bright they are, times what their light comes to; how much of them is there, 0 to 1; and how much they fade the squarer the surface they are on is looked at, 0: not at all (what lies level fades less).
        public static float SplashBright = 1f;
        public static float SplashOpacity = 1f;
        public static float SplashFacing = 1f;

        // How unlike each other they are by chance, in opacity (0: all alike; 1: from hardly there to twice as plain) and in size (0: all alike; 1: as they were made; 2: twice as far from the mean); the mean stays.
        // And how much their number and how plainly they show go with the gusts that pass over the ground (Gusts.cs).
        public static float SplashOpacityVary = 0f;
        public static float SplashSizeVary = 1f;
        public static float SplashGusts = 1f;
    }

    /// <summary>
    /// Rain hitting what is solid: a small bright splash for each drop that lands close by, on terrain and blocks alike (Shaders\Splashes.hlsl, where how it is arranged is told).
    ///
    /// Each splash is found once, at its birth, on the picture of how far off things are, lit once and tested for shelter once; the card keeps them in a ring for the fifth of a second they
    /// live. The processor hands over a handful of numbers a frame. Nothing is run where no rain falls.
    ///
    /// None land on grass, bushes and trees. What a place is stands in the game's own picture of which way its surfaces look, where this plugin has the grass and the leaves marked for the
    /// light of the sky (ShaderOverride.MarkFoliage): it is read once for a splash, at its birth, and no shader of the game has to be another for it.
    ///
    /// How many there are is how many drops land: the falling drops' own number to a cubic metre (Base drop density, Near drop density, Near drop range, the test control), times how fast they
    /// come down (Drop speed), where it rains and as hard as it rains there.
    /// </summary>
    internal static unsafe partial class Splashes
    {
        private const int SplashBytes = 32;         // (struct Splash in the shader)
        private const int LiesSlot = 78, CutSlot = 79;
        private const int RoomMost = 16384, LooksMost = 8192;

        private const float Life = 0.2f;            // seconds
        private const float Large = 0.042f;         // metres from the middle of a ring to its side
        private const float Reach = 36f;            // metres: as far off as there are any
        private const float Nearest = 1.15f;        // metres: nearer is one's own hands, a tool, the frame of a cockpit

        // So many live at once at the most: as asked for up to the first figure, and from there on ever fewer of what is asked for.
        private const double PlentyAt = 7000.0, PlentyMost = 12000.0;

        private const float GustWave = 0.45f, GustPlain = 0.25f;    // how much a full gust adds to their number and to how plainly they show, with "Splash gust waves" at 1

        private const double Round = 4096.0, Begins = 16.0;     // (the shader's clock goes from the second to so much later, and round again: SPLASH_ROUND)
        private const double MarkEvery = 400.0;                 // metres the camera goes before places are kept from a new mark

        [StructLayout(LayoutKind.Sequential)]
        private struct Frame
        {
            public Vector4 From0, From1, Flow, Reach, Look, Clock;
            public uint Looks, Room, Chance, Mark;
            public fixed uint Grids[8];
            public Vector4 Shows, Gust, Vary;
        }

        /// <summary>What the splashes of a frame go by.</summary>
        internal struct Wanted
        {
            public Vector3D Camera;         // where it is in the world, metres
            public Vector3 Flow;            // how the rain goes through the world, metres a second along its axes
            public float Seconds;           // since the last frame
            public PaneShadow Panes;        // the windows near by and what of the rain reaches them; null: there are none, or it is not known
            public ShaderResourceView Lies, Cut;    // the game's pictures of the surfaces (its GBuffer1 and GBuffer2): what grows is known by them. Null: splashes land on all that is solid
            public Vector3 Foot;            // from the camera to the foot of the sheet of falling rain that it is in, metres along the world's axes (Sky.HereNew.Foot)
            public float Rain, Sheets;      // how hard it rains here but for the gusts, 0 to 1, and how much the gusts make of that rain already on the map that the drops go by (0: that map is not used)
        }

        // The gusts' pattern, -1 to 1, cut into sixteen equal shares of all places: the middle of each on the upper side (the lower is the same below nought). Measured over 400,000 places.
        private static readonly float[] GustShares = { 0.033f, 0.100f, 0.168f, 0.241f, 0.322f, 0.416f, 0.539f, 0.765f };
        // And with the smallest gusts as strong as usual: they stretch it a little.
        private static readonly float[] GustSharesSmall = { 0.038f, 0.115f, 0.194f, 0.276f, 0.364f, 0.463f, 0.592f, 0.849f };

        // How many more fall on the whole for going with the gusts by `wave`. The pattern itself is as often above nought as below it: but the rain is thicker in the gusts already, and where there is more of
        // it to begin with, a share more is more than a share less in the lull. That is taken off again: these waves change where the splashes fall, not how many.
        internal static float GustsBring(float wave, float rain, float sheets)
        {
            if (sheets <= 0f)
                return 1f;
            double all = 0.0, along = 0.0;
            float small = Gusts.SmallShare;
            for (int n = 0; n < 2 * GustShares.Length; n++)
            {
                int at = n % GustShares.Length;
                float gust = small > 0f ? GustShares[at] + (GustSharesSmall[at] - GustShares[at]) * small : GustShares[at];
                if (n >= GustShares.Length)
                    gust = -gust;
                double there = MathHelper.Clamp((MathHelper.Clamp(rain * Math.Max(1f + sheets * gust, 0f), 0f, 1f) - 0.12f) / 0.88f, 0f, 1f), many = there * Math.Sqrt(there);      // (DropsFor in the shader)
                all += many;
                along += many * gust;
            }

            return all > 1e-6 ? 1f + wave * (float)(along / all) : 1f;
        }

        /// <summary>How far the sea's surface is from the middle of the planet the camera is at, metres: what is solid under it is not splashed upon. 0: no sea is known of.</summary>
        internal static float SeaRadius;

        private static Device _device;
        private static ComputeShader _find;
        private static VertexShader _strip;
        private static PixelShader _draw;
        private static Buffer _frame, _count, _ring;
        private static UnorderedAccessView _countInto, _ringInto;
        private static ShaderResourceView _ringView;

        private static readonly Vector3D[] Marks = new Vector3D[2];
        private static int _mark = -1, _room;
        private static uint _chance;
        private static double _clock = Begins;
        private static Frame _last;

        private static readonly Dictionary<string, string> Texts = new Dictionary<string, string>();

        private static string TextOf(string sky)
        {
            lock (Texts)
                return Texts.TryGetValue(sky, out string text) ? text : Texts[sky] = RainDrops.TextOf(sky) + "\n" + ShaderText.Get("Splashes.hlsl");
        }

        /// <summary>Adds these shaders to the list of those to be built.</summary>
        internal static void Shaders(string sky, List<string[]> into)
        {
            into.Add(new[] { TextOf(sky), "CSSplash", "cs_5_0" });
            into.Add(new[] { TextOf(sky), "CSSplashPanes", "cs_5_0" });
            into.Add(new[] { TextOf(sky), "VSSplash", "vs_5_0" });
            into.Add(new[] { TextOf(sky), "PSSplash", "ps_5_0" });
        }

        internal static bool MadeFor(Device device) => _device != null && ReferenceEquals(_device, device) && _draw != null;

        internal static void Create(Device device, string sky)
        {
            Release();
            _device = device;
            using (ShaderBin.Built find = ShaderBin.Compile(TextOf(sky), "CSSplash", "cs_5_0"))
            using (ShaderBin.Built panes = ShaderBin.Compile(TextOf(sky), "CSSplashPanes", "cs_5_0"))
            using (ShaderBin.Built strip = ShaderBin.Compile(TextOf(sky), "VSSplash", "vs_5_0"))
            using (ShaderBin.Built draw = ShaderBin.Compile(TextOf(sky), "PSSplash", "ps_5_0"))
            {
                _find = new ComputeShader(device, find.Bytecode);
                _panes = new ComputeShader(device, panes.Bytecode);
                _strip = new VertexShader(device, strip.Bytecode);
                _draw = new PixelShader(device, draw.Bytecode);
            }
        }

        // (Half a megabyte, for as long as there is rain about.)
        private static void Make(Device device)
        {
            _frame = GpuMemory.Made(new Buffer(device, new BufferDescription(sizeof(Frame), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "Splashes.frame");
            _count = GpuMemory.Made(new Buffer(device, new BufferDescription(16, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferAllowRawViews, 0)), "Splashes.count");
            _countInto = new UnorderedAccessView(device, _count, new UnorderedAccessViewDescription
            {
                Format = Format.R32_Typeless,
                Dimension = UnorderedAccessViewDimension.Buffer,
                Buffer = new UnorderedAccessViewDescription.BufferResource { FirstElement = 0, ElementCount = 4, Flags = UnorderedAccessViewBufferFlags.Raw },
            });
            _ring = GpuMemory.Made(new Buffer(device, new BufferDescription(RoomMost * SplashBytes, ResourceUsage.Default, BindFlags.UnorderedAccess | BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, SplashBytes)), "Splashes.ring");
            _ringInto = new UnorderedAccessView(device, _ring);
            _ringView = new ShaderResourceView(device, _ring);
            PanesMake(device);
        }

        /// <summary>Whether any are to be seen with this rain: 0, none.</summary>
        internal static float Many(in RainDrops.Wanted want)
        {
            // (Where the drops themselves are set to be seen through altogether there are none either; short of that a splash is a splash, however faint the drops are drawn.)
            return want.ShelterView || WeatherState.SplashOpacity <= 0.004f ? 0f : Math.Max(WeatherState.Splashes, 0f) * Math.Max(want.Many, 0f) * MathHelper.Clamp(1f - want.Flakes, 0f, 1f) * MathHelper.Clamp(want.Shown / 0.1f, 0f, 1f);
        }

        /// <summary>
        /// The splashes of this frame found: those born in it. With everything on the compute stage that RainDrops.Find has there, after RainDrops.Begin and Gather of the same frame.
        /// False: there is nothing to be drawn.
        /// </summary>
        internal static bool Find(DeviceContext context, in RainDrops.Wanted want, in Wanted now, FallShadow.State state)
        {
            float many = Many(want);
            if (many <= 0.001f)
                return false;
            if (_ring == null)
            {
                Make(_device);
                _mark = -1;
                context.ClearUnorderedAccessView(_countInto, new SharpDX.Mathematics.Interop.RawInt4(0, 0, 0, 0));
                context.ClearUnorderedAccessView(_ringInto, new SharpDX.Mathematics.Interop.RawInt4(0, 0, 0, 0));
            }

            Frame frame = Filled(many, want, now, state);
            int landed = LandedNow = Lay(now.Panes, state, frame, frame.Clock.Y);
            frame.From0.W = landed;
            bool told = now.Lies != null && now.Cut != null;
            frame.From1.W = told ? 1f : 0f;
            _last = frame;
            context.UpdateSubresource(ref frame, _frame);
            if (frame.Looks == 0)
                return true;
            ComputeShaderStage card = context.ComputeShader;
            RainDrops.Lend(card, true);
            card.SetConstantBuffer(2, _frame);
            card.SetUnorderedAccessView(5, _countInto);
            card.SetUnorderedAccessView(6, _ringInto);
            card.SetShaderResource(LiesSlot, told ? now.Lies : null);
            card.SetShaderResource(CutSlot, told ? now.Cut : null);
            card.Set(_find);
            context.Dispatch(((int)frame.Looks + 63) / 64, 1, 1);
            if (landed > 0)
                PanesRun(context, landed);
            card.SetShaderResource(LiesSlot, null);
            card.SetShaderResource(CutSlot, null);
            card.SetUnorderedAccessView(5, null);
            card.SetUnorderedAccessView(6, null);
            card.SetConstantBuffer(2, null);
            RainDrops.Lend(card, false);
            return true;
        }

        /// <summary>How they thin out with the distance (splashReach in the shader): each drop makes one out to X metres, Y times as many out to Z, and there are none past W. The haze of them (Spray.cs) comes in by the same.</summary>
        internal static Vector4 Reached(in RainDrops.Wanted want)
        {
            double reach = Math.Min(Reach, Math.Max(want.Far, 10f)), full = RainDrops.NearTo;
            return new Vector4((float)full, MathHelper.Clamp(want.Crowd, 1f, 10f), (float)Math.Min(Math.Max(want.Close, full), reach * 0.5), (float)reach);
        }

        private static Frame Filled(float many, in RainDrops.Wanted want, in Wanted now, FallShadow.State state)
        {
            // The two marks in the world that places are kept from: a new one before the camera is so far from the last that a float would tell. Those born by the one before it live on.
            if (_mark < 0)
            {
                Marks[0] = Marks[1] = now.Camera;
                _mark = 0;
            }
            else if (Vector3D.DistanceSquared(Marks[_mark], now.Camera) > MarkEvery * MarkEvery)
            {
                _mark ^= 1;
                Marks[_mark] = now.Camera;
            }

            float seconds = MathHelper.Clamp(now.Seconds, 0f, 0.1f);
            _clock += MathHelper.Clamp(now.Seconds, 0f, 1f);        // (all of it: those that were there when they were last drawn, before a pause in the rain, are over)
            if (_clock >= Begins + Round)
                _clock -= Round;

            // How many land in a second in view, on level ground under somebody who stands on it, and so how many live at once.
            Vector4 reached = Reached(want);
            double drops = RainDrops.Near * many, down = Math.Max(now.Flow.Length(), 0.1f), reach = reached.W, full = reached.X;
            double crowd = reached.Y, close = reached.Z, side = Math.Atan(want.Lens.X);
            double ground = side * (full * full * (1.0 + 2.0 * Math.Log(0.75 * reach / full)) + (crowd * close > full * 1.001 ? 2.0 * crowd * close * close - full * full : 0.0));
            double born = drops * down * Math.Max(ground, 1.0), live = born * Life;
            if (live > PlentyAt)
            {
                double held = PlentyAt + (PlentyMost - PlentyAt) * (1.0 - Math.Exp(-(live - PlentyAt) / (PlentyMost - PlentyAt)));
                drops *= held / live;
                born *= held / live;
                live = held;
            }

            // The gusts: at 1 half as many again in a full gust, and half as many in a full lull; and as they show, a quarter more. In weather with no full gusts, by as much less.
            float gusts = MathHelper.Clamp(WeatherState.SplashGusts, 0f, 2f) * MathHelper.Clamp(Gusts.Strength, 0f, 1f), wave = GustWave * gusts;
            float evens = wave > 0f ? 1f / GustsBring(wave, now.Rain, now.Sheets) : 1f;
            live *= (1f + wave) * evens;        // (room for a gust over all there is in view)

            // (Not made smaller again until it is far too large: whatever lies past the end of it is gone at once.)
            int room = 2048;
            while (room < RoomMost && room < live * 1.8)
                room *= 2;
            if (room > _room || room * 2 < _room)
                _room = room;

            // (Far off a small place of the picture is much ground, and few places are looked at there: so some tens are looked at for each that is born.)
            int looks = seconds <= 0f ? 0 : MathHelper.Clamp((int)(born * seconds * 20.0), 512, LooksMost);
            float thick = MathHelper.Clamp((float)Math.Pow(Math.Max(want.Size, 0.01f) / 1.5f, 0.25), 0.7f, 1.5f);      // (thicker drops, larger splashes, though by far less)
            var frame = new Frame
            {
                From0 = new Vector4((Vector3)(now.Camera - Marks[0]), 0f),
                From1 = new Vector4((Vector3)(now.Camera - Marks[1]), 0f),
                Flow = new Vector4(now.Flow, (float)drops),
                Reach = reached,
                Look = new Vector4(Large * thick * MathHelper.Clamp(WeatherState.SplashSize, 0.05f, 10f), 1f, Life, Nearest),
                Clock = new Vector4((float)_clock, seconds, want.Lens.Y / Math.Max(want.Tall, 1), SeaRadius),
                Looks = (uint)looks,
                Room = (uint)_room,
                Chance = unchecked(++_chance * 2654435769u),
                Mark = (uint)_mark,
                Shows = new Vector4(MathHelper.Clamp(WeatherState.SplashFacing, 0f, 10f), MathHelper.Clamp(WeatherState.SplashOpacity, 0f, 1f), MathHelper.Clamp(WeatherState.SplashBright, 0f, 20f), 0f),
                Gust = new Vector4(now.Foot, wave),
                Vary = new Vector4(MathHelper.Clamp(WeatherState.SplashOpacityVary, 0f, 1f), MathHelper.Clamp(WeatherState.SplashSizeVary, 0f, 2f), evens, GustPlain * gusts),
            };
            for (int n = 0; n < 6 && state != null && n < state.Count; n++)
            {
                // (Its number is of its id, so that it is found again if the grids come in another order. One that stands is part of the world: where a place is on it is known better from the camera
                // than through where the game last said it was.)
                ref FallShadow.Grid grid = ref state.Grids[n];
                uint number = unchecked((uint)((ulong)grid.Id * 0x9E3779B97F4A7C15ul >> 32)) & 0xFFFFF000u | 0x1000u;
                frame.Grids[n] = number | (grid.Velocity.LengthSquared() > 0.09f ? 1u : 0u);
            }

            return frame;
        }

        /// <summary>Drawn, over whatever picture is drawn into, with the sky's constants on the vertex stage and `depth`, how far off things are, on the pixel stage already. `lies`: as in Wanted.</summary>
        internal static void Draw(DeviceContext context, ShaderResourceView depth, ShaderResourceView lies)
        {
            RainDrops.DrawWith(context, _strip, _draw);
            FallShadow.Bind(context.VertexShader);
            context.VertexShader.SetConstantBuffer(2, _frame);
            context.VertexShader.SetShaderResource(1, depth);
            context.VertexShader.SetShaderResource(76, _ringView);
            context.PixelShader.SetShaderResource(LiesSlot, lies);
            context.Draw(_room * 6, 0);
            context.PixelShader.SetShaderResource(LiesSlot, null);
            context.VertexShader.SetShaderResource(76, null);
            context.VertexShader.SetShaderResource(1, null);
            context.VertexShader.SetConstantBuffer(2, null);
            FallShadow.Unbind(context.VertexShader);
            context.OutputMerger.SetBlendState(null);
        }

        /// <summary>Everything of theirs off the stages again, wherever an error stopped them: the falling drops come after them.</summary>
        internal static void Unbind(DeviceContext context)
        {
            ComputeShaderStage card = context.ComputeShader;
            card.SetUnorderedAccessView(5, null);
            card.SetUnorderedAccessView(6, null);
            card.SetShaderResource(77, null);
            card.SetShaderResource(LiesSlot, null);
            card.SetShaderResource(CutSlot, null);
            card.SetConstantBuffer(2, null);
            context.PixelShader.SetShaderResource(LiesSlot, null);
            context.VertexShader.SetShaderResource(76, null);
            context.VertexShader.SetShaderResource(1, null);
            context.VertexShader.SetConstantBuffer(2, null);
            FallShadow.Unbind(context.VertexShader);
            context.OutputMerger.SetBlendState(null);
            context.OutputMerger.SetRenderTargets((RenderTargetView)null);
        }

        /// <summary>One splash as the card has it, for the checks.</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct One
        {
            public Vector3 At;
            public float Born;
            public uint Faces, Light, More, Kind;
        }

        /// <summary>For the checks: all of the ring as it is on the card, the frame's clock, and where the camera is from each of the two marks. (Waits for the card.)</summary>
        internal static One[] Told(Device device, DeviceContext context, out float clock, out Vector3[] from, out int born, out int looks)
        {
            clock = _last.Clock.X;
            from = new[] { new Vector3(_last.From0.X, _last.From0.Y, _last.From0.Z), new Vector3(_last.From1.X, _last.From1.Y, _last.From1.Z) };
            looks = (int)_last.Looks;
            born = 0;
            var all = new One[_ring == null ? 0 : _room];
            if (_ring == null)
                return all;
            using (var read = new Buffer(device, new BufferDescription(RoomMost * SplashBytes, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.None, 0)))
            using (var count = new Buffer(device, new BufferDescription(16, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.None, 0)))
            {
                context.CopyResource(_ring, read);
                context.CopyResource(_count, count);
                SharpDX.DataBox box = context.MapSubresource(read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                for (int n = 0; n < all.Length; n++)
                    all[n] = ((One*)box.DataPointer)[n];
                context.UnmapSubresource(read, 0);
                box = context.MapSubresource(count, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                born = *(int*)box.DataPointer;
                context.UnmapSubresource(count, 0);
            }

            return all;
        }

        /// <summary>For the checks: drawn from now on by another text of Splashes.hlsl; null: by the build's own again.</summary>
        internal static void DrawnBy(Device device, string sky, string text)
        {
            text = RainDrops.TextOf(sky) + "\n" + (text ?? ShaderText.Get("Splashes.hlsl"));
            Drop(ref _strip); Drop(ref _draw);
            using (ShaderBin.Built strip = ShaderBin.Compile(text, "VSSplash", "vs_5_0"))
            using (ShaderBin.Built draw = ShaderBin.Compile(text, "PSSplash", "ps_5_0"))
            {
                _strip = new VertexShader(device, strip.Bytecode);
                _draw = new PixelShader(device, draw.Bytecode);
            }
        }

        internal const float LifeIs = Life;
        internal static bool OnPane(in One one) => (one.Kind & 128) != 0;

        /// <summary>Lets go of the room for them, when it has not rained for some while (with that of the drops).</summary>
        internal static void ReleaseStorage()
        {
            Drop(ref _ringView); Drop(ref _ringInto); Drop(ref _ring);
            Drop(ref _countInto); Drop(ref _count);
            Drop(ref _frame);
            Drop(ref _landsView); Drop(ref _lands);
            _chance = 0;
            PanesReset();
        }

        internal static void Release()
        {
            ReleaseStorage();
            Drop(ref _draw); Drop(ref _strip); Drop(ref _panes); Drop(ref _find);
            _device = null;
        }

        private static void Drop<T>(ref T thing) where T : class, IDisposable
        {
            T old = thing;
            thing = null;
            try { old?.Dispose(); } catch { }
        }
    }

    internal static unsafe partial class Sky
    {
        private static double _splashedAt;

        // The splashes, found and drawn, before the drops that fall in front of them (DropsRun, with everything in place that RainDrops.Find reads). An error in them stops them alone.
        private static void SplashesRun(Device device, DeviceContext context, RenderTargetView target, in RainDrops.Wanted want, ShaderResourceView depth)
        {
            if (Faults.Splashes.Stopped && Faults.Holds(Faults.Splashes) || Splashes.Many(want) <= 0.001f)
                return;
            try
            {
                Faults.Trip(Faults.Splashes);
                if (!Splashes.MadeFor(device))
                    Splashes.Create(device, GustText);
                Splashes.Wanted now = _splashTest ?? SplashesNow(want);
                _splashRuns++;
                if (!Splashes.Find(context, want, now, _splashTest != null ? _testState : FallShadow.Said) || _splashesAlone == 1)
                    return;
                context.OutputMerger.SetRenderTargets(target);
                context.Rasterizer.SetViewport(0, 0, want.Wide, want.Tall);
                context.VertexShader.SetConstantBuffer(0, _constants);
                context.PixelShader.SetShaderResource(1, depth);
                Splashes.Draw(context, depth, now.Lies);
            }
            catch (Exception ex)
            {
                Splashes.Unbind(context);
                Plugin.Log("The rain's splashes stopped (all else goes on). " + Faults.Stop(Faults.Splashes, ex) + " " + ex);
                Splashes.Release();
            }
        }

        private static Splashes.Wanted? _splashTest;        // (a picture outside the game: its own camera and its own clock)
        private static int _splashesAlone, _splashRuns;     // (and nothing but the splashes: 1 found, 2 drawn as well; and how many times they have been run)

        private static Splashes.Wanted SplashesNow(in RainDrops.Wanted want)
        {
            double passed = Math.Max(RainDrops.Passed - _splashedAt, 0.0);      // (by the drops' own clock: they stand still when it does)
            _splashedAt = RainDrops.Passed;
            Vector3 flow = RainDrops.Leans;
            ShelterFeed.SceneSurfaces(out ShaderResourceView lies, out ShaderResourceView cut);
            HereNew here = NewHere;
            return new Splashes.Wanted {
                Lies = lies, Cut = cut,
                Foot = here == null || Gusts.SmallOn ? Vector3.Zero : here.Foot - want.Up * (float)Vector3D.Dot(ShelterFeed.CameraNow - here.At, want.Up),
                Rain = here == null ? 1f : here.GroundRain, Sheets = _fallsFollow ? Gusts.Strength * Resolved.Now.PrecipRipple * 1.6f : 0f,
                Camera = ShelterFeed.CameraNow, Flow = want.East * flow.X + want.North * flow.Y + want.Up * flow.Z, Seconds = (float)Math.Min(passed, 1.0), Panes = PaneShadow.Main };
        }
    }
}
