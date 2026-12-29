using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>
/// Whether the fallback team columns of a batch are known (data-onboarding task 035): each names a record of its own table, or is empty
/// while the application's read of them is proven (<see cref="SecuredColumnReadProof"/>). The one rule of the approval, the owner answers
/// and the route that stores a team.
/// </summary>
/// <remarks>Component justification (CLAUDE.md §11): Existing: the approval's own check, moved here. Extension: it was private to the approval.
/// Cost of doing nothing: three copies of when an empty team counts as no team.</remarks>
internal static class FallbackTeamColumns
{
    /// <summary>Whether <paramref name="columns"/> of <paramref name="batch"/> are known. The proof is made for this call and not kept.</summary>
    /// <param name="batch">The batch, read with these columns.</param>
    /// <param name="columns">Some or all of <see cref="ImportBatchSecuredColumns.FallbackTeam"/>.</param>
    /// <param name="dataverse">Reads the proof.</param>
    /// <param name="logger">The caller's.</param>
    /// <param name="ct">Cancellation propagates; a fault of the proof is "not known".</param>
    internal static async Task<bool> AreKnownAsync(
        ImportBatchSnapshot batch, IReadOnlyCollection<string> columns, IGenericEntityService dataverse, ILogger logger, CancellationToken ct)
    {
        // The snapshot gives an unreadable value as the empty id; a column that was not read is not known either.
        if (columns.Any(c => !batch.Extra.TryGetValue(c, out var value) || value is Guid id && id == Guid.Empty))
        {
            return false;
        }

        return columns.All(c => batch.Extra[c] is Guid)
            || await new SecuredColumnReadProof(new SdkColumnReadPermissionSource(dataverse), ImportBatchStore.EntityName, columns, logger)
                .IsProvenAsync(ct).ConfigureAwait(false);
    }
}
