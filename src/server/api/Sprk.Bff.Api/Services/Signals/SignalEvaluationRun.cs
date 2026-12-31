using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;

namespace Sprk.Bff.Api.Services.Signals;

/// <summary>
/// One run of Signal evaluation (spaarke-data-onboarding-r1 task 041): the import batches whose rows count in it, and the proof that its
/// connection reads what the guard terms (<see cref="SignalGuardTerms"/>) judge by. Only <see cref="SignalEvaluator.BeginRunAsync"/>
/// makes one, and nothing evaluates without one (<see cref="PolicyVersionValidator.TryPrepareForEvaluation"/> asks for it).
/// </summary>
/// <remarks>§11: <i>Existing</i> - the job's private run counts hold results, not inputs, and the dry run has none. <i>Extension</i> - every path
/// needs the same two facts, so they are one required parameter rather than an option of each caller. <i>Cost of doing nothing</i> - a path
/// can evaluate without the proof.
/// <para><b>Two proofs per run.</b> One when it begins, one right before its first write, whatever that write is. The second is asked where
/// every write goes out (<see cref="OntologyWriterDataverseClient"/>'s write methods and the re-own of a Signal), not by the steps of the
/// run, so no step can write first and leave it out. A run that writes nothing asks once.</para></remarks>
public sealed class SignalEvaluationRun
{
    /// <summary>The run whose writing part this code is in; null outside one, where a write asks for no proof.</summary>
    private static readonly AsyncLocal<SignalEvaluationRun?> Writing = new();

    private readonly Func<CancellationToken, Task> _prove;
    private bool _provenForWrites;
    private SignalEvaluationRefusedException? _refused;
    private CancellationTokenSource? _stop;

    internal SignalEvaluationRun(
        IReadOnlySet<Guid> endedBatches, Func<CancellationToken, Task> prove, int batchesWithoutPerson = 0, int batchesWithoutStatus = 0,
        (string Table, Guid Id)? despiteFlag = null)
    {
        DespiteFlag = despiteFlag;
        BatchesWithoutPerson = batchesWithoutPerson;
        BatchesWithoutStatus = batchesWithoutStatus;
        EndedBatches = endedBatches ?? throw new ArgumentNullException(nameof(endedBatches));
        _prove = prove ?? throw new ArgumentNullException(nameof(prove));
    }

    /// <summary>The batches whose rows count, read once at the start of the run.</summary>
    internal IReadOnlySet<Guid> EndedBatches { get; }

    /// <summary>The one record that counts in this run although it is flagged; null for every run but that record's own baseline pass.</summary>
    internal (string Table, Guid Id)? DespiteFlag { get; }

    /// <summary>The batches whose status is an end but that name no person for it; their rows do not count.</summary>
    internal int BatchesWithoutPerson { get; }

    /// <summary>The batches read without a status; their rows do not count.</summary>
    internal int BatchesWithoutStatus { get; }

    /// <summary>Whether this code is in the writing part of this run (<see cref="WriteAsync{T}"/>).</summary>
    internal bool IsWriting => ReferenceEquals(Writing.Value, this);

    /// <summary>
    /// Runs the part of the run that may write. Its first write is preceded by a proof (<see cref="BeforeWriteAsync"/>). When that is refused,
    /// the token given to <paramref name="part"/> is cancelled, so every step ends as it does when its run is stopped, and this throws.
    /// </summary>
    /// <exception cref="SignalEvaluationRefusedException">Not proven before the first write: nothing was written.</exception>
    internal async Task<T> WriteAsync<T>(Func<CancellationToken, Task<T>> part, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _stop = stop;
        Writing.Value = this; // an async method's value ends with the method
        try
        {
            var result = await part(stop.Token).ConfigureAwait(false);
            return _refused is null ? result : throw _refused;
        }
        catch (OperationCanceledException) when (_refused is not null)
        {
            throw _refused;
        }
    }

    /// <summary>Asked by every write before it goes out: the first one of a run proves the run's reads again. Outside a run it does nothing.</summary>
    /// <exception cref="OperationCanceledException">Not proven: the run is stopped and the write does not go out.</exception>
    internal static Task BeforeWriteAsync(CancellationToken ct) => Writing.Value?.ProveOnceAsync(ct) ?? Task.CompletedTask;

    private async Task ProveOnceAsync(CancellationToken ct)
    {
        if (_provenForWrites)
        {
            return;
        }

        try
        {
            if (_refused is null)
            {
                await _prove(ct).ConfigureAwait(false);
                _provenForWrites = true;
                return;
            }
        }
        catch (SignalEvaluationRefusedException refused)
        {
            _refused = refused;
        }

        await _stop!.CancelAsync().ConfigureAwait(false);
        throw new OperationCanceledException(_refused!.Message, _refused, _stop.Token);
    }
}

/// <summary>Signal evaluation is refused: what the guard terms judge by is not proven readable. Nothing is evaluated or written.</summary>
public sealed class SignalEvaluationRefusedException : Exception
{
    /// <summary>The stable code of the refusal, in the log, the run result and the health check.</summary>
    public const string Code = "SIGNALS_DONTMONITOR_UNREADABLE";

    internal SignalEvaluationRefusedException(string reason, string detail, Exception? cause = null)
        : base($"{Code}: {reason} ({detail}). The run was refused.", cause)
    {
        Reason = reason;
    }

    /// <summary>One of <see cref="SignalEvaluationProbe"/>'s bounded reasons.</summary>
    public string Reason { get; }

    /// <summary>True when a read failed, so a retry can answer; false when the answer was no.</summary>
    public bool CanRetry => InnerException is not null;
}

/// <summary>
/// The proof behind <see cref="SignalEvaluationRun"/>, asked over the connection that runs the hit query: Read on the Don't Monitor flag of
/// each of its tables and on the three batch columns that say how a batch ended, from a field security profile (a right that comes only from
/// an administrator role does not count), Read on every import batch, and the columns that need no profile present.
/// </summary>
/// <remarks>A column that needs a profile must also be field-secured, whatever permission a profile holds on it. <see cref="MayBeUnsecured"/>
/// is the one exception.</remarks>
internal sealed class SignalEvaluationProbe
{
    internal const string FlagNotProven = "flag_read_not_proven";
    internal const string BatchReadNotGlobal = "batch_read_not_global";
    internal const string BatchEndNotProven = "batch_end_read_not_proven";
    internal const string BatchColumnUnreadable = "batch_column_unreadable";
    internal const string BatchesIncomplete = "batches_incomplete";
    internal const string ReadFaulted = "read_faulted";

    internal const int BatchPageSize = 5000;

    /// <summary>Pages of batches read before the read counts as incomplete.</summary>
    internal const int MaxBatchPages = 20;

    private readonly IGenericEntityService _entities;
    private readonly SdkColumnReadPermissionSource _permissions;

    /// <summary>What <see cref="ImportBatchStatuses.EndOf"/> decides by.</summary>
    private static readonly string[] BatchEndColumns =
        [ImportBatchStore.StatusColumn, ImportBatchStore.ReleasedByColumn, ImportBatchStore.RolledBackByColumn];

    /// <summary>The one column that is accepted without field security: <see cref="ImportBatchStore.StatusColumn"/> of
    /// <see cref="ImportBatchStore.EntityName"/>. While it is secured it needs a profile like the others. No other column and no other table:
    /// a second one is agreed with uac-r2 first.</summary>
    private const string MayBeUnsecured = ImportBatchStore.StatusColumn;

    // Metadata, kept once it answered yes: a table keeps its columns, their field security and its Read privilege. The batch table's columns
    // are not among them (RequireBatchEndReadableAsync). The kept answer covers the import batch lookup of the landing tables and the event's
    // source column too, as NOT secured: securing one of them is agreed with uac-r2 first, and every process that evaluates is restarted in the
    // same step.
    private volatile bool _columnsAsExpected;
    private volatile TablePrivilege? _batchRead;

    private readonly Action<SignalEvaluationRefusedException> _report;
    private readonly Action<Guid, ImportBatchStatus?> _reportNoEnd;

    /// <param name="report">Told of every refusal, once, so no path has to report its own.</param>
    /// <param name="reportNoEnd">Told, once per run, of every batch whose status is an end but that names no person for it, and of every batch
    /// read without a status (null).</param>
    internal SignalEvaluationProbe(
        IGenericEntityService entities, Action<SignalEvaluationRefusedException> report, Action<Guid, ImportBatchStatus?> reportNoEnd)
    {
        _reportNoEnd = reportNoEnd ?? throw new ArgumentNullException(nameof(reportNoEnd));
        _report = report ?? throw new ArgumentNullException(nameof(report));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _permissions = new SdkColumnReadPermissionSource(entities);
    }

    /// <summary>Proves the reads and reads the batches that have ended, every page. <paramref name="alsoCounted"/> is one batch whose rows count
    /// although it has not ended, <paramref name="despiteFlag"/> one record that counts although it is flagged.</summary>
    /// <exception cref="SignalEvaluationRefusedException">Anything is not proven, not answered, incomplete or faulted.</exception>
    internal async Task<SignalEvaluationRun> BeginAsync(Guid? alsoCounted, (string Table, Guid Id)? despiteFlag, CancellationToken ct)
    {
        await ProveAsync(ct).ConfigureAwait(false);
        var (batches, withoutPerson, withoutStatus) = await AskAsync(EndedBatchesAsync, ct).ConfigureAwait(false);
        if (alsoCounted is { } own)
        {
            batches.Add(own);
        }

        return new SignalEvaluationRun(batches, ProveAsync, withoutPerson, withoutStatus, despiteFlag);
    }

    private Task ProveAsync(CancellationToken ct) => AskAsync<object?>(async token =>
    {
        await RequireColumnsAsync(token).ConfigureAwait(false);

        var me = await _permissions.ReadOwnUserIdAsync(token).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The connection's own Dataverse user could not be read.");
        foreach (var table in SignalGuardTerms.FlagTables.Order(StringComparer.Ordinal))
        {
            await RequireProvenAsync(me, table, [SignalGuardTerms.FlagColumn], FlagNotProven, token).ConfigureAwait(false);
        }

        await RequireBatchEndReadableAsync(me, token).ConfigureAwait(false);

        // The privilege's name comes from the table's metadata, never built (IGenericEntityService.GetTablePrivilegesAsync).
        var read = _batchRead ??= (await _entities.GetTablePrivilegesAsync(ImportBatchStore.EntityName, token).ConfigureAwait(false))
            .Single(p => p.Right == "Read");
        var held = await _entities.GetHeldPrivilegesAsync(me, [read.Name], token).ConfigureAwait(false);
        if (!held.Any(line => line.Id == read.Id && line is { IsFiltered: false, Depth: Microsoft.Crm.Sdk.Messages.PrivilegeDepth.Global }))
        {
            throw new SignalEvaluationRefusedException(BatchReadNotGlobal, ImportBatchStore.EntityName);
        }

        return null;
    }, ct);

    private async Task RequireProvenAsync(Guid me, string table, string[] columns, string reason, CancellationToken ct)
    {
        var proven = await ColumnReadProof.ProvenAsync(_permissions, me, table, columns, orAdministrator: false, ct).ConfigureAwait(false);
        if (columns.Where(c => !proven.Contains(c)).ToArray() is { Length: > 0 } open)
        {
            throw new SignalEvaluationRefusedException(reason, $"{table}: {string.Join(", ", open)}");
        }
    }

    /// <summary>The three columns that say how a batch ended. Whether each is field-secured is read from the published metadata in every proof,
    /// never kept: the status may be secured between two proofs of one run. No answer about a column is a refusal.</summary>
    private async Task RequireBatchEndReadableAsync(Guid me, CancellationToken ct)
    {
        var columns = await _entities.GetColumnMetadataAsync(ImportBatchStore.EntityName, ct).ConfigureAwait(false);
        var secured = new List<string>();
        foreach (var name in BatchEndColumns)
        {
            var isSecured = columns.GetValueOrDefault(name)?.IsSecured;
            if (isSecured == true)
            {
                secured.Add(name);
            }
            else if (isSecured is null || name != MayBeUnsecured)
            {
                throw new SignalEvaluationRefusedException(BatchEndNotProven, $"{ImportBatchStore.EntityName}: {name}");
            }
        }

        await RequireProvenAsync(me, ImportBatchStore.EntityName, [.. secured], BatchEndNotProven, ct).ConfigureAwait(false);
    }

    /// <summary>The columns the terms judge by, on each of their tables: the flag present and field-secured, so that a profile's permission on
    /// it counts, and the others present and not secured, because no profile is asked about them.</summary>
    private async Task RequireColumnsAsync(CancellationToken ct)
    {
        if (_columnsAsExpected)
        {
            return;
        }

        foreach (var table in SignalGuardTerms.FlagTables.Order(StringComparer.Ordinal))
        {
            var columns = await _entities.GetColumnMetadataAsync(table, ct).ConfigureAwait(false);
            if (columns.GetValueOrDefault(SignalGuardTerms.FlagColumn)?.IsSecured != true)
            {
                throw new SignalEvaluationRefusedException(FlagNotProven, $"{table}: {SignalGuardTerms.FlagColumn}");
            }

            foreach (var name in SignalGuardTerms.ColumnsFor(table).Where(c => c != SignalGuardTerms.FlagColumn))
            {
                // A field-secured column would need its own proof; the landing schema creates these without field security.
                if (!columns.TryGetValue(name, out var column) || column.IsSecured == true)
                {
                    throw new SignalEvaluationRefusedException(BatchColumnUnreadable, $"{table}: {name}");
                }
            }
        }

        _columnsAsExpected = true;
    }

    /// <summary>The ids of the batches that <see cref="ImportBatchStatuses.EndOf"/> calls Released or Rolled back, how many name no person for
    /// their end, and how many came back without a status, which is no end either. Every batch is read, not only the ones a filter on the
    /// status returns: a stored value that names no status makes the answer incomplete.</summary>
    private async Task<(HashSet<Guid> Ended, int WithoutPerson, int WithoutStatus)> EndedBatchesAsync(CancellationToken ct)
    {
        var query = new QueryExpression(ImportBatchStore.EntityName)
        {
            ColumnSet = new ColumnSet(BatchEndColumns),
            PageInfo = new PagingInfo { PageNumber = 1, Count = BatchPageSize },
        };
        query.AddOrder(ImportBatchStore.EntityName + "id", OrderType.Ascending);

        var ended = new HashSet<Guid>();
        int withoutPerson = 0, withoutStatus = 0;
        for (var page = 1; page <= MaxBatchPages; page++)
        {
            ct.ThrowIfCancellationRequested();
            var result = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"The import batch read returned no result for page {page}.");
            foreach (var row in result.Entities)
            {
                var stored = row.GetAttributeValue<OptionSetValue>(ImportBatchStore.StatusColumn)?.Value;
                if (stored is null)
                {
                    withoutStatus++;
                    _reportNoEnd(row.Id, null);
                    continue;
                }

                if (!ImportBatchStatuses.TryFromOptionValue(stored, out var status))
                {
                    throw new SignalEvaluationRefusedException(BatchesIncomplete, "a batch has a status that is not known");
                }

                var end = ImportBatchStatuses.EndOf(
                    status,
                    row.GetAttributeValue<EntityReference>(ImportBatchStore.ReleasedByColumn)?.Id,
                    row.GetAttributeValue<EntityReference>(ImportBatchStore.RolledBackByColumn)?.Id);
                if (end is ImportBatchEnd.Released or ImportBatchEnd.RolledBack)
                {
                    ended.Add(row.Id);
                }
                else if (end == ImportBatchEnd.PersonMissing)
                {
                    withoutPerson++;
                    _reportNoEnd(row.Id, status);
                }
            }

            if (!result.MoreRecords)
            {
                return (ended, withoutPerson, withoutStatus);
            }

            query.PageInfo.PageNumber = page + 1;
            query.PageInfo.PagingCookie = result.PagingCookie;
        }

        throw new SignalEvaluationRefusedException(BatchesIncomplete, $"more than {MaxBatchPages} pages");
    }

    /// <summary>A fault is a refusal, never an answer.</summary>
    private async Task<T> AskAsync<T>(Func<CancellationToken, Task<T>> ask, CancellationToken ct)
    {
        try
        {
            return await ask(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var refused = ex as SignalEvaluationRefusedException ?? new SignalEvaluationRefusedException(ReadFaulted, ex.GetType().Name, ex);
            _report(refused);
            throw refused;
        }
    }
}
