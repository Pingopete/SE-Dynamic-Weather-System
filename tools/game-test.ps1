# A test inside the real game that runs by itself: it starts the game, walks through the scenes of a list, takes pictures and times, ends the game, and says PASSED or FAILED in its last line.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\game-test.ps1 [-Scenes <file>] [-World <folder, or the name of a world>] [-Out <folder>] [-Minutes <at most>]
#
# The game is started the way the player starts it, through Pulsar, but everything it writes to is ours:
#   - its data folder is a room of our own (the game's own switch -appdata), with a copy of the player's settings and of ONE world. The player's worlds, settings, last session, pictures and logs are read and never written;
#   - Pulsar is a copy too, with the build under test in it and, unless -Plugins says otherwise, with no other plugin but the one that keeps the game from sending its statistics;
#   - the game runs inside a Windows job object: what this script ends is what it has started, and nothing else; and if this script dies, the game goes with it.
# The plugin finds out that it is a test by an order file in that room (GameTest.cs), which is taken away as soon as it is read. Nothing of all this changes how the player's own game starts, whenever the PC goes down.
#
# It does not start the game, says so and ends with code 9, if: the owner's word is not there (the file game-open.txt beside card.ps1, its first line the time until which it holds); Steam is not running; a game is running;
# the card is closed; somebody has used the mouse or the keyboard in the last ten minutes (-OwnerKnows: they know). It holds the card the whole time by the same lock as card.ps1, so that everybody else's jobs wait.
#
# What it leaves in -Out: table.txt and table.csv (a line for each scene), parts.csv (the card's time of each part of our drawing), status.txt (what the plugin's menu says on its status page in each scene), the pictures, progress.txt, verdict.txt, machine.csv (the card's memory and how busy the processor was), game.log, pulsar.log, and errors.txt (the
# lines of our log that are errors).
# -StandIn <well|fails|hang|crash|stays|deaf> runs everything but the game: a small program takes its place (tools\gametest-check.ps1 uses it). It needs none of the permissions above.
param(
    [string]$Scenes = (Join-Path $PSScriptRoot "game-test-scenes.txt"),
    [string]$World = "Star System 2026-12-12 18-16",
    [string]$Out = "",
    [double]$Minutes = 15,
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$Set = "",                  # settings for the whole test, over those of the scenes file: key:value,key:value
    [string[]]$Plugins = @(),           # more plugins of the player's, by their Id in Pulsar's list; the one word own: all they have switched on (Realistic Sound Plus is never among them: it writes into the player's folder)
    [string]$Room = "",                 # the test's own folder (2 GB, kept from one test to the next); in the scratch folder of these copies if not given
    [string]$Night = "",                # the folder of card.ps1
    [string]$Pulsar = (Join-Path ([Environment]::GetFolderPath("Desktop")) "pulsar"),
    [string]$GameBin = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Bin64",
    [string]$GameData = (Join-Path $env:APPDATA "SpaceEngineers"),      # the player's data folder: read, never written
    [string]$StandIn = "",
    [switch]$OwnerKnows,
    [switch]$Prepare                    # do everything up to the start, and then say what would be started
)
$ErrorActionPreference = "Stop"
$from = Get-Date
function Say([string]$line) { Write-Output ("{0:HH:mm:ss}  {1}" -f (Get-Date), $line) }
function Refuse([string]$why) { Write-Output "GAME TEST NOT RUN: $why"; exit 9 }
$real = -not $StandIn -and -not $Prepare

# ---- where everything is ----------------------------------------------------------------------------------------------

function Find-Up([string]$tail) {
    $at = $PSScriptRoot
    while ($at) { $p = Join-Path $at $tail; if (Test-Path $p) { return (Resolve-Path $p).Path }; $at = Split-Path $at -Parent }
    return ""
}
if (-not $Night) { $Night = Find-Up "docs-research\tools\night"; if (-not $Night) { $Night = Find-Up "Weather Surfaces\docs-research\tools\night" } }
if (-not $Room) { $Room = Find-Up "WS-night\scratch"; $Room = if ($Room) { Join-Path $Room "gametest" } else { Join-Path $env:LOCALAPPDATA "WeatherSurfacesGameTest" } }
if (-not (Test-Path $PluginDll)) { Refuse "there is no build at $PluginDll" }
if (-not (Test-Path $Scenes)) { Refuse "there is no list of scenes at $Scenes" }
$PluginDll = (Resolve-Path $PluginDll).Path
$owners = Join-Path $GameData "Saves"
if (-not ([IO.Path]::IsPathRooted($World) -and (Test-Path (Join-Path $World "Sandbox.sbc")))) {
    $found = @(Get-ChildItem $owners -Directory -ErrorAction SilentlyContinue | ForEach-Object { Join-Path $_.FullName $World } | Where-Object { Test-Path (Join-Path $_ "Sandbox.sbc") })
    if ($found.Count -ne 1) { Refuse "there is no world (or more than one) of the name $World" }
    $World = $found[0]
}
$World = (Resolve-Path $World).Path.TrimEnd('\')
$Room = [IO.Path]::GetFullPath($Room)
$data = Join-Path $Room "data"; $loader = Join-Path $Room "pulsar"; $ours = Join-Path $data "WeatherSurfaces"
foreach ($theirs in $GameData, $Pulsar, $GameBin) {
    if (("$Room\").StartsWith([IO.Path]::GetFullPath($theirs).TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { Refuse "the test's own folder may not lie in one of the player's: $Room" }
}
if (-not $Out) { $Out = Join-Path $Room ("out\{0:yyyy-MM-dd-HHmm}" -f $from) }
$Out = [IO.Path]::GetFullPath($Out)
New-Item -ItemType Directory -Force $Out, $Room | Out-Null
foreach ($old in "verdict.txt", "progress.txt", "table.txt", "table.csv", "parts.csv", "status.txt", "machine.csv", "game.log", "pulsar.log", "errors.txt") { Remove-Item (Join-Path $Out $old) -Force -ErrorAction SilentlyContinue }
Get-ChildItem $Out -Filter "??-*.png" | Remove-Item -Force -ErrorAction SilentlyContinue

# ---- what PowerShell cannot do by itself (tools\GameTestRun.cs) ----------------------------------------------------------

Add-Type -TypeDefinition ([IO.File]::ReadAllText((Join-Path $PSScriptRoot "GameTestRun.cs")))

# ---- may the game be started? ------------------------------------------------------------------------------------------

$plays = if ($Night) { Join-Path $Night "owner-plays.ps1" } else { "" }
if ($plays -and (Test-Path $plays)) { . $plays } elseif ($real) { Refuse "owner-plays.ps1 is not beside card.ps1 (looked in '$Night'): without it the test cannot tell whether a game is running" }
function Test-Until([string]$name) { try { $f = Join-Path $Night $name; return (Test-Path $f) -and ((Get-Date) -lt [datetime](Get-Content $f -TotalCount 1)) } catch { return $false } }
function Test-MayStart {
    if (-not (Test-Until "game-open.txt")) { return "the owner's word that we may start the game is not there (the lead writes it into game-open.txt beside card.ps1: in its first line the time until which it holds)" }
    if (-not (Test-Until "card-open.txt")) { return "the graphics card is closed (card-open.txt)" }
    if (-not (Get-Process steam -ErrorAction SilentlyContinue)) { return "Steam is not running, and starting it is the owner's" }
    $game = Get-AnyGame
    if ($game) { return "a game is running already: $game" }
    $idle = [WsGameRun]::Idle()
    if (-not $OwnerKnows -and $idle -lt 600) { return ("somebody used the mouse or the keyboard {0:0} s ago: the owner is at the PC (-OwnerKnows if they know of it)" -f $idle) }
    return ""
}
if ($real) { $why = Test-MayStart; if ($why) { Refuse $why } }

# ---- one job at a time on the card -------------------------------------------------------------------------------------

function Write-CardLog([string]$what) {
    if (-not $real) { return }
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes(('{0:yyyy-MM-dd HH:mm:ss.f}  {1,6}  {2}' -f (Get-Date), $PID, $what) + "`n")
        $f = New-Object IO.FileStream((Join-Path $Night 'card-log.txt'), [IO.FileMode]::Append, [IO.FileAccess]::Write, [IO.FileShare]::ReadWrite, 4096, [IO.FileOptions]::WriteThrough)
        try { $f.Write($bytes, 0, $bytes.Length); $f.Flush($true) } finally { $f.Dispose() }
    } catch { }
}
$turn = $null; $mine = $false
if ($real -and $env:WS_CARD -ne 'held') {       # (held: somebody runs this through card.ps1, which has the lock already)
    $turn = New-Object Threading.Mutex($false, 'WeatherSurfacesGpu')
    Say "waiting for the card"
    try { $mine = $turn.WaitOne([TimeSpan]::FromMinutes(25)) } catch [Threading.AbandonedMutexException] { $mine = $true }
    if (-not $mine) { Refuse "the card was busy for 25 minutes" }
}

$failures = New-Object Collections.Generic.List[string]
$started = $false; $order = ""; $before = @{}; $folders = @($GameData, $Pulsar, $GameBin)
try {
    if ($real) { $why = Test-MayStart; if ($why) { Refuse $why } }

    # ---- the room: copies of what the game needs, and nothing of the player's written ----------------------------------

    function Copy-Folder([string]$of, [string]$to, [string[]]$more) {
        if (-not (Test-Path $of)) { return }
        & robocopy.exe $of $to /MIR /R:2 /W:1 /NFL /NDL /NJH /NJS /NP /NC /NS @more | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "could not copy $of to $to (robocopy says $LASTEXITCODE)" }
    }
    function Write-Text([string]$file, [string]$text) {
        New-Item -ItemType Directory -Force (Split-Path $file -Parent) | Out-Null
        [IO.File]::WriteAllText($file, $text, (New-Object Text.UTF8Encoding($false)))
    }

    Say "the test's own folder: $Room"
    foreach ($folder in $folders) { $before[$folder] = [WsGameRun]::List($folder) }
    $many = (($before.Values | ForEach-Object { $_.Count }) | Measure-Object -Sum).Sum
    Say "noted down how $many files of the owner's are now"

    # Our small program: it asks the plugin whether the order is good, and stands in for the game.
    $program = Join-Path $Room "program\WsGameTest.exe"
    New-Item -ItemType Directory -Force (Split-Path $program -Parent) | Out-Null
    Remove-Item $program -Force -ErrorAction SilentlyContinue
    Add-Type -OutputType ConsoleApplication -OutputAssembly $program -ReferencedAssemblies System, System.Core -TypeDefinition ([IO.File]::ReadAllText((Join-Path $PSScriptRoot "GameTestProgram.cs")))
    $env:WS_PLUGIN = $PluginDll; $env:WS_GAMEBIN = $GameBin; $env:WS_STANDIN = $StandIn

    # Pulsar, with the build under test as its plugin, and its list of plugins taken for fresh, so that it does not go and fetch anything.
    Copy-Folder $Pulsar $loader @('/XF', 'ReShade.log', 'info.log', '/XD', '_DLSS5_Backup')
    $plugin = Join-Path $loader "Legacy\Local\WeatherSurfaces\plugin.dll"
    if (-not (Test-Path $plugin)) { throw "Pulsar has no local plugin WeatherSurfaces: $plugin" }
    Copy-Item $PluginDll $plugin -Force
    $sources = Join-Path $loader "Legacy\Sources\sources.xml"
    if (Test-Path $sources) { Write-Text $sources ([IO.File]::ReadAllText($sources) -replace '<LastCheck>[^<]*</LastCheck>', ('<LastCheck>{0:yyyy-MM-ddTHH:mm:ss.fffffff}Z</LastCheck>' -f (Get-Date).ToUniversalTime())) }
    $ids = @("austinvaness/DisableAnalytics") + @($Plugins | Where-Object { $_ -ne "own" })
    if ($Plugins -contains "own") { $ids += @([regex]::Matches([IO.File]::ReadAllText((Join-Path $Pulsar "Legacy\Profiles\Current.xml")), '<Id>([^<]+)</Id>') | ForEach-Object { $_.Groups[1].Value }) }
    $plugins_ = ($ids | Select-Object -Unique | ForEach-Object { "    <GitHubPluginConfig>`r`n      <Id>$_</Id>`r`n    </GitHubPluginConfig>`r`n" }) -join ""
    $profile_ = Join-Path $Room "test-profile.xml"
    Write-Text $profile_ ("<?xml version=`"1.0`"?>`r`n<Profile xmlns:xsd=`"http://www.w3.org/2001/XMLSchema`" xmlns:xsi=`"http://www.w3.org/2001/XMLSchema-instance`">`r`n  <Name>Game test</Name>`r`n  <GitHub>`r`n$plugins_" +
        "  </GitHub>`r`n  <DevFolder />`r`n  <Local>`r`n    <string>WeatherSurfaces.dll</string>`r`n  </Local>`r`n  <Mods />`r`n</Profile>`r`n")

    # The game's data folder: the player's settings, the shaders it has built (1.7 GB; only what is new is copied), and one world. All else that an earlier test left there goes.
    New-Item -ItemType Directory -Force $data | Out-Null
    Get-ChildItem $data | Where-Object { $_.Name -notin "ShaderCache2", "WeatherSurfaces" } | Remove-Item -Recurse -Force
    if (Test-Path $ours) { Get-ChildItem $ours | Where-Object { $_.Name -ne "ShaderBin" } | Remove-Item -Recurse -Force }
    foreach ($file in "ColdStart.txt", "mipMapTextureCache2.B5") { if (Test-Path (Join-Path $GameData $file)) { Copy-Item (Join-Path $GameData $file) $data } }
    # (And no cloud of Steam's, whatever the player has: what the test saves is nobody's last session.)
    $cfg = [IO.File]::ReadAllText((Join-Path $GameData "SpaceEngineers.cfg"))
    Write-Text (Join-Path $data "SpaceEngineers.cfg") ([regex]::Replace($cfg, '(<Key>EnableSteamCloud</Key>\s*<Value[^>]*>)[^<]*(</Value>)', '${1}False${2}'))
    Copy-Folder (Join-Path $GameData "ShaderCache2") (Join-Path $data "ShaderCache2") @('/MT:8')
    $worldHere = Join-Path $data ("Saves\{0}\{1}" -f (Split-Path (Split-Path $World -Parent) -Leaf), (Split-Path $World -Leaf))
    Copy-Folder $World $worldHere @('/XD', 'Backup')
    foreach ($file in "Sandbox.sbc", "Sandbox_config.sbc") {
        $p = Join-Path $worldHere $file
        if (Test-Path $p) { Write-Text $p ([IO.File]::ReadAllText($p) -replace '<AutoSaveInMinutes>\d+</AutoSaveInMinutes>', '<AutoSaveInMinutes>0</AutoSaveInMinutes>') }
    }

    # The plugin's own folder: the player's settings with the test's laid over them, their presets, the shaders, and the build under test. (Not their shader overrides: what is tried is what was built.)
    New-Item -ItemType Directory -Force (Join-Path $ours "bin") | Out-Null
    foreach ($part in "presets", "LensDirt", "ShaderBin") { Copy-Folder (Join-Path $GameData "WeatherSurfaces\$part") (Join-Path $ours $part) @() }
    Copy-Item $PluginDll (Join-Path $ours "bin\WeatherSurfaces.Logic.dll") -Force
    $lines = @([IO.File]::ReadAllLines($Scenes) | ForEach-Object { ($_ -replace '#.*$', '').Trim() -replace '\s+', ' ' } | Where-Object { $_ })
    $settings = New-Object Collections.Specialized.OrderedDictionary
    $theirs = Join-Path $GameData "WeatherSurfaces\settings.txt"
    if (Test-Path $theirs) { foreach ($one in [IO.File]::ReadAllLines($theirs)) { $n = $one.IndexOf('='); if ($n -gt 0) { $settings[$one.Substring(0, $n)] = $one.Substring($n + 1) } } }
    foreach ($one in (@($lines | Where-Object { $_ -match '^settings ' } | ForEach-Object { $_.Substring(9) }) + @($Set)) -join ',' -split '[ ,]+' | Where-Object { $_ }) {
        $n = $one.IndexOf(':'); if ($n -le 0) { throw "a setting is written key:value, and this is not: $one" }
        $settings[$one.Substring(0, $n)] = $one.Substring($n + 1)
    }
    Write-Text (Join-Path $ours "settings.txt") ((($settings.Keys | ForEach-Object { "$_=$($settings[$_])" }) -join "`r`n") + "`r`n")

    # ---- the order -----------------------------------------------------------------------------------------------------

    $order = Join-Path $ours "game-test-order.txt"; $id = [Guid]::NewGuid().ToString("N")
    # (The test's own clock begins at the main menu, a minute or so after the start; and it is to end by itself before it is ended.)
    $itself = [Math]::Max($Minutes - 3.0, $Minutes * 0.5).ToString("0.##", [Globalization.CultureInfo]::InvariantCulture)
    $shown = @($lines | Where-Object { $_ -notmatch '^settings ' })
    if (-not $shown) { throw "there is no scene in $Scenes" }
    function Write-Order {
        $text = @("WEATHER SURFACES GAME TEST 1", ("made {0:yyyy-MM-ddTHH:mm:ss}Z" -f (Get-Date).ToUniversalTime()), "id $id", "world $worldHere", "out $Out", "minutes $itself") + @($shown | ForEach-Object { "scene $_" })
        Write-Text $order ((($text + @("end $($text.Count + 1)")) -join "`r`n") + "`r`n")
    }
    Write-Order
    $reads = & $program reads $order $data
    if ($LASTEXITCODE -ne 0) { throw "the plugin would not go by this order: $reads" }

    # ---- the start -----------------------------------------------------------------------------------------------------

    $exe = Join-Path $loader "Legacy.exe"
    $arguments = "-noUpdate -noPrompt -noStats -noDiscord -noSplash -skipintro -profile `"$profile_`" -bin64 `"$GameBin`" -appdata `"$data`""
    # The switches we lean on are looked for in the files as they are today. Without the last one the game would take the player's own folder.
    if (-not [WsGameRun]::Holds((Join-Path $GameBin "Sandbox.Game.dll"), "-appdata")) { throw "this version of the game does not know -appdata any more: the test would run in the player's own folder" }
    if (-not [WsGameRun]::Holds((Join-Path $GameBin "Sandbox.Game.dll"), "-skipintro")) { Say "this version of the game does not know -skipintro any more: its film will be shown first" }
    $flags = @(& $program pulsar (Join-Path $loader "Libraries\Legacy\Pulsar.Shared.dll") -noUpdate -noPrompt -noStats -noDiscord -noSplash -skipintro -profile $profile_ -bin64 $GameBin -appdata $data)
    foreach ($need in "NoUpdate=True", "NoPrompt=True", "NoStats=True", "NoDiscord=True", "Profile=$profile_", "Bin64=$GameBin") { if ($flags -notcontains $need) { throw "Pulsar does not take our switches as we mean them: $need is not among: $($flags -join '; ')" } }
    if ($Prepare) {
        Say ("ready after {0:0} s; the order: {1}" -f ((Get-Date) - $from).TotalSeconds, $reads)
        Write-Output "would start: `"$exe`" $arguments"
        Write-Output "Pulsar would take it as: $($flags -join '; ')"
        exit 0
    }
    if ($StandIn) { $exe = $program }
    if ($real) { $why = Test-MayStart; if ($why) { Refuse $why } }

    Write-CardLog "start  game-test $(Split-Path $Scenes -Leaf) world $(Split-Path $World -Leaf) build $PluginDll"
    Write-Order
    [WsGameRun]::Awake($true)
    $begun = Get-Date
    $number = [WsGameRun]::Start($exe, $arguments, (Split-Path $exe -Parent)); $started = $true
    Say ("started: {0}, process {1}; {2} scenes; it ends by itself after {3} minutes and is ended after {4}" -f (Split-Path $exe -Leaf), $number, $shown.Count, $itself, $Minutes)

    # ---- while it runs ---------------------------------------------------------------------------------------------------

    $verdictFile = Join-Path $Out "verdict.txt"; $progress = Join-Path $Out "progress.txt"; $asked = $null; $nextLook = $begun.AddSeconds($(if ($StandIn) { 2 } else { 30 })); $touched = $false; $ended = ""
    function Show-Progress { $more = [WsGameRun]::More($progress); if ($more) { $more.TrimEnd() -split "`r?`n" | ForEach-Object { Write-Output "    $_" } } }
    while ($true) {
        Start-Sleep -Milliseconds 500
        Show-Progress
        $now = Get-Date
        if (-not [WsGameRun]::Runs()) { break }
        if (-not $asked -and (Test-Path $verdictFile)) { $asked = $now }
        if ($asked -and ($now - $asked).TotalSeconds -gt $(if ($StandIn) { 5 } else { 90 })) { $ended = "the game did not go when it was asked to, and was ended"; break }
        if (($now - $begun).TotalMinutes -gt $Minutes) { $ended = "it was not done after $Minutes minutes, and was ended"; break }
        if (($now - $begun).TotalMinutes -gt 6 -and (Test-Path $order)) { $ended = "the game has not come to its main menu in six minutes, or the plugin does not run in it; it was ended"; break }
        if ($now -gt $nextLook) {
            # (How much of the card's own memory the game has, and all programs together; and how busy the processor was, in hundredths, with the game and with everything.)
            $nextLook = $now.AddSeconds($(if ($StandIn) { 2 } else { 15 }))
            $its = @{ Sum = 0 }; $whole = @{ Maximum = 0 }
            if ($real) {
                try {
                    $its = (Get-Counter "\GPU Process Memory(pid_${number}_*)\Dedicated Usage" -ErrorAction Stop).CounterSamples | Measure-Object CookedValue -Sum
                    $whole = (Get-Counter "\GPU Adapter Memory(*)\Dedicated Usage" -ErrorAction Stop).CounterSamples | Measure-Object CookedValue -Maximum
                } catch { }
            }
            $busy = [WsGameRun]::Busy()
            Add-Content (Join-Path $Out "machine.csv") ("{0:HH:mm:ss},{1:0},{2:0},{3:0},{4:0}" -f $now, ($its.Sum / 1MB), ($whole.Maximum / 1MB), $busy[1], $busy[0]) -Encoding ascii
            if ($real -and -not $touched -and [WsGameRun]::Idle() -lt 10) { $touched = $true; Say "somebody is using the mouse or the keyboard: the times from here on are not to be trusted" }
        }
    }
    if ($ended) { $failures.Add($ended); [WsGameRun]::End() }
    Show-Progress
    Say ("the game is gone after {0:0.0} minutes (exit code {1})" -f ((Get-Date) - $begun).TotalMinutes, [WsGameRun]::Code())
    if ([WsGameRun]::Alive() -gt 0) {
        Start-Sleep -Seconds 2
        if ([WsGameRun]::Alive() -gt 0) { Say "what it had started itself is still there (the game's crash reporter, as a rule), and is ended with it" }
    }
    [WsGameRun]::End()
}
catch { $failures.Add("the script stopped: $($_.Exception.Message) (line $($_.InvocationInfo.ScriptLineNumber))"); if ($started) { [WsGameRun]::End() } }
finally {
    if ($started) { Write-CardLog "end    game-test"; [WsGameRun]::Awake($false) }
    if ($order) { Remove-Item $order -Force -ErrorAction SilentlyContinue }     # (no order is ever left lying)
    if ($mine) { if ($started) { Start-Sleep -Seconds 3 }; $turn.ReleaseMutex() }
}

# ---- what came of it -----------------------------------------------------------------------------------------------------

if ($started) {
    $text = if (Test-Path $verdictFile) { [IO.File]::ReadAllText($verdictFile) } else { "" }
    $last = if (Test-Path $progress) { Get-Content $progress -Tail 1 } else { "" }
    if (-not $text) {
        if ($last) { $failures.Add("the game ended without a verdict; the last that was heard of the test: " + $last.Trim()) } else { $failures.Add("the test never began: the plugin did not find the order, or was not there") }
    }
    elseif ($text -notmatch "^id $id\r?\n" -or $text -notmatch "(?m)^end\s*$") { $failures.Add("the verdict is not this test's, or not whole") }
    else { [regex]::Matches($text, "(?m)^- (.+?)\r?$") | ForEach-Object { $failures.Add($_.Groups[1].Value) } }

    # The logs, and the lines of ours in them that are errors. (A part of the plugin that stops says so in there, with what it stopped on.)
    $logs = @(Get-ChildItem $data -Filter "SpaceEngineers*.log" | Where-Object { $_.LastWriteTime -gt $begun.AddSeconds(-5) } | Sort-Object LastWriteTime)
    if ($logs) { Copy-Item $logs[-1].FullName (Join-Path $Out "game.log") -Force }
    $info = Join-Path $loader "Legacy\info.log"
    if ((Test-Path $info) -and (Get-Item $info).LastWriteTime -gt $begun.AddSeconds(-5)) { Copy-Item $info (Join-Path $Out "pulsar.log") -Force }
    $errors = @()
    foreach ($log in $logs) {
        $errors += @([IO.File]::ReadAllLines($log.FullName) | Where-Object { ($_ -match '\[WeatherSurfaces\]' -and $_ -notmatch 'Game test:|Slant of the viewed surface' -and $_ -match 'error|fail|could not|cannot|stopped|exception|fault') -or $_ -match '^\s+at WeatherSurfaces\.' })
    }
    if ($errors) {
        [IO.File]::WriteAllLines((Join-Path $Out "errors.txt"), [string[]]$errors)
        $failures.Add("$($errors.Count) lines of ours in the game's log are errors (errors.txt); the first: " + ($errors[0] -replace '^.*\[WeatherSurfaces\]\s*', '').Trim())
    }

    # Nothing of the owner's may have changed. (The shaders kept for the plugin are another matter: every build of ours puts new ones there, whoever makes it.)
    $changed = @(); foreach ($folder in $folders) { $changed += @([WsGameRun]::Changed($before[$folder], [WsGameRun]::List($folder))) }
    $kept = @($changed | Where-Object { $_ -match '\\WeatherSurfaces\\ShaderBin\\' }); $changed = @($changed | Where-Object { $_ -notmatch '\\WeatherSurfaces\\ShaderBin\\' })
    if ($changed) { $failures.Add("$($changed.Count) files of the owner's are not as they were: " + (($changed | Select-Object -First 5) -join "; ")) }
    else { Say ("the owner's folders are as they were: $many files, by name, size and time" + $(if ($kept) { " ($($kept.Count) shaders were put there meanwhile by somebody's build)" })) }

    if (Test-Path (Join-Path $Out "table.txt")) { Write-Output ""; [IO.File]::ReadAllLines((Join-Path $Out "table.txt")); Write-Output "" }
    if (Test-Path (Join-Path $Out "machine.csv")) {
        $seen = @(Get-Content (Join-Path $Out "machine.csv") | ForEach-Object { , [double[]](($_ -split ',')[1..4]) })
        $others = ($seen | ForEach-Object { $_[3] - $_[2] } | Measure-Object -Average).Average
        Say ("the most card memory the game had: {0:0} MB; the processor was {1:0} in 100 busy with other work meanwhile{2}" -f ($seen | ForEach-Object { $_[0] } | Measure-Object -Maximum).Maximum, $others, $(if ($others -gt 25) { ": the frames may have taken longer for it (the card's times hardly)" }))
    }
    [regex]::Matches($text, "(?m)^not shown: (.+?)\r?$") | ForEach-Object { Say "not shown: $($_.Groups[1].Value)" }
    Say ("pictures: {0}; all of it is in {1}; {2:0.0} minutes in all" -f @(Get-ChildItem $Out -Filter "??-*.png").Count, $Out, ((Get-Date) - $from).TotalMinutes)
}
if ($failures.Count) { Write-Output ("GAME TEST FAILED: " + ($failures -join " / ")); exit 1 }
Write-Output "GAME TEST PASSED"
exit 0
