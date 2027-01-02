using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Tests.Staging;

/// <summary>
/// The reference <see cref="IStagingStore"/>: the same names (<see cref="StagingPaths"/>), row format (<see cref="StagingRowCodec"/>)
/// and overwrite rules as <see cref="BlobStagingStore"/>, over a dictionary. It exists so the contract suite has a second
/// implementation to run against, and so task 020's SQL store has a behaviour to match.
/// </summary>
public sealed class InMemoryStagingStore : IStagingStore
{
    private readonly object _gate = new();
    private readonly SortedDictionary<string, byte[]> _blobs = new(StringComparer.Ordinal);

    /// <summary>The bytes stored under a whole name, or null.</summary>
    public byte[]? Stored(string name)
    {
        lock (_gate)
        {
            return _blobs.GetValueOrDefault(name);
        }
    }

    /// <summary>The whole names of everything stored.</summary>
    public IReadOnlyList<string> Names
    {
        get
        {
            lock (_gate)
            {
                return [.. _blobs.Keys];
            }
        }
    }

    /// <summary>How often the ledger was read.</summary>
    public int LedgerReads { get; private set; }

    /// <summary>Stores bytes under a whole name, past every rule.</summary>
    public void Plant(string name, byte[] content)
    {
        lock (_gate)
        {
            _blobs[name] = content;
        }
    }

    public async Task<long> WriteRowsAsync(
        Guid batchId, StagingArea area, string table, int part,
        IAsyncEnumerable<IReadOnlyDictionary<string, object?>> rows,
        bool overwrite = false, CancellationToken ct = default)
    {
        var name = StagingPaths.RowPart(batchId, area, table, part);
        ArgumentNullException.ThrowIfNull(rows);

        lock (_gate)
        {
            if (!overwrite && _blobs.ContainsKey(name))
            {
                throw new StagingException(StagingErrorCodes.PartExists, $"{StagingErrorCodes.PartExists}: the part is already written.");
            }
        }

        var buffer = new MemoryStream();
        long count = 0;
        await foreach (var row in rows.WithCancellation(ct))
        {
            StagingRowCodec.WriteLine(buffer, row);
            count++;
        }

        lock (_gate)
        {
            if (!overwrite && _blobs.ContainsKey(name))
            {
                throw new StagingException(StagingErrorCodes.PartExists, $"{StagingErrorCodes.PartExists}: the part is already written.");
            }

            _blobs[name] = buffer.ToArray();
        }

        return count;
    }

    public IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ReadRowsAsync(
        Guid batchId, StagingArea area, string table, int? part = null, CancellationToken ct = default)
    {
        var prefix = StagingPaths.RowsPrefix(batchId, area, table);
        var single = part is { } p ? StagingPaths.RowPart(batchId, area, table, p) : null;
        List<byte[]> parts;
        lock (_gate)
        {
            parts = _blobs
                .Where(kv => single is null ? kv.Key.StartsWith(prefix, StringComparison.Ordinal) : kv.Key == single)
                .Select(kv => kv.Value)
                .ToList();
        }

        return Stream(parts);

        static async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> Stream(List<byte[]> parts)
        {
            foreach (var bytes in parts)
            {
                using var reader = new StreamReader(new MemoryStream(bytes));
                while (await reader.ReadLineAsync() is { } line)
                {
                    if (line.Length > 0)
                    {
                        yield return StagingRowCodec.ReadLine(line);
                    }
                }
            }
        }
    }

    public Task<IReadOnlyList<string>> ListTablesAsync(Guid batchId, StagingArea area, CancellationToken ct = default)
    {
        var prefix = StagingPaths.AreaPrefix(batchId, area);
        lock (_gate)
        {
            IReadOnlyList<string> tables = _blobs.Keys
                .Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
                .Select(k => k[prefix.Length..].Split('/')[0])
                .Where(StagingPaths.IsValidTable)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToList();
            return Task.FromResult(tables);
        }
    }

    public Task RemoveRawTableAsync(Guid batchId, string table, CancellationToken ct = default)
    {
        var prefix = StagingPaths.RemovableTablePrefix(batchId, table);
        lock (_gate)
        {
            foreach (var name in _blobs.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
            {
                _blobs.Remove(name);
            }
        }

        return Task.CompletedTask;
    }

    public Task PutReportAsync(Guid batchId, StagingReportName name, BinaryData content, bool overwrite = false, CancellationToken ct = default)
    {
        var blobName = StagingPaths.Report(batchId, name);
        ArgumentNullException.ThrowIfNull(content);
        if (overwrite)
        {
            StagingPaths.ValidateReplaceable(name);
            lock (_gate)
            {
                _blobs[blobName] = content.ToArray();
            }

            return Task.CompletedTask;
        }

        CreateOnly(blobName, content, StagingErrorCodes.ReportExists);
        return Task.CompletedTask;
    }

    public Task RemoveReportAsync(Guid batchId, StagingReportName name, CancellationToken ct = default)
    {
        var blobName = StagingPaths.RemovableReport(batchId, name);
        lock (_gate)
        {
            _blobs.Remove(blobName);
        }

        return Task.CompletedTask;
    }

    public Task<BinaryData?> GetReportAsync(Guid batchId, StagingReportName name, CancellationToken ct = default)
    {
        var blobName = StagingPaths.Report(batchId, name);
        lock (_gate)
        {
            return Task.FromResult(_blobs.TryGetValue(blobName, out var bytes) ? BinaryData.FromBytes(bytes) : null);
        }
    }

    public Task<string> PutValidationReportAsync(Guid batchId, BinaryData content, CancellationToken ct = default)
    {
        StagingPaths.ValidateBatch(batchId);
        ArgumentNullException.ThrowIfNull(content);
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(content.ToMemory().Span));
        CreateOnly(StagingPaths.ValidationReport(batchId, sha256), content, StagingErrorCodes.ReportExists);
        return Task.FromResult(sha256);
    }

    public Task<string> PutPairsFileAsync(Guid batchId, BinaryData content, CancellationToken ct = default)
    {
        StagingPaths.ValidateBatch(batchId);
        ArgumentNullException.ThrowIfNull(content);
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(content.ToMemory().Span));
        CreateOnly(StagingPaths.PairsFile(batchId, sha256), content, StagingErrorCodes.ReportExists);
        return Task.FromResult(sha256);
    }

    public async Task<StagedTextFile> PutTextFileAsync(Guid batchId, Func<Stream, CancellationToken, Task> write, CancellationToken ct = default)
    {
        StagingPaths.ValidateBatch(batchId);
        ArgumentNullException.ThrowIfNull(write);
        using var buffer = new MemoryStream();
        await write(buffer, ct);
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(buffer.ToArray()));
        CreateOnly(StagingPaths.RowsFile(batchId, sha256), BinaryData.FromBytes(buffer.ToArray()), StagingErrorCodes.ReportExists);
        return new StagedTextFile(StagingPaths.RowsFileName(sha256), sha256);
    }

    public Task<bool> AppendLedgerEntryAsync(Guid batchId, string table, string chunkId, BinaryData entry, CancellationToken ct = default)
    {
        var blobName = StagingPaths.LedgerEntry(batchId, table, chunkId);
        ArgumentNullException.ThrowIfNull(entry);
        return Task.FromResult(CreateOnly(blobName, entry, StagingErrorCodes.LedgerConflict));
    }

    public IAsyncEnumerable<StagingLedgerEntry> ReadLedgerAsync(Guid batchId, string table, string? chunkId = null, CancellationToken ct = default)
    {
        var prefix = StagingPaths.LedgerPrefix(batchId, table);
        var single = chunkId is null ? null : StagingPaths.LedgerEntry(batchId, table, chunkId);
        List<(string? ChunkId, byte[] Content)> entries;
        lock (_gate)
        {
            LedgerReads++;
            entries = _blobs
                .Where(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal) && (single is null || kv.Key == single))
                .Select(kv => (StagingPaths.LedgerChunkIdOf(prefix, kv.Key), kv.Value))
                .ToList();
        }

        return Stream(entries);

        static async IAsyncEnumerable<StagingLedgerEntry> Stream(
            List<(string? ChunkId, byte[] Content)> entries, [EnumeratorCancellation] CancellationToken ct = default)
        {
            if (entries.Any(entry => entry.ChunkId is null))
            {
                throw new StagingException(
                    StagingErrorCodes.LedgerUnreadable, $"{StagingErrorCodes.LedgerUnreadable}: a stored ledger entry has a name that is no chunk id.");
            }

            foreach (var (chunkId, content) in entries)
            {
                yield return new StagingLedgerEntry(chunkId!, BinaryData.FromBytes(content));
            }

            await Task.CompletedTask;
        }
    }

    private bool CreateOnly(string blobName, BinaryData content, string conflictCode)
    {
        lock (_gate)
        {
            if (!_blobs.TryGetValue(blobName, out var existing))
            {
                _blobs[blobName] = content.ToArray();
                return true;
            }

            if (existing.AsSpan().SequenceEqual(content.ToMemory().Span))
            {
                return false;
            }

            throw new StagingException(conflictCode, $"{conflictCode}: different content is already stored.");
        }
    }
}
