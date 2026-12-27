# Azure Automation PowerShell 7.4 with Microsoft.Graph.Authentication.
# Use a dedicated application and an Automation certificate asset. Never print the certificate.
# Preview first. For an approved pilot repeat with -ApplyTo equal to the destination tenant GUID.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if ($TenantId -ne [guid]::Empty -and (!$ApplyTo -or $ApplyTo -eq $TenantId.ToString())) {
    $write = [bool]$ApplyTo
} else { throw 'Check the destination tenant ID and ApplyTo.' }

function Open-Directory([guid]$directory,[guid]$app,[string]$asset,[string[]]$needs) {
    if ($PSVersionTable.PSVersion -lt [version]'7.4') { throw "This job needs PowerShell 7.4, but it ran on $($PSVersionTable.PSVersion). Link the runbook to its 7.4 runtime environment. No changes." }
    $certificate = Get-AutomationCertificate -Name $asset
    if (!$certificate) { throw 'Certificate asset missing.' }
    if($certificate.NotAfter -and $certificate.NotAfter -lt (Get-Date).AddDays(14)){Write-Warning 'Certificate expires within 14 days. Rotate it.'}
    for ($try = 1; ; $try++) {
        Connect-MgGraph -TenantId $directory -ClientId $app -Certificate $certificate -ContextScope Process -NoWelcome | Out-Null
        $ctx = Get-MgContext
        if ($ctx.TenantId -ne $directory.ToString() -or $ctx.ClientId -ne $app.ToString() -or $ctx.AuthType -ne 'AppOnly') {
            throw 'Unexpected Graph context.'
        }
        # The sign-in lists the approved permissions. A new approval can take a few minutes to show up in it.
        $script:allowed = @($ctx.Scopes | Where-Object { $_ })
        if (!$allowed -or @($needs | Where-Object { $_ -in $allowed })) { break }
        if (!$write) { Write-Warning "The job's sign-in doesn't include $($needs[0]) yet. Counting works without it. Changes need it."; break }
        if ($try -gt 20) { throw "The job's sign-in still doesn't include $($needs[0]) after 10 minutes. An administrator must approve it for the app $app in the external tenant. No changes." }
        if ($try -eq 1) { Write-Warning "The job's sign-in doesn't include $($needs[0]) yet. Waiting up to 10 minutes for the approval to arrive." }
        Disconnect-MgGraph -ErrorAction SilentlyContinue | Out-Null
        Start-Sleep -Seconds 30
    }
    Write-Information "Verified tenant $directory" -InformationAction Continue
}
function Read-Graph($path) {
    $url = "https://graph.microsoft.com/v1.0/$path"
    $visited=[Collections.Generic.HashSet[string]]::new()
    while ($url) {
        if(!$visited.Add($url)){throw 'Repeated Graph page.'}
        if (!$url.StartsWith('https://graph.microsoft.com/v1.0/')) { throw 'Unexpected page link.' }
        $page = Invoke-MgGraphRequest -Method GET -Uri $url
        if ($null -eq $page.value) { throw 'Expected a Graph collection.' }
        $page.value
        $url = $page.'@odata.nextLink'
    }
}
function Send-Change($method,$path,$body) {
    if (!$write) { throw 'Preview only.' }
    try {
        if ($null -eq $body) { Invoke-MgGraphRequest -Method $method -Uri "https://graph.microsoft.com/v1.0/$path" | Out-Null; return }
        Invoke-MgGraphRequest -Method $method -Uri "https://graph.microsoft.com/v1.0/$path" -ContentType 'application/json' -Body ($body | ConvertTo-Json -Depth 6 -Compress) | Out-Null
    } catch {
        # Says which permissions the refused sign-in had, so the cause is clear.
        if ("$_" -match 'Forbidden|Authorization_RequestDenied' -and !$script:told) { $script:told = $true; Write-Warning "Entra refused a change. The job's sign-in had: $($allowed -join ', ')" }
        throw
    }
}
