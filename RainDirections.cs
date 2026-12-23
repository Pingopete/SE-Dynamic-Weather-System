using System;
using SharpDX.Direct3D11;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // Orthographic depth in a sheared, grid-local
    // frame compresses every air column to one upstream depth. Cache the
    // directions actually used, including changes to a ship's relative wind.
    internal static class RainDirections
    {
        internal const int Selector = 16;
        // What the surfaces are told in a frame that wanted the maps and cannot have them (WS_SHELTER_TEST, Shaders\FallLeft.hlsl): no line is gone along
        // through the blocks for that, ever. Dry wherever the maps of the rooms have a roof or what is kept of a grid cannot prove the way clear. Only a
        // comparison that somebody asked for (a number without Selector to begin with) still has the old lines.
        internal const int Safe = 32;
        private const int Table = 122, Depth = 123, Pages = 124;
        // What a surface reads of the lasting maps (Shaders\RainDirections.hlsl, FallSeen): its own constants, nine vectors a grid.
        internal const int SeenSlot = 9, SeenEach = 9;
        internal static int Limit = 8 * 1024 * 1024;       // (not a constant: the check makes it small, to see what is kept when a layout does not fit)
        private static readonly Vector4[] Rows = new Vector4[6 * RainStops.Most];
        private static readonly Vector4[] Sent = new Vector4[Rows.Length];
        // The surface's rows follow the camera and every ship under way, frame by frame. They are sent by themselves and are no part
        // of Rows and Sent: a map is drawn again only when its own direction or its blocks change.
        // (After them a vector a grid: where it is kept how much of the rain of the last minutes has landed about its blocks, WetField.)
        private static readonly Vector4[] Seen = new Vector4[(SeenEach + 1) * RainStops.Most];
        // Whose map lies where Sent says, slot by slot: the grid, its box and the very list of cells it was drawn from. A map is only ever
        // kept for the grid it was drawn of, as it was then, whatever slot that grid has come to since.
        private static readonly long[] BakedId = new long[RainStops.Most];
        private static readonly int[][] BakedCells = new int[RainStops.Most][];
        private static readonly Vector3I[] BakedDims = new Vector3I[RainStops.Most], BakedMin = new Vector3I[RainStops.Most];
        private static bool _tableKept;         // the table on the card is one that Keep put together, not what Sent says
        private static readonly Page[] Grids = new Page[RainStops.Most];
        private static readonly bool[] Dirty = new bool[RainStops.Most * 2];
        private static Buffer _table, _atlas, _job, _seenRows;
        private static ShaderResourceView _description, _depth;
        private static UnorderedAccessView _write;
        private static ComputeShader _clear, _draw;
        private static int _capacity;
        private static bool _failed;
        private static FallShadow.State _seen;
        internal static bool Ready { get; private set; }
        internal static void Observe(FallShadow.State state)
        {
            Ready = false;
            _seen = state;
        }

        internal sealed class Page : IDisposable
        {
            internal int[] Cells;
            internal ShaderResourceView Read;
            private Buffer _list;

            internal unsafe void Upload(Device device, int[] cells)
            {
                Dispose();
                Cells = cells;
                if (cells.Length == 0) return;
                fixed (int* data = cells)
                    _list = GpuMemory.Made(new Buffer(device, (IntPtr)data, new BufferDescription(
                        4 * cells.Length, ResourceUsage.Immutable, BindFlags.ShaderResource, CpuAccessFlags.None,
                        ResourceOptionFlags.BufferStructured, 4)), "RainDirections.occupied");
                Read = new ShaderResourceView(device, _list);
            }
            public void Dispose()
            {
                Read?.Dispose();
                _list?.Dispose();
                Read = null;
                _list = null;
                Cells = null;
            }
        }

        private static ComputeShader Compile(Device device, string name)
        {
            using (var code = ShaderBin.Compile(ShaderText.Get("RainProject.hlsl"), name, "cs_5_0"))
                return new ComputeShader(device, code.Bytecode);
        }

        private static void Prepare(Device device, int size)
        {
            if (_clear == null)
            {
                _clear = Compile(device, "CSClearProjection");
                _draw = Compile(device, "CSProjectRain");
                _job = GpuMemory.Made(new Buffer(device, 16, ResourceUsage.Default, BindFlags.ConstantBuffer,
                    CpuAccessFlags.None, ResourceOptionFlags.None, 0), "RainDirections.job");
                _table = GpuMemory.Made(new Buffer(device, Rows.Length * 16, ResourceUsage.Default, BindFlags.ShaderResource,
                    CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16), "RainDirections.table");
                _description = new ShaderResourceView(device, _table);
                _seenRows = GpuMemory.Made(new Buffer(device, Seen.Length * 16, ResourceUsage.Default, BindFlags.ConstantBuffer,
                    CpuAccessFlags.None, ResourceOptionFlags.None, 0), "RainDirections.seen");
            }
            if (size <= _capacity) return;
            _depth?.Dispose();
            _write?.Dispose();
            _atlas?.Dispose();
            _capacity = 4096;
            while (_capacity < size) _capacity *= 2;
            _atlas = GpuMemory.Made(new Buffer(device, _capacity * 8, ResourceUsage.Default,
                BindFlags.ShaderResource | BindFlags.UnorderedAccess, CpuAccessFlags.None,
                ResourceOptionFlags.BufferStructured, 8), "RainDirections.depth");
            _depth = new ShaderResourceView(device, _atlas);
            _write = new UnorderedAccessView(device, _atlas);
            Array.Clear(Sent, 0, Sent.Length);
            Array.Clear(BakedCells, 0, BakedCells.Length);
        }

        // The major axis always points upstream. Quantization moves the shadow
        // by at most 1/16 of a sample over the entire depth of the box.
        private static int Project(int slot, Vector3I dims, Vector3 up, int scale, int start)
        {
            int next = Project(Rows, slot, dims, up, scale, start, out long reserve);
            return reserve <= Limit / (2 * RainStops.Most) ? start + (int)reserve : next;
        }

        // The two rows of one map, put into `rows`, and the first texel after it. `reserve`: the room it could want for any wind.
        internal static int Project(Vector4[] rows, int slot, Vector3I dims, Vector3 up, int scale, int start, out long reserve)
        {
            Vector3 a = Vector3.Abs(up);
            int z = a.X > a.Y && a.X > a.Z ? 0 : a.Y > a.Z ? 1 : 2;
            int x = (z + 1) % 3, y = (z + 2) % 3;
            float major = z == 0 ? up.X : z == 1 ? up.Y : up.Z;
            float size = Math.Max(1e-6f, Math.Abs(major));
            int depth = dims[z] * scale;
            float steps = depth * 8;
            float sx = (float)Math.Round((x == 0 ? up.X : x == 1 ? up.Y : up.Z) / size * steps) / steps;
            float sy = (float)Math.Round((y == 0 ? up.X : y == 1 ? up.Y : up.Z) / size * steps) / steps;
            int w = dims[x] * scale + 2 + (int)Math.Ceiling(depth * Math.Abs(sx));
            int h = dims[y] * scale + 2 + (int)Math.Ceiling(depth * Math.Abs(sy));
            rows[slot] = new Vector4(major < 0 ? -z - 1 : z + 1, scale, start, w);
            rows[slot + 1] = new Vector4(sx, sy, depth, h);
            // Reserve enough space for any wind angle on typical grids.
            // Otherwise a one-texel change to the first map's width shifts
            // every later map, forcing unrelated ships to project again.
            int longest = Math.Max(dims.X, Math.Max(dims.Y, dims.Z));
            int width = (dims.X + dims.Y + dims.Z - longest) * scale;
            long side = (long)longest * scale + 2;
            reserve = side * (side + width) + (long)width * width / 4;
            return start + w * h;
        }

        private static int Layout(FallShadow.State state, int count)
        {
            int start = 0;
            Array.Clear(Rows, 0, Rows.Length);
            for (int i = 0; i < count; ++i)
            {
                ref FallShadow.Grid g = ref state.Grids[i];
                int slot = 6 * i;
                Vector3 lasting = (Vector3)Vector3D.TransformNormal(g.Slowly - state.Goes[FallShadow.Lasting], g.WorldInv);
                if (lasting.LengthSquared() < 1e-8f)
                    lasting = (Vector3)Vector3D.TransformNormal(WeatherState.Up, g.WorldInv);
                int next = Project(slot, g.Dims, lasting, g.Mobile || g.Surveying ? 1 : 4, start);
                if (next - start > Limit / RainStops.Most)
                    next = Project(slot, g.Dims, lasting, 1, start);
                start = next;
                if (g.Mobile || g.Surveying)
                {
                    Vector3 now = (Vector3)Vector3D.TransformNormal(g.Velocity - state.Goes[FallShadow.Falling], g.WorldInv);
                    start = Project(slot + 2, g.Dims, now, 1, start);
                }
                Rows[slot + 4] = new Vector4(g.CoverMin, g.Guard ? 1f : 0f);
                Rows[slot + 5] = new Vector4(g.CoverMax, 0);
            }
            return start;
        }

        // A place in the lasting map of one grid, as three rows over a place in its cells (texel along, texel across, depth), and the
        // same over a place counted from the camera. It is what FallAxes, the turned depth and FallProjectUV come to, in one step.
        private static void LaySeen(FallShadow.State state, int count)
        {
            Array.Clear(Seen, 0, Seen.Length);
            WetField.Lay(state, count, Seen, SeenEach * RainStops.Most);
            var d = new double[4];
            var u = new double[4];
            var v = new double[4];
            for (int i = 0; i < count; ++i)
            {
                ref FallShadow.Grid g = ref state.Grids[i];
                int at = SeenEach * i;
                Vector4 tile = Rows[6 * i], wind = Rows[6 * i + 1];
                Seen[at + 7] = Rows[6 * i + 4];
                Seen[at + 8] = Rows[6 * i + 5];
                // (A grid with no map has only its cover: a map of no size is never read.)
                int z = (int)Math.Abs(tile.X) - 1;
                if (z < 0 || z > 2) continue;
                int x = (z + 1) % 3, y = (z + 2) % 3;
                double scale = tile.Y, depth = wind.Z;
                bool turned = tile.X < 0;
                Array.Clear(d, 0, 4);
                Array.Clear(u, 0, 4);
                Array.Clear(v, 0, 4);
                d[z] = turned ? -scale : scale;
                d[3] = turned ? depth : 0;
                u[x] = scale;
                v[y] = scale;
                for (int k = 0; k < 4; ++k)
                {
                    u[k] -= wind.X * d[k];
                    v[k] -= wind.Y * d[k];
                }
                u[3] += Math.Max(wind.X, 0f) * depth + 1;
                v[3] += Math.Max(wind.Y, 0f) * depth + 1;

                // (The rows from a place to a cell, as FallShadow.LayGrid has them.)
                MatrixD to = MatrixD.CreateTranslation(state.CameraThen) * g.WorldInv;
                double size = g.Size;
                Vector4D cx = new Vector4D(to.M11 / size, to.M21 / size, to.M31 / size, to.M41 / size + 0.5 - g.Min.X);
                Vector4D cy = new Vector4D(to.M12 / size, to.M22 / size, to.M32 / size, to.M42 / size + 0.5 - g.Min.Y);
                Vector4D cz = new Vector4D(to.M13 / size, to.M23 / size, to.M33 / size, to.M43 / size + 0.5 - g.Min.Z);
                Seen[at] = Through(u, cx, cy, cz);
                Seen[at + 1] = Through(v, cx, cy, cz);
                Seen[at + 2] = Through(d, cx, cy, cz);
                Seen[at + 3] = new Vector4((float)u[0], (float)u[1], (float)u[2], (float)u[3]);
                Seen[at + 4] = new Vector4((float)v[0], (float)v[1], (float)v[2], (float)v[3]);
                Seen[at + 5] = new Vector4((float)d[0], (float)d[1], (float)d[2], (float)d[3]);
                Seen[at + 6] = new Vector4(tile.W, wind.W, wind.Z, tile.Z);
            }
        }

        private static Vector4 Through(double[] row, Vector4D x, Vector4D y, Vector4D z)
        {
            Vector4D r = x * row[0] + y * row[1] + z * row[2];
            return new Vector4((float)r.X, (float)r.Y, (float)r.Z, (float)(r.W + row[3]));
        }

        /// <summary>The surface's own rows, for the stage that draws surfaces (and for what asks as a surface does).</summary>
        internal static void BindSeen(CommonShaderStage stage)
        {
            stage.SetConstantBuffer(SeenSlot, _seenRows);
            WetField.Bind(stage);
        }

        internal static void Bind(CommonShaderStage stage)
        {
            if (Ready) BindMaps(stage);
            else Unbind(stage);
        }
        internal static void BindMaps(CommonShaderStage stage)
        {
            stage.SetShaderResource(Table, _description);
            stage.SetShaderResource(Depth, _depth);
        }
        internal static void Unbind(CommonShaderStage stage)
        {
            stage.SetShaderResource(Table, null);
            stage.SetShaderResource(Depth, null);
        }

        // The layout that is wanted does not fit. Each grid that is the very one a map was last drawn of keeps that map, by the wind as it
        // was then; any other has none, and its whole box counts as cover not yet surveyed: dry under it, never a hole. Nothing is drawn.
        private static bool Keep(Device device, FallShadow.State state, int count)
        {
            if (_table == null || _seenRows == null || _depth == null) return false;
            for (int i = 0; i < count; ++i)
            {
                ref FallShadow.Grid g = ref state.Grids[i];
                int from = -1;
                for (int j = 0; j < RainStops.Most && from < 0; ++j)
                    if (BakedCells[j] != null && BakedId[j] == g.Id && ReferenceEquals(BakedCells[j], g.Occupied) &&
                        BakedDims[j] == g.Dims && BakedMin[j] == g.Min && Sent[6 * j].X != 0)
                        from = j;
                Rows[6 * i] = from < 0 ? default(Vector4) : Sent[6 * from];
                Rows[6 * i + 1] = from < 0 ? default(Vector4) : Sent[6 * from + 1];
                Rows[6 * i + 2] = Rows[6 * i + 3] = default(Vector4);
                if (from >= 0) continue;
                // (With whatever of it is not yet surveyed and lies outside its box: one box round both.)
                Vector3 low = Vector3.Zero, high = new Vector3(g.Dims.X, g.Dims.Y, g.Dims.Z);
                if (g.Guard)
                {
                    low = Vector3.Min(low, g.CoverMin);
                    high = Vector3.Max(high, g.CoverMax);
                }
                Rows[6 * i + 4] = new Vector4(low, 1);
                Rows[6 * i + 5] = new Vector4(high, 0);
            }
            LaySeen(state, count);
            var context = device.ImmediateContext;
            context.UpdateSubresource(Seen, _seenRows);
            context.UpdateSubresource(Rows, _table);
            _tableKept = true;
            return true;
        }

        private static void Note(FallShadow.State state, int count)
        {
            for (int e = 0; e < RainStops.Most; ++e)
            {
                BakedCells[e] = e < count ? state.Grids[e].Occupied : null;
                if (e >= count) continue;
                BakedId[e] = state.Grids[e].Id;
                BakedDims[e] = state.Grids[e].Dims;
                BakedMin[e] = state.Grids[e].Min;
            }
        }

        internal static int Bake(Device device, FallShadow.State state, int count)
        {
            int size = Layout(state, count);
            // A long thin grid at a diagonal can exceed the atlas budget.
            // Retry when the layout changes instead of disabling future grids.
            if (size > Limit || size <= 0) return Keep(device, state, count) ? 0 : -1;
            Prepare(device, size);
            LaySeen(state, count);
            device.ImmediateContext.UpdateSubresource(Seen, _seenRows);
            int jobs = 0;
            for (int e = 0; e < count; ++e)
            {
                var page = Grids[e] ?? (Grids[e] = new Page());
                int[] cells = state.Grids[e].Occupied;
                bool changed = cells != page.Cells;
                if (changed) page.Upload(device, cells);
                for (int n = 0; n < 2; n++)
                {
                    int r = e * 6 + n * 2;
                    bool dirty = Rows[r].X != 0 && (changed || Rows[r] != Sent[r] || Rows[r+1] != Sent[r+1]);
                    Dirty[e * 2 + n] = dirty;
                    if (dirty) ++jobs;
                }
            }
            bool update = jobs > 0 || _tableKept;
            for (int r = 0; r < Rows.Length && !update; r++) update = Rows[r] != Sent[r];
            Note(state, count);
            if (!update) return 0;
            var context = device.ImmediateContext;
            context.UpdateSubresource(Rows, _table);
            Array.Copy(Rows, Sent, Rows.Length);
            _tableKept = false;
            if (jobs == 0) return 0;
            var stage = context.ComputeShader;
            GpuTime.Open(context);
            try
            {
                FallShadow.Bind(stage);
                stage.SetShaderResource(Table, _description);
                stage.SetUnorderedAccessView(0, _write);
                stage.SetConstantBuffer(0, _job);
                for (int n = 0; n < 2 * count; ++n)
                {
                    if (!Dirty[n]) continue;
                    int e = n / 2, which = 2 * (n % 2), r = 6 * e + which;
                    var page = Grids[e];
                    int length = page.Cells.Length;
                    int groups = Rows[r].Y == 1 ? (length + 63) / 64 : length;
                    int across = Math.Min(groups, 65535);
                    var job = new Vector4I(e, which, length, across);
                    context.UpdateSubresource(ref job, _job);
                    stage.Set(_clear);
                    context.Dispatch(((int)Rows[r].W + 7) / 8, ((int)Rows[r+1].W + 7) / 8, 1);
                    if (groups == 0) continue;
                    stage.SetShaderResource(Pages, page.Read);
                    stage.Set(_draw);
                    context.Dispatch(across, (groups + across - 1) / across, 1);
                }
            }
            finally
            {
                stage.SetUnorderedAccessView(0, null);
                stage.SetShaderResource(Pages, null);
                stage.SetShaderResource(Table, null);
                stage.SetConstantBuffer(0, null);
                stage.Set(null);
                FallShadow.Unbind(stage);
                GpuTime.Close(context, "rain projection");
            }
            return jobs;
        }

        internal static int Frame(Device device, int trial)
        {
            Ready = false;
            try
            {
                if (_description != null) Unbind(device.ImmediateContext.PixelShader);
                bool trace = PerfTrace.On;
                int count = FallShadow.GridsNow;
                int mobile = 0, coarse = 0, stamp = 17, jobs = 0;
                bool valid = !_failed && _seen != null && count > 0 && count == _seen.Count;
                for (int i = 0; valid && i < count; ++i)
                {
                    ref FallShadow.Grid g = ref _seen.Grids[i];
                    valid = g.Occupied != null;
                    if (!trace) continue;
                    if (g.Mobile) mobile++;
                    if (g.Surveying || g.Guard) coarse++;
                    stamp = unchecked(stamp * 31 + g.Id.GetHashCode() + (g.Occupied?.GetHashCode() ?? 0));
                }
                if (valid && (trial & Selector) != 0)
                {
                    long before = trace ? Perf.Now() : 0;
                    WetField.Frame(device, _seen, count);
                    jobs = Bake(device, _seen, count);
                    if (trace) PerfTrace.Put("cpu", "rain projection", PerfTrace.Ms(Perf.Now() - before));
                    Ready = jobs >= 0;
                    if (!Ready) jobs = 0;
                }
                if (trace) PerfTrace.Put("rain_directions", "active,layout,grids,mobile,pending,projects",
                    Ready ? 1 : 0, stamp, valid ? count : 0, mobile, coarse, jobs);
                return Ready ? trial : Without(trial);
            }
            catch (Exception ex)
            {
                Release();
                _failed = true;
                Plugin.Log("Rain projection disabled: surfaces stay dry wherever a roof or any block may stand over them, and no rays are traced. " + ex);
                return Without(trial);
            }
            finally { _seen = null; }
        }

        // What the surfaces are told when there are no maps: if maps were wanted, that there are none and no lines either.
        private static int Without(int trial)
        {
            return (trial & Selector) != 0 ? (trial & ~Selector) | Safe : trial;
        }

        internal static void Release()
        {
            WetField.Release();
            Ready = _failed = _tableKept = false;
            Array.Clear(BakedCells, 0, BakedCells.Length);
            _seen = null;
            foreach (Page page in Grids) page?.Dispose();
            _description?.Dispose();
            _write?.Dispose();
            _depth?.Dispose();
            _atlas?.Dispose();
            _table?.Dispose();
            _job?.Dispose();
            _seenRows?.Dispose();
            _draw?.Dispose();
            _clear?.Dispose();
            _description = _depth = null;
            _write = null;
            _atlas = _table = _job = _seenRows = null;
            _draw = _clear = null;
            _capacity = 0;
        }
    }
}
