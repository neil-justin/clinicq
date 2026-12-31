# Clinicq API alerts runbook

Use this when a Grafana alert fires or a smoke check fails. Start with
[operations.md](operations.md) for the first-response flow and the runbook index, and
[alert-hygiene.md](alert-hygiene.md) when changing or auditing these rules.

Alert rules deep-link to the sections below. Keep the heading text stable when renaming one,
because the GitHub anchors in `observability/alerts.json` are checked by
`observability/audit_alerts.py`.

## Clinicq API availability fast burn

Means more than 5% of `/v1` requests returned `5xx` over 5 minutes (burn rate above 10
against the 99.5% 13-day SLO).

1. Open the **Clinicq API** dashboard and check which route and service failed.
2. In Grafana Explore, query logs for `{service_name="clinic-booking-api"} | StatusCode=~"5.."` and open one trace by its `TraceId`.
3. Check Render deploy events and logs, then Neon status.
4. If the failure started with the latest deploy, roll back with the previous image tag (`rollback.yml`).
5. Record when the error ratio returns below the threshold and note whether the error budget was spent.

## Clinicq API availability slow burn

Means more than 1% of `/v1` requests returned `5xx` over 1 hour (burn rate above 2).

Check whether it is the same failing route over time; inspect logs and traces for the top
error before rolling back. Spend error budget deliberately: freeze risky feature deploys
until the rolling ratio recovers.

## Clinicq API slot search latency burn

Means more than 10% of successful `/v1/slots` requests took longer than 500 ms over 15
minutes.

1. Check the **Slot search p95 latency** panel and whether traffic came after a cold start.
2. Open a slow trace in Tempo and compare the HTTP span with the `postgresql` child spans.
3. Check Render CPU/memory and Neon compute status. If the query is the problem, inspect the query plan before adding an index.
4. If a deploy caused the regression, roll back; otherwise follow the error-budget policy and prioritise the latency fix.

## Clinicq API external uptime failure

Means the external Singapore probe cannot get a valid TLS `200` from
`https://clinic-booking-api-q5yu.onrender.com/health/ready` (success rate below 90% over 10 minutes).

1. Open Render and check whether the service is sleeping, suspended or failed to deploy.
2. Curl `/health/ready` from your machine; inspect `dependencies`, `breaker`, and `pools` before
   checking `/health/live` to separate a dead process from an unavailable dependency.
3. Check Render logs for the latest deploy and confirm the service is listening on `PORT`.
4. If a deploy broke it, roll back; if the free service slept, confirm whether the check
   frequency is keeping it awake as intended.

## Clinicq API waitlist outbox lag

Means the oldest pending waitlist outbox row has waited more than 60 seconds, so a released
slot's notification is stuck behind a slow sender, a paused worker, or a poison message.

1. Check the `clinic.outbox.lag` panel and confirm the outbox worker is enabled
   (`Outbox:Enabled` is not `false`; `Outbox:PollSeconds` defaults to 2).
2. In Grafana Explore, search the API logs for `Waitlist outbox dispatch failed.` and open
   one trace by its `TraceId`; compare the `waitlist.notify` span with the notification
   sender.
3. Against Neon, inspect pending and dead-letter rows:

   ```sql
   SELECT "Id", "Attempts", "CreatedAtUtc", "LockedUntilUtc"
   FROM "OutboxMessages"
   WHERE "ProcessedAtUtc" IS NULL
   ORDER BY "CreatedAtUtc"
   LIMIT 20;

   SELECT "Id", "Attempts", "FailedAtUtc", "LastError"
   FROM "OutboxDeadLetters"
   ORDER BY "FailedAtUtc" DESC
   LIMIT 20;
   ```

4. Replay a poisoned row by id with a staff token:
   `POST /v1/outbox/dead-letters/{id}/replay` returns `204` and re-queues it with a fresh
   attempt count. If rows are pending behind a paused worker or a replica lease, restart the
   service or wait for `Outbox:LeaseSeconds` (default 30) to expire.
5. Record the lag, pending count, dead-letter count, and whether any message was lost. Do not
   copy payloads or error text that contain patient contact details into the incident record.

## Clinicq API payment reconciliation drift

Means the `clinic.payments.drift` counter increased (exported as `clinic_payments_drift_total`):
a verified webhook event or the periodic reconciliation worker found a payment state or amount
that disagrees with the provider, or an event was parked in webhook dead-letter state.

1. Check the drift metric and confirm both payment workers are enabled:
   `Payments:Webhook:Enabled` (poll default 5s) and `Payments:Reconciliation:Enabled`
   (poll default 30s), with `Payments:WebhookSecret` set and a valid `Payments:WebhookLivemode`.
2. In Grafana Explore, search the API logs for `Payment reconciliation pass failed.` or
   `Payment webhook retry pass failed.` and open one trace by its `TraceId`; compare the
   provider adapter spans with the payment lock wait.
3. Against Neon, inspect the drift audit and dead-letter rows. Details carry identifiers only;
   never select or record raw provider payloads or patient billing data:

   ```sql
   SELECT "Id", "EventId", "EventType", "Attempts", "ReceivedAtUtc", "LastError"
   FROM "PaymentWebhookEvents"
   WHERE "DeadLetteredAtUtc" IS NOT NULL
   ORDER BY "ReceivedAtUtc" DESC
   LIMIT 20;

   SELECT "OccurredAtUtc", "ResourceId", "Details"
   FROM "AuditLogs"
   WHERE "Action" = 'payment.drift'
   ORDER BY "OccurredAtUtc" DESC
   LIMIT 20;
   ```

4. Replay a dead-lettered event by id with a staff token:
   `POST /v1/payments/webhooks/dead-letters/{id}/replay` returns `204` and applies it through
   the payment state machine, or parks it again if the conflict is still present.
5. For a state or amount mismatch between `Payments` and the provider, compare the Stripe
   test-mode dashboard for the reported payment intent and refund references. Do not update
   `Payments` or the append-only `PaymentLedgerEntries` by hand; record the drift, decide
   whether a provider correction or a follow-up fix is needed, and keep money-affecting
   decisions in a change record.
6. Record the counter increase, drift code, dead-letter count, and replay outcome. Do not copy
   webhook payloads or error text that contain patient billing details into the incident record.

## Clinicq API payment confirmation lag

Means the oldest pending checkout session that was due for a sweep has waited more than 300
seconds past its due time (exported as `clinic_payments_confirmation_lag_seconds`), so the
confirmation sweep is paused, backed off behind a provider outage, or stuck on a lease.

1. Check the **Payment confirmation sweep lag (s)** panel and confirm the reconciliation worker
   is enabled: `Payments:Reconciliation:Enabled` is not `false`, `Payments:Reconciliation:PollSeconds`
   defaults to 30, and the confirmation sweep settings are sane: `Payments:Confirmation:BatchSize`
   (default 20), `Payments:Confirmation:LeaseSeconds` (30), `Payments:Confirmation:BaseBackoffSeconds`
   (30), `Payments:Confirmation:MaxBackoffSeconds` (300), and
   `Payments:Confirmation:StaleSessionMinutes` (60).
2. In Grafana Explore, search the API logs for `Payment reconciliation pass failed.` and open one
   trace by its `TraceId`; compare the provider adapter spans and the payment lock wait. A broken
   provider circuit breaker skips provider calls until its break duration passes.
3. Against Neon, inspect pending checkout sessions, backoff times, and leases:

   ```sql
   SELECT "Id", "Provider", "ProviderSessionId", "CreatedAtUtc", "ConfirmationAttempts",
          "ConfirmationNextAttemptAtUtc", "ConfirmationLeaseOwner", "ConfirmationLeaseUntilUtc"
   FROM "Payments"
   WHERE "Status" = 'pending' AND "ProviderSessionId" IS NOT NULL
   ORDER BY COALESCE("ConfirmationNextAttemptAtUtc", "CreatedAtUtc")
   LIMIT 20;
   ```

4. A row leased past `ConfirmationLeaseUntilUtc` is reclaimable by the next sweep; wait for
   `Payments:Confirmation:LeaseSeconds` (default 30) before assuming the worker is stuck. A row
   whose `CreatedAtUtc` is older than `StaleSessionMinutes` expires on its next sweep. Do not mark
   a payment paid or edit the append-only ledger by hand.
5. If the provider dashboard shows a payment as paid while the row is still pending, follow
   [payment reconciliation drift](#clinicq-api-payment-reconciliation-drift) to compare state and
   record the drift. Otherwise wait for the worker pass and confirm the lag returns below
   threshold.
6. Record the lag, pending count, provider outcome, and whether any paid booking waited. Do not
   copy patient billing details into the incident record.

## Clinicq API payment cancellation refund lag

Means the oldest pending cancellation refund intent has waited more than 300 seconds past its
due time (exported as `clinic_payments_cancellation_refund_lag_seconds`), so the cancellation
worker is paused, backed off behind a provider outage, or stuck on a lease.

1. Check the **Payment cancellation refund lag (s)** panel and confirm the cancellation worker
   is enabled: `Payments:Cancellation:Enabled` is not `false`,
   `Payments:Cancellation:PollSeconds` defaults to 5, and the worker settings are sane:
   `Payments:Cancellation:BatchSize` (default 20), `Payments:Cancellation:LeaseSeconds` (30),
   `Payments:Cancellation:BaseBackoffSeconds` (30),
   `Payments:Cancellation:MaxBackoffSeconds` (300), and `Payments:Cancellation:MaxAttempts` (5).
2. In Grafana Explore, search the API logs for `Payment cancellation sweep pass failed.` and
   open one trace by its `TraceId`; compare the provider adapter spans with the payment lock
   wait. A broken provider circuit breaker skips provider calls until its break duration passes.
3. Against Neon, inspect unfinished intents, backoff times, leases, and dead letters:

   ```sql
   SELECT "Id", "PaymentId", "BookingId", "Attempts", "LastError", "CreatedAtUtc",
          "NextAttemptAtUtc", "LeaseOwner", "LeaseUntilUtc", "DeadLetteredAtUtc"
   FROM "PaymentCancellationIntents"
   WHERE "CompletedAtUtc" IS NULL
   ORDER BY COALESCE("NextAttemptAtUtc", "CreatedAtUtc")
   LIMIT 20;
   ```

4. A row leased past `LeaseUntilUtc` is reclaimable by the next sweep; wait for
   `Payments:Cancellation:LeaseSeconds` (default 30) before assuming the worker is stuck. An
   intent that reaches `MaxAttempts` provider failures is parked with `DeadLetteredAtUtc`.
   Replay a dead-lettered intent by id with a staff token:
   `POST /v1/payments/cancellation-intents/{id}/replay` returns `204` and re-queues it with a
   fresh attempt count.
5. Check the payment and its ledger for the intent's `PaymentId`. A pending checkout is marked
   expired as the cancellation outcome; a paid or partially refunded payment is refunded for
   the remaining balance under the payment lock. A refund webhook or reconciliation confirms
   settlement without writing a second ledger row. Do not update `Payments` or the append-only
   `PaymentLedgerEntries` by hand.
6. If a payment was charged after its checkout was marked expired, follow
   [payment reconciliation drift](#clinicq-api-payment-reconciliation-drift), compare the
   provider dashboard, and use the staff refund endpoint if a manual correction is needed.
7. Record the lag, unfinished and dead-letter counts, provider outcome, and whether any refund
   waited. Do not copy patient billing details into the incident record.

## Security or AI incident

If a credential leaks, AI tool misuse, suspicious agent command, unapproved
integration, or unexpected production change is suspected:

1. Stop the AI tool/agent and any affected integration.
2. Preserve logs and evidence; do not delete sessions or audit records.
3. Rotate exposed credentials (GitHub, Neon, Render, Groq, Grafana, AWS, OpenCode).
4. Follow `docs/checklists/incident.md` for notification, investigation, recovery,
   and recording.

See also `docs/ai-guardrails.md`.

## Error budget policy

- When the 13-day error budget is exhausted, stop risky feature deploys and allow reliability fixes or rollbacks only.
- Document any exception in the incident or change record; revisit the target only after a measured baseline.
- The external synthetic check (`clinic-booking-api-uptime`) catches Render sleep, DNS, TLS and network failures that do not reach the in-app HTTP metric.
