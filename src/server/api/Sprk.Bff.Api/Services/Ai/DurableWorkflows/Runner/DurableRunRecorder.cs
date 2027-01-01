using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>A durable run that started, as its host passes it to <see cref="DurableRunRecorder.RecordRunningAsync"/>.</summary>
public sealed record DurableRunStart
{
    /// <summary>The run: the id of its durable run row.</summary>
    public required Guid RunId { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>Why the run started (<see cref="PlaybookRunRecordStore.Records"/> decides whether such a run is recorded).</summary>
    public required PlaybookRunTriggerSource TriggerSource { get; init; }

    /// <summary>
    /// The principal the host's own code recorded for the run, or <see langword="null"/>. Never a value from a request or a run argument.
    /// Whether the run names this person, and how far the person reads it, is <see cref="RunOnBehalfOfResolver"/>'s decision.
    /// </summary>
    public EntityReference? Principal { get; init; }

    /// <summary>The record the run is about.</summary>
    public required PlaybookRunRegarding Regarding { get; init; }

    /// <summary>Every document the run covers, as known now.</summary>
    public IReadOnlyList<Guid> DocumentIds { get; init; } = [];

    /// <summary>The run's arguments (references and small values only).</summary>
    public RunArguments? Arguments { get; init; }
}

/// <summary>A durable run that ended, as its host passes it to <see cref="DurableRunRecorder.RecordEndAsync"/>.</summary>
public sealed record DurableRunEnd
{
    /// <summary>The run: the id of its durable run row.</summary>
    public required Guid RunId { get; init; }

    public required PlaybookRunTriggerSource TriggerSource { get; init; }

    /// <summary>Completed, Failed or Cancelled.</summary>
    public required PlaybookRunState State { get; init; }

    public required DateTimeOffset CompletedAt { get; init; }

    /// <summary>The stable code of a failure; never text.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>When the run started. Used only when the run has no record yet.</summary>
    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>The record the run is about. Used only when the run has no record yet.</summary>
    public required PlaybookRunRegarding Regarding { get; init; }

    /// <summary>
    /// The documents the run covers, as its host has them stored now. Compared with the recorded ones: a document the record does not list
    /// takes the on-behalf-of person's read scope down to status.
    /// </summary>
    public IReadOnlyList<Guid> SubjectDocumentIds { get; init; } = [];

    /// <summary>Write nothing when the run has no record yet.</summary>
    public bool OnlyWhenRecorded { get; init; }
}

/// <summary>
/// Records a durable run in the run record (<c>sprk_playbookrun</c>, through <see cref="PlaybookRunRecordStore"/>): that it started, and how
/// it ended. Any host of the durable runner can use it; it knows none of them.
/// </summary>
/// <remarks>
/// <para><b>It never affects the run.</b> Nothing it does comes out of it: a fault, its own time limit and a wrong input are logged (outcome,
/// run id and error type only, ADR-015) and the call returns. It takes no cancellation token, so a caller that is being stopped still gets
/// its run recorded, and each call ends within its own limits (<see cref="RunOnBehalfOfResolver.CheckBudget"/>,
/// <see cref="PlaybookRunRecordStore.WriteBudget"/>).</para>
/// <para><b>Off means off.</b> When runs of the trigger source are not recorded (<see cref="PlaybookRunRecordStore.Records"/>) nothing is
/// read, asked or written.</para>
/// <para><b>Who the run acts for</b> is decided once, when it starts, by <see cref="RunOnBehalfOfResolver"/> over the record and the
/// documents the row is written with. An end never decides it again, and names nobody when it has to create the row.</para>
/// </remarks>
public class DurableRunRecorder
{
    /// <summary>Outcome code: the run's row changed before every write of its end; the end is not recorded.</summary>
    internal const string EndNotRecordedOutcome = "durable_run_end_not_recorded";

    private readonly PlaybookRunRecordStore _records;
    private readonly RunOnBehalfOfResolver _resolver;
    private readonly ILogger<DurableRunRecorder>? _logger;
    private readonly TimeProvider _time;

    public DurableRunRecorder(
        PlaybookRunRecordStore records, RunOnBehalfOfResolver resolver, ILogger<DurableRunRecorder>? logger = null, TimeProvider? time = null)
    {
        _records = records ?? throw new ArgumentNullException(nameof(records));
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Whether runs that started for <paramref name="source"/> are recorded (<see cref="PlaybookRunRecordStore.Records"/>). A host asks it
    /// before it reads anything that only the record needs.
    /// </summary>
    public virtual bool Records(PlaybookRunTriggerSource source) => _records.Records(source);

    /// <summary>
    /// Creates the run's record as Running. A run that has a record keeps it as it is, whatever it says: a repeated start, or one that lands
    /// after the end, changes nothing. Never throws.
    /// </summary>
    public virtual Task RecordRunningAsync(DurableRunStart run) =>
        RecordAsync(run.RunId, run.TriggerSource, "start", () => CreateRunningAsync(run));

    private async Task CreateRunningAsync(DurableRunStart run)
    {
        RequireSubject(run.RunId, run.Regarding);
        var record = new PlaybookRunRecord
        {
            RunId = run.RunId,
            Kind = PlaybookRunKind.Coded,
            TriggerSource = run.TriggerSource,
            State = PlaybookRunState.Running,
            StartedAt = run.StartedAt,
            Regarding = run.Regarding,
            DocumentIds = run.DocumentIds,
            Arguments = run.Arguments,
        };

        // The subject asked about is what this row says it covers, so the scope is never decided on less than the row shows.
        var decision = await _resolver
            .ResolveAsync(run.RunId, run.Principal, new RunOnBehalfOfSubject(record.Regarding, record.DocumentIds), CancellationToken.None)
            .ConfigureAwait(false);
        record = record with
        {
            OnBehalfOf = decision.UserId,
            OnBehalfOfScope = decision.Scope,
        };

        await BoundedAsync(token => _records.CreateRunIfAbsentAsync(record, token)).ConfigureAwait(false);
    }

    /// <summary>
    /// Records how the run ended (<see cref="PlaybookRunRecordStore.RecordRunEndAsync"/>). A run with no record gets one that names nobody and
    /// lists no documents, or none when <see cref="DurableRunEnd.OnlyWhenRecorded"/>. Never throws.
    /// </summary>
    public virtual Task RecordEndAsync(DurableRunEnd run) =>
        RecordAsync(run.RunId, run.TriggerSource, "end", () => WriteEndAsync(run));

    private async Task WriteEndAsync(DurableRunEnd run)
    {
        RequireSubject(run.RunId, run.Regarding);
        if (run.State is not (PlaybookRunState.Completed or PlaybookRunState.Failed or PlaybookRunState.Cancelled))
        {
            throw new ArgumentOutOfRangeException(nameof(run), "An end is Completed, Failed or Cancelled.");
        }

        var record = new PlaybookRunRecord
        {
            RunId = run.RunId,
            Kind = PlaybookRunKind.Coded,
            TriggerSource = run.TriggerSource,
            State = run.State,
            StartedAt = run.StartedAt,
            CompletedAt = run.CompletedAt,
            ErrorCode = run.ErrorCode,
            Regarding = run.Regarding,
        };

        var written = await BoundedAsync(
            token => _records.RecordRunEndAsync(record, run.SubjectDocumentIds, run.OnlyWhenRecorded, token)).ConfigureAwait(false);
        if (written == PlaybookRunEndWrite.KeptChanging)
        {
            _logger?.LogWarning(
                "Durable run end not recorded; its row kept changing - Outcome: {Outcome}, RunId: {RunId}", EndNotRecordedOutcome, run.RunId);
        }
    }

    private async Task RecordAsync(Guid runId, PlaybookRunTriggerSource source, string operation, Func<Task> record)
    {
        try
        {
            if (_records.Records(source))
            {
                await record().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(
                "Durable run record write failed; the run continues - Outcome: {Outcome}, Operation: {Operation}, RunId: {RunId}, ErrorType: {ErrorType}",
                PlaybookRunRecordStore.WriteFailedOutcome, operation, runId, ex.GetType().Name);
        }
    }

    /// <summary>One store call within <see cref="PlaybookRunRecordStore.WriteBudget"/>, also when the Dataverse client ignores its token.</summary>
    private async Task<T> BoundedAsync<T>(Func<CancellationToken, Task<T>> call)
    {
        using var bound = new CancellationTokenSource(PlaybookRunRecordStore.WriteBudget, _time);
        return await call(bound.Token).WaitAsync(PlaybookRunRecordStore.WriteBudget, _time).ConfigureAwait(false);
    }

    private static void RequireSubject(Guid runId, PlaybookRunRegarding regarding)
    {
        if (runId == Guid.Empty || regarding is null || regarding.RecordId == Guid.Empty || string.IsNullOrWhiteSpace(regarding.EntityLogicalName))
        {
            throw new ArgumentException("A durable run is recorded with its id and the record it is about.");
        }
    }
}
