using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;

/// <summary>
/// The REAL <see cref="MigrationGuard"/> (data onboarding task 016, FR-19) for tests that construct one of its consumers by hand.
/// It is substituted only at its seam, the <see cref="IGenericEntityService"/> the batch status is read through. A row that names
/// no import batch makes no read, so <see cref="Native"/> keeps every existing test's behaviour.
/// </summary>
internal static class TestMigrationGuard
{
    /// <summary>A guard for native rows only: no batch status is answered (a read would return no row and fail closed).</summary>
    public static MigrationGuard Native() => Over(Mock.Of<IGenericEntityService>());

    /// <summary>A guard over <paramref name="entities"/> (the batch rows, and the guarded rows a job names by id).</summary>
    public static MigrationGuard Over(IGenericEntityService entities, TimeProvider? time = null) =>
        new(entities, NullLogger<MigrationGuard>.Instance, time ?? TimeProvider.System);

    /// <summary>
    /// Answers <c>sprk_importbatch</c> reads for <paramref name="batchId"/> with <paramref name="status"/> on
    /// <paramref name="entities"/> (an existing mock, so a consumer's own rows can be set up on the same double).
    /// </summary>
    public static Mock<T> WithBatch<T>(this Mock<T> entities, Guid batchId, ImportBatchStatus status)
        where T : class, IGenericEntityService
    {
        entities
            .Setup(e => e.RetrieveAsync(ImportBatchStore.EntityName, batchId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new Entity(ImportBatchStore.EntityName, batchId)
            {
                [ImportBatchStore.StatusColumn] = new OptionSetValue((int)status),
            });
        return entities;
    }

    /// <summary>
    /// Answers the guard's column probe (<see cref="IGenericEntityService.GetColumnMetadataAsync"/>) for <paramref name="table"/>:
    /// the table has exactly <paramref name="columns"/> (pass none for "task 012 is not applied here"). Without this setup the
    /// probe's read does not answer and the probe fails closed ("present"), as before the probe existed.
    /// </summary>
    public static Mock<T> WithColumns<T>(this Mock<T> entities, string table, params string[] columns)
        where T : class, IGenericEntityService
    {
        IReadOnlyDictionary<string, ColumnMetadata> metadata = columns.ToDictionary(
            c => c, c => new ColumnMetadata(c, null, null, null, null), StringComparer.OrdinalIgnoreCase);
        entities
            .Setup(e => e.GetColumnMetadataAsync(table, It.IsAny<CancellationToken>()))
            .ReturnsAsync(metadata);
        return entities;
    }
}
