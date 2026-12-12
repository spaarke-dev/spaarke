# Task 001 — SharedHost building blocks: API shape and deviations

> 2026-12-09. Folder: `tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/SharedHost/`, namespace
> `Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost`. Tasks 003, 006, 007 and every conversion read this shape.

## API shape

| Type | Shape |
|---|---|
| `ISharedHostFixture` | `SharedHostFixture SharedHost { get; }`. A factory implements it: `XFactory : WebApplicationFactory<Program>, ISharedHostFixture` with `public XFactory() => SharedHost = new SharedHostFixture(GetType());`. **The FR-11 derivation guard (task 003) keys on "fixture type assignable to `ISharedHostFixture`"**, which covers both forms below. |
| `SharedHostFixture` | Non-sealed class, implements `ISharedHostFixture` (`SharedHost => this`). `new SharedHostFixture(Type owner)` (composed) or derive (protected ctor; a fixture with no host). `Register(Action reset)`, `CreateSlot<T>()` (creates + registers), `BeginTest()` (mark in use, then run resets in registration order; reset throws → mark cleared, rethrown), `EndTest()`, `IsInUse`. Registration allowed mid-test (WAF builds lazily inside the first test). |
| `SharedHostOverlapException : InvalidOperationException` | Thrown by `BeginTest()` when the previous test has not ended; message and `FixtureName` name the fixture type. |
| `SharedHostTest<TFixture> where TFixture : class, ISharedHostFixture` | Ctor → `BeginTest()`; `Dispose()` (non-virtual, idempotent) → `OnTestEnd()` then `EndTest()` in `finally`; `protected TFixture Fixture`. |
| `Slot<T> where T : class` | `Set(T)`, `Reset()`, `IsSet`, `Current` (throws `SlotNotSetException` naming `T` when unset), `Proxy` (interfaces only: DispatchProxy forwarding each call to `Current` at call time, exceptions unwrapped; register once with `services.AddSingleton<IFoo>(slot.Proxy)`). |
| `SlotNotSetException : InvalidOperationException` | Message and `SlotType` name `T`. |
| `InMemoryTenantCache.Clear()` | Empties every entry; register with `Register(cache.Clear)`. |

Registration recipes: Moq double → `Register(() => { mock.Reset(); ApplyDefaults(mock); })`; world →
`Register(() => World = new())` or a `Slot<TWorld>` read through `Current`.

## Deviations from the POML

- **Extra file `ISharedHostFixture.cs`.** A factory already derives from `WebApplicationFactory<Program>` (often through
  a base factory), so the contract cannot be a base class only; the interface + composed `SharedHostFixture` makes it
  usable with any factory without changing its base (POML step 2 "usable with any WebApplicationFactory<Program>
  subclass"). ADR-010 single-implementation note: not a production DI registration; every converted factory implements it.
- **Two exception types** (`SharedHostOverlapException`, `SlotNotSetException`) live beside their throwers, so the
  "named error" of FR-02/FR-03 is a type tests can assert on, not only a message.
- **Registration shape** chosen as `Register(Action)` + `CreateSlot<T>()` (no `IResettable` interface): Moq mocks and
  worlds reset through a lambda, and a slot cannot be created without being registered.

## Test scope beyond the listed criteria (one line each)

- `BeginTest_WhenRegisteredResetThrows_ClearsInUseMarkAndRethrows` — without it a failing reset shows as an overlap in every later test of the class.
- `Dispose_WhenDerivedCleanUpThrows_StillEndsTest` — same reason for a failing `OnTestEnd`.
- `Proxy_WhenImplementationThrows_PropagatesOriginalException` — converted tests assert on exceptions their doubles throw; a `TargetInvocationException` wrapper would change them.
- `SharedHostTestLifetimeControlTests` (pair) — FR-01 through xUnit's real class-fixture lifetime and `SharedHostTest`'s constructor.

## Known limits (K-class)

- K4: `Slot<T>.Proxy` for an `internal` BFF interface relies on DispatchProxy's access-check handling (not exercised; no such slot yet).
- K4: a method with a ref-struct (`Span<T>`) parameter cannot be forwarded by `Proxy` (documented in `Slot.cs`).
- K2: `EndTest()` clears the mark unconditionally; only a deliberately misusing caller (EndTest without its own BeginTest) can hide an overlap.

rework: fix-round-1 task 001
