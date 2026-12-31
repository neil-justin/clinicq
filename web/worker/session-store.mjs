// Durable Object session store: one object per browser session keeps tokens
// server-side and serialises reads, writes and refresh rotation for that session.
export class SessionStore {
  constructor(state, env) {
    this.state = state;
    this.env = env;
    this.refreshTail = Promise.resolve();
  }

  async fetch(request) {
    const url = new URL(request.url);
    const [rawId, action] = url.pathname.slice(1).split('/');
    const id = decodeURIComponent(rawId ?? '');
    if (!id) return Response.json({ error: 'missing_session_id' }, { status: 400 });

    if (request.method === 'GET' && !action) {
      const record = await this.state.storage.get(id);
      return record ? Response.json(record) : new Response(null, { status: 404 });
    }

    if (request.method === 'PUT' && !action) {
      const record = await request.json();
      await this.state.storage.put(id, record);
      return new Response(null, { status: 204 });
    }

    if (request.method === 'DELETE' && !action) {
      await this.state.storage.delete(id);
      return new Response(null, { status: 204 });
    }

    if (request.method === 'POST' && action === 'refresh') {
      // Serialise rotations per session: concurrent requests must not replay the same refresh token.
      const run = this.refreshTail.then(() => this.refresh(id, request));
      this.refreshTail = run.catch(() => {});
      return run;
    }

    return new Response(null, { status: 405 });
  }

  async refresh(id, request) {
    const expectedRefreshToken = request.headers.get('X-Expected-Refresh-Token') ?? '';
    const session = await this.state.storage.get(id);
    if (!session) return Response.json({ state: 'expired' }, { status: 401 });
    if (Date.parse(session.refreshTokenExpiresAtUtc) <= Date.now()) {
      await this.state.storage.delete(id);
      return Response.json({ state: 'expired' }, { status: 401 });
    }
    // another caller already rotated this session; return its successor without replaying
    if (session.refreshToken !== expectedRefreshToken)
      return Response.json({ state: 'ok', session });

    const origin = (this.env.API_ORIGIN ?? '').trim().replace(/\/$/, '');
    if (!/^https?:\/\/[^/\s]+$/.test(origin)) throw new Error('API_ORIGIN is not configured');
    let upstream;
    try {
      const fetcher = this.env.API_FETCH ?? fetch;
      upstream = await fetcher(`${origin}/v1/auth/refresh`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
        body: JSON.stringify({ refreshToken: session.refreshToken }),
      });
    } catch {
      return Response.json({ state: 'unavailable' }, { status: 503 });
    }
    if (upstream.status === 401 || upstream.status === 400) {
      await this.state.storage.delete(id);
      return Response.json({ state: 'expired' }, { status: 401 });
    }
    if (!upstream.ok) return Response.json({ state: 'unavailable' }, { status: 502 });
    const tokens = await upstream.json().catch(() => null);
    if (
      !tokens ||
      typeof tokens.token !== 'string' ||
      typeof tokens.refreshToken !== 'string' ||
      typeof tokens.role !== 'string' ||
      typeof tokens.expiresAtUtc !== 'string' ||
      typeof tokens.refreshTokenExpiresAtUtc !== 'string'
    )
      return Response.json({ state: 'unavailable' }, { status: 502 });

    const updated = {
      ...session,
      role: tokens.role,
      accessToken: tokens.token,
      accessTokenExpiresAtUtc: tokens.expiresAtUtc,
      refreshToken: tokens.refreshToken,
      refreshTokenExpiresAtUtc: tokens.refreshTokenExpiresAtUtc,
      updatedAtUtc: new Date().toISOString(),
    };
    await this.state.storage.put(id, updated);
    return Response.json({ state: 'ok', session: updated });
  }
}
