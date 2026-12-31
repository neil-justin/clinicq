# Clinicq product and visual direction

Use this file when building or reviewing web UI. It records the chosen product
direction, visual tokens, brand mark, auth layout and copy rules. Penpot is the design
reference, not a template to trace. Demo data and placeholder images must be replaced
before production.

## Product summary

Clinicq is appointment booking and waitlist software for a single clinic. Patients find
open slots, book, reschedule and pay a deposit from the web or Android app; clinic staff
manage the same schedule. One API serves both clients.

The web client is an Angular app served as static assets from a Cloudflare Worker. Auth
uses a same-origin BFF in that Worker: tokens stay server-side in a Durable Object
session store, and the browser receives only an HttpOnly Secure SameSite session cookie
plus a CSRF header. Never put tokens in `localStorage` or `sessionStorage`.

## Chosen visual direction: H1 · Soft Sky Split

White surfaces, flat solid fills, blue and coral accents, Inter for UI and headings,
Roboto Mono for small labels. No gradients, no blur, no purple.

### Tokens (`web/src/styles.css`)

| Token             | Value     | Use                                            |
| ----------------- | --------- | ---------------------------------------------- |
| `--ink`           | `#172033` | Body text, headings, primary button label      |
| `--muted`         | `#516078` | Hints, footer text, secondary labels           |
| `--blue`          | `#1B93F3` | Primary buttons, focus rings, brand tile       |
| `--blue-hover`    | `#0F7FD8` | Primary button hover                           |
| `--blue-ink`      | `#0F65B8` | Links, hover text, small blue labels           |
| `--coral`         | `#F05A3C` | Plus sign, invalid borders, error accent       |
| `--pale`          | `#EAF5FF` | Status/error surfaces, pale cards, icon app bg |
| `--border`        | `#CFE4FB` | Card and input borders                         |
| `--line`          | `#DDEBFA` | Dividers, header border, disabled button       |
| `--soft`          | `#F5FAFF` | Subtle hover background                        |
| `--placeholder`   | `#5F6F86` | Input placeholder text (AA on white and pale)  |
| `--error-ink`     | `#C23D22` | Error text; coral stays the border/accent      |
| `--blue-line`     | `#1284DF` | Primary button outline                         |
| `--border-strong` | `#B7D8F3` | Hover outline on Google/secondary buttons      |
| `--white`         | `#FFFFFF` | Page and card surfaces                         |

### Type and shape

- UI and headings: Inter (`--font-ui`), with system sans fallback.
- Small labels and eyebrows: Roboto Mono (`--font-label`), uppercase, letter-spaced.
- Headings are heavy and tight: `font-weight: 800`, negative tracking, `line-height` near
  `1.05`.
- Inputs and buttons: `min-height: 52px`, `border-radius: 16px`.
- Cards: `border-radius: 28px` desktop, `24px` below 760px; 1px `--border` outline.
- Primary button: blue fill with ink label; disabled uses `--line`.
- Errors use pale surface with coral left accent, not a filled red box.
- Motion is short and functional: colour/border transitions around 160ms, icon/active
  transitions around 120–200ms. Do not add decorative animation.

## Brand mark: CQ + plus — Medium (selected)

The selected mark is the **Medium** size variant of **CQ + plus**:

- Blue rounded tile, `#1B93F3`, radius 52 on a 190×190 canvas.
- White `CQ` monogram, Inter weight 900, size 82 on that canvas, zero extra letter
  spacing, centered.
- Coral plus sign at the top-right: 38×38, bar thickness 10, rounded bar ends, offset 26
  from the top and 24 from the right on the 190 canvas.
- In the app header the mark is shown **alone at 40×40**, with no wordmark or brand text.
  The link keeps an accessible name (`Clinicq home`).
- Favicon and app icons are generated from the same artwork; apple-touch icon places the
  tile on a pale `#EAF5FF` square. Keep the `?v=` cache-buster in `web/src/index.html`
  moving when icons change.

Source of truth: `web/public/favicon.svg`, `web/src/app/app.html`,
`web/src/styles.css`. Regenerate `favicon.ico` and `apple-touch-icon.png` from the SVG
when the mark changes; do not hand-draw a second variant.

## Auth pages

Selected direction: **Variant A — centered single-column form card** (login, signup,
verify email, forgot password, reset password).

- Centered card, `max-width: 600px`, white surface, 1px border, 28px radius, generous
  padding (`40px 44px 36px`).
- Single column, one clear `h1` per page. **No lead or subtext paragraph under the
  heading** — keep only labels, short hints, errors and links.
- Icon-led inputs: an icon at the left inside each field, 52px tall, 16px radius; invalid
  fields use a 2px coral border. Password has a show/hide eye toggle with accessible
  label.
- Primary action is the full-width blue button; Google sign-in renders the official GIS
  button as a transparent overlay on a styled visual button so the account chooser opens
  reliably. Never show a fake Google button that cannot launch the chooser.
- Divider text is a small uppercase mono label between rules.
- Card footer sits outside the card: `© 2026 Clinicq` on the left, Privacy and Terms
  links on the right. No extra marketing copy.
- Mobile (below 760px): card padding reduces to `26px 20px 24px`, radius 24px, heading
  1.75rem; layout stays single column.

## Component and context rules

- H1 is design DNA, not a page template. Carry the colours, type, radii, cards, spacing,
  icons and calm tone; do not force the hero portrait/photo or hero layout onto every
  screen.
- Use imagery only when the screen has real content or a storytelling hero. Auth and
  utility pages rely on typography, icons, pale cards and whitespace.
- Keep feature UI in its feature slice; shared visual primitives stay in
  `web/src/styles.css` and `web/src/app/shared/`.
- Prefer standard Angular forms, guards and interceptors. Do not add bespoke wrappers
  around the generated orval client when the generated call already fits.

## Copy and voice

- All UI copy is customer-facing. Do not expose internal roles, access splits or system
  terms (for example "patient access" / "staff access" labels, role names, BFF, Durable
  Object, tokens) unless the user needs that distinction.
- Concise, plain, neutral: labels, short hints, specific errors and links. No marketing
  lead paragraphs under auth headings and no exclamation marks.
- Error messages say what happened and what to do next, without leaking stack traces,
  SQL or internals.
- Navigation uses plain page names; sign-out is "Sign out".

## Accessibility and responsiveness

- Every interactive control is keyboard reachable with a visible `:focus-visible` ring
  (3px blue, 2px offset).
- Form fields have real labels, not placeholder-only labels; errors are text next to the
  field and use `aria-invalid` where available to announce state.
- Provide a skip link to main content; keep landmarks (`header`, `nav`, `main`, `footer`)
  meaningful.
- Do not rely on colour alone to signal errors or selected state.
- Support narrow screens down to 320px; no horizontal scrolling, 44px+ touch targets.
- Respect reduced-motion preferences for any new animation or transition.

## Penpot reference

File: `Clinicq Web Client` (`f58314f6-2d68-802a-8009-2af3f9f52c53`, team
`e7772416-37f3-8062-8009-2af1b4f746cc`).

- [H1 · Soft Sky Split — Hero](https://design.penpot.app/?screen=workspace&team-id=e7772416-37f3-8062-8009-2af1b4f746cc&file-id=f58314f6-2d68-802a-8009-2af3f9f52c53&page-id=9e411085-f34a-807f-8009-2b0b36846605&layout=layers)
- [Auth · Selected A — desktop + mobile](https://design.penpot.app/?screen=workspace&team-id=e7772416-37f3-8062-8009-2af1b4f746cc&file-id=f58314f6-2d68-802a-8009-2af3f9f52c53&page-id=95001797-f878-80d9-8009-2bff8f86785a&layout=layers)
- [Design Direction & Constraints](https://design.penpot.app/?screen=workspace&team-id=e7772416-37f3-8062-8009-2af1b4f746cc&file-id=f58314f6-2d68-802a-8009-2af3f9f52c53&page-id=58fb7955-62d7-8010-8009-2c15f5da6f40&layout=layers)
- [Brand Mark · CQ + plus — Medium selected](https://design.penpot.app/?screen=workspace&team-id=e7772416-37f3-8062-8009-2af1b4f746cc&file-id=f58314f6-2d68-802a-8009-2af3f9f52c53&page-id=5de92e35-c865-80a5-8009-2c1f7f8e2302&layout=layers)
