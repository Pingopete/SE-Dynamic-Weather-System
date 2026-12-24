using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// What the weather is like at one place: everything that the cells of rising air, the cloud, the rain, the
    /// lightning, the sound and the ground go by. None of it is a kind of cloud or a kind of weather: those are names
    /// people give to what comes of it.
    ///
    /// Heights are metres over the planet's low ground (Conditions.LowGround is its radius). They carry the planet's
    /// weather depth already, so nobody multiplies them by anything. Strengths are 1 on an ordinary fair day over land.
    ///
    /// (All of them are plain numbers one after another, in the order they go to the graphics card in, four to a map: see
    /// Shaders\Conditions.hlsl. So the whole of it can be gone through as so many numbers, and ConditionField.All names
    /// them in the same order. Press comes last and is not sent.)
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct Condition
    {
        public float Base;              // the height where rising air turns to cloud (near the ground: fog)
        public float Lid;               // the height where ordinary rising air is stopped by stable air
        public float Top;               // the highest a cell that breaks the lid can get here
        public float Freeze;            // the height of freezing (under 0: freezing at the ground)

        public float Low;               // 0 to 1: how much of the sky low cloud fills
        public float Layered;           // 0 to 1: how much of that cloud comes of slow broad lift (0 separate heaps, 1 one even deep deck)
        public float Deck;              // metres: how high the even sheet that closes a full sky stands over its base (a floor: the cells stand on it. CellRule.SheetTop)
        public float Open;              // -1 to 1: closed cells (overcast with thin clear lines) to open cells (clear with rings of cloud)

        public float Rising;            // the strength of rising air: sun-heated ground, fronts, slopes, the outflow of near storms
        public float Unstable;          // how much a cell gains once it is through the lid (0: nothing grows past it)
        public float Rows;              // 0 to 1: how strongly cells line up in rows along the wind
        public float Dry;               // 0 to 1: how dry the air round the cloud is (it eats the edges and makes scraps)

        public float High;              // the high sheet: 0 to 1 how much of the sky it fills,
        public float HighBase;          // the height of its base,
        public float HighDeep;          // and metres, how deep it is
        public float Dust;              // 0 to 1: the loose dust the wind is lifting here

        public float Steady;            // 0 to 1: rain at the ground from deep layered cloud
        public float Drizzle;           // 0 to 1: fine rain from a low sheet
        public float Snow;              // 0 to 1: how much of what falls is snow at the ground
        public float Air;               // degrees C at the low ground's height: the air mass

        public float WindE, WindN;      // m/s at cloud height, towards the east and towards the north
        public float ShearE, ShearN;    // m/s: the wind near the top less the wind at cloud height

        public float Press;             // the pressure that drives the wind, in the model's own units (for looking at)

        /// <summary>How many numbers it is.</summary>
        public const int Numbers = 25;

        /// <summary>Where the winds stand among them: two pairs, east and north, which turn with the place they are told at (see Conditions.East).</summary>
        internal const int FirstWind = 20, WindsEnd = 24;

        /// <summary>What a planet with no weather has everywhere: nothing, in dry air.</summary>
        public static readonly Condition None = new Condition { Dry = 1f };
    }

    /// <summary>What is known of one of the numbers of a Condition. They stand in All in the order the numbers stand in it.</summary>
    internal sealed class ConditionField
    {
        public readonly string Name;

        /// <summary>The least and the most it can be. Every number is held to this before the conditions are given out.</summary>
        public readonly float Least, Most;

        /// <summary>A height or a depth in metres. (Those go to the graphics card in kilometres: its half-sized numbers end at 65,504.)</summary>
        public readonly bool Metres;

        private const float Highest = 200000f;

        private ConditionField(string name, float least, float most, bool metres = false)
        {
            Name = name;
            Least = least;
            Most = most;
            Metres = metres;
        }

        public static readonly ConditionField[] All =
        {
            new ConditionField("Base", -Highest, Highest, true), new ConditionField("Lid", -Highest, Highest, true), new ConditionField("Top", 0f, Highest, true), new ConditionField("Freeze", -Highest, Highest, true),
            new ConditionField("Low", 0f, 1f), new ConditionField("Layered", 0f, 1f), new ConditionField("Deck", 0f, Highest, true), new ConditionField("Open", -1f, 1f),
            new ConditionField("Rising", 0f, 8f), new ConditionField("Unstable", 0f, 8f), new ConditionField("Rows", 0f, 1f), new ConditionField("Dry", 0f, 1f),
            new ConditionField("High", 0f, 1f), new ConditionField("HighBase", 0f, Highest, true), new ConditionField("HighDeep", 0f, Highest, true), new ConditionField("Dust", 0f, 1f),
            new ConditionField("Steady", 0f, 1f), new ConditionField("Drizzle", 0f, 1f), new ConditionField("Snow", 0f, 1f), new ConditionField("Air", -273f, 600f),
            new ConditionField("WindE", -300f, 300f), new ConditionField("WindN", -300f, 300f), new ConditionField("ShearE", -300f, 300f), new ConditionField("ShearN", -300f, 300f),
            new ConditionField("Press", -100f, 100f),
        };
    }

    /// <summary>
    /// The weather of a whole planet at one moment, as everything else is told of it: one Condition to each cell of a map
    /// of the planet. The weather model makes one at each of its steps. This is the one thing between the weather and all
    /// that is made of it.
    ///
    /// To read it:
    ///
    ///     Condition here = Conditions.At(way);                        one place, now
    ///
    ///     using (ConditionsView now = Conditions.Take())              many places, all of one moment
    ///     {
    ///         if (now.Weather)
    ///             here = now.At(way);
    ///     }
    ///
    /// `way` is a direction from the planet's middle, in the world's axes, of any length. What is read is eased between the
    /// cells and across the poles and the date line, and it is eased in time between the last steps: it never jumps, at the
    /// edge of a cell or when the model steps. Both can be called on any thread. A planet with no weather says so (Weather),
    /// and gives Condition.None everywhere.
    ///
    /// To make it (one thread at a time, the weather model's):
    ///
    ///     Conditions made = Conditions.Blank();                       write every number of every cell of made.Cells,
    ///     ...                                                         and Key, Seed, Clock, Radius, LowGround and Depth
    ///     Conditions.Publish(made);                                   and from here on never touch it again
    ///
    /// Clear, when the weather stops or another planet's begins.
    ///
    /// North here, in the rows of the map and in every wind, is the way to the world's Y axis, whatever line the sun goes
    /// round (SunPath.cs). It is only how the map is laid and how a wind is told: East, North and Along turn the one into the other.
    ///
    /// An object is 13 MB. Thrown away at every step they would have the game's memory cleaned out again and again, with
    /// a hitch each time; so one that everybody has let go of is written over for a later step. That is all the holding is
    /// for: what is held is never written over. A view that nobody gives back does no harm, its objects are just not used again.
    /// </summary>
    internal sealed unsafe partial class Conditions
    {
        /// <summary>The size of the map: rows from the north pole to the south, and in each row the cells eastwards from the date line.</summary>
        public const int Wide = WeatherMap.FineW, Tall = WeatherMap.FineH, Count = Wide * Tall;

        /// <summary>One to each cell. Written by whoever has it blank, and by nobody once it is given out. (Null where there is no weather.)</summary>
        public readonly Condition[] Cells;

        public long Key;                // the game's number for the planet (0: a made-up one)
        public ulong Seed;              // what this planet's chance is begun from: whatever draws lots for this weather begins from it
        public double Clock;            // the weather's own clock at this step, in seconds of the planet's time
        public float Radius;            // metres: the planet's average radius
        public float LowGround;         // metres from the planet's middle to its low ground, where all the heights are measured from
        public float Depth;             // metres: the weather depth, from the cloud base to the top of the tallest cloud. It carries the planet's factor and the owner's setting: sizes of things in the weather are shares of it

        /// <summary>
        /// The height at which the ground freezes, over each cell: metres over the low ground. Freeze and Snow are of the land as high
        /// as it lies round about; this runs on evenly over hills and valleys, and from it anybody can say how warm a piece of
        /// ground is that lies higher or lower than the land round it: a degree colder for every FreezeHeight(1, Depth) metres.
        /// It is no part of Condition, since hardly anybody asks for it. Whoever makes a step and knows it writes it and says
        /// so (FrostKnown); of one that does not say so, it is not to be read.
        /// </summary>
        public readonly float[] Frost;
        public bool FrostKnown;

        /// <summary>The wind at the ground over each cell, m/s towards the east and towards the north: the ground has turned it as well as held it back. Beside Condition and told of in the same way (ConditionsView.WindAt).</summary>
        public readonly float[] GroundE, GroundN;
        public bool GroundKnown;

        /// <summary>The lowest cloud base and the highest top of anything, over the whole planet (metres over the low ground). Worked out by Publish.</summary>
        public float Floor, Ceiling, MaxSheet;

        /// <summary>Which one this is, counted from 1 as they are given out. Never used twice, though the object is.</summary>
        public long Number;

        /// <summary>How many numbers in it were not numbers at all, or were outside what they can be, before Publish put them right; and the first of them.</summary>
        public int Broken, Held;
        public string FirstBroken = string.Empty;

        /// <summary>False for a planet with no weather.</summary>
        public bool Weather => Cells != null;

        private int _holds;             // how many hold it: the line of steps, and every view that stands on it
        private long _era;              // the era it was begun in (see Clear)

        private Conditions(Condition[] cells)
        {
            Cells = cells;
            Frost = cells != null ? new float[Count] : null;
            GroundE = cells != null ? new float[Count] : null;
            GroundN = cells != null ? new float[Count] : null;
        }

        /// <summary>What a planet with no weather has.</summary>
        public static readonly Conditions None = new Conditions(null);

        // ---- the map's own shape ------------------------------------------------------------------------------------

        private static readonly float[] CosLat = new float[Tall], SinLat = new float[Tall], CosLon = new float[Wide], SinLon = new float[Wide];

        static Conditions()
        {
            for (int y = 0; y < Tall; y++)
            {
                double lat = (0.5 - (y + 0.5) / Tall) * Math.PI;
                CosLat[y] = (float)Math.Cos(lat);
                SinLat[y] = (float)Math.Sin(lat);
            }

            for (int x = 0; x < Wide; x++)
            {
                double lon = (x + 0.5) / Wide * Math.PI * 2.0 - Math.PI;
                CosLon[x] = (float)Math.Cos(lon);
                SinLon[x] = (float)Math.Sin(lon);
            }
        }

        /// <summary>The direction from the planet's middle to the middle of a cell.</summary>
        public static Vector3 Way(int x, int y)
        {
            return new Vector3(CosLat[y] * CosLon[x], SinLat[y], CosLat[y] * SinLon[x]);
        }

        /// <summary>East at a place. (At a pole, where every way is south or north, the way the map's own sums take it.)</summary>
        public static Vector3 East(Vector3 way)
        {
            double flat = Math.Sqrt((double)way.X * way.X + (double)way.Z * way.Z);
            return flat > 1e-12 ? new Vector3((float)(-way.Z / flat), 0f, (float)(way.X / flat)) : new Vector3(0f, 0f, 1f);
        }

        /// <summary>North at a place.</summary>
        public static Vector3 North(Vector3 way)
        {
            return Vector3.Cross(East(way), Vector3.Normalize(way));
        }

        /// <summary>So much towards the east and so much towards the north at a place, as one way in the world: what a Condition's winds are to be turned into before they are compared or added up from place to place.</summary>
        public static Vector3 Along(Vector3 way, float east, float north)
        {
            return East(way) * east + North(way) * north;
        }

        // ---- reading ------------------------------------------------------------------------------------------------

        // The nine cells round a place, and how much each column and row of them counts for.
        //
        // The value at a place is a smooth curve through the nearest cell and its neighbours (the curve known as a
        // quadratic B-spline), each way. It has no corner anywhere, and a field that climbs evenly from cell to cell comes
        // out as an even slope. (A plain blend of the nearest four has a crease along every row and column. Eased from one
        // cell to the next, as the old drawing reads its maps, an even slope comes out as a flight of steps, one to a cell:
        // in a height, a cloud base in terraces 700 m wide.) The graphics card reads its maps by the same sum.
        internal struct Spot
        {
            public int X0, X1, X2, Y0, Y1, Y2;
            public float A0, A1, A2, B0, B1, B2;
        }

        internal static Spot Find(Vector3 way) => Find(way, Wide, Tall);

        // Also used by CellField for winds averaged over larger patches of the same grid.
        internal static Spot Find(Vector3 way, int width, int height)
        {
            double flat = Math.Sqrt((double)way.X * way.X + (double)way.Z * way.Z);
            double x = (Math.Atan2(way.Z, flat > 1e-12 ? way.X : 1.0) / (2.0 * Math.PI) + 0.5) * width - 0.5;
            double y = (0.5 - Math.Atan2(way.Y, flat) / Math.PI) * height - 0.5;
            if (double.IsNaN(x + y))
                x = y = 0.0;        // (a direction that is none: somewhere rather than nowhere)

            int column = (int)Math.Floor(x + 0.5), row = (int)Math.Floor(y + 0.5);
            float s = (float)(x - column), t = (float)(y - row);        // -0.5 to 0.5 from the middle of the nearest cell
            return new Spot
            {
                X0 = (column - 1) & (width - 1), X1 = column & (width - 1), X2 = (column + 1) & (width - 1),        // (round and round the planet: the map is a power of two wide)
                Y0 = MathHelper.Clamp(row - 1, 0, height - 1) * width, Y1 = MathHelper.Clamp(row, 0, height - 1) * width, Y2 = MathHelper.Clamp(row + 1, 0, height - 1) * width,
                A0 = 0.5f * (0.5f - s) * (0.5f - s), A1 = 0.75f - s * s, A2 = 0.5f * (0.5f + s) * (0.5f + s),
                B0 = 0.5f * (0.5f - t) * (0.5f - t), B1 = 0.75f - t * t, B2 = 0.5f * (0.5f + t) * (0.5f + t),
            };
        }

        // Adds so much of what this step has at the place.
        internal void Add(ref Spot at, float share, ref Condition sum)
        {
            fixed (Condition* cells = Cells, into = &sum)
            {
                float* total = (float*)into;
                for (int j = 0; j < 3; j++)
                {
                    Condition* row = cells + (j == 0 ? at.Y0 : j == 1 ? at.Y1 : at.Y2);
                    float down = share * (j == 0 ? at.B0 : j == 1 ? at.B1 : at.B2);
                    float a = down * at.A0, b = down * at.A1, c = down * at.A2;
                    float* one = (float*)(row + at.X0), two = (float*)(row + at.X1), three = (float*)(row + at.X2);
                    for (int n = 0; n < Condition.Numbers; n++)
                        total[n] += one[n] * a + two[n] * b + three[n] * c;
                }
            }
        }

        /// <summary>What the weather is like at a place, now. For one place or a few; for many, Take.</summary>
        public static Condition At(Vector3 way)
        {
            Standing now;
            lock (Gate)
            {
                if (!StandShown(out now))
                    return Condition.None;
                now.Old._holds++;
                now.New._holds++;
            }

            try
            {
                return Mixed(now.Old, now.New, now.Share, way);
            }
            finally
            {
                GiveBack(now.Old, now.New);
            }
        }

        /// <summary>
        /// How warm a surface is that stands at a place (`way`, from the planet's middle) so high over the low ground, degrees: what
        /// the ground's own record goes by (Frost), read between the cells by the same weights. False where the weather does not say.
        /// </summary>
        public static bool WarmthAt(Vector3 way, float height, out float warmth)
        {
            warmth = 0f;
            Standing now;
            lock (Gate)
            {
                if (!StandShown(out now))
                    return false;
                now.Old._holds++;
                now.New._holds++;
            }

            try
            {
                if (!now.Old.FrostKnown || !now.New.FrostKnown)
                    return false;
                Spot at = Find(way);
                float zero = now.Old.FrostOn(ref at), depth = now.Old.Depth;
                zero += (now.New.FrostOn(ref at) - zero) * now.Share;
                warmth = (zero - height) / FreezeHeight(1f, Math.Max(depth, 1f));
                return !float.IsNaN(warmth);
            }
            finally
            {
                GiveBack(now.Old, now.New);
            }
        }

        private float FrostOn(ref Spot at)
        {
            return Beside(Frost, at);
        }

        internal static float Beside(float[] field, in Spot at)
        {
            float Row(int y, float a0, float a1, float a2, in Spot spot) => field[y + spot.X0] * a0 + field[y + spot.X1] * a1 + field[y + spot.X2] * a2;
            return Row(at.Y0, at.A0, at.A1, at.A2, at) * at.B0 + Row(at.Y1, at.A0, at.A1, at.A2, at) * at.B1 + Row(at.Y2, at.A0, at.A1, at.A2, at) * at.B2;
        }

        internal static Condition Mixed(Conditions old, Conditions next, float share, Vector3 way)
        {
            Spot at = Find(way);
            var sum = new Condition();
            if (ReferenceEquals(old, next) || share <= 0f)
            {
                old.Add(ref at, 1f, ref sum);
            }
            else
            {
                old.Add(ref at, 1f - share, ref sum);
                next.Add(ref at, share, ref sum);
            }

            return sum;
        }

        /// <summary>The weather at the moment that the frame shows (AsShown), to be read at as many places as are wanted. Give it back when done (using).</summary>
        public static ConditionsView Take()
        {
            lock (Gate)
                return StandShown(out Standing now) ? View(now) : new ConditionsView(None, None, 0f, 0.0, 0.0);
        }

        // (Holding Gate.)
        private static ConditionsView View(in Standing now)
        {
            now.Old._holds++;
            now.New._holds++;
            return new ConditionsView(now.Old, now.New, now.Share, now.Clock, now.Rate);
        }

        // (For the checks, which keep their own time.)
        internal static ConditionsView Take(long ticks)
        {
            lock (Gate)
                return Stand(ticks, out Standing now) ? View(now) : new ConditionsView(None, None, 0f, 0.0, 0.0);
        }

        // ---- the steps, and how one goes over into the next ---------------------------------------------------------
        //
        // The model moves on in steps of a minute or two of the planet's time. What is shown does not: it goes by a clock of
        // its own, which runs evenly and is never ahead of the newest step. What is read is what the two steps on either side of
        // that clock have, by how far it is from one to the other. (Like the old map's slide, Sky.SlideMap. That one goes by
        // shares of the way and not by a clock: what lives and dies by the weather's clock, as the cells do, needs the clock
        // itself to run evenly.) How fast it runs is found in one of two ways.
        //
        // Told (the new model): the model says where the clock begins (Begin) and how fast it is to run (Pace), and sees to it
        // that the steps are there before the clock comes to them (WeatherMap.Pace.cs). So at any time speed the clock runs at
        // just that speed, from the first moment there is weather. It stands when it is told to, and otherwise only if
        // the model has come to a stop.
        //
        // Not told (today's model): by how the steps come. Each time a step arrives the clock goes on from wherever it has got
        // to, at the pace that brings it to the new step a little after the one after that is due. So it is about a step behind
        // the model, and it never stands still between two steps that come on time. (But a step that comes a minute after the one
        // before it, at a slow time speed, finds the clock standing: nothing was known of it.)

        private static readonly object Gate = new object();     // held for a moment at a time: never while anything is worked out
        private static readonly List<Conditions> Line = new List<Conditions>();     // the last few steps, the oldest first
        private static readonly List<Conditions> Spare = new List<Conditions>();    // let go of by everybody, to be written over
        private static long _numbers, _eras;
        private static double _from, _to;       // the clock that is shown goes from the one to the other,
        private static long _began;             // beginning at this tick of the computer's clock,
        private static double _takes;           // in so many seconds (0: it stands at the second)
        private static long _came;              // when the newest step arrived
        private static double _pace = -1.0;     // how fast it runs if it has been told: seconds of the weather's to one of the player's. Under 0: nobody has told, and the two lines above hold

        // How much longer than the time between the last two steps the clock takes over the next stretch, so that a step
        // that comes a little late does not find it standing; the most steps kept; and the most objects kept for later.
        private const double Slack = 1.2;
        private const int LineMost = 5, SpareMost = 2;

        private struct Standing
        {
            public Conditions Old, New;
            public float Share;
            public double Clock, Rate;
        }

        // (For moving pictures outside the game, which keep their own time: the clock that is shown stands where it is put, and says that it runs so fast. Until Clear.)
        private static bool _clockHeld;
        private static double _heldClock, _heldRate;

        internal static void HoldClock(double clock, double rate)
        {
            lock (Gate)
            {
                _clockHeld = true;
                _heldClock = clock;
                _heldRate = rate;
            }
        }

        // (`before`: also for a moment a little before the last thing that was told, as a frame's may be. The clock ran on evenly there.)
        private static double Shown(long ticks, out double rate, bool before = false)
        {
            rate = 0.0;
            if (_pace >= 0.0)
            {
                double at = _from + _pace * Math.Max((ticks - _began) / (double)Stopwatch.Frequency, before ? -0.1 : 0.0);
                if (at >= _to)
                    return _to;
                rate = _pace;
                return at;
            }

            if (_takes <= 0.0)
                return _to;
            double gone = (ticks - _began) / (double)Stopwatch.Frequency / _takes;
            if (gone >= 1.0)
                return _to;
            rate = (_to - _from) / _takes;
            return _from + (_to - _from) * Math.Max(gone, 0.0);
        }

        /// <summary>The model says how fast the clock that is shown is to run from this moment: seconds of the weather's to one of the player's, 0 to stand. It goes on from where it has got to. Nothing happens if what is shown is another weather, or one that was not begun with Begin.</summary>
        internal static void Pace(long key, ulong seed, double pace, long ticks)
        {
            lock (Gate)
            {
                if (_pace < 0.0 || Line.Count == 0 || Line[Line.Count - 1].Key != key || Line[Line.Count - 1].Seed != seed)
                    return;
                _from = Shown(ticks, out _);
                _began = ticks;
                _pace = Math.Max(pace, 0.0);
            }
        }

        /// <summary>For the model that keeps ahead of it: where the clock that is shown stands at a moment, and the clock of the newest step given out. False if nothing of this weather has been.</summary>
        internal static bool Stands(long key, ulong seed, long ticks, out double clock, out double newest)
        {
            lock (Gate)
            {
                clock = newest = 0.0;
                Conditions last = Line.Count > 0 ? Line[Line.Count - 1] : null;
                if (last == null || last.Key != key || last.Seed != seed)
                    return false;
                clock = Shown(ticks, out _);
                newest = last.Clock;
                return true;
            }
        }

        // The clock of the frame that is shown last: every reader in a frame gets this one, also if the model gives out a step or is told another pace meanwhile.
        private static double _frameClock, _frameRate;
        private static long _frameMoment, _frameKey, _frameEra = -1L;
        private static ulong _frameSeed;

        // (Holding Gate.) Where things stand at the moment that the frame shows.
        private static bool StandShown(out Standing now)
        {
            long moment = AsShown.Moment;
            if (_clockHeld || Line.Count == 0 || !AsShown.Runs)
                return Stand(moment, out now);

            Conditions last = Line[Line.Count - 1];
            bool same = _frameEra == _eras && _frameKey == last.Key && _frameSeed == last.Seed;
            if (!same || moment != _frameMoment)
            {
                double clock = Shown(moment, out double rate, true);
                // (It never goes back: where it would by a little, because it is told to run slower, it waits. By much, it is another time.)
                if (same && clock < _frameClock && _frameClock - clock <= 0.1 * Math.Max(rate, _frameRate) + 0.1)
                    clock = Math.Min(_frameClock, last.Clock);
                _frameClock = clock;
                _frameRate = rate;
                _frameMoment = moment;
                _frameKey = last.Key;
                _frameSeed = last.Seed;
                _frameEra = _eras;
            }

            return StandAt(Math.Min(_frameClock, last.Clock), _frameRate, out now);
        }

        // Render-time advection only needs the displayed time. Avoid allocating
        // and holding a ConditionsView for each frame.
        internal static bool TryClock(out long key, out double clock)
        {
            lock (Gate)
            {
                if (StandShown(out Standing now) && now.Old.Weather)
                {
                    key = now.Old.Key;
                    clock = now.Clock;
                    return true;
                }
                key = 0;
                clock = 0.0;
                return false;
            }
        }

        // Where things stand at a moment. (Holding Gate.) False if there is no weather.
        private static bool Stand(long ticks, out Standing now)
        {
            double clock = Shown(ticks, out double rate);
            return StandAt(_clockHeld ? _heldClock : clock, _clockHeld ? _heldRate : rate, out now);
        }

        private static bool StandAt(double clock, double rate, out Standing now)
        {
            now = new Standing();
            if (Line.Count == 0)
                return false;

            now.Clock = clock;
            now.Rate = rate;
            int n = 0;
            while (n < Line.Count - 2 && Line[n + 1].Clock <= now.Clock)
                n++;
            now.Old = Line[n];
            now.New = Line[Math.Min(n + 1, Line.Count - 1)];
            double apart = now.New.Clock - now.Old.Clock;
            now.Share = apart > 0.0 ? (float)MathHelper.Clamp((now.Clock - now.Old.Clock) / apart, 0.0, 1.0) : 0f;
            if (now.Share >= 1f)
            {
                now.Old = now.New;
                now.Share = 0f;
            }
            else if (now.Share <= 0f)
            {
                now.New = now.Old;
            }

            return true;
        }

        // (Holding Gate.)
        private static void LetGo(Conditions one)
        {
            if (--one._holds <= 0 && one._era == _eras && Spare.Count < SpareMost)
                Spare.Add(one);
        }

        internal static void GiveBack(Conditions old, Conditions next)
        {
            if (!old.Weather)
                return;
            lock (Gate)
            {
                LetGo(old);
                LetGo(next);
            }
        }

        /// <summary>
        /// One to be filled. What is in it is left over from some older step: every number of every cell is to be written.
        /// </summary>
        public static Conditions Blank()
        {
            Conditions blank = null;
            long era;
            lock (Gate)
            {
                era = _eras;
                if (Spare.Count > 0)
                {
                    blank = Spare[Spare.Count - 1];
                    Spare.RemoveAt(Spare.Count - 1);
                }
            }

            if (blank == null)
                blank = new Conditions(new Condition[Count]);
            blank._era = era;
            blank._holds = 0;
            blank._packedGood = false;
            blank.FrostKnown = blank.GroundKnown = false;
            blank.Number = 0L;
            return blank;
        }

        /// <summary>
        /// Gives one out, filled: it is put in order (see Finish) and becomes the newest step. Nobody writes to it after.
        /// False if the weather it was made for has been let go of since it was begun (Clear): then it is not given out.
        /// </summary>
        public static bool Publish(Conditions made)
        {
            made.InOrder();
            return Publish(made, Stopwatch.GetTimestamp());
        }

        /// <summary>One of somebody's own, which is never given out: filled as often as is wanted, and put in order with Finish.</summary>
        internal static Conditions Own() => new Conditions(new Condition[Count]);

        // What is done to one before it is given out.
        internal void InOrder()
        {
            Finish();
            // (Made ready for the graphics card here, on the model's thread, if the drawing has lately asked for it. See Packed.)
            if (_packedAsked != 0L && Stopwatch.GetTimestamp() - _packedAsked < 10L * Stopwatch.Frequency)
                Packed();
        }

        // Already put in order, and given out at this moment. (For the new model and the checks, which keep their own time.) `alone`:
        // it takes the place of all the steps there are, so that what is shown is this one, at once. The clock runs on as it does.
        internal static bool Publish(Conditions made, long ticks, bool alone = false)
        {
            lock (Gate)
            {
                if (made._era != _eras)
                    return false;

                made.Number = ++_numbers;
                made._holds = 1;        // (the line's own)
                Conditions newest = Line.Count > 0 ? Line[Line.Count - 1] : null;
                if (newest == null || newest.Key != made.Key || newest.Seed != made.Seed || made.Clock < newest.Clock)
                {
                    // The first step of this weather: there is nothing to go over from.
                    Only(made);
                    _from = _to = made.Clock;
                    _pace = -1.0;
                    _takes = 0.0;
                    _came = ticks;
                    return true;
                }

                if (_pace >= 0.0)
                {
                    // (The clock goes on from where it has got to. Had it come to the last step and stood there, it goes on from there, and not from where it would be by now.)
                    _from = Shown(ticks, out _);
                    _to = made.Clock;
                    _began = ticks;
                }

                if (alone)
                {
                    Only(made);
                    return true;
                }

                if (made.Clock == newest.Clock)
                {
                    // The same moment worked out again, because a setting was moved or more of the ground has been read: it
                    // takes the other's place, and shows as far as that one did.
                    Line[Line.Count - 1] = made;
                    LetGo(newest);
                    return true;
                }

                double shown = Shown(ticks, out _), apart = (ticks - _came) / (double)Stopwatch.Frequency;
                _came = ticks;
                if (_pace < 0.0)
                {
                    _from = shown;
                    _to = made.Clock;
                    _began = ticks;
                    _takes = MathHelper.Clamp(apart, 0.03, 300.0) * Slack;
                }

                Line.Add(made);

                // A step the clock is already past is needed no longer. (If steps come so fast that there are too many still
                // to come, one of those is left out: never one of the two the clock stands between, which would show.)
                // (Nor while the frame that is shown is still before it.)
                if (AsShown.Runs && _frameEra == _eras && _frameKey == made.Key && _frameSeed == made.Seed)
                    shown = Math.Min(shown, _frameClock);
                while (Line.Count > 2 && Line[1].Clock <= shown)
                {
                    LetGo(Line[0]);
                    Line.RemoveAt(0);
                }

                while (Line.Count > LineMost)
                {
                    LetGo(Line[Line.Count - 2]);
                    Line.RemoveAt(Line.Count - 2);
                }

                return true;
            }
        }

        /// <summary>
        /// The first step of a weather whose model says itself how its clock is to go: given out already put in order, as with
        /// Publish. The clock that is shown stands at `clock` now, which is that step's own or before it (until it comes
        /// there, that step is what is shown), and runs at `pace`, seconds of the weather's to one of the player's, until Pace says
        /// otherwise. Whatever was shown before is let go. (`before`: a weather that is taken up as it was seen last has the steps
        /// before this one as well, the oldest first, and then the clock stands between two of them all.)
        /// </summary>
        internal static bool Begin(Conditions made, double clock, double pace, long ticks, List<Conditions> before = null)
        {
            lock (Gate)
            {
                if (made._era != _eras)
                    return false;

                foreach (Conditions one in Line)
                    LetGo(one);
                Line.Clear();
                if (before != null)
                    Line.AddRange(before);
                Line.Add(made);
                foreach (Conditions one in Line)
                {
                    one.Number = ++_numbers;
                    one._holds = 1;
                }

                _from = Math.Min(clock, made.Clock);
                _to = made.Clock;
                _pace = Math.Max(pace, 0.0);
                _takes = 0.0;
                _began = _came = ticks;
                return true;
            }
        }

        // (Holding Gate.) This one takes the place of all the steps there are.
        private static void Only(Conditions made)
        {
            foreach (Conditions one in Line)
                LetGo(one);
            Line.Clear();
            Line.Add(made);
        }

        /// <summary>
        /// The weather has stopped, or is to be another's: from here on there is none, until the next is given out. One still
        /// being filled for the weather that has gone is refused when it comes.
        /// </summary>
        public static void Clear()
        {
            lock (Gate)
            {
                _eras++;
                _clockHeld = false;
                foreach (Conditions one in Line)
                    LetGo(one);
                Line.Clear();
                Spare.Clear();
                _takes = 0.0;
                _pace = -1.0;
            }

            while (Rows.TryTake(out _))
            {
            }
        }

        /// <summary>The clocks of the steps at hand, the oldest first. (One given out may not be among them though its time is still to come: see Publish, where too many come at once.)</summary>
        internal static double[] Clocks()
        {
            lock (Gate)
                return Line.ConvertAll(one => one.Clock).ToArray();
        }

        // (For the checks: how many steps are kept, how many objects stand by, and how many of the steps somebody holds.)
        internal static string Keeps()
        {
            lock (Gate)
            {
                int held = 0;
                foreach (Conditions one in Line)
                    held += one._holds > 1 ? 1 : 0;
                return Line.Count + " steps kept, " + Spare.Count + " objects standing by, " + held + " steps held by somebody";
            }
        }

        // ---- putting one in order before it is given out ------------------------------------------------------------

        // A row of cells to work in, for each thread that wants one.
        private static readonly ConcurrentBag<Condition[]> Rows = new ConcurrentBag<Condition[]>();

        private readonly float[] _rowFloor = new float[Tall], _rowCeiling = new float[Tall], _rowSheet = new float[Tall];
        private readonly int[] _rowBroken = new int[Tall], _rowHeld = new int[Tall], _rowFirst = new int[Tall];

        /// <summary>
        /// Every number is held to what it can be, and one that is not a number is made the least it can be, and counted:
        /// nothing that reads this ever has to ask. Then the poles are evened out. Then the lowest base and the highest top are found.
        ///
        /// Towards a pole the cells of a row get narrower and narrower, and the rows end in a point where five hundred cells
        /// meet. So each row there is averaged along itself over as many cells as make up the width of one at the equator,
        /// and the last row before each pole has one value all the way round: whatever way the pole is crossed, what is read
        /// runs on without a seam. A wind is averaged as a wind and not as two numbers, since east and north point another
        /// way from each cell of such a row: the same wind all round the pole is another pair of numbers in every one.
        /// </summary>
        internal void Finish()
        {
            Parallel.For(0, Tall, () => Rows.TryTake(out Condition[] row) ? row : new Condition[Wide], (y, state, spare) =>
            {
                FinishRow(y, spare);
                return spare;
            }, row => Rows.Add(row));

            Broken = Held = 0;
            FirstBroken = string.Empty;
            Floor = float.MaxValue;
            Ceiling = MaxSheet = 0f;
            for (int y = 0; y < Tall; y++)
            {
                if (_rowBroken[y] > 0 && Broken == 0)
                    FirstBroken = ConditionField.All[_rowFirst[y] % Condition.Numbers].Name + " in column " + _rowFirst[y] / Condition.Numbers + " of row " + y;
                Broken += _rowBroken[y];
                Held += _rowHeld[y];
                Floor = Math.Min(Floor, _rowFloor[y]);
                Ceiling = Math.Max(Ceiling, _rowCeiling[y]);
                MaxSheet = Math.Max(MaxSheet, _rowSheet[y]);
            }

            if (Broken > 0 && !_brokenSaid)
            {
                _brokenSaid = true;
                Plugin.Log("Conditions: " + Broken + " numbers of the weather were not numbers (the first: " + FirstBroken + "). They were put right; this is said once.");
            }
        }

        private static bool _brokenSaid;

        private void FinishRow(int y, Condition[] spareRow)
        {
            int broken = 0, held = 0, first = 0;
            fixed (Condition* start = &Cells[y * Wide], spare = spareRow)
            {
                for (int x = 0; x < Wide; x++)
                {
                    float* one = (float*)(start + x);
                    for (int n = 0; n < Condition.Numbers; n++)
                    {
                        float value = one[n], least = Least[n], most = Most[n];
                        if (value >= least && value <= most)
                            continue;
                        if (float.IsNaN(value) || float.IsInfinity(value))
                        {
                            if (broken++ == 0)
                                first = x * Condition.Numbers + n;
                            one[n] = float.IsPositiveInfinity(value) ? most : Math.Max(least, Math.Min(0f, most));
                            continue;
                        }

                        // (Only what is out by more than rounding is counted.)
                        float over = value < least ? least - value : value - most;
                        if (over > 1e-4f * (most - least))
                            held++;
                        one[n] = value < least ? least : most;
                    }
                }

                // How many cells to either side make up the width of one at the equator; at the last row, all of them.
                bool last = y == 0 || y == Tall - 1;
                int reach = Math.Min((int)(0.5f / Math.Max(CosLat[y], 0.002f)), Wide / 2 - 1);
                if (last || reach >= 1)
                    EvenRow(start, spare, y, last ? -1 : reach);

                float floor = float.MaxValue, ceiling = 0f, sheet = 0f;
                for (int x = 0; x < Wide; x++)
                {
                    Condition* one = start + x;
                    floor = Math.Min(floor, one->Base);
                    sheet = Math.Max(sheet, one->Deck);
                    ceiling = Math.Max(ceiling, Math.Max(one->Top, Math.Max(one->Base + one->Deck, one->HighBase + one->HighDeep)));
                }

                _rowFloor[y] = floor;
                _rowCeiling[y] = ceiling;
                _rowSheet[y] = sheet;
            }

            _rowBroken[y] = broken;
            _rowHeld[y] = held;
            _rowFirst[y] = first;
        }

        // How many cells to either side make up the width of one at the equator in this row (none: 0); at the last row before a pole, all of them (-1).
        internal static int EvenedOver(int y)
        {
            return y == 0 || y == Tall - 1 ? -1 : Math.Min((int)(0.5f / Math.Max(CosLat[y], 0.002f)), Wide / 2 - 1);
        }

        // The same for a few cells that stand in no map, for the storms' own work (CellField.Storms.cs): held to what each number can be,
        internal static void Hold(Condition[] cells, int count)
        {
            fixed (Condition* start = cells)
            {
                float* one = (float*)start;
                for (int at = 0; at < count; at++, one += Condition.Numbers)
                    for (int n = 0; n < Condition.Numbers; n++)
                        one[n] = HeldTo(one[n], n);
            }
        }

        private static float HeldTo(float value, int n)
        {
            float least = Least[n], most = Most[n];
            return value >= least && value <= most ? value : float.IsPositiveInfinity(value) ? most : float.IsNaN(value) || float.IsInfinity(value) ? Math.Max(least, Math.Min(0f, most)) : value < least ? least : most;
        }

        // one of them evened out towards the poles (its winds are left out: WindRow has them),
        internal static void EvenOne(Condition[] cells, int[] slots, int place, out Condition into)
        {
            int y = place / Wide, x = place - y * Wide, reach = EvenedOver(y);
            if (reach == 0)
            {
                into = cells[slots[place]];
                return;
            }

            double* sum = stackalloc double[Condition.Numbers];
            for (int n = 0; n < Condition.Numbers; n++)
                sum[n] = 0.0;
            int from = reach < 0 ? 0 : x - reach, many = reach < 0 ? Wide : 2 * reach + 1;
            fixed (Condition* start = cells, to = &into)
            {
                for (int i = from; i < from + many; i++)
                {
                    float* one = (float*)(start + slots[y * Wide + (i & (Wide - 1))]);
                    for (int n = 0; n < Condition.Numbers; n++)
                        sum[n] += one[n];
                }

                float share = 1f / many;
                for (int n = 0; n < Condition.Numbers; n++)
                    ((float*)to)[n] = (float)(sum[n] * share);
            }
        }

        // and of a whole row the rising air and the wind at cloud height, the wind as a way in the world. (`spare`: room for three rows.)
        internal static void WindRow(int y, float* rises, float* windE, float* windN, float* rise, float* airs, float* spare)
        {
            const int Up = 8;
            float* e = spare + Wide, north = e + Wide;
            for (int x = 0; x < Wide; x++)
            {
                rise[x] = HeldTo(rises[x], Up);
                e[x] = HeldTo(windE[x], Condition.FirstWind);
                north[x] = HeldTo(windN[x], Condition.FirstWind + 1);
            }

            int reach = EvenedOver(y);
            if (reach != 0)
            {
                bool whole = reach < 0;
                int cells = whole ? Wide : 2 * reach + 1;
                double sum = 0.0, a = 0.0, b = 0.0, c = 0.0, cos = CosLat[y], sin = SinLat[y];
                void Add(int x, double sign)
                {
                    double east = sign * e[x], up = sign * north[x];
                    sum += sign * rise[x];
                    a += -SinLon[x] * east - SinLat[y] * CosLon[x] * up;
                    b += CosLat[y] * up;
                    c += CosLon[x] * east - SinLat[y] * SinLon[x] * up;
                }

                for (int i = 0; i < cells; i++)
                    Add(whole ? i : (i - reach + Wide) & (Wide - 1), 1.0);
                float share = 1f / cells;
                for (int x = 0; x < Wide; x++)
                {
                    spare[x] = (float)(sum * share);
                    float east = (float)((-SinLon[x] * a + CosLon[x] * c) * share), up = (float)((-sin * CosLon[x] * a + cos * b - sin * SinLon[x] * c) * share);
                    Vector3 wind = Along(Way(x, y), east, up);
                    airs[x * 3] = wind.X; airs[x * 3 + 1] = wind.Y; airs[x * 3 + 2] = wind.Z;
                    if (!whole)
                    {
                        Add((x + reach + 1) & (Wide - 1), 1.0);
                        Add((x - reach + Wide) & (Wide - 1), -1.0);
                    }
                }

                for (int x = 0; x < Wide; x++)
                    rise[x] = spare[x];
                return;
            }

            for (int x = 0; x < Wide; x++)
            {
                Vector3 wind = Along(Way(x, y), e[x], north[x]);
                airs[x * 3] = wind.X; airs[x * 3 + 1] = wind.Y; airs[x * 3 + 2] = wind.Z;
            }
        }

        private static readonly float[] Least = Array.ConvertAll(ConditionField.All, f => f.Least), Most = Array.ConvertAll(ConditionField.All, f => f.Most);

        // One row averaged along itself, `reach` cells to either side of each (-1: the whole of it, one value all round).
        private static void EvenRow(Condition* row, Condition* spare, int y, int reach)
        {
            const int Sums = Condition.Numbers + 6;         // the numbers as they are, and the two winds as ways in the world
            double* sum = stackalloc double[Sums];
            for (int n = 0; n < Sums; n++)
                sum[n] = 0.0;

            bool whole = reach < 0;
            int cells = whole ? Wide : 2 * reach + 1;
            for (int i = 0; i < cells; i++)
                AddCell(row, whole ? i : (i - reach + Wide) & (Wide - 1), y, 1.0, sum);

            float share = 1f / cells;
            double cos = CosLat[y], sin = SinLat[y];
            for (int x = 0; x < Wide; x++)
            {
                float* into = (float*)(spare + x);
                for (int n = 0; n < Condition.Numbers; n++)
                    into[n] = (float)(sum[n] * share);

                for (int n = 0; n < 2; n++)
                {
                    double* way = sum + Condition.Numbers + n * 3;
                    into[Condition.FirstWind + n * 2] = (float)((-SinLon[x] * way[0] + CosLon[x] * way[2]) * share);
                    into[Condition.FirstWind + n * 2 + 1] = (float)((-sin * CosLon[x] * way[0] + cos * way[1] - sin * SinLon[x] * way[2]) * share);
                }

                if (!whole)
                {
                    AddCell(row, (x + reach + 1) & (Wide - 1), y, 1.0, sum);
                    AddCell(row, (x - reach + Wide) & (Wide - 1), y, -1.0, sum);
                }
            }

            for (int x = 0; x < Wide; x++)
                row[x] = spare[x];
        }

        /// <summary>One plain number to a cell made even towards the poles, as Finish does it with the conditions: each row averaged along itself over the width of a cell at the equator, and the last before each pole all the way round.</summary>
        internal static void Even(float[] field)
        {
            var spare = new float[Wide];
            for (int y = 0; y < Tall; y++)
            {
                bool last = y == 0 || y == Tall - 1;
                int reach = last ? Wide / 2 - 1 : Math.Min((int)(0.5f / Math.Max(CosLat[y], 0.002f)), Wide / 2 - 1), start = y * Wide;
                if (reach < 1)
                    continue;

                double sum = 0.0;
                for (int n = last ? 0 : -reach; n <= (last ? Wide - 1 : reach); n++)
                    sum += field[start + (n & (Wide - 1))];
                for (int x = 0; x < Wide; x++)
                {
                    spare[x] = (float)(sum / (last ? Wide : 2 * reach + 1));
                    if (!last)
                        sum += (double)field[start + ((x + reach + 1) & (Wide - 1))] - field[start + ((x - reach) & (Wide - 1))];
                }

                Array.Copy(spare, 0, field, start, Wide);
            }
        }

        // One cell added to the sums of EvenRow (or taken off them).
        private static void AddCell(Condition* row, int x, int y, double sign, double* sum)
        {
            float* one = (float*)(row + x);
            for (int n = 0; n < Condition.Numbers; n++)
                sum[n] += sign * one[n];

            for (int n = 0; n < 2; n++)
            {
                double east = sign * one[Condition.FirstWind + n * 2], north = sign * one[Condition.FirstWind + n * 2 + 1];
                double* way = sum + Condition.Numbers + n * 3;
                way[0] += -SinLon[x] * east - SinLat[y] * CosLon[x] * north;
                way[1] += CosLat[y] * north;
                way[2] += CosLon[x] * east - SinLat[y] * SinLon[x] * north;
            }
        }

        // ---- as the graphics card is given it -----------------------------------------------------------------------

        /// <summary>How many maps of four numbers the conditions go to the graphics card as: all the numbers but the last, in order.</summary>
        public const int Maps = 6;

        private ushort[] _packed;
        private bool _packedGood;
        private readonly object _packing = new object();
        private static long _packedAsked;

        /// <summary>
        /// This step as half-sized numbers, one map after another, four to a cell; heights and depths in kilometres. It takes
        /// a few milliseconds, so once the drawing has asked for it the model's thread does it before a step is given out,
        /// and the render thread finds it done. (The first time, the render thread does it.) To be read while the step is held.
        /// </summary>
        internal ushort[] Packed()
        {
            lock (_packing)
            {
                if (_packedGood)
                    return _packed;
                if (_packed == null)
                    _packed = new ushort[Count * Maps * 4];

                Parallel.For(0, Tall, y =>
                {
                    fixed (Condition* cells = &Cells[y * Wide])
                    fixed (ushort* packed = _packed)
                    {
                        for (int map = 0; map < Maps; map++)
                        {
                            ushort* into = packed + ((long)map * Count + y * Wide) * 4;
                            float a = InKilometres[map * 4], b = InKilometres[map * 4 + 1], c = InKilometres[map * 4 + 2], d = InKilometres[map * 4 + 3];
                            for (int x = 0; x < Wide; x++)
                            {
                                float* one = (float*)(cells + x) + map * 4;
                                into[x * 4] = Half(one[0] * a);
                                into[x * 4 + 1] = Half(one[1] * b);
                                into[x * 4 + 2] = Half(one[2] * c);
                                into[x * 4 + 3] = Half(one[3] * d);
                            }
                        }
                    }
                });

                _packedGood = true;
                return _packed;
            }
        }

        // (For the checks: whether that has been done to this one.)
        internal bool IsPacked => _packedGood;

        /// <summary>The drawing says it will want the steps to come as Packed gives them.</summary>
        internal static void WantPacked()
        {
            Volatile.Write(ref _packedAsked, Stopwatch.GetTimestamp());
        }

        private static readonly float[] InKilometres = Array.ConvertAll(ConditionField.All, f => f.Metres ? 0.001f : 1f);

        // An ordinary number as the half-sized one the graphics card keeps: the nearest there is, and the most there is for anything past it.
        internal static ushort Half(float value)
        {
            uint bits = *(uint*)&value, sign = (bits >> 16) & 0x8000u, size = bits & 0x7FFFFFFFu;
            if (size >= 0x47800000u)
                return (ushort)(sign | 0x7BFFu);
            if (size < 0x38800000u)
                return (ushort)(sign | (uint)(Math.Abs(value) * 16777216f + 0.5f));        // (the smallest are kept as so many 24ths powers of a half)
            return (ushort)(sign | Math.Min((size - 0x38000000u + 0x1000u) >> 13, 0x7BFFu));
        }

        /// <summary>
        /// The height of freezing in air so warm at the low ground, metres over it. Air cools by about 65 degrees from the
        /// ground to the top of the weather: 6.5 to a kilometre where that is 10 km up, as on Earth. It is told by the weather
        /// depth and not in degrees to a metre, so that a storm's top is ice and its foot is water whatever the depth is set to.
        /// </summary>
        public static float FreezeHeight(float air, float depth)
        {
            return air * (depth / 65f);
        }
    }

    /// <summary>
    /// The weather at one moment, held for reading: the two steps that moment lies between, and how far it is from the one
    /// to the other. It does not change while it is held, so everything read from one view belongs together. On any thread,
    /// and on several at once. Give it back when done (Dispose); it is not to be read after that.
    /// </summary>
    internal sealed class ConditionsView : IDisposable
    {
        /// <summary>The two steps (the same one twice when it stands at a step), and how far from the first to the second, 0 to 1.</summary>
        internal readonly Conditions Old, New;
        internal readonly float Share;

        /// <summary>False if the planet has no weather: At then gives Condition.None.</summary>
        public readonly bool Weather;

        /// <summary>
        /// The weather's clock at this moment, in seconds of the planet's time. It runs evenly, some way behind the model (which
        /// sees to it that the weather is known about half a second of the player's time ahead, and ten seconds of its own at
        /// least: Take at a later moment has it), and never back; whatever lives by the weather's clock goes by this one. And how
        /// fast it is running: so many seconds of it to one of the player's (0 while the weather stands still), for carrying things on until the next look.
        /// </summary>
        public readonly double Clock, Rate;

        /// <summary>The planet: the game's number for it (0 for a made-up one), and what its chance is begun from.</summary>
        public readonly long Key;
        public readonly ulong Seed;

        /// <summary>Metres: the planet's average radius; the radius of its low ground, where heights are measured from; and the weather depth, which sizes are shares of.</summary>
        public readonly float Radius, LowGround, Depth;

        /// <summary>The lowest cloud base and the highest top of anything over the whole planet, metres over the low ground.</summary>
        public readonly float Floor, Ceiling, MaxSheet;

        private int _given;

        internal ConditionsView(Conditions old, Conditions next, float share, double clock, double rate)
        {
            Old = old;
            New = next;
            Share = share;
            Clock = clock;
            Rate = rate;
            Weather = old.Weather;
            Key = old.Key;
            Seed = old.Seed;
            Radius = old.Radius;
            LowGround = old.LowGround;
            Depth = old.Depth + (next.Depth - old.Depth) * share;
            Floor = Math.Min(old.Floor, next.Floor);
            Ceiling = Math.Max(old.Ceiling, next.Ceiling);
            MaxSheet = Math.Max(Math.Max(old.MaxSheet, next.MaxSheet), 0.02f * Depth);
        }

        /// <summary>What the weather is like in a direction from the planet's middle (the world's axes; any length).</summary>
        public Condition At(Vector3 way)
        {
            return Weather ? Conditions.Mixed(Old, New, Share, way) : Condition.None;
        }

        /// <summary>
        /// The wind over a place, a way in the world, m/s, before the ground holds it back (Sky.SurfaceShare does that): at the cloud the
        /// weather's own, at the ground as the ground turns it, between them by `up`, 0 at the ground to 1 at the cloud. `whole`: by how much the ground's
        /// is to be raised to be of the same measure.
        /// </summary>
        public Vector3 WindAt(Vector3 way, float up, float whole)
        {
            if (!Weather)
                return Vector3.Zero;
            Condition air = At(way);
            float east = air.WindE, north = air.WindN;
            if (Old.GroundKnown && New.GroundKnown)
            {
                Conditions.Spot at = Conditions.Find(way);
                float e = Conditions.Beside(Old.GroundE, at), n = Conditions.Beside(Old.GroundN, at);
                if (Share > 0f && !ReferenceEquals(Old, New))
                {
                    e += (Conditions.Beside(New.GroundE, at) - e) * Share;
                    n += (Conditions.Beside(New.GroundN, at) - n) * Share;
                }
                e *= whole;
                n *= whole;
                east = e + (east - e) * up;
                north = n + (north - n) * up;
            }
            return Conditions.Along(Vector3.Normalize(way), east, north);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _given, 1) == 0)
                Conditions.GiveBack(Old, New);
        }
    }
}
