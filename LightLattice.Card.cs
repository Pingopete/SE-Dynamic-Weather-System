using System;
using System.Collections.Generic;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // The light from all round, by lattices (LightLattice.cs): what is on the graphics card and what it is told to do each frame. The sums are in Shaders\LightLattice.hlsl.
    internal static partial class LightLattice
    {
        /// <summary>Where it sits in the game's lighting step. Must match LightLattice.hlsli and LightRead.hlsli.</summary>
        public const int NumbersSlot = 10, LitSlot = 114, ClearSlot = 115, BlocksSlot = 116, LandSlot = 117, SkySlot = 118;
        /// <summary>What only this plugin's own reading asks besides (Shaders\LightLean.hlsli): the open parts of each cube, and the sky's numbers as constants.</summary>
        private const int OpenSlot = 124, SkyNumbersSlot = 11;
        private const int RunSlot = 13, DiscsSlot = 11;

        private static Device _device;
        private static DeviceContext _context;
        private static Buffer _numbers, _run, _discs, _sky, _skyNumbers;
        private static ShaderResourceView _skyView, _litView, _clearView, _openView, _clearHadView, _blocksView, _brightView, _landNow, _landBrightView;
        private static UnorderedAccessView _skyTo, _litTo, _clearTo, _openTo;
        private static Texture3D _lit, _clear, _open, _clearHad, _blocks, _bright, _land3, _landBright;
        private static Vector3I _room;                  // points the pictures have room for: the widest, the highest, and all depths together
        private static FallShadow.Blocks _sent, _sentLand;
        private static readonly ComputeShader[] Parts = new ComputeShader[7];
        private static volatile bool _handed;           // this frame's light is made and may be bound

        private const int HeadAt = 0, RowsAt = 6, LowAt = RowsAt + Grids * 3, CellsAt = LowAt + Grids, SizeAt = CellsAt + Grids, TurnAt = SizeAt + Grids, FromAt = TurnAt + 1,
            ManyAt = FromAt + Fields, PlaceAt = ManyAt + Fields, WrapAt = PlaceAt + Fields, OrderAt = WrapAt + Fields, MoreAt = OrderAt + 4, DoubtAt = MoreAt + 1, Vectors = DoubtAt + Fields * 2;
        private static readonly Vector4[] Numbers = new Vector4[Vectors];
        private static readonly Vector4[] Discs = new Vector4[1 + LightDiscs.Most * 2];

        internal static void Shaders(List<string[]> into)
        {
            for (int part = 1; part <= 6; part++)
                into.Add(new[] { TextOf(part), "main", "cs_5_0" });
            LightFew.Shaders(into);
        }

        private static string TextOf(int part) => ShaderText.Get("LightLattice.hlsl", "#define LL_PART " + part);

        // ---- each frame -----------------------------------------------------------------------------------------------

        /// <summary>Works out the light of one frame and leaves it ready to be bound. Drawing thread. Errors are the caller's.</summary>
        internal static void Run(Device device, Told told)
        {
            if (!ReferenceEquals(device, _device))
                Release();
            _device = device;
            Ready(device);
            TimeOpen(device);
            LightFew.Hear(device.ImmediateContext);
            GpuTime.Open(_context);
            CommonShaderStage stage = _context.ComputeShader;
            _lagOn = (Vector3)(told.Camera - told.CameraThen);
            Meet(told);
            Rest(told);
            Resettle(told);
            SendBlocks(told);
            Changes(told);
            Sunward(told);
            Room();
            foreach (Own own in Owns)
                foreach (Field field in own.Of)
                    if (field != null && field.Begun)
                        field.Ready = Math.Min(field.Ready + told.Seconds / FadeIn, 1f);
            Lay(told);

            _context.UpdateSubresource(Numbers, _numbers);
            Discs[0] = new Vector4(told.DiscCount, told.Around.X, told.Around.Y, told.Around.Z);
            Array.Copy(told.Discs, 0, Discs, 1, told.DiscCount * 2);
            _context.UpdateSubresource(Discs, _discs);
            stage.SetConstantBuffer(NumbersSlot, _numbers);
            stage.SetConstantBuffer(RunSlot, _run);
            stage.SetConstantBuffer(DiscsSlot, _discs);
            stage.SetShaderResource(BlocksSlot, _blocksView);
            stage.SetShaderResource(LandSlot, _landNow);

            // The sky as it stands, and what each side of each grid gets of it in the open.
            // (Every frame, or as often as the PERFORMANCE page has it: LightLattice.Often.cs.)
            bool taken = SkyDue(told);
            if (taken)
            {
                TellSince();
                _context.ComputeShader.SetUnorderedAccessView(0, _skyTo);
                stage.SetShaderResource(0, told.Sky);
                stage.SetShaderResource(1, told.Shade);
                _context.ComputeShader.Set(Parts[1]);
                _context.Dispatch(1, 1, 1);
                _context.ComputeShader.Set(Parts[2]);
                _context.Dispatch(1, 1, 1);
                _context.ComputeShader.SetUnorderedAccessView(0, null);
                stage.SetShaderResource(0, null);
                stage.SetShaderResource(1, null);
                // (Once more as constants, which a shader has at hand where it would have to fetch each of thirty.)
                _context.CopyResource(_sky, _skyNumbers);
                NoteSky(told);
            }

            GpuTime.Close(_context, "light by lattices: the sky as numbers");

            // (The card's own time for the asking, which the next frames' share of work that can wait goes by: LightLattice.Pace.cs.)
            Timed timing = _timing;
            TimeMark(timing?.From);
            Ask(told);
            TimeMark(timing?.To);
            GpuTime.Close(_context, "light by lattices: asking anew");
            Relight(!taken);
            GpuTime.Close(_context, "light by lattices: lit by the sky of now");

            TellReaders(told);
            stage.SetShaderResource(BlocksSlot, null);
            stage.SetShaderResource(LandSlot, null);
            stage.SetConstantBuffer(NumbersSlot, null);
            stage.SetConstantBuffer(RunSlot, null);
            stage.SetConstantBuffer(DiscsSlot, null);
            using (CommandList commands = _context.FinishCommandList(false))
                Hand(device, commands);
            _handed = true;
        }

        private static void Ready(Device device)
        {
            if (_context != null)
                return;
            _context = new DeviceContext(device);
            for (int part = 1; part <= 6; part++)
                using (ShaderBin.Built built = ShaderBin.Compile(TextOf(part), "main", "cs_5_0"))
                    Parts[part] = new ComputeShader(device, built.Bytecode);
            _numbers = GpuMemory.Made(new Buffer(device, new BufferDescription(Vectors * 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "LightLattice.numbers");
            _run = GpuMemory.Made(new Buffer(device, new BufferDescription(64, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "LightLattice.run");
            _discs = GpuMemory.Made(new Buffer(device, new BufferDescription(Discs.Length * 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "LightLattice.discs");
            Array.Clear(Discs, 0, Discs.Length);
            _context.UpdateSubresource(Discs, _discs);
            _sky = GpuMemory.Made(new Buffer(device, new BufferDescription(SkyList * 16, ResourceUsage.Default, BindFlags.ShaderResource | BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16)), "LightLattice.sky");
            _skyNumbers = GpuMemory.Made(new Buffer(device, new BufferDescription(SkyList * 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "LightLattice.skyNumbers");
            _skyView = new ShaderResourceView(device, _sky);
            _skyTo = new UnorderedAccessView(device, _sky);
        }

        private static void Make(Field made)
        {
            made.Points = GpuMemory.Made(new Buffer(_device, new BufferDescription(made.Count * Words * 4, ResourceUsage.Default, BindFlags.ShaderResource | BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferAllowRawViews, 0)), "LightLattice.Points");
            made.PointsView = new ShaderResourceView(_device, made.Points, new ShaderResourceViewDescription
            {
                Format = Format.R32_Typeless, Dimension = SharpDX.Direct3D.ShaderResourceViewDimension.ExtendedBuffer,
                BufferEx = new ShaderResourceViewDescription.ExtendedBufferResource { ElementCount = made.Count * Words, Flags = ShaderResourceViewExtendedBufferFlags.Raw },
            });
            made.PointsTo = new UnorderedAccessView(_device, made.Points, new UnorderedAccessViewDescription
            {
                Format = Format.R32_Typeless, Dimension = UnorderedAccessViewDimension.Buffer,
                Buffer = new UnorderedAccessViewDescription.BufferResource { ElementCount = made.Count * Words, Flags = UnorderedAccessViewBufferFlags.Raw },
            });
            _context.ClearUnorderedAccessView(made.PointsTo, new SharpDX.Mathematics.Interop.RawInt4(0, 0, 0, 0));
        }

        private static void Let(Field field)
        {
            if (field == null)
                return;
            try { field.PointsView?.Dispose(); } catch { }
            try { field.PointsTo?.Dispose(); } catch { }
            try { field.Points?.Dispose(); } catch { }
            field.Z = -1;
        }

        // Room for every lattice in the two pictures: one that has its place keeps it.
        private static void Room()
        {
            int wide = _room.X, high = _room.Y, deep = 0;
            var all = new List<Field>();
            foreach (Own own in Owns)
                foreach (Field field in own.Of)
                    if (field != null)
                        all.Add(field);
            List<Field> taken = all.FindAll(f => f.Z >= 0);
            taken.Sort((a, b) => a.Z.CompareTo(b.Z));
            foreach (Field field in all)
            {
                wide = Math.Max(wide, field.Many.X);
                high = Math.Max(high, field.Many.Y);
                if (field.Z >= 0)
                    continue;
                int at = 0;
                foreach (Field other in taken)
                {
                    if (other.Z - at >= field.Many.Z)
                        break;
                    at = other.Z + other.Many.Z;
                }

                field.Z = at;
                field.Unlinked = true;
                taken.Add(field);
                taken.Sort((a, b) => a.Z.CompareTo(b.Z));
            }

            foreach (Field field in all)
                deep = Math.Max(deep, field.Z + field.Many.Z);
            if (deep == 0 || _lit != null && wide <= _room.X && high <= _room.Y && deep <= _room.Z)
                return;
            if (deep > 2048 || wide * 6 > 2048 || high > 2048)
                throw new InvalidOperationException("the lattices do not fit in one picture: " + wide + " x " + high + " x " + deep);
            var room = new Vector3I(wide, high, Math.Min(Math.Max(deep, _room.Z) + 31 & ~31, 2048));
            Texture3D lit = Picture(room.X * 6, room.Y, room.Z, Format.R11G11B10_Float), clear = Picture(room.X, room.Y, room.Z, Format.R8_UInt), open = Picture(room.X, room.Y, room.Z, Format.R32_UInt);
            if (_clear != null)
            {
                _context.CopySubresourceRegion(_clear, 0, null, clear, 0, 0, 0, 0);
                _context.CopySubresourceRegion(_open, 0, null, open, 0, 0, 0, 0);
            }

            LetPictures();
            foreach (Field field in all)
                field.Unlit = true;
            _lit = lit;
            _clear = clear;
            _litView = new ShaderResourceView(_device, lit);
            _litTo = new UnorderedAccessView(_device, lit);
            _clearView = new ShaderResourceView(_device, clear);
            _clearTo = new UnorderedAccessView(_device, clear);
            _open = open;
            _openView = new ShaderResourceView(_device, open);
            _openTo = new UnorderedAccessView(_device, open);
            _room = room;
        }

        private static Texture3D Picture(int x, int y, int z, Format format, bool into = true)
        {
            return GpuMemory.Made(new Texture3D(_device, new Texture3DDescription
            {
                Width = x, Height = y, Depth = z, MipLevels = 1, Format = format, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | (into ? BindFlags.UnorderedAccess : BindFlags.None),
            }), "LightLattice.Picture");
        }

        private static void SendBlocks(Told told)
        {
            Send(told.Blocks, ref _sent, ref _blocks, ref _bright, ref _blocksView, ref _brightView);
            Send(told.Land?.Parts, ref _sentLand, ref _land3, ref _landBright, ref _landNow, ref _landBrightView);
        }

        private static unsafe void Send(FallShadow.Blocks b, ref FallShadow.Blocks sent, ref Texture3D parts, ref Texture3D bright, ref ShaderResourceView partsView, ref ShaderResourceView brightView)
        {
            if (b?.Light == null || ReferenceEquals(b, sent))
                return;
            Texture3DDescription had = parts?.Description ?? default;
            if (parts == null || had.Width != b.X || had.Height != b.Y || had.Depth != b.Z)
            {
                foreach (IDisposable one in new IDisposable[] { partsView, brightView, parts, bright })
                    try { one?.Dispose(); } catch { }
                parts = Picture(b.X, b.Y, b.Z, Format.R32G32B32A32_UInt, false);
                bright = Picture(b.X, b.Y, b.Z, Format.R8G8B8A8_UNorm, false);
                partsView = new ShaderResourceView(_device, parts);
                brightView = new ShaderResourceView(_device, bright);
            }

            fixed (ulong* cells = b.Light)
                _device.ImmediateContext.UpdateSubresource(new SharpDX.DataBox((IntPtr)cells, b.X * 16, b.X * b.Y * 16), parts, 0);
            fixed (uint* colours = b.Bright)
                _device.ImmediateContext.UpdateSubresource(new SharpDX.DataBox((IntPtr)colours, b.X * 4, b.X * b.Y * 4), bright, 0);
            sent = b;
        }

        // ---- the numbers both sides go by -----------------------------------------------------------------------------

        private static void Lay(Told told)
        {
            Array.Clear(Numbers, 0, Numbers.Length);
            _showFrame++;
            Numbers[1] = new Vector4(told.Sun, 0f);
            Numbers[2] = new Vector4(told.Up, told.Horizon);
            Numbers[3] = new Vector4(told.Beam, told.ShadeDepth);
            Numbers[4] = new Vector4(told.Ground, told.SkyBright);
            Numbers[5] = new Vector4(1f / Math.Max(_room.X * 6, 1), 1f / Math.Max(_room.Y, 1), 1f / Math.Max(_room.Z, 1), _room.X);
            Numbers[MoreAt] = new Vector4(told.Strength, told.MirrorWater, told.MirrorDull, told.Bare ? 1f : 0f);
            for (int n = 0; n < Grids; n++)
            {
                Own own = Now[n];
                if (own == null)
                    continue;
                MatrixD to = MatrixD.CreateTranslation(n == Land ? told.Camera : told.CameraThen) * InvOf(told, n);
                Numbers[RowsAt + n * 3] = new Vector4((float)to.M11, (float)to.M21, (float)to.M31, (float)to.M41);
                Numbers[RowsAt + n * 3 + 1] = new Vector4((float)to.M12, (float)to.M22, (float)to.M32, (float)to.M42);
                Numbers[RowsAt + n * 3 + 2] = new Vector4((float)to.M13, (float)to.M23, (float)to.M33, (float)to.M43);
                Numbers[LowAt + n] = new Vector4((float)((own.Min.X - 0.5) * own.Size), (float)((own.Min.Y - 0.5) * own.Size), (float)((own.Min.Z - 0.5) * own.Size), 1f);
                Numbers[CellsAt + n] = new Vector4(own.Dims.X, own.Dims.Y, own.Dims.Z, n == Land ? 0 : told.Grids[n].AtX);
                Numbers[SizeAt + n] = new Vector4((float)(own.Size / 4.0), (float)own.Size, own.Rests ? 1f : 0f, own.Near);
                for (int l = 0; l < 2; l++)
                {
                    Field field = own.Of[l];
                    if (field == null)
                        continue;
                    int f = n * 2 + l;
                    double first = field.Off - own.Size * 0.5;
                    Numbers[FromAt + f] = new Vector4((float)(field.First.X * (double)field.Step + first), (float)(field.First.Y * (double)field.Step + first), (float)(field.First.Z * (double)field.Step + first), field.Step);
                    Numbers[ManyAt + f] = new Vector4(field.Many.X, field.Many.Y, field.Many.Z, field.Goes || n == Land ? 8f : 2f);
                    Numbers[PlaceAt + f] = new Vector4(0f, 0f, field.Z, field.Ready * field.Ready * (3f - 2f * field.Ready) * Shown(told, n));
                    Numbers[WrapAt + f] = new Vector4(Wrapped(field.First.X, field.Many.X), Wrapped(field.First.Y, field.Many.Y), Wrapped(field.First.Z, field.Many.Z), 0f);
                }
            }

            // The order they are asked in: of what rests the fine ones first, then the wide ones; then what is under way, by which the rest is multiplied.
            var order = new uint[16];
            int count = 0;
            for (int l = 0; l < 2; l++)
                for (int n = 0; n < Grids; n++)
                    if (Now[n] != null && Now[n].Rests && Now[n].Of[l] != null && Now[n].Of[l].Ready > 0f && Shown(told, n) > 0f)
                        order[count++] = (uint)(n * 2 + l);
            int rests = count;
            for (int n = 0; n < Grids; n++)
                for (int l = 0; l < 2; l++)
                    if (Now[n] != null && !Now[n].Rests && Now[n].Of[l] != null && Now[n].Of[l].Ready > 0f && Shown(told, n) > 0f)
                        order[count++] = (uint)(n * 2 + l) + 256u;
            // (What spares the shader going through the list where it has nothing to find: how many of them rest, in the fifteenth place, which is no lattice's; and
            // how far from the camera the farthest corner of any of them lies, with a little over so that rounding never leaves a surface out that is in one.)
            order[14] = (uint)rests;
            // (And in the sixteenth, for one pixel in how many the game's lighting is to have this light worked out: LightFew.cs.)
            order[15] = FewTold = LightFew.Few;
            for (int k = 0; k < count; k++)
                Numbers[WrapAt + k].W = order[k];
            double reach = 0.0;
            for (int k = 0; k < count; k++)
            {
                int f = (int)(order[k] & 255u), n = f / 2;
                Vector4 from = Numbers[FromAt + f], many = Numbers[ManyAt + f];
                var at = new Vector3D(Numbers[RowsAt + n * 3].W, Numbers[RowsAt + n * 3 + 1].W, Numbers[RowsAt + n * 3 + 2].W);
                for (int corner = 0; corner < 8; corner++)
                {
                    var far = new Vector3D(from.X + ((corner & 1) != 0 ? (many.X - 1.0) * from.W : 0.0), from.Y + ((corner & 2) != 0 ? (many.Y - 1.0) * from.W : 0.0), from.Z + ((corner & 4) != 0 ? (many.Z - 1.0) * from.W : 0.0));
                    reach = Math.Max(reach, (far - at).Length());
                }
            }

            Numbers[TurnAt] = new Vector4(0f, 0f, 0f, count > 0 ? (float)(reach * 1.001 + 0.05) : 0f);
            for (int k = 0; k < 4; k++)
                Numbers[OrderAt + k] = new Vector4(Bits(order[k * 4]), Bits(order[k * 4 + 1]), Bits(order[k * 4 + 2]), Bits(order[k * 4 + 3]));
            Numbers[HeadAt] = new Vector4(1f, told.Amount, told.Floor, count);
            Doubts(told, Numbers, DoubtAt);
        }

        /// <summary>For the check: one lattice as the shaders are told of it now (false: not in use), and how far the list reaches.</summary>
        internal static bool LatticeNow(int f, out Vector4 from, out Vector4 many, out float ready, out Vector4[] rows)
        {
            from = Numbers[FromAt + f];
            many = Numbers[ManyAt + f];
            ready = Numbers[PlaceAt + f].W;
            rows = new[] { Numbers[RowsAt + f / 2 * 3], Numbers[RowsAt + f / 2 * 3 + 1], Numbers[RowsAt + f / 2 * 3 + 2] };
            return many.X > 0f;
        }

        internal static float ReachNow => Numbers[TurnAt].W;

        /// <summary>For the check: in how many lattices what LLClear says of the blocks is not gone by somewhere this frame (Doubts).</summary>
        internal static int DoubtedNow
        {
            get
            {
                int count = 0;
                for (int f = 0; f < Fields; f++)
                    count += Numbers[DoubtAt + f * 2 + 1].X > Numbers[DoubtAt + f * 2].X ? 1 : 0;
                return count;
            }
        }

        private static int Wrapped(int at, int many) => (at % many + many) % many;
        private static unsafe float Bits(uint v) => *(float*)&v;

        // ---- the card's work --------------------------------------------------------------------------------------------

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct Job
        {
            public int Field, First, Count, Sweep, LowX, LowY, LowZ, Mix, ManyX, ManyY, ManyZ, Rays;
            public float LagX, LagY, LagZ, LagW;
        }

        // How far the camera has gone since the grids were placed, this frame: what LLClear says of the land in a grid's cubes is worked out without it (LL_PART 4, LLOtherIn).
        private static Vector3 _lagOn;

        private static void Tell(int f, in Asked ask, Field of, int first, int count, int sweep)
        {
            Vector3I low = ask.Low - of.First;
            var job = new Job
            {
                Field = f, First = first, Count = count, Sweep = sweep, LowX = low.X, LowY = low.Y, LowZ = low.Z, Mix = !ask.Again ? 0 : ask.Mix > 0f ? (int)(1000f * ask.Mix) : ask.Anew ? 1000 / Math.Max(ask.Sweep, 1) : (int)(1000f / (2f + 0.6f * ask.Sweep)),
                ManyX = ask.Size.X, ManyY = ask.Size.Y, ManyZ = ask.Size.Z, Rays = Rays, LagX = _lagOn.X, LagY = _lagOn.Y, LagZ = _lagOn.Z,
            };
            _context.UpdateSubresource(ref job, _run);
        }

        // How much of an allowance is held back in a frame the cloud maps have announced as heavy: half before a fine square's domes, a quarter where a
        // half-drawn one or the second fine square follows. Ask holds back so much of the time for work that can wait, and owes none of it to a later
        // frame: what waits is done at its own pace anyway. (`carry`: from when it was owed. Ask gives nought.)
        internal static int Reserve(int budget, int carry, CloudMaps.Load load)
        {
            if (carry != 0) return 0;
            if (load == CloudMaps.Load.Fine || load == CloudMaps.Load.Second) return budget / 2;
            if (load == CloudMaps.Load.Split || load == CloudMaps.Load.FineBeforeSecond) return budget / 4;
            return 0;
        }

        internal static bool MayWait(bool settled, bool linking, int sweep, bool begun) =>
            !linking && (settled || (begun && sweep > 0));

        // Points ask, the ones that matter most first, until this frame's share of the work is done.
        private static void Ask(Told told)
        {
            CommonShaderStage stage = _context.ComputeShader;
            stage.SetShaderResource(1, _brightView);
            stage.SetShaderResource(2, _landBrightView);

            // What has just come in at a side, and what has been given a place in the pictures where another lay, is first said to be not known.
            for (int f = 0; f < Fields; f++)
            {
                Field field = Now[f / 2]?.Of[f % 2];
                if (field == null)
                    continue;
                bool all = field.Unlinked;
                for (int n = 0; n < field.Asks.Count; n++)
                {
                    Asked ask = field.Asks[n];
                    if (ask.Sweep >= 0)
                        continue;
                    Sweep(f, field, ask, 0, ask.Count, 99);
                    if (!all)
                        Link(f, field, ask, 0, ask.Size.Z + 1);
                    Spent[f] += ask.Count / 64 + (all ? 0 : (ask.Size.Z + 1) * ask.Size.X * ask.Size.Y / 8) + 64;
                    ask.Sweep = 0;
                    field.Asks[n] = ask;
                }

                if (all)
                    Link(f, field, new Asked { Low = field.First, Size = field.Many }, 0, field.Many.Z + 1);
                field.Unlinked = false;
            }

            // What cannot wait (MayWait: points that know nothing, what lies between them, lattices not ready) has the whole count of points and goes first. What can
            // wait has a share of the card's time of its own, by what a point of each lattice is found to cost (LightLattice.Pace.cs), and less of it in a frame the
            // cloud maps have announced as heavy. Nothing is owed to a later frame.
            int left = told.Budget, spent = 0, waited = 0;
            // (A look at what is said of the blocks alone, Relink, has a count of its own: it takes nothing from the points, which ask as they would without it.)
            int keepLeft = told.Budget;
            bool limited = told.WaitMs > 0f;
            float waitMs = told.WaitMs * (1f - Reserve(1024, 0, told.CloudWork) / 1024f), allowed = waitMs, costly = 0f;
            // (So many points of it whatever they cost: it must come to an end, and the card must go on being asked what it costs.)
            int waitLeast = told.Budget / 32;
            while (left > 0)
            {
                Field best = null;
                int bestF = 0, bestN = 0;
                float least = float.MaxValue;
                for (int f = 0; f < Fields; f++)
                {
                    Field field = Now[f / 2]?.Of[f % 2];
                    for (int n = 0; field != null && n < field.Asks.Count; n++)
                    {
                        // (The wide lattice of a grid a little before its fine one: it has few points and stands in for it. The nearest grid before the others, but not by more than two goes.)
                        Asked one = field.Asks[n];
                        if (one.Keeps && keepLeft <= 0)
                            continue;
                        bool wait = MayWait(one.Settled, one.Linking, one.Anew ? one.Sweep - 1 : one.Sweep, field.Begun);
                        if (wait && limited && waitMs <= 0f && waitLeast <= 0)
                            continue;
                        // (And what only follows the sun when nothing else waits.)
                        float key = (wait ? 1000f : 0f) + (one.Settled ? 20f : 0f) + one.Sweep + f / 2 * 0.3f + (f % 2 == 0 ? 0.2f : 0f) + (one.Linking ? 0.4f : 0f);
                        if (key >= least)
                            continue;
                        least = key;
                        best = field;
                        bestF = f;
                        bestN = n;
                    }
                }

                if (best == null)
                    break;
                Asked ask = best.Asks[bestN];
                bool waits = least >= 1000f && limited;
                int available = left;
                float cost = 0f;
                if (waits)
                {
                    cost = costly = CostOf(best, bestF);
                    available = Pace.Points(Math.Max(waitMs, 0f), cost, Math.Max(waitLeast, 0), left);
                }

                if (ask.Linking)
                {
                    // (Looking at what lies between the points costs about an eighth of asking them.)
                    int slice = ask.Size.X * ask.Size.Y, slices = Math.Min(Math.Max((ask.Keeps ? keepLeft : left) * 8 / slice, 1), ask.Size.Z + 1 - ask.At);
                    if (slices > 0)
                    {
                        Link(bestF, best, ask, ask.At, slices);
                        int took = slices * slice / 8 + 64;
                        if (ask.Keeps)
                            keepLeft -= took;
                        else
                            left -= took;
                        spent += took;
                        Spent[bestF] += took;
                    }
                    ask.At += slices;
                    if (ask.At > ask.Size.Z)
                    {
                        ask.Linking = false;
                        ask.At = 0;
                        ask.Sweep++;
                    }
                }
                else
                {
                    // (Again: never the go that is without what is thrown on, and not the lines of the last time.)
                    int count = Math.Min(Math.Max(available, 64) + 63 & ~63, ask.Count - ask.At);
                    if (count > 0)
                    {
                        Sweep(bestF, best, ask, ask.At, count, ask.Again ? 100 + best.Turns % 1000 : ask.Sweep);
                        int took = count + 64;
                        left -= took;
                        spent += took;
                        Spent[bestF] += took;
                        if (waits)
                        {
                            waited += took;
                            waitMs -= took * cost;
                            waitLeast -= took;
                        }
                    }
                    ask.At += count;
                    if (ask.At >= ask.Count)
                    {
                        ask.At = 0;
                        best.Turns++;
                        if (ask.Sweep == 0 && !ask.Settled)
                            ask.Linking = true;
                        else
                            ask.Sweep++;
                    }
                }

                // (Begun: every point has had two goes. A lattice that goes along with the camera may be clipped while it is being asked for the first time; what is left
                // of its first ask and the sides that came in still cover it all, so it is begun once none of those is short of two goes.)
                if (ask.Sweep >= 2 && (ask.Size == best.Many || ask.Founding && !Founding(best, bestN)))
                    best.Begun = true;
                if (ask.Sweep >= ask.Last && !ask.Again && !ask.Settled && ask.Size == best.Many && bestF / 2 != Land)
                {
                    ask.Last = FinestSweeps;
                    ask.Settled = true;
                }

                if (ask.Sweep >= ask.Last)
                    best.Asks.RemoveAt(bestN);
                else
                    best.Asks[bestN] = ask;
            }

            stage.SetShaderResource(1, null);
            stage.SetShaderResource(2, null);
            _asksLeft = 0;
            for (int f = 0; f < Fields; f++)
            {
                Field field = Now[f / 2]?.Of[f % 2];
                for (int n = 0; field != null && n < field.Asks.Count; n++)
                    _asksLeft += field.Asks[n].Count * (field.Asks[n].Last - field.Asks[n].Sweep) - (field.Asks[n].Linking ? 0 : field.Asks[n].At);
            }
            LastSpent = spent;
            LastWaited = waited;
            if (PerfTrace.On)
            {
                // (Nothing is put off and repaid any more: those two stay nought, for the reports that read them.)
                PerfTrace.Put("light_schedule", "cloud_load,budget,repaid,deferred,spent,queued", (int)told.CloudWork, told.Budget, 0, 0, spent, _asksLeft);
                PerfTrace.Put("light_pace", "wait_ms,waited,first,point_cost_ms_per_million,answer_ms,answered", allowed, waited, spent - waited, costly * 1e6f, _answer, Answered ? 1 : 0);
            }
        }

        private static void TimeMark(Query at)
        {
            if (at == null || _timing == null)
                return;
            try
            {
                _context.End(at);
            }
            catch (Exception ex)
            {
                TimeRefused(ex);
            }
        }

        // Whether any other of the asks that first cover a lattice is short of two goes.
        private static bool Founding(Field field, int except)
        {
            for (int n = 0; n < field.Asks.Count; n++)
                if (n != except && field.Asks[n].Founding && field.Asks[n].Sweep < 2)
                    return true;
            return false;
        }

        /// <summary>For the check: the lattices in use that are not begun yet, by grid and kind; empty when all are.</summary>
        internal static string Unbegun()
        {
            var said = new System.Text.StringBuilder();
            for (int f = 0; f < Fields; f++)
            {
                Field field = Now[f / 2]?.Of[f % 2];
                if (field != null && !field.Begun)
                    said.Append(f / 2 == Land ? "land" : "grid " + Now[f / 2].Id).Append(f % 2 == 0 ? " fine" : " wide").Append(" (").Append(field.Asks.Count).Append(" asks); ");
            }

            return said.ToString();
        }

        /// <summary>For the check: how many points all the lattices in use have, and how many have been asked since everything was let go (each go of a point counts).</summary>
        internal static long PointsInUse
        {
            get
            {
                long all = 0;
                foreach (Own own in Owns)
                    foreach (Field one in own.Of)
                        all += one?.Count ?? 0;
                return all;
            }
        }

        internal static long PointsAsked;

        private static void Sweep(int f, Field field, in Asked ask, int first, int count, int sweep)
        {
            if (sweep != 99)
                PointsAsked += count;
            // (What has come or gone beside a point shows as soon as the point knows of it, however seldom the sky is taken.)
            field.Unlit |= ask.Anew;
            // (In the first two goes the mean of the goes is begun; see the shader for how a later one is added.)
            for (int done = 0; done < count; done += 65536)
            {
                int part = Math.Min(count - done, 65536);
                Tell(f, ask, field, first + done, part, sweep);
                _context.ComputeShader.SetShaderResource(0, Now[f / 2].Of[1 - f % 2]?.PointsView);
                _context.ComputeShader.SetUnorderedAccessView(0, field.PointsTo);
                _context.ComputeShader.Set(Parts[3]);
                _context.Dispatch((part + 63) / 64, 1, 1);
            }

            _context.ComputeShader.SetUnorderedAccessView(0, null);
            _context.ComputeShader.SetShaderResource(0, null);
        }

        // What lies between the points of a box, from the point before it on (that one's eight reach into it).
        private static void Link(int f, Field field, in Asked ask, int fromZ, int slices)
        {
            field.Unlit |= !ask.Keeps;
            Asked box = ask;
            box.Low = ask.Low - 1 + new Vector3I(0, 0, fromZ);
            box.Size = new Vector3I(ask.Size.X + 1, ask.Size.Y + 1, slices);
            Tell(f, box, field, 0, 0, ask.Keeps ? 1 : 0);
            if (ask.Keeps)
            {
                // (Only what is said of the blocks is written anew. The rest is kept as it stands: read from a copy, since a picture of bytes cannot be read where it is written.)
                if (_clearHad == null)
                {
                    _clearHad = Picture(_room.X, _room.Y, _room.Z, Format.R8_UInt, false);
                    _clearHadView = new ShaderResourceView(_device, _clearHad);
                }

                _context.CopyResource(_clear, _clearHad);
                _context.ComputeShader.SetShaderResource(3, _clearHadView);
            }

            _context.ComputeShader.SetShaderResource(0, field.PointsView);
            _context.ComputeShader.SetUnorderedAccessView(0, _clearTo);
            _context.ComputeShader.SetUnorderedAccessView(1, _openTo);
            _context.ComputeShader.Set(Parts[4]);
            _context.Dispatch((box.Size.X + 3) / 4, (box.Size.Y + 3) / 4, (box.Size.Z + 3) / 4);
            _context.ComputeShader.SetUnorderedAccessView(0, null);
            _context.ComputeShader.SetUnorderedAccessView(1, null);
            _context.ComputeShader.SetShaderResource(0, null);
            _context.ComputeShader.SetShaderResource(3, null);
        }

        // Every lattice that is in use, lit by the sky and the sun of this frame. `only`: those that cannot wait until the sky is next taken.
        private static void Relight(bool only)
        {
            if (_litTo == null)
                return;
            _context.ComputeShader.SetShaderResource(1, _skyView);
            _context.ComputeShader.SetUnorderedAccessView(0, _litTo);
            _context.ComputeShader.Set(Parts[5]);
            for (int f = 0; f < Fields; f++)
            {
                Field field = Now[f / 2]?.Of[f % 2];
                if (field == null || field.Ready <= 0f)
                    continue;
                if (only && !field.Unlit && field.LitFirst == field.First && field.LitZ == field.Z)
                    continue;
                LitBetween += only ? 1 : 0;
                field.Unlit = false;
                field.LitFirst = field.First;
                field.LitZ = field.Z;
                var job = new Job { Field = f, LagX = _bounce.X, LagY = _bounce.Y };
                _context.UpdateSubresource(ref job, _run);
                _context.ComputeShader.SetShaderResource(0, field.PointsView);
                _context.Dispatch((field.Many.X + 7) / 8, (field.Many.Y + 7) / 8, (field.Many.Z + 3) / 4);
            }

            _context.ComputeShader.SetUnorderedAccessView(0, null);
            _context.ComputeShader.SetShaderResource(0, null);
            _context.ComputeShader.SetShaderResource(1, null);
        }

        // What one lattice knows put into another of the same step (a grid that has grown). The numbers of the go stand for other things here, see the shader.
        private static void CopyOver(Field from, Field to)
        {
            Vector3I by = to.First - from.First;
            var job = new Job
            {
                Field = from.Many.X, First = from.Many.Y, Count = from.Many.Z, Sweep = to.Many.X, LowX = by.X, LowY = by.Y, LowZ = by.Z, Mix = to.Many.Y,
                ManyX = Wrapped(from.First.X, from.Many.X) | Wrapped(to.First.X, to.Many.X) << 16, ManyY = Wrapped(from.First.Y, from.Many.Y) | Wrapped(to.First.Y, to.Many.Y) << 16,
                ManyZ = Wrapped(from.First.Z, from.Many.Z) | Wrapped(to.First.Z, to.Many.Z) << 16, Rays = to.Many.Z,
            };
            _context.UpdateSubresource(ref job, _run);
            _context.ComputeShader.SetConstantBuffer(RunSlot, _run);
            _context.ComputeShader.SetShaderResource(0, from.PointsView);
            _context.ComputeShader.SetUnorderedAccessView(0, to.PointsTo);
            _context.ComputeShader.Set(Parts[6]);
            _context.Dispatch((to.Many.X + 3) / 4, (to.Many.Y + 3) / 4, (to.Many.Z + 3) / 4);
            _context.ComputeShader.SetUnorderedAccessView(0, null);
            _context.ComputeShader.SetShaderResource(0, null);
        }

        // ---- handed to the game's lighting ------------------------------------------------------------------------------

        /// <summary>Puts this frame's light where the game's lighting looks for it, or empties the slots. Any context, any thread.</summary>
        public static void Bind(CommonShaderStage stage, bool empty = false)
        {
            bool on = _handed && _litView != null && !empty;
            stage.SetConstantBuffer(NumbersSlot, on ? _numbers : null);
            stage.SetShaderResource(LitSlot, on ? _litView : null);
            stage.SetShaderResource(ClearSlot, on ? _clearView : null);
            stage.SetShaderResource(BlocksSlot, on ? _blocksView : null);
            stage.SetShaderResource(LandSlot, on ? _landNow : null);
            stage.SetShaderResource(SkySlot, on ? _skyView : null);
        }

        /// <summary>What this plugin's own reading asks besides, or empties those slots. After Bind.</summary>
        internal static void BindLean(CommonShaderStage stage, bool empty = false)
        {
            bool on = _handed && _litView != null && !empty;
            stage.SetConstantBuffer(SkyNumbersSlot, on ? _skyNumbers : null);
            stage.SetShaderResource(OpenSlot, on ? _openView : null);
        }

        /// <summary>For the report: how many bytes on the card are there for the open parts of the cubes alone.</summary>
        internal static long OpenBytes => (long)_room.X * _room.Y * _room.Z * 4;

        /// <summary>For one pixel in how many the shaders have been told that the lattices are asked (LightFew.Few, as the frame began).</summary>
        internal static uint FewTold;

        /// <summary>Whether this frame's light is there to be bound.</summary>
        internal static bool Handed => _handed && _litView != null;

        /// <summary>The light from all round is the old one again from the next frame on; what is known is kept.</summary>
        internal static void Hold()
        {
            _handed = false;
        }

        private static void LetPictures()
        {
            foreach (IDisposable one in new IDisposable[] { _litView, _litTo, _clearView, _clearTo, _openView, _openTo, _lit, _clear, _open, _clearHadView, _clearHad })
                try { one?.Dispose(); } catch { }
            _clearHadView = null;
            _clearHad = null;
            _litView = _clearView = _openView = null;
            _litTo = _clearTo = _openTo = null;
            _lit = _clear = _open = null;
        }

        private static void LetBlocks()
        {
            foreach (IDisposable one in new IDisposable[] { _blocksView, _brightView, _blocks, _bright, _landNow, _landBrightView, _land3, _landBright })
                try { one?.Dispose(); } catch { }
            _blocksView = _brightView = _landNow = _landBrightView = null;
            _blocks = _bright = _land3 = _landBright = null;
            _sent = _sentLand = null;
        }

        /// <summary>Everything of it on the card, and all that is known. (Begun again from nothing with the next frame that wants it.)</summary>
        public static void Release()
        {
            _handed = false;
            LightFew.Release();
            LetClocks();
            _timing = null;
            _clockRefused = false;
            _unanswered = Pace.Stale;
            _answer = -1f;
            Array.Clear(KindCost, 0, KindCost.Length);
            LastSpent = LastWaited = 0;
            foreach (Own own in Owns)
                foreach (Field field in own.Of)
                    Let(field);
            Owns.Clear();
            _land = null;
            Array.Clear(Now, 0, Now.Length);
            LetPictures();
            LetBlocks();
            _room = Vector3I.Zero;
            foreach (IDisposable one in new IDisposable[] { _skyView, _skyTo, _sky, _skyNumbers, _numbers, _run, _discs, _context })
                try { one?.Dispose(); } catch { }
            _skyView = null;
            _skyTo = null;
            _sky = _skyNumbers = _numbers = _run = _discs = null;
            _context = null;
            for (int n = 0; n < Parts.Length; n++)
            {
                try { Parts[n]?.Dispose(); } catch { }
                Parts[n] = null;
            }

            _device = null;
            _asksLeft = 0;
            PointsAsked = 0;
            ForgetSky();
        }
    }
}
