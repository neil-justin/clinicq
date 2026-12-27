# 24. Cancellation refunds from a durable intent

- Status: accepted
- Date: 2026-12-27

## Context

Cancelling a booking that has a pending checkout or a paid deposit must not depend on the
payment provider being reachable. A payment can also complete while cancellation is in flight,
and the confirmation sweep from ADR 0023 already settles pending checkouts in the background.
The server needs one policy for when a cancellation refunds the remaining deposit, and a way
to retry an unsettled refund without blocking the booking delete or writing a second ledger row.

## Decision

Cancelling a booking before its slot start time queues a durable `PaymentCancellationIntents`
row in the same transaction that removes the booking, releases the slot, writes the outbox
messages, and records the cancellation audit. Cancelling at or after the start time skips the
intent and leaves later exceptions to staff manual refunds through the existing staff endpoint.
No provider call happens in the cancellation request.

A leased background worker claims due intents with `FOR UPDATE SKIP LOCKED` and a fencing
token. Under the payment advisory lock and a serializable transaction it re-reads payment state:
a pending checkout session is expired through the payment state machine, while a checkout that
completed while cancellation ran is first moved to paid and then refunded. A `paid` or
`partially_refunded` payment is refunded for the remaining deposit using a deterministic
provider idempotency key, a fenced intent completion, and one ledger row guarded by the unique
refund idempotency and provider-reference indexes. Provider failures back off with the provider
circuit breaker; exhausted attempts park the intent for staff replay at
`POST /v1/payments/cancellation-intents/{id}/replay`. A refund webhook or reconciliation then
confirms settlement without duplicating the ledger row. Overdue intents export
`clinic.payments.cancellation_refund_lag` with an alert and runbook section.

## Alternatives considered

- Call the provider during cancellation: a provider outage would block booking removal or leave
  a booking deleted with no recorded refund work.
- Refund from the webhook or reconciliation only: pending checkouts need an expiry path and the
  fake provider and local flows do not rely on provider push.
- Write the refund request as an outbox message: the payment lock, state machine, ledger
  idempotency, and lease/fencing rules belong with payments, not notification delivery.
- Let clients decide refund eligibility: the policy must stay on the server so every client
  shows the same cancellation rules and cannot invent a refund.

## Consequences

- Positive: cancellation succeeds with the provider down, the worker refunds or expires once,
  paid-during-cancellation races refund, partial prior refunds reach `refunded`, duplicate
  claims write one ledger row, failures are visible as dead letters and lag, and staff can
  replay without editing money records by hand.
- Negative: a new intent table, sequence, worker loop, replay endpoint, and configuration
  block; cancellation requests take one extra booking advisory lock shared with checkout.
- Unresolved: provider-side explicit checkout expiry remains dependent on PayMongo's session
  API, and a payment that completes after the local checkout was already marked expired is
  surfaced as reconciliation drift rather than refunded automatically.

## Use of AI

- Tools/models: Command Code AI coding assistant.
- What AI influenced: drafted the cancellation intent, worker, replay endpoint, migration,
  tests, runbook, alert, threat model update, and this record.
- Human verification: pending maintainer review before merge.
- If none: "None"

## When to revisit

Revisit if a provider exposes explicit checkout session expiry, if cancellations must refund
after the slot start time under a policy other than staff manual refunds, or if refund volume
requires a dedicated worker service instead of the in-process loop.
