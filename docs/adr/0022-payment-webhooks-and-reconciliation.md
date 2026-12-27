# 22. Payment webhooks, durable event inbox, and reconciliation

- Status: accepted
- Date: 2026-12-26

## Context

ADR 0021 confirmed payments only by asking PayMongo for checkout session state when a client
calls `/confirm`. That misses payments when clients never confirm, cannot receive refund
settlement updates, and leaves no defense against forged or replayed provider callbacks.
PayMongo sends signed webhook events through a manually registered endpoint and signs the raw
request body with HMAC-SHA256 in `Paymongo-Signature` using `t`, `te`, and `li` fields.
Provider payloads can contain billing names and email addresses, so storing raw bodies would
conflict with the "identifiers and amounts only" rule.

## Decision

Keep one manually registered PayMongo webhook endpoint at
`POST /v1/payments/webhooks/{provider}`. Verify the raw request body HMAC-SHA256 signature
before parsing, select the test or live signature with `Payments:WebhookLivemode`, enforce a
timestamp freshness window, allow a previous secret until its expiry for rotation, and reject
events whose `livemode` differs from the configured mode.

Store each verified event in a durable `PaymentWebhookEvents` inbox with a unique
`(Provider, EventId)` key, identifiers, amounts, status, a payload hash, attempt count, and
dead-letter fields, never the raw payload. Apply paid and partial-refund events through the
existing payment state machine under the payment lock so webhook and `/confirm` writes produce
one ledger row. Defer events that reference a payment not yet marked paid; after the maximum
attempts, park them in dead-letter state. Unknown event types return `2xx` without side effects.
Staff replay a dead-lettered event with `POST /v1/payments/webhooks/dead-letters/{id}/replay`.
A leased retry worker reprocesses due pending events.

Run a periodic leased reconciliation worker that compares payment state with the provider's
session API, applies missed confirmations through the same state machine, and records
state/amount mismatches as drift on the `clinic.payments.drift` counter plus a drift audit row.
An alert on that counter points at a runbook section.

## Alternatives considered

- Trust the checkout redirect or a client confirmation only: missed payments and browser
  forgery remain possible.
- Parse JSON before verifying the signature: does not authenticate the exact bytes PayMongo
  signed and allows parser work on unauthenticated input.
- Store the raw webhook body: provider payloads can include billing PII and diverge from the
  ledger's identifiers-only retention rule.
- Apply webhooks without the payment state machine or locks: races with `/confirm` and refund
  endpoints would duplicate or rewrite money rows.
- Retry forever in the request handler: provider delivery would stall and poison events would
  block the endpoint; the inbox, deferral, and dead-letter replay keep the request bounded.
- Rely only on reconciliation instead of webhooks: the provider push is the timely path and the
  sweep covers missed or delayed events; both use the same state machine.

## Consequences

- Positive: signed events are authenticated before parsing, duplicates are ignored, out-of-order
  refund events are applied after payment without double ledger rows, mismatches surface as
  drift metric, audit, and alert, and a webhook secret can rotate without downtime.
- Negative: two new worker loops, an event inbox table, extra configuration, and a documented
  manual webhook registration step in the provider console.
- Unresolved: live-mode webhook delivery, automatic endpoint management through the provider
  API, provider refund-report reconciliation, and a durable lease table for reconciliation are
  not covered here.

## Use of AI

- Tools/models: Command Code AI coding assistant.
- What AI influenced: drafted the webhook verifier, inbox processor, reconciliation service,
  migration, tests, threat model update, runbook, alert, and this record.
- Human verification: pending maintainer review before merge.
- If none: "None"

## When to revisit

Revisit if live-mode payments are enabled, if a second provider or webhook format is added, if
event volume requires a partitioned inbox or a dedicated lease table, or if provider reports
replace the session API for reconciliation.
