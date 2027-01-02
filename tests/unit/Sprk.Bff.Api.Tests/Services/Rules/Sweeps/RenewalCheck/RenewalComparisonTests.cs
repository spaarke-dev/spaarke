using NodaTime;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Tests.Model;
using Spaarke.Rules.Timeline;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// Task 405k: the renewal check's comparison of the expected period with the stored rows, Tasks and run. Each result of the closed set is
/// produced here, and each state that is not a finding is shown to give none.
/// </summary>
public sealed class RenewalComparisonTests
{
    private const string SlotKey = "US-PAT-MAINT-FEE";
    private const string OtherSlot = "US-TM-RENEWAL";
    private const string TaskMissing = "task_missing";
    internal const int N = 2;
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 6, 0, 0, TimeSpan.Zero);
    internal static readonly LocalDate Due = new(2027, 8, 18);
    private static readonly LocalDate GraceEnd = new(2028, 2, 18);
    private static readonly LocalDate Instruct = new(2027, 5, 18);
    private static readonly RenewalMemory RememberedN = new() { ExpectedPeriod = N };

    // ── what is expected ────────────────────────────────────────────────────────────────────────────────────────────

    private static ExpectedRenewalTask Plan(string member, LocalDate due, PlanAlternative? side = null) =>
        new() { MemberKey = $"period:{N}/{member}", TypeCode = "T", DueDate = due, Alternative = side };

    private static ExpectedRenewalResult Planned(params ExpectedRenewalTask[] tasks) => new()
    {
        Slot = SlotKey,
        Status = ExpectedRenewalStatus.Planned,
        Code = ExpectedRenewalCodes.Planned,
        RuleKey = "US-PAT-MAINT-FEE",
        Period = N,
        DueDate = Due,
        GraceEnd = GraceEnd,
        Tasks = tasks,
    };

    private static ExpectedRenewalResult PlannedAs(int period) =>
        new() { Slot = SlotKey, Status = ExpectedRenewalStatus.Planned, Code = ExpectedRenewalCodes.Planned, Period = period, DueDate = Due };

    internal static readonly ExpectedRenewalResult Usual =
        Planned(Plan("due", Due), Plan("grace", GraceEnd), Plan("instruction", Instruct));

    private static readonly ExpectedRenewalResult DoNotRenew = Planned(
        Plan("do-not-pay", Due, PlanAlternative.DoNotPayRecord), Plan("due", Due, PlanAlternative.OpenTasks), Plan("grace", GraceEnd, PlanAlternative.OpenTasks));

    internal static ExpectedRenewalResult None(string code, ExpectedRenewalStatus status = ExpectedRenewalStatus.NothingDue, params string[] missing) =>
        new() { Slot = SlotKey, Status = status, Code = code, MissingFacts = missing };

    // ── what is stored ──────────────────────────────────────────────────────────────────────────────────────────────

    internal static Guid Id(int n) => new(n, 0, 0, new byte[8]);

    internal static RenewalTaskRow Task(string member, LocalDate? due, int id, int period = N) => new()
    {
        Id = Id(id),
        Slot = SlotKey,
        Period = period,
        Member = member,
        AppCreated = true,
        Seal = RenewalTaskSeal.Verified,
        State = RenewalTaskState.Open,
        Outcome = null,
        DueDate = due,
        DueDateSetByPerson = false,
        RuleKey = "US-PAT-MAINT-FEE",
    };

    internal static readonly RenewalTaskRow DueTask = Task("due", Due, 1);
    internal static readonly RenewalTaskRow GraceTask = Task("grace", GraceEnd, 2);
    internal static readonly RenewalTaskRow InstructionTask = Task("instruction", Instruct, 3);
    internal static readonly RenewalRowState Row = new() { Id = Id(100), Period = N, PeriodsCovered = null, Trusted = true, Outcome = RenewalPeriodOutcome.NoOutcome, DueDate = Due };

    /// <summary>The usual period, wholly there and agreeing.</summary>
    internal static readonly RenewalComparisonInput Whole = new()
    {
        Expected = Usual,
        RightClosed = false,
        Tasks = [DueTask, GraceTask, InstructionTask],
        Rows = [Row],
        LastRecordedPeriod = 1,
        ParentLastPaidPeriod = null,
        SkippedThroughPeriod = null,
        UnreadableHistory = null,
        UnreadableParentHistory = null,
        Run = null,
        CloseRefusedNoRow = false,
        NewestAttempts = new Dictionary<int, RenewalAttempt>(),
        Remembered = RememberedN,
    };

    internal static readonly RenewalComparisonInput Nothing = Whole with { Tasks = [], Rows = [] };

    private static readonly RenewalRunState Applied = new() { InProgress = false, Created = ["row", "due", "grace", "instruction"] };

    private static RenewalComparisonOutcome Compare(RenewalComparisonInput input, DateTimeOffset? now = null) => RenewalComparison.Compare(input, now ?? Now);

    internal static RenewalCheckResult Only(string code, RenewalComparisonInput input, DateTimeOffset? now = null)
    {
        var result = Assert.Single(Compare(input, now).Results);
        Assert.Equal(code, result.Code);
        return result;
    }

    internal static IEnumerable<string> Codes(RenewalComparisonInput input) => Compare(input).Results.Select(r => r.Code);

    internal static RenewalTaskRow[] Closed(params RenewalTaskRow[] tasks) => Closed(ContentCompletionOutcome.Completed, tasks);

    private static RenewalTaskRow[] Cancelled(params RenewalTaskRow[] tasks) => Closed((ContentCompletionOutcome?)null, tasks);

    internal static RenewalTaskRow[] Closed(ContentCompletionOutcome? outcome, params RenewalTaskRow[] tasks) =>
        tasks.Select(t => t with { State = RenewalTaskState.Closed, Outcome = outcome }).ToArray();

    internal static RenewalTaskRow Native(RenewalTaskRow task) => task with { State = RenewalTaskState.CompletedNatively };

    // ── the results for the expected period ─────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "1: the row and the open Tasks on the expected dates are equal")]
    public void Result1_Equal()
    {
        var result = Only(RenewalCheckCodes.Equal, Whole);
        Assert.Equal((N, RenewalCheckNext.None, null), (result.Period, result.Next, result.Reason));
    }

    [Fact(DisplayName = "405f: a period planned with something to review beside it (an unknown instruction code) compares as any planned period, never as could not plan")]
    public void PlannedWithAReview_IsStillPlanned()
    {
        var expected = new ExpectedRenewalResult
        {
            Slot = SlotKey,
            Status = ExpectedRenewalStatus.Planned,
            Code = ExpectedRenewalCodes.Planned,
            Period = N,
            DueDate = Due,
            GraceEnd = GraceEnd,
            Tasks = Usual.Tasks,
            StandingDecision = RenewalStandingDecision.None,
            Review = [new PlanDiagnostic { Kind = PlanDiagnosticKind.ContentDefect, Message = "Why.", RuleKey = SlotKey, MemberKey = $"period:{N}", MissingFacts = [] }],
        };

        Only(RenewalCheckCodes.Equal, Whole with { Expected = expected });
        Only(RenewalCheckCodes.Start, Nothing with { Expected = expected });
    }

    [Fact(DisplayName = "1: the period's Tasks count whichever rule of the slot made them")]
    public void Result1_KeyIsNotTheRule()
    {
        var tasks = Whole.Tasks.Select(t => t with { RuleKey = "US-PAT-MAINT-FEE-NEXT" }).ToList();
        Only(RenewalCheckCodes.Equal, Whole with { Tasks = tasks });

        // Another slot's Tasks are not this period's: a complete set of them leaves every Task of this one missing.
        var another = Whole.Tasks.Select(t => t with { Slot = OtherSlot }).ToList();
        Assert.Equal([TaskMissing, TaskMissing, TaskMissing], Codes(Whole with { Tasks = another }));
    }

    [Fact(DisplayName = "2: no row, no Task and no run is a start; so is a first fee of a right that never had an Action, and a period with no row")]
    public void Result2_Start()
    {
        Assert.Equal((N, RenewalCheckNext.Start), (Only(RenewalCheckCodes.Start, Nothing).Period, Only(RenewalCheckCodes.Start, Nothing).Next));
        Only(RenewalCheckCodes.Start, Nothing with { LastRecordedPeriod = null, Remembered = RenewalMemory.None });
        Only(RenewalCheckCodes.Start, Whole with { Rows = [] });
    }

    [Theory(DisplayName = "3: a run that was refused, skipped or held returns its own code")]
    [InlineData("ip_renewal.standing_mismatch")]
    [InlineData("rules.exec.period_held_by_switch")]
    public void Result3_RunNotApplied(string code)
    {
        var result = Only(RenewalCheckCodes.RunNotApplied, Nothing with { Run = new RenewalRunState { InProgress = false, RefusalCode = code } });
        Assert.Equal((code, RenewalCheckNext.ByRefusalCode), (result.Reason, result.Next));

        // Nothing is missing: the refusal is past.
        Only(RenewalCheckCodes.Equal, Whole with { Run = new RenewalRunState { InProgress = false, RefusalCode = code } });
    }

    [Fact(DisplayName = "4: a run in progress is looked at again until 90 minutes after its last write; then it counts as not finished")]
    public void Result4_RunInProgress()
    {
        RenewalComparisonInput Running(DateTimeOffset? written) => Nothing with { Run = new RenewalRunState { InProgress = true, LastWrittenAt = written } };

        Assert.Equal(RenewalCheckNext.LookAgain, Only(RenewalCheckCodes.LookAgain, Running(Now.AddMinutes(-89))).Next);
        Only(RenewalCheckCodes.LookAgain, Running(null));
        Assert.Equal(RenewalComparison.RunNotFinishedReason, Only(RenewalCheckCodes.RunNotApplied, Running(Now.AddMinutes(-90))).Reason);
        Only(RenewalCheckCodes.Equal, Whole with { Run = new RenewalRunState { InProgress = true, LastWrittenAt = Now } });
    }

    [Fact(DisplayName = "5: a row or a Task the run recorded as created and that is gone was deleted; it is shown and not started")]
    public void Result5_Deleted()
    {
        var row = Only(RenewalCheckCodes.Deleted, Whole with { Rows = [], Run = Applied });
        Assert.Equal(("row", RenewalCheckNext.Show), (row.Member, row.Next));
        Assert.Equal("due", Only(RenewalCheckCodes.Deleted, Whole with { Tasks = [GraceTask, InstructionTask], Run = Applied }).Member);

        // The record of a do-not-renew period is a Task too.
        Assert.Equal("do-not-pay", Only(RenewalCheckCodes.Deleted, Whole with { Expected = DoNotRenew, Tasks = [], Run = Applied with { Created = ["row", "do-not-pay"] } }).Member);

        // Must not fire: a member the run did not create.
        Only(RenewalCheckCodes.Start, Whole with { Rows = [], Run = Applied with { Created = ["due"] } });
    }

    [Theory(DisplayName = "5: a Task that is gone from an open period is a finding of its own: deleted when the run recorded that it created it, missing when no run says so")]
    [InlineData("due")]
    [InlineData("grace")]
    [InlineData("instruction")]
    [InlineData("due", "grace")]
    [InlineData("due", "grace", "instruction")]
    public void TaskGoneFromAnOpenPeriod(params string[] gone)
    {
        foreach (var outcome in new[] { RenewalPeriodOutcome.NoOutcome, RenewalPeriodOutcome.OnHold })
        {
            var input = Whole with { Tasks = Whole.Tasks.Where(t => !gone.Contains(t.Member)).ToList(), Rows = [Row with { Outcome = outcome }] };

            var deleted = Compare(input with { Run = Applied }).Results;
            Assert.All(deleted, r => Assert.Equal((RenewalCheckCodes.Deleted, N, RenewalCheckNext.Show), (r.Code, r.Period, r.Next)));
            Assert.Equal(gone, deleted.Select(r => r.Member));

            // No run, or one that did not record it: that it once was there cannot be told, only that it should be and is not.
            foreach (var run in new[] { null, Applied with { Created = ["row"] } })
            {
                var missing = Compare(input with { Run = run }).Results;
                Assert.All(missing, r => Assert.Equal((TaskMissing, N, RenewalCheckNext.Show | RenewalCheckNext.Start), (r.Code, r.Period, r.Next)));
                Assert.Equal(gone, missing.Select(r => r.Member));
            }
        }

        // Must not fire: the Tasks are there, cancelled ones included.
        Only(RenewalCheckCodes.Equal, Whole with { Tasks = [DueTask, GraceTask, .. Cancelled(InstructionTask)], Run = Applied });
    }

    [Fact(DisplayName = "5: a deleted Task is shown beside the closed ones of its period too, and nothing is made again there")]
    public void DeletedTask_BesideClosedOnes()
    {
        // The due Task was missed and the grace Task, the period's work from then on, is gone.
        var missed = Whole with { Tasks = [InstructionTask, .. Closed(ContentCompletionOutcome.Missed, DueTask)], Run = Applied };
        var results = Compare(missed).Results;
        Assert.Equal([(RenewalCheckCodes.NeedsConfirming, (string?)null), (RenewalCheckCodes.Deleted, "grace")], results.Select(r => (r.Code, r.Member)));
        Assert.DoesNotContain(results, r => r.Next.HasFlag(RenewalCheckNext.Start));

        // The same when it was cancelled and its date has passed, and when every Task of the period but the row is closed or gone.
        var passed = new DateTimeOffset(2027, 8, 20, 6, 0, 0, TimeSpan.Zero);
        Assert.Equal([RenewalCheckCodes.NeedsConfirming, RenewalCheckCodes.Deleted], Compare(missed with { Tasks = [InstructionTask, .. Cancelled(DueTask)] }, passed).Results.Select(r => r.Code));
        Assert.Equal(["grace", "instruction"], Compare(missed with { Tasks = Cancelled(DueTask) }, passed).Results.Where(r => r.Code == RenewalCheckCodes.Deleted).Select(r => r.Member));

        // Must not fire: no run recorded that it created one.
        Only(RenewalCheckCodes.NeedsConfirming, missed with { Run = Applied with { Created = ["row", "due", "instruction"] } });
    }

    [Fact(DisplayName = "6: closed Tasks with no outcome in IP need confirming, never a payment and never new Tasks; an engine close is not a native completion")]
    public void Result6_NeedsConfirming()
    {
        var result = Only(RenewalCheckCodes.NeedsConfirming, Whole with { Tasks = Closed(DueTask, GraceTask, InstructionTask), Run = Applied });
        Assert.Equal((N, RenewalCheckNext.Show), (result.Period, result.Next));
        Assert.Equal([Id(1), Id(2)], result.RowIds.Order());

        // The row open or gone, the grace Task never made: still one result.
        Only(RenewalCheckCodes.NeedsConfirming, Whole with { Tasks = Closed(DueTask), Rows = [] });

        // A completed due Task is not hidden by the grace Task that is still open.
        Only(RenewalCheckCodes.NeedsConfirming, Whole with { Tasks = [GraceTask, InstructionTask, .. Closed(DueTask)] });

        // Must not fire: a closed instruction Task, and a period IP has an outcome for that the Tasks do not contradict.
        Only(RenewalCheckCodes.Equal, Whole with { Tasks = [DueTask, GraceTask, .. Closed(InstructionTask)] });
        Only(RenewalCheckCodes.Equal, Whole with { Tasks = Closed(ContentCompletionOutcome.NotApplicable, DueTask, GraceTask), Rows = [Row with { Outcome = RenewalPeriodOutcome.NotPayable }] });
    }

    [Fact(DisplayName = "6: a due Task cancelled before its due date needs confirming while the grace Task is open; once that date has passed the grace Task is the period's work")]
    public void Result6_CancelledDueTask()
    {
        DateTimeOffset On(LocalDate day) => new(day.Year, day.Month, day.Day, 6, 0, 0, TimeSpan.Zero);
        var cancelled = Whole with { Tasks = [GraceTask, InstructionTask, .. Cancelled(DueTask)] };

        Assert.Equal([Id(1)], Only(RenewalCheckCodes.NeedsConfirming, cancelled).RowIds);
        Only(RenewalCheckCodes.NeedsConfirming, cancelled, On(Due)); // its due date is still today
        Only(RenewalCheckCodes.Equal, cancelled, On(Due.PlusDays(1)));

        // Without a due date it cannot have passed. A second due Task that is open is the period's work whatever happened to the first.
        Only(RenewalCheckCodes.NeedsConfirming, cancelled with { Tasks = [GraceTask, InstructionTask, .. Cancelled(DueTask with { DueDate = null })] }, On(Due.PlusDays(1)));
        Only(RenewalCheckCodes.Equal, cancelled with { Tasks = [.. cancelled.Tasks, DueTask with { Id = Id(9) }] });
    }

    [Fact(DisplayName = "6: a due Task the sweep closed as Missed leaves the period to its open grace Task, and needs confirming once that is closed too")]
    public void Result6_MissedDueTask()
    {
        var missed = Closed(ContentCompletionOutcome.Missed, DueTask);
        Only(RenewalCheckCodes.Equal, Whole with { Tasks = [GraceTask, InstructionTask, .. missed] });

        Only(RenewalCheckCodes.NeedsConfirming, Whole with { Tasks = [.. missed, .. Closed(ContentCompletionOutcome.Missed, GraceTask)] });
        Only(RenewalCheckCodes.NeedsConfirming, Whole with { Tasks = missed, Rows = [] });
        Only(RenewalCheckCodes.NeedsConfirming, Whole with { Tasks = [.. missed, .. Closed(ContentCompletionOutcome.NotApplicable, GraceTask)] });
    }

    [Fact(DisplayName = "6: a closed do-not-pay record with no row needs confirming once the client no longer says not to renew")]
    public void Result6_WithdrawnInstruction() =>
        Only(RenewalCheckCodes.NeedsConfirming, Whole with { Rows = [], Tasks = Closed(Task("do-not-pay", Due, 4)), Run = Applied with { Created = ["do-not-pay"] } });

    [Fact(DisplayName = "7: a close refused because IP has no row is shown and started")]
    public void Result7_CloseRefused()
    {
        Assert.Equal(RenewalCheckNext.Show | RenewalCheckNext.Start, Only(RenewalCheckCodes.CloseRefusedNoRow, Whole with { Rows = [], CloseRefusedNoRow = true }).Next);
        Only(RenewalCheckCodes.Equal, Whole with { CloseRefusedNoRow = true }); // the row is there now

        // The row's id is held by a row this application did not create: that is shown, and nothing is started over it.
        Only(RenewalCheckCodes.RowIdTaken, Whole with { Rows = [Row with { Trusted = false }], CloseRefusedNoRow = true });
    }

    [Fact(DisplayName = "8: a row or a Task with another due date shows both dates")]
    public void Result8_OtherDueDate()
    {
        var other = Due.PlusDays(9);
        var row = Only(RenewalCheckCodes.OtherDueDate, Whole with { Rows = [Row with { DueDate = other }] });
        Assert.Equal(("row", other, Due), (row.Member, row.StoredDate, row.ExpectedDate));
        var task = Only(RenewalCheckCodes.OtherDueDate, Whole with { Tasks = [DueTask with { DueDate = other }, GraceTask, InstructionTask] });
        Assert.Equal(("due", other, Due, RenewalCheckNext.Show), (task.Member, task.StoredDate, task.ExpectedDate, task.Next));
    }

    [Fact(DisplayName = "9: two open Tasks of one member are a duplicate; the Tasks of different members are not")]
    public void Result9_Duplicate()
    {
        var result = Only(RenewalCheckCodes.DuplicateTask, Whole with { Tasks = [.. Whole.Tasks, DueTask with { Id = Id(9), RuleKey = "US-PAT-MAINT-FEE-NEXT" }] });
        Assert.Equal("due", result.Member);
        Assert.Equal([Id(1), Id(9)], result.RowIds);

        // Cancelled, the extra Task ends it. Completed, it is no duplicate either: the period then waits for its outcome.
        var extra = DueTask with { Id = Id(9) };
        Only(RenewalCheckCodes.Equal, Whole with { Tasks = [.. Whole.Tasks, .. Cancelled(extra)] });
        Only(RenewalCheckCodes.NeedsConfirming, Whole with { Tasks = [.. Whole.Tasks, .. Closed(extra)] });
    }

    [Fact(DisplayName = "10: a row at the period's id that this application did not create is shown, its outcome is not read, and nothing is started over it")]
    public void Result10_IdTaken()
    {
        var foreign = Row with { Trusted = false, Outcome = RenewalPeriodOutcome.Paid };
        var result = Only(RenewalCheckCodes.RowIdTaken, Whole with { Rows = [foreign] });
        Assert.Equal([Id(100)], result.RowIds);
        Only(RenewalCheckCodes.RowIdTaken, Nothing with { Rows = [foreign] });
    }

    [Fact(DisplayName = "11: an open look-alike Task is shown and never counts as the period's, so the period is still started")]
    public void Result11_LookAlike()
    {
        var lookAlike = DueTask with { Id = Id(8), AppCreated = false, Seal = null };
        Assert.Equal([RenewalCheckCodes.LookAlikeTask], Codes(Whole with { Tasks = [.. Whole.Tasks, lookAlike] }));
        Assert.Equal([RenewalCheckCodes.LookAlikeTask, RenewalCheckCodes.Start], Codes(Nothing with { Tasks = [lookAlike] }));
        Assert.Equal([RenewalCheckCodes.LookAlikeTask, RenewalCheckCodes.Start], Codes(Nothing with { Tasks = [lookAlike with { Seal = RenewalTaskSeal.HasNoSeal }] }));

        // Whatever its seal says it is a look-alike: only an engine Task was changed outside the system.
        Only(RenewalCheckCodes.LookAlikeTask, Whole with { Tasks = [.. Whole.Tasks, lookAlike with { Seal = RenewalTaskSeal.Mismatch }] });

        // Cancelled or completed it is not said any more, and it still never counts.
        foreach (var closed in new[] { Cancelled(lookAlike)[0], Closed(lookAlike)[0], lookAlike with { State = RenewalTaskState.CompletedNatively } })
        {
            Only(RenewalCheckCodes.Equal, Whole with { Tasks = [.. Whole.Tasks, closed] });
            Only(RenewalCheckCodes.Start, Nothing with { Tasks = [closed] });
        }
    }

    // ── the seal ────────────────────────────────────────────────────────────────────────────────────────────────────

    private static RenewalComparisonInput Sealed(RenewalTaskSeal? seal, RenewalTaskState state = RenewalTaskState.Open) =>
        Whole with { Tasks = [DueTask with { Seal = seal, State = state }, GraceTask, InstructionTask] };

    [Fact(DisplayName = "12, seal verified: the Task counts")]
    public void SealVerified_Counts() => Only(RenewalCheckCodes.Equal, Sealed(RenewalTaskSeal.Verified));

    [Fact(DisplayName = "12, seal that does not match: changed outside the system")]
    public void SealMismatch_ChangedOutside() => AssertNotCounted(RenewalTaskSeal.Mismatch, "task_changed_outside", RenewalCheckNext.Show);

    [Fact(DisplayName = "13, made before the seal: a code of its own")]
    public void MadeBeforeSeal_OwnCode() => AssertNotCounted(RenewalTaskSeal.MadeBeforeSeal, "task_made_before_seal", RenewalCheckNext.Show);

    [Fact(DisplayName = "14, has no seal: a code of its own, counted as a fault")]
    public void NoSeal_OwnCode() => AssertNotCounted(RenewalTaskSeal.HasNoSeal, "task_has_no_seal", RenewalCheckNext.Show | RenewalCheckNext.CountAsFault);

    [Fact(DisplayName = "12, seal that cannot be asked yet: the creator check alone decides, and nothing is said about seals")]
    public void SealNotAvailable_CreatorDecides()
    {
        Only(RenewalCheckCodes.Equal, Sealed(null));
        Assert.Equal([RenewalCheckCodes.CompletedNatively, RenewalCheckCodes.NeedsConfirming], Codes(Sealed(null, RenewalTaskState.CompletedNatively)));
    }

    private static void AssertNotCounted(RenewalTaskSeal seal, string code, RenewalCheckNext next)
    {
        var result = Only(code, Sealed(seal));
        Assert.Equal(("due", N, next), (result.Member, result.Period, result.Next));
        Assert.Equal([Id(1)], result.RowIds);

        // It never counts: completed it is no native completion, with another date no date difference, and it makes no duplicate.
        Only(code, Sealed(seal, RenewalTaskState.CompletedNatively));
        Only(code, Whole with { Tasks = [DueTask with { Seal = seal, DueDate = Due.PlusDays(3) }, GraceTask, InstructionTask] });
        Only(code, Whole with { Tasks = [.. Whole.Tasks, DueTask with { Id = Id(9), Seal = seal }] });

        // Nothing is made in its place while it stands, with or without a row, a run or another Task.
        Only(code, Nothing with { Tasks = [DueTask with { Seal = seal }] });
        Only(code, Nothing with { Tasks = [DueTask with { Seal = seal }], Run = Applied });

        // One that does not match is left out and the rest is compared; one with no seal is all that is said of its period.
        var rest = Whole with { Tasks = [DueTask with { Seal = seal }, GraceTask with { DueDate = Due }, InstructionTask], Run = Applied };
        Assert.Equal((IEnumerable<string>)(seal == RenewalTaskSeal.Mismatch ? [code, RenewalCheckCodes.OtherDueDate] : [code]), Codes(rest));

        // The same for an earlier period: no second code says that it moved.
        var earlier = Task("due", new LocalDate(2023, 8, 18), 7, period: 1) with { Seal = seal };
        var moved = Whole with { Tasks = [.. Whole.Tasks, earlier], LastRecordedPeriod = null, Remembered = new RenewalMemory { ExpectedPeriod = 1 } };
        Assert.Equal((IEnumerable<string>)(seal == RenewalTaskSeal.Mismatch ? [code, RenewalCheckCodes.PeriodMoved] : [code]), Codes(moved));
    }

    [Fact(DisplayName = "12 to 14: once the period has an outcome only a changed Task is still shown")]
    public void Seals_AfterTheOutcome()
    {
        RenewalComparisonInput Earlier(RenewalTaskSeal seal) => Whole with { Tasks = [.. Whole.Tasks, Task("due", new LocalDate(2023, 8, 18), 7, period: 1) with { Seal = seal, State = RenewalTaskState.Closed }] };
        Only(RenewalCheckCodes.TaskChangedOutside, Earlier(RenewalTaskSeal.Mismatch));
        Only(RenewalCheckCodes.Equal, Earlier(RenewalTaskSeal.MadeBeforeSeal));
        Only(RenewalCheckCodes.Equal, Earlier(RenewalTaskSeal.HasNoSeal));
    }

    [Theory(DisplayName = "15: a trusted due or grace Task completed with no engine outcome is a native completion, and the payment needs confirming")]
    [InlineData("due")]
    [InlineData("grace")]
    public void Result15_NativeCompletion(string member)
    {
        var tasks = Whole.Tasks.Select(t => t.Member == member ? t with { State = RenewalTaskState.CompletedNatively } : t).ToList();
        Assert.Equal([RenewalCheckCodes.CompletedNatively, RenewalCheckCodes.NeedsConfirming], Codes(Whole with { Tasks = tasks }));
        Assert.Equal(member, Compare(Whole with { Tasks = tasks }).Results[0].Member);

        // Must not fire: the period has an outcome.
        Assert.DoesNotContain(RenewalCheckCodes.CompletedNatively, Codes(Whole with { Tasks = tasks, Rows = [Row with { Outcome = RenewalPeriodOutcome.Paid }] }));
    }

    [Fact(DisplayName = "15: a natively completed instruction Task is shown without asking for a payment; one of an earlier unsettled period is found too")]
    public void Result15_OtherTasks()
    {
        Only(RenewalCheckCodes.CompletedNatively, Whole with { Tasks = [DueTask, GraceTask, InstructionTask with { State = RenewalTaskState.CompletedNatively }] });

        var earlier = Task("due", new LocalDate(2023, 8, 18), 7, period: 1) with { State = RenewalTaskState.CompletedNatively };
        var results = Compare(Whole with { LastRecordedPeriod = null, Tasks = [.. Whole.Tasks, earlier] }).Results;
        Assert.Equal([(RenewalCheckCodes.CompletedNatively, (int?)1), (RenewalCheckCodes.NeedsConfirming, 1)], results.Select(r => (r.Code, r.Period)));
    }

    // ── a period with no record that is not planned (task 405al) ────────────────────────────────────────────────────

    /// <summary>The answer with the periods the plan passes over, each named for review as the engine does; <paramref name="named"/> false for a reinstated right.</summary>
    private static ExpectedRenewalResult PassingOver(ExpectedRenewalStatus status, bool named, params (int Period, LocalDate? Day, bool NotRolled)[] passed) => new()
    {
        Slot = SlotKey,
        Status = status,
        Code = status == ExpectedRenewalStatus.Planned ? ExpectedRenewalCodes.Planned : ExpectedRenewalCodes.SeriesComplete,
        Period = status == ExpectedRenewalStatus.Planned ? 7 : null,
        DueDate = status == ExpectedRenewalStatus.Planned ? Due : null,
        Tasks = status == ExpectedRenewalStatus.Planned ? [new ExpectedRenewalTask { MemberKey = "period:7/due", TypeCode = "T", DueDate = Due }] : [],
        PassedOver = passed.Select(p => new RenewalPeriodPassedOver { RuleKey = SlotKey, Period = p.Period, ThroughPeriod = p.Period, LastPayableDay = p.Day, NotRolled = p.NotRolled }).ToList(),
        Series = !named ? [] : [.. passed.Select(p => InSeries(p.Period, p.Period, p.Day, p.NotRolled)), .. status == ExpectedRenewalStatus.Planned ? [InSeries(7)] : Array.Empty<RenewalPeriodPassedOver>()],
        Review = !named ? [] : passed.Select(p => new PlanDiagnostic
        {
            Kind = PlanDiagnosticKind.RenewalPeriodPassedOver,
            Message = "Why.",
            RuleKey = SlotKey,
            MemberKey = "period:" + p.Period,
            MissingFacts = [],
        }).ToList(),
    };

    [Fact(DisplayName = "405al: a period with no record that is not planned is shown on every pass, beside the planned period, beside an open one and when none is left; it never reads as equal or as nothing due")]
    public void PeriodPassedOver()
    {
        var (six, day) = (6, new LocalDate(2023, 9, 30));
        var row7 = Row with { Period = 7 };
        var planned = Whole with
        {
            Expected = PassingOver(ExpectedRenewalStatus.Planned, true, (six, day, false)),
            Tasks = [Task("due", Due, 1, period: 7)],
            Rows = [row7],
            LastRecordedPeriod = null,
            Remembered = RenewalMemory.None,
        };

        var result = Only(RenewalCheckCodes.PeriodPassedOver, planned);
        Assert.Equal((six, RenewalCheckNext.Show, day), (result.Period, result.Next, result.LastPayableDay));

        // Nothing stored yet: the planned period starts, and the earlier one is shown.
        Assert.Equal([RenewalCheckCodes.PeriodPassedOver, RenewalCheckCodes.Start], Codes(planned with { Rows = [], Tasks = [] }));
        Assert.Equal([RenewalCheckCodes.PeriodPassedOver], Codes(planned with { Remembered = Compare(planned).Remember }));

        // No year is left. A day no calendar covers is not given as the last one. The years are not consecutive, so each has its own result.
        var none = planned with { Expected = PassingOver(ExpectedRenewalStatus.NothingDue, true, (16, day, true), (18, day, false), (20, null, false)), Rows = [], Tasks = [] };
        Assert.Equal([(16, (LocalDate?)null), (18, day), (20, null)], Compare(none).Results.Select(r => (r.Period!.Value, r.LastPayableDay)));
        Assert.All(Compare(none).Results, r => Assert.Equal(RenewalCheckCodes.PeriodPassedOver, r.Code));

        // A row that this application did not create records nothing.
        Assert.Contains(RenewalCheckCodes.PeriodPassedOver, Codes(planned with { Rows = [row7, Row with { Id = Id(101), Period = six, Trusted = false }] }));

        // A record of a later period does not speak for it (task 405am): only a row that covers it does.
        Only(RenewalCheckCodes.PeriodPassedOver, planned with { LastRecordedPeriod = six });
    }

    [Fact(DisplayName = "405al (must not fire): a period IP records, a right that is closed, and a reinstated right whose plan does not name the period for review")]
    public void PeriodPassedOver_MustNotFire()
    {
        var input = Whole with
        {
            Expected = PassingOver(ExpectedRenewalStatus.Planned, true, (6, new LocalDate(2023, 9, 30), false)),
            Tasks = [Task("due", Due, 1, period: 7)],
            Rows = [Row with { Period = 7 }],
            LastRecordedPeriod = null,
            Remembered = RenewalMemory.None,
        };
        var row6 = Row with { Id = Id(101), Period = 6 };

        Only(RenewalCheckCodes.Equal, input with { Rows = [Row with { Period = 7 }, row6 with { Outcome = RenewalPeriodOutcome.Paid }] });
        Only(RenewalCheckCodes.TwoOpenPeriods, input with { Rows = [Row with { Period = 7 }, row6] });
        Only(RenewalCheckCodes.Equal, input with { SkippedThroughPeriod = 6 });
        Only(RenewalCheckCodes.Equal, input with { Expected = PassingOver(ExpectedRenewalStatus.Planned, false, (6, new LocalDate(2023, 9, 30), false)) });
        Assert.DoesNotContain(RenewalCheckCodes.PeriodPassedOver, Codes(input with { RightClosed = true }));

        // An engine Task of the period with no seal: the code of the seal is the only result the period gets.
        Only(RenewalCheckCodes.TaskHasNoSeal, input with { Tasks = [.. input.Tasks, Task("due", new LocalDate(2023, 3, 31), 7, period: 6) with { Seal = RenewalTaskSeal.HasNoSeal }] });
    }

    // ── one period, one statement, and the periods with no record as ranges (task 405am) ───────────────────────────

    /// <summary>A period of a series: its terms and its last payable day.</summary>
    private static RenewalPeriodPassedOver InSeries(int period, int? through = null) => InSeries(period, through ?? period, LastDay(period), false);

    private static RenewalPeriodPassedOver InSeries(int period, int through, LocalDate? day, bool notRolled) =>
        new() { RuleKey = SlotKey, Period = period, ThroughPeriod = through, LastPayableDay = day, NotRolled = notRolled };

    private static LocalDate LastDay(int period) => new(2014 + period, 9, 30);

    private static IEnumerable<RenewalPeriodPassedOver> Years(int from, int through) => Enumerable.Range(from, through - from + 1).Select(p => InSeries(p));

    /// <summary>The expected period of a series whose first period a date decides; with no period, the series is complete.</summary>
    private static ExpectedRenewalResult Dated(int? period, params RenewalPeriodPassedOver[] series) => new()
    {
        Slot = SlotKey,
        Status = period is null ? ExpectedRenewalStatus.NothingDue : ExpectedRenewalStatus.Planned,
        Code = period is null ? ExpectedRenewalCodes.SeriesComplete : ExpectedRenewalCodes.Planned,
        Period = period,
        DueDate = period is null ? null : Due,
        Series = series,
    };

    private static RenewalRowState RowOf(int period, RenewalPeriodOutcome? outcome = RenewalPeriodOutcome.Paid, int? covered = null, bool trusted = true) =>
        new() { Id = Id(100 + period), Period = period, PeriodsCovered = covered, Trusted = trusted, Outcome = outcome, DueDate = Due };

    /// <summary>Year 9 is expected, or <paramref name="expected"/>, and its own row is open; the series starts with year 5.</summary>
    private static RenewalComparisonInput FromYear5(int expected, params RenewalRowState[] rows) => Nothing with
    {
        Expected = Dated(expected, [.. Years(5, expected)]),
        Rows = [.. rows, RowOf(expected, RenewalPeriodOutcome.NoOutcome)],
        LastRecordedPeriod = rows.Where(r => r.Trusted).Max(r => (int?)r.Period),
        Remembered = RenewalMemory.None,
    };

    /// <summary>The periods passed over, one entry for each result: <c>5-6 8@2022-09-30</c>.</summary>
    private static string PassedOver(RenewalComparisonInput input) => string.Join(" ", Compare(input).Results.Where(r => r.Code == RenewalCheckCodes.PeriodPassedOver)
        .Select(r => r.Period + (r.ThroughPeriod is { } through ? "-" + through : "") + (r.LastPayableDay is { } day ? "@" + day.ToString("yyyy-MM-dd", null) : "")));

    [Fact(DisplayName = "405am S8-1: a period that moved, is passed over and holds open Tasks gives one result, period_passed_over, with the ids of the Tasks; what is remembered stays")]
    public void OnePeriod_PassedOverGoesFirst()
    {
        var input = FromYear5(6) with { Tasks = [Task("due", Due, 7, period: 5), Task("grace", Due, 8, period: 5)], Remembered = new RenewalMemory { ExpectedPeriod = 5 } };
        var outcome = Compare(input);
        var result = Assert.Single(outcome.Results);
        Assert.Equal((RenewalCheckCodes.PeriodPassedOver, 5, LastDay(5)), (result.Code, result.Period, result.LastPayableDay));
        Assert.Null(result.ThroughPeriod);
        Assert.Equal([Id(7), Id(8)], result.RowIds);
        Assert.Equal(5, outcome.Remember.ExpectedPeriod);

        // The same on the next pass, and with nothing remembered.
        Only(RenewalCheckCodes.PeriodPassedOver, input with { Remembered = outcome.Remember });
        Assert.Equal([Id(7), Id(8)], Only(RenewalCheckCodes.PeriodPassedOver, input with { Remembered = RenewalMemory.None }).RowIds);

        // A range has the open Tasks of all its periods; a closed one, a look-alike and one changed outside the system are not among them.
        var range = FromYear5(9) with
        {
            Tasks =
            [
                Task("due", Due, 7, period: 5), Task("due", Due, 8, period: 8), Task("grace", Due, 9, period: 8) with { AppCreated = false },
                Task("due", Due, 10, period: 6) with { Seal = RenewalTaskSeal.Mismatch }, .. Closed(Task("instruction", Due, 11, period: 7)),
            ],
            Remembered = new RenewalMemory { ExpectedPeriod = 6 },
        };
        Assert.Equal([RenewalCheckCodes.TaskChangedOutside, RenewalCheckCodes.PeriodPassedOver], Codes(range));
        Assert.Equal([Id(7), Id(8)], Compare(range).Results[1].RowIds);
        Assert.Equal((5, 8, 6), (Compare(range).Results[1].Period, Compare(range).Results[1].ThroughPeriod, Compare(range).Remember.ExpectedPeriod));
    }

    [Fact(DisplayName = "405am S8-1: a period that moved with open Tasks gives period_moved with their ids and no second result; what is remembered stays")]
    public void OnePeriod_MovedGoesBeforeOpenTasks()
    {
        var earlier = Task("due", new LocalDate(2023, 8, 18), 7, period: 1);
        var input = Whole with { Tasks = [.. Whole.Tasks, earlier], LastRecordedPeriod = null, Remembered = new RenewalMemory { ExpectedPeriod = 1 } };
        var outcome = Compare(input);
        var moved = Assert.Single(outcome.Results);
        Assert.Equal((RenewalCheckCodes.PeriodMoved, 1), (moved.Code, moved.Period));
        Assert.Equal([Id(7)], moved.RowIds);
        Assert.Equal(1, outcome.Remember.ExpectedPeriod);

        // An earlier period is expected again: said once as moved, with its Tasks, and after that the Tasks are said until they are closed.
        var later = Task("due", Due.PlusYears(4), 8, period: 3);
        var back = Whole with { Tasks = [.. Whole.Tasks, later], Remembered = new RenewalMemory { ExpectedPeriod = 3 } };
        Assert.Equal([Id(8)], Only(RenewalCheckCodes.PeriodMoved, back).RowIds);
        Assert.Equal([Id(8)], Only(RenewalCheckCodes.OpenTasksLeft, back with { Remembered = Compare(back).Remember }).RowIds);

        // With no slot the Tasks of the period are those of every slot. One whose slot has a seal code is not hidden by it.
        var noSlot = Nothing with { Expected = NoSlot(ExpectedRenewalCodes.NoRule), Tasks = [DueTask, DueTask with { Id = Id(11), Slot = OtherSlot }] };
        Assert.Equal([Id(1), Id(11)], Only(RenewalCheckCodes.PeriodMoved, noSlot).RowIds.Order());
        Assert.Equal([RenewalCheckCodes.TaskHasNoSeal, RenewalCheckCodes.OpenTasksLeft],
            Codes(noSlot with { Tasks = [DueTask, DueTask with { Id = Id(11), Slot = OtherSlot, Seal = RenewalTaskSeal.HasNoSeal }] }));
    }

    [Fact(DisplayName = "405am S8-1: the three kinds side by side, each about its own period and with its own Tasks")]
    public void OnePeriod_EachHasItsOwn()
    {
        var input = FromYear5(6) with
        {
            Tasks = [Task("due", Due, 4, period: 4), Task("due", Due, 5, period: 5), Task("due", Due, 9, period: 9)],
            Remembered = new RenewalMemory { ExpectedPeriod = 9 },
        };
        Assert.Equal(
            [(RenewalCheckCodes.OpenTasksLeft, (int?)4, Id(4)), (RenewalCheckCodes.PeriodPassedOver, 5, Id(5)), (RenewalCheckCodes.PeriodMoved, 9, Id(9))],
            Compare(input).Results.Select(r => (r.Code, r.Period, Assert.Single(r.RowIds))));
        Assert.Equal(6, Compare(input).Remember.ExpectedPeriod);
    }

    [Theory(DisplayName = "405am S8-1: what is remembered is the same with a series and without one: the earliest period with no outcome, or the expected one")]
    [InlineData(null, null, 9)]
    [InlineData(5, null, 5)]
    [InlineData(7, null, 7)]
    [InlineData(5, 6, 7)] // IP records it through year 6
    [InlineData(5, 8, 9)]
    [InlineData(9, null, 9)]
    [InlineData(11, null, 9)] // an earlier one is expected again
    public void Remembered_IsAsBefore(int? before, int? recorded, int remembered)
    {
        foreach (var series in new RenewalPeriodPassedOver[][] { [.. Years(5, 9)], [] })
        {
            var input = Nothing with
            {
                Expected = Dated(9, series),
                Rows = recorded is { } last ? [RowOf(last), RowOf(9, RenewalPeriodOutcome.NoOutcome)] : [RowOf(9, RenewalPeriodOutcome.NoOutcome)],
                LastRecordedPeriod = recorded,
                Remembered = new RenewalMemory { ExpectedPeriod = before },
            };
            Assert.Equal(remembered, Compare(input).Remember.ExpectedPeriod);
        }
    }

    [Fact(DisplayName = "405am S8-2: the periods from the first one of the series that no row covers, also below the last recorded one, are one result for each run")]
    public void NoRecord_IsNamedAsRanges()
    {
        Assert.Equal("5-8", PassedOver(FromYear5(9)));
        Assert.Equal("5-6 8@2022-09-30", PassedOver(FromYear5(9, RowOf(7))));
        Assert.Equal("5-9", PassedOver(FromYear5(11, RowOf(10))));
        Assert.Equal("8@2022-09-30", PassedOver(FromYear5(9, RowOf(5, covered: 3))));

        // A single one below the last recorded one has its day too.
        Assert.Equal("6@2020-09-30", PassedOver(FromYear5(9, RowOf(5), RowOf(7), RowOf(8))));

        // Nothing is stored at all: the expected period starts, and the others are still one result.
        Assert.Equal([RenewalCheckCodes.PeriodPassedOver, RenewalCheckCodes.Start], Codes(FromYear5(9) with { Rows = [] }));
        Assert.Equal((5, 8, (LocalDate?)null, RenewalCheckNext.Show), Compare(FromYear5(9)).Results.Select(r => (r.Period!.Value, r.ThroughPeriod!.Value, r.LastPayableDay, r.Next)).Single());
    }

    [Fact(DisplayName = "405am S8-2: the series the engine gives under the authored German rule is what the comparison names, from the rule to the ranges")]
    public void NoRecord_OfAnAuthoredRule()
    {
        // Filed 2018-03-15 and granted 2022-02-10: the first year is 5, due 2022-03-31 with six months of grace.
        var content = RenewalInputsExecutionTests.FullRelease();
        var rule = CompiledRule.Compile(RuleJson.Parse(File.ReadAllText(RuleTestContent.SchemaPath("../drafts/authored/rules/DE/PAT-ANNUITY/DE-PAT-ANNUITY-VALIDATION.json"))));
        var filed = FactValue.OfDate(new LocalDate(2018, 3, 15));
        var given = RenewalInputsExecutionTests.FilingFacts(new LocalDate(2018, 3, 15));

        ExpectedRenewalResult Expected(int? recorded, int? open)
        {
            var facts = given.Names.ToDictionary(n => n, n => given.TryGet(n, out var value) ? value : FactValue.Null);
            foreach (var (name, value) in new (string, FactValue)[]
            {
                ("asset.ipType", FactValue.OfText("PATENT")), ("asset.office.st3Code", FactValue.OfText("DE")), ("asset.filingType.code", FactValue.OfText("XX-PAT-VAL")),
                ("asset.status.stageCode", FactValue.OfText("GRANTED")), ("asset.status.lifecycle", FactValue.OfText("IN_FORCE")), ("asset.dates.grant", FactValue.OfDate(new LocalDate(2022, 2, 10))),
                ("asset.parent.filingTypeCode", FactValue.OfText("EP-PAT-APP")), ("asset.parentChain.firstApplication.filingTypeCode", FactValue.OfText("EP-PAT-APP")),
                ("asset.parentChain.firstApplication.filingDate", filed),
                ("asset.renewal.lastRecordedPeriod", recorded is { } last ? FactValue.OfInteger(last) : FactValue.Null), ("asset.renewal.lastPaidPeriod", recorded is { } paid ? FactValue.OfInteger(paid) : FactValue.Null),
                ("asset.renewal.openPeriodNumber", open is { } number ? FactValue.OfInteger(number) : FactValue.Null),
            })
                facts[name] = value;
            return Assert.Single(ExpectedRenewal.For(new ProjectionContext
            {
                Facts = FactSnapshot.Create(facts),
                Rules = [rule],
                Calendars = content.Calendars,
                Parameters = content.Parameters,
                Catalog = content.Catalog,
                Settings = new EvaluationSettings { EngineVersion = "test", Release = content.ReleaseId },
                AsOf = new LocalDate(2025, 10, 15),
                CalendarKnownAt = Instant.FromDateTimeOffset(Now),
                OpenBlocks = [],
                RecordedActions = [],
            }));
        }

        string Named(int expected, params RenewalRowState[] rows)
        {
            var last = rows.Where(r => r.Outcome == RenewalPeriodOutcome.Paid).Max(r => (int?)(r.Period + (r.PeriodsCovered ?? 1) - 1));
            var result = Expected(last, rows.Where(r => r.Outcome == RenewalPeriodOutcome.NoOutcome).Max(r => (int?)r.Period));
            Assert.Equal((ExpectedRenewalStatus.Planned, expected, 5), (result.Status, result.Period, result.SeriesFrom));
            return PassedOver(Nothing with { Expected = result, Rows = rows, LastRecordedPeriod = last, Remembered = RenewalMemory.None });
        }

        Assert.Equal("5-8", Named(9));
        Assert.Equal("5-6 8@2025-09-30", Named(9, RowOf(7), RowOf(9, RenewalPeriodOutcome.NoOutcome)));
        Assert.Equal("5-6", Named(8, RowOf(7)));
        Assert.Equal("5-9", Named(11, RowOf(10)));
        Assert.Equal("", Named(9, RowOf(5, covered: 4)));
    }

    /// <summary>What the two authored UK rules expect on 2024-10-15 of a patent with these dates and this history.</summary>
    private static ExpectedRenewalResult OfTheUkRules(LocalDate filed, LocalDate granted, int? recorded, int? open)
    {
        static FactValue Number(int? value) => value is { } number ? FactValue.OfInteger(number) : FactValue.Null;
        var content = RenewalInputsExecutionTests.FullRelease();
        var given = RenewalInputsExecutionTests.FilingFacts(filed);
        var facts = given.Names.ToDictionary(n => n, n => given.TryGet(n, out var value) ? value : FactValue.Null);
        foreach (var (name, value) in new (string, FactValue)[]
        {
            ("asset.ipType", FactValue.OfText("PATENT")), ("asset.office.st3Code", FactValue.OfText("GB")), ("asset.filingType.code", FactValue.OfText("XX-PAT-APP")),
            ("asset.status.stageCode", FactValue.OfText("GRANTED")), ("asset.status.lifecycle", FactValue.OfText("IN_FORCE")), ("asset.dates.grant", FactValue.OfDate(granted)),
            ("asset.renewal.lastRecordedPeriod", Number(recorded)), ("asset.renewal.lastPaidPeriod", Number(recorded)), ("asset.renewal.openPeriodNumber", Number(open)),
        })
            facts[name] = value;
        return Assert.Single(ExpectedRenewal.For(new ProjectionContext
        {
            Facts = FactSnapshot.Create(facts),
            Rules = new[] { "GB-PAT-ANNUITY", "GB-PAT-ANNUITY-NEXT" }.Select(rule => CompiledRule.Compile(RuleJson.Parse(File.ReadAllText(RuleTestContent.SchemaPath("../drafts/authored/rules/GB/PAT-ANNUITY/" + rule + ".json"))))).ToList(),
            Calendars = content.Calendars,
            Parameters = content.Parameters,
            Catalog = content.Catalog,
            Settings = new EvaluationSettings { EngineVersion = "test", Release = content.ReleaseId },
            AsOf = new LocalDate(2024, 10, 15),
            CalendarKnownAt = Instant.FromDateTimeOffset(Now),
            OpenBlocks = [],
            RecordedActions = [],
        }));
    }

    [Theory(DisplayName = "405am: with a record inside the payment after a late UK grant, the comparison expects the years after it, from the authored rule: nothing moved, passed over or left")]
    [InlineData(5, 6, 7)]
    [InlineData(6, 7, null)]
    public void RestOfThePaymentAfterTheGrant(int recorded, int period, int? through)
    {
        var expected = OfTheUkRules(new LocalDate(2018, 9, 20), new LocalDate(2024, 7, 1), recorded, open: null);
        Assert.Equal((period, through, new LocalDate(2024, 10, 31), (LocalDate?)new LocalDate(2025, 4, 30)), (expected.Period!.Value, expected.ThroughPeriod, expected.DueDate!.Value, expected.GraceEnd));

        // Before the record the whole payment was expected.
        var input = Nothing with
        {
            Expected = expected,
            Rows = [RowOf(5, covered: recorded - 4)],
            LastRecordedPeriod = recorded,
            Remembered = new RenewalMemory { ExpectedPeriod = 5 },
        };
        Assert.Equal(period, Only(RenewalCheckCodes.Start, input).Period);
        Assert.Equal(period, Compare(input).Remember.ExpectedPeriod);

        var due = Task("due", expected.DueDate, 1, period) with { Slot = expected.Slot! };
        var row = RowOf(period, RenewalPeriodOutcome.NoOutcome, covered: (through ?? period) - period + 1) with { DueDate = expected.DueDate }; // the count the engine writes
        Assert.Equal(period, Only(RenewalCheckCodes.Equal, input with { Rows = [.. input.Rows, row], Tasks = [due] }).Period);
    }

    // ── the periods the open row covers (task 405am) ────────────────────────────────────────────────────────────────

    /// <summary>The open row and the due Task of a plan, as the engine stores them, compared with another plan of the same right.</summary>
    private static RenewalComparisonInput PlannedThen(ExpectedRenewalResult then, ExpectedRenewalResult now, int? recorded) => Nothing with
    {
        Expected = now,
        Rows =
        [
            .. recorded is { } last ? new[] { RowOf(5, covered: last - 4) } : [],
            RowOf(then.Period!.Value, RenewalPeriodOutcome.NoOutcome, (then.ThroughPeriod ?? then.Period.Value) - then.Period.Value + 1) with { DueDate = then.DueDate },
        ],
        Tasks = [Task("due", then.DueDate, 1, then.Period.Value) with { Slot = then.Slot! }],
        LastRecordedPeriod = recorded,
        Remembered = new RenewalMemory { ExpectedPeriod = then.Period },
    };

    [Theory(DisplayName = "405am: a UK grant date corrected by one day changes the years of the payment and no due date: the open row of the years before is named for a person, with both last years")]
    [InlineData(15, 14, null, 5, 7, 6)]
    [InlineData(14, 15, null, 5, 6, 7)]
    [InlineData(15, 14, 5, 6, 7, 6)] // year 5 is recorded: years 6 and 7 are planned, and then year 6 alone (no ThroughPeriod)
    [InlineData(14, 15, 5, 6, 6, 7)]
    public void ACorrectedGrantDate_ChangesThePeriodsCovered(int grantedBefore, int grantedNow, int? recorded, int period, int stored, int given)
    {
        ExpectedRenewalResult Of(int day) => OfTheUkRules(new LocalDate(2018, 10, 15), new LocalDate(2024, 7, day), recorded, period);
        var (then, now) = (Of(grantedBefore), Of(grantedNow));
        foreach (var plan in new[] { then, now })
        {
            Assert.Equal((period, (LocalDate?)new LocalDate(2024, 10, 31), (LocalDate?)new LocalDate(2025, 4, 30)), (plan.Period!.Value, plan.DueDate, plan.GraceEnd));
        }

        Assert.Equal((stored == period ? null : stored, given == period ? null : given), (then.ThroughPeriod, now.ThroughPeriod));

        var result = Only("other_periods_covered", PlannedThen(then, now, recorded));
        Assert.Equal((period, "row", stored, given, RenewalCheckNext.Show), (result.Period, result.Member, result.StoredThroughPeriod, result.ExpectedThroughPeriod, result.Next));
        Assert.Equal([Id(100 + period)], result.RowIds);
        Assert.Null(result.StoredDate ?? result.ExpectedDate);
        Assert.Null(result.ThroughPeriod);

        // Said until the row agrees, and what is remembered is as before.
        Assert.Equal(period, Compare(PlannedThen(then, now, recorded)).Remember.ExpectedPeriod);
        Only(RenewalCheckCodes.Equal, PlannedThen(now, now, recorded));
        Only(RenewalCheckCodes.Equal, PlannedThen(then, then, recorded));
    }

    /// <summary>The usual period with a row over <paramref name="covered"/> periods, where the rules give it through <paramref name="through"/> (null: that period alone).</summary>
    private static RenewalComparisonInput Covering(int? covered, int? through) => Whole with
    {
        Expected = new ExpectedRenewalResult
        {
            Slot = SlotKey,
            Status = ExpectedRenewalStatus.Planned,
            Code = ExpectedRenewalCodes.Planned,
            Period = N,
            ThroughPeriod = through,
            DueDate = Due,
            Tasks = Usual.Tasks,
        },
        Rows = [Row with { PeriodsCovered = covered }],
    };

    [Theory(DisplayName = "405am: the last period of the open row is compared with the expected one; no ThroughPeriod is one period, and a row with no stated count covers one")]
    [InlineData(null, null, false)]
    [InlineData(1, null, false)]
    [InlineData(0, null, false)]
    [InlineData(3, N + 2, false)]
    [InlineData(2, null, true)]
    [InlineData(null, N + 1, true)]
    [InlineData(1, N + 1, true)]
    [InlineData(3, N + 1, true)]
    public void ThePeriodsOfTheOpenRow(int? covered, int? through, bool named)
    {
        foreach (var outcome in new[] { RenewalPeriodOutcome.NoOutcome, RenewalPeriodOutcome.OnHold })
        {
            var input = Covering(covered, through);
            input = input with { Rows = [input.Rows[0] with { Outcome = outcome }] };
            var result = Only(named ? "other_periods_covered" : RenewalCheckCodes.Equal, input);
            Assert.Equal(named ? (N + Math.Max(covered ?? 1, 1) - 1, through ?? N) : ((int?)null, (int?)null), (result.StoredThroughPeriod, result.ExpectedThroughPeriod));
        }
    }

    [Fact(DisplayName = "405am: when the periods and the due dates differ, the periods are the one result; it has both dates of the row and the ids of the open Tasks with another date")]
    public void OtherPeriods_GoBeforeOtherDates()
    {
        var other = Due.PlusDays(9);
        var input = Covering(3, N + 1);
        var both = Only("other_periods_covered", input with
        {
            Rows = [input.Rows[0] with { DueDate = other }],
            Tasks = [DueTask with { DueDate = other }, GraceTask, InstructionTask with { DueDate = other }],
        });
        Assert.Equal((other, Due, N + 2, N + 1), (both.StoredDate, both.ExpectedDate, both.StoredThroughPeriod, both.ExpectedThroughPeriod));
        Assert.Equal([Row.Id, DueTask.Id, InstructionTask.Id], both.RowIds);

        // Only a Task differs: the row's dates agree, so none is given.
        var task = Only("other_periods_covered", input with { Tasks = [DueTask with { DueDate = other }, GraceTask, InstructionTask] });
        Assert.Equal([Row.Id, DueTask.Id], task.RowIds);
        Assert.Null(task.StoredDate ?? task.ExpectedDate);

        // Results about other things of the period stand beside it, as beside another due date.
        Assert.Equal(["other_periods_covered", RenewalCheckCodes.TaskMissing], Codes(input with { Tasks = [DueTask, GraceTask] }));
    }

    [Fact(DisplayName = "405am: a date a person set is not taken as shown while only the periods are said; one that was accepted before stays accepted")]
    public void OtherPeriods_AndAPersonsDate()
    {
        var input = Covering(3, N + 1) with { Tasks = [DueTask with { DueDate = Due.PlusDays(-7), DueDateSetByPerson = true }, GraceTask, InstructionTask] };
        var agreeing = input with { Rows = [Row with { PeriodsCovered = 2 }] };

        var first = Compare(input);
        Assert.Equal("other_periods_covered", Assert.Single(first.Results).Code);
        Assert.Empty(first.Remember.ShownDates);
        var shown = Compare(agreeing with { Remembered = first.Remember });
        Assert.Equal((RenewalCheckCodes.OtherDueDate, Due.PlusDays(-7), Due), (Assert.Single(shown.Results).Code, shown.Results[0].StoredDate, shown.Results[0].ExpectedDate));

        var after = Compare(input with { Remembered = shown.Remember });
        Assert.Equal([Row.Id], Assert.Single(after.Results).RowIds);
        Only(RenewalCheckCodes.Equal, agreeing with { Remembered = after.Remember });
    }

    [Fact(DisplayName = "405am (must not fire): the periods of a row that is not trusted, of one that is settled or left behind, and of another period's row are not compared with the expected ones")]
    public void OtherPeriods_MustNotFire()
    {
        var input = Covering(3, null);
        RenewalComparisonInput With(params RenewalRowState[] rows) => input with { Rows = rows };

        Only(RenewalCheckCodes.RowIdTaken, With(input.Rows[0] with { Trusted = false }));
        foreach (var outcome in Enum.GetValues<RenewalPeriodOutcome>().Except([RenewalPeriodOutcome.NoOutcome, RenewalPeriodOutcome.OnHold]))
        {
            Assert.DoesNotContain("other_periods_covered", Codes(With(input.Rows[0] with { Outcome = outcome })));
        }

        Assert.DoesNotContain("other_periods_covered", Codes(input with { SkippedThroughPeriod = N + 2 }));
        Only(RenewalCheckCodes.Equal, With(Row, Row with { Id = Id(101), Period = N - 1, PeriodsCovered = 4, Outcome = RenewalPeriodOutcome.Paid }));
        Assert.DoesNotContain("other_periods_covered", Codes(input with { Rows = [], Tasks = [] }));
        Assert.DoesNotContain("other_periods_covered", Codes(input with { RightClosed = true }));
    }

    [Fact(DisplayName = "405am S8-2: a complete series is named up to its last period")]
    public void NoRecord_OfACompleteSeries()
    {
        RenewalComparisonInput Complete(params RenewalRowState[] rows) =>
            Nothing with { Expected = Dated(null, [.. Years(17, 20)]), Rows = rows, LastRecordedPeriod = rows.Max(r => (int?)r.Period), Remembered = RenewalMemory.None };

        Assert.Equal("17-20", PassedOver(Complete()));
        Assert.Equal("17-19", PassedOver(Complete(RowOf(20))));
        Assert.Equal("17-18", PassedOver(Complete(RowOf(19, covered: 2))));
        Assert.Equal("19-20", PassedOver(Complete(RowOf(17), RowOf(18))));

        // Must not fire: every one has a record. One beyond the series adds none.
        Only(RenewalCheckCodes.NothingDue, Complete(RowOf(17, covered: 4)));
        Only(RenewalCheckCodes.NothingDue, Complete(RowOf(17, covered: 4), RowOf(23)));
    }

    [Fact(DisplayName = "405am: with a complete series a cancelled row covers nothing, so its periods are named; while a period is expected it covers them as before")]
    public void NoRecord_ACancelledRowOfACompleteSeries()
    {
        static RenewalRowState Cancelled(int period, int? covered = null, bool trusted = true) => RowOf(period, RenewalPeriodOutcome.Cancelled, covered, trusted);
        static RenewalComparisonInput With(ExpectedRenewalResult expected, params RenewalRowState[] rows) => Nothing with { Expected = expected, Rows = rows, Remembered = RenewalMemory.None };
        var complete = Dated(null, [.. Years(17, 20)]);

        Assert.Equal("19-20", PassedOver(With(complete, RowOf(17, covered: 2), Cancelled(19, 2))));
        Assert.Equal("18@2032-09-30", PassedOver(With(complete, RowOf(17), Cancelled(18), RowOf(19, covered: 2))));
        Assert.Equal([Id(7)], Compare(With(complete, RowOf(17, covered: 2), Cancelled(19, 2)) with { Tasks = [Task("due", Due, 7, period: 20)] }).Results.Single(r => r.Code == RenewalCheckCodes.PeriodPassedOver).RowIds);

        // A rule whose first period no date decides gives no series: the cancelled row alone says which, and no day is known.
        var noSeries = Dated(null);
        Assert.Equal("2-3", PassedOver(With(noSeries, RowOf(1), Cancelled(2, 2))));
        Assert.Equal("1 3", PassedOver(With(noSeries, Cancelled(3), Cancelled(1))));

        // Must not fire: another row covers the periods, the reinstatement left them behind, the row is not trusted or not cancelled.
        Only(RenewalCheckCodes.NothingDue, With(complete, RowOf(17, covered: 4), Cancelled(19) with { Id = Id(300) }));
        Only(RenewalCheckCodes.NothingDue, With(noSeries, Cancelled(2)) with { SkippedThroughPeriod = 2 });
        Only(RenewalCheckCodes.NothingDue, With(noSeries, Cancelled(2, trusted: false)));
        Only(RenewalCheckCodes.NothingDue, With(noSeries, RowOf(2, RenewalPeriodOutcome.NotPayable)));

        // Must not fire: a series that is not complete. The other code speaks of the row there.
        var goesOn = FromYear5(9, RowOf(5, covered: 2), Cancelled(7, 2));
        Assert.Equal("", PassedOver(goesOn));
        Assert.Contains(RenewalCheckCodes.CouldNotPlan, Codes(goesOn));
        Assert.Equal("", PassedOver(With(PlannedAs(9), Cancelled(7, 2))));
    }

    [Fact(DisplayName = "405am S8-2: a period of several terms is named by its terms, with its one day; the terms its row leaves out are named")]
    public void NoRecord_OfTermsPaidTogether()
    {
        RenewalComparisonInput Blocks(params RenewalRowState[] rows) =>
            FromYear5(11, rows) with { Expected = Dated(11, InSeries(5, 7), InSeries(8, 10), InSeries(11, 13)) };

        Assert.Equal("5-7@2019-09-30", PassedOver(Blocks(RowOf(8, covered: 3))));
        Assert.Equal("5-10", PassedOver(Blocks()));
        Assert.Equal("6-7@2019-09-30", PassedOver(Blocks(RowOf(5), RowOf(8, covered: 3))));
    }

    [Theory(DisplayName = "405am S8-2: a trusted row covers its periods whatever it holds, open, on hold and closed alike; other results speak of it")]
    [InlineData(RenewalPeriodOutcome.NoOutcome)]
    [InlineData(RenewalPeriodOutcome.OnHold)]
    [InlineData(RenewalPeriodOutcome.Paid)]
    [InlineData(RenewalPeriodOutcome.Abandoned)]
    [InlineData(RenewalPeriodOutcome.NotPaid)]
    [InlineData(RenewalPeriodOutcome.NotPayable)]
    [InlineData(RenewalPeriodOutcome.Cancelled)]
    public void ARow_CoversItsPeriods(RenewalPeriodOutcome outcome) =>
        Assert.Equal("5 7-8", string.Join(" ", PassedOver(FromYear5(9, RowOf(6, outcome))).Split(' ').Select(p => p.Split('@')[0])));

    [Fact(DisplayName = "405am S8-3 (must not fire): a rule whose first period no date decides, and a period at or below the limit of a reinstatement; a row that is not trusted covers nothing")]
    public void NoRecord_MustNotFire()
    {
        // No series: whatever the plan passed over, recorded periods lie apart and the right moved.
        var none = FromYear5(9, RowOf(7)) with { Expected = PlannedAs(9) };
        Assert.Null(none.Expected.SeriesFrom);
        Only(RenewalCheckCodes.Equal, none);

        // The limit of a reinstatement.
        Assert.Equal("8@2022-09-30", PassedOver(FromYear5(9) with { SkippedThroughPeriod = 7 }));
        Only(RenewalCheckCodes.Equal, FromYear5(9) with { SkippedThroughPeriod = 8 });
        Assert.Equal("7 9", string.Join(" ", PassedOver(FromYear5(10, RowOf(8)) with { SkippedThroughPeriod = 6 }).Split(' ').Select(p => p.Split('@')[0])));

        // Open Tasks at or below it keep their own result.
        var lapsed = Only(RenewalCheckCodes.OpenTasksLeft, FromYear5(9) with { SkippedThroughPeriod = 8, Tasks = [Task("due", Due, 7, period: 8)] });
        Assert.Equal(RenewalComparison.LapsedPeriodReason, lapsed.Reason);

        // Not trusted.
        Assert.Equal("5-8", PassedOver(FromYear5(9, RowOf(7, trusted: false))));
        Assert.Equal("5-8", PassedOver(FromYear5(9, RowOf(5, covered: 4, trusted: false))));

        // Nothing is compared, or nothing is planned.
        foreach (var other in new[]
        {
            FromYear5(9) with { UnreadableHistory = [] }, FromYear5(9) with { RightClosed = true }, FromYear5(9) with { Rows = [RowOf(6, null)] },
        })
        {
            Assert.Equal("", PassedOver(other));
        }
    }

    [Fact(DisplayName = "405am S8: a period of which the code of a seal is the only result is left out of the range; once a later period is recorded the range names it, with its open Tasks")]
    public void NoRecord_BesideASeal()
    {
        var input = FromYear5(9) with { Tasks = [Task("due", Due, 7, period: 6) with { Seal = RenewalTaskSeal.HasNoSeal }] };
        Assert.Equal([RenewalCheckCodes.TaskHasNoSeal, RenewalCheckCodes.PeriodPassedOver, RenewalCheckCodes.PeriodPassedOver], Codes(input));
        Assert.Equal("5@2019-09-30 7-8", PassedOver(input));

        var recorded = input with { Rows = [RowOf(8), RowOf(9, RenewalPeriodOutcome.NoOutcome)], LastRecordedPeriod = 8 };
        Assert.Equal([Id(7)], Only(RenewalCheckCodes.PeriodPassedOver, recorded).RowIds);
        Assert.Equal("5-7", PassedOver(recorded));
    }

    [Fact(DisplayName = "405al: a first application the rule does not count from is could not plan with its own reason, for a person")]
    public void FirstApplicationNotCounted_IsShown()
    {
        var result = Only(RenewalCheckCodes.CouldNotPlan, Nothing with { Expected = None(ExpectedRenewalCodes.FirstApplicationTypeNotCounted, ExpectedRenewalStatus.CouldNotPlan) });
        Assert.Equal(("first_application_type_not_counted", RenewalCheckNext.Show), (result.Reason, result.Next));
    }

    // ── the period moved ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Another period than last time is shown when IP does not record the earlier one, and equal when its history does")]
    public void PeriodMoved()
    {
        var before = new RenewalMemory { ExpectedPeriod = 1 };
        var moved = Only(RenewalCheckCodes.PeriodMoved, Whole with { Remembered = before, LastRecordedPeriod = null });
        Assert.Equal((1, RenewalCheckNext.Show), (moved.Period, moved.Next));

        Only(RenewalCheckCodes.Equal, Whole with { Remembered = before, LastRecordedPeriod = 1 });
        var decided = Row with { Id = Id(101), Period = 1, Outcome = RenewalPeriodOutcome.NotPayable };
        Only(RenewalCheckCodes.Equal, Whole with { Remembered = before, LastRecordedPeriod = null, Rows = [Row, decided] });

        // A row that is not trusted, open or on hold decides nothing.
        foreach (var row in new[] { decided with { Trusted = false }, decided with { Outcome = RenewalPeriodOutcome.NoOutcome }, decided with { Outcome = RenewalPeriodOutcome.OnHold } })
        {
            // An open row of this application beside the expected period's is a second open period, which is said as well.
            string[] codes = row.Trusted ? [RenewalCheckCodes.TwoOpenPeriods, RenewalCheckCodes.PeriodMoved] : [RenewalCheckCodes.PeriodMoved];
            Assert.Equal(codes, Codes(Whole with { Remembered = before, LastRecordedPeriod = null, Rows = [Row, row] }));
        }

        // The last period ended with no record: also a move.
        Only(RenewalCheckCodes.PeriodMoved, Nothing with { Expected = None(ExpectedRenewalCodes.SeriesComplete) });

        // Each period passed without an outcome is said until it has one; once the earlier one is recorded the next is still remembered.
        var third = Nothing with { Expected = PlannedAs(3), Remembered = before, LastRecordedPeriod = null, Run = Applied with { InProgress = true } };
        var two = Compare(third);
        Assert.Equal([1, 2], two.Results.Where(r => r.Code == RenewalCheckCodes.PeriodMoved).Select(r => r.Period));
        var one = Compare(third with { Remembered = two.Remember, LastRecordedPeriod = 1 });
        Assert.Equal([2], one.Results.Where(r => r.Code == RenewalCheckCodes.PeriodMoved).Select(r => r.Period));
        Assert.Equal(3, Compare(third with { Remembered = one.Remember, LastRecordedPeriod = 2 }).Remember.ExpectedPeriod);

        // An earlier period expected again (its outcome was corrected), or an abandoned right: said once.
        var back = Compare(Whole with { Remembered = new RenewalMemory { ExpectedPeriod = 3 } });
        var backward = Assert.Single(back.Results);
        Assert.Equal((RenewalCheckCodes.PeriodMoved, 3, ExpectedRenewalCodes.Planned, Due), (backward.Code, backward.Period, backward.Reason, backward.ExpectedDate));
        Assert.Equal(N, back.Remember.ExpectedPeriod);
        Assert.Null(Compare(Nothing with { Expected = None(ExpectedRenewalCodes.Abandoned) }).Remember.ExpectedPeriod);
    }

    [Fact(DisplayName = "Open Tasks of a settled period and of a right whose abandonment IP confirmed are shown; no result asks for a close")]
    public void OpenTasksLeft()
    {
        var old = Task("grace", new LocalDate(2024, 2, 18), 7, period: 1);
        var settled = Only(RenewalCheckCodes.OpenTasksLeft, Whole with { Tasks = [.. Whole.Tasks, old] });
        Assert.Equal((1, RenewalCheckNext.Show), (settled.Period, settled.Next));

        var abandoned = Whole with { Expected = None(ExpectedRenewalCodes.Abandoned), Rows = [Row with { Outcome = RenewalPeriodOutcome.Abandoned }] };
        Assert.Equal(3, Only(RenewalCheckCodes.OpenTasksLeft, abandoned).RowIds.Count);
        var cancelled = Whole with { Rows = [Row with { Outcome = RenewalPeriodOutcome.Cancelled }] };
        Assert.Equal([RenewalCheckCodes.OpenTasksLeft, RenewalCheckCodes.CouldNotPlan], Codes(cancelled));

        // An ordinary plan creates its Tasks although IP already shows the period paid: every open one is named.
        var paid = Only(RenewalCheckCodes.OpenTasksLeft, Whole with { Rows = [Row with { Outcome = RenewalPeriodOutcome.Paid }] });
        Assert.Equal(Whole.Tasks.Select(t => t.Id).Order(), paid.RowIds.Order());

        // Must not fire: they are closed.
        Only(RenewalCheckCodes.NothingDue, abandoned with { Tasks = Closed(ContentCompletionOutcome.Abandoned, [.. Whole.Tasks]) });
    }

    [Fact(DisplayName = "An open due Task of a period IP records as abandoned is an open Task left, never a contradiction: an open Task claims no payment")]
    public void OpenTaskUnderAbandoned_IsLeftOpen()
    {
        foreach (var outcome in new[] { RenewalPeriodOutcome.Abandoned, RenewalPeriodOutcome.StandingAbandoned })
        {
            foreach (var expected in new[] { None(ExpectedRenewalCodes.Abandoned), Usual })
            {
                var left = Only(RenewalCheckCodes.OpenTasksLeft, Whole with { Expected = expected, Tasks = [DueTask], Rows = [Row with { Outcome = outcome }] });
                Assert.Equal([Id(1)], left.RowIds);
            }
        }
    }

    [Theory(DisplayName = "An open engine Task with no seal of a settled period is an open Task left too; a closed one is not, and a changed one keeps its own code")]
    [InlineData(RenewalTaskSeal.MadeBeforeSeal)]
    [InlineData(RenewalTaskSeal.HasNoSeal)]
    public void OpenTasksLeft_WithNoSeal(object seal)
    {
        var old = Task("due", new LocalDate(2023, 8, 18), 7, period: 1) with { Seal = (RenewalTaskSeal)seal };
        var other = Task("grace", new LocalDate(2024, 2, 18), 8, period: 1);

        var left = Only(RenewalCheckCodes.OpenTasksLeft, Whole with { Tasks = [.. Whole.Tasks, old, other] });
        Assert.Equal((1, RenewalCheckNext.Show), (left.Period, left.Next));
        Assert.Equal([Id(7), Id(8)], left.RowIds);
        Only(RenewalCheckCodes.OpenTasksLeft, Nothing with { Tasks = [old], Expected = None(ExpectedRenewalCodes.SeriesComplete), LastRecordedPeriod = N });
        Only(RenewalCheckCodes.OpenTasksLeft, Whole with { Tasks = [DueTask with { Seal = (RenewalTaskSeal)seal }], Rows = [Row with { Outcome = RenewalPeriodOutcome.Paid }] });

        // Must not fire: closed, not created by this application, or changed outside the system.
        Only(RenewalCheckCodes.Equal, Whole with { Tasks = [.. Whole.Tasks, .. Closed(old)] });
        Only(RenewalCheckCodes.Equal, Whole with { Tasks = [.. Whole.Tasks, old with { AppCreated = false }] });
        Only(RenewalCheckCodes.TaskChangedOutside, Whole with { Tasks = [.. Whole.Tasks, old with { Seal = RenewalTaskSeal.Mismatch }] });
    }

    [Theory(DisplayName = "A period whose own row is open is never settled, whatever later period is recorded; with no row of its own the history settles it")]
    [InlineData(RenewalPeriodOutcome.NoOutcome)]
    [InlineData(RenewalPeriodOutcome.OnHold)]
    public void OpenRow_IsNeverSettled(RenewalPeriodOutcome outcome)
    {
        var later = Whole with { Rows = [Row with { Outcome = outcome }], LastRecordedPeriod = N + 1 };
        Assert.Null(Only(RenewalCheckCodes.Equal, later).Reason);
        Assert.Equal(["due", "grace", "instruction"], Compare(later with { Tasks = [], Run = Applied }).Results.Where(r => r.Code == RenewalCheckCodes.Deleted).Select(r => r.Member));
        Only(RenewalCheckCodes.NeedsConfirming, later with { Tasks = Closed(DueTask, GraceTask) });

        // The same once another period is expected, or none.
        var ended = later with { Tasks = [], Expected = None(ExpectedRenewalCodes.SeriesComplete) };
        Assert.Equal(N, Only(RenewalCheckCodes.PeriodMoved, ended).Period);

        // Must not fire: the period has no row of its own (a block payment covers it), or its row has an outcome.
        Only(RenewalCheckCodes.NothingDue, ended with { Rows = [] });
        Assert.Equal(RenewalComparison.PeriodDecidedReason, Only(RenewalCheckCodes.Equal, later with { Tasks = [], Rows = [Row with { Outcome = RenewalPeriodOutcome.Paid }] }).Reason);
    }

    private static ExpectedRenewalResult NoSlot(string code, ExpectedRenewalStatus status = ExpectedRenewalStatus.NothingDue) => new() { Slot = null, Status = status, Code = code };

    [Fact(DisplayName = "With no slot, because no rule covers the right, the Tasks of all its slots are compared, each slot by itself; with a slot only its own")]
    public void NoSlot_ComparesAllSlots()
    {
        var other = DueTask with { Id = Id(11), Slot = OtherSlot };
        var input = Nothing with { Expected = NoSlot(ExpectedRenewalCodes.NoRule), Tasks = [DueTask, GraceTask, other], Remembered = RenewalMemory.None, LastRecordedPeriod = null };
        var left = Compare(input).Results;
        Assert.All(left, r => Assert.Equal((RenewalCheckCodes.OpenTasksLeft, N), (r.Code, r.Period)));
        Assert.Equal([[Id(1), Id(2)], [Id(11)]], left.Select(r => r.RowIds.Order().ToArray()).OrderBy(ids => ids[0]));

        // A Task with no seal is all that is said of its own slot's period, not of the other slot's.
        Assert.Equal(
            [("task_has_no_seal", Id(11)), (RenewalCheckCodes.OpenTasksLeft, Id(1))],
            Compare(input with { Tasks = [DueTask, other with { Seal = RenewalTaskSeal.HasNoSeal }] }).Results.Select(r => (r.Code, r.RowIds[0])));

        // Closed ones wait for an outcome, also when the country or the type is not known.
        Assert.Equal(
            [RenewalCheckCodes.NeedsConfirming, RenewalCheckCodes.CouldNotPlan],
            Codes(input with { Expected = NoSlot(ExpectedRenewalCodes.MissingFact, ExpectedRenewalStatus.CouldNotPlan), Tasks = Closed(DueTask) }));

        // One contradiction for one period.
        var against = Only(RenewalCheckCodes.ContradictsPayment, input with { Tasks = Closed(ContentCompletionOutcome.Waived, DueTask, other), Rows = [Row with { Outcome = RenewalPeriodOutcome.Paid }] });
        Assert.Equal([Id(1), Id(11)], against.RowIds.Order());

        // Must not fire: no Task of any slot, and a slot of its own that has none.
        Only(RenewalCheckCodes.NoRenewalRule, input with { Tasks = [] });
        Only(RenewalCheckCodes.NothingDue, input with { Expected = None(ExpectedRenewalCodes.NoRule), Tasks = [other] });
    }

    [Fact(DisplayName = "405am: a right no renewal rule covers has its own code, which is counted and is no finding; every other reason, and a slot by itself, stays nothing due")]
    public void NoRenewalRule_HasItsOwnCode()
    {
        var input = Nothing with { Remembered = RenewalMemory.None, LastRecordedPeriod = null };

        var result = Only(RenewalCheckCodes.NoRenewalRule, input with { Expected = NoSlot(ExpectedRenewalCodes.NoRule) });
        Assert.Equal(("no_renewal_rule", ExpectedRenewalCodes.NoRule, RenewalCheckNext.None), (result.Code, result.Reason, result.Next));

        // Must not fire: a slot the right's rules no longer cover, and one whose rule does not match. A rule of another slot may plan the right.
        foreach (var code in new[] { ExpectedRenewalCodes.NoRule, ExpectedRenewalCodes.RuleNotMatched })
        {
            Assert.Equal(code, Only(RenewalCheckCodes.NothingDue, input with { Expected = None(code) }).Reason);
        }

        // Before any milestone, with the country not known: no slot either, and not "no rule".
        Assert.Equal(ExpectedRenewalCodes.NotStarted, Only(RenewalCheckCodes.NothingDue, input with { Expected = NoSlot(ExpectedRenewalCodes.NotStarted) }).Reason);

        // What is left over goes first, and a closed right is closed.
        Only(RenewalCheckCodes.OpenTasksLeft, input with { Expected = NoSlot(ExpectedRenewalCodes.NoRule), Tasks = [DueTask] });
        Assert.Equal(RenewalComparison.RightClosedReason, Only(RenewalCheckCodes.NothingDue, input with { Expected = NoSlot(ExpectedRenewalCodes.NoRule), RightClosed = true }).Reason);
    }

    [Theory(DisplayName = "Two open periods of one right are said on every pass, with the open rows, earliest period first")]
    [InlineData(N - 1, false)]
    [InlineData(N + 1, false)]
    [InlineData(N + 1, true)]
    public void TwoOpenPeriods_AreShown(int otherPeriod, bool onHold)
    {
        var second = Row with { Id = Id(101), Period = otherPeriod, Outcome = onHold ? RenewalPeriodOutcome.OnHold : RenewalPeriodOutcome.NoOutcome };
        var input = Whole with { Rows = [Row, second] };
        for (var pass = 0; pass < 3; pass++)
        {
            var outcome = Compare(input);
            var found = Assert.Single(outcome.Results, r => r.Code == RenewalCheckCodes.TwoOpenPeriods);
            Assert.Equal((Math.Min(N, otherPeriod), null, RenewalCheckNext.Show), (found.Period, found.Member, found.Next));
            Assert.Equal(otherPeriod < N ? [Id(101), Id(100)] : [Id(100), Id(101)], found.RowIds);
            Assert.DoesNotContain(outcome.Results, r => r.Code == RenewalCheckCodes.Equal);
            input = input with { Remembered = outcome.Remember };
        }
    }

    [Fact(DisplayName = "Two open periods are said beside the other results, whatever is expected, and once for three open rows")]
    public void TwoOpenPeriods_BesideTheOthers()
    {
        RenewalRowState[] three = [Row, Row with { Id = Id(101), Period = N + 1 }, Row with { Id = Id(102), Period = N + 2 }];
        Assert.Equal([RenewalCheckCodes.TwoOpenPeriods, RenewalCheckCodes.TaskMissing], Codes(Whole with { Rows = three, Tasks = [DueTask, InstructionTask] }));
        Assert.Equal(3, Only(RenewalCheckCodes.TwoOpenPeriods, Whole with { Rows = three }).RowIds.Count);
        Assert.Contains(RenewalCheckCodes.TwoOpenPeriods, Codes(Nothing with { Rows = three, Expected = None(ExpectedRenewalCodes.NoRule) }));
        Assert.Contains(RenewalCheckCodes.TwoOpenPeriods, Codes(Nothing with { Rows = three, Expected = None(ExpectedRenewalCodes.MissingFact, ExpectedRenewalStatus.CouldNotPlan) }));
    }

    [Theory(DisplayName = "Two open periods of a right that is closed or whose planning is off are said on every pass, beside its open Tasks")]
    [InlineData(true)]
    [InlineData(false)]
    public void TwoOpenPeriods_NotPlanned(bool closed)
    {
        RenewalRowState other = Row with { Id = Id(101), Period = N + 1 };
        var input = NotPlanned(closed) with { Rows = [Row, other], Remembered = RememberedN };
        var first = Compare(input);
        Assert.Equal([RenewalCheckCodes.TwoOpenPeriods, RenewalCheckCodes.RightNotPlanned], first.Results.Select(r => r.Code));
        Assert.Equal([Id(100), Id(101)], first.Results[0].RowIds);

        input = input with { Remembered = first.Remember };
        Assert.Equal([RenewalCheckCodes.TwoOpenPeriods, RenewalCheckCodes.OpenTasksLeft], Codes(input));
        Only(RenewalCheckCodes.TwoOpenPeriods, input with { Tasks = [] });

        Only(RenewalCheckCodes.NothingDue, input with { Tasks = [], Rows = [Row] });
        Only(RenewalCheckCodes.NothingDue, input with { Tasks = [], Rows = [Row, other with { Trusted = false }] });
    }

    [Fact(DisplayName = "One open period is not two: an earlier period with an outcome, a row of another creator, two rows of one period, a history that cannot be read")]
    public void TwoOpenPeriods_MustNotFire()
    {
        var other = Row with { Id = Id(101), Period = N - 1 };
        foreach (var outcome in Enum.GetValues<RenewalPeriodOutcome>().Where(o => o is not (RenewalPeriodOutcome.NoOutcome or RenewalPeriodOutcome.OnHold)))
        {
            Assert.DoesNotContain(RenewalCheckCodes.TwoOpenPeriods, Codes(Whole with { Rows = [Row, other with { Outcome = outcome }] }));
        }

        RenewalComparisonInput both = Whole with { Rows = [Row, other] };
        Assert.DoesNotContain(RenewalCheckCodes.TwoOpenPeriods, Codes(Whole with { Rows = [Row, other with { Trusted = false }] }));
        Assert.DoesNotContain(RenewalCheckCodes.TwoOpenPeriods, Codes(Whole with { Rows = [Row, Row with { Id = Id(101) }] }));

        // This period is paid and the next one is not decided yet.
        Assert.DoesNotContain(RenewalCheckCodes.TwoOpenPeriods, Codes(Whole with { Rows = [Row with { Outcome = RenewalPeriodOutcome.Paid }, Row with { Id = Id(101), Period = N + 1 }] }));
        Only(RenewalCheckCodes.HistoryUnreadable, both with { UnreadableHistory = [Id(101)] });
    }

    [Fact(DisplayName = "The set of results is closed: every code says what to do, and none of them is to close a Task")]
    public void Codes_AreClosed()
    {
        var codes = typeof(RenewalCheckCodes).GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToList();
        Assert.Equal(28, codes.Count);
        Assert.Equal(codes.Order(StringComparer.Ordinal), RenewalCheckCodes.NextOf.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["None", "Show", "Start", "LookAgain", "ByRefusalCode", "CountAsFault"], Enum.GetNames<RenewalCheckNext>().AsEnumerable());
    }

    [Fact(DisplayName = "405o: another decision than today's is the state of a period whose rows agree, with a start; beside a state the period has already, and for a period whose Tasks have no seal, it is not said")]
    public void StandingDiffers()
    {
        var differs = Only(RenewalCheckCodes.StandingDiffers, Whole with { StandingDiffersAt = N });
        Assert.Equal((N, RenewalCheckNext.Start), (differs.Period!.Value, differs.Next));
        Assert.DoesNotContain(RenewalCheckCodes.StandingDiffers, Codes(Whole));

        Assert.DoesNotContain(RenewalCheckCodes.StandingDiffers, Codes(Nothing with { StandingDiffersAt = N }));
        Assert.DoesNotContain(RenewalCheckCodes.StandingDiffers, Codes(Whole with { Tasks = [.. Whole.Tasks.Select(t => t with { Seal = RenewalTaskSeal.HasNoSeal })], StandingDiffersAt = N }));
    }

    [Fact(DisplayName = "A period that could not be planned shows the reason and forgets nothing")]
    public void CouldNotPlan()
    {
        var input = Nothing with { Expected = None(ExpectedRenewalCodes.MissingFact, ExpectedRenewalStatus.CouldNotPlan, "asset.entitySize") };
        var result = Only(RenewalCheckCodes.CouldNotPlan, input);
        Assert.Equal((ExpectedRenewalCodes.MissingFact, RenewalCheckNext.Show), (result.Reason, result.Next));
        Assert.Equal(["asset.entitySize"], result.MissingFacts);
        Assert.Equal(RememberedN, Compare(input).Remember);

        // The period is not known, so no Task is called left over.
        Only(RenewalCheckCodes.CouldNotPlan, input with { Tasks = Whole.Tasks });
    }

    [Fact(DisplayName = "16: a history the source names as unavailable is the only result, with its row ids, whatever is stored; a readable empty one is not")]
    public void Result16_HistoryUnreadable()
    {
        var noHistory = None(ExpectedRenewalCodes.MissingFact, ExpectedRenewalStatus.CouldNotPlan, "asset.renewal.lastRecordedPeriod", "asset.renewal.lastPaidPeriod", "asset.entitySize");
        var input = Nothing with { Expected = noHistory, UnreadableHistory = [Id(100), Id(101)], LastRecordedPeriod = null };
        var result = Only(RenewalCheckCodes.HistoryUnreadable, input);
        Assert.Equal(RenewalCheckNext.Show, result.Next);
        Assert.Equal([Id(100), Id(101)], result.RowIds);
        Assert.Equal(noHistory.MissingFacts, result.MissingFacts);
        Assert.Equal(RememberedN, Compare(input).Remember);

        foreach (var other in new[]
        {
            input with { Tasks = [DueTask with { State = RenewalTaskState.CompletedNatively }, GraceTask with { Seal = RenewalTaskSeal.Mismatch }], Rows = [Row] },
            input with { Expected = Usual }, input with { Expected = None(ExpectedRenewalCodes.NoRule) }, input with { UnreadableHistory = [] },
        })
        {
            Only(RenewalCheckCodes.HistoryUnreadable, other);
        }

        // Must not fire: no history yet, a fact missing for another reason, and a right that is not planned at all.
        Only(RenewalCheckCodes.Start, Nothing with { LastRecordedPeriod = null, Remembered = RenewalMemory.None });
        Only(RenewalCheckCodes.CouldNotPlan, input with { UnreadableHistory = null });
        Only(RenewalCheckCodes.NothingDue, input with { Expected = None(ExpectedRenewalCodes.ScopeOff), Remembered = RenewalMemory.None });
    }

    [Fact(DisplayName = "16: the parent's history the source names as unavailable has the same result, only where the plan needs it")]
    public void Result16_ParentHistoryUnreadable()
    {
        var input = Nothing with { Expected = None(ExpectedRenewalCodes.MissingFact, ExpectedRenewalStatus.CouldNotPlan, "asset.parent.lastPaidPeriod"), UnreadableParentHistory = [Id(102)] };
        Assert.Equal([Id(102)], Only(RenewalCheckCodes.HistoryUnreadable, input).RowIds);
        Only(RenewalCheckCodes.CouldNotPlan, input with { UnreadableParentHistory = null });
        Only(RenewalCheckCodes.Equal, Whole with { UnreadableParentHistory = [Id(102)] });
    }

    // ── a period without an outcome, and an outcome the Tasks contradict ────────────────────────────────────────────

    [Theory(DisplayName = "A Task closed as not applicable, extended or waived never settles its period or hides it, with the grace Task open or not, and after the next period is expected")]
    [InlineData(ContentCompletionOutcome.NotApplicable)]
    [InlineData(ContentCompletionOutcome.Extended)]
    [InlineData(ContentCompletionOutcome.Waived)]
    public void OtherOutcomes_DoNotSettle(ContentCompletionOutcome outcome)
    {
        var closed = Whole with { Tasks = Closed(outcome, DueTask, GraceTask, InstructionTask), Run = Applied };
        Assert.Equal([outcome, outcome], Only(RenewalCheckCodes.NeedsConfirming, closed).TaskOutcomes);

        // IP's row missing or not trusted at the close and there later without an outcome: the same. Gone once that row has one.
        Only(RenewalCheckCodes.NeedsConfirming, closed with { Rows = [], Run = null });
        Assert.Equal([RenewalCheckCodes.RowIdTaken, RenewalCheckCodes.NeedsConfirming], Codes(closed with { Rows = [Row with { Trusted = false, Outcome = RenewalPeriodOutcome.Paid }] }));
        Only(RenewalCheckCodes.NeedsConfirming, closed with { Rows = [Row] });
        Only(RenewalCheckCodes.Equal, closed with { Rows = [Row with { Outcome = RenewalPeriodOutcome.NotPayable }] });
        Only(RenewalCheckCodes.NeedsConfirming, Whole with { Tasks = [GraceTask, InstructionTask, .. Closed(outcome, DueTask)] });

        // Pass after pass, once the next period is expected, until IP has an outcome for it.
        var earlier = Closed(outcome, Task("due", new LocalDate(2023, 8, 18), 7, period: 1));
        var input = Whole with { Tasks = [.. Whole.Tasks, .. earlier], LastRecordedPeriod = null, Remembered = new RenewalMemory { ExpectedPeriod = 1 } };
        for (var pass = 0; pass < 3; pass++)
        {
            var result = Compare(input);
            Assert.Equal([(RenewalCheckCodes.NeedsConfirming, (int?)1), (RenewalCheckCodes.PeriodMoved, 1)], result.Results.Select(r => (r.Code, r.Period)));
            input = input with { Remembered = result.Remember };
        }

        Only(RenewalCheckCodes.Equal, input with { LastRecordedPeriod = 1 });
    }

    [Fact(DisplayName = "A period planned again is judged by its newest attempt: earlier closed Tasks, runs and closures give nothing, an earlier open Task is a duplicate")]
    public void NewestAttempt_Decides()
    {
        var old = DueTask with { Id = Id(21) };
        var newest = new RenewalAttempt { TaskIds = [Id(1), Id(2), Id(3)], Run = Applied, CloseRefusedNoRow = false };
        var refused = new RenewalRunState { InProgress = false, RefusalCode = "ip_renewal.standing_mismatch" };
        RenewalComparisonInput With(RenewalAttempt attempt, params RenewalTaskRow[] tasks) =>
            Whole with { NewestAttempts = new Dictionary<int, RenewalAttempt> { [N] = attempt }, Tasks = tasks, Run = refused, CloseRefusedNoRow = true };

        // An earlier closed Task: nothing. Without the attempt it is what it was.
        RenewalTaskRow[] again = [DueTask, GraceTask, InstructionTask, .. Closed(ContentCompletionOutcome.NotApplicable, old)];
        Only(RenewalCheckCodes.Equal, With(newest, again));
        Only(RenewalCheckCodes.NeedsConfirming, Whole with { Tasks = again });

        // The newest one closed with no outcome in IP: that one.
        Assert.Equal([Id(1)], Only(RenewalCheckCodes.NeedsConfirming, With(newest, [.. Closed(DueTask), GraceTask, InstructionTask, .. Closed(old)])).RowIds);

        // An earlier open Task beside the newest, or before the newest has one.
        Assert.Equal([Id(1), Id(21)], Only(RenewalCheckCodes.DuplicateTask, With(newest, DueTask, GraceTask, InstructionTask, old)).RowIds);
        Assert.Equal([RenewalCheckCodes.DuplicateTask, RenewalCheckCodes.Start], Codes(With(newest with { TaskIds = [], Run = null }, old)));

        // The attempt's own run and close decide, not the earlier ones.
        Only(RenewalCheckCodes.Start, With(newest with { TaskIds = [], Run = null }, Closed(old)) with { Rows = [] });
        Only(RenewalCheckCodes.LookAgain, With(newest with { TaskIds = [], Run = new RenewalRunState { InProgress = true, LastWrittenAt = Now } }, Closed(old)));
        Only(RenewalCheckCodes.CloseRefusedNoRow, With(newest with { CloseRefusedNoRow = true }, DueTask, GraceTask, InstructionTask) with { Rows = [] });
    }

    [Theory(DisplayName = "IP says paid and the Task was closed as not applicable, extended, waived or abandoned: a contradiction, shown; nothing is started")]
    [InlineData(ContentCompletionOutcome.Abandoned)]
    [InlineData(ContentCompletionOutcome.NotApplicable)]
    [InlineData(ContentCompletionOutcome.Extended)]
    [InlineData(ContentCompletionOutcome.Waived)]
    public void PaidRow_ContradictsTheTask(ContentCompletionOutcome outcome)
    {
        var due = Task("due", new LocalDate(2023, 8, 18), 7, period: 1);
        var grace = Task("grace", new LocalDate(2024, 2, 18), 8, period: 1);
        var paid = Row with { Id = Id(101), Period = 1, Outcome = RenewalPeriodOutcome.Paid };
        RenewalComparisonInput With(params RenewalTaskRow[] tasks) => Whole with { Tasks = [.. Whole.Tasks, .. tasks], Rows = [Row, paid] };

        var result = Only(RenewalCheckCodes.ContradictsPayment, With(Closed(outcome, due)));
        Assert.Equal((1, RenewalCheckNext.Show), (result.Period, result.Next));
        Assert.Equal([Id(7)], result.RowIds);
        Assert.Equal([outcome], result.TaskOutcomes);
        Only(RenewalCheckCodes.ContradictsPayment, With(Closed(outcome, due)) with { Rows = [Row, paid with { Outcome = RenewalPeriodOutcome.PaidOtherChannel }] });
        Only(RenewalCheckCodes.ContradictsPayment, With(Closed(outcome, due)) with { Rows = [Row, paid with { Outcome = RenewalPeriodOutcome.PaidOtherChannelAtCreation }] });
        Only(RenewalCheckCodes.ContradictsPayment, Nothing with { Tasks = Closed(outcome, due), Rows = [paid], Expected = None(ExpectedRenewalCodes.SeriesComplete), LastRecordedPeriod = N });

        // Must not fire: closed as completed, the other Task completed, another outcome in IP, a row or a Task that is not trusted.
        Only(RenewalCheckCodes.Equal, With(Closed(due)));
        Only(RenewalCheckCodes.Equal, With([.. Closed(outcome, grace), .. Closed(due)]));
        Only(RenewalCheckCodes.Equal, With([.. Closed(outcome, grace), due with { State = RenewalTaskState.CompletedNatively }]));
        Only(RenewalCheckCodes.Equal, With(Closed(outcome, Task("instruction", new LocalDate(2023, 5, 18), 9, period: 1))));
        Only(RenewalCheckCodes.Equal, With(Closed(outcome, due)) with { Rows = [Row, paid with { Outcome = RenewalPeriodOutcome.NotPayable }] });
        Only(RenewalCheckCodes.NeedsConfirming, With(Closed(outcome, due)) with { Rows = [Row, paid with { Trusted = false }], LastRecordedPeriod = null });
        Only(RenewalCheckCodes.Equal, With(Closed(outcome, due with { AppCreated = false })));
    }

    [Theory(DisplayName = "A due or grace Task closed as completed while IP says abandoned, not payable, cancelled or lapsed: a contradiction, one for the period, shown; nothing is started")]
    [InlineData(RenewalPeriodOutcome.Abandoned)]
    [InlineData(RenewalPeriodOutcome.StandingAbandoned)]
    [InlineData(RenewalPeriodOutcome.NotPayable)]
    [InlineData(RenewalPeriodOutcome.Cancelled)]
    [InlineData(RenewalPeriodOutcome.Lapsed)]
    public void CompletedTask_ContradictsTheOutcome(RenewalPeriodOutcome outcome)
    {
        var decided = Row with { Outcome = outcome };
        foreach (var expected in new[] { Usual, None(ExpectedRenewalCodes.Abandoned) })
        {
            var input = Whole with { Expected = expected, Rows = [decided], Run = Applied, Remembered = RenewalMemory.None };
            foreach (var task in new[] { DueTask, GraceTask })
            {
                var result = OfThePeriod(RenewalCheckCodes.ContradictsPayment, input with { Tasks = Closed(task) });
                Assert.Equal((N, RenewalCheckNext.Show), (result.Period, result.Next));
                Assert.Equal([task.Id], result.RowIds);
                Assert.Equal([ContentCompletionOutcome.Completed], result.TaskOutcomes);
            }

            Assert.Equal(2, OfThePeriod(RenewalCheckCodes.ContradictsPayment, input with { Tasks = Closed(DueTask, GraceTask) }).RowIds.Count);

            // Must not fire: a Task closed in another way, the instruction Task, and a Task that is not trusted. An expected period that is cancelled is still shown.
            var fine = expected.Status != ExpectedRenewalStatus.Planned ? RenewalCheckCodes.NothingDue
                : outcome == RenewalPeriodOutcome.Cancelled ? RenewalCheckCodes.CouldNotPlan : RenewalCheckCodes.Equal;
            foreach (var other in new ContentCompletionOutcome?[] { ContentCompletionOutcome.Abandoned, ContentCompletionOutcome.NotApplicable, ContentCompletionOutcome.Missed, null })
            {
                Only(fine, input with { Tasks = Closed(other, DueTask, GraceTask) });
            }

            Only(fine, input with { Tasks = Closed(InstructionTask) });
            Only(fine, input with { Tasks = Closed(DueTask with { AppCreated = false }) });
        }

        // A row this application did not create decides nothing, so it contradicts nothing.
        Assert.Equal([RenewalCheckCodes.RowIdTaken, RenewalCheckCodes.NeedsConfirming], Codes(Whole with { Rows = [decided with { Trusted = false }], Tasks = Closed(DueTask, GraceTask) }));
    }

    [Theory(DisplayName = "A due or grace Task completed with no engine outcome while IP says abandoned, not payable, cancelled or lapsed: the same contradiction, because the fee may have been paid")]
    [InlineData(RenewalPeriodOutcome.Abandoned)]
    [InlineData(RenewalPeriodOutcome.StandingAbandoned)]
    [InlineData(RenewalPeriodOutcome.NotPayable)]
    [InlineData(RenewalPeriodOutcome.Cancelled)]
    [InlineData(RenewalPeriodOutcome.Lapsed)]
    public void NativeCompletion_ContradictsTheOutcome(RenewalPeriodOutcome outcome)
    {
        var native = new[] { Native(DueTask), Native(GraceTask) };
        foreach (var expected in new[] { Usual, None(ExpectedRenewalCodes.Abandoned) })
        {
            var input = Whole with { Expected = expected, Rows = [Row with { Outcome = outcome }], Run = Applied, Remembered = RenewalMemory.None };
            foreach (var task in native)
            {
                var result = OfThePeriod(RenewalCheckCodes.ContradictsPayment, input with { Tasks = [task] });
                Assert.Equal((N, RenewalCheckNext.Show), (result.Period, result.Next));
                Assert.Equal([task.Id], result.RowIds);
                Assert.Equal([null], result.TaskOutcomes);
            }

            // One result for the period, with the outcome of each Task beside its id; one closed in another way is not named.
            Assert.Equal([null, null], OfThePeriod(RenewalCheckCodes.ContradictsPayment, input with { Tasks = native }).TaskOutcomes);
            var both = OfThePeriod(RenewalCheckCodes.ContradictsPayment, input with { Tasks = [native[0], .. Closed(GraceTask)] });
            Assert.Equal([(Id(1), null), (Id(2), ContentCompletionOutcome.Completed)], both.RowIds.Zip(both.TaskOutcomes));
            Assert.Equal([Id(1)], OfThePeriod(RenewalCheckCodes.ContradictsPayment, input with { Tasks = [native[0], .. Closed(ContentCompletionOutcome.Abandoned, GraceTask)] }).RowIds);
        }
    }

    /// <summary>The one result beside the one that says the expected period is cancelled (task row 135), which only that outcome of a planned period adds.</summary>
    private static RenewalCheckResult OfThePeriod(string code, RenewalComparisonInput input)
    {
        var results = Compare(input).Results;
        var cancelled = input.Expected.Status == ExpectedRenewalStatus.Planned && input.Rows.Any(r => r is { Trusted: true, Outcome: RenewalPeriodOutcome.Cancelled });
        Assert.Equal(cancelled ? [code, RenewalCheckCodes.CouldNotPlan] : [code], results.Select(r => r.Code));
        return results[0];
    }

    [Fact(DisplayName = "A native completion explains a payment IP records, and it contradicts nothing where IP has no outcome, on the instruction Task or on a Task that is not trusted")]
    public void NativeCompletion_IsNoContradiction()
    {
        foreach (var paid in new[] { RenewalPeriodOutcome.Paid, RenewalPeriodOutcome.PaidOtherChannel, RenewalPeriodOutcome.PaidOtherChannelAtCreation })
        {
            var input = Whole with { Rows = [Row with { Outcome = paid }] };
            Only(RenewalCheckCodes.Equal, input with { Tasks = [Native(DueTask), Native(GraceTask)] });
            Only(RenewalCheckCodes.Equal, input with { Tasks = [Native(DueTask), .. Closed(ContentCompletionOutcome.NotApplicable, GraceTask)] });
        }

        Assert.Equal([RenewalCheckCodes.CompletedNatively, RenewalCheckCodes.NeedsConfirming], Codes(Whole with { Tasks = [Native(DueTask), GraceTask, InstructionTask] }));

        var abandoned = Whole with { Rows = [Row with { Outcome = RenewalPeriodOutcome.Abandoned }] };
        Only(RenewalCheckCodes.Equal, abandoned with { Tasks = [Native(InstructionTask)] });
        Only(RenewalCheckCodes.Equal, abandoned with { Tasks = [Native(DueTask with { AppCreated = false })] });
        Only(RenewalCheckCodes.TaskChangedOutside, abandoned with { Tasks = [Native(DueTask with { Seal = RenewalTaskSeal.Mismatch })] });
        Assert.Equal(
            [RenewalCheckCodes.CompletedNatively, RenewalCheckCodes.RowIdTaken, RenewalCheckCodes.NeedsConfirming],
            Codes(abandoned with { Rows = [Row with { Trusted = false, Outcome = RenewalPeriodOutcome.Abandoned }], Tasks = [Native(DueTask), Native(GraceTask with { AppCreated = false })] }));
    }

    [Fact(DisplayName = "Every result says what it is about: the period, the member, the rows, the reason and the dates")]
    public void EveryResult_SaysWhatItIsAbout()
    {
        static (string, int?, string?, string?) About(RenewalCheckResult r) => (r.Code, r.Period, r.Member, r.Reason);

        var moved = Only(RenewalCheckCodes.PeriodMoved, Nothing with { Expected = None(ExpectedRenewalCodes.SeriesComplete) });
        Assert.Equal((RenewalCheckCodes.PeriodMoved, N, null, ExpectedRenewalCodes.SeriesComplete), About(moved));
        Assert.Null(moved.ExpectedDate);
        var next = Only(RenewalCheckCodes.PeriodMoved, Whole with { Remembered = new RenewalMemory { ExpectedPeriod = 1 }, LastRecordedPeriod = null });
        Assert.Equal((RenewalCheckCodes.PeriodMoved, 1, null, ExpectedRenewalCodes.Planned), About(next));
        Assert.Equal(Due, next.ExpectedDate);

        var other = Due.PlusDays(9);
        Assert.Equal([Id(100)], Only(RenewalCheckCodes.OtherDueDate, Whole with { Rows = [Row with { DueDate = other }] }).RowIds);
        var date = Only(RenewalCheckCodes.OtherDueDate, Whole with { Tasks = [DueTask with { DueDate = other }, GraceTask, InstructionTask] });
        Assert.Equal((RenewalCheckCodes.OtherDueDate, N, "due", null), About(date));
        Assert.Equal([Id(1)], date.RowIds);

        var lookAlike = Only(RenewalCheckCodes.LookAlikeTask, Whole with { Tasks = [.. Whole.Tasks, DueTask with { Id = Id(8), AppCreated = false }] });
        Assert.Equal((RenewalCheckCodes.LookAlikeTask, N, "due", null), About(lookAlike));
        Assert.Equal([Id(8)], lookAlike.RowIds);

        Assert.Equal((RenewalCheckCodes.RowIdTaken, N, "row", null), About(Only(RenewalCheckCodes.RowIdTaken, Whole with { Rows = [Row with { Trusted = false }] })));
        Assert.Equal((RenewalCheckCodes.CloseRefusedNoRow, N, "row", null), About(Only(RenewalCheckCodes.CloseRefusedNoRow, Whole with { Rows = [], CloseRefusedNoRow = true })));
        Assert.Equal((RenewalCheckCodes.Deleted, N, "row", null), About(Only(RenewalCheckCodes.Deleted, Whole with { Rows = [], Run = Applied })));
        Assert.Equal((RenewalCheckCodes.DuplicateTask, N, "due", null), About(Only(RenewalCheckCodes.DuplicateTask, Whole with { Tasks = [.. Whole.Tasks, DueTask with { Id = Id(9) }] })));
        Assert.Equal((RenewalCheckCodes.LookAgain, N, null, null), About(Only(RenewalCheckCodes.LookAgain, Nothing with { Run = new RenewalRunState { InProgress = true } })));
        Assert.Equal((RenewalCheckCodes.RunNotApplied, N, null, "x"), About(Only(RenewalCheckCodes.RunNotApplied, Nothing with { Run = new RenewalRunState { InProgress = false, RefusalCode = "x" } })));

        var native = Compare(Whole with { Tasks = [DueTask with { State = RenewalTaskState.CompletedNatively }, GraceTask, InstructionTask] }).Results;
        Assert.All(native, r => Assert.Equal([Id(1)], r.RowIds));
        Assert.Equal([null], native[1].TaskOutcomes);
    }

    // ── not findings ────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Nothing due is not a finding: scope off, abandoned with no open Task, not started, series ended after its last term, no rule")]
    [InlineData(ExpectedRenewalCodes.ScopeOff)]
    [InlineData(ExpectedRenewalCodes.Abandoned)]
    [InlineData(ExpectedRenewalCodes.NotStarted)]
    [InlineData(ExpectedRenewalCodes.SeriesComplete)]
    [InlineData(ExpectedRenewalCodes.NoRule)]
    public void NothingDue(string code)
    {
        var result = Only(RenewalCheckCodes.NothingDue, Nothing with { Expected = None(code), Remembered = RenewalMemory.None });
        Assert.Equal((code, RenewalCheckNext.None), (result.Reason, result.Next));
    }

    [Fact(DisplayName = "Not a finding: the series ended and its last remembered term is recorded")]
    public void SeriesEnded_AfterTheLastTerm() =>
        Only(RenewalCheckCodes.NothingDue, Nothing with { Expected = None(ExpectedRenewalCodes.SeriesComplete), LastRecordedPeriod = N });

    [Fact(DisplayName = "Not a finding: monitor only (row and due Tasks, no instruction Task), on hold, and a period paid elsewhere (row only)")]
    public void OtherWaysOfWorking()
    {
        var monitored = Planned(Plan("due", Due), Plan("grace", GraceEnd));
        Only(RenewalCheckCodes.Equal, Whole with { Expected = monitored, Tasks = [DueTask, GraceTask] });
        Assert.Equal("grace", Only(TaskMissing, Whole with { Expected = monitored, Tasks = [DueTask] }).Member); // its due Tasks are still expected

        Only(RenewalCheckCodes.Equal, Whole with { Rows = [Row with { Outcome = RenewalPeriodOutcome.OnHold }] });
        Assert.Equal([TaskMissing, TaskMissing, TaskMissing], Codes(Whole with { Rows = [Row with { Outcome = RenewalPeriodOutcome.OnHold }], Tasks = [] })); // so are those on hold

        Only(RenewalCheckCodes.Equal, Whole with { Expected = Planned(), Tasks = [], Rows = [Row with { Outcome = RenewalPeriodOutcome.PaidOtherChannel }] });
    }

    [Fact(DisplayName = "Not a finding: do not renew, with either side (the closed record beside the abandoned row, or the open Tasks); with neither the period's Task is missing, and it may be of either side")]
    public void DoNotRenew_EitherSide()
    {
        var input = Whole with { Expected = DoNotRenew, Run = Applied };
        Only(RenewalCheckCodes.Equal, input with { Rows = [Row with { Outcome = RenewalPeriodOutcome.StandingAbandoned }], Tasks = Closed(Task("do-not-pay", Due, 4)) });
        Only(RenewalCheckCodes.Equal, input with { Tasks = [DueTask, GraceTask] });
        Assert.Null(Only(TaskMissing, input with { Tasks = [], Run = null }).Member);
        Only(RenewalCheckCodes.Start, input with { Tasks = [], Rows = [], Run = null });
    }

    [Theory(DisplayName = "The closed do-not-pay record beside an open row is neither the period's Task nor a closed one: the Tasks are missing, under every instruction")]
    [InlineData(RenewalPeriodOutcome.NoOutcome)]
    [InlineData(RenewalPeriodOutcome.OnHold)]
    public void RecordBesideAnOpenRow_TasksAreMissing(RenewalPeriodOutcome outcome)
    {
        var record = Closed((ContentCompletionOutcome?)null, Task("do-not-pay", Due, 4));
        var input = Whole with { Rows = [Row with { Outcome = outcome }], Tasks = record };
        foreach (var run in new[] { null, Applied with { Created = ["row", "do-not-pay"] } })
        {
            foreach (var (expected, members) in new[] { (DoNotRenew, new[] { "due", "grace" }), (Usual, ["due", "grace", "instruction"]), (Planned(Plan("due", Due), Plan("grace", GraceEnd)), ["due", "grace"]) })
            {
                var results = Compare(input with { Expected = expected, Run = run }).Results;
                Assert.All(results, r => Assert.Equal((TaskMissing, N, RenewalCheckNext.Show | RenewalCheckNext.Start), (r.Code, r.Period, r.Next)));
                Assert.Equal(members, results.Select(r => r.Member));
            }
        }

        // The same for a period that is not the expected one: the record asks for no confirming.
        Assert.DoesNotContain(RenewalCheckCodes.NeedsConfirming, Codes(input with { Expected = PlannedAs(N + 1) }));
    }

    [Fact(DisplayName = "Must-not-fire: a standing abandoned row with its record misses nothing, no row or one that is not trusted leaves the record as it was, and a due Task a person closed still needs confirming")]
    public void RecordBesideAnotherRow_IsAsBefore()
    {
        var record = Closed((ContentCompletionOutcome?)null, Task("do-not-pay", Due, 4));
        foreach (var expected in new[] { DoNotRenew, Usual })
        {
            Only(RenewalCheckCodes.Equal, Whole with { Expected = expected, Tasks = record, Rows = [Row with { Outcome = RenewalPeriodOutcome.StandingAbandoned }] });
            Only(RenewalCheckCodes.NeedsConfirming, Whole with { Expected = expected, Tasks = [.. record, .. Closed(DueTask)] });
        }

        Only(RenewalCheckCodes.Start, Whole with { Expected = DoNotRenew, Tasks = record, Rows = [] });
        Only(RenewalCheckCodes.NeedsConfirming, Whole with { Expected = Usual, Tasks = record, Rows = [] });
        Assert.Equal([RenewalCheckCodes.RowIdTaken, RenewalCheckCodes.NeedsConfirming], Codes(Whole with { Tasks = record, Rows = [Row with { Trusted = false }] }));
    }

    [Fact(DisplayName = "Not a finding: a period IP's own row decides (not payable), said with a reason")]
    public void DecidedPeriod() => Assert.Equal(
        RenewalComparison.PeriodDecidedReason,
        Only(RenewalCheckCodes.Equal, Nothing with { Rows = [Row with { Outcome = RenewalPeriodOutcome.NotPayable }] }).Reason);

    // ── once ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "A closed right, or one whose planning is off, with a remembered period is returned once; on the next call its open Tasks are")]
    public void NotPlanned_Once()
    {
        foreach (var (input, reason) in new[]
        {
            (Whole with { RightClosed = true }, RenewalComparison.RightClosedReason),
            (Whole with { Expected = None(ExpectedRenewalCodes.ScopeOff) }, ExpectedRenewalCodes.ScopeOff),
        })
        {
            var first = Compare(input);
            var result = Assert.Single(first.Results);
            Assert.Equal((RenewalCheckCodes.RightNotPlanned, N, reason, RenewalCheckNext.Show), (result.Code, result.Period, result.Reason, result.Next));
            Assert.Equal(3, result.RowIds.Count);
            Assert.Null(first.Remember.ExpectedPeriod);

            Assert.Equal(3, Only(RenewalCheckCodes.OpenTasksLeft, input with { Remembered = first.Remember }).RowIds.Count);

            // It names the open Tasks of its own slot that this application created; with no slot those of every slot.
            var foreign = DueTask with { Id = Id(12), AppCreated = false };
            var elsewhere = DueTask with { Id = Id(13), Slot = OtherSlot };
            var mixed = input with { Tasks = [DueTask, .. Closed(GraceTask), foreign, elsewhere] };
            Assert.Equal([Id(1)], Only(RenewalCheckCodes.RightNotPlanned, mixed).RowIds);
            Assert.Equal([Id(1), Id(13)], Only(RenewalCheckCodes.RightNotPlanned, mixed with { Expected = NoSlot(input.Expected.Code, input.Expected.Status) }).RowIds.Order());
        }
    }

    /// <summary>A closed right, or one whose planning is off, with nothing remembered.</summary>
    private static RenewalComparisonInput NotPlanned(bool closed) =>
        (closed ? Whole with { RightClosed = true } : Whole with { Expected = None(ExpectedRenewalCodes.ScopeOff) }) with { Remembered = RenewalMemory.None };

    [Theory(DisplayName = "A closed right, or one whose planning is off, with nothing remembered: its open Tasks are said on every pass until they are closed")]
    [InlineData(true)]
    [InlineData(false)]
    public void NotPlanned_OpenTasksLeft(bool closed)
    {
        var input = NotPlanned(closed) with { Tasks = [DueTask, GraceTask, .. Closed(InstructionTask)] };
        for (var pass = 0; pass < 3; pass++)
        {
            var outcome = Compare(input);
            var left = Assert.Single(outcome.Results);
            Assert.Equal((RenewalCheckCodes.OpenTasksLeft, N, RenewalCheckNext.Show), (left.Code, left.Period, left.Next));
            Assert.Equal([Id(1), Id(2)], left.RowIds.Order());
            Assert.Equal(RenewalMemory.None, outcome.Remember);
            input = input with { Remembered = outcome.Remember };
        }

        Only(RenewalCheckCodes.NothingDue, input with { Tasks = Closed([.. Whole.Tasks]) });

        // Whatever IP says of the period, and when the seal cannot be asked yet.
        Only(RenewalCheckCodes.OpenTasksLeft, input with { Rows = [Row with { Outcome = RenewalPeriodOutcome.Paid }] });
        Only(RenewalCheckCodes.OpenTasksLeft, input with { Rows = [], Tasks = [DueTask with { Seal = null }] });
    }

    [Theory(DisplayName = "The open Tasks of a right that is not planned are said by slot and period; with a slot only its own")]
    [InlineData(true)]
    [InlineData(false)]
    public void NotPlanned_BySlotAndPeriod(bool closed)
    {
        var input = NotPlanned(closed) with { Tasks = [DueTask, GraceTask, DueTask with { Id = Id(11), Slot = OtherSlot }, Task("grace", new LocalDate(2024, 2, 18), 7, period: 1)] };
        Assert.Equal([(1, [Id(7)]), (N, [Id(1), Id(2)])], Left(input));
        Assert.Equal([(1, [Id(7)]), (N, [Id(1), Id(2)]), (N, [Id(11)])], Left(input with { Expected = NoSlot(input.Expected.Code, input.Expected.Status) }));

        static IEnumerable<(int, Guid[])> Left(RenewalComparisonInput input) => Compare(input).Results.Select(r =>
        {
            Assert.Equal(RenewalCheckCodes.OpenTasksLeft, r.Code);
            return (r.Period!.Value, r.RowIds.Order().ToArray());
        }).OrderBy(r => r.Item1).ThenBy(r => r.Item2[0]);
    }

    [Theory(DisplayName = "An open Task with no seal of a right that is not planned is one of its open Tasks, with a remembered period and without")]
    [InlineData(true, RenewalTaskSeal.MadeBeforeSeal)]
    [InlineData(true, RenewalTaskSeal.HasNoSeal)]
    [InlineData(false, RenewalTaskSeal.MadeBeforeSeal)]
    [InlineData(false, RenewalTaskSeal.HasNoSeal)]
    public void NotPlanned_WithNoSeal(bool closed, object seal)
    {
        var input = NotPlanned(closed) with { Tasks = [DueTask with { Seal = (RenewalTaskSeal)seal }, GraceTask] };
        Assert.Equal([Id(1), Id(2)], Only(RenewalCheckCodes.RightNotPlanned, input with { Remembered = RememberedN }).RowIds.Order());
        Assert.Equal([Id(1), Id(2)], Only(RenewalCheckCodes.OpenTasksLeft, input).RowIds.Order());
    }

    [Theory(DisplayName = "A Task of a right that is not planned whose seal does not match has its own code and is not among the open Tasks")]
    [InlineData(true)]
    [InlineData(false)]
    public void NotPlanned_ChangedOutside(bool closed)
    {
        var changed = DueTask with { Seal = RenewalTaskSeal.Mismatch };
        var input = NotPlanned(closed) with { Tasks = [changed, GraceTask] };
        foreach (var (memory, code) in new[] { (RememberedN, RenewalCheckCodes.RightNotPlanned), (RenewalMemory.None, RenewalCheckCodes.OpenTasksLeft) })
        {
            var results = Compare(input with { Remembered = memory }).Results;
            Assert.Equal([(RenewalCheckCodes.TaskChangedOutside, "due", Id(1)), (code, null, Id(2))], results.Select(r => (r.Code, r.Member, Assert.Single(r.RowIds))));
        }

        // Alone it is all that is said, open or closed; one of another slot is not said.
        Only(RenewalCheckCodes.TaskChangedOutside, input with { Tasks = [changed] });
        Only(RenewalCheckCodes.TaskChangedOutside, input with { Tasks = Closed(changed) });
        Assert.Equal([Id(2)], Only(RenewalCheckCodes.OpenTasksLeft, input with { Tasks = [changed with { Slot = OtherSlot }, GraceTask] }).RowIds);
    }

    [Theory(DisplayName = "Not a finding: a right that is not planned with no open Task of its own; a closed Task, a look-alike and another slot's Task are none")]
    [InlineData(true)]
    [InlineData(false)]
    public void NotPlanned_NothingLeft(bool closed)
    {
        var input = NotPlanned(closed) with { Tasks = [] };
        var reason = closed ? RenewalComparison.RightClosedReason : ExpectedRenewalCodes.ScopeOff;
        var lookAlike = DueTask with { AppCreated = false };
        foreach (var tasks in new RenewalTaskRow[][]
        {
            [], Closed(DueTask, GraceTask), Cancelled(DueTask with { Seal = RenewalTaskSeal.HasNoSeal }), [Native(DueTask)], [DueTask with { Slot = OtherSlot }],
            [lookAlike, lookAlike with { Seal = null }, lookAlike with { Seal = RenewalTaskSeal.HasNoSeal }, lookAlike with { Seal = RenewalTaskSeal.Mismatch }],
        })
        {
            Assert.Equal((reason, RenewalCheckNext.None), (Only(RenewalCheckCodes.NothingDue, input with { Tasks = tasks }).Reason, Only(RenewalCheckCodes.NothingDue, input with { Tasks = tasks }).Next));
            Assert.Empty(Only(RenewalCheckCodes.RightNotPlanned, input with { Tasks = tasks, Remembered = RememberedN }).RowIds);
        }
    }

    [Fact(DisplayName = "A due date a person set is shown once, then accepted for that date, and shown again for another or when the expected date changes")]
    public void PersonsDate_Once()
    {
        RenewalComparisonInput Set(LocalDate date, RenewalMemory memory) =>
            Whole with { Tasks = [DueTask with { DueDate = date, DueDateSetByPerson = true }, GraceTask, InstructionTask], Remembered = memory };

        var first = Compare(Set(Due.PlusDays(-7), RememberedN));
        Assert.Equal(RenewalCheckCodes.OtherDueDate, Assert.Single(first.Results).Code);
        Only(RenewalCheckCodes.Equal, Set(Due.PlusDays(-7), first.Remember));

        // Still accepted on the pass after that, and another date is not.
        var second = Compare(Set(Due.PlusDays(-7), first.Remember));
        Only(RenewalCheckCodes.Equal, Set(Due.PlusDays(-7), second.Remember));
        Only(RenewalCheckCodes.OtherDueDate, Set(Due.PlusDays(-3), second.Remember));

        var replanned = Planned(Plan("due", Due.PlusDays(1)), Plan("grace", GraceEnd), Plan("instruction", Instruct));
        Assert.Contains(RenewalCheckCodes.OtherDueDate, Codes(Set(Due.PlusDays(-7), second.Remember) with { Expected = replanned }));

        // A date no person set is shown every time.
        var engine = Whole with { Tasks = [DueTask with { DueDate = Due.PlusDays(-7) }, GraceTask, InstructionTask] };
        Only(RenewalCheckCodes.OtherDueDate, engine with { Remembered = Compare(engine).Remember });
    }

    // ── what the evaluation and the check answer alike (task 405n) ──────────────────────────────────────────────────

    /// <summary>What the committed full release expects of a right under a rule that counts from the filing date.</summary>
    private static ExpectedRenewalResult ExpectedOf(ReleaseBundleContent content, LocalDate filing) => Assert.Single(ExpectedRenewal.For(new ProjectionContext
    {
        Facts = RenewalInputsExecutionTests.FilingFacts(filing),
        Rules = content.Rules.Where(r => r.Document.RuleKey == RenewalInputsExecutionTests.FilingRule).ToList(),
        Calendars = content.Calendars,
        Parameters = content.Parameters,
        Catalog = content.Catalog,
        Settings = new EvaluationSettings { EngineVersion = "test", Release = content.ReleaseId },
        AsOf = new LocalDate(2026, 12, 8),
        CalendarKnownAt = Instant.FromDateTimeOffset(Now),
        OpenBlocks = [],
        RecordedActions = [],
    }));

    /// <summary>A right that has exactly what <paramref name="expected"/> says, stored.</summary>
    private static RenewalComparisonInput StoredAs(ExpectedRenewalResult expected) => Whole with
    {
        Expected = expected,
        Rows = [Row with { Period = expected.Period!.Value, DueDate = expected.DueDate }],
        Tasks = expected.Tasks.Select((t, i) => Task(t.MemberKey[(t.MemberKey.IndexOf('/') + 1)..], t.DueDate, i + 1, expected.Period.Value) with { Slot = expected.Slot! }).ToList(),
        LastRecordedPeriod = null,
        Remembered = new RenewalMemory { ExpectedPeriod = expected.Period },
    };

    [Fact(DisplayName = "405n: a right under a rule of the committed full release that counts from the filing date is equal while that date stands, and shown with another due date when it changes")]
    public void AChangedFilingDate_IsShown()
    {
        var content = RenewalInputsExecutionTests.FullRelease();
        var stored = StoredAs(ExpectedOf(content, new LocalDate(2018, 3, 1)));
        Assert.Equal([RenewalCheckCodes.Equal], Codes(stored));

        var changed = Compare(stored with { Expected = ExpectedOf(content, new LocalDate(2018, 9, 1)) }).Results;

        Assert.NotEmpty(changed);
        Assert.All(changed, r => Assert.Equal(RenewalCheckCodes.OtherDueDate, r.Code));
        Assert.Contains(changed, r => r.RowIds.Contains(Row.Id));
    }

    [Fact(DisplayName = "405n: a right under a rule that reads a fact the inputs fingerprint does not count could not be planned, with the evaluation's own code, the rule and the fact; never equal")]
    public void AFactThatIsNotCounted_IsShown()
    {
        var filing = new LocalDate(2018, 3, 1);
        var stored = StoredAs(ExpectedOf(RenewalInputsExecutionTests.FullRelease(), filing));
        var expected = ExpectedOf(RenewalInputsExecutionTests.FullRelease(uncounted: true), filing);

        var result = Only(RenewalCheckCodes.CouldNotPlan, stored with { Expected = expected });

        Assert.Equal((ExecutorCodes.RenewalFactNotCounted, RenewalInputsExecutionTests.FilingRule, RenewalCheckNext.Show), (result.Reason, result.RuleKey, result.Next));
        Assert.Equal([RenewalInputsExecutionTests.UncountedFact], result.MissingFacts);
    }

    [Theory(DisplayName = "405n: a row of this application whose outcome this build does not know is the only result, with the evaluation's own code and the rows' ids; what was remembered stays; another creator's row does not count")]
    [InlineData(N, ExecutorCodes.PeriodOutcomeUnknown)]
    [InlineData(N - 1, ExecutorCodes.NeighbourOutcomeUnknown)]
    public void AnUnknownOutcome_IsShown(int period, string reason)
    {
        var unknown = Row with { Id = Id(101), Period = period, Outcome = null };
        var input = Whole with { Rows = period == N ? [unknown] : [Row, unknown] };

        var result = Only(RenewalCheckCodes.CouldNotPlan, input);

        Assert.Equal((reason, RenewalCheckNext.Show, N), (result.Reason, result.Next, result.Period));
        Assert.Equal([Id(101)], result.RowIds);
        Assert.Equal(RememberedN, Compare(input).Remember);
        Assert.DoesNotContain(RenewalCheckCodes.CouldNotPlan, Codes(Whole with { Rows = [Row, unknown with { Period = N - 1, Trusted = false }] }));
    }

    [Fact(DisplayName = "Row 135: the expected period whose own row is cancelled is shown with the evaluation's code and the row's id, on every pass alike; nothing is said of it as agreeing")]
    public void ACancelledExpectedPeriod_IsShown()
    {
        var input = Whole with { Rows = [Row with { Outcome = RenewalPeriodOutcome.Cancelled }], Tasks = [] };

        var first = Compare(input);

        var expected = new RenewalCheckResult(RenewalCheckCodes.CouldNotPlan) { Reason = ExecutorCodes.PeriodOutcomeUnknown, Period = N, RowIds = [Id(100)] };
        Assert.Equivalent(expected, Assert.Single(first.Results), strict: true);
        Assert.Equivalent(expected, Assert.Single(Compare(input with { Remembered = first.Remember }).Results), strict: true);
        Assert.Equal(N, first.Remember.ExpectedPeriod);
    }

    [Theory(DisplayName = "Row 135: a cancelled row of another period, or one this application did not create, changes nothing")]
    [InlineData(N - 1, true)]
    [InlineData(N + 1, true)]
    [InlineData(N - 1, false)]
    public void ACancelledRowOfAnotherPeriod_ChangesNothing(int period, bool trusted)
    {
        var other = Row with { Id = Id(101), Period = period, Outcome = RenewalPeriodOutcome.Cancelled, Trusted = trusted };

        Assert.Equal(Codes(Whole), Codes(Whole with { Rows = [Row, other] }));
    }

    private static readonly RenewalRowState CancelledBelow = Row with { Id = Id(101), Period = N - 1, Outcome = RenewalPeriodOutcome.Cancelled };

    private static RenewalCheckResult HeldByTheCancelled => new(RenewalCheckCodes.CouldNotPlan)
    {
        Reason = ExecutorCodes.NeighbourOutcomeUnknown,
        Period = N,
        RowIds = [Id(101)],
    };

    [Fact(DisplayName = "Row 135: a cancelled period before the expected one, with nothing settled at or after it, is said with the evaluation's code and the row, beside what else is found")]
    public void ACancelledRowBelow_WithNothingLaterSettled_IsSaid()
    {
        var alone = Compare(Whole with { Rows = [CancelledBelow, Row], LastRecordedPeriod = null });
        Assert.Equivalent(HeldByTheCancelled, Assert.Single(alone.Results), strict: true);

        var beside = Compare(Whole with { Tasks = [], Rows = [CancelledBelow], LastRecordedPeriod = null }).Results;
        Assert.Equal([RenewalCheckCodes.CouldNotPlan, RenewalCheckCodes.Start], beside.Select(r => r.Code));
        Assert.Equivalent(HeldByTheCancelled, beside[0], strict: true);
    }

    [Theory(DisplayName = "Row 135: the cancelled period holds nothing back once it, or a later period, is paid at the parent or not payable, or the reinstatements leave it behind")]
    [InlineData("paid at the parent")]
    [InlineData("covered by a not payable block")]
    [InlineData("at the skip limit")]
    public void ACancelledRowBelow_ThatIsSettledSince_ChangesNothing(string how)
    {
        var input = Whole with { Rows = [CancelledBelow, Row], LastRecordedPeriod = null };
        input = how switch
        {
            "paid at the parent" => input with { ParentLastPaidPeriod = N - 1 },
            "covered by a not payable block" => input with { Rows = [CancelledBelow, Row, Row with { Id = Id(102), Period = 0, PeriodsCovered = N, Outcome = RenewalPeriodOutcome.NotPayable }] },
            _ => input with { SkippedThroughPeriod = N - 1 },
        };

        Assert.DoesNotContain(Compare(input).Results, r => r.Reason == ExecutorCodes.NeighbourOutcomeUnknown);
    }

    [Fact(DisplayName = "Row 135: of every outcome only Cancelled holds a later period back, and of an earlier period's own outcomes only Not payable settles it")]
    public void EveryOutcome_HoldsBackOrSettles_AsItsOwn()
    {
        foreach (var outcome in Enum.GetValues<RenewalPeriodOutcome>())
        {
            bool HeldBack(params RenewalRowState[] rows) =>
                Compare(Whole with { Rows = [.. rows, Row], LastRecordedPeriod = null }).Results.Any(r => r.Reason == ExecutorCodes.NeighbourOutcomeUnknown);

            Assert.Equal((outcome, outcome == RenewalPeriodOutcome.Cancelled), (outcome, HeldBack(CancelledBelow with { Outcome = outcome })));

            var block = Row with { Id = Id(102), Period = 0, PeriodsCovered = N, Outcome = outcome };
            Assert.Equal((outcome, outcome != RenewalPeriodOutcome.NotPayable), (outcome, HeldBack(CancelledBelow, block)));
        }
    }

    [Theory(DisplayName = "Row 135: a cancelled row that covers several periods holds back until the last one it covers is settled")]
    [InlineData(1, 2, true)]
    [InlineData(1, 1, false)]
    [InlineData(2, 2, false)]
    public void ACancelledRowOverSeveralPeriods_HoldsBackThroughItsLast(int recorded, int covered, bool heldBack)
    {
        var cancelled = CancelledBelow with { PeriodsCovered = covered }; // period 1; period 2 is expected

        var said = Compare(Whole with { Rows = [cancelled, Row], LastRecordedPeriod = recorded }).Results;

        Assert.Equal(heldBack, said.Any(r => r.Reason == ExecutorCodes.NeighbourOutcomeUnknown));
    }

    // ── a reinstated right (task 405d): N is planned, and N - 1 is at the skip limit ─────────────────────────────────

    private static readonly RenewalRowState LeftBehind = Row with { Id = Id(101), Period = N - 1 };
    private static readonly RenewalTaskRow LeftBehindDue = Task("due", Due.PlusYears(-4), 11, N - 1);
    private static readonly RenewalComparisonInput Reinstated = Whole with { Rows = [LeftBehind, Row], LastRecordedPeriod = null, SkippedThroughPeriod = N - 1 };

    [Fact(DisplayName = "405d: the open row of a period at the skip limit is no second open period; without the limit it is one")]
    public void ASkippedRow_IsNotOpen()
    {
        Only(RenewalCheckCodes.Equal, Reinstated);
        Assert.Contains(RenewalCheckCodes.TwoOpenPeriods, Codes(Reinstated with { SkippedThroughPeriod = null }));
        Assert.Contains(RenewalCheckCodes.TwoOpenPeriods, Codes(Reinstated with { Rows = [LeftBehind with { PeriodsCovered = 2 }, Row] })); // it ends above the limit
        Assert.Contains(RenewalCheckCodes.TwoOpenPeriods, Codes(Reinstated with { Rows = [Row, LeftBehind with { Period = N + 1 }] })); // it is above the limit
    }

    [Theory(DisplayName = "405d: a period at or below the skip limit that was planned before is not said as moved, with a row or without one")]
    [InlineData(true)]
    [InlineData(false)]
    public void ASkippedPeriod_DidNotMove(bool withRow)
    {
        var input = Reinstated with { Rows = withRow ? [LeftBehind, Row] : [Row], Remembered = new RenewalMemory { ExpectedPeriod = N - 1 } };
        var outcome = Compare(input);
        Assert.Equal([RenewalCheckCodes.Equal], outcome.Results.Select(r => r.Code));
        Assert.Equal(N, outcome.Remember.ExpectedPeriod);
        Assert.Contains(RenewalCheckCodes.PeriodMoved, Codes(input with { SkippedThroughPeriod = null }));
    }

    [Fact(DisplayName = "405d: closed Tasks of a period at the skip limit ask nobody to confirm it; its open ones are said as left over, from a lapsed period")]
    public void ASkippedPeriodsTasks()
    {
        RenewalComparisonInput With(params RenewalTaskRow[] tasks) => Reinstated with { Tasks = [.. Whole.Tasks, .. tasks] };

        foreach (var tasks in new[] { Closed(LeftBehindDue), [Native(LeftBehindDue)] })
        {
            Only(RenewalCheckCodes.Equal, With(tasks));
            Assert.Contains(RenewalCheckCodes.NeedsConfirming, Codes(With(tasks) with { SkippedThroughPeriod = null }));
        }

        var left = Only(RenewalCheckCodes.OpenTasksLeft, With(LeftBehindDue));
        Assert.Equal((N - 1, "lapsed_period"), (left.Period, left.Reason));
        Assert.Equal([LeftBehindDue.Id], left.RowIds);
        Assert.Null(Compare(With(LeftBehindDue) with { SkippedThroughPeriod = null }).Results.Single(r => r.Code == RenewalCheckCodes.OpenTasksLeft).Reason);

        // Also for a right that is closed again.
        Assert.Equal("lapsed_period", Only(RenewalCheckCodes.OpenTasksLeft,
            With(LeftBehindDue) with { Tasks = [LeftBehindDue], RightClosed = true, Remembered = RenewalMemory.None }).Reason);
    }

    [Theory(DisplayName = "405d: an outcome and a close that contradict each other are history at the skip limit, and are said above it")]
    [InlineData(RenewalPeriodOutcome.Abandoned, ContentCompletionOutcome.Completed)]
    [InlineData(RenewalPeriodOutcome.Paid, ContentCompletionOutcome.Waived)]
    public void ASkippedPeriod_ContradictsNothing(RenewalPeriodOutcome outcome, ContentCompletionOutcome close)
    {
        var input = Reinstated with { Rows = [LeftBehind with { Outcome = outcome }, Row], Tasks = [.. Whole.Tasks, .. Closed(close, LeftBehindDue)] };
        Only(RenewalCheckCodes.Equal, input);
        Assert.Contains(RenewalCheckCodes.ContradictsPayment, Codes(input with { SkippedThroughPeriod = null }));
        Assert.Contains(RenewalCheckCodes.ContradictsPayment, Codes(input with { SkippedThroughPeriod = N - 2 }));
    }

    [Fact(DisplayName = "405d: a period at the skip limit is settled whatever is expected: nothing of it is missing, and it is not started")]
    public void ASkippedPeriod_IsSettled()
    {
        var input = Nothing with { SkippedThroughPeriod = N };
        Assert.Equal(RenewalComparison.PeriodDecidedReason, Only(RenewalCheckCodes.Equal, input).Reason);
        Assert.Equal(RenewalComparison.PeriodDecidedReason, Only(RenewalCheckCodes.Equal, input with { Rows = [Row] }).Reason);
        Only(RenewalCheckCodes.Start, input with { SkippedThroughPeriod = null });
    }

    [Fact(DisplayName = "405d: a reinstatement that is not trusted is the only result, with its reason, whatever is stored: no Task is asked about, nothing is started, and what was remembered stays")]
    public void AReinstatementThatIsNotTrusted_IsTheOnlyResult()
    {
        var expected = None(ExpectedRenewalCodes.ReinstatementNotTrusted, ExpectedRenewalStatus.CouldNotPlan);
        foreach (var input in new[] { Whole, Nothing, Whole with { Rows = [LeftBehind, Row], Tasks = Closed(DueTask) }, Nothing with { Rows = [Row with { Outcome = null }] } })
        {
            var asked = input with { Expected = expected, Remembered = RememberedN };
            var result = Only(RenewalCheckCodes.CouldNotPlan, asked);
            Assert.Equal("reinstatement_not_trusted", result.Reason);
            Assert.Equal(RememberedN, Compare(asked).Remember);
        }
    }

    [Fact(DisplayName = "405d: a reinstated right with renewal rows of a design item could not be planned, with its reason; it is not started")]
    public void AReinstatedRightWithDesignItems_CouldNotBePlanned() =>
        Assert.Equal("reinstatement_design_items",
            Only(RenewalCheckCodes.CouldNotPlan, Nothing with { Expected = None(ExpectedRenewalCodes.ReinstatementDesignItems, ExpectedRenewalStatus.CouldNotPlan) }).Reason);

    [Fact(DisplayName = "405d: a row at the skip limit whose outcome this build does not know is still not known")]
    public void ASkippedRowWithAnUnknownOutcome_StaysUnknown() =>
        Assert.Equal(ExecutorCodes.NeighbourOutcomeUnknown, Only(RenewalCheckCodes.CouldNotPlan, Reinstated with { Rows = [LeftBehind with { Outcome = null }, Row] }).Reason);
}
