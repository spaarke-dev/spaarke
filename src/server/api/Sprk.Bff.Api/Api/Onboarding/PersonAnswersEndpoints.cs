using Microsoft.AspNetCore.Mvc;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Services.Onboarding;

namespace Sprk.Bff.Api.Api.Onboarding;

/// <summary>
/// <c>POST /api/onboarding/batches/{batchId}/person-answers</c> (data-onboarding task 035): the import job asks who the people of a users
/// map are, and which of its pairs a person confirmed (task 034). Reads only.
/// </summary>
/// <remarks>
/// <para><b>The gate</b> is that of <see cref="OwnerAnswersEndpoints"/>: the same filter, then
/// <see cref="OwnerAnswersEndpoints.OpenAsync"/>. It has judged the call before the body is read.</para>
/// <para><b>The source system</b> of a source key is the batch's, from the gate's own read; a request cannot name one.</para>
/// </remarks>
public static class PersonAnswersEndpoints
{
    /// <summary>The body is not valid (400; nothing answered).</summary>
    public const string InvalidRequestCode = "ONBOARDING_PERSON_ANSWERS_INVALID_REQUEST";

    /// <summary>The body is larger than <see cref="PersonAnswersRequestReader.MaxBodyBytes"/> (413; nothing answered).</summary>
    public const string TooLargeCode = "ONBOARDING_PERSON_ANSWERS_TOO_LARGE";

    /// <summary>Maps the route. The path is a literal because the route authorization guard reads paths from source.</summary>
    public static IEndpointRouteBuilder MapPersonAnswersEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/onboarding/batches/{batchId:guid}/person-answers", AnswerAsync)
            .RequireAuthorization()
            .AddOwnerAnswersAuthorizationFilter()
            .RequireRateLimiting("job-submission")
            .WithMetadata(new RequestSizeLimitAttribute(PersonAnswersRequestReader.MaxBodyBytes))
            .WithTags("Onboarding")
            .WithName("AnswerImportBatchPeople")
            .WithSummary("Answer who the people of an import batch's users map are (the import job only)")
            .Produces<PersonAnswersResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        return app;
    }

    private static async Task<IResult> AnswerAsync(
        Guid batchId, HttpContext http, ImportBatchStore batches, IGenericEntityService dataverse, PersonAnswersService service,
        MatchConfirmationService matches, ILoggerFactory loggers, CancellationToken ct)
    {
        var logger = loggers.CreateLogger(typeof(PersonAnswersEndpoints).FullName!);
        var opened = await OwnerAnswersEndpoints.OpenAsync(
            "Person answers", batchId, [ImportBatchStore.SourceSystemColumn, ImportBatchStore.CreatedByPersonColumn], http, batches, dataverse, logger, ct).ConfigureAwait(false);
        if (opened.Refusal is { } refusal)
        {
            return refusal;
        }

        if (await OwnerAnswersEndpoints.ReadBodyAsync(http.Request, PersonAnswersRequestReader.MaxBodyBytes, ct).ConfigureAwait(false) is not { } body)
        {
            return OwnerAnswersEndpoints.Problem(
                http, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", TooLargeCode, "The request is too large; ask about fewer entries.");
        }

        var (entries, invalidField) = PersonAnswersRequestReader.Read(body.Span);
        if (entries is null)
        {
            return OwnerAnswersEndpoints.Problem(http, StatusCodes.Status400BadRequest, "Invalid Request", InvalidRequestCode,
                $"The request's {invalidField} is missing or not valid.");
        }

        var batch = opened.Read.Batch;
        List<PersonAnswersEntry> people = [.. entries.Where(entry => entry.Match is null)];
        IReadOnlyList<PersonAnswerItem> about = people.Count == 0 ? []
            : await service.AnswerAsync(batch.Extra[ImportBatchStore.SourceSystemColumn] as string, people, ct).ConfigureAwait(false);
        var pairs = await matches.AnswerAsync(batch, [.. entries.Where(entry => entry.Match is not null)], ct).ConfigureAwait(false);
        var byId = about.Concat(pairs).ToDictionary(answer => answer.Id);
        List<PersonAnswerItem> answers = [.. entries.Select(entry => byId[entry.Id])];
        logger.LogInformation(
            "Person answers for batch {BatchId} ({Status}): {Resolved} resolved, {Undecided} undecided ({Causes}), {Refused} refused ({Codes})",
            batchId, opened.Reason, answers.Count(a => a.State == PersonAnswersContract.ResolvedState),
            answers.Count(a => a.State == PersonAnswersContract.UndecidedState), CountsOf(answers.Select(a => a.Cause)),
            answers.Count(a => a.State == PersonAnswersContract.RefusedState), CountsOf(answers.Select(a => a.Code)));
        return Results.Ok(new PersonAnswersResponse(opened.AnswerStatus, answers));
    }

    private static string CountsOf(IEnumerable<string?> words) => string.Join(", ", words.OfType<string>().GroupBy(word => word)
        .OrderBy(group => group.Key, StringComparer.Ordinal).Select(group => $"{group.Key}: {group.Count()}"));
}
