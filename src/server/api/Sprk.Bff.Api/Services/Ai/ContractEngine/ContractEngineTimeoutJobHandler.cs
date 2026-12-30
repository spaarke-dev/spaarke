using System.Diagnostics;
using System.Text.Json;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Ai.ContractEngine;

/// <summary>
/// The hard timeout of a contract engine dispatch (specialist-legal-agents-contracts-r2 task 014 part B; ADR-052: a scheduled Service Bus
/// message handled by an <see cref="IJobHandler"/>, no timer service). <see cref="IntakeEngineDispatcher"/> schedules one per dispatch
/// (<see cref="ContractEngineJobTypes.Timeout"/>) before it sends the request. When it fires and the dispatch row is STILL Running, the row is
/// closed Failed (<see cref="ContractEngineCodes.Timeout"/>) and the run is ended failed with <see cref="PlaybookRunReasonCodes.TimedOut"/>;
/// a dispatch that already ended (a completion won, or an earlier timeout) changes nothing.
/// </summary>
/// <remarks>
/// <para><b>Not behind the kill switch.</b> Switching the feature off must never leave a run waiting, so a timeout still closes a dispatch
/// that is still running. It acts only through <see cref="PlaybookRunRecordStore.CompleteEngineNodeRunAsync"/>, which finds the row by run id
/// and name, so a message naming an intake run changes nothing.</para>
/// <para>Intake's <see cref="IntakeEngineTimeoutJobHandler"/> never sees these messages (another job type) and refuses a contract operation
/// if one ever reached it. This handler refuses an operation that is not a contract operation. Dependencies are unconditional and cheap; the
/// run records are resolved lazily (they are registered only where the AI services are).</para>
/// <para>ADR-015: ids and closed codes only.</para>
/// </remarks>
public sealed class ContractEngineTimeoutJobHandler : IJobHandler
{
    private readonly IServiceProvider _services;
    private readonly TimeProvider _time;
    private readonly ILogger<ContractEngineTimeoutJobHandler> _logger;

    public ContractEngineTimeoutJobHandler(IServiceProvider services, TimeProvider time, ILogger<ContractEngineTimeoutJobHandler> logger)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string JobType => ContractEngineJobTypes.Timeout;

    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var stopwatch = Stopwatch.StartNew();
        JobOutcome Done() => JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        JobOutcome Poison(string code) => JobOutcome.Poisoned(job.JobId, JobType, code, job.Attempt, stopwatch.Elapsed);

        var parsed = ParsePayload(job.Payload);
        if (parsed is null)
        {
            _logger.LogError("Contract engine timeout job {JobId}: the payload is not a valid dispatch ({Code})", job.JobId, ContractEngineCodes.InvalidPayload);
            return Poison(ContractEngineCodes.InvalidPayload);
        }

        var dispatch = parsed.Value;
        if (!ContractEngineOperations.IsKnown(dispatch.Operation))
        {
            _logger.LogError("Contract engine timeout job {JobId}: the operation is not a contract operation ({Code})", job.JobId, ContractEngineCodes.NotAContractOperation);
            return Poison(ContractEngineCodes.NotAContractOperation);
        }

        using var scope = _logger.BeginScope(new Dictionary<string, object?>
        {
            ["JobId"] = job.JobId,
            ["RunId"] = dispatch.RunId,
            ["Operation"] = dispatch.Operation,
            ["DispatchAttempt"] = dispatch.DispatchAttempt,
        });

        var store = _services.GetService<PlaybookRunRecordStore>();
        if (store is null)
        {
            _logger.LogInformation("Contract run {RunId}: no run records on this stamp; the engine timeout changes nothing", dispatch.RunId);
            return Done();
        }

        // Closes the row if it is still Running and ends the run (only while it is still Running). A row an earlier delivery closed Failed
        // finishes its run here too, so a run is never left Running behind a Failed dispatch; a row that Completed changes nothing.
        var result = await ContractEngineDispatchEnd.EndAsync(
            store, dispatch.RunId, dispatch.Operation, dispatch.DispatchAttempt, PlaybookNodeRunOutcome.Failed, ContractEngineCodes.Timeout, _time.GetUtcNow(), ct)
            .ConfigureAwait(false);

        if (result == EngineNodeRunCompletion.Completed)
        {
            _logger.LogWarning(
                "Contract run {RunId}: no completion for {Operation} attempt {DispatchAttempt} within the hard timeout; the run is ended failed ({Code})",
                dispatch.RunId, dispatch.Operation, dispatch.DispatchAttempt, ContractEngineCodes.Timeout);
            return Done();
        }

        _logger.LogInformation(
            "Contract run {RunId}: {Operation} attempt {DispatchAttempt} is not running ({Result}); the engine timeout changes nothing",
            dispatch.RunId, dispatch.Operation, dispatch.DispatchAttempt, result);
        return Done();
    }

    private static IntakeEngineDispatchId? ParsePayload(JsonDocument? payload)
    {
        if (payload is null || payload.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        try
        {
            var parsed = payload.RootElement.Deserialize<IntakeEngineTimeoutPayload>(IntakeEngineJson.Options);
            if (parsed is null || parsed.Operation is null)
            {
                return null;
            }

            var id = new IntakeEngineDispatchId(parsed.RunId, parsed.Operation, parsed.DispatchAttempt);
            return id.IsValid ? id : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
