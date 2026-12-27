// Everything the API needs in Azure. How to use it: docs/deploy-azure.md

@description('Name of the web app, which becomes https://NAME.azurewebsites.net. Must be unique in all of Azure.')
@minLength(3)
@maxLength(40)
param appName string

@description('F1 is free but sleeps when idle. B1 costs money every month and stays awake.')
@allowed(['F1', 'B1'])
param appServiceSku string = 'F1'

@description('Who may deploy, exactly as GitHub names it: repo:OWNER@OWNER_ID/REPO@REPO_ID:ref:refs/heads/main')
param githubSubject string

@secure()
@minLength(16)
param databasePassword string

@description('Signs the login tokens. At least 32 random characters.')
@secure()
@minLength(32)
param jwtKey string

param location string = resourceGroup().location

var databaseUser = 'ledger'
var websiteContributor = 'de139f84-1756-47ae-9be6-808fbbe84772' // a built-in Azure role

// ---- Database ----

resource postgres 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' = {
  name: '${appName}-db'
  location: location
  sku: {
    name: 'Standard_B1ms' // the size in Azure's 12-month free offer
    tier: 'Burstable'
  }
  properties: {
    version: '16' // the same version the tests use
    administratorLogin: databaseUser
    administratorLoginPassword: databasePassword
    storage: {
      storageSizeGB: 32
      autoGrow: 'Disabled' // growing past 32 GB would leave the free offer
    }
    backup: {
      backupRetentionDays: 7
      geoRedundantBackup: 'Disabled'
    }
    highAvailability: {
      mode: 'Disabled'
    }
  }

  resource database 'databases' = {
    name: 'ledger'
  }

  // This special range means "anything inside Azure", other customers included, so the password
  // is what protects the data. A private network would be tighter, but needs a paid plan.
  resource allowAzure 'firewallRules' = {
    name: 'AllowAzure'
    properties: {
      startIpAddress: '0.0.0.0'
      endIpAddress: '0.0.0.0'
    }
  }
}

// ---- Web app ----

resource plan 'Microsoft.Web/serverfarms@2023-12-01' = {
  name: '${appName}-plan'
  location: location
  kind: 'linux'
  sku: {
    name: appServiceSku
  }
  properties: {
    reserved: true // means Linux
  }
}

resource app 'Microsoft.Web/sites@2023-12-01' = {
  name: appName
  location: location
  kind: 'app,linux'
  properties: {
    serverFarmId: plan.id
    httpsOnly: true
    siteConfig: {
      linuxFxVersion: 'DOTNETCORE|10.0'
      appCommandLine: 'dotnet Ledger.Api.dll'
      alwaysOn: appServiceSku != 'F1' // the free plan doesn't have it
      minTlsVersion: '1.2'
      ftpsState: 'Disabled'
      appSettings: [
        {
          name: 'ConnectionStrings__Ledger'
          value: 'Host=${postgres.properties.fullyQualifiedDomainName};Database=ledger;Username=${databaseUser};Password="${databasePassword}";SSL Mode=VerifyFull'
        }
        {
          name: 'Jwt__Key'
          value: jwtKey
        }
        {
          name: 'Database__MigrateOnStartup'
          value: 'true'
        }
        {
          // Azure's front end receives the request and passes it on. This makes the app use the
          // caller's real address, which the rate limits need, instead of the front end's.
          name: 'ASPNETCORE_FORWARDEDHEADERS_ENABLED'
          value: 'true'
        }
        {
          name: 'ASPNETCORE_HTTPS_PORT'
          value: '443'
        }
      ]
    }
  }

  // No password logins for deploying. GitHub uses the identity below.
  resource noFtpPassword 'basicPublishingCredentialsPolicies' = {
    name: 'ftp'
    properties: {
      allow: false
    }
  }
  resource noScmPassword 'basicPublishingCredentialsPolicies' = {
    name: 'scm'
    properties: {
      allow: false
    }
  }
}

// ---- Lets GitHub Actions deploy, from the main branch of one repository, to this one app ----

resource deployer 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: '${appName}-deployer'
  location: location

  resource github 'federatedIdentityCredentials' = {
    name: 'github-main'
    properties: {
      issuer: 'https://token.actions.githubusercontent.com'
      subject: githubSubject
      audiences: ['api://AzureADTokenExchange']
    }
  }
}

resource deployerMayDeploy 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(app.id, deployer.id, websiteContributor)
  scope: app
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', websiteContributor)
    principalId: deployer.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// ---- Copy these into the GitHub repository's variables. None of them is a secret. ----

output AZURE_WEBAPP_NAME string = app.name
output AZURE_CLIENT_ID string = deployer.properties.clientId
output AZURE_TENANT_ID string = tenant().tenantId
output AZURE_SUBSCRIPTION_ID string = subscription().subscriptionId
output url string = 'https://${app.properties.defaultHostName}'
