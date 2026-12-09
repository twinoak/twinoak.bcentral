# P5-25 — Leftovers of the second round: the wizard's TXT record, counts with two forms, the screenshots, the list of open routes

**Depends on:** P5-23, P5-24
**Model:** claude-opus-5-5

## Goal

Small things the second round's reports left, none of them a defect in the journal, all of
them visible to the first person who sets up a box.

## Read first

`tasks/phase-5/reports/P5-14.md`, `P5-15.md`, `P5-19.md`, `P5-20.md`, `P5-21.md`, `P5-22.md`
(*Follow-ups*), the setup wizard's certificate and done steps, the takeover step,
Settings → Box (the Hubs table, the pairing card), `app/src/i18n/`, the plural test of
P5-21, `app/scripts/screenshots.mjs`, `docs/screens/`, `box/agent/golden/status-full.json`,
`contract/sync-api.openapi.yaml` (`TakeoverStatus`, `BoxStatus.time`, every operation with
`security: []`), `docs/security.md` (the first table), `docs/drill-checklist.md`,
`docs/open-questions.md` 3.16, 3.19 and 4.33, every compose file with a digest pin.

## Scope

In:
- **The wizard shows the TXT record** (P5-21): with the manual certificate provider, the
  setup wizard tells the admin that the box asks for a DNS record and does not show it; only
  Settings → Box and the status page do. The wizard's last step shows the record's name and
  value with a copy button, from the same status field, as soon as the box reports it.
- **The takeover step's header** no longer says "Trin 5 af 5" (P5-20): a step outside the
  five has no number.
- **The Hubs table** fits its card at 1280 px, with the same treatment as the devices table.
- **From which box** (P5-20): `TakeoverStatus.previousBoxName`, taken from the copy's
  manifest, in the contract, the agent and the sentence on Settings → Box.
- **Counts with two forms** (P5-21): every placeholder that holds a count is named `{n}`
  (`{count}`, `{entries}`, `{days}`, `{radios}` are renamed) and has its `.one` and `.other`
  form; the plural test refuses any other numeric placeholder name that is not on its short
  list of non-counts (a version, a port, an id) with the reason beside it.
- **Strings**: `box.wizard.done.firstDevice.vouch` says where the code is shown without the
  words "operator chip"; a client that drops its copy of a hub's data after the box joined
  another association (P5-15) says so in one sentence of its own; the pairing card no longer
  offers the by-hand way out, which deletes the internet hub's store (4.33: it stays in
  `docs/manual-acceptance.md` only). Danish and English, by P5-08's word list.
- **Screenshots**: the capture clock and the dates of `status-full.json` agree, so no capture
  shows a stale-backup chip by accident; `npm run screenshots` is run in full and everything
  it writes is committed (`label-*` gone, `cards-*` in), with the screens test listing them.
- **Dependabot can follow the compose pins** (P5-22): each image pinned by digest alone
  carries its tag as well (`name:tag@sha256:…`), the tag that the comment beside it names;
  `box/check.sh`'s checks for "by digest" keep holding.
- **Docs**: the first row of `docs/security.md`'s table lists every route that answers
  without a session, and a test walks the contract's operations with `security: []` and
  fails when the two lists differ; `docs/drill-checklist.md` gets its lines for 3.16 (who
  holds the internet hub's backup key) and 3.19 (the yearly deSEC token rotation), and §3
  marks both built; `BoxStatus.time`'s description names the one `chronyc` call; `README.md`'s
  status says what has run.

Out: new screens; the staff's two word choices (4.24); a migration for names that hold a
control character (nothing holds one).

## Acceptance

- App tests, lint, hub tests, `box/check.sh` and e2e green.
- The report shows the wizard's last step with the record, the takeover step's header and
  the Hubs table at 1280 × 720.

## Verify

```
cd app && npm run check && npm run lint && npm run test && npm run screenshots
cd hub && dotnet build -warnaserror && dotnet test
box/check.sh
npm run e2e
```
