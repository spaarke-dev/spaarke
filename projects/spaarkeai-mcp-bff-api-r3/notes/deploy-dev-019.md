# Deploy to DEV — mcp-r3 (tasks 019, 039, 049)

## Owner go

- 2026-12-14 — the owner, asked "Should I ask the access-control team to deploy build 412bcb7c7b to DEV for these three deploys, or hold off for now?", answered: "You can proceed when ready".
- SHA: `412bcb7c7b` on `work/spaarkeai-mcp-bff-api-r3` (all build tasks 001–044 done; not yet merged to master).
- Route: uac-r2's session runs the deploy with the bff-deploy skill (scripts/Deploy-BffApi.ps1); dev only; no App Service setting change. DEV was held on candidate 79 since 2026-12-12.
- Open before 019: Redis capacity for the draft store (4 h TTL, up to ~42 MB of staged files per draft).

## Request sent to uac-r2

2026-12-14: sent, delivery unconfirmed. 2026-12-22: checked; it never reached uac-r2 (absent from its transcript and notes). Nothing was deployed.

## Superseded 2026-12-22

DEV is on build 95 (e78fd50b83) and master is 802 commits ahead of 412bcb7c7b, so deploying that SHA would regress DEV. The go above covers only that SHA. After the branch is merged with master and the gates pass, a new go is needed for the new SHA.

## New candidate: 7d1f79547d (owner's go 2026-12-22)

Merge of master 481aec134f. Checks on 2026-12-22:
- ArchTests: 3,600 of 3,601 in the full run; the one failure was a guard pinning the old class name. Corrected, then its three guard classes passed (30/30); the full suite was not repeated.
- Sprk.Bff.Api.Tests (MCP, record, email-document, writer-only filter): 16,146 passed, 8 skipped, 18 failed in a run sharing the machine with ArchTests. The log gave no failure reasons. All 18 test methods passed when re-run alone (32/32 cases).
- MCP conformance: exit 0 (MCP_SKIP_WIDGET=1).
- Widgets: record card 202/202. Record create 107/108; the failed timing test passed when re-run alone.
- Not measured: publish size after the merge.

### Owner go and request, 2026-12-22

- The owner, asked "Do you want me to ask the access-control team to deploy build 7d1f79547d to DEV: yes, or hold off?", answered: "Yes, ask them". Covers this SHA on DEV only.
- Request sent to uac-r2 (message ba175c51-34a3-48e2-9991-6de495c6cb0f), confirmed in its transcript the same day; no answer yet.
- Asked: which candidate and whether a PR must merge first; timing against rules-engine task 414's data load (pilot started about 19:40 UTC; not to be interrupted); Redis sizing for drafts; review of the email-document gate port into RecordUpdateService.

### Correction, 2026-12-23

- The 2026-12-22 request was not acted on. It showed in uac-r2's transcript that day, but the app later reported it not accepted, and it is absent from uac-r2's saved transcript and notes. Treat it as lost.
- DEV is on build 97 (edd015abb0) since 13:13Z. 7d1f79547d would regress it; do not deploy that SHA alone.
- uac-r2 is collecting build 98 from work merged to master. Route: merge master here (141 behind; conflicts in CAPABILITY-INDEX.md and RequestMetadataScopeCallerGuardTests.cs), repeat the gates and publish size, open a PR, get the reviews, merge on the owner's go, then join a build. The build needs its own owner go.

## Deploy order, every environment (2026-12-23)

1. The BFF carrying PR 4566 (`3442e94243` or later).
2. Then the Console (`sprk_spaarkeai`) and the two standalone wizard pages (`src/solutions/CreateMatterWizard`, `src/solutions/CreateProjectWizard`).

Why: the rebuilt dialogs link a project and a matter through `PUT /api/v1/child-records/sprk_project/{projectId}/matters/{matterId}`. An older BFF does not have that route. The record is still created, but the link fails and the project is not filed under the matter, because filing runs only after the link.

On DEV, merging to master publishes the Console at once (`.github/workflows/deploy-spaarke-ai.yml`), before any BFF build. A client change that needs a new BFF route merges only after that route is live.

When the link fails, the dialog's warning names only the link, not the missing filing (issue #4588). Until that is fixed, check the filing as well as the link when someone reports the warning.

## DEV, 2026-12-23: Console ahead of the BFF

- 03:55:04Z (24 December): merging PR 4566 published the Console at `3442e94243`. The BFF was build 99 (`d5723217e0`), without the route.
- 04:18:45Z: the release coordinator restored the Console from `35ec5014ab`, byte for byte.
- By its check, no matter or project was created on DEV from 03:55:00Z to 04:19:17Z, so no links need adding.
- Next: build 100 carries PR 4566; the coordinator then publishes the Console again and sends a message when both are live.
