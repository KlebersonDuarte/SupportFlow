targetScope = 'subscription'

@minLength(3)
@maxLength(24)
param environmentName string
param location string
@minLength(7)
@maxLength(15)
param presenterIp string
@minLength(36)
@maxLength(36)
param adminObjectId string
@minLength(1)
param adminLogin string
@description('Use foundation for the first pass and a sha256 digest for the second.')
param imageDigest string
@secure()
@minLength(44)
param jwtKey string

var tags = {
  'azd-env-name': environmentName
  project: 'supportflow'
  purpose: 'temporary-demo'
}

resource group 'Microsoft.Resources/resourceGroups@2024-03-01' = {
  name: 'rg-supportflow-${environmentName}'
  location: location
  tags: tags
}

module stack './resources.bicep' = {
  name: 'supportflow-${environmentName}'
  scope: group
  params: {
    location: location
    tags: tags
    presenterIp: presenterIp
    adminObjectId: adminObjectId
    adminLogin: adminLogin
    imageDigest: imageDigest
    jwtKey: jwtKey
  }
}

output AZURE_RESOURCE_GROUP string = group.name
output AZURE_CONTAINER_REGISTRY_NAME string = stack.outputs.registryName
output AZURE_CONTAINER_REGISTRY_ENDPOINT string = stack.outputs.registryEndpoint
output SUPPORTFLOW_SQL_HOST string = stack.outputs.sqlHost
output SUPPORTFLOW_RUNTIME_CLIENT_ID string = stack.outputs.clientId
output SUPPORTFLOW_API_URL string = stack.outputs.apiUrl
