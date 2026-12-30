using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Deletion;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>Task 405an: a raise for a period whose claim went with an Action that a person deleted. The real intake over the same docket.</summary>
public sealed partial class IpRenewalCompletionIntakeTests
{
    private static readonly IpRenewalCompletionResult DeletedByPerson = new(IpRenewalCompletionState.Refused, IpRenewalCompletionCodes.DeletedByPerson);

    /// <summary>What a delete leaves: no claim, and the period's mark as the application wrote it.</summary>
    private Entity PeriodIsDeleted()
    {
        _ip.Paid(N, "2027-01-15");
        _world.Rows.TryRemove(Claim, out _);
        var mark = RunRecorder.DeletionMarkRequest(new ActionDeletionMark(MissWorld.SourceAction, Right, N, [], MissWorld.Person, Instant.FromUtc(2027, 1, 10, 9, 0)),
            ofPeriod: true, Guid.NewGuid()).Target;
        mark["createdby"] = mark["modifiedby"] = new EntityReference("systemuser", MissWorld.App);
        return _world.Rows[mark.Id] = mark;
    }

    [Fact(DisplayName = "405an must-fire: a raise for a period deleted by a person ends with its own code, writes nothing, and is logged as an error with the right and the period")]
    public async Task APeriodDeletedByAPerson_EndsWithItsOwnCode()
    {
        PeriodIsDeleted();
        var task = _world.AddTask(Due, member: $"period:{N}/due").Id;

        (await RaiseAsync(Raise())).Should().Be(DeletedByPerson);

        NothingWritten(task);
        var error = _log.Entries.Where(e => e.Level == LogLevel.Error).Should().ContainSingle().Subject;
        error.Text.Should().Contain(Right.ToString()).And.Contain(IpRenewalCompletionCodes.DeletedByPerson);
        error.Values.Should().Contain(v => Equals(v.Value, N));
        IpRenewalCompletionCodes.All.Should().Contain([IpRenewalCompletionCodes.DeletedByPerson, IpRenewalCompletionCodes.DeletedUnreadable]);
    }

    [Fact(DisplayName = "405an must-not-fire: the period was raised again by another Action: its claim answers, not the old mark, and its Action is recorded")]
    public async Task APeriodRaisedAgain_IsRecorded()
    {
        PeriodIsDeleted();
        AddClaim(Guid.NewGuid(), N);

        (await RaiseAsync(Raise())).State.Should().Be(IpRenewalCompletionState.Enqueued);
    }

    [Fact(DisplayName = "405an must-not-fire: a claim that is not verified is there: refused as before, never with the final code of an old mark")]
    public async Task AnUnverifiedClaimBesideAnOldMark_IsNoPeriodClaim()
    {
        PeriodIsDeleted();
        AddClaim(Guid.NewGuid(), N, creator: MissWorld.Person);

        (await RaiseAsync(Raise())).Code.Should().Be(IpRenewalCompletionCodes.NoPeriodClaim);
    }

    [Theory(DisplayName = "405an must-fire: a mark that cannot be read or trusted is Unavailable, never no_period_claim; once it is read it is final")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AMarkThatCannotBeTold_IsUnavailable(bool fault)
    {
        var mark = PeriodIsDeleted();
        if (fault)
        {
            _world.Dataverse.SetupSequence(d => d.RetrieveAsync(RunRecorder.RunEntity, mark.Id, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("dataverse")).ReturnsAsync(mark);
        }
        else
        {
            mark["modifiedby"] = new EntityReference("systemuser", MissWorld.Person);
        }

        (await RaiseAsync(Raise())).Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Unavailable, IpRenewalCompletionCodes.DeletedUnreadable));

        mark["modifiedby"] = new EntityReference("systemuser", MissWorld.App);
        (await RaiseAsync(Raise())).Should().Be(DeletedByPerson);
    }

    [Fact(DisplayName = "405an must-not-fire: the mark of another period or another right says nothing about this one")]
    public async Task AnotherPeriodsMark_IsNotTaken()
    {
        var mark = PeriodIsDeleted();
        _world.Rows.TryRemove(mark.Id, out _);
        foreach (var (right, period) in new[] { (Right, N + 1), (MissWorld.Matter, N) })
        {
            var other = RunRecorder.DeletionMarkRequest(new ActionDeletionMark(MissWorld.SourceAction, right, period, [], null, Instant.FromUtc(2027, 1, 10, 9, 0)),
                ofPeriod: true, Guid.NewGuid()).Target;
            other["createdby"] = other["modifiedby"] = new EntityReference("systemuser", MissWorld.App);
            _world.Rows[other.Id] = other;
        }

        (await RaiseAsync(Raise())).Code.Should().BeOneOf(IpRenewalCompletionCodes.NoPeriodClaim, IpRenewalCompletionCodes.PeriodNeverRaised);
    }

    // ── The period's own completion Action was deleted ──

    [Fact(DisplayName = "405an must-fire: only the period's completion Action is deleted: the same raise records no Action and starts no evaluation; its code is not a final one for IP")]
    public async Task OnlyTheCompletionActionIsDeleted_TheSameRaiseRecordsNothing()
    {
        _ip.Paid(N, "2027-01-15");
        await _world.DeleteActionAsync((await RaiseAsync(Raise())).ActionEventId!.Value);
        _world.Submitted.Clear();

        (await RaiseAsync(Raise())).Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Refused, "rules.completion.deleted_by_person"));

        _world.Creator.Created.Should().ContainSingle("the one that was deleted");
        _world.Submitted.Should().BeEmpty();
        _world.Rows.Should().ContainKey(Claim);
    }

    // ── The Action the period was raised under was deleted, and the period's completion Action kept ──

    /// <summary>The period is recorded, and then the Action it was raised under is deleted alone: its completion Action is kept.</summary>
    private async Task<Entity> RecordedAndKeptAsync()
    {
        _ip.Paid(N, "2027-01-15");
        var kept = (await RaiseAsync(Raise())).ActionEventId!.Value;
        _world.Rows[MissWorld.SourceAction]["versionnumber"] = 1L;
        await _world.DeleteActionAsync(MissWorld.SourceAction);
        _world.Submitted.Clear();
        _world.Writes.Clear();
        _world.Creator.Created.Clear();
        _world.Rows.Should().NotContainKey(Claim, "the premise: the claim went with its Action");
        return _world.Rows[kept];
    }

    private void NothingRecorded()
    {
        _world.Creator.Created.Should().BeEmpty();
        _world.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "405an must-fire: a period whose completion Action was kept is recorded already, with that Action, also after it was filed under its right; nothing is recorded or evaluated")]
    public async Task AKeptCompletionAction_IsAlreadyRecorded()
    {
        var kept = await RecordedAndKeptAsync();

        (await RaiseAsync(Raise())).Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.AlreadyRecorded, null, kept.Id, 0));

        kept[EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", Right);
        (await RaiseAsync(Raise())).ActionEventId.Should().Be(kept.Id);
        NothingRecorded();
    }

    [Fact(DisplayName = "405an, 500b must-fire: the docket candidates of the right are not asked for beside its kept Actions: however many there are, the period is recorded already")]
    public async Task TheRightsCandidates_AreNotAskedFor()
    {
        var kept = await RecordedAndKeptAsync();
        for (var i = 0; i <= IpRenewalCompletionIntake.MaxRows; i++)
        {
            var id = Guid.NewGuid();
            _world.Rows[id] = new Entity(EngineEventColumns.Table, id)
            {
                [EngineEventRegardingLock.TypeCodeColumn] = Sprk.Bff.Api.Services.Rules.Intake.Gate.DocketCandidate.TypeCode,
                [EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Right),
            };
        }

        (await RaiseAsync(Raise())).Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.AlreadyRecorded, null, kept.Id, 0));
        NothingRecorded();
    }

    [Fact(DisplayName = "405an: a lapse of a period whose lapse Action was kept still closes the right's other open period Tasks, and is recorded already with the kept Action")]
    public async Task AKeptLapse_StillClosesTheRest()
    {
        _ip.Abandoned(N);
        var kept = (await RaiseAsync(Raise(IpRenewalOutcomeKind.LapseInstructed))).ActionEventId!.Value;
        _world.Rows[MissWorld.SourceAction]["versionnumber"] = 1L;
        await _world.DeleteActionAsync(MissWorld.SourceAction);
        var next = _world.AddTask(Due, member: $"period:{N + 1}/due", source: kept).Id;
        _ip.Closed(true);

        (await RaiseAsync(Raise(IpRenewalOutcomeKind.Lapsed))).Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.AlreadyRecorded, null, kept, 1));

        _world.Status(next).Should().Be(EventStatusCode.Closed);
    }

    [Theory(DisplayName = "405an must-not-fire: a kept Action that is changed, about another right, of another period or of another outcome does not record the period: the answer stays deleted by a person")]
    [InlineData("changed")]
    [InlineData("another right")]
    [InlineData("another period")]
    [InlineData("another outcome")]
    [InlineData("a person's row")]
    public async Task AnotherKeptAction_DoesNotRecordThePeriod(string what)
    {
        var kept = await RecordedAndKeptAsync();
        var source = new EntityReference(EngineEventColumns.Table, MissWorld.SourceAction);
        switch (what)
        {
            case "changed":
                kept[EngineEventColumns.BaseDate] = new DateTime(2027, 1, 16);
                break;
            case "a person's row":
                kept["createdby"] = new EntityReference("systemuser", MissWorld.Person);
                break;
            default:
                kept[EngineEventColumns.SourceAction] = source;
                var right = what == "another right" ? Guid.NewGuid() : Right;
                var type = what == "another outcome" ? RenewalReleaseTestData.LapseAction : RenewalReleaseTestData.PaidAction;
                kept[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, right);
                kept[Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events.CreateTaskHandler.TypeCodeColumn] = type;
                kept[EngineEventColumns.IntentKey] = Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events.CompletionActionKey.For(right, type, what == "another period" ? N + 1 : N);
                kept.Sealed();
                kept[EngineEventColumns.SourceAction] = null;
                break;
        }

        (await RaiseAsync(Raise())).Should().Be(DeletedByPerson);
        NothingRecorded();
    }

    [Fact(DisplayName = "405an must-fire: whether the kept Action's source Action exists cannot be read: Unavailable, and the same raise answers once it is read")]
    public async Task AKeptActionThatCannotBeProvenNow_IsUnavailable()
    {
        var kept = await RecordedAndKeptAsync();
        _world.Dataverse.Setup(d => d.RetrieveAsync(EngineEventColumns.Table, MissWorld.SourceAction, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("dataverse"));
        (await RaiseAsync(Raise())).Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Unavailable, IpRenewalCompletionCodes.Unavailable));

        _world.Dataverse.Setup(d => d.RetrieveAsync(EngineEventColumns.Table, MissWorld.SourceAction, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).Returns(SourceDeletedTestData.NotFound);
        (await RaiseAsync(Raise())).ActionEventId.Should().Be(kept.Id);
    }

    [Theory(DisplayName = "405an (uac-r2 2026-12-27) must-fire: the true outcome of a period closed by mistake whose Action was deleted is refused with a code of its own, whether the period's completion Action was kept or not; nothing is recorded, and it is logged as an error")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATrueOutcome_AfterTheDelete_IsRefusedWithItsOwnCode(bool kept)
    {
        var action = await RecordedAndKeptAsync();
        if (!kept)
            await _world.DeleteActionAsync(action.Id);

        var result = await RaiseAsync(Raise() with { SettlesMistake = true, DecisionRecordId = Guid.NewGuid() });

        result.Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Refused, "rules.ip_completion.mistake_after_delete"));
        NothingRecorded();
        _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Text.Contains(result.Code!));
        IpRenewalCompletionCodes.All.Should().Contain(result.Code!);
        IpRenewalCompletionIntake.MistakeAfterDeleteDetail.Should().Contain("deleted by a person").And.Contain("by hand").And.NotContainEquivalentOf("missed");
    }

    [Fact(DisplayName = "405an must-not-fire: the true outcome of a period closed by mistake whose completion Action alone was deleted before it is recorded; when the outcome was decided is never taken from the time the raise says")]
    public async Task ATrueOutcome_AfterItsPeriodsActionAloneWasDeleted_IsRecorded()
    {
        _ip.Paid(N, "2027-01-15");
        await _world.DeleteActionAsync((await RaiseAsync(Raise())).ActionEventId!.Value);
        var later = Instant.FromDateTimeOffset(WorldDeletion.DeletedAt) + Duration.FromHours(1);
        var settles = Raise() with { SettlesMistake = true, DecisionRecordId = Guid.NewGuid(), OccurredAt = later };

        (await RaiseAsync(settles)).Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Unavailable, "rules.completion.deleted_unreadable"));
        (await RaiseAsync(settles with { SettledAt = later })).State.Should().Be(IpRenewalCompletionState.Enqueued);
    }
}
