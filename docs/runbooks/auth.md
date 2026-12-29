# Auth, account lifecycle, sessions, revocation, and login throttling

Use this when setting up account email, or when a token needs to be invalidated or a login flood is reported.

## Quick setup (local)

Follow these steps in order. Use Resend's HTTP API in local, staging and production so every environment follows the same path. Render free web services block outbound SMTP ports 25, 465 and 587, while HTTPS port 443 is allowed.

1. **Generate the signing key.** Run `openssl rand -base64 48` and copy the output.
2. **Create `.env.local`.** Run `cp .env.example .env.local` in the repo root and fill it in.
3. **Fill the auth values.**
   - `AUTH_SIGNING_KEY`: the value from step 1.
   - `AUTH_PUBLIC_BASE_URL`: the web address that will handle the verify and reset pages. Locally use `http://localhost:4200`.
4. **Create a Resend API key.**
   - Sign up at `https://resend.com` with the address that will receive test mail.
   - Create an API key with sending permission.
   - Before verifying a custom domain, Resend's test sender `onboarding@resend.dev` can deliver only to your own Resend account address. That is enough for staging and production acceptance. A verified domain lets you send from your own address and supplies the SPF, DKIM and DMARC records.
5. **Set the email values in `.env.local`:**
   ```text
   NOTIFICATIONS_EMAIL_PROVIDER=resend
   NOTIFICATIONS_EMAIL_RESEND_API_KEY=re_xxxxxxxxx
   NOTIFICATIONS_EMAIL_RESEND_API_URL=https://api.resend.com/
   NOTIFICATIONS_EMAIL_FROM_ADDRESS=onboarding@resend.dev
   NOTIFICATIONS_EMAIL_FROM_NAME=Clinic
   ```
   If the provider is empty and the SMTP host is empty, the app uses `LogNotificationSender`: it logs only that a notification was queued, sends no email, and never logs the token or link.
6. **Start the local stack.** Run `docker compose --env-file .env.local up --build` from the repo root. The API applies pending migrations at startup when `Database:MigrateOnStartup` is true (the default).
7. **Walk the live flow with curl.**
   - Signup: `curl -i -X POST "$BASE/v1/auth/signup" -H "Content-Type: application/json" -d '{"name":"Test Patient","email":"you@example.com","password":"correct horse battery staple"}'` returns `202` and sends the verification email.
   - Open the email and copy the `token` query value from the `/verify-email?token=...` link. The link currently opens the future web client route, so the browser refuses `localhost:4200` until that client exists; use the token with `curl` below instead.
   - Verify: `curl -i -X POST "$BASE/v1/auth/verify-email" -H "Content-Type: application/json" -d '{"token":"<token>"}'` returns `204`.
   - Login: `curl -i -X POST "$BASE/v1/auth/token" -H "Content-Type: application/json" -d '{"email":"you@example.com","password":"correct horse battery staple"}'` returns `200` with a token. Logging in before verification returns `403 email_not_verified`.
   - Reset: `curl -i -X POST "$BASE/v1/auth/forgot-password" -H "Content-Type: application/json" -d '{"email":"you@example.com"}'` returns `202` and sends the reset email. Copy its `/reset-password?token=...` value, then `POST /v1/auth/reset-password` with `{"token":"<token>","newPassword":"a brand new correct horse phrase"}` returns `204`. The old password and old tokens stop working.
8. **For Render staging and production.** Add these environment variables in each Render dashboard (the blueprint marks the secret ones `sync: false`):
   ```text
   Auth__PublicBaseUrl=https://<api-or-web-origin>
   Notifications__Email__Provider=resend
   Notifications__Email__ResendApiKey=<Resend API key>
   Notifications__Email__ResendApiUrl=https://api.resend.com/
   Notifications__Email__FromAddress=onboarding@resend.dev
   Notifications__Email__FromName=Clinic
   ```
   Do not use Gmail SMTP on Render free: outbound SMTP ports are blocked. Then send a real signup and confirm the email arrives.

| Variable                             | Where it comes from                                                                            |
| ------------------------------------ | ---------------------------------------------------------------------------------------------- |
| `AUTH_SIGNING_KEY`                   | Generate yourself with `openssl rand -base64 48`; keep it secret.                              |
| `AUTH_PUBLIC_BASE_URL`               | Your web origin; local default `http://localhost:4200`.                                        |
| `NOTIFICATIONS_EMAIL_PROVIDER`       | `resend` for the HTTP API; leave empty with no SMTP host for log-only mode.                    |
| `NOTIFICATIONS_EMAIL_RESEND_API_KEY` | Resend dashboard → API Keys; secret.                                                           |
| `NOTIFICATIONS_EMAIL_RESEND_API_URL` | `https://api.resend.com/` by default.                                                          |
| `NOTIFICATIONS_EMAIL_FROM_ADDRESS`   | `onboarding@resend.dev` before domain verification, then a verified domain sender.             |
| `NOTIFICATIONS_EMAIL_FROM_NAME`      | Display name on the From line, default `Clinic`.                                               |
| `NOTIFICATIONS_EMAIL_HOST` etc.      | Optional SMTP fallback for local or paid hosts; Render free blocks SMTP ports 25, 465 and 587. |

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
  (login/session/logout) and `m16l8` (renewal/rotation). Android stores its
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

`INotificationSender` selects the transport at startup:

- `Notifications:Email:Provider=resend` uses `ResendNotificationSender`, an HTTPS `POST` to `https://api.resend.com/emails` on port 443. This works on local Docker and Render free.
- An empty provider with a non-empty `Notifications:Email:Host` uses `SmtpNotificationSender` for local or paid hosts that allow SMTP ports.
- Otherwise `LogNotificationSender` logs only a generic message; it never logs the address, name, token, or link.

Resend settings:

```text
Notifications:Email:Provider=resend
Notifications:Email:ResendApiUrl=https://api.resend.com/
Notifications:Email:ResendApiKey=<secret>
Notifications:Email:FromAddress=onboarding@resend.dev
Notifications:Email:FromName=Clinic
```

Until you verify a domain in Resend, `onboarding@resend.dev` delivers only to your own Resend account address. To send from your own domain and authenticate it:

- **SPF:** publish the provider's TXT record for the domain (for example `v=spf1 include:<provider-spf> -all`), with exactly one SPF TXT record per domain.
- **DKIM:** add the provider's CNAME or TXT selector records and verify the signature shows `dkim=pass` on a delivered message.
- **DMARC:** publish `_dmarc.<your-domain>` TXT starting at `v=DMARC1; p=quarantine; rua=mailto:<postmaster>` and move to `p=reject` after alignment passes.

A live signup, verification, reset and login is the acceptance check after the provider and DNS are ready. The local and CI path can use the log sender or a capturing fake sender, so a green suite does not prove DNS authentication.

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
