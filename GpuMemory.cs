using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Resource = SharpDX.Direct3D11.Resource;

namespace WeatherSurfaces
{
    /// <summary>
    /// The graphics card's memory, for the hang recorder (Diag).
    ///
    ///   - What Windows says of the card: how much video memory this game process uses on the card itself and its budget
    ///     there, and how much it has been given in system memory instead ("shared"). Read through DXGI
    ///     (IDXGIAdapter3.QueryVideoMemoryInfo) on a thread of its own every five seconds, so that a reading that is held up
    ///     while the card is paging stops nobody: the watchdog only looks at the last reading and says how old it is.
    ///     Process private memory is read at the same time.
    ///   - Where that memory really is, once a second on the same thread (CardGauge.cs): DXGI goes on counting as "on the card" what
    ///     Windows has pushed out into the PC's memory, and its figure for the card falls when things are merely not drawn. What lies
    ///     in the PC's memory by Windows' own count, less what was put there on purpose (DXGI's shared figure, which is right about
    ///     that), is what was pushed out. It is said in the log when it is over 100 MB for three seconds, and when it is over.
    ///   - What the plugin itself has made on the card: every texture and buffer it keeps goes through Made at the place it
    ///     is made, with a name; its size comes from its description. Nothing needs to be said when one is freed: it is
    ///     dropped from the count once it is disposed (or collected).
    ///     It is not what the card truly holds (measured 22 December on the owner's, by Windows' own figure for a process that draws nothing else):
    ///     what was made and never drawn into takes nothing, and what has been drawn into and is let go of stays with the driver, which gives it
    ///     to the next picture of the same kind and to nothing else (not to block textures). Only what is never used is really saved.
    ///
    /// Why: on 17 December the owner's card (16 GB) was nearly full and busy just before a hang, and in the long hangs the
    /// drawing thread was busy while the process grew by gigabytes, which fits video memory being pushed out to system memory.
    /// </summary>
    internal static class GpuMemory
    {
        private const double Every = 5.0;              // seconds between readings of the plugin's own and of the last minute's
        private const int ToEach = 5;                  // the card is read so many times in that time: once a second
        private const int MinuteReadings = 13;         // the readings of the last minute or so
        private const long Mb = 1048576, Gb = 1073741824;
        private const long ShowChange = 64 * Mb;       // the plugin's own total is said again when it moves this much
        private const long SharedFull = Gb;            // shared use above this: the card is full

        /// <summary>One reading, published whole and never changed.</summary>
        internal sealed class Reading
        {
            public long Stamp;                 // Stopwatch time
            public bool Card;                  // whether the card could be read
            public long LocalUsed, LocalBudget, SharedUsed, SharedBudget;
            public long Private;               // process private memory, -1 when unknown
            public long Ours;                  // the plugin's own on the card
            public CardGauge.Reading True;     // Windows' own count of where it lies, and how full the card is (There: whether it could be read)
            public long Pushed => True.There && Card ? Math.Max(0, True.Main - SharedUsed) : 0;     // in the PC's memory and not on purpose
        }

        private static volatile Reading _last;
        private static volatile Reading[] _minute = new Reading[0];
        private static volatile string _ownTop = "";

        private static Thread _thread;
        private static volatile bool _stop;

        // ---- the plugin's own ----

        private sealed class Entry
        {
            public WeakReference<Resource> Of;
            public string Name;
            public long Bytes;
        }

        private static readonly ConcurrentQueue<Entry> New = new ConcurrentQueue<Entry>();
        private static readonly List<Entry> Held = new List<Entry>();     // the reading thread's only
        private static volatile Entry[] _held = new Entry[0];             // the same for the others, as last counted

        /// <summary>Notes a texture or buffer the plugin has just made (on the thread that made it), and hands it back.</summary>
        public static T Made<T>(T made, string name) where T : Resource
        {
            try
            {
                if (made != null)
                    New.Enqueue(new Entry { Of = new WeakReference<Resource>(made), Name = name, Bytes = SizeOf(made) });
            }
            catch
            {
                // The count is only a diagnosis: whatever goes wrong here must never stop the drawing.
            }

            return made;
        }

        /// <summary>Bytes on the card, from the description (compressed formats by their bits per pixel; tiling and alignment not counted).</summary>
        internal static long SizeOf(Resource made)
        {
            switch (made)
            {
                case SharpDX.Direct3D11.Buffer b:
                    return b.Description.SizeInBytes;
                case Texture2D t:
                {
                    var d = t.Description;
                    return Chain(d.Width, d.Height, 1, d.MipLevels, d.Format) * Math.Max(1, d.ArraySize) * Math.Max(1, d.SampleDescription.Count);
                }
                case Texture3D v:
                {
                    var d = v.Description;
                    return Chain(d.Width, d.Height, d.Depth, d.MipLevels, d.Format);
                }
                case Texture1D o:
                {
                    var d = o.Description;
                    return Chain(d.Width, 1, 1, d.MipLevels, d.Format) * Math.Max(1, d.ArraySize);
                }
                default:
                    return 0;
            }
        }

        private static long Chain(int w, int h, int depth, int mips, Format format)
        {
            int bits = FormatHelper.SizeOfInBits(format);
            if (bits <= 0)
                bits = 32;
            int levels = mips;
            if (levels <= 0)
                for (levels = 1; Math.Max(w, Math.Max(h, depth)) >> levels > 0; levels++)
                {
                }

            long sum = 0;
            for (int m = 0; m < levels; m++)
                sum += (long)Math.Max(1, w >> m) * Math.Max(1, h >> m) * Math.Max(1, depth >> m) * bits / 8;
            return sum;
        }

        // Drops what is gone, takes in what is new; the total, and the five largest by name.
        internal static long CountOwn(out string top)
        {
            while (New.TryDequeue(out var one))
                Held.Add(one);
            Held.RemoveAll(e => !e.Of.TryGetTarget(out var r) || r.IsDisposed);
            _held = Held.ToArray();
            long sum = 0;
            foreach (var e in Held)
                sum += e.Bytes;

            var inv = CultureInfo.InvariantCulture;
            top = string.Join(", ", Held.GroupBy(e => e.Name).Select(g => new { g.Key, Bytes = g.Sum(e => e.Bytes), Count = g.Count() })
                .OrderByDescending(g => g.Bytes).Take(5)
                .Select(g => g.Key + (g.Count > 1 ? " (" + g.Count + ")" : "") + " " + (g.Bytes / (double)Mb).ToString("0", inv) + " MB"));
            return sum;
        }

        // ---- the reading thread ----

        public static void Start()
        {
            _stop = false;
            _thread = new Thread(Run) { IsBackground = true, Name = "Weather Surfaces card memory", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }

        public static void Stop()
        {
            _stop = true;
        }

        private static void Run()
        {
            Adapter3 adapter = null;
            bool noAdapter = false, saidFull = false, saidBroken = false;
            long saidMinute = 0, saidFullAt = 0;
            long saidOwn = -1, ours = 0;
            string top = "";
            var pushedOut = new PushedOut();
            double perSecond = Stopwatch.Frequency;
            try
            {
                for (int turn = 0; !_stop; turn++)
                {
                    bool whole = turn % ToEach == 0;
                    if (whole && adapter == null && !noAdapter)
                        adapter = FindAdapter(ref noAdapter);

                    var now = new Reading { Stamp = Stopwatch.GetTimestamp(), Private = PrivateBytes() };
                    if (adapter != null)
                    {
                        try
                        {
                            var local = adapter.QueryVideoMemoryInfo(0, MemorySegmentGroup.Local);
                            var shared = adapter.QueryVideoMemoryInfo(0, MemorySegmentGroup.NonLocal);
                            now.Card = true;
                            now.LocalUsed = local.CurrentUsage;
                            now.LocalBudget = local.Budget;
                            now.SharedUsed = shared.CurrentUsage;
                            now.SharedBudget = shared.Budget;
                        }
                        catch (Exception ex)
                        {
                            Diag.Say("Video memory: the card's memory could not be read (" + ex.GetType().Name + ": " + ex.Message + "); going on without.");
                            adapter.Dispose();
                            adapter = null;
                            noAdapter = true;
                        }

                        now.True = CardGauge.Read();
                        if (CardGauge.Broken != null && !saidBroken)
                        {
                            saidBroken = true;
                            Diag.Say("Video memory: Windows' own count of what lies on the card cannot be read (" + CardGauge.Broken + "); going on without.");
                        }

                        if (now.True.There && pushedOut.Take(now.Stamp / perSecond, now.Pushed, now.True) is string pushed)
                            Diag.Say("Video memory: " + pushed);
                    }

                    if (whole)
                        _ownTop = top = ReadOwn(out ours);
                    now.Ours = ours;
                    _last = now;
                    if (!whole)
                    {
                        Rest();
                        continue;
                    }

                    var minute = _minute;
                    var next = new Reading[Math.Min(MinuteReadings, minute.Length + 1)];
                    Array.Copy(minute, Math.Max(0, minute.Length + 1 - MinuteReadings), next, 0, next.Length - 1);
                    next[next.Length - 1] = now;
                    _minute = next;

                    // What is said: once a minute in play; at once when the card is full (at most once a minute); the
                    // plugin's own total when it is first known in play and when it moves by more than 64 MB.
                    bool play = Diag.InWorld;
                    if (play && now.Stamp - saidMinute >= 60 * perSecond)
                    {
                        saidMinute = now.Stamp;
                        Diag.Say("Video memory: " + Tell(now) + ".");
                    }

                    bool full = now.Card && (now.LocalUsed > 0.95 * now.LocalBudget || now.SharedUsed > SharedFull);
                    if (full && (!saidFull || now.Stamp - saidFullAt >= 60 * perSecond))
                    {
                        saidFull = true;
                        saidFullAt = now.Stamp;
                        Diag.Say("Video memory: the card is full (" + (now.LocalUsed > 0.95 * now.LocalBudget ? "over 95 % of the budget" : "")
                            + (now.LocalUsed > 0.95 * now.LocalBudget && now.SharedUsed > SharedFull ? ", and " : "")
                            + (now.SharedUsed > SharedFull ? "over 1 GB pushed out to system memory" : "") + "): " + Tell(now) + ".");
                    }

                    if (play && (saidOwn < 0 ? now.Ours > 0 : Math.Abs(now.Ours - saidOwn) > ShowChange))
                    {
                        Diag.Say("Video memory: the plugin's own textures and buffers " + Size(now.Ours) + (saidOwn < 0 ? "" : " (was " + Size(saidOwn) + ")")
                            + "; the largest: " + (top.Length == 0 ? "none" : top) + ".");
                        saidOwn = now.Ours;
                    }

                    Rest();
                }
            }
            catch (Exception ex)
            {
                Diag.Say("Video memory: the reading thread stopped: " + ex);
            }
            finally
            {
                adapter?.Dispose();
            }
        }

        private static void Rest()
        {
            for (int i = 0; i < (int)(Every * 4) / ToEach && !_stop; i++)
                Thread.Sleep(250);
        }

        private static string ReadOwn(out long bytes)
        {
            bytes = CountOwn(out string top);
            return top;
        }

        /// <summary>
        /// Says when data has been pushed out of the card, and when it is over: over 100 MB for three seconds together, and under it for as
        /// long. Never more than one line a minute: what turns meanwhile is said when the minute is up, if it still stands.
        /// </summary>
        internal sealed class PushedOut
        {
            internal const long Much = 100 * Mb;
            private const double Long = 3.0, Between = 60.0;
            private bool _out, _told;           // whether it is out now, and what was last said
            private double _turned, _saidAt = double.NegativeInfinity, _began;
            private long _most;

            /// <summary>One reading, `at` in seconds. The line to be said, or null.</summary>
            internal string Take(double at, long pushed, CardGauge.Reading card)
            {
                bool isOut = pushed > Much;
                if (isOut != _out)
                {
                    _out = isOut;
                    _turned = at;
                    if (isOut && !_told)
                    {
                        _began = at;
                        _most = 0;
                    }
                }

                if (isOut)
                    _most = Math.Max(_most, pushed);
                if (_out == _told || at - _turned < Long || at - _saidAt < Between)
                    return null;
                _told = _out;
                _saidAt = at;
                string full = " " + Full(card) + ".";
                return _told
                    ? Size(pushed) + " of the game's data has been pushed out of the card into the PC's own memory" + (at - _turned > Long + 2.0 ? " for " + (at - _turned).ToString("0", CultureInfo.InvariantCulture) + " s now" : "")
                        + ". Whatever is drawn with it is much slower until it is back." + full + " To see what it is: /ws memory test."
                    : "what was pushed out of the card is back on it: under 100 MB is left, after " + (_turned - _began).ToString("0", CultureInfo.InvariantCulture) + " s with up to " + Size(_most) + " out." + full;
            }
        }

        private static Adapter3 FindAdapter(ref bool noAdapter)
        {
            SharpDX.Direct3D11.Device device = ShelterFeed.CurrentDevice();
            if (device == null || device.IsDisposed)
                return null;     // the game has not made its device yet: again in five seconds

            try
            {
                using (var dxgi = device.QueryInterface<SharpDX.DXGI.Device>())
                using (var adapter = dxgi.Adapter)
                {
                    CardGauge.Use(adapter.Description.Luid);
                    var three = adapter.QueryInterfaceOrNull<Adapter3>();
                    if (three == null)
                    {
                        noAdapter = true;
                        Diag.Say("Video memory: this card's driver has no DXGI 1.4 adapter, so its memory cannot be read; going on without.");
                    }

                    return three;
                }
            }
            catch (Exception ex)
            {
                noAdapter = true;
                Diag.Say("Video memory: the card could not be found (" + ex.GetType().Name + ": " + ex.Message + "); going on without.");
                return null;
            }
        }

        // ---- process memory, without Process (which looks at every process on the PC) ----

        [StructLayout(LayoutKind.Sequential)]
        private struct Counters
        {
            public uint Cb, PageFaultCount;
            public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage, QuotaPeakNonPagedPoolUsage,
                QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage;
        }

        [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")]
        private static extern bool GetProcessMemoryInfo(IntPtr process, out Counters counters, uint size);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        private static long PrivateBytes()
        {
            try
            {
                return GetProcessMemoryInfo(GetCurrentProcess(), out var c, (uint)Marshal.SizeOf(typeof(Counters))) ? (long)c.PrivateUsage.ToUInt64() : -1;
            }
            catch
            {
                return -1;
            }
        }

        // ---- for the watchdog: only reads what is published ----

        /// <summary>The last reading (null before the first).</summary>
        internal static Reading Last => _last;

        /// <summary>The highest of each reading over the minute or so before now (null before the first).</summary>
        internal static Reading Peak()
        {
            var minute = _minute;
            if (minute.Length == 0)
                return null;
            var p = new Reading { Stamp = minute[minute.Length - 1].Stamp, Private = -1 };
            foreach (var r in minute)
            {
                p.Card |= r.Card;
                p.LocalUsed = Math.Max(p.LocalUsed, r.LocalUsed);
                p.LocalBudget = Math.Max(p.LocalBudget, r.LocalBudget);
                p.SharedUsed = Math.Max(p.SharedUsed, r.SharedUsed);
                p.SharedBudget = Math.Max(p.SharedBudget, r.SharedBudget);
                p.Private = Math.Max(p.Private, r.Private);
                p.Ours = Math.Max(p.Ours, r.Ours);
            }

            return p;
        }

        /// <summary>
        /// As it is at this moment, not a second ago, for `/ws memory test`: what is pushed out of the card, by Windows' own count, and
        /// the whole card. -1 when that cannot be read. (What lies in the PC's memory on purpose is from the last reading: it hardly changes.)
        /// </summary>
        internal static long PushedNow(out CardGauge.Reading card)
        {
            card = CardGauge.Read();
            var last = _last;
            return card.There && last != null && last.Card ? Math.Max(0, card.Main - last.SharedUsed) : -1;
        }

        internal static string Full(CardGauge.Reading card) => "The card holds " + Size(card.Fill) + " of the " + Size(card.Usable) + " that can be used";

        /// <summary>For the menu, in one line: how full the card is and what was pushed out of it.</summary>
        internal static string Brief()
        {
            var now = _last;
            if (now == null || !now.True.There)
                return CardGauge.Broken != null ? "The card's memory cannot be read here." : "The card's memory: not read yet.";
            return "The card holds " + Size(now.True.Fill) + " of " + Size(now.True.Usable) + " usable. Pushed out: " + (now.Pushed > PushedOut.Much ? Size(now.Pushed) + "." : "next to nothing.");
        }

        /// <summary>The largest textures of the plugin's own that a shader can read, for `/ws memory test`. Any thread.</summary>
        internal static List<KeyValuePair<string, Resource>> Largest(int most, long least)
        {
            var found = new List<KeyValuePair<string, Resource>>();
            var sizes = new List<KeyValuePair<long, KeyValuePair<string, Resource>>>();
            foreach (Entry e in _held)
                if (e.Bytes >= least && e.Of.TryGetTarget(out Resource r) && !r.IsDisposed && !(r is SharpDX.Direct3D11.Buffer))
                    sizes.Add(new KeyValuePair<long, KeyValuePair<string, Resource>>(e.Bytes, new KeyValuePair<string, Resource>(e.Name, r)));
            sizes.Sort((a, b) => b.Key.CompareTo(a.Key));
            for (int n = 0; n < sizes.Count && n < most; n++)
                found.Add(sizes[n].Value);
            return found;
        }

        /// <summary>The five largest of the plugin's own, by name.</summary>
        internal static string OwnTop => _ownTop;

        internal static string Size(long bytes)
        {
            return bytes < 0 ? "?" : (bytes / (double)Gb).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
        }

        /// <summary>One reading in a line: used of budget on the card, shared, process private, the plugin's own.</summary>
        internal static string Tell(Reading r)
        {
            if (r == null)
                return "no reading yet";
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            if (r.Card)
                sb.Append("this game uses ").Append(Size(r.LocalUsed)).Append(" of its ").Append(Size(r.LocalBudget)).Append(" budget on the card (")
                    .Append(r.LocalBudget > 0 ? (100.0 * r.LocalUsed / r.LocalBudget).ToString("0", inv) : "?").Append(" %), ")
                    .Append(Size(r.SharedUsed)).Append(" shared in system memory, ");
            else
                sb.Append("card not read, ");
            if (r.True.There)
                sb.Append("by Windows' own count ").Append(Size(r.True.Card)).Append(" of it on the card and ").Append(Size(r.True.Main)).Append(" in the PC's memory (").Append(Size(r.Pushed))
                    .Append(" pushed out), the card holds ").Append(Size(r.True.Fill)).Append(" of the ").Append(Size(r.True.Usable)).Append(" that can be used, ");
            sb.Append("process private ").Append(Size(r.Private)).Append(", the plugin's own on the card ").Append(Size(r.Ours));
            return sb.ToString();
        }

        /// <summary>For a hang: the reading at the start of the spell, now (with its age), and the highest in the minute before the spell.</summary>
        internal static string TellSpell(Reading atStart, Reading peakBefore)
        {
            var now = _last;
            var sb = new StringBuilder();
            sb.Append("  Video memory at the start: ").AppendLine(Tell(atStart));
            sb.Append("  Video memory now: ").Append(Tell(now));
            if (now != null)
            {
                double age = (Stopwatch.GetTimestamp() - now.Stamp) / (double)Stopwatch.Frequency;
                if (age > 2 * Every + 1)
                    sb.Append(" (this reading is ").Append(age.ToString("0", CultureInfo.InvariantCulture)).Append(" s old: reading the card is held up)");
            }

            sb.AppendLine().Append("  Highest in the minute before: ").Append(Tell(peakBefore));
            return sb.ToString();
        }
    }
}
