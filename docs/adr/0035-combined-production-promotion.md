# 35. Single production promotion workflow

- Status: accepted
- Date: 2027-01-02

## Context

ADR 0031 made production deploys manual from staging-verified commits, but kept two
`workflow_dispatch` entry points: `deploy-api-production.yml` and `web.yml`. The operator had
to look up a 40-character SHA and dispatch each component separately, and the web workflow
trusted the operator to choose the commit staging had deployed. The `production` environment
has no required reviewers, so a combined workflow would not add duplicate approval prompts.

## Decision

Production deploys start from one manual workflow, `.github/workflows/promote.yml`, with a
`component` choice of `all`, `api`, or `web` (default `all`) and no SHA input. Each selected
component resolves its own staging-verified commit:

- API reads the version from staging `/health/ready`, checks that the commit is on `main` and
  its image exists in GHCR, redeploys it on Render, then runs smoke checks and rolls back on
  failure.
- Web takes the head SHA of the last successful push run of `web.yml` on `main`, whose staging
  job deployed that commit to the staging Worker, checks that it is on `main`, then builds and
  deploys the production Worker.

`web.yml` keeps CI and staging deploys only. The separate `deploy-api-production.yml` is
removed. API emergency rollback stays in `rollback.yml`; rolling back the web Worker means
reverting the commit on `main`, waiting for the staging deploy, then promoting web again.
Components resolve separate SHAs because their staging commits diverge.

## Alternatives considered

- **Keep two dispatches with optional SHA defaults.** Still two triggers and duplicates
  staging resolution.
- **Reusable deploy workflows called by `promote.yml`.** Adds secret and environment plumbing
  for no behavior gain; keeping both production jobs in one workflow keeps environment secrets
  on the jobs that use them.
- **Default both components to `main` HEAD.** Racy: promotion could pick a commit staging has
  not deployed.
- **One shared SHA for both components.** Wrong when web and API staging serve different
  commits.

## Consequences

- Positive: one command promotes both or either component without a SHA lookup. Web promotion
  no longer relies on the operator picking the staging-verified SHA.
- Negative: promotion can only move what staging currently serves (API) or the last successful
  web staging deploy; older API commits use `rollback.yml`, while older web commits require a
  revert on `main` followed by a staging deploy and promotion. Web resolution trusts GitHub run
  history rather than live Worker state.
- Unresolved items: a production environment reviewer, if enabled later, would prompt once per
  selected job. A Worker version endpoint would make web staging resolution read live state.
  `rollback.yml` does not share the production concurrency group, so an operator must not run
  it at the same time as a promotion.

## Use of AI

- Tools/models: OpenCode / DeepSeek V4.1 Flash 1214.
- What AI influenced: combined promotion workflow, removal of separate dispatch triggers,
  workflow tests, ADR 0035 and runbook updates.
- Human verification: owner approved the single-workflow plan and confirmed production has no
  required reviewers; PR review and workflow runs pending.

## When to revisit

- Components must ship together in a fixed order, web needs live staging version checks, or
  per-component approval gates are required.
