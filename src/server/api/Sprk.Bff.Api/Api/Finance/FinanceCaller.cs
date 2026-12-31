using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Auth;

namespace Sprk.Bff.Api.Api.Finance;

/// <summary>
/// The person behind a billing request, as Dataverse names them from the caller's own token (never request input). #5028: a person with no
/// Dataverse user is refused (403); a question Dataverse did not answer is a 503 the caller can repeat. Neither goes on to the service.
/// </summary>
internal static class FinanceCaller
{
    internal const string NotAnsweredText = "Your user could not be checked right now, so this request did nothing. Try again.";

    /// <summary>The caller's <c>systemuserid</c>, or the answer to return. The id is <see cref="Guid.Empty"/> whenever there is a refusal.</summary>
    /// <param name="noUserCode">The route's 403 code.</param>
    /// <param name="noUserText">The route's 403 sentence.</param>
    /// <param name="notAnsweredCode">The route's own 503 code: one its page reads as "try again", never as "saved in part".</param>
    internal static async Task<(Guid SystemUserId, IResult? Refusal)> IdentifyAsync(
        HttpContext httpContext, string noUserCode, string noUserText, string notAnsweredCode, CancellationToken ct)
    {
        var identity = CallerIdentityAnswer.NotAnswered;
        try
        {
            if (httpContext.RequestServices.GetService<CallerRecordAccessProbe>() is { } probe)
            {
                identity = await probe.GetCallerIdentityAsync(TokenHelper.ExtractBearerTokenOrNull(httpContext), ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            httpContext.RequestServices.GetService<ILoggerFactory>()?.CreateLogger(typeof(FinanceCaller).FullName!).LogWarning(
                "Asking who the caller is faulted ({ExceptionType}); not answered", ex.GetType().Name);
        }

        return identity switch
        {
            { State: CallerIdentityState.Known, SystemUserId: { } id } => (id, null),
            { State: CallerIdentityState.Nobody } => (Guid.Empty, ProblemDetailsHelper.Forbidden(noUserCode, noUserText, httpContext.TraceIdentifier)),
            _ => (Guid.Empty, InvoiceLineReviewEndpoints.Refused(StatusCodes.Status503ServiceUnavailable, notAnsweredCode, NotAnsweredText)),
        };
    }
}
