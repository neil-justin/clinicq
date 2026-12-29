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
npm test -- --watch=false      # architecture, API drift check, then unit tests
npm run build:pages            # production build + runtime config.js + Pages _headers/_redirects
npm run preview:dist           # serve dist/web/browser at http://127.0.0.1:4173 with SPA fallback
npm run e2e                    # Playwright route/deep-link smoke + axe accessibility
npm run lighthouse             # Lighthouse CI budgets against the built app
```

## Runtime config

`public/config.js` is loaded before the app. For a Pages build, `build:pages` rewrites
`dist/web/browser/config.js` from public build variables (see `web/.env.example`):
`WEB_API_BASE_URL`, `WEB_GOOGLE_CLIENT_ID`, `WEB_SENTRY_DSN`, `WEB_ENVIRONMENT`, and
`WEB_API_ORIGIN` (used to tighten `connect-src` in `_headers`). None are secrets.

## Cloudflare Pages and Sentry

`.github/workflows/web.yml` verifies PRs and pushes, then deploys `main` to Cloudflare Pages
and uploads source maps to Sentry before deleting the `.map` files from the deploy.

Repository/environment setup:

- Variables: `WEB_API_BASE_URL`, `WEB_GOOGLE_CLIENT_ID`, `WEB_SENTRY_DSN`, `WEB_API_ORIGIN`,
  `CLOUDFLARE_PAGES_PROJECT`, `SENTRY_ORG`, `SENTRY_PROJECT`.
- Secrets: `CLOUDFLARE_API_TOKEN`, `CLOUDFLARE_ACCOUNT_ID`, `SENTRY_AUTH_TOKEN`.
- The Cloudflare Pages project must exist first; set the API's `Web__AllowedOrigins` (or local
  `WEB_ALLOWED_ORIGINS`) to the Pages custom domain and preview origin.
