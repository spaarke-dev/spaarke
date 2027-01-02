using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Sprk.Onboarding.Job.Staging;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Staging;

/// <summary>
/// The behaviour spec of <see cref="IStagingStore"/> (spec FR-25; task 019). Every implementation runs it: the in-memory store, the
/// Blob store on Azurite and, in task 020, the SQL store (derive, supply <see cref="Store"/>, and expose its logs in <see cref="Logs"/>).
/// All data is synthetic.
/// </summary>
public abstract class StagingStoreContractTests
{
    /// <summary>Synthetic values only; the logging tests look for these strings in every captured line.</summary>
    protected const string SentinelValue = "ZZ-synthetic-row-value-4471";
    protected const string SentinelColumn = "zz_synthetic_column_4471";
    protected const string SentinelReport = "ZZ-synthetic-report-body-4471";

    protected static readonly Guid BatchA = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
    protected static readonly Guid BatchB = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000002");

    /// <summary>The store under test, ready to use and empty.</summary>
    protected abstract IStagingStore Store { get; }

    /// <summary>Everything the store under test logged (may stay empty for a store that logs nothing).</summary>
    protected abstract TestLogs Logs { get; }

    /// <summary>The bytes the store under test holds under a whole name, or null.</summary>
    protected abstract Task<byte[]?> StoredAsync(string name);

    /// <summary>Stores bytes under a whole name, past the store under test.</summary>
    protected abstract Task PlantAsync(string name, byte[] content);

    // ---- rows ----

    [SkippableFact]
    public async Task Rows_10000_InThreeParts_ComeBackInPartOrder_WithEveryColumn()
    {
        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "sprk_matter", 1, Rows(0, 4000));
        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "sprk_matter", 2, Rows(4000, 4000));
        var written = await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "sprk_matter", 3, Rows(8000, 2000));

        written.Should().Be(2000);
        var read = (await ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Raw, "sprk_matter"))).Select(Canonical).ToList();
        var expected = Enumerable.Range(0, 10000).Select(i => Canonical(Row(i))).ToList();
        read.Should().Equal(expected);
        // The column no mapping uses is still there (FR-26).
        (await ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Raw, "sprk_matter", 3))).Should().HaveCount(2000)
            .And.OnlyContain(r => r.ContainsKey("legacy_unmapped_flag"));
    }

    [SkippableFact]
    public async Task Rows_ReadOnePart_ReturnsOnlyThatPart()
    {
        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 1, Rows(0, 3));
        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 2, Rows(3, 2));

        var second = await ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Raw, "t", 2));

        second.Select(r => r["id"]).Should().Equal(3L, 4L);
    }

    [SkippableFact]
    public async Task Rows_PartsWrittenOutOfOrder_AreReadInPartNumberOrder()
    {
        await Store.WriteRowsAsync(BatchA, StagingArea.Mapped, "t", 10, Rows(100, 1));
        await Store.WriteRowsAsync(BatchA, StagingArea.Mapped, "t", 2, Rows(200, 1));

        var all = await ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Mapped, "t"));

        all.Select(r => r["id"]).Should().Equal(200L, 100L);
    }

    [SkippableFact]
    public async Task Rows_KeepEveryValueTypeAndShape()
    {
        var row = new Dictionary<string, object?>
        {
            ["text"] = "café \"quoted\"\nsecond line\ttab \\ slash \u2028",
            ["empty"] = string.Empty,
            ["nothing"] = null,
            ["yes"] = true,
            ["no"] = false,
            ["small"] = 7,
            ["big"] = 9_000_000_000L,
            ["negative"] = (short)-3,
            ["money"] = 1234.5600m,
            ["ratio"] = 0.25d,
        };

        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 1, Rows(row));
        var read = (await ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Raw, "t"))).Single();

        read.Keys.Should().Equal(row.Keys);
        read["text"].Should().Be(row["text"]);
        read["empty"].Should().Be(string.Empty);
        read["nothing"].Should().BeNull();
        read["yes"].Should().Be(true);
        read["no"].Should().Be(false);
        read["small"].Should().Be(7L);
        read["big"].Should().Be(9_000_000_000L);
        read["negative"].Should().Be(-3L);
        read["money"].Should().BeOfType<decimal>().Which.Should().Be(1234.56m);
        read["ratio"].Should().BeOfType<decimal>().Which.Should().Be(0.25m);
    }

    [SkippableFact]
    public async Task Rows_EmptyPart_IsAllowed_AndReadsAsNoRows()
    {
        var written = await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 1, Rows());

        written.Should().Be(0);
        (await ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Raw, "t"))).Should().BeEmpty();
    }

    [SkippableFact]
    public async Task Rows_UnsupportedValueType_IsRefused_AndLeavesNothingBehind()
    {
        var row = new Dictionary<string, object?> { ["id"] = 1, ["when"] = DateTime.UtcNow };

        var act = () => Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 1, Rows(row));

        (await act.Should().ThrowAsync<ArgumentException>()).Which.Message.Should().Contain("DateTime");
        (await ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Raw, "t"))).Should().BeEmpty();
        (await Store.ListTablesAsync(BatchA, StagingArea.Raw)).Should().BeEmpty();
    }

    [SkippableFact]
    public async Task Rows_ASourceThatFailsMidway_LeavesNoPartBehind()
    {
        var act = () => Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 1, Failing(5));

        await act.Should().ThrowAsync<InvalidOperationException>();
        (await ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Raw, "t"))).Should().BeEmpty();
        // The part number is still free.
        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 1, Rows(0, 2));
    }

    [SkippableFact]
    public async Task Rows_WritingAnExistingPart_WithoutOverwrite_Fails_AndLeavesThePartUnchanged()
    {
        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 1, Rows(0, 3));

        var act = () => Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 1, Rows(100, 5));

        (await act.Should().ThrowAsync<StagingException>()).Which.Code.Should().Be(StagingErrorCodes.PartExists);
        (await ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Raw, "t", 1))).Select(r => r["id"]).Should().Equal(0L, 1L, 2L);
    }

    [SkippableFact]
    public async Task Rows_WritingAnExistingPart_WithOverwrite_ReplacesIt()
    {
        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 1, Rows(0, 3));

        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 1, Rows(100, 2), overwrite: true);

        (await ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Raw, "t", 1))).Select(r => r["id"]).Should().Equal(100L, 101L);
    }

    [SkippableFact]
    public async Task Rows_OverwriteWithAFailingSource_KeepsTheOldPart()
    {
        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 1, Rows(0, 3));

        var act = () => Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 1, Failing(2), overwrite: true);

        await act.Should().ThrowAsync<InvalidOperationException>();
        (await ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Raw, "t", 1))).Select(r => r["id"]).Should().Equal(0L, 1L, 2L);
    }

    [SkippableFact]
    public async Task Rows_OfOneBatch_NeverAppearInAnother()
    {
        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "sprk_matter", 1, Rows(0, 3));
        await Store.WriteRowsAsync(BatchA, StagingArea.Mapped, "sprk_matter", 1, Rows(0, 3));
        await Store.AppendLedgerEntryAsync(BatchA, "sprk_matter", "chunk-1", Json("{\"done\":true}"));
        await Store.PutReportAsync(BatchA, StagingReportName.Load, Json("{\"ok\":true}"));

        (await ToListAsync(Store.ReadRowsAsync(BatchB, StagingArea.Raw, "sprk_matter"))).Should().BeEmpty();
        (await ToListAsync(Store.ReadRowsAsync(BatchB, StagingArea.Mapped, "sprk_matter"))).Should().BeEmpty();
        (await Store.ListTablesAsync(BatchB, StagingArea.Raw)).Should().BeEmpty();
        (await Store.ListTablesAsync(BatchB, StagingArea.Mapped)).Should().BeEmpty();
        (await ToListAsync(Store.ReadLedgerAsync(BatchB, "sprk_matter"))).Should().BeEmpty();
        (await Store.GetReportAsync(BatchB, StagingReportName.Load)).Should().BeNull();
        (await ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Raw, "sprk_matter"))).Should().HaveCount(3);
    }

    [SkippableFact]
    public async Task Rows_RawAndMapped_AreSeparateAreas()
    {
        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 1, Rows(0, 2));
        await Store.WriteRowsAsync(BatchA, StagingArea.Mapped, "t", 1, Rows(50, 1));

        (await ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Raw, "t"))).Should().HaveCount(2);
        (await ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Mapped, "t"))).Select(r => r["id"]).Should().Equal(50L);
    }

    [SkippableFact]
    public async Task Rows_MissingTableOrPart_ReadsAsNoRows()
    {
        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 1, Rows(0, 2));

        (await ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Raw, "other"))).Should().BeEmpty();
        (await ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Raw, "t", 2))).Should().BeEmpty();
        (await ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Mapped, "t"))).Should().BeEmpty();
    }

    [SkippableFact]
    public async Task Tables_AreListedPerArea_InOrdinalOrder_OnceEach()
    {
        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "sprk_matter", 1, Rows(0, 1));
        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "sprk_matter", 2, Rows(1, 1));
        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "contact", 1, Rows(0, 1));
        await Store.WriteRowsAsync(BatchA, StagingArea.Mapped, "only_mapped", 1, Rows(0, 1));

        (await Store.ListTablesAsync(BatchA, StagingArea.Raw)).Should().Equal("contact", "sprk_matter");
        (await Store.ListTablesAsync(BatchA, StagingArea.Mapped)).Should().Equal("only_mapped");
    }

    // ---- reports ----

    [SkippableFact]
    public async Task Report_PutThenGet_ReturnsTheSameBytes_AndAbsentIsNull()
    {
        (await Store.GetReportAsync(BatchA, StagingReportName.Load)).Should().BeNull();

        await Store.PutReportAsync(BatchA, StagingReportName.Load, Json("{\"rows\":10}"));

        (await Store.GetReportAsync(BatchA, StagingReportName.Load))!.ToString().Should().Be("{\"rows\":10}");
        (await Store.GetReportAsync(BatchA, StagingReportName.Reconciliation)).Should().BeNull();
    }

    [SkippableFact]
    public async Task Report_IsCreateOnly_SameContentIsANoOp_DifferentContentFails_AndTheFirstStays()
    {
        await Store.PutReportAsync(BatchA, StagingReportName.Load, Json("{\"v\":1}"));

        await Store.PutReportAsync(BatchA, StagingReportName.Load, Json("{\"v\":1}"));
        var act = () => Store.PutReportAsync(BatchA, StagingReportName.Load, Json("{\"v\":2}"));

        (await act.Should().ThrowAsync<StagingException>()).Which.Code.Should().Be(StagingErrorCodes.ReportExists);
        (await Store.GetReportAsync(BatchA, StagingReportName.Load))!.ToString().Should().Be("{\"v\":1}");
    }

    [SkippableTheory]
    [InlineData(StagingReportName.ExtractSummary)]
    [InlineData(StagingReportName.Profile)]
    [InlineData(StagingReportName.MappingSummary)]
    [InlineData(StagingReportName.ValidationLatest)]
    [InlineData(StagingReportName.ExtractRefusal)]
    public async Task Report_OfTheLastRunsRows_IsReplaced_WithOverwriteOnly(StagingReportName name)
    {
        await Store.PutReportAsync(BatchA, name, Json("{\"v\":1}"), overwrite: true);
        await Store.PutReportAsync(BatchA, name, Json("{\"v\":2}"), overwrite: true);
        (await Store.GetReportAsync(BatchA, name))!.ToString().Should().Be("{\"v\":2}");

        var act = () => Store.PutReportAsync(BatchA, name, Json("{\"v\":3}"));

        (await act.Should().ThrowAsync<StagingException>()).Which.Code.Should().Be(StagingErrorCodes.ReportExists);
        (await Store.GetReportAsync(BatchA, name))!.ToString().Should().Be("{\"v\":2}");
    }

    public static IEnumerable<object[]> LastingReports() =>
        Enum.GetValues<StagingReportName>()
            .Except([StagingReportName.ExtractSummary, StagingReportName.Profile, StagingReportName.MappingSummary, StagingReportName.ValidationLatest,
                StagingReportName.ExtractRefusal])
            .Select(name => new object[] { name });

    [SkippableTheory]
    [MemberData(nameof(LastingReports))]
    public async Task Report_OfAnyOtherName_IsNeverReplaced_AndOverwriteIsRefusedEvenWhenItIsNew(StagingReportName name)
    {
        var first = () => Store.PutReportAsync(BatchA, name, Json("{\"v\":1}"), overwrite: true);
        await first.Should().ThrowAsync<ArgumentException>();
        (await Store.GetReportAsync(BatchA, name)).Should().BeNull();
        await Store.PutReportAsync(BatchA, name, Json("{\"v\":1}"));

        var second = () => Store.PutReportAsync(BatchA, name, Json("{\"v\":2}"), overwrite: true);

        await second.Should().ThrowAsync<ArgumentException>();
        (await Store.GetReportAsync(BatchA, name))!.ToString().Should().Be("{\"v\":1}");
    }

    [SkippableFact]
    public async Task Report_OnARefusedExtract_IsRemoved_OfItsOwnBatchOnly_AndRemovingNoneIsNoError()
    {
        await Store.PutReportAsync(BatchA, StagingReportName.ExtractRefusal, Json("{\"v\":1}"), overwrite: true);
        await Store.PutReportAsync(BatchB, StagingReportName.ExtractRefusal, Json("{\"v\":2}"), overwrite: true);

        await Store.RemoveReportAsync(BatchA, StagingReportName.ExtractRefusal);
        await Store.RemoveReportAsync(BatchA, StagingReportName.ExtractRefusal);

        (await Store.GetReportAsync(BatchA, StagingReportName.ExtractRefusal)).Should().BeNull();
        (await Store.GetReportAsync(BatchB, StagingReportName.ExtractRefusal))!.ToString().Should().Be("{\"v\":2}");
    }

    public static IEnumerable<object[]> ReportsThatStay() =>
        Enum.GetValues<StagingReportName>().Except([StagingReportName.ExtractRefusal]).Select(name => new object[] { name });

    [SkippableTheory]
    [MemberData(nameof(ReportsThatStay))]
    public async Task Report_OfAnyOtherName_IsNeverRemoved(StagingReportName name)
    {
        await Store.PutReportAsync(BatchA, name, Json("{\"v\":1}"));

        var act = () => Store.RemoveReportAsync(BatchA, name);

        await act.Should().ThrowAsync<ArgumentException>();
        (await Store.GetReportAsync(BatchA, name)).Should().NotBeNull();
    }

    // ---- a report and a text file under the hash of their bytes ----

    private static string HashOf(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private Task<StagedTextFile> PutTextAsync(byte[] content) =>
        Store.PutTextFileAsync(BatchA, async (stream, ct) =>
        {
            foreach (var chunk in content.Chunk(70_000))
            {
                await stream.WriteAsync(chunk, ct);
            }
        });

    [SkippableFact]
    public async Task ValidationReport_StandsUnderTheHashOfItsBytes_AndAnotherOneReplacesNothing()
    {
        var first = Json("{\"v\":1}");
        var second = Json("{\"v\":2}");

        var firstHash = await Store.PutValidationReportAsync(BatchA, first);
        var secondHash = await Store.PutValidationReportAsync(BatchA, second);

        (firstHash, secondHash).Should().Be((HashOf(first.ToArray()), HashOf(second.ToArray())));
        (await StoredAsync($"{BatchA:D}/reports/validation-{firstHash}.json")).Should().Equal(first.ToArray());
        (await StoredAsync($"{BatchA:D}/reports/validation-{secondHash}.json")).Should().Equal(second.ToArray());
        (await StoredAsync($"{BatchB:D}/reports/validation-{firstHash}.json")).Should().BeNull();
    }

    [SkippableFact]
    public async Task PairsFile_StandsUnderTheHashOfItsBytes_AndOtherBytesUnderItsNameFail()
    {
        var pairs = Json("{\"pairs\":[]}");

        var hash = await Store.PutPairsFileAsync(BatchA, pairs);

        hash.Should().Be(HashOf(pairs.ToArray()));
        (await Store.PutPairsFileAsync(BatchA, pairs)).Should().Be(hash, "the same bytes again are a no-op");
        (await StoredAsync(StagingPaths.PairsFile(BatchA, hash))).Should().Equal(pairs.ToArray());
        var other = Json("{\"pairs\":[1]}");
        await PlantAsync(StagingPaths.PairsFile(BatchA, HashOf(other.ToArray())), [1, 2, 3]);
        (await FluentActions.Awaiting(() => Store.PutPairsFileAsync(BatchA, other)).Should().ThrowAsync<StagingException>())
            .Which.Code.Should().Be(StagingErrorCodes.ReportExists);
    }

    [SkippableFact]
    public async Task ValidationReport_TheSameBytesAgain_AreANoOp()
    {
        var first = await Store.PutValidationReportAsync(BatchA, Json("{\"v\":1}"));

        (await Store.PutValidationReportAsync(BatchA, Json("{\"v\":1}"))).Should().Be(first);
    }

    [SkippableFact]
    public async Task ValidationReport_WhereOtherBytesHaveItsName_Fails_AndTheyStay()
    {
        var report = Json("{\"v\":1}");
        var name = StagingPaths.ValidationReport(BatchA, HashOf(report.ToArray()));
        await PlantAsync(name, [1, 2, 3]);

        var act = () => Store.PutValidationReportAsync(BatchA, report);

        (await act.Should().ThrowAsync<StagingException>()).Which.Code.Should().Be(StagingErrorCodes.ReportExists);
        (await StoredAsync(name)).Should().Equal(1, 2, 3);
    }

    [SkippableTheory]
    [InlineData(0)]
    [InlineData(3_000_000)]
    public async Task TextFile_StandsUnderTheHashOfItsBytes_AndTheSameAgainIsANoOp(int length)
    {
        var content = new byte[length];
        new Random(4).NextBytes(content);

        var file = await PutTextAsync(content);
        var again = await PutTextAsync(content);

        file.Should().Be(new StagedTextFile($"rows-{HashOf(content)}.csv", HashOf(content)));
        again.Should().Be(file);
        (await StoredAsync($"{BatchA:D}/reports/{file.Name}")).Should().Equal(content);
    }

    [SkippableFact]
    public async Task TextFile_AnotherOne_ReplacesNothing()
    {
        var first = await PutTextAsync([1]);
        var second = await PutTextAsync([2]);

        (await StoredAsync(StagingPaths.RowsFile(BatchA, first.Sha256))).Should().Equal(1);
        (await StoredAsync(StagingPaths.RowsFile(BatchA, second.Sha256))).Should().Equal(2);
    }

    [SkippableFact]
    public async Task TextFile_WhereOtherBytesHaveItsName_Fails_AndTheyStay()
    {
        var name = StagingPaths.RowsFile(BatchA, HashOf([1]));
        await PlantAsync(name, [9]);

        var act = () => PutTextAsync([1]);

        (await act.Should().ThrowAsync<StagingException>()).Which.Code.Should().Be(StagingErrorCodes.ReportExists);
        (await StoredAsync(name)).Should().Equal(9);
    }

    [SkippableFact]
    public async Task TextFile_AWriterThatFailsMidway_LeavesNothing()
    {
        var act = () => Store.PutTextFileAsync(BatchA, async (stream, ct) =>
        {
            await stream.WriteAsync(new byte[] { 1 }, ct);
            throw new InvalidOperationException("the writer failed");
        });

        await act.Should().ThrowAsync<InvalidOperationException>();
        (await StoredAsync(StagingPaths.RowsFile(BatchA, HashOf([1])))).Should().BeNull();
    }

    // ---- removal of a raw table ----

    private const string RunTable = "x0123456789abcdef0123456789abcdef_set_001";

    [SkippableFact]
    public async Task RemoveRawTable_RemovesEveryPartOfThatTable_AndNothingElse()
    {
        var neighbour = RunTable + "0"; // its name starts with the removed one's
        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, RunTable, 0, Rows(0, 1));
        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, RunTable, 1, Rows(1, 1));
        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, neighbour, 0, Rows(0, 1));
        await Store.WriteRowsAsync(BatchA, StagingArea.Mapped, RunTable, 0, Rows(0, 1));
        await Store.WriteRowsAsync(BatchB, StagingArea.Raw, RunTable, 0, Rows(0, 1));

        await Store.RemoveRawTableAsync(BatchA, RunTable);
        await Store.RemoveRawTableAsync(BatchA, RunTable); // it is gone: no error

        (await Store.ListTablesAsync(BatchA, StagingArea.Raw)).Should().Equal(neighbour);
        (await Store.ListTablesAsync(BatchA, StagingArea.Mapped)).Should().Equal(RunTable);
        (await Store.ListTablesAsync(BatchB, StagingArea.Raw)).Should().Equal(RunTable);
    }

    [SkippableTheory]
    [InlineData("sprk_matter")]
    [InlineData("x0123456789abcdef0123456789abcdef")]
    [InlineData("x0123456789abcdef_set_001")]
    [InlineData("")]
    [InlineData("x0123456789abcdef0123456789abcdef_a/../../source")]
    public async Task RemoveRawTable_OfATableThatIsNoExtractRuns_IsRefused(string table)
    {
        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "sprk_matter", 0, Rows(0, 1));

        var act = () => Store.RemoveRawTableAsync(BatchA, table);

        await act.Should().ThrowAsync<ArgumentException>();
        (await Store.ListTablesAsync(BatchA, StagingArea.Raw)).Should().Equal("sprk_matter");
    }

    // ---- ledger ----

    [SkippableFact]
    public async Task Ledger_IdenticalEntryTwice_Succeeds_AndIsStoredOnce()
    {
        var first = await Store.AppendLedgerEntryAsync(BatchA, "sprk_matter", "00001-abc", Json("{\"sent\":500}"));
        var second = await Store.AppendLedgerEntryAsync(BatchA, "sprk_matter", "00001-abc", Json("{\"sent\":500}"));

        first.Should().BeTrue();
        second.Should().BeFalse();
        var entries = await ToListAsync(Store.ReadLedgerAsync(BatchA, "sprk_matter"));
        entries.Should().ContainSingle().Which.ChunkId.Should().Be("00001-abc");
    }

    [SkippableFact]
    public async Task Ledger_DifferentContentForTheSameChunk_Fails_AndTheFirstEntryIsUnchanged()
    {
        await Store.AppendLedgerEntryAsync(BatchA, "sprk_matter", "00001-abc", Json("{\"sent\":500}"));

        var act = () => Store.AppendLedgerEntryAsync(BatchA, "sprk_matter", "00001-abc", Json("{\"sent\":499}"));

        (await act.Should().ThrowAsync<StagingException>()).Which.Code.Should().Be(StagingErrorCodes.LedgerConflict);
        var entries = await ToListAsync(Store.ReadLedgerAsync(BatchA, "sprk_matter"));
        entries.Should().ContainSingle().Which.Content.ToString().Should().Be("{\"sent\":500}");
    }

    [SkippableFact]
    public async Task Ledger_ReadsEntriesInChunkOrder_PerTable_AndOneChunkOnRequest()
    {
        await Store.AppendLedgerEntryAsync(BatchA, "sprk_matter", "00003-c", Json("{\"n\":3}"));
        await Store.AppendLedgerEntryAsync(BatchA, "sprk_matter", "00001-a", Json("{\"n\":1}"));
        await Store.AppendLedgerEntryAsync(BatchA, "sprk_matter", "00002-b", Json("{\"n\":2}"));
        await Store.AppendLedgerEntryAsync(BatchA, "contact", "00001-a", Json("{\"n\":9}"));

        var matter = await ToListAsync(Store.ReadLedgerAsync(BatchA, "sprk_matter"));
        var one = await ToListAsync(Store.ReadLedgerAsync(BatchA, "sprk_matter", "00002-b"));
        var none = await ToListAsync(Store.ReadLedgerAsync(BatchA, "sprk_matter", "00009-z"));

        matter.Select(e => e.ChunkId).Should().Equal("00001-a", "00002-b", "00003-c");
        one.Should().ContainSingle().Which.Content.ToString().Should().Be("{\"n\":2}");
        none.Should().BeEmpty();
        (await ToListAsync(Store.ReadLedgerAsync(BatchA, "contact"))).Should().ContainSingle().Which.Content.ToString().Should().Be("{\"n\":9}");
    }

    /// <summary>A whole table is read or none of it. An entry asked for by its id is read beside a name that is none.</summary>
    [SkippableTheory]
    [InlineData("Bad Chunk.json")]
    [InlineData("00002-b.txt")]
    [InlineData("00002-b")]
    [InlineData(".json")]
    [InlineData("deeper/00002-b.json")]
    public async Task Ledger_ANameThatIsNoChunkId_StopsTheReadOfTheTable_AndOfNoOther(string name)
    {
        await Store.AppendLedgerEntryAsync(BatchA, "sprk_matter", "00001-a", Json("{\"n\":1}"));
        await Store.AppendLedgerEntryAsync(BatchA, "contact", "00001-a", Json("{\"n\":9}"));
        await PlantAsync(StagingPaths.LedgerPrefix(BatchA, "sprk_matter") + name, [1]);

        var read = () => ToListAsync(Store.ReadLedgerAsync(BatchA, "sprk_matter"));

        var thrown = (await read.Should().ThrowAsync<StagingException>()).Which;
        thrown.Code.Should().Be(StagingErrorCodes.LedgerUnreadable);
        thrown.Message.Should().NotContain(name);
        (await ToListAsync(Store.ReadLedgerAsync(BatchA, "sprk_matter", "00001-a"))).Should().ContainSingle();
        (await ToListAsync(Store.ReadLedgerAsync(BatchA, "contact"))).Should().ContainSingle();
    }

    // ---- arguments: refused before any I/O ----

    public static TheoryData<string> BadTables() => new()
    {
        "", "a/b", "a\\b", "..", "../x", "Sprk_Matter", "UPPER", "1abc", "a b", "a-b", new string('x', 65),
    };

    [SkippableTheory]
    [MemberData(nameof(BadTables))]
    public async Task BadTableName_IsRefused_ByEveryMember(string table)
    {
        var rows = () => Store.WriteRowsAsync(BatchA, StagingArea.Raw, table, 1, Rows(0, 1));
        var read = () => ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Raw, table));
        var ledgerAppend = () => Store.AppendLedgerEntryAsync(BatchA, table, "chunk-1", Json("{}"));
        var ledgerRead = () => ToListAsync(Store.ReadLedgerAsync(BatchA, table));

        await rows.Should().ThrowAsync<ArgumentException>();
        await read.Should().ThrowAsync<ArgumentException>();
        await ledgerAppend.Should().ThrowAsync<ArgumentException>();
        await ledgerRead.Should().ThrowAsync<ArgumentException>();
    }

    [SkippableFact]
    public async Task EmptyBatchId_IsRefused_ByEveryMember()
    {
        var rows = () => Store.WriteRowsAsync(Guid.Empty, StagingArea.Raw, "t", 1, Rows(0, 1));
        var read = () => ToListAsync(Store.ReadRowsAsync(Guid.Empty, StagingArea.Raw, "t"));
        var tables = () => Store.ListTablesAsync(Guid.Empty, StagingArea.Raw);
        var put = () => Store.PutReportAsync(Guid.Empty, StagingReportName.Load, Json("{}"));
        var get = () => Store.GetReportAsync(Guid.Empty, StagingReportName.Load);
        var validation = () => Store.PutValidationReportAsync(Guid.Empty, Json("{}"));
        var textFile = () => Store.PutTextFileAsync(Guid.Empty, (_, _) => Task.CompletedTask);
        var remove = () => Store.RemoveRawTableAsync(Guid.Empty, RunTable);
        var append = () => Store.AppendLedgerEntryAsync(Guid.Empty, "t", "c", Json("{}"));
        var ledger = () => ToListAsync(Store.ReadLedgerAsync(Guid.Empty, "t"));

        foreach (var call in new Func<Task>[] { rows, read, tables, put, get, validation, textFile, remove, append, ledger })
        {
            await call.Should().ThrowAsync<ArgumentException>();
        }
    }

    [SkippableFact]
    public async Task UndefinedReportNameAreaChunkAndPart_AreRefused()
    {
        var report = () => Store.PutReportAsync(BatchA, (StagingReportName)99, Json("{}"));
        var getReport = () => Store.GetReportAsync(BatchA, (StagingReportName)0);
        var area = () => Store.ListTablesAsync(BatchA, (StagingArea)9);
        var chunk = () => Store.AppendLedgerEntryAsync(BatchA, "t", "Bad Chunk/..", Json("{}"));
        var part = () => Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 100000, Rows(0, 1));
        var negative = () => Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", -1, Rows(0, 1));

        foreach (var call in new Func<Task>[] { report, getReport, area, chunk, part, negative })
        {
            await call.Should().ThrowAsync<ArgumentException>();
        }
    }

    // ---- logs: ids, counts and codes only (NFR-07) ----

    [SkippableFact]
    public async Task NoLogLineOrExceptionMessage_CarriesARowValueColumnReportOrLedgerContent()
    {
        var row = new Dictionary<string, object?> { ["id"] = 1, [SentinelColumn] = SentinelValue };
        var messages = new List<string>();

        await Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 1, Rows(row));
        await ToListAsync(Store.ReadRowsAsync(BatchA, StagingArea.Raw, "t"));
        await Store.ListTablesAsync(BatchA, StagingArea.Raw);
        await Store.PutReportAsync(BatchA, StagingReportName.Load, Json($"{{\"note\":\"{SentinelReport}\"}}"));
        await Store.AppendLedgerEntryAsync(BatchA, "t", "chunk-1", Json($"{{\"note\":\"{SentinelValue}\"}}"));
        await Store.AppendLedgerEntryAsync(BatchA, "t", "chunk-1", Json($"{{\"note\":\"{SentinelValue}\"}}"));
        await ToListAsync(Store.ReadLedgerAsync(BatchA, "t"));
        await Store.GetReportAsync(BatchA, StagingReportName.Load);
        await Store.PutValidationReportAsync(BatchA, Json($"{{\"note\":\"{SentinelReport}\"}}"));
        await PutTextAsync(Encoding.UTF8.GetBytes(SentinelValue));

        // The refusals' exception messages too: they are logged by callers.
        messages.Add((await Record(() => Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 1, Rows(row)))).Message);
        messages.Add((await Record(() => Store.AppendLedgerEntryAsync(BatchA, "t", "chunk-1", Json($"{{\"note\":\"{SentinelValue}-other\"}}")))).Message);
        messages.Add((await Record(() => Store.PutReportAsync(BatchA, StagingReportName.Load, Json($"{{\"note\":\"{SentinelReport}-other\"}}")))).Message);
        await PlantAsync(StagingPaths.ValidationReport(BatchA, HashOf(Encoding.UTF8.GetBytes($"\"{SentinelReport}\""))), [1]);
        await PlantAsync(StagingPaths.RowsFile(BatchA, HashOf(Encoding.UTF8.GetBytes(SentinelReport))), [1]);
        messages.Add((await Record(() => Store.PutValidationReportAsync(BatchA, Json($"\"{SentinelReport}\"")))).Message);
        messages.Add((await Record(() => PutTextAsync(Encoding.UTF8.GetBytes(SentinelReport)))).Message);
        messages.Add((await Record(() => Store.WriteRowsAsync(BatchA, StagingArea.Raw, "t", 2, Rows(new Dictionary<string, object?> { [SentinelColumn] = Guid.NewGuid() })))).Message);

        var everything = Logs.Lines.Concat(messages).ToList();
        everything.Should().NotContain(l => l.Contains(SentinelValue) || l.Contains(SentinelColumn) || l.Contains(SentinelReport));
        messages.Should().OnlyContain(m => m.Length > 0);
    }

    // ---- helpers ----

    protected static Dictionary<string, object?> Row(int i) => new()
    {
        ["id"] = (long)i,
        ["name"] = $"synthetic-row-{i}",
        ["amount"] = i + 0.5m,
        ["legacy_unmapped_flag"] = i % 2 == 0,
    };

    protected static async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> Rows(int from, int count)
    {
        for (var i = from; i < from + count; i++)
        {
            yield return Row(i);
        }

        await Task.CompletedTask;
    }

    protected static async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> Rows(params IReadOnlyDictionary<string, object?>[] rows)
    {
        foreach (var row in rows)
        {
            yield return row;
        }

        await Task.CompletedTask;
    }

    protected static async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> Failing(int afterRows, [EnumeratorCancellation] CancellationToken ct = default)
    {
        for (var i = 0; i < afterRows; i++)
        {
            yield return Row(i);
        }

        await Task.CompletedTask;
        throw new InvalidOperationException("the source failed");
    }

    protected static BinaryData Json(string json) => BinaryData.FromBytes(Encoding.UTF8.GetBytes(json));

    protected static async Task<List<T>> ToListAsync<T>(IAsyncEnumerable<T> source)
    {
        var list = new List<T>();
        await foreach (var item in source)
        {
            list.Add(item);
        }

        return list;
    }

    private static string Canonical(IReadOnlyDictionary<string, object?> row) =>
        string.Join("|", row.Select(kv => $"{kv.Key}={kv.Value}:{kv.Value?.GetType().Name}"));

    private static async Task<Exception> Record(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (Exception ex)
        {
            return ex;
        }

        throw new InvalidOperationException("The call was expected to fail.");
    }
}
