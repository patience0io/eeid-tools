// Azure Front Door for one Entra External ID custom URL domain. Saved by EEID Tools.
// Hosted sign-in only: no caching, no health probe and no firewall policy.
targetScope = 'resourceGroup'

@description('Verified sign-in hostname, for example login.contoso.com.')
param customDomain string

@description('External tenant subdomain, the part before .ciamlogin.com.')
param tenantSubdomain string

var origin = '${tenantSubdomain}.ciamlogin.com'

resource profile 'Microsoft.Cdn/profiles@2024-09-01' = {
  name: 'eeid-sign-in'
  location: 'global'
  sku: {
    name: 'Standard_AzureFrontDoor'
  }
}

resource endpoint 'Microsoft.Cdn/profiles/afdEndpoints@2024-09-01' = {
  name: 'eeid-${uniqueString(resourceGroup().id)}'
  parent: profile
  location: 'global'
  properties: {
    enabledState: 'Enabled'
  }
}

// ciamlogin.com returns 4xx at '/', so a health probe would mark it unhealthy.
resource originGroup 'Microsoft.Cdn/profiles/originGroups@2024-09-01' = {
  name: 'external-id'
  parent: profile
  properties: {
    loadBalancingSettings: {
      sampleSize: 4
      successfulSamplesRequired: 3
    }
  }
}

resource externalId 'Microsoft.Cdn/profiles/originGroups/origins@2024-09-01' = {
  name: 'external-id'
  parent: originGroup
  properties: {
    hostName: origin
    originHostHeader: origin
    httpPort: 80
    httpsPort: 443
    priority: 1
    weight: 1000
    enforceCertificateNameCheck: true
  }
}

resource domain 'Microsoft.Cdn/profiles/customDomains@2024-09-01' = {
  name: replace(customDomain, '.', '-')
  parent: profile
  properties: {
    hostName: customDomain
    tlsSettings: {
      certificateType: 'ManagedCertificate'
      minimumTlsVersion: 'TLS12'
    }
  }
}

resource route 'Microsoft.Cdn/profiles/afdEndpoints/routes@2024-09-01' = {
  name: 'hosted-sign-in'
  parent: endpoint
  dependsOn: [
    externalId
  ]
  properties: {
    originGroup: {
      id: originGroup.id
    }
    customDomains: [
      {
        id: domain.id
      }
    ]
    supportedProtocols: [
      'Http'
      'Https'
    ]
    patternsToMatch: [
      '/*'
    ]
    forwardingProtocol: 'HttpsOnly'
    linkToDefaultDomain: 'Disabled'
    httpsRedirect: 'Enabled'
  }
}

output FRONT_DOOR_ENDPOINT string = endpoint.properties.hostName
output DNS_TXT_NAME string = '_dnsauth.${customDomain}'
output DNS_TXT_VALUE string = domain.properties.validationProperties.validationToken
