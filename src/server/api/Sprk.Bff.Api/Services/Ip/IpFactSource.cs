using System.Security.Claims;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Rules.Facts;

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
/// the named-principal question; no answer is no access, fail closed). A <see cref="FactCallerKind.BackgroundSystem"/> caller reads the
/// walled rights too, by design (uac-r2 §4); its documents may flow only into writes on the same family or into outputs that obey §3c.</para>
/// <para><b>Never a nulled document.</b> A right the caller cannot read answers <see cref="IpFactReadResult.Forbidden"/> (a user caller; a
/// missing right and a walled one are the same answer, so nothing shows whether the right exists) or
/// <see cref="IpFactReadResult.NotFound"/> (a background caller, or a right that vanished after the caller was checked); never a document
/// with facts removed. Related rights that sit outside the right's own family (the other end of a link) are held to the same Read check for a
/// user caller; a link whose other end the caller cannot read is left out of <c>links</c> entirely (absent everywhere, §3c). The parent chain,
/// designations and children are rights of the same family and so behind the same wall.</para>
/// <para><b>Batch.</b> <see cref="ReadManyAsync"/> checks access per right and OMITS an unreadable right, with no count, total or placeholder:
/// an outsider's answer equals an insider's minus the walled rights (§3c).</para>
/// <para><b>Links pending.</b> The right's <c>sprk_filingbatchid</c> is the wizard run id; a run row that has not Completed means the run's
/// links are not all written, and the document says so (<see cref="IpFactReadModel"/>). No run row (a right made outside a wizard, or an
/// engine run id this table does not hold) and a Completed run are not pending.</para>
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

    private const string RightTable = IpFamilyInvariant.RightTable;
    private const string RightIdColumn = "sprk_iprightid";
    private const string FamilyTable = IpFamilyInvariant.FamilyTable;
    private const int InChunk = 200;

    private static readonly string[] RightColumns =
    [
        "sprk_familyid", "sprk_parentrightid", "sprk_filingtypeid", "sprk_officeid", "sprk_stageid", "sprk_closedreasonid", "sprk_lifecycle",
        "sprk_filingdate", "sprk_publicationdate", "sprk_grantdate", "sprk_allowancedate", "sprk_nationalphaseentrydate", "sprk_registrationdate",
        "sprk_designationdate", "sprk_expirydate", "sprk_nextrenewaldate", "sprk_entitysize", "sprk_markform", "sprk_kindofmark",
        "sprk_languagecode", "sprk_claimscount", "sprk_applicationnumbernorm", "sprk_publicationnumbernorm", "sprk_registrationnumbernorm",
        "sprk_internationalnumbernorm", "sprk_identitynumbernorm", "sprk_identitydiscriminator", "sprk_annuityproviderid",
        "sprk_approvedbyuserid", "sprk_approvedbycontactid", "sprk_approvedtofileon", "sprk_filingbatchid", "sprk_targetfilingdate",
        "sprk_renewalinstruction", "sprk_renewalinstructionfromperiod", "sprk_renewalservicestartdate",
    ];

    private readonly IGenericEntityService _entities;
    private readonly CallerRecordAccessProbe _probe;
    private readonly IpWizardRunWriter _runs;
    private readonly ILogger<IpFactSource> _logger;

    public IpFactSource(IGenericEntityService entities, CallerRecordAccessProbe probe, IpWizardRunWriter runs, ILogger<IpFactSource> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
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
            return await ReadCoreAsync(rightId, asOf, userSystemUserId: null, cancellationToken).ConfigureAwait(false);

        // A user is checked BEFORE anything of the right is read. No person, or no answer, is no access.
        if (await ResolveSystemUserAsync(caller.User, cancellationToken).ConfigureAwait(false) is not { } person
            || !await CanReadAsync(person, rightId, cancellationToken).ConfigureAwait(false))
        {
            return IpFactReadResult.Forbidden;
        }

        return await ReadCoreAsync(rightId, asOf, person, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The batch read (docket build, impact preview): the documents of the rights the caller may read, in the order asked. An unreadable
    /// or unknown right is OMITTED, indistinguishably, and nothing counts it (uac-r2 §1 and §3c). A background caller reads every right.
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

        var documents = new List<IpFactBatchItem>();
        foreach (var id in rightIds.Where(i => i != Guid.Empty).Distinct())
        {
            if (person is { } p && !await CanReadAsync(p, id, cancellationToken).ConfigureAwait(false))
                continue;
            var result = await ReadCoreAsync(id, asOf, person, cancellationToken).ConfigureAwait(false);
            if (result.Status == IpFactReadStatus.Found)
                documents.Add(new IpFactBatchItem(id, result.Document!.Value));
        }

        return documents;
    }

    /// <summary>
    /// The document for the HTTP route, AFTER the route's access filter already asked the caller's Read on the right (the same question, so
    /// it is not asked twice). The caller's systemuser is still resolved: it holds the related-right check (links to other families). A caller
    /// with no resolvable systemuser is <see cref="IpFactReadResult.Forbidden"/>, fail closed.
    /// </summary>
    internal async Task<IpFactReadResult> ReadAfterAccessCheckAsync(Guid rightId, Instant asOf, ClaimsPrincipal user, CancellationToken ct)
    {
        if (rightId == Guid.Empty)
            return IpFactReadResult.NotFound;
        if (await ResolveSystemUserAsync(user, ct).ConfigureAwait(false) is not { } person)
            return IpFactReadResult.Forbidden;
        return await ReadCoreAsync(rightId, asOf, person, ct).ConfigureAwait(false);
    }

    // ── Access ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The caller's Dataverse systemuser id, from the token's object id (an enabled user only); null when there is none. Deliberately the
    /// uncached query, not <c>ISystemUserIdentityResolver</c> (10-minute cache): this answer decides access, so a disabled user or a changed
    /// object id must not outlive its change by a cache window.
    /// </summary>
    private async Task<Guid?> ResolveSystemUserAsync(ClaimsPrincipal? user, CancellationToken ct)
    {
        if (CallerResolution.ResolveObjectIdGuid(user) is not { } oid || oid == Guid.Empty)
            return null;
        var query = new QueryExpression("systemuser") { ColumnSet = new ColumnSet("systemuserid"), TopCount = 2 };
        query.Criteria.AddCondition("azureactivedirectoryobjectid", ConditionOperator.Equal, oid);
        query.Criteria.AddCondition("isdisabled", ConditionOperator.Equal, false);
        var rows = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities;
        return rows is { Count: 1 } ? rows[0].Id : null;
    }

    private Task<bool> CanReadAsync(Guid systemUserId, Guid rightId, CancellationToken ct) => CanReadAsync(systemUserId, RightEntitySet, rightId, ct);

    private async Task<bool> CanReadAsync(Guid systemUserId, string entitySet, Guid recordId, CancellationToken ct) =>
        await AnswerAsync(systemUserId, entitySet, recordId, ct).ConfigureAwait(false) is { } answered && answered.HasFlag(AccessRights.Read);

    /// <summary>The named person's rights on a record, as the application asks it; null is NO ANSWER (never read as "none" where the two differ).</summary>
    private Task<AccessRights?> AnswerAsync(Guid systemUserId, string entitySet, Guid recordId, CancellationToken ct) =>
        _probe.GetPrincipalRightsAppOnlyOrUnknownAsync(systemUserId, entitySet, recordId, ct);

    // ── The read ────────────────────────────────────────────────────────────────────────────────

    private async Task<IpFactReadResult> ReadCoreAsync(Guid rightId, Instant asOf, Guid? userSystemUserId, CancellationToken ct)
    {
        var subjectRow = (await ByIdsAsync(RightTable, RightIdColumn, RightColumns, [rightId], ct).ConfigureAwait(false)).FirstOrDefault();
        if (subjectRow is null)
            return IpFactReadResult.NotFound;
        var subject = RightOf(subjectRow);

        // A user sees a right of ANOTHER family (a parent or child filed under a different family, or the other end of a link) only when the
        // person may read it; a right of the subject's own family is behind the same wall. One answer per right.
        var verdicts = new Dictionary<Guid, bool>();
        var accessUnanswered = false;
        async Task<bool> MayShowAsync(IpFactRight other)
        {
            if (userSystemUserId is not { } person || (subject.FamilyId is { } fam && other.FamilyId == fam))
                return true;
            if (!verdicts.TryGetValue(other.Id, out var allowed))
            {
                var answer = await AnswerAsync(person, RightEntitySet, other.Id, ct).ConfigureAwait(false);
                accessUnanswered |= answer is null; // no answer is not "none": the read below is refused whole, never answered partly
                allowed = answer is { } rights && rights.HasFlag(AccessRights.Read);
                verdicts[other.Id] = allowed;
            }

            return allowed;
        }

        // A user must also be able to read the family (uac-r2 §1: every right and family the operation reads). One answer, fail closed.
        if (userSystemUserId is { } reader && subject.FamilyId is { } familyOfSubject
            && !await CanReadAsync(reader, FamilyEntitySet, familyOfSubject, ct).ConfigureAwait(false))
        {
            return IpFactReadResult.Forbidden;
        }

        // The procedural ancestors, nearest first (the chain ends at a cycle or at the depth bound).
        var rights = new Dictionary<Guid, IpFactRight> { [subject.Id] = subject };
        var shownChain = new HashSet<Guid> { subject.Id };
        IpFactRight? parent = null;
        var nextParent = subject.ParentId;
        for (var depth = 0; depth < 25 && nextParent is { } pid && !rights.ContainsKey(pid); depth++)
        {
            var row = (await ByIdsAsync(RightTable, RightIdColumn, RightColumns, [pid], ct).ConfigureAwait(false)).FirstOrDefault();
            if (row is null)
                break;
            var ancestor = RightOf(row);
            if (!await MayShowAsync(ancestor).ConfigureAwait(false))
                break; // the chain ends where the person cannot read: nothing of it, and nothing above it, is shown
            rights[ancestor.Id] = ancestor;
            shownChain.Add(ancestor.Id);
            parent ??= ancestor;
            nextParent = ancestor.ParentId;
        }

        // Children (the designations of an international registration).
        var childRows = await WhereAsync(RightTable, RightColumns, q => q.Criteria.AddCondition("sprk_parentrightid", ConditionOperator.Equal, rightId), ct)
            .ConfigureAwait(false);
        var children = new List<IpFactRight>();
        foreach (var child in childRows.Select(RightOf))
        {
            if (await MayShowAsync(child).ConfigureAwait(false))
                children.Add(child);
        }

        // Links: from the subject or its parent (the parent's own priority claims), and into the subject.
        var linkOwners = new List<Guid> { subject.Id };
        if (parent is not null)
            linkOwners.Add(parent.Id);
        var linkRows = await WhereAsync("sprk_iprightlink",
            ["sprk_fromrightid", "sprk_torightid", "sprk_linktypeid", "sprk_claimed", "sprk_outsideofficeid", "sprk_outsidenumbernorm", "sprk_outsidedate"],
            q =>
            {
                var either = new FilterExpression(LogicalOperator.Or);
                either.AddCondition("sprk_fromrightid", ConditionOperator.In, linkOwners.Cast<object>().ToArray());
                either.AddCondition("sprk_torightid", ConditionOperator.Equal, rightId);
                q.Criteria.AddFilter(either);
            }, ct).ConfigureAwait(false);
        var links = linkRows.Select(LinkOf).ToList();

        // The other ends of the links.
        var needed = links.SelectMany(l => new[] { l.FromRightId, l.ToRightId }).OfType<Guid>().Where(i => !rights.ContainsKey(i)).Distinct().ToList();
        foreach (var row in await ByIdsAsync(RightTable, RightIdColumn, RightColumns, needed, ct).ConfigureAwait(false))
            rights[row.Id] = RightOf(row);

        // A user sees a link only when they may read the right at the other end, if it is outside the subject's family.
        if (userSystemUserId is not null)
        {
            links = await VisibleLinksAsync(subject, links, rights, MayShowAsync).ConfigureAwait(false);

            // A right loaded only as the end of a link that is not shown is not in the answer at all (the document reads `parent` from it).
            var shownEnds = links.SelectMany(l => new[] { l.FromRightId, l.ToRightId }).OfType<Guid>().ToHashSet();
            foreach (var hidden in rights.Keys.Where(k => !shownChain.Contains(k) && !shownEnds.Contains(k)).ToList())
                rights.Remove(hidden);
        }

        // An unanswered access question about a related right refuses the whole read: a document with the right's neighbours silently left out
        // would read as "no parent / no link".
        if (accessUnanswered)
            return IpFactReadResult.Forbidden;

        // Reference rows.
        var allRights = rights.Values.Concat(children).ToList();
        var filingTypes = (await ByIdsAsync("sprk_ipfilingtype_ref", "sprk_ipfilingtype_refid",
            ["sprk_code", "sprk_route", "sprk_filingkind", "sprk_subtype", "sprk_iptype", "sprk_contentversion"],
            allRights.Select(r => r.FilingTypeId), ct).ConfigureAwait(false))
            .Select(e => new IpFactFilingType(e.Id, Str(e, "sprk_code"), Opt(e, "sprk_route"), Opt(e, "sprk_filingkind"), Opt(e, "sprk_subtype"),
                Opt(e, "sprk_iptype"), Str(e, "sprk_contentversion"))).ToDictionary(r => r.Id);
        var officeIds = allRights.Select(r => r.OfficeId).Concat(links.Select(l => l.OutsideOfficeId));
        var offices = (await ByIdsAsync("sprk_countryregion_ref", "sprk_countryregion_refid",
            ["sprk_st3code", "sprk_officekind", "sprk_oneclassperapplication", "sprk_onedesignperapplication", "sprk_maxclasses", "sprk_treatypct",
                "sprk_treatyepc", "sprk_treatyup", "sprk_treatymadrid", "sprk_treatyhague", "sprk_treatyparis", "sprk_treatyeu"],
            officeIds, ct).ConfigureAwait(false))
            .Select(e => new IpFactOffice(e.Id, Str(e, "sprk_st3code"), Opt(e, "sprk_officekind"),
                IpFactCodes.Treaties(Flag(e, "sprk_treatypct"), Flag(e, "sprk_treatyepc"), Flag(e, "sprk_treatyup"), Flag(e, "sprk_treatymadrid"),
                    Flag(e, "sprk_treatyhague"), Flag(e, "sprk_treatyparis"), Flag(e, "sprk_treatyeu")),
                Flag(e, "sprk_oneclassperapplication"), Int(e, "sprk_maxclasses"), Flag(e, "sprk_onedesignperapplication"))).ToDictionary(r => r.Id);
        var stages = (await ByIdsAsync("sprk_ipstage_ref", "sprk_ipstage_refid",
            ["sprk_code", "sprk_lifecycle", "sprk_st27state", "sprk_contentversion"], allRights.Select(r => r.StageId), ct).ConfigureAwait(false))
            .Select(e => new IpFactStage(e.Id, Str(e, "sprk_code"), Opt(e, "sprk_lifecycle"), Opt(e, "sprk_st27state"), Str(e, "sprk_contentversion")))
            .ToDictionary(r => r.Id);
        var closedReasons = (await ByIdsAsync("sprk_ipclosedreason_ref", "sprk_ipclosedreason_refid",
            ["sprk_code", "sprk_continuedinlaterfilings", "sprk_st27state", "sprk_contentversion"], allRights.Select(r => r.ClosedReasonId), ct).ConfigureAwait(false))
            .Select(e => new IpFactClosedReason(e.Id, Str(e, "sprk_code"), e.GetAttributeValue<bool?>("sprk_continuedinlaterfilings"),
                Opt(e, "sprk_st27state"), Str(e, "sprk_contentversion"))).ToDictionary(r => r.Id);
        var linkTypes = (await ByIdsAsync("sprk_iplinktype_ref", "sprk_iplinktype_refid",
            ["sprk_code", "sprk_affectsterm", "sprk_affectsfilingdeadline", "sprk_inheritsdatesfromparent", "sprk_renewalhandledatparent",
                "sprk_contentversion"], links.Select(l => l.LinkTypeId), ct).ConfigureAwait(false))
            .Select(e => new IpFactLinkType(e.Id, Str(e, "sprk_code"), Flag(e, "sprk_affectsterm"), Flag(e, "sprk_affectsfilingdeadline"),
                Flag(e, "sprk_inheritsdatesfromparent"), Flag(e, "sprk_renewalhandledatparent"), Str(e, "sprk_contentversion"))).ToDictionary(r => r.Id);

        // The family, the type-specific rows, the renewal rows and the party rows.
        var families = subject.FamilyId is { } familyId
            ? (await ByIdsAsync(FamilyTable, "sprk_ipfamilyid",
                ["sprk_iptype", "sprk_firstfilingrightid", "sprk_earliestprioritydate", "sprk_clientid", "sprk_renewalinstruction",
                    "sprk_renewalinstructionfromperiod", "sprk_renewalservicestartdate"], [familyId], ct).ConfigureAwait(false))
                .Select(e => new IpFactFamily(e.Id, Opt(e, "sprk_iptype"), Ref(e, "sprk_firstfilingrightid"), Date(e, "sprk_earliestprioritydate"),
                    Ref(e, "sprk_clientid"), Opt(e, "sprk_renewalinstruction"), Int(e, "sprk_renewalinstructionfromperiod"),
                    Date(e, "sprk_renewalservicestartdate"))).ToDictionary(r => r.Id)
            : new Dictionary<Guid, IpFactFamily>();

        var classes = (await WhereAsync("sprk_iptrademarkclass",
            ["sprk_niceclass", "sprk_niceedition", "sprk_filingbasis", "sprk_status", "sprk_firstusedate", "sprk_firstuseincommercedate"],
            q => q.Criteria.AddCondition("sprk_rightid", ConditionOperator.Equal, rightId), ct).ConfigureAwait(false))
            .Select(e => new IpFactClass(e.Id, Int(e, "sprk_niceclass"), Str(e, "sprk_niceedition"), Opt(e, "sprk_filingbasis"), Opt(e, "sprk_status"),
                Date(e, "sprk_firstusedate"), Date(e, "sprk_firstuseincommercedate"))).ToList();
        var designItems = (await WhereAsync("sprk_ipdesignitem", ["sprk_itemnumber", "sprk_locarnoclass", "sprk_status"],
            q => q.Criteria.AddCondition("sprk_rightid", ConditionOperator.Equal, rightId), ct).ConfigureAwait(false))
            .Select(e => new IpFactDesignItem(e.Id, Int(e, "sprk_itemnumber"), Str(e, "sprk_locarnoclass"), Opt(e, "sprk_status"))).ToList();

        var renewalOwners = new List<Guid> { subject.Id };
        if (parent is not null)
            renewalOwners.Add(parent.Id);
        var renewals = (await WhereAsync("sprk_iprenewal", ["sprk_rightid", "sprk_periodnumber", "sprk_outcome", "sprk_paidon"],
            q => q.Criteria.AddCondition("sprk_rightid", ConditionOperator.In, renewalOwners.Cast<object>().ToArray()), ct).ConfigureAwait(false))
            .Where(e => Ref(e, "sprk_rightid") is not null)
            .Select(e => new IpFactRenewal(Ref(e, "sprk_rightid")!.Value, Int(e, "sprk_periodnumber"), Opt(e, "sprk_outcome"), Date(e, "sprk_paidon")))
            .ToList();

        IReadOnlyList<IpPartyRules.OwnershipRow> familyOwners = [];
        IReadOnlyList<IpPartyRules.OwnershipRow> rightOwners = [];
        var ownershipColumns = new[]
        {
            "sprk_familyid", "sprk_rightid", "sprk_organizationid", "sprk_contactid", "sprk_ownershiprole", "sprk_sharepercent", "sprk_fromdate",
            "sprk_todate", "sprk_recordedatofficedate", "sprk_inheritedfromfamily",
        };
        var ownershipRows = await WhereAsync("sprk_ipownership", ownershipColumns, q =>
        {
            var either = new FilterExpression(LogicalOperator.Or);
            either.AddCondition("sprk_rightid", ConditionOperator.Equal, rightId);
            if (subject.FamilyId is { } fid)
                either.AddCondition("sprk_familyid", ConditionOperator.Equal, fid);
            q.Criteria.AddFilter(either);
        }, ct).ConfigureAwait(false);
        var ownership = ownershipRows.Select(OwnershipOf).ToList();
        rightOwners = ownership.Where(o => o.RightId == rightId).ToList();
        familyOwners = ownership.Where(o => o.RightId is null && o.FamilyId is not null && o.FamilyId == subject.FamilyId).ToList();

        var linksPending = await LinksPendingAsync(subject, ct).ConfigureAwait(false);

        var world = new IpFactWorld
        {
            Subject = subject,
            Rights = rights,
            Children = children,
            Families = families,
            FilingTypes = filingTypes,
            Offices = offices,
            Stages = stages,
            ClosedReasons = closedReasons,
            LinkTypes = linkTypes,
            Links = links,
            Classes = classes,
            DesignItems = designItems,
            Renewals = renewals,
            FamilyOwnership = familyOwners,
            RightOwnership = rightOwners,
            LinksPending = linksPending,
        };

        _logger.LogInformation(
            "IP facts read | RightId: {RightId} | Caller: {CallerKind} | Links: {Links} | Classes: {Classes} | DesignItems: {DesignItems} | LinksPending: {LinksPending}",
            rightId, userSystemUserId is null ? "background" : "user", links.Count, classes.Count, designItems.Count, linksPending);
        return IpFactReadResult.Found(IpFactReadModel.ToElement(IpFactReadModel.Build(world, asOf)));
    }

    /// <summary>
    /// Whether the wizard run that created the right has not completed its links: the right's filing batch id is the run id (a "D" GUID), and
    /// a run row whose status is not Completed (Started, Completing or Failed) is pending. No run row, or an id that is not a GUID, is not.
    /// </summary>
    private async Task<bool> LinksPendingAsync(IpFactRight subject, CancellationToken ct)
    {
        if (!Guid.TryParse(subject.FilingBatchId, out var runId) || runId == Guid.Empty)
            return false;
        var run = await _runs.FindAsync(runId, ct).ConfigureAwait(false);
        return run is not null && run.Status != IpWizardRunStatus.Completed;
    }

    /// <summary>
    /// The links a user may see: a link whose other end is a right of another family is kept only when the person may read that right; a
    /// link inside the family (the same wall) and an outside-target link are kept. A right whose answer is missing is not readable.
    /// </summary>
    private static async Task<List<IpFactLink>> VisibleLinksAsync(
        IpFactRight subject, List<IpFactLink> links, Dictionary<Guid, IpFactRight> rights, Func<IpFactRight, Task<bool>> mayShow)
    {
        var visible = new List<IpFactLink>();
        foreach (var link in links)
        {
            // The end that is not the subject's: a link into the subject names its from-end; every other link here is the subject's or its
            // parent's outgoing link and names its to-end (the parent's serve its priority date and are held to the same check).
            var otherId = link.ToRightId == subject.Id ? link.FromRightId : link.ToRightId;
            if (otherId is not { } other)
            {
                visible.Add(link);
                continue;
            }

            // An end that was not found cannot be shown (a dangling link has no readable right).
            if (rights.TryGetValue(other, out var row) && await mayShow(row).ConfigureAwait(false))
                visible.Add(link);
        }

        return visible;
    }

    // ── Dataverse reads (as the application) ────────────────────────────────────────────────────

    private async Task<List<Entity>> ByIdsAsync(
        string table, string idColumn, string[] columns, IEnumerable<Guid?> ids, CancellationToken ct) =>
        await ByIdsAsync(table, idColumn, columns, ids.OfType<Guid>(), ct).ConfigureAwait(false);

    private async Task<List<Entity>> ByIdsAsync(
        string table, string idColumn, string[] columns, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var distinct = ids.Where(i => i != Guid.Empty).Distinct().ToList();
        var found = new List<Entity>();
        foreach (var chunk in distinct.Chunk(InChunk))
        {
            var query = new QueryExpression(table) { ColumnSet = new ColumnSet(columns) };
            query.Criteria.AddCondition(idColumn, ConditionOperator.In, chunk.Cast<object>().ToArray());
            found.AddRange(await RunAsync(query, ct).ConfigureAwait(false));
        }

        return found;
    }

    private async Task<List<Entity>> WhereAsync(string table, string[] columns, Action<QueryExpression> filter, CancellationToken ct)
    {
        var query = new QueryExpression(table) { ColumnSet = new ColumnSet(columns) };
        filter(query);
        return await RunAsync(query, ct).ConfigureAwait(false);
    }

    private async Task<List<Entity>> RunAsync(QueryExpression query, CancellationToken ct) =>
        (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.ToList() ?? [];

    // ── Entity to row ───────────────────────────────────────────────────────────────────────────

    private static IpFactRight RightOf(Entity e) => new()
    {
        Id = e.Id,
        FamilyId = Ref(e, "sprk_familyid"),
        ParentId = Ref(e, "sprk_parentrightid"),
        FilingTypeId = Ref(e, "sprk_filingtypeid"),
        OfficeId = Ref(e, "sprk_officeid"),
        StageId = Ref(e, "sprk_stageid"),
        ClosedReasonId = Ref(e, "sprk_closedreasonid"),
        Lifecycle = Opt(e, "sprk_lifecycle"),
        FilingDate = Date(e, "sprk_filingdate"),
        PublicationDate = Date(e, "sprk_publicationdate"),
        GrantDate = Date(e, "sprk_grantdate"),
        AllowanceDate = Date(e, "sprk_allowancedate"),
        NationalPhaseEntryDate = Date(e, "sprk_nationalphaseentrydate"),
        RegistrationDate = Date(e, "sprk_registrationdate"),
        DesignationDate = Date(e, "sprk_designationdate"),
        ExpiryDate = Date(e, "sprk_expirydate"),
        NextRenewalDate = Date(e, "sprk_nextrenewaldate"),
        EntitySize = Opt(e, "sprk_entitysize"),
        MarkForm = Opt(e, "sprk_markform"),
        KindOfMark = Opt(e, "sprk_kindofmark"),
        Language = Str(e, "sprk_languagecode"),
        ClaimsCount = Int(e, "sprk_claimscount"),
        ApplicationNumberNorm = Str(e, "sprk_applicationnumbernorm"),
        PublicationNumberNorm = Str(e, "sprk_publicationnumbernorm"),
        RegistrationNumberNorm = Str(e, "sprk_registrationnumbernorm"),
        InternationalNumberNorm = Str(e, "sprk_internationalnumbernorm"),
        IdentityNumberNorm = Str(e, "sprk_identitynumbernorm"),
        IdentityDiscriminator = Str(e, "sprk_identitydiscriminator"),
        AnnuityProviderId = Ref(e, "sprk_annuityproviderid"),
        ApprovedByUserId = Ref(e, "sprk_approvedbyuserid"),
        ApprovedByContactId = Ref(e, "sprk_approvedbycontactid"),
        ApprovedOn = Date(e, "sprk_approvedtofileon"),
        FilingBatchId = Str(e, "sprk_filingbatchid"),
        TargetFilingDate = Date(e, "sprk_targetfilingdate"),
        RenewalInstruction = Opt(e, "sprk_renewalinstruction"),
        RenewalInstructionFromPeriod = Int(e, "sprk_renewalinstructionfromperiod"),
        RenewalServiceStartDate = Date(e, "sprk_renewalservicestartdate"),
    };

    private static IpFactLink LinkOf(Entity e) => new(
        e.Id, Ref(e, "sprk_fromrightid"), Ref(e, "sprk_torightid"), Ref(e, "sprk_linktypeid"), e.GetAttributeValue<bool?>("sprk_claimed") ?? false,
        Ref(e, "sprk_outsideofficeid"), Str(e, "sprk_outsidenumbernorm"), Date(e, "sprk_outsidedate"));

    private static IpPartyRules.OwnershipRow OwnershipOf(Entity e) => new(
        e.Id, Ref(e, "sprk_organizationid"), Ref(e, "sprk_contactid"), Opt(e, "sprk_ownershiprole"), e.GetAttributeValue<decimal?>("sprk_sharepercent"),
        Date(e, "sprk_fromdate"), Date(e, "sprk_todate"), Date(e, "sprk_recordedatofficedate"), Ref(e, "sprk_familyid"), Ref(e, "sprk_rightid"),
        e.GetAttributeValue<bool?>("sprk_inheritedfromfamily") ?? false);

    private static Guid? Ref(Entity e, string column) => e.GetAttributeValue<EntityReference>(column)?.Id is { } id && id != Guid.Empty ? id : null;

    private static long? Opt(Entity e, string column) => e.GetAttributeValue<OptionSetValue>(column)?.Value;

    private static DateOnly? Date(Entity e, string column) =>
        e.GetAttributeValue<DateTime?>(column) is { } value ? DateOnly.FromDateTime(value) : null;

    private static string? Str(Entity e, string column) => e.GetAttributeValue<string>(column);

    private static int? Int(Entity e, string column) => e.GetAttributeValue<int?>(column);

    private static bool Flag(Entity e, string column) => e.GetAttributeValue<bool?>(column) ?? false;
}

/// <summary>One readable right's document in a batch answer (no count, no placeholder for a right that was left out).</summary>
internal sealed record IpFactBatchItem(Guid RightId, JsonElement Document);
