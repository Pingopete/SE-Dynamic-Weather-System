# 3D snow, the shape of its surface (docs-research/refactor/snow-surface/BRIEF.md). No graphics card is used.
#   -What surface   Shaders\SnowFace.hlsli itself, turned into C# line by line and read over 60 m of level ground: how high, how steep, whether it repeats, the same from everywhere, never the ground looking out (a minute)
#   -What record    one place led through made-up weather, and saved and taken up again (SnowFaceCheck.cs; some seconds; needs the built plugin)
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$What = "surface,record"
)
$ErrorActionPreference = "Stop"
[Diagnostics.Process]::GetCurrentProcess().PriorityClass = 'BelowNormal'
$right = $true
if ($What -match 'surface') {
    $text = [IO.File]::ReadAllText((Join-Path $PSScriptRoot "..\Shaders\SnowFace.hlsli"))
    $text = $text.Substring($text.IndexOf("`n// [both]") + 10); $text = $text.Substring(0, $text.IndexOf("`n// [end]"))
    $text = [regex]::Replace($text, '//[^\r\n]*', '')
    $text = [regex]::Replace($text, '(?<![\w.])(\d+\.\d+)(?![\w.])', '$1f')
    $text = [regex]::Replace($text, '(?<![\w.])float([234])\(', 'new float$1(')
    $text = [regex]::Replace($text, '(?m)^(float[234]? \w+\()', 'public static $1')
    $code = [IO.File]::ReadAllText((Join-Path $PSScriptRoot "snow-face-check.cs.txt")).Replace('/*[both]*/', $text)
    Add-Type -TypeDefinition $code -ReferencedAssemblies @("System", "System.Core")
    $right = [SnowFaceCheck]::Run() -and $right
}
if ($What -match 'record') {
    $driver = @'
using System; using System.Collections.Generic; using System.IO; using System.Reflection; using System.Runtime.InteropServices;
public static class WsSnowFaceCheck
{
    [DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);
    static string _bin;
    static readonly Dictionary<string, Assembly> Found = new Dictionary<string, Assembly>();
    static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        string name = new AssemblyName(e.Name).Name;
        Assembly a;
        lock (Found)
        {
            if (Found.TryGetValue(name, out a)) return a;
            Found[name] = null;
            string p = Path.Combine(_bin, name + ".dll");
            if (File.Exists(p)) { a = Assembly.LoadFrom(p); Found[name] = a; }
            return a;
        }
    }
    public static int Main(string[] args)
    {
        SetErrorMode(0x8003);
        _bin = args[1];
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        try
        {
            System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal;
            Assembly plugin = Assembly.LoadFrom(args[0]);
            Action<string> say = l => { Console.Out.WriteLine(l); Console.Out.Flush(); };
            return (bool)plugin.GetType("WeatherSurfaces.GroundRecord", true).GetMethod("CheckWorked", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { say }) ? 0 : 1;
        }
        catch (Exception x) { Console.Out.WriteLine("FAILED: " + (x.InnerException ?? x)); return 1; }
    }
}
'@
    $work = Join-Path ([IO.Path]::GetTempPath()) ("ws-snow-face-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force $work | Out-Null
    $program = Join-Path $work "snow-face-check.exe"
    Add-Type -OutputType ConsoleApplication -OutputAssembly $program -ReferencedAssemblies @("System", "System.Core") -TypeDefinition $driver
    & $program (Resolve-Path $PluginDll).Path $GameBin
    $right = ($LASTEXITCODE -eq 0) -and $right
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
if ($right) { Write-Output "SNOW FACE CHECK PASSED"; exit 0 } else { Write-Output "SNOW FACE CHECK FAILED"; exit 1 }
