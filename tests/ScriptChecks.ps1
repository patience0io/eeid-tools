# Run the C# checks in Release first. No network or installed modules required.
#Requires -Version 7.4
$ErrorActionPreference = 'Stop'
$folder = Join-Path $PSScriptRoot 'bin/Release/net10.0-windows'
$tenantGuid = '11111111-1111-1111-1111-111111111111'
$clientGuid = '22222222-2222-2222-2222-222222222222'
$params = @{ Csv=(Join-Path $folder fixture.csv); TenantId=$tenantGuid; ClientId=$clientGuid }
$simulation = @{}
$simulation.posts = 0
$simulation.session = $null
$simulation.exists = $false
$simulation.confirmation = 'wrong'
$simulation.retry = 3
$simulation.loseResponse = $false
$simulation.requests = 0
$simulation.patches = 0
$simulation.label = 'Original'
$prefix = 'extension_33333333333333333333333333333333_'
function Assert-Check($ok, $label) {
    if (!$ok) { throw "FAIL $label" }
    Write-Host "PASS $label"
}

# Shadow every Graph command, including import and interactive confirmation.
function Import-Module { param($Name,$MinimumVersion) }
function Connect-MgGraph {
    param($ClientId,$TenantId,$Scopes,$Environment,$ContextScope,[switch]$NoWelcome)
    $simulation.session = @{ AuthType='Delegated'; TenantId=$TenantId; ClientId=$ClientId; Scopes=$Scopes }
    $simulation.lastScopes = $Scopes
}
function Get-MgContext { $simulation.session }
function Disconnect-MgGraph { $simulation.session = $null }
function Get-MgRequestContext { @{ MaxRetry=$simulation.retry } }
function Set-MgRequestContext { param($MaxRetry) $simulation.retry = $MaxRetry }
function Read-Host {
    if ($args[0] -like 'Type RESET TESTED*') { return 'RESET TESTED' }
    if ($args[0] -like 'Type EMAIL POLICY*') { return $simulation.policyConfirm }
    if ($args[0] -like 'Type REMOVE*') { return $simulation.remove }
    $simulation.confirmation
}
function Invoke-MgGraphRequest {
    param($Method,$Uri,$Body,$OutputType,$ContentType,[switch]$SkipHttpErrorCheck,$Headers,$InputFilePath)
    $response = [Net.Http.HttpResponseMessage]::new()
    $simulation.requests++
    if ($simulation.configuration -and !$Uri.Contains('/organization?')) {
        return Invoke-ConfigurationFake $Method $Uri $Body $Headers $InputFilePath
    }
    if ($simulation.smart -and $Uri -notlike '*/organization?*') { return Invoke-SmartFake $Method $Uri $Body }
    if ($simulation.groups -and $Uri -notlike '*/organization?*') {
        return Invoke-GroupFake $Method $Uri $Body
    }
    if ($Uri -like '*/$batch') {
        $data=@{responses=@(foreach ($part in ($Body | ConvertFrom-Json -Depth 9).requests) {
            try {
                $one=Invoke-MgGraphRequest -Method $part.method -Uri ('https://graph.microsoft.com/v1.0'+$part.url) -Body ($part.body | ConvertTo-Json -Depth 9)
                @{id=$part.id;status=[int]$one.StatusCode;body=if($one.Content){$one.Content.ReadAsStringAsync().Result | ConvertFrom-Json}}
            } catch { if ($_.Exception.Message -ne 'Lost response') { throw } }
        })}
        $response.Content = [Net.Http.StringContent]::new(($data | ConvertTo-Json -Depth 9))
        return $response
    }
    if ($Method -eq 'PATCH') {
        $simulation.patches++
        $simulation.payload = $Body | ConvertFrom-Json
        $simulation.label = $simulation.payload.displayName
        $response.StatusCode = 204
        return $response
    } elseif ($Uri -like '*/extensionProperties') {
        $data = @{ '@odata.nextLink'="${Uri}?page=2"; value=@(
            @{name=$prefix+'Level'; dataType='Integer'; targetObjects=@('User')}
        )}
    } elseif ($Uri -like '*/extensionProperties?page=2') {
        $data = @{ value=@(
            @{name=$prefix+'Preferred'; dataType='Boolean'; targetObjects=@('User')}
        )}
    } elseif ($Uri -like '*/users/*') {
        $simulation.profileReads++
        $data = @{id=$clientGuid;displayName=$simulation.label;city='Boston';employeeId='0001'}
        if ($simulation.concurrent -and $simulation.profileReads -gt 1) { $data.displayName = 'Another edit' }
        if ($simulation.payload.employeeId) {
            $data.employeeId = $simulation.payload.employeeId
            $data[$prefix+'Level'] = 0
            $data[$prefix+'Preferred'] = $false
        }
    } elseif ($Method -eq 'POST') {
        $simulation.posts++
        $simulation.exists = $true
        if ($simulation.loseResponse) { throw 'Lost response' }
        $payload = $Body | ConvertFrom-Json
        if ($payload.displayName -ne 'Lee, Kai' -or $payload.identities[0].issuerAssignedId -ne 'kai@example.org' -or
            $simulation.session.Scopes -notcontains 'User.Create' -or !$payload.passwordProfile.password) { throw 'Incorrect payload' }
        $simulation.created = $payload
        $data = @{ id=$clientGuid }
    } elseif ($Uri -like '*/organization?*') {
        $data = @{ value=@(@{ id=$tenantGuid; displayName='Test'; tenantType='CIAM'
            verifiedDomains=@(@{isDefault=$true;name='example.onmicrosoft.com'}) }) }
    } elseif ($Uri -like '*/identityProviders') {
        if ($simulation.session.Scopes -contains 'User.Create') { throw 'Excessive scopes' }
        $data = @{ value=@(@{id='EmailOtpSignup-OAUTH';identityProviderType='EmailOTP'}) }
    } elseif ($Uri -like '*/users?*') {
        $data = @{value=@()}
        if ($simulation.exists) { $data.value=@(@{id=$clientGuid}) }
    } else { throw 'Unexpected path' }
    $response.Content = [Net.Http.StringContent]::new(($data | ConvertTo-Json -Depth 6))
    return $response
}

foreach ($path in Get-ChildItem -LiteralPath $folder -Filter '*.ps1') {
    $errors = $null
    $null = [Management.Automation.Language.Parser]::ParseFile($path.FullName, [ref]$null, [ref]$errors)
    Assert-Check (!$errors) "Parse $($path.Name)"
}
$details = Join-Path $folder TenantDetails.ps1
$offline = & $details -ValidateOnly
Assert-Check ($offline.ExpectedTenant -eq $tenantGuid -and !$simulation.session -and !$simulation.requests) 'Tenant-only offline validation'
$result = & $details -TenantId $tenantGuid -ClientId $clientGuid
Assert-Check ($result.DefaultIssuer -eq 'example.onmicrosoft.com' -and $result.TenantId -eq $tenantGuid -and
    $result.DisplayName -eq 'Test' -and $simulation.requests -eq 1 -and !$simulation.posts) 'Tenant export reads only organization'
Assert-Check (($simulation.lastScopes -join ',') -eq 'Organization.Read.All') 'No user permissions for tenant details'
$provision = Join-Path $folder Provision.ps1
$single = & (Join-Path $folder single.ps1) -ValidateOnly -Csv (Join-Path $folder single.csv)
Assert-Check ($single.Status -eq 'Unchecked') 'Email only with no exclusions'
$result = & $provision -ValidateOnly -Csv $params.Csv
Assert-Check ($result.Count -eq 4 -and $result[1].Status -eq 'Excluded') 'Local check and exclusions'
try { & $provision -Csv $PSCommandPath -ValidateOnly; throw 'Unexpected success' }
catch { Assert-Check ($_.Exception.Message -like 'CSV changed*') 'Reject different input' }
try { & $provision -Csv $params.Csv -TenantId $clientGuid -ClientId $clientGuid; throw 'Unexpected success' }
catch { Assert-Check ($_.Exception.Message -like 'Tenant differs*') 'Reject changed tenant' }
$result = & (Join-Path $folder ToOtp.ps1) @params
Assert-Check ($result[0].Status -eq 'Sign-up') 'Email OTP flow matched'
$result = & (Join-Path $folder ToPassword.ps1) @params
Assert-Check ($result[0].Status -eq 'Check flow') 'Password provider missing'
$result = & $provision @params
Assert-Check ($result[0].Status -eq 'Ready' -and !$simulation.posts) 'Default is preview'
$result = & $provision @params -Apply
Assert-Check (!$simulation.posts) 'Wrong domain blocks creation'
$simulation.confirmation = 'example.onmicrosoft.com'
$result = & $provision @params -Apply
Assert-Check ($result[0].Status -eq 'Created' -and $simulation.posts -eq 1) 'Confirmed creation'
$result = & $provision @params -Apply
Assert-Check ($result[0].Status -eq 'Existing' -and $simulation.posts -eq 1) 'Rerun skips existing'
$result = & (Join-Path $folder ToPassword.ps1) @params
Assert-Check ($result[0].Status -eq 'Review' -and $simulation.posts -eq 1) 'Email-only review never converts'
$simulation.exists = $false
$simulation.loseResponse = $true
$result = & $provision @params -Apply
Assert-Check ($result[0].Status -eq 'Created' -and $result[0].UserId -eq $clientGuid -and $simulation.posts -eq 2) 'An uncertain creation is looked up, not repeated'
Assert-Check ($simulation.retry -eq 3 -and !$simulation.session) 'Session cleanup'
$simulation.loseResponse = $false
$simulation.exists = $false
$details = Join-Path $folder Details.ps1
$detailParams = @{ Csv=(Join-Path $folder details.csv); TenantId=$tenantGuid; ClientId=$clientGuid }
$inExcel = [IO.File]::Open($detailParams.Csv,'Open','ReadWrite','Read')
try { $result = & $details @detailParams -Apply } finally { $inExcel.Dispose() }
Assert-Check ($result.Status -eq 'Created' -and $simulation.posts -eq 3 -and $simulation.created.department -ceq 'Sales' -and
    $simulation.created.($prefix+'Level') -is [long] -and $simulation.created.($prefix+'Level') -eq 4 -and
    $simulation.created.PSObject.Properties.Name -notcontains ($prefix+'Preferred') -and $simulation.lastScopes -contains 'Application.Read.All') 'New account with other details from a file open in Excel'
$update = Join-Path $folder Update.ps1
$simulation.exists = $true
$result = & $update @params
Assert-Check ($result[0].Status -eq 'Ready' -and $result[0].After -eq 'Lee, Kai' -and
    $simulation.lastScopes -notcontains 'Application.Read.All' -and $simulation.lastScopes -notcontains 'User.ReadUpdate.All') 'Mapped email lookup and read-only update preview'
$simulation.confirmation = 'wrong'
$result = & $update @params -Apply
Assert-Check (!$simulation.patches) 'Wrong tenant confirmation prevents PATCH'
$simulation.confirmation = 'example.onmicrosoft.com'
$simulation.profileReads = 0
$simulation.concurrent = $true
$result = & $update @params -Apply
Assert-Check ($result[0].Status -eq 'Conflict' -and !$simulation.patches) 'Changed value blocks patch'
$simulation.concurrent = $false
$typed = Join-Path $folder typed.ps1
$params.Csv = Join-Path $folder profiles.csv
$result = & $typed @params -Apply
Assert-Check ($result.Count -eq 4 -and $result[0].Status -eq 'Updated' -and $simulation.patches -eq 1 -and
    $simulation.lastScopes -contains 'User.ReadUpdate.All' -and $simulation.lastScopes -contains 'Application.Read.All') 'Typed update confirmed'
$body = $simulation.payload
Assert-Check ($body.employeeId -ceq '0007' -and $body.($prefix+'Level') -is [long] -and $body.($prefix+'Preferred') -is [bool] -and
    !$body.($prefix+'Preferred') -and $body.PSObject.Properties.Name -notcontains 'city' -and $body.PSObject.Properties.Name -notcontains 'givenName') 'Only changed properties and correct types'
$result = & $typed @params -Apply
Assert-Check ($result.Status -eq 'Unchanged' -and $simulation.patches -eq 1) 'Repeat import skips unchanged profile'


function Invoke-GroupFake($Method,$Uri,$Body) {
    $response = [Net.Http.HttpResponseMessage]::new()
    $path = $Uri.Substring('https://graph.microsoft.com/v1.0/'.Length)
    if ($Method -eq 'POST' -and $path -eq 'groups') {
        $groupBody = $Body | ConvertFrom-Json
        if ($groupBody.mailEnabled -or !$groupBody.securityEnabled -or $groupBody.groupTypes.Count -or $groupBody.displayName -notin @("Ops team's group","West","East")) { throw 'Bad group payload' }
        $simulation.groupNames += @($groupBody.mailNickname)
        $simulation.created = $true
        $response.StatusCode = 201
        $data = @{id=$testGroup}
    } elseif ($Method -ne 'GET') {
        $simulation.writes.Add($path)
        if ($Method -eq 'POST' -and $path -ceq ('groups/'+$secondGroup+'/members/$ref')) {
            $id = ($Body | ConvertFrom-Json).'@odata.id'.Split('/')[-1]
            $simulation.secondMembers[$id]=$true
        } elseif ($Method -eq 'DELETE' -and $path -match "^groups/$secondGroup/members/([0-9a-f-]+)/\`$ref$") {
            $simulation.secondMembers.Remove($Matches[1])
        } elseif ($Method -eq 'POST' -and $path -ceq ('groups/'+$testGroup+'/members/$ref')) {
            if ($simulation.failure) { throw 'Ambiguous write' }
            $id = ($Body | ConvertFrom-Json).'@odata.id'.Split('/')[-1]
            $simulation.members[$id] = $true
        } elseif ($Method -eq 'DELETE' -and $path -match '/members/([0-9a-f-]+)/\$ref$') {
            $simulation.members.Remove($Matches[1])
        } else { throw 'Unexpected group mutation' }
        $response.StatusCode = 204
        return $response
    } elseif ($path.StartsWith('groups?')) {
        $data = @{value=@()}
        foreach ($alias in $simulation.groupNames) {
            if ($path.Contains($alias)) { $data.value = @(@{id=$testGroup}) }
        }
    } elseif ($path.StartsWith("groups/$secondGroup/members?")) {
        $data=@{value=@($simulation.secondMembers.Keys | ForEach-Object { @{id=$_} })}
    } elseif ($path.StartsWith("groups/${secondGroup}?")) {
        $data=@{id=$secondGroup;displayName='Engineering';mailEnabled=$false;securityEnabled=$true
            groupTypes=@();isAssignableToRole=$false;onPremisesSyncEnabled=$null}
    } elseif ($path.StartsWith("groups/$testGroup/members?")) {
        if ($path.EndsWith('page=2')) {
            $data = @{value=@($simulation.members.Keys | ForEach-Object { @{id=$_} })}
        } else {
            $next="https://graph.microsoft.com/v1.0/groups/$testGroup/members?page=2"
            if ($simulation.badPage) { $next = 'https://example.org/other' }
            $data = @{value=@();'@odata.nextLink'=$next}
        }
    } elseif ($path.StartsWith("groups/${testGroup}?")) {
        $data = @{id=$testGroup;displayName='Operations';mailEnabled=$false;securityEnabled=$true
            groupTypes=@();isAssignableToRole=$simulation.role;onPremisesSyncEnabled=$null}
    } elseif ($path.StartsWith('users/')) {
        $id = $path.Split('/')[1].Split('?')[0]
        $data = $simulation.people[$id]
    } elseif ($path -eq 'users?page=2') {
        $data = @{value=@($simulation.people[$first])}
    } elseif ($path.StartsWith('users?')) {
        $data = @{value=@($simulation.people[$second]);'@odata.nextLink'='https://graph.microsoft.com/v1.0/users?page=2'}
    } else { throw 'Unexpected read' }
    $response.Content = [Net.Http.StringContent]::new(($data | ConvertTo-Json -Depth 8))
    return $response
}
$simulation.groups = $true
$simulation.writes = [Collections.Generic.List[string]]::new()
$testGroup = 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa'
$secondGroup = 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb'
$first,$second,$third = (Import-Csv (Join-Path $folder group.csv)).ObjectId
$simulation.people = @{}
foreach ($id in @($first,$second,$third)) {
    $simulation.people[$id] = @{ id=$id;displayName=$id;accountEnabled=$true;userType='Member';identities=@(@{signInType='emailAddress'}) }
}
$simulation.people[$first].department = 'ops'
$simulation.people[$second].department = 'Research'
$simulation.members = @{$second=$true;$third=$true}
$simulation.role = $false
$simulation.confirmation = 'example.onmicrosoft.com'
$baseArgs = @{TenantId=$tenantGuid;ClientId=$clientGuid}
$params.Csv = Join-Path $folder group.csv
$simulation.groupNames=@()
$create = Join-Path $folder CreateGroup.ps1
$scoped = Join-Path $folder Scoped.ps1
$add = Join-Path $folder AddMembers.ps1
$remove = Join-Path $folder RemoveMembers.ps1
$scan = Join-Path $folder Reconcile.ps1
Assert-Check (!(Select-String -Path $add,$scan -Pattern '-Method DELETE')) 'No removal command in additive exports'
$result = & $create @baseArgs -Apply
Assert-Check ($result.Status -eq 'Completed' -and $simulation.created) 'Create assigned security group'
$result = & $create @baseArgs -Apply
Assert-Check ($result.Status -eq 'Blocked') 'Reject duplicate group'
$bulk=Join-Path $folder BulkGroups.ps1
$result = & $bulk @baseArgs -Apply
Assert-Check (($result.Status -join ',') -eq 'Blocked,Completed,Completed' -and ($simulation.groupNames -join ',') -eq 'ops-demo,west,east') 'Bulk groups skip conflicts and create each eligible row'
$result = & $bulk @baseArgs -Apply
Assert-Check (($result.Status -join ',') -eq 'Blocked,Blocked,Blocked' -and $simulation.groupNames.Count -eq 3) 'Bulk group replay creates nothing'
$result = & $scan @baseArgs
Assert-Check ($result.UserId -eq $first -and $result.Action -eq 'Add' -and !$simulation.writes.Count) 'Paged add-only rule'
$simulation.role = $true
try { & $scoped @params -Apply; throw 'Unexpected success' }
catch { Assert-Check ($_.Exception.Message -like 'Graph operation stopped*' -and !$simulation.writes.Count) 'Protected group refused' }
$simulation.role = $false
$simulation.badPage = $true
try { & $scoped @params -Apply; throw 'Unexpected success' }
catch { Assert-Check ($_.Exception.Message -like 'Graph operation stopped*' -and !$simulation.writes.Count) 'Unexpected page rejected' }
$simulation.badPage = $false
$result = & $scoped @params -Apply
Assert-Check (!$simulation.writes.Count -and ($result.Action -join ',') -eq 'Add,Remove,Unknown') 'Removal confirmation required'
$simulation.remove = 'REMOVE 1'
$simulation.failure = $true
$result = & $scoped @params -Apply
Assert-Check ($simulation.writes.Count -eq 1 -and $result[1].Status -eq 'Not run') 'Stop before removal on uncertain addition'
$simulation.failure = $false
$result = & $scoped @params -Apply
Assert-Check ($result[1].Status -eq 'Completed' -and $simulation.members[$first] -and !$simulation.members[$second] -and $simulation.members[$third]) 'Reconcile within explicit scope'
$result = & $scoped @params -Apply
Assert-Check ($simulation.writes.Count -eq 3) 'Group replay unchanged'
$result = & $add @params -Apply
Assert-Check ($simulation.members.Count -eq 3) 'Bulk membership additions'
$simulation.remove = 'REMOVE 3'
$result = & $remove @params -Apply
Assert-Check (!$simulation.members.Count -and $simulation.writes[-1].EndsWith('/$ref')) 'Remove only membership references'
$simulation.secondMembers=@{$first=$true}
$result = & (Join-Path $folder MultiAddMembers.ps1) @params -Apply
Assert-Check ($result.Count -eq 6 -and $simulation.members.Count -eq 3 -and $simulation.secondMembers.Count -eq 3) 'Multiple group targets from one CSV'
$result = & (Join-Path $folder MultiRemoveMembers.ps1) @params -Apply
Assert-Check ($simulation.members.Count -eq 3 -and $simulation.secondMembers.Count -eq 3) 'Single-group confirmation insufficient for combined removals'
$simulation.remove='REMOVE 6'
$result = & (Join-Path $folder MultiRemoveMembers.ps1) @params -Apply
Assert-Check (!$simulation.members.Count -and !$simulation.secondMembers.Count) 'Multi-group removal uses each membership reference'

# The exported smart group script: two groups, one user scan, with removals.
$smart=@{first='aaaaaaaa-0000-0000-0000-000000000001';second='aaaaaaaa-0000-0000-0000-000000000002';writes=[Collections.Generic.List[string]]::new();hidden=''}
$smart.users=@{}
foreach ($item in @(@(1,'customer','emailAddress',$true),@(2,' Customer ','emailAddress',$true),@(3,'Vendor','emailAddress',$true),@(4,$null,'emailAddress',$true),
    @(5,'Vendor','federated',$true),@(6,'Vendor','emailAddress',$false))) {
    $id="00000000-0000-0000-0000-00000000000$($item[0])"
    $smart.users[$id]=@{id=$id;displayName="Person $($item[0])";accountEnabled=$item[3];userType='Member'
        identities=@(@{signInType=$item[2];issuer=if($item[2] -eq 'federated'){'ExternalAzureAD'}else{'example.org'}});($prefix+'CustomerType')=$item[1]}
}
$smart.members=@{$smart.first=[Collections.Generic.List[string]]@(2,3,4,6 | ForEach-Object { "00000000-0000-0000-0000-00000000000$_" });$smart.second=[Collections.Generic.List[string]]@()}
$simulation.smart=$smart
function Invoke-SmartFake($Method,$Uri,$Body) {
    $response=[Net.Http.HttpResponseMessage]::new()
    $path=$Uri.Substring('https://graph.microsoft.com/v1.0/'.Length)
    $fake=$simulation.smart
    $parts=$path.Split('?')[0].Split('/')
    if ($path -eq '$batch') {
        return @{responses=@(($Body | ConvertFrom-Json).requests | ForEach-Object {
            $fake.asked.Add($_.id)
            $kind=$fake.methods[[int]"$($_.id[-1])"]
            if ($kind -eq 'denied') { @{id=$_.id;status=403} } else { @{id=$_.id;status=200;body=@{value=@(@{'@odata.type'="#microsoft.graph.${kind}AuthenticationMethod"})}} }
        })}
    }
    if ($Method -ne 'GET') {
        $fake.writes.Add("$Method $path")
        if ($Method -eq 'DELETE' -and $path -match '^groups/[^/]+/members/[^/]+/\$ref$') { $null=$fake.members[$parts[1]].Remove($parts[3]) }
        elseif ($Method -eq 'POST' -and $path -match '^groups/[^/]+/members/\$ref$') { $fake.members[$parts[1]].Add((($Body | ConvertFrom-Json).'@odata.id' -split '/')[-1]) }
        else { throw 'Unexpected smart group write' }
        $response.StatusCode=204
        return $response
    }
    $data=if ($path -like '*/extensionProperties*') { @{value=@(@{name=$prefix+'CustomerType';dataType='String';targetObjects=@('User')})} }
        elseif ($path -like 'groups/*/members?*') { @{value=@($fake.members[$parts[1]] | ForEach-Object { @{id=$_;'@odata.type'='#microsoft.graph.user'} })} }
        elseif ($path -like 'groups/*') { @{id=$parts[1];displayName='Smart';securityEnabled=$true;mailEnabled=$false;groupTypes=@();isAssignableToRole=$false;onPremisesSyncEnabled=$null} }
        elseif ($path -like 'users?*') { @{value=@($fake.users.Values | Where-Object { !$fake.hidden -or !$_.id.EndsWith($fake.hidden) })} }
        else { throw 'Unexpected smart group read' }
    $response.Content=[Net.Http.StringContent]::new(($data | ConvertTo-Json -Depth 8))
    return $response
}
$scan=Join-Path $folder SmartScan.ps1
$result=@(& $scan @baseArgs)
function Get-Actions($Rows,$Group) { ($Rows | Where-Object { "$($_.GroupId)" -eq $Group -and $_.Action -ne 'Skip' } | Sort-Object UserId | ForEach-Object { $_.Action+"$($_.UserId)"[-1] }) -join ' ' }
Assert-Check ((Get-Actions $result $smart.first) -eq 'Add1 Keep2 Remove3 Unknown4 Remove6' -and (Get-Actions $result $smart.second) -eq 'Add3 Unknown4' -and !$smart.writes.Count) 'Exported smart group script makes the same decisions as the app'
$smart.hidden='3'
try { $null=& $scan @baseArgs -Apply; throw 'Unexpected success' }
catch { Assert-Check ($_.Exception.Message -ne 'Unexpected success' -and !$smart.writes.Count) 'Exported script stops when a member is missing from the user list' }
$smart.hidden=''
$simulation.remove='REMOVE 1'
$null=& $scan @baseArgs -Apply
Assert-Check (!$smart.writes.Count) 'Exported removals need the exact count'
$simulation.remove='REMOVE 2'
$result=@(& $scan @baseArgs -Apply)
Assert-Check (($smart.writes -join ' ') -match '^POST \S+ POST \S+ DELETE \S+ DELETE \S+$' -and (($smart.members[$smart.first] | ForEach-Object { $_[-1] } | Sort-Object) -join '') -eq '124' -and
    ($smart.members[$smart.second] -join '').EndsWith('3')) 'Exported script updates both groups, additions first'
$null=& $scan @baseArgs -Apply
Assert-Check ($smart.writes.Count -eq 4) 'Exported smart group script changes nothing on a second run'

# The same script with a rule about MFA: vendors with an authenticator app.
$smart.writes.Clear()
$smart.asked=[Collections.Generic.List[string]]::new()
$smart.members[$smart.first]=[Collections.Generic.List[string]]@(2,3,4,6 | ForEach-Object { "00000000-0000-0000-0000-00000000000$_" })
$smart.methods=@{3='softwareOath';6='password'}
$scan=Join-Path $folder SmartMfaScan.ps1
$result=@(& $scan @baseArgs)
Assert-Check ((Get-Actions $result $smart.first) -eq 'Remove2 Keep3 Unknown4 Remove6' -and (($smart.asked | ForEach-Object { $_[-1] } | Sort-Object) -join '') -eq '36' -and !$smart.writes.Count) 'Exported MFA rule reads methods only for people whose profile fits'
$smart.methods[3]='denied'; $smart.methods[6]='softwareOath'
$result=@(& $scan @baseArgs)
Assert-Check ((Get-Actions $result $smart.first) -eq 'Remove2 Unknown3 Unknown4 Keep6') 'Exported MFA rule keeps someone whose methods can not be read'
$simulation.smart=$null

function Invoke-ConfigurationFake($Method,$Uri,$Body,$Headers,$InputFilePath) {
    $response = [Net.Http.HttpResponseMessage]::new()
    if ($Uri.EndsWith('/branding') -and $Headers['Accept-Language'] -ne '0') { throw 'Missing locale' }
    if ($Method -eq 'PUT') {
        $simulation.asset=[IO.File]::ReadAllText($InputFilePath)
        $response.StatusCode=204
        return $response
    } elseif ($Method -ne 'GET') {
        $simulation.changes.Add(@{Path=$Uri;Body=($Body | ConvertFrom-Json)})
        if ($Method -eq 'POST' -and !$Uri.EndsWith('/$ref')) { $response.StatusCode=201; $response.Content=[Net.Http.StringContent]::new((@{id=[string][guid]::NewGuid()} | ConvertTo-Json)) }
        else { $response.StatusCode=204 }
        return $response
    } elseif ($Uri.EndsWith('/branding')) {
        $simulation.brandReads++
        $data = @{backgroundColor='#112233';signInPageText='Test tenant';customCSSRelativeUrl='styles'}
        if ($simulation.stale -and $simulation.brandReads -gt 1) { $data.backgroundColor='#999999' }
    } elseif ($Uri.EndsWith('/branding/localizations')) {
        $data=@{value=@(@{id='0'},@{id='fr-FR'})}
    } elseif ($Uri.EndsWith('/localizations/0/customCSS')) {
        $response.Content=[Net.Http.StringContent]::new('body { color: navy; }')
        return $response
    } elseif ($Uri.EndsWith('/localizations/fr-FR')) {
        $data=@{id='fr-FR';signInPageText='Bienvenue'}
    } elseif ($Uri.Contains('/branding/localizations/')) {
        $response.StatusCode=404
        return $response
    } elseif ($Uri.EndsWith('/includeApplications')) {
        # An import looks up the links it made.
        $data=@{value=@($simulation.changes | Where-Object Path -eq $Uri | ForEach-Object { @{appId=$_.Body.appId} })}
    } elseif ($Uri.EndsWith('/attributes')) {
        $data=@{value=@()}
    } elseif ($Uri.EndsWith('/authenticationEventsFlows') -or $Uri.EndsWith('/55555555-5555-5555-5555-555555555555')) {
        $data = @{value=@(@{
            '@odata.type'='#microsoft.graph.externalUsersSelfServiceSignUpEventsFlow'
            id='55555555-5555-5555-5555-555555555555'
            displayName='Customers'
            conditions=@{secret='DO_NOT_EXPORT'}
            onAuthenticationMethodLoadStart=@{identityProviders=@(@{id='EmailPassword-OAUTH'})}
            onInteractiveAuthFlowStart=@{isSignUpAllowed=$true}
        })}
        if (!$Uri.EndsWith('/authenticationEventsFlows')) { $data=$data.value[0]; $data.onAttributeCollection=@{custom='retained'} }
    } elseif ($Uri.EndsWith('/email')) {
        $data = @{state='disabled';allowExternalIdToUseEmailOtp='default';includeTargets=@('all_users')}
    } elseif ($Uri -like '*/v1.0/applications[?]*') {
        $data = @{value=@(@{appId='55555555-5555-5555-5555-555555555555';displayName='Customer portal'})}
    } elseif ($Uri -like '*/identity/userFlowAttributes*' -or $Uri -like '*/identity/identityProviders*') {
        $data = @{value=@()}
    } else { throw "Unexpected read $Uri" }
    $response.Content = [Net.Http.StringContent]::new(($data | ConvertTo-Json -Depth 8))
    return $response
}
$simulation.groups=$false
$simulation.configuration=$true
$simulation.changes=[Collections.Generic.List[object]]::new()
$sourceFile = Join-Path $folder source.json
$targetFile = Join-Path $folder destination.json
$export = Join-Path $folder ExportConfig.ps1
$import = Join-Path $folder ImportConfig.ps1
$beforeReads = $simulation.requests
$writable='Update','Create','Create basic','Upload','Create locale','Create flow','Add attribute','Add'
$result = & $import -Template $sourceFile -CompareWith $targetFile
Assert-Check ((@($result | Where-Object Action -in $writable | ForEach-Object Setting | Sort-Object) -join '|') -eq
    'Customers / onInteractiveAuthFlowStart|Default / backgroundColor|Default / usernameHintText|Registration|state' -and $simulation.requests -eq $beforeReads) 'Offline cross-tenant comparison'
$other=Join-Path $folder 'other-format.json'
'{"version":1,"tenantId":"22222222-2222-2222-2222-222222222222","tenantName":"Other","flows":[]}' | Set-Content $other
try { & $import -Template $other -CompareWith $targetFile; throw 'Other format accepted' }
catch { Assert-Check ($_.Exception.Message -like 'Not a backup*' -or $_.Exception.InnerException.Message -like 'Not a backup*') 'A snapshot in another format is refused' }
$testPath = Join-Path $folder ("capture-"+[guid]::NewGuid()+".json")
& $export @baseArgs -ExportPath $testPath
$raw=Get-Content $testPath -Raw
Assert-Check ($raw -notmatch 'DO_NOT_EXPORT' -and $raw.Contains('55555555') -and $raw.Contains('retained') -and $raw.Contains('Bienvenue') -and $raw.Contains('sha256') -and $simulation.lastScopes -notcontains 'EventListener.ReadWrite.All') 'Detailed configuration snapshot'
$result = & $import @baseArgs -Template $sourceFile
$planned=@($result | Where-Object Action -in $writable)
Assert-Check ($planned.Count -ge 5 -and !$simulation.changes.Count) 'Live comparison preview only'
$result = & $import @baseArgs -Template $sourceFile -Apply
Assert-Check (!$simulation.changes.Count) 'Require typed email policy confirmation'
$simulation.policyConfirm = 'EMAIL POLICY'
$simulation.stale=$true
$simulation.brandReads=0
try { & $import @baseArgs -Template $sourceFile -Apply; throw 'Stale plan accepted' }
catch { Assert-Check (!$simulation.changes.Count -and $_.Exception.Message -like 'Graph operation stopped*') 'Changed target blocked' }
$simulation.stale=$false
$result = & $import @baseArgs -Template $sourceFile -Apply
Assert-Check ($simulation.changes.Count -eq @($planned | Where-Object Action -ne 'Upload').Count -and @($result | Where-Object Result -eq 'Applied').Count -eq $planned.Count) 'Apply the reviewed settings'
$created=@($simulation.changes | Where-Object { $_.Path.EndsWith('/authenticationEventsFlows') })
Assert-Check (@($simulation.changes | Where-Object { $_.Path.EndsWith('/55555555-5555-5555-5555-555555555555') }).Count -eq 2 -and $created.Count -eq 1 -and $created[0].Body.displayName -eq 'Registration' -and !$created[0].Body.conditions) 'Flow writes use target IDs and no app bindings'
$result = & $import @baseArgs -Template $sourceFile -Areas branding
Assert-Check (!@($result | Where-Object Area -ne 'Branding').Count -and ($simulation.lastScopes -join ',') -eq 'Organization.Read.All') 'Selective capture minimizes consent'
$result = & $import @baseArgs -Template $testPath
Assert-Check (!@($result | Where-Object Action -in $writable).Count) 'Snapshot round trip is a no-op'
$edited=$raw | ConvertFrom-Json
$edited.branding.localizations[0].signInPageText='Bonjour'
$edited.flows[0].displayName='Renamed'
$bytes=[Text.Encoding]::UTF8.GetBytes('body { color: teal; }')
$edited.branding.assets[0].base64=[Convert]::ToBase64String($bytes)
$edited.branding.assets[0].sha256=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
$editedPath=Join-Path $folder edited.json
$edited | ConvertTo-Json -Depth 60 | Set-Content $editedPath
$backupPath=Join-Path $folder ("backup-"+[guid]::NewGuid()+".json")
$result=& $import @baseArgs -Template $editedPath -BackupPath $backupPath -Apply
Assert-Check (($result | Where-Object Result -eq 'Applied').Count -eq 3 -and $simulation.asset -eq 'body { color: teal; }' -and
    (Get-Content $backupPath -Raw).Contains('Bienvenue')) 'Snapshot restores localization, CSS and flow name after backup'
$result=& $import -Template (Join-Path $folder detailed.json) -CompareWith $testPath
Assert-Check (@($result | Where-Object Action -eq 'Upload').Count -eq 2) 'PowerShell compares detailed desktop snapshots'

