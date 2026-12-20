# P5-38 — The code-scanning findings: one line per log record, and one reader of Svelte sources for the tests

**Depends on:** —

## Goal

GitHub's code scanning (CodeQL, default setup) lists 18 open alerts on `main` (2026-12-20, at
`c1cf5b3`). Each was read against the code:

| Alert | Rule | Where | What it is |
| --- | --- | --- | --- |
| 19 | Log entries created from user input | `hub/BCentral.Hub/Http/Middleware.cs:64` | **Real, low.** The request's decoded path goes into a log line. The hub's console logger writes a message as it is, so `%0A` in a path starts a new line that reads like a record of the hub's own. |
| 8 | Log entries created from user input | `hub/BCentral.Hub.FakeCompanion/ControlPort.cs:92` | The same, in a development tool. |
| 20 | Clear text storage of sensitive information | `hub/BCentral.Hub/Box/BoxRoutes.cs:339` | **Not one.** The line logs `Summary(result)`: each apply item's name and result (`applied`, `unchanged`, `failed`). The variable is named `passwords`; it holds the result word. |
| 9 | Cookie 'Secure' attribute is not set to true | `hub/BCentral.Hub/Auth/Session.cs:114` | **By design.** The setup session's cookie on `http://192.168.4.1`: setup mode has no certificate, and a `Secure` cookie would never come back (`docs/security.md`). |
| 7 | Clear-text storage of sensitive information | `box/agent/test_box_agent.py:254` | **Not one.** The tests' golden writer under `UPDATE_GOLDENS=1`; what it writes are fixtures. |
| 1–6, 11, 12, 14–18 (13 alerts) | Incomplete multi-character sanitization; Bad HTML filtering regexp | `app/src/{policy,board,screens,shell,portal,print}.test.ts` | **Not sanitizers.** Tests that read the repository's own `.svelte` files and cut `<script>`, `<style>` and comments out with a regular expression before asserting on the markup. Nothing they produce is rendered. |

Alert 19 points at something wider than its line. The hub logs other text that comes from
outside: a radio message's text (`Inbox.cs`, which may hold line feeds: the journal allows
them), a peer's name and reasons, the agent's reasons, exception messages. Whoever can send
the box a radio message can write lines into its log today. So the fix is not at one call.

The 13 test alerts point at seven copies of one small function (`markup`, `styleBlock`, …),
each a little different. One reader replaces them, and the alerts close because the pattern
is gone, not because someone dismissed them.

## Read first

`hub/BCentral.Hub/Http/HubHost.cs` (where logging is set up: the default console),
`hub/BCentral.Hub/Http/Middleware.cs`, every `Log…(` call in `hub/BCentral.Hub` and
`hub/BCentral.Hub.Core` that names a value from a request, a peer, the radio or the agent,
`hub/BCentral.Hub.Core/Radio/Inbox.cs` (what text it logs),
`hub/BCentral.Hub.FakeCompanion/` (how it logs), `hub/BCentral.Hub/Box/BoxRoutes.cs`
(`Summary`, `MergePasswords`), `hub/BCentral.Hub/Auth/Session.cs` (`CreateSetup`),
`hub/BCentral.Hub.Tests/` (`StoreBusyTests`, the radio tests' fake companion, how a test
reads the hub's log), the seven `app/src/*.test.ts` files with a `markup` or style-block
function of their own, `app/src/test-support/`, `deploy/check-repo-settings.sh` and its
checks in `box/check.sh`, `docs/security.md`, `docs/open-questions.md` 4.56.

## Scope

In:
- **One line per log record (4.56).** The hub writes its console log through a formatter of
  its own, in which nothing that came from outside can start a line:
  - in the rendered message, in scope values and in an exception's message, a control
    character (U+0000–U+001F, U+007F–U+009F, U+2028, U+2029) is written as a visible escape
    (`\n`, `\r`, `\t`, otherwise `\uXXXX`), and a backslash as `\\`, so what was escaped can
    be told from what was typed;
  - a record is one line: time, level, category, message. An exception's type and escaped
    message follow on that line; its stack frames are continuation lines that begin with
    white space, so no line of a record can be read as the start of another;
  - the escaping is one function in `BCentral.Hub.Core`, with its own unit tests, and the
    formatter is the only place the hub calls it for the console. No call site is changed to
    clean its own arguments.
- **Tests for it,** each reading the hub's console output as lines:
  - a record whose argument holds CR, LF, an ANSI escape, U+2028 and a backslash is one
    line, with each escaped;
  - a request whose path holds `%0A` and text shaped like a record, answered
    `503 store_unavailable` (alert 19's line; `StoreBusyTests` has the harness): the log grows
    by exactly one record;
  - a radio message from an unknown prefix whose text holds a line feed (the fake companion):
    one record;
  - an exception whose message holds a line feed: one record line, and its frames indented.
- **The fake companion** (alert 8) logs its control line through the same function.
- **The apply's log line** (alert 20): no change to it. A test pins what it holds: an apply
  result whose items carry a `reason` with a marker string is logged without the marker.
- **One reader of Svelte sources for the tests** (`app/src/test-support/svelteSource.ts`):
  the `<script>` blocks, the `<style>` blocks and the markup without them and without
  comments, found by scanning for the tags' positions. An unclosed block or comment throws:
  a test must not read less than the file holds without saying so. It has unit tests of its
  own. The seven test files use it and keep no copy of their own; the `index.html` check in
  `policy.test.ts` lists the document's `<script>` tags with it. No assertion is lost: the
  report gives the number of tests before and after, per file.
- **`deploy/check-repo-settings.sh`** gains a sixth setting: code scanning's default setup is
  configured (`gh api repos/{owner}/{repo}/code-scanning/default-setup`, `state`), and prints
  the languages it covers. Its checks follow.
- **`docs/security.md`**: a paragraph on the log (one record, one line; what is escaped), and a
  section "Code scanning" with a line for every alert that is dismissed and not fixed (7, 9
  and 20, with the reasons of the table above; 8 and 19 if CodeQL still lists them once the
  formatter is in, with the test that holds the reason). A dismissed alert is a decision; the
  section is where it is written down.
- **A walkthrough step that failed once on `main`** (2026-12-20, `c1cf5b3`, run 50602041903;
  the same tree had passed as pull request #67 minutes before): step 1a waited 20 s for the
  pairing card's `data-pair-advice="willJoin"` (`e2e/support.ts`, `pairInPortal`) and it
  never came. Find what the card waits for before it gives its advice and why it can fail to
  arrive; run the step until it fails or 50 times on two CPUs, as P5-24 did. A fault of the
  app or the hub is fixed there, never by a longer timeout; the report says which it was, or
  that it did not happen again and what the next failure's log will now show.
- **The ledgers**: `docs/open-questions.md` 4.56 marked ended; `tasks/phase-5/FOLLOWUPS.md`'s
  line ticked.

Out: dismissing alerts on GitHub (the maintainer's, with the reasons from `docs/security.md`);
a CodeQL workflow or configuration of our own; a `Secure` setup cookie; changing what any log
line says.

## Acceptance

- Hub tests, app tests, lint, format check, `box/check.sh` and e2e green; `dotnet format` and
  the build clean.
- The report shows one log record before and after, and lists the 18 alerts with what was
  done about each.

## Verify

```
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
cd app && npm run check && npm run lint && npm run format:check && npm run test
box/check.sh
npm run e2e
```
