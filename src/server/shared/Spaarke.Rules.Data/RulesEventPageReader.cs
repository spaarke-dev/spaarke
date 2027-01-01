using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Reading;

namespace Spaarke.Rules.Data;

/// <summary>The Actions and Tasks about a page of rights.</summary>
/// <param name="Rows">The rows that may be read, in the order of their ids.</param>
/// <param name="LeftOutPerRight">For a right of the page: how many rows about it are left out. Inside the run such a right is incomplete, and nothing may be claimed about it (no "missing",
/// no "unchanged"). The report does not mark it.</param>
/// <param name="LeftOutPerAction">The same for an Action among <paramref name="Rows"/>: how many rows it caused are left out. The report does not mark it either.</param>
/// <param name="LeftOut">How many rows are left out. All that a report says of them is the sum of this number over the run.</param>
internal sealed record RulesEventPage(
    IReadOnlyList<RulesEventRow> Rows, IReadOnlyDictionary<Guid, int> LeftOutPerRight, IReadOnlyDictionary<Guid, int> LeftOutPerAction, int LeftOut);

/// <summary>What <see cref="RulesEventPageReader.StillOrdinaryAsync"/> gives: a type of its own, so that a page that was not asked about is not stored for one that was.</summary>
/// <param name="Rows">The rows whose results may be stored now.</param>
/// <param name="LeftOutPerRight">As in <see cref="RulesEventPage"/>, for the rows that were left out now; they come on top of those.</param>
/// <param name="LeftOutPerAction">The same.</param>
/// <param name="LeftOut">The same.</param>
internal sealed record RulesEventPageToStore(
    IReadOnlyList<RulesEventRow> Rows, IReadOnlyDictionary<Guid, int> LeftOutPerRight, IReadOnlyDictionary<Guid, int> LeftOutPerAction, int LeftOut);

/// <summary>
/// The Actions and Tasks about the rights of a page, read as a background application (task 414c). It takes a page that <see cref="IpFactPageReader"/> gave, so it is asked about rights
/// that were found ordinary and about no other.
/// </summary>
/// <remarks>
/// <para><b>Who may be read is decided first.</b> (1) The restriction columns of every row about one of the rights, of the rows its Actions caused, and of the events above them. (2) The
/// facts, of the rows that (1) cleared and at the version it saw; a row that changed in between is left out.</para>
/// <para><b>Ordinary</b> is a row with the Access Permission Standard or none, with an owner that is not the Secure Record owner team, that names no two different rights and none outside the page, and that is
/// filed under nothing but such a right, that right's family, or an event that is ordinary itself. Its source Action counts like an event it is filed under. A missing event, a loop
/// and more than <see cref="MaxEventsAbove"/> events above each other are not ordinary.</para>
/// <para><b>What is left out is a number.</b> No id and no value of such a row is returned or named in an exception. This class logs nothing.</para>
/// <para><b>An event without a type code</b> is asked for by the engine's own link to the right only: without that link it is a person's appointment, neither read nor counted. Before
/// the first run in an environment, a read-only count confirms that every event with an intent key carries its type code and the engine's link to the right.</para>
/// <para><b>It clears a row for the run, not for a person.</b> Before anything of a row is shown, the BFF asks for the person who looks.</para>
/// <para><b>Before a result is stored</b> the caller asks <see cref="StillOrdinaryAsync"/>.</para>
/// <para><b>Nothing is an empty answer by accident.</b> Every query is read to its end (<see cref="WholeRead"/>). What was not read throws, and the page is tried again.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: the BFF's <c>EngineOpenBlockReader</c> and <c>RecalculationService</c>, which read for one Action at a time and
/// verify its seal. Extension: this library may neither reference them nor read the seal. Cost of doing nothing: the rules job has no Action and no Task to compare with.</para>
/// </remarks>
internal sealed class RulesEventPageReader
{
    /// <summary>The rights in one query.</summary>
    internal const int RightsPerQuery = 100;

    /// <summary>The rows in one query for facts. Each is two conditions (id and version), and Dataverse takes at most 500 in one query.</summary>
    internal const int RowsPerFactQuery = 100;

    /// <summary>How many events may be above a row, one over the other.</summary>
    internal const int MaxEventsAbove = 10;

    private readonly IpFactReadProof _proof;
    private readonly Guid _me;
    private readonly IpSecureTeamStatement _secureTeam;

    /// <param name="proof">The run's proof; every read is sent over its connection.</param>
    /// <param name="me">The BFF's application user, whose rows are the engine's. Not the identity that reads.</param>
    /// <param name="secureTeam">What the BFF stated about the Secure Record owner team. The team is found again for every page (<see cref="IpSecureTeam.FindAsync"/>).</param>
    internal RulesEventPageReader(IpFactReadProof proof, Guid me, IpSecureTeamStatement secureTeam)
    {
        _proof = proof ?? throw new ArgumentNullException(nameof(proof));
        if (me == Guid.Empty)
            throw new ArgumentException("The application's own identity is unknown; no engine row can be told.", nameof(me));
        _me = me;
        _secureTeam = secureTeam ?? throw new ArgumentNullException(nameof(secureTeam));
    }

    /// <summary>The Actions and Tasks about the rights of <paramref name="rights"/>.</summary>
    /// <exception cref="IpFactsNotReadException">Something the page needs was not read. A fault of the service reaches the caller as it is.</exception>
    internal async Task<RulesEventPage> ReadAsync(IpFactPage rights, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rights);
        var judge = await JudgeAsync(rights.Items, ct).ConfigureAwait(false);

        // 1. Restriction columns only: the rows about the rights, what is above them, and the rows their Actions caused.
        var asked = new Dictionary<Guid, Entity>();
        foreach (var group in judge.Families.Keys.Chunk(RightsPerQuery))
        {
            await AskAsync(asked, Where(RulesEventColumns.EngineRight, group, typed: false), ct).ConfigureAwait(false);
            await AskAsync(asked, Where(RulesEventColumns.RegardingRight, group, typed: true), ct).ConfigureAwait(false);
        }

        await judge.AddAsync(asked.Values, ct).ConfigureAwait(false);
        var caused = new Dictionary<Guid, Entity>();
        foreach (var group in asked.Keys.Where(judge.IsCleared).ToList().Chunk(WholeRead.IdsPerQuery))
            await AskAsync(caused, In(RulesEventColumns.SourceAction, group), ct).ConfigureAwait(false);
        await judge.AddAsync(caused.Values, ct).ConfigureAwait(false);
        foreach (var (id, _) in caused)
            asked.TryAdd(id, judge.Find(id)); // as it was judged: an event read before may have changed since

        // The source Actions themselves, those that no query above asks for too: a Task is nothing without its Action.
        foreach (var id in asked.Values.Where(r => judge.IsCleared(r.Id)).Select(SourceOf).OfType<Guid>().ToList())
            asked.TryAdd(id, judge.Find(id));

        // 2. The facts of what was cleared, at the version that was cleared.
        var facts = await FactsAsync([.. asked.Values.Where(r => judge.IsCleared(r.Id) && judge.RightOf(r) is not null)], ct).ConfigureAwait(false);
        var kinds = await KindsAsync(facts.Values, ct).ConfigureAwait(false);
        var rows = facts.Values
            .Select(f => RulesEventRow.Of(f, VersionOf(f), judge.RightOf(f)!.Value, KindOf(f, kinds), _me))
            .ToDictionary(r => r.Id);
        DropWithoutSource(rows);
        var (byRight, byAction, total) = Count(asked.Values.Where(r => !rows.ContainsKey(r.Id)), judge, rows);
        return new RulesEventPage([.. rows.Values.OrderBy(r => r.Id)], byRight, byAction, total);
    }

    /// <summary>The rows of <paramref name="page"/> whose results may be stored now, by rows and a team that are read now: still ordinary, unchanged, and about a right of
    /// <paramref name="rights"/>.</summary>
    /// <exception cref="IpFactsNotReadException">Something was not read: nothing of the page may be stored.</exception>
    internal async Task<RulesEventPageToStore> StillOrdinaryAsync(RulesEventPage page, IpFactPageToStore rights, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(rights);
        var judge = await JudgeAsync(rights.Items, ct).ConfigureAwait(false);
        var now = await WholeRead.ByIdsAsync(
            _proof.Entities, RulesEventColumns.Table, RulesEventColumns.IdColumn, RulesEventColumns.RestrictionColumns, page.Rows.Select(r => r.Id), ct).ConfigureAwait(false);
        await judge.AddAsync(now.Values, ct).ConfigureAwait(false);
        var rows = page.Rows
            .Where(r => now.TryGetValue(r.Id, out var row) && judge.IsCleared(r.Id) && RulesEventColumns.VersionOf(row) == r.Version && judge.Families.ContainsKey(r.RightId))
            .ToDictionary(r => r.Id);
        DropWithoutSource(rows);

        var gone = page.Rows.Where(r => !rows.ContainsKey(r.Id)).ToList();
        return new RulesEventPageToStore(
            [.. page.Rows.Where(r => rows.ContainsKey(r.Id))],
            Sums(gone.SelectMany(r => (now.TryGetValue(r.Id, out var row) ? Judge.RightsOf(row) : []).Append(r.RightId).Distinct()).Where(judge.Families.ContainsKey)),
            Sums(gone.Select(r => r.SourceActionId).OfType<Guid>().Where(rows.ContainsKey)),
            gone.Count);
    }

    // ── The reads ───────────────────────────────────────────────────────────────────────────────

    private async Task<Judge> JudgeAsync(IReadOnlyList<IpFactPageItem> rights, CancellationToken ct) =>
        new(_proof.Entities, rights.ToDictionary(r => r.RightId, r => r.FamilyId), await IpSecureTeam.FindAsync(_proof, _secureTeam, ct).ConfigureAwait(false));

    private async Task AskAsync(Dictionary<Guid, Entity> found, FilterExpression filter, CancellationToken ct)
    {
        foreach (var row in await RowsAsync(RulesEventColumns.RestrictionColumns, filter, ct).ConfigureAwait(false))
            found.TryAdd(row.Id, row);
    }

    private Task<IReadOnlyList<Entity>> RowsAsync(IReadOnlyList<string> columns, FilterExpression filter, CancellationToken ct) =>
        WholeRead.RowsAsync(_proof.Entities, new QueryExpression(RulesEventColumns.Table) { ColumnSet = new ColumnSet([.. columns]), Criteria = filter }, ct);

    /// <summary>The facts of <paramref name="cleared"/>, of each row by its id and the version it was cleared at. A row that changed since is not in the answer.</summary>
    private async Task<IReadOnlyDictionary<Guid, Entity>> FactsAsync(IReadOnlyList<Entity> cleared, CancellationToken ct)
    {
        var facts = new Dictionary<Guid, Entity>();
        foreach (var group in cleared.Chunk(RowsPerFactQuery))
        {
            var versions = group.ToDictionary(r => r.Id, VersionOf);
            var any = new FilterExpression(LogicalOperator.Or);
            foreach (var (id, version) in versions)
            {
                var one = any.AddFilter(LogicalOperator.And);
                one.AddCondition(RulesEventColumns.IdColumn, ConditionOperator.Equal, id);
                one.AddCondition(RulesEventColumns.VersionColumn, ConditionOperator.Equal, version);
            }

            foreach (var row in await RowsAsync(RulesEventColumns.FactColumns, any, ct).ConfigureAwait(false))
            {
                if (versions.TryGetValue(row.Id, out var version) && RulesEventColumns.VersionOf(row) == version)
                    facts[row.Id] = row;
            }
        }

        return facts;
    }

    private Task<IReadOnlyDictionary<Guid, Entity>> KindsAsync(IEnumerable<Entity> rows, CancellationToken ct) =>
        WholeRead.ByIdsAsync(
            _proof.Entities, RulesEventColumns.TypeTable, RulesEventColumns.TypeIdColumn, RulesEventColumns.TypeColumns,
            rows.Select(r => IdOf(r, RulesEventColumns.TypeLookup)).OfType<Guid>(), ct);

    /// <summary>The rows about one of <paramref name="rights"/> by <paramref name="column"/>, without docket candidates; <paramref name="typed"/>: and without rows that have no type code.</summary>
    private static FilterExpression Where(string column, IEnumerable<Guid> rights, bool typed)
    {
        var filter = In(column, rights);
        if (typed)
        {
            filter.AddCondition(RulesEventColumns.TypeCode, ConditionOperator.NotNull);
            filter.AddCondition(RulesEventColumns.TypeCode, ConditionOperator.NotEqual, RulesEventColumns.CandidateTypeCode);
        }
        else
        {
            var type = filter.AddFilter(LogicalOperator.Or);
            type.AddCondition(RulesEventColumns.TypeCode, ConditionOperator.Null);
            type.AddCondition(RulesEventColumns.TypeCode, ConditionOperator.NotEqual, RulesEventColumns.CandidateTypeCode);
        }

        return filter;
    }

    private static FilterExpression In(string column, IEnumerable<Guid> ids)
    {
        var filter = new FilterExpression(LogicalOperator.And);
        filter.AddCondition(column, ConditionOperator.In, ids.Cast<object>().ToArray());
        return filter;
    }

    // ── What was read ───────────────────────────────────────────────────────────────────────────

    /// <summary>Takes out every row whose source Action is not among <paramref name="rows"/>, and the rows that one caused.</summary>
    private static void DropWithoutSource(Dictionary<Guid, RulesEventRow> rows)
    {
        while (rows.Values.Where(r => r.SourceActionId is { } source && !rows.ContainsKey(source)).ToList() is { Count: > 0 } without)
        {
            foreach (var row in without)
                rows.Remove(row.Id);
        }
    }

    private static (IReadOnlyDictionary<Guid, int> ByRight, IReadOnlyDictionary<Guid, int> ByAction, int Total) Count(
        IEnumerable<Entity> leftOut, Judge judge, IReadOnlyDictionary<Guid, RulesEventRow> rows)
    {
        var gone = leftOut.ToList();
        return (Sums(gone.SelectMany(r => Judge.RightsOf(r).Distinct()).Where(judge.Families.ContainsKey)),
            Sums(gone.Select(SourceOf).OfType<Guid>().Where(rows.ContainsKey)), gone.Count);
    }

    private static IReadOnlyDictionary<Guid, int> Sums(IEnumerable<Guid> ids) => ids.GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());

    /// <summary>Whether the row's type is an Action's: null when the type was not found, has no known kind, or has another code than the row.</summary>
    private static bool? KindOf(Entity row, IReadOnlyDictionary<Guid, Entity> types) =>
        IdOf(row, RulesEventColumns.TypeLookup) is not { } id || !types.TryGetValue(id, out var type)
        || !string.Equals(type.GetAttributeValue<string>(RulesEventColumns.TypeCode), row.GetAttributeValue<string>(RulesEventColumns.TypeCode), StringComparison.Ordinal)
            ? null
            : type.GetAttributeValue<OptionSetValue>(RulesEventColumns.TypeKind)?.Value switch
            {
                RulesEventColumns.ActionKind => true,
                RulesEventColumns.TaskKind => false,
                _ => null,
            };

    private static long VersionOf(Entity row) => RulesEventColumns.VersionOf(row) ?? throw new IpFactsNotReadException("An event was read without its version.");

    private static Guid? SourceOf(Entity row) => IdOf(row, RulesEventColumns.SourceAction);

    private static Guid? IdOf(Entity row, string column) =>
        row.GetAttributeValue<EntityReference>(column) is { } named && named.Id != Guid.Empty ? named.Id : null;

    /// <summary>Whether a row about <paramref name="rights"/> may be filed by <paramref name="filing"/> under <paramref name="named"/>. An event there is judged by itself, and the right of
    /// <see cref="RulesEventColumns.RegardingRight"/> is among <paramref name="rights"/>, which were compared with the page. A link to a right in any other column was not: it may not stand.</summary>
    internal static bool MayStand((string Column, string Target) filing, Guid named, IReadOnlyCollection<Guid> rights, IReadOnlyDictionary<Guid, Guid?> families) =>
        filing.Target switch
        {
            RulesEventColumns.Table => true,
            IpRightParents.RightTable => filing.Column == RulesEventColumns.RegardingRight,
            IpNumbering.FamilyTable => rights.Count > 0 && rights.All(right => families.TryGetValue(right, out var family) && family == named),
            _ => false,
        };

    // ── Who is ordinary ─────────────────────────────────────────────────────────────────────────

    /// <summary>Which events are ordinary for a page of rights, from their restriction columns.</summary>
    private sealed class Judge(IGenericEntityService entities, IReadOnlyDictionary<Guid, Guid?> families, Guid? secureOwnerTeam)
    {
        private readonly IReadOnlyList<(string Column, string Target)> _filings = RulesEventColumns.Filings;
        private readonly Dictionary<Guid, Entity> _rows = [];
        private readonly HashSet<Guid> _asked = [];
        private HashSet<Guid> _cleared = [];

        /// <summary>The rights of the page, each with its family.</summary>
        internal IReadOnlyDictionary<Guid, Guid?> Families { get; } = families;

        /// <summary>Whether the row is ordinary with everything above it. A row that was not read is not.</summary>
        internal bool IsCleared(Guid id) => _cleared.Contains(id);

        /// <summary>A row that was read.</summary>
        internal Entity Find(Guid id) => _rows[id];

        /// <summary>The right of the page the row is about; the engine's own link comes first.</summary>
        internal Guid? RightOf(Entity row) => RightsOf(row).Where(Families.ContainsKey).Select(id => (Guid?)id).FirstOrDefault();

        /// <summary>Every right the row names.</summary>
        internal static IEnumerable<Guid> RightsOf(Entity row) =>
            new[] { RulesEventColumns.EngineRight, RulesEventColumns.RegardingRight }.Select(column => row.GetAttributeValue<EntityReference>(column)?.Id).OfType<Guid>();

        /// <summary>Adds <paramref name="rows"/>, reads the events above them and judges everything that was added so far.</summary>
        internal async Task AddAsync(IEnumerable<Entity> rows, CancellationToken ct)
        {
            void Take(IEnumerable<Entity> read)
            {
                foreach (var row in read)
                {
                    _rows.TryAdd(row.Id, row);
                    _asked.Add(row.Id);
                }
            }

            Take(rows);
            for (var step = 0; step < MaxEventsAbove; step++)
            {
                var above = _rows.Values.SelectMany(EventsAbove).Where(id => !_asked.Contains(id)).Distinct().ToList();
                if (above.Count == 0)
                    break;
                _asked.UnionWith(above);
                Take((await WholeRead.ByIdsAsync(
                    entities, RulesEventColumns.Table, RulesEventColumns.IdColumn, RulesEventColumns.RestrictionColumns, above, ct).ConfigureAwait(false)).Values);
            }

            // From the top down, one event at a time: a loop never comes to its top, and neither does a row with too many events above it.
            var open = _rows.Values.Where(Passes).ToList();
            _cleared = [];
            for (var step = 0; step <= MaxEventsAbove && open.Count > 0; step++)
            {
                var next = open.Where(row => EventsAbove(row).All(_cleared.Contains)).ToList();
                if (next.Count == 0)
                    return;
                _cleared.UnionWith(next.Select(row => row.Id));
                open.RemoveAll(row => _cleared.Contains(row.Id));
            }
        }

        /// <summary>The events the row is filed under, and its source Action.</summary>
        private IEnumerable<Guid> EventsAbove(Entity row) =>
            _filings.Where(f => f.Target == RulesEventColumns.Table).Select(f => f.Column).Append(RulesEventColumns.SourceAction)
                .Select(column => row.GetAttributeValue<EntityReference>(column)?.Id).OfType<Guid>();

        /// <summary>Whether the row itself is ordinary, without the events above it.</summary>
        private bool Passes(Entity row)
        {
            var team = IdOf(row, IpRightParents.OwningTeamColumn);
            if (AccessPermissionLevels.RankOf(row.GetAttributeValue<OptionSetValue>(RecordColumnSets.AccessPermissionColumn)?.Value) != 0
                || (team ?? IdOf(row, IpRightParents.OwningUserColumn)) is null
                || (team is not null && team == secureOwnerTeam)
                || RulesEventColumns.VersionOf(row) is null)
                return false;

            var rights = RightsOf(row).ToList();
            return rights.Distinct().Count() <= 1
                   && rights.All(Families.ContainsKey)
                   && _filings.All(filing => row.GetAttributeValue<EntityReference>(filing.Column) is not { } named || MayStand(filing, named.Id, rights, Families));
        }
    }
}
