import io
import json
import os
import shutil
import stat
import subprocess
import sys
import tempfile
import unittest
import uuid
from datetime import datetime, timezone
from pathlib import Path
from unittest import mock

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))

from scripts import backup, restore  # noqa: E402

TARGET_URL = "postgresql://clinic_owner:restore-secret@branch.example.invalid:5432/neondb?sslmode=require"
DUMP_BYTES = b"PGDMP\x01\x0e\x00fake-custom-format-archive\n"
POSTGRES_IMAGE = (
    "pgvector/pgvector:pg19@"
    "sha256:982950097fbc56a7e66f3e2a064d767c7421bd58cf879d9ea1e4be403e2bb837"
)
VERIFY_REPORT = {
    "migrations": 28,
    "tables": 22,
    "patients": 2,
    "slots": 3,
    "bookings": 1,
    "auditLogs": 4,
    "auditTrigger": True,
    "vectorExtension": True,
}


def write_tool(path: Path, body: str) -> None:
    path.write_text("#!/usr/bin/env python3\n" + body, encoding="utf-8")
    path.chmod(path.stat().st_mode | stat.S_IXUSR | stat.S_IXGRP | stat.S_IXOTH)


class RestoreTests(unittest.TestCase):
    def temp_dir(self) -> Path:
        directory = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, directory, ignore_errors=True)
        return directory

    def make_backup(
        self,
        base: Path,
        manifest_changes: dict | None = None,
        file_contents: bytes = DUMP_BYTES,
    ) -> tuple[Path, dict]:
        backup_dir = base / "backup"
        backup_dir.mkdir()
        filename = "clinicq-20261228T000000Z.dump.gpg"
        encrypted = backup_dir / filename
        encrypted.write_bytes(file_contents)
        manifest = {
            "file": filename,
            "createdAtUtc": "2026-12-28T00:00:00Z",
            "sha256": backup.sha256_file(encrypted),
            "bytes": len(file_contents),
            "dumpBytes": len(DUMP_BYTES),
            "pgDumpVersion": "pg_dump (PostgreSQL) 19.0",
            "encryption": "GPG public-key",
            "recipient": "A" * 40,
        }
        if manifest_changes:
            manifest.update(manifest_changes)
        (backup_dir / "manifest.json").write_text(
            json.dumps(manifest, indent=2) + "\n", encoding="utf-8"
        )
        return backup_dir, manifest

    def make_tools(
        self,
        base: Path,
        *,
        gpg_mode: str = "ok",
        pg_restore_mode: str = "ok",
        psql_mode: str = "ok",
    ) -> tuple[list[str], list[str], list[str], Path]:
        tools_dir = base / "tools"
        tools_dir.mkdir()
        log_path = base / "calls.jsonl"

        gpg = tools_dir / "gpg"
        write_tool(
            gpg,
            f"""
import shutil, sys
if {gpg_mode!r} == "fail":
    print("gpg: decryption failed: No secret key", file=sys.stderr)
    sys.exit(2)
args = sys.argv[1:]
output = args[args.index("--output") + 1]
shutil.copyfile(args[-1], output)
""",
        )

        pg_restore = tools_dir / "pg_restore"
        write_tool(
            pg_restore,
            f"""
import json, sys
args = sys.argv[1:]
data = sys.stdin.buffer.read()
with open({str(log_path)!r}, "a", encoding="utf-8") as log:
    log.write(json.dumps({{"tool": "pg_restore", "args": args, "bytes": len(data)}}) + "\\n")
if "--list" in args:
    if {pg_restore_mode!r} == "list-fail":
        print("pg_restore: error: input file is not a valid archive", file=sys.stderr)
        sys.exit(1)
    print("; Archive created at 2026-12-28 00:00:00 UTC")
    print("; TOC Entries: 12")
    sys.exit(0)
if {pg_restore_mode!r} == "restore-fail":
    url = args[args.index("--dbname") + 1]
    print("pg_restore: error: connection failed for " + url, file=sys.stderr)
    sys.exit(1)
""",
        )

        psql = tools_dir / "psql"
        write_tool(
            psql,
            f"""
import json, sys
args = sys.argv[1:]
sql = args[args.index("--command") + 1]
with open({str(log_path)!r}, "a", encoding="utf-8") as log:
    log.write(json.dumps({{"tool": "psql", "args": args, "sql": sql}}) + "\\n")
url = args[args.index("--dbname") + 1]
if "DROP SCHEMA" in sql and {psql_mode!r} == "reset-fail":
    print("psql: error: permission denied for database " + url, file=sys.stderr)
    sys.exit(1)
if "json_build_object" in sql:
    report = {VERIFY_REPORT!r}
    if {psql_mode!r} == "verify-fail":
        report = {{**report, "migrations": 0}}
    elif {psql_mode!r} == "verify-no-trigger":
        report = {{**report, "auditTrigger": False}}
    print(json.dumps(report))
""",
        )

        return [str(pg_restore)], [str(psql)], [str(gpg)], log_path

    def calls(self, log_path: Path) -> list[dict]:
        if not log_path.exists():
            return []
        return [
            json.loads(line)
            for line in log_path.read_text(encoding="utf-8").splitlines()
            if line
        ]

    def test_restores_and_verifies_a_backup(self):
        base = self.temp_dir()
        backup_dir, manifest = self.make_backup(base)
        pg_restore, psql, gpg, log_path = self.make_tools(base)

        report = restore.restore_backup(
            backup_dir, TARGET_URL, pg_restore, psql, gpg, replace_existing=False
        )

        self.assertEqual(report["file"], manifest["file"])
        self.assertEqual(report["migrations"], 28)
        self.assertEqual(report["patients"], 2)
        self.assertEqual(report["auditTrigger"], True)
        self.assertNotIn("restore-secret", json.dumps(report))
        self.assertNotIn(TARGET_URL, json.dumps(report))

        calls = self.calls(log_path)
        self.assertEqual([call["tool"] for call in calls], ["pg_restore", "pg_restore", "psql"])
        self.assertIn("--list", calls[0]["args"])
        self.assertEqual(calls[0]["bytes"], len(DUMP_BYTES))
        restore_args = calls[1]["args"]
        self.assertIn("--no-owner", restore_args)
        self.assertIn("--no-privileges", restore_args)
        self.assertIn("--exit-on-error", restore_args)
        self.assertIn("--single-transaction", restore_args)
        self.assertIn(TARGET_URL, restore_args)
        self.assertNotIn("--clean", restore_args)
        self.assertEqual(calls[1]["bytes"], len(DUMP_BYTES))
        self.assertIn("json_build_object", calls[2]["sql"])

    def test_report_measures_rto_and_rpo(self):
        base = self.temp_dir()
        backup_dir, manifest = self.make_backup(base)
        pg_restore, psql, gpg, _ = self.make_tools(base)
        restore_started = datetime(2026, 12, 28, 2, 0, 0, tzinfo=timezone.utc)

        with (
            mock.patch.object(restore, "utcnow", return_value=restore_started),
            mock.patch.object(restore.time, "monotonic", side_effect=[10.0, 14.25]),
        ):
            report = restore.restore_backup(
                backup_dir, TARGET_URL, pg_restore, psql, gpg
            )

        self.assertEqual(report["rtoSeconds"], 4.25)
        self.assertEqual(report["rpoSeconds"], 7200)
        self.assertEqual(report["backupCreatedAtUtc"], manifest["createdAtUtc"])
        self.assertEqual(report["restoreStartedAtUtc"], "2026-12-28T02:00:00Z")
        self.assertNotIn("restore-secret", json.dumps(report))
        self.assertNotIn(TARGET_URL, json.dumps(report))

    def test_future_backup_timestamp_clamps_rpo_to_zero(self):
        base = self.temp_dir()
        backup_dir, _ = self.make_backup(base)
        pg_restore, psql, gpg, _ = self.make_tools(base)
        restore_started = datetime(2026, 12, 27, 23, 59, 0, tzinfo=timezone.utc)

        with (
            mock.patch.object(restore, "utcnow", return_value=restore_started),
            mock.patch.object(restore.time, "monotonic", side_effect=[1.0, 2.0]),
        ):
            report = restore.restore_backup(
                backup_dir, TARGET_URL, pg_restore, psql, gpg
            )

        self.assertEqual(report["rpoSeconds"], 0)

    def test_future_timestamp_beyond_clock_skew_is_rejected(self):
        base = self.temp_dir()
        backup_dir, _ = self.make_backup(base)
        pg_restore, psql, gpg, log_path = self.make_tools(base)
        restore_started = datetime(2026, 12, 27, 23, 54, 0, tzinfo=timezone.utc)

        with mock.patch.object(restore, "utcnow", return_value=restore_started):
            with self.assertRaisesRegex(restore.RestoreError, "in the future"):
                restore.restore_backup(backup_dir, TARGET_URL, pg_restore, psql, gpg)
        self.assertEqual(self.calls(log_path), [])

    def test_rpo_rounds_up_fractional_seconds(self):
        base = self.temp_dir()
        backup_dir, _ = self.make_backup(base)
        pg_restore, psql, gpg, _ = self.make_tools(base)
        restore_started = datetime(2026, 12, 28, 0, 0, 0, 900000, tzinfo=timezone.utc)

        with (
            mock.patch.object(restore, "utcnow", return_value=restore_started),
            mock.patch.object(restore.time, "monotonic", side_effect=[1.0, 2.0]),
        ):
            report = restore.restore_backup(
                backup_dir, TARGET_URL, pg_restore, psql, gpg
            )

        self.assertEqual(report["rpoSeconds"], 1)

    def test_missing_manifest_timestamp_is_rejected(self):
        base = self.temp_dir()
        backup_dir = base / "backup"
        backup_dir.mkdir()
        pg_restore, psql, gpg, log_path = self.make_tools(base)
        manifest = {
            "file": "clinicq-20261228T000000Z.dump.gpg",
            "sha256": "0" * 64,
            "dumpBytes": len(DUMP_BYTES),
        }
        (backup_dir / manifest["file"]).write_bytes(DUMP_BYTES)
        (backup_dir / "manifest.json").write_text(json.dumps(manifest), encoding="utf-8")

        with self.assertRaisesRegex(restore.RestoreError, "createdAtUtc"):
            restore.restore_backup(backup_dir, TARGET_URL, pg_restore, psql, gpg)
        self.assertEqual(self.calls(log_path), [])

    def test_invalid_manifest_timestamp_is_rejected(self):
        base = self.temp_dir()
        backup_dir, _ = self.make_backup(base, {"createdAtUtc": "yesterday"})
        pg_restore, psql, gpg, log_path = self.make_tools(base)

        with self.assertRaisesRegex(restore.RestoreError, "createdAtUtc"):
            restore.restore_backup(backup_dir, TARGET_URL, pg_restore, psql, gpg)
        self.assertEqual(self.calls(log_path), [])

    def test_cli_prints_measured_recovery_objectives(self):
        base = self.temp_dir()
        backup_dir, manifest = self.make_backup(base)
        pg_restore, psql, gpg, _ = self.make_tools(base)
        restore_started = datetime(2026, 12, 28, 2, 0, 0, tzinfo=timezone.utc)
        stdout = io.StringIO()

        with (
            mock.patch.object(restore, "utcnow", return_value=restore_started),
            mock.patch.object(restore.time, "monotonic", side_effect=[5.0, 8.5]),
            mock.patch("sys.stdout", stdout),
        ):
            exit_code = restore.main(
                [
                    "--backup-dir",
                    str(backup_dir),
                    "--database-url",
                    TARGET_URL,
                    "--pg-restore",
                    pg_restore[0],
                    "--psql",
                    psql[0],
                    "--gpg",
                    gpg[0],
                ]
            )

        self.assertEqual(exit_code, 0)
        output = stdout.getvalue()
        self.assertIn("RTO 3.500s", output)
        self.assertIn("RPO 7200s", output)
        self.assertIn(manifest["file"], output)

    def test_replace_existing_resets_schema_before_restoring(self):
        base = self.temp_dir()
        backup_dir, _ = self.make_backup(base)
        pg_restore, psql, gpg, log_path = self.make_tools(base)

        restore.restore_backup(
            backup_dir, TARGET_URL, pg_restore, psql, gpg, replace_existing=True
        )

        calls = self.calls(log_path)
        self.assertEqual(
            [call["tool"] for call in calls],
            ["pg_restore", "psql", "pg_restore", "psql"],
        )
        self.assertIn("DROP SCHEMA IF EXISTS public CASCADE", calls[1]["sql"])
        self.assertIn("CREATE SCHEMA public", calls[1]["sql"])
        self.assertIn("--single-transaction", calls[2]["args"])

    def test_missing_target_url_is_rejected_before_running_tools(self):
        base = self.temp_dir()
        backup_dir, _ = self.make_backup(base)
        pg_restore, psql, gpg, log_path = self.make_tools(base)

        with self.assertRaisesRegex(restore.RestoreError, "RESTORE_DATABASE_URL"):
            restore.restore_backup(backup_dir, "", pg_restore, psql, gpg)
        self.assertEqual(self.calls(log_path), [])

    def test_missing_manifest_is_rejected(self):
        base = self.temp_dir()
        backup_dir = base / "empty"
        backup_dir.mkdir()
        pg_restore, psql, gpg, log_path = self.make_tools(base)

        with self.assertRaisesRegex(restore.RestoreError, "manifest not found"):
            restore.restore_backup(backup_dir, TARGET_URL, pg_restore, psql, gpg)
        self.assertEqual(self.calls(log_path), [])

    def test_manifest_file_name_must_stay_in_backup_directory(self):
        base = self.temp_dir()
        backup_dir, _ = self.make_backup(base, {"file": "../escape.dump.gpg"})
        pg_restore, psql, gpg, log_path = self.make_tools(base)

        with self.assertRaisesRegex(restore.RestoreError, "backup directory"):
            restore.restore_backup(backup_dir, TARGET_URL, pg_restore, psql, gpg)
        self.assertEqual(self.calls(log_path), [])

    def test_checksum_mismatch_stops_before_decrypting(self):
        base = self.temp_dir()
        backup_dir, _ = self.make_backup(base)
        encrypted = backup_dir / "clinicq-20261228T000000Z.dump.gpg"
        encrypted.write_bytes(encrypted.read_bytes() + b"tampered")
        pg_restore, psql, gpg, log_path = self.make_tools(base)

        with self.assertRaisesRegex(restore.RestoreError, "sha256 does not match"):
            restore.restore_backup(backup_dir, TARGET_URL, pg_restore, psql, gpg)
        self.assertEqual(self.calls(log_path), [])

    def test_decryption_failure_stops_before_restore(self):
        base = self.temp_dir()
        backup_dir, _ = self.make_backup(base)
        pg_restore, psql, gpg, log_path = self.make_tools(base, gpg_mode="fail")

        with self.assertRaisesRegex(restore.RestoreError, "gpg decryption failed"):
            restore.restore_backup(backup_dir, TARGET_URL, pg_restore, psql, gpg)
        self.assertEqual(self.calls(log_path), [])

    def test_decrypted_size_must_match_manifest(self):
        base = self.temp_dir()
        backup_dir, _ = self.make_backup(base, {"dumpBytes": len(DUMP_BYTES) + 5})
        pg_restore, psql, gpg, log_path = self.make_tools(base)

        with self.assertRaisesRegex(restore.RestoreError, "does not match manifest"):
            restore.restore_backup(backup_dir, TARGET_URL, pg_restore, psql, gpg)
        self.assertEqual(self.calls(log_path), [])

    def test_archive_check_failure_stops_before_restore(self):
        base = self.temp_dir()
        backup_dir, _ = self.make_backup(base)
        pg_restore, psql, gpg, log_path = self.make_tools(base, pg_restore_mode="list-fail")

        with self.assertRaisesRegex(restore.RestoreError, "pg_restore --list failed"):
            restore.restore_backup(backup_dir, TARGET_URL, pg_restore, psql, gpg)
        calls = self.calls(log_path)
        self.assertEqual([call["tool"] for call in calls], ["pg_restore"])
        self.assertIn("--list", calls[0]["args"])

    def test_restore_failure_is_reported_without_the_connection_string(self):
        base = self.temp_dir()
        backup_dir, _ = self.make_backup(base)
        pg_restore, psql, gpg, log_path = self.make_tools(
            base, pg_restore_mode="restore-fail"
        )

        with self.assertRaisesRegex(restore.RestoreError, "pg_restore failed") as caught:
            restore.restore_backup(backup_dir, TARGET_URL, pg_restore, psql, gpg)
        self.assertNotIn("restore-secret", str(caught.exception))
        self.assertNotIn(TARGET_URL, str(caught.exception))
        self.assertNotIn("psql", [call["tool"] for call in self.calls(log_path)])

    def test_schema_reset_failure_is_reported_without_the_connection_string(self):
        base = self.temp_dir()
        backup_dir, _ = self.make_backup(base)
        pg_restore, psql, gpg, log_path = self.make_tools(base, psql_mode="reset-fail")

        with self.assertRaisesRegex(restore.RestoreError, "reset the target public schema") as caught:
            restore.restore_backup(
                backup_dir, TARGET_URL, pg_restore, psql, gpg, replace_existing=True
            )
        self.assertNotIn("restore-secret", str(caught.exception))
        self.assertNotIn(TARGET_URL, str(caught.exception))
        self.assertEqual(
            [call["tool"] for call in self.calls(log_path)],
            ["pg_restore", "psql"],
        )

    def test_verification_requires_migration_history(self):
        base = self.temp_dir()
        backup_dir, _ = self.make_backup(base)
        pg_restore, psql, gpg, _ = self.make_tools(base, psql_mode="verify-fail")

        with self.assertRaisesRegex(restore.RestoreError, "no EF migrations recorded"):
            restore.restore_backup(backup_dir, TARGET_URL, pg_restore, psql, gpg)

    def test_verification_requires_the_audit_trigger(self):
        base = self.temp_dir()
        backup_dir, _ = self.make_backup(base)
        pg_restore, psql, gpg, _ = self.make_tools(base, psql_mode="verify-no-trigger")

        with self.assertRaisesRegex(restore.RestoreError, "append-only trigger is missing"):
            restore.restore_backup(backup_dir, TARGET_URL, pg_restore, psql, gpg)

    def test_cli_reports_missing_configuration_without_running_tools(self):
        env = {
            key: value
            for key, value in os.environ.items()
            if not key.startswith("RESTORE_")
        }
        result = subprocess.run(
            [sys.executable, str(ROOT / "scripts/restore.py")],
            cwd=ROOT,
            env=env,
            capture_output=True,
            text=True,
            check=False,
        )
        self.assertEqual(result.returncode, 1)
        self.assertIn("RESTORE_DATABASE_URL", result.stderr)

    def test_reminder_workflow_schedules_the_monthly_restore_drill(self):
        workflow = (ROOT / ".github/workflows/restore.yml").read_text(encoding="utf-8")
        self.assertIn("schedule:", workflow)
        self.assertIn("workflow_dispatch:", workflow)
        self.assertIn("restore-drill", workflow)
        self.assertIn("docs/runbooks/backups.md#monthly-restore-drill", workflow)
        self.assertIn("RTO", workflow)
        self.assertIn("RPO", workflow)
        self.assertNotIn("secrets.", workflow)


class RestoreDatabaseTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        if not shutil.which("docker"):
            raise AssertionError("docker is required for restore database tests")
        if not shutil.which("gpg"):
            raise AssertionError("gpg is required for restore database tests")

        cls._gnupg = tempfile.TemporaryDirectory()
        cls.gnupg_home = Path(cls._gnupg.name)
        cls.gnupg_home.chmod(0o700)
        env = {**os.environ, "GNUPGHOME": str(cls.gnupg_home)}
        subprocess.run(
            [
                "gpg",
                "--batch",
                "--pinentry-mode",
                "loopback",
                "--passphrase",
                "",
                "--quick-generate-key",
                "Clinicq Restore Test <restore@clinicq.invalid>",
                "rsa2048",
                "sign,encr",
                "never",
            ],
            env=env,
            check=True,
            capture_output=True,
        )
        listed = subprocess.run(
            ["gpg", "--batch", "--with-colons", "--list-keys"],
            env=env,
            check=True,
            capture_output=True,
            text=True,
        )
        cls.recipient = next(
            line.split(":")[9]
            for line in listed.stdout.splitlines()
            if line.startswith("fpr:")
        )

        cls.container = f"clinicq-restore-test-{uuid.uuid4().hex[:8]}"
        subprocess.run(
            [
                "docker",
                "run",
                "--rm",
                "--detach",
                "--name",
                cls.container,
                "--env",
                "POSTGRES_USER=clinic",
                "--env",
                "POSTGRES_PASSWORD=clinic",
                "--env",
                "POSTGRES_DB=source",
                "--publish",
                "127.0.0.1:0:5432",
                POSTGRES_IMAGE,
            ],
            check=True,
            capture_output=True,
            text=True,
        )
        for _ in range(60):
            ready = subprocess.run(
                [
                    "docker",
                    "exec",
                    cls.container,
                    "pg_isready",
                    "-h",
                    "127.0.0.1",
                    "-U",
                    "clinic",
                    "-d",
                    "source",
                ],
                capture_output=True,
                check=False,
            )
            if ready.returncode == 0:
                break
            import time

            time.sleep(0.5)
        else:
            cls._tear_down_container()
            raise AssertionError("Postgres restore test container did not become ready")

        published = subprocess.run(
            ["docker", "port", cls.container, "5432/tcp"],
            check=True,
            capture_output=True,
            text=True,
        ).stdout.strip()
        cls.port = published.rsplit(":", 1)[-1]
        cls.source_url = f"postgresql://clinic:clinic@127.0.0.1:{cls.port}/source"
        cls.psql = ["docker", "run", "--rm", "--network", "host", POSTGRES_IMAGE, "psql"]
        cls.pg_restore = [
            "docker",
            "run",
            "--rm",
            "--interactive",
            "--network",
            "host",
            POSTGRES_IMAGE,
            "pg_restore",
        ]
        cls.pg_dump = [
            "docker",
            "run",
            "--rm",
            "--network",
            "host",
            POSTGRES_IMAGE,
            "pg_dump",
        ]

        cls.sql(cls.source_url, cls.schema_sql())
        cls.backup_dir = Path(tempfile.mkdtemp())
        with mock.patch.dict(os.environ, {"GNUPGHOME": str(cls.gnupg_home)}):
            cls.manifest = backup.create_backup(
                cls.source_url,
                cls.recipient,
                cls.backup_dir,
                cls.pg_dump,
                cls.pg_restore,
                ["gpg"],
            )

    @classmethod
    def tearDownClass(cls):
        env = {**os.environ, "GNUPGHOME": str(cls.gnupg_home)}
        subprocess.run(["gpgconf", "--kill", "all"], env=env, capture_output=True)
        cls._tear_down_container()
        cls._gnupg.cleanup()
        shutil.rmtree(cls.backup_dir, ignore_errors=True)

    @classmethod
    def _tear_down_container(cls):
        subprocess.run(["docker", "rm", "--force", cls.container], capture_output=True)

    @classmethod
    def sql(cls, database_url: str, query: str, *, check: bool = True) -> str:
        result = subprocess.run(
            [
                *cls.psql,
                "--no-psqlrc",
                "--set",
                "ON_ERROR_STOP=1",
                "--tuples-only",
                "--no-align",
                "--dbname",
                database_url,
                "--command",
                query,
            ],
            capture_output=True,
            text=True,
            check=False,
        )
        if check and result.returncode != 0:
            raise AssertionError(f"psql failed: {result.stderr}")
        return result.stdout.strip()

    @staticmethod
    def schema_sql() -> str:
        return """
CREATE EXTENSION IF NOT EXISTS vector;
CREATE TABLE "__EFMigrationsHistory" (
    "MigrationId" text PRIMARY KEY,
    "ProductVersion" text NOT NULL
);
INSERT INTO "__EFMigrationsHistory" VALUES
    ('20261210065416_InitialClinicSchema', '10.0.0'),
    ('20261221120032_AddAuditLogs', '10.0.0');
CREATE TABLE "Patients" ("Id" uuid PRIMARY KEY, "Name" text NOT NULL);
CREATE TABLE "Doctors" ("Id" uuid PRIMARY KEY, "Name" text NOT NULL);
CREATE TABLE "Services" ("Id" uuid PRIMARY KEY, "Name" text NOT NULL);
CREATE TABLE "Slots" ("Id" uuid PRIMARY KEY, "DoctorId" uuid NOT NULL);
CREATE TABLE "Bookings" (
    "Id" uuid PRIMARY KEY,
    "SlotId" uuid NOT NULL,
    "SlotStartsAtUtc" timestamptz NOT NULL
);
CREATE TABLE "AuditLogs" (
    "Id" uuid PRIMARY KEY,
    "OccurredAtUtc" timestamptz NOT NULL,
    "Action" text NOT NULL
);
CREATE FUNCTION prevent_audit_log_mutation() RETURNS trigger AS $$
BEGIN
    RAISE EXCEPTION 'AuditLogs is append-only';
END;
$$ LANGUAGE plpgsql;
CREATE TRIGGER "AuditLogs_append_only"
BEFORE UPDATE OR DELETE ON "AuditLogs"
FOR EACH ROW EXECUTE FUNCTION prevent_audit_log_mutation();
INSERT INTO "Patients" VALUES
    ('11111111-1111-1111-1111-111111111111', 'Test One'),
    ('22222222-2222-2222-2222-222222222222', 'Test Two');
INSERT INTO "Slots" VALUES
    ('33333333-3333-3333-3333-333333333331', '44444444-4444-4444-4444-444444444444'),
    ('33333333-3333-3333-3333-333333333332', '44444444-4444-4444-4444-444444444444'),
    ('33333333-3333-3333-3333-333333333333', '44444444-4444-4444-4444-444444444444');
INSERT INTO "Bookings" VALUES
    ('55555555-5555-5555-5555-555555555551', '33333333-3333-3333-3333-333333333331', '2027-01-05T09:00:00Z'),
    ('55555555-5555-5555-5555-555555555552', '33333333-3333-3333-3333-333333333332', '2027-01-05T10:00:00Z');
INSERT INTO "AuditLogs" VALUES
    ('66666666-6666-6666-6666-666666666661', '2026-12-27T10:00:00Z', 'booking.created'),
    ('66666666-6666-6666-6666-666666666662', '2026-12-27T11:00:00Z', 'booking.cancelled');
""".strip()

    def setUp(self):
        patch = mock.patch.dict(os.environ, {"GNUPGHOME": str(self.gnupg_home)})
        patch.start()
        self.addCleanup(patch.stop)

    def create_target(self) -> str:
        name = f"target_{uuid.uuid4().hex[:10]}"
        self.sql(self.source_url, f'CREATE DATABASE "{name}"')
        url = f"postgresql://clinic:clinic@127.0.0.1:{self.port}/{name}"
        self.addCleanup(
            lambda: self.sql(self.source_url, f'DROP DATABASE IF EXISTS "{name}" WITH (FORCE)', check=False)
        )
        return url

    def restore_target(self, target_url: str, *, replace_existing: bool) -> dict:
        return restore.restore_backup(
            self.backup_dir,
            target_url,
            self.pg_restore,
            self.psql,
            ["gpg"],
            replace_existing=replace_existing,
        )

    def test_restore_into_empty_database_verifies_backup(self):
        target = self.create_target()

        report = self.restore_target(target, replace_existing=False)

        self.assertEqual(report["file"], self.manifest["file"])
        self.assertEqual(report["migrations"], 2)
        self.assertEqual(report["patients"], 2)
        self.assertEqual(report["slots"], 3)
        self.assertEqual(report["bookings"], 2)
        self.assertEqual(report["auditLogs"], 2)
        self.assertTrue(report["auditTrigger"])
        self.assertTrue(report["vectorExtension"])
        self.assertEqual(self.sql(target, 'SELECT count(*) FROM "Patients"'), "2")

    def test_restore_after_bad_delete_restores_all_rows(self):
        target = self.create_target()
        self.restore_target(target, replace_existing=False)
        self.sql(target, 'DELETE FROM "Bookings"; DELETE FROM "Patients";')
        self.assertEqual(self.sql(target, 'SELECT count(*) FROM "Patients"'), "0")

        report = self.restore_target(target, replace_existing=True)

        self.assertEqual(report["patients"], 2)
        self.assertEqual(report["bookings"], 2)
        self.assertEqual(self.sql(target, 'SELECT count(*) FROM "Patients"'), "2")
        self.assertEqual(self.sql(target, 'SELECT count(*) FROM "Bookings"'), "2")

    def test_restore_after_bad_migration_resets_schema_and_history(self):
        target = self.create_target()
        self.restore_target(target, replace_existing=False)
        self.sql(
            target,
            """
CREATE TABLE "BadMigration" ("Id" int);
ALTER TABLE "Patients" ADD COLUMN "BadColumn" text;
DROP TABLE "AuditLogs";
DELETE FROM "__EFMigrationsHistory"
    WHERE "MigrationId" = '20261221120032_AddAuditLogs';
""",
        )
        self.assertEqual(
            self.sql(target, "SELECT count(*) FROM \"__EFMigrationsHistory\""), "1"
        )
        self.assertEqual(
            self.sql(target, "SELECT to_regclass('public.\"BadMigration\"') IS NOT NULL"),
            "t",
        )

        report = self.restore_target(target, replace_existing=True)

        self.assertEqual(report["migrations"], 2)
        self.assertTrue(report["auditTrigger"])
        self.assertEqual(
            self.sql(target, "SELECT count(*) FROM \"__EFMigrationsHistory\""), "2"
        )
        self.assertEqual(
            self.sql(target, "SELECT to_regclass('public.\"BadMigration\"') IS NULL"),
            "t",
        )
        self.assertEqual(
            self.sql(
                target,
                """
SELECT NOT EXISTS (
    SELECT 1
    FROM information_schema.columns
    WHERE table_name = 'Patients' AND column_name = 'BadColumn'
)
""",
            ),
            "t",
        )
        self.assertEqual(self.sql(target, 'SELECT count(*) FROM "AuditLogs"'), "2")
        self.assertTrue(report["vectorExtension"])


if __name__ == "__main__":
    unittest.main()
