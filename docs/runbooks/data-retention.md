# Data retention and audit trail

Use this when checking who accessed patient data, changing a retention window, or
investigating a retention purge. The policy below is the default live-path behaviour.

## What the audit log records

`AuditLogs` is an append-only table. A database trigger rejects every `UPDATE` and `DELETE`, so
a row stands as written until the database is restored from backup.

| Action | When it is written | Resource | Links to patient |
| --- | --- | --- | --- |
| `booking.created` | `POST /v1/bookings` commits | `Booking` | `PatientId` |
| `booking.viewed` | `GET /v1/bookings/{id}` returns a booking | `Booking` | `PatientId` |
| `booking.cancelled` | `DELETE /v1/bookings/{id}` commits | `Booking` | `PatientId` |
| `waitlist.joined` | `POST /v1/waitlist` commits | `WaitlistEntry` | `PatientId` |
| `patient.signed_up` | `POST /v1/auth/signup` commits | `Patient` | `PatientId` |
| `auth.email_verified` | `POST /v1/auth/verify-email` commits | `ClinicUser` | `PatientId` (null for staff/admin) |
| `auth.password_reset` | `POST /v1/auth/reset-password` commits | `ClinicUser` | `PatientId` (null for staff/admin) |
| `admin.bootstrap_created` | `dotnet run --project src/ClinicApi -- --bootstrap-admin --environment <env> --apply` commits | `ClinicUser` | none |
| `staff.account_updated` | `PATCH /v1/staff/accounts/{id}` commits | `ClinicUser` | none |
| `staff.sessions_revoked` | `POST /v1/staff/accounts/{id}/revoke-sessions` commits | `ClinicUser` | none |
| `staff.invitation_sent` | `POST /v1/staff/invitations` commits | `StaffInvitation` | none |
| `staff.invitation_resent` | resend commits | `StaffInvitation` | none |
| `staff.invitation_revoked` | revoke commits | `StaffInvitation` | none |
| `staff.invitation_accepted` | accept-invite commits | `ClinicUser` | none |
| `patient.exported` | `GET /v1/patients/me/export` starts streaming | `Patient` | `PatientId` |
| `patient.erased` | `DELETE /v1/patients/me` commits | `Patient` | `PatientId` |
| `retention.purged` | every retention run commits | `Retention` | none |

Each row carries `ActorId` (the token `sub`, or null for system actions), `ActorRole` (`patient`, `staff`, `admin`, or `system`),
`OccurredAtUtc`, `CorrelationId`, and optional `Details` JSON. `Details` holds identifiers,
counts, and cutoffs only: never a patient name, email, password, token, or clinical text.

Write audit rows are added to the same `DbContext` and transaction as the change. A rolled-back
booking or cancellation leaves no audit row. A booking view uses the writer connection only for
its audit row because `clinic_reader` cannot write.

## What retention removes

Defaults live in `src/ClinicApi/appsettings.json` under `Retention` and can be overridden by
environment variables with `__` separators, for example `Retention__BookingDays`.

| Setting | Default | Removes |
| --- | --- | --- |
| `Retention:WaitlistDays` | `30` | waitlist entries created more than 30 days ago |
| `Retention:BookingDays` | `365` | closed booking months whose slots are older than 365 days; detached and archived, not deleted |
| `Retention:OutboxDays` | `7` | processed outbox messages older than 7 days; pending rows stay |
| `Retention:BookingEventDays` | `7` | booking-abuse event rows older than 7 days |
| `Retention:IntervalHours` | `24` | how often the background worker runs |
| `Retention:Enabled` | `true` | turns the worker off; manual `RetentionPurge` calls still work |
| `Archive:BatchSize` | `500` | rows moved from a detached partition to `BookingsArchive` per transaction |
| `Archive:PollSeconds` | `5` | idle wait between archive worker polls |
| `Archive:Enabled` | `true` | turns the booking archive worker off; manual archive calls still work |

The purge runs as one transaction: take the retention advisory lock, delete stale waitlist,
outbox, and booking-event rows, queue one `BookingArchiveJobs` row for each eligible closed
booking month, insert one `retention.purged` audit row with counts, job ids, and cutoffs,
commit. If the audit insert
fails, the changes roll back. Each run writes an audit row even when it removes zero rows, so an
absent row means the job did not run. Dead-letter outbox rows and `AuditLogs` rows are not
purged.

## Booking partitions and archive

`Bookings` is partitioned by range on `SlotStartsAtUtc` into monthly tables named
`Bookings_YYYY_MM`. The parent key is `(Id, SlotStartsAtUtc)` and the unique slot index is
`IX_Bookings_SlotId` on `(SlotId, SlotStartsAtUtc)`. A slot has one start time, so duplicate
bookings for a slot land in the same partition and still hit that unique index. Reschedule
updates `SlotStartsAtUtc` with the new slot, so Postgres moves the row to the matching month.
Startup pre-creates the current month plus twelve months ahead.

The archive worker detaches a closed month from `Bookings` with
`ALTER TABLE "Bookings" DETACH PARTITION`, then moves its rows into `BookingsArchive` in batches
recorded on the `BookingArchiveJobs` row. When the detached table is empty it is dropped and the
job becomes `completed`. A failure sets `failed` and stores the error text; it does not retry
automatically. Rows in a detached table remain in the database until the batch move finishes.
`BookingsArchive` is unpartitioned and has no separate retention window yet.

Staff can queue eligible months and inspect progress:

```bash
curl -sS -X POST "$BASE/v1/bookings/archive" \
  -H "Authorization: Bearer <staff-token>"
curl -sS "$BASE/v1/bookings/archive/jobs/<job-id>" \
  -H "Authorization: Bearer <staff-token>"
```

Status is `pending`, `running`, `completed`, or `failed`; `movedRows` rises toward `totalRows`.
Patients get `403`. Repeated archive requests skip months that already have a job row.

The worker takes the `clinic_booking_archive` advisory lock inside each batch transaction, so
two replicas do not process the same job at once. Lookups by booking `Id` alone scan all active
partitions because the query lacks `SlotStartsAtUtc`; queries that filter on `SlotStartsAtUtc`
can prune partitions. Detaching takes a brief lock on the parent table.

Patient names and emails are not written to application logs; the waitlist notification log line
uses `PatientId`. Notification delivery still needs the email and name in the outbox payload
until dispatch, which is why processed outbox messages have a shorter retention window.

## Patient export and erasure

Patients export and erase their own data with a patient bearer token; staff receive `403` and
anonymous callers `401`.

```bash
curl -sS "$BASE/v1/patients/me/export" \
  -H "Authorization: Bearer <patient-token>"
curl -sS -X DELETE "$BASE/v1/patients/me" \
  -H "Authorization: Bearer <patient-token>"
```

`GET /v1/patients/me/export` returns `application/x-ndjson`: one JSON object per line, each with
a `type` of `patient`, `booking`, `archivedBooking`, `waitlistEntry`, `bookingEvent`, `payment`,
`paymentLedgerEntry`, `paymentCancellationIntent`, or `auditEvent`. Rows stream from the
read-only database login in time order and are not buffered into one document; the endpoint
writes a `patient.exported` audit row before it starts. An unknown or erased patient returns
`404 patient_not_found`. The route allows up to 30 seconds and sets a 30 second database command
timeout.

`DELETE /v1/patients/me` is idempotent and returns `204`. In one transaction under the patient
advisory lock it:

- keeps the `Patients` row id, sets `Name` to `Erased patient`, replaces `Email` with
  `erased-<patient-id>@erased.invalid`, and sets `ErasedAtUtc`;
- deletes the patient's `Users` rows by `PatientId` or email, so issued tokens and login stop
  working immediately;
- deletes `Bookings` and `BookingsArchive` rows for the patient, releases their booked slots,
  and deletes `Waitlist`, `BookingEvents`, and waitlist outbox or dead-letter rows whose payload
  carries the patient's notification;
- queues one `PaymentCancellationIntent` for each pending, paid, or partially refunded payment
  on an erased booking that starts after now, using the same cancellation policy as
  `DELETE /v1/bookings/{id}`, and records `payment.refund_queued` for each; the cancellation
  worker later expires or refunds it;
- retains `Payments`, `PaymentLedgerEntries`, existing and new cancellation intents, and
  `AuditLogs` linked by the pseudonymous patient id, and writes one `patient.erased` audit row
  with counts only.

After erasure, `GET /v1/patients/me/export` returns `404`, and new bookings or waitlist entries
for the erased patient return `404 patient_not_found`.

## Check the audit log

As the database owner:

```sql
SELECT "OccurredAtUtc", "ActorRole", "Action", "ResourceType", "ResourceId", "PatientId"
FROM "AuditLogs"
WHERE "PatientId" = '<patient-uuid>'
ORDER BY "OccurredAtUtc";

SELECT "OccurredAtUtc", "Details"
FROM "AuditLogs"
WHERE "Action" = 'retention.purged'
ORDER BY "OccurredAtUtc" DESC
LIMIT 10;
```

Try an update to confirm append-only behaviour; it must fail:

```sql
UPDATE "AuditLogs" SET "Action" = 'tampered' WHERE "Action" = 'retention.purged';
```

Expected error: `ERROR: AuditLogs is append-only`.

## Limits

- The trigger stops ordinary SQL updates and deletes, including from the owner. A database
  superuser can still drop the trigger or restore an older backup; ship audit rows to external
  append-only storage before claiming tamper evidence.
- There is no legal hold yet; erasure keeps the pseudonymous patient id on financial and audit
  rows and cannot recall copies held by the payment provider. Released slots from erasure do not
  notify waitlisted patients, and a very large export is bounded by the 30 second timeout.
- Archiving keeps a second copy of booking identifiers and dates in `BookingsArchive`; it is not
  encrypted separately and has no hold or export path of its own.
- Render free sleeps when idle. The worker runs when the service is awake and its first pass is
  at startup, not on a wall-clock schedule the platform guarantees.
- If several API replicas run at once, the advisory lock serialises purges, but each replica still
  writes a `retention.purged` row for its pass. Counts are exact per transaction, not per day.
