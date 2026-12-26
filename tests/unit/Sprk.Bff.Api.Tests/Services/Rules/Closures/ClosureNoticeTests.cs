using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events.RightNoticeSamples;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 405d: the close of a notice on a right. Its kind says how it is closed, not a release; the closure record is made in the
/// close's own transaction, whatever the renewal switch says; no completion Action; and a Task of no listed kind is answered as before. The real service,
/// writer and recorder (<see cref="ClosureTestRig"/>).
/// </summary>
public sealed class ClosureNoticeTests
{
    private static readonly Guid Notice = Guid.Parse("405d0000-0000-4000-8000-0000000000a1");

    private RenewalClosureTestRig _r = new();

    private ClosureTestRig Rig => _r.Rig;

    private Entity Given(RightNoticeKind kind, bool switchOn = true)
    {
        _r = new RenewalClosureTestRig(switchOn);
        Rig.NoticeKinds = Kinds;
        Rig.CatalogOverride = GenericCatalog();
        return Rig.Rows[Notice] = ClosureTestRig.RenewalTask(Notice).AsNotice(kind);
    }

    private Task<ClosureResult> CloseAsync(string outcome = "Completed", DateOnly? on = null) =>
        Rig.Service().CloseAsync(Notice, ClosureTestRig.Request(outcome, on), Rig.Caller(), bulk: false, "corr-405d", CancellationToken.None);

    private RulesRunState? Record() => _r.Record(Notice);

    private void NothingWritten(int status = EventStatusCode.Open)
    {
        Rig.Writes.Should().BeEmpty();
        Rig.ConfirmRuns.Should().BeEmpty();
        Rig.Status(Notice).Should().Be(status);
        NoAction();
    }

    private void NoAction()
    {
        Rig.Claims.Rows.Should().BeEmpty();
        Rig.Submitted.Should().BeEmpty();
        (_r.IpReads, _r.IpWrites, _r.StateReads.Count).Should().Be((0, 0, 0), "a notice is no renewal period");
    }

    [Theory(DisplayName = "405d must-fire: a notice closes with an outcome its kind allows; the Task and its closure record are written in one transaction, in both positions of the renewal switch; no completion Action, and no release is asked")]
    [InlineData("Completed", true)]
    [InlineData("Completed", false)]
    [InlineData("NotApplicable", true)]
    [InlineData("NotApplicable", false)]
    public async Task AnAllowedOutcome_Closes(string outcome, bool switchOn)
    {
        Given(Open, switchOn);
        Rig.MembershipOverride = (_, _, _) => throw new InvalidOperationException("no release is asked about a notice");

        var result = await CloseAsync(outcome, new DateOnly(2027, 1, 15));

        result.Refusal.Should().BeNull();
        var completed = outcome == "Completed";
        result.Value.Should().BeEquivalentTo(new TaskCloseResponse(
            Notice, outcome, EventStatusCode.GetDisplayName(completed ? EventStatusCode.Completed : EventStatusCode.Closed), 0, 0, nameof(CompletionRecordState.NothingToRecord), null, false));
        Rig.Transactions.Should().Be(1);
        Rig.Writes.Should().ContainSingle().Which.Should().ContainSingle().Which.Id.Should().Be(Notice);
        Rig.Status(Notice).Should().Be(completed ? EventStatusCode.Completed : EventStatusCode.Closed);
        Record()!.Status.Should().Be(RulesRunStatus.Completed);
        Record()!.Closure.Should().Be(new RunClosure(Notice, Member(Open), outcome, "2027-01-15", ClosureTestRig.Person));
        NoAction();
    }

    [Theory(DisplayName = "405d must-fire: an outcome the kind does not allow is refused with the kind's own code and fixed text, and nothing is written; a kind that a person never closes refuses every outcome")]
    [InlineData("sample-a", "Abandoned")]
    [InlineData("sample-a", "Waived")]
    [InlineData("sample-b", "Completed")]
    [InlineData("sample-b", "NotApplicable")]
    [InlineData("sample-b", "Abandoned")]
    public async Task AnOutcomeTheKindDoesNotAllow_IsRefused(string name, string outcome)
    {
        var kind = name == Open.Kind ? Open : Never;
        foreach (var switchOn in new[] { true, false })
        {
            Given(kind, switchOn);

            (await CloseAsync(outcome)).Refusal.Should().BeEquivalentTo(
                new { Status = StatusCodes.Status409Conflict, ErrorCode = kind.Close.RefusalCode, Detail = kind.Close.RefusalText }, o => o.ExcludingMissingMembers());

            NothingWritten();
        }
    }

    [Theory(DisplayName = "405d must-not-fire: a Task of a kind that is not listed, or whose type or member is another's, is not closed as a notice: it is answered as any Task the release does not know, and nothing is written")]
    [InlineData("no kind is listed")]
    [InlineData("the kind is not listed")]
    [InlineData("another type")]
    [InlineData("another member")]
    public async Task ATaskOfNoListedKind_IsAnsweredAsBefore(string how)
    {
        var row = Given(how == "the kind is not listed" ? Unlisted : Open);
        switch (how)
        {
            case "no kind is listed":
                Rig.NoticeKinds = RightNoticeKinds.Declared;
                break;
            case "another type":
                row[CreateTaskHandler.TypeCodeColumn] = "SYS.HELD_FIELD_CHANGE";
                row.Sealed();
                break;
            case "another member":
                row[EngineEventColumns.MemberKey] = Member(Never);
                row[EngineEventColumns.IntentKey] = Spaarke.Rules.Plans.IntentId.Compute(
                    ClosureTestRig.SourceAction.ToString("D"), Open.RuleKey, 1, Spaarke.Rules.Plans.IntentKind.CreateTask, Member(Never));
                row.Sealed();
                break;
        }

        (await CloseAsync()).Refusal!.ErrorCode.Should().Be(ClosureCodes.BlockMismatch, "the release has no rule of its key");
        NothingWritten();
    }

    [Fact(DisplayName = "405d must-not-fire: a member that the release does not know, under a rule it does, stays member_unknown")]
    public async Task AnUnknownMember_StaysUnknown()
    {
        Given(Open);
        Rig.CatalogOverride = null;
        Rig.Rows[Notice] = ClosureTestRig.RenewalTask(Notice, Member(Open));

        (await CloseAsync()).Refusal!.ErrorCode.Should().Be(ClosureCodes.MemberUnknown);
        NothingWritten();
    }

    [Theory(DisplayName = "405d must-fire: the close's own checks come first: a notice that is not verified, or is closed under another right, is refused as any Task is")]
    [InlineData("changed since its create")]
    [InlineData("created by a person")]
    [InlineData("another right")]
    public async Task TheOwnChecksComeFirst(string how)
    {
        var row = Given(Never);
        switch (how)
        {
            case "changed since its create":
                row[EngineEventColumns.MemberKey] = Member(Never, "s2");
                break;
            case "created by a person":
                row["createdby"] = new EntityReference("systemuser", ClosureTestRig.Forger);
                break;
            default:
                row[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Guid.NewGuid());
                row.Sealed();
                break;
        }

        (await CloseAsync()).Refusal!.ErrorCode.Should().NotBe(Never.Close.RefusalCode);
        NothingWritten();
    }

    [Fact(DisplayName = "405d: the same close again is answered as done from its record; another outcome or another date is refused; nothing more is written")]
    public async Task ARepeat()
    {
        Given(Open);
        await CloseAsync(on: new DateOnly(2027, 1, 15));

        (await CloseAsync()).Value!.Repeated.Should().BeTrue();
        (await CloseAsync("NotApplicable")).Refusal!.ErrorCode.Should().Be(ClosureCodes.AlreadyClosed);
        (await CloseAsync(on: new DateOnly(2027, 1, 16))).Refusal!.ErrorCode.Should().Be(ClosureCodes.CompletedDateMismatch);

        Rig.Writes.Should().ContainSingle();
        NoAction();
    }

    [Theory(DisplayName = "405d must-fire: a notice that was closed outside this route has no record and is already closed")]
    [InlineData(EventStatusCode.Completed)]
    [InlineData(EventStatusCode.Cancelled)]
    public async Task ClosedOutside_IsAlreadyClosed(int status)
    {
        var row = Given(Open);
        row[EventStateColumns.StatusCode] = new OptionSetValue(status);
        row[EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.GetStateCode(status));

        (await CloseAsync()).Refusal!.ErrorCode.Should().Be(ClosureCodes.AlreadyClosed);
        NothingWritten(status);
    }

    [Fact(DisplayName = "405d must-fire: a Task that changed during the close is not closed; the record stays open and the same close again finishes it")]
    public async Task AChangeDuringTheClose()
    {
        Given(Open);
        Rig.ChangeBeforeWrite = Notice;

        (await CloseAsync()).Refusal!.ErrorCode.Should().Be(ClosureCodes.RowChanged);
        Rig.Status(Notice).Should().Be(EventStatusCode.Open);
        Record()!.Status.Should().NotBe(RulesRunStatus.Completed);

        (await CloseAsync()).Value!.Repeated.Should().BeFalse();
        Record()!.Status.Should().Be(RulesRunStatus.Completed);
    }

    [Fact(DisplayName = "405d must-fire: a notice that was closed and opened again is not closed a second time over its completed record")]
    public async Task Reopened_IsNotClosedAgain()
    {
        Given(Open);
        await CloseAsync();
        var row = Rig.Rows[Notice];
        row[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open);
        row[EventStateColumns.StateCode] = new OptionSetValue(0);

        (await CloseAsync()).Refusal!.ErrorCode.Should().Be(ClosureCodes.ClosedTaskReopened);
        Rig.Writes.Should().ContainSingle();
    }
}
