#!/usr/bin/env python3
"""Create, verify and encrypt a PostgreSQL logical backup for Clinicq."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import shlex
import subprocess
import sys
import tempfile
from datetime import datetime, timezone
from pathlib import Path

DEFAULT_OUTPUT_DIR = "backup"
DEFAULT_PG_DUMP = "pg_dump"
DEFAULT_PG_RESTORE = "pg_restore"
DEFAULT_GPG = "gpg"
LOCK_WAIT_TIMEOUT_MS = 60000


class BackupError(RuntimeError):
    pass


def command_parts(value: str, label: str) -> list[str]:
    parts = shlex.split(value)
    if not parts:
        raise BackupError(f"{label} command is empty")
    return parts


def detail(result: subprocess.CompletedProcess) -> str:
    stderr = result.stderr or ""
    if isinstance(stderr, bytes):
        stderr = stderr.decode(errors="replace")
    return stderr.strip()


def run(command: list[str], what: str, **kwargs) -> subprocess.CompletedProcess:
    try:
        return subprocess.run(command, **kwargs)
    except FileNotFoundError as error:
        raise BackupError(f"{what} command not found: {command[0]}") from error


def recipient_fingerprint(gpg: list[str], recipient: str) -> str:
    """Return the fingerprint of the single key that matches the recipient."""
    result = run(
        [*gpg, "--batch", "--with-colons", "--list-keys", recipient],
        "gpg",
        capture_output=True,
        text=True,
    )
    if result.returncode != 0:
        message = "backup recipient key is not present in the GPG keyring"
        if detail(result):
            message += f": {detail(result)}"
        raise BackupError(message)
    for line in (result.stdout or "").splitlines():
        if line.startswith("fpr:"):
            return line.split(":")[9]
    raise BackupError("gpg did not report a fingerprint for the backup recipient")


def read_dump_version(pg_dump: list[str]) -> str:
    result = run([*pg_dump, "--version"], "pg_dump", capture_output=True, text=True)
    if result.returncode != 0:
        raise BackupError(f"pg_dump --version failed: {detail(result)}")
    lines = (result.stdout or "").strip().splitlines()
    return lines[0] if lines else "unknown"


def dump_database(pg_dump: list[str], database_url: str, dump_path: Path) -> None:
    command = [
        *pg_dump,
        "--format=custom",
        "--no-owner",
        "--no-privileges",
        f"--lock-wait-timeout={LOCK_WAIT_TIMEOUT_MS}",
        "--dbname",
        database_url,
    ]
    with dump_path.open("wb") as output:
        result = run(command, "pg_dump", stdout=output, stderr=subprocess.PIPE)
    if result.returncode != 0:
        raise BackupError(f"pg_dump failed: {detail(result)}")
    if dump_path.stat().st_size == 0:
        raise BackupError("pg_dump wrote an empty backup")


def verify_dump(pg_restore: list[str], dump_path: Path) -> None:
    with dump_path.open("rb") as archive:
        result = run(
            [*pg_restore, "--list"],
            "pg_restore",
            stdin=archive,
            capture_output=True,
            text=True,
        )
    if result.returncode != 0:
        raise BackupError(f"pg_restore --list failed: {detail(result)}")
    if not (result.stdout or "").strip():
        raise BackupError("pg_restore --list returned no archive entries")


def encrypt_dump(
    gpg: list[str], recipient: str, dump_path: Path, encrypted_path: Path
) -> None:
    result = run(
        [
            *gpg,
            "--batch",
            "--yes",
            "--trust-model",
            "always",
            "--recipient",
            recipient,
            "--output",
            str(encrypted_path),
            "--encrypt",
            str(dump_path),
        ],
        "gpg",
        capture_output=True,
        text=True,
    )
    if result.returncode != 0:
        raise BackupError(f"gpg encryption failed: {detail(result)}")
    os.chmod(encrypted_path, 0o600)
    if encrypted_path.stat().st_size == 0:
        raise BackupError("gpg wrote an empty encrypted backup")


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def create_backup(
    database_url: str,
    recipient: str,
    output_dir: Path,
    pg_dump: list[str],
    pg_restore: list[str],
    gpg: list[str],
) -> dict:
    """Write one encrypted backup and its manifest into output_dir."""
    if not database_url.strip():
        raise BackupError(
            "set --database-url or BACKUP_DATABASE_URL to a database connection string"
        )
    if not recipient.strip():
        raise BackupError(
            "set --recipient or BACKUP_GPG_RECIPIENT to the backup key fingerprint"
        )

    fingerprint = recipient_fingerprint(gpg, recipient)
    version = read_dump_version(pg_dump)
    output_dir.mkdir(parents=True, exist_ok=True)

    created_at = datetime.now(timezone.utc)
    filename = f"clinicq-{created_at:%Y%m%dT%H%M%SZ}.dump.gpg"
    final_path = output_dir / filename
    encrypted_partial = output_dir / f".{filename}.partial"

    with tempfile.TemporaryDirectory(prefix="clinicq-backup-") as temp:
        dump_path = Path(temp) / "clinicq.dump"
        dump_database(pg_dump, database_url, dump_path)
        dump_bytes = dump_path.stat().st_size
        verify_dump(pg_restore, dump_path)
        try:
            encrypt_dump(gpg, recipient, dump_path, encrypted_partial)
            os.replace(encrypted_partial, final_path)
        except BackupError:
            if encrypted_partial.exists():
                encrypted_partial.unlink()
            if final_path.exists():
                final_path.unlink()
            raise

    manifest = {
        "file": filename,
        "createdAtUtc": created_at.strftime("%Y-%m-%dT%H:%M:%SZ"),
        "sha256": sha256_file(final_path),
        "bytes": final_path.stat().st_size,
        "dumpBytes": dump_bytes,
        "pgDumpVersion": version,
        "encryption": "GPG public-key",
        "recipient": fingerprint,
    }
    manifest_path = output_dir / "manifest.json"
    manifest_partial = output_dir / ".manifest.json.partial"
    manifest_partial.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    os.chmod(manifest_partial, 0o600)
    os.replace(manifest_partial, manifest_path)
    return manifest


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="Dump, verify and encrypt the Clinicq PostgreSQL database."
    )
    parser.add_argument(
        "--database-url",
        default=os.environ.get("BACKUP_DATABASE_URL", ""),
        help="PostgreSQL connection string (default: BACKUP_DATABASE_URL)",
    )
    parser.add_argument(
        "--recipient",
        default=os.environ.get("BACKUP_GPG_RECIPIENT", ""),
        help="GPG recipient key id or fingerprint (default: BACKUP_GPG_RECIPIENT)",
    )
    parser.add_argument(
        "--output-dir",
        default=os.environ.get("BACKUP_OUTPUT_DIR", DEFAULT_OUTPUT_DIR),
        help=f"directory for the encrypted dump and manifest (default: {DEFAULT_OUTPUT_DIR})",
    )
    parser.add_argument(
        "--pg-dump",
        default=os.environ.get("BACKUP_PG_DUMP", DEFAULT_PG_DUMP),
        help=f"pg_dump command, optionally with a container wrapper (default: {DEFAULT_PG_DUMP})",
    )
    parser.add_argument(
        "--pg-restore",
        default=os.environ.get("BACKUP_PG_RESTORE", DEFAULT_PG_RESTORE),
        help=f"pg_restore command, optionally with a container wrapper (default: {DEFAULT_PG_RESTORE})",
    )
    parser.add_argument(
        "--gpg",
        default=os.environ.get("BACKUP_GPG", DEFAULT_GPG),
        help=f"gpg command (default: {DEFAULT_GPG})",
    )
    return parser


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    try:
        manifest = create_backup(
            args.database_url,
            args.recipient,
            Path(args.output_dir),
            command_parts(args.pg_dump, "pg_dump"),
            command_parts(args.pg_restore, "pg_restore"),
            command_parts(args.gpg, "gpg"),
        )
    except BackupError as error:
        print(f"error: {error}", file=sys.stderr)
        return 1
    print(
        f"backup: {Path(args.output_dir) / manifest['file']} "
        f"({manifest['bytes']} bytes, sha256 {manifest['sha256']})"
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
