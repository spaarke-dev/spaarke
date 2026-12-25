using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;

/// <summary>
/// spaarke-rules-engine-r1 task 411a (design decision 2): the engine writer's Miss route. It reuses the close's write: Closed (659490003), outcome
/// Missed (100000004), the miss's run id, and the application's own systemuser in the outcome's provenance as the system actor, never a person.
/// Only <see cref="EngineEventWriter.MarkMissedAsync"/> takes the route; every other route method refuses it, and it refuses every other route.
/// </summary>
public sealed class EngineEventWriterMissTests
{
    private static readonly Guid Run = Guid.Parse("41100000-0000-4000-8000-00000000a11a");
    private static readonly EngineRunRoute Route = new(EngineRunKind.Miss, Run);
    private static readonly DateOnly Due = new(2027, 3, 1);
    private static readonly DateOnly MissedOn = new(2027, 3, 2);

    private readonly MissWorld _world = new();

    private static EngineEventStamp Stamp => new(EventOutcomeTestData.RuleKey, "3", "2027.Q1-full-draft", EventOutcomeTestData.ContentHash);

    private static EngineEventMiss Miss(Guid id, DateOnly? due = null) => new(id, Stamp, due ?? Due, MissedOn);

    [Fact(DisplayName = "411a (must fire): a miss writes Closed, outcome Missed, the run id, and the application as the system closer, in one conditional write")]
    public async Task AMiss_WritesClosedMissed_WithTheApplicationAsTheSystemActor()
    {
        var task = _world.AddTask(Due);

        var result = await _world.Writer().MarkMissedAsync(Route, Miss(task.Id), CancellationToken.None);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Written);
        var fields = _world.Writes.Should().ContainSingle().Subject.Should().ContainSingle().Subject.Fields;
        fields.Keys.Should().BeEquivalentTo(
            [EventStateColumns.StatusCode, EventStateColumns.StateCode, EngineEventColumns.CompletionOutcome, EngineEventColumns.RunId, EngineEventColumns.FieldProvenance],
            "a miss is a close: no completed date, no rule stamp rewritten");
        fields[EventStateColumns.StatusCode].Should().Be(new OptionSetValue(659490003));
        fields[EventStateColumns.StateCode].Should().Be(new OptionSetValue(EventStatusCode.StateActive));
        fields[EngineEventColumns.CompletionOutcome].Should().Be(new OptionSetValue(100000004));
        CompletionOutcomeChoice.Of(ContentCompletionOutcome.Missed).Should().Be(100000004);
        fields[EngineEventColumns.RunId].Should().Be(Run.ToString("D"));
        ((string)fields[EngineEventColumns.FieldProvenance]).Should()
            .Contain("\"closedBy\":\"" + MissWorld.App.ToString("D")).And.Contain("\"source\":\"Engine\"").And.Contain("\"closedOn\":\"2027-03-02\"")
            .And.NotContain(MissWorld.Person.ToString("D")).And.NotContain("\"source\":\"Human\"");
    }

    [Fact(DisplayName = "411a (idempotent): a repeat of the same miss finds the row Closed and writes nothing")]
    public async Task ARepeat_WritesNothing()
    {
        var task = _world.AddTask(Due);
        (await _world.Writer().MarkMissedAsync(Route, Miss(task.Id), CancellationToken.None)).Outcome.Should().Be(EngineEventWriteOutcome.Written);

        var again = await _world.Writer().MarkMissedAsync(Route, Miss(task.Id), CancellationToken.None);

        again.Should().BeEquivalentTo(EngineEventWriteResult.Refused(EngineEventWriter.NotOpenCode));
        _world.Writes.Should().ContainSingle();
    }

    public static TheoryData<string> RefusedRows() => new(RowCases.Keys);

    private static readonly Dictionary<string, (Func<MissWorld, Entity> Arrange, string Code)> RowCases = new()
    {
        // The K3 trust rule (ReadOfficeTimeZone's): a stamped row a person made, or one made on a person's behalf or for a person, is not the engine's.
        ["created by a person"] = (w => w.AddTask(Due, creator: MissWorld.Person), EngineEventWriter.NotEngineTaskCode),
        ["created on a person's behalf"] = (w => w.AddTask(Due, onBehalf: true), EngineEventWriter.NotEngineTaskCode),
        ["created by the BFF for a person"] = (w => w.AddTask(Due, forPerson: true), EngineEventWriter.NotEngineTaskCode),
        ["not engine-stamped"] = (w => Strip(w.AddTask(Due), EngineEventColumns.ContentHash), EngineEventWriter.NotEngineEventCode),
        ["completed"] = (w => w.AddTask(Due, status: EventStatusCode.Completed), EngineEventWriter.NotOpenCode),
        ["cancelled"] = (w => w.AddTask(Due, status: EventStatusCode.Cancelled), EngineEventWriter.NotOpenCode),
        ["held for confirmation"] = (w => With(w.AddTask(Due), EngineEventColumns.ConfirmationState, new OptionSetValue((int)EngineConfirmationState.Pending)), EngineEventWriter.NotOpenCode),
        ["a watch item"] = (w => w.AddTask(Due, member: "watch"), EngineEventWriter.MissWatchItemCode),
        ["its due date moved"] = (w => w.AddTask(Due.AddDays(7)), EngineEventWriter.MissDueDateChangedCode),
        ["its due date cleared"] = (w => Strip(w.AddTask(Due), EventStateColumns.DueDate), EngineEventWriter.MissDueDateChangedCode),
        ["another rule's row"] = (w => With(w.AddTask(Due), EngineEventColumns.RuleKey, "US-PAT-OTHER"), EngineEventWriter.RuleKeyMismatchCode),
    };

    [Theory(DisplayName = "411a (must fire): a row the miss may not close is refused and nothing is written")]
    [MemberData(nameof(RefusedRows))]
    public async Task ARowTheMissMayNotClose_IsRefused(string because)
    {
        var (arrange, code) = RowCases[because];
        var task = arrange(_world);

        var result = await _world.Writer().MarkMissedAsync(Route, Miss(task.Id), CancellationToken.None);

        result.Should().BeEquivalentTo(EngineEventWriteResult.Refused(code), because);
        _world.Writes.Should().BeEmpty();
    }

    [Theory(DisplayName = "411a (must not fire): every open-work status of an app-created engine Task is missed")]
    [InlineData(EventStatusCode.Draft)]
    [InlineData(EventStatusCode.Open)]
    [InlineData(EventStatusCode.OnHold)]
    [InlineData(EventStatusCode.Reassigned)]
    public async Task EveryOpenStatus_IsMissed(int status)
    {
        var task = _world.AddTask(Due, status: status);

        (await _world.Writer().MarkMissedAsync(Route, Miss(task.Id), CancellationToken.None)).Outcome.Should().Be(EngineEventWriteOutcome.Written);
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
        _world.Outcome(task.Id).Should().Be(100000004);
    }

    [Fact(DisplayName = "411a: a row changed between the read and the write is a Conflict and nothing is written")]
    public async Task AChangedRow_IsAConflict()
    {
        var task = _world.AddTask(Due);
        _world.ChangeBeforeWrite = task.Id;

        var result = await _world.Writer().MarkMissedAsync(Route, Miss(task.Id), CancellationToken.None);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Conflict);
        _world.Writes.Should().BeEmpty();
        _world.Status(task.Id).Should().Be(EventStatusCode.Open);
    }

    [Fact(DisplayName = "411a (must fire): the application's identity unread refuses the miss before any read; an unknown row is NotFound")]
    public async Task NoActor_AndNoRow()
    {
        var task = _world.AddTask(Due);
        _world.AppIdentity = Guid.Empty;
        (await _world.Writer().MarkMissedAsync(Route, Miss(task.Id), CancellationToken.None))
            .Should().BeEquivalentTo(EngineEventWriteResult.Refused(EngineEventWriter.MissActorUnknownCode));
        _world.Queries.Should().BeEmpty();

        _world.AppIdentity = MissWorld.App;
        (await _world.Writer().MarkMissedAsync(Route, Miss(Guid.NewGuid()), CancellationToken.None)).Outcome.Should().Be(EngineEventWriteOutcome.NotFound);
        _world.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "411a (must fire): an incomplete stamp or an empty row is refused before any read")]
    public async Task AMalformedMiss_IsRefused()
    {
        var task = _world.AddTask(Due);

        (await _world.Writer().MarkMissedAsync(Route, new EngineEventMiss(task.Id, Stamp with { ContentHash = "x" }, Due, MissedOn), CancellationToken.None))
            .ReasonCode.Should().Be(EngineEventWriter.StampIncompleteCode);
        (await _world.Writer().MarkMissedAsync(Route, Miss(Guid.Empty), CancellationToken.None))
            .ReasonCode.Should().Be(EngineEventWriter.InvalidEventCode);
        _world.Queries.Should().BeEmpty();
        _world.Writes.Should().BeEmpty();
    }

    [Theory(DisplayName = "411a (must fire): the miss route refuses every other run kind; an unknown route is route_unknown")]
    [InlineData((int)EngineRunKind.Evaluation)]
    [InlineData((int)EngineRunKind.Recalculation)]
    [InlineData((int)EngineRunKind.Closure)]
    [InlineData((int)EngineRunKind.Confirmation)]
    [InlineData((int)EngineRunKind.HeldChangeAccept)]
    public async Task TheMissRoute_RefusesOtherKinds(int kind)
    {
        var task = _world.AddTask(Due);

        (await _world.Writer().MarkMissedAsync(new EngineRunRoute((EngineRunKind)kind, Run), Miss(task.Id), CancellationToken.None))
            .ReasonCode.Should().Be(EngineEventWriter.MissRouteCode);
        (await _world.Writer().MarkMissedAsync(new EngineRunRoute(EngineRunKind.Miss, Guid.Empty), Miss(task.Id), CancellationToken.None))
            .ReasonCode.Should().Be(EngineEventWriter.RouteUnknownCode);
        _world.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "411a (must fire): the Miss route is refused by the close, the field update and the confirmation")]
    public async Task OtherRouteMethods_RefuseTheMissRoute()
    {
        var task = _world.AddTask(Due);
        var writer = _world.Writer();
        var close = new EngineEventUpdate(task.Id, Stamp)
        {
            CompletionOutcome = 100000004,
            StatusCode = EventStatusCode.Closed,
            ClosedBy = MissWorld.App,
            ClosedOn = MissedOn,
        };

        (await writer.CloseAsync(Route, [close], CancellationToken.None)).ReasonCode.Should().Be(EngineEventWriter.CloseRouteCode);
        (await writer.UpdateAsync(Route, new EngineEventUpdate(task.Id, Stamp) { FinalDueDate = Due }, CancellationToken.None)).ReasonCode
            .Should().Be(EngineEventWriter.CloseRouteCode);
        _world.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "411a: the writer's watch member key is the core's watch member key")]
    public void TheWatchMemberKey_IsTheCores()
    {
        var core = typeof(Spaarke.Rules.Evaluation.Evaluator).Assembly.GetType("Spaarke.Rules.Evaluation.RuleTypes.WatchEvaluator", throwOnError: true)!
            .GetField("MemberKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetRawConstantValue();

        core.Should().Be(EngineEventWriter.WatchMemberKey);
    }

    private static Entity Strip(Entity row, string column)
    {
        row.Attributes.Remove(column);
        return row;
    }

    private static Entity With(Entity row, string column, object value)
    {
        row[column] = value;
        return row;
    }
}
