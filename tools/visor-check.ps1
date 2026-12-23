# The helmet visor over a picture of the world, outside the game: the plugin's own drawing (Visor.Step and WorldFinished), its own water, any build.
#   -World <picture>   the world: a screenshot with the visor up, turned back into light, at -Width x -Height
#   -Night "x0,y0,x1,y1;..."   the same world by night, with what shines inside these boxes (in the picture's pixels) lit as lamps
#   -Day               with -Night: by day, only the lamps in the boxes are as bright as lamps are (a screenshot holds them no brighter than white)
#   -Jobs "name:film:blur[:shown],..."   what is on the visor, and "Visor blur". Each writes <name>.png; "-" for a name writes none.
#       films: owner (rain as it falls, mist, grain, breath, by the settings), clean, wet, mist, grain, dim, drop, frosted, snowy, misted,
#              rested (as owner, after two minutes with the visor out of view: its pictures were let go of and are made again)
#   -Rain <0..1> -Seconds <n> -Built <0..1>   how hard it has rained, how long, and how far mist and grain have gathered
#   -Edges             instead: how far the edges of things overshoot, for each job, on a made-up chart (no pictures)
#   -Same <file>       writes (if it is not there) or compares the bits of each job's picture: <file>.<name>.bin
#   -Moves             instead: how much the picture shimmers while the head goes slowly past the visor, for each job, over the world of -World
#   -Bad               plants numbers that are none in the world (a few pixels) and says how many pixels the visor makes darker than half of what they were without them
#   -Hlsl <file>      the soft passes from this text and not from the build (to try a change without building)
#   -Times <n>         how long the card and the drawing thread take, middle of n frames (needs -Hardware)
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$World = "", [string]$Night = "", [switch]$Day, [int]$Width = 3840, [int]$Height = 2160,
    [string]$Settings = "", [string]$Set = "",
    [string]$Jobs = "owner:owner:0.58", [string]$Folder = "docs-visor",
    [float]$Seconds = 20, [float]$Exposure = 1,
    [string]$Hlsl = "", [float]$Rain = 1, [float]$Built = 0.6, [switch]$Edges, [switch]$Moves, [switch]$Bad, [string]$Same = "", [int]$Times = 0, [switch]$Hardware
)
$ErrorActionPreference = "Stop"
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
foreach ($l in [Diagnostics.Trace]::Listeners) { if ($l -is [Diagnostics.DefaultTraceListener]) { $l.AssertUiEnabled = $false } }
$libs = @("SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "VRage.Math", "0Harmony") | ForEach-Object { $f = Join-Path $GameBin "$_.dll"; [Reflection.Assembly]::LoadFrom($f) | Out-Null; $f }
Add-Type -AssemblyName System.Drawing
$more = @("System.IO", "System.Runtime") | ForEach-Object { [Reflection.Assembly]::Load("$_, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a").Location }
$more += [Reflection.Assembly]::Load("netstandard, Version=2.0.0.0, Culture=neutral, PublicKeyToken=cc7b13ffcd2ddd51").Location
Add-Type -ReferencedAssemblies ($libs + $more + [System.Drawing.Bitmap].Assembly.Location + "System.Core") -TypeDefinition @'
using System; using System.IO; using System.Reflection; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Diagnostics; using System.Linq;
using SharpDX.Direct3D11; using SharpDX.DXGI; using VRageMath; using Device = SharpDX.Direct3D11.Device; using Buffer = System.Buffer;
public static class VisorCheck
{
    static string _bin;
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    public static void Resolve(string bin)
    {
        _bin = bin;
        var known = new Dictionary<string, Assembly>();
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            string name = new AssemblyName(e.Name).Name; Assembly a;
            if (known.TryGetValue(name, out a)) return a;
            known[name] = null;
            string p = Path.Combine(_bin, name + ".dll");
            if (File.Exists(p)) known[name] = a = Assembly.LoadFrom(p);
            return a;
        };
    }

    static Assembly _plugin; static Type _visor, _state, _feed;
    static object Get(Type t, string n) { FieldInfo f = t.GetField(n, Any); if (f == null) throw new Exception("no field " + n); return f.GetValue(null); }
    static void Put(Type t, string n, object v) { FieldInfo f = t.GetField(n, Any); if (f == null) throw new Exception("no field " + n); f.SetValue(null, v); }
    static object Call(Type t, string n, params object[] a) { return t.GetMethods(Any).First(m => m.Name == n && m.GetParameters().Length == a.Length).Invoke(null, a); }

    // The breath drifts by the clock, so no two pictures of it are the same. For comparisons the clock that the visor's own
    // drawing reads stands still (only in this test's copy of the plugin in memory).
    public static long Held() { return 1000 * Stopwatch.Frequency; }
    public static IEnumerable<HarmonyLib.CodeInstruction> Hold(IEnumerable<HarmonyLib.CodeInstruction> code)
    {
        MethodInfo clock = typeof(Stopwatch).GetMethod("GetTimestamp"), held = typeof(VisorCheck).GetMethod("Held"); int n = 0;
        foreach (var c in code) { if (c.operand is MethodInfo && (MethodInfo)c.operand == clock) { c.operand = held; n++; } yield return c; }
        _said.Add("clock held in " + n + " place(s)");
    }

    static uint Small(float v, int bits)        // to an 11 or 10 bit float, rounded
    {
        if (!(v > 0f)) return 0; if (v > 65000f) v = 65000f;
        int e = (int)Math.Floor(Math.Log(v, 2)); if (e < -14) { return (uint)Math.Round(v / Math.Pow(2, -14) * (1 << bits)); }
        uint m = (uint)Math.Round((v / Math.Pow(2, e) - 1.0) * (1 << bits)); if (m == (1u << bits)) { m = 0; e++; }
        return (uint)((e + 15) << bits) | m;
    }
    static float Big(uint v, int bits) { uint e = v >> bits, m = v & ((1u << bits) - 1); return e == 0 ? (float)(m * Math.Pow(2, -14 - bits)) : e == 31 ? (m == 0 ? float.PositiveInfinity : float.NaN) : (float)((1.0 + m / (double)(1 << bits)) * Math.Pow(2, (int)e - 15)); }
    static uint[] Pack(float[] rgb) { var o = new uint[rgb.Length / 3]; System.Threading.Tasks.Parallel.For(0, 64, k => { for (int i = (int)((long)o.Length * k / 64); i < (int)((long)o.Length * (k + 1) / 64); i++) o[i] = Small(rgb[i * 3], 6) | Small(rgb[i * 3 + 1], 6) << 11 | Small(rgb[i * 3 + 2], 5) << 22; }); return o; }
    static float Green(uint p) { return Big(p >> 11 & 2047, 6); }

    static Device _device; static Texture2D _scene, _staging; static ShaderResourceView _sceneView; static int _w, _h;
    static List<string> _said = new List<string>();

    static uint[] Draw(uint[] world, int times)
    {
        DeviceContext c = _device.ImmediateContext;
        var cpu = new List<double>(); var gpu = new List<double>();
        for (int n = 0; n < Math.Max(times, 1); n++)
        {
            c.UpdateSubresource(world, _scene, 0, _w * 4);
            Put(_visor, "_draw", true); Put(_visor, "_skyEarly", true); Put(_visor, "_serialTried", true);
            if (times == 0) { Call(_visor, "WorldFinished"); continue; }
            using (var span = new Query(_device, new QueryDescription { Type = QueryType.TimestampDisjoint }))
            using (var a = new Query(_device, new QueryDescription { Type = QueryType.Timestamp }))
            using (var b = new Query(_device, new QueryDescription { Type = QueryType.Timestamp }))
            {
                c.Begin(span); c.End(a);
                long t = Stopwatch.GetTimestamp(); Call(_visor, "WorldFinished"); cpu.Add((Stopwatch.GetTimestamp() - t) * 1000.0 / Stopwatch.Frequency);
                c.End(b); c.End(span); c.Flush();
                QueryDataTimestampDisjoint d; while (!c.GetData(span, AsynchronousFlags.None, out d)) System.Threading.Thread.Sleep(0);
                long x, y; while (!c.GetData(a, AsynchronousFlags.None, out x)) { } while (!c.GetData(b, AsynchronousFlags.None, out y)) { }
                if (!d.Disjoint) gpu.Add((y - x) * 1000.0 / d.Frequency);
            }
        }
        if (times > 0) { cpu.Sort(); gpu.Sort(); _said.Add(string.Format("card {0:0.000} ms, drawing thread {1:0.000} ms (middle of {2})", gpu[gpu.Count / 2], cpu[cpu.Count / 2], times)); }
        if ((bool)Call(_plugin.GetType("WeatherSurfaces.Faults"), "Holds", Get(_plugin.GetType("WeatherSurfaces.Faults"), "OverPicture"))) throw new Exception("the visor's drawing stopped (see the log lines)");
        c.CopyResource(_scene, _staging);
        var map = c.MapSubresource(_staging, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
        var o = new uint[_w * _h]; var row = new int[_w];
        for (int y = 0; y < _h; y++) { Marshal.Copy(map.DataPointer + y * map.RowPitch, row, 0, _w); Buffer.BlockCopy(row, 0, o, y * _w * 4, _w * 4); }
        c.UnmapSubresource(_staging, 0);
        return o;
    }

    // A screenshot back into light. (The game's own curve is not undone, only one of its kind: white on the screen is some twenty
    // times as bright as the middle, so lamps are lamps.)
    public static float[] World(string path, int w, int h, string night, bool day)
    {
        var o = new float[w * h * 3]; var px = new int[w * h]; double k;
        using (var from = new System.Drawing.Bitmap(path)) using (var b = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
        {
            k = w / (double)from.Width;
            using (var g = System.Drawing.Graphics.FromImage(b)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality; g.DrawImage(from, new System.Drawing.Rectangle(0, 0, w, h)); }
            var bits = b.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, b.PixelFormat); Marshal.Copy(bits.Scan0, px, 0, px.Length); b.UnlockBits(bits);
        }
        Func<int, float> light = v => { double s = Math.Pow(v / 255.0, 2.2); return (float)(s / (1.05 - s)); };
        for (int i = 0; i < px.Length; i++) { o[i * 3] = light(px[i] >> 16 & 255); o[i * 3 + 1] = light(px[i] >> 8 & 255); o[i * 3 + 2] = light(px[i] & 255); }
        if (night.Length == 0) return o;

        const int Coarse = 8; int cw = w / Coarse, ch = h / Coarse;
        var lamp = new float[w * h * 3]; var pool = new float[cw * ch * 3];
        foreach (string box in night.Split(';'))
        {
            double[] e = box.Split(',').Select(t => double.Parse(t) * k).ToArray();
            for (int y = (int)e[1]; y < (int)e[3]; y++) for (int x = (int)e[0]; x < (int)e[2]; x++)
            {
                int v = px[x + y * w], r = v >> 16 & 255, g = v >> 8 & 255, b = v & 255, most = Math.Max(r, Math.Max(g, b)), least = Math.Min(r, Math.Min(g, b));
                if (!(least > 180 || most > 115 && most - least > most * 0.55)) continue;
                for (int c = 0; c < 3; c++) { float l = Math.Min(o[(x + y * w) * 3 + c] * (!day ? 1.5f : least > 180 ? 6f : 2f), 25f); if (day) { o[(x + y * w) * 3 + c] = l; continue; } lamp[(x + y * w) * 3 + c] = l; pool[(Math.Min(x / Coarse, cw - 1) + Math.Min(y / Coarse, ch - 1) * cw) * 3 + c] += l / (Coarse * Coarse); }
            }
        }
        if (day) return o;
        var near = Soft(pool, cw, ch, 8); var far = Soft(pool, cw, ch, 26); float[] dim = { 0.022f, 0.028f, 0.045f };
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++) for (int c = 0; c < 3; c++)
            {
                int i = (x + y * w) * 3 + c, a = (Math.Min(x / Coarse, cw - 1) + Math.Min(y / Coarse, ch - 1) * cw) * 3 + c;
                float paint = Math.Min(o[i] * 1.05f / (1f + o[i]), 0.6f), low = Math.Min(Math.Max((y / (float)h - 0.38f) * 6f, 0f), 1f);
                o[i] = o[i] * dim[c] + (near[a] * 2.4f + far[a] * 3f) * paint * low + lamp[i];
            }
        }
        // (The lamps shone on themselves twice: held to what a lamp is.)
        for (int i = 0; i < o.Length; i++) o[i] = Math.Min(o[i], 30f);
        return o;
    }

    static float[] Soft(float[] q, int w, int h, int s)
    {
        var weight = new float[s * 3 + 1]; float sum = 0; for (int i = 0; i <= s * 3; i++) { weight[i] = (float)Math.Exp(-i * i * 0.5 / s / s); sum += i == 0 ? weight[i] : 2 * weight[i]; }
        for (int pass = 0; pass < 2; pass++)
        {
            var o = new float[q.Length];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) for (int i = -s * 3; i <= s * 3; i++)
            {
                int u = pass == 0 ? x + i : x, v = pass == 0 ? y : y + i; if (u < 0 || v < 0 || u >= w || v >= h) continue;
                float g = weight[Math.Abs(i)] / sum; int a = (x + y * w) * 3, b = (u + v * w) * 3; o[a] += q[b] * g; o[a + 1] += q[b + 1] * g; o[a + 2] += q[b + 2] * g;
            }
            q = o;
        }
        return q;
    }

    static Dictionary<string, object> _asSet = new Dictionary<string, object>();
    static readonly string[] Kept = { "VisorGrime", "VisorGlare", "VisorFrame", "RainVisorBend", "VisorBreathSpread", "VisorFringe" };
    static float _fogs;

    static void Film(string film, float blur)
    {
        foreach (string k in Kept) Put(_state, k, _asSet[k]);
        Put(_state, "VisorFocus", blur);
        foreach (string k in new[] { "_mist", "_frost" }) Put(_visor, k, _asSet[k]);
        Put(_visor, "_fog", _fogs); Put(_visor, "_ice", 0f); Put(_visor, "_snowAny", false); Put(_visor, "_waterStale", false);
        Array.Clear((float[])Get(_visor, "SnowAt"), 0, 384 * 384);
        if (film == "rested") { Put(_visor, "_shown", false); Call(_visor, "RestPictures", 1000f); Put(_visor, "_shown", true); if (Get(_visor, "_copy") != null) throw new Exception("the visor's pictures were not let go of"); return; }
        if (film == "owner") return;
        // (All else: one thing at a time, on glass that has nothing else on it.)
        Put(_visor, "_waterStale", true); Put(_visor, "_fog", 0f); Put(_visor, "_mist", 0f); Put(_visor, "_frost", 0f);
        Put(_state, "VisorGrime", 0f); Put(_state, "VisorGlare", 0f); 
        if (film == "wet") { Put(_visor, "_waterStale", false); Put(_state, "VisorGrime", _asSet["VisorGrime"]); Put(_state, "VisorGlare", _asSet["VisorGlare"]); }
        else if (film == "drop") Put(_visor, "_waterStale", false);
        else if (film == "mist") Put(_visor, "_mist", 0.6f);
        else if (film == "grain") Put(_visor, "_frost", 0.2387f);
        else if (film == "dim") Put(_state, "VisorGrime", 2f);
        else if (film == "misted") { Put(_visor, "_waterStale", false); Put(_visor, "_mist", _asSet["_mist"]); Put(_visor, "_frost", _asSet["_frost"]); Put(_visor, "_fog", 0.8f); Put(_state, "VisorBreathSpread", 0.5f); }
        else if (film == "frosted") { Put(_visor, "_ice", 0.8f); Put(_visor, "_iceSeed", 7.3f); }
        else if (film == "snowy") { Put(_visor, "IceRandom", new Random(5)); Call(_visor, "LandSnow", 14000, Vector3.Zero); Put(_visor, "_snowAny", true); }
        else if (film != "clean") throw new Exception("no film " + film);
    }

    static void Save(uint[] p, string path, float exposure)
    {
        using (var b = new System.Drawing.Bitmap(_w, _h, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
        {
            var bits = b.LockBits(new System.Drawing.Rectangle(0, 0, _w, _h), System.Drawing.Imaging.ImageLockMode.WriteOnly, b.PixelFormat);
            var o = new int[p.Length];
            // (The way back from light to a screen's values: the opposite of what made the world out of a picture.)
            Func<float, int> show = v => { v *= exposure; v = v * 1.05f / (1f + v); return (int)(255.0 * Math.Pow(Math.Min(v, 1f), 1 / 2.2) + 0.5); };
            System.Threading.Tasks.Parallel.For(0, _h, y => { for (int i = y * _w; i < (y + 1) * _w; i++) o[i] = show(Big(p[i] & 2047, 6)) << 16 | show(Big(p[i] >> 11 & 2047, 6)) << 8 | show(Big(p[i] >> 22, 5)); });
            for (int y = 0; y < _h; y++) Marshal.Copy(o, y * _w, bits.Scan0 + y * bits.Stride, _w);
            b.UnlockBits(bits); b.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
    }

    public static string[] Run(Assembly plugin, float[] world, int w, int h, string jobs, string folder, float seconds, float exposure, float rain, float built, string hlsl, bool edges, bool moves, bool plant, string same, int times, bool hardware)
    {
        _plugin = plugin; _w = w; _h = h;
        _visor = plugin.GetType("WeatherSurfaces.Visor"); _state = plugin.GetType("WeatherSurfaces.WeatherState"); _feed = plugin.GetType("WeatherSurfaces.ShelterFeed");
        _device = new Device(hardware ? SharpDX.Direct3D.DriverType.Hardware : SharpDX.Direct3D.DriverType.Warp, DeviceCreationFlags.None);
        var d = new Texture2DDescription { Width = w, Height = h, ArraySize = 1, MipLevels = 1, Format = Format.R11G11B10_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget };
        _scene = new Texture2D(_device, d); _sceneView = new ShaderResourceView(_device, _scene);
        d.Usage = ResourceUsage.Staging; d.BindFlags = BindFlags.None; d.CpuAccessFlags = CpuAccessFlags.Read; _staging = new Texture2D(_device, d);
        Put(_feed, "_device", (Func<Device>)(() => _device)); Put(_feed, "_sceneColor", (Func<ShaderResourceView>)(() => _sceneView));
        float up = (float)Math.Tan(MathHelper.ToRadians(42f));
        Matrix projection = Matrix.CreatePerspectiveFieldOfView(MathHelper.ToRadians(84f), w / (float)h, 0.05f, 1000f);
        Put(_visor, "_view", (Func<Matrix>)(() => Matrix.Identity)); Put(_visor, "_projection", (Func<Matrix>)(() => projection));
        Put(_visor, "IceRandom", new Random(5));

        // Rain for a while, a little wind towards the face.
        Put(_visor, "_wanted", true); Put(_visor, "_shown", true); Put(_visor, "_open", 1f);
        Put(_state, "WindDirection", new Vector3(0.25f, 0f, 0.97f));
        Put(_state, "RainDropAmountNow", (float)Call(_state, "AutoDropAmount", rain));
        Call(_feed, "Pretend", 0, Vector3.Zero, Vector3.Zero, rain, built, built, Vector3.Zero);
        // (A build whose visor keeps a film of its own, VisorFilm.cs: it begins with this much gathered and goes on by itself. Before that it was handed over.)
        Type kept = plugin.GetType("WeatherSurfaces.VisorFilm");
        if (kept != null) { object now = Get(kept, "Now"); now.GetType().GetField("Dose").SetValue(now, -(float)Math.Log(1.0 - Math.Min(built, 0.99f))); Put(kept, "Now", now); Put(_visor, "_down", true); }
        for (int n = 0; n < (int)(seconds * 60); n++) { if (kept != null) Call(_visor, "Step", _device, 1f / 60f, rain); else Call(_visor, "Step", _device, 1f / 60f, rain, built); if (n % 60 == 59) _device.ImmediateContext.Flush(); }
        object set = plugin.GetType("WeatherSurfaces.DropSim").GetProperty("Visor", Any) != null ? plugin.GetType("WeatherSurfaces.DropSim").GetProperty("Visor", Any).GetValue(null) : Get(plugin.GetType("WeatherSurfaces.DropSim"), "Visor");
        _said.Add("drops on the visor: " + set.GetType().GetProperty("DropCount").GetValue(set) + ", mist " + Get(_visor, "_mist") + ", grain " + Get(_visor, "_frost") + ", breath " + Get(_state, "VisorBreath"));
        foreach (string k in Kept) _asSet[k] = Get(_state, k);
        _asSet["_mist"] = Get(_visor, "_mist"); _asSet["_frost"] = Get(_visor, "_frost");
        _fogs = 0.12f * (float)Get(_state, "VisorBreath");       // (a quiet breath out)
        if (same.Length > 0 || edges || moves || plant) new HarmonyLib.Harmony("visor-check").Patch(_visor.GetMethod("WorldFinished", Any), null, null, new HarmonyLib.HarmonyMethod(typeof(VisorCheck).GetMethod("Hold")));

        if (hlsl.Length > 0)
        {
            Film("clean", 1f); Draw(new uint[w * h], 0);
            string text = File.ReadAllText(hlsl);
            foreach (string[] one in new[] { new[] { "PSLayers", "_psLayers" }, new[] { "PSSoften", "_psSoften" }, new[] { "PSLay", "_psLay" } })
                using (var made = SharpDX.D3DCompiler.ShaderBytecode.Compile(text, one[0], "ps_5_0")) Put(_visor, one[1], new PixelShader(_device, made.Bytecode));
        }

        float bright = 0.45f, dark = 0.1f;
        uint[] flatA = null, flatB = null, step = null, plain = world != null ? Pack(world) : null;
        if (edges)
        {
            // Upright edges, one wide field to the next: in the middle of each field no blur in play reaches both ends.
            Func<Func<int, float>, uint[]> make = f => { var o = new uint[w * h]; for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { uint v = Small(f(x), 6); o[x + y * w] = v | v << 11 | Small(f(x), 5) << 22; } return o; };
            flatA = make(x => bright); flatB = make(x => dark); step = make(x => x / (w / 6) % 2 == 0 ? bright : dark);
        }

        foreach (string job in jobs.Split(','))
        {
            string[] of = job.Split(':'); float blur = float.Parse(of[2], System.Globalization.CultureInfo.InvariantCulture);
            _said.Add("== " + job);
            if (edges)
            {
                uint[][] got = new uint[3][];
                for (int k = 0; k < 3; k++) { Film(of[1], blur); got[k] = Draw(k == 0 ? flatA : k == 1 ? flatB : step, 0); }
                // The same visor over an even bright world, over an even dark one, and over the edges. How far each pixel of the
                // third stands between the first two, 1 the bright one and 0 the dark one; and of each column the middle one of
                // these (so that a single run of water, which shows another part of the world, does not count). Out of focus it
                // must go from 1 to 0 across an edge and never turn back. How far it turns back is the rim that the eye sees
                // beside the edge; how far it goes over 1 or under 0, the overshoot. In hundredths of the edge's height.
                var share = new double[w];
                System.Threading.Tasks.Parallel.For(0, w, x =>
                {
                    var here = new List<double>();
                    for (int y = h / 4; y < h * 3 / 4; y++) { double a = Green(got[0][x + y * w]), b = Green(got[1][x + y * w]); here.Add((Green(got[2][x + y * w]) - b) / Math.Max(a - b, 0.01)); }
                    here.Sort();
                    // (The mean of the middle tenth: the levels of the picture are coarse.)
                    int n = here.Count / 20; double sum = 0; for (int k = here.Count / 2 - n; k <= here.Count / 2 + n; k++) sum += here[k];
                    share[x] = sum / (2 * n + 1);
                });
                double rim = 0, over = 0; int field = w / 6;
                for (int e = 1; e < 6; e++)
                {
                    // (From the bright side to the dark one.)
                    int way = e % 2 == 1 ? 1 : -1; double least = 9;
                    for (int n = -140; n < 140; n++)
                    {
                        double v = share[e * field + n * way];
                        least = Math.Min(least, v); rim = Math.Max(rim, v - least); over = Math.Max(over, Math.Max(v - 1.0, -v));
                    }
                }
                _said.Add(string.Format("   rim {0:0.0} %, overshoot {1:0.0} %", rim * 100, over * 100));

                // A drop is a lens and quite rightly shows another part of the world, which the rim above counts too. So also:
                // one edge, bright to the left of it, that is moved to the right step by step over the same visor. A place that
                // only weighs the world, wherever it looks, gets brighter by it or stays; only one that takes some of the world
                // AWAY can get darker. How far each pixel round the edge turns back, in hundredths of the edge's height.
                int stride = Math.Max(2, (int)Math.Round(6.3 * blur)), about = w / 2 - 8 * stride, broad = 16 * stride, high = h / 2;
                var most = new float[broad * high]; var back = new float[broad * high];
                for (int k = -8; k <= 8; k++)
                {
                    int edge = w / 2 + k * stride; uint A = flatA[0], B = flatB[0]; var one = new uint[w * h];
                    for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) one[x + y * w] = x < edge ? A : B;
                    uint[] seen = Draw(one, 0);
                    System.Threading.Tasks.Parallel.For(0, high, y =>
                    {
                        for (int x = 0; x < broad; x++)
                        {
                            float v = (float)(Green(seen[about + x + (y + h / 4) * w]) / (bright - dark)); int i = x + y * broad;
                            if (k == -8 || v > most[i]) most[i] = v; else if (most[i] - v > back[i]) back[i] = most[i] - v;
                        }
                    });
                }
                Array.Sort(back);
                _said.Add(string.Format("   turns back: one pixel in ten over {0:0.0} %, one in a hundred over {1:0.0} %, {2:0.0} % of the pixels by more than 5 %", back[back.Length * 9 / 10] * 100, back[back.Length * 99 / 100] * 100, 100.0 * back.Count(v => v > 0.05f) / back.Length));
                continue;
            }

            if (moves)
            {
                // The head goes past the visor by a third of a pixel a frame. What is on the visor then moves by that much and
                // keeps its light: the mean of a place of 24 x 24 pixels hardly changes. Where it is looked at in too few
                // places its light comes and goes. How much the mean goes to and fro (from one frame to the next, and back
                // again: what goes on changing one way is only something that moves in), in hundredths of the mean itself.
                const int Side = 24; int bw = w / Side, bh = h / Side; var seen = new List<float[]>(); float[] at = null;
                Put(_state, "VisorShake", 0f);
                for (int k = 0; k < 14; k++)
                {
                    Film(of[1], blur); Put(_visor, "_headX", 0.00027f * k); Put(_visor, "_headY", 0.00019f * k);
                    uint[] q = Draw(plain, 0); at = new float[bw * bh]; var here = at;
                    System.Threading.Tasks.Parallel.For(0, bh, y => { for (int x = 0; x < bw; x++) { double sum = 0; for (int v = 0; v < Side; v++) for (int u = 0; u < Side; u++) sum += Green(q[x * Side + u + (y * Side + v) * w]); here[x + y * bw] = (float)(sum / (Side * Side)); } });
                    seen.Add(at);
                    if (of[0] != "-" && k < 4) Save(q, Path.Combine(folder, of[0] + "-" + k + ".png"), exposure);
                }
                Put(_visor, "_headX", 0f); Put(_visor, "_headY", 0f);
                var fro = new double[bw * bh];
                for (int i = 0; i < fro.Length; i++) { double sum = 0; for (int k = 2; k < seen.Count; k++) { double a = seen[k - 1][i] - seen[k - 2][i], b = seen[k][i] - seen[k - 1][i]; sum += Math.Abs(b - a) * 0.5; } fro[i] = sum / (seen.Count - 2) / Math.Max(seen[0][i], 0.002); }
                Array.Sort(fro);
                _said.Add(string.Format("   shimmer: mean {0:0.000} %, one place in ten over {1:0.00} %, one in a hundred over {2:0.00} %, the worst {3:0.0} %", fro.Average() * 100, fro[fro.Length * 9 / 10] * 100, fro[fro.Length * 99 / 100] * 100, fro[fro.Length - 1] * 100));
                continue;
            }
            if (plant)
            {
                Film(of[1], blur); uint[] good = Draw(plain, 0); var hurt = (uint[])plain.Clone();
                foreach (int i in new[] { w / 3 + h / 3 * w, w / 2 + h / 2 * w, w * 3 / 4 + h * 2 / 3 * w }) for (int v = 0; v < 2; v++) for (int u = 0; u < 2; u++) hurt[i + u + v * w] = u == v ? 0xFFFFFFFFu : 0xF83E07C0u;
                Film(of[1], blur); uint[] q = Draw(hurt, 0); int darker = 0, lighter = 0, none = 0;
                for (int i = 0; i < q.Length; i++) { float a = Green(good[i]), b = Green(q[i]); if (float.IsNaN(b) || float.IsInfinity(b)) none++; else if (b < a * 0.5f) darker++; else if (b > a * 2f + 0.01f) lighter++; }
                _said.Add("   12 bad pixels in the world: " + none + " bad ones after the visor, " + darker + " less than half as bright, " + lighter + " more than twice");
                if (of[0] != "-") Save(q, Path.Combine(folder, of[0] + ".png"), exposure);
                continue;
            }

            Film(of[1], blur);
            if (times > 0) Draw(plain, 3);
            if (times > 0) _said.RemoveAt(_said.Count - 1);
            uint[] p = Draw(plain, times);
            int bad = p.Count(v => { float r = Big(v & 2047, 6), g = Green(v), b = Big(v >> 22, 5); return float.IsNaN(r + g + b) || float.IsInfinity(r + g + b); });
            if (bad > 0) _said.Add("   BAD NUMBERS in " + bad + " pixels");
            if (same.Length > 0)
            {
                string file = same + "." + of[0] + ".bin"; var bytes = new byte[p.Length * 4]; Buffer.BlockCopy(p, 0, bytes, 0, bytes.Length);
                if (!File.Exists(file)) { File.WriteAllBytes(file, bytes); _said.Add("   kept as " + file); }
                else
                {
                    byte[] was = File.ReadAllBytes(file); int differ = 0; double most = 0;
                    var q = new uint[p.Length]; Buffer.BlockCopy(was, 0, q, 0, was.Length);
                    for (int i = 0; i < p.Length; i++) if (p[i] != q[i]) { differ++; most = Math.Max(most, Math.Abs(Green(p[i]) - Green(q[i])) / Math.Max(Green(q[i]), 0.01f)); }
                    _said.Add("   pixels that differ from " + Path.GetFileName(file) + ": " + differ + " of " + p.Length + ", by up to " + (most * 100).ToString("0.00") + " %");
                }
            }
            if (of[0] != "-") Save(p, Path.Combine(folder, of[0] + ".png"), exposure);
        }
        return _said.ToArray();
    }
}
'@
[VisorCheck]::Resolve($GameBin)
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
$plugin.GetType("WeatherSurfaces.ShaderBin").GetField('_folder', $all).SetValue($null, [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot '..\obj\test-shaders')).FullName)
if ($Settings) {
    $apply = $plugin.GetType("WeatherSurfaces.Settings").GetMethod("Apply", $all)
    foreach ($line in Get-Content $Settings) { $at = $line.IndexOf("="); if ($at -gt 0) { $apply.Invoke($null, @($line.Substring(0, $at).Trim(), $line.Substring($at + 1).Trim())) | Out-Null } }
}
foreach ($pair in ($Set -split "," | Where-Object { $_ })) { $name, $value = $pair.Split("="); $plugin.GetType("WeatherSurfaces.WeatherState").GetField($name, $all).SetValue($null, [float]$value) }
New-Item -ItemType Directory -Force $Folder | Out-Null
$light = $null
if ($World) { $light = [VisorCheck]::World((Resolve-Path $World).Path, $Width, $Height, $Night, $Day) }
[VisorCheck]::Run($plugin, $light, $Width, $Height, $Jobs, (Resolve-Path $Folder).Path, $Seconds, $Exposure, $Rain, $Built, $Hlsl, $Edges, $Moves, $Bad, $Same, $Times, $Hardware)
