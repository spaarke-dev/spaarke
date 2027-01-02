using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Reading;

namespace Spaarke.Rules.Data;

/// <summary>The fact document of one right of a page.</summary>
/// <param name="RightId">The right.</param>
/// <param name="Document">Its document, the same as every other reader of these rows gives.</param>
/// <param name="Rights">Every right whose facts went into the document, the right itself, and every right that a link behind <c>priorityClaim</c> names.</param>
/// <param name="ParentId">The parent right it had when it was read, whose facts the document holds.</param>
/// <param name="FamilyId">The family it had when it was read, whose facts the document holds.</param>
internal sealed record IpFactPageItem(Guid RightId, JsonElement Document, IReadOnlySet<Guid> Rights, Guid? ParentId, Guid? FamilyId);

/// <summary>What <see cref="IpFactPageReader.ReadAsync"/> gives for a page of rights.</summary>
/// <param name="Items">The documents, in the order the rights were asked for.</param>
/// <param name="NotRead">Rights without a document that say nothing about themselves: there was no row, or a row of theirs changed while the page was read.</param>
/// <param name="LeftOut">How many rights are left out because they, or a right or family their facts name, are not ordinary or cannot be told. The number only, for the sum of a run.</param>
internal sealed record IpFactPage(IReadOnlyList<IpFactPageItem> Items, IReadOnlyList<Guid> NotRead, int LeftOut);

/// <summary>What <see cref="IpFactPageReader.StillOrdinaryAsync"/> gives for the items of a page. A type of its own, so that a page that was not asked about is not stored for one that was.</summary>
/// <param name="Items">The items that may be stored now.</param>
/// <param name="NotRead">Rights whose document is not of now: they have another parent or family than it was made with, or no row. The next run reads them.</param>
/// <param name="LeftOut">How many items may not be stored because their right, or one whose facts went in, is not ordinary now or cannot be told. The number only.</param>
internal sealed record IpFactPageToStore(IReadOnlyList<IpFactPageItem> Items, IReadOnlyList<Guid> NotRead, int LeftOut);

/// <summary>
/// The facts of a page of IP rights, read as a background application: ordinary rights only, and for each of them the document that <see cref="IpFactAssembly"/> and
/// <see cref="IpFactReadModel"/> make from its rows.
/// </summary>
/// <remarks>
/// <para><b>Who may be read is decided first.</b> The order of the reads is the rule: (1) the restriction columns of the page's rights and of everything above them
/// (<see cref="OrdinaryIpRightChain"/>); (2) the ids of their children, of the ends of their links and of their families' first filing rights, and, of the rights that (1) cleared, the
/// filing types of each right and of the two above it, which say whose claimed priority links count for <c>priorityClaim</c>, and the ids of the ends of those links; (3) the restriction
/// of all these ends, children and first filing rights, with everything above them; (4) the facts, of what (1) and (3) cleared and of nothing else. A right whose facts name one that is not ordinary is left out whole, never shown
/// without that fact.</para>
/// <para><b>Between (2) and (4) a record can change.</b> A fact row that names a right or a family that was not cleared leaves its right out. One that names a cleared right
/// that was not read makes its right not read; the next run reads it. Whose links count for <c>priorityClaim</c> is chosen again from the facts that (4) read.</para>
/// <para><b>The ends of those links</b> are cleared like every other end, and no fact of them is read. One that is not ordinary leaves the right out.</para>
/// <para><b>Before a result is stored</b> the caller asks <see cref="StillOrdinaryAsync"/>.</para>
/// <para><b>Nothing is an empty answer by accident.</b> Every query is read to its end (<see cref="WholeRead"/>). What was not read throws, and the page is tried again.</para>
/// <para><b>Logs</b> carry ids and codes, and nothing of the rights left out. No number of a page is logged: with the others it tells how many were left out, which is for a whole run only.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <c>IpFactSource</c> of the BFF reads one right, and one that is not ordinary too. Extension: it holds the
/// questions about a person, which this library may not know, and it asks one right after the other. Cost of doing nothing: the rules job has no facts it may read.</para>
/// </remarks>
internal sealed class IpFactPageReader
{
    /// <summary>The rights in one query for the rows that belong to them.</summary>
    internal const int RightsPerQuery = 100;

    /// <summary>The rights in one query for renewal rows. Each adds its own id and the row ids of its <see cref="IpRenewalRowId.MaxPeriod"/> periods, so five make 1,005 values: SQL Server
    /// takes at most 2,100 parameters in one query, and Dataverse adds some of its own.</summary>
    internal const int RightsPerRenewalQuery = 5;

    // What a background application's document is built with. Constants, so that no caller can choose otherwise.
    private const bool ReadAsApplication = true;
    private const bool NextRenewalUnavailable = false;

    private const string RightTable = IpRightParents.RightTable;
    private const string ParentColumn = IpClassification.ParentColumn;
    private const string RightColumn = IpParties.RightColumn;
    private const string FamilyColumn = IpParties.FamilyColumn;
    private const string FirstFilingColumn = "sprk_firstfilingrightid";

    private static readonly IReadOnlyList<string> LinkEndColumns = [IpLinks.FromRightColumn, IpLinks.ToRightColumn];

    /// <summary>What a right is read with to choose whose links count for <c>priorityClaim</c>.</summary>
    private static readonly IReadOnlyList<string> PriorityClaimRightColumns = [ParentColumn, "sprk_filingtypeid"];

    /// <summary>What those links are read with.</summary>
    private static readonly IReadOnlyList<string> PriorityClaimLinkColumns = [.. LinkEndColumns, IpLinks.LinkTypeColumn, IpFactRows.ClaimedColumn];

    private readonly IGenericEntityService _entities;
    private readonly Guid _me;
    private readonly IpReinstatementReader _reinstatements;
    private readonly IpFactReferenceTables _references;
    private readonly Func<CancellationToken, Task<Guid?>> _secureOwnerTeam;
    private readonly ILogger<IpFactPageReader> _logger;

    /// <param name="proof">The run's proof; every read is sent over its connection.</param>
    /// <param name="me">The BFF's application user, whose renewal rows count. Not the identity that reads.</param>
    /// <param name="reinstatements">Reads the rights' lasting reinstatements, over the connection of <paramref name="proof"/> (<see cref="IpFactReadProof.Entities"/>); one over another is refused.</param>
    /// <param name="references">The reference rows, loaded for this run.</param>
    /// <param name="secureOwnerTeam">The Secure Record owner team; null only when this environment has none. It throws when that cannot be told. It is
    /// <see cref="IpSecureTeam.FindAsync"/> over the same proof.</param>
    /// <param name="logger">Takes ids and codes.</param>
    internal IpFactPageReader(
        IpFactReadProof proof, Guid me, IpReinstatementReader reinstatements, IpFactReferenceTables references,
        Func<CancellationToken, Task<Guid?>> secureOwnerTeam, ILogger<IpFactPageReader> logger)
    {
        ArgumentNullException.ThrowIfNull(proof);
        if (me == Guid.Empty)
            throw new ArgumentException("The application's own identity is unknown; no renewal history can be judged.", nameof(me));
        _entities = proof.Entities;
        _me = me;
        _reinstatements = reinstatements ?? throw new ArgumentNullException(nameof(reinstatements));
        if (!reinstatements.ReadsOver(proof.Entities))
            throw new ArgumentException("The reinstatements are not read over the connection that was proven.", nameof(reinstatements));
        _references = references ?? throw new ArgumentNullException(nameof(references));
        _secureOwnerTeam = secureOwnerTeam ?? throw new ArgumentNullException(nameof(secureOwnerTeam));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The documents of the ordinary rights among <paramref name="rightIds"/>, as of <paramref name="asOf"/>.</summary>
    /// <exception cref="IpFactsNotReadException">Something the page needs was not read. A fault of the service reaches the caller as it is.</exception>
    internal async Task<IpFactPage> ReadAsync(IReadOnlyCollection<Guid> rightIds, Instant asOf, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rightIds);
        var page = new Page([.. rightIds.Distinct()]);
        if (page.Asked.Count == 0)
            return new IpFactPage([], [], 0);

        // 1. The page's rights: restriction columns only.
        var chains = new Chains(_entities, await SecureOwnerTeamAsync(ct).ConfigureAwait(false));
        await chains.JudgeAsync(page.Asked, ct).ConfigureAwait(false);
        foreach (var id in page.Asked)
        {
            if (chains.IsMissing(id))
                page.NotRead.Add(id);
            else if (chains.Find(id) is { } chain)
                page.In.Add(id, new Subject(id, chain));
            else
                page.LeftOut.Add(id);
        }

        // 2. Whom their facts will name: ids only.
        await FindRelatedAsync(page, ct).ConfigureAwait(false);
        await FindPriorityClaimEndsAsync(page, chains, ct).ConfigureAwait(false);

        // 3. The restriction of those.
        await chains.JudgeAsync(page.Subjects().SelectMany(s => s.Related).ToList(), ct).ConfigureAwait(false);
        foreach (var subject in page.Subjects())
            page.Settle(subject, subject.Related.All(id => subject.Clear(chains.Find(id))) ? Fate.In : Fate.LeftOut);

        // 4. The facts.
        await ReadRightsAsync(page, ct).ConfigureAwait(false);
        await ReadPriorityClaimLinksAsync(page, ct).ConfigureAwait(false);
        await ReadFamiliesAsync(page, ct).ConfigureAwait(false);
        var ofRights = await ReadRowsOfRightsAsync(page, ct).ConfigureAwait(false);
        var histories = await ReadHistoriesAsync(page, ct).ConfigureAwait(false);
        var runs = await IpWizardRunRows.ReadAsync(
            _entities, page.Subjects().SelectMany(s => new[] { s.Fact, PriorityClaimRunRightOf(s) }).OfType<IpFactRight>().Select(IpFactAssembly.WizardRunIdOf).OfType<Guid>(), ct)
            .ConfigureAwait(false);

        LogHistories(page, histories);
        var items = page.Subjects().Select(s => new IpFactPageItem(
            s.Id, IpFactReadModel.ToElement(IpFactReadModel.Build(WorldOf(s, ofRights, histories, runs), asOf)), s.RightsInDocument(), s.ParentId, s.FamilyId)).ToList();
        return new IpFactPage(items, page.NotRead, page.LeftOut.Count);
    }

    /// <summary>The items of <paramref name="page"/> that may be stored now, by rows, chains and a team that are read now: the right and every right whose facts went in are ordinary, and
    /// the right still has the parent and the family that its document was made with.</summary>
    /// <exception cref="IpFactsNotReadException">Something was not read: nothing of the page may be stored.</exception>
    internal async Task<IpFactPageToStore> StillOrdinaryAsync(IpFactPage page, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.Items.Count == 0)
            return new IpFactPageToStore([], [], 0);
        var chains = new Chains(_entities, await SecureOwnerTeamAsync(ct).ConfigureAwait(false));
        await chains.JudgeAsync(page.Items.SelectMany(i => i.Rights.Append(i.RightId)).ToList(), ct).ConfigureAwait(false);

        // What is not ordinary comes first: a right that moved as well is counted, not named.
        Fate FateOf(IpFactPageItem item) =>
            !item.Rights.Where(id => id != item.RightId).All(id => chains.Find(id) is not null) ? Fate.LeftOut
            : chains.IsMissing(item.RightId) ? Fate.NotRead
            : chains.Find(item.RightId) is not { } now ? Fate.LeftOut
            : now.ParentId == item.ParentId && now.FamilyId == item.FamilyId ? Fate.In
            : Fate.NotRead;

        var fates = page.Items.ToLookup(FateOf);
        return new IpFactPageToStore([.. fates[Fate.In]], [.. fates[Fate.NotRead].Select(i => i.RightId)], fates[Fate.LeftOut].ToList().Count);
    }

    /// <summary>Whether each of <paramref name="owners"/> has an answer about its reinstatement. One without is neither "none" nor withheld: its right has no document.</summary>
    internal static bool EveryOwnerIsAnswered(IReadOnlyList<Guid> owners, IReadOnlyDictionary<Guid, IpLastingReinstatement> reinstatements) =>
        owners.All(reinstatements.ContainsKey);

    // ── The reads, in their order ───────────────────────────────────────────────────────────────

    private async Task<Guid?> SecureOwnerTeamAsync(CancellationToken ct) =>
        await _secureOwnerTeam(ct).ConfigureAwait(false) is not { } team ? null
            : team != Guid.Empty ? team
            : throw new IpFactsNotReadException("The Secure Record owner team cannot be told.");

    /// <summary>Step 2: the children of each right, the ends of the links its document shows or counts, and its family's first filing right. No fact.</summary>
    private async Task FindRelatedAsync(Page page, CancellationToken ct)
    {
        var children = await ChildrenAsync(page, ct).ConfigureAwait(false);
        var links = await LinksAsync(page, LinkEndColumns, ct).ConfigureAwait(false);
        var families = await FamiliesAsync(page, [FirstFilingColumn], ct).ConfigureAwait(false);
        foreach (var subject in page.Subjects())
        {
            var ends = links.Where(l => subject.HasLink(IdOf(l, IpLinks.FromRightColumn), IdOf(l, IpLinks.ToRightColumn)))
                .SelectMany(l => LinkEndColumns.Select(column => IdOf(l, column))).OfType<Guid>();
            subject.Judged.UnionWith(children[subject.Id].Concat(ends));
            subject.Related.UnionWith(subject.Judged);
            if (subject.FamilyId is { } family && IdOf(families[family], FirstFilingColumn) is { } first)
                subject.Related.Add(first);
        }
    }

    /// <summary>Step 2, for <c>priorityClaim</c>: the ends of the claimed priority links of each right that answers it and is neither the page's right nor its parent. It is chosen by the
    /// filing types of the page's right and of the two above it, which step 1 cleared.</summary>
    private async Task FindPriorityClaimEndsAsync(Page page, Chains chains, CancellationToken ct)
    {
        var nearest = page.Subjects().SelectMany(s => s.ParentId is { } parent ? new[] { s.Id, parent, chains.Find(parent)?.ParentId } : [s.Id]).OfType<Guid>();
        var rights = (await WholeRead.ByIdsAsync(_entities, RightTable, IpFactRows.RightIdColumn, PriorityClaimRightColumns, nearest, ct).ConfigureAwait(false))
            .ToDictionary(r => r.Key, r => IpFactRows.RightOf(r.Value));
        var filingTypes = _references.FilingTypes(rights.Values.Select(r => r.FilingTypeId).OfType<Guid>());
        foreach (var subject in page.Subjects().Where(s => rights.ContainsKey(s.Id)))
            subject.AnsweringRight = IpFactAssembly.PriorityClaimRight(rights[subject.Id], rights, filingTypes);

        var links = await PriorityClaimLinksAsync(page, ct).ConfigureAwait(false);
        foreach (var subject in page.Subjects().Where(s => s.OtherAnsweringRight is not null))
            subject.Related.UnionWith(links[subject.OtherAnsweringRight].Select(l => l.ToRightId).OfType<Guid>());
    }

    /// <summary>Whose links count for <c>priorityClaim</c>, chosen from the facts that were read, and those links as they are now.</summary>
    private async Task ReadPriorityClaimLinksAsync(Page page, CancellationToken ct)
    {
        foreach (var subject in page.Subjects())
            subject.AnsweringRight = IpFactAssembly.PriorityClaimRight(subject.Fact, subject.Rights, subject.FilingTypes);
        var links = await PriorityClaimLinksAsync(page, ct).ConfigureAwait(false);
        foreach (var subject in page.Subjects().Where(s => s.OtherAnsweringRight is not null))
        {
            subject.PriorityClaimLinks = links[subject.OtherAnsweringRight].ToList();
            page.Settle(subject, subject.PriorityClaimLinks.All(l => subject.Covers(l.ToRightId)) ? Fate.In : Fate.LeftOut);
        }
    }

    /// <summary>The rights, the children and links as they are now, and the parents that only a filing date is judged by.</summary>
    private async Task ReadRightsAsync(Page page, CancellationToken ct)
    {
        var rights = (await WholeRead.ByIdsAsync(_entities, RightTable, IpFactRows.RightIdColumn, IpFactRows.RightColumns,
            page.Subjects().SelectMany(s => s.Judged), ct).ConfigureAwait(false)).ToDictionary(r => r.Key, r => IpFactRows.RightOf(r.Value));
        var links = (await LinksAsync(page, IpFactRows.LinkColumns, ct).ConfigureAwait(false)).Select(IpFactRows.LinkOf).ToList();
        var children = await ChildrenAsync(page, ct).ConfigureAwait(false);
        foreach (var subject in page.Subjects())
            page.Settle(subject, subject.Take(rights, links, children[subject.Id].ToList()));

        foreach (var subject in page.Subjects())
        {
            subject.References = IpFactAssembly.ReferencesOf(subject.Rights.Values, subject.Children, subject.Links);
            subject.FilingTypes = _references.FilingTypes(subject.References.FilingTypes);
            subject.DateParentIds = IpFactAssembly.FilingDateParentIds(subject.Rights, subject.FilingTypes);
        }

        // A parent that is not judged itself is read with the two columns that judge a date. Its id is a judged right's parent, so it is cleared.
        var parents = await WholeRead.ByIdsAsync(_entities, RightTable, IpFactRows.RightIdColumn, IpFactRows.FilingDateParentColumns,
            page.Subjects().SelectMany(s => s.DateParentIds).Where(id => !rights.ContainsKey(id)), ct).ConfigureAwait(false);
        foreach (var (id, row) in parents)
            rights[id] = IpFactRows.RightOf(row);
        foreach (var subject in page.Subjects())
        {
            if (!subject.DateParentIds.All(rights.ContainsKey))
            {
                page.Settle(subject, Fate.NotRead);
                continue;
            }

            var ofSubject = subject.DateParentIds.ToDictionary(id => id, id => rights[id]);
            subject.DateParents = new IpFactFilingDateParents(
                ofSubject, _references.FilingTypes(IpFactAssembly.MissingFilingTypes(ofSubject.Values, subject.FilingTypes)));
        }
    }

    private async Task ReadFamiliesAsync(Page page, CancellationToken ct)
    {
        var families = await FamiliesAsync(page, IpFactRows.FamilyColumns, ct).ConfigureAwait(false);
        foreach (var subject in page.Subjects().Where(s => s.FamilyId is not null))
        {
            subject.Family = IpFactRows.FamilyOf(families[subject.FamilyId!.Value]);
            page.Settle(subject, subject.Covers(subject.Family.FirstFilingRightId) ? Fate.In : Fate.LeftOut);
        }
    }

    /// <summary>The classes, the design items and the owners.</summary>
    private async Task<RowsOfRights> ReadRowsOfRightsAsync(Page page, CancellationToken ct)
    {
        async Task<ILookup<Guid?, Entity>> OfRightsAsync(string table, IReadOnlyList<string> columns) =>
            (await WhereAsync(table, [.. columns, RightColumn], page.Groups().Select(g => Where(RightColumn, g.Select(s => s.Id))), ct).ConfigureAwait(false))
            .ToLookup(row => IdOf(row, RightColumn));

        var classes = await OfRightsAsync(IpFactRows.ClassTable, IpFactRows.ClassColumns).ConfigureAwait(false);
        var items = await OfRightsAsync(IpFactRows.DesignItemTable, IpFactRows.DesignItemColumns).ConfigureAwait(false);

        // The rows of the rights, and those of their families that name no right: another right's own row is not asked for.
        var owners = (await WhereAsync(IpFactRows.OwnershipTable, IpFactRows.OwnershipColumns, page.Groups().Select(group =>
        {
            var either = new FilterExpression(LogicalOperator.Or);
            either.AddFilter(Where(RightColumn, group.Select(s => s.Id)));
            if (group.Select(s => s.FamilyId).OfType<Guid>().Distinct().ToList() is { Count: > 0 } families)
            {
                var ofFamily = Where(FamilyColumn, families);
                ofFamily.AddCondition(RightColumn, ConditionOperator.Null);
                either.AddFilter(ofFamily);
            }

            return either;
        }), ct).ConfigureAwait(false)).Select(IpFactRows.OwnershipOf).ToList();
        foreach (var subject in page.Subjects())
        {
            subject.Ownership = owners.Where(o => o.RightId == subject.Id || (o.RightId is null && o.FamilyId is not null && o.FamilyId == subject.FamilyId)).ToList();
            page.Settle(subject, subject.Ownership.All(o => subject.Covers(o.RightId) && subject.CoversFamily(o.FamilyId)) ? Fate.In : Fate.LeftOut);
        }

        return new RowsOfRights(classes, items);
    }

    /// <summary>The renewal rows, who created them, and the lasting reinstatements.</summary>
    private async Task<Histories> ReadHistoriesAsync(Page page, CancellationToken ct)
    {
        var renewals = new Dictionary<Guid, IpFactRenewal>();
        foreach (var group in page.Owners().Chunk(RightsPerRenewalQuery))
        {
            // A row can belong to two rights, by the right it names and by its id, so it can come twice. It counts once.
            foreach (var row in await IpRenewalHistorySource.ReadRowsAsync(_entities, group, IpFactRows.RenewalColumns, ct).ConfigureAwait(false))
                renewals.TryAdd(row.Id, IpFactRows.RenewalOf(row));
        }

        foreach (var subject in page.Subjects())
        {
            subject.Renewals = subject.Owners.SelectMany(owner => IpRenewalHistory.RowsOf(renewals.Values, owner)).DistinctBy(row => row.Id).ToList();
            page.Settle(subject, subject.Renewals.All(row => subject.Covers(row.RightId)) ? Fate.In : Fate.LeftOut);
        }

        var creators = await IpRenewalHistorySource.CreatorKindsAsync(
            _entities, page.Subjects().SelectMany(s => s.Renewals).DistinctBy(row => row.Id).ToList(), _me, _logger, ct).ConfigureAwait(false);

        var identities = _reinstatements.NewIdentities();
        var reinstatements = new Dictionary<Guid, IpLastingReinstatement>();
        foreach (var group in page.Owners().Chunk(RightsPerQuery))
        {
            foreach (var (owner, answer) in await _reinstatements.ReadAsync(group, identities, IpReinstatementReader.EveryRecord, ct).ConfigureAwait(false))
                reinstatements[owner] = answer;
        }

        foreach (var (owner, answer) in reinstatements.Where(r => !page.LeftOut.Contains(r.Key)))
            IpReinstatementReader.LogNotUsed(_logger, owner, answer);
        if (reinstatements.Values.Any(r => r is IpLastingReinstatement.Unavailable))
            throw new IpFactsNotReadException("A right's reinstatement was not read; the renewal histories cannot be judged.");
        foreach (var subject in page.Subjects())
            page.Settle(subject, EveryOwnerIsAnswered(subject.Owners, reinstatements) ? Fate.In : Fate.NotRead);

        return new Histories(reinstatements, page.Subjects().ToDictionary(s => s.Id,
            s => IpFactAssembly.JudgeHistories(s.Owners, s.Renewals, _me, creators, reinstatements)));
    }

    private IpFactWorld WorldOf(Subject s, RowsOfRights ofRights, Histories histories, IReadOnlyDictionary<Guid, IpWizardRunState> runs) => IpFactAssembly.World(
        s.Fact,
        readAsApplication: ReadAsApplication,
        s.Rights,
        s.Children,
        s.DateParents,
        s.Family is { } family ? new Dictionary<Guid, IpFactFamily> { [family.Id] = family } : new Dictionary<Guid, IpFactFamily>(),
        s.FilingTypes,
        _references.Offices(s.References.Offices),
        _references.Stages(s.References.Stages),
        _references.ClosedReasons(s.References.ClosedReasons),
        _references.LinkTypes(s.References.LinkTypes),
        s.Links,
        ofRights.Classes[s.Id].Select(IpFactRows.ClassOf).ToList(),
        ofRights.DesignItems[s.Id].Select(IpFactRows.DesignItemOf).ToList(),
        histories.Judged[s.Id],
        nextRenewalUnavailable: NextRenewalUnavailable,
        histories.Reinstatements,
        s.Ownership,
        linksPending: LinksPending(s.Fact, runs),
        s.PriorityClaimLinks,
        priorityClaimLinksPending: PriorityClaimRunRightOf(s) is { } ofRun && LinksPending(ofRun, runs));

    private static bool LinksPending(IpFactRight right, IReadOnlyDictionary<Guid, IpWizardRunState> runs) =>
        IpFactAssembly.WizardRunIdOf(right) is { } runId && runs.TryGetValue(runId, out var run) && IpFactAssembly.LinksPending(right, run.FamilyId, run.Completed);

    private IpFactRight? PriorityClaimRunRightOf(Subject s) => IpFactAssembly.PriorityClaimRunRight(
        s.Fact, s.AnsweringRight, s.Rights, s.Links, _references.LinkTypes(s.References.LinkTypes), s.PriorityClaimLinks);

    /// <summary>What a reader logs about the histories that went into a document, once for each right.</summary>
    private void LogHistories(Page page, Histories histories)
    {
        foreach (var (owner, history) in page.Subjects().SelectMany(s => histories.Judged[s.Id]).DistinctBy(h => h.Key).Where(h => !page.LeftOut.Contains(h.Key)))
        {
            if (history is IpRenewalJudgedHistory<IpFactRenewal>.Unreadable unreadable)
                IpRenewalHistorySource.LogUnreadable(_logger, owner, unreadable);
            IpRenewalHistorySource.LogPersonRowsWithApplication(_logger, owner, history);
        }
    }

    // ── Queries used twice: once for ids, once for facts ────────────────────────────────────────

    /// <summary>The ids of the children, by the right they are filed under. Ids only, both times: a child's facts are read by its id, after it was cleared.</summary>
    private async Task<ILookup<Guid?, Guid>> ChildrenAsync(Page page, CancellationToken ct) =>
        (await WhereAsync(RightTable, [IpFactRows.RightIdColumn, ParentColumn], page.Groups().Select(g => Where(ParentColumn, g.Select(s => s.Id))), ct).ConfigureAwait(false))
        .ToLookup(row => IdOf(row, ParentColumn), row => row.Id);

    /// <summary>The links from the rights and from their parents, and the links into the rights.</summary>
    private Task<IReadOnlyList<Entity>> LinksAsync(Page page, IReadOnlyList<string> columns, CancellationToken ct) =>
        WhereAsync(IpFactRows.LinkTable, columns, page.Groups().Select(group =>
        {
            var either = new FilterExpression(LogicalOperator.Or);
            either.AddFilter(Where(IpLinks.FromRightColumn, group.SelectMany(s => s.Owners).Distinct()));
            either.AddFilter(Where(IpLinks.ToRightColumn, group.Select(s => s.Id)));
            return either;
        }), ct);

    /// <summary>The claimed priority links of the rights that answer <c>priorityClaim</c> and are neither the page's right they answer for nor its parent, by the right they are from.</summary>
    private async Task<ILookup<Guid?, IpFactLink>> PriorityClaimLinksAsync(Page page, CancellationToken ct)
    {
        var answering = page.Subjects().Select(s => s.OtherAnsweringRight).OfType<Guid>().Distinct().ToList();
        var links = (await WhereAsync(IpFactRows.LinkTable, PriorityClaimLinkColumns, answering.Chunk(RightsPerQuery).Select(group =>
        {
            var claimed = Where(IpLinks.FromRightColumn, group);
            claimed.AddCondition(IpFactRows.ClaimedColumn, ConditionOperator.Equal, true);
            return claimed;
        }), ct).ConfigureAwait(false)).Select(IpFactRows.LinkOf).ToList();
        var types = _references.LinkTypes(links.Select(l => l.LinkTypeId).OfType<Guid>());
        return answering.SelectMany(id => IpFactAssembly.PriorityClaimLinks(id, links, types)).ToLookup(l => l.FromRightId);
    }

    /// <summary>The families of the rights. One that has no row throws: it is not "the right has no family".</summary>
    private async Task<IReadOnlyDictionary<Guid, Entity>> FamiliesAsync(Page page, IReadOnlyList<string> columns, CancellationToken ct)
    {
        var ids = page.Subjects().Select(s => s.FamilyId).OfType<Guid>().Distinct().ToList();
        var families = await WholeRead.ByIdsAsync(_entities, IpNumbering.FamilyTable, IpFactRows.FamilyIdColumn, columns, ids, ct).ConfigureAwait(false);
        return ids.All(families.ContainsKey) ? families : throw new IpFactsNotReadException("The family of a right was not read.");
    }

    /// <summary>The rows that meet one of <paramref name="filters"/>, each once; one query for each filter.</summary>
    private async Task<IReadOnlyList<Entity>> WhereAsync(string table, IReadOnlyList<string> columns, IEnumerable<FilterExpression> filters, CancellationToken ct)
    {
        var rows = new Dictionary<Guid, Entity>();
        foreach (var filter in filters)
        {
            var query = new QueryExpression(table) { ColumnSet = new ColumnSet([.. columns]), Criteria = filter };
            foreach (var row in await WholeRead.RowsAsync(_entities, query, ct).ConfigureAwait(false))
                rows.TryAdd(row.Id, row);
        }

        return [.. rows.Values];
    }

    private static FilterExpression Where(string column, IEnumerable<Guid> ids)
    {
        var filter = new FilterExpression(LogicalOperator.And);
        filter.AddCondition(column, ConditionOperator.In, ids.Cast<object>().ToArray());
        return filter;
    }

    private static Guid? IdOf(Entity row, string column) =>
        row.GetAttributeValue<EntityReference>(column) is { } named && named.Id != Guid.Empty ? named.Id : null;

    // ── State of one read ───────────────────────────────────────────────────────────────────────

    /// <summary>What becomes of a right of the page.</summary>
    private enum Fate
    {
        /// <summary>It is still to have a document.</summary>
        In,

        /// <summary>It is counted, and nothing else is said of it.</summary>
        LeftOut,

        /// <summary>It has no document, and the next run reads it.</summary>
        NotRead,
    }

    /// <summary>The rows that belong to a right and name no other one, by right.</summary>
    private sealed record RowsOfRights(ILookup<Guid?, Entity> Classes, ILookup<Guid?, Entity> DesignItems);

    /// <summary>The reinstatements of the page's rights and parents, and the judged renewal histories by right of the page.</summary>
    private sealed record Histories(
        IReadOnlyDictionary<Guid, IpLastingReinstatement> Reinstatements,
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<Guid, IpRenewalJudgedHistory<IpFactRenewal>>> Judged);

    /// <summary>The rights of one page and what became of each.</summary>
    private sealed class Page(IReadOnlyList<Guid> asked)
    {
        internal IReadOnlyList<Guid> Asked { get; } = asked;

        internal Dictionary<Guid, Subject> In { get; } = [];

        internal List<Guid> NotRead { get; } = [];

        internal HashSet<Guid> LeftOut { get; } = [];

        /// <summary>The rights still in, in the order asked. A list of its own, so that a right can leave while it is walked.</summary>
        internal IReadOnlyList<Subject> Subjects() => Asked.Where(In.ContainsKey).Select(id => In[id]).ToList();

        /// <summary>The rights still in, as many as go into one query.</summary>
        internal IEnumerable<IReadOnlyList<Subject>> Groups() => Subjects().Chunk(RightsPerQuery);

        /// <summary>The rights still in and their parents, whose histories are judged.</summary>
        internal IReadOnlyList<Guid> Owners() => Subjects().SelectMany(s => s.Owners).Distinct().ToList();

        /// <summary>Takes a right out unless it stays in. What was read of it goes with it.</summary>
        internal void Settle(Subject subject, Fate fate)
        {
            if (fate == Fate.In)
                return;
            In.Remove(subject.Id);
            if (fate == Fate.LeftOut)
                LeftOut.Add(subject.Id);
            else
                NotRead.Add(subject.Id);
        }
    }

    /// <summary>One right of the page: what was cleared for it, and then its facts.</summary>
    private sealed class Subject
    {
        private readonly HashSet<Guid> _clearedRights;
        private readonly HashSet<Guid> _clearedFamilies;

        internal Subject(Guid id, Chain chain)
        {
            Id = id;
            ParentId = chain.ParentId;
            FamilyId = chain.FamilyId;
            _clearedRights = [.. chain.Rights];
            _clearedFamilies = [.. chain.Families];
            Judged = [.. chain.Rights];
            Owners = ParentId is { } parent ? [id, parent] : [id];
        }

        internal Guid Id { get; }

        /// <summary>The parent right and the family it had when it was cleared.</summary>
        internal Guid? ParentId { get; }

        internal Guid? FamilyId { get; }

        /// <summary>The right and its parent: whose outgoing links and whose renewals are read (<see cref="IpFactAssembly.Owners"/>).</summary>
        internal IReadOnlyList<Guid> Owners { get; }

        /// <summary>The rights whose restriction is asked in step 3.</summary>
        internal HashSet<Guid> Related { get; } = [];

        /// <summary>The rights that are read with every fact column: itself, those above it, its children and the ends of its links.</summary>
        internal HashSet<Guid> Judged { get; }

        /// <summary>Its own row, once <see cref="Take"/> has taken it.</summary>
        internal IpFactRight Fact => Rights[Id];

        internal Dictionary<Guid, IpFactRight> Rights { get; } = [];

        internal IReadOnlyList<IpFactRight> Children { get; private set; } = [];

        internal IReadOnlyList<IpFactLink> Links { get; private set; } = [];

        /// <summary>The right that answers <c>priorityClaim</c> (<see cref="IpFactAssembly.PriorityClaimRight"/>).</summary>
        internal Guid? AnsweringRight { get; set; }

        /// <summary>The same when its links are not among <see cref="Links"/>: it is neither the right nor its parent.</summary>
        internal Guid? OtherAnsweringRight => AnsweringRight is { } id && !Owners.Contains(id) ? id : null;

        /// <summary>The claimed priority links of <see cref="OtherAnsweringRight"/> (<see cref="IpFactWorld.PriorityClaimLinks"/>).</summary>
        internal IReadOnlyList<IpFactLink> PriorityClaimLinks { get; set; } = [];

        internal IpFactReferences References { get; set; } = new([], [], [], [], []);

        internal IReadOnlyDictionary<Guid, IpFactFilingType> FilingTypes { get; set; } = new Dictionary<Guid, IpFactFilingType>();

        internal IReadOnlyList<Guid> DateParentIds { get; set; } = [];

        internal IpFactFilingDateParents DateParents { get; set; } = IpFactFilingDateParents.None;

        internal IpFactFamily? Family { get; set; }

        internal IReadOnlyList<IpOwnership.OwnershipRow> Ownership { get; set; } = [];

        internal IReadOnlyList<IpFactRenewal> Renewals { get; set; } = [];

        /// <summary>Adds a chain that is ordinary to what is cleared; false for a right that has none.</summary>
        internal bool Clear(Chain? chain)
        {
            if (chain is null)
                return false;
            _clearedRights.UnionWith(chain.Rights);
            _clearedFamilies.UnionWith(chain.Families);
            return true;
        }

        /// <summary>Whether a fact row may name this right: none, or one that was cleared.</summary>
        internal bool Covers(Guid? right) => right is not { } id || _clearedRights.Contains(id);

        /// <summary>Whether a fact row may name this family: none, or one that was cleared.</summary>
        internal bool CoversFamily(Guid? family) => family is not { } id || _clearedFamilies.Contains(id);

        /// <summary>Whether a link is one of the right's document: from the right or its parent, or into the right.</summary>
        internal bool HasLink(Guid? from, Guid? to) => (from is { } id && Owners.Contains(id)) || to == Id;

        /// <summary>Takes its rights, links and children from the rows of the page. Every id is asked about before the row it names is used.</summary>
        internal Fate Take(IReadOnlyDictionary<Guid, IpFactRight> rights, IReadOnlyList<IpFactLink> links, IReadOnlyList<Guid> children)
        {
            // The row of a right that was cleared and names only what was cleared.
            Fate Find(Guid id, out IpFactRight right)
            {
                var read = rights.TryGetValue(id, out right!);
                return !Covers(id) ? Fate.LeftOut
                    : !read ? Fate.NotRead
                    : Covers(right.ParentId) && CoversFamily(right.FamilyId) ? Fate.In
                    : Fate.LeftOut;
            }

            if (Find(Id, out var fact) is not Fate.In and var self)
                return self;
            if (fact.ParentId != ParentId || fact.FamilyId != FamilyId)
                return Fate.NotRead;
            Rights[Id] = fact;

            var next = fact.ParentId;
            for (var read = 0; IpFactAssembly.NextAncestor(Rights, next, read) is { } above; read++)
            {
                if (Find(above, out var ancestor) is not Fate.In and var fate)
                    return fate;
                Rights[above] = ancestor;
                next = ancestor.ParentId;
            }

            var found = new List<IpFactRight>();
            foreach (var id in children)
            {
                if (Find(id, out var child) is not Fate.In and var fate)
                    return fate;
                if (child.ParentId == Id)
                    found.Add(child);
            }

            Children = found;
            Links = links.Where(l => HasLink(l.FromRightId, l.ToRightId)).ToList();
            if (!Links.All(l => Covers(l.FromRightId) && Covers(l.ToRightId)))
                return Fate.LeftOut;
            foreach (var id in IpFactAssembly.OtherEnds(Links, Rights))
            {
                if (Find(id, out var end) is not Fate.In and var fate)
                    return fate;
                Rights[id] = end;
            }

            return Fate.In;
        }

        /// <summary>Every right the document says something of, and the ends of the links that only <c>priorityClaim</c> is made from.</summary>
        internal IReadOnlySet<Guid> RightsInDocument() =>
            Rights.Keys.Concat(Children.Select(c => c.Id)).Concat(DateParentIds).Concat(PriorityClaimLinks.Select(l => l.ToRightId).OfType<Guid>())
                .Concat(Family?.FirstFilingRightId is { } first ? [first] : []).ToHashSet();
    }

    // ── Who is ordinary ─────────────────────────────────────────────────────────────────────────

    /// <summary>A right that is ordinary with everything above it.</summary>
    /// <param name="ParentId">Its parent right.</param>
    /// <param name="FamilyId">Its family.</param>
    /// <param name="Rights">The right and every right above it.</param>
    /// <param name="Families">Every family one of them is filed under.</param>
    private sealed record Chain(Guid? ParentId, Guid? FamilyId, IReadOnlySet<Guid> Rights, IReadOnlySet<Guid> Families);

    /// <summary>The answers of <see cref="OrdinaryIpRightChain"/> about rights, each read and judged once, with restriction columns only.</summary>
    private sealed class Chains(IGenericEntityService entities, Guid? secureOwnerTeam)
    {
        private readonly Dictionary<Guid, Chain?> _judged = [];
        private readonly HashSet<Guid> _missing = [];

        /// <summary>The right's chain when it is ordinary; null when it is not, cannot be told or has no row. One that was not judged throws.</summary>
        internal Chain? Find(Guid id) => _judged[id];

        /// <summary>Whether the right was asked for and has no row.</summary>
        internal bool IsMissing(Guid id) => _missing.Contains(id);

        /// <summary>Reads and judges those of <paramref name="ids"/> that are not judged yet.</summary>
        internal async Task JudgeAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
        {
            var open = ids.Where(id => !_judged.ContainsKey(id)).Distinct().ToList();
            var rows = await WholeRead.ByIdsAsync(entities, RightTable, IpFactRows.RightIdColumn, OrdinaryIpRightChain.Columns, open, ct).ConfigureAwait(false);
            var candidates = rows.Values.Where(OrdinaryIpRightChain.IsFlaggedOrdinaryWithOwner).ToList();
            var parents = await IpRightParents.ReadAsync(entities, candidates, ct).ConfigureAwait(false);
            foreach (var id in open)
            {
                _judged[id] = null;
                if (!rows.ContainsKey(id))
                    _missing.Add(id);
            }

            foreach (var right in candidates.Where(right => OrdinaryIpRightChain.Of(right, parents)?.IsOrdinary(secureOwnerTeam) == true))
                Keep(right, parents);
        }

        /// <summary>Keeps an ordinary right, and every right above it with the rest of its chain: what is above a right is judged with it.</summary>
        private void Keep(Entity right, IpRightParents parents)
        {
            var rows = new List<Entity>();
            for (var walk = parents.From(right); ;)
            {
                rows.Add(walk.Current);
                if (walk.Up() != true)
                    break;
            }

            var rights = new HashSet<Guid>();
            var families = new HashSet<Guid>();
            foreach (var row in Enumerable.Reverse(rows))
            {
                rights.Add(row.Id);
                families.UnionWith(IpRightParents.FilingLookups.Where(l => l.Target != RightTable).Select(l => IdOf(row, l.Column)).OfType<Guid>());
                _judged[row.Id] = new Chain(IdOf(row, ParentColumn), IdOf(row, FamilyColumn), rights.ToHashSet(), families.ToHashSet());
            }
        }
    }
}
