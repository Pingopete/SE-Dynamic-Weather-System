using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using MathHelper = VRageMath.MathHelper;
using Vector2 = VRageMath.Vector2;
using Vector3 = VRageMath.Vector3;
using Vector4 = VRageMath.Vector4;

namespace WeatherSurfaces
{
    /// <summary>
    /// 3D snow, depth: how many metres of snow lie where. The depth itself belongs to the world and is kept with the ground record (GroundRecord.Deep.cs); here it is told round the camera.
    ///
    ///   Told    on the record's own thread, after a pass: how much there is about, and every couple of seconds a small table of it round the camera, by place and by height. A new one that says nothing
    ///           else to be seen (under two millimetres, or a fiftieth) only takes the old one's place when the camera has moved on: a slow snowfall comes in steps of that size.
    ///   Step    on the drawing thread: the map the others read (SnowLiesAt), in pieces of 16 by 16 cells, by Shaders\Snow3dLies.hlsl, which puts to it how high and how steep the ground is and what stands
    ///           over it. A piece is made when it comes into reach, when the table says something else, when the ground there is another, when a grid has come down there or gone or been built on (SnowDeepLies.Cover.cs); and all of them again now and then.
    /// </summary>
    internal static partial class SnowDeepLies
    {
        private const int Cells = SnowDeepStubs.LiesCells, Slices = SnowDeepStubs.LiesSlices, Piece = 16, Pieces = Cells / Piece;
        private const int AtOnce = 32;                  // pieces in a frame at the most (of 768): 8192 cells
        private const int EachRest = 4, RestEvery = 4;  // and with nothing to do so many every so many frames, all of them in some twelve seconds
        private const float OwnRound = 4f;              // metres round a place that the layer on the planet's own snow goes by (OWN_ROUND of Snow3dLies.hlsl)
        private const float OwnThin = 0.06f, OwnWhole = 0.15f;      // metres of that layer up to which it goes by the ground alone, and from which its border is all its own

        /// <summary>Metres of snow on the planet's own snow, under what falls there; without the depth dial.</summary>
        internal static float OnOwn => 0.01f * MathHelper.Clamp(WeatherState.Snow3DOwn, 0f, 60f);

        /// <summary>SnowLiesAt (Shaders\SnowDeep.hlsli has its shape), or null.</summary>
        internal static ShaderResourceView View;

        /// <summary>What the weather has done to the surface, laid out as View is and made with it (SnowFaceAt in Shaders\SnowFace.hlsli), or null.</summary>
        internal static ShaderResourceView FaceView;

        internal static bool Ready => View != null && (_picture == null || _whole);

        /// <summary>The most snow there is on the ground within some 400 m of the camera, metres, the depth dial in it. Written by Update; under 4 mm nothing of the 3D snow runs.</summary>
        internal static volatile float Most;

        /// <summary>How high the camera is over the ground under it, metres. Written by Update.</summary>
        internal static volatile float EyeHigh = 1e6f;

        /// <summary>Once an update, game thread, only while it is switched on.</summary>
        internal static void Update()
        {
            PlanetFrame planets = Planets.Now;
            bool here = planets != null && planets.OnSkyPlanet;
            EyeHigh = here && ReferenceEquals(Planets.Under(planets), planets.Sky) ? WeatherState.OverGround : 1e6f;
            Most = here && !Faults.GroundRecord.Stopped && _mostOf == planets.Sky.Key ? _most * MathHelper.Clamp(WeatherState.Snow3DDepth, 0f, 4f) : 0f;
        }

        /// <summary>At unload.</summary>
        internal static void Reset()
        {
            Most = _most = 0f;
            _mostOf = 0L;
            EyeHigh = 1e6f;
            Volatile.Write(ref _table, null);
            _said = null;
        }

        /// <summary>For the status line, a few words.</summary>
        internal static string Status
        {
            get
            {
                CultureInfo c = CultureInfo.InvariantCulture;
                return "up to " + (100f * Most).ToString("0", c) + " cm about" + (_picture == null ? "" : _whole ? _waiting > 0 ? ", " + _waiting + " pieces to do" : "" : ", being made");
            }
        }

        // ---- on the ground record's thread ---------------------------------------------------------------------------

        private static volatile float _most;
        private static long _mostOf;
        private static GroundRecord.DeepTable _table;           // the newest, for the drawing thread
        private static GroundRecord.DeepTable _said;            // the last one that said something new (the record's thread only)
        private static int _changes, _passes;

        /// <summary>How long the last table took, and what a pass has spent on all this on the average, milliseconds.</summary>
        internal static double TableTook, PassTook;

        /// <summary>After a pass, on its thread, with the store in its hands.</summary>
        internal static void Told(GroundRecord.Store store, GroundRecord.Looks looks, GroundRecord.Ask ask)
        {
            if (store.Deep == null)
            {
                _most = 0f;
                return;
            }

            long began = Stopwatch.GetTimestamp();
            var reader = new GroundRecord.DeepReader(store, looks);
            float under = float.IsNaN(ask.Under) ? (float)(ask.Far - ask.LowRadius) : ask.Under, most = 0f;
            Vector3 up = ask.Camera, east = Vector3.Normalize(Vector3.Cross(Math.Abs(up.Y) > 0.999f ? Vector3.Right : Vector3.Up, up)), north = Vector3.Cross(up, east);
            for (int y = -2; y <= 2; y++)
                for (int x = -2; x <= 2; x++)
                    if (reader.Read(Vector3.Normalize(up + (east * x + north * y) * (200f / Math.Max(ask.LowRadius, 1f))), under - 120f, 120f, 3, Few, 0))
                        most = Math.Max(most, Math.Max(Few[0].W, Math.Max(Few[1].W, Few[2].W)));
            // (What falls lies on top of that. And where any lies, the survey may have missed a patch of the planet's own.)
            if (most >= 0.004f || reader.OwnSnow(up))
                most += OnOwn;
            _most = most;
            _mostOf = store.Key;

            SnowFrame frame = SnowDeep.Now;
            if (frame != null && frame.Planet == store.Key)
                Table(reader, ask, frame, under);
            PassTook += ((Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency - PassTook) * 0.05;
        }

        private static readonly Vector4[] Few = new Vector4[3];
        private static Vector4[] _spare;

        private static void Table(GroundRecord.DeepReader reader, GroundRecord.Ask ask, SnowFrame frame, float under)
        {
            const int Across = GroundRecord.DeepTable.Across, Up = GroundRecord.DeepTable.Up;
            const float Step = GroundRecord.DeepTable.Step;
            GroundRecord.DeepTable had = Volatile.Read(ref _table);
            float stepUp = Math.Max(0.4f * reader.Degree, 1f);
            Vector3 eye = frame.In((Vector3D)ask.Camera * ask.Far + frame.Middle);
            int x0 = (int)Math.Round(eye.X / Step) - Across / 2, y0 = (int)Math.Round(eye.Y / Step) - Across / 2, z0 = (int)Math.Round(under / stepUp) - Up / 2;
            bool same = had != null && had.Frame.Laid == frame.Laid && had.StepUp == stepUp && had.LowRadius == ask.LowRadius, moved = !same || Math.Abs(x0 - had.FirstX) >= 2 || Math.Abs(y0 - had.FirstY) >= 2 || Math.Abs(z0 - had.FirstZ) >= 3;
            if (!moved && ++_passes < 4)
                return;
            _passes = 0;
            if (!moved)
            {
                x0 = had.FirstX;
                y0 = had.FirstY;
                z0 = had.FirstZ;
            }

            long began = Stopwatch.GetTimestamp();
            var made = new GroundRecord.DeepTable { Frame = frame, FirstX = x0, FirstY = y0, FirstZ = z0, StepUp = stepUp, LowRadius = ask.LowRadius, Lies = _spare ?? new Vector4[Across * Across * Up] };
            _spare = null;
            for (int y = 0; y < Across; y++)
                for (int x = 0; x < Across; x++)
                {
                    Vector3D way = frame.Out(new Vector3((x0 + x) * Step, (y0 + y) * Step, 0f)) - frame.Middle;
                    var to = (Vector3)Vector3D.Normalize(way);
                    reader.Read(to, z0 * stepUp, stepUp, Up, made.Lies, (x + y * Across) * Up);
                    Vector3 worked = reader.Worked(to), blown = frame.WayIn(Conditions.Along(to, worked.X, worked.Y));
                    made.Works[x + y * Across] = new Vector4(blown.X, blown.Y, worked.Z, 0f);
                }

            // Does it say anything that is to be seen, against what the map was last made by?
            GroundRecord.DeepTable said = _said;
            bool news = said == null || said.Frame.Planet != frame.Planet || said.StepUp != made.StepUp || said.LowRadius != made.LowRadius;
            int both = 0;
            bool other = !news && said.Frame.Laid != frame.Laid;
            for (int y = 0; y < Across && other && !news; y++)
                for (int x = 0; x < Across && !news; x++)
                {
                    // (The frame has been laid anew since: at the same places of the world.)
                    Vector3 at = said.Frame.In(frame.Out(new Vector3((x0 + x) * Step, (y0 + y) * Step, 0f)));
                    float sx = at.X / Step - said.FirstX, sy = at.Y / Step - said.FirstY;
                    if (sx < 0f || sy < 0f || sx > Across - 1 || sy > Across - 1)
                        continue;
                    both++;
                    news |= Reworked(said.Works[(int)(sx + 0.5f) + (int)(sy + 0.5f) * Across], made.Works[x + y * Across], 0.06f);
                    for (int k = Math.Max(0, said.FirstZ - z0); k < Math.Min(Up, Up + said.FirstZ - z0); k++)
                    {
                        float was = Between(said, sx, sy, k + z0 - said.FirstZ).W, now = made.Lies[(x + y * Across) * Up + k].W;
                        news |= Math.Abs(now - was) > Math.Max(0.004f, 0.04f * was);
                    }
                }

            for (int y = 0; y < Across && !other && !news; y++)
                for (int x = 0; x < Across && !news; x++)
                {
                    int sx = x + x0 - said.FirstX, sy = y + y0 - said.FirstY, rise = z0 - said.FirstZ;
                    if (sx < 0 || sy < 0 || sx >= Across || sy >= Across)
                        continue;
                    both++;
                    news |= Reworked(said.Works[sx + sy * Across], made.Works[x + y * Across], 0.02f);
                    for (int k = Math.Max(0, -rise); k < Math.Min(Up, Up - rise); k++)
                    {
                        float was = said.Lies[(sx + sy * Across) * Up + k + rise].W, now = made.Lies[(x + y * Across) * Up + k].W;
                        news |= Math.Abs(now - was) > Math.Max(0.002f, 0.02f * was);
                    }
                }

            news |= both < Across * Across / 4;
            if (news)
            {
                _said = made;
                _changes++;
            }

            made.Changed = _changes;
            if (news || moved)
                Volatile.Write(ref _table, made);
            else
                _spare = made.Lies;     // (nobody has seen it)
            TableTook = (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
        }

        // Whether the surface has changed so far that it is to be made anew: by steps of a few millimetres.
        private static bool Reworked(in Vector4 was, in Vector4 now, float by) => Math.Abs(now.X - was.X) > by || Math.Abs(now.Y - was.Y) > by || Math.Abs(now.Z - was.Z) > by;

        /// <summary>What the newest table has at a place of a frame of measure, the ground there so high over the low ground: depth (no dial, no slope, no roof), cover, freshness, depth to be seen.</summary>
        internal static Vector4 At(SnowFrame frame, Vector2 place, float height)
        {
            GroundRecord.DeepTable from = Volatile.Read(ref _table);
            if (from == null)
                return Vector4.Zero;
            Vector3 at = from.Frame.Laid == frame.Laid ? new Vector3(place, 0f) : from.Frame.In(frame.Out(new Vector3(place, 0f)));
            return Between(from, at.X / GroundRecord.DeepTable.Step - from.FirstX, at.Y / GroundRecord.DeepTable.Step - from.FirstY, height / from.StepUp - from.FirstZ);
        }

        // (In steps from the table's first.)
        private static Vector4 Between(GroundRecord.DeepTable from, float x, float y, float z)
        {
            const int Across = GroundRecord.DeepTable.Across, Up = GroundRecord.DeepTable.Up;
            x = MathHelper.Clamp(x, 0f, Across - 1.001f);
            y = MathHelper.Clamp(y, 0f, Across - 1.001f);
            z = MathHelper.Clamp(z, 0f, Up - 1.001f);
            int i = (int)x, j = (int)y, k = (int)z;
            Vector4 sum = Vector4.Zero;
            for (int c = 0; c < 8; c++)
                sum += from.Lies[(i + (c & 1) + (j + (c >> 1 & 1)) * Across) * Up + k + (c >> 2)] * (((c & 1) == 0 ? 1f - (x - i) : x - i) * ((c >> 1 & 1) == 0 ? 1f - (y - j) : y - j) * (c < 4 ? 1f - (z - k) : z - k));
            return sum;
        }

        // ---- on the drawing thread -----------------------------------------------------------------------------------

        private const int JobRows = 8, JobPieces = 64;
        private static Texture2D _picture;
        private static UnorderedAccessView _into;
        private static ComputeShader _shader;
        private static Texture2D _face, _workedPicture;
        private static UnorderedAccessView _faceInto;
        private static ShaderResourceView _workedView;
        private static float _relief;           // the dial of the surface's shapes, as the heights were last told of it
        private static Texture3D _tablePicture;
        private static ShaderResourceView _tableView;
        private static Buffer _numbers, _job;
        private static SamplerState _round, _clamped;
        private static GroundRecord.DeepTable _sent;
        private static readonly Vector4[] Job = new Vector4[JobRows + JobPieces];

        private const byte Good = 0, Stale = 1, Other = 2, Cover = 3, Known = 4;      // Stale: made anew without a word; Other: and the drawing is told; Cover: what stands there is another, all of it in one frame; Known: and what covered it before was only guessed at
        private const int CoverAtOnce = 288;            // pieces in a frame at the most where something has been put up or taken away
        private static readonly long[] Held = new long[Slices * Pieces * Pieces];       // which piece of the ground lies there (Key)
        private static readonly byte[] State = new byte[Slices * Pieces * Pieces];
        private static readonly bool[] Grounded = new bool[Slices * Pieces * Pieces];   // whether the ground was there when it was made
        private static readonly List<KeyValuePair<float, int>> Due = new List<KeyValuePair<float, int>>();
        private static readonly List<SnowDeep.Touch> Touches = new List<SnowDeep.Touch>();
        private static bool _whole;
        internal static bool MadeUp;            // (outside the game only: over the made-up ground of SnowDeepStubs.cs)
        private static bool _goesOn;            // the frame has been laid anew and the map was whole: all of it is made in one frame, and nobody sees a thing
        private static SnowFrame _frame;        // the last one
        private static Vector2 _grain, _grainEast, _grainNorth;     // where the frame's origin and its axes lie in the pattern of the unevenness, which goes on over a frame laid anew
        private static readonly List<Vector4> Jobs = new List<Vector4>();
        private static readonly long[] MadeIn = new long[Slices * Pieces * Pieces];     // in which frame a piece was last made
        private static int _made, _rest, _waiting;
        private static float _dial, _ownDial, _own;     // the depth dial, and the layer on the planet's own snow, that the map was last made by; and that layer now
        private static Vector4 _groundLast;

        private static long Key(int x, int y) => ((long)(x + 0x40000000) << 32) | (uint)(y + 0x40000000);

        internal static void Shaders(List<string[]> into)
        {
            into.Add(new[] { ShaderText.Get("Snow3dLies.hlsl"), "CSSnowLies", "cs_5_0" });
        }

        /// <summary>This part's own rows of the numbers.</summary>
        internal static void Fill(ref SnowNumbers numbers, SnowFrame frame)
        {
            numbers.SpareLies = new Vector4(frame.Relief, FaceView != null ? 1f : 0f, 0f, 0f);
        }

        private static void Make(Device device)
        {
            using (ShaderBin.Built built = ShaderBin.Compile(ShaderText.Get("Snow3dLies.hlsl"), "CSSnowLies", "cs_5_0"))
                _shader = new ComputeShader(device, built.Bytecode);
            _picture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = Cells, Height = Cells, ArraySize = Slices, MipLevels = 1, Format = Format.R16G16_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
            }), "SnowDeepLies.map");
            _into = new UnorderedAccessView(device, _picture);
            View = new ShaderResourceView(device, _picture);
            _face = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = Cells, Height = Cells, ArraySize = Slices, MipLevels = 1, Format = Format.R16G16B16A16_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
            }), "SnowDeepLies.face");
            _faceInto = new UnorderedAccessView(device, _face);
            FaceView = new ShaderResourceView(device, _face);
            _workedPicture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = GroundRecord.DeepTable.Across, Height = GroundRecord.DeepTable.Across, ArraySize = 1, MipLevels = 1, Format = Format.R32G32B32A32_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
            }), "SnowDeepLies.worked");
            _workedView = new ShaderResourceView(device, _workedPicture);
            _relief = -1f;
            _tablePicture = GpuMemory.Made(new Texture3D(device, new Texture3DDescription
            {
                Width = GroundRecord.DeepTable.Across, Height = GroundRecord.DeepTable.Across, Depth = GroundRecord.DeepTable.Up, MipLevels = 1, Format = Format.R32G32B32A32_Float, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
            }), "SnowDeepLies.table");
            _tableView = new ShaderResourceView(device, _tablePicture);
            MakeStands(device);
            _numbers = new Buffer(device, new BufferDescription(System.Runtime.InteropServices.Marshal.SizeOf(typeof(SnowNumbers)), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
            _job = new Buffer(device, new BufferDescription(Job.Length * 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
            SamplerStateDescription how = SamplerStateDescription.Default();
            how.Filter = Filter.MinMagMipLinear;
            how.AddressU = how.AddressV = how.AddressW = TextureAddressMode.Wrap;
            _round = new SamplerState(device, how);
            how.AddressU = how.AddressV = how.AddressW = TextureAddressMode.Clamp;
            _clamped = new SamplerState(device, how);
            Array.Clear(Held, 0, Held.Length);
            _whole = _goesOn = false;
            _frame = null;
            _sent = null;
        }

        /// <summary>Once a frame, drawing thread, immediate context, before the game draws: the map is brought up to date with the camera and with what has changed, no more of it than fits its share of the frame.</summary>
        internal static void Step(Device device, DeviceContext context, SnowFrame frame)
        {
            FallShadow.Keep(FallShadow.Straight);       // (which grids stand here is then found out in fair weather too)
            if (_picture == null)
            {
                if (View != null)
                    return;     // (made up: SnowDeepStubs.cs)
                Make(device);
            }

            if (_frame == null || _frame.Laid != frame.Laid)
            {
                SnowFrame had = _frame;
                _goesOn = Turn(_frame, frame) && (_whole || _goesOn);
                Array.Clear(Held, 0, Held.Length);
                Carry(context, had, frame, _goesOn, _whole);
                _whole = false;
            }

            _frame = frame;
            // (The heights alone go by that dial, but for the coarsest, which show none of it: what is told with those is new ground to others.)
            if (_relief != frame.Relief && _relief >= 0f)
                SnowDeep.Touched(new Vector2(-1e5f), new Vector2(1e5f), 0, 6);
            _relief = frame.Relief;
            _own = OnOwn;
            if (!_whole || (frame.Number & 7) == 0)
                SeeGrids(frame);
            if (_whole)
                SeeHoles(frame);
            GroundRecord.DeepTable table = Volatile.Read(ref _table);
            if (table == null || table.Frame.Planet != frame.Planet || !_whole && !SnowDeepGround.Ready)
                return;
            // (One of the frame before will do as long as the camera has not left the middle of it.)
            if (table.Frame.Laid != frame.Laid)
            {
                Vector3 eye = table.Frame.In(frame.Camera) / GroundRecord.DeepTable.Step;
                if (Math.Max(Math.Abs(eye.X - table.FirstX - GroundRecord.DeepTable.Across / 2), Math.Abs(eye.Y - table.FirstY - GroundRecord.DeepTable.Across / 2)) > 6f)
                    return;
            }

            SnowNumbers numbers = SnowDeep.Told(frame);
            if (MadeUp)
                SnowDeepStubs.Drive(ref numbers);
            table = Find(table, frame, numbers);
            if (Due.Count == 0)
                return;

            if (!ReferenceEquals(_sent, table))
            {
                Send(context, table);
                _sent = table;
            }

            double radius = (frame.Origin - frame.Middle).Length();
            Vector3 begins = table.Frame.In(frame.Origin) / GroundRecord.DeepTable.Step, east = table.Frame.WayIn(frame.East), north = table.Frame.WayIn(frame.North);
            Job[0] = new Vector4(table.FirstX - begins.X, table.FirstY - begins.Y, table.FirstZ, 1f / table.StepUp);
            Job[1] = new Vector4((float)(radius - table.LowRadius), (float)(1.0 / radius), _grain.X, _grain.Y);
            Job[3] = new Vector4(east.X, east.Y, north.X, north.Y);
            Job[4] = new Vector4(_grainEast, _grainNorth.X, _grainNorth.Y);
            Job[2] = new Vector4(frame.Depth, _own * frame.Depth, Materials.Snow.SlopeNone, 1f / Math.Max(Materials.Snow.SlopeFull - Materials.Snow.SlopeNone, 0.01f));
            Tell();
            Job[6].Z = MathHelper.Clamp((_own - OwnThin) / (OwnWhole - OwnThin), 0f, 1f);
            context.UpdateSubresource(ref numbers, _numbers);
            ComputeShaderStage card = context.ComputeShader;
            SnowDeep.Unbind(card);
            card.Set(_shader);
            card.SetConstantBuffer(0, _numbers);
            card.SetConstantBuffer(1, _job);
            card.SetSampler(0, _round);
            card.SetSampler(1, _clamped);
            card.SetShaderResource(0, SnowDeepGround.View);
            card.SetShaderResource(1, SnowDeepGround.MarkView);
            card.SetShaderResource(7, _tableView);
            card.SetShaderResource(8, _workedView);
            card.SetShaderResource(9, _stoodView);
            FallShadow.Bind(card);
            card.SetUnorderedAccessView(0, _into);
            card.SetUnorderedAccessView(1, _standsInto);
            card.SetUnorderedAccessView(2, _faceInto);
            card.SetShaderResource(10, _bareWasView);
            card.SetUnorderedAccessView(3, _bareInto);
            for (int first = 0; first < Jobs.Count; first += JobPieces)
            {
                int count = Math.Min(Jobs.Count - first, JobPieces);
                Jobs.CopyTo(first, Job, JobRows, count);
                context.UpdateSubresource(Job, _job);
                context.Dispatch(Piece / 8, Piece / 8, count);
            }

            SnowDeep.Unbind(card);
            FallShadow.Unbind(card);
            _made += Due.Count;
            if (_whole)
                _was = Vector4.Zero;
        }

        // The pattern of the unevenness lies on in a frame laid after another as it lay in that; after a jump it begins by where on the planet it is. Gives whether it went on.
        private static bool Turn(SnowFrame had, SnowFrame frame)
        {
            Vector3 at = had == null || had.Planet != frame.Planet ? new Vector3(1e6f) : had.In(frame.Origin);
            bool on = Math.Abs(at.X) + Math.Abs(at.Y) < 3000f;
            Vector2 grain = _grain + _grainEast * at.X + _grainNorth * at.Y;
            if (on && Math.Abs(grain.X) + Math.Abs(grain.Y) < 30000f)      // (further off a number no longer tells a centimetre)
            {
                Vector3 east = had.WayIn(frame.East);
                _grain = grain;
                _grainEast = Vector2.Normalize(_grainEast * east.X + _grainNorth * east.Y);
                _grainNorth = new Vector2(-_grainEast.Y, _grainEast.X);
                return true;
            }

            Vector3D from = frame.Origin - frame.Middle;
            _grain = new Vector2(Along(Math.Atan2(from.Z, from.X) * -Math.Sqrt(from.X * from.X + from.Z * from.Z)), Along(Math.Asin(MathHelper.Clamp((float)(from.Y / from.Length()), -1f, 1f)) * from.Length()));
            _grainEast = Vector2.UnitX;
            _grainNorth = Vector2.UnitY;
            return on;
        }

        private static float Along(double metres) => (float)(metres - Math.Floor(metres / 8192.0) * 8192.0);

        private static readonly Vector4[] SendCells = new Vector4[GroundRecord.DeepTable.Across * GroundRecord.DeepTable.Across * GroundRecord.DeepTable.Up];

        private static unsafe void Send(DeviceContext context, GroundRecord.DeepTable table)
        {
            const int Across = GroundRecord.DeepTable.Across, Up = GroundRecord.DeepTable.Up;
            Vector4[] cells = SendCells;
            for (int k = 0, to = 0; k < Up; k++)
                for (int at = 0; at < Across * Across; at++, to++)
                    cells[to] = table.Lies[at * Up + k];
            fixed (Vector4* first = cells)
                context.UpdateSubresource(new DataBox((IntPtr)first, Across * 16, Across * Across * 16), _tablePicture, 0);
            context.UpdateSubresource(table.Works, _workedPicture, 0, Across * 16);
        }

        // What is to be made in this frame, the nearest first, into Due and into the job's rows; what of it others have to know is told. Gives the table to make it by: while a time through is under way, that it was begun with.
        private static GroundRecord.DeepTable Find(GroundRecord.DeepTable table, SnowFrame frame, in SnowNumbers numbers)
        {
            if (_whole)
            {
                if (_sent == null || _sent.Changed != table.Changed || _dial != frame.Depth || _ownDial != _own)
                    if (_waiting == 0)      // (one time through after another: what is under way is not begun again in the middle)
                    {
                        MarkAll(Other);
                        _dial = frame.Depth;
                        _ownDial = _own;
                    }
                    else if (_sent != null)
                        table = _sent;
                SnowDeep.SeeTouched(Touches);
                float round = _own > OwnThin ? OwnRound + 1f : 1f;
                foreach (SnowDeep.Touch one in Touches)
                    if (one.Last == 7 && one.Laid == frame.Laid)
                        Mark(one.Low - round, one.High + round, Other);
            }
            else
            {
                _dial = frame.Depth;
                _ownDial = _own;
                if (_sent != null && _sent.Frame.Laid == frame.Laid)
                    table = _sent;
            }

            bool ground = numbers.Ground4 != _groundLast;
            _groundLast = numbers.Ground4;
            Due.Clear();
            int waiting = 0, most = AtOnce;
            for (int k = 0; k < Slices; k++)
            {
                float t = SnowDeepStubs.LiesCell(k), wide = t * Piece;
                int x0 = (int)Math.Round(frame.Eye.X / wide) - Pieces / 2, y0 = (int)Math.Round(frame.Eye.Y / wide) - Pieces / 2;
                for (int j = 0; j < Pieces; j++)
                    for (int i = 0; i < Pieces; i++)
                    {
                        int x = x0 + i, y = y0 + j, at = k * Pieces * Pieces + (x & (Pieces - 1)) + (y & (Pieces - 1)) * Pieces;
                        bool comes = Held[at] != Key(x, y);
                        if (!comes && ground && !Grounded[at] && OnGround(numbers, x * wide, y * wide, wide))
                            State[at] = Math.Max(State[at], Other);
                        if (!comes && State[at] == Good)
                            continue;
                        waiting++;
                        bool cover = !comes && State[at] >= Cover;
                        if (cover)
                            most = CoverAtOnce;
                        // (What comes into reach before what is there already, finer before coarser.)
                        float dx = (x + 0.5f) * wide - frame.Eye.X, dy = (y + 0.5f) * wide - frame.Eye.Y;
                        Due.Add(new KeyValuePair<float, int>(Math.Max(Math.Abs(dx), Math.Abs(dy)) + (cover ? -1e5f : comes ? 0f : 1e5f), i + j * Pieces + k * Pieces * Pieces));
                    }
            }

            if (Due.Count > most && !_goesOn)
            {
                Due.Sort((a, b) => a.Key.CompareTo(b.Key));
                Due.RemoveRange(most, Due.Count - most);
            }
            else if (_whole && Due.Count == 0 && frame.Number % RestEvery == 0)
                for (int n = 0; n < EachRest; n++, _rest = (_rest + 1) % Held.Length)
                    Due.Add(new KeyValuePair<float, int>(0f, _rest));

            _waiting = Math.Max(waiting - Due.Count, 0);
            Jobs.Clear();
            double filled = SnowDeepPrints.FilledNow;
            for (int n = 0; n < Due.Count; n++)
            {
                int k = Due[n].Value / (Pieces * Pieces), i = Due[n].Value % Pieces, j = Due[n].Value / Pieces % Pieces;
                float t = SnowDeepStubs.LiesCell(k), wide = t * Piece;
                int x = (int)Math.Round(frame.Eye.X / wide) - Pieces / 2 + i, y = (int)Math.Round(frame.Eye.Y / wide) - Pieces / 2 + j, at = k * Pieces * Pieces + (x & (Pieces - 1)) + (y & (Pieces - 1)) * Pieces;
                bool comes = Held[at] != Key(x, y), tell = _whole && !comes && State[at] >= Other;
                int how = comes ? 1 : (State[at] == Known ? 8 : 0) + (Carved[at] ? 4 : 0);
                // (What comes into reach may be known from the frame before, or roughly from the coarser slice.)
                if (comes && _was.W <= 0f)
                {
                    int over = (k + 1) * Pieces * Pieces + ((x >> 2) & (Pieces - 1)) + ((y >> 2) & (Pieces - 1)) * Pieces;
                    if (k + 1 < Slices && Held[over] == Key(x >> 2, y >> 2) && MadeIn[over] != frame.Number)
                        how |= 2;
                }
                else if (comes)
                    how |= 2;

                float since = comes ? 0f : (float)(filled - FilledAt[at]);
                FilledAt[at] = filled;
                Carved[at] = false;
                MadeIn[at] = frame.Number;
                Held[at] = Key(x, y);
                State[at] = Good;
                Grounded[at] = OnGround(numbers, x * wide, y * wide, wide);
                Jobs.Add(new Vector4(x * Piece, y * Piece, k + 8 * how, since));
                // (Not of a piece that is read from the finer slice, all of it.)
                if (tell && (k == 0 || Math.Max(Math.Abs((x + 0.5f) * wide - frame.Eye.X), Math.Abs((y + 0.5f) * wide - frame.Eye.Y)) + 0.5f * wide > 0.9f * 0.46f * Cells * SnowDeepStubs.LiesCell(k - 1)))
                    SnowDeep.Touched(new Vector2(x * wide - t, y * wide - t), new Vector2((x + 1) * wide + t, (y + 1) * wide + t), 0, 7, true);
            }

            if (!_whole && _waiting == 0)
            {
                _whole = true;
                _goesOn = false;
                SnowDeep.Touched(new Vector2(-1e5f), new Vector2(1e5f), 0, 7, true);
            }

            return table;
        }

        // Whether all of a piece lies in one of the ground's squares.
        private static bool OnGround(in SnowNumbers numbers, float x, float y, float wide)
        {
            return In(numbers.Ground4, x, y, wide) || In(numbers.Ground3, x, y, wide) || In(numbers.Ground2, x, y, wide);
        }

        private static bool In(in Vector4 square, float x, float y, float wide)
        {
            const float Rim = OwnRound + 1f;
            return square.W > 0.5f && x - Rim > square.X * square.Z && y - Rim > square.Y * square.Z && x + wide + Rim < (square.X + SnowDeepStubs.GroundCells) * square.Z && y + wide + Rim < (square.Y + SnowDeepStubs.GroundCells) * square.Z;
        }

        private static void MarkAll(byte what)
        {
            for (int n = 0; n < State.Length; n++)
                State[n] = Math.Max(State[n], what);
        }

        private static void Mark(Vector2 low, Vector2 high, byte what, bool carved = false)
        {
            for (int k = 0; k < Slices; k++)
            {
                float wide = SnowDeepStubs.LiesCell(k) * Piece;
                if (high.X - low.X > Pieces * wide || high.Y - low.Y > Pieces * wide)
                {
                    for (int n = k * Pieces * Pieces; n < (k + 1) * Pieces * Pieces; n++)
                    {
                        State[n] = Math.Max(State[n], what);
                        Carved[n] |= carved;
                    }

                    continue;
                }

                for (int y = (int)Math.Floor(low.Y / wide); y <= (int)Math.Floor(high.Y / wide); y++)
                    for (int x = (int)Math.Floor(low.X / wide); x <= (int)Math.Floor(high.X / wide); x++)
                    {
                        int at = k * Pieces * Pieces + (x & (Pieces - 1)) + (y & (Pieces - 1)) * Pieces;
                        if (Held[at] != Key(x, y))
                            continue;
                        State[at] = Math.Max(State[at], what);
                        Carved[at] |= carved;
                    }
            }
        }

        // ---- the test in the game, letting go ------------------------------------------------------------------------

        /// <summary>For the test in the game (PerfRows.cs; game thread): lines of its own.</summary>
        internal static void Test(StringBuilder into)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            into.AppendLine("the most within 400 m: " + (100f * _most).ToString("0.0", c) + " cm, with the dial " + (100f * Most).ToString("0.0", c) + " cm; the eye " + EyeHigh.ToString("0.0", c) + " m over the ground");
            SnowFrame frame = SnowDeep.Now;
            GroundRecord.DeepTable table = Volatile.Read(ref _table);
            if (frame != null && table != null)
            {
                for (int n = 0; n < 5; n++)
                {
                    var off = new Vector2(n == 1 ? 100f : n == 2 ? -100f : 0f, n == 3 ? 100f : n == 4 ? -100f : 0f);
                    Vector4 at = At(frame, new Vector2(frame.Eye.X, frame.Eye.Y) + off, WeatherState.GroundHigh + (Planets.Now.Sky?.MinRadius ?? table.LowRadius) - table.LowRadius);
                    into.AppendLine((n == 0 ? "here" : n == 1 ? "100 m east" : n == 2 ? "100 m west" : n == 3 ? "100 m north" : "100 m south") + ", on ground as high as here: " + (100f * at.X).ToString("0.0", c) + " cm, cover " + at.Y.ToString("0.00", c)
                        + ", fresh " + at.Z.ToString("0.00", c) + ", to be seen " + (100f * at.W).ToString("0.0", c) + " cm");
                    if (n > 0)
                        continue;
                    Vector3 here = table.Frame.In(frame.Camera) / GroundRecord.DeepTable.Step;
                    int across = GroundRecord.DeepTable.Across, cx = MathHelper.Clamp((int)Math.Round(here.X) - table.FirstX, 0, across - 1), cy = MathHelper.Clamp((int)Math.Round(here.Y) - table.FirstY, 0, across - 1);
                    Vector4 worked = table.Works[cx + cy * across];
                    into.AppendLine("its surface: worked by the wind " + new Vector2(worked.X, worked.Y).Length().ToString("0.00", c) + " (0 to 1), that wind towards " + ((MathHelper.ToDegrees((float)Math.Atan2(worked.X, worked.Y)) + 360f) % 360f).ToString("0", c)
                        + " degrees of the frame (0 north, 90 east), thawed " + worked.Z.ToString("0.00", c) + "; the wind of the last minutes shapes what lies behind things by " + SnowDeepPrints.Blows.ToString("0.00", c));
                }

                into.AppendLine("the table: " + table.Changed + " times something new, laid at " + table.FirstX + " " + table.FirstY + " " + table.FirstZ + ", " + table.StepUp.ToString("0.0", c) + " m a step up; its frame " + table.Frame.Laid + " (now " + frame.Laid + ")");
            }

            into.AppendLine("pieces of the map made so far: " + _made + ", waiting " + _waiting + (_whole ? "" : ", the map is not whole yet") + "; grids that stand here: " + Grids.Count + ", holes that fill: " + Holes.Count);
            into.AppendLine("on the ground record's thread: the table " + TableTook.ToString("0.00", c) + " ms, every two seconds or as one moves; all of this in a pass " + PassTook.ToString("0.00", c) + " ms, moving the depths on "
                + GroundRecord.DeepTook.ToString("0.00", c) + " ms every eighth pass (a pass of the record is " + GroundRecord.Milliseconds.ToString("0.0", c) + " ms, twice a second)");
        }

        /// <summary>All of it on the card is let go of. May be called when there is nothing.</summary>
        internal static void Release()
        {
            if (_picture == null)
                return;
            foreach (IDisposable one in new IDisposable[] { FaceView, _faceInto, _face, _workedView, _workedPicture, View, _into, _picture, _tableView, _tablePicture, _numbers, _job, _round, _clamped, _shader })
                one?.Dispose();
            FaceView = null;
            _faceInto = null;
            _face = _workedPicture = null;
            _workedView = null;
            View = null;
            _into = null;
            _picture = null;
            _tableView = null;
            _tablePicture = null;
            _numbers = _job = null;
            _round = _clamped = null;
            _shader = null;
            _sent = null;
            _whole = false;
            _goesOn = false;
            _frame = null;
            _waiting = 0;
            Volatile.Write(ref _table, null);
            ReleaseStands();
        }
    }
}
