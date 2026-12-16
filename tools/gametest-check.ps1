# Offline check of the test inside the real game (tools\game-test.ps1, GameTest.cs). Run after building; the game is not needed, and it is never started from here: the script is only ever run with a stand-in in the place of the game,
# or in a made-up night folder where the owner's word is missing.
#
#   1. The plugin's side (GameTestCheck.cs): the order file good, old, broken and missing; the rule for the data folder; whole runs in a made-up game, in which one thing after another goes wrong.
#   2. Every member of the game that the test uses is looked up in the game's assemblies, and every method of the test is compiled for the machine. The blocks it puts up are looked up in the game's data.
#   3. The lists of scenes that come with the script are read by the plugin's own reader.
#   4. The script, with the stand-in: one that ends well, one in which a part of the plugin stops, one that hangs, one that falls over, one that does not go when it is asked to, one that never takes the order. After each: the
#      last line says what it should, nothing the script has started is left, no order is left lying, and nothing in the made-up owner's folders has changed.
#   5. The script is itself ended in the middle: what it has started goes with it.
#   6. It does not start the game without the owner's word, without Steam, while a game runs, or while the card is closed.
#   7. With -Owner: once more from beginning to end (with the stand-in) on the owner's real folders, which are read and compared afterwards. That copies 2 GB the first time, and leaves the test's own folder ready for the real run.
#
# Usage:  powershell -NoProfile -ExecutionPolicy Bypass -File tools\gametest-check.ps1 [-Owner] [-Keep]
# The last line is GAME TEST CHECK PASSED or GAME TEST CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Bin64",
    [string]$Pulsar = (Join-Path ([Environment]::GetFolderPath("Desktop")) "pulsar"),
    [string]$Work = "",            # the scratch folder; a new one in the temp folder if not given
    [switch]$Owner,
    [switch]$Keep                  # leave the scratch folder afterwards
)
$ErrorActionPreference = "Stop"
$from = Get-Date
$faults = 0
function Must([bool]$holds, [string]$what) { if (-not $holds) { $script:faults++ }; Write-Output ("  {0} {1}" -f $(if ($holds) { "ok    " } else { "FAULT " }), $what) }
$PluginDll = (Resolve-Path $PluginDll).Path
if (-not $Work) { $Work = Join-Path ([IO.Path]::GetTempPath()) ("ws-gametest-" + [Guid]::NewGuid().ToString("N").Substring(0, 8)) }
New-Item -ItemType Directory -Force $Work | Out-Null

# ---- 1 to 3: the plugin's side ---------------------------------------------------------------------------------------------

$program = Join-Path $Work "WsGameTest.exe"
Add-Type -OutputType ConsoleApplication -OutputAssembly $program -ReferencedAssemblies System, System.Core -TypeDefinition ([IO.File]::ReadAllText((Join-Path $PSScriptRoot "GameTestProgram.cs")))
$env:WS_PLUGIN = $PluginDll; $env:WS_GAMEBIN = $GameBin
& $program check (Join-Path $Work "plugin")
Must ($LASTEXITCODE -eq 0) "1. the plugin's side"
$members = & $program members
if ($LASTEXITCODE -ne 0) { $members | Where-Object { $_ -match "FAULT|NOT PUBLIC" } }
Must ($LASTEXITCODE -eq 0) "2. $($members | Select-Object -Last 1)"
$blocks = @([regex]::Matches([IO.File]::ReadAllText((Join-Path $PSScriptRoot "..\GameTestHands.cs")), '"MyObjectBuilder_(\w+)/(\w+)"'))
$cubes = (Get-ChildItem (Join-Path $GameBin "..\Content\Data\CubeBlocks") -Filter *.sbc | ForEach-Object { [IO.File]::ReadAllText($_.FullName) }) -join "`n"
$missing = @($blocks | Where-Object { $cubes -notmatch ("<TypeId>{0}</TypeId>\s*<SubtypeId>{1}</SubtypeId>" -f $_.Groups[1].Value, $_.Groups[2].Value) } | ForEach-Object { $_.Value })
Must ($blocks.Count -ge 8 -and -not $missing) "2. the $($blocks.Count) kinds of blocks that the test puts up are the game's own $missing"

# ---- a made-up owner -------------------------------------------------------------------------------------------------------

$theirs = Join-Path $Work "owner"; $world = Join-Path $theirs "Saves\123\A world"; $room = Join-Path $Work "room"; $nights = Join-Path $Work "night"
function Put([string]$file, [string]$text) { New-Item -ItemType Directory -Force (Split-Path $file -Parent) | Out-Null; [IO.File]::WriteAllText($file, $text) }
Put (Join-Path $theirs "SpaceEngineers.cfg") "<MyConfig>`r`n<item>`r`n        <Key>EnableSteamCloud</Key>`r`n        <Value xsi:type=`"xsd:string`">True</Value>`r`n</item>`r`n</MyConfig>"
Put (Join-Path $theirs "ColdStart.txt") ""
Put (Join-Path $theirs "ShaderCache2\a\one.cache") "shader"
Put (Join-Path $theirs "Saves\123\LastSession.sbl") "the owner's last session"
Put (Join-Path $theirs "Saves\123\Another world\Sandbox.sbc") "<x/>"
Put (Join-Path $world "Sandbox.sbc") "<MyObjectBuilder_Checkpoint><Settings><AutoSaveInMinutes>5</AutoSaveInMinutes></Settings></MyObjectBuilder_Checkpoint>"
Put (Join-Path $world "Backup\old\Sandbox.sbc") "<old/>"
Put (Join-Path $theirs "WeatherSurfaces\settings.txt") "newWeather=0`r`ncloudScale=3`r`nrainVolume=0.6`r`n"
Put (Join-Path $theirs "WeatherSurfaces\bin\WeatherSurfaces.Logic.dll") "the owner's build"
Put (Join-Path $theirs "WeatherSurfaces\game-test-order.txt") "an order that somebody has left in the owner's folder"
$list = Join-Path $Work "scenes.txt"
Put $list "settings newWeather:1 cloudScale:8   # for all`r`n`r`none   place=plain settle=0.5 measure=0.5 set=skyLight:1`r`ntwo place=deck|low settle=0.2 measure=0.2 fly=50 pictures=2 every=0.1 do=stand # words`r`nthree place=me settle=0.2 measure=0.2 do=save-load`r`nfour place=grid settle=0.2 measure=0.2 do=hot-reload`r`n"
$script_ = Join-Path $PSScriptRoot "game-test.ps1"
$run = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $script_, "-PluginDll", $PluginDll, "-GameBin", $GameBin, "-Pulsar", $Pulsar, "-GameData", $theirs, "-Room", $room, "-Night", $nights)

foreach ($one in "game-test-scenes.txt", "game-test-more.txt") {
    $said = @(& powershell.exe @run -World "A world" -Scenes (Join-Path $PSScriptRoot $one) -Out (Join-Path $Work "out-ready") -Prepare)
    $many = @(Get-Content (Join-Path $PSScriptRoot $one) | Where-Object { $_ -match '^\w' -and $_ -notmatch '^settings ' }).Count
    Must ($LASTEXITCODE -eq 0 -and "$said" -match "the order: ok: $many scenes") "3. $one is read by the plugin: $many scenes$(if ($LASTEXITCODE -ne 0) { ' ' + ($said | Select-Object -Last 1) })"
}
$said | Where-Object { $_ -match "^would start|^Pulsar" } | ForEach-Object { Write-Output "         $_" }
Must ("$said" -match '-appdata "' + [regex]::Escape((Join-Path $room "data")) + '"' -and "$said" -notmatch [regex]::Escape($env:APPDATA)) "3. the game would be given the test's own data folder, and nothing of %APPDATA%"
Must ("$said" -match " -skipintro " -and "$said" -notmatch "does not know -skipintro") "3. and the game knows the switch that leaves out its film"

# ---- 4: the script with a stand-in for the game ------------------------------------------------------------------------------

function List-Files([string]$folder) { Get-ChildItem $folder -Recurse -File | ForEach-Object { "$($_.FullName)|$($_.Length)|$($_.LastWriteTimeUtc.Ticks)" } }
$before = (List-Files $theirs) -join "`n"
$order = Join-Path $room "data\WeatherSurfaces\game-test-order.txt"; $copied = Join-Path $room "data\Saves\123\A world\Sandbox.sbc"
function Try-It([string]$how, [double]$minutes, [int]$code, [string[]]$says, [string]$what) {
    $out = Join-Path $Work "out-$how"; $t = Get-Date
    $said = @(& powershell.exe @run -World "A world" -Scenes $list -Out $out -Minutes $minutes -StandIn $how)
    $exit = $LASTEXITCODE; $last = "$($said | Select-Object -Last 1)"; $script:saidAll = $said -join "`n"
    $wrong = @($says | Where-Object { $last -notmatch $_ })
    $left = @(Get-Process WsGameTest -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$Work*" })
    Must ($exit -eq $code -and -not $wrong -and -not $left -and -not (Test-Path $order) -and ((List-Files $theirs) -join "`n") -eq $before) ("4. {0} ({1:0} s): {2}" -f $what, ((Get-Date) - $t).TotalSeconds, $last)
    if ($exit -ne $code -or $wrong) { $said | Select-Object -Last 25 | ForEach-Object { Write-Output "         $_" } }
}
Try-It "well" 5 0 @("^GAME TEST PASSED$") "a game that does all it is asked"
$there = @("table.txt", "table.csv", "parts.csv", "status.txt", "progress.txt", "verdict.txt", "machine.csv", "game.log", "01-one.png", "02-two-1.png", "02-two-2.png", "03-three.png", "03-three-after.png", "04-four-after.png") | Where-Object { -not (Test-Path (Join-Path $Work "out-well\$_")) }
Must (-not $there) "4.   the table, the log and the pictures are there $there"
Must ($saidAll -match "the owner's folders are as they were") "4.   and the script says itself that the owner's folders are as they were"
$settings = [IO.File]::ReadAllText((Join-Path $room "data\WeatherSurfaces\settings.txt"))
Must ($settings -match "(?m)^newWeather=1\r?$" -and $settings -match "(?m)^cloudScale=8\r?$" -and $settings -match "(?m)^rainVolume=0.6\r?$" -and $settings -notmatch "newWeather=0") "4.   the settings are the owner's with the list's laid over them"
Must ([IO.File]::ReadAllText($copied) -match "<AutoSaveInMinutes>0<" -and [IO.File]::ReadAllText((Join-Path $room "data\SpaceEngineers.cfg")) -match ">False</Value>" -and -not (Test-Path (Join-Path $room "data\Saves\123\A world\Backup")) -and -not (Test-Path (Join-Path $room "data\Saves\123\Another world"))) "4.   the copied world does not save by itself, the copied settings have no cloud, and only the one world is there"
$hash = (Get-FileHash $PluginDll).Hash
Must ((Get-FileHash (Join-Path $room "data\WeatherSurfaces\bin\WeatherSurfaces.Logic.dll")).Hash -eq $hash -and (Get-FileHash (Join-Path $room "pulsar\Legacy\Local\WeatherSurfaces\plugin.dll")).Hash -eq $hash) "4.   both copies of the plugin in the test's folder are the build under test"
Try-It "fails" 5 1 @("^GAME TEST FAILED: ", "a part of the plugin has stopped: Cloud drawing", "1 lines of ours in the game's log are errors") "a part of the plugin stops"
Try-It "hang" 0.5 1 @("^GAME TEST FAILED: it was not done after 0.5 minutes, and was ended", "ended without a verdict; the last that was heard of the test: .*scene (one|two)") "a game that hangs"
Try-It "crash" 5 1 @("^GAME TEST FAILED: the game ended without a verdict") "a game that falls over"
Try-It "stays" 5 1 @("^GAME TEST FAILED: the game did not go when it was asked to") "a game that does not go"
Try-It "deaf" 0.2 1 @("^GAME TEST FAILED: it was not done", "the test never began") "a plugin that does not take the order"

# ---- 5: the script itself is ended ---------------------------------------------------------------------------------------------

function Quoted([string[]]$words) { ($words | ForEach-Object { if ($_ -match '\s') { "`"$_`"" } else { $_ } }) -join " " }
$p = Start-Process powershell.exe -ArgumentList (Quoted ($run + @("-World", "A world", "-Scenes", $list, "-Out", (Join-Path $Work "out-cut"), "-Minutes", "5", "-StandIn", "hang"))) -WindowStyle Hidden -PassThru
$stand = $null; for ($n = 0; $n -lt 120 -and -not $stand; $n++) { Start-Sleep -Milliseconds 250; $stand = Get-Process WsGameTest -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$Work*" -and $_.MainModule } | Where-Object { Test-Path (Join-Path $Work "out-cut\progress.txt") } }
$ran = [bool]$stand
$all = [long][Math]::Pow(2, [int]$env:NUMBER_OF_PROCESSORS) - 1
Must ($ran -and [long]$stand.ProcessorAffinity -eq $all -and "$($stand.PriorityClass)" -eq "AboveNormal") "5. what stands in for the game has every processor, and goes before other work"
Stop-Process -Id $p.Id -Force; $p.WaitForExit(); Start-Sleep -Seconds 1
$left = @(Get-Process WsGameTest -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$Work*" })
Must ($ran -and -not $left) "5. the script was ended in the middle of a test: what it had started is gone with it"

# ---- 6: when it must not start the game ------------------------------------------------------------------------------------------

# (In a made-up night folder, whose files say what the case needs. The last word, that the game may be started, is never there together with all the others.)
function Not-Run([string]$what, [string]$says) {
    $said = "$(& powershell.exe @run -World "A world" -Scenes $list -Out (Join-Path $Work "out-no") -OwnerKnows | Select-Object -Last 1)"
    Must ($LASTEXITCODE -eq 9 -and $said -match $says) "6. ${what}: $said"
}
New-Item -ItemType Directory -Force $nights | Out-Null
Not-Run "with nothing that tells whether a game runs" "owner-plays.ps1 is not beside"
Put (Join-Path $nights "owner-plays.ps1") 'function Get-AnyGame { "Legacy, process 1 (made up)" }; function Get-OwnersGame { Get-AnyGame }'
Not-Run "without the owner's word" "the owner's word that we may start the game is not there"
Put (Join-Path $nights "game-open.txt") "2026-01-01 00:00`r`nyes"
Not-Run "with a word that has run out" "the owner's word that we may start the game is not there"
Put (Join-Path $nights "game-open.txt") "2126-01-01 00:00`r`nyes"
Not-Run "with the card closed" "the graphics card is closed"
Put (Join-Path $nights "card-open.txt") "2126-01-01 00:00"
Not-Run $(if (Get-Process steam -ErrorAction SilentlyContinue) { "while a game runs" } else { "without Steam" }) $(if (Get-Process steam -ErrorAction SilentlyContinue) { "a game is running already" } else { "Steam is not running" })
Remove-Item (Join-Path $nights "game-open.txt") -Force

# ---- 7: the owner's real folders ---------------------------------------------------------------------------------------------------

if ($Owner) {
    $said = @(& powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script_ -PluginDll $PluginDll -Scenes $list -Out (Join-Path $Work "out-owner") -Minutes 5 -StandIn well)
    $said | Where-Object { $_ -match "folder|noted|owner's|minutes in all" } | ForEach-Object { Write-Output "         $_" }
    Must ("$($said | Select-Object -Last 1)" -match "^GAME TEST PASSED$" -and "$said" -match "the owner's folders are as they were") "7. from beginning to end beside the owner's real folders: $($said | Select-Object -Last 1)"
}

if ($Keep) { Write-Output "left in $Work" } else { Remove-Item $Work -Recurse -Force -ErrorAction SilentlyContinue }
Write-Output ("after {0:0} s" -f ((Get-Date) - $from).TotalSeconds)
if ($faults) { Write-Output "GAME TEST CHECK FAILED: $faults faults"; exit 1 }
Write-Output "GAME TEST CHECK PASSED"
exit 0
