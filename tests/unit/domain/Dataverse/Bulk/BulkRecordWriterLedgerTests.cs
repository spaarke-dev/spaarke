using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Xunit;
using FakeDataverse = Sprk.Bff.Api.Tests.Domain.Dataverse.Bulk.BulkRecordWriterTests.FakeDataverse;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Bulk;

/// <summary>
/// What <see cref="BulkRecordWriter"/> keeps in its ledger and concludes from it (data-onboarding task 037): the records a batch created, the
/// release of the checks a chunk was judged by, the round, and the totals.
/// </summary>
/// <remarks>The Dataverse side is <see cref="FakeDataverse"/>: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class BulkRecordWriterLedgerTests
{
    private const string Matter = "sprk_matter";
    private const string Flag = "sprk_dontmonitor";
    private const string Kind = "sprk_kind";
    private const string Firm = "sprk_billingfirm";

    private static readonly Guid Batch = Guid.Parse("0b000000-0000-0000-0000-000000000014"); // the batch of FakeDataverse

    // ── Created records ──────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Every way a create is confirmed: by the bulk message, row by row, and by a read after an answer that was lost.</summary>
    [Theory]
    [InlineData("bulk")]
    [InlineData("row by row")]
    [InlineData("answer lost")]
    [InlineData("duplicate key")]
    public async Task EachCreatedRecord_IsNamedInTheLedger_BeforeItsChunkIsRecorded(string way)
    {
        var fake = Dataverse(new FakeDataverse
        {
            EntityName = Matter,
            BulkUnsupported = way == "row by row",
            UnknownOutcomeAfterApplyOnCall = way == "answer lost" ? 1 : null,
            DuplicateKeyAfterApplyOnCall = way == "duplicate key" ? 1 : null,
        });
        var ledger = new WatchedLedger();

        var result = await WriteAsync(fake, Stamping(Closed("C-1"), Open("O-1")), ledger);

        result.CreatedCount.Should().Be(2);
        (await ledger.ReadCreatedAsync(Batch, Matter)).Should().BeEquivalentTo(new[]
        {
            new BulkWriteCreatedRecord("C-1", fake.IdOf("C-1"), true), new BulkWriteCreatedRecord("O-1", fake.IdOf("O-1"), false),
        });
        ledger.Order.Should().Equal("created 2", "chunk c000000");
        (result.BatchCreatedCount, result.DontMonitorStampedCount).Should().Be((2, 1));
    }

    /// <summary>The run stops between the create and its record. The next one finds the record by its key and this batch's id, names it, and
    /// creates nothing. Where the table takes the origin stamp, the record must hold that too.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStopAfterTheCreate_AndBeforeItsRecord_IsMadeGoodByTheNextRun(bool tableTakesTheOrigin)
    {
        var fake = Dataverse();
        if (!tableTakesTheOrigin)
            fake.Columns.Remove(LandingColumns.Source);
        var ledger = new WatchedLedger { FailCreated = 1 };
        await Stops(() => WriteAsync(fake, Stamping(Closed("C-1"), Open("O-1")), ledger));
        (await ledger.ReadCreatedAsync(Batch, Matter)).Should().BeEmpty();
        fake.Calls.Clear();
        var registry = new Accepting();

        var next = await WriteAsync(fake, Stamping(Closed("C-1"), Open("O-1")), ledger, registry);

        fake.Calls.Should().BeEmpty();
        (await ledger.ReadCreatedAsync(Batch, Matter)).Should().BeEquivalentTo(new[]
        {
            new BulkWriteCreatedRecord("C-1", fake.IdOf("C-1"), true), new BulkWriteCreatedRecord("O-1", fake.IdOf("O-1"), false),
        });
        next.Rows.Select(r => (r.Status, r.Code)).Should().Equal(
            (BulkWriteRowStatus.Created, null), (BulkWriteRowStatus.Skipped, BulkWriteCodes.NothingToWrite));
        (next.BatchCreatedCount, next.DontMonitorStampedCount).Should().Be((2, 1));
        registry.Rows.Should().ContainSingle().Which.CreatedByBatchId.Should().Be(Batch);
    }

    /// <summary>The run stops between the created records and the chunk's entry: no row is created, or reported as created, a second time.</summary>
    [Fact]
    public async Task AStopAfterTheRecord_AndBeforeTheChunk_ReportsNoCreateTwice()
    {
        var fake = Dataverse();
        var ledger = new WatchedLedger { FailChunks = 1 };
        await Stops(() => WriteAsync(fake, Stamping(Closed("C-1"), Open("O-1")), ledger));
        fake.Calls.Clear();

        var next = await WriteAsync(fake, Stamping(Closed("C-1"), Open("O-1")), ledger);

        fake.Calls.Should().BeEmpty();
        next.Rows.Should().OnlyContain(r => r.Status == BulkWriteRowStatus.Skipped && r.Code == BulkWriteCodes.NothingToWrite);
        next.Rows.Select(r => r.IsDontMonitorStamped).Should().Equal(true, false);
        (next.CreatedCount, next.BatchCreatedCount, next.DontMonitorStampedCount).Should().Be((0, 2, 1));
        ledger.Order.Should().Equal("created 2", "chunk c000000");
        (await ledger.ReadAsync(Batch, Matter)).Single().Should().Match<BulkWriteLedgerEntry>(e => e.Created == 0 && e.DontMonitorStamped == 1);
    }

    [Fact]
    public async Task TwoChunksInParallel_NameEachTheirOwnRecords_AlsoWhenTheOtherOneFails()
    {
        var fake = Dataverse(new FakeDataverse { EntityName = Matter, Gated = true, FaultOnKey = "C-1" });
        fake.Hint = 2;
        var ledger = new WatchedLedger();
        var write = WriteAsync(fake, Chunked([.. Many("A", 0, 100), .. Many("B", 0, 100), Closed("C-1")]), ledger);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        (await fake.NextArrival(timeout.Token)).Release.SetResult(); // the first answer brings the hint
        var both = await fake.NextArrivals(2, timeout.Token);
        both.Max(a => a.InFlightAtStart).Should().Be(2, "both chunks are on their way");

        both.Single(a => a.Keys.Contains("C-1")).Release.SetResult();
        while (!both.Single(a => a.Keys.Contains("B-000")).Token.IsCancellationRequested)
            await Task.Yield();
        both.Single(a => a.Keys.Contains("B-000")).Release.SetResult();

        await Stops(() => write);
        var named = await ledger.ReadCreatedAsync(Batch, Matter);
        named.Should().HaveCount(200).And.OnlyContain(r => r.RecordId == fake.IdOf(r.SourceId));
        ledger.Order.Order().Should().Equal("chunk c000000", "chunk c000001", "created 100", "created 100");
    }

    public static TheoryData<string> Strangers => new()
    {
        "another batch", "no batch", "another source", "another origin", "no origin", "the origin is masked", "two records",
    };

    /// <summary>Only this batch's own create is named. A record that another load, a person or a match left there never is.</summary>
    [Theory]
    [MemberData(nameof(Strangers))]
    public async Task ARecordThisBatchDidNotCreate_IsNeverNamed(string stranger)
    {
        var fake = Dataverse();
        if (stranger is "another batch" or "no batch")
            fake.Existing("A", stranger == "no batch" ? null : Guid.NewGuid());
        else if (stranger == "two records")
            fake.DuplicateStored("A");
        else
            fake.Existing("A", new Dictionary<string, object?>
            {
                [LandingColumns.Source] = stranger == "no origin" ? null : new OptionSetValue(stranger == "another origin" ? 0 : LandingColumns.SourceMigrationValue),
            });
        if (stranger == "another source")
            fake.StoredSystem["A"] = "another-system";
        if (stranger == "the origin is masked")
        {
            fake.Masked.Add(LandingColumns.Source);
            fake.Columns[LandingColumns.Source] = fake.Columns[LandingColumns.Source] with { IsSecured = true };
        }

        foreach (var request in new[] { Plain(Open("A")), Stamping(Closed("A")) })
        {
            var ledger = new WatchedLedger();

            var result = await WriteAsync(fake, request, ledger);

            result.Rows.Single().Status.Should().Be(BulkWriteRowStatus.Rejected);
            (await ledger.ReadCreatedAsync(Batch, Matter)).Should().BeEmpty();
            (result.BatchCreatedCount, result.DontMonitorStampedCount).Should().Be((0, 0));
        }
    }

    /// <summary>A row that takes the stamp, and a column that was not read: whether the record carries the stamp is not known, so it is not
    /// named as one without it.</summary>
    [Fact]
    public async Task AStampThatCannotBeRead_IsNotRecordedAsMissing()
    {
        var fake = Dataverse(new FakeDataverse { EntityName = Matter, UnknownOutcomeAfterApplyOnCall = 1 });
        fake.Masked.Add(Flag);
        fake.Columns[Flag] = fake.Columns[Flag] with { IsSecured = true };
        var ledger = new WatchedLedger();

        (await WriteAsync(fake, Stamping(Closed("C-1")), ledger)).Rows.Single().Code.Should().Be(BulkWriteCodes.DontMonitorStoredStateDiffers);
        (await ledger.ReadCreatedAsync(Batch, Matter)).Should().BeEmpty();

        fake.Masked.Clear();
        fake.Columns[Flag] = fake.Columns[Flag] with { IsSecured = false };
        (await WriteAsync(fake, Stamping(Closed("C-1")), ledger)).DontMonitorStampedCount.Should().Be(1);
    }

    /// <summary>A create without the record's id cannot be named, so it is an unknown outcome until a read finds the record.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACreateConfirmedWithoutAnId_IsSettledByARead(bool rowByRow)
    {
        var fake = Dataverse(new FakeDataverse { EntityName = Matter, BulkUnsupported = rowByRow, AnswersWithoutIds = true });
        var ledger = new WatchedLedger();

        var first = await WriteAsync(fake, Plain(Open("A")), ledger);
        var next = await WriteAsync(fake, Plain(Open("A")), ledger);

        first.Rows.Single().Code.Should().Be(rowByRow ? null : BulkFaultCodes.OutcomeUnknown);
        next.FailedCount.Should().Be(0);
        fake.WriteCounts["A"].Should().Be(1);
        (await ledger.ReadCreatedAsync(Batch, Matter)).Should().ContainSingle().Which.RecordId.Should().Be(fake.IdOf("A"));
    }

    // ── Created, and gone ────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public async Task ACreatedRecordThatIsGone_IsListedOnEveryRun_NeverCreatedAgain_AndLoadedOnceItIsBack(int level, int round)
    {
        var fake = Dataverse();
        var ledger = new WatchedLedger();
        await WriteAsync(fake, Stamping(Closed("C-1"), Open("O-1")), ledger);
        var gone = fake.IdOf("C-1");
        fake.DeleteByUser("C-1");
        fake.Calls.Clear();
        var request = Stamping(Closed("C-1"), Open("O-1")) with { Level = level, Round = round };

        for (var run = 0; run < 2; run++)
        {
            var result = await WriteAsync(fake, request, ledger);

            result.Rows[0].Should().Match<BulkWriteRowResult>(
                r => r.Status == BulkWriteRowStatus.Rejected && r.Code == BulkWriteCodes.CreatedRecordGone && r.Id == gone && !r.IsLasting);
            result.Rows[1].Code.Should().Be(BulkWriteCodes.NothingToWrite);
            (result.BatchCreatedCount, result.DontMonitorStampedCount).Should().Be((2, 1), "the batch did create it");
            (await ledger.ReadAsync(Batch, Matter, BulkWritePass.First, level, round)).Should().BeEmpty("the next run reports it again");
        }

        fake.Calls.Should().BeEmpty();
        fake.RestoreByUser("C-1");
        (await WriteAsync(fake, request, ledger)).Rows.Should().OnlyContain(r => r.Code == BulkWriteCodes.NothingToWrite);
    }

    /// <summary>A record with the same key and another id is not the one this batch created.</summary>
    [Fact]
    public async Task AnotherRecordUnderTheKeyOfTheCreatedOne_IsNotWritten()
    {
        var fake = Dataverse();
        var ledger = new WatchedLedger();
        await WriteAsync(fake, Plain(Open("A")), ledger);
        var created = fake.IdOf("A");
        fake.Existing("A");
        fake.Calls.Clear();

        var result = await WriteAsync(fake, Plain(Row("A", (Kind, "CHANGED"))) with { Round = 1 }, ledger);

        (result.Rows.Single().Code, result.Rows.Single().Id).Should().Be((BulkWriteCodes.CreatedRecordGone, created));
        fake.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("the read failed")]
    [InlineData("two records")]
    [InlineData("the key is masked")]
    public async Task AReadThatIsNotCertain_IsNotGone(string cause)
    {
        var fake = Dataverse();
        var ledger = new WatchedLedger();
        await WriteAsync(fake, Plain(Open("A")), ledger);
        fake.Calls.Clear();
        if (cause == "the read failed")
            fake.KeyedReadFailures = 1;
        if (cause == "two records")
            fake.DuplicateStored("A");
        if (cause == "the key is masked")
        {
            fake.Masked.Add(LandingColumns.SourceSystem);
            fake.Columns[LandingColumns.SourceSystem] = new ColumnMetadata(LandingColumns.SourceSystem, "String", true, true, 50);
        }

        var result = await WriteAsync(fake, Plain(Open("A")) with { Round = 1 }, ledger);

        result.Rows.Single().Should().Match<BulkWriteRowResult>(r => r.Code == BulkWriteCodes.OperationUndecided && !r.IsLasting);
        fake.Calls.Should().BeEmpty();
    }

    // ── The release of the checks ────────────────────────────────────────────────────────────────────────────────

    /// <summary>One row of the first chunk is refused for good or faults on its own data; every row of the second chunk is written. Another
    /// release judges the first chunk again and leaves the second. Both answers stay, and each holds under its own release.</summary>
    [Theory]
    [InlineData(BulkWriteRowStatus.Rejected)]
    [InlineData(BulkWriteRowStatus.Failed)]
    public async Task AChunkWithUnwrittenRows_IsJudgedAgainUnderAnotherRelease_AndOneWithoutIsNot(BulkWriteRowStatus unwritten)
    {
        var fake = Dataverse();
        var (ledger, refusing) = (new WatchedLedger(), new Accepting());
        if (unwritten == BulkWriteRowStatus.Rejected)
            refusing.Refuses["A-001"] = true;
        else
            fake.Poison.Add("A-001");
        var request = Chunked([Closed("A-000"), Closed("A-001"), .. Many("A", 2, 98), Closed("B-000"), Open("B-001")]);
        var first = await WriteAsync(fake, request, ledger, refusing);
        first.Rows[1].Status.Should().Be(unwritten);
        fake.Poison.Clear();
        fake.Calls.Clear();

        var same = new Accepting();
        var resumed = await WriteAsync(fake, request, ledger, same);
        same.Rows.Should().BeEmpty("the release is the one that judged");
        (resumed.Rows[1].Status, resumed.Rows[1].Code).Should().Be((unwritten, first.Rows[1].Code));

        var other = new Accepting();
        var judged = await WriteAsync(fake, request with { ChecksVersion = "checks-2" }, ledger, other);

        other.Rows.Select(r => (string)r.Row[LandingColumns.SourceId]).Should().Contain("A-001").And.NotContain(id => id.StartsWith('B'));
        (judged.Rows[1].Status, judged.Rows[1].Code).Should().Be((BulkWriteRowStatus.Created, null));
        judged.Rows.Where((_, i) => i is not 1 and < 100).Should().OnlyContain(r => r.Code == BulkWriteCodes.NothingToWrite);
        judged.Rows.Skip(100).Should().OnlyContain(r => r.Code == BulkWriteCodes.LedgerCompleted);
        fake.WriteCounts.Values.Should().OnlyContain(n => n == 1);
        (first.CreatedCount, judged.CreatedCount, judged.UpdatedCount).Should().Be((101, 1, 0));
        (first.BatchCreatedCount, first.DontMonitorStampedCount).Should().Be((101, 2));
        (judged.BatchCreatedCount, judged.DontMonitorStampedCount).Should().Be((102, 3));
        (await ledger.ReadAsync(Batch, Matter)).Select(e => (e.ChunkId, e.ChecksVersion, e.Unwritten.Count)).Should().BeEquivalentTo(
            [("c000000", "checks-1", 1), ("c000000", "checks-2", 0), ("c000001", "checks-1", 0)]);

        foreach (var release in new[] { "checks-1", "checks-3" })
        {
            var settled = new Accepting();
            (await WriteAsync(fake, request with { ChecksVersion = release }, ledger, settled)).Rows.Should().OnlyContain(
                r => r.Code == BulkWriteCodes.LedgerCompleted, "one answer without unwritten rows holds under every release");
            settled.Rows.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task ChangedRows_AreRefused_WhateverTheRelease()
    {
        var fake = Dataverse();
        var (ledger, refusing) = (new WatchedLedger(), new Accepting { Refuses = { ["A"] = true } });
        await WriteAsync(fake, Plain(Open("A")), ledger, refusing);

        foreach (var release in new[] { "checks-1", "checks-2" })
        {
            var act = () => WriteAsync(fake, Plain(Row("A", (Kind, "CHANGED"))) with { ChecksVersion = release }, ledger);
            (await act.Should().ThrowAsync<BulkWriteRefusedException>()).Which.Code.Should().Be(BulkWriteCodes.LedgerInputMismatch);
        }

        fake.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task ACallThatDoesNotSayWhichReleaseJudges_IsRefused(string? release) =>
        await ((Func<Task>)(() => WriteAsync(Dataverse(), Plain(Open("A")) with { ChecksVersion = release! }))).Should().ThrowAsync<ArgumentException>();

    // ── Rounds ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AHigherRound_LoadsTheSameRowsAgain_AndAResumeKeepsItsRound()
    {
        var fake = Dataverse();
        var ledger = new WatchedLedger();
        await WriteAsync(fake, Stamping(Closed("C-1"), Open("O-1")), ledger);
        fake.Calls.Clear();

        var unchanged = await WriteAsync(fake, Stamping(Closed("C-1"), Open("O-1")) with { Round = 1 }, ledger);
        unchanged.Rows.Should().OnlyContain(r => r.Code == BulkWriteCodes.NothingToWrite);
        fake.Calls.Should().BeEmpty();

        var changed = Stamping(Closed("C-1"), Row("O-1", (Kind, "OPEN"), ("sprk_note", "new"))) with { Round = 2 };
        var second = await WriteAsync(fake, changed, ledger);
        var resumed = await WriteAsync(fake, changed, ledger);

        second.Rows.Select(r => r.Status).Should().Equal(BulkWriteRowStatus.Skipped, BulkWriteRowStatus.Updated);
        fake.StoredValue("O-1", "sprk_note").Should().Be("new");
        fake.Calls.Should().ContainSingle().Which.Requests.Should().ContainSingle().Which.Should().BeOfType<UpdateRequest>();
        resumed.Rows.Should().OnlyContain(r => r.Code == BulkWriteCodes.LedgerCompleted);
        foreach (var result in new[] { unchanged, second, resumed })
            (result.BatchCreatedCount, result.DontMonitorStampedCount).Should().Be((2, 1));
        (second.CreatedCount, second.UpdatedCount).Should().Be((0, 1));
    }

    [Fact]
    public async Task ARoundBelowZero_IsRefused() =>
        await ((Func<Task>)(() => WriteAsync(Dataverse(), Plain(Open("A")) with { Round = -1 }))).Should().ThrowAsync<ArgumentException>();

    // ── Totals ───────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Two rows of a chunk are written, the third waits for something else, and the run ends there.</summary>
    [Fact]
    public async Task AResumeInTheMiddleOfAChunk_CountsEachRecordOnce()
    {
        var fake = Dataverse();
        var (ledger, registry) = (new WatchedLedger(), new Accepting { Refuses = { ["C-3"] = false } });
        var request = Stamping(Closed("C-1"), Open("C-2"), Closed("C-3"));
        var first = await WriteAsync(fake, request, ledger, registry);
        registry.Refuses.Clear();

        var resumed = await WriteAsync(fake, request, ledger, registry);

        (first.CreatedCount, first.BatchCreatedCount, first.DontMonitorStampedCount).Should().Be((2, 2, 1));
        (resumed.CreatedCount, resumed.UpdatedCount, resumed.BatchCreatedCount, resumed.DontMonitorStampedCount).Should().Be((1, 0, 3, 2));
    }

    [Fact]
    public async Task AStampedRowThatMovedToAnotherLevel_IsCountedThere_AndNotCreatedAgain()
    {
        var fake = Dataverse();
        var ledger = new WatchedLedger();
        await WriteAsync(fake, Stamping(Closed("C-1"), Closed("C-2")), ledger);
        fake.Calls.Clear();

        var moved = await WriteAsync(fake, Stamping(Closed("C-2"), Closed("C-3")) with { Level = 1 }, ledger);

        moved.Rows.Select(r => r.Status).Should().Equal(BulkWriteRowStatus.Skipped, BulkWriteRowStatus.Created);
        (moved.CreatedCount, moved.BatchCreatedCount, moved.DontMonitorStampedCount).Should().Be((1, 2, 2));
        fake.WriteCounts["C-2"].Should().Be(1);
    }

    // ── A later pass ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A later pass decides by what is stored. It states no creator, so the registry proposes nothing that the pass does not fill, and
    /// a record that is gone keeps the answer of the pass.</summary>
    [Fact]
    public async Task ALaterPass_ReadsNoCreatedRecords_AndStatesNone()
    {
        var fake = Dataverse();
        var ledger = new WatchedLedger();
        await WriteAsync(fake, Plain(Open("A"), Open("B")), ledger);
        fake.DeleteByUser("B");
        ledger.CreatedReads = 0;
        var registry = new Accepting();
        var fill = Plain([.. new[] { "A", "B" }.Select(id => new BulkWriteRow(id, new Dictionary<string, object?> { [Firm] = new EntityReference("sprk_organization", Guid.NewGuid()) }))])
        with
        { Pass = BulkWritePass.Later, NoTriggerPolicyApplies = false, DeferredColumns = [Firm] };

        var result = await WriteAsync(fake, fill, ledger, registry);

        result.Rows.Select(r => (r.Status, r.Code)).Should().Equal(
            (BulkWriteRowStatus.Updated, null), (BulkWriteRowStatus.Rejected, BulkWriteCodes.RowMissing));
        registry.Rows.Should().ContainSingle().Which.CreatedByBatchId.Should().BeNull();
        ledger.CreatedReads.Should().Be(0);
        (result.BatchCreatedCount, result.DontMonitorStampedCount).Should().Be((0, 0), "the first pass counts them");
    }

    // ── Builders ─────────────────────────────────────────────────────────────────────────────────────────────────

    private static async Task Stops(Func<Task> run) => await run.Should().ThrowAsync<InvalidOperationException>();

    private static FakeDataverse Dataverse(FakeDataverse? given = null)
    {
        var fake = given ?? new FakeDataverse { EntityName = Matter };
        fake.Columns[Flag] = new ColumnMetadata(Flag, "Boolean", true, false, null);
        fake.Columns[Firm] = new ColumnMetadata(Firm, "Lookup", true, false, null, Targets: ["sprk_organization"]);
        return fake;
    }

    /// <summary>A policy whose one rule stamps a matter of the kind CLOSED.</summary>
    private static ImportTriggerPolicy Policy { get; } = ImportTriggerPolicy.Parse(
        """{"schemaVersion":1,"default":"baseline","columns":{"sprk_matter":{"sprk_kind":"code"}},"tables":{"sprk_matter":{"dontMonitorWhen":[{"name":"closed","when":[{"code":"sprk_kind","in":["CLOSED"]}]}]}}}""");

    private static BulkWriteRow Closed(string id) => Row(id, (Kind, "CLOSED"));

    private static BulkWriteRow Open(string id) => Row(id, (Kind, "OPEN"));

    private static BulkWriteRow Row(string id, params (string Column, object? Value)[] values) =>
        new(id, values.Append(("sprk_name", "Name " + id)).ToDictionary(v => v.Item1, v => v.Item2))
        {
            Owner = new EntityReference("team", Guid.Parse("07000000-0000-0000-0000-000000000001")),
        };

    private static IEnumerable<BulkWriteRow> Many(string prefix, int from, int count) =>
        Enumerable.Range(from, count).Select(i => Open($"{prefix}-{i:D3}"));

    /// <summary>The rows in chunks of 100.</summary>
    private static BulkWriteRequest Chunked(BulkWriteRow[] rows) => Stamping(rows) with { Options = new BulkWriterOptions { ChunkSize = 100 } };

    private static BulkWriteRequest Plain(params BulkWriteRow[] rows) => new()
    {
        Table = Matter,
        Rows = rows,
        Mode = BulkWriteMode.Upsert,
        Pass = BulkWritePass.First,
        Level = 0,
        Round = 0,
        ChecksVersion = "checks-1",
        NoTriggerPolicyApplies = true,
        BatchId = Batch,
        SourceSystem = "legacy-test",
        SourceAsOf = new(2026, 12, 1, 8, 30, 0, TimeSpan.Zero),
        IdentityProfile = "migration",
        ApproverSystemUserId = Guid.Parse("0a000000-0000-0000-0000-000000000001"),
    };

    private static BulkWriteRequest Stamping(params BulkWriteRow[] rows) =>
        Plain(rows) with { TriggerPolicy = Policy, NoTriggerPolicyApplies = false };

    private static Task<BulkWriteResult> WriteAsync(
        FakeDataverse fake, BulkWriteRequest request, IBulkWriteLedger? ledger = null, IRecordInvariantRegistry? registry = null) =>
        new BulkRecordWriter(
            fake, registry ?? new Accepting(), ledger ?? new InMemoryBulkWriteLedger(), Options.Create(new BulkWriterOptions()),
            NullLogger<BulkRecordWriter>.Instance, fake.Clock).WriteAsync(request);

    /// <summary>Admits every table, refuses the named rows, and keeps what it was shown.</summary>
    private sealed class Accepting : IRecordInvariantRegistry
    {
        /// <summary>The refused source ids, and whether the refusal is lasting.</summary>
        public Dictionary<string, bool> Refuses { get; } = [];

        public List<InvariantRow> Rows { get; } = [];

        public RecordTableAdmission GetTableAdmission(string tableLogicalName) => RecordTableAdmission.Admitted;

        public Task<IReadOnlyList<InvariantRowDecision>> EvaluateAsync(
            string tableLogicalName, IReadOnlyList<InvariantRow> rows, InvariantWriteContext context, CancellationToken ct = default)
        {
            Rows.AddRange(rows);
            return Task.FromResult<IReadOnlyList<InvariantRowDecision>>([.. rows.Select(row =>
                row.Row.Attributes.TryGetValue(LandingColumns.SourceId, out var id) && Refuses.TryGetValue((string)id, out var lasting)
                    ? InvariantRowDecision.Reject("test.refused", Kind, "Test.", isLasting: lasting)
                    : InvariantRowDecision.Accept())]);
        }
    }

    /// <summary>A ledger that fails on demand before it stores anything, and says in which order it stored the rest.</summary>
    private sealed class WatchedLedger : IBulkWriteLedger
    {
        private readonly InMemoryBulkWriteLedger _inner = new();

        public int FailCreated { get; set; }
        public int FailChunks { get; set; }
        public int CreatedReads { get; set; }
        public List<string> Order { get; } = [];

        public Task<IReadOnlyList<BulkWriteLedgerEntry>> ReadAsync(
            Guid batchId, string table, BulkWritePass pass, int level, int round, CancellationToken ct = default) =>
            _inner.ReadAsync(batchId, table, pass, level, round, ct);

        public Task RecordAsync(BulkWriteLedgerEntry entry, CancellationToken ct = default)
        {
            if (FailChunks-- > 0)
                throw new InvalidOperationException("stopped");
            lock (Order)
                Order.Add("chunk " + entry.ChunkId);
            return _inner.RecordAsync(entry, ct);
        }

        public Task<bool> MarkStartedAsync(Guid batchId, string table, BulkWritePass pass, int level, int round, CancellationToken ct = default) =>
            _inner.MarkStartedAsync(batchId, table, pass, level, round, ct);

        public Task<IReadOnlyList<BulkWriteCreatedRecord>> ReadCreatedAsync(Guid batchId, string table, CancellationToken ct = default)
        {
            CreatedReads++;
            return _inner.ReadCreatedAsync(batchId, table, ct);
        }

        public Task RecordCreatedAsync(
            Guid batchId, string table, IReadOnlyList<BulkWriteCreatedRecord> records, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested(); // a store that is given the token of a cancelled run refuses
            if (FailCreated-- > 0)
                throw new InvalidOperationException("stopped");
            lock (Order)
                Order.Add("created " + records.Count);
            return _inner.RecordCreatedAsync(batchId, table, records, ct);
        }
    }
}
