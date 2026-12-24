#Requires -Version 7.4
# Independent stages for the manual public release workflow. Build and Verify work offline.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Check','Build','Verify','Package','Draft')][string]$Action,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$repo='patience0io/eeid-tools'
$root=(Resolve-Path "$PSScriptRoot/../..").ProviderPath
$bundle="$root/out/candidate"
$app="$bundle/EeidTools"
$asset="EeidTools-$Version-win-x64.zip"
$tag="v$Version"
$firstParty=@('EeidTools.dll','EeidTools.exe')
$vendor=@('Microsoft.Identity.Client.dll','Microsoft.IdentityModel.Abstractions.dll')
$notices=@('LICENSE','NOTICE.md','TRADEMARKS.md','THIRD-PARTY-NOTICES.md')
$expected=$firstParty+$vendor+$notices+@('EeidTools.deps.json','EeidTools.runtimeconfig.json')

function Get-ReleaseNotes {
    $props=[xml](Get-Content "$root/Directory.Build.props" -Raw)
    if($props.Project.PropertyGroup.Version -cne $Version){throw 'The version must match Directory.Build.props.'}
    $pattern='(?ms)^## \['+[regex]::Escape($Version)+'\] - (\d{4}-\d{2}-\d{2})\r?\n(.*?)(?=^## |\z)'
    $sections=[regex]::Matches((Get-Content "$root/CHANGELOG.md" -Raw),$pattern)
    if($sections.Count -ne 1 -or !$sections[0].Groups[2].Value.Trim()){throw 'Expected one dated, nonempty changelog section.'}
    [void][datetime]::ParseExact($sections[0].Groups[1].Value,'yyyy-MM-dd',[cultureinfo]::InvariantCulture)
    $sections[0].Groups[2].Value.Trim()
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
function Get-Manifest {
    $files=@(Get-ChildItem -LiteralPath $app -Force)
    if(@($files | Where-Object {$_.PSIsContainer -or $_.LinkType -or !$_.Length}).Count -or
       (Compare-Object $expected $files.Name -CaseSensitive)){throw 'Unexpected package contents.'}
    foreach($name in $vendor){
        $sig=Get-AuthenticodeSignature -LiteralPath "$app/$name"
        if($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch '(^|, )O=Microsoft Corporation(,|$)'){
            throw "Invalid vendor signature on $name."
        }
    }
    if([Diagnostics.FileVersionInfo]::GetVersionInfo("$app/EeidTools.dll").ProductVersion -cne $Version){
        throw 'Published version mismatch.'
    }
    $hashes=[ordered]@{}
    foreach($name in $expected){$hashes[$name]=(Get-FileHash -LiteralPath "$app/$name" -Algorithm SHA256).Hash}
    $hashes
}
function Assert-Candidate([switch]$Signed){
    $hashes=Get-Manifest
    $record=Get-Content -LiteralPath "$bundle/manifest.json" -Raw | ConvertFrom-Json -AsHashtable
    if($record.version -cne $Version -or $record.commit -cne $env:GITHUB_SHA -or
       (Compare-Object $expected @($record.files.Keys) -CaseSensitive)){throw 'Manifest is for a different build.'}
    foreach($name in $expected){
        if($Signed -and $firstParty -contains $name){
            $sig=Get-AuthenticodeSignature -LiteralPath "$app/$name"
            $publisher=if($env:ARTIFACT_SIGNING_PUBLISHER){$env:ARTIFACT_SIGNING_PUBLISHER}else{'Patience0 LLC'}
            if($sig.Status -ne 'Valid' -or !$sig.TimeStamperCertificate -or
               $sig.SignerCertificate.GetNameInfo('SimpleName',$false) -cne $publisher){
                throw "Missing or invalid signature, publisher or timestamp on $name."
            }
        }elseif($hashes[$name] -cne $record.files[$name]){throw "Unexpected change to $name."}
    }
}
$notes=Get-ReleaseNotes
switch($Action){
    'Check' { Assert-ReleaseTarget }
    'Build' {
        if(Test-Path $bundle){throw 'Build in a clean checkout.'}
        dotnet publish "$root/src/EeidTools.csproj" -c Release -r win-x64 --self-contained false -p:DebugType=embedded -o $app
        if($LASTEXITCODE){throw 'Publish failed.'}
        foreach($file in $notices){Copy-Item -LiteralPath "$root/$file" -Destination $app}
        @{version=$Version;commit=$env:GITHUB_SHA;files=(Get-Manifest)} |
            ConvertTo-Json | Set-Content "$bundle/manifest.json" -Encoding utf8NoBOM
    }
    'Verify' { Assert-Candidate }
    'Package' {
        Assert-Candidate -Signed
        [IO.Compression.ZipFile]::CreateFromDirectory($app,"$root/out/$asset")
        $checksum=(Get-FileHash "$root/out/$asset" -Algorithm SHA256).Hash.ToLowerInvariant()
        "$checksum  $asset" | Set-Content "$root/out/SHA256SUMS.txt" -Encoding ascii
        $notes | Set-Content "$root/out/notes.md" -Encoding utf8NoBOM
    }
    'Draft' {
        Assert-ReleaseTarget
        Assert-Candidate -Signed
        $checksum=(Get-FileHash "$root/out/$asset" -Algorithm SHA256).Hash.ToLowerInvariant()
        if((Get-Content "$root/out/SHA256SUMS.txt" -Raw).Trim() -cne "$checksum  $asset"){throw 'ZIP checksum changed.'}
        $flags=@('--draft')
        if($Version.StartsWith('0.')){$flags+='--prerelease'}
        gh release create $tag "$root/out/$asset" "$root/out/SHA256SUMS.txt" --repo "github.com/$repo" @flags --target $env:GITHUB_SHA --title "Tools for Entra External ID $Version" --notes-file "$root/out/notes.md"
        if($LASTEXITCODE){throw 'Draft creation failed. Inspect existing drafts before retrying.'}
    }
}
