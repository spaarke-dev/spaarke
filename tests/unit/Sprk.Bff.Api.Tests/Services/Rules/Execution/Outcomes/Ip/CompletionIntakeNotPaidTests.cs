using FluentAssertions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Services.Rules.Closures;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// Task 405ah: a completion raise for a period whose row holds "Not paid" (<see cref="IpRenewalCompletionIntake"/>). Whatever was raised there is nothing to do:
/// no completion Action, no Task closed, and an answer with a code of its own.
/// </summary>
public sealed class CompletionIntakeNotPaidTests
{
    private const string EndedNotPaid = "rules.ip_completion.period_ended_not_paid";

    [Fact(DisplayName = "405ah must-fire: a raise of any kind for a Not paid period records no completion Action, closes no Task and gives no date; the answer is final and has its code")]
    public async Task NoAction_NoTaskClosed()
    {
        foreach (var kind in Enum.GetValues<IpRenewalOutcomeKind>())
        {
            IpRenewalCompletionIntake.OutcomeProblem(kind, IpFactCodes.OutcomeNotPaid).Should().Be(EndedNotPaid, kind.ToString());

            var rig = new RenewalClosureTestRig();
            rig.Rig.Rows[Claim] = IpRenewalCompletionIntakeTests.ClaimRow(Claim, RenewalClosureTestRig.Period, ClosureTestRig.Right, ClosureTestRig.SourceAction, ClosureTestRig.Engine);
            rig.RenewalRow![IpRenewalDecisionRules.OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomeNotPaid);
            var raise = IpRenewalCompletionIntakeTests.Raise(kind) with { RightId = ClosureTestRig.Right, RenewalId = RenewalClosureTestRig.Renewal };

            for (var attempt = 0; attempt < 2; attempt++)
            {
                var result = await IpRenewalCompletionIntakeTests.Over(rig).RaiseAsync(raise, "corr-405ah", CancellationToken.None);

                // The read of the row follows IP's list of known values; until it has this one, the row is refused before its outcome is asked.
                result.Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Refused,
                    IpFactCodes.IsKnownOutcome(IpFactCodes.OutcomeNotPaid) ? EndedNotPaid : IpRenewalCompletionCodes.RenewalUntrusted), kind.ToString());
            }

            foreach (var task in new[] { RenewalClosureTestRig.DueTask, RenewalClosureTestRig.GraceTask, RenewalClosureTestRig.InstructionTask })
                rig.Rig.Status(task).Should().Be(EventStatusCode.Open);
            rig.Rig.Writes.Should().BeEmpty();
            rig.Rig.Claims.Rows.Should().BeEmpty();
            rig.Rig.Submitted.Should().BeEmpty();
        }

        IpRenewalCompletionCodes.All.Should().Contain(EndedNotPaid);
    }

    /// <summary>A row that holds every date: only the outcome decides which one counts, and whether one does.</summary>
    private static IpRenewalRowRead WithEveryDate(long? outcome) => new(
        IpRenewalRowState.Found, outcome, PaidOn: new DateOnly(2027, 1, 15), DecidedOn: Instant.FromUtc(2027, 1, 11, 14, 30), DueDate: new DateOnly(2027, 1, 31));

    [Theory(DisplayName = "405ah: the date of the completion Action comes from an outcome the function names; Not paid, cancelled, open and a value this version does not know give none, though the row holds every date")]
    [InlineData(IpFactCodes.OutcomePaid, "2027-01-15", null)]
    [InlineData(IpFactCodes.OutcomePaidOtherChannel, "2027-01-31", null)]
    [InlineData(IpRenewalDecisionRules.OutcomeNotPayable, "2027-01-31", null)]
    [InlineData(IpFactCodes.OutcomeAbandoned, "2027-01-11", null)]
    [InlineData(IpFactCodes.OutcomeNotPaid, null, EndedNotPaid)]
    [InlineData(IpRenewalDecisionRules.OutcomeCancelled, null, "rules.ip_completion.period_other_outcome")]
    [InlineData(IpFactCodes.OutcomeOnHold, null, "rules.ip_completion.period_not_recorded")]
    [InlineData(null, null, "rules.ip_completion.period_not_recorded")]
    [InlineData(100000009L, null, "rules.ip_completion.renewal_untrusted")]
    public void TheDate_ComesFromANamedOutcome(long? outcome, string? date, string? problem)
    {
        var (day, why) = IpRenewalCompletionIntake.BaseDateOf(WithEveryDate(outcome));

        (day?.ToString("uuuu-MM-dd", System.Globalization.CultureInfo.InvariantCulture), why).Should().Be((date, problem));
    }

    private static readonly Guid Claim = Guid.Parse("405a0000-0000-4000-8000-0000000000c1");
}
