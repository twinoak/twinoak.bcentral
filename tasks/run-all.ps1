<#
.SYNOPSIS
  Runs every task file in tasks/phase-N/ as its own headless Claude Code session, in order,
  and keeps going past failures.

.EXAMPLE
  .\tasks\run-all.ps1 -Phase 4                 # the whole phase, keep going, one retry per task
  .\tasks\run-all.ps1 -Phase 4 -From P4-05     # resume from a task
  .\tasks\run-all.ps1 -Phase 4 -Only P4-08     # one task
  .\tasks\run-all.ps1 -Phase 4 -StopOnFailure  # the old behaviour
  .\tasks\run-all.ps1 -Phase 4 -Retries 0      # no second attempt

Per task: checks every id in the task file's "Depends on" line has a commit on main whose
subject starts with that id (or a comma-joined list of ids) or is "Merge task/<id>-..."; starts
one session with a short prompt naming the runbook and the task file; on exit 0 with a report
that is not a stop report, merges the task's branch into main with --no-ff. On failure (non-zero
exit, no report, stop report, no branch, merge conflict) it commits any leftover work on a
task/<id>-failed-<stamp> branch, returns main to a clean state, writes the outcome to
tasks/phase-N/RUN-LOG.md, retries once with the failure log in the prompt, and then goes on
to the next task whose dependencies are all on main. Tasks whose dependencies failed or were
skipped are skipped and logged. Session output goes to tasks/phase-N/reports/<id>.log.
#>
param(
  [Parameter(Mandatory = $true)][int]$Phase,
  [string]$From = "",
  [string]$Only = "",
  [string]$Model = "",
  [int]$Retries = 1,
  [switch]$StopOnFailure,
  [switch]$SkipDependencyCheck,
  [switch]$Force,
  [string[]]$AllowedTools = @("Bash(npm:*)", "Bash(npx:*)", "Bash(node:*)", "Bash(git:*)", "Bash(dotnet:*)", "Bash(docker:*)", "Bash(shellcheck:*)", "Bash(python:*)", "Bash(python3:*)")
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
$phaseDir = Join-Path $repo "tasks\phase-$Phase"
$reportsDir = Join-Path $phaseDir "reports"
$runLog = Join-Path $phaseDir "RUN-LOG.md"
if (-not (Test-Path $phaseDir)) { throw "No such phase folder: $phaseDir" }
if (-not (Test-Path $reportsDir)) { New-Item -ItemType Directory -Path $reportsDir | Out-Null }

function Get-TaskId([System.IO.FileInfo]$file) { ($file.BaseName -split "-")[0..1] -join "-" }

function Get-Dependencies([string]$taskFile) {
  $line = Select-String -Path $taskFile -Pattern '^\*\*Depends on:\*\*' | Select-Object -First 1
  if (-not $line) { return @() }
  return [regex]::Matches($line.Line, "P\d+-\d+") | ForEach-Object { $_.Value } | Select-Object -Unique
}

function Test-OnMain([string]$id) {
  $subjects = git -C $repo log main --format=%s
  foreach ($s in $subjects) {
    if ($s -match "^(P\d+-\d+[^,]*,\s*)*$id(?![0-9])") { return $true }
    if ($s -match "^Merge task/$id-") { return $true }
  }
  return $false
}

function Write-RunLog([string]$text) {
  $stamp = (Get-Date).ToString("yyyy-MM-dd HH:mm")
  Add-Content -Path $runLog -Value "- $stamp $text"
  Write-Host "[run-log] $text"
}

# Leaves main clean after a failed session: leftover work is kept on a branch, never lost,
# never on main.
function Reset-ToCleanMain([string]$id) {
  $current = git -C $repo branch --show-current
  $dirty = [bool](git -C $repo status --porcelain)
  $stamp = (Get-Date).ToString("yyyyMMdd-HHmm")
  if ($dirty) {
    if ($current -eq "main") {
      git -C $repo checkout -b "task/$id-failed-$stamp" | Out-Null
    }
    git -C $repo add -A
    git -C $repo commit -q -m "WIP $id (failed attempt $stamp, kept by run-all)" --no-verify
    Write-RunLog "$id leftover work committed on $(git -C $repo branch --show-current)"
  }
  git -C $repo checkout -q main
  if (git -C $repo status --porcelain) { git -C $repo reset -q --hard; git -C $repo clean -fdq }
}

function Invoke-Task([System.IO.FileInfo]$task, [string]$id, [int]$attempt, [string]$previousLog) {
  $taskRel = "tasks\phase-$Phase\$($task.Name)"
  $prompt = "Carry out the task in $taskRel exactly as tasks/RUNBOOK.md says. Read tasks/RUNBOOK.md first, then the task file, in full. This is an unattended run: every dependency listed in the task is already merged on main."
  if ($attempt -gt 1) {
    $prompt += " This is attempt ${attempt}: the previous attempt failed. Read its session log at $previousLog and any branch named task/$id-* before you start, understand what went wrong, and finish the task; do not repeat the failed approach blindly."
  }
  $log = Join-Path $reportsDir "$id.attempt$attempt.log"
  $claudeArgs = @("-p", $prompt, "--permission-mode", "acceptEdits", "--allowedTools") + $AllowedTools
  if ($Model) { $claudeArgs += @("--model", $Model) }
  $started = Get-Date
  & claude @claudeArgs 2>&1 | Tee-Object -FilePath $log
  $exit = $LASTEXITCODE
  $minutes = [int]((Get-Date) - $started).TotalMinutes
  $report = Join-Path $reportsDir "$id.md"
  if ($exit -ne 0) { return @{ ok = $false; why = "session exited $exit"; log = $log; minutes = $minutes } }
  if (-not (Test-Path $report)) { return @{ ok = $false; why = "no report"; log = $log; minutes = $minutes } }
  if ((Get-Content $report -Raw) -match '\*\*Status: stopped') { return @{ ok = $false; why = "stop report"; log = $log; minutes = $minutes } }
  $taskBranch = git -C $repo branch --list "task/$id-*" --format "%(refname:short)" | Where-Object { $_ -notmatch "-failed-" } | Select-Object -First 1
  if (-not $taskBranch) { return @{ ok = $false; why = "no task branch"; log = $log; minutes = $minutes } }
  git -C $repo checkout -q main
  git -C $repo merge --no-ff $taskBranch -m "Merge $taskBranch" 2>&1 | Out-Null
  if ($LASTEXITCODE -ne 0) {
    git -C $repo merge --abort 2>$null
    return @{ ok = $false; why = "merge conflict on $taskBranch"; log = $log; minutes = $minutes }
  }
  return @{ ok = $true; why = "merged $taskBranch"; log = $log; minutes = $minutes }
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

  Write-RunLog "run started: phase $Phase, $($tasks.Count) task file(s), retries $Retries, $(if ($StopOnFailure) { 'stop on failure' } else { 'keep going' })"
  $failed = @{}
  $skipped = @{}
  $done = @{}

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
        if ($StopOnFailure) { break }
        continue
      }
    }

    Write-Host "=== $($task.BaseName) ==="
    $result = $null
    $previousLog = ""
    for ($attempt = 1; $attempt -le (1 + $Retries); $attempt++) {
      $result = Invoke-Task $task $id $attempt $previousLog
      if ($result.ok) { break }
      Write-RunLog "$id attempt $attempt FAILED ($($result.why)) after $($result.minutes) min - log: $($result.log)"
      Reset-ToCleanMain $id
      # The failed attempt's task branch is kept, but out of the way, so the retry starts fresh.
      $stale = git -C $repo branch --list "task/$id-*" --format "%(refname:short)" | Where-Object { $_ -notmatch "-failed-" }
      foreach ($b in $stale) { git -C $repo branch -m $b "$b-failed-$((Get-Date).ToString('yyyyMMdd-HHmm'))" | Out-Null }
      $previousLog = $result.log
    }

    if ($result.ok) {
      $done[$id] = $true
      Write-RunLog "$id OK ($($result.why), $($result.minutes) min)"
    } else {
      $failed[$id] = $true
      Write-RunLog "$id GIVEN UP after $(1 + $Retries) attempt(s)"
      if ($StopOnFailure) { break }
    }
  }

  $summary = "run finished: ok $($done.Count), failed $($failed.Count) [$($failed.Keys -join ', ')], skipped $($skipped.Count) [$($skipped.Keys -join ', ')]"
  Write-RunLog $summary
  Write-Host ""
  Write-Host $summary
} finally {
  Pop-Location
}
