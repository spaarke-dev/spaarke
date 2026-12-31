using FluentAssertions;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Staging;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Staging;

/// <summary>Blob names are built from typed parts only; anything else is refused before any I/O (task 019).</summary>
public class StagingPathsTests
{
    private static readonly Guid Batch = Guid.Parse("0a1b2c3d-4e5f-6071-8293-a4b5c6d7e8f9");

    [Fact]
    public void RowPart_BuildsTheDocumentedLayout()
    {
        StagingPaths.RowPart(Batch, StagingArea.Raw, "sprk_matter", 7)
            .Should().Be("0a1b2c3d-4e5f-6071-8293-a4b5c6d7e8f9/raw/sprk_matter/00007.ndjson.gz");
        StagingPaths.RowPart(Batch, StagingArea.Mapped, "contact", 12345)
            .Should().Be("0a1b2c3d-4e5f-6071-8293-a4b5c6d7e8f9/mapped/contact/12345.ndjson.gz");
    }

    [Fact]
    public void Report_AndLedger_BuildTheDocumentedLayout()
    {
        StagingPaths.Report(Batch, StagingReportName.ValidationLatest).Should().Be("0a1b2c3d-4e5f-6071-8293-a4b5c6d7e8f9/reports/validation-latest.json");
        StagingPaths.Report(Batch, StagingReportName.ExtractRefusal).Should().Be("0a1b2c3d-4e5f-6071-8293-a4b5c6d7e8f9/reports/extract-refusal.json");
        StagingPaths.LedgerEntry(Batch, "sprk_event", "00003-9f2c").Should().Be("0a1b2c3d-4e5f-6071-8293-a4b5c6d7e8f9/ledger/sprk_event/00003-9f2c.json");
    }

    private const string Hash = "0123456789abcdef0123456789abcdeffedcba9876543210fedcba9876543210";

    [Fact]
    public void WhatIsNamedByItsHash_CarriesTheHash()
    {
        StagingPaths.ValidationReport(Batch, Hash).Should().Be($"0a1b2c3d-4e5f-6071-8293-a4b5c6d7e8f9/reports/validation-{Hash}.json");
        StagingPaths.RowsFile(Batch, Hash).Should().Be($"0a1b2c3d-4e5f-6071-8293-a4b5c6d7e8f9/reports/rows-{Hash}.csv");
        StagingPaths.DecisionTable(Hash, "sprk_matter").Should().Be("d0123456789abcdef0123456789abcdef_sprk_matter");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0123456789ABCDEF0123456789ABCDEFFEDCBA9876543210FEDCBA9876543210")]
    [InlineData("0123456789abcdef0123456789abcdeffedcba9876543210fedcba987654321")]
    [InlineData("0123456789abcdef0123456789abcdeffedcba9876543210fedcba98765432100")]
    [InlineData("0123456789abcdef0123456789abcdeffedcba9876543210fedcba9876543210\n")]
    [InlineData("../3456789abcdef0123456789abcdeffedcba9876543210fedcba9876543210")]
    public void AValueThatIsNoHash_NamesNothing(string? sha256)
    {
        foreach (var name in new Func<string>[]
                 {
                     () => StagingPaths.ValidationReport(Batch, sha256!),
                     () => StagingPaths.RowsFile(Batch, sha256!),
                     () => StagingPaths.DecisionTable(sha256!, "sprk_matter"),
                 })
        {
            name.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("sha256");
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("this_table_name_is_too_long_for")]
    public void DecisionTable_ATableThatGivesNoName_IsRefused(string table) =>
        FluentActions.Invoking(() => StagingPaths.DecisionTable(Hash, table)).Should().Throw<ArgumentException>();

    [Fact]
    public void MappedTable_NamesTheRunAndTheName()
    {
        var run = Guid.Parse("0a1b2c3d-4e5f-6071-8293-a4b5c6d7e8f9");

        var table = StagingPaths.MappedTable(run, "sprk_matter");

        table.Should().Be("m0a1b2c3d4e5f60718293a4b5c6d7e8f9_sprk_matter");
        StagingPaths.RowPart(Batch, StagingArea.Mapped, table, 0).Should().Contain($"/mapped/{table}/");
        StagingPaths.MappedTable(Guid.NewGuid(), "sprk_matter").Should().NotBe(table);
        StagingPaths.IsExtractTable(table).Should().BeFalse("a mapped table is not removed as a raw one");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Sprk_Matter")]
    [InlineData("a/b")]
    [InlineData("..")]
    [InlineData("matter\n")]
    public void MappedTable_ANameThatGivesNoTableName_IsRefusedWithoutEchoingIt(string? name)
    {
        var act = () => StagingPaths.MappedTable(Guid.NewGuid(), name!);

        act.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("name");
    }

    [Fact]
    public void MappedTable_WithoutARun_IsRefused()
    {
        var act = () => StagingPaths.MappedTable(Guid.Empty, "sprk_matter");

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void MappedTable_NameAtTheLengthLimit_IsAccepted_AndOneOver_IsRefused()
    {
        var run = Guid.NewGuid();

        StagingPaths.MappedTable(run, new string('x', 30)).Should().HaveLength(64);
        var act = () => StagingPaths.MappedTable(run, new string('x', 31));
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void MappedTable_EveryTableWithADescriptor_HasAName()
    {
        var tables = new TableDescriptorRegistry(TableDescriptorFile.Embedded(), RecordInvariants.Entries).Tables;

        tables.Should().NotBeEmpty().And.AllSatisfy(table =>
            FluentActions.Invoking(() => StagingPaths.MappedTable(Guid.NewGuid(), table)).Should().NotThrow());
    }

    [Fact]
    public void EveryReportName_HasAUniqueFileName()
    {
        var names = Enum.GetValues<StagingReportName>().Select(n => StagingPaths.Report(Batch, n)).ToList();

        names.Should().OnlyHaveUniqueItems().And.HaveCount(Enum.GetValues<StagingReportName>().Length);
    }

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("a")]
    [InlineData("a1_b2")]
    public void ValidTableNames_AreAccepted(string table)
    {
        StagingPaths.IsValidTable(table).Should().BeTrue();
        StagingPaths.RowPart(Batch, StagingArea.Raw, table, 1).Should().Contain($"/raw/{table}/");
    }

    [Theory]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("..")]
    [InlineData("a..b/../c")]
    [InlineData("Sprk_Matter")]
    [InlineData("MATTER")]
    [InlineData("1matter")]
    [InlineData("_matter")]
    [InlineData("a b")]
    [InlineData("a-b")]
    [InlineData("a.b")]
    [InlineData("matter\n")]
    [InlineData("mattér")]
    public void InvalidTableNames_AreRefused_ForEveryAddress(string table)
    {
        var rowPart = () => StagingPaths.RowPart(Batch, StagingArea.Raw, table, 1);
        var prefix = () => StagingPaths.RowsPrefix(Batch, StagingArea.Mapped, table);
        var ledger = () => StagingPaths.LedgerEntry(Batch, table, "chunk-1");
        var ledgerPrefix = () => StagingPaths.LedgerPrefix(Batch, table);

        rowPart.Should().Throw<ArgumentException>();
        prefix.Should().Throw<ArgumentException>();
        ledger.Should().Throw<ArgumentException>();
        ledgerPrefix.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void TableName_AtTheLengthLimit_IsAccepted_AndOneOver_IsRefused()
    {
        var max = "t" + new string('x', 63);
        var over = "t" + new string('x', 64);

        StagingPaths.IsValidTable(max).Should().BeTrue();
        var act = () => StagingPaths.RowPart(Batch, StagingArea.Raw, over, 1);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void TableName_Null_IsRefused()
    {
        var act = () => StagingPaths.RowPart(Batch, StagingArea.Raw, null!, 1);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void EmptyGuid_IsRefused_ForEveryAddress()
    {
        new Action[]
        {
            () => StagingPaths.RowPart(Guid.Empty, StagingArea.Raw, "t", 1),
            () => StagingPaths.AreaPrefix(Guid.Empty, StagingArea.Raw),
            () => StagingPaths.Report(Guid.Empty, StagingReportName.Load),
            () => StagingPaths.ValidationReport(Guid.Empty, Hash),
            () => StagingPaths.RowsFile(Guid.Empty, Hash),
            () => StagingPaths.LedgerEntry(Guid.Empty, "t", "c"),
            () => StagingPaths.LedgerPrefix(Guid.Empty, "t"),
        }.Should().AllSatisfy(act => act.Should().Throw<ArgumentException>());
    }

    [Fact]
    public void UndefinedReportName_AndArea_AreRefused()
    {
        var report = () => StagingPaths.Report(Batch, (StagingReportName)99);
        var zero = () => StagingPaths.Report(Batch, 0);
        var area = () => StagingPaths.RowPart(Batch, (StagingArea)7, "t", 1);

        report.Should().Throw<ArgumentException>();
        zero.Should().Throw<ArgumentException>();
        area.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("A")]
    [InlineData("Chunk-1")]
    [InlineData("a/b")]
    [InlineData("..")]
    [InlineData("-a")]
    [InlineData("a b")]
    [InlineData("a.json")]
    public void InvalidChunkIds_AreRefused(string chunkId)
    {
        var act = () => StagingPaths.LedgerEntry(Batch, "t", chunkId);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ChunkId_AtTheLengthLimit_IsAccepted_AndOneOver_IsRefused()
    {
        StagingPaths.IsValidChunkId(new string('a', 80)).Should().BeTrue();
        StagingPaths.IsValidChunkId(new string('a', 81)).Should().BeFalse();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(100000)]
    [InlineData(int.MinValue)]
    public void PartOutsideFiveDigits_IsRefused(int part)
    {
        var act = () => StagingPaths.RowPart(Batch, StagingArea.Raw, "t", part);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Refusals_NeverEchoTheValue()
    {
        var act = () => StagingPaths.RowPart(Batch, StagingArea.Raw, "Acme/Corp", 1);

        act.Should().Throw<ArgumentException>().Which.Message.Should().NotContain("Acme");
    }
}
