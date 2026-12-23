# The visor's film (VisorFilm.cs) as pictures: a photograph of the world from the game, seen through the visor as the plugin
# draws it (its own water, film, wear and frame), so many seconds after stepping out into the rain and after going back under a
# roof; and the two sliders of its look. Also with an older build, for its look when full (-Today).
#
#   visor-film-pictures.ps1 -World <picture with the helmet open> -Out <folder> [-SettingsFile <settings.txt>] [-Hardware] [-Wide 3840] [-Today] [-PluginDll <dll>]
#
# It is a photograph after the game's own tone curve, taken back to light by the plain sRGB curve, so lamps in it are fainter than
# in the game (those at white are made six times as bright).
param(
    [string]$PluginDll = '',
    [string]$GameBin = 'H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64',
    [Parameter(Mandatory = $true)][string]$World,
    [Parameter(Mandatory = $true)][string]$Out,
    [string]$SettingsFile = '',
    [string]$Set = '',          # "RainHere=0.5,VisorFrost=2": fields of WeatherState on top of the settings
    [string]$Only = '',         # "60": only the picture so many seconds out, no sliders
    [int]$Wide = 3840,
    [float]$Rain = 1,
    [switch]$Today,             # an older build, its film full from the first
    [int]$Time = 0,             # with -Only: draw the visor this many times over and say how long one takes, instead of a picture
    [switch]$Hardware
)
$ErrorActionPreference = 'Stop'
if (!$PluginDll) { $PluginDll = Join-Path $PSScriptRoot '..\bin\Debug\net48\Weather Surfaces.dll' }
foreach ($l in [Diagnostics.Trace]::Listeners) { if ($l -is [Diagnostics.DefaultTraceListener]) { $l.AssertUiEnabled = $false } }
foreach ($n in 'SharpDX', 'SharpDX.DXGI', 'SharpDX.Direct3D11', 'VRage.Math') { [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$n.dll")) | Out-Null }
$refs = @('VRage.Math', 'SharpDX', 'SharpDX.DXGI', 'SharpDX.Direct3D11' | ForEach-Object { Join-Path $GameBin "$_.dll" }) + 'System.Drawing', 'System.Core', 'netstandard', 'System.Runtime', 'System.IO'
Add-Type -ReferencedAssemblies $refs -TypeDefinition @'
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Drawing;
using System.Drawing.Imaging;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
public static class FilmPictures
{
    const BindingFlags All = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static Type _visor, _state, _feed;
    static SharpDX.Direct3D11.Device _device;
    static Texture2D _scene, _back;
    static float[] _world;
    static int _wide, _tall;
    static string _out;
    public static int Time;
    static MethodInfo _step, _finish;
    static object[] _args;

    static void Put(Type t, string name, object value)
    {
        FieldInfo f = t.GetField(name, All);
        if (f == null) throw new Exception("no field " + name);
        if (f.FieldType == typeof(bool) && !(value is bool)) value = Convert.ToSingle(value) > 0f;
        f.SetValue(null, value);
    }

    public static void Run(string bin, string path, string world, string into, string settings, string set, string only, int wide, float rain, bool today, bool hardware)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) => { string f = Path.Combine(bin, new AssemblyName(e.Name).Name + ".dll"); return File.Exists(f) ? Assembly.LoadFrom(f) : null; };
        Go(path, world, into, settings, set, only, wide, rain, today, hardware);
    }

    static void Go(string path, string world, string into, string settings, string set, string only, int wide, float rain, bool today, bool hardware)
    {
        Assembly a = Assembly.Load(File.ReadAllBytes(path));
        _visor = a.GetType("WeatherSurfaces.Visor", true); _state = a.GetType("WeatherSurfaces.WeatherState", true); _feed = a.GetType("WeatherSurfaces.ShelterFeed", true);
        _out = into; Directory.CreateDirectory(into);
        _device = new SharpDX.Direct3D11.Device(hardware ? SharpDX.Direct3D.DriverType.Hardware : SharpDX.Direct3D.DriverType.Warp);
        if (settings != "")
        {
            MethodInfo apply = a.GetType("WeatherSurfaces.Settings", true).GetMethod("Apply", All);
            foreach (string line in File.ReadAllLines(settings))
            {
                int at = line.IndexOf('=');
                if (at > 0 && !line.StartsWith("#")) apply.Invoke(null, new object[] { line.Substring(0, at).Trim(), line.Substring(at + 1).Trim() });
            }
        }
        Put(_state, "VisorFocus", 0f);
        Put(_state, "Intensity", rain);
        foreach (string pair in set.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) Put(_state, pair.Split('=')[0].Trim(), float.Parse(pair.Split('=')[1], System.Globalization.CultureInfo.InvariantCulture));
        Put(_state, "RainDropAmountNow", _state.GetProperty("DropAmountWanted", All).GetValue(null, null));

        _wide = wide; _tall = wide * 9 / 16;
        Read(world);
        var made = new Texture2DDescription { Width = _wide, Height = _tall, ArraySize = 1, MipLevels = 1, Format = Format.R16G16B16A16_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget };
        _scene = new Texture2D(_device, made);
        var view = new ShaderResourceView(_device, _scene);
        made.BindFlags = BindFlags.None; made.Usage = ResourceUsage.Staging; made.CpuAccessFlags = CpuAccessFlags.Read;
        _back = new Texture2D(_device, made);
        Put(_feed, "_device", new Func<SharpDX.Direct3D11.Device>(() => _device));
        Put(_feed, "_sceneColor", new Func<ShaderResourceView>(() => view));
        // (Looking a little down, as in the photograph; a wide field of view.)
        Put(_visor, "_view", new Func<Matrix>(() => Matrix.CreateLookAt(Vector3.Zero, new Vector3(0f, -0.12f, -1f), Vector3.Up)));
        Put(_visor, "_projection", new Func<Matrix>(() => Matrix.CreatePerspectiveFieldOfView(1.2f, 16f / 9f, 0.05f, 1000f)));
        Put(_visor, "_serialTried", true); Put(_visor, "_wanted", true); Put(_visor, "_shown", true); Put(_visor, "_open", today ? 1f : 0f);
        if (!today) Put(_visor, "_down", true);
        _step = _visor.GetMethod("Step", All); _finish = _visor.GetMethod("WorldFinished", All);
        _args = new object[_step.GetParameters().Length];
        _args[0] = _device;
        if (today) { Put(_feed, "_mistBuilt", 1f); Put(_feed, "_frostBuilt", 1f); _args[3] = _feed.GetProperty("AirHaze", All).GetValue(null, null); }

        For(1f, rain);
        string tag = today ? "today-" : "";
        if (!today && only == "") Draw("out-00");
        Put(_visor, "_open", 1f);
        float at0 = 0f;
        foreach (float at in new[] { 5f, 15f, 30f, 60f })
        {
            For(at - at0, rain); at0 = at;
            if (only == "" ? !today || at == 60f : float.Parse(only) == at) Draw(tag + "out-" + at.ToString("00"));
            if (only != "" && float.Parse(only) <= at) return;
        }
        if (today) return;
        foreach (float strength in new[] { 0f, 0.5f, 1f, 2f })
            foreach (float grain in new[] { 0f, 1f, 2f })
            {
                if (strength == 0f && grain != 1f) continue;
                Put(_state, "VisorFrost", strength); Put(_state, "VisorFrostGrain", grain);
                For(0f, rain); Draw("slider-" + (strength * 10).ToString("00") + "-" + (grain * 10).ToString("00"));
            }
        Put(_state, "VisorFrost", 1f); Put(_state, "VisorFrostGrain", 1f);
        Put(_visor, "_open", 0f); at0 = 0f;
        foreach (float at in new[] { 10f, 20f, 40f }) { For(at - at0, rain); at0 = at; Draw("in-" + at.ToString("00")); }
    }

    static void For(float seconds, float rain)
    {
        int frames = Math.Max((int)Math.Round(seconds * 60f), 1);
        _args[1] = seconds / frames; _args[2] = rain;
        for (int n = 0; n < frames; n++) { _step.Invoke(null, _args); if (n % 120 == 119) _device.ImmediateContext.Flush(); }
    }

    static void Read(string world)
    {
        _world = new float[_wide * _tall * 4];
        using (var from = new Bitmap(world)) using (var big = new Bitmap(_wide, _tall, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(big)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality; g.DrawImage(from, 0, 0, _wide, _tall); }
            BitmapData bits = big.LockBits(new System.Drawing.Rectangle(0, 0, _wide, _tall), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var bytes = new byte[_wide * _tall * 4]; Marshal.Copy(bits.Scan0, bytes, 0, bytes.Length); big.UnlockBits(bits);
            var light = new float[256];
            for (int n = 0; n < 256; n++) { double v = n / 255.0; light[n] = (float)(v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4)); }
            for (int n = 0; n < _wide * _tall; n++)
            {
                float b = light[bytes[n * 4]], g = light[bytes[n * 4 + 1]], r = light[bytes[n * 4 + 2]], most = Math.Max(r, Math.Max(g, b));
                float boost = 1f + 5f * Math.Max(0f, Math.Min(1f, (most - 0.85f) / 0.1f));
                _world[n * 4] = r * boost; _world[n * 4 + 1] = g * boost; _world[n * 4 + 2] = b * boost; _world[n * 4 + 3] = 1f;
            }
        }
    }

    static object Drops()
    {
        object water = _visor.Assembly.GetType("WeatherSurfaces.DropSim").GetProperty("Visor", All).GetValue(null, null);
        const BindingFlags its = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        PropertyInfo p = water.GetType().GetProperty("DropCount", its);
        return p != null ? p.GetValue(water, null) : water.GetType().GetField("DropCount", its).GetValue(water);
    }

    static void Clock(string name)
    {
        var done = new Query(_device, new QueryDescription { Type = QueryType.Event });
        Action wait = () => { _device.ImmediateContext.End(done); _device.ImmediateContext.Flush(); int yes; while (!_device.ImmediateContext.GetData(done, AsynchronousFlags.None, out yes)) { } };
        string said = "";
        for (int go = 0; go < 6; go++)
        {
            wait();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (int n = 0; n < Time; n++) { Put(_visor, "_draw", true); Put(_visor, "_skyEarly", true); _finish.Invoke(null, null); }
            wait();
            if (go > 0) said += " " + (watch.Elapsed.TotalMilliseconds / Time).ToString("0.000");
        }
        Console.WriteLine(name + ": the visor's picture, milliseconds:" + said);
    }

    static void Draw(string name)
    {
        if (Time > 0) { Clock(name); return; }
        var half = new ushort[_world.Length];
        for (int n = 0; n < half.Length; n++) half[n] = VRageMath.PackedVector.HalfUtils.Pack(_world[n]);
        GCHandle hold = GCHandle.Alloc(half, GCHandleType.Pinned);
        _device.ImmediateContext.UpdateSubresource(new SharpDX.DataBox(hold.AddrOfPinnedObject(), _wide * 8, 0), _scene);
        hold.Free();
        Put(_visor, "_draw", true); Put(_visor, "_skyEarly", true);
        _finish.Invoke(null, null);
        _device.ImmediateContext.CopyResource(_scene, _back);
        SharpDX.DataBox box = _device.ImmediateContext.MapSubresource(_back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
        var line = new short[_wide * 4]; var bytes = new byte[_wide * _tall * 4];
        for (int y = 0; y < _tall; y++)
        {
            Marshal.Copy(box.DataPointer + y * box.RowPitch, line, 0, line.Length);
            for (int x = 0; x < _wide; x++)
                for (int c = 0; c < 4; c++)
                {
                    double v = c == 3 ? 1.0 : Math.Max(0.0, Math.Min(1.0, VRageMath.PackedVector.HalfUtils.Unpack((ushort)line[x * 4 + (c == 3 ? 3 : 2 - c)])));
                    bytes[(x + y * _wide) * 4 + c] = (byte)((c == 3 ? 1.0 : v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1.0 / 2.4) - 0.055) * 255.0 + 0.5);
                }
        }
        _device.ImmediateContext.UnmapSubresource(_back, 0);
        using (var picture = new Bitmap(_wide, _tall, PixelFormat.Format32bppArgb))
        {
            BitmapData bits = picture.LockBits(new System.Drawing.Rectangle(0, 0, _wide, _tall), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(bytes, 0, bits.Scan0, bytes.Length); picture.UnlockBits(bits);
            picture.Save(Path.Combine(_out, name + ".png"), ImageFormat.Png);
        }
        Console.WriteLine(name + ": mist " + _visor.GetField("_mist", All).GetValue(null) + ", grain " + _visor.GetField("_frost", All).GetValue(null) + ", drops " + Drops());
    }
}
'@
[FilmPictures]::Time = $Time
[FilmPictures]::Run($GameBin, (Resolve-Path $PluginDll).Path, (Resolve-Path $World).Path, $Out, $(if ($SettingsFile) { (Resolve-Path $SettingsFile).Path } else { '' }), $Set, $Only, $Wide, $Rain, [bool]$Today, [bool]$Hardware)
