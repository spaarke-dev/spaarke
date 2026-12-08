# Task 017 notes: `Sprk.Onboarding.Job` skeleton and CI workflow

Status 2026-12-07: code, tests, ArchTest, Dockerfile and workflow done. NOT executed here: image build, in-image noop run, local Trivy scan, `actionlint` (no Docker, Trivy or actionlint on the authoring machine). The first CI run executes them. Nothing was pushed.

## What was built

- `src/server/services/Sprk.Onboarding.Job/`: `Sprk.Onboarding.Job.csproj`, `Program.cs` (one line), `JobArguments.cs` (parser + `JobInvocation`), `JobRunner.cs` (host start, dispatch, exit codes), `OnboardingJobModule.cs`, `OnboardingJobOptions.cs` (+ validator), `Stages/{IOnboardingStage,StageDispatcher,NoopStage}.cs`, `Dockerfile`, `Dockerfile.dockerignore`.
- `tests/unit/Sprk.Onboarding.Job.Tests/` (39 tests), `LayerDependencyTests.cs` (+2 tests), `Spaarke.sln` (both projects), `.github/workflows/build-onboarding-job-image.yml`.

## Deviations and decisions

1. **Two files beyond the POML list**: `JobArguments.cs` and `JobRunner.cs`. Program.cs top-level code cannot be unit-tested for exit codes; the runner takes test seams (extra registrations, config overrides, stderr). Program.cs stays a one-liner.
2. **Options required values depend on the stage.** The goal says `dotnet run -- --stage noop` exits 0, and AC4 says missing required options fail at start. Both hold: `Dataverse:ServiceUrl` (https URL) and `AZURE_CLIENT_ID` (GUID) are required for every stage except `noop` (the validator reads the parsed `JobInvocation`); `Onboarding:StageTimeoutMinutes` (1..1440, default 360) is validated for all stages. Messages name the option, never the value.
3. **Exit codes.** Usage (2): bad/missing argument, unknown stage (checked before the host starts, so no options check and no stage runs). Failure (1): invalid options, duplicate stage names (logged naming the duplicate), a stage that throws, cancellation or timeout. The POML gives no code for a duplicate; 1 chosen because it is a registration defect, not a usage error.
4. **Telemetry package needs the ASP.NET Core framework.** `Azure.Monitor.OpenTelemetry.AspNetCore` 1.6.0 (the control plane's pin) is used from a non-Web SDK project through `<FrameworkReference Include="Microsoft.AspNetCore.App" />`, so the image runtime base is `aspnet`, not `runtime`. Verified locally with a dummy connection string: the job starts and exits 0 (`Telemetry=True`). Exported only when `APPLICATIONINSIGHTS_CONNECTION_STRING` is set; the start log line states which. Unlike the control plane there is no fail-fast when it is missing in a deployed env, because CI runs `noop` in the image with none; task 018 should set it on the job.
5. **Azure.Identity 1.21.0** (BFF and control-plane version). 1.17.1 (the Spaarke.Dataverse pin) collides with Azure.Core 1.60 from the telemetry package (`ManagedIdentityCredential` defined twice, CS0433). Spaarke.Dataverse was not edited.
6. **Dataverse client**: `DataverseServiceClientImpl` is registered as a singleton built with the job's `ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(AZURE_CLIENT_ID))`, passed in (ADR-028 A4); the module overlays `Graph:ManagedIdentity:Enabled=true` in memory so the client takes its managed-identity branch. Both are lazy: `noop` never builds them. This path is not exercised by a test (it needs a live Dataverse); it is covered only by the build.
7. **No RuntimeIdentifier in the csproj** (the Worker pins linux-x64): that breaks `dotnet run` and `dotnet test` on Windows. The Dockerfile publishes with `-r linux-x64 --self-contained false`. A local publish to a scratch folder with those flags ran `--stage noop` fine (14 MB).
8. **Logging**: stage exceptions are logged by type name only, never message (a stage may build a message from customer values; ADR-015/NFR-07). Stage names and correlation ids are restricted by regex at parse time so they cannot forge log lines.
9. **Workflow publish gate** is `github.ref == refs/heads/master && event != pull_request`, stricter than the intake workflow (which also publishes a `workflow_dispatch` from any ref). Added in-image checks beyond the POML: non-root user, unknown stage exits 2.
10. **Base images** pinned by multi-arch index digest, read from MCR on 2026-12-07: `sdk:10.0-azurelinux3.0@sha256:577d01f7...`, `aspnet:10.0-azurelinux3.0@sha256:299040d3...`. Size ceiling 300 MB is a guess until the first CI measurement.
11. **Stage registration point**: `AddOnboardingJob` ends with `services.AddSingleton<IOnboardingStage, NoopStage>()`. Later tasks add one call line each (their own extension method) below it.

## Evidence

- `dotnet test tests/unit/Sprk.Onboarding.Job.Tests`: 39 passed. Mutation check (duplicate detection disabled and stamp-config requirement removed): 9 failed; restored, 39 pass.
- `dotnet test tests/Spaarke.ArchTests --filter LayerDependencyTests`: 5 passed (3 existing + 2 new). With a temporary `using Sprk.Bff.Api...` file in the job folder the new test failed naming the file; file removed.
- Manual runs of the built dll: `--stage noop --batch {guid}` and `--stage noop` exit 0 with start and end logs carrying the correlation id; no `--stage`, malformed `--batch`, unknown stage exit 2.
- Secret grep over the job folder and the workflow (terms: secret, password, accountkey, sig=, sas, connectionstring=, InstrumentationKey, apikey): only comments stating there are none, and the three `secrets.AZURE_*` OIDC identifiers the intake workflow also uses (client, tenant and subscription ids, not credentials).

## Pending (not live, not owner-only)

- First CI run (draft PR): image build, in-image noop run, Trivy gate (escalation trigger 2 applies if a fixable HIGH/CRITICAL has no digest fix), size measurement; then tighten `MAX_COMPRESSED_MB`. Run `actionlint` on the workflow.
- Owner actions for the push leg (variables, OIDC credential, AcrPush): listed in the workflow header; same blockers as the intake image.
