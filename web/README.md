# Clinicq web client

Angular 22 web app for patients and clinic staff. See the repository root `README.md`
for local setup.

```bash
npm ci
npm start                      # http://localhost:4200
npm run build
npm run generate:api           # regenerate models/operations from docs/openapi/v1.json
npm run check:api              # fail if generated API files are stale
npm run test:architecture
npm run test:worker            # Worker BFF session/proxy unit tests (node:test)
npm test -- --watch=false      # architecture, Worker tests, API drift check, then unit tests
npm run build:web              # production build + runtime config.js + static _headers
npm run preview:dist           # serve dist/web/browser at http://127.0.0.1:4173 with SPA fallback
npm run e2e                    # Playwright route/deep-link smoke + axe accessibility
npm run lighthouse             # Lighthouse CI budgets against the built app
```

## Local auth dev loop

`ng serve` proxies `/bff` and `/v1` to the local Worker BFF on port `8787`
(see `proxy.conf.json`). Create the repo root `.env.local` from the root `.env.example`
for Compose, and `web/.env.local` from `web/.env.example` for the Angular and Worker
builds. Run two terminals:

```bash
# repo root: API on http://localhost:18080 (database + Redis included)
docker compose --env-file .env.local up --build

# web/: Worker BFF on 8787 pointing at the local API
cd web
npm run dev:bff

# web/: Angular app on http://localhost:4200
# (npm start runs config:dev first and writes ignored public/config.js from web/.env.local)
npm start
```

Open `http://localhost:4200`. Verification/reset links use
`AUTH_PUBLIC_BASE_URL=http://localhost:4200`. Without `WEB_GOOGLE_CLIENT_ID` in
`web/.env.local` (and the matching API `Auth__Google__WebClientId`) the Google button is
disabled; password, signup, verification, reset and refresh flows use the local API.

## Staging Worker

Pull requests run the local verify suite only. Pushes to `main` deploy the static app and BFF
to `web-staging` and smoke it; production is a separate manual dispatch of the verified
commit SHA (`gh workflow run web.yml -f sha=<sha>`). Both Workers share this
`wrangler.jsonc`; the staging job overrides the name with `--name web-staging` and sets
`API_ORIGIN` to the staging Render API plus `PREWARM_API=1`. On staging, `/bff/session`
starts a background `/health/ready` check so the sleeping Render API begins booting while
the app loads; production leaves this off because the synthetic check keeps its API warm.

Staging environment setup:

- GitHub `staging` variables: `WEB_API_ORIGIN` (`https://clinic-booking-api-staging.onrender.com`),
  `WEB_GOOGLE_CLIENT_ID`, `STAGING_WEB_URL` (`https://web-staging.clinicq.workers.dev`),
  `WEB_SENTRY_DSN`, `SENTRY_ORG` (`neil-n5`), and `SENTRY_PROJECT` (`clinicq-web-staging`).
- GitHub `staging` secrets: `CLOUDFLARE_API_TOKEN`, `CLOUDFLARE_ACCOUNT_ID`, and
  `SENTRY_AUTH_TOKEN` (org auth token with `org:ci` scope for source map uploads).
- Render staging API: `Auth__PublicBaseUrl` and `Web__AllowedOrigins` must both be
  `https://web-staging.clinicq.workers.dev`.
- Add `https://web-staging.clinicq.workers.dev` to the Google OAuth web client's authorized
  JavaScript origins when Google sign-in is enabled on staging.

## Runtime config

`config.js` is loaded before the app and is generated, not tracked. Public build variables
live in the environment or `web/.env.local` (see `web/.env.example`):
`WEB_API_BASE_URL` (empty for the same-origin BFF), `WEB_GOOGLE_CLIENT_ID`,
`WEB_SENTRY_DSN`, `WEB_ENVIRONMENT`, and `WEB_API_ORIGIN` (upstream API origin and CSP
`connect-src` allowlist; the Sentry DSN origin is added to `connect-src` too). None are secrets.

- `npm start` runs `config:dev`, which writes the ignored `web/public/config.js` from
  `web/.env.local`, so local Google sign-in uses your client ID.
- `npm run build:web` passes the env through to `scripts/write-runtime-config.mjs` and
  writes `dist/web/browser/config.js`; `web/.env.local` is loaded when present, and CI
  injects the same variables from GitHub environment variables.

## Auth BFF

The Worker entry point `worker/index.mjs` serves the static Angular assets and handles
`/bff/*` and `/v1/*` first. Login posts credentials to `/bff/auth/login`; the Worker calls
the API's `/v1/auth/token` server-side, stores the access and refresh tokens in a
per-session Durable Object (`SESSIONS`), and returns only an `HttpOnly`, `Secure`,
`SameSite=Strict` cookie plus a CSRF token in the JSON session view. State-changing BFF and
API requests require `X-CSRF-Token`; the Angular interceptor adds it from memory. No token
is written to `localStorage` or `sessionStorage`. `/v1/*` requests other than the
BFF-owned token/refresh/revoke/Google routes are proxied with the session bearer token.
The session store owns refresh rotation: expiring tokens or an API `401` refresh once
(single-flight per session), retry once, and return `401 session_expired` after a rejected
refresh. Logout revokes the current token and destroys the session. State-changing requests
also require a same-origin `Origin` when the browser sends one. Continue with Google uses
the official Google Identity Services script and posts the ID token to `/bff/auth/google`;
it is enabled only when `WEB_GOOGLE_CLIENT_ID` is set (see `docs/runbooks/auth.md` for the
owner Google Cloud setup). `API_ORIGIN` is the upstream API origin (a Worker var; the deploy
workflow sets it from `WEB_API_ORIGIN`). Login and Google-login error responses pass through
only structured JSON problems; non-JSON upstream pages such as a Render 502 HTML page become
a sanitized `upstream_unavailable` JSON problem, and the Angular client refuses to display
HTML error bodies as form detail. During a Render cold start, safe reads retry with backoff
while sign-in, token refresh and writes wait for `/health/ready` before running once. The
Angular shell shows a waking notice after 1.5 seconds without changing route, retries safe
page reads for up to 2.5 minutes, and then uses one shared "service is still waking up"
alert with Try again. Sign-in retries for up to 4 minutes only when BFF confirms it did not
forward credentials (`service_not_ready`). Page-specific errors are reserved for real API
failures.

## Cloudflare Workers Static Assets and Sentry

`.github/workflows/web.yml` verifies PRs and pushes, deploys `main` to the `web-staging`
Worker, and deploys the production `web` Worker (Workers Static Assets plus the BFF entry
point, configured in `wrangler.jsonc`) only on manual dispatch. Production uploads source
maps to Sentry before deleting the `.map` files from the deploy.
`_headers` is served natively by Workers Static Assets; SPA deep-link fallback comes from
`assets.not_found_handling: "single-page-application"` in `wrangler.jsonc`.

Repository/environment setup:

- Variables: `WEB_API_BASE_URL` (optional; leave empty for same-origin BFF),
  `WEB_GOOGLE_CLIENT_ID`, `WEB_SENTRY_DSN`, `WEB_API_ORIGIN`, `SENTRY_ORG`, `SENTRY_PROJECT`.
- Secrets: `CLOUDFLARE_API_TOKEN`, `CLOUDFLARE_ACCOUNT_ID`, `SENTRY_AUTH_TOKEN`.
- The API token needs Account → Workers Scripts → Edit; the Worker is created on first deploy.
  Site URL is `https://web.<account-workers-subdomain>.workers.dev`; set the API's
  `Web__AllowedOrigins` (or local `WEB_ALLOWED_ORIGINS`) to that origin.
