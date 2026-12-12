using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;

namespace Sprk.Bff.Api.Services.RecordCreation;

/// <summary>
/// spaarke-ip-module-r1 task 037b (uac-r2 b2b pass 1, F4 (b)): the family wizard member create's run key on <c>sprk_ipright</c>, the one
/// channel past the writer-only refusal of the run-key columns (<see cref="IpWizardRunKeyRoute.Columns"/>).
/// </summary>
/// <remarks>
/// <para><b>Narrow.</b> A create whose request carries a KNOWN <see cref="RecordCreationRequest.IpWizardRunKey"/>, from a caller, of
/// <c>sprk_ipright</c>, whose body names the run-key columns with exactly the route's run id and member key, is not refused those two
/// columns. Nothing else changes for it: every other column policy, the caller checks, the IP rules, the owner and the stamp all run as for
/// any caller's create. A body whose run-key values differ from the route's is refused as any generic create naming them is.</para>
/// <para><b>Keyed on a typed route, never on the payload.</b> The request type is internal and only <c>IpWizardMemberWriter.CreateAsync</c>
/// sets the route (ArchTest <c>IpWizardRunKeyChannelGuardTests</c>, as <c>EngineRoute</c> is pinned to the engine creator).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="RecordCreationRequest.EngineRoute"/>, the typed
/// route that lifts the engine's stamp columns. (2) Extension: one optional request field and one column filter on the one create path; a
/// second create path for the member would skip the caller checks. (3) Cost of doing nothing: the run-key columns stay writable by any
/// generic create or update and by a mapping profile, so a right made elsewhere could claim a wizard run's member key (uac-r2 F4 (b)).</para>
/// </remarks>
internal sealed partial class RecordCreationService
{
    /// <summary>
    /// <see cref="RecordCreationRequest.IpWizardRunKey"/>'s argument rule: a caller's create of <c>sprk_ipright</c> with a known route. Anything
    /// else is the caller's defect, thrown before anything is read.
    /// </summary>
    internal static void ValidateIpWizardRunKey(string table, RecordCreationRequest request, RecordCreationPrincipal principal)
    {
        if (request.IpWizardRunKey is not { } route)
            return;

        if (!string.Equals(table, IpFamilyInvariant.RightTable, StringComparison.Ordinal))
            throw new ArgumentException($"A wizard run key creates an {IpFamilyInvariant.RightTable} only, never a {NounOf(table)}.", nameof(request));

        if (principal is not RecordCreationPrincipal.CallerPrincipal)
            throw new ArgumentException("A wizard run key is a caller's create only: the member is created as the person who commits.", nameof(request));

        if (!route.IsKnown)
            throw new ArgumentException("A wizard run key must name a run id and a member key.", nameof(request));
    }

    /// <summary>
    /// The columns of <paramref name="item"/> step 2's caller column policy is asked about: all of them, except, for a known wizard run key's
    /// <c>sprk_ipright</c> create whose body holds exactly that run key, the two run-key columns (only those are lifted).
    /// </summary>
    internal static IEnumerable<string> IpWizardRunKeyColumnsAsked(string table, RecordCreationRequest request, DataverseWriteItemMapper.MappedItem item)
    {
        if (request.IpWizardRunKey is not { IsKnown: true } route
            || !string.Equals(table, IpFamilyInvariant.RightTable, StringComparison.Ordinal)
            || !Guid.TryParse(StringValueOf(item.JsonBody, IpWizardMemberWriter.FilingBatchColumn), out var runId)
            || runId != route.RunId
            || !string.Equals(StringValueOf(item.JsonBody, IpWizardMemberWriter.MemberKeyColumn), route.MemberKey, StringComparison.Ordinal))
        {
            return item.Columns;
        }

        var runKey = new HashSet<string>(IpWizardRunKeyRoute.Columns, StringComparer.OrdinalIgnoreCase);
        return item.Columns.Where(c => !runKey.Contains(SecureRootInheritance.NormalizeColumn(c).Trim()));
    }
}
