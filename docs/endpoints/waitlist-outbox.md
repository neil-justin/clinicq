# Waitlist and outbox

Part of [Endpoint behavior notes](README.md).

| Endpoint | How the request is handled |
| --- | --- |
| `GET /v1/waitlist` | <ul><li>Any authenticated user with valid pagination.</li><li>Patients see only their own entries; staff see all.</li><li>Reads from the read-only database and returns 200 with a paged list, newest first.</li></ul> |
| `POST /v1/waitlist` | <ul><li>Requires patient policy. Body needs `patientId` and `doctorId`; `patientId` must match token subject, otherwise 403.</li><li>Missing or erased patient returns 404 `patient_not_found`; unknown doctor returns 404 `doctor_not_found`.</li><li>Inserts a `WaitlistEntry` and `waitlist.joined` audit row in one save; returns 201.</li></ul> |
| `GET /v1/outbox/dead-letters` | <ul><li>Requires staff policy.</li><li>Returns waitlist outbox dead letters from the read-only database, newest first, with paging.</li><li>Invalid pagination returns 400.</li></ul> |
| `POST /v1/outbox/dead-letters/{id}/replay` | <ul><li>Requires staff policy.</li><li>Transaction inserts the message back into `OutboxMessages` and deletes the dead-letter row.</li><li>Returns 204 or 404; the outbox worker delivers it on its next batch.</li></ul> |

## Background worker

`WaitlistOutboxWorker` calls `WaitlistOutbox.DispatchOnce`. The outbox claims a batch with a lease and fencing token, sends each notification through `INotificationSender` (Resend, SMTP, or log depending on configuration), and marks it processed only when the fencing token still matches. Failures increment attempts; after the configured maximum (5 by default) the message moves to `OutboxDeadLetters`. The worker also reports outbox lag for alerting.

Booking cancellation inserts `waitlist.slot_opened` rows for the freed doctor's waitlist in the cancel transaction. The worker owns delivery after commit.
