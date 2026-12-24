using System;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// From which side the rain is heard. The sheets of heavier rain that the gusts carry along (Gusts.cs) are met by the
    /// ear as they are by the eye: one that comes on is a little louder on its own side, goes over, and goes away on the other.
    ///
    /// A few times a second the gust pattern is asked at eighteen places round the head, on three rings: the same pattern at the
    /// same places as the rain that is drawn there (Sky.SheetsAt, NewRainAt). One ring at 20 m, as it was before the smallest
    /// gusts, jumps over their pockets of ten metres and calls out the wrong side at one place in six. What comes of it is one
    /// arrow in the world, towards the heavier rain, and it follows within half a second, with no corner where it is asked
    /// anew. Right and left are then read off it by the way the camera looks, at every update, so that whoever turns round has
    /// the rain turn round them.
    ///
    /// The rain has cores and gaps of its own besides (Sky.NewRains), which know nothing of the gusts. They are not asked for: a
    /// place costs 13 microseconds then, forty times the gust's. Where a sheet and a core that differ little stand on opposite
    /// sides, the sheet's is heard.
    ///
    /// Only the balance of the two sides of our own two rain voices is moved (LocalWeatherSound), at equal power: what one
    /// side gains the other loses, and the rain is as loud as before. The gusts that make the wind swell (WindSound) thus
    /// get no second swell on top. What lies behind loses a little of its treble.
    ///
    /// The balance is set as the voice's own two channels, before it is sent out, so that it holds for any number of
    /// speakers and nothing is asked about them. The game's two rain loops (RainSound) are left as they are: the game sends
    /// both their channels to every speaker alike, they are the rain all round.
    ///
    /// In fast flight, or with the weather's time sped up, the sheets go by too quickly to be placed and nothing leans.
    /// No gusts, no air, no rain or the setting at 0: nothing is set at all.
    /// </summary>
    internal static class RainSides
    {
        internal const int Ways = 6;                // to each ring, every other ring turned by half a way
        internal static readonly float[] Rings = { 5f, 11f, 24f };     // metres from the head, each about twice the last and all counting alike: a ring twice as far off is a quarter as loud to the square metre and has four times the ground
        internal const float Seconds = 0.3f;        // how soon the arrow follows: twice over, one behind the other, so that it sets off gently too
        internal const float Most = 0.35f;          // of the power, moved from one side to the other at setting 1 (0.35: 3.2 dB between the two)
        internal const float Under = 0.5f;          // so much of it under cover: a roof drums on every side
        internal const float Slow = 40f, Fast = 100f;       // m/s of the pattern past the head: a sheet is by in a second or less, and from the one speed to the other its side is let go
        internal const float Dulled = 0.2f;         // of the low-pass's cutoff, taken off for a sheet right behind at setting 1

        private static Vector3 _towards, _nearly, _wanted, _up, _landing;
        private static float _ripples, _dial;
        private static Vector3D _was;
        private static long _asked;
        private static int _landingIn;
        private static bool _failed;

        /// <summary>How far the rain round the head leans to the right (1) or left (-1), and to behind (1) or before (-1), softened, with the setting not yet in it.</summary>
        internal static float Right { get; private set; }
        internal static float Behind { get; private set; }

        /// <summary>
        /// Asks the pattern round the head: some twelve times a second, from LocalWeatherSound's own slow beat. All the places
        /// at once, so that they are of one moment (a few microseconds; shared out over updates, a moving pattern would look
        /// as if it leaned). now: Stopwatch ticks. heard: the rain at the head sounds.
        /// </summary>
        internal static void Measure(long now, Vector3D head, bool heard)
        {
            float dial = WeatherState.RainSoundDirection;
            _dial = dial > 0f ? Math.Min(dial, 2f) : 0f;       // (not a number, from a spoilt settings file, is 0 too: it would reach the voice's low-pass)
            _wanted = Vector3.Zero;
            if (!heard || !(_dial > 0f) || !(Gusts.Strength > 0f) || _failed)
            {
                _landingIn = 0;
                return;
            }

            try
            {
                // (Where the pattern is to be asked for the rain at the head, and how strong the sheets are, change slowly: every fourth time.)
                if (--_landingIn <= 0)
                {
                    _landingIn = 4;
                    if (!Sky.SheetsAt(head, out _ripples, out _landing, out _up))
                        _ripples = 0f;
                }
                if (!(_ripples > 0.001f))
                    return;

                // How fast the pattern goes by: the wind and one's own way together, in flight or with the weather's time sped up.
                Vector3D stands = head - Gusts.Travel(out _, out _);
                double since = (now - _asked) / (double)System.Diagnostics.Stopwatch.Frequency;
                double speed = _asked != 0 && since > 0.0 && since < 1.0 ? (stands - _was).Length() / since : 0.0;
                _was = stands;
                _asked = now;
                float held = MathHelper.Clamp((Fast - (float)Math.Min(speed, 1e6)) / (Fast - Slow), 0f, 1f);
                if (held > 0f)
                    _wanted = Lean(head + (Vector3D)_landing, _up, _ripples) * held;
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Log("Rain sound direction is off until the next start: " + ex.Message);
            }
        }

        /// <summary>The arrow towards the heavier rain round a place: no length in even rain, 1 or so where one side is all lull and the other all sheet.</summary>
        internal static Vector3 Lean(Vector3D place, Vector3 up, float ripples)
        {
            Vector3 a = Vector3.CalculatePerpendicularVector(up), b = Vector3.Cross(up, a), sum = Vector3.Zero;
            float all = 0f;
            for (int i = 0; i < Across.Length; i += 2)
            {
                Vector3 way = a * Across[i] + b * Across[i + 1];
                float rain = Math.Max(1f + ripples * 1.6f * Gusts.At(place + (Vector3D)(way * Rings[i / (2 * Ways)])), 0f);      // (as NewRainAt has it, but for its limit at 1: where the hardest rain is drawn alike all round, a gust still brings more of it)
                sum += way * rain;
                all += rain;
            }
            return all > 0.01f ? sum * (2f / all) : Vector3.Zero;
        }

        // The ways to all the places, ring by ring, as (cosine, sine).
        private static readonly float[] Across = Round();

        private static float[] Round()
        {
            var ways = new float[Rings.Length * Ways * 2];
            for (int i = 0; i < Rings.Length * Ways; i++)
            {
                double angle = (i % Ways + 0.5 * (i / Ways % 2)) * Math.PI * 2 / Ways;
                ways[i * 2] = (float)Math.Cos(angle);
                ways[i * 2 + 1] = (float)Math.Sin(angle);
            }
            return ways;
        }

        /// <summary>Every update: the arrow follows, and is read off by the camera's right and its way forward.</summary>
        internal static void Step(float dt, Vector3 right, Vector3 forward)
        {
            if (!(_dial > 0f) || _failed || (_wanted == Vector3.Zero && _towards.LengthSquared() + _nearly.LengthSquared() < 1e-6f))
            {
                _towards = _nearly = Vector3.Zero;
                Right = Behind = 0f;
                return;
            }
            float part = 1f - (float)Math.Exp(-dt / Seconds);
            _nearly += (_wanted - _nearly) * part;
            _towards += (_nearly - _towards) * part;
            if (!_towards.IsValid())
                _towards = _nearly = Vector3.Zero;
            Right = Soft(Vector3.Dot(_towards, right));
            Behind = Soft(-Vector3.Dot(_towards, forward));
        }

        // An even slope for small leans, bending over towards 1. (Sheets lean by 0.05 half the time and 0.13 now and then: the slope
        // makes about 1 dB and 2 dB between the sides of that at setting 1. A single dB is about the least an ear notices.
        // Three rings lean less than the one at 20 m did: 8.5 where that had 6 comes to the same loudness.)
        internal static float Soft(float lean)
        {
            lean *= 8.5f;
            return lean / (float)Math.Sqrt(1f + lean * lean);
        }

        /// <summary>
        /// The share of the power to move to the right (above 0) or left (below) for a voice that takes `share` of the touch.
        /// together: what the rain voices come to (SoundGuard); the louder side is not let over the guard's ceiling.
        /// </summary>
        internal static float Shift(float share, float together)
        {
            float shift = Right * Most * _dial * share;
            if (shift == 0f)
                return 0f;
            float room = together > 0.01f ? SoundGuard.Ceiling / together : 10f;
            float most = MathHelper.Clamp(room * room - 1f, 0f, 0.9f);
            return MathHelper.Clamp(shift, -most, most);
        }

        /// <summary>What the low-pass's cutoff is to be multiplied by: 1, less for a sheet behind.</summary>
        internal static float Tone => Behind > 0f ? 1f - Dulled * _dial * Behind : 1f;

        /// <summary>The gains of the two sides for a shift: their powers always come to the same.</summary>
        internal static void Gains(float shift, out float left, out float right)
        {
            left = (float)Math.Sqrt(1f - shift);
            right = (float)Math.Sqrt(1f + shift);
        }

        internal static void Stop()
        {
            _towards = _nearly = _wanted = Vector3.Zero;
            _landingIn = 0;
            _asked = 0;
            Right = Behind = 0f;
        }
    }
}
