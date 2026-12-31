# Penpot to code — Patient flows (Clinic letter)

The selected Penpot direction is **Clinic letter** in file `Clinicq Web Client`.
This file tracks the design-to-code handoff for the patient flows. Penpot is the design
reference; tokens in `web/src/styles.css` are the source of truth in code.

## Status

- Shared tokens and self-hosted fonts: ported (`web/src/styles.css`, `web/public/fonts/`).
- Auth pages and brand mark: ported (PR `fix/style-a-auth-brand`).
- Patient-flow primitives: ported in `web/src/styles.css` (`.flow-page`, `.flow-back`,
  `.flow-label`, `.flow-title`, `.flow-intro`, `.flow-card`, `.flow-divider`,
  `.status-pill`, `.status-dot`, `.flow-page .button-primary/.button-secondary`).
- Feature screens: still on `PagePlaceholder`; convert in the order below.

## Penpot board map (page `Patient flows · Auth-aligned`, Clinic letter)

| Flow / screen | Penpot boards | Angular slice / route |
| --- | --- | --- |
| Find care | `Discovery · A · Desktop`, `Mobile`, `Desktop Empty`, `Mobile Empty`, `States`, `Mobile Menu open` | `features/catalog` `/` |
| Book | `Book · Desktop`, `Mobile` | `features/bookings` `/book` |
| Booking confirmed | `Booking confirmed · Desktop`, `Mobile` | `features/bookings` `/book/confirmation` |
| Appointments + cancel | `Appointments · Desktop`, `Mobile`, `Cancel dialog`, `Empty`, `States` | `features/bookings` `/appointments` |
| Waitlist + join | `Waitlist · Desktop`, `Mobile`, `Empty`, `States` | `features/waitlist` `/waitlist` |
| Account + delete | `Account · Desktop`, `Mobile`, `Delete dialog`, `States` | `features/patients` account route |
| Assistant chat | `Chat · Desktop`, `Mobile`, `Empty`, `States` | `features/assistant` `/assistant` |
| Checkout | `Checkout · Desktop`, `Mobile`, `States` | `features/payments` checkout route |
| Payment status | `Payment status · Desktop`, `Mobile`, `States` | `features/payments` status route |

## Conversion order

1. **Find care (`features/catalog`)** — establishes the patient shell: desktop nav tabs
   (Find care / Appointments / Waitlist / Chat / avatar), mobile CQ + menu, filter panel,
   slot list, waitlist/doctors/services sidebar. Confirm the shared button and input
   primitives against the real page before copying them elsewhere.
2. **Book + Booking confirmed (`features/bookings`)** — consent checkbox, disabled
   confirm state until checked, booking summary panel, receipt confirmation.
3. **Appointments (`features/bookings`)** — paginated list, status pills, deposit and
   cancel actions, cancel dialog, empty state.
4. **Waitlist (`features/waitlist`)** — join form, request list with position, empty state.
5. **Account (`features/patients`)** — profile panel, export/download, delete dialog.
6. **Assistant chat (`features/assistant`)** — message list, composer with disabled send
   when empty, fallback state.
7. **Checkout + Payment status (`features/payments`)** — deposit amount in booking summary
   and CTA, PayMongo handoff, pending/failed/paid states.

## Rules carried from the mockups

- Headings use `--font-display` (Newsreader 600); UI/body uses `--font-ui` (Public Sans);
  money strings use `--font-money` (Inter) for the `₱` glyph; booking references use
  `--font-reference` (Roboto Mono).
- No mono uppercase eyebrows; small labels are blue sentence case `.flow-label`.
- Active nav is blue text with a 2px blue underline, not a pill.
- Surfaces: white `#FFFFFF` cards on `--paper` `#F7F9FB`; tinted cards use `--pale`
  `#EAF2F8`; 1px `--border` `#DCE6EE`; controls 12px radius, surfaces 16px radius.
- Primary buttons are blue `#1273C9` with white labels; disabled buttons use `--line`
  fill with muted label text. Danger actions use coral `#E5533A`.
- Time values in Patient flows boards use 12-hour format and money uses `₱`; verify
  formatting helpers before wiring data.
- Every edge state from the Clinic letter `States` boards must exist in code (slot taken,
  consent required, appointments empty, waitlist empty, chat fallback, payment pending,
  payment failed, checkout blocked) plus the empty screens.
- Accessibility: 44px minimum targets, visible 3px focus ring, real labels, errors next
  to fields with text not colour alone, reduced-motion respected.
