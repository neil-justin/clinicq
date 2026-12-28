# Database backup and recovery

Use this when checking backup coverage, configuring the nightly encrypted dump, restoring a
backup into a branch, running the restore drill, decrypting an artifact, or responding to a failed
backup issue. Backups cover Postgres only; Redis state and Render local files are rebuildable.

## Backup layers

| Layer | Where | Covers | Retention |
| --- | --- | --- | --- |
| Neon instant restore | Neon project `clinic-booking-db`, branch history | Point-in-time restore of a branch within its history window | 6 hours on Free, capped at 1 GB of history |
| Neon manual snapshot | Neon Console, Backup & Restore | A named copy before a risky schema or data change | Operator-managed; 1 snapshot on Free; delete once no longer needed |
| Nightly logical dump | `.github/workflows/backup.yml`, GitHub Actions artifacts | A full `pg_dump` copy that survives a Neon project or branch problem | 30 days |

The production branch is dumped by the scheduled workflow. The staging branch is not part of the
nightly run; dump it manually with `scripts/backup.py` when needed.

## Retention and encryption policy

- The nightly artifact is named `database-backup-<run id>` and uploaded with
  `retention-days: 30`. GitHub expires it after 30 days; no copy is written into the repository,
  Render, or a long-lived runner file.
- The dump runs with the production branch's `clinic_reader` connection string, so it can read
  every table and write none.
- `pg_dump` writes a custom-format archive to a temporary directory on the runner. The script
  validates it with `pg_restore --list` before encryption and deletes the plaintext directory
  when the run ends.
- Encryption is GPG public-key encryption. Only `clinicq-<timestamp>.dump.gpg` and
  `manifest.json` are uploaded. The manifest holds the timestamp, ciphertext SHA-256, byte sizes,
  `pg_dump` version, recipient fingerprint, and encryption label, never the connection string.
- The public key and recipient fingerprint are configuration. The passphrase-protected private
  key stays with the operator offline and is never stored in the repository, GitHub secrets,
  Render, or a chat or issue.
- The dump command runs from the pinned `pgvector/pgvector:pg19` image, matching the schema's
  Postgres major version. The backup uses `--no-owner --no-privileges`; a restore recreates roles
  and grants from `infra/postgres/reader-role.sql` and the migration owner separately.
- Redis, outbox in-flight timing, slot cache, rate limits, and concurrency leases are not backed
  up; Postgres is the durable store.

## Configure the backup

The workflow reads three repository-level settings. Do not use the staging or production
environment scopes; the workflow has no GitHub environment. Set these before merging the
workflow: once `backup.yml` is on `main`, the daily schedule runs and missing settings open a
`backup-failure` issue until they are fixed.

1. Create the key pair in a terminal on your own trusted machine, in a private directory outside
   the repository checkout, for example `~/clinicq-backup` or a sibling `clinicq-backup` next to
   the repo. Do not place key files inside the git repository. Run the commands in this step
   from that key directory:

   ```bash
   mkdir -p ~/clinicq-backup && chmod 700 ~/clinicq-backup && cd ~/clinicq-backup
   ```

   Run `gpg --full-generate-key`. Choose RSA and RSA with 3072 bits, or ECC with sign and
   encrypt usage. Set an expiry you will rotate before (for example `2y`), enter a UID such as
   `Clinicq Backup <backup@clinicq.invalid>`, and set a passphrase you keep in a password
   manager.

   Read the fingerprint:

   ```bash
   gpg --list-keys --with-colons "backup@clinicq.invalid" | awk -F: '/^fpr:/{print $10; exit}'
   ```

   Expected: one 40-character uppercase hex fingerprint. Export the public half:

   ```bash
   gpg --armor --export <fingerprint> > clinicq-backup-public.asc
   ```

   The file must start with `-----BEGIN PGP PUBLIC KEY BLOCK-----`. Save a
   passphrase-protected private copy to offline storage or a password manager:

   ```bash
   gpg --armor --export-secret-keys <fingerprint> > clinicq-backup-private.asc
   ```

   The exported private file is passphrase-protected, but it is still a portable copy of the
   key. Move `clinicq-backup-private.asc` to a password manager or encrypted offline storage,
   then delete it from the key directory. Your local GPG keyring keeps the key for decryption.
   Never commit either file or place the private key in GitHub, Render, or a chat or issue.

2. Open GitHub repository settings at
   <https://github.com/neil-justin/clinicq/settings/secrets/actions>. On **Secrets**, choose
   **New repository secret** for each of these:
   - `BACKUP_GPG_PUBLIC_KEY`: paste the complete contents of `clinicq-backup-public.asc` from
     the key directory, starting with `-----BEGIN PGP PUBLIC KEY BLOCK-----` and ending with
     `-----END PGP PUBLIC KEY BLOCK-----`.
   - `BACKUP_DATABASE_URL`: in **Neon Console** (<https://console.neon.tech>), select project
     `clinic-booking-db`, choose branch `production` from the branch selector, click **Connect**,
     and set Role `clinic_reader`, Database `neondb`, branch `production`, and **Connection
     pooling** off. Copy the connection string. It must start with `postgresql://clinic_reader:`
     and end with query parameters such as `?sslmode=require&channel_binding=require`, with a
     host ending in `.neon.tech`. If the role is missing from the dropdown or you do not know
     its password, reset the `clinic_reader` password in the branch's Roles page and update the
     Render env var as described in [secret-rotation.md](secret-rotation.md).

   From a repository checkout, the CLI equivalents are:

   ```bash
   gh secret set BACKUP_GPG_PUBLIC_KEY --repo neil-justin/clinicq \
     < <key-directory>/clinicq-backup-public.asc
   read -rs BACKUP_DATABASE_URL
   printf '%s' "$BACKUP_DATABASE_URL" | gh secret set BACKUP_DATABASE_URL --repo neil-justin/clinicq
   unset BACKUP_DATABASE_URL
   ```

3. On the same GitHub page, open the **Variables** tab and choose **New repository variable**:
   `BACKUP_GPG_RECIPIENT`, with the 40-character fingerprint from step 1. If your `gh` CLI has
   the `variable` command (newer releases), this is
   `gh variable set BACKUP_GPG_RECIPIENT --repo neil-justin/clinicq --body "<fingerprint>"`;
   otherwise use the Variables page or the API:

   ```bash
   gh api --method POST repos/neil-justin/clinicq/actions/variables \
     -f name=BACKUP_GPG_RECIPIENT -f value="<fingerprint>"
   ```

4. Check the names without printing secret values:

   ```bash
   gh secret list --repo neil-justin/clinicq
   gh api repos/neil-justin/clinicq/actions/variables --jq '.variables[].name'
   ```

   Expected: secrets `BACKUP_DATABASE_URL` and `BACKUP_GPG_PUBLIC_KEY`, and variable
   `BACKUP_GPG_RECIPIENT` with the fingerprint. A wrong name, a recipient that does not match the
   imported public key, or a connection string using the owner role instead of `clinic_reader`
   fails the next run and opens a `backup-failure` issue.

Rotate the key by creating a new pair, replacing `BACKUP_GPG_PUBLIC_KEY` and
`BACKUP_GPG_RECIPIENT`, and running the workflow once. Keep the old private key until every
artifact encrypted to it has passed its 30-day retention. If the key is lost, existing artifacts
stay encrypted and unrecoverable.

## Run a backup now

The scheduled run is 18:43 UTC daily, which is 02:43 in `Asia/Manila`, outside clinic hours. GitHub Actions cron expressions use UTC, so check the clinic timezone when changing the schedule.

Trigger the scheduled workflow by hand and watch it:

```bash
gh workflow run backup.yml
gh run watch
gh run list --workflow backup.yml --limit 1
```

To run the same script against a local or staging database from a shell, export the connection
string as `BACKUP_DATABASE_URL` and set the recipient fingerprint, then use local `pg_dump` and
`pg_restore` tools. The client tools must match the database major version, which is 19 in this
repo. If the host has an older client, set `BACKUP_PG_DUMP` and `BACKUP_PG_RESTORE` to the pinned
`pgvector/pgvector:pg19` image wrapper used by the workflow, adding `--network host` when the
database is a local container; the digest is in `.github/workflows/backup.yml`.

```bash
export BACKUP_DATABASE_URL='<connection string from your secret store>'
BACKUP_GPG_RECIPIENT=<fingerprint> python3 scripts/backup.py --output-dir backup
```

The command prints the encrypted file path, byte size, and SHA-256. It exits non-zero on a
missing setting, an unknown recipient, a failed dump, a failed archive check, or a failed
encryption, and leaves no output file behind.

## Restore a backup into a branch

Never restore directly over `production`. Create a temporary branch in Neon, restore the artifact
into that branch with `scripts/restore.py`, verify it, then delete the branch when finished.

1. Open the Neon Console (<https://console.neon.tech>), select project `clinic-booking-db`, and
   choose **Branches** in the sidebar. Choose **New Branch**, name it `restore-<YYYY-MM-DD>`, and
   select `production` as the source branch. Create the branch.
2. Select the new branch in the branch selector at the top of the sidebar. Click **Connect**, set
   Role to the branch owner (for example `neondb_owner`), Database `neondb`, and **Connection
   pooling** off. Copy the connection string. It starts with `postgresql://neondb_owner:` and has a
   host ending in `.neon.tech`. Keep it in the shell only; never write it in the repo, GitHub
   settings, or an issue.
3. Download the latest successful artifact into a private directory:

   ```bash
   gh run list --workflow backup.yml --status success --limit 1
   gh run download <run-id> --repo neil-justin/clinicq \
     -n database-backup-<run-id> --dir /tmp/clinicq-backup
   cat /tmp/clinicq-backup/manifest.json
   ```

   The directory holds `manifest.json` and `clinicq-<timestamp>.dump.gpg`. Open
   <https://github.com/neil-justin/clinicq/actions/workflows/backup.yml> and pick the run under
   **Artifacts** if you prefer the browser. The manifest shows `file`, `sha256`, `bytes`,
   `dumpBytes`, `pgDumpVersion`, `recipient`, and `encryption`.
4. Restore into the branch with the committed script. It checks the manifest filename and
   SHA-256, decrypts the ciphertext into a private temporary directory, verifies the archive with
   `pg_restore --list`, drops and recreates the branch's `public` schema when `--replace-existing`
   is set, restores in one transaction, deletes the plaintext dump, and runs a verification query:

   ```bash
   export RESTORE_DATABASE_URL='<branch owner connection string from step 2>'
   export RESTORE_PG_RESTORE='docker run --rm --interactive --network host pgvector/pgvector:pg19@sha256:982950097fbc56a7e66f3e2a064d767c7421bd58cf879d9ea1e4be403e2bb837 pg_restore'
   export RESTORE_PSQL='docker run --rm --network host pgvector/pgvector:pg19@sha256:982950097fbc56a7e66f3e2a064d767c7421bd58cf879d9ea1e4be403e2bb837 psql'
   python3 scripts/restore.py --backup-dir /tmp/clinicq-backup --replace-existing
   ```

   Expected: a line like `restore: verified 28 migrations, 22 tables, 2 patients, 3 slots, 2 bookings, 2 audit rows from clinicq-<timestamp>.dump.gpg; RTO 2.345s; RPO 3600s (backup created 2026-12-28T00:00:00Z)` and exit code `0`. Your counts come from the restored branch. The script exits non-zero and prints `error: ...` on a manifest
   checksum mismatch, missing or wrong private key, invalid archive, restore error, or failed
   verification. Verification requires migration history, public tables, the `vector` extension,
   and the `AuditLogs_append_only` trigger. Without `--replace-existing`, restore only succeeds
   against an empty target database; a populated branch needs the explicit flag.

   The branch owner connection is not the application login. Recreate the read-only grants before
   using the branch with the API:

   ```bash
   docker run --rm --network host -v "$PWD/infra/postgres:/sql:ro" \
     pgvector/pgvector:pg19@sha256:982950097fbc56a7e66f3e2a064d767c7421bd58cf879d9ea1e4be403e2bb837 \
     psql "$RESTORE_DATABASE_URL" -v ON_ERROR_STOP=1 \
     -v reader_password='<temporary reader password>' -v database_name=neondb \
     -f /sql/reader-role.sql
   ```

   Replace the owner user in the branch URL with `clinic_reader:<temporary reader password>` and
   verify the reader login with the same pg19 `psql` wrapper; the count must match the `bookings`
   value printed by the restore:

   ```bash
   docker run --rm --network host \
     pgvector/pgvector:pg19@sha256:982950097fbc56a7e66f3e2a064d767c7421bd58cf879d9ea1e4be403e2bb837 \
     psql "postgresql://clinic_reader:<temporary reader password>@<branch-host>/neondb?sslmode=require" \
     -tA -c 'SELECT count(*) FROM "Bookings";'
   ```

   For an end-to-end check, point the staging Render
   service's `ConnectionStrings__Clinic` and `ConnectionStrings__ClinicReadOnly` at the branch,
   wait for the deploy, run `python3 scripts/ops.py smoke --base-url "$STAGING_URL"`, then restore
   its original connection strings and confirm health. Never point `production` at a restore
   branch.
5. Delete the branch in the Neon Console (**Branches** -> `restore-<YYYY-MM-DD>` -> delete) and
   remove the local copy and shell values:

   ```bash
   unset RESTORE_DATABASE_URL RESTORE_PG_RESTORE RESTORE_PSQL
   rm -rf /tmp/clinicq-backup
   ```

The plaintext dump only exists inside the script's temporary directory and is deleted when the
restore ends. If you inspect an artifact without restoring it, decrypt into a private temporary
directory, check `sha256sum` against `manifest.json`, run `pg_restore --list`, and delete the
plaintext immediately.

## Test restore after a bad delete or migration

Run the restore test suite:

```bash
python3 -m unittest tests.python.test_restore -v
```

Expected: `Ran 25 tests` and `OK`. The suite runs the committed backup and restore scripts against
a pinned `pgvector/pgvector:pg19` container and a temporary GPG key. It restores into an empty
database, deletes rows and restores after a bad delete, then simulates a bad migration by adding
an extra table and column, dropping `AuditLogs`, and deleting a migration history row; the restore
with `--replace-existing` must bring back the rows, migration history, append-only trigger, and
`vector` extension while removing the extra table and column. Unit cases cover a missing manifest,
a manifest filename outside the backup directory, SHA-256 mismatch, decryption failure, decrypted
size mismatch, archive check failure, restore and schema reset failures, connection string
redaction, verification failures, measured RTO/RPO timestamps, fractional-second rounding, and
rejection of future manifest timestamps beyond clock-skew tolerance.

To rehearse the same path on a temporary Neon branch, restore into it as above, then on that
branch only run a destructive statement such as `DELETE FROM "Patients";` or
`ALTER TABLE "Patients" DROP COLUMN "Name";`, rerun `scripts/restore.py --backup-dir /tmp/clinicq-backup --replace-existing`, and compare the printed counts with the first restore.
Delete the branch afterwards.

## Recovery objectives (RTO/RPO)

The recovery objectives come from ADR 0028 and are measured on a live branch restore, not only
from local tests:

- **RPO (recovery point objective):** at most `24 hours` for the nightly dump, because the
  scheduled artifact is daily. The measured RPO is restore start UTC minus the manifest
  `createdAtUtc`; it is the age of the newest recovery point being restored. Neon instant restore
  covers a near-zero RPO inside its 6-hour history window.
- **RTO (recovery time objective):** at most `30 minutes` end-to-end from the first recovery
  action to a verified branch after the reader count or smoke check succeeds. Start a stopwatch
  before the first action in **Restore a backup into a branch** (creating the branch or
  downloading the artifact, whichever you do first) and stop it after the reader count or smoke
  check succeeds. The `RTO` printed by `scripts/restore.py` is only the script's own decrypt,
  restore, and verification time; record it next to the end-to-end drill time.

`scripts/restore.py` prints `RTO <seconds>` and `RPO <seconds>` from the manifest timestamp and a
monotonic clock. RPO is rounded up to the next whole second so a fractional age cannot sit under
the threshold. A manifest timestamp up to 300 seconds in the future is treated as zero age for
small clock skew; a larger future timestamp is rejected. A restore that fails verification, or a
drill whose end-to-end time exceeds 30 minutes (or whose backup age exceeds 24 hours), is recorded
as a failed drill and the target is revisited. Record the measured numbers in the table below; do
not invent values for a drill that has not been run.

## Monthly restore drill

Run one live restore into a temporary Neon branch each month and record it below. The scheduled
workflow `.github/workflows/restore.yml` opens a GitHub issue labelled `restore-drill` on the first
day of the month at 02:17 UTC (10:17 `Asia/Manila`) when no open reminder exists. The issue links
this section; do not open a duplicate by hand. Trigger it manually with
`gh workflow run restore.yml` when testing the reminder.

1. Start the end-to-end RTO stopwatch before the first recovery action (creating the branch or
   downloading the artifact, whichever you do first). Download the latest successful artifact as
   in **Restore a backup into a branch** step 3. Record the run id and artifact filename; do not
   edit or commit the manifest.
2. Create the throwaway branch, run `scripts/restore.py --backup-dir /tmp/clinicq-backup --replace-existing`, recreate the reader grants, and verify the reader count or the staging
   smoke check as described above. Capture the `RTO` and `RPO` values printed by the script.
3. Stop the stopwatch after the reader count or smoke check succeeds. Delete the branch and local
   artifact copy, unset the restore variables, and close the `restore-drill` issue with the
   result.
4. Add a row to this table and update the next due date:

| Date (UTC) | Trigger | Backup artifact | Target | RPO (backup age) | RTO (end-to-end / script) | Result | Record |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 2026-12-27 | Automated restore tests | `scripts/backup.py` artifact | Local `pgvector/pgvector:pg19` container | not recorded | not recorded | Passed: 25 tests; empty restore, bad delete, bad migration | `python3 -m unittest tests.python.test_restore -v` |
| YYYY-MM-DD | Monthly reminder or manual | `clinicq-<timestamp>.dump.gpg` | Neon branch `restore-<date>` | `<restore start - createdAtUtc>s` (target ≤ 86400s) | `<stopwatch>` / `<restore.py RTO>s` (target ≤ 1800s) | Passed or failed against targets; verified counts and reader smoke | `restore.yml` run and branch |

Next live branch drill due: 2027-01-01.

## Neon instant restore and snapshots

On the Free plan, instant restore is on with a 6-hour history window capped at 1 GB of history;
it is not a replacement for the nightly dump. To restore within the window, open the **Neon
Console** (<https://console.neon.tech>) -> project `clinic-booking-db` -> **Backup & Restore**,
select branch `production`, pick a timestamp inside the history window, and confirm. Prefer
restoring into a new branch first when investigating, and verify `/health/ready` and the smoke
command afterwards.

To create the one manual snapshot before a risky migration or delete, open **Backup & Restore**
on the root branch and choose **Create snapshot**. A snapshot has no compute attached; restoring
from it creates a branch, and instant restore is not available on that restored branch. Delete
the snapshot once the change is verified and the operator no longer needs it.

## Database backup failed

The nightly workflow opens or updates a GitHub issue labelled `backup-failure` with the failed
run link. Work through it:

1. Open the run link from the issue and read the failing step output. Do not copy connection
   strings, passwords, or key material into the issue.
2. Match the failure:
   - `set repository secret BACKUP_...`: the secret is missing or was deleted. Set it as
     described in **Configure the backup** and rerun the workflow.
   - `backup recipient key is not present in the GPG keyring`: `BACKUP_GPG_RECIPIENT` does not
     match the imported `BACKUP_GPG_PUBLIC_KEY`, or the public key secret is truncated. Re-export
     the public key, update both settings, and rerun.
   - `pg_dump failed` with a connection or authentication error: the Neon project or branch is
     unavailable, or the `clinic_reader` password changed. Check Neon compute status, then update
     `BACKUP_DATABASE_URL` with the current connection string.
   - `pg_restore --list failed` or empty backup: the dump was incomplete or the tool version
     mismatched. Inspect the runner step output and rerun.
   - `gpg encryption failed`: the key expired, the recipient lost encryption capability, or the
     public key import failed. Rotate or fix the key settings.
3. Rerun and confirm the artifact appears:

   ```bash
   gh workflow run backup.yml
   gh run watch
   ```

   Expect the `dump` job to pass, an artifact named `database-backup-<run id>` to be attached,
   and the notify job to close the `backup-failure` issue automatically.

## Limits

- Neon Free keeps 6 hours of history (1 GB cap) and one manual snapshot. Longer history and
  scheduled snapshots need a paid plan.
- Nightly artifacts are retained for 30 days and live in the GitHub account. Losing access to
  that account also loses the artifacts.
- A missed schedule with no failed run does not open the issue. GitHub's scheduled workflow
  failure notification is the backup for runs that start; there is no dead-man alert for a
  disabled workflow.
- The nightly dump is production only. Staging and local Compose databases have no scheduled
  backup.
- The dump omits ownership and grants; a restore needs the roles and grants recreated on the
  target branch. The local restore tests cover a bad delete and a bad migration; no live restore
  drill into a Neon branch and no live measured recovery time or recovery point are recorded yet.
  The script reports RTO/RPO and ADR 0028 sets the targets; the first live drill is due 2027-01-01.
- The monthly reminder depends on the scheduled workflow; if `restore.yml` is disabled, no
  `restore-drill` issue opens and the calendar entry is the only backup.
