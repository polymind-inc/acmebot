using '../../modules/integration_subnet.bicep'

param virtualNetworkName = 'test-network'
param subnetName = 'integration'
param subnetProperties = {
  addressPrefix: '10.0.0.0/27'
  serviceEndpoints: [
    { service: 'Microsoft.Storage.Global' }
  ]
}
