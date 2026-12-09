# infra: the public demo's cloud resources (M14)

Bicep files for option A of the design: the app, the storefront and Mailpit as Container Apps, two
Container Apps jobs (the migrations and the nightly reset), an Azure Files share for the product
pictures, Azure SQL Database on its free offer, a Log Analytics workspace and a monthly budget. See
"Going live" in [docs/design.md](../docs/design.md) for why.

Nothing here is created until someone deploys it, and the files hold no secrets: each secret is a
secure parameter that [main.bicepparam](main.bicepparam) reads from the environment of whoever
deploys, and it ends up in the host's own secret store (Container Apps secrets).

## What you need

- The Azure CLI (`az`) with Bicep (`az bicep install`), and an Azure subscription.
- A resource group in Australia East: `az group create --name rental-mimic --location australiaeast`.

## Check before anything is created

```bash
az bicep build --file infra/main.bicep --stdout > /dev/null   # needs no login; CI runs it
az deployment group what-if --resource-group rental-mimic --parameters infra/main.bicepparam
```

`what-if` lists what a deployment would create or change and creates nothing. Read it, and the
providers' prices, before the first deployment: the budget below only warns, it does not stop spending.

## Settings

Set these in the shell that runs `az`. Pick the passwords yourself, and keep them in a password manager.

| Variable | What it is |
| --- | --- |
| `SQL_ADMIN_PASSWORD` | The SQL administrator password |
| `SEED_PASSWORD` | Every seeded user's password |
| `STOREFRONT_TOKEN` | What the storefront sends the API to prove it is the storefront |
| `REVALIDATE_SECRET` | What the API sends the storefront; at least 32 characters |
| `MAILPIT_PASSWORD` | The password of the Mailpit page; the user name is `owner` |
| `ALERT_EMAIL` | Where the budget's notices go |
| `MONTHLY_BUDGET` | The most you have agreed to spend in a month, in the billing currency |
| `DEPLOY_APPS` | `false` for the first deployment, `true` (the default) after it |
| `APP_IMAGE`, `STOREFRONT_IMAGE` | The images with their tags, once they exist |
| `REGISTRY_USER`, `REGISTRY_TOKEN` | Only if the images' packages on GitHub are private |
| `PAYMENTS_PROVIDER`, `STRIPE_SECRET_KEY`, `STRIPE_WEBHOOK_SECRET` | `Fake` until you have Stripe's test keys |

## First deployment

1. `DEPLOY_APPS=false`: creates the environment, the database, the storage and the budget. No app yet,
   because no image exists to run.
2. The images are built and pushed to GitHub's container registry (the deploy workflow, M14-10).
3. `DEPLOY_APPS=true` with `APP_IMAGE` and `STOREFRONT_IMAGE`: creates the apps and the jobs.
4. Run the migrations job once, then the reset job once, which seeds the demo:
   `az containerapp job start --resource-group rental-mimic --name rentalmimic-migrate`, then the same for `rentalmimic-reset`.

After that the deploy workflow moves the apps to each new image (M14-10); this deployment is only for
changing the infrastructure itself.

## Things to know

- **The API always has exactly one replica.** The job that cancels unpaid orders, the refund job, the
  email outbox and SignalR run inside it. The storefront scales to zero; its first visit after idling
  waits for it to start. The free database pauses when idle and when its monthly grant runs out, and
  the first request after a pause waits for it to resume (the app retries).
- The nightly reset runs at 13:00 UTC (02:00 in New Zealand in summer, 01:00 in winter). The storefront
  keeps its cached reads for up to an hour, so after a reset it may show the old catalogue for a while.
- Monitoring and its alerts are added by M14-12; the deploy workflow by M14-10.
- To remove everything: `az group delete --name rental-mimic`.
