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

        // Open-glass supply before the same face and shelter corrections as individual drops.
        internal static float LandingRate(float level, float amount) => Falling(level) * MathHelper.Clamp(amount, 0f, 20f);

        // Limit the grain and mist between drops by the water delivered to the glass. The normal
        // automatic downpour supplies 15. Dry the fine droplets within the 10-20 s life of the beads.
        internal static float GlassSupplyAfter(float prior, float seconds, float level, float amount, float buildSeconds)
        {
            float target = MathHelper.Clamp(LandingRate(level, amount) / 15f, 0f, 1f);
            float speed = target > prior ? 3f / Math.Max(buildSeconds, 0.5f) : 1f / 3f;
            return prior + (target - prior) * MathHelper.Clamp(seconds * speed, 0f, 1f);
        }

        /// <summary>How much rain has landed on what is out in it: what it was, and what this moment adds or the air takes.</summary>
        public static float Soaking(float soaked, float seconds, float level, float amount)
        {
            soaked = Math.Min(soaked + seconds * LandingRate(level, amount), SoakedFull);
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

        internal sealed partial class MapStep
        {
            // A number from 0 up to 1, quickly: some hundreds of thousands are asked for at once.
            private uint _next = 2463534242u;
            private float Next()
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

            private void Soak(Plane plane, float soaked, float drawn)
            {
                _laidCount = 0;
                float landedOpen = soaked * _evenAll;           // on this map's glass, where nothing keeps it off
                if (landedOpen <= 0.5f)
                    return;

                // (How fast it is falling now, for how many are running at this moment and for what the air takes of the small ones.)
                float paceOpen = _falling * _rain * _evenAll * _fewer;
                float reach = _sheet.Reach, part = 2f * reach / SoakParts;
                int side = _sheet.HashSide, most = (int)(MaxSitting * 0.98f);
                if (_passed == null || _passed.Length < side * side)
                    _passed = new byte[side * side];
                Array.Clear(_passed, 0, _passed.Length);
                if (_laid == null)
                    _laid = new Instance[MaxMoving * PathTimes.Length];

                var swept = stackalloc float[SoakParts * SoakParts];
                var sizes = stackalloc float[SoakParts * SoakParts];
                var running = stackalloc float[SoakParts * SoakParts];
                var gets = stackalloc float[SoakParts * SoakParts];         // how much of the rain the best reached place of the part has had
                float runs = 0f;
                bool shaded = _shadeLate != null;

                for (int cell = 0; cell < SoakParts * SoakParts; cell++)
                {
                    float x = _centre.X - reach + (cell % SoakParts + 0.5f) * part, y = _centre.Y - reach + (cell / SoakParts + 0.5f) * part;
                    float lets = LetsGo(x, y, 1f);
                    if (lets <= 0f)
                        lets = LetsGo(x, y, 0.75f);     // (so nearly flat that only the ones with the loosest hold ever run)
                    sizes[cell] = lets;
                    swept[cell] = running[cell] = 0f;
                    gets[cell] = 1f;
                    if (shaded)
                    {
                        float best = 0f;
                        for (int n = 0; n < 9; n++)
                            best = Math.Max(best, Shade(_soakMask, x + (n % 3 - 1) * 0.45f * part, y + (n / 3 - 1) * 0.45f * part));
                        gets[cell] = best < 0.02f ? 0f : best;
                    }

                    if (lets <= 0f || gets[cell] <= 0f)
                        continue;       // it lies too flat for a drop ever to run, or under a roof

                    float landed = landedOpen * gets[cell], pace = paceOpen * gets[cell];

                    swept[cell] = Sweeps(lets, landed, out float go);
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
                    float pace = paceOpen * gets[cell];
                    float x0 = _centre.X - reach + (cell % SoakParts) * part, y0 = _centre.Y - reach + (cell / SoakParts) * part;
                    int count = (int)(running[cell] * room + Next());
                    for (int n = 0; n < count && plane.MovingCount < MaxMoving; n++)
                    {
                        float x = x0 + part * Next(), y = y0 + part * Next();
                        if (!shaded || Next() * gets[cell] < Shade(_shadeLate, x, y))
                            SetRunning(plane, x, y, sizes[cell], pace, drawn);
                    }
                }

                // Then what sits: at each place what has landed since it was last run over. (For the last moments the paths just laid say when that was.)
                float all = 0f, share = 1f;
                for (int cell = 0; cell < SoakParts * SoakParts; cell++)
                {
                    float landed = landedOpen * gets[cell], lately = Math.Min(PathTimes[PathCleared - 1] * paceOpen * gets[cell], landed);
                    all += 30f * part * part * (lately + Before(swept[cell], landed - lately));
                }

                if (all > most)
                    share = most / all;
                for (int cell = 0; cell < SoakParts * SoakParts; cell++)
                {
                    if (gets[cell] <= 0f)
                        continue;
                    float landed = landedOpen * gets[cell], pace = paceOpen * gets[cell], lately = Math.Min(PathTimes[PathCleared - 1] * pace, landed), loses = pace > 0.01f ? 4.5e-9f / pace : 0f;
                    float x0 = _centre.X - reach + (cell % SoakParts) * part, y0 = _centre.Y - reach + (cell / SoakParts) * part;
                    float often = swept[cell], before = Before(often, landed - lately);
                    float tail = Tail(often, landed - lately);
                    int count = (int)(30f * part * part * (lately + before) * share + Next());
                    for (int n = 0; n < count; n++)
                    {
                        float x = x0 + part * Next(), y = y0 + part * Next();
                        if (shaded && Next() * gets[cell] >= Shade(_shadeLate, x, y))
                            continue;
                        // How much rain has landed since it did.
                        float age = Aged(often, lately, before, tail);
                        byte passed = _passed[Bucket(x, y)];
                        if (passed != 0 && age > passed * 0.05f * pace)
                            continue;

                        float r = Grown(age, loses);

                        // Heavy enough to have let go already: it is not there any more.
                        float grip = 0.6f + 0.8f * Next();
                        Drive(x, y, r, out float wantX, out float wantY, out _, out _);
                        float holds = GripSpeed(r, grip);
                        if (wantX * wantX + wantY * wantY > holds * holds)
                            continue;

                        if (AddSitting(plane, x, y, r, grip))
                            Sit(x, y, r, drawn, grip);
                    }
                }
            }

            // How often a place is run over, for each bit of rain, where drops let go at such a size and so much has landed; and how many let go.
            private float Sweeps(float lets, float landed, out float go)
            {
                // How much rain brings a drop that has just landed to the size that lets go; and, at the balance, how many let go for each bit of rain and
                // how often that has a place run over.
                float until = Math.Max((lets - 0.0013f) / (0.003f * _maxR), 1f);
                float width = 1.6f * (lets + 0.0017f), often = 0.02f;
                go = 0f;
                for (int round = 0; round < 12; round++)
                {
                    go = 30f * ((float)Math.Exp(-often * until) + HeavyRuns);
                    often = 0.5f * (often + go * width * RunsFar);
                }

                // Nothing but the few heavy ones runs before the first have grown.
                float begun = Smooth(0.75f * until, 1.25f * until, landed);
                float swept = MathHelper.Lerp(30f * HeavyRuns * width * RunsFar, often, begun);
                go = MathHelper.Lerp(30f * HeavyRuns, go, begun);
                // The larger a drop has to be before it lets go, the more it has in it, and the further it clears the glass. (How much further is
                // measured, not reckoned: WindowCheck.cs, Measure, glass lying at every slant.)
                return swept * (1.08f + 1.2f * (float)Math.Sqrt(Math.Max(lets / _maxR - 0.65f, 0f)));
            }

            // What the rain leaves on this map's glass where nothing keeps it off, for a square that lies under a roof and has none to look at: how many sit and
            // run to a square metre, and how large some of them are. (Glass out in the rain that comes into the square is given them: SeedEntered.)
            // (`whole`: as Soak fills a square: with room for only so many running drops, so that every place is run over less often where more
            // would go, and more is left sitting (the wider levels have many times more than there is room for); and with no more sitting than
            // there are places for.)
            private void Reckon(Plane plane, bool whole = false)
            {
                float landed = _soaked * _evenAll, pace = _falling * _rain * _evenAll * _fewer, x = _centre.X, y = _centre.Y;
                plane.Dense = plane.DenseRuns = 0f;
                plane.SizesKnown = 0;
                if (landed <= 0.5f)
                    return;

                float lets = LetsGo(x, y, 1f), often = 0f;
                if (lets > 0f)
                {
                    often = Sweeps(lets, landed, out float go);
                    Drive(x, y, lets, out float wantX, out float wantY, out _, out _);
                    plane.DenseRuns = go * pace * RunsFor / (Math.Max((float)Math.Sqrt(wantX * wantX + wantY * wantY), 0.03f) * _pace);
                    float runs = plane.DenseRuns * 4f * _sheet.Reach * _sheet.Reach;
                    if (whole && runs > MaxMoving * 0.95f)
                    {
                        often *= MaxMoving * 0.95f / runs;
                        plane.DenseRuns *= MaxMoving * 0.95f / runs;
                    }
                }

                float tail = Tail(often, landed), before = Before(often, landed), loses = pace > 0.01f ? 4.5e-9f / pace : 0f;
                for (int n = 0; n < plane.Sizes.Length; n++)
                {
                    float r = Grown(Aged(often, 0f, before, tail), loses);
                    Drive(x, y, r, out float wantX, out float wantY, out _, out _);
                    float holds = GripSpeed(r, 0.6f + 0.8f * Next());
                    if (wantX * wantX + wantY * wantY <= holds * holds)
                        plane.Sizes[plane.SizesKnown++] = r;
                }

                plane.Dense = 30f * before * plane.SizesKnown / plane.Sizes.Length;
                // (And no more than there are places for, as in Soak.)
                if (whole)
                    plane.Dense = Math.Min(plane.Dense, MaxSitting * 0.98f / (4f * _sheet.Reach * _sheet.Reach));
            }


            // How much rain has landed since a drop did that sits there now: one at random.
            private static float Tail(float often, float span) => often > 1e-6f ? 1f - (float)Math.Exp(-often * span) : 0f;

            private float Aged(float often, float lately, float before, float tail)
            {
                float age = Next() * (lately + before);
                if (age <= lately)
                    return age;
                return lately + (often > 1e-6f ? -(float)Math.Log(1f - (age - lately) / before * tail) / often : age - lately);
            }

            // And how large one is that landed so much rain ago.
            private float Grown(float age, float loses)
            {
                float pick = Next();
                pick *= pick;
                float r = 0.0012f + Math.Max(0f, (Next() < _evenDirect ? 0.42f : 0.2f) * _maxR - 0.0012f) * pick * pick;
                return Math.Min(_maxR, r + Math.Max(0.003f * _maxR - loses / r, 0f) * age);
            }

            // How much rain is still on a place from before the last moments, where it is run over so often.
            private float Before(float often, float landed)
            {
                return landed <= 0f ? 0f : often > 1e-6f ? (1f - (float)Math.Exp(-often * landed)) / often : landed;
            }

            // The size at which a drop with so much hold lets go here, or 0 if none ever does.
            private float LetsGo(float x, float y, float hold)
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

            private bool Goes(float x, float y, float r, float hold)
            {
                Drive(x, y, r, out float wantX, out float wantY, out _, out _);
                float grip = GripSpeed(r, hold);
                return wantX * wantX + wantY * wantY > grip * grip;
            }

            // A drop on its way, with the path it has come behind it: what is left of its trail, and the lane it has wiped.
            private void SetRunning(Plane plane, float x, float y, float lets, float pace, float drawn)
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
                float bucket = _sheet.Period / _sheet.HashSide, behind = PathTimes[PathTimes.Length - 1], from = 0f;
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
                        float u = (x + toX) * 0.5f / _sheet.Period, v = (y + toY) * 0.5f / _sheet.Period;
                        o.U = u - (float)Math.Floor(u);
                        o.V = v - (float)Math.Floor(v);
                        o.AX = ax;
                        o.AY = ay;
                        o.Long = length * 0.55f / _sheet.Period;
                        o.Wide = r * drawn * 1.15f / _sheet.Period;
                        o.LocX = 0.3f;
                        o.LocY = 1.15f;
                        o.Height = -0.125f * left * (1f - flat);    // (an eighth wipes a lane quite clean; below nothing, since there is no drop here: see PSMoving)
                        o.BackRatio = 1f;
                        o.Trail = Math.Max(trail - ago * 0.25f, 0f);
                        o.Pad = _sheet.Shaped != null ? grip : 0f;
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
                    if (Math.Abs(x - _centre.X) > _sheet.Reach || Math.Abs(y - _centre.Y) > _sheet.Reach)
                        break;
                }
            }
        }
    }
}
