# Payment webhooks in ASP.NET Core

Code for the video **"Stripe Webhooks in ASP.NET Core: Fix Duplicates, Retries & Fake Events"**: a webhook endpoint hardened step by step, with Stripe as the main example and Razorpay asides.

What it covers: verifying the signature on the raw body with a constant-time comparison, idempotency with a unique index, responding fast and processing from an inbox in the background, handling out-of-order and missing events, and a reconciliation job. Every sample is exercised by the tests.

## Run the tests

```powershell
dotnet test
```

- Needs no Stripe account and no network.
- Uses a Testcontainers SQL Server when Docker is running, otherwise LocalDB. Force one with `$env:TEST_SQL = "docker"` or `"localdb"`.
- Two live Stripe tests are skipped unless a Stripe test-mode key is configured. Use test-mode keys only (`sk_test_`).

## Try the endpoints by hand

```powershell
cd src/PaymentWebhooks
dotnet user-secrets init
dotnet user-secrets set "Stripe:WebhookSecrets:0" "whsec_from_stripe_listen"
dotnet run --urls http://localhost:5001
```

Never commit real keys or secrets.
