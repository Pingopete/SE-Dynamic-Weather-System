# The planet as a weather satellite has it: runs the weather on the EarthLike planet's ground for some weeks with any settings, many runs side by side on the processor, and gives for each
#   numbers.csv   everything counted, by belt of latitude, height and kind of ground (run,place,what,value);  told.txt  the same as tables to read, with how long it took
#   disc.png      the whole disc from 6.61 radii from the planet's middle over its equator, both sides, as it looks and by what the cloud is (a sketch from the very cells that the game draws, on the processor)
#   hours.png     several moments in a row, for how things move;   map.png  flat maps of the mean of the whole run
#   a.weather, b.weather (the weather itself at the moments of the two discs) and places.txt (its oddest clouds, largest towers and anvils), for the real drawing
# and for all of them together, in the folder of the runs: TABLE.md and table.csv (a row a run), AGAINST-THE-EARTH.md (each run by the rows of the yardstick, earth-yardstick.csv beside the brief, with what is outside), all-looks.png and all-kinds.png. (SatelliteView.cs and Satellite.cs. Test code: the game never asks for it.)
#
#   satellite.ps1 -Out <folder> -Runs "ones; windy: wind=2; owner: owner; owner-calm: owner, wind=1, lid=1"
#       Runs with ; between: a name, and after a colon its settings. The word owner begins from the owner's settings (-OwnerFile), otherwise it begins from the built-in ones. Names of settings: as in settings.txt (modelWind), or short:
#       The runs are of the new weather; new=0 for the one from before it. (Under the new one ten of the sliders work by a curve, as in the menu: SettingCurve.)
#       moisture rain wind heat high dust spin rising instability lid lows lowsize lowstrength size life depth   (rising: Heaps and showers; instability: Thunderstorms; size, life: Cloud size, Cloud life)
#       and AirRules.NightKept and the like: a number of the model itself, for trying another (AirModel.cs)
#   satellite.ps1 -Out <folder> -File runs.txt      the same from a file, a run to a line (# begins a remark)
#   satellite.ps1 -Out <folder> -Sweep "wind=0,0.5,1.5,2,3; lid=0,3" [-From owner]     a run for each value by itself, beside the run it begins from
#   ... -Seeds "5,6,7"                              each run with each of these weathers (name, name.s6, name.s7), and in the tables their mean beside them
#   satellite.ps1 -Out <folder> -Table              runs nothing: writes the table and the sheets again from all the runs that are in the folder
#   satellite.ps1 -Real <folder of a run> [-Views "a disc,a odd1,a anvil1,b tower2"]    the real cloud drawing of a run's kept weather: the disc (with the cheap view beside it, and in numbers how far they agree), or one of
#       the places in its places.txt from near by. (-Radii: the disc from nearer.) On the graphics card when it is started through card.ps1 (one job at a time, never while the game runs), otherwise on the processor, which takes many minutes.
#   satellite.ps1 -Spires <folder of a run>     counts, among the very columns that are drawn, the thin ones that stand by themselves at the run's two kept moments, and adds the worst to its places.txt as spire1 and on. (`spiky` and
#       `tilted` in the tables go by the cell's own height, width and lean, which its rule holds under those marks: they can not find a thin column of a cell, or a thin lobe of a sheet. Satellite.Spires.cs.)
#   satellite.ps1 -TakeUp <a run's a.weather> [-Hours 24]     takes a kept weather up, of this build or an older one, with its run's settings, goes on with it, and says by how much it moves at each step and how it comes round
#
#   satellite.ps1 -Anvils <folder of a run> [-Minutes 60] [-Out <folder>]     whether the anvils of its storms hang on their towers, by the age of the storm; and each look at each storm as a table in -Out
#
# -Days 21: the planet's own days of two hours that are counted. -Hours 6: hours of the weather that are followed step by step after that. -Atonce 8: runs side by side. -Threads 1: for the model, in each run. -Seed 5.
# -Lon 0: degrees, what the satellite hangs over. -Frames 12 -Gap 10: of hours.png, minutes between two. -Again: also runs that are there already (otherwise they are passed over).
# The planet is the made-up one of the other checks (radius 60 km) with the EarthLike ground on it; the sun goes round in two hours.
param(
    [string]$Out = "",
    [string]$Runs = "",
    [string]$File = "",
    [string]$Sweep = "",
    [string]$From = "",
    [switch]$Table,
    [string]$Real = "",
    [string]$Spires = "",
    [string]$TakeUp = "",
    [string]$Views = "a disc",
    [string]$Anvils = "",           # (a run's folder: how its storms' anvils hang on their towers, -Minutes from each of its two moments; AnvilCheck.cs)
    [double]$Minutes = 60,
    [string]$Draw = "",             # (with -Real: with which draw settings. owner: as he plays; built-in: as they come; nothing: finer than either, for shapes. Or name=value pairs)
    [string]$Storms = "",           # (with -Real: pictures of storms, each as "name: a, storm=1.2 -30.5, minutes=20, off=14000, up=3000, side=90; name2: ..."; WeatherMap.AnvilEye. They go to -Out)
    [double]$Days = 21,
    [double]$Hours = 6,
    [int]$Every = 10,
    [int]$Atonce = 8,
    [int]$Threads = 1,
    [double]$Radius = 0,            # (of the planet, metres: 0 is the 60 km one. Say the same again with -Anvils and -Real for its runs)
    [int]$Seed = 5,
    [string]$Seeds = "",
    [double]$Lon = 0,
    [int]$Frames = 12,
    [double]$Gap = 10,
    [int]$Side = 680,
    [switch]$Again,
    [string]$Set = "",              # (with -Real: name=value pairs of test fields, as Sky.TestBig=2)
    [double]$Radii = 6.61,          # (with -Real: how far from the planet's middle the disc is seen from. From 6.61 the real drawing lays all but the widest cloud out evenly; from about 2.2 it draws the storms one by one.)
    [double]$Off = 0,               # (with -Real: how far from a place it is seen from, metres; 0: by its size, 5 to 16 km)
    [double]$Lens = 0,              # (with -Real: a lens of its own, as 1; for looking down from a ship: -Radii 1.33 -Lens 1)
    [string]$Name = "",             # (with -Real: put behind the names of the pictures)
    [string]$Look = "",             # (with -Real: settings put on after the run's own, name=value with a comma between: how it is drawn, not what the weather is)
    [string]$Each = "",             # (with -Real: several pictures of the same views in one go, name|look|set|radii|lens with ; between: each begins afresh from the run's own settings)
    [string]$OwnerFile = "",
    [string]$Yardstick = "",
    [string]$Ground = "",
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$One = ""               # (a run's folder, with its settings.txt in it: this process is that run)
)

$ErrorActionPreference = "Stop"
$inv = [Globalization.CultureInfo]::InvariantCulture
$night = Join-Path $PSScriptRoot "..\.."
if (-not $Ground) { $Ground = Join-Path $night "scratch\model\ground\EarthLike.ground" }
if (-not $OwnerFile) { $OwnerFile = Join-Path $night "..\Weather Surfaces\docs-research\refactor\globe\settings-owner-22dec.txt" }
if (-not $Yardstick) { $Yardstick = Join-Path $night "..\Weather Surfaces\docs-research\refactor\globe\earth-yardstick.csv" }

# ---- the plugin, without the game --------------------------------------------------------------------------------------
function Open-Plugin {
    # (No pop-up from Windows if this process dies, and the game's assemblies found by compiled code and not by a script block: see storm-check.ps1.)
    Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
    [WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
    Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection; using System.Collections.Generic;
public static class WsTestResolver {
    public static string Bin; static readonly Dictionary<string, Assembly> Cache = new Dictionary<string, Assembly>();
    public static void Install() { AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
        string name = new AssemblyName(e.Name).Name; Assembly a;
        lock (Cache) {
        if (Cache.TryGetValue(name, out a)) return a;
        Cache[name] = null;
        string p = Path.Combine(Bin, name + ".dll");
        if (File.Exists(p)) { a = Assembly.LoadFrom(p); Cache[name] = a; }
        return a; } }; }
}
"@
    [WsTestResolver]::Bin = $GameBin
    [WsTestResolver]::Install()
    foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "VRage.Math") { [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null }
    Add-Type -AssemblyName System.Drawing
    $script:plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
    $script:all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
    $script:sky = $plugin.GetType("WeatherSurfaces.Sky")
    $script:map = $plugin.GetType("WeatherSurfaces.WeatherMap")
    if ($Radius -gt 0) { $sky.GetField("TestRadius", $all).SetValue($null, [single]$Radius) }
    $sky.GetField("TestGround", $all).SetValue($null, (Resolve-Path $Ground).Path)
    # (Shaders are read from this copy's own store, and what has to be built is put there and nowhere else.)
    $plugin.GetType("WeatherSurfaces.ShaderBin").GetField("_folder", $all).SetValue($null, [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot "..\obj\test-shaders")).FullName)
}
function Use-Settings([string]$file) {
    $apply = $plugin.GetType("WeatherSurfaces.Settings").GetMethod("Apply", $all)
    foreach ($line in Get-Content $file) {
        $at = $line.IndexOf("=")
        if ($at -gt 0 -and $line -cmatch "^AirRules\.(\w+)=(.*)$") { $f = $plugin.GetType("WeatherSurfaces.AirRules").GetField($Matches[1], $all); if (-not $f) { throw "there is nothing called $line" }; $f.SetValue($null, [single]::Parse($Matches[2], $inv)); continue }
        if ($at -gt 0 -and -not $line.StartsWith("#")) { $apply.Invoke($null, @($line.Substring(0, $at).Trim(), $line.Substring($at + 1).Trim())) | Out-Null }
    }
}

# ---- one run -------------------------------------------------------------------------------------------------------------
if ($One) {
    (Get-Process -Id $PID).PriorityClass = "BelowNormal"
    Open-Plugin
    Use-Settings (Join-Path $One "settings.txt")
    $asked = "into=$One;name=$(Split-Path $One -Leaf);days=$($Days.ToString($inv));hours=$($Hours.ToString($inv));every=$Every;threads=$Threads;seed=$Seed;lon=$($Lon.ToString($inv));frames=$Frames;gap=$($Gap.ToString($inv));side=$Side"
    Write-Output ([string]$map.GetMethod("Satellite", $all).Invoke($null, @([string]$asked)))
    Write-Output "RUN DONE"
    exit 0
}

# ---- thin pillars that stand by themselves --------------------------------------------------------------------------------
if ($Spires) {
    $Spires = (Resolve-Path $Spires).Path
    (Get-Process -Id $PID).PriorityClass = "BelowNormal"
    Open-Plugin
    Use-Settings (Join-Path $Spires "settings.txt")
    Write-Output ([string]$map.GetMethod("SatelliteSpires", $all).Invoke($null, @([string]"folder=$Spires")))
    exit 0
}

# ---- a kept weather gone on with -----------------------------------------------------------------------------------------
if ($TakeUp) {
    (Get-Process -Id $PID).PriorityClass = "BelowNormal"
    $TakeUp = (Resolve-Path $TakeUp).Path
    Open-Plugin
    Use-Settings (Join-Path (Split-Path $TakeUp) "settings.txt")
    Write-Output ([string]$map.GetMethod("SatelliteTakenUp", $all).Invoke($null, @([string]"state=$TakeUp;hours=$($Hours.ToString($inv))")))
    exit 0
}

# ---- the anvils of a run's storms, followed through their lives --------------------------------------------------------------
if ($Anvils) {
    (Get-Process -Id $PID).PriorityClass = "BelowNormal"
    $Anvils = (Resolve-Path $Anvils).Path
    Open-Plugin
    Use-Settings (Join-Path $Anvils "settings.txt")
    foreach ($which in "a", "b") {
        $file = if ($Out) { New-Item -ItemType Directory -Force $Out | Out-Null; ";into=$(Join-Path (Resolve-Path $Out).Path "$(Split-Path $Anvils -Leaf)-$which.tsv")" } else { "" }
        Write-Output "== $(Split-Path $Anvils -Leaf), moment $which and $Minutes minutes on"
        Write-Output ([string]$map.GetMethod("AnvilTell", $all).Invoke($null, @([string]"state=$(Join-Path $Anvils "$which.weather");minutes=$($Minutes.ToString($inv))$file")))
    }
    exit 0
}

# ---- the real drawing of a kept moment ------------------------------------------------------------------------------------
if ($Real) {
    $Real = (Resolve-Path $Real).Path
    $card = $env:WS_CARD -eq "held"         # (card.ps1 holds the card's turn, and is the one place that knows whether the card may be used at all)
    (Get-Process -Id $PID).PriorityClass = "BelowNormal"
    Open-Plugin
    foreach ($round in $(if ($Each) { $Each -split ";" | ForEach-Object { $_.Trim() } | Where-Object { $_ } } else { "" })) {
    if ($round) { $Name, $Look, $Set, $r1, $l1 = ($round -split "\|") + @("", "", "", "", ""); $Name = "-" + $Name.Trim(); if ($r1) { $Radii = [double]::Parse($r1, $inv) }; if ($l1) { $Lens = [double]::Parse($l1, $inv) } }
    Use-Settings (Join-Path $Real "settings.txt")
    $apply = $plugin.GetType("WeatherSurfaces.Settings").GetMethod("Apply", $all)
    $apply.Invoke($null, @("cloudScale", "2")) | Out-Null       # (from far it is the fine detail that counts)
    $apply.Invoke($null, @("cloudFrames", "1")) | Out-Null
    if ($Draw -eq "built-in") { $apply.Invoke($null, @("cloudScale", "5.7879")) | Out-Null }
    elseif ($Draw -eq "owner") { $Draw = "cloudDrawNew=1,flatFarCloud=2,cloudScale=8" }
    foreach ($pair in ($Draw -split "," | Where-Object { $_ -match "=" })) { $k, $v = $pair.Split("="); $apply.Invoke($null, @($k.Trim(), $v.Trim())) | Out-Null }
    # (-Look owner,...: how the owner has cloud and air drawn, and nothing of what they have set for the weather.)
    foreach ($pair in ($Look -split "," | Where-Object { $_ } | ForEach-Object { if ($_.Trim() -eq "owner") { Get-Content $OwnerFile | Where-Object { $_ -match "=" -and $_ -notmatch "^(#|model|global|newWeather|weather|wxCell|cloudFrames)" } } else { $_ } })) { $n, $v = $pair.Trim().Split("="); $apply.Invoke($null, @($n, $v)) | Out-Null }
    foreach ($pair in @("TestTrue=1", "TestScreen=1", "TestLess=0", "TestBig=$(if ($card) { 3 } else { 1 })", "TestHardware=$(if ($card) { 1 } else { 0 })") + @($Set -split "," | Where-Object { $_ } | ForEach-Object { $_ -replace "^Sky\.", "" })) {
        $n, $v = $pair.Trim().Split("="); $f = $sky.GetField($n, $all)
        if (-not $f) { throw "there is nothing called Sky.$n" }
        $f.SetValue($null, [Convert]::ChangeType($v, $f.FieldType, $inv))
    }
    if ($Each) { Write-Output "== $round" }
    $plugin.GetType("WeatherSurfaces.Tour").GetField("Rounds", $all).SetValue($null, [int]24)
    $places = @{}
    if (Test-Path (Join-Path $Real "places.txt")) { foreach ($line in Get-Content (Join-Path $Real "places.txt")) { $w = $line -split " "; $places["$($w[0]) $($w[1])"] = $line } }
    Write-Output $(if ($card) { "(drawn on the graphics card)" } else { "(drawn by the processor)" })
    foreach ($storm in ($Storms -split ";" | ForEach-Object { $_.Trim() } | Where-Object { $_ })) {
        $name, $rest = $storm -split ":", 2
        $which, $more = $rest.Trim() -split " *, *"
        New-Item -ItemType Directory -Force $Out | Out-Null
        $path = Join-Path (Resolve-Path $Out).Path "$name.png"
        $began = Get-Date
        $said = [string]$map.GetMethod("SatelliteReal", $all).Invoke($null, @([string]"state=$(Join-Path $Real "$which.weather");what=$name;path=$path;$($more -join ';')"))
        Write-Output ("{0}: {1} ({2:0} s)" -f $name, (($said -split "`n" | Where-Object { $_ -match "^ok|^failed|\d ms\b|the card's clock" }) -join "; "), ((Get-Date) - $began).TotalSeconds)
    }
    if ($Storms) { exit 0 }
    foreach ($view in ($Views -split "," | ForEach-Object { $_.Trim() } | Where-Object { $_ })) {
        $which, $what = $view -split " +"
        if (-not $what) { $what = $which; $which = "a" }
        $near = if ($what -eq "disc" -and $Radii -ne 6.61) { "-from$($Radii.ToString($inv))" } else { "" }
        $path = Join-Path $Real "real-$which-$what$near$Name.png"
        $asked = "state=$(Join-Path $Real "$which.weather");what=$what;path=$path;from=$($Radii.ToString($inv));lens=$($Lens.ToString($inv));lon=$(($Lon + $(if ($which -eq 'b') { 180 } else { 0 })).ToString($inv))"
        if ($what -ne "disc") {
            $line = $places["$which $what"]
            if (-not $line) { Write-Output "${view}: there is no such place in places.txt"; continue }
            $w = $line -split " "; $of = @{}; for ($k = 4; $k -lt $w.Count - 1; $k++) { if ($w[$k] -match "^[a-z]" -and -not $of.ContainsKey($w[$k])) { $of[$w[$k]] = $w[$k + 1] } }
            $middle = [double]::Parse($of["base"], $inv) + 0.45 * [double]::Parse($of["height"], $inv)
            $away = if ($Off -gt 0) { $Off } else { [Math]::Min([Math]::Max(1.6 * [double]::Parse($of["height"], $inv) + 2.2 * [double]::Parse($of["half-width"], $inv), 5000), 16000) }
            $asked += ";way=$($w[2]) $($w[3]);height=$($middle.ToString($inv));lean=$($w[-3]),$($w[-2]),$($w[-1]);off=$($away.ToString($inv))"
            Write-Output $line
        }
        $began = Get-Date
        $said = [string]$map.GetMethod("SatelliteReal", $all).Invoke($null, @([string]$asked))
        Write-Output ("{0}: {1} ({2:0} s)" -f $view, (($said -split "`n" | Where-Object { $_ -match "^ok|^failed|^the cheap" }) -join "; "), ((Get-Date) - $began).TotalSeconds)
    }
    }
    exit 0
}

# ---- many runs -------------------------------------------------------------------------------------------------------------
if (-not $Out) { throw "Give -Out, the folder for the runs." }
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$short = @{ new = "newWeatherTrial"; moisture = "modelMoisture"; rain = "modelRain"; wind = "modelWind"; heat = "modelHeat"; high = "modelHigh"; dust = "modelDust"; spin = "modelSpin"; rising = "modelRising"; instability = "modelInstability"; lid = "modelLid"
    lows = "modelLowsLikely"; lowsize = "modelLowsSize"; lowstrength = "modelLowsStrength"; size = "wxCellSize"; life = "wxCellLife"; depth = "weatherDepth" }
$lines = @()
if ($File) { $lines += Get-Content $File }
if ($Runs) { $lines += $Runs -split ";" }
if ($Sweep) {
    $begin = if ($From) { $From } else { "ones" }
    $lines += $(if ($From) { "${From}: $From" } else { "ones" })
    foreach ($s in ($Sweep -split ";" | Where-Object { $_.Trim() })) {
        $n, $v = $s.Trim() -split "="
        foreach ($at in ($v -split ",")) { $lines += "$(if ($From) { "$From-" })$($n.Trim())-$($at.Trim()): $(if ($From) { "$From, " })$($n.Trim())=$($at.Trim())" }
    }
}
$wanted = New-Object Collections.Generic.List[string]
$seedOf = @{}
$many = @(if ($Seeds) { $Seeds -split "," | ForEach-Object { [int]$_ } } else { $Seed })
foreach ($line in $lines) {
    $line = ($line -replace "#.*$", "").Trim()
    if (-not $line) { continue }
    $name, $what = $line -split ":", 2
    $name = $name.Trim() -replace "[^\w.\-]", "_"
    $text = @("# $line", "newWeatherTrial=1")      # (new=0: the weather from before it)
    foreach ($pair in ("$what" -split "," | ForEach-Object { $_.Trim() } | Where-Object { $_ })) {
        if ($pair -eq "owner") { $text += Get-Content $OwnerFile; $text += "newWeatherTrial=1"; continue }
        $k, $v = $pair -split "\s*=\s*"
        $key = if ($short.ContainsKey($k)) { $short[$k] } elseif ($k -cmatch "^(model[A-Z]|wx[A-Z]|weather[A-Z]|newWeatherTrial$|AirRules\.)") { $k } else { throw "there is no setting called '$k' (in '$line')" }
        [void][double]::Parse($v, $inv)
        $text += "$key=$v"
    }
    foreach ($number in $many) {
    $into = Join-Path $Out $(if ($number -eq $many[0]) { $name } else { "$name.s$number" })
    $seedOf[$into] = $number
    if ((Test-Path (Join-Path $into "numbers.csv")) -and -not $Again) { Write-Output "$(Split-Path $into -Leaf): is there already"; continue }
    if ($wanted -contains $into) { throw "two runs are called $name" }
    New-Item -ItemType Directory -Force $into | Out-Null
    Remove-Item (Join-Path $into "numbers.csv") -ErrorAction SilentlyContinue
    [IO.File]::WriteAllLines((Join-Path $into "settings.txt"), [string[]]$text)
    $wanted.Add($into)
    }
}

$failed = 0
if (-not $Table -and $wanted.Count) {
    # (While the owner plays, no more than a watcher would let run anyway.)
    $plays = Get-Process Legacy, SpaceEngineers -ErrorAction SilentlyContinue
    if ($plays -and $Atonce -gt 4) { Write-Output "the game is running: 4 at a time"; $Atonce = 4 }
    $began = Get-Date
    $going = @{}
    # (The plugin as it is now, for all of these runs: whoever builds meanwhile changes nothing under them. It is kept with them, so that they can be made again.)
    $used = Join-Path $Out ("plugin-" + $began.ToString("MMdd-HHmmss") + ".dll")
    Copy-Item $PluginDll $used
    foreach ($into in $wanted) { Add-Content (Join-Path $into "settings.txt") "# run with $(Split-Path $used -Leaf), days $Days, hours $Hours, seed $($seedOf[$into])" }
    $queue = New-Object Collections.Generic.Queue[string] (, [string[]]$wanted.ToArray())
    while ($queue.Count -or $going.Count) {
        while ($queue.Count -and $going.Count -lt $Atonce) {
            $into = $queue.Dequeue()
            $words = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -One `"$into`" -Days $($Days.ToString($inv)) -Hours $($Hours.ToString($inv)) -Every $Every -Threads $Threads -Seed $($seedOf[$into]) -Lon $($Lon.ToString($inv)) -Frames $Frames -Gap $($Gap.ToString($inv)) -Side $Side -Radius $($Radius.ToString($inv)) -Ground `"$Ground`" -PluginDll `"$used`" -GameBin `"$GameBin`""
            $p = Start-Process powershell.exe $words -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $into "log.txt") -RedirectStandardError (Join-Path $into "errors.txt")
            [void]$p.Handle
            $going[$into] = @{ P = $p; At = Get-Date }
        }
        Start-Sleep -Milliseconds 500
        foreach ($into in @($going.Keys)) {
            $p = $going[$into].P
            $minutes = ((Get-Date) - $going[$into].At).TotalMinutes
            if (-not $p.HasExited -and $minutes -gt 60) { & taskkill.exe /PID $p.Id /T /F | Out-Null; $p.WaitForExit(5000) | Out-Null }
            if (-not $p.HasExited) { continue }
            $going.Remove($into)
            if (Test-Path (Join-Path $into "numbers.csv")) { Write-Output ("{0}: done in {1:0.0} minutes" -f (Split-Path $into -Leaf), $minutes); Remove-Item (Join-Path $into "errors.txt") -ErrorAction SilentlyContinue }
            else { $failed++; Write-Output ("{0}: FAILED after {1:0.0} minutes: {2}" -f (Split-Path $into -Leaf), $minutes, ((Get-Content (Join-Path $into "errors.txt") -ErrorAction SilentlyContinue | Select-Object -First 4) -join " ")) }
        }
    }
    Write-Output ("{0} runs in {1:0.0} minutes, {2} at a time" -f $wanted.Count, ((Get-Date) - $began).TotalMinutes, $Atonce)
}

# ---- all of them side by side ------------------------------------------------------------------------------------------------
$columns = @(
    @("earth", "rows inside the Earth's range", "0"),
    @("clear %", "clear %", "0"), @("low cloud %", "low %", "0"), @("high cloud %", "high %", "0"), @("scattered heaps %", "scattered %", "0"), @("broken heaps %", "broken %", "0"), @("grey sheet %", "grey sheet %", "0"), @("rain sheet %", "rain sheet %", "0.0"), @("showers %", "showers %", "0.0"), @("thunder %", "thunder %", "0.00"),
    @("towers at a time", "towers", "0"), @("storms at a time", "storms", "0"), @("anvils at a time", "anvils", "0"), @("anvils within 30 degrees %", "of them within 30 deg %", "0"), @("anvils beyond 45 degrees %", "beyond 45 deg %", "0"), @("anvils on mountains %", "on mountains %", "0"), @("anvil half length km 1 in 20", "anvil reaches km 1 in 20", "0"),
    @("spiky at a time", "spiky", "0.0"), @("tilted at a time", "tilted", "0.0"), @("over the ceiling at a time", "over the ceiling", "0.0"), @("height to width 1 in 20", "height/width 1 in 20", "0.00"), @("lean degrees 1 in 20", "lean 1 in 20", "0"), @("top over low ground km most", "highest top km", "0.0"), @("steep sheet %", "steep sheet %", "0.0"),
    @("lows at a time", "lows", "0.0"), @("lows last days", "last days", "0.0"), @("lows path radii", "go radii", "0.00"), @("towers with anvils last min", "storm lasts min", "0"), @("anvils last min", "anvil lasts min", "0"), @("cells off the wind m/s 1 in 20", "cells slide off the wind m/s 1 in 20", "0"), @("patches wide km", "cloud patch km", "0"))
# (The mean of one run's weathers, or of all it has: name, name.s6, name.s7.)
function Get-Mean($lists) { $sum = @{}; $of = @{}; foreach ($l in $lists) { foreach ($k in $l.Keys) { $v = 0.0; if ($l[$k] -and [double]::TryParse($l[$k], [Globalization.NumberStyles]::Float, $inv, [ref]$v)) { $sum[$k] += $v; $of[$k]++ } } }; $mean = @{}; foreach ($k in $sum.Keys) { $mean[$k] = ($sum[$k] / $of[$k]).ToString("R", $inv) }; $mean }
$rows = @(); $csv = @("run," + (($columns | ForEach-Object { $_[0] }) -join ","))
$folders = @(Get-ChildItem $Out -Directory | Where-Object { Test-Path (Join-Path $_.FullName "numbers.csv") } | Sort-Object { (Get-Item (Join-Path $_.FullName "settings.txt")).LastWriteTime }, Name)
$yard = if (Test-Path $Yardstick) { @(Import-Csv $Yardstick -Encoding UTF8 | Where-Object { $_.ours_from }) } else { @() }
$all1 = @(); $weathers = @{}
foreach ($f in $folders) {
    $got = @{}; $earth = @{}
    foreach ($line in [IO.File]::ReadLines((Join-Path $f.FullName "numbers.csv"))) { $w = $line.Split(","); if ($w[1] -eq "planet") { $got[$w[2]] = $w[3] } }
    if (Test-Path (Join-Path $f.FullName "earth.csv")) { foreach ($line in [IO.File]::ReadLines((Join-Path $f.FullName "earth.csv"))) { $w = $line.Split(","); if ($w[0] -ne "no") { $earth[$w[0]] = $w[1] } } }
    $row = @{ Name = $f.Name; Got = $got; Earth = $earth }
    $all1 += $row
    $basis = $f.Name -replace "\.s\d+$", ""
    if (-not $weathers[$basis]) { $weathers[$basis] = @() }
    $weathers[$basis] += $row
}
$shown = @()
foreach ($row in $all1) {
    $shown += $row
    $basis = $row.Name -replace "\.s\d+$", ""
    if ($weathers[$basis].Count -gt 1 -and $weathers[$basis][-1].Name -eq $row.Name) { $shown += @{ Name = "$basis, mean of $($weathers[$basis].Count)"; Got = (Get-Mean ($weathers[$basis] | ForEach-Object { $_.Got })); Earth = (Get-Mean ($weathers[$basis] | ForEach-Object { $_.Earth })) } }
}
function Test-Inside($y, $value) { $v = [double]::Parse($value, $inv); $v -ge [double]::Parse($y.ours_from, $inv) - 1e-9 -and $v -le [double]::Parse($y.ours_to, $inv) + 1e-9 }
foreach ($row in $shown) {
    $got = $row.Got
    $can = @($yard | Where-Object { $row.Earth[$_.no] }); $in = @($can | Where-Object { Test-Inside $_ $row.Earth[$_.no] }).Count
    $got["earth"] = $in.ToString($inv)
    $row.Of = $can.Count
    $rows += "| $($row.Name) | " + (($columns | ForEach-Object { if ($got[$_[0]]) { [double]::Parse($got[$_[0]], $inv).ToString($_[2], $inv) } else { "-" } }) -join " | ") + " |"
    $csv += ($row.Name -replace ",", "") + "," + (($columns | ForEach-Object { $got[$_[0]] }) -join ",")
}
if ($rows.Count) {
    $head = @(("| run | " + (($columns | ForEach-Object { $_[1] }) -join " | ") + " |"), ("|---|" + ("---|" * $columns.Count)))
    [IO.File]::WriteAllLines((Join-Path $Out "TABLE.md"), [string[]]($head + $rows))
    [IO.File]::WriteAllLines((Join-Path $Out "table.csv"), [string[]]$csv)
    if ($yard.Count) {
        # (With many weathers only their means, or the table is too wide to read.)
        $lay = @($shown | Where-Object { $b = $_.Name -replace ",.*$", "" -replace "\.s\d+$", ""; $_.Name -match ", mean of" -or @($weathers[$b]).Count -lt 2 })
        $text = @("# Each run against the Earth's yardstick", "", "The ranges are ``ours`` of ``earth-yardstick.csv`` (why: EARTH.md there). **Bold**: outside it. Rows a run cannot give are left out. Cloud share is low and high cloud together.", "Storms are cells with lightning (charge over 0.03), storm systems are anvils (amount over 0.3), heaps for E58 to E60 are the medium and large cells.", "",
            ("| No. | what | range | " + (($lay | ForEach-Object { $_.Name }) -join " | ") + " |"), ("|---|---|---|" + ("---|" * $lay.Count)))
        foreach ($y in $yard) {
            if (-not @($lay | Where-Object { $_.Earth[$y.no] }).Count) { continue }
            $text += "| $($y.no) | $($y.what) | $($y.ours_from) to $($y.ours_to) | " + (($lay | ForEach-Object { $v = $_.Earth[$y.no]; if (-not $v) { "-" } else { $n = [double]::Parse($v, $inv); $t = $n.ToString($(if ([Math]::Abs($n) -ge 20) { "0" } elseif ([Math]::Abs($n) -ge 2) { "0.0" } else { "0.00#" }), $inv); if (Test-Inside $y $v) { $t } else { "**$t**" } } }) -join " | ") + " |"
        }
        $text += "| | inside, of the rows given | | " + (($lay | ForEach-Object { "$($_.Got['earth']) of $($_.Of)" }) -join " | ") + " |"
        [IO.File]::WriteAllLines((Join-Path $Out "AGAINST-THE-EARTH.md"), [string[]]$text)
    }
    Open-Plugin
    $gather = $plugin.GetType("WeatherSurfaces.SatelliteSheets").GetMethod("Gather", $all)
    $paths = [string[]]($folders | ForEach-Object { [string](Join-Path $_.FullName "disc.png") })
    $says = [string[]]($folders | ForEach-Object { [string]([IO.File]::ReadAllLines((Join-Path $_.FullName "told.txt"))[0] -replace "^# ", "") })
    # (Of each disc.png the upper row, how it looks, or the lower, what it is. Both at the size it has.)
    $size = [Drawing.Image]::FromFile($paths[0]); $w = $size.Width; $s = ($w - 24) / 2; $size.Dispose()
    $across = if ($folders.Count -gt 12) { 4 } elseif ($folders.Count -gt 6) { 3 } else { 2 }
    $gather.Invoke($null, @([string[]]$paths, [string[]]$says, [string]"how it looks from the satellite: both sides of the planet at 14:00", [string](Join-Path $Out "all-looks.png"), [int]$across, [int]720, [int]$w, [int]($s + 8), [int]0, [int]62)) | Out-Null
    $gather.Invoke($null, @([string[]]$paths, [string[]]$says, [string]"what the cloud is (colours as under each disc.png)", [string](Join-Path $Out "all-kinds.png"), [int]$across, [int]720, [int]$w, [int]($s + 8), [int]0, [int](62 + $s + 8))) | Out-Null
    Write-Output "the table: $(Join-Path $Out 'TABLE.md'), and AGAINST-THE-EARTH.md; the sheets: all-looks.png and all-kinds.png beside it"
}
if ($failed) { exit 1 }
