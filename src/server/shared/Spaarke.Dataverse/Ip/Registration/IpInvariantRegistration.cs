using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip.Registration;

/// <summary>
/// The reads a registry host gives the IP fact loaders (task 029e; moved to <c>Spaarke.Dataverse</c> in task 029f, so the host needs no
/// BFF type). Each is the host's identity's own reading: the BFF passes the caller's, onboarding's import job an app-only one
/// (<see cref="FromQuery"/>).
/// </summary>
/// <param name="Records">One record by id (filing types, offices, stages, closed reasons, link types), in the reader convention of
/// <see cref="IpFilingTypeReader"/>: a lookup is selected as <c>_column_value</c> (the typed <c>column</c> value also parses).</param>
/// <param name="Siblings">The filing types sharing a generic filing type's IP type, route and kind.</param>
/// <param name="Numbers">The numbering reads; its query function also serves the set loaders (<see cref="IpRegistrySetLoaders"/>).</param>
/// <param name="Now">"Now" for the clock fact (design-4043 §12 decision 3).</param>
public sealed record IpInvariantReads(
    IpRecordLookup Records,
    IpFilingTypeReader.FilingTypeSiblings Siblings,
    IpNumberReads Numbers,
    DateTimeOffset Now)
{
    /// <summary>
    /// The reads of a host that reads app-only through one query function (task 029f): a record by id is a one-row query on the table's
    /// id column (<c>{table}id</c>; a Web API lookup name <c>_column_value</c> is asked as <c>column</c>), the filing-type siblings are one
    /// query on the filing-type table, and the numbering reads are <paramref name="query"/> itself. <b>Fails closed:</b> a sibling query
    /// that throws, or answers more than one page, is <c>null</c> (the rule that asked refuses it unreadable); a record query that throws (or answers
    /// <c>null</c>) propagates out of the loader, which does not catch it, so the registry fails the chunk closed. A record the query
    /// does not return is missing (not found).
    /// </summary>
    /// <remarks>
    /// <b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="IpNumberReads"/> already takes the host's app-only query, and
    /// the BFF's caller siblings read the same filing-type rows over the Web API. Extension: without these two, every host would write
    /// the by-id and sibling queries itself, each translating the reader convention differently. Cost of doing nothing: a host that gets
    /// the lookup spelling or the generic-prefix filter wrong decides filing types and offices on unread rows, or refuses them all.
    /// </remarks>
    public static IpInvariantReads FromQuery(Func<QueryExpression, CancellationToken, Task<EntityCollection>> query, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(query);
        IpRecordLookup byId = (table, id, columns, ct) => ReadByIdAsync(query, table, id, columns, ct);
        return new IpInvariantReads(
            byId,
            async (ipType, route, filingKind, ct) =>
            {
                try
                {
                    var list = new QueryExpression(IpNumbering.FilingTypeTable)
                    {
                        ColumnSet = new ColumnSet(IpFilingTypeReader.FilingTypeColumns),
                    };
                    list.Criteria.AddCondition("sprk_iptype", ConditionOperator.Equal, (int)ipType);
                    list.Criteria.AddCondition("sprk_route", ConditionOperator.Equal, (int)route);
                    list.Criteria.AddCondition("sprk_filingkind", ConditionOperator.Equal, (int)filingKind);
                    list.Criteria.AddCondition("sprk_code", ConditionOperator.DoesNotBeginWith, IpFilingType.GenericPrefix);
                    var answer = await query(list, ct).ConfigureAwait(false);
                    return answer is null || answer.MoreRecords ? null : answer.Entities.ToList();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return null;
                }
            },
            new IpNumberReads(byId, query),
            now);
    }

    private static async Task<Entity?> ReadByIdAsync(
        Func<QueryExpression, CancellationToken, Task<EntityCollection>> query, string table, Guid id, string[] columns, CancellationToken ct)
    {
        var byId = new QueryExpression(table)
        {
            ColumnSet = new ColumnSet([.. columns.Select(LogicalColumn).Distinct(StringComparer.Ordinal)]),
            TopCount = 1,
        };
        byId.Criteria.AddCondition(table + "id", ConditionOperator.Equal, id);
        var answer = await query(byId, ct).ConfigureAwait(false);
        // A null answer is a failed read, not "nothing found": a loader would drop the value (the office code or suffix of a number).
        return (answer ?? throw new InvalidOperationException($"The by-id read of {table} {id} returned no answer.")).Entities.FirstOrDefault();
    }

    private static string LogicalColumn(string column) =>
        column.Length > "__value".Length && column.StartsWith('_') && column.EndsWith("_value", StringComparison.Ordinal)
            ? column[1..^"_value".Length]
            : column;
}

/// <summary>
/// spaarke-ip-module-r1 task 029e (DEF-24, #4043; onboarding contract §2.4, #4078): what the IP module hands a registry host
/// (onboarding's <c>RecordInvariantRegistry</c>, its task 015, and the IP import writer, its task 070): the IP entries in pipeline order
/// (<see cref="IpInvariants.Entries"/>), a loader for every IP fact kind the BFF can read (<see cref="Loaders"/>), and the kinds only the
/// host can supply (<see cref="HostSuppliedKinds"/>: the rows its batch stages, and its batch's release state).
/// </summary>
/// <remarks>
/// <para><b>Consumes the principal, never builds it.</b> Nothing here constructs an <see cref="InvariantPrincipal"/>; the
/// <see cref="InvariantPrincipal.Migration"/> principal is built only by onboarding's import job from a batch the server recorded
/// (uac-r2 condition, 2026-12-10; <c>IpMigrationPrincipalGuardTests</c> pins that no IP route or MCP handler constructs it).</para>
/// <para><b>Staged from-rights (review K4).</b> <see cref="IpRuleFacts.RightIpType"/> is read from stored rights only. A host that checks
/// links before their from-rights land merges its staged rights' IP types into that fact itself; otherwise such a link is refused not
/// found (fails closed).</para>
/// <para><b>Completeness.</b> <c>IpInvariantRegistrationTests</c> pins that the loaders and the host-supplied kinds together cover every
/// fact kind the IP entries can ask for, exactly once each, so a host that registers these never leaves an IP fact unloaded (which the
/// cores would refuse as undecided for every row).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="IpRuleFactLoaders"/> and <see cref="IpNumberingFactLoaders"/>,
/// each built per BFF write path and reading one key at a time. Extension: they are composed here as they are, except the kinds whose
/// keys grow with a chunk (a right's IP type, its stored links, its stored inventor links, and for task 051 a right with its office and its stored class rows or design items), which <see cref="IpRegistrySetLoaders"/>
/// reads in set queries (review F3). Cost of doing nothing: a host would assemble the IP loaders by hand, and the two set rules
/// (required links, inventor order) would have no loader at all, so every imported right with a required link and every ordered
/// inventor link would be refused undecided.</para>
/// </remarks>
public static class IpInvariantRegistration
{
    /// <summary>The IP entries, in the single path's pipeline order.</summary>
    public static IReadOnlyList<InvariantEntry> Entries => IpInvariants.Entries;

    /// <summary>The fact kinds only the host can load: the rows its batch stages, and its batch's state.</summary>
    public static IReadOnlyList<ReferenceFactKind> HostSuppliedKinds { get; } =
        [IpRuleFacts.StagedLinkTypes, IpRuleFacts.StagedInventorOrders, IpRuleFacts.StagedClassDesignRows, IpRuleFacts.ImportBatch];

    /// <summary>A loader for every IP fact kind but <see cref="HostSuppliedKinds"/>, reading through <paramref name="reads"/>.</summary>
    public static IReadOnlyList<IReferenceFactLoader> Loaders(IpInvariantReads reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        var sets = IpRegistrySetLoaders.For(reads.Numbers.Query);
        var setKinds = sets.Select(l => l.Kind).ToHashSet();
        return
        [
            .. new IpRuleFactLoaders(reads.Records, reads.Siblings).Loaders.Where(l => !setKinds.Contains(l.Kind)),
            .. sets,
            .. new IpNumberingFactLoaders(reads.Numbers, reads.Now).Loaders,
        ];
    }
}
