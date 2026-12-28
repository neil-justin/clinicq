# Auth, account lifecycle, revocation, and login throttling

Use this when setting up account email, or when a token needs to be invalidated or a login flood is reported.

## Quick setup (local)

Follow these steps in order. You need one generated key; every other email value comes from your SMTP provider.

1. **Generate the signing key.** Run `openssl rand -base64 48` and copy the output.
2. **Create `.env.local`.** Run `cp .env.example .env.local` in the repo root and fill it in.
3. **Fill the auth values.**
   - `AUTH_SIGNING_KEY`: the value from step 1.
   - `AUTH_PUBLIC_BASE_URL`: the web address that will handle the verify and reset pages. Locally use `http://localhost:4200`.
4. **Choose email delivery.**
   - **Quick personal test (Gmail):** in Google Account open **Security & sign-in → 2-Step Verification** and turn it on. Then find **App passwords** in that page's settings or search "App passwords" in the account search bar (direct link: `https://myaccount.google.com/apppasswords`) and create a 16-character password. Set host `smtp.gmail.com`, port `587`, username your Gmail address, password the App Password, and from address the same Gmail address. Gmail provides SPF/DKIM for its own domain, so this does not test your own domain's records.
   - **Full domain check:** create an SMTP sender in an email provider for a domain you own. Its SMTP page gives host, port, username, password and a verified sender address. Its domain authentication page gives the exact SPF, DKIM and DMARC DNS records to add at your DNS provider.
   - If `NOTIFICATIONS_EMAIL_HOST` is empty, the app logs notification metadata only: no email arrives, and the link token is not logged, so signup and reset cannot finish.
5. **Start the local stack.** Run `docker compose --env-file .env.local up --build` from the repo root. The API applies pending migrations at startup when `Database:MigrateOnStartup` is true (the default).
6. **Walk the live flow with curl.**
   - Signup: `curl -i -X POST "$BASE/v1/auth/signup" -H "Content-Type: application/json" -d '{"name":"Test Patient","email":"you@example.com","password":"correct horse battery staple"}'` returns `202` and sends the verification email.
   - Open the email and copy the `token` query value from the `/verify-email?token=...` link. The link currently opens the future web client route, so the browser refuses `localhost:4200` until that client exists; use the token with `curl` below instead.
   - Verify: `curl -i -X POST "$BASE/v1/auth/verify-email" -H "Content-Type: application/json" -d '{"token":"<token>"}'` returns `204`.
   - Login: `curl -i -X POST "$BASE/v1/auth/token" -H "Content-Type: application/json" -d '{"email":"you@example.com","password":"correct horse battery staple"}'` returns `200` with a token. Logging in before verification returns `403 email_not_verified`.
   - Reset: `curl -i -X POST "$BASE/v1/auth/forgot-password" -H "Content-Type: application/json" -d '{"email":"you@example.com"}'` returns `202` and sends the reset email. Copy its `/reset-password?token=...` value, then `POST /v1/auth/reset-password` with `{"token":"<token>","newPassword":"a brand new correct horse phrase"}` returns `204`. The old password and old tokens stop working.
7. **For Render.** Add these environment variables in the Render dashboard (the blueprint marks them secret/sync false): `Auth__PublicBaseUrl`, `Notifications__Email__Host`, `Notifications__Email__Port`, `Notifications__Email__Username`, `Notifications__Email__Password`, `Notifications__Email__FromAddress`. Then send a real signup and confirm the email arrives and passes SPF, DKIM and DMARC.

| Variable | Where it comes from |
| --- | --- |
| `AUTH_SIGNING_KEY` | Generate yourself with `openssl rand -base64 48`; keep it secret. |
| `AUTH_PUBLIC_BASE_URL` | Your web origin; local default `http://localhost:4200`. |
| `NOTIFICATIONS_EMAIL_HOST` | SMTP host on your provider's SMTP settings page. |
| `NOTIFICATIONS_EMAIL_PORT` | Same page; use `587` for STARTTLS. |
| `NOTIFICATIONS_EMAIL_USERNAME` | SMTP username shown there. |
| `NOTIFICATIONS_EMAIL_PASSWORD` | SMTP password or API key created there; Gmail uses an App Password. |
| `NOTIFICATIONS_EMAIL_FROM_ADDRESS` | A verified sender address from the provider, on your domain for full SPF/DKIM/DMARC checks. |

## Tokens

- Login: `POST /v1/auth/token` with `{ "email", "password" }`. The response carries a
  short-lived HMAC bearer token (`Auth:TokenLifetimeMinutes`, default 60 minutes).
- Login tokens include a `ver` claim equal to `Users.TokenVersion`. On every validated
  token the API reads the user's current version; a mismatch returns `401` with
  `unauthenticated`.
- Tokens issued before versioning existed have no `ver` claim and stay valid until they
  expire.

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

| Setting | Default | Effect |
| --- | --- | --- |
| `Auth:PublicBaseUrl` | `http://localhost:4200` | base URL used in verification and reset links |
| `Auth:VerificationTokenHours` | `24` | verification link lifetime |
| `Auth:VerificationRateLimit:Enabled` | `true` | per-email resend limit switch |
| `Auth:VerificationRateLimit:PermitLimit` | `5` | resend emails allowed per window |
| `Auth:VerificationRateLimit:WindowSeconds` | `900` | resend window length |
| `Auth:PasswordResetRateLimit:PermitLimit` | `5` | reset emails allowed per email per window |
| `Auth:PasswordResetRateLimit:WindowSeconds` | `900` | reset email window length |

### Email delivery, SPF, DKIM and DMARC

`INotificationSender` selects the transport at startup. When `Notifications:Email:Host` is
empty the development `LogNotificationSender` is used: it logs only the purpose and user id,
never the address, name, token, or link. Set `Notifications:Email:Host` to a real SMTP relay
and provide its port, TLS flag, username, password, and a verified `FromAddress` to send
mail. The sender never logs the recipient, subject, or body.

```text
Notifications:Email:Host=smtp.<provider>
Notifications:Email:Port=587
Notifications:Email:EnableSsl=true
Notifications:Email:Username=<relay-user>
Notifications:Email:Password=<relay-password>
Notifications:Email:FromAddress=no-reply@<your-domain>
Notifications:Email:FromName=Clinic
```

Before sending live mail, authenticate the sending domain with the provider:

- **SPF:** publish the provider's TXT record for the domain (for example
  `v=spf1 include:<provider-spf> -all`), with exactly one SPF TXT record per domain.
- **DKIM:** add the provider's CNAME or TXT selector records and verify the signature shows
  `dkim=pass` on a delivered message.
- **DMARC:** publish `_dmarc.<your-domain>` TXT starting at
  `v=DMARC1; p=quarantine; rua=mailto:<postmaster>` and move to `p=reject` after alignment
  passes.

A live signup, verification, reset and login is the acceptance check after those records
propagate. The local and CI path uses the log sender or a capturing fake sender, so a green
suite does not prove DNS authentication.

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
hash, increments `Users.TokenVersion`, and consumes any other pending reset tokens for the
user. Replay, expiry, or a token of another purpose returns `400 invalid_reset_token`.
Incrementing the token version makes access tokens issued before the reset return `401`.
The reset writes an `auth.password_reset` audit row without the password or token. Reset
tokens are deleted when the patient erasure path deletes the user row.

## Revoke

A signed-in user can invalidate all of their tokens immediately:

```bash
curl -i -X POST "$BASE_URL/v1/auth/revoke" -H "Authorization: Bearer $TOKEN"
```

Expected: `204 No Content`; the token and any earlier tokens for that user return `401`.
Logging in again issues a token with the incremented version.

To revoke from SQL during an incident, increment `"TokenVersion"` for the user row. There
is no unaudited admin endpoint for revoking another account.

## Brute-force throttle

`POST /v1/auth/token` counts attempts per normalized email in a fixed window through the
shared Redis limiter, falling back to an in-process window when Redis is unavailable.
Above the limit the endpoint returns `429` with `Retry-After` and problem code
`login_rate_limited`, even when the password is correct.

| Setting | Default | Effect |
| --- | --- | --- |
| `Auth:LoginRateLimit:Enabled` | `true` | turn the per-email login window on or off |
| `Auth:LoginRateLimit:PermitLimit` | `10` | attempts allowed per email per window |
| `Auth:LoginRateLimit:WindowSeconds` | `60` | window length |

The general request rate limit still applies per caller IP.

## Verify

```bash
dotnet test tests/ClinicApi.IntegrationTests --nologo \
  --filter "FullyQualifiedName~AuthApiTests|FullyQualifiedName~AccountSignupApiTests|FullyQualifiedName~PasswordResetApiTests"
```
