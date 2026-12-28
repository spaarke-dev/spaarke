using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;

namespace Sprk.Bff.Api.Services.Communication.Access;

/// <summary>
/// How the rights a principal holds on one record are obtained, for <see cref="CommunicationWriteRule"/> (task 156, uac-r2 ruling
/// Q1: one rule set, two forms). The token form (<see cref="CallerTokenRightsSource"/>) asks as the request's caller; the
/// named-principal form (the playbook paths, task 156c) asks for the person a run is recorded as acting for.
/// </summary>
/// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="CallerRecordAccessProbe"/> answers for a bearer token
/// and, app-only, for a named principal; the endpoint filter asked the first inline. (2) Extension — the probe already has both
/// questions; what was missing is one rule over either answer, so the delegated document re-file cannot hold a second, weaker copy
/// of the filter's check. (3) Cost of doing nothing — Write on C is decided only inside the endpoint filter, and a document writer
/// re-filing C on a caller's behalf would copy it or skip it. A real seam (ADR-010): two implementations.</remarks>
public interface IRecordRightsSource
{
    /// <summary>The rights held on <paramref name="recordId"/> of <paramref name="entitySet"/>, or <see langword="null"/> when the
    /// question could not be answered (unknown; the rule denies it).</summary>
    Task<AccessRights?> GetRightsAsync(string entitySet, Guid recordId, CancellationToken ct);
}

/// <summary>
/// The token form of <see cref="IRecordRightsSource"/>: the caller's own rights, asked with their bearer token through
/// <see cref="CallerRecordAccessProbe.GetCallerRightsAsync"/>, exactly as <c>CommunicationRecordAuthorizationFilter</c> asked them.
/// The probe is resolved only when a question is asked (<paramref name="probe"/> is called then), so an empty id never resolves it.
/// </summary>
public sealed class CallerTokenRightsSource(Func<CallerRecordAccessProbe> probe, string? callerBearerToken) : IRecordRightsSource
{
    private readonly Func<CallerRecordAccessProbe> _probe = probe ?? throw new ArgumentNullException(nameof(probe));

    public async Task<AccessRights?> GetRightsAsync(string entitySet, Guid recordId, CancellationToken ct) =>
        await _probe().GetCallerRightsAsync(callerBearerToken, entitySet, recordId, ct).ConfigureAwait(false);
}

/// <summary>
/// THE rule for Write on a communication C, and the record-rights test it is made of (task 156, extracted from
/// <c>CommunicationRecordAuthorizationFilter</c>: <c>AuthorizeMessageWriteAsync</c> and <c>HasRightsAsync</c>). The filing route
/// and the message deactivate ask it through the filter; the delegated re-file of an email document asks it before anything is
/// written (uac-r2 G1), with whichever <see cref="IRecordRightsSource"/> its caller has.
/// </summary>
/// <remarks>Fails closed: an empty id is denied before any question is asked; an unknown answer (<see langword="null"/>) is denied.
/// A fault in the source propagates: the caller decides how it is logged and denied (the filter: its <c>Safely</c>, unchanged).</remarks>
public static class CommunicationWriteRule
{
    /// <summary>May the principal behind <paramref name="rights"/> write communication <paramref name="communicationId"/>?
    /// Write on <c>sprk_communications</c>.</summary>
    public static Task<bool> MayWriteCommunicationAsync(IRecordRightsSource rights, Guid communicationId, CancellationToken ct) =>
        HoldsAsync(rights, CommunicationRecordAuthorizationFilter.CommunicationEntitySet, communicationId, AccessRights.Write, ct);

    /// <summary>Whether the principal behind <paramref name="rights"/> holds every one of <paramref name="required"/> on
    /// <paramref name="recordId"/> of <paramref name="entitySet"/>.</summary>
    public static async Task<bool> HoldsAsync(
        IRecordRightsSource rights, string entitySet, Guid recordId, AccessRights required, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rights);
        if (recordId == Guid.Empty)
            return false;

        var held = await rights.GetRightsAsync(entitySet, recordId, ct).ConfigureAwait(false);
        return held is { } answered && (answered & required) == required;
    }
}
