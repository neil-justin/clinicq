# Project instructions

A clinic appointment and waitlist API, C#/.NET, from laptop to production. This is a
public portfolio repository: never put credentials, personal data, or non-public
information in tracked files, prompts, logs, issues, or commits.

## Sources of truth

- `README.md`: portfolio overview for non-technical and recruiter readers: plain-language
  architecture, tech stack, and local setup. Keep configuration, operations, and CI detail
  out of it; those live in `docs/runbooks/`, `docs/adr/`, and this file.
- `docs/adr/`: accepted decisions; index and template in `docs/adr/README.md`.
- `docs/review-checklist.md`: review criteria and mandatory checks.
- `docs/ai-guardrails.md`: OpenCode permissions, audit log, and sandbox limits.
- `docs/ai-use.md` and `docs/checklists/`: AI usage record and project checklists.
- `docs/change-plan-template.md`: plan and approval record for non-trivial changes.
- `docs/runbooks/`: operational procedures.
- `PRODUCT.md`: product direction, visual tokens, brand mark, auth layout and UI copy rules.
- `.github/workflows/ci.yml`: required checks and deployment gates.
- This file: working rules for contributors and AI agents.

## Local overrides

If `AGENTS.local.md` exists in the repo root, read and follow it before acting.
Personal machine notes only; team rules belong in this file.

## Commands

- Restore locked: `dotnet restore ClinicBooking.sln --locked-mode`
- Build: `dotnet build ClinicBooking.sln -warnaserror`
- Format check: `dotnet format ClinicBooking.sln --verify-no-changes --no-restore`
- Unit tests: `dotnet test tests/ClinicApi.Tests --nologo`
- Integration tests: `dotnet test tests/ClinicApi.IntegrationTests --nologo` (needs Docker)
- Full suite: `dotnet test`
- Local stack: `docker compose --env-file .env.local up --build`
- Infra templates: `uvx cfn-lint infra/aws/*.yaml -i W3002`
- Infra policy check: `uvx checkov --directory infra/aws --framework cloudformation --compact --soft-fail`
- Terraform format: `terraform fmt -check -recursive` (from `terraform/`)

Run the checks relevant to your change and report the commands and actual results.
`ci.yml` is authoritative for the full gate set.

## Workflow

1. Investigate related code, tests, docs, and callers. Do not edit yet.
2. Present the approach, affected scope, and verification method using
   `docs/change-plan-template.md` for non-trivial work. Wait for human approval
   before editing.
3. Implement in small steps. Write the failing test first for behavior changes.
4. Verify with the relevant commands. Report commands run, results, and any failures.
5. Do not commit or push unless explicitly asked.

## Branches

- Conventional Branch 1.1.0: https://conventionalbranch.org/
  `<type>/<description>`, e.g. `feat/payments-money-model-ledger`, `fix/zap-scan-ports`.
- Types: `feature`/`feat`, `bugfix`/`fix`, `hotfix`, `release`, `chore`.
- Description: lowercase letters, numbers, hyphens, and dots only; no uppercase,
  underscores, spaces, leading/trailing or consecutive hyphens or dots.
- Pick the type from the work, never your agent name.

## Commits

- Atomic: one logical change per commit. Scaffold, implementation, and docs
  land separately. If a commit needs two types, split it.
- Conventional Commits 1.0.0: https://www.conventionalcommits.org/en/v1.0.0/
  `<type>[optional scope]: <description>`, e.g. `feat(slot-search): add date filter`.
- Types: `feat`, `fix`, `docs`, `style`, `refactor`, `perf`, `test`, `build`, `ci`,
  `chore`, `revert`.
- Breaking change: `!` before the colon and/or a `BREAKING CHANGE:` footer.
- Description: imperative, lowercase, no trailing period. Body only when the why is
  not obvious.

## Dependencies

- Install the latest stable release. Do not reach for a pre-release, beta, or RC
  version unless the task needs one; say why in the commit body when it does.
- A version already pinned in the manifest stays pinned. Do not downgrade it to
  satisfy the rule above.
- New dependency: confirm it is needed and get approval before adding it. Prefer the
  standard library, then something already installed.
- Check the license and vulnerability status of any added package.

## Design

From _A Philosophy of Software Design_ (Ousterhout). These constrain where code
goes, not how much of it to write.

- Prefer one module with a small interface over several thin ones. A wrapper or a
  getter that only re-exposes its inner call is not worth its layer; delete it.
- Each module owns a design decision. If two modules must agree on the same detail,
  the boundary is wrong; move the detail to one of them.
- Do not add a parameter or option to dodge a decision. Pick the behavior. Add a
  parameter only when a caller needs different behavior today.
- Define the error away: make the bad case unrepresentable, or return a benign
  result. Throw only for programmer error or unrecoverable state.
- Write the interface comment before the code: one sentence saying what the module
  guarantees and why. If it needs a paragraph, the interface is too complicated.
- Obvious beats clever: precise names, one pattern used everywhere, no one-liners
  that need decoding.
- Source folders are feature slices. New endpoints, contracts, workflows, workers and
  guards go in the owning slice (`Bookings`, `Payments`, `Slots`, `Waitlist`,
  `Assistant`, `Patients`, ...), not in `Api/`, `Data/` or `Platform/`.
  `ArchitectureTests` enforces the slice allowlist, slice namespaces, and that route
  mapping lives only in slice `*Endpoints.cs` files.
- Client source folders are feature slices too (ADR 0029). Angular pages, routes, state
  and feature services live in `web/src/app/features/<slice>/`; cross-cutting code lives
  in `shared/` or `core/`. `web/.dependency-cruiser.cjs` enforces feature-slice boundaries, import direction and
  circular-dependency checks through `npm test`. Android folder layout is deferred to `and01`.

Important decisions go in `docs/adr/` using the template in `docs/adr/README.md`,
including its `Use of AI` section. Update the relevant runbook or ADR when
behavior, configuration, or operations change; update `README.md` only when the
overview, architecture, tech stack, or local setup changes.

### UI screen workflow

For each new screen or major screen change, read `PRODUCT.md` and
`web/src/styles.css` first.

1. Produce 3 distinct single-column mockups using the committed tokens and apply
   Impeccable standards internally: contrast, 44px+ touch targets, responsive
   desktop/mobile, keyboard focus and skip link, real loading/empty/error/success
   and confirmation states, and plain copy.
2. Self-check all 3 with the Impeccable detector and browser screenshots, fix
   findings, then present them together with state screenshots: default list,
   empty state, loading/error state, and action states (success feedback, busy
   button, confirmation dialog where applicable). Do not ask for critique feedback
   or run an interactive critique questionnaire on the mockups.
3. The owner picks one option. Record the pick in
   `design/screens/<slice>/<screen>/approved.md`, then implement that option with
   real API data. The `.opencode` plugin blocks new
   `web/src/app/features/**` files without that approval file; already-tracked
   feature files remain editable.
4. After implementation, run one Impeccable audit/detector pass on the real live
   page (desktop + mobile browser evidence, axe/accessibility, changed UI files),
   fix findings, and report checks. Do not loop on design feedback.

## Behavioral testing

Tests describe what the API does for a caller, not how the code is built. The
public types, methods, and HTTP endpoints are the test surface; a test that needs
private state is testing the wrong thing.

- One behavior per test, named as the guarantee: `ForDate_ExcludesBookedSlots`,
  not `TestFilter2`. A failure should read as a broken rule.
- Arrange, act, assert in that order. No assertions in setup or helpers.
- Assert only what a caller observes: return values, status codes, response
  bodies, persisted state. Not call counts, private fields, or log text.
- Mock only boundaries the project does not own: clock, network, database,
  payment. Never mock project types.
- Cover the edges alongside the happy path: empty input, midnight and day
  rollover, the error case, and the filter that matches nothing.
- Deterministic and independent: fixed clock and seeds, no shared mutable state,
  no reliance on test order.
- Expected results come from requirements and accepted decisions, not from the
  current implementation. Never change a human-finalized expected result to make
  a test pass; report the discrepancy instead.
- Every bug fix ships with a test that fails before the fix. Do not weaken an
  assertion to make a test pass.
- Reference the requirement, issue, or ADR in the test name or description when one
  exists.
- Run `dotnet test` before saying done. A skipped test is not a pass.

## Security

- Do not read, print, commit, or paste secrets, `.env*` files, credentials, tokens,
  or patient/personal data into code, logs, prompts, issues, or commits. Use
  `.env.example` and ask a human when configuration is needed.
- Validate external input at system boundaries. Enforce authentication and
  authorization on every protected endpoint; keep staff and patient roles apart and
  let a patient reach only their own bookings.
- Parameterize SQL and EF queries; never concatenate input into SQL. Escape output
  and do not expose stack traces, SQL, or internal details in error messages.
- Use standard platform cryptography and cryptographically secure randomness. Never
  add custom crypto or compromised algorithms such as MD5 or SHA-1.
- Do not use insecure deserialization or dynamic code execution such as `eval`.
- Keep secrets and personal data out of logs. Do not relay data to unapproved
  external destinations.
- Fix security findings before merge. If accepting a risk, record the reason and get
  human approval.
- Guardrails live in `.opencode/opencode.jsonc` and `.opencode/plugins/index.js`.
  Do not weaken, bypass, or disable them.

## Prohibited actions

- Reading or committing `.env`, `.env.*`, secret files, or credential values.
- Connecting to production or using production data. Do not deploy, change live
  infrastructure, or operate production resources unless explicitly asked.
- Pushing directly to `main`; use a pull request.
- Changing tests whose expected results a human confirmed.
- Adding dependencies without approval.
- Disabling hooks, security settings, or CI checks, or bypassing branch protection.
- Ignoring failed checks or hiding test failures.

## Pre-change confirmation

Stop and get explicit human approval before changing authentication or
authorization, booking or waitlist invariants, schema or migrations, the public API
or OpenAPI contract, security headers, deployment configuration, or infrastructure.

## Stop conditions

Stop and ask a human when:

- the same fix approach fails twice;
- the specification is ambiguous or conflicts with the code or docs;
- the work would exceed the approved scope or plan;
- a prohibited action, production access, or credential is required;
- a security or privacy risk is unclear.

Report what was tried and what decision is needed. Do not guess or work around the
rule.

## Roles and delegation

- The human owns boundaries, data flow, what crosses each boundary, where a rule
  lives, and what a component guarantees.
- The agent owns implementation, local choices, and test cases, and explains those
  choices in the pull request.
- Delegate test-only work to the `behavior-tester` subagent; it can edit `tests/`
  and run `dotnet test`, but cannot change `src/`.
- Use the read-only `reviewer` subagent for independent review of non-trivial work.
  It reports findings against `docs/review-checklist.md` and cannot edit files.
- Do not let the agent that wrote the code be the only verifier. Use a separate
  session or the `reviewer` subagent, and leave final acceptance to a human.

## Pull requests

Fill out `.github/pull_request_template.md` as the PR body. Describe the purpose, the
scope of AI assistance, the tests run and their results, any dependency, configuration, or
migration changes, and remaining risks or unresolved items. Check the template's change
boxes and confirm that no secrets or personal data are included. Run the applicable checks
in `docs/review-checklist.md` before merge.
