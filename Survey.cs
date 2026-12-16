using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Sandbox.Game.Entities;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>The ground at one place, eased between the cells of the survey round it.</summary>
    internal struct GroundPoint
    {
        public float Height, Relief, Steep, SlopeE, SlopeN;     // as in GroundSurvey
        public GroundNature Nature;
        public int What;                                        // the commonest surface of the cell it is in: a number into GroundSurvey.Surfaces
    }

    /// <summary>
    /// The ground of a whole planet as weather feels it: how high it lies, how steep it is and which way it faces, and
    /// what it is like (GroundNature: how it heats, how much water it gives the air, how rough, how dusty, how bright),
    /// on the model's fine map: 512 cells round the equator by 256 from pole to pole, the rows from the north (+Y) down.
    ///
    /// It is read from the planet itself (GroundSource.cs) in three goes, so that a planet never seen before has an
    /// answer at once and a better one soon:
    ///   coarse    one spot to each cell of the model's coarse map, spread evenly between them. It is there before the
    ///             weather takes its first step.
    ///   refining  one spot to each fine cell.
    ///   done      five spots to each fine cell, so a cell that is part rock and part meadow is a mixture of the two.
    /// Each is given out whole when it is finished and never changed afterwards, so it can be read on any thread; nothing
    /// is ever given out part coarse and part fine, which would put false cliffs where the two met. The reading is done
    /// on the game's thread, about a millisecond an update. The adding up is done on a thread of its own.
    ///
    /// The weather drawn today does not use it. It is there for the new model, which asks Of(planet's number).
    ///
    /// What a surface is taken to be is settled in GroundWords (GroundNature.cs), and every surface found is written to the
    /// log with what decided it when the reading is done. A surface taken for the wrong thing is put right in a file: see
    /// ground-overrides-example.txt beside the README.
    /// </summary>
    internal sealed class GroundSurvey
    {
        public const int Wide = WeatherMap.FineW, Tall = WeatherMap.FineH, Cells = Wide * Tall;

        /// <summary>Spots read in each cell.</summary>
        public const int Spots = 5;

        internal enum Reading
        {
            Coarse,
            Refining,
            Done
        }

        public long Key;                    // the game's number for the planet
        public string Name = "?", Kind = "?";
        public float Radius;                // the planet's average radius, metres
        public float LowGround;             // the radius of the low ground, metres: what heights are measured from
        public Reading Stage;
        public int Number;                  // goes up by one with every survey given out

        /// <summary>Metres over the low ground: the average over the cell. (The lowest tenth of the planet is below 0.)</summary>
        public readonly float[] Height = new float[Cells];

        /// <summary>Metres between the lowest and the highest spot read in the cell.</summary>
        public readonly float[] Relief = new float[Cells];

        /// <summary>How steep the ground itself is, on the average over the cell: metres up for a metre along, at the fineness of the planet's own map of heights (some tens of metres).</summary>
        public readonly float[] Steep = new float[Cells];

        /// <summary>
        /// How the land rises across the cell, from one neighbour to the other: metres up for a metre to the east, and
        /// for a metre to the north. Wind (e, n) is lifted at e x SlopeE + n x SlopeN. A slope faces the other way: it
        /// looks toward (-SlopeE, -SlopeN).
        /// </summary>
        public readonly float[] SlopeE = new float[Cells], SlopeN = new float[Cells];

        /// <summary>What the ground is like, each 0 to 1: see GroundNature. The average over the cell's spots.</summary>
        public readonly float[] Heats = new float[Cells], Water = new float[Cells], Rough = new float[Cells], Dust = new float[Cells],
            Bright = new float[Cells], Frozen = new float[Cells], Trees = new float[Cells];

        /// <summary>The commonest surface in each cell: a number into Surfaces.</summary>
        public readonly ushort[] What = new ushort[Cells];
        public GroundSurface[] Surfaces = new GroundSurface[0];

        /// <summary>How much of the planet each of those is, by area: shares of 1.</summary>
        public float[] Shares = new float[0];

        /// <summary>How many cells have a commonest surface that was told by each kind of evidence, in the order of GroundEvidence.</summary>
        public readonly int[] ByEvidence = new int[5];

        private static volatile GroundSurvey _now;
        private static int _number;

        /// <summary>The survey last given out, of whichever planet, or null. Any thread.</summary>
        public static GroundSurvey Now => _now;

        /// <summary>The best survey there is of this planet, or null while there is none. Any thread.</summary>
        public static GroundSurvey Of(long key)
        {
            GroundSurvey now = _now;
            return now != null && now.Key == key ? now : null;
        }

        /// <summary>The ground at a place, for the way to it from the planet's middle (a direction in the world, of length 1).</summary>
        public GroundPoint At(Vector3 way)
        {
            float gx = ((float)Math.Atan2(way.Z, way.X) + MathHelper.Pi) / MathHelper.TwoPi * Wide - 0.5f;
            float gy = (0.5f - (float)Math.Asin(MathHelper.Clamp(way.Y, -1f, 1f)) / MathHelper.Pi) * Tall - 0.5f;
            Corners(gx, gy, Wide, Tall, out int a, out int b, out int c, out int d, out float u, out float v);
            return new GroundPoint
            {
                Height = Ease(Height, a, b, c, d, u, v), Relief = Ease(Relief, a, b, c, d, u, v), Steep = Ease(Steep, a, b, c, d, u, v),
                SlopeE = Ease(SlopeE, a, b, c, d, u, v), SlopeN = Ease(SlopeN, a, b, c, d, u, v),
                Nature = new GroundNature
                {
                    Heats = Ease(Heats, a, b, c, d, u, v), Water = Ease(Water, a, b, c, d, u, v), Rough = Ease(Rough, a, b, c, d, u, v), Dust = Ease(Dust, a, b, c, d, u, v),
                    Bright = Ease(Bright, a, b, c, d, u, v), Frozen = Ease(Frozen, a, b, c, d, u, v), Trees = Ease(Trees, a, b, c, d, u, v)
                },
                What = What[v < 0.5f ? (u < 0.5f ? a : b) : (u < 0.5f ? c : d)]
            };
        }

        // The four cells round a place on a map that goes round east and west, and ends north and south.
        private static void Corners(float gx, float gy, int wide, int tall, out int a, out int b, out int c, out int d, out float u, out float v)
        {
            int x = (int)Math.Floor(gx), y = (int)Math.Floor(gy);
            u = gx - x;
            v = gy - y;
            int left = ((x % wide) + wide) % wide, right = (left + 1) % wide;
            int up = Math.Min(Math.Max(y, 0), tall - 1) * wide, down = Math.Min(Math.Max(y + 1, 0), tall - 1) * wide;
            a = up + left;
            b = up + right;
            c = down + left;
            d = down + right;
        }

        private static float Ease(float[] field, int a, int b, int c, int d, float u, float v)
        {
            float above = field[a] + (field[b] - field[a]) * u, below = field[c] + (field[d] - field[c]) * u;
            return above + (below - above) * v;
        }

        // ---- the spots ---------------------------------------------------------------------------------------------

        // Where the spots of a cell are, in widths of it from its middle: the middle, and the corners of a square turned a
        // little, so that the five do not fall on the same lines of the planet's own maps.
        private static readonly float[] SpotX = { 0f, -0.28f, 0.22f, 0.28f, -0.22f }, SpotY = { 0f, -0.22f, -0.28f, 0.22f, 0.28f };

        /// <summary>The way from the planet's middle to one spot of one cell.</summary>
        public static Vector3 Way(int cell, int spot)
        {
            double lat = (0.5 - (cell / Wide + 0.5 + SpotY[spot]) / Tall) * Math.PI;
            double lon = (cell % Wide + 0.5 + SpotX[spot]) / Wide * Math.PI * 2.0 - Math.PI;
            double cos = Math.Cos(lat);
            return new Vector3((float)(cos * Math.Cos(lon)), (float)Math.Sin(lat), (float)(cos * Math.Sin(lon)));
        }

        // The cells of the coarse reading: the model's own coarse map.
        private const int FirstWide = WeatherMap.W, FirstTall = WeatherMap.H, FirstCells = FirstWide * FirstTall;

        private static Vector3 FirstWay(int cell)
        {
            double lat = (0.5 - (cell / FirstWide + 0.5) / FirstTall) * Math.PI, lon = (cell % FirstWide + 0.5) / FirstWide * Math.PI * 2.0 - Math.PI;
            double cos = Math.Cos(lat);
            return new Vector3((float)(cos * Math.Cos(lon)), (float)Math.Sin(lat), (float)(cos * Math.Sin(lon)));
        }

        // Everything read of one planet so far. It is the game thread's own. (While a pass is added up, on a thread of
        // its own, the game thread leaves it alone: Adding.)
        private sealed class Work
        {
            public GroundSource From;
            public float LowGround;
            public bool LowKnown;

            public int First;                           // spots of the coarse reading done
            public float[] FirstHeight = new float[FirstCells], FirstSteep = new float[FirstCells];
            public ushort[] FirstWhat = new ushort[FirstCells];

            public int Done;                            // spots of the fine reading done: the first of every cell, row by row, then the second of every cell, and so on
            public float[] Sum, Low, High, Steeps;      // of the heights read in each cell: their sum, the least, the greatest; and the sum of the steepnesses
            public ushort[] Whats;                      // the surface at each spot: Spots to a cell

            public readonly List<long> Keys = new List<long>();     // the surfaces met so far: the source's number for each, and what it was made out to be
            public readonly List<GroundSurface> Surfaces = new List<GroundSurface>();
            public readonly Dictionary<long, ushort> Index = new Dictionary<long, ushort>();
            public List<GroundWords.Line> Overrides;

            public volatile bool Adding;
            public int Given;                           // what has been given out: 0 nothing, 1 the coarse reading, 2 one pass of the fine one, 3 all of it
            public long Ticks, Asked;                   // what the reading has cost, and the questions asked in that time

            public int Passes => Done / Cells;
        }

        private static volatile Work _work;

        // ---- every game update -----------------------------------------------------------------------------------------

        /// <summary>
        /// Game thread, each update the weather model is on a planet: reads a little more of its ground. `turn`: the
        /// model's own reading of the ground is done, and it is this one's turn (the two together would cost twice).
        /// </summary>
        public static void Update(MyPlanet planet, bool turn)
        {
            if (Faults.Holds(Faults.Ground))
                return;
            try
            {
                Faults.Trip(Faults.Ground);
                GoOn(For(planet), turn, Stopwatch.Frequency / 1000);
            }
            catch (Exception ex)
            {
                Failed(ex);
            }
        }

        /// <summary>Outside the game: the same, for a source of the tool's own, with as many milliseconds as it likes to each call.</summary>
        public static void UpdateFrom(GroundSource source, bool turn, double milliseconds)
        {
            GoOn(_work != null && ReferenceEquals(_work.From, source) ? _work : Begin(source), turn, (long)(milliseconds * Stopwatch.Frequency / 1000));
        }

        private static void GoOn(Work work, bool turn, long ticks)
        {
            if (work.First < FirstCells)
                ReadFirst(work, Stopwatch.GetTimestamp() + ticks);
            else if (work.Given == 0)
            {
                // (It is given out when the low ground is known, which heights are measured from. Usually that has been
                // said already: see LowGroundIs.)
                PlanetFrame frame = Planets.Now;
                if (!work.LowKnown && frame.GroundKnown && frame.Sky != null && frame.Sky.Key == work.From.Key)
                {
                    work.LowGround = frame.LowGround;
                    work.LowKnown = true;
                }

                if (work.LowKnown)
                    GiveNow(work);
            }
            else if (turn && !work.Adding && work.Done < Cells * Spots)
                Read(work, Stopwatch.GetTimestamp() + ticks);
        }

        /// <summary>
        /// Game thread: the weather model has measured this planet's low ground. The coarse reading is finished here and now
        /// if it is not yet, and given out, so a model about to take its first step has it. (After a hot reload, what the
        /// copy of the plugin before had read is given out instead.)
        /// </summary>
        public static void LowGroundIs(long key, float lowGround)
        {
            if (Faults.Holds(Faults.Ground))
                return;
            try
            {
                Work work = _work;
                if (work == null || work.From.Key != key)
                {
                    MyPlanet planet = Planets.Now.Sky?.Planet;
                    if (planet == null || planet.Closed || planet.EntityId != key)
                        return;
                    work = For(planet);
                }

                bool same = work.LowKnown && work.LowGround == lowGround;
                work.LowGround = lowGround;
                work.LowKnown = true;
                if (same && work.Given > 0)
                    return;
                ReadFirst(work, long.MaxValue);
                if (!work.Adding)
                    GiveNow(work);
            }
            catch (Exception ex)
            {
                Failed(ex);
            }
        }

        /// <summary>
        /// Game thread, now and then: a planet that has been taken out of the world is let go of, with all that was being read of it. (It
        /// used to be held until the next planet was come to. What has been given out of it knows nothing of the planet itself.)
        /// </summary>
        public static void LetGoOfGone()
        {
            Work work = _work;
            if (work != null && work.From is PlanetGround on && on.Planet.Closed)
                _work = null;
        }

        private static void Failed(Exception ex)
        {
            _work = null;
            string then = Faults.Stop(Faults.Ground, ex);
            Plugin.Log("Ground survey stopped. " + then + " " + ex);
        }

        // The work on this planet: what is in hand, or else a beginning.
        private static Work For(MyPlanet planet)
        {
            Work work = _work;
            return work != null && work.From is PlanetGround on && ReferenceEquals(on.Planet, planet) ? work : Begin(new PlanetGround(planet));
        }

        // A beginning: from what the copy of the plugin before a hot reload had read of this planet, or from nothing.
        private static Work Begin(GroundSource source)
        {
            var work = new Work { From = source, Overrides = Overrides(source.Name, source.Kind) };
            TakeUp(work);
            _work = work;
            return work;
        }

        // ---- the planet's own file of overrides ------------------------------------------------------------------------

        // The lines for this planet, if its owner has written any: those for every planet of its kind, and then those for
        // this one by its own name in the world, which count for more. The files are looked for and never made.
        private static List<GroundWords.Line> Overrides(string name, string kind)
        {
            var lines = new List<GroundWords.Line>();
            foreach (string whose in kind == name ? new[] { kind } : new[] { kind, name })
            {
                try
                {
                    string path = Path.Combine(ShaderInstaller.DataDir, "ground-" + string.Join("_", whose.Split(Path.GetInvalidFileNameChars())) + ".txt");
                    if (!File.Exists(path))
                        continue;

                    var faults = new List<string>();
                    List<GroundWords.Line> read = GroundWords.Read(File.ReadAllText(path), faults);
                    lines.AddRange(read);
                    Plugin.Log("Ground survey: " + read.Count + " lines taken from " + path + "." + (faults.Count > 0 ? " Not understood: " + string.Join("; ", faults) + "." : ""));
                }
                catch (Exception ex)
                {
                    Plugin.Log("Ground survey: the file of overrides for \"" + whose + "\" could not be read: " + ex.Message);
                }
            }

            return lines;
        }

        // ---- the reading -----------------------------------------------------------------------------------------------

        // Asks about one spot. A surface not met before is made out here, once.
        private static void Spot(Work work, Vector3 way, out float height, out float steep, out ushort what)
        {
            work.From.Ask(way, out height, out steep, out long key);
            if (!work.Index.TryGetValue(key, out what))
                what = Meet(work, key);
        }

        private static ushort Meet(Work work, long key)
        {
            var what = (ushort)work.Surfaces.Count;
            work.Surfaces.Add(work.From.Make(key, work.Overrides));
            work.Keys.Add(key);
            work.Index[key] = what;
            return what;
        }

        // The coarse reading, for as long as there is time.
        private static void ReadFirst(Work work, long until)
        {
            if (work.First >= FirstCells)
                return;

            long began = Stopwatch.GetTimestamp();
            while (work.First < FirstCells)
            {
                int at = work.First;
                Spot(work, FirstWay(at), out work.FirstHeight[at], out work.FirstSteep[at], out work.FirstWhat[at]);
                work.First++;
                work.Asked++;
                if ((work.First & 15) == 0 && Stopwatch.GetTimestamp() > until)
                    break;
            }

            work.Ticks += Stopwatch.GetTimestamp() - began;
        }

        // The fine reading, for as long as there is time: up to the end of the pass in hand. At the end of the first and
        // of the last it is added up, on a thread of its own, and given out.
        private static void Read(Work work, long until)
        {
            if (work.Sum == null)
            {
                work.Sum = new float[Cells];
                work.Low = new float[Cells];
                work.High = new float[Cells];
                work.Steeps = new float[Cells];
                work.Whats = new ushort[Cells * Spots];
            }

            long began = Stopwatch.GetTimestamp();
            int pass = work.Done / Cells, end = (pass + 1) * Cells;
            while (work.Done < end)
            {
                int at = work.Done - pass * Cells;
                Spot(work, Way(at, pass), out float height, out float steep, out ushort what);
                work.Sum[at] += height;
                work.Low[at] = pass == 0 ? height : Math.Min(work.Low[at], height);
                work.High[at] = pass == 0 ? height : Math.Max(work.High[at], height);
                work.Steeps[at] += steep;
                work.Whats[at * Spots + pass] = what;
                work.Done++;
                work.Asked++;
                if ((work.Done & 15) == 0 && Stopwatch.GetTimestamp() > until)
                    break;
            }

            work.Ticks += Stopwatch.GetTimestamp() - began;
            if (work.Done < end || (pass != 0 && pass != Spots - 1))
                return;

            work.Adding = true;
            Task.Run(() =>
            {
                try
                {
                    Give(work, AddUp(work));
                }
                catch (Exception ex)
                {
                    // (The survey before stands, and it is tried again as the part is: from the beginning.)
                    if (ReferenceEquals(_work, work))
                        Failed(ex);
                }
                finally
                {
                    work.Adding = false;
                }
            });
        }

        // Game thread: what has been read is given out now, and not on another thread a moment later.
        private static void GiveNow(Work work)
        {
            Give(work, work.Passes > 0 ? AddUp(work) : Spread(work));
        }

        private static void Give(Work work, GroundSurvey survey)
        {
            // (The planet may have been left while it was being added up.)
            if (!ReferenceEquals(_work, work))
                return;

            survey.Number = Interlocked.Increment(ref _number);
            _now = survey;
            work.Given = survey.Stage == Reading.Coarse ? 1 : survey.Stage == Reading.Refining ? 2 : 3;
            if (survey.Stage == Reading.Done)
                Plugin.Log("Ground survey: " + Cost(work) + ". " + survey.Report());
            else
                Plugin.Log("Ground survey: \"" + work.From.Name + "\": " + survey.Told() + " (" + Cost(work) + ").");
        }

        // ---- the adding up ---------------------------------------------------------------------------------------------

        // The coarse reading spread over the fine map.
        private static GroundSurvey Spread(Work work)
        {
            var survey = new GroundSurvey { Key = work.From.Key, Name = work.From.Name, Kind = work.From.Kind, Radius = work.From.Radius, LowGround = work.LowGround, Stage = Reading.Coarse };
            GroundSurface[] surfaces = survey.Surfaces = work.Surfaces.ToArray();
            var natures = new GroundNature[FirstCells];
            for (int at = 0; at < FirstCells; at++)
                natures[at] = surfaces[work.FirstWhat[at]].Nature;

            float cell = MathHelper.TwoPi * work.From.Radius / Wide;
            Parallel.For(0, Tall, y =>
            {
                float gy = (y + 0.5f) / Tall * FirstTall - 0.5f;
                for (int x = 0; x < Wide; x++)
                {
                    int at = x + y * Wide;
                    Corners((x + 0.5f) / Wide * FirstWide - 0.5f, gy, FirstWide, FirstTall, out int a, out int b, out int c, out int d, out float u, out float v);
                    survey.Height[at] = Ease(work.FirstHeight, a, b, c, d, u, v) - work.LowGround;
                    survey.Steep[at] = Ease(work.FirstSteep, a, b, c, d, u, v);

                    // (One spot cannot say how the heights in a cell differ. A quarter of what its slope would come to straight across a cell is near what the fine reading finds.)
                    survey.Relief[at] = 0.25f * survey.Steep[at] * cell;
                    survey.Put(at, GroundNature.Mix(GroundNature.Mix(natures[a], natures[b], u), GroundNature.Mix(natures[c], natures[d], u), v));
                    survey.What[at] = work.FirstWhat[v < 0.5f ? (u < 0.5f ? a : b) : (u < 0.5f ? c : d)];
                }
            });
            survey.Share(work.FirstWhat, FirstWide, FirstTall, 1);
            survey.Finish();
            return survey;
        }

        private static GroundSurvey AddUp(Work work)
        {
            var survey = new GroundSurvey { Key = work.From.Key, Name = work.From.Name, Kind = work.From.Kind, Radius = work.From.Radius, LowGround = work.LowGround };
            survey.AddUp(work.Done, work.Sum, work.Low, work.High, work.Steeps, work.Whats, work.Surfaces.ToArray());
            return survey;
        }

        // The fine reading added up: so many spots of it done, the first of every cell at the least.
        private void AddUp(int done, float[] sum, float[] low, float[] high, float[] steeps, ushort[] whats, GroundSurface[] surfaces)
        {
            Surfaces = surfaces;
            Stage = done >= Cells * Spots ? Reading.Done : Reading.Refining;
            int passes = done / Cells, more = done - passes * Cells;
            Parallel.For(0, Tall, y =>
            {
                for (int at = y * Wide, end = at + Wide; at < end; at++)
                {
                    // (After a hot reload it may be added up in the middle of a pass: the cells before that place have one spot more.)
                    int spots = passes + (at < more ? 1 : 0);
                    float share = 1f / spots;
                    Height[at] = sum[at] * share - LowGround;
                    Relief[at] = high[at] - low[at];
                    Steep[at] = steeps[at] * share;

                    GroundNature nature = surfaces[whats[at * Spots]].Nature;
                    int most = 0, best = 0;
                    for (int n = 0; n < spots; n++)
                    {
                        int what = whats[at * Spots + n], same = 0;
                        if (n > 0)
                            nature = GroundNature.Mix(nature, surfaces[what].Nature, 1f / (n + 1));
                        for (int m = 0; m < spots; m++)
                            if (whats[at * Spots + m] == what)
                                same++;
                        if (same > most)
                        {
                            most = same;
                            best = what;
                        }
                    }

                    Put(at, nature);
                    What[at] = (ushort)best;
                }
            });
            Share(whats, Wide, Tall, Math.Min(passes, Spots));
            Finish();
        }

        // How much of the planet each surface is: the spots read, each for the ground it stands for, which is less toward the poles.
        private void Share(ushort[] whats, int wide, int tall, int spots)
        {
            int apart = whats.Length / (wide * tall);       // (there is room for Spots to a cell, of which so many are read)
            var sums = new double[Surfaces.Length];
            double all = 0.0;
            for (int y = 0; y < tall; y++)
            {
                double area = Math.Cos((0.5 - (y + 0.5) / tall) * Math.PI);
                for (int x = 0; x < wide; x++)
                    for (int n = 0; n < spots; n++)
                        sums[whats[(x + y * wide) * apart + n]] += area;
                all += area * wide * spots;
            }

            Shares = new float[Surfaces.Length];
            for (int n = 0; n < Shares.Length; n++)
                Shares[n] = (float)(sums[n] / all);
        }

        private void Put(int at, GroundNature n)
        {
            Heats[at] = n.Heats;
            Water[at] = n.Water;
            Rough[at] = n.Rough;
            Dust[at] = n.Dust;
            Bright[at] = n.Bright;
            Frozen[at] = n.Frozen;
            Trees[at] = n.Trees;
        }

        // What follows from the heights and the surfaces once they are all in: how the land slopes, and the count of what told each cell.
        private void Finish()
        {
            float north = MathHelper.Pi * Radius / Tall;
            Parallel.For(0, Tall, y =>
            {
                // Toward the poles the cells of a row get narrow. The slope to the east is taken over as many of them as
                // make up the width of a cell at the equator, so that it means the same everywhere.
                double cos = Math.Cos((0.5 - (y + 0.5) / Tall) * Math.PI);
                int reach = Math.Min(Math.Max((int)Math.Round(1.0 / cos), 1), Wide / 16);
                float east = (float)(MathHelper.TwoPi * Radius * cos / Wide) * reach * 2f;
                int row = y * Wide, up = Math.Max(y - 1, 0) * Wide, down = Math.Min(y + 1, Tall - 1) * Wide;
                float along = north * (Math.Min(y + 1, Tall - 1) - Math.Max(y - 1, 0));
                for (int x = 0; x < Wide; x++)
                {
                    SlopeE[row + x] = (Height[row + (x + reach) % Wide] - Height[row + (x + Wide - reach) % Wide]) / east;
                    SlopeN[row + x] = (Height[up + x] - Height[down + x]) / along;     // (the rows run from north to south)
                }
            });

            for (int at = 0; at < Cells; at++)
                ByEvidence[(int)Surfaces[What[at]].By]++;
        }

        // ---- saying how it stands --------------------------------------------------------------------------------------

        private static readonly string[] Teller = { "by the planet's file", "by name", "by what grows there", "by the game's label", "by nothing" };

        private string Told()
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var text = new StringBuilder(Stage == Reading.Coarse ? "ground read coarsely" : Stage == Reading.Refining ? "ground read once in detail, refining" : "ground read in detail");
            text.Append(", ").Append(Cells.ToString("#,0", c)).Append(" cells told: ");
            bool first = true;
            for (int n = 0; n < Teller.Length; n++)
            {
                if (ByEvidence[n] == 0)
                    continue;
                text.Append(first ? "" : ", ").Append(Teller[n]).Append(' ').Append(ByEvidence[n].ToString("#,0", c));
                first = false;
            }

            return text.ToString();
        }

        /// <summary>For the menu's status and /ws planet: how the survey of a planet stands, and what it went by.</summary>
        public static string Says(long key)
        {
            if (Faults.Ground.Stopped)
                return "ground survey " + Faults.Says(Faults.Ground);
            GroundSurvey now = Of(key);
            Work work = _work;
            if (work != null && work.From.Key != key)
                work = null;
            if (now == null)
                return work == null ? "ground not read yet" : "ground being read for the first time, " + (100 * work.First / FirstCells) + "%";
            return now.Told() + (work != null && now.Stage != Reading.Done ? "; detail " + (100L * work.Done / (Cells * Spots)) + "% read" : "");
        }

        private static string Cost(Work work)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            return work.Asked.ToString("#,0", c) + " spots asked about, " + (1e6 * work.Ticks / Stopwatch.Frequency / Math.Max(work.Asked, 1)).ToString("0.00", c) + " microseconds each";
        }

        /// <summary>
        /// The whole of it in words, for the log and for tools\survey-list.ps1: every surface of the planet, the
        /// commonest first, with what it was taken for and why. It is the list to go by in writing the planet's file of
        /// overrides. (One material taken for one thing is one line, with the numbers on the average over it, whatever
        /// small differences there are in what grows on it from place to place.)
        /// </summary>
        public string Report()
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var lines = new Dictionary<string, List<int>>();
            for (int n = 0; n < Surfaces.Length; n++)
            {
                if (Shares[n] <= 0f)
                    continue;
                string same = Surfaces[n].Name + "|" + Surfaces[n].Called;
                if (!lines.TryGetValue(same, out List<int> line))
                    lines[same] = line = new List<int>();
                line.Add(n);
            }

            var order = new List<KeyValuePair<float, List<int>>>();
            foreach (List<int> line in lines.Values)
            {
                line.Sort((a, b) => Shares[a] != Shares[b] ? Shares[b].CompareTo(Shares[a]) : a.CompareTo(b));
                float share = 0f;
                foreach (int n in line)
                    share += Shares[n];
                order.Add(new KeyValuePair<float, List<int>>(share, line));
            }

            order.Sort((a, b) => a.Key != b.Key ? b.Key.CompareTo(a.Key) : a.Value[0].CompareTo(b.Value[0]));
            var text = new StringBuilder("\"" + Name + "\" (" + Kind + "): " + Told() + ". Its low ground is " + (LowGround / 1000f).ToString("0.00", c) + " km from its middle. Its surfaces by area, and what each was taken for:");
            foreach (KeyValuePair<float, List<int>> line in order)
            {
                GroundSurface surface = Surfaces[line.Value[0]];
                GroundNature nature = surface.Nature;
                float so = 0f;
                foreach (int n in line.Value)
                {
                    so += Shares[n];
                    nature = GroundNature.Mix(nature, Surfaces[n].Nature, Shares[n] / so);
                }

                text.Append("\r\n    ").Append((100.0 * line.Key).ToString("0.00", c).PadLeft(6)).Append("%  ").Append(surface.Name).Append(" [").Append(surface.Label).Append("] = ")
                    .Append(surface.Called).Append(", by ").Append(surface.Why).Append(": ").Append(nature.ToString());
            }

            return text.ToString();
        }

        // ---- across a hot reload, and letting go -------------------------------------------------------------------------

        private const int Form = 1;     // goes up when what is left below changes

        /// <summary>
        /// On unload: leaves for the next copy of the plugin the spots as they were read, and not what was made of them: the
        /// next copy may know more words, and the planet's file may have been changed.
        /// </summary>
        public static void Leave()
        {
            Work work = _work;
            if (work == null || work.First < FirstCells)
                return;
            ReloadRecord.Leave("ground survey", new object[]
            {
                Form, work.From.Key, work.From.Name, work.From.Radius, work.FirstHeight, work.FirstSteep, work.FirstWhat,
                work.Done, work.Sum, work.Low, work.High, work.Steeps, work.Whats, work.Keys.ToArray(), work.Ticks, work.Asked
            });
        }

        private static void TakeUp(Work work)
        {
            if (!(ReloadRecord.Take("ground survey", true) is object[] left) || left.Length != 16 || !(left[0] is int form) || form != Form
                || !(left[1] is long key) || key != work.From.Key || !(left[2] is string name) || name != work.From.Name || !(left[3] is float radius) || radius != work.From.Radius
                || !(left[4] is float[] height) || !(left[5] is float[] steep) || !(left[6] is ushort[] what) || !(left[7] is int done) || !(left[13] is long[] keys)
                || !(left[14] is long ticks) || !(left[15] is long asked) || height.Length != FirstCells || steep.Length != FirstCells || what.Length != FirstCells)
                return;

            bool fine = done > 0 && done <= Cells * Spots && left[8] is float[] a && a.Length == Cells && left[9] is float[] b && b.Length == Cells && left[10] is float[] c && c.Length == Cells
                && left[11] is float[] d && d.Length == Cells && left[12] is ushort[] e && e.Length == Cells * Spots;
            foreach (ushort n in what)
                if (n >= keys.Length)
                    return;

            foreach (long one in keys)
                Meet(work, one);

            work.First = FirstCells;
            work.FirstHeight = height;
            work.FirstSteep = steep;
            work.FirstWhat = what;
            if (fine)
            {
                work.Done = done;
                work.Sum = (float[])left[8];
                work.Low = (float[])left[9];
                work.High = (float[])left[10];
                work.Steeps = (float[])left[11];
                work.Whats = (ushort[])left[12];
            }

            work.Ticks = ticks;
            work.Asked = asked;
            Plugin.Log("Ground survey: the ground of \"" + work.From.Name + "\" is taken up as the copy of the plugin before had read it, " + (100L * work.Done / (Cells * Spots)) + "% of it in detail.");
        }

        /// <summary>With no world, or on unload: lets go of the planet and of everything read of it.</summary>
        public static void Reset()
        {
            if (_work == null && _now == null)
                return;
            _work = null;
            _now = null;
            Faults.Clear(Faults.Ground);
        }

        // ---- outside the game ----------------------------------------------------------------------------------------------

        /// <summary>
        /// Outside the game: the ground of the model's made-up planet (WeatherMap.MakeUp), given out as a real planet's
        /// would be. It is made from the made-up heights (0 to 1 of `planet`'s relief), wetness and warmth, which are only read: snow
        /// where it is coldest, rock on the heights, and from sand to forest by how wet it is.
        /// </summary>
        public static void MakeUp(PlanetFacts planet, float[] wet, float[] high, float[] warm)
        {
            var survey = new GroundSurvey { Key = planet.Key, Name = planet.Name, Kind = planet.Kind, Radius = planet.Radius, LowGround = planet.MinRadius, Stage = Reading.Done };
            string[] names = { "Snow", "Rock", "Sand", "Soil_dry", "Grass_old", "Grass", "Forest" };
            survey.Surfaces = new GroundSurface[names.Length];
            for (int n = 0; n < names.Length; n++)
                survey.Surfaces[n] = GroundWords.Resolve(names[n], "", new GroundPlants(), null);

            float north = MathHelper.Pi * planet.Radius / Tall;
            for (int at = 0; at < Cells; at++)
            {
                int what = warm[at] < -4f ? 0 : high[at] > 0.62f ? 1 : wet[at] < 0.14f ? 2 : wet[at] < 0.28f ? 3 : wet[at] < 0.42f ? 4 : wet[at] < 0.6f ? 5 : 6;
                survey.Height[at] = high[at] * planet.Span;
                survey.What[at] = (ushort)what;
                survey.Put(at, survey.Surfaces[what].Nature);
            }

            survey.Share(survey.What, Wide, Tall, 1);
            survey.Finish();
            for (int at = 0; at < Cells; at++)
            {
                // (There is nothing finer than a cell on it: it is as steep as the land lies.)
                survey.Steep[at] = (float)Math.Sqrt(survey.SlopeE[at] * survey.SlopeE[at] + survey.SlopeN[at] * survey.SlopeN[at]);
                survey.Relief[at] = survey.Steep[at] * north;
            }

            survey.Number = Interlocked.Increment(ref _number);
            _now = survey;
        }

        private const string Mark = "WeatherSurfaces ground survey 1";

        /// <summary>For the checks outside the game: another reading of the same ground, which is given out in place of this one: the dry ground so much wetter, and the hills so many times as high (0 and 1: the same again).</summary>
        public static GroundSurvey Altered(GroundSurvey from, float wetter, float higher)
        {
            var survey = new GroundSurvey { Key = from.Key, Name = from.Name, Kind = from.Kind, Radius = from.Radius, LowGround = from.LowGround, Stage = from.Stage, Surfaces = from.Surfaces, Shares = from.Shares };
            IEnumerator<float[]> into = survey.Fields().GetEnumerator();
            foreach (float[] field in from.Fields())
            {
                into.MoveNext();
                Array.Copy(field, into.Current, Cells);
            }

            Array.Copy(from.What, survey.What, Cells);
            for (int at = 0; at < Cells; at++)
            {
                survey.Water[at] = Math.Max(from.Water[at], Math.Min(from.Water[at] + wetter, 0.5f));
                survey.Height[at] = from.Height[at] * higher;
            }

            survey.Finish();
            survey.Number = Interlocked.Increment(ref _number);
            _now = survey;
            return survey;
        }

        private IEnumerable<float[]> Fields()
        {
            return new[] { Height, Relief, Steep, SlopeE, SlopeN, Heats, Water, Rough, Dust, Bright, Frozen, Trees };
        }

        /// <summary>
        /// Outside the game: writes this survey to a file, for another tool to run the weather over the same ground (Open).
        /// tools\survey-list.ps1 -Save makes one of each planet. Nothing in the game writes or reads them.
        /// </summary>
        public void Save(string path)
        {
            using (var w = new BinaryWriter(File.Create(path)))
            {
                w.Write(Mark);
                w.Write(Key);
                w.Write(Name);
                w.Write(Kind);
                w.Write(Radius);
                w.Write(LowGround);
                w.Write((int)Stage);
                w.Write(Surfaces.Length);
                for (int n = 0; n < Surfaces.Length; n++)
                {
                    GroundSurface surface = Surfaces[n];
                    w.Write(surface.Name);
                    w.Write(surface.Label);
                    w.Write(surface.Called);
                    w.Write((int)surface.By);
                    w.Write(surface.Why);
                    foreach (float value in new[] { surface.Nature.Heats, surface.Nature.Water, surface.Nature.Rough, surface.Nature.Dust, surface.Nature.Bright, surface.Nature.Frozen, surface.Nature.Trees, Shares[n] })
                        w.Write(value);
                }

                foreach (float[] field in Fields())
                    for (int at = 0; at < Cells; at++)
                        w.Write(field[at]);
                for (int at = 0; at < Cells; at++)
                    w.Write(What[at]);
            }
        }

        /// <summary>Outside the game: a survey from such a file, given out as the one in hand under `key` (the number of the planet the tool has made up; 0: its own).</summary>
        public static GroundSurvey Open(string path, long key)
        {
            using (var r = new BinaryReader(File.OpenRead(path)))
            {
                if (r.ReadString() != Mark)
                    throw new InvalidDataException("not a ground survey of this build: " + path);
                long own = r.ReadInt64();
                var survey = new GroundSurvey { Key = key != 0L ? key : own, Name = r.ReadString(), Kind = r.ReadString(), Radius = r.ReadSingle(), LowGround = r.ReadSingle(), Stage = (Reading)r.ReadInt32() };
                survey.Surfaces = new GroundSurface[r.ReadInt32()];
                survey.Shares = new float[survey.Surfaces.Length];
                for (int n = 0; n < survey.Surfaces.Length; n++)
                {
                    survey.Surfaces[n] = new GroundSurface
                    {
                        Name = r.ReadString(), Label = r.ReadString(), Called = r.ReadString(), By = (GroundEvidence)r.ReadInt32(), Why = r.ReadString(),
                        Nature = new GroundNature { Heats = r.ReadSingle(), Water = r.ReadSingle(), Rough = r.ReadSingle(), Dust = r.ReadSingle(), Bright = r.ReadSingle(), Frozen = r.ReadSingle(), Trees = r.ReadSingle() }
                    };
                    survey.Shares[n] = r.ReadSingle();
                }

                foreach (float[] field in survey.Fields())
                    for (int at = 0; at < Cells; at++)
                        field[at] = r.ReadSingle();
                for (int at = 0; at < Cells; at++)
                {
                    survey.What[at] = r.ReadUInt16();
                    survey.ByEvidence[(int)survey.Surfaces[survey.What[at]].By]++;
                }

                survey.Number = Interlocked.Increment(ref _number);
                _now = survey;
                return survey;
            }
        }
    }
}
