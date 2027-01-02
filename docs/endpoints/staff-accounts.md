# Staff accounts

Part of [Endpoint behavior notes](README.md).

| Endpoint | How the request is handled |
| --- | --- |
| `GET /v1/staff/accounts` | <ul><li>Requires `staff.manage` (`admin` role).</li><li>Lists staff and admin accounts with email, role, `deactivatedAtUtc` and `isCurrentUser`, active accounts first then by email; patients excluded. Supports `page`/`pageSize` (default 10, max 100) and returns `items`, `page`, `pageSize`, `total`.</li></ul> |
| `PATCH /v1/staff/accounts/{id}` | <ul><li>Requires `staff.manage`. Body carries `role` and/or `active`.</li><li>Rejects non-staff targets with 404; validates role as `staff` or `admin`.</li><li>Refuses to demote or deactivate the last active admin with 409 `last_admin`, and refuses an admin changing their own role or active state with 409 `self_account_change`.</li><li>Changing role or active state updates `DeactivatedAtUtc` and increments `TokenVersion` to revoke existing sessions, writes `staff.account_updated` audit, and returns the account.</li></ul> |
| `POST /v1/staff/accounts/{id}/revoke-sessions` | <ul><li>Requires `staff.manage`; missing staff/admin returns 404.</li><li>Increments `TokenVersion` so existing access and refresh tokens stop working; writes `staff.sessions_revoked` audit; returns 204.</li></ul> |

Deactivated accounts cannot sign in (`403 account_deactivated`) or refresh sessions, and
Google sign-in refuses them. Staff console list endpoints enrich rows with patient and
doctor names plus slot context; see the OpenAPI schemas for the added fields.
