# Maya Checkout sandbox

How to switch a local or deployed Clinicq API from the fake payment provider to Maya Checkout sandbox.

## 1. Get Maya sandbox keys

Maya publishes shared sandbox Checkout credentials in
<https://developers.maya.ph/reference/sandbox-credentials-and-cards>. Use a sandbox
public key (`pk-...`) and its matching secret key (`sk-...`) from the Maya Checkout table.
These keys are for testing only and other developers use them at the same time.

For local testing you do not need a Maya account or KYC. Card test cards and the Maya
wallet test account are listed on the same page.

## 2. Configure the API

Set these in `.env.local` for Compose, or in the Render service environment for a deployment:

```dotenv
PAYMENTS_PROVIDER=maya
MAYA_PUBLIC_KEY=pk_replace_me
MAYA_SECRET_KEY=sk_replace_me
PAYMENTS_SUCCESS_URL=http://localhost:4200/checkout/return
PAYMENTS_CANCEL_URL=http://localhost:4200/appointments
```

Compose maps `MAYA_PUBLIC_KEY` to `Payments__PublicKey`, `MAYA_SECRET_KEY` to
`Payments__SecretKey`, and defaults `Payments__BaseUrl` to the Maya sandbox API
`https://pg-sandbox.paymaya.com/`. For a Render deployment set
`Payments__Provider=maya`, `Payments__PublicKey`, `Payments__SecretKey`, and the public
return URLs directly on the service. `render.yaml` pins `Payments__Provider=fake` until
those values are configured.

For staging and production, use public HTTPS URLs for success and cancel. The API refuses
loopback return URLs when `ASPNETCORE_ENVIRONMENT` is `Production` or `Staging`.

## 3. Apply and verify

```bash
docker compose --env-file .env.local up -d --build api
```

1. Sign in as a patient, book a slot, and open **Pay deposit**.
2. `POST /v1/payments/checkout` must return `201` with a `checkoutUrl` on
   `payments-web-sandbox.paymaya.com`.
3. Pay on the Maya Checkout page with a sandbox test card from the Maya docs, for example
   `5123456789012346`, expiry `12/2030`, CVV `111`. Maya redirects to
   `/checkout/return?paymentId=...`.
4. Payment status should become **Paid** after confirmation; if it stays **Pending**, use
   **Refresh status** or check the API logs. The confirmation caller and sweep poll
   `GET /payments/v1/payments/{paymentId}` with the secret key, so local checkout works
   without a public webhook.
5. Confirm the database row has `Status = 'paid'`, `PaidAtUtc`, and `ProviderPaymentId`
   set to the Maya checkout/payment id.

## Webhooks

Maya Checkout webhooks are optional for local sandbox testing. If configured, point the
webhook at `https://<api-host>/v1/payments/webhooks/maya`. The endpoint verifies Maya's
RSA-SHA256 `X-Maya-Webhook-Signature` and `X-Maya-Webhook-Timestamp` headers using the
sandbox public keys built into the API. Maya recommends IP allowlisting; sandbox webhook
source IPs are published on <https://developers.maya.ph/reference/webhook-security>.

## Refunds

The staff refund endpoint calls Maya's Checkout refund API. Maya requires refunds to be
enabled for a merchant and only allows them after the same-day cut-off; sandbox refunds may
not be enabled for the shared public credentials. Checkout, confirmation and reconciliation
still work without refunds.

## Common failures

| Symptom | Cause |
| --- | --- |
| `503 payment_provider_unconfigured` | `PAYMENTS_PROVIDER` is not `maya`, or `MAYA_PUBLIC_KEY` / `MAYA_SECRET_KEY` is empty. |
| `503 payment_provider_unavailable` | Maya rejected the checkout or payment request; check keys, sandbox URL, and API logs. |
| `401 invalid_webhook_signature` | Missing/stale Maya webhook headers or body modified before verification. |
| Checkout URL points at `checkout.fake.test` | API still running with `PAYMENTS_PROVIDER=fake`; rebuild/recreate the container. |
