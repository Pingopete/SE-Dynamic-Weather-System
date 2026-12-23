using System;
using System.Collections.Generic;
using VRageMath;

namespace WeatherSurfaces
{
    // Drops that a gust shakes off wet edges, and edges that drip less for some seconds after it.
    //
    // Nothing is kept of any drop, here as little as of the others. Whether an edge point lets one more go at a moment, or misses one of its own, follows from its number and from how hard
    // it blew there at that moment; and that follows from the one pattern of the gusts (Gusts.cs), which is a function of the place and of how far the air has gone. So what is noted is only how far the
    // air had gone, and how it blew, each fifth of a second back: a drop goes by the gust as it was when it let go, whatever the wind does afterwards, and none comes or goes while it is on its way.
    //
    // The pattern is asked for boxes of four metres (its smallest gusts are some ten across), once for each fifth of a second: some dozens of looks a second, however many points there are.
    internal static partial class EdgeDrips
    {
        private const double Beat = 0.2, BeatsEach = 5.0;   // seconds; and so many to a second
        private const int Beats = 64;                       // so many are known of (a power of two): over twelve seconds
        private const int Steps = 3, Looks = 6;             // a gust is held against how it blew that many beats before, so many times over: 3.6 s
        private const double AirSide = 4.0;                 // metres: small beside the smallest gusts, which are some ten across
        private const int AirsMost = 2048;

        // How much harder it has to press than it did in the last seconds, within 0.6 s, to shake off all that hangs there, as the square of metres a second: from 6 to 8 m/s, or from 10 to 11.3.
        private const float ShakesAll = 28f;

        private const float GoesAlong = 0.2f;               // metres a second: what goes along faster has none shaken off (its edges go from box to box, and drops on their way would come and go with that)
        private const float StaysFor = 2f;                  // seconds a drop that was shaken off is followed at the most

        private struct Blew
        {
            public Gusts.Moment Field;  // the whole pattern as it was: how far the air had been carried, and the smallest gusts
            public Vector3 Wind;        // without its gusts, metres a second along the world's axes
            public float Much;          // how many are shaken off: the setting, or fewer where so many edges drip in sight that there would be no room for them
        }

        // What it was like in one box, by the beat.
        private sealed class Air
        {
            public Vector3D Middle;
            public long First, Last;                        // the first and the last beat that is worked out
            public readonly float[] Speed = new float[Beats], Shakes = new float[Beats], Spent = new float[Beats];      // how fast it blew against the steady wind; how many of the drops there could be are shaken off; how many of those that would come by themselves do not, for having been shaken off before
            public readonly long[] Shook = new long[Beats];         // the last beat up to this one in which anything was
            public long ShookLast;                          // and up to now
        }

        private static readonly Blew[] _blew = new Blew[Beats];
        private static long _beat = long.MinValue;
        private static bool _shakes;                        // whether the gusts are strong enough just now to shake anything off
        private static float _shakePace = 1f;
        private static int _shakenMost;                     // so many there is room for beside those that fall by themselves
        private static readonly Dictionary<Vector3I, int> AirOf = new Dictionary<Vector3I, int>(AirsMost, Vector3I.Comparer);
        private static Air[] _airs;
        private static int _airsNow;
        private static int _airWasAt = -1;
        internal static int ShakenNow, SpentNow;            // of this frame: how many were shaken off, and how many are not there for having been shaken off before
        internal static int AirAsked;                       // (for the checks)

        /// <summary>After Weather, each frame. `gone`: how far the gusts have been carried; `wind`: the wind without them, metres a second along the world's axes; `pace`: the setting for how fast drops go; `strength`: of the gusts.</summary>
        internal static void Blow(Vector3D gone, Vector3 wind, float pace, float strength)
        {
            float speed = wind.Length();

            // (Too weak for a drop to be shaken off by it, wherever: then all is as if there were no gusts, and costs nothing. Once it is strong enough it has to become a good deal weaker again:
            // with one limit, a wind that wavers about it had all of it worked out anew each time, and drops come and go on their way.)
            _shakes = WeatherState.DripsInGusts > 0f && speed * speed * strength > (_shakes ? 0.6f : 1f) && speed < 200f;
            if (!_shakes)
            {
                if (_beat != long.MinValue)
                    ForgetAir();
                return;
            }

            _shakePace = pace;

            // (Were all shaken off at once, there would be some five more to a place, or half as many again as fall by themselves, whichever is less. Those that fall by themselves are counted as if none were missing.
            // And whatever the camera is turned to, none of these is pushed out by those.)
            int own = Math.Max(LivesNow - ShakenNow, 0);      // (the frame before)
            _shakenMost = (int)(LiveMost * 0.97f) - own;
            own += SpentNow;
            float room = (LiveMost * 0.95f - own) / Math.Max(Math.Min(1.5f * own, 5f * PointsNow), 1f);
            float much = MathHelper.Clamp(room, 0f, WeatherState.DripsInGusts);
            long now = (long)Math.Floor(_clock / Beat);
            if (now == _beat)
                return;
            if (_beat == long.MinValue || now < _beat || now - _beat > 16)
            {
                ForgetAir();
                _beat = now - Beats;        // (not known how it was: as if it had blown as it does now)
            }

            Gusts.Moment field = Gusts.Now();
            field.Strength = strength;
            for (long beat = _beat + 1; beat <= now; beat++)
            {
                field.Gone = gone - (Vector3D)wind * (_clock - beat * Beat);
                _blew[beat & (Beats - 1)] = new Blew { Field = field, Wind = wind, Much = much };
            }
            _beat = now;
        }

        private static void ForgetAir()
        {
            _beat = long.MinValue;
            AirOf.Clear();
            _airsNow = 0;
            _airWasAt = -1;
        }

        // The box of the air that a place in the world is in, with what it was like there as far back as a drop is on its way that falls for `lands` seconds.
        private static int AirAt(Vector3D place, float lands)
        {
            // (Most are in the box of the one before.)
            const double half = AirSide / 2;
            if (_airWasAt < 0 || Math.Abs(place.X - _airs[_airWasAt].Middle.X) >= half || Math.Abs(place.Y - _airs[_airWasAt].Middle.Y) >= half || Math.Abs(place.Z - _airs[_airWasAt].Middle.Z) >= half)
            {
                var box = new Vector3I((int)Math.Floor(place.X / AirSide), (int)Math.Floor(place.Y / AirSide), (int)Math.Floor(place.Z / AirSide));
                if (_airs == null)
                    _airs = new Air[AirsMost];
                if (!AirOf.TryGetValue(box, out int at))
                {
                    if (_airsNow == AirsMost)
                    {
                        AirOf.Clear();
                        _airsNow = 0;
                    }

                    at = _airsNow++;
                    AirOf[box] = at;
                    (_airs[at] ?? (_airs[at] = new Air())).Last = long.MinValue;
                    _airs[at].Middle = ((Vector3D)box + 0.5) * AirSide;
                }

                _airWasAt = at;
            }

            Air air = _airs[_airWasAt];
            long needs = Math.Max(_beat - (long)((lands + HangsFor) / Beat) - 2, _beat - Beats + 1 + Steps * Looks);
            if (air.Last < _beat || air.First > needs)
                Learn(air, needs);
            return _airWasAt;
        }

        private static void Learn(Air air, long needs)
        {
            long from = air.Last + 1;
            if (air.Last == long.MinValue || air.First > needs || from < needs)
            {
                // (Anew: with as much before it as a gust is held against.)
                air.First = needs;
                air.ShookLast = long.MinValue;
                for (long beat = needs - Steps * Looks; beat < needs; beat++)
                    air.Speed[beat & (Beats - 1)] = Speeds(air, beat);
                from = needs;
            }

            for (long beat = from; beat <= _beat; beat++)
            {
                int n = (int)(beat & (Beats - 1));
                air.Speed[n] = Speeds(air, beat);
                float steady = _blew[n].Wind.LengthSquared(), most = 0f, spent = 0f, shakes = 0f;

                // From the oldest on: what each of them pressed harder than all before it had water come off; and less of it is hanging there the shorter that is ago.
                for (int back = Looks; back >= 0; back--)
                {
                    float speed = air.Speed[(beat - back * Steps) & (Beats - 1)], press = speed * speed * steady;
                    shakes = back == Looks ? 0f : Math.Min(Math.Max(press - most, 0f) / ShakesAll, 1f);
                    most = Math.Max(most, press);
                    if (back > 0)
                        spent = Math.Min(spent * 0.85f + shakes, 1f);
                }

                if (shakes < 0.03f)
                    shakes = 0f;
                air.Shakes[n] = shakes * _blew[n].Much;
                air.Spent[n] = Math.Min(0.75f * _blew[n].Much, 0.95f) * spent;
                if (air.Shakes[n] > 0f)
                    air.ShookLast = beat;
                air.Shook[n] = air.ShookLast;
            }

            air.Last = _beat;
            air.First = Math.Max(air.First, _beat - Beats + 1);
        }

        private static float Speeds(Air air, long beat)
        {
            AirAsked++;
            ref Blew blew = ref _blew[beat & (Beats - 1)];
            return Math.Max(0.1f, 1f + blew.Field.Strength * Gusts.Then(blew.Field, air.Middle));
        }

        private static bool Knows(Air air, long beat) => beat >= air.First && beat <= air.Last;

        // Whether a drop that would have let go at `when` (of the clock) does not, since a gust has had it off the edge before. By how it was as it began to grow there: one that is seen to grow does come. `its`: a number of its own.
        private static bool Spent(int at, double when, uint its)
        {
            Air air = _airs[at];
            long beat = (long)((when - HangsFor) * BeatsEach);
            if (beat < air.First || beat > air.Last)
                return false;
            float spent = air.Spent[beat & (Beats - 1)];
            if ((its & 0xFF) * (1f / 256f) >= spent)        // (the part of it that Share leaves out)
                return false;
            SpentNow++;
            return true;
        }

        // The drops that the gusts have shaken off one point and that are on their way: up to four a second while a hard gust comes on.
        private static void ShakenOff(int at, uint seed, float rank, float lands, float fades, Vector3 edge, Vector3 along, Vector3 up, Vector3 ahead, in Fall fall)
        {
            // (Followed for two seconds, some fourteen metres down: further than that, where there is nothing under the edge, one drop is not seen for the rain.)
            bool far = lands > StaysFor;
            lands = far ? StaysFor : lands;
            Air air = _airs[at];
            if (air.ShookLast < (long)((_clock - lands) * BeatsEach) - 1)
                return;
            uint its0 = Chance(seed, 18u, 0u, 0u);
            float every = 0.2f + 0.12f * Share(its0), phase = Share(Chance(its0, 19u, 0u, 0u));
            for (long k = (long)Math.Floor(_clock / every + phase); LivesNow < LiveMost && ShakenNow < _shakenMost;)
            {
                // Only the beats are gone through in which something was shaken off: most of the time that is none.
                double from = (k - (double)phase) * every;
                if (_clock - from - 0.5 * every >= lands)
                    return;
                long last = Math.Min((long)((from + 0.5 * every) * BeatsEach), _beat);
                if (last < air.First)
                    return;
                long shook = air.Shook[last & (Beats - 1)];
                if (shook == long.MinValue)
                    return;
                if ((shook + 1) * Beat <= from)
                {
                    k = Math.Min(k - 1, (long)Math.Floor((shook + 1) * Beat / every + phase));
                    continue;
                }

                // (One number serves for whether it is and for when; and most are seen not to be before anything more is asked.)
                uint its = Chance(seed, (uint)k, (uint)(k >> 32), 20u), own = (uint)k;
                k--;
                float lot = (its >> 16) * (1f / 65536f);
                if (lot >= Math.Max(air.Shakes[last & (Beats - 1)], air.Shakes[last - 1 & (Beats - 1)]))
                    continue;
                double when = from + 0.5 * every * ((its & 0xFFFF) * (1f / 65536f));
                float ago = (float)(_clock - when);
                if (ago < 0f || ago >= lands)
                    continue;
                long beat = (long)(when * BeatsEach);
                int n = (int)(beat & (Beats - 1));
                if (!Knows(air, beat) || air.Shakes[n] <= 0f)
                    continue;
                float wet = WetAgo(ago);
                if (rank >= wet || lot >= air.Shakes[n] * (0.35f + 0.65f * wet))
                    continue;

                // It is carried by the wind that shook it off, all of its way down: smaller than one that falls by itself, for it had not grown as large.
                var way = new Fall { Goes = up * Vector3.Dot(fall.Goes, up) + _blew[n].Wind * (_shakePace * air.Speed[n]), Sets = fall.Sets };
                var live = new Live { Size = 0.9f + 0.7f * Share(Chance(its, 22u, 0u, 0u)), Shows = fades * Math.Min(ago * 20f, 1f) * (far ? Math.Min((lands - ago) * 2.5f, 1f) : 1f), Ago = ago, Left = lands - ago, Own = (ulong)seed << 32 | own << 1 | 1u };
                live.At = edge + way.Gone(ago, along, out live.Goes) - along * ago;
                if (Vector3.Dot(live.At, ahead) <= 0.15f)
                    continue;
                Lives[LivesNow++] = live;
                ShakenNow++;
            }
        }
    }
}
