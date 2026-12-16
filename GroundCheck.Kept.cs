using System;
using System.Linq;
using VRageMath;

namespace WeatherSurfaces
{
    // The ground record kept with the world and gone on from (GroundRecord.Keep.cs), and its snow by height (GroundRecord.Heights.cs).
    internal static partial class GroundCheck
    {
        private const int KeptBefore = 60, KeptAfter = 60;      // steps of the weather (two minutes of the planet's each) before the save and after it

        private static void Kept()
        {
            Say("Kept with the world, and gone on from (the new weather, the finer squares where the snow ends):");

            // Never left: two hours of the planet's, saved at half time, and on to the end.
            GroundRecord.Reset();
            WeatherMap.SelfCheck(400, out _);
            WeatherMap.ConditionsNow();
            PlanetFrame frame = Planets.Now;
            Vector3 place = SnowEdge();
            var never = new GroundRecord.Store { Key = frame.Sky.Key, Radius = frame.Sky.Radius };
            RunOn(never, place, 0, KeptBefore);
            double player = never.Player, planet = never.Planet;
            byte[] saved = GroundRecord.Pack(never, player, planet);
            RunOn(never, place, KeptBefore, KeptBefore + KeptAfter);
            byte[] straight = GroundRecord.Pack(never, never.Player, never.Planet);

            // Saved into a file of the world as the game's save does it (packed small), read back, taken up and saved again.
            var file = new WorldFile { World = "ground check", Seed = 1UL };
            file.Sections.Add(WorldFile.Section.Of("ground/" + never.Key, 1, saved).Packed());
            byte[] fileBytes = file.ToBytes();
            WorldFile read = WorldFile.Read(fileBytes, out string fileWhy);
            WorldFile.Section section = read?.Sections.FirstOrDefault(s => s.Name == "ground/" + never.Key);
            string sectionWhy = null;
            byte[] loaded = section?.Unpacked(out sectionWhy);
            GroundRecord.Store taken = loaded != null ? GroundRecord.Unpack(loaded, player, planet, out string why) : null;
            byte[] again = taken != null ? GroundRecord.Pack(taken, player, planet) : null;
            bool all = taken != null && taken.Lined && taken.Squares.Length == GroundRecord.NearMost && taken.Squares.All(q => q.There) && taken.Seen != null;
            Judge(loaded != null && loaded.SequenceEqual(saved) && again != null && again.SequenceEqual(saved) && all,
                "saved with the world after " + KeptBefore * 2 + " minutes of the planet's, read back from the file and taken up, then saved again, it is the same to the byte ("
                + N(saved.Length / 1024.0, "#,0") + " KB, " + N(section?.Bytes.Length / 1024.0 ?? 0.0, "#,0") + " KB in the file; with the heights of the snow " + (taken?.Lined == true ? "in it" : "MISSING")
                + ", " + (taken?.Squares.Length ?? 0) + " finer squares, and what was coming down " + (taken?.Seen != null ? "in it" : "MISSING") + ")" + (fileWhy ?? sectionWhy ?? string.Empty));

            // Taken up by a copy of the plugin that knows nothing else (all the record's own state let go of), into weather that is run to the
            // same point from its own beginning, and gone on from for as long: the same as the one never left, bit for bit.
            GroundRecord.Reset();
            WeatherMap.SelfCheck(400, out _);
            WeatherMap.ConditionsNow();
            RunOn(null, place, 0, KeptBefore);
            GroundRecord.Store resumed = GroundRecord.Unpack(loaded ?? saved, player, planet, out _);
            RunOn(resumed, place, KeptBefore, KeptBefore + KeptAfter);
            byte[] after = GroundRecord.Pack(resumed, resumed.Player, resumed.Planet);
            Judge(after.SequenceEqual(straight), "and gone on from for " + KeptAfter * 2 + " minutes more, it is the same, bit for bit, as the ground that was never left: " + Differ(never, resumed));

            // The same with the clocks begun anew, as they are in a game that has just been loaded: only the rounding of the time gone in each pass differs.
            GroundRecord.Reset();
            WeatherMap.SelfCheck(400, out _);
            WeatherMap.ConditionsNow();
            RunOn(null, place, 0, KeptBefore);
            GroundRecord.Store fresh = GroundRecord.Unpack(loaded ?? saved, 0.0, 0.0, out _);
            RunOn(fresh, place, KeptBefore, KeptBefore + KeptAfter);
            float most = Most(never, fresh);
            Judge(most < 0.01f, "and with the clocks begun anew, as in a game just loaded: " + N(most, "0.0000000") + " out at most anywhere");

            Peaks(never);
            Column();
        }

        // (PROBE, to be taken out.)
        private static void Probe()
        {
            WeatherMap.SelfCheck(400, out _);
            WeatherMap.ConditionsNow();
            Planet(60000f);
            Vector3 stands = Vector3.Normalize(new Vector3(-0.5f, 0.3f, 0.65f));
            GroundRecord.Store coarse = Shower(stands, false, n => stands, 1f, out _);
            GroundRecord.Store fine = Shower(stands, true, n => stands, 1f, out _);
            GroundSurvey survey = GroundSurvey.Of(fine.Key);
            Say("probe: survey " + (survey != null) + " lined " + fine.Lined + " coarse " + N(Soaked(coarse), "0.00") + " fine " + N(Soaked(fine), "0.00"));
            int shown = 0;
            for (int at = 0; at < GroundRecord.Cells && shown < 12; at++)
                if (fine.Wet[at] - coarse.Wet[at] > 0.05f)
                {
                    shown++;
                    Say("  cell " + at % GroundRecord.Wide + "," + at / GroundRecord.Wide + " wet " + N(fine.Wet[at], "0.00") + "/" + N(coarse.Wet[at], "0.00") + " snow " + N(fine.Snow[at], "0.00") + "/" + N(coarse.Snow[at], "0.00")
                        + " foot " + N(fine.Foot[at], "0") + "/" + N(coarse.Foot[at], "0") + " line " + N(fine.Line[at], "0") + "/" + N(coarse.Line[at], "0") + " height " + N(survey?.Height[at] ?? -1, "0") + " relief " + N(survey?.Relief[at] ?? -1, "0"));
                }
            foreach (GroundRecord.Square one in fine.Squares)
                Say("  square " + one.Level + " snowy " + one.Snow.Count(v => v > 0f) + " wet " + one.Wet.Count(v => v > 0.01f) + " line in range " + one.Line.Count(v => Math.Abs(v) < GroundRecord.Nowhere));
            byte[] kept = GroundRecord.Pack(fine);
            GroundRecord.Store before = GroundRecord.Unpack(kept, out _);
            GroundRecord.Reset();
            GroundRecord.Store taken = GroundRecord.Unpack(kept, out _);
            GroundRecord.Ask later = AskOn(taken, stands, taken.Radius + 2.0);
            later.NewCloud = false;
            later.Near = GroundRecord.NearMost;
            later.Player += 7200.0;
            later.Planet += 7200.0;
            GroundRecord.PassNow(later);
            Say("probe 2: soaked before " + N(Soaked(before), "0.00") + " after " + N(Soaked(taken), "0.00"));
            shown = 0;
            for (int at = 0; at < GroundRecord.Cells && shown < 12; at++)
                if (taken.Wet[at] > 0.05f)
                {
                    shown++;
                    Say("  cell " + at % GroundRecord.Wide + "," + at / GroundRecord.Wide + " wet " + N(before.Wet[at], "0.00") + " -> " + N(taken.Wet[at], "0.00") + " snow " + N(before.Snow[at], "0.00") + " -> " + N(taken.Snow[at], "0.00")
                        + " foot " + N(before.Foot[at], "0") + " -> " + N(taken.Foot[at], "0") + " line " + N(before.Line[at], "0") + " -> " + N(taken.Line[at], "0") + " height " + N(survey?.Height[at] ?? -1, "0"));
                }
            foreach (GroundRecord.Square one in taken.Squares)
                Say("  square " + one.Level + " there " + one.There + " snowy " + one.Snow.Count(v => v > 0f) + " wet " + one.Wet.Count(v => v > 0.01f) + " wettest " + N(one.Wet.Max(), "0.00"));
            GroundRecord.Square b1 = before.Squares[0], t1 = taken.Squares[0];
            shown = 0;
            for (int at = 0; at < GroundRecord.Square.Held && shown < 16; at++)
                if (t1.Wet[at] > b1.Wet[at] + 0.2f)
                {
                    shown++;
                    int column = b1.X + ((at % GroundRecord.Square.Side - b1.X) & (GroundRecord.Square.Side - 1)), row = b1.Y + ((at / GroundRecord.Square.Side - b1.Y) & (GroundRecord.Square.Side - 1));
                    int cell = (column / 4 & (GroundRecord.Wide - 1)) + row / 4 * GroundRecord.Wide;
                    Say("  small " + column + "," + row + " wet " + N(b1.Wet[at], "0.00") + " -> " + N(t1.Wet[at], "0.00") + " snow " + N(b1.Snow[at], "0.00") + " -> " + N(t1.Snow[at], "0.00")
                        + " foot " + N(b1.Foot[at], "0") + " -> " + N(t1.Foot[at], "0") + " line " + N(b1.Line[at], "0") + " -> " + N(t1.Line[at], "0") + " cell height " + N(survey.Height[cell], "0") + " relief " + N(survey.Relief[cell], "0"));
                }
        }

        // Steps of the weather from `from` to `to`, a pass on the ground after each (none if there is no store), standing on the ground at `place`.
        private static void RunOn(GroundRecord.Store store, Vector3 place, int from, int to)
        {
            for (int n = from; n < to; n++)
            {
                double more = n > 0 ? WeatherMap.Later(1) : 0.0;
                if (store == null)
                    continue;
                GroundRecord.Ask ask = AskOn(store, place, store.Radius + 2.0);
                ask.Near = GroundRecord.NearMost;
                ask.Player += more / 12.0;
                ask.Planet += more;
                ask.Coming = true;
                GroundRecord.PassNow(ask);
            }
        }

        // Where the most snow and rain fall together, at the edge of the snow, away from the poles.
        private static Vector3 SnowEdge()
        {
            int middle = 0;
            using (ConditionsView now = Conditions.Take())
            {
                float most = -1f;
                for (int at = GroundRecord.Wide * 24; at < GroundRecord.Cells - GroundRecord.Wide * 24; at++)
                {
                    Condition here = now.New.Cells[at];
                    float much = here.Steady * (0.05f + here.Snow * (1f - here.Snow));
                    if (much <= most)
                        continue;
                    most = much;
                    middle = at;
                }
            }

            return Conditions.Way(middle % GroundRecord.Wide, middle / GroundRecord.Wide);
        }

        private static float Most(GroundRecord.Store a, GroundRecord.Store b)
        {
            float most = 0f;
            Action<float[], float[]> one = (x, y) =>
            {
                for (int at = 0; at < x.Length; at++)
                    most = Math.Max(most, Math.Abs(x[at] - y[at]));
            };
            one(a.Wet, b.Wet);
            one(a.Snow, b.Snow);
            one(a.Dust, b.Dust);
            for (int n = 0; n < Math.Min(a.Squares.Length, b.Squares.Length); n++)
            {
                one(a.Squares[n].Wet, b.Squares[n].Wet);
                one(a.Squares[n].Snow, b.Squares[n].Snow);
                one(a.Squares[n].Dust, b.Squares[n].Dust);
            }

            return most;
        }

        private static string Differ(GroundRecord.Store a, GroundRecord.Store b)
        {
            int cells = 0;
            for (int at = 0; at < GroundRecord.Cells; at++)
                cells += a.Wet[at] != b.Wet[at] || a.Snow[at] != b.Snow[at] || a.Dust[at] != b.Dust[at] || a.Foot[at] != b.Foot[at] || a.Line[at] != b.Line[at] ? 1 : 0;
            return cells + " of the planet's cells differ, " + N(Most(a, b), "0.0000000") + " at most";
        }

        // ---- snow by height ----------------------------------------------------------------------------------------

        // Under the model's own weather: in how many cells is the top of the ground white and its bottom bare? And never the other way about.
        private static void Peaks(GroundRecord.Store store)
        {
            GroundSurvey survey = GroundSurvey.Of(store.Key);
            GroundRecord.Picture shown = GroundRecord.Take();
            int high = 0, white = 0, wrong = 0;
            try
            {
                for (int y = 0; y < GroundRecord.Tall; y++)
                    for (int x = 0; x < GroundRecord.Wide; x++)
                    {
                        int at = x + y * GroundRecord.Wide;
                        float h = survey.Height[at], r = 0.5f * survey.Relief[at];
                        if (r < 100f)
                            continue;
                        high++;
                        Vector3 way = Conditions.Way(x, y);
                        float top = GroundRecord.At(shown, way, h + r).Snow, bottom = GroundRecord.At(shown, way, h - r).Snow;
                        white += top > 0.7f && bottom < 0.3f ? 1 : 0;
                        wrong += bottom > top + 0.02f ? 1 : 0;
                    }
            }
            finally
            {
                GroundRecord.Give(shown);
            }

            Judge(white > 0 && wrong == 0, "within one cell of the model the heights are white and the valleys bare: on " + N(white, "#,0") + " of the " + N(high, "#,0")
                + " cells whose ground goes from its lowest to its highest by 200 m or more, after four hours of the planet's (more snow low down than high up on " + wrong + ")");
        }

        // One piece of ground at a hundred and one heights, each with its own amount of snow by the rule for one place, through three months of
        // made-up weather, against what the record makes of it with the three numbers of one cell; and against one amount for all heights.
        private static void Column()
        {
            const float Degree = 88f, Ground = 1000f, Low = 0f, High = 2000f;
            const int Heights = 101;
            var dice = new Random(5);
            float[] exact = new float[Heights], wets = new float[Heights], dusts = new float[Heights];
            float snow = 0f, wet = 0f, dust = 0f, foot = GroundRecord.Nowhere, line = GroundRecord.Nowhere, zero = 800f, aim = 800f, falls = 0f;
            var rise = new GroundRecord.Rise { Ground = Ground, Degree = Degree, Least = Low - 2f * Degree, Most = High + 2f * Degree };
            GroundRecord.Paces by = Paces(5f, 12f);
            double lined = 0.0, one = 0.0;
            float worst = 0f;
            int samples = 0, far = 0;
            for (int step = 0, spell = 0; step < 90 * 24 * 60; step++)
            {
                if (spell-- <= 0)
                {
                    spell = 60 + dice.Next(24 * 60);
                    falls = dice.NextDouble() < 0.45 ? (float)(0.05 + 0.95 * dice.NextDouble()) : 0f;
                    aim = (float)(-300.0 + 2600.0 * dice.NextDouble());
                }

                zero += (aim - zero) * 0.01f;
                rise.Zero = zero;
                for (int k = 0; k < Heights; k++)
                {
                    float warmth = (zero - (Low + (High - Low) * k / (Heights - 1))) / Degree, share = Land.Cold(warmth);
                    var at = new GroundRecord.Weather { Rain = falls * (1f - share), Snow = falls * share, Warmth = warmth, Dries = 900f, Blows = 7200f };
                    GroundRecord.Step(ref wets[k], ref exact[k], ref dusts[k], at, by);
                }

                float cellWarmth = (zero - Ground) / Degree, cellShare = Land.Cold(cellWarmth), was = snow;
                var here = new GroundRecord.Weather { Rain = falls * (1f - cellShare), Snow = falls * cellShare, Warmth = cellWarmth, Dries = 900f, Blows = 7200f };
                GroundRecord.Step(ref wet, ref snow, ref dust, here, by);
                GroundRecord.Slope(ref foot, ref line, was, snow, here, rise, by);
                if (step < 24 * 60 || step % 30 != 0)
                    continue;
                for (int k = 0; k < Heights; k++)
                {
                    float read = GroundRecord.SnowAt(snow, foot, line, Low + (High - Low) * k / (Heights - 1), Degree), off = Math.Abs(read - exact[k]);
                    lined += off;
                    one += Math.Abs(snow - exact[k]);
                    worst = Math.Max(worst, off);
                    far += off > 0.25f ? 1 : 0;
                    samples++;
                }
            }

            lined /= samples;
            one /= samples;
            Judge(lined < 0.5 * one && lined < 0.1, "a piece of ground 2,000 m high, worked out at 101 heights one by one through three months of made-up weather, and as one cell of the record with its foot and its line: "
                + N(lined, "0.000") + " out on the average (" + N(100.0 * far / samples, "0.0") + "% of the time more than a quarter, the worst " + N(worst, "0.00") + "); with one amount for all of it, " + N(one, "0.000"));
        }
    }
}
