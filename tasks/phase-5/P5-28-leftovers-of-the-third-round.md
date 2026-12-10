# P5-28 — Leftovers of the third round: the refused list, a named takeover, Pebble's tag, the manual list

**Depends on:** P5-26, P5-27
**Model:** claude-opus-5-5

## Goal

Small things the third round's reports left. One of them grows without end: an object the
hub refused without being able to read its id is offered again every round and adds a row to
the refused list each time.

## Read first

`app/src/sync/syncClient.svelte.ts` (the refused list; the comment "An object without an id
cannot be told from the next one"), `app/src/sync/refused.ts`, the list's component and its
"Try again", `contract/sync-api.openapi.yaml` (the push answer's `rejected` items),
`hub/BCentral.Hub/Sync/SyncRoutes.cs` (`PushEntries`) and `Merge/Union.cs` (where a
rejection is made), the box status card's takeover sentence (`box.takeover.tookOver`,
`box.takeover.tookOverNamed`), `hub/dev/docker-compose.pebble.yml`, the Hub workflow's
`pebble` job, `e2e/walkthrough.spec.ts` step 1c, the wizard's stick step
(`PortalPage.svelte`, `wizard`), `docs/manual-acceptance.md`,
`tasks/phase-5/reports/P5-23.md` … `P5-27.md`, `docs/open-questions.md` 4.40.

## Scope

In:
- **A refusal without an id says which object it was.** When the hub cannot read an id, its
  `rejected` item carries the list the object was pushed in and its place in that list. The
  client knows which of its own objects stood there: that one goes on the refused list once
  and is not offered again by itself. Contract, hub test, and a client test of three rounds:
  one row, one push of the object.
- **The refused list names the hub.** Each row stores and shows which hub refused, by the
  name the Hubs list uses. Rows written before this have none and say nothing.
- **"Try again" on every row (4.40).** Refused incidents and register entries get the same
  button and the same single offer as entries have since P5-24.
- **A named takeover only when the name differs.** `box.takeover.tookOverNamed` is used when
  `previousBoxName` is not this box's own name; otherwise the sentence without a name. A
  test of both.
- **`queue.compose.partial`** (both forms, both catalogs) is used by no component: removed.
  The report says how the other keys were checked and lists any other unused key it found,
  without removing those.
- **Pebble has a version tag.** `pebble` and `pebble-challtestsrv` in
  `hub/dev/docker-compose.pebble.yml` are pinned as `name:<version>@sha256:…`: the release
  whose digest is pinned today or, when that digest is no release, the newest release with
  its digest. The pebble tests run as the Hub workflow runs them. `box/check.sh`'s check of
  the pins follows.
- **Walkthrough step 1c takes 21–23 s.** The report names the wait. When it is the app
  waiting on a timer that an event could end, the app waits for the event; otherwise it is
  left, with the cause in the report.
- **The wizard's stick step with no agent answering.** A test in which no agent answers:
  the step says what it waits for, counts as the pairing wait does (P4-18), and ends in a
  sentence that says what to do.
- **The manual list.** `docs/manual-acceptance.md` is held against what the reports of
  P5-23 … P5-27 say no machine showed (P5-23's five points about Safari on an iPad; P5-24's
  old-box watch on a real radio, `provision.sh` on a live box, a copy without `apBssid`;
  whatever P5-26 and P5-27 add). Each is a line; none is ticked.
- **The ledgers.** `docs/open-questions.md` 4.40 marked ended; `tasks/phase-5/FOLLOWUPS.md`
  lines that this round ended are ticked; `README.md`'s status says the fourth round has run.

Out: an audit page (4.42 is undecided); the Hubs table's Danish header; Dependabot's entries
for the composite actions (done by hand on 2026-12-10).

## Acceptance

- App tests, lint, hub tests, `box/check.sh` and e2e green.
- The report gives the count of lines in the manual list before and after, and what step
  1c's wait was.

## Verify

```
cd app && npm run check && npm run lint && npm run test
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
npm --prefix contract run lint
box/check.sh
npm run e2e
```
