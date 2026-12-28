# Clinicq

Appointment booking and waitlist for a single clinic. Patients find open slots, book,
reschedule and pay a deposit from a web or Android app; clinic staff manage the same
schedule. One API serves both clients and is deployed from every push to `main`.

Status: the API and its deployment path are in place. The web client, the Android client,
and the remaining operational tooling are still being added.

## What it does

- Finds open appointment slots by clinic date, keeping calendar days correct across
  time-zone and daylight-saving changes.
- A retried booking request cannot create a second booking.
- Rescheduling does not overwrite someone else's change.
- Offers cancelled slots to a waitlist automatically, once per patient.
- Patients see only their own bookings; staff and patient access stay separate.
- Takes a deposit through a hosted checkout page so card details never reach the clinic's
  system; refunds can be partial or full.
- Slows booking floods and slot sniping by limiting how often one patient can try to book
  or cancel in a given window.
- Answers booking questions in plain language using the clinic's own rules.
- The Angular web app and Flutter Android app share one API contract.

## Architecture

![Clinicq container architecture](docs/architecture.svg)

Container view: patients and staff use the web and Android apps; the API runs on Render behind a Cloudflare edge worker and uses Neon PostgreSQL, Layerbase Redis, Groq and PayMongo.

![Clinicq optional deployments](docs/architecture-deployments.svg)

Optional deployments: one CloudFormation stack creates the AWS VPC, ALB, ECS Fargate service, RDS and ECR path; a kind cluster runs the same image with Helm and ArgoCD.

Endpoint behavior notes: [docs/endpoints/README.md](docs/endpoints/README.md).

## Tech stack

| Part | Stack | Role |
| --- | --- | --- |
| API | C# on .NET 10, ASP.NET Core | Serves booking, waitlist, payment and assistant endpoints |
| Data | PostgreSQL with pgvector, Redis | Stores bookings, slots and clinic knowledge; caches slot searches and shares limits |
| Clients | Angular, Flutter (Dart) | Web app and Android app for patients and staff |
| AI | Groq model with tool calling | Answers booking questions in plain language |
| Payments | Hosted checkout (PayMongo test mode) | Collects the deposit and handles refunds without storing card data |
| Delivery | Docker, GitHub Actions, Render, Cloudflare Pages | Builds, tests and ships each push; hosts the API and web app |
| Monitoring | OpenTelemetry, Grafana Cloud | Traces, metrics and alerts for the running service |
| Testing | xUnit, Testcontainers, k6 | Unit, integration, load and failure checks |
| Optional deployments | AWS (ECS Fargate, RDS, CloudFormation), Terraform, kind/Helm/ArgoCD | Cloud and Kubernetes deployments outside the main site |

## Local setup

Needs the .NET 10 SDK and Docker with Compose. The Angular web client and Flutter Android
app are not in the repository yet.

1. Create a local env file and set `AUTH_SIGNING_KEY` to at least 32 characters. The other
   values have working local defaults.

   ```bash
   cp .env.example .env.local
   openssl rand -hex 32    # paste into AUTH_SIGNING_KEY in .env.local
   ```

2. Start PostgreSQL, Redis, Toxiproxy and the API. Database migrations run at API startup.

   ```bash
   docker compose --env-file .env.local up --build
   ```

3. Check the API from another terminal and open the interactive API docs.

   ```bash
   curl localhost:18080/health/live    # {"status":"ok","version":"dev"}
   curl localhost:18080/health/ready
   ```

   Dev API docs: `http://localhost:18080/scalar/v1`

4. Run the tests from the repo root. The integration suite starts its own PostgreSQL and
   Redis containers through Testcontainers, so Docker must be running.

   ```bash
   dotnet test
   ```

Stop the local stack with `docker compose --env-file .env.local down`.

## Contributing

Open an issue for a bug or a question. Pull requests are welcome for fixes; for anything
larger, open an issue first so we can agree on the approach.

## License

UNLICENSED. There is no `LICENSE` file yet, so no rights are granted beyond reading the
code.
