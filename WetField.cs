using System;
using System.Collections.Generic;
using System.Diagnostics;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// How much of the rain of the last minutes has landed at each place of the air about the blocks of the grids near the camera: what the wet on walls, decks and roofs, and the puddles, go by
    /// (Shaders\WetField.hlsl, FallKeptHere in Shaders\FallLeft.hlsl).
    ///
    /// A surface used to ask, in every frame, whether anything stands in the way of the fall along one single line: wet or dry, by whole texels of six tenths of a metre. A wall that the rain all but runs
    /// along has the shade of every ledge drawn out over many metres of it, and a gust that turns the rain by a degree or two moves that shade by metres: hard-edged tongues that slid over the walls
    /// for as long as the wind was gusty, and on floors the same edges, with the puddles in them. But what is wet is the sum of what has landed. So the answers are summed: fifteen ways are
    /// asked one after another, round the mean fall as gusts and drops of all sizes spread it, and always the same ones; and a number to each place goes a little way at a time towards how many
    /// of them got there, the quicker when it is to get wetter. While the weather stays as it is nothing changes at all, and a change of it is a slow wetting here and a slower drying there.
    ///
    /// No line is gone along through the blocks. A place asks the maps of the fall, as the surfaces did; this has maps of its own, one to a grid, drawn anew for each way. A round (the
    /// maps, then every place once) is spread over the frames of half a second. With nothing falling it all stands as it is and costs nothing.
    ///
    /// A grid for which there is no room, or which has only just come, has none of this, and its surfaces ask the maps as before.
    /// </summary>
    internal static class WetField
    {
        internal const int Slot = 127;                  // (FallLeft.hlsl, FallKeptShares)
        private const int Table = 122, Depth = 123, Pages = 124;

        private const float WetsIn = 45f, DriesIn = 135f;       // seconds in which a place goes two thirds of the way to being wetter, and drier
        private const float Round = 0.5f;               // seconds to a round
        private const int Haste = 8;                    // a grid that has just come has all the ways once, each so many times as fast; until then its surfaces ask the maps
        internal const int Ways = 15;                   // the ways of the fall that are gone through, one to a round (FIELD_WAYS)
        private const int MostNow = 400 * 1024;         // places in a frame, at the most
        internal static int Limit = 24 * 1024 * 1024;   // bytes for all of it, and for one grid (not constants: a check makes them small)
        internal static int Each = 16 * 1024 * 1024;
        private const int TexelsEach = 1536 * 1024, Texels = 3 * 1024 * 1024;       // of the maps: for one grid with four to a cell, and for all together
        private const double ForgetAfter = 20.0;        // seconds after which one that is gone is forgotten

        /// <summary>For the checks: surfaces ask the maps as they did before there was this.</summary>
        internal static bool Off;

        private sealed class Region
        {
            public long Id;
            public Vector3I Min, Dims;
            public int Parts;               // places to a cell each way
            public int At, Row, Layer, Bytes;       // (the numbers, and as many bytes again after them for the counts)
            public int Rounds;
            public int Next;                // the next layer to do in this round,
            public bool In;                 // and whether it is in this round yet
            public bool Rough;              // its own map is too large to be drawn as fine as this needs: it has none of this, and its surfaces ask the maps
            public double SeenAt;
            public int Layers => (Dims.Z + 2) * Parts;
        }

        private static readonly List<Region> Regions = new List<Region>();
        private static readonly Region[] Of = new Region[RainStops.Most];
        private static readonly RainDirections.Page[] Cells = new RainDirections.Page[RainStops.Most];
        private static readonly Vector4[] Rows = new Vector4[6 * RainStops.Most];
        private static readonly long[] RoundIds = new long[RainStops.Most];
        private static readonly Vector3I[] RoundMin = new Vector3I[RainStops.Most], RoundDims = new Vector3I[RainStops.Most];
        private static readonly int[][] RoundCells = new int[RainStops.Most][];
        private static int _roundCount = -1, _way, _map;
        private static float _roundTook;
        private static double _clock, _raining, _roundBegan;
        private static long _last;
        private static bool _failed, _again;

        private static Buffer _kept, _atlas, _table, _drawJob, _job, _move;
        private static ShaderResourceView _keptRead, _depthRead, _tableRead;
        private static UnorderedAccessView _keptWrite, _depthWrite;
        private static ComputeShader _clearMap, _drawMap, _field, _moves;
        private static int _keptBytes, _atlasTexels;

        internal static void Shaders(List<string[]> wanted)
        {
            string text = ShaderText.Get("WetField.hlsl");
            wanted.Add(new[] { text, "CSWetField", "cs_5_0" });
            wanted.Add(new[] { text, "CSWetMove", "cs_5_0" });
        }

        /// <summary>Bytes on the card, and how many grids have a place in it.</summary>
        internal static long Bytes => (long)_keptBytes + 8L * _atlasTexels;
        internal static int Count => Regions.Count;
        /// <summary>For the checks: the numbers themselves, and how and where one grid has its own.</summary>
        internal static Buffer Kept => _kept;
        internal static int PartsOf(long id) => Find(id)?.Parts ?? 0;
        internal static int AtOf(long id) => Find(id)?.At ?? 0;

        // ---- what the surfaces are told ------------------------------------------------------------------------------

        /// <summary>For each grid of the frame where its numbers are, or nought (RainDirections.hlsl, fallKept).</summary>
        internal static void Lay(FallShadow.State state, int count, Vector4[] into, int at)
        {
            for (int e = 0; e < count && !Off && !_failed; e++)
            {
                ref FallShadow.Grid g = ref state.Grids[e];
                Region one = Find(g.Id);
                if (one != null && one.Rounds >= Ways && one.Min == g.Min && one.Dims == g.Dims)
                    into[at + e] = new Vector4(one.At, one.Parts, one.Row, (g.Min.X + 128 & 255) | (g.Min.Y + 128 & 255) << 8 | (g.Min.Z + 128 & 255) << 16);
            }
        }

        internal static void Bind(CommonShaderStage stage)
        {
            stage.SetShaderResource(Slot, _keptRead);
        }

        private static Region Find(long id)
        {
            foreach (Region one in Regions)
                if (one.Id == id)
                    return one;
            return null;
        }

        // ---- frame by frame -------------------------------------------------------------------------------------------

        /// <summary>Once a frame, before the surfaces are told of the maps (RainDirections.Frame). Drawing thread. If it fails the surfaces ask the maps, as before.</summary>
        internal static void Frame(Device device, FallShadow.State state, int count)
        {
            if (_failed || Off)
                return;
            long now = Stopwatch.GetTimestamp();
            float seconds = _last == 0 ? 0f : (float)Math.Min((now - _last) / (double)Stopwatch.Frequency, 0.1);
            _last = now;
            try
            {
                Step(device, state, count, seconds, FallShadow.FallsNow, FallShadow.Fallen);
            }
            catch (Exception ex)
            {
                Release();
                _failed = true;
                Plugin.Log("What has been rained on is not summed over time any more: the wet on blocks goes by the rain of the moment. " + ex);
            }
        }

        /// <summary>So many seconds on. `fallen`: for how long it has been falling.</summary>
        internal static void Step(Device device, FallShadow.State state, int count, float seconds, bool falls, float fallen)
        {
            DeviceContext context = device.ImmediateContext;
            _clock += seconds;
            if (falls)
                _raining += seconds;
            Regions.RemoveAll(one => _clock - one.SeenAt > ForgetAfter);
            bool young = false;
            for (int e = 0; e < count; e++)
            {
                Of[e] = Settle(device, ref state.Grids[e]);
                young |= Of[e] != null && Of[e].Rounds < Ways && !Of[e].Rough && !state.Grids[e].Surveying;
            }
            if (Regions.Count == 0 || !falls && !young)
                return;

            GpuTime.Open(context);
            var stage = context.ComputeShader;
            try
            {
                Prepare(device);
                FallShadow.Bind(stage);
                if (!Same(state, count))
                    Begin(device, state, count, fallen);

                // The maps of this way first, all of them by the sixth part of a round.
                float share = Math.Min(1f, seconds / Round * (young ? Haste : 1));
                int maps = Math.Max(1, (int)Math.Ceiling(6f * share * count));
                for (; maps > 0 && _map < count; maps--, _map++)
                    Draw(context, _map);
                if (_map < count)
                    return;

                long all = 0;
                for (int e = 0; e < count; e++)
                    if (Of[e] != null && !Of[e].Rough && !state.Grids[e].Surveying)
                        all += Of[e].Bytes;
                long quota = Math.Min((long)(all * share * 1.25f) + 1, MostNow);
                stage.SetShaderResource(Table, _tableRead);
                stage.SetShaderResource(Depth, _depthRead);
                stage.SetUnorderedAccessView(0, _keptWrite);
                stage.Set(_field);
                bool done = true;
                for (int e = 0; e < count; e++)
                {
                    Region one = Of[e];
                    if (one == null || one.Rough || state.Grids[e].Surveying || one.Next >= one.Layers)
                        continue;
                    if (quota <= 0)
                    {
                        done = false;
                        break;
                    }
                    int layers = (int)Math.Min(Math.Max(1, quota / one.Layer), one.Layers - one.Next);
                    Ask(context, state, count, e, one, layers, fallen);
                    quota -= (long)layers * one.Layer;
                    one.Next += layers;
                    done &= one.Next >= one.Layers;
                }
                if (!done)
                    return;
                foreach (Region one in Regions)
                {
                    one.Rounds += one.In && !one.Rough && one.Next >= one.Layers ? 1 : 0;
                    one.In = false;
                }
                _way = (_way + 1) % Ways;
                _roundCount = -1;
            }
            finally
            {
                stage.SetUnorderedAccessView(0, null);
                stage.SetShaderResource(Pages, null);
                stage.SetShaderResource(Table, null);
                stage.SetShaderResource(Depth, null);
                stage.SetConstantBuffer(0, null);
                stage.Set(null);
                FallShadow.Unbind(stage);
                GpuTime.Close(context, "wet, summed");
            }
        }

        // Whether the round that is under way is of these very grids.
        private static bool Same(FallShadow.State state, int count)
        {
            if (_roundCount != count)
                return false;
            for (int e = 0; e < count; e++)
            {
                ref FallShadow.Grid g = ref state.Grids[e];
                if (RoundIds[e] != g.Id || RoundMin[e] != g.Min || RoundDims[e] != g.Dims || !ReferenceEquals(RoundCells[e], g.Occupied))
                    return false;
            }
            return true;
        }

        /// <summary>One of the ways of the fall, about the mean of it. All of them lie evenly in a round about that, longer along the wind: gusts lean the rain more and less over, and that goes with how
        /// strong they are; that no two drops are of one size does the same, and the eddies swing it a little to each side.</summary>
        internal static Vector3 Way(int n, Vector3 mean, Vector3 up, float gusts)
        {
            float down = Math.Max(-Vector3.Dot(mean, up), 0.05f);
            Vector3 level = mean + up * down;
            float lean = level.Length() / down;
            Vector3 along = lean > 1e-3f ? level / (lean * down) : Vector3.CalculatePerpendicularVector(up), across = Vector3.Cross(up, along);
            int turned = (n & 1) << 3 | (n & 2) << 1 | (n & 4) >> 1 | (n & 8) >> 3;
            double far = Math.Sqrt((turned + 0.5) / 16.0), angle = n * 2.399963;
            return mean + along * (down * (0.10f + 0.30f * Math.Min(gusts, 1.5f) * lean) * (float)(far * Math.Cos(angle))) + across * (down * (0.10f + 0.12f * lean) * (float)(far * Math.Sin(angle)));
        }

        // A new round: the way of it, and where the map of each grid lies.
        private static void Begin(Device device, FallShadow.State state, int count, float fallen)
        {
            bool again = _roundCount >= 0 || _again;
            _again = false;
            Vector3 up = -Vector3.Normalize(state.Goes[FallShadow.Straight]);
            Vector3 goes = Way(_way, state.Goes[FallShadow.Lasting], up, Gusts.Strength);
            Array.Clear(Rows, 0, Rows.Length);
            int start = 0;
            for (int e = 0; e < count; e++)
            {
                ref FallShadow.Grid g = ref state.Grids[e];
                RoundIds[e] = g.Id;
                RoundMin[e] = g.Min;
                RoundDims[e] = g.Dims;
                RoundCells[e] = g.Occupied;
                Vector3 back = (Vector3)Vector3D.TransformNormal(g.Slowly - goes, g.WorldInv);
                if (back.LengthSquared() < 1e-8f)
                    back = (Vector3)Vector3D.TransformNormal(up, g.WorldInv);
                int next = RainDirections.Project(Rows, 6 * e, g.Dims, back, 4, start, out _);
                if (next - start > TexelsEach || next > Texels)
                    next = RainDirections.Project(Rows, 6 * e, g.Dims, back, 1, start, out _);
                if (next > Texels)
                {
                    // (Nothing is known of what it keeps off then. It keeps off nothing else's rain, and its own surfaces ask the maps.)
                    Rows[6 * e] = Rows[6 * e + 1] = default(Vector4);
                    next = start;
                }
                start = next;
                if (Of[e] != null)
                {
                    // (Begun again halfway, it goes on where it was: no place is counted twice.)
                    Of[e].Next = again && Of[e].In ? Of[e].Next : 0;
                    Of[e].In = true;
                    Of[e].Rough = Rows[6 * e].Y != 4f;
                    Of[e].Rounds = Of[e].Rough ? 0 : Of[e].Rounds;
                }
                RainDirections.Page page = Cells[e] ?? (Cells[e] = new RainDirections.Page());
                if (!ReferenceEquals(page.Cells, g.Occupied))
                    page.Upload(device, g.Occupied);
            }
            if (start > _atlasTexels)
            {
                _depthRead?.Dispose();
                _depthWrite?.Dispose();
                _atlas?.Dispose();
                _atlasTexels = 65536;
                while (_atlasTexels < start) _atlasTexels *= 2;
                _atlas = GpuMemory.Made(new Buffer(device, _atlasTexels * 8, ResourceUsage.Default, BindFlags.ShaderResource | BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 8), "WetField.maps");
                _depthRead = new ShaderResourceView(device, _atlas);
                _depthWrite = new UnorderedAccessView(device, _atlas);
            }
            device.ImmediateContext.UpdateSubresource(Rows, _table);
            _roundCount = count;
            _map = 0;
            // (How long it has rained since the last round began: so far does this one go.)
            _roundTook = (float)Math.Min(_raining - _roundBegan, 10.0) + (again ? _roundTook : 0f);
            _roundBegan = _raining;
        }

        // The map of one grid for the way of this round (RainProject.hlsl).
        private static void Draw(DeviceContext context, int e)
        {
            Vector4 tile = Rows[6 * e], wind = Rows[6 * e + 1];
            if (tile.X == 0f)
                return;
            var stage = context.ComputeShader;
            RainDirections.Page page = Cells[e];
            int length = page.Cells.Length, groups = tile.Y == 1 ? (length + 63) / 64 : length, across = Math.Min(groups, 65535);
            var job = new Vector4I(e, 0, length, across);
            context.UpdateSubresource(ref job, _drawJob);
            stage.SetShaderResource(Depth, null);
            stage.SetShaderResource(Table, _tableRead);
            stage.SetUnorderedAccessView(0, _depthWrite);
            stage.SetConstantBuffer(0, _drawJob);
            stage.Set(_clearMap);
            context.Dispatch(((int)tile.W + 7) / 8, ((int)wind.W + 7) / 8, 1);
            if (groups > 0)
            {
                stage.SetShaderResource(Pages, page.Read);
                stage.Set(_drawMap);
                context.Dispatch(across, (groups + across - 1) / across, 1);
            }
            stage.SetUnorderedAccessView(0, null);
        }

        private static readonly Vector4[] Job = new Vector4[3 * RainStops.Most + 3 + 4];

        // Some layers of one grid's places.
        private static unsafe void Ask(DeviceContext context, FallShadow.State state, int count, int e, Region one, int layers, float fallen)
        {
            ref FallShadow.Grid g = ref state.Grids[e];
            MatrixD world = MatrixD.CreateScale(g.Size);
            world.Translation = ((Vector3D)g.Min - 0.5) * g.Size;
            world *= MatrixD.Invert(g.WorldInv);
            for (int k = 0; k < count; k++)
            {
                ref FallShadow.Grid other = ref state.Grids[k];
                MatrixD to = world * other.WorldInv;
                double by = 1.0 / other.Size;
                Job[3 * k] = new Vector4((float)(to.M11 * by), (float)(to.M21 * by), (float)(to.M31 * by), (float)(to.M41 * by + 0.5 - other.Min.X));
                Job[3 * k + 1] = new Vector4((float)(to.M12 * by), (float)(to.M22 * by), (float)(to.M32 * by), (float)(to.M42 * by + 0.5 - other.Min.Y));
                Job[3 * k + 2] = new Vector4((float)(to.M13 * by), (float)(to.M23 * by), (float)(to.M33 * by), (float)(to.M43 * by + 0.5 - other.Min.Z));
            }
            const int Place = 3 * RainStops.Most;
            Job[Place] = new Vector4((float)world.M11, (float)world.M21, (float)world.M31, (float)(world.M41 - state.CameraThen.X));
            Job[Place + 1] = new Vector4((float)world.M12, (float)world.M22, (float)world.M32, (float)(world.M42 - state.CameraThen.Y));
            Job[Place + 2] = new Vector4((float)world.M13, (float)world.M23, (float)world.M33, (float)(world.M43 - state.CameraThen.Z));

            float wets = 1f - (float)Math.Exp(-_roundTook / FallShadow.SlowBy(WetsIn, fallen)), dries = 1f - (float)Math.Exp(-_roundTook / FallShadow.SlowBy(DriesIn, fallen));
            fixed (Vector4* rows = Job)
            {
                uint* whole = (uint*)(rows + Place + 3);
                whole[0] = (uint)e; whole[1] = (uint)one.Parts; whole[2] = (uint)one.At; whole[3] = (uint)count;
                whole[4] = (uint)one.Row; whole[5] = (uint)one.Layer; whole[6] = (uint)one.Next; whole[7] = (uint)(one.Rounds + 1);
                Job[Place + 5] = new Vector4(wets, dries, 0f, 0f);
                whole[12] = (uint)one.Bytes; whole[13] = (uint)(one.Rounds % Ways); whole[14] = (uint)_way; whole[15] = one.Rounds < Ways ? 1u : 0u;
                context.UpdateSubresource(new SharpDX.DataBox((IntPtr)rows), _job, 0);
            }
            context.ComputeShader.SetConstantBuffer(0, _job);
            context.Dispatch((one.Row / 4 + 7) / 8, (one.Layer / one.Row + 7) / 8, layers);
        }

        // ---- where each grid's numbers lie -----------------------------------------------------------------------------

        private static Region Settle(Device device, ref FallShadow.Grid g)
        {
            Region had = Find(g.Id);
            if (had != null)
            {
                had.SeenAt = _clock;
                if (had.Min == g.Min && had.Dims == g.Dims)
                    return had;
            }
            if (had == null && g.Surveying)
                return null;

            // (Four places to a cell, as fine as it is known what is solid; two to one that is too large for that. Not one: half a block from a thin wall it would read what lands on the other side.)
            Region made = null;
            for (int parts = had?.Parts ?? 4; parts > 1 && made == null; parts /= 2)
            {
                made = Room(device, g, parts);
                // (What one that is gone still holds makes way before this one is kept any coarser: it would stay so for as long as it is about.)
                if (made == null && Regions.RemoveAll(one => _clock - one.SeenAt > 1.0) > 0)
                    made = Room(device, g, parts);
            }
            if (had != null)
            {
                if (made != null && made.Parts == had.Parts)
                    Move(device, had, made);
                Regions.Remove(had);
            }
            if (made != null)
                Regions.Add(made);
            return made;
        }

        private static Region Room(Device device, in FallShadow.Grid g, int parts)
        {
            long row = (g.Dims.X + 2L) * parts + 3 & ~3L, layer = row * ((g.Dims.Y + 2L) * parts), bytes = layer * ((g.Dims.Z + 2L) * parts);
            if (2 * bytes > Math.Min(Each, Limit))
                return null;
            // The first gap that it fits in.
            Regions.Sort((a, b) => a.At.CompareTo(b.At));
            long at = 0;
            foreach (Region one in Regions)
            {
                if (one.At - at >= 2 * bytes)
                    break;
                at = one.At + 2L * one.Bytes;
            }
            if (at + 2 * bytes > Limit)
                return null;
            if (at + 2 * bytes > _keptBytes)
                Grow(device, (int)(at + 2 * bytes));
            return new Region { Id = g.Id, Min = g.Min, Dims = g.Dims, Parts = parts, At = (int)at, Row = (int)row, Layer = (int)layer, Bytes = (int)bytes, SeenAt = _clock };
        }

        private static void Grow(Device device, int bytes)
        {
            int had = _keptBytes, to = 1024 * 1024;
            while (to < bytes) to *= 2;
            to = Math.Max(Math.Min(to, Limit & ~3), bytes);
            var made = GpuMemory.Made(new Buffer(device, to, ResourceUsage.Default, BindFlags.ShaderResource | BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "WetField.kept");
            var read = new ShaderResourceView(device, made, new ShaderResourceViewDescription { Format = Format.R8_UNorm, Dimension = SharpDX.Direct3D.ShaderResourceViewDimension.Buffer, Buffer = new ShaderResourceViewDescription.BufferResource { FirstElement = 0, ElementCount = to } });
            var write = new UnorderedAccessView(device, made, new UnorderedAccessViewDescription { Format = Format.R32_UInt, Dimension = UnorderedAccessViewDimension.Buffer, Buffer = new UnorderedAccessViewDescription.BufferResource { FirstElement = 0, ElementCount = to / 4 } });
            if (_kept != null)
                device.ImmediateContext.CopySubresourceRegion(_kept, 0, new ResourceRegion(0, 0, 0, had, 1, 1), made, 0, 0, 0, 0);
            _keptRead?.Dispose();
            _keptWrite?.Dispose();
            _kept?.Dispose();
            _kept = made;
            _keptRead = read;
            _keptWrite = write;
            _keptBytes = to;
        }

        // The numbers of a grid whose box has changed, brought over to its new place.
        private static unsafe void Move(Device device, Region from, Region to)
        {
            Prepare(device);
            DeviceContext context = device.ImmediateContext;
            var stage = context.ComputeShader;
            to.Rounds = from.Rounds;
            _again = _again || _roundCount >= 0;
            _roundCount = -1;
            int* rows = stackalloc int[16];
            Vector3I by = (to.Min - from.Min) * to.Parts, had = (from.Dims + 2) * from.Parts, has = (to.Dims + 2) * to.Parts;
            rows[1] = from.Row; rows[2] = from.Layer; rows[3] = 0;
            rows[4] = had.X; rows[5] = had.Y; rows[6] = had.Z; rows[7] = 0;
            rows[8] = by.X; rows[9] = by.Y; rows[10] = by.Z; rows[11] = 0;
            rows[12] = has.X; rows[13] = has.Y; rows[14] = has.Z; rows[15] = 0;
            stage.SetConstantBuffer(0, _job);
            stage.SetConstantBuffer(1, _move);
            stage.SetUnorderedAccessView(0, _keptWrite);
            stage.Set(_moves);
            // (The numbers, and then the counts.)
            for (int half = 0; half < 2; half++)
            {
                rows[0] = from.At + half * from.Bytes;
                context.UpdateSubresource(new SharpDX.DataBox((IntPtr)rows), _move, 0);
                Array.Clear(Job, 0, Job.Length);
                fixed (Vector4* job = Job)
                {
                    uint* whole = (uint*)(job + 3 * RainStops.Most + 3);
                    whole[1] = (uint)to.Parts; whole[2] = (uint)(to.At + half * to.Bytes); whole[4] = (uint)to.Row; whole[5] = (uint)to.Layer;
                    context.UpdateSubresource(new SharpDX.DataBox((IntPtr)job), _job, 0);
                }
                context.Dispatch((to.Row / 4 + 7) / 8, (to.Layer / to.Row + 7) / 8, to.Layers);
            }
            stage.SetUnorderedAccessView(0, null);
            stage.SetConstantBuffer(1, null);
            stage.SetConstantBuffer(0, null);
            stage.Set(null);
        }

        private static ComputeShader Compile(Device device, string text, string name)
        {
            using (ShaderBin.Built code = ShaderBin.Compile(ShaderText.Get(text), name, "cs_5_0"))
                return new ComputeShader(device, code.Bytecode);
        }

        private static void Prepare(Device device)
        {
            if (_field != null)
                return;
            Buffer Made(int bytes, bool table, string name) => GpuMemory.Made(new Buffer(device, bytes, ResourceUsage.Default, table ? BindFlags.ShaderResource : BindFlags.ConstantBuffer, CpuAccessFlags.None, table ? ResourceOptionFlags.BufferStructured : ResourceOptionFlags.None, table ? 16 : 0), name);
            _clearMap = Compile(device, "RainProject.hlsl", "CSClearProjection");
            _drawMap = Compile(device, "RainProject.hlsl", "CSProjectRain");
            _moves = Compile(device, "WetField.hlsl", "CSWetMove");
            _table = Made(Rows.Length * 16, true, "WetField.table");
            _tableRead = new ShaderResourceView(device, _table);
            _drawJob = Made(16, false, "WetField.draw");
            _job = Made(Job.Length * 16, false, "WetField.job");
            _move = Made(64, false, "WetField.move");
            _field = Compile(device, "WetField.hlsl", "CSWetField");
        }

        internal static void Release()
        {
            Regions.Clear();
            Array.Clear(Of, 0, Of.Length);
            Array.Clear(RoundCells, 0, RoundCells.Length);
            foreach (RainDirections.Page page in Cells) page?.Dispose();
            foreach (IDisposable one in new IDisposable[] { _keptRead, _depthRead, _tableRead, _keptWrite, _depthWrite, _kept, _atlas, _table, _drawJob, _job, _move, _clearMap, _drawMap, _field, _moves })
                one?.Dispose();
            _keptRead = _depthRead = _tableRead = null;
            _keptWrite = _depthWrite = null;
            _kept = _atlas = _table = _drawJob = _job = _move = null;
            _clearMap = _drawMap = _field = _moves = null;
            _keptBytes = _atlasTexels = 0;
            _roundCount = -1;
            _map = _way = 0;
            _last = 0;
            _failed = _again = false;
        }
    }
}
