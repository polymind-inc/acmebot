using '../../modules/create_network.bicep'

param location = 'japaneast'
param virtualNetworkName = 'test-network'
param addressPrefixes = ['10.1.0.0/16']
param subnetName = 'integration'
param subnetPrefix = '10.1.0.0/24'
param restrictStorageToSubnet = true
