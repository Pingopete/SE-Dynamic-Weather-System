# Offline check that settings from before the types of edge noise (23 December 2026) give the cloud's shaders the numbers they gave then, bit for bit: the old
# CloudLooks.cs (cloud-looks-was.cs.txt, as it was in a567c05) and this build's, fed with the same files: the owner's settings (read only), the built-in ones, every preset, and made-up ones.
# Also: that types and sliders come back the same from a preset, and what every new type and slider changes. No game, no graphics card, a few seconds.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\edge-numbers-check.ps1 -PluginDll <the build>
# The last line is EDGE NUMBERS CHECK PASSED or EDGE NUMBERS CHECK FAILED.
#
#         ... -Convert <settings file from before> -Into <new file>     writes that file as this build understands it. The tools that hand a file to Settings.Apply a line at a time (storm-check -Live and others)
#         cannot work the old sliders into the new ones, which needs the whole file: give them the new one.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [int]$Random = 3000,
    [string]$Convert = "",
    [string]$Into = ""
)

$ErrorActionPreference = "Stop"
# (A small program of its own, as in tools\settings-check.ps1, which says why.)
$driver = @'
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using VRageMath;

namespace Was
{
    class Resolved { public static Resolved Now = new Resolved(); public bool WxEdges = true; }
    static class CellRule { public static float StockDepth; }
//@WAS
}

public static class WsEdgeNumbers
{
    static string _bin;
    static readonly Dictionary<string, Assembly> Found = new Dictionary<string, Assembly>();
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        string name = new AssemblyName(e.Name).Name;
        Assembly a;
        if (Found.TryGetValue(name, out a)) return a;
        Found[name] = null;
        string p = Path.Combine(_bin, name + ".dll");
        if (File.Exists(p)) { a = Assembly.LoadFrom(p); Found[name] = a; }
        return a;
    }

    static int _faults;
    static void Fault(string line) { if (++_faults <= 30) Console.WriteLine("  FAULT  " + line); }

    public static int Main(string[] args)
    {
        _bin = args[1];
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        var t = new Thread(delegate () { try { new Run().All1(args); } catch (Exception ex) { Fault(ex.ToString()); } }, 64 << 20);
        t.Start();
        t.Join();
        Console.WriteLine(_faults == 0 ? "EDGE NUMBERS CHECK PASSED" : "EDGE NUMBERS CHECK FAILED (" + _faults + " faults)");
        return _faults == 0 ? 0 : 1;
    }

    static int Bits(float v) { return BitConverter.ToInt32(BitConverter.GetBytes(v), 0); }
    static float At(Vector4 v, int c) { return c == 0 ? v.X : c == 1 ? v.Y : c == 2 ? v.Z : v.W; }

    sealed class Run
    {
        Type _looks, _settings, _state;
        MethodInfo _restore, _snapshot, _fresh;
        string _builtIn;

        // What a build before this one made of the file.
        static void ReadWas(string text)
        {
            foreach (float[] of in Was.CloudLooks.Set) for (int n = 0; n < 4; n++) of[n] = 1f;
            Was.Resolved.Now.WxEdges = true;
            var had = new HashSet<string>();
            foreach (string raw in text.Split('\n'))
            {
                int split = raw.IndexOf('=');
                if (split <= 0) continue;
                string key = raw.Substring(0, split).Trim(), value = raw.Substring(split + 1).Trim();
                if (key == "wxEdges") Was.Resolved.Now.WxEdges = value == "1";
                for (int k = 0; k < Was.CloudLooks.Looks; k++)
                    for (int n = 0; n < Was.CloudLooks.Sliders; n++)
                        if (key == "wxEdge" + Was.CloudLooks.Keys[k] + Was.CloudLooks.SetKey(k, n))
                        {
                            float v;
                            if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) v = Was.CloudLooks.Set[k][n];
                            Was.CloudLooks.Set[k][n] = MathHelper.Clamp(v, Was.CloudLooks.Least[n], Was.CloudLooks.Most[n]);
                            had.Add(key);
                        }
            }
            for (int i = 0; i < 4; i++)
            {
                string suffix = Was.CloudLooks.SetKey(3, i);
                if (!had.Contains("wxEdgeIce" + suffix)) continue;
                if (!had.Contains("wxEdgeAnvil" + suffix)) Was.CloudLooks.Set[6][i] = Was.CloudLooks.Set[3][i];
                if (i < 3 && !had.Contains("wxEdgeCrown" + suffix)) Was.CloudLooks.Set[5][i] = Was.CloudLooks.Set[3][i];
            }
        }

        void Read(string text)
        {
            _restore.Invoke(null, new object[] { _builtIn });
            _restore.Invoke(null, new object[] { text });
            _fresh.Invoke(null, null);
        }

        Vector4[] Now(float depth, float sheet, out float most)
        {
            var into = new Vector4[64];
            most = (float)_looks.GetMethod("PutBounded", WsEdgeNumbers.All).Invoke(null, new object[] { into, 22, depth, sheet });
            _looks.GetMethod("PutHigh", WsEdgeNumbers.All).Invoke(null, new object[] { into, 45, depth / Was.CellRule.StockDepth });
            _looks.GetMethod("PutUnder", WsEdgeNumbers.All).Invoke(null, new object[] { into, 48 });
            return into;
        }

        // The numbers of one file, the old way and the new, on planets of four sizes and with sheets of three depths. `near`: they may differ by so much (a file written anew has four decimals).
        int Compare(string name, string text, float near)
        {
            int numbers = 0;
            bool on = Was.CloudLooks.On;
            foreach (float big in new[] { 1f, 0.2f, 0.45f, 2.3f })
                foreach (float sheet in new[] { 700f, 0f, float.MaxValue })
                {
                    float depth = Was.CellRule.StockDepth * big, most;
                    var was = new Vector4[64];
                    float mostWas = Was.CloudLooks.PutBounded(was, 22, depth, sheet);
                    Was.CloudLooks.PutHigh(was, 45, depth / Was.CellRule.StockDepth);
                    Vector4[] now = Now(depth, sheet, out most);
                    if (on != (bool)_looks.GetProperty("On", WsEdgeNumbers.All).GetValue(null, null)) Fault(name + ": edges on or off otherwise than before");
                    // (The crown's kind was sent as streaks, and the shader made swells of it, always. Now swells are sent and the shader takes what it is given.)
                    was[25].W = was[30].W = 2f;
                    was[54] = new Vector4(on ? 0.25f * mostWas : 0f, 3f, 3f, 0f);
                    if (!Same(most, mostWas, near)) Fault(name + ": edges reach " + most + " m, before " + mostWas);
                    for (int i = 22; i < 55; i++)
                    {
                        if (i >= 37 && i < 45) continue;
                        // (Where a look's strength is 0 its fine noise is off now by its reach and was by its bite: either way nothing of it is looked at.)
                        int k = i - 27;
                        if (k >= 0 && k < 5 && was[i].Y == 0f && now[i].Z == 0f) was[i] = now[i];
                        for (int c = 0; c < 4; c++)
                        {
                            numbers++;
                            if (!Same(At(now[i], c), At(was[i], c), near)) Fault(name + ": number " + i + "." + "xyzw"[c] + " is " + At(now[i], c).ToString("R") + ", before " + At(was[i], c).ToString("R") + " (size " + big + ", sheet " + sheet + ")");
                        }
                    }
                }
            return numbers;
        }

        static bool Same(float a, float b, float near) { return Bits(a) == Bits(b) || near > 0f && Math.Abs(a - b) <= near * Math.Max(Math.Abs(b), 1f); }

        public void All1(string[] args)
        {
            Assembly plugin = Assembly.Load(File.ReadAllBytes(args[0]));
            _looks = plugin.GetType("WeatherSurfaces.CloudLooks", true);
            _settings = plugin.GetType("WeatherSurfaces.Settings", true);
            _state = plugin.GetType("WeatherSurfaces.WeatherState", true);
            _restore = _settings.GetMethod("Restore", WsEdgeNumbers.All);
            _snapshot = _settings.GetMethod("Snapshot", WsEdgeNumbers.All);
            _fresh = plugin.GetType("WeatherSurfaces.Resolved", true).GetMethod("Fresh", WsEdgeNumbers.All, null, Type.EmptyTypes, null);
            Was.CellRule.StockDepth = (float)plugin.GetType("WeatherSurfaces.CellRule", true).GetField("StockDepth", WsEdgeNumbers.All).GetValue(null);
            _builtIn = (string)_snapshot.Invoke(null, null);

            if (args[2] == "convert")
            {
                Read(File.ReadAllText(args[3]).Replace("\r", ""));
                File.WriteAllText(args[4], (string)_snapshot.Invoke(null, null));
                Console.WriteLine("written: " + args[4]);
                return;
            }

            // ---- files
            int numbers = 0, files = 0;
            var texts = new List<string> { "", "wxEdges=0", "wxEdgeIceSize=0.5\nwxEdgeIceStrength=0.75\nwxEdgeIceSoft=2\nwxEdgeIceLong=1.5" };
            var names = new List<string> { "the built-in settings", "edges off", "only the old ice sliders" };
            for (int n = 2; n < args.Length; n++) { texts.Add(File.ReadAllText(args[n]).Replace("\r", "")); names.Add(Path.GetFileName(args[n])); }
            for (int n = 0; n < texts.Count; n++)
            {
                if (texts[n].Contains("FineStrength=")) { Console.WriteLine(names[n] + ": has the new sliders already, left out"); continue; }
                ReadWas(texts[n]);
                Read(texts[n]);
                int at = _faults;
                int here = Compare(names[n], texts[n], 0f);
                numbers += here;
                files++;
                string written = (string)_snapshot.Invoke(null, null);
                Read(written);
                Compare(names[n] + ", written and read again", written, 1e-4f);
                Console.WriteLine(names[n] + ": " + here + " numbers " + (_faults == at ? "the same as before, bit for bit" : "looked at, and not the same"));
            }

            // ---- made-up files
            var dice = new Random(20261223);
            int many = int.Parse(Environment.GetEnvironmentVariable("WS_EDGE_RANDOM") ?? "3000"), wild = _faults;
            for (int n = 0; n < many; n++)
            {
                var text = new System.Text.StringBuilder();
                for (int k = 0; k < Was.CloudLooks.Looks; k++)
                    for (int i = 0; i < 4; i++)
                    {
                        float most = Was.CloudLooks.Most[i] * 1.1f, v = dice.Next(8) == 0 ? 0f : dice.Next(6) == 0 ? 1f : (float)Math.Round(dice.NextDouble() * (dice.Next(2) == 0 ? 1.0 : most), 4);
                        text.Append("wxEdge" + Was.CloudLooks.Keys[k] + Was.CloudLooks.SetKey(k, i) + "=" + v.ToString("0.####", CultureInfo.InvariantCulture) + "\n");
                    }
                ReadWas(text.ToString());
                Read(text.ToString());
                // (With a strength over 1 the fine noise's reach is multiplied in another order now: the last bit of it can differ.)
                numbers += Compare("made-up file " + n, null, 2e-7f);
            }
            Console.WriteLine(many + " made-up files: " + (_faults == wild ? "the same as before, to the last bit of a number or one beside it" : "not the same") + "; " + numbers + " numbers in all");

            // ---- types and sliders come back, and an old preset puts the built types back
            var set = (float[][])_looks.GetField("Set", WsEdgeNumbers.All).GetValue(null);
            var kinds = (int[][])_looks.GetField("Kinds", WsEdgeNumbers.All).GetValue(null);
            MethodInfo hasNoise = _looks.GetMethod("HasNoise", WsEdgeNumbers.All), has = _looks.GetMethod("Has", WsEdgeNumbers.All);
            Action scramble = delegate
            {
                for (int k = 0; k < 7; k++)
                {
                    for (int n = 0; n < 3; n++) if ((bool)hasNoise.Invoke(null, new object[] { k, n })) kinds[k][n] = dice.Next(n == 2 ? 8 : 7);
                    for (int n = 0; n < set[k].Length; n++) if ((bool)has.Invoke(null, new object[] { k, n })) set[k][n] = (float)Math.Round(0.2 + 0.8 * dice.NextDouble(), 4);
                }
            };
            int back = _faults;
            for (int n = 0; n < 200; n++)
            {
                scramble();
                string kept = (string)_snapshot.Invoke(null, null);
                scramble();
                _restore.Invoke(null, new object[] { kept });
                if ((string)_snapshot.Invoke(null, null) != kept) Fault("types and sliders do not come back from a preset or undo");
            }
            Console.WriteLine("200 made-up presets with types: " + (_faults == back ? "all came back" : "NOT all came back"));
            for (int n = 0; n < texts.Count; n++)
            {
                if (!texts[n].Contains("wxEdgeHeapStrength=") || texts[n].Contains("FineStrength=")) continue;
                scramble();
                _restore.Invoke(null, new object[] { texts[n] });
                _fresh.Invoke(null, null);
                ReadWas(texts[n]);
                Compare(names[n] + ", over other types", texts[n], 0f);
            }

            // ---- each control changes something, and only its own cloud type's numbers
            Read("");
            float unused;
            Vector4[] built = Now(Was.CellRule.StockDepth, 700f, out unused);
            var slots = new[] { 0, 1, 2, -1, 4, 3, -1 };
            int controls = 0;
            for (int k = 0; k < 7; k++)
                for (int c = 0; c < 3 + set[k].Length; c++)
                {
                    int n = c - 3;
                    if (!(bool)(c < 3 ? hasNoise : has).Invoke(null, new object[] { k, c < 3 ? c : n })) continue;
                    Read("");
                    if (n == 6) { kinds[k][2] = 2; _fresh.Invoke(null, null); }
                    Vector4[] from = n == 6 ? Now(Was.CellRule.StockDepth, 700f, out unused) : built;
                    if (c < 3) kinds[k][c] = 5; else set[k][n] = 0.35f;
                    Vector4[] to = Now(Was.CellRule.StockDepth, 700f, out unused);
                    bool moved = false;
                    for (int i = 22; i < 55; i++)
                        if (to[i] != from[i])
                        {
                            int s = slots[k];
                            bool own = s >= 0 ? i == 22 + s || i == 27 + s || i == 32 + s || i == 48 + s || i == 53 || i == 54 && to[i].Y == from[i].Y && to[i].Z == from[i].Z : i == (k == 3 ? 45 : 46) || i == 47 || i == 54 && to[i].X == from[i].X;
                            if (!own) Fault("look " + k + ", control " + c + " changes number " + i);
                            moved = true;
                        }
                    if (!moved) Fault("look " + k + ", control " + c + " changes nothing");
                    controls++;
                }
            Console.WriteLine(controls + " controls tried: each changes the numbers of its own cloud type");

            // ---- the extremes stay finite and inside what the maps have room for
            for (int n = 0; n < 2000; n++)
            {
                Read("");
                for (int k = 0; k < 7; k++)
                {
                    for (int j = 0; j < 3; j++) if ((bool)hasNoise.Invoke(null, new object[] { k, j })) kinds[k][j] = dice.Next(j == 2 ? 8 : 7);
                    for (int j = 0; j < set[k].Length; j++) if ((bool)has.Invoke(null, new object[] { k, j })) set[k][j] = dice.Next(3) == 0 ? ((float[])_looks.GetField("Most", WsEdgeNumbers.All).GetValue(null))[j] : dice.Next(3) == 0 ? ((float[])_looks.GetField("Least", WsEdgeNumbers.All).GetValue(null))[j] : (float)(3.0 * dice.NextDouble());
                }
                foreach (float big in new[] { 1f, 0.2f, 2.3f })
                {
                    float most;
                    Vector4[] v = Now(Was.CellRule.StockDepth * big, 700f, out most);
                    for (int i = 22; i < 55; i++) for (int c = 0; c < 4; c++) if (float.IsNaN(At(v[i], c)) || float.IsInfinity(At(v[i], c))) Fault("a number that is none at the ends of the sliders: " + i);
                    if (v[54].X < 0f || v[54].X > Math.Max(0.25f * most, 300f * big) * 1.0001f && v[54].X > most * 1.0001f) Fault("undersides hang " + v[54].X + " m, edges reach " + most);
                }
            }
            Console.WriteLine("2000 settings at the ends of the sliders: all numbers finite");
        }
    }
}
'@

# The old class, in the C# that Windows' own compiler knows: only its short forms are written out.
$was = [IO.File]::ReadAllText((Join-Path $PSScriptRoot "cloud-looks-was.cs.txt")).Replace("`r", "")
$was = [regex]::Replace($was, '(?m)^(        (?:public|private|internal) static [^\n=]*\)) => ([^\n]*);$', '$1 { return $2; }')
$was = $was.Substring($was.IndexOf("internal static class CloudLooks")).TrimEnd()
$was = $was.Substring(0, $was.Length - 1).Replace("internal static class CloudLooks", "public static class CloudLooks")

$work = Join-Path ([IO.Path]::GetTempPath()) ("ws-edge-numbers-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $work | Out-Null
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$data = Join-Path $env:APPDATA "SpaceEngineers\WeatherSurfaces"
$files = @()
foreach ($path in @((Join-Path $data "settings.txt")) + @(Get-ChildItem (Join-Path $root "presets\*.txt"), (Join-Path $data "presets\*.txt"), (Join-Path $PSScriptRoot "near-far-flight.settings.txt") -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })) {
    if (-not (Test-Path $path)) { continue }
    $copy = Join-Path $work ((Split-Path (Split-Path $path) -Leaf) + "-" + (Split-Path $path -Leaf))
    [IO.File]::WriteAllBytes($copy, [IO.File]::ReadAllBytes($path))
    $files += $copy
}
Copy-Item (Join-Path $GameBin "VRage.Math.dll") $work
$program = Join-Path $work "edge-numbers-check.exe"
Add-Type -OutputType ConsoleApplication -OutputAssembly $program -ReferencedAssemblies System, System.Core, System.Xml, (Join-Path $GameBin "VRage.Math.dll"), (Join-Path $GameBin "VRage.Library.dll"), ([Reflection.Assembly]::Load("netstandard, Version=2.0.0.0, Culture=neutral, PublicKeyToken=cc7b13ffcd2ddd51").Location) -TypeDefinition $driver.Replace("//@WAS", $was)
$env:WS_EDGE_RANDOM = "$Random"
if ($Convert) { & $program (Resolve-Path $PluginDll).Path $GameBin convert (Resolve-Path $Convert).Path ([IO.Path]::GetFullPath($Into)) }
else { & $program (Resolve-Path $PluginDll).Path $GameBin @files }
$code = $LASTEXITCODE
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
exit $code
