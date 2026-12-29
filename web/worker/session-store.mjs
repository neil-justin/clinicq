// Durable Object session store: one object per browser session keeps tokens
// server-side and serialises reads/writes for that session.
export class SessionStore {
  constructor(state, env) {
    this.state = state;
    this.env = env;
  }

  async fetch(request) {
    const url = new URL(request.url);
    const id = decodeURIComponent(url.pathname.slice(1));
    if (!id) return Response.json({ error: 'missing_session_id' }, { status: 400 });

    if (request.method === 'GET') {
      const record = await this.state.storage.get(id);
      return record ? Response.json(record) : new Response(null, { status: 404 });
    }

    if (request.method === 'PUT') {
      const record = await request.json();
      await this.state.storage.put(id, record);
      return new Response(null, { status: 204 });
    }

    if (request.method === 'DELETE') {
      await this.state.storage.delete(id);
      return new Response(null, { status: 204 });
    }

    return new Response(null, { status: 405 });
  }
}
