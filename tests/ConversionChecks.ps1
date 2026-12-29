# Run the desktop checks first. No real directory calls.
$ErrorActionPreference='Stop'
$folder=Join-Path $PSScriptRoot 'bin/Release/net10.0-windows'
$tenantId='11111111-1111-1111-1111-111111111111'
$oldId='22222222-2222-2222-2222-222222222222'
$newId='33333333-3333-3333-3333-333333333333'
$groupId='44444444-4444-4444-4444-444444444444'
$domain='example.onmicrosoft.com'
$simulation=@{provider='EmailOTP';writes=0;users=@{};bodies=@()}
function Import-Module { param($Name,$MinimumVersion) }
function Connect-MgGraph { param($ClientId,$TenantId,$Scopes,$Environment,$ContextScope,[switch]$NoWelcome)
    $simulation.ctx=@{ClientId="$ClientId";TenantId="$TenantId";AuthType='Delegated'}
}
function Get-MgContext { $simulation.ctx }
function Disconnect-MgGraph { $simulation.ctx=$null }
function Get-MgRequestContext { @{MaxRetry=0} }
function Set-MgRequestContext { param($MaxRetry) }
function Start-Sleep($Seconds) { $simulation.waits++ }
function Read-Host {
    if($args[0] -like 'Type RESET TESTED*'){return $simulation.recovery}
    if ($args[0] -like '*OTP PILOT*') { return 'OTP PILOT' }
    return 'example.onmicrosoft.com'
}
function Assert-Migration($ok,$label) { if (!$ok) { throw $label }; Write-Host "PASS $label" }
function Invoke-MgGraphRequest($Method,$Uri,$Body,$ContentType,$OutputType,[switch]$SkipHttpErrorCheck) {
    $p=[uri]::UnescapeDataString($Uri.Split('?')[0].Replace('https://graph.microsoft.com/v1.0/',''))
    $r=[Net.Http.HttpResponseMessage]::new()
    if ($p -eq '$batch') {
        $data=@{responses=@(foreach ($part in ($Body | ConvertFrom-Json -Depth 9).requests) {
            $one=Invoke-MgGraphRequest -Method $part.method -Uri ('https://graph.microsoft.com/v1.0'+$part.url) -Body ($part.body | ConvertTo-Json -Depth 9)
            @{id=$part.id;status=[int]$one.StatusCode;body=if ($one.Content) { $one.Content.ReadAsStringAsync().Result | ConvertFrom-Json }}
        })}
        $r.Content=[Net.Http.StringContent]::new(($data | ConvertTo-Json -Depth 9))
        return $r
    }
    if ($Method -eq 'GET') {
        if ($p -eq 'organization') { $data=@{value=@(@{id=$tenantId;displayName='Test';tenantType='CIAM';verifiedDomains=@(@{name='example.onmicrosoft.com';isDefault=$true})})} }
        elseif ($p -like '*/identityProviders' -and $simulation.pilot) {
            $data=@{value=@(@{id='test';'@odata.type'='#microsoft.graph.oidcIdentityProvider';issuer=$simulation.issuer})}
        }
        elseif ($p -like '*/identityProviders') {
            $id=if ($p -eq 'identity/identityProviders' -and $simulation.mismatch) {'different'} else {'configured'}
            $data=@{value=@(@{id=$id;identityProviderType=$simulation.provider})}
        }
        elseif ($p -eq 'users') {
            $filter=[uri]::UnescapeDataString($Uri)
            $data=@{value=@()}
            foreach ($entry in $simulation.users.Values) {
                foreach ($identity in $entry.identities) {
                    if ($filter.Contains("issuerAssignedId eq '$($identity.issuerAssignedId)'") -and $filter.Contains("issuer eq '$($identity.issuer)'")) {
                        $data.value+=@(@{id=$entry.id})
                    }
                }
            }
        } else {
            $key=$p.Split('/')[1]
            $data=$simulation.users[$key]
        }
    } else {
        $simulation.writes++
        $r.StatusCode=204
        if ($Body) { $payload=$Body | ConvertFrom-Json -AsHashtable }
        if ($p -eq 'users') {
            $r.StatusCode=201
            $simulation.bodies+=@($payload)
            $data=@{id=$newId}
        } elseif ($Method -eq 'PATCH' -and $payload.mail -and $simulation.holdMail) {
            $simulation.mailTries++
            $r.StatusCode=$simulation.holdMail
        } elseif ($Method -eq 'PATCH') {
            $entry=$simulation.users[$p.Split('/')[1]]
            foreach ($field in $payload.Keys) { $entry[$field]=$payload[$field] }
        } else { throw 'Unexpected write' }
    }
    if ($data) { $r.Content=[Net.Http.StringContent]::new(($data | ConvertTo-Json -Depth 9)) }
    return $r
}
$params=@{TenantId=$tenantId;ClientId=$groupId;Csv=(Join-Path $folder 'create-users.csv')}
$result=& "$folder/Mixed.ps1" @params -Apply
Assert-Migration ($simulation.bodies.Count -eq 0) 'Mixed import requires recovery confirmation before any creation'
$simulation.recovery='RESET TESTED'
$result=& "$folder/Mixed.ps1" @params -Apply
Assert-Migration ($simulation.bodies.Count -eq 3 -and $simulation.bodies[0].passwordProfile -and !$simulation.bodies[1].passwordProfile -and
    $simulation.bodies[1].identities[0].issuer -eq 'mail' -and !$simulation.bodies[2].passwordProfile -and
    $simulation.bodies[2].identities[0].issuer -eq "https://login.microsoftonline.com/workforce.onmicrosoft.com/v2.0$tenantId") 'Mixed provisioning identities'
$params.Csv=Join-Path $folder 'convert-users.csv'
$simulation.writes=0
$simulation.users[$oldId]=@{id=$oldId;displayName='Alex';accountEnabled=$true;userType='Member';employeeId='007';creationType='LocalAccount'
    userPrincipalName='original@example.onmicrosoft.com';mail='alex@example.org';identities=@(
        @{signInType='userPrincipalName';issuer=$domain;issuerAssignedId='original@example.onmicrosoft.com'},
        @{signInType='emailAddress';issuer=$domain;issuerAssignedId='alex@example.org'})}
function New-JournalPath { Join-Path $folder ("pilot-"+[guid]::NewGuid()+'.jsonl') }
$pilot=New-JournalPath
$result=& "$folder/MigrateToOtp.ps1" @params
Assert-Migration (!$simulation.writes -and $result.Status -like 'Preview*') 'Preview without writes'
$simulation.mismatch=$true
$rejected=$false
try { & "$folder/MigrateToOtp.ps1" @params -Apply -Journal (New-JournalPath) } catch { $rejected=$true }
Assert-Migration ($rejected -and !$simulation.writes) 'Tenant provider ID must match the flow before writing'
$simulation.mismatch=$false
$result=& "$folder/MigrateToOtp.ps1" @params -Apply -Journal $pilot
Assert-Migration ($result.Status -like 'Identity updated*' -and $simulation.users[$oldId].identities[1].issuer -eq 'mail') 'In-place pilot retains source ID'
Assert-Migration ($simulation.writes -eq 1 -and $simulation.users[$oldId].mail -eq 'alex@example.org') 'A contact email that is there is not written again'
function Reset-Alex {
    $simulation.users[$oldId].mail=$null
    $simulation.users[$oldId].identities=@(@{signInType='userPrincipalName';issuer=$domain;issuerAssignedId='original@example.onmicrosoft.com'},@{signInType='emailAddress';issuer=$domain;issuerAssignedId='alex@example.org'})
}
Reset-Alex
$result=& "$folder/MigrateToOtp.ps1" @params
Assert-Migration ($result.Status -like 'Preview*' -and !$simulation.users[$oldId].mail) 'The preview leaves an empty contact email alone'
$pilot=New-JournalPath
$result=& "$folder/MigrateToOtp.ps1" @params -Apply -Journal $pilot
Assert-Migration ($result.Status -like 'Identity updated*' -and $simulation.users[$oldId].mail -eq 'alex@example.org' -and $simulation.users[$oldId].identities[1].issuer -eq 'mail' -and
    (Get-Content $pilot -Raw) -match 'Contact email added' -and (Get-Content $pilot -Raw) -notmatch 'alex@') 'An empty contact email is filled in, and the journal has no address'
Reset-Alex
$simulation.holdMail=400; $simulation.mailTries=0
$result=& "$folder/MigrateToOtp.ps1" @params -Apply -Journal (New-JournalPath)
Assert-Migration ($result.Status -like 'Identity updated*' -and $simulation.mailTries -eq 1 -and !$simulation.users[$oldId].mail -and $simulation.users[$oldId].identities[1].issuer -eq 'mail') 'A refused contact email does not stop the conversion'
$simulation.holdMail=0
Assert-Migration ((Get-Content "$folder/MigrateToOtp.ps1" -Raw) -match "if \(\`$Apply\) \{ \`$scopes \+= @\('User.ManageIdentities.All','User.ReadUpdate.All'\)") 'Access to the contact email is asked for with -Apply only'
$simulation.pilot=$true
$writes=$simulation.writes
foreach ($kind in 'Workforce','CustomOidc') {
    $params.Csv=Join-Path $folder "$kind.csv"
    $subject=if ($kind -eq 'Workforce') { $tenantId } else { 'CaseSensitive' }
    $simulation.issuer=if ($kind -eq 'Workforce') { 'https://login.microsoftonline.com/workforce.onmicrosoft.com/v2.0' } else { 'https://issuer.example.org/id' }
    $account=@{id=$oldId;mail='alex@example.org';accountEnabled=$true;identities=@(@{signInType='federated';issuer=$simulation.issuer+$tenantId;issuerAssignedId=$subject})}
    $simulation.users[$oldId]=$account
    $result=& "$folder/$kind.ps1" @params
    Assert-Migration ($result.Observation -like '*tenant suffix' -and ($result | ConvertTo-Json) -notmatch 'alex@example|CaseSensitive|11111111') "$kind redacted suffix observation"
    $account.identities[0].issuer=$simulation.issuer
    $result=& "$folder/$kind.ps1" @params
    Assert-Migration ($result.Observation -like '*exact issuer') "$kind exact issuer observation"
    $account.identities[0].issuerAssignedId='casesensitive'
    $result=& "$folder/$kind.ps1" @params
    Assert-Migration ($result.Observation -eq 'Subject differs' -and $writes -eq $simulation.writes) "$kind mismatched subject and no writes"
}

