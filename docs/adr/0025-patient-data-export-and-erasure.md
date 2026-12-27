# 25. Patient data export and erasure

- Status: accepted
- Date: 2026-12-27

## Context

Patients can book slots, join waitlists, and pay deposits, and the API now keeps an append-only
audit log and retained financial records. A patient needs a way to receive a copy of their own
personal data and to erase it, without breaking the audit trail's append-only guarantee or the
financial ledger that must outlive the booking. The erasure path also has to respect a durable
cancellation policy: removing a booking must not leave a pending checkout or a paid deposit
unsettled, and it must not depend on the payment provider being reachable during the request.

## Decision

Add two patient-only endpoints. `GET /v1/patients/me/export` streams the patient's record as
NDJSON, one typed JSON object per line, from the read-only database connection; it covers the
profile, bookings, archived bookings, waitlist, booking events, payments, ledger entries,
cancellation intents, and audit rows, and records a `patient.exported` audit row before
streaming. `DELETE /v1/patients/me` erases the profile's name and email into tombstones, sets
`ErasedAtUtc`, deletes the patient's login users, bookings, archived bookings, waitlist entries,
booking events, and outbox or dead-letter notifications carrying the patient's identity, and
releases the erased bookings' slots. The patient row keeps its id so retained records still
join. Still-open payments on upcoming erased bookings queue the same
`PaymentCancellationIntent` rows as a cancellation, in the same transaction; the cancellation
worker expires or refunds them. Payments, ledger entries, cancellation intents, and append-only
audit rows are retained unchanged under the pseudonymous patient id, and one `patient.erased`
audit row records counts only. Export and erasure both take the patient advisory lock; erasure is
idempotent and writes no second audit row.

## Alternatives considered

- **Delete the patient row and cascade.** Removes personal data in one statement, but would
  either cascade into bookings or fail on the login foreign key, and loses the id that retained
  ledger and audit rows use to relate to the erased person.
- **Erase financial records too.** Breaks the ledger and audit retention the payments track
  promises; refunds and tax or dispute checks need the payment history after account deletion.
- **Build one JSON document in memory.** Simpler to consume, but a long booking and audit
  history would be loaded whole and could cross the request timeout; NDJSON streams rows from
  the database one record at a time.
- **Call the payment provider during erasure.** Makes account deletion depend on provider
  availability and duplicates the cancellation worker's retry, fencing, and ledger idempotency
  rules.

## Consequences

- Positive: patients can export and erase their own data; direct identifiers leave the profile,
  login, bookings, waitlist, and notification payloads; money and audit facts remain consistent
  with the cancellation policy and stay joined by a pseudonymous id; export uses the read-only
  database login and streams instead of buffering.
- Negative: one nullable `Patients.ErasedAtUtc` column and migration, two new routes, and an
  erasure transaction that touches several tables; released slots do not notify waitlisted
  patients the way a normal cancellation does; provider-side customer records follow the
  provider's own retention policy.
- Unresolved: no legal hold or staff-initiated erasure, no export pagination beyond the 30 second
  request and command timeout, and no separate retention window for erased patient tombstones.

## Use of AI

- Tools/models: Command Code AI coding assistant.
- What AI influenced: drafted the lifecycle module, endpoints, `ErasedAtUtc` migration, tests,
  runbook and ADR updates.
- Human verification: pending maintainer review before merge.

## When to revisit

Revisit when a legal hold or staff-processed erasure is required, when an export grows large
enough to need pagination or a signed download, or when payment or audit retention rules require
erasing or unlinking the pseudonymous patient id itself.
