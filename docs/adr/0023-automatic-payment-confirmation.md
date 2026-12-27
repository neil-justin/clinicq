# 23. Automatic payment confirmation sweep

- Status: accepted
- Date: 2026-12-27

## Context

A paid deposit must reach `paid` even when the patient closes the browser before any client
calls `/confirm` and a webhook is missed or delayed. ADR 0022's reconciliation worker compared
payment state with the provider, but it had no durable lease, retry backoff, or stale-session
expiry, so a slow or failing provider could be polled repeatedly and a stuck session could sit
pending forever. The fake provider used by local runs and CI needs the same path so those flows
still confirm deposits.

## Decision

Add a lease-backed confirmation sweep for pending checkout sessions. Each patient payment row
stores its confirmation attempts, next attempt time, lease owner, fencing token, and lease
expiry; a filtered index covers pending rows with a provider session id. A sweep claims a
bounded batch with `FOR UPDATE SKIP LOCKED`, asks the provider for session state, and applies
paid, failed, or expired transitions through the existing payment state machine under the
payment advisory lock and a serializable transaction. Paid transitions use the same ledger
write as `/confirm`, so a race between the sweep and `/confirm` produces one ledger row.

The sweep schedules exponential backoff on provider failures and on sessions that are still
pending, caps backoff at a configured maximum, and applies a stale-session expiry after a
configured age. A broken provider circuit breaker stops the batch and releases remaining
leases. The sweep exports `clinic.payments.confirmation_lag` for overdue pending work, with an
alert that links to the runbook. The reconciliation worker runs this sweep before comparing
recent non-pending payments for drift; webhook push remains the timely path and the sweep is
the fallback.

## Alternatives considered

- Require a client `/confirm` call: a closed browser or network failure leaves a paid booking
  unpaid.
- Depend on webhooks alone: delivery can be delayed or lost, and the fake provider has no push.
- Poll every pending payment on every pass with no lease or backoff: replicas duplicate
  provider calls, and a failing provider is hit repeatedly.
- Expire only when the provider reports expired: a provider that keeps returning pending would
  hold the local payment pending indefinitely.

## Consequences

- Positive: missed confirmations still settle, replicated workers do not double-claim, a
  failing provider is backed off, stale sessions expire, concurrent confirmation writes one
  ledger row, and overdue work is visible in metrics and alerts.
- Negative: the `Payments` table grows five confirmation columns and a sequence, and the sweep
  can take several backoff intervals to notice a late payment.
- Unresolved: provider-side checkout session expiry is still requested through PayMongo's
  session API rather than an explicit expire call, and live-mode webhook delivery remains
  untested.

## Use of AI

- Tools/models: Command Code AI coding assistant.
- What AI influenced: drafted the lease-backed sweep, migration, fake-provider test gate,
  integration tests, runbook section, alert, threat model update, and this record.
- Human verification: pending maintainer review before merge.
- If none: "None"

## When to revisit

Revisit if payment volume makes per-payment lease columns too hot, if PayMongo adds a cheaper
batch session lookup, or if a dedicated worker service replaces the in-process background loop.
