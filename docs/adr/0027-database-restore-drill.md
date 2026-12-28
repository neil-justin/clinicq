# 27. Database restore, verification, and drill cadence

- Status: accepted
- Date: 2026-12-27

## Context

ADR 0026 added Neon instant restore, operator snapshots, and a nightly encrypted `pg_dump`
artifact. It left restore as a manual operator procedure: nothing in the repository decrypted an
artifact, loaded it into a target database, or checked that the result was usable, and no
recurring restore check was scheduled. The backup policy keeps the passphrase-protected GPG
private key offline, so a workflow cannot decrypt the artifact unattended without breaking that
boundary.

Neon branches give the free path a disposable target: a branch can be created from `production`,
restored into, inspected, and deleted without changing the production branch. The API still needs
the schema, EF migration history, the `vector` extension, and the append-only `AuditLogs` trigger
after a restore, and the read-only `clinic_reader` grants are not part of the dump because backup
uses `--no-owner --no-privileges`.

## Decision

Add `scripts/restore.py` as the single restore procedure. Given a backup directory holding
`manifest.json` and its encrypted dump, and a target connection string from
`RESTORE_DATABASE_URL`, the script:

- validates the manifest file name stays inside the backup directory, checks the ciphertext
  SHA-256 against the manifest, decrypts into a private temporary directory, checks the decrypted
  size against `dumpBytes`, and deletes the plaintext when the restore ends;
- verifies the archive with `pg_restore --list` before touching the target;
- when `--replace-existing` is passed, drops and recreates the target `public` schema so a bad
  migration's extra tables or columns do not survive; without the flag, restore only works against
  an empty target database;
- runs `pg_restore --no-owner --no-privileges --exit-on-error --single-transaction`;
- runs a verification query and fails unless EF migration history and public tables exist, the
  `vector` extension is present, and the `AuditLogs_append_only` trigger exists.

Restores target a temporary Neon branch, never `production`. After the restore, the operator
recreates the read-only grants with `infra/postgres/reader-role.sql`, checks the reader can read,
and may temporarily point the staging Render service at the branch for a smoke check before
deleting the branch. The procedure is recorded in `docs/runbooks/backups.md`.

`tests/python/test_restore.py` proves the script with fake tools for manifest, checksum, key,
archive, restore, reset, and verification failures, and with a pinned
`pgvector/pgvector:pg19` container for an empty-database restore, a restore after a bad delete, and
a restore after a bad migration that added extra objects and removed the audit table and a
migration history row.

The restore cadence is monthly. `.github/workflows/restore.yml` opens a GitHub issue labelled
`restore-drill` on the first day of the month at 02:17 UTC when no open reminder exists; the issue
links the runbook procedure. The operator performs the live branch drill, records the artifact,
counts, and result in the backup runbook table, deletes the branch, and closes the issue. The
workflow only reminds; it does not decrypt or restore, because the private key stays offline.

## Alternatives considered

- **Document manual `gpg` and `pg_restore` commands only.** No code to maintain, but the steps
  differ between operators, skip verification, and have no automated bad-delete or bad-migration
  check.
- **Store the backup private key in GitHub Actions and restore on a schedule.** Removes the manual
  step but puts a key that decrypts every patient-data backup in CI, breaking the encryption
  policy from ADR 0026. A reminder issue with an operator-held key keeps the blast radius smaller.
- **Restore directly over `production`.** Faster during an incident, but a wrong artifact or a
  partial failure would overwrite the only live copy. A branch first gives a disposable target to
  verify; the operator can then decide how to recover production.
- **Use `pg_restore --clean` without resetting the schema.** Standard for restoring into a
  populated database, but it only drops objects present in the archive, so a bad migration's extra
  tables remain. Dropping and recreating `public` makes `--replace-existing` return the exact
  archived schema.
- **Run the restore automatically from CI.** Would need the offline private key and a Neon branch
  credential in GitHub. The runbook manual branch restore plus the monthly reminder keeps both
  secrets out of CI.
- **Neon instant restore only.** Covers 6 hours within the Free window; it does not test that the
  30-day nightly artifact is decryptable and restorable.

## Consequences

- Positive: restore is one committed, tested script; checksum, archive, schema, migration history,
  extension, and audit trigger are checked automatically; bad delete and bad migration recovery
  are covered by automated tests; the monthly reminder gives the cadence a visible carrier.
- Negative: the live Neon branch drill still needs the operator and the offline private key;
  `--replace-existing` is destructive and drops the reader grants until `reader-role.sql` is run
  again; verification checks structure and counts, not a row-by-row comparison with production;
  the reminder depends on the scheduled workflow being enabled.
- Unresolved: no live branch drill result or measured recovery time and recovery point yet; no
  automated end-to-end API check against a restored branch; no dead-man alert if the reminder
  workflow is disabled.

## Use of AI

- Tools/models: Command Code AI coding assistant.
- What AI influenced: drafted `scripts/restore.py`, the restore tests, the reminder workflow,
  runbook updates, and this record.
- Human verification: pending maintainer review before merge.

## When to revisit

Revisit when a live restore drill or measured recovery time and recovery point shows the monthly
artifact is not sufficient, when a secrets manager or separate restore identity can hold restore
credentials without expanding the backup key's exposure, when Neon branch limits change, or when a
compliance requirement needs automated proof of a scheduled restore.
