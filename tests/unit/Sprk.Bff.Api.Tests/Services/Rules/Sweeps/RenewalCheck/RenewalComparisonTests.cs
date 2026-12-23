using NodaTime;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// Task 405k: the renewal check's comparison of the expected period with the stored rows, Tasks and run. Each result of the closed set is
/// produced here, and each state that is not a finding is shown to give none.
/// </summary>
public sealed class RenewalComparisonTests
{
    private const string SlotKey = "US-PAT-MAINT-FEE";
    private const int N = 2;
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 6, 0, 0, TimeSpan.Zero);
    private static readonly LocalDate Due = new(2027, 8, 18);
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

    private static readonly ExpectedRenewalResult Usual =
        Planned(Plan("due", Due), Plan("grace", GraceEnd), Plan("instruction", Instruct));

    private static readonly ExpectedRenewalResult DoNotRenew = Planned(
        Plan("do-not-pay", Due, PlanAlternative.DoNotPayRecord), Plan("due", Due, PlanAlternative.OpenTasks), Plan("grace", GraceEnd, PlanAlternative.OpenTasks));

    private static ExpectedRenewalResult None(string code, ExpectedRenewalStatus status = ExpectedRenewalStatus.NothingDue, params string[] missing) =>
        new() { Slot = SlotKey, Status = status, Code = code, MissingFacts = missing };

    // ── what is stored ──────────────────────────────────────────────────────────────────────────────────────────────

    private static Guid Id(int n) => new(n, 0, 0, new byte[8]);

    private static RenewalTaskRow Task(string member, LocalDate? due, int id, int period = N) => new()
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

    private static readonly RenewalTaskRow DueTask = Task("due", Due, 1);
    private static readonly RenewalTaskRow GraceTask = Task("grace", GraceEnd, 2);
    private static readonly RenewalTaskRow InstructionTask = Task("instruction", Instruct, 3);
    private static readonly RenewalRowState Row = new() { Id = Id(100), Period = N, Trusted = true, Outcome = RenewalPeriodOutcome.NoOutcome, DueDate = Due };

    /// <summary>The usual period, wholly there and agreeing.</summary>
    private static readonly RenewalComparisonInput Whole = new()
    {
        Expected = Usual,
        RightClosed = false,
        Tasks = [DueTask, GraceTask, InstructionTask],
        Rows = [Row],
        LastRecordedPeriod = 1,
        UnreadableHistory = null,
        UnreadableParentHistory = null,
        Run = null,
        CloseRefusedNoRow = false,
        NewestAttempts = new Dictionary<int, RenewalAttempt>(),
        Remembered = RememberedN,
    };

    private static readonly RenewalComparisonInput Nothing = Whole with { Tasks = [], Rows = [] };

    private static readonly RenewalRunState Applied = new() { InProgress = false, Created = ["row", "due", "grace", "instruction"] };

    private static RenewalComparisonOutcome Compare(RenewalComparisonInput input) => RenewalComparison.Compare(input, Now);

    private static RenewalCheckResult Only(string code, RenewalComparisonInput input)
    {
        var result = Assert.Single(Compare(input).Results);
        Assert.Equal(code, result.Code);
        return result;
    }

    private static IEnumerable<string> Codes(RenewalComparisonInput input) => Compare(input).Results.Select(r => r.Code);

    private static RenewalTaskRow[] Closed(params RenewalTaskRow[] tasks) => Closed(ContentCompletionOutcome.Completed, tasks);

    private static RenewalTaskRow[] Cancelled(params RenewalTaskRow[] tasks) => Closed((ContentCompletionOutcome?)null, tasks);

    private static RenewalTaskRow[] Closed(ContentCompletionOutcome? outcome, params RenewalTaskRow[] tasks) =>
        tasks.Select(t => t with { State = RenewalTaskState.Closed, Outcome = outcome }).ToArray();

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

        // Another slot's Tasks and rows of other periods are not this period's.
        Only(RenewalCheckCodes.Start, Nothing with { Tasks = [DueTask with { Slot = "US-TM-RENEWAL" }] });
    }

    [Fact(DisplayName = "2: no row, no Task and no run is a start; so is a first fee of a right that never had an Action, and a period with one part missing")]
    public void Result2_Start()
    {
        Assert.Equal((N, RenewalCheckNext.Start), (Only(RenewalCheckCodes.Start, Nothing).Period, Only(RenewalCheckCodes.Start, Nothing).Next));
        Only(RenewalCheckCodes.Start, Nothing with { LastRecordedPeriod = null, Remembered = RenewalMemory.None });
        Only(RenewalCheckCodes.Start, Whole with { Rows = [] });
        Only(RenewalCheckCodes.Start, Whole with { Tasks = [DueTask, InstructionTask] });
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

        // Must not fire: a closed instruction Task, a due Task that was cancelled with the grace Task still open, and a period IP has an outcome for.
        Only(RenewalCheckCodes.Equal, Whole with { Tasks = [DueTask, GraceTask, .. Closed(InstructionTask)] });
        Only(RenewalCheckCodes.Equal, Whole with { Tasks = [GraceTask, InstructionTask, .. Cancelled(DueTask)] });
        Only(RenewalCheckCodes.Equal, Whole with { Tasks = Closed(DueTask, GraceTask), Rows = [Row with { Outcome = RenewalPeriodOutcome.NotPayable }] });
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

    [Fact(DisplayName = "6: a closed do-not-pay record needs confirming once the client no longer says not to renew")]
    public void Result6_WithdrawnInstruction() =>
        Only(RenewalCheckCodes.NeedsConfirming, Whole with { Tasks = Closed(Task("do-not-pay", Due, 4)), Run = Applied with { Created = ["row", "do-not-pay"] } });

    [Fact(DisplayName = "7: a close refused because IP has no row is shown and started")]
    public void Result7_CloseRefused()
    {
        Assert.Equal(RenewalCheckNext.Show | RenewalCheckNext.Start, Only(RenewalCheckCodes.CloseRefusedNoRow, Whole with { Rows = [], CloseRefusedNoRow = true }).Next);
        Only(RenewalCheckCodes.Equal, Whole with { CloseRefusedNoRow = true }); // the row is there now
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
            Only(RenewalCheckCodes.PeriodMoved, Whole with { Remembered = before, LastRecordedPeriod = null, Rows = [Row, row] });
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
        Assert.Equal(N, Compare(Whole with { Remembered = new RenewalMemory { ExpectedPeriod = 3 } }).Remember.ExpectedPeriod);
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
        Only(RenewalCheckCodes.OpenTasksLeft, Whole with { Rows = [Row with { Outcome = RenewalPeriodOutcome.Cancelled }] });

        // An ordinary plan creates its Tasks although IP already shows the period paid: every open one is named.
        var paid = Only(RenewalCheckCodes.OpenTasksLeft, Whole with { Rows = [Row with { Outcome = RenewalPeriodOutcome.Paid }] });
        Assert.Equal(Whole.Tasks.Select(t => t.Id).Order(), paid.RowIds.Order());

        // Must not fire: they are closed.
        Only(RenewalCheckCodes.NothingDue, abandoned with { Tasks = Closed([.. Whole.Tasks]) });
    }

    [Fact(DisplayName = "The set of results is closed: every code says what to do, and none of them is to close a Task")]
    public void Codes_AreClosed()
    {
        var codes = typeof(RenewalCheckCodes).GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToList();
        Assert.Equal(22, codes.Count);
        Assert.Equal(codes.Order(StringComparer.Ordinal), RenewalCheckCodes.NextOf.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["None", "Show", "Start", "LookAgain", "ByRefusalCode", "CountAsFault"], Enum.GetNames<RenewalCheckNext>().AsEnumerable());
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

    [Theory(DisplayName = "IP says paid and the Task was closed as not applicable, extended or waived: a contradiction, shown; nothing is started")]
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
        Only(RenewalCheckCodes.ContradictsPayment, Nothing with { Tasks = Closed(outcome, due), Rows = [paid], Expected = None(ExpectedRenewalCodes.SeriesComplete), LastRecordedPeriod = N });

        // Must not fire: closed as completed, the other Task completed, another outcome in IP, a row or a Task that is not trusted.
        Only(RenewalCheckCodes.Equal, With(Closed(due)));
        Only(RenewalCheckCodes.Equal, With([.. Closed(outcome, grace), .. Closed(due)]));
        Only(RenewalCheckCodes.Equal, With(Closed(outcome, due)) with { Rows = [Row, paid with { Outcome = RenewalPeriodOutcome.NotPayable }] });
        Only(RenewalCheckCodes.NeedsConfirming, With(Closed(outcome, due)) with { Rows = [Row, paid with { Trusted = false }], LastRecordedPeriod = null });
        Only(RenewalCheckCodes.Equal, With(Closed(outcome, due with { AppCreated = false })));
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
        Only(RenewalCheckCodes.Start, Whole with { Expected = monitored, Tasks = [DueTask] }); // its due Tasks are still expected

        Only(RenewalCheckCodes.Equal, Whole with { Rows = [Row with { Outcome = RenewalPeriodOutcome.OnHold }] });
        Only(RenewalCheckCodes.Start, Whole with { Rows = [Row with { Outcome = RenewalPeriodOutcome.OnHold }], Tasks = [] }); // so are those on hold

        Only(RenewalCheckCodes.Equal, Whole with { Expected = Planned(), Tasks = [], Rows = [Row with { Outcome = RenewalPeriodOutcome.PaidOtherChannel }] });
    }

    [Fact(DisplayName = "Not a finding: do not renew, with either side (the closed record, or the open Tasks); neither side is a start")]
    public void DoNotRenew_EitherSide()
    {
        var input = Whole with { Expected = DoNotRenew, Run = Applied };
        Only(RenewalCheckCodes.Equal, input with { Tasks = Closed(Task("do-not-pay", Due, 4)) });
        Only(RenewalCheckCodes.Equal, input with { Tasks = [DueTask, GraceTask] });
        Only(RenewalCheckCodes.Start, input with { Tasks = [], Run = null });
    }

    [Fact(DisplayName = "Not a finding: a period IP's own row decides (not payable), said with a reason")]
    public void DecidedPeriod() => Assert.Equal(
        RenewalComparison.PeriodDecidedReason,
        Only(RenewalCheckCodes.Equal, Nothing with { Rows = [Row with { Outcome = RenewalPeriodOutcome.NotPayable }] }).Reason);

    // ── once ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "A closed right, or one whose planning is off, with a remembered period is returned once and not on the next call; with nothing remembered never")]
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

            Assert.Equal(reason, Only(RenewalCheckCodes.NothingDue, input with { Remembered = first.Remember }).Reason);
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
}
