# Staff invitations

Part of [Endpoint behavior notes](README.md).

| Endpoint | How the request is handled |
| --- | --- |
| `GET /v1/staff/invitations` | <ul><li>Requires `staff.manage` (`admin` role).</li><li>Returns pending invitations (`ConsumedAtUtc` and `RevokedAtUtc` both null), newest first, with email, role, created and expiry timestamps. Supports `page`/`pageSize` (default 10, max 100) and returns `items`, `page`, `pageSize`, `total`.</li><li>Expired but unrevoked invitations remain listed so an admin can resend or revoke them.</li></ul> |
| `POST /v1/staff/invitations` | <ul><li>Requires `staff.manage`. Validates email and role (`staff` or `admin`).</li><li>Rejects an email with an existing account (`409 email_taken`) or active pending invitation (`409 invitation_exists`).</li><li>Stores a hashed single-use token expiring after `Auth:InvitationTokenHours` (default 168), writes `staff.invitation_sent` audit, then sends the `staff_invite` email with an `/accept-invite?token=...` link.</li><li>If email delivery fails, the invitation remains pending and the endpoint returns 503 `invitation_email_failed` so resend can retry.</li><li>Returns 201 with the invitation summary.</li></ul> |
| `POST /v1/staff/invitations/{id}/resend` | <ul><li>Requires `staff.manage`. Missing invitation returns 404; consumed or revoked returns 409 `invitation_closed`.</li><li>Conditionally rotates the token hash and expiry, invalidating the previous link, writes `staff.invitation_resent` audit, and sends a fresh email.</li><li>Email failure returns 503 while leaving the rotated invitation pending.</li></ul> |
| `DELETE /v1/staff/invitations/{id}` | <ul><li>Requires `staff.manage`. Missing invitation returns 404; consumed invitation returns 409 `invitation_closed`.</li><li>Sets `RevokedAtUtc` once, writes `staff.invitation_revoked` audit, and returns 204. Repeat revoke is idempotent 204.</li><li>Revoked tokens cannot be accepted.</li></ul> |

Invitation acceptance is documented under [auth and account](auth-account.md) as
`POST /v1/auth/accept-invite`.
