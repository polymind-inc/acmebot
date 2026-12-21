using '../../modules/storage_firewall.bicep'

param storageAccountName = 'teststorage'
param location = 'eastus'
param tags = {}
param storageProperties = {
  supportsHttpsTrafficOnly: true
  allowBlobPublicAccess: false
  minimumTlsVersion: 'TLS1_2'
}
param subnetId = '/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/network/providers/Microsoft.Network/virtualNetworks/test-network/subnets/integration'
