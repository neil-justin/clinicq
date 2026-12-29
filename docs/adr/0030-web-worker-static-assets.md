# 30. Deploy the web client with Cloudflare Workers Static Assets

- Status: accepted
- Date: 2026-12-30

## Context

The web client was scaffolded and documented for Cloudflare Pages (`wrangler pages deploy`,
a Pages project, and Pages Functions for the future auth BFF). Cloudflare now marks the
Pages dashboard workflow as legacy and directs new static sites and CLI deployments to
Workers Static Assets, which natively support `_headers` and SPA fallback
(`assets.not_found_handling`) and let a Worker serve both the static app and a same-origin
BFF without Pages Functions.

## Decision

Deploy the built Angular app as a static-assets-only Cloudflare Worker named `web`
configured in `web/wrangler.jsonc`; CI runs `wrangler deploy`. The auth BFF planned for
`m16l5`/`m16l8` will be added to the same Worker.

## Alternatives considered

- Keep Cloudflare Pages: works, but uses the legacy workflow and Pages Functions for the BFF,
  and Cloudflare recommends Workers Static Assets for new projects.
- Move hosting to Render or AWS: adds cost/operations and disagrees with ADR 0005's zero-budget
  production path.

## Consequences

- Positive: one current platform, same-origin BFF path, existing `_headers` keep working,
  SPA fallback is one `not_found_handling` setting in `wrangler.jsonc`, and no Pages project
  prerequisite.
- Negative: deployment moves to a Worker name and `workers.dev` origin; stale Pages docs and
  setup steps must be updated.
- Unresolved items: live deploy still requires Cloudflare account credentials; custom domain
  remains optional.

## Use of AI

- Tools/models: OpenCode / DeepSeek V4.1 Flash 1214.
- What AI influenced: migration diff, workflow/docs updates.
- Human verification: owner reviewed the platform choice; live deploy verification pending.
