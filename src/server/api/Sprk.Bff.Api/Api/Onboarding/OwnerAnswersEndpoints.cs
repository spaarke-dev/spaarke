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
/// <para><b>In an own file, not in <c>OnboardingAdminEndpoints</c>:</b> that group is for people, each route behind the batch approver
/// team; this one is for an application and accepts no person's token.</para>
/// </remarks>
public static class OwnerAnswersEndpoints
{
    /// <summary>The body is not valid (400; nothing answered).</summary>
    public const string InvalidRequestCode = "ONBOARDING_OWNER_ANSWERS_INVALID_REQUEST";

    /// <summary>The body is larger than <see cref="OwnerAnswersRequestReader.MaxBodyBytes"/> (413; nothing answered).</summary>
    public const string TooLargeCode = "ONBOARDING_OWNER_ANSWERS_TOO_LARGE";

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

    /// <summary>The batch rule. <c>Reason</c> is for the log only.</summary>
    /// <param name="read">The batch and its loader.</param>
    /// <param name="caller">The calling application's user.</param>
    /// <param name="emptyLoaderIsProven">True only when an empty loader is proven to be empty.</param>
    internal static (Gate Gate, string Reason) Decide(ImportBatchLoaderRead? read, Guid caller, bool emptyLoaderIsProven) => read switch
    {
        null => (Gate.NotFound, "no_such_batch"),
        { Batch.Status: not (ImportBatchStatus.Staged or ImportBatchStatus.Loading) } => (Gate.NotFound, "wrong_status"),
        { LoaderIsReadable: false } => (Gate.Unavailable, "loader_unreadable"),
        { LoaderId: null } when !emptyLoaderIsProven => (Gate.Unavailable, "loader_read_unproven"),
        { LoaderId: { } loader } when loader != caller => (Gate.NotFound, "another_loader"),
        { Batch.Status: ImportBatchStatus.Staged } => (Gate.Open, "staged"),
        { LoaderId: null } => (Gate.NotFound, "no_loader"),
        { Batch.ApprovedFieldsMatch: false } => (Gate.NotFound, "approval_not_holding"),
        _ => (Gate.Open, "loading"),
    };

    private static async Task<IResult> AnswerAsync(
        Guid batchId, HttpContext http, ImportBatchStore batches, IGenericEntityService dataverse, OwnerAnswersService service,
        ILoggerFactory loggers, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var logger = loggers.CreateLogger(typeof(OwnerAnswersEndpoints).FullName!);
        if (OwnerAnswersAuthorizationFilter.CallerOf(http) is not { } caller)
        {
            return OwnerAnswersAuthorizationFilter.Unavailable(http);
        }

        ImportBatchLoaderRead? read;
        bool emptyLoaderIsProven;
        try
        {
            read = await batches.ReadWithLoaderAsync(batchId, ct).ConfigureAwait(false);
            emptyLoaderIsProven = DependsOnAnEmptyLoader(read)
                && await new SecuredColumnReadProof(dataverse, ImportBatchStore.EntityName, ImportBatchStore.LoadedByColumn, logger)
                    .IsProvenAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError("Owner answers for batch {BatchId}: the batch could not be read ({Fault})", batchId, ex.GetType().Name);
            return OwnerAnswersAuthorizationFilter.Unavailable(http);
        }

        var (gate, reason) = Decide(read, caller, emptyLoaderIsProven);
        if (gate == Gate.NotFound)
        {
            logger.LogInformation("Owner answers for batch {BatchId} refused to {CallerId} ({Reason})", batchId, caller, reason);
            return ImportBatchAuthorizationFilter.BatchNotFound(http);
        }

        if (gate == Gate.Unavailable)
        {
            logger.LogError("Owner answers for batch {BatchId}: the batch could not be read ({Fault})", batchId, reason);
            return OwnerAnswersAuthorizationFilter.Unavailable(http);
        }

        if (await ReadBodyAsync(http.Request, ct).ConfigureAwait(false) is not { } body)
        {
            return Problem(http, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", TooLargeCode, "The request is too large; ask fewer questions.");
        }

        var (questions, invalidField) = OwnerAnswersRequestReader.Read(body.Span);
        if (questions is null)
        {
            return Problem(http, StatusCodes.Status400BadRequest, "Invalid Request", InvalidRequestCode,
                $"The request's {invalidField} is missing or not valid.");
        }

        var answers = await service.AnswerAsync(questions, ct).ConfigureAwait(false);
        logger.LogInformation(
            "Owner answers for batch {BatchId} ({Status}): {Owned} owned, {Secure} secure, {Refused} refused",
            batchId, reason, answers.Count(a => a.State == OwnerAnswersContract.OwnedState),
            answers.Count(a => a.State == OwnerAnswersContract.SecureState), answers.Count(a => a.State == OwnerAnswersContract.RefusedState));
        return Results.Ok(new OwnerAnswersResponse(
            read!.Batch.Status == ImportBatchStatus.Loading ? OwnerAnswersContract.LoadingStatus : OwnerAnswersContract.StagedStatus,
            answers, service.ConferringColumns(questions)));
    }

    /// <summary>The body, or null when it is larger than the bound; never more than the bound is held.</summary>
    private static async Task<ReadOnlyMemory<byte>?> ReadBodyAsync(HttpRequest request, CancellationToken ct)
    {
        const int bound = OwnerAnswersRequestReader.MaxBodyBytes;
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

    private static IResult Problem(HttpContext http, int status, string title, string code, string detail) =>
        Results.Problem(title: title, detail: detail, statusCode: status, extensions: new Dictionary<string, object?>
        {
            ["errorCode"] = code,
            ["correlationId"] = http.TraceIdentifier,
        });
}
