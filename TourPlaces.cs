using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>A place of the tour: where its picture is taken from, which way, with the sun where, and what is written under it.</summary>
    internal sealed class TourView
    {
        public string Name, Title, Says = "";
        public Vector3 Foot, Forward, Sun;      // the camera's place over the planet and its line of sight; the way to the sun
        public float Height, Lens = 1f;         // metres over the low ground; so many times narrower than the usual view
        public Vector3 Up;                      // which way is up in the picture (zero: away from the planet)

        /// <summary>The lowest ground of the planet, metres over the low ground (under nought): the picture takes the planet for a ball of that size where it has no ground, as the game does with its lowest ground.</summary>
        public float Lowest
        {
            get
            {
                float least = 0f;
                foreach (float high in WeatherMap.TourAir.Land.Height)
                    least = Math.Min(least, high);
                return least;
            }
        }

        private float[] _seen;                  // of the ground in the picture, for each pixel: red, green, blue as lit (blue under nought: no ground there)

        /// <summary>
        /// The ground in the picture: for each pixel one over how far in front of the camera it is (0: none), as the game hands it over, and its colour kept for Paint.
        /// It is the weather model's own ground (a cell of 736 m on the stock planet), in plain colours by what the model knows of it: so a mountain stands in the cloud where the model has one.
        /// </summary>
        public void Ground(float[] depths, int wide, int tall, float lensX, float lensY, float low)
        {
            AirModel air = WeatherMap.TourAir;
            Vector3 right = Vector3.Normalize(Vector3.Cross(Forward, Up == Vector3.Zero ? Foot : Up)), up = Vector3.Cross(right, Forward), middle = Foot * (low + Height);
            var seen = new float[wide * tall * 3];
            float most = 0f, steps = low * Globe.Step;
            foreach (float high in air.Land.Height)
                most = Math.Max(most, high);
            Parallel.For(0, tall, y =>
            {
                for (int x = 0; x < wide; x++)
                {
                    int n = x + y * wide;
                    depths[n] = 0f;
                    seen[n * 3 + 2] = -1f;
                    Vector3 line = Forward + right * (((x + 0.5f) / wide * 2f - 1f) * lensX) + up * ((1f - (y + 0.5f) / tall * 2f) * lensY);
                    float length = line.Length();
                    Vector3 way = line / length;
                    // From where it comes into the height of the highest ground to where it goes out of it, or into the planet.
                    float along = Vector3.Dot(middle, way), from0 = Vector3.Dot(middle, middle) - along * along, shell = low + most + 10f;
                    if (from0 > shell * shell)
                        continue;
                    float half = (float)Math.Sqrt(shell * shell - from0), t = Math.Max(-along - half, 0f), end = -along + half, was = t, over = 0f, wasOver = 1f;
                    bool hit = false;
                    Vector3 place = Vector3.Zero;
                    for (int k = 0; k < 600 && t < end; k++)
                    {
                        place = middle + way * t;
                        float r = place.Length();
                        place /= r;
                        over = r - low - Globe.At(air.Land.Height, Globe.W, Globe.H, place);
                        if (over <= 0f)
                        {
                            hit = true;
                            break;
                        }

                        was = t;
                        wasOver = over;
                        t += Math.Max(Math.Max(0.45f * over, 5f), 0.0015f * t);
                    }

                    if (!hit)
                        continue;
                    t = was + (t - was) * wasOver / Math.Max(wasOver - over, 1e-3f);
                    depths[n] = length / Math.Max(t, 0.1f);
                    place = Vector3.Normalize(middle + way * t);
                    Vector3 colour = Lit(air, place, steps);
                    seen[n * 3] = colour.X;
                    seen[n * 3 + 1] = colour.Y;
                    seen[n * 3 + 2] = colour.Z;
                }
            });
            _seen = seen;
        }

        // The ground's plain colour at a place, in the sunlight the model lets through the cloud there.
        private Vector3 Lit(AirModel air, Vector3 way, float cell)
        {
            AirGround land = air.Land;
            float Of(float[] field) => Globe.At(field, Globe.W, Globe.H, way);
            Vector3 east = Conditions.East(way), north = Conditions.North(way);
            float step = Globe.Step * 0.5f, e = (Globe.At(land.Height, Globe.W, Globe.H, Vector3.Normalize(way + east * step)) - Globe.At(land.Height, Globe.W, Globe.H, Vector3.Normalize(way - east * step))) / cell,
                n = (Globe.At(land.Height, Globe.W, Globe.H, Vector3.Normalize(way + north * step)) - Globe.At(land.Height, Globe.W, Globe.H, Vector3.Normalize(way - north * step))) / cell;
            Vector3 stands = Vector3.Normalize(way - east * e - north * n);
            Vector3 colour = Vector3.Lerp(Vector3.Lerp(new Vector3(0.30f, 0.27f, 0.20f), new Vector3(0.13f, 0.19f, 0.07f), MathHelper.Clamp(Of(land.Water), 0f, 1f)), new Vector3(0.50f, 0.38f, 0.22f), MathHelper.Clamp(Of(land.Dust), 0f, 1f));
            colour = Vector3.Lerp(colour, new Vector3(0.27f, 0.25f, 0.23f), MathHelper.Clamp(Of(land.Steep) * 1.2f - 0.2f, 0f, 1f));
            colour = Vector3.Lerp(colour, new Vector3(0.75f, 0.78f, 0.82f), MathHelper.Clamp(Of(land.Frozen), 0f, 1f));
            float up = Vector3.Dot(way, Sun), day = MathHelper.Clamp(up * 6f + 0.4f, 0f, 1f);
            return colour * (Math.Max(Vector3.Dot(stands, Sun), 0f) * MathHelper.Clamp(up * 10f, 0f, 1f) * Of(air.Shade) * new Vector3(1f, 0.96f, 0.9f) + new Vector3(0.10f, 0.13f, 0.17f) * day);
        }

        /// <summary>The picture's ground as it is put under the cloud, over `back` where there is none: four bytes a pixel.</summary>
        public byte[] Paint(int wide, int tall, Vector3 back)
        {
            var bytes = new byte[wide * tall * 4];
            for (int n = 0; n < wide * tall; n++)
            {
                bool there = _seen != null && _seen[n * 3 + 2] >= 0f;
                for (int c = 0; c < 4; c++)
                    bytes[n * 4 + c] = c == 3 ? (byte)255 : (byte)(MathHelper.Clamp(there ? _seen[n * 3 + c] : c == 0 ? back.X : c == 1 ? back.Y : back.Z, 0f, 1f) * 255f + 0.5f);
            }

            return bytes;
        }

        /// <summary>The same as light, four floats a pixel, nothing where there is no ground. `gives`: what a white surface square on to the sun reads.</summary>
        public float[] PaintLight(int wide, int tall, float gives)
        {
            var light = new float[wide * tall * 4];
            for (int n = 0; n < wide * tall; n++)
            {
                bool there = _seen != null && _seen[n * 3 + 2] >= 0f;
                for (int c = 0; c < 4; c++)
                    light[n * 4 + c] = c == 3 ? 1f : there ? _seen[n * 3 + c] * gives : 0f;
            }

            return light;
        }

        /// <summary>The same view as the weather model tells it, with no drawing of cloud in it: the ground, and over it how much of the sky low cloud, rain cloud and the high sheet hide there. To lay beside the picture.</summary>
        public void Told(string path, int wide, int tall)
        {
            AirModel air = WeatherMap.TourAir;
            using (ConditionsView view = Conditions.Take())
            {
                float low = view.LowGround, lensX = 0.9f * wide / tall * 0.75f / Lens, lensY = 0.675f / Lens, cell = low * Globe.Step;
                Vector3 right = Vector3.Normalize(Vector3.Cross(Forward, Up == Vector3.Zero ? Foot : Up)), up = Vector3.Cross(right, Forward), middle = Foot * (low + Height);
                var bytes = new byte[wide * tall * 4];
                Parallel.For(0, tall, y =>
                {
                    for (int x = 0; x < wide; x++)
                    {
                        Vector3 line = Vector3.Normalize(Forward + right * (((x + 0.5f) / wide * 2f - 1f) * lensX) + up * ((1f - (y + 0.5f) / tall * 2f) * lensY));
                        float along = Vector3.Dot(middle, line), shell = low + 1500f, off = Vector3.Dot(middle, middle) - along * along;
                        Vector3 colour = new Vector3(0.02f, 0.03f, 0.05f);
                        if (off < shell * shell && along < 0f)
                        {
                            Vector3 way = Vector3.Normalize(middle + line * (-along - (float)Math.Sqrt(shell * shell - off)));
                            Condition c = view.At(way);
                            float day = MathHelper.Clamp(Vector3.Dot(way, Sun) * 3f + 0.15f, 0.04f, 1f);
                            colour = Vector3.Lerp(Lit(air, way, cell), new Vector3(0.55f, 0.6f, 0.7f) * day, 0.55f * MathHelper.Clamp(c.High, 0f, 1f));
                            colour = Vector3.Lerp(colour, new Vector3(0.95f, 0.95f, 0.95f) * day, MathHelper.Clamp(c.Low, 0f, 1f));
                            colour = Vector3.Lerp(colour, new Vector3(0.25f, 0.45f, 0.95f) * day, 0.6f * MathHelper.Clamp(c.Steady, 0f, 1f));
                        }

                        for (int b = 0; b < 4; b++)
                            bytes[(x + y * wide) * 4 + b] = b == 3 ? (byte)255 : (byte)(MathHelper.Clamp(b == 0 ? colour.X : b == 1 ? colour.Y : colour.Z, 0f, 1f) * 255f + 0.5f);
                    }
                });
                Tour.Save(bytes, wide, tall, path);
            }
        }
    }

    // The tour: the places that matter in the weather model's own weather, found from what the model says, for pictures of all of them on one sheet (tools\tour.ps1).
    internal static unsafe partial class Tour
    {
        /// <summary>The place Sky.Picture is to be drawn from, in place of the one its number stands for. Null: as ever.</summary>
        public static TourView Now;

        /// <summary>How many frames a picture of the tour is built up over (0: as many as Sky.Picture would). One turn of every pixel of a block of 8 is 64.</summary>
        public static int Rounds;

        public static readonly List<TourView> Views = new List<TourView>();

        private static readonly string[] Compass = { "north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west" };

        private static byte[] _cells;

        /// <summary>
        /// Lets the model run in for as long as so many of the old model's steps are, and finds the places. What it gives back is a line on each: "name: what is there".
        /// </summary>
        public static string Find(int steps)
        {
            _cells = WeatherMap.SelfCheck(steps, out string _);
            Conditions.Clear();
            WeatherMap.ConditionsNow();
            Views.Clear();
            using (ConditionsView view = Conditions.Take())
                new Finder(view, WeatherMap.TourAir, WeatherMap.TourSun).All(Views);
            var text = new StringBuilder();
            foreach (TourView one in Views)
                text.AppendLine(one.Name + ": " + one.Title + ". " + one.Says);
            return text.ToString();
        }

        /// <summary>Draws one of the places found. What it gives back is what Sky.Picture says: "ok: ..." or why not.</summary>
        public static string Draw(string name, string path)
        {
            TourView one = Views.Find(v => v.Name == name);
            if (one == null)
                return "there is no such place in this weather: " + name;
            Now = one;
            try
            {
                return Sky.Picture(_cells, path, 1);
            }
            finally
            {
                Now = null;
            }
        }

        /// <summary>The same view as the model tells it: see TourView.Told.</summary>
        public static void Told(string name, string path)
        {
            Views.Find(v => v.Name == name)?.Told(path, 640, 360);
        }

        internal static void Save(byte[] rgba, int wide, int tall, string path)
        {
            using (var bitmap = new System.Drawing.Bitmap(wide, tall, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                System.Drawing.Imaging.BitmapData bits = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, wide, tall), System.Drawing.Imaging.ImageLockMode.WriteOnly, bitmap.PixelFormat);
                for (int y = 0; y < tall; y++)
                {
                    byte* to = (byte*)bits.Scan0 + y * bits.Stride;
                    for (int x = 0; x < wide; x++)
                        for (int b = 0; b < 4; b++)
                            to[x * 4 + b] = rgba[(y * wide + x) * 4 + (b == 3 ? 3 : 2 - b)];
                }

                bitmap.UnlockBits(bits);
                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        /// <summary>Puts pictures on one sheet, two beside each other, each `wide` across and with its line under it.</summary>
        public static void Sheet(string[] paths, string[] lines, string title, string into, int wide)
        {
            int Wide = wide, Tall = wide * 9 / 16, Under = wide < 900 ? 66 : 50;
            const int Head = 34, Gap = 8;
            int rows = (paths.Length + 1) / 2;
            using (var sheet = new System.Drawing.Bitmap(2 * Wide + 3 * Gap, Head + rows * (Tall + Under + Gap) + Gap, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
            using (System.Drawing.Graphics on = System.Drawing.Graphics.FromImage(sheet))
            using (var big = new System.Drawing.Font("Segoe UI", 11f, System.Drawing.FontStyle.Bold))
            using (var small = new System.Drawing.Font("Segoe UI", 9f))
            {
                on.Clear(System.Drawing.Color.FromArgb(24, 24, 28));
                on.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                on.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                on.DrawString(title, big, System.Drawing.Brushes.White, Gap, 7f);
                for (int n = 0; n < paths.Length; n++)
                {
                    int x = Gap + n % 2 * (Wide + Gap), y = Head + n / 2 * (Tall + Under + Gap);
                    if (System.IO.File.Exists(paths[n]))
                        using (var one = new System.Drawing.Bitmap(paths[n]))
                            on.DrawImage(one, new System.Drawing.Rectangle(x, y, Wide, Tall));
                    else
                        on.DrawString("not drawn", big, System.Drawing.Brushes.OrangeRed, x + 20f, y + 20f);
                    on.DrawString(lines[n], small, System.Drawing.Brushes.Gainsboro, new System.Drawing.RectangleF(x, y + Tall + 2f, Wide, Under));
                }

                sheet.Save(into, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        // Finds the places.
        private sealed class Finder
        {
            private readonly ConditionsView _view;
            private readonly AirModel _air;
            private readonly Vector3 _sun;
            private readonly float _low, _depth;

            public Finder(ConditionsView view, AirModel air, Vector3 sun)
            {
                _view = view;
                _air = air;
                _sun = sun;
                _low = view.LowGround;
                _depth = view.Depth;
            }

            // ---- asking ---------------------------------------------------------------------------------------------

            private float Of(float[] field, Vector3 way) => Globe.At(field, Globe.W, Globe.H, way);
            private float Ground(Vector3 way) => Of(_air.Land.Height, way);      // (under nought on the lowest tenth of the planet)
            private Vector3 Off(Vector3 way, Vector3 along, float metres) => Vector3.Normalize(way * (float)Math.Cos(metres / _low) + along * (float)Math.Sin(metres / _low));
            private static Vector3 Flat(Vector3 along, Vector3 way) => Vector3.Normalize(along - way * Vector3.Dot(along, way));
            private static Vector3 Toward(Vector3 way, float turn) => Conditions.North(way) * (float)Math.Cos(turn) + Conditions.East(way) * (float)Math.Sin(turn);

            // The highest ground between two places near each other.
            private float Highest(Vector3 from, Vector3 along, float metres)
            {
                float most = Ground(from);
                for (int k = 1; k <= 8; k++)
                    most = Math.Max(most, Ground(Off(from, along, metres * k / 8f)));
                return most;
            }

            // How much cloud stands round a place up to so far off, 0 to 1.
            private float Cloudy(Vector3 way, float metres)
            {
                float sum = _view.At(way).Low;
                for (int k = 0; k < 8; k++)
                    sum += _view.At(Off(way, Toward(way, k * MathHelper.PiOver4), metres)).Low;
                return sum / 9f;
            }

            private delegate float Worth(int at, Vector3 way, float sunUp, bool morning);

            // The cell that is worth most (over nought).
            private bool Best(Worth worth, out Vector3 way)
            {
                var best = new float[Globe.H];
                var where = new int[Globe.H];
                Parallel.For(0, Globe.H, y =>
                {
                    for (int x = 0; x < Globe.W; x++)
                    {
                        Vector3 here = Globe.Way(x, y);
                        float got = worth(x + y * Globe.W, here, Vector3.Dot(here, _sun), Vector3.Dot(Conditions.East(here), _sun) > 0f);
                        if (got > best[y]) { best[y] = got; where[y] = x; }
                    }
                });
                int row = 0;
                for (int y = 1; y < Globe.H; y++)
                    if (best[y] > best[row])
                        row = y;
                way = Globe.Way(where[row], row);
                return best[row] > 0f;
            }

            // The sun at least so high over a place, as the model has it or, where it is lower, lifted to that above the same quarter of the sky: for a place that matters wherever it is night.
            private Vector3 Lifted(Vector3 way, float degrees, out bool lifted)
            {
                float up = Vector3.Dot(way, _sun), least = (float)Math.Sin(MathHelper.ToRadians(degrees));
                lifted = up < least;
                return lifted ? Vector3.Normalize(Flat(_sun, way) * (float)Math.Cos(MathHelper.ToRadians(degrees)) + way * least) : _sun;
            }

            // Which way to look at something from so far off, with the sun from the side and behind, from where there is little cloud in the way: the place to stand, and the way to look.
            private Vector3 Stand(Vector3 at, float metres, Vector3 sun, out Vector3 look, float most = 1e9f)
            {
                Vector3 best = at;
                float least = 1e9f;
                look = Conditions.North(at);
                for (int k = 0; k < 24; k++)
                {
                    Vector3 back = Toward(at, k * MathHelper.TwoPi / 24f), foot = Off(at, back, metres), to = Flat(at - foot, foot);
                    float side = Vector3.Dot(to, Flat(sun, foot)), costs = _view.At(foot).Low + 0.6f * _view.At(Off(foot, to, 0.35f * metres)).Low + 1.2f * Math.Abs(side + 0.4f) + (Ground(foot) > most ? 3f : 0f) + 0.0004f * Math.Max(Highest(foot, to, 0.5f * metres) - most, 0f);
                    if (costs < least) { least = costs; best = foot; look = to; }
                }

                return best;
            }

            private static Vector3 Pitched(Vector3 look, Vector3 foot, float degrees)
            {
                float a = MathHelper.ToRadians(degrees);
                return Vector3.Normalize(look * (float)Math.Cos(a) + foot * (float)Math.Sin(a));
            }

            // ---- saying ---------------------------------------------------------------------------------------------

            private static string N(string how, params object[] with) => string.Format(CultureInfo.InvariantCulture, how, with);

            // The hour by the sun: 12 when it stands highest.
            private static string Hour(Vector3 way, Vector3 sun)
            {
                float east = Vector3.Dot(sun, Conditions.East(way)), outward = way.Y, across = (float)Math.Sqrt(Math.Max(1f - outward * outward, 1e-6f));
                var level = new Vector3(way.X, 0f, way.Z) / across;
                double hour = 12.0 - Math.Atan2(east, Vector3.Dot(sun, level)) * 12.0 / Math.PI;
                int minutes = (int)Math.Round(hour * 60.0);
                return N("{0}:{1:00}", minutes / 60, minutes % 60);
            }

            private string Where(Vector3 way, Vector3 sun)
            {
                float lat = MathHelper.ToDegrees((float)Math.Asin(MathHelper.Clamp(way.Y, -1f, 1f))), lon = MathHelper.ToDegrees((float)Math.Atan2(way.Z, way.X));
                return N("{0:0} {1}, {2:0} {3}, {4} by the sun ({5:0} degrees up)", Math.Abs(lat), lat < 0f ? "S" : "N", Math.Abs(lon), lon < 0f ? "W" : "E", Hour(way, sun), MathHelper.ToDegrees((float)Math.Asin(MathHelper.Clamp(Vector3.Dot(way, sun), -1f, 1f))));
            }

            private string Weather(Vector3 way)
            {
                Condition c = _view.At(way);
                var text = new StringBuilder(N("ground {0:0} m, cloud {1:0}% from {2:0} to {3:0} m", Ground(way), 100f * c.Low, c.Base, WeatherKinds.SheetTop(ref c)));
                if (c.Rising > 0.4f) text.Append(N(", rising {0:0.0}{1}", c.Rising, c.Unstable > 0.3f ? N(" and unstable {0:0.0}", c.Unstable) : ""));
                if (c.Steady > 0.05f) text.Append(N(", steady {0} {1:0.0}", c.Snow > 0.5f ? "snow" : "rain", c.Steady));
                if (c.Drizzle > 0.05f) text.Append(N(", drizzle {0:0.0}", c.Drizzle));
                if (c.High > 0.1f) text.Append(N(", high sheet {0:0}%", 100f * c.High));
                text.Append(N(", {0:0} C, wind {1:0} m/s", c.Air - 65f * Ground(way) / Math.Max(_depth, 1f), Math.Sqrt(c.WindE * c.WindE + c.WindN * c.WindN)));
                return text.ToString();
            }

            private TourView Put(List<TourView> into, string name, string title, Vector3 foot, float height, Vector3 forward, Vector3 sun, Vector3 about, string more = "")
            {
                var one = new TourView { Name = name, Title = title, Foot = foot, Height = height, Forward = forward, Sun = sun };
                float ahead = Vector3.Dot(forward, Conditions.East(foot)), north = Vector3.Dot(forward, Conditions.North(foot));
                one.Says = N("{0}. {1}. Seen from {2:0} m over the ground, looking {3}.{4}", Where(about, sun), Weather(about), height - Ground(foot), Compass[((int)Math.Round(Math.Atan2(ahead, north) / (Math.PI / 4.0)) + 8) % 8], more);
                into.Add(one);
                return one;
            }

            // ---- the places -----------------------------------------------------------------------------------------

            public void All(List<TourView> into)
            {
                Lows(into);
                Afternoon(into);
                Desert(into);
                Pole(into);
                HighLand(into);
                Fog(into);
                Plain(into);
                Showers(into);
            }

            // (Only when asked for by name.) A shower out of a heap with the sun about it and no lightning; and a range of hills in the morning and another in the evening, to see on which side the heaps stand.
            private void Showers(List<TourView> into)
            {
                if (Best((i, way, up, morning) =>
                    {
                        if (up < 0.4f || _air.Layer[i] > 0.2f || _air.Land.Height[i] > 800f || _air.Land.Steep[i] > 0.3f)
                            return 0f;
                        Condition c = _view.At(way);
                        if (c.Low > 0.75f || c.Steady > 0.05f || CellOdds.Charged(ref c, _depth) > 0.03f || c.Air < 8f)
                            return 0f;
                        return CellOdds.Of(ref c, _depth).Rain * (1f - c.Low);
                    }, out Vector3 at))
                {
                    Vector3 foot = Stand(at, 9000f, _sun, out Vector3 look);
                    Put(into, "shower", "A shower in sunshine, without thunder", foot, Highest(foot, look, 3000f) + 250f, Pitched(look, foot, 3f), _sun, at);
                }

                foreach (bool early in new[] { true, false })
                {
                    if (!Best((i, way, up, morning) => morning == early && up > 0.12f && up < 0.5f ? _air.Land.Steep[i] * MathHelper.Clamp(_air.Land.Height[i] / 1500f, 0f, 1f) * (0.2f + _view.At(way).Rising) * (1f - _air.Layer[i]) : 0f, out Vector3 hill))
                        continue;
                    Vector3 foot = Stand(hill, 9000f, _sun, out Vector3 look);
                    Put(into, early ? "rangeam" : "rangepm", early ? "A range of hills in the morning" : "A range of hills in the evening", foot, Highest(foot, look, 4000f) + 300f, Pitched(look, foot, 4f), _sun, hill);
                }
            }

            // How much of the country round a place, up to so far off, lies well under the cloud, 0 to 1: among mountains one sees slopes and no weather.
            private float Open(Vector3 way, float metres)
            {
                float sum = 0f;
                for (int k = 0; k < 24; k++)
                {
                    Vector3 here = Off(way, Toward(way, k * MathHelper.TwoPi / 12f), metres * (k < 12 ? 0.5f : 1f));
                    sum += MathHelper.Clamp((_view.At(here).Base - Ground(here)) / (0.15f * _depth), 0f, 1f);
                }

                return sum / 24f;
            }

            // The strongest low there is, one over open country and one the sun shines on if two are nearly alike (otherwise the sun is put over it for the picture): from 40 km up, from far with the whole planet, along its two fronts, and under its rain.
            private void Lows(List<TourView> into)
            {
                int best = -1;
                float deepest = 0f, counted = 0f;
                for (int n = 0; n < _air.LowCount; n++)
                {
                    Low low = _air.Lows[n];
                    float blows = low.Want * MathHelper.Clamp(low.Grown, 0f, 1f), counts = blows * (Vector3.Dot(low.At, _sun) > 0.35f ? 1f : 0.7f) * (0.4f + 0.6f * Open(low.At, 2.5f * low.Size * _air.TourSizes * _low));
                    if (counts > counted) { counted = counts; deepest = blows; best = n; }
                }

                Vector3 sun = _sun, at = _sun;
                string put = "";
                float size = 0.12f * _low;
                if (best >= 0)
                {
                    at = _air.Lows[best].At;
                    size = _air.Lows[best].Size * _air.TourSizes * _low;
                    sun = Lifted(at, 25f, out bool lifted);
                    put = lifted ? " (It is night there: the sun was put over it for the picture.)" : "";
                }

                string told = best >= 0 ? N(" Its strongest wind {0:0} m/s, {1:0} km from its middle; {2} lows on the planet.", deepest, size / 1000f, _air.LowCount) : "";
                Vector3 look = Flat(Toward(at, 0f) - Flat(sun, at) * 0.6f, at), foot = Off(at, look, -23000f);
                Vector3 to = Vector3.Normalize(at * _low - foot * (_low + 40000f));
                Put(into, "low", best >= 0 ? "The deepest low, from 40 km up" : "There is no low: the middle of the day's side, from 40 km up", foot, 40000f, to, sun, at, told + put);
                // (The whole planet: from five of its radii up, with the low in the half that is seen and most of that half lit.)
                Vector3 over = Vector3.Normalize(at * 0.8f + sun * 0.7f);
                TourView far = Put(into, "planet", "The whole planet from far", over, 5f * _low, -over, sun, at, told);
                far.Lens = 0.675f / (1.12f * (float)Math.Tan(Math.Asin(1f / 6f)));
                far.Up = Conditions.North(over);
                if (best < 0)
                    return;

                for (int cold = 1; cold >= 0; cold--)
                {
                    // A front is where the air is being pressed together across a change of warmth; the cold one is where the wind brings the colder air on.
                    if (!Best((i, way, up, morning) =>
                        {
                            float off = (way - at).Length() * _low;
                            if (off < 0.5f * size || off > 4f * size || _air.Cover[i] < 0.5f)
                                return 0f;
                            float brings = Brings(i % Globe.W, i / Globe.W, out _);
                            // (Over low land: among mountains one sees a slope and no front.)
                            return (cold == 1 ? -brings : brings) * _air.Front[i] * _air.Cover[i] * MathHelper.Clamp((_view.At(way).Base - _air.Land.Height[i]) / (0.15f * _depth), 0.02f, 1f);
                        }, out Vector3 front))
                        continue;
                    Globe.Place(front, Globe.W, Globe.H, out float fx, out float fy);
                    Brings((int)Math.Round(fx) & (Globe.W - 1), MathHelper.Clamp((int)Math.Round(fy), 0, Globe.H - 1), out Vector3 warmer);
                    warmer = Flat(warmer, front);
                    Vector3 line = Flat(Vector3.Cross(front, warmer), front), stands = front, looks = line;
                    Vector3 light = Lifted(front, 20f, out bool lit);
                    float least = 1e9f;
                    for (int k = 0; k < 4; k++)
                    {
                        Vector3 side = warmer * (k < 2 ? 1f : -1f), along = line * (k % 2 == 0 ? 1f : -1f), here = Off(Off(front, side, 2000f), along, -6000f), ahead = Flat(Off(Off(front, side, 200f), along, 3000f) - here, here);
                        float costs = 2f * _view.At(here).Low + _view.At(Off(here, ahead, 2500f)).Low + 0.4f * Math.Abs(Vector3.Dot(ahead, Flat(light, here)) + 0.3f);
                        if (costs < least) { least = costs; stands = here; looks = ahead; }
                    }

                    Condition c = _view.At(front);
                    float height = Math.Max(c.Base + 0.45f * Math.Max(WeatherKinds.SheetTop(ref c) - c.Base, 400f), Highest(stands, looks, 3000f) + 250f);
                    Put(into, cold == 1 ? "cold" : "warm", cold == 1 ? "Along its cold front, 2 km away at the cloud's height" : "Along its warm front, 2 km away at the cloud's height", stands, height, Pitched(looks, stands, -1f), light, front, lit ? " (The sun was lifted for the picture.)" : "");
                }

                // (Rain and not snow. Round a low far from the equator there may be none: then wherever on the planet it rains hardest.)
                float Rains(int i, Vector3 way)
                {
                    Condition c = _view.At(way);
                    return _air.Steady[i] > 0.15f && c.Snow < 0.3f && _air.Cover[i] > 0.8f && _air.Land.Height[i] < c.Base - 500f && _air.Land.Steep[i] < 0.35f ? _air.Steady[i] : 0f;
                }

                if (Best((i, way, up, morning) => (way - at).Length() * _low < 4.5f * size ? Rains(i, way) : 0f, out Vector3 wet) || Best((i, way, up, morning) => Rains(i, way) * (up > 0.3f ? 1f : 0.5f), out wet))
                {
                    Vector3 light = Lifted(wet, 25f, out bool lit), way = Conditions.North(wet);
                    float least = 1e9f;
                    for (int k = 0; k < 16; k++)
                    {
                        Vector3 along = Toward(wet, k * MathHelper.TwoPi / 16f);
                        float falls = 0f;
                        for (int s = 1; s <= 5; s++)
                            falls += _view.At(Off(wet, along, 1800f * s)).Steady;
                        falls += 0.002f * Math.Max(Highest(wet, along, 3000f) - Ground(wet), 0f);
                        if (falls < least) { least = falls; way = along; }
                    }

                    Put(into, "rain", "Under its rain", wet, Highest(wet, way, 400f) + 40f, Pitched(way, wet, 7f), light, wet, " It looks to where the rain ends soonest." + (lit ? " (The sun was lifted for the picture.)" : ""));
                }
            }

            // How the wind at the cloud's height changes the warmth of the air at a cell, degrees in a second; and which way it is warmer.
            private float Brings(int x, int y, out Vector3 warmer)
            {
                int l = (x - 1) & (Globe.W - 1), r = (x + 1) & (Globe.W - 1), u = Math.Max(y - 1, 0), d = Math.Min(y + 1, Globe.H - 1), i = x + y * Globe.W;
                float cell = _low * Globe.Step, east = (_air.Warm[r + y * Globe.W] - _air.Warm[l + y * Globe.W]) / (2f * cell * Math.Max(Globe.Cos[y], 0.05f)), north = (_air.Warm[x + u * Globe.W] - _air.Warm[x + d * Globe.W]) / (2f * cell);
                Vector3 way = Globe.Way(x, y);
                warmer = Conditions.East(way) * east + Conditions.North(way) * north + Conditions.North(way) * 1e-9f;
                return -(east * _air.CloudE[i] + north * _air.CloudN[i]);
            }

            private void Afternoon(List<TourView> into)
            {
                if (!Best((i, way, up, morning) =>
                    {
                        if (morning || Math.Abs(way.Y) > 0.21f || up < 0.42f || up > 0.9f || _air.Layer[i] > 0.35f)
                            return 0f;
                        Condition c = _view.At(way);
                        return c.Rising * (0.3f + c.Unstable) * MathHelper.Clamp(c.Low * 3f, 0f, 1f) * MathHelper.Clamp((0.95f - c.Low) * 4f, 0f, 1f);
                    }, out Vector3 at))
                    return;
                Vector3 foot = Stand(at, 10000f, _sun, out Vector3 look, 1500f);
                Put(into, "equator", "The equator in the afternoon", foot, Highest(foot, look, 2000f) + 250f, Pitched(look, foot, 11f), _sun, at);
            }

            private void Desert(List<TourView> into)
            {
                if (!Best((i, way, up, morning) => up > 0.45f ? _air.Arid[i] * MathHelper.Clamp(_air.Land.Dust[i] * 2f, 0f, 1f) * (1f - MathHelper.Clamp(_air.Land.Steep[i] * 2f, 0f, 1f)) : 0f, out Vector3 at))
                    return;
                Vector3 foot = Stand(at, 2000f, _sun, out Vector3 look);
                Put(into, "desert", "A desert", foot, Highest(foot, look, 600f) + 60f, Pitched(look, foot, 10f), _sun, at);
            }

            private void Pole(List<TourView> into)
            {
                if (!Best((i, way, up, morning) => Math.Abs(way.Y) > 0.95f && Math.Abs(way.Y) < 0.992f && up > 0.03f ? up * (0.3f + _view.At(way).Low) : 0f, out Vector3 at))
                    return;
                Vector3 foot = Stand(at, 8000f, _sun, out Vector3 look);
                Condition c = _view.At(at);
                Put(into, "pole", "Near the " + (at.Y > 0f ? "north" : "south") + " pole", foot, Math.Max(WeatherKinds.SheetTop(ref c), Highest(foot, look, 8000f)) + 900f, Pitched(look, foot, -7f), _sun, at);
            }

            // Mountains that stand in the cloud: high ground with a full sky round it, seen from lower ground beside it at half its height.
            private void HighLand(List<TourView> into)
            {
                if (!Best((i, way, up, morning) =>
                    {
                        if (up < 0.3f || _air.Cover[i] < 0.55f)
                            return 0f;
                        Condition c = _view.At(way);
                        float stands = _air.Land.Height[i] - c.Base;
                        return stands > 300f ? MathHelper.Clamp(stands / 2500f, 0f, 1f) * c.Low * (1f - 0.5f * c.Steady) : 0f;
                    }, out Vector3 at))
                    return;
                Condition here = _view.At(at);
                float height = Math.Max(0.5f * (Ground(at) + here.Base), here.Base + 300f);
                Vector3 foot = Stand(at, 14000f, _sun, out Vector3 look, height - 200f);
                height = Math.Max(height, Highest(foot, look, 5000f) + 200f);
                Put(into, "high", "High land with cloud about it", foot, height, Pitched(look, foot, -3f), _sun, at);
            }

            // Fog soon after sunrise, from a little over it; and in it.
            private void Fog(List<TourView> into)
            {
                float Wide(int i)
                {
                    int x = i % Globe.W, y = i / Globe.W;
                    if (_air.Land.Height[i] > _air.Floor[i] + 0.015f * _depth)
                        return 0f;      // (a hill that looks out of it)
                    float sum = 0f;
                    for (int k = -2; k <= 2; k++)
                        sum += _air.Fog[((x + k) & (Globe.W - 1)) + y * Globe.W] + _air.Fog[x + MathHelper.Clamp(y + k, 0, Globe.H - 1) * Globe.W];
                    return sum / 10f;
                }

                if (Best((i, way, up, morning) => morning && up > 0.04f && up < 0.35f ? Wide(i) - 0.15f : 0f, out Vector3 at) || Best((i, way, up, morning) => up > 0.04f ? Wide(i) - 0.1f : 0f, out at))
                {
                    OverFog(into, at, "fog", "Fog in the morning, from over it");
                    Put(into, "infog", "In the same fog", at, Math.Max(Ground(at) + 10f, Of(_air.Floor, at) + 40f), Pitched(Conditions.North(at), at, 3f), _sun, at);
                }

                // (On ground that lies under the low ground: the planet's lowest tenth.)
                if (Best((i, way, up, morning) => _air.Land.Height[i] < -150f ? Wide(i) - 0.1f : 0f, out at))
                {
                    // (From right over it: such ground is often a canyon, and from the side its rim hides what lies in it.)
                    Condition lies = _view.At(at);
                    bool dark = Vector3.Dot(at, _sun) < 0.1f;
                    Put(into, "hollow", "Fog on ground that lies under the low ground, from right over it", at, WeatherKinds.SheetTop(ref lies) + 0.12f * _depth, Pitched(Conditions.North(at), at, -40f),
                        dark ? Vector3.Normalize(at * 0.4f + Conditions.East(at)) : _sun, at, dark ? " (It is night there: the sun was put over it for the picture.)" : "");
                }
            }

            private void OverFog(List<TourView> into, Vector3 at, string name, string title)
            {
                // From over the fog itself, along it, with no hill between that is as high as its top.
                Condition lies = _view.At(at);
                float top = WeatherKinds.SheetTop(ref lies), least = 1e9f;
                Vector3 foot = at, look = Conditions.North(at);
                for (int k = 0; k < 24; k++)
                {
                    Vector3 back = Toward(at, k * MathHelper.TwoPi / 24f), here = Off(at, back, 2000f), to = Flat(at - here, here);
                    float costs = 3f * MathHelper.Clamp((Highest(here, to, 5000f) - top + 0.015f * _depth) / (0.02f * _depth), 0f, 2f) - 2f * _view.At(here).Low - _view.At(Off(at, to, 2500f)).Low + Math.Abs(Vector3.Dot(to, Flat(_sun, here)) + 0.2f);
                    if (costs < least) { least = costs; foot = here; look = to; }
                }

                Put(into, name, title, foot, Math.Max(top + 0.05f * _depth, Ground(foot) + 60f), Pitched(look, foot, -8f), _sun, at);
            }

            private void Plain(List<TourView> into)
            {
                if (!Best((i, way, up, morning) =>
                    {
                        if (up < 0.5f || up > 0.93f || _air.Land.Steep[i] > 0.3f || _air.Land.Height[i] > 900f || _air.Layer[i] > 0.1f || _air.HighCover[i] > 0.35f)
                            return 0f;
                        Condition c = _view.At(way);
                        return c.Rising < 0.45f || c.Dry > 0.6f ? 0f : 1f - 1.6f * Math.Abs(c.Low - 0.33f) - 0.5f * Math.Abs(c.Rising - 0.8f) - _air.Land.Steep[i] - 0.5f * _air.HighCover[i];
                    }, out Vector3 at))
                    return;
                Vector3 foot = Stand(at, 2500f, _sun, out Vector3 look);
                Put(into, "plain", "A fair day on a plain, from the ground", foot, Highest(foot, look, 500f) + 25f, Pitched(look, foot, 14f), _sun, at);
            }
        }
    }

    internal sealed partial class AirModel
    {
        /// <summary>For the tour: how many times as large as born the lows are drawn (the owner's setting and the planet's).</summary>
        internal float TourSizes { get { return Sizes; } }
    }

    internal sealed unsafe partial class WeatherMap
    {
        /// <summary>For the tour: the new weather's model as it stands, and the way to its sun.</summary>
        internal static AirModel TourAir { get { return _now._air; } }
        internal static Vector3 TourSun { get { return Vector3.Normalize(_now._sky.At(_now._clock)); } }
    }
}
