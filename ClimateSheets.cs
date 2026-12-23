using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Threading.Tasks;
using VRageMath;
using Color = System.Drawing.Color;
using Pen = System.Drawing.Pen;

namespace WeatherSurfaces
{
    // The pictures of the count, and the trying out of the words and the kinds on the made-up scenes.
    internal static partial class ClimateCheck
    {
        private static readonly Color Ink = Color.FromArgb(0x19, 0x19, 0x19), Faint = Color.FromArgb(0x66, 0x66, 0x66), Hair = Color.FromArgb(0xdd, 0xdd, 0xdd);

        // Amounts are told in one hue, the more the darker, from nearly white. (Twelve shares in twelve colours on one map could not be told apart: so there is a map to each thing.)
        private static readonly Color[] Ramp = Colours("f4f9ff cce3fd b6d5f8 9dc8f7 84b9f3 6aabf1 519ced 338ced 257de0 2370cd 1b64be 1757ac 0f4a96 0e3d7e");
        // Degrees have a middle: blue is under freezing, red over it, grey is freezing itself.
        private static readonly Color[] Degrees = Colours("0f4a96 257de0 84b9f3 efefef f5a3a3 ec4647 a32020");
        // The climates are names and not amounts, so each has a hue of its own, and its letter on the map as well.
        private static readonly Color[] Hues = Colours("257de0 f47230 00b894 f2a600 ee7fac 008a17 6a4ce2");
        private static readonly Color Within = Color.FromArgb(0x23, 0x70, 0xcd), Outside = Color.FromArgb(0xec, 0x46, 0x47), Band = Color.FromArgb(0xcc, 0xe3, 0xfd);

        private static Color[] Colours(string hex)
        {
            return hex.Split(' ').Select(one => Color.FromArgb(Convert.ToInt32(one.Substring(0, 2), 16), Convert.ToInt32(one.Substring(2, 2), 16), Convert.ToInt32(one.Substring(4, 2), 16))).ToArray();
        }

        private static Color On(Color[] ramp, double share)
        {
            double at = Math.Min(Math.Max(share, 0.0), 1.0) * (ramp.Length - 1);
            int n = Math.Min((int)at, ramp.Length - 2);
            double part = at - n;
            return Color.FromArgb((int)(ramp[n].R + (ramp[n + 1].R - ramp[n].R) * part), (int)(ramp[n].G + (ramp[n + 1].G - ramp[n].G) * part), (int)(ramp[n].B + (ramp[n + 1].B - ramp[n].B) * part));
        }

        private static void Draw(string named, Tally[] tallies, Place[] places, CountedPlanet planet, ICountedWeather model, double days)
        {
            string title = model.Name + " on " + planet.Called + "; radius " + N(planet.Facts.Radius / 1000.0, "#,0.#") + " km, " + (planet.Sun.Moves ? "day " + N(planet.Sun.DaySeconds / 3600.0, "0.##") + " h" : "the sun stands still") + "; " + N(days) + " days";
            Mix(named + "-mix.png", title, tallies);
            Maps(named + "-maps.png", title, places);
        }

        // ---- counted against wanted ---------------------------------------------------------------------------------------

        private static void Mix(string path, string title, Tally[] tallies)
        {
            const int PanelWide = 520, Names = 170, Scale = 250, RowTall = 21, Head = 46, Margin = 24, Across = 3;
            int[] kinds = Enumerable.Range(0, tallies.Length).Where(n => tallies[n].Places > 0).ToArray();
            int rows = WeatherKinds.Count + 3 + 1 + DayNames.Length, tall = Head + rows * RowTall + 42, down = (kinds.Length + Across - 1) / Across, across = Math.Min(Across, kinds.Length);
            using (var sheet = new Bitmap(Margin + across * (PanelWide + Margin), 74 + down * tall, PixelFormat.Format24bppRgb))
            using (System.Drawing.Graphics draw = System.Drawing.Graphics.FromImage(sheet))
            using (var large = new Font("Segoe UI", 18f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var head = new Font("Segoe UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var small = new Font("Segoe UI", 13f, GraphicsUnit.Pixel))
            using (var tiny = new Font("Segoe UI", 11f, GraphicsUnit.Pixel))
            using (var ink = new SolidBrush(Ink))
            using (var faint = new SolidBrush(Faint))
            using (var band = new SolidBrush(Band))
            using (var within = new SolidBrush(Within))
            using (var outside = new SolidBrush(Outside))
            using (var hair = new Pen(Hair))
            using (var ring = new Pen(Color.White, 2f))
            {
                draw.Clear(Color.White);
                draw.SmoothingMode = SmoothingMode.AntiAlias;
                draw.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                draw.DrawString("Kinds of weather: " + title, large, ink, Margin - 4, 10f);
                // (What the marks are.)
                float key = Margin;
                draw.FillRectangle(band, key, 46f, 34f, 10f);
                draw.DrawString("what is wanted", small, faint, key + 38f, 42f);
                draw.FillEllipse(within, key + 150f, 46f, 10f, 10f);
                draw.DrawString("counted, inside it", small, faint, key + 164f, 42f);
                Diamond(draw, outside, null, key + 303f, 51f);
                draw.DrawString("counted, outside it (the figure says which way). In per cent; the scale is drawn out at its low end.", small, faint, key + 314f, 42f);

                for (int p = 0; p < kinds.Length; p++)
                {
                    ClimateKind kind = ClimateKind.All[kinds[p]];
                    Tally of = tallies[kinds[p]];
                    float left = Margin + p % Across * (PanelWide + Margin), top = 74f + p / Across * tall, from = left + Names, foot = top + Head + rows * RowTall;
                    draw.DrawString(char.ToUpperInvariant(kind.Name[0]) + kind.Name.Substring(1), head, ink, left - 3f, top);
                    draw.DrawString(N(100.0 * of.Share) + "% of the planet; " + kind.Where, tiny, faint, left - 2f, top + 20f);
                    foreach (double tick in new[] { 0.0, 1.0, 5.0, 10.0, 25.0, 50.0, 100.0 })
                    {
                        float x = from + Scale * (float)Math.Sqrt(tick / 100.0);
                        draw.DrawLine(hair, x, top + Head - 4f, x, foot);
                        string says = N(tick, "0");
                        draw.DrawString(says, tiny, faint, x - draw.MeasureString(says, tiny).Width * 0.5f, foot + 1f);
                    }

                    int row = 0;
                    Action<string, double, Wanted> line = (name, value, wanted) =>
                    {
                        float y = top + Head + row++ * RowTall;
                        draw.DrawString(name, small, ink, left - 2f, y);
                        float a = from + Scale * (float)Math.Sqrt(wanted.Least / 100.0), b = from + Scale * (float)Math.Sqrt(wanted.Most / 100.0), at = from + Scale * (float)Math.Sqrt(Math.Min(value, 100.0) / 100.0);
                        draw.FillRectangle(band, a, y + 5f, Math.Max(b - a, 2f), 10f);
                        bool holds = wanted.Holds(Math.Round(value, 2));
                        if (holds)
                        {
                            draw.DrawEllipse(ring, at - 5f, y + 5f, 10f, 10f);
                            draw.FillEllipse(within, at - 5f, y + 5f, 10f, 10f);
                        }
                        else
                        {
                            Diamond(draw, outside, ring, at, y + 10f);
                        }

                        draw.DrawString(N(value, value < 9.95 ? "0.00" : "0.0") + (holds ? string.Empty : value > wanted.Most ? "  more" : "  less"), small, holds ? faint : ink, from + Scale + 12f, y);
                    };
                    Action<string> part = name => draw.DrawString(name, tiny, faint, left - 2f, top + Head + row++ * RowTall + 5f);

                    for (int k = 0; k < WeatherKinds.Count; k++)
                        line(WeatherKinds.Names[k], of.Percent(of.Hours, (WeatherKind)k), kind.Hours[k]);
                    line("fair hours", Fair(of, of.Hours), kind.Fair);
                    line("rain, snow or thunder", Falls(of, of.Hours), kind.Falls);
                    line("cloud hides of the sky", 100.0 * of.Hidden / Math.Max(of.Looks, 1e-9), kind.Hidden);
                    part("of all hours above, of all days below");
                    for (int k = 0; k < DayNames.Length; k++)
                        line(DayNames[k], OfDays(of, k), kind.Days[k]);
                }

                sheet.Save(path, ImageFormat.Png);
            }
        }

        private static void Diamond(System.Drawing.Graphics draw, Brush fill, Pen ring, float x, float y)
        {
            var corners = new[] { new PointF(x, y - 7f), new PointF(x + 7f, y), new PointF(x, y + 7f), new PointF(x - 7f, y) };
            if (ring != null)
                draw.DrawPolygon(ring, corners);
            draw.FillPolygon(fill, corners);
        }

        // ---- the flat maps --------------------------------------------------------------------------------------------------

        private const int MapWide = 512, MapTall = 256;

        // North is up, and the model's east is to the right, as on the flat maps of the conditions. (Seen from space a planet of the game's has its east on the left: see WeatherCompass.)
        private static void Maps(string path, string title, Place[] places)
        {
            const int Margin = 24, Above = 46, Across = 2;
            var rows = new Place[RowsOfPlaces][];
            foreach (IGrouping<int, Place> row in places.GroupBy(place => place.Row))
                rows[row.Key] = row.OrderBy(place => place.At).ToArray();

            Func<Place, WeatherKind, double> share = (place, kind) => 100.0 * place.Hours[(int)kind] / Math.Max(place.Counted, 1);
            var maps = new List<Tuple<string, Func<Place, double>, double, double, string>>
            {
                Tuple.Create("The kinds of climate", (Func<Place, double>)null, 0.0, 0.0, string.Empty),
                Map("How much of the sky cloud hides", place => 100.0 * place.Cover / Math.Max(place.Looks, 1), 0, 100, "%"),
                Map("Fair hours", place => share(place, WeatherKind.Clear) + share(place, WeatherKind.Scattered), 0, 100, "%"),
                Map("Hours of rain, snow or thunder", place => Enumerable.Range((int)WeatherKind.Drizzle, 6).Sum(k => share(place, (WeatherKind)k)), 0, 50, "%"),
                Map("Hours with thunder", place => share(place, WeatherKind.Thunder) + share(place, WeatherKind.ManyThunder), 0, 15, "%"),
                Map("Hours of snow", place => share(place, WeatherKind.Snow), 0, 50, "%"),
                Map("Hours of fog, or in the cloud", place => share(place, WeatherKind.Fog), 0, 30, "%"),
                Map("Hours of dust", place => share(place, WeatherKind.Dust), 0, 20, "%"),
                Map("The wind at the cloud, on the average", place => place.Wind / Math.Max(place.Looks, 1), 0, 25, " m/s"),
                Map("The warmth at the ground, on the average", place => place.Air / Math.Max(place.Looks, 1), -45, 45, " C"),
            };

            int down = (maps.Count + Across - 1) / Across;
            using (var sheet = new Bitmap(Margin + Across * (MapWide + Margin), 50 + down * (Above + MapTall + 12), PixelFormat.Format24bppRgb))
            using (System.Drawing.Graphics draw = System.Drawing.Graphics.FromImage(sheet))
            using (var large = new Font("Segoe UI", 17f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var head = new Font("Segoe UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var small = new Font("Segoe UI", 12f, GraphicsUnit.Pixel))
            using (var ink = new SolidBrush(Ink))
            using (var faint = new SolidBrush(Faint))
            using (var edge = new Pen(Hair))
            {
                draw.Clear(Color.White);
                draw.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                // (The title is cut off where the sheet ends and not run over: its whole is in the figures beside it.)
                draw.DrawString(title, large, ink, new System.Drawing.RectangleF(Margin - 4, 12f, sheet.Width - 2 * Margin, 24f), new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter });
                for (int m = 0; m < maps.Count; m++)
                {
                    int left = Margin + m % Across * (MapWide + Margin), top = 50 + m / Across * (Above + MapTall + 12);
                    Func<Place, double> value = maps[m].Item2;
                    draw.DrawString(maps[m].Item1, head, ink, left - 3f, top);
                    Color[] ramp = maps[m].Item3 < 0.0 ? Degrees : Ramp;
                    double least = maps[m].Item3, most = maps[m].Item4;
                    using (Bitmap map = value == null ? Flat((x, y) => Hues[PlaceAt(rows, x, y).Climate]) : Flat((x, y) => On(ramp, (Eased(rows, value, x, y) - least) / (most - least))))
                        draw.DrawImageUnscaled(map, left, top + Above);
                    draw.DrawRectangle(edge, left, top + Above, MapWide - 1, MapTall - 1);

                    float key = left;
                    if (value == null)
                    {
                        // Its letter over every patch of a climate, and the letters told once over the map.
                        using (var letter = new Font("Segoe UI", 11f, FontStyle.Bold, GraphicsUnit.Pixel))
                        {
                            foreach (int kind in places.Select(place => place.Climate).Distinct().OrderBy(n => n))
                            {
                                using (var fill = new SolidBrush(Hues[kind]))
                                    draw.FillRectangle(fill, key, top + 21f, 14f, 15f);
                                draw.DrawString(ClimateKind.All[kind].Letter.ToString(), letter, ink, key + 1f, top + 21f);
                                draw.DrawString(ClimateKind.All[kind].Name, small, faint, key + 14f, top + 20f);
                                key += 16f + draw.MeasureString(ClimateKind.All[kind].Name, small).Width;
                            }

                            for (int y = 12; y < MapTall; y += 24)
                                for (int x = 16; x < MapWide; x += 32)
                                    draw.DrawString(ClimateKind.All[PlaceAt(rows, x, y).Climate].Letter.ToString(), letter, ink, left + x - 5f, top + Above + y - 7f);
                        }

                        continue;
                    }

                    string from = N(maps[m].Item3, "0"), to = N(maps[m].Item4, "0") + maps[m].Item5 + (maps[m].Item4 < 100.0 ? " or over" : string.Empty);
                    draw.DrawString(from, small, faint, key - 2f, top + 20f);
                    key += draw.MeasureString(from, small).Width;
                    for (int x = 0; x < 140; x++)
                    {
                        using (var one = new Pen(On(ramp, x / 139.0)))
                            draw.DrawLine(one, key + x, top + 24f, key + x, top + 34f);
                    }

                    draw.DrawString(to, small, faint, key + 143f, top + 20f);
                    double mean = places.Sum(place => value(place) * place.Share);
                    draw.DrawString("the whole planet: " + N(mean, "0.0") + maps[m].Item5, small, faint, key + 270f, top + 20f);
                }

                sheet.Save(path, ImageFormat.Png);
            }
        }

        private static Tuple<string, Func<Place, double>, double, double, string> Map(string name, Func<Place, double> value, double least, double most, string unit)
        {
            return Tuple.Create(name, value, least, most, unit);
        }

        private static Place PlaceAt(Place[][] rows, int x, int y)
        {
            Place[] row = rows[y * RowsOfPlaces / MapTall];
            return row[x * row.Length / MapWide];
        }

        // A value at a spot of the map, eased between the places round it. (As blocks the few places of a row near the pole are so wide that their edges look like something that is there.)
        private static double Eased(Place[][] rows, Func<Place, double> value, int x, int y)
        {
            double down = Math.Min(Math.Max((y + 0.5) * RowsOfPlaces / MapTall - 0.5, 0.0), RowsOfPlaces - 1.0), sum = 0.0;
            int above = Math.Min((int)down, RowsOfPlaces - 2);
            for (int n = 0; n < 2; n++)
            {
                Place[] row = rows[above + n];
                double along = (x + 0.5) * row.Length / MapWide - 0.5 + row.Length, part = along - Math.Floor(along);
                int at = (int)along;
                sum += (value(row[at % row.Length]) * (1.0 - part) + value(row[(at + 1) % row.Length]) * part) * (n == 0 ? 1.0 - (down - above) : down - above);
            }

            return sum;
        }

        private static unsafe Bitmap Flat(Func<int, int, Color> colour)
        {
            var map = new Bitmap(MapWide, MapTall, PixelFormat.Format24bppRgb);
            BitmapData data = map.LockBits(new System.Drawing.Rectangle(0, 0, MapWide, MapTall), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            for (int y = 0; y < MapTall; y++)
            {
                byte* at = (byte*)data.Scan0 + y * data.Stride;
                for (int x = 0; x < MapWide; x++, at += 3)
                {
                    Color is_ = colour(x, y);
                    at[0] = is_.B;
                    at[1] = is_.G;
                    at[2] = is_.R;
                }
            }

            map.UnlockBits(data);
            return map;
        }

        // ---- trying the words and the kinds ---------------------------------------------------------------------------------

        // What must be said, and what must not be, of the middle of each made-up scene (ConditionScenes.Names), and what most hours there must be counted as.
        private static readonly string[] Must =
        {
            "", "Clear", "Scattered|heaps", "tall heaps|towers", "Overcast", "closed cells", "Open rings", "rows along the wind", "heavy rain", "front", "thunder", "thunder", "high", "Fog", "",
            "", "", "heavy snow", "Overcast"
        };

        private static readonly WeatherKind?[] MustCount =
        {
            null, WeatherKind.Clear, WeatherKind.Scattered, null, WeatherKind.Drizzle, WeatherKind.Overcast, null, null, WeatherKind.Steady, null, null, WeatherKind.ManyThunder, null, WeatherKind.Fog, null,
            null, null, WeatherKind.Snow, WeatherKind.Overcast
        };

        private static void Words()
        {
            Sky.TestScene = 1f;     // (these are made-up scenes, and every cell of them that can be a storm is one: CellRule.StormsOf)
            Compass();
            Sorting();

            PlanetFrame frame = Planets.MadeUp();
            float low = frame.LowGround, depth = Resolved.Fresh().WeatherDepthHere;
            var middle = Vector3.Normalize(new Vector3(0.6f, 0.45f, 0.5f));
            Vector3 right = Vector3.Cross(Conditions.North(middle), middle);
            Say("The made-up scenes in words (weather " + N(depth, "#,0") + " m deep, on ground at the low level), and what hours there are counted as:");
            double saying = 0.0;
            for (int scene = 1; scene < ConditionScenes.Names.Length; scene++)     // (said once before it is timed: the first time, the saying itself is still being made ready)
            {
                Conditions.Publish(ConditionScenes.Make(scene, middle, right, low, depth));
                using (ConditionsView now = Conditions.Take())
                    WeatherWords.Say(now, middle, 0f, null, frame.Path, Vector3.Zero, 3);
            }

            for (int scene = 1; scene < ConditionScenes.Names.Length; scene++)
            {
                Conditions.Publish(ConditionScenes.Make(scene, middle, right, low, depth));
                using (ConditionsView now = Conditions.Take())
                {
                    long began = Stopwatch.GetTimestamp();
                    string said = WeatherWords.Say(now, middle, 0f, null, frame.Path, Conditions.North(middle), 3);
                    saying += (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
                    Condition c = now.At(middle);
                    double[] hours = HoursOf(ref c, depth);
                    int most = Array.IndexOf(hours, hours.Max());
                    string[] must = Must[scene].Split('|');
                    bool right1 = must.Any(word => said.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0), right2 = MustCount[scene] == null || (int)MustCount[scene].Value == most;
                    Judge(right1 && right2, scene + " " + ConditionScenes.Names[scene] + ": " + said + ".");
                    Say("           hours: " + string.Join(", ", Enumerable.Range(0, hours.Length).Where(k => hours[k] >= 0.005).OrderByDescending(k => hours[k]).Select(k => WeatherKinds.Names[k] + " " + N(hours[k] * 100.0, "0") + "%"))
                        + (right1 ? string.Empty : "; not said: " + Must[scene]) + (right2 ? string.Empty : "; most were to be " + WeatherKinds.Names[(int)MustCount[scene].Value]));
                }
            }

            Say("  Saying one takes " + N(saying / (ConditionScenes.Names.Length - 1), "0.00") + " ms, with what is round about.");

            // And that no place of any scene makes it fall over or say nothing.
            int said1 = 0, wrong = 0;
            string first = string.Empty;
            double odds = 0.0;
            for (int scene = 1; scene < ConditionScenes.Names.Length; scene++)
            {
                Conditions.Publish(ConditionScenes.Make(scene, middle, right, low, depth));
                using (ConditionsView now = Conditions.Take())
                {
                    for (int n = 0; n < 400; n++)
                    {
                        Vector3 way = Conditions.Way((n * 127 + 13) % Conditions.Wide, (n * 61 + 7) % Conditions.Tall);
                        string text = WeatherWords.Say(now, way, n * 7 % 4000, null, frame.Path, n % 2 == 0 ? way : Conditions.East(way), n % 4);
                        said1++;
                        if (text.Length >= 20 && text.IndexOf("NaN", StringComparison.Ordinal) < 0 && text.IndexOf("Infinity", StringComparison.Ordinal) < 0)
                            continue;
                        wrong++;
                        first = text;
                    }

                    long began = Stopwatch.GetTimestamp();
                    float sum = 0f;
                    for (int at = 0; at < Conditions.Count; at += 16)
                        sum += CellOdds.Of(ref now.New.Cells[at], depth).Rain;
                    odds += (Stopwatch.GetTimestamp() - began) * 1e6 / Stopwatch.Frequency / (Conditions.Count / 16);
                    if (float.IsNaN(sum))
                        wrong++;
                }
            }

            Judge(wrong == 0, said1.ToString("#,0", Plain) + " places of all the scenes are told with no word missing" + (wrong > 0 ? " (but for " + wrong + ": " + first + ")" : string.Empty));
            Say("  The odds of showers and storms at a place take " + N(odds / (ConditionScenes.Names.Length - 1), "0.0") + " microseconds on the average of the scenes.");

            // With no weather, words for that and nothing else.
            Conditions.Clear();
            using (ConditionsView now = Conditions.Take())
                Judge(WeatherWords.Say(now, middle, 0f, null, frame.Path, Vector3.Zero, 2) == "No weather", "a planet without weather is told as that");
        }

        // What the hours of a place come to whose conditions never change: a thousand of them, on a planet with a day of two hours (looked at two or three times each).
        private static double[] HoursOf(ref Condition c, float depth)
        {
            var hours = new double[WeatherKinds.Count];
            CellOdds odds = CellOdds.Of(ref c, depth);
            var place = new Place { Chance = 12345u };
            for (int n = 0; n < 1000; n++)
            {
                var hour = new HourTally();
                for (int look = 0; look < 3; look++)
                {
                    place.Lots = new WeatherLots { Cloud = place.Draw(), Shower = place.Draw(), Storm = place.Draw() };
                    WeatherMoment moment = WeatherKinds.At(ref c, ref odds, 0f, depth, ref place.Lots);
                    hour.Add(ref moment, 100f);
                }

                hours[(int)hour.Kind()] += 0.001;
            }

            return hours;
        }

        // The sun has to come up in the east and to go down in the west, and the sides have to be those of somebody who looks that way.
        private static void Compass()
        {
            Say("Directions:");
            foreach (SunPath sun in new[] { SunPath.MadeUp, new SunPath(new Vector3D(0.3, 0.8, -0.5), new Vector3D(0.8, 0.1, 0.5), 7200.0) })
            {
                // A place half way up the north, as the sun sees it, and where the sun comes up and goes down there and stands at noon.
                Vector3D flat = Vector3D.Normalize(sun.Start - sun.Axis * Vector3D.Dot(sun.Start, sun.Axis));
                var way = (Vector3)Vector3D.Normalize(flat + sun.Axis);
                var compass = new WeatherCompass(way, sun);
                string up = string.Empty, down = string.Empty, noon = string.Empty;
                double highest = -1.0;
                for (int n = 0; n < 2880; n++)
                {
                    Vector3 now = (Vector3)sun.At(n * 2.5), next = (Vector3)sun.At(n * 2.5 + 2.5);
                    float a = Vector3.Dot(now, way), b = Vector3.Dot(next, way);
                    if (a <= 0f && b > 0f)
                        up = compass.Name(now);
                    if (a > 0f && b <= 0f)
                        down = compass.Name(now);
                    if (a > highest)
                    {
                        highest = a;
                        noon = compass.Name(now);
                    }
                }

                Judge(up.Contains("east") && down.Contains("west") && noon == "south", "the sun comes up in the " + up + ", is in the " + noon + " at noon and goes down in the " + down + (ReferenceEquals(sun, SunPath.MadeUp) ? " (the made-up sun)" : " (a sun with an axis of its own)"));
                // Somebody who looks along a way has what is on his right at: forward x up (the game's axes are right-handed).
                Vector3 ahead = Vector3.Normalize(compass.North + 0.3f * compass.Up), right = Vector3.Cross(ahead, way);
                Judge(compass.Side(compass.North, ahead) == "ahead" && compass.Side(right, ahead) == "to the right" && compass.Side(-right, ahead) == "to the left" && compass.Side(-compass.North, ahead) == "behind you" && compass.Side(compass.North, way).Length == 0,
                    "the sides are those of somebody who looks that way; looking straight up there are none");
                Judge(compass.Side(compass.East, ahead) == "to the left", "facing north, east is on the left hand, as it is on the game's planets");
            }
        }

        // The rules of an hour and a day on their own.
        private static void Sorting()
        {
            Say("Sorting:");
            var dry = new WeatherMoment { Cover = 0.3f };
            var rain = new WeatherMoment { Cover = 0.95f, Steady = true };
            Judge(Hour(dry, dry, dry) == WeatherKind.Scattered && Hour(Covered(0.1f)) == WeatherKind.Clear && Hour(Covered(0.6f)) == WeatherKind.Broken && Hour(Covered(0.9f)) == WeatherKind.Overcast && Hour(Covered(0.125f)) == WeatherKind.Scattered, "a dry hour goes by how much of the sky is hidden");
            Judge(Hour(dry, dry, rain) == WeatherKind.Steady && Hour(dry, dry, dry, dry, rain) == WeatherKind.Scattered, "rain for a third of an hour makes it one of rain, for a fifth it does not");
            Judge(Hour(rain, new WeatherMoment { Shower = true }, new WeatherMoment { Shower = true }) == WeatherKind.Showers && Hour(new WeatherMoment { Drizzle = true }) == WeatherKind.Drizzle, "an hour of rain goes by what fell longest");
            Judge(Hour(new WeatherMoment { Steady = true, Snowy = true }, dry) == WeatherKind.Snow, "what falls as snow is snow");
            Judge(Hour(new WeatherMoment { Cover = 1f, InCloud = true }) == WeatherKind.Fog && Hour(new WeatherMoment { Cover = 0.2f, Dusty = true }) == WeatherKind.Dust, "fog and dust fill an hour in which nothing falls");
            Judge(Hour(new WeatherMoment { Cover = 1f, Steady = true, Flashes = 0.3f }) == WeatherKind.Thunder && Hour(new WeatherMoment { Cover = 1f, Flashes = 4f }) == WeatherKind.ManyThunder && Hour(new WeatherMoment { Cover = 1f, Flashes = 0.1f }) == WeatherKind.Overcast, "thunder comes before everything else, once it is heard");

            // (A shower that passes over in an hour of a day of 24 hours: a look in four, each of a quarter of an hour.)
            var long1 = new HourTally();
            var passing = new WeatherMoment { Cover = 0.4f, Shower = true };
            for (int n = 0; n < 12; n++)
                long1.Add(ref (n == 5 ? ref passing : ref dry), 300f);
            Judge(long1.Kind() == WeatherKind.Showers, "a shower of five minutes is one, however long the hour is");

            Judge(OneDay(22, WeatherKind.Scattered, 2, WeatherKind.Steady) == WeatherKind.Steady && OneDay(23, WeatherKind.Scattered, 1, WeatherKind.Steady) == WeatherKind.Scattered, "two hours of rain make a day of rain, one does not");
            Judge(OneDay(23, WeatherKind.Overcast, 1, WeatherKind.Thunder) == WeatherKind.Thunder && OneDay(18, WeatherKind.Clear, 6, WeatherKind.Fog) == WeatherKind.Fog, "an hour of thunder makes a day of thunder, six of fog a day of fog");
        }

        private static WeatherMoment Covered(float cover) => new WeatherMoment { Cover = cover };

        private static WeatherKind Hour(params WeatherMoment[] moments)
        {
            var hour = new HourTally();
            for (int n = 0; n < moments.Length; n++)
                hour.Add(ref moments[n], 300f / moments.Length);
            return hour.Kind();
        }

        private static WeatherKind OneDay(int many, WeatherKind kind, int more, WeatherKind other)
        {
            var day = new DayTally();
            for (int n = 0; n < many + more; n++)
                day.Add(n < many ? kind : other, n < many && kind == WeatherKind.Clear ? 0.05f : kind == WeatherKind.Overcast ? 0.95f : 0.3f, n % 24 >= 6 && n % 24 < 18);
            return day.Kind();
        }
    }
}
