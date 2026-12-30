using Microsoft.AspNetCore.Mvc;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Onboarding;

namespace Sprk.Bff.Api.Api.Onboarding;

/// <summary>
/// <c>POST /api/onboarding/batches/{batchId}/owner-answers</c> (data-onboarding task 015 slice 4e-2): the import job asks who owns the
/// rows it is about to write. Reads only.
/// </summary>
/// <remarks>
/// <para><b>Who:</b> <see cref="OwnerAnswersAuthorizationFilter"/>, before anything about the batch is read.</para>
/// <para><b>Which batch:</b> <see cref="Decide"/>. While it is Loading, the identity that claimed it, under an approval that holds;
/// while it is Staged, so the rows can be counted before the approval, a batch nobody else claimed. Any other batch is the one 404 a
/// batch that does not exist gets.</para>
/// <para><b>An empty loader</b> of a Staged or Loading batch counts as empty only while the application's read of the secured column is
/// proven (<see cref="SecuredColumnReadProof"/>); without the proof the route is unavailable. The proof is made for the call that needs
/// it and not kept.</para>
/// <para><b>The batch's fallback team</b> (task 035): the chosen one while Staged, the approved one while Loading. This route is unavailable
/// too when a value of the two cannot be read, or one reads empty without that proof (<see cref="FallbackTeamColumns"/>).</para>
/// <para><b>An approval that does not hold</b> is told of a Loading batch only while the two teams are known in the same sense; else the gate,
/// and so <see cref="PersonAnswersEndpoints"/> too, is unavailable.</para>
/// <para><b>In an own file, not in <c>OnboardingAdminEndpoints</c>:</b> that group is for people, each route behind the batch approver
/// team; this one is for an application and accepts no person's token.</para>
/// </remarks>
public static class OwnerAnswersEndpoints
{
    /// <summary>The body is not valid (400; nothing answered).</summary>
    public const string InvalidRequestCode = "ONBOARDING_OWNER_ANSWERS_INVALID_REQUEST";

    /// <summary>The body is larger than <see cref="OwnerAnswersRequestReader.MaxBodyBytes"/> (413; nothing answered).</summary>
    public const string TooLargeCode = "ONBOARDING_OWNER_ANSWERS_TOO_LARGE";

    /// <summary>The team columns this route's answers rest on; <see cref="ImportBatchStore.ReadWithLoaderAsync(Guid, IReadOnlyCollection{string}, CancellationToken)"/>
    /// always reads them.</summary>
    private static readonly string[] TeamColumns = [ImportBatchStore.FallbackTeamColumn, ImportBatchStore.ApprovedFallbackTeamColumn];

    /// <summary>Maps the route. The path is a literal because the route authorization guard reads paths from source.</summary>
    public static IEndpointRouteBuilder MapOwnerAnswersEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/onboarding/batches/{batchId:guid}/owner-answers", AnswerAsync)
            .RequireAuthorization()
            .AddOwnerAnswersAuthorizationFilter()
            .RequireRateLimiting("job-submission")
            .WithMetadata(new RequestSizeLimitAttribute(OwnerAnswersRequestReader.MaxBodyBytes))
            .WithTags("Onboarding")
            .WithName("AnswerImportBatchOwners")
            .WithSummary("Answer who owns the rows an import batch is about to write (the import job only)")
            .Produces<OwnerAnswersResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        return app;
    }

    /// <summary>What the batch allows this caller.</summary>
    internal enum Gate
    {
        /// <summary>The route's one 404.</summary>
        NotFound,

        /// <summary>The route's one 503.</summary>
        Unavailable,

        /// <summary>The questions are answered.</summary>
        Open,
    }

    /// <summary>Whether the batch rule turns on the loader being empty: the status allows questions, and the column held nothing.</summary>
    internal static bool DependsOnAnEmptyLoader(ImportBatchLoaderRead? read) =>
        read is { Batch.Status: ImportBatchStatus.Staged or ImportBatchStatus.Loading, LoaderIsReadable: true, LoaderId: null };

    /// <summary>Whether the batch rule turns on the two teams: the caller claimed the Loading batch, and its approval does not hold as read.</summary>
    internal static bool DependsOnTheFallbackTeams(ImportBatchLoaderRead? read, Guid caller) =>
        read is { Batch: { Status: ImportBatchStatus.Loading, ApprovedFieldsMatch: false }, LoaderId: { } loader } && loader == caller;

    /// <summary>The batch rule. <c>Reason</c> is for the log only.</summary>
    /// <param name="read">The batch and its loader.</param>
    /// <param name="caller">The calling application's user.</param>
    /// <param name="emptyLoaderIsProven">True only when an empty loader is proven to be empty.</param>
    /// <param name="teamsAreKnown">True only when the chosen and the approved team are known (<see cref="FallbackTeamColumns"/>); asked only
    /// when <see cref="DependsOnTheFallbackTeams"/>.</param>
    internal static (Gate Gate, string Reason) Decide(ImportBatchLoaderRead? read, Guid caller, bool emptyLoaderIsProven, bool teamsAreKnown) => read switch
    {
        null => (Gate.NotFound, "no_such_batch"),
        { Batch.Status: not (ImportBatchStatus.Staged or ImportBatchStatus.Loading) } => (Gate.NotFound, "wrong_status"),
        { LoaderIsReadable: false } => (Gate.Unavailable, "loader_unreadable"),
        { LoaderId: null } when !emptyLoaderIsProven => (Gate.Unavailable, "loader_read_unproven"),
        { LoaderId: { } loader } when loader != caller => (Gate.NotFound, "another_loader"),
        { Batch.Status: ImportBatchStatus.Staged } => (Gate.Open, "staged"),
        { LoaderId: null } => (Gate.NotFound, "no_loader"),
        { Batch.ApprovedFieldsMatch: false } when !teamsAreKnown => (Gate.Unavailable, "fallback_team_unknown"),
        { Batch.ApprovedFieldsMatch: false } => (Gate.NotFound, "approval_not_holding"),
        _ => (Gate.Open, "loading"),
    };

    /// <summary>A route call the gate has judged.</summary>
    /// <param name="Read">The batch, when the call is open.</param>
    /// <param name="Reason">Why it is open, for the log.</param>
    /// <param name="Refusal">The answer that ends the call; null when it is open.</param>
    internal readonly record struct OpenedBatch(ImportBatchLoaderRead Read, string Reason, IResult? Refusal)
    {
        /// <summary>The status the answers are given under.</summary>
        internal string AnswerStatus =>
            Read.Batch.Status == ImportBatchStatus.Loading ? OwnerAnswersContract.LoadingStatus : OwnerAnswersContract.StagedStatus;
    }

    /// <summary>
    /// The gate of a call about a batch, behind <see cref="OwnerAnswersAuthorizationFilter"/>: the caller, the batch with its loader, the
    /// proof an empty loader needs, whether the teams are known when the approval does not hold, and <see cref="Decide"/>. One code for this
    /// route and <see cref="PersonAnswersEndpoints"/>.
    /// </summary>
    /// <param name="answers">What the route answers, for the log.</param>
    /// <param name="extraColumns">Batch columns the route needs beside those of the gate, from the same read.</param>
    internal static async Task<OpenedBatch> OpenAsync(
        string answers, Guid batchId, IReadOnlyCollection<string> extraColumns, HttpContext http, ImportBatchStore batches,
        IGenericEntityService dataverse, ILogger logger, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (OwnerAnswersAuthorizationFilter.CallerOf(http) is not { } caller)
        {
            return Refused(OwnerAnswersAuthorizationFilter.Unavailable(http));
        }

        ImportBatchLoaderRead? read;
        bool emptyLoaderIsProven, teamsAreKnown;
        try
        {
            read = await batches.ReadWithLoaderAsync(batchId, extraColumns, ct).ConfigureAwait(false);
            emptyLoaderIsProven = DependsOnAnEmptyLoader(read)
                && await new SecuredColumnReadProof(dataverse, ImportBatchStore.EntityName, ImportBatchStore.LoadedByColumn, logger)
                    .IsProvenAsync(ct).ConfigureAwait(false);
            teamsAreKnown = DependsOnTheFallbackTeams(read, caller)
                && await FallbackTeamColumns.AreKnownAsync(read!.Batch, TeamColumns, dataverse, logger, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError("{Answers} for batch {BatchId}: the batch could not be read ({Fault})", answers, batchId, ex.GetType().Name);
            return Refused(OwnerAnswersAuthorizationFilter.Unavailable(http));
        }

        var (gate, reason) = Decide(read, caller, emptyLoaderIsProven, teamsAreKnown);
        if (gate == Gate.NotFound)
        {
            logger.LogInformation("{Answers} for batch {BatchId} refused to {CallerId} ({Reason})", answers, batchId, caller, reason);
            return Refused(ImportBatchAuthorizationFilter.BatchNotFound(http));
        }

        if (gate == Gate.Unavailable)
        {
            logger.LogError("{Answers} for batch {BatchId}: the batch could not be read ({Fault})", answers, batchId, reason);
            return Refused(OwnerAnswersAuthorizationFilter.Unavailable(http));
        }

        return new OpenedBatch(read!, reason, null);

        static OpenedBatch Refused(IResult refusal) => new(null!, "", refusal);
    }

    private static async Task<IResult> AnswerAsync(
        Guid batchId, HttpContext http, ImportBatchStore batches, IGenericEntityService dataverse, OwnerAnswersService service,
        ILoggerFactory loggers, CancellationToken ct)
    {
        var logger = loggers.CreateLogger(typeof(OwnerAnswersEndpoints).FullName!);
        var opened = await OpenAsync("Owner answers", batchId, [], http, batches, dataverse, logger, ct).ConfigureAwait(false);
        if (opened.Refusal is { } refusal)
        {
            return refusal;
        }

        var batch = opened.Read.Batch;
        if (!await FallbackTeamColumns.AreKnownAsync(batch, TeamColumns, dataverse, logger, ct).ConfigureAwait(false))
        {
            logger.LogError("Owner answers for batch {BatchId}: its fallback team could not be read", batchId);
            return OwnerAnswersAuthorizationFilter.Unavailable(http);
        }

        if (await ReadBodyAsync(http.Request, OwnerAnswersRequestReader.MaxBodyBytes, ct).ConfigureAwait(false) is not { } body)
        {
            return Problem(http, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", TooLargeCode, "The request is too large; ask fewer questions.");
        }

        var (questions, invalidField) = OwnerAnswersRequestReader.Read(body.Span);
        if (questions is null)
        {
            return Problem(http, StatusCodes.Status400BadRequest, "Invalid Request", InvalidRequestCode,
                $"The request's {invalidField} is missing or not valid.");
        }

        // The approver's report is built while the batch is Staged, so only then is the team shown; the load itself needs its id alone.
        var isStaged = batch.Status == ImportBatchStatus.Staged;
        var team = isStaged ? batch.FallbackTeamId : batch.ApprovedFallbackTeamId;
        var answers = await service.AnswerAsync(questions, team, ct).ConfigureAwait(false);
        var shownTeam = isStaged && team is { } chosen ? await service.FallbackTeamAsync(chosen, ct).ConfigureAwait(false) : null;
        logger.LogInformation(
            "Owner answers for batch {BatchId} ({Status}): {Owned} owned, {Secure} secure, {Refused} refused, by the fallback team "
            + "{WithoutSource} without an owner source and {ActingUserRefused} with an acting user who may not own them",
            batchId, opened.Reason, answers.Count(a => a.State == OwnerAnswersContract.OwnedState),
            answers.Count(a => a.State == OwnerAnswersContract.SecureState), answers.Count(a => a.State == OwnerAnswersContract.RefusedState),
            answers.Count(a => a.Reason == OwnerAnswersContract.NoOwnerSourceReason),
            answers.Count(a => a.Reason == OwnerAnswersContract.ActingUserRefusedReason));
        return Results.Ok(new OwnerAnswersResponse(opened.AnswerStatus, answers, service.ConferringColumns(questions), shownTeam));
    }

    /// <summary>The body, or null when it is larger than <paramref name="bound"/> bytes; never more than the bound is held.</summary>
    internal static async Task<ReadOnlyMemory<byte>?> ReadBodyAsync(HttpRequest request, int bound, CancellationToken ct)
    {
        if (request.ContentLength > bound)
        {
            return null;
        }

        var buffer = new byte[bound + 1];
        try
        {
            var length = await request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
            // Not "cond ? null : memory": that null converts through the array operator to an empty body, not to no body.
            return length > bound ? (ReadOnlyMemory<byte>?)null : buffer.AsMemory(0, length);
        }
        catch (BadHttpRequestException ex)
        {
            // Kestrel's own bound (413) is the same answer; any other unreadable body is an empty one, which is not valid.
            return ex.StatusCode == StatusCodes.Status413PayloadTooLarge ? (ReadOnlyMemory<byte>?)null : ReadOnlyMemory<byte>.Empty;
        }
    }

    internal static IResult Problem(HttpContext http, int status, string title, string code, string detail) =>
        Results.Problem(title: title, detail: detail, statusCode: status, extensions: new Dictionary<string, object?>
        {
            ["errorCode"] = code,
            ["correlationId"] = http.TraceIdentifier,
        });
}
