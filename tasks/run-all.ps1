<#
.SYNOPSIS
  Runs every task file in tasks/phase-N/ as its own headless Claude Code session, in order,
  and keeps going past failures.

.EXAMPLE
  .\tasks\run-all.ps1 -Phase 4                 # the whole phase, keep going, one retry per task
  .\tasks\run-all.ps1 -Phase 4 -From P4-05     # resume from a task
  .\tasks\run-all.ps1 -Phase 4 -Only P4-08     # one task
  .\tasks\run-all.ps1 -Phase 4 -StopOnFailure  # stop at the first failure
  .\tasks\run-all.ps1 -Phase 4 -Retries 0      # no second attempt
  .\tasks\run-all.ps1 -Phase 5 -Model claude-opus-5-5   # every task on that model (a task file's own "**Model:**" line otherwise decides)
  .\tasks\run-all.ps1 -Phase 5 -NoPush        # keep everything local (main is pushed after every outcome otherwise)
  .\tasks\run-all.ps1 -Phase 5 -NoInstall     # leave node_modules alone (npm ci runs before a task when a lockfile changed otherwise)

Per task: checks every id in the task file's "Depends on" line has a commit on main whose
subject starts with that id (or a comma-joined list of ids) or is "Merge task/<id>-..."; starts
one session with a short prompt naming the runbook and the task file. A task passed when the
session exited 0, left a clean working tree, and its task/<id>-* branch has at least one
commit ahead of main that includes the report (and the report is not a stop report); then
the branch is merged into main with --no-ff and the merge is verified. Anything else is a
failure: leftover work is committed on a task/<id>-failed-<stamp> branch, main is returned
to a clean state, the task is retried once with the failure log in the prompt, and the run
goes on to the next task whose dependencies are all on main. Out-of-credits answers do not
count as attempts: the run waits (-CreditWaitMinutes, up to -CreditWaitMaxHours in total)
and tries the same task again. If git cannot return to main, the run stops at once so that
nothing lands on a wrong branch. RUN-LOG.md and the attempt logs are committed on main after
every outcome ("tasks: run log ..."), so sessions start from a clean tree; while a task branch
is checked out the script writes nothing into the tree (logs wait in %TEMP%\bcentral-run-all).

Pushing: before the first task, origin/main is fetched; main must contain it (a fast-forward is
taken if main is simply behind; if the two have diverged the run does not start). After every
outcome's run-log commit, main is pushed to origin (never a task branch, never a failed branch,
never with --force), through the pre-push hook, so gitleaks scans every commit before it leaves.
Git is told never to prompt, so a missing credential fails the push instead of hanging the run.
A failed push does not stop the run: main stays correct locally, the first failure and the first
success after it are written to RUN-LOG.md, and every later outcome tries again. -NoPush turns
all of it off.

Installing: the sessions test with what is in node_modules, and CI installs from the lockfiles.
Before every task, each folder with a tracked package-lock.json is brought to its lockfile: when
the lockfile's SHA-256 is not the one recorded at the last install (node_modules\.bcentral-lock),
'npm ci' runs in that folder and the hash is recorded; RUN-LOG.md gets a line. A failed install
stops the run with a resume line, because nothing can be verified without it. -NoInstall turns it
off.
#>
param(
  [Parameter(Mandatory = $true)][int]$Phase,
  [string]$From = "",
  [string]$Only = "",
  [string]$Model = "",
  [int]$Retries = 1,
  [int]$CreditWaitMinutes = 30,
  [int]$CreditWaitMaxHours = 10,
  [switch]$StopOnFailure,
  [switch]$SkipDependencyCheck,
  [switch]$Force,
  [switch]$NoPush,
  [switch]$NoInstall,
  [string[]]$AllowedTools = @("Bash(npm:*)", "Bash(npx:*)", "Bash(node:*)", "Bash(git:*)", "Bash(dotnet:*)", "Bash(docker:*)", "Bash(shellcheck:*)", "Bash(python:*)", "Bash(python3:*)")
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
$phaseDir = Join-Path $repo "tasks\phase-$Phase"
$reportsDir = Join-Path $phaseDir "reports"
$runLog = Join-Path $phaseDir "RUN-LOG.md"
if (-not (Test-Path $phaseDir)) { throw "No such phase folder: $phaseDir" }
if (-not (Test-Path $reportsDir)) { New-Item -ItemType Directory -Path $reportsDir | Out-Null }
# Session logs are written here first and moved into reports/ only once the repository is back on
# main, so the script's own files never make a task branch dirty.
$tmpDir = Join-Path $env:TEMP "bcentral-run-all"
if (-not (Test-Path $tmpDir)) { New-Item -ItemType Directory -Path $tmpDir | Out-Null }
$script:pendingRunLog = @()
$script:pushFailing = $false
$script:npmError = ""

function Get-TaskId([System.IO.FileInfo]$file) { ($file.BaseName -split "-")[0..1] -join "-" }

# A task file may name its model on a line "**Model:** claude-opus-5-5" (RUNBOOK: which tasks
# may run on a smaller model). -Model on the command line overrides it; neither means the CLI's
# default model.
function Get-TaskModel([string]$taskFile) {
  $line = Select-String -Path $taskFile -Pattern '^\*\*Model:\*\*\s*(\S+)' | Select-Object -First 1
  if (-not $line) { return "" }
  return $line.Matches[0].Groups[1].Value
}

# A task file may add directories to the session with "**Add-dir:** ../meshguide.dk" (one or
# more, space-separated, relative to the repository), for a task that must read another
# repository's sources; nothing else of the session changes.
function Get-TaskAddDirs([string]$taskFile) {
  $line = Select-String -Path $taskFile -Pattern '^\*\*Add-dir:\*\*\s*(.+)$' | Select-Object -First 1
  if (-not $line) { return @() }
  return ($line.Matches[0].Groups[1].Value -split '\s+') | Where-Object { $_ }
}

function Get-Dependencies([string]$taskFile) {
  $line = Select-String -Path $taskFile -Pattern '^\*\*Depends on:\*\*' | Select-Object -First 1
  if (-not $line) { return @() }
  return [regex]::Matches($line.Line, "P\d+-\d+") | ForEach-Object { $_.Value } | Select-Object -Unique
}

# Runs git in the repo with stderr folded into the text, without tripping $ErrorActionPreference.
function Invoke-Git([string[]]$gitArgs) {
  $prev = $ErrorActionPreference
  $ErrorActionPreference = "Continue"
  $out = & git -C $repo @gitArgs 2>&1 | ForEach-Object { "$_" }
  $code = $LASTEXITCODE
  $ErrorActionPreference = $prev
  return @{ code = $code; out = (($out | Where-Object { $_ }) -join "`n") }
}

function Get-CurrentBranch { return [string](git -C $repo branch --show-current) }

function Assert-OnMain([string]$context) {
  $current = Get-CurrentBranch
  if ($current -ne "main") {
    throw "run-all: expected to be on main ($context) but the repository is on '$current'. Stopping so nothing lands on the wrong branch; fix git by hand, then resume with -From."
  }
}

function Checkout-Main([string]$context) {
  $r = Invoke-Git @("checkout", "-q", "main")
  if ($r.code -ne 0) {
    Write-RunLog "STOPPED: 'git checkout main' failed ($context): $($r.out)"
    throw "run-all: 'git checkout main' failed ($context): $($r.out)"
  }
  Assert-OnMain $context
  Flush-RunLog
}

function Test-OnMain([string]$id) {
  $subjects = git -C $repo log main --format=%s
  foreach ($s in $subjects) {
    if ($s -match "^(P\d+-\d+[^,]*,\s*)*$id(?![0-9])") { return $true }
    if ($s -match "^Merge task/$id-") { return $true }
  }
  return $false
}

# RUN-LOG.md is tracked on main. A line written while a task branch is checked out would make
# that branch dirty and block the checkout back to main, so such lines wait in memory and are
# written by Flush-RunLog as soon as the repository is on main again.
function Flush-RunLog {
  if ($script:pendingRunLog.Count -eq 0) { return }
  foreach ($line in $script:pendingRunLog) { Add-Content -Path $runLog -Value $line -Encoding UTF8 }
  $script:pendingRunLog = @()
}

function Write-RunLog([string]$text) {
  $stamp = (Get-Date).ToString("yyyy-MM-dd HH:mm")
  $line = "- $stamp $text"
  Write-Host "[run-log] $text"
  if ((Get-CurrentBranch) -eq "main") {
    Flush-RunLog
    Add-Content -Path $runLog -Value $line -Encoding UTF8
  } else {
    $script:pendingRunLog += $line
  }
}

# Moves an attempt's session log from the temp folder into reports/ (call only on main).
function Keep-AttemptLog($result) {
  if ($result -and $result.tmpLog -and (Test-Path $result.tmpLog)) { Move-Item -Force $result.tmpLog $result.log }
}

# Commits RUN-LOG.md and the attempt logs on main, so the next session starts from a clean tree.
function Commit-RunLog([string]$text) {
  Commit-RunLogOnly $text
  Push-Main $text
}

function Commit-RunLogOnly([string]$text) {
  if ((Get-CurrentBranch) -ne "main") { return }
  Invoke-Git @("add", "--", $runLog) | Out-Null
  $logs = @(Get-ChildItem -Path $reportsDir -Filter "*.log" | ForEach-Object { $_.FullName })
  if ($logs.Count -gt 0) { Invoke-Git (@("add", "--") + $logs) | Out-Null }
  $staged = Invoke-Git @("diff", "--cached", "--quiet")
  if ($staged.code -ne 0) { Invoke-Git @("commit", "-q", "-m", "tasks: run log - $text", "--no-verify") | Out-Null }
}

# Pushes main to origin after an outcome is committed. Never a task branch, never --force; the
# pre-push hook (gitleaks) runs. A failure is logged once and retried at the next outcome.
function Push-Main([string]$context) {
  if ($NoPush) { return }
  if ((Get-CurrentBranch) -ne "main") { return }
  $env:GIT_TERMINAL_PROMPT = "0"
  $env:GCM_INTERACTIVE = "never"
  $r = Invoke-Git @("push", "-q", "origin", "main:main")
  if ($r.code -eq 0) {
    Write-Host "[push] main pushed ($context)"
    if ($script:pushFailing) {
      $script:pushFailing = $false
      Write-RunLog "push to origin works again ($context)"
      Commit-RunLogOnly "push resumed"
      Invoke-Git @("push", "-q", "origin", "main:main") | Out-Null
    }
    return
  }
  $first = (($r.out -split "`n") | Where-Object { $_ -notmatch "RemoteException" } | Select-Object -First 3) -join " / "
  # The usual cause: origin/main has commits this clone lacks (a pull request merged on GitHub
  # during the run). Say that plainly instead of whatever the hook or the remote printed.
  $f = Invoke-Git @("fetch", "-q", "origin", "main")
  if ($f.code -eq 0 -and (Invoke-Git @("merge-base", "--is-ancestor", "origin/main", "main")).code -ne 0) {
    $first = "origin/main has commits this main lacks (merged on GitHub during the run). After the run: git pull --no-rebase, then git push"
  }
  $first = $first -replace "\x1b\[[0-9;]*m", ""
  Write-Host "[push] FAILED ($context): $first"
  if (-not $script:pushFailing) {
    $script:pushFailing = $true
    Write-RunLog "PUSH FAILED ($context): $first - main is kept locally; every later outcome tries again"
    Commit-RunLogOnly "push failed"
  }
}

# Before the first task: main must contain origin/main. Behind -> fast-forward; diverged -> stop.
function Sync-WithOrigin {
  if ($NoPush) { return }
  $env:GIT_TERMINAL_PROMPT = "0"
  $env:GCM_INTERACTIVE = "never"
  $f = Invoke-Git @("fetch", "-q", "origin", "main")
  if ($f.code -ne 0) { throw "run-all: 'git fetch origin main' failed: $($f.out). Fix the remote or credentials, or run with -NoPush." }
  if ((Invoke-Git @("merge-base", "--is-ancestor", "origin/main", "main")).code -eq 0) { return }
  if ((Invoke-Git @("merge-base", "--is-ancestor", "main", "origin/main")).code -eq 0) {
    $m = Invoke-Git @("merge", "-q", "--ff-only", "origin/main")
    if ($m.code -ne 0) { throw "run-all: fast-forward to origin/main failed: $($m.out)" }
    Write-Host "[push] main fast-forwarded to origin/main"
    return
  }
  throw "run-all: main and origin/main have diverged. Merge them by hand (git pull), push, then start the run again."
}

# The sessions test with what is installed in node_modules; CI installs from the lockfiles. So
# before every task each folder with a tracked package-lock.json is brought to its lockfile: when
# the lockfile's SHA-256 is not the one recorded at the last install (node_modules\.bcentral-lock),
# `npm ci` runs in that folder and the hash is recorded. Call on main with a clean tree. Leaves
# $script:npmError empty, or with the reason when an install failed (the caller stops the run).
function Sync-NodeModules([string]$context) {
  $script:npmError = ""
  if ($NoInstall) { return }
  $listed = Invoke-Git @("ls-files", "--", "package-lock.json", "*/package-lock.json")
  if ($listed.code -ne 0) { $script:npmError = "git ls-files failed: $($listed.out)"; return }
  $npm = if ($env:OS -eq "Windows_NT") { "npm.cmd" } else { "npm" }
  $installed = @()
  foreach ($rel in @($listed.out -split "`n" | Where-Object { $_ })) {
    $lock = Join-Path $repo $rel
    if (-not (Test-Path $lock)) { continue }
    $dir = Split-Path -Parent $lock
    $name = if ($rel -eq "package-lock.json") { "the root" } else { ($rel -replace "/package-lock\.json$", "") }
    $want = (Get-FileHash -Algorithm SHA256 -Path $lock).Hash
    $modules = Join-Path $dir "node_modules"
    $mark = Join-Path $modules ".bcentral-lock"
    $have = ""
    if (Test-Path $mark) { $have = ([string](Get-Content -Path $mark -Raw)).Trim() }
    if ($have -eq $want) { continue }
    Write-Host "[npm] ${name}: node_modules is not at its lockfile ($context) - npm ci"
    $out = @()
    $code = 1
    $prev = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    Push-Location $dir
    try {
      $out = & $npm ci --no-audit --no-fund 2>&1 | ForEach-Object { "$_" }
      $code = $LASTEXITCODE
    } finally {
      Pop-Location
      $ErrorActionPreference = $prev
    }
    if ($code -ne 0) {
      $last = (@($out | Where-Object { $_ }) | Select-Object -Last 4) -join " / "
      $script:npmError = "npm ci failed in ${name}: $last"
      return
    }
    if (-not (Test-Path $modules)) { New-Item -ItemType Directory -Path $modules | Out-Null }
    Set-Content -Path $mark -Value $want -Encoding ASCII
    $installed += $name
  }
  if ($installed.Count -gt 0) {
    Write-RunLog "npm ci in $($installed -join ', ') ($context): node_modules was not at the lockfile"
    Commit-RunLog "npm ci"
  }
}

# Leaves main clean after a failed session: leftover work is kept on a branch, never lost,
# never on main.
function Reset-ToCleanMain([string]$id) {
  $current = Get-CurrentBranch
  $dirty = [bool](git -C $repo status --porcelain)
  $stamp = (Get-Date).ToString("yyyyMMdd-HHmmss")
  if ($dirty) {
    if ($current -eq "main") {
      $name = "task/$id-failed-$stamp"
      $n = 1
      while (git -C $repo branch --list $name) { $n++; $name = "task/$id-failed-$stamp-$n" }
      $b = Invoke-Git @("checkout", "-b", $name)
      if ($b.code -ne 0 -or (Get-CurrentBranch) -ne $name) {
        Write-RunLog "STOPPED: could not create $name to keep $id's leftover work: $($b.out)"
        throw "run-all: could not create $name; main is dirty and nothing is committed on it. Fix by hand, then resume with -From."
      }
    }
    Invoke-Git @("add", "-A") | Out-Null
    Invoke-Git @("commit", "-q", "-m", "WIP $id (failed attempt $stamp, kept by run-all)", "--no-verify") | Out-Null
    $kept = Get-CurrentBranch
    Write-RunLog "$id leftover work committed on $kept"
  }
  Checkout-Main "reset after $id"
  if (git -C $repo status --porcelain) { git -C $repo reset -q --hard; git -C $repo clean -fdq }
}

# The failed attempt's task branch is kept, but out of the way, so the retry starts fresh.
function Rename-StaleBranches([string]$id) {
  $stale = git -C $repo branch --list "task/$id-*" --format "%(refname:short)" | Where-Object { $_ -notmatch "-failed-" }
  foreach ($b in $stale) { Invoke-Git @("branch", "-m", $b, "$b-failed-$((Get-Date).ToString('yyyyMMdd-HHmm'))") | Out-Null }
}

function Fail([string]$why, [string]$log, [string]$tmpLog, [int]$minutes, [bool]$credits = $false) {
  return @{ ok = $false; why = $why; log = $log; tmpLog = $tmpLog; minutes = $minutes; credits = $credits }
}

function Invoke-Task([System.IO.FileInfo]$task, [string]$id, [int]$attempt, [string]$previousLog) {
  $taskRel = "tasks\phase-$Phase\$($task.Name)"
  $prompt = "Carry out the task in $taskRel exactly as tasks/RUNBOOK.md says. Read tasks/RUNBOOK.md first, then the task file, in full. This is an unattended run: every dependency listed in the task is already merged on main. Run every verify command in the foreground and wait for it; commit on the task branch before you finish; leave nothing running and nothing uncommitted."
  if ($previousLog) {
    $prompt += " A previous attempt at this task did not finish. Read its session log at $previousLog and any branch named task/$id-* before you start, understand what went wrong, reuse what is right, and finish the task; do not repeat a failed approach blindly."
  }
  $log = Join-Path $reportsDir "$id.attempt$attempt.log"
  $n = 1
  while (Test-Path $log) { $n++; $log = Join-Path $reportsDir "$id.attempt$attempt.$n.log" }
  $tmpLog = Join-Path $tmpDir (Split-Path $log -Leaf)
  $errFile = "$tmpLog.stderr"
  $claudeArgs = @("-p", $prompt, "--permission-mode", "acceptEdits", "--output-format", "json", "--allowedTools") + $AllowedTools
  $taskModel = if ($Model) { $Model } else { Get-TaskModel $task.FullName }
  if ($taskModel) { $claudeArgs += @("--model", $taskModel) }
  foreach ($dir in (Get-TaskAddDirs $task.FullName)) {
    $full = Join-Path $repo $dir
    if (-not (Test-Path $full)) { throw "run-all: $($task.Name) names Add-dir '$dir' but $full does not exist." }
    $claudeArgs += @("--add-dir", $full)
  }
  $started = Get-Date

  $prev = $ErrorActionPreference
  $ErrorActionPreference = "Continue"
  $stdout = & claude @claudeArgs 2>$errFile | ForEach-Object { "$_" }
  $exit = $LASTEXITCODE
  $ErrorActionPreference = $prev

  $minutes = [int]((Get-Date) - $started).TotalMinutes
  $raw = (($stdout | Where-Object { $null -ne $_ }) -join "`n")
  $stderr = ""
  if (Test-Path $errFile) { $stderr = [string](Get-Content $errFile -Raw); Remove-Item $errFile -ErrorAction SilentlyContinue }
  $json = $null
  try { if ($raw.Trim().StartsWith("{")) { $json = $raw | ConvertFrom-Json } } catch { $json = $null }
  $text = $raw
  $header = "# $id attempt $attempt - exit $exit - $minutes min - model $(if ($taskModel) { $taskModel } else { 'default' })"
  if ($json) {
    if ($null -ne $json.result) { $text = [string]$json.result }
    $header += " - session $($json.session_id) - turns $($json.num_turns) - cost USD $($json.total_cost_usd)"
    if ($null -ne $json.modelUsage) { $header += " - models used: $(($json.modelUsage.PSObject.Properties | ForEach-Object { $_.Name }) -join ', ')" }
  }
  Set-Content -Path $tmpLog -Value @($header, "", $text, "", "## stderr", $stderr) -Encoding UTF8
  Write-Host $text

  if (($raw + "`n" + $stderr) -match "out of usage credits|usage limit|rate limit") { return Fail "out of credits" $log $tmpLog $minutes $true }
  if (($raw + "`n" + $stderr) -match "does not support this model|Run 'claude update'") {
    Write-RunLog "STOPPED at ${id}: the Claude Code CLI does not support model '$taskModel' - run 'claude update', then resume with -From $id. $($text.Trim())"
    throw "run-all: the CLI does not support model '$taskModel' (claude update)."
  }
  if ($exit -ne 0) { return Fail "session exited $exit" $log $tmpLog $minutes }
  $report = Join-Path $reportsDir "$id.md"
  if (-not (Test-Path $report)) { return Fail "no report" $log $tmpLog $minutes }
  if ((Get-Content $report -Raw) -match '\*\*Status: stopped') { return Fail "stop report" $log $tmpLog $minutes }
  $taskBranch = git -C $repo branch --list "task/$id-*" --format "%(refname:short)" | Where-Object { $_ -notmatch "-failed-" } | Select-Object -First 1
  if (-not $taskBranch) { return Fail "no task branch" $log $tmpLog $minutes }
  $dirty = git -C $repo status --porcelain
  if ($dirty) { return Fail "uncommitted work left in the tree: $(($dirty | Select-Object -First 5) -join '; ')" $log $tmpLog $minutes }
  $ahead = [int](git -C $repo rev-list --count "main..$taskBranch")
  if ($ahead -lt 1) { return Fail "task branch $taskBranch has no commit ahead of main" $log $tmpLog $minutes }
  $reportRel = "tasks/phase-$Phase/reports/$id.md"
  $tracked = git -C $repo ls-tree -r --name-only $taskBranch -- $reportRel
  if (-not $tracked) { return Fail "report not committed on $taskBranch" $log $tmpLog $minutes }

  Checkout-Main "before merging $taskBranch"
  $m = Invoke-Git @("merge", "--no-ff", $taskBranch, "-m", "Merge $taskBranch")
  if ($m.code -ne 0) {
    Invoke-Git @("merge", "--abort") | Out-Null
    return Fail "merge conflict on $taskBranch" $log $tmpLog $minutes
  }
  $landed = Invoke-Git @("merge-base", "--is-ancestor", $taskBranch, "main")
  if ($landed.code -ne 0) { return Fail "merge of $taskBranch did not land on main" $log $tmpLog $minutes }
  return @{ ok = $true; why = "merged $taskBranch ($(if ($taskModel) { $taskModel } else { 'default model' }))"; log = $log; tmpLog = $tmpLog; minutes = $minutes; credits = $false }
}

$tasks = Get-ChildItem -Path $phaseDir -Filter "P$Phase-*.md" | Sort-Object Name
if ($Only) { $tasks = $tasks | Where-Object { (Get-TaskId $_) -eq $Only } }
if ($From) { $tasks = $tasks | Where-Object { $_.BaseName -ge $From } }
if (-not $tasks) { throw "No task files selected." }

Push-Location $repo
try {
  $branch = git branch --show-current
  if ($branch -ne "main") { throw "Start from main (currently on '$branch')." }
  if (git status --porcelain) { throw "Working tree is not clean; commit or stash first." }
  # Secrets never leave this machine unscanned (SECURITY.md): the hooks in .githooks run
  # gitleaks on every commit and push, the sessions' included.
  if (-not (Get-Command gitleaks -ErrorAction SilentlyContinue)) { throw "gitleaks is not on the PATH (winget install Gitleaks.Gitleaks); the pre-commit and pre-push hooks need it." }
  git config core.hooksPath .githooks
  Sync-WithOrigin

  Write-RunLog "run started: phase $Phase, $($tasks.Count) task file(s), retries $Retries, $(if ($StopOnFailure) { 'stop on failure' } else { 'keep going' }), $(if ($NoPush) { 'no push' } else { 'push after every outcome' })"
  Commit-RunLog "run started"
  $failed = @{}
  $skipped = @{}
  $done = @{}
  $waitedMinutes = 0

  foreach ($task in $tasks) {
    $id = Get-TaskId $task

    if ((Test-OnMain $id) -and -not $Force) { Write-Host "skip $id (already on main)"; $done[$id] = $true; continue }

    if (-not $SkipDependencyCheck) {
      $blocked = @()
      foreach ($dep in (Get-Dependencies $task.FullName)) {
        if ($failed.ContainsKey($dep) -or $skipped.ContainsKey($dep)) { $blocked += $dep; continue }
        if (-not (Test-OnMain $dep)) { $blocked += $dep }
      }
      if ($blocked.Count -gt 0) {
        $skipped[$id] = $true
        Write-RunLog "$id SKIPPED: depends on $($blocked -join ', ') which is not on main"
        Commit-RunLog "$id skipped"
        if ($StopOnFailure) { break }
        continue
      }
    }

    Write-Host "=== $($task.BaseName) ==="
    Assert-OnMain "before $id"
    Sync-NodeModules "before $id" | Out-Null
    if ($script:npmError) {
      Write-RunLog "STOPPED before ${id}: $($script:npmError). Fix it, then resume with -From $id."
      Commit-RunLog "stopped, npm ci failed"
      break
    }
    $result = $null
    $previousLog = ""
    $attempt = 1
    $outOfCredits = $false
    while ($attempt -le (1 + $Retries)) {
      $result = Invoke-Task $task $id $attempt $previousLog
      if ($result.ok) { break }
      if ($result.credits) {
        Reset-ToCleanMain $id
        Rename-StaleBranches $id
        Keep-AttemptLog $result
        Write-RunLog "$id attempt $attempt paused: out of credits after $($result.minutes) min - log: $($result.log)"
        Commit-RunLog "$id paused"
        if ($result.minutes -gt 0) { $previousLog = $result.log }
        if ($waitedMinutes -ge ($CreditWaitMaxHours * 60)) { $outOfCredits = $true; break }
        Write-RunLog "waiting $CreditWaitMinutes min for credits (waited $waitedMinutes min so far, limit $CreditWaitMaxHours h)"
        Start-Sleep -Seconds ($CreditWaitMinutes * 60)
        $waitedMinutes += $CreditWaitMinutes
        continue
      }
      Reset-ToCleanMain $id
      Rename-StaleBranches $id
      Keep-AttemptLog $result
      Write-RunLog "$id attempt $attempt FAILED ($($result.why)) after $($result.minutes) min - log: $($result.log)"
      Commit-RunLog "$id attempt $attempt failed"
      $previousLog = $result.log
      $attempt++
    }

    if ($result.ok) {
      $done[$id] = $true
      Keep-AttemptLog $result
      Write-RunLog "$id OK ($($result.why), $($result.minutes) min)"
      Commit-RunLog "$id OK"
    } elseif ($outOfCredits) {
      Write-RunLog "STOPPED at ${id}: credits did not come back within $CreditWaitMaxHours h. Resume with -From $id."
      Commit-RunLog "stopped, out of credits"
      break
    } else {
      $failed[$id] = $true
      Write-RunLog "$id GIVEN UP after $(1 + $Retries) attempt(s)"
      Commit-RunLog "$id given up"
      if ($StopOnFailure) { break }
    }
  }

  $summary = "run finished: ok $($done.Count), failed $($failed.Count) [$($failed.Keys -join ', ')], skipped $($skipped.Count) [$($skipped.Keys -join ', ')]"
  Write-RunLog $summary
  Commit-RunLog "run finished"
  Write-Host ""
  Write-Host $summary
  if ($script:pushFailing) { Write-Host "NOTE: the last push failed; main is ahead of origin. Push by hand: git push origin main" }
} finally {
  if ($script:pendingRunLog.Count -gt 0) {
    Write-Host "[run-log] writing $($script:pendingRunLog.Count) buffered line(s) to RUN-LOG.md (the repository is not on main; commit or discard it by hand)"
    Flush-RunLog
  }
  Pop-Location
}
