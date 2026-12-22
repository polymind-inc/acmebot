using '../../modules/create_network.bicep'

param location = 'japaneast'
param virtualNetworkName = 'test-network'
param addressPrefixes = []
param subnetName = 'integration'
param subnetPrefix = '10.1.0.0/24'
param restrictStorageToSubnet = false
