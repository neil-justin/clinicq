import json
import os
import shutil
import stat
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))

from scripts import backup  # noqa: E402

DATABASE_URL = "postgresql://clinic_reader:database-secret@db.example.invalid:5432/neondb?sslmode=require"
DUMP_BYTES = b"PGDMP\x01\x0e\x00fake-custom-format-archive\n"


def write_tool(path: Path, body: str) -> None:
    path.write_text("#!/usr/bin/env python3\n" + body, encoding="utf-8")
    path.chmod(path.stat().st_mode | stat.S_IXUSR | stat.S_IXGRP | stat.S_IXOTH)


class BackupTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        if not shutil.which("gpg"):
            raise AssertionError("gpg is required for backup tests")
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
                "Clinicq Backup Test <backup@clinicq.invalid>",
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

    @classmethod
    def tearDownClass(cls):
        env = {**os.environ, "GNUPGHOME": str(cls.gnupg_home)}
        subprocess.run(["gpgconf", "--kill", "all"], env=env, capture_output=True)
        cls._gnupg.cleanup()

    def setUp(self):
        patch = mock.patch.dict(os.environ, {"GNUPGHOME": str(self.gnupg_home)})
        patch.start()
        self.addCleanup(patch.stop)

    def make_tools(self, base: Path, dump_mode: str = "ok", restore_mode: str = "ok"):
        dump = base / "pg_dump"
        restore = base / "pg_restore"
        write_tool(
            dump,
            f"""
import sys
if sys.argv[1:] == ["--version"]:
    print("pg_dump (PostgreSQL) 19.0")
    sys.exit(0)
if {dump_mode!r} == "fail":
    print("pg_dump: error: connection to server failed", file=sys.stderr)
    sys.exit(2)
if {dump_mode!r} == "empty":
    sys.exit(0)
sys.stdout.buffer.write({DUMP_BYTES!r})
""",
        )
        write_tool(
            restore,
            f"""
import sys
data = sys.stdin.buffer.read()
if {restore_mode!r} == "fail" or not data.startswith(b"PGDMP"):
    print("pg_restore: error: input file is not a valid archive", file=sys.stderr)
    sys.exit(1)
print("; Archive created at 2026-12-27 19:00:00 UTC")
print("; TOC Entries: 12")
""",
        )
        return [str(dump)], [str(restore)], ["gpg"]

    def output_dir(self) -> Path:
        directory = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, directory, ignore_errors=True)
        return directory

    def test_backup_writes_encrypted_dump_and_manifest(self):
        tools_dir = self.output_dir()
        out = self.output_dir()
        pg_dump, pg_restore, gpg = self.make_tools(tools_dir)

        manifest = backup.create_backup(
            DATABASE_URL, self.recipient, out, pg_dump, pg_restore, gpg
        )

        self.assertEqual(manifest["file"], manifest["file"].rsplit("/", 1)[-1])
        self.assertRegex(manifest["file"], r"^clinicq-\d{8}T\d{6}Z\.dump\.gpg$")
        self.assertEqual(manifest["dumpBytes"], len(DUMP_BYTES))
        self.assertEqual(manifest["pgDumpVersion"], "pg_dump (PostgreSQL) 19.0")
        self.assertEqual(manifest["encryption"], "GPG public-key")
        self.assertEqual(manifest["recipient"], self.recipient)

        encrypted = out / manifest["file"]
        raw = encrypted.read_bytes()
        self.assertNotIn(b"PGDMP", raw)
        self.assertEqual(manifest["bytes"], len(raw))
        self.assertEqual(manifest["sha256"], backup.sha256_file(encrypted))
        self.assertEqual(stat.S_IMODE(encrypted.stat().st_mode), 0o600)

        stored = json.loads((out / "manifest.json").read_text(encoding="utf-8"))
        self.assertEqual(stored, manifest)
        self.assertNotIn(DATABASE_URL, json.dumps(stored))
        self.assertNotIn("database-secret", json.dumps(stored))
        self.assertEqual(sorted(path.name for path in out.iterdir()), sorted([manifest["file"], "manifest.json"]))

        decrypted = subprocess.run(
            ["gpg", "--batch", "--decrypt", str(encrypted)],
            check=True,
            capture_output=True,
        ).stdout
        self.assertEqual(decrypted, DUMP_BYTES)

    def test_missing_configuration_is_rejected(self):
        tools_dir = self.output_dir()
        out = self.output_dir()
        pg_dump, pg_restore, gpg = self.make_tools(tools_dir)

        with self.assertRaisesRegex(backup.BackupError, "BACKUP_DATABASE_URL"):
            backup.create_backup("", self.recipient, out, pg_dump, pg_restore, gpg)
        with self.assertRaisesRegex(backup.BackupError, "BACKUP_GPG_RECIPIENT"):
            backup.create_backup(DATABASE_URL, "", out, pg_dump, pg_restore, gpg)
        self.assertEqual(list(out.iterdir()), [])

    def test_unknown_recipient_fails_before_dump(self):
        tools_dir = self.output_dir()
        out = self.output_dir()
        marker = tools_dir / "dump-called"
        pg_dump, pg_restore, gpg = self.make_tools(tools_dir)
        Path(pg_dump[0]).write_text(
            f"#!/usr/bin/env python3\nopen({str(marker)!r}, 'w').close()\n",
            encoding="utf-8",
        )
        Path(pg_dump[0]).chmod(0o755)

        with self.assertRaisesRegex(backup.BackupError, "recipient key"):
            backup.create_backup(
                DATABASE_URL,
                "0000000000000000000000000000000000000000",
                out,
                pg_dump,
                pg_restore,
                gpg,
            )
        self.assertFalse(marker.exists())
        self.assertEqual(list(out.iterdir()), [])

    def test_dump_failure_leaves_no_backup(self):
        tools_dir = self.output_dir()
        out = self.output_dir()
        pg_dump, pg_restore, gpg = self.make_tools(tools_dir, dump_mode="fail")

        with self.assertRaisesRegex(backup.BackupError, "pg_dump failed") as caught:
            backup.create_backup(
                DATABASE_URL, self.recipient, out, pg_dump, pg_restore, gpg
            )
        self.assertNotIn("database-secret", str(caught.exception))
        self.assertNotIn(DATABASE_URL, str(caught.exception))
        self.assertEqual(list(out.iterdir()), [])

    def test_empty_dump_is_rejected(self):
        tools_dir = self.output_dir()
        out = self.output_dir()
        pg_dump, pg_restore, gpg = self.make_tools(tools_dir, dump_mode="empty")

        with self.assertRaisesRegex(backup.BackupError, "empty backup"):
            backup.create_backup(
                DATABASE_URL, self.recipient, out, pg_dump, pg_restore, gpg
            )
        self.assertEqual(list(out.iterdir()), [])

    def test_unreadable_dump_fails_verification(self):
        tools_dir = self.output_dir()
        out = self.output_dir()
        pg_dump, pg_restore, gpg = self.make_tools(tools_dir, restore_mode="fail")

        with self.assertRaisesRegex(backup.BackupError, "pg_restore --list failed"):
            backup.create_backup(
                DATABASE_URL, self.recipient, out, pg_dump, pg_restore, gpg
            )
        self.assertEqual(list(out.iterdir()), [])

    def test_encryption_failure_leaves_no_partial_files(self):
        tools_dir = self.output_dir()
        out = self.output_dir()
        pg_dump, pg_restore, _ = self.make_tools(tools_dir)
        fake_gpg = tools_dir / "gpg"
        write_tool(
            fake_gpg,
            """
import sys
args = sys.argv[1:]
if "--list-keys" in args:
    print("pub:u:2048:1:ABCD:0:0::::::")
    print("fpr:::::::::ABCDEF:")
    sys.exit(0)
print("gpg: encryption failed", file=sys.stderr)
sys.exit(2)
""",
        )

        with self.assertRaisesRegex(backup.BackupError, "gpg encryption failed"):
            backup.create_backup(
                DATABASE_URL,
                self.recipient,
                out,
                pg_dump,
                pg_restore,
                [str(fake_gpg)],
            )
        self.assertEqual(list(out.iterdir()), [])

    def test_cli_reports_missing_configuration_without_running_tools(self):
        out = self.output_dir()
        env = {
            key: value
            for key, value in os.environ.items()
            if not key.startswith("BACKUP_")
        }
        result = subprocess.run(
            [sys.executable, str(ROOT / "scripts/backup.py"), "--output-dir", str(out)],
            cwd=ROOT,
            env=env,
            capture_output=True,
            text=True,
            check=False,
        )
        self.assertEqual(result.returncode, 1)
        self.assertIn("BACKUP_DATABASE_URL", result.stderr)
        self.assertEqual(list(out.iterdir()), [])

    def test_workflow_applies_the_retention_and_failure_alert_policy(self):
        workflow = (ROOT / ".github/workflows/backup.yml").read_text(encoding="utf-8")
        self.assertIn("scripts/backup.py", workflow)
        self.assertIn("retention-days: 30", workflow)
        self.assertIn("backup-failure", workflow)


if __name__ == "__main__":
    unittest.main()
