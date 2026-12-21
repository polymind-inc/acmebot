using '../../modules/storage_endpoint.bicep'

param virtualNetworkName = 'test-network'
param subnetName = 'integration'
param subnetProperties = {
  serviceEndpoints: [
    { service: 'Microsoft.Storage' }
  ]
}
