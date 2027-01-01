import hashlib
import json
import os
import shutil
import stat
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))

from scripts import seed_demo  # noqa: E402

EMAIL = "demo.patient@example.test"
PATIENT_ID = "11111111-1111-4111-8111-111111111111"
DATABASE_URL = "postgresql://owner:database-secret@db.example.invalid:5432/neondb?sslmode=require"
DUMP_BYTES = b"PGDMP\x01\x0e\x00fake-custom-format-archive\n"


def write_tool(path: Path, body: str) -> None:
    path.write_text("#!/usr/bin/env python3\n" + body, encoding="utf-8")
    path.chmod(path.stat().st_mode | stat.S_IXUSR | stat.S_IXGRP | stat.S_IXOTH)


def expected_summary():
    return {
        **seed_demo.EXPECTED_COUNTS,
        "ledger": 12,
        "paymentsByStatus": seed_demo.EXPECTED_PAYMENT_MIX,
        "backup": None,
    }


class PlanTests(unittest.TestCase):
    def test_plan_matches_the_documented_rich_dataset(self):
        plan = seed_demo.build_plan(EMAIL)

        self.assertEqual(len(plan.doctors), 4)
        self.assertTrue(all(doctor["specialty"] for doctor in plan.doctors))
        self.assertTrue(all(doctor["bio"] for doctor in plan.doctors))
        self.assertTrue(all(doctor["photo_url"].startswith("/doctors/") for doctor in plan.doctors))
        self.assertEqual(len(plan.services), 4)
        self.assertEqual(len(plan.slots), 1200)
        self.assertEqual(len(plan.bookings), 18)
        self.assertEqual(len(plan.waitlist), 3)
        self.assertEqual(len(plan.payments), 13)
        statuses = {}
        for payment in plan.payments:
            statuses[payment["status"]] = statuses.get(payment["status"], 0) + 1
        self.assertEqual(statuses, seed_demo.EXPECTED_PAYMENT_MIX)
        self.assertEqual(len({slot["id"] for slot in plan.slots}), 1200)
        self.assertTrue(any(slot["starts_at"].startswith("2027-01-02T") for slot in plan.slots))
        self.assertEqual(len({booking["slot_id"] for booking in plan.bookings}), 18)
        self.assertEqual(len({row["id"] for row in plan.payments}), 13)

    def test_plan_is_deterministic_and_scoped_to_the_email(self):
        first = seed_demo.build_plan(EMAIL)
        second = seed_demo.build_plan(EMAIL.upper())
        other = seed_demo.build_plan("other.patient@example.test")

        self.assertEqual(first.bookings, second.bookings)
        self.assertEqual(first.payments, second.payments)
        self.assertEqual(first.waitlist, second.waitlist)
        self.assertEqual(first.doctors, second.doctors)
        self.assertEqual(first.slots, second.slots)
        self.assertNotEqual(
            [booking["id"] for booking in first.bookings],
            [booking["id"] for booking in other.bookings],
        )
        self.assertNotEqual(
            [payment["id"] for payment in first.payments],
            [payment["id"] for payment in other.payments],
        )

    def test_generated_sql_is_idempotent_and_does_not_embed_the_email(self):
        plan = seed_demo.build_plan(EMAIL)
        sql = seed_demo.build_sql(plan, PATIENT_ID)

        self.assertIn("BEGIN;", sql)
        self.assertIn("COMMIT;", sql)
        self.assertNotIn(EMAIL, sql)
        self.assertGreaterEqual(sql.count("ON CONFLICT"), 7)
        self.assertIn("DO $seedcheck$", sql)
        self.assertIn(PATIENT_ID, sql)
        for column in ['"Specialty"', '"Bio"', '"PhotoUrl"']:
            self.assertIn(column, sql)
        self.assertIn('/doctors/dr-maria-santos.jpg', sql)

    def test_generated_sql_uses_maya_and_no_fake_provider_sessions(self):
        plan = seed_demo.build_plan(EMAIL)
        sql = seed_demo.build_sql(plan, PATIENT_ID)
        self.assertIn("'maya'", sql)
        self.assertNotIn("'fake'", sql)
        self.assertNotIn("seed_sess_", sql)

    def test_generated_sql_rejects_a_non_uuid_patient_id(self):
        plan = seed_demo.build_plan(EMAIL)

        with self.assertRaises(seed_demo.SeedError):
            seed_demo.build_sql(plan, "not-a-uuid")


class GuardTests(unittest.TestCase):
    def test_staging_apply_requires_the_allow_flag(self):
        with mock.patch.object(seed_demo, "find_patient_id", side_effect=AssertionError("must stop")):
            code = seed_demo.main(
                ["--email", EMAIL, "--environment", "staging", "--apply"]
            )

        self.assertEqual(code, 1)

    def test_production_apply_requires_confirmation(self):
        with mock.patch.object(seed_demo, "find_patient_id", side_effect=AssertionError("must stop")):
            code = seed_demo.main(
                ["--email", EMAIL, "--environment", "production", "--apply"]
            )

        self.assertEqual(code, 1)

    def test_missing_database_url_fails_without_calling_psql(self):
        with mock.patch.dict(os.environ, {}, clear=True):
            code = seed_demo.main(["--email", EMAIL, "--apply"])

        self.assertEqual(code, 1)

    def test_dry_run_reports_plan_without_applying(self):
        with mock.patch.object(seed_demo, "find_patient_id", return_value=PATIENT_ID):
            with mock.patch.object(seed_demo, "apply", side_effect=AssertionError("must not apply")):
                with mock.patch.dict(os.environ, {"SEED_DATABASE_URL": DATABASE_URL}):
                    code = seed_demo.main(["--email", EMAIL])

        self.assertEqual(code, 0)

    def test_apply_backs_up_before_writing_for_production(self):
        plan = seed_demo.build_plan(EMAIL)
        events = []

        def fake_query(database_url, sql, psql, extra=None):
            if "json_build_object" in sql:
                events.append("summary")
                return json.dumps(expected_summary())
            events.append("seed")
            return ""

        def fake_backup(database_url, backup_dir, pg_dump, pg_restore):
            events.append("backup")
            return {"path": "backup/seed-test.dump", "bytes": 10, "sha256": "abc"}

        with mock.patch.object(seed_demo, "find_patient_id", return_value=PATIENT_ID):
            with mock.patch.object(seed_demo, "query", side_effect=fake_query):
                with mock.patch.object(seed_demo, "create_backup", side_effect=fake_backup):
                    with mock.patch.dict(
                        os.environ,
                        {"SEED_DATABASE_URL": DATABASE_URL, "SEED_PSQL": "psql"},
                    ):
                        code = seed_demo.main(
                            [
                                "--email",
                                EMAIL,
                                "--environment",
                                "production",
                                "--apply",
                                "--confirm-production",
                            ]
                        )

        self.assertEqual(code, 0)
        self.assertEqual(events, ["backup", "seed", "summary"])

    def test_apply_refuses_to_claim_success_when_counts_do_not_match(self):
        plan = seed_demo.build_plan(EMAIL)
        wrong = expected_summary()
        wrong["bookings"] = 17

        def fake_query(database_url, sql, psql, extra=None):
            if "json_build_object" in sql:
                return json.dumps(wrong)
            return ""

        with mock.patch.object(seed_demo, "query", side_effect=fake_query):
            with mock.patch.dict(os.environ, {"SEED_DATABASE_URL": DATABASE_URL}):
                with self.assertRaises(seed_demo.SeedError):
                    seed_demo.apply(DATABASE_URL, PATIENT_ID, plan, "local", Path("backup"))


class BackupTests(unittest.TestCase):
    def make_tools(self, base: Path, fail: bool = False):
        dump = base / "pg_dump"
        restore = base / "pg_restore"
        write_tool(
            dump,
            f"""
import sys
url = sys.argv[sys.argv.index("--dbname") + 1] if "--dbname" in sys.argv else ""
if {fail!r}:
    print(f"pg_dump: could not connect to {{url}}", file=sys.stderr)
    sys.exit(2)
sys.stdout.buffer.write({DUMP_BYTES!r})
""",
        )
        write_tool(
            restore,
            """
import sys
data = sys.stdin.buffer.read()
if not data.startswith(b"PGDMP"):
    print("pg_restore: invalid archive", file=sys.stderr)
    sys.exit(1)
print("; TOC Entries: 12")
""",
        )
        return [str(dump)], [str(restore)]

    def output_dir(self) -> Path:
        directory = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, directory, ignore_errors=True)
        return directory

    def test_backup_verifies_archive_and_keeps_private_file(self):
        tools = self.output_dir()
        backup_dir = self.output_dir() / "backup"
        pg_dump, pg_restore = self.make_tools(tools)

        info = seed_demo.create_backup(DATABASE_URL, backup_dir, pg_dump, pg_restore)

        path = Path(info["path"])
        self.assertTrue(path.is_file())
        self.assertEqual(path.stat().st_mode & 0o777, 0o600)
        self.assertEqual(info["bytes"], len(DUMP_BYTES))
        self.assertEqual(info["sha256"], hashlib.sha256(DUMP_BYTES).hexdigest())

    def test_backup_failure_redacts_the_connection_string(self):
        tools = self.output_dir()
        backup_dir = self.output_dir() / "backup"
        pg_dump, pg_restore = self.make_tools(tools, fail=True)

        with self.assertRaises(seed_demo.SeedError) as raised:
            seed_demo.create_backup(DATABASE_URL, backup_dir, pg_dump, pg_restore)

        self.assertNotIn(DATABASE_URL, str(raised.exception))
        self.assertNotIn("database-secret", str(raised.exception))


if __name__ == "__main__":
    unittest.main()
