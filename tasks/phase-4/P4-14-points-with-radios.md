# P4-14 — One operation open at a time; points with radios assigned; point tags

**Depends on:** P4-13.

## Goal

The staff never again wonder which incident a radio belongs to: there is one open operation
(the journal), the things going on inside it are points, radios are assigned to points, and
every message is tagged with the point(s) it belongs to by a rule that never guesses.

## Why

First drill (2026-11-22): several incidents open at once, radios belonging to none of them,
incoming messages landing wherever the operator happened to be looking. Closes
`docs/open-questions.md` §1 with model A plus assignments (decided 2026-12-05).

## Contract

Done 2026-12-05 in `contract/journal.schema.json`: entry type `assignment` (`refersTo` = the
point, `counterpartyId` = the register entry, `assigned` true/false, append-only); optional
`pointIds` on `message_out`, `message_in` and `note`, set at creation and never changed;
`incident` described as the operation with one open per hub.

## Scope

In:
- **One open operation per hub.** Creating an operation while one is open is refused with
  "close the current operation first"; the switcher lists closed ones for reading only; the
  word in the UI becomes *Indsats* / *Operation* (`incident` stays in code and contract).
  Setup card and handover page follow.
- **Assign radios (contacts) to points.** On a point (its card row, its origin row's open
  area, and the board shows them): "Assign" opens the register picker; the current
  assignments are chips with ✕ to release; both write `assignment` entries. A contact can be
  assigned to several points. The register table gets an "Assigned to" column; the register
  entry's edit view lists its points.
- **Tagging rule** (in the hub for radio entries, in the client for what it writes; one
  shared function in `store/`, ported to the hub in C#):
  - `message_in`: `pointIds` = the sender's current assignments at arrival time (may be
    empty).
  - `message_out`: `pointIds` = [the point the operator has selected in the compose card]
    or empty. The compose card gets a "Point" select (none / open points) that defaults to
    the point the operator last used in this session; a reply (P1-02/P3-01) defaults to the
    incoming message's points.
  - `note`: the same select.
  - Never changed afterwards; a wrong tag is corrected by a `correction` whose text says so,
    or by a new note — the rule is a rule.
- **Point view = a filter.** Selecting a point (in the Points card, on the board it is only
  shown) filters the journal to entries tagged with it plus the point's own origin and
  history; "All" clears. The filter is visible in the top bar as a chip with ✕. Undelivered
  messages and the handover lists respect the filter when one is active.
- **Board (P4-13)**: each open point shows its assigned contacts as chips (with quiet marking
  when a radio has not been heard for longer than the threshold); the Latest column stays
  unfiltered.
- **Handover**: the open-points list shows assignments; "Send status request" exists per
  point (to all its assigned radios, as one batch tagged with the point).
- **Hub** (`BCentral.Hub.Core`): `AssignmentsOf(registerEntryId, at)` and the tagging of
  `message_in` on arrival; `/radio/send` and `/radio/send-all` accept `pointIds`.
- Contract example: `walkthrough.json` gains an assignment of Hans to the point and a tagged
  incoming message.
- i18n complete (*Indsats*, *Tilknyt*, *Løsn*, *Tilknyttet*, *Punkt*); `?` overlay; staff
  guide paragraph "how points and radios relate".
- Tests: one open operation enforced; assignment → current assignments → tag on a fake
  incoming; release → next incoming untagged; outgoing tag from the select; filter
  membership; hub-side tagging with the fake companion.

Out: moving an entry between points after the fact; nested points; anything on the whiteboard.

## Acceptance

- With two points open and Hans assigned to one: a message from Hans (fake companion) is
  tagged with that point and appears under its filter and on the board under that point; a
  message to Grethe sent while standing in the other point is tagged with that one; releasing
  Hans and sending again from his radio produces an untagged entry visible under "All".
- A second operation cannot be opened while one is open.
- `npm run check`, `lint`, `test`, `build` green; `dotnet test` green; screenshots refreshed
  (journal with a filter chip, board with assignments).

## Verify

```
cd app && npm run check && npm run lint && npm run test && npm run build && npm run screenshots
cd ../hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
```
