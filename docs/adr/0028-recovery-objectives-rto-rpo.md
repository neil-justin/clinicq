# 28. Recovery objectives from a live restore

- Status: accepted
- Date: 2026-12-28

## Context

ADR 0026 added a nightly encrypted dump and ADR 0027 added a tested restore script, a monthly drill
reminder, and a runbook table. Both records left recovery time and recovery point unmeasured: the
automated tests prove the restore works against a local Postgres container, but they do not turn
a live branch restore into numbers an operator can compare with a target. Without targets, a
restore that takes too long or restores a stale artifact is only discovered during an incident.

The production path stays on Neon Free and GitHub Actions artifacts with no paid backup tier.
The nightly artifact is the recovery point outside Neon's 6-hour instant-restore window, and the
restore is manual because the GPG private key stays offline with the operator.

## Decision

Define and measure two objectives on the monthly live restore drill:

- **RPO ≤ 24 hours** for the nightly artifact: the scheduled backup runs daily at 18:43 UTC, so
  the worst-case backup age is one day. The measured value is the restore start time minus the
  manifest `createdAtUtc`. Inside Neon's 6-hour history window, instant restore remains the
  near-zero-RPO option.
- **RTO ≤ 30 minutes** end-to-end on the manual free-tier path: start the stopwatch before the
  first recovery action, whether that is creating the branch or downloading the artifact; stop it
  after the reader count or staging smoke check succeeds. The 30-minute target includes the manual
  branch, artifact download, grants, and smoke steps, not only the restore command.

`scripts/restore.py` reports the script's own `RTO` (monotonic time from reading the manifest
through decryption, restore, and verification) and `RPO` (backup age at restore start, rounded up
to the next whole second) in its result and CLI output. Small clock skew up to 300 seconds treats
the backup age as zero; a manifest timestamp more than 300 seconds in the future is rejected. The
runbook records the script RTO next to the end-to-end stopwatch time and records a drill over
either target as failed. A drill that fails verification is also recorded as failed and triggers
a revisit of the target or procedure.

## Alternatives considered

- **Call the script's restore duration the RTO.** Simpler to collect, but it hides artifact
  download, branch creation, role grants, and smoke checks that dominate incident recovery time.
- **Use only Neon instant restore as the recovery plan.** It gives a near-zero RPO inside 6 hours
  but cannot recover a bad delete or migration older than that window, so the nightly artifact
  still needs its own objective.
- **Adopt a paid Neon plan for longer history and scheduled snapshots.** Removes some manual
  work, but the deployment is deliberately card-free.
- **Automate the restore in CI to measure continuously.** CI would need the offline private key
  and a Neon branch credential, breaking the encryption boundary from ADR 0026.

## Consequences

- Positive: restore output now carries measured RTO/RPO values; the monthly drill has explicit
  pass/fail targets; the next incident has an honest recovery budget instead of an untested
  assumption.
- Negative: the end-to-end RTO depends on operator timing and manual Neon steps; the 30-minute
  target is only proven after a real live drill is recorded; the 24-hour RPO reflects the daily
  schedule and data written after the last artifact is lost.
- Unresolved: no live Neon branch drill result has been recorded yet. The automated tests prove
  the measurement and restore behavior against the local container only; the first recorded live
  drill must fill the row in `docs/runbooks/backups.md` and confirm or revisit the targets.

## Use of AI

- Tools/models: OpenCode / DeepSeek V4.1 Flash.
- What AI influenced: drafted the timing fields in `scripts/restore.py`, tests, runbook updates,
  and this record.
- Human verification: pending maintainer review and the first live branch drill.

## When to revisit

Revisit when a recorded live drill misses either target, when the database grows enough that the
script restore time approaches the budget, when a schedule change alters the maximum backup age,
when compliance requires a tighter RPO or evidence of continuous restore verification, or when a
paid plan or automated restore becomes available.
