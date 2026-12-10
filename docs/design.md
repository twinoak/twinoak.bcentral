# BCentral design language

Written 2026-10-31 for the phase-2 design sprint. This is the one document every screen is
built against. A task that wants to deviate says so in its report; nothing deviates silently.

## What went wrong, in one sentence

Every feature added its own coloured band at the top, so four routine conditions (clock,
storage, drill, update) shout like alarms, and the screens below were styled one component at
a time with no shared scale. The fix is a system, not a palette.

## The look, named

**A calm operations desk.** Light, neutral, dense where data is dense, quiet everywhere else.
One typeface, one accent, colour only where it carries meaning. Nothing decorative: no
gradients, no shadows on cards, no icons that are not actions, no illustrations. Think of a
well-made dispatch console or a modern logbook, not a dashboard demo and not a 1998 intranet.

Three tests for any screen:

1. Can an operator tell *what needs them* in one glance, from the top bar alone?
2. Is every colour on the screen there because it means something?
3. Would it still look right printed in black and white?

## Tokens

All in `app/src/styles/tokens.css`. The contrast script (`scripts/check-contrast.mjs`, run in
`npm run test`) is the arbiter: text ≥ 7:1 on its surface, UI chrome ≥ 3:1, in both modes.
The hex values below are the starting point; a task adjusts them to pass, never the rule.

### Colour

| Token | Light | Use |
| --- | --- | --- |
| `--bg` | `#F4F5F7` | page background |
| `--surface` | `#FFFFFF` | cards, bar, rows |
| `--surface-2` | `#F7F8FA` | table header, expanded row, inset areas |
| `--ink` | `#16191D` | text |
| `--ink-2` | `#3F4753` | secondary text, meta, labels |
| `--rule` | `#DDE1E6` | borders, row separators |
| `--rule-2` | `#BAC1CA` | input borders, stronger dividers |
| `--accent` | `#1E3A5F` | primary action, links, active nav, focus ring, wordmark |
| `--accent-weak` | `#E8EEF6` | selected row, active chip background |
| `--ok` | `#15592F` on `#E6F2EA` | delivered, connected |
| `--warn` | `#6B4A00` on `#FBF1D6` | needs a decision: clock unconfirmed, storage not persistent, update waiting, given up |
| `--danger` | `#8F2017` on `#FBEBE8` | broken: radio gone, send refused, validation errors |
| `--drill` | `#4A2A78` on `#EFE8F8` | drill mode and nothing else |
| `--focus` | `#1E3A5F` | 2 px outline, 2 px offset, everywhere |

Rules: a **colour pair is a status, not a decoration** — the tinted background is used only
on chips, badges and inline messages, never on whole bands or whole cards. Grey is the
default state of everything; colour is the exception. Red and green are never the only
difference between two things (a word or glyph always accompanies them). High-contrast mode
(`[data-contrast="high"]`, kept from P1-09) collapses greys to black/white and keeps the five
status hues.

### Type

- **Inter** (variable), bundled at `app/src/assets/fonts/InterVariable.woff2` with its OFL
  licence beside it; `font-display: block`. No Google Fonts link — the app is offline-first.
  Fallback stack: `system-ui, "Segoe UI", Roboto, sans-serif`.
- `font-feature-settings: "tnum", "cv11"` on the root: tabular numbers so times line up,
  single-storey a for a plainer face.
- Base **16 px** (settings keep three sizes: normal 16, large 18, largest 21 — P1-09's 18 px
  default is revised; the setting is where readability lives). Line height 1.45.
- Scale, in rem: `0.8125` (13 — meta, table captions), `0.875` (14 — labels, chips, help),
  `1` (16 — body, rows), `1.125` (18 — row text in the journal), `1.25` (20 — section
  titles), `1.5` (24 — page titles). Weights: 400, 500 (labels, chips, names), 600 (page
  titles, primary buttons, the wordmark). Never 700+. Never all-caps except the on-air word
  `ØVELSE`.

### Space, shape, depth

- 4 px grid: `--s-1: 4px`, `--s-2: 8`, `--s-3: 12`, `--s-4: 16`, `--s-5: 24`, `--s-6: 32`,
  `--s-7: 48`.
- Radius `--r-1: 4px` (controls, chips), `--r-2: 8px` (cards, popovers). Nothing rounder.
- Depth: cards are `1px solid var(--rule)` on `--surface`, no shadow. Only popovers and the
  toast float: `0 4px 16px rgba(22,25,29,.12)`.
- Page: `max-width: 1440px`, gutter `--s-5`, two-column layouts `minmax(0,1fr) 320px`,
  collapsing under 60 rem. No layout wider than the content needs — the empty centre of the
  current home page is the thing to avoid.

## Components

One stylesheet, `app/src/styles/components.css`, with class names used by every screen. No
component defines its own colours or sizes; a component `<style>` block may only lay out.

- **Button** `.btn` 36 px, radius `--r-1`, 500 weight, padding 0 `--s-4`. Variants
  `.btn-primary` (accent fill, white text), `.btn` default (surface, `--rule-2` border),
  `.btn-quiet` (no border, accent text — row actions), `.btn-danger` (danger text + border).
  Icon-only buttons are 36×36 with `aria-label`. Disabled: 50 % opacity, no colour change.
- **Input / select / textarea** `.field` 36 px (textarea auto), `--rule-2` border, radius
  `--r-1`, label above in 14 px 500 `--ink-2`, help below in 14 px `--ink-2`, error below in
  14 px danger with a glyph. Focus: the global ring.
- **Chip** `.chip` 24 px, 14 px text, radius `--r-1`, a 6 px dot or a 14 px glyph on the
  left; variants per status pair; `.chip-neutral` is grey. Chips are for status and
  counters, never for navigation.
- **Status column** (journal rows, P3-03; replaces the status strip; two slots since P4-00):
  a fixed-width column at the right of every row — two slots, `sent · delivered`, one 20 px
  symbol each, always in the same place, no times in the list (they are the slots' tooltips
  and the row's history). Four shapes: hollow circle `--rule-2` (not yet), filled circle
  `--ok` (done; two filled circles are the end of the chain, text protocol v2), hollow
  circle with a clock `--warn` (sent, the receipt still out), `✕` `--danger` (given up, in
  the first slot not reached — the delivered slot once sent; the slots before it stay
  filled). A batch row shows a count per slot (`23/25`, `--ok` once all are there) and `✕ n`
  under them when n > 0. The header is two 13 px labels over the slots, stuck to the top of
  the list. Incoming rows, notes, corrections and outgoing messages by phone, courier or
  verbal (P3-07: the chain is the radio's; a message by hand is a plain record) leave the
  column empty. High contrast keeps the shapes and drops the tints.
- **Card** `.card`: surface, rule border, radius `--r-2`, padding `--s-5`; `.card-title`
  20 px 600 with `--s-4` below. A card has one purpose; two purposes are two cards or tabs.
- **Tabs** `.tabs` for switching between forms of the same kind in one card (New record /
  MeshCore): text tabs, 2 px accent underline on the active one, no pills.
- **Table** `.table`: header row `--surface-2`, 13 px 500 `--ink-2`; body rows separated by
  `--rule`; numbers right-aligned tabular; sticky header when the table scrolls; row hover
  `--surface-2`; selected `--accent-weak`. No zebra stripes.
- **Row list** `.rows` (journal, undelivered messages, handover lists): like a table without columns
  borders — a grid per row of `time | who | body | status`, time 14 px `--ink-2` tabular,
  who 500, body 18 px, the status column right. A row at rest is that one line and nothing
  else, of a fixed height that hover never changes (hover tints the background `--surface-2`,
  no button or glyph appears); the line is one button (`aria-expanded`). A click, Enter or
  Space opens the row in place (P3-04): under the line, on `--surface-2`, its history with
  times and operators, its reply links, and the action row — `.btn-quiet` buttons for exactly
  the actions that apply, with the Give up and Correct forms taking the action row's place
  while open. One row is open at a time; the open row's own line, another row or `Esc`
  closes it.
  No history toggle anywhere. A line that has a point (P3-05) shows a small glyph after the
  time — `◆` in `--accent` while the point is open, `◇` in `--ink-2` once closed, the title
  as its tooltip — at the time's size, so the line's height is what it was; the open row's
  area adds the point line (title, when, by whom, the reason once closed) over the action
  row, whose first button is the row's one point action: Open point, Close point or Reopen
  point.
- **Undelivered messages card** (the journal's side column, P0-07's open items renamed in
  P4-00): "Undelivered messages (n)", a `.rows-3` list per recipient of the radio messages
  not yet at the recipient's radio — pending, sent with the receipt still out, given up —
  each a jump button with the time, the text and the packed two-slot column, oldest first (the
  groups by their oldest message); a delivered message leaves the card. One warn-tinted help
  line under the title while the send queue is paused for lack of a radio (P3-08).
- **Points card** (the journal's side column above Undelivered messages, P3-05): "Points (n
  open)",
  a `.rows-2` list with a jump button per open point — the title, its age, the line it was
  opened from — oldest first, Close with the reason field in place under the row, and a
  "Show closed" toggle for the closed ones with their reason and time. The handover page
  carries the same open points as its first list, across the grid's width, each row opening
  on Close.
- **Popover** `.popover`: surface, `--r-2`, the floating shadow, max 360 px, a title line,
  a sentence, one action button. Opened from a status chip; `Esc` closes.
- **Toast** `.toast`: bottom-left, one at a time, 4 s, neutral surface with the floating
  shadow; for confirmations only (saved, printed, exported). Never for errors.
- **Inline message** `.msg` with status variants: a 14 px line with a glyph, placed next to
  the thing it is about (a field, a list, a card), never at the top of the page.
- **Empty state** `.empty`: one sentence in `--ink-2` and one button, centred in the space
  the content would fill.
- **Icons**: a bundled set of ≤ 16 inline stroke SVGs (`app/src/lib/icons.ts`, 20 px,
  1.75 px stroke, currentColor): radio, clock, storage, update, drill, reply, send, print,
  export, import, history, retry, close, check, warning, chevron. No icon fonts, no emoji.

## The shell

One **56 px top bar**, `--surface` with a `--rule` bottom line. Nothing below it except
the page. Left to right:

1. Wordmark **BCentral** (600, accent), then the current incident as a chip-styled button
   (name, open duration; click = switcher) — the incident is what you are working on and
   belongs in the bar, not in a bar of its own.
2. **Status cluster**, four chips, each a button that opens a popover with the sentence and
   the action: radio (dot + state + "heard 3 min"), clock (✓ confirmed / warn "not
   confirmed" → confirm in the popover itself), storage (nothing when persistent and a
   folder is set; warn otherwise), update (hidden until one waits, then warn "Reload"). A
   chip that is fine is grey and short; a chip that needs a decision is tinted. **This
   replaces every band and banner.**
3. **Navigation**: Journal · Handover · Send to all · Register · Settings, as text links,
   2 px accent underline on the current one.
4. Operator chip (name; click = handover page) and the language select, compact.

**Drill mode**: the whole bar takes the drill tint (`--drill` background pair), a drill chip
with the on-air word sits next to the incident, and the document title is prefixed. No
second band. Unmistakable, because the entire frame changes colour; quiet, because nothing
else does.

**No home page.** `/#/` is the journal. First run (no operator name) shows a setup card at
the top of the journal: name, clock confirm, radio connect — three fields, one button.

## Screens

- **Journal**: the main column starts with one card with two tabs, one job each (New record,
  shown on load: what is written by hand; MeshCore: a message over the radio, P3-01) —
  compose lives above the newest-first list, where new rows appear. Below it the
  row list. Side column: points, undelivered messages, last heard from, each a card with a
  count in its title. The incident bar is gone (it is in the shell).
- **Handover**: four cards in a 2×2 grid at ≥ 60 rem, each a row list with its count in the
  title, the operator change and clock confirm in a slim card above them.
- **Send to all**: compose card on top, the queue as a table below with a progress line
  (counts + time to drain) in the card title.
- **Register**: a contact list (P3-06: a radio is optional) — a table with a toolbar (search
  box, the radio filter All / Has radio / No radio, Import, Export, Print, Add contact); the
  radio column is the glyph and the key's prefix, or a dash; add/edit in a popover-sized card
  to the right or inline, not a separate page, with the radio's key and origin as one section
  at the end of the form.
- **Radio**: state card (transport buttons, self info, drift), contacts table, log as a
  monospaced 13 px row list newest first.
- **Settings**: single column of cards, one per topic (Operator, Clock, Radio, Hub, Text &
  contrast, Language, About). The clock confirm checkbox stays here *and* in the chip
  popover. (The Journal folder card went with the mirror in P4-00: the box is the journal of
  record.)
- **Print** pages: unchanged structure, the tokens applied, 12 pt body, black on white.

## Forbidden

Gradients; shadows on static surfaces; full-width coloured bands; cards with a coloured
left border; pills containing a whole sentence; emoji; icon fonts; Google Fonts links; more
than one accent; all-caps labels; centred page layouts with empty flanks; any colour literal
outside `tokens.css`.

## As built

Written 2026-10-31 at the end of the sprint (P2-05). What the five tasks built differently
from the text above, and why; the reports under `tasks/phase-2/reports/` have the detail, and
`docs/screens/` the screenshots of every screen.

- `--rule-2` is `#7f8791`, not `#bac1ca`: the document's grey is 1.8:1 on white and an input
  border is chrome at 3:1 on every grey surface. `--rule` stays as written and is not checked
  (a separator is decoration). Four tokens the text implies but does not name exist:
  `--on-accent`, `--shadow`, `--scrim` (the shortcut overlay's backdrop), `--font-mono`.
- Every size is `rem` with the document's px at the 16 px root, so the text-size setting
  scales the whole screen; the side column alone is the written 320 px.
- The status strip of P2-01 (chips without a background, the dot and the word carrying the
  state) was replaced in P3-03 by the status column, see below; a chip outside a row list
  keeps its tint.
- The bar: Radio is not in the navigation (five screens as listed; the radio chip and
  Settings reach it). The chip details ("· heard 3 min", "· open for 2 h") show from 1440 px
  up; below, the popover carries them. When three chips are tinted at 1280 px the navigation
  half drops to a second right-aligned line; the calm bar is one 56 px row. The incident
  switcher is a popover-sized card with the pick, create, close/reopen, export and print
  controls, not a one-sentence popover.
- The journal: the row list is a subgrid with the status column on a fixed width, so the
  columns line up and the body keeps the rest; the row actions were a line under the row on
  hover, focus or expansion until P3-04 made the row open on click, see below; a corrected
  entry reads its latest correction's text with a neutral "corrected" chip (the pencil icon)
  after the time, the original and every correction in its history, and Correct is one
  prefilled box in the open row's area while the row's text is hidden (P3-02) — a correction
  is never a row or a line of its own; the compose card is padded `--s-4` vertically so ten
  one-line rows fit under it at 720 px; `pending` is a warn state on a chip (the queue),
  three hollow slots in the column.
- The status column (P3-03): a slot is 4 rem wide, the column 12 rem, not the 7.5 rem the
  task named — the header's 13 px labels ("Delivered", "Bekræftet", "Confirmed") need about
  60 px each, and a label that does not fit over its slot is no header. The symbols are
  drawn in `components/SlotSymbol.svelte` on the icon grid, outside `lib/icons.ts` (an
  icon is an action or a state the bar names; these are the one set the column draws), the
  check cut out of the filled disc in `--surface`. In the open-items card (320 px) the
  slots pack to 1.5 rem each and there is no header: the tooltips say what the journal's
  labels say. The handover's age moved from the end of the strip to after the time. The
  queue's table keeps its state chip with the column's symbol in place of the dot.
- Click to open (P3-04): a row's cells sit on a `.row-line` inside the row (a subgrid of the
  row's subgrid, `components/Row.svelte`), which is the one button-like, focusable thing in
  the row — `role="button"`, `aria-expanded`, `aria-controls` to the `.row-area` it opens —
  so the row's padding stays on the row and the ring sits in it; the row itself cannot carry
  `aria-expanded` (a list item's role does not support it) and cannot be a `<button>` (it
  would hold the buttons of its area). The hover reveal of P2-03 is gone with its rules: no
  `:hover` rule in the sheet changes a box property, and the screenshot script measures
  every journal row at rest, hovered and focused. The reply links ("↳ answers 19:03",
  "answered 19:03") moved from the body into the open row's area, so the line at rest holds
  no control at all. Enter and Space are the line's own keys, as on a button, so the handover
  page gets them without registering a shortcut; the overlay lists them under the row. The
  handover's three entry lists are on the same `Row` with the same history list
  (`RowHistory.svelte`), one row open at a time across the page, the actions in the open row
  rather than always shown; its quiet-radios list is a register list, not journal rows, and
  keeps its one button on a line under the row. An open item in the side card opens the row
  it jumps to. A send-to-all row opens into its recipient rows, which open inside it without
  closing it (the one exception to "one row open"), with "Retry all given up" as its own
  action row when any recipient can be retried.
- Points (P3-05): a point is never a row of the journal or of the print — a correction is
  not one either — so the list stays one line per slip; the origin line carries the glyph
  and the open row the point line and the action. The glyph is a plain character in the
  time cell, like the direction arrows (an icon is an action or a state the bar names), with
  two shapes so the state survives black and white. The Points card sits above Open items
  because it is the staff's to-do list, and its rows are jump buttons like the open items'
  with Close on a line under the row (a button cannot sit inside a button); the handover's
  points list is on the journal's `Row` and opens on its Close, spanning the width above the
  2 × 2 grid with its height capped, so the four cards keep their room. `P` on a focused row
  runs the row's one point action and opens the row first when a form is needed. The print
  block is a three-column table at the end of the document (title, state with the time and
  reason, the origin line), left out of a "since last print" that has no changed point.
- `#n` and the status chain are the radio's (P3-07): an outgoing message by phone, courier
  or verbal is a plain record — the text as typed, no number, no prefix, no status, nothing
  to mark — so its row has an empty status column like an incoming row's, and its open area
  offers the point action and Correct and nothing else (no history: there is none). The
  Mark form offers the radio's two manual statuses, roger and given up. "Send by courier" on
  a given-up radio message adds the courier record with a point on it, so the follow-up the
  chain used to carry is on the to-do list; the New record tab's one button says "Add to
  journal" for all three kinds. The print page writes the strip sentence and the status word
  for radio messages only.
- A queued message can still be marked (P3-08): the open row hides Mark and Retry only while
  the radio is in the middle of transmitting the message (the payload handed over, the ack
  awaited); a message waiting in the send queue — also while the queue is paused because no
  radio is connected — offers Mark and Correct, and marking it confirmed or given up takes it
  out of the queue first, so a reconnect never sends it. The status column keeps its waiting
  words meanwhile. The "Unconfirmed messages" card carries one warn-tinted help line under
  its title while the queue is paused ("n waiting — no radio connected. Open a message to
  confirm or give it up by hand."); the MeshCore tab sends without a radio — the message
  waits in the paused queue, and the form's "no radio" line is a warning saying so, not an
  error — because the operator is never to be left with a radio message they can neither
  send, confirm nor give up.
- An unconfirmed radio message is closed with one click (P3-09): people in the field forget
  to send `R`, and the staff must be able to stop waiting without claiming a confirmation
  they do not have. Close — first on the open row's action line, directly on each row of
  the "Unconfirmed messages" card (on a line under the jump button, as the Points card's
  Close: a button cannot sit inside a button) and on the handover's open and given-up rows,
  and on `L` — opens one small field "Note (optional)" with Close and Cancel, and Close
  without typing closes at once. The message leaves the unconfirmed lists as `closed`, a
  terminal status: a short `--ink-2` dash in the confirmed slot (not the `--ok` check — it
  is not a confirmation, and not the `--danger` cross — nothing failed), "closed by the
  staff · the note" in the history and "closed 14.40" on paper. Mark keeps roger and given
  up with a required reason for the cases where the staff do know. A late `R` is an
  ordinary incoming message by the protocol and changes nothing; the closed row's history
  lists it as "R12 received 15.02, after close" by the exact `Rn` match, and the handover's
  unanswered list leaves it out for the same reason. The handover's old Close, which
  recorded a roger with a required reason, is this Close now.
- Text protocol v2 (P4-00, 2026-12-05): roger, the `#n` numbering and the message Close of
  the two paragraphs above are gone after the first drill (`docs/decisions.md`). The status
  column is two slots, `sent · delivered`, four shapes (no check, no dash): two filled circles
  say the message is at the recipient's radio and that is the end of the chain. The
  "Unconfirmed messages" card and handover list are "Undelivered messages" — pending, sent
  with the receipt still out, given up — oldest first, which the handover's lists always
  were; a delivered message leaves them, and what needs following up is a point. Mark is
  "Give up" with a required reason, on a pending or sent radio message, hidden only while the
  radio is transmitting it (P3-08's rule stays); delivered offers Correct alone. The
  handover's given-up list keeps Retry and Send by courier; its third button went — leaving a
  message given up is the third decision — and "send by courier" records the reason as a
  given-up on the original rather than a roger. The compose forms show the text as typed
  with the byte count, the ØVELSE prefix the one thing in front of it in a drill; the
  correction form keeps that prefix fixed. The journal folder (P1-04's mirror), its Settings
  card and its chip states are gone: the storage chip warns only when the browser has not
  promised to keep its local copy, and the sentence says the box keeps the journal.
- The app as a hub client (P4-06, 2026-12-05): the browser owns no radio any more
  (`docs/architecture-v2.md`), so the bar's cluster is five chips — a new **Last synced** chip
  first (grey "synced 12 s ago · via box", warn when the stream has been silent two minutes,
  danger "Not connected to the box" when no hub answers; the popover carries the hub, the
  counts and the retry time), then the radio chip reading the hub's state ("radio on the box"
  on the internet hub, "No radio" when no hub answers, with the one-line reason). The MeshCore
  tab and Send to all post to the hub and are disabled with one line saying why (not connected,
  the radio is on the box, not logged in) instead of queueing locally; the queue page reads the
  hub's queue. Two cards join the journal's main column, shown by the login gate above the
  page: the enrol card ("Ask someone at the table for a code": six code boxes in the component
  sheet's `.code-boxes` with a paste that fills them, the device name, the iPad home-screen
  hint) and the password card; logged out, the journal is read-only with a warn line and no
  action rows. The operator chip opens a popover (Settings, and "Let someone in" with the code
  in `.invite-code` at `--fs-24` with its countdown). Settings' Radio card lost the hub's
  numbers (attempts, gap) and its Hub card is the hubs in priority order, the additional ones,
  this device and Log out; the setup card lost the radio connect. A `#/portal` placeholder is
  the only screen in setup mode. No colour or size entered a component: the two new text sizes
  are tokens in `components.css`.
- The box portal (P4-10, 2026-12-05): a box in setup mode serves the setup wizard — one card,
  five numbered steps as a line of chips (the current one accent, the ones done grey with a
  check), Back and Next under the fields, every fault under its field as it is typed, the
  generated secrets (the wifi passphrase, the two passwords) as read-only monospaced fields
  with "Generate again" and "Print the two cards" (the kit card and the admin card, P5-12), one warn line saying they are shown once.
  Apply lists the agent's per-item result as rows with a chip whose word carries the outcome
  (applied ok, unchanged grey, failed danger with the agent's reason, needs a reboot warn), then
  the done screen with the uplink, the certificate and the mode as a definition list. The kit
  label is a `.doc` in a new `.doc-label` class (A6, 105 × 148 mm on screen and on paper with a
  thin black edge to cut along; the secrets in monospace, a `.label-blank` line where a value is
  to be written by hand). Settings → Box is one column of cards like Settings, an Apply per
  card; the box status page is eight cards in two columns from 60 rem — network, power, time,
  storage, system, radio, certificate, peers — each with its time of measurement in the title's
  count slot, Copy as a compact button, "not fitted" as a grey chip when the agent did not
  report the block, and a one-series 24-hour sparkline on the power card (`.sparkline`: a 2 px
  line in the ink over a hairline base, the numbers in the rows beside it, nothing coloured).
  The bar's cluster gains two chips on a box: Uplink (grey while up, grey "No uplink" when none
  is configured, warn while a configured uplink is down; its popover opens the status page) and
  the certificate chip, which folds into the clock-like pattern — hidden while fine, warn under
  14 days, danger expired or absent. The enrol card carries the admin bootstrap ("Enrol this
  device with the admin password") under a quiet toggle, so the code stays the ordinary way in.
- The board (P4-13, 2026-12-06): the projector in the staff room is one more client of the box,
  at `#/board` (Settings → "Open the board"), the whole viewport with no bar, no toast and no
  shortcuts but `F` for full screen — nothing to click, nothing tints under a pointer, which hides
  after 3 s. It is the journal's own components at wall size: the root is 28 px (`?size=l`, the
  scale × 1.75) or 36 px (`?size=xl`) while the board is shown (`data-board-size` on the root in
  `tokens.css`, after the text-size roots), so the smallest size on the scale is 22.75 px and
  nothing is under 20 px; the page background stays light (a projector washes out dark) and high
  contrast is the root's attribute as everywhere. The header is a card: the incident with the
  drill chip and the drill pair over the header (the shell's rule), the box's clock at `--fs-40`
  — this PC's clock plus the offset off the `Date` header of `/auth/me`, read when the stream is
  live, after every round and every ten minutes; a warn chip says when the clock is the PC's —
  the radio and uplink chips from the bar's own rule, the operator on duty off the latest
  handover note (`handover: ‹old› → ‹new›`, else who opened the incident) and a live chip. **The
  one full-width band of the design**: after 30 s without a word from the stream (the heartbeat is
  every 15 s) a band in the warn pair says so, in the danger pair when no hub answers; on a wall
  nobody watches a 24 px chip, so this is the one place a band is right, and the rule in
  §Tokens ("never on whole bands") has this one exception. Three columns at 1600 px and up,
  stacked below: open points (title, age, origin; closed within ten minutes struck through at the
  bottom, then gone), undelivered messages (recipient, text, state as a chip — waiting with the
  hub's own words or the resend attempt, given up — and age; a send-to-all with any recipient
  still undelivered is one row with "12/25 delivered"), and the latest twelve journal rows on
  `.rows` with the two-slot column under its labels, exactly the journal's cells. The board's
  rows are padded `--s-1` vertically so twelve one-line rows fit a 1080 px wall at 28 px, and
  every text is one line with an ellipsis — a wall is read, not scrolled, and a list is cut, never
  scrolled. The strip at the bottom is the quiet radios (not heard from within the quiet-radio
  minutes of Settings) as chips, quietest first, danger for never heard.
- Points with radios (P4-14, 2026-12-06): who is on a point is a line of chips under the point
  line — in the open row's area, under the Points card's row, on the handover's points row — each
  contact a `.chip` with a small ✕ inside it (`.chip-remove`, the chip's own colour, a round hit
  area no taller than the chip) and the quiet Assign button at the end, which opens the one-line
  register select in place like every row form. The journal's point filter is a `chip-accent` in
  the bar after the operation, with the same ✕; "Show only" on a point is a quiet row action with
  `aria-pressed`. The board's points carry the same chips under the origin line, one line, cut,
  a quiet radio in the warn pair and never heard in danger — the strip's rule. The compose forms
  gain one select, Point, in the line of fields; an incoming record shows a sentence instead
  (the rule tags it). The switcher lists the open operation and then the closed ones under
  "Closed — reading only", and while one is open the create form and Reopen give way to one
  sentence naming it.
- More than one open operation (P5-27, 2026-12-10): the switcher's group "Open" lists every open
  operation, the open one by the rule first (the one open the longest), and "Closed — reading
  only" holds closed ones only. While more than one is open, one warning line — a plain
  `.msg msg-warn`, no new visual — names each with the time it has been open since (to the
  second; the date in front when it is not today) and says to close the one that should not be
  open; the options carry the same time ("Strømsvigt · open since 19:02:11"), so two of one name
  can be told apart and each selected and closed. The line stands at the top of the switcher, at
  the top of the journal page whichever operation is shown, and on the board under the band —
  there one line, cut with an ellipsis, so the columns keep their height. Create and Reopen stay
  refused while any is open; the sentence names the open operation by the rule, with its time
  while more than one is open.
- The portal's first ten minutes (P4-18, 2026-12-07): the wizard's welcome step has three states —
  waiting for the box, press the button, the button was pressed — read live from the box before
  any login, and the setup password's field is disabled until the third, with its help line
  saying what opens it. The pairing wait counts in words ("… 12 s of at most 90 s"), and its
  timeout says how long it waited. The done screen ends with "The first device" as three numbered
  steps (open the box's address, "Enrol this device" with the admin password, then codes); the
  wizard itself enrols nobody. The certificate card has **Renew now**: a toast, then "renewal
  started at …" under the rows, which follow the box's status when the renewal is done. In the
  devices table the box's own row reads "the box itself".
- The sync client (P5-01, 2026-12-07): Settings → Hub has a read-only **Devices** line — one
  row per device of the association with its name, "this device", who let it in, last seen
  where the row has it, and revoked — which reads "Read from the hub when it answers" until the
  hub has; the journal shows a "Reading the journal …" line until the
  entries read belong to the incident picked, instead of flashing the closed notice. The board's
  clock now takes the hub's time from the stream's heartbeat, not the `Date` header.
- The polish list (P5-03, 2026-12-07): the board at `xl` between 1600 and 2199 px puts the latest
  lines under the other two columns, across the width, with the header's chips on a line of their
  own and the quiet strip at one line; everywhere else the strip wraps to a second line. A stream
  that drops says so in the band ("The connection to the box was lost — trying again").
  The handover's unanswered list is `.rows-in` — time, who, text — with no empty status column.
  The queue's rows have **Take out**, and Retry puts the message back; "Send to all" has the Point
  select. **Renew now** has the days left and Let's Encrypt's limit beside it and, above 60 days,
  asks for a second press; the factory reset says whether the journal was exported and otherwise
  takes the phrase "uden eksport". The wizard's done screen stops asking once the box has switched
  and gives the new address.
- The sync client's second round (P5-16, 2026-12-09): one **notice band** `.notice-band` may sit
  between the bar and the page — the warn pair across the viewport's width, one sentence and at
  most one button — for the two things only a reload puts right: "Reload to be able to switch to
  the internet hub" (the page was loaded before the box named that hub; the sync popover says
  the same) and "Close other tabs with BCentral, or reload them" (another tab holds a database
  upgrade back; on the old tab itself the band has the Reload button). The board shows the second
  and reloads itself for the first, never while a card is up. The sync popover's refused count is
  a quiet button, "Refused by the hub: n", that opens the list under it: kind, time, the first 60
  characters, and the hub's reason as a sentence; under it when and which hub refused (by the
  name the hub announces; a row from before P5-28 names none), and on the row of an entry, an
  operation or a register entry a quiet "Try again" that offers that one object once more (the
  list is in the device's database and reads the same after a reload). The **Devices** line of Settings → Hub is name,
  state (enrolled or revoked) and "this device"; who let a device in and when it was last seen
  are on the admin's table only. The enrol card has a done state, shown only when the hub made
  the browser a new device: both names, and that the old one is still in the list. The radio
  chip of a browser without a session is the grey "Radio", never the last state it saw.
- The other screens: table rows are `--s-1` tall in padding (32 px) so fifteen register and
  twelve queue rows fit a 720 px screen; the send-to-all compose card folds once a batch is
  queued and reopens from the queue's title; the handover's row actions were always shown
  until P3-04 put them in the open row; the register's Print is icon-only and its Notes and
  Origin columns are in the form, not the table (P3-06: the table shows phone and the radio
  instead, the origin in the radio cell's tooltip); Settings has seven cards since P4-00
  (eight before: the Journal folder card is gone) with a Save per card of typed values.
- Print: the document is a `.doc` block in `components.css` (a sheet on screen under a
  toolbar, 12 pt black on white on paper), and the paper rules at the end of the same file
  turn every chip into its word and drop every edge and tint; the drill line keeps a black
  border. No separate print stylesheet.
- The colour-literal test is on at zero; the transition stylesheet and the alias block are
  gone.
