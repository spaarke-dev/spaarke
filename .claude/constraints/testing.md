# Testing Constraints

> **Domain**: .NET unit + integration testing (server-side; `tests/unit/**` and `tests/integration/**`)
> **Source ADR**: [ADR-038](../adr/INDEX.md) — Testing Strategy (Integration-Heavy Pyramid, Path-Based KEEP Categories)
> **Operational Standard**: [`docs/standards/TEST-ARCHITECTURE.md`](../../docs/standards/TEST-ARCHITECTURE.md)
> **See Also**: [Testing and Code Quality Procedure](../../docs/procedures/testing-and-code-quality.md), [`tests/CLAUDE.md`](../../tests/CLAUDE.md)
> **Last Updated**: 2026-06-26
> **Last Reviewed**: 2026-12-09
> **Reviewed By**: bff-test-host-sharing-r1 task 007 (integration example → one host per class; rules unchanged)
> **Status**: Current (full rewrite — superseded the coverage-% culture directives)

---

## When to Load This File

Load when:
- Writing unit tests for new code (`tests/unit/domain/**`)
- Writing integration tests for any endpoint, auth path, mutation, tenant boundary, or regression scenario
- Modifying or deleting any existing test file
- Reviewing a PR that touches `tests/**`
- Designing a new test fixture or test double

---

## MUST Rules

### 1. Eight KEEP path categories (deletion-protected)

Tests under these eight paths are **KEEP-protected**. Deleting a file under any of these paths in a PR requires **a same-PR replacement** covering the same scenario — unless the test is **orphaned** (its subject was deleted, not moved) and the PR carries the evidence ADR-038 **Amendment A3** lists: deletion named, behaviour not continuing elsewhere, a retirement test for a removed route or security path, invariants still in force re-targeted, no dependent tests, verified at code-review. Tests that exercise no production code (**detached**) are rewritten against production code or deleted (A3). Enforced at code-review (`task-execute` Step 9.5) by path inspection — NOT by CSV lookup.

| Path | Category | What lives here |
|---|---|---|
| `tests/integration/auth/**` | security-auth | Authentication, authorization, OBO exchange, claims handling, token validation |
| `tests/integration/regression/**` | regression | One file per past production bug — "every bug = regression test" |
| `tests/integration/data-mutation/**` | data-mutation | Writes, transactions, rollback semantics |
| `tests/integration/tenant/**` | tenant-isolation | Tenant boundary enforcement (cross-tenant reads MUST 404, not 403) |
| `tests/integration/contract/**` | endpoint-contract | Route + status + ProblemDetails + payload shape. "Every new endpoint = ≥1 integration test." |
| `tests/integration/seam/**` | vertical-slice-seam | **(Added 2026-07-09, E-40.)** End-to-end vertical slice across an AI convergence seam (dispatch → input resolution → executor → ledger → disposition → render) using PRODUCTION types, only the LLM/catalog/transport boundaries doubled. A green router-unit / contract-shape test is NOT a substitute (that is how the compose 422 shipped "done"). Definition-of-done for any dispatch-spine change. |
| `tests/unit/domain/**` | domain-logic | Pure domain logic: calculations, mappings, parsing, serialization, handler-internal orchestration |
| `tests/Spaarke.ArchTests/**` | **structural-fitness-function** | **(Added 2026-08-24, ADR-038 Amendment A1.)** Invariants over source/assemblies, not runtime behavior — `LayerDependencyTests`, `ADR010_DITests`, `CredentialGuardTests`, `CredentialCensusTests`, `ServiceBusClientGuardTests`, `FabricatedResultGuardTests`. **This is what bans B1–B5 delegate to**, so it must be protected on the same footing. Do **not** apply the behavioral heuristics (naming B13, mock-shape, setup-ratio B15) to this category — a fitness function's name states the *invariant*, and its arrange section is a source scan. |

### 2. Authoring rules

- ✅ **MUST** write a regression test for every fixed production bug — file lands under `tests/integration/regression/Issue{N}_*Tests.cs`
- ✅ **MUST** write at least one integration test under `tests/integration/contract/**` for every new endpoint
- ✅ **MUST** mirror `src/` directory structure within each KEEP path (e.g., `tests/integration/contract/Api/Compose/ComposeActiveDocumentContractTests.cs` mirrors `src/server/api/.../Api/`)
- ✅ **MUST** use xUnit as the test framework
- ✅ **MUST** use Moq (NOT NSubstitute) for mocking — matches the existing codebase
- ✅ **MUST** use FluentAssertions for assertions
- ✅ **MUST** follow integration-first AAA pattern (see `tests/CLAUDE.md` for the template)
- ✅ **MUST** name tests `{Method}_{Scenario}_{ExpectedResult}` (e.g., `GetDocument_WhenNotFound_ReturnsNotFound`)
- ✅ **MUST** test one behavior per test method
- ✅ **MUST** use `TimeProvider` (or `FakeTimeProvider`) for any code that reads the current time, schedules, or delays. **Banned**: `Stopwatch`, `DateTime.UtcNow`, `Task.Delay` in tests.

### 2a. Reliability-registry exit rule (BINDING, added 2026-08-28)

[`tests/.reliability-registry.json`](../../tests/.reliability-registry.json) lists tests whose
timing/concurrency assertions earn a **pass-2 retry** in CI instead of failing the build outright.

- ✅ **MUST** delete a test's registry entry **in the same PR** that removes its timing or
  concurrency dependence (e.g. converting it to `FakeTimeProvider`).
- ❌ **MUST NOT** leave an entry for a test that is now deterministic.

Membership describes the test **as it exists today**, not a permanent label. A stale entry buys a
deterministic test a free retry, so a genuine regression can pass on the second attempt and ship.
This is not hypothetical: three entries went stale the moment PR #884 landed, including
`StopAsync_CancelsInFlightJobWithinDrainTimeout_NFR07` — a test that *names an NFR*.

Adding an entry is likewise a real claim: only add one when the assertions are genuinely
wall-clock- or concurrency-dependent, and prefer fixing the test with `FakeTimeProvider` over
registering it.

### 2b. Test-scope clause in task acceptance criteria (BINDING, added 2026-08-28)

- ✅ **MUST**: any task that adds or modifies tests states in its `<acceptance-criteria>` which
  behaviours and edge cases are in scope for coverage.
- ❌ **MUST NOT** state a numeric test count — a number invites satisfying the number.

Acceptance criteria are otherwise a **closed set** (`task-create`), so an unqualified "write tests"
is an open instruction inside a closed contract; the predictable result is breadth padding that
passes every B1–B17 ban individually while adding no unique verification value.

### 3. Test isolation

- ✅ **MUST** isolate tests from external production services (use real test tenants for integration, in-memory for unit)
- ✅ **MUST** clean up test data after each integration test run
- ✅ **MUST** use separate test configuration (not production settings)
- ✅ **MUST** be runnable in any order (no inter-test state dependencies)

### 4. Coverage is observation, not gate

- 🚫 **MUST NOT** mandate any line-coverage percentage. Coverage is measured nightly via `nightly-health.yml` Tier 3 and surfaced in the rolling health report for awareness only. **Binding for ≥6 months from 2026-06-26 per ADR-038.**

---

## MUST NOT Rules

### Banned scaffolding-test antipatterns (17 — extended 2026-06-26 per spec FR-B08)

The first 5 (B1-B5) attack wiring antipatterns; B6-B17 attack the deeper scaffolding-class debt (tests written to drive design or lift coverage % rather than to protect regressions). Full ADR-038 §7 has concrete BAD + GOOD C# examples for each. Industry consensus (Beck "delete the scaffolding"; Feathers characterization-vs-behavior; Google test-sizes; DHH less-tests) anchors the framing.

**B1-B5 — Wiring antipatterns** (existing):

1. ❌ **MUST NOT** use `Mock<HttpMessageHandler>` — transport-level mock encodes wire format into the test; breaks on production refactors without catching real bugs. **Use a fake `HttpClient` via test-double + integration boundary instead.**
2. ❌ **MUST NOT** use `Mock<IServiceClient>` or other typed HttpClient wrappers as test doubles when they hide the HttpMessageHandler antipattern.
3. ❌ **MUST NOT** write DI-registration tests (`Assert.NotNull(services.GetRequiredService<X>())` or similar container-introspection assertions). DI wiring is verified by the app actually starting; tests should assert behavior.
4. ❌ **MUST NOT** write constructor null-argument tests (`Assert.Throws<ArgumentNullException>(() => new X(null))`). Add `ArgumentNullException.ThrowIfNull(x)` in production code only where null can actually arrive (a nullable type or external input — code-review flags it on a non-nullable parameter as noise); do not test it.
5. ❌ **MUST NOT** mock the class-under-test's collaborators when an in-memory test double + a real integration boundary is cheaper and more honest.

**B6-B17 — Scaffolding-class debt** (new 2026-06-26; see [ADR-038 §7](../adr/INDEX.md) for full BAD/GOOD examples):

6. ❌ **MUST NOT** write **mirror tests** — test methods that assert the implementation does what it does (`GetName_ReturnsName` → `=> Name;`). Test the behavior the field participates in.
7. ❌ **MUST NOT** write **tests-with-all-mocks-and-trivial-assertion** — every collaborator mocked, ≤2 assertions, often just `Verify.Once()`. Tests interaction shape, not behavior.
8. ❌ **MUST NOT** reach non-public members by **reflection** (`BindingFlags.NonPublic`, `GetMethod(…).Invoke`, `PrivateObject`-style access) — it binds by string and breaks silently on rename. ✅ **`internal` + `[assembly: InternalsVisibleTo]` IS permitted** (ADR-038 **Amendment A2**, 2026-09-18) for a member that is deliberately extracted to be assertable, pure or near-pure, and carries a contract the public surface cannot express observably — a predicate, a filter string, a mapping, an election rule. Reflection is a lock-pick; `InternalsVisibleTo` is a key the author cut on purpose. Note B1 still bans `Mock<HttpMessageHandler>`, so for an OData `$filter` the extracted member is often the *only* honest observation point (finding A-5 is the worked example). A member made `internal` *only* to be reachable, carrying no contract, is still scaffolding — B6 and B9 apply to it.
9. ❌ **MUST NOT** write **pass-through wrapper tests** — methods that delegate `=> _service.DoIt(x)` need no test; if the wrapper grows logic later, test the logic then.
10. ❌ **MUST NOT** write **coverage-fillers** — tests with `NotThrow()` / `NotNull()` assertions added solely to push coverage %. Coverage is observation (§3), never gate; assert the result.
11. ❌ **MUST NOT** write **language-feature redundancy tests** — tests of `required` keyword, record equality, sealed hierarchies, exhaustive switch. The C# compiler/runtime enforces these.
12. ❌ **MUST NOT** write **snapshot tests of trivial output** — JSON round-trips, default `ToString()`, default `Equals`. Tests the framework, not your code.
13. ❌ **MUST NOT** name test methods without scenario+expected — `Test1`, `Foo_Works`, `DoIt_Bug417` violate the `{Method}_{Scenario}_{ExpectedResult}` convention and typically lack a clear behavior to defend.
14. ❌ **MUST NOT** write **exhaustive-switch/sealed-hierarchy coverage tests** — C# 12 compile-time exhaustive switch makes "all cases handled" a compiler concern, not a runtime test concern.
15. ❌ **MUST NOT** write tests with **setup-to-assertion ratio > 10:1** — 50+ lines of mock setup with 1-2 trivial assertions buries behavior signal in plumbing. Refactor to integration test.
16. ❌ **MUST NOT** test **pure getters/setters/auto-properties** — the C# language guarantees the round-trip; test the validation/computation if it exists.
17. ❌ **MUST NOT** test **generated code field-by-field** — record equality, AutoMapper profiles, EF projections. Use `AssertConfigurationIsValid()` once, then test the behavior of the output type.

### General anti-patterns

- ❌ **MUST NOT** test implementation details (private methods directly)
- ❌ **MUST NOT** use production databases or services
- ❌ **MUST NOT** skip a test (`Skip = "…"`) without a concrete reason in the Skip string, a `[Trait("status", "real-bug-pending-fix")]` or `[Trait("status", "flaky-quarantined")]` marker (the `.claude/constraints/bff-extensions.md` taxonomy — `repaired` / `new` are touched-test tags, not skip states) and a tracked follow-up (project ledger entry or issue). Skips that predate 2026-10-07 are not retrofitted
- ❌ **MUST NOT** use `Thread.Sleep` or arbitrary delays (use `TimeProvider`/`FakeTimeProvider`)
- ❌ **MUST NOT** mock value objects or DTOs
- ❌ **MUST NOT** introduce a new test under any path OTHER than the eight KEEP categories (§1) — if you have a test that doesn't fit, the test is the wrong shape OR a new KEEP category needs an ADR amendment first.

---

## Mock-boundary rules

✅ **Acceptable mocking** (module boundary — between cohesive units):

```csharp
// Unit test of DocumentService — mock the repository (true module boundary)
var repo = new Mock<IDocumentRepository>();
repo.Setup(r => r.GetByIdAsync("123")).ReturnsAsync(new Document { Id = "123" });
var sut = new DocumentService(repo.Object);
```

❌ **Banned mocking** (transport-level or wire-format):

```csharp
// Wiring test — couples to HttpClient internals; breaks on refactors
var handler = new Mock<HttpMessageHandler>();
handler.Protected().Setup<Task<HttpResponseMessage>>("SendAsync", ...);  // BANNED
```

---

## Quick Reference Patterns

### Test naming

```csharp
// ✅ Good: Clear scenario and expected result
[Fact]
public async Task GetDocument_WhenNotFound_ReturnsNotFound()

// ❌ Bad: Unclear what's being tested
[Fact]
public async Task Test1()
```

### Integration-first AAA (preferred) — one host per class

Build the `WebApplicationFactory<Program>` once per test class and reset per-test state through the fixture; never `new` a factory or call `WithWebHostBuilder` inside a test. Canonical copy and rules (slots, keeps-own-host, leak check, guards): [`tests/CLAUDE.md`](../../tests/CLAUDE.md) "Authoring Template — Integration-First". Building blocks: `tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/SharedHost/`.

```csharp
public sealed class DocumentsFactory : WebApplicationFactory<Program>, ISharedHostFixture
{
    public DocumentsFactory()
    {
        SharedHost = new SharedHostFixture(GetType());
        // Reset actions run before every test: a Moq double gets Reset() and its class defaults back.
        SharedHost.Register(() => { Entities.Reset(); ApplyDefaults(Entities); });
        // A slot is unset before every test; calling it while unset throws SlotNotSetException.
        Callers = SharedHost.CreateSlot<ICallerSystemUserResolver>();
    }

    public SharedHostFixture SharedHost { get; }
    public Mock<IGenericEntityService> Entities { get; } = new();
    public Slot<ICallerSystemUserResolver> Callers { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(Entities.Object);
            services.AddSingleton(Callers.Proxy);   // registered once; forwards to the current test's double
        });
}
```

```csharp
public sealed class CreateDocumentContractTests
    : SharedHostTest<DocumentsFactory>, IClassFixture<DocumentsFactory>
{
    public CreateDocumentContractTests(DocumentsFactory fixture) : base(fixture) { }

    [Fact]
    public async Task CreateDocument_WithValidInput_ReturnsCreatedAndPersists()
    {
        // Arrange — the fixture is already reset; set only what this test needs; FakeTimeProvider
        Fixture.Callers.Set(new FixedCallerResolver());
        var client = Fixture.CreateClient();
        var request = new CreateDocumentRequestBuilder().Build();

        // Act
        var response = await client.PostAsJsonAsync("/api/documents", request);

        // Assert — behaviour (HTTP contract + persistence side effect)
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await response.Content.ReadFromJsonAsync<Document>();
        created!.Id.Should().NotBeNullOrEmpty();
        var persisted = await Fixture.GetRepository().GetByIdAsync(created.Id);
        persisted!.Name.Should().Be(request.Name);
    }
}
```

### TimeProvider usage

```csharp
// ✅ Acceptable
var time = new FakeTimeProvider(DateTimeOffset.Parse("2026-06-26T12:00:00Z"));
var sut = new ExpirationCalculator(time);
time.Advance(TimeSpan.FromMinutes(5));
sut.IsExpired(token).Should().BeTrue();

// ❌ Banned
var stopwatch = Stopwatch.StartNew();
await Task.Delay(5000);  // flake source
stopwatch.Elapsed.Should().BeGreaterThan(TimeSpan.FromSeconds(4));
```

---

## Pattern Files (Complete Examples)

- [Unit Test Structure](../patterns/testing/unit-test-structure.md)
- [Mocking Patterns](../patterns/testing/mocking-patterns.md)
- [Integration Tests](../patterns/testing/integration-tests.md)

---

## Authoritative References

- **[ADR-038](../adr/INDEX.md)** — Testing Strategy ADR (standalone — does NOT supersede ADR-022; ADR-022 is the unrelated PCF Platform Libraries ADR)
- **[`docs/standards/TEST-ARCHITECTURE.md`](../../docs/standards/TEST-ARCHITECTURE.md)** — Operational standard (test pyramid, KEEP categories with examples, forcing-function enforcement)
- **[`tests/CLAUDE.md`](../../tests/CLAUDE.md)** — Module-specific Claude session directive (integration-first template, repo conventions)
- **[Testing and Code Quality Procedure](../../docs/procedures/testing-and-code-quality.md)** — Development-process guidance

---

**Lines**: ~165
