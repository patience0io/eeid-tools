# Run Release desktop checks first. Synthetic data and mocked Graph calls only.
$ErrorActionPreference='Stop'
$folder=Join-Path $PSScriptRoot 'bin/Release/net10.0-windows'
$params=@{TenantId='11111111-1111-1111-1111-111111111111';ClientId='22222222-2222-2222-2222-222222222222'}
$simulation=@{writes=0;app=[guid]::NewGuid().ToString();user=[guid]::NewGuid().ToString()}
function Assert-Result($ok,$label) { if (!$ok) { throw $label }; Write-Host "PASS $label" }
function Import-Module { param($Name,$MinimumVersion) }
function Connect-MgGraph($TenantId,$ClientId,$Scopes,$Environment,$ContextScope,[switch]$NoWelcome) {
    $simulation.ctx=@{TenantId="$TenantId";ClientId="$ClientId";AuthType='Delegated'}
    $simulation.scopes=$Scopes
}
function Get-MgContext { $simulation.ctx }
function Disconnect-MgGraph { $simulation.ctx=$null }
function Get-MgRequestContext { @{MaxRetry=0} }
function Set-MgRequestContext($MaxRetry) {}
function Read-Host {param($Prompt)
    'pilot.example'
}
function Invoke-MgGraphRequest($Method,$Uri,$Body,$OutputType,$ContentType,[switch]$SkipHttpErrorCheck) {
    $response=[Net.Http.HttpResponseMessage]::new()
    if ($Method -eq 'POST') {
        $simulation.writes++
        $payload=$Body | ConvertFrom-Json
        $simulation.enabled=$payload.accountEnabled
        $simulation.change=$payload.passwordProfile.forceChangePasswordNextSignIn
        $data=@{id=$simulation.user}
    } elseif ($Uri -like '*/organization?*') {
        $data=@{value=@(@{id=$params.TenantId;displayName='Pilot';tenantType='CIAM';verifiedDomains=@(@{name='pilot.example';isDefault=$true})})}
    } elseif ($Uri -like '*/auditLogs/signIns?*') {
        $item=@{id=[guid]::NewGuid().ToString();appId=$simulation.app;userId=$simulation.user;userDisplayName='Test'
            createdDateTime=[datetimeoffset]::UtcNow.AddHours(-1);status=@{errorCode=0}}
        $bad=$item.Clone(); $bad.id=[guid]::NewGuid().ToString(); $bad.status=@{errorCode=1}
        $again=$item.Clone(); $again.id=[guid]::NewGuid().ToString()
        $data=@{value=@($item,$bad,$again,$again)}
    } elseif ($Uri -like '*filter=*') { $data=@{value=@()} }
    elseif ($Uri -like '*next=1') { $data=@{value=@(@{id=$simulation.app;displayName='Second'})} }
    else {
        $data=@{value=@(@{id=$simulation.user;displayName='=Formula'});'@odata.nextLink'='https://graph.microsoft.com/v1.0/users?next=1'}
    }
    $response.Content=[Net.Http.StringContent]::new(($data | ConvertTo-Json -Depth 7))
    return $response
}
$temporary=[IO.Directory]::CreateTempSubdirectory('eeid-report-')
$csv=Join-Path $temporary.FullName 'report.csv'
& "$folder/TenantUsers.ps1" @params -ExportPath $csv
$rows=Import-Csv $csv
Assert-Result ($rows.Count -eq 2 -and $rows.DisplayName -contains "'=Formula") 'Paged export with formula-safe CSV'
$result=& "$folder/AppSignIns.ps1" @params -ReportId $simulation.app
Assert-Result ($result.Successes -eq 2 -and $simulation.scopes -contains 'AuditLog.Read.All' -and !$simulation.writes) 'Read-only application activity'
[IO.File]::Delete($csv)
$temporary.Delete()
