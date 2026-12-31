# PayMongo checkout

How to switch a local or deployed Clinicq API from the fake payment provider to PayMongo test-mode hosted checkout.

## 1. Create PayMongo test-mode keys and a webhook

1. In the PayMongo dashboard, enable **Test mode**.
2. Copy the secret API key (`sk_test_...`) from **Developers → API keys**.
3. Register a webhook endpoint (optional locally, required in production):
   - URL: `https://<api-host>/v1/payments/webhooks/paymongo`
   - Events: checkout session paid/expired and payment paid/failed events supported by the API processor.
   - Copy the generated webhook signing secret (`whsec_...`).
4. For local webhook testing expose the API with a tunnel, for example `cloudflared tunnel --url http://localhost:18080`.

The pay-on-return path also calls `POST /v1/payments/{id}/confirm`, and the in-process confirmation sweep polls pending sessions, so local test checkout can confirm without a public webhook. Production still needs the webhook for asynchronous provider events.

## 2. Configure the API

Set these in `.env.local` for Compose, or in the Render service environment for a deployment:

```dotenv
PAYMENTS_PROVIDER=paymongo
PAYMONGO_SECRET_KEY=sk_test_replace_me
PAYMONGO_WEBHOOK_SECRET=whsec_replace_me
PAYMENTS_SUCCESS_URL=http://localhost:4200/checkout/return
PAYMENTS_CANCEL_URL=http://localhost:4200/appointments
```

For staging and production, use public HTTPS URLs for success and cancel. The API refuses loopback return URLs when `ASPNETCORE_ENVIRONMENT` is `Production` or `Staging`. Set `Payments__WebhookLivemode=true` when using live keys and payouts; keep `false` in test mode.

`render.yaml` currently pins `Payments__Provider=fake`. Before enabling PayMongo on Render, change that value to `paymongo` (or set it in the Render dashboard) and make sure the secret, return URLs, and webhook secret are set.

## 3. Apply and verify

```bash
docker compose --env-file .env.local up -d --build api
```

1. Sign in as a patient, book a slot, and open **Pay deposit**.
2. `POST /v1/payments/checkout` must return `201` with a `checkoutUrl` on `checkout.paymongo.com`.
3. Pay with a PayMongo test-mode card or wallet. PayMongo redirects to `/checkout/return?paymentId=...`.
4. Payment status should become **Paid** after confirmation; if it stays **Pending**, use **Refresh status** or check the API logs and webhook deliveries.
5. Confirm the database row has `Status = 'paid'`, `PaidAtUtc`, and `ProviderPaymentId`.

## Common failures

| Symptom | Cause |
| --- | --- |
| `503 payment_provider_unconfigured` | `PAYMENTS_PROVIDER` is not `paymongo` or `PAYMONGO_SECRET_KEY` is empty. |
| `503 payment_provider_unavailable` | PayMongo rejected the checkout session request; check key, test/live mode, and API logs. |
| `503 payment_webhook_unconfigured` | Webhook called without `PAYMONGO_WEBHOOK_SECRET`. |
| Checkout URL points at `checkout.fake.test` | API still running with `PAYMENTS_PROVIDER=fake`; rebuild/recreate the container. |
