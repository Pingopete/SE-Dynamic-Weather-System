using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;

// Our own sky beside the game's, planet by planet (tools\air-check.ps1). Ours is the plugin's real drawing (Sky.Picture,
// with the light of the picture written out as it is); the game's is worked out in AirStock.cs. Both go through the game's
// own exposure and tone curve, each settling on its own picture, as the game's would.
namespace WsAir
{
    public static class AirCheck
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        static Assembly _plugin;
        static Type _sky;

        static void Set(string type, string field, object value)
        {
            FieldInfo f = _plugin.GetType("WeatherSurfaces." + type).GetField(field, All);
            if (f == null) throw new Exception("no " + type + "." + field);
            f.SetValue(null, value == null ? null : f.FieldType == typeof(float) ? Convert.ToSingle(value, CultureInfo.InvariantCulture) : f.FieldType == typeof(bool) ? (object)(Convert.ToSingle(value, CultureInfo.InvariantCulture) > 0.5f) : value);
        }

        public static float[] Numbers(Air p)
        {
            return new float[] { (float)p.Rayleigh.X, (float)p.Rayleigh.Y, (float)p.Rayleigh.Z, (float)p.Mie, (float)p.MieColor.X, (float)p.MieColor.Y, (float)p.MieColor.Z, (float)p.RayleighHeight, (float)p.RayleighHeightSpace,
                (float)p.Transition, (float)p.MieHeight, (float)p.MieG, (float)p.Intensity, (float)p.Fog, (float)p.Sea, (float)p.Top, (float)p.Scale, (float)p.Sun.X, (float)p.Sun.Y, (float)p.Sun.Z };
        }

        public class Asked
        {
            public string PluginDll, SettingsFile, Out, Planets = "", Views = "day,low,dusk,orbit", Tune = "", Name = "air";
            public string[] Roots;
            public int Rows = 6;
            public double Size;             // kilometres of radius every planet is drawn at (0: 60, the size our air was made on; -1: its own, as the game's worlds have it)
            public bool NoStock;
        }

        public static string Said = "";

        // (On a thread with a deep stack: the plugin builds its shaders on such threads of its own, and nothing here is left to chance.)
        public static void Run(Asked a)
        {
            Exception bad = null;
            var t = new Thread(() =>
            {
                Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
                try { Said = Go(a); } catch (Exception ex) { bad = ex; }
            }, 256 * 1024 * 1024);
            t.Start();
            t.Join();
            if (bad != null) Said = "FAILED: " + bad;
        }

        // The radius of each planet in the game's own worlds, kilometres; and of the Workshop's where the owner's worlds have them.
        static double SizeOf(string planet)
        {
            switch (planet)
            {
                case "Europa": case "Titan": return 9.5;
                case "Triton": return 40.1;
                case "Pertam": return 30.0;
                case "Satreus": return 120.0;
                default: return 60.0;
            }
        }

        // (The heights of the views go with the planet's size: the game's own sky does, so its half of a pair is the same at any size.)
        static View Look(string name, int w, int h, double radius)
        {
            View v = Look(name, w, h);
            v.Height *= radius / v.Radius;
            v.Radius = radius;
            return v;
        }

        static View Look(string name, int w, int h)
        {
            var v = new View { W = w, H = h, Height = 150, Pitch = 20, SunUp = 45, SunAside = 100 };
            if (name == "day") return v;
            if (name == "sunward") { v.SunUp = 30; v.SunAside = 15; return v; }
            if (name == "low") { v.SunUp = 4; v.SunAside = 25; return v; }
            if (name == "dusk") { v.SunUp = -2; v.SunAside = 10; return v; }
            if (name == "away") { v.SunUp = 4; v.SunAside = 150; return v; }
            if (name == "orbit") { v.Height = 90000; v.Pitch = -90; v.SunUp = 35; v.SunAside = 60; return v; }
            if (name == "limb") { v.Height = 12000; v.Pitch = -25; v.SunUp = 35; v.SunAside = 60; return v; }
            if (Cloudy(name) > 0) return v;
            throw new Exception("no view " + name);
        }

        // The views with cloud in them, which only ours are drawn of: the made-up storm from the side, the same with the sun
        // nearly down, and from the ground under it (places 5 and 7 of Sky.Picture).
        static int Cloudy(string name) { return name == "storm" || name == "stormlow" ? 5 : name == "under" || name == "underlow" ? 7 : 0; }

        // Our picture is 960 by 540; each place of the sheet is the mean of so many of its pixels each way.
        static float[] Smaller(byte[] raw, int w, int h, bool[] ground)
        {
            const int wide = 960, tall = 540;
            int by = wide / w;
            var light = new float[wide * tall * 3];
            Buffer.BlockCopy(raw, 0, light, 0, light.Length * 4);
            var got = new float[w * h * 3];
            const double units = 50.0 / Math.PI / 0.8;                // (a picture outside the game is lit by a sun that reads 0.8; the game's reads 50 over pi)
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int solid = 0;
                    for (int k = 0; k < by * by; k++)
                    {
                        int n = (x * by + k % by) + (y * by + k / by) * wide;
                        for (int c = 0; c < 3; c++) got[(x + y * w) * 3 + c] += (float)(light[n * 3 + c] * units / (by * by));
                        solid += raw[light.Length * 4 + n];
                    }
                    ground[x + y * w] = solid * 2 >= by * by;
                }
            return got;
        }

        // The mean light of a patch of the picture, as a colour whose brightest is 1 and how bright that is.
        static string Patch(float[] rgb, bool[] ground, int w, int h, double y0, double y1, bool sky)
        {
            double r = 0, g = 0, b = 0, n = 0;
            for (int y = (int)(y0 * h); y < (int)(y1 * h); y++)
                for (int x = w / 4; x < w * 3 / 4; x++)
                {
                    int o = x + y * w;
                    if (ground[o] == sky) continue;
                    r += rgb[o * 3]; g += rgb[o * 3 + 1]; b += rgb[o * 3 + 2]; n++;
                }
            if (n == 0) return "-";
            r /= n; g /= n; b /= n;
            double most = Math.Max(Math.Max(r, g), Math.Max(b, 1e-9));
            return string.Format(CultureInfo.InvariantCulture, "{0:0.00} {1:0.00} {2:0.00} x{3:0.000}", r / most, g / most, b / most, most);
        }

        static float[] Ours(Asked a, string view, View v, bool[] ground, object cells, MethodInfo picture, string path)
        {
            int cloudy = Cloudy(view);
            Set("Sky", "TestSunUp", cloudy > 0 ? -999 : v.SunUp); Set("Sky", "TestSunAside", v.SunAside); Set("Sky", "TestPitch", cloudy > 0 ? -999 : v.Pitch); Set("Sky", "TestHeight", cloudy > 0 ? 0 : v.Height);
            Set("Sky", "TestTerrain", cloudy > 0 ? 0 : 1); Set("Sky", "TestDusk", view.EndsWith("low") && cloudy > 0 ? 1 : 0);
            string said = (string)picture.Invoke(null, new object[] { cells, path, cloudy > 0 ? cloudy : 8 });
            if (!said.StartsWith("ok")) throw new Exception(said);
            byte[] raw = File.ReadAllBytes(Path.ChangeExtension(path, ".raw"));
            File.Delete(Path.ChangeExtension(path, ".raw")); File.Delete(path);
            return Smaller(raw, v.W, v.H, ground);
        }

        // What the plugin made of the planet's settings: every number its shaders are handed, and what they were worked out from.
        static string Figures()
        {
            var sb = new StringBuilder();
            object air = _plugin.GetType("WeatherSurfaces.PlanetAir").GetMethod("MadeUp", All).Invoke(null, null);
            float amount = (float)_plugin.GetType("WeatherSurfaces.WeatherState").GetField("PlanetSky", All).GetValue(null);
            object tint = _plugin.GetType("WeatherSurfaces.AirTint").GetMethod("For", All).Invoke(null, new object[] { air, amount });
            foreach (object of in new[] { air, tint })
            {
                sb.Append("  ");
                if (of == air)
                    sb.AppendLine(air.GetType().GetMethod("Says", All).Invoke(air, null) + ", dusty " + ((float)air.GetType().GetProperty("Dusty").GetValue(air, null)).ToString("0.00") + ", " + ((float)air.GetType().GetMethod("AirHeight", All).Invoke(air, new object[] { 60000f })).ToString("0") + " m deep on a planet of 60 km").Append("  ");
                foreach (FieldInfo f in of.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
                {
                    object v = f.GetValue(of);
                    if (v is float) sb.Append(" " + f.Name + " " + ((float)v).ToString("0.####"));
                    else if (f.FieldType.Name == "Vector3")
                        sb.Append(string.Format(CultureInfo.InvariantCulture, " {0} ({1:0.####} {2:0.####} {3:0.####})", f.Name, f.FieldType.GetField("X").GetValue(v), f.FieldType.GetField("Y").GetValue(v), f.FieldType.GetField("Z").GetValue(v)));
                }
                if (of == air) sb.AppendLine();
            }
            return sb.ToString();
        }

        // Every figure the shaders are handed for the sky that is set (Sky.AirConstants), with so much of it asked for and the camera in air so dense.
        static float[] Handed(object air, float amount, float density)
        {
            Type constants = _sky.GetNestedType("Constants", All);
            object tint = _plugin.GetType("WeatherSurfaces.AirTint").GetMethod("For", All).Invoke(null, new object[] { air, amount });
            var with = new object[] { tint, density, Activator.CreateInstance(constants) };
            _sky.GetMethod("AirConstants", All).Invoke(null, with);
            var got = new List<float> { (float)tint.GetType().GetField("Depth").GetValue(tint) };
            foreach (FieldInfo f in constants.GetFields(All).Where(f => f.Name.StartsWith("Air") && f.Name != "Airy" && f.Name != "AirCells").OrderBy(f => f.MetadataToken))
                foreach (string part in new[] { "X", "Y", "Z", "W" })
                    got.Add((float)f.FieldType.GetField(part).GetValue(f.GetValue(with[2])));
            return got.ToArray();
        }

        // Without any picture: that the game's own Earth-like planet gives exactly the figures our air was made with, that any
        // planet does with none of its sky asked for, and that settings no author would write (nothing, less than nothing, no
        // number at all, far too much) still give figures that can be drawn with.
        static string Guards(List<Air> all)
        {
            Type made = _plugin.GetType("WeatherSurfaces.PlanetAir");
            MethodInfo madeUp = made.GetMethod("MadeUp", All);
            float[] stock = Handed(made.GetField("Stock", All).GetValue(null), 1f, 1f);
            var wrong = new List<string>();
            Func<float[], float[], bool> same = (x, y) => x.SequenceEqual(y);
            foreach (Air p in all)
            {
                Set("PlanetAir", "Test", Numbers(p));
                object air = madeUp.Invoke(null, null);
                if (!same(Handed(air, 0f, 1f), stock)) wrong.Add(p.Name + " with none of its sky is not the stock planet's air");
                if (p.Name == "EarthLike" && p.From == "" && !same(Handed(air, 1f, 1f), stock)) wrong.Add("the game's Earth-like planet is not the one our air is made for: its definition has changed");
                foreach (float density in new[] { 0f, 0.5f, 1f, 2.5f })
                    foreach (float amount in new[] { 0.5f, 1f, 2f })
                        if (Bad(Handed(air, amount, density)) != null) wrong.Add(p.Name + " at " + amount + " in air " + density + ": " + Bad(Handed(air, amount, density)));
            }

            float[] wild = { 0f, -1f, float.NaN, float.PositiveInfinity, float.NegativeInfinity, 1e-30f, 1e-5f, 0.01f, 1f, 50f, 5000f, 1e8f, 1e30f };
            var any = new Random(7);
            const int tries = 20000;
            for (int n = 0; n < tries; n++)
            {
                float[] t = Numbers(all[any.Next(all.Count)]);
                int changed = n < 20 * wild.Length ? 1 : any.Next(1, 21);
                for (int k = 0; k < changed; k++)
                    t[changed == 1 && n < 20 * wild.Length ? n / wild.Length : any.Next(20)] = changed == 1 && n < 20 * wild.Length ? wild[n % wild.Length] : wild[any.Next(wild.Length)];
                Set("PlanetAir", "Test", t);
                object air = madeUp.Invoke(null, null);
                string said = (string)made.GetMethod("Says", All).Invoke(air, null);
                float amount = (float)any.NextDouble() * 2f, density = (float)any.NextDouble() * 3f;
                string bad = said.Contains("NaN") || said.Contains("Infinity") || said.Contains("∞") ? "it says: " + said : Bad(Handed(air, amount, density));
                if (bad != null) wrong.Add("numbers " + string.Join(" ", t.Select(x => x.ToString(CultureInfo.InvariantCulture))) + " at " + amount + ": " + bad);
                if (wrong.Count > 5) break;
            }

            // (And a shell of air of any size, round a planet whose settings are all nothing.)
            ConstructorInfo from = made.GetConstructors(All).First(c => c.GetParameters().Length == 2);
            foreach (float shell in wild)
            {
                string bad = Bad(Handed(from.Invoke(new object[] { Activator.CreateInstance(from.GetParameters()[0].ParameterType), shell }), 1f, 1f));
                if (bad != null) wrong.Add("a shell of " + shell + ": " + bad);
            }

            Set("PlanetAir", "Test", null);
            return wrong.Count == 0 ? "AIR CHECK PASSED: " + all.Count + " planets; the stock one exact, each with none of its sky exactly the stock one's, and " + tries + " skies of wild numbers all fit to draw with"
                : "AIR CHECK FAILED: " + string.Join("; ", wrong.Take(6));
        }

        // Numbers all of them, none past all sense, and nothing that is taken out of light under nothing (the first twelve after the depth). Null, or the one that is not.
        static string Bad(float[] got)
        {
            for (int n = 0; n < got.Length; n++)
                if (float.IsNaN(got[n]) || Math.Abs(got[n]) > 1e6f || n > 0 && n <= 12 && got[n] < 0f || n == 0 && (got[n] < 0.1f || got[n] > 4f))
                    return (n == 0 ? "the depth" : "constant " + (n - 1) / 4 + " part " + (n - 1) % 4) + " is " + got[n].ToString(CultureInfo.InvariantCulture);
            return null;
        }

        static string Go(Asked a)
        {
            var sb = new StringBuilder();
            _plugin = Assembly.Load(File.ReadAllBytes(a.PluginDll));
            _sky = _plugin.GetType("WeatherSurfaces.Sky");
            MethodInfo apply = _plugin.GetType("WeatherSurfaces.Settings").GetMethod("Apply", All);
            foreach (string line in File.ReadAllLines(a.SettingsFile))
            {
                int at = line.IndexOf('=');
                if (at > 0) apply.Invoke(null, new object[] { line.Substring(0, at).Trim(), line.Substring(at + 1).Trim() });
            }
            foreach (string pair in a.Tune.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] two = pair.Split('='); string name = two[0].Trim(), type = "WeatherState";
                int dot = name.IndexOf('.');
                if (dot > 0) { type = name.Substring(0, dot); name = name.Substring(dot + 1); }
                Set(type, name, two[1]);
            }
            Set("Sky", "TestHardware", 1); Set("Sky", "TestFarCover", 0); Set("Sky", "TestTerrain", 1); Set("Sky", "TestLens", 1.0001); Set("Sky", "TestGain", 1); Set("Sky", "TestRaw", 1);
            object cells = _plugin.GetType("WeatherSurfaces.WeatherMap").GetMethod("SelfCheck", All).Invoke(null, new object[] { 60, "" });
            MethodInfo picture = _sky.GetMethod("Picture", All);

            var all = new List<Air>();
            foreach (string root in a.Roots) if (Directory.Exists(root)) all.AddRange(Air.Read(root));
            all = all.Where(p => p.Has).GroupBy(p => p.Rayleigh + "|" + p.MieColor + p.RayleighHeight + "|" + p.Intensity + "|" + p.Sea + "|" + p.Sun).Select(g => g.First()).ToList();
            sb.AppendLine(Guards(all));
            if (a.Views.Trim() == "") return sb.ToString();
            string[] want = a.Planets.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            // ("Mars": every planet of that name; "Mars@": the game's own; "Mars@2794826879": that Workshop item's.)
            if (want.Length > 0) all = all.Where(p => want.Any(n => string.Equals(n.Trim(), n.Contains("@") ? p.Name + "@" + p.From : p.Name, StringComparison.OrdinalIgnoreCase))).ToList();

            string[] views = a.Views.Split(',');
            const int W = 320, H = 180;
            int cell = a.NoStock || views.All(n => Cloudy(n.Trim()) > 0) ? W : W * 2 + 4;
            for (int from = 0; from < all.Count; from += a.Rows)
            {
                List<Air> part = all.Skip(from).Take(a.Rows).ToList();
                var sheet = new Sheet(cell * views.Length, part.Count * (H + 18));
                for (int k = 0; k < part.Count; k++)
                {
                    Air p = part[k];
                    int top = k * (H + 18);
                    double size = a.Size < 0 ? SizeOf(p.Name) : a.Size > 0 ? a.Size : 60.0;
                    sheet.Say(p.Name + (p.From != "" ? " (" + p.From + ")" : "") + (a.Size != 0 ? " " + size + " km" : ""), 4, top, 9);
                    sb.AppendLine(p.Name + " " + p.From + " " + size + " km");
                    Set("PlanetAir", "Test", Numbers(p));
                    Set("Sky", "TestRadius", size * 1000.0);
                    sb.AppendLine(Figures());
                    for (int v = 0; v < views.Length; v++)
                    {
                        View w = Look(views[v].Trim(), W, H, size * 1000.0);
                        bool alone = a.NoStock || Cloudy(views[v].Trim()) > 0;
                        bool[] groundA = new bool[W * H], groundB = new bool[W * H];
                        float[] ours = Ours(a, views[v].Trim(), w, groundA, cells, picture, Path.Combine(a.Out, a.Name + "-one.png"));
                        double eOurs = Eye.Exposure(ours, groundA, W, H);
                        int x = v * cell;
                        string said = "  " + views[v].PadRight(8) + " ours: high " + Patch(ours, groundA, W, H, 0, 0.25, true) + " | low " + Patch(ours, groundA, W, H, 0.6, 1, true) + " | ground " + Patch(ours, groundA, W, H, 0.5, 1, false) + " exp " + eOurs.ToString("0.0");
                        if (!alone)
                        {
                            float[] stock = new Stock(p, 1 + w.Height / w.Radius, w.Radius).Draw(w, p.Sun, groundB);
                            double eStock = Eye.Exposure(stock, groundB, W, H);
                            sheet.Put(Eye.Seen(stock, eStock), W, H, x, top + 18);
                            sheet.Say("stock " + views[v] + " " + eStock.ToString("0.0"), x + 200, top, 8);
                            said += "\r\n           stock: high " + Patch(stock, groundB, W, H, 0, 0.25, true) + " | low " + Patch(stock, groundB, W, H, 0.6, 1, true) + " | ground " + Patch(stock, groundB, W, H, 0.5, 1, false) + " exp " + eStock.ToString("0.0");
                            x += W;
                        }
                        sheet.Put(Eye.Seen(ours, eOurs), W, H, x, top + 18);
                        sheet.Say("ours " + views[v] + " " + eOurs.ToString("0.0"), x + (alone ? 200 : 8), top, 8);
                        sb.AppendLine(said);
                    }
                }
                string file = Path.Combine(a.Out, a.Name + "-" + from / a.Rows + ".png");
                sheet.Save(file);
                sb.AppendLine("sheet: " + file);
            }
            // (Every shader drawn with has to have been built along with the plugin: one that is not is built in the game while the player waits.)
            Type bin = _plugin.GetType("WeatherSurfaces.ShaderBin");
            sb.AppendLine("shaders: " + bin.GetField("_read", All).GetValue(null) + " read ready made, " + bin.GetField("_built", All).GetValue(null) + " had to be built");
            return sb.ToString();
        }
    }
}
