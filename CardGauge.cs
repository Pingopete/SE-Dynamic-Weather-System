using System;
using System.Runtime.InteropServices;

namespace WeatherSurfaces
{
    /// <summary>
    /// Where this process's data on the graphics card really lies: Windows' own count, the one behind Task Manager's figures
    /// (D3DKMTQueryStatistics in gdi32; it needs no rights), and how full the whole card is, everybody's data together.
    ///
    /// Why not the figures GpuMemory reads from DXGI: they do not say it. When the card overfills, Windows moves something into the
    /// PC's own memory, a texture that is drawn in every frame as soon as any other, and drawing with it then takes ten times as
    /// long. DXGI goes on counting it as on the card, and QueryResourceResidency calls it resident. Measured outside the game,
    /// 22 December 2026: docs-research/refactor/slow-state/CURE-NOTES.md.
    ///
    /// A full card is not one with nothing left. On this PC's card of 15,977 MB Windows began to push things out at 13,930 to 14,400 MB
    /// (measured three times with this very count; the study before had it at 14,120 by nvidia's), and what is over that stays empty
    /// for long. So the room there is, is reckoned to seven eighths of the card, or to the most it was ever seen to hold, if that is more.
    ///
    /// A reading takes 0.01 to 0.02 ms, on any thread. If the call is not there, or answers in another form, Read says so once and
    /// is never tried again.
    /// </summary>
    internal static class CardGauge
    {
        internal struct Reading
        {
            public bool There;
            public long Card, Main;         // this process's, on the card and in the PC's memory: of what it is drawing with now (what lies idle leaves both)
            public long Fill, Size;         // the whole card: what lies on it, in use or not, and how large it is
            public long Usable;             // how much of it Windows fills before it begins to push things out
            public long Room => Math.Max(0, Usable - Fill);
        }

        // D3DKMT_QUERYSTATISTICS, 64 bit: what is asked, the adapter's LUID, the process, the answer (776 bytes), and which segment.
        private const int Whole = 0x328, AtLuid = 4, AtProcess = 16, AtAnswer = 24, AtSegment = AtAnswer + 776;
        private const int OfAdapter = 0, OfSegment = 3, OfProcessSegment = 4;
        // The answer for a segment: what can be put there, what is, what of it is resident, a block of 16 bytes, and whether it is the PC's memory.
        private const int Limit = 0, Resident = 16, Aperture = 40;
        private const int MostSegments = 64;

        [DllImport("gdi32.dll")]
        private static extern int D3DKMTQueryStatistics(byte[] asked);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        private static readonly object Gate = new object();
        private static readonly byte[] Paper = new byte[Whole];
        private static long _luid;
        private static bool[] _pc;                  // for each segment, whether it is the PC's memory; null until asked
        private static long _most;                  // the most it was seen to hold
        private static volatile string _broken;     // why it is not tried any more

        /// <summary>Why there is no reading, or null.</summary>
        internal static string Broken => _broken;

        /// <summary>Which card (DXGI's description of the adapter has it). Another card than before: its segments are looked at anew.</summary>
        internal static void Use(long luid)
        {
            lock (Gate)
            {
                if (luid == _luid)
                    return;
                _luid = luid;
                _pc = null;
                _most = 0;
                _broken = null;
            }
        }

        /// <summary>For the checks: as if the call were not there.</summary>
        internal static bool TestMissing;

        internal static Reading Read()
        {
            if (_broken != null)
                return default;
            lock (Gate)
            {
                if (_luid == 0)
                    return default;     // (no card found yet)
                try
                {
                    if (TestMissing)
                        throw new EntryPointNotFoundException("D3DKMTQueryStatistics");
                    if (_pc == null && !Segments())
                        return default;
                    var now = new Reading { There = true };
                    for (int n = 0; n < _pc.Length; n++)
                    {
                        if (!Ask(OfProcessSegment, n))
                            return default;
                        long bytes = BitConverter.ToInt64(Paper, AtAnswer);
                        if (_pc[n])
                        {
                            now.Main += bytes;
                            continue;
                        }

                        now.Card += bytes;
                        if (!Ask(OfSegment, n))
                            return default;
                        now.Size += BitConverter.ToInt64(Paper, AtAnswer + Limit);
                        now.Fill += BitConverter.ToInt64(Paper, AtAnswer + Resident);
                    }

                    if (now.Card < 0 || now.Main < 0 || now.Fill < 0 || now.Size <= 0)
                    {
                        _broken = "its answer has another form here";
                        return default;
                    }

                    _most = Math.Max(_most, now.Fill);
                    now.Usable = Math.Min(now.Size, Math.Max(UsableOf(now.Size), _most));
                    return now;
                }
                catch (Exception ex) when (ex is EntryPointNotFoundException || ex is DllNotFoundException || ex is ArgumentException || ex is BadImageFormatException)
                {
                    _broken = ex.GetType().Name + ": " + ex.Message;
                    return default;
                }
            }
        }

        internal static long UsableOf(long size) => size - size / 8;

        private static bool Segments()
        {
            if (IntPtr.Size != 8)
            {
                _broken = "not a 64 bit process";
                return false;
            }

            if (!Ask(OfAdapter, 0))
                return false;
            int count = BitConverter.ToInt32(Paper, AtAnswer);
            if (count <= 0 || count > MostSegments)
            {
                _broken = "it speaks of " + count + " segments";
                return false;
            }

            var pc = new bool[count];
            for (int n = 0; n < count; n++)
            {
                if (!Ask(OfSegment, n))
                    return false;
                pc[n] = BitConverter.ToInt32(Paper, AtAnswer + Aperture) != 0;
            }

            _pc = pc;
            return true;
        }

        private static bool Ask(int what, int segment)
        {
            Array.Clear(Paper, 0, Whole);
            BitConverter.GetBytes(what).CopyTo(Paper, 0);
            BitConverter.GetBytes(_luid).CopyTo(Paper, AtLuid);
            BitConverter.GetBytes(GetCurrentProcess().ToInt64()).CopyTo(Paper, AtProcess);
            BitConverter.GetBytes(segment).CopyTo(Paper, AtSegment);
            int said = D3DKMTQueryStatistics(Paper);
            if (said == 0)
                return true;
            _broken = "it answered 0x" + said.ToString("x8");
            return false;
        }
    }
}
