# Payment endpoint threat model

Scope: `POST /v1/payments/checkout`, `GET /v1/payments/{id}`,
`POST /v1/payments/{id}/confirm`, `POST /v1/payments/{id}/refunds`,
`POST /v1/payments/webhooks/{provider}`,
`POST /v1/payments/webhooks/dead-letters/{id}/replay`,
`POST /v1/payments/cancellation-intents/{id}/replay`, and booking cancellation.

## Assets and trust boundaries

- Card and wallet details stay on the provider's hosted checkout page, outside the API.
- The API stores only payment identifiers, amount in PHP centavos, status, provider session
  and payment references, and refund references.
- The provider response and webhook request are untrusted input; the browser redirect is
  untrusted input. The webhook endpoint is registered manually in the provider console, not
  created by app code.
- `Payments:PublicKey`, `Payments:SecretKey`, and `Payments:WebhookPublicKeys` are
  server secrets supplied through environment configuration. They are never returned, logged,
  or stored in the database.

## Threats and mitigations

| Threat | Mitigation |
| --- | --- |
| Client changes the deposit amount | The amount comes from server configuration in integer PHP centavos, not from the request body. |
| Patient starts or reads another patient's payment | Checkout requires the authenticated patient's own booking. Payment view and confirmation return `404` unless the caller is staff or the payment's patient. |
| Patient triggers a refund | Refund route requires the staff policy. |
| Retried request charges twice or refunds twice | `Idempotency-Key` is required, stored unique, and forwarded to the provider. Replays return the same payment and do not call the provider again. |
| Browser forges a successful redirect | Confirmation never trusts the redirect; it asks the provider for session state. A mismatch in the reported paid amount is rejected and the payment stays pending. |
| Provider outage stalls the request | The provider client uses an attempt timeout, total timeout, bounded retry count, and circuit breaker. Outbound failures roll back and return `503`, leaving payment state unchanged. |
| Over-refund or refund on an unpaid payment | Refunds are allowed only from `paid` or `partially_refunded`, are bounded by the remaining paid amount, and the append-only ledger keeps every movement. |
| Two requests race on the same booking or payment | Serializable transactions with advisory locks serialize checkout per booking and confirmation/refund per payment. Unique indexes enforce one active payment per booking and one idempotency key. |
| Ledger is edited or deleted | A database trigger rejects `UPDATE` and `DELETE` on `PaymentLedgerEntries`. |
| Sensitive data leaks through logs or errors | Errors use generic problem codes; audit details hold identifiers and amounts only, with no patient name or email. |
| Forged, altered, or old webhook | Raw-body RSA-SHA256 verification of `X-Maya-Webhook-Signature` over the flattened sorted payload plus nonce and `X-Maya-Webhook-Timestamp`, timestamp freshness window, and public-key rotation; invalid signatures return `401`. |
| Duplicate, replayed, or unknown webhook event | Unique `(Provider, EventId)` dedupe returns `2xx` without reprocessing; duplicate ledger refunds are prevented by a unique provider refund reference; unknown event types return `2xx` and have no side effects. |
| Out-of-order or conflicting webhook events | Events apply only through the payment state machine under the payment lock; events whose payment is not ready are deferred, and events that conflict with local state are parked in dead-letter state and surfaced by the drift metric instead of overwriting money records. |
| Anyone replays a dead-lettered event | Dead-letter replay requires the staff policy. |
| Provider webhook payload leaks patient details | Raw webhook bodies are never stored; only identifiers, amounts, a payload hash, and error codes are kept. |
| Local records drift from provider state | The reconciliation worker runs a leased confirmation sweep for pending sessions and compares recent non-pending payments with the provider; mismatches increment the `clinic.payments.drift` counter, add a drift audit row, and trigger an alert. |
| A paid deposit is never confirmed because the client closes the browser | Webhooks are the primary path; the leased confirmation sweep also asks the provider for pending session state, applies paid/failed/expired through the payment state machine under the payment lock, expires stale sessions, and backs off provider failures. A concurrent `/confirm` and sweep write one ledger row. |
| A stuck lease or provider outage spins the sweep | Pending payments carry a lease with a fencing token, bounded batch, exponential backoff, a stale-session expiry, and a provider circuit breaker; overdue work is exported as `clinic.payments.confirmation_lag` and alerted on. |
| Webhook secret rotation breaks delivery | The verifier accepts a previous secret only until its configured expiry; current secret is used for signing checks after the overlap. |
| Provider outage blocks booking cancellation | Cancellation commits booking removal, audit, and a durable cancellation intent in one transaction without calling the provider; a leased worker expires the pending checkout or refunds the remaining deposit later. |
| Duplicate worker claims refund twice | Intents carry a lease with a fencing token, the worker locks the payment, a deterministic provider idempotency key is reused, and unique ledger idempotency and provider-reference indexes allow one refund row. |
| Checkout completes while cancellation is processed | The worker re-reads payment state under the payment lock and provider session response; a paid session moves through the state machine and is refunded instead of expiring the payment. |
| A later cancellation exception is refunded automatically | The server policy only queues a refund when the booking is cancelled before its start time; later exceptions stay with the staff-only manual refund endpoint. |
| Anyone replays a dead-lettered cancellation intent | Cancellation-intent dead-letter replay requires the staff policy. |
| Cancellation refunds drift or stall silently | Provider failures use bounded backoff and the provider breaker, exhausted attempts park in dead-letter state, and overdue intents export `clinic.payments.cancellation_refund_lag` with an alert and runbook link. |

## Out of scope

Live-mode keys and real money, stored cards, native wallet SDKs, fraud scoring, tax, payouts,
multi-currency conversion, automatic webhook endpoint registration, and provider payout
reconciliation. Database administrators can still disable triggers; that is treated as trusted
operator access.
