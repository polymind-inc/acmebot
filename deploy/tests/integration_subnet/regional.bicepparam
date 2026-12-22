using '../../modules/integration_subnet.bicep'

param virtualNetworkName = 'test-network'
param subnetName = 'integration'
param restrictStorageToSubnet = true
param expectedPrefix = '10.0.0.0/27'
param subnetProperties = {
  addressPrefix: '10.0.0.0/27'
  delegations: [
    { name: 'functions', properties: { serviceName: 'Microsoft.App/environments' } }
  ]
  serviceEndpoints: [
    { service: 'Microsoft.Storage' }
  ]
}
