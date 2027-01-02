using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse.Bulk;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages.Load;

/// <summary>
/// The run ledger of a load in the staging store (FR-14, design §7.2): what <see cref="BulkRecordWriter"/> keeps of a batch's chunks, starts
/// and created records, as entries of the ledger area under the batch and the table.
/// </summary>
/// <remarks>
/// <para><b>Names.</b> <c>e-{pass}-l{level}-r{round}-{chunk id}-{hash of the checks' version}</c> is a chunk's entry, <c>s-{pass}-l{level}-r{round}</c>
/// the mark of a start, and <c>c-{number}</c> the records of one call that created some. The numbers have leading zeros, so the names
/// sort by pass, level, round and chunk. A name holds no source id.</para>
/// <para><b>Create-only.</b> Nothing is replaced. The same content again is a success; other content under a name, or another record for a source
/// row, is <see cref="StagingErrorCodes.LedgerConflict"/>: somebody else writes the batch.</para>
/// <para><b>Read once.</b> One process loads a batch. A table's entries are read on first use and then held; what this instance stores is added
/// to them. So a load of many chunks reads no entry twice.</para>
/// <para><b>Unreadable is not absent.</b> An entry of another format version, with a missing or an unknown field, under a name that its content
/// does not give, or that is no JSON, stops the load (<see cref="StagingErrorCodes.LedgerUnreadable"/>).</para>
/// <para><b>Content.</b> Source ids, record ids, hashes, counts and codes; never a column's value. Logs and messages hold ids, counts and codes, and
/// no source id.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="InMemoryBulkWriteLedger"/> ends with the process;
/// <see cref="IStagingStore"/> keeps bytes and knows no chunk. Extension: the writer's library does not know the job's store. Cost of doing
/// nothing: a resumed load does not know what it created.</para>
/// </remarks>
public sealed class StagingBulkWriteLedger(IStagingStore staging, ILogger<StagingBulkWriteLedger> logger) : IBulkWriteLedger
{
    /// <summary>The version of the stored content. A change of a stored member takes the next one, and a reader of both.</summary>
    private const int Format = 1;

    private const string CreatedPrefix = "c-";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) },
    };

    private readonly ConcurrentDictionary<(Guid BatchId, string Table), Held> _held = new();
    private readonly SemaphoreSlim _reading = new(1, 1);

    /// <inheritdoc />
    public async Task<IReadOnlyList<BulkWriteLedgerEntry>> ReadAsync(
        Guid batchId, string table, BulkWritePass pass, int level, int round, CancellationToken ct = default)
    {
        var held = await HeldAsync(batchId, table, ct).ConfigureAwait(false);
        lock (held)
        {
            return [.. held.Chunks.Values.Where(e => e.Pass == pass && e.Level == level && e.Round == round)];
        }
    }

    /// <inheritdoc />
    public async Task RecordAsync(BulkWriteLedgerEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var held = await HeldAsync(entry.BatchId, entry.Table, ct).ConfigureAwait(false);
        var name = NameOf(entry);
        await AppendAsync(entry.BatchId, entry.Table, name, entry, ct).ConfigureAwait(false);
        lock (held)
        {
            held.Chunks[name] = entry;
        }
    }

    /// <inheritdoc />
    public async Task<bool> MarkStartedAsync(Guid batchId, string table, BulkWritePass pass, int level, int round, CancellationToken ct = default)
    {
        var start = new Start(batchId, table, pass, level, round);
        return await AppendAsync(batchId, table, NameOf(start), start, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<BulkWriteCreatedRecord>> ReadCreatedAsync(Guid batchId, string table, CancellationToken ct = default)
    {
        var held = await HeldAsync(batchId, table, ct).ConfigureAwait(false);
        lock (held)
        {
            return [.. held.Created.Values];
        }
    }

    /// <inheritdoc />
    public async Task RecordCreatedAsync(
        Guid batchId, string table, IReadOnlyList<BulkWriteCreatedRecord> records, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        var held = await HeldAsync(batchId, table, ct).ConfigureAwait(false);
        Created created;
        int number;
        lock (held)
        {
            created = new Created(batchId, table, held.NotYetIn(records) ?? throw Conflict(batchId, table));
            if (created.Records.Count == 0)
            {
                return;
            }

            number = ++held.LastCreated; // never used again, also when the store fails: what stands there is then not known
        }

        await AppendAsync(batchId, table, CreatedName(number), created, ct).ConfigureAwait(false);
        lock (held)
        {
            if (!held.Add(created.Records))
            {
                throw Conflict(batchId, table);
            }
        }
    }

    private Task<bool> AppendAsync<T>(Guid batchId, string table, string name, T content, CancellationToken ct) where T : notnull =>
        staging.AppendLedgerEntryAsync(batchId, table, name, BinaryData.FromObjectAsJson(new Stored<T>(Format, content), Json), ct);

    /// <summary>What the store holds of the table, read once. A read that fails is not kept.</summary>
    private async Task<Held> HeldAsync(Guid batchId, string table, CancellationToken ct)
    {
        if (_held.TryGetValue((batchId, table), out var known))
        {
            return known;
        }

        await _reading.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_held.TryGetValue((batchId, table), out known))
            {
                return known;
            }

            var held = new Held();
            await foreach (var stored in staging.ReadLedgerAsync(batchId, table, ct: ct).ConfigureAwait(false))
            {
                Take(batchId, table, stored, held);
            }

            logger.LogInformation(
                "Load ledger read. BatchId={BatchId} Table={Table} Chunks={Chunks} CreatedRecords={CreatedRecords}",
                batchId, table, held.Chunks.Count, held.Created.Count);
            return _held[(batchId, table)] = held;
        }
        finally
        {
            _reading.Release();
        }
    }

    /// <summary>Adds a stored entry to <paramref name="held"/>. Its name says its kind, and its content must give that very name.</summary>
    private void Take(Guid batchId, string table, StagingLedgerEntry stored, Held held)
    {
        switch (stored.ChunkId[..Math.Min(2, stored.ChunkId.Length)])
        {
            case "e-" when Read<BulkWriteLedgerEntry>(stored) is { } entry
                           && (entry.BatchId, entry.Table) == (batchId, table)
                           && NameOf(entry) == stored.ChunkId
                           && entry.Unwritten.All(row => row is { Status: BulkWriteRowStatus.Rejected or BulkWriteRowStatus.Failed }):
                held.Chunks[stored.ChunkId] = entry;
                return;
            case "s-" when Read<Start>(stored) is { } start
                           && (start.BatchId, start.Table) == (batchId, table)
                           && NameOf(start) == stored.ChunkId:
                return; // the store itself answers whether a start is marked
            case CreatedPrefix when Read<Created>(stored) is { } created
                                    && (created.BatchId, created.Table) == (batchId, table)
                                    && int.TryParse(stored.ChunkId.AsSpan(CreatedPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                                    && CreatedName(number) == stored.ChunkId
                                    && created.Records.All(record => record is not null && record.RecordId != Guid.Empty && record.SourceId.Length > 0):
                held.LastCreated = Math.Max(held.LastCreated, number);
                if (!held.Add(created.Records))
                {
                    throw Conflict(batchId, table);
                }

                return;
            default:
                throw Refused(
                    StagingErrorCodes.LedgerUnreadable, $"a stored ledger entry could not be read. BatchId={batchId:D} Table={table} Entry={stored.ChunkId}",
                    batchId, table);
        }
    }

    /// <summary>The content of a stored entry, or null when it is not one this version wrote.</summary>
    private static T? Read<T>(StagingLedgerEntry stored) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<Stored<T>>(stored.Content, Json) is { Format: Format } read ? read.Content : null;
        }
        catch (JsonException)
        {
            return null; // its message may quote the content
        }
    }

    private StagingException Conflict(Guid batchId, string table) => Refused(
        StagingErrorCodes.LedgerConflict, $"the ledger names two different created records for one source row. BatchId={batchId:D} Table={table}",
        batchId, table);

    private StagingException Refused(string code, string why, Guid batchId, string table)
    {
        logger.LogWarning("Load ledger refused. Code={Code} BatchId={BatchId} Table={Table}", code, batchId, table);
        return new StagingException(code, $"{code}: {why}");
    }

    private static string NameOf(BulkWriteLedgerEntry entry) =>
        $"e-{Step(entry.Pass, entry.Level, entry.Round)}-{entry.ChunkId}-{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(entry.ChecksVersion)))[..32]}";

    private static string NameOf(Start start) => $"s-{Step(start.Pass, start.Level, start.Round)}";

    private static string CreatedName(int number) => FormattableString.Invariant($"{CreatedPrefix}{number:D9}");

    private static string Step(BulkWritePass pass, int level, int round) => FormattableString.Invariant(
        $"{pass switch { BulkWritePass.First => "1", BulkWritePass.Later => "2", _ => throw new ArgumentOutOfRangeException(nameof(pass)) }}-l{level:D10}-r{round:D10}");

    private sealed record Stored<T>(int Format, T Content) where T : notnull;

    private sealed record Start(Guid BatchId, string Table, BulkWritePass Pass, int Level, int Round);

    private sealed record Created(Guid BatchId, string Table, IReadOnlyList<BulkWriteCreatedRecord> Records);

    /// <summary>What one table's entries say. Every use holds its lock, except while it is read.</summary>
    private sealed class Held
    {
        public SortedDictionary<string, BulkWriteLedgerEntry> Chunks { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, BulkWriteCreatedRecord> Created { get; } = new(SourceKey.Comparer);

        public int LastCreated { get; set; }

        /// <summary>Those of <paramref name="records"/> that are not held, each once; null when one of them contradicts what is held or another
        /// of them.</summary>
        public List<BulkWriteCreatedRecord>? NotYetIn(IReadOnlyList<BulkWriteCreatedRecord> records)
        {
            var further = new Dictionary<string, BulkWriteCreatedRecord>(SourceKey.Comparer);
            foreach (var record in records)
            {
                if (!(Created.GetValueOrDefault(record.SourceId) ?? further.GetValueOrDefault(record.SourceId) ?? record).SameContentAs(record))
                {
                    return null;
                }

                if (!Created.ContainsKey(record.SourceId))
                {
                    further.TryAdd(record.SourceId, record);
                }
            }

            return [.. further.Values];
        }

        /// <summary>Adds the records; false, with nothing added, when one contradicts.</summary>
        public bool Add(IReadOnlyList<BulkWriteCreatedRecord> records)
        {
            if (NotYetIn(records) is not { } further)
            {
                return false;
            }

            foreach (var record in further)
            {
                Created.Add(record.SourceId, record);
            }

            return true;
        }
    }
}
