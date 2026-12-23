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
