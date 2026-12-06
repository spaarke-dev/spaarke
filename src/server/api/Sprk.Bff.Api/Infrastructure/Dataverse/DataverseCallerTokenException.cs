namespace Sprk.Bff.Api.Infrastructure.Dataverse;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r2 task 032 review (ADR-052 row 1b, condition 5; ADR-028 A10).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: DataverseUserResponse carries the On-Behalf-Of failure as data (DataverseUserClientErrorCodes.OboExchangeFailed with
//     IsCallerFixable / IsRefusedByPolicy) and never throws; DetachedPlaybookRunner.IsAuthenticationFailure recognises MSAL's own
//     exceptions, which only the exchange itself sees.
//   Extension: a code that reads the caller's Dataverse inside a detached run cannot hand the runner an MSAL exception (the client
//     already caught it), and an InvalidOperationException is every other failure too. This type carries the response's own
//     classification across that boundary; the runner recognises it, nothing else changes.
//   Cost of doing nothing: a caller's token that expires mid-run ends the run as a plain failure (or, on the work-product save, as
//     "run-save-failed"), never as playbook.run-auth-expired with its sign-in-again answer (ADR-052 condition 5).
// =====================================================================================================================

/// <summary>
/// The caller's On-Behalf-Of exchange for Dataverse failed (<see cref="DataverseUserClientErrorCodes.OboExchangeFailed"/>), so a read or
/// write as the caller could not be made at all. Thrown by code that must fail closed on it rather than carry on without the data (a
/// detached run's coded workflow, the work-product save); the message is the thrower's own safe text, never MSAL's.
/// </summary>
public sealed class DataverseCallerTokenException : Exception
{
    /// <summary>Creates the exception from the failed response; <paramref name="message"/> must carry no claim value, id or record text.</summary>
    public DataverseCallerTokenException(string message, DataverseUserResponse response)
        : base(message)
    {
        ArgumentNullException.ThrowIfNull(response);
        NeedsTheCaller = response.IsCallerFixable || response.IsRefusedByPolicy;
    }

    /// <summary>
    /// True when only the caller can clear it: their grant expired or was revoked (<see cref="DataverseUserResponse.IsCallerFixable"/>), or
    /// Entra's policy refused the exchange (<see cref="DataverseUserResponse.IsRefusedByPolicy"/>), the two cases MSAL raises as
    /// <c>MsalUiRequiredException</c>. False for the server's own fault (its credential refused, an Entra timeout, throttling).
    /// </summary>
    public bool NeedsTheCaller { get; }

    /// <summary>True when <paramref name="response"/> is a failed On-Behalf-Of exchange (nothing was read or written as the caller).</summary>
    public static bool IsExchangeFailure(DataverseUserResponse response) =>
        response is { IsSuccess: false, ErrorCode: DataverseUserClientErrorCodes.OboExchangeFailed };
}
