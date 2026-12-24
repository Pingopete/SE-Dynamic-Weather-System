using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using SharpDX.Direct3D11;

namespace WeatherSurfaces
{
    /// <summary>
    /// How long the graphics card spends on each part of what the plugin draws.
    ///
    /// The time the processor spends handing work over (Perf.cs) says nothing of how long the card then
    /// takes over it, and nearly all of the plugin's cost is on the card. So while timing is on
    /// (the test in the game, OneTest.cs), the card is asked the time before and after each part of the plugin's drawing, and
    /// the differences are added up and written to the game log every ten seconds, as milliseconds a
    /// frame.
    ///
    /// Only the plugin's own drawing is timed: its passes are marked where they are handed over. What
    /// the plugin adds to the game's own drawing (the wet surfaces, puddles and drops in the game's
    /// surface shaders, the sky's light in its lighting) is inside the game's passes and is not in these
    /// figures.
    ///
    /// The answers come back some frames after they are asked for, and are never waited for.
    /// </summary>
    internal static class GpuTime
    {
        private const int Marks = 112, Frames = 6;

        private sealed class Frame
        {
            public readonly Query[] At = new Query[Marks];
            // A deferred pass can leave an unanswered query in its slot. Keep the
            // stage boundaries in a separate pool so changing passes cannot move
            // the next frame's sky or shadow boundary onto that same query.
            public readonly Query[] Stages = new Query[20];
            // Optional immediate-context pairs. Never spend the timestamp budget
            // for weather passes or outer stages on individual shadow cascades.
            public readonly Query[] PassQueries = new Query[80];
            public readonly string[] PassNames = new string[40];
            public int PassCount;
            public long PassFrame;
            public readonly Query[] Submitted = new Query[Marks];
            public readonly string[] Name = new string[Marks];
            public readonly long[] Times = new long[Marks], Source = new long[Marks];
            public readonly bool[] Detail = new bool[Marks];
            public readonly bool[] StageOnly = new bool[Marks];
            public readonly string[] Window = new string[Marks];
            public Query Whole;
            public int Count, StageCount;
            public bool Asked;
        }

        // What the card answers for a whole frame: how many of its clock's ticks make a second, and whether the clock jumped
        // in the frame. Sixteen bytes, which is what the card writes. (The library's own description of this answer is not
        // the size the card expects, and asked for with that, the answer was refused every time and no frame was ever read.)
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Size = 16)]
        private struct Span
        {
            public long Frequency;
            public int Disjoint;
            public int Spare;
        }

        private static readonly object Sync = new object();
        private static readonly Frame[] Ring = new Frame[Frames];
        private static readonly Dictionary<string, double> Sums = new Dictionary<string, double>();
        private static readonly List<string> Order = new List<string>();
        private static Device _device;
        private static int _now = -1, _counted;
        private static long _lastReport;
        private static bool _failed;
        private static int _notWhole, _disjoint, _notMark, _empty;      // why frames gave no reading, since the last report
        private static string _notMarkName = "";

        /// <summary>What was being drawn, said with each report: the size of the picture, the settings that set the cost, where the camera is.</summary>
        public static volatile string Note = "";

        private static bool On => (Perf.Enabled || PerfTrace.Timed) && !_failed;

        /// <summary>How many timers the card has been asked for since the plugin was loaded: for the check that counts them.</summary>
        internal static long Asked;

        /// <summary>Once a frame, on the drawing thread, before the plugin's own drawing is handed over.</summary>
        public static void NewFrame(Device device = null)
        {
            if (!On)
            {
                if (_now >= 0) Rest();
                return;
            }

            try
            {
                device = device ?? ShelterFeed.CurrentDevice();
                if (device == null) return;
                lock (Sync)
                {
                    if (!ReferenceEquals(device, _device))
                    {
                        Release();
                        _device = device;
                        for (int f = 0; f < Frames; f++)
                        {
                            Ring[f] = new Frame { Whole = new Query(device, new QueryDescription { Type = QueryType.TimestampDisjoint }) };
                            for (int m = 0; m < Marks; m++)
                                Ring[f].At[m] = new Query(device, new QueryDescription { Type = QueryType.Timestamp });
                            for (int m = 0; m < Ring[f].Stages.Length; m++)
                                Ring[f].Stages[m] = new Query(device, new QueryDescription { Type = QueryType.Timestamp });
                        }

                        _now = -1;
                    }

                    DeviceContext immediate = device.ImmediateContext;
                    if (_now >= 0)
                    {
                        Frame previous = Ring[_now];
                        if (previous.Count > 0 && previous.Window[0] != null)
                            Mark(immediate, null, window: "next frame", source: previous.Source[0]);
                        immediate.End(previous.Whole);
                        Ring[_now].Asked = true;
                    }

                    // The oldest frame's answers, if it was asked and they are all in.
                    int next = (_now + 1) % Frames;
                    Frame old = Ring[next];
                    if (old.Asked)
                        Read(immediate, old);
                    old.Asked = false;
                    old.Count = 0;
                    old.StageCount = 0;
                    old.PassCount = 0;
                    old.PassFrame = PerfTrace.Frame;
                    _now = next;
                    immediate.Begin(old.Whole);
                    Asked++;
                    Boundary(immediate, "frame start");

                    long ticks = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (_lastReport == 0)
                        _lastReport = ticks;
                    if ((ticks - _lastReport) / (double)System.Diagnostics.Stopwatch.Frequency >= 10.0 && _counted == 0)
                    {
                        // (Said, not passed over in silence: for a whole afternoon this wrote nothing at all and gave no reason.)
                        _lastReport = ticks;
                        if (!Perf.Quiet) Plugin.Log("Graphics card time: no frame in the last ten seconds could be read. Frames with nothing marked: " + _empty + "; whose span was not ready: " + _notWhole
                            + "; whose clock had jumped: " + _disjoint + "; with a mark not ready: " + _notMark + (_notMark > 0 ? " (last: " + _notMarkName + ")" : "") + ".");
                        _empty = _notWhole = _disjoint = _notMark = 0;
                    }
                    else if ((ticks - _lastReport) / (double)System.Diagnostics.Stopwatch.Frequency >= 10.0)
                    {
                        _lastReport = ticks;
                        var sb = new StringBuilder();
                        double all = 0.0;
                        foreach (string name in Order)
                        {
                            double ms = Sums[name] / _counted;
                            all += ms;
                            sb.Append("\n    ").Append(ms.ToString("0.00", CultureInfo.InvariantCulture).PadLeft(7)).Append(" ms  ").Append(name);
                        }

                        if (!Perf.Quiet) Plugin.Log("Graphics card time, the plugin's own drawing, a frame (mean of " + _counted + " frames; in all "
                            + all.ToString("0.00", CultureInfo.InvariantCulture) + " ms" + (Note.Length > 0 ? "; " + Note : "") + (_notMark > 0 ? "; not counted, the card gave no answer for it: " + _notMarkName : "") + "):" + sb);
                        _empty = _notWhole = _disjoint = _notMark = 0;
                        Sums.Clear();
                        Order.Clear();
                        _counted = 0;
                    }
                }
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Log("Graphics card timing stopped: " + ex.Message);
            }
        }

        // The first frame without timers: the one still open is closed, and no answer is waited for.
        private static void Rest()
        {
            lock (Sync)
            {
                if (_now < 0) return;
                try { _device?.ImmediateContext.End(Ring[_now].Whole); }
                catch (Exception) { }
                foreach (Frame frame in Ring)
                    if (frame != null) frame.Asked = false;
                _now = -1;
            }
        }

        private static void Read(DeviceContext immediate, Frame frame)
        {
            if (frame.Count == 0)
            {
                _empty++;
                return;
            }

            if (!immediate.GetData(frame.Whole, AsynchronousFlags.DoNotFlush, out Span whole))
            {
                PerfTrace.Put("missing", "GPU span not ready", frame: frame.Source[0]);
                _notWhole++;
                return;
            }

            if (whole.Disjoint != 0 || whole.Frequency <= 0)
            {
                PerfTrace.Put("missing", "GPU clock disjoint", frame: frame.Source[0]);
                _disjoint++;
                return;
            }

            // A mark the card has no answer for only loses the parts on either side of it, not the whole frame. (One part of the
            // drawing is handed to the game by a way the card never answers for: with the whole frame thrown away for it, no
            // frame was ever read.)
            var times = frame.Times;
            for (int m = 0; m < frame.Count; m++)
            {
                if (!immediate.GetData(frame.Submitted[m], AsynchronousFlags.DoNotFlush, out long at))
                {
                    _notMark++;
                    _notMarkName = frame.Window[m] ?? frame.Name[m] ?? (m + 1 < frame.Count ? frame.Name[m + 1] : "a start");
                    PerfTrace.Put("missing", _notMarkName, frame: frame.Source[m]);
                    at = 0;
                }

                times[m] = at;
            }

            // Extra timestamps partition a parent. Preserve the original endpoints for the
            // ten-second totals, even if an intermediate timestamp is missing.
            // Immediate-context boundaries bracket the game's work too. Never add
            // them to plugin totals. Span missing boundaries with the actual
            // endpoint names, leaving the narrower intervals unknown.
            if (PerfTrace.Timed)
            {
                ReadStages(frame, whole.Frequency);
                ReadPasses(immediate, frame, whole.Frequency);
            }
            int boundary = frame.Window[0] == null || times[0] == 0 ? -1 : 0;
            int parent = 0;
            for (int m = 1; m < frame.Count; m++)
            {
                if (frame.Window[m] != null)
                {
                    if (frame.StageOnly[m] || times[m] == 0) continue;
                    if (PerfTrace.Timed && boundary >= 0)
                        Record(frame, boundary, m, whole.Frequency, "window", frame.Window[boundary] + " to " + frame.Window[m]);
                    boundary = m;
                    continue;
                }
                string name = frame.Name[m];
                int begin = parent;
                if (!frame.Detail[m]) parent = m;
                if (name == null) continue;
                if (PerfTrace.On && (frame.Detail[m] || frame.Detail[m - 1]))
                    Record(frame, m - 1, m, whole.Frequency, "detail", frame.Detail[m] ? name : "finish");
                if (frame.Detail[m]) continue;
                if (PerfTrace.On) Record(frame, begin, m, whole.Frequency, "gpu", name);
                if (times[m] == 0 || times[begin] == 0) continue;
                double ms = (times[m] - times[begin]) * 1000.0 / whole.Frequency;
                if (ms < 0.0 || ms > 1000.0)
                    continue;
                if (!Sums.ContainsKey(name))
                {
                    Sums[name] = 0.0;
                    Order.Add(name);
                }

                Sums[name] += ms;
                if (TestTally.On)
                    TestTally.Part(name, ms);
            }

            _counted++;
            if (TestTally.On)
                TestTally.PartFrame();
        }

        /// <summary>The start of a run of the plugin's drawing: the time is asked, and nothing is counted up to here.</summary>
        public static void Open(DeviceContext context)
        {
            if (PerfTrace.Level != PerfTrace.Costs) Mark(context, null);        // (the course that switches parts off goes without: it needs the frame's own points alone)
        }

        /// <summary>The end of a part: the time since the mark before it is counted against `name`.</summary>
        public static void Close(DeviceContext context, string name)
        {
            Diag.Draw.At(name, true);       // (the drawing thread's trail, for the hang recorder: always, timed or not)
            if (PerfTrace.Level != PerfTrace.Costs) Mark(context, name);
        }

        private static void Record(Frame frame, int begin, int end, long frequency, string kind, string name)
        {
            long id = frame.Source[end];
            double ms = (frame.Times[end] - frame.Times[begin]) * 1000.0 / frequency;
            if (frame.Times[begin] == 0 || frame.Times[end] == 0 || frame.Source[begin] != id || ms < 0 || ms > 1000)
                PerfTrace.Put("missing", name, frame: id);
            else
                PerfTrace.Put(kind, name, ms, frame: id);
        }

        internal static void Detail(DeviceContext context, string name)
        {
            if (PerfTrace.On) Mark(context, name, true);
        }

        internal static void Boundary(DeviceContext context, string point)
        {
            if (PerfTrace.Timed) Mark(context, null, window: point);
        }

        // Keep the original windows comparable with older recordings. The deferred
        // lighting markers can arrive before immediate geometry submissions. Pair
        // only adjacent execution endpoints, never inferred or missing samples.
        private static readonly string[] Points = { "frame start", "geometry start", "legacy geometry end",
            "instance geometry end", "decals end", "resolve start", "lighting start", "shadow end",
            "lighting end", "resolve end", "sky start" };
        private static readonly string[] StageNames = { "setup and wait for geometry", "legacy geometry and materials",
            "instanced geometry and materials", "depth and decals", "foliage and occlusion",
            "resolve before lighting", null, "game lighting", "remaining resolve", "after resolve to sky" };
        private static readonly int[] Slots = new int[Points.Length];

        private static void ReadStages(Frame frame, long frequency)
        {
            // Read is serialized by Sync. A repeated point makes its intervals ambiguous.
            for (int i = 0; i < Slots.Length; i++) Slots[i] = -1;
            for (int m = 0; m < frame.Count; m++)
            {
                if (frame.Window[m] == null) continue;
                int i = Array.IndexOf(Points, frame.Window[m]);
                if (i >= 0) Slots[i] = Slots[i] == -1 ? m : -2;
            }
            for (int i = 0; i < StageNames.Length; i++)
                if (StageNames[i] != null && Slots[i] >= 0 && Slots[i + 1] >= 0)
                    Record(frame, Slots[i], Slots[i + 1], frequency, "stage", StageNames[i]);
        }

        // Only called on the thread submitting the lists. A positive token
        // identifies both the ring slot and pair. Zero means no measurement.
        internal static int BeginPass(string name)
        {
            if (!On || !PerfTrace.On) return 0;
            lock (Sync)
            {
                if (_now < 0) return 0;
                Frame frame = Ring[_now];
                int i = frame.PassCount;
                if (frame.PassFrame != PerfTrace.Frame || i >= frame.PassNames.Length)
                {
                    PerfTrace.Put("missing", name);
                    return 0;
                }
                try
                {
                    var queries = frame.PassQueries;
                    for (int k = i * 2; k < i * 2 + 2; k++)
                        if (queries[k] == null)
                            queries[k] = new Query(_device, new QueryDescription { Type = QueryType.Timestamp });
                    _device.ImmediateContext.End(queries[i * 2]);
                    Asked += 2;
                    frame.PassNames[i] = name;
                    frame.PassCount++;
                    return 1 + _now * frame.PassNames.Length + i;
                }
                catch (Exception) { PerfTrace.Put("missing", name); return 0; }
            }
        }

        internal static void EndPass(int token)
        {
            lock (Sync)
            {
                if (_now < 0) return;
                Frame frame = Ring[_now];
                int i = token - 1 - _now * frame.PassNames.Length;
                if (i < 0 || i >= frame.PassCount) return;
                try { _device.ImmediateContext.End(frame.PassQueries[2 * i + 1]); }
                catch (Exception)
                {
                    PerfTrace.Put("missing", frame.PassNames[i], frame: frame.PassFrame);
                    frame.PassNames[i] = null;
                }
            }
        }

        private static void ReadPasses(DeviceContext context, Frame frame, long frequency)
        {
            for (int i = 0; i < frame.PassCount; i++)
            {
                string name = frame.PassNames[i];
                if (name == null) continue;
                if (context.GetData(frame.PassQueries[2 * i], AsynchronousFlags.DoNotFlush, out long start)
                    && context.GetData(frame.PassQueries[2 * i + 1], AsynchronousFlags.DoNotFlush, out long end)
                    && start > 0 && end >= start && end - start <= frequency)
                    PerfTrace.Put("pass", name, (end - start) * 1000.0 / frequency, frame: frame.PassFrame);
                else PerfTrace.Put("missing", name, frame: frame.PassFrame);
            }
        }

        internal static void Stage(DeviceContext context, string point)
        {
            if (PerfTrace.Timed) Mark(context, null, window: point, stageOnly: true);
        }

        private static void Mark(DeviceContext context, string name, bool detail = false, string window = null, long source = -1, bool stageOnly = false)
        {
            if (!On || context == null)
                return;

            try
            {
                lock (Sync)
                {
                    if (_now < 0)
                        return;
                    Frame frame = Ring[_now];
                    if (frame.Count >= Marks || (window != null && frame.StageCount >= frame.Stages.Length))
                    {
                        PerfTrace.Put("missing", "GPU timestamp limit");
                        return;
                    }
                    frame.Source[frame.Count] = source < 0 ? PerfTrace.Frame : source;
                    frame.StageOnly[frame.Count] = stageOnly;
                    frame.Window[frame.Count] = window;
                    frame.Detail[frame.Count] = detail;
                    frame.Name[frame.Count] = name;
                    Query query = window == null ? frame.At[frame.Count] : frame.Stages[frame.StageCount++];
                    frame.Submitted[frame.Count] = query;
                    context.End(query);
                    Asked++;
                    frame.Count++;
                }
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Log("Graphics card timing stopped: " + ex.Message);
            }
        }

        /// <summary>For trying it without the game: thirty frames with one part marked in each, and what came of them.</summary>
        public static string SelfCheck(Device device)
        {
            Perf.Enabled = true;
            // (Each frame does a little real work and waits for it: with nothing to do, the card never gets round to
            // answering at all, which says nothing about the timer.)
            var desc = new Texture2DDescription { Width = 64, Height = 64, ArraySize = 1, MipLevels = 1, Format = SharpDX.DXGI.Format.R8G8B8A8_UNorm, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget };
            var stage = desc;
            stage.Usage = ResourceUsage.Staging;
            stage.BindFlags = BindFlags.None;
            stage.CpuAccessFlags = CpuAccessFlags.Read;
            using (var picture = new Texture2D(device, desc))
            using (var target = new RenderTargetView(device, picture))
            using (var copy = new Texture2D(device, stage))
            using (var context = new DeviceContext(device))
            {
                for (int n = 0; n < 30; n++)
                {
                    if (PerfTrace.On) PerfTrace.Next(Perf.Now(), 0, 0);
                    NewFrame(device);
                    // A multiple of five shifts these slots on reuse of the six-frame ring.
                    if (n % 5 == 0) Boundary(device.ImmediateContext, "before test");
                    Stage(context, "legacy geometry end");
                    Open(context);
                    context.ClearRenderTargetView(target, new SharpDX.Mathematics.Interop.RawColor4(1, 0, 0, 1));
                    Detail(context, "test subpass");
                    Close(context, "a test part");
                    Stage(device.ImmediateContext, "geometry start");
                    int token = BeginPass("instance surfaces");
                    using (CommandList commands = context.FinishCommandList(false))
                        device.ImmediateContext.ExecuteCommandList(commands, true);
                    if (token > 0) EndPass(token);
                    Boundary(device.ImmediateContext, "after test");
                    device.ImmediateContext.CopyResource(picture, copy);
                    device.ImmediateContext.MapSubresource(copy, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                    device.ImmediateContext.UnmapSubresource(copy, 0);
                }
            }

            lock (Sync)
                return (_failed ? "FAILED; " : "") + "frames read: " + _counted + "; nothing marked: " + _empty + "; span not ready: " + _notWhole + "; clock jumped: " + _disjoint
                    + "; mark not ready: " + _notMark + (_notMark > 0 ? " (" + _notMarkName + ")" : "");
        }

        /// <summary>
        /// The same clock for the pictures that are drawn outside the game (Sky.TestParts): how long each pass of a frame takes the
        /// card. Here its answers are waited for after every frame, since nobody is playing.
        /// </summary>
        public sealed class Parts : IDisposable
        {
            private readonly Device _device;
            private readonly DeviceContext _context;
            private readonly Query _whole;
            private readonly List<Query> _at = new List<Query>();
            private readonly List<string> _marked = new List<string>(), _order = new List<string>();
            private readonly Dictionary<string, List<double>> _times = new Dictionary<string, List<double>>();

            public Parts(Device device)
            {
                _device = device;
                _context = device.ImmediateContext;
                _whole = new Query(device, new QueryDescription { Type = QueryType.TimestampDisjoint });
            }

            /// <summary>The start of a frame.</summary>
            public void Begin()
            {
                _marked.Clear();
                _context.Begin(_whole);
                Mark(null);
            }

            /// <summary>The end of a pass: the time since the mark before it is its own.</summary>
            public void Mark(string name)
            {
                if (_marked.Count == _at.Count)
                    _at.Add(new Query(_device, new QueryDescription { Type = QueryType.Timestamp }));
                _context.End(_at[_marked.Count]);
                _marked.Add(name);
            }

            /// <summary>The end of a frame. Its times are kept only if they are to count (not those of the frames a picture is first built up from).</summary>
            public void End(bool counts)
            {
                _context.End(_whole);
                Span whole;
                while (!_context.GetData(_whole, AsynchronousFlags.None, out whole))
                    _device.DeviceRemovedReason.CheckError();
                long last = 0;
                for (int m = 0; m < _marked.Count; m++)
                {
                    long at;
                    while (!_context.GetData(_at[m], AsynchronousFlags.None, out at))
                        _device.DeviceRemovedReason.CheckError();
                    if (counts && _marked[m] != null && whole.Disjoint == 0 && whole.Frequency > 0)
                    {
                        if (!_times.TryGetValue(_marked[m], out List<double> times))
                        {
                            _times[_marked[m]] = times = new List<double>();
                            _order.Add(_marked[m]);
                        }

                        times.Add((at - last) * 1000.0 / whole.Frequency);
                    }

                    last = at;
                }
            }

            /// <summary>Each pass: its time in the middle one of all the frames, on average, and at the most; and the passes together, on average.</summary>
            public string Said()
            {
                var said = new StringBuilder();
                double all = 0.0;
                foreach (string name in _order)
                {
                    List<double> times = _times[name];
                    double sum = 0.0;
                    foreach (double one in times)
                        sum += one;
                    times.Sort();
                    all += sum / times.Count;
                    said.Append(string.Format(CultureInfo.InvariantCulture, "; {0} {1:0.000} ({2:0.000}, {3:0.000})", name, times[times.Count / 2], sum / times.Count, times[times.Count - 1]));
                }

                return string.Format(CultureInfo.InvariantCulture, "\n  by the card's clock, ms a frame, the middle one of {0} (mean, most): ", _order.Count > 0 ? _times[_order[0]].Count : 0) + said.ToString().TrimStart(';', ' ')
                    + string.Format(CultureInfo.InvariantCulture, "; together {0:0.000}", all);
            }

            public void Dispose()
            {
                _whole.Dispose();
                foreach (Query one in _at)
                    one.Dispose();
            }
        }

        public static void Release()
        {
            lock (Sync)
            {
                for (int f = 0; f < Frames; f++)
                {
                    if (Ring[f] == null)
                        continue;
                    try
                    {
                        Ring[f].Whole?.Dispose();
                        foreach (Query one in Ring[f].At)
                            one?.Dispose();
                        foreach (Query one in Ring[f].Stages)
                            one?.Dispose();
                        foreach (Query one in Ring[f].PassQueries)
                            one?.Dispose();
                    }
                    catch
                    {
                    }

                    Ring[f] = null;
                }

                _device = null;
                _now = -1;
                _counted = 0;
                Sums.Clear();
                Order.Clear();
            }
        }
    }
}
