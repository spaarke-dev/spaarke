# Task 018 notes: onboarding job, identity and staging Bicep

Status 2026-12-08: modules, `customer.bicep` wiring and compiled `customer.json` done and verified offline. NOT run (run brief: no Azure call): the two what-ifs, and the message to customer-provisioning-orchestration-r1. Status is `🔄 [wip]` until the owner OKs those (below). Nothing was deployed.

## What was built

- `infrastructure/bicep/modules/onboarding-job.bicep`: managed environment (Consumption) + diagnostic setting to Log Analytics + ONE Container Apps Job, `triggerType: 'Manual'` (`manualTriggerConfig` parallelism 1), `replicaRetryLimit: 0`, `replicaTimeout` parameter (default 43200 s), CPU `2.0` / memory `4Gi` parameters, no ingress. Created only when `image` is non-empty. Own AcrPull branch (local registry only), same as the intake module. No Service Bus, no queues, no BFF principal.
- `infrastructure/bicep/modules/onboarding-staging-storage.bicep`: private container `onboarding-staging` in the existing stamp account and ONE container-scope Storage Blob Data Contributor assignment, for the job identity only. No `managementPolicies` resource.
- `infrastructure/bicep/customer.bicep`: params `deployOnboardingJob` (false), `onboardingJobImage`, `onboardingJobRegistryLoginServer`, `onboardingJobRegistryName`, `onboardingJobGrantAcrPull`, `onboardingDataverseServiceUrl`; module `uamiOnboardingJob` (name `mi-spaarke-{customerId}-{env}-onboarding-job`), `onboardingStagingStorage`, `onboardingJob` (environment `sprk-{customerId}-{env}-onb-cae`, job `sprk-{customerId}-{env}-onb-job`, 32-character job-name limit respected: 8-character suffix, shorter than the intake job's); outputs below. `customer.json` recompiled.
- `notes/dev-onboarding-job.bicep`: dev-only wrapper for task 022 (see "Live steps").

## Job environment variables (match `Sprk.Onboarding.Job`)

| Variable | Value | Read by |
|---|---|---|
| `AZURE_CLIENT_ID` | job identity client id | `OnboardingJobModule` (`ManagedIdentityClientId`) |
| `Dataverse__ServiceUrl` | `onboardingDataverseServiceUrl`; NOT set when empty | `OnboardingJobModule` (`DataverseServiceUrl`) |
| `Dataverse__EnableAffinityCookie` | `false` | task 014 (nothing reads it yet on this branch) |
| `Onboarding__StageTimeoutMinutes` | `stageTimeoutMinutes` (660) | `OnboardingJobOptions.StageTimeoutMinutes` |
| `Onboarding__StagingBlobEndpoint` | `https://{account}.blob.core.windows.net` | NOT read yet: the staging tasks add the option |
| `Onboarding__StagingContainer` | `onboarding-staging` | NOT read yet: same |
| `APPLICATIONINSIGHTS_CONNECTION_STRING` | Job secret, `secretRef` | `OnboardingJobModule.IsTelemetryConfigured` |

No customer value, no secret in a plain variable. The two staging variables use the `Onboarding__` section because that is where `OnboardingJobOptions` binds; the task that adds blob staging should add `StagingBlobEndpoint` and `StagingContainer` to `OnboardingJobOptions` with these exact keys.

## Deviations and decisions

1. **Output count: two, not five** (revised 2026-12-08 with provisioning-r1: the job and environment names were dropped as well, so `customer.bicep` lands at 62 of 64; both names follow the convention `sprk-{customerId}-{env}-onb-cae` / `-onb-job`). Original reasoning: ARM limits a template to 64 outputs; `customer.bicep` had 60 and Bicep's `max-outputs` rule is an error. The POML lists five (job name, environment name, identity object id, client id, staging container name). Emitted: `onboardingJobName`, `onboardingJobEnvironmentName`, `onboardingJobIdentityObjectId`, `onboardingJobIdentityClientId` (all empty strings when off). Dropped: the staging container name (a fixed module default, `onboarding-staging`, already passed to the job; provisioning does not need it) and an `onboardingJobDeployed` flag. If provisioning needs the container name as an output, an unused existing output must be retired first; that is provisioning-r1's file.
2. **Dataverse URL is a new `customer.bicep` parameter** (`onboardingDataverseServiceUrl`). `customer.bicep` carries no Dataverse URL (the BFF's comes from H4b app settings). Provisioning must pass it, or the job can start only `noop`.
3. **`Onboarding__StageTimeoutMinutes` is passed (660)**, beyond the POML list. The job's own default cap is 360 minutes, which would end every long stage at 6 hours inside a 12-hour replica timeout. 660 leaves 1 hour of headroom so a stage ends with a logged timeout and a result instead of a platform kill. Parameter `stageTimeoutMinutes`, 1..1440.
4. **No `maxValue` on `replicaTimeoutSeconds`.** The POML escalation (platform rejects 12 h) can only be tested by a deployment or what-if. Documented in the live steps; if ARM rejects 43200, STOP and report the maximum.
5. **Group-scope what-if is not possible against `customer.bicep`**: it is `targetScope = 'subscription'`, and the shared dev environment is not a `customer.bicep` stamp (hand-built resource groups; the intake spike used a wrapper). The what-if therefore runs on `notes/dev-onboarding-job.bicep` at subscription scope (as the intake spike did), plus an offline check of the compiled template (below).
6. Environment and job are placed in `rg-spaarke-dev` on dev (next to the BFF), not `SharePointEmbedded`: the intake job sits there only because its module creates queues on a namespace in that group.

## Evidence (offline)

- `az bicep build`: both modules clean (no diagnostics); `customer.bicep` carries exactly the seven diagnostics it had before (`acs-communication.bicep` secure-value, `kv-secrets.generated.bicep` quoted-property, `customer.bicep` unnecessary-dependsOn, five BCP318 on the intake `?.outputs`); the BCP318 line numbers moved with the inserted text. No new warning. `dev-onboarding-job.bicep` clean. Bicep CLI 0.46.1.
- Flag-off inertness, from the compiled JSON compared with a compile of `HEAD` (`HEAD` `customer.json` equals a fresh compile of `HEAD` `customer.bicep`, 0 differences): no resource removed, 0 existing resources changed, 3 resources added (`uami-onboarding-job-*`, `onboarding-staging-*`, `onboarding-job-*` nested deployments), all with `condition: [parameters('deployOnboardingJob')]`; 6 parameters and 4 outputs added; only the `templateHash` line differs otherwise. With the flag false none of the three deploys, so a what-if shows no change. This is a static argument, not the what-if the POML asks for.
- Compiled job: `triggerType` Manual, `manualTriggerConfig` {1,1}, `replicaRetryLimit` 0, no `eventTriggerConfig`, no ingress; Job gated on `!empty(image)`; the staging role assignment is scoped to the container, one principal.
- No key material: grep of both modules for `listKeys`, `list*(`, `AccountKey`, `SharedAccessKey`, `connectionstring=` finds only comments; the compiled output has none. `CustomerStampKeylessTemplateTests`: 46 passed (all tests in that class). Full `tests/Spaarke.ArchTests` run: 3095 passed, 0 failed.
- Neither module declares `Microsoft.Storage/storageAccounts/managementPolicies` (the word appears in the staging module's header comment only).

## Live steps pending owner OK (nothing here was run)

What-if is an Azure call, so the brief excluded it. Run from the worktree, signed in as the owner, subscription `484bc857-3802-427f-9ea5-ca47b43db0f0` (dev):

```powershell
# Step 1 what-if (no image): expect Create only: mi-onboarding-job-dev, spaarke-onboarding-cae-dev + its diagnostic
# setting, the onboarding-staging container, one role assignment; NO job, NO Modify/Delete on any existing resource.
az deployment sub what-if --location westus2 `
  --template-file C:\code_files\spaarke-wt-spaarke-data-onboarding-r1\projects\spaarke-data-onboarding-r1\notes\dev-onboarding-job.bicep `
  --parameters appInsightsConnectionString=<dev BFF APPLICATIONINSIGHTS_CONNECTION_STRING> dataverseServiceUrl=<dev https URL>
```

Expected note: the staging role assignment's principal is known only at deploy time, so what-if may show it as Unsupported, as the intake spike's did. After a clean what-if the same command with `az deployment sub create --name dev-onboarding-job-step1` deploys step 1 (task 022). Then the owner grants AcrPull on `sprkcontrolplanedevacr` to the `onboardingJobIdentityObjectId` output, then step 3 repeats the command with `--parameters onboardingJobImage=<digest-pinned reference>`: expect Create of one Job (`spaarke-onboarding-job-dev`) with `triggerType Manual`. If ARM rejects the 43200 s timeout or the 2.0 / 4Gi sizing at step 3, STOP and report the platform maximum (POML escalation 2).

Flag-off what-if against a real stamp (POML criterion 2) needs a stamp's parameter file and its subscription; run `az deployment sub what-if --location <region> --template-file infrastructure\bicep\customer.bicep --parameters <stamp params>` with `deployOnboardingJob` omitted and expect zero changes. No stamp parameter file for dev exists (the offline argument above is the only evidence until a stamp is available).

## Coordination: sent to provisioning-r1 by the main session (2026-12-08)

customer-provisioning-orchestration-r1 owns the stamp Bicep call and provisioning's opt-in (POML step 6). The brief forbids contacting anyone outside the repo, so nothing was sent. Message to send before the PR merges:

- New `customer.bicep` parameters: `deployOnboardingJob` (bool, false), `onboardingJobImage`, `onboardingJobRegistryLoginServer`, `onboardingJobRegistryName`, `onboardingJobGrantAcrPull`, `onboardingDataverseServiceUrl` (provisioning must pass the stamp's Dataverse URL).
- New outputs (empty strings when off): `onboardingJobName`, `onboardingJobEnvironmentName`, `onboardingJobIdentityObjectId` (grant AcrPull on the platform ACR to it when `onboardingJobGrantAcrPull=false`), `onboardingJobIdentityClientId` (the application user's application id in Dataverse, task 021).
- `customer.bicep` is now at 64 of 64 outputs: any further output needs one retired first.
- Same three-step flow as the intake job (identity first without an image, AcrPull, then the image).
- Also asked: is 64/64 outputs acceptable, or should we drop outputs (derive job and environment names from the naming convention)?
- **Answer (provisioning-r1, 2026-12-08):** 64/64 acceptable but drop the two name outputs → done, 62/64; keep the two identity ids. Also:
  - L2 (H2a `ArmDeploymentRunner.BuildParametersPayload`) never passes onboarding parameters, so on an L2 stamp the flag is always false (same as intake). Forwarding `dataverseEnvUrl` is a later L2 change owned by provisioning, NOT in our PR.
  - H2a re-runs in Incremental mode; conditional modules excluded show as Ignore, not drift. Confirm in the stamp what-if: 0 Modify with the flag off; Create only for new resources with it on.
  - The template reaches stamps only via the CI publish on master; we remove/rename no existing output (`RequiredOutputNames` passes). Do not rename any existing output.
  - ACME gets nothing new (incl. a what-if targeting it) without the owner's OK.
  - Send provisioning-r1 the PR number; it reviews the customer.bicep hunk.

## Follow-up 2026-12-08: BFF read grant

Why: task 036's approval endpoint reads and hashes the staged validation report (`{batchId}/reports/{name}.json`, from `Sprk.Onboarding.Job/Staging/StagingPaths.cs`) and copies it to `onboarding-reports`. Task 018 had granted `onboarding-staging` to the job identity only. This supersedes the 018 constraint line "the BFF gets no grant here".

Conditions (unified-access-control-r2 accepted the grant 2026-12-08; binding):
- (a) Built-in Storage Blob Data Reader (`2a2b9908-6ea1-4ae2-8e65-a410df84e7d1`), at CONTAINER scope only, never the account or resource group. Keyless: no `listKeys`, SAS or connection string. Pinned in `tests/Spaarke.ArchTests/CustomerStampKeylessTemplateTests.cs`.
- (e) Nothing is deployed. The live what-if stays pending owner OK.
- Residual risk, stated: the grant is container-wide, so it also allows reading the raw staged rows (`{batchId}/raw/...`). The BFF code must read report blobs only, through `StagingPaths`. The BFF stays the only StoredFile writer, and it holds no write right on this container.

Files changed:
- `infrastructure/bicep/modules/onboarding-staging-storage.bicep`: optional `bffPrincipalId` (default empty) and a second role assignment (Reader, container scope, `ServicePrincipal`, `if (!empty(bffPrincipalId))`); the job's Contributor grant is unchanged; header comment fixed.
- `infrastructure/bicep/customer.bicep`: passes `bffPrincipalId: uami.outputs.principalId` (the stamp UAMI, as the intake and eBilling container grants do). No output added or renamed.
- `infrastructure/bicep/customer.json`: rebuilt with `az bicep build --file customer.bicep --outfile customer.json` (the procedure in the ArchTests header).
- `projects/spaarke-data-onboarding-r1/notes/dev-onboarding-job.bicep`: `bffPrincipalId` parameter (empty default; supply `mi-bff-api-dev`'s object id at run time, no id hard-coded).
- `tests/Spaarke.ArchTests/CustomerStampKeylessTemplateTests.cs`: `OnboardingStaging_BffGrant_IsReaderAtContainerScope` and its negative control.

Evidence (offline):
- `az bicep build` on the module, `customer.bicep` and the dev wrapper: same diagnostics as before the change (customer.bicep: the same known set, line numbers +1; module and wrapper: none). The compiled `customer.json` was rebuilt and a second build is byte-identical.
- `CustomerStampKeyless*` tests pass, and the full ArchTests project passes (counts in the task report).
- Seed proof: the Reader grant's scope temporarily set to the storage account made both `OnboardingStaging_BffGrant_IsReaderAtContainerScope` and `StampBlobDataRoles_AreContainerScoped` fail. Restored; `customer.json` rebuilt identical.
- Empty principal: the compiled assignment carries `condition: [not(empty(parameters('bffPrincipalId')))]`, so no second assignment is emitted.

Updated what-if expectation: the step 1 what-if now shows TWO role assignments on the `onboarding-staging` container: Contributor for `mi-onboarding-job-dev` and Reader for `mi-bff-api-dev` (add `bffPrincipalId=<object id of mi-bff-api-dev>` to `--parameters`; omit it to get one assignment). Flag-off stamp what-if is unchanged: 0 changes. Pending owner OK; nothing was run.
