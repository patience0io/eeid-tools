<#
.SYNOPSIS
Checks source for secrets and for files that should not be published.

.DESCRIPTION
CI runs this on every push and pull request. The maintainer also runs it on each source snapshot before it
is published. It only reads files: it changes nothing and contacts nothing.

In a git working tree it checks the tracked files that a source snapshot would contain, leaving out those
marked export-ignore in .gitattributes. In any other folder it checks every file.

It reports:
- private keys, cloud and GitHub tokens, and credentials written into source
- key, certificate store, credential, and binary files
- editor, assistant, and build output folders
- email addresses outside the reserved example domains, such as example.org
- Windows profile paths other than C:\Users\Public and C:\Users\Operator
- files larger than -MaxFileSizeMB
- any text matching -ForbiddenPattern

Exit code 0 means nothing was found. Exit code 1 means at least one finding, each printed as path:line: reason.

.EXAMPLE
.\.github\scripts\Test-PublicContent.ps1 -Path .
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $Path,

    # Extra regular expressions that must not appear in any text file, such as private names.
    [string[]] $ForbiddenPattern = @(),

    # Addresses allowed besides the reserved lab and example domains.
    [string[]] $AllowedEmail = @('opensource@patience0.io'),

    [int] $MaxFileSizeMB = 5
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$root = (Resolve-Path -LiteralPath $Path).ProviderPath.TrimEnd('\', '/')

# Tracked files when $root is the top of a git working tree; every file otherwise.
$files = $null
$top = $null
try { $top = (& git -C $root rev-parse --show-toplevel 2>$null) } catch { $top = $null }
if ($LASTEXITCODE -eq 0 -and $top -and ((Resolve-Path -LiteralPath $top).ProviderPath.TrimEnd('\', '/') -eq $root)) {
    # Only the private checkout needs export exclusions. Public CI must inspect every tracked file.
    $private = Test-Path -LiteralPath (Join-Path $root 'maintainer/Publish-PublicSnapshot.ps1')
    $filter = if ($private -and $env:GITHUB_REPOSITORY -ne 'patience0io/eeid-tools') { ':(attr:!export-ignore)' } else { '.' }
    $files = @(& git -C $root -c core.quotePath=false ls-files -- $filter | Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $root $_) -PathType Leaf) })
    if ($LASTEXITCODE -ne 0 -or !$files.Count) { throw 'Unable to enumerate source files.' }
}
else {
    $files = @(Get-ChildItem -LiteralPath $root -Recurse -File -Force | ForEach-Object { $_.FullName.Substring($root.Length + 1) })
}
$global:LASTEXITCODE = 0

$pathRules = @(
    @{ Pattern = '^docs/plans/|^\.gitattributes$|^out/'; Reason = 'private plan, export control or package output' },
    @{ Pattern = '(^|/)(_genAI|\.cursor|\.claude|\.local|\.vs|\.idea|bin|obj|TestResults|maintainer|Claude outputs)/'; Reason = 'private, assistant, or build output folder' },
    @{ Pattern = '(^|/)\.git/'; Reason = 'git metadata' },
    @{ Pattern = '(^|/)(CLAUDE|AGENTS|GEMINI|COPILOT)\.md$|(^|/)\.(cursorrules|windsurfrules|aider[^/]*)$'; Reason = 'assistant instructions file' },
    @{ Pattern = '\.(pfx|p12|pem|key|snk|pvk|jks|keystore|kdbx|ppk|publishsettings)$|(^|/)\.env(\.[^/]*)?$|(^|/)id_(rsa|dsa|ecdsa|ed25519)$'; Reason = 'key or credential file' },
    @{ Pattern = '\.(zip|7z|rar|exe|dll|pdb|msi|nupkg|cab)$'; Reason = 'binary or build output' },
    @{ Pattern = '\.(log|tmp|bak|orig|rej|swp)$|(^|/)(Thumbs\.db|\.DS_Store)$'; Reason = 'leftover file' }
)

$contentRules = @(
    @{ Pattern = '-----BEGIN ((RSA|EC|DSA|OPENSSH|ENCRYPTED|PGP) )?PRIVATE KEY'; Reason = 'private key' },
    @{ Pattern = '\bAKIA[0-9A-Z]{16}\b'; Reason = 'AWS access key' },
    @{ Pattern = '\bgh[pousr]_[A-Za-z0-9]{36,}\b|\bgithub_pat_[A-Za-z0-9_]{22,}'; Reason = 'GitHub token' },
    @{ Pattern = '\bxox[abprs]-[A-Za-z0-9-]{10,}'; Reason = 'Slack token' },
    @{ Pattern = '(?i)AccountKey=[A-Za-z0-9+/=]{20,}|SharedAccessKey=[A-Za-z0-9+/=]{20,}'; Reason = 'Azure key' },
    @{ Pattern = '\beyJ[A-Za-z0-9_-]{10,}\.eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}'; Reason = 'JSON web token' },
    @{ Pattern = '(?i)\b(password|passwd|pwd|secret|client_secret|api[_-]?key|access[_-]?token)\b\s*[:=]\s*[''"](?!DO_NOT_EXPORT|EmailPassword-OAUTH)[^''"\s$]{8,}[''"]'; Reason = 'credential written in source' },
    @{ Pattern = '(?i)\b[a-z]:\\{1,2}users\\{1,2}(?!(public|default|operator)\b|<|\$|%)[a-z0-9._-]+'; Reason = 'Windows profile path' }
)
foreach ($pattern in $ForbiddenPattern) { $contentRules += @{ Pattern = $pattern; Reason = 'forbidden text: ' + $pattern } }

$emailPattern = '(?i)\b[a-z0-9._%+-]+@[a-z0-9.-]+\.[a-z]{2,}\b'
$reservedDomain = '(?i)@([a-z0-9-]+\.)*(local|test|example|invalid|localhost|lab|corp)$|(?i)@([a-z0-9-]+\.)*example\.(com|org|net|onmicrosoft\.com)$|(?i)@odata\.[a-z]+$'
$allowed = @{}
foreach ($address in $AllowedEmail) { $allowed[$address.ToLowerInvariant()] = $true }

$findings = New-Object System.Collections.Generic.List[string]
$maxBytes = [int64]$MaxFileSizeMB * 1MB

foreach ($relative in $files) {
    $unix = $relative -replace '\\', '/'
    $full = Join-Path $root $relative

    foreach ($rule in $pathRules) {
        if ($unix -match $rule.Pattern) { $findings.Add("${unix}: $($rule.Reason)") }
    }

    $item = Get-Item -LiteralPath $full -Force
    if ($item.Length -gt $maxBytes) {
        $findings.Add("${unix}: larger than $MaxFileSizeMB MB")
        continue
    }

    $bytes = [System.IO.File]::ReadAllBytes($full)
    $probe = [Math]::Min($bytes.Length, 8000)
    if ($probe -gt 0 -and ([Array]::IndexOf($bytes, [byte]0, 0, $probe) -ge 0)) { continue }

    $text = [System.Text.Encoding]::UTF8.GetString($bytes)
    $lines = $text -split "`n"
    for ($i = 0; $i -lt $lines.Length; $i++) {
        $line = $lines[$i]
        foreach ($rule in $contentRules) {
            if ($line -match $rule.Pattern) { $findings.Add("${unix}:$($i + 1): $($rule.Reason)") }
        }
        foreach ($match in [regex]::Matches($line, $emailPattern)) {
            $address = $match.Value.ToLowerInvariant()
            if (-not $allowed.ContainsKey($address) -and $address -notmatch $reservedDomain) {
                $findings.Add("${unix}:$($i + 1): email address $($match.Value)")
            }
        }
    }
}

if ($findings.Count -gt 0) {
    $findings | ForEach-Object { Write-Output $_ }
    Write-Output "Content check: $($findings.Count) finding(s) in $($files.Count) files."
    exit 1
}

Write-Output "Content check: $($files.Count) files, nothing found."
exit 0
