targetScope = 'resourceGroup'

param storageAccountName string
param location string
param tags object
param storageProperties object
param subnetId string

// Apply the subnet rule only after the Storage service endpoint is provisioned.
resource storageAccount 'Microsoft.Storage/storageAccounts@2025-06-01' = {
  name: storageAccountName
  location: location
  kind: 'StorageV2'
  tags: tags
  sku: {
    name: 'Standard_LRS'
  }
  properties: {
    ...storageProperties
    networkAcls: {
      defaultAction: 'Deny'
      bypass: 'None'
      ipRules: []
      ipv6Rules: []
      resourceAccessRules: []
      virtualNetworkRules: [
        {
          id: subnetId
          action: 'Allow'
        }
      ]
    }
  }
}
