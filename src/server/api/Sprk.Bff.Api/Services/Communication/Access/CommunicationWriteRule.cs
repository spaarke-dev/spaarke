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
/// The named-principal form of <see cref="IRecordRightsSource"/> (task 156c, uac-r2 ruling Q1): the rights of the person a playbook
/// run is recorded as acting for, asked app-only naming that person through
/// <see cref="CallerRecordAccessProbe.GetPrincipalRightsAppOnlyOrUnknownAsync"/>. Obtained only through
/// <see cref="ForEligiblePrincipalAsync"/>, which first checks the person, so no source exists for a principal that is not one.
/// </summary>
/// <remarks>
/// <para><b>The principal check</b> (Q1 (b), (c); owner answer D3): <see cref="Guid.Empty"/>, a <c>systemuser</c> that is not there,
/// one that is disabled or no person (THE eligibility rule, <c>InternalShareEndpoints.ClassifyEligibility</c>, asked as
/// <c>RunOnBehalfOfResolver</c> asks it), one flagged external (<c>sprk_isexternal</c> = true; blank is internal, owner round 67),
/// and a read that faults, all give no source: the writer refuses and writes nothing. The id must be the one the run or source
/// records, never playbook input or model output (Q1 (a)): that is the caller's duty, as for the probe.</para>
/// <para>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="CallerTokenRightsSource"/> (the token form) and the
/// probe's app-only question. (2) Extension — the second implementation of the one seam, so the rule set stays one (Q1). (3) Cost of
/// doing nothing — a writer with no bearer token (a playbook run) has no way to ask THE Write-on-C rule for its person.</para>
/// </remarks>
public sealed class NamedPrincipalRightsSource : IRecordRightsSource
{
    /// <summary>The <c>systemuser</c> columns the principal check reads.</summary>
    internal static readonly string[] PrincipalColumns = ["isdisabled", "accessmode", "applicationid", "sprk_isexternal"];

    private readonly Func<CallerRecordAccessProbe> _probe;

    private NamedPrincipalRightsSource(Func<CallerRecordAccessProbe> probe, Guid principalSystemUserId)
    {
        _probe = probe;
        PrincipalSystemUserId = principalSystemUserId;
    }

    /// <summary>The checked person.</summary>
    public Guid PrincipalSystemUserId { get; }

    /// <summary>
    /// The source for <paramref name="principalSystemUserId"/>, or <see langword="null"/> when the principal check refuses it (see
    /// the class remarks): an empty id, a missing, disabled, non-person or external user, or a read that faults. Never throws but
    /// for the caller's own cancellation.
    /// </summary>
    public static async Task<NamedPrincipalRightsSource?> ForEligiblePrincipalAsync(
        IGenericEntityService? appOnlyEntities, Func<CallerRecordAccessProbe> probe, Guid principalSystemUserId, ILogger logger,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(logger);
        if (principalSystemUserId == Guid.Empty || appOnlyEntities is null)
        {
            logger.LogWarning("Named-principal rights refused: {Reason}",
                principalSystemUserId == Guid.Empty ? "no person" : "no app-only reader");
            return null;
        }

        try
        {
            var query = new Microsoft.Xrm.Sdk.Query.QueryExpression("systemuser")
            {
                ColumnSet = new Microsoft.Xrm.Sdk.Query.ColumnSet(PrincipalColumns),
                TopCount = 1,
            };
            query.Criteria.AddCondition("systemuserid", Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal, principalSystemUserId);
            var rows = await appOnlyEntities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            if (rows?.Entities?.FirstOrDefault() is not { } user)
            {
                logger.LogWarning("Named-principal rights refused: the person is not there");
                return null;
            }

            var eligibility = Sprk.Bff.Api.Api.ExternalAccess.InternalShareEndpoints.ClassifyEligibility(
                user.GetAttributeValue<bool?>("isdisabled"),
                user.GetAttributeValue<Microsoft.Xrm.Sdk.OptionSetValue>("accessmode")?.Value,
                user.GetAttributeValue<Guid?>("applicationid") is { } applicationId && applicationId != Guid.Empty ? applicationId : null,
                isExternal: null,
                rootIsRestricted: false);
            if (eligibility != Sprk.Bff.Api.Api.ExternalAccess.InternalShareEndpoints.ShareEligibility.Eligible
                || user.GetAttributeValue<bool?>("sprk_isexternal") == true)
            {
                logger.LogWarning("Named-principal rights refused: the person is not an enabled internal user ({Eligibility})",
                    eligibility);
                return null;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("Named-principal rights refused: the person could not be read ({ErrorType})", ex.GetType().Name);
            return null;
        }

        return new NamedPrincipalRightsSource(probe, principalSystemUserId);
    }

    public Task<AccessRights?> GetRightsAsync(string entitySet, Guid recordId, CancellationToken ct) =>
        _probe().GetPrincipalRightsAppOnlyOrUnknownAsync(PrincipalSystemUserId, entitySet, recordId, ct);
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
