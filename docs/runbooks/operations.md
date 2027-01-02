# Operating the deployed API

Use this when the live or staging API misbehaves, before rolling back, or when a runbook step
needs to be checked from a shell. Alert-specific procedures live in
[clinic-api.md](clinic-api.md); the per-feature runbooks are indexed below.

## What runs where

| Piece | Where | Notes |
| --- | --- | --- |
| API | Render service `clinic-booking-api` (production) and `clinic-booking-api-staging` | Free plan, image from GHCR `ghcr.io/neil-justin/clinic-booking:<sha>`, health check `/health/ready` |
| Web and BFF | Cloudflare Worker `web` (production, `https://web.clinicq.workers.dev`) and `web-staging` (staging, `https://web-staging.clinicq.workers.dev`) | Angular app plus same-origin BFF; `.github/workflows/web.yml` deploys staging on merge to `main`; production promotion runs through `.github/workflows/promote.yml` |
| Database | Neon project `clinic-booking-db`, branches `production` and `staging` | Owner and read-only `clinic_reader` logins; connection strings live in Render env vars |
| Backups | Neon instant restore and snapshots; GitHub Actions `backup.yml` and `restore.yml` | Neon Free keeps a 6-hour history window and one manual snapshot; daily encrypted `pg_dump` artifacts are kept 30 days; failures open a `backup-failure` issue; `restore.yml` opens a monthly `restore-drill` reminder issue; `scripts/restore.py` restores and verifies an artifact into a branch |
| Cache, limits | Redis URL in `ConnectionStrings__Redis` | Slot-search cache, version, rate and concurrency leases; a missing Redis degrades to per-replica memory |
| Edge | Cloudflare Workers `clinicq-api-edge` (production) and `clinicq-api-edge-staging` (staging) | Caches public `GET`/`HEAD /v1/slots` for 5 seconds; everything else is `no-store` |
| Observability | Grafana Cloud folder `clinic-booking` | Dashboard `clinic-booking-api`, alert rules in `observability/alerts.json`, external check `clinic-booking-api-uptime`, local stack in `observability/selfhosted/` |
| Delivery and drills | GitHub Actions | `deploy.yml` builds the image and deploys staging on merge to `main`; `promote.yml` promotes the `all`, `api` or `web` component from its staging-verified commit to production on manual dispatch, waiting for the API version, running post-deploy smoke, and redeploying the previous image when smoke fails; `web.yml` deploys the staging Worker on merge; `rollback.yml` redeploys an earlier tag to `production` or `staging` and waits for `/health/ready`; `nightly.yml` runs e2e, soak/spike load, mutation report, scans and a Terraform drift plan, files a `nightly-failure` issue when any job fails, and closes it on the next passing run; `backup.yml` dumps, verifies and encrypts the production database and files a `backup-failure` issue when the backup fails; `restore.yml` opens a monthly `restore-drill` reminder issue; controlled failure drills run on demand using [chaos-calendar.md](chaos-calendar.md); `observability.yml` applies Grafana config from the observability files on `main` |

Service names, hosts, and placeholders are already in the repo. Keep secrets out of the repo;
read them from Render, GitHub secrets, or `.env.local` for Compose.

## First response

1. Pick the environment. Reproduce on staging first when the path allows it.
2. Check liveness and readiness with the scripted runbook step:

   ```bash
   python3 scripts/ops.py health --base-url https://clinic-booking-api-q5yu.onrender.com
   ```

   Expected: `live: 200 ok`, `ready: 200 ready`, and `database: healthy`. A non-zero exit prints
   the dependency, breaker, detail, and pool lines that failed. Optional Redis being `degraded`
   does not fail readiness.
3. Check the public read path with `slots` or both checks with `smoke`:

   ```bash
   python3 scripts/ops.py smoke --base-url https://clinic-booking-api-q5yu.onrender.com
   ```

   `slots` uses tomorrow in `Asia/Manila`; pass `--date yyyy-MM-dd` when the day matters.
4. Find the alert in the table below and follow its runbook section. Open one failing trace by
   its `TraceId` in Grafana Explore; logs use `service_name="clinic-booking-api"`.
5. If the latest deploy caused the failure, check the `Promote production` run log first:
   `promote.yml` runs post-deploy smoke and redeploys the previous image automatically when
   smoke fails. To roll back to a previous 40-character commit tag
   manually:

   ```bash
   gh workflow run rollback.yml -f image_tag=<previous-sha> -f environment=production
   ```

   The workflow checks that the SHA exists in GHCR, calls the environment's Render deploy
   hook, and waits until `/health/ready` reports the rolled-back `version`. Confirm the
   smoke check passes before closing the incident. `environment` defaults to `production`;
   use `staging` only for the rehearsal below.
6. Record the start, end, cause, action, and error-budget spend in the incident record. For a
   credential leak, suspicious agent action, or personal-data issue, follow
   [../checklists/incident.md](../checklists/incident.md) as well. Do not copy tokens, patient
   details, or outbox payloads into the record.

## Alert to runbook

| Alert uid | Runbook section | Check first |
| --- | --- | --- |
| `clinic-api-availability-fast-burn` | [clinic-api.md#clinicq-api-availability-fast-burn](clinic-api.md#clinicq-api-availability-fast-burn) | Failing route and trace, then latest deploy |
| `clinic-api-availability-slow-burn` | [clinic-api.md#clinicq-api-availability-slow-burn](clinic-api.md#clinicq-api-availability-slow-burn) | Whether the same route is failing over time; freeze risky deploys |
| `clinic-api-slot-search-latency-burn` | [clinic-api.md#clinicq-api-slot-search-latency-burn](clinic-api.md#clinicq-api-slot-search-latency-burn) | Cold start, Postgres child spans, query plan |
| `clinic-api-external-uptime` | [clinic-api.md#clinicq-api-external-uptime-failure](clinic-api.md#clinicq-api-external-uptime-failure) | Render sleep or deploy state, then `scripts/ops.py health` |
| `clinic-api-outbox-lag` | [clinic-api.md#clinicq-api-waitlist-outbox-lag](clinic-api.md#clinicq-api-waitlist-outbox-lag) | Worker logs, pending rows, dead letters, replay |
| `clinic-api-payment-reconciliation-drift` | [clinic-api.md#clinicq-api-payment-reconciliation-drift](clinic-api.md#clinicq-api-payment-reconciliation-drift) | Drift audit, webhook dead letters, replay |
| `clinic-api-payment-confirmation-lag` | [clinic-api.md#clinicq-api-payment-confirmation-lag](clinic-api.md#clinicq-api-payment-confirmation-lag) | Sweep worker logs, provider breaker, pending leases, provider state |
| `clinic-api-cancel-refund-lag` | [clinic-api.md#clinicq-api-payment-cancellation-refund-lag](clinic-api.md#clinicq-api-payment-cancellation-refund-lag) | Cancellation worker logs, refund leases, dead letters, replay |
| `backup-failure` issue | [backups.md#database-backup-failed](backups.md#database-backup-failed) | Failed backup run, secret or recipient key, Neon status |
| `restore-drill` issue | [backups.md#monthly-restore-drill](backups.md#monthly-restore-drill) | Monthly restore drill due; restore the latest artifact into a branch and record RTO/RPO and the result |
| Security or AI incident | [clinic-api.md#security-or-ai-incident](clinic-api.md#security-or-ai-incident) | Stop the tool, preserve evidence, rotate credentials |

## Deploy production

Production never deploys on merge. After staging is live and verified, run one manual workflow:

```bash
gh workflow run promote.yml
# or one component:
gh workflow run promote.yml -f component=api
gh workflow run promote.yml -f component=web
```

There is no SHA input. `promote.yml` resolves each selected component's staging-verified
commit: the API job reads the version staging `/health/ready` reports, requires it on `main`
and in GHCR, redeploys it on Render, then verifies smoke and rolls back on failure; the web job
takes the last successful `Web` push run on `main` (the commit its staging job deployed),
requires it on `main`, then builds and deploys the production Worker. Both still pause at the
`production` GitHub environment approval if reviewers are configured. Keep Render and
Cloudflare branch auto-deploy off for production services so only these workflows can move
production.

To roll back the web Worker, revert the bad commit on `main`, wait for the staging `Web`
deploy, then run `gh workflow run promote.yml -f component=web`. `rollback.yml` only redeploys
an API image and does not cover the web Worker. Do not run `rollback.yml` while a promotion is
in progress; they do not share a concurrency group.

## Rollback drill

Rehearse quarterly, and before changing the deploy or rollback workflow. Run on staging,
never production; the same workflow path backs production rollback. The API promotion job in
`promote.yml` needs `PRODUCTION_URL` and `STAGING_URL` as repository or production environment
variables; `rollback.yml` needs `STAGING_URL` or `PRODUCTION_URL` and the
`RENDER_DEPLOY_HOOK` environment secret for the selected environment.

1. Record staging's current version and pick an earlier known-good 40-character SHA from a
   successful CI run:

   ```bash
   python3 scripts/ops.py health --base-url "$STAGING_URL"
   ```

2. Trigger a staging rollback and watch it:

   ```bash
   gh workflow run rollback.yml -f image_tag=<previous-sha> -f environment=staging
   gh run watch
   ```

3. The run must pass, including "Wait until the rolled-back version serves". Confirm the
   smoke check:

   ```bash
   python3 scripts/ops.py smoke --base-url "$STAGING_URL"
   ```

4. Restore staging to the version recorded in step 1 with the same command and confirm
   `/health/ready` reports that version.
5. Run the local rollback-path test and record both results below:

   ```bash
   python3 -m unittest tests.python.test_deploy_check -v
   ```

Stop and fix the workflow or environment if the run ends without the target version ready,
smoke fails, or restoring staging fails. Do not rely on production auto-rollback until the
staging rehearsal passes.

| Date (UTC) | Run | Result | Record |
| --- | --- | --- | --- |
| 2026-12-25 | Local rollback-path tests | Passed: 8 tests; failed smoke redeploys the previous image and still fails the run | `python3 -m unittest tests.python.test_deploy_check -v` |
| 2026-12-25 | Staging rollback rehearsal | Passed: rollback to `eeda8af` reported ready and smoke passed; restore to `619014b` reported ready | `rollback.yml` with `environment=staging`: `619014b -> eeda8af -> 619014b`; runs 51853073295 and 51853234788 |

Next drill due: 2027-03-25.

## Feature runbooks

| When you need to | Runbook |
| --- | --- |
| Explain `/health/live` vs `/health/ready`, routing, breakers, or pool saturation | [health.md](health.md) |
| Rotate a database password, reader login, or signing key | [secret-rotation.md](secret-rotation.md) |
| Check audit rows, retention purge, partitions, or archive progress | [data-retention.md](data-retention.md) |
| Check backup coverage, retention, encryption, restore into a branch, or drill cadence | [backups.md](backups.md) |
| Explain `429` or `503` traffic responses or tune limits | [traffic-limits.md](traffic-limits.md) |
| Explain booking-flood or slot-sniping rejections | [booking-abuse.md](booking-abuse.md) |
| Revoke a token or tune the login throttle | [auth.md](auth.md) |
| Diagnose a slow query, plan, or lock wait | [query-performance.md](query-performance.md) |
| Understand slot-cache headers, refresh, or the Cloudflare edge | [slot-cache.md](slot-cache.md) |
| Run or interpret two-replica behaviour and forwarded headers | [replicas.md](replicas.md) |
| Check the injected clinic clock or DST behaviour | [clinic-time.md](clinic-time.md) |
| Explain a `409` or `412` on a booking update | [booking-concurrency.md](booking-concurrency.md) |
| Review or change alert rules and their runbook links | [alert-hygiene.md](alert-hygiene.md) |
| Run a controlled failure drill | [chaos-calendar.md](chaos-calendar.md) |

## Scripted runbook steps

| Command | Runbook step it replaces |
| --- | --- |
| `python3 scripts/ops.py health --base-url <url>` | `curl /health/live` and `/health/ready`, then reading `dependencies`, `breaker`, and `pools` |
| `python3 scripts/ops.py slots --base-url <url>` | Public `GET /v1/slots?date=<tomorrow>` smoke check |
| `python3 scripts/ops.py smoke --base-url <url>` | Both checks, for a post-deploy or drill baseline |
| `python3 scripts/deploy_check.py wait --base-url <url> --version <sha>` | Waits until `/health/ready` reports the target version after a deploy or rollback |
| `python3 scripts/deploy_check.py verify --base-url <url> --new-version <sha> --previous-version <sha> --image-repository <repo>` | Post-deploy smoke with automatic rollback; reads `RENDER_DEPLOY_HOOK` from the environment |
| `python3 scripts/ops.py archive --base-url <url> --token <staff-token>` | Queueing a booking archive job and polling `jobs/{id}`; add `--job-id <id>` to watch one without queuing and `--no-wait` to only queue |
| `python3 scripts/backup.py --output-dir <dir>` | One verified, encrypted `pg_dump` outside the nightly workflow; reads `BACKUP_DATABASE_URL` and `BACKUP_GPG_RECIPIENT`, and needs the recipient public key in the GPG keyring; see [backups.md](backups.md) |
| `python3 scripts/restore.py --backup-dir <dir> --replace-existing` | Restore and verify an encrypted artifact into a branch using `RESTORE_DATABASE_URL` and `RESTORE_PG_RESTORE` / `RESTORE_PSQL` wrappers; see [backups.md](backups.md#restore-a-backup-into-a-branch) |
| `python3 observability/provision.py --dry-run` | Alert, SLO, dashboard, and alert-hygiene audit before applying |

The reader-role `psql` command in [secret-rotation.md](secret-rotation.md) stays manual on
purpose: it takes a live owner connection string and a new reader password, and the runbook
checks the old password is rejected afterwards. Never put either value in the repo or shell
history.

## Limits and cadence

- Render free sleeps when idle; the external synthetic check keeps it awake and catches sleep,
  DNS, TLS, and network failures that never reach in-app metrics.
- Secret rotation is not zero-downtime; rotate outside peak traffic. See
  [secret-rotation.md](secret-rotation.md).
- One API process owns its own breaker and in-process concurrency queue; shared state lives in
  Postgres and Redis. See [replicas.md](replicas.md) and [traffic-limits.md](traffic-limits.md).
- Review alert hygiene quarterly and whenever an alert, SLO, or linked runbook heading changes.
  Controlled failure drills run on demand using [chaos-calendar.md](chaos-calendar.md). Both are
  detailed in [alert-hygiene.md](alert-hygiene.md) and [chaos-calendar.md](chaos-calendar.md).
- Run the restore drill monthly; `.github/workflows/restore.yml` opens a `restore-drill` issue
  when none is open, and the result table, RTO/RPO targets, and next due date live in
  [backups.md#monthly-restore-drill](backups.md#monthly-restore-drill) and
  [backups.md#recovery-objectives-rtorpo](backups.md#recovery-objectives-rtorpo).
- Merged changes to the observability files apply through `.github/workflows/observability.yml`
  and the `observability` GitHub environment. Run it manually if you need to re-sync Grafana;
  see [alert-hygiene.md](alert-hygiene.md#apply-to-grafana-cloud).
