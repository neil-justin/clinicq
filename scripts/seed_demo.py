#!/usr/bin/env python3
"""Idempotently seed the rich Clinicq demo dataset for one signed-in patient email."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shlex
import subprocess
import sys
import uuid
from dataclasses import dataclass
from datetime import date, datetime, time, timedelta, timezone
from pathlib import Path
from zoneinfo import ZoneInfo

SEED_NAMESPACE = uuid.UUID("a7f5d0d0-4c0a-5e5e-9a1f-2b3c4d5e6f70")
ANCHOR_DATE = date(2026, 12, 7)
WEEKS = 12
CLINIC_ZONE = ZoneInfo("Asia/Manila")
UUID_PATTERN = re.compile(r"^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")
EMAIL_PATTERN = re.compile(r"^[^@\s]+@[^@\s]+$")

DOCTORS = [
    (
        "doctor-1",
        "Dr. Maria Santos",
        "Family Medicine",
        "Board-certified family physician focused on preventive care and long-term health.",
        "/doctors/dr-maria-santos.jpg",
    ),
    (
        "doctor-2",
        "Dr. Jose Reyes",
        "Internal Medicine",
        "Internist experienced in adult primary care, hypertension, and diabetes.",
        "/doctors/dr-jose-reyes.jpg",
    ),
    (
        "doctor-3",
        "Dr. Elena Lim",
        "Pediatrics",
        "Pediatrician caring for infants, children, and adolescents with a gentle approach.",
        "/doctors/dr-elena-lim.jpg",
    ),
    (
        "doctor-4",
        "Dr. Marco Tan",
        "Dermatology",
        "Dermatologist treating acne, eczema, and skin health with evidence-based care.",
        "/doctors/dr-marco-tan.jpg",
    ),
]
SERVICES = [
    ("service-1", "General consultation", 30),
    ("service-2", "Follow-up visit", 20),
    ("service-3", "Vaccination", 15),
    ("service-4", "Laboratory test", 30),
]
DOCTOR_TIMES = [
    [(9, 0), (10, 0), (11, 0), (14, 0), (15, 0)],
    [(9, 30), (10, 30), (11, 30), (14, 30), (15, 30)],
    [(9, 15), (10, 15), (11, 15), (14, 15), (15, 15)],
    [(9, 45), (10, 45), (11, 45), (14, 45), (15, 45)],
]
# Eighteen bookings: six past and twelve upcoming relative to the 2026-12-31 anchor.
BOOKING_SLOTS = [
    (date(2026, 12, 7), 0, 0),
    (date(2026, 12, 9), 1, 1),
    (date(2026, 12, 11), 2, 2),
    (date(2026, 12, 16), 3, 3),
    (date(2026, 12, 21), 0, 4),
    (date(2026, 12, 28), 1, 0),
    (date(2027, 1, 1), 2, 1),
    (date(2027, 1, 4), 3, 2),
    (date(2027, 1, 5), 0, 3),
    (date(2027, 1, 6), 1, 4),
    (date(2027, 1, 7), 2, 0),
    (date(2027, 1, 8), 3, 1),
    (date(2027, 1, 11), 0, 2),
    (date(2027, 1, 12), 1, 3),
    (date(2027, 1, 13), 2, 4),
    (date(2027, 1, 14), 3, 0),
    (date(2027, 1, 15), 0, 1),
    (date(2027, 1, 18), 1, 2),
]
PAYMENT_STATUSES = [
    "paid",
    "paid",
    "refunded",
    "paid",
    "failed",
    "paid",
    "paid",
    "partially_refunded",
    "paid",
    "pending",
    "paid",
    "paid",
    "pending",
    None,
    None,
    None,
    None,
    None,
]
AMOUNT_CENTAVOS = 50_000
REFUNDED_CENTAVOS = {"paid": 0, "pending": 0, "failed": 0, "refunded": 50_000, "partially_refunded": 10_000}
EXPECTED_PAYMENT_MIX = {
    "paid": 8,
    "pending": 2,
    "failed": 1,
    "refunded": 1,
    "partially_refunded": 1,
}
EXPECTED_COUNTS = {
    "doctors": 4,
    "services": 4,
    "slots": 1200,
    "bookings": 18,
    "waitlist": 3,
    "payments": 13,
}


class SeedError(RuntimeError):
    pass


@dataclass(frozen=True)
class DemoPlan:
    email: str
    doctors: list[dict]
    services: list[dict]
    slots: list[dict]
    bookings: list[dict]
    waitlist: list[dict]
    payments: list[dict]
    ledger: list[dict]


def seed_id(kind: str, key: str) -> str:
    return str(uuid.uuid5(SEED_NAMESPACE, f"{kind}:{key}"))


def iso_utc(value: datetime) -> str:
    return value.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def clinic_utc(day: date, hour: int, minute: int) -> datetime:
    return datetime.combine(day, time(hour, minute), tzinfo=CLINIC_ZONE).astimezone(timezone.utc)


def build_plan(email: str) -> DemoPlan:
    normalized = email.strip().lower()
    email_hash = hashlib.sha256(normalized.encode("utf-8")).hexdigest()[:12]

    doctors = [
        {
            "id": seed_id("doctor", key),
            "key": key,
            "name": name,
            "specialty": specialty,
            "bio": bio,
            "photo_url": photo_url,
        }
        for key, name, specialty, bio, photo_url in DOCTORS
    ]
    services = [
        {"id": seed_id("service", key), "name": name, "duration": duration}
        for key, name, duration in SERVICES
    ]

    weekdays: list[date] = []
    cursor = ANCHOR_DATE
    while len(weekdays) < WEEKS * 5:
        if cursor.weekday() < 5:
            weekdays.append(cursor)
        cursor += timedelta(days=1)

    slots: list[dict] = []
    slot_index: dict[tuple[date, int, int], dict] = {}
    for day in weekdays:
        for doctor_index, doctor in enumerate(doctors):
            for slot_offset, (hour, minute) in enumerate(DOCTOR_TIMES[doctor_index]):
                starts = clinic_utc(day, hour, minute)
                slot = {
                    "id": seed_id("slot", f"{doctor['key']}:{iso_utc(starts)}"),
                    "doctor_id": doctor["id"],
                    "starts_at": iso_utc(starts),
                    "starts_dt": starts,
                }
                slots.append(slot)
                slot_index[(day, doctor_index, slot_offset)] = slot

    bookings: list[dict] = []
    payments: list[dict] = []
    ledger: list[dict] = []
    for index, (day, doctor_index, slot_offset) in enumerate(BOOKING_SLOTS):
        slot = slot_index[(day, doctor_index, slot_offset)]
        booking_id = seed_id("booking", f"{normalized}:{index}")
        created = slot["starts_dt"] - timedelta(days=3)
        bookings.append(
            {
                "id": booking_id,
                "slot_id": slot["id"],
                "slot_starts_at": slot["starts_at"],
                "created_at": iso_utc(created),
                "version": 1,
            }
        )
        status = PAYMENT_STATUSES[index]
        if status is None:
            continue
        payment_id = seed_id("payment", f"{normalized}:{index}")
        payment_created = created + timedelta(hours=1)
        payment_updated = payment_created + timedelta(hours=4)
        paid_at = payment_created if status in {"paid", "refunded", "partially_refunded"} else None
        session_id = (
            None if status in {"pending", "failed"} else f"seed_sess_{email_hash}_{index:02d}"
        )
        provider_payment_id = (
            None
            if status in {"pending", "failed"}
            else f"seed_pay_{email_hash}_{index:02d}"
        )
        refunded = REFUNDED_CENTAVOS[status]
        payments.append(
            {
                "id": payment_id,
                "booking_id": booking_id,
                "status": status,
                "amount": AMOUNT_CENTAVOS,
                "refunded": refunded,
                "idempotency_key": seed_id("payment-key", f"{normalized}:{index}"),
                "session_id": session_id,
                "provider_payment_id": provider_payment_id,
                "created_at": iso_utc(payment_created),
                "updated_at": iso_utc(payment_updated),
                "paid_at": iso_utc(paid_at) if paid_at else None,
                "version": 1,
            }
        )
        if status in {"paid", "refunded", "partially_refunded"}:
            ledger.append(
                {
                    "id": seed_id("ledger", f"{normalized}:{index}:deposit"),
                    "payment_id": payment_id,
                    "booking_id": booking_id,
                    "kind": "deposit_paid",
                    "amount": AMOUNT_CENTAVOS,
                    "reference": provider_payment_id,
                    "occurred_at": iso_utc(payment_created),
                }
            )
        if refunded > 0:
            ledger.append(
                {
                    "id": seed_id("ledger", f"{normalized}:{index}:refund"),
                    "payment_id": payment_id,
                    "booking_id": booking_id,
                    "kind": "refund",
                    "amount": -refunded,
                    "reference": f"seed_refund_{email_hash}_{index:02d}",
                    "occurred_at": iso_utc(payment_updated),
                }
            )

    waitlist = [
        {
            "id": seed_id("waitlist", f"{normalized}:{doctor['key']}"),
            "doctor_id": doctor["id"],
            "created_at": iso_utc(
                datetime(2026, 12, 26, tzinfo=timezone.utc) + timedelta(days=index)
            ),
        }
        for index, doctor in enumerate(doctors[:3])
    ]

    return DemoPlan(
        email=normalized,
        doctors=doctors,
        services=services,
        slots=slots,
        bookings=bookings,
        waitlist=waitlist,
        payments=payments,
        ledger=ledger,
    )


def sql_str(value: str) -> str:
    return "'" + value.replace("'", "''") + "'"


def uuid_list(values) -> str:
    return ", ".join(sql_str(value) for value in values)


def build_sql(plan: DemoPlan, patient_id: str) -> str:
    if not UUID_PATTERN.fullmatch(patient_id):
        raise SeedError("patient id is not a UUID")
    patient = sql_str(patient_id)
    doctor_ids = [row["id"] for row in plan.doctors]
    service_ids = [row["id"] for row in plan.services]
    slot_ids = [row["id"] for row in plan.slots]
    booking_ids = [row["id"] for row in plan.bookings]
    waitlist_ids = [row["id"] for row in plan.waitlist]
    payment_ids = [row["id"] for row in plan.payments]

    lines: list[str] = ["BEGIN;"]

    lines.append(
        'INSERT INTO "Doctors" ("Id", "FullName", "Specialty", "Bio", "PhotoUrl") VALUES\n'
        + ",\n".join(
            f"({sql_str(row['id'])}, {sql_str(row['name'])}, {sql_str(row['specialty'])}, "
            f"{sql_str(row['bio'])}, {sql_str(row['photo_url'])})"
            for row in plan.doctors
        )
        + '\nON CONFLICT ("Id") DO UPDATE SET'
        + ' "FullName" = EXCLUDED."FullName", "Specialty" = EXCLUDED."Specialty",'
        + ' "Bio" = EXCLUDED."Bio", "PhotoUrl" = EXCLUDED."PhotoUrl";'
    )
    lines.append(
        'INSERT INTO "Services" ("Id", "Name", "DurationMinutes") VALUES\n'
        + ",\n".join(
            f"({sql_str(row['id'])}, {sql_str(row['name'])}, {row['duration']})"
            for row in plan.services
        )
        + '\nON CONFLICT ("Id") DO NOTHING;'
    )
    lines.append(
        'INSERT INTO "Slots" ("Id", "DoctorId", "StartsAtUtc", "IsBooked") VALUES\n'
        + ",\n".join(
            f"({sql_str(row['id'])}, {sql_str(row['doctor_id'])}, {sql_str(row['starts_at'])}, false)"
            for row in plan.slots
        )
        + '\nON CONFLICT ("Id") DO NOTHING;'
    )
    lines.append(
        'INSERT INTO "Bookings" ("Id", "SlotId", "PatientId", "CreatedAtUtc", '
        '"SlotStartsAtUtc", "Version") VALUES\n'
        + ",\n".join(
            f"({sql_str(row['id'])}, {sql_str(row['slot_id'])}, {patient}, "
            f"{sql_str(row['created_at'])}, {sql_str(row['slot_starts_at'])}, {row['version']})"
            for row in plan.bookings
        )
        + '\nON CONFLICT ("Id", "SlotStartsAtUtc") DO NOTHING;'
    )
    lines.append(
        'UPDATE "Slots" SET "IsBooked" = true WHERE "Id" IN ('
        + uuid_list(row["slot_id"] for row in plan.bookings)
        + ");"
    )
    if plan.waitlist:
        lines.append(
            'INSERT INTO "Waitlist" ("Id", "PatientId", "DoctorId", "CreatedAtUtc") VALUES\n'
            + ",\n".join(
                f"({sql_str(row['id'])}, {patient}, {sql_str(row['doctor_id'])}, "
                f"{sql_str(row['created_at'])})"
                for row in plan.waitlist
            )
            + '\nON CONFLICT ("Id") DO NOTHING;'
        )
    if plan.payments:
        lines.append(
            'INSERT INTO "Payments" ("Id", "BookingId", "PatientId", "Provider", "Status", '
            '"AmountCentavos", "Currency", "RefundedCentavos", "IdempotencyKey", '
            '"ProviderSessionId", "ProviderPaymentId", "CheckoutUrl", "CreatedAtUtc", '
            '"UpdatedAtUtc", "PaidAtUtc", "Version", "ConfirmationAttempts") VALUES\n'
            + ",\n".join(
                f"({sql_str(row['id'])}, {sql_str(row['booking_id'])}, {patient}, 'fake', "
                f"{sql_str(row['status'])}, {row['amount']}, 'PHP', {row['refunded']}, "
                f"{sql_str(row['idempotency_key'])}, {sql_str(row['session_id']) if row['session_id'] else 'NULL'}, "
                f"{sql_str(row['provider_payment_id']) if row['provider_payment_id'] else 'NULL'}, "
                f"NULL, {sql_str(row['created_at'])}, {sql_str(row['updated_at'])}, "
                f"{sql_str(row['paid_at']) if row['paid_at'] else 'NULL'}, {row['version']}, 0)"
                for row in plan.payments
            )
            + '\nON CONFLICT ("Id") DO NOTHING;'
        )
    if plan.ledger:
        lines.append(
            'INSERT INTO "PaymentLedgerEntries" ("Id", "PaymentId", "BookingId", "PatientId", '
            '"Kind", "AmountCentavos", "ProviderReference", "IdempotencyKey", "OccurredAtUtc") VALUES\n'
            + ",\n".join(
                f"({sql_str(row['id'])}, {sql_str(row['payment_id'])}, {sql_str(row['booking_id'])}, "
                f"{patient}, {sql_str(row['kind'])}, {row['amount']}, {sql_str(row['reference'])}, "
                f"NULL, {sql_str(row['occurred_at'])})"
                for row in plan.ledger
            )
            + '\nON CONFLICT ("Id") DO NOTHING;'
        )

    lines.append(
        f"""
DO $seedcheck$
DECLARE n bigint;
BEGIN
  SELECT count(*) INTO n FROM "Doctors" WHERE "Id" IN ({uuid_list(doctor_ids)});
  IF n <> {EXPECTED_COUNTS['doctors']} THEN RAISE EXCEPTION 'seed verification failed: doctors=%', n; END IF;
  SELECT count(*) INTO n FROM "Services" WHERE "Id" IN ({uuid_list(service_ids)});
  IF n <> {EXPECTED_COUNTS['services']} THEN RAISE EXCEPTION 'seed verification failed: services=%', n; END IF;
  SELECT count(*) INTO n FROM "Slots" WHERE "Id" IN ({uuid_list(slot_ids)});
  IF n <> {EXPECTED_COUNTS['slots']} THEN RAISE EXCEPTION 'seed verification failed: slots=%', n; END IF;
  SELECT count(*) INTO n FROM "Bookings" WHERE "PatientId" = {patient} AND "Id" IN ({uuid_list(booking_ids)});
  IF n <> {EXPECTED_COUNTS['bookings']} THEN RAISE EXCEPTION 'seed verification failed: bookings=%', n; END IF;
  SELECT count(*) INTO n FROM "Waitlist" WHERE "PatientId" = {patient} AND "Id" IN ({uuid_list(waitlist_ids)});
  IF n <> {EXPECTED_COUNTS['waitlist']} THEN RAISE EXCEPTION 'seed verification failed: waitlist=%', n; END IF;
  SELECT count(*) INTO n FROM "Payments" WHERE "PatientId" = {patient} AND "Id" IN ({uuid_list(payment_ids)});
  IF n <> {EXPECTED_COUNTS['payments']} THEN RAISE EXCEPTION 'seed verification failed: payments=%', n; END IF;
END $seedcheck$;
"""
    )
    lines.append("COMMIT;")
    return "\n".join(lines) + "\n"


def summary_sql(plan: DemoPlan, patient_id: str) -> str:
    patient = sql_str(patient_id)
    payment_ids = uuid_list(row["id"] for row in plan.payments)
    ledger_ids = uuid_list(row["id"] for row in plan.ledger)
    return f"""
SELECT json_build_object(
  'doctors', (SELECT count(*) FROM "Doctors" WHERE "Id" IN ({uuid_list(row['id'] for row in plan.doctors)})),
  'services', (SELECT count(*) FROM "Services" WHERE "Id" IN ({uuid_list(row['id'] for row in plan.services)})),
  'slots', (SELECT count(*) FROM "Slots" WHERE "Id" IN ({uuid_list(row['id'] for row in plan.slots)})),
  'bookings', (SELECT count(*) FROM "Bookings" WHERE "PatientId" = {patient} AND "Id" IN ({uuid_list(row['id'] for row in plan.bookings)})),
  'waitlist', (SELECT count(*) FROM "Waitlist" WHERE "PatientId" = {patient} AND "Id" IN ({uuid_list(row['id'] for row in plan.waitlist)})),
  'payments', (SELECT count(*) FROM "Payments" WHERE "PatientId" = {patient} AND "Id" IN ({payment_ids})),
  'ledger', (SELECT count(*) FROM "PaymentLedgerEntries" WHERE "PatientId" = {patient} AND "Id" IN ({ledger_ids})),
  'paymentsByStatus', (
    SELECT COALESCE(json_object_agg("Status", total), '{{}}'::json)
    FROM (
      SELECT "Status", count(*) AS total
      FROM "Payments"
      WHERE "PatientId" = {patient} AND "Id" IN ({payment_ids})
      GROUP BY "Status"
    ) grouped
  )
);
"""


def command_parts(value: str, label: str) -> list[str]:
    parts = shlex.split(value)
    if not parts:
        raise SeedError(f"{label} command is empty")
    return parts


def redact(text: str, database_url: str) -> str:
    return text.replace(database_url, "<database-url>") if database_url else text


def run_command(command: list[str], what: str, database_url: str, **kwargs) -> subprocess.CompletedProcess:
    try:
        result = subprocess.run(command, **kwargs)
    except FileNotFoundError as error:
        raise SeedError(f"{what} command not found: {command[0]}") from error
    if result.returncode != 0:
        stderr = result.stderr or ""
        if isinstance(stderr, bytes):
            stderr = stderr.decode(errors="replace")
        detail = redact(stderr.strip(), database_url)
        raise SeedError(f"{what} failed" + (f": {detail}" if detail else ""))
    return result


def query(database_url: str, sql: str, psql: list[str], extra: list[str] | None = None) -> str:
    result = run_command(
        [*psql, "--no-psqlrc", "--set", "ON_ERROR_STOP=1", "--tuples-only", "--no-align", "--dbname", database_url, *(extra or [])],
        "psql",
        database_url,
        input=sql,
        capture_output=True,
        text=True,
    )
    return (result.stdout or "").strip()


def find_patient_id(database_url: str, email: str, psql: list[str]) -> str:
    sql = """
SELECT p."Id"
FROM "Users" u
JOIN "Patients" p ON p."Id" = u."PatientId"
WHERE lower(u."Email") = lower(:'target_email')
  AND u."Role" = 'patient'
  AND p."ErasedAtUtc" IS NULL;
"""
    output = query(database_url, sql, psql, ["--set", f"target_email={email}"])
    rows = [line.strip() for line in output.splitlines() if line.strip()]
    if not rows:
        raise SeedError("no signed-in, non-erased patient exists for that email; sign in there first")
    if len(rows) > 1:
        raise SeedError("multiple patient accounts match that email")
    if not UUID_PATTERN.fullmatch(rows[0]):
        raise SeedError("patient lookup returned an invalid id")
    return rows[0]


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
    dump_path = backup_dir / f"seed-{stamp}.dump"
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
            raise SeedError("pg_dump wrote an empty backup")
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


def apply(
    database_url: str, patient_id: str, plan: DemoPlan, environment: str, backup_dir: Path
) -> dict:
    psql = command_parts(os.environ.get("SEED_PSQL", "psql"), "SEED_PSQL")
    backup_info = None
    if environment in {"staging", "production"}:
        pg_dump = command_parts(os.environ.get("SEED_PG_DUMP", "pg_dump"), "SEED_PG_DUMP")
        pg_restore = command_parts(os.environ.get("SEED_PG_RESTORE", "pg_restore"), "SEED_PG_RESTORE")
        backup_info = create_backup(database_url, backup_dir, pg_dump, pg_restore)
    query(database_url, build_sql(plan, patient_id), psql)
    summary = json.loads(query(database_url, summary_sql(plan, patient_id), psql))
    if any(summary[key] != expected for key, expected in EXPECTED_COUNTS.items()):
        raise SeedError(f"verification counts do not match expected seed: {summary}")
    if summary.get("paymentsByStatus") != EXPECTED_PAYMENT_MIX:
        raise SeedError(f"verification payment mix does not match expected seed: {summary}")
    summary["backup"] = backup_info
    return summary


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--email", required=True, help="existing signed-in patient email")
    parser.add_argument("--environment", choices=["local", "staging", "production"], default="local")
    parser.add_argument("--apply", action="store_true", help="write rows; without it only plan/preflight run")
    parser.add_argument("--allow-staging", action="store_true", help="required to apply to staging after the user signs in")
    parser.add_argument("--confirm-production", action="store_true", help="required to apply to production")
    parser.add_argument("--backup-dir", default="backup", help="private directory for the pre-seed dump")
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    try:
        email = args.email.strip().lower()
        if not EMAIL_PATTERN.fullmatch(email) or any(ch in email for ch in "\r\n\0"):
            raise SeedError("provide a valid account email")
        if args.apply and args.environment == "staging" and not args.allow_staging:
            raise SeedError(
                "staging seeding is blocked until the user signs in there; "
                "confirm sign-in and pass --allow-staging"
            )
        if args.apply and args.environment == "production" and not args.confirm_production:
            raise SeedError("production seeding requires --confirm-production")
        database_url = os.environ.get("SEED_DATABASE_URL", "").strip()
        if not database_url:
            raise SeedError("set SEED_DATABASE_URL to the target database owner connection string")
        psql = command_parts(os.environ.get("SEED_PSQL", "psql"), "SEED_PSQL")
        patient_id = find_patient_id(database_url, email, psql)
        plan = build_plan(email)
        if not args.apply:
            print(
                json.dumps(
                    {
                        "mode": "dry-run",
                        "environment": args.environment,
                        "patientFound": True,
                        "planned": EXPECTED_COUNTS,
                        "paymentsByStatus": EXPECTED_PAYMENT_MIX,
                    }
                )
            )
            return 0
        summary = apply(
            database_url, patient_id, plan, args.environment, Path(args.backup_dir)
        )
        print(json.dumps({"mode": "applied", "environment": args.environment, "seed": summary}))
        return 0
    except SeedError as error:
        print(f"error: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
