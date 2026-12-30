using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 405h (uac-r2, 2026-12-23 and 2026-12-24): a close or confirm of a Task whose source Action is a completion Action, a renewal
/// period's or another, or an Action that records that a Task's date has passed (task 405af), after that Action's own source Action was deleted. That Action's right is compared with the Task's own and used for nothing else. The real service over the
/// rig's rows.
/// </summary>
public sealed class ClosureSourceDeletedTests
{
    private readonly ClosureTestRig _rig = new();
    private Entity _action;

    public ClosureSourceDeletedTests()
    {
        _action = SourceDeletedTestData.CompletionAction(ClosureTestRig.SourceAction, ClosureTestRig.Right, ClosureTestRig.Engine);
        _rig.Rows[ClosureTestRig.SourceAction] = _action;
        SourceDeletedTestData.Answers(_rig.Dataverse, SourceDeletedTestData.NotFound);
    }

    private const string APeriods = "a renewal period's completion Action";
    private const string AnOrdinary = "a completion Action of no period";
    private const string DatePassed = "an Action of a passed date (405af)";

    /// <summary>What the Action is: a renewal period's completion Action, as this class starts with, or one of the other two.</summary>
    private void TheActionIs(string kind)
    {
        if (kind == AnOrdinary)
            SourceDeletedTestData.MakeOrdinary(_action);
        else if (kind == DatePassed)
            SourceDeletedTestData.MakeDatePassed(_action);
    }

    private int ReadsOfTheSource => SourceDeletedTestData.ReadsOfTheSource(_rig.Dataverse);

    private async Task<ClosureRefusal?> SendAsync(bool confirm, Guid? right = null, Guid? task = null) => confirm
        ? (await _rig.Service().ConfirmAsync(ClosureTestRig.HeldItem, new TaskConfirmRequest(right ?? ClosureTestRig.Right), _rig.Caller(), CancellationToken.None)).Refusal
        : (await _rig.Service().CloseAsync(task ?? ClosureTestRig.TaskA, ClosureTestRig.Request() with { RightId = right ?? ClosureTestRig.Right }, _rig.Caller(), bulk: false,
            "corr-405h", CancellationToken.None)).Refusal;

    private void NothingWritten()
    {
        _rig.Writes.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
        _rig.Claims.Rows.Should().BeEmpty();
        _rig.ConfirmRuns.Should().BeEmpty();
    }

    private static Dictionary<string, object> Copy(Entity row) => row.Attributes.ToDictionary(a => a.Key, a => a.Value);

    public static TheoryData<string, bool> RefusedActions() => EachWay(SourceDeletedTestData.Refused.Keys.Where(k => k != SourceDeletedTestData.AnotherCompletionAction));

    public static TheoryData<string, bool> UnreadableSources() => EachWay(SourceDeletedTestData.Unreadable.Keys);

    private static TheoryData<string, bool> EachWay(IEnumerable<string> names)
    {
        var data = new TheoryData<string, bool>();
        foreach (var name in names)
        {
            data.Add(name, false);
            data.Add(name, true);
        }

        return data;
    }

    // ── The source Action was deleted ──

    [Theory(DisplayName = "405an must-fire: a Task of such an Action that was filed under its own right since is closed, and a held item confirmed; filed under another right it is refused as before")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ItsTask_IsClosed_WhenTheActionIsFiledUnderItsOwnRight(bool confirm)
    {
        _action[EngineEventRegardingLock.RightColumn] = SourceDeletedTestData.RightReference(SourceDeletedTestData.OtherRight);
        (await SendAsync(confirm)).Should().NotBeNull();
        NothingWritten();

        _action[EngineEventRegardingLock.RightColumn] = SourceDeletedTestData.RightReference(ClosureTestRig.Right);
        (await SendAsync(confirm)).Should().BeNull();
    }

    [Theory(DisplayName = "405h must-fire: a Task a completion Action raised, or an Action of a passed date (405af), is closed, and a held item confirmed, after the source Action of that Action was deleted, whether or not it is a renewal period's; that Action is left exactly as it is")]
    [InlineData(false, APeriods)]
    [InlineData(true, APeriods)]
    [InlineData(false, AnOrdinary)]
    [InlineData(true, AnOrdinary)]
    [InlineData(false, DatePassed)]
    [InlineData(true, DatePassed)]
    public async Task ItsTask_IsClosedAndConfirmed(bool confirm, string kind)
    {
        TheActionIs(kind);
        var before = Copy(_action);

        (await SendAsync(confirm)).Should().BeNull();

        _rig.Status(ClosureTestRig.TaskA).Should().Be(confirm ? EventStatusCode.Open : EventStatusCode.Completed);
        _rig.Writes.Should().NotBeEmpty();
        _rig.Writes.SelectMany(w => w).Should().NotContain(w => w.Id == ClosureTestRig.SourceAction);
        Copy(_rig.Rows[ClosureTestRig.SourceAction]).Should().BeEquivalentTo(before);
        ReadsOfTheSource.Should().Be(1, "whether it exists is asked once in one request");
    }

    [Theory(DisplayName = "405h must-fire: the request's right is still compared, last: another one gets the uniform not-found")]
    [InlineData(false, APeriods)]
    [InlineData(true, APeriods)]
    [InlineData(false, AnOrdinary)]
    [InlineData(true, AnOrdinary)]
    [InlineData(false, DatePassed)]
    [InlineData(true, DatePassed)]
    public async Task ARequestForAnotherRight_IsNotFound(bool confirm, string kind)
    {
        TheActionIs(kind);
        var refusal = (await SendAsync(confirm, SourceDeletedTestData.OtherRight))!;

        var verified = new ClosureTestRig();
        var usual = confirm
            ? (await verified.Service().ConfirmAsync(ClosureTestRig.HeldItem, new TaskConfirmRequest(SourceDeletedTestData.OtherRight), verified.Caller(), CancellationToken.None)).Refusal!
            : (await verified.Service().CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request() with { RightId = SourceDeletedTestData.OtherRight }, verified.Caller(), bulk: false,
                "corr-405h", CancellationToken.None)).Refusal!;
        refusal.Status.Should().Be(StatusCodes.Status404NotFound);
        refusal.Should().Be(usual, "the answer is the one every other row gets");
        NothingWritten();
    }

    // ── Refused ──

    [Theory(DisplayName = "405h must-fire: a completion Action that is refused for another reason closes and confirms nothing, whatever the request names, and no source Action is read; one that does not say which Action it came from has a code of its own")]
    [MemberData(nameof(RefusedActions))]
    public Task AnyOtherRefusedAction_ClosesNothing(string why, bool confirm) => ClosesNothingAsync(why, confirm);

    [Theory(DisplayName = "405af must-fire: the same for an Action of a passed date: a different id, or a value that changed, is a mismatch, and no id has the code of its own; no source Action is read")]
    [MemberData(nameof(RefusedActions))]
    public Task ARefusedActionOfAPassedDate_ClosesNothing(string why, bool confirm)
    {
        TheActionIs(DatePassed);
        return ClosesNothingAsync(why, confirm);
    }

    private async Task ClosesNothingAsync(string why, bool confirm)
    {
        SourceDeletedTestData.Refused[why](_action);
        var code = SourceDeletedTestData.GiveNoId.Contains(why) ? ClosureCodes.SourceActionUnproven : ClosureCodes.RightLinkMismatch;

        foreach (var right in new[] { ClosureTestRig.Right, SourceDeletedTestData.OtherRight })
        {
            var refusal = (await SendAsync(confirm, right))!;
            (refusal.Status, refusal.ErrorCode).Should().Be((StatusCodes.Status422UnprocessableEntity, code));
        }

        NothingWritten();
        ReadsOfTheSource.Should().Be(0, "existence is asked last, and only about the id the seal agrees with");
    }

    [Theory(DisplayName = "405h must-fire: the answer for an Action that does not say which Action it came from speaks of that Action alone, says nothing about rights, and names a next step")]
    [InlineData(false, "The Action this Task was raised by no longer names the Action it came from and could not be verified, so the Task cannot be closed here. Ask an administrator to check that Action.")]
    [InlineData(true, "The Action this item was raised by no longer names the Action it came from and could not be verified, so the item cannot be confirmed here. Ask an administrator to check that Action.")]
    public async Task AnActionWithNoId_HasItsOwnAnswer(bool confirm, string detail)
    {
        _action[EngineEventColumns.FieldProvenance] = null;

        (await SendAsync(confirm)).Should().Be(
            new ClosureRefusal(StatusCodes.Status422UnprocessableEntity, "rules.closure.source_action_unproven", detail));
    }

    [Theory(DisplayName = "405h must-fire: a completion Action with an empty link is refused while its source Action exists, also when that Action came back after it was deleted; whether it exists is read on each request")]
    [InlineData(false, APeriods)]
    [InlineData(true, APeriods)]
    [InlineData(false, AnOrdinary)]
    [InlineData(true, AnOrdinary)]
    [InlineData(false, DatePassed)]
    [InlineData(true, DatePassed)]
    public async Task AnEmptyLink_WhileTheSourceExists_IsRefused_OnEachRequest(bool confirm, string kind)
    {
        TheActionIs(kind);
        SourceDeletedTestData.Answers(_rig.Dataverse, SourceDeletedTestData.Exists);
        (await SendAsync(confirm))!.ErrorCode.Should().Be(ClosureCodes.RightLinkMismatch);
        NothingWritten();

        SourceDeletedTestData.Answers(_rig.Dataverse, SourceDeletedTestData.NotFound);
        (await SendAsync(confirm)).Should().BeNull();
        var written = _rig.Writes.Count;

        SourceDeletedTestData.Answers(_rig.Dataverse, SourceDeletedTestData.Exists);
        var lone = Guid.Parse("405a0000-0000-4000-8000-0000000003c1");
        _rig.Rows[lone] = _rig.LoneTask(lone);
        (await SendAsync(confirm: false, task: lone))!.ErrorCode.Should().Be(ClosureCodes.RightLinkMismatch);
        _rig.Writes.Should().HaveCount(written);
        ReadsOfTheSource.Should().Be(3);
    }

    [Theory(DisplayName = "405h: a source Action that came back with its link leaves the completion Action verified as before: closed and confirmed, and no source Action is read")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARestoredLink_IsVerifiedAsBefore(bool confirm)
    {
        SourceDeletedTestData.LinkBack(_action);
        SourceDeletedTestData.Answers(_rig.Dataverse, SourceDeletedTestData.Exists);

        (await SendAsync(confirm)).Should().BeNull();

        ReadsOfTheSource.Should().Be(0);
    }

    [Theory(DisplayName = "405h must-fire: a source Action that cannot be read is never taken for deleted or for there: 503, nothing written; once it is read as deleted the same request goes through")]
    [MemberData(nameof(UnreadableSources))]
    public async Task ASourceThatCannotBeRead_IsUnavailable(string why, bool confirm)
    {
        await CannotBeReadAsync(why, confirm);
    }

    [Theory(DisplayName = "405h must-fire: the same for a completion Action of no renewal period")]
    [MemberData(nameof(UnreadableSources))]
    public async Task ASourceThatCannotBeRead_IsUnavailable_ForAnActionOfNoPeriod(string why, bool confirm)
    {
        TheActionIs(AnOrdinary);
        await CannotBeReadAsync(why, confirm);
    }

    [Theory(DisplayName = "405af must-fire: the same for an Action of a passed date")]
    [MemberData(nameof(UnreadableSources))]
    public async Task ASourceThatCannotBeRead_IsUnavailable_ForAnActionOfAPassedDate(string why, bool confirm)
    {
        TheActionIs(DatePassed);
        await CannotBeReadAsync(why, confirm);
    }

    private async Task CannotBeReadAsync(string why, bool confirm)
    {
        SourceDeletedTestData.Answers(_rig.Dataverse, SourceDeletedTestData.Unreadable[why]);

        var refusal = (await SendAsync(confirm))!;

        (refusal.Status, refusal.ErrorCode).Should().Be((StatusCodes.Status503ServiceUnavailable, ClosureCodes.Unavailable));
        NothingWritten();

        SourceDeletedTestData.Answers(_rig.Dataverse, SourceDeletedTestData.NotFound);
        (await SendAsync(confirm)).Should().BeNull();
    }

    [Theory(DisplayName = "405h must-fire: a completion Action about another right than the Task's own is refused, also for the right it is about")]
    [InlineData(false, APeriods)]
    [InlineData(true, APeriods)]
    [InlineData(false, AnOrdinary)]
    [InlineData(true, AnOrdinary)]
    [InlineData(false, DatePassed)]
    [InlineData(true, DatePassed)]
    public async Task AnActionAboutAnotherRight_IsRefused(bool confirm, string kind)
    {
        _rig.Rows[ClosureTestRig.SourceAction] = _action =
            SourceDeletedTestData.CompletionAction(ClosureTestRig.SourceAction, SourceDeletedTestData.OtherRight, ClosureTestRig.Engine);
        TheActionIs(kind);

        foreach (var right in new[] { ClosureTestRig.Right, SourceDeletedTestData.OtherRight })
        {
            var refusal = (await SendAsync(confirm, right))!;
            (refusal.Status, refusal.ErrorCode).Should().Be((StatusCodes.Status422UnprocessableEntity, ClosureCodes.RightLinkMismatch));
        }

        NothingWritten();
    }

    // ── What is never asked ──

    [Fact(DisplayName = "405h must-fire: a Task without a trusted right of its own has none, whatever its completion Action is about: no source Action is read")]
    public async Task ATaskWithoutItsOwnRight_HasNoTrustedRight()
    {
        var task = _rig.Rows[ClosureTestRig.TaskA];
        task.Attributes.Remove(EngineEventColumns.EngineRight);
        task.Sealed();

        (await ClosureRight.Over(_rig.Dataverse.Object, NullLogger.Instance)(task, ClosureTestRig.SourceAction, ClosureTestRig.Right, ClosureTestRig.Engine, CancellationToken.None))
            .Should().Be(ClosureRightCheck.NoTrustedRight);
        (await SendAsync(confirm: false)).Should().NotBeNull();
        NothingWritten();
        ReadsOfTheSource.Should().Be(0);
    }

    [Theory(DisplayName = "405h must-not-fire: a person's Action, and an engine Action that is verified, are compared as before: no source Action is read")]
    [InlineData("a person's", false)]
    [InlineData("a person's", true)]
    [InlineData("a person's, about another right", false)]
    [InlineData("a person's, about another right", true)]
    [InlineData("verified", false)]
    [InlineData("verified", true)]
    public async Task AnyOtherAction_IsComparedAsBefore(string whose, bool confirm)
    {
        var other = whose == "a person's, about another right";
        if (whose == "verified")
            SourceDeletedTestData.LinkBack(_action);
        else
            _rig.PersonsAction(other ? SourceDeletedTestData.OtherRight : null);

        var refusal = await SendAsync(confirm);

        refusal?.ErrorCode.Should().Be(ClosureCodes.RightLinkMismatch);
        (refusal is not null).Should().Be(other);
        ReadsOfTheSource.Should().Be(0);
    }
}
