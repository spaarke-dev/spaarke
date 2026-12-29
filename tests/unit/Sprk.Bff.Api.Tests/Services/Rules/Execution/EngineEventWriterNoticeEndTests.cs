using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events.RightNoticeSamples;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 405d: the engine ends a notice on a right itself (<see cref="RightNotice.EndAsync"/>, <see cref="EngineEventWriter.EndNoticeAsync"/>):
/// on the version its caller read, for the caller's reason, as Completed, Not applicable or Abandoned, and with no completion Action.
/// </summary>
public sealed class EngineEventWriterNoticeEndTests
{
    private static readonly Guid Run = Guid.Parse("405d0000-0000-4000-8000-00000000e11d");
    private static readonly DateOnly Due = new(2027, 3, 1);
    private static readonly DateOnly Day = new(2027, 1, 20);

    private readonly MissWorld _world = new();

    private static RightNoticeEnd End(Guid id, ContentCompletionOutcome outcome = ContentCompletionOutcome.NotApplicable, RightNoticeKind? kind = null) =>
        new(id, 1, MissWorld.Right, kind ?? Never, outcome, "sample.corrected", Day, Run);

    private Task<EngineEventWriteResult> EndAsync(RightNoticeEnd end) => _world.Notice().EndAsync(end, CancellationToken.None);

    [Theory(DisplayName = "405d must-fire: the end of a notice writes the outcome with its status, the caller's run and the application as the closer, in one conditional write, and records no Action")]
    [InlineData(ContentCompletionOutcome.Completed)]
    [InlineData(ContentCompletionOutcome.NotApplicable)]
    [InlineData(ContentCompletionOutcome.Abandoned)]
    public async Task AnEnd_IsWritten_AsTheSystemActor(ContentCompletionOutcome outcome)
    {
        var task = _world.AddNotice(Due, Never);

        (await EndAsync(End(task.Id, outcome))).Outcome.Should().Be(EngineEventWriteOutcome.Written);

        var completed = outcome == ContentCompletionOutcome.Completed;
        var fields = _world.Writes.Should().ContainSingle().Subject.Should().ContainSingle().Subject.Fields;
        fields[EventStateColumns.StatusCode].Should().Be(new OptionSetValue(completed ? EventStatusCode.Completed : EventStatusCode.Closed));
        fields[EngineEventColumns.CompletionOutcome].Should().Be(new OptionSetValue(CompletionOutcomeChoice.Of(outcome)));
        fields[EngineEventColumns.RunId].Should().Be(Run.ToString("D"));
        fields.ContainsKey(EventStateColumns.CompletedDate).Should().Be(completed);
        ((string)fields[EngineEventColumns.FieldProvenance]).Should().Contain("\"closedBy\":\"" + MissWorld.App.ToString("D")).And.Contain("\"source\":\"Engine\"")
            .And.NotContain("\"source\":\"Human\"");
        _world.Creator.Creates.Should().BeEmpty();
        _world.Submitted.Should().BeEmpty();
    }

    private static readonly Dictionary<string, (Func<MissWorld, Entity> Arrange, string Code)> RowCases = new()
    {
        ["a rule's Task"] = (w => w.AddTask(Due, member: "respond/final"), EngineEventWriter.RuleKeyMismatchCode),
        ["another kind"] = (w => w.AddNotice(Due, Open), EngineEventWriter.RuleKeyMismatchCode),
        ["the kind's key on another type"] = (w => Sealed(w.AddNotice(Due, Never), CreateTaskHandler.TypeCodeColumn, "SYS.HELD_FIELD_CHANGE"), EngineEventWriter.NotNoticeCode),
        ["the kind's key on another kind's member"] = (w => Sealed(w.AddNotice(Due, Never), EngineEventColumns.MemberKey, Member(Open)), EngineEventWriter.NotNoticeCode),
        ["created by a person"] = (w => With(w.AddNotice(Due, Never), "createdby", new EntityReference("systemuser", MissWorld.Person)), EngineEventWriter.MatchKeyChangedCode),
        ["changed since its create"] = (w => With(w.AddNotice(Due, Never), EngineEventColumns.MemberKey, Member(Never, "s2")), ExecutorCodes.SealRefused),
        ["an intent key of another subject"] = (w => Sealed(w.AddNotice(Due, Never), EngineEventColumns.MemberKey, Member(Never, "s2")), EngineEventWriter.MatchKeyChangedCode),
        ["completed"] = (w => w.AddNotice(Due, Never, status: EventStatusCode.Completed), EngineEventWriter.NotOpenCode),
        ["cancelled"] = (w => w.AddNotice(Due, Never, status: EventStatusCode.Cancelled), EngineEventWriter.NotOpenCode),
    };

    public static TheoryData<string> RefusedRows() => new(RowCases.Keys);

    [Theory(DisplayName = "405d must-fire: a row that is not the engine's own open notice of this kind is refused under its own code, nothing written")]
    [MemberData(nameof(RefusedRows))]
    public async Task ARowThatIsNotAnOpenNoticeOfTheKind_IsRefused(string name)
    {
        var (arrange, code) = RowCases[name];

        (await EndAsync(End(arrange(_world).Id))).Should().BeEquivalentTo(EngineEventWriteResult.Refused(code));

        _world.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "405d must-fire: a notice of another right is not ended; a row changed since the caller read it, or between the read and the write, is a Conflict; a missing one is NotFound")]
    public async Task AnotherRight_AChangedOrMissingRow_IsNotWritten()
    {
        var task = _world.AddNotice(Due, Never);

        (await EndAsync(End(task.Id) with { RightId = Guid.NewGuid() })).Outcome.Should().Be(EngineEventWriteOutcome.Refused);
        (await EndAsync(End(task.Id) with { RowVersion = 2 })).Outcome.Should().Be(EngineEventWriteOutcome.Conflict);
        _world.ChangeBeforeWrite = task.Id;
        (await EndAsync(End(task.Id))).Outcome.Should().Be(EngineEventWriteOutcome.Conflict);
        (await EndAsync(End(Guid.NewGuid()))).Outcome.Should().Be(EngineEventWriteOutcome.NotFound);

        _world.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "405d must-fire: an end that names no row, right, day, or reason in the form of a code, any other outcome, a kind that is not listed and an unknown application are refused before any read")]
    public async Task AMalformedEnd_IsRefused()
    {
        var task = _world.AddNotice(Due, Never);

        foreach (var end in new[]
                 {
                     End(Guid.Empty), End(task.Id) with { RightId = Guid.Empty }, End(task.Id) with { EndedOn = default }, End(task.Id) with { Reason = "" },
                     End(task.Id) with { Reason = "A sentence with a Name" }, End(task.Id, ContentCompletionOutcome.Missed), End(task.Id, ContentCompletionOutcome.Waived),
                     End(task.Id, ContentCompletionOutcome.Extended),
                 })
            (await EndAsync(end)).ReasonCode.Should().Be(EngineEventWriter.CloseShapeCode);
        (await EndAsync(End(task.Id, kind: Unlisted))).ReasonCode.Should().Be(RightNotice.KindNotListedCode);
        (await EndAsync(End(task.Id) with { RunId = Guid.Empty })).ReasonCode.Should().Be(EngineEventWriter.RouteUnknownCode);
        _world.AppIdentity = Guid.Empty;
        (await EndAsync(End(task.Id))).ReasonCode.Should().Be(EngineEventWriter.NoticeEndActorUnknownCode);

        _world.Queries.Should().BeEmpty();
        _world.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "405d must-fire: the route belongs to the end alone: it refuses every other kind, and every other method refuses it")]
    public async Task TheRoute_IsThisMethodsAlone()
    {
        var task = _world.AddNotice(Due, Never);
        var writer = _world.Writer();
        var route = new EngineRunRoute(EngineRunKind.NoticeEnd, Run);
        var end = new EngineEventNoticeEnd(task.Id, Never, MissWorld.Right, ContentCompletionOutcome.Completed, "sample.corrected", Day, 1);
        var stamp = task.Verified(MissWorld.App).Stamp;

        foreach (var kind in Enum.GetValues<EngineRunKind>().Where(k => k is not (EngineRunKind.NoticeEnd or EngineRunKind.Unknown)))
            (await writer.EndNoticeAsync(new EngineRunRoute(kind, Run), end, Kinds, CancellationToken.None)).ReasonCode.Should().Be(EngineEventWriter.NoticeEndRouteCode, kind.ToString());

        (await writer.UpdateAsync(route, new EngineEventUpdate(task.Id, stamp) { DueDate = Day }, CancellationToken.None)).Outcome.Should().Be(EngineEventWriteOutcome.Refused);
        (await writer.MarkMissedAsync(route, new EngineEventMiss(task.Id, stamp, Due, Day), CancellationToken.None)).ReasonCode.Should().Be(EngineEventWriter.MissRouteCode);
        (await writer.CloseByActionAsync(route, new EngineEventActionClose(task.Id, stamp, MissWorld.SourceAction, ContentCompletionOutcome.Completed, Day, 1), CancellationToken.None))
            .ReasonCode.Should().Be(EngineEventWriter.ActionCloseRouteCode);
        (await writer.CloseAsync(route, [new EngineEventUpdate(task.Id, stamp)
        {
            CompletionOutcome = CompletionOutcomeChoice.Of(ContentCompletionOutcome.Completed), StatusCode = EventStatusCode.Completed, CompletedDate = Day,
            ClosedBy = MissWorld.Person, ClosedOn = Day,
        }], CancellationToken.None)).Outcome.Should().Be(EngineEventWriteOutcome.Refused);

        _world.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "405d must-fire: the miss write refuses a notice of any kind, listed or not: it stays open")]
    public async Task TheMissWrite_RefusesANotice()
    {
        var task = _world.AddNotice(Due, Unlisted);

        (await _world.Writer().MarkMissedAsync(new EngineRunRoute(EngineRunKind.Miss, Run),
                new EngineEventMiss(task.Id, task.Verified(MissWorld.App).Stamp, Due, Due.AddDays(1)), CancellationToken.None))
            .ReasonCode.Should().Be(EngineEventWriter.MissNoticeCode);

        _world.Writes.Should().BeEmpty();
    }

    private static Entity With(Entity row, string column, object? value)
    {
        row[column] = value;
        return row;
    }

    private static Entity Sealed(Entity row, string column, object? value) => With(row, column, value).Sealed();
}
