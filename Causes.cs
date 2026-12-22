using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using VRageMath;
using static WeatherSurfaces.Globe;

namespace WeatherSurfaces
{
    // Trials: each 0 or 1 as said is the model as it is. Only in the plain form of the sums (Plain).
    internal static partial class AirRules
    {
        public static float TryDampLow = 0f;        // share of the low wind itself, with what flows across the belts, in what carries the water (0: the air mass's wind, as warmth)
        public static float TryRelease = 0f;        // K of warmth the pressure at the ground feels for rain over the whole of a place
        public static float TryReleaseLasts = 0f;   // crossings that the warmth of rain lasts in the air (0: it is gone with the rain), while the low wind carries it on
        public static float TryReleaseWide = 0.08f; // radians it is evened over
        public static float TryArid = 1f;           // times the deserts' own dryness and sinking
        public static float TryFlatTropics = 0f;    // share of the way to the first clear belt where the air higher up can keep half of its slope of warmth (0: everywhere all of it, so that high cloud and lows of the hot lands go east against the trades)
        public static float TryLowSteer = 0f;       // how far a low that lives on rain goes with the low wind round it and not with the wind higher up (0: all lows go with that)
        public static float TrySlope = 1f;          // how much the lift and the sinking on slopes count (1: 1.5 m/s of rise is all there is)
        public static float TryThins = 0f;          // how far the water of the low air thins out with the height of the land as the air's own coldness has it (0: air over high land holds as much as low down, and is the fuller for the cold)
        public static float TryConvWets = 0f;       // share of what runs together that stays in the low air as water
        public static float TryHighTells = 0f;      // fullness at the top of the stirred air for each 1 of fullness higher up
        public static float TryRainDries = 1f;      // times the rain that a place's rain takes from the air
        public static float TryMoistBorn = 0.5f, TryMoistSize = 0.6f, TryMoistWind = 1.35f; // lows that damp warm air bears: how readily, how large, how strong
        public static float TrySoil = 0.6f, TrySoilDries = 1f; // how far wet ground gives water as open water does; and how fast it dries, times
    }

    // THE GROUND AND THE WINDS (docs-research/refactor/globe/causes): counters in the model, and a run that writes them out. Test code: nothing in the game asks for it. With Spent null the model does nothing of it.
    internal sealed unsafe partial class AirModel
    {
        /// <summary>What the low air gains and loses, g/kg summed over the steps, each cell of the fine map; and the same by belts of five degrees (both sides of the equator apart: 36) and the hour of the place's sun.</summary>
        public static readonly string[] SpentNames = { "carried", "ground gives", "dew", "steady rain", "showers", "drizzle", "too full", "stirred away always", "stirred away by sun", "sinking dries", "high land dries", "heaps carry up" };
        public float[][] Spent; public double[,,] SpentHour; public double[,] SpentArea;
        public static readonly string[] HighNames = { "carried", "heaps bring", "broad lift brings", "dries of itself", "rain takes", "sinking dries" };
        public float[][] SpentHigh; private float[] _dampWas, _highWas; private readonly float[] _heapsUp = new float[CN];
        private int[] _hourOf; public readonly float[] Thins = new float[N];
        public void Counts()
        {
            Spent = SpentNames.Select(n => new float[N]).ToArray(); SpentHour = new double[SpentNames.Length, 36, 24]; SpentArea = new double[36, 24];
            SpentHigh = HighNames.Select(n => new float[CN]).ToArray(); _dampWas = new float[N]; _highWas = new float[CN]; _hourOf = new int[N];
        }
        private void Hours(Vector3 sun)
        {
            for (int x = 0; x < W; x++)
            {
                double h = 12.0 + Math.Atan2(SinLon[x] * sun.X - CosLon[x] * sun.Z, CosLon[x] * sun.X + SinLon[x] * sun.Z) * 12.0 / Math.PI;     // (morning where the sun is still to the east)
                int k = ((int)Math.Floor(h + 0.5) % 24 + 24) % 24;
                for (int y = 0; y < H; y++) _hourOf[x + y * W] = k;
            }
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) SpentArea[y * 36 / H, _hourOf[x + y * W]] += Cos[y];
        }
        // ---- trials
        private readonly float[] _released = new float[CN], _held = new float[CN], _held2 = new float[CN], _goesE = new float[CN], _goesN = new float[CN];
        private float[] _dampE, _dampN, _dampX, _dampY;
        private bool Release()
        {
            if (AirRules.TryRelease == 0f) return false;
            double all = 0.0, area = 0.0;
            if (AirRules.TryReleaseLasts <= 0f) for (int i = 0; i < CN; i++) _released[i] = Math.Min(CRain[i], 1f);
            else
            {
                Mean(CarryE, _goesE); Mean(CarryN, _goesN);
                float take = 1f - (float)Math.Exp(-Dt / (AirRules.TryReleaseLasts * Crossing)), per = Dt / R;
                for (int y = 0; y < CH; y++)
                    for (int x = 0; x < CW; x++)
                    {
                        int i = x + y * CW; Vector3 n = CWay(x, y);
                        Vector3 e = new Vector3(-CSinLon[x], 0f, CCosLon[x]), u = new Vector3(-CSin[y] * CCosLon[x], CCos[y], -CSin[y] * CSinLon[x]);
                        Place(Vector3.Normalize(n - (e * _goesE[i] + u * _goesN[i]) * per), CW, CH, out float px, out float py);
                        _held2[i] = At(_held, CW, CH, px, py); _held2[i] += (Math.Min(CRain[i], 1f) - _held2[i]) * take;
                    }
                Array.Copy(_held2, _held, CN); Array.Copy(_held, _released, CN);
            }
            Smooth(_released, CW, CH, CCos, AirRules.TryReleaseWide, 2);
            for (int i = 0; i < CN; i++) { all += _released[i] * CCos[i / CW]; area += CCos[i / CW]; }
            for (int i = 0; i < CN; i++) _released[i] = AirRules.TryRelease * (_released[i] - (float)(all / area));
            return true;
        }
        private void DampLow(float back, int cy)
        {
            if (cy == 0 || _dampE == null)
                lock (_released)
                    if (_dampE == null) { _dampE = new float[N]; _dampN = new float[N]; _dampX = new float[N]; _dampY = new float[N]; }
            float s = AirRules.TryDampLow;
            // (Threads = 1 in the trials: the first band makes the wind of all of them.)
            if (cy == 0) for (int i = 0; i < N; i++) { _dampE[i] = CarryE[i] * (1f - s) + (0.5f * GroundE[i] + 0.5f * CloudE[i]) * s; _dampN[i] = CarryN[i] * (1f - s) + (0.5f * GroundN[i] + 0.5f * CloudN[i]) * s; }
            Carry.Paths(_dampE, _dampN, R, back, _dampX, _dampY, cy * 4, cy * 4 + 4);
            Carry.Cubic(DampKept, Damp, _dampX, _dampY, cy * 4, cy * 4 + 4);
        }
        private void Spend(int k, int i, float v) { Spent[k][i] += v; int y = i / W; SpentHour[k, y * 36 / H, _hourOf[i]] += v * Cos[y]; }
    }

    internal sealed partial class WeatherMap
    {
        /// <summary>
        /// `asked` (name=value with ; between): into (a folder), days, every (steps between two looks), seed, runin (crossings), plain (1: the plain form of the sums, the one that has the trials in it), budget (1: count what the air gains and loses),
        /// even (names of ground fields with + between, that are made the same everywhere: their mean over the planet), belt (the same, but the mean of each row), turn (columns of 512 the ground is turned by), looks (0: no looks.u8).
        /// Written: looks.u8 (Shown maps of 256 x 128 a look), means.f32 with names.txt, spent*.csv, say.txt.
        /// </summary>
        public static readonly string[] LookNames = { "low", "high", "grey", "rain", "thunder", "full", "damp", "showers" };
        private static readonly float[][] _steerF = { new float[Globe.N], new float[Globe.N] };
        private static float[] SteerF(AirModel air, int k) { Globe.Spread(k == 0 ? air.CSteerE : air.CSteerN, _steerF[k], windComponent: true); return _steerF[k]; }
        public static string Causes(string asked)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var plan = new Planned(asked);
            string into = plan.Word("into");
            double days = plan.Number("days", 21f);
            int every = (int)plan.Number("every", 10f);
            AirModel.Plain = plan.Number("plain", 1f) > 0f;
            Resolved.Fresh();
            WeatherMap map = MadeUpNew();
            _now = map;
            AirModel air = map._air;
            air.Threads = 1;
            double area = 0.0; for (int y = 0; y < Globe.H; y++) area += Globe.Cos[y] * Globe.W;
            foreach (string way in new[] { "even", "belt" })
                foreach (string n in plan.Word(way, "").Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    float[] f = air.Land.Fields[Array.IndexOf(AirGround.Names, n)];
                    double all = 0.0; for (int i = 0; i < Globe.N; i++) all += f[i] * Globe.Cos[i / Globe.W];
                    for (int y = 0; y < Globe.H; y++)
                    {
                        double row = 0.0; for (int x = 0; x < Globe.W; x++) row += f[x + y * Globe.W];
                        float v = (float)(way == "even" ? all / area : row / Globe.W);
                        for (int x = 0; x < Globe.W; x++) f[x + y * Globe.W] = v;
                    }
                }
            int turned = (((int)plan.Number("turn", 0f)) % Globe.W + Globe.W) % Globe.W;
            if (turned != 0)
                foreach (float[] f in air.Land.Fields)
                    for (int y = 0; y < Globe.H; y++)
                    {
                        var row = new float[Globe.W]; Array.Copy(f, y * Globe.W, row, 0, Globe.W);
                        for (int x = 0; x < Globe.W; x++) f[((x + turned) & (Globe.W - 1)) + y * Globe.W] = row[x];
                    }
            air.Measure();
            air.Begin((ulong)plan.Number("seed", 5f), 0.0);
            if (plan.Number("seed", 5f) != 5f) map._seed ^= (ulong)plan.Number("seed", 5f) * 0x9E3779B97F4A7C15UL;      // (as in Satellite: each weather its own cells)
            air.Pace(true, 0f);
            for (int n = (int)Math.Ceiling(plan.Number("runin", 12f) * air.Crossing / air.Dt); n > 0; n--) map.Followed(1, 1);
            air.Pace(false, 0f);
            for (int n = (int)Math.Ceiling(3600.0 / air.Dt); n > 0; n--) map.Followed(1, 1);
            double settled = watch.Elapsed.TotalSeconds;
            if (plan.Number("budget", 1f) > 0f && AirModel.Plain) air.Counts();

            double day = map._sky.Day > 0.0 ? map._sky.Day : 7200.0;
            int steps = (int)Math.Round(days * day / air.Dt), looked = 0;
            var names = new List<string>(); var sums = new List<float[]>(); int put = 0;
            void Sum(string name, float[] f, float by) { if (put == sums.Count) { sums.Add(new float[Globe.N]); names.Add(name); } float[] s = sums[put++]; for (int i = 0; i < Globe.N; i++) s[i] += f[i] * by; }
            void Square(string name, float[] f) { if (put == sums.Count) { sums.Add(new float[Globe.N]); names.Add(name); } float[] s = sums[put++]; for (int i = 0; i < Globe.N; i++) s[i] += f[i] * f[i]; }
            var suns = new StringBuilder(); var lowsLog = new StringBuilder("look,lat,lon,bornlat,bornlon,size,want,grown,age,turns,contrast,moist,heat,fed\n");
            var grey = new float[Globe.N]; var full = new float[Globe.N];
            double lows = 0.0;
            bool write = plan.Number("looks", 1f) > 0f;
            using (var file = write ? File.Create(Path.Combine(into, "looks.u8")) : null)
                for (int n = 1; n <= steps; n++)
                {
                    map.Followed(1, 1);
                    if (n % every != 0) continue;
                    looked++; put = 0; lows += air.LowCount;
                    using (ConditionsView view = map.SatTold())
                    {
                        Condition[] told = view.New.Cells;
                        for (int i = 0; i < Globe.N; i++) { grey[i] = told[i].Low > 0.5f && told[i].Layered > 0.5f || told[i].Low > 0.875f ? 1f : 0f; full[i] = air.Damp[i] * air.Thins[i] / AirModel.Full(air.Ts[i]); }
                    }
                    foreach (KeyValuePair<string, float[]> f in new Dictionary<string, float[]> { { "low", air.Cover }, { "high", air.HighCover }, { "grey", grey }, { "steady", air.Steady }, { "showers", air.Showers }, { "thunder", air.Thunder }, { "drizzle", air.Drizzle }, { "fog", air.Fog },
                        { "topfull", air.TopFull }, { "full", full }, { "damp", air.Damp }, { "warm", air.Warm }, { "ts", air.Ts }, { "highdamp", air.HighDampF }, { "highwarm", air.HighWarmF }, { "rises", air.Rises }, { "breaks", air.Breaks }, { "lift", air.Lift }, { "sinks", air.Sinks }, { "layer", air.Layer },
                        { "soil", air.Soil }, { "mixed", air.Mixed }, { "conv", air.Conv }, { "steerE", SteerF(air, 0) }, { "steerN", SteerF(air, 1) }, { "groundE", air.GroundE }, { "groundN", air.GroundN }, { "cloudE", air.CloudE }, { "cloudN", air.CloudN }, { "carryE", air.CarryE }, { "carryN", air.CarryN }, { "chill", air.Chill }, { "under", air.Under } })
                        Sum(f.Key, f.Value, 1f);
                    Square("low2", air.Cover); Square("high2", air.HighCover); Square("damp2", air.Damp); Square("topfull2", air.TopFull); Square("groundE2", air.GroundE); Square("groundN2", air.GroundN); Square("carryE2", air.CarryE); Square("carryN2", air.CarryN); Square("warm2", air.Warm); Square("conv2", air.Conv);
                    Vector3 sun = map._sky.At(air.Clock);
                    for (int k = 0; k < air.LowCount; k++) { ref Low low = ref air.Lows[k]; Globe.Place(low.At, 512, 256, out float lx, out float ly); Globe.Place(low.Born, 512, 256, out float bx, out float by2); lowsLog.Append(looked).Append(',').Append(string.Join(",", new[] { 90f - (ly + 0.5f) * 180f / 256f, (lx + 0.5f) * 360f / 512f - 180f, 90f - (by2 + 0.5f) * 180f / 256f, (bx + 0.5f) * 360f / 512f - 180f, low.Size, low.Want, low.Grown, low.Age / air.Crossing, low.Turns, low.Contrast, low.Moist, low.Heat, low.Fed }.Select(v => v.ToString("0.###", c)))).Append('\n'); }
                    suns.Append(((Math.Atan2(sun.Z, sun.X) / (2.0 * Math.PI) + 0.5) * 256.0 - 0.5).ToString("0.###", c)).Append('\n');
                    if (!write) continue;
                    var bytes = new byte[256 * 128];
                    float[][] of = { air.Cover, air.HighCover, grey, air.Steady, air.Thunder, air.TopFull, air.Damp, air.Showers }; float[] by = { 1f, 1f, 1f, 1f, 25f, 0.8f, 1f / 25f, 4f };
                    for (int k = 0; k < of.Length; k++)
                    {
                        float[] f = of[k];
                        for (int y = 0; y < 128; y++)
                            for (int x = 0; x < 256; x++)
                            {
                                int i = 2 * x + 2 * y * Globe.W; float v = 0.25f * (f[i] + f[i + 1] + f[i + Globe.W] + f[i + Globe.W + 1]) * by[k];
                                bytes[x + y * 256] = (byte)(255f * AirModel.Sat(v) + 0.5f);
                            }
                        file.Write(bytes, 0, bytes.Length);
                    }
                }

            // the ground, as the model has it
            int moments = sums.Count;
            foreach (KeyValuePair<string, float[]> f in new Dictionary<string, float[]> { { "g.height", air.Land.Height }, { "g.region", air.Region }, { "g.water", air.AirWater }, { "g.heats", air.AirHeats }, { "g.arid", air.Arid }, { "g.drag", air.Drag }, { "g.crags", air.Crags }, { "g.colder", air.Colder }, { "g.mass", air.Mass }, { "g.clime", air.Clime }, { "g.bright", air.Land.Bright }, { "g.frozen", air.Land.Frozen }, { "g.water0", air.Land.Water }, { "g.riseE", air.RiseE }, { "g.riseN", air.RiseN } })
            { names.Add(f.Key); sums.Add(f.Value); }
            float per = (float)(air.Crossing / (steps * (double)air.Dt));       // the budget's terms: g/kg a crossing
            if (air.Spent != null) for (int k = 0; k < air.Spent.Length; k++) { names.Add("b." + AirModel.SpentNames[k]); var s = new float[Globe.N]; for (int i = 0; i < Globe.N; i++) s[i] = air.Spent[k][i] * per; sums.Add(s); }
            using (var file = File.Create(Path.Combine(into, "means.f32")))
                for (int k = 0; k < sums.Count; k++)
                {
                    var f = (float[])sums[k].Clone(); if (k < moments) for (int i = 0; i < Globe.N; i++) f[i] /= Math.Max(looked, 1);
                    var bytes = new byte[Globe.N * 4]; System.Buffer.BlockCopy(f, 0, bytes, 0, bytes.Length); file.Write(bytes, 0, bytes.Length);
                }
            File.WriteAllLines(Path.Combine(into, "names.txt"), names);
            File.WriteAllText(Path.Combine(into, "suns.txt"), suns.ToString()); File.WriteAllText(Path.Combine(into, "lows.csv"), lowsLog.ToString());
            if (air.Spent != null)
            {
                var csv = new StringBuilder("term,belt,hour,gkg_per_crossing\n");
                for (int k = 0; k < AirModel.SpentNames.Length; k++) for (int b = 0; b < 36; b++) for (int h = 0; h < 24; h++)
                    csv.Append(AirModel.SpentNames[k]).Append(',').Append((87.5 - 5.0 * b).ToString(c)).Append(',').Append(h).Append(',').Append((air.SpentHour[k, b, h] / Math.Max(air.SpentArea[b, h], 1e-9) * air.Crossing / air.Dt).ToString("0.#####", c)).Append('\n');
                File.WriteAllText(Path.Combine(into, "spent-hours.csv"), csv.ToString());
                csv = new StringBuilder("term,lat,fullness_per_crossing\n");
                for (int k = 0; k < AirModel.HighNames.Length; k++) for (int y = 0; y < Globe.CH; y++)
                {
                    double row = 0.0; for (int x = 0; x < Globe.CW; x++) row += air.SpentHigh[k][x + y * Globe.CW];
                    csv.Append(AirModel.HighNames[k]).Append(',').Append((Globe.CLat[y] * 180.0 / Math.PI).ToString("0.##", c)).Append(',').Append((row / Globe.CW * per).ToString("0.#####", c)).Append('\n');
                }
                File.WriteAllText(Path.Combine(into, "spent-high.csv"), csv.ToString());
            }
            string said = "looks " + looked + "\nlows " + (lows / looked).ToString("0.0", c) + "\nborn " + air.BornSoFar + "\nsettled s " + settled.ToString("0", c) + "\nall s " + watch.Elapsed.TotalSeconds.ToString("0", c) + "\nsteps " + steps + "\nms " + string.Join(" ", air.Ms.Select(v => (v / air.Steps).ToString("0.00", c))) + "\n";
            File.WriteAllText(Path.Combine(into, "say.txt"), said);
            return said;
        }
    }
}
