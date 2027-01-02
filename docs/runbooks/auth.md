# Auth, account lifecycle, sessions, revocation, and login throttling

Use this when setting up account email, or when a token needs to be invalidated or a login flood is reported.

## Quick setup (local)

Follow these steps in order. All environments send mail through the Mailjet Send API over HTTPS port 443, which works on local Docker and Render free. There is no SMTP, log-only, or alternate provider mode.

1. **Generate the signing key.** Run `openssl rand -base64 48` and copy the output.
2. **Create `.env.local`.** Run `cp .env.example .env.local` in the repo root and fill it in.
3. **Fill the auth values.**
   - `AUTH_SIGNING_KEY`: the value from step 1.
   - `AUTH_PUBLIC_BASE_URL`: the web address that will handle the verify and reset pages. Locally use `http://localhost:4200`.
4. **Create a Mailjet account, verify a sender address, and create an API key.**
   - Sign up at `https://www.mailjet.com`.
   - Add the sender address under Sender addresses and verify it by opening the email Mailjet sends to that address. A verified single sender such as a Gmail address can send without owning a domain or publishing DNS records.
   - Generate a REST API key and secret under API Key Management. The API key is the Basic auth username and the secret is the Basic auth password.
   - Deliverability caveat: sending from a free mailbox address through Mailjet has limited sender reputation and is more likely to land in spam or be throttled. Before relying on it for production or higher volume, verify a domain you own and publish Mailjet's SPF and DKIM records plus a DMARC policy.
5. **Set the email values in `.env.local`** (never commit the real address or keys):
   ```text
   NOTIFICATIONS_EMAIL_MAILJET_API_KEY=mj_api_key_xxxxxxxxx
   NOTIFICATIONS_EMAIL_MAILJET_SECRET_KEY=mj_secret_xxxxxxxxx
   NOTIFICATIONS_EMAIL_FROM_ADDRESS=<verified sender address>
   NOTIFICATIONS_EMAIL_FROM_NAME=Clinicq
   ```
   `NOTIFICATIONS_EMAIL_FROM_ADDRESS` must match the verified sender address. If any Mailjet setting is missing, sends fail with a configuration error instead of silently falling back.
6. **Start the local stack.** Run `docker compose --env-file .env.local up --build` from the repo root. The API applies pending migrations at startup when `Database:MigrateOnStartup` is true (the default).
7. **Walk the live flow with curl.**
   - Signup: `curl -i -X POST "$BASE/v1/auth/signup" -H "Content-Type: application/json" -d '{"name":"Test Patient","email":"you@example.com","password":"correct horse battery staple"}'` returns `202` and sends the verification email.
   - Open the email and copy the `token` query value from the `/verify-email?token=...` link. The link currently opens the future web client route, so the browser refuses `localhost:4200` until that client exists; use the token with `curl` below instead.
   - Verify: `curl -i -X POST "$BASE/v1/auth/verify-email" -H "Content-Type: application/json" -d '{"token":"<token>"}'` returns `204`.
   - Login: `curl -i -X POST "$BASE/v1/auth/token" -H "Content-Type: application/json" -d '{"email":"you@example.com","password":"correct horse battery staple"}'` returns `200` with a token. Logging in before verification returns `403 email_not_verified`.
   - Reset: `curl -i -X POST "$BASE/v1/auth/forgot-password" -H "Content-Type: application/json" -d '{"email":"you@example.com"}'` returns `202` and sends the reset email. Copy its `/reset-password?token=...` value, then `POST /v1/auth/reset-password` with `{"token":"<token>","newPassword":"a brand new correct horse phrase"}` returns `204`. The old password and old tokens stop working.
8. **For Render staging and production.** Add these environment variables in each Render dashboard (the blueprint marks the keys and sender address `sync: false`):
   ```text
   Auth__PublicBaseUrl=https://web.<account-workers-subdomain>.workers.dev
   Notifications__Email__MailjetApiKey=<Mailjet API key>
   Notifications__Email__MailjetSecretKey=<Mailjet secret key>
   Notifications__Email__FromAddress=<verified sender address>
   Notifications__Email__FromName=Clinicq
   ```
   Use the web Worker origin for that environment: `https://web.clinicq.workers.dev` for
   production and `https://web-staging.clinicq.workers.dev` for staging. Never point
   `Auth__PublicBaseUrl` at the Render API origin; the API does not serve the `/verify-email`
   or `/reset-password` pages. Then send a real signup and confirm the email arrives.

| Variable                                | Where it comes from                                                                    |
| --------------------------------------- | -------------------------------------------------------------------------------------- |
| `AUTH_SIGNING_KEY`                      | Generate yourself with `openssl rand -base64 48`; keep it secret.                      |
| `AUTH_PUBLIC_BASE_URL`                  | Web Worker origin that serves the verify/reset pages; local default `http://localhost:4200`. |
| `NOTIFICATIONS_EMAIL_MAILJET_API_KEY`   | Mailjet API Key Management; secret, use as Basic auth username.                        |
| `NOTIFICATIONS_EMAIL_MAILJET_SECRET_KEY`| Mailjet API Key Management; secret, use as Basic auth password.                        |
| `NOTIFICATIONS_EMAIL_FROM_ADDRESS`      | Sender address verified in Mailjet; must match the verified sender.                    |
| `NOTIFICATIONS_EMAIL_FROM_NAME`         | Display name on the From line, default `Clinicq`.                                      |

## Roles and first admin

Clinicq has three single-role accounts: `patient`, `staff`, and `admin`. Endpoints
check capabilities: `patient.self` for patient endpoints, `clinic.operations` for staff
and admin, and `staff.manage` for admin-only staff management. Public signup always
creates a `patient`.

Create the first `admin` once with the API's bootstrap command. It runs the same
`PasswordHasher`, EF Core transaction and `AuditTrail` path as signup: it prompts for the
email and a hidden password (12-256 characters), refuses an email that already has an
account, inserts a verified admin with no patient profile, and records an
`admin.bootstrap_created` audit row in the same transaction. It reads the owner
connection string from `ADMIN_DATABASE_URL`; never pass credentials, email, or password as
arguments. Always pass `--environment` explicitly; a `local` apply refuses non-localhost
database hosts.

1. Dry run (checks the email is free and prints no account data):

   ```bash
   export ADMIN_DATABASE_URL='<target owner connection string>'
   dotnet run --project src/ClinicApi -- --bootstrap-admin --environment local
   ```

2. Apply locally:

   ```bash
   dotnet run --project src/ClinicApi -- --bootstrap-admin --environment local --apply
   unset ADMIN_DATABASE_URL
   ```

3. Apply to staging or production only after the target is chosen deliberately; production
   requires `--confirm-production`:

   ```bash
   dotnet run --project src/ClinicApi -- --bootstrap-admin --environment staging --apply
   dotnet run --project src/ClinicApi -- --bootstrap-admin --environment production --apply --confirm-production
   ```

Sign in with the created email after the command reports `"mode": "created"`; the admin
lands on the staff console. Staff invitations and team management are added separately.

## Staff accounts

Admins manage staff/admin accounts from `/staff/team` or `/v1/staff/accounts`:
change role between `staff` and `admin`, deactivate/reactivate, or revoke all sessions.
Every change increments `TokenVersion`, invalidating existing tokens. The last active
admin cannot be demoted or deactivated (`409 last_admin`). Deactivated accounts cannot
sign in or refresh sessions (`403 account_deactivated`).

Staff console list APIs enrich rows with patient and doctor names; staff slots also
accept `date=yyyy-MM-dd` for a day agenda.

## Staff invitations

Admins invite `staff` or `admin` users from `/staff/team`. Each invitation is a
single-use email link valid for `Auth:InvitationTokenHours` (default 168 hours / 7 days).
Resending rotates the token and invalidates the old link; revoking ends it immediately.
Invite creation is rejected when the email already has an account, and an active pending
invite blocks public patient signup for that email.

Accepting an invite creates a verified account with the invited role and no patient
profile, then redirects to sign in. If Mailjet delivery fails, the invitation remains
pending and the API returns `503 invitation_email_failed`; use resend after fixing email
delivery. The invitation management API requires the `staff.manage` capability (`admin`
only) and writes audit rows for send, resend, revoke and accept without storing tokens or
emails in audit details.

## Tokens and session renewal

- Passwords are stored with the ASP.NET Core Identity `PasswordHasher` (PBKDF2 with a
  random salt and format version). Signing-key rotation remains an explicit operator
  action: replacing `Auth:SigningKey` immediately invalidates every existing access token.
- Login: `POST /v1/auth/token` with `{ "email", "password" }`. The response carries a
  short-lived HMAC access token (`Auth:TokenLifetimeMinutes`, default 15 minutes), its
  `expiresAtUtc`, the `role`, a rotating refresh token `refreshToken`, and
  `refreshTokenExpiresAtUtc` (default 30 days). Every access token gets a unique `jti`.
- Login tokens include a `ver` claim equal to `Users.TokenVersion`. On every validated
  token the API reads the user's current version; a mismatch returns `401` with
  `unauthenticated`.
- Tokens issued before versioning existed have no `ver` claim and stay valid until they
  expire.
- `POST /v1/auth/refresh` with `{ "refreshToken" }` returns the same response shape with a
  new access token and a new refresh token. Refresh tokens are random 256-bit values stored
  only as SHA-256 hashes in `RefreshTokens`, grouped by `FamilyId`.
- A refresh token is single-use: a successful refresh consumes it and issues its successor
  in the same family. Replaying a consumed token returns `401 invalid_refresh_token` and
  revokes the whole family, so the newest token also stops working. Expired, revoked, or
  unknown tokens return the same `401 invalid_refresh_token`.

### Shared web and Android contract

- Login and refresh responses share `TokenResponse`: `token`, `expiresAtUtc`, `role`,
  `refreshToken`, `refreshTokenExpiresAtUtc`.
- Clients keep the access token in memory and send it as `Authorization: Bearer`. On a
  `401 unauthenticated`, call refresh once; if refresh fails, clear the session and return
  to login. Do not retry the same refresh token after a failure.
- Web uses a same-origin Backend-for-Frontend (BFF), implemented in the Angular host Worker
  (`web`), as the OAuth confidential client (Authorization Code + PKCE). The BFF holds the
  access, refresh and ID tokens server-side in a session store and attaches the Bearer token
  when proxying allowlisted API requests. The browser gets only an `HttpOnly`, `Secure`,
  `SameSite=Strict` session cookie (`SameSite=Lax` only if a redirect flow requires it) and
  sends a CSRF header on state-changing calls. Never store tokens in `localStorage` or
  `sessionStorage`. The Worker exposes `/bff/auth/login`, `/bff/auth/logout` and
  `/bff/session`; `/v1/*` requests proxy to `API_ORIGIN` with the session bearer token,
  except the BFF-owned token, refresh, revoke and Google routes. Sessions live in a
  per-session Durable Object (`SESSIONS`). Refresh rotation is single-flight inside that
  Durable Object and in the local fallback: requests that see an access token within 30
  seconds of expiry, or a `401` from the API, refresh once, retry once with the new bearer
  token, and reuse the successor if another request already rotated the session. A rejected
  refresh deletes the session and returns `401 session_expired` with a cleared cookie.
  Logout refreshes an expired access token if needed, calls `POST /v1/auth/revoke` with the
  current token so every refresh family is revoked, and destroys the BFF session. State-
  changing requests require both a same-origin `Origin` (when sent) and matching
  `X-CSRF-Token`; the cookie is `__Host-` prefixed, `HttpOnly`, `Secure`, `SameSite=Strict`,
  `Path=/` with no `Domain`. Implementation and verification live in `m16l5`
  (login/session/logout) and `m16l8` (renewal/rotation). Login and Google-login only relay
  structured JSON problems from the API; an HTML or malformed upstream error (for example a
  Render 502 page while the API is cold or restarting) becomes a JSON
  `upstream_unavailable` problem without forwarding the upstream body. To survive a Render
  free cold start, the BFF retries safe reads and waits on `/health/ready` (bounded to 75
  seconds) before sign-in, token refresh, or a state-changing request, then sends that
  request once; writes and refresh rotation are never replayed. On staging only
  (`PREWARM_API=1`), `GET /bff/session` starts a background `/health/ready` check so
  opening any page wakes a sleeping Render API while the app loads; throttled to once per
  30 seconds per isolate. The web client shows a
  waking notice when an API request is still pending after 1.5 seconds, retries safe page
  reads for up to 2.5 minutes, and then shows one shared "service is still waking up" alert
  with a Try again button. Real API errors keep each page's own message. If the readiness
  wait expires before sign-in, BFF returns `503 service_not_ready`; the client retries that
  sign-in for up to 4 minutes because no credentials were forwarded. Android stores its
  refresh token in `flutter_secure_storage` and uses a serialized refresh interceptor so two
  requests do not race the same refresh token.
- `POST /v1/auth/revoke` with the access token is logout and revoke-all: it bumps the user's
  token version and revokes every refresh token in every family for that user. Password
  reset does the same for refresh tokens, and patient erasure deletes them with the user.

| Setting                     | Default | Effect                            |
| --------------------------- | ------- | --------------------------------- |
| `Auth:TokenLifetimeMinutes` | `15`    | access token lifetime             |
| `Auth:RefreshTokenDays`     | `30`    | refresh token lifetime from issue |

## Signup and email verification

`POST /v1/auth/signup` with `{ "name", "email", "password" }` creates a patient and an
unverified login. Passwords must be 12 to 256 characters; the response is `202` with
`{"status":"verification_sent"}`. A duplicate normalized email returns `409 email_taken`.
Login with the correct password returns `403 email_not_verified` until the email is verified.

The verification link goes to `{Auth:PublicBaseUrl}/verify-email?token=<raw-token>`. Only the
SHA-256 hash is stored in `AccountTokens`, the raw token is never logged, and
`POST /v1/auth/verify-email` with `{ "token" }` consumes it once (`204`); replay, expiry, or a
wrong purpose returns `400 invalid_verification_token`. `POST /v1/auth/resend-verification`
with `{ "email" }` always answers `202`, invalidates the previous unused link, and is limited
per email by `Auth:VerificationRateLimit` (`5` per `900` seconds by default).

| Setting                                     | Default                 | Effect                                        |
| ------------------------------------------- | ----------------------- | --------------------------------------------- |
| `Auth:PublicBaseUrl`                        | `http://localhost:4200` | base URL used in verification and reset links |
| `Auth:VerificationTokenHours`               | `24`                    | verification link lifetime                    |
| `Auth:VerificationRateLimit:Enabled`        | `true`                  | per-email resend limit switch                 |
| `Auth:VerificationRateLimit:PermitLimit`    | `5`                     | resend emails allowed per window              |
| `Auth:VerificationRateLimit:WindowSeconds`  | `900`                   | resend window length                          |
| `Auth:PasswordResetRateLimit:PermitLimit`   | `5`                     | reset emails allowed per email per window     |
| `Auth:PasswordResetRateLimit:WindowSeconds` | `900`                   | reset email window length                     |

### Email delivery, SPF, DKIM and DMARC

`INotificationSender` is the small seam for waitlist and account email. Production registers only `MailjetNotificationSender`, which sends an HTTPS `POST` to `https://api.mailjet.com/v3.1/send` on port 443 using Basic auth (`API key:secret`). It checks both the HTTP status and `Messages[0].Status` from the Mailjet response. Failures throw a generic error and log only the HTTP status or that the provider did not accept the message; they never log the recipient address, name, token, or link. Tests replace `INotificationSender` with a fake sender.

Mailjet settings:

```text
Notifications:Email:MailjetApiKey=<secret>
Notifications:Email:MailjetSecretKey=<secret>
Notifications:Email:FromAddress=<verified sender address>
Notifications:Email:FromName=Clinicq
```

The cheap setup is Mailjet single-sender verification with a Gmail address: no domain or DNS records are required, and `FromAddress` must be the verified Gmail address. Deliverability is the tradeoff: mail sent from a free mailbox address has weak sender reputation and may be marked as spam or rate-limited. For production or higher volume, add a domain you own in Mailjet and publish its records:

- **SPF:** publish the TXT record Mailjet provides for the domain, with exactly one SPF TXT record per domain.
- **DKIM:** add the CNAME or TXT selector records Mailjet provides and verify a delivered message shows `dkim=pass`.
- **DMARC:** publish `_dmarc.<your-domain>` TXT starting at `v=DMARC1; p=quarantine; rua=mailto:<postmaster>` and move to `p=reject` after alignment passes.

A live signup, verification, reset and login is the acceptance check after the Mailjet keys and verified sender are in place. Local and CI tests use a fake `INotificationSender`, so a green suite does not prove live Mailjet delivery or sender verification.

## Password reset

`POST /v1/auth/forgot-password` with `{ "email" }` always answers `202` with
`{"status":"reset_requested"}` whether or not the account exists, so the endpoint does not
reveal registered emails. For a verified account it invalidates previous unused reset links,
stores a new SHA-256 token hash with a lifetime of `Auth:ResetTokenMinutes` (`60` by default),
and sends `{Auth:PublicBaseUrl}/reset-password?token=<raw-token>` through the notification
sender. It is limited per normalized email by `Auth:PasswordResetRateLimit` (`5` per `900`
seconds by default) and returns `429 password_reset_rate_limited` with `Retry-After`.

`POST /v1/auth/reset-password` with `{ "token", "newPassword" }` checks the 12 to 256
character password rule, consumes the token once in a transaction, replaces the password
hash, increments `Users.TokenVersion`, revokes every refresh token for the user, and consumes
any other pending reset tokens for the user. Replay, expiry, or a token of another purpose
returns `400 invalid_reset_token`. Incrementing the token version makes access tokens issued
before the reset return `401`.
The reset writes an `auth.password_reset` audit row without the password or token. Reset
tokens are deleted when the patient erasure path deletes the user row.

## Continue with Google

`POST /v1/auth/google` accepts `{ "idToken" }`, verifies the Google ID token with cached
Google JWKS (issuer, web/Android audience allowlist, expiry and `email_verified`), and
returns the same `TokenResponse` as password login. It looks up a stable Google `sub` in
`ExternalLogins`: an existing link signs in to its user, an existing verified email is
linked without creating a second patient, and an existing **unverified** email is rejected
with `409 email_not_verified` rather than auto-linked. A new Google user creates a verified
patient. Sign-ins are rate-limited per Google subject (`Auth:Google:LoginRateLimit`, default
20 per 60 seconds) and audited as `auth.google_signin`. No client secret is used in the web
client or API.

The web client uses the official Google Identity Services script and posts the ID token to
the BFF `/bff/auth/google`, which forwards it to the API and stores the returned tokens in
the server-side session. Setting `WEB_GOOGLE_CLIENT_ID` enables the button; when empty the
page shows a disabled explanation.

Owner setup (manual):

1. In Google Cloud Console, create an OAuth 2.0 **Web application** client ID. Add authorized
   JavaScript origins for the local origin (`http://localhost:4200`) and the deployed Worker
   origin (`https://web.<account-workers-subdomain>.workers.dev`; add a custom domain if used).
   No client secret is needed for GIS and none is stored in the repo.
2. Set `WEB_GOOGLE_CLIENT_ID` to that web client ID for the web build.
3. Set the API `Auth__Google__WebClientId` to the same web client ID. If Android sign-in is
   added later, create a separate Android OAuth client bound to the package name and SHA-1
   and set `Auth__Google__AndroidClientId`; the API accepts either allowlisted audience.
4. Keep `Auth:Google:Mode` at `google` for real JWKS verification. `Auth:Google:Mode=fake`
   accepts unsigned `fake.<base64url-json>` tokens for tests and is refused unless the
   environment is `Testing` or `Development`.

| Setting | Default | Effect |
| --- | --- | --- |
| `Auth:Google:Mode` | `google` | `google` uses JWKS; `fake` is test/dev only |
| `Auth:Google:WebClientId` | empty | Allowed web ID token audience |
| `Auth:Google:AndroidClientId` | empty | Allowed Android ID token audience |
| `Auth:Google:JwksUrl` | `https://www.googleapis.com/oauth2/v3/certs` | Cached Google signing keys |
| `Auth:Google:CacheSeconds` | `3600` | JWKS cache lifetime; unknown keys force one refresh |
| `Auth:Google:TimeoutMs` | `5000` | Per-attempt JWKS fetch timeout |
| `Auth:Google:LoginRateLimit:PermitLimit` | `20` | Google sign-in attempts per subject per window |

## Revoke

A signed-in user can invalidate all of their tokens immediately:

```bash
curl -i -X POST "$BASE_URL/v1/auth/revoke" -H "Authorization: Bearer $TOKEN"
```

Expected: `204 No Content`; the access token, any earlier access tokens for that user, and all of
their refresh tokens across every family return `401`. Logging in again issues a token with
the incremented version and a new refresh family.

To revoke from SQL during an incident, increment `"TokenVersion"` for the user row and set
`"RevokedAtUtc"` on that user's rows in `"RefreshTokens"`. There is no unaudited admin
endpoint for revoking another account.

## Brute-force throttle

`POST /v1/auth/token` counts attempts per normalized email in a fixed window through the
shared Redis limiter, falling back to an in-process window when Redis is unavailable.
Above the limit the endpoint returns `429` with `Retry-After` and problem code
`login_rate_limited`, even when the password is correct.

| Setting                             | Default | Effect                                    |
| ----------------------------------- | ------- | ----------------------------------------- |
| `Auth:LoginRateLimit:Enabled`       | `true`  | turn the per-email login window on or off |
| `Auth:LoginRateLimit:PermitLimit`   | `10`    | attempts allowed per email per window     |
| `Auth:LoginRateLimit:WindowSeconds` | `60`    | window length                             |

The general request rate limit still applies per caller IP.

## Verify

```bash
dotnet test tests/ClinicApi.IntegrationTests --nologo \
  --filter "FullyQualifiedName~AuthApiTests|FullyQualifiedName~AccountSignupApiTests|FullyQualifiedName~PasswordResetApiTests|FullyQualifiedName~SessionRenewalApiTests"
```
