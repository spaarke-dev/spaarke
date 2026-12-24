using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Intake.Harnesses;

namespace Sprk.Bff.Api.Services.Ai.ContractEngine;

/// <summary>One staged input of a <see cref="ContractEngineOperations.LibraryGrid"/> dispatch: a safe plain name (without the layout's suffix) and its bytes.</summary>
/// <param name="Name">The plain name, for example <c>msa-acme</c>; the service adds <c>.review.json</c> or <c>.clauses.json</c> and the folder.</param>
/// <param name="Content">The JSON bytes: 1 byte to <see cref="ContractEngineLimits.MaxLibraryGridFileBytes"/>.</param>
public sealed record ContractEngineInputFile(string Name, byte[] Content);

/// <summary>
/// One request to run a contract engine operation for a contract review run (specialist-legal-agents-contracts-r2 task 014 part B). The
/// run is the <c>sprk_playbookrun</c> row the review identity wrote (task 012); every staging path derives from its id.
/// </summary>
public sealed record ContractEngineDispatchRequest
{
    public required Guid RunId { get; init; }

    /// <summary>One of <see cref="ContractEngineOperations"/>.</summary>
    public required string Operation { get; init; }

    /// <summary>1 for the first dispatch of the operation for this run; a second pass over the same operation uses a higher attempt.</summary>
    public int DispatchAttempt { get; init; } = 1;

    public string? CorrelationId { get; init; }

    /// <summary>Opens the submitted draft. Required for <c>review-segment</c> and <c>markup</c>; not allowed for <c>library-grid</c> and <c>export-playbook</c>, which have no source.</summary>
    public Func<CancellationToken, Task<Stream>>? OpenSource { get; init; }

    /// <summary><c>markup</c> only, optional: the clause-topics map, staged at <c>in/markup/{attempt}/clause-topics.json</c>.</summary>
    public byte[]? ClauseTopicsJson { get; init; }

    /// <summary><c>library-grid</c> only, required: <c>topics.json</c>.</summary>
    public byte[]? TopicsJson { get; init; }

    /// <summary><c>library-grid</c> only: <c>reviews/NAME.review.json</c>, 1 to <see cref="ContractEngineLimits.MaxLibraryGridReviewFiles"/>.</summary>
    public IReadOnlyList<ContractEngineInputFile> Reviews { get; init; } = [];

    /// <summary><c>library-grid</c> only, optional: <c>clauses/NAME.clauses.json</c>, up to <see cref="ContractEngineLimits.MaxLibraryGridClausesFiles"/>.</summary>
    public IReadOnlyList<ContractEngineInputFile> Clauses { get; init; } = [];

    /// <summary><c>export-playbook</c> only, required: <c>playbook.json</c> (<c>playbook_parse.py</c>'s output), 1 byte to <see cref="ContractEngineLimits.MaxExportPlaybookFileBytes"/>.</summary>
    public byte[]? PlaybookJson { get; init; }

    /// <summary><c>export-playbook</c> only, required: <c>catalogue.json</c> (the generated topics catalogue), 1 byte to <see cref="ContractEngineLimits.MaxExportPlaybookFileBytes"/>.</summary>
    public byte[]? CatalogueJson { get; init; }

    /// <summary><c>export-playbook</c> only, optional: <c>preface.json</c> (the <c>[kind, text]</c> pairs placed before the table), 1 byte to <see cref="ContractEngineLimits.MaxExportPlaybookFileBytes"/>.</summary>
    public byte[]? PrefaceJson { get; init; }
}

/// <summary>The closed set of results of <see cref="ContractEngineDispatchService.DispatchAsync"/>.</summary>
public enum ContractEngineDispatchStatus
{
    /// <summary>The Running dispatch row is written and the request is on its way; <see cref="ContractEngineDispatchResult.Key"/> names the dispatch.</summary>
    Dispatched,

    /// <summary>The kill switch is off: nothing was written, staged or sent.</summary>
    Disabled,

    /// <summary>The request breaks a rule (<see cref="ContractEngineDispatchResult.Code"/>): nothing was written, staged or sent.</summary>
    InputInvalid,

    /// <summary>The run was ended failed (<see cref="ContractEngineDispatchResult.Code"/>): no request is in flight that anything will act on.</summary>
    RunFailed,
}

/// <summary>The result of one dispatch: a status, and the dispatch key or a closed <see cref="ContractEngineCodes"/> code.</summary>
public sealed record ContractEngineDispatchResult(ContractEngineDispatchStatus Status, string? Key = null, string? Code = null)
{
    internal static ContractEngineDispatchResult Dispatched(string? key) => new(ContractEngineDispatchStatus.Dispatched, key);

    internal static ContractEngineDispatchResult Disabled() => new(ContractEngineDispatchStatus.Disabled);

    internal static ContractEngineDispatchResult Invalid(string code) => new(ContractEngineDispatchStatus.InputInvalid, Code: code);

    internal static ContractEngineDispatchResult Failed(string code) => new(ContractEngineDispatchStatus.RunFailed, Code: code);
}

/// <summary>
/// Starts one engine-job operation (<see cref="ContractEngineOperations"/>) for a contract review run, through the intake engine plumbing
/// (specialist-legal-agents-contracts-r2 task 014 part B; ADR-052: the engines run in the engine job, not the BFF; ADR-004 claim check).
/// </summary>
/// <remarks>
/// <para><b>Order.</b> (1) the kill switch (<see cref="ContractEngineOptions"/>, ADR-032), before anything is read: off writes, stages and
/// sends nothing; (2) validation of the operation and of every input, before anything is written; (3) the run must be a contract review run
/// that is still Running; (4) the Running dispatch row (<see cref="PlaybookRunRecordStore.CreateEngineDispatchRowAsync"/>) is written FIRST,
/// and if that fails nothing is dispatched and the run is ended failed with an existing failure code; (5) the inputs are staged; (6) the
/// request is sent through <see cref="IntakeEngineDispatcher"/> with <see cref="ContractEngineJobTypes.Timeout"/>. A failure after (4) closes
/// the row and ends the run failed, so a dispatch is never left half done and the completion handler never has to refuse a dispatch it
/// recorded.</para>
/// <para><b>Our switch before the dispatcher's hold.</b> The dispatcher's own "no engine configured" hold reads <c>IntakePipeline:Engine</c>;
/// this service checks its own switch first, so intake's configuration never decides whether a contract dispatch is allowed.</para>
/// <para><b>Dependencies.</b> The run records (<see cref="PlaybookRunRecordStore"/>) are registered only where the AI services are, so they
/// are resolved lazily, after the kill switch. Everything the constructor takes is registered unconditionally and is cheap (ADR-032).</para>
/// <para><b>ADR-015.</b> Logs carry the run id, the operation, the attempt and a closed outcome code; never an input, a name or an exception message.</para>
/// <para>§11: <i>Existing</i> - <see cref="IntakeEngineDispatcher"/> and <see cref="IntakeEngineStaging"/> (reused as they are),
/// <see cref="PlaybookRunRecordStore"/> (the one writer of the run rows). <i>Extension</i> - none of them knows the contract operations'
/// input layout, the kill switch, or the dispatch row; a second dispatcher was rejected (consolidation-r1). <i>Cost of doing nothing</i> -
/// the review functions (tasks 020, 021, 022) cannot run an engine, and a dispatch without a recorded row would be refused at completion.</para>
/// </remarks>
public sealed class ContractEngineDispatchService
{
    /// <summary>A plain input name: ASCII letters and digits, then letters, digits, dot, dash and underscore. The engine job's own check is looser; this is stricter.</summary>
    private static readonly Regex SafeName = new(
        "^[A-Za-z0-9][A-Za-z0-9._-]{0,149}$", RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));

    private const string TopicsFile = "topics.json";
    private const string PlaybookFile = "playbook.json";
    private const string CatalogueFile = "catalogue.json";
    private const string PrefaceFile = "preface.json";
    private const string ReviewsFolder = "reviews/";
    private const string ClausesFolder = "clauses/";
    private const string ReviewSuffix = ".review.json";
    private const string ClausesSuffix = ".clauses.json";

    private readonly IOptionsMonitor<ContractEngineOptions> _options;
    private readonly IntakeEngineDispatcher _dispatcher;
    private readonly IntakeEngineStaging _staging;
    private readonly IServiceProvider _services;
    private readonly TimeProvider _time;
    private readonly ILogger<ContractEngineDispatchService> _logger;

    public ContractEngineDispatchService(
        IOptionsMonitor<ContractEngineOptions> options,
        IntakeEngineDispatcher dispatcher,
        IntakeEngineStaging staging,
        IServiceProvider services,
        TimeProvider time,
        ILogger<ContractEngineDispatchService> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _staging = staging ?? throw new ArgumentNullException(nameof(staging));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The dispatch of <paramref name="request"/>; see the type remarks for the order. Never throws for a rule or a store fault: those are results.</summary>
    public async Task<ContractEngineDispatchResult> DispatchAsync(ContractEngineDispatchRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        // 1. Our own switch, before anything else (and before the dispatcher's own hold, which reads intake's configuration).
        if (!_options.CurrentValue.Enabled)
        {
            _logger.LogInformation(
                "Contract run {RunId}: {Operation} attempt {DispatchAttempt} not dispatched ({Code})", request.RunId, SafeOperation(request.Operation), request.DispatchAttempt, "disabled");
            return ContractEngineDispatchResult.Disabled();
        }

        // 2. Validation: the operation, the ids and every input, before anything is written, staged or sent.
        if (Validate(request) is { } invalid)
        {
            _logger.LogWarning(
                "Contract run {RunId}: {Operation} attempt {DispatchAttempt} refused ({Code})", request.RunId, SafeOperation(request.Operation), request.DispatchAttempt, invalid);
            return ContractEngineDispatchResult.Invalid(invalid);
        }

        var id = new IntakeEngineDispatchId(request.RunId, request.Operation, request.DispatchAttempt);
        var store = _services.GetService<PlaybookRunRecordStore>();
        if (store is null)
        {
            _logger.LogError(
                "Contract run {RunId}: {Operation} attempt {DispatchAttempt} not dispatched ({Code})", id.RunId, id.Operation, id.DispatchAttempt, ContractEngineCodes.RunStoreUnavailable);
            return ContractEngineDispatchResult.Failed(ContractEngineCodes.RunStoreUnavailable);
        }

        // 3. The run must be a contract review run that is still running.
        //    A read fault is a result, like a missing store: nothing was written, staged or sent (intake-r1 review nit).
        ReviewRunHeader? header;
        try
        {
            header = await store.GetReviewRunHeaderAsync(id.RunId, _time.GetUtcNow(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogError(
                "Contract run {RunId}: {Operation} attempt {DispatchAttempt} not dispatched ({Code}, {ExceptionType})",
                id.RunId, id.Operation, id.DispatchAttempt, ContractEngineCodes.RunStoreUnavailable, ex.GetType().Name);
            return ContractEngineDispatchResult.Failed(ContractEngineCodes.RunStoreUnavailable);
        }

        if (header is null || header.State != PlaybookRunState.Running)
        {
            var code = header is null ? ContractEngineCodes.RunNotFound : ContractEngineCodes.RunNotRunning;
            _logger.LogWarning("Contract run {RunId}: {Operation} attempt {DispatchAttempt} refused ({Code})", id.RunId, id.Operation, id.DispatchAttempt, code);
            return ContractEngineDispatchResult.Invalid(code);
        }

        if (!_staging.IsConfigured)
        {
            return await EndFailedAsync(store, id, rowWritten: false, ContractEngineCodes.NotConfigured).ConfigureAwait(false);
        }

        // 4. The Running row FIRST. If it cannot be written nothing is dispatched: a request with no recorded row would be refused at
        // completion and the run would sit stuck. One row per dispatch: a repeat finds the Running row and goes on (the engine request is
        // idempotent per dispatch key); an attempt that already ended is refused, with no new row.
        EngineDispatchRow row;
        try
        {
            row = await store.CreateEngineDispatchRowAsync(id.RunId, id.Operation, id.DispatchAttempt, _time.GetUtcNow(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogError(
                "Contract run {RunId}: {Operation} attempt {DispatchAttempt} not dispatched ({Code}, {ExceptionType})",
                id.RunId, id.Operation, id.DispatchAttempt, ContractEngineCodes.RowWriteFailed, ex.GetType().Name);
            return await EndFailedAsync(store, id, rowWritten: false, ContractEngineCodes.RowWriteFailed).ConfigureAwait(false);
        }

        if (row == EngineDispatchRow.AlreadyEnded)
        {
            _logger.LogWarning(
                "Contract run {RunId}: {Operation} attempt {DispatchAttempt} not dispatched ({Code})", id.RunId, id.Operation, id.DispatchAttempt, ContractEngineCodes.DispatchAlreadyEnded);
            return await EndFailedAsync(store, id, rowWritten: false, ContractEngineCodes.DispatchAlreadyEnded).ConfigureAwait(false);
        }

        // 4b. The run-row touch (task 020, decisions row 70): the run's 60-minute staleness counts from THIS step, and the conditional write
        // doubles as the K2 check: a run that was cancelled or ended since the header read above is not Running, so nothing is staged or sent.
        bool touched;
        try
        {
            touched = await store.TouchRunIfRunningAsync(id.RunId, _time.GetUtcNow(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogError(
                "Contract run {RunId}: {Operation} attempt {DispatchAttempt} not dispatched ({Code}, {ExceptionType})",
                id.RunId, id.Operation, id.DispatchAttempt, ContractEngineCodes.RowWriteFailed, ex.GetType().Name);
            return await EndFailedAsync(store, id, rowWritten: true, ContractEngineCodes.RowWriteFailed).ConfigureAwait(false);
        }

        if (!touched)
        {
            _logger.LogWarning(
                "Contract run {RunId}: {Operation} attempt {DispatchAttempt} not dispatched ({Code})", id.RunId, id.Operation, id.DispatchAttempt, ContractEngineCodes.RunNotRunning);
            await EndFailedAsync(store, id, rowWritten: true, ContractEngineCodes.RunNotRunning).ConfigureAwait(false);
            return ContractEngineDispatchResult.Invalid(ContractEngineCodes.RunNotRunning);
        }

        // 5-6. Stage the inputs, then send. A failure here closes the row and ends the run: it is never left Running with nothing in flight.
        IntakeHarnessStepOutcome outcome;
        try
        {
            await StageInputsAsync(request, id, ct).ConfigureAwait(false);
            outcome = await _dispatcher.DispatchAsync(
                new IntakeEngineDispatchRequest
                {
                    RunId = id.RunId,
                    Operation = id.Operation,
                    DispatchAttempt = id.DispatchAttempt,
                    CorrelationId = request.CorrelationId,
                    OpenSource = request.OpenSource,
                    TimeoutJobType = ContractEngineJobTypes.Timeout,
                },
                ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                "Contract run {RunId}: {Operation} attempt {DispatchAttempt} dispatch failed ({Code}, {ExceptionType})",
                id.RunId, id.Operation, id.DispatchAttempt, ContractEngineCodes.DispatchFailed, ex.GetType().Name);
            await EndFailedAsync(store, id, rowWritten: true, ContractEngineCodes.DispatchFailed).ConfigureAwait(false);
            if (ex is OperationCanceledException && ct.IsCancellationRequested)
            {
                throw;
            }

            return ContractEngineDispatchResult.Failed(ContractEngineCodes.DispatchFailed);
        }

        if (outcome.Kind != IntakeHarnessStepOutcomeKind.Dispatched)
        {
            // The dispatcher held it (no engine configured on this stamp): nothing was sent, so the row and the run are ended here.
            return await EndFailedAsync(store, id, rowWritten: true, ContractEngineCodes.NotConfigured).ConfigureAwait(false);
        }

        _logger.LogInformation(
            "Contract run {RunId}: {Operation} attempt {DispatchAttempt} dispatched", id.RunId, id.Operation, id.DispatchAttempt);
        return ContractEngineDispatchResult.Dispatched(outcome.ExecutionId ?? id.Key);
    }

    /// <summary>The first rule the request breaks, as a closed code, or null. Pure: nothing is read or written.</summary>
    internal static string? Validate(ContractEngineDispatchRequest request)
    {
        if (!ContractEngineOperations.IsKnown(request.Operation))
        {
            return ContractEngineCodes.OperationUnknown;
        }

        if (!new IntakeEngineDispatchId(request.RunId, request.Operation, request.DispatchAttempt).IsValid)
        {
            return ContractEngineCodes.DispatchInvalid;
        }

        return request.Operation switch
        {
            ContractEngineOperations.LibraryGrid => ValidateLibraryGrid(request),
            ContractEngineOperations.ExportPlaybook => ValidateExportPlaybook(request),
            ContractEngineOperations.Markup => ValidateSourceOperation(request) ?? ValidateClauseTopics(request),
            _ => ValidateSourceOperation(request) ?? (request.ClauseTopicsJson is not null ? ContractEngineCodes.InputsNotAllowed : null),
        };
    }

    private static string? ValidateSourceOperation(ContractEngineDispatchRequest request)
    {
        if (request.OpenSource is null)
        {
            return ContractEngineCodes.SourceRequired;
        }

        return HasLibraryGridInputs(request) || HasExportPlaybookInputs(request) ? ContractEngineCodes.InputsNotAllowed : null;
    }

    // A null collection is an empty one: a caller that set Reviews or Clauses to null gets the rules for none, never a NullReferenceException.
    private static IReadOnlyList<ContractEngineInputFile> ReviewsOf(ContractEngineDispatchRequest request) => request.Reviews ?? [];

    private static IReadOnlyList<ContractEngineInputFile> ClausesOf(ContractEngineDispatchRequest request) => request.Clauses ?? [];

    private static bool HasLibraryGridInputs(ContractEngineDispatchRequest request) =>
        request.TopicsJson is not null || ReviewsOf(request).Count > 0 || ClausesOf(request).Count > 0;

    private static bool HasExportPlaybookInputs(ContractEngineDispatchRequest request) =>
        request.PlaybookJson is not null || request.CatalogueJson is not null || request.PrefaceJson is not null;

    private static string? ValidateClauseTopics(ContractEngineDispatchRequest request) =>
        request.ClauseTopicsJson is null || (request.ClauseTopicsJson.Length >= 1 && request.ClauseTopicsJson.Length <= ContractEngineLimits.MaxLibraryGridFileBytes)
            ? null
            : ContractEngineCodes.InputFileSize;

    private static string? ValidateLibraryGrid(ContractEngineDispatchRequest request)
    {
        if (request.OpenSource is not null || request.ClauseTopicsJson is not null || HasExportPlaybookInputs(request))
        {
            return ContractEngineCodes.InputsNotAllowed;
        }

        var reviews = ReviewsOf(request);
        var clauses = ClausesOf(request);
        if (request.TopicsJson is null || reviews.Count < 1)
        {
            return ContractEngineCodes.InputsMissing;
        }

        if (reviews.Count > ContractEngineLimits.MaxLibraryGridReviewFiles || clauses.Count > ContractEngineLimits.MaxLibraryGridClausesFiles)
        {
            return ContractEngineCodes.InputTooMany;
        }

        var nameCode = ValidateNames(reviews) ?? ValidateNames(clauses);
        if (nameCode is not null)
        {
            return nameCode;
        }

        long total = 0;
        foreach (var length in new[] { request.TopicsJson.Length }.Concat(reviews.Select(f => f.Content?.Length ?? 0)).Concat(clauses.Select(f => f.Content?.Length ?? 0)))
        {
            if (length < 1 || length > ContractEngineLimits.MaxLibraryGridFileBytes)
            {
                return ContractEngineCodes.InputFileSize;
            }

            total += length;
        }

        return total > ContractEngineLimits.MaxLibraryGridTotalInputBytes ? ContractEngineCodes.InputTotalSize : null;
    }

    private static string? ValidateExportPlaybook(ContractEngineDispatchRequest request)
    {
        if (request.OpenSource is not null || request.ClauseTopicsJson is not null || HasLibraryGridInputs(request))
        {
            return ContractEngineCodes.InputsNotAllowed;
        }

        if (request.PlaybookJson is null || request.CatalogueJson is null)
        {
            return ContractEngineCodes.InputsMissing;
        }

        long total = 0;
        foreach (var file in new[] { request.PlaybookJson, request.CatalogueJson, request.PrefaceJson })
        {
            if (file is null)
            {
                continue; // the preface is optional
            }

            if (file.Length < 1 || file.Length > ContractEngineLimits.MaxExportPlaybookFileBytes)
            {
                return ContractEngineCodes.InputFileSize;
            }

            total += file.Length;
        }

        return total > ContractEngineLimits.MaxExportPlaybookTotalInputBytes ? ContractEngineCodes.InputTotalSize : null;
    }

    private static string? ValidateNames(IReadOnlyList<ContractEngineInputFile> files)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (file is null || file.Name is null || file.Content is null || !SafeName.IsMatch(file.Name) || file.Name.Contains("..", StringComparison.Ordinal))
            {
                return ContractEngineCodes.InputNameInvalid;
            }

            if (!seen.Add(file.Name))
            {
                return ContractEngineCodes.InputNameDuplicate;
            }
        }

        return null;
    }

    /// <summary>Stages the operation's own inputs under <c>{runId}/in/{operation}/{attempt}/</c> (the layout the engine job reads); the source, if any, is the dispatcher's.</summary>
    private async Task StageInputsAsync(ContractEngineDispatchRequest request, IntakeEngineDispatchId id, CancellationToken ct)
    {
        var prefix = ContractEnginePaths.InputPrefix(id);
        switch (id.Operation)
        {
            case ContractEngineOperations.Markup when request.ClauseTopicsJson is { } clauseTopics:
                await StageAsync(ContractEnginePaths.ClauseTopics(id), clauseTopics, ct).ConfigureAwait(false);
                break;

            case ContractEngineOperations.LibraryGrid:
                await StageAsync(prefix + TopicsFile, request.TopicsJson!, ct).ConfigureAwait(false);
                foreach (var review in ReviewsOf(request))
                {
                    await StageAsync(prefix + ReviewsFolder + review.Name + ReviewSuffix, review.Content, ct).ConfigureAwait(false);
                }

                foreach (var clauses in ClausesOf(request))
                {
                    await StageAsync(prefix + ClausesFolder + clauses.Name + ClausesSuffix, clauses.Content, ct).ConfigureAwait(false);
                }

                break;

            case ContractEngineOperations.ExportPlaybook:
                await StageAsync(prefix + PlaybookFile, request.PlaybookJson!, ct).ConfigureAwait(false);
                await StageAsync(prefix + CatalogueFile, request.CatalogueJson!, ct).ConfigureAwait(false);
                if (request.PrefaceJson is { } preface)
                {
                    await StageAsync(prefix + PrefaceFile, preface, ct).ConfigureAwait(false);
                }

                break;
        }
    }

    private Task StageAsync(string blobName, byte[] content, CancellationToken ct) =>
        _staging.StageIfAbsentAsync(blobName, _ => Task.FromResult<Stream>(new MemoryStream(content, writable: false)), IntakeEngineStaging.JsonContentType, ct);

    /// <summary>
    /// Ends a dispatch that cannot go on: closes its row Failed (when one was written) and ends the run failed with an EXISTING failure code
    /// (<see cref="ContractEngineCodes.RunFailureCode"/> of <paramref name="resultCode"/>, which a read maps to a category). The run is ended
    /// whatever the row write did. Best effort and never throws: it runs after the fault, with no cancellation, and a failure here is logged
    /// by type only (the run then ends by the read-time stale rule).
    /// </summary>
    private async Task<ContractEngineDispatchResult> EndFailedAsync(
        PlaybookRunRecordStore store, IntakeEngineDispatchId id, bool rowWritten, string resultCode)
    {
        var now = _time.GetUtcNow();
        if (rowWritten)
        {
            await TryAsync(() => ContractEngineDispatchEnd.EndAsync(
                store, id.RunId, id.Operation, id.DispatchAttempt, PlaybookNodeRunOutcome.Failed, resultCode, now, CancellationToken.None)).ConfigureAwait(false);
        }

        // Always attempted, whatever the row write did: the run must not be left Running.
        await TryAsync(() => store.FailRunIfRunningAsync(id.RunId, ContractEngineCodes.RunFailureCode(resultCode), now, CancellationToken.None)).ConfigureAwait(false);
        return ContractEngineDispatchResult.Failed(resultCode);

        async Task TryAsync(Func<Task> step)
        {
            try
            {
                await step().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    "Contract run {RunId}: {Operation} attempt {DispatchAttempt} could not be ended ({Code}, {ExceptionType})",
                    id.RunId, id.Operation, id.DispatchAttempt, resultCode, ex.GetType().Name);
            }
        }
    }

    /// <summary>The operation as it may be logged: a known one, else a fixed token (a name the caller sent is never logged).</summary>
    private static string SafeOperation(string? operation) => ContractEngineOperations.IsKnown(operation) ? operation! : "unknown";
}

/// <summary>The staged input paths of the contract operations, derived from the dispatch id (the layout <c>envelope.py</c> reads).</summary>
internal static class ContractEnginePaths
{
    /// <summary><c>{runId}/in/{operation}/{attempt}/</c>.</summary>
    internal static string InputPrefix(IntakeEngineDispatchId id) =>
        string.Create(CultureInfo.InvariantCulture, $"{id.RunId:D}/in/{id.Operation}/{id.DispatchAttempt}/");

    /// <summary><c>{runId}/in/markup/{attempt}/clause-topics.json</c> (markup's optional <c>--clause-topics</c> file).</summary>
    internal static string ClauseTopics(IntakeEngineDispatchId id) =>
        string.Create(CultureInfo.InvariantCulture, $"{id.RunId:D}/in/{ContractEngineOperations.Markup}/{id.DispatchAttempt}/clause-topics.json");
}
