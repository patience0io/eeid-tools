# All Graph calls are simulated. Run after the Release desktop checks.
$ErrorActionPreference='Stop'
$folder=Join-Path $PSScriptRoot 'bin/Release/net10.0-windows'
$operator=[guid]::NewGuid().ToString()
$testerId=[guid]::NewGuid().ToString()
$group=[guid]::NewGuid().ToString()
$fixtureSource=[guid]::NewGuid().ToString()
$fixtureSp=[guid]::NewGuid().ToString()
$fixtureApp=[guid]::NewGuid().ToString()
$state=@{writes=@();answer='pilot.example'}
function Import-Module($Name){if($Name -ne 'Microsoft.Graph.Authentication'){throw 'Unexpected module'}}
function Connect-MgGraph($TenantId,$Scopes,$ContextScope,[switch]$NoWelcome){$state.tenant="$TenantId";$state.scopes=$Scopes}
function Get-MgContext {@{TenantId=$state.tenant;AuthType='Delegated'}}
function Disconnect-MgGraph {}
function Read-Host($Prompt){if($Prompt -like 'Select one*'){return '1'};$state.prompt=$Prompt;$state.answer}
function Start-Sleep($Seconds){$state.waits++}
function Invoke-MgGraphRequest($Method,$Uri,$Body,$ContentType){
    if($Method -eq 'GET'){
        if($Uri -like '*/applications(appId=*'){
            $callback=if($state.wrongRedirect){'https://example.org'}elseif($state.hosted){'https://test.contoso.com/'}else{'http://localhost:3000/'}
            return @{appId=$fixtureApp;displayName='EEID Tools - User Flow Validation - Customer sign-up';signInAudience='AzureADMyOrg'
                spa=@{redirectUris=@($callback)};web=@{redirectUris=@();implicitGrantSettings=@{enableIdTokenIssuance=[bool]$state.implicit;enableAccessTokenIssuance=$false}}}
        }
        if($Uri -like '*/servicePrincipals(appId=*appOwnerOrganizationId*'){
            return @{id=$fixtureSp;appId=$fixtureApp;displayName='EEID Tools - User Flow Validation - Customer sign-up';appOwnerOrganizationId=$state.tenant
                accountEnabled=$true;appRoleAssignmentRequired=$true}
        }
        if($Uri -like "*/$fixtureSp/appRoleAssignedTo"){
            if($state.resumeGroup){return @{value=@(@{resourceId=$fixtureSp;principalId=$testerId;principalType='Group';appRoleId=[guid]::Empty.ToString()})}}
            return @{value=@(@{resourceId=$fixtureSp;principalId=$operator;principalType='User';appRoleId=[guid]::Empty.ToString()})}
        }
        if($Uri -like '*/identity/authenticationEventsFlows'){
            return @{value=@(@{id=$fixtureSource;'@odata.type'='#microsoft.graph.externalUsersSelfServiceSignUpEventsFlow'})}
        }
        if($Uri -like '*/includeApplications'){
            $isOther=$Uri -like "*/$fixtureSource/*"
            if(($state.linked -and !$isOther) -or ($state.other -and $isOther)){return @{value=@(@{appId=$fixtureApp})}}
            return @{value=@()}
        }
        if($Uri -like '*/organization?*'){return @{value=@(@{id=$state.tenant;tenantType='CIAM';displayName='Lab';verifiedDomains=@(@{name='pilot.example';isDefault=$true};if(!$state.noHost){@{name='pilotlab.onmicrosoft.com';isDefault=$false}})})}}
        if($Uri -like '*/identity/authenticationEventsFlows/*'){
            $label=if($state.changed){'Renamed'}else{'Customer sign-up'}
            return @{id=$Uri.Split('/')[-1];displayName=$label;'@odata.type'='#microsoft.graph.externalUsersSelfServiceSignUpEventsFlow'}
        }
        if($Uri -like '*/me?*'){return @{id=$operator;displayName='Operator'}}
        if($Uri.Contains('/groups?')){
            $state.reads++
            if($state.collision -or ($state.stale -and $state.reads -gt 2)){return @{value=@(@{id=$group})}}
            return @{value=@()}
        }
        if($Uri.Contains("/groups/${testerId}?")){
            return @{id=$testerId;displayName='EEID Testers - OIDC - Customer sign-up';mailNickname=$alias;securityEnabled=$true;mailEnabled=$false;groupTypes=@()}
        }
        if($Uri -like '*/appRoleAssignedTo'){throw 'Never copy operator access'}
        if($Uri -like '*oauth2PermissionScopes'){return @{value=@(@{oauth2PermissionScopes=@(foreach($scope in 'openid','profile','email','User.ReadWrite.All'){@{id=[guid]::NewGuid().ToString();isEnabled=$true;value=$scope}})})}}
        if($state.dupe){return @{value=@(@{id=$fixtureApp})}}
        return @{value=@()}
    }
    if($Method -notin 'POST','PATCH'){throw 'Unexpected operation'}
    $payload=$Body | ConvertFrom-Json
    $state.writes+=@($payload)
    switch($Uri.Split('/')[-1]){
        'groups' {$payload | Add-Member -NotePropertyName id -NotePropertyValue $testerId;return $payload}
        'applications' {return @{id=$fixtureSource;appId=$fixtureApp;signInAudience='AzureADMyOrg'}}
        'servicePrincipals' {return @{id=$fixtureSp;appId=$fixtureApp;appRoleAssignmentRequired=$true;accountEnabled=$payload.accountEnabled;preferredSingleSignOnMode=$payload.preferredSingleSignOnMode}}
        $fixtureSp {if($Method -ne 'PATCH'){throw 'Expected PATCH'};return}
        $fixtureSource {if($Method -ne 'PATCH'){throw 'Expected PATCH'};return}
        'appRoleAssignedTo' {return $payload}
        'includeApplications' {
            if($state.lag -gt 0){
                $state.lag--
                throw "HTTP 400 Bad Request AADB2C The application id $fixtureApp is invalid"
            }
            return @{appId=$payload.appId}
        }
        default {throw 'Unexpected resource'}
    }
}
function Verify($ok,$message){if(!$ok){throw $message};Write-Host "PASS $message"}
function Refuse($pattern){
    try{& "$folder/TestFlow.ps1" -Apply;throw 'Expected refusal'}
    catch{if($_.Exception.Message -notlike $pattern){throw}}
    Verify (!$state.writes.Count) "Blocked $pattern"
}
$saved=Join-Path $folder "SSO-Test-App-$fixtureApp.json"
& "$folder/TestFlow.ps1"
Verify (!$state.writes.Count -and !(Test-Path $saved) -and !($state.scopes -match 'Write')) 'Preview reads only'
$state.dupe=$true
Refuse 'This name*'
$state.dupe=$false
$state.changed=$true
Refuse 'The selected flow*'
$state.changed=$false
$state.answer='wrong'
Refuse 'Confirmation failed*'
$state.answer='pilot.example'
$state.reads=0
$state.stale=$true
Refuse 'Tester group name*'
$state.stale=$false
$state.collision=$true
Refuse 'Tester group name*'
$state.collision=$false
& "$folder/TestFlow.ps1" -Apply
$writes=$state.writes
Verify ($writes.Count -eq 5 -and $writes[0].spa.redirectUris[0] -eq 'http://localhost:3000/' -and !$writes[0].web -and $writes[0].requiredResourceAccess[0].resourceAccess.Count -eq 3 -and $writes[0].signInAudience -eq 'AzureADMyOrg') 'Local SPA without implicit grants'
Verify ($writes[2].displayName -ceq 'EEID Testers - OIDC - Customer sign-up' -and $writes[2].mailNickname -like 'eeid-test-oidc-*' -and $writes[2].securityEnabled -and !$writes[2].mailEnabled -and !$writes[2].'members@odata.bind' -and $state.scopes -contains 'Group.ReadWrite.All') 'Empty dedicated group for this OIDC flow'
Verify ($writes[1].appRoleAssignmentRequired -and $writes[3].principalId -eq $testerId -and $writes[3].resourceId -eq $fixtureSp -and $writes[4].appId -eq $fixtureApp) 'Assignment required and only new group assigned before flow link'
$profile=Get-Content $saved -Raw | ConvertFrom-Json
Verify ($profile.clientId -eq $fixtureApp -and $profile.tenantName -eq 'pilotlab' -and $profile.protocol -eq 'OIDC' -and $profile.clientType -eq 'public' -and $profile.scope -eq 'openid profile email' -and $profile.authorizationEndpoint -eq "https://pilotlab.ciamlogin.com/$($state.tenant)/oauth2/v2.0/authorize" -and (Get-Content $saved -Raw) -notmatch 'secret') 'SSO Test App gets a profile it can import, without secrets'
Remove-Item $saved
$state.writes=@()
$state.noHost=$true
$state.hosted=$true
& "$folder/TestHosted.ps1" -Apply
$state.noHost=$false
Verify (!(Test-Path $saved)) 'No profile is guessed when the sign-in address is unknown'
$writes=$state.writes
Verify ($state.scopes -notcontains 'Group.ReadWrite.All') 'Direct assignment does not request group writes'
Verify ($writes.Count -eq 4 -and $writes[0].spa.redirectUris[0] -eq 'https://test.contoso.com/' -and !$writes[0].web -and $writes[2].principalId -eq $operator) 'A hosted copy and direct operator'
$state.writes=@()
Verify ($state.prompt.Contains('pilot.example') -and $state.prompt.Contains('default domain')) 'Prompt shows exact tenant confirmation'
$state.writes=@()
$state.lag=2
& "$folder/TestHosted.ps1" -Apply
Verify ($state.waits -eq 2 -and $state.writes.Count -eq 6 -and $state.writes[3..5].appId.Count -eq 3) 'Only association is retried during propagation'
$state.writes=@()
& "$folder/TestHosted.ps1" -ResumeClientId $fixtureApp
Verify (!$state.writes.Count -and !($state.scopes -match 'Write')) 'Recovery preview is read only'
try{& "$folder/TestDedicatedHosted.ps1" -ResumeClientId $fixtureApp;throw 'Expected assignment mismatch'}catch{if($_.Exception.Message -notlike 'Expected the dedicated*'){throw}}
$state.resumeGroup=$true
& "$folder/TestDedicatedHosted.ps1" -ResumeClientId $fixtureApp
Verify (!$state.writes.Count -and !($state.scopes -match 'Write')) 'Dedicated-group recovery validates the assignment without modifying it'
$state.resumeGroup=$false
$state.wrongRedirect=$true
try{& "$folder/TestHosted.ps1" -ResumeClientId $fixtureApp -Apply;throw 'Expected mismatched app'}catch{if($_.Exception.Message -notlike 'The selected app*'){throw}}
$state.wrongRedirect=$false
$state.implicit=$true
try{& "$folder/TestHosted.ps1" -ResumeClientId $fixtureApp -Apply;throw 'Expected token settings'}catch{if($_.Exception.Message -notlike 'The selected app*'){throw}}
$state.implicit=$false
$state.other=$true
try{& "$folder/TestHosted.ps1" -ResumeClientId $fixtureApp -Apply;throw 'Expected another flow'}catch{if($_.Exception.Message -notlike 'This client belongs*'){throw}}
$state.other=$false
Verify (!$state.writes.Count) 'Wrong redirect or another flow blocks recovery'
& "$folder/TestHosted.ps1" -ResumeClientId $fixtureApp -Apply
Verify ($state.writes.Count -eq 1 -and $state.writes[0].appId -eq $fixtureApp -and !($state.scopes -contains 'Application.ReadWrite.All') -and !($state.scopes -contains 'AppRoleAssignment.ReadWrite.All')) 'Recovery writes only the missing association'
$state.writes=@()
$state.linked=$true
& "$folder/TestHosted.ps1" -ResumeClientId $fixtureApp -Apply
Verify (!$state.writes.Count) 'Already associated client is a no-op'
$state.linked=$false
$state.lag=10
$state.waits=0
try{& "$folder/TestHosted.ps1" -ResumeClientId $fixtureApp -Apply;throw 'Expected exhausted retries'}catch{if($_.Exception.Message -notlike 'Entra still rejects*'){throw}}
Verify ($state.waits -eq 5 -and $state.writes.Count -eq 6) 'Retries are bounded'
Remove-Item $saved -ErrorAction SilentlyContinue
