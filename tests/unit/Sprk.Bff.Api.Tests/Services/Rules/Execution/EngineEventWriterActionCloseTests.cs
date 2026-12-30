using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 405b part 2 (ruling R4): the engine writer's close by Action. It reuses the close's write for a renewal period's open
/// Task: Completed, Abandoned or (task 405ad) Not applicable, the application as the system actor, on the row version its caller read. Only
/// <see cref="EngineEventWriter.CloseByActionAsync"/> takes the route; every other route method refuses it, and it refuses every other route.
/// </summary>
public sealed class EngineEventWriterActionCloseTests
{
    private static readonly Guid Run = Guid.Parse("40520000-0000-4000-8000-00000000a11a");
    private static readonly EngineRunRoute Route = new(EngineRunKind.ActionClose, Run);
    private static readonly DateOnly Due = new(2027, 3, 1);
    private static readonly DateOnly Day = new(2027, 1, 20);

    private readonly MissWorld _world = new();

    private static EngineEventStamp Stamp => new(EventOutcomeTestData.RuleKey, "3", RulesReleaseFiles.ReleaseId, EventOutcomeTestData.ContentHash);

    private static EngineEventActionClose Close(Guid id, ContentCompletionOutcome outcome = ContentCompletionOutcome.Completed, long version = 1) =>
        new(id, Stamp, MissWorld.SourceAction, outcome, Day, version);

    private Task<EngineEventWriteResult> CloseAsync(EngineEventActionClose close, EngineRunRoute? route = null) =>
        _world.Writer().CloseByActionAsync(route ?? Route, close, CancellationToken.None);

    [Theory(DisplayName = "405b part 2 must-fire: a close by Action writes the outcome's status, the outcome, the Action's run id and the application as the system closer, in one conditional write")]
    [InlineData("period:3/instruction", ContentCompletionOutcome.Completed)]
    [InlineData("period:3/due", ContentCompletionOutcome.Completed)]
    [InlineData("period:3/grace", ContentCompletionOutcome.Completed)]
    [InlineData("period:3/due", ContentCompletionOutcome.Abandoned)]
    [InlineData("period:3/instruction", ContentCompletionOutcome.NotApplicable)]
    [InlineData("period:3/due", ContentCompletionOutcome.NotApplicable)]
    [InlineData("period:3~4051ee00aaaa4000800000000000c105/due", ContentCompletionOutcome.Completed)] // task 405ah: a period with a mark
    public async Task ACloseByAction_WritesTheOutcome_AsTheSystemActor(string member, ContentCompletionOutcome outcome)
    {
        var task = _world.AddTask(Due, member: member);

        var result = await CloseAsync(Close(task.Id, outcome));

        result.Outcome.Should().Be(EngineEventWriteOutcome.Written);
        var completed = outcome == ContentCompletionOutcome.Completed;
        var fields = _world.Writes.Should().ContainSingle().Subject.Should().ContainSingle().Subject.Fields;
        fields.Keys.Should().BeEquivalentTo(
            new[] { EventStateColumns.StatusCode, EventStateColumns.StateCode, EngineEventColumns.CompletionOutcome, EngineEventColumns.RunId, EngineEventColumns.FieldProvenance }
                .Concat(completed ? [EventStateColumns.CompletedDate] : []),
            "no stamp is rewritten");
        fields[EventStateColumns.StatusCode].Should().Be(new OptionSetValue(completed ? EventStatusCode.Completed : EventStatusCode.Closed));
        fields[EngineEventColumns.CompletionOutcome].Should().Be(new OptionSetValue(CompletionOutcomeChoice.Of(outcome)));
        fields[EngineEventColumns.RunId].Should().Be(Run.ToString("D"));
        if (completed)
            fields[EventStateColumns.CompletedDate].Should().Be(new DateTime(2027, 1, 20));
        ((string)fields[EngineEventColumns.FieldProvenance]).Should()
            .Contain("\"closedBy\":\"" + MissWorld.App.ToString("D")).And.Contain("\"source\":\"Engine\"").And.Contain("\"closedOn\":\"2027-01-20\"")
            .And.NotContain("\"source\":\"Human\"");
    }

    public static TheoryData<string> RefusedRows() => new(RowCases.Keys);

    private static readonly Dictionary<string, (Func<MissWorld, Entity> Arrange, string Code)> RowCases = new()
    {
        ["created by a person"] = (w => w.AddTask(Due, member: "period:3/due", creator: MissWorld.Person), EngineEventWriter.NotEngineTaskCode),
        ["created on a person's behalf"] = (w => w.AddTask(Due, member: "period:3/due", onBehalf: true), EngineEventWriter.NotEngineTaskCode),
        ["created by the BFF for a person"] = (w => w.AddTask(Due, member: "period:3/due", forPerson: true), EngineEventWriter.NotEngineTaskCode),
        ["not engine-stamped"] = (w => With(w.AddTask(Due, member: "period:3/due"), EngineEventColumns.ContentHash, null), EngineEventWriter.NotEngineEventCode),
        ["another rule's row"] = (w => w.AddTask(Due, member: "period:3/due", ruleKey: "US-PAT-OTHER"), EngineEventWriter.RuleKeyMismatchCode),
        ["completed"] = (w => w.AddTask(Due, member: "period:3/due", status: EventStatusCode.Completed), EngineEventWriter.NotOpenCode),
        ["cancelled"] = (w => w.AddTask(Due, member: "period:3/due", status: EventStatusCode.Cancelled), EngineEventWriter.NotOpenCode),
        ["held for confirmation"] = (w => With(w.AddTask(Due, member: "period:3/due"), EngineEventColumns.ConfirmationState,
            new OptionSetValue((int)EngineConfirmationState.Pending)), EngineEventWriter.NotOpenCode),
        ["not a renewal Task"] = (w => w.AddTask(Due, member: "respond/final"), EngineEventWriter.ActionCloseNotRenewalTaskCode),
        ["the period's own claim row"] = (w => w.AddTask(Due, member: "period:3"), EngineEventWriter.ActionCloseNotRenewalTaskCode),
        ["member key changed since create"] = (w => With(w.AddTask(Due, member: "period:4/due"), EngineEventColumns.MemberKey, "period:3/due"), ExecutorCodes.SealRefused),
        ["an intent key of another member"] = (w => With(w.AddTask(Due, member: "period:4/due"), EngineEventColumns.MemberKey, "period:3/due").Sealed(), EngineEventWriter.MatchKeyChangedCode),
        ["another Action's Task"] = (w => With(w.AddTask(Due, member: "period:3/due"), EngineEventColumns.SourceAction,
            new EntityReference(EngineEventColumns.Table, Guid.NewGuid())), EngineEventWriter.MatchKeyChangedCode),
    };

    [Theory(DisplayName = "405b part 2 must-fire: a row that is not the engine's own open renewal Task is refused under its own code, nothing written")]
    [MemberData(nameof(RefusedRows))]
    public async Task ARowThatIsNotTheEnginesOpenRenewalTask_IsRefused(string name)
    {
        var (arrange, code) = RowCases[name];
        var row = arrange(_world);

        (await CloseAsync(Close(row.Id))).Should().BeEquivalentTo(EngineEventWriteResult.Refused(code));

        _world.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "405b part 2: a row changed since the caller read it, or between this read and the write, is a Conflict; a missing row is NotFound; nothing is written")]
    public async Task AChangedOrMissingRow_IsNotWritten()
    {
        var task = _world.AddTask(Due, member: "period:3/due");

        (await CloseAsync(Close(task.Id, version: 2))).Outcome.Should().Be(EngineEventWriteOutcome.Conflict);
        _world.ChangeBeforeWrite = task.Id;
        (await CloseAsync(Close(task.Id))).Outcome.Should().Be(EngineEventWriteOutcome.Conflict);
        (await CloseAsync(Close(Guid.NewGuid()))).Outcome.Should().Be(EngineEventWriteOutcome.NotFound);

        _world.Writes.Should().BeEmpty();
        _world.Status(task.Id).Should().Be(EventStatusCode.Open);
    }

    [Fact(DisplayName = "405b part 2 must-fire: an incomplete stamp, an empty id or day, any other outcome and an unknown application are refused, nothing written")]
    public async Task AMalformedClose_IsRefused()
    {
        var task = _world.AddTask(Due, member: "period:3/due");

        (await CloseAsync(Close(task.Id) with { Stamp = Stamp with { ContentHash = "x" } })).ReasonCode.Should().Be(EngineEventWriter.StampIncompleteCode);
        foreach (var close in new[]
                 {
                     Close(Guid.Empty), Close(task.Id) with { SourceActionId = Guid.Empty }, Close(task.Id) with { ClosedOn = default },
                     Close(task.Id, ContentCompletionOutcome.Missed), Close(task.Id, ContentCompletionOutcome.Waived), Close(task.Id, ContentCompletionOutcome.Extended),
                 })
            (await CloseAsync(close)).ReasonCode.Should().Be(EngineEventWriter.CloseShapeCode);
        _world.AppIdentity = Guid.Empty;
        (await CloseAsync(Close(task.Id))).ReasonCode.Should().Be(EngineEventWriter.ActionCloseActorUnknownCode);

        _world.Queries.Should().BeEmpty("each is refused before any read");
        _world.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "405b part 2 must-fire: the route belongs to this method alone: it refuses every other kind, and every other method refuses it")]
    public async Task TheRoute_IsThisMethodsAlone()
    {
        var task = _world.AddTask(Due, member: "period:3/due");
        foreach (var kind in Enum.GetValues<EngineRunKind>().Where(k => k is not (EngineRunKind.ActionClose or EngineRunKind.Unknown)))
            (await CloseAsync(Close(task.Id), new EngineRunRoute(kind, Run))).ReasonCode.Should().Be(EngineEventWriter.ActionCloseRouteCode, kind.ToString());
        (await CloseAsync(Close(task.Id), new EngineRunRoute(EngineRunKind.ActionClose, Guid.Empty))).ReasonCode.Should().Be(EngineEventWriter.RouteUnknownCode);

        var writer = _world.Writer();
        var personClose = new EngineEventUpdate(task.Id, Stamp)
        {
            CompletionOutcome = CompletionOutcomeChoice.Of(ContentCompletionOutcome.Completed),
            StatusCode = EventStatusCode.Completed,
            CompletedDate = Day,
            ClosedBy = MissWorld.Person,
            ClosedOn = Day,
        };
        (await writer.CloseAsync(Route, [personClose], CancellationToken.None)).Outcome.Should().Be(EngineEventWriteOutcome.Refused);
        (await writer.UpdateAsync(Route, new EngineEventUpdate(task.Id, Stamp) { DueDate = Day }, CancellationToken.None)).Outcome.Should().Be(EngineEventWriteOutcome.Refused);
        (await writer.MarkMissedAsync(Route, new EngineEventMiss(task.Id, Stamp, Due, Day), CancellationToken.None)).ReasonCode.Should().Be(EngineEventWriter.MissRouteCode);

        _world.Writes.Should().BeEmpty();
    }

    [Theory(DisplayName = "405b part 2: the member keys read as a period's Tasks and as its claim, exactly")]
    [InlineData("period:3/instruction", 3, null, null)]
    [InlineData("period:3/due", 3, 3, null)]
    [InlineData("period:12/grace", 12, 12, null)]
    [InlineData("period:3", null, null, 3)]
    [InlineData("period:3/", null, null, null)]
    [InlineData("period:03/due", null, null, null)]
    [InlineData("period:03", null, null, null)]
    [InlineData("period:-3", null, null, null)]
    [InlineData("period: 3", null, null, null)]
    [InlineData("period:", null, null, null)]
    [InlineData("period:/due", null, null, null)]
    [InlineData("period:3/due/x", null, null, null)]
    [InlineData("Period:3/due", null, null, null)]
    [InlineData("design:9/period:3/due", null, null, null)]
    [InlineData("period:3~4051ee00aaaa4000800000000000c105/instruction", 3, null, null)] // task 405ah: a period with a mark
    [InlineData("period:3~4051ee00aaaa4000800000000000c105/due", 3, 3, null)]
    [InlineData("period:3~4051ee00aaaa4000800000000000c105", null, null, 3)]
    [InlineData("period:3~4051ee00aaaa4000800000000000c10", null, null, null)]
    [InlineData("period:3~4051EE00AAAA4000800000000000C105/due", null, null, null)]
    [InlineData("", null, null, null)]
    [InlineData(null, null, null, null)]
    public void MemberKeys_AreReadExactly(string? key, int? task, int? dueOrGrace, int? claim)
    {
        RenewalTaskMember.TaskPeriodOf(key).Should().Be(task);
        RenewalTaskMember.DueOrGracePeriodOf(key).Should().Be(dueOrGrace);
        RenewalTaskMember.ClaimPeriodOf(key).Should().Be(claim);
    }

    [Fact(DisplayName = "405b part 2: a claim's intent key binds its version under its own kind only; a Task's key never passes for a claim's, nor the reverse")]
    public void AClaimsKey_IsItsOwnKind()
    {
        var claim = _world.AddTask(Due, member: "period:3", version: 5);
        claim[EngineEventColumns.IntentKey] = IntentId.Compute(MissWorld.SourceAction.ToString("D"), EventOutcomeTestData.RuleKey, 4, IntentKind.RaiseRenewal, "period:3");
        claim.Sealed();
        var task = _world.AddTask(Due, member: "period:3/due");

        EngineTaskRow.CreatingVersionOf(claim.Verified(MissWorld.App), MissWorld.SourceAction, IntentKind.RaiseRenewal).Should().Be(4, "the creating version, not the stamped one");
        EngineTaskRow.CreatingVersionOf(claim.Verified(MissWorld.App), MissWorld.SourceAction).Should().BeNull();
        EngineTaskRow.CreatingVersionOf(task.Verified(MissWorld.App), MissWorld.SourceAction, IntentKind.RaiseRenewal).Should().BeNull();
        EngineTaskRow.CreatingVersionOf(task.Verified(MissWorld.App), MissWorld.SourceAction).Should().Be(3);
    }

    private static Entity With(Entity row, string column, object? value)
    {
        row[column] = value;
        return row;
    }
}
