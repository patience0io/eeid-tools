#Requires -Version 7.4
# Run the desktop Release tests to create this fixture. Graph calls are simulated.
$ErrorActionPreference='Stop'
$file=Join-Path $PSScriptRoot 'bin/Release/net10.0-windows/MailApp.ps1'
$sim=@{
    tenant='44444444-4444-4444-4444-444444444444';graph='11111111-1111-1111-1111-111111111111';app='22222222-2222-2222-2222-222222222222'
    send='e383f46e-2787-4529-855e-0e479a3ffac0';shared='a367ab51-6b49-43bf-a716-a1fb06d2a174'
}
function Reset-Tenant {$sim.writes=@();$sim.apps=@();$sim.enterprises=@();$sim.answer='contoso.com';$sim.type='AAD';$sim.slow=0;$sim.stop='';$sim.waits=0;$sim.switch=$false;$sim.context=$sim.tenant}
function Import-Module($Name){}
function Connect-MgGraph($TenantId,$Scopes,$ContextScope,[switch]$NoWelcome){$sim.scopes=$Scopes;$sim.session=@{AuthType='Delegated';TenantId=$sim.context}}
function Disconnect-MgGraph {$sim.session=$null}
function Get-MgContext {$sim.session}
function Start-Sleep($Seconds){$sim.waits++}
function Read-Host($Prompt){if($sim.switch){$sim.apps=@(New-App)};$sim.answer}
function New-App {
    @{id='app-object';appId=$sim.app;displayName='EEID Tools - Customer emails';signInAudience='AzureADMyOrg';publicClient=@{redirectUris=@('http://localhost')};web=@{redirectUris=@()};spa=@{redirectUris=@()}
        requiredResourceAccess=@(@{resourceAppId='00000003-0000-0000-c000-000000000000';resourceAccess=@(@{id=$sim.shared;type='Scope'},@{id=$sim.send;type='Scope'})})}
}
function Invoke-MgGraphRequest($Method,$Uri,$ContentType,$Body) {
    if(!$sim.session){throw 'Not connected'}
    $plain=($Uri.Substring('https://graph.microsoft.com/v1.0/'.Length) -split '\?')[0]
    if($Method -eq 'POST'){
        $data=$Body|ConvertFrom-Json
        if($sim.stop -eq $plain){throw 'Simulated outage'}
        switch($plain){
            'applications' {$row=New-App;$sim.apps+=$row}
            'servicePrincipals' {
                if($sim.slow-- -gt 0){throw "The appId '$($data.appId)' of the service principal does not reference a valid application object."}
                $row=@{id='enterprise';appId=$data.appId;accountEnabled=$true};$sim.enterprises+=$row
            }
            default {throw "Unexpected write $plain"}
        }
        $sim.writes+=@(@{path=$plain;body=$data})
        return $row
    }
    if($Method -ne 'GET'){throw 'Only GET and POST are expected'}
    switch($plain){
        'organization' {return @{value=@(@{id=$sim.tenant;displayName='Contoso';tenantType=$sim.type;verifiedDomains=@(@{isDefault=$true;name='contoso.com'})})}}
        'applications' {return @{value=@($sim.apps)}}
        'servicePrincipals' {
            if($Uri -match '00000003-0000-0000-c000-000000000000'){
                return @{value=@(@{id=$sim.graph;oauth2PermissionScopes=@(@{id=$sim.send;value='Mail.Send';isEnabled=$true},@{id=$sim.shared;value='Mail.Send.Shared';isEnabled=$true},@{id=[guid]::NewGuid();value='Mail.Read';isEnabled=$true})})}
            }
            return @{value=@($sim.enterprises)}
        }
        default {throw "Unexpected read $plain"}
    }
}
function Assert-Mail($ok,$name){if(!$ok){throw "Failed $name"};Write-Host "PASS $name"}
function Assert-Refused($pattern,$name) {
    $before=$sim.writes.Count;$message=''
    try {& $file -TenantId $sim.tenant -Guided *>$null} catch {$message=$_.Exception.Message}
    Assert-Mail ($message -like $pattern -and $sim.writes.Count -eq $before -and !$sim.session) $name
}

Reset-Tenant
& $file -TenantId $sim.tenant *>$null
Assert-Mail (!$sim.writes.Count -and !($sim.scopes -match 'Write') -and !$sim.session) 'Preview only reads and disconnects'

& $file -TenantId $sim.tenant -Guided *>$null
$app=$sim.writes[0].body
Assert-Mail (($sim.writes.path -join ' > ') -eq 'applications > servicePrincipals' -and $app.displayName -ceq 'EEID Tools - Customer emails' -and $app.signInAudience -eq 'AzureADMyOrg' -and
    "$($app.publicClient.redirectUris)" -eq 'http://localhost' -and !$app.passwordCredentials -and !$app.web) 'Creates one app for this organization, without a secret'
$access=@($app.requiredResourceAccess)
Assert-Mail ($access.Count -eq 1 -and @($access[0].resourceAccess).Count -eq 2 -and !@($access[0].resourceAccess|Where-Object {$_.type -ne 'Scope' -or $_.id -notin $sim.send,$sim.shared}).Count) 'It can only send as the person who signs in'
$count=$sim.writes.Count
& $file -TenantId $sim.tenant -Guided *>$null
Assert-Mail ($sim.writes.Count -eq $count) 'Running it again changes nothing'

Reset-Tenant
$sim.slow=2
& $file -TenantId $sim.tenant -Apply *>$null
Assert-Mail ($sim.waits -eq 2 -and $sim.enterprises.Count -eq 1 -and $sim.apps.Count -eq 1) 'Waits while Entra learns about the new app'
Reset-Tenant
$sim.stop='servicePrincipals'
try {& $file -TenantId $sim.tenant -Apply *>$null} catch {}
$sim.stop=''
& $file -TenantId $sim.tenant -Apply *>$null
Assert-Mail ($sim.apps.Count -eq 1 -and $sim.enterprises.Count -eq 1) 'The next run finishes with the same app'

Reset-Tenant;$sim.answer='other.com'
Assert-Refused 'Confirmation failed*' 'The domain must be typed exactly'
Reset-Tenant;$sim.type='CIAM'
Assert-Refused 'This is a customer tenant*' 'A customer tenant is refused, because it has no mailboxes'
Reset-Tenant;$sim.context=$sim.graph
Assert-Refused 'Unexpected tenant*' 'Another tenant is refused'
Reset-Tenant;$sim.switch=$true
Assert-Refused 'The tenant changed*' 'A change during confirmation stops the setup'
Reset-Tenant;$sim.apps=@(New-App);$sim.apps[0].publicClient.redirectUris=@('http://localhost','https://example.org')
Assert-Refused 'An app with this name has different settings*' 'An app with other addresses is never changed'
Reset-Tenant;$sim.apps=@(New-App);$sim.apps[0].requiredResourceAccess[0].resourceAccess+=@(@{id=$sim.graph;type='Role'})
Assert-Refused 'An app with this name has different settings*' 'An app with more permissions is never used'
Reset-Tenant;$sim.apps=@((New-App),(New-App))
Assert-Refused 'More than one app has this name*' 'Duplicate names are refused'

# The app that started the script waits for the two IDs.
Reset-Tenant;$sim.apps=@(New-App);$sim.enterprises=@(@{id='enterprise';appId=$sim.app;accountEnabled=$true})
$name="EEID-Registration-$([guid]::NewGuid().ToString('N'))"
$listener=Start-ThreadJob -ArgumentList $name -ScriptBlock {
    param($name)
    $pipe=[IO.Pipes.NamedPipeServerStream]::new($name,[IO.Pipes.PipeDirection]::In,1,[IO.Pipes.PipeTransmissionMode]::Byte,[IO.Pipes.PipeOptions]::Asynchronous)
    try {
        $wait=[Threading.CancellationTokenSource]::new(20000)
        $pipe.WaitForConnectionAsync($wait.Token).GetAwaiter().GetResult() | Out-Null
        $bytes=[byte[]]::new(33)
        $pipe.ReadExactly($bytes,0,33)
        "$([guid]::new([byte[]]$bytes[0..15])) $([guid]::new([byte[]]$bytes[16..31])) $($bytes[32])"
    } finally {$pipe.Dispose()}
}
& $file -TenantId $sim.tenant -Guided -ResultPipe $name *>$null
$heard=$listener | Wait-Job -Timeout 25 | Receive-Job
Remove-Job $listener -Force
Assert-Mail ($heard -eq "$($sim.tenant) $($sim.app) 0") 'The IDs go back to the app that started the script'
