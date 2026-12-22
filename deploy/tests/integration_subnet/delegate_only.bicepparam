using '../../modules/integration_subnet.bicep'

param virtualNetworkName = 'test-network'
param subnetName = 'integration'
param restrictStorageToSubnet = false
param subnetProperties = {
  addressPrefix: '10.0.0.0/27'
  delegations: []
  serviceEndpoints: [
    { service: 'Microsoft.KeyVault', locations: ['*'] }
  ]
}
