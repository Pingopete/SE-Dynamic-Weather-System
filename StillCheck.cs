using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// What stands still in the sky (tools\still-check.ps1): the weather of the made-up planet for some of its days, with its ground or its sun turned round, and the model's own maps of each look written out as they are.
    /// Whatever holds a cloud in its place shows by what the cloud goes with: the ground, the hour, or the map. Test code: nothing in the game asks for it.
    /// </summary>
    internal sealed partial class WeatherMap
    {
        /// <summary>
        /// `asked` (name=value with ; between): into (a folder), days, every (minutes between two looks), seed, runin (crossings), ground (columns of the map, of 512, that the ground is turned by),
        /// sun (seconds that the sun is ahead by), even (1: the same middling damp ground everywhere, flat).
        /// Written: ground.f32 and mean.f32 (fields of 512 x 256 numbers one after another, their names in names.txt), hours.f32 (low cloud by the hour of the place's own sun, eight maps),
        /// low.u8 (low cloud at every look, 0 to 255), suns.txt (the sun's longitude at each), byhour.csv (every field's mean by the half hour of the place's own sun, by belt of latitude, without the deserts) and beside.txt (how unlike neighbouring columns and rows of the map are, for seams).
        /// </summary>
        public static string Still(string asked)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var plan = new Planned(asked);
            string into = plan.Word("into");
            double days = plan.Number("days", 7f), every = plan.Number("every", 10f) * 60.0;
            int turned = ((int)plan.Number("ground", 0f) % FineW + FineW) % FineW;
            Resolved.Fresh();
            WeatherMap map = MadeUpNew();
            _now = map;
            AirModel air = map._air;
            air.Threads = (int)plan.Number("threads", 1f);
            if (turned != 0)
                foreach (float[] field in air.Land.Fields)
                    for (int y = 0; y < FineH; y++)
                    {
                        var row = new float[FineW];
                        Array.Copy(field, y * FineW, row, 0, FineW);
                        for (int x = 0; x < FineW; x++)
                            field[((x + turned) & (FineW - 1)) + y * FineW] = row[x];
                    }

            if (plan.Number("even", 0f) > 0f)
            {
                float[] usual = { 200f, 0.1f, 0.7f, 0.5f, 0.3f, 0f, 0.2f, 0f, 0.4f };
                for (int k = 0; k < usual.Length; k++)
                    for (int i = 0; i < FN; i++)
                        air.Land.Fields[k][i] = usual[k];
            }

            air.Measure();
            air.Begin((ulong)plan.Number("seed", 5f), plan.Number("sun", 0f));
            air.Pace(true, 0f);
            for (int n = (int)Math.Ceiling(plan.Number("runin", 12f) * air.Crossing / air.Dt); n > 0; n--)
                map.Followed(1, 1);
            air.Pace(false, 0f);
            for (int n = (int)Math.Ceiling(3600.0 / air.Dt); n > 0; n--)
                map.Followed(1, 1);

            var names = new StringBuilder();
            using (var to = new BinaryWriter(File.Create(Path.Combine(into, "ground.f32"))))
            {
                void Put(string name, float[] field) { names.Append("ground ").Append(name).Append('\n'); foreach (float v in field) to.Write(v); }
                for (int k = 0; k < AirGround.Names.Length; k++)
                    Put(AirGround.Names[k], air.Land.Fields[k]);
                Put("arid", air.Arid); Put("region", air.Region); Put("colder", air.Colder); Put("mass", air.Mass); Put("airwater", air.AirWater); Put("airheats", air.AirHeats);
            }

            var own = new KeyValuePair<string, float[]>[]
            {
                new KeyValuePair<string, float[]>("cover", air.Cover), new KeyValuePair<string, float[]>("layer", air.Layer), new KeyValuePair<string, float[]>("full", air.TopFull), new KeyValuePair<string, float[]>("rises", air.Rises),
                new KeyValuePair<string, float[]>("mixed", air.Mixed), new KeyValuePair<string, float[]>("sinks", air.Sinks), new KeyValuePair<string, float[]>("lift", air.Lift), new KeyValuePair<string, float[]>("steady", air.Steady),
                new KeyValuePair<string, float[]>("drizzle", air.Drizzle), new KeyValuePair<string, float[]>("damp", air.Damp), new KeyValuePair<string, float[]>("warm", air.Warm), new KeyValuePair<string, float[]>("heat", air.Heat),
                new KeyValuePair<string, float[]>("shade", air.Shade), new KeyValuePair<string, float[]>("soil", air.Soil), new KeyValuePair<string, float[]>("highdamp", air.HighDampF), new KeyValuePair<string, float[]>("base", air.BaseOver),
                new KeyValuePair<string, float[]>("conv", air.Conv), new KeyValuePair<string, float[]>("windE", air.CloudE), new KeyValuePair<string, float[]>("windN", air.CloudN), new KeyValuePair<string, float[]>("carryE", air.CarryE),
                new KeyValuePair<string, float[]>("carryN", air.CarryN), new KeyValuePair<string, float[]>("ts", air.Ts), new KeyValuePair<string, float[]>("breaks", air.Breaks), new KeyValuePair<string, float[]>("under", air.Under),
                new KeyValuePair<string, float[]>("showers", air.Showers), new KeyValuePair<string, float[]>("fog", air.Fog), new KeyValuePair<string, float[]>("thunder", air.Thunder), new KeyValuePair<string, float[]>("highcover", air.HighCover),
            };
            string[] toldNames = { "low", "layered", "deck", "dry", "steadyTold" };
            var means = new double[own.Length + toldNames.Length][];
            for (int k = 0; k < means.Length; k++)
                means[k] = new double[FN];
            var hours = new double[8][];
            var hourLooks = new int[8][];
            for (int h = 0; h < 8; h++) { hours[h] = new double[FN]; hourLooks[h] = new int[FN]; }
            float[] beltsTo = { 5f, 13f, 20f, 35f, 60f, 90f };
            var byHour = new double[beltsTo.Length, 48, means.Length + 1];
            int looks = 0, steps = (int)Math.Ceiling(days * Math.Max(map._sky.Day, 1.0) / air.Dt), between = Math.Max((int)Math.Round(every / air.Dt), 1);
            var line = new byte[FN];
            var suns = new StringBuilder();
            using (var film = File.Create(Path.Combine(into, "low.u8")))
                for (int n = 0; n <= steps; n++)
                {
                    if (n > 0)
                        map.Followed(1, 1);
                    if (n % between != 0)
                        continue;
                    looks++;
                    Vector3 sun = map._sky.At(air.Clock);
                    using (ConditionsView view = map.SatTold())
                    {
                        Condition[] told = view.New.Cells;
                        for (int i = 0; i < FN; i++)
                        {
                            for (int k = 0; k < own.Length; k++)
                                means[k][i] += own[k].Value[i];
                            means[own.Length][i] += told[i].Low; means[own.Length + 1][i] += told[i].Layered; means[own.Length + 2][i] += told[i].Deck; means[own.Length + 3][i] += told[i].Dry; means[own.Length + 4][i] += told[i].Steady;
                            line[i] = (byte)(MathHelper.Clamp(told[i].Low, 0f, 1f) * 255f + 0.5f);
                        }

                        for (int x = 0; x < FineW; x++)
                        {
                            Vector3 there = Conditions.Way(x, FineH / 2);
                            int slot = (int)Math.Floor(((12.0 - Math.Atan2(Vector3.Dot(sun, Conditions.East(there)), Vector3.Dot(sun, there)) * 12.0 / Math.PI + 48.0) % 24.0) * 2.0) % 48;
                            for (int y = 0; y < FineH; y++)
                            {
                                int i = x + y * FineW, belt = 0;
                                if (air.Arid[i] > 0.15f)
                                    continue;
                                while (Math.Abs(Globe.Lat[y]) * 57.2958f > beltsTo[belt]) belt++;
                                float w = FineCos[y];
                                for (int k = 0; k < own.Length; k++) byHour[belt, slot, k] += own[k].Value[i] * w;
                                byHour[belt, slot, own.Length] += told[i].Low * w; byHour[belt, slot, own.Length + 1] += told[i].Layered * w; byHour[belt, slot, own.Length + 2] += told[i].Deck * w; byHour[belt, slot, own.Length + 3] += told[i].Dry * w; byHour[belt, slot, own.Length + 4] += told[i].Steady * w;
                                byHour[belt, slot, means.Length] += w;
                            }

                            int h = SatHour(Conditions.Way(x, FineH / 2), sun) / 3;
                            for (int i = x; i < FN; i += FineW) { hours[h][i] += told[i].Low; hourLooks[h][i]++; }
                        }
                    }

                    film.Write(line, 0, FN);
                    suns.Append((Math.Atan2(sun.Z, sun.X) * 180.0 / Math.PI).ToString("0.00", c)).Append('\n');
                }

            using (var to = new BinaryWriter(File.Create(Path.Combine(into, "mean.f32"))))
                for (int k = 0; k < means.Length; k++)
                {
                    names.Append("mean ").Append(k < own.Length ? own[k].Key : toldNames[k - own.Length]).Append('\n');
                    foreach (double v in means[k]) to.Write((float)(v / looks));
                }

            var table = new StringBuilder("belt to,hour");
            for (int k = 0; k < means.Length; k++) table.Append(',').Append(k < own.Length ? own[k].Key : toldNames[k - own.Length]);
            table.Append('\n');
            for (int b = 0; b < beltsTo.Length; b++)
                for (int h = 0; h < 48; h++)
                {
                    table.Append(beltsTo[b].ToString(c)).Append(',').Append((h * 0.5 + 0.25).ToString(c));
                    for (int k = 0; k < means.Length; k++) table.Append(',').Append((byHour[b, h, k] / Math.Max(byHour[b, h, means.Length], 1e-9)).ToString("0.####", c));
                    table.Append('\n');
                }

            File.WriteAllText(Path.Combine(into, "suns.txt"), suns.ToString());
            File.WriteAllText(Path.Combine(into, "byhour.csv"), table.ToString());
            using (var to = new BinaryWriter(File.Create(Path.Combine(into, "hours.f32"))))
                for (int h = 0; h < 8; h++)
                    for (int i = 0; i < FN; i++) to.Write((float)(hours[h][i] / Math.Max(hourLooks[h][i], 1)));

            // How unlike the columns on either side of each line between two are, on the mean, between 60 degrees north and south: a seam stands out of the rest.
            var beside = new StringBuilder("between the columns x-1 and x: low cloud, warmth, damp, wind\n");
            string[] of = { "low", "warm", "damp", "windE" };
            for (int x = 0; x < FineW; x++)
            {
                beside.Append(x);
                foreach (string what in of)
                {
                    int k = Array.FindIndex(own, one => one.Key == what);
                    double[] field = means[k < 0 ? own.Length : k];
                    double sum = 0.0;
                    for (int y = FineH / 6; y < FineH - FineH / 6; y++)
                        sum += Math.Abs(field[x + y * FineW] - field[((x - 1) & (FineW - 1)) + y * FineW]);
                    beside.Append(' ').Append((sum / (FineH - 2 * (FineH / 6)) / looks).ToString("0.00000", c));
                }

                beside.Append('\n');
            }

            File.WriteAllText(Path.Combine(into, "beside.txt"), beside.ToString());
            File.WriteAllText(Path.Combine(into, "names.txt"), names.ToString());
            Conditions.Clear();
            return looks + " looks over " + days.ToString(c) + " days, a step is " + air.Dt.ToString(c) + " s";
        }
    }
}
