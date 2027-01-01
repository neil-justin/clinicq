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

## Chosen visual direction: Style A · Clinic letter

Neutral cool paper surfaces, flat solid fills, serif headings, blue actions and coral
accents. Newsreader for headings, Public Sans for UI and body, Inter for money strings
and Roboto Mono only for booking references. No gradients, no blur, no purple, no
mono uppercase eyebrows.

### Tokens (`web/src/styles.css`)

| Token             | Value     | Use                                            |
| ----------------- | --------- | ---------------------------------------------- |
| `--paper`         | `#F7F9FB` | Page background, input fields                  |
| `--ink`           | `#1E2A2A` | Body text, headings, secondary button labels   |
| `--muted`         | `#5C6B66` | Hints, footer text, secondary labels           |
| `--blue`          | `#1273C9` | Primary buttons, focus rings, brand tile       |
| `--blue-hover`    | `#0F63B0` | Primary button hover                           |
| `--blue-ink`      | `#1273C9` | Links, active navigation, small blue labels    |
| `--coral`         | `#E5533A` | Plus sign, invalid borders, error accent       |
| `--pale`          | `#E7F1FB` | Status surfaces, pale cards, icon app bg       |
| `--border`        | `#DCE6EE` | Card and input borders                         |
| `--line`          | `#DCE6EE` | Dividers, header border, disabled button       |
| `--soft`          | `#EAF2F8` | Hover and tinted panel background              |
| `--placeholder`   | `#5F6F86` | Input placeholder and disabled label text      |
| `--error-ink`     | `#B93A22` | Error text; coral stays the border/accent      |
| `--blue-line`     | `#0F63B0` | Primary button outline                         |
| `--border-strong` | `#B9D2E8` | Hover outline on Google/secondary buttons      |
| `--white`         | `#FFFFFF` | Card surfaces                                  |

### Type and shape

- Headings: Newsreader SemiBold (`--font-display`), 600 weight, tight line-height.
- UI and body: Public Sans (`--font-ui`) 400–800, loaded from `web/public/fonts`.
- Money strings: Inter (`--font-money`) 600–700 so `₱` renders reliably.
- Booking reference only: Roboto Mono (`--font-reference`) 500.
- No mono uppercase eyebrows; active navigation is blue text with a 2px blue underline.
- Inputs and buttons: `min-height: 52px`, `border-radius: 12px`.
- Cards and panels: `border-radius: 16px` desktop and mobile; 1px `--border` outline.
- Primary button: blue fill with white label; disabled uses `--line` with muted label.
- Errors use pale surface with coral left accent, not a filled red box.
- Body copy: 15px base with generous line-height; labels 12.5–13px.
- Motion is short and functional: colour/border transitions around 160ms, icon/active
  transitions around 120–200ms. Do not add decorative animation.

## Brand mark: CQ + plus — Medium (selected)

The selected mark is the **Medium** size variant of **CQ + plus** in the Style A type:

- Blue rounded tile, `#1273C9`, radius 52 on a 190×190 canvas.
- White `CQ` monogram, Public Sans weight 800, size 82 on that canvas, zero extra letter
  spacing, centered.
- Coral plus sign at the top-right, `#E5533A`: 38×38, bar thickness 10, rounded bar ends,
  offset 26 from the top and 24 from the right on the 190 canvas.
- In the app header the mark is shown **alone at 40×40**, with no wordmark or brand text.
  The link keeps an accessible name (`Clinicq home`).
- Favicon and app icons are generated from the same artwork and Public Sans 800 outlines;
  apple-touch icon places the tile on a pale `#E7F1FB` square. Keep the `?v=` cache-buster
  in `web/src/index.html` moving when icons change.

Source of truth: `web/public/favicon.svg`, `web/src/app/app.html`,
`web/src/styles.css`. Regenerate `favicon.ico` and `apple-touch-icon.png` from the SVG
when the mark changes; do not hand-draw a second variant.

## Auth pages

Selected direction: **Variant A — centered single-column form card** (login, signup,
verify email, forgot password, reset password) in the Style A palette and type.

- Centered card, `max-width: 520px`, white surface, 1px `--border`, 16px radius,
  padding `30px 34px 26px`.
- Serif `h1` in Newsreader 600, `clamp(1.85rem, 3.6vw, 2.2rem)`. Single column. **No eyebrow
  label and no lead or subtext paragraph under the heading** — keep only labels, short
  hints, errors and links.
- Icon-led inputs: an icon at the left inside each field, 46px tall, 12px radius, paper
  fill with 1px border; invalid fields use a 2px coral border. Password has a show/hide
  eye toggle with accessible label.
- Primary action is the full-width blue button with white Inter 600 label; Google sign-in
  renders the official GIS button as a transparent overlay on a styled visual button so
  the account chooser opens reliably. Never show a fake Google button that cannot launch
  the chooser.
- Divider text is a small sentence-case `or` between rules in Public Sans.
- Card footer sits outside the card: `© 2026 Clinicq` on the left, Privacy and Terms
  links on the right. No extra marketing copy.
- Mobile (below 760px): card padding reduces to `22px 18px 20px`, radius 16px, heading
  1.7rem; layout stays single column.

## Landing page

The public landing page lives at `/`. Find care lives at `/find-care` after sign-in, and
patient navigation points there. The landing page uses the Style A tokens and targets
technical recruiters only, presenting the project as owned portfolio work while keeping the
live app one click away. It uses a split product layout: hero copy beside a framed app
screenshot, a core stack logo strip and a numbered list of bookkeeping rules. The footer is a
compact bar with the brand mark, source link, legal links and session action. Signed-in
patients see `Open Clinicq`,
signed-in staff see `Staff console`, and hidden guest `Sign in` actions switch to the matching
app action. Copy talks about outcomes and ownership without first-person phrasing or absolute
claims, and stays plain and specific: no slogan headings, no invented testimonials, and no
claims for clients that are not in the repository yet.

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
  Object, tokens) unless the user needs that distinction. The landing about section is
  the one place that names the stack, project status and repository links for technical
  readers.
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

- [Patient flows · Auth-aligned — current and Style A side by side](https://design.penpot.app/?screen=workspace&team-id=e7772416-37f3-8062-8009-2af1b4f746cc&file-id=f58314f6-2d68-802a-8009-2af3f9f52c53&page-id=5c61b802-1e45-805c-8009-2db9186f9cbe&layout=layers)
- [Discovery · Auth-aligned](https://design.penpot.app/?screen=workspace&team-id=e7772416-37f3-8062-8009-2af1b4f746cc&file-id=f58314f6-2d68-802a-8009-2af3f9f52c53&page-id=5c61b802-1e45-805c-8009-2da21d4c3e15&layout=layers)
- [Style Probe · Clinic letter](https://design.penpot.app/?screen=workspace&team-id=e7772416-37f3-8062-8009-2af1b4f746cc&file-id=f58314f6-2d68-802a-8009-2af3f9f52c53&page-id=b1c3448f-477d-80ac-8009-2de21c1b56e4&layout=layers)
- [Auth · Selected A — desktop + mobile](https://design.penpot.app/?screen=workspace&team-id=e7772416-37f3-8062-8009-2af1b4f746cc&file-id=f58314f6-2d68-802a-8009-2af3f9f52c53&page-id=95001797-f878-80d9-8009-2bff8f86785a&layout=layers)
- [Design Direction & Constraints](https://design.penpot.app/?screen=workspace&team-id=e7772416-37f3-8062-8009-2af1b4f746cc&file-id=f58314f6-2d68-802a-8009-2af3f9f52c53&page-id=58fb7955-62d7-8010-8009-2c15f5da6f40&layout=layers)
- [Brand Mark · CQ + plus — Medium selected](https://design.penpot.app/?screen=workspace&team-id=e7772416-37f3-8062-8009-2af1b4f746cc&file-id=f58314f6-2d68-802a-8009-2af3f9f52c53&page-id=5de92e35-c865-80a5-8009-2c1f7f8e2302&layout=layers)
