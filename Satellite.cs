using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The planet as a weather satellite has it, for a run of the weather with any settings (tools\satellite.ps1): numbers by belt of latitude and kind of ground, and the pictures of SatelliteView.cs.
    /// Test code: nothing in the game asks for it.
    ///
    /// The cells it counts are the cells that are drawn: the same rule (CellRule) with the same seed, asked for the whole planet at once. In the game a storm follows its air a little more slowly than
    /// the rule has it (StormGrowth); in the hours looked at step by step that is so here as well, and in the weeks before them it is not.
    /// </summary>
    internal sealed partial class WeatherMap
    {
        // ---- where a thing is: each cell of the map lies in five of these ------------------------------------------------

        private const int SatBelts = 12, SatHeights = 3, SatGrounds = 5, SatScopes = 1 + SatBelts + SatBelts / 2 + SatHeights + SatGrounds + SatBelts / 2 * SatHeights;

        private static readonly string[] SatHeightNames = { "low ground", "hills", "mountains" }, SatGroundNames = { "ice lakes", "snow and ice", "desert", "dry land", "damp land" };

        private static string SatScopeName(int n)
        {
            if (n == 0) return "planet";
            n--;
            // (The planet's +Y is called north, as everywhere in the model.)
            if (n < SatBelts) { int from = 90 - n * 15; return from > 0 ? (from - 15) + "-" + from + "N" : -from + "-" + (15 - from) + "S"; }
            n -= SatBelts;
            if (n < SatBelts / 2) return n * 15 + "-" + (n + 1) * 15;
            n -= SatBelts / 2;
            if (n < SatHeights) return SatHeightNames[n];
            n -= SatHeights;
            if (n < SatGrounds) return SatGroundNames[n];
            n -= SatGrounds;
            return n / SatHeights * 15 + "-" + (n / SatHeights + 1) * 15 + " " + SatHeightNames[n % SatHeights];
        }

        private sealed class SatPlaces
        {
            public readonly int[][] Of = new int[FN][];
            public readonly double[] Area = new double[SatScopes];      // square kilometres

            public SatPlaces(AirModel air)
            {
                AirGround land = air.Land;
                double unit = Globe.Step * Globe.Step * (land.Radius / 1000.0) * (land.Radius / 1000.0);
                for (int at = 0; at < FN; at++)
                {
                    int y = at / FineW, belt = y * SatBelts / FineH, side = Math.Min(belt, SatBelts - 1 - belt), from = SatBelts / 2 - 1 - side;
                    float high = land.Height[at];
                    int tall = high < 0.1f * air.Depth ? 0 : high < 0.3f * air.Depth ? 1 : 2;
                    int kind = land.Frozen[at] > 0.5f ? tall == 0 && land.Rough[at] < 0.25f ? 0 : 1 : land.Water[at] < 0.15f ? 2 : land.Water[at] < 0.35f ? 3 : 4;
                    int[] of = { 0, 1 + belt, 1 + SatBelts + from, 1 + SatBelts + SatBelts / 2 + tall, 1 + SatBelts + SatBelts / 2 + SatHeights + kind, 1 + SatBelts + SatBelts / 2 + SatHeights + SatGrounds + from * SatHeights + tall };
                    Of[at] = of;
                    foreach (int n in of)
                        Area[n] += unit * FineCos[y];
                }
            }

            public static int Cell(Vector3 way)
            {
                Globe.Place(way, FineW, FineH, out float x, out float y);
                return ((int)Math.Floor(x + 0.5f) & (FineW - 1)) + MathHelper.Clamp((int)Math.Floor(y + 0.5f), 0, FineH - 1) * FineW;
            }
        }

        // ---- what is counted ------------------------------------------------------------------------------------------------

        // Shares of the ground, %. The first seven come to 100.
        private static readonly string[] SatShares =
        {
            "clear", "high veil only", "scattered heaps", "broken heaps", "grey sheet", "rain sheet", "fog",
            "low cloud", "high cloud", "any cloud", "steady rain", "drizzle", "showers", "thunder", "steep sheet",
        };

        // Means of what the model has.
        private static readonly string[] SatMeans = { "rising", "unstable", "wind at cloud m/s", "wind change with height m/s", "warmth C", "lid over base km", "ceiling over base km" };

        // Cells, how many there are to a thousand square kilometres; and what share of the ground some of them hide.
        private static readonly string[] SatCells = { "heaps", "grown heaps", "towers", "raining", "storms", "anvils", "anvils left", "spiky", "tilted", "spiky and tilted", "over the ceiling", "foot in a mountain" };
        private static readonly string[] SatHides = { "towers hide", "anvils hide" };
        private static readonly string[] SatWidths = { "heaps wide km", "grown heaps wide km", "towers wide km" };

        // Of the tall ones (standing out by a quarter of the weather depth and more): these, each as its middle, its one in twenty and its greatest.
        private static readonly string[] SatShapes = { "height km", "height to width", "lean degrees", "over the ceiling km", "top over low ground km", "anvil half length km" };

        private sealed class SatCount
        {
            public int Looks;
            public readonly double[,] Share = new double[SatScopes, 15], Mean = new double[SatScopes, 7], Cells = new double[SatScopes, 12], Hides = new double[SatScopes, 2], Wide = new double[SatScopes, 3];
            public double Patches, PatchWide, PatchMost;        // the pieces of cloud that hang together: how many, how wide the one that a place under cloud lies in, the largest as a share of the planet
            public readonly List<float>[,] Shapes = new List<float>[SatScopes, 6];
            public readonly float[] MapLow = new float[FN], MapHigh = new float[FN], MapThunder = new float[FN], MapAnvils = new float[FN], MapSpikes = new float[FN];

            // By the hour of the place's own sun (12: highest), and by every five degrees of latitude (both sides of the equator together). See SatHourly and SatNarrow for what stands in them.
            public readonly double[,] Hour = new double[24, 12], Narrow = new double[18, 12];

            // The pieces of ground under steady rain: how many of 20 square km and more, and how long and how wide they are.
            public double RainPieces;
            public readonly List<float> RainLong = new List<float>(), RainWide = new List<float>();

            public readonly List<float> CapWide = new List<float>();        // of each anvil: how wide it is, the mean of its length and its breadth, in radii of the planet
            public double Dry, Wet, Flash;                                  // of the medium and large cells: how many are without rain, with a shower, with lightning

            // How often thunder is heard: for each degree of latitude (both sides together) how many places were asked, and how many had a storm within hearing (KindLimit.Hearing).
            private const int Listening = 6000;
            private readonly double[] _asked = new double[90], _heard = new double[90];
            private readonly bool[] _hears = new bool[Listening];
            private readonly double[] _often = new double[Listening];     // looks at which it was heard at each place
            private int _listened;

            public void Listen(CellSet set, float reach)
            {
                Array.Clear(_hears, 0, Listening);
                for (int kind = 1; kind < 3; kind++)
                    for (int k = 0; k < set.Count[kind]; k++)
                        if (set.Cells[kind][k].Charge > 0.03f && set.Cells[kind][k].Radius >= 9f)
                            for (int n = 0; n < Listening; n++)
                                _hears[n] |= (SatSpells.Spot(n, Listening) - set.Cells[kind][k].Way).LengthSquared() < reach * reach;
                for (int n = 0; n < Listening; n++)
                {
                    int degree = Math.Min((int)Math.Abs(Math.Asin(SatSpells.Spot(n, Listening).Y) * 180.0 / Math.PI), 89);
                    _asked[degree]++;
                    _heard[degree] += _hears[n] ? 1.0 : 0.0;
                    _often[n] += _hears[n] ? 1.0 : 0.0;
                }

                _listened++;
            }

            // Of the places in so many degrees of latitude, the share of the time that the one in `of` where it thunders most has thunder: how it is for somebody who happens to live there.
            public double Loudest(int from, int to, double of)
            {
                double[] there = Enumerable.Range(0, Listening).Where(n => { double lat = Math.Abs(Math.Asin(SatSpells.Spot(n, Listening).Y) * 180.0 / Math.PI); return lat >= from && lat < to; }).Select(n => _often[n]).OrderBy(v => v).ToArray();
                return there.Length == 0 ? double.NaN : 100.0 * there[(int)((1.0 - 1.0 / of) * (there.Length - 1))] / Math.Max(_listened, 1);
            }

            public double Hears(int from, int to) => 100.0 * _heard.Skip(from).Take(to - from).Sum() / Math.Max(_asked.Skip(from).Take(to - from).Sum(), 1.0);

            public SatCount()
            {
                for (int n = 0; n < SatScopes; n++)
                    for (int k = 0; k < 6; k++)
                        Shapes[n, k] = new List<float>();
            }
        }

        private static readonly string[] SatHourly = { "area", "low cloud %", "showers %", "thunder %", "steady rain %", "drizzle %", "heaps", "showers at a time", "storms at a time", "storms of lows at a time", "storms of low ground and hills at a time", "anvils at a time" };
        private static readonly string[] SatNarrow = { "area", "any cloud %", "high cloud %", "thunder %", "rain sheet %", "steady rain %", "showers %", "storms at a time", "anvils at a time", "heaps' share %", "spiky or tilted at a time", "towers at a time" };

        // The hour by the sun at a place: 0 to 23, 12 when it stands highest.
        private static int SatHour(Vector3 way, Vector3 sun)
        {
            double flat = Math.Sqrt(Math.Max(1.0 - way.Y * (double)way.Y, 1e-9)), up = (way.X * sun.X + way.Z * sun.Z) / flat, east = Vector3.Dot(sun, Conditions.East(way));
            return (int)Math.Floor((12.0 - Math.Atan2(east, up) * 12.0 / Math.PI + 48.5) % 24.0) % 24;
        }

        private static int SatFive(Vector3 way) => Math.Min((int)(Math.Abs(Math.Asin(MathHelper.Clamp(way.Y, -1f, 1f))) * 36.0 / Math.PI), 17);

        /// <summary>What a cell is taken for by the count and in the pictures of kinds, and how it stands.</summary>
        internal struct SatCell
        {
            public bool Seen, Tower, Grown, Raining, Storm, Anvil, Spiky, Tilted, Over, InGround, Tall;
            public float Out, Aspect, Lean, Above, Top;

            // How tall and narrow, and how far over, counts as odd. A tower by its rule stands 1.33 times as high as it is wide (CellRule.Wide), and leans 34 degrees at the most (CellRule.CloudLean).
            public const float SpikyFrom = 1.7f, TiltedFrom = 0.45f;

            public SatCell(ref Cell c, float ceiling, float ground, float depth, float scale)
            {
                this = default(SatCell);
                Seen = c.Radius > 0.017f * depth * scale && c.Height > 0.01f * depth;
                if (!Seen)
                    return;
                // (Of a cell in a sheet, what stands out of the sheet: the rest is the sheet's.)
                Out = c.Filled > 0.5f ? Math.Max(c.Height - c.Body, 0f) : c.Height;
                bool sheet = c.Filled > 0.5f && Out < 0.15f * depth;
                Seen = !sheet;
                Aspect = Out / Math.Max(2f * c.Radius, 1f);
                Lean = c.Lean.Length();
                Top = c.Base + c.Height;
                Above = Top - ceiling;
                Tall = Out >= 0.25f * depth;
                Tower = Out >= 0.45f * depth;
                Grown = !Tower && Out >= 0.15f * depth;
                Raining = c.Rain > 0.05f;
                Storm = c.Charge > 0.03f;
                Anvil = c.OwnAnvil.Amount > 0.3f;
                Spiky = Tall && Aspect >= SpikyFrom;
                Tilted = Tall && Lean >= TiltedFrom;
                Over = Tall && Above > 0.01f * depth;
                InGround = Tall && ground > c.Base + 0.02f * depth;
            }
        }

        private static float SatSheetTop(in Condition c) => c.Base + MathHelper.Lerp(0.86f * (c.Lid - c.Base), Math.Max(0.86f * (c.Lid - c.Base), 0.88f * c.Deck), c.Layered);

        // The fields of one moment.
        private static void SatFields(AirModel air, Condition[] told, SatPlaces places, SatCount count, Vector3 sun)
        {
            count.Looks++;
            float depth = air.Depth;
            double unit = Globe.Step * Globe.Step * (air.Land.Radius / 1000.0) * (air.Land.Radius / 1000.0);
            var share = new double[15];
            var mean = new double[7];
            for (int at = 0; at < FN; at++)
            {
                ref Condition c = ref told[at];
                Array.Clear(share, 0, share.Length);
                int kind = air.Fog[at] > 0.5f ? 6 : c.Low < 0.08f ? c.High > 0.1f ? 1 : 0 : c.Steady > 0.05f && c.Low > 0.5f ? 5 : c.Low > 0.5f && c.Layered > 0.5f || c.Low > 0.875f ? 4 : c.Low > 0.5f ? 3 : 2;
                share[kind] = 1.0;
                share[7] = c.Low;
                share[8] = c.High;
                share[9] = 1.0 - (1.0 - c.Low) * (1.0 - c.High);
                share[10] = c.Steady > 0.05f ? 1.0 : 0.0;
                share[11] = c.Drizzle > 0.1f ? 1.0 : 0.0;
                share[12] = air.Showers[at];
                share[13] = air.Thunder[at];
                int y = at / FineW, x = at % FineW, up = Math.Max(y - 1, 0) * FineW + x, down = Math.Min(y + 1, FineH - 1) * FineW + x, left = y * FineW + ((x - 1) & (FineW - 1)), right = y * FineW + ((x + 1) & (FineW - 1));
                if (c.Low > 0.6f && told[up].Low > 0.6f && told[down].Low > 0.6f && told[left].Low > 0.6f && told[right].Low > 0.6f)
                {
                    float cell = Globe.Step * air.Land.Radius, n = (SatSheetTop(told[up]) - SatSheetTop(told[down])) / (2f * cell), e = (SatSheetTop(told[right]) - SatSheetTop(told[left])) / (2f * cell * Math.Max(FineCos[y], 0.05f));
                    share[14] = n * n + e * e > 0.49f ? 1.0 : 0.0;      // (steeper than 35 degrees)
                }

                mean[0] = c.Rising;
                mean[1] = c.Unstable;
                mean[2] = Math.Sqrt(c.WindE * c.WindE + c.WindN * c.WindN);
                mean[3] = Math.Sqrt(c.ShearE * c.ShearE + c.ShearN * c.ShearN);
                mean[4] = air.Ts[at];
                mean[5] = (c.Lid - c.Base) / 1000f;
                mean[6] = (c.Top - c.Base) / 1000f;
                double area = unit * FineCos[y];
                foreach (int n in places.Of[at])
                {
                    for (int k = 0; k < share.Length; k++)
                        count.Share[n, k] += share[k] * area;
                    for (int k = 0; k < mean.Length; k++)
                        count.Mean[n, k] += mean[k] * area;
                }

                Vector3 way = Conditions.Way(x, y);
                int hour = SatHour(way, sun), five = Math.Min(Math.Abs(2 * y + 1 - FineH) * 18 / FineH, 17);
                count.Hour[hour, 0] += area;
                count.Hour[hour, 1] += area * c.Low;
                count.Hour[hour, 2] += area * share[12];
                count.Hour[hour, 3] += area * share[13];
                count.Hour[hour, 4] += area * share[10];
                count.Hour[hour, 5] += area * share[11];
                count.Narrow[five, 0] += area;
                count.Narrow[five, 1] += area * share[9];
                count.Narrow[five, 2] += area * c.High;
                count.Narrow[five, 3] += area * share[13];
                count.Narrow[five, 4] += area * share[5];
                count.Narrow[five, 5] += area * share[10];
                count.Narrow[five, 6] += area * share[12];
                count.Narrow[five, 9] += area * (kind == 2 || kind == 3 ? c.Low : 0f);
                count.Narrow[five, 8] += area * c.Low;
                count.MapLow[at] += c.Low;
                count.MapHigh[at] += c.High;
                count.MapThunder[at] += air.Thunder[at];
            }
        }

        // The cells of one moment.
        private static void SatCellsOf(AirModel air, Condition[] told, CellSet set, SatPlaces places, SatCount count, float scale, Vector3 sun)
        {
            float depth = air.Depth, km = 0.001f;
            for (int kind = 0; kind < 3; kind++)
                for (int n = 0; n < set.Count[kind]; n++)
                {
                    ref Cell c = ref set.Cells[kind][n];
                    if (kind == 2)
                    {
                        // (An anvil counts by itself, whatever is left of the tower under it.)
                        SatAnvil(ref c.OwnAnvil, 5, places, count, sun);
                        SatAnvil(ref c.LeftAnvil, 6, places, count, sun);
                    }

                    if (c.Radius < 9f)
                        continue;
                    int at = SatPlaces.Cell(c.Way);
                    var one = new SatCell(ref c, told[at].Top, air.Land.Height[at], depth, scale);
                    if (!one.Seen)
                        continue;
                    foreach (int scope in places.Of[at])
                    {
                        int type = one.Tower ? 2 : one.Grown ? 1 : 0;
                        count.Cells[scope, type]++;
                        count.Wide[scope, type] += 2f * c.Radius * km;
                        if (one.Raining) count.Cells[scope, 3]++;
                        if (one.Storm) count.Cells[scope, 4]++;
                        if (one.Spiky) count.Cells[scope, 7]++;
                        if (one.Tilted) count.Cells[scope, 8]++;
                        if (one.Spiky && one.Tilted) count.Cells[scope, 9]++;
                        if (one.Over) count.Cells[scope, 10]++;
                        if (one.InGround) count.Cells[scope, 11]++;
                        if (one.Tower) count.Hides[scope, 0] += 3.1416 * c.Radius * c.Radius * km * km;
                        if (!one.Tall)
                            continue;
                        count.Shapes[scope, 0].Add(one.Out * km);
                        count.Shapes[scope, 1].Add(one.Aspect);
                        count.Shapes[scope, 2].Add(MathHelper.ToDegrees((float)Math.Atan(one.Lean)));
                        count.Shapes[scope, 3].Add(one.Above * km);
                        count.Shapes[scope, 4].Add(one.Top * km);
                        if (one.Anvil)
                            count.Shapes[scope, 5].Add(c.OwnAnvil.Radius * c.OwnAnvil.Stretch * km);
                    }

                    if (one.Spiky || one.Tilted) count.MapSpikes[at]++;
                    int hour = SatHour(c.Way, sun), five = SatFive(c.Way);
                    if (kind > 0 && one.Storm) count.Flash++;
                    else if (kind > 0 && one.Raining) count.Wet++;
                    else if (kind > 0) count.Dry++;
                    count.Hour[hour, 6]++;
                    if (one.Raining && !one.Storm) count.Hour[hour, 7]++;
                    if (one.Spiky || one.Tilted) count.Narrow[five, 10]++;
                    if (one.Tower) count.Narrow[five, 11]++;
                    if (!one.Storm)
                        continue;
                    count.Hour[hour, 8]++;
                    count.Narrow[five, 7]++;
                    bool low = false;
                    for (int k = 0; k < air.LowCount && !low; k++)
                        low = (air.Lows[k].At - c.Way).Length() < 3f * air.Lows[k].Size * Math.Max(air.By.LowsSize, 0.1f);
                    if (low) count.Hour[hour, 9]++;
                    else if (air.Land.Height[at] < 0.3f * depth) count.Hour[hour, 10]++;
                }
        }

        // The pieces of low cloud that hang together on the model's map (more than half of the sky hidden), as an eye far off takes them.
        [ThreadStatic] private static int[] _satOf, _satNext;
        private static void SatPatches(Condition[] told, SatCount count, float radius)
        {
            int[] of = _satOf ?? (_satOf = new int[FN]), next = _satNext ?? (_satNext = new int[FN]);
            Array.Clear(of, 0, FN);
            double unit = Globe.Step * Globe.Step * (radius / 1000.0) * (radius / 1000.0), planet = 4.0 * Math.PI * (radius / 1000.0) * (radius / 1000.0), sum = 0.0, wide = 0.0, most = 0.0;
            int many = 0;
            for (int from = 0; from < FN; from++)
            {
                if (of[from] != 0 || told[from].Low <= 0.5f)
                    continue;
                int got = 0, done = 0;
                double area = 0.0;
                next[got++] = from;
                of[from] = 1;
                while (done < got)
                {
                    int at = next[done++], y = at / FineW, x = at % FineW;
                    area += unit * FineCos[y];
                    for (int k = 0; k < 4; k++)
                    {
                        int ny = y + (k == 0 ? -1 : k == 1 ? 1 : 0), nx = (x + (k == 2 ? -1 : k == 3 ? 1 : 0)) & (FineW - 1);
                        if (ny < 0 || ny >= FineH || of[nx + ny * FineW] != 0 || told[nx + ny * FineW].Low <= 0.5f)
                            continue;
                        of[nx + ny * FineW] = 1;
                        next[got++] = nx + ny * FineW;
                    }
                }

                many += area > 5.0 ? 1 : 0;
                sum += area;
                wide += area * 2.0 * Math.Sqrt(area / Math.PI);
                most = Math.Max(most, area);
            }

            count.Patches += many;
            count.PatchWide += sum > 0.0 ? wide / sum : 0.0;
            count.PatchMost += 100.0 * most / planet;
        }

        // The pieces of ground under steady rain that hang together: how long and how wide each is (four times how far its parts lie from its middle, along it and across it: of an oval, its length and its breadth).
        private static void SatRain(Condition[] told, SatCount count, float radius)
        {
            int[] of = _satOf ?? (_satOf = new int[FN]), next = _satNext ?? (_satNext = new int[FN]);
            Array.Clear(of, 0, FN);
            double unit = Globe.Step * Globe.Step * (radius / 1000.0) * (radius / 1000.0);
            for (int from = 0; from < FN; from++)
            {
                if (of[from] != 0 || told[from].Steady <= 0.05f)
                    continue;
                int got = 0, done = 0;
                double area = 0.0;
                Vector3 middle = Vector3.Zero;
                next[got++] = from;
                of[from] = 1;
                while (done < got)
                {
                    int at = next[done++], y = at / FineW, x = at % FineW;
                    area += unit * FineCos[y];
                    middle += Conditions.Way(x, y) * FineCos[y];
                    for (int k = 0; k < 4; k++)
                    {
                        int ny = y + (k == 0 ? -1 : k == 1 ? 1 : 0), nx = (x + (k == 2 ? -1 : k == 3 ? 1 : 0)) & (FineW - 1);
                        if (ny < 0 || ny >= FineH || of[nx + ny * FineW] != 0 || told[nx + ny * FineW].Steady <= 0.05f)
                            continue;
                        of[nx + ny * FineW] = 1;
                        next[got++] = nx + ny * FineW;
                    }
                }

                if (area < 20.0)
                    continue;
                middle = Vector3.Normalize(middle);
                Vector3 east = Conditions.East(middle), north = Conditions.North(middle);
                double ee = 0.0, nn = 0.0, en = 0.0, all = 0.0;
                for (int k = 0; k < got; k++)
                {
                    int y = next[k] / FineW;
                    Vector3 off = Conditions.Way(next[k] % FineW, y) - middle;
                    double e = Vector3.Dot(off, east), n = Vector3.Dot(off, north), w = FineCos[y];
                    ee += e * e * w; nn += n * n * w; en += e * n * w; all += w;
                }

                ee /= all; nn /= all; en /= all;
                double half = 0.5 * (ee + nn), apart = Math.Sqrt(0.25 * (ee - nn) * (ee - nn) + en * en);
                count.RainPieces++;
                count.RainLong.Add((float)(4.0 * Math.Sqrt(half + apart)));
                count.RainWide.Add((float)(4.0 * Math.Sqrt(Math.Max(half - apart, 0.0))));
            }
        }

        // One of a large cell's two anvils: `which` is 5 (its own) or 6 (left by the storm before it).
        private static void SatAnvil(ref AnvilShape a, int which, SatPlaces places, SatCount count, Vector3 sun)
        {
            AirModel air0 = _now._air;
            if (a.Amount <= 0.3f)
                return;
            int at = SatPlaces.Cell(a.Way);
            foreach (int scope in places.Of[at])
            {
                count.Cells[scope, which]++;
                count.Hides[scope, 1] += 3.1416e-6 * a.Radius * a.Radius * 0.5 * (0.7 + a.Stretch) * 0.6;     // (0.6: the part of it that is thick enough to see)
            }

            count.MapAnvils[at]++;
            count.Hour[SatHour(a.Way, sun), 11]++;
            count.Narrow[SatFive(a.Way), 8]++;
            count.CapWide.Add(0.5f * a.Radius * (2f + 0.7f + a.Stretch) / air0.Land.Radius);
        }

        // ---- how long things last and how they move ---------------------------------------------------------------------------

        // One thing followed from look to look.
        private sealed class SatTrack
        {
            public double First, Last;
            public Vector3 Began, At;
            public double Path;         // radians
            public double Seen;         // seconds that it was there
            public int Best;            // 0 heap, 1 grown heap, 2 tower, 3 tower with an anvil
            public double Jump;         // the fastest it went over the wind, m/s
            public float Wind, Size;    // (lows)
        }

        private sealed class SatFollow
        {
            public readonly Dictionary<long, SatTrack> All = new Dictionary<long, SatTrack>();
            public double From = double.NaN, To;

            public SatTrack Look(long key, Vector3 way, double clock, double step, Vector3 windStep)
            {
                if (double.IsNaN(From))
                    From = clock;
                To = clock;
                if (!All.TryGetValue(key, out SatTrack one))
                    All[key] = one = new SatTrack { First = clock, Began = way };
                else if (clock - one.Last < 1.5 * step)
                {
                    Vector3 went = way - one.At;
                    one.Path += went.Length();
                    one.Jump = Math.Max(one.Jump, (went - windStep).Length() / step);
                }

                one.At = way;
                one.Last = clock;
                one.Seen += step;
                return one;
            }

            /// <summary>How long one lasts on the mean, seconds: the time all of them were there over how many began. (So the ones cut off at either end count rightly.) NaN if fewer than four began.</summary>
            public double Life(Func<SatTrack, bool> which)
            {
                double seen = 0.0;
                int began = 0;
                foreach (SatTrack one in All.Values.Where(which))
                {
                    seen += one.Seen;
                    began += one.First > From ? 1 : 0;
                }

                return began < 4 ? double.NaN : seen / began;
            }
        }

        // What a person standing at each of so many places has over them, minute by minute: how long each kind of weather lasts in one go.
        private sealed class SatSpells
        {
            public static readonly string[] Names = { "shower", "thunder", "steady rain", "drizzle", "overcast", "dry" };
            private const int Places = 3000, Gap = 3;       // (a spell goes on over a gap of so many looks)
            private readonly Vector3[] _ways = new Vector3[Places];
            private readonly int[] _cells = new int[Places];
            private readonly int[,] _since = new int[Places, 6];
            private readonly bool[,] _on = new bool[Places, 6];
            private readonly bool[] _rain = new bool[Places], _thunder = new bool[Places];
            private int _looks;
            public readonly double[] Looks = new double[6], Began = new double[6];

            public SatSpells()
            {
                for (int n = 0; n < Places; n++)
                {
                    _ways[n] = Spot(n, Places);
                    _cells[n] = SatPlaces.Cell(_ways[n]);
                }
            }

            // Place n of so many spread evenly over the planet.
            public static Vector3 Spot(int n, int of)
            {
                double up = 1.0 - (2.0 * n + 1.0) / of, round = n * 2.39996323, flat = Math.Sqrt(1.0 - up * up);
                return new Vector3((float)(flat * Math.Cos(round)), (float)up, (float)(flat * Math.Sin(round)));
            }

            // (Rain falls out of the middle of a cell: seven tenths of its width. Thunder is heard two weather depths off: KindLimit.Hearing.)
            public void Look(AirModel air, Condition[] told, CellSet set)
            {
                Array.Clear(_rain, 0, Places);
                Array.Clear(_thunder, 0, Places);
                for (int kind = 1; kind < 3; kind++)
                    for (int k = 0; k < set.Count[kind]; k++)
                    {
                        ref Cell c = ref set.Cells[kind][k];
                        bool rains = c.Rain > KindLimit.Shower, flashes = c.Charge > 0.03f;
                        if (!rains && !flashes)
                            continue;
                        float wet = rains ? 0.7f * c.Radius / air.Land.Radius : 0f, loud = flashes ? KindLimit.Hearing * air.Depth / air.Land.Radius : 0f;
                        for (int n = 0; n < Places; n++)
                        {
                            float off = (_ways[n] - c.Way).LengthSquared();
                            if (off < wet * wet) _rain[n] = true;
                            if (off < loud * loud) _thunder[n] = true;
                        }
                    }

                for (int n = 0; n < Places; n++)
                {
                    ref Condition c = ref told[_cells[n]];
                    bool steady = c.Steady > KindLimit.Steady, drizzle = c.Drizzle > KindLimit.Drizzle;
                    for (int k = 0; k < 6; k++)
                    {
                        bool now = k == 0 ? _rain[n] : k == 1 ? _thunder[n] : k == 2 ? steady : k == 3 ? drizzle && !steady : k == 4 ? c.Low > KindLimit.Overcast : !_rain[n] && !steady && !drizzle;
                        if (now)
                        {
                            Looks[k]++;
                            if (!_on[n, k] && _looks > 0)
                                Began[k]++;
                            _on[n, k] = true;
                            _since[n, k] = 0;
                        }
                        else if (_on[n, k] && ++_since[n, k] >= Gap)
                            _on[n, k] = false;
                    }
                }

                _looks++;
            }

            public double Share(int k) => 100.0 * Looks[k] / Math.Max(_looks, 1) / Places;
        }

        private void SatLows(SatFollow follow, double step)
        {
            for (int n = 0; n < _air.LowCount; n++)
            {
                ref Low low = ref _air.Lows[n];
                // (A low keeps the place it was born at, and no two are born at one place to the last bit.)
                long key = ((long)low.Born.X.GetHashCode() << 32) ^ (uint)low.Born.Z.GetHashCode() ^ low.Born.Y.GetHashCode();
                SatTrack one = follow.Look(key, low.At, _air.Clock, step, Vector3.Zero);
                one.Wind = Math.Max(one.Wind, low.Want * low.Grown * _air.By.LowsStrength * _air.By.Wind);
                one.Size = low.Size * Math.Max(_air.By.LowsSize, 0.1f) * _radius / 1000f;
            }
        }

        // ---- the run ------------------------------------------------------------------------------------------------------------

        private static Vector3 SatWay(double latDegrees, double lonDegrees)
        {
            double lat = latDegrees * Math.PI / 180.0, lon = lonDegrees * Math.PI / 180.0;
            return new Vector3((float)(Math.Cos(lat) * Math.Cos(lon)), (float)Math.Sin(lat), (float)(Math.Cos(lat) * Math.Sin(lon)));
        }

        // The conditions of the moment, given out, and everything the drawing would ask of them.
        private ConditionsView SatTold()
        {
            Conditions.Clear();
            ConditionsNow();
            return Conditions.Take();
        }

        // The cells' own rule for this weather, as CloudCells.Step makes it.
        private static CellRule SatRule(ConditionsView view)
        {
            Resolved use = Resolved.Now;
            return new CellRule(view.LowGround, view.Depth, (uint)(view.Seed ^ (view.Seed >> 32)), MathHelper.Clamp(use.WxCellSize, 0.25f, 4f), MathHelper.Clamp(use.WxCellLife, 0.1f, 10f)).Raining(use.ModelRain, use.ModelBreaks);
        }

        // How far off cells are asked for, metres: so far that it is the whole planet and nothing fades toward the end of the reach. With the cloud size or the weather depth far down there are millions of the small ones,
        // more than fit in memory (the game asks for ten thousand round the camera): then a size of them is left out. `often`: for the looks at every step, which leave out what is merely very many.
        private static float[] SatReach(CellRule rule, bool often)
        {
            var reach = new float[3];
            for (int k = 0; k < 3; k++)
                reach[k] = rule.Patches(k) > (often ? 150000 : 1200000) ? 1e-3f : 1e6f;
            return reach;
        }

        /// <summary>
        /// One run, with the settings as they have been set. `asked` (name=value with ; between): into (a folder), name, days (counted, of the planet's own), hours (of the weather's clock, looked at step by step at the end),
        /// every (steps between two looks at the weeks), runin (crossings), seed, threads, lon (degrees: what the satellite hangs over; the second picture is from the other side), frames, gap (minutes between frames), side (pixels).
        /// Written: numbers.csv, told.txt, earth.csv, places.txt, disc.png, hours.png, map.png and the weather itself (a.weather and b.weather) for the real drawing.
        /// </summary>
        public static string Satellite(string asked)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var plan = new Planned(asked);
            string into = plan.Word("into"), name = plan.Word("name", "run");
            double days = plan.Number("days", 21f), hours = plan.Number("hours", 6f), runIn = plan.Number("runin", 12f), lon = plan.Number("lon", 0f), gap = plan.Number("gap", 10f) * 60.0;
            int every = (int)plan.Number("every", 10f), threads = (int)plan.Number("threads", 1f), frames = (int)plan.Number("frames", 12f), side = (int)plan.Number("side", 680f);
            var watch = Stopwatch.StartNew();
            var spent = new List<string>();
            void Spent(string what) { spent.Add(what + " " + watch.Elapsed.TotalSeconds.ToString("0", c) + " s"); watch.Restart(); }
            Resolved.Fresh();
            WeatherMap map = MadeUpNew();
            _now = map;
            AirModel air = map._air;
            air.Threads = threads;
            air.Begin((ulong)plan.Number("seed", 5f), 0.0);
            // (The cells draw their lots from the planet's own number, not from the model's: with that alone changed, every "weather" had its storms at the same places at the same moments, and three of them were hardly more than one.
            // Weather 5 keeps the number it had, so that it can still be held against the runs made before 22 December, 9:20.)
            if (plan.Number("seed", 5f) != 5f)
                map._seed ^= (ulong)plan.Number("seed", 5f) * 0x9E3779B97F4A7C15UL;

            // It settles in long steps, and then has an hour of ordinary ones.
            air.Pace(true, 0f);
            for (int n = (int)Math.Ceiling(runIn * air.Crossing / air.Dt); n > 0; n--)
                map.Followed(1, 1);
            air.Pace(false, 0f);
            for (int n = (int)Math.Ceiling(3600.0 / air.Dt); n > 0; n--)
                map.Followed(1, 1);
            Spent("run-in");

            double day = map._sky.Day > 0.0 ? map._sky.Day : 7200.0;
            var places = new SatPlaces(air);
            var count = new SatCount();
            var lows = new SatFollow();
            var field = new CellField();
            var set = new CellSet();
            CellRule rule;
            using (ConditionsView view = map.SatTold())
                rule = SatRule(view);
            float scale = MathHelper.Clamp(Resolved.Now.WxCellSize, 0.25f, 4f);
            float[] everywhere = SatReach(rule, false), often = SatReach(rule, true);
            string leftOut = string.Concat(Enumerable.Range(0, 3).Where(k => everywhere[k] < 1f).Select(k => "NOT COUNTED OR DRAWN: the " + new[] { "small", "medium", "large" }[k] + " cells, of which there are " + rule.Patches(k) + "\n"));
            // (Very many very small ones, with the cloud size far down: then they are looked at less often.)
            int cellsEvery = rule.Patches(0) > 150000 ? 4 : 1, looksOfCells = 0;
            double lowCount = 0.0;
            int steps = (int)Math.Round(days * day / air.Dt);
            for (int n = 1; n <= steps; n++)
            {
                map.Followed(1, 1);
                if (n % every != 0)
                    continue;
                lowCount += air.LowCount;
                map.SatLows(lows, every * air.Dt);
                Vector3 sunNow = Vector3.Normalize(map._sky.At(air.Clock));
                using (ConditionsView view = map.SatTold())
                {
                    Condition[] told = view.New.Cells;
                    SatFields(air, told, places, count, sunNow);
                    SatRain(told, count, map._radius);
                    SatPatches(told, count, map._radius);
                    if (count.Looks % cellsEvery != 0)
                        continue;
                    looksOfCells++;
                    field.Make(view, air.Clock);
                    rule.Find(field, Vector3.Up, everywhere, set);
                    SatCellsOf(air, told, set, places, count, scale, sunNow);
                    count.Listen(set, KindLimit.Hearing * air.Depth / air.Land.Radius);
                }
            }

            Spent("the weeks (" + steps + " steps, " + count.Looks + " looks)");

            // On to two in the afternoon under the satellite: there the day's heaps are up, and the light comes from the side enough to show them.
            Vector3 foot = SatWay(0.0, lon), sunWanted = SatWay(0.0, lon - 30.0);
            for (int n = 0; n < (int)(day / air.Dt) + 2 && Vector3.Dot(map._sky.At(air.Clock), sunWanted) < Math.Cos(1.01 * Math.PI * air.Dt / day); n++)
                map.Followed(1, 1);

            // Every step from here on: how long the cells last and how they go, and the pictures.
            var cells = new SatFollow();
            var flashing = new SatFollow();
            var anvils = new SatFollow();
            var spells = new SatSpells();
            var frame = new SatelliteView(foot, 0.62f * side);
            var shown = new List<byte[]>();
            var titles = new List<string>();
            byte[][] discs = null;
            CellSet before = null, spare = new CellSet();
            int perHour = (int)Math.Round(gap / air.Dt), half = (int)Math.Round(0.5 * day / air.Dt), last = Math.Max(Math.Max((int)Math.Round(hours * 3600.0 / air.Dt), half), (frames - 1) * perHour);
            var spots = new StringBuilder();
            var speeds = new double[SatBelts / 2, 4];
            double sampled = 0.0;
            for (int n = 0; n <= last; n++)
            {
                if (n > 0)
                    map.Followed(1, 1);
                using (ConditionsView view = map.SatTold())
                {
                    Condition[] told = view.New.Cells;
                    field.Make(view, air.Clock);
                    CellSet now = before == null ? set : ReferenceEquals(before, set) ? spare : set;
                    rule.FindForInterval(field, Vector3.Up, n == 0 || n == half || n % perHour == 0 && shown.Count < frames ? everywhere : often, now, null, before);
                    before = now;
                    spells.Look(air, told, now);
                    for (int kind = 0; kind < 3; kind++)
                        for (int k = 0; k < (often[kind] < 1f ? 0 : now.Count[kind]); k++)
                        {
                            ref Cell cell = ref now.Cells[kind][k];
                            long key = ((long)kind << 61) ^ ((long)cell.Patch << 28) ^ (cell.Round & 0xFFFFFFF);
                            if (kind == 2)
                            {
                                if (cell.OwnAnvil.Amount > 0.3f)
                                    anvils.Look(key, cell.OwnAnvil.Way, air.Clock, air.Dt, Vector3.Zero);
                                if (cell.LeftAnvil.Amount > 0.3f)
                                    anvils.Look(((long)kind << 61) ^ ((long)cell.Patch << 28) ^ ((cell.Round - 1) & 0xFFFFFFF), cell.LeftAnvil.Way, air.Clock, air.Dt, Vector3.Zero);
                            }

                            if (cell.Radius < 9f)
                                continue;
                            int at = SatPlaces.Cell(cell.Way);
                            var one = new SatCell(ref cell, told[at].Top, air.Land.Height[at], air.Depth, scale);
                            if (!one.Seen)
                                continue;
                            Vector3 wind = field.Transport(cell.Way, kind);
                            SatTrack track = cells.Look(key, cell.Way, air.Clock, air.Dt, wind * (air.Dt / map._radius));
                            track.Size = Math.Max(track.Size, 2f * cell.Radius);
                            track.Best = Math.Max(track.Best, one.Anvil && one.Tower ? 3 : one.Tower ? 2 : one.Grown ? 1 : 0);
                            if (one.Storm)
                                flashing.Look(key, cell.Way, air.Clock, air.Dt, Vector3.Zero);
                            if (kind == 0)
                                continue;
                            int belt = Math.Min((int)(Math.Abs(Math.Asin(MathHelper.Clamp(cell.Way.Y, -1f, 1f))) * 12.0 / Math.PI), SatBelts / 2 - 1);
                            speeds[belt, 0] += Vector3.Dot(wind, Conditions.East(cell.Way));
                            speeds[belt, 1] += Vector3.Dot(wind, Conditions.North(cell.Way)) * Math.Sign(cell.Way.Y);
                            speeds[belt, 2] += wind.Length();
                            speeds[belt, 3]++;
                        }

                    sampled++;
                    if (n == 0 || n == half)
                    {
                        // (The other side of the planet, half a day later: so both pictures have the afternoon in the middle.)
                        SatelliteView eye = n == 0 ? new SatelliteView(foot, 1.05f * side) : new SatelliteView(-foot, 1.05f * side);
                        eye.Build(map, view, rule, now, scale);
                        if (discs == null)
                            discs = new byte[4][];
                        Vector3 sun = Vector3.Normalize(map._sky.At(air.Clock));
                        discs[n == 0 ? 0 : 1] = eye.Disc(side, side, sun, false);
                        discs[n == 0 ? 2 : 3] = eye.Disc(side, side, sun, true);
                        using (var file = File.Create(Path.Combine(into, n == 0 ? "a.weather" : "b.weather")))
                        using (var packed = new GZipStream(file, CompressionLevel.Fastest))
                        {
                            byte[] state = map.Pack();
                            packed.Write(state, 0, state.Length);
                        }

                        SatSpots(n == 0 ? "a" : "b", told, air, now, eye.Foot, scale, spots);
                    }

                    if (n % perHour == 0 && shown.Count < frames)
                    {
                        frame.Build(map, view, rule, now, scale);
                        // (The light is held as it is in the first: a day of the planet is two hours, and half of the frames would be black.)
                        shown.Add(frame.Disc(3 * side / 5, 3 * side / 5, sunWanted, false));
                        titles.Add("+" + (shown.Count - 1) * gap / 60.0 + " min");
                    }
                }
            }

            Spent("the hours (" + (last + 1) + " steps) with the pictures");

            var csv = new StringBuilder("run,place,what,value\n");
            var told1 = new StringBuilder();
            string set1 = SatSettings();
            var got = new Dictionary<string, double>();
            void Put(string place, string what, double value)
            {
                if (double.IsInfinity(value))
                    value = double.NaN;
                got[place + "|" + what] = value;
                csv.Append(name).Append(',').Append(place).Append(',').Append(what).Append(',').Append(double.IsNaN(value) ? "" : value.ToString("0.####", c)).Append('\n');
            }

            for (int n = 0; n < SatScopes; n++)
            {
                string place = SatScopeName(n);
                double area = Math.Max(places.Area[n], 1e-6);
                Put(place, "area %", 100.0 * area / places.Area[0]);
                for (int k = 0; k < SatShares.Length; k++) Put(place, SatShares[k] + " %", 100.0 * count.Share[n, k] / area / count.Looks);
                for (int k = 0; k < SatMeans.Length; k++) Put(place, SatMeans[k], count.Mean[n, k] / area / count.Looks);
                for (int k = 0; k < SatCells.Length; k++) Put(place, SatCells[k] + " per 1000 km2", 1000.0 * count.Cells[n, k] / area / looksOfCells);
                for (int k = 0; k < SatWidths.Length; k++) Put(place, SatWidths[k], count.Cells[n, k] > 0.0 ? count.Wide[n, k] / count.Cells[n, k] : double.NaN);
                for (int k = 0; k < SatHides.Length; k++) Put(place, SatHides[k] + " %", 100.0 * count.Hides[n, k] / area / looksOfCells);
                for (int k = 0; k < SatShapes.Length; k++)
                {
                    List<float> all = count.Shapes[n, k];
                    all.Sort();
                    Put(place, SatShapes[k] + " middle", all.Count == 0 ? double.NaN : all[all.Count / 2]);
                    Put(place, SatShapes[k] + " 1 in 20", all.Count == 0 ? double.NaN : all[(int)(0.95 * (all.Count - 1))]);
                    Put(place, SatShapes[k] + " most", all.Count == 0 ? double.NaN : all[all.Count - 1]);
                }
            }

            Put("planet", "patches of cloud at a time", count.Patches / count.Looks);
            Put("planet", "patches wide km", count.PatchWide / count.Looks);
            Put("planet", "patches largest % of the planet", count.PatchMost / count.Looks);

            // How many there are of a thing on the planet at a time, and what part of them stands where.
            for (int k = 0; k < SatCells.Length; k++)
                Put("planet", SatCells[k] + " at a time", count.Cells[0, k] / looksOfCells);
            foreach (string what in new[] { "anvils", "storms", "spiky", "tilted", "spiky and tilted" })
            {
                int k = Array.IndexOf(SatCells, what);
                double all = Math.Max(count.Cells[0, k], 1e-9);
                Put("planet", what + " within 30 degrees %", 100.0 * (count.Cells[1 + SatBelts, k] + count.Cells[2 + SatBelts, k]) / all);
                Put("planet", what + " beyond 45 degrees %", 100.0 * (count.Cells[4 + SatBelts, k] + count.Cells[5 + SatBelts, k] + count.Cells[6 + SatBelts, k]) / all);
                Put("planet", what + " on mountains %", 100.0 * count.Cells[1 + SatBelts + SatBelts / 2 + 2, k] / all);
            }

            double heapsAll = Math.Max(count.Dry + count.Wet + count.Flash, 1.0);
            Put("planet", "of 100 heaps dry", 100.0 * count.Dry / heapsAll);
            Put("planet", "of 100 heaps with a shower", 100.0 * count.Wet / heapsAll);
            Put("planet", "of 100 heaps with thunder", 100.0 * count.Flash / heapsAll);
            for (int k = 0; k < 6; k++)
            {
                Put("planet", "a place has " + SatSpells.Names[k] + " % of the time", spells.Share(k));
                Put("planet", "in one go: " + SatSpells.Names[k] + " min", spells.Began[k] < 4 ? double.NaN : spells.Looks[k] * air.Dt / 60.0 / spells.Began[k]);
            }

            double Middle(List<float> of, double part) { of.Sort(); return of.Count == 0 ? double.NaN : of[(int)(part * (of.Count - 1))]; }
            Put("planet", "rain pieces at a time", count.RainPieces / count.Looks);
            Put("planet", "rain pieces long km", Middle(count.RainLong, 0.5) * map._radius / 1000.0);
            Put("planet", "rain pieces wide km", Middle(count.RainWide, 0.5) * map._radius / 1000.0);
            Put("planet", "rain pieces long km 1 in 20", Middle(count.RainLong, 0.95) * map._radius / 1000.0);
            Put("planet", "anvils wide radii middle", Middle(count.CapWide, 0.5));
            Put("planet", "anvils wide radii 1 in 20", Middle(count.CapWide, 0.95));
            for (int h = 0; h < 24; h++)
                for (int k = 1; k < SatHourly.Length; k++)
                    Put("hour " + h, SatHourly[k], k < 6 ? 100.0 * count.Hour[h, k] / Math.Max(count.Hour[h, 0], 1e-9) : count.Hour[h, k] / looksOfCells);
            for (int b = 0; b < 18; b++)
                for (int k = 0; k < SatNarrow.Length; k++)
                    Put("lat " + 5 * b, SatNarrow[k], k == 0 ? count.Narrow[b, 0] / count.Looks : k < 7 || k == 9 ? 100.0 * count.Narrow[b, k] / Math.Max(count.Narrow[b, 0], 1e-9) : count.Narrow[b, k] / looksOfCells);

            string[] types = { "heaps", "grown heaps", "towers", "towers with anvils" };
            for (int k = 0; k < 4; k++)
            {
                int best = k;
                Put("planet", types[k] + " last min", cells.Life(one => one.Best == best) / 60.0);
            }

            // (Which way the greater ones go: from where they were first seen to where they were last. Those seen for ten minutes and more.)
            SatTrack[] far = cells.All.Values.Where(one => one.Best >= 1 && one.Last - one.First >= 600.0).ToArray();
            double Goes(double from, double to, bool east) => 100.0 * far.Where(one => { double lat = Math.Abs(Math.Asin(MathHelper.Clamp(one.Began.Y, -1f, 1f))) * 180.0 / Math.PI; return lat >= from && lat < to; }).Select(one => Vector3.Dot(one.At - one.Began, Conditions.East(one.Began)) > 0f == east ? 1.0 : 0.0).DefaultIfEmpty(double.NaN).Average();
            double Speed(double from, double to) => far.Where(one => { double lat = Math.Abs(Math.Asin(MathHelper.Clamp(one.Began.Y, -1f, 1f))) * 180.0 / Math.PI; return lat >= from && lat < to; }).Select(one => one.Path * map._radius / (one.Last - one.First)).DefaultIfEmpty(double.NaN).Average();
            Put("planet", "clouds within 20 degrees going west %", Goes(0.0, 20.0, false));
            Put("planet", "clouds at 35-60 going east %", Goes(35.0, 60.0, true));
            Put("planet", "clouds at 35-60 against within 20, speed", Speed(35.0, 60.0) / Speed(0.0, 20.0));
            Put("planet", "towers go radii in a life", cells.All.Values.Where(one => one.Best >= 2 && one.First > cells.From && one.Last < cells.To).Select(one => one.Path).DefaultIfEmpty(double.NaN).Average());
            Put("planet", "towers go widths in a life", cells.All.Values.Where(one => one.Best >= 2 && one.First > cells.From && one.Last < cells.To).Select(one => one.Path * map._radius / Math.Max(one.Size, 1f)).DefaultIfEmpty(double.NaN).Average());
            Put("planet", "anvils last min", anvils.Life(one => true) / 60.0);
            Put("planet", "lightning lasts min", flashing.Life(one => true) / 60.0);
            double[] flashed = flashing.All.Values.Where(one => one.First > flashing.From && one.Last < flashing.To).Select(one => one.Seen / 60.0).OrderBy(v => v).ToArray();
            Put("planet", "lightning lasts min 1 in 10", flashed.Length < 4 ? double.NaN : flashed[(int)(0.9 * (flashed.Length - 1))]);
            // (Of the moments of the weeks, at places in so many degrees of latitude: in how many a storm with lightning stands within hearing.)
            Put("planet", "thunder heard at 0-10 %", count.Hears(0, 10)); Put("planet", "thunder heard at 25-35 %", count.Hears(25, 35)); Put("planet", "thunder heard at 50-60 %", count.Hears(50, 60));
            Put("planet", "thunder heard at 10-25 %", count.Hears(10, 25)); Put("planet", "thunder heard at 35-50 %", count.Hears(35, 50)); Put("planet", "thunder heard at 0-10 %, loudest place in 10", count.Loudest(0, 10, 10.0)); Put("planet", "thunder heard at 10-25 %, loudest place in 10", count.Loudest(10, 25, 10.0));
            Put("planet", "thunder heard at 0-10 %, middling place", count.Loudest(0, 10, 2.0));
            double[] over = cells.All.Values.Where(one => one.Best >= 1).Select(one => one.Jump * map._radius).OrderBy(v => v).ToArray();
            Put("planet", "cells off the wind m/s 1 in 20", over.Length == 0 ? double.NaN : over[(int)(0.95 * (over.Length - 1))]);
            Put("planet", "cells off the wind m/s most", over.Length == 0 ? double.NaN : over[over.Length - 1]);
            for (int b = 0; b < SatBelts / 2; b++)
            {
                double all = Math.Max(speeds[b, 3], 1.0);
                Put(SatScopeName(1 + SatBelts + b), "cells go east m/s", speeds[b, 0] / all);
                Put(SatScopeName(1 + SatBelts + b), "cells go poleward m/s", speeds[b, 1] / all);
                Put(SatScopeName(1 + SatBelts + b), "cells go m/s", speeds[b, 2] / all);
            }

            SatTrack[] tracks = lows.All.Values.Where(one => one.Last > one.First).ToArray();
            double Lat(Vector3 way) => Math.Asin(MathHelper.Clamp(way.Y, -1f, 1f)) * 180.0 / Math.PI;
            double Mean(IEnumerable<double> of) { double[] all = of.ToArray(); return all.Length == 0 ? double.NaN : all.Average(); }
            Put("planet", "lows at a time", lowCount / Math.Max(count.Looks, 1));
            Put("planet", "lows born a day", lows.All.Values.Count(one => one.First > lows.From) / days);
            Put("planet", "lows last days", lows.Life(one => true) / day);
            Put("planet", "lows half width km", Mean(lows.All.Values.Select(one => (double)one.Size)));
            Put("planet", "lows wind m/s", Mean(lows.All.Values.Select(one => (double)one.Wind)));
            Put("planet", "lows go m/s", Mean(tracks.Select(one => one.Path * map._radius / (one.Last - one.First))));
            Put("planet", "lows path radii", Mean(tracks.Where(one => one.First > lows.From && one.Last < lows.To).Select(one => one.Path)));
            Put("planet", "lows go poleward degrees", Mean(tracks.Where(one => one.First > lows.From && one.Last < lows.To).Select(one => Math.Abs(Lat(one.At)) - Math.Abs(Lat(one.Began)))));
            Put("planet", "lows go east %", 100.0 * Mean(tracks.Select(one => Vector3.Dot(one.At - one.Began, Conditions.East(one.Began)) > 0f ? 1.0 : 0.0)));
            for (int b = 0; b < SatBelts / 2; b++)
            {
                int belt = b;
                double seen = lows.All.Values.Sum(one => Math.Min((int)(Math.Abs(Lat(0.5f * (one.At + one.Began))) / 15.0), 5) == belt ? one.Seen : 0.0);
                Put(SatScopeName(1 + SatBelts + b), "lows at a time", seen / Math.Max(count.Looks * every * air.Dt, 1.0));
            }

            SatTell(told1, name, set1, got, days, day, seed: plan.Word("seed", "5"));
            told1.Append('\n').Append(leftOut).Append("\ntime: ").Append(string.Join(", ", spent)).Append(" (").Append(threads).Append(" threads for the model)\n");
            File.WriteAllText(Path.Combine(into, "numbers.csv"), csv.ToString());
            File.WriteAllText(Path.Combine(into, "told.txt"), told1.ToString());
            File.WriteAllText(Path.Combine(into, "earth.csv"), SatEarth(got, day));
            File.WriteAllText(Path.Combine(into, "places.txt"), spots.ToString());
            string G(string what, string how = "0") => got.TryGetValue("planet|" + what, out double value) && !double.IsNaN(value) ? value.ToString(how, c) : "-";
            string line = "clear " + G("clear %") + "%, low cloud " + G("low cloud %") + "%, high " + G("high cloud %") + "%, rain sheets " + G("rain sheet %", "0.0") + "%, thunder " + G("thunder %", "0.00") + "%; at a time " + G("towers at a time") + " towers, " + G("anvils at a time") + " anvils ("
                + G("anvils within 30 degrees %") + "% within 30 degrees, " + G("anvils on mountains %") + "% on mountains), " + G("spiky at a time", "0.0") + " spiky, " + G("tilted at a time", "0.0") + " tilted; " + G("lows at a time", "0.0") + " lows";
            SatelliteSheets.Discs(Path.Combine(into, "disc.png"), name + ": " + set1, line, discs, side);
            SatelliteSheets.Hours(Path.Combine(into, "hours.png"), name + ": " + set1, shown, titles, 3 * side / 5);
            SatelliteSheets.Maps(Path.Combine(into, "map.png"), name + ": " + set1, days, air.Land, count.MapLow, count.MapHigh, count.MapThunder, count.MapAnvils, count.MapSpikes, count.Looks, looksOfCells);
            Conditions.Clear();
            return told1.ToString();
        }

        // The Earth's yardstick (docs-research\refactor\globe\earth-yardstick.csv): the same numbers of this run, by their numbers there. Those it cannot give are left out. tools\satellite.ps1 lays the two side by side.
        private static string SatEarth(Dictionary<string, double> got, double day)
        {
            double P(string what) => got.TryGetValue("planet|" + what, out double v) ? v : double.NaN;
            double Lat(int from, int to, string what, bool share)
            {
                double sum = 0.0, all = 0.0;
                for (int b = from / 5; b < to / 5; b++)
                {
                    double area = got["lat " + 5 * b + "|area"], v = got["lat " + 5 * b + "|" + what];
                    sum += share ? v * area : v;
                    all += area;
                }

                return share ? sum / all / 100.0 : sum;
            }

            double Hours(string what, bool byArea, params int[] hours)
            {
                double some = 0.0, all = 0.0;
                for (int h = 0; h < 24; h++)
                {
                    double v = got["hour " + h + "|" + what];
                    all += v;
                    some += Array.IndexOf(hours, h) >= 0 ? v : 0.0;
                }

                return all > 0.0 ? some / all : double.NaN;
            }

            int[] night = { 18, 19, 20, 21, 22, 23, 0, 1, 2, 3, 4, 5 }, deep = { 21, 22, 23, 0, 1, 2, 3, 4, 5 };
            var belts = new[] { Lat(0, 10, "any cloud %", true), Lat(10, 20, "any cloud %", true), Lat(20, 35, "any cloud %", true), Lat(35, 50, "any cloud %", true), Lat(50, 65, "any cloud %", true), Lat(65, 90, "any cloud %", true) };
            // (The clear belt of the subtropics is meant, not the bare poles: looked for up to 60 degrees.)
            int clear = Enumerable.Range(0, 11).OrderBy(b => got["lat " + 5 * b + "|any cloud %"] + got["lat " + 5 * (b + 1) + "|any cloud %"]).First();
            double clearest = Lat(5 * clear, 5 * clear + 10, "any cloud %", true), storms = Math.Max(Lat(0, 90, "storms at a time", false), 1e-9), anvils = Math.Max(Lat(0, 90, "anvils at a time", false), 1e-9);
            int peak = Enumerable.Range(0, 24).OrderByDescending(h => got["hour " + h + "|storms of low ground and hills at a time"]).First();
            double anvilsOnSnow = got["snow and ice|anvils per 1000 km2"] * got["snow and ice|area %"] / Math.Max(got["planet|anvils per 1000 km2"] * 100.0, 1e-9), hidden = (P("anvils hide %") + P("towers hide %")) / 100.0;
            var all1 = new List<KeyValuePair<string, double>>();
            void Put(string no, double value) => all1.Add(new KeyValuePair<string, double>(no, double.IsInfinity(value) ? double.NaN : value));
            Put("E01", P("any cloud %") / 100.0);
            for (int b = 0; b < 6; b++) Put("E0" + (2 + b), belts[b]);
            Put("E08", belts[0] - clearest);
            Put("E09", belts[4] - clearest);
            Put("E10", 5 * clear + 5);
            Put("E12", (P("scattered heaps %") + P("broken heaps %")) / 100.0);
            Put("E13", P("grey sheet %") / 100.0);
            Put("E14", Lat(0, 90, "heaps' share %", true));
            Put("E15", P("towers hide %") / 100.0);
            Put("E16", hidden);
            Put("E17", P("high cloud %") / 100.0 + P("anvils hide %") / 100.0);
            Put("E18", Lat(0, 15, "high cloud %", true) / Math.Max(Lat(5 * clear, 5 * clear + 10, "high cloud %", true), 1e-4));
            Put("E19", Lat(35, 65, "rain sheet %", true));
            Put("E20", Lat(0, 35, "storms at a time", false) / storms);
            Put("E21", Lat(0, 20, "anvils at a time", false) / anvils);
            Put("E22", Lat(50, 90, "anvils at a time", false) / anvils);
            Put("E24", P("anvils on mountains %") / 100.0);
            Put("E25", anvilsOnSnow);
            Put("E26", peak);
            Put("E27", Hours("storms of low ground and hills at a time", false, 15, 16, 17) / Math.Max(Hours("storms of low ground and hills at a time", false, 9, 10, 11), 1e-3));
            Put("E28", P("heaps wide km"));
            Put("E32", P("anvils wide radii middle"));
            Put("E33", P("height to width middle"));
            Put("E35", P("anvils at a time") + P("anvils left at a time"));
            Put("E40", P("lows at a time"));
            Put("E41", P("towers with anvils last min") * 60.0 / day);
            Put("E42", P("lows last days"));
            Put("E43", P("heaps last min"));
            Put("E44", P("clouds within 20 degrees going west %") / 100.0);
            Put("E45", P("clouds at 35-60 going east %") / 100.0);
            Put("E46", P("clouds at 35-60 against within 20, speed"));
            Put("E47", P("lows go east %") / 100.0);
            Put("E48", P("towers go widths in a life"));
            Put("E50", Hours("storms at a time", false, night));
            Put("E51", Hours("storms at a time", false, deep));
            Put("E52", Enumerable.Range(0, 24).Count(h => got["hour " + h + "|storms at a time"] <= 0.0));
            Put("E53", Hours("storms of lows at a time", false, night));
            Put("E55", Hours("steady rain %", true, night));
            Put("E56", (P("steady rain %") + P("showers %")) / 100.0);
            Put("E57", Lat(35, 90, "steady rain %", true) / Math.Max(Lat(35, 90, "steady rain %", true) + Lat(35, 90, "showers %", true), 1e-6));
            Put("E58", P("of 100 heaps dry"));
            Put("E59", P("of 100 heaps with a shower"));
            Put("E60", P("of 100 heaps with thunder"));
            Put("E61", P("in one go: shower min"));
            Put("E62", P("in one go: thunder min"));
            Put("E63", P("in one go: steady rain min") * 60.0 / day);
            Put("E64", P("in one go: overcast min") * 60.0 / day);
            Put("E65", P("thunder heard at 0-10 %") / 100.0);
            Put("E66", P("thunder heard at 25-35 %") / 100.0);
            Put("E67", P("thunder heard at 50-60 %") / 100.0);
            Put("E68", P("lightning lasts min"));
            return "no,value\n" + string.Concat(all1.Select(one => one.Key + "," + (double.IsNaN(one.Value) ? "" : one.Value.ToString("0.####", CultureInfo.InvariantCulture)) + "\n"));
        }

        // The global settings that are not 1, as the sliders stand (what those with a curve come to in the model is less: SettingCurve).
        private static string SatSettings()
        {
            var all = new List<string>();
            void One(string what, float value) { if (Math.Abs(value - 1f) > 1e-4f) all.Add(what + " " + value.ToString("0.##", CultureInfo.InvariantCulture)); }
            One("moisture", WeatherState.ModelMoisture); One("rain", WeatherState.ModelRain); One("wind", WeatherState.ModelWind); One("warmth", WeatherState.ModelHeat); One("high cloud", WeatherState.ModelHigh); One("dust", WeatherState.ModelDust); One("spin", WeatherState.ModelSpin);
            One("heaps", WeatherState.ModelRising); One("thunderstorms", WeatherState.ModelInstability); One("lid", WeatherState.ModelLid); One("lows", WeatherState.ModelLowsLikely); One("low size", WeatherState.ModelLowsSize); One("low strength", WeatherState.ModelLowsStrength);
            One("cloud size", WeatherState.WxCellSize); One("cloud life", WeatherState.WxCellLife); One("weather depth", WeatherState.WeatherDepth);
            return all.Count == 0 ? "all at 1" : string.Join(", ", all);
        }

        // The tables to read.
        private static void SatTell(StringBuilder text, string name, string set, Dictionary<string, double> got, double days, double day, string seed)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            string V(string place, string what, string how) => (got.TryGetValue(place + "|" + what, out double value) && !double.IsNaN(value) ? value.ToString(how, c) : "-").PadLeft(7);
            text.Append("# ").Append(name).Append(": ").Append(set).Append("\n").Append(days.ToString("0.#", c)).Append(" days of ").Append((day / 3600.0).ToString("0.##", c)).Append(" h counted, seed ").Append(seed).Append("\n");
            string[] scopes = Enumerable.Range(0, 1 + SatBelts).Concat(Enumerable.Range(1 + SatBelts + SatBelts / 2, SatHeights + SatGrounds)).Select(SatScopeName).ToArray();
            void Table(string title, string[] heads, string[] whats, string[] hows)
            {
                text.Append('\n').Append(title).Append('\n').Append("".PadRight(14)).Append(string.Join("", heads.Select(h => h.PadLeft(8)))).Append('\n');
                foreach (string place in scopes)
                {
                    text.Append(place.PadRight(14));
                    for (int k = 0; k < whats.Length; k++)
                        text.Append(' ').Append(V(place, whats[k], hows[Math.Min(k, hows.Length - 1)]));
                    text.Append('\n');
                }
            }

            Table("share of the ground, % (the first seven come to 100)", new[] { "clear", "veil", "scatt", "broken", "sheet", "rain", "fog", "| low", "high", "any", "steady", "drizz", "showers", "thunder", "steep" }, SatShares.Select(s => s + " %").ToArray(), new[] { "0.0", "0.0", "0.0", "0.0", "0.0", "0.0", "0.0", "0.0", "0.0", "0.0", "0.0", "0.0", "0.00", "0.00", "0.0" });
            Table("cells to 1000 square km (the planet has 45,239)", new[] { "area%", "heaps", "grown", "towers", "raining", "storms", "anvils", "left", "spiky", "tilted", "both", "overtop", "in hill", "tow.%", "anv.%" },
                new[] { "area %" }.Concat(SatCells.Select(s => s + " per 1000 km2")).Concat(SatHides.Select(s => s + " %")).ToArray(), new[] { "0.0", "0", "0.00", "0.00", "0.00", "0.000", "0.000", "0.000", "0.000", "0.000", "0.000", "0.000", "0.000", "0.00", "0.00" });
            Table("the tall ones (over a quarter of the weather depth): middle, 1 in 20, most", new[] { "high km", "1in20", "most", "h/width", "1in20", "most", "lean", "1in20", "most", "over km", "1in20", "most", "top km", "1in20", "most" },
                SatShapes.Take(5).SelectMany(s => new[] { s + " middle", s + " 1 in 20", s + " most" }).ToArray(), new[] { "0.0", "0.0", "0.0", "0.00", "0.00", "0.00", "0", "0", "0", "0.0", "0.0", "0.0", "0.0", "0.0", "0.0" });
            Table("the air", new[] { "rising", "unstab", "wind", "shear", "warmth", "lid km", "ceil km" }, SatMeans, new[] { "0.00", "0.00", "0.0", "0.0", "0.0", "0.00", "0.00" });

            text.Append("\nthe storms' own anvils by latitude (either side of the equator) and height of the ground: how many at a time, and to 1000 square km\n");
            for (int b = 0; b < SatBelts / 2; b++)
            {
                string belt = SatScopeName(1 + SatBelts + b);
                text.Append(belt.PadRight(8));
                foreach (string high in SatHeightNames)
                    text.Append("  ").Append(high).Append(V(belt + " " + high, "anvils per 1000 km2", "0.000")).Append(" on ").Append(V(belt + " " + high, "area %", "0.0")).Append("% of the planet;");
                text.Append("  spiky or tilted there ").Append(V(belt, "spiky per 1000 km2", "0.000")).Append(V(belt, "tilted per 1000 km2", "0.000"));
                text.Append("  cells go east").Append(V(belt, "cells go east m/s", "0.0")).Append(" poleward").Append(V(belt, "cells go poleward m/s", "0.0")).Append(" m/s, lows").Append(V(belt, "lows at a time", "0.0")).Append('\n');
            }

            text.Append("\nby the hour of the place's own sun (12: highest): shares of the ground, %, and how many cells at a time\nhour").Append(string.Concat(new[] { "low", "showers", "thunder", "steady", "drizzle", "heaps", "showers", "storms", "of lows", "of lowl.", "anvils" }.Select(h => h.PadLeft(9)))).Append('\n');
            for (int h = 0; h < 24; h++)
                text.Append(h.ToString().PadLeft(4)).Append(string.Concat(SatHourly.Skip(1).Select((what, k) => "  " + V("hour " + h, what, k == 0 || k == 3 || k == 4 ? "0.0" : k == 5 ? "0" : k == 2 ? "0.000" : "0.00")))).Append('\n');

            text.Append("\nthe planet:");
            foreach (KeyValuePair<string, double> one in got.Where(p => p.Key.StartsWith("planet|") && !p.Key.EndsWith("km2") && (p.Key.Contains("at a time") || p.Key.Contains("last") || p.Key.Contains("lows") || p.Key.Contains("degrees %") || p.Key.Contains("on mountains") || p.Key.Contains("off the wind") || p.Key.Contains("patches") || p.Key.Contains("wide km") || p.Key.Contains("anvil half length") || p.Key.Contains("of 100") || p.Key.Contains("a place has") || p.Key.Contains("in one go") || p.Key.Contains("rain pieces") || p.Key.Contains("radii") || p.Key.Contains("clouds "))))
                text.Append("\n  ").Append(one.Key.Substring(7).PadRight(40)).Append(double.IsNaN(one.Value) ? "-" : one.Value.ToString("0.##", c));
            text.Append('\n');
        }

        // The places worth a picture from near by: the oddest shapes and the greatest anvils of a moment. "which kind latitude longitude ...".
        private static void SatSpots(string which, Condition[] told, AirModel air, CellSet set, Vector3 foot, float scale, StringBuilder into)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var odd = new List<KeyValuePair<float, string>>();
            var anvils = new List<KeyValuePair<float, string>>();
            var towers = new List<KeyValuePair<float, string>>();
            void Cap(AnvilShape a, float basis)
            {
                if (a.Amount > 0.3f)
                    anvils.Add(new KeyValuePair<float, string>(a.Amount * a.Radius, string.Format(c, "{0:0.00} {1:0.00} base {2:0} height {3:0} half-width {4:0} old {5:0.00} anvil {6:0.00} stretch {7:0.0} tower-half-width {8:0} lean {9:0.000} {10:0.000} {11:0.000}",
                        MathHelper.ToDegrees((float)Math.Asin(MathHelper.Clamp(a.Way.Y, -1f, 1f))), MathHelper.ToDegrees((float)Math.Atan2(a.Way.Z, a.Way.X)), basis, a.Top - basis, a.Radius, a.Old, a.Amount, a.Stretch, a.Core, 0.3f * a.Along.X, 0.3f * a.Along.Y, 0.3f * a.Along.Z)));
            }

            for (int kind = 0; kind < 3; kind++)
                for (int n = 0; n < set.Count[kind]; n++)
                {
                    Cell cell = set.Cells[kind][n];
                    int at = SatPlaces.Cell(cell.Way);
                    if (kind == 2)
                    {
                        Cap(cell.OwnAnvil, told[at].Base);
                        Cap(cell.LeftAnvil, told[at].Base);
                    }

                    var one = new SatCell(ref cell, told[at].Top, air.Land.Height[at], air.Depth, scale);
                    if (!one.Seen || !one.Tall)
                        continue;
                    float lat = MathHelper.ToDegrees((float)Math.Asin(MathHelper.Clamp(cell.Way.Y, -1f, 1f))), lon = MathHelper.ToDegrees((float)Math.Atan2(cell.Way.Z, cell.Way.X));
                    string line = string.Format(c, "{0:0.00} {1:0.00} base {2:0} height {3:0} half-width {4:0} times-as-high-as-wide {5:0.00} lean-degrees {6:0} over-the-ceiling {7:0} ground {8:0} age {9:0.00} rain {10:0.00} charge {11:0.00} anvil {12:0.00} half-width {13:0} stretch {14:0.0} lean {15:0.000} {16:0.000} {17:0.000}",
                        lat, lon, cell.Base, cell.Height, cell.Radius, one.Aspect, MathHelper.ToDegrees((float)Math.Atan(one.Lean)), one.Above, air.Land.Height[at], cell.Age, cell.Rain, cell.Charge, cell.OwnAnvil.Amount, cell.OwnAnvil.Radius, cell.OwnAnvil.Stretch, cell.Lean.X, cell.Lean.Y, cell.Lean.Z);
                    odd.Add(new KeyValuePair<float, string>(one.Out * Math.Max(one.Aspect, 0.5f) * (0.6f + one.Lean) * Math.Min(cell.Radius / (0.07f * air.Depth), 1f), line));
                    towers.Add(new KeyValuePair<float, string>(one.Out * cell.Radius, line));
                }

            void Say(string what, List<KeyValuePair<float, string>> all, int most)
            {
                int n = 0;
                foreach (KeyValuePair<float, string> one in all.OrderByDescending(p => p.Key).Take(most))
                    into.Append(which).Append(' ').Append(what).Append(++n).Append(' ').Append(one.Value).Append('\n');
            }

            Say("odd", odd, 6);
            Say("tower", towers, 6);
            Say("anvil", anvils, 6);
        }

        // ---- the same by the real drawing ------------------------------------------------------------------------------------------

        // The storms of the next `scan` minutes, a line each: when they are there, where and how large at their height, and how the ground lies within 12 km. For choosing where a film stands.
        private static string StormsAhead(WeatherMap map, int minutes)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var field = new CellField();
            var set = new CellSet();
            var storms = new Dictionary<long, Cell>();
            var spans = new Dictionary<long, int[]>();
            for (int n = 0; n <= minutes; n += 5)
            {
                map.Followed(n == 0 ? 0 : (int)Math.Round(300.0 / map._air.Dt), 1);
                using (ConditionsView view = map.SatTold())
                {
                    CellRule rule = SatRule(view);
                    field.Make(view, map._air.Clock);
                    rule.Find(field, Vector3.Up, new[] { 1e-3f, 1e-3f, 1e6f }, set);
                    for (int k = 0; k < set.Count[2]; k++)
                    {
                        Cell a = set.Cells[2][k];
                        if (a.Radius < 900f || a.Rain < 0.3f)
                            continue;
                        long key = ((long)a.Patch << 32) ^ (a.Round & 0xFFFFFFF);
                        if (!storms.TryGetValue(key, out Cell most) || a.Charge * 4f + a.Rain > most.Charge * 4f + most.Rain)
                            storms[key] = a;
                        if (!spans.TryGetValue(key, out int[] span))
                            spans[key] = span = new[] { n, n, n };
                        span[1] = n;
                        if (storms[key].Age == a.Age)
                            span[2] = n;
                    }
                }
            }

            var said = new StringBuilder("ok\n");
            foreach (KeyValuePair<long, Cell> one in storms.OrderByDescending(o => o.Value.Charge * 4f + o.Value.Rain).Take(60))
            {
                Cell a = one.Value;
                Vector3 east = Conditions.East(a.Way), north = Conditions.North(a.Way);
                float low = Planets.Now.LowGround, least = float.MaxValue, most = float.MinValue;
                for (int k = 0; k < 72; k++)
                {
                    float turn = k * MathHelper.TwoPi / 24f, off = 4000f * (1 + k / 24) / low, g = Globe.At(map._land.Height, Globe.W, Globe.H, Vector3.Normalize(a.Way + (east * (float)Math.Cos(turn) + north * (float)Math.Sin(turn)) * off));
                    least = Math.Min(least, g);
                    most = Math.Max(most, g);
                }

                int[] span = spans[one.Key];
                said.Append(string.Format(c, "ok storm {0:0.00} {1:0.00} there from {2} to {3}, at its height {4} min: charge {5:0.00} rain {6:0.00} radius {7:0} height {8:0} base {9:0}, ground {10:0} (round it {11:0} to {12:0}), goes {13:0.0} east {14:0.0} north m/s\n",
                    Math.Asin(a.Way.Y) * 180.0 / Math.PI, Math.Atan2(a.Way.Z, a.Way.X) * 180.0 / Math.PI, span[0], span[1], span[2], a.Charge, a.Rain, a.Radius, a.Height, a.Base, Globe.At(map._land.Height, Globe.W, Globe.H, a.Way), least, most,
                    Vector3.Dot(a.Drift, east) * low, Vector3.Dot(a.Drift, north) * low));
            }

            return said.ToString();
        }

        // A camera on the ground: foot= its latitude and longitude, to= what it looks at, tilt= degrees over the horizon, sunup= and sunaside= the sun's height and how far to the right of the view, up= metres over the ground.
        private static void StandAt(WeatherMap map, Planned plan, TourView one)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            float[] foot = plan.Word("foot").Split(' ').Select(v => float.Parse(v, c)).ToArray(), to = plan.Word("to").Split(' ').Select(v => float.Parse(v, c)).ToArray();
            one.Foot = SatWay(foot[0], foot[1]);
            Vector3 there = SatWay(to[0], to[1]), along = Vector3.Normalize(there - one.Foot * Vector3.Dot(there, one.Foot)), right = Vector3.Cross(along, one.Foot);
            one.Height = Globe.At(map._land.Height, Globe.W, Globe.H, one.Foot) + plan.Number("up", 3f);
            float tilt = MathHelper.ToRadians(plan.Number("tilt", 12f)), up = MathHelper.ToRadians(plan.Number("sunup", 40f)), aside = MathHelper.ToRadians(plan.Number("sunaside", 120f));
            one.Forward = along * (float)Math.Cos(tilt) + one.Foot * (float)Math.Sin(tilt);
            one.Lens = plan.Number("lens", one.Lens);
            one.Sun = Vector3.Normalize(one.Foot * (float)Math.Sin(up) + (along * (float)Math.Cos(aside) + right * (float)Math.Sin(aside)) * (float)Math.Cos(up));
        }

        // Many moments one after another through one camera (film=, see SatelliteReal).
        private static string Filmed(Planned plan, TourView one, string path, int film)
        {
            WeatherMap map = SatOpen(plan.Word("state"), out string why);
            if (map == null)
                return "failed: " + why;
            map.Followed((int)Math.Round(plan.Number("from", 0f) * 60.0 / map._air.Dt), 1);
            double steps = plan.Number("till", 180f) * 60.0 / map._air.Dt;
            int first = (int)plan.Number("first", 0f), each = Math.Max((int)plan.Number("each", 1f), 1), gone = 0, drawn = 0;
            for (int n = 0; n < film; n++)
            {
                string to = Path.Combine(Path.GetDirectoryName(path), n.ToString("0000", CultureInfo.InvariantCulture) + ".png");
                if (n % each != first || File.Exists(to))
                    continue;
                // (Between two steps of the weather the moment lies between them, as in the game.)
                double at = steps * n / film;
                int by = (int)Math.Ceiling(at - 1e-6) - gone;
                map.Followed(by, 1);
                gone += by;
                map.SatAsItIs();
                map._clock -= Math.Max(gone - at, 0.0) * map._air.Dt;
                Conditions.Clear();
                Tour.Now = one;
                try
                {
                    string said = Sky.Picture(new byte[W * H * 2], to, Sky.TestFlicker > 1.5f ? 5 : 1);
                    if (!said.StartsWith("ok"))
                        return said;
                }
                finally
                {
                    Tour.Now = null;
                }

                drawn++;
            }

            return "ok: " + drawn + " pictures, a step of the weather is " + map._air.Dt.ToString("0.0", CultureInfo.InvariantCulture) + " s, " + ((int)steps) + " steps in all";
        }

        /// <summary>
        /// A moment a run has kept, drawn as the game draws it, and beside it the cheap view through the same camera. `asked`: state (a file), what (disc, or a place of places.txt), way (its latitude,longitude),
        /// height (metres over the low ground of what is looked at), lean (its lean, x,y,z), lon (the satellite's), path (where the picture goes: a .png), from (radii from the planet's middle), off (metres from the thing).
        /// </summary>
        public static string SatelliteReal(string asked)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var plan = new Planned(asked);
            Resolved.Fresh();
            MadeUpNew();        // (for what stands behind every picture of the made-up planet: its record, its ground)
            WeatherMap map = SatOpen(plan.Word("state"), out string why);
            if (map == null)
                return "failed: " + why;
            string path = plan.Word("path"), what = plan.Word("what", "disc");
            float low = Planets.Now.LowGround;
            Vector3 sun = Vector3.Normalize(map._sky.At(map._clock)), foot = SatWay(0.0, plan.Number("lon", 0f));
            var one = new TourView { Name = what, Title = what, Foot = foot, Sun = sun };
            if (what == "disc")
            {
                float from = plan.Number("from", SatelliteView.Geostationary);
                one.Height = (from - 1f) * low;
                one.Forward = -foot;
                one.Lens = plan.Number("lens", 0f) > 0f ? plan.Number("lens", 0f) : SatelliteView.LensOf(from);
                one.Up = SatelliteView.PictureUp;
            }
            else if (plan.Word("storm").Length == 0 && plan.Word("foot").Length == 0)
            {
                float[] of = plan.Word("way").Split(' ', ',').Select(v => float.Parse(v, c)).ToArray();
                float off = plan.Number("off", 14000f), high = plan.Number("height", 3000f);
                Vector3 way = SatWay(of[0], of[1]);
                // As square to the way it leans as may be, so that its lean is seen, from where the least other cloud stands in the way, with the sun rather behind; a little over its middle, or over the ground there.
                string[] leans = plan.Word("lean", "0,0,0").Split(' ', ',');
                var lean = new Vector3(float.Parse(leans[0], c), float.Parse(leans[1], c), float.Parse(leans[2], c));
                Vector3 along = lean.LengthSquared() > 1e-4f ? Vector3.Normalize(lean - way * Vector3.Dot(lean, way)) : Conditions.East(way), square = Vector3.Cross(along, way), back = square;
                float least = float.MaxValue;
                using (ConditionsView view = map.SatTold())
                    for (int k = 0; k < 24; k++)
                    {
                        float turn = k * MathHelper.TwoPi / 24f, aside = (float)Math.Abs(Math.Sin(turn)), costs = aside > 0.75f ? 9f : 0.6f * aside;
                        Vector3 side = square * (float)Math.Cos(turn) + along * (float)Math.Sin(turn);
                        for (int j = 2; j <= 5; j++)
                            costs += 0.35f * view.At(Vector3.Normalize(way + side * (0.2f * j * off / low))).Low;
                        costs -= 0.3f * Vector3.Dot(side, sun);
                        if (costs < least) { least = costs; back = side; }
                    }

                one.Foot = Vector3.Normalize(way * (float)Math.Cos(off / low) + back * (float)Math.Sin(off / low));
                float ground = 0f;
                for (int k = 0; k <= 10; k++)
                    ground = Math.Max(ground, Globe.At(map._land.Height, Globe.W, Globe.H, Vector3.Normalize(one.Foot + (way - one.Foot) * (0.05f * k))) - high * 0.04f * k);
                one.Height = Math.Max(high + 0.05f * off, ground + 200f);
                one.Forward = Vector3.Normalize(way * (low + high) - one.Foot * (low + one.Height));
                // (Night there: the sun is lifted, for the shape is what is asked for.)
                if (Vector3.Dot(sun, way) < 0.35f)
                    one.Sun = Vector3.Normalize(way * 0.6f + back * 0.7f);
            }

            // (film=180: that many pictures, from=0 and till=180 minutes on, one camera that stands still: where it sees best the storm that is there at `at` minutes. Only those from `first` on, every `each`-th, and none that is there already.)
            int film = (int)plan.Number("film", 0f);
            if (plan.Number("scan", 0f) > 0f)
                return StormsAhead(map, (int)plan.Number("scan", 0f));
            if (film > 0 && plan.Word("foot").Length == 0)
            {
                map.Followed((int)Math.Round(plan.Number("at", 60f) * 60.0 / map._air.Dt), 1);
                map.SatAsItIs();
            }

            if (plan.Word("foot").Length > 0)
                StandAt(map, plan, one);
            else if (plan.Word("storm").Length > 0)
                AnvilEye(map, plan, one);
            if (film > 0)
                return Filmed(plan, one, path, film);
            Tour.Now = one;
            string said;
            try
            {
                said = Sky.Picture(new byte[W * H * 2], path, Sky.TestFlicker > 1.5f ? 5 : 1);       // (5: a view that moves and is measured, with the same camera, sun and weather)
            }
            finally
            {
                Tour.Now = null;
            }

            if (what != "disc" || !said.StartsWith("ok"))
                return said;

            // The cheap one through the same camera, and how far the two agree.
            int wide, tall;
            using (var picture = new System.Drawing.Bitmap(path))
            {
                wide = picture.Width;
                tall = picture.Height;
            }

            using (ConditionsView view = map.SatTold())
            {
                var field = new CellField();
                var set = new CellSet();
                CellRule rule = SatRule(view);
                field.Make(view, map._clock);
                rule.Find(field, Vector3.Up, SatReach(rule, false), set);
                var eye = new SatelliteView(foot, 1.6f * (Sky.TestHides > 0.5f ? Math.Max(tall, 1080) : tall), plan.Number("from", SatelliteView.Geostationary), plan.Number("lens", 0f));
                eye.Build(map, view, rule, set, MathHelper.Clamp(Resolved.Now.WxCellSize, 0.25f, 4f));
                if (Sky.TestHides > 0.5f)
                {
                    float[] told = eye.Covers(wide, tall);
                    var bytes = new byte[told.Length * 4];
                    Buffer.BlockCopy(told, 0, bytes, 0, bytes.Length);
                    File.WriteAllBytes(Path.ChangeExtension(path, ".told"), bytes);
                }

                said += SatelliteSheets.Beside(path, eye.Disc(wide, tall, sun, false), eye, set, wide, tall, sun);
            }

            Conditions.Clear();
            return said;
        }
    }
}
