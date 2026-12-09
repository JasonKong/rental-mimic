// The public demo's cloud resources (M14): option A of the design, in one resource group.
//
//   az deployment group what-if --resource-group <group> --parameters infra/main.bicepparam
//   az deployment group create  --resource-group <group> --parameters infra/main.bicepparam
//
// Nothing here holds a secret: every secret is a secure parameter, read from the environment by
// main.bicepparam, and ends up in the host's own secret store (Container Apps secrets). infra/README.md
// says how to run it.

targetScope = 'resourceGroup'

// ---------------------------------------------------------------------------------------------
// Parameters
// ---------------------------------------------------------------------------------------------

@description('Where the resources go. Australia East is the nearest region with every service used here.')
param location string = resourceGroup().location

@description('A short lowercase name the resources start with.')
@minLength(3)
@maxLength(12)
param namePrefix string = 'rentalmimic'

@description('False makes only what the apps need (the environment, the database, the storage), so that the first images can be built and pushed before the apps are created.')
param deployApps bool = true

@description('The app image, with its tag, such as ghcr.io/<owner>/rental-mimic:<commit>. Needed when deployApps is true.')
param appImage string = ''

@description('The storefront image, with its tag. Needed when deployApps is true.')
param storefrontImage string = ''

@description('A GitHub account that may read the images, when their packages are private. Leave both empty when they are public.')
param registryUser string = ''

@description('A token of that account that may read packages.')
@secure()
param registryToken string = ''

@description('The Mailpit image, the same tag as compose.yaml.')
param mailpitImage string = 'axllent/mailpit:v1.34.1'

@description('The SQL administrator login.')
param sqlAdminLogin string = 'rentalmimicadmin'

@description('The SQL administrator password.')
@secure()
param sqlAdminPassword string

@description('Every seeded user\'s password.')
@secure()
param seedPassword string

@description('What the storefront sends the API to prove it is the storefront.')
@secure()
param storefrontToken string

@description('What the API sends the storefront to say its pages are out of date: at least 32 characters.')
@secure()
@minLength(32)
param revalidateSecret string

@description('The login of the Mailpit web page, which is open to the internet behind it: owner:<password>.')
@secure()
param mailpitUiAuth string

@description('Fake until the owner has Stripe\'s test keys.')
@allowed(['Fake', 'Stripe'])
param paymentsProvider string = 'Fake'

@description('Stripe\'s test secret key (sk_test_ or rk_test_). Needed when paymentsProvider is Stripe.')
@secure()
param stripeSecretKey string = ''

@description('The signing secret of the Stripe webhook endpoint (whsec_). Needed when paymentsProvider is Stripe.')
@secure()
param stripeWebhookSecret string = ''

@description('Where the budget\'s notices go.')
param alertEmail string

@description('The most the owner has agreed to spend in a month, in the billing currency. The budget warns at 80% and again when the forecast reaches 100%.')
@minValue(1)
param monthlyBudget int

@description('The first day of the month the budget starts in. The default is this month.')
param budgetStart string = utcNow('yyyy-MM-01')

// ---------------------------------------------------------------------------------------------
// Names and settings shared by the apps and the jobs
// ---------------------------------------------------------------------------------------------

var unique = uniqueString(resourceGroup().id)
var appName = '${namePrefix}-app'
var storefrontName = '${namePrefix}-web'
var mailpitName = '${namePrefix}-mail'
var databaseName = 'RentalMimicDemo'

// The apps' addresses are built from the environment's domain, so that the API and the storefront
// can name each other without either one waiting for the other to exist.
var appUrl = 'https://${appName}.${containerEnv.properties.defaultDomain}'
var storefrontUrl = 'https://${storefrontName}.${containerEnv.properties.defaultDomain}'

// The API is the app image run as the Demo environment, whose seed and settings the demo uses.
var apiSecrets = concat(
  [
    {
      name: 'sql-connection'
      value: 'Server=tcp:${sqlServer.properties.fullyQualifiedDomainName},1433;Database=${databaseName};User ID=${sqlAdminLogin};Password=${sqlAdminPassword};Encrypt=True;TrustServerCertificate=False;Connection Timeout=60'
    }
    { name: 'seed-password', value: seedPassword }
    { name: 'storefront-token', value: storefrontToken }
    { name: 'revalidate-secret', value: revalidateSecret }
  ],
  empty(stripeSecretKey) ? [] : [{ name: 'stripe-secret-key', value: stripeSecretKey }],
  empty(stripeWebhookSecret) ? [] : [{ name: 'stripe-webhook-secret', value: stripeWebhookSecret }]
)

var apiEnv = concat(
  [
    { name: 'ASPNETCORE_ENVIRONMENT', value: 'Demo' }
    // Behind the platform's proxy: the client's address and the https scheme come from its headers.
    { name: 'ASPNETCORE_FORWARDEDHEADERS_ENABLED', value: 'true' }
    // Migrating and seeding are steps of their own, not part of starting.
    { name: 'Database__MigrateOnStartup', value: 'false' }
    { name: 'Seed__OnStartup', value: 'false' }
    { name: 'ConnectionStrings__RentalMimic', secretRef: 'sql-connection' }
    { name: 'Seed__Password', secretRef: 'seed-password' }
    { name: 'Storefront__ApiToken', secretRef: 'storefront-token' }
    { name: 'Storefront__RevalidateUrl', value: '${storefrontUrl}/hooks/revalidate' }
    { name: 'Storefront__RevalidateSecret', secretRef: 'revalidate-secret' }
    { name: 'Email__SmtpHost', value: mailpitName }
    { name: 'Email__SmtpPort', value: '1025' }
    { name: 'Email__SiteUrl', value: storefrontUrl }
    { name: 'Payments__Provider', value: paymentsProvider }
  ],
  empty(stripeSecretKey) ? [] : [{ name: 'Payments__Stripe__SecretKey', secretRef: 'stripe-secret-key' }],
  empty(stripeWebhookSecret) ? [] : [{ name: 'Payments__Stripe__WebhookSecret', secretRef: 'stripe-webhook-secret' }]
)

// The product pictures are files, kept on the Azure Files share and mounted where the image looks.
var imagesVolume = [
  {
    name: 'images'
    storageType: 'AzureFile'
    storageName: imagesStorage.name
    // The image runs as a user that is not root (APP_UID, 1654 in the .NET images).
    mountOptions: 'uid=1654,gid=1654,file_mode=0770,dir_mode=0770,nobrl'
  }
]
var imagesMount = [{ volumeName: 'images', mountPath: '/data/images' }]

var registries = empty(registryToken)
  ? []
  : [{ server: 'ghcr.io', username: registryUser, passwordSecretRef: 'registry-token' }]
var registrySecrets = empty(registryToken) ? [] : [{ name: 'registry-token', value: registryToken }]

// ---------------------------------------------------------------------------------------------
// Logs, storage, database
// ---------------------------------------------------------------------------------------------

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: '${namePrefix}-logs'
  location: location
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
    // The free allowance is 5 GB a month; this stops the demo going past it by accident.
    workspaceCapping: { dailyQuotaGb: json('0.1') }
  }
}

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: 'st${take(namePrefix, 9)}${unique}'
  location: location
  kind: 'StorageV2'
  sku: { name: 'Standard_LRS' }
  properties: {
    minimumTlsVersion: 'TLS1_2'
    allowBlobPublicAccess: false
    supportsHttpsTrafficOnly: true
  }
}

resource fileServices 'Microsoft.Storage/storageAccounts/fileServices@2023-05-01' = {
  parent: storage
  name: 'default'
}

resource imagesShare 'Microsoft.Storage/storageAccounts/fileServices/shares@2023-05-01' = {
  parent: fileServices
  name: 'images'
  properties: {
    // The pictures are small and few: the demo's seed writes 60.
    shareQuota: 5
    enabledProtocols: 'SMB'
  }
}

resource sqlServer 'Microsoft.Sql/servers@2023-08-01-preview' = {
  name: 'sql-${namePrefix}-${unique}'
  location: location
  properties: {
    administratorLogin: sqlAdminLogin
    administratorLoginPassword: sqlAdminPassword
    minimalTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
  }
}

// The Container Apps reach the server over its public address, so Azure's own services are let in;
// the server still wants the login and password.
resource allowAzure 'Microsoft.Sql/servers/firewallRules@2023-08-01-preview' = {
  parent: sqlServer
  name: 'AllowAllWindowsAzureIps'
  properties: { startIpAddress: '0.0.0.0', endIpAddress: '0.0.0.0' }
}

// Azure SQL Database's free offer: a serverless General Purpose database with a monthly grant of
// 100,000 vCore seconds and 32 GB. Past the grant it pauses until the next month rather than bill.
resource database 'Microsoft.Sql/servers/databases@2023-08-01-preview' = {
  parent: sqlServer
  name: databaseName
  location: location
  sku: { name: 'GP_S_Gen5', tier: 'GeneralPurpose', family: 'Gen5', capacity: 2 }
  properties: {
    useFreeLimit: true
    freeLimitExhaustionBehavior: 'AutoPause'
    autoPauseDelay: 60
    minCapacity: json('0.5')
    maxSizeBytes: 34359738368
    requestedBackupStorageRedundancy: 'Local'
    zoneRedundant: false
  }
}

// ---------------------------------------------------------------------------------------------
// The Container Apps environment (Consumption plan)
// ---------------------------------------------------------------------------------------------

resource containerEnv 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: '${namePrefix}-env'
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logs.properties.customerId
        sharedKey: logs.listKeys().primarySharedKey
      }
    }
  }
}

resource imagesStorage 'Microsoft.App/managedEnvironments/storages@2024-03-01' = {
  parent: containerEnv
  name: 'images'
  properties: {
    azureFile: {
      accountName: storage.name
      accountKey: storage.listKeys().keys[0].value
      shareName: imagesShare.name
      accessMode: 'ReadWrite'
    }
  }
}

// ---------------------------------------------------------------------------------------------
// The apps
// ---------------------------------------------------------------------------------------------

// The API and the back office. It keeps exactly one replica, always: the jobs that cancel unpaid
// orders and refund, the email outbox and SignalR all run inside it, so none means they stop and
// two means they run twice.
resource app 'Microsoft.App/containerApps@2024-03-01' = if (deployApps) {
  name: appName
  location: location
  properties: {
    managedEnvironmentId: containerEnv.id
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: { external: true, targetPort: 8080, transport: 'auto', allowInsecure: false }
      secrets: concat(apiSecrets, registrySecrets)
      registries: registries
    }
    template: {
      containers: [
        {
          name: 'app'
          image: appImage
          resources: { cpu: json('0.5'), memory: '1Gi' }
          env: apiEnv
          volumeMounts: imagesMount
          probes: [
            { type: 'Startup', httpGet: { path: '/api/health/live', port: 8080 }, periodSeconds: 5, failureThreshold: 30 }
            { type: 'Liveness', httpGet: { path: '/api/health/live', port: 8080 }, periodSeconds: 30, failureThreshold: 3 }
            { type: 'Readiness', httpGet: { path: '/api/health/ready', port: 8080 }, periodSeconds: 10, failureThreshold: 6 }
          ]
        }
      ]
      volumes: imagesVolume
      scale: { minReplicas: 1, maxReplicas: 1 }
    }
  }
  dependsOn: [database]
}

// The public website. Its cached reads and the revalidate hook live in one process, so it never has
// more than one replica; it may have none while nobody visits.
resource storefront 'Microsoft.App/containerApps@2024-03-01' = if (deployApps) {
  name: storefrontName
  location: location
  properties: {
    managedEnvironmentId: containerEnv.id
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: { external: true, targetPort: 3000, transport: 'auto', allowInsecure: false }
      secrets: concat(
        [
          { name: 'storefront-token', value: storefrontToken }
          { name: 'revalidate-secret', value: revalidateSecret }
        ],
        registrySecrets
      )
      registries: registries
    }
    template: {
      containers: [
        {
          name: 'storefront'
          image: storefrontImage
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          env: [
            { name: 'API_URL', value: appUrl }
            { name: 'API_TOKEN', secretRef: 'storefront-token' }
            { name: 'REVALIDATE_SECRET', secretRef: 'revalidate-secret' }
            { name: 'SITE_URL', value: storefrontUrl }
            // A public demo: search engines are told to keep out.
            { name: 'NO_INDEX', value: 'true' }
          ]
          probes: [
            { type: 'Startup', httpGet: { path: '/health', port: 3000 }, periodSeconds: 3, failureThreshold: 30 }
            { type: 'Liveness', httpGet: { path: '/health', port: 3000 }, periodSeconds: 30, failureThreshold: 3 }
          ]
        }
      ]
      scale: { minReplicas: 0, maxReplicas: 1 }
    }
  }
}

// Mailpit takes every email the demo sends. Its SMTP port is open inside the environment only; its
// web page is open to the internet behind a password. Its messages are in memory: a restart empties it.
resource mailpit 'Microsoft.App/containerApps@2024-03-01' = if (deployApps) {
  name: mailpitName
  location: location
  properties: {
    managedEnvironmentId: containerEnv.id
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8025
        transport: 'auto'
        allowInsecure: false
        additionalPortMappings: [{ external: false, targetPort: 1025, exposedPort: 1025 }]
      }
      secrets: [{ name: 'ui-auth', value: mailpitUiAuth }]
    }
    template: {
      containers: [
        {
          name: 'mailpit'
          image: mailpitImage
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          env: [
            { name: 'MP_UI_AUTH', secretRef: 'ui-auth' }
            { name: 'MP_MAX_MESSAGES', value: '500' }
          ]
        }
      ]
      scale: { minReplicas: 1, maxReplicas: 1 }
    }
  }
}

// ---------------------------------------------------------------------------------------------
// The jobs: the migrations, and the demo's nightly reset
// ---------------------------------------------------------------------------------------------

// Run by the deploy workflow before it moves the apps to a new image: the app image's migrate command.
resource migrateJob 'Microsoft.App/jobs@2024-03-01' = if (deployApps) {
  name: '${namePrefix}-migrate'
  location: location
  properties: {
    environmentId: containerEnv.id
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 900
      replicaRetryLimit: 0
      manualTriggerConfig: { parallelism: 1, replicaCompletionCount: 1 }
      secrets: concat(apiSecrets, registrySecrets)
      registries: registries
    }
    template: {
      containers: [
        {
          name: 'migrate'
          image: appImage
          args: ['migrate']
          resources: { cpu: json('0.5'), memory: '1Gi' }
          env: apiEnv
        }
      ]
    }
  }
  dependsOn: [database]
}

// Every night at 13:00 UTC, which is 02:00 in New Zealand in summer and 01:00 in winter: the database
// is emptied and seeded again. A job's cron is always in UTC.
resource resetJob 'Microsoft.App/jobs@2024-03-01' = if (deployApps) {
  name: '${namePrefix}-reset'
  location: location
  properties: {
    environmentId: containerEnv.id
    configuration: {
      triggerType: 'Schedule'
      replicaTimeout: 1800
      replicaRetryLimit: 1
      scheduleTriggerConfig: { cronExpression: '0 13 * * *', parallelism: 1, replicaCompletionCount: 1 }
      secrets: concat(apiSecrets, registrySecrets)
      registries: registries
    }
    template: {
      containers: [
        {
          name: 'reset'
          image: appImage
          args: ['reset']
          resources: { cpu: json('0.5'), memory: '1Gi' }
          env: apiEnv
          volumeMounts: imagesMount
        }
      ]
      volumes: imagesVolume
    }
  }
  dependsOn: [database]
}

// ---------------------------------------------------------------------------------------------
// The budget
// ---------------------------------------------------------------------------------------------

resource budget 'Microsoft.Consumption/budgets@2023-05-01' = {
  name: '${namePrefix}-monthly'
  properties: {
    category: 'Cost'
    amount: monthlyBudget
    timeGrain: 'Monthly'
    timePeriod: { startDate: budgetStart }
    notifications: {
      actual80: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 80
        thresholdType: 'Actual'
        contactEmails: [alertEmail]
      }
      forecast100: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 100
        thresholdType: 'Forecasted'
        contactEmails: [alertEmail]
      }
    }
  }
}

// ---------------------------------------------------------------------------------------------
// Outputs: addresses, for the deploy workflow and the owner. No secrets.
// ---------------------------------------------------------------------------------------------

output backOfficeUrl string = appUrl
output storefrontUrl string = storefrontUrl
output mailpitUrl string = 'https://${mailpitName}.${containerEnv.properties.defaultDomain}'
output sqlServerName string = sqlServer.name
output environmentName string = containerEnv.name
output appName string = appName
output storefrontAppName string = storefrontName
output migrateJobName string = '${namePrefix}-migrate'
output resetJobName string = '${namePrefix}-reset'
