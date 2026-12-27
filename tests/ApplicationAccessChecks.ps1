#Requires -Version 7.4
# Run the desktop Release tests to create these fixtures. Graph calls are simulated.
$ErrorActionPreference='Stop'
$folder=Join-Path $PSScriptRoot 'bin/Release/net10.0-windows'
$tenantGuid='11111111-1111-1111-1111-111111111111'
$operator='22222222-2222-2222-2222-222222222222'
$appGuid='33333333-3333-3333-3333-333333333333'
$objectGuid='44444444-4444-4444-4444-444444444444'
$teamGuid='55555555-5555-5555-5555-555555555555'
$roleGuid='66666666-6666-6666-6666-666666666666'
$fake=@{retry=3;writes=@();answer='example.org'}
function Import-Module($Name,$MinimumVersion){}
function Connect-MgGraph($ClientId,$TenantId,$Scopes,$ContextScope,$Environment,[switch]$NoWelcome){
    if ($fake.signInFails) { throw 'User canceled authentication.' }
    $fake.scopes=$Scopes
    $fake.session=@{AuthType='Delegated';TenantId=$TenantId;ClientId=$ClientId}
}
function Disconnect-MgGraph { $fake.session=$null }
function Get-MgContext { $fake.session }
function Get-MgRequestContext { @{MaxRetry=$fake.retry} }
function Set-MgRequestContext($MaxRetry) { $fake.retry=$MaxRetry }
function Read-Host { $fake.answer }
function Invoke-MgGraphRequest($Method,$Uri,$Body,$ContentType,$OutputType,[switch]$SkipHttpErrorCheck) {
    if ($Method -ne 'GET') {
        $fake.writes+=@(@{method=$Method;uri=$Uri;body=$(if($Body){$Body | ConvertFrom-Json})})
        return
    }
    $path=([uri]$Uri).AbsolutePath.Substring(6)
    if ($path -eq 'organization') {
        $data=@{value=@(@{id=$tenantGuid;displayName='Example';tenantType='CIAM';verifiedDomains=@(@{isDefault=$true;name='example.org'})})}
    } elseif ($path -eq "servicePrincipals/$objectGuid") {
        $data=@{id=$objectGuid;appId=$appGuid;accountEnabled=!$fake.off;displayName='App';appRoleAssignmentRequired=$fake.required
            servicePrincipalType='Application';appRoles=@(@{id=$roleGuid;displayName='Reader';allowedMemberTypes=@('User');isEnabled=$true})}
    } elseif ($path -eq "servicePrincipals/$objectGuid/appRoleAssignedTo") {
        $data=@{value=@(@{id='A_a';principalType='Group';principalId=$appGuid;resourceId=$objectGuid;appRoleId=$roleGuid})}
        if ($fake.changed) { $data.value[0].id='changed' }
    } elseif ($path -eq 'servicePrincipals') {
        $data=@{value=@(@{id=$operator;appId=$operator})}
    } elseif ($path -eq "servicePrincipals/$operator/appRoleAssignedTo") {
        $data=@{value=@()}
        if($fake.shared){$data.value+=@(@{resourceId=$operator;principalId=$teamGuid;principalType='Group'})}
    } elseif ($path -eq "groups/$teamGuid") {
        $data=@{id=$teamGuid;displayName='New team';securityEnabled=$true;mailEnabled=$false;groupTypes=@();onPremisesSyncEnabled=$null;isAssignableToRole=$false}
    } else { throw 'Unexpected Graph endpoint' }
    $response=[Net.Http.HttpResponseMessage]::new()
    $response.Content=[Net.Http.StringContent]::new(($data | ConvertTo-Json -Depth 9))
    return $response
}
function Assert-Access($ok,$name) {
    if (!$ok) { throw "Failed $name" }
    Write-Host "PASS $name"
}
$fake.signInFails=$true
$said=$null
try { & (Join-Path $folder 'AccessAssign.ps1') -TenantId $tenantGuid -ClientId $operator -WarningVariable said -WarningAction SilentlyContinue; throw 'Continued without a session' }
catch { if ($_.Exception.Message -notlike 'Graph operation stopped*') { throw } }
Assert-Access (!$fake.writes.Count -and "$said" -like "*AADSTS50011*ms-appx-web://Microsoft.AAD.BrokerPlugin/$operator") 'A failed sign-in names the address the app registration needs'
$fake.signInFails=$false
foreach($kind in 'Assign','Unassign','Require','Open','TurnOff','TurnOn'){
    $file=Join-Path $folder "Access$kind.ps1"
    $fake.writes=@()
    $fake.required=$kind -eq 'Open'
    $fake.off=$kind -eq 'TurnOn'
    & $file -TenantId $tenantGuid -ClientId $operator
    Assert-Access (!$fake.writes.Count -and !($fake.scopes -match 'Write')) "$kind access preview is read-only"
    $fake.changed=$true
    try { & $file -TenantId $tenantGuid -ClientId $operator -Apply; throw 'Accepted stale assignments' }
    catch { if ($_.Exception.Message -notlike 'Graph operation stopped*') { throw } }
    Assert-Access (!$fake.writes.Count) "$kind refuses stale preview"
    $fake.changed=$false
    & $file -TenantId $tenantGuid -ClientId $operator -Apply
    $write=$fake.writes[0]
    $path="https://graph.microsoft.com/v1.0/servicePrincipals/$objectGuid"
    $valid=switch ($kind) {
        Assign { $write.method -eq 'POST' -and $write.uri -eq "$path/appRoleAssignedTo" -and $write.body.principalId -eq $teamGuid -and $write.body.appRoleId -eq $roleGuid }
        Unassign { $write.method -eq 'DELETE' -and $write.uri -ceq "$path/appRoleAssignedTo/A_a" }
        TurnOff { $write.method -eq 'PATCH' -and $write.uri -eq $path -and $write.body.accountEnabled -eq $false -and @($write.body.PSObject.Properties).Count -eq 1 }
        TurnOn { $write.method -eq 'PATCH' -and $write.uri -eq $path -and $write.body.accountEnabled -eq $true }
        default { $write.method -eq 'PATCH' -and $write.uri -eq $path -and $write.body.appRoleAssignmentRequired -eq !$fake.required }
    }
    Assert-Access ($valid -and $fake.writes.Count -eq 1) "$kind applies one reviewed change"
    if ($kind -like 'Turn*') {
        $fake.off=!$fake.off
        try { & $file -TenantId $tenantGuid -ClientId $operator -Apply; throw 'Accepted an app that already changed' }
        catch { if ($_.Exception.Message -notlike 'Graph operation stopped*') { throw } }
        Assert-Access ($fake.writes.Count -eq 1) "$kind stops when someone else already did it"
        $fake.off=$false
    }
}
$fake.required=$false
$fake.writes=@()
$file=Join-Path $folder 'AccessTester.ps1'
& $file -TenantId $tenantGuid -ClientId $operator
$fake.shared=$true
try { & $file -TenantId $tenantGuid -ClientId $operator -Apply; throw 'Accepted shared group' }
catch { if ($_.Exception.Message -notlike 'Graph operation stopped*') { throw } }
Assert-Access (!$fake.writes.Count) 'Shared operator group is rejected on apply'
$fake.shared=$false
& $file -TenantId $tenantGuid -ClientId $operator -Apply
Assert-Access ($fake.writes.Count -eq 1 -and $fake.writes[0].body.principalId -eq $teamGuid) 'Verified tester group can be assigned'
