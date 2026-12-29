# Run the desktop checks first. No real directory calls.
# The simulated tenant follows what a real one does: an address stays reserved in proxyAddresses until the beta API frees it,
# an account that only uses codes can't get a password, and a new account refuses its reset email for a moment.
$ErrorActionPreference='Stop'
# The scripts run in a child scope, so these names must differ from theirs.
$folder=Join-Path $PSScriptRoot 'bin/Release/net10.0-windows'
$tenantId='11111111-1111-1111-1111-111111111111'
$alex='22222222-2222-2222-2222-222222222222'
$sam='55555555-5555-5555-5555-555555555555'
$kim='66666666-6666-6666-6666-666666666666'
$buyers='44444444-4444-4444-4444-444444444444'
$ruled='77777777-7777-7777-7777-777777777777'
$tenantDomain='example.onmicrosoft.com'
$tier='extension_00000000000000000000000000000001_Tier'
$alexMail='alex@example.org'
$sim=@{}
function Import-Module { param($Name,$MinimumVersion) }
function Connect-MgGraph { param($ClientId,$TenantId,$Scopes,$Environment,$ContextScope,[switch]$NoWelcome)
    $sim.ctx=@{ClientId="$ClientId";TenantId="$TenantId";AuthType='Delegated'}
    $sim.scopes=$Scopes
}
function Get-MgContext { $sim.ctx }
function Disconnect-MgGraph { $sim.ctx=$null }
function Get-MgRequestContext { @{MaxRetry=0} }
function Set-MgRequestContext { param($MaxRetry) }
function Start-Sleep { param($Seconds) $sim.waits++ }
function Write-Host { }
function Out-Host { }
function Write-Warning($Message) { $sim.warnings+=@("$Message") }
function Read-Host($Prompt) {
    $sim.prompts+=@("$Prompt")
    if ($Prompt -like "*$tenantDomain*") { return $tenantDomain }
    $phrase="$Prompt" -replace '^Type ',''
    if ($sim.refusing -eq $phrase) { return 'no' }
    return $phrase
}
function Assert-Swap($ok,$label) { if (!$ok) { throw "FAIL $label | $($sim.warnings -join ' / ')" }; [Console]::WriteLine("PASS $label") }

function New-Customer($id,$address,[string[]]$also) {
    $user=@{id=$id;displayName='Customer';accountEnabled=$true;userType='Member';creationType=$null;mail=$address;proxyAddresses=@("SMTP:$address");employeeId='007'
        businessPhones=@('+47 55 55 01 00');createdDateTime='2026-01-01T00:00:00Z';identities=@(
            @{signInType='userPrincipalName';issuer=$tenantDomain;issuerAssignedId="$id@$tenantDomain"},@{signInType='federated';issuer='mail';issuerAssignedId=$address})}
    $user[$tier]='Gold'
    foreach ($name in $also) { $user.identities+=@{signInType=$(if ($name.Contains('@')) { 'emailAddress' } else { 'userName' });issuer=$tenantDomain;issuerAssignedId=$name} }
    return $user
}
function Reset-Tenant {
    $sim.Clear()
    $sim.users=@{$alex=New-Customer $alex $alexMail;$sam=New-Customer $sam 'sam@example.org';$kim=New-Customer $kim 'kim@example.org'}
    $sim.members=@{$buyers=@($alex,$sam);$ruled=@($alex)}
    $sim.resetEmail=@{}; $sim.methods=@{}; $sim.revoked=@(); $sim.fresh=@{}; $sim.warnings=@(); $sim.prompts=@(); $sim.log=@()
    $sim.provider='EmailPassword'; $sim.emailState='enabled'; $sim.writes=0; $sim.made=0
}
function Test-Taken($address,$but) {
    foreach ($user in $sim.users.Values) {
        if ($user.id -eq $but) { continue }
        if ($user.mail -eq $address -or $user.proxyAddresses -contains "smtp:$address" -or @($user.identities | Where-Object issuerAssignedId -eq $address).Count) { return $true }
    }
    return $false
}
function Set-Contact($user,$address) {
    $user.proxyAddresses=@("SMTP:$address")+@($user.proxyAddresses | Where-Object { $_ -and $_ -ne "smtp:$address" } | ForEach-Object { $_ -replace '^SMTP:','smtp:' })
    $user.mail=$address
}
function New-Answer([int]$code,$data) {
    $r=[Net.Http.HttpResponseMessage]::new([Net.HttpStatusCode]$code)
    if ($data) { $r.Content=[Net.Http.StringContent]::new(($data | ConvertTo-Json -Depth 9)) }
    return $r
}
# Error text repeats the address, as the real one can.
function New-Refusal([int]$code,$name) { New-Answer $code @{error=@{code=$name;message="Conflict on $alexMail"}} }
function Invoke-Write($Method,$path,$beta,$data) {
    $need=if ($path -like 'groups/*') { 'GroupMember.ReadWrite.All' } elseif ($path -like '*/authentication/*') { 'UserAuthenticationMethod.ReadWrite.All' } else { 'User.ReadWrite.All' }
    if ($sim.scopes -notcontains $need) { return New-Refusal 403 'Authorization_RequestDenied' }
    $id=$path.Split('/')[1]
    if ($path -eq 'users') {
        foreach ($address in @($data.mail)+@($data.identities.issuerAssignedId)) { if (Test-Taken $address) { return New-Refusal 400 'Request_BadRequest' } }
        $sim.made++
        $id="33333333-3333-3333-3333-{0:d12}" -f $sim.made
        $data.id=$id; $data.userType='Member'; $data.creationType='LocalAccount'; $data.createdDateTime=[datetime]::UtcNow.ToString('o')
        $data.identities=@($data.identities)+@{signInType='userPrincipalName';issuer=$tenantDomain;issuerAssignedId="$id@$tenantDomain"}
        $sim.passwords+=@($data.passwordProfile.password)
        $data.Remove('passwordProfile')
        Set-Contact $data $data.mail
        $sim.users[$id]=$data
        $sim.fresh[$id]=2
        return New-Answer 201 @{id=$id}
    }
    if ($path -like 'groups/*') {
        $member=$data.'@odata.id'.Split('/')[-1]
        if ($sim.members[$id] -contains $member) { return New-Refusal 400 'Request_BadRequest' }
        $sim.members[$id]+=@($member)
        return New-Answer 204
    }
    $user=$sim.users[$id]
    if (!$user) { return New-Refusal 404 'Request_ResourceNotFound' }
    if ($path -like '*/revokeSignInSessions') { $sim.revoked+=@($id); return New-Answer 200 @{value=$true} }
    if ($path -like '*/emailMethods*') {
        if ($sim.fresh[$id] -gt 0) { $sim.fresh[$id]--; return New-Refusal 403 'accessDenied' }
        if ($Method -eq 'DELETE') { $sim.resetEmail.Remove($id); return New-Answer 204 }
        if ($Method -eq 'POST' -and $sim.resetEmail[$id]) { return New-Refusal 400 'badRequest' }
        $sim.resetEmail[$id]=$data.emailAddress
        return New-Answer 201 @{id='3ddfcfc8-9383-446f-83cc-3ab9be4be18f'}
    }
    if ($Method -ne 'PATCH' -or $path -ne "users/$id") { throw "Unexpected $Method $path" }
    if ($data.ContainsKey('proxyAddresses')) {
        if (!$beta -or $data.Count -gt 1) { return New-Refusal 400 'Request_BadRequest' }
        $user.proxyAddresses=@($data.proxyAddresses)
        return New-Answer 204
    }
    if ($beta) { throw 'Only proxyAddresses may use beta' }
    if ($data.identities) {
        # Entra also remembers how the account was made. One that it refuses anyway is stubborn.
        $had=@($user.identities | Where-Object signInType -in 'emailAddress','userName').Count -or ($user.creationType -eq 'LocalAccount' -and $sim.stubborn -ne $id)
        if (!$had -and @($data.identities | Where-Object signInType -in 'emailAddress','userName').Count) { return New-Refusal 400 'Request_BadRequest' }
        foreach ($address in $data.identities.issuerAssignedId) { if (Test-Taken $address $id) { return New-Refusal 400 'Request_BadRequest' } }
        $user.identities=@($data.identities)
    }
    if ($data.mail) {
        if (Test-Taken $data.mail $id) { return New-Refusal 400 'Request_BadRequest' }
        Set-Contact $user $data.mail
    }
    if ($data.ContainsKey('accountEnabled')) { $user.accountEnabled=$data.accountEnabled }
    return New-Answer 204
}
function Invoke-MgGraphRequest($Method,$Uri,$Body,$ContentType,$OutputType,[switch]$SkipHttpErrorCheck) {
    $beta=$Uri.StartsWith('https://graph.microsoft.com/beta/')
    $path=[uri]::UnescapeDataString($Uri.Split('?')[0].Replace('https://graph.microsoft.com/v1.0/','').Replace('https://graph.microsoft.com/beta/',''))
    $id=$path.Split('/')[1]
    if ($sim.down) { throw "No route to $alexMail" }
    if ($path -eq 'directoryObjects/getAvailableExtensionProperties') {
        if ($sim.noAttributes) { return New-Refusal 403 'Authorization_RequestDenied' }
        return New-Answer 200 @{value=@(@{name=$tier;targetObjects=@('User')},@{name='extension_00000000000000000000000000000001_Site';targetObjects=@('Group')})}
    }
    if ($Method -ne 'GET') {
        $sim.writes++
        $sim.log+=@("$Method $path")
        $mode=if ($sim.breakAt -eq $sim.writes) { $sim.breakHow }
        if ($mode -eq 'refuse') { return New-Refusal 403 'Authorization_RequestDenied' }
        if ($mode -eq 'before') { throw "No route to $alexMail" }
        $data=if ($Body) { $Body | ConvertFrom-Json -AsHashtable } else { @{} }
        $answer=Invoke-Write $Method $path $beta $data
        if ($mode -in 'after','gone') { if ($mode -eq 'gone') { $sim.down=$true }; throw "Lost answer about $alexMail" }
        return $answer
    }
    if ($beta) { throw 'No reads from beta' }
    $list=$null
    if ($path -eq 'organization') { $list=@(@{id=$tenantId;displayName='Test';tenantType='CIAM';verifiedDomains=@(@{name=$tenantDomain;isDefault=$true})}) }
    elseif ($path -like '*/identityProviders') { $list=@(@{id='local';identityProviderType=$sim.provider}) }
    elseif ($path -like 'policies/*') { return New-Answer 200 @{state=$sim.emailState} }
    elseif ($path -eq 'users') {
        $filter=[uri]::UnescapeDataString($Uri)
        $list=@(foreach ($user in $sim.users.Values) {
            $hit=$user.mail -and $filter.Contains("mail eq '$($user.mail)'") -or @($user.proxyAddresses | Where-Object { $filter.Contains("p eq '$($_.ToLowerInvariant())'") }).Count -or
                @($user.identities | Where-Object { $filter.Contains("issuerAssignedId eq '$($_.issuerAssignedId)'") -and $filter.Contains("issuer eq '$($_.issuer)'") }).Count
            if ($hit) { @{id=$user.id} }
        })
    }
    elseif (!$sim.users[$id]) { return New-Refusal 404 'Request_ResourceNotFound' }
    elseif ($path -like '*/memberOf') {
        $list=@(if ($sim.members[$buyers] -contains $id) { @{'@odata.type'='#microsoft.graph.group';id=$buyers;displayName='Buyers';groupTypes=@();isAssignableToRole=[bool]$sim.adminGroup;mailEnabled=$false} }
            if ($sim.members[$ruled] -contains $id) { @{'@odata.type'='#microsoft.graph.group';id=$ruled;displayName='Rule';groupTypes=@('DynamicMembership');mailEnabled=$false} }
            if ($sim.role) { @{'@odata.type'='#microsoft.graph.directoryRole';id=$buyers;displayName='Admin'} })
    }
    elseif ($path -like '*/appRoleAssignments') { $list=@(if ($id -eq $alex) { @{id='a_1';principalId=$id;resourceDisplayName='Portal';appRoleId=$buyers} }; @{id='a_2';principalId=$buyers;resourceDisplayName='Through a group';appRoleId=$buyers}) }
    elseif ($path -like '*/emailMethods') {
        if ($sim.noRole) { return New-Refusal 403 'accessDenied' }
        if ($sim.fresh[$id] -gt 0) { $sim.fresh[$id]--; return New-Refusal 403 'accessDenied' }
        $list=@(if ($sim.resetEmail[$id]) { @{id='3ddfcfc8-9383-446f-83cc-3ab9be4be18f';emailAddress=$sim.resetEmail[$id]} })
    }
    elseif ($path -like '*/authentication/methods') { $list=@(@{id='p';'@odata.type'='#microsoft.graph.passwordAuthenticationMethod'})+@($sim.methods[$id] | Where-Object { $_ } | ForEach-Object { @{id='m';'@odata.type'="#microsoft.graph.$($_)AuthenticationMethod"} }) }
    if ($null -ne $list) { return New-Answer 200 @{value=@($list)} }
    return New-Answer 200 $sim.users[$id]
}
function Get-Usable([string]$address) {
    @($sim.users.Values | Where-Object { $_.accountEnabled -and @($_.identities | Where-Object { $_.issuerAssignedId -eq $address }).Count })
}
function Get-Shape($user) {
    # Order and letter case don't matter to Entra.
    [ordered]@{enabled=$user.accountEnabled;mail=$user.mail;proxy=@($user.proxyAddresses | ForEach-Object { $_.ToLowerInvariant() } | Sort-Object)
        ids=@($user.identities | ForEach-Object { "$($_.signInType)|$($_.issuer)|$($_.issuerAssignedId)" } | Sort-Object)} | ConvertTo-Json -Compress
}
function New-JournalPath { Join-Path $folder ("replace-"+[guid]::NewGuid()+'.jsonl') }
$one=@{TenantId=$tenantId;ClientId=$buyers;Csv=(Join-Path $folder 'convert-users.csv')}
$three=@{TenantId=$tenantId;ClientId=$buyers;Csv=(Join-Path $folder 'replace-users.csv')}
$script="$folder/MigrateToPassword.ps1"
$many="$folder/ReplaceMany.ps1"

Reset-Tenant
$result=& $script @one
Assert-Swap (!$sim.writes -and $result.Status -eq 'Replace - new ID' -and $result.Groups -eq $buyers -and $result.Apps -like 'Portal*' -and $result.Apps -notlike '*Through*' -and
    $result.Attributes -like "*employeeId*businessPhones*$tier" -and !($sim.scopes -like '*Write*')) 'Preview shows what is copied, without writes or write access'
Assert-Swap (($sim.warnings -join ' ') -match 'NEW account with a NEW ID.*set a new password and MFA') 'Preview explains the risks'

$sim.refusing='RESET TESTED'
$stopped=try { $null=& $script @one -Apply -Journal (New-JournalPath); $false } catch { $true }
Assert-Swap ($stopped -and !$sim.writes) 'Needs a tested password reset'
$sim.refusing='REPLACE AND ARCHIVE'
$stopped=try { $null=& $script @one -Apply -Journal (New-JournalPath); $false } catch { $true }
Assert-Swap ($stopped -and !$sim.writes) 'Needs the phrase before any change'
$sim.refusing=$null

$blocks=[ordered]@{
    'an administrator role'={ $sim.role=$true }
    'a group that can hold roles'={ $sim.adminGroup=$true }
    'a disabled account'={ $sim.users[$alex].accountEnabled=$false }
    'an invited administrator'={ $sim.users[$alex].creationType='Invitation' }
    'a second provider'={ $sim.users[$alex].identities+=@{signInType='federated';issuer='google.com';issuerAssignedId='1'} }
    'another contact address'={ Set-Contact $sim.users[$alex] 'other@example.org' }
    'an address that another account still reserves'={ $sim.users[$sam].proxyAddresses+="smtp:$alexMail" }
}
foreach ($name in $blocks.Keys) {
    Reset-Tenant
    & $blocks[$name]
    $result=& $script @one -Apply -Journal (New-JournalPath)
    Assert-Swap ($result.Status -like 'Blocked - *' -and !$sim.writes) "Blocked by $name"
}
foreach ($case in 'provider','reset','role','attributes') {
    Reset-Tenant
    if ($case -eq 'provider') { $sim.provider='EmailOTP' }
    if ($case -eq 'reset') { $sim.emailState='disabled' }
    if ($case -eq 'role') { $sim.noRole=$true }
    if ($case -eq 'attributes') { $sim.noAttributes=$true }
    try { $null=& $script @one -Apply -Journal (New-JournalPath) } catch { $null }
    Assert-Swap (!$sim.writes -and $sim.warnings.Count) "Stops before any change without the right $case"
}

Reset-Tenant
$before=Get-Shape $sim.users[$alex]
$log=New-JournalPath
$result=& $script @one -Apply -Journal $log
$new=$sim.users["$($result.NewId)"]
$old=$sim.users[$alex]
Assert-Swap ($result.State -eq 'converted' -and $new.accountEnabled -and $new.mail -eq $alexMail -and $new[$tier] -eq 'Gold' -and $new.employeeId -eq '007' -and
    $new.businessPhones[0] -eq '+47 55 55 01 00' -and $sim.resetEmail[$new.id] -eq $alexMail) "The new account has the address, profile, custom attributes and reset email $($result.Status)"
Assert-Swap (!$old.accountEnabled -and $old.mail -eq "$alex@archived.invalid" -and !(Test-Taken $alexMail $new.id) -and $sim.revoked -contains $alex) 'The original is disabled, signed out and no longer holds the address'
Assert-Swap ($sim.members[$buyers] -notcontains $new.id -and $sim.members[$buyers] -contains $alex) 'Groups wait until the customer set up MFA'
$total=$sim.writes
$text=Get-Content -Raw $log
Assert-Swap ($text -notmatch 'alex@|passwordProfile|Conflict' -and !$text.Contains($sim.passwords[0]) -and $sim.passwords[0].Length -gt 40) 'The journal has no email address, password or Graph message'
$writes=$sim.writes
$result=& $script @one -Finish -Apply -Journal $log
Assert-Swap ($result.Status -like 'Waiting*' -and $writes -eq $sim.writes) 'Finishing waits for a second factor'
$sim.methods[$new.id]=@('email')
$result=& $script @one -Finish -Apply -Journal $log
Assert-Swap ($result.Status -like 'Waiting*' -and $writes -eq $sim.writes) 'An emailed code is not enough to finish'
$sim.methods[$new.id]=@('softwareOath')
$result=& $script @one -Finish -Journal $log
Assert-Swap ($result.Status -like 'Ready to finish*' -and $writes -eq $sim.writes -and !($sim.scopes -like '*Write*')) 'Finishing previews first, without write access'
$result=& $script @one -Finish -Apply -Journal $log
Assert-Swap ($result.State -eq 'finished' -and $sim.members[$buyers] -contains $new.id -and $sim.members[$ruled] -notcontains $new.id -and $sim.prompts[-1] -like '*CHECKED EACH PERSON' -and
    $sim.scopes -notcontains 'User.ReadWrite.All') 'Finishing adds only groups that can be assigned'
$result=& $script @one -Undo -Journal $log
Assert-Swap ($result.Status -like 'Would bring back*' -and $sim.writes -eq $writes+1) 'Undo previews first'
$result=& $script @one -Undo -Apply -Journal $log
Assert-Swap ($result.State -eq 'undone' -and (Get-Shape $sim.users[$alex]) -eq $before -and !$sim.users[$new.id].accountEnabled -and $sim.members[$buyers] -contains $alex) 'Undo puts the original back exactly, even after finishing'
$writes=$sim.writes
$result=& $script @one -Undo -Apply -Journal $log
Assert-Swap ($writes -eq $sim.writes) 'Undo works once'
$result=& $script @one -Apply -Journal (New-JournalPath)
Assert-Swap ($result.State -eq 'converted' -and @(Get-Usable $alexMail).Count -eq 1) 'The same person can be converted again after undo'
$writes=$sim.writes
$result=& $script @one
Assert-Swap ($result.Status -eq 'Blocked - another account already replaced this one' -and $sim.writes -eq $writes) 'An account that was replaced is named, and not converted twice'
$copy=New-JournalPath
Set-Content $copy ((Get-Content -Raw $log) -replace $tenantId,$buyers)
$stopped=try { $null=& $script @one -Undo -Apply -Journal $copy; $false } catch { $true }
Assert-Swap $stopped 'A journal from another tenant is refused'

# Break every write in every way. The customer must always be able to use exactly one account.
$counts=@{}
foreach ($how in 'refuse','before','after','gone') {
    foreach ($at in 1..$total) {
        Reset-Tenant
        $sim.breakAt=$at
        $sim.breakHow=$how
        $log=New-JournalPath
        $result=try { & $script @one -Apply -Journal $log } catch { $null }
        if ($how -eq 'gone') {
            if (($sim.warnings -join ' ') -notmatch '-Undo -Only 1 -Apply') { throw "FAIL no way back shown after write $at" }
            $sim.down=$false; $sim.breakAt=0
            $result=& $script @one -Undo -Apply -Journal $log
        }
        $counts["$how $($result.State)"]++
        $usable=@(Get-Usable $alexMail)
        if ($usable.Count -ne 1) { throw "FAIL $how at write $at leaves $($usable.Count) usable accounts. $($result.Status) | $($sim.log -join ', ') | $($sim.warnings -join ' / ')" }
        if ($result.State -eq 'undone' -and (Get-Shape $sim.users[$alex]) -ne $before) { throw "FAIL $how at write $at does not restore the original exactly: $(Get-Shape $sim.users[$alex])" }
        if ($result.State -notin 'converted','undone') { throw "FAIL $how at write $at ends as $($result.State): $($result.Status)" }
        if ((Get-Content -Raw $log) -match 'alex@') { throw "FAIL $how at write $at writes the address to the journal" }
    }
}
Assert-Swap (($counts.Values | Measure-Object -Sum).Sum -eq $total*4 -and $counts['gone undone'] -eq $total) "$($total*4) broken writes never lock the customer out ($(($counts.Keys | Sort-Object | ForEach-Object { "$_ $($counts[$_])" }) -join ', '))"

# The same for undo: whatever breaks, running it again brings the original back.
Reset-Tenant
$log=New-JournalPath
$null=& $script @one -Apply -Journal $log
$start=$sim.writes
$null=& $script @one -Undo -Apply -Journal $log
$steps=$sim.writes-$start
foreach ($how in 'refuse','before','after','gone') {
    foreach ($at in 1..$steps) {
        Reset-Tenant
        $log=New-JournalPath
        $null=& $script @one -Apply -Journal $log
        $sim.breakAt=$sim.writes+$at
        $sim.breakHow=$how
        $result=try { & $script @one -Undo -Apply -Journal $log } catch { $null }
        if ($result.State -ne 'undone') {
            $sim.down=$false; $sim.breakAt=0
            $result=& $script @one -Undo -Apply -Journal $log
        }
        # A slow cleanup of the archived address is reported, but it never stops the customer.
        $tidy=(Get-Shape $sim.users[$alex]) -eq $before -or (($sim.warnings -join ' ') -match 'still lists its archived address' -and !(Test-Taken $alexMail $alex))
        if ($result.State -ne 'undone' -or @(Get-Usable $alexMail).id -ne $alex -or !$tidy) { throw "FAIL undo, $how at write $at ends as $($result.State): $($result.Status) | $(Get-Shape $sim.users[$alex])" }
    }
}
Assert-Swap ($steps -ge 7) "Undo recovers from $($steps*4) broken writes"

foreach ($name in 'alex_1',$alexMail) {
    Reset-Tenant
    $sim.users[$alex]=New-Customer $alex $alexMail @($name)
    $kept=Get-Shape $sim.users[$alex]
    $log=New-JournalPath
    $result=& $script @one -Apply -Journal $log
    $ids=@($sim.users[$alex].identities | ForEach-Object { "$($_.signInType)" } | Sort-Object)
    Assert-Swap ($result.State -eq 'converted' -and $result.InPlace -and !$sim.made -and $sim.users[$alex].accountEnabled -and $ids -contains 'emailAddress' -and $ids -notcontains 'federated' -and
        $sim.resetEmail[$alex] -eq $alexMail -and $sim.prompts[-1] -like '*CHANGE IN PLACE') "Someone with $(if ($name -eq $alexMail) { 'a password sign-in' } else { 'a username' }) keeps the account and its ID"
    $order=@($sim.log | Where-Object { $_ -like "*$alex*" })
    Assert-Swap ($order[0] -like 'POST *emailMethods' -and $order[1] -eq "PATCH users/$alex" -and $order[2] -like '*revokeSignInSessions') 'The reset email comes before the sign-in'
    $result=& $script @one -Undo -Apply -Journal $log
    $ids=@($sim.users[$alex].identities | ForEach-Object { "$($_.signInType)" } | Sort-Object)
    if ($name -eq $alexMail) { Assert-Swap ($result.State -eq 'undone' -and $ids -contains 'federated' -and $ids -notcontains 'emailAddress' -and ($sim.warnings -join ' ') -match 'had both sign-ins') 'Undo leaves no email sign-in next to the code, and says what changes' }
    else { Assert-Swap ((Get-Shape $sim.users[$alex]) -eq $kept) 'An account changed in place can be changed back' }
}

# Accounts that keep their ID. Break every write. A failure puts everything back, also the reset email.
foreach ($kind in 'made with a password','with both sign-ins') {
    function Set-Kind {
        Reset-Tenant
        if ($kind -like 'made*') { $sim.users[$alex].creationType='LocalAccount' } else { $sim.users[$alex]=New-Customer $alex $alexMail @($alexMail) }
    }
    Set-Kind
    $kept=Get-Shape $sim.users[$alex]
    $null=& $script @one -Apply -Journal (New-JournalPath)
    $total=$sim.writes
    foreach ($how in 'refuse','before','after','gone') {
        foreach ($at in 1..$total) {
            Set-Kind
            $sim.breakAt=$at; $sim.breakHow=$how
            $log=New-JournalPath
            $result=try { & $script @one -Apply -Journal $log } catch { $null }
            $sim.down=$false; $sim.breakAt=0
            $state="$($result.State)"
            if ($state -ne 'converted' -and $how -ne 'gone' -and ((Get-Shape $sim.users[$alex]) -ne $kept -or $sim.resetEmail[$alex])) { throw "FAIL $kind, $how at write $at isn't put back: $(Get-Shape $sim.users[$alex]) | $($sim.log -join ', ')" }
            if ($at -eq 1 -and ($state -ne 'planned' -or $result.Status -notlike 'Not changed*' -or (Get-Shape $sim.users[$alex]) -ne $kept)) { throw "FAIL $kind, $how at the reset email changed something: $state $($result.Status)" }
            if ($state -notin 'converted','undone','planned','attention') { throw "FAIL $kind, $how at write $at ends as $state" }
            if ($state -eq 'attention') {
                $result=& $script @one -Undo -Apply -Journal $log
                if ($result.State -ne 'undone' -or @($sim.users[$alex].identities | Where-Object signInType -eq 'emailAddress').Count) { throw "FAIL $kind, $how at write $at can't be undone" }
            }
            if (@(Get-Usable $alexMail).Count -ne 1 -or $sim.made) { throw "FAIL $kind, $how at write $at locks the customer out" }
        }
    }
    Assert-Swap ($total -eq 3) "$($total*4) broken writes for an account $kind never leave it half done"
}
$sim.breakAt=0

# An account without a contact email gets the sign-in email. This comes last, and a refusal leaves the conversion alone.
function Set-Bare {
    Reset-Tenant
    $sim.users[$alex].creationType='LocalAccount'
    $sim.users[$alex].mail=$null
    $sim.users[$alex].proxyAddresses=@()
}
Set-Bare
$log=New-JournalPath
$result=& $script @one -Apply -Journal $log
Assert-Swap ($result.State -eq 'converted' -and $result.InPlace -and $sim.users[$alex].mail -eq $alexMail -and $sim.writes -eq 4 -and $sim.log[-1] -eq "PATCH users/$alex" -and (Get-Content $log -Raw) -match 'Contact email added') 'An empty contact email is filled in last'
$result=& $script @one -Undo -Apply -Journal $log
Assert-Swap ($result.State -eq 'undone' -and $sim.users[$alex].mail -eq $alexMail) 'Undo leaves it there'
Set-Bare
$sim.breakAt=4; $sim.breakHow='refuse'
$result=& $script @one -Apply -Journal (New-JournalPath)
$sim.breakAt=0
Assert-Swap ($result.State -eq 'converted' -and !$sim.users[$alex].mail -and ($sim.warnings -join ' ') -match 'contact email could not be confirmed') 'A refused contact email is mentioned, and the person is converted'

Reset-Tenant
$sim.users[$alex].creationType='LocalAccount'
$sim.resetEmail[$alex]='private@example.net'
$result=& $script @one -Apply -Journal (New-JournalPath)
Assert-Swap ($result.State -eq 'converted' -and $sim.resetEmail[$alex] -eq 'private@example.net' -and ($sim.warnings -join ' ') -match 'another reset email' -and ($sim.warnings -join ' ') -notmatch 'private@') 'Another reset email stays, and is mentioned without the address'

Reset-Tenant
$sim.users[$alex].creationType='LocalAccount'
$sim.stubborn=$alex
$kept=Get-Shape $sim.users[$alex]
$log=New-JournalPath
$result=& $script @one -Apply -Journal $log
Assert-Swap ($result.State -eq 'planned' -and $result.Status -eq 'Not changed - Entra needs a new account for this person' -and (Get-Shape $sim.users[$alex]) -eq $kept -and !$sim.resetEmail[$alex] -and !$sim.revoked.Count -and
    ($sim.warnings -join ' ') -match '-NewAccount 1') "When Entra refuses, the account stays as it was and the message says what it needs ($($result.Status))"
$writes=$sim.writes
$result=& $script @one -Undo -Apply -Journal $log
Assert-Swap ($sim.writes -eq $writes) 'Then there is nothing to undo'
$result=& $script @one -NewAccount '1' -Apply -Journal (New-JournalPath)
Assert-Swap ($result.State -eq 'converted' -and $result.NewId -and !$result.InPlace -and @(Get-Usable $alexMail).id -eq "$($result.NewId)") 'With -NewAccount this person gets the new account'
Reset-Tenant
$sim.users[$alex]=New-Customer $alex $alexMail @('alex_1')
$result=& $script @one -NewAccount '1'
Assert-Swap ($result.Status -eq 'Change in place - same ID') 'Someone who still has a password sign-in keeps the ID anyway'

Reset-Tenant
$log=New-JournalPath
$sim.users[$kim].accountEnabled=$false
$result=& $many @three -Apply -Journal $log
Assert-Swap (!$sim.writes -and $result[2].Status -like 'Blocked*') 'One blocked person stops the whole file'
$result=& $many @three -Only 1,2 -Apply -Journal $log
Assert-Swap (($result.State -join ',') -eq 'converted,converted,planned') 'Only the chosen records are converted'
$result=& $many @three -Undo -Apply -Journal $log
Assert-Swap (@(Get-Usable $alexMail).id -ne $alex -and ($sim.warnings -join ' ') -match 'Say who') 'Undo asks who when there are several'
$result=& $many @three -Undo -Only '1,2' -Apply -Journal $log
Assert-Swap (@(Get-Usable $alexMail).id -eq $alex -and @(Get-Usable 'sam@example.org').id -eq $sam) 'Record numbers also work as one text, as the app passes them'
$stopped=try { $null=& $many @three -Finish -Undo -Journal $log; $false } catch { $true }
Assert-Swap $stopped 'Finish and undo cannot be combined'
Get-ChildItem $folder -Filter 'replace-*.jsonl' | Remove-Item
