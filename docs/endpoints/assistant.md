# Assistant

Part of [Endpoint behavior notes](README.md).

| Endpoint | How the request is handled |
| --- | --- |
| `POST /v1/assistant/messages` | <ul><li>Any authenticated user. Message must be non-empty and within input limit; failure returns 400 `invalid_message`. Prompt injection returns 400 `message_rejected`.</li><li>Daily token budget per caller; exhausted budget returns 429 `assistant_budget_exhausted` with `Retry-After`.</li><li>`GroqAssistant` calls Groq with tools `search_slots` (read-only slots) and `search_clinic_info` (clinic knowledge vectors).</li><li>Applies guardrails to the reply and records token usage for the caller.</li><li>On missing config or Groq failure, a message with a date gets a deterministic slot fallback; other messages return 503 `assistant_unconfigured` or `assistant_unavailable`.</li><li>Success returns 200 with the reply.</li></ul> |
