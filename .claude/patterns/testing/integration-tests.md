# Integration Tests Pattern

> **Last Reviewed**: 2026-12-09
> **Reviewed By**: bff-test-host-sharing-r1 task 007
> **Status**: Verified

## When
Writing end-to-end HTTP tests against the BFF API, or architecture compliance tests enforcing ADR constraints.

## Read These Files
1. `tests/unit/Sprk.Bff.Api.Tests/CustomWebAppFactory.cs` — WebApplicationFactory with service replacement and in-memory config
2. `tests/integration/Spe.Integration.Tests/IntegrationTestFixture.cs` — Shared fixture wiring
3. `tests/integration/Spe.Integration.Tests/SystemIntegrationTests.cs` — IClassFixture usage, HTTP assertions, ProblemDetails validation
4. `tests/Spaarke.ArchTests/ADR001_MinimalApiTests.cs` — NetArchTest pattern for ADR enforcement

## Constraints
- **ADR-001**: Architecture tests assert the BFF assembly carries no Functions or Durable Task packages and no Function-attributed methods
- **ADR-007**: Architecture tests must assert Graph types don't appear outside Infrastructure namespace
- **ADR-008**: Architecture tests must assert endpoint filters are used for auth

## Key Rules
- Always disable Redis and external AI in test config (`"Redis:Enabled": "false"`)
- Replace `IGraphClientFactory` with `FakeGraphClientFactory` via `services.RemoveAll<T>()` + re-register
- Use `IClassFixture<T>` to share factory across tests — never create per-test factories
- One host per class with per-test state reset through the fixture: implement `ISharedHostFixture`, derive tests from `SharedHostTest<TFixture>`, swap doubles through `Slot<T>` (CAPABILITY-INDEX rows 68–69; template in `tests/CLAUDE.md` "Authoring Template — Integration-First"). Prove no leak with `scripts/quality/Invoke-TestLeakCheck.ps1`. Never `WithWebHostBuilder` inside a test (ratchet `tests/Spaarke.ArchTests/WithWebHostBuilderRatchetTests.cs`).
- Error responses MUST use `application/problem+json` content type
