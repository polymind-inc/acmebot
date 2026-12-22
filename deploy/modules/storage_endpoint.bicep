targetScope = 'resourceGroup'

param virtualNetworkName string
param subnetName string
param subnetProperties object

var endpoints = subnetProperties.?serviceEndpoints ?? []
var services = map(endpoints, endpoint => toLower(endpoint.service))
var hasStorageEndpoint = contains(services, 'microsoft.storage') || contains(services, 'microsoft.storage.global')
var delegations = subnetProperties.?delegations ?? []
var delegatedServices = map(delegations, delegation => toLower(delegation.properties.serviceName))
var writableDelegations = map(delegations, delegation => {
  name: delegation.name
  properties: {
    serviceName: delegation.properties.serviceName
  }
})

// Subnet PUT replaces the writable settings. Keep references and omit service-managed state.
resource subnet 'Microsoft.Network/virtualNetworks/subnets@2025-05-01' = if (!hasStorageEndpoint) {
  name: '${virtualNetworkName}/${subnetName}'
  properties: {
    addressPrefix: subnetProperties.?addressPrefix
    addressPrefixes: subnetProperties.?addressPrefixes
    applicationGatewayIPConfigurations: subnetProperties.?applicationGatewayIPConfigurations
    defaultOutboundAccess: subnetProperties.?defaultOutboundAccess
    // VirtualNetworkCombo filters on size only. Never modify a subnet without the Flex delegation.
    delegations: contains(delegatedServices, 'microsoft.app/environments')
      ? writableDelegations
      : fail('Select a subnet delegated to Microsoft.App/environments')
    ipAllocations: subnetProperties.?ipAllocations
    ipamPoolPrefixAllocations: subnetProperties.?ipamPoolPrefixAllocations
    natGateway: subnetProperties.?natGateway
    networkSecurityGroup: subnetProperties.?networkSecurityGroup
    privateEndpointNetworkPolicies: subnetProperties.?privateEndpointNetworkPolicies
    privateLinkServiceNetworkPolicies: subnetProperties.?privateLinkServiceNetworkPolicies
    routeTable: subnetProperties.?routeTable
    serviceEndpointPolicies: subnetProperties.?serviceEndpointPolicies
    serviceEndpoints: concat(map(endpoints, endpoint => {
      service: endpoint.service
      locations: endpoint.?locations
      networkIdentifier: endpoint.?networkIdentifier
    }), [
      {
        service: 'Microsoft.Storage'
      }
    ])
    serviceGateway: subnetProperties.?serviceGateway
    sharingScope: subnetProperties.?sharingScope
  }
}
