# 34. Staff account lifecycle

- Status: accepted
- Date: 2027-01-02

## Context

Invitations created staff and admin accounts, but admins could not see active accounts,
change roles, deactivate leavers, or revoke sessions. Pending invitations alone are not
enough to operate a team.

## Decision

- Add nullable `DeactivatedAtUtc` on `ClinicUser` and keep staff/admin accounts listed by
  `GET /v1/staff/accounts` (patients excluded).
- `PATCH /v1/staff/accounts/{id}` changes role and/or active state in one endpoint;
  `POST /v1/staff/accounts/{id}/revoke-sessions` signs out every session.
- Any change increments `TokenVersion`, so existing JWT and refresh tokens stop working;
  deactivated accounts are rejected by login, refresh and Google sign-in.
- The last active admin cannot be demoted or deactivated (`409 last_admin`).
- Audit rows record `staff.account_updated` and `staff.sessions_revoked`.

## Alternatives considered

- **Delete accounts.** Rejected: loses audit references and history.
- **Separate endpoints for role and active state.** Rejected: one form/action updates the
  account; one conditional PATCH is simpler.
- **Let sessions expire naturally.** Rejected: deactivation and role changes need immediate
  revocation.

## Consequences

- Positive: admins can run a complete staff lifecycle; revoked sessions are immediate.
- Negative: role/deactivation requires a new login after reactivation; last-admin guard
  blocks self-lockout only when one admin remains.
- Unresolved: soft-deleted historical account UI/retention is not separate.

## Use of AI

- Tools/models: OpenCode / DeepSeek V4.1 Flash 1214.
- What AI influenced: proposed lifecycle schema, endpoints, guards, tests and this record.
- Human verification: owner scope approval in chat; review pending.

## When to revisit

When staff need self-service role changes, SCIM deprovisioning, or retained inactive
account history views.
