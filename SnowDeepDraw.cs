using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using SharpDX;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using MathHelper = VRageMath.MathHelper;
using Resource = SharpDX.Direct3D11.Resource;
using Vector2 = VRageMath.Vector2;
using Vector2I = VRageMath.Vector2I;
using Vector3 = VRageMath.Vector3;
using Vector4 = VRageMath.Vector4;

namespace WeatherSurfaces
{
    /// <summary>
    /// 3D snow, drawing: the finished heights, the sheet into the game's pictures of surfaces, its own shadow and the light through it (Shaders\Snow3dSheet.hlsl). Owner: the drawing part.
    ///
    /// The heights are eight squares round the camera, each twice as coarse as the one before. Of each a rectangle is filled in (Square), which grows towards where the camera is, so much a frame and
    /// no more (Budget). The sheet uses no finer square than is filled in, and a finer one that comes in is gone over to within a quarter of a second: so in quick flight, or just after all is laid anew,
    /// it is coarser and never wrong.
    ///
    /// When the frame of measure is laid anew (Keep) the heights of the old one go on being drawn, by the old measure and with a copy of the old ground, until all of the new are made: then the one
    /// takes the place of the other between two frames. Only a jump, or a part that takes too long, makes it go down and come up again.
    ///
    /// The light is worked out for one pixel in four and spread to the others by how far off they lie.
    /// </summary>
    internal static partial class SnowDeepDraw
    {
        private const int Cells = 1024, Slices = 8, Quads = 32, MostPatches = 2048;
        private const float Finest = 0.005f;
        private const float First = 2.4f;               // metres the first size of patch reaches; twice as far each next one
        private const float EndFrom = 70f, EndTo = 110f, EndMost = 170f;
        private const float Known = 180f;               // metres each way that the ground part is sure to have (its last square, less what it may lag behind)
        private const float CloseBy = 28f;              // and that the drifts and the fine map of the depth reach: what was made from further off is made again when it comes so near
        private const float PrintsBy = 57f;             // the same for the prints (their bins): only the squares of wheels and gear are wider than that
        private const int Budget = 3 << 20;             // heights a frame: about an eighth of a millisecond of the card

        // ---- what is kept on the card ------------------------------------------------------------------------------

        private static Device _device;
        private static Texture2D _tops, _shade;
        private static ShaderResourceView _topsView, _shadeView, _crust, _patchesView, _reachView;
        private static UnorderedAccessView _topsInto;
        private static RenderTargetView _shadeInto;
        private static IntPtr _reachOf;
        private static Buffer _part, _patchBuffer, _indices;
        private static ComputeShader _heights;
        private static VertexShader _sheetVertex, _full;
        private static PixelShader _sheetPixel, _shadePixel, _layPixel, _throughPixel;
        private static SamplerState _round, _clamped;
        private static RasterizerState _raster;
        private static DepthStencilState _nearer, _noDepth;
        private static BlendState _multiply, _add;
        private static DeviceContext _own, _lights;     // (two lists: the sheet's on the drawing thread, the light's on whichever the game sets its lighting down on)
        private static Task<DataStream[]> _crustRead;
        private static int _crustWide;

        /// <summary>For the checks outside the game: pictures in place of the game's and of the moon's part.</summary>
        internal static ShaderResourceView TestDepth, TestCrust;
        internal static bool TestReady;                 // (the ground and the depth are taken to be there)
        internal static int LastMade => (int)_madeLast;
        private static int _testStop;
        internal static double TestOnly(int stop, Func<double> of) { _testStop = stop; try { return of(); } finally { _testStop = 0; } }
        internal static Vector4 TestLight, TestSun;     // (what the light gives a white face and w = 1; the way to it and w = how sharp)

        // ---- which heights are filled in ---------------------------------------------------------------------------

        // Of one square: cells from Low to High (without it) are right. `Close`: and those of them from here to there have been made with the maps that reach only so far.
        private struct Square
        {
            public Vector2I Low, High, CloseLow, CloseHigh, WideLow, WideHigh;
            public bool Empty => High.X <= Low.X || High.Y <= Low.Y;
        }

        private static readonly Square[] Squares = new Square[Slices];
        private static readonly List<SnowDeep.Touch> Touched = new List<SnowDeep.Touch>(), Pending = new List<SnowDeep.Touch>();
        private static int _laid = -1, _left;
        private static long _made, _madeLast;
        private static float _least = Slices - 1;       // the finest square that is used

        internal static bool Ready { get; private set; }

        /// <summary>For the status line, a few words.</summary>
        internal static string Status = "not made yet";

        private static float Cell(int slice) => Finest * (1 << slice);

        /// <summary>This part's own rows of the numbers.</summary>
        internal static void Fill(ref SnowNumbers numbers, SnowFrame frame)
        {
            // Whose light it is: the sun's while it stands over the plain, else that of the brightest thing in the night. Between the two neither throws a shadow in the snow.
            Vector3 up = frame.Up, sun = frame.Sun;
            float over = Vector3.Dot(sun, up), counts = MathHelper.Clamp(over / 0.02f, 0f, 1f), sharp = 95f;
            float bright = Math.Max(WeatherState.SnowBright / 2.2f, 1f);
            Vector3 light = WeatherState.SunGives * Sky.SunTint;
            _byMoon = false;
            if (counts <= 0f)
            {
                _byMoon = true;
                sun = MoonLight.Direction;
                over = Vector3.Dot(sun, up);
                counts = MathHelper.Clamp(over / 0.02f, 0f, 1f) * MoonLight.Share * MathHelper.Clamp(WeatherState.MoonShadowStrength, 0f, 1f);
                light = WeatherState.SunGives * MoonLight.Colour;
                sharp = MathHelper.Clamp(1f / Math.Max(MoonLight.HalfWidth, 0.005f), 8f, 95f);
            }

            if (TestSun.W > 0f)
            {
                _byMoon = false;
                sun = new Vector3(TestSun.X, TestSun.Y, TestSun.Z);
                sharp = TestSun.W;
                counts = 1f;
                light = new Vector3(TestLight.X, TestLight.Y, TestLight.Z);
            }

            _counts = counts;
            numbers.Fade.W = counts;
            numbers.Sun = new Vector4(frame.WayIn(sun), sharp);
            numbers.SunLight = new Vector4(light * (bright * 0.9f), frame.Light);
            // (As WS_Layer and WS_SnowFace have it on the ground, on the mean: the one snow must not be told from the other where it ends.)
            Vector3 look = Materials.Snow.Colour * (Math.Min(WeatherState.SnowBright, 2.2f) * 0.99f * 0.945f);
            numbers.Look = new Vector4(Math.Min(look.X, 1f), Math.Min(look.Y, 1f), Math.Min(look.Z, 1f), 0.26f);
            float far = Math.Min(EndTo * frame.Far, EndMost);
            numbers.Ends = new Vector4(far * (EndFrom / EndTo), far, Quads, First);
            numbers.SpareDraw = new Vector4(_least, frame.Shift.X, frame.Shift.Y, 0f);
        }

        private static bool _byMoon;
        private static float _counts;

        internal static void Shaders(List<string[]> into)
        {
            string text = ShaderText.Get("Snow3dSheet.hlsl");
            foreach (string[] one in new[] { new[] { "CSSnowTop", "cs_5_0" }, new[] { "VSSheet", "vs_5_0" }, new[] { "PSSheet", "ps_5_0" }, new[] { "PSNear", "ps_5_0" }, new[] { "VSFull", "vs_5_0" }, new[] { "PSShade", "ps_5_0" }, new[] { "PSLay", "ps_5_0" }, new[] { "PSThrough", "ps_5_0" } })
                into.Add(new[] { text, one[0], one[1] });
        }

        // ---- from one frame of measure to the next ------------------------------------------------------------------

        // What the pictures are drawn from: the heights, and the ground and the numbers that go with them.
        private sealed class Laying
        {
            public SnowFrame Frame;
            public ShaderResourceView Tops, Ground, Marks;
            public Buffer Numbers;
        }

        private static volatile Laying _drawn;
        private static readonly Laying Fresh = new Laying();
        private static Laying _was;                     // that of the frame of measure before, while the new one is not ready
        private static Texture2D _wasTops;
        private static readonly Square[] WasSquares = new Square[Slices];
        private static SnowNumbers _wasNumbers;
        private static int _changed;

        /// <summary>What was laid before is still drawn, since the new is not ready: the sheet need not go down.</summary>
        internal static bool Holds => _was != null;

        /// <summary>The frame of measure is laid anew (drawing thread, before any part has seen the new one): `had` is the frame before. Whether what is drawn now can go on being drawn meanwhile.</summary>
        internal static bool Keep(Device device, DeviceContext context, SnowFrame had)
        {
            if (Holds)
                return true;        // (the last one was not even ready: the older goes on)
            if (!Ready || !ReferenceEquals(device, _device) || SnowDeepGround.View == null || SnowDeepGround.MarkView == null)
                return false;
            _wasNumbers = SnowDeep.Told(had);
            _was = new Laying
            {
                Frame = had, Tops = _topsView, Ground = Copied(device, context, SnowDeepGround.View), Marks = Copied(device, context, SnowDeepGround.MarkView),
                Numbers = GpuMemory.Made(new Buffer(device, new BufferDescription(Marshal.SizeOf(typeof(SnowNumbers)), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "SnowDeep.numbers of before"),
            };
            _wasTops = _tops;
            Array.Copy(Squares, WasSquares, Slices);
            Utilities.Dispose(ref _topsInto);
            _tops = null;
            _topsView = null;
            Tops(device);
            return true;
        }

        private static ShaderResourceView Copied(Device device, DeviceContext context, ShaderResourceView of)
        {
            using (var from = of.ResourceAs<Texture2D>())
            {
                Texture2DDescription form = from.Description;
                form.BindFlags = BindFlags.ShaderResource;
                form.Usage = ResourceUsage.Default;
                form.CpuAccessFlags = CpuAccessFlags.None;
                form.OptionFlags = ResourceOptionFlags.None;
                using (var to = GpuMemory.Made(new Texture2D(device, form), "SnowDeep.ground of before"))
                {
                    context.CopyResource(from, to);
                    return new ShaderResourceView(device, to);
                }
            }
        }

        private static void Forget()
        {
            Laying was = _was;
            _was = null;
            if (was == null)
                return;
            if (ReferenceEquals(_drawn, was))
                _drawn = null;
            Utilities.Dispose(ref was.Tops);
            Utilities.Dispose(ref was.Ground);
            Utilities.Dispose(ref was.Marks);
            Utilities.Dispose(ref was.Numbers);
            Utilities.Dispose(ref _wasTops);
        }

        /// <summary>After a jump: nothing of before is worth drawing.</summary>
        internal static void Drop()
        {
            Forget();
            _drawn = null;
            _count = 0;
        }

        // The old heights seen from where the camera is now. They are not added to: what the camera comes out of is drawn coarser, and when even the coarse ones end too near it is over.
        private static bool Carried(DeviceContext context, SnowFrame now)
        {
            SnowFrame at = _was.Frame;
            var frame = new SnowFrame
            {
                Number = now.Number, Laid = at.Laid, Planet = at.Planet, Middle = at.Middle, Origin = at.Origin, East = at.East, North = at.North, Up = at.Up, Camera = now.Camera, Eye = at.In(now.Camera), Seconds = now.Seconds, Runs = now.Runs,
                View = now.View, Projection = now.Projection, Sun = now.Sun, Wide = now.Wide, Tall = now.Tall, Fade = now.Fade, Depth = now.Depth, Prints = now.Prints, Drifts = now.Drifts, Light = now.Light, Far = now.Far,
            };
            float end = Math.Min(EndTo * frame.Far, EndMost), had = _wasNumbers.SpareDraw.X;
            int finest = Slices;
            for (int k = Slices - 1; k >= 0; k--)
            {
                Square s = WasSquares[k];
                float t = Cell(k), needs = Math.Min(First * (1 << k), end);
                if (s.Empty || (frame.Eye.X - s.Low.X * t) < needs || (frame.Eye.Y - s.Low.Y * t) < needs || (s.High.X * t - frame.Eye.X) < needs || (s.High.Y * t - frame.Eye.Y) < needs)
                    break;
                finest = k;
            }

            if (finest > 5)
                return false;
            SnowNumbers told = SnowDeep.Told(frame);
            told.Ground0 = _wasNumbers.Ground0; told.Ground1 = _wasNumbers.Ground1; told.Ground2 = _wasNumbers.Ground2; told.Ground3 = _wasNumbers.Ground3; told.Ground4 = _wasNumbers.Ground4;
            told.Have = new Vector4(1f, 0f, 0f, 0f);
            told.SpareDraw = _wasNumbers.SpareDraw;
            told.SpareDraw.X = Math.Max(had, finest);
            context.UpdateSubresource(ref told, _was.Numbers);
            _was.Frame = frame;
            return true;
        }

        // ---- before the game draws ---------------------------------------------------------------------------------

        /// <summary>Once a frame, drawing thread, immediate context, before the game draws: the heights are brought up to date with the camera and with what has changed, no more of them than fits its share of the frame; and which pieces of the sheet are in sight.</summary>
        internal static void Step(Device device, DeviceContext context, SnowFrame frame)
        {
            _madeLast = 0;
            if (!ReferenceEquals(device, _device) || _tops == null)
                Make(device);
            Crust(device);
            bool prints = TestReady || SnowDeep.PrintsReady;       // (before what has been told is taken: what comes after that is told again)
            SnowDeep.TakeTouched(Touched);
            if (frame.Laid != _laid)
            {
                _laid = frame.Laid;
                Void();
            }

            Laying draws = null;
            if (_was != null && !Carried(context, frame))
                Forget();
            // (Without the ground and the depth there is nothing to make heights from; and what is made is void when they begin.)
            if (!TestReady && (!SnowDeepGround.Ready || !SnowDeepLies.Ready))
            {
                Void();
                Status = "waiting for the ground and the depth";
            }
            else
            {
                Heights(context, frame);
                // (Nor before the prints and the drifts lie in it too, or they would be gone for a moment.)
                if (Ready && (_was == null || Pending.Count == 0 && prints))
                {
                    if (_was != null)
                        _changed++;
                    Forget();
                    draws = Fresh;
                    draws.Frame = frame;
                    draws.Tops = _topsView;
                    draws.Ground = SnowDeepGround.View;
                    draws.Marks = SnowDeepGround.MarkView;
                    draws.Numbers = SnowDeep.Numbers;
                }
            }

            _drawn = draws ?? _was;
            _count = 0;
            if (_drawn == null)
                return;
            Patches(context, _drawn.Frame);
            Status = _made / 1048576 + " M heights made, finest square used " + _least.ToString("0.0", CultureInfo.InvariantCulture) + (Pending.Count > 0 ? ", " + Pending.Count + " places waiting" : "") + ", " + _count + " patches" + (_byMoon ? ", by moonlight" : "");
        }

        private static void Void()
        {
            for (int k = 0; k < Slices; k++)
                Squares[k] = default(Square);
            Pending.Clear();
            _least = Slices - 1;
            Ready = false;
        }

        private static Vector2I Floor(Vector2 v) => new Vector2I((int)Math.Floor(v.X), (int)Math.Floor(v.Y));
        private static Vector2I Most(Vector2I a, Vector2I b) => new Vector2I(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        private static Vector2I Least(Vector2I a, Vector2I b) => new Vector2I(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y));

        // Which size a place so far off is drawn in (LevelAt in the shader).
        private static float Level(float far)
        {
            float l = (float)Math.Log(Math.Max(far / First, 1f), 2.0);
            return Math.Min(far <= First ? 0f : (float)Math.Floor(l) + 1f, Slices - 1);
        }

        private static void Heights(DeviceContext context, SnowFrame frame)
        {
            _left = Budget;
            ComputeShaderStage card = context.ComputeShader;
            SnowDeep.Bind(card, _round, _clamped);
            card.SetConstantBuffer(1, _part);
            card.SetUnorderedAccessView(0, _topsInto);
            card.Set(_heights);

            var eye = new Vector2(frame.Eye.X, frame.Eye.Y);
            float over = Math.Max(SnowDeepGround.EyeOver, 0.3f);
            int wanted = (int)Level(over);
            // What somebody has changed first, the finest first; what is left over waits for the next frame.
            Pending.AddRange(Touched);
            for (int n = 0; n < Pending.Count && _left > 0; n++)
            {
                SnowDeep.Touch one = Pending[n];
                Vector2 wide = new Vector2(one.Last > 3 ? 1.3f : 0f);      // (near ground that is not known the snow runs out: SNOW_SURE_OVER)
                for (int k = Math.Max(one.First, 0); k <= Math.Min(one.Last, Slices - 1); k++)
                {
                    if (Squares[k].Empty)
                        continue;
                    Vector2I low = Most(Floor((one.Low - wide) / Cell(k)), Squares[k].Low), high = Least(Floor((one.High + wide) / Cell(k)) + 1, Squares[k].High);
                    if (high.X <= low.X || high.Y <= low.Y)
                        continue;
                    // (Rounded to whole eights of rows: the rest of a large one another time.)
                    int rows = Math.Min(high.Y - low.Y, Math.Max(_left / (high.X - low.X), 8) + 7 & ~7);
                    Part(context, k, low, new Vector2I(high.X, Math.Min(low.Y + rows, high.Y)));
                    if (low.Y + rows < high.Y)
                    {
                        Pending.Add(new SnowDeep.Touch { Low = new Vector2(low.X * Cell(k), (low.Y + rows) * Cell(k)) + wide, High = new Vector2(high.X, high.Y) * Cell(k) - wide - 0.5f * Cell(k), First = k, Last = k, Laid = one.Laid });
                        if (_left <= 0 && k < one.Last)
                            Pending.Add(new SnowDeep.Touch { Low = one.Low, High = one.High, First = k + 1, Last = one.Last, Laid = one.Laid });
                        if (_left <= 0)
                            break;
                    }
                }

                Pending[n] = default(SnowDeep.Touch);
            }

            Pending.RemoveAll(one => one.Laid == 0 || one.Laid != frame.Laid);
            // (So far behind that it would never end: all of it, once.)
            if (Pending.Count > 1024)
            {
                Void();
                return;
            }

            // Then what the camera has come nearer to, the coarsest square first. Those finer than are to be seen from so high up are let be.
            int filled = Slices;
            for (int k = Slices - 1; k >= 0; k--)
            {
                bool all = k >= wanted - 1 && Grow(context, k, eye);
                if (!all)
                {
                    if (k < wanted - 1)
                        Squares[k] = default(Square);
                    break;
                }

                filled = k;
            }

            for (int k = filled - 2; k >= 0; k--)
                if (k < wanted - 1)
                    Squares[k] = default(Square);
            card.SetUnorderedAccessView(0, null);
            // (Coarser at once if it must be, finer little by little.)
            float had = _least, to = Math.Min(filled, Slices - 1);
            _least = !Ready ? to : _least < to ? to : Math.Max(_least - 8f * Math.Max(frame.Seconds, 0.004f), to);
            // (Without the picture of its crust there is no sheet: then there must be no shadow of it either.)
            Ready = (_crust != null || TestCrust != null) && (filled <= Math.Max(wanted, 0) || Ready && filled <= 5);
            _made += _madeLast;
            if (_least != had)
            {
                SnowNumbers now = SnowDeep.Told(frame);
                context.UpdateSubresource(ref now, SnowDeep.Numbers);
            }
        }

        // A square brought on towards where the camera is, within what is left of the frame's share. True: it covers all that is asked of it.
        private static bool Grow(DeviceContext context, int k, Vector2 eye)
        {
            float t = Cell(k);
            int half = Math.Min(Cells / 2, (int)(Known / t));
            Vector2I at = Floor(eye / t), low = at - half, high = at + half;
            Square s = Squares[k];
            s.Low = Most(s.Low, low);
            s.High = Least(s.High, high);
            int Rows(int across) => Math.Max(_left / Math.Max(across, 1), 0) & ~7;
            if (s.Empty)
            {
                s.Low = new Vector2I(low.X, at.Y);
                s.High = new Vector2I(high.X, at.Y);
                s.CloseLow = s.CloseHigh = s.WideLow = s.WideHigh = at;
            }
            else
            {
                // First to the sides, as high as it is, then up and down at its full width.
                int tall = s.High.Y - s.Low.Y, n = Math.Min(s.Low.X - low.X, Rows(tall));
                if (n > 0)
                {
                    Part(context, k, new Vector2I(s.Low.X - n, s.Low.Y), new Vector2I(s.Low.X, s.High.Y));
                    s.Low.X -= n;
                }

                n = Math.Min(high.X - s.High.X, Rows(tall));
                if (n > 0)
                {
                    Part(context, k, new Vector2I(s.High.X, s.Low.Y), new Vector2I(s.High.X + n, s.High.Y));
                    s.High.X += n;
                }
            }

            if (s.Low.X == low.X && s.High.X == high.X)
            {
                int across = high.X - low.X, n = Math.Min(high.Y - s.High.Y, s.High.Y == s.Low.Y ? Rows(across) / 2 : Rows(across));
                if (n > 0)
                {
                    Part(context, k, new Vector2I(low.X, s.High.Y), new Vector2I(high.X, s.High.Y + n));
                    s.High.Y += n;
                }

                n = Math.Min(s.Low.Y - low.Y, Rows(across));
                if (n > 0)
                {
                    Part(context, k, new Vector2I(low.X, s.Low.Y - n), new Vector2I(high.X, s.Low.Y));
                    s.Low.Y -= n;
                }
            }

            // Of the coarser ones, what has come within reach of the maps that are only near by is made once more.
            if (k == 5)
                Nearer(PrintsBy, ref s.WideLow, ref s.WideHigh);
            Nearer(CloseBy, ref s.CloseLow, ref s.CloseHigh);
            void Nearer(float by, ref Vector2I wasLow, ref Vector2I wasHigh)
            {
                int close = (int)(by / t);
                if (close >= half || s.Empty)
                    return;
                Vector2I cl = Most(at - close, s.Low), ch = Least(at + close, s.High);
                Vector2I wl = Most(wasLow, cl), wh = Least(wasHigh, ch);
                if (wh.X <= wl.X || wh.Y <= wl.Y)
                    Again(new Vector2I(cl.X, cl.Y), ch);
                else
                {
                    Again(new Vector2I(cl.X, cl.Y), new Vector2I(wl.X, ch.Y));
                    Again(new Vector2I(wh.X, cl.Y), new Vector2I(ch.X, ch.Y));
                    Again(new Vector2I(wl.X, cl.Y), new Vector2I(wh.X, wl.Y));
                    Again(new Vector2I(wl.X, wh.Y), new Vector2I(wh.X, ch.Y));
                }

                wasLow = cl;
                wasHigh = ch;
                void Again(Vector2I a, Vector2I b)
                {
                    if (b.X > a.X && b.Y > a.Y)
                        Part(context, k, a, b);
                }
            }

            Squares[k] = s;
            // (What is asked of it: SNOW_REACH, a little less than it is wide.)
            int asked = Math.Min((int)(Cells * 0.465f), half - 8);
            return !s.Empty && s.Low.X <= at.X - asked && s.Low.Y <= at.Y - asked && s.High.X >= at.X + asked && s.High.Y >= at.Y + asked;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Piece { public int X, Y, Slice, P0, Wide, Tall, P1, P2; }

        private static void Part(DeviceContext context, int slice, Vector2I low, Vector2I high)
        {
            var part = new Piece { X = low.X, Y = low.Y, Slice = slice, Wide = high.X - low.X, Tall = high.Y - low.Y };
            if (part.Wide <= 0 || part.Tall <= 0)
                return;
            context.UpdateSubresource(ref part, _part);
            context.Dispatch((part.Wide + 7) / 8, (part.Tall + 7) / 8, 1);
            int many = part.Wide * part.Tall;
            _left -= many;
            _madeLast += many;
        }

        // ---- the pieces of the sheet in sight ----------------------------------------------------------------------

        private static readonly Vector4[] Given = new Vector4[MostPatches];
        private static volatile int _count;

        internal static int PatchCount => _count;

        private static void Patches(DeviceContext context, SnowFrame frame)
        {
            Vector3 eye = frame.Eye;
            float over = Math.Max(SnowDeepGround.EyeOver, 0.3f), end = Math.Min(EndTo * frame.Far, EndMost), ground = eye.Z - SnowDeepGround.EyeOver, deep = 4f + 3f * SnowDeepLies.Most;
            VRageMath.Matrix v = frame.View;
            Vector3 right = frame.WayIn(new Vector3(v.M11, v.M21, v.M31)), above = frame.WayIn(new Vector3(v.M12, v.M22, v.M32)), ahead = -frame.WayIn(new Vector3(v.M13, v.M23, v.M33));
            float tx = 1f / Math.Abs(frame.Projection.M11), ty = 1f / Math.Abs(frame.Projection.M22);
            Vector3 s0 = ahead * tx + right, s1 = ahead * tx - right, s2 = ahead * ty + above, s3 = ahead * ty - above;
            const float quad = Finest * Cells / (Quads * 16);
            int count = 0, plain = 0;
            Look(frame);

            bool Out(in Vector3 side, float x, float y, float size, float lowest, float highest)
                => ((side.X > 0f ? x + size : x) - eye.X) * side.X + ((side.Y > 0f ? y + size : y) - eye.Y) * side.Y + ((side.Z > 0f ? highest : lowest) - eye.Z) * side.Z < 0f;

            void Visit(int level, int x, int y)
            {
                float size = quad * Quads * (1 << level), px = x * size, py = y * size;
                float dx = Math.Max(Math.Max(px - eye.X, eye.X - px - size), 0f), dy = Math.Max(Math.Max(py - eye.Y, eye.Y - py - size), 0f), far = (float)Math.Sqrt(dx * dx + dy * dy + over * over);
                if (far > end || count + plain >= MostPatches)
                    return;
                // (How the ground lies is not known here: no steeper than snow holds on, on the whole; but from the edge of a cliff one looks down on what lies far under it.)
                float across = (float)Math.Sqrt(dx * dx + dy * dy) + 1.5f * size, lowest = ground - 3f * across - deep, highest = ground + 1.5f * across + deep;
                if (Out(s0, px, py, size, lowest, highest) || Out(s1, px, py, size, lowest, highest) || Out(s2, px, py, size, lowest, highest) || Out(s3, px, py, size, lowest, highest))
                    return;
                if (level > 0 && far <= First * (1 << (level - 1)))
                {
                    for (int k = 0; k < 4; k++)
                        Visit(level - 1, 2 * x + (k & 1), 2 * y + (k >> 1));
                    return;
                }

                var one = new Vector4(px, py, quad * (1 << level), level);
                if (level < 4 && Pressed(px, py, size))
                    Given[count++] = one;
                else
                    Plain[plain++] = one;
            }

            float top = quad * Quads * (1 << (Slices - 1));
            int about = (int)Math.Ceiling(end / top) + 1, cx = (int)Math.Floor(eye.X / top), cy = (int)Math.Floor(eye.Y / top);
            // (The nearest first: what lies behind a rise is then never coloured.)
            for (int ring = 0; ring <= about; ring++)
                for (int y = -ring; y <= ring; y++)
                    for (int x = -ring; x <= ring; x++)
                        if (Math.Max(Math.Abs(x), Math.Abs(y)) == ring)
                            Visit(Slices - 1, cx + x, cy + y);
            if (count > 0)
                context.UpdateSubresource(Given, _patchBuffer, 0, 0, 0, new ResourceRegion(0, 0, 0, count * 16, 1, 1));
            if (plain > 0)
                context.UpdateSubresource(Plain, _patchBuffer, 0, 0, 0, new ResourceRegion(MostPatches * 16, 0, 0, (MostPatches + plain) * 16, 1, 1));
            _near = count;
            _count = count + plain;
        }

        // ---- into the game's pictures ------------------------------------------------------------------------------

        /// <summary>The sheet into the game's three pictures of surfaces and its depth. Drawing thread, immediate context, whose state must be left as it was (a list of its own, played with the state restored: as Sky.Shadow does).</summary>
        internal static void Sheet(Device device, DeviceContext context, SnowFrame frame, RenderTargetView[] into, DepthStencilView depth)
        {
            int many = _count, near = _near;
            Laying from = _drawn;
            if (many == 0 || from == null || _own == null || into.Length < 3 || _crust == null && TestCrust == null)
                return;
            // (Only into the main picture: what is of another size is a view of something else.)
            using (var picture = depth.ResourceAs<Texture2D>())
                if (picture.Description.Width != frame.Wide || picture.Description.Height != frame.Tall)
                    return;
            DeviceContext c = _own;
            try
            {
                c.OutputMerger.SetRenderTargets(depth, into[0], into[1], into[2]);
                c.OutputMerger.SetDepthStencilState(_nearer, 0);
                c.OutputMerger.SetBlendState(null);
                c.Rasterizer.State = _raster;
                c.Rasterizer.SetViewport(0, 0, frame.Wide, frame.Tall);
                c.InputAssembler.InputLayout = null;
                c.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                c.InputAssembler.SetIndexBuffer(_indices, Format.R16_UInt, 0);
                Bind(c.VertexShader, from);
                c.VertexShader.Set(_sheetVertex);
                Bind(c.PixelShader, from);
                c.PixelShader.SetShaderResource(12, TestCrust ?? _crust);
                // (Where something has pressed or carved it, and all the rest: each its own half of the list.)
                if (near > 0)
                {
                    c.VertexShader.SetShaderResource(7, _nearView);
                    c.PixelShader.Set(_nearPixel);
                    c.DrawIndexedInstanced(Quads * Quads * 6, near, 0, 0, 0);
                }

                if (many > near)
                {
                    c.VertexShader.SetShaderResource(7, _patchesView);
                    c.PixelShader.Set(_sheetPixel);
                    c.DrawIndexedInstanced(Quads * Quads * 6, many - near, 0, 0, 0);
                }

                c.ClearState();
                using (CommandList commands = c.FinishCommandList(false))
                    context.ExecuteCommandList(commands, true);
            }
            catch
            {
                Drop(c);
                throw;
            }
        }

        private static long _shaded = -1;

        /// <summary>Its own shadow, multiplied into the game's picture of where the sun reaches; at night into the moon's. Any thread, into the game's list, whose state must be left as it was.</summary>
        internal static void Shade(Device device, DeviceContext context, SnowFrame frame, RenderTargetView mask)
        {
            _shaded = -1;
            ShaderResourceView depth = TestDepth ?? ShelterFeed.SceneDepth();
            Laying from = _drawn;
            if (_count == 0 || from == null || _counts <= 0f || depth == null || _lights == null)
                return;
            ShaderResourceView reach = null;
            if (_byMoon)
            {
                if (!MoonShadow.Shown(out mask, out reach))
                    return;
            }
            else
                reach = Reach(device, mask);
            int wide = (frame.Wide + 1) / 2, tall = (frame.Tall + 1) / 2;
            if (_shade == null || _shade.Description.Width != wide || _shade.Description.Height != tall)
            {
                Utilities.Dispose(ref _shadeView);
                Utilities.Dispose(ref _shadeInto);
                Utilities.Dispose(ref _shade);
                _shade = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                {
                    Width = wide, Height = tall, ArraySize = 1, MipLevels = 1, Format = Format.R8G8B8A8_UNorm, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                }), "SnowDeep.shade");
                _shadeInto = new RenderTargetView(device, _shade);
                _shadeView = new ShaderResourceView(device, _shade);
            }

            DeviceContext c = _lights;
            try
            {
                Screen(c, wide, tall, _shadePixel, depth, from);
                c.OutputMerger.SetRenderTargets(_shadeInto);
                c.PixelShader.SetShaderResource(10, reach);
                c.Draw(3, 0);
                c.PixelShader.SetShaderResource(10, null);
                if (_testStop == 1)
                {
                    Played(c, context, "");
                    return;
                }

                c.OutputMerger.SetRenderTargets(mask);
                c.OutputMerger.SetBlendState(_multiply);
                c.Rasterizer.SetViewport(0, 0, frame.Wide, frame.Tall);
                c.PixelShader.SetShaderResource(11, _shadeView);
                c.PixelShader.Set(_layPixel);
                c.Draw(3, 0);
                Played(c, context, "3D snow: its own shadow");
                _shaded = frame.Number;
            }
            catch
            {
                Drop(c);
                throw;
            }
        }

        /// <summary>The light through the snow, added to the picture of light. As Shade, after it.</summary>
        internal static void Through(Device device, DeviceContext context, SnowFrame frame, RenderTargetView lit)
        {
            ShaderResourceView depth = TestDepth ?? ShelterFeed.SceneDepth();
            Laying from = _drawn;
            if (_shaded != frame.Number || depth == null || from == null)
                return;
            DeviceContext c = _lights;
            try
            {
                Screen(c, frame.Wide, frame.Tall, _throughPixel, depth, from);
                c.OutputMerger.SetRenderTargets(lit);
                c.OutputMerger.SetBlendState(_add);
                c.PixelShader.SetShaderResource(11, _shadeView);
                c.Draw(3, 0);
                Played(c, context, "3D snow: light through it");
            }
            catch
            {
                Drop(c);
                throw;
            }
        }

        private static void Screen(DeviceContext c, int wide, int tall, PixelShader with, ShaderResourceView depth, Laying from)
        {
            c.InputAssembler.InputLayout = null;
            c.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            c.Rasterizer.State = _raster;
            c.Rasterizer.SetViewport(0, 0, wide, tall);
            c.OutputMerger.SetDepthStencilState(_noDepth, 0);
            c.VertexShader.Set(_full);
            c.PixelShader.Set(with);
            Bind(c.PixelShader, from);
            c.PixelShader.SetShaderResource(8, depth);
        }

        private static void Bind(CommonShaderStage stage, Laying from)
        {
            stage.SetConstantBuffer(0, from.Numbers);
            stage.SetSampler(0, _round);
            stage.SetSampler(1, _clamped);
            stage.SetShaderResource(0, from.Ground);
            stage.SetShaderResource(1, from.Marks);
            stage.SetShaderResource(6, from.Tops);
        }

        private static void Played(DeviceContext c, DeviceContext game, string name)
        {
            c.ClearState();
            using (CommandList commands = c.FinishCommandList(false))
            {
                GpuTime.Open(game);
                game.ExecuteCommandList(commands, true);
                GpuTime.Close(game, name);
            }
        }

        // (Whatever was recorded already is thrown away, or it would be played ahead of the next good frame.)
        private static void Drop(DeviceContext c)
        {
            try
            {
                c.ClearState();
                using (c.FinishCommandList(false)) { }
            }
            catch { }
        }

        // The game's picture of where the sun reaches, to be read: the light through the snow is what gets there past walls and cloud.
        private static ShaderResourceView Reach(Device device, RenderTargetView mask)
        {
            using (Resource of = mask.Resource)
            {
                if (_reachView == null || _reachOf != of.NativePointer)
                {
                    Utilities.Dispose(ref _reachView);
                    _reachView = new ShaderResourceView(device, of);
                    _reachOf = of.NativePointer;
                }
            }

            return _reachView;
        }

        // ---- making it ---------------------------------------------------------------------------------------------

        private static void Make(Device device)
        {
            Release();
            _device = device;
            string text = ShaderText.Get("Snow3dSheet.hlsl");
            using (ShaderBin.Built one = ShaderBin.Compile(text, "CSSnowTop", "cs_5_0")) _heights = new ComputeShader(device, one.Bytecode);
            using (ShaderBin.Built one = ShaderBin.Compile(text, "VSSheet", "vs_5_0")) _sheetVertex = new VertexShader(device, one.Bytecode);
            using (ShaderBin.Built one = ShaderBin.Compile(text, "VSFull", "vs_5_0")) _full = new VertexShader(device, one.Bytecode);
            PixelShader Pixel(string name) { using (ShaderBin.Built one = ShaderBin.Compile(text, name, "ps_5_0")) return new PixelShader(device, one.Bytecode); }
            _sheetPixel = Pixel("PSSheet");
            _nearPixel = Pixel("PSNear");
            _shadePixel = Pixel("PSShade");
            _layPixel = Pixel("PSLay");
            _throughPixel = Pixel("PSThrough");
            _own = new DeviceContext(device);
            _lights = new DeviceContext(device);
            _part = GpuMemory.Made(new Buffer(device, new BufferDescription(32, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "SnowDeep.part");
            _patchBuffer = GpuMemory.Made(new Buffer(device, new BufferDescription(2 * MostPatches * 16, ResourceUsage.Default, BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16)), "SnowDeep.patches");
            ShaderResourceView Half(int from) => new ShaderResourceView(device, _patchBuffer, new ShaderResourceViewDescription { Format = Format.Unknown, Dimension = ShaderResourceViewDimension.Buffer, Buffer = new ShaderResourceViewDescription.BufferResource { FirstElement = from, ElementCount = MostPatches } });
            _nearView = Half(0);
            _patchesView = Half(MostPatches);
            var index = new ushort[Quads * Quads * 6];
            int at = 0;
            for (int y = 0; y < Quads; y++)
                for (int x = 0; x < Quads; x++)
                {
                    int a = x + y * (Quads + 1);
                    foreach (int v in new[] { a, a + 1, a + Quads + 1, a + 1, a + Quads + 2, a + Quads + 1 })
                        index[at++] = (ushort)v;
                }

            _indices = GpuMemory.Made(Buffer.Create(device, BindFlags.IndexBuffer, index), "SnowDeep.indices");
            _round = Sampler(device, TextureAddressMode.Wrap);
            _clamped = Sampler(device, TextureAddressMode.Clamp);
            RasterizerStateDescription raster = RasterizerStateDescription.Default();
            raster.CullMode = CullMode.None;
            _raster = new RasterizerState(device, raster);
            DepthStencilStateDescription depth = DepthStencilStateDescription.Default();
            depth.DepthComparison = Comparison.Greater;
            _nearer = new DepthStencilState(device, depth);
            depth.IsDepthEnabled = false;
            depth.DepthWriteMask = DepthWriteMask.Zero;
            _noDepth = new DepthStencilState(device, depth);
            _multiply = Blend(device, BlendOption.Zero, BlendOption.SourceColor);
            _add = Blend(device, BlendOption.One, BlendOption.One);
            Tops(device);
        }

        private static void Tops(Device device)
        {
            _tops = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = Cells, Height = Cells, ArraySize = Slices, MipLevels = 1, Format = Format.R32_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                BindFlags = BindFlags.UnorderedAccess | BindFlags.ShaderResource,
            }), "SnowDeep.heights");
            _topsView = new ShaderResourceView(device, _tops);
            _topsInto = new UnorderedAccessView(device, _tops);
        }

        private static SamplerState Sampler(Device device, TextureAddressMode ends)
        {
            SamplerStateDescription one = SamplerStateDescription.Default();
            one.Filter = Filter.MinMagMipLinear;
            one.AddressU = one.AddressV = one.AddressW = ends;
            return new SamplerState(device, one);
        }

        private static BlendState Blend(Device device, BlendOption source, BlendOption there)
        {
            BlendStateDescription one = BlendStateDescription.Default();
            one.RenderTarget[0].IsBlendEnabled = true;
            one.RenderTarget[0].SourceBlend = source;
            one.RenderTarget[0].DestinationBlend = there;
            one.RenderTarget[0].SourceAlphaBlend = BlendOption.Zero;
            one.RenderTarget[0].DestinationAlphaBlend = BlendOption.One;
            one.RenderTarget[0].BlendOperation = one.RenderTarget[0].AlphaBlendOperation = BlendOperation.Add;
            return new BlendState(device, one);
        }

        // The game's own picture of a snow crust, which way it turns, from its file, only read: too fine for the heights. (Beside the game, and without its largest size: that is two millimetres to a texel.)
        private static void Crust(Device device)
        {
            if (_crust != null || TestCrust != null)
                return;
            if (_crustRead == null)
            {
                string path = Path.Combine(VRage.FileSystem.MyFileSystem.ContentPath, "Textures", "Voxels", "Snow_01_ForAxisXZ_ng.dds");
                _crustRead = Task.Run(() =>
                {
                    byte[] file = File.ReadAllBytes(path);
                    int high = BitConverter.ToInt32(file, 12), wide = BitConverter.ToInt32(file, 16), levels = Math.Max(BitConverter.ToInt32(file, 28), 1), at = 148;
                    if (BitConverter.ToInt32(file, 84) != 0x30315844 || BitConverter.ToInt32(file, 128) != 98 || levels < 4)
                        throw new InvalidDataException(path + " is not as expected");
                    var parts = new List<DataStream>();
                    for (int n = 0; n < levels; n++)
                    {
                        int bytes = Math.Max(((wide >> n) + 3) / 4, 1) * Math.Max(((high >> n) + 3) / 4, 1) * 16;
                        if (n > 0)
                        {
                            var part = new DataStream(bytes, true, true);
                            Marshal.Copy(file, at, part.DataPointer, bytes);
                            parts.Add(part);
                        }

                        at += bytes;
                    }

                    _crustWide = wide / 2;
                    return parts.ToArray();
                });
            }

            if (!_crustRead.IsCompleted)
                return;
            DataStream[] read = _crustRead.GetAwaiter().GetResult();
            var levelsOf = new DataRectangle[read.Length];
            for (int n = 0; n < read.Length; n++)
                levelsOf[n] = new DataRectangle(read[n].DataPointer, Math.Max(((_crustWide >> n) + 3) / 4, 1) * 16);
            using (var picture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = _crustWide, Height = _crustWide, ArraySize = 1, MipLevels = read.Length, Format = Format.BC7_UNorm, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource,
            }, levelsOf), "SnowDeep.crust"))
                _crust = new ShaderResourceView(device, picture);
            foreach (DataStream one in read)
                one.Dispose();
            _crustRead = null;
        }

        /// <summary>For the test in the game (PerfRows.cs; game thread): lines of its own.</summary>
        internal static void Test(StringBuilder into)
        {
            into.AppendLine(Status);
            into.AppendLine("heights made in the last frame: " + _madeLast + " of at most " + Budget + "; ready: " + Ready + (Holds ? "; still drawn from where it was laid before" : "") + "; frames of measure changed unseen: " + _changed);
            SnowFrame frame = SnowDeep.Now;
            for (int k = 0; frame != null && k < Slices; k++)
            {
                Square s = Squares[k];
                float t = Cell(k);
                into.AppendLine("  square " + k + ", " + (t * 100f).ToString("0.0", CultureInfo.InvariantCulture) + " cm: " + (s.Empty ? "not in use" : "metres filled in from the camera, west " + Off(frame.Eye.X - s.Low.X * t) + ", east " + Off(s.High.X * t - frame.Eye.X)
                    + ", south " + Off(frame.Eye.Y - s.Low.Y * t) + ", north " + Off(s.High.Y * t - frame.Eye.Y)));
            }

            into.AppendLine("light: " + (_byMoon ? "the moon's" : "the sun's") + ", counts " + _counts.ToString("0.00", CultureInfo.InvariantCulture) + ", shadow drawn in this frame: " + (_shaded >= 0 ? "yes" : "no") + ", crust picture: " + (_crust != null ? "there" : "not there"));
            into.AppendLine("the card's time: in the test, the lines that begin with \"3D snow\"");
        }

        private static string Off(float metres) => metres.ToString("0.0", CultureInfo.InvariantCulture);

        /// <summary>All of it on the card is let go of. May be called when there is nothing.</summary>
        internal static void Release()
        {
            Void();
            Forget();
            _drawn = null;
            Fresh.Tops = Fresh.Ground = Fresh.Marks = null;
            Fresh.Numbers = null;
            _count = 0;
            _laid = -1;
            _shaded = -1;
            _made = 0;
            Status = "not made yet";
            Utilities.Dispose(ref _shadeView);
            Utilities.Dispose(ref _shadeInto);
            Utilities.Dispose(ref _shade);
            Utilities.Dispose(ref _reachView);
            _reachOf = IntPtr.Zero;
            Utilities.Dispose(ref _topsInto);
            Utilities.Dispose(ref _topsView);
            Utilities.Dispose(ref _tops);
            Utilities.Dispose(ref _crust);
            Utilities.Dispose(ref _patchesView);
            Utilities.Dispose(ref _nearView);
            Utilities.Dispose(ref _patchBuffer);
            Utilities.Dispose(ref _part);
            Utilities.Dispose(ref _indices);
            Utilities.Dispose(ref _heights);
            Utilities.Dispose(ref _sheetVertex);
            Utilities.Dispose(ref _full);
            Utilities.Dispose(ref _sheetPixel);
            Utilities.Dispose(ref _nearPixel);
            Utilities.Dispose(ref _shadePixel);
            Utilities.Dispose(ref _layPixel);
            Utilities.Dispose(ref _throughPixel);
            Utilities.Dispose(ref _round);
            Utilities.Dispose(ref _clamped);
            Utilities.Dispose(ref _raster);
            Utilities.Dispose(ref _nearer);
            Utilities.Dispose(ref _noDepth);
            Utilities.Dispose(ref _multiply);
            Utilities.Dispose(ref _add);
            Utilities.Dispose(ref _own);
            Utilities.Dispose(ref _lights);
            _device = null;
        }
    }
}
