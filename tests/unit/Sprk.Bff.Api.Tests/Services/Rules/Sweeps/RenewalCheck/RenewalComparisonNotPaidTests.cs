using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalComparisonTests;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// Task 405ah: the renewal check over a period IP records as "Not paid": settled, neither open nor paid. A Task closed because its date passed, or as abandoned,
/// agrees with it; one closed as completed does not; an open one is left over.
/// </summary>
public sealed class RenewalComparisonNotPaidTests
{
    private static readonly RenewalRowState NotPaid = Row with { Outcome = RenewalPeriodOutcome.NotPaid };

    /// <summary>The period of a right whose latest recorded period was not paid, and the same period where the plan was made before the outcome.</summary>
    private static readonly IReadOnlyList<(RenewalComparisonInput Input, string Fine)> Both =
    [
        (Whole with { Expected = None(ExpectedRenewalCodes.Abandoned), Rows = [NotPaid], LastRecordedPeriod = N }, RenewalCheckCodes.NothingDue),
        (Whole with { Rows = [NotPaid] }, RenewalCheckCodes.Equal),
    ];

    [Fact(DisplayName = "405ah must-not-fire: the period's Tasks closed because their date passed agree with Not paid, and so do Tasks closed as abandoned: nothing to confirm, no contradiction, nothing started")]
    public void DatePassedAgrees()
    {
        foreach (var (input, fine) in Both)
        {
            foreach (var outcome in new[] { ContentCompletionOutcome.Missed, ContentCompletionOutcome.Abandoned })
            {
                Only(fine, input with { Tasks = Closed(outcome, DueTask, GraceTask, InstructionTask) });
                Only(fine, input with { Tasks = [.. Closed(outcome, DueTask), .. Closed(ContentCompletionOutcome.Missed, GraceTask)] });
            }

            Only(fine, input with { Tasks = [] });
        }

        // The Tasks alone, over an open row, still ask: the agreement is the row's.
        Only(RenewalCheckCodes.NeedsConfirming, Whole with { Tasks = Closed(ContentCompletionOutcome.Missed, DueTask, GraceTask) });
    }

    [Fact(DisplayName = "405ah must-fire: an open Task of a period IP records as Not paid is an open Task left, shown, and never a contradiction")]
    public void AnOpenTaskIsLeftOver()
    {
        foreach (var (input, _) in Both)
        {
            var all = Only(RenewalCheckCodes.OpenTasksLeft, input);
            Assert.Equal((N, RenewalCheckNext.Show), (all.Period, all.Next));
            Assert.Equal(new[] { Id(1), Id(2), Id(3) }, all.RowIds.Order());

            Assert.Equal([Id(2)], Only(RenewalCheckCodes.OpenTasksLeft, input with { Tasks = [.. Closed(ContentCompletionOutcome.Missed, DueTask), GraceTask] }).RowIds);
        }
    }

    [Fact(DisplayName = "405ah must-fire: a due or grace Task completed, by its close or natively, contradicts Not paid and is shown; an instruction Task does not, and a row that is not this application's own decides nothing")]
    public void CompletedDoesNotAgree()
    {
        foreach (var (input, fine) in Both)
        {
            foreach (var task in new[] { DueTask, GraceTask })
            {
                var closed = Only(RenewalCheckCodes.ContradictsPayment, input with { Tasks = Closed(task) });
                Assert.Equal((N, RenewalCheckNext.Show), (closed.Period, closed.Next));
                Assert.Equal([task.Id], closed.RowIds);
                Assert.Equal([ContentCompletionOutcome.Completed], closed.TaskOutcomes);
                Assert.Equal([task.Id], Only(RenewalCheckCodes.ContradictsPayment, input with { Tasks = [Native(task)] }).RowIds);
            }

            Only(fine, input with { Tasks = Closed(InstructionTask) });
        }

        Assert.DoesNotContain(RenewalCheckCodes.ContradictsPayment, Codes(Whole with { Rows = [NotPaid with { Trusted = false }], Tasks = Closed(DueTask, GraceTask) }));
    }
}
