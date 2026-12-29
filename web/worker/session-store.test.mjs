import assert from 'node:assert/strict';
import { test } from 'node:test';
import { SessionStore } from './session-store.mjs';

function createStore(envOverrides = {}) {
  const data = new Map();
  const state = {
    storage: {
      get: async (key) => data.get(key),
      put: async (key, value) => data.set(key, value),
      delete: async (key) => data.delete(key),
    },
  };
  const env = { API_ORIGIN: 'https://api.example.test', ...envOverrides };
  return { store: new SessionStore(state, env), data };
}

function session(overrides = {}) {
  return {
    id: 'session-1',
    csrfToken: 'csrf',
    role: 'patient',
    accessToken: 'old-access',
    accessTokenExpiresAtUtc: new Date(Date.now() + 60_000).toISOString(),
    refreshToken: 'old-refresh',
    refreshTokenExpiresAtUtc: new Date(Date.now() + 86_400_000).toISOString(),
    ...overrides,
  };
}

test('refresh rotates the stored refresh token once and reuses the successor for a stale caller', async () => {
  let refreshCalls = 0;
  const { store, data } = createStore({
    API_FETCH: async (url, init) => {
      refreshCalls++;
      assert.equal(url, 'https://api.example.test/v1/auth/refresh');
      assert.equal(JSON.parse(init.body).refreshToken, 'old-refresh');
      return Response.json({
        token: 'new-access',
        refreshToken: 'new-refresh',
        role: 'patient',
        expiresAtUtc: new Date(Date.now() + 900_000).toISOString(),
        refreshTokenExpiresAtUtc: new Date(Date.now() + 86_400_000).toISOString(),
      });
    },
  });
  data.set('session-1', session());

  const first = await store.fetch(
    new Request('https://session-store/session-1/refresh', {
      method: 'POST',
      headers: { 'X-Expected-Refresh-Token': 'old-refresh' },
    }),
  );
  const stale = await store.fetch(
    new Request('https://session-store/session-1/refresh', {
      method: 'POST',
      headers: { 'X-Expected-Refresh-Token': 'old-refresh' },
    }),
  );

  assert.equal(first.status, 200);
  const firstBody = await first.json();
  assert.equal(firstBody.state, 'ok');
  assert.equal(firstBody.session.accessToken, 'new-access');
  assert.equal(firstBody.session.refreshToken, 'new-refresh');
  assert.equal(data.get('session-1').refreshToken, 'new-refresh');
  const staleBody = await stale.json();
  assert.equal(staleBody.session.refreshToken, 'new-refresh');
  assert.equal(refreshCalls, 1);
});

test('refresh deletes the session when the API rejects the token', async () => {
  const { store, data } = createStore({
    API_FETCH: async () => Response.json({ code: 'invalid_refresh_token' }, { status: 401 }),
  });
  data.set('session-1', session());

  const response = await store.fetch(
    new Request('https://session-store/session-1/refresh', {
      method: 'POST',
      headers: { 'X-Expected-Refresh-Token': 'old-refresh' },
    }),
  );

  assert.equal(response.status, 401);
  assert.equal((await response.json()).state, 'expired');
  assert.equal(data.has('session-1'), false);
});

test('refresh keeps the session and reports unavailable on a transient API failure', async () => {
  const { store, data } = createStore({
    API_FETCH: async () => new Response(null, { status: 503 }),
  });
  data.set('session-1', session());

  const response = await store.fetch(
    new Request('https://session-store/session-1/refresh', {
      method: 'POST',
      headers: { 'X-Expected-Refresh-Token': 'old-refresh' },
    }),
  );

  assert.equal(response.status, 502);
  assert.equal((await response.json()).state, 'unavailable');
  assert.equal(data.has('session-1'), true);
});
