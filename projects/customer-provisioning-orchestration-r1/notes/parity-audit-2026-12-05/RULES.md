# Parity audit — shared rules for every agent (read first)

Question being answered for the owner: "If we created a NEW customer environment today, would it automatically get everything dev (spaarkedev1 + spaarke-bff-dev) has?" You audit ONE dimension and report GAPS: things dev has that a fresh stamp would not get from the automated pipeline.

## What a fresh stamp gets (the "automated" side)
- The L2 control-plane run, handlers H0–H14: `src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers/**` (one folder per handler; `HandlerIds.cs`). Operator procedure: `docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md`. Operator skill: `.claude/skills/provision-environment/SKILL.md`.
- H6 imports ONLY the published canonical **SpaarkeMaster** managed solution (now 1.3.6.0). Its source is `src/dataverse/solutions/SpaarkeMaster/**` (`Other/Solution.xml` lists root components; `Other/Customizations.xml`, `Entities/**`, `WebResources/**`, etc.). Treat that source as exactly what a stamp gets from H6.
- H12a/H12b/H12c seed configuration data; H9 deploys the BFF + app settings; H2a/H2b deploy Bicep (`infra/**`, check for model1/model2 stacks); H3 creates Entra app registrations/permissions.
- **ACME** (`https://spaarke-acme.crm.dynamics.com`) is a real stamp provisioned by this pipeline — use it as EMPIRICAL evidence of what a stamp gets. CAUTION: ACME also has some hand-applied changes (scripts run by an operator on 2026-12-01..04: Set-ThreadFlagFieldSecurity, Set-FieldMappingRuleSyncMode, DocumentPointer backfill setting, Mail.ReadWrite consent, demo data loads via Load-DemoSampleData). So "ACME has it" does not prove automation; check the handler/solution source too.

## Environments
- Dev Dataverse: `https://spaarkedev1.crm.dynamics.com` (unmanaged; SpaarkeMaster solutionid 678e07b0-2c9f-f111-aaad-7ced8ddc4a05).
- ACME Dataverse: `https://spaarke-acme.crm.dynamics.com`.
- Token: `az account get-access-token --resource <url> --query accessToken -o tsv`. Web API `<url>/api/data/v9.2/...`. Use PowerShell for REST (Git Bash breaks on `|` in az queries). Put `-TimeoutSec 60` on every call.
- Repo: read from `C:\tmp\wt-sm136` (a clean checkout; run `git -C C:\tmp\wt-sm136 fetch -q origin master` and read via `git show origin/master:<path>` or the working tree, which equals master 5639990fe7+release; prefer origin/master).

## HARD RULES (violating any is a failure of the audit)
- **READ-ONLY.** No POST/PATCH/PUT/DELETE against Dataverse, Azure, Graph or Entra. No `pac solution import/export` that writes to an environment (export to a local file is NOT allowed either — it creates an async job; use Web API reads). No deploys, no git commits, no git checkout/switch/stash in any worktree, no file writes except your own report file in the scratchpad folder below.
- **Never `az account set`.** Pass `--subscription <id>` on each az command when you need another subscription.
- **Never print secret values or app-setting VALUES.** App settings: compare KEY NAMES only (`--query "[].name"`). Never read Key Vault secret values.
- **Personal data:** do not print names, emails or phone numbers of real people from row data; counts and ids are fine.
- Never run `python3`; if you need Python use `py -3 -I`. Avoid unbounded loops; every wait/loop must be bounded.
- Stay in your dimension; if you notice something in another dimension, list it under "Noticed outside my scope" in one line.

## Report format (write it to your report file AND return it as your final message)
1. **Method** — 3–6 lines: exactly what you compared and how (queries/files), so the result can be re-run.
2. **Gap table** — one row per gap:
   `| # | Item (what dev has) | Fresh stamp gets it? (No / Partly / Only by hand) | Evidence (query result, file:line, ACME state) | Where it should come from (SpaarkeMaster / H-handler / Bicep / seed / guide step) | User-visible effect on a stamp | Existing issue # if any |`
   Existing issues to cross-check (open, label customer-provisioning-orchestration-r1): `gh issue list --label customer-provisioning-orchestration-r1 --state open --limit 100`. Don't re-report one as new; cite it.
3. **Not gaps (checked, OK)** — short list, so the owner sees coverage.
4. **Dev-only by design** — things on dev that a customer must NOT get (test solutions, dev tooling, operator-only markers) — list them separately with the reason.
5. **Confidence + what you could not check.**
Be concrete and terse. No recommendations essay. Max ~120 lines.

Scratchpad folder for your report: `C:\Users\RALPHS~1\AppData\Local\Temp\claude\421fc83de4eb0bba\66c4cb22-dd08-4b5a-8cff-60f24d95a72b\scratchpad\parity\`
