using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using SharpDX;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;
using Vector2 = VRageMath.Vector2;
using Vector3 = VRageMath.Vector3;
using Vector4 = VRageMath.Vector4;

namespace WeatherSurfaces
{
    // Looking round the new weather outside the game: what the conditions are along a line, and how steep they are from cell to cell.
    internal static unsafe partial class Tour
    {
        private static string F(string how, params object[] with) => string.Format(CultureInfo.InvariantCulture, how, with);

        private static Vector3 WayOf(int at) => Conditions.Way(at % Conditions.Wide, at / Conditions.Wide);

        // How high the even sheet stands over its base at a place: PSFloor (CloudMaps.hlsl), without the swells.
        private static float SheetOf(in Condition c) => MathHelper.Lerp(0.86f * (c.Lid - c.Base), Math.Max(0.86f * (c.Lid - c.Base), 0.88f * c.Deck), c.Layered);

        private static float Closing(float low)
        {
            float t = MathHelper.Clamp((low - 0.93f) / 0.065f, 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        /// <summary>The cell the picture storm-model looks at: the rainiest between the two polar fifths.</summary>
        private static int Rainiest()
        {
            var cells = new byte[WeatherMap.FineW * WeatherMap.FineH * 12];
            WeatherMap.BuildNow(cells);
            int w = WeatherMap.FineW, h = WeatherMap.FineH, at = w / 3 + (h * 2 / 5) * w;
            for (int n = 0; n < w * h; n++)
                if (n / w > h / 5 && n / w < h * 4 / 5 && cells[n * 4 + 1] > cells[at * 4 + 1])
                    at = n;
            return at;
        }

        /// <summary>Prints what the model says along the line of sight of one of the tour's places, from under the camera forward, every so many metres: what a picture of it ought to show.</summary>
        public static string Along(int steps, string name, float every, int count)
        {
            Find(steps);
            TourView one = Views.Find(v => v.Name == name);
            if (one == null)
                return "there is no such place in this weather: " + name;
            var text = new StringBuilder();
            AirModel air = WeatherMap.TourAir;
            using (ConditionsView view = Conditions.Take())
            {
                float low = view.LowGround;
                Vector3 ahead = Vector3.Normalize(one.Forward - one.Foot * Vector3.Dot(one.Forward, one.Foot)), side = Vector3.Cross(one.Foot, ahead);
                float down = MathHelper.ToDegrees((float)Math.Asin(MathHelper.Clamp(Vector3.Dot(one.Forward, one.Foot), -1f, 1f)));
                text.AppendLine(one.Title + ". " + one.Says);
                text.AppendLine(F("the camera is {0:0} m over the low ground and looks {1:0} degrees up; heights are metres over the low ground", one.Height, down));
                text.AppendLine("    km  ground  floor |  base  sheettop   deck   top | low    fog layer steady driz rising unst  open high | to the left and right, 2 km off: low fog");
                for (int k = 0; k < count; k++)
                {
                    float a = (k - 1) * every / low;
                    Vector3 way = one.Foot * (float)Math.Cos(a) + ahead * (float)Math.Sin(a), left = Vector3.Normalize(way + side * (2000f / low)), right = Vector3.Normalize(way - side * (2000f / low));
                    Condition c = view.At(way);
                    text.AppendLine(F("{0,6:0.0} {1,7:0} {2,6:0} | {3,5:0} {4,9:0} {5,6:0} {6,5:0} | {7:0.00} {8,6:0.00} {9,5:0.00} {10,6:0.00} {11,4:0.00} {12,6:0.00} {13,4:0.00} {14,5:0.00} {15,4:0.00} | {16:0.00} {17:0.00}   {18:0.00} {19:0.00}",
                        (k - 1) * every / 1000f, Globe.At(air.Land.Height, Globe.W, Globe.H, way), Globe.At(air.Floor, Globe.W, Globe.H, way), c.Base, WeatherKinds.SheetTop(ref c), c.Deck, c.Top, c.Low, Globe.At(air.Fog, Globe.W, Globe.H, way),
                        c.Layered, c.Steady, c.Drizzle, c.Rising, c.Unstable, c.Open, c.High, view.At(left).Low, Globe.At(air.Fog, Globe.W, Globe.H, left), view.At(right).Low, Globe.At(air.Fog, Globe.W, Globe.H, right)));
                }
            }

            return text.ToString();
        }

        /// <summary>Prints the conditions along a line northwards (turn: so many degrees clockwise from it) from the place the picture storm-model is drawn from, and how steep they are over the planet.</summary>
        public static string Line(int steps, float turn)
        {
            WeatherMap.SelfCheck(steps, out string said);
            var text = new StringBuilder();
            int at = Rainiest();
            Conditions.Clear();
            WeatherMap.ConditionsNow();
            using (ConditionsView view = Conditions.Take())
            {
                float low = view.LowGround;
                Vector3 storm = WayOf(at), east = Conditions.East(storm), north = Conditions.North(storm);
                float round = 13000f / low;
                Vector3 from = Vector3.Normalize(storm * (float)Math.Cos(round) - north * (float)Math.Sin(round));
                east = Conditions.East(from);
                north = Conditions.North(from);
                float a = MathHelper.ToRadians(turn);
                Vector3 along = north * (float)Math.Cos(a) - east * (float)Math.Sin(a);     // (on this map east is to the left of north: Globe)
                text.AppendLine(F("low ground {0:0} m, depth {1:0} m, cell {2} (column {3} row {4}), a cell is {5:0} m north to south", low, view.Depth, at, at % Conditions.Wide, at / Conditions.Wide, Math.PI * low / Conditions.Tall));
                text.AppendLine("   km  ground region |  base   over    lid  sheet  sheettop   deck    top | low   close layer  steady driz  rising open  | air");
                for (float d = -1000f; d <= 45000f; d += 500f)
                {
                    float r = d / low;
                    Vector3 way = from * (float)Math.Cos(r) + along * (float)Math.Sin(r);
                    Condition c = view.At(way);
                    WeatherMap.TourGround(way, out float ground, out float region);
                    text.AppendLine(F("{0,5:0.0} {1,6:0} {2,6:0} | {3,5:0} {4,6:0} {5,6:0} {6,6:0} {7,8:0} {8,7:0} {9,6:0} | {10:0.000} {11:0.00} {12:0.00}   {13:0.00} {14:0.00}   {15:0.00} {16,5:0.00} | {17:0.0}",
                        d / 1000f, ground, region, c.Base, c.Base - region, c.Lid, SheetOf(c), c.Base + SheetOf(c), c.Deck, c.Top, c.Low, Closing(c.Low), c.Layered, c.Steady, c.Drizzle, c.Rising, c.Open, c.Air));
                }

                Steepness(view, text);
            }

            return text.ToString();
        }

        /// <summary>What the maps hold along a line of sight of the picture storm-model: the camera where that has it, looking so many degrees right of north and so many up.</summary>
        public static string Maps(int steps, float turn, float pitch, float line, float every, int holes)
        {
            WeatherMap.SelfCheck(steps, out string said);
            int at = Rainiest();
            Conditions.Clear();
            WeatherMap.ConditionsNow();
            float low;
            using (ConditionsView view = Conditions.Take())
                low = view.LowGround;
            Vector3 storm = WayOf(at);
            float round = 13000f / low;
            Vector3 foot = Vector3.Normalize(storm * (float)Math.Cos(round) - Conditions.North(storm) * (float)Math.Sin(round));
            float a = MathHelper.ToRadians(turn), b = MathHelper.ToRadians(pitch), height = 2000f * Resolved.Now.Planet.AirDepth + 2500f;     // (2.5 km over what was the usual cloud base, 2 km: where the tour has always looked from)
            Vector3 along = Conditions.North(foot) * (float)Math.Cos(a) - Conditions.East(foot) * (float)Math.Sin(a);     // (on this map east is to the left of north: Globe)
            return F("the camera is {0:0} m over the low ground\n", height) + TourMaps.Ask(foot, height, Vector3.Normalize(along * (float)Math.Cos(b) + foot * (float)Math.Sin(b)), line, every, holes);
        }

        /// <summary>The conditions at the place the picture "under" is drawn from (the coarse cell with the most cloud), and round it.</summary>
        public static string Under(int steps)
        {
            byte[] coarse = WeatherMap.SelfCheck(steps, out string _);
            int thickest = 0;
            for (int n = 0; n < WeatherMap.W * WeatherMap.H; n++)
                if (coarse[n * 2] > coarse[thickest * 2])
                    thickest = n;
            float lat = (0.5f - (thickest / WeatherMap.W + 0.5f) / WeatherMap.H) * MathHelper.Pi, lon = ((thickest % WeatherMap.W + 0.5f) / WeatherMap.W) * MathHelper.TwoPi - MathHelper.Pi;
            var way = new Vector3((float)(Math.Cos(lat) * Math.Cos(lon)), (float)Math.Sin(lat), (float)(Math.Cos(lat) * Math.Sin(lon)));
            Conditions.Clear();
            WeatherMap.ConditionsNow();
            var text = new StringBuilder();
            using (ConditionsView view = Conditions.Take())
            {
                float low = view.LowGround;
                text.AppendLine(F("coarse cell {0} {1}: latitude {2:0.0}", thickest % WeatherMap.W, thickest / WeatherMap.W, MathHelper.ToDegrees(lat)));
                for (int k = -4; k <= 12; k++)
                {
                    float r = k * 500f / low;
                    Vector3 at = way * (float)Math.Cos(r) + Conditions.East(way) * (float)Math.Sin(r);
                    Condition c = view.At(at);
                    WeatherMap.TourGround(at, out float ground, out float region);
                    text.AppendLine(F("{0,5:0.0} km  ground {1,5:0} region {2,5:0} | base {3,5:0} lid {4,5:0} sheet top {5,5:0} top {6,5:0} | low {7:0.000} layered {8:0.00} | steady {9:0.00} drizzle {10:0.00} snow {11:0.00} | rising {12:0.00} unstable {13:0.00} | high {14:0.00} from {15:0}, {16:0} deep | dry {17:0.00} air {18:0.0}",
                        k * 0.5, ground, region, c.Base, c.Lid, c.Base + SheetOf(c), c.Top, c.Low, c.Layered, c.Steady, c.Drizzle, c.Snow, c.Rising, c.Unstable, c.High, c.HighBase, c.HighDeep, c.Dry, c.Air));
                }
            }

            return text.ToString();
        }

        /// <summary>
        /// What the weather does over ground that lies under the low ground (a planet's lowest tenth): how much of the planet that is, how often there is fog over it and over the rest, and how far
        /// the fog's floor hangs over the ground it should lie on. Counted `times` times, the model run in for `every` steps longer each time.
        /// </summary>
        public static string Hollows(int steps, int times, int every)
        {
            var text = new StringBuilder();
            double all = 0, under = 0, fogUnder = 0, fogElse = 0, hangs = 0, worst = 0;
            for (int n = 0; n < times; n++)
            {
                WeatherMap.SelfCheck(steps + n * every, out string _);
                AirModel air = WeatherMap.TourAir;
                for (int i = 0; i < Globe.W * Globe.H; i++)
                {
                    double share = Math.Sin((i / Globe.W + 0.5) / Globe.H * Math.PI), ground = air.Land.Height[i], fog = air.Fog[i];
                    all += share;
                    if (ground < -30.0)
                    {
                        under += share;
                        fogUnder += share * fog;
                        hangs += share * fog * Math.Max(air.Floor[i] - ground, 0.0);
                        if (fog > 0.3)
                            worst = Math.Max(worst, air.Floor[i] - ground);
                    }
                    else
                        fogElse += share * fog;
                }
            }

            text.AppendLine(F("{0:0.0}% of the planet lies more than 30 m under the low ground; fog over {1:0.00}% of that and over {2:0.00}% of the rest; its floor is {3:0} m over the ground there on the mean, {4:0} m at the most",
                100.0 * under / all, 100.0 * fogUnder / Math.Max(under, 1e-9), 100.0 * fogElse / Math.Max(all - under, 1e-9), hangs / Math.Max(fogUnder, 1e-9), worst));
            return text.ToString();
        }

        /// <summary>The cells of one size round a place: so many metres out from the camera of the picture storm-model, so many degrees to the right of north, within so many metres.</summary>
        public static string Cells(int steps, float turn, float off, float within, int kind)
        {
            WeatherMap.SelfCheck(steps, out string _);
            int at = Rainiest();
            Conditions.Clear();
            WeatherMap.ConditionsNow();
            var text = new StringBuilder();
            using (ConditionsView view = Conditions.Take())
            {
                float low = view.LowGround, round = 13000f / low, a = MathHelper.ToRadians(turn), r = off / low;
                Vector3 storm = WayOf(at), foot = Vector3.Normalize(storm * (float)Math.Cos(round) - Conditions.North(storm) * (float)Math.Sin(round));
                Vector3 along = Conditions.North(foot) * (float)Math.Cos(a) - Conditions.East(foot) * (float)Math.Sin(a), way = foot * (float)Math.Cos(r) + along * (float)Math.Sin(r);
                CloudCells.Clear();
                CloudInterval now = CloudCells.Step(view, foot, 2000f, 3200f, 5, true);
                text.AppendLine(F("{0} small, {1} medium, {2} large cells; {3} domes; they reach {4:0}, {5:0} and {6:0} m", now.A.Count[0], now.A.Count[1], now.A.Count[2], now.DomeCount, now.A.Reach[0], now.A.Reach[1], now.A.Reach[2]));
                text.AppendLine("   off east north |  low layer  ris |   age  str | height   body radius spread | fill even vig  rag rain | rim");
                for (int n = 0; n < now.A.Count[kind]; n++)
                {
                    Cell c = now.A.Cells[kind][n];
                    float far = (c.Way - way).Length() * low;
                    if (far > within)
                        continue;
                    Condition air = view.At(c.Way);
                    Vector3 d = (c.Way - way) * low;
                    text.AppendLine(F("{0,6:0} {1,5:0} {2,5:0} | {3:0.00} {4:0.00} {5:0.00} | {6:0.00} {7:0.00} | {8,5:0} {9,5:0} {10,5:0} {11,5:0} | {12:0.00} {13,5:0.00} {14:0.00} {15:0.00} {16:0.00} | {17:0}",
                        far, Vector3.Dot(d, Conditions.East(way)), Vector3.Dot(d, Conditions.North(way)), air.Low, air.Layered, air.Rising, c.Age, c.Strength, c.Height, c.Body, c.Radius, c.Spread, c.Filled, c.Even, c.Vigour, c.Ragged, c.Rain, c.Rim));
                }
            }

            return text.ToString();
        }

        /// <summary>For choosing how far the base of cloud is evened out: for several reaches, how steep it would be and how much of the land would stand over it.</summary>
        public static string Reaches(int steps)
        {
            WeatherMap.SelfCheck(steps, out string _);
            var text = new StringBuilder();
            WeatherMap.TourReaches(text);
            return text.ToString();
        }

        /// <summary>The conditions and the model's own fields in the cells round one: along its row and along its column.</summary>
        public static string Round(int steps, int column, int row)
        {
            WeatherMap.SelfCheck(steps, out string _);
            Conditions.Clear();
            WeatherMap.ConditionsNow();
            var text = new StringBuilder();
            using (ConditionsView view = Conditions.Take())
                for (int line = 0; line < 2; line++)
                {
                    text.AppendLine(line == 0 ? "along the row:" : "along the column:");
                    for (int k = -6; k <= 6; k++)
                    {
                        int x = (column + (line == 0 ? k : 0) + Conditions.Wide) % Conditions.Wide, y = row + (line == 1 ? k : 0);
                        if (y < 0 || y >= Conditions.Tall)
                            continue;
                        Condition c = view.At(Conditions.Way(x, y));
                        text.AppendLine(F("{0,3} {1,3} | base {2,5:0} lid {3,5:0} sheet {4,5:0} deck {5,5:0} low {6:0.000} layered {7:0.00} steady {8:0.00} drizzle {9:0.00} rising {10:0.00} open {11:0.00} | ", x, y, c.Base, c.Lid, SheetOf(c), c.Deck, c.Low, c.Layered, c.Steady, c.Drizzle, c.Rising, c.Open) + WeatherMap.TourFields(x + y * Conditions.Wide));
                    }
                }

            return text.ToString();
        }

        // How steep the heights are and how sharp the edges of closed sky: over all places with cloud, half a cell apart.
        private static void Steepness(ConditionsView view, StringBuilder text)
        {
            int w = Conditions.Wide, h = Conditions.Tall;
            float low = view.LowGround, half = 0.25f * (float)(Math.PI * low / h);
            var bases = new System.Collections.Generic.List<float>();
            var tops = new System.Collections.Generic.List<float>();
            var rims = new System.Collections.Generic.List<float>();
            float worst = 0f, worstTop = 0f, worstRim = 0f;
            int worstAt = 0, worstTopAt = 0, worstRimAt = 0;
            double area = 0.0, cloudy = 0.0, over2 = 0.0, over5 = 0.0, over10 = 0.0, closed = 0.0, rim = 0.0;
            for (int y = 2; y < h - 2; y++)
                for (int x = 0; x < w; x++)
                {
                    Vector3 way = Conditions.Way(x, y), e = Conditions.East(way), n = Conditions.North(way);
                    float part = (float)Math.Cos((0.5 - (y + 0.5) / h) * Math.PI);
                    area += part;
                    Condition here = view.At(way);
                    if (here.Low < 0.15f)
                        continue;
                    cloudy += part;
                    Condition e0 = view.At(way - e * (half / low)), e1 = view.At(way + e * (half / low)), n0 = view.At(way - n * (half / low)), n1 = view.At(way + n * (half / low));
                    float slope = Slope(e1.Base - e0.Base, n1.Base - n0.Base, half), top = Slope(e1.Base + SheetOf(e1) - e0.Base - SheetOf(e0), n1.Base + SheetOf(n1) - n0.Base - SheetOf(n0), half);
                    bases.Add(slope);
                    tops.Add(top);
                    over2 += slope > 0.2f ? part : 0f;
                    over5 += slope > 0.5f ? part : 0f;
                    over10 += slope > 1f ? part : 0f;
                    if (slope > worst) { worst = slope; worstAt = x + y * w; }
                    if (top > worstTop) { worstTop = top; worstTopAt = x + y * w; }
                    float c = Closing(here.Low);
                    closed += c * part;
                    // The rim of a closed sheet: how many metres of height the sheet has, over how many metres it opens in.
                    float open = Slope(Closing(e1.Low) - Closing(e0.Low), Closing(n1.Low) - Closing(n0.Low), half);
                    if (open > 1e-5f)
                    {
                        float wide = 1f / open;
                        rims.Add(SheetOf(here) / wide);
                        rim += part;
                        if (SheetOf(here) / wide > worstRim) { worstRim = SheetOf(here) / wide; worstRimAt = x + y * w; }
                    }
                }

            bases.Sort();
            tops.Sort();
            rims.Sort();
            text.AppendLine(F("cloud over {0:0.0}% of the planet, closed over {1:0.0}%; the base is steeper than 1 in 5 over {2:0.0}% of the cloudy part, than 1 in 2 over {3:0.0}%, than 1 in 1 over {4:0.0}%", 100 * cloudy / area, 100 * closed / area, 100 * over2 / cloudy, 100 * over5 / cloudy, 100 * over10 / cloudy));
            text.AppendLine(F("slope of the base: middle {0:0.000}, nine in ten under {1:0.000}, ninety-nine in a hundred under {2:0.000}, most {3:0.00} at column {4} row {5}", Share(bases, 0.5), Share(bases, 0.9), Share(bases, 0.99), worst, worstAt % w, worstAt / w));
            text.AppendLine(F("slope of the sheet's top: middle {0:0.000}, nine in ten under {1:0.000}, ninety-nine in a hundred under {2:0.000}, most {3:0.00} at column {4} row {5}", Share(tops, 0.5), Share(tops, 0.9), Share(tops, 0.99), worstTop, worstTopAt % w, worstTopAt / w));
            text.AppendLine(F("rims of closed sky ({0:0.0}% of the cloudy part): sheet's height over the way it opens in: middle {1:0.00}, nine in ten under {2:0.00}, ninety-nine in a hundred under {3:0.00}, most {4:0.0} at column {5} row {6}", 100 * rim / cloudy, Share(rims, 0.5), Share(rims, 0.9), Share(rims, 0.99), worstRim, worstRimAt % w, worstRimAt / w));
        }

        private static float Slope(float e, float n, float half) => (float)Math.Sqrt(e * e + n * n) / (2f * half);

        private static float Share(System.Collections.Generic.List<float> sorted, double part) => sorted.Count == 0 ? 0f : sorted[Math.Min((int)(part * sorted.Count), sorted.Count - 1)];
    }

    // The maps of the new cloud's shape, made on the processor standing in for a graphics card, and asked what they hold (Shaders/Tour.hlsl).
    internal static unsafe class TourMaps
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Pass { public Vector4 From, Forward, Right, Up; }

        private static string F(string how, params object[] with) => string.Format(CultureInfo.InvariantCulture, how, with);

        /// <summary>For looking: rows of the view whose distances are written out, "row:from:to;...".</summary>
        public static string Rows;

        /// <summary>
        /// The maps as they are for a camera at a place, along its middle line of sight (`line`: so far, metres, a row each `every` metres), and over its whole view where the map of what can be passed over
        /// says clear and the shape says cloud (`holes`: pixels across; 0: not looked for).
        /// </summary>
        internal static string Ask(Vector3 foot, float height, Vector3 forward, float line, float every, int holes)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            string text = ShaderText.Get("Tour.hlsl");
            var wanted = new List<string[]> { new[] { text, "VSTour", "vs_5_0" }, new[] { text, "PSLine", "ps_5_0" }, new[] { text, "PSHoles", "ps_5_0" } };
            string failed = ShaderBin.CompileEach(wanted);
            if (failed != null)
                return "the probe's shaders did not build: " + failed;
            var said = new StringBuilder();
            said.AppendLine(F("({0:0.0} s: the probe's shaders)", watch.Elapsed.TotalSeconds));
            using (var device = new Device(Sky.TestHardware > 0.5f ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            using (ShaderBin.Built vsCode = ShaderBin.Compile(text, "VSTour", "vs_5_0"), lineCode = ShaderBin.Compile(text, "PSLine", "ps_5_0"), holesCode = ShaderBin.Compile(text, "PSHoles", "ps_5_0"))
            using (var vs = new VertexShader(device, vsCode.Bytecode))
            using (var psLine = new PixelShader(device, lineCode.Bytecode))
            using (var psHoles = new PixelShader(device, holesCode.Bytecode))
            using (var pass = new Buffer(device, sizeof(Pass), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0))
            using (SamplerState round = Sampler(device, Filter.MinMagMipLinear, TextureAddressMode.Wrap, TextureAddressMode.Clamp), exact = Sampler(device, Filter.MinMagMipPoint, TextureAddressMode.Clamp, TextureAddressMode.Clamp),
                tile = Sampler(device, Filter.MinMagMipLinear, TextureAddressMode.Wrap, TextureAddressMode.Wrap), smooth = Sampler(device, Filter.MinMagMipLinear, TextureAddressMode.Clamp, TextureAddressMode.Clamp))
            {
                try
                {
                    DeviceContext context = device.ImmediateContext;
                    context.PixelShader.SetSampler(0, round);
                    context.PixelShader.SetSampler(1, exact);
                    context.PixelShader.SetSampler(2, tile);
                    context.PixelShader.SetSampler(3, smooth);
                    float low;
                    using (ConditionsView view = Conditions.Take())
                        low = view.LowGround;
                    CloudMaps.Release();
                    CloudCells.Clear();
                    if (!CloudMaps.Run(device, context, foot, low + height, null, 1f, 0.02f, Sky.PuffBlock(), true))
                        return "there are no maps";
                    said.AppendLine(F("({0:0.0} s: the maps)", watch.Elapsed.TotalSeconds));
                    CloudMaps.Bind(context.PixelShader);
                    Vector3 right = Vector3.Normalize(Vector3.Cross(forward, foot)), up = Vector3.Cross(right, forward);
                    int wide = Math.Max((int)(line / every), 1);
                    var data = new Pass { From = new Vector4(foot * (low + height), wide), Forward = new Vector4(forward, 1f), Right = new Vector4(right * 1.2f, every), Up = new Vector4(up * 0.675f, line) };
                    context.UpdateSubresource(ref data, pass);
                    context.PixelShader.SetConstantBuffer(7, pass);
                    float[][] got = Draw(device, context, vs, psLine, wide, 1, 6);
                    said.AppendLine("    off height |  base  over it | inside  cells | sheet  push  even | top  vig firm rain | boxes 0: top   base | 2: top   base | square | climb");
                    for (int x = 0; x < wide; x++)
                    {
                        float[] a = got[0], b = got[1], c = got[2], d = got[3], e = got[4], f = got[5];
                        int i = x * 4;
                        said.AppendLine(F("{0,7:0} {1,6:0} | {2,5:0} {3,8:0} | {4,6:0} {5,6:0} | {6,5:0} {7,5:0} {8,5:0.00} | {9,4:0} {10:0.00} {11:0.00} {12:0.00} | {13,7:0} {14,7:0} | {15,7:0} {16,7:0} | {17:0.00} (to {18:0}) | {19:0.000}",
                            a[i], a[i + 1], a[i + 1] - a[i + 2], a[i + 2], a[i + 3], e[i + 1], b[i + 1], b[i + 2], b[i + 3], c[i], c[i + 1], c[i + 2], c[i + 3], d[i], d[i + 1], f[i], f[i + 1], e[i], e[i + 2], e[i + 3]));
                    }

                    if (holes > 0)
                        Holes(device, context, vs, psHoles, pass, data, holes, said);
                    said.AppendLine(F("({0:0.0} s: all)", watch.Elapsed.TotalSeconds));
                }
                finally
                {
                    CloudMaps.Release();
                    ConditionsCard.Release();
                    CloudCells.Clear();
                }
            }

            return said.ToString();
        }

        private static void Holes(Device device, DeviceContext context, VertexShader vs, PixelShader psHoles, Buffer pass, Pass data, int wide, StringBuilder said)
        {
            int tall = wide * 9 / 16;
            data.From.W = wide;
            data.Forward.W = tall;
            data.Right.W = 20f;
            data.Up.W = 45000f;
            context.UpdateSubresource(ref data, pass);
            float[] got = Draw(device, context, vs, psHoles, wide, tall, 1)[0];
            int cloud = 0, holes = 0, deep = 0;
            float deepest = 0f;
            int at = 0;
            var by = new SortedDictionary<string, int>();
            for (int i = 0; i < wide * tall; i++)
            {
                cloud += got[i * 4] < 1e8f ? 1 : 0;
                if (got[i * 4 + 1] >= 1e8f)
                    continue;
                holes++;
                deep += got[i * 4 + 2] > 50f ? 1 : 0;
                string one = F("{0:0.00}", got[i * 4 + 3]);
                by.TryGetValue(one, out int so);
                by[one] = so + 1;
                if (got[i * 4 + 2] > deepest) { deepest = got[i * 4 + 2]; at = i; }
            }

            said.AppendLine(F("the view: {0} of {1} lines meet cloud; {2} go through cloud that the boxes say is not there, {3} of them more than 50 m deep; the deepest {4:0} m at pixel {5}, {6} of {7} x {8}, {9:0} m off", cloud, wide * tall, holes, deep, deepest, at % wide, at / wide, wide, tall, got[at * 4 + 1]));
            foreach (KeyValuePair<string, int> one in by)
                said.Append("  square and copy ").Append(one.Key).Append(": ").Append(one.Value).AppendLine();
            if (Rows != null)
                foreach (string one in Rows.Split(';'))
                {
                    // (How far off the first cloud is, along some rows: "row:from:to".)
                    string[] part = one.Split(':');
                    int y = int.Parse(part[0]), from = int.Parse(part[1]), to = int.Parse(part[2]);
                    said.Append("  row ").Append(y).Append(", from pixel ").Append(from).Append(", first cloud in km:");
                    for (int x = from; x <= to; x++)
                        said.Append(got[(y * wide + x) * 4] < 1e8f ? F(" {0:0.0}", got[(y * wide + x) * 4] / 1000f) : " -");
                    said.AppendLine();
                }

            for (int y = 0; y < tall; y += Math.Max(tall / 45, 1))
            {
                for (int x = 0; x < wide; x += Math.Max(wide / 160, 1))
                {
                    int i = (y * wide + x) * 4;
                    said.Append(got[i + 1] < 1e8f ? got[i + 2] > 50f ? '#' : '+' : got[i] < 1e8f ? '.' : ' ');
                }

                said.AppendLine();
            }
        }

        private static SamplerState Sampler(Device device, Filter filter, TextureAddressMode across, TextureAddressMode down) => new SamplerState(device, new SamplerStateDescription
        {
            Filter = filter, AddressU = across, AddressV = down, AddressW = down, ComparisonFunction = Comparison.Never, MaximumLod = float.MaxValue,
        });

        // Draws one shader into so many pictures of floats and reads them back.
        private static float[][] Draw(Device device, DeviceContext context, VertexShader vs, PixelShader ps, int wide, int tall, int many)
        {
            var drawn = new Texture2D[many];
            var targets = new RenderTargetView[many];
            var read = new float[many][];
            try
            {
                var how = new Texture2DDescription { Width = wide, Height = tall, ArraySize = 1, MipLevels = 1, Format = Format.R32G32B32A32_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget };
                for (int n = 0; n < many; n++)
                {
                    drawn[n] = new Texture2D(device, how);
                    targets[n] = new RenderTargetView(device, drawn[n]);
                }

                context.OutputMerger.SetTargets((DepthStencilView)null, targets);
                context.OutputMerger.SetBlendState(null);
                context.Rasterizer.SetViewport(0, 0, wide, tall);
                context.InputAssembler.InputLayout = null;
                context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                context.VertexShader.Set(vs);
                context.PixelShader.Set(ps);
                context.Draw(3, 0);
                context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                how.Usage = ResourceUsage.Staging;
                how.BindFlags = BindFlags.None;
                how.CpuAccessFlags = CpuAccessFlags.Read;
                for (int n = 0; n < many; n++)
                    using (var staged = new Texture2D(device, how))
                    {
                        context.CopyResource(drawn[n], staged);
                        DataBox got = context.MapSubresource(staged, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        read[n] = new float[wide * tall * 4];
                        for (int y = 0; y < tall; y++)
                            Marshal.Copy(got.DataPointer + y * got.RowPitch, read[n], y * wide * 4, wide * 4);
                        context.UnmapSubresource(staged, 0);
                    }

                return read;
            }
            finally
            {
                for (int n = 0; n < many; n++)
                {
                    targets[n]?.Dispose();
                    drawn[n]?.Dispose();
                }
            }
        }
    }

    internal sealed unsafe partial class WeatherMap
    {
        internal static string TourFields(int i)
        {
            AirModel air = _now._air;
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, "cover {0:0.00} fog {1:0.00} layer {2:0.00} over {3:0} mixed {4:0} | ground {5:0} region {6:0} country {7:0} | ts {8:0.0} front {9:0.00} lift {10:0.00}", air.Cover[i], air.Fog[i], air.Layer[i], air.BaseOver[i], air.Mixed[i], air.Land.Height[i], air.Region[i], air.Country[i], air.Ts[i], air.Front[i], air.Lift[i]);
        }

        internal static void TourReaches(System.Text.StringBuilder text)
        {
            AirModel air = _now._air;
            float D = air.Depth, R = air.Land.Radius;
            var over = new float[Globe.N];
            var land = new float[Globe.N];
            var a = new float[Globe.CN];
            var b = new float[Globe.N];
            for (int i = 0; i < Globe.N; i++)
            {
                land[i] = Math.Max(air.Region[i], 0f);
                over[i] = Math.Max(air.BaseOver[i] * (1f - 0.45f * air.Layer[i]), 0.03f * D);
            }

            text.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture, "depth {0:0}, radius {1:0}", D, R));
            foreach (float reach in new[] { 0f, 0.5f, 1f, 1.5f, 2f, 3f })
            {
                for (int i = 0; i < Globe.N; i++) b[i] = land[i] + over[i];
                if (reach > 0f)
                {
                    Globe.Mean(b, a);
                    Globe.Smooth(a, Globe.CW, Globe.CH, Globe.CCos, reach * D / R, 2);
                    Globe.Spread(a, b);
                }

                var slopes = new System.Collections.Generic.List<float>();
                double all = 0, over0 = 0, over500 = 0, over1000 = 0, flat = 0, flatOver = 0, under100 = 0;
                float cell = Globe.Step * R;
                for (int y = 2; y < Globe.H - 2; y++)
                    for (int x = 0; x < Globe.W; x++)
                    {
                        int i = x + y * Globe.W, e = (x + 1) % Globe.W + y * Globe.W;
                        float be = (b[e] - b[i]) / (cell * Globe.Cos[y]), bn = (b[i + Globe.W] - b[i]) / cell, area = Globe.Cos[y], ground = air.Land.Height[i];
                        slopes.Add((float)Math.Sqrt(be * be + bn * bn));
                        if (ground <= 1f) continue;
                        all += area;
                        if (ground > b[i]) over0 += area;
                        if (ground > b[i] + 500f) over500 += area;
                        if (ground > b[i] + 1000f) over1000 += area;
                        if (ground > b[i] - 100f) under100 += area;
                        if (air.Land.Steep[i] < 0.25f && ground > 1500f) { flat += area; if (ground > b[i]) flatOver += area; }
                    }

                slopes.Sort();
                text.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture, "evened over {0:0.0} depths: slope 90% under {1:0.000}, 99% under {2:0.000}, most {3:0.00}; of the land {4:0.0}% stands over the base, {5:0.0}% by 500 m, {6:0.0}% by 1000 m, {10:0.0}% within 100 m under it or over it; of the high level land (over 1500 m, {7:0.0}% of the land) {8:0.0}% stands over it ({9:0} m a cell)",
                    reach, slopes[(int)(slopes.Count * 0.9)], slopes[(int)(slopes.Count * 0.99)], slopes[slopes.Count - 1], 100 * over0 / all, 100 * over500 / all, 100 * over1000 / all, 100 * flat / all, 100 * flatOver / Math.Max(flat, 1e-6), cell, 100 * under100 / all));
            }
        }

        /// <summary>For the tour: how high the ground is at a place and the land round it as the model's cloud goes by it, metres over the low ground.</summary>
        internal static void TourGround(Vector3 way, out float ground, out float region)
        {
            AirModel air = _now._air;
            ground = region = 0f;
            if (air == null)
                return;
            ground = Globe.At(air.Land.Height, Globe.W, Globe.H, way);
            region = Math.Max(Globe.At(air.Region, Globe.W, Globe.H, way), 0f);
        }
    }
}
