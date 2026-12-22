targetScope = 'resourceGroup'

param location string
param virtualNetworkName string
param addressPrefixes string[]
param subnetName string
param subnetPrefix string
param restrictStorageToSubnet bool
param tags object = {}

// Never replace an existing network or its collection of subnets on redeployment.
@onlyIfNotExists()
resource network 'Microsoft.Network/virtualNetworks@2025-05-01' = if (!empty(addressPrefixes)) {
  name: virtualNetworkName
  location: location
  tags: tags
  properties: {
    addressSpace: {
      addressPrefixes: addressPrefixes
    }
  }
}

@onlyIfNotExists()
resource subnet 'Microsoft.Network/virtualNetworks/subnets@2025-05-01' = {
  parent: network
  name: subnetName
  properties: {
    addressPrefix: subnetPrefix
    delegations: [
      {
        name: 'flexConsumption'
        properties: {
          serviceName: 'Microsoft.App/environments'
        }
      }
    ]
    serviceEndpoints: restrictStorageToSubnet ? [{ service: 'Microsoft.Storage' }] : []
  }
}
