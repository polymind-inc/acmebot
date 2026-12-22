targetScope = 'resourceGroup'

param virtualNetworkName string
param subnetName string
param subnetProperties object
param restrictStorageToSubnet bool

var flexService = 'Microsoft.App/environments'
var endpoints = subnetProperties.?serviceEndpoints ?? []
var services = map(endpoints, endpoint => toLower(endpoint.service))
var hasStorageEndpoint = contains(services, 'microsoft.storage') || contains(services, 'microsoft.storage.global')
var addStorageEndpoint = restrictStorageToSubnet && !hasStorageEndpoint
var delegations = subnetProperties.?delegations ?? []
var conflicts = filter(delegations, delegation => delegation.properties.serviceName !~ flexService)
var updateSubnet = empty(conflicts)
  ? empty(delegations) || addStorageEndpoint
  : fail('Select an undelegated subnet or one delegated to Microsoft.App/environments')

var writableDelegations = empty(delegations) ? [
  {
    name: 'flexConsumption'
    properties: {
      serviceName: flexService
    }
  }
] : map(delegations, delegation => {
  name: delegation.name
  properties: {
    serviceName: delegation.properties.serviceName
  }
})
var writableEndpoints = map(endpoints, endpoint => {
  service: endpoint.service
  locations: endpoint.?locations
  networkIdentifier: endpoint.?networkIdentifier
})

// Subnet PUT replaces the writable settings. Keep references and omit service-managed state.
resource subnet 'Microsoft.Network/virtualNetworks/subnets@2025-05-01' = if (updateSubnet) {
  name: '${virtualNetworkName}/${subnetName}'
  properties: {
    addressPrefix: subnetProperties.?addressPrefix
    addressPrefixes: subnetProperties.?addressPrefixes
    applicationGatewayIPConfigurations: subnetProperties.?applicationGatewayIPConfigurations
    defaultOutboundAccess: subnetProperties.?defaultOutboundAccess
    delegations: writableDelegations
    ipAllocations: subnetProperties.?ipAllocations
    ipamPoolPrefixAllocations: subnetProperties.?ipamPoolPrefixAllocations
    natGateway: subnetProperties.?natGateway
    networkSecurityGroup: subnetProperties.?networkSecurityGroup
    privateEndpointNetworkPolicies: subnetProperties.?privateEndpointNetworkPolicies
    privateLinkServiceNetworkPolicies: subnetProperties.?privateLinkServiceNetworkPolicies
    routeTable: subnetProperties.?routeTable
    serviceEndpointPolicies: subnetProperties.?serviceEndpointPolicies
    serviceEndpoints: addStorageEndpoint ? concat(writableEndpoints, [{ service: 'Microsoft.Storage' }]) : writableEndpoints
    serviceGateway: subnetProperties.?serviceGateway
    sharingScope: subnetProperties.?sharingScope
  }
}
