# Offline check of the record of light (LightRecord.cs, Shaders\LightTable.hlsl, LightRecord.hlsl, LightUnder.hlsl, LightBodies.hlsl). Run after building; the game is not needed.
#
# The sums are the plugin's own, asked of the build (Sky.LightRecordCheck, which says what is tried): the table of light thrown about many times against light
# followed through the air at random; the processor's copy of it against the card's; the dusk without a step or a corner and as long as it is asked to be; what
# comes through cloud; and what planets and moons in the sky send.
#
# The shaders are built on a thread with a large stack, in a small program of its own. Two to four minutes the first time, half a minute after.
#
# Usage:  powershell -NoProfile -ExecutionPolicy Bypass -File tools\light-record-check.ps1 [-Hardware]
# The last line is LIGHT RECORD CHECK PASSED or LIGHT RECORD CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [switch]$Hardware, [switch]$Software              # on the graphics card, which the game uses, and not the processor standing in for one
)
. (Join-Path $PSScriptRoot "on-card.ps1"); $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters

$ErrorActionPreference = "Stop"
$driver = @'
using System; using System.Collections.Generic; using System.IO; using System.Reflection; using System.Runtime.InteropServices; using System.Threading;
public static class WsLightRecordCheck
{
    [DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);
    static string _bin;
    static readonly Dictionary<string, Assembly> Found = new Dictionary<string, Assembly>();
    static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        string name = new AssemblyName(e.Name).Name; Assembly a;
        if (Found.TryGetValue(name, out a)) return a;
        Found[name] = null;
        string p = Path.Combine(_bin, name + ".dll");
        if (File.Exists(p)) { a = Assembly.LoadFrom(p); Found[name] = a; }
        return a;
    }
    public static int Main(string[] args)
    {
        SetErrorMode(0x8003);
        _bin = args[1];
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        int code = 1;
        var t = new Thread(() =>
        {
            try
            {
                MethodInfo of = Assembly.LoadFrom(args[0]).GetType("WeatherSurfaces.Sky", true).GetMethod("LightRecordCheck", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
                string said = (string)of.Invoke(null, new object[] { args[2] == "1" });
                Console.Out.WriteLine(said);
                code = said.EndsWith("PASSED") ? 0 : 1;
            }
            catch (Exception x) { Console.Out.WriteLine("failed: " + (x.InnerException ?? x)); Console.Out.WriteLine("LIGHT RECORD CHECK FAILED"); }
        }, 64 << 20);
        t.Start(); t.Join();
        return code;
    }
}
'@
$work = Join-Path ([IO.Path]::GetTempPath()) ("ws-light-record-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $work | Out-Null
try {
    $program = Join-Path $work "light-record-check.exe"
    Add-Type -OutputType ConsoleApplication -OutputAssembly $program -ReferencedAssemblies @("System", "System.Core") -TypeDefinition $driver
    & $program (Resolve-Path $PluginDll).Path $GameBin $(if ($Hardware) { "1" } else { "0" })
    $code = $LASTEXITCODE
}
finally { Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue }
exit $code
