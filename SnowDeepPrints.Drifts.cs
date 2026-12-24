using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // Drifts: the map of 64 m round the camera in tiles of 4 m, each kept at its own place in the world. A tile is worked out only if something stands near it, and again only when that, the wind, the
    // ground or what lies on it has changed; then the snow goes over to its new shape by small steps, as a wind would shift it.
    internal static partial class SnowDeepPrints
    {
        private const int Cells = 512, TileCells = 32, Tiles = Cells / TileCells;
        private const float Cell = 0.125f, TileWide = Cell * TileCells, Out = Cells * Cell * 0.46f;
        private const float Reaches = 10f;                  // metres from a thing to where its drift ends
        private const int StandsEach = 6, SoftEach = 6, DriftEach = 2, EmptyEach = 24;         // tiles a frame at the most, of one kind (one of the last takes 0.04 ms, measured 23 Dec)
        private const float StepHigh = 0.012f, StepShare = 0.05f, Again = 0.8f;                 // one step of the snow towards its new shape, and the seconds between two
        private const int Steps = 45;
        // The coarsest heights that are told: those of 64 cm show neither drift nor ripple, and what is told with the last one is taken by the depth for new ground (it would make its map anew, tell us, and so on for ever).
        private const int Coarsest = 6;

        private struct Tile
        {
            public bool Held, Empty;            // holds the tile At; nothing in it but "as it lies"
            public Vector2I At;
            public bool Stands, Soft;           // what stands there, and that evened out, are still to be made
            public bool At1;                    // its first drift goes in at once: nobody has seen it
            public bool Edge;                   // made while some of what is round it was not known yet
            public int Steps;                   // steps still to go
            public float Next;                  // not before (seconds, _clock)
            public float Deep;                  // SnowDeepLies.Most when it was last made
        }

        private static readonly Tile[] Held = new Tile[Tiles * Tiles];
        private static readonly Vector2I[] Order = Ordered();
        private static int _tilesLaid = -1;
        private static float _clock;
        private static Texture2D _drift, _stands, _soft, _worked, _plain;
        private static ShaderResourceView _standsFrom, _softFrom;
        private static UnorderedAccessView _driftInto, _standsInto, _softInto, _workedInto;
        private static ComputeShader _csStands, _csSoft, _csDrift;
        private static Buffer _numbersNow, _part;
        private static SamplerState _round, _clamped;
        private static int _done;                           // tiles worked out since the start, for the test
        internal static int DriftsDone => _done;
        internal static bool DriftsWait;                    // something is still to be done
        private static bool _whole = true;                  // the first drifts by this frame of measure are laid (or it took too long)
        private static float _wholeBy;
        /// <summary>False only while the first drifts by a new frame of measure are being made, or its list of prints: the sheet waits for them, two seconds at the most. True when there are none to be made.</summary>
        internal static bool Ready => _whole && ListReady;

        [StructLayout(LayoutKind.Sequential)]
        private struct Part
        {
            public Vector4I At;
            public Vector4 How;
            public Vector4I Grids;
        }

        internal static string DriftStatus => DriftView == null ? "no drifts" : "drifts round " + _standing.Count.ToString(CultureInfo.InvariantCulture) + " grids" + (DriftsWait ? ", being shaped" : "");

        // ---- the wind ----------------------------------------------------------------------------------------------

        // Snow lies as the wind of the last minutes laid it. The way of that is kept until it has really turned: ripples and drifts are drawn along it, and all of them would swim over the ground if it
        // went with every breath. Then they flatten, and rise again the new way.
        private static Vector3 _windLaid = Vector3.Forward, _windMean;
        private static bool _windKnown, _turning;
        private static float _blows;                        // how strongly it shapes the snow, 0 to 1, without the dial, as given to the shaders
        private static int _sweep = Coarsest + 1;                      // the slice of the heights that is told next, after a change of the wind
        private static float _sweepNext, _blowNext, _dialThen = -1f;

        /// <summary>For the checks: this wind (world, metres a second) has blown for long.</summary>
        internal static void PutWind(Vector3 wind)
        {
            _windMean = wind;
            _windLaid = wind.LengthSquared() > 1e-4f ? Vector3.Normalize(wind) : Vector3.Forward;
            _windKnown = true;
            _turning = false;
            _blows = Strength(wind.Length());
        }

        internal static float Blows => _blows;
        private static float Strength(float speed) => (float)Math.Round(MathHelper.SmoothStep(0f, 1f, MathHelper.Clamp((speed - 2f) / 11f, 0f, 1f)) * 20f) / 20f;

        internal static bool WindHeld;      // (a check has put it)
        private static void Wind(SnowFrame frame)
        {
            _clock += frame.Seconds;
            if (!WindHeld)
            {
                Vector3 now = WeatherState.WindDirection * WeatherState.Blows(WeatherState.WindSpeedLocal);
                if (!_windKnown)
                    PutWind(now);
                // (Over some four minutes, a strong wind sooner than a weak one: it carries more.)
                _windMean += (now - _windMean) * Math.Min(frame.Seconds * (0.4f + 0.12f * now.Length()) / 240f, 1f);
            }

            float speed = _windMean.Length(), goal = Strength(speed);
            if (speed > 2.5f && Vector3.Dot(_windMean / speed, _windLaid) < 0.9f)
                _turning = true;
            if (_turning)
                goal = 0f;
            if (_clock > _blowNext && _sweep > Coarsest)
            {
                float was = _blows;
                if (_turning && _blows <= 0f)
                {
                    _turning = false;
                    if (speed > 1e-3f)
                        _windLaid = _windMean / speed;
                    WindChanged();
                }
                else if (Math.Abs(goal - _blows) > (goal == 0f || _turning ? 0.01f : 0.09f) || _blows < goal && _blows > 0f && _rising)
                {
                    _blows = MathHelper.Clamp(goal, _blows - 0.1f, _blows + 0.1f);
                    _rising = _blows < goal;
                    WindChanged();
                }

                // (The open snow has its shapes from what the weather has done to it, SnowFace.hlsli; by this wind only where nobody says that: the checks.)
                if ((_blows != was || _dialThen >= 0f && _dialThen != frame.Drifts) && SnowDeepLies.FaceView == null)
                    _sweep = 0;
                if (_dialThen >= 0f && _dialThen != frame.Drifts)
                    WindChanged();
                _dialThen = frame.Drifts;
                _blowNext = _clock + 1.5f;
            }

            // (All the heights go by it. Told a slice at a time, so that no frame has them all to make.)
            if (_sweep <= Coarsest && _clock >= _sweepNext)
            {
                Say(new Vector2(-1e5f), new Vector2(1e5f), _sweep, _sweep);
                _sweep++;
                _sweepNext = _clock + 0.12f;
            }
        }

        private static bool _rising;
        private static void WindChanged()
        {
            for (int k = 0; k < Held.Length; k++)
                if (Held[k].Held && !Held[k].Empty)
                    Held[k].Steps = Steps;
        }

        // ---- what stands about -------------------------------------------------------------------------------------

        private sealed class Standing
        {
            public long Id;
            public Vector3I Dims;
            public Vector3D At;                 // its lowest corner, in the world
            public Vector3D Along, Upward;      // and two of its axes
            public object Shape;                // the same as long as nobody has built on it
            public Vector2 Low, High;           // what it covers, frame metres
            public bool Seen, Mobile;
        }

        private static readonly List<Standing> _standing = new List<Standing>();
        private static object _blocksThen;
        private static uint _goes;                          // a bit for each grid of the shadow that is under way

        private static void Look(SnowFrame frame, FallShadow.State state)
        {
            _goes = 0;
            foreach (Standing one in _standing)
                one.Seen = false;
            bool other = !ReferenceEquals(state?.Blocks, _blocksThen);
            for (int e = 0; state?.Blocks != null && e < state.Count; e++)
            {
                ref FallShadow.Grid grid = ref state.Grids[e];
                if (grid.Velocity.LengthSquared() > 0.09f)
                {
                    _goes |= 1u << e;
                    continue;
                }

                MatrixD world = MatrixD.Invert(grid.WorldInv);
                double half = 0.5 * grid.Size;
                Vector3D corner = Vector3D.Transform((Vector3D)(Vector3)grid.Min * grid.Size - new Vector3D(half), world);
                long id = grid.Id;
                Standing known = _standing.Find(s => s.Id == id);
                object shape = (object)grid.Occupied ?? state.Blocks;
                if (known != null && known.Dims == grid.Dims && (known.At - corner).LengthSquared() < 0.03 && (known.Along - world.Right).LengthSquared() + (known.Upward - world.Up).LengthSquared() < 0.0008
                    && (!other || ReferenceEquals(known.Shape, shape)))
                {
                    known.Seen = true;
                    continue;
                }

                if (known == null)
                    _standing.Add(known = new Standing { Id = grid.Id });
                else
                    Stale(known.Low, known.High, true);
                known.Seen = true;
                known.Dims = grid.Dims;
                known.At = corner;
                known.Along = world.Right;
                known.Upward = world.Up;
                known.Shape = shape;
                bool first = known.High == Vector2.Zero && !grid.Mobile;      // (a building that was there before anybody looked has its drifts at once, a ship that comes down gets them by and by)
                known.Mobile = grid.Mobile;
                Vector3 low = new Vector3(float.MaxValue), high = new Vector3(float.MinValue);
                for (int k = 0; k < 8; k++)
                {
                    Vector3 p = frame.In(Vector3D.Transform(((Vector3D)(Vector3)grid.Min + new Vector3D((k & 1) * grid.Dims.X, (k >> 1 & 1) * grid.Dims.Y, (k >> 2) * grid.Dims.Z)) * grid.Size - new Vector3D(half), world));
                    low = Vector3.Min(low, p);
                    high = Vector3.Max(high, p);
                }

                known.Low = new Vector2(low.X, low.Y);
                known.High = new Vector2(high.X, high.Y);
                Stale(known.Low, known.High, true, first);
            }

            _blocksThen = state?.Blocks;
            for (int k = _standing.Count - 1; k >= 0; k--)
                if (!_standing[k].Seen)
                {
                    Stale(_standing[k].Low, _standing[k].High, true);
                    _standing.RemoveAt(k);
                }
        }

        // What stands (or lies) between these has changed: the tiles there and as far round as it reaches are to be made again. `more`: also those that have been empty so far.
        private static void Stale(Vector2 low, Vector2 high, bool more, bool at1 = false)
        {
            for (int k = 0; k < Held.Length; k++)
            {
                ref Tile one = ref Held[k];
                if (!one.Held || one.Empty && !more)
                    continue;
                float x = one.At.X * TileWide, y = one.At.Y * TileWide;
                if (x > high.X + Reaches || y > high.Y + Reaches || x + TileWide < low.X - Reaches || y + TileWide < low.Y - Reaches)
                    continue;
                one.Stands |= x < high.X + 1f && y < high.Y + 1f && x + TileWide > low.X - 1f && y + TileWide > low.Y - 1f;
                one.Soft = true;
                one.Steps = Steps;
                one.At1 |= at1;
                one.Empty = false;
            }
        }

        // The ground there, or what lies on it, has changed (any thread: SnowDeep.Touched).
        private struct Changed { public Vector2 Low, High; public int Laid; }
        private static readonly List<Changed> UnderChanged = new List<Changed>();
        [ThreadStatic] private static bool _telling;

        internal static void Under(Vector2 low, Vector2 high, int laid)
        {
            if (_telling || DriftView == null)
                return;
            lock (UnderChanged)
                if (UnderChanged.Count < 256)
                    UnderChanged.Add(new Changed { Low = low, High = high, Laid = laid });
        }

        private static void Say(Vector2 low, Vector2 high, int last) => Say(low, high, 0, last);
        private static void Say(Vector2 low, Vector2 high, int first, int last)
        {
            _telling = true;
            try { SnowDeep.Touched(low, high, first, last); }
            finally { _telling = false; }
        }

        private static void TakeUnder(int laid)
        {
            lock (UnderChanged)
            {
                foreach (Changed one in UnderChanged)
                {
                    if (one.Laid != laid)
                        continue;
                    for (int k = 0; k < Held.Length; k++)
                    {
                        ref Tile tile = ref Held[k];
                        float x = tile.At.X * TileWide, y = tile.At.Y * TileWide;
                        if (!tile.Held || tile.Empty || x > one.High.X + 1f || y > one.High.Y + 1f || x + TileWide < one.Low.X - 1f || y + TileWide < one.Low.Y - 1f)
                            continue;
                        tile.Stands = tile.Soft = true;
                        // (As many steps as so much more or less snow takes.)
                        tile.Steps = Math.Max(tile.Steps, Math.Min(6 + (int)(Math.Abs(SnowDeepLies.Most - tile.Deep) / StepHigh), Steps));
                    }
                }

                UnderChanged.Clear();
            }
        }

        // ---- the map -----------------------------------------------------------------------------------------------

        private static Vector2I[] Ordered()
        {
            var all = new List<Vector2I>();
            for (int y = 0; y < Tiles; y++)
                for (int x = 0; x < Tiles; x++)
                    all.Add(new Vector2I(x, y));
            double Off(Vector2I p) => (p.X - 7.5) * (p.X - 7.5) + (p.Y - 7.5) * (p.Y - 7.5);
            all.Sort((a, b) => Off(a).CompareTo(Off(b)));
            return all.ToArray();
        }

        private static bool NearStanding(Vector2I at, float reach, bool building = false)
        {
            float x = at.X * TileWide, y = at.Y * TileWide;
            foreach (Standing one in _standing)
                if (!(building && one.Mobile) && x < one.High.X + reach && y < one.High.Y + reach && x + TileWide > one.Low.X - reach && y + TileWide > one.Low.Y - reach)
                    return true;
            return false;
        }

        internal static void Drifts(Device device, DeviceContext context, SnowFrame frame, FallShadow.State state)
        {
            // (The blocks near by are looked at only while somebody goes by them.)
            FallShadow.Keep(FallShadow.Straight);
            if (_tilesLaid != frame.Laid)
            {
                _tilesLaid = frame.Laid;
                Array.Clear(Held, 0, Held.Length);
                _standing.Clear();
                _blocksThen = null;
                // (What it held lies elsewhere by the new one.)
                if (DriftView != null)
                {
                    context.ClearUnorderedAccessView(_driftInto, new SharpDX.Mathematics.Interop.RawVector4(0f, 1f, 0f, 0f));
                    context.ClearUnorderedAccessView(_standsInto, new SharpDX.Mathematics.Interop.RawVector4(0f, 9f, 0f, 0f));
                    context.ClearUnorderedAccessView(_softInto, new SharpDX.Mathematics.Interop.RawVector4(0f, 0f, 0f, 0f));
                }

                _whole = false;
                _wholeBy = _clock + 2f;
            }

            Look(frame, state);
            bool fresh = DriftView == null;
            if (fresh)
            {
                if (_standing.Count == 0)
                {
                    _whole = true;
                    return;
                }

                Make(device, context);
            }

            // (By ground or snow that is not known yet they would only be made twice.)
            if (!SnowDeepStubs.Squares_ && !(SnowDeepGround.Ready && SnowDeepLies.Ready))
            {
                _wholeBy = _clock + 2f;
                DriftsWait = true;
                return;
            }

            TakeUnder(frame.Laid);

            // The tiles that are round the camera now.
            var first = new Vector2I((int)Math.Floor((frame.Eye.X - Out) / TileWide), (int)Math.Floor((frame.Eye.Y - Out) / TileWide));
            for (int y = first.Y; y < first.Y + Tiles; y++)
                for (int x = first.X; x < first.X + Tiles; x++)
                {
                    ref Tile one = ref Held[(x & (Tiles - 1)) + Tiles * (y & (Tiles - 1))];
                    if (one.Held && one.At.X == x && one.At.Y == y)
                        continue;
                    var at = new Vector2I(x, y);
                    one = new Tile { Held = true, At = at, At1 = !fresh || NearStanding(at, Reaches, true) };
                    if (NearStanding(at, Reaches))
                    {
                        one.Stands = one.Soft = true;
                        one.Steps = one.At1 ? 1 : Steps;
                    }
                    else
                        one.Empty = one.Stands = true;      // (cleared below: Stands says that it is still to be)
                }

            int stands = 0, soft = 0, drifts = 0, empty = 0;
            bool waits = false;
            SnowNumbers numbers = default;
            bool given = false;
            void Ready()
            {
                if (given)
                    return;
                given = true;
                numbers = SnowDeep.Told(frame);
                if (SnowDeepStubs.Squares_)
                    SnowDeepStubs.Drive(ref numbers);       // (outside the game)
                context.UpdateSubresource(ref numbers, _numbersNow);
                SnowDeep.Bind(context.ComputeShader, _round, _clamped);
                context.ComputeShader.SetConstantBuffer(0, _numbersNow);
                context.ComputeShader.SetConstantBuffer(1, _part);
                FallShadow.Bind(context.ComputeShader);
            }

            void Run(ComputeShader with, Vector2I at, UnorderedAccessView into, bool at1)
            {
                var part = new Part
                {
                    At = new Vector4I(at.X * TileCells, at.Y * TileCells, first.X * TileCells, first.Y * TileCells),
                    How = new Vector4(_blows * frame.Drifts, at1 ? 1f : 0f, StepHigh, StepShare), Grids = new Vector4I((int)_goes, 0, 0, 0),
                };
                context.UpdateSubresource(ref part, _part);
                context.ComputeShader.Set(with);
                context.ComputeShader.SetUnorderedAccessView(0, into);
                context.Dispatch(TileCells / 8, TileCells / 8, 1);
                _done++;
            }

            // What stands, first of all: the rest goes by that of the tiles round about.
            foreach (Vector2I off in Order)
            {
                ref Tile one = ref At(first, off);
                if (!one.Stands)
                    continue;
                if (one.Empty)
                {
                    if (empty >= EmptyEach) { waits = true; continue; }
                    empty++;
                    one.Stands = one.At1 = false;
                    var to = new Vector2I((one.At.X & (Tiles - 1)) * TileCells, (one.At.Y & (Tiles - 1)) * TileCells);
                    context.CopySubresourceRegion(_plain, 0, null, _drift, 0, to.X, to.Y);
                    context.CopySubresourceRegion(_plain, 1, null, _stands, 0, to.X, to.Y);
                    context.CopySubresourceRegion(_plain, 2, null, _soft, 0, to.X, to.Y);
                    continue;
                }

                if (stands >= StandsEach) { waits = true; continue; }
                stands++;
                Ready();
                Run(_csStands, one.At, _standsInto, false);
                one.Stands = false;
                for (int k = 0; k < 9; k++)
                {
                    ref Tile by = ref Held[(one.At.X + k % 3 - 1 & (Tiles - 1)) + Tiles * (one.At.Y + k / 3 - 1 & (Tiles - 1))];
                    if (by.Held && !by.Empty)
                        by.Soft = true;
                }
            }

            context.ComputeShader.SetUnorderedAccessView(0, null);
            if (stands == 0 && !waits)
            {
                if (given)
                    context.ComputeShader.SetShaderResource(7, _standsFrom);
                foreach (Vector2I off in Order)
                {
                    ref Tile one = ref At(first, off);
                    if (!one.Soft || one.Empty)
                        continue;
                    if (soft >= SoftEach) { waits = true; break; }
                    soft++;
                    Ready();
                    context.ComputeShader.SetShaderResource(7, _standsFrom);
                    Run(_csSoft, one.At, _softInto, false);
                    one.Soft = false;
                    one.Steps = Math.Max(one.Steps, 1);
                }

                context.ComputeShader.SetUnorderedAccessView(0, null);
            }

            if (stands == 0 && soft == 0 && !waits)
                foreach (Vector2I off in Order)
                {
                    ref Tile one = ref At(first, off);
                    // (At the edge of what is held some of what stands round about was not known: once more when it is.)
                    bool edge = off.X < 2 || off.Y < 2 || off.X > Tiles - 3 || off.Y > Tiles - 3;
                    if (one.Edge && !edge && !one.Empty)
                    {
                        one.Edge = false;
                        one.Steps = Math.Max(one.Steps, 15);
                    }

                    if (one.Empty || one.Steps <= 0)
                        continue;
                    waits = true;
                    one.At1 |= frame.Fade <= 0f || !_whole;     // (nobody sees it yet)
                    if (one.Next > _clock && !one.At1 || drifts >= DriftEach)
                        continue;
                    drifts++;
                    Ready();
                    context.ComputeShader.SetShaderResource(7, _standsFrom);
                    context.ComputeShader.SetShaderResource(8, _softFrom);
                    context.ComputeShader.SetShaderResource(3, DriftView);
                    Run(_csDrift, one.At, _workedInto, one.At1);
                    context.ComputeShader.SetUnorderedAccessView(0, null);
                    context.ComputeShader.SetShaderResource(3, null);
                    context.CopySubresourceRegion(_worked, 0, null, _drift, 0, (one.At.X & (Tiles - 1)) * TileCells, (one.At.Y & (Tiles - 1)) * TileCells);
                    one.Edge = edge;
                    one.Steps = one.At1 ? 0 : one.Steps - 1;
                    one.At1 = false;
                    one.Deep = one.Steps == 0 ? SnowDeepLies.Most : one.Deep;
                    one.Next = _clock + Again;
                    var low = new Vector2(one.At.X * TileWide, one.At.Y * TileWide);
                    Say(low - 0.2f, low + TileWide + 0.2f, 0, Coarsest);
                }

            DriftsWait = waits || stands + soft > 0;
            _whole |= !DriftsWait || _clock > _wholeBy;
            if (given)
            {
                SnowDeep.Unbind(context.ComputeShader);
                FallShadow.Unbind(context.ComputeShader);
            }
        }

        private static ref Tile At(Vector2I first, Vector2I off) => ref Held[(first.X + off.X & (Tiles - 1)) + Tiles * (first.Y + off.Y & (Tiles - 1))];

        private static unsafe void Make(Device device, DeviceContext context)
        {
            string text = ShaderText.Get("Snow3dPrints.hlsl");
            ComputeShader Made(string name)
            {
                using (ShaderBin.Built built = ShaderBin.Compile(text, name, "cs_5_0"))
                    return new ComputeShader(device, built.Bytecode);
            }

            _csStands = Made("CSStands");
            _csSoft = Made("CSSoft");
            _csDrift = Made("CSDrift");
            Texture2D Map(int cells, string name) => GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = cells, Height = cells, ArraySize = 1, MipLevels = 1, Format = Format.R16G16_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
            }), "SnowDeepPrints." + name);
            _drift = Map(Cells, "drift");
            _stands = Map(Cells, "stands");
            _soft = Map(Cells, "soft");
            _worked = Map(TileCells, "worked");
            _driftInto = new UnorderedAccessView(device, _drift);
            context.ClearUnorderedAccessView(_driftInto, new SharpDX.Mathematics.Interop.RawVector4(0f, 1f, 0f, 0f));
            // Three tiles with nothing in them: nothing laid and all left, nothing that stands, and that evened out.
            var none = new uint[3][];
            var boxes = new SharpDX.DataBox[3];
            uint[] is_ = { 0x3C000000u, 0x48800000u, 0u };        // (halves: 0 and 1, 0 and 9)
            var pins = new GCHandle[3];
            try
            {
                for (int k = 0; k < 3; k++)
                {
                    none[k] = new uint[TileCells * TileCells];
                    for (int n = 0; n < none[k].Length; n++)
                        none[k][n] = is_[k];
                    pins[k] = GCHandle.Alloc(none[k], GCHandleType.Pinned);
                    boxes[k] = new SharpDX.DataBox(pins[k].AddrOfPinnedObject(), TileCells * 4, 0);
                }

                _plain = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                {
                    Width = TileCells, Height = TileCells, ArraySize = 3, MipLevels = 1, Format = Format.R16G16_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource,
                }, boxes), "SnowDeepPrints.plain");
            }
            finally
            {
                foreach (GCHandle pin in pins)
                    if (pin.IsAllocated)
                        pin.Free();
            }

            _standsFrom = new ShaderResourceView(device, _stands);
            _softFrom = new ShaderResourceView(device, _soft);
            _standsInto = new UnorderedAccessView(device, _stands);
            _softInto = new UnorderedAccessView(device, _soft);
            _workedInto = new UnorderedAccessView(device, _worked);
            _numbersNow = GpuMemory.Made(new Buffer(device, new BufferDescription(Marshal.SizeOf(typeof(SnowNumbers)), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "SnowDeepPrints.numbers");
            _part = GpuMemory.Made(new Buffer(device, new BufferDescription(Marshal.SizeOf(typeof(Part)), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "SnowDeepPrints.part");
            SamplerStateDescription how = SamplerStateDescription.Default();
            how.Filter = Filter.MinMagMipLinear;
            how.AddressU = how.AddressV = how.AddressW = TextureAddressMode.Wrap;
            _round = new SamplerState(device, how);
            how.AddressU = how.AddressV = how.AddressW = TextureAddressMode.Clamp;
            _clamped = new SamplerState(device, how);
            Array.Clear(Held, 0, Held.Length);
            DriftView = new ShaderResourceView(device, _drift);
        }

        private static void ReleaseDrifts()
        {
            foreach (IDisposable one in new IDisposable[] { DriftView, _standsFrom, _softFrom, _driftInto, _standsInto, _softInto, _workedInto, _drift, _stands, _soft, _worked, _plain, _csStands, _csSoft, _csDrift, _numbersNow, _part, _round, _clamped })
                one?.Dispose();
            DriftView = _standsFrom = _softFrom = null;
            _driftInto = _standsInto = _softInto = _workedInto = null;
            _drift = _stands = _soft = _worked = _plain = null;
            _csStands = _csSoft = _csDrift = null;
            _numbersNow = _part = null;
            _round = _clamped = null;
            Array.Clear(Held, 0, Held.Length);
            _standing.Clear();
            _blocksThen = null;
            _tilesLaid = -1;
            _whole = true;
            lock (UnderChanged)
                UnderChanged.Clear();
        }
    }
}
