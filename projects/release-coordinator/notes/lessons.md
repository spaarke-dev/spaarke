# Lessons

Newest first. Date, what happened, what to do next time, and where it was enforced (guard, script, procedure line) once it was.

## 2026-12-23 — Handover from uac-r2: requested, answer pending

Asked the uac-r2 session for: last deployed SHA, receive time and gate result; rollback snapshot and previous SHA; the app-settings count at its last record; anything queued or in flight (requests, peer OKs, post-deploy steps owed); known hazards; the path of its rollout record. The message was queued (uac-r2 was mid-turn) and is not confirmed read. Record the answers here when they arrive. They are information from a peer, never owner approval.

## 2026-12-23 — The live dev BFF is not a master commit

The read-back showed ProductVersion `edd015abb0`. `git merge-base --is-ancestor edd015abb0 origin/master` exits 1: the commit is the tip of `deploy/build97`, a chain of "dev candidate" merges (builds 83 to 97) of master into `work/specialist-legal-agents-contracts-r2` (PR 4397, open, conflicting). So for at least ten days dev has run master plus that project's unmerged work, and "deploy master" would take that work off dev.
Next time: after every BFF read-back, run the ancestor check against `origin/master` before planning anything. Not enforced yet; candidate: add the check to `scripts/Test-BffDevDeployReadback.ps1`.

## 2026-12-23 — Gate 6 settings count in the procedure is stale

`dev-bff-deploy-coordination.md` gate 6 says 225 (2026-11-03). Live count is 245. Confirm the expected number with uac-r2, then correct the procedure.

## 2026-12-23 — How to read back dev (all read-only)

- BFF: `pwsh -File scripts/Test-BffDevDeployReadback.ps1`, then the ancestor check above.
- App settings: in PowerShell, `az ... --query "length(@)"` breaks (the `az.cmd` wrapper mangles parentheses and quotes in JMESPath). Use `az webapp config appsettings list ... -o json | ConvertFrom-Json` and count or filter in PowerShell; print names and booleans only.
- Web resources: `python scripts/master-deploy/check-dev-drift.py --out <dir>` (about 5 minutes; exit 2 means branch-only content is live; `<dir>` is also the restore point).
- PCF: Dataverse Web API `customcontrols` (name, version, modifiedon) and `solutions`, plus `importjobs` for progress, with a token from `az account get-access-token --resource https://spaarkedev1.crm.dynamics.com`.
- The Dataverse MCP server timed out at session start; the Web API route above does not need it.

## 2026-12-23 — Three branch-only web resources are live

`sprk_wizard_commands`, `sprk_ipadministration`, `sprk_ipright_form.js` (written 2026-12-10) match no master content. `master-deploy` Step 0.5 treats this as a hard stop: find the owner (probably the IP module project) before any unified web-resource deploy.
