# Assistant

Part of [Endpoint behavior notes](README.md).

| Endpoint | How the request is handled |
| --- | --- |
| `POST /v1/assistant/messages` | <ul><li>Any authenticated user. Message must be non-empty and within input limit; failure returns 400 `invalid_message`. Prompt injection returns 400 `message_rejected`.</li><li>Daily token budget per caller; exhausted budget returns 429 `assistant_budget_exhausted` with `Retry-After`.</li><li>`GroqAssistant` calls Groq as a clinic concierge with read-only tools: `search_slots` (optional start date, inclusive `endDate` or `days`, `doctorId` or `doctorName`), `list_doctors`, `list_services`, `search_clinic_info` (clinic knowledge vectors), and patient-scoped `get_my_appointments`, `get_my_waitlist` (doctor names and queue position) and `get_my_payments`. Personal tools take no patient id and always use the authenticated patient's claim; callers without a patient claim get `patient_required`.</li><li>Applies guardrails to the reply (including ungrounded clock times) and records token usage for the caller.</li><li>On missing config or Groq failure, a deterministic local fallback handles the caller's own appointments, waitlist or payments, or a dated slot search or clinic info question; other messages return 503 `assistant_unconfigured` or `assistant_unavailable`.</li><li>Success returns 200 with the reply.</li></ul> |
