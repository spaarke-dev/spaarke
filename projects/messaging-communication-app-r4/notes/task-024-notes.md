# Task 024 notes: remove ACS from provisioning (FR-16 infra)

Date: 2026-12-11. Branch work/messaging-communication-app-r4. Nothing committed; no Azure call, deployment or what-if.

## Escalation check (POML trigger)

Searched the whole repo (excluding `projects/`) for `deployAcsMessaging`, `acsDataLocation`, `acsWebhookEndpointUrl`, `acsResourceName`, `acsDeadLetter*`, `acsMessagingDeployed`, `acsResourceId`, `acsHostName`, `acsSystemTopicName`, `acsEventSubscriptionName`, `acs-communication`. Hits outside `customer.bicep`, `customer.json` and the module itself: ADR-046 prose, the naming-convention and inventory docs, a comment in `storage-account.bicep`, and the BFF files task 023 deletes (`AcsProvisioningOptions.cs`, `AcsProvisioningPlan.cs` comments). No intake key, handler, `.bicepparam` or environment parameter file sets any ACS parameter. Trigger not hit.

## Files changed

Infrastructure
- `infrastructure/bicep/customer.bicep`: removed params `deployAcsMessaging`, `acsDataLocation`, `acsWebhookEndpointUrl`; vars `acsResourceName`, `acsDeadLetterContainerName`; `module acsCommunication`; the six `acs*` outputs; the dead-letter comment on the storage module. `baseStorageContainers` + `effectiveStorageContainers` collapsed to one `effectiveStorageContainers = union(storageContainers, bffBlobContainerNames)` (identical value when messaging was off, which is the only state any stamp ever had), so the `containers:` line is unchanged.
- `infrastructure/bicep/modules/acs-communication.bicep`: deleted (`git rm`, so the deletion is staged; nothing committed).
- `infrastructure/bicep/customer.json`: regenerated (below).
- Comment-only: `modules/storage-account.bicep` (dead-letter writer pointer), `customer-policy.bicep` (ACS `global` region note), `modules/controlplane-subscription-rbac.bicep` ("ACS grants"), `platform.bicep` (topology list).
- `scripts/provisioning-prereqs/prereqs.yaml`: PRQ-S-03 recipe and rationale drop EventGrid/Communication; `manifest_version` 17 to 18, `last_updated` 2026-12-11, v18 header note.

Provisioning code and tests
- `src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers/SubscriptionReadiness/SubscriptionReadinessOptions.cs`: removed `Microsoft.EventGrid` and `Microsoft.Communication` from `RequiredResourceProviders` and the header comment.
- `src/server/services/Sprk.Provisioning.ControlPlane.Tests/Handlers/H1SubscriptionReadinessHandlerTests.cs`: edited the expected-list test; added `DefaultRequiredResourceProviders_ExcludeTheRetiredAcsNamespaces`.
- Comment-only: `ArmStampKeylessVerifier.cs:11` (exclusion list), `ArmDeploymentRunner.cs:40` (historical note, kept as history and marked "since retired"). The `Microsoft.EventGrid/topics` rule at `ArmStampKeylessVerifier.cs:63` is generic and stays (assessment §6.3 item 5 allowed either).
- `tests/scripts/Prereqs-Recipes.Tests.ps1:192-193`: per-namespace loop no longer lists EventGrid or Communication.
- `tests/Spaarke.ArchTests/CustomerStampKeylessTemplateTests.cs`: removed `EventGridDeadLetter_UsesResourceIdentity` and the Communication exclusion in the class remarks (assessment §5.2).

Docs
- `docs/architecture/SPAARKE-ENVIRONMENT-RESOURCE-INVENTORY.md`: ACS messaging + Event Grid row deleted.
- `docs/architecture/AZURE-RESOURCE-NAMING-CONVENTION.md`: SignalR row no longer lists ACS or `acsResourceName`.
- `docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md` (keyless paragraph), `docs/guides/PROVISIONING-PREREQUISITES.md` (change note + PRQ-S-03 row).

## Event Grid decision: removed

Event Grid had one user in the stamp, the ACS module. Evidence: (1) `git grep -i eventgrid` over `infrastructure/**` and `src/server/services/**` finds only that module, key-vault.bicep comments about a future idea, and the generic verifier rule; (2) the regenerated `customer.json` contains zero `EventGrid` or `Communication` strings; (3) Pester's parity test derives the deployed namespaces from `customer.bicep` plus every composed module and compares them with PRQ-S-03, and it passes with EventGrid gone, so no composed module deploys it. `src/server/api` has no Event Grid use apart from the ACS ingress that task 023 deletes.

## Tests retired and added (ADR-038)

- Retired `EventGridDeadLetter_UsesResourceIdentity` (KEEP path `Spaarke.ArchTests`). Amendment A1: a fitness function retires only when its invariant's owner retires it. The invariant ("Event Grid dead-letters keyless") exists only because the ACS module deployed an Event Grid subscription; the owner's 2026-12-07 confirmation of the assessment (§5.2 names this test and says the confirmation is the retirement) is that act. Amendment A3 (orphan): subject deleted, not moved; behaviour does not continue elsewhere; no other test depends on it. The test would fail against the new template (asserts at least one Event Grid subscription), so it could not stay.
- Edited (not retired): H1 expected-list test, Pester per-namespace test.
- Added: `DefaultRequiredResourceProviders_ExcludeTheRetiredAcsNamespaces` (must-not-fire; fails against the old list, passes now).
- Left in place, decision for the owner: `DeadLetter_NegativeControl` and the private `DeadLetterViolations` helper in `CustomerStampKeylessTemplateTests.cs` now have no production-facing rule (the control only exercises the helper). The assessment lists only the one test and the exclusion, and the brief says remove only what the assessment lists, so I kept them. Safe to delete in a follow-up if the owner agrees the invariant is gone for good.

## customer.json regeneration

Command (from `infrastructure/bicep/`, Bicep CLI 0.46.1, the same version as the committed file's metadata): `az bicep build --file customer.bicep --outfile customer.json`. Built once to a temp file and once into place; `cmp` identical. Diff versus HEAD: 4 insertions, about 280 deletions, all ACS parameters/var/module deployment/outputs plus the renamed container variable and changed template hashes. Other parameters unchanged (checked the diff for non-ACS removals: only `baseStorageContainers` renamed to `effectiveStorageContainers`).

## Grep result

`git grep -iE "Microsoft\.Communication|acs-communication|deployAcsMessaging"` over `infrastructure/`, `src/server/services/`, `scripts/`, `tests/scripts/`: zero matches in functional content. The only hits are my own explanatory text: the v18 note in `prereqs.yaml:38` and the must-not-fire test (`H1SubscriptionReadinessHandlerTests.cs:66,80,82`), which has to name the strings it forbids. `infrastructure/**` alone: zero.

## Test results

- `dotnet test src/server/services/Sprk.Provisioning.ControlPlane.Tests`: Passed 5176, Failed 0, Skipped 1 (pre-existing skip, `T5SlotMiKvRbacTrapProbeTests`).
- `dotnet test tests/Spaarke.ArchTests/ --filter FullyQualifiedName~CustomerStampKeylessTemplateTests`: Passed 45, Failed 0.
- Pester `tests/scripts/Prereqs-Recipes.Tests.ps1` (Pester 3.4.0, because the file uses the v3 `Should Be` syntax; about 25 minutes, one shell per recipe): Passed 102, Failed 0, Skipped 0. This includes the two PRQ-S-03 parity tests (recipe list equals the namespaces `customer.bicep` and its composed modules deploy; recipe list equals H1's list minus Microsoft.ManagedServices), which is the check that Event Grid has no other user. The run's exit code was 1 only because the last pipeline statement in my wrapper returned no rows. A second, duplicate run was started at the coordinator's request and was not needed.
- Before/after proof for the new H1 test: the old `RequiredResourceProviders` list contained both `Microsoft.EventGrid` and `Microsoft.Communication` (SubscriptionReadinessOptions.cs:76,78 at HEAD), so `ExcludeTheRetiredAcsNamespaces` fails on it by construction. I did not swap the old file back in because the Pester run was reading that file at the time.

## Follow-ups (not done: outside 024 or outside the assessment list)

- `.claude/**` is off limits to sub-agents; stale ACS wording to be fixed by the main session: grep `.claude/` for `deployAcsMessaging`, `acs-communication`, `Microsoft.Communication` (not searched in depth).
- `DeadLetter_NegativeControl` / `DeadLetterViolations` decision (above).
- `docs/adr/ADR-046-acs-messaging-channel.md:65` still says provisioning leaves `deployAcsMessaging` false; this is task 021's amendment text, not edited here.
- Live resources (`spaarke-acs-dev`, its Event Grid topic/subscription, `Communication__Acs__*` settings) are task 031 with the owner's go.
- Existing stamps never had the module (assessment S5), so no teardown outside dev.

## Items for customer-provisioning-orchestration-r1 to review (assessment §6.3)

1. `customer.bicep`: the three params, `acsResourceName`, `acsDeadLetterContainerName` + `effectiveStorageContainers` (now a single union), the `acsCommunication` module, the six outputs, the storage comment.
2. `customer.json` regenerated with `az bicep build`. No H2a output consumer reads the six `acs*` outputs (grep of `src/server/services`: none).
3. `modules/acs-communication.bicep` deleted; `storage-account.bicep` comment.
4. `SubscriptionReadinessOptions.cs`, `H1SubscriptionReadinessHandlerTests.cs`, `Prereqs-Recipes.Tests.ps1`, `prereqs.yaml` PRQ-S-03 (manifest_version 18), `PROVISIONING-PREREQUISITES.md`.
5. `CustomerStampKeylessTemplateTests.cs` (test and exclusion removed); `ArmStampKeylessVerifier.cs` comment (the generic `EventGrid/topics` rule kept).
6. Inventory, naming-convention and deployment-guide docs; `ArmDeploymentRunner.cs` comment.
7. Existing stamps: none has the module, so nothing to tear down outside dev.

Review request: to be sent by the main session.

## Review (main session, 2026-12-11)

Adversarial review (Opus, one pass) classed the leftover `DeadLetter_NegativeControl` + `DeadLetterViolations` as F3: with the real-template rule retired it only tests its own helper and cannot fail on any production change (a detached test, tests/CLAUDE.md). Main session deleted both. The review also rebuilt customer.bicep and compared it with customer.json: identical apart from version/hash lines. No other finding on 024.
