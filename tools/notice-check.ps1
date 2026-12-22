# Runs the notice "Dynamic Weather System: compiling shaders..." (ShaderNotice.cs) through its cases without the game, on a clock
# of its own: nothing to do, work with a count, work too short to show, an error, work that never ends, one step after another
# and then a reload, a hot reload, a hitch. What it cannot show is the line on the screen itself: that needs the game.
# It also looks in the game's own files for the one thing the notice binds to by name (the drawing of the game's screens, after which
# it is drawn) and for the members it reads to know that the game's display is switched off.
param(
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll")
)

$ErrorActionPreference = "Stop"
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static"
$type = $plugin.GetType("WeatherSurfaces.NoticeMachine")
if ($null -eq $type) { Write-Host "NOTICE CHECK FAILED: this build has no notice in it" -ForegroundColor Red; exit 1 }
$result = [string]$type.GetMethod("SelfCheck", $all).Invoke($null, $null)
Write-Host $result
$lines = @($result -split "`r?`n" | Where-Object { $_ })
$failed = @($lines | Where-Object { $_ -notmatch "^ok " })

$game = [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "Sandbox.Game.dll"))
$inst = [Reflection.BindingFlags]"Public,NonPublic,Instance"
$gui = $game.GetType("Sandbox.Graphics.GUI.MyDX9Gui")
$draw = if ($gui) { $gui.GetMethod("Draw", $inst, $null, [Type]::EmptyTypes, $null) }
$hud = $game.GetType("Sandbox.Game.Gui.MyHud")
$missing = @()
if ($null -eq $draw) { $missing += "MyDX9Gui.Draw()" }
foreach ($name in "IsHudMinimal", "MinimalHud", "CutsceneHud") { if ($null -eq $hud -or $null -eq $hud.GetProperty($name, $all)) { $missing += "MyHud.$name" } }
if ($missing.Count -eq 0) { $lines += "ok game"; Write-Host "ok      the game has what the notice binds to: MyDX9Gui.Draw(), MyHud.IsHudMinimal, MinimalHud, CutsceneHud" }
else { $failed += "game"; Write-Host ("FAILED  the game lacks: " + ($missing -join ", ")) }

if ($lines.Count -ge 13 -and $failed.Count -eq 0) { Write-Host "NOTICE CHECK PASSED ($($lines.Count) cases)" -ForegroundColor Green } else { Write-Host "NOTICE CHECK FAILED" -ForegroundColor Red; exit 1 }
