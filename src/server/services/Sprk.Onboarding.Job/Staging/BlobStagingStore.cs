using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Azure;
using Azure.Core;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Sprk.Onboarding.Job.Staging;

/// <summary>
/// <see cref="IStagingStore"/> over one Blob container of the stamp storage account (spec FR-25, design §9.2). Rows are gzip NDJSON
/// parts; reports and ledger entries are small JSON blobs. Layout and names: <see cref="StagingPaths"/>.
/// </summary>
/// <remarks>
/// <para>Rules copied from the BFF's <c>IntakeEngineStaging</c> (the job cannot reference it, ADR-052): names are built from ids
/// only, a create-only write sends <c>If-None-Match: *</c>, and the container client is built on first use, so a stamp (or a stage)
/// with no staging configured starts normally. Authentication is the job's managed identity (ADR-028): no key, SAS or connection
/// string is accepted anywhere here.</para>
/// <para>A part is written to a temporary file while the rows stream in, then uploaded in one call, so a row source that fails
/// midway leaves no partial blob and an existing part is replaced atomically (or, without <c>overwrite</c>, untouched). A part is
/// therefore bounded by the temp disk: stages keep parts to a few hundred MB of compressed rows.</para>
/// <para>A text file goes through a temporary file as well: its hash, and so its name, is known once it is whole.</para>
/// <para>Logs carry batch id, area, table, part, counts, bytes and codes only (ADR-015, NFR-07).</para>
/// </remarks>
public sealed class BlobStagingStore : IStagingStore
{
    private const string GzipContentType = "application/gzip";
    private const string JsonContentType = "application/json";
    private const string CsvContentType = "text/csv; charset=utf-8";

    /// <summary>Blob metadata key holding the per-call upload id (letters only: a valid metadata name).</summary>
    internal const string UploadIdMetadataKey = "uploadid";

    private readonly Lazy<BlobContainerClient> _container;
    private readonly ILogger<BlobStagingStore> _logger;

    /// <summary>Production constructor: the job's managed-identity credential and the bound options; the client is built on first use.</summary>
    public BlobStagingStore(IOptions<StagingOptions> options, TokenCredential credential, ILogger<BlobStagingStore> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(credential);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _container = new Lazy<BlobContainerClient>(() =>
        {
            var value = options.Value;
            if (string.IsNullOrWhiteSpace(value.BlobEndpoint) || string.IsNullOrWhiteSpace(value.Container))
            {
                throw new InvalidOperationException("The staging Blob endpoint and container are not configured (Staging:BlobEndpoint, Staging:Container).");
            }

            var service = new BlobServiceClient(new Uri(value.BlobEndpoint.Trim()), credential);
            return service.GetBlobContainerClient(value.Container.Trim());
        });
    }

    /// <summary>Test constructor: a container client the test built (for example over Azurite).</summary>
    internal BlobStagingStore(BlobContainerClient container, ILogger<BlobStagingStore> logger)
    {
        ArgumentNullException.ThrowIfNull(container);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _container = new Lazy<BlobContainerClient>(container);
    }

    /// <summary>The staging container, where the source files lie too (<c>Sources.BlobSourceFiles</c> reads them through it).</summary>
    internal BlobContainerClient Container => _container.Value;

    // ---- rows ----

    public async Task<long> WriteRowsAsync(
        Guid batchId, StagingArea area, string table, int part,
        IAsyncEnumerable<IReadOnlyDictionary<string, object?>> rows,
        bool overwrite = false, CancellationToken ct = default)
    {
        var name = StagingPaths.RowPart(batchId, area, table, part);
        ArgumentNullException.ThrowIfNull(rows);

        var blob = _container.Value.GetBlockBlobClient(name);
        if (!overwrite && (await blob.ExistsAsync(ct).ConfigureAwait(false)).Value)
        {
            throw PartExists(batchId, area, table, part);
        }

        var temp = TemporaryFile();
        await using (temp.ConfigureAwait(false))
        {
            long count = 0;
            var gzip = new GZipStream(temp, CompressionLevel.Fastest, leaveOpen: true);
            await using (gzip.ConfigureAwait(false))
            {
                await foreach (var row in rows.WithCancellation(ct).ConfigureAwait(false))
                {
                    StagingRowCodec.WriteLine(gzip, row);
                    count++;
                }
            }

            await temp.FlushAsync(ct).ConfigureAwait(false);
            var bytes = temp.Length;
            temp.Position = 0;

            // A per-call id travels with the blob. The SDK may resend this upload after a lost response; the resend meets the blob the
            // first send created and gets 409/412. The same id on that blob proves it is OUR earlier send (the part is complete), any
            // other id is another writer's part.
            var uploadId = Guid.NewGuid().ToString("N");
            var options = new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = GzipContentType },
                Metadata = new Dictionary<string, string> { [UploadIdMetadataKey] = uploadId },
                Conditions = overwrite ? null : new BlobRequestConditions { IfNoneMatch = ETag.All },
            };

            try
            {
                await blob.UploadAsync(temp, options, ct).ConfigureAwait(false);
            }
            catch (RequestFailedException ex) when (IsAlreadyExists(ex))
            {
                if (!await IsOwnEarlierUploadAsync(blob, uploadId, ct).ConfigureAwait(false))
                {
                    // Lost a race with another writer of the same part: same outcome as the check above.
                    throw PartExists(batchId, area, table, part);
                }

                _logger.LogInformation(
                    "Staging part already stored by an earlier send of this write. BatchId={BatchId} Area={Area} Table={Table} Part={Part}",
                    batchId, area, table, part);
            }

            _logger.LogInformation(
                "Staging rows written. BatchId={BatchId} Area={Area} Table={Table} Part={Part} Rows={Rows} Bytes={Bytes} Overwrite={Overwrite}",
                batchId, area, table, part, count, bytes, overwrite);
            return count;
        }
    }

    public IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ReadRowsAsync(
        Guid batchId, StagingArea area, string table, int? part = null, CancellationToken ct = default)
    {
        // Validate now, not on the first MoveNext: a bad argument fails the call, before any I/O.
        var prefix = StagingPaths.RowsPrefix(batchId, area, table);
        string? singleName = null;
        if (part is { } p)
        {
            singleName = StagingPaths.RowPart(batchId, area, table, p);
        }

        return ReadRowsCore(batchId, area, table, prefix, singleName, ct);
    }

    private async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ReadRowsCore(
        Guid batchId, StagingArea area, string table, string prefix, string? singleName,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var names = new List<string>();
        if (singleName is not null)
        {
            names.Add(singleName);
        }
        else
        {
            await foreach (var item in _container.Value.GetBlobsAsync(BlobTraits.None, BlobStates.None, prefix, ct).ConfigureAwait(false))
            {
                // Only parts this store wrote (a stray blob under the prefix is ignored). Ordinal order is part order: five-digit numbers.
                if (item.Name.EndsWith(StagingPaths.RowPartSuffix, StringComparison.Ordinal))
                {
                    names.Add(item.Name);
                }
            }
        }

        foreach (var name in names)
        {
            var stream = await OpenReadOrNullAsync(name, ct).ConfigureAwait(false);
            if (stream is null)
            {
                continue;
            }

            long rows = 0;
            try
            {
                await using (stream.ConfigureAwait(false))
                {
                    using var gzip = new GZipStream(stream, CompressionMode.Decompress);
                    using var reader = new StreamReader(gzip, Encoding.UTF8);
                    while (await ReadLineOrThrowAsync(reader, batchId, area, table, ct).ConfigureAwait(false) is { } line)
                    {
                        if (line.Length == 0)
                        {
                            continue;
                        }

                        yield return ParseOrThrow(line, batchId, area, table);
                        rows++;
                    }
                }
            }
            finally
            {
                _logger.LogInformation(
                    "Staging rows read. BatchId={BatchId} Area={Area} Table={Table} Rows={Rows}",
                    batchId, area, table, rows);
            }
        }
    }

    public async Task<IReadOnlyList<string>> ListTablesAsync(Guid batchId, StagingArea area, CancellationToken ct = default)
    {
        var prefix = StagingPaths.AreaPrefix(batchId, area);
        var tables = new SortedSet<string>(StringComparer.Ordinal);
        await foreach (var item in _container.Value.GetBlobsByHierarchyAsync(BlobTraits.None, BlobStates.None, "/", prefix, ct).ConfigureAwait(false))
        {
            if (!item.IsPrefix)
            {
                continue;
            }

            var table = item.Prefix[prefix.Length..].TrimEnd('/');
            if (StagingPaths.IsValidTable(table))
            {
                tables.Add(table);
            }
        }

        _logger.LogInformation("Staging tables listed. BatchId={BatchId} Area={Area} Tables={Tables}", batchId, area, tables.Count);
        return tables.ToList();
    }

    public async Task RemoveRawTableAsync(Guid batchId, string table, CancellationToken ct = default)
    {
        var prefix = StagingPaths.RemovableTablePrefix(batchId, table);
        long parts = 0;
        await foreach (var item in _container.Value.GetBlobsAsync(BlobTraits.None, BlobStates.None, prefix, ct).ConfigureAwait(false))
        {
            await _container.Value.GetBlobClient(item.Name).DeleteIfExistsAsync(cancellationToken: ct).ConfigureAwait(false);
            parts++;
        }

        _logger.LogInformation("Staging raw table removed. BatchId={BatchId} Table={Table} Parts={Parts}", batchId, table, parts);
    }

    // ---- reports ----

    public async Task PutReportAsync(Guid batchId, StagingReportName name, BinaryData content, bool overwrite = false, CancellationToken ct = default)
    {
        var blobName = StagingPaths.Report(batchId, name);
        ArgumentNullException.ThrowIfNull(content);
        if (overwrite)
        {
            StagingPaths.ValidateReplaceable(name);
            await _container.Value.GetBlockBlobClient(blobName).UploadAsync(
                content.ToStream(), new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = JsonContentType } }, ct).ConfigureAwait(false);
            _logger.LogInformation("Staging report replaced. BatchId={BatchId} Report={Report} Bytes={Bytes}", batchId, name, content.ToMemory().Length);
            return;
        }

        var created = await CreateOnlyAsync(blobName, content, StagingErrorCodes.ReportExists,
            $"a report with different content is already stored. BatchId={batchId:D} Report={name}", ct).ConfigureAwait(false);
        _logger.LogInformation("Staging report put. BatchId={BatchId} Report={Report} Created={Created} Bytes={Bytes}",
            batchId, name, created, content.ToMemory().Length);
    }

    public async Task RemoveReportAsync(Guid batchId, StagingReportName name, CancellationToken ct = default)
    {
        var blobName = StagingPaths.RemovableReport(batchId, name);
        var removed = await _container.Value.GetBlobClient(blobName).DeleteIfExistsAsync(cancellationToken: ct).ConfigureAwait(false);
        _logger.LogInformation("Staging report removed. BatchId={BatchId} Report={Report} Existed={Existed}", batchId, name, removed.Value);
    }

    public async Task<BinaryData?> GetReportAsync(Guid batchId, StagingReportName name, CancellationToken ct = default)
    {
        var blobName = StagingPaths.Report(batchId, name);
        return await DownloadOrNullAsync(blobName, ct).ConfigureAwait(false);
    }

    public async Task<string> PutValidationReportAsync(Guid batchId, BinaryData content, CancellationToken ct = default)
    {
        StagingPaths.ValidateBatch(batchId);
        ArgumentNullException.ThrowIfNull(content);

        var sha256 = Convert.ToHexStringLower(SHA256.HashData(content.ToMemory().Span));
        var created = await CreateOnlyAsync(StagingPaths.ValidationReport(batchId, sha256), content, StagingErrorCodes.ReportExists,
            $"a validation report with different content is already stored. BatchId={batchId:D} Sha256={sha256}", ct).ConfigureAwait(false);
        _logger.LogInformation("Staging validation report put. BatchId={BatchId} Sha256={Sha256} Created={Created} Bytes={Bytes}",
            batchId, sha256, created, content.ToMemory().Length);
        return sha256;
    }

    public async Task<string> PutPairsFileAsync(Guid batchId, BinaryData content, CancellationToken ct = default)
    {
        StagingPaths.ValidateBatch(batchId);
        ArgumentNullException.ThrowIfNull(content);

        var sha256 = Convert.ToHexStringLower(SHA256.HashData(content.ToMemory().Span));
        var created = await CreateOnlyAsync(StagingPaths.PairsFile(batchId, sha256), content, StagingErrorCodes.ReportExists,
            $"a pairs file with different content is already stored. BatchId={batchId:D} Sha256={sha256}", ct).ConfigureAwait(false);
        _logger.LogInformation("Staging pairs file put. BatchId={BatchId} Sha256={Sha256} Created={Created} Bytes={Bytes}",
            batchId, sha256, created, content.ToMemory().Length);
        return sha256;
    }

    public async Task<StagedTextFile> PutTextFileAsync(Guid batchId, Func<Stream, CancellationToken, Task> write, CancellationToken ct = default)
    {
        StagingPaths.ValidateBatch(batchId);
        ArgumentNullException.ThrowIfNull(write);

        var temp = TemporaryFile();
        await using (temp.ConfigureAwait(false))
        {
            await write(temp, ct).ConfigureAwait(false);
            await temp.FlushAsync(ct).ConfigureAwait(false);
            temp.Position = 0;
            var sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(temp, ct).ConfigureAwait(false));
            var bytes = temp.Length;
            temp.Position = 0;

            var blobName = StagingPaths.RowsFile(batchId, sha256);
            var created = true;
            try
            {
                await _container.Value.GetBlockBlobClient(blobName).UploadAsync(
                    temp,
                    new BlobUploadOptions
                    {
                        HttpHeaders = new BlobHttpHeaders { ContentType = CsvContentType },
                        Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All },
                    },
                    ct).ConfigureAwait(false);
            }
            catch (RequestFailedException ex) when (IsAlreadyExists(ex))
            {
                created = false;
                if (await HashOfAsync(blobName, ct).ConfigureAwait(false) != sha256)
                {
                    throw new StagingException(StagingErrorCodes.ReportExists,
                        $"{StagingErrorCodes.ReportExists}: a text file with different content is already stored. BatchId={batchId:D} Sha256={sha256}");
                }
            }

            _logger.LogInformation("Staging text file put. BatchId={BatchId} Sha256={Sha256} Created={Created} Bytes={Bytes}", batchId, sha256, created, bytes);
            return new StagedTextFile(StagingPaths.RowsFileName(sha256), sha256);
        }
    }

    // ---- ledger ----

    public async Task<bool> AppendLedgerEntryAsync(Guid batchId, string table, string chunkId, BinaryData entry, CancellationToken ct = default)
    {
        var blobName = StagingPaths.LedgerEntry(batchId, table, chunkId);
        ArgumentNullException.ThrowIfNull(entry);

        var created = await CreateOnlyAsync(blobName, entry, StagingErrorCodes.LedgerConflict,
            $"a ledger entry with different content is already stored. BatchId={batchId:D} Table={table} ChunkId={chunkId}", ct).ConfigureAwait(false);
        _logger.LogInformation("Staging ledger entry appended. BatchId={BatchId} Table={Table} ChunkId={ChunkId} Created={Created} Bytes={Bytes}",
            batchId, table, chunkId, created, entry.ToMemory().Length);
        return created;
    }

    public IAsyncEnumerable<StagingLedgerEntry> ReadLedgerAsync(Guid batchId, string table, string? chunkId = null, CancellationToken ct = default)
    {
        var prefix = StagingPaths.LedgerPrefix(batchId, table);
        var singleName = chunkId is null ? null : StagingPaths.LedgerEntry(batchId, table, chunkId);
        return ReadLedgerCore(batchId, table, prefix, singleName, ct);
    }

    private async IAsyncEnumerable<StagingLedgerEntry> ReadLedgerCore(
        Guid batchId, string table, string prefix, string? singleName, [EnumeratorCancellation] CancellationToken ct)
    {
        var names = new List<string>();
        if (singleName is not null)
        {
            names.Add(singleName);
        }
        else
        {
            await foreach (var item in _container.Value.GetBlobsAsync(BlobTraits.None, BlobStates.None, prefix, ct).ConfigureAwait(false))
            {
                names.Add(StagingPaths.LedgerChunkIdOf(prefix, item.Name) is not null ? item.Name : throw LedgerUnreadable(batchId, table, "has a name that is no chunk id"));
            }
        }

        long entries = 0;
        foreach (var name in names)
        {
            var content = await DownloadOrNullAsync(name, ct).ConfigureAwait(false);
            if (content is null)
            {
                // Entries are never removed, so one that was listed is there; only an entry asked for by its id may be absent.
                if (singleName is null)
                {
                    throw LedgerUnreadable(batchId, table, "was listed and is not there");
                }

                continue;
            }

            entries++;
            yield return new StagingLedgerEntry(StagingPaths.LedgerChunkIdOf(prefix, name)!, content);
        }

        _logger.LogInformation("Staging ledger read. BatchId={BatchId} Table={Table} Entries={Entries}", batchId, table, entries);
    }

    // ---- helpers ----

    /// <summary>A file of its own that is gone once it is closed.</summary>
    private static FileStream TemporaryFile() => new(
        Path.Combine(Path.GetTempPath(), $"sprk-staging-{Guid.NewGuid():N}.tmp"),
        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920,
        FileOptions.DeleteOnClose | FileOptions.Asynchronous | FileOptions.SequentialScan);

    /// <summary>The SHA-256 of a stored blob in lower-case hex, or null when it is not there.</summary>
    private async Task<string?> HashOfAsync(string blobName, CancellationToken ct)
    {
        if (await OpenReadOrNullAsync(blobName, ct).ConfigureAwait(false) is not { } stream)
        {
            return null;
        }

        await using (stream.ConfigureAwait(false))
        {
            return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
        }
    }

    /// <summary>
    /// Creates <paramref name="blobName"/> with <c>If-None-Match: *</c>. Returns true when this call created it. When it exists, the
    /// content is compared: identical returns false, different throws <see cref="StagingException"/> with <paramref name="conflictCode"/>.
    /// </summary>
    private async Task<bool> CreateOnlyAsync(string blobName, BinaryData content, string conflictCode, string conflictMessage, CancellationToken ct)
    {
        var blob = _container.Value.GetBlockBlobClient(blobName);
        try
        {
            await blob.UploadAsync(
                content.ToStream(),
                new BlobUploadOptions
                {
                    HttpHeaders = new BlobHttpHeaders { ContentType = JsonContentType },
                    Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All },
                },
                ct).ConfigureAwait(false);
            return true;
        }
        catch (RequestFailedException ex) when (IsAlreadyExists(ex))
        {
            var existing = await DownloadOrNullAsync(blobName, ct).ConfigureAwait(false);
            if (existing is not null && existing.ToMemory().Span.SequenceEqual(content.ToMemory().Span))
            {
                return false;
            }

            throw new StagingException(conflictCode, $"{conflictCode}: {conflictMessage}");
        }
    }

    /// <summary>True when the stored blob carries <paramref name="uploadId"/>, that is, an earlier send of this very write created it.</summary>
    private static async Task<bool> IsOwnEarlierUploadAsync(BlockBlobClient blob, string uploadId, CancellationToken ct)
    {
        try
        {
            var properties = await blob.GetPropertiesAsync(cancellationToken: ct).ConfigureAwait(false);
            return properties.Value.Metadata.TryGetValue(UploadIdMetadataKey, out var stored)
                && string.Equals(stored, uploadId, StringComparison.Ordinal);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return false;
        }
    }

    private async Task<BinaryData?> DownloadOrNullAsync(string blobName, CancellationToken ct)
    {
        try
        {
            var response = await _container.Value.GetBlobClient(blobName).DownloadContentAsync(ct).ConfigureAwait(false);
            return response.Value.Content;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    private async Task<Stream?> OpenReadOrNullAsync(string blobName, CancellationToken ct)
    {
        try
        {
            return await _container.Value.GetBlobClient(blobName).OpenReadAsync(new BlobOpenReadOptions(allowModifications: false), ct).ConfigureAwait(false);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    private static async ValueTask<string?> ReadLineOrThrowAsync(StreamReader reader, Guid batchId, StagingArea area, string table, CancellationToken ct)
    {
        try
        {
            return await reader.ReadLineAsync(ct).ConfigureAwait(false);
        }
        catch (InvalidDataException)
        {
            throw Corrupt(batchId, area, table);
        }
    }

    private static IReadOnlyDictionary<string, object?> ParseOrThrow(string line, Guid batchId, StagingArea area, string table)
    {
        try
        {
            return StagingRowCodec.ReadLine(line);
        }
        catch (InvalidDataException)
        {
            throw Corrupt(batchId, area, table);
        }
    }

    private static StagingException Corrupt(Guid batchId, StagingArea area, string table) =>
        new(StagingErrorCodes.PartCorrupt, $"{StagingErrorCodes.PartCorrupt}: a stored part could not be read. BatchId={batchId:D} Area={area} Table={table}");

    private static StagingException LedgerUnreadable(Guid batchId, string table, string why) =>
        new(StagingErrorCodes.LedgerUnreadable, $"{StagingErrorCodes.LedgerUnreadable}: a stored ledger entry {why}. BatchId={batchId:D} Table={table}");

    private static StagingException PartExists(Guid batchId, StagingArea area, string table, int part) =>
        new(StagingErrorCodes.PartExists, $"{StagingErrorCodes.PartExists}: the part is already written and overwrite was not requested. BatchId={batchId:D} Area={area} Table={table} Part={part}");

    /// <summary>A create-only write that found the blob there: 409 BlobAlreadyExists (Put Blob) or 412 ConditionNotMet (block commit).</summary>
    private static bool IsAlreadyExists(RequestFailedException ex) =>
        ex.Status == 412 || ex.ErrorCode == BlobErrorCode.BlobAlreadyExists;
}
