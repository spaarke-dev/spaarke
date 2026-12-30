using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip.Renewals;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// What a person may read of the renewal rows: the table's entity set and read privilege, and the question whether the person may read a set of columns.
/// Used by <see cref="IpFactSource"/> for a read for a person.
/// </summary>
/// <remarks>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: these members were in <c>IpRenewalHistorySource</c>, which moved to
/// <c>Spaarke.Rules.Data</c>, and that library asks nothing as a person. (2) Extension: <see cref="ColumnReadProof"/> proves columns for any table and
/// knows no table's metadata; <see cref="IpFactSource"/> uses it for two tables. (3) Cost of doing nothing: the library would ask what a person may
/// read. Static: no registration.</para>
/// </remarks>
internal static class IpRenewalReadRights
{
    /// <summary>The rows' entity set, for the question whether a person holds Read on one of them.</summary>
    internal const string EntitySet = "sprk_iprenewals";

    /// <summary>The right to read the table, as Dataverse spells it (it compares the case).</summary>
    internal const string ReadPrivilege = "prvRead" + IpRenewalPeriodWriter.Table;

    /// <summary>Whether <paramref name="person"/> may read every one of <paramref name="columns"/> of the renewal rows. No answer throws: it is not "no".</summary>
    internal static Task<bool> MayReadColumnsAsync(
        IGenericEntityService entities, Guid person, IReadOnlyCollection<string> columns, CancellationToken ct) =>
        MayReadColumnsAsync(entities, person, IpRenewalPeriodWriter.Table, columns, ct);

    /// <summary>
    /// The same for <paramref name="table"/>: each column that the table's metadata does not say is open has to be proven (<see cref="ColumnReadProof"/>).
    /// </summary>
    internal static async Task<bool> MayReadColumnsAsync(
        IGenericEntityService entities, Guid person, string table, IReadOnlyCollection<string> columns, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(columns);
        var metadata = await entities.GetColumnMetadataAsync(table, ct).ConfigureAwait(false);
        if (metadata is not { Count: > 0 })
            throw new InvalidOperationException("The columns of the table were not answered.");
        var secured = columns.Where(c => metadata.GetValueOrDefault(c)?.IsSecured != false).ToList();
        var proven = await ColumnReadProof.ProvenAsync(
            new SdkColumnReadPermissionSource(entities), person, table, secured, orAdministrator: true, ct).ConfigureAwait(false);
        return secured.All(proven.Contains);
    }
}
