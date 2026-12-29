using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405ad, slice 5: a completion raise of a period that is stated as closed by mistake (rule 14a, part 4), the correction Tasks at a lapse
/// (rule 17), and a Task whose own Action is not verified.
/// </summary>
public sealed partial class IpRenewalCompletionIntakeTests
{
    [Theory(DisplayName = "405ad rule 14a must-fire: a late raise of a person's close, sent after the period was stated as closed by mistake, closes nothing and records nothing; its code is not a final one; without a statement it is taken")]
    [MemberData(nameof(PersonCloses))]
    public async Task LateCompletedRaise_Stated_ClosesNothing_IsNotFinal(string kind)
    {
        var task = OpenTask();
        var raise = ClosedByAPerson(kind);
        var outcome = kind == nameof(IpRenewalOutcomeKind.NotPayable) ? IpRenewalDecisionKey.OutcomeNotPayable : IpRenewalDecisionKey.OutcomePaidOtherChannel;
        var statement = _mistakes.State(_ip[N], outcome);

        (await RaiseAsync(raise)).Should().Be(RefusedWith("ip_completion.mistake_stated"));
        NothingWritten(task);
        IpRenewalCompletionCodes.MistakeStated.Should().NotBe(IpRenewalCompletionCodes.PeriodNeverRaised, "that one is IP's only final refusal");

        // The statement is answered with the same outcome: the same raise is taken now.
        _mistakes.Settle(_ip[N], statement, outcome);
        (await RaiseAsync(raise)).Should().Match<IpRenewalCompletionResult>(r => r.State == IpRenewalCompletionState.Enqueued && r.TasksClosed == 1);
    }

    [Theory(DisplayName = "405ad rule 14a must-fire: whether a period is stated as closed by mistake that cannot be read is never no: the raise is sent again, and nothing is closed or recorded")]
    [MemberData(nameof(PersonCloses))]
    public async Task StatementsUnreadable_IsRaisedAgain(string kind)
    {
        var task = OpenTask();
        var raise = ClosedByAPerson(kind);
        _mistakes.Fail = true;

        (await RaiseAsync(raise)).Should().Be(IpRenewalCompletionResult.Unavailable(IpRenewalCompletionCodes.MistakeUnavailable));
        NothingWritten(task);

        _mistakes.Fail = false;
        (await RaiseAsync(raise)).State.Should().Be(IpRenewalCompletionState.Enqueued);
    }

    [Theory(DisplayName = "405ad rule 14a must-not-fire: a statement about an earlier row, or about another period, does not stop a raise; a raise of an open period and of a lapse asks for none")]
    [InlineData("an earlier row", true)]
    [InlineData("another period", true)]
    [InlineData("an open period", false)]
    [InlineData("a lapse", false)]
    public async Task WhatIsNotStated_IsTaken(string what, bool asked)
    {
        var raise = ClosedByAPerson(nameof(IpRenewalOutcomeKind.Completed));
        switch (what)
        {
            case "an earlier row":
                _mistakes.State(_ip[N], ofEarlierRow: true);
                break;
            case "another period":
                _ip.Row(N + 1, PaidOtherChannel, null, "2027-01-20T14:30:00Z");
                _mistakes.State(_ip[N + 1]);
                break;
            case "an open period":
                _ip.Open(N);
                break;
            default:
                _ip.Abandoned(N);
                raise = Raise(IpRenewalOutcomeKind.LapseInstructed);
                break;
        }

        (await RaiseAsync(raise)).State.Should().Be(what == "an open period" ? IpRenewalCompletionState.Refused : IpRenewalCompletionState.Enqueued);
        (_mistakes.Asked > 0).Should().Be(asked);
    }

    // ── Rule 17: the lapse ends the correction Tasks ──

    [Theory(DisplayName = "405ad rule 17 must-fire: a lapsed right's open correction Tasks end as Not applicable with its renewal Tasks, whatever period they are about; one of another right stays; an instruction to let the right lapse ends none")]
    [InlineData(nameof(IpRenewalOutcomeKind.Lapsed), true)]
    [InlineData(nameof(IpRenewalOutcomeKind.LapseInstructed), false)]
    public async Task Lapsed_EndsTheCorrectionTasks(string kindName, bool ends)
    {
        var kind = Enum.Parse<IpRenewalOutcomeKind>(kindName);
        var due = OpenTask();
        var corrections = new[] { Correction(), Correction() };
        var closed = Correction(status: EventStatusCode.Completed);
        var elsewhere = Correction(right: Guid.NewGuid());
        _ip.Abandoned(N).Closed(ends);

        var result = await RaiseAsync(Raise(kind));

        result.TasksClosed.Should().Be(ends ? 3 : 1);
        _world.Status(due).Should().Be(EventStatusCode.Closed);
        foreach (var task in corrections)
        {
            _world.Status(task).Should().Be(ends ? EventStatusCode.Closed : EventStatusCode.Open);
            _world.Outcome(task).Should().Be(ends ? CompletionOutcomeChoice.Of(ContentCompletionOutcome.NotApplicable) : null);
        }

        (_world.Status(closed), _world.Status(elsewhere)).Should().Be((EventStatusCode.Completed, EventStatusCode.Open));
        _world.Creator.Created.Should().ContainSingle("the lapse's own Action, and none for the correction Tasks");
    }

    [Fact(DisplayName = "405ad rule 17: a correction Task that changes while the lapse ends it stops the raise, and the next one ends it")]
    public async Task Lapsed_ACorrectionTaskThatChanges_IsEndedByTheNextRaise()
    {
        var task = Correction();
        _ip.Abandoned(N).Closed(true);
        _world.ChangeBeforeWrite = task;

        (await RaiseAsync(Raise(IpRenewalOutcomeKind.Lapsed))).State.Should().Be(IpRenewalCompletionState.Unavailable);
        _world.Status(task).Should().Be(EventStatusCode.Open);

        (await RaiseAsync(Raise(IpRenewalOutcomeKind.Lapsed))).State.Should().Be(IpRenewalCompletionState.Enqueued);
        _world.Status(task).Should().Be(EventStatusCode.Closed);
    }

    private Guid Correction(int status = EventStatusCode.Open, Guid? right = null) =>
        _world.AddNotice(Due, RightNoticeKinds.ClosedByMistake, Guid.NewGuid().ToString("D"), status: status, right: right).Id;

    // ── A Task whose own Action is not verified ──

    [Theory(DisplayName = "405ad (uac-r2): a Task of the period whose own Action is not verified closes with the period, and is logged under a code of its own; a verified one logs none")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATaskWhoseActionIsNotVerified_ClosesAndIsLogged(bool verified)
    {
        var task = TaskOfAnotherAction(Right);
        if (!verified)
        {
            // The Action says that the engine made it, about this right, and its seal does not hold.
            var action = EventOutcomeTestData.EngineRow(OtherAction,
                (EngineEventColumns.EngineRight, new EntityReference(EngineEventColumns.EngineRightTable, Right)),
                (EngineEventRegardingLock.RightColumn, new EntityReference("sprk_ipright", Right)),
                ("createdby", new EntityReference("systemuser", Sweeps.Miss.MissWorld.App)));
            action[EngineEventColumns.EngineSeal] = "changed";
            _world.Rows[OtherAction] = action;
        }

        var result = await RaiseAsync(ClosedByAPerson(nameof(IpRenewalOutcomeKind.Completed)));

        (result.State, result.TasksClosed).Should().Be((IpRenewalCompletionState.Enqueued, 1));
        _world.Status(task).Should().Be(EventStatusCode.Completed);
        _log.ValuesOf("Code").OfType<string>().Count(c => c == "rules.ip_completion.source_not_verified").Should().Be(verified ? 0 : 1);
        _log.ValuesOf("Left").Should().BeEmpty();
    }
}
