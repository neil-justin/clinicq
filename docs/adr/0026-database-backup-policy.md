# 26. Database backup, retention, and encryption policy

- Status: accepted
- Date: 2026-12-27

## Context

PostgreSQL on Neon is the only durable state in the production deployment. Redis holds the slot
cache, version and leases that can be rebuilt, and Render holds no persistent data. The API runs
on one small instance, and the schema is managed by forward-only EF Core migrations.

Neon Free includes instant restore with a 6-hour history window capped at 1 GB of history and one
manual snapshot per project, and no scheduled snapshots. A bad migration, a mistaken delete, or a
Neon project problem outside that window currently has no recovery path. The deployment also has
to stay card-free, so paid Neon plans or an always-on backup host cannot be adopted.

Backups contain patient personal data, so they need encryption before they leave the runner and
a policy that states how long copies live and who can decrypt them.

## Decision

Use two independent backup layers:

1. **Neon instant restore (point-in-time restore)** for short-window recovery inside the 6-hour
   history window, plus an operator-created manual snapshot before a risky schema or data change.
   Both are managed in the Neon Console; the limits and console steps are recorded in
   `docs/runbooks/backups.md`.
2. **Nightly encrypted logical dump** from `.github/workflows/backup.yml`. The workflow runs on a
   schedule and by manual dispatch, and calls `scripts/backup.py`. The script uses the production
   branch's read-only `clinic_reader` connection string, runs `pg_dump --format=custom --no-owner
   --no-privileges --lock-wait-timeout 60s` from the pinned Postgres image, verifies the archive
   with `pg_restore --list`, encrypts it with GPG public-key encryption, writes a manifest with
   the file name, timestamp, SHA-256, sizes, recipient fingerprint, and `pg_dump` version, and
   deletes the plaintext temp file. The workflow uploads the ciphertext and manifest as the
   `database-backup-<run id>` GitHub Actions artifact with `retention-days: 30`.

The backup failure alert is a GitHub issue labelled `backup-failure`: a notify job opens or
updates it when the dump job fails, links the failed run and the runbook, and closes it on the
next successful run. A cancelling run does not page.

Policy:

- **Retention:** Neon instant restore covers the platform 6-hour window, nightly artifacts are
  kept for 30 days, and manual Neon snapshots are retained only while an operator needs one.
  No plaintext dump is retained anywhere.
- **Encryption:** only the GPG-encrypted archive leaves the runner. The public key and recipient
  fingerprint live in GitHub Actions settings; the passphrase-protected private key stays offline
  with the operator and is never stored in the repository, GitHub secrets, or host variables. Key
  rotation replaces both settings, and the old private key is kept until the last artifact
  encrypted to it expires.

## Alternatives considered

- **Neon instant restore only.** Zero extra setup, but the Free window is 6 hours and capped at
  1 GB, and the copy stays inside the same Neon project.
- **Neon paid plan with scheduled backups.** Adds longer history and backup schedules, but needs a
  payment card, which the deployment excludes.
- **Dump onto the Render service disk.** Render's free plan has no persistent disk; files are lost
  on deploy or restart.
- **Store dumps in a Cloudflare R2 bucket.** A free, card-free object store, but it adds another
  account, bucket, and credential to provision and monitor now. GitHub Actions artifacts meet the
  30-day retention need with encrypted files and automatic expiry. Revisit when a copy outside the
  GitHub account is required.
- **Commit dumps to a repository branch or release asset.** Bloats the repository or creates
  copies that do not expire automatically, and makes public exposure of ciphertext easier.
- **Use `age` instead of GPG.** Simpler key handling, but requires installing and pinning another
  tool in CI. GPG is already present on the runners and covers public-key encryption without a new
  dependency.
- **Plain `pg_dump` or symmetric passphrase encryption.** Plain dumps would put patient data in
  artifact storage; a shared passphrase is harder to rotate than a key pair and has to be handed
  to every reader.

## Consequences

- Positive: recovery from a mistake within 6 hours uses Neon instant restore; a longer-lived copy
  of the database survives a Neon project problem for 30 days; only encrypted backups are stored;
  a missed dump opens a repo issue; the dump runs with the read-only database login and is
  verified before upload.
- Negative: the free path keeps only 30 days of logical backups; the dump job uses Neon compute
  and GitHub artifact storage daily; a restore is a manual operator step today; GitHub Actions
  artifacts live in the same GitHub account as the repository.
- Unresolved: no restore drill with measured recovery time or recovery point yet; no automated
  dead-man alert if the scheduled workflow is disabled or stops triggering; the staging branch is
  not part of the nightly dump.

## Use of AI

- Tools/models: Command Code AI coding assistant.
- What AI influenced: drafted `scripts/backup.py`, the backup workflow and issue alert, tests,
  runbook, and this record.
- Human verification: pending maintainer review before merge.

## When to revisit

Revisit when real patient data or a compliance requirement needs longer retention, when measured
restore time or recovery point from an actual restore makes the 30-day daily dump insufficient,
when a copy outside the GitHub account is required, when artifact storage or Neon compute becomes
a constraint, or when more than one operator needs to decrypt backups.
