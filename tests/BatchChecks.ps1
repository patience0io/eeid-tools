# The create and update scripts for larger files: 20 at a time, with busy and lost answers. Run the C# checks in Release first.
#Requires -Version 7.4
$ErrorActionPreference='Stop'
$folder=Join-Path $PSScriptRoot 'bin/Release/net10.0-windows'
$tenantGuid='11111111-1111-1111-1111-111111111111'
$clientGuid='22222222-2222-2222-2222-222222222222'
$domain='example.onmicrosoft.com'
$sim=@{people=[ordered]@{};calls=0;alone=0;creates=0;patches=0;lose=@();busy=@();refuse=0;session=$null;retry=3}
function Assert-Check($ok,$label){if(!$ok){throw "FAIL $label"};Write-Host "PASS $label"}
function Import-Module { param($Name,$MinimumVersion) }
function Start-Sleep { param($Seconds) }
function Connect-MgGraph { param($ClientId,$TenantId,$Scopes,$Environment,$ContextScope,[switch]$NoWelcome) $sim.session=@{AuthType='Delegated';TenantId=$TenantId;ClientId=$ClientId};$sim.scopes=$Scopes }
function Get-MgContext { $sim.session }
function Disconnect-MgGraph { $sim.session=$null }
function Get-MgRequestContext { @{MaxRetry=$sim.retry} }
function Set-MgRequestContext { param($MaxRetry) $sim.retry=$MaxRetry }
function Read-Host { if($args[0] -like 'Type RESET TESTED*'){'RESET TESTED'}else{$domain} }
function Get-Answer($Method,$Path,$Body) {
    $Path=[uri]::UnescapeDataString($Path)
    if($Method -eq 'POST' -and $Path -eq 'users'){
        $n=++$sim.creates
        if($sim.refuse){return @{status=$sim.refuse}}
        if($n -in $sim.busy){return @{status=429;headers=@{'Retry-After'='1'}}}
        $id=[guid]::NewGuid().ToString()
        $sim.people[$id]=@{id=$id;mail=$Body.mail;displayName=$Body.displayName;city=$null;password=!!$Body.passwordProfile
            identities=@(@($Body.identities)+@(@{signInType='userPrincipalName';issuer=$domain;issuerAssignedId="$id@$domain"}))}
        if($n -in $sim.lose){return $null}
        return @{status=201;body=@{id=$id}}
    }
    if($Method -eq 'PATCH'){
        $n=++$sim.patches
        if($n -in $sim.busy){return @{status=429}}
        $user=$sim.people[$Path.Split('/')[1]]
        foreach($field in $Body.PSObject.Properties){$user[$field.Name]=$field.Value}
        if($n -in $sim.lose){return $null}
        return @{status=204}
    }
    if($Path -like 'organization*'){return @{status=200;body=@{value=@(@{id=$tenantGuid;displayName='Test';tenantType='CIAM';verifiedDomains=@(@{isDefault=$true;name=$domain})})}}}
    if($Path -match "^users\?.*issuerAssignedId eq '(.*)' and i/issuer eq '(.*)'"){
        $key,$issuer=$Matches[1],$Matches[2]
        return @{status=200;body=@{value=@($sim.people.Values|Where-Object {@($_.identities|Where-Object {$_.issuerAssignedId -eq $key -and $_.issuer -eq $issuer}).Count}|ForEach-Object {@{id=$_.id}})}}
    }
    if($Path -match "^users\?.*mail eq '(.*)'"){$key=$Matches[1];return @{status=200;body=@{value=@($sim.people.Values|Where-Object {$_.mail -eq $key}|ForEach-Object {@{id=$_.id}})}}}
    if($Path -match '^users/([0-9a-f-]+)'){return @{status=200;body=$sim.people[$Matches[1]]}}
    throw "Unexpected request: $Method $Path"
}
function Invoke-MgGraphRequest {
    param($Method,$Uri,$Body,$OutputType,$ContentType,[switch]$SkipHttpErrorCheck,$Headers)
    $sim.calls++
    $path=$Uri.Substring('https://graph.microsoft.com/v1.0/'.Length)
    $response=[Net.Http.HttpResponseMessage]::new()
    if($path -eq '$batch'){
        $parts=($Body|ConvertFrom-Json -Depth 9).requests
        if($parts.Count -gt 20){throw 'Too many requests in a batch'}
        $data=@{responses=@(foreach($part in $parts){$one=Get-Answer $part.method $part.url.Substring(1) $part.body;if($one){$one.id=$part.id;$one}})}
        # Entra answers in any order.
        [array]::Reverse($data.responses)
    }else{
        $sim.alone++
        if($Method -ne 'GET'){throw 'A change outside a batch'}
        $data=(Get-Answer $Method $path $null).body
    }
    $response.Content=[Net.Http.StringContent]::new(($data|ConvertTo-Json -Depth 9))
    $response
}
function Reset-Counts { $sim.calls=$sim.alone=$sim.creates=$sim.patches=0;$sim.lose=$sim.busy=@();$sim.refuse=0 }

$params=@{Csv=(Join-Path $folder batch.csv);TenantId=$tenantGuid;ClientId=$clientGuid}
$create=Join-Path $folder BatchLater.ps1
$result=& $create @params
Assert-Check (@($result|Where-Object Status -eq 'Ready').Count -eq 50 -and !$sim.people.Count -and $sim.calls -lt 14 -and $sim.scopes -notcontains 'User.ManageIdentities.All') "The preview asks about 50 people in $($sim.calls) calls"
Reset-Counts
$sim.lose=3,30;$sim.busy=5,6,28
$result=& $create @params -Apply
$codes=@($sim.people.Values|Where-Object {$_.identities.issuer -contains 'mail'})
function Test-Contacts { @($sim.people.Values|Where-Object {!$_.mail -or $_.identities.issuerAssignedId -notcontains $_.mail}).Count -eq 0 }
Assert-Check (Test-Contacts) 'Every new account has its sign-in address as contact email'
Assert-Check (@($result|Where-Object Status -eq 'Created').Count -eq 50 -and $sim.people.Count -eq 50 -and @($result.UserId|Sort-Object -Unique).Count -eq 50 -and $sim.scopes -contains 'User.ManageIdentities.All') 'Everyone is created once, also after busy and lost answers'
Assert-Check ($codes.Count -eq 25 -and !@($codes|Where-Object {!$_.password -or $_.identities.Count -ne 2 -or $_.identities.signInType -contains 'emailAddress'}).Count) 'Email code customers are made with a password sign-in first, and end with a code'
Assert-Check ($sim.calls -lt 40) "The run took $($sim.calls) calls"
Reset-Counts
$result=& $create @params -Apply
Assert-Check (@($result|Where-Object Status -eq 'Existing').Count -eq 50 -and !$sim.creates) 'Another run finds everyone and creates nobody'

$sim.people.Clear();Reset-Counts
$result=& (Join-Path $folder BatchPlain.ps1) @params -Apply
Assert-Check ($sim.people.Count -eq 50 -and !$sim.patches -and @($sim.people.Values|Where-Object {!$_.password}).Count -eq 25 -and $sim.scopes -notcontains 'User.ManageIdentities.All') 'Without that choice, a code account is made in one step'
Assert-Check (Test-Contacts) 'and has its contact email too, with a password or a code'

$sim.people.Clear();Reset-Counts;$sim.refuse=403
$result=& $create @params -Apply
Assert-Check ($sim.creates -eq 20 -and @($result|Where-Object Status -eq 'Failed 403').Count -eq 20 -and @($result|Where-Object Status -eq 'Ready').Count -eq 30) 'A refusal for a whole group ends the run'

Reset-Counts
$null=& (Join-Path $folder BatchPlain.ps1) @params -Apply
Reset-Counts
$update=Join-Path $folder BatchUpdate.ps1
$params.Csv=Join-Path $folder batch-update.csv
$sim.lose=4;$sim.busy=2,25
$result=& $update @params -Apply
Assert-Check (@($result|Where-Object Status -eq 'Updated').Count -eq 50 -and !@($sim.people.Values|Where-Object {$_.city -notlike 'City *'}).Count -and $sim.calls -lt 40) "50 updates by email took $($sim.calls) calls"
Reset-Counts
$result=& $update @params -Apply
Assert-Check (@($result|Where-Object Status -eq 'Unchanged').Count -eq 50 -and !$sim.patches) 'Another run changes nothing'
