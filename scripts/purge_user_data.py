#!/usr/bin/env python3
"""Delete all Clinicq user data while keeping catalog rows (doctors, services, slots)."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import shlex
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path

TARGET_TABLES = [
    "PaymentCancellationIntents",
    "PaymentWebhookEvents",
    "PaymentLedgerEntries",
    "Payments",
    "BookingEvents",
    "Bookings",
    "BookingsArchive",
    "BookingArchiveJobs",
    "Waitlist",
    "OutboxDeadLetters",
    "OutboxMessages",
    "AssistantDailyUsage",
    "IdempotencyRecords",
    "AuditLogs",
    "ExternalLogins",
    "RefreshTokens",
    "AccountTokens",
    "Users",
    "Patients",
]

SUMMARY_KEYS = {
    "PaymentCancellationIntents": "cancellationIntents",
    "PaymentWebhookEvents": "webhookEvents",
    "PaymentLedgerEntries": "ledgerEntries",
    "Payments": "payments",
    "BookingEvents": "bookingEvents",
    "Bookings": "bookings",
    "BookingsArchive": "archivedBookings",
    "BookingArchiveJobs": "archiveJobs",
    "Waitlist": "waitlist",
    "OutboxDeadLetters": "outboxDeadLetters",
    "OutboxMessages": "outboxMessages",
    "AssistantDailyUsage": "assistantUsage",
    "IdempotencyRecords": "idempotencyRecords",
    "AuditLogs": "auditLogs",
    "ExternalLogins": "externalLogins",
    "RefreshTokens": "refreshTokens",
    "AccountTokens": "accountTokens",
    "Users": "users",
    "Patients": "patients",
}


class PurgeError(RuntimeError):
    pass


def build_purge_sql() -> str:
    tables = ", ".join(f'"{name}"' for name in TARGET_TABLES)
    return f"""BEGIN;
TRUNCATE TABLE {tables} CASCADE;
UPDATE "Slots" SET "IsBooked" = false, "ReleasedAtUtc" = NULL
WHERE "IsBooked" OR "ReleasedAtUtc" IS NOT NULL;
COMMIT;
"""


def build_summary_sql() -> str:
    table_counts = ",\n".join(
        f"  '{SUMMARY_KEYS[name]}', (SELECT count(*) FROM \"{name}\")"
        for name in TARGET_TABLES
    )
    return f"""SELECT json_build_object(
{table_counts},
  'bookedSlots', (SELECT count(*) FROM "Slots" WHERE "IsBooked"),
  'doctors', (SELECT count(*) FROM "Doctors"),
  'services', (SELECT count(*) FROM "Services"),
  'slots', (SELECT count(*) FROM "Slots")
);
"""


def command_parts(value: str, label: str) -> list[str]:
    parts = shlex.split(value)
    if not parts:
        raise PurgeError(f"{label} command is empty")
    return parts


def redact(text: str, database_url: str) -> str:
    return text.replace(database_url, "<database-url>") if database_url else text


def run_command(command: list[str], what: str, database_url: str, **kwargs) -> subprocess.CompletedProcess:
    try:
        result = subprocess.run(command, **kwargs)
    except FileNotFoundError as error:
        raise PurgeError(f"{what} command not found: {command[0]}") from error
    if result.returncode != 0:
        stderr = result.stderr or ""
        if isinstance(stderr, bytes):
            stderr = stderr.decode(errors="replace")
        detail = redact(stderr.strip(), database_url)
        raise PurgeError(f"{what} failed" + (f": {detail}" if detail else ""))
    return result


def query(database_url: str, sql: str, psql: list[str]) -> str:
    result = run_command(
        [
            *psql,
            "--no-psqlrc",
            "--set",
            "ON_ERROR_STOP=1",
            "--tuples-only",
            "--no-align",
            "--dbname",
            database_url,
        ],
        "psql",
        database_url,
        input=sql,
        capture_output=True,
        text=True,
    )
    return (result.stdout or "").strip()


def summary(database_url: str, psql: list[str]) -> dict:
    return json.loads(query(database_url, build_summary_sql(), psql))


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def create_backup(database_url: str, backup_dir: Path, pg_dump: list[str], pg_restore: list[str]) -> dict:
    backup_dir.mkdir(mode=0o700, parents=True, exist_ok=True)
    os.chmod(backup_dir, 0o700)
    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    dump_path = backup_dir / f"purge-{stamp}.dump"
    try:
        with dump_path.open("wb") as output:
            run_command(
                [*pg_dump, "--format=custom", "--no-owner", "--no-privileges", "--dbname", database_url],
                "pg_dump",
                database_url,
                stdout=output,
                stderr=subprocess.PIPE,
            )
        os.chmod(dump_path, 0o600)
        if dump_path.stat().st_size == 0:
            raise PurgeError("pg_dump wrote an empty backup")
        with dump_path.open("rb") as archive:
            run_command(
                [*pg_restore, "--list"],
                "pg_restore",
                database_url,
                stdin=archive,
                capture_output=True,
            )
    except Exception:
        dump_path.unlink(missing_ok=True)
        raise
    return {
        "path": str(dump_path),
        "bytes": dump_path.stat().st_size,
        "sha256": sha256_file(dump_path),
    }


def apply(database_url: str, environment: str, backup_dir: Path) -> dict:
    psql = command_parts(os.environ.get("PURGE_PSQL", "psql"), "PURGE_PSQL")
    before = summary(database_url, psql)
    backup_info = None
    if environment in {"staging", "production"}:
        pg_dump = command_parts(os.environ.get("PURGE_PG_DUMP", "pg_dump"), "PURGE_PG_DUMP")
        pg_restore = command_parts(os.environ.get("PURGE_PG_RESTORE", "pg_restore"), "PURGE_PG_RESTORE")
        backup_info = create_backup(database_url, backup_dir, pg_dump, pg_restore)
    query(database_url, build_purge_sql(), psql)
    after = summary(database_url, psql)
    remaining = {key: value for key, value in after.items() if key in SUMMARY_KEYS.values() and value}
    if remaining or after["bookedSlots"] != 0:
        raise PurgeError(f"purge verification failed; remaining data: {remaining or {'bookedSlots': after['bookedSlots']}}")
    return {"before": before, "after": after, "backup": backup_info}


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--environment", choices=["local", "staging", "production"], default="local")
    parser.add_argument("--apply", action="store_true", help="delete rows; without it only count rows")
    parser.add_argument("--allow-staging", action="store_true", help="required to apply to staging")
    parser.add_argument("--confirm-production", action="store_true", help="required to apply to production")
    parser.add_argument("--backup-dir", default="/tmp/clinicq-purge-backup", help="private directory for the pre-purge dump")
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    try:
        if args.apply and args.environment == "staging" and not args.allow_staging:
            raise PurgeError("staging purge requires --allow-staging")
        if args.apply and args.environment == "production" and not args.confirm_production:
            raise PurgeError("production purge requires --confirm-production")
        database_url = os.environ.get("PURGE_DATABASE_URL", "").strip()
        if not database_url:
            raise PurgeError("set PURGE_DATABASE_URL to the target database owner connection string")
        psql = command_parts(os.environ.get("PURGE_PSQL", "psql"), "PURGE_PSQL")
        before = summary(database_url, psql)
        if not args.apply:
            print(json.dumps({"mode": "dry-run", "environment": args.environment, "counts": before}))
            return 0
        result = apply(database_url, args.environment, Path(args.backup_dir))
        print(json.dumps({"mode": "applied", "environment": args.environment, "result": result}))
        return 0
    except PurgeError as error:
        print(f"error: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
