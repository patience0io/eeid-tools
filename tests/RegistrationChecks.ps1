# Run the Release desktop tests first. All Graph calls are simulated.
param([string]$ProbePipe,[guid]$ProbeTenant,[guid]$ProbeClient,[string]$Mode)
$ErrorActionPreference='Stop'
$folder=Join-Path $PSScriptRoot 'bin/Release/net10.0-windows'
$tenant=[guid]::NewGuid()
$state=@{writes=@();type='CIAM';answer='pilot.example';sessions=@();operatorId=[guid]::NewGuid();meReads=0}
$state.client=[guid]::NewGuid().ToString()
$state.address="ms-appx-web://Microsoft.AAD.BrokerPlugin/$($state.client)"
$state.newApp=[guid]::NewGuid().ToString()
$state.newGroup=[guid]::NewGuid().ToString()
$state.sp=[guid]::NewGuid().ToString()
$state.graphSp=[guid]::NewGuid().ToString()
$state.catalog=@('Organization.Read.All','User.Read.All','User.Create') | ForEach-Object {
    @{id=[guid]::NewGuid().ToString();value=$_;isEnabled=$true}
}
$msGraph='00000003-0000-0000-c000-000000000000'
function Set-ExistingClient {
    $state.app=@{appId=$state.client;id=[guid]::NewGuid().ToString();displayName='EEID Tools - Full administration';signInAudience='AzureADMyOrg'
        publicClient=@{redirectUris=@('http://localhost',$state.address)}
        requiredResourceAccess=@(@{resourceAppId=$msGraph;resourceAccess=@($state.catalog | ForEach-Object { @{id=$_.id;type='Scope'} })})}
    $state.approve='USE APP'
    $state.grants=@(@{consentType='AllPrincipals';clientId=$state.sp;resourceId=$state.graphSp;scope='User.Read.All Organization.Read.All User.Create'})
    $state.sessions=@()
    $state.writes=@()
}
function Import-Module($Name) {
    if ($Name -ne 'Microsoft.Graph.Authentication' -or $state.missing) { throw 'Module unavailable' }
}
function Connect-MgGraph($TenantId,$Scopes,$ContextScope,[switch]$NoWelcome) {
    if ($state.loginFailed) { throw 'Original sign-in failure' }
    $state.scopes=$Scopes
    $state.sessions+=@($Scopes -join ',')
}
function Get-MgContext {
    $account=if ($state.guestLabel -and $state.sessions.Count -gt 1) {'admin_contoso.org#EXT#@pilot.onmicrosoft.com'} else {$null}
    @{TenantId=$tenant.ToString();Account=$account;AuthType='Delegated'}
}
function Start-Sleep { $state.pauses++ }
function Disconnect-MgGraph { $state.disconnected=$true }
function Read-Host($Prompt) {
    if ($Prompt -like 'Type USE APP*') { $state.appPrompts++; return $state.approve }
    if ($Prompt -like 'Type CHECK*') { return $state.check }
    if ($Prompt -like 'Type REUSE*') { $state.reusePrompts++; return $state.reuse }
    $state.answer
}
function Invoke-MgGraphRequest($Method,$Uri,$Body,$ContentType) {
    if ($Method -eq 'GET') {
        if ($Uri -ceq 'https://graph.microsoft.com/v1.0/me?$select=id') {
            $state.meReads++
            if ($state.scopes -notcontains 'User.Read' -or $state.denyMe) { throw 'Synthetic /me denial' }
            if ($state.badId) { return @{id=$state.badId} }
            if ($state.changeAccount -and $state.sessions.Count -gt 1) { return @{id=[guid]::NewGuid().ToString()} }
            return @{id=$state.operatorId.ToString()}
        }
        if ($Uri -like '*/organization?*') {
            return @{value=@(@{id=$tenant.ToString();tenantType=$state.type;displayName='Pilot';verifiedDomains=@(@{isDefault=$true;name='pilot.example'})})}
        }
        if ($Uri -like '*/applications?*' -and $state.app) {
            if ($state.duplicate) { return @{value=@($state.app,$state.app)} }
            if ($state.drift -and $state.sessions.Count -gt 1) { $state.app.requiredResourceAccess=@() }
            return @{value=@($state.app)}
        }
        if ($Uri -like "*/servicePrincipals/$($state.sp)/oauth2PermissionGrants?*") {
            if ($state.denyGrant -or ($state.requireRead -and $state.scopes -notcontains 'Directory.Read.All')) { throw 'No grant access' }
            if ($state.pagedGrant -and $Uri -notlike '*second*') {
                return @{value=@();'@odata.nextLink'=$Uri.Split('?')[0]+'?second'}
            }
            return @{value=$state.grants}
        }
        if ($Uri -like "*/servicePrincipals/$($state.sp)/appRoleAssignedTo?*") {
            if ($state.assigned) { return @{value=@(@{principalId=$state.existing.id;resourceId=$state.sp})} }
            return @{value=@()}
        }
        if ($Uri -like "*/servicePrincipals?*$msGraph*") {
            return @{value=@(@{id=$state.graphSp;oauth2PermissionScopes=$state.catalog})}
        }
        if ($Uri -like "*/servicePrincipals?*$($state.client)*") {
            if ($state.twoEnterprise) { return @{value=@(@{id='one'},@{id='two'})} }
            if ($state.noEnterprise) { return @{value=@()} }
            return @{value=@(@{id=$state.sp;appId=$state.client;accountEnabled=$true;appRoleAssignmentRequired=!$state.unprotected})}
        }
        if ($Uri -like '*/groups?*' -and $state.existing) {
            if ($Uri -notlike '*isAssignableToRole*') { throw 'Missing group eligibility fields' }
            if ($state.ambiguous) { return @{value=@($state.existing,$state.existing)} }
            if ($state.paged) { return @{value=@($state.existing);'@odata.nextLink'='more'} }
            if ($state.changed -and $state.sessions.Count -gt 1) {
                $other=$state.existing.Clone()
                $other.id=[guid]::NewGuid().ToString()
                return @{value=@($other)}
            }
            return @{value=@($state.existing)}
        }
        if ($state.duplicate -and $Uri -like '*/applications?*') { return @{value=@(@{id='exists'},@{id='another'})} }
        return @{value=@()}
    }
    if ($Method -eq 'PATCH' -and $Uri -eq "https://graph.microsoft.com/v1.0/applications/$($state.app.id)") {
        $request=$Body | ConvertFrom-Json
        $state.writes+=@($request)
        if ($request.requiredResourceAccess) { $state.app.requiredResourceAccess=$request.requiredResourceAccess }
        if ($request.publicClient) { $state.app.publicClient=@{redirectUris=@($request.publicClient.redirectUris)} }
        return
    }
    if ($Method -eq 'PATCH' -and $Uri -eq "https://graph.microsoft.com/v1.0/applications/$($state.newApp)") {
        if ($state.rejectAddress -gt 0) { $state.rejectAddress--; throw 'Resource does not exist' }
        $state.addresses=@(($Body | ConvertFrom-Json).publicClient.redirectUris)
        return
    }
    if ($Method -ne 'POST') { throw 'Unexpected operation' }
    $request=$Body | ConvertFrom-Json
    if ($Uri -like '*/servicePrincipals' -and $state.rejectEnterprise -gt 0) { $state.rejectEnterprise--; throw 'appId does not reference a valid application object' }
    $state.writes+=@($request)
    if ($state.teams) {
        if ($Uri -like '*/applications') {
            $state.made++
            if ($state.made -eq $state.failTeam) { throw 'Synthetic second failure' }
            return @{appId=$state.teams[$state.made-1];id=$state.newApp}
        }
    }
    switch ($Uri.Split('/')[-1]) {
        'applications' { return @{appId=$state.client;id=$state.newApp} }
        'servicePrincipals' { return @{id=$state.sp;appId=$request.appId;appRoleAssignmentRequired=$request.appRoleAssignmentRequired} }
        'groups' { return @{id=$state.newGroup} }
        'appRoleAssignedTo' { if ($Mode -eq 'Partial') { return @{} }; return $request }
        default { throw 'Unexpected write' }
    }
}
if ($ProbePipe) {
    $tenant=$ProbeTenant
    $state.client=$ProbeClient.ToString()
    if ($Mode -like 'Both*') {
        $state.teams=@($ProbeClient.ToString(),[guid]::NewGuid().ToString())
        if ($Mode -eq 'BothPartial') { $state.failTeam=2 }
        & "$folder/RegisterTeams.ps1" -TenantId $tenant -Guided -ResultPipe $ProbePipe
    } elseif ($Mode -in 'New','Partial') {
        try { & "$folder/RegisterGroup.ps1" -TenantId $tenant -Guided -ResultPipe $ProbePipe }
        catch { if ($Mode -ne 'Partial' -or $_.Exception.Message -notlike 'Verify the group assignment*') { throw } }
    } else {
        Set-ExistingClient
        if ($Mode -eq 'Missing') { $state.grants=@() }
        if ($Mode -eq 'Unknown') { $state.denyGrant=$true }
        if ($Mode -eq 'AdditionalGrants') { $state.grants[0].scope='Mail.Read' }
        & "$folder/Register.ps1" -TenantId $tenant -Guided -ResultPipe $ProbePipe
    }
    return
}
function Verify-Setup($ok,$name) { if (!$ok) { throw $name }; Write-Host "PASS $name" }
function Check-Refusal($pattern) {
    try { & "$folder/RegisterGroup.ps1" -TenantId $tenant -Apply; throw 'Missing safeguard' }
    catch { if ($_.Exception.Message -notlike $pattern) { throw } }
    Verify-Setup (!$state.writes.Count) "Blocked $pattern"
}
$state.missing=$true
Check-Refusal '*Install-Module -Name Microsoft.Graph.Authentication -Scope CurrentUser*'
Verify-Setup (!$state.scopes -and !$state.disconnected) 'Missing module stops before sign-in or cleanup'
$state.missing=$false
$state.loginFailed=$true
Check-Refusal 'Original sign-in failure'
Verify-Setup (!$state.disconnected) 'Failed sign-in skips disconnect'
$state.loginFailed=$false
& "$folder/Register.ps1" -TenantId $tenant
Verify-Setup $state.disconnected 'Preview disconnects after successful sign-in'
Verify-Setup (!$state.writes.Count -and !($state.scopes -match 'Write')) 'Preview has read scopes only'
Verify-Setup ($state.meReads -eq 1 -and $state.scopes -contains 'User.Read') 'Blank context account verified through delegated /me'
$state.denyMe=$true
Check-Refusal 'Graph could not read the signed-in administrator*'
$state.denyMe=$false
foreach($bad in @('invalid',[guid]::Empty.ToString())) {
    $state.badId=$bad
    Check-Refusal 'Graph did not return a valid administrator object ID*'
}
$state.badId=$null
$state.type='AAD'
Check-Refusal 'Expected an External*'
$state.type='CIAM'
$state.duplicate=$true
Check-Refusal 'Cannot confirm*'
$state.duplicate=$false
$state.answer='wrong'
Check-Refusal 'Confirmation failed*'
$state.sessions=@()
$state.answer='different.example'
try { & "$folder/RegisterGroup.ps1" -TenantId $tenant -Guided; throw 'Missing confirmation safeguard' }
catch { if ($_.Exception.Message -notlike 'Confirmation failed*') { throw } }
Verify-Setup ($state.sessions.Count -eq 1 -and $state.sessions[0] -notmatch 'Write' -and !$state.writes.Count) 'Incorrect domain stops before elevation'
$state.sessions=@()
$state.answer=''
& "$folder/RegisterGroup.ps1" -TenantId $tenant -Guided
Verify-Setup ($state.sessions.Count -eq 1 -and $state.sessions[0] -notmatch 'Write' -and !$state.writes.Count) 'Guided preview can stop without requesting write scopes'
$state.answer='pilot.example'
$state.sessions=@()
$state.changeAccount=$true
try { & "$folder/RegisterGroup.ps1" -TenantId $tenant -Guided; throw 'Missing account safeguard' }
catch { if ($_.Exception.Message -notlike 'Administrator changed*') { throw } }
Verify-Setup (!$state.writes.Count) 'Guided setup blocks a different administrator after elevation'
$state.changeAccount=$false
$state.sessions=@()
$state.guestLabel=$true
$before=$state.meReads
$result=& "$folder/RegisterGroup.ps1" -TenantId $tenant -Guided
Verify-Setup ($state.meReads -eq $before+2 -and $state.writes.Count -eq 4) 'Same guest ID survives blank and #EXT# account labels'
$state.guestLabel=$false
Verify-Setup ($state.sessions.Count -eq 2 -and $state.sessions[0] -notmatch 'Write' -and
    $state.sessions[1] -match 'Application.ReadWrite.All' -and $state.writes.Count -eq 4) 'Guided setup previews then requests creation access'
$state.writes=@()
$result=& "$folder/Register.ps1" -TenantId $tenant -Apply
$app=$state.writes[0]
Verify-Setup ($app.displayName -eq 'EEID Tools - Full administration') 'A new registration uses its access name'
$access=$app.requiredResourceAccess[0].resourceAccess
Verify-Setup ($state.writes.Count -eq 2 -and $app.signInAudience -eq 'AzureADMyOrg' -and $app.publicClient.redirectUris[0] -eq 'http://localhost' -and $access.Count -eq 3 -and !($access.type -ne 'Scope') -and !$app.passwordCredentials) 'Single-tenant delegated client only'
Verify-Setup ($state.writes[1].appRoleAssignmentRequired -and $state.scopes -notcontains 'AppRoleAssignment.ReadWrite.All') 'Assignment required without group setup permissions'
Verify-Setup (($state.addresses -join ' ') -ceq "http://localhost ms-appx-web://Microsoft.AAD.BrokerPlugin/$($state.client)") 'A new registration can sign in from the browser and from PowerShell'
$state.writes=@()
$state.addresses=$null
$state.rejectAddress=2
$result=& "$folder/Register.ps1" -TenantId $tenant -Apply
Verify-Setup ($state.addresses.Count -eq 2 -and $result.ClientId -eq $state.client) 'Adding the PowerShell address waits for the registration to appear'
$state.addresses=$null
$state.rejectAddress=99
$result=& "$folder/Register.ps1" -TenantId $tenant -Apply 3>&1
Verify-Setup (!$state.addresses -and @($result | Where-Object { "$_" -like "*Run setup again*BrokerPlugin/$($state.client)" }).Count -eq 1 -and @($result | Where-Object ClientId).Count -eq 1) 'If the address cannot be added, setup finishes and says how to add it'
$state.rejectAddress=0
$state.writes=@()
$result=& "$folder/RegisterGroup.ps1" -TenantId $tenant -Apply
Verify-Setup ($state.writes.Count -eq 4 -and $state.writes[2].securityEnabled -and !$state.writes[2].mailEnabled -and $state.writes[3].principalId -eq $state.newGroup -and $state.writes[3].resourceId -eq $state.sp -and $state.writes[3].appRoleId -eq [guid]::Empty.ToString()) 'Empty security group assigned to new enterprise app'
$state.writes=@()
$result=& "$folder/RegisterHelpDesk.ps1" -TenantId $tenant -Apply
Verify-Setup ($state.writes[0].displayName -eq 'EEID Tools - Help desk' -and $state.writes[1].appRoleAssignmentRequired -and
    $state.writes[2].displayName -eq 'EEID Tools - Help desk Operators' -and
    $state.writes[0].requiredResourceAccess[0].resourceAccess.Count -eq 3) 'Help desk uses its own client and operator group'
$state.writes=@()
$valid=@{id=[guid]::NewGuid().ToString();displayName='EEID Tools - Full administration Operators';securityEnabled=$true
    mailEnabled=$false;groupTypes=@();onPremisesSyncEnabled=$null;isAssignableToRole=$null}
$state.existing=$valid
& "$folder/RegisterGroup.ps1" -TenantId $tenant
Verify-Setup (!$state.writes.Count -and !$state.reusePrompts -and !($state.scopes -match 'Write')) 'Group reuse preview is read only'
$state.sessions=@()
$state.reuse=''
& "$folder/RegisterGroup.ps1" -TenantId $tenant -Guided
Verify-Setup (!$state.writes.Count -and $state.sessions.Count -eq 1 -and $state.reusePrompts -eq 1) 'Declining reuse stops before elevation'
$state.reuse='REUSE'
$state.ambiguous=$true
Check-Refusal 'Cannot identify one*'
$state.ambiguous=$false
$state.paged=$true
Check-Refusal 'Cannot identify one*'
$state.paged=$false
foreach ($field in 'securityEnabled','mailEnabled','isAssignableToRole','groupTypes','onPremisesSyncEnabled','id','displayName') {
    $state.existing=$valid.Clone()
    $state.existing[$field]=switch($field) {
        'securityEnabled' { $false }
        'groupTypes' { ,@('DynamicMembership') }
        'id' { 'invalid' }
        'displayName' { 'Other team' }
        default { $true }
    }
    Check-Refusal 'Cannot safely reuse*'
}
$state.existing=$valid.Clone()
$state.existing.Remove('isAssignableToRole')
Check-Refusal 'Cannot safely reuse*'
$state.existing=$valid
$state.changed=$true
$state.sessions=@()
try { & "$folder/RegisterGroup.ps1" -TenantId $tenant -Guided; throw 'Missing group identity safeguard' }
catch { if ($_.Exception.Message -notlike 'Operator group changed*') { throw } }
Verify-Setup (!$state.writes.Count) 'Different group after elevation blocks all writes'
$state.changed=$false
$state.sessions=@()
$result=& "$folder/RegisterGroup.ps1" -TenantId $tenant -Guided
Verify-Setup ($state.writes.Count -eq 3 -and $state.writes[2].principalId -eq $valid.id -and
    $state.writes[2].resourceId -eq $state.sp -and $result.ClientId -eq $state.client) 'Reuse assigns the approved group without creating or editing it'
Verify-Setup ($state.sessions.Count -eq 2 -and $state.scopes -notcontains 'Group.ReadWrite.All' -and
    $state.scopes -contains 'GroupMember.Read.All' -and $state.scopes -contains 'AppRoleAssignment.ReadWrite.All') 'Guided reuse omits group write scope'
$state.writes=@()
$state.existing=[pscustomobject]$valid
$result=& "$folder/RegisterGroup.ps1" -TenantId $tenant -Apply
Verify-Setup ($state.writes.Count -eq 3 -and $state.writes[2].principalId -eq $valid.id) 'Apply reuses group with explicit approval'

Set-ExistingClient
$state.assigned=$true
& "$folder/RegisterGroup.ps1" -TenantId $tenant
Verify-Setup (!$state.writes.Count -and !$state.appPrompts) 'Existing app preview never writes or asks for approval'
foreach ($other in 'EEID Tools','EEID Tools - Help desk') {
    $state.app.displayName=$other
    Check-Refusal 'Cannot confirm a compatible*'
}
$group=$state.existing
$state.existing=[pscustomobject]($valid.Clone())
$state.existing.displayName='EEID Tools - Help desk Operators'
& "$folder/RegisterHelpDesk.ps1" -TenantId $tenant
$state.existing=$group
Verify-Setup (!$state.writes.Count) 'Each kind of access recognizes only its own registration and group'
$state.app.displayName='EEID Tools - Full administration'
$state.approve=''
& "$folder/RegisterGroup.ps1" -TenantId $tenant -Guided
Verify-Setup (!$state.writes.Count -and $state.appPrompts -eq 1) 'Declining reuse leaves the existing app untouched'
$state.approve='USE APP'
$state.sessions=@()
$state.pagedGrant=$true
$result=& "$folder/RegisterGroup.ps1" -TenantId $tenant -Guided
Verify-Setup ($result.Reused -and $result.ClientId -eq $state.client -and $result.Consent -eq 'Granted' -and
    !$state.writes.Count -and $state.sessions.Count -eq 1 -and !($state.scopes -match 'Write')) 'Existing group assignment and paginated grants need no changes or elevation'
$state.pagedGrant=$false
$state.duplicate=$true
Check-Refusal 'Cannot confirm one*'
$state.duplicate=$false
$state.app.signInAudience='AzureADMultipleOrgs'
Check-Refusal 'Cannot confirm a compatible*'
$state.app.signInAudience='AzureADMyOrg'
$state.app.publicClient.redirectUris=@('https://invalid.example')
Check-Refusal 'Cannot confirm a compatible*'
$state.app.publicClient.redirectUris=@('http://localhost',$state.address)
$state.unprotected=$true
Check-Refusal 'Verify the enterprise app*'
$state.unprotected=$false
$state.twoEnterprise=$true
Check-Refusal 'Cannot identify one enterprise app*'
$state.twoEnterprise=$false
# A registration without its enterprise app: finish it instead of stopping.
$state.noEnterprise=$true
$state.approve=''
$state.sessions=@()
& "$folder/Register.ps1" -TenantId $tenant -Guided
Verify-Setup (!$state.writes.Count -and $state.sessions.Count -eq 1) 'Declining leaves an unfinished registration untouched'
$state.approve='USE APP'
$state.sessions=@()
$result=& "$folder/Register.ps1" -TenantId $tenant -Guided
Verify-Setup ($state.writes.Count -eq 1 -and $state.writes[0].appId -eq $state.client -and $state.writes[0].appRoleAssignmentRequired -and
    $result.ClientId -eq $state.client -and $result.EnterpriseAppId -eq $state.sp -and $result.Consent -eq 'Missing' -and $result.Reused) 'Unfinished registration gets a protected enterprise app without a second client'
Verify-Setup ($state.sessions.Count -eq 2 -and $state.sessions[0] -notmatch 'Write' -and $state.scopes -contains 'Application.ReadWrite.All' -and
    $state.scopes -notcontains 'AppRoleAssignment.ReadWrite.All') 'Finishing setup asks for creation access only after approval'
$state.writes=@()
$state.assigned=$false
$result=& "$folder/RegisterGroup.ps1" -TenantId $tenant -Guided
Verify-Setup ($state.writes.Count -eq 2 -and $state.writes[1].resourceId -eq $state.sp -and $state.writes[1].principalId -eq $valid.id) 'Operator group is assigned to the new enterprise app'
$state.assigned=$true
$state.writes=@()
$state.pauses=0
$state.rejectEnterprise=2
$result=& "$folder/Register.ps1" -TenantId $tenant -Guided
Verify-Setup ($state.writes.Count -eq 1 -and $state.pauses -eq 2 -and $result.EnterpriseAppId -eq $state.sp) 'Enterprise app creation waits for the registration to appear'
$state.writes=@()
$state.rejectEnterprise=99
try { & "$folder/Register.ps1" -TenantId $tenant -Guided; throw 'Missing creation failure' }
catch { if ($_.Exception.Message -notlike 'The registration exists but its enterprise app could not be created*Run setup again*') { throw } }
Verify-Setup (!$state.writes.Count) 'Failed enterprise app creation says how to finish'
$state.rejectEnterprise=0
$state.noEnterprise=$false
$state.writes=@()
$state.app.publicClient.redirectUris=@('http://localhost/',$state.address)
$state.grants[0].consentType='Principal'
$result=& "$folder/Register.ps1" -TenantId $tenant -Guided
Verify-Setup ($result.Consent -eq 'Missing' -and !$state.writes.Count) 'Individual consent does not cover other operators'
$state.grants[0].consentType='AllPrincipals'
$state.grants[0].scope='Organization.Read.All User.Read.All Mail.Read'
$result=& "$folder/Register.ps1" -TenantId $tenant -Guided
Verify-Setup ($result.Consent -eq 'AdditionalGrants') 'Out-of-selection grants require manual consent review'
$state.grants[0].scope='Organization.Read.All User.Read.All'
$state.requireRead=$true
$result=& "$folder/Register.ps1" -TenantId $tenant -Guided
Verify-Setup ($result.Consent -eq 'Unknown' -and $state.scopes -notcontains 'Directory.Read.All') 'Grant access denial defaults to manual review'
$state.check='CHECK'
$result=& "$folder/Register.ps1" -TenantId $tenant -Guided
Verify-Setup ($result.Consent -eq 'Missing' -and $state.scopes -contains 'Directory.Read.All' -and !$state.writes.Count) 'Operator may explicitly request read access to check consent'
$state.requireRead=$false
$state.check=''
$role=[guid]::NewGuid().ToString()
$extra=[guid]::NewGuid().ToString()
$otherApi=[guid]::NewGuid().ToString()
$state.app.requiredResourceAccess[0].resourceAccess=@(@{type='Scope';id=$state.catalog[0].id},@{type='Role';id=$role},@{type='Scope';id=$extra})
$state.app.requiredResourceAccess+=@(@{resourceAppId=$otherApi;resourceAccess=@(@{type='Scope';id=$extra})})
$result=& "$folder/RegisterGroup.ps1" -TenantId $tenant -Guided
$patch=$state.writes[0]
$merged=$patch.requiredResourceAccess[0].resourceAccess
Verify-Setup ($state.writes.Count -eq 1 -and ($patch.PSObject.Properties.Name -join ',') -eq 'requiredResourceAccess' -and
    $merged.Count -eq 5 -and $merged[1].type -eq 'Role' -and $merged[1].id -eq $role -and $merged[2].id -eq $extra -and
    $merged[3].id -eq $state.catalog[1].id -and $merged[4].id -eq $state.catalog[2].id -and
    $patch.requiredResourceAccess[1].resourceAppId -eq $otherApi -and $patch.requiredResourceAccess[1].resourceAccess[0].id -eq $extra -and
    $state.scopes -notcontains 'AppRoleAssignment.ReadWrite.All' -and $state.scopes -notcontains 'Group.ReadWrite.All') 'Only missing Graph scopes added while retaining roles, scopes, other APIs and assignments'
$state.writes=@()
$result=& "$folder/RegisterGroup.ps1" -TenantId $tenant -Guided
Verify-Setup (!$state.writes.Count -and $result.Consent -eq 'Missing') 'Repeating the same selection requires only consent'
$state.assigned=$false
$result=& "$folder/RegisterGroup.ps1" -TenantId $tenant -Guided
Verify-Setup ($state.writes.Count -eq 1 -and $state.writes[0].resourceId -eq $state.sp -and $state.writes[0].principalId -eq $valid.id -and
    $state.scopes -notcontains 'Application.ReadWrite.All') 'Only missing assignment created on reused app'
# Registrations from before this address was needed.
Set-ExistingClient
$state.app.publicClient.redirectUris=@('http://localhost','https://kept.example')
$state.approve=''
& "$folder/Register.ps1" -TenantId $tenant -Guided
Verify-Setup (!$state.writes.Count -and $state.sessions.Count -eq 1) 'Declining leaves an older registration without the address'
$state.approve='USE APP'
$state.sessions=@()
$result=& "$folder/Register.ps1" -TenantId $tenant -Guided
Verify-Setup ($state.writes.Count -eq 1 -and ($state.writes[0].PSObject.Properties.Name -join ',') -eq 'publicClient' -and
    ($state.app.publicClient.redirectUris -join ' ') -ceq "http://localhost https://kept.example $($state.address)" -and
    $state.sessions.Count -eq 2 -and $state.scopes -contains 'Application.ReadWrite.All' -and $result.Consent -eq 'Granted') 'Running setup again adds only the PowerShell address and keeps the others'
$state.writes=@()
$state.sessions=@()
$result=& "$folder/Register.ps1" -TenantId $tenant -Guided
Verify-Setup (!$state.writes.Count -and $state.sessions.Count -eq 1) 'A second run has nothing left to add'
Set-ExistingClient
$state.app.requiredResourceAccess=@()
$result=& "$folder/Register.ps1" -TenantId $tenant -Apply
Verify-Setup ($state.writes.Count -eq 1 -and $state.writes[0].requiredResourceAccess[0].resourceAccess.Count -eq 3 -and
    $result.Consent -eq 'Granted') 'Existing grant is independent of an empty app manifest'
Set-ExistingClient
$state.app.requiredResourceAccess[0].resourceAccess=@(@{type='Scope';id=$state.catalog[0].id})
$state.drift=$true
try { & "$folder/Register.ps1" -TenantId $tenant -Guided; throw 'Missing registration safeguard' }
catch { if ($_.Exception.Message -notlike 'Registration, permissions or assignment changed*') { throw } }
Verify-Setup (!$state.writes.Count) 'Concurrent permission changes stop reuse before patching'

# Both teams in one run: one preview, one confirmation, one more sign-in.
function Read-Output($script) { & $script 6>&1 3>&1 | ForEach-Object { if ($_ -is [Management.Automation.InformationRecord] -or $_ -is [Management.Automation.WarningRecord]) { "$_" } else { $_ } } }
$state.drift=$false
$state.app=$null
$state.existing=$null
$state.duplicate=$false
$state.teams=@([guid]::NewGuid().ToString(),[guid]::NewGuid().ToString())
function Start-Teams { $state.made=0; $state.writes=@(); $state.sessions=@(); $state.pauses=0 }
Start-Teams
& "$folder/RegisterTeams.ps1" -TenantId $tenant
Verify-Setup (!$state.writes.Count -and $state.sessions.Count -eq 1 -and !($state.scopes -match 'Write')) 'Preview for both teams changes nothing'
Start-Teams
$output=@(Read-Output { & "$folder/RegisterTeams.ps1" -TenantId $tenant -Guided })
$results=@($output | Where-Object { $_ -isnot [string] -and $_.ClientId })
$apps=@($state.writes | Where-Object signInAudience)
Verify-Setup ($state.sessions.Count -eq 2 -and $results.Count -eq 2 -and ($results.ClientId -join ' ') -eq ($state.teams -join ' ')) 'Both teams need one preview and one more sign-in'
Verify-Setup (($apps.displayName -join '|') -eq 'EEID Tools - Full administration|EEID Tools - Help desk' -and
    $apps[0].requiredResourceAccess[0].resourceAccess.Count -eq 3 -and $apps[1].requiredResourceAccess[0].resourceAccess.Count -eq 2) 'Each team gets its own registration with its own permissions'
$made=@($state.writes | Where-Object { $_.PSObject.Properties.Name -contains 'securityEnabled' })
Verify-Setup (($made.displayName -join '|') -eq 'EEID Tools - Full administration Operators|EEID Tools - Help desk Operators' -and
    @($state.writes | Where-Object appRoleAssignmentRequired).Count -eq 2) 'Each team gets its own group, and both apps require assignment'
$text=$output -join "`n"
Verify-Setup ($text -like "*Client ID: $($state.teams[0])*Client ID: $($state.teams[1])*" -and $text -like "*Tenant: Pilot*Tenant ID: $tenant*") 'The script prints what to send to each team'
Start-Teams
$state.failTeam=2
$output=@(Read-Output { & "$folder/RegisterTeams.ps1" -TenantId $tenant -Guided })
$results=@($output | Where-Object { $_ -isnot [string] -and $_.ClientId })
$text=$output -join "`n"
Verify-Setup ($results.Count -eq 1 -and $results[0].ClientId -eq $state.teams[0] -and $text -like '*EEID Tools - Help desk was not finished*' -and $text -notlike "*Client ID: $($state.teams[1])*") 'The first team can go on when the second one fails'
Start-Teams
$state.failTeam=1
try { & "$folder/RegisterTeams.ps1" -TenantId $tenant -Guided; throw 'Missing first failure' }
catch { if ($_.Exception.Message -like 'Missing*') { throw } }
Verify-Setup ($state.made -eq 1) 'When the first team fails, the second one is not started'
$state.failTeam=0
Start-Teams
$state.answer=''
& "$folder/RegisterTeams.ps1" -TenantId $tenant -Guided
Verify-Setup (!$state.writes.Count -and $state.sessions.Count -eq 1) 'Stopping at the confirmation changes nothing for either team'
$state.answer='pilot.example'
$state.teams=$null
