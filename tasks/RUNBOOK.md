# Runbook

How a task in `tasks/phase-N/` is carried out. The same text is the prompt for an unattended
Claude Code session and the checklist for a human doing it by hand.

## One task, one session, one branch

1. Read, in this order: `README.md`, `tasks/CONVENTIONS.md`, `contract/` (all files),
   `spec/ROADMAP.md`, then the task file itself. For a task that touches the radio layer, also
   the files it names in `../meshguide.dk/lib/` — a sibling checkout of
   github.com/twinoak/meshguide.dk next to this repo.
2. If the prompt says this is a second attempt, read the previous attempt's log and branch
   first and say in the report what went wrong and what you did differently.
3. Check the task's **Depends on** list is merged on `main` (a commit whose subject starts
   with that task id). If not, stop and say so — never build against an unmerged working
   tree. In an unattended run this holds by construction: `run-all.ps1` merges each passed
   task into `main` before it starts the next, and refuses to start a task whose
   dependency is missing.
4. Branch from `main`: `task/P0-05-send-one` (the task id, then its slug).
5. Do only what the task's **Scope** says. Anything you notice that is out of scope goes into
   the report under *Follow-ups*, not into the code.
6. Satisfy every line of **Acceptance** and run every command under **Verify**. A task is not
   done while a verify command fails. An acceptance line that starts with **Manual:** needs
   a real radio and is the reviewer's step, not the session's: list it under *Open questions*
   in the report as "manual check pending" and carry on. **Run every verify command in the
   foreground and wait for it.** Nothing is left running in the background when you finish:
   a session that ends with "I will pick up when the screenshots are done" has ended, there
   is no later, and the task counts as failed (the run script checks that the branch has a
   commit with the report and that the tree is clean). Long steps are run one at a time,
   each waited for; a step that cannot finish is reported as such, with the reason.
   **What CI runs on the folders you changed is part of every task's verify, named there or
   not:** for `app/` or `e2e/`: `npm run check`, `npm run lint`, `npm run format:check` and
   `npm run test` in `app/`; for `hub/`: `dotnet format --verify-no-changes`,
   `dotnet build -warnaserror` and `dotnet test`; for `box/`: `box/check.sh`; for `contract/`:
   `npm --prefix contract run lint` and `npm run e2e`. A file that fails the format check is
   formatted in the task that meets it (`npm run format`), whoever left it so: it is a red
   job on `main`, never a follow-up. (2026-12-10: one unformatted test file kept the App
   workflow red through three tasks, because no verify list named `format:check` and two
   reports left it as a follow-up.)
7. Write the report to `tasks/phase-N/reports/<task id>.md` (template below).
8. Commit on the task branch with a message that starts with the task id, e.g.
   `P0-05 send to one recipient`. Do not merge and do not push: in an unattended run
   `run-all.ps1` merges a passed task into `main` and pushes `main`; otherwise the reviewer
   does. Leave the working tree clean and
   no process of yours running (dev servers, preview servers, headless browsers, Docker
   containers you started): a lingering process can hold a file and make the run script's
   `git checkout main` fail. The pre-commit hook runs gitleaks on what you stage: a commit
   refused for a secret-shaped value is a bug in your fixture, not in the hook — make the
   value say `not-real` (`tasks/CONVENTIONS.md`, "Secrets"); never bypass the hook.

## Review (the reviewer, per task)

- Read the report first, then the diff.
- Run **Verify** again, and do the **Manual:** acceptance lines with a real radio; write the
  result (board, firmware, timings) into the report under *Verify*.
- Anything found goes into `tasks/phase-N/FOLLOWUPS.md` as `- [ ] <task id>: <finding>`, with a
  severity: *blocker* (must fix before merge), *fix-next* (fix in the next task that touches it),
  *note*.
- Merge to `main` with a merge commit (keeps the task's commits readable).

## Unattended runs

`tasks/run-all.ps1 -Phase N` starts one headless Claude Code session per task file in
`tasks/phase-N/`, in file-name order, each with this runbook and the task file as its prompt.
Sessions run with `acceptEdits` plus `--allowedTools` for `npm`, `npx`, `node`, `git`, `dotnet`,
`docker`, `shellcheck` and `python3`, so they can verify, branch and commit; nothing else is
allowed. A task whose verify needs hardware (a radio, a Pi) says so and keeps those steps
under **Manual:**; everything else in its verify line must run on the workstation. After a session exits 0 with a
report that is not a stop report, the script merges its `task/<id>-*` branch into `main`
and goes on. A failure (non-zero exit, no report, stop report, no branch, merge conflict)
does not stop the run: leftover work is committed on a `task/<id>-failed-<stamp>` branch,
`main` is returned to a clean state, the task is retried once with its session log in the
prompt, and if it fails again it is given up; tasks that depend on it are skipped with a
reason, every other task runs. A task passes only when the session exited 0, the tree is
clean, and the task branch has a commit ahead of `main` that includes the report; an
"out of credits" answer is not an attempt — the script waits and tries the same task again
(up to a limit, then stops the run with a resume line). If the script cannot return to
`main` it stops at once. `RUN-LOG.md` and the attempt logs are committed on `main` after
every outcome as `tasks: run log - ...`, so a session never sees them as untracked files. The outcome of every attempt is one line in
`tasks/phase-N/RUN-LOG.md` — the first thing the reviewer reads after an unattended run —
and each attempt's full session output is `tasks/phase-N/reports/<id>.attemptN.log`. Reports land
in `tasks/phase-N/reports/`. The reviewer then goes through the merged tasks one by one;
a bad merge is reverted, not amended.

Before every task the script brings `node_modules` to the lockfiles, so a session tests with
what CI installs: in each folder with a tracked `package-lock.json` it compares the lockfile's
SHA-256 with the one recorded at the last install (`node_modules/.bcentral-lock`) and runs
`npm ci` there when they differ, with a line in `RUN-LOG.md`. A failed install stops the run
with a resume line. `-NoInstall` turns it off. (2026-12-10: after Dependabot's merges of the
evening before, five tasks were verified on the workstation with 23 packages in
`app/node_modules` older than the lockfile; CI had the new ones.) The browsers Playwright
drives are not part of this: when its version moves, `npm run e2e` says which to install.

## Which model runs a task

A task file may carry a line `**Model:** <model id>` right under its **Depends on** line;
`run-all.ps1` passes it to the session (`-Model` on the command line overrides it, and no
line means the CLI's default). The rule for choosing:

- **Default (the strongest model)** for anything that touches the contract, authentication,
  sync, signatures, the radio protocol, the box image or the agent, the hub's store, the
  threat model — everything `docs/security.md` depends on, and every task whose report will
  be read as a design decision.
- **`claude-opus-5-5`** for work that is mechanical and fully specified by the task: a
  dependency refresh with the verify suite as the judge, documentation and README updates,
  CI and workflow edits with `actionlint` and the existing tests as the judge, screenshot
  runs, i18n reviews, follow-up lists, a rename across the tree, a report that fills in
  numbers.
- **`claude-sonnet-5-5`** for the smallest of those (a one-file fix with a test that already
  exists, a changelog, a table).

A smaller model gets the same runbook, the same verify lines and the same review; the
difference is cost, so a task that fails on a smaller model is retried by hand on the
default one (`-Only <id> -Model <default>`), never by loosening its acceptance.

A task file may also carry `**Add-dir:** ../meshguide.dk` (one or more directories, relative
to the repository) when it must read another repository's sources; `run-all.ps1` passes them
to the session with `--add-dir`. Reading is the point — nothing is written there.

`../meshguide.dk` is the web site and its JavaScript radio library, not the radio's firmware
(P5-06 found no `.cpp`, `.h` or `.ini` in it). A task that needs the MeshCore firmware names a
checkout of `github.com/meshcore-dev/MeshCore` and the commit it was read at (P5-06 read
`a2921870ce519bc05db29e1a8aa6d717ba19624c`), and the report cites files and lines of that
commit.

## Report template

```markdown
# <task id> — <title>

## Done
What was built, in a few lines. Name the files.

## Decisions taken
Choices the task file left open and how they were decided, with the reason. Anything that
belongs in docs/decisions.md is flagged.

## Verify
The commands run and their result.

## Follow-ups
Out-of-scope findings, as `- [ ] <finding>` lines.

## Open questions
Anything a human has to answer before the next task.
```
