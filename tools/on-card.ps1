# Dot-sourced by every check that draws: does it draw on the graphics card or in software (WARP: the processor plays the card, on up to 30 threads, for minutes)?
#   . (Join-Path $PSScriptRoot "on-card.ps1"); $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters
# The card by itself where this program was started inside a turn on it (card.ps1 sets WS_CARD=held), and where -Hardware asks for it. In software with -Software, and wherever there is no turn;
# then one line says so and how to run it on the card.
# It leaves its answer in WS_CHECK_CARD (1 or 0) as well, for C# that a check compiles itself.
# A check that has to draw in software (its numbers are held against software's own to the bit) does not use this, and says why in its header.
function Use-Card([bool]$Hardware, [bool]$Software, [string]$Script = "", $Given = $null) {
    if ($Software) { Write-Host "(drawn in software, as -Software asks)"; $env:WS_CHECK_CARD = '0'; return $false }
    if ($Hardware) { $env:WS_CHECK_CARD = '1'; return $true }
    if ($env:WS_CARD -eq 'held') { Write-Host "(drawn on the graphics card, whose turn this run has; -Software draws in software)"; $env:WS_CHECK_CARD = '1'; return $true }
    $env:WS_CHECK_CARD = '0'
    # The same call again, through card.ps1. (As one -Command: a loose -Out card.ps1 would take for PowerShell's own -OutVariable, and not start.)
    $words = @(); if ($Given) { foreach ($k in $Given.Keys) { $v = $Given[$k]
        if ($v -is [Management.Automation.SwitchParameter] -or $v -is [bool]) { if ([bool]$v) { $words += "-$k" } }
        else { $words += "-$k"; $words += (@($v) | ForEach-Object { "'" + ("$_" -replace "'", "''") + "'" }) -join ',' } } }
    $at = @("..\..\..\Weather Surfaces\docs-research", "..\docs-research") | ForEach-Object { Join-Path $PSScriptRoot "$_\tools\night\card.ps1" } | Where-Object { Test-Path $_ } | Select-Object -First 1
    $card = if ($at) { (Resolve-Path $at).Path } else { "<main>\docs-research\tools\night\card.ps1" }
    Write-Host ("DRAWN IN SOFTWARE by the processor, for this run has no turn on the graphics card. On the card: `$env:WS_CARD_SHARE='1'; powershell -NoProfile -ExecutionPolicy Bypass -File `"$card`" powershell -NoProfile -ExecutionPolicy Bypass -Command `"& '$Script'$(-join ($words | ForEach-Object { " $_" }))`"")
    return $false
}
