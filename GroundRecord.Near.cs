using System;
using System.IO;
using VRageMath;

namespace WeatherSurfaces
{
    // The finer levels of the ground record (GroundRecord.cs): squares of small cells round the camera, so that where a
    // shower has passed the edge of its track is sharp when you stand at it.
    //
    // The planet's own cells are 1/256 of the way from pole to pole. The first level below them has cells a quarter as wide,
    // the next a quarter of those, and of each level there is only a square of 128 by 128 cells under the camera: on a 60 km
    // planet cells of 184 m for 12 km to every side, and of 46 m for 3 km. There are as many levels as it takes to get under
    // 60 m, and no more than NearMost. (A planet of 1,000 km would want four. Nobody has been on one yet, so there are two;
    // the shader and its constants are written for four, and NearMost is the only number to change.)
    //
    // The cells of every level lie on lines of longitude and latitude that belong to the planet. The camera moves only which
    // of them are kept, and nothing that lies on the ground goes by where it is:
    //
    //   - Every piece of ground has one owner, the finest level that covers it. Only the owner's cells are changed by the weather.
    //   - What changes in them is carried up at once, level by level, to the planet's own cells: one of those is the mean of
    //     what it covers. So nothing is lost when a square moves on, and whoever looks from far off sees the same snow.
    //   - A square moves by whole cells of the level above it. What stays in it stays to the last bit, for a cell is always kept
    //     in the same place, whatever the square's edge is. What comes in begins as it was read on the level above.
    //   - What falls on a cell is asked of the same rule as for the planet's cells (Comes), only at more places.
    //
    // In one thing this is not what was first drawn up. Ground that came into a square was to be given sixteen values whose
    // mean is the cell above, to the last bit. But the edge of lying snow is mostly a full cell beside an empty one, and then
    // there is only one way to do that: sixteen full ones beside sixteen empty ones, and the snow near the camera would have
    // ended in hard squares 740 m wide. So it begins as it looks (the soft reading between the cells that everybody has of the
    // level above), and from then on the cell above follows how its sixteen change, and not what they are (Follows): not at
    // all while they do not change, and exactly their mean once they have all been covered or cleared once.
    internal static partial class GroundRecord
    {
        /// <summary>How many finer levels there are at the most. (The shader can read four: WS_NEAR_MOST in Shaders\Overlay.hlsli.)</summary>
        internal const int NearMost = 2;

        private const double NearFine = 60.0;       // metres: levels are added until the smallest cells are under this

        // A square is laid anew when the camera is so many of its cells from its middle. What is drawn from it ends 56 of its 64
        // cells off (NearEnds), so its edge is never seen, and to and fro over the edge of a cell does not set it moving.
        private const double Slack = 5.0;

        /// <summary>One finer level: the square of it that is kept. Part of a planet's store; written by the pass alone.</summary>
        internal sealed class Square
        {
            public const int Side = 128, Finer = 4, Parents = Side / Finer, Held = Side * Side;

            public readonly int Level;          // 1: the first below the planet's own
            public readonly int Times;          // how many of its cells go to one of the planet's, each way
            public readonly int Round, Down;    // how many of them it would take round the planet, and from pole to pole

            public bool There;                  // it has been laid somewhere
            public int X, Y;                    // its first column and its first row, counted round the planet and from the north pole: always the first of one of the cells above

            // The cell in column x and row y is kept at x mod 128 + (y mod 128) * 128, wherever the square lies.
            public readonly float[] Wet = new float[Held], Snow = new float[Held], Dust = new float[Held];
            public readonly float[] LooseSnow = new float[Held];
            public readonly float[] Foot = new float[Held], Line = new float[Held];     // (as on the planet's cells, and as there nothing until the planet is Lined)
            internal Depths Deep;               // how deep the snow lies on it (GroundRecord.Deep.cs), or null
            internal bool Lined;                // (while bytes are taken up: they were among them)

            internal readonly float[] Before = new float[Parents * Parents * 4];    // the mean of each sixteen, wet, snow, dust and loose snow, as it was before they were moved on
            internal readonly float[] BeforeLines = new float[Parents * Parents * 2];    // and of the foot and the line of their snow

            public Square(int level)
            {
                Level = level;
                Times = 1 << 2 * level;
                Round = GroundRecord.Wide * Times;
                Down = GroundRecord.Tall * Times;
            }

            public static int At(int column, int row) => (column & (Side - 1)) + (row & (Side - 1)) * Side;

            /// <summary>Whether a column and a row are in it. (The columns go round the planet.)</summary>
            public bool Has(int column, int row) => There && ((column - X) & (Round - 1)) < Side && row >= Y && row < Y + Side;
        }

        /// <summary>How hard it comes down on the cells of one square. Not part of the store: it can be asked again at any time.</summary>
        internal sealed class SquareLooks
        {
            public bool There;                  // the two below are of the square as it lies at X and Y
            public int X, Y;
            public readonly float[] Rain = new float[Square.Held], Snow = new float[Square.Held];

            // How its columns and rows, counted from the first, stand to the planet's cells: the two nearest, and how far from the first
            // to the second; and the sines and cosines a direction is made of, for the middles of them and for the spots looked at.
            public int StandX = -1, StandY = -1, StandTimes;
            public readonly int[] West = new int[Square.Side], East = new int[Square.Side], Up = new int[Square.Side], Under = new int[Square.Side];
            public readonly float[] Across = new float[Square.Side], Below = new float[Square.Side];
            public readonly float[] LonCos = new float[Square.Side], LonSin = new float[Square.Side], LatCos = new float[Square.Side], LatSin = new float[Square.Side];
            public readonly float[] SpotLonCos = new float[Square.Side], SpotLonSin = new float[Square.Side], SpotLatCos = new float[Square.Side], SpotLatSin = new float[Square.Side];
            public readonly bool[] Busy = new bool[Square.Parents * Square.Parents];   // for each sixteen: something is coming down round about
        }

        // The places of one row that are asked about together.
        internal sealed class Places
        {
            public readonly Vector3[] Ways = new Vector3[Square.Side];
            public readonly int[] Cell = new int[Square.Side];      // which cell of the planet's each lies in
            public readonly int[] Into = new int[Square.Side];      // and where its own is kept
            public readonly float[] Ease = new float[Square.Side];  // how much of what is found counts against what was known
            public readonly float[] Snowy = new float[Square.Side], Steady = new float[Square.Side], Drizzle = new float[Square.Side], Low = new float[Square.Side], Falls = new float[Square.Side];
            public readonly CloudHere[] Here = new CloudHere[Square.Side];      // what the new cloud's cells say of each
        }

        /// <summary>How many finer levels a planet of this size has.</summary>
        internal static int LevelsFor(float radius)
        {
            double cell = Math.PI * radius / Tall / Square.Finer;
            int levels = 1;
            for (; levels < NearMost && cell > NearFine; levels++)
                cell /= Square.Finer;
            return levels;
        }

        // ---- where the squares lie ---------------------------------------------------------------------------------

        /// <summary>The squares brought to where the camera is. Where nothing falls it changes nothing that lies anywhere.</summary>
        private static void Accompany(Ask ask, Looks looks)
        {
            Store store = ask.Store;
            int levels = Math.Min(LevelsFor(store.Radius), ask.Near);
            if (store.Squares.Length != levels)
            {
                var squares = new Square[levels];
                for (int n = 0; n < levels; n++)
                    squares[n] = n < store.Squares.Length ? store.Squares[n] : new Square(n + 1);
                store.Squares = squares;
            }

            Around(ask.Camera, out double u, out double v);
            for (int n = 0; n < levels; n++)
            {
                Square one = store.Squares[n];
                double x = u * one.Times, y = v * one.Times;
                int column = ((int)Math.Floor(x / Square.Finer + 0.5) - Square.Parents / 2) * Square.Finer & (one.Round - 1);
                int row = MathHelper.Clamp((int)Math.Floor(y / Square.Finer + 0.5) - Square.Parents / 2, 0, one.Down / Square.Finer - Square.Parents) * Square.Finer;
                // (At a pole it ends, and the camera comes nearer to its edge than its middle. Going round there it is laid anew as anywhere.)
                if (one.There && Math.Abs(Off(x - one.X, one.Round)) <= Slack && (Math.Abs(y - one.Y - Square.Side / 2) <= Slack || row == one.Y))
                    continue;
                if (!one.There || column != one.X || row != one.Y)
                    Lay(store, looks, n, column, row);
            }
        }

        // How far a place is from the middle of a square, in columns, the short way round the planet (`x`: counted from its first).
        private static double Off(double x, int round)
        {
            x = x - Square.Side / 2;
            return x - Math.Floor(x / round + 0.5) * round;
        }

        // The square of one level laid at another place. What was in it and still is stays as it is; the rest is given what is read there on the level above.
        private static void Lay(Store store, Looks looks, int n, int column, int row)
        {
            Square one = store.Squares[n], above = n > 0 ? store.Squares[n - 1] : null;
            float[] wet = above == null ? store.Wet : above.Wet, snow = above == null ? store.Snow : above.Snow, dust = above == null ? store.Dust : above.Dust;
            float[] loose = above == null ? store.LooseSnow : above.LooseSnow;
            float[] foot = above == null ? store.Foot : above.Foot, line = above == null ? store.Line : above.Line;
            Depths deep = above == null ? store.Deep : above.Deep;
            bool lined = store.Lined && looks.Surveyed != null;
            for (int j = 0; j < Square.Parents; j++)
            for (int i = 0; i < Square.Parents; i++)
            {
                int x = column + i * Square.Finer, y = row + j * Square.Finer;
                if (one.Has(x, y))
                    continue;

                // (The nine cells above that it is read between: as everybody reads them, Three.)
                for (int b = 0; b < 3; b++)
                    for (int a = 0; a < 3; a++)
                        Nine[a + b * 3] = CellOf(above, x / Square.Finer + a - 1, y / Square.Finer + b - 1);
                for (int b = 0; b < Square.Finer; b++)
                for (int a = 0; a < Square.Finer; a++)
                {
                    float isWet = 0f, isSnow = 0f, isDust = 0f, isLoose = 0f;
                    for (int c = 0; c < 9; c++)
                    {
                        float counts = Sixteen[(a + b * Square.Finer) * 9 + c];
                        isWet += wet[Nine[c]] * counts;
                        isSnow += snow[Nine[c]] * counts;
                        isDust += dust[Nine[c]] * counts;
                        isLoose += loose[Nine[c]] * counts;
                    }

                    int at = Square.At(x + a, y + b);
                    one.Wet[at] = Whole(isWet);
                    one.Snow[at] = Whole(isSnow);
                    one.Dust[at] = Whole(isDust);
                    if (lined)
                        LayLines(looks, one, (x + a) & (one.Round - 1), y + b, snow, foot, line, (a + b * Square.Finer) * 9, at);
                    one.LooseSnow[at] = lined && one.Line[at] < Nowhere ? Whole(isLoose) : Math.Min(one.Snow[at], isLoose);
                    if (one.Deep != null && deep != null)
                        LayDeep(deep, one.Deep, at, (a + b * Square.Finer) * 9);
                }
            }

            one.X = column;
            one.Y = row;
            one.There = true;
        }

        private static readonly int[] Nine = new int[9];        // (the pass only)
        private static readonly float[] Sixteen = MakeSixteen();    // how much each of the nine cells above counts for at the middle of each of the sixteen

        private static float[] MakeSixteen()
        {
            var made = new float[Square.Finer * Square.Finer * 9];
            for (int b = 0; b < Square.Finer; b++)
            for (int a = 0; a < Square.Finer; a++)
            {
                Vector3 columns = Three((a + 0.5f) / Square.Finer), rows = Three((b + 0.5f) / Square.Finer);
                for (int c = 0; c < 9; c++)
                    made[(a + b * Square.Finer) * 9 + c] = columns.GetDim(c % 3) * rows.GetDim(c / 3);
            }

            return made;
        }

        // (Nine parts of nothing are nothing, and nine parts of a full cover are to be one: their weights come to 1 but for the last digit.)
        private static float Whole(float v) => v < 1e-5f ? 0f : v > 1f - 1e-5f ? 1f : v;

        // Where a cell of the planet's own level is kept (`of` null), or of a square: the nearest there is in it, for one that is not.
        private static int CellOf(Square of, int column, int row)
        {
            if (of == null)
            {
                // (Over a pole the next row is the same one on the far side.)
                if (row < 0 || row >= Tall)
                {
                    row = row < 0 ? -1 - row : 2 * Tall - 1 - row;
                    column += Wide / 2;
                }

                return (column & (Wide - 1)) + row * Wide;
            }

            int along = (column - of.X) & (of.Round - 1);
            if (along >= Square.Side)
                column = along < of.Round / 2 ? of.X + Square.Side - 1 : of.X;
            return Square.At(column, MathHelper.Clamp(row, of.Y, of.Y + Square.Side - 1));
        }

        // ---- what comes down on them -------------------------------------------------------------------------------

        // How the square's columns and rows stand to the planet's cells. (Only worked out again when it has moved.)
        private static void Stand(Square one, SquareLooks seen)
        {
            if (seen.StandX == one.X && seen.StandY == one.Y && seen.StandTimes == one.Times)
                return;
            for (int n = 0; n < Square.Side; n++)
            {
                double x = (one.X + n + 0.5) / one.Times, y = (one.Y + n + 0.5) / one.Times;
                int west = (int)Math.Floor(x - 0.5), up = (int)Math.Floor(y - 0.5);
                seen.West[n] = west & (Wide - 1);
                seen.East[n] = (west + 1) & (Wide - 1);
                seen.Across[n] = (float)(x - 0.5 - west);
                seen.Up[n] = Math.Max(up, 0) * Wide;
                seen.Under[n] = Math.Min(up + 1, Tall - 1) * Wide;
                seen.Below[n] = (float)(y - 0.5 - up);
            }

            Spots(one, 0f, 0f, seen.LonCos, seen.LonSin, seen.LatCos, seen.LatSin);
            seen.StandX = one.X;
            seen.StandY = one.Y;
            seen.StandTimes = one.Times;
        }

        // As Ways, for the columns and the rows of a square.
        private static void Spots(Square one, float acrossBy, float downBy, float[] lonCos, float[] lonSin, float[] latCos, float[] latSin)
        {
            for (int n = 0; n < Square.Side; n++)
            {
                double lon = (one.X + n + 0.5 + acrossBy) / one.Round * Math.PI * 2.0 - Math.PI, lat = (0.5 - (one.Y + n + 0.5 + downBy) / one.Down) * Math.PI;
                lonCos[n] = (float)Math.Cos(lon);
                lonSin[n] = (float)Math.Sin(lon);
                latCos[n] = (float)Math.Cos(lat);
                latSin[n] = (float)Math.Sin(lat);
            }
        }

        // One of the numbers that are known of the planet's cells, between the four nearest to a square's cell (its column and row counted from the first).
        private static float Between(float[] of, SquareLooks seen, int i, int j)
        {
            int west = seen.West[i], east = seen.East[i], up = seen.Up[j], under = seen.Under[j];
            float across = seen.Across[i], top = of[up + west] + (of[up + east] - of[up + west]) * across, bottom = of[under + west] + (of[under + east] - of[under + west]) * across;
            return top + (bottom - top) * seen.Below[j];
        }

        // How warm the ground is on a cell of a square: the height of freezing is one even field over hill and valley, and it is as much
        // colder or warmer than that as the land goes up or down from one of the planet's cells to the next.
        private static float WarmthOn(Looks looks, SquareLooks seen, int i, int j)
        {
            return (Between(looks.Zero, seen, i, j) - Between(looks.Height, seen, i, j)) / looks.Degree;
        }

        // How fast things dry and blow off on the planet's cells round a square, to be read between them.
        private static void AirsRound(Ask ask, Looks looks, Square one)
        {
            for (int y = Math.Max(one.Y / one.Times - 1, 0); y <= Math.Min((one.Y + Square.Side - 1) / one.Times + 1, Tall - 1); y++)
                for (int n = one.X / one.Times - 1; n <= (one.X + Square.Side - 1) / one.Times + 1; n++)
                    Airs(ask, looks, (n & (Wide - 1)) + y * Wide);
        }

        // How hard it comes down on the cells of the squares: as Look has it for the planet's, one row in so many at a time, each
        // time at another spot of the cell, and what has just come into a square at once. Only where something is coming down on the
        // planet's cells round about, which in fair weather is nowhere.
        //
        // With the planet's clock running fast a shower crosses more than a few of the small cells between two looks. Looked at
        // like that, it would leave a row of stamps of its own outline on the ground. A level that cannot keep up takes what the
        // level above it is getting, eased from one cell to the next.
        //
        // (`gone`: seconds of the planet's since the last pass. After Look, and after the squares have been laid.)
        private static void LookNear(Ask ask, Looks looks, ConditionsView view, float gone)
        {
            Store store = ask.Store;
            SquareLooks[] near = Near(looks);
            if (looks.NearKey != store.Key)
            {
                foreach (SquareLooks one in near)
                    one.There = false;
                looks.NearKey = store.Key;
            }

            Places places = looks.Asked ?? (looks.Asked = new Places());
            Condition[] old = view.Old.Cells, next = view.New.Cells;
            float share = view.Share, amount = ask.Use.PrecipDensity;
            for (int n = 0; n < store.Squares.Length; n++)
            {
                Square one = store.Squares[n];
                SquareLooks seen = near[n];
                Stand(one, seen);
                bool moved = !seen.There || seen.X != one.X || seen.Y != one.Y;
                float cell = MathHelper.Pi * store.Radius / one.Down;
                int parts = Parts, round = looks.Round - 1;
                while (parts > 1 && parts * gone * 15f > 2.5f * cell)
                    parts /= 2;
                bool behind = parts * gone * 15f > 2.5f * cell;
                int turn = round / parts + 1;
                if (!behind)
                    Spots(one, (float)((0.5 + turn * 0.7548776662) % 1.0 - 0.5), (float)((0.5 + turn * 0.5698402910) % 1.0 - 0.5), seen.SpotLonCos, seen.SpotLonSin, seen.SpotLatCos, seen.SpotLatSin);

                for (int j = 0; j < Square.Parents; j++)
                    for (int i = 0; i < Square.Parents; i++)
                        seen.Busy[i + j * Square.Parents] = Busy(looks, (one.X + i * Square.Finer) / one.Times, (one.Y + j * Square.Finer) / one.Times);

                for (int j = 0; j < Square.Side; j++)
                {
                    int row = one.Y + j, count = 0;
                    bool due = behind || row % parts == round % parts, had = seen.There && row >= seen.Y && row < seen.Y + Square.Side;
                    if (!due && !moved)
                        continue;
                    for (int i = 0; i < Square.Side; i++)
                    {
                        bool fresh = moved && !(had && ((one.X + i - seen.X) & (one.Round - 1)) < Square.Side);
                        if (!due && !fresh)
                            continue;
                        int at = Square.At(one.X + i, row);
                        if (!seen.Busy[i / Square.Finer + j / Square.Finer * Square.Parents])
                        {
                            seen.Rain[at] = seen.Snow[at] = 0f;
                            continue;
                        }

                        if (behind)
                        {
                            seen.Rain[at] = n == 0 ? Between(looks.Rain, seen, i, j) : Above(store.Squares[n - 1], near[n - 1].Rain, one.X + i, row);
                            seen.Snow[at] = n == 0 ? Between(looks.Snow, seen, i, j) : Above(store.Squares[n - 1], near[n - 1].Snow, one.X + i, row);
                            continue;
                        }

                        // CloudAsk reads the conditions at the spot itself. Only the checks need the
                        // separate interpolation between the four cells nearest this square's cell.
                        if (!ask.NewCloud)
                        {
                            int west = seen.West[i], east = seen.East[i], up = seen.Up[j], under = seen.Under[j];
                            float across = seen.Across[i], below = seen.Below[j], steady = 0f, drizzle = 0f, low = 0f;
                            for (int c = 0; c < 4; c++)
                            {
                                int from = (c < 2 ? up : under) + ((c & 1) == 0 ? west : east);
                                float counts = ((c & 1) == 0 ? 1f - across : across) * (c < 2 ? 1f - below : below);
                                ref Condition a = ref old[from], b = ref next[from];
                                steady += (a.Steady + (b.Steady - a.Steady) * share) * counts;
                                drizzle += (a.Drizzle + (b.Drizzle - a.Drizzle) * share) * counts;
                                low += (a.Low + (b.Low - a.Low) * share) * counts;
                            }

                            places.Steady[count] = steady;
                            places.Drizzle[count] = drizzle;
                            places.Low[count] = low;
                        }

                        places.Ways[count] = new Vector3(seen.SpotLatCos[j] * seen.SpotLonCos[i], seen.SpotLatSin[j], seen.SpotLatCos[j] * seen.SpotLonSin[i]);
                        places.Cell[count] = ((one.X + i) / one.Times & (Wide - 1)) + row / one.Times * Wide;
                        places.Into[count] = at;
                        places.Ease[count] = fresh ? 1f : 0.5f;      // (eased over two looks or so, as on the planet's cells)
                        places.Snowy[count] = Land.Cold(WarmthOn(looks, seen, i, j));
                        count++;
                    }

                    if (count == 0)
                        continue;
                    ComesOn(ask, looks, places, count, amount, view);
                    looks.AskedFor += count;
                    for (int c = 0; c < count; c++)
                    {
                        int at = places.Into[c];
                        float snows = places.Falls[c] * places.Snowy[c], rains = places.Falls[c] - snows;
                        seen.Rain[at] += (rains - seen.Rain[at]) * places.Ease[c];
                        seen.Snow[at] += (snows - seen.Snow[at]) * places.Ease[c];
                    }
                }

                seen.X = one.X;
                seen.Y = one.Y;
                seen.There = true;
            }
        }

        private static SquareLooks[] Near(Looks looks)
        {
            if (looks.Near == null)
            {
                var made = new SquareLooks[NearMost];
                for (int n = 0; n < NearMost; n++)
                    made[n] = new SquareLooks();
                looks.Near = made;
            }

            return looks.Near;
        }

        // What is kept for the cells of a square, between the four of them nearest to the middle of a cell of the level below.
        private static float Above(Square of, float[] kept, int column, int row)
        {
            float x = (column + 0.5f) / Square.Finer - 0.5f, y = (row + 0.5f) / Square.Finer - 0.5f;
            int west = (int)Math.Floor(x), up = (int)Math.Floor(y);
            float across = x - west, below = y - up;
            return (kept[CellOf(of, west, up)] * (1f - across) + kept[CellOf(of, west + 1, up)] * across) * (1f - below)
                + (kept[CellOf(of, west, up + 1)] * (1f - across) + kept[CellOf(of, west + 1, up + 1)] * across) * below;
        }

        // How hard it comes down at so many places of one row, 0 to 1 each, into Falls: by the one rule there is (Comes).
        //
        // (The map of the new cloud's showers for the whole planet, which Comes goes by, is as coarse as the planet's own cells, and a
        // shower's track would come out as a row of those here. So under the new cloud these places are asked of the cells of the cloud
        // themselves, one row at a time: CloudAsk.)
        private static void ComesOn(Ask ask, Looks looks, Places places, int count, float amount, ConditionsView view)
        {
            if (ask.NewCloud)
            {
                CloudAsk.OverGround(view, looks.Showers, places.Ways, places.Here, count);
                GroundSurvey survey = looks.Surveyed;
                for (int n = 0; n < count; n++)
                {
                    ref CloudHere here = ref places.Here[n];
                    float over = survey != null ? survey.Height[places.Cell[n]] - here.Air.Base : 0f;
                    places.Falls[n] = Sound(here.Rain * amount * CloudFalls.Ramp(ref here.Air, here.Swell, view.Depth, over));
                }

                return;
            }

            for (int n = 0; n < count; n++)
                places.Falls[n] = Comes(ask, looks, looks.Drawn, places.Ways[n], places.Cell[n], places.Steady[n], places.Drizzle[n], places.Low[n], amount);
        }

        // Whether something is coming down on one of the planet's cells or on one of the eight round it: no shower crosses one between two looks (2.5 of the cells that look for themselves).
        private static bool Busy(Looks looks, int column, int row)
        {
            for (int y = Math.Max(row - 1, 0); y <= Math.Min(row + 1, Tall - 1); y++)
                for (int x = column - 1; x <= column + 1; x++)
                {
                    int at = (x & (Wide - 1)) + y * Wide;
                    if (looks.Rain[at] + looks.Snow[at] >= Trace * 0.5f)
                        return true;
                }

            return false;
        }

        // ---- moved on ----------------------------------------------------------------------------------------------

        // All of it moved on, the planet and the squares: each piece of ground on the finest level there is of it, and then the levels above by how that has changed.
        private static void GoOn(Ask ask, Looks looks, bool model, bool nothingFalls, Paces paces)
        {
            Square[] squares = ask.Store.Squares;
            bool lined = model && ask.Store.Lined && looks.Surveyed != null;
            foreach (Square one in squares)
                if (one.There)
                {
                    Means(ask.Store, looks, one, lined, one.Before);
                    if (lined)
                        MeanLines(looks, one, one.BeforeLines);
                }

            Go(ask, looks, model, nothingFalls, paces);
            for (int n = 0; n < squares.Length; n++)
                if (squares[n].There)
                    GoNear(ask, looks, n, model, nothingFalls, paces);
            for (int n = squares.Length - 1; n >= 0; n--)
                if (squares[n].There)
                    Carry(ask.Store, looks, n, lined, !model && ask.Hand.On && ask.Store.Lined);
        }

        private static void GoNear(Ask ask, Looks looks, int n, bool model, bool nothingFalls, in Paces paces)
        {
            ByHand hand = nothingFalls ? default : ask.Hand;
            if (!model && !hand.On)
                return;

            Store store = ask.Store;
            Square one = store.Squares[n], finer = n + 1 < store.Squares.Length && store.Squares[n + 1].There ? store.Squares[n + 1] : null;
            SquareLooks seen = Near(looks)[n];
            Stand(one, seen);
            if (model)
                AirsRound(ask, looks, one);
            // (What comes down is known once the square has been looked at where it lies. Making up for a time away nothing does.)
            bool known = model && !nothingFalls && seen.There && looks.NearKey == store.Key && seen.X == one.X && seen.Y == one.Y;
            Paces alone = paces;
            alone.SnowGoes = ask.HandDries;
            Vector3 camera = ask.Camera;
            float[] wet = one.Wet, snow = one.Snow, dust = one.Dust, foot = one.Foot, line = one.Line;
            float[] loose = one.LooseSnow;
            bool lined = model && store.Lined && looks.Surveyed != null, flat = !model && store.Lined;     // (as in Go)
            for (int j = 0; j < Square.Side; j++)
            {
                int row = one.Y + j;
                bool crossed = finer != null && row * Square.Finer >= finer.Y && row * Square.Finer < finer.Y + Square.Side;
                float up = seen.LatSin[j] * camera.Y, level = seen.LatCos[j];
                for (int i = 0; i < Square.Side; i++)
                {
                    int column = one.X + i;
                    if (crossed && ((column * Square.Finer - finer.X) & (finer.Round - 1)) < Square.Side)
                        continue;

                    int at = Square.At(column, row);
                    float by = hand.On ? Handed(up + level * (seen.LonCos[i] * camera.X + seen.LonSin[i] * camera.Z)) : 0f;
                    if (!model && by <= 0f)
                    {
                        if (wet[at] > 0f)
                            wet[at] = Math.Max(wet[at] - paces.Player / ask.HandDries, 0f);
                        if (loose[at] > 0f)
                            loose[at] = Math.Max(loose[at] - paces.Planet / PowderSeconds, 0f);
                        continue;
                    }

                    Weather here = default;
                    if (known)
                    {
                        here.Rain = seen.Rain[at];
                        here.Snow = seen.Snow[at];
                        here.Dust = Between(looks.Dust, seen, i, j);
                    }

                    if (by <= 0f && here.Rain < Trace && here.Snow < Trace && here.Dust < Trace && wet[at] <= 0f && snow[at] <= 0f && dust[at] <= 0f && (!(lined || flat) || line[at] >= Nowhere))
                        continue;
                    if (model)
                    {
                        here.Warmth = WarmthOn(looks, seen, i, j);
                        here.Dries = Between(looks.Dries, seen, i, j);
                        here.Blows = Between(looks.Blows, seen, i, j);
                    }

                    if (by > 0f)
                        Hand(ref here, hand, by, here.Warmth);
                    if (!model)
                        here.Dries = here.Blows = ask.HandDries;
                    if (lined)
                    {
                        Rise rise = RiseOf(looks, seen, one, i, j);
                        SameAllUp(ref rise, hand, by, here);
                        loose[at] = StepOnSlope(ref wet[at], ref snow[at], ref dust[at], ref foot[at], ref line[at], here, rise, paces, loose[at]);
                    }
                    else
                        loose[at] = Step(ref wet[at], ref snow[at], ref dust[at], here, model ? paces : alone, loose[at]);
                    if (flat)
                        Flat(ref foot[at], ref line[at], snow[at]);
                }
            }
        }

        // The mean of every sixteen cells of a square: what lies on the cell above each. (Added up in double, so that sixteen alike come to exactly what each of them is.)
        // While the snow lies by height, that of the sixteen is read at the height of the cell above, where its own amount is.
        private static void Means(Store store, Looks looks, Square of, bool lined, float[] into)
        {
            int level = Array.IndexOf(store.Squares, of);
            Square above = level > 0 ? store.Squares[level - 1] : null;
            float edge = lined ? Edge * looks.Degree : 0f;
            for (int j = 0, to = 0; j < Square.Parents; j++)
            for (int i = 0; i < Square.Parents; i++, to += 4)
            {
                double wet = 0.0, snow = 0.0, dust = 0.0, loose = 0.0;
                float ground = lined ? GroundOver(looks, above, of.X / Square.Finer + i & ((above == null ? Wide : above.Round) - 1), of.Y / Square.Finer + j) : 0f;
                for (int b = 0; b < Square.Finer; b++)
                {
                    int from = Square.At(of.X + i * Square.Finer, of.Y + j * Square.Finer + b);
                    for (int a = 0; a < Square.Finer; a++, from++)
                    {
                        wet += of.Wet[from];
                        snow += lined ? SnowAt(of.Snow[from], of.Foot[from], of.Line[from], ground, edge) : of.Snow[from];
                        dust += of.Dust[from];
                        loose += of.LooseSnow[from];
                    }
                }

                into[to] = (float)(wet / 16.0);
                into[to + 1] = (float)(snow / 16.0);
                into[to + 2] = (float)(dust / 16.0);
                into[to + 3] = (float)(loose / 16.0);
            }
        }

        // What has changed in a square is carried to the cells it covers, on the level above. (`flat`: with no weather model, where the hand moves
        // the ground on, which is all of every square: they are of one amount at every height, as the square's own are: Flat.)
        private static void Carry(Store store, Looks looks, int n, bool lined, bool flat)
        {
            Square one = store.Squares[n], above = n > 0 ? store.Squares[n - 1] : null;
            float[] wet = above == null ? store.Wet : above.Wet, snow = above == null ? store.Snow : above.Snow, dust = above == null ? store.Dust : above.Dust;
            float[] loose = above == null ? store.LooseSnow : above.LooseSnow;
            float[] foot = above == null ? store.Foot : above.Foot, line = above == null ? store.Line : above.Line;
            Means(store, looks, one, lined, MeansNow);
            if (lined)
                MeanLines(looks, one, LinesNow);
            for (int j = 0, from = 0; j < Square.Parents; j++)
            for (int i = 0; i < Square.Parents; i++, from += 4)
            {
                int column = one.X / Square.Finer + i & ((above == null ? Wide : above.Round) - 1), row = one.Y / Square.Finer + j, at = CellOf(above, column, row), lines = from / 2;
                wet[at] = Follows(wet[at], one.Before[from], MeansNow[from]);
                snow[at] = Follows(snow[at], one.Before[from + 1], MeansNow[from + 1]);
                dust[at] = Follows(dust[at], one.Before[from + 2], MeansNow[from + 2]);
                loose[at] = Follows(loose[at], one.Before[from + 3], MeansNow[from + 3]);
                if (lined && (one.Before[from + 1] != MeansNow[from + 1] || one.BeforeLines[lines] != LinesNow[lines] || one.BeforeLines[lines + 1] != LinesNow[lines + 1]))
                    CarryLines(one, foot, line, snow[at], above == null ? RiseOf(looks, at) : RiseOf(looks, above, column, row), at, i, j);
                else if (flat)
                    Flat(ref foot[at], ref line[at], snow[at]);
                if (!lined || line[at] >= Nowhere)
                    loose[at] = Math.Min(snow[at], loose[at]);
                // (Where no snow lies any more nobody knows what wind it came in.)
                if (above == null && snow[at] <= 0f && (!lined || line[at] >= Nowhere))
                    store.FromE[at] = store.FromN[at] = 0f;
            }
        }

        private static readonly float[] MeansNow = new float[Square.Parents * Square.Parents * 4];       // (the pass only)

        /// <summary>(For the check, between passes.) What the cells over the sixteen of each block of a level's square are to follow (Means): wet, snow, dust and loose snow, four to a block, row by row.</summary>
        internal static float[] TestMeans(Store store, int level)
        {
            var into = new float[Square.Parents * Square.Parents * 4];
            Looks looks = _looks;
            Means(store, looks, store.Squares[level], store.Lined && looks != null && looks.Surveyed != null && looks.Height != null, into);
            return into;
        }

        /// <summary>
        /// A cell by how the mean of the sixteen it covers has changed. If it was their mean it is their mean again, exactly. If it
        /// was not (they began as the ground was read there, softly, and not as that one cell had it), it loses as large a part of
        /// what it has as they have of theirs, or of what it still has room for: so it moves as they do, comes nearer to
        /// their mean with everything that happens to them, and is it once they have all been cleared or covered.
        /// </summary>
        internal static float Follows(float cell, float before, float now)
        {
            if (now == before)
                return cell;
            if (Math.Abs(cell - before) < 1e-5f)
                return now;
            return MathHelper.Clamp(now < before ? cell * now / before : 1f - (1f - cell) * (1f - now) / (1f - before), 0f, 1f);
        }

        // ---- kept with the rest ------------------------------------------------------------------------------------

        // A square as one block of the record's bytes (Pack): where it lies, and then its cells as they are kept. Whoever does not know of
        // squares passes over it. One that does not fit its planet is left out, and comes again from the planet's own cells.
        // The heights its snow lies by are a block of their own after it.
        private const string SquareName = "square.", LinesName = "lines.", PowderName = "powder.";

        private static void PackSquares(Store store, BinaryWriter to)
        {
            foreach (Square one in store.Squares)
            {
                if (!one.There)
                    continue;
                to.Write(SquareName + one.Level);
                to.Write(8 + Square.Held * 4 * 3);
                to.Write(one.X);
                to.Write(one.Y);
                var bytes = new byte[Square.Held * 4];
                foreach (float[] field in new[] { one.Wet, one.Snow, one.Dust })
                {
                    System.Buffer.BlockCopy(field, 0, bytes, 0, bytes.Length);
                    to.Write(bytes);
                }

                PackBlock(to, PowderName + one.Level, one.LooseSnow);
                if (!store.Lined)
                    continue;
                to.Write(LinesName + one.Level);
                to.Write(Square.Held * 4 * 2);
                foreach (float[] field in new[] { one.Foot, one.Line })
                {
                    System.Buffer.BlockCopy(field, 0, bytes, 0, bytes.Length);
                    to.Write(bytes);
                }
            }
        }

        private static void UnpackLines(Store store, string name, byte[] bytes)
        {
            if (!int.TryParse(name.Substring(LinesName.Length), out int level) || level < 1 || level > store.Squares.Length || bytes.Length != Square.Held * 4 * 2)
                return;
            Square one = store.Squares[level - 1];
            System.Buffer.BlockCopy(bytes, 0, one.Foot, 0, Square.Held * 4);
            System.Buffer.BlockCopy(bytes, Square.Held * 4, one.Line, 0, Square.Held * 4);
            one.Lined = AreHeights(one.Foot) && AreHeights(one.Line);
        }

        // Squares without heights on a planet that has them are no use: they and the finer ones on them come again from the level above.
        private static void KeepLined(Store store)
        {
            int good = 0;
            while (good < store.Squares.Length && (store.Squares[good].Lined || !store.Lined))
                good++;
            if (good < store.Squares.Length)
                Array.Resize(ref store.Squares, good);
        }

        private static bool AreHeights(float[] of)
        {
            foreach (float number in of)
                if (!(number >= -Nowhere && number <= Nowhere))
                    return false;
            return true;
        }

        private static void UnpackSquare(Store store, string name, byte[] bytes)
        {
            if (name.StartsWith(LinesName, StringComparison.Ordinal))
                UnpackLines(store, name, bytes);
            if (name.StartsWith(PowderName, StringComparison.Ordinal) && int.TryParse(name.Substring(PowderName.Length), out int layer)
                && layer >= 1 && layer <= store.Squares.Length)
                ReadPowder(bytes, store.Squares[layer - 1].LooseSnow);

            // (They are written from the coarsest on: one whose level above is not there has nothing to stand on.)
            if (!name.StartsWith(SquareName, StringComparison.Ordinal) || !int.TryParse(name.Substring(SquareName.Length), out int level) || level != store.Squares.Length + 1
                || level > LevelsFor(store.Radius) || bytes.Length != 8 + Square.Held * 4 * 3)
                return;
            var one = new Square(level) { X = BitConverter.ToInt32(bytes, 0), Y = BitConverter.ToInt32(bytes, 4), There = true };
            if (one.X < 0 || one.X >= one.Round || one.X % Square.Finer != 0 || one.Y < 0 || one.Y > one.Down - Square.Side || one.Y % Square.Finer != 0)
                return;
            Square above = level > 1 ? store.Squares[level - 2] : null;
            if (above != null && !(above.Has(one.X / Square.Finer, one.Y / Square.Finer) && above.Has((one.X + Square.Side - 1) / Square.Finer & (above.Round - 1), (one.Y + Square.Side - 1) / Square.Finer)))
                return;
            int from = 8;
            foreach (float[] field in new[] { one.Wet, one.Snow, one.Dust })
            {
                System.Buffer.BlockCopy(bytes, from, field, 0, Square.Held * 4);
                from += Square.Held * 4;
                foreach (float number in field)
                    if (!(number >= 0f && number <= 1f))
                        return;
            }

            var squares = new Square[level];
            store.Squares.CopyTo(squares, 0);
            squares[level - 1] = one;
            store.Squares = squares;
        }
    }
}
