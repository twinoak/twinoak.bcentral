# P5-27 — More than one open operation: one rule for which is "the" open one, and the screens say there are two

**Depends on:** —

## Goal

One operation is open at a time (P4-14), but the rule is each device's own:
`createIncident` and `reopenIncident` look in the device's store. Two devices that press
within one sync round, or while they are apart, each make one, and the merged journal holds
two. `app/src/store/incidents.ts` says so itself ("a journal merged from two devices may
hold more, and the list says so"). The list does not say so:

- `IncidentSwitcher.svelte` builds `closedList` from every operation that is not `openOne`,
  so a second open operation stands under "Closed — reading only" while it is open.
- `journal.incident.oneOpen` names one operation. With two of the same name, the reader has
  just closed "it" and is told to close it first.
- Which one is "the" open operation differs by place. The hub's inbox
  (`RadioJournal.OpenIncident`) takes the newest by `createdAt`, then id; the board
  (`pickBoardIncident`) the newest by `createdAt` with no second key; the sorts in the
  switcher and in `openIncidents` return -1 for a tie, which is no order.

P5-23 met this in its smoke spec (three engines each created "Skærme og røgprøve" at once;
its follow-ups 1 and 2) and left one operation open for all engines to get round it. No
entry is lost. The screens say something untrue, and the radio's incoming records can move
to an operation nobody at the table is looking at.

## Read first

`app/src/store/incidents.ts`, `app/src/store/status.ts` (`latestStatusChange`),
`app/src/components/IncidentSwitcher.svelte`, `app/src/lib/board.ts`
(`pickBoardIncident`), `app/src/pages/BoardPage.svelte`, the journal page's bar,
`hub/BCentral.Hub.Core/Radio/RadioJournal.cs` (`OpenIncident`, `IsNewer`),
`hub/BCentral.Hub.Core/Derive/StatusChain.cs`, `hub/BCentral.Hub.Core/Radio/Inbox.cs`,
`hub/BCentral.Hub/Box/BoxUpdateRoutes.cs` (`OperationOpen`), `contract/sync-protocol.md`,
`contract/journal.schema.json` (what it says about one open incident), `contract/fixtures/`
(how both suites read one file), `e2e/support.ts`, `e2e/smoke.spec.ts`,
`tasks/phase-5/reports/P5-23.md` (follow-ups 1 and 2, the decision about `short`),
`docs/design.md` (the switcher, P4-14), `docs/open-questions.md` 4.39.

## Scope

In:
- **Nothing is refused and nothing is merged.** The hub takes a second open operation as it
  does today: a device that was apart must be able to deliver what was written. No entry
  moves between operations.
- **The rule (4.39).** An open operation has been open since its latest `reopened` status
  change, or since its own `createdAt` when it was never closed. *The* open operation is the
  one that has been open the longest; equal times are decided by the lower incident id. Every
  other open operation is "also open". This replaces "newest" in the hub's inbox, in
  `pickBoardIncident`, in the switcher's `openOne`, and in the operation that `createIncident`
  and `reopenIncident` name. `operationOpen` for the update's confirmation and the status
  watcher stay "any open operation".
- **One list of cases for both sides.** A new file in `contract/fixtures/`: journals with
  the id each must pick — two never closed, one reopened after the other was created, equal
  times, three open, one open, none. The hub's test and the app's test read the same file.
- **The switcher.** The group "Open" lists every open operation, the open one first; the
  group of closed ones holds closed ones only. While more than one is open, one warning line
  names each with the time it has been open since, and says to close the one that should not
  be open. Each can be selected and closed. Create and Reopen stay refused while any is open,
  and the sentence names the open operation by the rule.
- **The journal page and the board** show the same warning as one line while more than one
  is open (`.msg msg-warn`; on the board one line, cut, no new visual).
- **Equal names** are told apart by the open-since time in every sentence that names an
  operation while two are open.
- **A second key in every sort of operations** (`openIncidents`, the switcher's two lists,
  `pickBoardIncident`): the id.
- **Strings** in both languages by P5-08's word list; counts under `{n}` with two forms
  (P5-25's type).
- **e2e**, under the real header with P5-23's recorder: two browsers on one hub, the second
  kept from syncing; each creates an operation of the same name; after the sync both show the
  warning with both times and list both under Open, and the board shows the one open the
  longest. One is closed in either browser: the warning is gone in both, and the sentence
  under Create names the one still open.
- **P5-23's first follow-up.** Reproduce "a browser enrolled after an operation was closed
  shows it as open". The report says whether it was the second open operation of the same
  name (then the step above covers it) or something else. Something else is fixed here when
  it is in code this task touches; otherwise the report names its cause and file.
- **The smoke spec keeps its one shared operation**: three engines at once cannot each have
  their own under this rule. Its comment says so.
- **Captures.** `switcher-two-open` and the board's line in `screenshots.mjs`; the full run
  committed (P5-25's test holds `docs/screens` to the script).
- **Docs.** `contract/sync-protocol.md` (the rule, one paragraph), the description in
  `contract/journal.schema.json` if it says otherwise, `docs/design.md` (the switcher's
  paragraph), `docs/manual-acceptance.md` (one line: two tablets, one apart from the box,
  each opens an operation), `docs/open-questions.md` 4.39 marked ended.

Out: the hub refusing a second operation; merging two operations; a rule by which hub
received an operation first; a hub-side "one open" check on a push.

## Acceptance

- App tests, lint, hub tests and e2e green.
- The report shows the switcher with two open operations and the board's line at
  1280 × 720, and says what the first follow-up of P5-23 was.

## Verify

```
cd app && npm run check && npm run lint && npm run test && npm run screenshots
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
npm --prefix contract run lint
npm run e2e
```
