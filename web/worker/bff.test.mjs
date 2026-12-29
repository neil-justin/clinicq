import assert from 'node:assert/strict';
import { test } from 'node:test';
import { handleRequest, SESSION_COOKIE } from './bff.mjs';

const origin = 'https://api.example.test';

function json(body, status = 200, headers = {}) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json', ...headers },
  });
}

function tokenResponse(overrides = {}) {
  return {
    token: 'access-token-secret',
    expiresAtUtc: new Date(Date.now() + 15 * 60_000).toISOString(),
    role: 'patient',
    refreshToken: 'refresh-token-secret',
    refreshTokenExpiresAtUtc: new Date(Date.now() + 30 * 86_400_000).toISOString(),
    ...overrides,
  };
}

function cookieFrom(response) {
  const header = response.headers.get('Set-Cookie') ?? '';
  const match = header.match(new RegExp(`${SESSION_COOKIE}=([^;]*)`));
  return match?.[1] ?? '';
}

function loginRequest(
  body = { email: 'ana@example.test', password: 'correct horse battery staple' },
) {
  return new Request('https://web.example.test/bff/auth/login', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  });
}

test('login stores tokens server-side and returns only session metadata plus hardened cookie', async () => {
  const upstreamCalls = [];
  const env = {
    API_ORIGIN: origin,
    API_FETCH: async (url, init) => {
      upstreamCalls.push({ url, init });
      assert.equal(url, `${origin}/v1/auth/token`);
      return json(tokenResponse());
    },
  };

  const response = await handleRequest(loginRequest(), env);

  assert.equal(response.status, 200);
  const body = await response.json();
  assert.equal(body.authenticated, true);
  assert.equal(body.role, 'patient');
  assert.ok(body.csrfToken);
  assert.equal(JSON.stringify(body).includes('access-token-secret'), false);
  assert.equal(JSON.stringify(body).includes('refresh-token-secret'), false);
  const cookie = response.headers.get('Set-Cookie');
  assert.match(cookie, /HttpOnly/);
  assert.match(cookie, /Secure/);
  assert.match(cookie, /SameSite=Strict/);
  assert.match(cookie, /Path=\//);
  assert.ok(cookieFrom(response));
  assert.equal(response.headers.get('Cache-Control'), 'no-store');
  assert.equal(upstreamCalls.length, 1);
});

test('login passes through API problem responses without setting a cookie', async () => {
  const env = {
    API_ORIGIN: origin,
    API_FETCH: async () =>
      json(
        {
          type: 'about:blank',
          title: 'invalid_credentials',
          status: 401,
          code: 'invalid_credentials',
        },
        401,
      ),
  };

  const response = await handleRequest(loginRequest(), env);

  assert.equal(response.status, 401);
  assert.equal(response.headers.get('Set-Cookie'), null);
  assert.equal((await response.json()).code, 'invalid_credentials');
});

test('session lookup returns role and CSRF token from the cookie session only', async () => {
  const env = {
    API_ORIGIN: origin,
    API_FETCH: async () => json(tokenResponse({ role: 'staff' })),
  };
  const login = await handleRequest(loginRequest(), env);
  const cookie = `${SESSION_COOKIE}=${cookieFrom(login)}`;
  const csrf = (await login.json()).csrfToken;

  const session = await handleRequest(
    new Request('https://web.example.test/bff/session', { headers: { Cookie: cookie } }),
    env,
  );

  assert.equal(session.status, 200);
  const body = await session.json();
  assert.equal(body.role, 'staff');
  assert.equal(body.csrfToken, csrf);

  const anonymous = await handleRequest(new Request('https://web.example.test/bff/session'), env);
  assert.equal(anonymous.status, 401);
});

test('proxy attaches the bearer token, strips browser auth headers and enforces CSRF on writes', async () => {
  const seen = [];
  const env = {
    API_ORIGIN: origin,
    API_FETCH: async (url, init) => {
      seen.push({ url, init });
      if (url.endsWith('/v1/auth/token')) return json(tokenResponse());
      if (url.endsWith('/v1/auth/revoke')) return new Response(null, { status: 204 });
      return json({ id: 'patient-1', name: 'Ana' });
    },
  };
  const login = await handleRequest(loginRequest(), env);
  const cookie = `${SESSION_COOKIE}=${cookieFrom(login)}`;
  const csrf = (await login.json()).csrfToken;

  const read = await handleRequest(
    new Request('https://web.example.test/v1/patients/me?x=1', { headers: { Cookie: cookie } }),
    env,
  );
  assert.equal(read.status, 200);
  const readCall = seen.at(-1);
  assert.equal(readCall.url, `${origin}/v1/patients/me?x=1`);
  assert.equal(readCall.init.headers.get('Authorization'), 'Bearer access-token-secret');
  assert.equal(readCall.init.headers.get('Cookie'), null);

  const writeWithoutCsrf = await handleRequest(
    new Request('https://web.example.test/v1/waitlist', {
      method: 'POST',
      headers: { Cookie: cookie, 'Content-Type': 'application/json' },
      body: '{}',
    }),
    env,
  );
  assert.equal(writeWithoutCsrf.status, 403);
  assert.equal((await writeWithoutCsrf.json()).code, 'csrf_failed');

  const writeWithCsrf = await handleRequest(
    new Request('https://web.example.test/v1/waitlist', {
      method: 'POST',
      headers: { Cookie: cookie, 'Content-Type': 'application/json', 'X-CSRF-Token': csrf },
      body: '{"doctorId":"d1"}',
    }),
    env,
  );
  assert.equal(writeWithCsrf.status, 200);
  const writeCall = seen.at(-1);
  assert.equal(writeCall.init.method, 'POST');
  assert.equal(writeCall.init.headers.get('X-CSRF-Token'), null);
  assert.equal(new TextDecoder().decode(writeCall.init.body), '{"doctorId":"d1"}');
});

test('proxy blocks direct token, refresh, revoke and google endpoints', async () => {
  const env = { API_ORIGIN: origin, API_FETCH: async () => assert.fail('must not call upstream') };

  for (const path of ['/v1/auth/token', '/v1/auth/refresh', '/v1/auth/revoke', '/v1/auth/google']) {
    const response = await handleRequest(
      new Request(`https://web.example.test${path}`, { method: 'POST', body: '{}' }),
      env,
    );
    assert.equal(response.status, 404, path);
  }
});

test('logout revokes upstream, requires CSRF, deletes the session and clears the cookie', async () => {
  const seen = [];
  const env = {
    API_ORIGIN: origin,
    API_FETCH: async (url, init) => {
      seen.push({ url, init });
      if (url.endsWith('/v1/auth/token')) return json(tokenResponse());
      if (url.endsWith('/v1/auth/revoke')) return new Response(null, { status: 204 });
      return new Response(null, { status: 404 });
    },
  };
  const login = await handleRequest(loginRequest(), env);
  const cookie = `${SESSION_COOKIE}=${cookieFrom(login)}`;
  const csrf = (await login.json()).csrfToken;

  const forbidden = await handleRequest(
    new Request('https://web.example.test/bff/auth/logout', {
      method: 'POST',
      headers: { Cookie: cookie },
    }),
    env,
  );
  assert.equal(forbidden.status, 403);

  const logout = await handleRequest(
    new Request('https://web.example.test/bff/auth/logout', {
      method: 'POST',
      headers: { Cookie: cookie, 'X-CSRF-Token': csrf },
    }),
    env,
  );
  assert.equal(logout.status, 204);
  assert.match(logout.headers.get('Set-Cookie'), /Max-Age=0/);
  const revoke = seen.find((call) => call.url.endsWith('/v1/auth/revoke'));
  assert.equal(revoke.init.headers.Authorization, 'Bearer access-token-secret');

  const after = await handleRequest(
    new Request('https://web.example.test/bff/session', { headers: { Cookie: cookie } }),
    env,
  );
  assert.equal(after.status, 401);
});

test('missing API runtime configuration is reported without leaking details', async () => {
  const response = await handleRequest(loginRequest(), {});

  assert.equal(response.status, 500);
  assert.equal((await response.json()).code, 'bff_not_configured');
});
