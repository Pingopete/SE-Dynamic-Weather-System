using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;
using Vector2 = VRageMath.Vector2;
using Vector3 = VRageMath.Vector3;
using Vector4 = VRageMath.Vector4;
using MathHelper = VRageMath.MathHelper;

namespace WeatherSurfaces
{
    // The near rays of the new drawing of the cloud (near-far-plan.md, the rays builder's part): the cloud's picture from the rays of one frame, with nothing kept from
    // the frame before, what Shaders\CloudDrawNear.hlsl and Shaders\CloudDrawWalk.hlsl say, run. Brought over from the trial OneFrame (branch night-one-frame) as it
    // stood, step R0. It stands beside the walk, the keeping and the laying on of Sky.cs, and is only used where a test switch asks for it (TestNear), until the
    // joiner's CloudDraw.Frame calls it behind cloudDrawNew.
    internal static unsafe partial class Sky
    {
        /// <summary>For the checks: 0 = the cloud as always (walked at the draw scale and kept over frames); 1, 2 or 4 = from this frame's near rays alone, the finest so many pixels apart.</summary>
        public static float TestNear = 0f;

        /// <summary>For the checks: how far off what was foretold may be before a square is cut, in steps of 255 (0: what the setting Detail says, NearTolerance); how wide a square may be at the cloud, metres; whether the squares go along with the cloud.</summary>
        public static float TestNearTol = 0f, TestNearGrain = 400f, TestNearRide = 1f;

        /// <summary>For the checks: pixels a frame the squares' corners are moved over a picture that stands still, as a turn about the line of sight moves the picture under them
        /// (looking straight up, any turn of the view is one), which the squares cannot go along with: they can only be shifted, not turned (NearRays.Ride).</summary>
        public static float TestNearJog = 0f;

        /// <summary>For the checks: the most looks a line may have (the plan's cap, 160); for proof R1, so many made-up lines of the map's kind at the head of the first lot, each
        /// TestNearDummyLong metres long and lying level from the camera; TestNearTimes over 0: each walk of a lot is timed on the card, done so many times over (keeps the card's clock up); TestNearDummyLot 1: the made-up lines go at the head of the last lot instead.</summary>
        public static float TestNearLooks = 160f, TestNearDummy = 0f, TestNearDummyLong = 100000f, TestNearTimes = 0f, TestNearDummyLot = 0f;

        /// <summary>For the checks: 2 (the game) = the near rays go in one lot, by what was wanted a frame ago, with a second only if much is wanted besides; 1 = never a second, 3 = always; 4 = in one lot for each spacing, each waiting for the last.</summary>
        public static float TestNearLots = 2f;

        /// <summary>(Offline, Sky.TestFlickerSays: of the frame the card last told of, how many near rays began inside cloud, and how many lots were walked.)</summary>
        internal static double TestSawInside, TestSawBatches, TestSawBad;

        // ---- the shaders' text ----------------------------------------------------------------------------------------

        private static string _nearText;

        // (What belongs to the near rays stands between #ifdef NEAR_RAYS and #endif in the sky's text: every other shader gets the text without it, WithoutNear.)
        internal static string NearText => _nearText ?? (_nearText = "#define NEAR_RAYS 1\n" + WithoutStruck(WholeText));

        // (The same with "Light scattered in cloud" and "Scattering depth" taken for 1, as they are built in: that they were only asked for, at every step of every ray, cost a millisecond of the card at 4K.
        // Only the walk is built from it. The line is changed here and not in the shader's text, or every shader of the sky had to be built again.)
        private const string ScatterAsked = "bool ScatterSet() { return localWeather.z != 0.0 || localWeather.w != 0.0; }";
        private static string _plainText;
        private static string PlainText => _plainText ?? (_plainText = NearText.Replace(ScatterAsked, "bool ScatterSet() { return false; }"));

        /// <summary>Whether one of the two sliders stands off 1, as this frame's numbers for the shaders have it (Sky.cs, where they are filled in). Drawing thread.</summary>
        internal static bool Scattered;

        private static readonly string[] NearEntries = { "PSOneTile:ps_5_0", "PSOneTiles:ps_5_0", "CSOneCut:cs_5_0", "CSOneSpread:cs_5_0", "CSNear:cs_5_0", "CSOneFar:cs_5_0", "CSNearDummy:cs_5_0", "CSNearPattern:cs_5_0", "CSNearWish:cs_5_0", "CSNearEnough:cs_5_0" };

        // (What lays all of it over the world, and what makes the rain soft: with their part for cells of the rain wider than at full, RAIN_WIDE. By itself, or a word changed in that had the near rays' walk built again too.)
        private static readonly string[] _drawText = new string[2];
        private static string DrawText(int struck) => _drawText[struck] ?? (_drawText[struck] = struck > 0 ? "#define SMALL_GUSTS 1\n#define NEAR_RAYS 1\n#define NEAR_STRUCK 1\n#define RAIN_WIDE 1\n" + AllText : "#define SMALL_GUSTS 1\n#define NEAR_RAYS 1\n#define RAIN_WIDE 1\n" + WithoutStruck(AllText));

        // (And with the smallest gusts, for those that ask for the wind at a place: GustText. The rain's grid asks for none, and is built without.)
        private static string _nearGustText;
        private static string NearGustText => _nearGustText ?? (_nearGustText = "#define SMALL_GUSTS 1\n#define NEAR_RAYS 1\n" + WithoutStruck(WithoutPart(AllText, "RAIN_WIDE")));

        // (The rain in the air, whole and for some of its cells a frame: what only it reads stands behind the text, or a word changed in it had the near rays' walk built again, a quarter of an hour's work.
        // Twice over: without the dust in the air and the snow blown over the ground, which are two thirds of it, and with them.)
        // (And once more with the part that goes by the height of the 3D snow: drawn with only while there is any, SnowDeepStands.cs.)
        private static string NearStandsText => "#define SNOW_STANDS 1\n#define SMALL_GUSTS 1\n#define NEAR_RAYS 1\n" + WithoutStruck(WithoutPart(StandsText, "RAIN_WIDE"));
        private static readonly string[] _rainText = new string[3];
        internal static readonly string[] RainEntries = { "PSOneRainAll", "PSOneRainPart", "PSOneRainCarry" };
        private static string _rainGridText;
        private static string RainGridText => _rainGridText ?? (_rainGridText = NearText + "\n#define RAIN_GRID 1\n" + ShaderText.Get("CloudDrawRain.hlsl"));
        internal static string RainText(int drifts) => _rainText[drifts] ?? (_rainText[drifts] = (drifts > 1 ? NearStandsText : NearGustText) + (drifts > 0 ? "\n#define RAIN_DRIFTS 1\n" : "\n") + ShaderText.Get("CloudDrawRain.hlsl") + "\n" + ShaderText.Get("CloudDrawRainPart.hlsl"));

        // The most looks a near ray may have, and a place of the map's, at each step of "Cloud coarseness" (PerfPage.CloudCoarse). A lot of rays takes the card as long as its longest line, however many or
        // few there are of the rest: letting four times as much pass before a square is cut left a third of the near rays out and saved nothing that could be measured, and "Cloud detail" hardly moves the
        // cost for the same reason. From half of these looks on the line's steps grow (CloudWalk.hlsl), so it still comes to its end;
        // but at 64 and fewer some rays far off ran out all the same, and left holes and dark dots at the rims of cloud.
        private static readonly float[] LooksAt = { 160f, 120f };

        internal static void NearStandsShaders(List<string[]> into)
        {
            foreach (string one in RainEntries)
                into.Add(new[] { RainText(2), one, "ps_5_0" });
        }

        // For the list of those to be built ahead (Shaders).
        internal static void NearShaders(List<string[]> into)
        {
            into.Add(new[] { PlainText, "CSNear", "cs_5_0" });
            foreach (string one in NearEntries)
            {
                string[] named = one.Split(':');
                into.Add(new[] { NearText, named[0], named[1] });
            }

            into.Add(new[] { RainGridText, "CSRainGrid", "cs_5_0" });
            for (int drifts = 0; drifts < 2; drifts++)
                foreach (string one in RainEntries)
                    into.Add(new[] { RainText(drifts), one, "ps_5_0" });
            foreach (string soft in new[] { "PSOneRainSoft", "PSOneRainSoftWide", "PSDraw" })
                into.Add(new[] { DrawText(0), soft, "ps_5_0" });
            into.Add(new[] { DrawText(1), "PSDraw", "ps_5_0" });
            into.Add(new[] { StruckText, "CSStruck", "cs_5_0" });
            into.Add(new[] { StruckText, "CSStruckFind", "cs_5_0" });
            into.Add(new[] { StruckText, "CSStruckAlike", "cs_5_0" });
            into.Add(new[] { FlashText, "CSFlash", "cs_5_0" });
            into.Add(new[] { FlashShapeText, "CSFlashShape", "cs_5_0" });
            FarFlashShaders(into);
        }

        // ---- in the game's frame, and in the offline pictures --------------------------------------------------------

        private static NearRays _nearRays;

        // How much is let pass before a square of the near rays is cut, against the ordinary (1): the governor's factor g (CloudDraw.Govern). Over 1 the rays are fewer, under 1 more.
        private static float NearEase = 1f;

        // How far apart the four rays of a square may be, in steps of 255, before it is cut, where there is room for it. 24 at Detail 1 (the owner's choice, from docs-storm/near-quality-settings.png), 8 at 3.
        private static float NearTolerance => TestNearTol > 0f ? TestNearTol : Math.Min(Math.Max(24f / Math.Max(WeatherState.DrawDetail, 0.05f), 4f), 64f);

        // Whether this frame's cloud is drawn from its own rays alone (a check asks for it: TestOne), and if so, all that is needed for it at this size of window.
        private static bool NearReady(Device device, int wide, int tall)
        {
            if (TestNear < 0.5f)
            {
                Dispose(ref _nearRays);
                return false;
            }

            int finest = TestNear < 1.5f ? 1 : TestNear < 2.5f ? 2 : 4;
            if (_nearRays == null || _nearRays.Wide != wide || _nearRays.Tall != tall || _nearRays.Finest != finest)
            {
                Dispose(ref _nearRays);
                _nearRays = new NearRays(device, wide, tall, finest == 1 ? new[] { 8, 2, 1 } : finest == 2 ? new[] { 8, 2 } : new[] { 16, 4 });
            }

            return true;
        }

        // The cloud of this frame. `moved`: where the camera was a frame ago, from where it is; wasBack: which way its back was then. Afterwards _nearRays.Draw is the shader that lays it over the world, with
        // _nearRays.Show before and after it; and then the frame's own constants have to be put back, for whatever comes after (held).
        private static void NearRun(DeviceContext context, ref Constants held, ShaderResourceView depth, ShaderResourceView maps, Buffer mapSettings, Vector3 moved, Vector3 wasBack, Action<string> mark)
        {
            context.OutputMerger.SetBlendState(null);
            FallShadow.Bind(context.PixelShader);
            context.PixelShader.SetShaderResource(0, _mapView);
            context.PixelShader.SetShaderResource(9, _liftView);
            context.PixelShader.SetShaderResource(26, _keptView);
            context.PixelShader.SetShaderResource(27, _nearView);
            context.PixelShader.SetShaderResource(2, _puffView);
            context.PixelShader.SetShaderResource(10, _blueView);
            ConditionsCard.Bind(context.PixelShader);       // (the conditions' maps, for the dust in the air, which is there under a clear sky too, when the cloud's maps that bind them are not drawn: DustAir.hlsl)
            if (maps != null)
            {
                context.PixelShader.SetConstantBuffer(4, mapSettings);
                context.PixelShader.SetShaderResource(8, maps);
            }

            _nearRays.Mark = mark;
            float tolerance = NearTolerance * PerfPage.Value(PerfPage.CloudCoarse);
            _nearRays.Run(context, ref held, depth, held.Ground.X + 3000f, moved, -wasBack, tolerance * NearEase, tolerance * 0.5f * Math.Max(1f, NearEase * 0.5f), TestNearGrain * Math.Max(1f, Math.Min(NearEase, 3f)), TestNearRide > 0.5f, WeatherSurfaces.Lightning.Active);
            context.PixelShader.SetShaderResource(8, null);
            context.PixelShader.SetConstantBuffer(4, null);
        }

        // ---- the passes -----------------------------------------------------------------------------------------------

        [StructLayout(LayoutKind.Sequential)]
        private struct OneNumbers
        {
            public Vector4 Size, Grid, Many, Rule, Light, Last, Tile, Rain, Look, WasRight, WasUp, WasBack, WasAt, Firm;
        }

        // (What the card's clock says of a stretch of work: how fast it ticks, and whether it was steady.)
        [StructLayout(LayoutKind.Sequential)]
        private struct NearSpan
        {
            public long Frequency;
            public int Disjoint;
            public int Spare;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RainPartNumbers
        {
            public Vector4 Share, Blown, Deep, Grid;
        }

        private sealed class NearRays : IDisposable
        {
            private const int Bins = 192, Late = 4;
            // The walk's counts: 64 words of its own, then three for each photograph of the map's (what it holds: CSNear, MapPlan.Told).
            private const int SumWords = 64 + 3 * MapPlan.MostShots;
            // Read-only inputs to UpdateSubresource and SetShaderResources. The driver copies them on each call.
            private static readonly int[] EmptySums = new int[SumWords], EmptyBins = new int[Bins];
            private static readonly int[] EmptyArgs = { 0, 1, 1, 0, 6, 0, 0, 0 };    // zero groups and rows, six corners per row
            private static readonly ShaderResourceView[] NoInputs = new ShaderResourceView[64];
            private readonly int Widest;                        // how wide the first squares are, pixels

            // One picture of the answers: a place for each corner there can be at one spacing.
            private sealed class Level : IDisposable
            {
                public int Step, Across, Down;
                public readonly Texture2D[] Tex = new Texture2D[6];
                public readonly ShaderResourceView[] See = new ShaderResourceView[6];
                public readonly UnorderedAccessView[] To = new UnorderedAccessView[6];
                public Texture2D Cut;
                public ShaderResourceView CutSee;
                public UnorderedAccessView CutTo;
                public Texture2D Was;                       // which of its squares were cut a frame ago
                public ShaderResourceView WasSee;
                public UnorderedAccessView WasTo;

                public void Dispose()
                {
                    for (int n = 0; n < 6; n++) { See[n]?.Dispose(); To[n]?.Dispose(); Tex[n]?.Dispose(); }
                    CutSee?.Dispose(); CutTo?.Dispose(); Cut?.Dispose();
                    WasSee?.Dispose(); WasTo?.Dispose(); Was?.Dispose();
                }
            }

            private sealed class Tile : IDisposable
            {
                public int Step, Across, Down;
                public Texture2D Tex;
                public RenderTargetView To;
                public ShaderResourceView See;
                public void Dispose() { See?.Dispose(); To?.Dispose(); Tex?.Dispose(); }
            }

            public readonly int Wide, Tall, Finest;
            private readonly Level[] _levels;
            private int _use;                                   // so many of them are in use, the widest first (Coarse)
            private readonly Tile[] _tiles = new Tile[4];       // 4, 8, 16 and 32 pixels wide
            private readonly PixelShader _tile, _nextTile, _rainSoft, _rainSoftWide;
            private readonly PixelShader _draw, _drawStruck;
            private readonly FlashBox _flash;
            private bool _struck;                               // the last frame drawn has a flash in it
            public PixelShader Draw => _struck ? _drawStruck : _draw;
            private readonly ComputeShader _cut, _spread, _walkList, _walkPlain, _far, _pattern, _wish, _enough;
            private readonly Level _told;                       // the rays' own answers, each at its place among the finest corners (two lots)
            private const int ListMost = 524288;
            private readonly Buffer _numbers, _list, _args, _asked, _sums, _sumsRead, _shots;
            private readonly UnorderedAccessView _sumsTo, _shotsTo;
            private readonly ComputeShader _dummy;
            private readonly List<double>[] _lotMs = { new List<double>(), new List<double>(), new List<double>(), new List<double>() };
            private readonly List<double> _rainMs = new List<double>();
            private readonly long[] _counted = new long[26];
            private int _countedRuns;
            private readonly ShaderResourceView _listSee, _argsSee;
            private readonly UnorderedAccessView _listTo, _argsTo, _toldTo;
            private readonly Buffer[] _toldRead = new Buffer[Late], _sumsLate = new Buffer[Late];
            private readonly Texture2D[] _rainTex = new Texture2D[6];
            private readonly RenderTargetView[] _rainTo = new RenderTargetView[6];
            private readonly ShaderResourceView[] _rainSee = new ShaderResourceView[6];
            private int _rainWide, _rainTall, _rainCell;        // (as "Rain volume detail" has them: RainSized)
            // (The rain for some of its cells each frame, PerfPage.Rain: the cells just worked out, side by side, and the whole of a frame ago as walked. Made when first asked for, and kept.)
            private readonly Texture2D[] _partTex = new Texture2D[3], _oldTex = new Texture2D[3];
            private readonly RenderTargetView[] _partTo = new RenderTargetView[3], _oldTo = new RenderTargetView[3];
            private readonly ShaderResourceView[] _partSee = new ShaderResourceView[3], _oldSee = new ShaderResourceView[3];
            private readonly PixelShader[] _rainBy = new PixelShader[9];     // (RainEntries, without dust and drifting snow and then with them)
            private bool _rainDrifts, _rainBlows;
            private int _rainStill = 600;                       // frames since snow last blew over the ground
            private readonly ComputeShader _rainGrid;           // how hard it rains and how it is lit, on a coarse grid before the camera (CSRainGrid): three pictures with depth, made when it first rains and kept
            private readonly Texture3D[] _gridTex = new Texture3D[3];
            private readonly ShaderResourceView[] _gridSee = new ShaderResourceView[3];
            private readonly UnorderedAccessView[] _gridTo = new UnorderedAccessView[3];
            private readonly int _gridCell, _gridWide, _gridTall;
            private const int GridDeep = 68;                    // (as far as the walk's 96 steps go, 50 km on a planet of 60)
            private readonly Buffer _rainPartNumbers;
            private readonly Texture3D[] _dice = new Texture3D[2];              // the gusts' two noises (Dice)
            private readonly ShaderResourceView[] _diceSee = new ShaderResourceView[2];
            private int _rainTurn;
            private bool _rainKept;                             // the rain's pictures are of the last frame
            public Vector3 Blown;                               // how far the wind has carried what falls since the last frame, metres (set before Run)
            private readonly string _text;                      // what the shaders are built from
            private OneNumbers _n;
            private int _runs;
            private readonly long[] _sourceFrame = new long[Late];
            private readonly Query[] _copied = new Query[Late];
            private readonly bool[] _hasDistance = new bool[Late];
            private readonly Level _wasFar;                     // the widest squares' distances, a frame ago (picture 5 alone)
            private Vector4 _wasRight, _wasUp, _wasBack;        // the camera of the last frame, and where the squares' first corner stood then
            private bool _was;
            private float _x, _y;                               // how far left of and above the window the first corner stands, pixels
            private float _jogged;                              // (the checks: TestNearJog)
            public float GridX => _x;
            public float GridY => _y;
            public float Distance;                              // how far off the cloud is that most of the window shows, metres (0: none known)
            public bool Waits;                                  // (the checks: what the card found is waited for, and not read some frames later)
            public Action<string> Mark;                         // told after each part, for the timings
            // (Set by the joiner's CloudDraw.Frame when the map is on: so many places of the map's photographs at the head of the first lot, walked through the map's
            // MapLine; where their answers go; and what else the walk is lent besides what the pixel stage has bound: MapShots, Cut, the contract's constants.)
            public int MapPlaces;
            public UnorderedAccessView MapShotsTo;
            public Action<DeviceContext, bool> Lent;

            // steps: how wide the squares are, one size after the other, pixels: each a half or a quarter of the one before.
            public NearRays(Device device, int wide, int tall, int[] steps)
            {
                _text = NearText;
                Wide = wide;
                Tall = tall;
                Widest = steps[0];
                Finest = steps[steps.Length - 1];
                                int count = steps.Length;
                // (One square more than the window holds each way: the squares are moved by up to a whole one. And the window need be no whole number of them.)
                int squaresX = (wide + 2 * Widest - 1) / Widest, squaresY = (tall + 2 * Widest - 1) / Widest;
                _levels = new Level[count];
                _use = count;
                for (int k = 0; k < count; k++)
                {
                    Level l = Answers(device, steps[k], squaresX * (Widest / steps[k]) + 1, squaresY * (Widest / steps[k]) + 1);
                    if (k < count - 1)
                    {
                        l.Cut = GpuMemory.Made(new Texture2D(device, Of(l.Across, l.Down, Format.R8_UInt, BindFlags.ShaderResource | BindFlags.UnorderedAccess)), "CloudDrawNear.l.Cut");
                        l.CutSee = new ShaderResourceView(device, l.Cut);
                        l.CutTo = new UnorderedAccessView(device, l.Cut);
                        l.Was = GpuMemory.Made(new Texture2D(device, Of(l.Across, l.Down, Format.R8_UInt, BindFlags.ShaderResource | BindFlags.UnorderedAccess)), "CloudDrawNear.l.Was");
                        l.WasSee = new ShaderResourceView(device, l.Was);
                        l.WasTo = new UnorderedAccessView(device, l.Was);
                    }

                    _levels[k] = l;
                }

                for (int k = 0; k < _tiles.Length; k++)
                {
                    int step = 4 << k;
                    var t = new Tile { Step = step, Across = (wide + step - 1) / step, Down = (tall + step - 1) / step };
                    t.Tex = GpuMemory.Made(new Texture2D(device, Of(t.Across, t.Down, Format.R32G32_Float, BindFlags.ShaderResource | BindFlags.RenderTarget)), "CloudDrawNear.t.Tex");
                    t.To = new RenderTargetView(device, t.Tex);
                    t.See = new ShaderResourceView(device, t.Tex);
                    _tiles[k] = t;
                }

                _told = Answers(device, _levels[count - 1].Step, _levels[count - 1].Across, _levels[count - 1].Down);
                _wasFar = Answers(device, _levels[0].Step, _levels[0].Across, _levels[0].Down, 5);

                Level last = _levels[count - 1];
                int most = last.Across * last.Down;
                // (The list of lines, both kinds, as near-far-plan.md 5.2 has it: 524,288 entries of 16 bytes. The counts of the walk, and the map's packed answers, which CSNear writes.)
                _list = GpuMemory.Made(new Buffer(device, new BufferDescription { SizeInBytes = ListMost * 16, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 16 }), "CloudDrawNear.list");
                _sums = GpuMemory.Made(new Buffer(device, new BufferDescription { SizeInBytes = SumWords * 4, Usage = ResourceUsage.Default, BindFlags = BindFlags.UnorderedAccess, OptionFlags = ResourceOptionFlags.BufferAllowRawViews }), "CloudDrawNear.sums");
                _sumsTo = Raw(device, _sums, SumWords);
                _sumsRead = GpuMemory.Made(new Buffer(device, new BufferDescription { SizeInBytes = SumWords * 4, Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read }), "CloudDrawNear.sumsRead");
                _shots = GpuMemory.Made(new Buffer(device, new BufferDescription { SizeInBytes = 40 * 5184 * 16, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 16 }), "CloudDrawNear.shots");
                _shotsTo = new UnorderedAccessView(device, _shots);
                _listSee = new ShaderResourceView(device, _list);
                _listTo = new UnorderedAccessView(device, _list);
                _args = GpuMemory.Made(new Buffer(device, new BufferDescription { SizeInBytes = 32, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess, OptionFlags = ResourceOptionFlags.DrawIndirectArguments | ResourceOptionFlags.BufferAllowRawViews }), "CloudDrawNear.args");
                _argsSee = new ShaderResourceView(device, _args, new ShaderResourceViewDescription { Format = Format.R32_Typeless, Dimension = ShaderResourceViewDimension.ExtendedBuffer, BufferEx = new ShaderResourceViewDescription.ExtendedBufferResource { FirstElement = 0, ElementCount = 8, Flags = ShaderResourceViewExtendedBufferFlags.Raw } });
                _argsTo = Raw(device, _args, 8);
                _asked = GpuMemory.Made(new Buffer(device, new BufferDescription { SizeInBytes = Bins * 4, Usage = ResourceUsage.Default, BindFlags = BindFlags.UnorderedAccess, OptionFlags = ResourceOptionFlags.BufferAllowRawViews }), "CloudDrawNear.asked");
                _toldTo = Raw(device, _asked, Bins);
                for (int n = 0; n < Late; n++)
                {
                    _copied[n] = new Query(device, new QueryDescription { Type = QueryType.Event });
                    _sumsLate[n] = GpuMemory.Made(new Buffer(device, new BufferDescription { SizeInBytes = SumWords * 4, Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read }), "CloudDrawNear.sumsLate[]");
                    _toldRead[n] = GpuMemory.Made(new Buffer(device, new BufferDescription { SizeInBytes = Bins * 4, Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read }), "CloudDrawNear.toldRead[]");
                }
                _numbers = GpuMemory.Made(new Buffer(device, Marshal.SizeOf(typeof(OneNumbers)), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "CloudDrawNear.numbers");

                // Rain shafts, dust and drift already average 4x4 jittered walks. Keep
                // their ray count near 640x360 at 4K, independently of frame rate.
                // Individual drops and the cloud edge reconstruction stay full size.
                RainSized(device);
                _gridCell = Sky.WeatherPixelStep(wide, tall) * 12;
                _gridWide = (wide + _gridCell - 1) / _gridCell;
                _gridTall = (tall + _gridCell - 1) / _gridCell;
                _rainGrid = Compute(device, "CSRainGrid", RainGridText);

                Dice(device, Gusts.Broad, out _dice[0], out _diceSee[0]);
                Dice(device, Gusts.Fine, out _dice[1], out _diceSee[1]);

                _tile = Pixel(device, "PSOneTile");
                _nextTile = Pixel(device, "PSOneTiles");
                for (int n = 0; n < 6; n++)
                    _rainBy[n] = Pixel(device, RainEntries[n % 3], RainText(n / 3));
                _rainPartNumbers = GpuMemory.Made(new Buffer(device, Marshal.SizeOf(typeof(RainPartNumbers)), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "CloudDrawNear.rainPartNumbers");
                _rainSoft = Pixel(device, "PSOneRainSoft", DrawText(0));
                _rainSoftWide = Pixel(device, "PSOneRainSoftWide", DrawText(0));
                _draw = Pixel(device, "PSDraw", DrawText(0));
                _drawStruck = Pixel(device, "PSDraw", DrawText(1));
                _flash = new FlashBox(device);
                _cut = Compute(device, "CSOneCut");
                _spread = Compute(device, "CSOneSpread");
                _walkList = Compute(device, "CSNear");
                _walkPlain = Compute(device, "CSNear", PlainText);
                _far = Compute(device, "CSOneFar");
                _dummy = Compute(device, "CSNearDummy");
                _pattern = Compute(device, "CSNearPattern");
                _wish = Compute(device, "CSNearWish");
                _enough = Compute(device, "CSNearEnough");
            }

            // The throws of the dice behind one of the gusts' two noises, a place of a picture with depth for each. (Read there, blended by the card: worked out in the shader, eight throws for each noise,
            // the sheets the gusts make in the rain were the dearest thing in it.)
            private static void Dice(Device device, int period, out Texture3D tex, out ShaderResourceView see)
            {
                ushort[] throws = Gusts.Throws(period);
                fixed (ushort* first = throws)
                    tex = GpuMemory.Made(new Texture3D(device, new Texture3DDescription { Width = period, Height = period, Depth = period, MipLevels = 1, Format = Format.R16_UNorm, Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource },
                        new[] { new SharpDX.DataBox((IntPtr)first, period * 2, period * period * 2) }), "CloudDrawNear.dice[]");
                see = new ShaderResourceView(device, tex);
            }

            // The rain's pictures, a place for each cell of so many pixels, made again whenever that has changed ("Rain volume detail" of the PERFORMANCE page; 6 pixels at 3840 x 2160 at its top).
            private void RainSized(Device device)
            {
                // (Snow blown over the ground is a band a few pixels high along the horizon, and wider cells made dashes of it: while it blows they go no further than the first step down.)
                float wider = PerfPage.Value(PerfPage.RainFine);
                if (_rainBlows) wider = Math.Min(wider, 4f / 3f);
                int cell = Math.Max((int)Math.Round(Sky.WeatherPixelStep(Wide, Tall) * 2 * wider), 1);
                if (cell == _rainCell) return;
                RainGone();
                _rainCell = cell;
                _rainWide = (Wide + cell - 1) / cell;
                _rainTall = (Tall + cell - 1) / cell;
                for (int n = 0; n < 6; n++)
                    Target(device, _rainWide, _rainTall, n % 3 == 1 ? Format.R32G32B32A32_Float : Format.R16G16B16A16_Float, out _rainTex[n], out _rainTo[n], out _rainSee[n]);
                _rainKept = false;
            }

            private bool RainWide => _rainCell > Sky.WeatherPixelStep(Wide, Tall) * 2;     // (its cells are wider than at the top of that row)

            private void RainGone()
            {
                for (int n = 0; n < 6; n++) { _rainSee[n]?.Dispose(); _rainTo[n]?.Dispose(); _rainTex[n]?.Dispose(); _rainTex[n] = null; }
                for (int n = 0; n < 3; n++)
                {
                    _partSee[n]?.Dispose(); _partTo[n]?.Dispose(); _partTex[n]?.Dispose(); _partTex[n] = null;
                    _oldSee[n]?.Dispose(); _oldTo[n]?.Dispose(); _oldTex[n]?.Dispose(); _oldTex[n] = null;
                }
            }

            // The pictures of one spacing's answers: all six, or the one named alone.
            private static Level Answers(Device device, int step, int across, int down, int only = -1)
            {
                var l = new Level { Step = step, Across = across, Down = down };
                for (int n = 0; n < 6; n++)
                {
                    if (only >= 0 && n != only) continue;
                    // (4: E, how much of the map's far cloud shows past the near one, one number.)
                    l.Tex[n] = GpuMemory.Made(new Texture2D(device, Of(across, down, n == 1 ? Format.R32G32B32A32_Float : Format.R16G16B16A16_Float, BindFlags.ShaderResource | BindFlags.UnorderedAccess)), "CloudDrawNear.l.Tex[]");
                    l.See[n] = new ShaderResourceView(device, l.Tex[n]);
                    l.To[n] = new UnorderedAccessView(device, l.Tex[n]);
                }

                return l;
            }

            private static Texture2DDescription Of(int wide, int tall, Format format, BindFlags binds) => new Texture2DDescription
            {
                Width = wide, Height = tall, ArraySize = 1, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = binds,
            };

            private static UnorderedAccessView Raw(Device device, Buffer buffer, int count) => new UnorderedAccessView(device, buffer, new UnorderedAccessViewDescription
            {
                Format = Format.R32_Typeless, Dimension = UnorderedAccessViewDimension.Buffer, Buffer = new UnorderedAccessViewDescription.BufferResource { FirstElement = 0, ElementCount = count, Flags = UnorderedAccessViewBufferFlags.Raw },
            });

            private PixelShader Pixel(Device device, string entry, string text = null)
            {
                using (ShaderBin.Built built = ShaderBin.Compile(text ?? _text, entry, "ps_5_0"))
                    return new PixelShader(device, built.Bytecode);
            }

            private ComputeShader Compute(Device device, string entry, string text = null)
            {
                using (ShaderBin.Built built = ShaderBin.Compile(text ?? _text, entry, "cs_5_0"))
                    return new ComputeShader(device, built.Bytecode);
            }

            public void Dispose()
            {
                foreach (Level l in _levels) l.Dispose();
                _told?.Dispose(); _wasFar?.Dispose(); _pattern?.Dispose(); _wish?.Dispose(); _enough?.Dispose();
                foreach (Tile t in _tiles) t.Dispose();
                foreach (IDisposable d in new IDisposable[] { _tile, _nextTile, _rainPartNumbers, _rainSoft, _rainSoftWide, _draw, _drawStruck, _flash, _cut, _spread, _walkList, _walkPlain, _far, _numbers, _listSee, _listTo, _argsSee, _argsTo, _toldTo, _list, _args, _asked, _dummy, _sumsTo, _sums, _sumsRead, _shotsTo, _shots }) d?.Dispose();
                foreach (Buffer b in _toldRead) b.Dispose();
                foreach (Buffer b in _sumsLate) b.Dispose();
                foreach (Query done in _copied) done?.Dispose();
                _argsRead?.Dispose();
                foreach (PixelShader one in _rainBy) one?.Dispose();
                _rainGrid?.Dispose();
                for (int n = 0; n < 3; n++) { _gridSee[n]?.Dispose(); _gridTo[n]?.Dispose(); _gridTex[n]?.Dispose(); }
                RainGone();
                for (int n = 0; n < 2; n++) { _diceSee[n]?.Dispose(); _dice[n]?.Dispose(); }
            }

            // How many rays the last frame's passes walked, spacing by spacing (the checks: it waits for the card).
            public int[] Rays;
            private Buffer _argsRead;

            private void Tally(DeviceContext c, int level)
            {
                if (!Waits) return;
                if (_argsRead == null)
                    _argsRead = GpuMemory.Made(new Buffer(c.Device, new BufferDescription { SizeInBytes = 32, Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read }), "CloudDrawNear.argsRead");
                if (Rays == null) Rays = new int[_levels.Length];
                c.CopyResource(_args, _argsRead);
                SharpDX.DataBox box = c.MapSubresource(_argsRead, 0, MapMode.Read, MapFlags.None);
                Rays[level] = ((int*)box.DataPointer)[3];
                c.UnmapSubresource(_argsRead, 0);
            }

            // The compute stage is handed what the pixel stage reads (the maps of the cloud, the light volume, the air grid, the game's shadows), all but the game's depth: no ray knows of that.
            private static void Lend(DeviceContext c)
            {
                ShaderResourceView[] seen = c.PixelShader.GetShaderResources(0, 64);
                seen[1]?.Dispose();
                seen[1] = null;
                c.ComputeShader.SetShaderResources(0, seen);
                foreach (ShaderResourceView one in seen) one?.Dispose();
                SamplerState[] samplers = c.PixelShader.GetSamplers(0, 8);
                for (int n = 0; n < samplers.Length; n++)
                {
                    c.ComputeShader.SetSampler(n, samplers[n]);
                    samplers[n]?.Dispose();
                }

                Buffer[] buffers = c.PixelShader.GetConstantBuffers(0, 7);
                for (int n = 0; n < buffers.Length; n++)
                {
                    c.ComputeShader.SetConstantBuffer(n, buffers[n]);
                    buffers[n]?.Dispose();
                }
            }

            private void Put(DeviceContext c) => c.UpdateSubresource(ref _n, _numbers);

            private void See(DeviceContext c, Level l)
            {
                for (int n = 0; n < 6; n++) c.ComputeShader.SetShaderResource(70 + n, l?.See[n]);
            }

            private void To(DeviceContext c, Level l, bool lists)
            {
                for (int n = 0; n < 4; n++) c.ComputeShader.SetUnorderedAccessView(n, l?.To[n]);
                c.ComputeShader.SetUnorderedAccessView(4, l?.To[5]);
                c.ComputeShader.SetUnorderedAccessView(5, lists ? l?.To[4] : null);     // (E: at u5 while the pictures are filled, at u7 for the walk)
                c.ComputeShader.SetUnorderedAccessView(6, lists ? _listTo : null);
                c.ComputeShader.SetUnorderedAccessView(7, lists ? _argsTo : null);
            }

            private Tile TileOf(int step)
            {
                foreach (Tile t in _tiles) if (t.Step >= step) return t;
                return _tiles[_tiles.Length - 1];
            }

            private void Solids(DeviceContext c, Tile t)
            {
                c.ComputeShader.SetShaderResource(76, t.See);
                _n.Tile = new Vector4(t.Across, t.Down, t.Step, 0f);
            }

            /// <summary>
            /// The cloud's picture for this frame, ready for Draw. Everything the walk reads but the game's depth must be set for the pixel stage already. `solid`: the game's depth, or null where nothing is drawn;
            /// `layerTop`: how far from the planet's middle the layer ends that cloud stands in; `moved`: where the camera was a frame ago, from where it is; `wasForward`: which way it looked.
            /// </summary>
            public void Run(DeviceContext c, ref Constants held, ShaderResourceView solid, float layerTop, Vector3 moved, Vector3 wasForward, float tolerance, float firm, float grain, bool ride, bool lightning)
            {
                Constants data = held;
                data.Shift = new Vector4(0f, 0f, 1f / Wide, 1f / Tall);
                data.Real = new Vector4(1f, 0f, 0f, 1f);
                data.TuneD.Y = 0f;
                data.TuneD.Z = 0f;
                data.TuneD.W = 1f;
                data.Span.W = 0f;
                c.UpdateSubresource(ref data, _constants);
                float pixel = data.Lens.X * 2f / Wide, sunny = Math.Max(data.SunGives.X * 0.3f + data.SunGives.Y * 0.5f + data.SunGives.Z * 0.2f, 1e-6f);
                if (ride)
                    Ride(ref data, moved, wasForward, pixel);
                else
                    _x = _y = 0f;
                if (TestNearJog != 0f)
                {
                    _jogged += TestNearJog;
                    _x = _jogged - (float)Math.Floor(_jogged / Widest) * Widest;
                    _y = 0.618f * _jogged - (float)Math.Floor(0.618f * _jogged / Widest) * Widest;
                }
                // (For a recording: what the squares go along with and where their first corner stands, and how much is let pass before a square is cut. A corner that leaps about
                // from frame to frame while the view is steady, or ride_m of a metre or so, is the squares riding with the wrong thing; tolerance over the setting's is the governor.)
                if (PerfTrace.On)
                    PerfTrace.Put("near_grid", "ride_m,corner_x,corner_y,tolerance,ease,moved_m", Distance, _x, _y, tolerance, NearEase, moved.Length());
                bool blows = data.Drifty.X > 0.001f;
                _rainDrifts = data.Dusty.X > 0f || blows;
                // (Taken as blowing for some seconds after it last did: wind that comes and goes about the strength that lifts snow had the pictures made anew, at another size, every time.)
                _rainStill = blows ? 0 : Math.Min(_rainStill + 1, 600);
                _rainBlows = _rainStill < 600;
                RainSized(c.Device);
                bool rains = data.Tall.Y > 0.001f || data.Dusty.X > 0f || data.Drifty.X > 0.001f;      // (the rain's picture has the dust in the air in it too, DustAir.hlsl, and the snow blown over the ground, DriftOn)
                Level last = _levels[_use - 1];
                bool lots = TestNearLots < 3.5f;
                _n = new OneNumbers
                {
                    Size = new Vector4(Wide, Tall, 1f / Wide, 1f / Tall),
                    Rule = new Vector4(tolerance, grain, layerTop, pixel),
                    Light = new Vector4(0.8f / sunny, 0.5f, lightning ? 1f : 0f, solid != null ? 1f : 0f),       // (z: for the rain and the lay; the rays themselves walk as if there were no flash)
                    Last = new Vector4(last.Across, last.Down, last.Step, lots ? 1f : 0f),
                    Rain = new Vector4(rains ? _rainWide : 0f, _rainTall, _rainCell, RainWide ? 1f : 0f),
                    Look = new Vector4(Math.Max(Math.Min(TestNearLooks, LooksAt[PerfPage.At(PerfPage.CloudCoarse)]), 1f), Math.Max(Math.Min(TestNearDummy, 400000f), 0f), TestNearDummyLong, 0f),
                    WasRight = _wasRight,
                    WasUp = _wasUp,
                    WasBack = new Vector4(_wasBack.X, _wasBack.Y, _wasBack.Z, _was && moved.LengthSquared() < 4e6f ? 1f : 0f),
                    WasAt = new Vector4(moved, Distance),
                    Firm = new Vector4(firm, Widest, TestNearLots > 2.5f ? 0f : 24000f * Math.Max(WeatherState.DrawDetail, 0.25f) * Wide * Tall / 3.93e6f, _lastLensX > 0f ? data.Lens.X / _lastLensX : 1f),
                };
                if (MapPlaces > 0)
                    _n.Look = new Vector4(_n.Look.X, MapPlaces, 0f, 1f);
                int dummies = (int)_n.Look.Y, dummyLot = TestNearDummyLot > 0.5f && MapPlaces <= 0 ? _levels.Length - 1 : 0;
                c.UpdateSubresource(EmptySums, _sums);
                c.PixelShader.SetConstantBuffer(7, _numbers);
                c.ComputeShader.SetConstantBuffer(7, _numbers);

                // What the game drew, tile by tile: the furthest and the nearest of it.
                if (solid != null)
                {
                    c.PixelShader.SetShaderResource(1, solid);
                    for (int k = 0; k < _tiles.Length; k++)
                    {
                        Tile t = _tiles[k], before = _tiles[Math.Max(k - 1, 0)];
                        _n.Tile = new Vector4(before.Across, before.Down, before.Step, 0f);
                        Put(c);
                        c.OutputMerger.SetRenderTargets((DepthStencilView)null, t.To);
                        c.Rasterizer.SetViewport(0, 0, t.Across, t.Down);
                        c.PixelShader.SetShaderResource(76, k > 0 ? before.See : null);
                        c.PixelShader.Set(k > 0 ? _nextTile : _tile);
                        c.Draw(3, 0);
                    }

                    c.OutputMerger.SetRenderTargets((RenderTargetView)null);
                    c.PixelShader.SetShaderResource(76, null);
                    Mark?.Invoke("what is solid, tile by tile");
                    GpuTime.Detail(c, "depth tiles");
                }

                // (The rain's walk stops at what the game drew, as the old drawing's did: it reads the depth itself, Solid in RainOnly. Until 17 December
                // the depth was taken away before this pass, so the rain was walked on through every hill to the smooth ball of the low ground, and only
                // the rule of thumb in OneTake, from where the rain on a line begins and where its middle is, cut it per pixel: the rain behind a hill
                // showed on the hill in the shapes of its cells, the owner's boxes and slabs of rain through the terrain.)
                c.PixelShader.SetShaderResource(1, solid);
                if (rains && !FrameTest.Skips(FrameTest.VolumeRain))        // (left out, the picture of it as it was last drawn is read)
                {
                    // (The PERFORMANCE page's "Rain volume refresh": at its top every cell is worked out, as always.)
                    int every = _rainKept && _n.WasBack.W > 0.5f ? (int)PerfPage.Value(PerfPage.Rain) : 1;
                    if (Waits && TestNearTimes > 0f)
                    {
                        Constants told = data;
                        Timed(c, _rainMs, (int)TestNearTimes, () => Rain(c, ref told, every));
                    }
                    else
                        Rain(c, ref data, every);
                    c.OutputMerger.SetRenderTargets((RenderTargetView)null);
                    for (int n = 0; n < 3; n++) c.PixelShader.SetShaderResource(80 + n, null);
                    Mark?.Invoke("the rain in the air");
                    GpuTime.Detail(c, "volume rain");
                    _rainKept = true;
                }
                else
                    _rainKept = false;

                c.PixelShader.SetShaderResource(1, null);

                Lend(c);
                Lent?.Invoke(c, true);
                _struck = lightning;
                if (lightning)
                {
                    // The cloud between the flash and what is round it, for the lay (CloudDrawFlash.hlsl); and then the rays are walked without the flash: they are the near cloud's alone, and are laid where cloud that is dark asks for them.
                    _flash.Fill(c, data);
                    Mark?.Invoke("the cloud round the flash");
                    GpuTime.Detail(c, "cloud round the flash");
                    Constants dark = data;
                    dark.FlashAt0.W = dark.FlashAt1.W = 0f;
                    c.UpdateSubresource(ref dark, _constants);
                    _n.Light.Z = 0f;
                }

                if (lots)
                    Lots(c, dummies, ride);
                for (int k = 0; k < _use && !lots; k++)
                {
                    Level l = _levels[k], before = k > 0 ? _levels[k - 1] : null;
                    if (before != null)
                    {
                        // Which squares are cut.
                        _n.Grid = new Vector4(_x, _y, before.Step, k > 1 ? _levels[k - 2].Step : 0f);
                        _n.Many = new Vector4(before.Across, before.Down, k > 1 ? _levels[k - 2].Across : 1f, k > 1 ? _levels[k - 2].Down : 1f);
                        Solids(c, TileOf(before.Step));
                        Put(c);
                        See(c, before);
                        c.ComputeShader.SetShaderResource(77, k > 1 ? _levels[k - 2].CutSee : null);
                        c.ComputeShader.SetUnorderedAccessView(0, before.CutTo);
                        c.ComputeShader.Set(_cut);
                        c.Dispatch((before.Across + 7) / 8, (before.Down + 7) / 8, 1);
                        c.ComputeShader.SetUnorderedAccessView(0, null);
                        c.ComputeShader.SetShaderResource(77, before.CutSee);
                    }

                    // The next picture filled from the one before, and the rays wanted in it.
                    _n.Grid = new Vector4(_x, _y, l.Step, before?.Step ?? 0f);
                    _n.Many = new Vector4(l.Across, l.Down, before?.Across ?? 1f, before?.Down ?? 1f);
                    Solids(c, TileOf(l.Step * 2));
                    Put(c);
                    // (For proof R1: the first lot begins with the made-up lines of the map's kind; the near rays are put after them.)
                    c.UpdateSubresource(k == dummyLot && dummies > 0 ? new[] { (dummies + 63) / 64, 1, 1, dummies, 6, 0, 0, 0 } : EmptyArgs, _args);
                    See(c, before);
                    To(c, l, true);
                    if (k == dummyLot && dummies > 0)
                    {
                        c.ComputeShader.Set(_dummy);
                        c.Dispatch((dummies + 63) / 64, 1, 1);
                    }

                    c.ComputeShader.Set(_spread);
                    c.Dispatch((l.Across + 7) / 8, (l.Down + 7) / 8, 1);
                    To(c, null, false);
                    Mark?.Invoke("which rays, " + l.Step + " pixels");

                    // Those rays.
                    c.ComputeShader.SetShaderResource(78, _argsSee);
                    c.ComputeShader.SetShaderResource(65, _listSee);
                    To(c, l, false);
                    c.ComputeShader.SetUnorderedAccessView(5, _sumsTo);
                    c.ComputeShader.SetUnorderedAccessView(6, MapShotsTo ?? _shotsTo);
                    c.ComputeShader.SetUnorderedAccessView(7, l.To[4]);
                    c.ComputeShader.Set(Scattered ? _walkList : _walkPlain);
                    Walk(c, k);
                    To(c, null, false);
                    c.ComputeShader.SetShaderResource(78, null);
                    c.ComputeShader.SetShaderResource(65, null);
                    c.ComputeShader.SetShaderResource(77, null);
                    Mark?.Invoke("the rays, " + l.Step + " pixels");
                    Tally(c, k);

                    if (k == 0 && ride)
                    {
                        // How far off the cloud is, for the squares to go along with it.
                        See(c, l);
                        c.UpdateSubresource(EmptyBins, _asked);
                        c.ComputeShader.SetUnorderedAccessView(7, _toldTo);
                        c.ComputeShader.Set(_far);
                        c.Dispatch((l.Across + 7) / 8, (l.Down + 7) / 8, 1);
                        c.ComputeShader.SetUnorderedAccessView(7, null);
                        c.CopyResource(_asked, _toldRead[_runs % Late]);
                    }
                }

                // Nothing of ours left bound.
                See(c, null);
                c.ComputeShader.SetShaderResource(76, null);
                c.ComputeShader.SetShaderResources(0, NoInputs);
                c.ComputeShader.SetConstantBuffer(7, null);
                Lent?.Invoke(c, false);
                c.ComputeShader.Set(null);
                if (lightning)
                {
                    c.UpdateSubresource(ref data, _constants);
                    _n.Light.Z = 1f;
                }

                _n.Grid = new Vector4(_x, _y, last.Step, 0f);
                Put(c);
                _wasRight = new Vector4(data.Right.X, data.Right.Y, data.Right.Z, _x);
                _wasUp = new Vector4(data.Up.X, data.Up.Y, data.Up.Z, _y);
                _wasBack = data.Back;
                _lastLensX = data.Lens.X;
                _was = lots;
                // What the walk counted: for the governor, some frames late (Work).
                int slot = _runs % Late;
                _sourceFrame[slot] = PerfTrace.On ? PerfTrace.Frame : 0;
                _hasDistance[slot] = ride;
                c.CopyResource(_sums, _sumsLate[slot]);
                // The event covers the histogram and the counts. Drop late feedback
                // together so the governor never pairs it with another frame's cost.
                c.End(_copied[slot]);
                _runs++;
                if (Waits && ride) Asked(c);
                if (Waits)
                    Counted(c);
            }

            /// <summary>
            /// How many of the finest spacings are left out of this frame ("Cloud coarseness" of the PERFORMANCE page): the cloud's picture is then the one twice as coarse for each. Before Run.
            /// </summary>
            public void Coarse(DeviceContext c, int leave)
            {
                int use = Math.Max(_levels.Length - leave, Math.Min(_levels.Length, 2));
                // (Back at the finest: which of the squares before them were cut was noted some time ago. None are taken to have been; those that want cutting are found in this frame and walked in the next, or at once if they are many.)
                for (int k = _use - 1; k <= use - 2; k++)
                    c.ClearUnorderedAccessView(_levels[k].CutTo, new SharpDX.Mathematics.Interop.RawInt4(0, 0, 0, 0));
                _use = use;
            }

            /// <summary>A frame went by without a drawing: what is kept is not of the frame before the next one.</summary>
            public void Rested() => _rainKept = false;

            /// <summary>For the checks: how many places of the rain's picture hold what is not a number, or a distance that is not on the line (behind the camera, or past its end), and the furthest.</summary>
            public string RainSound(DeviceContext c)
            {
                int none = 0, off = 0, rains = 0, skies = 0, skyNone = 0, skyEndless = 0;
                float most = 0f;
                Texture2DDescription light = _rainTex[0].Description, at = _rainTex[1].Description;
                foreach (bool where in new[] { false, true })
                {
                    Texture2DDescription d = where ? at : light;
                    d.Usage = ResourceUsage.Staging; d.BindFlags = BindFlags.None; d.CpuAccessFlags = CpuAccessFlags.Read; d.OptionFlags = ResourceOptionFlags.None;
                    using (var copy = new Texture2D(c.Device, d))
                    {
                        c.CopyResource(_rainTex[where ? 1 : 0], copy);
                        SharpDX.DataBox box = c.MapSubresource(copy, 0, MapMode.Read, MapFlags.None);
                        for (int y = 0; y < _rainTall; y++)
                        {
                            byte* row = (byte*)box.DataPointer + y * box.RowPitch;
                            for (int x = 0; x < _rainWide; x++)
                            {
                                if (!where)
                                {
                                    ushort* h = (ushort*)row + 4 * x;
                                    if ((h[0] & 0x7c00) == 0x7c00 || (h[1] & 0x7c00) == 0x7c00 || (h[2] & 0x7c00) == 0x7c00 || (h[3] & 0x7c00) == 0x7c00) none++;
                                    if (h[3] > 0x1818 && h[3] < 0x7c00) rains++;        // (hides over 0.002)
                                    continue;
                                }
                                float* f = (float*)row + 4 * x;
                                float sum = f[0] + f[1] + f[2];
                                bool sky = f[3] > 1e6f;
                                if (sky) skies++;
                                if (float.IsNaN(sum) || float.IsInfinity(sum))
                                {
                                    none++;
                                    if (sky) { skyNone++; if (float.IsInfinity(f[1])) skyEndless++; }
                                    continue;
                                }
                                if (f[0] < 0f || f[1] < 0f || f[1] > 1.01f * Math.Min(f[3], 1e6f) + 1f) off++;
                                most = Math.Max(most, Math.Max(Math.Abs(f[0]), Math.Abs(f[1])));
                            }
                        }
                        c.UnmapSubresource(copy, 0);
                    }
                }
                return string.Format(System.Globalization.CultureInfo.InvariantCulture, "; rain places {0}, with rain {1}, not numbers {2}, off the line {3}, furthest {4:0.0e0}, of {5} on the sky not numbers {6} (endless {7})", _rainWide * _rainTall, rains, none, off, most, skies, skyNone, skyEndless);
            }

            private void Rain(DeviceContext c, ref Constants data, int every)
            {
                _rainTurn = (_rainTurn + 1) % 24;       // (24: a whole number of rounds of two, three, four, six and eight)
                // (The grid begins where rain can: from high over the weather, tens of kilometres off. From the camera on, it ended before the rain did.)
                float begins = Math.Max(new Vector3(data.Planet.X, data.Planet.Y, data.Planet.Z).Length() - data.Planet.W - data.SunGives.W, 0f);
                var numbers = new RainPartNumbers
                {
                    Share = new Vector4(every, _rainTurn % every, every >= 4 ? 2f : every == 3 ? 1f : 0f, 0f), Blown = new Vector4(Blown, 0f), Deep = new Vector4(PerfPage.Value(PerfPage.RainDeep), RainWide ? 1f : 0f, begins, 64f + 0.002f * begins),
                    Grid = new Vector4(_gridWide, _gridTall, GridDeep, _gridCell),
                };
                c.UpdateSubresource(ref numbers, _rainPartNumbers);
                c.PixelShader.SetConstantBuffer(2, _rainPartNumbers);
                if (data.Tall.Y > 0.001f)       // (none falls from cloud, there is only dust or snow off the ground: nothing reads it)
                    RainGrid(c);
                RainSees(c, true);
                if (every > 1)
                    RainShare(c, every);
                else
                    Put(c);
                for (int go = every > 1 ? 1 : 0; go < 2; go++)
                {
                    c.OutputMerger.SetRenderTargets((DepthStencilView)null, _rainTo[go * 3], _rainTo[go * 3 + 1], _rainTo[go * 3 + 2]);
                    c.Rasterizer.SetViewport(0, 0, _rainWide, _rainTall);
                    for (int n = 0; n < 3; n++) c.PixelShader.SetShaderResource(80 + n, go == 1 ? _rainSee[n] : null);
                    c.PixelShader.Set(go == 0 ? RainShader(c, 0) : RainWide ? _rainSoftWide : _rainSoft);
                    c.Draw(3, 0);
                }

                c.PixelShader.SetConstantBuffer(2, null);
                RainSees(c, false);
            }

            // Which shader the rain is drawn by. (The three that go by the height of the 3D snow are made the first time there is snow blown over any.)
            private PixelShader RainShader(DeviceContext c, int which)
            {
                if (!_rainDrifts)
                    return _rainBy[which];
                if (!SnowDeepStands.Made)
                    return _rainBy[3 + which];
                return _rainBy[6 + which] ?? (_rainBy[6 + which] = Pixel(c.Device, RainEntries[which], RainText(2)));
            }

            // The gusts' two noises and the grid. (Not in the places from 113 on: those are the game's surfaces', and what they hold must stay.)
            private void RainSees(DeviceContext c, bool on)
            {
                if (SnowDeepStands.Made) SnowDeepStands.Bind(c.PixelShader, on);
                for (int n = 0; n < 2; n++) c.PixelShader.SetShaderResource(65 + n, on ? _diceSee[n] : null);
                for (int n = 0; n < 3; n++) c.PixelShader.SetShaderResource(n == 0 ? 99 : 101 + n, on ? _gridSee[n] : null);
            }

            private void RainGrid(DeviceContext c)
            {
                for (int n = 0; n < 3; n++)
                    if (_gridTex[n] == null)
                    {
                        _gridTex[n] = GpuMemory.Made(new Texture3D(c.Device, new Texture3DDescription { Width = _gridWide, Height = _gridTall, Depth = GridDeep, MipLevels = 1, Format = Format.R16G16B16A16_Float, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess }), "CloudDrawNear.rainGrid[]");
                        _gridSee[n] = new ShaderResourceView(c.Device, _gridTex[n]);
                        _gridTo[n] = new UnorderedAccessView(c.Device, _gridTex[n]);
                    }
                Put(c);
                Lend(c);
                for (int n = 0; n < 3; n++) c.ComputeShader.SetUnorderedAccessView(n, _gridTo[n]);
                c.ComputeShader.Set(_rainGrid);
                c.Dispatch((_gridWide + 7) / 8, (_gridTall + 7) / 8, (GridDeep + 7) / 8);
                for (int n = 0; n < 3; n++) c.ComputeShader.SetUnorderedAccessView(n, null);
                c.ComputeShader.SetConstantBuffer(2, null);
            }

            // The rain worked out for one cell in `every`, the next ones each frame, and the rest carried on from the last frame (CloudDrawRainPart.hlsl):
            // afterwards the first three of the rain's pictures hold the whole of it, as PSOneRainAll leaves them.
            private void RainShare(DeviceContext c, int every)
            {
                for (int n = 0; n < 3; n++)
                {
                    Format format = n == 1 ? Format.R32G32B32A32_Float : Format.R16G16B16A16_Float;
                    if (_partTex[n] == null)
                        Target(c.Device, (_rainWide + 1) / 2, _rainTall, format, out _partTex[n], out _partTo[n], out _partSee[n]);
                    if (_oldTex[n] == null)
                        Target(c.Device, _rainWide, _rainTall, format, out _oldTex[n], out _oldTo[n], out _oldSee[n]);
                    Texture2D tex = _oldTex[n]; _oldTex[n] = _rainTex[n]; _rainTex[n] = tex;
                    RenderTargetView to = _oldTo[n]; _oldTo[n] = _rainTo[n]; _rainTo[n] = to;
                    ShaderResourceView see = _oldSee[n]; _oldSee[n] = _rainSee[n]; _rainSee[n] = see;
                }

                Put(c);
                c.OutputMerger.SetRenderTargets((DepthStencilView)null, _partTo[0], _partTo[1], _partTo[2]);
                c.Rasterizer.SetViewport(0, 0, (_rainWide + every - 1) / every, _rainTall);
                c.PixelShader.Set(RainShader(c, 1));
                c.Draw(3, 0);
                c.OutputMerger.SetRenderTargets((DepthStencilView)null, _rainTo[0], _rainTo[1], _rainTo[2]);
                c.Rasterizer.SetViewport(0, 0, _rainWide, _rainTall);
                for (int n = 0; n < 3; n++) c.PixelShader.SetShaderResource(80 + n, _partSee[n]);
                for (int n = 0; n < 2; n++) c.PixelShader.SetShaderResource(104 + n, _oldSee[n]);
                c.PixelShader.Set(RainShader(c, 2));
                c.Draw(3, 0);
                for (int n = 0; n < 2; n++) c.PixelShader.SetShaderResource(104 + n, null);
            }

            // The rays in two lots (CloudDrawNear.hlsl, the two lots): first every ray that was wanted a frame ago, of all spacings, with the map's places at their head; then, when the squares are
            // judged by what those found, the few that are wanted besides.
            private void Lots(DeviceContext c, int places, bool ride)
            {
                Level first = _levels[0], last = _levels[_use - 1];
                // Last frame's squares and distances become the ones of a frame ago.
                foreach (Level l in _levels)
                {
                    if (l.Cut == null) continue;
                    Texture2D cut = l.Cut; l.Cut = l.Was; l.Was = cut;
                    ShaderResourceView see = l.CutSee; l.CutSee = l.WasSee; l.WasSee = see;
                    UnorderedAccessView to = l.CutTo; l.CutTo = l.WasTo; l.WasTo = to;
                }

                Texture2D far = first.Tex[5]; first.Tex[5] = _wasFar.Tex[5]; _wasFar.Tex[5] = far;
                ShaderResourceView farSee = first.See[5]; first.See[5] = _wasFar.See[5]; _wasFar.See[5] = farSee;
                UnorderedAccessView farTo = first.To[5]; first.To[5] = _wasFar.To[5]; _wasFar.To[5] = farTo;

                c.ClearUnorderedAccessView(_told.To[5], new SharpDX.Mathematics.Interop.RawVector4(0f, 0f, 0f, 0f));
                c.ComputeShader.SetShaderResource(96, _wasFar.See[5]);
                c.UpdateSubresource(new[] { (places + 63) / 64, 1, 1, places, 6, 0, 0, 0 }, _args);
                for (int k = 0; k < _use; k++)
                {
                    Level l = _levels[k], before = k > 0 ? _levels[k - 1] : null;
                    Grids(l, before);
                    Solids(c, TileOf(l.Step * 2));
                    Put(c);
                    c.ComputeShader.SetUnorderedAccessView(6, _listTo);
                    c.ComputeShader.SetUnorderedAccessView(7, _argsTo);
                    if (k == 0 && places > 0)
                    {
                        c.ComputeShader.Set(_dummy);
                        c.Dispatch((places + 63) / 64, 1, 1);
                    }

                    c.ComputeShader.SetShaderResource(97, before?.CutSee);
                    c.ComputeShader.Set(_wish);
                    c.Dispatch((l.Across + 7) / 8, (l.Down + 7) / 8, 1);
                    c.ComputeShader.SetUnorderedAccessView(6, null);
                    c.ComputeShader.SetUnorderedAccessView(7, null);
                    if (l.Cut == null) continue;
                    c.ComputeShader.SetShaderResource(77, l.WasSee);
                    c.ComputeShader.SetUnorderedAccessView(0, l.CutTo);
                    c.ComputeShader.Set(_pattern);
                    c.Dispatch((l.Across + 7) / 8, (l.Down + 7) / 8, 1);
                    c.ComputeShader.SetUnorderedAccessView(0, null);
                }

                c.ComputeShader.SetShaderResource(77, null);
                c.ComputeShader.SetShaderResource(97, null);
                c.ComputeShader.SetShaderResource(96, null);
                Mark?.Invoke("which rays, as a frame ago");
                GpuTime.Detail(c, "select rays");
                Lot(c, 0);
                Mark?.Invoke("the rays, the first lot");
                GpuTime.Detail(c, "first rays incl. far");

                // Judged by those, spacing by spacing; the pictures filled as far as they are known, and the rays that are wanted besides put in the list.
                c.UpdateSubresource(EmptyArgs, _args);
                for (int k = 0; k < _use; k++)
                {
                    Level l = _levels[k], before = k > 0 ? _levels[k - 1] : null;
                    if (before != null)
                    {
                        Grids(before, k > 1 ? _levels[k - 2] : null);
                        Solids(c, TileOf(before.Step));
                        Put(c);
                        Told(c, true);
                        See(c, before);
                        c.ComputeShader.SetShaderResource(77, k > 1 ? _levels[k - 2].CutSee : null);
                        c.ComputeShader.SetUnorderedAccessView(0, before.CutTo);
                        c.ComputeShader.Set(_cut);
                        c.Dispatch((before.Across + 7) / 8, (before.Down + 7) / 8, 1);
                        c.ComputeShader.SetUnorderedAccessView(0, null);
                        c.ComputeShader.SetShaderResource(77, before.CutSee);
                    }

                    Fill(c, l, before, true);
                    if (k == 0 && ride)
                        Far(c, l);
                }

                c.ComputeShader.SetShaderResource(77, null);
                Mark?.Invoke("judged");
                GpuTime.Detail(c, "judge");
                if (TestNearLots < 1.5f && _n.WasBack.W > 0.5f)
                {
                    Told(c, false);
                    return;
                }

                if (_n.WasBack.W > 0.5f)
                {
                    c.ComputeShader.SetUnorderedAccessView(7, _argsTo);
                    c.ComputeShader.Set(_enough);
                    c.Dispatch(1, 1, 1);
                    c.ComputeShader.SetUnorderedAccessView(7, null);
                }

                Lot(c, 1);
                Mark?.Invoke("the rays, the second lot");
                GpuTime.Detail(c, "extra selection and rays");
                for (int k = 1; k < _use; k++)
                {
                    c.ComputeShader.SetShaderResource(77, _levels[k - 1].CutSee);
                    Fill(c, _levels[k], _levels[k - 1], false);
                }

                c.ComputeShader.SetShaderResource(77, null);
                Told(c, false);
                Mark?.Invoke("filled");
                GpuTime.Detail(c, "fill");
            }

            private void Grids(Level l, Level before)
            {
                _n.Grid = new Vector4(_x, _y, l.Step, before?.Step ?? 0f);
                _n.Many = new Vector4(l.Across, l.Down, before?.Across ?? 1f, before?.Down ?? 1f);
            }

            // One picture filled from the wider one before it and the rays that stand in it; `asks`: and the rays wanted besides put in the list.
            private void Fill(DeviceContext c, Level l, Level before, bool asks)
            {
                Grids(l, before);
                Solids(c, TileOf(l.Step * 2));
                _n.Tile.W = asks ? 0f : 1f;
                Put(c);
                Told(c, true);
                See(c, before);
                To(c, l, true);
                if (!asks)
                {
                    c.ComputeShader.SetUnorderedAccessView(6, null);
                    c.ComputeShader.SetUnorderedAccessView(7, null);
                    c.ComputeShader.SetShaderResource(78, _argsSee);
                }

                c.ComputeShader.Set(_spread);
                c.Dispatch((l.Across + 7) / 8, (l.Down + 7) / 8, 1);
                To(c, null, false);
                c.ComputeShader.SetShaderResource(78, null);
            }

            private void Told(DeviceContext c, bool on)
            {
                for (int n = 0; n < 6; n++) c.ComputeShader.SetShaderResource(90 + n, on ? _told.See[n == 4 ? 4 : n] : null);
            }

            // The list walked, and its answers put at their places among the finest corners.
            private void Lot(DeviceContext c, int lot)
            {
                Told(c, false);
                See(c, null);
                c.ComputeShader.SetShaderResource(78, _argsSee);
                c.ComputeShader.SetShaderResource(65, _listSee);
                To(c, _told, false);
                c.ComputeShader.SetUnorderedAccessView(5, _sumsTo);
                c.ComputeShader.SetUnorderedAccessView(6, MapShotsTo ?? _shotsTo);
                c.ComputeShader.SetUnorderedAccessView(7, _told.To[4]);
                c.ComputeShader.Set(Scattered ? _walkList : _walkPlain);
                Walk(c, lot);
                To(c, null, false);
                c.ComputeShader.SetShaderResource(78, null);
                c.ComputeShader.SetShaderResource(65, null);
                Tally(c, lot);
            }

            // How far off the cloud is, for the squares to go along with it.
            private void Far(DeviceContext c, Level l)
            {
                See(c, l);
                c.UpdateSubresource(EmptyBins, _asked);
                c.ComputeShader.SetUnorderedAccessView(7, _toldTo);
                c.ComputeShader.Set(_far);
                c.Dispatch((l.Across + 7) / 8, (l.Down + 7) / 8, 1);
                c.ComputeShader.SetUnorderedAccessView(7, null);
                c.CopyResource(_asked, _toldRead[_runs % Late]);
            }

            // One lot of lines (CSNear), timed on the card when a check asks for it: done TestNearTimes times over between two marks of the card's clock, so that the card does not slow its clock for a short job.
            private void Walk(DeviceContext c, int lot)
            {
                int times = Waits ? (int)TestNearTimes : 0;
                if (times <= 0)
                {
                    c.DispatchIndirect(_args, 0);
                    return;
                }

                // (Done more than once, the walk counts its lines that many times over: Counted divides by it.)
                Timed(c, lot < _lotMs.Length ? _lotMs[lot] : null, times, () => c.DispatchIndirect(_args, 0));
            }

            // (The checks: some work done so many times over between two marks of the card's clock.)
            private static void Timed(DeviceContext c, List<double> into, int times, Action work)
            {
                using (var whole = new Query(c.Device, new QueryDescription { Type = QueryType.TimestampDisjoint }))
                using (var begin = new Query(c.Device, new QueryDescription { Type = QueryType.Timestamp }))
                using (var end = new Query(c.Device, new QueryDescription { Type = QueryType.Timestamp }))
                {
                    c.Begin(whole);
                    c.End(begin);
                    for (int n = 0; n < times; n++)
                        work();
                    c.End(end);
                    c.End(whole);
                    NearSpan span;
                    long a, b;
                    while (!c.GetData(whole, AsynchronousFlags.None, out span)) { }
                    while (!c.GetData(begin, AsynchronousFlags.None, out a)) { }
                    while (!c.GetData(end, AsynchronousFlags.None, out b)) { }
                    if (span.Disjoint == 0 && span.Frequency > 0)
                        into?.Add((b - a) * 1000.0 / span.Frequency / times);
                }
            }

            /// <summary>
            /// The work of the near rays and of the map's places (rays + looks / 55) in the frame `Late` frames ago, or (Waits) in the one just done. False: nothing known yet.
            /// `reads`: the context the card's answers are read on (the game's own, as for HereCopies: the passes themselves are on the plugin's deferred one).
            /// </summary>
            public bool Work(DeviceContext reads, out double near, out double map)
            {
                near = map = 0.0;
                if (_runs < (Waits ? 1 : Late)) return false;
                int slot = (Waits ? _runs - 1 : _runs) % Late;
                if (!Waits)
                {
                    if (!CopyReady(reads, _copied[slot])) return false;
                    if (_hasDistance[slot]) Asked(reads);
                }
                Buffer from = _sumsLate[slot];
                long traceStart = PerfTrace.On ? Perf.Now() : 0;
                SharpDX.DataBox box = reads.MapSubresource(from, 0, MapMode.Read, MapFlags.None);
                if (box.DataPointer == IntPtr.Zero) return false;
                uint* sums = (uint*)box.DataPointer;
                int times = Waits ? Math.Max((int)TestNearTimes, 1) : 1;
                near = (sums[0] + sums[1] / 55.0) / times;
                TestSawInside = sums[21] / times; TestSawBatches = sums[18] / times; TestSawBad = sums[25] / times;
                map = (sums[3] + sums[4] / 55.0) / times;
                for (int n = 0; n < MapSeen.Length; n++) MapSeen[n] = sums[64 + n];
                if (traceStart != 0)
                {
                    uint lines = sums[0], looks = sums[1], capped = sums[2], farLines = sums[3], farLooks = sums[4], farCapped = sums[5];
                    uint batches = sums[18], largest = sums[19], discarded = sums[20], inside = sums[21], insideDeep = sums[22], shaded = sums[24], notNumbers = sums[25];
                    long source = _sourceFrame[(Waits ? _runs - 1 : _runs) % Late];
                    reads.UnmapSubresource(from, 0);
                    PerfTrace.Put("cpu", "draw: work readback", PerfTrace.Ms(Perf.Now() - traceStart));
                    PerfTrace.Put("rays", "near,near_looks,near_capped,far,far_looks,far_capped",
                        lines, looks, capped, farLines, farLooks, farCapped, source);
                    PerfTrace.Put("ray_list", "batches,peak_requests,discarded,capacity",
                        batches / times, largest, discarded / times, ListMost, frame: source);
                    // (Near rays that found themselves inside cloud where they were to begin, and how deep on the average; near rays whose cloud the game's own shadow maps took the sun
                    // from; near rays whose answer was not a number. CloudDrawWalk.hlsl, CSNear.)
                    PerfTrace.Put("ray_faults", "began_inside,inside_m,game_shaded,not_numbers", inside / times, inside > 0 ? insideDeep / (double)inside : 0.0, shaded / times, notNumbers / times, frame: source);
                }
                else reads.UnmapSubresource(from, 0);
                return true;
            }

            /// <summary>What the card found in each of the map's photographs of the frame Work has just told of, three words a slot (MapPlan.Told).</summary>
            public readonly uint[] MapSeen = new uint[3 * MapPlan.MostShots];

            /// <summary>How many frames late Work tells.</summary>
            public const int Later = Late;

            // What the walk counted this frame: lines, looks and capped lines of each kind (the checks wait for it).
            private void Counted(DeviceContext c)
            {
                c.CopyResource(_sums, _sumsRead);
                SharpDX.DataBox box = c.MapSubresource(_sumsRead, 0, MapMode.Read, MapFlags.None);
                uint* sums = (uint*)box.DataPointer;
                int times = Math.Max((int)TestNearTimes, 1);
                for (int n = 0; n < _counted.Length; n++)
                    if (n == 19) _counted[n] = Math.Max(_counted[n], (long)sums[n]);
                    else _counted[n] += sums[n] / times;
                c.UnmapSubresource(_sumsRead, 0);
                _countedRuns++;
            }

            /// <summary>For the line under an offline picture: what the near rays did, a frame on the average, and what each lot took the card.</summary>
            public string Said()
            {
                if (_countedRuns == 0) return "";
                var said = new StringBuilder();
                if (Rays != null)
                    said.Append("\n  near rays, the last frame's lots: ").Append(string.Join(" + ", Rays)).Append(" lines (with the map's places)");
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                for (int kind = 0; kind < 2; kind++)
                {
                    double lines = _counted[3 * kind] / (double)_countedRuns, looks = _counted[3 * kind + 1] / (double)_countedRuns, capped = _counted[3 * kind + 2] / (double)_countedRuns;
                    said.AppendFormat(inv, "\n  near rays, {0}: {1:0} lines a frame, {2:0.0} looks a line, {3:0.00} % came to the most looks ({4:0})", kind == 0 ? "near rays (kind 0)" : "map's places (kind 1)", lines, lines > 0 ? looks / lines : 0, lines > 0 ? 100.0 * capped / lines : 0, TestNearLooks);
                }

                said.AppendFormat(inv, "\n  ray lists, {0} batches, peak {1} of {2} requests, {3} discarded; {4} rays began inside cloud, {5:0} m in on the average; {6} answers not numbers",
                    _counted[18], _counted[19], ListMost, _counted[20], _counted[21], _counted[21] > 0 ? _counted[22] / (double)_counted[21] : 0.0, _counted[25]);
                // (Why places of the map's photographs came to nothing, words 6 to 9 of Sums: CloudDrawWalk.hlsl, MapAsked.)
                if (_counted[6] + _counted[7] + _counted[8] + _counted[9] > 0)
                    said.AppendFormat(inv, "\n  near rays, map's places with nothing to walk: {0:0} a frame with no record ripe, {1:0} not meeting the weather, {2:0} beginning past their end, {3:0} else",
                        _counted[6] / (double)_countedRuns, _counted[7] / (double)_countedRuns, _counted[8] / (double)_countedRuns, _counted[9] / (double)_countedRuns);

                if (_counted[10] > 0)
                    said.AppendFormat(inv, "\n  DEBUG map's places walked with no look: {0:0} a frame; on average from {1:0} to {2:0} m, the slab {3:0} to {4:0} and {5:0} to {6:0} m; {7:0} with ends",
                        _counted[10] / (double)_countedRuns, _counted[11] / (double)_counted[10], _counted[12] / (double)_counted[10], _counted[13] / (double)_counted[10],
                        _counted[14] / (double)_counted[10], _counted[15] / (double)_counted[10], _counted[16] / (double)_counted[10], _counted[17] / (double)_countedRuns);

                for (int lot = 0; lot < _lotMs.Length; lot++)
                {
                    List<double> ms = _lotMs[lot];
                    if (ms.Count == 0) continue;
                    double least = double.MaxValue, sum = 0;
                    foreach (double m in ms) { least = Math.Min(least, m); sum += m; }
                    said.AppendFormat(inv, "\n  near rays, lot {0} ({1} px): {2:0.000} ms on the card (mean of {3}), the quickest {4:0.000}", lot + 1, _levels[Math.Min(lot, _levels.Length - 1)].Step, sum / ms.Count, ms.Count, least);
                }

                if (_rainMs.Count > 0)
                {
                    _rainMs.Sort();
                    said.AppendFormat(inv, "\n  the rain in the air: {0:0.000} ms on the card (the middle one of {1}), the quickest {2:0.000}", _rainMs[_rainMs.Count / 2], _rainMs.Count, _rainMs[0]);
                    _rainMs.Clear();
                }

                // (Each picture says its own.)
                foreach (List<double> ms in _lotMs) ms.Clear();
                Array.Clear(_counted, 0, _counted.Length);
                _countedRuns = 0;
                return said.ToString();
            }

            /// <summary>The middle one of what the widest squares' rays found, from some frames ago. (On the context that the card's answers are read on.)</summary>
            private void Asked(DeviceContext reads)
            {
                int which = Waits ? (_runs - 1) % Late : _runs % Late;
                if (!Waits && _runs < Late) return;
                long traceStart = PerfTrace.On ? Perf.Now() : 0;
                SharpDX.DataBox box = reads.MapSubresource(_toldRead[which], 0, MapMode.Read, MapFlags.None);
                if (box.DataPointer == IntPtr.Zero) return;
                long mapTicks = traceStart != 0 ? Perf.Now() - traceStart : 0;
                int* bins = (int*)box.DataPointer;
                long all = 0, sum = 0;
                for (int n = 0; n < Bins; n++) all += bins[n];
                Distance = 0f;
                for (int n = 0; n < Bins && all > 0; n++)
                {
                    if (sum + bins[n] > all / 2)
                    {
                        Distance = (float)Math.Pow(2.0, (n + (all / 2 - sum + 0.5) / bins[n]) / 8.0);
                        break;
                    }

                    sum += bins[n];
                }

                reads.UnmapSubresource(_toldRead[which], 0);
                if (traceStart != 0) PerfTrace.Put("cpu", "draw: distance readback", PerfTrace.Ms(mapTicks));
            }

            private float _lastLensX;

            // Move the sample grid with the clouds.
            private void Ride(ref Constants data, Vector3 moved, Vector3 wasForward, float pixel)
            {
                if (Distance <= 0f) return;
                var right = new Vector3(data.Right.X, data.Right.Y, data.Right.Z);
                var up = new Vector3(data.Up.X, data.Up.Y, data.Up.Z);
                var forward = -new Vector3(data.Back.X, data.Back.Y, data.Back.Z);
                Vector3 at = moved + wasForward * Distance;
                double ahead = Vector3.Dot(at, forward);
                if (ahead < 1.0) return;
                double x = _x - Vector3.Dot(at, right) / ahead / pixel, y = _y + Vector3.Dot(at, up) / ahead / pixel;
                _x = (float)(x - Math.Floor(x / Widest) * Widest);
                _y = (float)(y - Math.Floor(y / Widest) * Widest);
            }

            /// <summary>
            /// In a frame with a flash, before the lay: its light on the cloud (CSStruck, CloudDrawFlash.hlsl), and the shape of the cloud under it, from the rays' own pictures and the map's (null: there is none).
            /// The sky's constants must be the lay's.
            /// </summary>
            public void Struck(DeviceContext c, Buffer draw, ShaderResourceView farLight, ShaderResourceView farDistance)
            {
                if (!_struck) return;
                Level last = _levels[_use - 1];
                Lend(c);
                _flash.Light(c, _numbers, draw, last.See[0], last.See[1], last.See[2], farLight, farDistance);
                c.ComputeShader.SetShaderResources(0, NoInputs);
                GpuTime.Detail(c, "flash on the cloud");
                Mark?.Invoke("the flash on the cloud");
            }

            /// <summary>For a frame with distant flashes and no other: the mean light of the cloud round about, lent to the pixel stage (a frame with a flash near by has it there already).</summary>
            public void Mean(DeviceContext c, Buffer draw, ShaderResourceView farLight, ShaderResourceView farDistance, bool on)
            {
                if (_struck) return;
                Level last = _levels[_use - 1];
                if (on)
                    _flash.Mean(c, _numbers, draw, last.See[0], last.See[1], farLight, farDistance);
                else
                    c.PixelShader.SetShaderResource(FlashBox.Slot + 1, null);
            }

            /// <summary>What Draw reads besides what the sky's drawing always reads; and lets go of it again.</summary>
            public void Show(DeviceContext c, bool on)
            {
                Level last = _levels[_use - 1];
                for (int n = 0; n < 5; n++) c.PixelShader.SetShaderResource(70 + n, on ? last.See[n] : null);
                for (int n = 0; n < 3; n++) c.PixelShader.SetShaderResource(80 + n, on ? _rainSee[3 + n] : null);
                c.PixelShader.SetConstantBuffer(7, on ? _numbers : null);
                if (_struck)
                    _flash.Show(c, on);
            }
        }
    }
}
