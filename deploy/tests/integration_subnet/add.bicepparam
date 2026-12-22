using '../../modules/integration_subnet.bicep'

param virtualNetworkName = 'test-network'
param subnetName = 'integration'
param restrictStorageToSubnet = true
param subnetProperties = {
  addressPrefix: '10.0.0.0/27'
  defaultOutboundAccess: false
  delegations: [
    {
      name: 'functions'
      properties: {
        serviceName: 'Microsoft.App/environments'
        provisioningState: 'Succeeded'
      }
    }
  ]
  networkSecurityGroup: { id: 'nsg-id' }
  routeTable: { id: 'route-id' }
  natGateway: { id: 'nat-id' }
  privateEndpointNetworkPolicies: 'Disabled'
  privateLinkServiceNetworkPolicies: 'Enabled'
  serviceEndpointPolicies: [
    { id: 'policy-id' }
  ]
  serviceEndpoints: [
    {
      service: 'Microsoft.KeyVault'
      locations: ['*']
      provisioningState: 'Succeeded'
    }
  ]
  provisioningState: 'Succeeded'
}
