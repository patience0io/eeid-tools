#Requires -Version 7.2
<#
.SYNOPSIS
Builds the app and runs every check.

.DESCRIPTION
All checks use made-up tenants and a simulated Microsoft Graph. Nothing signs in, and no tenant is contacted.

1. Desktop checks: Checks.exe drives the real window. It also writes the PowerShell scripts that step 3 runs.
2. At the same time, in separate copies: large files against a made-up tenant with Microsoft's limits, the page check (nothing cut off at any size, every control has a name,
   all text is readable), the message after an unexpected error, and real PowerShell tabs with a stand-in for the
   Microsoft Graph module. The close and reopen check runs separately after these finish.
3. The PowerShell suites, side by side.

Exit code 0 means everything passed.

.EXAMPLE
./tests/Run-Checks.ps1
#>
[CmdletBinding()]
param(
    # PowerShell suites that run at the same time.
    [ValidateRange(1,16)][int]$Parallel=[Math]::Clamp([Environment]::ProcessorCount/2,2,6),
    # Shows every passed check, not only the ones that failed.
    [switch]$Detailed
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$clock=[Diagnostics.Stopwatch]::StartNew()

dotnet build (Join-Path $PSScriptRoot 'Checks.csproj') -c Release -v quiet --nologo
if ($LASTEXITCODE) { throw 'The build failed.' }
$output=Join-Path $PSScriptRoot 'bin/Release/net10.0-windows'
$work=Join-Path ([IO.Path]::GetTempPath()) "eeid-checks-$([guid]::NewGuid().ToString('N'))"

$failed=@()
function Show-Result($name,$code,$lines,$seconds) {
    $passed=@($lines -match '^PASS').Count
    $ok=$code -eq 0 -and $passed
    Write-Host ('{0}  {1,-28} {2,5} passed  {3,4:0} s' -f $(if ($ok) { 'OK  ' } else { 'FAIL' }),$name,$passed,$seconds) -ForegroundColor $(if ($ok) { 'Green' } else { 'Red' })
    if ($Detailed) { $lines | Out-Host }
    elseif (!$ok) { $lines | Where-Object { $_ -notmatch '^PASS' } | Select-Object -Last 25 | Out-Host }
    if (!$ok) { $script:failed+=$name }
}
try {
    $desktop=@(
        @{ Name='Desktop'; Folder=$output; Arguments=@() }
        @{ Name='Large files'; Folder="$work/bulk"; Arguments=@('--bulk') }
        @{ Name='A file of 100,000'; Folder="$work/proof"; Arguments=@('--proof') }
        @{ Name='Pages'; Folder="$work/pages"; Arguments=@('--fits') }
        @{ Name='Unexpected error'; Folder="$work/problem"; Arguments=@('--problem') }
        @{ Name='PowerShell tabs'; Folder="$work/tabs"; Arguments=@('--tabs') }
    )
    New-Item $work -ItemType Directory | Out-Null
    foreach ($part in $desktop | Select-Object -Skip 1) { Copy-Item $output $part.Folder -Recurse }
    # Opening and closing a full window competes for layout time with the other WPF suites.
    # Give it its own turn so the initial terminal prompt is rendered at the final panel size.
    $desktop | ForEach-Object -ThrottleLimit 5 -Parallel {
        $time=[Diagnostics.Stopwatch]::StartNew()
        Set-Location $_.Folder
        $lines=& ./Checks.exe @($_.Arguments) 2>&1 | ForEach-Object { "$_" }
        [pscustomobject]@{ Name=$_.Name; Code=$LASTEXITCODE; Lines=$lines; Seconds=$time.Elapsed.TotalSeconds }
    } | ForEach-Object { Show-Result $_.Name $_.Code $_.Lines $_.Seconds }

    $time=[Diagnostics.Stopwatch]::StartNew()
    Copy-Item $output "$work/reopen" -Recurse
    Push-Location "$work/reopen"
    try {
        $lines=@(& ./Checks.exe --reopen 2>&1 | ForEach-Object { "$_" })
        Show-Result 'Close and reopen' $LASTEXITCODE $lines $time.Elapsed.TotalSeconds
    } finally { Pop-Location }

    if ($failed -contains 'Desktop') { Write-Warning 'The PowerShell suites were skipped, because the desktop checks write the scripts they run.' }
    else {
        Get-ChildItem $PSScriptRoot -Filter *Checks.ps1 | Where-Object Name -ne 'Run-Checks.ps1' | ForEach-Object -ThrottleLimit $Parallel -Parallel {
            $time=[Diagnostics.Stopwatch]::StartNew()
            $lines=& pwsh -NoProfile -File $_.FullName 2>&1 | ForEach-Object { "$_" }
            [pscustomobject]@{ Name=$_.BaseName; Code=$LASTEXITCODE; Lines=$lines; Seconds=$time.Elapsed.TotalSeconds }
        } | ForEach-Object { Show-Result $_.Name $_.Code $_.Lines $_.Seconds }
    }
}
finally { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }

if ($failed) { Write-Host "Failed: $($failed -join ', ')" -ForegroundColor Red; exit 1 }
Write-Host ('Everything passed in {0:0} seconds.' -f $clock.Elapsed.TotalSeconds) -ForegroundColor Green
exit 0
