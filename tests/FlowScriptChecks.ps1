# Run after the desktop tests. All Graph and prompt calls are simulated.
$ErrorActionPreference='Stop'
$scriptFile=Join-Path $PSScriptRoot 'bin/Release/net10.0-windows/NewFlow.ps1'
$state=@{writes=0;confirmation='pilot.example';reads=0}
function Import-Module($Name){if($Name -ne 'Microsoft.Graph.Authentication'){throw 'Unexpected dependency'}}
function Connect-MgGraph($TenantId,$Scopes,$ContextScope,[switch]$NoWelcome){$state.tenant="$TenantId";$state.scopes=$Scopes}
function Get-MgContext {@{TenantId=$state.tenant;AuthType='Delegated'}}
function Disconnect-MgGraph {}
function Read-Host($Prompt){$state.confirmation}
function Invoke-MgGraphRequest($Method,$Uri,$Body,$ContentType){
    $endpoint='https://graph.microsoft.com/v1.0/identity/authenticationEventsFlows'
    if($Method -eq 'GET'){
        if($Uri -like '*/organization?*'){
            return @{value=@(@{id=$state.tenant;tenantType='CIAM';verifiedDomains=@(@{name='pilot.example';isDefault=$true})})}
        }
        if($Uri -eq $endpoint){
            $state.reads++
            return @{value=@();'@odata.nextLink'=$endpoint+'?page=2'}
        }
        if($Uri -eq ($endpoint+'?page=2')){
            if($state.conflict -and $state.reads -gt 1){return @{value=@(@{displayName='TEST FLOW'})}}
            return @{value=@()}
        }
    }
    if($Method -eq 'POST' -and $Uri -eq $endpoint){
        $state.writes++
        $state.payload=$Body|ConvertFrom-Json
        return @{id=[guid]::NewGuid().ToString();displayName='Test Flow';'@odata.type'='#microsoft.graph.externalUsersSelfServiceSignUpEventsFlow'}
    }
    throw 'Unexpected request'
}
function Verify($ok,$label){if(!$ok){throw $label}; Write-Output "PASS $label"}
& $scriptFile
Verify ($state.writes -eq 0 -and $state.scopes -contains 'EventListener.Read.All' -and $state.scopes -notcontains 'EventListener.ReadWrite.All') 'Flow preview uses read permissions only'
$state.confirmation='wrong.example'
try{& $scriptFile -Apply;throw 'Expected error'}catch{if($_.Exception.Message -notlike 'Confirmation failed*'){throw}}
Verify ($state.writes -eq 0) 'Flow confirmation requires destination domain'
$state.confirmation='pilot.example'
$state.conflict=$true
$state.reads=0
try{& $scriptFile -Apply;throw 'Expected conflict'}catch{if($_.Exception.Message -notlike 'A flow already*'){throw}}
Verify ($state.writes -eq 0) 'Second-page name conflict caught after confirmation'
$state.conflict=$false
& $scriptFile -Apply
$attributes=$state.payload.onAttributeCollection.attributes.id
Verify ($state.scopes -contains 'EventListener.ReadWrite.All' -and $state.writes -eq 1 -and ($attributes -join ',') -eq 'email,givenName,surname' -and !$state.payload.conditions) 'Create exactly one unassigned flow without display name'
