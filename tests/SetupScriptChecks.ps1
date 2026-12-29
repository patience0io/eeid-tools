# Imports a whole setup into an empty tenant with the exported script. Run the C# checks first. No network or modules required.
#Requires -Version 7.4
$ErrorActionPreference='Stop'
$folder=Join-Path $PSScriptRoot 'bin/Release/net10.0-windows'
$target='22222222-2222-2222-2222-222222222222'
$fake=@{writes=[Collections.Generic.List[object]]::new();refuse='';asked=[Collections.Generic.List[string]]::new();scopes=@();links=@{};forget=0}
function Assert-Check($ok,$label) {
    if (!$ok) { throw "FAIL $label" }
    Write-Host "PASS $label"
}
function Import-Module { param($Name,$MinimumVersion) }
function Connect-MgGraph {
    param($ClientId,$TenantId,$Scopes,$Environment,$ContextScope,[switch]$NoWelcome)
    $fake.session=@{AuthType='Delegated';TenantId=$TenantId;ClientId=$ClientId;Scopes=$Scopes}
    $fake.scopes=$Scopes
}
function Get-MgContext { $fake.session }
function Get-MgRequestContext { @{MaxRetry=0} }
function Set-MgRequestContext { param($MaxRetry) }
function Disconnect-MgGraph { $fake.session=$null }
function Start-Sleep { }
function Read-Host {
    param([Parameter(Position=0)]$Prompt,[switch]$AsSecureString)
    $fake.asked.Add($Prompt)
    if ($AsSecureString) { return ConvertTo-SecureString $(if ($Prompt -like '*address*') { 'https://hooks.contoso.com/token?code=NEW' } else { 'prod-secret' }) -AsPlainText -Force }
    if ($Prompt -like 'Type EMAIL POLICY*') { return 'EMAIL POLICY' }
    'contoso.onmicrosoft.com'
}
function Invoke-MgGraphRequest {
    param($Method,$Uri,$Body,$OutputType,$ContentType,[switch]$SkipHttpErrorCheck,$Headers,$InputFilePath)
    $response=[Net.Http.HttpResponseMessage]::new()
    $path=([uri]$Uri).AbsolutePath -replace '^/(v1.0|beta)/',''
    if ($Method -ne 'GET') {
        $fake.writes.Add([pscustomobject]@{Method=$Method;Path=$path;Body="$Body"})
        if ($fake.refuse -and "$Method $path" -match $fake.refuse) { $response.StatusCode=403; return $response }
        $response.StatusCode=if ($Method -eq 'POST') { 201 } else { 204 }
        $id=[string][guid]::NewGuid()
        # Entra can confirm a link and not keep it.
        if ($path -like '*includeApplications' -and $fake.forget -gt 0) { $fake.forget-- }
        elseif ($path -like '*includeApplications') { $fake.links[$path]+=@(($Body | ConvertFrom-Json).appId) }
        elseif ($path -eq 'identity/authenticationEventListeners') { $fake.links["$path/$id/conditions/applications/includeApplications"]=@(($Body | ConvertFrom-Json -Depth 20).conditions.applications.includeApplications.appId) }
        $response.Content=[Net.Http.StringContent]::new((@{id=$id;appId=[string][guid]::NewGuid()} | ConvertTo-Json))
        return $response
    }
    $data=switch -Regex ($path) {
        'includeApplications$' { @{value=@($fake.links[$path] | Where-Object { $_ } | ForEach-Object { @{appId=$_} })}; break }
        '^organization$' { @{value=@(@{id=$target;displayName='Contoso';tenantType='CIAM';verifiedDomains=@(@{name='contoso.onmicrosoft.com';isInitial=$true;isDefault=$true})})}; break }
        '/branding$' { $null; break }
        '/email$' { @{id='Email';state='enabled';allowExternalIdToUseEmailOtp='enabled';includeTargets=@()}; break }
        'identitySecurityDefaults' { @{isEnabled=$false}; break }
        'authenticationMethodsPolicy$' { @{authenticationMethodConfigurations=@()}; break }
        'signInIdentifiers' { @{'@odata.type'='#x';isEnabled=$false}; break }
        '^applications$' { @{value=@(@{id=[string][guid]::NewGuid();appId='33333333-3333-3333-3333-333333333333';displayName='b2c-extensions-app. Do not modify.'})}; break }
        '^identity/identityProviders$' { @{value=@(@{id='EmailPassword-OAUTH';displayName='Password'},@{id='EmailOtpSignup-OAUTH';displayName='Code'})}; break }
        default { @{value=@()} }
    }
    if ($null -eq $data) { $response.StatusCode=404 } else { $response.Content=[Net.Http.StringContent]::new(($data | ConvertTo-Json -Depth 9)) }
    return $response
}

$import=Join-Path $folder ImportConfigAll.ps1
$source=Join-Path $folder setup.json
$old=(Get-Content $source -Raw | ConvertFrom-Json -Depth 80)
$common=@{TenantId=$target;ClientId='44444444-4444-4444-4444-444444444444';Template=$source;AnswersPath=(Join-Path $folder answers.json)}
$plan=@(& $import @common)
Assert-Check (!$fake.writes.Count -and $plan.Count -gt 20 -and !@($plan | Where-Object Action -eq 'Manual').Count) 'The exported import shows the whole plan and sends nothing'
Assert-Check (!@($fake.scopes | Where-Object { $_ -like '*ReadWrite*' -and $_ -ne 'Policy.ReadWrite.ApplicationConfiguration' }).Count) 'A preview asks for no write access, except where Microsoft has no other'
$result=@(& $import @common -Apply)
$sent=$fake.writes | ForEach-Object { "$($_.Method) $($_.Path) $($_.Body)" }
$old.setup.applications.id+$old.setup.groups.id+$old.tenantId | ForEach-Object { if ($sent -match [regex]::Escape($_)) { throw "FAIL An ID of the other tenant was sent: $_" } }
Assert-Check (!($sent -match '\{\{')) 'Every new ID is filled in, and none of the other tenant is sent'
$open=@($result | Where-Object { $_.Result -notin '','Applied' })
Assert-Check (!$open.Count -and @($result | Where-Object Result -eq 'Applied').Count -gt 20) 'The exported script imports a whole setup'
Assert-Check (@($fake.asked | Where-Object { $_ -like 'Enter the*' }).Count -eq 2 -and ($sent -match 'prod-secret').Count -eq 1 -and !(($result | ConvertTo-Json -Depth 5) -match 'prod-secret|code=NEW')) 'Secrets are asked for once and never shown'
Assert-Check (($sent -match '"state":"enabledForReportingButNotEnforced"').Count -eq 1 -and !($sent -match '"state":"enabled","' -match 'conditionalAccess')) 'An imported policy only reports'
$fake.links=@{}
$fake.forget=2
$result=@(& $import @common -Apply)
Assert-Check (!@($result | Where-Object { $_.Result -notin '','Applied' }).Count -and @($fake.links.GetEnumerator() | Where-Object { $_.Key -like '*EventsFlows*' -and @($_.Value).Count -eq 1 }).Count -eq 2) 'A link that Entra did not keep is made again'
$fake.forget=99
$result=@(& $import @common -Apply 3>$null)
Assert-Check (($result | Where-Object Setting -eq 'Customers / App Customer portal').Result -eq 'Not linked') 'A link that Entra never shows is not called done'
$fake.forget=0
$fake.writes.Clear()
$fake.refuse='^POST applications$'
$result=@(& $import @common -Apply 3>$null)
Assert-Check (($result | Where-Object Setting -eq 'Customer portal').Result -eq 'Failed' -and ($result | Where-Object Setting -eq 'Customers / App Customer portal').Result -eq 'Skipped' -and
    ($result | Where-Object { $_.Setting -eq 'Customers' }).Result -eq 'Applied') 'A refused app skips only what needs it'
$file=Join-Path $folder ("all-"+[guid]::NewGuid()+".json")
& (Join-Path $folder ExportConfigAll.ps1) -TenantId $target -ClientId $common.ClientId -ExportPath $file
$saved=Get-Content $file -Raw | ConvertFrom-Json -Depth 80
Remove-Item $file
Assert-Check ($saved.version -eq 3 -and $saved.setup.PSObject.Properties.Name -contains 'applications' -and $saved.setup.PSObject.Properties.Name -contains 'policies' -and !@($saved.coverage | Where-Object state -ne 'Saved').Count) 'The exported export covers every part'
