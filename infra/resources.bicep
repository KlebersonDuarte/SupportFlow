param location string
param tags object
param presenterIp string
param adminObjectId string
param adminLogin string
param imageDigest string
@secure()
param jwtKey string

var suffix = uniqueString(resourceGroup().id)
var deployApi = imageDigest != 'foundation'

resource network 'Microsoft.Network/virtualNetworks@2024-05-01' = {
  name: 'vnet-${suffix}'
  location: location
  tags: tags
  properties: {
    addressSpace: {
      addressPrefixes: ['10.72.0.0/16']
    }
  }
}

resource subnet 'Microsoft.Network/virtualNetworks/subnets@2024-05-01' = {
  parent: network
  name: 'apps'
  properties: {
    addressPrefix: '10.72.0.0/23'
    delegations: [
      {
        name: 'container-apps'
        properties: {
          serviceName: 'Microsoft.App/environments'
        }
      }
    ]
    serviceEndpoints: [
      { service: 'Microsoft.Sql' }
      { service: 'Microsoft.Storage' }
    ]
  }
}

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-${suffix}'
  location: location
  tags: tags
}

resource registry 'Microsoft.ContainerRegistry/registries@2025-11-01' = {
  name: 'sfd${suffix}'
  location: location
  tags: tags
  sku: { name: 'Basic' }
  properties: {
    adminUserEnabled: false
    anonymousPullEnabled: false
    roleAssignmentMode: 'LegacyRegistryPermissions'
    policies: {
      azureADAuthenticationAsArmPolicy: { status: 'enabled' }
    }
  }
}

var acrPull = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '7f951dda-4ed3-4680-a7ca-43fe172d538d')
resource pull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(registry.id, identity.id, acrPull)
  scope: registry
  properties: {
    roleDefinitionId: acrPull
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource sql 'Microsoft.Sql/servers@2023-08-01' = {
  name: 'sql-sfd-${suffix}'
  location: location
  tags: tags
  properties: {
    version: '12.0'
    minimalTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
    administrators: {
      administratorType: 'ActiveDirectory'
      azureADOnlyAuthentication: true
      principalType: 'User'
      login: adminLogin
      sid: adminObjectId
      tenantId: tenant().tenantId
    }
  }
}

resource database 'Microsoft.Sql/servers/databases@2023-08-01' = {
  parent: sql
  name: 'SupportFlow'
  location: location
  tags: tags
  sku: { name: 'Basic' }
  properties: {
    requestedBackupStorageRedundancy: 'Local'
  }
}

resource sqlNetwork 'Microsoft.Sql/servers/virtualNetworkRules@2023-08-01' = {
  parent: sql
  name: 'container-apps'
  properties: {
    virtualNetworkSubnetId: subnet.id
    ignoreMissingVnetServiceEndpoint: false
  }
}

// The presenter needs a direct connection only for the one-shot migration.
resource sqlPresenter 'Microsoft.Sql/servers/firewallRules@2023-08-01' = {
  parent: sql
  name: 'presenter'
  properties: {
    startIpAddress: presenterIp
    endIpAddress: presenterIp
  }
}

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: 'sfd${suffix}'
  location: location
  tags: tags
  kind: 'StorageV2'
  sku: { name: 'Standard_LRS' }
  properties: {
    allowBlobPublicAccess: false
    supportsHttpsTrafficOnly: true
    minimumTlsVersion: 'TLS1_2'
    allowSharedKeyAccess: true
    networkAcls: {
      bypass: 'None'
      defaultAction: 'Deny'
      virtualNetworkRules: [
        { id: subnet.id, action: 'Allow' }
      ]
    }
  }
}

resource files 'Microsoft.Storage/storageAccounts/fileServices@2023-05-01' existing = {
  name: 'default'
  parent: storage
}

resource share 'Microsoft.Storage/storageAccounts/fileServices/shares@2023-05-01' = {
  name: 'attachments'
  parent: files
  properties: {
    enabledProtocols: 'SMB'
    shareQuota: 5
  }
}

resource environment 'Microsoft.App/managedEnvironments@2025-01-01' = {
  name: 'cae-${suffix}'
  location: location
  tags: tags
  properties: {
    vnetConfiguration: {
      infrastructureSubnetId: subnet.id
      internal: false
    }
    workloadProfiles: [
      { name: 'Consumption', workloadProfileType: 'Consumption' }
    ]
  }
}

resource mount 'Microsoft.App/managedEnvironments/storages@2025-01-01' = {
  parent: environment
  name: 'private-files'
  properties: {
    azureFile: {
      accessMode: 'ReadWrite'
      accountName: storage.name
      accountKey: storage.listKeys().keys[0].value
      shareName: share.name
    }
  }
}

resource api 'Microsoft.App/containerApps@2025-01-01' = if (deployApi) {
  name: 'supportflow-${suffix}'
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${identity.id}': {}
    }
  }
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8080
        transport: 'auto'
        allowInsecure: false
        ipSecurityRestrictions: [
          {
            name: 'presenter'
            action: 'Allow'
            ipAddressRange: '${presenterIp}/32'
          }
        ]
      }
      registries: [
        { server: registry.properties.loginServer, identity: identity.id }
      ]
      secrets: [
        { name: 'jwt-key', value: jwtKey }
      ]
    }
    template: {
      scale: { minReplicas: 1, maxReplicas: 1 }
      containers: [
        {
          name: 'api'
          image: '${registry.properties.loginServer}/supportflow@${imageDigest}'
          resources: { cpu: json('0.5'), memory: '1Gi' }
          env: [
            { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
            { name: 'Hosting__HttpsAtIngress', value: 'true' }
            { name: 'Jwt__Key', secretRef: 'jwt-key' }
            { name: 'Attachments__Directory', value: '/attachments' }
            {
              name: 'ConnectionStrings__SupportFlow'
              value: 'Server=tcp:${sql.properties.fullyQualifiedDomainName},1433;Database=${database.name};Authentication=Active Directory Managed Identity;User Id=${identity.properties.clientId};Encrypt=True;TrustServerCertificate=False;'
            }
          ]
          volumeMounts: [
            { volumeName: 'attachments', mountPath: '/attachments' }
          ]
        }
      ]
      volumes: [
        {
          name: 'attachments'
          storageType: 'AzureFile'
          storageName: mount.name
          mountOptions: 'uid=1654,gid=1654,file_mode=0600,dir_mode=0700'
        }
      ]
    }
  }
  dependsOn: [pull, sqlNetwork]
}

output registryName string = registry.name
output registryEndpoint string = registry.properties.loginServer
output sqlHost string = sql.properties.fullyQualifiedDomainName
output clientId string = identity.properties.clientId
output apiUrl string = deployApi ? 'https://${api!.properties.configuration.ingress.fqdn}' : ''
