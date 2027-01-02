// Same-origin BFF for the Angular web client. Keeps API tokens server-side,
// gives the browser only an HttpOnly session cookie and CSRF token, and proxies
// allowlisted /v1 requests with the session's bearer token.

export const SESSION_COOKIE = '__Host-clinicq_session';
const BFF_ONLY_PATHS = new Set([
  '/v1/auth/token',
  '/v1/auth/refresh',
  '/v1/auth/revoke',
  '/v1/auth/google',
]);
const STATE_CHANGING = new Set(['POST', 'PUT', 'PATCH', 'DELETE']);
const REFRESH_WINDOW_MS = 30_000;
// Render free instances take up to about a minute to boot after spin-down.
const COLD_START_BUDGET_MS = 75_000;
const PREWARM_INTERVAL_MS = 30_000;
let lastPrewarmAt = 0;
const PUBLIC_POST_PATHS = new Set([
  '/v1/auth/signup',
  '/v1/auth/verify-email',
  '/v1/auth/resend-verification',
  '/v1/auth/forgot-password',
  '/v1/auth/reset-password',
]);
const PUBLIC_GET_PATHS = new Set(['/v1/doctors', '/v1/services', '/v1/slots']);

const memorySessions = new Map();
const memoryRefreshInFlight = new Map();

function nowMs() {
  return Date.now();
}

function randomToken(bytes = 32) {
  const bytesArray = new Uint8Array(bytes);
  crypto.getRandomValues(bytesArray);
  let raw = '';
  for (const byte of bytesArray) raw += String.fromCharCode(byte);
  return btoa(raw).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

function constantTimeEqual(left, right) {
  if (typeof left !== 'string' || typeof right !== 'string') return false;
  const leftBytes = new TextEncoder().encode(left);
  const rightBytes = new TextEncoder().encode(right);
  if (leftBytes.length !== rightBytes.length) return false;
  let diff = 0;
  for (let index = 0; index < leftBytes.length; index++)
    diff |= leftBytes[index] ^ rightBytes[index];
  return diff === 0;
}

function sessionCookie(value, maxAgeSeconds) {
  const attributes = [
    `${SESSION_COOKIE}=${value}`,
    'Path=/',
    'HttpOnly',
    'Secure',
    'SameSite=Strict',
    `Max-Age=${Math.max(0, Math.floor(maxAgeSeconds))}`,
  ];
  return attributes.join('; ');
}

function clearSessionCookie() {
  return sessionCookie('', 0);
}

function readSessionCookie(request) {
  const header = request.headers.get('Cookie');
  if (!header) return null;
  for (const part of header.split(';')) {
    const [name, ...rest] = part.trim().split('=');
    if (name === SESSION_COOKIE) return rest.join('=') || null;
  }
  return null;
}

function expiresInSeconds(isoUtc) {
  const expires = Date.parse(isoUtc);
  if (!Number.isFinite(expires)) return 0;
  return Math.max(1, Math.floor((expires - nowMs()) / 1000));
}

function sessionExpired(session) {
  const refreshExpires = Date.parse(session.refreshTokenExpiresAtUtc);
  return !Number.isFinite(refreshExpires) || refreshExpires <= nowMs();
}

function accessExpiresSoon(session) {
  const accessExpires = Date.parse(session.accessTokenExpiresAtUtc);
  return !Number.isFinite(accessExpires) || accessExpires - nowMs() <= REFRESH_WINDOW_MS;
}

function accessExpired(session) {
  const accessExpires = Date.parse(session.accessTokenExpiresAtUtc);
  return !Number.isFinite(accessExpires) || accessExpires <= nowMs();
}

function sessionView(session) {
  return {
    authenticated: true,
    role: session.role,
    expiresAtUtc: session.accessTokenExpiresAtUtc,
    refreshTokenExpiresAtUtc: session.refreshTokenExpiresAtUtc,
    csrfToken: session.csrfToken,
  };
}

function problem(status, code, detail, title = code, headers = {}) {
  return jsonResponse({ type: 'about:blank', title, status, detail, code }, status, headers);
}

function jsonResponse(body, status = 200, headers = {}) {
  return new Response(JSON.stringify(body), {
    status,
    headers: {
      'Content-Type': 'application/json; charset=utf-8',
      'Cache-Control': 'no-store',
      'X-Content-Type-Options': 'nosniff',
      'Referrer-Policy': 'no-referrer',
      ...headers,
    },
  });
}

function sessionStoreStub(env, id) {
  const namespace = env.SESSIONS;
  if (!namespace) return null;
  if (typeof namespace.getByName === 'function') return namespace.getByName(id);
  if (typeof namespace.idFromName === 'function' && typeof namespace.get === 'function')
    return namespace.get(namespace.idFromName(id));
  return namespace;
}

async function readSession(env, id) {
  if (!id) return null;
  let session = null;
  const stub = sessionStoreStub(env, id);
  if (stub) {
    const response = await stub.fetch(`https://session-store/${encodeURIComponent(id)}`);
    if (!response.ok) return null;
    session = await response.json();
  } else {
    session = memorySessions.get(id) ?? null;
  }
  if (!session) return null;
  if (sessionExpired(session)) {
    await deleteSession(env, id);
    return null;
  }
  return session;
}

async function writeSession(env, session) {
  const stub = sessionStoreStub(env, session.id);
  if (stub) {
    const response = await stub.fetch(`https://session-store/${encodeURIComponent(session.id)}`, {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(session),
    });
    if (!response.ok) throw new Error(`session store failed: ${response.status}`);
    return;
  }
  memorySessions.set(session.id, session);
}

async function deleteSession(env, id) {
  const stub = sessionStoreStub(env, id);
  if (stub) {
    await stub.fetch(`https://session-store/${encodeURIComponent(id)}`, { method: 'DELETE' });
    return;
  }
  memorySessions.delete(id);
}

function apiOrigin(env) {
  const origin = (env.API_ORIGIN ?? '').trim().replace(/\/$/, '');
  if (!/^https?:\/\/[^/\s]+$/.test(origin)) throw new Error('API_ORIGIN is not configured');
  return origin;
}

function requestUrl(env, path) {
  return `${apiOrigin(env)}${path}`;
}

async function callApi(env, path, init) {
  const url = requestUrl(env, path);
  try {
    const fetcher = env.API_FETCH ?? fetch;
    return await fetcher(url, init);
  } catch {
    return null;
  }
}

function sleep(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

// Exponential backoff with jitter, capped so a booting instance is still noticed quickly.
function retryDelay(attempt) {
  const ceiling = Math.min(3_000, 500 * 2 ** attempt);
  return ceiling / 2 + Math.random() * (ceiling / 2);
}

// Render returns HTML gateway errors, and a booting instance can also answer 503.
function transientUpstreamFailure(response) {
  return !response || response.status === 502 || response.status === 503 || response.status === 504;
}

async function cancelBody(response) {
  await response?.body?.cancel().catch(() => {});
}

async function callApiUntil(env, path, init, deadline) {
  const remaining = deadline - nowMs();
  if (remaining <= 0) return null;
  const url = requestUrl(env, path);
  try {
    const fetcher = env.API_FETCH ?? fetch;
    return await fetcher(url, { ...init, signal: AbortSignal.timeout(remaining) });
  } catch {
    return null;
  }
}

// Reads can be replayed, so keep asking while a spun-down instance boots.
async function callApiWithRetry(env, path, init) {
  const deadline = nowMs() + COLD_START_BUDGET_MS;
  let response = null;
  for (let attempt = 0; ; attempt++) {
    response = await callApiUntil(env, path, init, deadline);
    if (!transientUpstreamFailure(response)) return response;
    const remaining = deadline - nowMs();
    if (remaining <= 0) return response;
    await cancelBody(response);
    await sleep(Math.min(retryDelay(attempt), remaining));
  }
}

// Writes and token rotation cannot be replayed. Wake the API through the
// side-effect-free readiness endpoint, then let the caller send its request once.
async function ensureApiReady(env) {
  const deadline = nowMs() + COLD_START_BUDGET_MS;
  for (let attempt = 0; ; attempt++) {
    const response = await callApiUntil(
      env,
      '/health/ready',
      { headers: { Accept: 'application/json' } },
      deadline,
    );
    if (response?.ok) {
      await cancelBody(response);
      return true;
    }
    if (response && !transientUpstreamFailure(response)) {
      await cancelBody(response);
      return false;
    }
    const remaining = deadline - nowMs();
    if (remaining <= 0) return false;
    await cancelBody(response);
    await sleep(Math.min(retryDelay(attempt), remaining));
  }
}

function prewarmApi(env, ctx) {
  if (env.PREWARM_API !== '1' || typeof ctx?.waitUntil !== 'function') return;
  const now = nowMs();
  if (now - lastPrewarmAt < PREWARM_INTERVAL_MS) return;
  lastPrewarmAt = now;
  ctx.waitUntil(ensureApiReady(env).catch(() => {}));
}

async function readJsonBody(request) {
  try {
    const value = await request.json();
    return value && typeof value === 'object' && !Array.isArray(value) ? value : null;
  } catch {
    return null;
  }
}

function sameOrigin(request) {
  const origin = request.headers.get('Origin');
  if (!origin) return true;
  return origin === new URL(request.url).origin;
}

const JSON_CONTENT_TYPES = new Set(['application/json', 'application/problem+json']);

function isProblemPayload(value) {
  if (!value || typeof value !== 'object' || Array.isArray(value)) return false;
  return (
    typeof value.title === 'string' ||
    typeof value.detail === 'string' ||
    typeof value.code === 'string' ||
    typeof value.status === 'number'
  );
}

async function passThroughProblem(upstream, unavailableDetail) {
  const body = await upstream.text();
  const contentType = (upstream.headers.get('Content-Type') ?? '')
    .split(';')[0]
    .trim()
    .toLowerCase();
  const retryAfter = upstream.headers.get('Retry-After');
  if (JSON_CONTENT_TYPES.has(contentType)) {
    try {
      if (isProblemPayload(JSON.parse(body))) {
        const headers = {
          'Content-Type': 'application/problem+json; charset=utf-8',
          'Cache-Control': 'no-store',
          'X-Content-Type-Options': 'nosniff',
        };
        if (retryAfter) headers['Retry-After'] = retryAfter;
        return new Response(body, { status: upstream.status, headers });
      }
    } catch {
      // fall through to the sanitized problem below
    }
  }
  // Gateways such as Render return HTML error pages when the API is cold or restarting.
  // Never relay that markup (or any non-problem body) to the browser as a form error.
  const status = upstream.status >= 500 ? upstream.status : 502;
  return problem(
    status,
    'upstream_unavailable',
    unavailableDetail,
    'upstream_unavailable',
    retryAfter ? { 'Retry-After': retryAfter } : {},
  );
}

function validTokenResponse(payload) {
  return (
    payload &&
    typeof payload.token === 'string' &&
    typeof payload.refreshToken === 'string' &&
    typeof payload.role === 'string' &&
    typeof payload.expiresAtUtc === 'string' &&
    typeof payload.refreshTokenExpiresAtUtc === 'string'
  );
}

async function createSessionFromTokenResponse(env, tokens) {
  const id = randomToken();
  const session = {
    id,
    csrfToken: randomToken(),
    role: tokens.role,
    accessToken: tokens.token,
    accessTokenExpiresAtUtc: tokens.expiresAtUtc,
    refreshToken: tokens.refreshToken,
    refreshTokenExpiresAtUtc: tokens.refreshTokenExpiresAtUtc,
    createdAtUtc: new Date().toISOString(),
  };
  await writeSession(env, session);
  return session;
}

async function login(request, env) {
  if (!sameOrigin(request))
    return problem(403, 'csrf_failed', 'Cross-origin requests are not allowed.', 'csrf_failed');
  const body = await readJsonBody(request);
  if (
    !body ||
    typeof body.email !== 'string' ||
    !body.email.trim() ||
    typeof body.password !== 'string' ||
    !body.password
  )
    return problem(400, 'invalid_body', 'Body must contain email and password.', 'invalid_body');

  if (!(await ensureApiReady(env)))
    return problem(
      503,
      'service_not_ready',
      'Sign-in service is still waking up.',
      'service_not_ready',
      { 'Retry-After': '4' },
    );
  const upstream = await callApi(env, '/v1/auth/token', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
    body: JSON.stringify({ email: body.email.trim(), password: body.password }),
  });
  if (!upstream)
    return problem(
      502,
      'upstream_unavailable',
      'Sign-in service is unavailable.',
      'upstream_unavailable',
    );
  if (!upstream.ok)
    return passThroughProblem(upstream, 'Sign-in service is unavailable. Try again.');

  const tokens = await upstream.json().catch(() => null);
  if (!validTokenResponse(tokens))
    return problem(
      502,
      'invalid_upstream_response',
      'Sign-in service returned an invalid response.',
      'upstream_error',
    );

  const session = await createSessionFromTokenResponse(env, tokens);
  return jsonResponse(sessionView(session), 200, {
    'Set-Cookie': sessionCookie(session.id, expiresInSeconds(session.refreshTokenExpiresAtUtc)),
  });
}

async function googleLogin(request, env) {
  if (!sameOrigin(request))
    return problem(403, 'csrf_failed', 'Cross-origin requests are not allowed.', 'csrf_failed');
  const body = await readJsonBody(request);
  if (!body || typeof body.idToken !== 'string' || !body.idToken.trim())
    return problem(400, 'invalid_body', 'Body must contain idToken.', 'invalid_body');

  if (!(await ensureApiReady(env)))
    return problem(
      503,
      'service_not_ready',
      'Google sign-in service is still waking up.',
      'service_not_ready',
      { 'Retry-After': '4' },
    );
  const upstream = await callApi(env, '/v1/auth/google', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
    body: JSON.stringify({ idToken: body.idToken.trim() }),
  });
  if (!upstream)
    return problem(
      502,
      'upstream_unavailable',
      'Google sign-in service is unavailable.',
      'upstream_unavailable',
    );
  if (!upstream.ok)
    return passThroughProblem(upstream, 'Google sign-in service is unavailable. Try again.');

  const tokens = await upstream.json().catch(() => null);
  if (!validTokenResponse(tokens))
    return problem(
      502,
      'invalid_upstream_response',
      'Google sign-in returned an invalid response.',
      'upstream_error',
    );
  const session = await createSessionFromTokenResponse(env, tokens);
  return jsonResponse(sessionView(session), 200, {
    'Set-Cookie': sessionCookie(session.id, expiresInSeconds(session.refreshTokenExpiresAtUtc)),
  });
}

async function currentSession(request, env) {
  const id = readSessionCookie(request);
  if (!id) return null;
  return readSession(env, id);
}

function csrfValid(request, session) {
  return constantTimeEqual(request.headers.get('X-CSRF-Token'), session.csrfToken);
}

async function refreshSession(env, session) {
  if (!(await ensureApiReady(env))) return { state: 'unavailable' };
  const stub = sessionStoreStub(env, session.id);
  if (stub) {
    let response;
    try {
      response = await stub.fetch(
        `https://session-store/${encodeURIComponent(session.id)}/refresh`,
        {
          method: 'POST',
          headers: { 'X-Expected-Refresh-Token': session.refreshToken },
        },
      );
    } catch {
      return { state: 'unavailable' };
    }
    if (response.status === 401) return { state: 'expired' };
    if (!response.ok) return { state: 'unavailable' };
    const payload = await response.json().catch(() => null);
    if (!payload || !payload.session) return { state: 'unavailable' };
    return payload.state === 'ok'
      ? { state: 'ok', session: payload.session }
      : { state: 'unavailable' };
  }

  const inFlight = memoryRefreshInFlight.get(session.id);
  if (inFlight) return inFlight;
  const pending = (async () => {
    const current = memorySessions.get(session.id) ?? null;
    if (!current) return { state: 'expired' };
    if (sessionExpired(current)) {
      memorySessions.delete(session.id);
      return { state: 'expired' };
    }
    // another request already rotated this session; reuse its successor
    if (current.refreshToken !== session.refreshToken) return { state: 'ok', session: current };
    const upstream = await callApi(env, '/v1/auth/refresh', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
      body: JSON.stringify({ refreshToken: current.refreshToken }),
    });
    if (!upstream) return { state: 'unavailable' };
    if (upstream.status === 401 || upstream.status === 400) {
      memorySessions.delete(session.id);
      return { state: 'expired' };
    }
    if (!upstream.ok) return { state: 'unavailable' };
    const tokens = await upstream.json().catch(() => null);
    if (!validTokenResponse(tokens)) return { state: 'unavailable' };
    const updated = {
      ...current,
      role: tokens.role,
      accessToken: tokens.token,
      accessTokenExpiresAtUtc: tokens.expiresAtUtc,
      refreshToken: tokens.refreshToken,
      refreshTokenExpiresAtUtc: tokens.refreshTokenExpiresAtUtc,
      updatedAtUtc: new Date().toISOString(),
    };
    memorySessions.set(session.id, updated);
    return { state: 'ok', session: updated };
  })();
  memoryRefreshInFlight.set(session.id, pending);
  try {
    return await pending;
  } finally {
    memoryRefreshInFlight.delete(session.id);
  }
}

async function expiredSessionResponse(env, session) {
  if (session) await deleteSession(env, session.id);
  return problem(
    401,
    'session_expired',
    'Your session expired. Sign in again.',
    'session_expired',
    { 'Set-Cookie': clearSessionCookie() },
  );
}

async function revokeUpstream(env, session) {
  return callApi(env, '/v1/auth/revoke', {
    method: 'POST',
    headers: { Authorization: `Bearer ${session.accessToken}` },
  });
}

async function logout(request, env) {
  const session = await currentSession(request, env);
  if (!session) return problem(401, 'unauthenticated', 'No active session.', 'unauthenticated');
  if (!sameOrigin(request) || !csrfValid(request, session))
    return problem(403, 'csrf_failed', 'CSRF token is missing or invalid.', 'csrf_failed');

  try {
    const revoke = await revokeUpstream(env, session);
    if (revoke?.status === 401) {
      const refreshed = await refreshSession(env, session);
      if (refreshed.state === 'ok') await revokeUpstream(env, refreshed.session);
    }
  } catch {
    // local logout still clears the browser session when the API is unreachable
  }
  await deleteSession(env, session.id);
  return new Response(null, {
    status: 204,
    headers: {
      'Set-Cookie': clearSessionCookie(),
      'Cache-Control': 'no-store',
      'X-Content-Type-Options': 'nosniff',
    },
  });
}

async function sessionInfo(request, env, ctx) {
  prewarmApi(env, ctx);
  const session = await currentSession(request, env);
  if (!session) return problem(401, 'unauthenticated', 'No active session.', 'unauthenticated');
  return jsonResponse(sessionView(session), 200);
}

async function refreshSessionHandler(request, env) {
  const session = await currentSession(request, env);
  if (!session) return problem(401, 'unauthenticated', 'No active session.', 'unauthenticated');
  if (!sameOrigin(request) || !csrfValid(request, session))
    return problem(403, 'csrf_failed', 'CSRF token is missing or invalid.', 'csrf_failed');

  const result = await refreshSession(env, session);
  if (result.state === 'expired') return expiredSessionResponse(env, session);
  if (result.state !== 'ok')
    return problem(
      502,
      'session_refresh_unavailable',
      'Could not renew your session. Try again.',
      'session_refresh_unavailable',
    );
  return jsonResponse(sessionView(result.session), 200, {
    'Set-Cookie': sessionCookie(
      result.session.id,
      expiresInSeconds(result.session.refreshTokenExpiresAtUtc),
    ),
  });
}

function isAllowedProxyPath(pathname) {
  return pathname.startsWith('/v1/') && !BFF_ONLY_PATHS.has(pathname);
}

async function proxyOnce(request, env, url, session, body) {
  const headers = new Headers();
  for (const [name, value] of request.headers) {
    const lower = name.toLowerCase();
    if (
      lower === 'host' ||
      lower === 'cookie' ||
      lower === 'authorization' ||
      lower === 'x-csrf-token' ||
      lower === 'cf-connecting-ip' ||
      lower === 'cf-ray' ||
      lower === 'x-forwarded-for'
    )
      continue;
    headers.set(name, value);
  }
  if (session) headers.set('Authorization', `Bearer ${session.accessToken}`);

  const init = {
    method: request.method,
    headers,
    body: body && body.byteLength > 0 ? body : undefined,
    redirect: 'manual',
  };
  const path = `${url.pathname}${url.search}`;
  const upstream =
    request.method === 'GET' || request.method === 'HEAD'
      ? await callApiWithRetry(env, path, init)
      : await callApi(env, path, init);
  if (!upstream) return null;

  const responseHeaders = new Headers();
  for (const [name, value] of upstream.headers) {
    if (name.toLowerCase() === 'set-cookie' || name.toLowerCase() === 'content-encoding') continue;
    responseHeaders.append(name, value);
  }
  responseHeaders.set('Cache-Control', responseHeaders.get('Cache-Control') ?? 'no-store');
  responseHeaders.set('X-Content-Type-Options', 'nosniff');
  return new Response(upstream.body, { status: upstream.status, headers: responseHeaders });
}

async function proxyApi(request, env, url) {
  if (!isAllowedProxyPath(url.pathname))
    return problem(
      404,
      'not_found',
      'Route is not available through the browser session.',
      'not_found',
    );

  const isPublic =
    (request.method === 'POST' && PUBLIC_POST_PATHS.has(url.pathname)) ||
    (request.method === 'GET' && PUBLIC_GET_PATHS.has(url.pathname));
  let session = await currentSession(request, env);
  if (!session && !isPublic) {
    const hadCookie = Boolean(readSessionCookie(request));
    return problem(
      401,
      'unauthenticated',
      'Sign in to continue.',
      'unauthenticated',
      hadCookie ? { 'Set-Cookie': clearSessionCookie() } : {},
    );
  }
  if (STATE_CHANGING.has(request.method)) {
    const csrfOk = !session || isPublic || csrfValid(request, session);
    if (!sameOrigin(request) || !csrfOk)
      return problem(403, 'csrf_failed', 'CSRF token is missing or invalid.', 'csrf_failed');
  }

  const readBody =
    STATE_CHANGING.has(request.method) || request.method === 'DELETE'
      ? new Uint8Array(await request.arrayBuffer())
      : undefined;

  let refreshed = false;
  if (session && accessExpiresSoon(session)) {
    const result = await refreshSession(env, session);
    if (result.state === 'expired') return expiredSessionResponse(env, session);
    if (result.state === 'ok') {
      session = result.session;
      refreshed = true;
    } else if (accessExpired(session)) {
      return problem(
        502,
        'session_refresh_unavailable',
        'Could not renew your session. Try again.',
        'session_refresh_unavailable',
      );
    }
  }

  if (STATE_CHANGING.has(request.method) && !(await ensureApiReady(env)))
    return problem(502, 'upstream_unavailable', 'Service is unavailable.', 'upstream_unavailable');

  let response = await proxyOnce(request, env, url, session, readBody);
  if (!response)
    return problem(502, 'upstream_unavailable', 'Service is unavailable.', 'upstream_unavailable');

  if (session && response.status === 401 && !refreshed) {
    const result = await refreshSession(env, session);
    if (result.state === 'expired') return expiredSessionResponse(env, session);
    if (result.state !== 'ok')
      return problem(
        502,
        'session_refresh_unavailable',
        'Could not renew your session. Try again.',
        'session_refresh_unavailable',
      );
    session = result.session;
    refreshed = true;
    response = await proxyOnce(request, env, url, session, readBody);
    if (!response)
      return problem(
        502,
        'upstream_unavailable',
        'Service is unavailable.',
        'upstream_unavailable',
      );
  }

  if (session && response.status === 401) return expiredSessionResponse(env, session);
  return response;
}

export async function handleRequest(request, env, ctx) {
  const url = new URL(request.url);
  try {
    if (url.pathname === '/bff/auth/login' && request.method === 'POST')
      return await login(request, env);
    if (url.pathname === '/bff/auth/google' && request.method === 'POST')
      return await googleLogin(request, env);
    if (url.pathname === '/bff/auth/logout' && request.method === 'POST')
      return await logout(request, env);
    if (url.pathname === '/bff/auth/refresh' && request.method === 'POST')
      return await refreshSessionHandler(request, env);
    if (url.pathname === '/bff/session' && request.method === 'GET')
      return await sessionInfo(request, env, ctx);
    if (url.pathname.startsWith('/bff/'))
      return problem(404, 'not_found', 'No such session endpoint.', 'not_found');
    if (url.pathname === '/v1' || url.pathname.startsWith('/v1/'))
      return await proxyApi(request, env, url);
    if (env.ASSETS?.fetch) return env.ASSETS.fetch(request);
    return new Response('Not found', { status: 404 });
  } catch (error) {
    if (error instanceof Error && error.message === 'API_ORIGIN is not configured')
      return problem(
        500,
        'bff_not_configured',
        'Session service is not configured.',
        'bff_not_configured',
      );
    return problem(500, 'internal_error', 'Request failed.', 'internal_error');
  }
}
