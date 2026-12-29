# Run the desktop checks first. Synthetic Graph where confirmed writes become visible late.
#Requires -Version 7.4
$ErrorActionPreference='Stop'
$folder=Join-Path $PSScriptRoot 'bin/Release/net10.0-windows'
$tenantId='11111111-1111-1111-1111-111111111111'
$clientId='22222222-2222-2222-2222-222222222222'
$labGroup='aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa'
$sim=@{posts=0;waits=0;reads=0;scans=0;users=@{};added=@()}
function Assert-Lag($ok,$label){if(!$ok){throw "FAIL $label"};Write-Host "PASS $label"}
function Import-Module($Name,$MinimumVersion){}
function Connect-MgGraph($ClientId,$TenantId,$Scopes,$ContextScope,$Environment,[switch]$NoWelcome){$sim.session=@{TenantId=$TenantId;ClientId=$ClientId;AuthType='Delegated'}}
function Get-MgContext{$sim.session}
function Get-MgRequestContext{@{MaxRetry=0}}
function Set-MgRequestContext($MaxRetry){}
function Disconnect-MgGraph{$sim.session=$null}
function Start-Sleep($Seconds){$sim.waits++}
function Read-Host($Prompt){if($Prompt -like 'Type RESET TESTED*'){'RESET TESTED'}else{'example.org'}}
function New-Customer($department){@{id=[guid]::NewGuid().ToString();displayName='Customer';accountEnabled=$true;userType='Member';department=$department;identities=@(@{signInType='emailAddress'})}}
function Invoke-MgGraphRequest($Method,$Uri,$Body,$OutputType,$ContentType,[switch]$SkipHttpErrorCheck){
    $r=[Net.Http.HttpResponseMessage]::new()
    $path=$Uri.Replace('https://graph.microsoft.com/v1.0/','')
    if($path -eq '$batch'){
        $data=@{responses=@(foreach($part in ($Body|ConvertFrom-Json -Depth 9).requests){
            $one=Invoke-MgGraphRequest -Method $part.method -Uri ('https://graph.microsoft.com/v1.0'+$part.url) -Body ($part.body|ConvertTo-Json -Depth 9)
            @{id=$part.id;status=[int]$one.StatusCode;body=if($one.Content){$one.Content.ReadAsStringAsync().Result|ConvertFrom-Json}}
        })}
    }elseif($Method -eq 'POST' -and $path -eq 'users'){
        $sim.posts++
        $user=$Body|ConvertFrom-Json -AsHashtable
        $user.id=[guid]::NewGuid().ToString()
        $sim.users[$user.id]=$user
        $r.StatusCode=201
        $data=@{id=$user.id}
    }elseif($Method -eq 'POST'){
        $sim.added+=($Body|ConvertFrom-Json).'@odata.id'.Split('/')[-1]
        $r.StatusCode=204
        return $r
    }elseif($Method -eq 'PATCH'){
        $sim.patches++
        $id=$path.Split('/')[1]
        if(!$sim.hidden){$sim.stale[$id]=$sim.users[$id]}
        $sim.users[$id]=@{id=$id;identities=($Body|ConvertFrom-Json -AsHashtable).identities}
        if($sim.hidden){$sim.lost[$id]=$true}
        $r.StatusCode=204
        return $r
    }elseif($path.StartsWith('users/') -and $sim.renaming){
        $id=$path.Split('/')[1].Split('?')[0]
        if($sim.lost[$id]){$r.StatusCode=404;return $r}
        $data=$sim.users[$id]
        if($sim.stale[$id]){$data=$sim.stale[$id];$sim.stale.Remove($id)}
    }elseif($path.StartsWith('organization?')){
        $data=@{value=@(@{id=$tenantId;displayName='Test';tenantType='CIAM';verifiedDomains=@(@{isDefault=$true;name='example.org'})})}
    }elseif($path.StartsWith("groups/$labGroup/members")){$data=@{value=@()}
    }elseif($path.StartsWith("groups/$labGroup")){
        $data=@{id=$labGroup;displayName='Operations';mailEnabled=$false;securityEnabled=$true;groupTypes=@();isAssignableToRole=$false;onPremisesSyncEnabled=$null}
    }elseif($path.StartsWith('users/')){
        $sim.reads++
        if($sim.hidden -or $sim.reads % 2){$r.StatusCode=404;return $r}
        $data=$sim.users[$path.Split('/')[1].Split('?')[0]]
    }elseif($path.StartsWith('users?') -and $sim.directory){
        $sim.scans++
        $data=@{value=@($sim.directory)}
        if($sim.scans -gt 1){$data.value+=@($sim.joined)}
    }elseif($path.StartsWith('users?')){$data=@{value=@()}
    }else{throw 'Unexpected request'}
    $r.Content=[Net.Http.StringContent]::new(($data|ConvertTo-Json -Depth 8))
    return $r
}
$params=@{TenantId=$tenantId;ClientId=$clientId}
foreach($hidden in $false,$true){
    $sim.posts=$sim.reads=0
    $sim.hidden=$hidden
    $result=& "$folder/Aliased.ps1" @params -Csv "$folder/aliased.csv" -Apply -WarningVariable notes 3>$null
    Assert-Lag ($sim.posts -eq 2 -and ($result.Status -join ',') -eq 'Created,Created' -and @($result.UserId|Where-Object {$_}).Count -eq 2) "Username batch continues with IDs, hidden=$hidden"
}
$sim.renaming=$true
foreach($hidden in $false,$true){
    $sim.hidden=$hidden
    $sim.patches=$sim.waits=0
    $sim.stale=@{}
    $sim.lost=@{}
    $sim.users=@{}
    foreach($id in (Import-Csv "$folder/renames.csv").ObjectId){
        $sim.users[$id]=@{id=$id;identities=@(@{signInType='userPrincipalName';issuer='example.org';issuerAssignedId="$id@example.org"},
            @{signInType='emailAddress';issuer='example.org';issuerAssignedId="$id@example.net"})}
    }
    $result=& "$folder/Renames.ps1" @params -Csv "$folder/renames.csv" -Apply 3>$null
    $expected=if($hidden){'Verify identity,Verify identity'}else{'Updated,Updated'}
    Assert-Lag ($sim.patches -eq 2 -and $sim.waits -gt 0 -and ($result.Status -join ',') -eq $expected) "Username updates continue after a slow read, hidden=$hidden"
}
$sim.renaming=$false
$match=New-Customer 'Ops'
$sim.directory=@($match)
$sim.joined=@(New-Customer 'Sales')
$result=& "$folder/Reconcile.ps1" @params -Apply
Assert-Lag (($sim.added -join ',') -eq $match.id) 'Unrelated sign-up does not cancel a smart group plan'
$sim.added=@()
$sim.scans=0
$sim.joined=@(New-Customer 'Ops')
$stopped=$false
try{& "$folder/Reconcile.ps1" @params -Apply|Out-Null}catch{$stopped=$true}
Assert-Lag ($stopped -and !$sim.added.Count) 'New matching customer needs a fresh preview'
