#Requires -Version 7.4
# Every script asks for the tenant's domain in the same way.
$ErrorActionPreference='Stop'
$source=Join-Path (Split-Path $PSScriptRoot) 'src'
$state=@{}
function Read-Host($Prompt){$state.prompt=$Prompt;$state.answer}
function Assert-Domain($ok,$label){if(!$ok){throw "FAIL $label"};Write-Output "PASS $label"}
$files=Get-ChildItem $source -Filter *.ps1.template
$copies=@($files|ForEach-Object {if((Get-Content $_.FullName -Raw).Replace("`r",'') -match '(?ms)^function Confirm-Domain.*?^\}'){$Matches[0]}}|Select-Object -Unique)
Assert-Domain ($copies.Count -eq 1) 'All scripts share one question'
. ([scriptblock]::Create($copies[0]))
foreach($case in @(
    @('contoso.onmicrosoft.com','contoso',$true),@('contoso.onmicrosoft.com',' CONTOSO ',$true),@('contoso.onmicrosoft.com','contoso.onmicrosoft.com',$true),
    @('contoso.onmicrosoft.com','contoso.com',$false),@('contoso.onmicrosoft.com','',$false),@('contoso.onmicrosoft.com','onmicrosoft.com',$false),@('contoso.onmicrosoft.com','contoso1',$false),
    @('contoso.com','contoso',$false),@('contoso.com','contoso.com',$true),@('contoso.partner.onmschina.cn','contoso',$true))){
    $state.answer=$case[1]
    Assert-Domain ((Confirm-Domain $case[0] 'continue') -eq $case[2]) "'$($case[1])' for $($case[0]) is $(if($case[2]){'accepted'}else{'refused'})"
}
$state.answer='contoso'
$null=Confirm-Domain 'contoso.onmicrosoft.com' 'create accounts'
Assert-Domain ($state.prompt -eq 'Type contoso to create accounts in contoso.onmicrosoft.com') 'The question names the whole domain'
$null=Confirm-Domain 'contoso.com' 'create accounts'
Assert-Domain ($state.prompt -eq 'Type contoso.com to create accounts') 'A domain of your own is typed whole'
$old=@($files|Select-String -Pattern 'Read-Host[^\r\n]*[Dd]omain'|Where-Object {$_.Line -notmatch 'Type \$short'})
Assert-Domain (!$old.Count) 'No script asks for the whole domain on its own'
