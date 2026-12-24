using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SharpDX;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using MathHelper = VRageMath.MathHelper;
using Vector2 = VRageMath.Vector2;
using Vector3 = VRageMath.Vector3;
using Vector4 = VRageMath.Vector4;

namespace WeatherSurfaces
{
    /// <summary>
    /// The shape of the cloud on the graphics card: a nest of five square maps about the point under the camera, each twice
    /// as wide as the one inside it, that say how far inside the nearest cloud a place is (Shaders\CloudMaps.hlsl draws them,
    /// Shaders\CloudShape.hlsl reads them). They are drawn from the domes of the cells (CloudCells.cs), which are carried on and
    /// grown from frame to frame by the card itself.
    ///
    /// The smallest square is drawn every other frame, or every fourth or eighth in steady views. The others take turns in between.
    /// Older squares are read where the wind has carried them since. Fast weather can force extra draws.
    ///
    /// Render thread only. An error is the caller's to catch (Faults.cs); Release lets go of everything.
    /// </summary>
    internal static unsafe partial class CloudMaps
    {
        public const int Levels = 5;
        internal const int NestNumbers = UndersAt + CloudLooks.UnderNumbers;
        private const int UndersAt = 48;
        private const int Texels = 512, FloorTexels = 256, SpanTexels = 64, SpanCopies = 5, SliceLayers = 8, FineLayers = 15, FineSquares = 2, FloorLayers = 4, SetMost = 6, VeilSide = 128, VeilCopies = 6;
        private const float StockHalf = 3200f;          // half the innermost square's width where the weather is 5,700 m deep, metres
        private const double Round = 400.0;             // the edge noise rides with the wind for so many seconds of the weather's clock before it begins again
        private const double VeilRound = 1600.0;        // the same for the fibres of the high sheet, which are larger and last longer

        [StructLayout(LayoutKind.Sequential)]
        private struct PassData
        {
            public Vector4 X, Y, S, E, Eye;
        }

        // A picture of many layers, each a target of its own, and all of them to be read together.
        private sealed class Layers : IDisposable
        {
            internal readonly Texture2D _texture;
            public readonly ShaderResourceView View;
            public readonly RenderTargetView[] Targets;     // layer by layer, and within a layer copy by copy
            public readonly ShaderResourceView[] Each;      // (only of one that its own copies are made from) copy by copy of the first layer

            public Layers(Device device, int side, int layers, int copies, Format format, bool each = false)
            {
                _texture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                {
                    Width = side, Height = side, ArraySize = layers, MipLevels = copies, Format = format, SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                }), "CloudMaps.texture");
                View = new ShaderResourceView(device, _texture, new ShaderResourceViewDescription
                {
                    Format = format, Dimension = ShaderResourceViewDimension.Texture2DArray,
                    Texture2DArray = { ArraySize = layers, FirstArraySlice = 0, MipLevels = copies, MostDetailedMip = 0 },
                });
                Targets = new RenderTargetView[layers * copies];
                for (int n = 0; n < layers; n++)
                    for (int m = 0; m < copies; m++)
                        Targets[n * copies + m] = new RenderTargetView(device, _texture, new RenderTargetViewDescription
                        {
                            Format = format, Dimension = RenderTargetViewDimension.Texture2DArray,
                            Texture2DArray = { ArraySize = 1, FirstArraySlice = n, MipSlice = m },
                        });
                if (!each)
                    return;
                Each = new ShaderResourceView[copies];
                for (int m = 0; m < copies; m++)
                    Each[m] = new ShaderResourceView(device, _texture, new ShaderResourceViewDescription
                    {
                        Format = format, Dimension = ShaderResourceViewDimension.Texture2DArray,
                        Texture2DArray = { ArraySize = 1, FirstArraySlice = 0, MipLevels = 1, MostDetailedMip = m },
                    });
            }

            public void PublishFine(DeviceContext context, Layers combined)
            {
                for (int i = 0; i < FineLayers; i++)
                    context.CopySubresourceRegion(_texture, i, null, combined._texture, i);
            }

            public void Dispose()
            {
                View?.Dispose();
                foreach (RenderTargetView one in Targets)
                    one?.Dispose();
                if (Each != null)
                    foreach (ShaderResourceView one in Each)
                        one?.Dispose();
                _texture?.Dispose();
            }
        }

        // What an interval's domes are sent into: two of these, one being read while the next is sent.
        private sealed class Sent : IDisposable
        {
            public CloudInterval Of;
            public long Number = -1;
            public double From, To;
            public int DomeCount, SwellCount, AnvilCount, Done;
            public bool All;
            public readonly float[] Tops = new float[8], TopsGrow = new float[8], Reach = new float[3];
            private Buffer _domes, _swells, _anvils;
            public ShaderResourceView Domes, Swells, Anvils;
            private int _roomDomes, _roomSwells, _roomAnvils;

            public void Room(Device device, int domes, int swells, int anvils)
            {
                Fit(device, ref _domes, ref Domes, ref _roomDomes, domes, sizeof(Dome), 65536);
                Fit(device, ref _swells, ref Swells, ref _roomSwells, swells, sizeof(Swell), 8192);
                Fit(device, ref _anvils, ref Anvils, ref _roomAnvils, anvils, sizeof(Swell), 256);
            }

            private static void Fit(Device device, ref Buffer buffer, ref ShaderResourceView view, ref int room, int wanted, int size, int least)
            {
                if (buffer != null && room >= wanted)
                    return;
                view?.Dispose();
                buffer?.Dispose();
                room = Math.Max(least, wanted + wanted / 4);
                buffer = GpuMemory.Made(new Buffer(device, room * size, ResourceUsage.Default, BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, size), "CloudMaps.Fit (structured lists)");
                view = new ShaderResourceView(device, buffer);
            }

            public void Send(DeviceContext context, CloudInterval from, int most)
            {
                int count = Math.Min(DomeCount - Done, most);
                // On drivers emulating command lists, even the first boxed update
                // of a large structured buffer can arrive empty. Upload the
                // unpublished list directly on the render thread in that case.
                if (_shifts && context.TypeInfo == DeviceContextType.Deferred)
                    context = _device.ImmediateContext;
                if (count > 0)
                    fixed (Dome* p = &from.Domes[0])
                        context.UpdateSubresource(_domes, 0, new ResourceRegion(Done * sizeof(Dome), 0, 0, (Done + count) * sizeof(Dome), 1, 1), (IntPtr)(p + Done), 0, 0);
                Done += Math.Max(count, 0);
                if (Done < DomeCount)
                    return;
                if (SwellCount > 0)
                    fixed (Swell* p = from.Swells)
                        context.UpdateSubresource(_swells, 0, new ResourceRegion(0, 0, 0, SwellCount * sizeof(Swell), 1, 1), (IntPtr)p, 0, 0);
                if (AnvilCount > 0)
                    fixed (Swell* p = from.Anvils)
                        context.UpdateSubresource(_anvils, 0, new ResourceRegion(0, 0, 0, AnvilCount * sizeof(Swell), 1, 1), (IntPtr)p, 0, 0);
                All = true;
            }

            public void Dispose()
            {
                Domes?.Dispose(); Swells?.Dispose(); Anvils?.Dispose();
                _domes?.Dispose(); _swells?.Dispose(); _anvils?.Dispose();
            }
        }

        // One square as it was last drawn.
        private struct Square
        {
            public Vector3 Middle, East, North;     // its middle (a way out from the planet's middle) and its own axes, carried along with it as it moves
            public double Drawn;                    // the weather's clock when it was drawn
            public float Top, WindE, WindN;         // its slices' top; the wind at its middle, along its axes, m/s
            public float ShearE, ShearN;            // and how much more of it there is near the top of the weather
            public bool Good;
        }

        private static readonly Square[] Squares = new Square[Levels];

        // The geometry pass has no view-direction input. The camera's height
        // affects only FarAll(Away(...)), which is zero with the fade disabled.
        // Keep updating the view-dependent sheets, spans and wind as usual.
        private struct DomeStamp
        {
            public Square Grid;
            public long Interval;
            public float Half, Radius, Depth, Outward, Above, Since;
            public Vector2 Fade;

            public bool Matches(Square grid, ConditionsView view, float half, float since, Vector2 fade) =>
                Grid.Good && Interval == _shown.Number && Grid.Drawn == grid.Drawn &&
                Half == half && Radius == view.LowGround && Depth == view.Depth && Outward == _outward &&
                Since == since && Grid.Top == grid.Top && Grid.Middle == grid.Middle &&
                Grid.East == grid.East && Grid.North == grid.North && Fade == fade &&
                (_mapEye.W > 0f || Above == _above);
        }

        private static readonly DomeStamp[] DomesDrawn = new DomeStamp[Levels];
        private static readonly Vector4[] Nest = new Vector4[NestNumbers];
        private static Sent _shown, _next;
        private static Layers _slices, _floor, _high, _highSum, _swell, _span, _spanWork;
        private static VertexShader _vsDomes, _vsSwells, _vsFull;
        private static PixelShader _psDomes, _psSwells, _psAnvils, _psFloor, _psVeil, _psSpan, _psSpanHalf, _psSpanRound;
        private static BlendState _most, _add;
        private static RasterizerState _flat;
        private static Buffer _nest, _pass;
        private static Texture2D _even;
        private static ShaderResourceView _evenView;
        private static Texture3D _veil;
        private static ShaderResourceView _veilView;
        private static long _evenOf = -1;
        private static Device _device;
        private static bool _shifts;        // the driver does not do recorded drawing itself (see Sent.Send)
        private static float _half, _outward, _baseRef, _above;     // (_above: how high the camera is over the lowest clouds, metres)
        private static double _clock;
        private static int _turn;
        // Inputs at the last actual draw of the innermost square. Keep these fixed during reuse.
        private static Vector4 _mapEye;
        private static float _fineHeight, _fineOutward, _fineHangs, _fineTrail, _fineLift;
        private static long _fineInterval, _fineEven;
        // A light outer turn can build half of the next due square off screen.
        // Never publish a partial stack, even for one draw of the rain or shadows.
        private static Vector3 _preparedFoot;
        private static float _preparedHeight, _preparedRadius, _preparedDepth;
        private static Vector2 _preparedFade;
        private static Vector4 _preparedEye;
        private static int _preparedTurn;
        private static int _cooldown;
        internal enum Load { Normal, Fine, Split, Second, FineBeforeSecond }
        private static Load _nextLoad;

        // Lighting precedes the sky on the render thread. Consume a forecast only
        // once so a skipped sky cannot indefinitely throttle the lighting queue.
        internal static Load TakeLoad()
        {
            Load load = _good ? _nextLoad : Load.Normal;
            _nextLoad = Load.Normal;
            return load;
        }
        private static Layers _fineWork;
        private static RasterizerState _clipped;
        private static Square _prepared;
        private static float _preparedSince, _preparedAbove;
        private static double _preparedRate;
        private static bool _pending;
        private static float _resizeHalf;
        private static long _owner;
        private static ulong _seed;
        private static float _ownerLow;
        internal static int Generation { get; private set; }
        internal static int PublishedPairs { get; private set; }
        private static bool _good;

        /// <summary>True when there are maps to be read: all five squares have been drawn since the last Release.</summary>
        public static bool Ready => _good;
        // The same instant that positioned the domes, including held weather.
        internal static double DrawnClock => _clock;
        internal static float DrawnRate { get; private set; }

        /// <summary>The heights the cloud's slab goes between, metres over the low ground: the lowest base there is on the planet and the highest top, with their edges, held still for as long as they will do (the light volume is laid out between them).</summary>
        public static float SlabLow, SlabHigh;

        /// <summary>Half the width of the innermost square, metres: each of the others is twice as wide as the one inside it.</summary>
        public static float Half => _half;

        /// <summary>How far out the small and the medium cells are drawn one by one now, metres (for the view of where things end: Borders.cs).</summary>
        internal static void CellsReach(out float small, out float medium)
        {
            Sent now = _shown;
            small = now == null ? 0f : now.Reach[0];
            medium = now == null ? 0f : now.Reach[1];
        }

        /// <summary>The weather's depth over the stock planet's.</summary>
        public static float Big { get; private set; } = 1f;

        /// <summary>The highest cloud base there is on the planet, metres over the low ground: rain is looked for up to there. Held still like the slab.</summary>
        public static float BaseHigh { get; private set; }

        /// <summary>The cloud base over the camera, metres over the low ground.</summary>
        public static float BaseHere { get; private set; }

        /// <summary>Where the two copies of the edge noise are in their round at a moment of the weather's clock: the seconds that each has been carried since it was in its own place, and how much of the second there is. (The rain's cores go by the same, here and in NewRains.)</summary>
        public static void Turns(double clock, out float one, out float two, out float inTwo) => Turns(clock, Round, 0.1f, out one, out two, out inTwo);

        private static void Turns(double clock, double round, float over, out float one, out float two, out float inTwo)
        {
            // Each is let go when it is furthest from its own place; the other has the whole of the weight then. They change over in a tenth of a round (`over`).
            double at = clock / round, a = at - Math.Floor(at), b = at + 0.5 - Math.Floor(at + 0.5);
            one = (float)((a - 0.5) * round);
            two = (float)((b - 0.5) * round);
            inTwo = Ramp((float)Math.Abs(b - 0.5), (float)Math.Abs(a - 0.5), over);
        }

        /// <summary>For the menu: what there is, and what it costs the cells' worker.</summary>
        public static string Says()
        {
            return !_good ? "The new cloud's maps are not made." : string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} domes, worked out in {1:0} ms off to the side; maps out to {2:0} km, the finest with a spot of {3:0} m.",
                _shown == null ? 0 : _shown.DomeCount, CloudCells.TookMs, _half * (1 << (Levels - 1)) / 1000f, 2f * _half / Texels);
        }

        private static string Text => ShaderText.Get("CloudMaps.hlsl");

        private static readonly string[] Entries = { "VSDomes:vs_5_0", "VSSwells:vs_5_0", "VSFull:vs_5_0", "PSDomes:ps_5_0", "PSSwells:ps_5_0", "PSAnvils:ps_5_0", "PSFloor:ps_5_0", "PSVeil:ps_5_0", "PSSpan:ps_5_0", "PSSpanHalf:ps_5_0", "PSSpanRound:ps_5_0" };

        /// <summary>The shaders this draws with, for building ahead of time (Sky.Shaders).</summary>
        internal static void Shaders(List<string[]> into)
        {
            foreach (string one in Entries)
                into.Add(new[] { Text, one.Split(':')[0], one.Split(':')[1] });
        }

        /// <summary>The innermost square is drawn again on its turn once it is older than this, seconds of the weather's clock (FineAge: it is then shown two frames
        /// longer at the most); and half of it is drawn a frame ahead only when a frame is no more of the weather's seconds than SplitStep.</summary>
        internal const double FineAge = 0.175, SplitStep = 0.1;

        // The innermost square is drawn again by its age on the weather's clock, not by the turn (21 December 2026). What goes stale in it is the cloud's own growing and
        // dying: its drift with the wind and the shear are carried on every frame (PutNest), and it stands in its own place on the planet, which the camera's going does
        // not touch until the square is moved (SameGrid: a thirty-second of its half width, 100 m). In 0.2 s a dome grows a metre or two against spots of 12.5 m; the
        // squares outside it are drawn once in eight frames and have always been older than that under 40 frames a second. (Kept by the age at its turn, as before,
        // and not by the age it will be shown at: at 25 frames a second that came to more drawings than there were, each two frames sooner than it need be.)
        // Before, it was kept at most 0.1 s, and only 0.065 at turn 4, so under 61 frames a second it was drawn twice in eight frames and under 40 the split was refused
        // as well: the dearest map came most often, and in one piece, just when there was least time (flight of 20 December: 32 frames a second, 5.3 ms each time). And
        // the camera's going more than half a spot (6 m) ended the keeping, so in flight it was drawn on every even turn for nothing.
        // Turns 0, 4 and 6 follow a light outer square (L4, L2, L3), where half of it can be drawn a frame ahead (CanSplitFine); turn 2 follows L1, which is as dear as
        // itself. So on turn 0 it is drawn again already when it would be too old by turn 2 (two frames on, and a half for frames that come uneven), and on turn 2 only
        // if it must.
        // `age`: the weather's seconds since it was drawn; `step`: those of this frame; `climb`: how much higher the camera is than when it was drawn.
        internal static bool CanReuseFine(int turn, bool same, double age, double step, float climb, float half)
        {
            return (turn & 1) == 0 && same && age >= 0.0 && step >= 0.0 && age + (turn == 0 ? 2.5 : 0.0) * step <= FineAge + 1e-4
                && Math.Abs(climb) <= half / 32f;
        }

        // Only prepare on L2-L4 turns. L1 is already expensive. The old map
        // stays live and the normal reuse test still decides whether L0 is due.
        // Both halves are drawn for the one instant of the first, so a long frame between them tears nothing: it only makes the map that much older when it is shown.
        // (It was refused over 25 ms a frame, and a frame just over that threw the first half away and barred the split for eight frames.)
        internal static bool CanSplitFine(int target, bool same, double dt, float travelSquared, float climb, float half)
        {
            float reach = half / 32f;
            return (target == 0 || target == 4 || target == 6) && same &&
                dt >= 0 && dt <= SplitStep &&
                travelSquared <= reach * reach && Math.Abs(climb) <= reach;
        }

        // Advancing by one short weather step is covered by PutNest's wind
        // and shear. The actual grid, however, must be the one Place would
        // choose now. A snap, teleport or change of inputs gets a fresh draw.
        private static bool SameGrid(Square prepared, Vector3 foot, float half, ConditionsView view)
        {
            Square wanted = Squares[0];
            Place(ref wanted, foot, half, view, false);
            return wanted.Middle == prepared.Middle && wanted.East == prepared.East && wanted.North == prepared.North;
        }

        // ---- each frame -----------------------------------------------------------------------------------------------

        /// <summary>
        /// Brings the maps up to this moment. `foot`: the way from the planet's middle to the camera; `far`: how far the camera is from the middle, metres;
        /// `ground`, `groundLift`: the map of the ground's height and what it reads 1 for, metres; `trail`: how far rain is left behind, metres for each metre it falls in 1 m/s of wind;
        /// `puff`: the sky's block of noise (Sky.MakePuff), which the high sheet's own is made from. False: there is nothing to read this frame.
        /// Leaves the targets, the view, the blending, the vertex shader and the kind of shapes changed: the caller sets its own again.
        /// </summary>
        public static bool Run(Device device, DeviceContext context, Vector3 foot, double far, ShaderResourceView ground, float groundLift, float trail, byte[] puff, bool wait)
        {
            using (ConditionsView view = Conditions.Take())
            {
                if (!view.Weather)
                    return _good = false;
                if (!ReferenceEquals(device, _device) || _slices == null)
                    Make(device, puff);
                if (_owner != view.Key || _seed != view.Seed || _ownerLow != view.LowGround)
                {
                    _owner = view.Key;
                    _seed = view.Seed;
                    _ownerLow = view.LowGround;
                    Generation++;
                    _good = _pending = false;
                    _evenOf = -1;
                    _half = _resizeHalf = 0f;
                    SlabLow = SlabHigh = BaseHigh = 0f;
                    Array.Clear(Squares, 0, Squares.Length);
                }
                if (!ConditionsCard.Run(device, context, view))
                    return _good = false;

                float big = view.Depth / CellRule.StockDepth, height = (float)(far - view.LowGround), half = HalfFor(view, far, big);
                float oldHalf = _half;
                bool other = half != _half;
                _half = half;
                _above = Math.Max(height - view.Floor, 0f);
                long start = PerfTrace.On ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                CloudInterval now = CloudCells.Step(view, foot, _above, half, Levels, wait);
                if (start != 0)
                    PerfTrace.Put("map_world", "generation,radius_m,interval,worker,shown,step_ms",
                        Generation, view.LowGround, now?.Number ?? 0, CloudCells.Building, _good ? _shown.Number : 0,
                        (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                if (now == null)
                    return _good = false;
                SendOn(device, context, now, wait || !_good);
                if (_shown == null || !_shown.All)
                    return _good = false;
                SendEven(context);

                double before = _clock;
                _clock = view.Clock;
                DrawnRate = (float)view.Rate;
                Big = big;
                BaseHere = view.At(foot).Base;
                float held = _baseRef;
                Slab(view, big);
                float since = (float)MathHelper.Clamp(_clock - _shown.From, 0.0, 1.25 * (_shown.To - _shown.From));

                // Which squares to draw this frame.
                // (All too when the height that the bases are kept less has changed: what was drawn with the old one would be read with the new.)
                // Keep the floor and the domes on the same fade as the walk when the slider or planet changes.
                float flat = Resolved.Now.FlatFarCloud;
                Vector2 fade = FarFade(view.Radius, flat);
                // All levels use the actual eye, not their individually snapped map centres.
                Vector3 lastEye = new Vector3(_mapEye.X, _mapEye.Y, _mapEye.Z);
                Vector3 eye = foot * (float)far;
                _mapEye = new Vector4(eye, FlatFadeOff(flat) ? 1f : 0f);
                bool all = wait || other || !_good || _baseRef != held || fade.X != FlatFrom;
                // Turn zero refreshes the innermost map. The other even turns may reuse it.
                // PutNest still advances wind and shear every frame, even on an empty draw mask.
                _turn = (_turn + 1) % (2 * (Levels - 1));
                int due = (_turn & 1) == 0 ? 0 : _turn / 2 + 1;
                _outward = CloudLooks.On ? CloudLooks.PutBounded(Nest, 22, view.Depth, view.MaxSheet) : Bare(view.Depth);
                bool same = _fineInterval == _shown.Number && _fineEven == _evenOf && _fineOutward == _outward && _fineHangs == CloudLooks.Hangs
                    && _fineTrail == trail && _fineLift == groundLift;
                // For a single quarter-octave resize on small planets keep the
                // complete prior maps live for one frame while filling L0 scratch.
                bool resize = other && big < 0.5f && _good && !wait && _baseRef == held && fade.X == FlatFrom &&
                    half >= oldHalf * 0.83f && half <= oldHalf * 1.20f && _shown.Number == now.Number &&
                    CanSplitFine(0, same, _clock - before, (eye - lastEye).LengthSquared(),
                        (float)far - lastEye.Length(), half);
                bool stage = resize && _resizeHalf == 0f && _cooldown == 0;
                bool publish = resize && _resizeHalf == half && _prepared.Drawn == before &&
                    _preparedRate == view.Rate && _preparedFade == fade && _preparedDepth == view.Depth;
                if (PerfTrace.On)
                    PerfTrace.Put("map_bounds", "sheet_m,edge_m,resize,stage,publish,owner",
                        view.MaxSheet, _outward, other ? 1 : 0, stage ? 1 : 0, publish ? 1 : 0, Generation);
                _resizeHalf = 0f;
                if (all) Array.Clear(DomesDrawn, 0, Levels);
                bool reused = false, prepare = false, finish = false;
                int next = (_turn + 1) % (2 * (Levels - 1));
                _nextLoad = next == 1 && DomesDue(1, foot, half, view, since, fade, before) ? Load.Second : Load.Normal;
                if (_cooldown > 0) _cooldown--;
                if (!all && Squares[0].Good && _clock >= before)
                {
                    float climb = height - _fineHeight;
                    double dt = _clock - before, age = _clock - Squares[0].Drawn;
                    // (Where Place would move the square now, it is drawn again: it stays round the camera.)
                    bool stays = same && SameGrid(Squares[0], foot, half, view);
                    // (A half drawn ahead for this turn is finished on it, whatever the frame's length has turned out to be.)
                    bool waiting = _pending && _preparedTurn == _turn;
                    reused = !waiting && CanReuseFine(_turn, stays, age, dt, climb, half);
                    if (reused)
                        due = -1;
                    if ((next & 1) == 0 && !CanReuseFine(next, stays, age + dt, dt, climb, half))
                    {
                        // Turn zero is immediately followed by the other dense, 43-slice map.
                        _nextLoad = !DomesDue(0, foot, half, view, since, fade, before) ? Load.Normal : next == 0 ? Load.FineBeforeSecond : Load.Fine;
                        // Not while a new list is uploading.
                        prepare = _cooldown == 0 && _shown.DomeCount >= 8192 && _shown.Number == now.Number &&
                            CanSplitFine(next, same, dt, (eye - lastEye).LengthSquared(),
                                (float)far - lastEye.Length(), half);
                    }
                    finish = due == 0 && _pending && _preparedTurn == _turn && _prepared.Drawn == before &&
                        _preparedRate == view.Rate && _preparedFade == fade && _preparedRadius == view.LowGround &&
                        _preparedDepth == view.Depth && CanSplitFine(_turn, same, dt,
                            (foot - _preparedFoot).LengthSquared() * view.LowGround * view.LowGround, height - _preparedHeight, half) &&
                        SameGrid(_prepared, foot, half, view);
                }
                // The frame test (FrameTest.cs): the maps as they stand go on being read and carried by the wind.
                // (And nothing heavy is announced for the frame to come: while they rest they grow old, and the light from all round would make room on five turns
                // in eight for domes that are not drawn.)
                if (!all && FrameTest.Skips(FrameTest.Maps))
                {
                    due = -1;
                    prepare = finish = false;
                    _nextLoad = Load.Normal;
                }
                // Do not start a scratch half for unchanged geometry. A snap,
                // clock advance or changed input on the next frame still draws in full.
                if (prepare && !stage && DomesDrawn[0].Matches(Squares[0], view, half, since, fade)
                    && Squares[0].Drawn == _clock && SameGrid(Squares[0], foot, half, view))
                    prepare = false;
                // Back off for a cycle rather than repeatedly wasting halves during erratic motion.
                bool abandoned = _pending && !finish;
                finish |= publish;
                prepare |= stage;
                if (abandoned) _cooldown = 8;
                _pending = false;
                uint draw = 0u;
                for (int level = 0; !stage && level < Levels; level++)
                {
                    // (And one whose turn has not come, when the weather has gone on so far since it was drawn that its clouds have grown: at a high time speed.)
                    if (!(all || level == due || !Squares[level].Good || Math.Abs(_clock - Squares[level].Drawn) > 10.0))
                        continue;
                    draw |= 1u << level;
                    if (level == 0 && finish)
                    {
                        Squares[0] = _prepared;
                        continue;
                    }
                    Place(ref Squares[level], foot, half * (1 << level), view, all && !_good || other);
                    Squares[level].Drawn = _clock;
                    Squares[level].Top = Math.Max((_shown.Tops[level] + _shown.TopsGrow[level] * since) * 1.04f + _outward + 40f * big, 0.12f * view.Depth);
                }

                if ((draw & 1u) != 0)
                {
                    _fineHeight = finish ? _preparedHeight : height;
                    _fineInterval = _shown.Number;
                    _fineEven = _evenOf;
                    _fineOutward = _outward;
                    _fineHangs = CloudLooks.Hangs;
                    _fineTrail = trail;
                    _fineLift = groundLift;
                }
                if (PerfTrace.On)
                    PerfTrace.Put("map_policy", "flat_scale,flat_off,reused_l0,age_weather_s,split_half",
                        flat, FlatFadeOff(flat) ? 1 : 0, reused ? 1 : 0, Math.Max(0.0, _clock - Squares[0].Drawn),
                        finish ? 2 : prepare && (draw & 1u) == 0 ? 1 : 0);

                if (prepare && (draw & 1u) == 0)
                {
                    _prepared = Squares[0];
                    Place(ref _prepared, foot, half, view, stage);
                    _prepared.Drawn = _clock;
                    _prepared.Top = Math.Max((_shown.Tops[0] + _shown.TopsGrow[0] * since) * 1.04f + _outward + 40f * big, 0.12f * view.Depth);
                    _preparedFoot = foot;
                    _preparedHeight = height;
                    _preparedRadius = view.LowGround;
                    _preparedDepth = view.Depth;
                    _preparedEye = _mapEye;
                    _preparedFade = fade;
                    _preparedTurn = next;
                    _preparedSince = since;
                    _preparedAbove = _above;
                    _preparedRate = view.Rate;
                    Square visible = Squares[0];
                    try
                    {
                        Squares[0] = _prepared;
                        PutNest(context, view, big, before, fade);
                        BindMapInputs(context, ground);
                        DrawDomes(context, view, 0, since, groundLift, trail, stage ? 3 : 1);
                        GpuTime.Detail(context, stage ? "domes L0 resize" : "domes L0 first half");
                        if (stage) _resizeHalf = half;
                        else _pending = true;
                        _nextLoad = Load.Split;
                    }
                    finally
                    {
                        Squares[0] = visible;
                        if (stage) _half = oldHalf;
                    }
                }
                PutNest(context, view, big, before, fade);
                Draw(context, view, since, draw, ground, groundLift, trail, finish, publish, fade);
                if (PerfTrace.On)
                    PerfTrace.Put("map_schedule", "turn,next_load,abandoned,dt_s,cooldown", _turn, (int)_nextLoad,
                        abandoned ? 1 : 0, _clock - before, _cooldown);
                return _good = true;
            }
        }

        private static float Bare(float depth)
        {
            CloudLooks.Put(Nest, 22, depth);
            return 0f;
        }

        // Half the width of the innermost square: as small as it can be with the outermost still reaching as far as cloud can be seen. (In steps of a quarter of an octave, and not back until there is something to spare: each change draws everything afresh.)
        private static float HalfFor(ConditionsView view, double far, float big)
        {
            double r = view.LowGround, top = r + Math.Max(view.Ceiling, 0.1f * view.Depth), eye = Math.Max(far, r + 1.0);
            double away = Math.Acos(Math.Min(r / eye, 1.0)) + Math.Acos(Math.Min(r / top, 1.0)), seen = r * Math.Sin(Math.Min(away, Math.PI / 2)) * 1.02;
            double least = StockHalf * big, n = Math.Log(Math.Max(seen / (least * (1 << (Levels - 1))), 1e-6), 2.0) * 4.0;
            float wanted = (float)(least * Math.Pow(2.0, Math.Max(Math.Ceiling(n), 0.0) / 4.0));
            if (_half > 0f && wanted < _half && _good && Math.Abs(_half / least - Math.Pow(2.0, Math.Round(Math.Log(_half / least, 2.0) * 4.0) / 4.0)) < 1e-3 * _half / least && n > Math.Log(_half / least, 2.0) * 4.0 - 1.3)
                return _half;
            return wanted;
        }

        // The slab is held still while it will do, in steps of a twentieth of the depth: whatever is laid out between its heights has to begin again when it changes.
        private static void Slab(ConditionsView view, float big)
        {
            float spare = 300f * big, low = view.Floor - spare, high = view.Ceiling + spare, step = 0.05f * view.Depth;
            float bases = CloudCells.BaseHigh;
            if (!_good || bases > BaseHigh || bases < BaseHigh - 4f * step)
                BaseHigh = (float)Math.Ceiling(Math.Max(bases, view.Floor) / step) * step;
            if (SlabHigh > SlabLow && low >= SlabLow && high <= SlabHigh && low < SlabLow + 4f * step && high > SlabHigh - 4f * step)
                return;
            SlabLow = (float)Math.Floor(low / step) * step - step;
            SlabHigh = (float)Math.Ceiling(high / step) * step + step;
            _baseRef = SlabLow;
        }

        // Where a square is: it stays until the camera has gone a thirty-second of its half width, and then moves by whole spots along its own axes, which are carried along with it: so its spots stay where they were and what is drawn does not shimmer as the camera goes.
        private static void Place(ref Square at, Vector3 foot, float half, ConditionsView view, bool afresh)
        {
            float radius = view.LowGround, texel = 2f * half / Texels;
            if (!at.Good || afresh || (at.Middle - foot).Length() * radius > 0.5f * half)
            {
                at.Middle = foot;
                at.East = Conditions.East(foot);
                at.North = Vector3.Cross(at.East, foot);
            }
            else
            {
                Vector3 off = foot - at.Middle;
                float e = Vector3.Dot(off, at.East) * radius, n = Vector3.Dot(off, at.North) * radius;
                if (Math.Max(Math.Abs(e), Math.Abs(n)) > half / 32f)
                {
                    e = (float)Math.Round(e / texel) * texel / radius;
                    n = (float)Math.Round(n / texel) * texel / radius;
                    Vector3 middle = Vector3.Normalize(at.Middle * (float)Math.Sqrt(Math.Max(1f - e * e - n * n, 0f)) + at.East * e + at.North * n);
                    at.East = Vector3.Normalize(at.East - middle * Vector3.Dot(at.East, middle));
                    at.North = Vector3.Cross(at.East, middle);
                    at.Middle = middle;
                }
            }

            Condition air = view.At(at.Middle);
            Vector3 wind = Conditions.Along(at.Middle, air.WindE, air.WindN);
            at.WindE = Vector3.Dot(wind, at.East);
            at.WindN = Vector3.Dot(wind, at.North);
            Vector3 shear = Conditions.Along(at.Middle, air.ShearE, air.ShearN);
            at.ShearE = Vector3.Dot(shear, at.East);
            at.ShearN = Vector3.Dot(shear, at.North);
            at.Good = true;
        }

        /// <summary>How fast the cloud round the camera is carried through the world by its wind, m/s for each second of the weather's clock.</summary>
        public static Vector3 WindHere => _good && Squares[0].Good ? Squares[0].East * Squares[0].WindE + Squares[0].North * Squares[0].WindN : Vector3.Zero;

        private static float Ramp(float two, float one, float over)
        {
            float t = MathHelper.Clamp((one - two) / over * 0.5f + 0.5f, 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        internal static bool FlatFadeOff(float scale) => scale >= 2f;

        // The former smoothstep(0.016, 0.036, 0.0018 * away / depth) on the stock planet, as shares of its
        // radius. Use the planet's average radius here, independent of relief, air depth or the height of the observer.
        internal static Vector2 FarFade(float radius, float scale)
        {
            // Off means no distance-based replacement, including tangent rays from orbit.
            // Keep smoothstep's bounds finite and ordered, beyond any finite float length
            // computed from a squared distance. PSFloor still supplies unresolved cells in downward orbital views.
            if (FlatFadeOff(scale))
                return new Vector2(1e20f, 2e20f);

            const double unit = CellRule.StockDepth / (0.0018 * PlanetFactors.StockRadius);
            double size = radius * (double)scale;
            return new Vector2((float)(size * (0.016 * unit)), (float)(size * (0.036 * unit)));
        }

        internal static float FlatFrom => Nest[38].Z;

        internal static void PackFade(Vector4[] nest, Vector2 fade)
        {
            nest[38].Z = fade.X;
            nest[38].W = fade.Y;
        }

        private static void PutNest(DeviceContext context, ConditionsView view, float big, double before, Vector2 fade)
        {
            Turns(_clock, out float one, out float two, out float inTwo);
            Resolved use = Resolved.Now;
            Nest[0] = new Vector4(view.LowGround, _half, Levels - 1, Texels);
            Nest[1] = new Vector4(view.Depth, _baseRef, big, CloudLooks.On ? 1f : 0f);
            Nest[2] = new Vector4(one, two, inTwo, _outward);
            Nest[3] = new Vector4(0.025f / big * use.WxCloudSolid, 0.12f * use.WxHighSolid, use.WxShowLooks ? 1f : 0f, (float)MathHelper.Clamp(_clock - before, 0.0, 600.0));
            for (int k = 0; k < SetMost; k++)
            {
                ref Square q = ref Squares[Math.Min(k, Levels - 1)];
                float since = (float)MathHelper.Clamp(_clock - q.Drawn, 0.0, 600.0);
                Nest[4 + k] = new Vector4(q.East, q.Top);
                Nest[10 + k] = new Vector4(q.North, q.WindE * since);
                Nest[16 + k] = new Vector4(q.Middle, q.WindN * since);
                Nest[38 + k] = new Vector4(q.ShearE * since, q.ShearN * since, 0f, 0f);
            }

            PackFade(Nest, fade);

            // Which is the first square where some of the cloud is laid out as an even share (PSFloor): where its spots are too coarse for the small cells or for the rim of a deck, where the small cells end, or where it is seen from so far that they are left out.
            int even = Levels;
            for (int k = Levels - 1; k >= 0; k--)
            {
                double half = _half * (1 << k), far = half * 1.42;
                // The full-layer fade can start before the small-cell limits on a moon or at a low setting.
                // Bound Away() at the corners, allowing a chord up to sqrt(2) times the projected distance at the limb.
                double above2 = (double)_above * _above, away2 = 2.0 * far * far * (1.0 + _above / view.LowGround) + above2;
                if (away2 >= (double)fade.X * fade.X || 2.0 * half / Texels > 0.023 * view.Depth || far > 0.6 * _shown.Reach[0] || 0.0018 * Math.Sqrt(far * far + above2) > 0.0095 * view.Depth)
                    even = k;
            }

            Nest[37] = new Vector4(even, FineSquares, 0f, 0f);
            Turns(_clock, VeilRound, 0.35f, out one, out two, out inTwo);
            Nest[44] = new Vector4(one, two, inTwo, 0f);

            Nest[37].W = CloudLooks.Cell;
            CloudLooks.PutHigh(Nest, 45, big);
            CloudLooks.PutUnder(Nest, UndersAt);
            fixed (Vector4* p = Nest)
                context.UpdateSubresource(new DataBox((IntPtr)p), _nest);
        }

        // ---- sending ----------------------------------------------------------------------------------------------------

        // The domes of a new interval go to the card a part at a time over four frames, so that no frame has ten megabytes to send; until they are all there the last interval goes on a little past its end.
        private static void SendOn(Device device, DeviceContext context, CloudInterval now, bool atOnce)
        {
            if (_shown != null && _shown.Number == now.Number && _shown.All)
            {
                Copy(_shown, now);
                return;
            }

            if (_next == null)
                _next = new Sent();
            if (_next.Number != now.Number)
            {
                // (One that was overtaken before all of it was there: there are few frames a second, and at four to a sending none would ever arrive.)
                atOnce |= _next.Done > 0 && !_next.All;
                _next.Number = now.Number;
                _next.Of = now;
                _next.From = now.From;
                _next.To = now.To;
                _next.DomeCount = now.DomeCount;
                _next.SwellCount = now.SwellCount;
                _next.AnvilCount = now.AnvilCount;
                _next.Done = 0;
                _next.All = false;
                Copy(_next, now);
                _next.Room(device, now.DomeCount, now.SwellCount, now.AnvilCount);
            }

            do
                _next.Send(context, now, atOnce ? int.MaxValue : Math.Max(now.DomeCount / 4 + 1, 8192));
            while (atOnce && !_next.All);
            if (!_next.All)
                return;
            Sent was = _shown;
            _shown = _next;
            _next = was;
        }

        private static void Copy(Sent into, CloudInterval now)
        {
            Array.Copy(now.Tops, into.Tops, 8);
            Array.Copy(now.TopsGrow, into.TopsGrow, 8);
            Array.Copy(now.A.Reach, into.Reach, 3);
        }

        // The share of the sky that the small and the medium cells fill, for where they are not drawn one by one. Worked out by the cells' worker once for each step of the weather (CloudCells.Even), and sent on when it is new.
        private static void SendEven(DeviceContext context)
        {
            Vector4[] data = CloudCells.Even;
            if (data == null || _evenOf == CloudCells.EvenOf)
                return;
            _evenOf = CloudCells.EvenOf;
            if (Sky.Less(32))
                data = new Vector4[data.Length];        // (test pictures alone)
            fixed (Vector4* p = data)
                context.UpdateSubresource(new DataBox((IntPtr)p, Conditions.Wide * 16, 0), _even, 0);
        }

        // ---- drawing ------------------------------------------------------------------------------------------------------

        // Where a square's slices begin in the array, and how many layers it has: the nearest squares have 43 heights, the others 22 (CloudShape.hlsl, SliceFirst). The last layer is what the cells there are like.
        private static int SliceFirst(int level) => level < FineSquares ? level * FineLayers : FineSquares * (FineLayers - SliceLayers) + level * SliceLayers;
        private static int SliceCount(int level) => level < FineSquares ? FineLayers : SliceLayers;

        private static void PutPass(DeviceContext context, ConditionsView view, int level, float since, int texels, float groundLift, float trail, int from = 0, bool prepared = false)
        {
            float half = _half * (1 << level), texel = 2f * half / Texels, depth = view.Depth, margin = Math.Max(8f * half / Texels, 1.15f * _outward) + 10f;
            ref Square q = ref Squares[level];
            // Place already projected this view's shear for every level drawn this frame.
            var lean = new Vector2(q.ShearE, q.ShearN);
            lean = lean.LengthSquared() > 1e-4f ? Vector2.Normalize(lean) : new Vector2(1f, 0f);
            var data = new PassData
            {
                X = new Vector4(since, half, margin, texels), Y = new Vector4(level, texel, from, prepared ? _preparedAbove : _above), S = new Vector4(lean.X, lean.Y, trail, groundLift),
                Eye = prepared ? _preparedEye : _mapEye,
                E = new Vector4(_shown.Reach[0], _shown.Reach[1], 0.3f * 0.16f * depth, 0.3f * 0.45f * depth),
            };
            context.UpdateSubresource(ref data, _pass);
        }

        // Render thread only. SetTargets consumes the array at the call.
        private static readonly RenderTargetView[] SingleTarget = new RenderTargetView[1];
        private static readonly RenderTargetView[] DomeTargets = new RenderTargetView[SliceLayers];
        private static readonly RenderTargetView[] FloorTargets = new RenderTargetView[FloorLayers + 2];

        private static void Into(DeviceContext context, int texels, RenderTargetView target)
        {
            SingleTarget[0] = target;
            Into(context, texels, SingleTarget);
        }

        private static void Into(DeviceContext context, int texels, RenderTargetView[] targets)
        {
            context.OutputMerger.SetTargets((DepthStencilView)null, targets);
            context.Rasterizer.SetViewport(0, 0, texels, texels);
        }

        private static void Full(DeviceContext context, PixelShader shader)
        {
            context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            context.VertexShader.Set(_vsFull);
            context.PixelShader.Set(shader);
            context.Draw(3, 0);
        }

        private static void Squared(DeviceContext context, VertexShader corners, PixelShader shader, int slot, ShaderResourceView from, int count)
        {
            if (count == 0)
                return;
            context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleStrip;
            context.VertexShader.Set(corners);
            context.VertexShader.SetShaderResource(slot, from);
            context.PixelShader.Set(shader);
            context.DrawInstanced(4, count, 0, 0);
            context.VertexShader.SetShaderResource(slot, null);
        }

        private static readonly string[] DomeLabels = { "domes L0", "domes L1", "domes L2", "domes L3", "domes L4" };
        private static readonly string[] SheetLabels = { "sheets L0", "sheets L1", "sheets L2", "sheets L3", "sheets L4" };
        private static readonly string[] SpanLabels = { "spans L0", "spans L1", "spans L2", "spans L3", "spans L4" };

        // A split uses exactly the original viewport, including SV_Position. Clip
        // both height passes to the same half, clearing each target only once.
        private static void DrawDomes(DeviceContext context, ConditionsView view, int level, float since, float groundLift, float trail, int part)
        {
            bool split = part != 0;
            Layers output = split ? _fineWork : _slices;
            int first = SliceFirst(level), what = SliceCount(level) - 1;
            var targets = DomeTargets;
            targets[SliceLayers - 1] = output.Targets[first + what];
            if (part != 2)
                context.ClearRenderTargetView(targets[SliceLayers - 1], new RawColor4(0f, 0f, 0f, 0f));
            context.OutputMerger.SetBlendState(_most);
            if (part == 1 || part == 2)
            {
                context.Rasterizer.State = _clipped;
                context.Rasterizer.SetScissorRectangle((part - 1) * (Texels / 2), 0, part * (Texels / 2), Texels);
            }
            float nothing = -4000f * view.Depth / CellRule.StockDepth;
            for (int from = 0; from < what; from += SliceLayers - 1)
            {
                PutPass(context, view, level, since, Texels, groundLift, trail, from, split);
                Array.Copy(output.Targets, first + from, targets, 0, SliceLayers - 1);
                if (part != 2)
                    for (int n = 0; n < SliceLayers - 1; n++)
                        context.ClearRenderTargetView(targets[n], new RawColor4(nothing, nothing, nothing, nothing));
                Into(context, Texels, targets);
                Squared(context, _vsDomes, _psDomes, 46, _shown.Domes, _shown.DomeCount);
            }
            if (split)
            {
                context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                context.Rasterizer.State = _flat;
                if (part == 2)
                {
                    _fineWork.PublishFine(context, _slices);
                    PublishedPairs++;
                }
            }
        }

        private static void BindMapInputs(DeviceContext context, ShaderResourceView ground)
        {
            Unbind(context.PixelShader);
            context.InputAssembler.InputLayout = null;
            context.Rasterizer.State = _flat;
            context.VertexShader.SetConstantBuffer(5, _nest);
            context.PixelShader.SetConstantBuffer(5, _nest);
            context.VertexShader.SetConstantBuffer(6, _pass);
            context.PixelShader.SetConstantBuffer(6, _pass);
            ConditionsCard.Bind(context.PixelShader);
            context.PixelShader.SetShaderResource(9, ground);
            context.PixelShader.SetShaderResource(59, _veilView);
            // (Only where cirrus or anvils are drawn from another type of noise than their own.)
            if (CloudLooks.HighPuff)
                context.PixelShader.SetShaderResource(2, Sky.PuffView);
        }

        private static void Draw(DeviceContext context, ConditionsView view, float now, uint draw, ShaderResourceView ground, float groundLift, float trail, bool finish, bool publish, Vector2 fade)
        {
            if (PerfTrace.On)
            {
                PerfTrace.Put("maps", "level_mask,domes,swells,anvils,half_m,cell_build_ms", draw, _shown.DomeCount,
                    _shown.SwellCount, _shown.AnvilCount, _half, CloudCells.TookMs);
                GpuTime.Detail(context, "map inputs");
            }
            uint reusedDomes = 0;
            BindMapInputs(context, ground);
            for (int level = 0; level < Levels; level++)
            {
                if ((draw >> level & 1u) == 0u)
                    continue;
                bool completing = level == 0 && finish;
                float since = completing ? _preparedSince : now;
                ref DomeStamp stamp = ref DomesDrawn[level];
                if (!completing && stamp.Matches(Squares[level], view, _half, since, fade))
                    reusedDomes |= 1u << level;
                else
                {
                    stamp = default;
                    if (completing && publish)
                        _fineWork.PublishFine(context, _slices);
                    else
                        DrawDomes(context, view, level, since, groundLift, trail, completing ? 2 : 0);
                    stamp = new DomeStamp {
                        Grid = Squares[level], Interval = _shown.Number, Half = _half,
                        Radius = view.LowGround, Depth = view.Depth, Outward = _outward, Since = since,
                        Fade = fade, Above = completing ? _preparedAbove : _above
                    };
                }

                GpuTime.Detail(context, DomeLabels[level]);
                // The swells of the even sheet, and where the base hangs lower: added up.
                PutPass(context, view, level, since, FloorTexels, groundLift, trail, 0, completing);
                context.ClearRenderTargetView(_swell.Targets[level], new RawColor4(0f, 0f, 0f, 0f));
                Into(context, FloorTexels, _swell.Targets[level]);
                context.OutputMerger.SetBlendState(_add);
                Squared(context, _vsSwells, _psSwells, 58, _shown.Swells, _shown.SwellCount);

                // What comes from the conditions, with the high sheet's own share; and on top of that the anvils.
                Array.Copy(_floor.Targets, level * FloorLayers, FloorTargets, 0, FloorLayers);
                FloorTargets[FloorLayers] = _highSum.Targets[0];
                FloorTargets[FloorLayers + 1] = _highSum.Targets[1];     // (nothing yet: the shader writes it so)
                Into(context, FloorTexels, FloorTargets);
                context.OutputMerger.SetBlendState(null);
                context.PixelShader.SetShaderResource(62, _swell.View);
                context.PixelShader.SetShaderResource(64, _evenView);
                Full(context, _psFloor);
                context.PixelShader.SetShaderResource(62, null);
                Into(context, FloorTexels, _highSum.Targets);
                context.OutputMerger.SetBlendState(_add);
                Squared(context, _vsSwells, _psAnvils, 58, _shown.Anvils, _shown.AnvilCount);
                context.OutputMerger.SetBlendState(null);

                // And from those sums the high sheet as it is drawn, with its fibres: worked out here once, and read by the walk in one look.
                PutPass(context, view, level, since, Texels, groundLift, trail, 0, completing);
                Into(context, Texels, _high.Targets[level]);
                context.PixelShader.SetShaderResource(60, _highSum.View);
                Full(context, _psVeil);
                GpuTime.Detail(context, SheetLabels[level]);
                context.PixelShader.SetShaderResource(60, null);
            }

            // What can be passed over: after all the squares, since a square's rain is looked for on wider ones.
            context.OutputMerger.SetRenderTargets((RenderTargetView)null);
            context.PixelShader.SetShaderResource(47, _slices.View);
            context.PixelShader.SetShaderResource(48, _floor.View);
            context.PixelShader.SetShaderResource(49, _high.View);
            for (int level = 0; level < Levels; level++)
            {
                if ((draw >> level & 1u) == 0u)
                    continue;
                float since = level == 0 && finish ? _preparedSince : now;
                PutPass(context, view, level, since, SpanTexels, groundLift, trail);
                Into(context, SpanTexels, _spanWork.Targets[0]);
                Full(context, _psSpan);
                for (int m = 1; m < SpanCopies; m++)
                {
                    context.PixelShader.SetShaderResource(63, null);
                    Into(context, SpanTexels >> m, _spanWork.Targets[m]);
                    context.PixelShader.SetShaderResource(63, _spanWork.Each[m - 1]);
                    Full(context, _psSpanHalf);
                }

                for (int m = 0; m < SpanCopies; m++)
                {
                    // PSSpanHalf left the full-size constants in place for copy zero.
                    if (m != 0)
                        PutPass(context, view, level, since, SpanTexels >> m, groundLift, trail);
                    Into(context, SpanTexels >> m, _span.Targets[level * SpanCopies + m]);
                    context.PixelShader.SetShaderResource(63, _spanWork.Each[m]);
                    Full(context, _psSpanRound);
                }
                GpuTime.Detail(context, SpanLabels[level]);

                context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                context.PixelShader.SetShaderResource(63, null);
            }
            if (PerfTrace.On) PerfTrace.Put("dome_cache", "due,reused", draw, reusedDomes);
        }

        /// <summary>Puts the maps where CloudShape.hlsl reads them, with the conditions' own. For the walk, the light volume, the shadow on the ground, the rain, the sky's light: everything that asks Cloud.</summary>
        public static void Bind(CommonShaderStage stage)
        {
            if (!_good)
                return;
            stage.SetConstantBuffer(5, _nest);
            stage.SetShaderResource(47, _slices.View);
            stage.SetShaderResource(48, _floor.View);
            stage.SetShaderResource(49, _high.View);
            stage.SetShaderResource(56, _span.View);
            ConditionsCard.Bind(stage);
        }

        public static void Unbind(CommonShaderStage stage)
        {
            stage.SetShaderResource(47, null);
            stage.SetShaderResource(48, null);
            stage.SetShaderResource(49, null);
            stage.SetShaderResource(56, null);
            ConditionsCard.Unbind(stage);
        }

        // ---- making and letting go --------------------------------------------------------------------------------------------

        // The noise that the high sheet is made of (CloudVeil.hlsl), with smaller copies, so that a look can be as wide as the stretch of a fibre it stands for. Made from the sky's own block:
        // in x the heads, worked out first and averaged then (the mean of the heads is not the head of the mean), in y its even noise as it is.
        // Worked out once, beside the sky's block and not on the drawing thread: without a device that is all that is done. (The textures are made again each time the weathers are switched.)
        private static readonly byte[][] VeilMade = new byte[VeilCopies][];

        internal static void MakeVeil(Device device, byte[] puff)
        {
            var boxes = new DataBox[VeilCopies];
            var held = new GCHandle[VeilCopies];
            byte[] now = null;
            try
            {
                for (int copy = 0, side = VeilSide; copy < VeilCopies; copy++, side /= 2)
                {
                    now = VeilMade[copy] ?? (VeilMade[copy] = VeilAt(copy, side, puff, now));
                    held[copy] = GCHandle.Alloc(now, GCHandleType.Pinned);
                    boxes[copy] = new DataBox(held[copy].AddrOfPinnedObject(), side * 2, side * side * 2);
                }

                if (device == null)
                    return;
                _veil = GpuMemory.Made(new Texture3D(device, new Texture3DDescription
                {
                    Width = VeilSide, Height = VeilSide, Depth = VeilSide, MipLevels = VeilCopies, Format = Format.R8G8_UNorm, Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource,
                }, boxes), "CloudMaps.veil");
                _veilView = new ShaderResourceView(device, _veil);
            }
            finally
            {
                foreach (GCHandle one in held)
                    if (one.IsAllocated)
                        one.Free();
            }
        }

        private static byte[] VeilAt(int copy, int side, byte[] puff, byte[] now)
        {
            var next = new byte[side * side * side * 2];
            if (copy == 0)
                for (int n = 0; n < side * side * side; n++)
                {
                    float head = MathHelper.Clamp((puff[n * 4 + 2] / 255f - 0.36f) * 2.6f, 0f, 1f);
                    next[n * 2] = (byte)(head * head * MathHelper.Clamp(puff[n * 4] / 255f * 3f - 0.6f, 0f, 1f) * 255f + 0.5f);
                    next[n * 2 + 1] = puff[n * 4 + 3];
                }
            else
                for (int z = 0; z < side; z++)
                    for (int y = 0; y < side; y++)
                        for (int x = 0; x < side * 2; x++)
                        {
                            int row = side * 4, sheet = side * side * 8, at = z * 2 * sheet + y * 2 * row + (x >> 1) * 4 + (x & 1);
                            next[(z * side + y) * side * 2 + x] = (byte)((now[at] + now[at + 2] + now[at + row] + now[at + row + 2] + now[at + sheet] + now[at + sheet + 2] + now[at + sheet + row] + now[at + sheet + row + 2] + 4) / 8);
                        }
            return next;
        }

        private static void Make(Device device, byte[] puff)
        {
            Release();
            _device = device;
            device.CheckThreadingSupport(out bool _, out bool lists);
            _shifts = !lists;
            try
            {
                var wanted = new List<string[]>();
                Shaders(wanted);
                string failed = ShaderBin.CompileEach(wanted);
                if (failed != null)
                    throw new InvalidOperationException("the cloud's maps: " + failed);
                var built = new Dictionary<string, ShaderBin.Built>();
                foreach (string one in Entries)
                    built[one.Split(':')[0]] = ShaderBin.Compile(Text, one.Split(':')[0], one.Split(':')[1]);
                _vsDomes = new VertexShader(device, built["VSDomes"].Bytecode);
                _vsSwells = new VertexShader(device, built["VSSwells"].Bytecode);
                _vsFull = new VertexShader(device, built["VSFull"].Bytecode);
                _psDomes = new PixelShader(device, built["PSDomes"].Bytecode);
                _psSwells = new PixelShader(device, built["PSSwells"].Bytecode);
                _psAnvils = new PixelShader(device, built["PSAnvils"].Bytecode);
                _psFloor = new PixelShader(device, built["PSFloor"].Bytecode);
                _psVeil = new PixelShader(device, built["PSVeil"].Bytecode);
                _psSpan = new PixelShader(device, built["PSSpan"].Bytecode);
                _psSpanHalf = new PixelShader(device, built["PSSpanHalf"].Bytecode);
                _psSpanRound = new PixelShader(device, built["PSSpanRound"].Bytecode);
                foreach (ShaderBin.Built one in built.Values)
                    one.Dispose();

                var blend = new BlendStateDescription { IndependentBlendEnable = false };
                blend.RenderTarget[0] = new RenderTargetBlendDescription(true, BlendOption.One, BlendOption.One, BlendOperation.Maximum, BlendOption.One, BlendOption.One, BlendOperation.Maximum, ColorWriteMaskFlags.All);
                _most = new BlendState(device, blend);
                blend.RenderTarget[0] = new RenderTargetBlendDescription(true, BlendOption.One, BlendOption.One, BlendOperation.Add, BlendOption.One, BlendOption.One, BlendOperation.Add, ColorWriteMaskFlags.All);
                _add = new BlendState(device, blend);
                _flat = new RasterizerState(device, new RasterizerStateDescription { CullMode = CullMode.None, FillMode = FillMode.Solid, IsDepthClipEnabled = false });
                _clipped = new RasterizerState(device, new RasterizerStateDescription { CullMode = CullMode.None, FillMode = FillMode.Solid, IsDepthClipEnabled = false, IsScissorEnabled = true });
                _fineWork = new Layers(device, Texels, FineLayers, 1, Format.R16G16B16A16_Float);
                _nest = GpuMemory.Made(new Buffer(device, 16 * NestNumbers, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "CloudMaps.nest");
                _pass = GpuMemory.Made(new Buffer(device, sizeof(PassData), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "CloudMaps.pass");
                _slices = new Layers(device, Texels, SliceFirst(Levels), 1, Format.R16G16B16A16_Float);
                _floor = new Layers(device, FloorTexels, FloorLayers * Levels, 1, Format.R16G16B16A16_Float);
                _high = new Layers(device, Texels, Levels, 1, Format.R16G16B16A16_Float);
                _highSum = new Layers(device, FloorTexels, 2, 1, Format.R16G16B16A16_Float);
                _swell = new Layers(device, FloorTexels, Levels, 1, Format.R16G16B16A16_Float);
                _span = new Layers(device, SpanTexels, Levels, SpanCopies, Format.R32G32B32A32_Float);
                _spanWork = new Layers(device, SpanTexels, 1, SpanCopies, Format.R32G32B32A32_Float, true);
                _even = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                {
                    Width = Conditions.Wide, Height = Conditions.Tall, ArraySize = 1, MipLevels = 1, Format = Format.R32G32B32A32_Float,
                    SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                }), "CloudMaps.even");
                _evenView = new ShaderResourceView(device, _even);
                MakeVeil(device, puff);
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
            _good = false;
            _pending = false;
            _resizeHalf = _ownerLow = 0f;
            _cooldown = 0;
            _nextLoad = Load.Normal;
            _evenOf = -1;
            _half = 0f;
            SlabLow = SlabHigh = BaseHigh = BaseHere = 0f;
            Big = 1f;
            Array.Clear(Squares, 0, Squares.Length);
            Array.Clear(SingleTarget, 0, SingleTarget.Length);
            Array.Clear(DomeTargets, 0, DomeTargets.Length);
            Array.Clear(FloorTargets, 0, FloorTargets.Length);
            Dispose(ref _shown); Dispose(ref _next);
            Dispose(ref _fineWork); Dispose(ref _clipped);
            Dispose(ref _slices); Dispose(ref _floor); Dispose(ref _high); Dispose(ref _highSum); Dispose(ref _swell); Dispose(ref _span); Dispose(ref _spanWork);
            Dispose(ref _evenView); Dispose(ref _even); Dispose(ref _veilView); Dispose(ref _veil);
            Dispose(ref _vsDomes); Dispose(ref _vsSwells); Dispose(ref _vsFull);
            Dispose(ref _psDomes); Dispose(ref _psSwells); Dispose(ref _psAnvils); Dispose(ref _psFloor); Dispose(ref _psVeil); Dispose(ref _psSpan); Dispose(ref _psSpanHalf); Dispose(ref _psSpanRound);
            Dispose(ref _most); Dispose(ref _add); Dispose(ref _flat); Dispose(ref _nest); Dispose(ref _pass);
            _device = null;
        }
    }
}
