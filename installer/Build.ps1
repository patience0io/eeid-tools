#Requires -Version 7.4
# Unsigned local builds only. Official releases use .github/workflows/release.yml.
[CmdletBinding()]
param(
    [string]$Output = (Join-Path $PSScriptRoot "../out/local-$([guid]::NewGuid().ToString('N'))"),
    [switch]$TestInstall
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Payload.ps1"
$Output = [IO.Path]::GetFullPath($Output,$PWD.Path)
if (Test-Path -LiteralPath $Output) { throw 'Choose a new output directory.' }
if (!(Test-Path "$root/out/compiler/Inno/ISCC.exe")) { & "$PSScriptRoot/Get-Compiler.ps1" }
$version = ([xml](Get-Content "$root/Directory.Build.props" -Raw)).Project.PropertyGroup.Version
New-Candidate $Output $version
Assert-Candidate $Output $version
& "$PSScriptRoot/Compile.ps1" -Output $Output
New-Downloads $Output $version
if ($TestInstall) { & "$PSScriptRoot/Test-Install.ps1" -Output $Output }
Write-Host "Unsigned local downloads in $Output"
Get-Content "$Output/SHA256SUMS.txt"
