# Patients

Part of [Endpoint behavior notes](README.md).

| Endpoint | How the request is handled |
| --- | --- |
| `GET /v1/patients/me` | <ul><li>Requires patient policy.</li><li>Reads the caller's own patient profile from the read-only database.</li><li>Missing or erased profile returns 404 `patient_not_found`.</li></ul> |
| `GET /v1/patients/me/export` | <ul><li>Requires patient policy; missing or erased patient returns 404.</li><li>Writes a `patient.exported` audit row.</li><li>Streams `application/x-ndjson` from the read-only database with a 30 second command timeout.</li><li>Stream contains patient profile, current and archived bookings, waitlist entries, booking events, payments, ledger entries, cancellation intents, and audit rows linked to the patient id.</li></ul> |
| `DELETE /v1/patients/me` | <ul><li>Requires patient policy; missing patient returns 404.</li><li>Transaction with patient advisory lock; already erased patient returns 204.</li><li>Queues payment cancellation intents where policy requires provider action; releases booked slots with `ReleasedAtUtc = now`.</li><li>Deletes current and archived bookings, waitlist entries, booking events, and users tied to the patient; removes matching `waitlist.slot_opened` outbox and dead-letter rows.</li><li>Anonymises patient with name `Erased patient`, generated `erased-...@erased.invalid` email, and `ErasedAtUtc`.</li><li>Keeps audit and financial rows under the pseudonymous patient id; commit returns 204.</li></ul> |
