# Payment endpoint threat model

Scope: `POST /v1/payments/checkout`, `GET /v1/payments/{id}`,
`POST /v1/payments/{id}/confirm`, and `POST /v1/payments/{id}/refunds`.

## Assets and trust boundaries

- Card and wallet details stay on the provider's hosted checkout page, outside the API.
- The API stores only payment identifiers, amount in PHP centavos, status, provider session
  and payment references, and refund references.
- The patient or staff bearer token is untrusted input; the provider response is untrusted
  input; the browser redirect is untrusted input.
- `Payments:SecretKey` is a server secret supplied through environment configuration. It is
  never returned, logged, or stored in the database.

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
| Duplicate or bogus status events | Webhook authentication, replay protection, and reconciliation are out of scope for this change; this flow confirms only by querying the provider. |

## Out of scope

Live-mode keys and real money, stored cards, native wallet SDKs, fraud scoring, tax, payouts,
multi-currency conversion, and provider webhook verification. Database administrators can
still disable triggers; that is treated as trusted operator access.
