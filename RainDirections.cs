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
        private const int Table = 122, Depth = 123, Pages = 124;
        private const int Limit = 8 * 1024 * 1024;
        private static readonly Vector4[] Rows = new Vector4[6 * RainStops.Most];
        private static readonly Vector4[] Sent = new Vector4[Rows.Length];
        private static readonly Page[] Grids = new Page[RainStops.Most];
        private static readonly bool[] Dirty = new bool[RainStops.Most * 2];
        private static Buffer _table, _atlas, _job;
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

        private sealed class Page : IDisposable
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
        }

        // The major axis always points upstream. Quantization moves the shadow
        // by at most 1/16 of a sample over the entire depth of the box.
        private static int Project(int slot, Vector3I dims, Vector3 up, int scale, int start)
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
            Rows[slot] = new Vector4(major < 0 ? -z - 1 : z + 1, scale, start, w);
            Rows[slot + 1] = new Vector4(sx, sy, depth, h);
            // Reserve enough space for any wind angle on typical grids.
            // Otherwise a one-texel change to the first map's width shifts
            // every later map, forcing unrelated ships to project again.
            int longest = Math.Max(dims.X, Math.Max(dims.Y, dims.Z));
            int width = (dims.X + dims.Y + dims.Z - longest) * scale;
            long side = (long)longest * scale + 2;
            long reserve = side * (side + width) + (long)width * width / 4;
            return start + (reserve <= Limit / (2 * RainStops.Most) ? (int)reserve : w * h);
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

        internal static int Bake(Device device, FallShadow.State state, int count)
        {
            int size = Layout(state, count);
            // A long thin grid at a diagonal can exceed the atlas budget.
            // Retry when the layout changes instead of disabling future grids.
            if (size > Limit || size <= 0) return -1;
            Prepare(device, size);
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
            bool update = jobs > 0;
            for (int r = 0; r < Rows.Length && !update; r++) update = Rows[r] != Sent[r];
            if (!update) return 0;
            var context = device.ImmediateContext;
            context.UpdateSubresource(Rows, _table);
            Array.Copy(Rows, Sent, Rows.Length);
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
                    jobs = Bake(device, _seen, count);
                    if (trace) PerfTrace.Put("cpu", "rain projection", PerfTrace.Ms(Perf.Now() - before));
                    Ready = jobs >= 0;
                    if (!Ready) jobs = 0;
                }
                if (trace) PerfTrace.Put("rain_directions", "active,layout,grids,mobile,pending,projects",
                    Ready ? 1 : 0, stamp, valid ? count : 0, mobile, coarse, jobs);
                return Ready ? trial : trial & ~Selector;
            }
            catch (Exception ex)
            {
                Release();
                _failed = true;
                Plugin.Log("Rain projection disabled, using the original shelter path. " + ex);
                return trial & ~Selector;
            }
            finally { _seen = null; }
        }

        internal static void Release()
        {
            Ready = _failed = false;
            _seen = null;
            foreach (Page page in Grids) page?.Dispose();
            _description?.Dispose();
            _write?.Dispose();
            _depth?.Dispose();
            _atlas?.Dispose();
            _table?.Dispose();
            _job?.Dispose();
            _draw?.Dispose();
            _clear?.Dispose();
            _description = _depth = null;
            _write = null;
            _atlas = _table = _job = null;
            _draw = _clear = null;
            _capacity = 0;
        }
    }
}
