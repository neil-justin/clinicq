# Health and readiness

Part of [Endpoint behavior notes](README.md).

| Endpoint | How the request is handled |
| --- | --- |
| `GET /health` | <ul><li>No bearer token. Liveness only: returns 200 with `status` and `version`.</li><li>Does not touch Postgres or Redis.</li></ul> |
| `GET /health/live` | <ul><li>Same handler and response as `/health`.</li></ul> |
| `GET /health/ready` | <ul><li>`DependencyReadiness` probes Postgres and Redis in parallel through a circuit breaker.</li><li>Each dependency has a 2 second timeout; the breaker opens after 2 failures for 5 seconds.</li><li>Postgres is required: `SELECT 1` on writer and reader; pool saturation reports `degraded`.</li><li>Redis is optional: healthy, degraded, or disabled when not configured.</li><li>Returns 200 `ready` only when all required dependencies are healthy; otherwise 503 `not_ready`.</li><li>Used by Render health checks, deploy verification, and the Grafana synthetic probe.</li></ul> |
