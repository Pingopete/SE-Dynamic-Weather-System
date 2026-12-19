using System;
using System.IO;
using VRageMath;

namespace WeatherSurfaces
{
    // How the snow of the ground record lies by height (GroundRecord.cs): white peaks over bare valleys inside one cell.
    //
    // A cell of the planet is hundreds of metres wide, on a large planet kilometres, and the ground in it goes up and down by
    // hundreds. With one amount of snow to a cell a mountain and the valley at its foot were white or bare together, all
    // of it as the cell's ground is on the whole. But the weather itself goes by height: it is a degree colder for every so many
    // metres up, so rain is snow from one height on, and from another nothing thaws. So there are two more numbers to a
    // cell. Snow is what it was, the amount on ground as high as the cell lies on the whole, and
    //
    //   Foot   the height under which none of it lies,
    //   Line   the height from which up the cover is whole, whatever there is lower down.
    //
    // What lies at any height follows from the three (SnowAt): nothing under the foot, Snow from there to the line, a whole cover over it,
    // and each of the two edges spread over the height that makes a degree. At the cell's own height that is Snow, always. While that is nothing
    // or a whole cover there is only one edge, and foot and line are the same number.
    //
    // The two are heights, so they do not go by how the ground in the cell lies, and whoever reads the record brings the
    // height of his own place: the shader that of each pixel. They move by the same two rules that Snow is moved on by, read
    // the other way about, as the height at which the rule does a thing and not as what it does at one height (Slope):
    //
    //   - A fall lays snow from the height where more of it is snow than the rest can wash away, and washes snow off under that.
    //   - A thaw takes the snow from below: at each height it takes the longer the less warm it is there, so the edge climbs, ever slower,
    //     towards the height of freezing.
    //
    // How good that is against the rule itself, worked out for a hundred heights one by one through months of made-up weather, tools\ground-check.ps1 measures.
    //
    // It takes the survey of the ground (how high each cell lies, and from what to what the ground in it goes). Until there is one, or with no
    // weather model, no heights are known, and a cell has one amount as before (Store.Lined).
    internal static partial class GroundRecord
    {
        /// <summary>A foot or a line that is over all the ground there is, metres; and, less than nothing, one that is under it.</summary>
        internal const float Nowhere = 1e6f;

        private const float Edge = 1f;      // degrees: over so much height (what makes it a degree colder) an edge of the snow is spread

        /// <summary>How one piece of ground lies, and what its warmth is by height.</summary>
        internal struct Rise
        {
            public float Ground;            // metres over the low ground: the height its Snow is at
            public float Zero;              // the same: the height at which the ground freezes here
            public float Degree;            // metres up that make it a degree colder
            public float Least, Most;       // no ground round here lies under the one or over the other
        }

        /// <summary>How much snow lies at a height where the three numbers are these: 0 to 1. (`edge`: metres that each edge is spread over. The shader has the same: WS_CellAt.)</summary>
        internal static float SnowAt(float snow, float foot, float line, float height, float edge)
        {
            return Math.Max(snow * MathHelper.Clamp((height - foot) / edge + 0.5f, 0f, 1f), MathHelper.Clamp((height - line) / edge + 0.5f, 0f, 1f));
        }

        // If the cell is bare at its own height, its only snow lies above the line. A fall there
        // can still be cold enough to leave powder, even when the valley receives rain. Use the
        // warmth at the line as a conservative estimate. AddCell limits the result to the local cover.
        internal static float StepOnSlope(ref float wet, ref float snow, ref float dust, ref float foot, ref float line,
            in Weather here, in Rise rise, in Paces by, float loose)
        {
            float was = snow;
            float powder = Step(ref wet, ref snow, ref dust, here, by, loose);
            Slope(ref foot, ref line, was, snow, here, rise, by);
            if (snow > 0f || line >= Nowhere || line < rise.Zero || by.Player <= 0f)
                return powder;
            float falls = here.Rain + here.Snow;
            if (loose <= 0f && falls < Trace)
                return 0f;
            float warmth = (rise.Zero - line) / rise.Degree;
            return Powder(loose, falls * Land.Cold(warmth) * Land.Stays(warmth), 1f, by);
        }

        /// <summary>
        /// The foot and the line of the snow on one piece of ground moved on, after Step has moved its Snow on: from `was` to `now`.
        /// </summary>
        internal static void Slope(ref float foot, ref float line, float was, float now, in Weather here, in Rise rise, in Paces by)
        {
            if (by.Player <= 0f)
                return;

            // (Nearly everywhere there is nothing to do: all of the ground is far under the one or far over the other.)
            float falls = here.Rain + here.Snow;
            if (now >= 1f && was >= 1f && line <= -Nowhere && rise.Zero + 0.5f * rise.Degree <= rise.Least || now <= 0f && was <= 0f && line >= Nowhere && (falls < Trace || rise.Zero - 1.5f * rise.Degree >= rise.Most))
                return;

            float half = 0.5f * Edge * rise.Degree, low = MathHelper.Clamp(foot, rise.Least, rise.Most), up = MathHelper.Clamp(line, rise.Least, rise.Most);
            if (falls >= Trace)
            {
                // From this height up the fall lays snow. Under it more of it is rain, which takes off more than the rest lays.
                float lays = falls * by.Player / by.BuildSnow, washes = falls * by.Player / by.BuildRain * by.WashesSnow;
                float lies = LiesUnder(washes / lays), from = rise.Zero - lies * rise.Degree;
                if (from < up)
                {
                    // (What comes down on the ground between that height and the line is told by the cell's own amount, as far as the
                    // cell's ground is among it. Where it is not, the line comes down instead.)
                    float own = now < 1f ? MathHelper.Clamp((rise.Ground - from) / ((lies - Land.StaysWhole) * rise.Degree + 0.01f), 0f, 1f) : 0f;
                    up += (from - up) * Soon(2f * lays * (1f - own));
                }
                else if (was >= 1f && now < 1f)
                {
                    up = from;
                }
                else
                {
                    up += (from - up) * Soon(2f * washes);
                }

                if (now > 0f && now < 1f)
                {
                    // (The foot of what has come to lie: where it fell to, weighed by how much of all there is fell now.)
                    float to = Math.Min(from, rise.Ground - half);
                    if (was <= 0f)
                        low = to;
                    else if (to < low)
                        low += (to - low) * MathHelper.Clamp((now - was) / now, 0f, 1f);
                    else
                        low += (to - low) * Soon(2f * washes / now);
                }
            }
            else if (by.Planet > 0f)
            {
                float days = by.Planet / 86400f;
                if (now > 0f && now < 1f)
                {
                    if (now < was)
                    {
                        // The ground here has had so much of its cover taken. As long as the weather is what it is, half as much has gone from
                        // the height at which it goes half as fast: that is where the line is.
                        float goes = Loss((rise.Zero - rise.Ground) / rise.Degree), to = rise.Zero - Warmth(0.5f * goes) * rise.Degree;
                        up = was >= 1f ? to : Math.Max(up, to);

                        // And from where it goes so much faster that only half of what lies here is left, the foot: if the thaw has had the time to get there.
                        low = Math.Max(low, Math.Min(Climbed(low, now, rise, days), rise.Zero - Warmth(goes * (1f - 0.5f * now) / (1f - now)) * rise.Degree));
                    }
                }
                else
                {
                    up = Math.Max(up, Climbed(up, 1f, rise, days));
                }
            }

            // While the cover here is whole, or there is none, there is only the one edge, under this height or over it.
            if (now >= 1f)
                low = up = Math.Min(was < 1f ? low : up, rise.Ground - half);
            else if (now <= 0f)
                low = up = Math.Max(up, rise.Ground + half);
            else
            {
                low = Math.Min(low, rise.Ground - half);
                up = Math.Max(up, rise.Ground + half);
            }

            foot = Out(low, rise);
            line = Out(up, rise);
        }

        // The warmth under which snow comes to lie in a fall (Land.LiesUnder). It goes by how fast rain takes snow off against how fast snow lays it,
        // which is one number for a whole pass, so the last one found is kept.
        private static float LiesUnder(float washes)
        {
            Lies known = _lies;
            if (known == null || known.Washes != washes && Math.Abs(known.Washes - washes) > 1e-4f * washes)
                _lies = known = new Lies { Washes = washes, Warmth = Land.LiesUnder(washes) };
            return known.Warmth;
        }

        private sealed class Lies { public float Washes, Warmth; }

        private static volatile Lies _lies;     // (made whole before it is given out, and never changed)

        // With the weather model switched off nobody knows how warm it is at any height: what weather set by hand lays, and what goes as
        // everything does that is wet there, is one amount at every height. So a piece of ground it has moved on keeps no foot and no line
        // (none under all the ground, and the line over it, or under it where the cover is whole). Left as they were, the peaks stayed
        // white when all of it had gone, and what the hand laid did not lie under the old foot.
        private static void Flat(ref float foot, ref float line, float snow)
        {
            foot = -Nowhere;
            line = snow >= 1f ? -Nowhere : Nowhere;
        }

        // Out of all the ground round here it is Nowhere, so that most of the planet's are one of two numbers (which take no room in a file).
        private static float Out(float height, in Rise rise) => height <= rise.Least ? -Nowhere : height >= rise.Most ? Nowhere : height;

        // How near something that nears its end by this much has come to it, 0 to 1.
        private static float Soon(float by) => by < 1e-3f ? by : 1f - (float)Math.Exp(-by);

        // How much of a full cover of snow goes in a day of the planet's from ground this warm (Land.SnowLasts), and how warm it is where so much goes.
        private static float Loss(float warmth) => 86400f / Land.SnowLasts(warmth);

        private static float Warmth(float loss)
        {
            const float Frost = 0.03f, Degree = 0.4f;       // (as Land.SnowLasts has it: at freezing, and for each degree over it)
            return loss > Frost ? (loss - Frost) / Degree : 10f * (float)Math.Log(Math.Max(loss, 1e-6f) / Frost);
        }

        // How high an edge of the snow has climbed after so many days with nothing falling. The cover goes at each height by how warm it
        // is there, so the height at which half of it has gone nears the height of freezing, by half of what is left in the time that takes half the cover there;
        // and in the frost over that it still creeps on, as snow goes off into the air. (`cover`: how much lies over the edge.)
        private static float Climbed(float height, float cover, in Rise rise, float days)
        {
            float warmth = (rise.Zero - height) / rise.Degree, goes = days / Math.Max(cover, 0.05f);
            if (warmth > 0f)
                warmth /= 1f + 0.8f * goes * warmth;
            float off = 0.6f * goes;
            warmth = off > 0.2f ? -10f * (float)Math.Log(Math.Exp(-warmth / 10f) + 0.1f * off) : warmth - off / (1f + Math.Max(-warmth, 0f) * (0.1f + 0.005f * Math.Max(-warmth, 0f)));
            return rise.Zero - warmth * rise.Degree;
        }

        // ---- the planet's heights, and how warm it is by them ------------------------------------------------------

        // Between what heights the ground lies in each cell and those round it: whatever is read at a place comes of the nine cells nearest.
        private static void Reaches(Looks looks, GroundSurvey survey)
        {
            if (survey == null)
                return;
            float[] least = looks.Least, most = looks.Most;
            for (int y = 0; y < Tall; y++)
                for (int x = 0, at = y * Wide; x < Wide; x++, at++)
                {
                    float low = float.MaxValue, high = float.MinValue;
                    for (int b = -1; b <= 1; b++)
                        for (int a = -1; a <= 1; a++)
                        {
                            int from = CellOf(null, x + a, y + b);
                            low = Math.Min(low, survey.Height[from] - survey.Relief[from]);
                            high = Math.Max(high, survey.Height[from] + survey.Relief[from]);
                        }

                    least[at] = low;
                    most[at] = high;
                }
        }

        // The height of freezing over each cell at this moment, and how warm its ground is. The model says the one; of weather that
        // does not say it, it is made out from how warm the conditions have the ground at the height the cell lies at.
        private static void Warmths(Looks looks, ConditionsView view, GroundSurvey survey)
        {
            float share = view.Share, depth = view.Depth, degree = Conditions.FreezeHeight(1f, Math.Max(depth, 1f));
            float[] zero = looks.Zero, warmth = looks.Warmth, height = survey != null ? survey.Height : NoHeight;
            looks.Degree = degree;
            looks.Height = height;
            looks.Frosty = view.Old.FrostKnown && view.New.FrostKnown;
            if (view.Old.FrostKnown && view.New.FrostKnown)
            {
                float[] a = view.Old.Frost, b = view.New.Frost;
                for (int at = 0; at < Cells; at++)
                {
                    float here = a[at] + (b[at] - a[at]) * share;
                    zero[at] = here;
                    warmth[at] = (here - height[at]) / degree;
                }

                return;
            }

            Condition[] old = view.Old.Cells, next = view.New.Cells;
            for (int at = 0; at < Cells; at++)
            {
                ref Condition a = ref old[at], b = ref next[at];
                float here = WarmthOn(a.Freeze + (b.Freeze - a.Freeze) * share, a.Snow + (b.Snow - a.Snow) * share, height[at], depth);
                warmth[at] = here;
                zero[at] = height[at] + here * degree;
            }
        }

        private static readonly float[] NoHeight = new float[Cells];

        private static Rise RiseOf(Looks looks, int at)
        {
            float edge = 2f * Edge * looks.Degree;
            return new Rise { Ground = looks.Height[at], Zero = looks.Zero[at], Degree = looks.Degree, Least = looks.Least[at] - edge, Most = looks.Most[at] + edge };
        }

        // Weather set by hand to be one thing is that at every height: snow on warm ground too, and rain on the peaks.
        private static void SameAllUp(ref Rise rise, in ByHand hand, float by, in Weather here)
        {
            if (by > 0.5f && hand.Falls != null && here.Rain + here.Snow >= Trace)
                rise.Zero = hand.Falls == Materials.Snow ? -Nowhere : Nowhere;
        }

        // ---- before anybody came -----------------------------------------------------------------------------------

        // How cold a place is on the whole of a day, for what has lain there since before the weather began: the height of freezing without what the sun
        // has put on the ground just now. (The conditions tell how warm the air is, which has nearly half of that in it: AirModel.Tell.)
        private static float ZeroOfDay(ConditionsView view, Looks looks, int at)
        {
            return view.Old.FrostKnown ? (view.Old.Cells[at].Freeze - 0.45f * looks.Zero[at]) / 0.55f : looks.Zero[at];
        }

        // How much of the ground at a height is under snow that has always lain there: none at half a degree of warmth, all of it at three and a half of frost, and no more than the air is damp.
        private static float Always(float warmth) => MathHelper.Clamp((0.5f - warmth) / 4f, 0f, 1f);

        private static float Damp(in Condition here) => MathHelper.Clamp((0.95f - here.Dry) / 0.3f, 0f, 1f);

        // The foot and the line of it, where so much lies at the cell's own height.
        private static void Edges(out float foot, out float line, float snow, float damp, in Rise rise)
        {
            float half = 0.5f * Edge * rise.Degree, none = rise.Zero - 0.5f * rise.Degree, whole = 4f * rise.Degree;    // (from where up there is some, and how much higher it is all there can be)
            float low = none + whole * 0.5f * MathHelper.Clamp(snow / Math.Max(damp, 0.01f), 0f, 1f), full = (1f + snow) * 0.5f / Math.Max(damp, 0.01f), up = full <= 1f ? none + whole * full : rise.Most;
            // (Where the cell's own ground is over the height from which the cover would be whole, and yet it has less, or under the
            // foot and has some all the same, it is not by height that it lies so there: it lies so at every height. Snow that never
            // fell is not on the peaks either.)
            if (snow >= 1f)
                low = up = low > rise.Ground - half ? rise.Least : low;
            else if (snow <= 0f)
                low = up = up < rise.Ground + half ? rise.Most : up;
            else
            {
                low = low > rise.Ground - half ? rise.Least : low;
                up = up < rise.Ground + half ? rise.Most : up;
            }

            foot = Out(low, rise);
            line = Out(up, rise);
        }

        // All of them, on a planet that has none yet: just begun, or kept by a copy of the plugin that did not know of them.
        private static void LineUp(Store store, Looks looks, ConditionsView view)
        {
            Condition[] here = view.Old.Cells;
            for (int at = 0; at < Cells; at++)
            {
                Rise rise = RiseOf(looks, at);
                rise.Zero = ZeroOfDay(view, looks, at);
                Edges(out store.Foot[at], out store.Line[at], store.Snow[at], Damp(here[at]), rise);
            }

            store.Squares = new Square[0];      // (they come again from the planet's own cells)
            store.Lined = true;
        }

        // The heights are known better than they were (the survey of the ground comes in three goes), and cells lie higher or lower than was thought:
        // what their snow is at that height is read off the foot and the line, which stay. Where a height is the same nothing changes.
        private static void Resettle(Store store, Looks looks)
        {
            float edge = Edge * looks.Degree;
            for (int at = 0; at < Cells; at++)
                Resettle(ref store.Snow[at], ref store.Foot[at], ref store.Line[at], RiseOf(looks, at), edge);
            foreach (Square one in store.Squares)
            {
                if (!one.There)
                    continue;
                for (int j = 0; j < Square.Side; j++)
                    for (int i = 0; i < Square.Side; i++)
                    {
                        int at = Square.At(one.X + i, one.Y + j);
                        Resettle(ref one.Snow[at], ref one.Foot[at], ref one.Line[at], RiseOf(looks, one, one.X + i, one.Y + j), edge);
                    }
            }
        }

        private static void Resettle(ref float snow, ref float foot, ref float line, in Rise rise, float edge)
        {
            float read = SnowAt(snow, foot, line, rise.Ground, edge);
            if (Math.Abs(read - snow) > 1e-4f)
                snow = Whole(read);
            Right(ref foot, ref line, snow, rise);
        }

        // The foot and the line as they can be with so much snow at the cell's own height.
        private static void Right(ref float foot, ref float line, float snow, in Rise rise)
        {
            float half = 0.5f * Edge * rise.Degree, low = MathHelper.Clamp(foot, rise.Least, rise.Most), up = MathHelper.Clamp(line, rise.Least, rise.Most);
            if (snow >= 1f)
                low = up = Math.Min(up, rise.Ground - half);
            else if (snow <= 0f)
                low = up = Math.Max(up, rise.Ground + half);
            else
            {
                low = Math.Min(low, rise.Ground - half);
                up = Math.Max(up, rise.Ground + half);
            }

            foot = Out(low, rise);
            line = Out(up, rise);
        }

        // ---- on the finer squares ----------------------------------------------------------------------------------

        // One number to a cell of the planet's, between the four of them nearest to the middle of a small cell (as the other Between, for one that is asked about by itself).
        private static float Between(float[] of, Square one, int column, int row)
        {
            double x = (column + 0.5) / one.Times - 0.5, y = (row + 0.5) / one.Times - 0.5;
            int west = (int)Math.Floor(x), up = (int)Math.Floor(y), top = Math.Max(up, 0) * Wide, under = Math.Min(up + 1, Tall - 1) * Wide;
            float across = (float)(x - west), below = (float)(y - up);
            int left = west & (Wide - 1), right = (west + 1) & (Wide - 1);
            float above = of[top + left] + (of[top + right] - of[top + left]) * across, beneath = of[under + left] + (of[under + right] - of[under + left]) * across;
            return above + (beneath - above) * below;
        }

        // How a small cell lies: as high as the land goes over from one of the planet's cells to the next.
        private static Rise RiseOf(Looks looks, Square one, int column, int row)
        {
            Rise rise = RiseOf(looks, (column / one.Times & (Wide - 1)) + row / one.Times * Wide);
            rise.Ground = Between(looks.Height, one, column, row);
            rise.Zero = Between(looks.Zero, one, column, row);
            return rise;
        }

        private static Rise RiseOf(Looks looks, SquareLooks seen, Square one, int i, int j)
        {
            Rise rise = RiseOf(looks, ((one.X + i) / one.Times & (Wide - 1)) + (one.Y + j) / one.Times * Wide);
            rise.Ground = Between(looks.Height, seen, i, j);
            rise.Zero = Between(looks.Zero, seen, i, j);
            return rise;
        }

        // What a small cell that has just come into a square begins with: what is read there on the level above (`Nine`, of which the weights are
        // `Sixteen` from `first` on), at its own height, and at every other height as near as its foot and line can give it (Fit).
        private static void LayLines(Looks looks, Square one, int column, int row, float[] snow, float[] foot, float[] line, int first, int at)
        {
            Rise rise = RiseOf(looks, one, column, row);
            for (int c = 0; c < 9; c++)
            {
                int from = Nine[c];
                MixSnow[c] = snow[from];
                MixFoot[c] = foot[from];
                MixLine[c] = line[from];
                MixCounts[c] = Sixteen[first + c];
            }

            _mixed = 9;
            one.Snow[at] = Whole(Mixed(rise.Ground, Edge * rise.Degree));
            Fit(rise, one.Snow[at], out one.Foot[at], out one.Line[at]);
        }

        // ---- one piece of ground as the mean of others -------------------------------------------------------------
        //
        // A small cell is begun from the nine cells above it, and a cell above goes by the sixteen under it. Each of those has its own
        // snow by height, and the one made of them is to have at every height the mean of what they have there. Three numbers cannot
        // always give that, but they give it at the cell's own height, and the foot and the line where the mean has come half way
        // up from nothing to it and from it to a whole cover. Their mean edges were not that: the mean of a line at the foot of a
        // mountain and of one out of all ground over the next one is a line half way up, which none of them has, and it was laying
        // snow on warm slopes as squares came and went.

        private static readonly float[] MixSnow = new float[16], MixFoot = new float[16], MixLine = new float[16], MixCounts = new float[16];     // (the pass only)
        private static int _mixed;

        // How much of the ground at a height is under snow, as the mixed ones have it between them. It grows with the height.
        private static float Mixed(float height, float edge)
        {
            float sum = 0f;
            for (int c = 0; c < _mixed; c++)
                sum += MixCounts[c] * SnowAt(MixSnow[c], MixFoot[c], MixLine[c], height, edge);
            return sum;
        }

        // The height between `low` and `high` at which the mixed snow comes to `share` (to a five-thousandth of the way).
        private static float Where(float share, float low, float high, float edge)
        {
            for (int n = 0; n < 13; n++)
            {
                float middle = 0.5f * (low + high);
                if (Mixed(middle, edge) < share)
                    low = middle;
                else
                    high = middle;
            }

            return 0.5f * (low + high);
        }

        // The foot and the line of the mixed snow, for a cell that has `snow` at its own height.
        private static void Fit(in Rise rise, float snow, out float foot, out float line)
        {
            float edge = Edge * rise.Degree, half = 0.5f * edge, least = rise.Least, most = rise.Most, low, up;
            if (snow >= 1f)
            {
                low = up = Mixed(least, edge) >= 0.5f ? least : Where(0.5f, least, Math.Max(rise.Ground - half, least), edge);
            }
            else if (snow <= 0f)
            {
                low = up = Mixed(most, edge) < 0.5f ? most : Where(0.5f, Math.Min(rise.Ground + half, most), most, edge);
            }
            else
            {
                float top = 0.5f * (1f + snow);
                low = Mixed(least, edge) >= 0.5f * snow ? least : Where(0.5f * snow, least, Math.Max(rise.Ground - half, least), edge);
                up = Mixed(most, edge) < top ? most : Where(top, Math.Min(rise.Ground + half, most), most, edge) - half * snow;
            }

            foot = low;
            line = up;
            Right(ref foot, ref line, snow, rise);
        }

        // The mean foot and line of every sixteen cells of a square, for the cell over them.
        private static void MeanLines(Looks looks, Square of, float[] into)
        {
            for (int j = 0, to = 0; j < Square.Parents; j++)
            for (int i = 0; i < Square.Parents; i++, to += 2)
            {
                int x = of.X + i * Square.Finer, y = of.Y + j * Square.Finer;
                Rise rise = RiseOf(looks, (x / of.Times & (Wide - 1)) + y / of.Times * Wide);
                double foot = 0.0, line = 0.0;
                for (int b = 0; b < Square.Finer; b++)
                {
                    int from = Square.At(x, y + b);
                    for (int a = 0; a < Square.Finer; a++, from++)
                    {
                        foot += MathHelper.Clamp(of.Foot[from], rise.Least, rise.Most);
                        line += MathHelper.Clamp(of.Line[from], rise.Least, rise.Most);
                    }
                }

                into[to] = (float)(foot / 16.0);
                into[to + 1] = (float)(line / 16.0);
            }
        }

        // The cell over sixteen, when they have changed: its foot and its line are what theirs give between them (Fit), with its own snow. (`at`: the cell; `i`, `j`: which sixteen.)
        private static void CarryLines(Square one, float[] foot, float[] line, float snow, in Rise rise, int at, int i, int j)
        {
            for (int b = 0, c = 0; b < Square.Finer; b++)
            {
                int from = Square.At(one.X + i * Square.Finer, one.Y + j * Square.Finer + b);
                for (int a = 0; a < Square.Finer; a++, from++, c++)
                {
                    MixSnow[c] = one.Snow[from];
                    MixFoot[c] = one.Foot[from];
                    MixLine[c] = one.Line[from];
                    MixCounts[c] = 1f / 16f;
                }
            }

            _mixed = 16;
            Fit(rise, snow, out foot[at], out line[at]);
        }

        // The height of the ground of the cell over sixteen, which the mean of their snow is taken at (Means).
        private static float GroundOver(Looks looks, Square above, int column, int row) => above == null ? looks.Height[CellOf(null, column, row)] : RiseOf(looks, above, column, row).Ground;

        private static readonly float[] LinesNow = new float[Square.Parents * Square.Parents * 2];       // (the pass only)
    }
}
