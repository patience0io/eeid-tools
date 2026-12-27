#Requires -Version 7.4
# Manual public release workflow. Use installer/Build.ps1 for unsigned testing.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Notes','Check','Build','Verify','PrepareSigning','Compile','Package','Draft')][string]$Action,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$repo='patience0io/eeid-tools'
. "$PSScriptRoot/../../installer/Payload.ps1"
$outputDir=Join-Path $root 'out'
$setup="EeidTools-$Version-Setup.exe"
$zip="EeidTools-$Version-Portable.zip"
$tag="v$Version"

function Get-ReleaseNotes {
    $props=[xml](Get-Content "$root/Directory.Build.props" -Raw)
    if($props.Project.PropertyGroup.Version -cne $Version){throw 'The version must match Directory.Build.props.'}
    # The version selects the notes. A date or other heading suffix is informational.
    $pattern='(?ms)^##[ \t]+\['+[regex]::Escape($Version)+'\](?:[ \t]+-[ \t]+[^\r\n]*)?[ \t]*\r?\n(.*?)(?=^##[ \t]+|\z)'
    $sections=[regex]::Matches((Get-Content "$root/CHANGELOG.md" -Raw),$pattern)
    if($sections.Count -ne 1 -or !$sections[0].Groups[1].Value.Trim()){throw "Expected one nonempty ## [$Version] section in CHANGELOG.md."}
    # A release page can't open links relative to the repository. Point them at the files of this version.
    $sections[0].Groups[1].Value.Trim() -replace '\]\((?![a-z][a-z0-9+.-]*:|[#/])(?:\./)?',"](https://github.com/$repo/blob/$tag/"
}

function Read-GitHub($route,$query){
    $items=gh api --hostname github.com --paginate ("repos/$repo/"+$route).TrimEnd("/") --jq $query
    if($LASTEXITCODE){throw "GitHub lookup failed for $route."}
    $items
}
function Assert-ReleaseTarget {
    if($env:GITHUB_REPOSITORY -cne $repo -or $env:GITHUB_REF -cne 'refs/heads/main' -or
       $env:GITHUB_EVENT_NAME -cne 'workflow_dispatch' -or $env:GITHUB_SHA -notmatch '^[0-9a-f]{40,64}$'){
        throw 'Manual dispatch from public main required.'
    }
    if((Read-GitHub '' '.visibility') -cne 'public' -or
       (Read-GitHub 'git/ref/heads/main' '.object.sha') -cne $env:GITHUB_SHA){throw 'Repository visibility or main SHA changed.'}
    if($tag -in @(Read-GitHub 'tags?per_page=100' '.[].name') -or
       $tag -in @(Read-GitHub 'releases?per_page=100' '.[].tag_name')){throw 'This tag, draft or release already exists.'}
}
function Assert-SignedBuild {
    Assert-Candidate $outputDir $Version -Signed
    Assert-Signature "$outputDir/uninstaller/uninstall.exe"
    Assert-Signature "$outputDir/$setup"
    if ([Diagnostics.FileVersionInfo]::GetVersionInfo("$outputDir/$setup").FileVersion.Trim() -cne "$Version.0") {
        throw 'Installer version mismatch.'
    }
}
$notes=Get-ReleaseNotes
switch ($Action) {
    'Notes' { $notes }
    'Check' { Assert-ReleaseTarget }
    'Build' { New-Candidate $outputDir $Version }
    'Verify' { Assert-Candidate $outputDir $Version }
    'PrepareSigning' {
        Assert-Candidate $outputDir $Version
        & "$root/installer/Compile.ps1" -Output $outputDir -Mode PrepareSigning
    }
    'Compile' {
        Assert-Candidate $outputDir $Version -Signed
        Assert-Signature "$outputDir/uninstaller/uninstall.exe"
        & "$root/installer/Compile.ps1" -Output $outputDir -Mode Signed
    }
    'Package' {
        Assert-SignedBuild
        New-Downloads $outputDir $Version
        $notes | Set-Content "$outputDir/notes.md" -Encoding utf8NoBOM
    }
    'Draft' {
        Assert-ReleaseTarget
        Assert-SignedBuild
        $hashes = "$outputDir/SHA256SUMS.txt"
        if (Compare-Object @(Get-Checksums $outputDir $Version) @(Get-Content $hashes) -CaseSensitive) {
            throw 'Download checksum changed.'
        }
        $flags=@('--draft')
        if ($Version.StartsWith('0.')) { $flags+='--prerelease' }
        gh release create $tag "$outputDir/$setup" "$outputDir/$zip" $hashes --repo "github.com/$repo" @flags --target $env:GITHUB_SHA --title "Tools for Entra External ID $Version" --notes-file "$outputDir/notes.md"
        if ($LASTEXITCODE) { throw 'Draft creation failed. Inspect existing drafts before retrying.' }
    }
}
