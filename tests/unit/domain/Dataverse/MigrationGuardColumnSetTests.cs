using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// The column sets MigrationGuard depends on (spaarke-data-onboarding-r1 task 016, review F2). A consumer that does not select the
/// guard's columns sees every row as native, so the guard goes inert without any test of the consumer's decision failing. One
/// assertion per query builder the guard reads from, each pinned to <see cref="MigrationGuard.ColumnsFor"/> (the single list of
/// what the guard needs for a table) rather than to a copy of it:
/// the event list and its mapper, the document read (<c>GetDocumentAsync</c>, in <c>TolerantLandingReadTests</c>), the record
/// repair scan, and the email-archive link sweep candidate query. TodoGeneration Rules 2 and 5 are pinned in
/// <c>TodoGenerationServiceTests</c> and the bulk RAG indexer's <c>$select</c> in <c>BulkRagIndexingJobHandlerIndexRequestTests</c>
/// (each through its nearest seam: the query is built inside the rule / the handler).
/// </summary>
public sealed class MigrationGuardColumnSetTests
{
    private static readonly Guid Batch = Guid.Parse("01600000-0000-4000-8000-000000000b02");

    // ── event list (Rules 1 and 3 read it) ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void EventListSelect_SelectsTheGuardsColumns_InTheWebApiForm()
    {
        var list = DataverseWebApiService.EventListSelect.Split(',');
        var single = DataverseWebApiService.EventGetSelect.Split(',');

        // The guard's event columns are sprk_importbatch (a lookup: selected as _x_value) and sprk_source.
        list.Should().Contain(["_" + MigrationGuard.ImportBatchColumn + "_value", MigrationGuard.EventSourceColumn]);
        single.Should().Contain(["_" + MigrationGuard.ImportBatchColumn + "_value", MigrationGuard.EventSourceColumn]);
        MigrationGuard.ColumnsFor(MigrationGuard.EventTable).Should().BeEquivalentTo(
            [MigrationGuard.ImportBatchColumn, MigrationGuard.EventSourceColumn], "this test names the columns the guard reads for an event");
    }

    [Fact]
    public void MapToEventEntity_MapsTheBatch_AndTheSource_ThatTheGuardAsks()
    {
        using var doc = JsonDocument.Parse($$"""
            {"sprk_eventid":"{{Guid.NewGuid()}}","sprk_eventname":"Hearing","statecode":0,"statuscode":1,
             "sprk_source":4,"_sprk_importbatch_value":"{{Batch}}","createdon":"2026-12-01T09:30:00Z","modifiedon":"2026-12-01T09:30:00Z"}
            """);
        var data = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());

        var mapped = DataverseWebApiService.MapToEventEntity(data);

        mapped.ImportBatchId.Should().Be(Batch);
        mapped.Source.Should().Be(4);
    }

    // ── RecordRepairPassJob.BuildScanQuery ───────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_event")]
    [InlineData("sprk_document")]
    [InlineData("sprk_communication")]
    [InlineData("contact")]
    public void RecordRepairScan_OfALandingTable_SelectsTheGuardColumns(string table)
    {
        var query = RecordRepairPassJob.BuildScanQuery(
            table, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow, new HashSet<Guid>(), after: null, cap: 50,
            guardColumns: MigrationGuard.ColumnsFor(table));

        query.ColumnSet.Columns.Should().Contain(MigrationGuard.ColumnsFor(table));
        MigrationGuard.ColumnsFor(table).Should().Contain(MigrationGuard.ImportBatchColumn, "every landing table carries the batch");
    }

    [Fact]
    public void RecordRepairScan_OfSprkInvoice_SelectsTheBatchLookupOnly()
    {
        // Owner decision E-4 (2026-12-14): the invoice carries the batch lookup and nothing else (no source column, no content flag).
        MigrationGuard.ColumnsFor(MigrationGuard.InvoiceTable).Should().Equal(MigrationGuard.ImportBatchColumn);

        var query = RecordRepairPassJob.BuildScanQuery(
            MigrationGuard.InvoiceTable, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow, new HashSet<Guid>(), after: null, cap: 50,
            guardColumns: MigrationGuard.ColumnsFor(MigrationGuard.InvoiceTable));

        query.ColumnSet.Columns.Should().Contain(MigrationGuard.ImportBatchColumn)
            .And.NotContain([MigrationGuard.EventSourceColumn, MigrationGuard.ContentNotMigratedColumn],
                "selecting a column the invoice lacks fails the whole scan");
    }

    [Fact]
    public void RecordRepairScan_SelectsOnlyTheGuardColumnsItIsGiven()
    {
        // The pass hands in MigrationGuard.PresentColumnsForAsync(table): where task 012 is not applied that is empty.
        var query = RecordRepairPassJob.BuildScanQuery(
            "sprk_event", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow, new HashSet<Guid>(), after: null, cap: 50, guardColumns: []);

        query.ColumnSet.Columns.Should().NotContain([MigrationGuard.ImportBatchColumn, MigrationGuard.EventSourceColumn]);
        query.ColumnSet.Columns.Should().Contain(["sprk_eventid", "createdon", "createdby"], "the repair columns are always selected");
    }

    [Fact]
    public void RecordRepairScan_OfANonLandingTable_SelectsNoGuardColumn()
    {
        var query = RecordRepairPassJob.BuildScanQuery(
            "sprk_externalidentifier", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow, new HashSet<Guid>(), after: null, cap: 50,
            guardColumns: MigrationGuard.ColumnsFor("sprk_externalidentifier"));

        query.ColumnSet.Columns.Should().NotContain(MigrationGuard.ImportBatchColumn,
            "a column the table lacks fails the read (sprk_externalidentifier left R1, Q-O5)");
    }

    // ── EmailArchiveCommunicationLinkSweepJob.BuildCandidateQuery ────────────────────────────────────────────────

    [Fact]
    public void EmailArchiveCandidateQuery_SelectsTheDocumentGuardColumn()
    {
        var query = EmailArchiveCommunicationLinkSweepJob.BuildCandidateQuery(
            after: null, take: 25, guardColumns: MigrationGuard.ColumnsFor(MigrationGuard.DocumentTable));

        query.EntityName.Should().Be(MigrationGuard.DocumentTable);
        query.ColumnSet.Columns.Should().NotContain(MigrationGuard.ContentNotMigratedColumn);
        query.ColumnSet.Columns.Should().Contain(MigrationGuard.ImportBatchColumn,
            "the sweep asks the guard per archive; content-not-migrated is not asked (it links, it does not profile or index)");
    }
}
