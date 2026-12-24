using System;
using System.Diagnostics;
using System.Threading;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The one moment that a drawn frame shows, and what is told a few times a second read at it.
    ///
    /// The weather's model steps once in a minute or two, the cells know two moments ten seconds apart, the game's thread asks what it
    /// is doing at the camera ten times a second. None of that is to be seen. Two things see to it, and whoever reads the weather
    /// has them without doing anything for it:
    ///
    ///   Conditions.Take(), Conditions.At, Conditions.TryClock()   the weather at the frame's moment, the same one all through the frame
    ///   Sky.NewHere, and WeatherState's wind, rain, drops and overcast   what was told last, gone over to evenly from what was shown before
    ///
    /// A new number that is found out less than once a frame is given to a Told, and read from it (or set out as a field by WeatherState.ShowFrame).
    /// Nobody who draws takes the computer's clock to the weather, or reads the model's newest step (tools\falls-check.ps1 -Parts shown looks through the sources for it).
    ///
    /// The moment goes on evenly: frames of 11 and 30 ms by turns stand on the screen for about 20 each, and what moves by the time at which each
    /// was begun goes in jerks. It is kept within Apart of the true one, and after a stall it is the true one at once. It is never past
    /// the newest step that is known: the clock that is shown stops there by itself.
    /// </summary>
    internal static class AsShown
    {
        private const double Apart = 0.04, Stall = 0.25, Evens = 0.3, Pulls = 0.4;      // seconds

        private static long _true, _moment;     // when the last frame was begun; and the moment it shows. Ticks of the computer's clock
        private static double _each;            // how long a frame takes, evened, seconds

        /// <summary>For the checks, which keep their own time: the computer's clock (0: it is asked); and everything as it was read before there was this.</summary>
        internal static long TestNow;
        internal static bool TestWithout;

        private static long Clock() => TestNow != 0L ? TestNow : Stopwatch.GetTimestamp();

        /// <summary>Whether frames are being drawn. Where there are none (loading, the checks) everything is read as it is at this instant.</summary>
        internal static bool Runs => !TestWithout && Runs1(Clock());

        private static bool Runs1(long now)
        {
            long last = Volatile.Read(ref _true);
            return last != 0L && Math.Abs(now - last) < Stall * Stopwatch.Frequency;
        }

        /// <summary>The moment to read at: the frame's.</summary>
        internal static long Moment
        {
            get
            {
                long now = Clock();
                return !TestWithout && Runs1(now) ? Volatile.Read(ref _moment) : now;
            }
        }

        /// <summary>The render thread, before anything of a frame is worked out.</summary>
        internal static void Frame()
        {
            long now = Clock();
            double second = Stopwatch.Frequency, took = (now - _true) / second;
            if (_true == 0L || took > Stall || took < 0.0)
            {
                Volatile.Write(ref _moment, now);
                _each = Math.Min(Math.Max(took, 0.0), 1.0 / 60.0);
            }
            else
            {
                // (Each frame counts the same, long or short: weighed by how long they are, the long ones of an uneven lot would make the moment run ahead.)
                _each += (took - _each) * (1.0 - Math.Exp(-_each / Evens));
                double off = (_moment - now) / second + _each;
                off *= Math.Exp(-took / Pulls);
                off = Math.Max(-Apart, Math.Min(Apart, off));
                Volatile.Write(ref _moment, Math.Max(_moment, now + (long)(off * second)));
            }

            Volatile.Write(ref _true, now);
            WeatherState.ShowFrame();
        }

        /// <summary>How far the way from one answer to the next has been gone at the frame's moment, 0 to 1.</summary>
        internal static float Share(long began, long takes) =>
            !Runs ? 1f : takes <= 0L ? 1f : (float)Math.Max(0.0, Math.Min(1.0, (Moment - began) / (double)takes));

        /// <summary>How long the way to an answer is to take that has come just now: as long as it was since the one before, so that it is gone when the next comes. `last`: the moment that one came.</summary>
        internal static long Takes(long last, long moment)
        {
            double apart = (moment - last) / (double)Stopwatch.Frequency;
            return (long)((last == 0L || apart > Stall || apart < 0.0 ? 0.1 : Math.Max(apart, 0.05)) * Stopwatch.Frequency);
        }

        /// <summary>For the recorder: how far the moment that is shown is behind the one at which the frame was begun, ms.</summary>
        internal static double BehindMs => (Volatile.Read(ref _true) - Volatile.Read(ref _moment)) * 1000.0 / Stopwatch.Frequency;

        internal static void Forget()
        {
            _true = _moment = 0L;
            _each = 0.0;
        }
    }

    /// <summary>
    /// A number, or a way in the world, that is found out a few times a second and wanted in every frame. Any thread. It goes from what
    /// was shown when an answer came straight over to that answer in the time to the next: a tenth of a second behind, never ahead, never
    /// further than an answer, and with no step in it whenever the answers come.
    /// </summary>
    internal sealed class Told
    {
        private sealed class Way
        {
            public Vector3 From, To;
            public long Began, Takes;
        }

        private readonly bool _unit;
        private Way _way;

        /// <summary>`unit`: a direction, one long.</summary>
        internal Told(bool unit = false) { _unit = unit; }

        /// <summary>Whether anything has been told.</summary>
        internal bool Known => Volatile.Read(ref _way) != null;

        /// <summary>The newest answer: for whoever works out the next one from it. Not for showing.</summary>
        internal Vector3 LastWay => Volatile.Read(ref _way)?.To ?? Vector3.Zero;
        internal float Last => LastWay.X;

        internal float Now => NowWay.X;

        internal Vector3 NowWay
        {
            get
            {
                Way way = Volatile.Read(ref _way);
                if (way == null)
                    return Vector3.Zero;
                float share = AsShown.Share(way.Began, way.Takes);
                if (share >= 1f)
                    return way.To;
                Vector3 at = way.From + (way.To - way.From) * share;
                if (!_unit)
                    return at;
                float length = at.Length();
                return length > 0.01f ? at / length : way.To;
            }
        }

        internal void Tell(float answer) => Tell(new Vector3(answer, 0f, 0f));

        internal void Tell(Vector3 answer)
        {
            Way was = Volatile.Read(ref _way);
            long moment = AsShown.Moment;
            Volatile.Write(ref _way, was == null
                ? new Way { From = answer, To = answer }
                : new Way { From = NowWay, To = answer, Began = moment, Takes = AsShown.Takes(was.Began, moment) });
        }

        internal void Forget() => Volatile.Write(ref _way, null);
    }
}
