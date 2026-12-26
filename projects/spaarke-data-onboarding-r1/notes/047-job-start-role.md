# Task 047 notes: the onboarding job start role

Status 2026-12-25: role, assignment, `customer.bicep` wiring, compiled `customer.json` and template tests done and verified offline. NOT run: any what-if or deploy (each needs the owner's go). Task status is unchanged; the main session owns it.

## What was built

- `infrastructure/bicep/modules/onboarding-job.bicep`: custom role `Spaarke Onboarding Job Start` and one assignment of it.
  - Role definition name: `guid(resourceGroup().id, 'spaarke-onboarding-job-start-role')`. Assignable scope: the resource group. No wildcard, no `notActions`, no data actions.
  - Assignment: principal `bffPrincipalId`, scope the onboarding job resource. Shape as in `ebilling-file-store.bicep` (role) and `onboarding-staging-storage.bicep` (resource scope, reason in a comment).
  - Both carry `if (deployJob)`. An assignment needs the job to exist, and the job exists only when an image is passed. With `deployOnboardingJob` false the whole module does not deploy.
  - The module header said "The BFF does not dispatch to this Job through Azure RBAC". It now states the grant and its reason.
- `infrastructure/bicep/customer.bicep`: comments and one parameter description only. The module already received the stamp UAMI as `bffPrincipalId` (task 063), so no parameter was added. No output was added (61 of 64).
- `infrastructure/bicep/customer.json`: rebuilt with Bicep CLI 0.49.2.45890, the version it was built with. An unmodified rebuild was byte-identical before the change, so the diff holds only this change: two resources, two descriptions, two template hashes. No compiled JSON is kept for `onboarding-job.bicep`.

## Actions and source

| Action | Microsoft's description | Used for (task 042) |
|---|---|---|
| `Microsoft.App/jobs/start/action` | Start a Container Apps Job | start one execution |
| `Microsoft.App/jobs/read` | Get a Container Apps Job | read the job's current template |
| `Microsoft.App/jobs/executions/read` | Get a Container Apps Job's execution history | list executions and their status |

Source, read 2026-12-25: https://learn.microsoft.com/azure/role-based-access-control/permissions/compute#microsoftapp

The provider also lists a separate `Microsoft.App/jobs/execution/read` (singular), "Get a single execution from a Container Apps Job". It is NOT in the role: the contract names three actions. Task 042 reads status from the list, `GET {jobResourceId}/executions`.

## Does a start with an args override need another action?

No, according to the documentation. "Jobs in Azure Container Apps" (https://learn.microsoft.com/azure/container-apps/jobs#start-a-job-execution-on-demand) has a section for a start with a template in the request body. It names `Microsoft.App/jobs/start/action` as the permission the caller must have, the same as for a plain start. The override applies to that execution only and does not change the job, so no job write is involved. POML escalation trigger 1 is not met on this evidence. It has not been proven by a live start.

Rules for task 042 that follow from the same pages:

- The template in a start request replaces the job's whole template for that execution. Read the job's current template (`jobs/read`), change only the container `args`, and send the rest unchanged.
- Microsoft's rule: treat permission to start a job as permission to use the job's secrets and its managed identities (https://learn.microsoft.com/azure/container-apps/manage-secrets#permissions-for-managing-secrets). So the role goes to the BFF identity only, and no request value may reach the template except the validated stage, batch id and run id.
- The start call may answer 200 with the execution name, or 202 with a `Location` header (https://learn.microsoft.com/rest/api/resource-manager/containerapps/jobs/start). Operation-status reads are separate actions under `Microsoft.App/locations/...`, which this role does not hold and a job-scope assignment cannot cover. Task 042 must handle a 202 without them, for example by reading the execution list.

## Tests

`tests/Spaarke.ArchTests/CustomerStampKeylessTemplateTests.cs`, display names starting `onboarding-job-start`:

- `OnboardingJobStart_IsThreeActionsForTheBffOnTheOneJob`: the compiled `customer.json` has one such role with exactly the three actions, assigned once in the whole template, at the job, to the stamp UAMI. No other custom role holds a `Microsoft.App` action. No Owner or Contributor-family role is granted on a Container Apps resource or the resource group. The module makes no grant beyond its queue and registry ones. The switch defaults to false.
- `OnboardingJobStart_Deviation_IsFlagged`: 28 must-fire controls. Each changes one thing in the real template and asserts the reason reported. They include a wildcard action, `jobs/stop/action`, resource-group, deployment and environment scope, another job, a second principal (in this module and in another), the job identity as principal, and built-in Contributor-family roles.
- `FileStoreRoleViolations` now calls a shared `CustomRoleViolations`; its own tests are unchanged and pass.

## Pending, each on the owner's go

1. What-if. With `deployOnboardingJob` false expect no change. With it true and an image, expect one role definition and one role assignment more than before task 047. No what-if and no deploy was run by this task.
2. The first live start with an args override, which proves the answer above.

Deploying the role needs `Microsoft.Authorization/roleDefinitions/write` and `roleAssignments/write` on the stamp resource group, as the two custom roles already in the stamp template do.

## Found, not changed

`notes/dev-onboarding-job.bicep` does not compile: it does not pass `serviceBusNamespaceName` and `bffPrincipalId`, which `onboarding-job.bicep` has required since task 063 (BCP035). It must be fixed before a dev what-if from it.

## Before anyone turns `deployOnboardingJob` on (provisioning-r1, 2026-12-25, PR #4695)

provisioning-r1 confirmed the Bicep files at head b48e7331c2 with the switch off. The confirmation holds while `infrastructure/bicep`
stays the same; after a master merge that changes `customer.bicep`, rebuild `customer.json` and send them the head.

- The change that makes the control plane send the switch also adds `Microsoft.App` to PRQ-S-03 and to H1's default list, and
  `Microsoft.ContainerRegistry` for a registry inside the customer's resource group. `Prereqs-Recipes.Tests.ps1` fails until then.
  Someone who sets the switch by hand registers the provider first.
- A first deployment without an image needs `onboardingJobRegistryLoginServer`, or `onboardingJobGrantAcrPull=false`: with both registry
  parameters empty and the grant on, the AcrPull grant points at a registry without a name and is expected to fail. Say so in the
  `onboardingJobImage` description. The intake module has the same condition.
- Turning it on for an environment is the owner's decision, each time.
- Text to correct at the next change of `customer.bicep`: the comment above `uamiOnboardingJob` says "no Service Bus role", but the
  job identity gets Data Sender on the signal queue.
