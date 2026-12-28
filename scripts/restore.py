#!/usr/bin/env python3
"""Restore and verify a Clinicq PostgreSQL backup into a target database."""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import re
import shlex
import subprocess
import sys
import tempfile
import time
from datetime import datetime, timezone
from pathlib import Path

DEFAULT_BACKUP_DIR = "backup"
DEFAULT_PG_RESTORE = "pg_restore"
DEFAULT_PSQL = "psql"
DEFAULT_GPG = "gpg"
MANIFEST_NAME = "manifest.json"
MANIFEST_TIME_FORMAT = "%Y-%m-%dT%H:%M:%SZ"
MAX_CLOCK_SKEW_SECONDS = 300
SHA256_PATTERN = re.compile(r"^[0-9a-f]{64}$")

VERIFY_SQL = """
SELECT json_build_object(
  'migrations', (SELECT count(*) FROM "__EFMigrationsHistory"),
  'tables', (
    SELECT count(*)
    FROM information_schema.tables
    WHERE table_schema = 'public' AND table_type = 'BASE TABLE'
  ),
  'patients', (SELECT count(*) FROM "Patients"),
  'slots', (SELECT count(*) FROM "Slots"),
  'bookings', (SELECT count(*) FROM "Bookings"),
  'auditLogs', (SELECT count(*) FROM "AuditLogs"),
  'auditTrigger', EXISTS (
    SELECT 1
    FROM pg_trigger t
    JOIN pg_class c ON c.oid = t.tgrelid
    WHERE t.tgname = 'AuditLogs_append_only' AND c.relname = 'AuditLogs'
  ),
  'vectorExtension', EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'vector')
);
""".strip()


class RestoreError(RuntimeError):
    pass


def command_parts(value: str, label: str) -> list[str]:
    parts = shlex.split(value)
    if not parts:
        raise RestoreError(f"{label} command is empty")
    return parts


def detail(result: subprocess.CompletedProcess) -> str:
    stderr = result.stderr or ""
    if isinstance(stderr, bytes):
        stderr = stderr.decode(errors="replace")
    return stderr.strip()


def safe_detail(result: subprocess.CompletedProcess, database_url: str) -> str:
    text = detail(result)
    if database_url:
        text = text.replace(database_url, "<database-url>")
    return text


def run(command: list[str], what: str, **kwargs) -> subprocess.CompletedProcess:
    try:
        return subprocess.run(command, **kwargs)
    except FileNotFoundError as error:
        raise RestoreError(f"{what} command not found: {command[0]}") from error


def utcnow() -> datetime:
    return datetime.now(timezone.utc)


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def read_manifest(backup_dir: Path) -> tuple[dict, Path, datetime]:
    manifest_path = backup_dir / MANIFEST_NAME
    if not manifest_path.is_file():
        raise RestoreError(f"backup manifest not found: {manifest_path}")
    try:
        manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    except json.JSONDecodeError as error:
        raise RestoreError(f"backup manifest is not valid JSON: {manifest_path}") from error
    if not isinstance(manifest, dict):
        raise RestoreError("backup manifest must be a JSON object")

    created_raw = manifest.get("createdAtUtc")
    if not isinstance(created_raw, str) or not created_raw:
        raise RestoreError("backup manifest createdAtUtc is missing or invalid")
    try:
        created_at = datetime.strptime(created_raw, MANIFEST_TIME_FORMAT).replace(
            tzinfo=timezone.utc
        )
    except ValueError as error:
        raise RestoreError("backup manifest createdAtUtc is missing or invalid") from error

    filename = manifest.get("file")
    if not isinstance(filename, str) or not filename:
        raise RestoreError("backup manifest is missing the file name")
    if Path(filename).name != filename or filename in {".", ".."}:
        raise RestoreError("backup manifest file name must stay in the backup directory")

    checksum = manifest.get("sha256")
    if not isinstance(checksum, str) or not SHA256_PATTERN.fullmatch(checksum):
        raise RestoreError("backup manifest sha256 is missing or invalid")

    dump_bytes = manifest.get("dumpBytes")
    if isinstance(dump_bytes, bool) or not isinstance(dump_bytes, int) or dump_bytes <= 0:
        raise RestoreError("backup manifest dumpBytes is missing or invalid")

    encrypted_path = backup_dir / filename
    if not encrypted_path.is_file():
        raise RestoreError(f"encrypted backup not found: {encrypted_path}")
    if encrypted_path.resolve().parent != backup_dir.resolve():
        raise RestoreError("encrypted backup must stay in the backup directory")
    return manifest, encrypted_path, created_at


def decrypt_dump(
    gpg: list[str], encrypted_path: Path, dump_path: Path, expected_bytes: int
) -> None:
    result = run(
        [
            *gpg,
            "--batch",
            "--yes",
            "--output",
            str(dump_path),
            "--decrypt",
            str(encrypted_path),
        ],
        "gpg",
        capture_output=True,
        text=True,
    )
    if result.returncode != 0:
        raise RestoreError(f"gpg decryption failed: {detail(result)}")
    if not dump_path.is_file():
        raise RestoreError("gpg did not write a decrypted dump")
    os.chmod(dump_path, 0o600)
    if dump_path.stat().st_size != expected_bytes:
        raise RestoreError(
            "decrypted dump size "
            f"({dump_path.stat().st_size} bytes) does not match manifest ({expected_bytes} bytes)"
        )


def verify_archive(pg_restore: list[str], dump_path: Path) -> None:
    with dump_path.open("rb") as archive:
        result = run(
            [*pg_restore, "--list"],
            "pg_restore",
            stdin=archive,
            capture_output=True,
            text=True,
        )
    if result.returncode != 0:
        raise RestoreError(f"pg_restore --list failed: {detail(result)}")
    if not (result.stdout or "").strip():
        raise RestoreError("pg_restore --list returned no archive entries")


def reset_public_schema(psql: list[str], database_url: str) -> None:
    result = run(
        [
            *psql,
            "--no-psqlrc",
            "--set",
            "ON_ERROR_STOP=1",
            "--dbname",
            database_url,
            "--command",
            'DROP SCHEMA IF EXISTS public CASCADE; CREATE SCHEMA public;',
        ],
        "psql",
        capture_output=True,
        text=True,
    )
    if result.returncode != 0:
        raise RestoreError(
            "failed to reset the target public schema: "
            + safe_detail(result, database_url)
        )


def restore_dump(pg_restore: list[str], dump_path: Path, database_url: str) -> None:
    with dump_path.open("rb") as archive:
        result = run(
            [
                *pg_restore,
                "--no-owner",
                "--no-privileges",
                "--exit-on-error",
                "--single-transaction",
                "--dbname",
                database_url,
            ],
            "pg_restore",
            stdin=archive,
            capture_output=True,
            text=True,
        )
    if result.returncode != 0:
        raise RestoreError(
            "pg_restore failed: " + safe_detail(result, database_url)
        )


def verify_restore(psql: list[str], database_url: str) -> dict:
    result = run(
        [
            *psql,
            "--no-psqlrc",
            "--tuples-only",
            "--no-align",
            "--set",
            "ON_ERROR_STOP=1",
            "--dbname",
            database_url,
            "--command",
            VERIFY_SQL,
        ],
        "psql",
        capture_output=True,
        text=True,
    )
    if result.returncode != 0:
        raise RestoreError(
            "restore verification query failed: "
            + safe_detail(result, database_url)
        )
    try:
        report = json.loads((result.stdout or "").strip())
    except json.JSONDecodeError as error:
        raise RestoreError("restore verification returned non-JSON output") from error
    if not isinstance(report, dict):
        raise RestoreError("restore verification returned an unexpected result")
    if not isinstance(report.get("migrations"), int) or report["migrations"] <= 0:
        raise RestoreError("restore verification failed: no EF migrations recorded")
    if not isinstance(report.get("tables"), int) or report["tables"] <= 0:
        raise RestoreError("restore verification failed: no public tables")
    if report.get("auditTrigger") is not True:
        raise RestoreError(
            "restore verification failed: AuditLogs append-only trigger is missing"
        )
    if report.get("vectorExtension") is not True:
        raise RestoreError("restore verification failed: vector extension is missing")
    return report


def restore_backup(
    backup_dir: Path,
    database_url: str,
    pg_restore: list[str],
    psql: list[str],
    gpg: list[str],
    replace_existing: bool = False,
) -> dict:
    """Restore one encrypted backup into database_url and verify the result."""
    if not database_url.strip():
        raise RestoreError(
            "set --database-url or RESTORE_DATABASE_URL to the target database connection string"
        )
    restore_started_at = utcnow()
    restore_started = time.monotonic()
    manifest, encrypted_path, backup_created_at = read_manifest(backup_dir)
    if (backup_created_at - restore_started_at).total_seconds() > MAX_CLOCK_SKEW_SECONDS:
        raise RestoreError(
            "backup manifest createdAtUtc is more than "
            f"{MAX_CLOCK_SKEW_SECONDS} seconds in the future"
        )
    actual_checksum = sha256_file(encrypted_path)
    if actual_checksum != manifest["sha256"]:
        raise RestoreError(
            "encrypted backup sha256 does not match the manifest: "
            f"expected {manifest['sha256']}, got {actual_checksum}"
        )

    with tempfile.TemporaryDirectory(prefix="clinicq-restore-") as temp:
        dump_path = Path(temp) / "clinicq.dump"
        decrypt_dump(gpg, encrypted_path, dump_path, manifest["dumpBytes"])
        verify_archive(pg_restore, dump_path)
        if replace_existing:
            reset_public_schema(psql, database_url)
        restore_dump(pg_restore, dump_path, database_url)
    report = verify_restore(psql, database_url)
    report["file"] = manifest["file"]
    report["sha256"] = manifest["sha256"]
    report["backupCreatedAtUtc"] = manifest["createdAtUtc"]
    report["restoreStartedAtUtc"] = restore_started_at.strftime(MANIFEST_TIME_FORMAT)
    report["rtoSeconds"] = round(time.monotonic() - restore_started, 3)
    report["rpoSeconds"] = max(
        0, math.ceil((restore_started_at - backup_created_at).total_seconds())
    )
    return report


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description=(
            "Decrypt, restore and verify a Clinicq PostgreSQL backup into a target database."
        )
    )
    parser.add_argument(
        "--database-url",
        default=os.environ.get("RESTORE_DATABASE_URL", ""),
        help="target PostgreSQL connection string (default: RESTORE_DATABASE_URL)",
    )
    parser.add_argument(
        "--backup-dir",
        default=os.environ.get("RESTORE_BACKUP_DIR", DEFAULT_BACKUP_DIR),
        help=(
            "directory holding manifest.json and the encrypted dump "
            f"(default: {DEFAULT_BACKUP_DIR})"
        ),
    )
    parser.add_argument(
        "--replace-existing",
        action="store_true",
        help="drop and recreate the target public schema before restoring",
    )
    parser.add_argument(
        "--pg-restore",
        default=os.environ.get("RESTORE_PG_RESTORE", DEFAULT_PG_RESTORE),
        help=(
            "pg_restore command, optionally with a container wrapper "
            f"(default: {DEFAULT_PG_RESTORE})"
        ),
    )
    parser.add_argument(
        "--psql",
        default=os.environ.get("RESTORE_PSQL", DEFAULT_PSQL),
        help=f"psql command, optionally with a container wrapper (default: {DEFAULT_PSQL})",
    )
    parser.add_argument(
        "--gpg",
        default=os.environ.get("RESTORE_GPG", DEFAULT_GPG),
        help=f"gpg command (default: {DEFAULT_GPG})",
    )
    return parser


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    try:
        report = restore_backup(
            Path(args.backup_dir),
            args.database_url,
            command_parts(args.pg_restore, "pg_restore"),
            command_parts(args.psql, "psql"),
            command_parts(args.gpg, "gpg"),
            replace_existing=args.replace_existing,
        )
    except RestoreError as error:
        print(f"error: {error}", file=sys.stderr)
        return 1
    print(
        f"restore: verified {report['migrations']} migrations, {report['tables']} tables, "
        f"{report['patients']} patients, {report['slots']} slots, "
        f"{report['bookings']} bookings, {report['auditLogs']} audit rows "
        f"from {report['file']}; RTO {report['rtoSeconds']:.3f}s; "
        f"RPO {report['rpoSeconds']}s (backup created {report['backupCreatedAtUtc']})"
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
