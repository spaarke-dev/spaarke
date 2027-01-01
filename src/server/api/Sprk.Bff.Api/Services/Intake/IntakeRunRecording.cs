using System.Globalization;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// What an intake run gives the run record (<c>sprk_playbookrun</c>, through <see cref="DurableRunRecorder"/>): that it started, and how it
/// ended. Called by the run's job handler and by <see cref="IntakeRunStore"/>, each after its own writes and notifications, and for an end
/// only after the run row's terminal write landed.
/// </summary>
/// <remarks>
/// <para><b>Off means off.</b> With no recorder (it is registered with the analysis services only), or with records of intake runs switched
/// off, nothing is read, asked or written.</para>
/// <para><b>It never affects the run.</b> The recorder lets nothing out and ends within its own limits. The one read made here per call is
/// bounded by <see cref="ReadBudget"/> and a fault of it is logged. No call takes the delivery's or the request's token. A start and its
/// limits together stay below <see cref="IntakeRunStore.MaxClaimHeartbeat"/>, so the claim needs no refresh meanwhile.</para>
/// <para>§11: <i>Existing</i> - <see cref="DurableRunRecorder"/>, which knows no host. <i>Extension</i> - the handler and the store both record
/// ends, and this is the one place that says what an intake run's record holds. <i>Cost of doing nothing</i> - the two would each build it,
/// and could differ on who is named, which documents are compared and what the record is about.</para>
/// </remarks>
internal sealed class IntakeRunRecording(DurableRunRecorder? recorder, IntakeRunStore store, TimeProvider time, ILogger logger)
{
    /// <summary>The bound on the one read of the run row a call makes for the record.</summary>
    internal static readonly TimeSpan ReadBudget = TimeSpan.FromSeconds(3);

    /// <summary>The one argument the record holds: the request's type, as its option value.</summary>
    internal const string RequestTypeArgument = "requestType";

    private static readonly RunArgumentSchema Arguments =
        new(RunArgumentSources.Workflow, [new RunArgumentDeclaration(RequestTypeArgument, RunArgumentType.Integer)]);

    private bool IsOn => recorder?.Records(PlaybookRunTriggerSource.Intake) == true;

    /// <summary>
    /// Records the run as Running. The person it may name is the run row's <c>sprk_initiatedby</c> and nobody else
    /// (<see cref="IntakeRunStore.ReadRunInitiatorAsync"/>); when that is empty or cannot be read the record names nobody.
    /// </summary>
    /// <param name="requestType">The option value of the request's type, or null for a request without one.</param>
    /// <param name="documentIds">Every document the run covers: its content and the subjects its door fixed.</param>
    public async Task RecordStartAsync(Guid requestId, Guid runId, DateTimeOffset startedAt, int? requestType, IReadOnlyList<Guid> documentIds)
    {
        if (!IsOn)
        {
            return;
        }

        var initiator = await ReadAsync(runId, token => store.ReadRunInitiatorAsync(runId, token)).ConfigureAwait(false);
        await recorder!.RecordRunningAsync(new DurableRunStart
        {
            RunId = runId,
            StartedAt = startedAt,
            TriggerSource = PlaybookRunTriggerSource.Intake,
            Principal = initiator is { } person ? new EntityReference("systemuser", person) : null,
            Regarding = Request(requestId),
            DocumentIds = documentIds,
            Arguments = requestType is { } type
                ? RunArgumentValidator.Validate(Arguments, RunArguments.FromStringMap(
                    new Dictionary<string, string>(StringComparer.Ordinal) { [RequestTypeArgument] = type.ToString(CultureInfo.InvariantCulture) })).Arguments
                : null,
        }).ConfigureAwait(false);
    }

    /// <summary>Records how the run ended. Call it only after the run row's terminal write landed.</summary>
    /// <param name="end">Completed, Failed or Cancelled.</param>
    /// <param name="state">The run's state as stored: its subject documents are compared with the recorded ones.</param>
    /// <param name="errorCode">The stable code of a failure; never text.</param>
    /// <param name="onlyWhenRecorded">Write nothing when the run has no record.</param>
    public async Task RecordEndAsync(
        Guid requestId, Guid runId, PlaybookRunState end, DateTimeOffset endedAt, IntakeRunState state, string? errorCode = null, bool onlyWhenRecorded = false)
    {
        if (!IsOn)
        {
            return;
        }

        // The start is used only when the record has to be created; a start that cannot be read is given as the end.
        var startedAt = onlyWhenRecorded
            ? null
            : await ReadAsync(runId, token => store.ReadRunStartAsync(runId, token)).ConfigureAwait(false);
        await recorder!.RecordEndAsync(new DurableRunEnd
        {
            RunId = runId,
            TriggerSource = PlaybookRunTriggerSource.Intake,
            State = end,
            CompletedAt = endedAt,
            ErrorCode = errorCode,
            StartedAt = startedAt ?? endedAt,
            Regarding = Request(requestId),
            SubjectDocumentIds = state.SubjectDocumentIds ?? [],
            OnlyWhenRecorded = onlyWhenRecorded,
        }).ConfigureAwait(false);
    }

    private static PlaybookRunRegarding Request(Guid requestId) => new(IntakeRunStore.RequestEntity, requestId);

    /// <summary>One read within <see cref="ReadBudget"/>, also when the Dataverse client ignores its token; null when it faults or is too slow.</summary>
    private async Task<T?> ReadAsync<T>(Guid runId, Func<CancellationToken, Task<T?>> read)
        where T : struct
    {
        using var bound = new CancellationTokenSource(ReadBudget, time);
        try
        {
            return await read(bound.Token).WaitAsync(ReadBudget, time).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Intake run {RunId}: a value of its run record could not be read ({ExceptionType}); it is left out", runId, ex.GetType().Name);
            return null;
        }
    }
}
