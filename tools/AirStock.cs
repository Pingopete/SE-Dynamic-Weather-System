using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Xml;

// The game's own sky, worked out on the processor from a planet definition's numbers, line for line as
// Content/Shaders/Transparent/Atmosphere does it (AtmosphereCommon.hlsli, AtmospherePrecompute.hlsl) with the
// constants MyAtmosphereRenderer.FillAtmosphereConstants hands it. And the game's own eye: its histogram exposure
// and tone curve (Content/Shaders/Postprocess), so that two pictures can be put side by side as the game would show them.
namespace WsAir
{
    public struct V3
    {
        public double X, Y, Z;
        public V3(double x, double y, double z) { X = x; Y = y; Z = z; }
        public static V3 operator +(V3 a, V3 b) { return new V3(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
        public static V3 operator -(V3 a, V3 b) { return new V3(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
        public static V3 operator *(V3 a, double b) { return new V3(a.X * b, a.Y * b, a.Z * b); }
        public static V3 operator *(V3 a, V3 b) { return new V3(a.X * b.X, a.Y * b.Y, a.Z * b.Z); }
        public static V3 operator /(V3 a, V3 b) { return new V3(a.X / b.X, a.Y / b.Y, a.Z / b.Z); }
        public double Dot(V3 b) { return X * b.X + Y * b.Y + Z * b.Z; }
        public V3 Cross(V3 b) { return new V3(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X); }
        public double Len() { return Math.Sqrt(Dot(this)); }
        public V3 Unit() { double l = Len(); return this * (1.0 / l); }
        public V3 Exp() { return new V3(Math.Exp(X), Math.Exp(Y), Math.Exp(Z)); }
        public override string ToString() { return string.Format(CultureInfo.InvariantCulture, "{0:0.0000} {1:0.0000} {2:0.0000}", X, Y, Z); }
    }

    public class Air
    {
        public string Name, Source, From = "";       // (From: the Workshop item it is of; nothing for the game's own)
        public V3 Rayleigh, MieColor, Sun;
        public double Mie, RayleighHeight, RayleighHeightSpace, Transition, MieHeight, MieG, Intensity, Fog, Sea, Top, Scale;
        public bool Has, Own;

        static double Num(XmlNode a, string tag, double none)
        {
            XmlNode n = a.SelectSingleNode(tag);
            double v;
            return n != null && double.TryParse(n.InnerText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : none;
        }

        static V3 Vec(XmlNode a, string tag, V3 none)
        {
            XmlNode n = a.SelectSingleNode(tag);
            if (n == null) return none;
            return new V3(Num(n, "X", 0), Num(n, "Y", 0), Num(n, "Z", 0));
        }

        static double Linear(double s) { return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }

        // Every planet with air in the planet files under a folder. Fields a definition leaves out are nought in the game's structure (it is not filled from Defaults).
        public static List<Air> Read(string root)
        {
            var all = new List<Air>();
            foreach (string f in Directory.GetFiles(root, "*.sbc", SearchOption.AllDirectories))
            {
                string text;
                try { text = File.ReadAllText(f); } catch { continue; }
                if (text.IndexOf("PlanetGeneratorDefinition", StringComparison.Ordinal) < 0) continue;
                var x = new XmlDocument();
                x.XmlResolver = null;
                try { x.LoadXml(text.TrimStart('\uFEFF')); } catch { continue; }
                foreach (XmlNode d in x.SelectNodes("//*[HasAtmosphere]"))
                {
                    XmlNode id = d.SelectSingleNode("Id/SubtypeId");
                    var p = new Air { Name = id != null ? id.InnerText.Trim() : "?", Source = f, Has = d.SelectSingleNode("HasAtmosphere").InnerText.Trim() == "true" };
                    XmlNode a = d.SelectSingleNode("AtmosphereSettings");
                    if (a == null) p.Defaults();
                    else
                    {
                        p.Own = true;
                        p.Rayleigh = Vec(a, "RayleighScattering", new V3());
                        p.Mie = Num(a, "MieScattering", 0);
                        p.MieColor = Vec(a, "MieColorScattering", new V3());
                        p.RayleighHeight = Num(a, "RayleighHeight", 0);
                        p.RayleighHeightSpace = Num(a, "RayleighHeightSpace", 0);
                        p.Transition = Num(a, "RayleighTransitionModifier", 0);
                        p.MieHeight = Num(a, "MieHeight", 0);
                        p.MieG = Num(a, "MieG", 0);
                        p.Intensity = Num(a, "Intensity", 0);
                        p.Fog = Num(a, "FogIntensity", 0);
                        p.Sea = Num(a, "SeaLevelModifier", 0);
                        p.Top = Num(a, "AtmosphereTopModifier", 0);
                        p.Scale = Num(a, "Scale", 0);
                        V3 s = Vec(a, "SunColor", new V3(1, 1, 1));
                        p.Sun = new V3(Linear(s.X), Linear(s.Y), Linear(s.Z));
                    }
                    int item = f.IndexOf("244850", StringComparison.Ordinal);
                    if (item > 0) p.From = f.Substring(item + 7).Split('\\', '/')[0];
                    p.Guard();
                    all.Add(p);
                }
            }
            return all;
        }

        // MyAtmosphereSettings.Defaults()
        void Defaults()
        {
            Rayleigh = new V3(20, 7.5, 10); Mie = 50; MieColor = new V3(50, 50, 50); RayleighHeight = 10; RayleighHeightSpace = 10; Transition = 1;
            MieHeight = 50; MieG = 0.9998; Intensity = 1; Fog = 0; Sea = 1; Top = 1; Scale = 0.5; Sun = new V3(1, 1, 1);
        }

        // MyAtmosphereRenderer.UpdateSettings
        void Guard()
        {
            if (MieColor.X == 0) MieColor = new V3(Mie, Mie, Mie);
            if (Intensity == 0) Intensity = 1;
            if (Top == 0) Top = 1;
            if (Sea == 0) Sea = 1;
            if (RayleighHeightSpace == 0) RayleighHeightSpace = RayleighHeight;
            if (Transition == 0) Transition = 1;
        }
    }

    // A camera over a planet: up is the place's own up. Sun: how high it stands and how far round to the right of straight ahead.
    public class View
    {
        public int W = 480, H = 270;
        public double Radius = 60000, Height = 150, Pitch = 18, LensY = 0.675, SunUp = 45, SunAside = 90, Albedo = 0.2;
        public V3 Ground = new V3(0.5, 0.46, 0.38);
        public double SunLight = 50.0;                  // SunIntensity times SunDiffuseFactor (Environment.sbc)
        public V3 Sun()
        {
            double u = SunUp * Math.PI / 180, a = SunAside * Math.PI / 180;
            return new V3(Math.Cos(u) * Math.Sin(a), Math.Sin(u), Math.Cos(u) * Math.Cos(a));      // x right, y up, z ahead (level)
        }
        public V3 Dir(double x, double y)
        {
            double p = Pitch * Math.PI / 180, lensX = LensY * W / H;
            V3 fwd = new V3(0, Math.Sin(p), Math.Cos(p)), up = new V3(0, Math.Cos(p), -Math.Sin(p)), right = new V3(1, 0, 0);
            return (right * ((x + 0.5) / W * 2 - 1) * lensX + up * ((1 - (y + 0.5) / H * 2) * LensY) + fwd).Unit();
        }
    }

    public class Stock
    {
        const double PlanetRadius = 6360000;
        public int Steps = 4;
        public double Multiplier = 17;                  // PlanetProperties.AtmosphereIntensityMultiplier (Environment.sbc)
        V3 _betaR, _betaM;
        double _hr, _hm, _asf, _top, _ground, _g, _intensity, _fog, _scale;
        double[,] _lutR = new double[512, 128], _lutM = new double[512, 128];
        public double HeightNow { get { return _hr; } }

        // As FillAtmosphereConstants has them, for a camera so many planet radii from the middle.
        public Stock(Air a, double away, double radius)
        {
            double times = a.Scale > 1 ? 1 + a.Scale : 1.75;
            double top = PlanetRadius * times;
            _asf = (times - 1) / 0.5;
            double n = top * a.Top * a.Transition / PlanetRadius, amount = away > n ? (away > 2 * n ? 1 : (away - n) / n) : 0;
            double x = a.RayleighHeight + (a.RayleighHeightSpace - a.RayleighHeight) * amount;
            _hr = 8000 * x; _hm = 1200 * a.MieHeight;
            _top = top * a.Top; _ground = PlanetRadius * 1.01 * a.Sea;
            _betaR = new V3(5.8e-6, 13.5e-6, 33.1e-6) / a.Rayleigh; _betaM = new V3(2e-5, 2e-5, 2e-5) / a.MieColor;
            _g = a.MieG; _intensity = a.Intensity * Multiplier; _fog = a.Fog;
            _scale = radius / PlanetRadius;
            Parallel.For(0, 512, i =>
            {
                for (int j = 0; j < 128; j++)
                {
                    double r, m;
                    Precompute(i / 511.0, j / 127.0, out r, out m);
                    _lutR[i, j] = r; _lutM[i, j] = m;
                }
            });
        }

        void Precompute(double u, double v, out double outR, out double outM)
        {
            double height = u * (_top - _ground) * _asf + _ground, Ra = _top, Rp = height;
            double cos = 2 * v - 1, sin = 1 - Math.Sqrt(cos * cos), p = Rp * cos, q = Rp * Rp - Ra * Ra, dist = p * p - q;
            double Rc = -p + Math.Sign(dist) * Math.Sqrt(Math.Abs(dist));
            double x2 = Rc * sin, y2 = Rc * cos + Rp, x1 = 0, y1 = height;
            double start = height - _ground, length = Math.Sqrt(x2 * x2 + (y2 - y1) * (y2 - y1));
            outR = outM = 0;
            if (length < 0.01) return;
            double dx = x2 / length, dy = (y2 - y1) / length;
            const int steps = 100;
            double sumR = Math.Exp(-start / _hr) * (length / steps), sumM = Math.Exp(-start / _hm) * (length / steps);
            for (int i = 1; i <= steps; i++)
            {
                double along = length / steps * i, px = x1 + dx * along, py = y1 + dy * along;
                double h = (Math.Sqrt(px * px + py * py) - _ground) / _asf;
                sumR += 2 * (length / steps) * Math.Exp(-h / _hr); sumM += 2 * (length / steps) * Math.Exp(-h / _hm);
            }
            outR = 0.5 * sumR; outM = 0.5 * sumM;
        }

        void Depths(double u, double v, out double r, out double m)
        {
            double x = u * 512 - 0.5, y = v * 128 - 0.5;
            x = Math.Max(0, Math.Min(511, x)); y = Math.Max(0, Math.Min(127, y));
            int i = Math.Min((int)x, 510), j = Math.Min((int)y, 126); double fx = x - i, fy = y - j;
            r = (_lutR[i, j] * (1 - fx) + _lutR[i + 1, j] * fx) * (1 - fy) + (_lutR[i, j + 1] * (1 - fx) + _lutR[i + 1, j + 1] * fx) * fy;
            m = (_lutM[i, j] * (1 - fx) + _lutM[i + 1, j] * fx) * (1 - fy) + (_lutM[i, j + 1] * (1 - fx) + _lutM[i + 1, j + 1] * fx) * fy;
        }

        static bool Meet(V3 o, V3 d, V3 c, double r, out double a, out double b)
        {
            o = o - c; double B = 2 * o.Dot(d), C = o.Dot(o) - r * r, D = B * B - 4 * C;
            if (D < 0) { a = b = -1; return false; }
            D = Math.Sqrt(D); a = (-B - D) / 2; b = (-B + D) / 2; return true;
        }

        V3 Through(V3 P1, V3 P2, V3 centre)
        {
            if ((P1 - P2).Len() < 1) return new V3(1, 1, 1);
            V3 rel = P1 - centre; double len = rel.Len();
            double u = (len - _ground) / _asf / (_top - _ground), v = 0.5 * rel.Unit().Dot((P2 - P1).Unit()) + 0.5, r, m;
            Depths(u, v, out r, out m);
            return (_betaR * -r + _betaM * (-0.9 * m)).Exp();
        }

        // The light the sky adds along a line, as the game's shader gives it. centre: the planet's middle from the camera, metres. solid: metres to what is solid (0: sky).
        public V3 Light(V3 V, V3 L, V3 centreMetres, double solid, double depth)
        {
            if (solid > 0 && depth < 1000) return new V3();
            V3 centre = centreMetres * (1 / _scale);
            double a, b;
            Meet(new V3(), V, centre, _top, out a, out b);
            double length = solid > 0 ? solid / _scale : 1e12;
            if (b <= 0) return new V3();
            double end = Math.Min(b, length) * 0.999, start = a > 0 ? a * 1.001 : 0;
            if (start > end) return new V3();
            double cos = V.Dot(L), g = _g, g2 = g * g;
            double phaseR = 0.75 + 0.75 * cos * cos, phaseM = 1.5 * (1 - g2) * (1 + cos * cos) / (2 + g2) / Math.Max(Math.Pow(Math.Abs(1 + g2 - 2 * g * cos), 1.5), 0.0001);
            double step = (end - start) / Steps, half = 0.5 * step;
            V3 sumR = new V3(), sumM = new V3(), prevR = new V3(), prevM = new V3(), gone = new V3();
            double prevDr = 0, prevDm = 0;
            for (int i = 0; i <= Steps; i++)
            {
                V3 P = V * (start + step * i);
                double la, lb;
                Meet(P, L, centre, _top, out la, out lb);
                if (lb < 0) continue;
                double h = Math.Max(((P - centre).Len() - _ground) / _asf, 0), dr = Math.Exp(-h / _hr), dm = Math.Exp(-h / _hm);
                if (i > 0) gone = gone + _betaR * ((dr + prevDr) * half) + _betaM * (0.9 * (dm + prevDm) * half);
                V3 t = Through(P, P + L * lb, centre) * (gone * -1).Exp();
                V3 inR = t * dr, inM = t * dm;
                if (i > 0) { sumR = sumR + (inR + prevR) * half; sumM = sumM + (inM + prevM) * half; }
                prevR = inR; prevM = inM; prevDr = dr; prevDm = dm;
            }
            V3 rayleigh = _betaR * sumR * (phaseR / (4 * Math.PI)), mie = _betaM * sumM * (phaseM / (4 * Math.PI));
            double boost = 1;
            if (solid > 0) { boost = Math.Max(0, Math.Min(1, (depth - 1000) / 1000)) * _fog; mie = new V3(); }
            return (rayleigh + mie) * (boost * _intensity);
        }

        // The whole picture: that light over ground lit by a white sun (the game's is), in the game's own units of light. solid: filled with whether a pixel is ground.
        public float[] Draw(View w, V3 sunColour, bool[] isGround)
        {
            var got = new float[w.W * w.H * 3];
            V3 sun = w.Sun(), centre = new V3(0, -(w.Radius + w.Height), 0), fwd = w.Dir(w.W / 2.0 - 0.5, w.H / 2.0 - 0.5);
            Parallel.For(0, w.H, y =>
            {
                for (int x = 0; x < w.W; x++)
                {
                    V3 d = w.Dir(x, y), c = new V3();
                    double a, b, solid = 0;
                    if (Meet(new V3(), d, centre, w.Radius, out a, out b) && a > 0) solid = a;
                    if (solid > 0)
                    {
                        V3 n = (d * solid - centre).Unit();
                        double lit = Math.Max(n.Dot(sun), 0) * w.SunLight / Math.PI;
                        c = w.Ground * sunColour * lit * 1.0 + w.Ground * (0.02 * w.SunLight / Math.PI);
                    }
                    c = c + Light(d, sun, centre, solid, solid * d.Dot(fwd));
                    int o = (x + y * w.W) * 3;
                    got[o] = (float)c.X; got[o + 1] = (float)c.Y; got[o + 2] = (float)c.Z;
                    if (isGround != null) isGround[x + y * w.W] = solid > 0;
                }
            });
            return got;
        }

        // The air straight overhead at a height of so many planet radii, as a share of light it takes: blue part (Rayleigh) and haze part (Mie), by colour.
        public void Overhead(double away, out V3 r, out V3 m)
        {
            double h0 = Math.Max(0, (away * PlanetRadius - _ground) / _asf);
            r = _betaR * (_hr * _asf * Math.Exp(-h0 / _hr)); m = _betaM * (_hm * _asf * Math.Exp(-h0 / _hm));
        }
    }

    // The game's eye adaptation (Postprocess/EyeAdaptation) and tone curve (Postprocess/Tonemapping/Filters.hlsli), settled, without bloom.
    public static class Eye
    {
        static double Lum(double r, double g, double b) { return 0.2126 * r + 0.7152 * g + 0.0722 * b; }

        // Log2 of the exposure the game would settle at for this picture. ground: which pixels have something solid in them (sky counts a quarter).
        public static double Exposure(float[] rgb, bool[] ground, int w, int h)
        {
            const double lowest = -6, highest = 6; const int bins = 64;
            var hist = new double[bins];
            for (int y = 0; y < h; y += 2)
                for (int x = 0; x < w; x += 2)
                {
                    int n = x + y * w;
                    double l = Lum(rgb[n * 3], rgb[n * 3 + 1], rgb[n * 3 + 2]), rel = (Math.Log(Math.Max(l, 1e-9), 2) - lowest) / (highest - lowest);
                    rel = Math.Max(0, Math.Min(1, rel));
                    double ux = Math.Abs((double)x / w - 0.5), uy = Math.Abs((double)y / h - 0.5), weight = 1 - (ux * ux + uy * uy);
                    weight = Math.Floor(weight * weight * 100) * (ground[n] ? 1.0 : 0.25);
                    hist[(int)(rel * (bins - 1))] += Math.Floor(weight);
                }
            double total = 0; foreach (double v in hist) total += v; total = Math.Max(total, 1);
            double minX = 0, minY = 0, maxX = 0, maxY = 0;
            for (int i = 0; i < bins; i++)
            {
                double share = hist[i] / total, lum = Math.Pow(2, (double)i / (bins - 1) * (highest - lowest) + lowest);
                double a = Math.Min(share, 0.25 - minY), b = Math.Min(share, 0.98 - maxY);
                minX += lum * a; minY += a; maxX += lum * b; maxY += b;
            }
            double mean = (maxX - minX) / Math.Max(maxY - Math.Max(minY, 0.0001), 1e-6);
            mean = Math.Max(Math.Pow(2, -5), Math.Min(Math.Pow(2, 5), mean));
            double key = 1.03 - 2 / (2 + Math.Log10(mean + 1)), t = Math.Max(0, Math.Min(1, mean * 2));
            key = key + (1 - key) * t;
            return Math.Log(Math.Max(key / mean, 0.0001), 2);
        }

        static double Hable(double x) { const double A = 0.15, B = 0.5, C = 0.1, D = 0.2, E = 0.02, F = 0.3; return (x * (A * x + C * B) + D * E) / (x * (A * x + B) + D * F) - E / F; }
        static double Srgb(double v) { v = Math.Max(0, Math.Min(1, v)); return v <= 0.0031308 ? v * 12.92 : Math.Pow(v, 1 / 2.4) * 1.055 - 0.055; }

        public static byte[] Seen(float[] rgb, double exposure)
        {
            double e = Math.Pow(2, exposure), white = 1 / Hable(11.2);
            var got = new byte[rgb.Length];
            for (int n = 0; n < rgb.Length; n += 3)
            {
                double r = Hable(rgb[n] * e) * white, g = Hable(rgb[n + 1] * e) * white, b = Hable(rgb[n + 2] * e) * white;
                double lum = Lum(r, g, b), sat = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)), s = 1 + 0.2 * (1 - sat);       // (Vibrance 0.2)
                got[n] = (byte)(Srgb(lum + (r - lum) * s) * 255 + 0.5); got[n + 1] = (byte)(Srgb(lum + (g - lum) * s) * 255 + 0.5); got[n + 2] = (byte)(Srgb(lum + (b - lum) * s) * 255 + 0.5);
            }
            return got;
        }
    }

    // Pictures put together on one sheet with words beside them.
    public class Sheet
    {
        readonly Bitmap _map; readonly Graphics _on;
        public Sheet(int w, int h) { _map = new Bitmap(w, h, PixelFormat.Format24bppRgb); _on = Graphics.FromImage(_map); _on.Clear(Color.FromArgb(24, 24, 24)); }
        public void Put(byte[] rgb, int w, int h, int x, int y)
        {
            using (var b = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            {
                BitmapData d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, b.PixelFormat);
                var line = new byte[d.Stride];
                for (int j = 0; j < h; j++)
                {
                    for (int i = 0; i < w; i++) { int o = (i + j * w) * 3; line[i * 3] = rgb[o + 2]; line[i * 3 + 1] = rgb[o + 1]; line[i * 3 + 2] = rgb[o]; }
                    Marshal.Copy(line, 0, new IntPtr(d.Scan0.ToInt64() + (long)j * d.Stride), d.Stride);
                }
                b.UnlockBits(d);
                _on.DrawImageUnscaled(b, x, y);
            }
        }
        public void Say(string words, int x, int y, float size) { using (var f = new Font("Segoe UI", size)) _on.DrawString(words, f, Brushes.White, x, y); }
        public void Save(string path) { _map.Save(path, ImageFormat.Png); _on.Dispose(); _map.Dispose(); }
    }
}
