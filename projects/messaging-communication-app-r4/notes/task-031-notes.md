# Task 031 — dev ACS removal: notes

## Step 1 — on master and deployed (2026-12-12)
- 022, 023 and 024 are on master; 023+024 merged as #4181 (`b03da87a4c`).
- Deployed by uac-r2 as dev candidate 80 (master `8599517c8b`, contains `b03da87a4c`): LIVE on `spaarke-bff-dev` 17:31:59Z, 30-minute gate PASS. Restarted twice later for field-mapping's DI-045 check; back on build 80 with normal settings at 21:53:22Z.

## Step 2 — Message send on dev before deletion: NOT YET VERIFIED
- 2026-12-12: uac-r2 is deploying candidate 81 (master `e919ae9070`, includes #4219 merged as `447c149ce8`). Hold live dev tests until its LIVE notice; the send check then runs against build 81.
- Candidate 81 LIVE on dev since 03:31:55Z, health OK (uac-r2); its gate result is due ~04:02Z. Live tests may resume.
- Candidate 81 GATE PASS (uac-r2): 03:31:55Z–04:02Z, 0 5xx, no EventId 5430 events. This shows no failures, not that a Message was sent; step 2 still needs a confirmed send.
- **2026-12-13, owner on build 81: PASS.** A message sent from the external SPA was received in Spaarke, and a message sent from Spaarke was received in the SPA. Internal-only messages are not shown in the SPA (correct). Found: the SPA shows messages without threads; it should match the conversation PCF → filed #4236 (D10), outside r4 scope.

## Before listing (acceptance: only the deleted item may differ)
- `notes/task-031-rg-before.txt`: 13 resource ids in `rg-spaarke-dev`, taken 2026-12-13T04:22:00Z.
- Not verified from this session: the dev BFF's Application Insights (`spe-insights-dev-67e2xz`, `spe-infrastructure-westus2`) needs the `application-insights` Azure CLI extension, which is not installed. Installing it needs the owner's OK. Alternative: the owner sends a test Message in the Console on dev.

## Step 3 — read-only listing (2026-12-12, subscription `484bc857-3802-427f-9ea5-ca47b43db0f0`)
| What | Found |
|---|---|
| ACS resource | `/subscriptions/484bc857-3802-427f-9ea5-ca47b43db0f0/resourceGroups/rg-spaarke-dev/providers/Microsoft.Communication/CommunicationServices/spaarke-acs-dev` — the only ACS resource and the only resource named *acs* in the subscription |
| Event Grid subscription | **None.** No event subscription on the ACS resource, and no Event Grid system topic of any type anywhere in the subscription. Earlier notes (uac-r2, 2026-12-12) said one still targeted the retired route; it no longer exists. |
| Role assignment on ACS | `4bf2eb53-c79a-41a0-8d4a-bfc14f30f99e`: "Communication and Email Service Owner" for principal `9fd47efb-7962-492b-ac44-e5ccd0268ebb` (app id `5967251e-171c-46fe-a6c2-ef843c90309d`), scoped to the ACS resource. It goes with the resource. |
| BFF app setting | `Communication__Acs__Endpoint` still set on `spaarke-bff-dev`; build 80 no longer reads it. Removing it restarts the app, so it goes through uac-r2. |

The assessment (`acs-transport-assessment.md` §5 row 5) also lists the system topic, a dead-letter container, the role assignment and the `Communication__Acs__*` settings; the POML lists only the ACS resource and the Event Grid subscription.

## Owner go
- 2026-12-12: owner "yes proceed with task 031" (go in principle). The POML needs the go to name the exact resource ids; asked.
- **2026-12-13: owner "Yes, delete spaarke-acs-dev"** (after the dev send check passed).

## Step 4 — deletion
- 2026-12-13T04:26:30Z: `az resource delete --ids .../Microsoft.Communication/CommunicationServices/spaarke-acs-dev`, exit 0. Nothing else was deleted. There was no Event Grid subscription to delete (see step 3).

## Step 5 — verification
- `az resource show` on the id: ResourceNotFound (04:26Z).
- Event Grid system topics in the subscription: 0.
- The resource list and role assignment `4bf2eb53-…` still showed the resource at 04:26:56Z (list lag).
- **04:42:19Z: verified gone.** 0 Communication or Event Grid resources in the subscription; role assignment `4bf2eb53-…` gone with its scope; `rg-spaarke-dev` 13 → 12, and the before/after diff (`task-031-rg-before.txt` vs `task-031-rg-after.txt`) shows only `spaarke-acs-dev` removed. No other resource changed.
- Leftover: app setting `Communication__Acs__Endpoint` on `spaarke-bff-dev` (unused since build 80). Removing it restarts the app, so it was handed to uac-r2 for its next deploy. uac-r2 confirmed: it is the only `Communication__Acs*` setting, and it goes with the candidate-82 deploy under the owner's go.
- Deviation: an earlier background poll was broken (cmd quoting of `length(@)`), so it checked nothing; the 04:42Z check replaced it.
- **2026-12-13, owner: a Message send between the SPA and Spaarke on dev after the deletion works** (acceptance criterion 4, Success Criterion 7).

## Acceptance criteria
1. Deploy and SHA recorded (#4181 `b03da87a4c` in candidate 80; candidate 81 `e919ae9070` live during the checks); Message sends on dev before deletion — owner, build 81. ✅
2. Owner's go naming the resource recorded before deletion ("Yes, delete spaarke-acs-dev"). ✅
3. Read-only queries after deletion show ACS gone; the Event Grid subscription did not exist (checked before deletion). ✅
4. A Message sends on dev after deletion — owner. ✅
5. Negative: `rg-spaarke-dev` before/after differs only by `spaarke-acs-dev`. ✅

## Out-of-scope items found
- #4236 (D10): the external SPA lists messages without threads; it should match the conversation PCF.
- `Communication__Acs__Endpoint` on `spaarke-bff-dev`: removed by uac-r2 before the candidate-82 deploy (`6f3618bc63`, LIVE 06:48:10Z, 2026-12-13). Read-only check here: 0 ACS or Event Grid settings left.

rework: none task 031
