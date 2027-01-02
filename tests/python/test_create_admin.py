import base64
import contextlib
import io
import os
import sys
import unittest
from pathlib import Path
from unittest import mock

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))

from scripts import create_admin  # noqa: E402

EMAIL = "first.admin@example.test"
DATABASE_URL = "postgresql://owner:database-secret@db.example.invalid:5432/neondb?sslmode=require"
PASSWORD = "correct horse battery staple"


class ValidationTests(unittest.TestCase):
    def test_email_is_normalized_and_validated(self):
        self.assertEqual(create_admin.normalize_email("  First.Admin@Example.Test "), EMAIL)
        for bad in ("no-at", "a b@example.test", "line\nbreak@example.test", "", "@example.test"):
            with self.subTest(email=bad):
                with self.assertRaises(create_admin.AdminError):
                    create_admin.normalize_email(bad)

    def test_password_length_bounds_are_enforced(self):
        with self.assertRaises(create_admin.AdminError):
            create_admin.validate_password("short")
        with self.assertRaises(create_admin.AdminError):
            create_admin.validate_password("x" * 257)
        create_admin.validate_password(PASSWORD)

    def test_password_hash_uses_the_aspnet_identity_v3_format(self):
        hashed = base64.b64decode(create_admin.hash_password(PASSWORD))
        self.assertEqual(hashed[0], 1)
        self.assertEqual(int.from_bytes(hashed[1:5], "big"), 2)
        self.assertEqual(int.from_bytes(hashed[5:9], "big"), 100_000)
        self.assertEqual(int.from_bytes(hashed[9:13], "big"), 16)
        self.assertEqual(len(hashed), 61)
        self.assertNotEqual(create_admin.hash_password(PASSWORD), create_admin.hash_password(PASSWORD))

    def test_insert_sql_creates_a_verified_admin_without_patient_profile(self):
        sql = create_admin.build_insert_sql("11111111-1111-4111-8111-111111111111", EMAIL, "hash'quote")
        self.assertIn("'admin'", sql)
        self.assertIn("NULL", sql)
        self.assertIn("now()", sql)
        self.assertIn("hash''quote", sql)
        self.assertIn('RETURNING "Id"', sql)


class GuardTests(unittest.TestCase):
    def test_missing_database_url_fails_before_prompting_for_email(self):
        with mock.patch.dict(os.environ, {}, clear=True):
            with mock.patch("builtins.input", side_effect=AssertionError("must not prompt")):
                code = create_admin.main(["--apply"])
        self.assertEqual(code, 1)

    def test_production_apply_requires_confirmation(self):
        with mock.patch.dict(os.environ, {"ADMIN_DATABASE_URL": DATABASE_URL}):
            with mock.patch("builtins.input", side_effect=AssertionError("must not prompt")):
                code = create_admin.main(["--environment", "production", "--apply"])
        self.assertEqual(code, 1)

    def test_existing_account_fails_before_password_prompt(self):
        env = {"ADMIN_DATABASE_URL": DATABASE_URL, "ADMIN_PSQL": "psql"}
        with mock.patch.dict(os.environ, env):
            with mock.patch("builtins.input", return_value=EMAIL):
                with mock.patch.object(create_admin, "query", return_value="t"):
                    with mock.patch.object(create_admin, "prompt_password", side_effect=AssertionError("must stop")):
                        code = create_admin.main(["--apply"])
        self.assertEqual(code, 1)

    def test_dry_run_checks_email_without_creating(self):
        env = {"ADMIN_DATABASE_URL": DATABASE_URL, "ADMIN_PSQL": "psql"}
        out = io.StringIO()
        with mock.patch.dict(os.environ, env):
            with mock.patch("builtins.input", return_value=EMAIL):
                with mock.patch.object(create_admin, "email_exists", return_value=False):
                    with mock.patch.object(create_admin, "create_admin", side_effect=AssertionError("must not create")):
                        with contextlib.redirect_stdout(out):
                            code = create_admin.main([])
        self.assertEqual(code, 0)
        self.assertIn('"mode": "dry-run"', out.getvalue())
        self.assertNotIn(EMAIL, out.getvalue())

    def test_apply_creates_admin_and_never_prints_the_email_or_password(self):
        env = {"ADMIN_DATABASE_URL": DATABASE_URL, "ADMIN_PSQL": "psql"}
        out = io.StringIO()
        with mock.patch.dict(os.environ, env):
            with mock.patch("builtins.input", return_value=EMAIL):
                with mock.patch.object(create_admin, "email_exists", return_value=False):
                    with mock.patch.object(create_admin, "prompt_password", return_value=PASSWORD):
                        with mock.patch.object(create_admin, "create_admin", return_value="id") as created:
                            with contextlib.redirect_stdout(out):
                                code = create_admin.main(["--apply"])
        self.assertEqual(code, 0)
        created.assert_called_once_with(DATABASE_URL, EMAIL, PASSWORD, ["psql"])
        self.assertIn('"mode": "created"', out.getvalue())
        self.assertNotIn(EMAIL, out.getvalue())
        self.assertNotIn(PASSWORD, out.getvalue())


if __name__ == "__main__":
    unittest.main()
