# BFF Emergency Deploy Procedure

> **Last Updated**: 2026-12-27
> **Last Reviewed**: 2026-12-28
> **Owner**: ralph.schroeder@hotmail.com (project owner; sole approver)
> **Scope**: Deploying the BFF API (`src/server/api/Sprk.Bff.Api`) to production under a declared emergency, bypassing the standard CI gate (`Build & Test (Debug)`, `Build & Test (Release)`, `Code Quality`).
>
> **Authority**: This document IS the emergency path. It replaced the `skip-tests` input of the workflow `deploy-bff-api.yml` (input removed per FR-10 / D-02 of project `sdap-bff.api-test-suite-repair`; the workflow itself was deleted 2026-12-27, because its production App Service was decommissioned on 2026-08-31).
>
> **Related**:
> - Root [`CLAUDE.md`](../../CLAUDE.md) §10 — BFF Hygiene (binding governance)
> - [`.claude/constraints/bff-extensions.md`](../../.claude/constraints/bff-extensions.md) — BFF pre-merge checklist
> - [`projects/sdap-bff.api-test-suite-repair/spec.md`](../../projects/sdap-bff.api-test-suite-repair/spec.md) FR-11
> - [`projects/sdap-bff.api-test-suite-repair/decisions/D-02-ci-gate-strict.md`](../../projects/sdap-bff.api-test-suite-repair/decisions/D-02-ci-gate-strict.md)
> - ADR-029 — BFF Publish Hygiene

---

## Purpose

The BFF API CI gate is enforced for administrators (`enforce_admins: true` on the 3 required status checks). Casual bypass is intentionally removed. **This procedure is the only sanctioned path to deploy the BFF when the CI gate cannot be made to pass in the time the situation requires.** It exists for true emergencies — not for "tests are flaky" or "we don't have time this sprint."

---

## When emergency deploy is justified

An emergency deploy MAY be declared if and only if **at least one** of the following is true:

- **(a) Security CVE actively exploited** — a known CVE affecting Spaarke's BFF surface is being exploited in the wild or in this tenant, and the fix is ready to ship.
- **(b) Production outage requiring rollback** — the BFF is degraded or down in production, a known-good prior commit exists, and reverting it restores service.
- **(c) Data-integrity incident** — the BFF is producing or persisting incorrect data with downstream contamination risk, and the fix or revert must ship before the next normal-process PR could complete.

**Explicitly NOT acceptable** (any one of these disqualifies an emergency declaration):

- "Tests are broken and we don't want to fix them this sprint."
- "The fix is small / obviously correct."
- "CI is slow today."
- "The release timeline slipped."

If the situation does not match (a)/(b)/(c), the answer is to repair the failing CI checks via normal process — no exceptions.

---

## Approver allowlist

| Role | Approver | Contact |
|---|---|---|
| Project owner (sole approver) | ralph.schroeder@hotmail.com | — |

**Backup approver**: currently NONE. If the project owner is unavailable, emergency deploy CANNOT proceed via this procedure. (Owner-unavailability is an unresolved question per [`projects/sdap-bff.api-test-suite-repair/spec.md`](../../projects/sdap-bff.api-test-suite-repair/spec.md) Unresolved Questions. Revisit after the first emergency surfaces the gap.)

Approval MUST be recorded as a comment on the incident issue (see template below) — verbal/Teams/email approvals do not satisfy this procedure.

---

## Procedure

1. **Declare the incident** — open a GitHub issue using the [incident-issue template](#incident-issue-template) below. Label: `bff-emergency`. The issue is the primary audit record.
2. **Obtain owner approval** — the project owner adds a comment to the issue with the literal text: `Approved: emergency deploy authorized — <reason summary>`. No other approver is accepted.
3. **Deploy via canonical path** — production is each customer's own environment; there is no shared production BFF. Every route below, the swap back included, needs the owner's approval (step 2) for that customer environment; the release coordinator prepares the route but does not decide it ([`release-coordination.md`](release-coordination.md)). Choose the first route that fits.
   - **Go back to the previous version** — while nothing was deployed to that customer since, the staging slot still holds it. **First check that going back is allowed**: some builds must not be followed by an older one once they have stored data or the database package was updated. Read the rollback limits in the release's row in [`SPAARKE-SOLUTION-RELEASE-PROCESS.md`](SPAARKE-SOLUTION-RELEASE-PROCESS.md) and ask the release coordinator; if going back is not allowed, ship a fix instead. Swap back: `az webapp deployment slot swap --subscription <customer subscription> --resource-group <customer rg> --name <customer app> --slot staging --target-slot production`. Then follow §12.6 of the [customer deployment guide](../guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md) (re-check the Key Vault reference identity).
   - **Ship a fix, or an older build** — the commit must be on `master`: `gh workflow run publish-bff-artifact.yml --ref master -f publish=true -f sha=<full SHA>`. Then start an upgrade run for the customer (`/provision-environment`); its H9 step deploys the build through the staging slot. Set `buildId` in the intake to the build just published, so H9 refuses if another one was published in between. This is not an API-only deploy: the run goes through the whole sequence, and H6 also imports the newest published SpaarkeMaster when the customer has an older one (over an hour in the last rehearsal; it never imports an older version). The same rollback limits apply to an older build. The published build is also what every other customer's next run gets, so publish a good build again afterwards if this one is temporary.
   - **The publish workflow refuses the build because a gate is red** — only then run [`scripts/Deploy-BffApi.ps1`](../../scripts/Deploy-BffApi.ps1) from a checkout of the exact commit, with `-Environment production` (the default is dev, and the production safeguards depend on it), `-UseSlotDeploy` and the customer's `-ResourceGroupName` and `-AppServiceName`. It deploys to the Azure CLI's current subscription: select the customer's first.
   - Going back to an earlier version has not been rehearsed on a live customer environment. Check `/healthz` and `/ping` after each step.

   Do NOT re-introduce, re-implement, or replicate the removed `skip-tests` workflow_dispatch input. Do NOT temporarily relax `enforce_admins` on master branch protection. Do NOT push a hotfix that disables the gate.
4. **File the follow-up-fix issue** — within 1 business day of the deploy, open a follow-up GitHub issue (see [5-business-day clause](#5-business-day-follow-up-fix-clause) below). Link it from the incident issue.
5. **Close the incident issue** — only after the deploy is verified healthy AND the follow-up-fix issue has been filed and linked.

---

## 5-business-day follow-up-fix clause

Every emergency deploy MUST be followed by a remediation issue:

- **Label**: `bff-emergency-followup`
- **Due**: 5 business days from the emergency deploy timestamp
- **Scope**: the follow-up MUST close the test gap or process failure that made the emergency necessary. Examples: add the missing test that would have caught the CVE; repair the failing tests that blocked the normal-process PR; restore the CI gate to green for the deployed commit.
- **Owner**: the project owner is responsible for ensuring the follow-up closes on time. If it slips past 5 business days, the project owner files a `process-debt` ledger entry explaining why.

The intent is asymmetric: the emergency procedure is fast (one approval + one deploy), but the follow-up obligation is firm. This keeps the casual-bypass pattern from re-emerging.

---

## Incident-issue template

Open a GitHub issue with this body (copy verbatim, fill in fields):

```markdown
# BFF Emergency Deploy — <one-line incident description>

**Severity**: <P0 — outage | P1 — security | P1 — data integrity>

**Impact**:
<who is affected, what is broken, scope (tenants/users/data)>

**Justification** (matches "When emergency deploy is justified"):
- [ ] (a) Security CVE actively exploited
- [ ] (b) Production outage requiring rollback
- [ ] (c) Data-integrity incident

<paragraph: specific facts establishing the justification>

**Approver**: ralph.schroeder@hotmail.com
**Approval timestamp**: <UTC ISO-8601>
**Approval comment link**: <link to the "Approved:" comment on this issue>

**Deploy details**:
- Commit SHA deployed: <full SHA>
- Deploy timestamp (UTC): <ISO-8601>
- Deployed via: <swap back | publish-bff-artifact.yml + provisioning run id | scripts/Deploy-BffApi.ps1>
- CI gate status at time of deploy: <which check(s) red>

**Follow-up-fix issue**: <link — filed within 1 business day, due 5 business days>

**Labels**: `bff-emergency`
```

The follow-up-fix issue should be labeled `bff-emergency-followup` and reference this incident issue.

---

## Maintenance

Any change to the [Approver allowlist](#approver-allowlist) (adding a backup approver, transferring ownership) MUST update this file in a normal-process PR AND be announced in the `spaarke-dev` repository (a pinned discussion or repo announcement). Do not change the allowlist via emergency deploy — the allowlist itself is never an emergency.

Any change to the [When emergency deploy is justified](#when-emergency-deploy-is-justified) criteria requires owner sign-off AND an update to [`projects/sdap-bff.api-test-suite-repair/decisions/D-02-ci-gate-strict.md`](../../projects/sdap-bff.api-test-suite-repair/decisions/D-02-ci-gate-strict.md) reassessment-trigger section.

---

## References

- Root [`CLAUDE.md`](../../CLAUDE.md) §10 — BFF Hygiene (binding governance; task 084 of project `sdap-bff.api-test-suite-repair` updates §10 to point to this document)
- [`.claude/constraints/bff-extensions.md`](../../.claude/constraints/bff-extensions.md) — BFF pre-merge checklist
- [`projects/sdap-bff.api-test-suite-repair/spec.md`](../../projects/sdap-bff.api-test-suite-repair/spec.md) — FR-11 (emergency procedure requirement)
- [`projects/sdap-bff.api-test-suite-repair/decisions/D-02-ci-gate-strict.md`](../../projects/sdap-bff.api-test-suite-repair/decisions/D-02-ci-gate-strict.md) — D-02 locked decision (CI gate strict)
- [`.claude/adr/ADR-029-bff-publish-hygiene.md`](../../.claude/adr/ADR-029-bff-publish-hygiene.md) — ADR-029 (related size-baseline ratchet; informational)
