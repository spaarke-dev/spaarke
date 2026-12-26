using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Closures.RenewalClosureTestRig;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 405h slice 4: a close, a confirm, the completion record and W5's question act only on a row that matches its seal. Each
/// changed row here keeps its old seal, and its stamps still agree with one another, so what refuses it is the seal.
/// </summary>
public sealed class ClosureSealTests
{
    private static readonly Guid OtherRight = Guid.Parse("405a0000-0000-4000-8000-0000000002f8");
    private static readonly Guid OtherAction = Guid.Parse("405a0000-0000-4000-8000-000000000200");

    private readonly ClosureTestRig _rig = new();

    private Task<ClosureResult> CloseAsync(Guid? right = null) =>
        _rig.Service().CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request() with { RightId = right ?? ClosureTestRig.Right }, _rig.Caller(), bulk: false, "corr-405h",
            CancellationToken.None);

    private void NothingWritten()
    {
        _rig.Writes.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
        _rig.Claims.Rows.Should().BeEmpty();
        _rig.ConfirmRuns.Should().BeEmpty();
    }

    /// <summary>
    /// The row names another Action, right and member, and the intent key of exactly those; another verified engine Action of that right is there. The row is
    /// not resealed.
    /// </summary>
    private static void NameAnother(ClosureTestRig rig, Entity row, string member)
    {
        var action = rig.Rows[ClosureTestRig.SourceAction].To([.. EngineRowSeal.ReadColumns, "versionnumber"]);
        action.Id = OtherAction;
        action[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, OtherRight);
        rig.Rows[OtherAction] = action.Sealed();

        row[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, OtherAction);
        row[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, OtherRight);
        row[EngineEventColumns.MemberKey] = member;
        row[EngineEventColumns.IntentKey] = ClosureTestRig.IntentKeyOf(member, OtherAction);
    }

    // ── The close and the confirm ──

    [Theory(DisplayName = "405h must-fire: a Task whose source Action, right, member key and intent key agree with one another and not with its seal is refused at the close; nothing is written")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATaskThatNamesAnotherAction_IsNotClosed(bool requestNamesTheOtherRight)
    {
        NameAnother(_rig, _rig.Rows[ClosureTestRig.TaskA], ClosureTestRig.MemberB);

        var refusal = (await CloseAsync(requestNamesTheOtherRight ? OtherRight : null)).Refusal!;

        (refusal.Status, refusal.ErrorCode, refusal.ReasonCode).Should().Be((StatusCodes.Status422UnprocessableEntity, ClosureCodes.StampMismatch, ExecutorCodes.SealRefused));
        NothingWritten();
        _rig.Status(ClosureTestRig.TaskA).Should().Be(EventStatusCode.Open);
    }

    public static TheoryData<string, bool> EachStamp()
    {
        var data = new TheoryData<string, bool>();
        foreach (var confirm in new[] { false, true })
        {
            foreach (var column in new[]
                     {
                         EngineEventColumns.RuleVersion, EngineEventColumns.ReleaseId, EngineEventColumns.BlockId, EngineEventColumns.ClosureGroup, EngineEventColumns.OfficeTimeZone,
                         EngineEventColumns.EngineSeal,
                     })
                data.Add(column, confirm);
        }

        return data;
    }

    [Theory(DisplayName = "405h must-fire: a Task or held item with one changed stamp, or no seal, is refused before anything is recorded; the answer names no value")]
    [MemberData(nameof(EachStamp))]
    public async Task ARowThatIsNotVerified_IsNotClosedOrConfirmed(string column, bool confirm)
    {
        var row = _rig.Rows[confirm ? ClosureTestRig.HeldItem : ClosureTestRig.TaskA];
        if (column == EngineEventColumns.EngineSeal)
            row.Attributes.Remove(column);
        else
            row[column] = column == EngineEventColumns.RuleVersion ? "4" : "another-value";

        var refusal = confirm
            ? (await _rig.Service().ConfirmAsync(ClosureTestRig.HeldItem, new TaskConfirmRequest(ClosureTestRig.Right), _rig.Caller(), CancellationToken.None)).Refusal!
            : (await CloseAsync()).Refusal!;

        (refusal.Status, refusal.ReasonCode).Should().Be((StatusCodes.Status422UnprocessableEntity, ExecutorCodes.SealRefused));
        refusal.Detail.Should().Be(confirm
            ? "The item's rules marking could not be verified, so it cannot be confirmed here. Ask an administrator to check the item."
            : "The Task's rules marking could not be verified, so it cannot be closed here. Ask an administrator to check the Task.", "no value, and a next step");
        NothingWritten();
    }

    [Theory(DisplayName = "405h must-fire: a source Action that does not match its seal, or that kept only its seal, closes and confirms nothing")]
    [InlineData("changed", false)]
    [InlineData("changed", true)]
    [InlineData("only its seal", false)]
    [InlineData("only its seal", true)]
    public async Task ASourceActionThatIsNotVerified_ClosesNothing(string how, bool confirm)
    {
        if (how == "changed")
        {
            _rig.Rows[ClosureTestRig.SourceAction][EngineEventColumns.RuleVersion] = "9";
        }
        else
        {
            var seal = _rig.Rows[ClosureTestRig.SourceAction][EngineEventColumns.EngineSeal];
            _rig.PersonsAction()[EngineEventColumns.EngineSeal] = seal;
        }

        var refusal = confirm
            ? (await _rig.Service().ConfirmAsync(ClosureTestRig.HeldItem, new TaskConfirmRequest(ClosureTestRig.Right), _rig.Caller(), CancellationToken.None)).Refusal
            : (await CloseAsync()).Refusal;

        refusal.Should().NotBeNull();
        NothingWritten();
    }

    [Theory(DisplayName = "405h must-fire: a source Action that is not verified is logged once with its id and the reason when it stops a close or a confirm")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASourceActionThatIsNotVerified_IsLogged(bool confirm)
    {
        var log = new Sprk.Bff.Api.Tests.Services.Rules.Admin.CapturingLogger<ClosureService>();
        _rig.ServiceLogger = log;
        _rig.Rows[ClosureTestRig.SourceAction][EngineEventColumns.RuleVersion] = "9";

        if (confirm)
            await _rig.Service().ConfirmAsync(ClosureTestRig.HeldItem, new TaskConfirmRequest(ClosureTestRig.Right), _rig.Caller(), CancellationToken.None);
        else
            await CloseAsync();

        log.Entries.Where(e => e.Event == RulesExecutionEvents.EngineSealRefused).Should().ContainSingle()
            .Which.Message.Should().Contain(ClosureTestRig.SourceAction.ToString()).And.Contain(EngineRowSeal.SealMismatch);
    }

    [Fact(DisplayName = "405h: a held item that stops being verified between the check and the write is refused with 4xx and nothing is written")]
    public async Task AHeldItemThatStopsBeingVerified_IsRefused()
    {
        _rig.OnWriterReadOfHeldItem = () => _rig.Rows[ClosureTestRig.HeldItem][EngineEventColumns.ReleaseId] = "another-release";

        var refusal = (await _rig.Service().ConfirmAsync(ClosureTestRig.HeldItem, new TaskConfirmRequest(ClosureTestRig.Right), _rig.Caller(), CancellationToken.None)).Refusal!;

        (refusal.Status, refusal.ErrorCode, refusal.ReasonCode).Should().Be((StatusCodes.Status422UnprocessableEntity, ClosureCodes.WriteRefused, ExecutorCodes.SealRefused));
        refusal.Detail.Should().Be("The item's rules marking could not be verified, so it cannot be confirmed here. Ask an administrator to check the item.");
        _rig.Writes.Should().BeEmpty();
    }

    // ── The group close ──

    [Theory(DisplayName = "405h: a group close with one sibling it cannot close closes the rest and reports that one: not verified, or no longer among the block's rows (deleted, or it names another block)")]
    [InlineData("member key", "rules.exec.seal_refused")]
    [InlineData("no seal", "rules.exec.seal_refused")]
    [InlineData("block id", "rules.closure.sibling_not_found")]
    [InlineData("deleted", "rules.closure.sibling_not_found")]
    public async Task AGroupClose_ClosesTheRest_AndReportsTheOther(string how, string code)
    {
        var sibling = _rig.Rows[ClosureTestRig.SiblingB];
        switch (how)
        {
            case "member key": sibling[EngineEventColumns.MemberKey] = "another"; break;
            case "block id": sibling[EngineEventColumns.BlockId] = "another"; break;
            case "deleted": _rig.Rows.Remove(ClosureTestRig.SiblingB, out _); break;
            default: sibling.Attributes.Remove(EngineEventColumns.EngineSeal); break;
        }

        var result = await CloseAsync();

        result.Refusal.Should().BeNull();
        (result.Value!.SiblingsClosed, result.Value.SiblingsNotClosed, result.Value.SiblingsNotClosedCode).Should().Be((0, 1, code));
        _rig.Writes.Should().ContainSingle().Which.Select(w => w.Id).Should().Equal(ClosureTestRig.TaskA);
        _rig.Status(ClosureTestRig.TaskA).Should().Be(EventStatusCode.Completed);
        if (how != "deleted")
            _rig.Status(ClosureTestRig.SiblingB).Should().Be(EventStatusCode.Open);
    }

    [Theory(DisplayName = "405h: several rows left for different reasons are all counted, and the one code is the first reason that applies: not verified, then no longer in the block")]
    [InlineData(true, 0, "rules.exec.seal_refused")]
    [InlineData(false, 1, "rules.closure.sibling_not_found")]
    public async Task AGroupClose_WithSeveralReasons_GivesTheFirst(bool unverified, int closed, string code)
    {
        _rig.Rows.Remove(ClosureTestRig.ClosedSiblingC, out _).Should().BeTrue("a member the plan names is deleted");
        if (unverified)
        {
            _rig.Rows[ClosureTestRig.SiblingB].Attributes.Remove(EngineEventColumns.EngineSeal);
        }
        else
        {
            var joined = Guid.Parse("40900000-0000-4000-8000-0000000000f5");
            _rig.Rows[joined] = ClosureTestRig.TaskRow(joined, "ext1", intentKey: ClosureTestRig.IntentKeyOf("ext1", ruleKey: "US-TM-OTHER"));
        }

        var result = await CloseAsync();

        (result.Value!.SiblingsClosed, result.Value.SiblingsNotClosed, result.Value.SiblingsNotClosedCode).Should().Be((closed, 2, code));
    }

    [Fact(DisplayName = "405h must-not-fire: the same group untouched closes whole, reports nothing, and both rows still match their seals")]
    public async Task AnUntouchedGroup_ClosesWhole()
    {
        var result = await CloseAsync();

        result.Refusal.Should().BeNull();
        (result.Value!.SiblingsClosed, result.Value.SiblingsNotClosed, result.Value.SiblingsNotClosedCode).Should().Be((1, 0, null));
        foreach (var id in new[] { ClosureTestRig.TaskA, ClosureTestRig.SiblingB })
            EngineRowSeal.Verify(_rig.Rows[id], ClosureTestRig.Engine).Reason.Should().BeNull();
    }

    // ── After a valid close ──

    [Fact(DisplayName = "405h must-fire: stamps changed after a valid close are refused when the close is sent again; the completion record is not made or enqueued a second time")]
    public async Task StampsChangedAfterAValidClose_RecordNothingMore()
    {
        (await CloseAsync()).Refusal.Should().BeNull();
        var before = (_rig.Writes.Count, _rig.Submitted.Count, _rig.Claims.Rows.Count);
        NameAnother(_rig, _rig.Rows[ClosureTestRig.TaskA], ClosureTestRig.MemberB);

        (await CloseAsync(OtherRight)).Refusal!.ReasonCode.Should().Be(ExecutorCodes.SealRefused);

        (_rig.Writes.Count, _rig.Submitted.Count, _rig.Claims.Rows.Count).Should().Be(before);
    }

    [Theory(DisplayName = "405h must-fire: after a genuine renewal close, W5 is answered NotKnown when the Task's stamps no longer match its seal, though they agree with one another; untouched it is Known")]
    [InlineData("untouched")]
    [InlineData("names another Action, right and period")]
    [InlineData("rule version")]
    [InlineData("no seal")]
    public async Task W5_IsAnsweredOnlyForAVerifiedTask(string how)
    {
        var renewal = new RenewalClosureTestRig();
        (await renewal.CloseAsync(DueTask)).Refusal.Should().BeNull();
        var row = renewal.Rig.Rows[DueTask];
        switch (how)
        {
            case "names another Action, right and period": NameAnother(renewal.Rig, row, "period:4/due"); break;
            case "rule version": row[EngineEventColumns.RuleVersion] = "4"; break;
            case "no seal": row.Attributes.Remove(EngineEventColumns.EngineSeal); break;
        }

        foreach (var (right, period) in new[] { (ClosureTestRig.Right, Period), (OtherRight, 4) })
        {
            var known = how == "untouched" && right == ClosureTestRig.Right;
            (await renewal.Confirmation().VerifyAsync(DueTask, right, period, CancellationToken.None))
                .Should().Be(known ? IpRenewalTaskConfirmationAnswer.Known : IpRenewalTaskConfirmationAnswer.NotKnown);
        }
    }
}
