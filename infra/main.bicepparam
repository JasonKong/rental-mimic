using 'main.bicep'

// Nothing secret is written here: each secret is read from the environment of whoever deploys.
// The values that are not secret are the owner's to set.

// The first deployment has no images yet: set DEPLOY_APPS=false, build and push the images, then
// deploy again with DEPLOY_APPS=true and their tags (infra/README.md).
param deployApps = toLower(readEnvironmentVariable('DEPLOY_APPS', 'true')) == 'true'
param appImage = readEnvironmentVariable('APP_IMAGE', '')
param storefrontImage = readEnvironmentVariable('STOREFRONT_IMAGE', '')

// Only when the images' packages on GitHub are private.
param registryUser = readEnvironmentVariable('REGISTRY_USER', '')
param registryToken = readEnvironmentVariable('REGISTRY_TOKEN', '')

param sqlAdminPassword = readEnvironmentVariable('SQL_ADMIN_PASSWORD')
param seedPassword = readEnvironmentVariable('SEED_PASSWORD')
param storefrontToken = readEnvironmentVariable('STOREFRONT_TOKEN')
param revalidateSecret = readEnvironmentVariable('REVALIDATE_SECRET')
// The Mailpit page's user name is owner.
param mailpitUiAuth = 'owner:${readEnvironmentVariable('MAILPIT_PASSWORD')}'

// Fake until the owner has Stripe's test keys; then STRIPE_SECRET_KEY and STRIPE_WEBHOOK_SECRET too.
param paymentsProvider = readEnvironmentVariable('PAYMENTS_PROVIDER', 'Fake')
param stripeSecretKey = readEnvironmentVariable('STRIPE_SECRET_KEY', '')
param stripeWebhookSecret = readEnvironmentVariable('STRIPE_WEBHOOK_SECRET', '')

param alertEmail = readEnvironmentVariable('ALERT_EMAIL')
param monthlyBudget = int(readEnvironmentVariable('MONTHLY_BUDGET'))
