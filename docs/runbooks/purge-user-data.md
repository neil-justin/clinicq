# Purge all user data

`scripts/purge_user_data.py` deletes all user-owned rows from a Clinicq database while preserving the catalog:
doctors, services, slots, and clinic documents stay; booked slots are reset to available.

It removes users, patients, account/refresh tokens, external logins, bookings (including archive rows and events),
waitlist entries, payments and ledger/webhook rows, cancellation intents, outbox/notification rows, assistant usage,
idempotency records, and audit logs.

## Safety

- Read the owner connection string from `PURGE_DATABASE_URL` and never commit or print it.
- Run the dry-run first; it prints row counts without changing data.
- Staging apply requires `--allow-staging`.
- Production apply requires `--confirm-production` and creates a verified `pg_dump` backup in `--backup-dir`
  (default `/tmp/clinicq-purge-backup`) before opening the transaction. Delete the backup after confirming the purge
  if the goal is to leave no user-data copies behind.
- `TRUNCATE` is intentional: `AuditLogs` and `PaymentLedgerEntries` have append-only delete triggers, and this is an
  operator reset, not an application delete path.

## Local

```bash
export PURGE_DATABASE_URL='postgresql://clinic:clinic@127.0.0.1:5433/clinic'
python3 scripts/purge_user_data.py --environment local
python3 scripts/purge_user_data.py --environment local --apply
unset PURGE_DATABASE_URL
```

## Staging / production

```bash
export PURGE_DATABASE_URL='<owner connection string from the secret store>'
python3 scripts/purge_user_data.py --environment staging
python3 scripts/purge_user_data.py --environment staging --apply --allow-staging
# production:
python3 scripts/purge_user_data.py --environment production --apply --confirm-production
unset PURGE_DATABASE_URL
```

Expected output: `before` counts show existing user rows, `after` counts are zero for every user table, and
`bookedSlots` is zero.
