export const SERVICE_UNAVAILABLE_MESSAGE =
  "We couldn't reach the clinic service. Your data is safe. Try again in a moment.";

/** True when the request failed because the API was not reachable, not because it rejected the action. */
export function isServiceUnavailable(error: unknown): boolean {
  const candidate = error as { code?: unknown; error?: { code?: unknown } } | null;
  const code = candidate?.code ?? candidate?.error?.code;
  return (
    code === 'upstream_unavailable' ||
    code === 'session_refresh_unavailable' ||
    code === 'service_not_ready'
  );
}
