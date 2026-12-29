import { handleRequest } from './bff.mjs';
import { SessionStore } from './session-store.mjs';

export { SessionStore };

export default {
  async fetch(request, env, ctx) {
    return handleRequest(request, env, ctx);
  },
};
