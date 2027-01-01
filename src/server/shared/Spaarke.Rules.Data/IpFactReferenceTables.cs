using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace Spaarke.Rules.Data;

/// <summary>
/// The reference rows that the facts of rights name: filing types, offices, stages, closed reasons and link types. Each table is read whole and once
/// (<see cref="LoadAsync"/>); what was read does not change after that.
/// </summary>
/// <remarks>
/// <para><b>A document gets only the rows it names.</b> Each method gives those and no other, because the document states the release of every reference row it was given.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <c>IpFactSource</c> reads the named rows for each right. Extension: it is the BFF's, and one right's read.
/// Cost of doing nothing: five more reads for every page of rights.</para>
/// </remarks>
internal sealed class IpFactReferenceTables
{
    private readonly IReadOnlyDictionary<Guid, IpFactFilingType> _filingTypes;
    private readonly IReadOnlyDictionary<Guid, IpFactOffice> _offices;
    private readonly IReadOnlyDictionary<Guid, IpFactStage> _stages;
    private readonly IReadOnlyDictionary<Guid, IpFactClosedReason> _closedReasons;
    private readonly IReadOnlyDictionary<Guid, IpFactLinkType> _linkTypes;

    private IpFactReferenceTables(
        IReadOnlyDictionary<Guid, IpFactFilingType> filingTypes, IReadOnlyDictionary<Guid, IpFactOffice> offices, IReadOnlyDictionary<Guid, IpFactStage> stages,
        IReadOnlyDictionary<Guid, IpFactClosedReason> closedReasons, IReadOnlyDictionary<Guid, IpFactLinkType> linkTypes)
    {
        _filingTypes = filingTypes;
        _offices = offices;
        _stages = stages;
        _closedReasons = closedReasons;
        _linkTypes = linkTypes;
    }

    /// <summary>Reads the five tables, each to its end, over the connection of <paramref name="proof"/>.</summary>
    internal static async Task<IpFactReferenceTables> LoadAsync(IpFactReadProof proof, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(proof);
        async Task<IReadOnlyDictionary<Guid, T>> TableAsync<T>(string table, IReadOnlyList<string> columns, Func<Entity, T> map) =>
            (await WholeRead.RowsAsync(proof.Entities, new QueryExpression(table) { ColumnSet = new ColumnSet([.. columns]) }, ct).ConfigureAwait(false))
            .ToDictionary(row => row.Id, map);

        return new IpFactReferenceTables(
            await TableAsync(IpFactRows.FilingTypeTable, IpFactRows.FilingTypeColumns, IpFactRows.FilingTypeOf).ConfigureAwait(false),
            await TableAsync(IpFactRows.OfficeTable, IpFactRows.OfficeColumns, IpFactRows.OfficeOf).ConfigureAwait(false),
            await TableAsync(IpFactRows.StageTable, IpFactRows.StageColumns, IpFactRows.StageOf).ConfigureAwait(false),
            await TableAsync(IpFactRows.ClosedReasonTable, IpFactRows.ClosedReasonColumns, IpFactRows.ClosedReasonOf).ConfigureAwait(false),
            await TableAsync(IpFactRows.LinkTypeTable, IpFactRows.LinkTypeColumns, IpFactRows.LinkTypeOf).ConfigureAwait(false));
    }

    /// <summary>The filing types at <paramref name="ids"/>.</summary>
    internal IReadOnlyDictionary<Guid, IpFactFilingType> FilingTypes(IEnumerable<Guid> ids) => Named(IpFactRows.FilingTypeTable, _filingTypes, ids);

    /// <summary>The offices at <paramref name="ids"/>.</summary>
    internal IReadOnlyDictionary<Guid, IpFactOffice> Offices(IEnumerable<Guid> ids) => Named(IpFactRows.OfficeTable, _offices, ids);

    /// <summary>The stages at <paramref name="ids"/>.</summary>
    internal IReadOnlyDictionary<Guid, IpFactStage> Stages(IEnumerable<Guid> ids) => Named(IpFactRows.StageTable, _stages, ids);

    /// <summary>The closed reasons at <paramref name="ids"/>.</summary>
    internal IReadOnlyDictionary<Guid, IpFactClosedReason> ClosedReasons(IEnumerable<Guid> ids) => Named(IpFactRows.ClosedReasonTable, _closedReasons, ids);

    /// <summary>The link types at <paramref name="ids"/>.</summary>
    internal IReadOnlyDictionary<Guid, IpFactLinkType> LinkTypes(IEnumerable<Guid> ids) => Named(IpFactRows.LinkTypeTable, _linkTypes, ids);

    /// <summary>The rows at <paramref name="ids"/>. One that was not read throws: a fact would silently be empty.</summary>
    private static IReadOnlyDictionary<Guid, T> Named<T>(string table, IReadOnlyDictionary<Guid, T> read, IEnumerable<Guid> ids) =>
        ids.Distinct().ToDictionary(id => id, id => read.TryGetValue(id, out var row)
            ? row
            : throw new IpFactsNotReadException($"A row of {table} that a right or a link names was not read."));
}
