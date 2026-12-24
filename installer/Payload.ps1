#Requires -Version 7.4
# Shared by local packaging and the two public release jobs.
$root = Split-Path $PSScriptRoot
$firstParty = 'EeidTools.dll','EeidTools.exe'
$vendor = 'Microsoft.Identity.Client.dll','Microsoft.IdentityModel.Abstractions.dll'
$notices = 'LICENSE','NOTICE.md','TRADEMARKS.md','THIRD-PARTY-NOTICES.md'
$coreFiles = $firstParty + $vendor + $notices + @('EeidTools.deps.json','EeidTools.runtimeconfig.json')

function Get-PayloadHashes($Folder) {
    $hashes = [ordered]@{}
    foreach ($item in Get-ChildItem -LiteralPath $Folder -Force -Recurse) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Link in payload: $item" }
        if ($item.PSIsContainer) { continue }
        $name = [IO.Path]::GetRelativePath($Folder,$item.FullName).Replace('\','/')
        if (!$item.Length) { throw "Empty file: $name" }
        $hashes[$name] = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash
    }
    return $hashes
}

function Assert-Payload($Folder,$Version) {
    foreach ($name in $coreFiles + @('coreclr.dll','hostfxr.dll','PresentationFramework.dll','System.Private.CoreLib.dll')) {
        if (!(Test-Path -LiteralPath "$Folder/$name" -PathType Leaf)) { throw "Missing $name." }
    }
    foreach ($name in $vendor) {
        $sig = Get-AuthenticodeSignature -LiteralPath "$Folder/$name"
        if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch '(^|, )O=Microsoft Corporation(,|$)') {
            throw "Invalid vendor signature on $name."
        }
    }
    if ([Diagnostics.FileVersionInfo]::GetVersionInfo("$Folder/EeidTools.dll").ProductVersion -cne $Version) {
        throw 'Published version mismatch.'
    }
}

function New-Candidate($Output,$Version) {
    $bundle = Join-Path $Output 'candidate'
    $folder = Join-Path $bundle 'EeidTools'
    if (Test-Path -LiteralPath $bundle) { throw 'Build in a clean output folder.' }
    dotnet publish "$root/src/EeidTools.csproj" -c Release -r win-x64 --self-contained true -p:DebugType=embedded -p:PublishSingleFile=false -p:PublishTrimmed=false -o $folder
    if ($LASTEXITCODE) { throw 'Self-contained publish failed.' }
    foreach ($file in $notices) { Copy-Item -LiteralPath "$root/$file" -Destination $folder }
    Assert-Payload $folder $Version

    # Only admit runtime files from the exact packs resolved by this publish. WPF uses
    # a subset of the Desktop pack, including culture-specific satellite assemblies.
    $frameworks = (Get-Content "$folder/EeidTools.runtimeconfig.json" -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks
    if (Compare-Object @('Microsoft.NETCore.App','Microsoft.WindowsDesktop.App') @($frameworks.name) -CaseSensitive) {
        throw 'Unexpected runtime packs.'
    }
    $cache = (Get-Content "$root/src/obj/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable).packageFolders.Keys
    $sources = @{}
    foreach ($framework in $frameworks) {
        $relative = "$($framework.name).Runtime.win-x64/$($framework.version)"
        $pack = $cache | ForEach-Object { Join-Path $_ $relative } | Where-Object { Test-Path $_ } | Select-Object -First 1
        if (!$pack) { throw "Missing runtime pack $relative." }
        $runtime = ([xml](Get-Content "$pack/data/RuntimeList.xml" -Raw)).FileList.File
        foreach ($item in $runtime) {
            $name = $item.Path -replace '^runtimes/win-x64/(lib/net10.0|native)/',''
            if (!$sources.ContainsKey($name)) { $sources[$name] = @() }
            $sources[$name] += "$pack/$($item.Path)"
        }
        $licenses = "licenses/$($framework.name)"
        New-Item -ItemType Directory "$folder/$licenses" | Out-Null
        $docs = Get-ChildItem -LiteralPath $pack -File | Where-Object Name -Match '^(LICENSE(\.txt)?|THIRD-PARTY-NOTICES\.txt)$'
        if (!($docs.Name -match '^LICENSE')) { throw "Missing license for $relative." }
        foreach ($doc in $docs) {
            Copy-Item -LiteralPath $doc.FullName -Destination "$folder/$licenses"
            $sources["$licenses/$($doc.Name)"] = @($doc.FullName)
        }
    }
    $files = Get-PayloadHashes $folder
    foreach ($name in $files.Keys) {
        if ($name -cin $coreFiles) { continue }
        $matchesPack = $false
        foreach ($path in $sources[$name]) {
            if ($path -and (Get-FileHash -LiteralPath $path).Hash -ceq $files[$name]) { $matchesPack = $true; break }
        }
        if (!$matchesPack) { throw "Unexpected package file or changed runtime: $name" }
    }
    @{version=$Version;commit=$env:GITHUB_SHA;files=$files} | ConvertTo-Json | Set-Content "$bundle/manifest.json" -Encoding utf8NoBOM
}

function Assert-Signature($Path) {
    $sig = Get-AuthenticodeSignature -LiteralPath $Path
    $publisher = if ($env:ARTIFACT_SIGNING_PUBLISHER) { $env:ARTIFACT_SIGNING_PUBLISHER } else { 'Patience0 LLC' }
    if ($sig.Status -ne 'Valid' -or !$sig.TimeStamperCertificate -or
        $sig.SignerCertificate.GetNameInfo('SimpleName',$false) -cne $publisher) {
        throw "Missing or invalid signature, publisher or timestamp on $Path."
    }
}

function Assert-Candidate($Output,$Version,[switch]$Signed) {
    $bundle = Join-Path $Output 'candidate'
    $folder = Join-Path $bundle 'EeidTools'
    $record = Get-Content "$bundle/manifest.json" -Raw | ConvertFrom-Json -AsHashtable
    if ($record.version -cne $Version -or $record.commit -cne $env:GITHUB_SHA) { throw 'Manifest is for a different build.' }
    $files = Get-PayloadHashes $folder
    if (Compare-Object @($record.files.Keys) @($files.Keys) -CaseSensitive) { throw 'Unexpected package contents.' }
    Assert-Payload $folder $Version
    foreach ($name in $files.Keys) {
        if ($Signed -and $name -cin $firstParty) {
            Assert-Signature "$folder/$name"
        } elseif ($files[$name] -cne $record.files[$name]) { throw "Unexpected change to $name." }
    }
}

function Get-Checksums($Output,$Version) {
    foreach ($suffix in 'Setup.exe','Portable.zip') {
        $name = "EeidTools-$Version-$suffix"
        (Get-FileHash -LiteralPath "$Output/$name" -Algorithm SHA256).Hash.ToLowerInvariant() + "  $name"
    }
}

function New-Downloads($Output,$Version) {
    $folder = "$Output/candidate/EeidTools"
    $zip = "$Output/EeidTools-$Version-Portable.zip"
    $check = "$Output/portable-check"
    if (Test-Path $check) { throw 'Use a fresh output directory for portable verification.' }
    [IO.Compression.ZipFile]::CreateFromDirectory($folder,$zip)
    [IO.Compression.ZipFile]::ExtractToDirectory($zip,$check)
    $original = Get-PayloadHashes $folder
    $copy = Get-PayloadHashes $check
    if (Compare-Object @($original.Keys) @($copy.Keys) -CaseSensitive) { throw 'Unexpected portable ZIP contents.' }
    foreach ($name in $original.Keys) {
        if ($original[$name] -cne $copy[$name]) { throw "Portable copy differs: $name." }
    }
    $process = Start-Process "$check/EeidTools.exe" -ArgumentList '--verify-package' -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode) { throw "Portable startup failed ($($process.ExitCode))." }
    Get-Checksums $Output $Version | Set-Content "$Output/SHA256SUMS.txt" -Encoding ascii
    Write-Host "PASS portable startup and $($copy.Count) verified files"
}
