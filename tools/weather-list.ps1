# The new weather on the planets that are installed, the game's own and the Workshop's, as the plugin runs it and without the game.
# Run after building, and after the survey's list has saved the grounds:
#     powershell -ExecutionPolicy Bypass -File tools\survey-list.ps1 -Save <folder> -Stages
#
# Each planet has the size, the hills, the gravity, the temperature, the air and the sky that its definition gives it, and the ground that
# the plugin's own survey reads of it. The model runs as the game runs it (WeatherMap.New.cs): the quick start, and then step by step.
#
# Without a switch: the weather of each, as a row of a table. What share of the time each kind of weather has, counted as in section 12
# of docs-research\refactor\build-model.md (the first third of the run is thrown away; at every seventh step each place has a share under
# showers and under thunder, and the rest of it is the first that fits: steady rain, fog, drizzle, overcast, broken, scattered, clear), and
# faults where a number is none or the weather is absurd for such a planet.
# -First: the first seconds. How many quick steps there are and how long they take here, and whether the weather is then what it goes on to be.
#         (How long is only a sign of what it costs: it is measured with whatever else this PC is doing. The steps are what counts.)
# -Coarse: the weather begins on the first, coarse reading of the ground, and the finer ones come in while it runs, at time speed 1 and at 120:
#         what is shown may not jump.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\weather-list.ps1 -Ground <folder> [-Only EarthLike,Satreus] [-Days 8] [-Radius <m>] [-Day 7200] [-Tilted] [-First] [-Coarse]
#         -Days: so many times two hours of the weather's. -Day: how long the sun takes to go round, seconds (86400; 0: it stands still). -Tilted: it goes round a line well away from the poles of the map. -Radius: every planet at this size instead of its own; several with commas (10000,60000,250000,1000000).
# The last line is WEATHER LIST PASSED or WEATHER LIST FAILED.
param(
    [string]$Ground = "",
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Bin64",
    [string]$ModsFolder = "C:\Program Files (x86)\Steam\steamapps\workshop\content\244850",
    [string[]]$Only = @(),
    [double]$Days = 8,
    [string]$Radius = "0",
    [double]$Day = 7200,
    [switch]$Tilted,
    [switch]$First,
    [switch]$Coarse
)

$ErrorActionPreference = "Stop"
if (-not $Ground -or -not (Test-Path $Ground)) { throw "Give -Ground, the folder in which tools\survey-list.ps1 -Save has put the grounds." }
if ($Only.Count -eq 1) { $Only = $Only[0] -split "," }
$sizes = @($Radius -split "[, ]+" | Where-Object { $_ } | ForEach-Object { [double]::Parse($_, [Globalization.CultureInfo]::InvariantCulture) })
$inv = [Globalization.CultureInfo]::InvariantCulture
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
# The game's assemblies are found by compiled code, not by a script block (see tools\storm-check.ps1 for why).
Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection; using System.Collections.Generic;
public static class WsTestResolver {
    public static string Bin; static readonly Dictionary<string, Assembly> Cache = new Dictionary<string, Assembly>();
    public static void Install() { AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
        string name = new AssemblyName(e.Name).Name; Assembly a;
        if (Cache.TryGetValue(name, out a)) return a;
        Cache[name] = null;
        string p = Path.Combine(Bin, name + ".dll");
        if (File.Exists(p)) { a = Assembly.LoadFrom(p); Cache[name] = a; }
        return a; }; }
}
"@
[WsTestResolver]::Bin = $GameBin
[WsTestResolver]::Install()
[Reflection.Assembly]::LoadFrom((Join-Path $GameBin "VRage.Math.dll")) | Out-Null
# (The reader of the definitions' skies is the air check's.)
Add-Type -Path (Join-Path $PSScriptRoot "AirStock.cs") -ReferencedAssemblies "System.Drawing", "System.Xml", "System.Core"
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$static = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
$map = $plugin.GetType("WeatherSurfaces.WeatherMap")
$sky = $plugin.GetType("WeatherSurfaces.Sky")
$sky.GetField("TestNew", $static).SetValue($null, [single]1)
$sky.GetField("TestDay", $static).SetValue($null, [Convert]::ChangeType($Day, $sky.GetField("TestDay", $static).FieldType))
$sky.GetField("TestTilted", $static).SetValue($null, [bool]$Tilted)

# What a definition says, as text; or what the game takes where it says nothing.
function Says($node, [string]$path, [string]$none) { $found = $node.SelectSingleNode($path); if ($found -and $found.InnerText.Trim()) { $found.InnerText.Trim() } else { $none } }

$asked = New-Object Collections.Generic.List[object]
foreach ($root in (Join-Path $GameBin "..\Content\Data"), $ModsFolder) {
    if (-not (Test-Path $root)) { continue }
    foreach ($air in [WsAir.Air]::Read((Resolve-Path $root).Path)) {
        if ($air.Name -match "Tutorial" -or ($Only.Count -and $Only -notcontains $air.Name)) { continue }
        $name = if ($air.From) { "$($air.From)-$($air.Name)" } else { $air.Name }
        $file = Join-Path $Ground "$name.ground"
        if (-not (Test-Path $file)) { if (-not $air.From -or (Get-ChildItem $Ground -Filter "$($air.From)-*.ground")) { Write-Output "  ($($air.Name): no ground of it in that folder, so it is left out)" }; continue }
        if (-not $air.Has) { Write-Output "  ($($air.Name): its definition gives it no air, so it has no weather)"; continue }
        $xml = New-Object Xml.XmlDocument
        $xml.XmlResolver = $null
        $xml.LoadXml([IO.File]::ReadAllText($air.Source).TrimStart([char]0xFEFF))
        $of = @($xml.SelectNodes("//*[HasAtmosphere]") | Where-Object { (Says $_ "Id/SubtypeId" "") -eq $air.Name })[0]
        $hills = $of.SelectSingleNode("HillParams")
        $c = { param($v) ([double]$v).ToString("R", $inv) }
        $numbers = @($air.Rayleigh.X, $air.Rayleigh.Y, $air.Rayleigh.Z, $air.Mie, $air.MieColor.X, $air.MieColor.Y, $air.MieColor.Z, $air.RayleighHeight, $air.RayleighHeightSpace, $air.Transition, $air.MieHeight, $air.MieG,
            $air.Intensity, $air.Fog, $air.Sea, $air.Top, $air.Scale, $air.Sun.X, $air.Sun.Y, $air.Sun.Z) | ForEach-Object { & $c $_ }
        $asked.Add([pscustomobject]@{ Name = $name; File = (Resolve-Path $file).Path
            Text = "ground=$((Resolve-Path $file).Path);level=$(Says $of 'DefaultSurfaceTemperature' 'Cozy');gravity=$(Says $of 'SurfaceGravity' '1');density=$(Says $of 'Atmosphere/Density' '1');limit=$(Says $of 'Atmosphere/LimitAltitude' '2');hillmin=$($hills.Min);hillmax=$($hills.Max);sky=$($numbers -join ' ');days=$(& $c $Days)" })
    }
}

$table = New-Object Collections.Generic.List[string]
$faults = 0
$ran = 0
$methods = @()
if ($First) { $methods += "FirstSeconds" }
if ($Coarse) { $methods += "GroundTaken" }
if (-not $methods.Count) { $methods += "WeatherOf" }
foreach ($one in $asked) {
    foreach ($size in $sizes) {
        $text = $one.Text
        if ($size -gt 0) { $text += ";radius=$($size.ToString('R', $inv))" }
        foreach ($method in $methods) {
            if ($method -eq "GroundTaken" -and -not (Test-Path ($one.File -replace "\.ground$", ".coarse.ground"))) { Write-Output "  ($($one.Name): no coarse ground in that folder; save the grounds with -Stages)"; continue }
            $said = @(([string]$map.GetMethod($method, $static).Invoke($null, @([string]$text))) -split "`n" | Where-Object { $_ })
            $ran++
            $faults += @($said | Where-Object { $_ -match "^\s*FAULT" }).Count
            $said | ForEach-Object { Write-Output $_ }
            $table.AddRange([string[]]@($said | Where-Object { $_ -match "^\|" }))
        }
    }
}

if ($table.Count) {
    Write-Output ""
    Write-Output "| planet | air | clear | scattered | broken | overcast | fog | drizzle | steady rain | showers | thunder | mean C | cover | high cloud | dust blows | wind m/s | of what falls, snow % | lows |"
    Write-Output "|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|"
    $table | ForEach-Object { Write-Output $_ }
}

if ($ran -and -not $faults) { Write-Output "WEATHER LIST PASSED ($ran runs)" } else { Write-Output "WEATHER LIST FAILED ($faults faults in $ran runs)"; exit 1 }
