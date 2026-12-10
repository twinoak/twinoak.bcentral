# app

The staff's browser app. Offline-first PWA in TypeScript: a client of the box (the hub,
`hub/`) that owns the MeshCore companion radio — it logs in once, syncs its journal cache in
IndexedDB with the hub both ways, shows what the hub's radio is doing, sends through the hub,
exports with one click, and keeps working on its cache when the box is away (P4-06,
`docs/architecture-v2.md`).

## For the staff: installing BCentral on a laptop

BCentral is a web page served by the box in the kit — join the staff wifi and open the box's
address (on the kit card) — that installs itself as an app. Once installed it opens without
the box too, on its cached journal; the box is needed to send radio messages and to see what
the others at the table write.

**Which browsers.** Any: Chrome, Edge, Firefox, Safari — a laptop or an iPad. The radio is the
box's, so the browser needs nothing special. On an iPad, add the app to the home screen
(Share → Add to Home Screen): Safari deletes a site's storage — and with it this device's key —
after 7 days without use, and the app would have to be let in again.

**Getting in.** A browser is let in by a colleague: the first screen says *Ask someone at the
table for a code*. A logged-in colleague clicks their name in the top bar, presses **Let
someone in**, and reads out the six digits shown large (valid five minutes, used once); you type
them into the six boxes, give the device a name ("Thomas' iPad") and press **Join**. From then
on the browser is one of the association's devices and logs in by itself; the staff password
(on the kit card) is asked once per hub — the first time this browser meets the internet hub,
or when a session has expired. A wrong code says so; after too many wrong codes at the table
new codes pause for fifteen minutes.

**Install.**

1. Open the box's address in the browser, or https://hub.bcentral.dk away from the table.
2. Chrome / Edge: the install icon in the address bar, or the menu → *Install BCentral*. Safari
   on iPad: Share → *Add to Home Screen*. Confirm.
3. BCentral opens in its own window and gets an icon. Open it from there from now on.
4. The journal opens with a setup card: type your name and tick the clock if it is right,
   press **Start**. The clock can wait; its chip in the top bar does the same later.

**The top bar says what needs you.** One bar on every screen: the operation (da: *indsats*) you
are working in (click it to switch, create, close, export or print; one operation is open at a
time, the closed ones are listed for reading — should two devices that were apart each have
made one, a yellow line names them with the time each has been open since, until one is
closed), the point you are standing in as a chip with ✕
when the journal is filtered to one, then a row of small status chips —
**Last synced** (grey "synced 12 s ago · via box" while the box answers; yellow when nothing has
been heard for two minutes; red **Not connected to the box** when no hub answers — the popover
says which hub, how much was received and sent, and how many of your entries wait to be sent),
radio (the box's radio: connected, blind, no radio, or "radio on the box" when you are on the
internet hub), clock, storage, and an update when one waits. A grey chip is fine; a tinted chip
needs a decision, and clicking it shows one sentence and one button (confirm the clock, sync
now, reload). Then the screens, your name (click it for Settings and **Let someone in**) and the
language.

**The clock is the box's.** At the table the clock chip is green and says *Clock from the box*
(da: *Ur fra boksen*). The box keeps the time — from the internet when it has an uplink, from the
satellites through its radio when it has none — and your laptop takes its clock from the box, so
every line is stamped with the same time on every laptop, whatever the laptop's own clock shows,
and there is nothing for you to tick. When the chip is yellow and says *Clock not confirmed*, the
box has no time it will vouch for: it was switched on with no uplink and its radio has not found
the satellites yet (indoors, or in the first minutes after power-on), or the radio is unplugged.
Then do as on a laptop on its own: open the chip, check the time it shows against a phone or a
watch, and tick **The clock on this PC is correct** — your lines then say that an operator
confirmed the time. Move the box, or its radio, to a window or outdoors when you can; once it has
found the satellites, reload the app and the chip is green. Nothing you have written changes:
every line keeps the word on the clock it was written with.

**The journal is where you work.** One card on top with two tabs, one job each: *New record*
(da: *Opret registrering*) for everything you write into the journal by hand — a note, an
incoming message, an outgoing message, the two message kinds by phone, courier or verbal; an
outgoing one is a plain record of what was said, with no status, because the call was the
delivery — and *MeshCore* for a message over the radio, and nothing else. A radio message
goes out exactly as you typed it (in a drill with `ØVELSE ` in front, nothing else is ever
added), and the byte counter under the field counts what goes on the air. Reply on an
incoming row opens the tab its transport belongs to; under it the journal, newest first, one
line per slip: the time, who (→ a message out to a radio or a person, ← a message in from
one, or the operator for a note), the text, and at the right the status of a radio message as
two fixed slots under the labels *Sent · Delivered*: a hollow circle until the state is
reached, a filled one when it is, a clock while the radio waits for the receipt, a cross where
the message was given up; hover a slot for the time and the reason. **Delivered means the
message is on the recipient's radio; if it needs following up, open a point.** Nothing in
what comes back from the field is read by the app: an answer is an ordinary incoming row, and
whether an order was acted on is the staff's to judge, not the radio's to say. The slots are
the radio's: a message by phone, courier or verbal leaves the column empty, like an incoming
one. A send-to-all row shows a count per slot ("23/25") and the given-up count under them. A
row is one line until you click it (or press Enter or Space on it): then it opens under its
line with its history — every step with its time and who did it — and the buttons that apply
to it: Retry (given up) or Send (never sent), Give up and Correct on a radio message that is
not delivered yet (a message waiting in the send queue — also while the queue is paused
because no radio is connected — offers Give up, and giving it up takes it out of the queue,
so a reconnect does not send it; only while the radio is in the middle of transmitting it is
there nothing but Correct; **Give up** asks for a reason, which goes into the history), Correct
alone on a delivered one (delivered is the end: there is nothing left to do with the message
itself), Correct on one by phone, courier or verbal (nothing to mark; if it needs following
up, open a point on it), Reply and Correct on an incoming one, Correct on a note; a
send-to-all row opens into its recipients, each a row of its own, with "Retry all given up"
when any is. One row is open at a time; clicking it again, opening another or Esc closes it.
Nothing appears when you only point at a row. Correct turns the row's text into one box you
edit and save (the `ØVELSE ` of a drill's radio message stays fixed in front of it); the row
then shows the corrected text with a small "corrected" chip after the time, and its history
lists the original and every correction — the original entry is never changed, a correction
is a new entry. **Open point** on any open row (a note, an incoming or an outgoing message, a
send-to-all row) makes a *point* (da: *punkt*): something to follow up on, with a title
prefilled from the row's text that you keep or change; the line then carries a small ◆ after
the time, the open row says what the point is and since when, and its button reads **Close
point** — a reason is required — and after that **Reopen point** (the glyph turns hollow once
closed). `P` on a focused row does the same. When you have scrolled down and new rows arrive,
a chip "N new" at the top of the list brings you back. At the side: the points (the staff's
to-do list: every open point with its age and the line it came from, oldest first, Close on
the row, Show closed for the handled ones with their reasons), **Undelivered messages** (da:
*Ikke leverede beskeder*: every radio message not yet on its recipient's radio — pending,
sent without a receipt, or given up — per recipient, oldest first, so the one that has waited
longest is on top; a delivered message leaves the card; while the send queue is paused for
lack of a radio, one line under the title says how many of them wait in it and that a message
can be given up by hand from its row) and when each radio was last heard from; click a point
or an undelivered message to jump to its row. **Sending** goes through the box: the MeshCore
tab hands the message to the box, which writes it, queues it and transmits it; every laptop and
iPad at the table sees the row and its slots fill within a second. **When the box's radio is
not connected** the message waits in the box's queue — the queue page says "Paused" — and can be
given up by hand meanwhile. **When the box itself is away** the MeshCore tab is disabled with
one line saying so: records, points and notes keep working on this device and are sent when
the box is back; nothing has to be reloaded.

**How points and radios relate.** There is one open operation — the journal of the night — and
the things going on inside it are *points*: water in no. 4, a tree on Søndergade. A radio (any
contact) is **assigned** to a point — **Assign** on the point in the Points card, in the open
row the point was made from, or on the handover page; the people on the point show as chips
with a ✕ that **releases** them — and a contact can be on several points at once. From then on
every message is tagged with its point by a rule, never by a guess: a message that comes in
from an assigned radio carries the points its sender is on at that moment (the box tags it as
it arrives); a message you send, or a note you write, carries the point chosen in the compose
card's **Point** select, which defaults to the point you last used and, for a reply, to the
incoming message's point; a message from a radio that is on no point is simply untagged, which
is normal. A tag is never changed afterwards — a wrong one is corrected with Correct, or with a
new note. **Show only** on a point in the Points card turns it into a filter: the journal shows
what is tagged with it, the line it was opened from and its history, the Undelivered card and
the handover's lists follow, the chip in the top bar says which point and its ✕ (or **All**, or
Esc) shows everything again. The register's table has an **Assigned to** column, and the
board shows who is on each open point, a quiet radio marked. A new operation cannot be opened
while one is open: close the current one first.

**Before a drill, open it once while online.** The installed app keeps a copy of itself and
opens without network, but a new version is only fetched while the laptop is online. Open
BCentral a day before the drill, wait for the chip "Update waiting" in the top bar if there is
one, click it and **Reload**, and check under **Settings → About** that the version is the
expected one. From then on the laptop can be offline.

**Updates never happen on their own.** When a new version is published the running app shows
an update chip in the top bar with a Reload button behind it; until it is clicked the app
stays exactly as it is, so nothing changes in the middle of an incident. The journal is kept
in the browser on the laptop and survives updates, restarts and being offline; export it (the
incident in the top bar → **Export journal**) after every incident anyway.

**Updating the box.** The box updates itself too, and also only when someone asks. An admin opens
**Settings → Box → Updates**: the page says which version the box runs and lists the versions that
have been published, newest first (test versions only when **Show test releases** is ticked). Press
**Install** on one and confirm. The box needs its internet connection for this: it downloads the
version, checks that it really comes from BCentral's own release, and restarts into it. **The box,
its radio and the staff wifi are away for some minutes**; every laptop and iPad keeps journaling on
its own copy and reconnects by itself. Nothing is lost: the journal, the devices, the certificate
and the settings stay where they are. If the new version does not start properly the box goes back
to the one it had, by itself, and the page says so. Do it between operations — while an operation
is open the page asks you to type *Indsatsen er åben — opdatér alligevel* first, so that nobody
restarts the box in the middle of a night by a slip of the finger. A version marked *cannot be
installed* says why; usually it is older than the data the box now holds.

**The box keeps the journal.** Every device at the table shows the same journal: what you
record is sent to the box at once and what the others record arrives live. The browser holds a
local copy in its own storage so journaling works without the box; the storage chip in the top
bar warns only when the browser has not promised to keep that copy ("this browser may clear its
local copy; the box keeps the journal"). **Export** (the incident in the top bar → **Export
journal**) writes the journal as one JSON file, and **Print the journal** (→ **Print journal**)
as a routine, say every hour: the print view prints only what is new since the last print.

**Every line is signed.** Each entry this device writes carries a signature by its device key
(the key the device was let in with), and the box refuses a line whose signature does not match
the device it names — so the journal can be shown afterwards to be the work of the devices at the
table and nothing else. The export file carries the signatures and the devices' keys: anyone with
the hub program can check it (`bcentral verify <export.json>`), and the box status page has
**Verify journal** for the box's own copy (the box keeps its last result and the page shows it
with its time; the button checks again). Nothing to do at the table. A device whose browser lost
its storage joins again with a code: to keep its identity and its lines, whoever lets it in picks
it under **For this device** on **Let someone in**; with a code for "a new device" it comes in as
a new device, and its old lines stay under the old name.

**Away from the table.** The laptop taken home keeps running the app installed from the box and
reaches the internet hub instead (the chip says "via internet hub"): the journal syncs, records,
points and notes work, but the radio is on the box, so the MeshCore tab is disabled with that
reason. **Planning mode is just the app on the internet hub**: the register prepared there —
the association's radios and contacts, long before anything happens — flows to the box through
the hubs' own sync when the box has an uplink (P4-12). A fresh tab opened directly on
https://hub.bcentral.dk is a new device and needs a code like any other.

**Rehearse in a drill.** When creating an operation, tick **This is a drill**. The whole top
bar then turns lavender with an ØVELSE chip next to the operation while that drill is
selected, every message goes out as `ØVELSE …` so nobody on a phone mistakes it for the
real thing, drills read "DRILL: …" in the switcher, and an export
made while a drill is selected holds the drills only (the file is named `…-drill.json`); an
export made while a real operation is selected holds the real journal only. The choice is
final: a drill cannot become a real operation, nor the other way round; and a drill is an
operation like any other, so the real one is closed while it runs. The register and "last
heard from" are shared, because a radio heard in a drill is a radio that works.

**The register is a contact list.** The register is the association's and lives on the hubs:
a new iPad at the table has every radio and contact seconds after it is let in, an edit here is
on every other screen within a second, and when two devices edit the same contact the newer
edit wins and the other is told ("updated on another device"). A contact is a person the staff
talk to; some have a radio, some are reached by phone, courier or in person. Under **Register**: a search field
(label, person, street, role, phone, notes), a filter — All, Has radio, No radio — the count,
and the buttons Import CSV, Export CSV, Print, Add several ad hoc radios and Add contact
above a table of every contact — label, person, street, role, phone, the radio (its key's
first characters, or a dash) and when they were last heard from (a phone call counts). Add
and Edit open in a card at the right of the table (under the toolbar on a narrow window):
Label, Person, Street, Role, Phone, Notes and a **Radio** section with the public key (typed,
pasted or picked from the radio's contact list) and the origin, which is set only once there
is a key; leave the key empty for someone without a radio, and paste it later when they get
one. The radio column also says **on the radio** when the box's companion currently holds the
contact. Only a contact with a radio is offered on the MeshCore tab, on Send to all and for a
status request; the New record tab offers every contact, so a call from someone without a
radio is recorded against them. Saved, created and imported show as a small confirmation at
the bottom left.

**Load the resident list.** Under **Register → Import CSV**, pick the association's list as a
CSV file (saved from Excel with `;` or `,`): columns `label` (required), `person`, `street`,
`role`, `phone`, `origin` (`issued`, `adhoc` or `private`; only with a `publicKey`, `issued`
when empty), `publicKey` and `notes`, in any order. The screen shows every row and every
error before anything is written — "n with radio, m without" — and a file with an error
(an `origin` on a row without a key is one) is fixed in Excel and picked again. A row without
a key is simply a contact without a radio. **Export CSV** writes the register back out as a
file Excel opens as it is, and the print button prints the list (label, person, street, role,
phone, radio) for the box.

**Send to all.** Under **Send to all**: a card to compose one text for many — the recipients
as a checklist grouped by street (a street's own box takes the whole street; All and None
take the register), the text with its byte counter, Send — above the queue, a table with one
row per recipient: the radio, the text, the state, the attempt and the earliest time it can
go out. The queue's title carries the counts, what the queue is doing (the next
transmission's countdown, who is being sent to, or "Paused: no radio") and the time to
drain. Once a batch is queued the compose card folds away and the queue takes the screen;
**New message to many** in the queue's title opens it again. A given-up row has Retry; the
title has Retry all.

**When the radio drops out.** The radio sits in the box's USB port, and the box reconnects it
by itself. The radio chip in the top bar says what the box reports ("radio unplugged", "the
radio did not answer"), and the **Radio** page (from the chip or Settings → Radio) shows the
box's radio: its state, how long since it last heard anything, its name and firmware, how many
of the register's radios it holds, and its contact table. There is nothing to connect from a
browser any more.

**Hand over to the next operator.** The operator taking over opens **Handover** (next to
Journal), types their name in the slim card on top and presses **Take over**: the journal
gets one note `handover: ‹old› → ‹new›` and every entry from then on carries the new name.
The same card shows the incident and how long it has been open, the clock-confirm box, the
radio's state and **Print handover**; under it five cards, each with its count in the
title, oldest first: open points first and across the width (the to-do list: title, age, the
line it was opened from, and on the open row who is on the point with Assign and ✕, **Send
status request** to every radio on it as one batch tagged with the point, and Close with a
reason), then undelivered messages
(still waiting on the radio: pending, or sent without a receipt — plain rows that open on
their history), given-up messages with two decisions on the row (retry; send by courier,
which opens *New record* between the card and the lists with the text prefilled — adding it
writes the courier record with a point on it, so the follow-up is on the to-do list, and
records the reason on the radio message, which then leaves this list and the journal's
*Undelivered messages* (P5-03; its status is still given up); the third decision is to leave it), unanswered incoming messages with Reply (*MeshCore* or *New
record* opens between the card and the lists, as on the journal), and quiet radios (not heard
from within the blind time) with **Send status request**, which sends `Meld status`.
**Print handover** puts the five lists on paper with the time and both names, and **Print
journal** ends with a block of the points: the open ones, then the closed ones with their
reasons, each with the line it was opened from.

**The board on the projector.** Under **Settings → Board**, **Open the board** (or
`#/board` by hand) turns a browser into the screen everyone looks up at: the incident, the
box's clock, the radio and uplink chips, who is on duty and a live chip across the top; three
columns — open points (title, age, where it came from, who is on it as chips with a quiet radio
marked; a point closed in the last ten minutes
stays struck through, then goes), undelivered messages (recipient, text, waiting or given up,
age; a send-to-all in progress is one row with "12/25 delivered"), the latest twelve journal
lines with their status slots — and the quiet radios as chips along the bottom. Everything is
large (28 px base; **Open the board, extra large** or `?size=xl` for a big room), light, nothing
to click, and live: every change arrives over the box's stream within a second, and when the
box has been silent for 30 s a yellow band across the top says so (red when the box cannot be
reached). The projector's browser is let in with a code like any device and asked for the
staff password once; `F` or the small button toggles full screen; the pointer hides after
three seconds. The clock is the box's, not the projector PC's: a yellow chip says so when the
box's time has not been read yet. Whatever the staff think goes on the whiteboard; the board
shows what the journal knows.

**Settings are cards, one per topic.** Operator, Clock, Radio (the box's radio state, the Radio
page, and after how many quiet minutes a radio is listed as quiet), Hub (which hub you are
connected to, the hubs in priority order, this device as the hub let it in, "additional hubs"
for the odd case — below the announced list, never above it — and **Log out**), Box (on a box:
the way to its status page and, for an admin, to Settings → Box), Board (the projector view at
its two sizes), Text & contrast, Language and About (the version, the device id, the storage,
the style guide). A card with typed values has its own **Save**; a switch applies at once.

**Setting up a box.** A freshly flashed box comes up as the wifi *BCentral-setup* (passphrase on
the admin card). Join it on an iPad, open http://192.168.4.1, and the app is the setup wizard
(P4-10, P4-18) — five steps: press the button on the box — the screen says "the button was
pressed" the moment the box sees it, and the setup password's field opens with it; type the
setup password from the admin card; the association's name and the box's short name (its address
becomes `https://<name>.box.bcentral.dk`; the name is checked by the internet hub at pairing, so
use the one the pairing code was minted for); the staff wifi's name and a generated passphrase;
the uplink (none, the house's wifi picked from the networks the box can see, a cable, a phone's
tethering, an LTE modem with its APN); the staff and admin passwords, both generated, the pairing
code `box-add.sh` printed (or none, to pair later), the certificate's DNS token, and the backup
key (P5-12, made in the browser: the box gets its public half only). **Print the two cards** when
the secrets are on the screen — the kit card for the kit, the admin card for a sealed envelope
kept apart from it: they are shown once. Apply shows what the box
agent did item by item (and, with a pairing code, how long it has waited for the uplink before
pairing — at most 90 s), then the done screen: reconnect to the staff wifi, and open the box's
address once the certificate is there — the screen says whether it is issued, waiting for the
uplink or still being fetched, and what to do if it does not come. **The wizard enrols no
device**: a browser on `http://192.168.4.1` has no key store, so the done screen's three steps
are the first device's — open `https://<name>.box.bcentral.dk` on any device on the staff wifi,
choose "Enrol this device with the admin password" on the first screen (the admin bootstrap, also
the way back in when every enrolled device is gone) and type the admin password from the admin card;
that device is the association's first and an admin; then let the rest in with codes.

**Settings → Box** (an admin device on an operational box): the same sections as cards with the
values the box holds — association (the box name is fixed once operational), staff wifi with a
new passphrase on demand, uplink, certificate (days left, the last renewal, a new token, and
**Renew now**, which has the box run its renewal at once; the rows follow the box's status when
it is done, a minute or more later), time zone and SSH with one pasted public key — each with its
own **Apply** that shows the agent's per-item result; the devices (name, role, who let it in,
which hub, last seen; **Revoke**) with
**Change the staff password** / **Change the admin password** (generated, shown once; applying
logs that role out); the peers with pairing and **Sync now**; **Reboot**; and the **factory
reset**, which needs the two typed words *and* a press on the box's button within ten minutes.
**Box status** (*Boksens tilstand*, first under Settings → Box, also where the Uplink chip's
popover leads) shows everything the box agent reports, grouped — network with every interface
and the wifi clients, power with a 24-hour battery sparkline, time, storage, system, radio,
certificate, peers — each value with its unit and each block with its time of measurement; a
block the box has no hardware for says *not fitted*. **Copy** on a block puts it on the clipboard
as text for a support message, **Download status** saves the raw JSON, **Test internet** reaches
the internet hub. On a box the top bar gets an **Uplink** chip (grey while up or when none is
configured, yellow when the configured uplink is down) and a certificate chip that appears only
when the certificate has under 14 days left (yellow) or is expired or missing (red).

**The box's certificate, and the one rule it adds.** The box serves `https://<name>` with a real
certificate, so no laptop or iPad needs anything installed — and the box fetches and renews that
certificate itself, whenever it has an uplink (the house's wifi, a cable, a phone's tethering;
the private key never leaves the box). A certificate lasts 90 days and is renewed when 30 are
left, so **the box must have been online within the last 60 days**; the kit card says so, and
it is a line on the drill checklist (`docs/drill-checklist.md`). The certificate chip in the top
bar stays hidden while all is well, turns yellow under 14 days left, and red when the certificate
is expired or missing. **If it expires, browsers refuse the box**: `https://<name>` shows a
certificate warning and the app will not open from the box. Nothing on a laptop can fix that.
Give the box an uplink; within a few minutes of the uplink coming up it fetches a new
certificate (the status page says "renewing" and then the days left), and the chip goes grey.
Meanwhile https://hub.bcentral.dk works for the journal — notes, records, points — but the radio
is on the box. Settings → Box → Certificate shows the days left, the provider, the last renewal
and its result; with the *manual* provider (an association without deSEC or Cloudflare) the card
shows the TXT record the admin has to create at the DNS provider, and the box waits for it for up
to a day.

**A box is lost.** A stolen or lost box holds the journal of its operations — that is stated to
the association, not hidden — and it must stop being one of the association's hubs:

1. On the admin workstation, `deploy/box-remove.sh <name>` (deploy/README.md): it deletes the
   box's DNS token and its records, revokes the box on the internet hub (its sessions die, nothing
   it signs is accepted from that moment, it is no longer a peer) and asks the certificate
   authority to revoke the box's certificate. The authority may refuse the last step; then the
   remaining exposure is the certificate's lifetime, at most 90 days, and the script says so.
2. From the remaining box's portal (Settings → Box): **Change the staff password**, **Change the
   admin password**, and a **new wifi passphrase**; print the cards again (each is dated). Every device logs in
   again with the new password.
3. Pair the remaining boxes with the internet hub again (`box-add.sh` prints a fresh code), so the
   association's hubs know each other without the lost one.
4. Tell the association what the box held.

**Readable from a metre away, operable from the keyboard.** The text is 16 px by default;
under **Settings → Text & contrast** choose *Large* or *Largest*, and **High contrast** for black on
white with no greys. Both apply at once and are kept. Press **?** (or the ? button in the top
bar) for the keyboard shortcuts: `A` opens *New record* with the cursor in the text, `N` opens
*MeshCore* with the cursor in the message, `R` reply to the current incoming row (the tab
follows the message's transport), `P` the point action of the current row (open one, close
it, reopen it), `J` / `K` move down and up the journal, `Enter` or `Space`
opens or closes the current row (its history and its buttons), `Ctrl+Enter` sends or records
the form you are in, `Esc` cancels (a row form, then the open row), and `G` then `J` / `R` /
`H` / `S` goes to Journal / Register / Handover / Settings.
Nothing fires while you are typing in a field, except `Ctrl+Enter` and `Esc`.

**Opening it without the shortcut.** The same address in the browser works too, as the same
device, as long as it is the same browser profile on the same laptop. A different browser,
profile or laptop is a different device and needs a code once; the journal it shows is the
same, because the box has it.

## For developers

Requires Node 20.11 or later and a Chromium browser (Chrome, Edge) for the screenshots.

```
npm ci
npm run dev        # dev server at / (no service worker, no update check)
VITE_HUB_URL=http://localhost:8080 npm run dev   # with a hub: its API proxied onto the dev origin
npm run build      # production build in dist/ at base / (precached by the service worker)
npm run preview    # serve dist/ locally to test install and offline
npm run check      # svelte-check
npm run lint       # eslint over app/ and ../e2e/, including the no-Promise.all / no-new-Promise rules
npm run format     # prettier --write over app/ (not this file) and ../e2e/
npm run format:check  # the same, read-only, as CI runs it
npm run test       # vitest
npm run screenshots  # every screen as PNG (and the print pages as A4 PDF) into ../docs/screens/
```

`npm run screenshots` builds, serves `dist/` and drives it with playwright-core, which uses
Playwright's own Chromium when one is installed (`npx playwright install chromium`), else
the Edge or Chrome on the machine. The set is committed for review; it is not part of
`npm run test`. No hub serves the preview, so the captures show an enrolled device with the
box away (and, first, the enrol card of a fresh browser); the box portal's captures mock the
box's hub on the preview's origin with Playwright's request routing (P4-10).

**With a hub.** `VITE_HUB_URL` makes the dev server proxy the API prefixes (`/auth`, `/sync`,
`/events`, `/radio`, …) to that hub, so the app talks to it on its own origin and the session
cookie, the login signature and the event stream behave as in production; start the hub with
`BCENTRAL_PUBLIC_URL` set to the dev server's origin (`http://localhost:5173`), because that is
what the devices sign. `hub/dev/docker-compose.yml` runs a box-role hub with the fake companion
on `http://localhost:8080`, serving the built app itself (its header has the four commands;
`E2E_KEEP=1 npm run e2e` at the root leaves the whole two-hub stack up instead). A device key belongs to the origin
the app was loaded from (IndexedDB), so the dev origin and the hub's own origin are two devices.

CI: `.github/workflows/app.yml` runs `check`, `lint`, `format:check` and `test` on every push to
`main` or a `task/` branch and every pull request; on `main` and pull requests also `build` and
`screenshots`, with the set kept as an artefact (P4-20, P5-07). Nothing is deployed from
there: the hub image serves the app (`hub/Dockerfile`), and the GitHub Pages copy of phases 0–3 is
retired — a hub client without a hub had nothing to talk to. Vite's `base` is `/` everywhere, as the
hub serves it: the build, `npm run preview` and the screenshots (`vite.config.ts`, P5-03).

## Layout

| Path | Holds |
| --- | --- |
| `src/i18n/` | `en.json` (reference), `da.json`, and `t()` in `index.svelte.ts`; a key with `{n}` has the plural forms `<key>.one` (n is 1) and `<key>.other` (P5-21) |
| `src/lib/settings.svelte.ts` | operator name, the device id the hub minted at enrolment with the origin it belongs to and the device's name (P4-06), the additional hubs, the quiet-radio minutes, the text size and high contrast (P1-09) |
| `src/lib/deviceKey.ts` | the device key (P4-06, `docs/security.md`): the one place that touches it — an ECDSA P-256 pair generated with WebCrypto, the private key non-extractable, the `CryptoKey` objects kept in the store's `meta`; the public JWK for enrolment, the login signature (`r||s` base64url) over `nonce|origin|unixTime` |
| `src/lib/jcs.ts` | RFC 8785, the JSON Canonicalization Scheme (P4-16): the one serialisation the app and the hub agree on — members sorted by UTF-16 code units, `JSON.stringify`'s primitives; the RFC's vectors in `contract/examples/jcs/` are its test |
| `src/lib/canonical.ts` | the newest-wins rule with its tiebreak over the canonical form (`contract/sync-protocol.md`), for the store's merge of incidents and register entries |
| `src/lib/entrySignature.ts` | signed entries (P4-16): the message a signature covers (the entry without `signature`, canonical), signing with the device key, verifying against a device's JWK or its ring of current and previous keys |
| `src/lib/enrolCode.ts` | the enrol card's rules (P4-06): six boxes, a paste that fills them, the code they hold, the device name from the browser and the system, the home-screen hint for Safari on iPad |
| `src/lib/invitation.ts` | the invitation popover's countdown and the spaced code |
| `src/lib/boxConfig.ts` | the box configuration's rules (P4-10): the contract's patterns verbatim and the agent's stricter SSID / passphrase rule (no `" # \ ;`, no edge spaces), the defaults (the SSID from the box name, the short name from the association's initials, the box address), the drafts the forms bind to and the `BoxConfig` they become |
| `src/lib/wizard.svelte.ts` | the setup wizard's state machine (P4-10): the five steps, their faults, the generated secrets, the apply — enrol by setup session, PUT /box/config, POST /box/apply, the pairing once the uplink is up — and the watch for the uplink, the certificate and the mode switch |
| `src/lib/boxStatus.ts` | the box status as the staff read it (P4-10): eight blocks with units and times from the contract's `BoxStatus`, "not fitted" for a missing block, copy as text, the uplink and certificate chips' rules, the certificate's state after the wizard, the power samples and the 24-hour sparkline's path |
| `src/lib/cards.svelte.ts` | the two printed cards (P5-12, in place of P4-10's kit label): the kit card's and the admin card's lines and sentences, the staff wifi's QR text, and the session store the wizard fills with the secrets it shows once |
| `src/lib/backupKey.ts` | the association's backup key (P5-12): an `age` X25519 key pair made in the browser with typage (`age-encryption`, its pure-JavaScript X25519 forced so it runs on the setup wifi's plain HTTP), the recipient for the box's configuration, the identity for the admin card, and the identity encrypted to the agent's one-time recipient for a takeover |
| `src/lib/qr.ts` | a QR code as an SVG path (`qrcode-generator`), for the two cards |
| `src/lib/board.ts` | the board's rules (P4-13), pure over what the screens already derive: the size from the URL (`?size=l\|xl`), which incident the board shows (the selected one, else the newest open), the open points with the ones closed in the last ten minutes struck through, the undelivered messages with a running send-to-all as one row and its progress, the last twelve rows, the operator on duty off the latest handover note, the staleness rule (30 s without a word from the stream) and the box's time off a `Date` header |
| `src/lib/generate.ts` | the generated secrets (P4-10): four plain ASCII words and a digit, fit for the wifi passphrase and the passwords |
| `src/sync/` | the hub client (P4-06): `hubClient.ts` (fetch with the cookie, the CSRF header, the 10 s timeout, the two errors — the hub answered 4xx, the hub did not answer), `hubs.ts` (the hub list in priority order and the failover rule's numbers), `watermarks.ts` (per hub: the deviceSeq per device, the `since` cursors, the last event id, in `meta`), `auth.svelte.ts` (the login gate's state: enrol by code, challenge-response login, the password once per hub, a fallback hub that does not know the device), `syncClient.svelte.ts` (one round — summary, register, incidents and (P4-16) the devices first, entries per device — this device's own too when the hub holds more than a wiped store does —, the push, the stream (a `device` event lands in the device list too) — the backoff, the failover to the next hub after 3 failures in 30 s, the probe of the higher hubs every 30 s, the heartbeat watchdog, `revision()` the screens reload on), `radio.svelte.ts` (the hub's `RadioState` and the actions: send, send-all, retry, cancel, give up, contacts; why the radio cannot be asked), `radioTypes.ts` (the contract's radio shapes), `box.svelte.ts` and `boxTypes.ts` (P4-10: the box portal — the `BoxStatus` read from `/box/status` and kept live by the `box` event, the configuration, the apply, reboot and factory reset, the devices and the password changes, the peers and the pairing; every refusal a `BoxActionError` with the hub's code), `hubTime.svelte.ts` (P4-13: the box's time for the board's clock — this PC's clock plus the offset off the `Date` header of `/auth/me`), `index.ts` (the app's instances, the courier resend that asks the hub to write the reason, `boxErrorText`, the start) |
| `src/lib/appearance.ts` | puts the text size and the contrast mode on the root element as the attributes `styles/tokens.css` keys on (P1-09), and `data-drill` while a drill is current, which the top bar's tint keys on (P2-02) |
| `src/styles/` | the design language (`docs/design.md`, P2-01): `tokens.css` (every colour, size, space, radius, shadow and scrim token, the two font stacks, the three font-size roots 16 / 18 / 21 px, the high-contrast overrides, and the three transition aliases the print pages still use), `base.css` (the bundled Inter `@font-face`, resets, the page width and gutter, headings, links, `code`, the focus ring, the print base), `components.css` (`.btn*` with `.btn-link` and `.btn-compact`, `.field` with `.field-grow`, `.field-line` and `.field-mono`, `.form-actions` and `.toolbar`, `.chip*`, `.slots` with `.slot` and the sticky `.rows-head` / `.slots-head` (the status column and its header, P3-03), `.card`, `.tabs`, `.table` with `.table-box`, `.label`, `.num` and `.pick`, `.dl`, `.rows` — a subgrid so the columns line up down the list, the status column on a fixed width (`--slot-w`), with `.rows-3` / `.rows-2` / `.rows-log`, the `.row-line` every row's cells sit on and the `.row-area` an open row shows under it (P3-04), the `.row-*` cells and lines with `.row-point` (the point glyph after the time) and `.row-point-line` (P3-05), `.row-button`, `.rows-box` and `.rows-top`, P2-03 — `.popover` with `.popover-host` and the modal `.popover-dialog`, `.toast`, `.msg*`, `.empty`, `.icon`, the `.shell*` rules of the top bar with its drill tint, P2-02, the `.doc*` document of the print pages, the `.board*` rules of the projector view with its one band (P4-13) and, at the end, the paper rules — status words instead of chips, no edges or tints, P2-05); `src/app.css` only imports them |
| `src/assets/fonts/` | `InterVariable.woff2` with its SIL OFL 1.1 licence; precached by the service worker, so no font request leaves the page |
| `src/lib/icons.ts` | the sixteen stroke icons as path data on a 20 px grid; `components/Icon.svelte` draws one (`aria-hidden` unless given a label) |
| `src/lib/colourLiterals.ts` | finds `#hex`, `rgb(` and `hsl(` outside `styles/tokens.css`; its test fails on any (on at zero since P2-05) |
| `src/lib/shortcuts.ts` | the keyboard shortcuts as one pure rule (key in, action out; nothing in a text field but Ctrl+Enter and Esc; the G chords), and the documented set the `?` overlay lists; `shortcutDispatch.ts` the window listener and the handler registry the screens register on; `shortcutHelp.svelte.ts` whether the overlay is open |
| `src/lib/journalRows.ts` | the journal rows' rules (P2-03): the chip look (tint and dot) of every status and strip state, the batch counters as chips, a message row's direction glyph |
| `src/lib/statusSlots.ts` | the status column's rule (P3-03; two slots since P4-00): a radio message's two slots — sent · delivered — each a shape (hollow, filled, clock, cross) and a tint from the message's strip, with the time and the reason for the tooltip; a batch's count per slot; a message by phone, courier or verbal has no slots (P3-07). `components/SlotSymbol.svelte` draws a shape, `StatusSlots.svelte` a row's column (with "✕ n" under a batch's counts when not zero), `StatusColumnHead.svelte` the labels over it |
| `src/lib/boxGuards.svelte.ts` | P5-03: what stands before two box actions — the factory reset's export within ten minutes (kept in memory) or the phrase "uden eksport", and the second press "Renew now" wants with more than 60 days left |
| `src/lib/queueEstimate.ts` | P5-03: the queue page's times — the hub's per-message `earliestAt` when it serves one, else counted from `gapSeconds` |
| `src/lib/composePrefill.ts` | which of the journal's two compose tabs an action opens and with what (P3-01): Reply on a mesh incoming → MeshCore with the sender; Reply on one by phone, courier or verbal → New record as an outgoing message on the same transport; "send by courier" on a given-up message → New record as a courier message with the original's text, the original to get the reason on Record |
| `src/lib/rowOpen.ts` | which row of a row list is open (P3-04), one at a time: a click toggles, opening another closes the first, Esc closes; a send-to-all row holds its recipients, which open inside it; a jump to an entry opens the row that shows it; and the click rule — a link inside the line or a click that ends a text selection does not toggle |
| `src/lib/rowActions.ts` | the action set of an open row per kind (P3-04): Retry or Send, Give up (a pending or sent radio message, with a reason), Correct on a radio message — Give up and Correct while it waits in a queue, Correct alone while the radio is transmitting it (P3-08) and once it is delivered (final, text protocol v2); Correct alone on a message by phone, courier or verbal (P3-07: no chain, nothing to mark); Reply, Correct on an incoming message; Correct on a note; "Retry all given up" on a send-to-all row; nothing on the incident's own status rows; and the row's one point action from its point's state (P3-05): Open point, Close point, Reopen point |
| `src/lib/sendState.ts` | where a radio message is on its way out (P3-08), as one pure rule over the hub's queue state (P4-06): `transmitting` (the radio has the payload, the ack is awaited — the one state that hides Give up), `waiting` (in the hub's queue, paused or not, or handed to its outbox but not yet on the air), or null; and the status column's words for it |
| `src/lib/pointTitle.ts` | the title the Open point form opens with (P3-05): the origin's text on one line, cut to 80 characters at a word boundary |
| `src/lib/correctionForm.ts` | the correction form's rules (P3-02): the box opens with the entry's current text (the latest correction's when it has one) and targets the original entry; Save is off while the text is unchanged or empty; a drill's `ØVELSE ` is a fixed prefix the stored text keeps |
| `src/lib/queueRows.ts` | the send-to-all queue's rules (P2-04): the counts in the card title as the batch row's counter chips, a row's state chip (warn while the queue or the outbox holds the message) with the status column's symbol in it (P3-03) |
| `src/lib/recipientGroups.ts` | the recipient picker's street grouping (P2-04): the register as groups, one per street in the collator's order, the entries without a street last; whether a group is all, some or none chosen |
| `src/lib/registerFilter.ts` | the register's search (P2-04): an exact, case-folded substring of the label, person, street, role, phone or notes; and the radio filter (P3-06: all, with a radio, without) |
| `src/lib/registerForm.ts` | the register form's rule (P3-06): what the drafts become when saved — the key and the origin together or not at all — and what is wrong with them |
| `src/lib/statusChips.ts` | the status cluster of the top bar (P2-02) as one pure rule: for each of sync ("Last synced": live, stale, not connected to the box, which hub, P4-06), radio (the hub's: connected, blind, disconnected, on the box, none to ask), clock, storage and update, whether the chip shows, its tint, its words and what its popover says and offers, from the stores' states (the storage chip warns only when the browser has not promised to keep its local copy, P4-00); `popover.svelte.ts` which popover is open (one at a time); `toast.svelte.ts` the one confirmation showing, four seconds |
| `src/lib/clock.svelte.ts` | clock trust for this session (`ntp` / `manual` / `unknown`) and `now()` |
| `src/lib/version.ts` | the running build's version, commit and build time, injected by `define` in `vite.config.ts`; `versionLabel()` for the top bar and settings |
| `src/lib/updates.svelte.ts` | the installed app's updates: the service worker waits for the operator's Reload (the update chip in the top bar, and Settings → About), "last checked", "Check now"; `main.ts` starts it with `registerSW` |
| `src/lib/currentIncident.svelte.ts` | which incident the app is working in (id only, kept in `localStorage`), a change listener, and the revision the switcher bumps when it closes or reopens the incident |
| `src/lib/router.svelte.ts` | hash routing: `#/journal` (also `#/`, no hash, and `#/send`, the old stand-in — there is no home page), `#/handover`, `#/queue`, `#/register`, `#/register/print`, `#/radio`, `#/settings`, `#/print`, `#/styleguide` (not in the navigation; linked from Settings → About), `#/portal` (the setup wizard, P4-10; the only screen in setup mode), `#/box` (Settings → Box), `#/box/status` (the box status page), `#/box/cards` (the two printable cards), `#/board` (the projector view, P4-13; the one route with a query, `#/board?size=xl`) |
| `src/lib/elapsed.ts` | "12 s" / "3 min" / "1 h 5 min" for the top bar |
| `src/lib/persistence.svelte.ts` | `navigator.storage.persist()` on start and the usage estimate (P1-04): a refusal is the warning in the storage chip in the top bar — this browser may clear its local copy; the box keeps the journal (P4-00) |
| `src/lib/journalText.ts` | the words of a journal row (strip, batch counters, history line, times), shared by the timeline and the print view |
| `src/lib/storage.ts` | the only place that touches `localStorage` |
| `src/store/` | the journal in IndexedDB (`idb`): `journalStore.ts` is the one write path per object kind, validated with `ajv` against `contract/journal.schema.json` (`schema.ts`), every entry signed with the device key before it is stored and the hub's device list kept in `meta` for the export's `devices` (P4-16); `status.ts` derives a radio message's status (sent → delivered, final, or given up — text protocol v2; null for a message by phone, courier or verbal, which has no chain, P3-07); `dedupeKey.ts` hashes an incoming message; `register.ts` is the register's rules (key validation, which contacts have a radio — P3-06: a `publicKey` and with it an `origin`, or neither — ad hoc labels, the edit and its journal note); `outgoing.ts` the text as it goes on the air (as typed, `ØVELSE ` in front in a drill) and the 160-byte rule, composing a radio `message_out` (one, or one per recipient for send-to-all; with `refersTo` when it answers an incoming message; only to a contact with a radio) or a message by phone, courier or verbal as a plain record (P3-07: the text as typed, no prefix, no status), the operator's given-up by hand on a radio message (the one manual status; refused once delivered), and the refusal of any status change on a message without a chain; `incidents.ts` open / closed and the two status changes that move it, and whether an incident is a drill (P1-05: `drill: true`, fixed at creation; `outgoing.ts` puts `ØVELSE ` in front of every text of a drill, the export can be scoped to drills or real incidents and the drill file is named `-drill`); `drillMode.svelte.ts` follows the current incident so the band on every screen and the window title say ØVELSE while a drill is selected; `manual.ts` the entries the operator types in (note, correction, non-mesh incoming message) and `record.ts` the New record tab's one path over them and over `composeMessage` (P3-01: a note, an incoming or an outgoing message by phone, courier or verbal; the radio refused on both); `journalView.ts` what the journal screen shows, derived from an incident's entries (the timeline newest first: one row per slip with the status strip on an outgoing message, its transitions folded into a history, the messages of one send-to-all as one row with counters; the undelivered messages per recipient, oldest first — pending, sent, given up; last heard from; `currentText`, the one place every screen reads an entry's text from — its latest correction's when it was corrected, P3-02; the points with their origin and state — open until a `closed` refers to them, open again after `reopened` — P3-05, never rows); `points.ts` the three point writes (P3-05: open from an entry with a title, one per origin; close with a reason, which releases the contacts assigned to it, P5-03; reopen); `export.ts` writes the export file; `printView.ts` the print view's rows (the timeline's folding, oldest first, "since last print" by what changed in a row) and its points block (P3-05); `handoverView.ts` the handover screen's five lists (P1-08: undelivered — pending or sent — given up, unanswered incoming, quiet radios — contacts with a radio only — each oldest first, derived from the entries and the register; the open points first since P3-05; nothing in an incoming text is read) and `handover.ts` its writes (the handover note, the status request `Meld status` to a contact with a radio, "send by courier" on a given-up radio message — the copy a plain record on the transport and with the text the New record form holds, a point opened on it titled from the text (P3-07), the reason recorded on the original as a given-up by hand, which it stays; `handoff.ts` (P5-03) holds the reasons that take it off the undelivered lists); `registerCsv.ts` the register as a CSV file (P1-06: the import's parsing and rules, every fault an error naming the line, the export with `;`, BOM and CRLF; since P3-06 a `phone` column, `origin` read only with a `publicKey`, a row without a key a contact without a radio) and `registerImport.ts` its write (one transaction for every row and the note in the current incident); `index.ts` is the app's store |
| `src/test-support/` | fakes for tests: `localStorage`, a store on `fake-indexeddb`, the contract walkthrough, the register CSV fixtures (built as strings so the BOM and CRLF are exact), and (P4-06) hubs in memory — `fakeHub.ts`: the contract's routes the client uses, a fetch that dispatches by origin with a cookie jar, fake event streams, a mocked peer sync between two hubs — with `syncRig.ts` wiring a browser, a box and an internet hub for the sync tests |
| `src/components/` | the shell (P2-02): `TopBar.svelte` (the one 56 px bar: wordmark with the version in its tooltip, the incident, the status cluster, the navigation, the operator chip, the compact language select, the ? button), `IncidentSwitcher.svelte` (the incident chip with its open duration and the ØVELSE chip beside it in a drill, and the popover that picks, creates — with the "This is a drill" checkbox and drills under their own heading — closes or reopens, exports and prints), `StatusChips.svelte` (sync, radio, clock, storage, update, each a chip that opens its popover; the clock popover carries the confirm checkbox; the sync and radio chips read the hub, P4-06), `EnrolCard.svelte` and `LoginCard.svelte` (the login gate, P4-06: the six boxes with paste and the device name; the staff password once per hub), `InvitationPopover.svelte` ("Let someone in" in the operator chip's popover: the code large with its countdown and "new code"), `Popover.svelte` (title, sentences, one action; Esc, a click outside or the chip closes it), `Toast.svelte` (the confirmation bottom left); the `?` overlay with the keyboard shortcuts as a popover-sized card, language select, and — on the components since P2-04 — the register form (`.field`s — label, person, street, role, phone, notes — and the Radio section with the key, Pick from radio beside it and the origin enabled once there is a key, P3-06), the ad hoc batch form (a table of label and key per row), the register CSV import (file, summary — n with radio, m without — errors, the preview as a table with a chip per row, commit), the contact picker (a small card with a table of the box's radio's contacts from `/radio/contacts`, Pick per row), the send-to-all compose form (the recipients as a checklist table grouped by street with a checkbox per street, All / None, the text with the byte counter on its meta line, Ctrl+Enter sends; Send posts `/radio/send-all`, P4-06), and the journal screen's parts (P2-03): `SetupCard.svelte` (first run: name, clock confirm, Start), `ManualEntryForm.svelte` (the New record tab, P3-01: a Type select — note, incoming message, outgoing message — with the other end and Via with phone, courier, verbal for the two message kinds, the text, Record; "Replying to" as an inline message when a reply by phone, courier or verbal was started from a row, Esc drops it; the courier copy of a given-up message with the original's text, which closes it on Record; Ctrl+Enter records), `ComposeForm.svelte` (the MeshCore tab: one line — recipient among the contacts with a radio (P3-06), the text that grows as it is typed, Send — transport mesh always, no Via; the byte counter on the meta line; "Replying to" when a reply to a mesh message was started from a row, Esc drops it, Ctrl+Enter sends; with no radio connected Send still works and the form says the message will wait in the queue, P3-08), `Row.svelte` (one row of a row list, P3-04: the cells on one button-like line that a click, Enter or Space opens — aria-expanded, aria-controls — with the area the list puts under it; a click on a link or one that ends a text selection does not toggle; nothing on hover), `RowHistory.svelte` (an open row's history: one 14 px line per transition with its time, detail and operator, then the versions of a corrected text, P3-02), `Timeline.svelte` (the row list newest first — time, who with the direction glyph, body, the status column of two symbol slots under its sticky header labels, no time in the list (P3-03) — every row a `Row`, one open at a time (lib/rowOpen.ts) showing its history, its reply links and exactly the actions of its kind as quiet buttons (lib/rowActions.ts), the Give up and Correct forms in place of the action row, a corrected entry reading its latest correction's text with a "corrected" chip after the time and its versions in the history (P3-02), batch rows with a count per slot opening into their recipients with "Retry all given up", the "N new" chip on the column header stuck to the top of the box, Reply on every incoming row with the answer linked both ways, and the point of a line — the glyph after the time, the point line and the Open / Close / Reopen point action with its forms in the open row, P3-05), `StatusSlots.svelte`, `StatusColumnHead.svelte` and `SlotSymbol.svelte` (the status column, P3-03), `PointsPanel.svelte` (the Points card, P3-05: a jump button per open point with its age and origin, Close with the reason in place, the closed ones behind Show closed), `UndeliveredPanel.svelte` (the Undelivered messages card, P4-00; a message sent another way leaves it, P5-03: the packed slots per item, oldest first, and the one help line while the send queue is paused for lack of a radio, P3-08) and `LastHeardPanel.svelte` (the side cards, the count in the title) |
| `src/pages/` | one file per screen; `JournalPage.svelte` is the screen the staff live on (`#/journal`, and where `#/` lands; the compose card with its two tabs — New record first and on load, MeshCore second, Reply routed to one of them by the incoming message's transport, P3-01 — above the row list, which takes the rest of the viewport and scrolls inside, the two side cards at 320 px stacking under 60 rem, the setup card on first run — every route but settings and the style guide lands here until a name is set), `HandoverPage.svelte` (`#/handover`) the shift handover (P2-04: a slim card — incident, operator change, clock confirm, radio state, Print — over the open points across the width (P3-05: title, age, origin, Close with a reason on the open row) and four row-list cards in a 2 × 2 grid that takes the viewport, each with its count in the title, the entry rows the journal's `Row` — click to open on the history and the actions, one open at a time, Esc closes (P3-04) — the outgoing lists with the journal's status column under its labels and the age after the time, P3-03: the undelivered ones plain rows, the given-up ones with Retry and Send by courier (P4-00); Reply and "send by courier" open the journal's tab the action belongs to between them, prefilled, P3-01; printed in place), `QueuePage.svelte` the send-to-all queue they watch drain (P2-04: the compose card over the queue card, whose title carries the counter chips, the phase and the time to drain; the table takes the rest of the viewport; the compose card folds away once a batch is queued; the queue is the hub's since P4-06, read off `/radio/state` and the `radio` event), `PrintPage.svelte` (`#/print`) the journal as a document for the browser's print dialog, the points as a block at its end (P3-05), `RegisterPage.svelte` the register (P2-04: a toolbar with the search field, the radio filter (P3-06), the count and the buttons over the table of contacts — phone and radio columns, a dash for a contact without one — in a scrolling box with a sticky header; add / edit in a card that slides in at the right from 60 rem, inline under the toolbar below that; the ad hoc batch and the CSV import as cards under the toolbar), `PrintRegisterPage.svelte` (`#/register/print`) the register as a printable contact list for the box, `RadioPage.svelte` (`#/radio`, reached from the radio chip and Settings → Radio: the hub's radio since P4-06 — the state card with the reason, the heard time, the blind time, the clock drift, the self info and the contact table's fill as the hub reports them, and the companion's contacts with the register entry each is bound to; no log, the hub has it), `SettingsPage.svelte` (P2-04: one column of cards — Operator, Clock, Radio, Hub, Text & contrast, Language, About — a Save per card with typed values, the switches at once; since P4-06 the Hub card is the hubs in priority order, the additional ones, this device and Log out), `PortalPage.svelte` (`#/portal`, P4-10: the setup wizard a box in setup mode serves — the five steps on one card with the step chips, the generated secrets shown once, Apply with the agent's per-item result and the done screen), `BoxPage.svelte` (`#/box`, Settings → Box for an admin on an operational box: the sections as cards with Apply each, `DevicesCard.svelte` with the password changes, the peers, reboot and the factory reset), `BoxStatusPage.svelte` (`#/box/status`, the nine blocks — the backup block with the stick, the last run and, on a box that took over, what it took over from, P5-12 — live over the `box` event, Copy, Download, Test internet, the power sparkline; P4-16: the Journal card with **Verify journal** — `GET /box/verify-journal`, the verdict, a row per device, the entries that do not verify and the gaps), `PrintCardsPage.svelte` (`#/box/cards`, P5-12: the kit card and the admin card, each an A6 `PrintedCard.svelte`, under a print toolbar; `BackupsCard.svelte` is Settings → Box → Backups — the stick, its copies, Back up now, Use this stick, Forget this stick, New backup key; `ApplyProgress.svelte` is the apply's phases and items), `BoardPage.svelte` (`#/board`, P4-13: the projector view shown without the shell — the header with the incident, the box's clock, the radio, uplink, operator and live chips, the staleness band, the three columns and the quiet-radio strip; `F` for full screen, the pointer hidden after 3 s; the enrol and password cards when the hub asks), `StyleGuidePage.svelte` (`#/styleguide`) every component of the design language in every variant and state with the colour pairs and their contrast ratios, for review |
| `scripts/make-icon.mjs` | writes `public/icon-192.png` and `icon-512.png` before `dev` and `build` |
| `scripts/check-contrast.mjs` | the WCAG contrast check over the colour tokens in `src/styles/tokens.css` (`contrast.mjs` is the pure part): text 7:1, UI chrome 3:1, in normal and high-contrast mode, plus the 16 px / 1.4 base; runs first in `npm run test` |
| `scripts/screenshots.mjs` | `npm run screenshots` (P2-05): builds, serves `dist/`, seeds a known journal through the `?seed` hook of `src/main.ts` (`window.__bcentral.seed(envelope)`, present only with `?seed` in the URL) and captures every route at 1280 × 720 and 1440 × 900 into `../docs/screens/` — first the enrol card of a fresh browser, then, as an enrolled device with the box away (no hub serves the preview), the journal also on each compose tab, with a corrected row open on its history, with the correction form open, with a given-up row open on its actions and with the send-to-all row open on its recipients, the handover with a given-up row open (P3-04), with a row open on its point and with the Open point form open — the seed holds one open and two closed points (P3-05) — with the walkthrough's courier record open (P3-07: no column, no history, no Mark; the seed also holds a reply by phone), with a pending recipient of the send-to-all open while it waits in the paused queue (P3-08: Give up and Correct, no Send, the side card's "n waiting" line), with a sent message whose receipt is still out open on the Give up form (P4-00: the two-slot column and the Undelivered messages card), the register as its list, with the Add contact form open and filtered to the contacts without a radio (P3-06: the seed holds two, one of whom has called in), the journal at the largest size and in high contrast, the print pages as A4 PDF and PNG; measures every journal row at rest, hovered and focused and fails on a difference; then (P4-10), with the box's hub mocked on the preview's origin through Playwright's request routing, the wizard's five steps, the done screen and the two cards (A6 PDF too) on a box in setup mode, and Settings → Box, the box status page with the agent's full golden status and Settings' Box card on an operational box; then (P4-13) the board at 1920 × 1080 at both sizes, seeded and against the mocked operational box, so it is live with the box's clock |

Every user-facing string goes through `t("key")`. A key in `en.json` that is missing from
`da.json` fails `npm run test`.

Every colour on screen is a token in `src/styles/tokens.css` (`--ink`, `--ink-2`,
`--surface`, the status pairs `--ok` / `--ok-bg`, …) and every size, space and radius too; a
component's `<style>` block only lays out and never writes a colour or a size of its own
(`docs/design.md`). The colour-literal test (`src/lib/colourLiterals.test.ts`) counts every
`#hex`, `rgb(` and `hsl(` outside the token sheet and fails on any once P2-05 turns it on.
A new text-on-surface pairing is added to `PAIRS` in `scripts/contrast.mjs`; the style guide
at `#/styleguide` prints the same list with the ratios on screen.

The contract schema is imported straight from `../contract/journal.schema.json`; the dev
server is allowed to serve one level above the project for that (`server.fs.allow` in
`vite.config.ts`).
