using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Closures.RenewalClosureTestRig;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 405ad, slice 5: the close route while a renewal period is stated as closed by mistake. Rule 14a, parts 1 and 2: the period's own
/// Tasks. Rule 11: the correction Task.
/// </summary>
public sealed partial class RenewalClosureTests
{
    private const string Elsewhere = IpRenewalDecisionKey.OutcomePaidOtherChannel;
    private const string NotPayable = IpRenewalDecisionKey.OutcomeNotPayable;

    private static readonly Guid CorrectionTask = Guid.Parse("405ad000-0000-4000-8000-0000000005a1");

    /// <summary>A person closed the period at IP as <paramref name="outcome"/>.</summary>
    private static void ClosedByHand(RenewalClosureTestRig rig, string outcome = Elsewhere)
    {
        rig.RenewalRow![IpRenewalDecisionRules.OutcomeColumn] = new OptionSetValue((int)MistakeRecords.CodeOf(outcome));
        rig.RenewalRow[IpRenewalDecisionRules.DecidedOnColumn] = new DateTime(2027, 1, 20, 14, 30, 0, DateTimeKind.Utc);
    }

    /// <summary>The same, and then somebody stated that this was a mistake.</summary>
    private static IpMistakeStatementFacts StatedMistake(RenewalClosureTestRig rig, string outcome = Elsewhere)
    {
        ClosedByHand(rig, outcome);
        return rig.Mistakes.State(rig.RenewalRow!, outcome);
    }

    private static void NothingWritten(RenewalClosureTestRig rig, Guid task)
    {
        rig.Rig.Writes.Should().BeEmpty();
        rig.Rig.ConfirmRuns.Should().BeEmpty();
        rig.Rig.Status(task).Should().Be(EventStatusCode.Open);
        rig.IpWrites.Should().Be(0);
        NoAction(rig);
    }

    private static void NoAction(RenewalClosureTestRig rig)
    {
        rig.Rig.Claims.Rows.Should().BeEmpty();
        rig.Rig.Submitted.Should().BeEmpty();
    }

    // ── Rule 14a, part 1: before the close ──

    public static TheoryData<string, string, bool> EveryCloseOfAPeriodClosedByHand()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var outcome in Enum.GetNames<ContentCompletionOutcome>().Where(o => o != nameof(ContentCompletionOutcome.Missed))) // no person closes a Task as that
        {
            foreach (var enabled in new[] { true, false })
            {
                data.Add(outcome, Elsewhere, enabled);
                data.Add(outcome, NotPayable, enabled);
            }
        }

        return data;
    }

    [Theory(DisplayName = "405ad rule 14a must-fire: a Task of a period that is stated as closed by mistake is closed as nothing: 409 with a code and a text of its own for every outcome, on both switch positions, and nothing is written; without a statement the same close never gets that code")]
    [MemberData(nameof(EveryCloseOfAPeriodClosedByHand))]
    public async Task Stated_CloseAsAnyOutcome_IsRefused_NothingWritten(string outcome, string byHand, bool enabled)
    {
        foreach (var task in new[] { DueTask, GraceTask })
        {
            var rig = new RenewalClosureTestRig(enabled);
            StatedMistake(rig, byHand);

            var refusal = (await rig.CloseAsync(task, outcome)).Refusal!;

            (refusal.Status, refusal.ErrorCode).Should().Be((StatusCodes.Status409Conflict, "rules.closure.renewal_mistake_stated"));
            refusal.Detail.Should().Be("Somebody stated that this renewal period was closed by mistake. Record the true outcome on the renewal first. Nothing was closed.");
            NothingWritten(rig, task);

            var partner = new RenewalClosureTestRig(enabled);
            ClosedByHand(partner, byHand);
            (await partner.CloseAsync(task, outcome)).Refusal?.ErrorCode.Should().NotBe(ClosureCodes.RenewalMistakeStated);
            partner.Mistakes.Asked.Should().BeGreaterThan(0, "the period has a final outcome, so it is asked about");
        }
    }

    [Theory(DisplayName = "405ad rule 14a must-fire: the repeat of a close whose Action was not recorded yet is refused once the period is stated as closed by mistake, and records none; without a statement the repeat records it")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Stated_RepeatedClose_IsRefused_NoAction(bool enabled, bool stated)
    {
        var rig = new RenewalClosureTestRig(enabled);
        if (enabled)
        {
            rig.FailIpReads = true;
            (await rig.CloseAsync(DueTask)).Refusal!.ErrorCode.Should().Be(ClosureCodes.RenewalNotRecorded);
            rig.FailIpReads = false;
        }
        else
        {
            (await rig.CloseAsync(DueTask)).Refusal.Should().BeNull();
            rig.Rig.Claims.Rows.Clear(); // the Action is not there yet
            rig.Rig.Submitted.Clear();
        }

        rig.Rig.Status(DueTask).Should().Be(EventStatusCode.Completed);
        if (stated)
            StatedMistake(rig);
        else
            ClosedByHand(rig);
        var writes = rig.Rig.Writes.Count;

        var repeat = await rig.CloseAsync(DueTask);

        rig.Rig.Writes.Should().HaveCount(writes);
        if (stated)
        {
            (repeat.Refusal!.Status, repeat.Refusal.ErrorCode).Should().Be((StatusCodes.Status409Conflict, ClosureCodes.RenewalMistakeStated));
            NoAction(rig);
        }
        else
        {
            repeat.Value!.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));
            rig.Rig.Claims.Rows.Keys.Should().Equal(ActionKey);
        }
    }

    [Theory(DisplayName = "405ad rule 14a must-fire: the repeat of a close as another outcome than Completed is refused too, on both switch positions")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Stated_RepeatedCloseAsAnotherOutcome_IsRefused(bool enabled)
    {
        var rig = new RenewalClosureTestRig(enabled);
        (await rig.CloseAsync(DueTask, "Waived")).Refusal.Should().BeNull();
        StatedMistake(rig);

        (await rig.CloseAsync(DueTask, "Waived")).Refusal!.ErrorCode.Should().Be(ClosureCodes.RenewalMistakeStated);
    }

    [Theory(DisplayName = "405ad rule 14a must-fire: a statement that is not trusted refuses the close as one that is, also when what it states cannot be read")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task StatementNotTrusted_IsRefusedToo(bool enabled, bool unreadable)
    {
        var rig = new RenewalClosureTestRig(enabled);
        var statement = StatedMistake(rig);
        rig.Mistakes.Untrust(statement.RecordId);
        if (unreadable)
            rig.Mistakes.Restate(statement.RecordId, statement with { PeriodNumber = Period + 1, RenewalId = Guid.NewGuid() });

        (await rig.CloseAsync(DueTask)).Refusal!.ErrorCode.Should().Be(ClosureCodes.RenewalMistakeStated);
        NothingWritten(rig, DueTask);
    }

    [Theory(DisplayName = "405ad rule 14a must-fire: statements that cannot be read are never none: 503 with the code of an unreadable renewal, and nothing is written; once they can be, the close goes on")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StatementsUnreadable_IsUnavailable(bool enabled)
    {
        var rig = new RenewalClosureTestRig(enabled);
        ClosedByHand(rig);
        rig.Mistakes.Fail = true;

        var refusal = (await rig.CloseAsync(DueTask)).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((StatusCodes.Status503ServiceUnavailable, ClosureCodes.RenewalStateUnavailable));
        NothingWritten(rig, DueTask);

        rig.Mistakes.Fail = false;
        (await rig.CloseAsync(DueTask)).Value!.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));
    }

    [Fact(DisplayName = "405ad rule 14a must-fire: with the switch off, a renewal row that cannot be read is 503 too: whether the period is stated as closed by mistake is not known")]
    public async Task SwitchOff_RowUnreadable_IsUnavailable()
    {
        var rig = new RenewalClosureTestRig(enabled: false) { FailStateReads = true };

        var refusal = (await rig.CloseAsync(DueTask)).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((StatusCodes.Status503ServiceUnavailable, ClosureCodes.RenewalStateUnavailable));
        NothingWritten(rig, DueTask);
    }

    [Theory(DisplayName = "405ad rule 14a must-not-fire: a statement about a row that was there before this one does not count")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StatementOfAnEarlierRow_DoesNotCount(bool enabled)
    {
        var rig = new RenewalClosureTestRig(enabled);
        ClosedByHand(rig);
        rig.Mistakes.State(rig.RenewalRow!, ofEarlierRow: true);

        (await rig.CloseAsync(DueTask)).Value!.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));
        rig.Mistakes.Asked.Should().BeGreaterThan(0);
    }

    [Theory(DisplayName = "405ad rule 14a must-not-fire: a statement that was answered with a true outcome does not count any more")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StatementAnswered_DoesNotCount(bool enabled)
    {
        var rig = new RenewalClosureTestRig(enabled);
        rig.Mistakes.Settle(rig.RenewalRow!, StatedMistake(rig), IpRenewalDecisionKey.OutcomePaid);

        (await rig.CloseAsync(DueTask)).Value!.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));
    }

    [Theory(DisplayName = "405ad rule 14a must-not-fire: a close of a Task whose period is open reads no statement, whatever the outcome")]
    [InlineData("Completed")]
    [InlineData("Waived")]
    [InlineData("Extended")]
    public async Task OpenPeriod_ReadsNoStatements(string outcome)
    {
        foreach (var enabled in new[] { true, false })
        {
            var rig = new RenewalClosureTestRig(enabled);

            (await rig.CloseAsync(DueTask, outcome)).Refusal.Should().BeNull();
            (await rig.CloseAsync(InstructionTask, "Waived")).Refusal.Should().BeNull();

            rig.Mistakes.Asked.Should().Be(0);
        }
    }

    // ── Rule 14a, part 2: after the Task was written ──

    [Theory(DisplayName = "405ad rule 14a must-fire: a period that is stated as closed by mistake while its Task is written gets no Action: 422, the Task is closed, and the answer says so; without the statement the Action is recorded")]
    [InlineData("paid during the close", true)]
    [InlineData("paid during the close", false)]
    [InlineData("paid before it", true)]
    [InlineData("paid before it", false)]
    public async Task Stated_WhileTheTaskIsWritten_NoAction_AndSaysSo(string how, bool stated)
    {
        if (how == "paid before it")
        {
            ClosedByHand(_r);
            _r.Rig.OnWritten = () => Meanwhile(_r);
        }
        else
        {
            _r.OnIpRead = () => Meanwhile(_r);
        }

        var result = await _r.CloseAsync(DueTask);

        _r.Rig.Status(DueTask).Should().Be(EventStatusCode.Completed);
        if (stated)
        {
            (result.Refusal!.Status, result.Refusal.ErrorCode).Should().Be((StatusCodes.Status422UnprocessableEntity, "rules.closure.renewal_mistake_stated"));
            result.Refusal.Detail.Should().Be("The Task was closed. Somebody stated that this renewal period was closed by mistake, so its next step was not planned. "
                                              + "Record the true outcome on the renewal.");
            NoAction(_r);
        }
        else
        {
            result.Value!.RenewalAlreadyPaid.Should().BeTrue();
            _r.Rig.Claims.Rows.Keys.Should().Equal(ActionKey);
        }

        void Meanwhile(RenewalClosureTestRig rig)
        {
            _r.OnIpRead = null;
            _r.Rig.OnWritten = null;
            if (stated)
                StatedMistake(rig);
            else
                ClosedByHand(rig);
        }
    }

    [Theory(DisplayName = "405ad rule 14a must-fire: when that cannot be told after the Task was written, no Action is recorded and the renewal is not recorded yet; the same close again records it")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CannotTell_AfterTheTaskIsWritten_IsNotRecordedYet(bool paidBefore)
    {
        if (paidBefore)
        {
            ClosedByHand(_r);
            _r.Rig.OnWritten = () => _r.Mistakes.Fail = true;
        }
        else
        {
            _r.OnIpRead = () =>
            {
                ClosedByHand(_r);
                _r.Mistakes.Fail = true;
            };
        }

        var refusal = (await _r.CloseAsync(DueTask)).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((StatusCodes.Status503ServiceUnavailable, ClosureCodes.RenewalNotRecorded));
        _r.Rig.Status(DueTask).Should().Be(EventStatusCode.Completed);
        NoAction(_r);

        _r.OnIpRead = null;
        _r.Rig.OnWritten = null;
        _r.Mistakes.Fail = false;
        (await _r.CloseAsync(DueTask)).Value!.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));
    }

    // ── Rule 11: the correction Task ──

    /// <summary>The open correction Task of <paramref name="statement"/> in <paramref name="rig"/>.</summary>
    private static void GivenCorrectionTask(RenewalClosureTestRig rig, IpMistakeStatementFacts statement)
    {
        rig.Rig.CatalogOverride = RightNoticeSamples.GenericCatalog();
        rig.Rig.Rows[CorrectionTask] = ClosureTestRig.RenewalTask(CorrectionTask).AsNotice(RightNoticeKinds.ClosedByMistake, statement.RecordId.ToString("D"));
    }

    public static TheoryData<string, bool> EveryOutcomeAndSwitch()
    {
        var data = new TheoryData<string, bool>();
        foreach (var outcome in Enum.GetNames<ContentCompletionOutcome>())
        {
            data.Add(outcome, true);
            data.Add(outcome, false);
        }

        return data;
    }

    [Theory(DisplayName = "405ad rule 11 must-fire: the correction Task is closed as nothing while its statement is in force: 409 with a code and a text of its own for every outcome, on both switch positions, and nothing is written")]
    [MemberData(nameof(EveryOutcomeAndSwitch))]
    public async Task CorrectionTask_EveryOutcomeIsRefused(string outcome, bool enabled)
    {
        var rig = new RenewalClosureTestRig(enabled);
        GivenCorrectionTask(rig, StatedMistake(rig));

        var refusal = (await rig.CloseAsync(CorrectionTask, outcome)).Refusal!;

        (refusal.Status, refusal.ErrorCode, refusal.Detail).Should().Be((StatusCodes.Status409Conflict, "rules.closure.closed_by_mistake",
            "This Task ends when the true outcome is recorded on the renewal. Record it there. Nothing was closed."));
        NothingWritten(rig, CorrectionTask);
    }

    [Theory(DisplayName = "405ad rule 11 must-not-fire: once its statement has ended, a correction Task that was left open is closed by a person as any notice is, with no Action; an outcome its Task type does not list stays refused")]
    [InlineData("Completed", true)]
    [InlineData("Completed", false)]
    [InlineData("NotApplicable", true)]
    [InlineData("Abandoned", true, false)]
    [InlineData("Abandoned", false, false)]
    [InlineData("Waived", true, false)]
    public async Task CorrectionTask_StatementEnded_IsNotRefused(string outcome, bool enabled, bool closes = true)
    {
        var rig = new RenewalClosureTestRig(enabled);
        var statement = StatedMistake(rig);
        GivenCorrectionTask(rig, statement);
        rig.Mistakes.Settle(rig.RenewalRow!, statement, IpRenewalDecisionKey.OutcomePaid);

        var result = await rig.CloseAsync(CorrectionTask, outcome);

        (result.Refusal is null).Should().Be(closes);
        (rig.Rig.Status(CorrectionTask) != EventStatusCode.Open).Should().Be(closes);
        NoAction(rig);
    }

    [Theory(DisplayName = "405ad rule 11a must-fire: when it cannot be told whether its statement has ended, the correction Task is not closed: 503, nothing written")]
    [InlineData("the records")]
    [InlineData("the subject")]
    public async Task CorrectionTask_CannotTell_IsUnavailable(string unreadable)
    {
        var rig = new RenewalClosureTestRig();
        GivenCorrectionTask(rig, StatedMistake(rig));
        if (unreadable == "the records")
            rig.Mistakes.Fail = true;
        else
            rig.Rig.Rows[CorrectionTask] = ClosureTestRig.RenewalTask(CorrectionTask).AsNotice(RightNoticeKinds.ClosedByMistake, "7");

        var refusal = (await rig.CloseAsync(CorrectionTask)).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((StatusCodes.Status503ServiceUnavailable, ClosureCodes.RenewalStateUnavailable));
        NothingWritten(rig, CorrectionTask);
    }
}
