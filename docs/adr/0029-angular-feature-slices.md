# 29. Angular client feature-slice layout

- Status: accepted
- Date: 2026-12-29

## Context

The API already organizes source files into vertical feature slices, with
`ArchitectureTests` enforcing the folder allowlist, namespaces and route placement
(`refactor/feature-slices`). The new Angular workspace started
with route groups named by audience (`public`, `patient`, `staff`, `legal`), which was a
first-pass scaffold choice rather than a recorded decision. As the web client adds screens
for catalog, auth, bookings, waitlist, patients, assistant, payments, errors and staff,
that split would spread one feature across folders and make file placement depend on who
renders the screen rather than what the screen does.

Android will face the same question, but its project does not exist yet. Deciding Flutter
folders now would lock a layout before `and01` chooses the Android project structure.

## Decision

The Angular client uses feature slices by domain under `web/src/app`:

- Root files are limited to the application shell and routing entry point:
  `app.ts`, `app.html`, `app.config.ts`, `app.routes.ts` and `app.spec.ts`.
- Allowed top-level folders are `features/`, `shared/` and `core/`.
- Feature slices live directly under `features/<slice>/` with these allowlisted names:
  `assistant`, `auth`, `bookings`, `catalog`, `errors`, `legal`, `patients`, `payments`,
  `staff` and `waitlist`.
- Routes for a slice live in `features/<slice>/<slice>.routes.ts`. `app.routes.ts` only
  mounts lazy slice route files. Route tables do not live in components or services.
- Pages, components, state and feature-specific services belong to the owning slice.
  Reusable presentational pieces and helpers go in `shared/`; app-wide configuration,
  guards and API infrastructure go in `core/`.
- Dependency direction is one way: slices may import from the same slice, `shared/` and
  `core/`; `shared/` and `core/` must not import slices; slices must not import another
  slice directly.

Enforcement lives in `web/.dependency-cruiser.cjs` and runs through `npm test` in `web/`.
The dependency-cruiser rules fail on circular dependencies, cross-slice imports, features
importing app-root files, shared/core importing features, unlisted feature slices and
nested feature folders. Route-table tests cover the route map and root redirects;
`AGENTS.md` and `docs/review-checklist.md` name the rule for contributors.

Android folder layout is deferred to `and01`. The Android track may reuse these slice
names where they fit the patient route table, but this record does not constrain Flutter
folders.

## Alternatives considered

- **Audience folders (`public`, `patient`, `staff`, `legal`).** Rejected because one
  domain such as bookings appears in patient and staff views, which would split it by
  role and duplicate names. Role checks belong to guards and shell wiring, not folder
  ownership.
- **Layer folders (`components/`, `services/`, `models/`).** Rejected because changing a
  feature means touching several distant folders, and boundaries between features are
  invisible.
- **Decide Android folders in the same record.** Rejected for now because the Flutter
  project does not exist. `and01` can apply the same feature-slice idea with Flutter's
  own conventions once that scaffold starts.
- **No enforcement test.** Rejected because the API slice convention needed
  `ArchitectureTests` to stay true. A document-only rule would drift as new screens land.

## Consequences

- Positive: web, API and generated clients can share domain slice names; route ownership
  is obvious; a slice can be found from its URL; the check catches folder drift.
- Negative: there are more top-level feature folders than the original audience split;
  adding a new slice requires updating the allowlist and route file; `shared/` and `core/`
  need discipline to stay cross-cutting.
- Unresolved: no Android layout yet. The generated API client from m16l2 may add folders
  inside `core/` or a slice, which this record permits.

## Use of AI

- Tools/models: OpenCode / DeepSeek V4.1 Flash 1214.
- What AI influenced: proposed the slice allowlist, moved route files, wrote the
  architecture check, and drafted this record.
- Human verification: pending maintainer review after local test, build and architecture
  check pass.

## When to revisit

Revisit when a second client needs a shared layout rule, when a slice grows sub-slices or
a `shared/`/`core/` split becomes unclear, when the generated API client needs its own
folder under `core/`, or if the route table grows beyond these slices.
