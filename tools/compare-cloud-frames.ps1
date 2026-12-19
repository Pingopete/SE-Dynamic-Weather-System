# Compare two sequences written by storm-check.ps1 with Sky.TestKeep=1.
# Supply the two PNG paths without the final -000.png, and the expected frame count.
# Require every frame, even if the two last stills happen to be the same.
param(
    [Parameter(Mandatory=$true)][string]$Before,
    [Parameter(Mandatory=$true)][string]$After,
    [Parameter(Mandatory=$true)][ValidateRange(1,10000)][int]$Frames
)
$ErrorActionPreference = 'Stop'
$changed = 0
for ($i = 0; $i -lt $Frames; $i++) {
    $suffix = '-{0:000}.png' -f $i
    $a = Get-Item -LiteralPath ($Before + $suffix)
    $b = Get-Item -LiteralPath ($After + $suffix)
    if ($a.FullName -eq $b.FullName) { throw 'Choose two different sequences.' }
    if (!$a.Length -or !$b.Length) { throw "Empty frame $i" }
    if ((Get-FileHash -LiteralPath $a.FullName).Hash -ne (Get-FileHash -LiteralPath $b.FullName).Hash) {
        Write-Output "Different frame $i  $($a.Name)  $($b.Name)"
        $changed++
    }
}
if ($changed) { throw "$changed of $Frames PNG files differ. Inspect those frames before attributing a visual change." }
Write-Output "All $Frames PNG frames are byte-identical."
