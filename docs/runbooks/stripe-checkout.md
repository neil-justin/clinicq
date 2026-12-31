# Stripe checkout

How to switch a local or deployed Clinicq API from the fake payment provider to Stripe test-mode hosted checkout.

## 1. Create Stripe test-mode keys and a webhook

1. In the Stripe Dashboard (<https://dashboard.stripe.com>), enable **Test mode**.
2. Copy the secret API key (`sk_test_...`) from **Developers → API keys**.
3. Register a webhook endpoint (optional locally with Stripe CLI, required in production):
   - URL: `https://<api-host>/v1/payments/webhooks/stripe`
   - Events: `checkout.session.completed`, `checkout.session.async_payment_succeeded`, `refund.created`, `refund.updated`, and `refund.failed`.
   - Copy the generated webhook signing secret (`whsec_...`).
4. For local webhook testing either forward with
   `stripe listen --forward-to http://localhost:18080/v1/payments/webhooks/stripe`
   or expose the API with a tunnel, for example `cloudflared tunnel --url http://localhost:18080`.

Stripe test mode works without business KYC. The pay-on-return path also calls
`POST /v1/payments/{id}/confirm`, and the in-process confirmation sweep polls pending sessions, so
local test checkout can confirm without a public webhook. Production still needs the webhook for
asynchronous provider events.

## 2. Configure the API

Set these in `.env.local` for Compose, or in the Render service environment for a deployment:

```dotenv
PAYMENTS_PROVIDER=stripe
STRIPE_SECRET_KEY=sk_test_replace_me
STRIPE_WEBHOOK_SECRET=whsec_replace_me
PAYMENTS_LIVEMODE=false
PAYMENTS_SUCCESS_URL=http://localhost:4200/checkout/return
PAYMENTS_CANCEL_URL=http://localhost:4200/appointments
```

Compose maps `STRIPE_SECRET_KEY` to `Payments__SecretKey`, `STRIPE_WEBHOOK_SECRET` to
`Payments__WebhookSecret`, and `PAYMENTS_LIVEMODE` to `Payments__WebhookLivemode`.
For a Render deployment set `Payments__Provider=stripe`, `Payments__SecretKey`,
`Payments__WebhookSecret`, `Payments__WebhookLivemode=false`, and the public return URLs directly
on the service. `render.yaml` pins `Payments__Provider=fake` until those values are configured.

For staging and production, use public HTTPS URLs for success and cancel. The API refuses loopback
return URLs when `ASPNETCORE_ENVIRONMENT` is `Production` or `Staging`. Set
`Payments__WebhookLivemode=true` when using live keys; keep `false` in test mode.

## 3. Apply and verify

```bash
docker compose --env-file .env.local up -d --build api
```

1. Sign in as a patient, book a slot, and open **Pay deposit**.
2. `POST /v1/payments/checkout` must return `201` with a `checkoutUrl` on `checkout.stripe.com`.
3. Pay with Stripe's test card `4242 4242 4242 4242` and any future expiry/CVC. Stripe redirects
   to `/checkout/return?paymentId=...`.
4. Payment status should become **Paid** after confirmation; if it stays **Pending**, use
   **Refresh status** or check the API logs and webhook deliveries.
5. Confirm the database row has `Status = 'paid'`, `PaidAtUtc`, and `ProviderPaymentId` set to a
   Stripe `pi_...` payment intent id.

## Common failures

| Symptom | Cause |
| --- | --- |
| `503 payment_provider_unconfigured` | `PAYMENTS_PROVIDER` is not `stripe` or `STRIPE_SECRET_KEY` is empty. |
| `503 payment_provider_unavailable` | Stripe rejected the checkout session request; check key, test/live mode, and API logs. |
| `503 payment_webhook_unconfigured` | Webhook called without `STRIPE_WEBHOOK_SECRET`. |
| `401 invalid_webhook_signature` | Wrong signing secret, stale timestamp, or body modified before verification. |
| Checkout URL points at `checkout.fake.test` | API still running with `PAYMENTS_PROVIDER=fake`; rebuild/recreate the container. |
