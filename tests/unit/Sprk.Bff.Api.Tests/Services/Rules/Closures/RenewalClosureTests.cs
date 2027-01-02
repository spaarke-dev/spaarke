using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Admin;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Closures.RenewalClosureTestRig;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 405b part 1 (uac-r2 rulings 1 and 2, 2026-12-22): closing a renewal period's due or grace Task. The order (IP's renewal
/// row, the closure record, the close and the record in one transaction, IP's outcome, the completion Action), what stops it at each step, what a repeat may resume, and
/// that none of it runs while the switch is off. The real service, writer, recorder, enqueuer, W5 and Task confirmation
/// (<see cref="RenewalClosureTestRig"/>).
/// </summary>
public sealed partial class RenewalClosureTests
{
    private readonly RenewalClosureTestRig _r = new();

    private void NothingWritten(Guid? task = null)
    {
        _r.Rig.Writes.Should().BeEmpty();
        _r.Rig.Status(task ?? DueTask).Should().Be(EventStatusCode.Open);
        _r.IpWrites.Should().Be(0);
        _r.Rig.Claims.Rows.Should().BeEmpty();
        _r.Rig.Submitted.Should().BeEmpty();
    }

    // ── The order ──

    [Theory(DisplayName = "405b: closing a renewal due or grace Task reads IP's row of the period, opens the record, closes and completes the record in one transaction, tells IP, then records the Action on the period's key")]
    [InlineData(Due)]
    [InlineData(Grace)]
    public async Task Close_RunsTheStepsInOrder(string member)
    {
        var task = member == Due ? DueTask : GraceTask;
        (int Status, RulesRunStatus? Record, int Claims)? atIpWrite = null;
        _r.OnIpWrite = () => atIpWrite = (_r.Rig.Status(task), _r.Record(task)?.Status, _r.Rig.Claims.Rows.Count);

        var result = await _r.CloseAsync(task, on: new DateOnly(2027, 1, 15));

        result.Refusal.Should().BeNull();
        result.Value!.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));
        result.Value.RenewalAlreadyPaid.Should().BeFalse();
        _r.StateReads.Should().Equal([(Renewal, 0, 0)], "exactly this period's row is read, before the record and the close");
        _r.Rig.Transactions.Should().Be(1);
        atIpWrite!.Value.Should().Be((EventStatusCode.Completed, (RulesRunStatus?)RulesRunStatus.Completed, 0), "IP is told after the close and the completed record, before the Action");

        _r.PaidAtIp.Should().BeTrue();
        _r.PaidOnAtIp.Should().Be(new DateTime(2027, 1, 15), "the paid date is the closure record's");
        _r.Record(task)!.Closure.Should().Be(new RunClosure(task, member, Outcome, "2027-01-15", ClosureTestRig.Person));
        _r.Rig.Claims.Rows.Keys.Should().Equal(ActionKey);
        _r.Rig.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "405b: a close that is not written leaves the record open and tells IP nothing; the same close again finishes it")]
    public async Task CloseNotWritten_LeavesTheRecordOpen()
    {
        _r.Rig.ChangeBeforeWrite = DueTask;

        (await _r.CloseAsync(DueTask)).Refusal!.ErrorCode.Should().Be(ClosureCodes.RowChanged);

        _r.Record(DueTask)!.Status.Should().Be(RulesRunStatus.InProgress);
        NothingWritten();
        (await _r.CloseAsync(DueTask)).Refusal.Should().BeNull();
        _r.Record(DueTask)!.Status.Should().Be(RulesRunStatus.Completed);
        _r.PaidAtIp.Should().BeTrue();
    }

    // ── Already paid, in both orders ──

    [Fact(DisplayName = "405b item 3: a period IP already shows paid opens no record and is not told again; its Action is still recorded, and the answer says it was already paid")]
    public async Task AlreadyPaid_SkipsTheRecordAndTheOutcome()
    {
        _r.PaidByAnotherChannel();

        var result = await _r.CloseAsync(DueTask);

        (result.Value!.Completion, result.Value.RenewalAlreadyPaid).Should().Be((nameof(CompletionRecordState.Enqueued), true));
        (_r.WriterAsked, _r.IpWrites).Should().Be((0, 0), "W5 is not called at all");
        _r.PaidOnAtIp.Should().Be(new DateTime(2027, 1, 10), "IP's own paid date stands");
        _r.Rig.ConfirmRuns.Should().BeEmpty();
        _r.Rig.Status(DueTask).Should().Be(EventStatusCode.Completed);

        var repeat = await _r.CloseAsync(DueTask);

        (repeat.Value!.Repeated, repeat.Value.RenewalAlreadyPaid).Should().Be((true, true));
        _r.Rig.Claims.Rows.Keys.Should().Equal([ActionKey], "the repeat meets the same key");
    }

    [Theory(DisplayName = "405b item 3 must-fire: an outcome that contradicts a paid period is 409 with its own code and nothing is written")]
    [InlineData("NotApplicable")]
    [InlineData("Abandoned")]
    public async Task AlreadyPaid_AnotherOutcome_IsRefused(string outcome)
    {
        _r.PaidByAnotherChannel();

        var refusal = (await _r.CloseAsync(DueTask, outcome)).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((409, ClosureCodes.RenewalAlreadyPaid));
        refusal.Detail.Should().Be("The fee for this period is already recorded as paid, so this Task can only be closed as Completed.");
        NothingWritten();
        _r.Rig.ConfirmRuns.Should().BeEmpty();
    }

    [Theory(DisplayName = "405b items 3 and 6 must-fire: Completed with no renewal row is 409 renewal_missing, and with one that is not the engine's own of this right and period 409 renewal_untrusted, paid or not; both say the renewal record needs correcting, and nothing is written, not even the record")]
    [InlineData("none", ClosureCodes.RenewalMissing)]
    [InlineData("created by a person", ClosureCodes.RenewalUntrusted)]
    [InlineData("created for a person", ClosureCodes.RenewalUntrusted)]
    [InlineData("another right", ClosureCodes.RenewalUntrusted)]
    [InlineData("a design item's", ClosureCodes.RenewalUntrusted)]
    public async Task NoTrustedRenewalRow_IsRefused(string how, string code)
    {
        _r.PaidByAnotherChannel();
        TheRowIs(how);

        var refusal = (await _r.CloseAsync(DueTask)).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((409, code));
        refusal.Detail.Should().Contain("needs correcting before this can be recorded as paid");
        NothingWritten();
        _r.Rig.ConfirmRuns.Should().BeEmpty();
    }

    private void TheRowIs(string how)
    {
        switch (how)
        {
            case "none": _r.RenewalRow = null; break;
            case "created by a person": _r.RenewalRow!["createdby"] = new EntityReference("systemuser", OtherPerson); break;
            case "created for a person": _r.RenewalRow!["createdonbehalfby"] = new EntityReference("systemuser", OtherPerson); break;
            case "another right": _r.RenewalRow!["sprk_rightid"] = new EntityReference("sprk_ipright", Guid.NewGuid()); break;
            case "a design item's": _r.RenewalRow![IpRenewalPeriodWriter.DesignItemColumn] = new EntityReference("sprk_ipdesignitem", Guid.NewGuid()); break;
        }
    }

    [Theory(DisplayName = "405b item 6 must-not-fire: a renewal Task whose row is missing or not trusted still closes as another outcome; the answer and a repeat's say the renewal record needs correcting, the log carries the stable code, no closure record is opened and IP is told nothing")]
    [InlineData("NotApplicable", "none", ClosureCodes.RenewalMissing)]
    [InlineData("Extended", "none", ClosureCodes.RenewalMissing)]
    [InlineData("Waived", "none", ClosureCodes.RenewalMissing)]
    [InlineData("NotApplicable", "created by a person", ClosureCodes.RenewalUntrusted)]
    [InlineData("Extended", "created by a person", ClosureCodes.RenewalUntrusted)]
    [InlineData("Waived", "created by a person", ClosureCodes.RenewalUntrusted)]
    public async Task NoTrustedRenewalRow_AnotherOutcome_ClosesAndSaysSo(string outcome, string how, string code)
    {
        var log = new CapturingLogger<ClosureService>();
        _r.Rig.ServiceLogger = log;
        TheRowIs(how);

        var result = await _r.CloseAsync(DueTask, outcome);

        result.Refusal.Should().BeNull();
        result.Value!.RenewalRecordNeedsCorrection.Should().BeTrue();
        _r.Rig.Status(DueTask).Should().NotBe(EventStatusCode.Open);
        log.Entries.Select(e => e.Message).Should().ContainSingle(m => m.Contains(code, StringComparison.Ordinal)).Which.Should().Contain("still open");
        _r.Rig.ConfirmRuns.Should().BeEmpty();
        (_r.WriterAsked, _r.IpWrites, _r.Rig.Claims.Rows.Count).Should().Be((0, 0, 0));

        var repeat = (await _r.CloseAsync(DueTask, outcome)).Value!;
        (repeat.Repeated, repeat.RenewalRecordNeedsCorrection).Should().Be((true, true));
        _r.FailStateReads = true;
        (await _r.CloseAsync(DueTask, outcome)).Value!.RenewalRecordNeedsCorrection.Should().BeFalse("a repeat is not refused for a read it only reports on");
    }

    [Theory(DisplayName = "405b item 6: an open closure record replaced by a close as another outcome says that IP's row was missing or not trusted at the time, and says nothing when the row was read and trusted")]
    [InlineData("none", ClosureCodes.RenewalMissing)]
    [InlineData("created by a person", ClosureCodes.RenewalUntrusted)]
    [InlineData("trusted", null)]
    public async Task ReplacedRecord_SaysWhatTheRowWas(string how, string? code)
    {
        _r.Rig.ChangeBeforeWrite = DueTask;
        await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 15)); // leaves an open record
        TheRowIs(how);

        var result = await _r.CloseAsync(DueTask, "Waived", new DateOnly(2027, 1, 18), OtherPerson);

        result.Value!.RenewalRecordNeedsCorrection.Should().Be(code is not null);
        _r.Record(DueTask)!.Status.Should().Be(RulesRunStatus.Completed);
        _r.Record(DueTask)!.Closure.Should().Be(new RunClosure(DueTask, Due, "Waived", "2027-01-18", OtherPerson, code));
    }

    [Fact(DisplayName = "405b: IP's raise first, then the Task close: one Action and one evaluation (AlreadyRecorded)")]
    public async Task IpRaiseFirst_ThenTheClose_IsOneAction()
    {
        _r.PaidByAnotherChannel();
        _r.Rig.Claims.Rows[ActionKey] = (Guid.NewGuid(), Guid.NewGuid(), null!); // what IP's raise of period 3 recorded, on the shared key

        var result = await _r.CloseAsync(DueTask);

        result.Value!.Completion.Should().Be(nameof(CompletionRecordState.AlreadyRecorded));
        _r.Rig.Claims.Rows.Should().ContainSingle();
        _r.Rig.Submitted.Should().BeEmpty("the raise's own evaluation is the one");
    }

    [Fact(DisplayName = "405b: the due Task's close, then the same period's grace Task: one Action, one evaluation, IP told once")]
    public async Task DueThenGrace_IsOneAction()
    {
        (await _r.CloseAsync(DueTask)).Value!.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));

        var grace = (await _r.CloseAsync(GraceTask)).Value!;
        (grace.Completion, grace.RenewalAlreadyPaid).Should().Be((nameof(CompletionRecordState.AlreadyRecorded), true));

        _r.Rig.ConfirmRuns.Keys.Should().Equal(RecordId(DueTask));
        _r.IpWrites.Should().Be(1);
        _r.Rig.Claims.Rows.Should().ContainSingle();
        _r.Rig.Submitted.Should().ContainSingle();
    }

    // ── The first close names the date the period was paid (uac-r2 ruling, 2026-12-22) ──

    [Theory(DisplayName = "405b missing date must-fire: Completed on a renewal due or grace Task with no completion date is 400 with its own code, paid already or not; nothing is read at IP or written")]
    [InlineData(Due, false)]
    [InlineData(Grace, false)]
    [InlineData(Due, true)]
    public async Task NoDate_IsRefused(string member, bool paid)
    {
        if (paid)
            _r.PaidByAnotherChannel();
        var task = member == Due ? DueTask : GraceTask;

        var refusal = (await _r.CloseWithoutADateAsync(task)).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((400, ClosureCodes.CompletedDateRequired));
        NothingWritten(task);
        _r.StateReads.Should().BeEmpty();
        _r.Rig.ConfirmRuns.Should().BeEmpty();
    }

    [Fact(DisplayName = "405b missing date must-not-fire: another outcome, a Task that is no renewal due or grace Task, a repeat, and a close while the switch is off need none")]
    public async Task NoDate_ElsewhereIsToday()
    {
        (await _r.CloseWithoutADateAsync(GraceTask, "NotApplicable")).Refusal.Should().BeNull();
        (await _r.CloseWithoutADateAsync(InstructionTask)).Refusal.Should().BeNull();
        (await _r.CloseWithoutADateAsync(ClosureTestRig.TaskA)).Refusal.Should().BeNull();
        (await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 15))).Refusal.Should().BeNull();
        (await _r.CloseWithoutADateAsync(DueTask)).Value!.Repeated.Should().BeTrue();

        var off = new RenewalClosureTestRig(enabled: false);
        (await off.CloseWithoutADateAsync(DueTask)).Refusal.Should().BeNull();
        off.Rig.Rows[DueTask].GetAttributeValue<DateTime?>(EventStateColumns.CompletedDate).Should().Be(new DateTime(2027, 1, 20));
    }

    // ── What IP's row says, beyond paid ──

    [Theory(DisplayName = "405b must-fire: a period IP shows as not payable, abandoned or cancelled refuses Completed with its own code, every time, before anything is written")]
    [InlineData(100000002)]
    [InlineData(100000003)]
    [InlineData(100000004)]
    public async Task EndedPeriod_RefusesCompleted(int outcome)
    {
        _r.RenewalRow!["sprk_outcome"] = new OptionSetValue(outcome);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var refusal = (await _r.CloseAsync(DueTask)).Refusal!;

            (refusal.Status, refusal.ErrorCode).Should().Be((409, ClosureCodes.RenewalEnded));
            refusal.Detail.Should().EndWith("Nothing was closed.");
        }

        NothingWritten();
        _r.Rig.ConfirmRuns.Should().BeEmpty();

        (await _r.CloseAsync(DueTask, "NotApplicable")).Value!.RenewalRecordNeedsCorrection.Should().BeFalse("another outcome closes it, and the row is in order");
    }

    [Fact(DisplayName = "405b must-not-fire: a period on hold is open, not paid: the close records its payment at IP")]
    public async Task PeriodOnHold_IsRecordedAsPaid()
    {
        _r.RenewalRow!["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomeOnHold);

        (await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 15))).Value!.RenewalAlreadyPaid.Should().BeFalse();

        (_r.IpWrites, _r.PaidAtIp, _r.PaidOnAtIp).Should().Be((1, true, new DateTime(2027, 1, 15)));
    }

    // ── The period's two Tasks at the same moment ──

    [Theory(DisplayName = "405b: the due and the grace Task closed at the same moment: both answers are a close, on the same date (IP: already written) and on another (IP refuses, its row shows the period paid); one payment, one Action")]
    [InlineData(15, false)]
    [InlineData(18, true)]
    public async Task DueAndGraceAtOnce_BothClose(int graceDay, bool alreadyPaid)
    {
        _r.Rig.BeforeTransaction = async () => // the due Task's close has read the period as open
            (await _r.CloseAsync(GraceTask, on: new DateOnly(2027, 1, graceDay), by: OtherPerson)).Value!.RenewalAlreadyPaid.Should().BeFalse();

        var due = await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 15));

        due.Refusal.Should().BeNull();
        (due.Value!.Completion, due.Value.RenewalAlreadyPaid).Should().Be((nameof(CompletionRecordState.AlreadyRecorded), alreadyPaid));
        (_r.IpWrites, _r.PaidOnAtIp).Should().Be((1, new DateTime(2027, 1, graceDay)));
        (_r.Record(DueTask)!.Status, _r.Record(GraceTask)!.Status).Should().Be((RulesRunStatus.Completed, RulesRunStatus.Completed));
        _r.Rig.Claims.Rows.Keys.Should().Equal(ActionKey);
        _r.Rig.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "405b: the same, when IP's row cannot be read again after its refusal: 503, not a final answer; the same close again finishes as already paid")]
    public async Task DueAndGraceAtOnce_TheRowUnreadable_CanBeRetried()
    {
        _r.Rig.BeforeTransaction = async () =>
        {
            await _r.CloseAsync(GraceTask, on: new DateOnly(2027, 1, 18), by: OtherPerson);
            _r.FailStateReads = true;
        };

        var refusal = (await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 15))).Refusal!;

        (refusal.Status, refusal.ErrorCode, refusal.ReasonCode).Should().Be((503, ClosureCodes.RenewalNotRecorded, IpRenewalDecisionRules.DecisionClosedCode));
        _r.FailStateReads = false;
        (await _r.CloseAsync(DueTask)).Value!.RenewalAlreadyPaid.Should().BeTrue();
        _r.IpWrites.Should().Be(1);
    }

    // ── Another close of the same Task in between ──

    [Theory(DisplayName = "405b: a close that finds the record completed by a faster close of the same Task is 409 row_changed, not reopened; nothing is written, and closing again finishes the faster one")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFasterCloseOfTheSameTask_IsRowChanged(bool taskGone)
    {
        _r.OnStateRead = () =>
        {
            _r.OnStateRead = null;
            _r.FailIpReads = true; // so IP's row still shows the period open to the slower close
            _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 18), by: OtherPerson).GetAwaiter().GetResult().Refusal!.ErrorCode.Should().Be(ClosureCodes.RenewalNotRecorded);
            _r.FailIpReads = false;
            if (taskGone)
                _r.Rig.Rows.TryRemove(DueTask, out _);
        };

        var refusal = (await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 15))).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((409, ClosureCodes.RowChanged));
        (_r.Rig.Writes.Count, _r.IpWrites, _r.Rig.Claims.Rows.Count).Should().Be((1, 0, 0));
        if (taskGone)
            return;
        (await _r.CloseAsync(DueTask)).Value!.Repeated.Should().BeTrue();
        _r.PaidOnAtIp.Should().Be(new DateTime(2027, 1, 18));
    }

    /// <summary>
    /// A repeat has read the Task's open record of 15 January. Before it completes that record, the Task is opened again and another person closes it as
    /// <paramref name="outcome"/> on 18 January; IP is not told by that close.
    /// </summary>
    private async Task<ClosureResult> RepeatWhileAnotherCloses(string outcome)
    {
        await ClosedWithAnOpenRecord();
        _r.Rig.BeforeRunUpdate = async () =>
        {
            Reopen();
            _r.FailIpReads = true;
            await _r.CloseAsync(DueTask, outcome, new DateOnly(2027, 1, 18), OtherPerson);
            _r.FailIpReads = false;
        };
        return await _r.CloseAsync(DueTask);
    }

    [Fact(DisplayName = "405b: a repeat that did not complete the record itself goes on with the record's date, at IP and on the Action, not with the date it came with")]
    public async Task TheRecordCompletedByAnotherClose_ItsDateCounts()
    {
        (await RepeatWhileAnotherCloses(Outcome)).Refusal.Should().BeNull();

        _r.Record(DueTask)!.Closure.Should().Be(new RunClosure(DueTask, Due, Outcome, "2027-01-18", OtherPerson));
        (_r.IpWrites, _r.PaidOnAtIp).Should().Be((1, new DateTime(2027, 1, 18)));
        BaseDateOfTheAction().Should().Be("2027-01-18");
    }

    [Fact(DisplayName = "405b: the same, when the other close was as another outcome: 409 finish_changed, because the Task may be closed; IP is not told and no Action is recorded")]
    public async Task TheRecordCompletedAsAnotherOutcome_IsFinishChanged()
    {
        var refusal = (await RepeatWhileAnotherCloses("Waived")).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((409, ClosureCodes.FinishChanged));
        refusal.Detail.Should().Be("The Task may be closed, but its next steps are not confirmed. Close it again with the same outcome.");
        _r.Rig.Status(DueTask).Should().NotBe(EventStatusCode.Open);
        (_r.WriterAsked, _r.IpWrites, _r.Rig.Claims.Rows.Count).Should().Be((0, 0, 0));
    }

    private object? BaseDateOfTheAction() => _r.Rig.Claims.Rows.Should().ContainSingle().Which.Value.Create.Columns[EngineEventColumns.BaseDate];

    // ── The read of IP's row fails closed ──

    [Theory(DisplayName = "405b: IP's row of the period that cannot be read refuses the close (503) with nothing written, not even the record")]
    [InlineData("Completed")]
    [InlineData("NotApplicable")]
    public async Task UnreadableState_Refuses(string outcome)
    {
        _r.FailStateReads = true;

        var refusal = (await _r.CloseAsync(DueTask, outcome)).Refusal!;

        (refusal.Status, refusal.ErrorCode, refusal.ReasonCode).Should().Be((503, ClosureCodes.RenewalStateUnavailable, null));
        refusal.Detail.Should().NotContain("secret-77");
        NothingWritten();
        _r.Rig.ConfirmRuns.Should().BeEmpty();
    }

    [Theory(DisplayName = "405b: a close asked without the application's own id is refused by the check of the Task's origin, before IP's row: 422 with nothing read at IP and nothing written")]
    [InlineData("Completed")]
    [InlineData("NotApplicable")]
    public async Task NoApplicationIdentity_Refuses(string outcome)
    {
        _r.Rig.Dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Guid.Empty);

        var refusal = (await _r.CloseAsync(DueTask, outcome)).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((422, ClosureCodes.StampMismatch));
        _r.StateReads.Should().BeEmpty();
        NothingWritten();
        _r.Rig.ConfirmRuns.Should().BeEmpty();
    }

    [Fact(DisplayName = "405b: a Task whose engine right is not the right the close is about is 422 with nothing written and nothing read at IP")]
    public async Task AnotherEngineRight_IsRefused()
    {
        _r.Rig.Rows[DueTask][EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Guid.NewGuid());
        _r.Rig.Rows[DueTask].Sealed();

        // Task 408b B1: the close's right check refuses it first; the renewal step still refuses it on its own.
        (await _r.CloseAsync(DueTask)).Refusal!.ErrorCode.Should().Be(ClosureCodes.RightLinkMismatch);
        (await _r.Rig.Service((_, _, _, _, _) => Task.FromResult(ClosureRightCheck.Matches))
            .CloseAsync(DueTask, ClosureTestRig.Request(completedDate: ClosureTestRig.Today), _r.Rig.Caller(), bulk: false, "corr-405b", CancellationToken.None))
            .Refusal!.ErrorCode.Should().Be(ClosureCodes.StampMismatch);

        NothingWritten();
        _r.StateReads.Should().BeEmpty();
    }

    [Theory(DisplayName = "405b must-fire: a renewal Task whose Action was deleted is 422 source_action_deleted, whatever the outcome and the switch; IP is not read and nothing is written, not even the record")]
    [InlineData("Completed", true)]
    [InlineData("Abandoned", true)]
    [InlineData("Completed", false)]
    public async Task DeletedSourceAction_IsRefused(string outcome, bool switchOn)
    {
        _r.Enabled = switchOn;
        _r.Rig.Rows[DueTask].Attributes.Remove(EngineEventColumns.SourceAction);

        var refusal = (await _r.CloseAsync(DueTask, outcome)).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((422, ClosureCodes.SourceActionDeleted));
        _r.StateReads.Should().BeEmpty();
        NothingWritten();
        _r.Rig.ConfirmRuns.Should().BeEmpty();
    }

    // ── IP's outcome entry cannot take it ──

    [Fact(DisplayName = "405b: IP unavailable keeps the close and answers 503 with IP's code and no Action; the repeat finishes with no second close, record or Action")]
    public async Task IpUnavailable_ThenTheRepeat()
    {
        _r.FailIpReads = true;

        var refusal = (await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 15))).Refusal!;

        (refusal.Status, refusal.ErrorCode, refusal.ReasonCode).Should().Be((503, ClosureCodes.RenewalNotRecorded, IpRenewalDecisionRules.UnavailableCode));
        _r.Rig.Status(DueTask).Should().Be(EventStatusCode.Completed, "the close is kept");
        _r.Rig.Claims.Rows.Should().BeEmpty();

        _r.FailIpReads = false;
        var repeat = await _r.CloseAsync(DueTask);

        repeat.Value!.Repeated.Should().BeTrue();
        repeat.Value.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));
        _r.PaidOnAtIp.Should().Be(new DateTime(2027, 1, 15), "the first close's date, not the repeat's today");
        (_r.Rig.Writes.Count, _r.IpWrites, _r.Rig.ConfirmRuns.Count, _r.Rig.Claims.Rows.Count, _r.Rig.Submitted.Count).Should().Be((1, 1, 1, 1, 1));
    }

    [Fact(DisplayName = "405b: a final refusal by IP keeps the close, records no Action and answers 422 with IP's code")]
    public async Task IpRefuses_RecordsNoAction()
    {
        _r.Rig.OnWritten = () => _r.RenewalRow = null; // gone between the close's check and IP's own

        var refusal = (await _r.CloseAsync(DueTask)).Refusal!;

        (refusal.Status, refusal.ErrorCode, refusal.ReasonCode).Should().Be((422, ClosureCodes.RenewalRefused, IpRenewalDecisionRules.NotFoundCode));
        _r.Rig.Status(DueTask).Should().Be(EventStatusCode.Completed);
        _r.Rig.Claims.Rows.Should().BeEmpty();
        _r.Rig.Submitted.Should().BeEmpty();
    }

    // ── The period closed by a person at IP (task 405ad, rule 8) ──

    /// <summary>A person closed the period at IP as Not payable: the outcome, the time and the person, and no paid date.</summary>
    private void ClosedAtIpAsNotPayable()
    {
        _r.RenewalRow!["sprk_outcome"] = new OptionSetValue((int)IpRenewalDecisionRules.OutcomeNotPayable);
        _r.RenewalRow["sprk_decidedon"] = new DateTime(2027, 1, 18, 9, 0, 0, DateTimeKind.Utc);
        _r.RenewalRow["sprk_decidedbyid"] = new EntityReference("systemuser", OtherPerson);
        _r.RenewalRow.RowVersion = (long.Parse(_r.RenewalRow.RowVersion) + 1).ToString();
    }

    /// <summary>The Task is closed, IP keeps the person's outcome, and the close recorded nothing beyond itself.</summary>
    private void OnlyTheTaskIsClosed()
    {
        _r.Rig.Status(DueTask).Should().Be(EventStatusCode.Completed, "the close is kept");
        _r.RenewalRow!.GetAttributeValue<OptionSetValue>("sprk_outcome").Value.Should().Be((int)IpRenewalDecisionRules.OutcomeNotPayable);
        (_r.IpWrites, _r.PaidOnAtIp, _r.Rig.Writes.Count, _r.Rig.Claims.Rows.Count, _r.Rig.Submitted.Count).Should().Be((0, null, 1, 0, 0));
    }

    [Fact(DisplayName = "405ad rule 8: a Task's close that IP could not take, repeated after a person closed the period as Not payable, is final: 422 renewal_refused with IP's decision_closed, asked once per request and the same every time; no Action")]
    public async Task RepeatedClose_DecisionClosed_IsFinal()
    {
        _r.FailIpReads = true;
        (await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 15))).Refusal!.ErrorCode.Should().Be(ClosureCodes.RenewalNotRecorded);
        _r.FailIpReads = false;
        ClosedAtIpAsNotPayable();

        for (var repeat = 1; repeat <= 2; repeat++)
        {
            var asked = _r.WriterAsked;
            var refusal = (await _r.CloseAsync(DueTask)).Refusal!;

            (refusal.Status, refusal.ErrorCode, refusal.ReasonCode).Should().Be((422, ClosureCodes.RenewalRefused, "ip_renewal.decision_closed"));
            (_r.WriterAsked - asked).Should().Be(1, "the engine does not ask IP again by itself");
            OnlyTheTaskIsClosed();
        }
    }

    [Fact(DisplayName = "405ad: a person closes the period at IP while its Task is being closed as Completed: IP keeps the person's outcome, and the one who closed the Task is told, 422 renewal_refused with decision_closed; no Action")]
    public async Task PersonAndTaskCloseAtOnce_OneOutcome_TheOtherIsTold()
    {
        _r.Rig.OnWritten = ClosedAtIpAsNotPayable; // after the close read the period as open, before it tells IP

        var refusal = (await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 15))).Refusal!;

        (refusal.Status, refusal.ErrorCode, refusal.ReasonCode).Should().Be((422, ClosureCodes.RenewalRefused, IpRenewalDecisionRules.DecisionClosedCode));
        refusal.Detail.Should().Be("The Task was closed, but the renewal could not be recorded as paid, so its next period was not planned. Check the renewal.");
        OnlyTheTaskIsClosed();
    }

    // ── A Task closed while its record is still open ──

    /// <summary>A first close opened the record and was not written; the Task was then set to Completed with the same outcome and date elsewhere.</summary>
    private async Task ClosedWithAnOpenRecord()
    {
        _r.Rig.ChangeBeforeWrite = DueTask;
        (await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 15))).Refusal!.ErrorCode.Should().Be(ClosureCodes.RowChanged);
        CompletedNatively();
        _r.Record(DueTask)!.Status.Should().Be(RulesRunStatus.InProgress);
    }

    [Fact(DisplayName = "405b ruling 1 must-not-fire: an open record of a closed Task is finished by the same person's repeat")]
    public async Task OpenRecordOfAClosedTask_TheSamePerson_Finishes()
    {
        await ClosedWithAnOpenRecord();

        (await _r.CloseAsync(DueTask)).Value!.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));

        _r.Record(DueTask)!.Status.Should().Be(RulesRunStatus.Completed);
        _r.PaidOnAtIp.Should().Be(new DateTime(2027, 1, 15));
        _r.Rig.Writes.Should().BeEmpty("the Task is not closed again");
    }

    [Theory(DisplayName = "405b ruling 1 must-fire: another person, or a natively changed date, cannot finish an open record: 409, the record stays open and unchanged, nothing recorded")]
    [InlineData("another person")]
    [InlineData("another date")]
    public async Task OpenRecordOfAClosedTask_AMismatch_IsRefused(string mismatch)
    {
        await ClosedWithAnOpenRecord();
        var before = _r.Rig.ConfirmRuns[RecordId(DueTask)].GetAttributeValue<string>(RunRecorder.ResultColumn);
        if (mismatch == "another date")
            _r.Rig.Rows[DueTask][EventStateColumns.CompletedDate] = new DateTime(2027, 1, 19);

        var refusal = (await _r.CloseAsync(DueTask, by: mismatch == "another person" ? OtherPerson : null)).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((409, ClosureCodes.ClosureRecordMismatch));
        refusal.Detail.Should().NotContain(ClosureTestRig.Person.ToString("D"));
        _r.Rig.ConfirmRuns[RecordId(DueTask)].GetAttributeValue<string>(RunRecorder.ResultColumn).Should().Be(before);
        (_r.IpWrites, _r.Rig.Claims.Rows.Count).Should().Be((0, 0));
    }

    /// <summary>A close on 15 January that was written while IP could not be told: the record is Completed, IP and the Action are still to come.</summary>
    private async Task ClosedButIpNotTold()
    {
        _r.FailIpReads = true;
        (await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 15))).Refusal!.ErrorCode.Should().Be(ClosureCodes.RenewalNotRecorded);
        _r.FailIpReads = false;
    }

    [Theory(DisplayName = "405b: a completed record is resumed by another person who may write the Task, on the record's own date, at IP and on the Action, whatever the Task's own date says by then")]
    [InlineData("edited")]
    [InlineData("cleared")]
    public async Task CompletedRecord_IsResumedByAnother(string taskDate)
    {
        await ClosedButIpNotTold();
        _r.Rig.Rows[DueTask][EventStateColumns.CompletedDate] = taskDate == "edited" ? new DateTime(2027, 1, 17) : null;

        (await _r.CloseAsync(DueTask, by: OtherPerson)).Refusal.Should().BeNull();

        _r.PaidOnAtIp.Should().Be(new DateTime(2027, 1, 15));
        BaseDateOfTheAction().Should().Be("2027-01-15");
        _r.Record(DueTask)!.Closure!.ClosedBy.Should().Be(ClosureTestRig.Person);
    }

    [Fact(DisplayName = "405b: a repeat's own date is compared with the record's, not with the Task's edited one: the record's date goes on, another is 409")]
    public async Task CompletedRecord_ARepeatWithADate()
    {
        await ClosedButIpNotTold();
        _r.Rig.Rows[DueTask][EventStateColumns.CompletedDate] = new DateTime(2027, 1, 17);

        (await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 17))).Refusal!.ErrorCode.Should().Be(ClosureCodes.CompletedDateMismatch);
        _r.IpWrites.Should().Be(0);

        (await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 15))).Refusal.Should().BeNull();
        _r.PaidOnAtIp.Should().Be(new DateTime(2027, 1, 15));
    }

    [Fact(DisplayName = "405b must-fire: an open record still needs the Task's own date: cleared, the repeat is 409 and nothing is recorded")]
    public async Task OpenRecord_WithNoTaskDate_IsRefused()
    {
        await ClosedWithAnOpenRecord();
        _r.Rig.Rows[DueTask][EventStateColumns.CompletedDate] = null;

        (await _r.CloseAsync(DueTask)).Refusal!.ErrorCode.Should().Be(ClosureCodes.CompletedDateMismatch);

        _r.Record(DueTask)!.Status.Should().Be(RulesRunStatus.InProgress);
        (_r.IpWrites, _r.Rig.Claims.Rows.Count).Should().Be((0, 0));
    }

    [Fact(DisplayName = "405b must-fire: a Completed record of a close as another outcome does not let a Task later set to Completed natively go on: 409, IP not told, no Action")]
    public async Task CompletedRecordOfAnotherOutcome_StartsNothing()
    {
        _r.Rig.ChangeBeforeWrite = DueTask;
        await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 15)); // leaves an open record
        (await _r.CloseAsync(DueTask, "Waived", new DateOnly(2027, 1, 15))).Refusal.Should().BeNull();
        CompletedNatively();

        (await _r.CloseAsync(DueTask)).Refusal!.ErrorCode.Should().Be(ClosureCodes.ClosureRecordMismatch);

        (_r.WriterAsked, _r.IpWrites, _r.Rig.Claims.Rows.Count).Should().Be((0, 0, 0));
    }

    [Fact(DisplayName = "405b must-not-fire: a period IP shows paid needs no closure record, so one that cannot be trusted does not stop the repeat")]
    public async Task PaidPeriod_WithAnUntrustedRecord_GoesOn()
    {
        await ClosedButIpNotTold();
        _r.Rig.ConfirmRuns[RecordId(DueTask)]["modifiedby"] = new EntityReference("systemuser", OtherPerson);
        (await _r.CloseAsync(DueTask)).Refusal!.ErrorCode.Should().Be(ClosureCodes.ClosureRecordUntrusted);
        _r.PaidByAnotherChannel();

        (await _r.CloseAsync(DueTask)).Value!.RenewalAlreadyPaid.Should().BeTrue();

        _r.IpWrites.Should().Be(0);
        _r.Rig.Claims.Rows.Keys.Should().Equal(ActionKey);
    }

    [Fact(DisplayName = "408b B1 must-fire: a renewal Task whose right is rewritten between the check and the write is 409 row_changed; the Task, its closure record and IP are left as they were")]
    public async Task RightChangedBeforeTheWrite_Is409()
    {
        var production = ClosureRight.Over(_r.Rig.Dataverse.Object, NullLogger.Instance);
        var service = _r.Rig.Service(async (row, action, right, app, ct) =>
        {
            var answer = await production(row, action, right, app, ct);
            _r.Rig.Rows[DueTask][EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Guid.NewGuid());
            return answer;
        });

        var result = await service.CloseAsync(DueTask, ClosureTestRig.Request(completedDate: ClosureTestRig.Today), _r.Rig.Caller(), bulk: false, "corr-408b", CancellationToken.None);

        (result.Refusal!.Status, result.Refusal.ErrorCode).Should().Be((409, ClosureCodes.RowChanged));
        NothingWritten();
        _r.Rig.Transactions.Should().Be(0, "the closure record is completed only in the Task's own transaction");
        _r.IpWrites.Should().Be(0);
        _r.Rig.Status(DueTask).Should().Be(EventStatusCode.Open);
    }

    [Fact(DisplayName = "405ag must-fire: the close of a renewal Task whose Action is about another right now writes nothing, and IP is not read or told; once the Action is back, the same request closes it")]
    public async Task ACloseOfAMovedActionsTask_WritesNothing()
    {
        _r.Rig.PersonsAction(Guid.NewGuid());

        var refusal = (await _r.CloseAsync(DueTask)).Refusal!;

        refusal.ErrorCode.Should().Be(ClosureCodes.RightLinkMismatch);
        refusal.Detail.Should().StartWith("The Action this Task was made from is about another right now.");
        NothingWritten();
        _r.StateReads.Should().BeEmpty();
        _r.IpWrites.Should().Be(0);
        _r.Rig.Status(DueTask).Should().Be(EventStatusCode.Open);

        _r.Rig.PersonsAction();
        (await _r.CloseAsync(DueTask)).Refusal.Should().BeNull();
    }

    [Fact(DisplayName = "405b must-fire: a repeat on a Task whose engine right is not the right the close is about is 422; IP is not read or told and no Action is recorded")]
    public async Task Repeat_AnotherEngineRight_IsRefused()
    {
        await ClosedButIpNotTold();
        _r.StateReads.Clear();
        _r.Rig.Rows[DueTask][EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Guid.NewGuid());
        _r.Rig.Rows[DueTask].Sealed();

        // Task 408b B1: the close's right check refuses it first; the renewal step still refuses it on its own.
        (await _r.CloseAsync(DueTask)).Refusal!.ErrorCode.Should().Be(ClosureCodes.RightLinkMismatch);
        (await _r.Rig.Service((_, _, _, _, _) => Task.FromResult(ClosureRightCheck.Matches))
            .CloseAsync(DueTask, ClosureTestRig.Request(completedDate: null), _r.Rig.Caller(), bulk: false, "corr-405b", CancellationToken.None))
            .Refusal!.ErrorCode.Should().Be(ClosureCodes.StampMismatch);

        _r.StateReads.Should().BeEmpty();
        (_r.IpWrites, _r.Rig.Claims.Rows.Count).Should().Be((0, 0));
    }

    [Theory(DisplayName = "405b: a period of any number is closed on its own row and its own key")]
    [InlineData(4)]
    [InlineData(12)]
    public async Task AnotherPeriod_IsItsOwn(int period)
    {
        _r.UsePeriod(period);

        (await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 15))).Refusal.Should().BeNull();

        _r.StateReads.Select(r => r.Row).Should().Equal(IpRenewalRowId.RowIdOf(ClosureTestRig.Right, null, period));
        (_r.IpWrites, _r.PaidOnAtIp).Should().Be((1, new DateTime(2027, 1, 15)));
        _r.Rig.Claims.Rows.Keys.Should().Equal(KeyOf(period));
    }

    [Theory(DisplayName = "405b: the period is in the Action's key for Completed and Abandoned only; any other outcome that has an Action keeps the per-Task key, with the switch on and off")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnotherOutcomesAction_KeepsThePerTaskKey(bool enabled)
    {
        _r.Enabled = enabled;
        _r.Rig.CatalogOverride = EventOutcomeTestData.Catalog("""{ "outcome": "Waived", "completionAction": "US.TM.RENEWAL.FILED" }""");

        (await _r.CloseAsync(DueTask, "Waived")).Value!.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));
        (await _r.CloseAsync(GraceTask, "Waived")).Value!.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));

        _r.Rig.Claims.Rows.Should().HaveCount(2).And.NotContainKey(ActionKey);
    }

    // ── An open record never holds an open Task (uac-r2 item 2) ──

    [Theory(DisplayName = "405b item 2: an open record of a close that was not written is replaced by the next close, whoever, whenever and as whatever it closes: one record, Completed with the close that was written; the log says the Task and whether it is the same person, and names nobody")]
    [InlineData("Completed", false)]
    [InlineData("NotApplicable", false)]
    [InlineData("NotApplicable", true)]
    public async Task OpenRecord_IsReplacedByTheNextClose(string outcome, bool isTheSame)
    {
        var log = new CapturingLogger<ClosureService>();
        _r.Rig.ServiceLogger = log;
        _r.Rig.ChangeBeforeWrite = DueTask;
        await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 15));

        var by = isTheSame ? ClosureTestRig.Person : OtherPerson;
        (await _r.CloseAsync(DueTask, outcome, new DateOnly(2027, 1, 18), by)).Refusal.Should().BeNull();

        _r.Rig.ConfirmRuns.Keys.Should().Equal(RecordId(DueTask));
        _r.Record(DueTask)!.Status.Should().Be(RulesRunStatus.Completed);
        _r.Record(DueTask)!.Closure.Should().Be(new RunClosure(DueTask, Due, outcome, "2027-01-18", by));
        _r.PaidOnAtIp.Should().Be(outcome == "Completed" ? new DateTime(2027, 1, 18) : null);
        log.Entries.Select(e => e.Message).Should().ContainSingle(m => m.Contains("replaced", StringComparison.Ordinal))
            .Which.Should().Contain(DueTask.ToString("D")).And.EndWith($"the same person: {(isTheSame ? "yes" : "no")}.")
            .And.NotContain(ClosureTestRig.Person.ToString("D")).And.NotContain(OtherPerson.ToString("D"));
    }

    [Fact(DisplayName = "405b item 2 must-not-fire: the same person's same close again replaces nothing and logs no replacement")]
    public async Task OpenRecord_OfTheSameClose_IsNotAReplacement()
    {
        var log = new CapturingLogger<ClosureService>();
        _r.Rig.ServiceLogger = log;
        _r.Rig.ChangeBeforeWrite = DueTask;
        await _r.CloseAsync(DueTask);

        (await _r.CloseAsync(DueTask)).Refusal.Should().BeNull();

        log.Entries.Select(e => e.Message).Should().NotContain(m => m.Contains("replaced", StringComparison.Ordinal));
    }

    [Theory(DisplayName = "405b item 2 must-fire, two people at once: A opens the record, B replaces it and closes, and A's late write is refused with nothing written, even when the Task is open again at the version A read")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoPeopleAtOnce_TheLateWriteIsRefused(bool taskOpenAgain)
    {
        _r.Rig.BeforeTransaction = async () =>
        {
            // A has opened the record, passed every check and built its write. B's whole close happens here.
            _r.Record(DueTask)!.Closure!.ClosedBy.Should().Be(ClosureTestRig.Person);
            var asARead = _r.Rig.Rows[DueTask].RowVersion;
            (await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 18), by: OtherPerson)).Refusal.Should().BeNull();
            if (taskOpenAgain) // so only the record's own version can refuse A
                Reopen(asARead);
        };

        var a = (await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 15))).Refusal!;

        (a.Status, a.ErrorCode).Should().Be((409, ClosureCodes.RowChanged));
        _r.Rig.Writes.Should().ContainSingle("only B's close was written");
        _r.Rig.Status(DueTask).Should().Be(taskOpenAgain ? EventStatusCode.Open : EventStatusCode.Completed);
        _r.Record(DueTask)!.Closure.Should().Be(new RunClosure(DueTask, Due, Outcome, "2027-01-18", OtherPerson));
        (_r.IpWrites, _r.PaidOnAtIp).Should().Be((1, new DateTime(2027, 1, 18)));
        _r.Rig.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "405b item 2: a record deleted under the close is a conflict, not a missing Task; nothing is written")]
    public async Task RecordDeletedUnderTheClose_IsAConflict()
    {
        _r.Rig.BeforeTransaction = () =>
        {
            _r.Rig.ConfirmRuns.Clear();
            return Task.CompletedTask;
        };

        (await _r.CloseAsync(DueTask)).Refusal!.ErrorCode.Should().Be(ClosureCodes.RowChanged);

        NothingWritten();
    }

    private void Reopen(string? version = null)
    {
        var row = _r.Rig.Rows[DueTask];
        row[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open);
        row[EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.GetStateCode(EventStatusCode.Open));
        row[EventStateColumns.CompletedDate] = null;
        row[EngineEventColumns.CompletionOutcome] = null;
        if (version is not null)
            (row.RowVersion, row["versionnumber"]) = (version, long.Parse(version));
    }

    [Theory(DisplayName = "405b item 2 must-fire: a Task reopened after a completed close is 409 closed_task_reopened, as any outcome and by anyone; the record is left as it is and there is no second one")]
    [InlineData("Completed")]
    [InlineData("NotApplicable")]
    public async Task ReopenedTask_IsRefused(string outcome)
    {
        _r.FailIpReads = true; // closed, and IP not told yet
        await _r.CloseAsync(DueTask);
        _r.FailIpReads = false;
        Reopen();
        var before = _r.Record(DueTask)!.Serialize();

        var refusal = (await _r.CloseAsync(DueTask, outcome, by: OtherPerson)).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((409, ClosureCodes.ClosedTaskReopened));
        _r.Rig.ConfirmRuns.Keys.Should().Equal(RecordId(DueTask));
        _r.Record(DueTask)!.Serialize().Should().Be(before);
        _r.Rig.Status(DueTask).Should().Be(EventStatusCode.Open);
        (_r.Rig.Writes.Count, _r.IpWrites, _r.Rig.Claims.Rows.Count).Should().Be((1, 0, 0));
    }

    [Fact(DisplayName = "405b item 2 must-not-fire: the reopened Task whose period IP shows paid closes again as already paid")]
    public async Task ReopenedTask_AlreadyPaid_Closes()
    {
        await _r.CloseAsync(DueTask);
        Reopen();

        (await _r.CloseAsync(DueTask)).Value!.RenewalAlreadyPaid.Should().BeTrue();

        (_r.IpWrites, _r.Rig.ConfirmRuns.Count, _r.Rig.Claims.Rows.Count).Should().Be((1, 1, 1));
        _r.Rig.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle("the evaluation is asked for again under the same key, so it runs once");
    }

    [Theory(DisplayName = "405b item 2: the writer takes only a version-conditional update of a run row beside a close; anything else writes nothing")]
    [InlineData("another table")]
    [InlineData("unconditional")]
    [InlineData("no version")]
    public async Task Writer_RefusesAnyOtherRequest(string how)
    {
        var request = new UpdateRequest
        {
            Target = new Entity(how == "another table" ? "contact" : RunRecorder.RunEntity, Guid.NewGuid()) { RowVersion = how == "no version" ? null : "1" },
            ConcurrencyBehavior = how == "unconditional" ? ConcurrencyBehavior.AlwaysOverwrite : ConcurrencyBehavior.IfRowVersionMatches,
        };
        var close = new EngineEventUpdate(DueTask, new EngineEventStamp(EventOutcomeTestData.RuleKey, "3", "2027.Q1-full-draft", EventOutcomeTestData.ContentHash))
        {
            CompletionOutcome = CompletionOutcomeChoice.Of(ContentCompletionOutcome.Completed),
            StatusCode = EventStatusCode.Completed,
            CompletedDate = ClosureTestRig.Today,
            ClosedOn = ClosureTestRig.Today,
            ClosedBy = ClosureTestRig.Person,
            ExpectedSourceActionId = ClosureTestRig.SourceAction,
            ExpectedRightId = ClosureTestRig.Right,
        };
        var route = new EngineRunRoute(EngineRunKind.Closure, Guid.NewGuid());

        var result = await _r.Rig.Writer().CloseAsync(route, [close], request, CancellationToken.None);

        (result.Outcome, result.ReasonCode).Should().Be((EngineEventWriteOutcome.Refused, EngineEventWriter.CloseShapeCode));

        NothingWritten();
        _r.Rig.Transactions.Should().Be(0);
    }

    // ── The request goes away (uac-r2 item 7) ──

    [Theory(DisplayName = "405b item 7: a request that goes away as the close is written, right after, or as IP is read or told is still finished, on a first close and on a repeat: the close, IP's outcome and the Action")]
    [InlineData("as it is written", false)]
    [InlineData("right after the write", false)]
    [InlineData("as IP is read", false)]
    [InlineData("as IP is told", false)]
    [InlineData("as IP is read", true)]
    [InlineData("as IP is told", true)]
    public async Task CancelledFromTheWriteOn_IsFinished(string when, bool repeat)
    {
        if (repeat)
            await ClosedButIpNotTold();
        using var request = new CancellationTokenSource();
        switch (when)
        {
            case "as it is written": _r.Rig.OnWriting = request.Cancel; break;
            case "right after the write": _r.Rig.OnWritten = request.Cancel; break;
            case "as IP is read": _r.OnIpRead = request.Cancel; break;
            case "as IP is told": _r.OnIpWrite = request.Cancel; break;
        }

        var result = await _r.CloseAsync(DueTask, ct: request.Token);

        request.IsCancellationRequested.Should().BeTrue();
        (result.Value!.Completion, result.Value.Repeated).Should().Be((nameof(CompletionRecordState.Enqueued), repeat));
        _r.PaidAtIp.Should().BeTrue();
        _r.Rig.Claims.Rows.Keys.Should().Equal(ActionKey);
        _r.Rig.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "405b item 7: an ordinary close's write is on the close's own token too")]
    public async Task OrdinaryClose_CancelledAsItIsWritten_IsFinished()
    {
        using var request = new CancellationTokenSource();
        _r.Rig.OnWriting = request.Cancel;

        (await _r.CloseAsync(ClosureTestRig.TaskA, ct: request.Token)).Value!.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));

        request.IsCancellationRequested.Should().BeTrue();
    }

    [Fact(DisplayName = "405b item 7: the limit on the write and the steps after it is 60 seconds, and a service uses it unless a test sets another")]
    public void TheLimit_IsSixtySeconds()
    {
        ClosureService.DefaultAfterWriteLimit.Should().Be(TimeSpan.FromSeconds(60));
        _r.Rig.UnwiredService().AfterWriteLimit.Should().Be(TimeSpan.FromSeconds(60));
    }

    [Fact(DisplayName = "405b item 7 must-not-fire: a request cancelled before the write closes nothing")]
    public async Task CancelledBeforeTheWrite_WritesNothing()
    {
        using var request = new CancellationTokenSource();
        _r.OnStateRead = request.Cancel;

        await FluentActions.Awaiting(() => _r.CloseAsync(DueTask, ct: request.Token)).Should().ThrowAsync<OperationCanceledException>();

        NothingWritten();
    }

    [Theory(DisplayName = "405b item 7: the steps after the write end at the close's own limit; the close is kept, the answer names the step that was not done, and the same close again finishes it")]
    [InlineData(true, ClosureCodes.RenewalNotRecorded)]
    [InlineData(false, ClosureCodes.CompletionNotEnqueued)]
    public async Task AStepThatHangs_EndsAtTheLimit(bool ip, string code)
    {
        _r.Rig.AfterWriteLimit = TimeSpan.FromSeconds(3);
        (_r.HangIp, _r.Rig.HangJobs) = (ip, !ip);

        // The test's own limit: a step on a token that never ends fails here instead of waiting for ever.
        (await _r.CloseAsync(DueTask).WaitAsync(TimeSpan.FromSeconds(30))).Refusal!.ErrorCode.Should().Be(code);

        _r.Rig.Status(DueTask).Should().Be(EventStatusCode.Completed);
        (_r.HangIp, _r.Rig.HangJobs) = (false, false);
        (await _r.CloseAsync(DueTask)).Refusal.Should().BeNull();
        _r.PaidAtIp.Should().BeTrue();
        _r.Rig.Submitted.Should().ContainSingle();
    }

    // ── A Task closed outside the closure route, and a record a person touched ──

    private void CompletedNatively()
    {
        var row = _r.Rig.Rows[DueTask];
        row[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed);
        row[EventStateColumns.CompletedDate] = new DateTime(2027, 1, 15);
        row[EngineEventColumns.CompletionOutcome] = new OptionSetValue(CompletionOutcomeChoice.Of(ContentCompletionOutcome.Completed));
    }

    [Fact(DisplayName = "405b ruling 1 must-fire: a Task set to Completed natively has no record, so a repeat close is 409, opens none and tells IP nothing")]
    public async Task NativelyCompleted_IsRefused()
    {
        CompletedNatively();

        var refusal = (await _r.CloseAsync(DueTask)).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((409, ClosureCodes.ClosureRecordMissing));
        _r.Rig.ConfirmRuns.Should().BeEmpty();
        (_r.IpWrites, _r.Rig.Claims.Rows.Count).Should().Be((0, 0));
    }

    [Fact(DisplayName = "405b: the same Task when IP already shows the period paid records the period's Action, on IP's word and not the Task's")]
    public async Task NativelyCompleted_ButPaidAtIp_Records()
    {
        CompletedNatively();
        _r.PaidByAnotherChannel();
        _r.StateReads.Should().BeEmpty();

        (await _r.CloseAsync(DueTask)).Refusal.Should().BeNull();

        _r.Rig.Claims.Rows.Keys.Should().Equal(ActionKey);
        _r.Rig.ConfirmRuns.Should().BeEmpty();
    }

    [Theory(DisplayName = "405b ruling 1 must-fire: a record a person modified or created is 422 on a first close and on a repeat; it is left as it is and nothing is recorded")]
    [InlineData("modifiedby", true)]
    [InlineData("createdby", true)]
    [InlineData("modifiedby", false)]
    [InlineData("createdby", false)]
    public async Task TamperedRecord_IsRefused(string column, bool repeat)
    {
        if (repeat)
            await ClosedWithAnOpenRecord();
        else
        {
            _r.Rig.ChangeBeforeWrite = DueTask;
            await _r.CloseAsync(DueTask);
        }

        var record = _r.Rig.ConfirmRuns[RecordId(DueTask)];
        record[column] = new EntityReference("systemuser", OtherPerson);
        var before = record.GetAttributeValue<string>(RunRecorder.ResultColumn);

        var refusal = (await _r.CloseAsync(DueTask)).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((422, ClosureCodes.ClosureRecordUntrusted));
        record.GetAttributeValue<string>(RunRecorder.ResultColumn).Should().Be(before);
        (_r.IpWrites, _r.Rig.Claims.Rows.Count).Should().Be((0, 0));
    }

    // ── Abandoned, and what is not a renewal closed as paid ──

    [Theory(DisplayName = "405b R2.4 must-fire: a renewal due or grace Task closed as Abandoned is 400 renewal_decision_required, whatever its close mode and even when IP cannot be read; nothing written")]
    [InlineData(Due, ContentCloseMode.Quick)]
    [InlineData(Grace, ContentCloseMode.Quick)]
    [InlineData(Due, ContentCloseMode.Decision)]
    [InlineData(Due, ContentCloseMode.Quick, true)]
    public async Task Abandoned_IsRefused(string member, ContentCloseMode mode, bool unreadable = false)
    {
        _r.FailStateReads = unreadable;
        _r.Rig.LoneRules[(EventOutcomeTestData.RuleKey, 3, member)] = new ClosureLoneRule(mode, ContentTaskClass.Mandatory);
        var task = member == Due ? DueTask : GraceTask;

        var refusal = (await _r.CloseAsync(task, "Abandoned")).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((400, ClosureCodes.RenewalDecisionRequired));
        NothingWritten(task);
        _r.Rig.ConfirmRuns.Should().BeEmpty();
    }

    [Fact(DisplayName = "405b R2.4 must-not-fire: Abandoned on a block Task and on a renewal instruction Task closes as before, on the per-Task key")]
    public async Task Abandoned_OnAnotherTask_Closes()
    {
        (await _r.CloseAsync(ClosureTestRig.TaskA, "Abandoned")).Refusal.Should().BeNull();
        (await _r.CloseAsync(InstructionTask, "Abandoned")).Refusal.Should().BeNull();

        _r.Rig.Claims.Rows.Should().HaveCount(2).And.NotContainKey(ActionKey);
    }

    [Fact(DisplayName = "405b must-not-fire: a block Task and a renewal instruction Task closed Completed read nothing at IP, open no record, tell IP nothing and keep the per-Task key")]
    public async Task OtherTasks_CloseAsBefore()
    {
        (await _r.CloseAsync(ClosureTestRig.TaskA)).Refusal.Should().BeNull();
        (await _r.CloseAsync(InstructionTask)).Refusal.Should().BeNull();

        OnlyAnOrdinaryClose();
        _r.Rig.Claims.Rows.Should().HaveCount(2).And.NotContainKey(ActionKey);
    }

    [Fact(DisplayName = "405b must-not-fire: NotApplicable on a renewal due Task closes as before: no record, no word to IP")]
    public async Task NotApplicable_ClosesAsBefore()
    {
        (await _r.CloseAsync(DueTask, "NotApplicable")).Refusal.Should().BeNull();

        _r.Rig.ConfirmRuns.Should().BeEmpty();
        (_r.Rig.Transactions, _r.WriterAsked, _r.IpWrites).Should().Be((0, 0, 0));
        _r.Rig.Status(DueTask).Should().Be(EventStatusCode.Closed);
    }

    /// <param name="stateReads">How often IP's row was read (task 405ad: whether the period was closed by mistake is asked with the switch off too).</param>
    private void OnlyAnOrdinaryClose(int stateReads = 0)
    {
        _r.StateReads.Should().HaveCount(stateReads);
        _r.Rig.ConfirmRuns.Should().BeEmpty();
        (_r.Rig.Transactions, _r.WriterAsked, _r.IpReads, _r.IpWrites).Should().Be((0, 0, 0, 0));
    }

    // ── With task 409c: the caller's Read and Write on the source Action, and the Action that was checked ──

    public static TheoryData<string, bool, bool> EveryOutcome()
    {
        var data = new TheoryData<string, bool, bool>();
        foreach (var outcome in Enum.GetNames<ContentCompletionOutcome>())
        {
            foreach (var repeat in new[] { false, true })
            {
                data.Add(outcome, repeat, true);
                data.Add(outcome, repeat, false);
            }
        }

        return data;
    }

    [Theory(DisplayName = "405b with 409c must-fire: a caller who cannot change the source Action gets that one 403 for every outcome, on a first close and on a repeat, before the Task's origin is judged, IP's row read, a record opened or anything written")]
    [MemberData(nameof(EveryOutcome))]
    public async Task SourceActionNotWritable_ComesBeforeEveryRenewalStep(string outcome, bool repeat, bool engineOrigin)
    {
        if (repeat)
            ClosedAs(Enum.Parse<ContentCompletionOutcome>(outcome));
        if (!engineOrigin)
            _r.Rig.Rows[DueTask]["createdby"] = new EntityReference("systemuser", ClosureTestRig.Forger);
        _r.Rig.NotWritable.Add(ClosureTestRig.SourceAction);
        var version = _r.Rig.Rows[DueTask].RowVersion;

        var refusal = (await _r.CloseAsync(DueTask, outcome)).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((403, ClosureCodes.SourceActionNotWritable));
        _r.Rig.WriteChecks.Should().Equal(ClosureTestRig.SourceAction);
        _r.Rig.Rows[DueTask].RowVersion.Should().Be(version);
        _r.Rig.Claims.Rows.Should().BeEmpty();
        _r.Rig.Submitted.Should().BeEmpty();
        OnlyAnOrdinaryClose();

        if (!engineOrigin)
        {
            _r.Rig.NotWritable.Clear();
            (await _r.CloseAsync(DueTask, outcome)).Refusal!.ErrorCode.Should().Be(ClosureCodes.StampMismatch, "the origin is judged next");
        }
    }

    /// <summary>The Task as a close with <paramref name="outcome"/> leaves it.</summary>
    private void ClosedAs(ContentCompletionOutcome outcome)
    {
        var choice = CompletionOutcomeChoice.Of(outcome);
        var row = _r.Rig.Rows[DueTask];
        row[EngineEventColumns.CompletionOutcome] = new OptionSetValue(choice);
        row[EventStateColumns.StatusCode] = new OptionSetValue(EngineEventWriter.ClosureStatusFor(choice));
        row[EventStateColumns.CompletedDate] = new DateTime(2027, 1, 15);
    }

    private void MoveToAnotherAction() => _r.Rig.Repoint(DueTask, _r.Rig.AddOtherAction(), Due);

    [Theory(DisplayName = "405b with 409c must-fire: a Task moved to another Action after the caller's check, on a first close and on a repeat, records no completion Action under it")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MovedAfterTheCheck_RecordsNoAction(bool repeat)
    {
        _r.PaidByAnotherChannel(); // so the completion Action is the next step after the write
        if (repeat)
        {
            _r.Rig.Claims.FailCreates = true;
            (await _r.CloseAsync(DueTask)).Refusal!.ErrorCode.Should().Be(ClosureCodes.CompletionNotEnqueued);
            _r.Rig.Claims.FailCreates = false;
            _r.OnStateRead = MoveToAnotherAction;
        }
        else
        {
            _r.Rig.RepointAfterWrite = (DueTask, _r.Rig.AddOtherAction(), Due);
        }

        var refusal = (await _r.CloseAsync(DueTask)).Refusal!;

        (refusal.Status, refusal.ErrorCode, refusal.ReasonCode).Should().Be((422, ClosureCodes.CompletionRefused, CompletionCodes.StampMismatch));
        _r.Rig.Claims.Rows.Should().BeEmpty();
        _r.Rig.Submitted.Should().BeEmpty();
    }

    [Theory(DisplayName = "405b with 409c must-fire: a Task moved to another Action before the close's one transaction is 409 row_changed; the Task stays open and its open closure record is not touched")]
    [InlineData("before the writer reads it")]
    [InlineData("after the writer read it")]
    public async Task MovedBeforeTheWrite_LeavesTheRecordUntouched(string when)
    {
        _r.Rig.ChangeBeforeWrite = DueTask;
        await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 15)); // leaves an open record
        var record = _r.Rig.ConfirmRuns[RecordId(DueTask)];
        var (before, version) = (record.GetAttributeValue<string>(RunRecorder.ResultColumn), record.RowVersion);
        if (when == "before the writer reads it")
        {
            _r.OnStateRead = MoveToAnotherAction;
        }
        else
        {
            _r.Rig.BeforeTransaction = () =>
            {
                MoveToAnotherAction();
                return Task.CompletedTask;
            };
        }

        var refusal = (await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 18), by: OtherPerson)).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((409, ClosureCodes.RowChanged));
        NothingWritten();
        _r.Rig.ConfirmRuns.Should().ContainSingle();
        (record.GetAttributeValue<string>(RunRecorder.ResultColumn), record.RowVersion).Should().Be((before, version));
        _r.Record(DueTask)!.Status.Should().Be(RulesRunStatus.InProgress);
    }

    [Fact(DisplayName = "405b with 409c: a repeat whose request goes away while IP is told still records the completion Action, under the Action that was checked")]
    public async Task RepeatCancelledAtIp_IsFinished()
    {
        _r.FailIpReads = true;
        await _r.CloseAsync(DueTask);
        _r.FailIpReads = false;
        using var request = new CancellationTokenSource();
        _r.OnIpWrite = request.Cancel;

        var repeat = await _r.CloseAsync(DueTask, ct: request.Token);

        request.IsCancellationRequested.Should().BeTrue();
        repeat.Value!.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));
        _r.Rig.Claims.Rows.Should().ContainSingle().Which.Value.Create.SourceActionId.Should().Be(ClosureTestRig.SourceAction);
        _r.Rig.Submitted.Should().ContainSingle();
    }

    // ── A close that stopped after its write ──

    [Theory(DisplayName = "405b: a close that stops at any point after its write is finished exactly once by the next close, by anyone who may write the Task: one payment on the first close's date, one record, one Action, one evaluation key")]
    [InlineData("the write's own answer")]
    [InlineData("before IP is told")]
    [InlineData("as IP's write lands")]
    [InlineData("before the Action is recorded")]
    [InlineData("before the evaluation is asked for")]
    public async Task StoppedAfterTheWrite_IsFinishedOnce(string point)
    {
        switch (point)
        {
            case "the write's own answer": _r.Rig.OnWritten = () => throw new TimeoutException("the answer was lost"); break;
            case "before IP is told": _r.FailIpReads = true; break;
            case "as IP's write lands": _r.OnIpWrite = () => throw new TimeoutException("the write was lost"); break;
            case "before the Action is recorded": _r.Rig.Claims.FailCreates = true; break;
            case "before the evaluation is asked for": (_r.Rig.HangJobs, _r.Rig.AfterWriteLimit) = (true, TimeSpan.FromSeconds(3)); break;
        }

        // The test's own limit, as in AStepThatHangs_EndsAtTheLimit.
        var stopped = (await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 15)).WaitAsync(TimeSpan.FromSeconds(30))).Refusal!;
        stopped.Status.Should().Be(503);
        (stopped.ErrorCode == ClosureCodes.CloseUnconfirmed).Should().Be(point == "the write's own answer", "every later step knows that the Task was closed");

        _r.Rig.Status(DueTask).Should().Be(EventStatusCode.Completed, "the close is kept");
        _r.Record(DueTask)!.Status.Should().Be(RulesRunStatus.Completed);
        _r.Rig.Submitted.Should().BeEmpty();
        (_r.Rig.OnWritten, _r.FailIpReads, _r.OnIpWrite, _r.Rig.Claims.FailCreates, _r.Rig.HangJobs) = (null, false, null, false, false);

        (await _r.CloseAsync(DueTask, by: OtherPerson)).Value!.Repeated.Should().BeTrue();
        (await _r.CloseAsync(DueTask)).Value!.Repeated.Should().BeTrue();

        (_r.IpWrites, _r.PaidOnAtIp).Should().Be((1, new DateTime(2027, 1, 15)));
        _r.Rig.Writes.Should().ContainSingle();
        _r.Rig.ConfirmRuns.Keys.Should().Equal(RecordId(DueTask));
        _r.Rig.Claims.Rows.Keys.Should().Equal(ActionKey);
        _r.Rig.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle("asked for again under the same key, it runs once");
    }

    [Theory(DisplayName = "405b: every check made as the person comes before the write; the steps after it make none, on a renewal Task and on a block Task")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoCheckAsThePersonAfterTheWrite(bool renewal)
    {
        int? atWrite = null;
        _r.Rig.OnWritten = () => atWrite = _r.Rig.WriteChecks.Count;

        (await _r.CloseAsync(renewal ? DueTask : ClosureTestRig.TaskA)).Value!.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));

        atWrite.Should().BePositive();
        _r.Rig.WriteChecks.Should().HaveCount(atWrite!.Value);
    }

    // ── A close with no closure record, and the way back ──

    [Theory(DisplayName = "405b item 5: a Task closed without a closure record (while the switch was off, or as already paid and unpaid since) answers a repeat with its own code and records nothing; opened again as the side pane does it, it closes with a record, one payment and one Action")]
    [InlineData("switch off")]
    [InlineData("paid, then unpaid")]
    public async Task ClosedWithoutARecord_ReopenedAndClosedAgain(string how)
    {
        if (how == "switch off")
            _r.Enabled = false;
        else
            _r.PaidByAnotherChannel();
        (await _r.CloseAsync(DueTask)).Refusal.Should().BeNull();
        _r.Enabled = true;
        _r.RenewalRow!["sprk_outcome"] = null;

        var refusal = (await _r.CloseAsync(DueTask)).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((409, ClosureCodes.ClosedWithoutRenewalRecord));
        refusal.Detail.Should().Be("This Task was closed without a renewal record. Reopen it and close it again, or ask an administrator to check the renewal.");
        _r.Rig.ConfirmRuns.Should().BeEmpty();
        (_r.WriterAsked, _r.IpWrites).Should().Be((0, 0));

        // The side pane writes the status pair only: the outcome, the run id and the completed date stay on the row.
        var row = _r.Rig.Rows[DueTask];
        row[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open);
        row[EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.GetStateCode(EventStatusCode.Open));
        (await _r.CloseAsync(DueTask, on: new DateOnly(2027, 1, 18), by: OtherPerson)).Refusal.Should().BeNull();

        _r.Record(DueTask)!.Closure.Should().Be(new RunClosure(DueTask, Due, Outcome, "2027-01-18", OtherPerson));
        (_r.IpWrites, _r.PaidOnAtIp).Should().Be((1, new DateTime(2027, 1, 18)));
        _r.Rig.Claims.Rows.Keys.Should().Equal(ActionKey);
        _r.Rig.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle();
    }

    // ── The switch ──

    [Theory(DisplayName = "405b switch off: Completed and Abandoned close as before, and a repeat re-records; IP's row is only looked at for an outcome, no record, no word to it; the Action still carries the period's key")]
    [InlineData("Completed")]
    [InlineData("Abandoned")]
    public async Task SwitchOff_ClosesAsBefore_WithThePeriodKey(string outcome)
    {
        _r.Enabled = false;

        (await _r.CloseAsync(DueTask, outcome)).Value!.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));
        (await _r.CloseAsync(DueTask, outcome)).Value!.Repeated.Should().BeTrue();

        OnlyAnOrdinaryClose(stateReads: 2);
        _r.Mistakes.Asked.Should().Be(0, "an open period is not asked about");
        _r.Rig.Claims.Rows.Keys.Should().Equal(ActionKey);
    }

    [Fact(DisplayName = "405b switch must-fire: off, the W5 outcome write called directly refuses with its own code and never asks for IP's writer")]
    public async Task SwitchOff_TheOutcomeWriteItselfRefuses()
    {
        _r.Enabled = false;
        var close = new ClosureService.RenewalClose(ClosureTestRig.Right, Period,
            new RunClosure(DueTask, Due, Outcome, "2027-01-15", ClosureTestRig.Person), AlreadyPaid: false);

        var result = await _r.Rig.Service().RecordRenewalPaidAsync(close, CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, Renewal, "rules.exec.ip_renewals_off", IpRenewalPeriodStanding.Open));
        (_r.WriterAsked, _r.IpReads, _r.IpWrites).Should().Be((0, 0, 0));
    }

    [Fact(DisplayName = "405b switch: turned off during a close, the person's close is held, not lost: kept, 503 with the switch's code, IP not told; the same close again records its Action")]
    public async Task SwitchedOffDuringAClose_HoldsTheClose()
    {
        _r.OnStateRead = () => _r.Enabled = false;

        var refusal = (await _r.CloseAsync(DueTask)).Refusal!;

        (refusal.Status, refusal.ErrorCode, refusal.ReasonCode).Should().Be((503, ClosureCodes.RenewalNotRecorded, "rules.exec.ip_renewals_off"));
        _r.Rig.Status(DueTask).Should().Be(EventStatusCode.Completed);
        _r.Rig.Claims.Rows.Should().BeEmpty();

        (await _r.CloseAsync(DueTask)).Value!.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));

        _r.Rig.Writes.Should().ContainSingle();
        _r.Rig.Claims.Rows.Keys.Should().Equal(ActionKey);
        (_r.WriterAsked, _r.IpWrites).Should().Be((0, 0));
    }

    [Fact(DisplayName = "405b switch absent (no options registered): a renewal Task closes as before")]
    public async Task SwitchAbsent_ClosesAsBefore()
    {
        _r.Rig.Register = null;

        (await _r.CloseAsync(DueTask)).Refusal.Should().BeNull();

        OnlyAnOrdinaryClose();
    }

    // ── The member key ──

    [Theory(DisplayName = "405b: only period:{n}/due and /grace, in their one spelling, name a renewal period")]
    [InlineData("period:1/due", 1)]
    [InlineData("period:12/grace", 12)]
    [InlineData("period:3/instruction", null)]
    [InlineData("period:0/due", null)]
    [InlineData("period:03/due", null)]
    [InlineData("period:+3/due", null)]
    [InlineData("period:-3/due", null)]
    [InlineData("period: 3/due", null)]
    [InlineData("period:/due", null)]
    [InlineData("period:3/due/x", null)]
    [InlineData("period:3/Due", null)]
    [InlineData("Period:3/due", null)]
    [InlineData("period:99999999999/due", null)]
    [InlineData("period:3~4051ee00aaaa4000800000000000c105/due", 3)] // task 405ah: a period with a mark
    [InlineData("period:12~4051ee00aaaa4000800000000000c105/grace", 12)]
    [InlineData("period:3~4051ee00aaaa4000800000000000c105/instruction", null)]
    [InlineData("period:0~4051ee00aaaa4000800000000000c105/due", null)]
    [InlineData("period:3~/due", null)]
    [InlineData("period:3~4051EE00AAAA4000800000000000C105/due", null)]
    [InlineData("renewal", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void MemberKey(string? key, int? period) => RenewalTaskMember.DueOrGracePeriodOf(key).Should().Be(period);
}
