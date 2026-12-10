# Deploy log — bff-performance-r1 (task 040)

All times UTC, 2026-12-10. Environment: dev (`spaarkedev1`).

| When | What | Source | Result |
|---|---|---|---|
| 02:28:08 | PR #3999 merged to master (owner asked the coordinator to merge) | merge commit `a575733be4` | — |
| 02:28 | Console `sprk_spaarkeai` (includes Legal Workspace, Document Upload wizard source) auto-deployed by `deploy-spaarke-ai.yml` on the merge push | `a575733be4` | success — **ahead of the BFF** (see below) |
| 04:27:03 | Dev BFF candidate 74 started, through the uac-r2 gate on the owner's go | `7fc6201c40` = live `98b63bd83c` + master `a575733be4` | LIVE + GATE PASS (uac-r2): 4 critical files match, package 44.76 MB, 0 5xx, 0 token failures. Rollback `98b63bd83c` |
| ~04:31 | Wizard code pages via `scripts/Deploy-WizardCodePages.ps1` (owner OK: "Yes, deploy all 14") | work branch at `a575733be4` | UPDATE + publish: `sprk_creatematterwizard`, `sprk_createprojectwizard`, `sprk_createeventwizard`, `sprk_createtodowizard`, `sprk_createworkassignmentwizard`, `sprk_summarizefileswizard`, `sprk_documentuploadwizard`, `sprk_createreportcardwizard`. The script also re-uploaded the committed `sprk_wizard_commands`, `sprk_authredirect.html`, `sprk_authbridge.html` (master content, unchanged). Pages without a local build were skipped |
| 04:33:09 | `CommunicationTimelineSolution` 1.0.12 via `Import-SolutionScoped.ps1` | `0c701cdba3` | solution version 1.0.12, import progress 100 |
| 04:33:48 | `CommunicationTimelineRegardingSolution` 1.0.10 via `Import-SolutionScoped.ps1` | `0c701cdba3` | solution version 1.0.10, import progress 100 |
| 10:25:04 | `CommunicationConversationPanelSolution` 1.18.14 (dev had 1.18.11) via `Import-SolutionScoped.ps1`, owner OK "Yes deploy conversation panel", from the work branch before PR #4040 merged | work branch at `48936d1df5` (task 035 + review fix); also carries master's #3096 shared shell/resolvers (PR #3822) and the 12-05 shared-library rebuild, never before on dev for this panel | solution version 1.18.14, import progress 100; scoped publish (2 web resources), no tenant-wide publish |

## Checks on the built bundles

- The eight wizard pages contain no `index-file` call; the Document Upload wizard keeps exactly one, Find Similar's own index request (owner decision, kept).
- Both timeline bundles contain the modal selector and the visibility handling of the idle/modal poll back-off (task 034).

## Not deployed, on purpose

- `CommunicationConversationPanel`, `CommunicationMessageActions`: they bundle none of the changed code (no `CommunicationTimeline`/`useRegardingPoll`), so a rebuild would deploy nothing new.
- Notepad, Record Family, Record Header, Semantic Search, Document Relationship Viewer, external SPA, Office add-ins: they bundle the shared library but none of the changed paths; they pick the changes up on their next normal deploy.

## The Console went first (02:28 → 04:27)

`deploy-spaarke-ai.yml` deploys the Console to dev on every master push that touches its source trees, so the merge put the client side of task 031 (no `index-file` call) on dev two hours before the BFF that enqueues indexing from the attach endpoint. Documents filed through the Console in that window would have had no search entry. A read-only count found **0** `sprk_document` rows created between 02:28Z and 04:27:03Z, so no backfill was needed (uac-r2 informed). Lesson: a PR that changes the Console's client together with a BFF contract the client relies on reaches dev client-first; order the merge after the BFF deploy, or make the client tolerate the old BFF.
