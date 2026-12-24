#Requires -Version 7
param(
    [string]$Output = (Join-Path $PSScriptRoot '..\out'),
    [string]$Compiler = (Join-Path $PSScriptRoot '..\out\compiler\Inno\ISCC.exe'),
    [ValidateSet('Development','PrepareSigning','Signed')][string]$Mode = 'Development',
    [string]$TestRoot,
    [string]$TestVersion
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$version = ([xml](Get-Content "$PSScriptRoot\..\Directory.Build.props" -Raw)).Project.PropertyGroup.Version
$Output = (Resolve-Path $Output).Path
$package = "$Output\candidate\EeidTools"
$arguments = @('/Q',"/DPayload=$package","/DFileList=$Output\installed.files","/O$Output")
if ($TestRoot) {
    if ($Mode -ne 'Development' -or $TestRoot -notmatch '\\EeidTest-[0-9a-f]{32}\\App$' -or
        $TestRoot -ne "$Output\App") { throw 'Invalid test install path.' }
    $arguments += "/DTestRoot=$TestRoot"
    $version = $TestVersion
}
if ($version -notmatch '^\d+\.\d+\.\d+$' -or !(Test-Path "$package\EeidTools.exe")) { throw 'Check version and publish the app first.' }
$arguments += "/DVersion=$version"
Get-ChildItem $package -File -Recurse | ForEach-Object { [IO.Path]::GetRelativePath($package,$_.FullName) } | Set-Content "$Output\installed.files" -Encoding utf8BOM
if ($Mode -ne 'Development') {
    $cache = "$Output\uninstaller"
    if ($Mode -eq 'PrepareSigning') { New-Item $cache -ItemType Directory | Out-Null }
    if ($Mode -eq 'Signed') {
        $file = Get-ChildItem $cache -Filter '*.e32'
        $signed = "$cache\uninstall.exe"
        if (@($file).Count -ne 1 -or (Get-AuthenticodeSignature $signed).Status -ne 'Valid') { throw 'Invalid signed uninstaller.' }
        Copy-Item $signed -Destination $file.FullName -Force
    }
    $arguments += "/DSignDir=$cache"
}
if ($Mode -eq 'PrepareSigning') {
    # ISCC deliberately stops after emitting the unsigned uninstaller on pass one.
    $log = & $Compiler @arguments "$PSScriptRoot\EeidTools.iss" 2>&1
    $file = Get-ChildItem $cache -Filter '*.e32'
    if (!$LASTEXITCODE -or @($file).Count -ne 1 -or "$log" -notmatch 'Signed uninstaller mode is enabled') {
        throw "Expected one Inno uninstaller to sign. $log"
    }
    Copy-Item $file.FullName "$cache\uninstall.exe"
    $global:LASTEXITCODE = 0
} else {
    & $Compiler @arguments "$PSScriptRoot\EeidTools.iss"
    if ($LASTEXITCODE) { throw 'Installer compilation failed.' }
}
