# 32. Admin role, capabilities, and first-admin bootstrap

- Status: accepted
- Date: 2027-01-02

## Context

Staff accounts currently exist only through seed or manual database work. Signup and
Google authentication always create a `patient`, and the API knows only `patient` and
`staff` roles. Staff invitations need an actor with higher privilege than `staff`, and
policy names tied to one role become misleading once an endpoint admits more than one
role. Clinicq is still a single clinic with a small fixed role set, so a permission
platform would add more moving parts than it removes.

## Decision

Add a third role, `admin`, and authorize endpoints through code-level capabilities:

- Roles are single-valued: `patient`, `staff`, or `admin`.
- Capabilities: `patient.self`, `clinic.operations`, `staff.manage`.
- Role map: `patient` grants `patient.self`; `staff` grants `clinic.operations`;
  `admin` grants `clinic.operations` and `staff.manage`.
- JWTs keep the single `role` claim. The API derives capabilities from the role map and
  checks capability-named policies; the web client treats `staff` and `admin` as
  staff-area users for navigation and guards.
- Staff-area handlers use the same capability check for data scoping, so admin inherits
  staff access, and audit rows record the caller's actual role (`admin`, not `staff`).
- The first admin is created once by the API's `--bootstrap-admin` command
  (`AdminBootstrap` in the Security slice): it reads `ADMIN_DATABASE_URL`, uses the same
  ASP.NET Core Identity `PasswordHasher`, EF Core transaction and `AuditTrail` writer as
  the account endpoints, prompts for email and hidden password, dry-runs by default,
  requires an explicit `--environment` plus `--apply` (and `--confirm-production` for
  production; local apply rejects non-localhost hosts), and inserts a verified `admin`
  with `PatientId = null` plus an `admin.bootstrap_created` system audit row. It refuses
  an email that already has an account.
- Staff invitations and the admin team-management screen are the next slice; this slice
  only defines `staff.manage`.

## Alternatives considered

- **Role checks named after roles (`StaffPolicy` allowing staff and admin).** Rejected
  because the policy name hides which capabilities are granted and requires edits at every
  endpoint when another role appears.
- **Endpoint-level role list (`RequireRole("staff", "admin")`).** Rejected for the same
  reason; easy to miss an endpoint as roles grow.
- **Database permission tables or an external policy engine.** Rejected for a single
  clinic with three roles; code constants and one role map stay reviewable and need no
  migration.
- **Multi-role accounts or admin with a patient profile.** Rejected: separate accounts
  keep the existing single `role` claim and avoid blurring patient data ownership.
- **Startup environment variable that seeds an admin.** Rejected because credentials would
  live in deployment config and the script would run repeatedly on boot.
- **Manual SQL promotion of an existing user.** Rejected: it keeps a patient/staff
  identity, depends on hand-written password hashes, and is not repeatable.

## Consequences

- Positive: admin inherits staff work without duplicating policies; capability names
  describe what endpoints require; first-admin creation is explicit and auditable.
- Negative: all staff-area policy references and handler checks moved to new names; a
  missed handler check could return wrong scoping for admin.
- Unresolved: staff invite acceptance, admin management UI, staff deactivation, and
  multi-clinic scoping are out of scope. Revisit capability granularity when those roles
  or scopes diverge.

## Use of AI

- Tools/models: OpenCode / DeepSeek V4.1 Flash 1214.
- What AI influenced: proposed the capability map and policy naming, updated role checks
  and frontend helpers, wrote the first-admin script and tests, and drafted this record.
- Human verification: change plan approved by the owner on 2027-01-02; code review and
  final acceptance pending.

## When to revisit

When more roles are added, when per-doctor or multi-clinic scoping appears, or when a
capability check needs resource attributes beyond the caller's role.
