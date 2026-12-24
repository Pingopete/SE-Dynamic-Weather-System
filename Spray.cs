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
        // The haze that hard rain throws up from what it lands on, further off than single splashes are seen (Spray.cs): how much of it, and so how much it hides, 1: as rain makes it by the photographs it was set by; 0: none.
        // How high it stands. How light it is itself. How it goes with the rain: in the hardest it is the same at any setting, in less rain there is the less of it the higher this is. And how far it goes along with the gusts.
        public static float SplashHaze = 1f;
        public static float SplashHazeHeight = 1f;
        public static float SplashHazeBright = 1f;
        public static float SplashHazeRain = 1f;
        public static float SplashHazeGusts = 1f;
    }

    /// <summary>
    /// The pale haze over ground, decks and roofs in hard rain: the splashes that are too far off to be drawn one by one, seen all together along the ground (Shaders\Spray.hlsl, where how it is worked out is told).
    ///
    /// A few small sums on pictures a sixteenth as large as the screen, and then the few parts of the screen that have any are drawn over the finished picture, before the splashes and the falling drops. It takes how
    /// hard it rains at each place, what keeps the rain off, the gusts and the light from where the splashes and the drops have them; it keeps nothing from one frame to the next. Where no rain falls, or
    /// with the control at nought, nothing of it is run.
    /// </summary>
    internal static unsafe class Spray
    {
        private const int Cell = 4, Tile = 8;       // (SPRAY_CELL, SPRAY_TILE)
        private const int Gusts = 128;              // (SPRAY_GUSTS_WIDE)
        private const int Orders = 32;              // bytes: what is drawn (corners, tiles, 0, 0), and from 16 on how much work there is (groups, 1, 1)
        private const float High = 0.22f;           // metres: the height over which it thins to about a third
        private const float Deep = 0.0135f;         // how much of what is under it it hides from straight above, in the hardest rain
        private const float Fills = 0.7f;           // a taller layer has more in it, by this power of its height: with as much in it at any height it was only the thinner for being tall, and hardly to be seen higher up
        private const float FadesFrom = 130f, GoneBy = 240f;    // metres: from there on the sheets of rain in the air hide the ground's own haze
        internal const float InGusts = 0.75f;        // how much more there is of it in a full gust, times how gusty it is, beside what the rain map has of the gusts already

        [StructLayout(LayoutKind.Sequential)]
        private struct Frame
        {
            public Vector4 Size, Look, Reach, Foot, More, Dials, Grades;
        }

        private static Device _device;
        private static ComputeShader _gusts, _land, _from, _work, _near, _light, _tiles;
        private static VertexShader _corners;
        private static PixelShader _lay;
        private static Buffer _frame, _tileList, _workList, _orders, _ordersStart;
        private static UnorderedAccessView _tilesInto, _workInto, _ordersInto;
        private static ShaderResourceView _tilesView, _workView;
        private static Texture2D _gustPicture, _landPicture, _passesPicture, _fromPicture, _anyPicture, _givesPicture, _hidesPicture;
        private static UnorderedAccessView _gustInto, _landInto, _passesInto, _fromInto, _anyInto, _givesInto, _hidesInto;
        private static ShaderResourceView _gustView, _landView, _passesView, _fromView, _anyView, _givesView, _hidesView;
        private static BlendState _over;
        private static int _wide, _tall;
        internal static int TestStop;       // for timing its parts: 1 to 3, it is left off after so many of them; -1: next to nothing is done, for the card to have ended what came before
        private static float _deepest;      // (SprayPacked)

        private static readonly Dictionary<string, string> Texts = new Dictionary<string, string>();

        private static string TextOf(string sky)
        {
            lock (Texts)
                return Texts.TryGetValue(sky, out string text) ? text : Texts[sky] = RainDrops.TextOf(sky) + "\n" + ShaderText.Get("Spray.hlsl");
        }

        private static readonly string[][] Entries = { new[] { "CSSprayGusts", "cs_5_0" }, new[] { "CSSprayFrom", "cs_5_0" }, new[] { "CSSprayWork", "cs_5_0" }, new[] { "CSSprayNear", "cs_5_0" }, new[] { "CSSprayLight", "cs_5_0" }, new[] { "CSSprayTiles", "cs_5_0" }, new[] { "VSSpray", "vs_5_0" }, new[] { "PSSpray", "ps_5_0" }, new[] { "CSSprayLand", "cs_5_0" } };

        /// <summary>Adds these shaders to the list of those to be built.</summary>
        internal static void Shaders(string sky, List<string[]> into)
        {
            foreach (string[] one in Entries)
                into.Add(new[] { TextOf(sky), one[0], one[1] });
        }

        internal static bool MadeFor(Device device) => _device != null && ReferenceEquals(_device, device) && _lay != null;

        internal static void Create(Device device, string sky)
        {
            Release();
            _device = device;
            var built = new ShaderBin.Built[Entries.Length];
            try
            {
                for (int n = 0; n < built.Length; n++)
                    built[n] = ShaderBin.Compile(TextOf(sky), Entries[n][0], Entries[n][1]);
                _gusts = new ComputeShader(device, built[0].Bytecode);
                _from = new ComputeShader(device, built[1].Bytecode);
                _work = new ComputeShader(device, built[2].Bytecode);
                _near = new ComputeShader(device, built[3].Bytecode);
                _light = new ComputeShader(device, built[4].Bytecode);
                _tiles = new ComputeShader(device, built[5].Bytecode);
                _corners = new VertexShader(device, built[6].Bytecode);
                _land = new ComputeShader(device, built[8].Bytecode);
                _lay = new PixelShader(device, built[7].Bytecode);
            }
            finally
            {
                foreach (ShaderBin.Built one in built)
                    one?.Dispose();
            }
        }

        /// <summary>How much of it there is with this much rain: 0, none, and nothing is to be run. `rain`: how much rain is shown at the most (0 to 1); `flakes`: how much of what falls is snow; `everywhere`: it rains so hard all
        /// over, by hand, and it is here that "Splash haze needs rain" has its say. (Else that goes by how hard it rains at each place, on the card.)</summary>
        internal static float Many(float rain, float flakes, bool everywhere = false)
        {
            // (Wet snow throws up little: by the square of what of it is rain.)
            float wet = MathHelper.Clamp(1f - flakes, 0f, 1f);
            return rain <= 0.001f || WeatherState.SplashHaze <= 0.001f ? 0f : Math.Min(WeatherState.SplashHaze, 10f) * (everywhere ? (float)Math.Pow(Math.Min(rain, 1f), Needs) : Math.Min(rain, 1f)) * wet * wet;
        }

        // About 9 MB for a screen of 3840 by 2160, for as long as there is rain about.
        private static void Make(Device device, int wide, int tall)
        {
            ReleaseStorage();
            _wide = wide;
            _tall = tall;
            int w = (wide + Cell - 1) / Cell, h = (tall + Cell - 1) / Cell, tiles = (w + Tile - 1) / Tile * ((h + Tile - 1) / Tile);
            Picture(device, Gusts, Gusts, Format.R8_SNorm, "Spray.gusts", out _gustPicture, out _gustInto, out _gustView);
            Picture(device, RainTops.Side, RainTops.Side, Format.R32G32_Float, "Spray.land", out _landPicture, out _landInto, out _landView, 2);
            Picture(device, w, h, Format.R16G16B16A16_Float, "Spray.passes", out _passesPicture, out _passesInto, out _passesView);
            Picture(device, w, h, Format.R32_UInt, "Spray.from", out _fromPicture, out _fromInto, out _fromView);
            Picture(device, (w + Tile - 1) / Tile, (h + Tile - 1) / Tile, Format.R8_UNorm, "Spray.any", out _anyPicture, out _anyInto, out _anyView);
            Picture(device, w, h, Format.R11G11B10_Float, "Spray.gives", out _givesPicture, out _givesInto, out _givesView);
            Picture(device, w, h, Format.R8_UNorm, "Spray.hides", out _hidesPicture, out _hidesInto, out _hidesView);
            _frame = GpuMemory.Made(new Buffer(device, new BufferDescription(sizeof(Frame), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "Spray.frame");
            _tileList = GpuMemory.Made(new Buffer(device, new BufferDescription(tiles * 4, ResourceUsage.Default, BindFlags.UnorderedAccess | BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 4)), "Spray.tiles");
            _tilesInto = new UnorderedAccessView(device, _tileList);
            _tilesView = new ShaderResourceView(device, _tileList);
            _workList = GpuMemory.Made(new Buffer(device, _tileList.Description), "Spray.work");
            _workInto = new UnorderedAccessView(device, _workList);
            _workView = new ShaderResourceView(device, _workList);
            _orders = GpuMemory.Made(new Buffer(device, new BufferDescription(Orders, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferAllowRawViews | ResourceOptionFlags.DrawIndirectArguments, 0)), "Spray.orders");
            _ordersInto = new UnorderedAccessView(device, _orders, new UnorderedAccessViewDescription
            {
                Format = Format.R32_Typeless,
                Dimension = UnorderedAccessViewDimension.Buffer,
                Buffer = new UnorderedAccessViewDescription.BufferResource { FirstElement = 0, ElementCount = Orders / 4, Flags = UnorderedAccessViewBufferFlags.Raw },
            });
            uint* start = stackalloc uint[Orders / 4];
            for (int n = 0; n < Orders / 4; n++)
                start[n] = 0;
            start[0] = 6;
            start[5] = start[6] = 1;
            _ordersStart = GpuMemory.Made(new Buffer(device, (IntPtr)start, new BufferDescription(Orders, ResourceUsage.Immutable, BindFlags.VertexBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "Spray.ordersStart");

            BlendStateDescription blend = BlendStateDescription.Default();
            blend.RenderTarget[0] = new RenderTargetBlendDescription
            {
                IsBlendEnabled = true,
                SourceBlend = BlendOption.One, DestinationBlend = BlendOption.InverseSourceAlpha, BlendOperation = BlendOperation.Add,
                SourceAlphaBlend = BlendOption.Zero, DestinationAlphaBlend = BlendOption.One, AlphaBlendOperation = BlendOperation.Add,
                RenderTargetWriteMask = ColorWriteMaskFlags.Red | ColorWriteMaskFlags.Green | ColorWriteMaskFlags.Blue,
            };
            _over = new BlendState(device, blend);
        }

        private static void Picture(Device device, int wide, int tall, Format kind, string name, out Texture2D picture, out UnorderedAccessView into, out ShaderResourceView view, int leaves = 1)
        {
            picture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = wide, Height = tall, ArraySize = leaves, MipLevels = 1, Format = kind,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.UnorderedAccess | BindFlags.ShaderResource,
            }), name);
            into = new UnorderedAccessView(device, picture);
            view = new ShaderResourceView(device, picture);
        }

        /// <summary>What it goes by on a frame, besides what is bound (Sky.SprayRun).</summary>
        internal struct Wanted
        {
            public float Many;              // see Many
            public int Wide, Tall;          // the picture, pixels
            public Vector4 Reach;           // which of the drops are drawn as splashes: Splashes.Reached
            public float Gusty;             // how gusty it is (the sky's gusty.w)
            public Vector3 Foot;            // from the camera to the foot of the curtain of rain it is in
            public bool Moving;             // whether any grid near by is under way
            public ShaderResourceView Depth, Lies;      // how far off things are; the game's GBuffer1, or null
        }

        private static float Needs => MathHelper.Clamp(WeatherState.SplashHazeRain, 0.1f, 5f);

        /// <summary>
        /// It is found. With everything on the compute stage that RainDrops.Find has there, and this frame's light of the drops drawn already, or the last one's.
        /// </summary>
        internal static void Find(DeviceContext context, in Wanted want)
        {
            if (_fromPicture == null || _wide != want.Wide || _tall != want.Tall)
                Make(_device, want.Wide, want.Tall);
            int w = (_wide + Cell - 1) / Cell, h = (_tall + Cell - 1) / Cell;
            float gusts = MathHelper.Clamp(WeatherState.SplashHazeGusts, 0f, 4f), tall = MathHelper.Clamp(WeatherState.SplashHazeHeight, 0.05f, 10f), bright = MathHelper.Clamp(WeatherState.SplashHazeBright, 0f, 5f);
            var frame = new Frame
            {
                Size = new Vector4(_wide, _tall, w, h),
                Look = new Vector4(High * tall, Deep * want.Many * (float)Math.Pow(tall, Fills), FadesFrom, GoneBy),
                Reach = want.Reach,
                Foot = new Vector4(want.Foot, InGusts * Math.Max(want.Gusty, 0f) * gusts),
                More = new Vector4(want.Lies != null ? 1f : 0f, want.Moving ? 1f : 0f, Splashes.SeaRadius, 1f),
                // (Under 1 the sheets that the gusts make in the rain itself are taken out of it too, by so much; over 1 less and less is left in the lulls, until the ground between the gusts is clear.)
                Dials = new Vector4(bright, Needs, want.Gusty > 0.001f ? Math.Max(1f - gusts, 0f) : 0f, 0.1f * MathHelper.Clamp(2f - gusts, 0f, 1f)),
                // (Made much thicker it would begin at a line across the ground a few steps off: so there it comes in the more slowly. And made brighter it does not glow the more towards a low sun.)
                Grades = new Vector4(1f + 0.6f * (float)Math.Log(MathHelper.Clamp(WeatherState.SplashHaze * 0.5f, 1f, 5f), 2.0), 1f / Math.Max(bright, 1f), 0f, 0f),
            };
            context.UpdateSubresource(ref frame, _frame);
            _deepest = frame.Look.Y * (1f + frame.Foot.W);
            context.CopyResource(_ordersStart, _orders);
            ComputeShaderStage card = context.ComputeShader;
            RainDrops.Lend(card, true);
            card.SetConstantBuffer(2, _frame);
            card.SetShaderResource(78, want.Lies);
            if (TestStop < 0)
            {
                card.SetUnorderedAccessView(0, _workInto);
                card.SetUnorderedAccessView(1, _ordersInto);
                card.SetShaderResource(80, _anyView);
                card.Set(_work);
                context.Dispatch(1, 1, 1);
                card.SetUnorderedAccessView(1, null);
                card.SetShaderResource(80, null);
                return;
            }

            if (frame.Foot.W > 0.001f || frame.Dials.Z > 0.001f)
            {
                card.SetUnorderedAccessView(0, _gustInto);
                card.Set(_gusts);
                context.Dispatch(Gusts / 8, Gusts / 8, 1);
            }

            // The ground round the camera, and the layer on it.
            card.SetUnorderedAccessView(0, _landInto);
            card.SetShaderResource(80, _gustView);
            card.Set(_land);
            context.Dispatch(RainTops.Side / 8, RainTops.Side / 8, 2);

            card.SetUnorderedAccessView(0, _fromInto);
            card.SetUnorderedAccessView(1, _anyInto);
            card.SetUnorderedAccessView(2, _passesInto);
            card.SetShaderResource(81, _landView);
            card.Set(_from);
            context.Dispatch((w + Tile - 1) / Tile, (h + Tile - 1) / Tile, 1);
            card.SetUnorderedAccessView(2, null);
            if (TestStop == 1)
                return;

            // (From here on only the parts of the picture that can have any.)
            card.SetUnorderedAccessView(0, _workInto);
            card.SetUnorderedAccessView(1, _ordersInto);
            card.SetShaderResource(80, _anyView);
            card.Set(_work);
            context.Dispatch(((w + Tile - 1) / Tile + 7) / 8, ((h + Tile - 1) / Tile + 7) / 8, 1);
            card.SetUnorderedAccessView(1, null);
            card.SetShaderResource(80, null);
            card.SetUnorderedAccessView(0, _fromInto);
            card.SetShaderResource(82, _workView);
            card.Set(_near);
            context.DispatchIndirect(_orders, 16);
            if (TestStop == 2)
                return;
            // (Both: a tile that is not worked on this time may still be drawn for the sake of the one beside it, and what an older frame had left of its light stood there as a pale square.)
            context.ClearUnorderedAccessView(_givesInto, new SharpDX.Mathematics.Interop.RawVector4(0f, 0f, 0f, 0f));
            context.ClearUnorderedAccessView(_hidesInto, new SharpDX.Mathematics.Interop.RawVector4(0f, 0f, 0f, 0f));
            card.SetUnorderedAccessView(0, _givesInto);
            card.SetUnorderedAccessView(1, _hidesInto);
            card.SetShaderResource(79, _fromView);
            card.SetShaderResource(81, _passesView);
            card.Set(_light);
            context.DispatchIndirect(_orders, 16);
            if (TestStop == 3)
                return;
            card.SetUnorderedAccessView(0, _tilesInto);
            card.SetUnorderedAccessView(1, _ordersInto);
            card.SetShaderResource(81, _hidesView);
            card.Set(_tiles);
            context.Dispatch(((w + Tile - 1) / Tile + 7) / 8, ((h + Tile - 1) / Tile + 7) / 8, 1);
        }

        /// <summary>It is laid over whatever picture is drawn into, after Unbind. (The sky's constants and samplers are on the pixel stage already.)</summary>
        internal static void Draw(DeviceContext context, in Wanted want)
        {
            context.Rasterizer.SetViewport(0, 0, _wide, _tall);
            context.OutputMerger.SetBlendState(_over);
            context.VertexShader.Set(_corners);
            context.VertexShader.SetConstantBuffer(2, _frame);
            context.VertexShader.SetShaderResource(82, _tilesView);
            PixelShaderStage pixels = context.PixelShader;
            pixels.Set(_lay);
            pixels.SetConstantBuffer(2, _frame);
            pixels.SetShaderResource(1, want.Depth);
            pixels.SetShaderResource(79, _fromView);
            pixels.SetShaderResource(80, _givesView);
            pixels.SetShaderResource(81, _hidesView);
            context.DrawInstancedIndirect(_orders, 0);
        }

        /// <summary>Everything of its own off the stages again, wherever an error stopped it.</summary>
        internal static void Unbind(DeviceContext context)
        {
            ComputeShaderStage card = context.ComputeShader;
            card.SetUnorderedAccessView(0, null);
            card.SetUnorderedAccessView(1, null);
            card.SetUnorderedAccessView(2, null);
            card.SetConstantBuffer(2, null);
            foreach (int slot in new[] { 78, 79, 80, 81, 82 })
                card.SetShaderResource(slot, null);
            card.Set(null);
            RainDrops.Lend(card, false);
        }

        internal static void UnbindDraw(DeviceContext context)
        {
            for (int slot = 79; slot < 82; slot++)
                context.PixelShader.SetShaderResource(slot, null);
            context.PixelShader.SetConstantBuffer(2, null);
            context.VertexShader.SetShaderResource(82, null);
            context.VertexShader.SetConstantBuffer(2, null);
            context.OutputMerger.SetBlendState(null);
            context.OutputMerger.SetRenderTargets((RenderTargetView)null);
        }

        /// <summary>For the checks: how much of what is behind it it hides, place by place (row by row, a sixteenth of the picture), how deep the layer lies on what is solid there, and how many tiles were drawn. (Waits for the card.)</summary>
        internal static float[] Told(Device device, DeviceContext context, out float[] deep, out int wide, out int tall, out int tiles)
        {
            wide = (_wide + Cell - 1) / Cell;
            tall = (_tall + Cell - 1) / Cell;
            var hides = new float[wide * tall];
            deep = new float[wide * tall];
            tiles = 0;
            if (_fromPicture == null)
                return hides;
            Texture2DDescription d = _hidesPicture.Description, f = _fromPicture.Description, o = _passesPicture.Description;
            d.Usage = f.Usage = o.Usage = ResourceUsage.Staging; d.BindFlags = f.BindFlags = o.BindFlags = BindFlags.None; d.CpuAccessFlags = f.CpuAccessFlags = o.CpuAccessFlags = CpuAccessFlags.Read;
            using (var read = new Texture2D(device, d))
            using (var readFrom = new Texture2D(device, f))
            using (var readOver = new Texture2D(device, o))
            using (var count = new Buffer(device, new BufferDescription(Orders, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.None, 0)))
            {
                context.CopyResource(_hidesPicture, read);
                context.CopyResource(_fromPicture, readFrom);
                context.CopyResource(_passesPicture, readOver);
                context.CopyResource(_orders, count);
                SharpDX.DataBox box = context.MapSubresource(read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None), from = context.MapSubresource(readFrom, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None), land = context.MapSubresource(readOver, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                for (int y = 0; y < tall; y++)
                    for (int x = 0; x < wide; x++)
                    {
                        hides[x + y * wide] = ((byte*)box.DataPointer)[x + y * box.RowPitch] / 255f;
                        float root = (((uint*)((byte*)from.DataPointer + y * from.RowPitch))[x] >> 2 & 127) / 127f;
                        deep[x + y * wide] = root > 0f ? root * root * _deepest : FromHalf(((ushort*)((byte*)land.DataPointer + y * land.RowPitch))[x * 4 + 2]);       // (over the ground: where the look comes down on it)
                    }
                context.UnmapSubresource(read, 0);
                context.UnmapSubresource(readFrom, 0);
                context.UnmapSubresource(readOver, 0);
                box = context.MapSubresource(count, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                tiles = ((int*)box.DataPointer)[1];
                context.UnmapSubresource(count, 0);
            }

            return hides;
        }

        private static float FromHalf(ushort h) => (float)((h & 0x7C00) == 0 ? (h & 1023) / 1024.0 * Math.Pow(2, -14) : (1.0 + (h & 1023) / 1024.0) * Math.Pow(2, (h >> 10 & 31) - 15));      // (never under nought here)

        /// <summary>How many bytes of the card's memory it holds just now.</summary>
        internal static long Holds()
        {
            if (_fromPicture == null)
                return 0;
            long w = (_wide + Cell - 1) / Cell, h = (_tall + Cell - 1) / Cell;
            return w * h * 17 + Gusts * Gusts + 2 * 8 * RainTops.Side * RainTops.Side + _anyPicture.Description.Width * _anyPicture.Description.Height + _tileList.Description.SizeInBytes * 2 + sizeof(Frame) + 2 * Orders;
        }

        private static long _idleSince;

        /// <summary>On the render thread, every frame: its pictures are let go of when it has not been wanted for ten seconds (as RainDrops.TrimIdle).</summary>
        internal static void TrimIdle(bool wanted, long now)
        {
            if (wanted || _fromPicture == null)
                _idleSince = 0;
            else if (_idleSince == 0)
                _idleSince = now;
            else if (now - _idleSince >= 10L * System.Diagnostics.Stopwatch.Frequency)
                ReleaseStorage();
        }

        internal static void ReleaseStorage()
        {
            Drop(ref _over);
            Drop(ref _ordersStart); Drop(ref _ordersInto); Drop(ref _orders);
            Drop(ref _tilesView); Drop(ref _tilesInto); Drop(ref _tileList);
            Drop(ref _workView); Drop(ref _workInto); Drop(ref _workList);
            Drop(ref _anyView); Drop(ref _anyInto); Drop(ref _anyPicture);
            Drop(ref _frame);
            Drop(ref _hidesView); Drop(ref _hidesInto); Drop(ref _hidesPicture);
            Drop(ref _givesView); Drop(ref _givesInto); Drop(ref _givesPicture);
            Drop(ref _gustView); Drop(ref _gustInto); Drop(ref _gustPicture);
            Drop(ref _landView); Drop(ref _landInto); Drop(ref _landPicture);
            Drop(ref _passesView); Drop(ref _passesInto); Drop(ref _passesPicture);
            Drop(ref _fromView); Drop(ref _fromInto); Drop(ref _fromPicture);
            _idleSince = 0;
        }

        internal static void Release()
        {
            ReleaseStorage();
            Drop(ref _lay); Drop(ref _corners); Drop(ref _tiles); Drop(ref _light); Drop(ref _near); Drop(ref _work); Drop(ref _from); Drop(ref _land); Drop(ref _gusts);
            _device = null;
        }

        private static void Drop<T>(ref T thing) where T : class, IDisposable
        {
            T old = thing;
            thing = null;
            try { old?.Dispose(); } catch { }
        }
    }

    /// <summary>
    /// Whether the haze of splashes goes away while it rains hard near by, for how long and by what: a line in the log when it has come back. (The owner saw it go, and the far rain with it, and come back a while later. By the
    /// log of that day a lull of the gusts went over him, and the settings leave nothing in one; but no line said so.) Two looks a second, some thirty sums each, and not a word while nothing is amiss.
    /// </summary>
    internal sealed class SprayWatch
    {
        private const double Every = 0.5, Least = 1.5, Apart = 20.0;        // seconds: from look to look; it has to be gone for so long; from line to line
        private double _next, _since = -1.0, _said = -1e9;
        private string _why;
        private int _more;
        private float _lowest;

        /// <summary>`now`: seconds, of any clock; `rain`: how hard it rains at the most round the camera, 0 to 1. `share`: how much of the haze the gusts leave over the ground round about, 1: as much as without any. `why`: what else keeps it from being drawn, or null. A line for the log, or null.</summary>
        internal string Look(double now, float rain, float share, string why)
        {
            if (now < _next)
                return null;
            _next = now + Every;
            why = why ?? (share < 0.15f ? "a lull of the gusts" : null);
            if (rain > 0.4f && why != null)
            {
                if (_since < 0.0)
                {
                    _since = now;
                    _lowest = 1f;
                }
                _why = why;
                _lowest = Math.Min(_lowest, share);
                return null;
            }

            double gone = now - _since;
            bool was = _since >= 0.0 && gone >= Least;
            _since = -1.0;
            if (!was || rain <= 0.4f)
                return null;
            if (now - _said < Apart)
            {
                _more++;
                return null;
            }

            string line = string.Format(System.Globalization.CultureInfo.InvariantCulture, "The haze of splashes was gone for {0:0} s in rain of {1:0.00}: {2} (the gusts left {3:0.00} of it at the least){4}.",
                gone, rain, _why, _lowest, _more > 0 ? "; and " + _more + " times before, since the last such line" : "");
            _said = now;
            _more = 0;
            return line;
        }

        /// <summary>How much of the haze the gusts leave over the ground before the camera, thirty to two hundred metres off: 1 is as much as without them. `rain`: how hard it rains without them there, 0 to 1; `inRain`: how much
        /// more of it falls in a full gust, as a share, and `inHaze` the same of the haze; `least`: what is left of that in a lull; `needs`: as Splash haze needs rain. (By the sums of Spray.hlsl.)</summary>
        internal static float Left(Vector3 at, Vector3 ahead, Vector3 aside, float rain, float inRain, float inHaze, float least, float needs)
        {
            float sum = 0f, even = Thick(rain, needs);
            for (int n = 0; n < 15; n++)
            {
                double turn = (n % 5 - 2) * 0.29;
                float away = n < 5 ? 40f : n < 10 ? 85f : 160f, gust = Gusts.Signal(Gusts.Wrapped((Vector3D)(at + (ahead * (float)Math.Cos(turn) + aside * (float)Math.Sin(turn)) * away), Gusts.Wrap));
                sum += Thick(rain * Math.Max(1f + inRain * gust, 0f), needs) * Math.Max(1f + inHaze * gust, least);
            }

            return even > 0f ? sum / 15f / even : 1f;
        }

        private static float Thick(float rain, float needs) => (float)Math.Pow(MathHelper.Clamp((rain - 0.12f) / 0.88f, 0f, 1f), 1.5 * 1.5 * needs);
    }

    internal static unsafe partial class Sky
    {
        private static readonly SprayWatch SprayGone = new SprayWatch();
        private static int _sprayLookedAt;

        // (Drawing thread, each frame there might be any.)
        private static void SprayLooks(Device device, in RainDrops.Wanted rain, in Constants data, FallShadow.State state)
        {
            try
            {
                if (WeatherState.SplashHaze <= 0.001f || _flakes > 0.5f || !Planets.AirHere)
                    return;
                float gusts = MathHelper.Clamp(WeatherState.SplashHazeGusts, 0f, 4f);
                float ripple = data.Gusty.W * data.Lasts.Z * 1.6f;
                Vector3 over = Vector3.Cross(rain.East, rain.North), ahead = -new Vector3(data.Back.X, data.Back.Y, data.Back.Z);
                ahead -= over * (Vector3.Dot(ahead, over) / Math.Max(over.LengthSquared(), 1e-6f));
                ahead = ahead.LengthSquared() > 0.01f ? Vector3.Normalize(ahead) : rain.North;       // (looking right up or down: any way)
                float left = SprayWatch.Left(new Vector3(data.HerePos.X - data.Gusty.X, data.HerePos.Y - data.Gusty.Y, data.HerePos.Z - data.Gusty.Z), ahead, Vector3.Cross(over, ahead), Math.Min(_hereAround / (1f + ripple), 1f), ripple,
                    Spray.InGusts * data.Gusty.W * gusts, 0.1f * MathHelper.Clamp(2f - gusts, 0f, 1f), MathHelper.Clamp(WeatherState.SplashHazeRain, 0.1f, 5f));
                string why = Spray.Many(_falls.W, _flakes) <= 0f ? "no falling drops were to be drawn (amount " + _falls.W.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ")"
                    : Faults.Spray.Stopped ? "an error had stopped it" : !RainDrops.HasLight(device) ? "the light of the drops was not there"
                    : state == null || state.Grounds[FallShadow.Straight * 2 + 1] == null && Planets.Now != null ? "the map of the ground round the camera was not there" : null;
                string line = SprayGone.Look(System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency, _hereAround, left, why);
                if (line != null)
                    Plugin.Log(line);
            }
            catch { }        // (a look at it must not harm it)
        }

        private static int _sprayRuns;      // (how many times it has been run, for the checks)

        // The haze of splashes, over the finished picture: after the cloud, the rain and the air have been laid over the world and before the copy of it that the drops bend and wet surfaces mirror. What the sky's own last pass
        // reads is on the pixel stage, and the sky's constants are this frame's. The light is that of the drops, as they had it a frame ago (on the first frame with rain there is none yet, and no haze). An error in it stops it alone.
        private static void SprayRun(Device device, DeviceContext context, RenderTargetView target, in RainDrops.Wanted rain, in Constants data, ShaderResourceView depth, ShaderResourceView lies, ShaderResourceView maps, Buffer mapSettings, FallShadow.State state)
        {
            float many = Spray.Many(rain.Many, rain.Flakes, data.Falls.Z <= 0.5f);
            if (many <= 0f || !RainDrops.HasLight(device) || Faults.Spray.Stopped && Faults.Holds(Faults.Spray))
                return;
            ComputeShaderStage card = context.ComputeShader;
            try
            {
                Faults.Trip(Faults.Spray);
                if (!Spray.MadeFor(device))
                    Spray.Create(device, GustText);
                FallShadow.Keep(FallShadow.Straight);       // (the ground straight down, which that over natural ground goes by)
                bool moving = false;
                for (int n = 0; state != null && n < state.Count && !moving; n++)
                    moving = state.Grids[n].Velocity.LengthSquared() > 4f;

                // (Where the curtain of rain that the camera is in meets the ground: down along the fall by how high the camera is over it.)
                float over = Math.Max(data.DriftMore.X, 0f), leans = over * 0.9f * data.Rooms.Z;
                var want = new Spray.Wanted
                {
                    Many = many, Wide = rain.Wide, Tall = rain.Tall, Reach = Splashes.Reached(rain), Moving = moving, Depth = depth, Lies = lies, Gusty = data.Gusty.W,
                    Foot = rain.East * (data.Falls.X * leans) + rain.North * (data.Falls.Y * leans) - rain.Up * over,
                };
                context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                card.SetConstantBuffer(0, _constants);
                card.SetSampler(0, _round);
                card.SetSampler(1, _exact);
                card.SetSampler(2, _tile);
                card.SetSampler(3, _smooth);
                card.SetShaderResource(1, depth);
                card.SetShaderResource(15, _rainMapView);
                for (int n = 0; n < 3; n++)
                    card.SetShaderResource(30 + n, AirSee(n));
                FallShadow.Bind(card);
                RainDirections.Bind(card);
                if (maps != null && mapSettings != null)
                {
                    card.SetConstantBuffer(4, mapSettings);
                    card.SetShaderResource(8, maps);
                }

                _sprayRuns++;
                Spray.Find(context, want);
                SprayUnbind(context);
                context.OutputMerger.SetRenderTargets(target);
                if (Spray.TestStop == 0)
                    Spray.Draw(context, want);
            }
            catch (Exception ex)
            {
                Plugin.Log("The haze of the rain's splashes stopped (all else goes on). " + Faults.Stop(Faults.Spray, ex) + " " + ex);
                SprayUnbind(context);
                Spray.UnbindDraw(context);
                Spray.Release();
            }
            finally
            {
                Spray.UnbindDraw(context);
                context.VertexShader.Set(_vs);
            }
        }

        private static void SprayUnbind(DeviceContext context)
        {
            ComputeShaderStage card = context.ComputeShader;
            Spray.Unbind(context);
            foreach (int slot in SpraySlots)
                card.SetShaderResource(slot, null);
            card.SetConstantBuffer(4, null);
            FallShadow.Unbind(card);
            RainDirections.Unbind(card);
        }

        private static readonly int[] SpraySlots = { 1, 8, 15, 30, 31, 32 };
    }
}
