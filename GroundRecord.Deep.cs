using System;
using System.Collections.Generic;
using System.IO;
using VRageMath;

namespace WeatherSurfaces
{
    // How deep the snow of the ground record lies (GroundRecord.cs), for the 3D snow (SnowDeepLies.cs). The painted snow goes by the cover, 0 to 1, as ever, and nothing here changes that.
    //
    // To each cell of the planet and of the finer squares three numbers more, kept beside its cover and moved on by the same weather on the planet's clock:
    //
    //   Water   how much water the snow on it holds, millimetres (which is kilograms to a square metre), on ground as high as the cell lies on the whole,
    //   High    the same at the height of its peaks: it falls there as hard, but it is colder, so more of it is snow and less of that goes,
    //   Pack    how heavy a cubic metre of it is, kilograms: some hundred as it falls in the cold, twice that when it falls warm and wet, up to 400 once it has settled under its own weight.
    //
    // The depth at a height is the water there by the pack. So a millimetre of water falls as a centimetre of loose snow, sinks to a half of that in a day or two, and to a third in weeks.
    //
    // What takes it: warmth, four millimetres of water a day for each degree over freezing, as Land.SnowLasts takes the cover, which it has as ten of them; the air, next to nothing; rain. And no depth may
    // stand where the paint under it has gone bare, or it would be white in the air over brown earth: so as the cover goes thin the depth goes with it, all of it by the time the paint shows holes (Goes).
    //
    // It is kept whether the 3D snow is switched on or off, so that this stands at its right height at once when it is switched on. Where there is a cover and no depth is known (a world from before
    // there was one, or from when it was kept only with the 3D snow on) what lies there is told by the cover and by how cold the place is (Usual).
    internal static partial class GroundRecord
    {
        internal const float WaterAnHour = 5f;      // millimetres of water that the hardest fall there is lays in an hour of the planet's: a heavy snowstorm. (Ordinary steady snow is a tenth to a third of that.)
        internal const float WaterMost = 450f;      // near so many millimetres no more comes to lie: over a metre of settled snow, off which the wind takes what falls
        private const float HandPace = 30f;         // weather set by hand lays so many times as fast: whoever asks for a snowstorm wants to see it rise, and not to wait till tomorrow
        private const float MeltsADegree = 4f;      // millimetres a day
        private const float PackLoose = 100f, PackWet = 200f, PackSettled = 260f, PackHeavy = 420f;     // kilograms to a cubic metre
        internal const float BareUnder = 0.72f, WholeFrom = 0.97f;      // a cover (0 to 1) under which nothing stands any more, and from which on the paint has no say

        /// <summary>The depth of one planet's cells, or of one square's: in the order its other numbers are kept in.</summary>
        internal sealed class Depths
        {
            public readonly float[] Water, High, Pack;

            public Depths(int cells)
            {
                Water = new float[cells];
                High = new float[cells];
                Pack = new float[cells];
                WorkE = new float[cells];
                WorkN = new float[cells];
                Thaw = new float[cells];
            }

            public float[][] All => new[] { Water, High, Pack };

            /// <summary>What the weather has done to its surface (GroundRecord.Worked.cs): the way the wind went that worked it, east and north, times how far, 0 to 1; and how far it has thawed, 0 to 1.</summary>
            public readonly float[] WorkE, WorkN, Thaw;
            public float[][] Face => new[] { WorkE, WorkN, Thaw };
        }

        // ---- the rule for one place ----------------------------------------------------------------------------------

        /// <summary>
        /// The snow at one height moved on: `falls` 0 to 1 as snow, and of it what comes to lie, 0 to 1 (Land.Stays); `cover` the paint's, as it is after the same time; `fades` how many covers have gone from it meanwhile.
        /// Gives how many millimetres were laid.
        /// </summary>
        internal static float Deepen(ref float water, float cover, float lies, float rains, float warmth, float fades, float days, float pace)
        {
            float laid = Math.Max(WaterMost - water, 0f) * (1f - (float)Math.Exp(-lies * WaterAnHour * 24f * days * pace / WaterMost));
            float goes = (warmth > 0f ? MeltsADegree * warmth : 0f) + 0.3f * (float)Math.Exp(Math.Min(warmth, 0f) / 10f) + rains * WaterAnHour * 24f * pace * (0.2f + Math.Max(warmth, 0f) / 80f);
            water = Math.Max(water + laid - goes * days, 0f) * Goes(cover, fades);
            if (!(water > 1e-6f))
                water = 0f;
            return laid;
        }

        // What is left of the depth when the cover has come down to `cover` and has just lost `fades` more: by a curve that is whole at WholeFrom and nothing at BareUnder.
        private static float Goes(float cover, float fades)
        {
            if (cover <= BareUnder)
                return 0f;
            float t = (cover - BareUnder) / (WholeFrom - BareUnder);
            if (t >= 1f || fades <= 0f)
                return 1f;
            float was = Math.Min(t + fades / (WholeFrom - BareUnder), 1f);
            return t * t * (3f - 2f * t) / (was * was * (3f - 2f * was));
        }

        // As it falls.
        private static float Loose(float warmth) => MathHelper.Lerp(PackLoose, PackWet, MathHelper.Clamp((warmth + 4f) / 5f, 0f, 1f));

        /// <summary>The pack moved on: what has just been laid is loose, what lay there has settled. `had`, `laid`: millimetres.</summary>
        internal static float Settled(float pack, float had, float laid, float warmth, bool rains, float days)
        {
            float loose = Loose(warmth);
            if (had <= 0f || pack <= 0f)
                return laid > 0f ? loose : 0f;
            // (Two days or so in the frost, longer the harder it is, some hours in a thaw. Under more of it, heavier.)
            bool wet = warmth > 0f || rains;
            float end = wet ? PackHeavy : PackSettled + 140f * MathHelper.Clamp(had / 300f, 0f, 1f), takes = wet ? 0.35f : 1.8f * (float)Math.Exp(-warmth / 20f);
            if (end > pack)
                pack += (end - pack) * (1f - (float)Math.Exp(-days / takes));
            return (pack * had + loose * laid) / (had + laid);
        }

        /// <summary>What lies where nobody has kept count, millimetres, by the cover and by how cold the place is on the whole of a day: a hand's breadth where it freezes at all, knee-deep in hard frost.</summary>
        internal static float Usual(float cover, float warmth) => cover <= BareUnder ? 0f : Goes(cover, 1f) * (15f + 10f * MathHelper.Clamp(-warmth, 0f, 12f));

        /// <summary>How deep it is at a height: from the cell's own height to that of its peaks, evenly, and beginning at the snow's line where the cell is bare under it. Metres.</summary>
        private static float DepthAt(float water, float high, float pack, float line, float ground, float peaks, float height)
        {
            if (pack <= 0f || water <= 0f && high <= 0f)
                return 0f;
            float from = MathHelper.Clamp(line, ground, peaks - 1f), part = MathHelper.Clamp((height - from) / (peaks - from), -1f, 1f);
            return MathHelper.Clamp(water + (high - water) * part, 0f, WaterMost) / pack;
        }

        internal static float Fresh(float pack) => pack <= 0f ? 0f : MathHelper.Clamp((230f - pack) / 130f, 0f, 1f);

        // ---- all of it moved on --------------------------------------------------------------------------------------

        private const int DeepEvery = 8;            // passes: it changes slowly, and what comes down on a cell is looked at no oftener (Parts)
        private const double DeepLong = 600.0;      // but after so many seconds of the planet's at the latest

        // After the cover has been moved on by as much (GoOn). `all`: at once, however little time has gone.
        private static void Deepen(Ask ask, Looks looks, bool model, bool nothingFalls, in Paces paces, bool all)
        {
            Store store = ask.Store;
            bool lined = model && store.Lined && looks.Surveyed != null;
            if (store.Deep == null)
            {
                if (!model)
                    return;     // (nobody knows how cold it is)
                Begin(store, looks);
            }

            FillSquares(store);
            store.DeepPlayer += paces.Player;
            store.DeepPlanet += paces.Planet;
            store.DeepPasses++;
            if (_layDeep > 0f)
            {
                LayNow(ask, looks, _layDeep, lined);
                _layDeep = 0f;
            }

            if (!all && store.DeepPasses < DeepEvery && store.DeepPlanet < DeepLong)
                return;
            long began = System.Diagnostics.Stopwatch.GetTimestamp();
            Paces by = paces;
            by.Player = (float)store.DeepPlayer;
            by.Planet = (float)store.DeepPlanet;
            store.DeepPlayer = store.DeepPlanet = 0.0;
            store.DeepPasses = 0;
            if (!model)
                by.SnowGoes = ask.HandDries;

            Square[] squares = store.Squares;
            for (int n = 0; n < squares.Length; n++)
                if (squares[n].There)
                    DeepMeans(squares[n], squares[n].Deep, DeepBefore[n]);
            DeepCells(ask, looks, model, lined, nothingFalls, by);
            for (int n = 0; n < squares.Length; n++)
                if (squares[n].There)
                    DeepSquare(ask, looks, n, model, lined, nothingFalls, by);
            store.Worked |= Before(store, WindsOf(ask, looks, model, nothingFalls), OwnSnow(looks));
            for (int n = squares.Length - 1; n >= 0; n--)
                if (squares[n].There)
                    DeepCarry(store, n);
            DeepTook = (System.Diagnostics.Stopwatch.GetTimestamp() - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        }

        /// <summary>How long it took the last time, milliseconds.</summary>
        internal static double DeepTook;

        private static readonly float[][] DeepBefore = MakeBefore();        // (the pass only)
        private static readonly float[] DeepNow = new float[Square.Parents * Square.Parents * 3];

        private static float[][] MakeBefore()
        {
            var made = new float[NearMost][];
            for (int n = 0; n < NearMost; n++)
                made[n] = new float[Square.Parents * Square.Parents * 3];
            return made;
        }

        // One cell. `rise`: how it lies; `peaks`: how high its peaks are.
        private static float DeepCell(Depths deep, int at, in Weather here, float hand, float snow, float foot, float line, in Rise rise, float peaks, bool lined, in Paces by)
        {
            float falls = here.Rain + here.Snow;
            if (falls < Trace && deep.Water[at] <= 0f && deep.High[at] <= 0f)
                return 0f;
            float days = by.Planet / 86400f, pace = 1f + (HandPace - 1f) * hand, had = Math.Max(deep.Water[at], deep.High[at]);
            bool asSet = here.AsSet || by.SnowGoes > 0f;
            float lies = here.Snow >= Trace ? asSet ? here.Snow : here.Snow * Land.Stays(here.Warmth) : 0f, laid = Deepen(ref deep.Water[at], snow, lies, here.Rain, here.Warmth, Fades(here.Warmth, here.Rain, falls, by), days, pace);
            if (lined)
            {
                float warmth = (rise.Zero - peaks) / rise.Degree, snows = asSet ? here.Snow : falls * Land.Cold(warmth), rains = asSet ? here.Rain : falls - snows, cover = SnowAt(snow, foot, line, peaks, Edge * rise.Degree);
                laid = Math.Max(laid, Deepen(ref deep.High[at], cover, snows >= Trace ? asSet ? snows : snows * Land.Stays(warmth) : 0f, rains, warmth, Fades(warmth, rains, falls, by), days, pace));
            }
            else
                deep.High[at] = deep.Water[at];
            deep.Pack[at] = deep.Water[at] <= 0f && deep.High[at] <= 0f ? 0f : Settled(deep.Pack[at], had, laid, deep.Water[at] > 0f || !lined ? here.Warmth : (rise.Zero - peaks) / rise.Degree, here.Rain >= Trace && deep.Water[at] > 0f, days);
            return laid;
        }

        // How many covers of snow have gone in that time (as Step takes them).
        private static float Fades(float warmth, float rains, float falls, in Paces by)
        {
            float goes = falls >= Trace ? 0f : by.SnowGoes > 0f ? by.Player / by.SnowGoes : by.Planet / Land.SnowLasts(warmth);
            return goes + rains * by.Player / by.BuildRain * by.WashesSnow;
        }

        private static float PeaksOf(float ground, float relief, float degree) => ground + Math.Max(relief, 2f * degree);

        private static void DeepCells(Ask ask, Looks looks, bool model, bool lined, bool nothingFalls, in Paces by)
        {
            Store store = ask.Store;
            ByHand hand = nothingFalls ? default : ask.Hand;
            Ways(0f, 0f, LonCos, LonSin, LatCos, LatSin);
            Vector3 camera = ask.Camera;
            Square finer = store.Squares.Length > 0 && store.Squares[0].There ? store.Squares[0] : null;
            int firstX = finer != null ? finer.X / Square.Finer : 0, firstY = finer != null ? finer.Y / Square.Finer : 0;
            Depths deep = store.Deep;
            float[] relief = lined ? looks.Surveyed.Relief : null;
            bool[] own = OwnSnow(looks);
            Winds winds = WindsOf(ask, looks, model, nothingFalls);
            WorkedBefore before = Before(store, winds, own);
            for (int y = 0; y < Tall; y++)
            {
                bool crossed = finer != null && y >= firstY && y < firstY + Square.Parents;
                for (int x = 0, at = y * Wide; x < Wide; x++, at++)
                {
                    if (crossed && ((x - firstX) & (Wide - 1)) < Square.Parents)
                        continue;
                    float byHand = hand.On ? Handed(LatSin[y] * camera.Y + LatCos[y] * (LonCos[x] * camera.X + LonSin[x] * camera.Z)) : 0f;
                    if (!model && byHand <= 0f)
                        continue;
                    Weather here = default;
                    if (model)
                    {
                        here.Warmth = looks.Warmth[at];
                        if (!nothingFalls)
                        {
                            here.Rain = looks.Rain[at];
                            here.Snow = looks.Snow[at];
                        }
                    }

                    if (byHand > 0f)
                        Hand(ref here, hand, byHand, here.Warmth);
                    if (here.Rain + here.Snow < Trace && deep.Water[at] <= 0f && deep.High[at] <= 0f)
                    {
                        if (own != null && own[at])
                            WorkCell(deep, at, here, byHand, 0f, winds.At(at, LatCos[y] * LonCos[x], LatSin[y], LatCos[y] * LonSin[x]), here.Warmth, true, by, before);
                        else
                            deep.WorkE[at] = deep.WorkN[at] = deep.Thaw[at] = 0f;
                        continue;
                    }

                    Rise rise = lined ? RiseOf(looks, at) : default;
                    if (lined)
                        SameAllUp(ref rise, hand, byHand, here);
                    float peaks = lined ? PeaksOf(rise.Ground, relief[at], rise.Degree) : 0f, laid = DeepCell(deep, at, here, byHand, store.Snow[at], store.Foot[at], store.Line[at], rise, peaks, lined, by);
                    WorkCell(deep, at, here, byHand, laid, winds.At(at, LatCos[y] * LonCos[x], LatSin[y], LatCos[y] * LonSin[x]), deep.Water[at] > 0f || deep.High[at] <= 0f || !lined ? here.Warmth : (rise.Zero - peaks) / rise.Degree, own != null && own[at], by, before);
                }
            }
        }

        private static void DeepSquare(Ask ask, Looks looks, int n, bool model, bool lined, bool nothingFalls, in Paces by)
        {
            Store store = ask.Store;
            ByHand hand = nothingFalls ? default : ask.Hand;
            Square one = store.Squares[n], finer = n + 1 < store.Squares.Length && store.Squares[n + 1].There ? store.Squares[n + 1] : null;
            SquareLooks seen = Near(looks)[n];
            Stand(one, seen);
            bool known = model && !nothingFalls && seen.There && looks.NearKey == store.Key && seen.X == one.X && seen.Y == one.Y;
            Vector3 camera = ask.Camera;
            Depths deep = one.Deep;
            float[] relief = lined ? looks.Surveyed.Relief : null;
            bool[] owns = OwnSnow(looks);
            Winds winds = WindsOf(ask, looks, model, nothingFalls);
            WorkedBefore before = Before(store, winds, owns);
            for (int j = 0; j < Square.Side; j++)
            {
                int row = one.Y + j;
                bool crossed = finer != null && row * Square.Finer >= finer.Y && row * Square.Finer < finer.Y + Square.Side;
                for (int i = 0; i < Square.Side; i++)
                {
                    int column = one.X + i;
                    if (crossed && ((column * Square.Finer - finer.X) & (finer.Round - 1)) < Square.Side)
                        continue;
                    int at = Square.At(column, row);
                    float byHand = hand.On ? Handed(seen.LatSin[j] * camera.Y + seen.LatCos[j] * (seen.LonCos[i] * camera.X + seen.LonSin[i] * camera.Z)) : 0f;
                    if (!model && byHand <= 0f)
                        continue;
                    Weather here = default;
                    if (known)
                    {
                        here.Rain = seen.Rain[at];
                        here.Snow = seen.Snow[at];
                    }

                    bool own = owns != null && owns[(column / one.Times & (Wide - 1)) + row / one.Times * Wide];
                    if (byHand <= 0f && here.Rain + here.Snow < Trace && deep.Water[at] <= 0f && deep.High[at] <= 0f && !own)
                    {
                        deep.WorkE[at] = deep.WorkN[at] = deep.Thaw[at] = 0f;
                        continue;
                    }

                    if (model)
                        here.Warmth = WarmthOn(looks, seen, i, j);
                    if (byHand > 0f)
                        Hand(ref here, hand, byHand, here.Warmth);
                    Rise rise = lined ? RiseOf(looks, seen, one, i, j) : default;
                    if (lined)
                        SameAllUp(ref rise, hand, byHand, here);
                    float peaks = lined ? PeaksOf(rise.Ground, Between(relief, seen, i, j), rise.Degree) : 0f, laid = DeepCell(deep, at, here, byHand, one.Snow[at], one.Foot[at], one.Line[at], rise, peaks, lined, by);
                    WorkCell(deep, at, here, byHand, laid, winds.At(seen, i, j), deep.Water[at] > 0f || deep.High[at] <= 0f || !lined ? here.Warmth : (rise.Zero - peaks) / rise.Degree, own, by, before);
                }
            }
        }

        // ---- between the levels ---------------------------------------------------------------------------------------

        // The mean of every sixteen: the water at the two heights, and the pack of what there is.
        private static void DeepMeans(Square of, Depths deep, float[] into)
        {
            for (int j = 0, to = 0; j < Square.Parents; j++)
                for (int i = 0; i < Square.Parents; i++, to += 3)
                {
                    double water = 0.0, high = 0.0, room = 0.0;
                    for (int b = 0; b < Square.Finer; b++)
                    {
                        int from = Square.At(of.X + i * Square.Finer, of.Y + j * Square.Finer + b);
                        for (int a = 0; a < Square.Finer; a++, from++)
                        {
                            water += deep.Water[from];
                            high += deep.High[from];
                            if (deep.Pack[from] > 0f)
                                room += (deep.Water[from] + deep.High[from]) / deep.Pack[from];
                        }
                    }

                    into[to] = (float)(water / 16.0);
                    into[to + 1] = (float)(high / 16.0);
                    into[to + 2] = room > 0.0 ? (float)((water + high) / room) : 0f;
                }
        }

        // What has changed in a square is carried up, as the cover is (Carry): the cell above loses as large a part as they have lost, or gains as much.
        private static void DeepCarry(Store store, int n)
        {
            Square one = store.Squares[n], above = n > 0 ? store.Squares[n - 1] : null;
            Depths to = above == null ? store.Deep : above.Deep;
            float[] before = DeepBefore[n], now = DeepNow;
            DeepMeans(one, one.Deep, now);
            for (int j = 0, from = 0; j < Square.Parents; j++)
                for (int i = 0; i < Square.Parents; i++, from += 3)
                {
                    int at = CellOf(above, one.X / Square.Finer + i & ((above == null ? Wide : above.Round) - 1), one.Y / Square.Finer + j);
                    to.Water[at] = DeepFollows(to.Water[at], before[from], now[from]);
                    to.High[at] = DeepFollows(to.High[at], before[from + 1], now[from + 1]);
                    to.Pack[at] = to.Water[at] <= 0f && to.High[at] <= 0f ? 0f : now[from + 2] > 0f ? now[from + 2] : Math.Max(to.Pack[at], PackLoose);
                    WorkUp(one, to, at, i, j);
                }
        }

        private static float DeepFollows(float cell, float before, float now)
        {
            if (now == before)
                return cell;
            if (Math.Abs(cell - before) < 1e-3f)
                return now;
            return now < before ? cell * now / before : cell + (now - before);
        }

        // A block of sixteen that has just come into a square, from the nine cells above it (Nine, as Lay has them).
        private static void LayDeep(Depths from, Depths into, int at, int first)
        {
            float water = 0f, high = 0f, room = 0f, workE = 0f, workN = 0f, thaw = 0f;
            for (int c = 0; c < 9; c++)
            {
                float counts = Sixteen[first + c];
                int cell = Nine[c];
                workE += from.WorkE[cell] * counts;
                workN += from.WorkN[cell] * counts;
                thaw += from.Thaw[cell] * counts;
                water += from.Water[cell] * counts;
                high += from.High[cell] * counts;
                if (from.Pack[cell] > 0f)
                    room += (from.Water[cell] + from.High[cell]) * counts / from.Pack[cell];
            }

            into.WorkE[at] = workE;
            into.WorkN[at] = workN;
            into.Thaw[at] = thaw;
            into.Water[at] = water > 1e-3f ? water : 0f;
            into.High[at] = high > 1e-3f ? high : 0f;
            into.Pack[at] = room > 0f && (water > 1e-3f || high > 1e-3f) ? (water + high) / room : 0f;
        }

        // The squares that have no depth yet (just made, or taken up from a world kept without) have it from the level above.
        private static void FillSquares(Store store)
        {
            for (int n = 0; n < store.Squares.Length; n++)
            {
                Square one = store.Squares[n], above = n > 0 ? store.Squares[n - 1] : null;
                if (!one.There || one.Deep != null)
                    continue;
                one.Deep = new Depths(Square.Held);
                for (int j = 0; j < Square.Parents; j++)
                    for (int i = 0; i < Square.Parents; i++)
                    {
                        int x = one.X + i * Square.Finer, y = one.Y + j * Square.Finer;
                        for (int b = 0; b < 3; b++)
                            for (int a = 0; a < 3; a++)
                                Nine[a + b * 3] = CellOf(above, x / Square.Finer + a - 1, y / Square.Finer + b - 1);
                        for (int b = 0; b < Square.Finer; b++)
                            for (int a = 0; a < Square.Finer; a++)
                                LayDeep(above == null ? store.Deep : above.Deep, one.Deep, Square.At(x + a, y + b), (a + b * Square.Finer) * 9);
                    }
            }
        }

        // The planet's cells the first time: by what lies there and how cold it is without the sun of the hour.
        private static void Begin(Store store, Looks looks)
        {
            var deep = new Depths(Cells);
            bool lined = store.Lined && looks.Surveyed != null;
            for (int at = 0; at < Cells; at++)
            {
                if (store.Snow[at] <= 0f && (!lined || store.Line[at] >= Nowhere))
                    continue;
                float zero = looks.View != null ? ZeroOfDay(looks.View, looks, at) : looks.Zero[at], ground = looks.Height[at];
                deep.Water[at] = Usual(store.Snow[at], (zero - ground) / looks.Degree);
                float peaks = lined ? PeaksOf(ground, looks.Surveyed.Relief[at], looks.Degree) : ground;
                deep.High[at] = lined ? Usual(SnowAt(store.Snow[at], store.Foot[at], store.Line[at], peaks, Edge * looks.Degree), (zero - peaks) / looks.Degree) : deep.Water[at];
                deep.Pack[at] = deep.Water[at] > 0f || deep.High[at] > 0f ? 300f : 0f;
            }

            store.Deep = deep;
            store.Worked = WorkedBefore.None;
            foreach (Square one in store.Squares)
                one.Deep = null;
        }

        // ---- laid by hand (`/ws snow 3d lay <centimetres>`) ----------------------------------------------------------

        private static volatile float _layDeep;

        /// <summary>So many metres of snow are laid on the ground for some kilometres round the camera, at the next pass: to look at it without waiting for a storm. What the weather does to it from then on is the weather's.</summary>
        internal static void LayDeep(float metres) => _layDeep = MathHelper.Clamp(metres, 0f, 1f);

        private static void LayNow(Ask ask, Looks looks, float metres, bool lined)
        {
            foreach (Square one in ask.Store.Squares)
            {
                if (!one.There)
                    continue;
                for (int at = 0; at < Square.Held; at++)
                {
                    one.Snow[at] = 1f;
                    one.Foot[at] = one.Line[at] = -Nowhere;
                    one.Deep.Pack[at] = 160f;
                    one.Deep.WorkE[at] = one.Deep.WorkN[at] = one.Deep.Thaw[at] = 0f;
                    one.Deep.Water[at] = one.Deep.High[at] = metres * 160f;
                }
            }
        }

        // ---- kept with the rest ---------------------------------------------------------------------------------------

        private const string DeepName = "deep", DeepNames = "deep.";

        private static void PackDeep(Store store, BinaryWriter to)
        {
            if (store.Deep == null)
                return;
            to.Write(DeepName);
            to.Write(20 + Cells * 4 * 3);
            to.Write(store.DeepPlayer);
            to.Write(store.DeepPlanet);
            to.Write(store.DeepPasses);
            foreach (float[] field in store.Deep.All)
                Put(to, field);
            PackWorked(store, to);
            foreach (Square one in store.Squares)
            {
                if (!one.There || one.Deep == null)
                    break;
                to.Write(DeepNames + one.Level);
                to.Write(Square.Held * 4 * 3);
                foreach (float[] field in one.Deep.All)
                    Put(to, field);
                PackWorked(store, one, to);
            }
        }

        // (What is not as it should be is left out: it is told by the cover again.)
        private static void UnpackDeep(Store store, string name, byte[] bytes)
        {
            if (name == DeepName && bytes.Length == 20 + Cells * 4 * 3)
            {
                double player = BitConverter.ToDouble(bytes, 0), planet = BitConverter.ToDouble(bytes, 8);
                var deep = new Depths(Cells);
                if (!(player >= 0.0 && player < 1e9 && planet >= 0.0 && planet < 1e12) || !TakeDeep(bytes, 20, deep))
                    return;
                store.Deep = deep;
                store.DeepPlayer = player;
                store.DeepPlanet = planet;
                store.DeepPasses = BitConverter.ToInt32(bytes, 16);
            }
            else if (name.StartsWith(DeepNames, StringComparison.Ordinal) && int.TryParse(name.Substring(DeepNames.Length), out int level) && level >= 1 && level <= store.Squares.Length && bytes.Length == Square.Held * 4 * 3)
            {
                var deep = new Depths(Square.Held);
                if (store.Deep != null && TakeDeep(bytes, 0, deep))
                    store.Squares[level - 1].Deep = deep;
            }
        }

        private static bool TakeDeep(byte[] bytes, int from, Depths into)
        {
            foreach (float[] field in into.All)
            {
                System.Buffer.BlockCopy(bytes, from, field, 0, field.Length * 4);
                from += field.Length * 4;
                foreach (float number in field)
                    if (!(number >= 0f && number <= 2000f))
                        return false;
            }

            return true;
        }

        // ---- told -----------------------------------------------------------------------------------------------------

        /// <summary>
        /// The snow round the camera at one moment: how deep, how whole the paint under it is, and how fresh, at evenly spread places of the frame of measure and at evenly spread heights over the low ground.
        /// Never changed once given out. (The ground's own heights are not in it: the shader has those.)
        /// </summary>
        internal sealed class DeepTable
        {
            public const int Across = 41, Up = 16;
            public const float Step = 32f;              // metres from one place to the next: 640 m to every side
            public SnowFrame Frame;                     // by which frame of measure: read by way of it, it is good in the one laid after that too
            public int FirstX, FirstY, FirstZ;          // the first place, in steps from the frame's origin, and the first height, in steps over the low ground
            public float StepUp;                        // metres from one height to the next
            public float LowRadius;                     // what the heights are over
            public Vector4[] Works = new Vector4[Across * Across];      // of each place: xy = the way the wind went that worked the snow, along that frame's axes, times how far, 0 to 1; z = how far it has thawed (GroundRecord.Worked.cs)
            public Vector4[] Lies;     // x = metres, y = cover 0 to 1, z = how fresh, w = metres that are to be seen of it (Seen)
            public int Changed;                         // rises when it says something else, to be seen, than before: what has been made by it is to be made again
        }

        /// <summary>How much of a depth is to be seen where the paint covers so much: none where there are holes in it. (Snow3dLies.hlsl has the same, with the slope in the cover.)</summary>
        internal static float Seen(float depth, float cover)
        {
            float t = MathHelper.Clamp((cover - 0.78f) / 0.10f, 0f, 1f);
            return depth * t * t * (3f - 2f * t);
        }

        /// <summary>For the pass, once it is done with the store: what lies at a place (a direction) and so many heights, into `into` from `to` on. Needs the store's own thread.</summary>
        internal sealed class DeepReader
        {
            private readonly Store _store;
            private readonly Looks _looks;
            private readonly Square _square;
            private readonly bool _lined;
            private readonly float _edge, _degree;
            private readonly float[] _w = new float[9], _water = new float[9], _high = new float[9], _pack = new float[9], _snow = new float[9], _foot = new float[9], _line = new float[9], _ground = new float[9], _peaks = new float[9];
            private readonly Dictionary<int, Vector2> _lies = new Dictionary<int, Vector2>();

            internal DeepReader(Store store, Looks looks)
            {
                _store = store;
                _looks = looks;
                _lined = store.Lined && looks != null && looks.Key == store.Key && looks.Surveyed != null;
                _degree = _lined ? looks.Degree : 1f;
                _edge = Math.Max(Edge * _degree, 0.01f);
                foreach (Square one in store.Squares)
                    if (one.There && one.Deep != null)
                        _square = one;
            }

            /// <summary>What makes a degree, metres up.</summary>
            internal float Degree => _degree;

            internal bool Read(Vector3 way, float low, float step, int count, Vector4[] into, int to)
            {
                Around(way, out double u, out double v);
                int times = _square != null ? _square.Times : 1;
                double x = u * times, y = v * times;
                int column = (int)Math.Floor(x), row = (int)Math.Floor(y);
                Vector3 columns = Three((float)(x - column)), rows = Three((float)(y - row));
                Depths deep = _square != null ? _square.Deep : _store.Deep;
                bool any = false;
                for (int b = 0, c = 0; b < 3; b++)
                    for (int a = 0; a < 3; a++, c++)
                    {
                        int cx = column + a - 1, cy = row + b - 1, at = CellOf(_square, cx, cy);
                        _w[c] = columns.GetDim(a) * rows.GetDim(b);
                        _water[c] = deep.Water[at];
                        _high[c] = deep.High[at];
                        _pack[c] = deep.Pack[at];
                        any |= _pack[c] > 0f;
                        _snow[c] = _square != null ? _square.Snow[at] : _store.Snow[at];
                        if (!_lined)
                            continue;
                        _foot[c] = _square != null ? _square.Foot[at] : _store.Foot[at];
                        _line[c] = _square != null ? _square.Line[at] : _store.Line[at];
                        if (_square == null)
                        {
                            _ground[c] = _looks.Height[at];
                            _peaks[c] = PeaksOf(_ground[c], _looks.Surveyed.Relief[at], _degree);
                            continue;
                        }

                        int key = (cx & (_square.Round - 1)) + _square.Round * MathHelper.Clamp(cy, 0, _square.Down - 1);
                        if (!_lies.TryGetValue(key, out Vector2 stands))
                        {
                            stands.X = Between(_looks.Height, _square, cx & (_square.Round - 1), MathHelper.Clamp(cy, 0, _square.Down - 1));
                            stands.Y = PeaksOf(stands.X, Between(_looks.Surveyed.Relief, _square, cx & (_square.Round - 1), MathHelper.Clamp(cy, 0, _square.Down - 1)), _degree);
                            _lies[key] = stands;
                        }

                        _ground[c] = stands.X;
                        _peaks[c] = stands.Y;
                    }

                for (int k = 0; k < count; k++)
                {
                    float depth = 0f, cover = 0f, fresh = 0f, height = low + k * step;
                    if (any)
                        for (int c = 0; c < 9; c++)
                        {
                            float at = _lined ? DepthAt(_water[c], _high[c], _pack[c], _line[c], _ground[c], _peaks[c], height) : _pack[c] > 0f ? _water[c] / _pack[c] : 0f;
                            cover += _w[c] * (_lined ? SnowAt(_snow[c], _foot[c], _line[c], height, _edge) : _snow[c]);
                            depth += _w[c] * at;
                            fresh += _w[c] * at * Fresh(_pack[c]);
                        }
                    into[to + k] = new Vector4(depth, cover, depth > 1e-5f ? fresh / depth : 0f, Seen(depth, cover));
                }

                return any;
            }

            /// <summary>What the weather has done to the surface at a place: east and north, and thawed (Depths.Face).</summary>
            internal Vector3 Worked(Vector3 way)
            {
                Around(way, out double u, out double v);
                int times = _square != null ? _square.Times : 1;
                double x = u * times, y = v * times;
                int column = (int)Math.Floor(x), row = (int)Math.Floor(y);
                Vector3 columns = Three((float)(x - column)), rows = Three((float)(y - row)), sum = Vector3.Zero;
                Depths deep = _square != null ? _square.Deep : _store.Deep;
                for (int b = 0; b < 3; b++)
                    for (int a = 0; a < 3; a++)
                    {
                        int at = CellOf(_square, column + a - 1, row + b - 1);
                        sum += new Vector3(deep.WorkE[at], deep.WorkN[at], deep.Thaw[at]) * (columns.GetDim(a) * rows.GetDim(b));
                    }

                return sum;
            }

            /// <summary>Whether the planet's own ground round a place is snow anywhere, by the survey of it.</summary>
            internal bool OwnSnow(Vector3 way)
            {
                GroundSurvey survey = GroundSurvey.Of(_store.Key);
                if (survey == null)
                    return false;
                Around(way, out double u, out double v);
                for (int b = -1; b <= 1; b++)
                    for (int a = -1; a <= 1; a++)
                    {
                        GroundSurface[] all = survey.Surfaces;
                        int what = survey.What[CellOf(null, (int)Math.Floor(u) + a, (int)Math.Floor(v) + b)];
                        if (what < all.Length && GroundWords.SnowShare(all[what].Name, all[what].Label) > 0.5f)
                            return true;
                    }

                return false;
            }
        }
    }
}
