using System.Security.Claims;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Evaluation.Cycles;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 061 (FR-21, FR-23; uac-r2 conditions §1, §3c and §4 in
/// <c>notes/engine-identity-uac-r2-conditions-2026-12.md</c>): the ONE adapter that reads an IP right's facts. It implements the rules
/// engine's port <see cref="IIpFactSource"/> unchanged, and <c>GET /api/ip/rights/{id}/facts</c> serves the same document from the same
/// code (<see cref="ReadAfterAccessCheckAsync"/>); there is no second adapter.
/// </summary>
/// <remarks>
/// <para><b>Who reads.</b> The rows are always read as the APPLICATION (<see cref="IGenericEntityService"/>; no OBO to Dataverse, ADR-028).
/// A <see cref="FactCallerKind.User"/> caller is checked FIRST: the caller's Dataverse systemuser is resolved from the token's object id, and
/// the right is read only when that person holds Read on it (<see cref="CallerRecordAccessProbe.GetPrincipalRightsAppOnlyOrUnknownAsync"/>,
/// the named-principal question; no answer is no access, fail closed), and only when that person is an enabled person who is not flagged
/// external (IP rights are never externally visible; the rule <see cref="IpWizardCallerGate"/> applies). A
/// <see cref="FactCallerKind.BackgroundSystem"/> caller reads the walled rights too, by design (uac-r2 §4), and is the ONLY caller the rules
/// engine's writes may use: the caller-scoped reads (<see cref="ReadAfterAccessCheckAsync"/>, <see cref="ReadManyAsync"/>, a
/// <see cref="FactCallerKind.User"/> read) are never a source for an engine write (uac-r2 ruling 2b; pinned by <c>IpFactCallerScopeGuardTests</c>).
/// The user check is also relied on by the rules timeline's <c>IFamilyMemberSource</c> adapter when it lands (branch
/// <c>work/spaarke-rules-engine-r1-t420</c>): its right-level uniform 404 and its member list (only rights the caller may read, each asked with
/// this per-right rule, so its 30-member cap counts nothing hidden) depend on it. See task-061-notes.md.</para>
/// <para><b>Never a nulled document.</b> A right the caller cannot read answers <see cref="IpFactReadResult.Forbidden"/> (a user caller; a
/// missing right and a walled one are the same answer, so nothing shows whether the right exists) or
/// <see cref="IpFactReadResult.NotFound"/> (a background caller, or a right that vanished after the caller was checked); never a document
/// with facts removed. EVERY related right the document would show (an ancestor on the parent chain, a child or designation, the other end of
/// a link), in the right's own family or another, is held to its own Read check for a user caller, asked once per right (a right can have its
/// inherited share removed per child, so reading the subject and its family says nothing about a sibling). What the caller cannot read is
/// ABSENT, exactly as if the row did not exist (uac-r2 §3c, ruling 2a): the chain ends before it, a child or link is not listed, and every
/// derived value (<c>dates.earliestPriority</c>, <c>parentChain</c>, <c>renewalInstruction.source</c>) is computed from what is left. Nothing
/// in the document, a flag, count, note or list, says that such a right exists. The renewal facts have a rule of their own (below).</para>
/// <para><b>Parents read only for a filing date (contract 1.12.0).</b> A filing date that comes from the parent is judged by the parent, which the document may not show
/// (<see cref="FilingDateParentsAsync"/>). A person is asked about each first, and one they cannot read is not read: their answer is the one for a right without
/// a parent. These parents, and the filing types only they name, are in no list, link or release of the document. A fault of the read fails the whole read.</para>
/// <para><b>Priority claim (contract 1.14.0).</b> One right answers it (<see cref="IpFactAssembly.PriorityClaimRight"/>), chosen among the rights that were read for this reader. When
/// that is neither the right itself nor its parent, its claimed priority links are read in a query of their own (<see cref="PriorityClaimLinksAsync"/>): they serve this fact only. Read
/// as a person, the answer uses only rights and links that person may read.</para>
/// <para><b>An unanswered access question</b> (no answer, as against "no") on the subject, its family or any related right refuses the
/// whole read: <see cref="IpFactReadResult.Forbidden"/> for a single read, and the whole batch FAILS (<see cref="IpFactAccessUnansweredException"/>)
/// for <see cref="ReadManyAsync"/>. A document that silently lacks a neighbour would read as "no parent / no link".</para>
/// <para><b>Batch.</b> <see cref="ReadManyAsync"/> checks access per right and OMITS a right the caller definitely cannot read, with no count,
/// total or placeholder: an outsider's answer equals an insider's minus the walled rights (§3c).</para>
/// <para><b>Links pending.</b> The right's <c>sprk_filingbatchid</c> is the wizard run id; a run row that has not Completed means the run's
/// links are not all written, and the document says so (<see cref="IpFactReadModel"/>). No run row (a right made outside a wizard, or an
/// engine run id this table does not hold) and a Completed run are not pending.</para>
/// <para><b>Reinstatement.</b> The lasting reinstatement of the right and of its parent (<see cref="IpReinstatementReader"/>, the reader W3 uses) is read with
/// their renewal rows and decides which rows no longer count as open. One that cannot be read or checked now fails the whole read, as the renewal rows and
/// their creators do: it is thrown, so the engine's job retries, and it is never an answer about the right. A batch
/// looks each identity the check needs up once.</para>
/// <para><b>Renewal facts follow the caller's rights on the renewal rows.</b> The renewal facts of the right, and those of its parent, are given to a person
/// only with Read on all they are judged from: the table (asked first, whether or not there are rows), every row, every field-secured column that is used and
/// every reinstatement record (asked before the record is checked). One "no" and the history is one that cannot be read
/// (<see cref="IpRenewalHistory.Withheld{T}"/>), whole; no answer is handled as for any other question, and within one question it wins over a "no". The table and the columns are
/// asked once for a read or a batch (<see cref="IpRenewalReadRights"/>), the records of one read at most
/// <see cref="CallerRecordAccessProbe.MaxConcurrentRecordLookups"/> at once. <c>dates.nextRenewal</c> of the document's right goes with the right's own renewal facts, not
/// with its parent's: a person has it only when that history can be read and they may read the column. A background run is not asked.</para>
/// <para><b>Logs</b> carry ids, counts and codes only (NFR-04, ADR-015); never a number, a title or a name.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <see cref="Sprk.Bff.Api.Services.Rules.Evaluation.UnavailableIpFactSource"/> is the engine's placeholder for
/// this very port (replaced by DI order, not edited); <see cref="CallerRecordAccessProbe"/> (the access question), <see cref="IpWizardRunWriter"/>
/// (the run row read) and <see cref="IGenericEntityService"/> (the reads) are reused. (2) Extension: none of them reads an IP right's facts;
/// the placeholder is an explicit "not wired". (3) Cost of doing nothing: the engine's IP fact resolver has no source and refuses to run
/// outside Development and Testing.</para>
/// </remarks>
internal sealed class IpFactSource : IIpFactSource
{
    internal const string RightEntitySet = "sprk_iprights";
    internal const string FamilyEntitySet = "sprk_ipfamilies";

    /// <summary>The log's code for a person's read of a right that names no family.</summary>
    internal const string NoFamilyNamedCode = "ip_facts.no_family_named";

    private const string RightTable = IpFamilyInvariant.RightTable;
    private const string RightIdColumn = IpFactRows.RightIdColumn;
    private const string FamilyTable = IpFamilyInvariant.FamilyTable;
    private const int InChunk = 200;

    /// <summary>The renewal columns read: the shared ones the history is judged by (<see cref="IpRenewalHistorySource.Columns"/>), and the paid date.</summary>
    internal static readonly IReadOnlyList<string> RenewalColumns = IpFactRows.RenewalColumns;

    private readonly IGenericEntityService _entities;
    private readonly CallerRecordAccessProbe _probe;
    private readonly IpWizardRunWriter _runs;
    private readonly IpReinstatementReader _reinstatements;
    private readonly ILogger<IpFactSource> _logger;

    public IpFactSource(
        IGenericEntityService entities, CallerRecordAccessProbe probe, IpWizardRunWriter runs, IpReinstatementReader reinstatements,
        ILogger<IpFactSource> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _reinstatements = reinstatements ?? throw new ArgumentNullException(nameof(reinstatements));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<IpFactReadResult> ReadAsync(Guid rightId, Instant asOf, FactCaller caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (rightId == Guid.Empty)
            return IpFactReadResult.NotFound;

        // Only the background run reads walled rights; every other kind (a future one included) takes the user path, fail closed.
        if (caller.Kind == FactCallerKind.BackgroundSystem)
            return await ReadCoreAsync(rightId, asOf, reader: null, _reinstatements.NewIdentities(), cancellationToken).ConfigureAwait(false);

        // A user is checked BEFORE anything of the right is read. No person, or no answer, is no access.
        try
        {
            if (await ResolveSystemUserAsync(caller.User, cancellationToken).ConfigureAwait(false) is not { } person
                || !await MayReadAsync(person, RightEntitySet, rightId, cancellationToken).ConfigureAwait(false))
            {
                return IpFactReadResult.Forbidden;
            }

            return await ReadCoreAsync(rightId, asOf, RightsOf(person), _reinstatements.NewIdentities(), cancellationToken).ConfigureAwait(false);
        }
        catch (IpFactAccessUnansweredException)
        {
            return IpFactReadResult.Forbidden; // no answer is no access: one right, one answer, fail closed
        }
    }

    /// <summary>
    /// The batch read (docket build, impact preview): the documents of the rights the caller may read, in the order asked. A right the caller
    /// definitely cannot read, and an unknown right, are OMITTED, indistinguishably, and nothing counts them (uac-r2 §1 and §3c). A background
    /// caller reads every right. A question the platform did not ANSWER (about a listed right, its family or any related right) is not "no": it
    /// throws <see cref="IpFactAccessUnansweredException"/> and the WHOLE batch fails, so a right is never silently dropped for a fault. A user
    /// batch has no caller yet (the docket build and impact preview wire one with uac-r2's sign-off; <c>IpFactCallerScopeGuardTests</c> pins it).
    /// </summary>
    public async Task<IReadOnlyList<IpFactBatchItem>> ReadManyAsync(
        IReadOnlyCollection<Guid> rightIds, Instant asOf, FactCaller caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rightIds);
        ArgumentNullException.ThrowIfNull(caller);
        Guid? person = null;
        if (caller.Kind != FactCallerKind.BackgroundSystem)
        {
            person = await ResolveSystemUserAsync(caller.User, cancellationToken).ConfigureAwait(false);
            if (person is null)
                return [];
        }

        var identities = _reinstatements.NewIdentities();
        var reader = person is { } known ? RightsOf(known) : null;
        var documents = new List<IpFactBatchItem>();
        foreach (var id in rightIds.Where(i => i != Guid.Empty).Distinct())
        {
            if (person is { } p && !await MayReadAsync(p, RightEntitySet, id, cancellationToken).ConfigureAwait(false))
                continue;
            var result = await ReadCoreAsync(id, asOf, reader, identities, cancellationToken).ConfigureAwait(false);
            if (result.Status == IpFactReadStatus.Found)
                documents.Add(new IpFactBatchItem(id, result.Document!.Value));
        }

        return documents;
    }

    /// <summary>
    /// The document for the HTTP route, AFTER the route's access filter asked the caller's Read on the right. The filter's answer is REQUIRED,
    /// not assumed: it is read from the request (<see cref="RecordRouteAccessAuthorizationFilter.TryGetAuthorizedRights"/>), and a request on
    /// which no decision for THIS right was published, or one that did not include Read, is <see cref="IpFactReadResult.Forbidden"/>, so the
    /// method cannot be reached around the filter. The caller's systemuser is still resolved (an enabled, internal person): it holds the
    /// related-right checks. No resolvable person is Forbidden, fail closed.
    /// </summary>
    internal async Task<IpFactReadResult> ReadAfterAccessCheckAsync(Guid rightId, Instant asOf, HttpContext httpContext, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (rightId == Guid.Empty)
            return IpFactReadResult.NotFound;
        if (!RecordRouteAccessAuthorizationFilter.TryGetAuthorizedRights(httpContext, RightEntitySet, rightId, out var rights)
            || !rights.HasFlag(AccessRights.Read))
        {
            _logger.LogWarning("IP facts refused | RightId: {RightId} | Reason: no route access decision for this right", rightId);
            return IpFactReadResult.Forbidden;
        }

        try
        {
            if (await ResolveSystemUserAsync(httpContext.User, ct).ConfigureAwait(false) is not { } person)
                return IpFactReadResult.Forbidden;
            return await ReadCoreAsync(rightId, asOf, RightsOf(person), _reinstatements.NewIdentities(), ct).ConfigureAwait(false);
        }
        catch (IpFactAccessUnansweredException)
        {
            return IpFactReadResult.Forbidden;
        }
    }

    // ── Access ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The caller's Dataverse systemuser id, from the token's object id (an enabled user only); null when there is none, and null for a user
    /// flagged external: IP rights are never externally visible, the same rule <see cref="IpWizardCallerGate"/> applies
    /// (<see cref="InternalShareEndpoints.IsBarredOnRestricted"/> with the Restricted rule on; only a stored <c>true</c> is external, a blank
    /// flag is not). The flag is read and refused here, in code, so no role configuration is needed to keep an external user out. Deliberately
    /// the uncached query, not <c>ISystemUserIdentityResolver</c> (10-minute cache): this answer decides access, so a disabled user or a changed
    /// object id must not outlive its change by a cache window (see task-061-notes.md, K1-2, for why the shared resolver does not fit yet).
    /// </summary>
    private async Task<Guid?> ResolveSystemUserAsync(ClaimsPrincipal? user, CancellationToken ct)
    {
        if (CallerResolution.ResolveObjectIdGuid(user) is not { } oid || oid == Guid.Empty)
            return null;
        var query = new QueryExpression("systemuser") { ColumnSet = new ColumnSet("systemuserid", "sprk_isexternal"), TopCount = 2 };
        query.Criteria.AddCondition("azureactivedirectoryobjectid", ConditionOperator.Equal, oid);
        query.Criteria.AddCondition("isdisabled", ConditionOperator.Equal, false);
        var rows = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities;
        if (rows is not { Count: 1 })
            return null;
        return InternalShareEndpoints.IsBarredOnRestricted(rows[0].GetAttributeValue<bool?>("sprk_isexternal"), rootIsRestricted: true) ? null : rows[0].Id;
    }

    /// <summary>
    /// Whether the named person holds Read on a record. A definite "no" is <c>false</c>; NO ANSWER (null) is not "no" and throws
    /// <see cref="IpFactAccessUnansweredException"/>, so a single read refuses whole (its callers catch it) and a batch fails whole.
    /// </summary>
    private async Task<bool> MayReadAsync(Guid systemUserId, string entitySet, Guid recordId, CancellationToken ct) =>
        await _probe.GetPrincipalRightsAppOnlyOrUnknownAsync(systemUserId, entitySet, recordId, ct).ConfigureAwait(false) is { } answered
            ? answered.HasFlag(AccessRights.Read)
            : throw new IpFactAccessUnansweredException(entitySet, recordId);

    /// <summary>A person, and the questions about them that are the same for every right of one read or batch.</summary>
    /// <param name="Renewals">Their rights on the renewal rows.</param>
    /// <param name="NextRenewalDate">Whether they may read the right's next renewal date.</param>
    private sealed record PersonRights(IpRenewalReadRights Renewals, OneAnswer NextRenewalDate)
    {
        /// <summary>The person's <c>systemuserid</c>.</summary>
        internal Guid Id => Renewals.Person;
    }

    /// <summary>A question that is asked when it is needed, and once: its answer is kept, "no answer" included, which throws every time as in
    /// <see cref="MayReadAsync"/>. What the question itself throws (the caller's cancellation) is not kept. For one read or batch, never at the same time.</summary>
    /// <param name="entitySet">What the question is about, for the exception.</param>
    /// <param name="ask">Null is no answer.</param>
    internal sealed class OneAnswer(string entitySet, Func<CancellationToken, Task<bool?>> ask)
    {
        private bool _asked;
        private bool? _answer;

        internal async Task<bool> GetAsync(CancellationToken ct)
        {
            if (!_asked)
            {
                _answer = await ask(ct).ConfigureAwait(false);
                _asked = true;
            }

            return _answer ?? throw new IpFactAccessUnansweredException(entitySet, Guid.Empty);
        }
    }

    private PersonRights RightsOf(Guid person)
    {
        var renewals = new IpRenewalReadRights(person, _probe, _entities, RenewalColumns, _logger, "IP facts");
        return new PersonRights(renewals, renewals.ColumnsOf(RightEntitySet, RightTable, [IpRenewalPeriodWriter.NextRenewalDateColumn]));
    }

    // ── The read ────────────────────────────────────────────────────────────────────────────────

    private async Task<IpFactReadResult> ReadCoreAsync(
        Guid rightId, Instant asOf, PersonRights? reader, ApplicationRecordIdentities identities, CancellationToken ct)
    {
        var userSystemUserId = reader?.Id;
        var subjectRow = (await ByIdsAsync(RightTable, RightIdColumn, IpFactRows.RightColumns, [rightId], ct).ConfigureAwait(false)).FirstOrDefault();
        if (subjectRow is null)
            return IpFactReadResult.NotFound;
        var subject = IpFactRows.RightOf(subjectRow);

        // A person's read needs the right's family: without one the question has no answer, as in MayReadAsync.
        // It lasts until the row is put right, so it has its own code in the log.
        if (reader is not null && subject.FamilyId is null)
        {
            _logger.LogWarning("IP facts refused | RightId: {RightId} | Code: {Code}", rightId, NoFamilyNamedCode);
            throw new IpFactAccessUnansweredException(FamilyEntitySet, Guid.Empty);
        }

        // A user sees a related right (an ancestor, a child or designation, the other end of a link), in this family or another, only when
        // the person may read THAT right: reading the subject and its family says nothing about a sibling whose inherited share was removed.
        // One answer per right (the verdicts), the subject's own already established by the caller path. A background run shows everything.
        // The question is asked by id, BEFORE the row is read: a row the person may not read is not requested, so nothing about it can fail
        // or change their document.
        var verdicts = new Dictionary<Guid, bool> { [subject.Id] = true };
        async Task<bool> MayShowIdAsync(Guid otherId)
        {
            if (userSystemUserId is not { } person)
                return true;
            if (!verdicts.TryGetValue(otherId, out var allowed))
            {
                allowed = await MayReadAsync(person, RightEntitySet, otherId, ct).ConfigureAwait(false);
                verdicts[otherId] = allowed;
            }

            return allowed;
        }

        // The rows of the rights this reader may read, in the order asked.
        async Task<List<Entity>> ReadableRowsAsync(IEnumerable<Guid> ids)
        {
            var readable = new List<Guid>();
            foreach (var id in ids)
            {
                if (await MayShowIdAsync(id).ConfigureAwait(false))
                    readable.Add(id);
            }

            var rows = (await ByIdsAsync(RightTable, RightIdColumn, IpFactRows.RightColumns, readable, ct).ConfigureAwait(false)).ToDictionary(e => e.Id);
            return readable.Where(rows.ContainsKey).Select(id => rows[id]).ToList();
        }

        // A user must also be able to read the family (uac-r2 §1: every right and family the operation reads). One answer, fail closed.
        if (reader is not null && subject.FamilyId is { } familyOfSubject
            && !await MayReadAsync(reader.Id, FamilyEntitySet, familyOfSubject, ct).ConfigureAwait(false))
        {
            return IpFactReadResult.Forbidden;
        }

        // The procedural ancestors, nearest first (the chain ends at a cycle or at the depth bound).
        var rights = new Dictionary<Guid, IpFactRight> { [subject.Id] = subject };
        IpFactRight? parent = null;
        var nextParent = subject.ParentId;
        for (var read = 0; IpFactAssembly.NextAncestor(rights, nextParent, read) is { } pid; read++)
        {
            if (!await MayShowIdAsync(pid).ConfigureAwait(false))
                break; // the chain ends where the person cannot read: nothing of it, and nothing above it, is shown
            var row = (await ByIdsAsync(RightTable, RightIdColumn, IpFactRows.RightColumns, [pid], ct).ConfigureAwait(false)).FirstOrDefault();
            if (row is null)
                break;
            var ancestor = IpFactRows.RightOf(row);
            rights[ancestor.Id] = ancestor;
            parent ??= ancestor;
            nextParent = ancestor.ParentId;
        }

        // Children (the designations of an international registration). For a person the query gives the ids only; the rows they may read come after.
        var childRows = await WhereAsync(RightTable, userSystemUserId is null ? IpFactRows.RightColumns : [RightIdColumn],
            q => q.Criteria.AddCondition("sprk_parentrightid", ConditionOperator.Equal, rightId), ct).ConfigureAwait(false);
        if (userSystemUserId is not null)
            childRows = await ReadableRowsAsync(childRows.Select(c => c.Id)).ConfigureAwait(false);
        var children = childRows.Select(IpFactRows.RightOf).ToList();

        // Links: from the subject or its parent (the parent's own priority claims), and into the subject.
        var owners = IpFactAssembly.Owners(subject, parent);
        var linkRows = await WhereAsync(IpFactRows.LinkTable, IpFactRows.LinkColumns,
            q =>
            {
                var either = new FilterExpression(LogicalOperator.Or);
                either.AddCondition("sprk_fromrightid", ConditionOperator.In, owners.Cast<object>().ToArray());
                either.AddCondition("sprk_torightid", ConditionOperator.Equal, rightId);
                q.Criteria.AddFilter(either);
            }, ct).ConfigureAwait(false);
        var links = linkRows.Select(IpFactRows.LinkOf).ToList();

        // The other ends of the links: those this reader may read.
        foreach (var row in await ReadableRowsAsync(IpFactAssembly.OtherEnds(links, rights)).ConfigureAwait(false))
            rights[row.Id] = IpFactRows.RightOf(row);

        // A user sees a link only when the right at its other end was read for them (each end asked once, whatever its family).
        if (userSystemUserId is not null)
            links = links.Where(l => IsVisible(subject, l, rights)).ToList();

        // Reference rows.
        var references = IpFactAssembly.ReferencesOf(rights.Values, children, links);
        var filingTypes = await FilingTypesAsync(references.FilingTypes, ct).ConfigureAwait(false);
        var filingDateParents = await FilingDateParentsAsync(rights, filingTypes, MayShowIdAsync, ct).ConfigureAwait(false);
        var offices = (await ByIdsAsync(IpFactRows.OfficeTable, IpFactRows.OfficeIdColumn, IpFactRows.OfficeColumns, references.Offices, ct).ConfigureAwait(false))
            .Select(IpFactRows.OfficeOf).ToDictionary(r => r.Id);
        var stages = (await ByIdsAsync(IpFactRows.StageTable, IpFactRows.StageIdColumn, IpFactRows.StageColumns, references.Stages, ct).ConfigureAwait(false))
            .Select(IpFactRows.StageOf).ToDictionary(r => r.Id);
        var closedReasons = (await ByIdsAsync(IpFactRows.ClosedReasonTable, IpFactRows.ClosedReasonIdColumn, IpFactRows.ClosedReasonColumns,
            references.ClosedReasons, ct).ConfigureAwait(false))
            .Select(IpFactRows.ClosedReasonOf).ToDictionary(r => r.Id);
        var linkTypes = (await ByIdsAsync(IpFactRows.LinkTypeTable, IpFactRows.LinkTypeIdColumn, IpFactRows.LinkTypeColumns, references.LinkTypes, ct).ConfigureAwait(false))
            .Select(IpFactRows.LinkTypeOf).ToDictionary(r => r.Id);

        // The right that answers whether priority is claimed. The links of the subject and of its parent are read already.
        var answering = IpFactAssembly.PriorityClaimRight(subject, rights, filingTypes);
        var priorityClaimLinks = answering is { } answeringId && !owners.Contains(answeringId)
            ? await PriorityClaimLinksAsync(answeringId, MayShowIdAsync, ct).ConfigureAwait(false)
            : [];

        // The family, the type-specific rows, the renewal rows and the party rows.
        var families = subject.FamilyId is { } familyId
            ? new[] { await ReadFamilyAsync(familyId, ct).ConfigureAwait(false) }
                .Select(IpFactRows.FamilyOf).ToDictionary(r => r.Id)
            : new Dictionary<Guid, IpFactFamily>();

        var classes = (await WhereAsync(IpFactRows.ClassTable, IpFactRows.ClassColumns,
            q => q.Criteria.AddCondition("sprk_rightid", ConditionOperator.Equal, rightId), ct).ConfigureAwait(false))
            .Select(IpFactRows.ClassOf).ToList();
        var designItems = (await WhereAsync(IpFactRows.DesignItemTable, IpFactRows.DesignItemColumns,
            q => q.Criteria.AddCondition("sprk_rightid", ConditionOperator.Equal, rightId), ct).ConfigureAwait(false))
            .Select(IpFactRows.DesignItemOf).ToList();

        // The rights of the owners whose history is judged. For a person: those with Read on all of it (class remarks), the table asked before a row is read.
        var judged = reader is not null && !await reader.Renewals.Table.GetAsync(ct).ConfigureAwait(false) ? [] : owners;

        // The judgement W3 enforces (IpRenewalHistory), over the same rows and columns. An unknown application identity or creator fails the
        // read: it is no answer about the history.
        var applicationIdentity = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var renewals = (judged.Count == 0 ? [] : await IpRenewalHistorySource.ReadRowsAsync(_entities, judged, RenewalColumns, ct).ConfigureAwait(false))
            .Select(IpFactRows.RenewalOf)
            .ToList();
        if (reader is not null)
        {
            // Then every row and every column. The rows of a history that is not judged go no further: nothing of them can fail or change the document.
            var rowsOf = judged.ToDictionary(r => r, r => (IReadOnlyList<Guid>)IpRenewalHistory.RowsOf(renewals, r).Select(row => row.Id).ToList());
            judged = await reader.Renewals.WithReadOnAllAsync(IpRenewalReadRights.EntitySet, judged, rowsOf, ct).ConfigureAwait(false);
            if (judged.Count > 0 && !await reader.Renewals.Columns.GetAsync(ct).ConfigureAwait(false))
                judged = [];
            var kept = judged.SelectMany(r => rowsOf[r]).ToHashSet();
            renewals = renewals.Where(row => kept.Contains(row.Id)).ToList();
        }

        var creators = await IpRenewalHistorySource.CreatorKindsAsync(_entities, renewals, applicationIdentity, _logger, ct).ConfigureAwait(false);
        // The lasting reinstatement decides which rows no longer count as open. Not read now fails the read, as above; the cause says that it is this
        // read that failed, because the engine then tries again whichever way its renewal switch stands. For a person, Read on each record is asked before it
        // is checked, and the records of a right with one they may not read are not checked.
        var reinstatements = judged.Count == 0
            ? new Dictionary<Guid, IpLastingReinstatement>()
            : await _reinstatements.ReadAsync(judged, identities, reader is null
                ? IpReinstatementReader.EveryRecord
                : async recordsOf => await reader.Renewals.WithReadOnAllAsync(SignalReadService.DecisionRecordEntitySet, judged, recordsOf, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        foreach (var (owner, reinstatement) in reinstatements)
            IpReinstatementReader.LogNotUsed(_logger, owner, reinstatement);
        if (reinstatements.Values.Any(r => r is IpLastingReinstatement.Unavailable))
            throw new InvalidOperationException("A right's reinstatement could not be read; the renewal history cannot be judged.", new IpReinstatementUnreadException());

        // A right without an answer here has a history the person may not read in full.
        var histories = IpFactAssembly.JudgeHistories(owners, renewals, applicationIdentity, creators, reinstatements);
        foreach (var (owner, history) in histories)
        {
            if (history is IpRenewalJudgedHistory<IpFactRenewal>.Unreadable unreadable)
                IpRenewalHistorySource.LogUnreadable(_logger, owner, unreadable);
            IpRenewalHistorySource.LogPersonRowsWithApplication(_logger, owner, history);
        }

        var nextRenewalUnavailable = reader is not null
            && (histories[subject.Id] is not IpRenewalJudgedHistory<IpFactRenewal>.Readable || !await reader.NextRenewalDate.GetAsync(ct).ConfigureAwait(false));

        var ownershipRows = await WhereAsync(IpFactRows.OwnershipTable, IpFactRows.OwnershipColumns, q =>
        {
            var either = new FilterExpression(LogicalOperator.Or);
            either.AddCondition("sprk_rightid", ConditionOperator.Equal, rightId);
            if (subject.FamilyId is { } fid)
                either.AddCondition("sprk_familyid", ConditionOperator.Equal, fid);
            q.Criteria.AddFilter(either);
        }, ct).ConfigureAwait(false);
        var ownership = ownershipRows.Select(IpFactRows.OwnershipOf).ToList();

        var linksPending = await LinksPendingAsync(subject, ct).ConfigureAwait(false);
        var priorityClaimLinksPending =
            IpFactAssembly.PriorityClaimRunRight(subject, answering, rights, links, linkTypes, priorityClaimLinks) is { } ofRun
            && await LinksPendingAsync(ofRun, ct).ConfigureAwait(false);

        var world = IpFactAssembly.World(
            subject,
            readAsApplication: userSystemUserId is null,
            rights, children, filingDateParents, families, filingTypes, offices, stages, closedReasons, linkTypes, links, classes, designItems, histories,
            nextRenewalUnavailable,
            reinstatements, ownership, linksPending, priorityClaimLinks, priorityClaimLinksPending);

        _logger.LogInformation(
            "IP facts read | RightId: {RightId} | Caller: {CallerKind} | Links: {Links} | Classes: {Classes} | DesignItems: {DesignItems} | LinksPending: {LinksPending}",
            rightId, userSystemUserId is null ? "background" : "user", links.Count, classes.Count, designItems.Count, linksPending);
        LogUnknownInstruction(rightId, IpFactReadModel.InstructionLevelsOf(world));
        LogUnknownScope(rightId, IpFactReadModel.RenewalScopeOf(world));
        return IpFactReadResult.Found(IpFactReadModel.ToElement(IpFactReadModel.Build(world, asOf)));
    }

    /// <summary>One warning for a document that gives a provider scope this code does not know; ids and codes only.</summary>
    private void LogUnknownScope(Guid rightId, (string Code, string Source) scope)
    {
        if (scope.Code == IpFactCodes.RenewalScopeUnknownCode)
            _logger.LogWarning("IP facts: renewal scope | RightId: {RightId} | Code: {Code} | Source: {Source}", rightId, scope.Code, scope.Source);
    }

    /// <summary>One warning for a document that gives an instruction this code does not know, naming every level that holds one, and
    /// one for a level that ends the look-up without being stated in the document (<c>endedBy</c>, contract 1.13.0); ids and codes only.</summary>
    private void LogUnknownInstruction(Guid rightId, IReadOnlyList<IpInstructionLevel> levels)
    {
        if (IpFactCodes.InstructionEnd(levels) is { } end && InstructionWalk.RelatedLevelThatEnds(end.Source, end.FromPeriod) is null)
        {
            _logger.LogWarning("IP facts: renewal instruction | RightId: {RightId} | Code: {Code} | Source: {Source}",
                rightId, IpFactCodes.InstructionEndedCode, end.Source);
        }

        var sources = new List<string>();
        for (var level = IpFactCodes.InstructionChain(levels); level is not null; level = level.BelowFromPeriod)
        {
            if (level.Code == IpFactCodes.InstructionUnknownCode)
                sources.Add(level.Source);
        }

        if (sources.Count > 0)
            _logger.LogWarning("IP facts: renewal instruction | RightId: {RightId} | Code: {Code} | Source: {Source}",
                rightId, IpFactCodes.InstructionUnknownCode, string.Join(',', sources));
    }

    /// <summary>
    /// Whether the wizard run that created <paramref name="right"/> has not completed its links: the right's filing batch id is the run id (a "D" GUID), and
    /// a run row whose status is not Completed (Started, Completing or Failed) is pending. No run row, or an id that is not a GUID, is not,
    /// and neither is a run row of ANOTHER family: a batch id that names a foreign run says nothing about this right, and its status is never
    /// answered (uac-r2 K2-5). Reads the run's status only, after the access checks (the pin in <c>IpWizardRunBindingGuardTests</c>).
    /// </summary>
    private async Task<bool> LinksPendingAsync(IpFactRight right, CancellationToken ct)
    {
        if (IpFactAssembly.WizardRunIdOf(right) is not { } runId)
            return false;
        var run = await _runs.FindAsync(runId, ct).ConfigureAwait(false);
        return run is not null && IpFactAssembly.LinksPending(right, run.FamilyId, run.Status == IpWizardRunStatus.Completed);
    }

    /// <summary>
    /// Whether a user may see a link: only when the right at its other end (in the subject's family or another) is among
    /// <paramref name="rights"/>, which hold what the person may read and was found; an outside-target link (no right at the other end) is kept.
    /// </summary>
    private static bool IsVisible(IpFactRight subject, IpFactLink link, Dictionary<Guid, IpFactRight> rights)
    {
        // The end that is not the subject's: a link into the subject names its from-end; every other link here is the subject's or its
        // parent's outgoing link and names its to-end (the parent's serve its priority date and are held to the same check).
        var otherId = link.ToRightId == subject.Id ? link.FromRightId : link.ToRightId;
        return otherId is not { } other || rights.ContainsKey(other);
    }

    // ── Dataverse reads (as the application) ────────────────────────────────────────────────────

    /// <summary>
    /// The parents the document does not show and the filing date of a right that takes it from its parent is judged by (<see cref="IpFilingDateFact"/>), in one read. Access is asked
    /// BEFORE the read: the row of a parent the person may not read is never asked for, so nothing about it can fail or change their document.
    /// </summary>
    private async Task<IpFactFilingDateParents> FilingDateParentsAsync(
        Dictionary<Guid, IpFactRight> rights, Dictionary<Guid, IpFactFilingType> filingTypes, Func<Guid, Task<bool>> mayShow, CancellationToken ct)
    {
        var ids = new List<Guid>();
        foreach (var id in IpFactAssembly.FilingDateParentIds(rights, filingTypes))
        {
            if (await mayShow(id).ConfigureAwait(false))
                ids.Add(id);
        }

        if (ids.Count == 0)
            return IpFactFilingDateParents.None;
        var parents = (await ByIdsAsync(RightTable, RightIdColumn, IpFactRows.FilingDateParentColumns, ids, ct).ConfigureAwait(false))
            .Select(IpFactRows.RightOf).ToDictionary(r => r.Id);
        var types = await FilingTypesAsync(IpFactAssembly.MissingFilingTypes(parents.Values, filingTypes), ct).ConfigureAwait(false);
        return new IpFactFilingDateParents(parents, types);
    }

    /// <summary>
    /// The claimed priority links of <paramref name="right"/> that this reader may see: a link to a right of the portfolio only with Read on that right, asked by its id. No row of a right
    /// is read here, and the link types serve only to choose the links.
    /// </summary>
    private async Task<IReadOnlyList<IpFactLink>> PriorityClaimLinksAsync(Guid right, Func<Guid, Task<bool>> mayShow, CancellationToken ct)
    {
        var claimed = (await WhereAsync(IpFactRows.LinkTable, IpFactRows.LinkColumns, q =>
        {
            q.Criteria.AddCondition("sprk_fromrightid", ConditionOperator.Equal, right);
            q.Criteria.AddCondition(IpFactRows.ClaimedColumn, ConditionOperator.Equal, true);
        }, ct).ConfigureAwait(false)).Select(IpFactRows.LinkOf).ToList();
        var types = (await ByIdsAsync(IpFactRows.LinkTypeTable, IpFactRows.LinkTypeIdColumn, IpFactRows.LinkTypeColumns,
            claimed.Select(l => l.LinkTypeId).OfType<Guid>(), ct).ConfigureAwait(false)).Select(IpFactRows.LinkTypeOf).ToDictionary(r => r.Id);

        var links = new List<IpFactLink>();
        foreach (var link in IpFactAssembly.PriorityClaimLinks(right, claimed, types))
        {
            if (link.ToRightId is not { } end || await mayShow(end).ConfigureAwait(false))
                links.Add(link);
        }

        return links;
    }

    private async Task<Dictionary<Guid, IpFactFilingType>> FilingTypesAsync(IEnumerable<Guid> ids, CancellationToken ct) =>
        (await ByIdsAsync(IpFactRows.FilingTypeTable, IpFactRows.FilingTypeIdColumn, IpFactRows.FilingTypeColumns, ids, ct).ConfigureAwait(false))
        .Select(IpFactRows.FilingTypeOf).ToDictionary(r => r.Id);

    /// <summary>
    /// The row of the family the right names. A family that cannot be read now is <see cref="IpFamilyUnreadException"/>, never "the right has no family"
    /// (rules engine task 405ag). Called after the access checks only: a person who may not read the family is answered before.
    /// </summary>
    private async Task<Entity> ReadFamilyAsync(Guid familyId, CancellationToken ct)
    {
        List<Entity> rows;
        try
        {
            rows = await ByIdsAsync(FamilyTable, IpFactRows.FamilyIdColumn, IpFactRows.FamilyColumns, [familyId], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new IpFamilyUnreadException(ex);
        }

        return rows.FirstOrDefault() ?? throw new IpFamilyUnreadException();
    }

    private async Task<List<Entity>> ByIdsAsync(
        string table, string idColumn, IReadOnlyList<string> columns, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var distinct = ids.Where(i => i != Guid.Empty).Distinct().ToList();
        var found = new List<Entity>();
        foreach (var chunk in distinct.Chunk(InChunk))
        {
            var query = new QueryExpression(table) { ColumnSet = new ColumnSet([.. columns]) };
            query.Criteria.AddCondition(idColumn, ConditionOperator.In, chunk.Cast<object>().ToArray());
            found.AddRange(await RunAsync(query, ct).ConfigureAwait(false));
        }

        return found;
    }

    private async Task<List<Entity>> WhereAsync(string table, IReadOnlyList<string> columns, Action<QueryExpression> filter, CancellationToken ct)
    {
        var query = new QueryExpression(table) { ColumnSet = new ColumnSet([.. columns]) };
        filter(query);
        return await RunAsync(query, ct).ConfigureAwait(false);
    }

    private async Task<List<Entity>> RunAsync(QueryExpression query, CancellationToken ct) =>
        (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.ToList() ?? [];
}

/// <summary>One readable right's document in a batch answer (no count, no placeholder for a right that was left out).</summary>
internal sealed record IpFactBatchItem(Guid RightId, JsonElement Document);

/// <summary>
/// An access question about a right or family got NO ANSWER (a timeout, a fault, an answer not about the person), which is not "no access".
/// A single read turns it into <see cref="IpFactReadStatus.Forbidden"/>; a batch read lets it fail the whole batch, so a right is never
/// silently dropped for a fault. Carries ids only (ADR-015).
/// </summary>
internal sealed class IpFactAccessUnansweredException(string entitySet, Guid recordId)
    : InvalidOperationException($"No access answer for {entitySet}({recordId:D}).");
