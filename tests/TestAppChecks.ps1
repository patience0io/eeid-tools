#Requires -Version 7.4
# Run the desktop Release tests to create this fixture. Graph calls are simulated.
$ErrorActionPreference='Stop'
$file=Join-Path $PSScriptRoot 'bin/Release/net10.0-windows/TestApp.ps1'
$source=Get-Content -Raw $file
$sim=@{
    tenant=[regex]::Match($source,"tenant=\[guid\]'([^']+)'").Groups[1].Value
    flow=[regex]::Match($source,"flow=\[guid\]'([^']+)'").Groups[1].Value
    flowName=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String([regex]::Match($source,"FromBase64String\('([^']+)'\)").Groups[1].Value))
    graph='11111111-1111-1111-1111-111111111111';other='99999999-9999-9999-9999-999999999999'
    app='22222222-2222-2222-2222-222222222222';enterprise='33333333-3333-3333-3333-333333333333'
    openid='37f7f235-527c-4136-accd-4a02d197296e';profile='14dad69e-099b-42c9-810b-d002981feec1';offline='7427e0e9-2fba-42fe-b0c0-848c9e6a8182'
}
function Reset-Tenant {
    $sim.writes=@();$sim.apps=@();$sim.enterprises=@();$sim.grants=@();$sim.links=@();$sim.otherLinks=@()
    $sim.answer='example.onmicrosoft.com';$sim.type='CIAM';$sim.slow=0;$sim.slowEnterprise=0;$sim.stop='';$sim.waits=0;$sim.name=$sim.flowName;$sim.switch=$false
}
function Import-Module($Name){}
function Connect-MgGraph($TenantId,$Scopes,$ContextScope,[switch]$NoWelcome){$sim.scopes=$Scopes;$sim.session=@{AuthType='Delegated';TenantId="$TenantId"}}
function Disconnect-MgGraph {$sim.session=$null}
function Get-MgContext {$sim.session}
function Start-Sleep($Seconds){$sim.waits++}
function Read-Host($Prompt){if($sim.switch){$sim.links=@(@{appId=$sim.other});$sim.name='Renamed'};$sim.answer}
function Invoke-MgGraphRequest($Method,$Uri,$ContentType,$Body) {
    if(!$sim.session){throw 'Not connected'}
    $path=$Uri.Substring('https://graph.microsoft.com/v1.0/'.Length)
    $plain=($path -split '\?')[0]
    $flows='identity/authenticationEventsFlows'
    if($Method -eq 'POST'){
        $data=$Body|ConvertFrom-Json
        if($sim.stop -eq $plain){throw 'Simulated outage'}
        switch($plain){
            'applications' {
                $row=@{id='app-object';appId=$sim.app;displayName=$data.displayName;signInAudience=$data.signInAudience;publicClient=@{redirectUris=@($data.publicClient.redirectUris|Where-Object {$_})}
                    web=@{redirectUris=@($data.web.redirectUris|Where-Object {$_})};spa=@{redirectUris=@()};requiredResourceAccess=@($data.requiredResourceAccess)}
                $sim.apps+=$row
            }
            'servicePrincipals' {
                if($sim.slowEnterprise-- -gt 0){throw "The appId '$($data.appId)' of the service principal does not reference a valid application object."}
                $row=@{id=$sim.enterprise;appId=$data.appId;accountEnabled=$data.accountEnabled;appRoleAssignmentRequired=$data.appRoleAssignmentRequired}
                $sim.enterprises+=$row
            }
            'oauth2PermissionGrants' {$row=@{id='grant';consentType=$data.consentType;resourceId=$data.resourceId;scope=$data.scope;clientId=$data.clientId};$sim.grants+=$row}
            "$flows/$($sim.flow)/conditions/applications/includeApplications" {
                if($sim.slow-- -gt 0){throw "The application id $($data.appId) is invalid"}
                $row=@{appId=$data.appId};$sim.links+=$row
            }
            default {throw "Unexpected write $plain"}
        }
        $sim.writes+=@(@{path=$plain;body=$data})
        return $row
    }
    if($Method -ne 'GET'){throw 'Only GET and POST are expected'}
    $kind='#microsoft.graph.externalUsersSelfServiceSignUpEventsFlow'
    switch($plain){
        'organization' {return @{value=@(@{id=$sim.tenant;displayName='Example';tenantType=$sim.type;verifiedDomains=@(@{isDefault=$true;name='example.onmicrosoft.com'})})}}
        "$flows/$($sim.flow)" {return @{id=$sim.flow;displayName=$sim.name;'@odata.type'=$kind}}
        $flows {return @{value=@(@{id=$sim.flow;'@odata.type'=$kind},@{id=$sim.other;'@odata.type'=$kind},@{id='native';'@odata.type'='#microsoft.graph.other'})}}
        "$flows/$($sim.flow)/conditions/applications/includeApplications" {return @{value=@($sim.links)}}
        "$flows/$($sim.other)/conditions/applications/includeApplications" {return @{value=@($sim.otherLinks)}}
        'applications' {return @{value=@($sim.apps)}}
        "servicePrincipals/$($sim.enterprise)/oauth2PermissionGrants" {return @{value=@($sim.grants)}}
        'servicePrincipals' {
            if($path -match '00000003-0000-0000-c000-000000000000'){
                return @{value=@(@{id=$sim.graph;oauth2PermissionScopes=@(@{id=$sim.openid;value='openid';isEnabled=$true},@{id=$sim.profile;value='profile';isEnabled=$true},
                    @{id=$sim.offline;value='offline_access';isEnabled=$true},@{id=$sim.other;value='User.Read';isEnabled=$true})})}
            }
            return @{value=@($sim.enterprises)}
        }
        default {throw "Unexpected read $plain"}
    }
}
function Assert-App($ok,$name){if(!$ok){throw "Failed $name"};Write-Host "PASS $name"}
function Assert-Refused($pattern,$name,[scriptblock]$run={& $file -Apply}) {
    $before=$sim.writes.Count;$message=''
    try {& $run *>$null} catch {$message=$_.Exception.Message}
    Assert-App ($message -like $pattern -and $sim.writes.Count -eq $before) $name
}

Reset-Tenant
& $file *>$null
Assert-App (!$sim.writes.Count -and !($sim.scopes -match 'Write') -and !$sim.session) 'Preview only reads and disconnects'

& $file -Apply *>$null
$order=($sim.writes.path -join ' > ')
Assert-App ($order -eq "applications > servicePrincipals > oauth2PermissionGrants > identity/authenticationEventsFlows/$($sim.flow)/conditions/applications/includeApplications") 'Creates the app, turns it on, approves it and links it'
$app=$sim.writes[0].body
Assert-App ($app.displayName -ceq "EEID Tools - User Sign-In (Wizard) - $($sim.flowName)" -and $app.signInAudience -eq 'AzureADMyOrg' -and "$($app.publicClient.redirectUris)" -eq 'http://localhost' -and
    !$app.passwordCredentials -and !$app.web) 'The app is a local test app for one tenant without a secret'
$ids=@($app.requiredResourceAccess[0].resourceAccess.id)
Assert-App ($ids.Count -eq 3 -and !@($sim.openid,$sim.profile,$sim.offline|Where-Object {$_ -notin $ids}).Count) 'It asks for sign-in, profile and offline access only'
Assert-App ($sim.writes[1].body.appRoleAssignmentRequired -eq $false -and $sim.writes[1].body.accountEnabled -eq $true) 'New customers can use it'
Assert-App ($sim.writes[2].body.scope -ceq 'openid profile offline_access' -and $sim.writes[2].body.clientId -eq $sim.enterprise -and $sim.writes[2].body.resourceId -eq $sim.graph -and
    $sim.scopes -contains 'DelegatedPermissionGrant.ReadWrite.All') 'Consent covers this app and those three permissions'

$count=$sim.writes.Count
& $file -Apply *>$null
Assert-App ($sim.writes.Count -eq $count) 'Running it again changes nothing'

Reset-Tenant
& $file -Apply -SkipConsent *>$null
Assert-App (!$sim.grants.Count -and $sim.links.Count -eq 1 -and $sim.scopes -notcontains 'DelegatedPermissionGrant.ReadWrite.All') 'Consent can be left to the Entra admin center'

Reset-Tenant
$sim.stop='oauth2PermissionGrants'
try {& $file -Apply *>$null} catch {}
Assert-App ($sim.writes.Count -eq 2 -and !$sim.links.Count) 'An outage stops the setup'
$sim.stop=''
& $file -Apply *>$null
Assert-App ($sim.apps.Count -eq 1 -and $sim.enterprises.Count -eq 1 -and $sim.grants.Count -eq 1 -and $sim.links.Count -eq 1) 'The next run finishes with the same app'

Reset-Tenant
$sim.slow=2;$sim.slowEnterprise=2
& $file -Apply *>$null
Assert-App ($sim.waits -eq 4 -and $sim.links.Count -eq 1 -and $sim.apps.Count -eq 1) 'Waits while Entra learns about the new app'

Reset-Tenant
$sim.slow=50
$message=''
try {& $file -Apply *>$null} catch {$message=$_.Exception.Message}
Assert-App ($message -like '*Wait a few minutes*' -and !$sim.links.Count) 'Gives up with advice when Entra stays behind'

Reset-Tenant
$sim.answer='other.onmicrosoft.com'
Assert-Refused 'Confirmation failed*' 'The tenant domain must be typed exactly'
Reset-Tenant
$sim.type='AAD'
Assert-Refused 'Expected the selected external tenant*' 'A workforce tenant is refused'
Reset-Tenant
$sim.name='Renamed'
Assert-Refused 'The selected flow changed*' 'A renamed flow is refused'
Reset-Tenant
$sim.switch=$true
Assert-Refused 'The selected flow changed*' 'A change during confirmation stops the setup'

Reset-Tenant
& $file -Apply *>$null
$made=@{apps=$sim.apps;enterprises=$sim.enterprises;grants=$sim.grants}
function Restore-App {Reset-Tenant;$sim.apps=@($made.apps|ConvertTo-Json -Depth 9|ConvertFrom-Json -AsHashtable);$sim.enterprises=@($made.enterprises|ConvertTo-Json -Depth 9|ConvertFrom-Json -AsHashtable);$sim.grants=@($made.grants|ConvertTo-Json -Depth 9|ConvertFrom-Json -AsHashtable)}
Restore-App;$sim.apps[0].publicClient.redirectUris=@('http://localhost','https://example.org')
Assert-Refused 'An app with this name has different settings*' 'An app with other redirect addresses is never changed'
Restore-App;$sim.apps[0].signInAudience='AzureADMultipleOrgs'
Assert-Refused 'An app with this name has different settings*' 'A multitenant app is never changed'
Restore-App;$sim.apps+=@($sim.apps[0])
Assert-Refused 'More than one app has this name*' 'Duplicate names are refused'
Restore-App;$sim.enterprises[0].appRoleAssignmentRequired=$true
Assert-Refused 'The enterprise app was turned off or requires assignment*' 'An app that requires assignment is never opened up'
Restore-App;$sim.otherLinks=@(@{appId=$sim.app})
Assert-Refused 'The test app is linked to another user flow*' 'An app linked to another flow is refused'
Restore-App;$sim.grants[0].scope='openid User.Read.All'
Assert-Refused 'The test app has a different consent*' 'A different consent is refused'

# The same script makes the app that only shows the sign-in pages.
$file=Join-Path $PSScriptRoot 'bin/Release/net10.0-windows/PreviewApp.ps1'
$source=Get-Content -Raw $file
$sim.tenant=[regex]::Match($source,"tenant=\[guid\]'([^']+)'").Groups[1].Value
$sim.flow=[regex]::Match($source,"flow=\[guid\]'([^']+)'").Groups[1].Value
$sim.flowName=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String([regex]::Match($source,"FromBase64String\('([^']+)'\)").Groups[1].Value))
Reset-Tenant
& $file -Apply *>$null
$app=$sim.writes[0].body
Assert-App ($app.displayName -ceq "EEID Tools - User Sign-In (Preview) - $($sim.flowName)" -and "$($app.web.redirectUris)" -eq 'https://localhost' -and !$app.publicClient -and !$app.spa -and !$app.passwordCredentials) 'The preview app has one web address and no secret'
Assert-App ($sim.writes[2].body.scope -ceq 'openid profile' -and @($app.requiredResourceAccess[0].resourceAccess).Count -eq 2 -and $sim.links.Count -eq 1) 'It asks for sign-in and profile only, and joins the user flow'
$count=$sim.writes.Count
& $file -Apply *>$null
Assert-App ($sim.writes.Count -eq $count) 'Running the preview setup again changes nothing'
$sim.apps[0].web.redirectUris=@('https://localhost','https://example.org')
Assert-Refused 'An app with this name has different settings*' 'A preview app with another address is never changed'
$sim.apps[0].web.redirectUris=@('https://localhost');$sim.apps[0].spa.redirectUris=@('https://example.org')
Assert-Refused 'An app with this name has different settings*' 'A preview app with a second platform is never changed'
