// -----------------------------------------------------------------------------
// Program.cs — Sprk.Onboarding.Job (spaarke-data-onboarding-r1 task 017)
//
// ONE-SHOT PIPELINE HOST. Runs the stage named by --stage and exits; it is not a service.
//
//   dotnet Sprk.Onboarding.Job.dll --stage <name> [--batch <guid>] [--correlation-id <id>]
//
// Exit codes: 0 success, 1 stage or start failure (invalid configuration, duplicate stage names,
// a stage that threw or timed out), 2 usage error (missing or unknown stage, malformed or missing
// batch id, bad argument). --batch is required for every stage except `noop`.
//
// PLACEMENT (ADR-052 Path C, D-ON-05): a peer of Sprk.Bff.Api, never a reference to it (FR-29).
// IDENTITY (ADR-028): the job's own user-assigned managed identity (AZURE_CLIENT_ID), app-only;
// no secret, key, connection string or SAS. DI (ADR-010): OnboardingJobModule.AddOnboardingJob.
// CULTURE: the invariant culture, set first, so no result depends on the machine's culture.
// Logic lives in JobRunner so the exit-code contract is unit-tested.
// -----------------------------------------------------------------------------

using System.Globalization;
using Sprk.Onboarding.Job;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

return await JobRunner.RunAsync(args);
