# Clinicq

Appointment booking and waitlist for a single clinic. Patients find open slots, book,
reschedule and pay a deposit from a web app; clinic staff manage the same schedule. One
API serves the web client and is deployed from every push to `main`.

Status: the API and its deployment path are in place. The Angular web client is running;
remaining operational tooling is still being added.

## What it does

- Finds open appointment slots by clinic date, keeping calendar days correct across
  time-zone and daylight-saving changes.
- Prevents a retried booking request from creating a second booking and stops reschedules
  from overwriting someone else's change.
- Offers cancelled slots to a waitlist automatically, once per patient.
- Shows patients only their own bookings and keeps staff and patient access separate.
- Takes a deposit through Maya Checkout's hosted checkout page, so card details never
  reach the clinic's system; refunds can be partial or full.
- Limits how often one patient can try to book or cancel in a given window.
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
