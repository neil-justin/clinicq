# Demo patient seed

Use this to give one existing signed-in patient the same rich local dataset: 4 doctors
with professional profile photos, specialty, and bio; 4 services; 1200 slots across 60
calendar days including weekends; 18 bookings;
3 waitlist entries; and payments covering `paid`, `pending`, `failed`, `refunded`, and
`partially_refunded`.

`scripts/seed_demo.py` is an operator script, not an app startup seeder. It finds the
patient through `Users.Email` for the requested email, so it never creates an account or
invents an email subject. Every seeded row has a deterministic UUID derived from the email
(or fixed catalog key) and uses `ON CONFLICT DO NOTHING`, so rerunning it leaves the same
counts. Payment demo rows are labelled `maya` with no provider session IDs, so they never create
fake-provider data or trigger live provider polling. The four seeded doctor rows use deterministic ids and are refreshed with their
profile fields on rerun; the script does not update or delete any other doctor or patient
data.

## Safety rules

- Never put the connection string, email, or database backup in the repository, a command
  log, or a PR. Pass the email as `--email`; read the owner connection string from
  `SEED_DATABASE_URL` in the shell, then unset it.
- The target patient must already exist and have signed in on that environment.
- Production apply requires `--confirm-production`. The script runs `pg_dump` in custom
  format, verifies it with `pg_restore --list`, and stores the private dump (`0600`) in
  `--backup-dir` (default `backup/`, ignored by git) before opening the seed transaction.
- Staging apply requires `--allow-staging` and stays blocked until the user has signed in on
  staging. Do not seed staging before that sign-in is confirmed.
- Set `SEED_PG_DUMP` / `SEED_PG_RESTORE` when the host client tools do not match the server
  major version, using the same pinned `pgvector/pgvector:pg19` wrapper as
  `docs/runbooks/backups.md`.

## Dry run first

```bash
export SEED_DATABASE_URL='<target owner connection string from the secret store>'
python3 scripts/seed_demo.py --email "$TARGET_EMAIL" --environment staging
```

Expected output: `"mode": "dry-run"` with the planned counts. It exits non-zero if the
email is not a signed-in, non-erased patient.

## Local

```bash
export SEED_DATABASE_URL='postgresql://clinic:clinic@127.0.0.1:5433/clinic'
python3 scripts/seed_demo.py --email "$TARGET_EMAIL" --apply
```

## Staging (only after the user signs in there)

```bash
export SEED_DATABASE_URL='<staging owner connection string from the secret store>'
python3 scripts/seed_demo.py --email "$TARGET_EMAIL" --environment staging --apply --allow-staging
unset SEED_DATABASE_URL
```

## Production

Trigger and verify a fresh backup before running if your process requires the encrypted
nightly artifact as well; the script also takes its own verified pre-seed dump.

```bash
gh workflow run backup.yml
gh run list --workflow backup.yml --limit 1
export SEED_DATABASE_URL='<production owner connection string from the secret store>'
python3 scripts/seed_demo.py --email "$TARGET_EMAIL" --environment production --apply --confirm-production
unset SEED_DATABASE_URL
```

Expected output: `"mode": "applied"` with `doctors: 4`, `services: 4`, `slots: 1200`,
`bookings: 18`, `waitlist: 3`, `payments: 13`, the expected payment status mix, and the
backup path/SHA-256. Keep the backup file private and delete it after confirming the seed.
The seed transaction verifies those counts before committing and exits non-zero if they do
not match.

## Automatic future slots

The API now ensures every doctor has slots for today through today + 59 days (clinic time,
09:00/10:00/11:00/14:00/15:00 daily including weekends) at startup and once daily at 02:00
via `RecurringSlotWorker`. It only inserts doctor-days with no existing slots, uses
deterministic IDs + `ON CONFLICT DO NOTHING` + an advisory lock, and leaves bookings/payments
untouched. So the demo stays populated without rerunning this seeder; use the seeder only for
the initial patient/bookings/payments/waitlist and profile data.

## Doctor profile photos

The four seeded doctors include `Specialty`, `Bio`, and `PhotoUrl` values. The images are
checked-in web assets under `web/public/doctors/`, so deploying the web Worker publishes them
to local, staging, and production. Each is a 512x512 headshot cropped from a free Pexels stock
photo (Pexels License, free to use):

| Seed doctor | Photo file | Pexels source |
| --- | --- | --- |
| Dr. Maria Santos | `/doctors/dr-maria-santos.jpg` | https://www.pexels.com/photo/smiling-doctor-with-file-15641079/ (Tran Nhu Tuan) |
| Dr. Jose Reyes | `/doctors/dr-jose-reyes.jpg` | https://www.pexels.com/photo/smiling-male-doctor-in-white-coat-portrait-38618417/ (Hiếu Lê) |
| Dr. Elena Lim | `/doctors/dr-elena-lim.jpg` | https://www.pexels.com/photo/a-woman-in-white-long-sleeve-shirt-8278956/ (RDNE Stock project) |
| Dr. Marco Tan | `/doctors/dr-marco-tan.jpg` | https://www.pexels.com/photo/a-portrait-of-a-doctor-5722163/ (cottonbro studio) |

The people in the stock photos are illustrative models, not real clinicians; do not present
them as real staff outside demo data. Apply the API migration before rerunning the seeder on an
environment that predates the `AddDoctorProfile` migration.
