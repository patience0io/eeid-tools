# Build machine only. Keep the compiler out of PATH and the product.
#Requires -Version 7
param([string]$Installer)
$ErrorActionPreference = 'Stop'
$dir = Join-Path $PSScriptRoot '..\out\compiler'
New-Item -ItemType Directory -Path $dir -Force | Out-Null
$dir = (Resolve-Path $dir).Path
$setup = Join-Path $dir 'innosetup-6.7.4.exe'
$hash = 'a549929319f9120716677c685535ca4671e4b937b5fdc87e2585f32d8eb30e8c'
if ($Installer) {
    $setup = (Resolve-Path -LiteralPath $Installer).Path
} elseif (!(Test-Path -LiteralPath $setup)) {
    Invoke-WebRequest 'https://github.com/jrsoftware/issrc/releases/download/is-6_7_4/innosetup-6.7.4.exe' -OutFile $setup
}
if ((Get-FileHash $setup).Hash -ne $hash -or (Get-AuthenticodeSignature $setup).Status -ne 'Valid') {
    throw 'Inno Setup download failed integrity or signature verification.'
}
$process = Start-Process -FilePath $setup -ArgumentList "/PORTABLE=1 /CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOICONS /DIR=""$dir\Inno""" -WindowStyle Hidden -Wait -PassThru
if ($process.ExitCode -or !(Test-Path "$dir\Inno\ISCC.exe")) { throw "Inno Setup extraction failed ($($process.ExitCode))." }
