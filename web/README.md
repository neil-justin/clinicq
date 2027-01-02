# Clinicq web client

Angular web application for patients and clinic staff. A same-origin Cloudflare Worker
acts as a backend-for-frontend (BFF), keeping session tokens server-side and calling the
Clinicq API through one generated typed client. See the repository root
[README](../README.md) for the project overview.

## Stack

- Angular 22, TypeScript, Angular Material
- Cloudflare Workers Static Assets and Worker BFF
- Generated API client from the OpenAPI contract
- Vitest, Playwright, axe, Lighthouse CI and Sentry

## Layout

- `src/app/features/<slice>/` — patient, staff, auth and shared feature slices
- `src/app/shared/` and `src/app/core/` — cross-cutting UI and app infrastructure
- `worker/` — Cloudflare Worker BFF and static asset entry point
- `e2e/` — Playwright route, deep-link and accessibility checks

## Documentation

- [Product direction](../PRODUCT.md)
- [Auth runbook](../docs/runbooks/auth.md)
- [OpenAPI contract](../docs/openapi/v1.json)
- [Architecture decisions](../docs/adr/README.md)
