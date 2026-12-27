# EEID Tools | Populate unknown display names
# Builds a display name from the first and last name for people who are called "unknown". Nothing else changes.
# Without ApplyTo it only counts. Publish and schedule it after the test plan passes.
param(
    [Parameter(Mandatory)][guid]$TenantId,
    [Parameter(Mandatory)][guid]$ClientId,
    [Parameter(Mandatory)][string]$CertificateName,
    [string]$ApplyTo
)
# SETTINGS
# SHARED
function Get-NewName($user) {
    if ($user.displayName -ne 'unknown') { return }
    $first = "$($user.givenName)".Trim()
    $last = "$($user.surname)".Trim()
    $name = if ($first -and $last) { if ($lastFirst) { "$last, $first" } else { "$first $last" } } elseif ($partial) { "$first$last" }
    if ($name -and $name -ne 'unknown' -and $name.Length -le 256) { $name }
}
try {
    Open-Directory $TenantId $ClientId $CertificateName 'User.ReadUpdate.All','User.ReadWrite.All','Directory.ReadWrite.All'
    $fields = 'id,displayName,givenName,surname'
    $people = @(Read-Graph "users?`$filter=displayName%20eq%20'unknown'&`$select=$fields&`$top=500")
    $ready = @($people | Where-Object { Get-NewName $_ })
    $named = 0
    $refused = 0
    # A long backlog is worked off over several runs.
    foreach ($user in @($ready | Select-Object -First $limit)) {
        if (!$write) { $named++; continue }
        $id = [guid]$user.id
        # Read again, so a name someone just entered is kept.
        $name = Get-NewName (Invoke-MgGraphRequest -Method GET -Uri "https://graph.microsoft.com/v1.0/users/$($id)?`$select=$fields")
        if (!$name) { continue }
        try { Send-Change PATCH "users/$id" @{displayName=$name} }
        catch {
            if ([int]$_.Exception.Response.StatusCode -ne 403) { throw }
            $refused++
            Write-Warning "Not allowed to change $id"
            continue
        }
        $named++
        "Named $id"
    }
    [pscustomobject]@{Tenant=$TenantId; Apply=$write; Unknown=$people.Count; Named=$named; Waiting=[Math]::Max(0,$ready.Count-$limit); WithoutName=$people.Count-$ready.Count; Refused=$refused}
    # The app reads this line after a test.
    'RESULT ' + (ConvertTo-Json -InputObject @([ordered]@{Id="$TenantId";Name='Display names';Add=$named}) -Compress)
    if ($refused -and !$named) { throw 'Entra refused every change. Check that the app has User.ReadUpdate.All.' }
} finally { Disconnect-MgGraph -ErrorAction SilentlyContinue | Out-Null }
