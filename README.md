# SyncBridge: Shopify to SQL Server to accounting sync service

A background integration service that keeps three systems in step: it pulls orders from a Shopify store on a schedule, receives new orders instantly by webhook, stores them in SQL Server, and creates an invoice for each paid order in a QuickBooks-style accounting API. It survives rate limits, outages and duplicate deliveries without losing or doubling anything, and shows what happened on a dashboard.

Built with **ASP.NET Core (.NET 10 LTS)**, **Hangfire** (scheduled and background jobs), **Entity Framework Core**, **SQL Server** (or SQLite for a zero-setup demo), **Microsoft.Extensions.Http.Resilience** (Polly retries, timeouts, circuit breaker), **Razor Pages**, **health checks** and **xUnit**.

![Sync overview](docs/screenshots/01-overview.png)

## What it handles

- **Scheduled pull with a cursor:** every 5 minutes (Hangfire recurring job) it asks Shopify for orders changed since the last successful run and follows cursor pagination (`Link: <...page_info=...>; rel="next"`) to the end. The cursor only moves after a complete run, so a failed run is picked up by the next one.
- **Real-time webhooks:** `orders/create` deliveries are checked with HMAC-SHA256 (`X-Shopify-Hmac-Sha256`, constant-time compare), deduplicated by `X-Shopify-Webhook-Id`, stored, and answered quickly.
- **Idempotent upserts:** orders are matched on the store's order id (unique index) and an older copy never overwrites a newer one (`updated_at` check), so pull and webhook can overlap safely.
- **Transactional outbox:** each paid order's "create invoice" job is saved in the same transaction as the order, then sent by a dispatcher. If the accounting API is down, nothing is lost.
- **Retries that fit the error:** HTTP calls retry with exponential backoff and jitter, honor `Retry-After` on 429, time out per attempt, and trip a circuit breaker. The outbox retries temporary failures later (30 s, 1 min, 2 min, 4 min); validation errors (4xx) and messages that fail 5 times go to a dead-letter list with the reason and a Retry button.
- **Visibility:** dashboard with orders synced, invoiced share, queue and failures, recent runs with page and row counts, orders per day; a Hangfire dashboard for jobs; `/health` for monitoring.

## Run it locally (2 minutes, no accounts needed)

```bash
cd src/SyncBridge.Web
dotnet run --urls http://localhost:5060
```

Open http://localhost:5060, press **Run sync now**, then **Send test webhook**. The app includes mock Shopify and accounting APIs that behave like the real ones where it matters (cursor pagination, 429 rate limits, signed webhooks, occasional 503s, a validation error for orders without a valid email), so the whole flow runs offline.

Jobs: http://localhost:5060/hangfire · Health: http://localhost:5060/health

## Connect real services

Set in `appsettings.json` or environment variables:

| Setting | Value |
| --- | --- |
| `Shopify__BaseUrl` | `https://your-store.myshopify.com` |
| `Shopify__AccessToken` | Admin API access token of a custom app with `read_orders` |
| `Shopify__WebhookSecret` | The app's API secret, used to verify webhooks |
| `Accounting__BaseUrl`, `Accounting__AccessToken`, `Accounting__CompanyId` | Your accounting API |
| `MockApis__Enabled` | `false` |

Then register the webhook `orders/create` to `https://your-host/webhooks/shopify/orders-create`.

## Run with SQL Server

`docker compose up --build` starts SQL Server 2022 Developer edition and the app on http://localhost:8080; orders and Hangfire jobs are stored in SQL Server. Starting SQL Server means you accept its EULA, so first create a `.env` file with `ACCEPT_EULA=Y`.

## Tests

```bash
dotnet test
```

9 integration tests run the real app, its HTTP clients and resilience pipeline against the in-process mock APIs:

- a pull follows every page through 429 rate limits; the next pull fetches nothing new
- upserts are idempotent and an older copy never overwrites a newer one
- `Link` header parsing
- a webhook with a bad signature is rejected; a redelivered webhook is stored once
- the outbox sends invoices, dead-letters validation errors after one try, and Retry re-queues them
- a temporary accounting outage is retried later with backoff
- the test-webhook button delivers a signed order end to end; health check and pages respond

## Project layout

```
src/SyncBridge.Web
  Shopify/       Typed Shopify client (pagination), webhook HMAC verifier, payload models
  Accounting/    Typed accounting client (invoice creation, retryable vs. permanent errors)
  Sync/          OrderSyncService (cursor pull, upsert), OutboxDispatcher (backoff, dead letters), Hangfire jobs
  Endpoints/     Webhook endpoint
  Mocks/         Mock Shopify and accounting APIs for the offline demo
  Pages/         Razor Pages dashboard: overview, synced orders, failures
tests/           xUnit integration tests with WebApplicationFactory
```

## Screenshots

| | |
| --- | --- |
| ![01-overview.png](docs/screenshots/01-overview.png) Overview: synced, invoiced, waiting and failed counts, runs, and a signed test webhook delivered | ![02-synced-orders.png](docs/screenshots/02-synced-orders.png) Orders in SQL with payment status, source (pull or webhook) and accounting invoice number |
| ![03-failures-and-retries.png](docs/screenshots/03-failures-and-retries.png) Failures: a dead letter with the accounting API's validation error, and invoices retrying with backoff while the circuit breaker is open | ![04-hangfire-jobs.png](docs/screenshots/04-hangfire-jobs.png) Hangfire recurring jobs: pull every 5 minutes, send the outbox every minute |

All orders and customers are generated. No real store or customer data is used.

See also: [OpsDesk](https://github.com/Teeefa7/opsdesk), an ASP.NET Core + Angular admin portal, and [SQL Server Tuning Lab](https://github.com/Teeefa7/sql-tuning-lab).
