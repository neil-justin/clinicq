#!/usr/bin/env python3
"""Create the first verified Clinicq admin account through an operator script."""

from __future__ import annotations

import argparse
import base64
import getpass
import hashlib
import json
import os
import re
import secrets
import shlex
import subprocess
import sys
import uuid

EMAIL_PATTERN = re.compile(r"^[^@\s]+@[^@\s]+$")
MIN_PASSWORD_LENGTH = 12
MAX_PASSWORD_LENGTH = 256
ITERATIONS = 100_000
PRF_HMACSHA512 = 2
SALT_BYTES = 16
SUBKEY_BYTES = 32


class AdminError(Exception):
    """Operator error with a safe message that never includes database credentials."""


def normalize_email(value: str) -> str:
    email = value.strip().lower()
    if not EMAIL_PATTERN.fullmatch(email) or any(ch in email for ch in "\r\n\0"):
        raise AdminError("provide a valid admin email")
    if len(email) > 320:
        raise AdminError("admin email is too long")
    return email


def validate_password(password: str) -> None:
    if not MIN_PASSWORD_LENGTH <= len(password) <= MAX_PASSWORD_LENGTH:
        raise AdminError(
            f"password must be between {MIN_PASSWORD_LENGTH} and {MAX_PASSWORD_LENGTH} characters"
        )


def hash_password(password: str) -> str:
    salt = secrets.token_bytes(SALT_BYTES)
    subkey = hashlib.pbkdf2_hmac(
        "sha512", password.encode(), salt, ITERATIONS, dklen=SUBKEY_BYTES
    )
    payload = (
        b"\x01"
        + PRF_HMACSHA512.to_bytes(4, "big")
        + ITERATIONS.to_bytes(4, "big")
        + SALT_BYTES.to_bytes(4, "big")
        + salt
        + subkey
    )
    return base64.b64encode(payload).decode()


def sql_str(value: str) -> str:
    return "'" + value.replace("'", "''") + "'"


def build_insert_sql(user_id: str, email: str, password_hash: str) -> str:
    return (
        'INSERT INTO "Users" ("Id", "Email", "Role", "PatientId", "PasswordHash", "EmailVerifiedAtUtc")\n'
        f"VALUES ({sql_str(user_id)}, {sql_str(email)}, 'admin', NULL, "
        f"{sql_str(password_hash)}, now())\n"
        'RETURNING "Id";\n'
    )


def exists_sql(email: str) -> str:
    return (
        'SELECT EXISTS(SELECT 1 FROM "Users" '
        f'WHERE lower("Email") = lower({sql_str(email)}));\n'
    )


def command_parts(value: str, label: str) -> list[str]:
    parts = shlex.split(value)
    if not parts:
        raise AdminError(f"{label} command is empty")
    return parts


def redact(text: str, database_url: str) -> str:
    return text.replace(database_url, "<database-url>") if database_url else text


def query(
    database_url: str,
    sql: str,
    psql: list[str],
    *,
    show_error: bool = True,
) -> str:
    try:
        result = subprocess.run(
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
            input=sql,
            capture_output=True,
            text=True,
            check=False,
        )
    except FileNotFoundError as error:
        raise AdminError(f"psql command not found: {psql[0]}") from error
    if result.returncode != 0:
        if show_error:
            detail = redact((result.stderr or "").strip(), database_url)
            raise AdminError("psql failed" + (f": {detail}" if detail else ""))
        raise AdminError("could not create the admin account; check database access and email uniqueness")
    return (result.stdout or "").strip()


def email_exists(database_url: str, email: str, psql: list[str]) -> bool:
    output = query(database_url, exists_sql(email), psql)
    if output in {"t", "true"}:
        return True
    if output in {"f", "false"}:
        return False
    raise AdminError("database did not return a clear account lookup result")


def create_admin(
    database_url: str,
    email: str,
    password: str,
    psql: list[str],
    *,
    user_id: str | None = None,
) -> str:
    account_id = user_id or str(uuid.uuid4())
    query(
        database_url,
        "BEGIN;\n" + build_insert_sql(account_id, email, hash_password(password)) + "COMMIT;\n",
        psql,
        show_error=False,
    )
    return account_id


def prompt_password() -> str:
    try:
        password = getpass.getpass("Admin password: ")
        confirm = getpass.getpass("Confirm password: ")
    except (EOFError, KeyboardInterrupt) as error:
        raise AdminError("password prompt cancelled") from error
    if password != confirm:
        raise AdminError("passwords do not match")
    validate_password(password)
    return password


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--environment", choices=["local", "staging", "production"], default="local")
    parser.add_argument("--apply", action="store_true", help="create the admin account; without it only preflight runs")
    parser.add_argument("--confirm-production", action="store_true", help="required to create an admin in production")
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    try:
        if args.apply and args.environment == "production" and not args.confirm_production:
            raise AdminError("production admin creation requires --confirm-production")
        database_url = os.environ.get("ADMIN_DATABASE_URL", "").strip()
        if not database_url:
            raise AdminError("set ADMIN_DATABASE_URL to the target database owner connection string")
        try:
            email = normalize_email(input("Admin email: "))
        except (EOFError, KeyboardInterrupt) as error:
            raise AdminError("email prompt cancelled") from error
        psql = command_parts(os.environ.get("ADMIN_PSQL", "psql"), "ADMIN_PSQL")
        if email_exists(database_url, email, psql):
            raise AdminError("an account with that email already exists")
        if not args.apply:
            print(json.dumps({"mode": "dry-run", "environment": args.environment, "emailExists": False}))
            return 0
        password = prompt_password()
        create_admin(database_url, email, password, psql)
        print(json.dumps({"mode": "created", "environment": args.environment, "role": "admin"}))
        return 0
    except AdminError as error:
        print(f"error: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
