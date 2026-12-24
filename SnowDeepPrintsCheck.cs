using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;

namespace WeatherSurfaces
{
    /// <summary>
    /// 3D snow, prints and drifts outside the game (tools\snow-prints-check.ps1): made-up people and wheels go over the made-up ground through the same code as the game's own, made-up grids stand about.
    /// Numbers to go by, pictures (SnowDeepPrintsCheck, Shaders\Snow3dPrintsCheck.hlsl) and a film. Nothing in the game calls this.
    /// </summary>
    internal static partial class SnowDeepPrintsCheck
    {
        private static bool _right;
        private static Action<string> _say;
        private static string F(double v, string form = "0.000") => v.ToString(form, CultureInfo.InvariantCulture);
        private static void Expect(string what, bool holds, string said = "")
        {
            _say((holds ? "  ok      " : "  FAULT   ") + what + (said.Length > 0 ? ": " + said : ""));
            _right &= holds;
        }

        // ---- made-up walkers and wheels ----------------------------------------------------------------------------

        /// <summary>Somebody who walks a line: each foot stands for three fifths of its round and swings past the other in the rest.</summary>
        internal sealed class MadeWalker
        {
            public Func<double, Vector2> Goes;      // where it is after so many metres
            public Func<Vector2, float> High = p => 0f;     // how high the ground stands there
            public float Pace = 1.4f, Stride = 0.68f, Slides;
            public double Gone;
            public SnowDeepPrints.FootDown L, R;
            public readonly List<Vector2> Stood = new List<Vector2>();     // where a foot really stood
            private readonly int[] _last = { -9, -9 };

            public void Tick(SnowFrame frame, float seconds, float most, int[] made)
            {
                Gone += Pace * seconds;
                for (int side = 0; side < 2; side++)
                {
                    double round = Gone / (2 * Stride) + 0.5 * side, part = round - Math.Floor(round);
                    int step = (int)Math.Floor(round);
                    const double stands = 0.6;
                    double At(int s) => (s + 0.5 * stands - 0.5 * side) * 2 * Stride;
                    double along = part < stands ? At(step) + Slides * (part - 0.5 * stands) : MathHelper.SmoothStep((float)At(step), (float)At(step + 1), (float)((part - stands) / (1 - stands)));
                    float lift = part < stands ? 0f : 0.16f * (float)Math.Sin((part - stands) / (1 - stands) * Math.PI);
                    Vector2 here = Goes(along), ahead = Goes(along + 0.05) - here;
                    ahead.Normalize();
                    float out_ = side == 0 ? -0.12f : 0.12f;
                    Vector2 foot = here + new Vector2(ahead.Y, -ahead.X) * out_;
                    // (Toes a little outward.)
                    float turn = (side == 0 ? 1f : -1f) * 0.12f;
                    Vector2 toes = new Vector2(ahead.X * (float)Math.Cos(turn) - ahead.Y * (float)Math.Sin(turn), ahead.X * (float)Math.Sin(turn) + ahead.Y * (float)Math.Cos(turn));
                    if (part > 0.25 && part < 0.35 && _last[side] != step)
                    {
                        _last[side] = step;
                        Stood.Add(foot);
                    }

                    Vector3 way = frame.East * toes.X + frame.North * toes.Y;
                    Vector3D ankle = frame.Out(new Vector3(foot, High(foot) + 0.187f + lift));
                    ref SnowDeepPrints.FootDown it = ref side == 0 ? ref L : ref R;
                    if (SnowDeepPrints.Stepped(ref it, ankle, way, lift, Pace, seconds, frame.Up, out Vector3D at, out Vector3 points))
                    {
                        SnowDeepPrints.Press(SnowDeepPrints.Sole(at, points, most));
                        made[0]++;
                    }
                }
            }
        }

        // ---- made-up grids -----------------------------------------------------------------------------------------

        internal sealed class MadeGrid
        {
            public MatrixD World;
            public double Size;
            public Vector3I Dims;
            public ulong[] Cells;
            public bool Mobile;
            public MadeGrid(MatrixD world, double size, Vector3I dims) { World = world; Size = size; Dims = dims; Cells = new ulong[2 * dims.X * dims.Y * dims.Z]; }

            // A box in its own metres from its lowest corner, by quarters of a cell.
            public void Box(Vector3 low, Vector3 high)
            {
                double part = Size / 4;
                for (int z = (int)Math.Round(low.Z / part); z < (int)Math.Round(high.Z / part); z++)
                    for (int y = (int)Math.Round(low.Y / part); y < (int)Math.Round(high.Y / part); y++)
                        for (int x = (int)Math.Round(low.X / part); x < (int)Math.Round(high.X / part); x++)
                            BlockCover.Put(Cells, (x >> 2) + Dims.X * ((y >> 2) + Dims.Y * (z >> 2)), (x & 3) + ((y & 3) << 2) + ((z & 3) << 4), 3);
            }
        }

        // Its lowest corner at a place of the frame, turned about the upright.
        internal static MatrixD Stands(SnowFrame frame, Vector3 at, float degrees)
        {
            double a = degrees * Math.PI / 180.0;
            Vector3 x = frame.East * (float)Math.Cos(a) + frame.North * (float)Math.Sin(a);
            var world = MatrixD.CreateWorld(Vector3D.Zero, (Vector3D)Vector3.Cross(frame.Up, x), (Vector3D)frame.Up);
            world.Translation = frame.Out(at);
            return world;
        }

        internal static FallShadow.State StateOf(Vector3D camera, params MadeGrid[] grids)
        {
            int wide = 0, tall = 1, deep = 1;
            foreach (MadeGrid g in grids) { wide += g.Dims.X; tall = Math.Max(tall, g.Dims.Y); deep = Math.Max(deep, g.Dims.Z); }
            var state = new FallShadow.State { Camera = camera, CameraThen = camera, Count = grids.Length, Keeps = 1f };
            for (int way = 0; way < FallShadow.Ways; way++)
                state.Goes[way] = Vector3.Down;
            if (grids.Length == 0)
                return state;
            state.Blocks = new FallShadow.Blocks { Cells = new ulong[2 * wide * tall * deep], X = wide, Y = tall, Z = deep };
            int at = 0;
            for (int n = 0; n < grids.Length; n++)
            {
                MadeGrid g = grids[n];
                for (int z = 0; z < g.Dims.Z; z++)
                    for (int y = 0; y < g.Dims.Y; y++)
                        Array.Copy(g.Cells, 2 * g.Dims.X * (y + g.Dims.Y * z), state.Blocks.Cells, 2 * (at + wide * (y + tall * z)), 2 * g.Dims.X);
                // (A grid's cell 0 has its middle at the grid's own nought.)
                MatrixD world = g.World;
                world.Translation = Vector3D.Transform(new Vector3D(0.5 * g.Size), g.World);
                state.Grids[n] = new FallShadow.Grid { Id = 100 + n, WorldInv = MatrixD.Invert(world), Size = g.Size, Dims = g.Dims, AtX = at, Stands = 1f, Mobile = g.Mobile, Occupied = new int[1] };
                at += g.Dims.X;
            }

            return state;
        }

        // ---- the card ----------------------------------------------------------------------------------------------

        private const int N = SnowDeepStubs.TopCells, Slices = SnowDeepStubs.TopSlices;
        private static Device _device;
        private static DeviceContext _c;
        private static ComputeShader _csTop;
        private static VertexShader _vs;
        private static PixelShader _ps;
        private static Texture2D _tops, _seen, _read;
        private static ShaderResourceView _topsFrom;
        private static UnorderedAccessView _topsInto;
        private static RenderTargetView _seenInto;
        private static SamplerState _round;
        private static Buffer _numbers, _part, _look;
        private static int _wide, _tall;

        private static void Make(int wide, int tall)
        {
            _wide = wide;
            _tall = tall;
            using (ShaderBin.Built built = ShaderBin.Compile(ShaderText.Get("Snow3dSheet.hlsl"), "CSSnowTop", "cs_5_0")) _csTop = new ComputeShader(_device, built.Bytecode);
            string look = ShaderText.Get("Snow3dPrintsCheck.hlsl");
            using (ShaderBin.Built built = ShaderBin.Compile(look, "VSLook", "vs_5_0")) _vs = new VertexShader(_device, built.Bytecode);
            using (ShaderBin.Built built = ShaderBin.Compile(look, "PSLook", "ps_5_0")) _ps = new PixelShader(_device, built.Bytecode);
            _tops = new Texture2D(_device, new Texture2DDescription { Width = N, Height = N, ArraySize = Slices, MipLevels = 1, Format = Format.R32_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.UnorderedAccess | BindFlags.ShaderResource });
            _topsFrom = new ShaderResourceView(_device, _tops);
            _topsInto = new UnorderedAccessView(_device, _tops);
            var form = new Texture2DDescription { Width = wide, Height = tall, ArraySize = 1, MipLevels = 1, Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget };
            _seen = new Texture2D(_device, form);
            _seenInto = new RenderTargetView(_device, _seen);
            form.BindFlags = BindFlags.None; form.Usage = ResourceUsage.Staging; form.CpuAccessFlags = CpuAccessFlags.Read;
            _read = new Texture2D(_device, form);
            SamplerStateDescription round = SamplerStateDescription.Default();
            round.Filter = Filter.MinMagMipLinear;
            round.AddressU = round.AddressV = round.AddressW = TextureAddressMode.Wrap;
            _round = new SamplerState(_device, round);
            Buffer Numbers(int size) => new Buffer(_device, new BufferDescription(size, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
            _numbers = Numbers(Marshal.SizeOf(typeof(SnowNumbers)));
            _part = Numbers(32);
            _look = Numbers(32);
        }

        private static SnowNumbers Told(SnowFrame frame)
        {
            SnowNumbers told = SnowDeep.Told(frame);
            SnowDeepStubs.Drive(ref told);
            told.Ends = new Vector4(70f, 110f, 32f, 2.4f);
            return told;
        }

        // The finished heights by the drawing's own shader.
        private static void Tops(SnowFrame frame)
        {
            SnowNumbers told = Told(frame);
            _c.UpdateSubresource(ref told, _numbers);
            SnowDeep.Bind(_c.ComputeShader, _round, _round);
            _c.ComputeShader.SetConstantBuffer(0, _numbers);
            _c.ComputeShader.SetConstantBuffer(1, _part);
            _c.ComputeShader.Set(_csTop);
            _c.ComputeShader.SetUnorderedAccessView(0, _topsInto);
            for (int k = 0; k < Slices; k++)
            {
                float t = SnowDeepStubs.Finest * (1 << k);
                _c.UpdateSubresource(new[] { (int)Math.Floor(frame.Eye.X / t) - N / 2, (int)Math.Floor(frame.Eye.Y / t) - N / 2, k, 0, N, N, 0, 0 }, _part);
                _c.Dispatch(N / 8, N / 8, 1);
            }

            SnowDeep.Unbind(_c.ComputeShader);
        }

        private static float[] Slice(int k)
        {
            var form = new Texture2DDescription { Width = N, Height = N, ArraySize = 1, MipLevels = 1, Format = Format.R32_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read };
            using (var read = new Texture2D(_device, form))
            {
                _c.CopySubresourceRegion(_tops, k, null, read, 0);
                var back = new float[N * N];
                SharpDX.DataBox box = _c.MapSubresource(read, 0, MapMode.Read, MapFlags.None);
                for (int y = 0; y < N; y++)
                    Marshal.Copy(box.DataPointer + y * box.RowPitch, back, y * N, N);
                _c.UnmapSubresource(read, 0);
                return back;
            }
        }

        private static void Picture(SnowFrame frame, float sunTurn, float sunHigh, string path, float above = 0f)
        {
            SnowNumbers told = Told(frame);
            _c.UpdateSubresource(ref told, _numbers);
            double a = sunTurn * Math.PI / 180.0, h = sunHigh * Math.PI / 180.0;
            _c.UpdateSubresource(new[] { new Vector4((float)(Math.Sin(a) * Math.Cos(h)), (float)(Math.Cos(a) * Math.Cos(h)), (float)Math.Sin(h), 0f), new Vector4(above > 0f ? 1f : 0f, above, 0f, 0f) }, _look);
            _c.OutputMerger.SetRenderTargets(_seenInto);
            _c.Rasterizer.SetViewport(0, 0, _wide, _tall);
            _c.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            _c.VertexShader.Set(_vs);
            _c.PixelShader.Set(_ps);
            SnowDeep.Bind(_c.PixelShader, _round, _round);
            FallShadow.Bind(_c.PixelShader);
            _c.PixelShader.SetConstantBuffer(0, _numbers);
            _c.PixelShader.SetConstantBuffer(1, _look);
            _c.PixelShader.SetShaderResource(6, _topsFrom);
            _c.Draw(3, 0);
            SnowDeep.Unbind(_c.PixelShader);
            FallShadow.Unbind(_c.PixelShader);
            _c.OutputMerger.SetRenderTargets((RenderTargetView)null);
            _c.CopyResource(_seen, _read);
            SharpDX.DataBox box = _c.MapSubresource(_read, 0, MapMode.Read, MapFlags.None);
            using (var sheet = new System.Drawing.Bitmap(_wide, _tall, box.RowPitch, System.Drawing.Imaging.PixelFormat.Format32bppRgb, box.DataPointer))
                sheet.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            _c.UnmapSubresource(_read, 0);
        }

        // ---- the world as it goes on -------------------------------------------------------------------------------

        private static SnowFrame _frame;
        private static long _number;

        // The camera somewhere else in the same frame of measure (the first call lays it).
        private static SnowFrame Camera(Vector3 eye, Vector3 to, float lens = 55f)
        {
            Vector3 way = to - eye;
            float turn = (float)(Math.Atan2(way.X, way.Y) * 180.0 / Math.PI), down = (float)(-Math.Atan2(way.Z, Math.Sqrt(way.X * way.X + way.Y * way.Y)) * 180.0 / Math.PI);
            SnowFrame next = SnowDeepCheck.Frame(eye, turn, down, _wide, _tall, lens);
            if (_frame != null)
            {
                next.Laid = _frame.Laid;
                next.Origin = _frame.Origin; next.East = _frame.East; next.North = _frame.North; next.Up = _frame.Up;
                next.Camera = next.Out(eye);
            }

            next.Number = ++_number;
            return _frame = next;
        }

        // One frame of the game: the made-up ground and depth, then what the real parts do.
        private static void Go(SnowFrame frame, params MadeGrid[] grids)
        {
            FallShadow.State state = FallShadow.Made;
            if (state == null || state.Count != grids.Length)
                FallShadow.Made = state = StateOf(frame.Camera, grids);
            state.Camera = state.CameraThen = frame.Camera;
            FallShadow.Send(_device, _c, state);
            SnowDeepStubs.Fill(_device, _c, frame, "gl");
            SnowDeepStubs.Squares_ = true;
            SnowDeep.Step(_device, _c, frame);
        }

        internal static bool Run(bool hardware, string what, string folder, Action<string> say)
        {
            _right = true;
            _say = say;
            Directory.CreateDirectory(folder);
            bool All(string one) => ("," + what + ",").Contains("," + one + ",");
            SnowDeepPrints.WindHeld = true;
            if (All("models"))
                Models();
            if (All("steps"))
                Steps();
            if (!All("numbers") && !All("pictures") && !All("film") && !All("times"))
                return _right;
            using (_device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            {
                _c = _device.ImmediateContext;
                // (The drawing part goes along in SnowDeep.Step; the game's crust picture is not to be had here.)
                using (var plain = new Texture2D(_device, new Texture2DDescription { Width = 1, Height = 1, ArraySize = 1, MipLevels = 1, Format = Format.R8G8B8A8_UNorm, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource }))
                    SnowDeepDraw.TestCrust = new ShaderResourceView(_device, plain);
                Make(All("film") && !All("pictures") ? 1280 : 1600, All("film") && !All("pictures") ? 720 : 900);
                if (All("numbers") || All("pictures"))
                    Scenes(All("pictures"), folder);
                if (All("times"))
                    Times();
                if (All("film"))
                    Film(folder);
                say("  card    " + (_device.DeviceRemovedReason.Success ? "well" : _device.DeviceRemovedReason.ToString()));
                SnowDeepPrints.Release();
                SnowDeepDraw.Release();
                SnowDeepDraw.TestCrust.Dispose();
                SnowDeepDraw.TestCrust = null;
                SnowDeepStubs.LetGo();
            }

            return _right;
        }

        // Feet and wheels as numbers alone: as many prints as steps, each where the foot stood.
        private static void Steps()
        {
            SnowFrame frame = SnowDeepCheck.Frame(new Vector3(0f, 0f, 1.7f), 0f, 20f, 1600, 900);
            foreach (var one in new[] { ("a walk", 1.4f, 0.68f, 0f), ("a run", 4.5f, 1.15f, 0.25f), ("a sprint that slides", 7f, 1.6f, 0.4f), ("a crouch", 0.7f, 0.42f, 0f) })
            {
                SnowDeepPrints.Forget();
                var who = new MadeWalker { Goes = s => new Vector2(0.3f * (float)Math.Sin(s / 6), (float)s), Pace = one.Item2, Stride = one.Item3, Slides = one.Item4 };
                var made = new int[1];
                var at = new List<Vector2>();
                for (int n = 0; n < (int)(30f / one.Item2 * 60f); n++)
                {
                    int had = made[0];
                    who.Tick(frame, 1f / 60f, 0.2f, made);
                    for (int back = 0; back < made[0] - had; back++)
                        at.Add(new Vector2(frame.In(Last(back).At).X, frame.In(Last(back).At).Y));
                }

                double worst = 0;
                foreach (Vector2 stood in who.Stood)
                {
                    double least = 99;
                    foreach (Vector2 print in at)
                        least = Math.Min(least, (stood - print).Length());
                    worst = Math.Max(worst, least);
                }

                Expect(one.Item1 + " leaves one print to a step", Math.Abs(made[0] - who.Stood.Count) <= 2 && worst < 0.35, made[0] + " prints for " + who.Stood.Count + " steps, the furthest off its foot " + F(worst) + " m (the middle of the sole is 9.6 cm before the ankle)");
            }

            // Somebody who stands and shifts a little.
            SnowDeepPrints.Forget();
            var foot = new SnowDeepPrints.FootDown();
            int many = 0;
            for (int n = 0; n < 3000; n++)
                if (SnowDeepPrints.Stepped(ref foot, frame.Out(new Vector3(0.02f * (float)Math.Sin(n * 0.05), 0.01f * (float)Math.Cos(n * 0.03), 0.187f)), frame.North, 0f, 0f, 1f / 60f, frame.Up, out _, out _))
                    many++;
            Expect("standing about leaves one print a foot", many == 1, many.ToString());

            // A wheel: straight on, then round a bend.
            SnowDeepPrints.Forget();
            var track = new SnowDeepPrints.Track();
            for (double s = 0; s < 40; s += 0.17)
            {
                Vector2 p = Bend(s), q = Bend(s + 0.05) - p;
                q.Normalize();
                SnowDeepPrints.Rolled(ref track, frame.Out(new Vector3(p, 0f)), frame.East * q.X + frame.North * q.Y, 0.18f, 0.5f, 0.2f, frame.Up);
            }

            int pieces = 0;
            double gap = 0, beside = 0;
            Vector2 then = Bend(0);
            var all = new List<SnowDeepPrints.Kept>();
            while (SnowDeepPrints.Peek(pieces, out SnowDeepPrints.Kept it)) { all.Add(it); pieces++; }
            for (double s = 0; s < 39.5; s += 0.1)
            {
                Vector2 p = Bend(s);
                double least = 99;
                foreach (SnowDeepPrints.Kept it in all)
                {
                    Vector3 c = frame.In(it.At), w = frame.WayIn(it.Way);
                    double along = Math.Abs((p.X - c.X) * w.X + (p.Y - c.Y) * w.Y) - it.Long, side = Math.Abs((p.X - c.X) * w.Y - (p.Y - c.Y) * w.X);
                    if (along < 0) least = Math.Min(least, side);
                }

                if (least > 9) gap++;
                else beside = Math.Max(beside, least);
            }

            Expect("a wheel's track has no gap and keeps to its line", gap == 0 && beside < 0.06, pieces + " pieces for 40 m, at most " + F(beside) + " m beside it, " + gap + " gaps");
            SnowDeepPrints.Forget();
        }

        private static Vector2 Bend(double s) => s < 15 ? new Vector2(2f, (float)s) : new Vector2(2f + 8f * (1f - (float)Math.Cos((s - 15) / 8)), 15f + 8f * (float)Math.Sin((s - 15) / 8));
        private static SnowDeepPrints.Kept Last(int back) { SnowDeepPrints.Peek(back, out SnowDeepPrints.Kept one); return one; }

        // ---- what is looked at -------------------------------------------------------------------------------------

        // A hut of 7.5 by 5 m with a doorway, half a metre in the ground.
        private static MadeGrid Hut(SnowFrame f)
        {
            var g = new MadeGrid(Stands(f, new Vector3(4f, 9f, -0.55f), 20f), 2.5, new Vector3I(3, 2, 2));
            g.Box(new Vector3(0f, 0f, 0f), new Vector3(7.5f, 0.625f, 5f));
            g.Box(new Vector3(0f, 0f, 0f), new Vector3(7.5f, 3.75f, 0.625f));
            g.Box(new Vector3(0f, 0f, 4.375f), new Vector3(7.5f, 3.75f, 5f));
            g.Box(new Vector3(0f, 0f, 0f), new Vector3(0.625f, 3.75f, 5f));
            g.Box(new Vector3(6.875f, 0f, 0f), new Vector3(7.5f, 3.75f, 1.875f));
            g.Box(new Vector3(6.875f, 0f, 3.125f), new Vector3(7.5f, 3.75f, 5f));
            g.Box(new Vector3(0f, 3.125f, 0f), new Vector3(7.5f, 3.75f, 5f));
            return g;
        }

        // A small ship on four legs, its belly 1.2 m up.
        private static MadeGrid Ship(SnowFrame f)
        {
            var g = new MadeGrid(Stands(f, new Vector3(-9f, 6f, -0.25f), -25f), 0.5, new Vector3I(12, 7, 16)) { Mobile = true };
            g.Box(new Vector3(1.5f, 1.5f, 0.5f), new Vector3(4.5f, 3f, 7.5f));
            g.Box(new Vector3(0f, 2f, 3f), new Vector3(6f, 2.5f, 6f));
            foreach (Vector2 leg in new[] { new Vector2(1.5f, 1f), new Vector2(4f, 1f), new Vector2(1.5f, 6.5f), new Vector2(4f, 6.5f) })
            {
                g.Box(new Vector3(leg.X, 0.25f, leg.Y), new Vector3(leg.X + 0.5f, 1.5f, leg.Y + 0.5f));
                g.Box(new Vector3(leg.X - 0.25f, 0f, leg.Y - 0.25f), new Vector3(leg.X + 0.75f, 0.25f, leg.Y + 0.75f));
            }

            return g;
        }

        // (What is dry under them, as the depth part would have it: made up, SnowDeepStubs.Roofs.)
        private static void Dry(SnowFrame f, params MadeGrid[] grids)
        {
            SnowDeepStubs.Roofs.Clear();
            foreach (MadeGrid g in grids)
            {
                Vector3 at = f.In(g.World.Translation), x = f.WayIn((Vector3)g.World.Right), z = f.WayIn((Vector3)g.World.Backward);
                bool ship = g.Mobile;
                Vector2 a = ship ? new Vector2(1.5f, 0.5f) : Vector2.Zero, b = ship ? new Vector2(4.5f, 7.5f) : new Vector2(7.5f, 5f);
                Vector3 middle = at + x * (0.5f * (a.X + b.X)) + z * (0.5f * (a.Y + b.Y));
                SnowDeepStubs.Roofs.Add(new[] { new Vector4(middle.X, middle.Y, x.X, x.Y), new Vector4(0.5f * (b.X - a.X), 0.5f * (b.Y - a.Y), 0f, 0f) });
                if (ship)
                {
                    middle = at + x * 3f + z * 4.5f;
                    SnowDeepStubs.Roofs.Add(new[] { new Vector4(middle.X, middle.Y, x.X, x.Y), new Vector4(3f, 1.5f, 0f, 0f) });
                }
            }
        }

        private static void Settle(SnowFrame frame, MadeGrid[] grids, int most = 4000)
        {
            int n = 0;
            do
            {
                frame.Seconds = 0.1f;
                Go(frame, grids);
            }
            while ((SnowDeepPrints.DriftsWait || n < 3) && ++n < most);
            _say("  (settled after " + n + " frames, " + SnowDeepPrints.DriftsDone + " tiles in all; " + SnowDeepPrints.DriftStatus + (Faults.SnowPrints.Stopped ? "; " + Faults.Says(Faults.SnowPrints) : "") + ")");
        }

        private static void Put(SnowFrame frame)
        {
            SnowDeepPrints.PutList(frame);
        }

        private static void Scenes(bool pictures, string folder)
        {
            float bearing = 55.2f;
            SnowFrame frame = Camera(new Vector3(-1.5f, -1f, 1.7f), new Vector3(1f, 6f, 0f));
            Vector3 Wind(float speed) => (frame.East * (float)Math.Sin(bearing * Math.PI / 180.0) + frame.North * (float)Math.Cos(bearing * Math.PI / 180.0)) * speed;
            string P(string name) => Path.Combine(folder, name + ".png");
            void Shot(string name, Vector3 eye, Vector3 to, float turn, float high, float lens = 55f, float above = 0f)
            {
                if (!pictures)
                    return;
                SnowFrame f = Camera(eye, to, lens);
                Settle(f, _about);
                Put(f);
                Go(f, _about);
                Tops(f);
                Picture(f, turn, high, P(name), above);
            }

            // Prints on open ground, a light wind.
            SnowDeepStubs.Depth = 0.2f;
            SnowDeepPrints.PutWind(Wind(5f));
            _about = new MadeGrid[0];
            var made = new int[1];
            var walk = new MadeWalker { Goes = s => new Vector2(0.3f - 0.012f * (float)(s * s), (float)s) };
            for (int n = 0; n < 700; n++) walk.Tick(frame, 1f / 60f, 0.2f, made);
            var run = new MadeWalker { Goes = s => new Vector2(-3f + 0.45f * (float)s, 1f + 0.9f * (float)s), Pace = 4.5f, Stride = 1.1f, Slides = 0.2f };
            for (int n = 0; n < 200; n++) run.Tick(frame, 1f / 60f, 0.2f, made);
            foreach (float side in new[] { 0f, 1.7f })
            {
                var track = new SnowDeepPrints.Track();
                for (double s = 0; s < 40; s += 0.13)
                {
                    Vector2 p = Bend(s), q = Bend(s + 0.05) - p;
                    q.Normalize();
                    p += new Vector2(q.Y, -q.X) * side;
                    SnowDeepPrints.Rolled(ref track, frame.Out(new Vector3(p, 0f)), frame.East * q.X + frame.North * q.Y, 0.18f, 0.5f, 0.2f, frame.Up);
                }
            }

            foreach (Vector2 pad in new[] { new Vector2(-3f, 1.2f), new Vector2(-1.9f, 1.4f) })
                SnowDeepPrints.Press(new SnowDeepPrints.Kept { At = frame.Out(new Vector3(pad, 0f)), Way = Vector3.Normalize(frame.East + frame.North * 0.3f), Long = 0.45f, Wide = 0.3f, Press = 0.4f, Kind = SnowDeepPrints.Pad });
            Go(frame, _about);
            Put(frame);
            Go(frame, _about);
            Tops(frame);
            float[] with = Slice(1);
            Texture2DDescription d = _tops.Description;
            float t1 = SnowDeepStubs.Finest * 2f;
            int Cell(double x, double y) => ((int)Math.Floor(x / t1) & (N - 1)) + N * ((int)Math.Floor(y / t1) & (N - 1));
            SnowDeepPrints.Kept foot = default;
            for (int back = 0; SnowDeepPrints.Peek(back, out SnowDeepPrints.Kept one); back++)
                if (one.Kind == SnowDeepPrints.Foot && (frame.In(one.At) - new Vector3(0.2f, 3f, 0f)).Length() < 0.5f)
                    foot = one;
            Vector3 in_ = frame.In(foot.At), way = frame.WayIn(foot.Way);
            SnowDeepPrints.Hide(frame);
            Go(frame, _about);
            Tops(frame);
            float[] without = Slice(1);
            double deep = without[Cell(in_.X, in_.Y)] - with[Cell(in_.X, in_.Y)], beside = with[Cell(in_.X + way.Y * 0.135, in_.Y - way.X * 0.135)] - without[Cell(in_.X + way.Y * 0.135, in_.Y - way.X * 0.135)];
            int nan = 0, under = 0;
            double rises = 0;
            for (int k = 0; k < with.Length; k++)
            {
                if (float.IsNaN(with[k])) nan++;
                if (without[k] - with[k] > 0.24) under++;
                rises = Math.Max(rises, with[k] - without[k]);
            }

            Expect("a boot is pressed in and has a rim", deep > 0.08 && deep < 0.17 && beside > -0.02 && rises > 0.005 && rises < 0.06, F(deep) + " m deep in 0.2 m of snow, " + F(beside) + " m beside it, the highest rim " + F(rises) + " m; " + under + " places deeper than there is snow, " + nan + " not numbers");
            Expect("nothing is pressed through the ground", under == 0 && nan == 0);
            Shot("1-boots-and-wheels", new Vector3(-1.2f, -0.4f, 1.7f), new Vector3(0.7f, 4f, 0f), 75f, 17f);
            Shot("2-boot-close", new Vector3(in_.X - 0.5f, in_.Y - 0.75f, 0.75f), new Vector3(in_.X, in_.Y, 0.1f), 80f, 22f, 50f);
            Shot("3-wheel-tracks-in-a-bend", new Vector3(4.5f, 11f, 3f), new Vector3(5.5f, 21f, 0f), 100f, 14f);
            Shot("4-far-prints", new Vector3(-2f, -12f, 5f), new Vector3(1f, 8f, 0f), 80f, 14f, 45f);
            // Three centimetres of new snow on them.
            SnowDeepPrints.PutFilled(0.03);
            Shot("5-the-same-after-3cm-more", new Vector3(-1.2f, -0.4f, 1.7f), new Vector3(0.7f, 4f, 0f), 75f, 17f);
            SnowDeepPrints.Forget();

            // A hut and a ship on its legs in a fresh wind.
            foreach (float speed in new[] { 0f, 10f })
            {
                SnowDeepPrints.ReleaseForCheck();
                SnowDeepPrints.PutWind(Wind(speed));
                SnowDeepStubs.Depth = 0.25f;
                _about = new[] { Hut(frame), Ship(frame) };
                FallShadow.Made = null;
                Dry(frame, _about);
                SnowFrame f = Camera(new Vector3(-1f, 2f, 1.7f), new Vector3(1f, 9f, 0f));
                Settle(f, _about);
                Tops(f);
                float[] all = Slice(3);
                float t3 = SnowDeepStubs.Finest * 8f;
                int C3(double x, double y) => ((int)Math.Floor(x / t3) & (N - 1)) + N * ((int)Math.Floor(y / t3) & (N - 1));
                // Along the wind through the middle of the hut: how high it stands over open snow.
                SnowNumbers told = Told(f);
                double wx = Math.Sin(bearing * Math.PI / 180.0), wy = Math.Cos(bearing * Math.PI / 180.0);
                Vector3 hut = f.In(_about[0].World.Translation) + f.WayIn((Vector3)_about[0].World.Right) * 3.75f + f.WayIn((Vector3)_about[0].World.Backward) * 2.5f;
                SnowDeepPrints.Hide(f);
                float[] none = Without(f, 3);
                string line = "";
                double most = 0, least = 0, steepest = 0;
                for (double s = -9; s <= 12; s += 0.5)
                {
                    int c = C3(hut.X + wx * s, hut.Y + wy * s);
                    line += " " + F(all[c] - none[c], "0.00");
                }

                for (int k = 0; k < all.Length; k++)
                {
                    int x = k % N, y = k / N;
                    if (Math.Max(Math.Abs(Off(x, f.Eye.X / t3)), Math.Abs(Off(y, f.Eye.Y / t3))) > 400) continue;
                    double v = all[k] - none[k], v2 = all[(x + 1 & (N - 1)) + N * y] - none[(x + 1 & (N - 1)) + N * y];
                    most = Math.Max(most, v); least = Math.Min(least, v);
                    steepest = Math.Max(steepest, Math.Abs(v2 - v) / t3);
                }

                _say("          wind " + speed + " m/s, along it past the hut from -9 to 12 m:" + line);
                Expect("drifts are of a height snow can have", most < 1.0 && least > -0.3 && (speed == 0f || most > 0.12) && steepest < 2.0, F(least) + " to " + F(most) + " m, steepest " + F(steepest, "0.00"));
                // The frame of measure laid anew: the sheet waits until the drifts are there again, and they are the same.
                f = Camera(new Vector3(-1f, 2f, 1.7f), new Vector3(1f, 9f, 0f));
                f.Laid++;
                f.Seconds = 1f / 60f;
                int waited = 0;
                double worst = 0;
                do Go(f, _about); while (!SnowDeepPrints.Ready && ++waited < 300);
                Tops(f);
                float[] again = Slice(3);
                for (int k = 0; k < all.Length; k++)
                    if (Math.Max(Math.Abs(Off(k % N, f.Eye.X / t3)), Math.Abs(Off(k / N, f.Eye.Y / t3))) <= 400)
                        worst = Math.Max(worst, Math.Abs(again[k] - none[k] - (all[k] - none[k])));
                Expect("the same drifts when the frame of measure is laid anew", worst < 0.03 && waited < 110, "after " + waited + " frames, at most " + F(worst) + " m otherwise");
                string at = speed == 0f ? "calm" : "wind-10";
                Shot("6-hut-lee-" + at, new Vector3(16f, 13f, 2.4f), new Vector3(8.5f, 11.5f, 0.2f), 150f, 20f);
                Shot("7-hut-windward-" + at, new Vector3(-1.5f, 4.5f, 2f), new Vector3(6f, 11.5f, 0.2f), 150f, 20f);
                Shot("8-ship-on-its-legs-" + at, new Vector3(-4f, -0.5f, 1.8f), new Vector3(-7f, 7f, 0.3f), 110f, 24f);
                Shot("9-from-above-" + at, new Vector3(0f, 8f, 1.7f), new Vector3(0f, 16f, 1.7f), 80f, 16f, 55f, 30f);
            }

            SnowDeepPrints.ReleaseForCheck();
            SnowDeepStubs.Roofs.Clear();
        }

        private static MadeGrid[] _about = new MadeGrid[0];
        private static int Off(int texel, double middle)
        {
            int m = (int)Math.Floor(middle) - N / 2;
            return ((texel - m) & (N - 1)) - N / 2;
        }

        // The heights without prints and drifts.
        private static float[] Without(SnowFrame f, int slice)
        {
            ShaderResourceView had = SnowDeepPrints.DriftView;
            SnowDeepPrints.DriftView = null;
            Tops(f);
            SnowDeepPrints.DriftView = had;
            return Slice(slice);
        }

        // ---- times -------------------------------------------------------------------------------------------------

        private static void Times()
        {
            var ask = new QueryDescription { Type = QueryType.Timestamp };
            using (var whole = new Query(_device, new QueryDescription { Type = QueryType.TimestampDisjoint }))
            using (var from = new Query(_device, ask))
            using (var to = new Query(_device, ask))
            {
                double Card(Action what)
                {
                    _c.Begin(whole);
                    _c.End(from);
                    what();
                    _c.End(to);
                    _c.End(whole);
                    QueryDataTimestampDisjoint d;
                    long a, b;
                    while (!_c.GetData(whole, out d)) { }
                    while (!_c.GetData(from, out a)) { }
                    while (!_c.GetData(to, out b)) { }
                    return d.Disjoint ? double.NaN : (b - a) * 1000.0 / d.Frequency;
                }

                SnowFrame f = Camera(new Vector3(-1f, 2f, 1.7f), new Vector3(1f, 9f, 0f));
                SnowDeepPrints.PutWind(f.East * 10f);
                SnowDeepStubs.Depth = 0.25f;
                _about = new[] { Hut(f), Ship(f) };
                Dry(f, _about);
                var card = new List<double>();
                var own = new List<double>();
                for (int n = 0; n < 400; n++)
                {
                    f.Seconds = 1f / 60f;
                    FallShadow.State state = FallShadow.Made ?? (FallShadow.Made = StateOf(f.Camera, _about));
                    if (n == 0) { FallShadow.Send(_device, _c, state); SnowDeepStubs.Fill(_device, _c, f, "gl"); SnowDeepStubs.Squares_ = true; SnowDeep.Step(_device, _c, f); continue; }
                    long s = Stopwatch.GetTimestamp();
                    double ms = Card(() => { s = Stopwatch.GetTimestamp(); SnowDeepPrints.Step(_device, _c, f); s = Stopwatch.GetTimestamp() - s; });
                    if (n > 5) { card.Add(ms); own.Add(s * 1000.0 / Stopwatch.Frequency); }
                }

                Say("drifts being shaped, a frame", card, own);
                // Somebody walks, wheels roll beside him: a rover's four, then twenty.
                foreach (int wheels in new[] { 4, 20 })
                {
                SnowDeepPrints.Forget();
                var made = new int[1];
                var who = new MadeWalker { Goes = q => new Vector2(0f, (float)q) };
                var tracks = new SnowDeepPrints.Track[wheels];
                card.Clear(); own.Clear();
                var game = new List<double>();
                for (int n = 0; n < 1500; n++)
                {
                    float y = n * 0.1f % 25f;
                    long s = Stopwatch.GetTimestamp();
                    who.Tick(f, 1f / 60f, 0.2f, made);
                    if (who.Gone > 25) who.Gone = 0;
                    for (int w = 0; w < tracks.Length; w++)
                        SnowDeepPrints.Rolled(ref tracks[w], f.Out(new Vector3(w * 1.1f - 10f, y + 0.02f * n / 250f, 0f)), f.North, 0.18f, 0.5f, 0.2f, f.Up);
                    SnowDeepPrints.PutListed(f);
                    game.Add((Stopwatch.GetTimestamp() - s) * 1000.0 / Stopwatch.Frequency);
                    double ms = Card(() => { s = Stopwatch.GetTimestamp(); SnowDeepPrints.HandList(_device, _c, f); s = Stopwatch.GetTimestamp() - s; });
                    if (n > 100) { card.Add(ms); own.Add(s * 1000.0 / Stopwatch.Frequency); }
                }

                Say("prints handed to the card (one walks, " + wheels + " wheels roll; " + SnowDeepPrints.Status + ")", card, own);
                game.RemoveRange(0, 100);
                Say("the same on the game's thread, its physics not in it", new List<double> { 0 }, game);
                }
            }

            void Say(string what, List<double> card, List<double> own)
            {
                card.RemoveAll(double.IsNaN);
                card.Sort(); own.Sort();
                double M(List<double> l, double p) => l[Math.Min((int)(l.Count * p), l.Count - 1)];
                double Mean(List<double> l) { double sum = 0; foreach (double v in l) sum += v; return sum / l.Count; }
                _say("  time    " + what + ": card mean " + F(Mean(card), "0.0000") + ", 99 of 100 under " + F(M(card, 0.99), "0.0000") + ", worst " + F(card[card.Count - 1], "0.0000") + " ms; processor mean " + F(Mean(own), "0.0000") + ", 99 of 100 under " + F(M(own, 0.99), "0.0000") + ", worst " + F(own[own.Count - 1], "0.0000") + " ms");
            }
        }

        // ---- a film ------------------------------------------------------------------------------------------------

        private static void Film(string folder)
        {
            string into = Path.Combine(folder, "frames");
            Directory.CreateDirectory(into);
            SnowDeepStubs.Depth = 0.22f;
            SnowFrame f = Camera(new Vector3(-3f, -1f, 1.9f), new Vector3(0f, 6f, 0f));
            SnowDeepPrints.PutWind((f.East * 0.82f + f.North * 0.57f) * 9f);
            _about = new[] { Hut(f), Ship(f) };
            FallShadow.Made = null;
            Dry(f, _about);
            Settle(f, _about);
            SnowDeepPrints.Forget();
            var made = new int[1];
            var who = new MadeWalker { Goes = s => new Vector2(-1.5f + 0.25f * (float)s + 0.4f * (float)Math.Sin(s / 3), 0.5f + 0.95f * (float)s) };
            var tracks = new SnowDeepPrints.Track[2];
            for (int n = 0; n < 200; n++)
            {
                for (int k = 0; k < 2; k++)
                    who.Tick(f, 1f / 50f, SnowDeepStubs.Depth, made);
                double along = n * 0.12 - 2.0;
                for (int k = 0; k < 2; k++)
                {
                    Vector2 p = Bend(Math.Max(along, 0)) + new Vector2(-0.6f, along < 0 ? (float)along : 0f), q = Bend(Math.Max(along, 0) + 0.05) - Bend(Math.Max(along, 0));
                    q.Normalize();
                    p += new Vector2(q.Y, -q.X) * (k * 1.5f);
                    SnowDeepPrints.Rolled(ref tracks[k], f.Out(new Vector3(p, 0f)), f.East * q.X + f.North * q.Y, 0.18f, 0.5f, SnowDeepStubs.Depth, f.Up);
                }

                float g = n / 199f;
                Vector2 me = who.Goes(who.Gone);
                f = Camera(new Vector3(me.X - 1.6f + 0.9f * g, me.Y - 2.6f, 1.9f), new Vector3(me.X + 0.4f, me.Y + 1.2f, 0f), 60f);
                f.Seconds = 1f / 25f;
                Put(f);
                Go(f, _about);
                Tops(f);
                Picture(f, 95f, 20f, Path.Combine(into, n.ToString("000", CultureInfo.InvariantCulture) + ".png"));
            }

            _say("  film    200 pictures, " + made[0] + " prints of feet");
        }
    }
}
