# 32. Staff invitations

- Status: accepted
- Date: 2027-01-02

## Context

ADR 0031 added an `admin` role and `staff.manage` capability but no way to create staff
accounts except the one-time first-admin script. Public signup always creates a patient,
and staff accounts must not be self-assigned. Clinicq needs an admin-initiated path that
works with the existing Mailjet account sender and does not add an external identity
provider.

## Decision

Admins create single-use email invitations for `staff` or `admin` through `/staff/team`
and the `staff.manage` API. Invitations live in a separate `StaffInvitations` table:

- Normalized email, invited role, unique SHA-256 token hash, creating admin, created and
  expiry timestamps, and nullable consumed/revoked timestamps.
- Tokens expire after `Auth:InvitationTokenHours` (default 168 hours / 7 days). Resend
  rotates the hash and expiry, invalidating the old link; revoke sets `RevokedAtUtc`.
- An existing account blocks invite creation; a pending invite blocks public signup and
  Google new-account creation for that email. Invite acceptance creates a verified account
  with the invited role and no patient profile, then redirects to sign in.
- Acceptance is a public `POST /v1/auth/accept-invite` endpoint. Invite management is
  admin-only under `staff.manage`.
- Email failures leave the invitation pending and return 503 so resend can retry. All
  invite actions write audit rows with identifiers and role only, never email or token.

## Alternatives considered

- **Reuse `AccountTokens`.** Rejected: it requires an existing user id and models
  single-account actions, while an invitation precedes the account and carries a role and
  creator.
- **Auto-link an existing patient account.** Rejected: silently upgrading a patient to
  staff/admin blurs identity and data ownership.
- **Long-lived or non-expiring invite links.** Rejected: forwarded email would become a
  permanent privilege grant.
- **Deactivation/offboarding in the same slice.** Deferred; this slice only manages pending
  invitations.

## Consequences

- Positive: staff onboarding is admin-driven and auditable; no public role escalation path;
  existing email sender and capability model are reused.
- Negative: an expired or lost invite requires an admin to resend or recreate; public
  signup for a pending invite email returns the generic `email_taken` message.
- Unresolved: existing staff/admin deactivation and role changes are not covered.

## Use of AI

- Tools/models: OpenCode / DeepSeek V4.1 Flash 1214.
- What AI influenced: proposed schema, endpoint behavior, email flow, web acceptance page,
  tests, and drafted this record.
- Human verification: change plan approved by the owner on 2027-01-02; review and final
  acceptance pending.

## When to revisit

When staff need self-service offboarding or role changes, when invitations must be
bulk-imported, or when a clinic identity provider can replace email invitations.
