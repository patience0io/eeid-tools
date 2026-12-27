# Run the Release desktop checks first. No Azure or Graph connection is used.
$ErrorActionPreference = 'Stop'
$folder = Join-Path $PSScriptRoot 'bin/Release/net10.0-windows'
$dest = [guid][regex]::Match((Get-Content -Raw "$folder/DisplayName0.ps1"),"TenantId -ne \[guid\]'([^']+)'").Groups[1].Value
$params = @{TenantId=$dest; ClientId=[guid]::NewGuid(); CertificateName='test'}
$state = @{writes=[Collections.Generic.List[object]]::new(); people=@{}; refuse=@(); lost=$false; roles=@('User.Read.All','User.ReadUpdate.All')}
function Assert-Job($ok,$name) { if (!$ok) { throw $name }; "PASS $name" }
function Get-AutomationCertificate($Name) { 'test' }
function Connect-MgGraph($TenantId,$ClientId,$Certificate,$ContextScope,[switch]$NoWelcome) {
    $state.context = @{TenantId="$TenantId"; ClientId="$ClientId"; AuthType='AppOnly'; Scopes=$state.roles}
}
function Start-Sleep($Seconds) { $state.waits++; if ($state.waits -eq $state.arrives) { $state.roles += 'User.ReadUpdate.All' } }
function Disconnect-MgGraph { $state.context=$null }
function Get-MgContext { $state.context }
function Add-Person($first,$last,$name='unknown') {
    $id=[guid]::NewGuid().ToString()
    $state.people[$id]=@{id=$id;displayName=$name;givenName=$first;surname=$last}
    $id
}
function Invoke-MgGraphRequest($Uri,$Method,$Body,$ContentType) {
    $id=$Uri.Split('/')[-1].Split('?')[0]
    if ($Method -eq 'GET') {
        if ($id -ne 'users') { return $state.people[$id] }
        if ($Uri -notlike "*filter=displayName%20eq%20'unknown'*") { throw 'Unfiltered read' }
        return @{value=@($state.people.Values | Where-Object { $_.displayName -eq 'unknown' } | ForEach-Object { $_.Clone() })}
    }
    if ($Method -ne 'PATCH') { throw 'Only updates are expected' }
    if ($state.lost) { throw 'Simulated lost response' }
    if ($id -in $state.refuse) {
        $response=[Net.Http.HttpResponseMessage]::new(403)
        throw [Microsoft.PowerShell.Commands.HttpResponseException]::new('Forbidden',$response)
    }
    $change=$Body | ConvertFrom-Json -AsHashtable
    $state.writes.Add($change)
    $state.people[$id].displayName=$change.displayName
}
function Reset-People { $state.people=@{}; $state.writes.Clear(); $state.refuse=@() }

$mia=Add-Person 'Mia ' ' Berg'
$noor=Add-Person 'Noor' $null
$null=Add-Person '' ''
$null=Add-Person 'Kai' 'Known' 'Kai K.'
$r=& "$folder/DisplayName0.ps1" @params
Assert-Job ($r.Unknown -eq 3 -and $r.Named -eq 1 -and $r.WithoutName -eq 2 -and !$r.Apply -and !$state.writes.Count) 'Without ApplyTo the job only counts'
try { & "$folder/DisplayName0.ps1" @params -ApplyTo ([guid]::NewGuid()); throw 'Allowed wrong tenant' }
catch { Assert-Job ($_.Exception.Message -like 'Check the destination*') 'ApplyTo must name the same tenant' }
$other=$params.Clone(); $other.TenantId=[guid]::NewGuid()
try { & "$folder/DisplayName0.ps1" @other; throw 'Allowed another tenant' }
catch { Assert-Job ($_.Exception.Message -like 'Unexpected external*') 'The runbook only works for its own tenant' }
$state.roles=@('User.Read.All')
try { & "$folder/DisplayName0.ps1" @params -ApplyTo $dest; throw 'Allowed without permission' }
catch { Assert-Job ($_.Exception.Message -like "*still doesn't include User.ReadUpdate.All*" -and !$state.writes.Count -and $state.waits -eq 20) 'Without the permission to change, the job waits, then stops before any change' }
$r=& "$folder/DisplayName0.ps1" @params 3>&1
Assert-Job (@($r.Named) -contains 1 -and "$r" -like '*Changes need it*') 'Counting needs no permission to change, and says when it is missing'
($state.waits,$state.arrives)=(0,3)
$log=& "$folder/DisplayName0.ps1" @params -ApplyTo $dest
Assert-Job ($state.people[$mia].displayName -ceq 'Mia Berg' -and $state.people[$noor].displayName -eq 'unknown' -and $state.writes.Count -eq 1 -and $state.writes[0].Count -eq 1) 'Only the display name changes, and only with both names'
Assert-Job ($state.waits -eq 3) 'An approval that arrives late is picked up in the same run'
Assert-Job (($log -join ' ') -match "Named $mia" -and ($log -join ' ') -notmatch 'Berg') 'The log has IDs and no names'
Assert-Job ($log[-1] -ceq ('RESULT [{"Id":"' + $dest + '","Name":"Display names","Add":1}]')) 'The last line gives the app the numbers'
$r=& "$folder/DisplayName0.ps1" @params -ApplyTo $dest
Assert-Job ($r.Named -eq 0 -and $state.writes.Count -eq 1) 'A second run changes nothing'
$r=& "$folder/DisplayName2.ps1" @params -ApplyTo $dest 6>$null
Assert-Job ($r.Named -eq 1 -and $state.people[$noor].displayName -ceq 'Noor' -and $r.WithoutName -eq 1) 'One name is used when that was chosen'

Reset-People
$ada=Add-Person 'Ada' 'Lovelace'
$guarded=Add-Person 'Grace' 'Hopper'
$state.refuse=@($guarded)
$r=& "$folder/DisplayName1.ps1" @params -ApplyTo $dest 3>$null 6>$null
Assert-Job ($state.people[$ada].displayName -ceq 'Lovelace, Ada' -and $r.Refused -eq 1 -and $r.Named -eq 1) 'A protected account is skipped and counted'
try { & "$folder/DisplayName1.ps1" @params -ApplyTo $dest 3>$null; throw 'Refusals ignored' }
catch { Assert-Job ($_.Exception.Message -like 'Entra refused every change*') 'A missing write permission fails the job' }
$state.refuse=@()
$state.lost=$true
try { & "$folder/DisplayName1.ps1" @params -ApplyTo $dest; throw 'Lost response ignored' }
catch { Assert-Job ($_.Exception.Message -eq 'Simulated lost response') 'Any other error stops the job' }
$state.lost=$false

Reset-People
foreach ($i in 1..505) { $null=Add-Person "First$i" 'Last' }
$r=& "$folder/DisplayName0.ps1" @params
Assert-Job ($r.Unknown -eq 505 -and $r.Named -eq 500 -and $r.Waiting -eq 5) 'A long backlog is split over several runs'

$errors=$null
[void][Management.Automation.Language.Parser]::ParseFile("$folder/NameDeploy.ps1",[ref]$null,[ref]$errors)
Assert-Job (!$errors) 'Deployment syntax'
# Never load Az modules or reach Azure in a deployment test.
function Get-Module { 'mock' }
function Disable-AzContextAutosave {}
function Connect-AzAccount {}
function Get-AzContext { @{Tenant=@{Id=$hostTenant};Subscription=@{Id=$subscription};Environment=@{Name='AzureCloud'}} }
function Get-AzAccessToken { @{Token=[securestring]::new()} }
function Invoke-WebRequest($Uri,$Method,$Body){
    if($Method -eq 'PUT'){$state.put++;throw 'Unexpected write'}
    $json=switch -Wildcard ($Uri) {
        '*/providers/Microsoft.Automation?api-version=*' {'{"registrationState":"Registered"}'}
        '*/resourceGroups/*' {return @{StatusCode=404}}
        default {'{"state":"Enabled"}'}
    }
    @{StatusCode=200;Content=$json}
}
function Read-Host { 'declined' }
$state.put=0
$azure=@{HostTenant=[guid]::NewGuid();Subscription=[guid]::NewGuid();ResourceGroup='identity-rg';Account='eeid-automation';Region='eastus'}
& "$folder/NameDeploy.ps1" @azure
& "$folder/NameDeploy.ps1" @azure -Prepare
Assert-Job ($state.put -eq 0) 'Preview and declined Azure preparation send no writes'
