# Security policy

BCentral is a communication desk for a civil preparedness group: the journal it keeps is
personal data, and a box runs on a network with strangers nearby. Security findings are
welcome and are handled first.

## Reporting a vulnerability

Use GitHub's **private vulnerability reporting** on this repository ("Security" → "Report a
vulnerability"). Please do not open a public issue for a vulnerability. You will get an answer within seven days, and a fix or a plan within thirty.

## What is in scope

The hub (`hub/`), the app (`app/`), the box image and agent (`box/`), the deployment
(`deploy/`), the contract (`contract/`) and the GitHub workflows. `docs/security.md` is the
security model; `docs/threat-model.md` lists what is defended and how it is tested.

## Secrets and this repository

Nothing in this repository is a credential. Every token, password or key that appears in
tests, fixtures and examples is fake and contains the words `not-real`. Real credentials live
only on the machine that uses them: `/data/box.env` on a box (mode 600), the internet hub's
environment file, the administrator's own environment for `box-add.sh`. Three layers keep it
so: a pre-commit hook and a pre-push hook running gitleaks on every clone that follows the
runbook, gitleaks and dependency scanning in CI on every push, and GitHub's secret scanning
with push protection on the repository. The secret scan runs on every push to every branch,
including the pushes that carry nothing but run logs and that start no build (`.github/workflows/secrets.yml`). If a real credential ever lands anyway, it is
**rotated first** and purged from history second — a rewrite does not un-leak anything.

## Supported versions

The `main` branch and the latest tagged release.
