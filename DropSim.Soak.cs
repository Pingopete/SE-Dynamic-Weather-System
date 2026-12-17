using System;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Glass that has been out in the rain already when it is first worked out.
    ///
    /// The drops are worked out only where the camera is near glass. So a pane one comes up to, climbs into, or jumps to with another camera has no drops
    /// yet, though it has been out in the same rain as everything else. It began dry, and filled while one looked at it, for half a minute in
    /// the heaviest rain and for minutes in a light one. Now the plugin only adds up how much rain has fallen (Soaking: two sums a frame), and a map
    /// that begins anew is given at once the drops that so much rain leaves on it (Soak).
    ///
    /// That can be worked out without running the rain through, because of what the measuring run in WindowCheck.cs shows: all that counts is how much
    /// rain has landed, not how fast it came. Drops land at an even rate, each grows by what lands on it, the heavy ones let go, and one that runs
    /// takes everything in its path with it. So on any bit of glass there is what has landed since the last drop ran over it; and how often that happens
    /// follows from how many let go. The two have one balance, found here by a few rounds of sums for each part of the square. tools\window-check.ps1
    /// holds it against the real thing run through.
    /// </summary>
    internal static unsafe partial class DropSim
    {
        /// <summary>The height a map gives the largest drop there can be, 0 to 1, for a surface that thins the drops it is given (WS_Rain).</summary>
        public static float TallestDrop(float spread) => Math.Min(1f, CeilingOf(spread) / FullRadius);

        // Rain landed is counted in seconds of the gentlest full rain (an amount of 1). Past so much nothing changes any more on any glass: the heaviest rain
        // for ten minutes, which fills even a pane that gets only a little spray.
        private const float SoakedFull = 9000f;

        /// <summary>How much rain has landed on what is out in it: what it was, and what this moment adds or the air takes.</summary>
        public static float Soaking(float soaked, float seconds, float level, float amount)
        {
            soaked = Math.Min(soaked + seconds * Falling(level) * MathHelper.Clamp(amount, 0f, 20f), SoakedFull);
            // The rain over, the drops dry from the outside in and are all gone in ten to twenty seconds. (The sum is left to go with them: were it
            // kept, a window come up to a minute after the rain would be the one wet thing about.)
            float dries = Dries(level) + Boils;
            return dries > 0f ? Math.Max(soaked * (float)Math.Exp(-seconds * dries / 0.0006f) - seconds * dries * 1000f, 0f) : soaked;
        }

        /// <summary>How much rain must have landed for the ground to be so wet (0 to 1): where one comes into rain that others have stood in before.</summary>
        public static float SoakedBy(float wet) => SoakedFull * MathHelper.Clamp(wet * 2f, 0f, 1f);

        private const int SoakParts = 16;               // the square is settled in so many parts each way: how it slants may differ from one to the next
        private const float RunsFar = 2.5f;             // how many metres of glass a drop clears before it is off the square or used up, on the average
        private const float RunsFor = 4.0f;             // and how long it is about it: the time for so many metres at the speed it lets go with (it hangs and catches on the way)
        private const float HeavyRuns = HeavyShare * 0.2f;  // of the few that land heavy, most sit a while yet, and the ones that run are soon used up

        // So many seconds ago it was at the end of each piece of the path laid behind a running drop: short pieces close behind it, where its trail is
        // seen and kinks every centimetre or two, and long ones after that, where only the lane it wiped in the mist is left.
        private static readonly float[] PathTimes = { 0.12f, 0.25f, 0.4f, 0.57f, 0.76f, 0.98f, 1.25f, 1.6f, 2.1f, 2.8f, 4f, 6f, 9f };
        private const int PathCleared = 11;             // the sitting drops are left out of so many of them

        // A number from 0 up to 1, quickly: some hundreds of thousands are asked for at once.
        private static uint _next = 2463534242u;
        private static float Next()
        {
            uint n = _next;
            n ^= n << 13;
            n ^= n >> 17;
            n ^= n << 5;
            _next = n;
            return (n >> 8) * (1f / 16777216f);
        }

        private static byte[] _passed;                  // by bucket of the square: how long ago a drop ran through, in twentieths of a second; 0 none has
        private static Instance[] _laid;                // the paths behind the running drops, to be drawn with them
        private static int _laidCount;

        private static void Soak(Plane plane, float soaked, float drawn)
        {
            _laidCount = 0;
            float landed = soaked * _evenAll;           // on this map's glass
            if (landed <= 0.5f)
                return;

            // (How fast it is falling now, for how many are running at this moment and for what the air takes of the small ones.)
            float pace = _falling * _rain * _evenAll;
            float grows = 0.003f * _maxR, reach = _set.Reach, part = 2f * reach / SoakParts;
            int side = _set.HashSide, most = (int)(MaxSitting * 0.98f);
            if (_passed == null || _passed.Length < side * side)
                _passed = new byte[side * side];
            Array.Clear(_passed, 0, _passed.Length);
            if (_laid == null)
                _laid = new Instance[MaxMoving * PathTimes.Length];

            var swept = stackalloc float[SoakParts * SoakParts];
            var sizes = stackalloc float[SoakParts * SoakParts];
            var running = stackalloc float[SoakParts * SoakParts];
            float runs = 0f;

            for (int cell = 0; cell < SoakParts * SoakParts; cell++)
            {
                float x = _centre.X - reach + (cell % SoakParts + 0.5f) * part, y = _centre.Y - reach + (cell / SoakParts + 0.5f) * part;
                float lets = LetsGo(x, y, 1f);
                if (lets <= 0f)
                    lets = LetsGo(x, y, 0.75f);     // (so nearly flat that only the ones with the loosest hold ever run)
                sizes[cell] = lets;
                swept[cell] = running[cell] = 0f;
                if (lets <= 0f)
                    continue;       // it lies too flat for a drop ever to run

                // How much rain brings a drop that has just landed to the size that lets go; and, at the balance, how many let go for each bit of rain and
                // how often that has a place run over.
                float until = Math.Max((lets - 0.0013f) / grows, 1f);
                float width = 1.6f * (lets + 0.0017f), often = 0.02f, go = 0f;
                for (int round = 0; round < 12; round++)
                {
                    go = 30f * ((float)Math.Exp(-often * until) + HeavyRuns);
                    often = 0.5f * (often + go * width * RunsFar);
                }

                // Nothing but the few heavy ones runs before the first have grown.
                float begun = Smooth(0.75f * until, 1.25f * until, landed);
                swept[cell] = MathHelper.Lerp(30f * HeavyRuns * width * RunsFar, often, begun);
                go = MathHelper.Lerp(30f * HeavyRuns, go, begun);
                // The larger a drop has to be before it lets go, the more it has in it, and the further it clears the glass. (How much further is
                // measured, not reckoned: WindowCheck.cs, Measure, glass lying at every slant.)
                swept[cell] *= 1.08f + 1.2f * (float)Math.Sqrt(Math.Max(lets / _maxR - 0.65f, 0f));

                Drive(x, y, lets, out float wantX, out float wantY, out _, out _);
                float speed = Math.Max((float)Math.Sqrt(wantX * wantX + wantY * wantY), 0.03f);
                runs += running[cell] = go * pace * part * part * RunsFor / (speed * _pace);
            }

            // There is room for only so many running ones. Where more would go, the rest wait, and every place is run over less often.
            float room = runs > MaxMoving * 0.95f ? MaxMoving * 0.95f / runs : 1f;

            // First the running drops and the paths behind them, so that the sitting ones can be left out of those.
            for (int cell = 0; cell < SoakParts * SoakParts; cell++)
            {
                swept[cell] *= room;
                float x0 = _centre.X - reach + (cell % SoakParts) * part, y0 = _centre.Y - reach + (cell / SoakParts) * part;
                int count = (int)(running[cell] * room + Next());
                for (int n = 0; n < count && plane.MovingCount < MaxMoving; n++)
                    SetRunning(plane, x0 + part * Next(), y0 + part * Next(), sizes[cell], pace, drawn);
            }

            // Then what sits: at each place what has landed since it was last run over. (For the last moments the paths just laid say when that was.)
            float lately = Math.Min(PathTimes[PathCleared - 1] * pace, landed), all = 0f, share = 1f;
            for (int cell = 0; cell < SoakParts * SoakParts; cell++)
                all += 30f * part * part * (lately + Before(swept[cell], landed - lately));
            if (all > most)
                share = most / all;

            float loses = pace > 0.01f ? 4.5e-9f / pace : 0f;
            float largest = 0.42f, fine = 0.2f;
            for (int cell = 0; cell < SoakParts * SoakParts; cell++)
            {
                float x0 = _centre.X - reach + (cell % SoakParts) * part, y0 = _centre.Y - reach + (cell / SoakParts) * part;
                float often = swept[cell], before = Before(often, landed - lately), gone = often > 1e-6f ? 1f - (float)Math.Exp(-often * (landed - lately)) : 0f;
                int count = (int)(30f * part * part * (lately + before) * share + Next());
                for (int n = 0; n < count; n++)
                {
                    float x = x0 + part * Next(), y = y0 + part * Next();
                    // How much rain has landed since it did.
                    float age = Next() * (lately + before);
                    if (age > lately)
                        age = lately + (often > 1e-6f ? -(float)Math.Log(1f - (age - lately) / before * gone) / often : age - lately);
                    byte passed = _passed[Bucket(x, y)];
                    if (passed != 0 && age > passed * 0.05f * pace)
                        continue;

                    float pick = Next();
                    pick *= pick;
                    float r = 0.0012f + Math.Max(0f, (Next() < _evenDirect ? largest : fine) * _maxR - 0.0012f) * pick * pick;
                    r = Math.Min(_maxR, r + Math.Max(grows - loses / r, 0f) * age);

                    // Heavy enough to have let go already: it is not there any more.
                    float grip = 0.6f + 0.8f * Next();
                    Drive(x, y, r, out float wantX, out float wantY, out _, out _);
                    float holds = GripSpeed(r, grip);
                    if (wantX * wantX + wantY * wantY > holds * holds)
                        continue;

                    if (AddSitting(plane, x, y, r, grip))
                        Sit(x, y, r, drawn);
                }
            }
        }

        // How much rain is still on a place from before the last moments, where it is run over so often.
        private static float Before(float often, float landed)
        {
            return landed <= 0f ? 0f : often > 1e-6f ? (1f - (float)Math.Exp(-often * landed)) / often : landed;
        }

        // The size at which a drop with so much hold lets go here, or 0 if none ever does.
        private static float LetsGo(float x, float y, float hold)
        {
            float low = MinRadius, high = _maxR;
            if (!Goes(x, y, high, hold))
                return 0f;
            for (int i = 0; i < 9; i++)
            {
                float middle = 0.5f * (low + high);
                if (Goes(x, y, middle, hold)) high = middle; else low = middle;
            }

            return high;
        }

        private static bool Goes(float x, float y, float r, float hold)
        {
            Drive(x, y, r, out float wantX, out float wantY, out _, out _);
            float grip = GripSpeed(r, hold);
            return wantX * wantX + wantY * wantY > grip * grip;
        }

        // A drop on its way, with the path it has come behind it: what is left of its trail, and the lane it has wiped.
        private static void SetRunning(Plane plane, float x, float y, float lets, float pace, float drawn)
        {
            float r = Math.Min(lets * (0.85f + 0.35f * Next()), _maxR);
            Drive(x, y, r, out float wantX, out float wantY, out float flat, out float torn);
            float speed = (float)Math.Sqrt(wantX * wantX + wantY * wantY);
            if (speed < 1e-4f)
                return;

            // It runs, so it does not hold harder than it is pulled; and the less it is pulled beyond its hold, the slower it goes (see StepMoving).
            float grip = Math.Min(0.6f + 0.8f * Next(), speed / GripSpeed(r, 1f)), holds = GripSpeed(r, grip);
            float paces = 1f + (Next() - 0.5f) * 0.7f * Math.Min(_vary, 1.5f), free = Smooth(holds * 0.8f, holds * 1.25f, speed) * paces;
            wantX *= free;
            wantY *= free;
            speed *= free;
            if (speed < 1e-4f)
                return;

            plane.Moving[plane.MovingCount++] = new Drop
            {
                X = x, Y = y, R = r, VX = wantX, VY = wantY, Flat = flat, Torn = torn,
                Grip = grip,
                Pace = paces,
                Sway = 0.4f + 1.2f * Next(),
                Stride = 0.015f + 0.06f * Next(),
                Phase = Next(),
            };

            float full = Math.Min(1f, r * (1f / FullRadius));
            float trail = Math.Min(1f, speed * 20f) * (0.6f * full + (0.55f - 0.6f * full) * flat) * (1f - torn);
            float bucket = _set.Period / _set.HashSide, behind = PathTimes[PathTimes.Length - 1], from = 0f;
            float straighten = 1f - 0.7f * Smooth(0.35f, 0.9f, speed), drifts = (Next() - 0.5f) * 0.5f * _wander;
            for (int piece = 0; piece < PathTimes.Length; piece++)
            {
                // (A piece goes over one kink or several, which make up for one another.)
                float till = PathTimes[piece], length = speed * _pace * (till - from), kinks = Math.Max(1f, length * (1f / 0.012f));
                float angle = ((Next() - 0.5f) * 1.8f * _jag / (float)Math.Sqrt(kinks) + drifts) * straighten;
                float cos = (float)Math.Cos(angle), sin = (float)Math.Sin(angle);
                float ax = (wantX * cos - wantY * sin) / speed, ay = (wantX * sin + wantY * cos) / speed;
                float ago = 0.5f * (from + till), left = 1f - ago / behind;
                from = till;
                float toX = x - ax * length, toY = y - ay * length;

                if (_laidCount < _laid.Length)
                {
                    ref Instance o = ref _laid[_laidCount++];
                    float u = (x + toX) * 0.5f / _set.Period, v = (y + toY) * 0.5f / _set.Period;
                    o.U = u - (float)Math.Floor(u);
                    o.V = v - (float)Math.Floor(v);
                    o.AX = ax;
                    o.AY = ay;
                    o.Long = length * 0.55f / _set.Period;
                    o.Wide = r * drawn * 1.15f / _set.Period;
                    o.LocX = 0.3f;
                    o.LocY = 1.15f;
                    o.Height = -0.125f * left * (1f - flat);    // (an eighth wipes a lane quite clean; below nothing, since there is no drop here: see PSMoving)
                    o.BackRatio = 1f;
                    o.Trail = Math.Max(trail - ago * 0.25f, 0f);
                    o.Pad = 0f;
                }

                byte mark = (byte)MathHelper.Clamp(ago * 20f, 1f, 255f);
                int steps = piece < PathCleared ? (int)(length / bucket) + 1 : -1;
                for (int s = 0; s <= steps; s++)
                {
                    float along = s / (float)steps;
                    int at = Bucket(x + (toX - x) * along, y + (toY - y) * along);
                    if (_passed[at] == 0 || _passed[at] > mark)
                        _passed[at] = mark;
                }

                x = toX;
                y = toY;
                if (Math.Abs(x - _centre.X) > _set.Reach || Math.Abs(y - _centre.Y) > _set.Reach)
                    break;
            }
        }
    }
}
