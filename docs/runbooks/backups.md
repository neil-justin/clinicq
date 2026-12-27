# Database backup and recovery

Use this when checking backup coverage, configuring the nightly encrypted dump, decrypting an
artifact, or responding to a failed backup issue. Backups cover Postgres only; Redis state and
Render local files are rebuildable.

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

## Download and decrypt an artifact

Download the artifact from the workflow run page or the CLI. Open
<https://github.com/neil-justin/clinicq/actions/workflows/backup.yml>, select the run, and
download `database-backup-<run-id>` under **Artifacts**. A direct run link is
<https://github.com/neil-justin/clinicq/actions/runs/&lt;run-id&gt;>. Then check the manifest
SHA-256 and decrypt only into a private temporary directory:

```bash
gh run download <run-id> --repo neil-justin/clinicq \
  -n database-backup-<run-id> --dir /tmp/clinicq-backup
cat /tmp/clinicq-backup/manifest.json
sha256sum /tmp/clinicq-backup/clinicq-*.dump.gpg
gpg --output /tmp/clinicq-backup/clinicq.dump \
  --decrypt /tmp/clinicq-backup/clinicq-<timestamp>.dump.gpg
pg_restore --list /tmp/clinicq-backup/clinicq.dump | head
rm /tmp/clinicq-backup/clinicq.dump
```

The `sha256sum` line must match `sha256` in `manifest.json`, and `pg_restore --list` must list
archive entries. Delete the plaintext dump as soon as inspection finishes and never commit it.
A verified restore from the dump into a fresh branch is a separate drill.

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
  target branch. A verified restore drill and measured recovery time and recovery point are not
  recorded yet.
