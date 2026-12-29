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

const memorySessions = new Map();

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

function sessionView(session) {
  return {
    authenticated: true,
    role: session.role,
    expiresAtUtc: session.accessTokenExpiresAtUtc,
    refreshTokenExpiresAtUtc: session.refreshTokenExpiresAtUtc,
    csrfToken: session.csrfToken,
  };
}

function problem(status, code, detail, title = code) {
  return jsonResponse({ type: 'about:blank', title, status, detail, code }, status);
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
    if (response.status === 404) return null;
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

async function readJsonBody(request) {
  try {
    const value = await request.json();
    return value && typeof value === 'object' && !Array.isArray(value) ? value : null;
  } catch {
    return null;
  }
}

async function passThroughProblem(upstream) {
  const body = await upstream.text();
  const headers = {
    'Content-Type': upstream.headers.get('Content-Type') ?? 'application/problem+json',
  };
  const retryAfter = upstream.headers.get('Retry-After');
  if (retryAfter) headers['Retry-After'] = retryAfter;
  if (!body)
    return new Response(null, {
      status: upstream.status,
      headers: { ...headers, 'Cache-Control': 'no-store', 'X-Content-Type-Options': 'nosniff' },
    });
  return new Response(body, {
    status: upstream.status,
    headers: { ...headers, 'Cache-Control': 'no-store', 'X-Content-Type-Options': 'nosniff' },
  });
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
  const body = await readJsonBody(request);
  if (
    !body ||
    typeof body.email !== 'string' ||
    !body.email.trim() ||
    typeof body.password !== 'string' ||
    !body.password
  )
    return problem(400, 'invalid_body', 'Body must contain email and password.', 'invalid_body');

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
  if (!upstream.ok) return passThroughProblem(upstream);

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

async function currentSession(request, env) {
  const id = readSessionCookie(request);
  if (!id) return null;
  return readSession(env, id);
}

function csrfValid(request, session) {
  return constantTimeEqual(request.headers.get('X-CSRF-Token'), session.csrfToken);
}

async function revokeUpstream(env, session) {
  await callApi(env, '/v1/auth/revoke', {
    method: 'POST',
    headers: { Authorization: `Bearer ${session.accessToken}` },
  });
}

async function logout(request, env) {
  const session = await currentSession(request, env);
  if (!session) return problem(401, 'unauthenticated', 'No active session.', 'unauthenticated');
  if (!csrfValid(request, session))
    return problem(403, 'csrf_failed', 'CSRF token is missing or invalid.', 'csrf_failed');

  await revokeUpstream(env, session).catch(() => undefined);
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

async function sessionInfo(request, env) {
  const session = await currentSession(request, env);
  if (!session) return problem(401, 'unauthenticated', 'No active session.', 'unauthenticated');
  return jsonResponse(sessionView(session), 200);
}

function isAllowedProxyPath(pathname) {
  return pathname.startsWith('/v1/') && !BFF_ONLY_PATHS.has(pathname);
}

async function proxyApi(request, env, url) {
  if (!isAllowedProxyPath(url.pathname))
    return problem(
      404,
      'not_found',
      'Route is not available through the browser session.',
      'not_found',
    );

  const cookieId = readSessionCookie(request);
  const session = cookieId ? await readSession(env, cookieId) : null;
  if (!session) {
    const headers = cookieId ? { 'Set-Cookie': clearSessionCookie() } : {};
    return jsonResponse(
      {
        type: 'about:blank',
        title: 'unauthenticated',
        status: 401,
        detail: 'Sign in to continue.',
        code: 'unauthenticated',
      },
      401,
      headers,
    );
  }
  if (STATE_CHANGING.has(request.method) && !csrfValid(request, session))
    return problem(403, 'csrf_failed', 'CSRF token is missing or invalid.', 'csrf_failed');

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
  headers.set('Authorization', `Bearer ${session.accessToken}`);

  const body =
    STATE_CHANGING.has(request.method) || request.method === 'DELETE'
      ? await request.arrayBuffer()
      : undefined;
  const upstream = await callApi(env, `${url.pathname}${url.search}`, {
    method: request.method,
    headers,
    body: body && body.byteLength > 0 ? body : undefined,
    redirect: 'manual',
  });
  if (!upstream)
    return problem(502, 'upstream_unavailable', 'Service is unavailable.', 'upstream_unavailable');

  const responseHeaders = new Headers();
  for (const [name, value] of upstream.headers) {
    if (name.toLowerCase() === 'set-cookie' || name.toLowerCase() === 'content-encoding') continue;
    responseHeaders.append(name, value);
  }
  responseHeaders.set('Cache-Control', responseHeaders.get('Cache-Control') ?? 'no-store');
  responseHeaders.set('X-Content-Type-Options', 'nosniff');
  return new Response(upstream.body, { status: upstream.status, headers: responseHeaders });
}

export async function handleRequest(request, env) {
  const url = new URL(request.url);
  try {
    if (url.pathname === '/bff/auth/login' && request.method === 'POST')
      return await login(request, env);
    if (url.pathname === '/bff/auth/logout' && request.method === 'POST')
      return await logout(request, env);
    if (url.pathname === '/bff/session' && request.method === 'GET')
      return await sessionInfo(request, env);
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
