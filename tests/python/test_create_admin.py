import contextlib
import io
import os
import subprocess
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

    def test_password_hash_matches_a_known_aspnet_identity_vector(self):
        expected = "AQAAAAIAAYagAAAAEAABAgMEBQYHCAkKCwwNDg+HNphercic/uMU10oVOJcFooxzoeSLoVHx/CnyVEI1LA=="
        with mock.patch.object(create_admin.secrets, "token_bytes", return_value=bytes(range(16))):
            self.assertEqual(create_admin.hash_password(PASSWORD), expected)

    def test_insert_sql_creates_a_verified_admin_without_patient_profile(self):
        sql = create_admin.build_insert_sql(
            "11111111-1111-4111-8111-111111111111",
            EMAIL,
            "hash'quote",
            "22222222-2222-4222-8222-222222222222",
            "local",
        )
        self.assertIn("'admin'", sql)
        self.assertIn("NULL", sql)
        self.assertIn("now()", sql)
        self.assertIn("hash''quote", sql)
        self.assertIn("admin.bootstrap_created", sql)
        self.assertIn('"AuditLogs"', sql)
        self.assertIn('RETURNING "Id"', sql)


class ConnectionTests(unittest.TestCase):
    def test_psql_uses_libpq_environment_instead_of_credentials_in_argv(self):
        captured = {}

        def fake_run(command, **kwargs):
            captured["command"] = command
            captured.update(kwargs)
            return subprocess.CompletedProcess(command, 0, stdout="f\n", stderr="")

        with mock.patch.object(create_admin.subprocess, "run", side_effect=fake_run):
            output = create_admin.query(DATABASE_URL, "SELECT false;\n", ["psql"])

        self.assertEqual("f", output)
        self.assertNotIn(DATABASE_URL, captured["command"])
        self.assertNotIn("database-secret", " ".join(captured["command"]))
        self.assertEqual("db.example.invalid", captured["env"]["PGHOST"])
        self.assertEqual("5432", captured["env"]["PGPORT"])
        self.assertEqual("owner", captured["env"]["PGUSER"])
        self.assertEqual("database-secret", captured["env"]["PGPASSWORD"])
        self.assertEqual("neondb", captured["env"]["PGDATABASE"])
        self.assertEqual("require", captured["env"]["PGSSLMODE"])

    def test_redact_hides_url_and_password(self):
        text = create_admin.redact(
            f"failed {DATABASE_URL} password database-secret", DATABASE_URL
        )
        self.assertNotIn("database-secret", text)
        self.assertNotIn(DATABASE_URL, text)


class GuardTests(unittest.TestCase):
    def test_environment_is_required(self):
        with mock.patch.dict(os.environ, {"ADMIN_DATABASE_URL": DATABASE_URL}):
            with self.assertRaises(SystemExit) as raised:
                create_admin.main(["--apply"])
        self.assertEqual(2, raised.exception.code)

    def test_missing_database_url_fails_before_prompting_for_email(self):
        with mock.patch.dict(os.environ, {}, clear=True):
            with mock.patch("builtins.input", side_effect=AssertionError("must not prompt")):
                code = create_admin.main(["--environment", "local", "--apply"])
        self.assertEqual(code, 1)

    def test_production_apply_requires_confirmation(self):
        with mock.patch.dict(os.environ, {"ADMIN_DATABASE_URL": DATABASE_URL}):
            with mock.patch("builtins.input", side_effect=AssertionError("must not prompt")):
                code = create_admin.main(["--environment", "production", "--apply"])
        self.assertEqual(code, 1)

    def test_local_apply_rejects_a_non_local_database_host(self):
        with mock.patch.dict(os.environ, {"ADMIN_DATABASE_URL": DATABASE_URL}):
            with mock.patch("builtins.input", side_effect=AssertionError("must not prompt")):
                code = create_admin.main(["--environment", "local", "--apply"])
        self.assertEqual(code, 1)

    def test_existing_account_fails_before_password_prompt(self):
        local_url = "postgresql://owner:database-secret@localhost:5432/clinic?sslmode=disable"
        env = {"ADMIN_DATABASE_URL": local_url, "ADMIN_PSQL": "psql"}
        with mock.patch.dict(os.environ, env):
            with mock.patch("builtins.input", return_value=EMAIL):
                with mock.patch.object(create_admin, "query", return_value="t"):
                    with mock.patch.object(create_admin, "prompt_password", side_effect=AssertionError("must stop")):
                        code = create_admin.main(["--environment", "local", "--apply"])
        self.assertEqual(code, 1)

    def test_dry_run_checks_email_without_creating(self):
        local_url = "postgresql://owner:database-secret@localhost:5432/clinic?sslmode=disable"
        env = {"ADMIN_DATABASE_URL": local_url, "ADMIN_PSQL": "psql"}
        out = io.StringIO()
        with mock.patch.dict(os.environ, env):
            with mock.patch("builtins.input", return_value=EMAIL):
                with mock.patch.object(create_admin, "email_exists", return_value=False):
                    with mock.patch.object(create_admin, "create_admin", side_effect=AssertionError("must not create")):
                        with contextlib.redirect_stdout(out):
                            code = create_admin.main(["--environment", "local"])
        self.assertEqual(code, 0)
        self.assertIn('"mode": "dry-run"', out.getvalue())
        self.assertNotIn(EMAIL, out.getvalue())

    def test_apply_creates_admin_and_never_prints_the_email_or_password(self):
        local_url = "postgresql://owner:database-secret@localhost:5432/clinic?sslmode=disable"
        env = {"ADMIN_DATABASE_URL": local_url, "ADMIN_PSQL": "psql"}
        out = io.StringIO()
        with mock.patch.dict(os.environ, env):
            with mock.patch("builtins.input", return_value=EMAIL):
                with mock.patch.object(create_admin, "email_exists", return_value=False):
                    with mock.patch.object(create_admin, "prompt_password", return_value=PASSWORD):
                        with mock.patch.object(create_admin, "create_admin", return_value="id") as created:
                            with contextlib.redirect_stdout(out):
                                code = create_admin.main(["--environment", "local", "--apply"])
        self.assertEqual(code, 0)
        created.assert_called_once_with(local_url, EMAIL, PASSWORD, ["psql"], "local")
        self.assertIn('"mode": "created"', out.getvalue())
        self.assertNotIn(EMAIL, out.getvalue())
        self.assertNotIn(PASSWORD, out.getvalue())

    def test_confirmed_production_apply_is_allowed(self):
        env = {"ADMIN_DATABASE_URL": DATABASE_URL, "ADMIN_PSQL": "psql"}
        with mock.patch.dict(os.environ, env):
            with mock.patch("builtins.input", return_value=EMAIL):
                with mock.patch.object(create_admin, "email_exists", return_value=False):
                    with mock.patch.object(create_admin, "prompt_password", return_value=PASSWORD):
                        with mock.patch.object(create_admin, "create_admin", return_value="id") as created:
                            code = create_admin.main(
                                ["--environment", "production", "--apply", "--confirm-production"]
                            )
        self.assertEqual(code, 0)
        created.assert_called_once_with(DATABASE_URL, EMAIL, PASSWORD, ["psql"], "production")


if __name__ == "__main__":
    unittest.main()
