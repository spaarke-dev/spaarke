using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-rules-engine-r1 task 411-pre (main-session decision 2026-12-14): the office zone reaches the row through the real executor, the real
/// engine creator and the one server create. An Auto Task and a held (Confirm) Task item both carry it; with no calendars for the release, or a
/// zone the pinned-TZDB check refuses, the row is created without it (never UTC). The engine route lifts the writer-only refusal for it.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private static readonly Guid OfficeZoneRun = Guid.Parse("a0130000-0000-4000-8000-0000000411a1");

    private static PlanRuleReference OfficeZoneRule() =>
        new() { RuleKey = "US-PAT-OA-NONFINAL", Version = 7, ContentHash = "sha256:" + new string('a', 64) };

    private static CreateTaskIntent OfficeZoneTask(string member, ContentGate gate) => new()
    {
        IntentId = IntentId.Compute(ParentEvent.ToString("D"), OfficeZoneRule(), IntentKind.CreateTask, member),
        MemberKey = member,
        Gate = gate,
        Trace = new DerivationTrace
        {
            Rule = OfficeZoneRule(),
            EffectiveDate = new LocalDate(2026, 11, 30),
            Steps =
            [
                new TraceStep
                {
                    Operator = "roll",
                    Value = new LocalDate(2027, 3, 1),
                    Roll = new PlanRollReason { Mode = RuleRollMode.Forward, CalendarId = "USPTO", CalendarVersion = "2027.1", SkippedDays = [] },
                },
            ],
            Facts = [],
            Authorities = [],
        },
        EventKind = PlanEventKind.Task,
        TypeCode = "PAT.RESP.OA",
        DueDate = new LocalDate(2027, 3, 1),
    };

    private async Task<PlanExecutionResult> ExecuteOfficeZonePlanAsync(IReadOnlyDictionary<string, string>? zones)
    {
        var plan = new OutcomePlan
        {
            SchemaVersion = OutcomePlan.SupportedSchemaVersion,
            Source = new PlanSource { ActionId = ParentEvent.ToString("D"), ActionTypeCode = "US.PAT.OA.NONFINAL.MAILED" },
            AsOf = new LocalDate(2026, 12, 1),
            Release = "2027.Q1-full-draft",
            EngineVersion = "engine-1",
            CalendarVersions = ["USPTO 2027.1"],
            Intents = [OfficeZoneTask("auto", ContentGate.Auto), OfficeZoneTask("held", ContentGate.Confirm)],
            Diagnostics = [],
        };
        var executor = Sprk.Bff.Api.Tests.Services.Rules.Execution.Core.RenewalGuards.Executor(
            new OutcomeHandlerRegistry([new CreateTaskHandler()]), Creator(TheSourceActionNames(ActionInternalContact)));
        return await executor.ExecuteAsync(
            new PlanExecutionRequest(OfficeZoneRun, ParentEvent, Guid.Parse("a0130000-0000-4000-8000-0000000411b1"), null, "2027.Q1-full-draft",
                "settings-1", FixedCorrelation, plan, OfficeZones: zones),
            CancellationToken.None);
    }

    [Fact(DisplayName = "411-pre: an Auto Task and a held Task item are created with the office zone of their roll's calendar, through the executor and the one server create")]
    public async Task EngineTasks_CarryTheOfficeZone_ThroughTheExecutor()
    {
        TheSourceActionUnder(OrdinaryMatter);

        var result = await ExecuteOfficeZonePlanAsync(new Dictionary<string, string> { ["USPTO"] = "America/New_York", ["EPO"] = "Europe/Berlin" });

        result.State.Should().Be(PlanExecutionState.Executed);
        _creates.Should().HaveCount(2, "the Auto Task and the held item's claim row");
        foreach (var (_, _, fields) in _creates)
        {
            StringOf(fields, EngineEventColumns.OfficeTimeZone).Should().Be("America/New_York",
                "the engine route lifts the writer-only refusal, and a held item keeps the zone for its 409b confirm");
        }
    }

    [Theory(DisplayName = "411-pre must-fire: with no calendars for the release, or a zone the pinned-TZDB check refuses, both rows are created without a zone (never UTC)")]
    [InlineData(null)]
    [InlineData("Mars/Olympus")]
    [InlineData("UTC+01")]
    public async Task EngineTasks_WithNoUsableZone_AreCreatedWithoutOne(string? zone)
    {
        TheSourceActionUnder(OrdinaryMatter);

        var result = await ExecuteOfficeZonePlanAsync(zone is null ? null : new Dictionary<string, string> { ["USPTO"] = zone });

        result.State.Should().Be(PlanExecutionState.Executed, "a missing zone never refuses the create");
        _creates.Should().HaveCount(2);
        foreach (var (_, _, fields) in _creates)
            fields.Should().NotContainKey(EngineEventColumns.OfficeTimeZone);
    }
}
