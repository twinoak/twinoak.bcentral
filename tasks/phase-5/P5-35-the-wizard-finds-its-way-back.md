# P5-35 — The setup wizard finds its way back after its own Apply

**Depends on:** —

## Goal

The first setup on the real box (2026-12-19) could not be finished from the wizard:

1. The wizard's state lives only in the open tab. A reload after Apply starts at the welcome step,
   and the last step, with the manual provider's TXT record, is never shown again.
2. The tab that stayed open showed "Ingen forbindelse til boksen" after the device had joined the
   staff wifi, while its `/box/status` polls answered 200. It never reached the last step. The
   TXT record was found in the browser's developer tools.
3. Once the certificate came, the box switched to operational mode and every plain-HTTP request
   of the old tab got 308; nothing told the user to open `https://test1.box.bcentral.dk`.

## Read first

`app/src/lib/wizard.svelte.ts` (the steps, `finishApply`, the apply's polling, `pendingChallenge`),
`app/src/pages/PortalPage.svelte`, the hub's box routes (`/box/status`, `/box/config`,
`/box/apply`, the setup session), `box/agent/box_agent.py` (`applied.json`, the cert block,
the mode), `box/caddy/` (the redirect in operational mode), `e2e/screens.spec.ts` and its box
stand-in, `tasks/phase-5/FOLLOWUPS.md` (the 2026-12-19 lines), `docs/open-questions.md` 4.53.

## Scope

In:
- **Find the cause of the red box first.** Reproduce item 2 in the e2e stack: Apply, the
  "network" goes away and comes back (the box's AP address unreachable for some seconds), the
  same tab continues. The report names the request that failed and why the tab stopped there.
  Fix it so the tab reaches the last step.
- **A wizard that knows the box was applied (4.53).** On load, with a setup session, the wizard
  reads what the box has applied. When the box has an applied configuration, it opens the last
  step: the certificate's state, the manual provider's TXT record (name and value, each with its
  copy button) while it waits for one, and the address to open next. "Set up again" stays
  possible from there, one click away, for an admin who wants to change something.
- **The step after the certificate.** When the status says operational, the last step says so in
  one sentence and links to `https://<name>.box.<domain>`; a portal page loaded over plain HTTP
  in operational mode is redirected there already (Caddy), so this is for the open tab.
- **The text after Apply** says, before the wifi goes, which network to join and that the tab
  will carry on by itself, in both languages.
- **e2e:** the full path with the network gap, the reload after Apply, and the change to
  operational mode; under the real Content-Security-Policy, with P5-23's recorder.
- **Captures** of the last step in its three states (waiting for a record, record shown,
  operational); the full screenshot run committed.

Out: the setup portal's design otherwise; deSEC or Cloudflare changes.

## Acceptance

- App tests, lint, format check, hub tests and e2e green.
- The report says what item 2's cause was, with the request and the file.

## Verify

```
cd app && npm run check && npm run lint && npm run format:check && npm run test && npm run screenshots
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
npm --prefix contract run lint
npm run e2e
```
