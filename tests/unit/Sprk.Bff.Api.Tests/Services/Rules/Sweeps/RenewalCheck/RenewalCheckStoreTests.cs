using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Xunit;
using Column = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckColumns;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>Task 405l: what the renewal check keeps between passes, which rows it uses, and how it replaces one that is not its own.</summary>
public sealed class RenewalCheckStoreTests
{
    private const string Slot = "AU-PAT-ANNUITY";
    private const string OtherSlot = "US-TM-RENEWAL";
    private static readonly Guid Right = Guid.Parse("c0000000-0000-4000-8000-000000000001");
    private static readonly Guid OtherRight = Guid.Parse("c0000000-0000-4000-8000-000000000002");
    private static readonly Guid TaskA = Guid.Parse("d0000000-0000-4000-8000-00000000000a");
    private static readonly Guid TaskB = Guid.Parse("d0000000-0000-4000-8000-00000000000b");
    private static readonly RenewalCheckKey Key = new(Right, Slot);
    private static readonly LocalDate Due = new(2027, 8, 18);
    private static readonly DateTimeOffset Day1 = new(2026, 12, 8, 2, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Day2 = Day1.AddDays(1);
    private static readonly DateTimeOffset Day3 = Day1.AddDays(2);

    private readonly RenewalCheckWorld _world = new();

    // ── what is kept ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task APass_IsReadBack_AsTheStateTheMemoryAndTheFindings()
    {
        await RecordAsync(Day1, Memory(7), Result(RenewalCheckCodes.NeedsConfirming, 7), Result(RenewalCheckCodes.DuplicateTask, 7, "due"));

        var read = await ReadAsync();
        var slot = read.Slot(Key)!;
        Assert.Equal((7, RenewalCheckCodes.NeedsConfirming, Due), (slot.ExpectedPeriod, slot.State, slot.DueDate!.Value));
        Assert.Equal(7, read.Memory(Key).ExpectedPeriod);
        Assert.Equal(
            [(RenewalCheckCodes.DuplicateTask, "due", Day1, 1, Due), (RenewalCheckCodes.NeedsConfirming, null, Day1, 1, Due)],
            read.Findings(Key).OrderBy(f => f.Code, StringComparer.Ordinal).Select(f => (f.Code, f.Member, f.FirstSeenOn, f.PassesSeen, f.DueDate!.Value)));
    }

    [Theory]
    [InlineData("equal")]
    [InlineData("start")]
    [InlineData("look_again")]
    [InlineData("nothing_due")]
    [InlineData("no_renewal_rule")]
    public async Task AResultThatIsNoFinding_IsTheStateOfTheSlot_AndNoFinding(string code)
    {
        await RecordAsync(Day1, Memory(7), new RenewalCheckResult(code) { Reason = "outside_rule_range" });

        var read = await ReadAsync();
        Assert.Equal((code, "outside_rule_range"), (read.Slot(Key)!.State, read.Slot(Key)!.Reason));
        Assert.Empty(read.Findings(Key));
        Assert.Single(_world.Rows);
    }

    [Fact]
    public async Task ASecondPassThatFindsTheSame_CountsOnce_AndThePassesAfterItWriteNothing()
    {
        var results = new[] { Result(RenewalCheckCodes.NeedsConfirming, 7), Result(RenewalCheckCodes.Deleted, 7, "grace") };
        await RecordAsync(Day1, Memory(7), results);
        Assert.Equal(RenewalWriteOutcome.Written, (await RecordAsync(Day2, Memory(7), results)).Outcome);
        Assert.All((await ReadAsync()).Findings(Key), f => Assert.Equal((Day1, 2), (f.FirstSeenOn, f.PassesSeen)));
        var (stored, writes) = (_world.Snapshot(), _world.Writes);

        Assert.Equal(RenewalWriteOutcome.Unchanged, (await RecordAsync(Day3, Memory(7), results)).Outcome);

        Assert.Equal(writes, _world.Writes);
        Assert.Equal(stored, _world.Snapshot());
    }

    [Theory]
    [InlineData(59, 1)]
    [InlineData(60, 2)]
    public async Task TheSecondPassCounts_OnlyWhenItStartedAnHourLater(int minutes, int passes)
    {
        await RecordAsync(Day1, Memory(7), Result(RenewalCheckCodes.NeedsConfirming, 7));

        await RecordAsync(Day1.AddMinutes(minutes), Memory(7), Result(RenewalCheckCodes.NeedsConfirming, 7));

        Assert.Equal(passes, Assert.Single((await ReadAsync()).Findings(Key)).PassesSeen);
    }

    [Fact]
    public async Task AChange_WritesOnlyTheColumnThatDiffers()
    {
        await RecordAsync(Day1, Memory(7), new RenewalCheckResult(RenewalCheckCodes.Equal) { Period = 7 });

        await RecordAsync(Day2, Memory(8), new RenewalCheckResult(RenewalCheckCodes.Equal) { Period = 8 });

        var update = Assert.IsType<UpdateRequest>(Assert.Single(_world.LastTransaction));
        Assert.Equal([Column.Period], update.Target.Attributes.Keys);
        Assert.Equal(8, (await ReadAsync()).Slot(Key)!.ExpectedPeriod);
    }

    public static TheoryData<string> FindingParts => new() { "period", "through", "stored-through", "expected-through", "member", "code", "row" };

    [Theory]
    [MemberData(nameof(FindingParts))]
    public async Task AFindingThatDiffersInOnePart_IsANewFinding_AndTheOldOneIsGone(string part)
    {
        var code = part == "row" ? RenewalCheckCodes.LookAlikeTask : RenewalCheckCodes.OtherPeriodsCovered;
        var before = new RenewalCheckResult(code)
        {
            Period = 7,
            ThroughPeriod = 9,
            StoredThroughPeriod = 8,
            ExpectedThroughPeriod = 9,
            Member = "row",
            RowIds = [TaskA],
        };
        var after = part switch
        {
            "period" => before with { Period = 6 },
            "through" => before with { ThroughPeriod = 10 },
            "stored-through" => before with { StoredThroughPeriod = 7 },
            "expected-through" => before with { ExpectedThroughPeriod = 10 },
            "member" => before with { Member = "due" },
            "code" => before with { Code = RenewalCheckCodes.PeriodPassedOver },
            _ => before with { RowIds = [TaskB] },
        };
        await RecordAsync(Day1, Memory(7), before);

        await RecordAsync(Day2, Memory(7), after);

        var finding = Assert.Single((await ReadAsync()).Findings(Key));
        Assert.Equal((Day2, 1), (finding.FirstSeenOn, finding.PassesSeen));
        Assert.Equal(
            (after.Code, after.Period, after.ThroughPeriod, after.StoredThroughPeriod, after.ExpectedThroughPeriod, after.Member),
            (finding.Code, finding.Period, finding.ThroughPeriod, finding.StoredThroughPeriod, finding.ExpectedThroughPeriod, finding.Member));
    }

    [Fact]
    public async Task AChangedReasonDateOrListOfRows_IsTheSameFinding()
    {
        var first = new RenewalCheckResult(RenewalCheckCodes.NeedsConfirming) { Period = 7, Reason = "one", RowIds = [TaskA], ExpectedDate = Due };
        await RecordAsync(Day1, Memory(7), first);

        await RecordAsync(Day2, Memory(7), first with { Reason = "two", RowIds = [TaskA, TaskB], ExpectedDate = Due.PlusDays(1) });

        var finding = Assert.Single((await ReadAsync()).Findings(Key));
        Assert.Equal((Day1, 2, "two", Due.PlusDays(1)), (finding.FirstSeenOn, finding.PassesSeen, finding.Reason, finding.DueDate!.Value));
    }

    [Fact]
    public async Task AFindingThatIsGoneAndComesBack_HasANewFirstSeenDate()
    {
        await RecordAsync(Day1, Memory(7), Result(RenewalCheckCodes.NeedsConfirming, 7));
        await RecordAsync(Day2, Memory(7), new RenewalCheckResult(RenewalCheckCodes.Equal) { Period = 7 });
        Assert.Empty((await ReadAsync()).Findings(Key));

        await RecordAsync(Day3, Memory(7), Result(RenewalCheckCodes.NeedsConfirming, 7));

        var finding = Assert.Single((await ReadAsync()).Findings(Key));
        Assert.Equal((Day3, 1), (finding.FirstSeenOn, finding.PassesSeen));
    }

    [Fact]
    public async Task TheSameCodeOfTwoTasks_IsTwoFindings_AndEachGoesByItself()
    {
        RenewalCheckResult Of(Guid task) => new(RenewalCheckCodes.TaskChangedOutside) { Period = 7, Member = "due", RowIds = [task] };
        await RecordAsync(Day1, Memory(7), Of(TaskA), Of(TaskB));
        Assert.Equal([TaskA, TaskB], (await ReadAsync()).Findings(Key).Select(f => f.RowId!.Value).Order());

        await RecordAsync(Day2, Memory(7), Of(TaskB));

        var left = Assert.Single((await ReadAsync()).Findings(Key));
        Assert.Equal((TaskB, Day1), (left.RowId!.Value, left.FirstSeenOn));
    }

    [Fact]
    public async Task TheSameFindingTwiceInOnePass_IsRefused_AndNothingIsWritten()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RecordAsync(Day1, Memory(7), Result(RenewalCheckCodes.NeedsConfirming, 7), Result(RenewalCheckCodes.NeedsConfirming, 7)));

        Assert.Equal(RenewalCheckStore.SameFindingTwiceCode, refused.Message);
        Assert.Empty(_world.Rows);
    }

    [Fact]
    public async Task TheAcceptedDates_AreRemembered_UntilThePassForgetsThem()
    {
        var shown = new[] { new RenewalShownDate(TaskA, Due.PlusDays(3), Due), new RenewalShownDate(TaskB, null, Due) };
        await RecordAsync(Day1, new RenewalMemory { ExpectedPeriod = 7, ShownDates = shown }, new RenewalCheckResult(RenewalCheckCodes.Equal));
        Assert.Equal(shown.ToHashSet(), (await ReadAsync()).Memory(Key).ShownDates.ToHashSet());

        await RecordAsync(Day2, new RenewalMemory { ExpectedPeriod = 7, ShownDates = [shown[1]] }, new RenewalCheckResult(RenewalCheckCodes.Equal));

        Assert.Equal([shown[1]], (await ReadAsync()).Memory(Key).ShownDates);
    }

    [Fact]
    public async Task ARememberedDate_IsGivenOnce_AndTheRowThatNamesASlotWins()
    {
        var whole = Key with { Slot = null };
        var ofTheSlot = new RenewalShownDate(TaskA, Due.PlusDays(3), Due);
        await RecordAsync(Day1, new RenewalMemory { ExpectedPeriod = 7, ShownDates = [ofTheSlot] }, new RenewalCheckResult(RenewalCheckCodes.Equal));

        // A second row of the same Task with no slot, as two records of one right could leave it.
        var other = Record(Day1, new RenewalMemory { ShownDates = [new(TaskA, Due.PlusDays(5), Due)] }, new RenewalCheckResult(RenewalCheckCodes.Equal)) with { Key = whole };
        await _world.Store.RecordAsync([other], new RenewalCheckRows([]), _world.NotChanged, default);
        Assert.Equal(2, AcceptedDateRows().Count);

        var read = await ReadAsync();
        Assert.Equal([ofTheSlot], read.Memory(Key).ShownDates);
        Assert.Equal([ofTheSlot], read.Memory(whole).ShownDates);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADateOfTwoRecordsOfARight_IsKeptOnce_AsTheRecordOfTheTasksOwnSlotSaysIt(bool isStored)
    {
        var (before, after) = (new RenewalShownDate(TaskA, Due.PlusDays(3), Due), new RenewalShownDate(TaskA, Due.PlusDays(5), Due));
        if (isStored)
            await RecordAsync(Day1, new RenewalMemory { ExpectedPeriod = 7, ShownDates = [before] }, new RenewalCheckResult(RenewalCheckCodes.Equal));
        RenewalCheckRecord Of(string? slot, RenewalShownDate shown) =>
            Record(Day2, new RenewalMemory { ShownDates = [shown] }, new RenewalCheckResult(RenewalCheckCodes.Equal)) with { Key = Key with { Slot = slot } };
        var own = Of(Slot, after) with { RowSlots = new Dictionary<Guid, string> { [TaskA] = Slot } };

        await _world.Store.RecordAsync([Of("OTHER-SLOT", before), Of(null, before), own], await ReadAsync(), _world.NotChanged, default);

        var row = Assert.Single(AcceptedDateRows());
        Assert.Equal(Slot, row.GetAttributeValue<string>(Column.Slot));
        Assert.Equal([after], (await ReadAsync()).Memory(Key).ShownDates);
    }

    /// <summary>The accepted-date rows that hold a date: an emptied one stays and holds none.</summary>
    private IReadOnlyList<Entity> AcceptedDateRows() =>
    [
        .. _world.Rows.Where(r => r.GetAttributeValue<OptionSetValue>(Column.Kind)?.Value == (int)RenewalCheckRowKind.AcceptedDate && r.GetAttributeValue<object>(Column.DueDate) is not null),
    ];

    [Fact]
    public async Task ThePassedPeriod_KeepsTheLastDayItCanBePaid_AsItsDueDate()
    {
        await RecordAsync(Day1, Memory(7), new RenewalCheckResult(RenewalCheckCodes.PeriodPassedOver) { Period = 5, LastPayableDay = new LocalDate(2027, 1, 9) });

        Assert.Equal(new LocalDate(2027, 1, 9), Assert.Single((await ReadAsync()).Findings(Key)).DueDate);
    }

    [Fact]
    public async Task WithNoSlotExpected_ThePeriodsOfTwoSlots_AreTwoFindings_EachUnderItsOwnSlot()
    {
        var whole = new RenewalCheckKey(Right, null);
        var left = new[] { TaskA, TaskB }.Select(t => new RenewalCheckResult(RenewalCheckCodes.OpenTasksLeft) { Period = 7, RowIds = [t] }).ToArray();
        await RecordAsync(Day1, RenewalMemory.None, whole, new Dictionary<Guid, string> { [TaskA] = Slot, [TaskB] = OtherSlot }, left);
        Assert.Equal([Slot, OtherSlot], (await ReadAsync()).Findings(whole).Select(f => f.Key.Slot!).Order(StringComparer.Ordinal));

        await RecordAsync(Day2, RenewalMemory.None, whole, null, new RenewalCheckResult(RenewalCheckCodes.NothingDue));

        Assert.Empty((await ReadAsync()).Findings(whole));
    }

    [Fact]
    public async Task AFindingOfTheRightAsAWhole_IsGone_OnceItsSlotIsKnown()
    {
        await RecordAsync(Day1, RenewalMemory.None, new RenewalCheckKey(Right, null), null, new RenewalCheckResult(RenewalCheckCodes.CouldNotPlan) { Reason = "missing_fact" });

        await RecordAsync(Day2, Memory(7), new RenewalCheckResult(RenewalCheckCodes.Equal) { Period = 7 });

        Assert.Empty((await ReadAsync()).Findings(new RenewalCheckKey(Right, null)));
    }

    [Fact]
    public async Task AnotherSlotRightOrDesignItem_IsKeptApart()
    {
        await RecordAsync(Day1, Memory(7), Result(RenewalCheckCodes.NeedsConfirming, 7));
        foreach (var other in new[] { Key with { Slot = OtherSlot }, Key with { RightId = OtherRight }, Key with { DesignItemId = TaskA } })
            await RecordAsync(Day2, Memory(3), other, null, Result(RenewalCheckCodes.NeedsConfirming, 3));

        var read = await ReadAsync();
        Assert.Equal((7, 7, Day1), (read.Slot(Key)!.ExpectedPeriod, Assert.Single(read.Findings(Key)).Period, read.Findings(Key)[0].FirstSeenOn));
        Assert.Equal(3, Assert.Single(read.Findings(Key with { DesignItemId = TaskA })).Period);
    }

    [Fact]
    public async Task TheFingerprint_IsStoredWithItsPlannerNumber_AndOneThatWasNotComputedLeavesIt()
    {
        var fingerprint = new RenewalStoredFingerprint(new string('a', 32), 8);
        await RecordAsync(Record(Day1, Memory(7), new RenewalCheckResult(RenewalCheckCodes.Equal)) with { Fingerprint = fingerprint });
        Assert.Equal(fingerprint, (await ReadAsync()).Slot(Key)!.Fingerprint);

        await RecordAsync(Day2, Memory(7), new RenewalCheckResult(RenewalCheckCodes.Equal));

        Assert.Equal(fingerprint, (await ReadAsync()).Slot(Key)!.Fingerprint);
    }

    [Fact]
    public async Task WhatLaterTasksKeepOnTheRow_StaysWhenThePassWritesIt()
    {
        await RecordAsync(Day1, Memory(7), new RenewalCheckResult(RenewalCheckCodes.Equal));
        _world.Change(SlotId(), RenewalCheckWorld.App, LaterColumns());

        await RecordAsync(Day2, Memory(8), new RenewalCheckResult(RenewalCheckCodes.Equal));

        var slot = (await ReadAsync()).Slot(Key)!;
        Assert.Equal(new RenewalAcknowledgement(7, RenewalCheckWorld.Person, Day1, Due), slot.Acknowledgement);
        Assert.Equal((2, "rnwchk1:p007:x", new RenewalLastStart(RenewalCheckWorld.Person, Day1)), (slot.Attempts, slot.AttemptsOf, slot.LastStart));
    }

    [Fact]
    public async Task EveryRow_IsNamedByItsId_AndHoldsNothingButTheColumnsOfTheTable()
    {
        await RecordAsync(Day1, new RenewalMemory { ExpectedPeriod = 7, ShownDates = [new(TaskA, Due, Due)] }, Result(RenewalCheckCodes.NeedsConfirming, 7));
        await WriteRunStateAsync(FullState());

        Assert.All(_world.Rows, r =>
        {
            Assert.Equal(r.Id.ToString("D"), r[Column.Name]);
            Assert.Empty(r.Attributes.Keys.Except([.. Column.All.Keys, Column.Name, "createdby", "createdon", "modifiedby", "versionnumber"]));
        });
    }

    [Fact]
    public async Task AReasonThatIsNotACode_IsRefused_AndNothingIsWritten()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            RecordAsync(Day1, Memory(7), new RenewalCheckResult(RenewalCheckCodes.CouldNotPlan) { Reason = "the client asked for this" }));

        Assert.Empty(_world.Rows);
    }

    // ── whose row it is ─────────────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string> Strangers => new() { "created", "created-for-a-person", "changed" };

    [Theory]
    [MemberData(nameof(Strangers))]
    public async Task ARowOfSomeoneElse_IsNeverUsed_AndIsReported(string how)
    {
        await StoredByAStrangerAsync(how);

        var read = await ReadAsync();

        Assert.Null(read.Slot(Key));
        Assert.Null(read.Memory(Key).ExpectedPeriod);
        Assert.Equal(SlotId(), Assert.Single(read.NotUsed).Id);
    }

    [Theory]
    [MemberData(nameof(Strangers))]
    public async Task ARowOfSomeoneElse_IsReplacedAtTheSameId_StartsEmpty_AndKeepsWhatItHeldAsIdsAndCodes(string how)
    {
        await StoredByAStrangerAsync(how);
        var old = _world.Row(SlotId());

        var result = await RecordAsync(Day2, Memory(8), new RenewalCheckResult(RenewalCheckCodes.Start) { Period = 8 });

        Assert.Equal((RenewalWriteOutcome.Written, SlotId()), (result.Outcome, Assert.Single(result.Replaced)));
        Assert.Collection(_world.LastTransaction, r => Assert.IsType<DeleteRequest>(r), r => Assert.IsType<CreateRequest>(r));
        var slot = (await ReadAsync()).Slot(Key)!;
        Assert.Equal((8, RenewalCheckCodes.Start), (slot.ExpectedPeriod, slot.State));
        Assert.Equal(
            (null, null, 0, null),
            (slot.Acknowledgement, slot.Fingerprint, slot.Attempts, slot.LastStart));
        var row = _world.Row(SlotId());
        Assert.Equal(old.GetAttributeValue<EntityReference>("createdby").Id.ToString(), row[Column.ReplacedCreator]);
        Assert.Equal(old.GetAttributeValue<EntityReference>("modifiedby").Id.ToString(), row[Column.ReplacedModifier]);
        Assert.Equal(old.GetAttributeValue<long>("versionnumber").ToString(), row[Column.ReplacedVersion]);
        Assert.Equal(RenewalCheckCodes.Equal, row[Column.ReplacedState]);
    }

    [Fact]
    public async Task AReplacedRow_IsUsedByTheNextPass_AndIsNotReplacedAgain()
    {
        await StoredByAStrangerAsync("changed");
        await RecordAsync(Day2, Memory(8), new RenewalCheckResult(RenewalCheckCodes.Equal));

        var result = await RecordAsync(Day3, Memory(8), new RenewalCheckResult(RenewalCheckCodes.Equal));

        Assert.Equal(RenewalWriteOutcome.Unchanged, result.Outcome);
        Assert.Empty((await ReadAsync()).NotUsed);
    }

    [Fact]
    public async Task AFindingSomeoneElseChanged_IsReplaced_WithANewFirstSeenDate()
    {
        await RecordAsync(Day1, Memory(7), Result(RenewalCheckCodes.NeedsConfirming, 7));
        var id = (await ReadAsync()).Findings(Key)[0].Id;
        _world.Change(id, RenewalCheckWorld.Person, (Column.PassesSeen, 2));

        var result = await RecordAsync(Day2, Memory(7), Result(RenewalCheckCodes.NeedsConfirming, 7));

        Assert.Equal([id], result.Replaced);
        var finding = Assert.Single((await ReadAsync()).Findings(Key));
        Assert.Equal((id, Day2, 1), (finding.Id, finding.FirstSeenOn, finding.PassesSeen));
        Assert.Equal(RenewalCheckCodes.NeedsConfirming, _world.Row(id)[Column.ReplacedFinding]);
    }

    [Fact]
    public async Task AFindingThatIsGone_AndThatSomeoneElseChanged_IsReplacedByAnEmptyRow()
    {
        await RecordAsync(Day1, Memory(7), Result(RenewalCheckCodes.NeedsConfirming, 7));
        var id = (await ReadAsync()).Findings(Key)[0].Id;
        _world.Change(id, RenewalCheckWorld.Person, (Column.PassesSeen, 2));

        var result = await RecordAsync(Day2, Memory(7), new RenewalCheckResult(RenewalCheckCodes.Equal));

        Assert.Equal([id], result.Replaced);
        Assert.Empty((await ReadAsync()).Findings(Key));
    }

    [Fact]
    public async Task ARowMovedToAnotherRight_IsStillFoundAtItsId_AndReplaced()
    {
        await RecordAsync(Day1, Memory(7), new RenewalCheckResult(RenewalCheckCodes.Equal));
        _world.Change(SlotId(), RenewalCheckWorld.Person, (Column.RightId, OtherRight.ToString("D")));
        Assert.Null((await ReadAsync()).Slot(Key));

        var result = await RecordAsync(Day2, Memory(7), new RenewalCheckResult(RenewalCheckCodes.Equal));

        Assert.Equal([SlotId()], result.Replaced);
        Assert.Equal(Right.ToString("D"), _world.Row(SlotId())[Column.RightId]);
    }

    [Fact]
    public async Task ARowThatIsNotAtItsOwnId_IsReported_AndLeftAsItIs()
    {
        await RecordAsync(Day1, Memory(7), new RenewalCheckResult(RenewalCheckCodes.Equal));
        var stray = _world.Put(
            new Entity(Column.Table, Guid.NewGuid())
            {
                [Column.Kind] = new OptionSetValue((int)RenewalCheckRowKind.Finding),
                [Column.RightId] = Right.ToString("D"),
                [Column.Slot] = Slot,
                [Column.FindingCode] = RenewalCheckCodes.NeedsConfirming,
                [Column.FirstSeenOn] = Day1.UtcDateTime,
            },
            RenewalCheckWorld.Person);
        var before = _world.Snapshot();

        var read = await ReadAsync();
        var result = await RecordAsync(Day2, Memory(7), new RenewalCheckResult(RenewalCheckCodes.Equal));

        Assert.Empty(read.Findings(Key));
        Assert.Equal(stray.Id, Assert.Single(read.NotUsed).Id);
        Assert.Equal(RenewalWriteOutcome.Unchanged, result.Outcome);
        Assert.Equal(before, _world.Snapshot());
    }

    [Fact]
    public async Task WhatAPersonTypedInAReplacedRow_IsNotKept()
    {
        await RecordAsync(Day1, Memory(7), new RenewalCheckResult(RenewalCheckCodes.Equal));
        _world.Change(SlotId(), RenewalCheckWorld.Person, (Column.CheckState, "Example"), (Column.ReasonCode, "Example client"));

        await RecordAsync(Day2, Memory(7), new RenewalCheckResult(RenewalCheckCodes.Equal));

        Assert.DoesNotContain("Example", _world.Snapshot(), StringComparison.Ordinal);
        Assert.Equal(Column.NotACode, _world.Row(SlotId())[Column.ReplacedState]);
    }

    // ── faults, conflicts and the identity ──────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task AReadThatFaults_ReplacesNothing(int fromRead)
    {
        await StoredByAStrangerAsync("changed");
        var before = _world.Snapshot();
        _world.ReadFault = (Column.Table, _world.Reads + fromRead, new TimeoutException("the read timed out"));

        // The second read is the one that looks for the finding's id.
        await Assert.ThrowsAsync<TimeoutException>(() => RecordAsync(Day2, Memory(8), Result(RenewalCheckCodes.NeedsConfirming, 8)));

        Assert.Equal(before, _world.Snapshot());
    }

    [Theory]
    [InlineData("createdby")]
    [InlineData("modifiedby")]
    [InlineData("versionnumber")]
    public async Task ARowWhoseWriterOrVersionIsNotKnown_IsNotReplaced_AndNothingElseIsWritten(string missing)
    {
        await StoredByAStrangerAsync("changed");
        _world.Row(SlotId()).Attributes.Remove(missing);
        var before = _world.Snapshot();

        var result = await RecordAsync(Day2, Memory(8), Result(RenewalCheckCodes.NeedsConfirming, 8));

        Assert.Equal(RenewalWriteOutcome.WriterUnknown, result.Outcome);
        Assert.Equal(before, _world.Snapshot());
    }

    [Theory]
    [InlineData(RenewalIdentityState.Unknown)]
    [InlineData(RenewalIdentityState.Changed)]
    public async Task WithoutTheAnswerThatTheIdentityIsNotChanged_NothingIsReadOrReplaced(object state)
    {
        await StoredByAStrangerAsync("created");
        var read = await ReadAsync();
        var runState = await _world.Store.ReadRunStateAsync(_world.NotChanged, default);
        var (before, reads) = (_world.Snapshot(), _world.Reads);
        var answer = (RenewalIdentityState)state == RenewalIdentityState.Changed ? RenewalIdentityAnswer.Changed : RenewalIdentityAnswer.Unknown;

        var calls = new Func<Task>[]
        {
            () => _world.Store.ReadAsync([Right], answer, default),
            () => _world.Store.ReadRunStateAsync(answer, default),
            () => _world.Store.RecordAsync([Record(Day2, Memory(8), new RenewalCheckResult(RenewalCheckCodes.Equal))], read, answer, default),
            () => _world.Store.WriteRunStateAsync(FullState(), runState, answer, default),
        };

        foreach (var call in calls)
            Assert.Equal(RenewalIdentityAnswer.NotConfirmedCode, (await Assert.ThrowsAsync<InvalidOperationException>(call)).Message);
        Assert.Equal((before, reads), (_world.Snapshot(), _world.Reads));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARowThatChangedAfterItWasRead_IsAConflict_AndNothingIsWritten(bool replacement)
    {
        if (replacement)
            await StoredByAStrangerAsync("changed");
        else
            await RecordAsync(Day1, Memory(7), new RenewalCheckResult(RenewalCheckCodes.Equal));
        var read = await ReadAsync();
        _world.Change(SlotId(), RenewalCheckWorld.Person, (Column.Attempts, 5));
        var before = _world.Snapshot();

        // The finding is a new row of the same transaction: it is not written either.
        var result = await _world.Store.RecordAsync([Record(Day2, Memory(8), Result(RenewalCheckCodes.NeedsConfirming, 8))], read, _world.NotChanged, default);

        Assert.Equal(RenewalWriteOutcome.Conflict, result.Outcome);
        Assert.Empty(result.Replaced);
        Assert.Equal(before, _world.Snapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARowAnotherPassCreatedMeanwhile_IsAConflict_AndIsKept(bool afterTheLastRead)
    {
        var read = await ReadAsync();
        async Task Other() => await _world.Store.RecordAsync([Record(Day1, Memory(7), new RenewalCheckResult(RenewalCheckCodes.Equal))], read, _world.NotChanged, default);
        if (afterTheLastRead)
        {
            _world.BeforeTransaction = () =>
            {
                _world.BeforeTransaction = null;
                Other().GetAwaiter().GetResult();
            };
        }
        else
        {
            await Other();
        }

        var result = await _world.Store.RecordAsync([Record(Day2, Memory(8), Result(RenewalCheckCodes.NeedsConfirming, 8))], read, _world.NotChanged, default);

        Assert.Equal(RenewalWriteOutcome.Conflict, result.Outcome);
        Assert.Equal(7, (await ReadAsync()).Slot(Key)!.ExpectedPeriod);
        Assert.Single(_world.Rows);
    }

    [Fact]
    public async Task ATransactionWithNoAnswer_IsAFault_NotAConflict()
    {
        _world.WriteFault = new TimeoutException("no answer");

        var fault = await Assert.ThrowsAsync<DataverseTransactionException>(() => RecordAsync(Day1, Memory(7), new RenewalCheckResult(RenewalCheckCodes.Equal)));

        Assert.True(fault.OutcomeUnknown);
    }

    [Fact]
    public async Task OneWrite_IsAboutOneRight()
    {
        var read = await ReadAsync();
        var other = Record(Day1, Memory(7), new RenewalCheckResult(RenewalCheckCodes.Equal)) with { Key = Key with { RightId = OtherRight } };

        await Assert.ThrowsAsync<ArgumentException>(() => _world.Store.RecordAsync(
            [Record(Day1, Memory(7), new RenewalCheckResult(RenewalCheckCodes.Equal)), other], read, _world.NotChanged, default));

        Assert.Empty(_world.Rows);
    }

    [Fact]
    public async Task ACodeAboutTheRight_IsOneFindingWithNoSlot_WhicheverSlotsSayIt_AndTheFirstGivesItsReason()
    {
        RenewalCheckRecord Of(string? slot, string reason) => Record(Day1, Memory(7),
            new RenewalCheckResult(RenewalCheckCodes.CouldNotPlan) { Reason = reason }, Result(RenewalCheckCodes.DuplicateTask, 7, "due")) with
        {
            Key = Key with { Slot = slot },
            OfTheRight = new HashSet<string> { RenewalCheckCodes.CouldNotPlan },
        };

        var written = await _world.Store.RecordAsync([Of(Slot, "first"), Of("OTHER-SLOT", "second")], await ReadAsync(), _world.NotChanged, default);

        Assert.Equal(
            [(RenewalCheckCodes.CouldNotPlan, null, "first"), (RenewalCheckCodes.DuplicateTask, Slot, null), (RenewalCheckCodes.DuplicateTask, "OTHER-SLOT", null)],
            written.Findings.Select(f => (f.Row.Code, f.Row.Key.Slot, f.Row.Reason)));
        Assert.Equal(3, (await ReadAsync()).Findings(Key with { Slot = null }).Count);
    }

    [Fact]
    public async Task ARightThatCouldNotBeCheckedTwice_KeepsWhatIsKnown_AndItsFindingHasTheEarliestDate()
    {
        await RecordAsync(Day1, Memory(7), Result(RenewalCheckCodes.NeedsConfirming, 7));
        var known = (await ReadAsync()).Findings(Key).Single();

        var first = await _world.Store.RecordNotCheckedAsync(Right, "renewal_check.facts_unavailable", Day2, await ReadAsync(), _world.NotChanged, default);
        var second = await _world.Store.RecordNotCheckedAsync(Right, "renewal_check.links_pending", Day3, await ReadAsync(), _world.NotChanged, default);

        Assert.Empty(first.Findings);
        var said = Assert.Single(second.Findings).Row;
        Assert.Equal((RenewalOwnCodes.CouldNotCheck, "renewal_check.links_pending", null, Due, Day3, 1), (said.Code, said.Reason, said.Key.Slot, said.DueDate!.Value, said.FirstSeenOn, said.PassesSeen));
        var read = await ReadAsync();
        Assert.Contains(known, read.Findings(Key));
        Assert.Equal((7, RenewalCheckCodes.NeedsConfirming), (read.Slot(Key)!.ExpectedPeriod, read.Slot(Key)!.State));
    }

    [Fact]
    public async Task SinceWhenARightCouldNotBeChecked_IsSetBackByACompleteCheckOnly()
    {
        var whole = Key with { Slot = null };
        await _world.Store.RecordNotCheckedAsync(Right, "renewal_check.facts_unavailable", Day1, await ReadAsync(), _world.NotChanged, default);
        await _world.Store.RecordNotCheckedAsync(Right, "renewal_check.links_pending", Day2, await ReadAsync(), _world.NotChanged, default);
        Assert.Equal(Day1, (await ReadAsync()).Slot(whole)!.NotCheckedSince);

        await RecordAsync(Record(Day2, Memory(7), Result(RenewalCheckCodes.NeedsConfirming, 7)) with { Key = whole, NotChecked = RenewalServiceReasons.TaskNotPlaced });
        Assert.Equal(Day1, (await ReadAsync()).Slot(whole)!.NotCheckedSince);

        await RecordAsync(Record(Day2, Memory(7), Result(RenewalCheckCodes.NeedsConfirming, 7)) with { Key = whole });
        Assert.Null((await ReadAsync()).Slot(whole)!.NotCheckedSince);
        await _world.Store.RecordNotCheckedAsync(Right, "renewal_check.facts_unavailable", Day3, await ReadAsync(), _world.NotChanged, default);
        Assert.Equal(Day3, (await ReadAsync()).Slot(whole)!.NotCheckedSince);
    }

    [Fact]
    public async Task ThatOnePeriodWasNotChecked_ForAReasonThatIsNotListed_IsSaidOfTheRight()
    {
        const string other = "renewal_check.a_new_reason";
        var whole = Key with { Slot = null };
        RenewalCheckRecord Of(DateTimeOffset pass, string? reason) => Record(pass, Memory(7), Result(RenewalCheckCodes.NeedsConfirming, 7)) with { NotChecked = reason };

        await RecordAsync(Of(Day1, RenewalServiceReasons.TaskNotPlaced));
        Assert.Empty(await _world.Store.ReadNotCheckedAsync(Day1, _world.NotChanged, default));

        await RecordAsync(Of(Day2, other));
        Assert.Equal([new RenewalNotChecked(Right, null) { Reason = other, Since = Day2 }], await _world.Store.ReadNotCheckedAsync(Day2, _world.NotChanged, default));
        Assert.Equal((RenewalOwnCodes.CouldNotCheck, Day2), ((await ReadAsync()).Slot(whole)!.State, (await ReadAsync()).Slot(whole)!.NotCheckedSince));
        Assert.DoesNotContain((await ReadAsync()).Findings(whole), f => f.Code == RenewalOwnCodes.CouldNotCheck);

        await RecordAsync(Of(Day3, other));
        Assert.Equal([new RenewalNotChecked(Right, Day3) { Reason = other, Since = Day2 }], await _world.Store.ReadNotCheckedAsync(Day3, _world.NotChanged, default));
        Assert.Contains((await ReadAsync()).Findings(whole), f => f.Code == RenewalOwnCodes.CouldNotCheck && f.Reason == other);
    }

    [Fact]
    public async Task ARightsRowWithAFirstDay_IsNoFinding()
    {
        await _world.Store.RecordNotCheckedAsync(Right, "renewal_check.facts_unavailable", Day1, await ReadAsync(), _world.NotChanged, default);

        var read = await ReadAsync();

        Assert.Equal(Day1, read.Slot(Key with { Slot = null })!.NotCheckedSince);
        Assert.Empty(read.Findings(Key with { Slot = null }));
        Assert.Null(Assert.Single(await _world.Store.ReadNotCheckedAsync(Day1, _world.NotChanged, default)).FindingSince);
        Assert.Empty((await _world.Store.ReadTasksNotSeenAsync(Day2, _world.NotChanged, default)).ById);
    }

    [Fact]
    public async Task TheRightsToAskAgain_AreThoseOfThePass_AndNoneOnceTheRightWasCompared()
    {
        await _world.Store.RecordNotCheckedAsync(Right, "renewal_check.facts_unavailable", Day1, await ReadAsync(), _world.NotChanged, default);
        await _world.Store.RecordNotCheckedAsync(OtherRight, "renewal_check.facts_unavailable", Day1, await ReadAsync(), _world.NotChanged, default);
        await _world.Store.RecordNotCheckedAsync(OtherRight, "renewal_check.facts_unavailable", Day2, await ReadAsync(), _world.NotChanged, default);

        Assert.Equal([new RenewalNotChecked(Right, null) { Reason = "renewal_check.facts_unavailable", Since = Day1 }], await _world.Store.ReadNotCheckedAsync(Day1, _world.NotChanged, default));
        Assert.Equal([new RenewalNotChecked(OtherRight, Day2) { Reason = "renewal_check.facts_unavailable", Since = Day1 }], await _world.Store.ReadNotCheckedAsync(Day2, _world.NotChanged, default));

        // The same state for another reason: the right was read, and one of its Tasks could not be placed.
        await RecordAsync(Record(Day1, Memory(7), Result(RenewalCheckCodes.NeedsConfirming, 7)) with { Key = Key with { Slot = null }, NotChecked = RenewalServiceReasons.TaskNotPlaced });
        Assert.Equal(RenewalOwnCodes.CouldNotCheck, (await ReadAsync()).Slot(Key with { Slot = null })!.State);
        Assert.Empty(await _world.Store.ReadNotCheckedAsync(Day1, _world.NotChanged, default));
    }

    [Theory]
    [InlineData("could_not_check", "could_not_check", "could_not_check")]
    [InlineData("needs_confirming", "needs_confirming", "needs_confirming")]
    [InlineData("US", "not_a_code", "US")]
    [InlineData("a text", "not_a_code", "not_a_code")]
    [InlineData("", null, "not_a_code")]
    [InlineData(null, null, "not_a_code")]
    public void AValueThatIsNoCode_IsKeptAsAMark(string? stored, string? asResult, string asOffice) =>
        Assert.Equal((asResult, asOffice), (Column.CodeOrMark(stored), Column.OfficeOrMark(stored)));

    [Fact]
    public async Task ManyRows_AreReadInParts_AndOneRightWithTooManyIsAFault()
    {
        void Fill(Guid right, int rows)
        {
            for (var i = 0; i < rows; i++)
                _world.Put(new Entity(Column.Table, Guid.NewGuid()) { [Column.RightId] = right.ToString("D") }, RenewalCheckWorld.App);
        }

        Fill(Right, 2600);
        Fill(OtherRight, 2600);
        Assert.Equal(5200, (await _world.Store.ReadAsync([Right, OtherRight], _world.NotChanged, default)).ById.Count);

        Fill(Right, 2400);
        var fault = await Assert.ThrowsAsync<InvalidOperationException>(() => _world.Store.ReadAsync([Right], _world.NotChanged, default));
        Assert.Equal(RenewalCheckStore.TooManyRowsCode, fault.Message);
    }

    // ── the state of the pass ───────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheRunState_IsReadBackWhole_WithItsThreeWalksAndTheOffices()
    {
        Assert.Null((await _world.Store.ReadRunStateAsync(_world.NotChanged, default)).State);
        var state = FullState();

        await WriteRunStateAsync(state);

        var stored = (await _world.Store.ReadRunStateAsync(_world.NotChanged, default)).State!;
        Assert.Equal(state.NoRuleByOffice.OrderBy(o => o.Key), stored.NoRuleByOffice.OrderBy(o => o.Key));
        Assert.Equal(state with { NoRuleByOffice = stored.NoRuleByOffice }, stored);
        Assert.True(_world.Has(Column.RunStateId));
    }

    [Fact]
    public async Task EachWalk_HasItsOwnPositionAndItsOwnEnd()
    {
        await WriteRunStateAsync(FullState());

        await WriteRunStateAsync(FullState() with { Tasks = new RenewalWalk(TaskB, Day2) });

        var stored = (await _world.Store.ReadRunStateAsync(_world.NotChanged, default)).State!;
        Assert.Equal((new RenewalWalk(TaskB, Day2), FullState().Rights, FullState().Actions), (stored.Tasks, stored.Rights, stored.Actions));
        Assert.Equal(
            [Column.TaskPosition, Column.TaskWalkDoneOn],
            Assert.IsType<UpdateRequest>(Assert.Single(_world.LastTransaction)).Target.Attributes.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AnOfficeThatIsNoLongerCounted_IsNoLongerInTheCounts_AndTheSameStateWritesNothing()
    {
        await WriteRunStateAsync(FullState());

        await WriteRunStateAsync(FullState() with { NoRuleByOffice = new Dictionary<string, int> { ["AU"] = 4 } });
        Assert.Equal([KeyValuePair.Create("AU", 4)], (await _world.Store.ReadRunStateAsync(_world.NotChanged, default)).State!.NoRuleByOffice);

        Assert.Equal(RenewalWriteOutcome.Unchanged, (await WriteRunStateAsync(FullState() with { NoRuleByOffice = new Dictionary<string, int> { ["AU"] = 4 } })).Outcome);
    }

    [Fact]
    public async Task ARunStateRowAPersonChanged_IsNotUsed_AndIsReplacedByTheNewPass()
    {
        await WriteRunStateAsync(FullState());
        _world.Change(Column.RunStateId, RenewalCheckWorld.Person, (Column.RightPosition, OtherRight.ToString("D")));
        Assert.Null((await _world.Store.ReadRunStateAsync(_world.NotChanged, default)).State);

        var result = await WriteRunStateAsync(new RenewalPassState { PassStartedOn = Day3, Mode = RenewalCheckMode.ReportOnly });

        Assert.Equal([Column.RunStateId], result.Replaced);
        var stored = (await _world.Store.ReadRunStateAsync(_world.NotChanged, default)).State!;
        Assert.Equal((Day3, default(RenewalWalk), 0), (stored.PassStartedOn, stored.Rights, stored.Counts.Planned));
        Assert.Equal(RenewalCheckWorld.Person.ToString(), _world.Row(Column.RunStateId)[Column.ReplacedModifier]);
    }

    // ── helpers ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private static Guid SlotId() => Column.IdOf(RenewalCheckRowKind.Slot, RenewalCheckStore.KeyValues(Key));

    private static RenewalMemory Memory(int period) => new() { ExpectedPeriod = period };

    private static RenewalCheckResult Result(string code, int period, string? member = null) => new(code) { Period = period, Member = member };

    private static RenewalCheckRecord Record(DateTimeOffset pass, RenewalMemory remember, params RenewalCheckResult[] results) =>
        new(Key, new RenewalComparisonOutcome(results, remember)) { PassStartedOn = pass, Period = remember.ExpectedPeriod, DueDate = Due };

    private Task<RenewalCheckRows> ReadAsync() => _world.Store.ReadAsync([Right, OtherRight], _world.NotChanged, default);

    private Task<RenewalWriteResult> RecordAsync(DateTimeOffset pass, RenewalMemory remember, params RenewalCheckResult[] results) =>
        RecordAsync(Record(pass, remember, results));

    private Task<RenewalWriteResult> RecordAsync(
        DateTimeOffset pass, RenewalMemory remember, RenewalCheckKey key, IReadOnlyDictionary<Guid, string>? slots, params RenewalCheckResult[] results) =>
        RecordAsync(Record(pass, remember, results) with { Key = key, RowSlots = slots ?? new Dictionary<Guid, string>() });

    private async Task<RenewalWriteResult> RecordAsync(RenewalCheckRecord record) =>
        await _world.Store.RecordAsync([record], await ReadAsync(), _world.NotChanged, default);

    private async Task<RenewalWriteResult> WriteRunStateAsync(RenewalPassState state) =>
        await _world.Store.WriteRunStateAsync(state, await _world.Store.ReadRunStateAsync(_world.NotChanged, default), _world.NotChanged, default);

    private static (string, object?)[] LaterColumns() =>
    [
        (Column.AckPeriod, 7), (Column.AckBy, RenewalCheckWorld.Person.ToString("D")), (Column.AckOn, Day1.UtcDateTime), (Column.AckGraceDate, Due.ToDateTimeUnspecified()),
        (Column.Attempts, 2), (Column.AttemptsOf, "rnwchk1:p007:x"), (Column.LastAttemptOn, Day1.UtcDateTime), (Column.LastRunId, RenewalCheckWorld.Person.ToString("D")),
    ];

    /// <summary>The slot's row, complete, in the three ways that make it someone else's.</summary>
    private async Task StoredByAStrangerAsync(string how)
    {
        await RecordAsync(Record(Day1, Memory(7), new RenewalCheckResult(RenewalCheckCodes.Equal)) with { Fingerprint = new RenewalStoredFingerprint(new string('a', 32), 8) });
        _world.Change(SlotId(), RenewalCheckWorld.App, LaterColumns());
        if (how == "changed")
            _world.Change(SlotId(), RenewalCheckWorld.Person);
        else
            _world.Put(_world.Row(SlotId()), how == "created" ? RenewalCheckWorld.Person : RenewalCheckWorld.App, how == "created" ? null : RenewalCheckWorld.Person);
    }

    private static RenewalPassState FullState() => new()
    {
        PassStartedOn = Day1,
        PassEndedOn = Day1.AddHours(2),
        FirstTryOn = Day1.AddHours(-3),
        Rights = new RenewalWalk(Right, Day1.AddHours(1)),
        Tasks = new RenewalWalk(TaskA, null),
        Actions = new RenewalWalk(null, Day1.AddMinutes(30)),
        Counts = new RenewalPassCounts
        {
            Planned = 1,
            Equal = 2,
            ToStart = 3,
            ToShow = 4,
            CouldNotPlan = 5,
            CouldNotCheck = 6,
            NoRule = 7,
            RowsIgnored = 8,
            RowsReplaced = 9,
            CompletedNatively = 10,
            Acknowledged = 11,
            SealMismatch = 12,
            MadeBeforeSeal = 13,
            HasNoSeal = 14,
            MissingSealDueSoon = 15,
            MissingSealNoPeriod = 16,
            FindingTasksUnassigned = 17,
        },
        SealChecked = true,
        MissingSealAlertRaised = true,
        MissingSealEarliestDue = Due,
        OldestUncheckedRight = OtherRight,
        Mode = RenewalCheckMode.Raise,
        ReleaseId = "docketing/us/2027.Q1.1",
        NoRuleByOffice = new Dictionary<string, int> { ["AU"] = 4, ["CA"] = 3 },
    };
}
