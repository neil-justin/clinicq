# 21. Payment ledger, hosted checkout, and provider adapter

- Status: accepted
- Date: 2026-12-26

## Context

A booking needs a deposit that a patient can pay by card, and staff need partial or
full refunds. The API must not receive or store card details, and the amount must not
come from the client. Maya Checkout sandbox is the provider because its published sandbox keys
work without business KYC for development. CI cannot call the provider, and payment records
are financial records that later patient erasure must preserve.

## Decision

Store money as integer PHP centavos, keep a separate append-only `PaymentLedgerEntries`
table next to `Payments`, and run payment changes through one `PaymentStateMachine`.
The provider sits behind one `IPaymentProvider`; `MayaProvider` talks to hosted
checkout and refund endpoints, while `FakePaymentProvider` handles local and CI runs.
The client sends an `Idempotency-Key`, the API stores it and forwards it to the provider.
Confirmation asks the provider for session state; a redirect is never proof of payment.
Refunds are staff-only and bounded by the remaining paid amount.

## Alternatives considered

- Other regional providers: business onboarding requires KYC that this project cannot complete.
- Card form in the API or clients: pulls card data into PCI scope; hosted checkout avoids it.
- Provider SDK: one REST adapter is smaller than a second dependency and keeps the fake trivial.
- Mutable balance columns as the only record: easy to rewrite history and hard to audit;
  the append-only ledger keeps every money movement.
- Trusting the checkout redirect or a query parameter: the browser is untrusted, so only a
  server-side provider check can confirm payment.

## Consequences

- Positive: exact centavo arithmetic, auditable money movements, one adapter seam, and
  provider failures stay bounded by timeouts, limited retries, and a circuit breaker.
- Negative: the extra ledger table and state machine add schema and code compared with a
  single status column; webhook confirmation and reconciliation are not covered here.
- Unresolved: live-mode keys, webhook signature verification, and periodic reconciliation are
  out of scope for this record and tracked separately.

## Use of AI

- Tools/models: Command Code AI coding assistant.
- What AI influenced: drafted the money type, entities, migration, provider adapter, endpoints,
  tests, threat model, and this record.
- Human verification: pending maintainer review before merge.
- If none: "None"

## When to revisit

Revisit if a second currency or provider is needed, if a real payment webhook replaces polling,
or when live-mode keys require stronger reconciliation and key-rotation procedures.
