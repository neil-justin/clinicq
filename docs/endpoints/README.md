# Endpoint behavior notes

OpenAPI ([`docs/openapi/v1.json`](../openapi/v1.json)) owns the contract: method, path, auth scheme, request body, parameters, and responses for **52 operations across 45 paths**.

These pages describe how each endpoint handles a request. They cover ownership, validation, transactions, idempotency, side effects, cache, external calls, and asynchronous follow-up. Access labels reflect endpoint capabilities: `anon` means no bearer token; `patient` means `patient.self`; `staff` means `clinic.operations` (staff and admin); `admin` means `staff.manage`; any signed-in patient, staff, or admin satisfies `Any authenticated`.

All `/v1` requests share one HTTP pipeline: correlation id and OpenTelemetry, security headers, JWT authentication where required, a per-caller Redis rate limit (600 per minute by default, anonymous public slot search excluded), a service-wide Redis concurrency lease, and exception-to-problem mapping. When Redis is missing, limits and cache fall back to per-replica memory.

| Domain | Endpoints | Behavior notes |
| --- | ---: | --- |
| Health and readiness | 3 | [health-readiness.md](health-readiness.md) |
| Auth and accounts | 10 | [auth-account.md](auth-account.md) |
| Staff invitations | 4 | [staff-invitations.md](staff-invitations.md) |
| Staff accounts | 3 | [staff-accounts.md](staff-accounts.md) |
| Catalog | 2 | [catalog.md](catalog.md) |
| Slots | 4 | [slots.md](slots.md) |
| Bookings | 8 | [bookings.md](bookings.md) |
| Payments | 10 | [payments.md](payments.md) |
| Waitlist and outbox | 4 | [waitlist-outbox.md](waitlist-outbox.md) |
| Patients | 3 | [patients.md](patients.md) |
| Assistant | 1 | [assistant.md](assistant.md) |
