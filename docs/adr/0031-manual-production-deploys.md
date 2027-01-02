# 31. Manual production deploys from staging-verified commits

- Status: superseded by ADR-0035
- Date: 2027-01-02

## Context

Every merge to `main` automatically deployed both staging and production for the API and web
client. Production was protected by a GitHub environment approval, but each merge queued
another pending approval, so requests piled up and approving them could deploy stale commits.
The operator wants staging to stay automatic and production to move only on an explicit
decision.

## Decision

Merges to `main` deploy staging only. Production deploys are started manually with
`workflow_dispatch` using the commit SHA that staging already serves:

- `.github/workflows/deploy-api-production.yml` validates that the SHA is on `main`, exists in
  GHCR, and matches the version staging currently reports, then deploys that image to the
  production Render service with the existing post-deploy smoke and automatic rollback.
- `.github/workflows/web.yml` keeps the push-to-`main` staging deploy and adds a manual
  dispatch that builds and deploys the requested `main` SHA to the production Worker.
- `rollback.yml` stays the emergency path for redeploying an earlier tag.

The `production` GitHub environment approval remains optional; it now sits on the single
manual run instead of a queue of merges.

## Alternatives considered

- **Keep automatic production with environment approval.** Caused pending approval
  requests to stack per merge and allowed out-of-order deployment of older commits.
- **Cancel older runs with concurrency.** Compresses the queue but can kill a production
  deploy mid-flight and still prompts on every merge.
- **Deploy production from a separate branch.** Moves the approval to a merge PR, but adds
  branch drift and cherry-pick work for a single-operator app.

## Consequences

- Positive: no approval queue, and production only receives the exact SHA that passed CI and
  staging.
- Negative: production waits for a manual `gh workflow run` after every merge; the operator
  must disable any Render or Cloudflare branch auto-deploy that would bypass the workflow.
- Unresolved items: the web Worker does not expose a commit version, so its dispatch checks
  that the SHA is on `main` and trusts the operator to pick the staging-verified commit.

## Use of AI

- Tools/models: OpenCode / DeepSeek V4.1 Flash 1214.
- What AI influenced: workflow split, dispatch validation, runbook/ADR/README updates, and
  workflow regression test.
- Human verification: owner explicitly requested option 1; workflow runs and live deploy
  checks pending PR review.

## When to revisit

- Production deploys become frequent enough that manual dispatch is friction, or a second
  operator needs a stronger promotion check for web than "commit is on main".
