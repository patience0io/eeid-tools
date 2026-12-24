# Azure Automation PowerShell 7.4 with Microsoft.Graph.Authentication.
# Use a dedicated application and an Automation certificate asset. Never print the certificate.
# Preview first. For an approved pilot repeat with -ApplyTo equal to the destination tenant GUID.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if ($TenantId -ne [guid]::Empty -and (!$ApplyTo -or $ApplyTo -eq $TenantId.ToString())) {
    $write = [bool]$ApplyTo
} else { throw 'Check the destination tenant ID and ApplyTo.' }

function Open-Directory([guid]$directory,[guid]$app,[string]$asset) {
    $certificate = Get-AutomationCertificate -Name $asset
    if (!$certificate) { throw 'Certificate asset missing.' }
    if($certificate.NotAfter -and $certificate.NotAfter -lt (Get-Date).AddDays(14)){Write-Warning 'Certificate expires within 14 days. Rotate it.'}
    Connect-MgGraph -TenantId $directory -ClientId $app -Certificate $certificate -ContextScope Process -NoWelcome | Out-Null
    $ctx = Get-MgContext
    if ($ctx.TenantId -ne $directory.ToString() -or $ctx.ClientId -ne $app.ToString() -or $ctx.AuthType -ne 'AppOnly') {
        throw 'Unexpected Graph context.'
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
    if ($null -eq $body) { Invoke-MgGraphRequest -Method $method -Uri "https://graph.microsoft.com/v1.0/$path" | Out-Null; return }
    Invoke-MgGraphRequest -Method $method -Uri "https://graph.microsoft.com/v1.0/$path" -ContentType 'application/json' -Body ($body | ConvertTo-Json -Depth 6 -Compress) | Out-Null
}
