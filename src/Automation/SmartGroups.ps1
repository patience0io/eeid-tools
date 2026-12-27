# EEID Tools | Smart groups
# Adds people who match and removes people who stop matching. Leave ApplyTo empty to preview.
# Graph application permissions: User.Read.All + GroupMember.Read.All. GroupMember.ReadWrite.All for changes.
# Application.Read.All when the rule uses a custom attribute. UserAuthenticationMethod.Read.All when it uses MFA.
param(
    [Parameter(Mandatory)][guid]$TenantId,
    [Parameter(Mandatory)][guid]$ClientId,
    [Parameter(Mandatory)][string]$CertificateName,
    [string]$ApplyTo
)
# SHARED
# RULE
# SMART
function Read-RemovalTag([string]$Description) {
    $none = { param($why) [pscustomobject]@{Limit=0;Until='';Note=$why} }
    $mentions = [regex]::Matches($Description,'(?i)#AllowRemovals').Count
    if (!$mentions) { return & $none '' }
    if ($mentions -gt 1) { return & $none 'Ignored: the description has more than one #AllowRemovals tag.' }
    $match = [regex]::Match($Description,'(?i)\[#AllowRemovals:([1-9][0-9]{0,4}) until ([0-9]{4}-[0-9]{2}-[0-9]{2})\]')
    $until = [datetime]::MinValue
    if (!$match.Success -or ![datetime]::TryParseExact($match.Groups[2].Value,'yyyy-MM-dd',[cultureinfo]::InvariantCulture,'None',[ref]$until)) {
        return & $none 'Ignored: write the tag as [#AllowRemovals:250 until 2026-12-31].'
    }
    if ($until -lt [datetime]::UtcNow.Date) { return & $none "Ignored: the tag ended on $($match.Groups[2].Value)." }
    [pscustomobject]@{Limit=[int]$match.Groups[1].Value;Until=$match.Groups[2].Value;Note=''}
}
# Azure keeps the output of a job. It does not promise that for the information stream.
function Write-Log($text) { Write-Output $text }
$stopped = [Collections.Generic.List[string]]::new()
try {
    Open-Directory $TenantId $ClientId $CertificateName 'GroupMember.ReadWrite.All','Group.ReadWrite.All','Directory.ReadWrite.All'
    $fields = @('id','accountEnabled','userType','identities')
    foreach ($condition in @($rule.Groups.Conditions)) {
        if ($condition.Attribute -in $fields -or $condition.Attribute -like 'mfa*') { continue }
        $fields += $condition.Attribute
        if (!$condition.App) { continue }
        $valid = @(Read-Graph "applications(appId='$($condition.App)')/extensionProperties" | Where-Object {
            $_.name -ceq $condition.Attribute -and $_.dataType -ceq $condition.Type -and $_.targetObjects -contains 'User' -and
            !$_.isSyncedFromOnPremises -and !$_.isMultiValued })
        if ($valid.Count -ne 1) { throw "The attribute $($condition.Attribute) no longer exists or changed type. No changes." }
    }
    $targets = @(foreach ($entry in $rule.Groups) {
        $group = Invoke-MgGraphRequest -Method GET -Uri "https://graph.microsoft.com/v1.0/groups/$($entry.Id)?`$select=id,displayName,description,securityEnabled,mailEnabled,groupTypes,isAssignableToRole,onPremisesSyncEnabled"
        if ($group.id -ne $entry.Id -or !$group.securityEnabled -or $group.mailEnabled -ne $false -or
            !$group.ContainsKey('isAssignableToRole') -or !$group.ContainsKey('onPremisesSyncEnabled') -or $null -eq $group.groupTypes -or
            $group.groupTypes.Count -or $group.isAssignableToRole -or $group.onPremisesSyncEnabled) {
            throw "Expected a cloud-only assigned security group without role assignment: $($entry.Id). No changes."
        }
        $members = @{}; $people = @{}
        Read-Graph "groups/$($entry.Id)/members?`$select=id" | ForEach-Object {
            $members[$_.id] = $true
            if ($_.'@odata.type' -eq '#microsoft.graph.user') { $people[$_.id] = $true }
        }
        [pscustomobject]@{Id=$entry.Id;Name=$group.displayName;Description=[string]$group.description;Conditions=@($entry.Conditions);Members=$members;People=$people
            Add=[Collections.Generic.List[string]]::new();Remove=[Collections.Generic.List[string]]::new();Keep=0;Undecided=0;Done=0;Result='Preview'}
    })
    $select = '?$select=' + ($fields -join ',')
    $seen = @{}
    $waiting = [Collections.Generic.List[object]]::new()
    $decide = {
        param($user)
        $customer = Test-Eligible $user
        foreach ($target in $targets) {
            $member = [bool]$target.Members[$user.id]
            if (!$customer -and !$member) { continue }
            switch (Test-SmartRule $user $target.Conditions $rule.Any) {
                'Match' { if ($member) { $target.Keep++ } else { $target.Add.Add($user.id) } }
                'Outside' { if ($member -and $rule.Remove) { $target.Remove.Add($user.id) } }
                'Unknown' { if ($member) { $target.Undecided++ } }
            }
        }
    }
    Read-Graph ('users' + $select + '&$top=500') | ForEach-Object {
        $user = $_
        if (!$user.id -or $seen[$user.id]) { throw 'The user list changed while it was read. No changes.' }
        $seen[$user.id] = $true
        $customer = Test-Eligible $user
        $needs = foreach ($target in $targets) {
            if (($customer -or $target.Members[$user.id]) -and (Test-NeedsMfa $user $target.Conditions $rule.Any)) { $true; break }
        }
        if ($needs) { $waiting.Add($user) } else { & $decide $user }
    }
    Add-MfaFacts $waiting
    foreach ($user in $waiting) { & $decide $user }
    foreach ($target in $targets) {
        foreach ($id in $target.People.Keys) { if (!$seen[$id]) { throw 'Some group members were missing from the user list. No changes.' } }
    }
    foreach ($target in $targets) {
        $label = "$($target.Name) ($($target.Id))"
        $tag = Read-RemovalTag $target.Description
        if ($tag.Note) { Write-Warning "$label $($tag.Note)" }
        $allowed = [Math]::Max([int]$rule.RemoveLimit,$tag.Limit)
        if ($target.Undecided) { Write-Warning "$label $($target.Undecided) members were kept because an attribute in the rule is blank or not a valid date, or their MFA methods could not be read." }
        # Everyone can have set up MFA, so a rule about nothing else may leave a group empty.
        $onlyMfa = !@($target.Conditions | Where-Object { $_.Attribute -notlike 'mfa*' }).Count
        $problem = if (!$onlyMfa -and $target.Remove.Count -and !$target.Keep -and !$target.Add.Count) {
            'Nobody matches the rule, so the group would be emptied. Check the attribute. The #AllowRemovals tag does not override this.'
        } elseif ($target.Add.Count -gt $rule.Limit) {
            "$($target.Add.Count) people would be added. The limit is $($rule.Limit)."
        } elseif ($target.Remove.Count -gt $allowed) {
            $until = [datetime]::UtcNow.AddDays(7).ToString('yyyy-MM-dd',[cultureinfo]::InvariantCulture)
            "$($target.Remove.Count) of $($target.Members.Count) members would be removed. The limit is $allowed. If this is expected, add this text to the group's description and run again: [#AllowRemovals:$($target.Remove.Count) until $until]"
        }
        if ($problem) {
            $target.Result = 'Stopped'
            $stopped.Add("$label was not changed. $problem")
            continue
        }
        if ($target.Remove.Count -gt $rule.RemoveLimit) { Write-Warning "$label The approval in the description was used: up to $($tag.Limit) removals until $($tag.Until)." }
        if (!$write) { continue }
        # Additions first. Each person is read again so a recent change is respected.
        foreach ($change in @($target.Add | ForEach-Object {@{Id=$_;Want='Match'}}) + @($target.Remove | ForEach-Object {@{Id=$_;Want='Outside'}})) {
            $fresh = Invoke-MgGraphRequest -Method GET -Uri ('https://graph.microsoft.com/v1.0/users/' + $change.Id + $select)
            if ($fresh.id -eq $change.Id -and (Test-NeedsMfa $fresh $target.Conditions $rule.Any)) { Add-MfaFacts @($fresh) }
            if ($fresh.id -ne $change.Id -or (Test-SmartRule $fresh $target.Conditions $rule.Any) -ne $change.Want -or
                ($change.Want -eq 'Match' -and !(Test-Eligible $fresh))) { Write-Log "Skipped $($change.Id). The user changed during this run."; continue }
            if ($change.Want -eq 'Match') {
                Send-Change POST "groups/$($target.Id)/members/`$ref" @{'@odata.id'="https://graph.microsoft.com/v1.0/directoryObjects/$($change.Id)"}
                Write-Log "Added $($change.Id) to $($target.Id)"
            } else {
                # Only the membership is removed. The account is never deleted.
                Send-Change DELETE "groups/$($target.Id)/members/$($change.Id)/`$ref"
                Write-Log "Removed $($change.Id) from $($target.Id)"
            }
            $target.Done++
        }
        $target.Result = 'Updated'
    }
    foreach ($target in $targets) {
        [pscustomobject]@{Group=$target.Id;Name=$target.Name;Apply=$write;Additions=$target.Add.Count;Removals=$target.Remove.Count
            Kept=$target.Keep;Undecided=$target.Undecided;Changed=$target.Done;Result=$target.Result}
    }
    # The app reads this line after a test.
    'RESULT ' + (ConvertTo-Json -InputObject @($targets | ForEach-Object { [ordered]@{Id=$_.Id;Name=$_.Name;Add=$_.Add.Count;Remove=$_.Remove.Count} }) -Compress)
} finally { Disconnect-MgGraph -ErrorAction SilentlyContinue | Out-Null }
# Fail the job so an alert or the Jobs page shows it. Other groups were still updated.
if ($stopped.Count) { throw ($stopped -join "`n") }
