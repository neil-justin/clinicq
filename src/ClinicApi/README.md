# Clinicq API

ASP.NET Core API for Clinicq, a single-clinic appointment booking and waitlist service.
It serves booking, waitlist, patient, staff, payment and assistant endpoints for the
Angular web client.

## Stack

- C# on .NET 10, ASP.NET Core
- PostgreSQL with pgvector through EF Core
- Redis for slot cache, rate limits and concurrency leases
- Maya Checkout for hosted deposits and refunds
- Groq for the booking assistant
- OpenTelemetry with Grafana Cloud
- xUnit and Testcontainers for tests

## Layout

- `src/ClinicApi/<Feature>/` — feature slices such as `Bookings`, `Payments`, `Slots`,
  `Waitlist`, `Assistant` and `Patients`
- `src/ClinicApi/Api/` — HTTP pipeline, authentication and shared API plumbing
- `src/ClinicApi/Data/` and `src/ClinicApi/Domain/` — persistence and domain models
- `tests/ClinicApi.Tests/` and `tests/ClinicApi.IntegrationTests/` — unit and integration tests

## Documentation

- [OpenAPI contract](../../docs/openapi/v1.json)
- [Endpoint notes](../../docs/endpoints/README.md)
- [Architecture diagram](../../docs/architecture.puml)
- [Architecture decisions](../../docs/adr/README.md)
- [Operations runbooks](../../docs/runbooks/)
