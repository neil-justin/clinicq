# Clinicq

**Clinicq** is an end-to-end appointment booking and waitlist platform. Patients discover
available consultation slots, book or reschedule, join a waitlist, and pay deposits online.
Clinic staff manage schedules, bookings, payments and waitlist recovery from one web
console, backed by a single API and production deployment pipeline.

Status: the API and its deployment path are in place. The Angular web client is running;
remaining operational tooling is still being added.

<p align="center">
  <img src="docs/screenshots/landing-desktop.png" alt="Clinicq landing page, desktop view" width="620" />
  <img src="docs/screenshots/landing-mobile.png" alt="Clinicq landing page, mobile view" width="200" />
</p>

## What it does

- Lets patients discover open consultation slots by clinic day and complete a booking in
  a few steps.
- Guarantees one booking per appointment under retries and concurrent requests.
- Makes rescheduling safe, so one change never overwrites another.
- Automatically offers cancelled slots to waiting patients, once per patient.
- Takes deposits through hosted Maya Checkout with full or partial refunds and no card data
  stored in the app.
- Separates patient and staff access, keeping bookings private and staff operations
  protected.
- Protects availability from booking floods and slot sniping with per-patient limits.
- Answers booking questions in plain language using the clinic's own rules.

## Architecture

![Clinicq container architecture](docs/architecture.svg)

Container view: patients and staff use the Angular web app; the API runs on Render behind
a Cloudflare edge worker and uses Neon PostgreSQL, Layerbase Redis, Groq and Maya Checkout.

![Clinicq optional deployments](docs/architecture-deployments.svg)

Optional deployments: one CloudFormation stack creates the AWS VPC, ALB, ECS Fargate
service, RDS and ECR path; a kind cluster runs the same image with Helm and ArgoCD.

Endpoint behavior notes: [docs/endpoints/README.md](docs/endpoints/README.md).

## Tech stack

| Part                 | Stack                                                               | Role                                                                                |
| -------------------- | ------------------------------------------------------------------- | ----------------------------------------------------------------------------------- |
| API                  | C# on .NET 10, ASP.NET Core                                         | Serves booking, waitlist, payment and assistant endpoints                           |
| Data                 | PostgreSQL with pgvector, Redis                                     | Stores bookings, slots and clinic knowledge; caches slot searches and shares limits |
| Client               | Angular (TypeScript, Angular Material)                              | Web app for patients and clinic staff                                               |
| AI                   | Groq model with tool calling                                        | Answers booking questions in plain language                                         |
| Payments             | Hosted checkout (Maya Checkout sandbox)                             | Collects the deposit and handles refunds without storing card data                  |
| Delivery             | Docker, GitHub Actions, Render, Cloudflare Workers                  | Builds, tests and ships each push; hosts the API and web app                        |
| Monitoring           | OpenTelemetry, Grafana Cloud                                        | Traces, metrics and alerts for the running service                                  |
| Testing              | xUnit, Testcontainers, k6                                           | Unit, integration, load and failure checks                                          |
| Optional deployments | AWS (ECS Fargate, RDS, CloudFormation), Terraform, kind/Helm/ArgoCD | Cloud and Kubernetes deployments outside the main site                              |

## License

MIT — see [LICENSE](LICENSE).
