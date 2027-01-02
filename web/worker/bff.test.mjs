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

function readyFetch(handler) {
  return async (url, init) => {
    if (url === `${origin}/health/ready`) return new Response(null, { status: 200 });
    return handler(url, init);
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
    API_FETCH: readyFetch(async (url, init) => {
      upstreamCalls.push({ url, init });
      assert.equal(url, `${origin}/v1/auth/token`);
      return json(tokenResponse());
    }),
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
    API_FETCH: readyFetch(async () =>
      json(
        {
          type: 'about:blank',
          title: 'invalid_credentials',
          status: 401,
          code: 'invalid_credentials',
        },
        401,
      ),
    ),
  };

  const response = await handleRequest(loginRequest(), env);

  assert.equal(response.status, 401);
  assert.equal(response.headers.get('Set-Cookie'), null);
  assert.equal((await response.json()).code, 'invalid_credentials');
});

test('login turns an upstream HTML 502 page into a JSON problem without leaking markup', async () => {
  const html =
    '<!DOCTYPE html><html><head><title>502 Bad Gateway</title></head><body><h1>502 Bad Gateway</h1></body></html>';
  const env = {
    API_ORIGIN: origin,
    API_FETCH: readyFetch(
      async () =>
        new Response(html, {
          status: 502,
          statusText: 'Bad Gateway',
          headers: { 'Content-Type': 'text/html; charset=utf-8' },
        }),
    ),
  };

  const response = await handleRequest(loginRequest(), env);

  assert.equal(response.status, 502);
  assert.equal(response.headers.get('Content-Type'), 'application/json; charset=utf-8');
  assert.equal(response.headers.get('Set-Cookie'), null);
  assert.equal(response.headers.get('Cache-Control'), 'no-store');
  assert.equal(response.headers.get('X-Content-Type-Options'), 'nosniff');
  const body = await response.json();
  assert.equal(body.code, 'upstream_unavailable');
  assert.equal(JSON.stringify(body).includes('<'), false);
});

test('login does not relay malformed JSON error bodies from the upstream', async () => {
  const env = {
    API_ORIGIN: origin,
    API_FETCH: readyFetch(
      async () =>
        new Response('<html>gateway timeout</html>', {
          status: 504,
          headers: { 'Content-Type': 'application/json' },
        }),
    ),
  };

  const response = await handleRequest(loginRequest(), env);

  assert.equal(response.status, 504);
  const body = await response.json();
  assert.equal(body.code, 'upstream_unavailable');
  assert.equal(JSON.stringify(body).includes('gateway timeout'), false);
});

test('staging session lookup prewarms the API without delaying the response', async () => {
  let healthCalls = 0;
  const pending = [];
  const env = {
    API_ORIGIN: origin,
    PREWARM_API: '1',
    API_FETCH: async (url) => {
      if (url === `${origin}/health/ready`) {
        healthCalls++;
        return new Response(null, { status: 200 });
      }
      return new Response(null, { status: 404 });
    },
  };
  const ctx = { waitUntil: (promise) => pending.push(promise) };

  const response = await handleRequest(
    new Request('https://web.example.test/bff/session'),
    env,
    ctx,
  );

  assert.equal(response.status, 401);
  assert.equal(pending.length, 1);
  await Promise.all(pending);
  assert.equal(healthCalls, 1);
});

test('session lookup does not prewarm when staging prewarm is disabled', async () => {
  let healthCalls = 0;
  const pending = [];
  const env = {
    API_ORIGIN: origin,
    API_FETCH: async () => {
      healthCalls++;
      return new Response(null, { status: 200 });
    },
  };
  const ctx = { waitUntil: (promise) => pending.push(promise) };

  const response = await handleRequest(
    new Request('https://web.example.test/bff/session'),
    env,
    ctx,
  );

  assert.equal(response.status, 401);
  assert.equal(pending.length, 0);
  assert.equal(healthCalls, 0);
});

test('session lookup returns role and CSRF token from the cookie session only', async () => {
  const env = {
    API_ORIGIN: origin,
    API_FETCH: readyFetch(async () => json(tokenResponse({ role: 'staff' }))),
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
    API_FETCH: readyFetch(async (url, init) => {
      seen.push({ url, init });
      if (url.endsWith('/v1/auth/token')) return json(tokenResponse());
      if (url.endsWith('/v1/auth/revoke')) return new Response(null, { status: 204 });
      return json({ id: 'patient-1', name: 'Ana' });
    }),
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

test('public signup, verification, reset and discovery routes proxy without a session', async () => {
  const seen = [];
  const env = {
    API_ORIGIN: origin,
    API_FETCH: readyFetch(async (url, init) => {
      seen.push({ url, init });
      return json({ status: 'verification_sent' }, 202);
    }),
  };

  const signup = await handleRequest(
    new Request('https://web.example.test/v1/auth/signup', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ name: 'Ana', email: 'ana@example.test', password: 'x' }),
    }),
    env,
  );
  assert.equal(signup.status, 202);
  assert.equal(seen.at(-1).init.headers.get('Authorization'), null);
  assert.equal(new TextDecoder().decode(seen.at(-1).init.body).includes('ana@example.test'), true);

  for (const path of [
    '/v1/auth/verify-email',
    '/v1/auth/resend-verification',
    '/v1/auth/forgot-password',
    '/v1/auth/reset-password',
  ]) {
    const response = await handleRequest(
      new Request(`https://web.example.test${path}`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: '{}',
      }),
      env,
    );
    assert.equal(response.status, 202, path);
  }

  for (const path of ['/v1/doctors', '/v1/services', '/v1/slots?date=2026-12-30']) {
    const response = await handleRequest(new Request(`https://web.example.test${path}`), env);
    assert.equal(response.status, 202, path);
  }

  const protectedResponse = await handleRequest(
    new Request('https://web.example.test/v1/patients/me'),
    env,
  );
  assert.equal(protectedResponse.status, 401);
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
    API_FETCH: readyFetch(async (url, init) => {
      seen.push({ url, init });
      if (url.endsWith('/v1/auth/token')) return json(tokenResponse());
      if (url.endsWith('/v1/auth/revoke')) return new Response(null, { status: 204 });
      return new Response(null, { status: 404 });
    }),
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

test('proxy refreshes an expiring access token before forwarding', async () => {
  const calls = [];
  const env = {
    API_ORIGIN: origin,
    API_FETCH: readyFetch(async (url, init) => {
      calls.push({ url, auth: new Headers(init.headers).get('Authorization') });
      if (url.endsWith('/v1/auth/token'))
        return json(tokenResponse({ expiresAtUtc: new Date(Date.now() + 5_000).toISOString() }));
      if (url.endsWith('/v1/auth/refresh'))
        return json(
          tokenResponse({
            token: 'rotated-access',
            refreshToken: 'rotated-refresh',
            role: 'staff',
          }),
        );
      return json({ ok: true });
    }),
  };
  const login = await handleRequest(loginRequest(), env);
  const cookie = `${SESSION_COOKIE}=${cookieFrom(login)}`;

  const response = await handleRequest(
    new Request('https://web.example.test/v1/doctors', { headers: { Cookie: cookie } }),
    env,
  );

  assert.equal(response.status, 200);
  const refreshCall = calls.find((call) => call.url.endsWith('/v1/auth/refresh'));
  assert.ok(refreshCall);
  const doctorsCall = calls.filter((call) => call.url.endsWith('/v1/doctors')).at(-1);
  assert.equal(doctorsCall.auth, 'Bearer rotated-access');
  // one refresh call covered the expiring token before the API request
  assert.equal(calls.filter((call) => call.url.endsWith('/v1/doctors')).length, 1);
});

test('proxy retries once after a 401 using the rotated refresh token', async () => {
  const calls = [];
  const env = {
    API_ORIGIN: origin,
    API_FETCH: readyFetch(async (url, init) => {
      const auth = new Headers(init.headers).get('Authorization');
      calls.push({ url, auth, body: init.body });
      if (url.endsWith('/v1/auth/token')) return json(tokenResponse());
      if (url.endsWith('/v1/auth/refresh'))
        return json(tokenResponse({ token: 'new-access', refreshToken: 'new-refresh' }));
      if (url.endsWith('/v1/patients/me') && auth === 'Bearer new-access')
        return json({ id: 'patient-1' });
      return json({ title: 'unauthenticated', code: 'unauthenticated' }, 401);
    }),
  };
  const login = await handleRequest(loginRequest(), env);
  const cookie = `${SESSION_COOKIE}=${cookieFrom(login)}`;

  const response = await handleRequest(
    new Request('https://web.example.test/v1/patients/me', { headers: { Cookie: cookie } }),
    env,
  );

  assert.equal(response.status, 200);
  assert.deepEqual(await response.json(), { id: 'patient-1' });
  assert.equal(calls.filter((call) => call.url.endsWith('/v1/auth/refresh')).length, 1);
  const refresh = calls.find((call) => call.url.endsWith('/v1/auth/refresh'));
  assert.equal(refresh.body, JSON.stringify({ refreshToken: 'refresh-token-secret' }));
  const apis = calls.filter((call) => call.url.endsWith('/v1/patients/me'));
  assert.deepEqual(
    apis.map((call) => call.auth),
    ['Bearer access-token-secret', 'Bearer new-access'],
  );
});

test('rejected refresh expires the browser session and clears the cookie', async () => {
  const env = {
    API_ORIGIN: origin,
    API_FETCH: readyFetch(async (url) => {
      if (url.endsWith('/v1/auth/token')) return json(tokenResponse());
      if (url.endsWith('/v1/auth/refresh')) return json({ code: 'invalid_refresh_token' }, 401);
      return json({ code: 'unauthenticated' }, 401);
    }),
  };
  const login = await handleRequest(loginRequest(), env);
  const cookie = `${SESSION_COOKIE}=${cookieFrom(login)}`;

  const response = await handleRequest(
    new Request('https://web.example.test/v1/patients/me', { headers: { Cookie: cookie } }),
    env,
  );

  assert.equal(response.status, 401);
  assert.equal((await response.json()).code, 'session_expired');
  assert.match(response.headers.get('Set-Cookie'), /Max-Age=0/);
  const after = await handleRequest(
    new Request('https://web.example.test/bff/session', { headers: { Cookie: cookie } }),
    env,
  );
  assert.equal(after.status, 401);
});

test('concurrent requests share one refresh rotation', async () => {
  let refreshCalls = 0;
  const env = {
    API_ORIGIN: origin,
    API_FETCH: readyFetch(async (url) => {
      if (url.endsWith('/v1/auth/token'))
        return json(tokenResponse({ expiresAtUtc: new Date(Date.now() + 2_000).toISOString() }));
      if (url.endsWith('/v1/auth/refresh')) {
        refreshCalls++;
        await new Promise((resolve) => setTimeout(resolve, 10));
        return json(tokenResponse({ token: 'rotated-access', refreshToken: 'rotated-refresh' }));
      }
      return json({ ok: true });
    }),
  };
  const login = await handleRequest(loginRequest(), env);
  const cookie = `${SESSION_COOKIE}=${cookieFrom(login)}`;

  const [first, second] = await Promise.all([
    handleRequest(
      new Request('https://web.example.test/v1/doctors', { headers: { Cookie: cookie } }),
      env,
    ),
    handleRequest(
      new Request('https://web.example.test/v1/services', { headers: { Cookie: cookie } }),
      env,
    ),
  ]);

  assert.equal(first.status, 200);
  assert.equal(second.status, 200);
  assert.equal(refreshCalls, 1);
});

test('explicit refresh requires CSRF, rotates the session and refreshes the cookie', async () => {
  const env = {
    API_ORIGIN: origin,
    API_FETCH: readyFetch(async (url) => {
      if (url.endsWith('/v1/auth/token')) return json(tokenResponse());
      if (url.endsWith('/v1/auth/refresh'))
        return json(
          tokenResponse({ token: 'next-access', refreshToken: 'next-refresh', role: 'staff' }),
        );
      return new Response(null, { status: 404 });
    }),
  };
  const login = await handleRequest(loginRequest(), env);
  const cookie = `${SESSION_COOKIE}=${cookieFrom(login)}`;
  const csrf = (await login.json()).csrfToken;

  const forbidden = await handleRequest(
    new Request('https://web.example.test/bff/auth/refresh', {
      method: 'POST',
      headers: { Cookie: cookie },
    }),
    env,
  );
  assert.equal(forbidden.status, 403);

  const refreshed = await handleRequest(
    new Request('https://web.example.test/bff/auth/refresh', {
      method: 'POST',
      headers: { Cookie: cookie, 'X-CSRF-Token': csrf },
    }),
    env,
  );
  assert.equal(refreshed.status, 200);
  const body = await refreshed.json();
  assert.equal(body.role, 'staff');
  assert.equal(body.csrfToken, csrf);
  assert.equal(JSON.stringify(body).includes('next-access'), false);
  assert.match(refreshed.headers.get('Set-Cookie'), new RegExp(`${SESSION_COOKIE}=`));
});

test('logout rotates an expired access token before revoking all tokens', async () => {
  const calls = [];
  let revokeAttempts = 0;
  const env = {
    API_ORIGIN: origin,
    API_FETCH: readyFetch(async (url, init) => {
      const auth = new Headers(init.headers).get('Authorization');
      calls.push({ url, auth });
      if (url.endsWith('/v1/auth/token')) return json(tokenResponse());
      if (url.endsWith('/v1/auth/refresh'))
        return json(tokenResponse({ token: 'fresh-access', refreshToken: 'fresh-refresh' }));
      if (url.endsWith('/v1/auth/revoke')) {
        revokeAttempts++;
        return new Response(null, { status: auth === 'Bearer access-token-secret' ? 401 : 204 });
      }
      return new Response(null, { status: 404 });
    }),
  };
  const login = await handleRequest(loginRequest(), env);
  const cookie = `${SESSION_COOKIE}=${cookieFrom(login)}`;
  const csrf = (await login.json()).csrfToken;

  const logout = await handleRequest(
    new Request('https://web.example.test/bff/auth/logout', {
      method: 'POST',
      headers: { Cookie: cookie, 'X-CSRF-Token': csrf },
    }),
    env,
  );

  assert.equal(logout.status, 204);
  assert.equal(revokeAttempts, 2);
  const revokeCalls = calls.filter((call) => call.url.endsWith('/v1/auth/revoke'));
  assert.deepEqual(
    revokeCalls.map((call) => call.auth),
    ['Bearer access-token-secret', 'Bearer fresh-access'],
  );
  const after = await handleRequest(
    new Request('https://web.example.test/bff/session', { headers: { Cookie: cookie } }),
    env,
  );
  assert.equal(after.status, 401);
});

test('cross-origin state-changing requests are rejected even with a valid CSRF token', async () => {
  const env = {
    API_ORIGIN: origin,
    API_FETCH: readyFetch(async (url) => {
      if (url.endsWith('/v1/auth/token')) return json(tokenResponse());
      return json({ ok: true });
    }),
  };
  const login = await handleRequest(loginRequest(), env);
  const cookie = `${SESSION_COOKIE}=${cookieFrom(login)}`;
  const csrf = (await login.json()).csrfToken;

  const response = await handleRequest(
    new Request('https://web.example.test/v1/waitlist', {
      method: 'POST',
      headers: {
        Cookie: cookie,
        'X-CSRF-Token': csrf,
        Origin: 'https://evil.example',
        'Content-Type': 'application/json',
      },
      body: '{}',
    }),
    env,
  );

  assert.equal(response.status, 403);
  assert.equal((await response.json()).code, 'csrf_failed');

  const crossOriginLogin = await handleRequest(
    new Request('https://web.example.test/bff/auth/login', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', Origin: 'https://evil.example' },
      body: JSON.stringify({ email: 'ana@example.test', password: 'correct horse battery staple' }),
    }),
    env,
  );
  assert.equal(crossOriginLogin.status, 403);
});

test('Google login forwards the ID token upstream and creates a server-side session', async () => {
  const calls = [];
  const env = {
    API_ORIGIN: origin,
    API_FETCH: readyFetch(async (url, init) => {
      calls.push({ url, body: init.body });
      if (url.endsWith('/v1/auth/google')) return json(tokenResponse({ role: 'patient' }));
      return json({ code: 'invalid_google_token' }, { status: 401 });
    }),
  };

  const response = await handleRequest(
    new Request('https://web.example.test/bff/auth/google', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ idToken: 'google-id-token' }),
    }),
    env,
  );

  assert.equal(response.status, 200);
  const body = await response.json();
  assert.equal(body.role, 'patient');
  assert.equal(JSON.stringify(body).includes('access-token-secret'), false);
  assert.match(response.headers.get('Set-Cookie'), /HttpOnly/);
  assert.deepEqual(
    calls.map((call) => call.url),
    [`${origin}/v1/auth/google`],
  );
  assert.deepEqual(JSON.parse(calls[0].body), { idToken: 'google-id-token' });

  const invalid = await handleRequest(
    new Request('https://web.example.test/bff/auth/google', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ idToken: 'bad' }),
    }),
    {
      ...env,
      API_FETCH: readyFetch(async () => json({ code: 'invalid_google_token' }, 401)),
    },
  );
  assert.equal(invalid.status, 401);
  assert.equal(invalid.headers.get('Set-Cookie'), null);
});

test('Google login requires an idToken', async () => {
  const env = { API_ORIGIN: origin, API_FETCH: async () => assert.fail('must not call upstream') };
  const response = await handleRequest(
    new Request('https://web.example.test/bff/auth/google', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({}),
    }),
    env,
  );
  assert.equal(response.status, 400);
  assert.equal((await response.json()).code, 'invalid_body');
});

test('login waits for the API to become ready before sending credentials once', async () => {
  let readinessChecks = 0;
  let loginCalls = 0;
  const env = {
    API_ORIGIN: origin,
    API_FETCH: async (url) => {
      if (url === `${origin}/health/ready`) {
        readinessChecks++;
        return new Response(null, { status: readinessChecks === 1 ? 503 : 200 });
      }
      loginCalls++;
      return json(tokenResponse());
    },
  };

  const response = await handleRequest(loginRequest(), env);

  assert.equal(response.status, 200);
  assert.equal(readinessChecks, 2);
  assert.equal(loginCalls, 1);
});

test('read retries a transient gateway failure after the API boots', async () => {
  let doctorCalls = 0;
  const env = {
    API_ORIGIN: origin,
    API_FETCH: readyFetch(async (url) => {
      if (url.endsWith('/v1/auth/token')) return json(tokenResponse());
      if (url.endsWith('/v1/doctors')) {
        doctorCalls++;
        return doctorCalls === 1
          ? new Response('<html>502 Bad Gateway</html>', { status: 502 })
          : json([{ id: 'doctor-1' }]);
      }
      return new Response(null, { status: 404 });
    }),
  };
  const login = await handleRequest(loginRequest(), env);
  const cookie = `${SESSION_COOKIE}=${cookieFrom(login)}`;

  const response = await handleRequest(
    new Request('https://web.example.test/v1/doctors', { headers: { Cookie: cookie } }),
    env,
  );

  assert.equal(response.status, 200);
  assert.equal(doctorCalls, 2);
});

test('write wakes the API first and is not replayed when it fails', async () => {
  let readinessChecks = 0;
  let writeCalls = 0;
  const env = {
    API_ORIGIN: origin,
    API_FETCH: readyFetch(async (url) => {
      if (url.endsWith('/v1/auth/token')) return json(tokenResponse());
      return new Response(null, { status: 404 });
    }),
  };
  const login = await handleRequest(loginRequest(), env);
  const cookie = `${SESSION_COOKIE}=${cookieFrom(login)}`;
  const csrf = (await login.json()).csrfToken;

  env.API_FETCH = async (url) => {
    if (url === `${origin}/health/ready`) {
      readinessChecks++;
      return new Response(null, { status: readinessChecks === 1 ? 503 : 200 });
    }
    if (url.endsWith('/v1/waitlist')) {
      writeCalls++;
      return new Response('<html>502 Bad Gateway</html>', { status: 502 });
    }
    return new Response(null, { status: 404 });
  };

  const response = await handleRequest(
    new Request('https://web.example.test/v1/waitlist', {
      method: 'POST',
      headers: {
        Cookie: cookie,
        'Content-Type': 'application/json',
        'X-CSRF-Token': csrf,
      },
      body: '{}',
    }),
    env,
  );

  assert.equal(response.status, 502);
  assert.equal(readinessChecks, 2);
  assert.equal(writeCalls, 1);
});

test('refresh wakes the API first and rotates the token once', async () => {
  let readinessChecks = 0;
  let refreshCalls = 0;
  let refreshesReady = false;
  const env = {
    API_ORIGIN: origin,
    API_FETCH: async (url) => {
      if (url === `${origin}/health/ready`) {
        if (!refreshesReady) return new Response(null, { status: 200 });
        readinessChecks++;
        return new Response(null, { status: readinessChecks === 1 ? 503 : 200 });
      }
      if (url.endsWith('/v1/auth/token'))
        return json(tokenResponse({ expiresAtUtc: new Date(Date.now() + 5_000).toISOString() }));
      if (url.endsWith('/v1/auth/refresh')) {
        refreshCalls++;
        return json(tokenResponse({ token: 'rotated-access', refreshToken: 'rotated-refresh' }));
      }
      if (url.endsWith('/v1/doctors')) return json([]);
      return new Response(null, { status: 404 });
    },
  };
  const login = await handleRequest(loginRequest(), env);
  const cookie = `${SESSION_COOKIE}=${cookieFrom(login)}`;
  refreshesReady = true;

  const response = await handleRequest(
    new Request('https://web.example.test/v1/doctors', { headers: { Cookie: cookie } }),
    env,
  );

  assert.equal(response.status, 200);
  assert.equal(readinessChecks, 2);
  assert.equal(refreshCalls, 1);
});

test('login reports service_not_ready without sending credentials when readiness fails', async () => {
  let credentialCalls = 0;
  const env = {
    API_ORIGIN: origin,
    API_FETCH: async (url) => {
      if (url === `${origin}/health/ready`) return new Response(null, { status: 404 });
      credentialCalls++;
      return json(tokenResponse());
    },
  };

  const response = await handleRequest(loginRequest(), env);

  assert.equal(response.status, 503);
  assert.equal(response.headers.get('Retry-After'), '4');
  assert.equal((await response.json()).code, 'service_not_ready');
  assert.equal(credentialCalls, 0);
});

test('missing API runtime configuration is reported without leaking details', async () => {
  const response = await handleRequest(loginRequest(), {});

  assert.equal(response.status, 500);
  assert.equal((await response.json()).code, 'bff_not_configured');
});
