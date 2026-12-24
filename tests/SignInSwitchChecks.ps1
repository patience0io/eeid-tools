#Requires -Version 7.4
# Runs the exported sign-in scripts against a synthetic Graph and PowerShell session.
$ErrorActionPreference='Stop'
$bin=Join-Path $PSScriptRoot 'bin/Release/net10.0-windows'
$target='77777777-7777-7777-7777-777777777777'
$sim=@{count=0;enabled=$true;approve=$true;retry=3}
function Assert-Test($v,$label){if(!$v){throw $label};Write-Host "PASS $label"}
function Start-Sleep($Seconds){$sim.waits++}
function Import-Module($Name,$MinimumVersion){}
function Connect-MgGraph($ClientId,$TenantId,$Scopes,$ContextScope,$Environment,[switch]$NoWelcome){
    $sim.scopes=$Scopes
    $sim.session=@{TenantId=$TenantId;ClientId=$ClientId;AuthType='Delegated'}
}
function Get-MgContext {$sim.session}
function Get-MgRequestContext {@{MaxRetry=$sim.retry}}
function Set-MgRequestContext($MaxRetry){$sim.retry=$MaxRetry}
function Disconnect-MgGraph {$sim.session=$null}
function Read-Host($Prompt){if($sim.approve){$Prompt.Replace('Type external tenant ','').Replace('Type ','')}}
function Invoke-MgGraphRequest($Method,$Uri,$Body,$OutputType,$ContentType,[switch]$SkipHttpErrorCheck){
    $r=[Net.Http.HttpResponseMessage]::new()
    if($Method -ne 'GET'){
        if($Method -ne 'PATCH' -or !$Uri.EndsWith("/users/$target")){throw 'Unexpected write'}
        if($sim.reject){$r.StatusCode=403;return $r}
        $sim.count++
        $change=$Body|ConvertFrom-Json
        if(@($change.PSObject.Properties).Count -ne 1){throw 'Unexpected field'}
        $r.StatusCode=204
        $sim.next=$change.accountEnabled
        if(!$sim.lag){$sim.enabled=$sim.next}
        return $r
    }
    $obj=switch -Wildcard ($Uri){
        '*/organization?*' {@{value=@(@{id=$sim.session.TenantId;displayName='Lab';tenantType='CIAM';verifiedDomains=@(@{isDefault=$true;name='lab.example'})})}}
        '*/transitiveMemberOf*' {
            $sim.reviews++
            @{value=@(@{'@odata.type'='#microsoft.graph.group';id='12345678-1111-1111-1111-111111111111';isAssignableToRole=$sim.privileged}
                if($sim.roles -or ($sim.lateRole -and $sim.reviews -gt 1)){@{'@odata.type'='#microsoft.graph.directoryRole';id='12345678-2222-1111-1111-111111111111'}})}
            break
        }
        '*/users/*' {
            if($sim.lag -and $null -ne $sim.next -and !(--$sim.lag)){$sim.enabled=$sim.next}
            @{id=$target;displayName='Lab';accountEnabled=$sim.enabled;userType=if($sim.guest){'Guest'}else{'Member'};onPremisesSyncEnabled=if($sim.synced){$true}else{$null}
            identities=@(if(!$sim.work){@{signInType='emailAddress';issuer='lab.example';issuerAssignedId='alex@example.org'}};@{signInType='userPrincipalName';issuer='lab.example';issuerAssignedId='lab@lab.example'})}
        }
        default {throw 'Unmocked endpoint'}
    }
    $r.Content=[Net.Http.StringContent]::new(($obj|ConvertTo-Json -Depth 7))
    return $r
}
function Run-Lab($word,[switch]$Apply){
    $sim.reviews=0
    $sim.next=$null
    $sim.said=''
    & ([scriptblock]::Create([IO.File]::ReadAllText("$bin/Switch$word.ps1"))) -Apply:$Apply 3>&1 | ForEach-Object {$sim.said+="$_`n"}
}
Run-Lab Off
Assert-Test (!$sim.count -and $sim.enabled -and $sim.scopes -notcontains 'User.EnableDisableAccount.All') 'Preview is read only and asks for read access'
foreach($block in 'roles','privileged','guest','work','synced'){
    $sim[$block]=$true
    Run-Lab Off -Apply
    Assert-Test (!$sim.count) "Refuse $block"
    $sim[$block]=$false
}
$sim.approve=$false
Run-Lab Off -Apply
Assert-Test (!$sim.count) 'Declined change sends nothing'
$sim.approve=$true
$sim.lateRole=$true
$stopped=$false
try{Run-Lab Off -Apply}catch{$stopped=$true}
Assert-Test ($stopped -and !$sim.count -and $sim.said -match 'administrator role') 'A role gained after the preview stops the run'
$sim.lateRole=$false
Run-Lab Off -Apply
Run-Lab Off -Apply
Assert-Test ($sim.count -eq 1 -and !$sim.enabled -and $sim.scopes -contains 'User.EnableDisableAccount.All') 'Turning off twice changes once'
Run-Lab On -Apply
Assert-Test ($sim.count -eq 2 -and $sim.enabled) 'Turn on again'
$sim.lag=3
Run-Lab Off -Apply
Assert-Test (!$sim.enabled -and $sim.waits) 'A slow change is confirmed by waiting'
$sim.lag=0
$sim.reject=$true
$stopped=$false
try{Run-Lab On -Apply}catch{$stopped=$true}
Assert-Test ($stopped -and $sim.said -match 'HTTP 403' -and !$sim.enabled) 'A refusal stops the run and says why'
