using System.Text.RegularExpressions;
using Azure;

namespace Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;

/// <summary>
/// What a log, an error or the run may say about a failed call that sent or read app-setting values: the HTTP status, the ARM
/// error code, the correlation id, or the exception's type. Never the message, the response body or an inner exception's text,
/// because ARM can repeat what it was sent; for the same reason the exception itself is never handed to a logger.
/// </summary>
/// <remarks>
/// Component justification (CLAUDE.md section 11): <i>Existing:</i> each caller formatted <c>ex.Message</c> itself.
/// <i>Extension:</i> no shared formatter exists to extend. <i>Cost of doing nothing:</i> the settings writer, H2a, H4b and H9 would
/// each decide what is safe to write down.
/// </remarks>
internal static partial class SettingsCallFault
{
    /// <summary>One line for <paramref name="ex"/>, without any of its text.</summary>
    internal static string Of(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        return ex switch
        {
            RequestFailedException { Status: > 0 } arm => $"HTTP {arm.Status}, {ErrorCode(arm)}{CorrelationId(arm)}",
            AggregateException { InnerExceptions.Count: > 0 } all =>
                $"{nameof(AggregateException)} ({string.Join("; ", all.InnerExceptions.Select(Of).Distinct(StringComparer.Ordinal))})",
            { InnerException: { } inner } => $"{ex.GetType().Name} ({Of(inner)})",
            _ => ex.GetType().Name,
        };
    }

    /// <summary>ARM's error code, or <c>no-error-code</c> when there is none or it does not look like one.</summary>
    private static string ErrorCode(RequestFailedException ex)
        => ex.ErrorCode is { } code && Token().IsMatch(code) ? code : "no-error-code";

    private static string CorrelationId(RequestFailedException ex)
        => ex.GetRawResponse() is { } response
           && (response.Headers.TryGetValue("x-ms-correlation-request-id", out var id) || response.Headers.TryGetValue("x-ms-request-id", out id))
           && id is not null && Token().IsMatch(id)
            ? $", correlation id {id}"
            : string.Empty;

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.\-]{0,99}$", RegexOptions.CultureInvariant)]
    private static partial Regex Token();
}
