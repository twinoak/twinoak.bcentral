# P5-23 — The whole app under the hub's real Content-Security-Policy, and in Safari's engine

**Depends on:** —

## Goal

P5-16 ran one e2e context with the hub's `Content-Security-Policy` enforced and found the
page blank: Ajv compiled its validators with `new Function`, which `script-src 'self'`
refuses. Every run before that had bypassed the header, so the app had never once started
the way a real box serves it. That defect is fixed. This task makes sure there is no second
one: nothing in the tests bypasses the header any more, any refusal by the browser fails the
run, and the app is started once in the engine the iPads use.

## Read first

`hub/BCentral.Hub/Http/Middleware.cs` (the header and how it is built from the peer list),
`box/caddy/` and `deploy/Caddyfile` (headers added there, and what the setup portal on
`http://192.168.4.1` is served with), `e2e/playwright.config.ts`, `e2e/support.ts`,
`e2e/walkthrough.spec.ts` and the other specs (every `bypassCSP`),
`app/scripts/screenshots.mjs`, the files P5-16 named for inline styles (`ApplyProgress`,
`RegisterImport`, `PortalPage`, `StyleGuidePage`, `persistence`), the board's reload
(`hubReload`), `tasks/phase-5/reports/P5-16.md`, `docs/security.md` (the header's row),
`docs/open-questions.md` 4.36.

## Scope

In:
- **No bypass.** `bypassCSP` is gone from every Playwright context, config and script in the
  repository; a check where the e2e lint runs fails on the word. The one place a page is
  expected to be refused (scenario 12c, before the reload) says so explicitly, by directive
  and blocked origin.
- **A refusal fails the run.** Every context records the browser's
  `securitypolicyviolation` events (an init script) and its console's CSP messages; the
  harness fails a step that ends with one recorded and not declared as expected, and prints
  the directive, the blocked URI and the source file and line.
- **What it finds is fixed in the app, not in the header.** In particular inline `style`
  attributes written in markup (refused by `style-src 'self'`): they become classes, or
  properties set through the element's style object (which the policy allows; Svelte's
  `style:` directive is to be checked for which of the two it compiles to). A source test
  refuses a `style=` attribute in any `.svelte` file and `setAttribute("style"` or `cssText`
  in any source file. Every screen is opened under the header at least once: the walkthrough
  already covers most; the register import, the apply progress, the portal page in setup
  mode, the two cards' print view, the takeover step with its in-browser encryption, the
  style guide and the board are added where no step reaches them.
  The header itself changes only if a refusal cannot be removed in the app, one directive at
  a time, argued in the report; never `unsafe-eval`, and never `unsafe-inline` for scripts.
- **The setup portal's header.** What `http://192.168.4.1` is served with in setup mode is
  written into `docs/security.md` beside the operational one; if it has no policy, it gets
  the same one (there are no peers to name), and the wizard's steps run under it in a test.
- **The board** (P5-16's follow-ups): an e2e step loads `#/board` before the pairing under
  the header, sees its one reload and then the internet hub's data; a board that is still
  refused after that reload shows one line saying so instead of waiting silently.
- **Safari's engine (4.36).** One smoke spec — a device let in with a code, a note written,
  the note seen in a second context, the board opened — runs in Playwright's WebKit and in
  Firefox, against the real hub, under the header. The other specs stay on Chromium. CI
  installs the two engines for that spec only and caches them. Where WebKit on the runner
  cannot do what Safari on an iPad can, the report says exactly what was left out.

Out: any new directive that weakens the policy for convenience; visual changes; the
identity probe per page load (4.35: kept).

## Acceptance

- App tests, lint, hub tests and e2e green with no context bypassing the header; the smoke
  spec green in WebKit and Firefox.
- The report lists every refusal found (directive, where, how it was removed) and says
  "none" for each screen that had none.

## Verify

```
cd app && npm run check && npm run lint && npm run test
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
npm run e2e
```
