import os
import sys
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from scripts import purge_user_data  # noqa: E402


class PurgeUserDataTests(unittest.TestCase):
    def test_purge_sql_truncates_user_tables_and_unbooks_slots(self):
        sql = purge_user_data.build_purge_sql()
        for table in purge_user_data.TARGET_TABLES:
            self.assertIn(f'"{table}"', sql)
        self.assertIn("TRUNCATE TABLE", sql)
        self.assertIn("CASCADE", sql)
        self.assertIn('UPDATE "Slots" SET "IsBooked" = false', sql)
        self.assertIn('"ReleasedAtUtc" = NULL', sql)
        for preserved in ('"Doctors"', '"Services"', '"ClinicDocuments"'):
            self.assertNotIn(f"TRUNCATE TABLE {preserved}", sql)

    def test_missing_database_url_fails_before_calling_psql(self):
        with mock.patch.dict(os.environ, {}, clear=True):
            with mock.patch.object(purge_user_data, "summary", side_effect=AssertionError("must not query")):
                code = purge_user_data.main(["--environment", "local", "--apply"])
        self.assertEqual(1, code)

    def test_staging_and_production_require_explicit_flags(self):
        with mock.patch.dict(os.environ, {"PURGE_DATABASE_URL": "postgresql://example/test"}, clear=True):
            with mock.patch.object(purge_user_data, "summary", side_effect=AssertionError("must not query")):
                self.assertEqual(1, purge_user_data.main(["--environment", "staging", "--apply"]))
                self.assertEqual(1, purge_user_data.main(["--environment", "production", "--apply"]))

    def test_dry_run_does_not_apply(self):
        counts = {key: 0 for key in purge_user_data.SUMMARY_KEYS.values()}
        counts["bookedSlots"] = 0
        with mock.patch.dict(os.environ, {"PURGE_DATABASE_URL": "postgresql://example/test"}, clear=True):
            with mock.patch.object(purge_user_data, "summary", return_value=counts):
                with mock.patch.object(purge_user_data, "apply", side_effect=AssertionError("must not apply")):
                    self.assertEqual(0, purge_user_data.main(["--environment", "local"]))

    def test_apply_verifies_zero_counts(self):
        before = {key: 0 for key in purge_user_data.SUMMARY_KEYS.values()}
        before["bookedSlots"] = 0
        before["users"] = 2
        after = dict(before)
        after["users"] = 0
        calls = []

        def fake_query(database_url, sql, psql):
            calls.append(sql)
            if "TRUNCATE TABLE" in sql:
                return ""
            return "unused"

        with mock.patch.dict(os.environ, {"PURGE_DATABASE_URL": "postgresql://example/test"}, clear=True):
            with mock.patch.object(purge_user_data, "summary", side_effect=[before, after]):
                with mock.patch.object(purge_user_data, "query", side_effect=fake_query):
                    result = purge_user_data.apply("postgresql://example/test", "local", Path("/tmp/none"))
        self.assertEqual(0, result["after"]["users"])
        self.assertTrue(any("TRUNCATE TABLE" in sql for sql in calls))


if __name__ == "__main__":
    unittest.main()
