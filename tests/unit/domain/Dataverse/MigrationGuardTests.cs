using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.Auth.Finance;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// <see cref="MigrationGuard"/> (spaarke-data-onboarding-r1 task 016, FR-19, design §8.4 / §9.3): every status but Released and Rolled back
/// (owner decision 2026-12-14) suppresses a row of its batch (Baselining 100000010 and Failed included); a migrated event stays suppressed after release; a row with no batch
/// makes no read; an unreadable status fails closed with a stable code and is not cached; Released and Rolled back are cached for the process,
/// any other status for at most 60 seconds; task 061's check-only bypass; the document "content not migrated" rule.
/// The seam is <see cref="IGenericEntityService"/> (the batch row), substituted with Moq; time is a <see cref="FakeTimeProvider"/>.
/// </summary>
public sealed class MigrationGuardTests
{
    private static readonly Guid Batch = Guid.Parse("01600000-0000-4000-8000-000000000016");

    private readonly Mock<IGenericEntityService> _entities = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 13, 9, 0, 0, TimeSpan.Zero));
    private readonly CapturingLogger<MigrationGuard> _log = new();

    private MigrationGuard Guard() => new(_entities.Object, _log, _time);

    private int BatchReads => _entities.Invocations.Count(i => i.Method.Name == nameof(IGenericEntityService.RetrieveAsync));

    private void BatchIs(ImportBatchStatus status, bool withPerson = true) => _entities.WithBatch(Batch, status, withPerson);

    private void BatchRowIs(Entity row) => _entities
        .Setup(e => e.RetrieveAsync(ImportBatchStore.EntityName, Batch, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync(row);

    private static MigrationGuardRow Matter(Guid? batch) => new("sprk_matter", batch);

    [Theory]
    [InlineData(ImportBatchStatus.Draft)]
    [InlineData(ImportBatchStatus.Staged)]
    [InlineData(ImportBatchStatus.Validated)]
    [InlineData(ImportBatchStatus.Approved)]
    [InlineData(ImportBatchStatus.Loading)]
    [InlineData(ImportBatchStatus.Loaded)]
    [InlineData(ImportBatchStatus.Verified)]
    [InlineData(ImportBatchStatus.Baselining)]
    [InlineData(ImportBatchStatus.Failed)]
    public async Task ARowOfABatchThatIsNotReleasedOrRolledBack_IsSuppressed(ImportBatchStatus status)
    {
        BatchIs(status);

        var answer = await Guard().GetSuppressionAsync(Matter(Batch));

        answer.IsSuppressed.Should().BeTrue();
        answer.ReasonCode.Should().Be(MigrationGuard.ReasonUnreleasedBatch);
        (await Guard().IsSuppressedAsync(Batch)).Should().BeTrue("the batch-level answer agrees");
    }

    [Fact]
    public void Baselining_IsTask011sValue()
    {
        ((int)ImportBatchStatus.Baselining).Should().Be(100000010);
        ((int)ImportBatchStatus.Released).Should().Be(100000007);
    }

    [Fact]
    public async Task ARowOfAReleasedBatch_IsNotSuppressed()
    {
        BatchIs(ImportBatchStatus.Released);

        var answer = await Guard().GetSuppressionAsync(Matter(Batch));

        answer.Should().Be(MigrationSuppression.None);
    }

    // Owner decision 2026-12-14: a rolled-back batch counts like a released one. Its surviving rows are native rows.
    [Fact]
    public async Task ARowOfARolledBackBatch_IsNotSuppressed()
    {
        BatchIs(ImportBatchStatus.RolledBack);
        var guard = Guard();

        (await guard.GetSuppressionAsync(Matter(Batch))).Should().Be(MigrationSuppression.None);
        (await guard.IsSuppressedAsync(Batch)).Should().BeFalse("the batch-level answer agrees");
    }

    // uac-r2 2026-12-25: a status ends the suppression only together with the person who made that move.
    [Theory]
    [InlineData(ImportBatchStatus.Released)]
    [InlineData(ImportBatchStatus.RolledBack)]
    public async Task ABatchWhoseStatusNamesNoPerson_IsSuppressed_AndLoggedWithItsOwnCode(ImportBatchStatus status)
    {
        BatchIs(status, withPerson: false);
        var guard = Guard();

        var answer = await guard.GetSuppressionAsync(Matter(Batch));

        answer.Should().Be(new MigrationSuppression(true, MigrationGuard.ReasonPersonMissing));
        (await guard.IsSuppressedAsync(Batch)).Should().BeTrue("the batch-level answer agrees");
        _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains(MigrationGuard.BatchPersonMissingCode)
                                                 && e.Message.Contains(Batch.ToString()));
        _log.Entries.Should().NotContain(e => e.Message.Contains(MigrationGuard.BatchUnreadableCode));
    }

    // Each status reads its own person column: the other move's person does not stand in for it.
    [Theory]
    [InlineData(ImportBatchStatus.Released, ImportBatchStore.RolledBackByColumn)]
    [InlineData(ImportBatchStatus.RolledBack, ImportBatchStore.ReleasedByColumn)]
    public async Task ThePersonOfTheOtherMove_DoesNotEndTheSuppression(ImportBatchStatus status, string otherColumn)
    {
        var row = TestMigrationGuard.BatchRow(Batch, status, withPerson: false);
        row[otherColumn] = new EntityReference("systemuser", TestMigrationGuard.Person);
        BatchRowIs(row);

        (await Guard().GetSuppressionAsync(Matter(Batch))).ReasonCode.Should().Be(MigrationGuard.ReasonPersonMissing);
    }

    public static TheoryData<object?> UnreadablePersons() => new()
    {
        null, "someone", TestMigrationGuard.Person, new EntityReference("systemuser", Guid.Empty), new EntityReference("team", TestMigrationGuard.Person),
    };

    [Theory]
    [MemberData(nameof(UnreadablePersons))]
    public async Task APersonThatCannotBeRead_KeepsTheSuppression(object? held)
    {
        foreach (var status in new[] { ImportBatchStatus.Released, ImportBatchStatus.RolledBack })
        {
            var row = TestMigrationGuard.BatchRow(Batch, status, withPerson: false);
            row[ImportBatchStore.PersonColumnFor(status)!] = held;
            BatchRowIs(row);

            (await Guard().GetSuppressionAsync(Matter(Batch))).ReasonCode.Should().Be(MigrationGuard.ReasonPersonMissing);
        }
    }

    [Fact]
    public async Task AMissingPerson_IsNotCachedForTheProcess()
    {
        BatchIs(ImportBatchStatus.Released, withPerson: false);
        var guard = Guard();

        (await guard.GetSuppressionAsync(Matter(Batch))).IsSuppressed.Should().BeTrue();
        BatchIs(ImportBatchStatus.Released);

        _time.Advance(TimeSpan.FromSeconds(59));
        (await guard.GetSuppressionAsync(Matter(Batch))).ReasonCode.Should().Be(MigrationGuard.ReasonPersonMissing, "still within the cache window");
        BatchReads.Should().Be(1);
        _time.Advance(TimeSpan.FromSeconds(2));
        (await guard.GetSuppressionAsync(Matter(Batch))).IsSuppressed.Should().BeFalse();
        BatchReads.Should().Be(2);
    }

    [Fact]
    public async Task TheStatusAndBothPersons_ComeFromOneRead()
    {
        BatchIs(ImportBatchStatus.Released);

        await Guard().GetSuppressionAsync(Matter(Batch));

        BatchReads.Should().Be(1);
        _entities.Verify(e => e.RetrieveAsync(ImportBatchStore.EntityName, Batch,
            It.Is<string[]>(c => c.SequenceEqual(new[] { "sprk_batchstatus", "sprk_releasedby", "sprk_rolledbackby" })), It.IsAny<CancellationToken>()), Times.Once);
    }

    // A rollback after the release: a process that saw the release keeps its answer, and one that reads the batch afterwards needs the
    // person of the rollback. The person of the release, still on the row, does not stand in for it.
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, MigrationGuard.ReasonPersonMissing)]
    public async Task ARollbackAfterRelease_IsReadWithItsOwnPerson(bool withPerson, string? reason)
    {
        BatchIs(ImportBatchStatus.Released);
        var sawTheRelease = Guard();
        (await sawTheRelease.GetSuppressionAsync(Matter(Batch))).IsSuppressed.Should().BeFalse();

        var row = TestMigrationGuard.BatchRow(Batch, ImportBatchStatus.RolledBack, withPerson);
        row[ImportBatchStore.ReleasedByColumn] = new EntityReference("systemuser", TestMigrationGuard.Person);
        BatchRowIs(row);

        (await sawTheRelease.GetSuppressionAsync(Matter(Batch))).IsSuppressed.Should().BeFalse("Released is cached for the process");
        (await Guard().GetSuppressionAsync(Matter(Batch))).ReasonCode.Should().Be(reason);
    }

    // Where the batch table, its status or a person column does not exist, the batch read faults: the row stays suppressed as unreadable
    // and nothing is cached. (Where the landing lookup does not exist, no batch is read: GetRowSuppression_WhereTask012sColumnsAreAbsent.)
    [Theory]
    [InlineData("sprk_batchstatus")]
    [InlineData("sprk_releasedby")]
    [InlineData("sprk_rolledbackby")]
    [InlineData(null)]
    public async Task WhereTheBatchTableOrAColumnDoesNotExist_ARowThatNamesABatchStaysSuppressed(string? absentColumn)
    {
        _entities
            .Setup(e => e.RetrieveAsync(ImportBatchStore.EntityName, Batch,
                It.Is<string[]>(c => absentColumn == null || c.Contains(absentColumn)), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("the schema is not applied"));
        var guard = Guard();

        (await guard.GetSuppressionAsync(Matter(Batch))).ReasonCode.Should().Be(MigrationGuard.ReasonBatchUnreadable);
        (await guard.GetSuppressionAsync(Matter(Batch))).ReasonCode.Should().Be(MigrationGuard.ReasonBatchUnreadable);
        (await guard.GetSuppressionAsync(Matter(null))).IsSuppressed.Should().BeFalse("a native row reads no batch");

        BatchReads.Should().Be(2);
    }

    [Fact]
    public async Task RolledBackIsCachedForTheProcess_LikeReleased()
    {
        BatchIs(ImportBatchStatus.RolledBack);
        var guard = Guard();

        await guard.GetSuppressionAsync(Matter(Batch));
        _time.Advance(TimeSpan.FromDays(30));
        (await guard.GetSuppressionAsync(Matter(Batch))).IsSuppressed.Should().BeFalse();

        BatchReads.Should().Be(1);
    }

    [Fact]
    public async Task AMigratedEvent_OfARolledBackBatch_StaysSuppressed()
    {
        BatchIs(ImportBatchStatus.RolledBack);
        var guard = Guard();

        var migrated = await guard.GetSuppressionAsync(new MigrationGuardRow("sprk_event", Batch, EventSource: 4));
        var native = await guard.GetSuppressionAsync(new MigrationGuardRow("sprk_event", Batch, EventSource: 0));

        migrated.ReasonCode.Should().Be(MigrationGuard.ReasonMigratedEvent);
        native.IsSuppressed.Should().BeFalse();
    }

    // Failed is not final (Failed to Loading resumes a load) and rows may have landed, so it stays suppressed on the 60 s cache:
    // a resumed batch's later status is read within a minute.
    [Fact]
    public async Task AFailedBatch_IsSuppressed_AndCachedForAtMost60Seconds()
    {
        BatchIs(ImportBatchStatus.Failed);
        var guard = Guard();

        (await guard.GetSuppressionAsync(Matter(Batch))).IsSuppressed.Should().BeTrue();
        BatchIs(ImportBatchStatus.Released);

        _time.Advance(TimeSpan.FromSeconds(59));
        (await guard.GetSuppressionAsync(Matter(Batch))).IsSuppressed.Should().BeTrue("still within the cache window");
        _time.Advance(TimeSpan.FromSeconds(2));
        (await guard.GetSuppressionAsync(Matter(Batch))).IsSuppressed.Should().BeFalse();
        BatchReads.Should().Be(2);
    }

    [Fact]
    public async Task AMigratedEvent_StaysSuppressedAfterRelease()
    {
        BatchIs(ImportBatchStatus.Released);
        var guard = Guard();

        var migrated = await guard.GetSuppressionAsync(new MigrationGuardRow("sprk_event", Batch, EventSource: 4));
        var native = await guard.GetSuppressionAsync(new MigrationGuardRow("sprk_event", Batch, EventSource: 0));

        migrated.IsSuppressed.Should().BeTrue();
        migrated.ReasonCode.Should().Be(MigrationGuard.ReasonMigratedEvent);
        native.IsSuppressed.Should().BeFalse("an imported event that is not history fires once its batch is released");
    }

    [Fact]
    public async Task AMigratedEventWithNoBatch_IsSuppressed()
    {
        var answer = await Guard().GetSuppressionAsync(new MigrationGuardRow("sprk_event", null, EventSource: 4));

        answer.ReasonCode.Should().Be(MigrationGuard.ReasonMigratedEvent);
        BatchReads.Should().Be(0);
    }

    [Fact]
    public async Task ARowWithNoBatch_IsNotSuppressed_AndNothingIsRead()
    {
        var guard = Guard();

        (await guard.GetSuppressionAsync(Matter(null))).IsSuppressed.Should().BeFalse();
        (await guard.GetSuppressionAsync(Matter(Guid.Empty))).IsSuppressed.Should().BeFalse();
        (await guard.IsSuppressedAsync(new Entity("sprk_matter", Guid.NewGuid()))).Should().BeFalse();

        BatchReads.Should().Be(0);
    }

    [Fact]
    public async Task AStatusReadThatThrows_Suppresses_LogsTheCode_AndIsNotCached()
    {
        _entities
            .Setup(e => e.RetrieveAsync(ImportBatchStore.EntityName, Batch, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("dataverse is slow"));
        var guard = Guard();

        var first = await guard.GetSuppressionAsync(Matter(Batch));
        var second = await guard.GetSuppressionAsync(Matter(Batch));

        first.IsSuppressed.Should().BeTrue();
        first.ReasonCode.Should().Be(MigrationGuard.ReasonBatchUnreadable);
        second.IsSuppressed.Should().BeTrue();
        BatchReads.Should().Be(2, "a failed read is not cached: the next row asks again");
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(MigrationGuard.BatchUnreadableCode)
                                           && e.Message.Contains(Batch.ToString()) && e.Message.Contains(nameof(TimeoutException)));
        _log.Entries.Should().NotContain(e => e.Message.Contains("dataverse is slow"), "only ids, the code and the exception type are logged");
    }

    [Fact]
    public async Task AnUnknownStoredStatus_Suppresses()
    {
        _entities
            .Setup(e => e.RetrieveAsync(ImportBatchStore.EntityName, Batch, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity(ImportBatchStore.EntityName, Batch) { [ImportBatchStore.StatusColumn] = new OptionSetValue(42) });

        var answer = await Guard().GetSuppressionAsync(Matter(Batch));

        answer.ReasonCode.Should().Be(MigrationGuard.ReasonBatchUnreadable);
    }

    [Fact]
    public async Task AnUnreleasedStatus_IsCachedForAtMost60Seconds_SoAReleaseIsSeen()
    {
        BatchIs(ImportBatchStatus.Verified);
        var guard = Guard();

        (await guard.GetSuppressionAsync(Matter(Batch))).IsSuppressed.Should().BeTrue();
        BatchIs(ImportBatchStatus.Released);

        _time.Advance(TimeSpan.FromSeconds(59));
        (await guard.GetSuppressionAsync(Matter(Batch))).IsSuppressed.Should().BeTrue("still within the cache window");
        BatchReads.Should().Be(1);

        _time.Advance(TimeSpan.FromSeconds(2));
        (await guard.GetSuppressionAsync(Matter(Batch))).IsSuppressed.Should().BeFalse("the release is read after 60 seconds");
        BatchReads.Should().Be(2);
    }

    [Fact]
    public async Task ReleasedIsCachedForTheProcess()
    {
        BatchIs(ImportBatchStatus.Released);
        var guard = Guard();

        await guard.GetSuppressionAsync(Matter(Batch));
        _time.Advance(TimeSpan.FromDays(30));
        await guard.GetSuppressionAsync(Matter(Batch));

        BatchReads.Should().Be(1);
    }

    [Fact]
    public async Task TheCheckOnlyBypass_LiftsSuppressionForThatBatchOnly()
    {
        var other = Guid.NewGuid();
        BatchIs(ImportBatchStatus.Verified);
        _entities.WithBatch(other, ImportBatchStatus.Verified);
        var guard = Guard();

        (await guard.GetSuppressionAsync(Matter(Batch), checkOnlyBatchId: Batch)).IsSuppressed.Should().BeFalse();
        (await guard.GetSuppressionAsync(Matter(other), checkOnlyBatchId: Batch)).IsSuppressed.Should().BeTrue();
        (await guard.GetSuppressionAsync(Matter(Batch))).IsSuppressed.Should().BeTrue("without the bypass the batch is suppressed");
    }

    [Fact]
    public async Task ADocumentWhoseContentWasNotMigrated_IsSuppressedForTheContentPipeline_EvenWhenReleased()
    {
        BatchIs(ImportBatchStatus.Released);
        var guard = Guard();
        var document = new MigrationGuardRow("sprk_document", Batch, ContentNotMigrated: true);

        var content = await guard.GetContentSuppressionAsync(document);
        var record = await guard.GetSuppressionAsync(document);

        content.IsSuppressed.Should().BeTrue();
        content.ReasonCode.Should().Be(MigrationGuard.ReasonContentNotMigrated);
        record.IsSuppressed.Should().BeFalse("the record itself is released; only its (absent) content is never processed");
        (await guard.GetContentSuppressionAsync(new MigrationGuardRow("sprk_document", Batch))).IsSuppressed.Should().BeFalse();
    }

    [Fact]
    public async Task GetRowSuppression_ReadsTheGuardColumnsOfTheNamedRow()
    {
        var documentId = Guid.NewGuid();
        BatchIs(ImportBatchStatus.Loaded);
        _entities
            .Setup(e => e.RetrieveAsync("sprk_document", documentId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_document", documentId) { [MigrationGuard.ImportBatchColumn] = new EntityReference(ImportBatchStore.EntityName, Batch) });

        var answer = await Guard().GetRowSuppressionAsync("sprk_document", documentId, forContent: true);

        answer.ReasonCode.Should().Be(MigrationGuard.ReasonUnreleasedBatch);
        _entities.Verify(e => e.RetrieveAsync("sprk_document", documentId,
            It.Is<string[]>(c => c.SequenceEqual(MigrationGuard.ColumnsFor("sprk_document"))), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetRowSuppression_ReadsNothingForATableWithoutLandingColumns()
    {
        var answer = await Guard().GetRowSuppressionAsync("sprk_billingevent", Guid.NewGuid(), forContent: false);

        answer.IsSuppressed.Should().BeFalse();
        BatchReads.Should().Be(0);
    }

    // Owner decision 2026-12-14 (reads are tolerant, so the BFF may deploy before task 012): where task 012's columns are absent the
    // guard reads no row and suppresses nothing. Before this, the retrieve named both columns and faulted on every RAG index job.
    [Fact]
    public async Task GetRowSuppression_WhereTask012sColumnsAreAbsent_ReadsNoRow_AndIsNotSuppressed()
    {
        var documentId = Guid.NewGuid();
        BatchIs(ImportBatchStatus.Loaded);
        _entities.WithColumns("sprk_document"); // the table has neither column
        _entities
            .Setup(e => e.RetrieveAsync("sprk_document", documentId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("'sprk_document' entity doesn't contain attribute with Name = 'sprk_importbatch'"));

        var answer = await Guard().GetRowSuppressionAsync("sprk_document", documentId, forContent: true);

        answer.Should().Be(MigrationSuppression.None);
        BatchReads.Should().Be(0, "no column to read, so neither the row nor a batch is read");
    }

    [Fact]
    public async Task GetRowSuppression_SelectsOnlyTheGuardColumnsThatExist()
    {
        var documentId = Guid.NewGuid();
        BatchIs(ImportBatchStatus.Loaded);
        _entities.WithColumns("sprk_document", MigrationGuard.ImportBatchColumn); // the flag is absent, the lookup present
        _entities
            .Setup(e => e.RetrieveAsync("sprk_document", documentId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_document", documentId) { [MigrationGuard.ImportBatchColumn] = new EntityReference(ImportBatchStore.EntityName, Batch) });

        var answer = await Guard().GetRowSuppressionAsync("sprk_document", documentId, forContent: true);

        answer.ReasonCode.Should().Be(MigrationGuard.ReasonUnreleasedBatch);
        _entities.Verify(e => e.RetrieveAsync("sprk_document", documentId,
            It.Is<string[]>(c => c.SequenceEqual(new[] { MigrationGuard.ImportBatchColumn })), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetRowSuppression_WhenTheColumnsExist_ReadsBoth_Unchanged()
    {
        var documentId = Guid.NewGuid();
        BatchIs(ImportBatchStatus.Loaded);
        _entities.WithColumns("sprk_document", MigrationGuard.ImportBatchColumn, MigrationGuard.ContentNotMigratedColumn);
        _entities
            .Setup(e => e.RetrieveAsync("sprk_document", documentId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_document", documentId) { [MigrationGuard.ImportBatchColumn] = new EntityReference(ImportBatchStore.EntityName, Batch) });
        var guard = Guard();

        (await guard.GetRowSuppressionAsync("sprk_document", documentId, forContent: true)).ReasonCode.Should().Be(MigrationGuard.ReasonUnreleasedBatch);
        await guard.GetRowSuppressionAsync("sprk_document", documentId, forContent: true);

        _entities.Verify(e => e.RetrieveAsync("sprk_document", documentId,
            It.Is<string[]>(c => c.SequenceEqual(MigrationGuard.ColumnsFor("sprk_document"))), It.IsAny<CancellationToken>()), Times.Exactly(2));
        _entities.Verify(e => e.GetColumnMetadataAsync("sprk_document", It.IsAny<CancellationToken>()), Times.Exactly(2),
            "one metadata read per column, then remembered for the process (a present column is not removed)");
    }

    // E-4 (owner decision 2026-12-14): sprk_invoice carries the batch lookup only. The guard never asks an invoice for sprk_source or
    // sprk_contentnotmigrated, which task 012 does not create there.
    [Fact]
    public async Task AnInvoice_IsGuardedOnItsBatchLookupOnly()
    {
        var invoiceId = Guid.NewGuid();
        BatchIs(ImportBatchStatus.Verified);
        _entities.WithColumns(MigrationGuard.InvoiceTable, MigrationGuard.ImportBatchColumn);
        _entities
            .Setup(e => e.RetrieveAsync(MigrationGuard.InvoiceTable, invoiceId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity(MigrationGuard.InvoiceTable, invoiceId) { [MigrationGuard.ImportBatchColumn] = new EntityReference(ImportBatchStore.EntityName, Batch) });

        var answer = await Guard().GetRowSuppressionAsync(MigrationGuard.InvoiceTable, invoiceId, forContent: false);

        answer.ReasonCode.Should().Be(MigrationGuard.ReasonUnreleasedBatch);
        _entities.Verify(e => e.RetrieveAsync(MigrationGuard.InvoiceTable, invoiceId,
            It.Is<string[]>(c => c.SequenceEqual(new[] { MigrationGuard.ImportBatchColumn })), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void ColumnsFor_NamesTheLandingColumnsOfEachTable_AndNoneElsewhere()
    {
        MigrationGuard.ColumnsFor("sprk_matter").Should().Equal("sprk_importbatch");
        MigrationGuard.ColumnsFor("sprk_event").Should().Equal("sprk_importbatch", "sprk_source");
        MigrationGuard.ColumnsFor("sprk_document").Should().Equal("sprk_importbatch", "sprk_contentnotmigrated");
        MigrationGuard.ColumnsFor("sprk_invoice").Should().Equal(new[] { "sprk_importbatch" }, "E-4: the batch lookup only, no source or content columns");
        MigrationGuard.LandingTables.Should().Contain("sprk_invoice");
        MigrationGuard.ColumnsFor("sprk_externalidentifier").Should().BeEmpty("the owner dropped it from R1 (Q-O5)");
        MigrationGuard.LandingTables.Should().NotContain("sprk_externalidentifier");
        MigrationGuard.ColumnsFor("sprk_todo").Should().BeEmpty();
    }

    // sprk_externalidentifier left R1 (Q-O5). The repair pass still sweeps it (it is a registry table) but must not select
    // sprk_importbatch there: the column is not created on it.
    [Theory]
    [InlineData("sprk_externalidentifier", false)]
    [InlineData("sprk_matter", true)]
    public void TheRepairPassScanQuery_SelectsTheImportBatchColumn_OnlyOnLandingTables(string table, bool selected)
    {
        var query = RecordRepairPassJob.BuildScanQuery(
            table, _time.GetUtcNow().AddDays(-1), _time.GetUtcNow(), new HashSet<Guid>(), after: null, cap: 100,
            guardColumns: MigrationGuard.ColumnsFor(table));

        query.ColumnSet.Columns.Contains("sprk_importbatch").Should().Be(selected);
    }

    // ── a flag without a batch: its own reason code ──────────────────────────────────────────────────────────────

    // The two flags, each asked the way its consumers ask it. The answer is "held back" in every case; only the code differs.
    [Theory]
    [InlineData("sprk_event", true, true, MigrationGuard.ReasonMigratedEvent)]
    [InlineData("sprk_event", false, true, MigrationGuard.ReasonFlagWithoutBatch)]
    [InlineData("sprk_event", false, false, MigrationGuard.ReasonMigratedEvent)]
    [InlineData("sprk_document", true, true, MigrationGuard.ReasonContentNotMigrated)]
    [InlineData("sprk_document", false, true, MigrationGuard.ReasonFlagWithoutBatch)]
    [InlineData("sprk_document", false, false, MigrationGuard.ReasonContentNotMigrated)]
    public async Task AFlaggedRow_IsHeldBack_UnderItsOwnCodeOnlyWhenTheBatchColumnWasReadAndIsEmpty(
        string table, bool withBatch, bool batchColumnRead, string expected)
    {
        BatchIs(ImportBatchStatus.Released);
        var row = new Entity(table, Guid.NewGuid())
        {
            [MigrationGuard.EventSourceColumn] = new OptionSetValue(4),
            [MigrationGuard.ContentNotMigratedColumn] = true,
        };
        if (withBatch)
        {
            row[MigrationGuard.ImportBatchColumn] = new EntityReference(ImportBatchStore.EntityName, Batch);
        }

        var facts = MigrationGuardRow.From(row, table, batchColumnRead ? MigrationGuard.ColumnsFor(table) : ["sprk_name"]);
        var answer = table == MigrationGuard.DocumentTable
            ? await Guard().GetContentSuppressionAsync(facts)
            : await Guard().GetSuppressionAsync(facts);

        answer.IsSuppressed.Should().BeTrue();
        answer.ReasonCode.Should().Be(expected);
    }

    [Fact]
    public async Task ABatchLookupThatHoldsNoUsableValue_IsNotReadAsEmpty()
    {
        var row = new Entity("sprk_event", Guid.NewGuid())
        {
            [MigrationGuard.EventSourceColumn] = new OptionSetValue(4),
            [MigrationGuard.ImportBatchColumn] = "not a lookup",
        };

        var answer = await Guard().GetSuppressionAsync(MigrationGuardRow.From(row, "sprk_event", MigrationGuard.ColumnsFor("sprk_event")));

        answer.ReasonCode.Should().Be(MigrationGuard.ReasonMigratedEvent);
    }

    [Fact]
    public async Task ARowWithNoFlagAndNoBatch_IsNotHeldBack_WhenTheBatchColumnWasRead()
    {
        var facts = MigrationGuardRow.From(new Entity("sprk_document", Guid.NewGuid()), "sprk_document", MigrationGuard.ColumnsFor("sprk_document"));

        (await Guard().GetContentSuppressionAsync(facts)).IsSuppressed.Should().BeFalse();
    }

    [Theory]
    [InlineData("sprk_event", false, "sprk_source", 4)]
    [InlineData("sprk_document", true, "sprk_contentnotmigrated", true)]
    public async Task CountFlaggedWithoutBatch_AsksDataverseForTheCountOnly(string table, bool forContent, string flag, object value)
    {
        QueryExpression? asked = null;
        _entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Callback<QueryExpression, CancellationToken>((q, _) => asked = q)
            .ReturnsAsync(new EntityCollection { TotalRecordCount = 7 });
        var selection = new QueryExpression(table);
        selection.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);

        var count = await Guard().CountFlaggedWithoutBatchAsync(selection, MigrationGuard.ColumnsFor(table), forContent);

        count.Should().Be(7);
        asked!.PageInfo.ReturnTotalRecordCount.Should().BeTrue();
        asked.PageInfo.Count.Should().Be(1, "the rows themselves are not read");
        asked.TopCount.Should().BeNull("Dataverse refuses it together with a count");
        asked.Criteria.Conditions.Select(c => (c.AttributeName, c.Operator, c.Values.SingleOrDefault())).Should().Equal(
            ("statecode", ConditionOperator.Equal, 0),
            ("sprk_importbatch", ConditionOperator.Null, null),
            (flag, ConditionOperator.Equal, value));
    }

    [Fact]
    public async Task CountFlaggedWithoutBatch_PastDataversesLimit_IsTheLimit()
    {
        _entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection { TotalRecordCount = -1, TotalRecordCountLimitExceeded = true });

        (await Guard().CountFlaggedWithoutBatchAsync(new QueryExpression("sprk_event"), MigrationGuard.ColumnsFor("sprk_event"))).Should().Be(5000);
    }

    [Fact]
    public async Task CountFlaggedWithoutBatch_WhenItFails_IsNullAndLogged_AndACancelledOnePropagates()
    {
        _entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("secret"));

        (await Guard().CountFlaggedWithoutBatchAsync(new QueryExpression("sprk_event"), MigrationGuard.ColumnsFor("sprk_event"))).Should().BeNull();
        _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Which.Message.Should().Contain("sprk_event").And.NotContain("secret");

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        _entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ThrowsAsync(new OperationCanceledException());
        var act = () => Guard().CountFlaggedWithoutBatchAsync(new QueryExpression("sprk_event"), MigrationGuard.ColumnsFor("sprk_event"), ct: cancelled.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData("sprk_importbatch")]
    [InlineData("sprk_source")]
    [InlineData()]
    public async Task CountFlaggedWithoutBatch_WhereAColumnDoesNotExist_AsksNothing(params string[] present)
    {
        (await Guard().CountFlaggedWithoutBatchAsync(new QueryExpression("sprk_event"), present)).Should().BeNull();

        _entities.Invocations.Should().BeEmpty();
    }

    [Fact]
    public void From_ReadsTheFactsOfAnEntityRow()
    {
        var row = new Entity("sprk_event", Guid.NewGuid())
        {
            [MigrationGuard.ImportBatchColumn] = new EntityReference(ImportBatchStore.EntityName, Batch),
            [MigrationGuard.EventSourceColumn] = new OptionSetValue(4),
        };

        MigrationGuardRow.From(row).Should().Be(new MigrationGuardRow("sprk_event", Batch, 4));
    }
}
