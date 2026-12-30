using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NodaTime;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;

/// <summary>
/// spaarke-rules-engine-r1 task 411-pre (main-session decision 2026-12-14; uac-r2 condition 2026-12-11): the office zone the executor stamps on a
/// rule Task. The calendar of the Task's own roll decides it; a Task that was not rolled takes the plan's one zone; anything else gives no zone
/// and a code, never UTC or the server's zone, and never a refused create. A Task created with no zone is counted once. Seeding proofs:
/// <c>projects/spaarke-rules-engine-r1/notes/task-411p-office-timezone.md</c>.
/// </summary>
public sealed class PlanExecutorOfficeZoneTests
{
    private static readonly Guid Action = Guid.Parse("41100000-0000-4000-8000-000000000001");
    private static readonly Guid Run = Guid.Parse("41100000-0000-4000-8000-0000000000a1");

    private static readonly IReadOnlyDictionary<string, string> Zones = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["USPTO"] = "America/New_York",
        ["EPO"] = "Europe/Berlin",
        ["EPO-MUNICH"] = "Europe/Berlin",
        ["WIPO"] = "Europe/Zurich",
    };

    // ── The decision ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "411-pre must-not-fire: the calendar of the Task's own roll decides its zone, whatever else the plan used")]
    public void TheTasksOwnRoll_DecidesItsZone()
    {
        var request = Request(Plan(["EPO 2027.1", "USPTO 2027.1"]), Zones);

        PlanExecutor.OfficeZoneOf(request, Task("a", rolls: ["USPTO"])).Should().Be(new OfficeZoneDecision("America/New_York", null));
        PlanExecutor.OfficeZoneOf(request, Task("b", rolls: ["EPO", "EPO-MUNICH"])).Should().Be(new OfficeZoneDecision("Europe/Berlin", null),
            "two calendars of one zone are one zone");
    }

    [Fact(DisplayName = "411-pre must-not-fire: a Task that was not rolled takes the plan's zone when the plan used exactly one")]
    public void ATaskNotRolled_TakesThePlansOneZone()
    {
        PlanExecutor.OfficeZoneOf(Request(Plan(["USPTO 2027.1"]), Zones), Task("a")).ZoneId.Should().Be("America/New_York");
        PlanExecutor.OfficeZoneOf(Request(Plan(["EPO 2027.1", "EPO-MUNICH 2027.1"]), Zones), Task("a")).ZoneId.Should().Be("Europe/Berlin");
    }

    [Fact(DisplayName = "411-pre must-fire: a Task not rolled under a plan of two zones, or rolled on two zones, gets no zone (ambiguous)")]
    public void TwoZones_GiveNone()
    {
        PlanExecutor.OfficeZoneOf(Request(Plan(["EPO 2027.1", "USPTO 2027.1"]), Zones), Task("a"))
            .Should().Be(new OfficeZoneDecision(null, PlanExecutor.OfficeZoneAmbiguousCode));
        PlanExecutor.OfficeZoneOf(Request(Plan(["USPTO 2027.1"]), Zones), Task("a", rolls: ["USPTO", "WIPO"]))
            .Should().Be(new OfficeZoneDecision(null, PlanExecutor.OfficeZoneAmbiguousCode));
    }

    [Fact(DisplayName = "411-pre (uac-r2 K1-a) must-fire: a Task whose roll did not move its date has no roll step, so in a plan of two zones it gets no zone (ambiguous, counted), never its rule's calendar guessed")]
    public void ATaskWhoseRollDidNotMove_IsAmbiguousInAMixedPlan()
    {
        // FormulaEvaluator traces a roll only when it moved the date (or left coverage): the Task's own calendar is not in its trace.
        var unmoved = Task("unmoved");
        unmoved.Trace.Steps.Should().NotContain(step => step.Roll != null, "the test's premise: an unmoved roll leaves no roll step");

        PlanExecutor.OfficeZoneOf(Request(Plan(["EPO 2027.1", "USPTO 2027.1"]), Zones), unmoved)
            .Should().Be(new OfficeZoneDecision(null, PlanExecutor.OfficeZoneAmbiguousCode));
        PlanExecutor.OfficeZoneOf(Request(Plan(["USPTO 2027.1"]), Zones), unmoved).ZoneId
            .Should().Be("America/New_York", "a plan of one zone still gives it");
    }

    [Fact(DisplayName = "411-pre must-fire: no calendars for the run's release (resume could not read it) gives no zone, never UTC")]
    public void NoCalendarsForTheRelease_GiveNone() =>
        PlanExecutor.OfficeZoneOf(Request(Plan(["USPTO 2027.1"]), zones: null), Task("a", rolls: ["USPTO"]))
            .Should().Be(new OfficeZoneDecision(null, PlanExecutor.OfficeZoneCalendarsUnavailableCode));

    [Fact(DisplayName = "411-pre must-fire: a calendar that is not one of the release's gives no zone")]
    public void AnUnknownCalendar_GivesNone()
    {
        PlanExecutor.OfficeZoneOf(Request(Plan(["USPTO 2027.1"]), Zones), Task("a", rolls: ["JPO"]))
            .Should().Be(new OfficeZoneDecision(null, PlanExecutor.OfficeZoneCalendarUnknownCode));
        PlanExecutor.OfficeZoneOf(Request(Plan(["JPO 2027.1"]), Zones), Task("a"))
            .Should().Be(new OfficeZoneDecision(null, PlanExecutor.OfficeZoneCalendarUnknownCode));
    }

    [Fact(DisplayName = "411-pre must-fire: a Task not rolled under a plan that used no calendar gets no zone")]
    public void NoCalendarAtAll_GivesNone() =>
        PlanExecutor.OfficeZoneOf(Request(Plan([]), Zones), Task("a"))
            .Should().Be(new OfficeZoneDecision(null, PlanExecutor.OfficeZoneNoCalendarCode));

    [Theory(DisplayName = "411-pre must-fire: a calendar whose zone fails the pinned-TZDB check gives no zone, never UTC or the server's zone")]
    [InlineData("Mars/Olympus", EngineEventColumns.OfficeZoneUnknownCode)]
    [InlineData("UTC+01", EngineEventColumns.OfficeZoneUnknownCode)]
    [InlineData("america/new_york", EngineEventColumns.OfficeZoneUnknownCode)]
    [InlineData(" America/New_York", EngineEventColumns.OfficeZoneInvalidCode)]
    [InlineData("", EngineEventColumns.OfficeZoneInvalidCode)]
    public void AnInvalidCalendarZone_GivesNone(string zone, string code)
    {
        var zones = new Dictionary<string, string>(StringComparer.Ordinal) { ["USPTO"] = zone };

        PlanExecutor.OfficeZoneOf(Request(Plan(["USPTO 2027.1"]), zones), Task("a", rolls: ["USPTO"]))
            .Should().Be(new OfficeZoneDecision(null, code));
    }

    // ── The claim row's stamp ─────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "411-pre: every rule Task's claim row carries the zone, a held one included; a system Action and another kind's row carry none")]
    public void TheClaimRow_CarriesTheZone_ForRuleTasksOnly()
    {
        var request = Request(Plan(["USPTO 2027.1"]), Zones);
        Claim(request, Task("a"), ContentGate.Auto, OutcomeApplyMode.Apply).Stamp.OfficeTimeZone.Should().Be("America/New_York");
        Claim(request, Task("a", ContentGate.Confirm), ContentGate.Confirm, mode: null).Stamp.OfficeTimeZone
            .Should().Be("America/New_York", "a held Task item keeps the zone, so a 409b confirm does not lose it");
        Claim(request, Task("a", ContentGate.Manual), ContentGate.Manual, mode: null).Stamp.OfficeTimeZone.Should().Be("America/New_York");
        Claim(request, Task("a") with { EventKind = PlanEventKind.SystemAction }, ContentGate.Auto, OutcomeApplyMode.Apply).Stamp.OfficeTimeZone
            .Should().BeNull("a system Action is no Task: it has no deadline to miss");
        Claim(Request(Plan(["USPTO 2027.1"]), zones: null), Task("a"), ContentGate.Auto, OutcomeApplyMode.Apply).Stamp.OfficeTimeZone
            .Should().BeNull("no calendars, no zone: never UTC");
    }

    [Fact(DisplayName = "411-pre: the create writes the zone beside the calendar version; a zone failing the TZDB check is left out and the create is not refused")]
    public void TheCreateStamp_WritesOnlyAValidZone()
    {
        var route = new EngineRunRoute(EngineRunKind.Evaluation, Run);
        var stamp = new EngineEventStamp("US-PAT-OA-NONFINAL", "7", "2027.Q1-full-draft", "sha256:" + new string('a', 64)) { CalendarVersion = "USPTO 2027.1" };

        EngineEventWriter.CreateStampColumns(route, stamp with { OfficeTimeZone = "America/New_York" })[EngineEventColumns.OfficeTimeZone]
            .Should().Be("America/New_York");
        foreach (var bad in new[] { "Mars/Olympus", "UTC+01", " America/New_York", "" })
        {
            var columns = EngineEventWriter.CreateStampColumns(route, stamp with { OfficeTimeZone = bad });
            columns.Should().NotContainKey(EngineEventColumns.OfficeTimeZone, bad);
            columns.Should().ContainKey(EngineEventColumns.RuleKey, "the create goes on: a bad zone never refuses it");
        }

        EngineEventWriter.CreateStampColumns(route, stamp).Should().NotContainKey(EngineEventColumns.OfficeTimeZone);
    }

    // ── The count ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "411-pre must-fire: a Task created with no zone is counted once, with its code and ids only; a Task with a zone is not counted; a redelivery counts nothing again")]
    public async Task ATaskWithNoZone_IsCountedOnce()
    {
        var logger = new CapturingLogger();
        var store = new ClaimStore();
        var executor = RenewalGuards.Executor(new OutcomeHandlerRegistry([new CreateTaskHandler()]), store, GateSettings.None, logger);
        var plan = Plan(["EPO 2027.1", "USPTO 2027.1"], Task("rolled", rolls: ["USPTO"]), Task("unrolled"));

        (await executor.ExecuteAsync(Request(plan, Zones), CancellationToken.None)).State.Should().Be(PlanExecutionState.Executed);

        store.Rows.Values.Select(r => r.Create.Stamp.OfficeTimeZone).Should().BeEquivalentTo(new[] { "America/New_York", null });
        var counted = logger.Entries.Where(e => e.Id == RulesEvaluationEvents.OfficeZoneNotStamped).ToList();
        counted.Should().ContainSingle("only the Task the plan's two zones leave without one");
        counted[0].Level.Should().Be(LogLevel.Warning);
        counted[0].Values["Code"].Should().Be(PlanExecutor.OfficeZoneAmbiguousCode);
        counted[0].Values["IntentId"].Should().Be(Task("unrolled").IntentId);
        counted[0].Values.Values.OfType<string>().Should().NotContain(v => v.Contains("New_York") || v.Contains("Berlin"), "ids and codes only");

        await executor.ExecuteAsync(Request(plan, Zones), CancellationToken.None);
        logger.Entries.Count(e => e.Id == RulesEvaluationEvents.OfficeZoneNotStamped).Should().Be(1, "the claim is held: nothing is created or counted again");
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────────

    private static EngineEventCreate Claim(PlanExecutionRequest request, CreateTaskIntent intent, ContentGate gate, OutcomeApplyMode? mode) =>
        PlanExecutor.ClaimOf(request, intent, gate, mode, new Dictionary<string, object?>(), GateSettings.None, decidedOn: null);

    private static PlanExecutionRequest Request(OutcomePlan plan, IReadOnlyDictionary<string, string>? zones) =>
        new(Run, Action, Guid.Parse("41100000-0000-4000-8000-000000000002"), null, "2027.Q1-full-draft", "settings-1", "corr-411p", plan,
            OfficeZones: zones);

    private static PlanRuleReference Rule() => new() { RuleKey = "US-PAT-OA-NONFINAL", Version = 7, ContentHash = "sha256:" + new string('a', 64) };

    private static CreateTaskIntent Task(string member, ContentGate gate = ContentGate.Auto, IReadOnlyList<string>? rolls = null) => new()
    {
        IntentId = IntentId.Compute(Action.ToString("D"), Rule(), IntentKind.CreateTask, member),
        MemberKey = member,
        Gate = gate,
        Trace = new DerivationTrace
        {
            Rule = Rule(),
            EffectiveDate = new LocalDate(2026, 11, 30),
            Steps =
            [
                new TraceStep { Operator = "anchor", Value = new LocalDate(2026, 12, 1) },
                .. (rolls ?? []).Select(calendar => new TraceStep
                {
                    Operator = "roll",
                    Value = new LocalDate(2027, 3, 1),
                    Roll = new PlanRollReason { Mode = RuleRollMode.Forward, CalendarId = calendar, CalendarVersion = "2027.1", SkippedDays = [] },
                }),
            ],
            Facts = [],
            Authorities = [],
        },
        EventKind = PlanEventKind.Task,
        TypeCode = "PAT.RESP.OA",
        DueDate = new LocalDate(2027, 3, 1),
    };

    private static OutcomePlan Plan(IReadOnlyList<string> calendars, params PlanIntent[] intents) => new()
    {
        SchemaVersion = OutcomePlan.SupportedSchemaVersion,
        Source = new PlanSource { ActionId = Action.ToString("D"), ActionTypeCode = "US.PAT.OA.NONFINAL.MAILED" },
        AsOf = new LocalDate(2026, 12, 1),
        Release = "2027.Q1-full-draft",
        EngineVersion = "engine-1",
        CalendarVersions = calendars,
        Intents = intents,
        Diagnostics = [],
    };

    /// <summary>The <c>sprk_event_intentkey</c> alternate key, in memory.</summary>
    private sealed class ClaimStore : IEngineEventCreator
    {
        public ConcurrentDictionary<string, (Guid Id, EngineEventCreate Create)> Rows { get; } = new();

        public Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
        {
            // The real body: a stamp the creator could not write throws here, as it would in production.
            _ = EngineEventCreator.BodyOf(route, create);
            var id = Guid.NewGuid();
            return System.Threading.Tasks.Task.FromResult(Rows.TryAdd(create.IntentKey, (id, create))
                ? new EngineEventCreateResult(EngineEventCreateOutcome.Created, id)
                : new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, Rows[create.IntentKey].Id));
        }

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct) =>
            System.Threading.Tasks.Task.FromResult(Rows.TryGetValue(intentKey, out var row) ? new EngineClaimHolder(row.Id, Run.ToString("D"), null) { Verified = true, Resumable = true } : null);

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct) =>
            System.Threading.Tasks.Task.FromResult(Rows.TryRemove(intentKey, out _));
    }

    /// <summary>Records each entry's event id, level and structured values.</summary>
    private sealed class CapturingLogger : ILogger<PlanExecutor>
    {
        public ConcurrentQueue<(EventId Id, LogLevel Level, IReadOnlyDictionary<string, object?> Values)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = (state as IEnumerable<KeyValuePair<string, object?>>)?.ToDictionary(p => p.Key, p => p.Value) ?? [];
            Entries.Enqueue((eventId, logLevel, values));
        }
    }
}
