# Runs the generated smart group runbook and scripts against a simulated tenant. Run the Release desktop checks first.
$ErrorActionPreference = 'Stop'
$folder = Join-Path $PSScriptRoot 'bin/Release/net10.0-windows'
$tenant = '11111111-1111-1111-1111-111111111111'
$customers = 'aaaaaaaa-0000-0000-0000-000000000001'; $vendors = 'aaaaaaaa-0000-0000-0000-000000000002'
$field = 'extension_33333333333333333333333333333333_CustomerType'
$runArgs = @{TenantId=$tenant;ClientId=[guid]::NewGuid();CertificateName='test'}
$sim = @{}
function Assert-Smart($ok,$name) { if (!$ok) { throw $name }; "PASS $name" }
function Get-AutomationCertificate($Name) { @{NotAfter=(Get-Date).AddYears(1)} }
function Connect-MgGraph($TenantId,$ClientId,$Certificate,$ContextScope,[switch]$NoWelcome) { $sim.context = @{TenantId="$TenantId";ClientId="$ClientId";AuthType='AppOnly';Scopes=$sim.roles} }
function Disconnect-MgGraph { }
function Get-MgContext { $sim.context }
function New-Person($n,$type,$signIn='emailAddress',$issuer='example.org',$enabled=$true) {
    @{id="$n";accountEnabled=$enabled;userType='Member';identities=@(@{signInType=$signIn;issuer=$issuer});$field=$type}
}
function Reset-Tenant {
    $sim.writes = [Collections.Generic.List[string]]::new()
    $sim.missing = $false; $sim.hide = $false; $sim.badPage = $false; $sim.changed = $null; $sim.role = $false
    $sim.description = @{$customers='Portal access';$vendors=$null}
    $sim.users = @((New-Person c1 'customer'),(New-Person c2 ' Customer '),(New-Person v1 'Vendor'),(New-Person v2 'Vendor' 'federated' 'mail'),
        (New-Person blank $null),(New-Person admin 'Vendor' 'federated' 'ExternalAzureAD'),(New-Person off 'Vendor' 'emailAddress' 'example.org' $false))
    $sim.members = @{$customers=[Collections.Generic.List[string]]@('c2','v1','blank','off');$vendors=[Collections.Generic.List[string]]@()}
}
function Invoke-MgGraphRequest($Uri,$Method,$Body,$ContentType) {
    $path = $Uri.Substring('https://graph.microsoft.com/v1.0/'.Length)
    if ($path -eq '$batch') {
        $asked = @(($Body | ConvertFrom-Json).requests)
        if ($asked.Count -gt 20) { throw 'Too many requests in one batch' }
        return @{responses=@($asked | ForEach-Object {
            $sim.asked.Add($_.id)
            $kinds = $sim.methods[$_.id]
            if ($sim.busy -eq $_.id) { $sim.busy = $null; @{id=$_.id;status=429;headers=@{'Retry-After'='1'};body=@{error=@{}}} }
            elseif ($sim.denied -or $kinds -contains 'denied') { @{id=$_.id;status=403;body=@{error=@{}}} }
            else { @{id=$_.id;status=200;body=@{value=@($kinds | Where-Object { $_ } | ForEach-Object { @{id='1';'@odata.type'="#microsoft.graph.${_}AuthenticationMethod"} })}} }
        })}
    }
    if ($Method -ne 'GET') {
        $sim.writes.Add("$Method $path")
        $group = $path.Split('/')[1]
        if ($Method -eq 'DELETE') {
            if ($path -notmatch '^groups/[^/]+/members/[^/]+/\$ref$') { throw 'Deleted something other than a membership' }
            $null = $sim.members[$group].Remove($path.Split('/')[3])
        } else { $sim.members[$group].Add((($Body | ConvertFrom-Json).'@odata.id' -split '/')[-1]) }
        return
    }
    if ($path -like '*/extensionProperties*') { return @{value=@(if (!$sim.missing) { @{name=$field;dataType='String';targetObjects=@('User')} })} }
    if ($path -like '*/members?*') {
        return @{value=@($sim.members[$path.Split('/')[1]] | ForEach-Object { @{id=$_;'@odata.type'='#microsoft.graph.user'} }; @{id='app';'@odata.type'='#microsoft.graph.servicePrincipal'})}
    }
    if ($path -like 'groups/*') {
        $id = $path.Split('/')[1].Split('?')[0]
        return @{id=$id;displayName=@{$customers='Customers';$vendors='Vendors'}[$id];description=$sim.description[$id];securityEnabled=$true;mailEnabled=$false
            groupTypes=@();isAssignableToRole=$sim.role;onPremisesSyncEnabled=$null}
    }
    if ($path -like 'users/*') {
        $id = $path.Split('/')[1].Split('?')[0]
        $person = ($sim.users | Where-Object { $_.id -eq $id }).Clone()
        if ($sim.changed -eq $id) { $person[$field] = 'Customer' }
        return $person
    }
    if ($sim.badPage) { return @{'@odata.nextLink'='https://example.org/next';value=@($sim.users)} }
    @{value=@($sim.users | Where-Object { !$sim.hide -or $_.id -ne 'v1' })}
}
$runbook = Join-Path $folder SmartGroups.ps1
function Invoke-Runbook([switch]$Apply) {
    $extra = if ($Apply) { @{ApplyTo=$tenant} } else { @{} }
    $sim.error = ''
    try { $sim.rows = @(& $runbook @runArgs @extra 3>$null 6>$null) } catch { $sim.error = $_.Exception.Message }
}
Reset-Tenant
Invoke-Runbook
Assert-Smart (!$sim.error -and !$sim.writes.Count -and $sim.rows[0].Additions -eq 1 -and $sim.rows[0].Removals -eq 2 -and $sim.rows[0].Undecided -eq 1 -and $sim.rows[1].Additions -eq 2) "Preview counts match the app and write nothing $($sim.error)"
Invoke-Runbook -Apply
Assert-Smart (!$sim.error -and (($sim.members[$customers] | Sort-Object) -join ',') -eq 'blank,c1,c2' -and (($sim.members[$vendors] | Sort-Object) -join ',') -eq 'v1,v2') 'Both groups are updated and blank attributes are kept'
$count = $sim.writes.Count
Invoke-Runbook -Apply
Assert-Smart (!$sim.error -and $sim.writes.Count -eq $count) 'A second run changes nothing'

$sim.roles = @('User.Read.All','GroupMember.Read.All')
function Start-Sleep { }
Invoke-Runbook -Apply
Assert-Smart ($sim.error -like "*still doesn't include GroupMember.ReadWrite.All*" -and $sim.writes.Count -eq $count) 'Without the permission to change, the job stops before any change'
Invoke-Runbook
Assert-Smart (!$sim.error) 'Counting needs no permission to change'
$sim.roles = $null

$small = Join-Path $folder SmartGroupsSmall.ps1
(Get-Content $runbook -Raw).Replace('"RemoveLimit":10,','"RemoveLimit":1,') | Set-Content $small
$runbook = $small
Reset-Tenant
Invoke-Runbook -Apply
$until = [datetime]::UtcNow.AddDays(7).ToString('yyyy-MM-dd')
Assert-Smart ($sim.error.Contains('2 of 5 members would be removed. The limit is 1.') -and $sim.error.Contains("[#AllowRemovals:2 until $until]") -and
    $sim.members[$customers].Contains('v1') -and !$sim.members[$customers].Contains('c1')) "Over the limit fails with the exact approval text and adds nobody"
Assert-Smart ($sim.members[$vendors].Count -eq 2) 'Other groups are still updated'
$sim.description[$customers] = [regex]::Match($sim.error,'\[#AllowRemovals[^\]]+\]').Value
Invoke-Runbook -Apply
Assert-Smart (!$sim.error -and !$sim.members[$customers].Contains('v1') -and !($sim.writes -match '^PATCH')) 'Pasting that text approves the run and the runbook never edits it'
Reset-Tenant
$sim.description[$customers] = '[#AllowRemovals:2 until 2020-01-01]'
Invoke-Runbook -Apply
Assert-Smart ($sim.error -and $sim.members[$customers].Contains('v1')) 'An expired approval is ignored'

foreach ($case in 'missing','hide','badPage','role') {
    Reset-Tenant
    $sim.description[$customers] = '[#AllowRemovals:999 until 2999-01-01]'
    $sim[$case] = $true
    Invoke-Runbook -Apply
    Assert-Smart ($sim.error -and !$sim.writes.Count) "An approval never overrides: $case"
}
Reset-Tenant
$sim.description[$customers] = '[#AllowRemovals:999 until 2999-01-01]'
foreach ($person in $sim.users) { if ($person[$field] -like '*customer*') { $person[$field] = 'Other' } }
Invoke-Runbook -Apply
Assert-Smart ($sim.error -like '*Nobody matches*' -and $sim.members[$customers].Count -eq 4) 'An approval never empties a group nobody matches'
Reset-Tenant
$sim.description[$customers] = '[#AllowRemovals:9 until 2999-01-01]'
$sim.changed = 'v1'
Invoke-Runbook -Apply
Assert-Smart (!$sim.error -and !$sim.members[$vendors].Contains('v1') -and $sim.members[$customers].Contains('v1') -and !$sim.members[$customers].Contains('off')) 'Someone who changed during the run is left for the next one'
$sim.error = ''
try { & $runbook -TenantId ([guid]::NewGuid()) -ClientId $runArgs.ClientId -CertificateName test } catch { $sim.error = $_.Exception.Message }
Assert-Smart ($sim.error -like 'Unexpected external tenant*') 'The runbook only accepts its own tenant'

# The same job with a rule about MFA: vendors with an authenticator app.
$classic = $runbook
$runbook = Join-Path $folder SmartMfa.ps1
function Reset-Mfa {
    Reset-Tenant
    $sim.asked = [Collections.Generic.List[string]]::new()
    $sim.denied = $false; $sim.busy = 'v1'
    $sim.methods = @{c1=@('softwareOath');v1=@('password','softwareOath');v2=@('denied');off=@('email');blank=@('fido2')}
}
Reset-Mfa
Invoke-Runbook
Assert-Smart (!$sim.error -and (($sim.asked | Sort-Object) -join ',') -eq 'off,v1,v1,v2' -and $sim.rows[0].Additions -eq 0 -and $sim.rows[0].Removals -eq 2) "Methods are only read for people whose profile fits, and a busy answer is asked again $($sim.error)"
$sim.members[$customers].Add('v2')
$sim.members[$customers].Remove('v1') | Out-Null
Invoke-Runbook -Apply
Assert-Smart (!$sim.error -and (($sim.members[$customers] | Sort-Object) -join ',') -eq 'blank,v1,v2') 'An authenticator user is added and someone whose methods can not be read stays'
Reset-Mfa
$sim.denied = $true
Invoke-Runbook -Apply
Assert-Smart ($sim.error -like '*UserAuthenticationMethod.Read.All*' -and !$sim.writes.Count) 'Without access to methods the job stops and changes nothing'
$runbook = $classic

# The two decision functions are shared with the app. Compare their answers.
$tree = [Management.Automation.Language.Parser]::ParseFile($runbook,[ref]$null,[ref]$null)
$tree.FindAll({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -in 'Read-RemovalTag','Test-SmartRule' },$true) |
    ForEach-Object { . ([scriptblock]::Create($_.Extent.Text)) }
$bad = @(foreach ($case in Get-Content (Join-Path $folder tags.json) -Raw | ConvertFrom-Json) {
    $tag = Read-RemovalTag $case.Text
    if ($tag.Limit -ne $case.Limit -or [bool]$tag.Note -ne $case.Note) { $case.Text }
})
Assert-Smart (!$bad.Count) "The app and the runbook read tags the same way $bad"
$date = @([pscustomobject]@{Attribute='end';Type='String';Operator='Today or later'})
$today = [datetime]::UtcNow
$answers = foreach ($value in $today.ToString('yyyy-MM-dd'),$today.AddDays(-1).ToString('yyyy-MM-dd'),'','31/12/2999','2999-12-31T00:00:00Z') { Test-SmartRule @{end=$value} $date $false }
Assert-Smart (($answers -join ',') -eq 'Match,Outside,Unknown,Unknown,Unknown') 'The runbook reads end dates like the app'

foreach ($file in @(Get-ChildItem (Join-Path $folder handoff) -Recurse -Filter *.ps1) + (Get-Item (Join-Path $folder SmartScan.ps1),(Join-Path $folder SmartMfa.ps1))) {
    $errors = $null
    [void][Management.Automation.Language.Parser]::ParseFile($file.FullName,[ref]$null,[ref]$errors)
    if ($errors) { throw "$($file.Name): $($errors[0].Message)" }
}
$plain = Get-ChildItem (Join-Path $folder handoff) -Directory | Sort-Object Name | Select-Object -First 1
$needed = (Get-Command (Join-Path $plain Deploy.ps1)).Parameters
Assert-Smart ($needed.ContainsKey('HostTenant') -and $needed.ContainsKey('Region') -and $needed.HostTenant.Attributes.Mandatory -contains $true) 'The handoff script asks for the Azure details'

# Never load Az modules or reach Azure in a deployment test.
function Get-Module { 'mock' }
function Disable-AzContextAutosave {}
function Connect-AzAccount($Tenant,$Subscription) { $sim.host = "$Tenant"; $sim.subscription = "$Subscription" }
function Get-AzContext { @{Tenant=@{Id=$sim.host};Subscription=@{Id=$sim.subscription};Environment=@{Name='AzureCloud'}} }
function Get-AzAccessToken { @{Token=[securestring]::new()} }
function Start-Sleep {}
function Invoke-WebRequest($Uri,$Method,$Body) {
    if ($Method -eq 'PUT') {
        $sim.puts.Add($Uri)
        if ($Uri -like '*/draft/content*') { $sim.draft = [Text.Encoding]::UTF8.GetString($Body) }
        return @{StatusCode=201;Content='{}'}
    }
    if ($Uri -like '*/draft/content*') { return @{StatusCode=200;Content=$sim.draft} }
    if ($Uri -like '*/runbooks/*') { return @{StatusCode=404} }
    $json = switch -Wildcard ($Uri) {
        '*/providers/Microsoft.Automation[?]*' { '{"registrationState":"Registered"}'; break }
        '*/packages/*' { '{"properties":{"provisioningState":"Succeeded"}}'; break }
        '*/runtimeEnvironments/*' { '{"properties":{"runtime":{"language":"PowerShell","version":"7.4"}}}'; break }
        '*/automationAccounts/*' { '{"location":"East US"}'; break }
        default { '{"state":"Enabled"}' }
    }
    @{StatusCode=200;Content=$json}
}
$sim.puts = [Collections.Generic.List[string]]::new()
$azure = @{HostTenant=[guid]::NewGuid();Subscription=[guid]::NewGuid();ResourceGroup='identity-rg';Account='eeid-automation';Region='eastus'}
& (Join-Path $plain Deploy.ps1) @azure 6>$null
Assert-Smart (!$sim.puts.Count) 'Checking the Azure target changes nothing'
function Read-Host { "DRAFT $tenant" }
& (Join-Path $plain Deploy.ps1) @azure -ImportDraft 6>$null
$expected = (Get-Content (Join-Path $plain SmartGroups.ps1) -Raw).Trim() -replace "`r",''
Assert-Smart ($sim.puts.Count -eq 2 -and ($sim.draft.Trim() -replace "`r",'') -ceq $expected) 'The draft is exactly the reviewed runbook file'
