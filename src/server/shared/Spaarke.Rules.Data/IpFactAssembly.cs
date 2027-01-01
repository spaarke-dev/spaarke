using Spaarke.Dataverse.Ip;

namespace Spaarke.Rules.Data;

/// <summary>
/// From the rows read for an IP right to the <see cref="IpFactWorld"/> its fact document is built from, and which rows are read next. Pure functions: nothing here
/// reads, logs or asks anything, so every host that reads the same rows gives the same document.
/// </summary>
/// <remarks>
/// <para><b>It gets only what the reader may see.</b> Who may read a row is the caller's question, asked by id before the row is read. What exists because of a
/// person (<see cref="IpFactWorld.ReadAsApplication"/>, <see cref="IpFactWorld.NextRenewalUnavailable"/>, a history without an answer) is handed on; nothing
/// is decided from it here.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="IpFactRows"/> makes one fact from one row, <see cref="IpFactReadModel"/>
/// makes the document from a finished world. Extension: neither knows how the rows of one right belong together. Cost of doing nothing: a second reader of
/// facts would repeat these rules, and the two could answer differently about the same right.</para>
/// </remarks>
internal static class IpFactAssembly
{
    /// <summary>The most ancestors of a right that are read.</summary>
    internal const int MaxAncestors = 25;

    /// <summary>The ancestor to read next, after <paramref name="read"/> of them; null when the chain ends: no parent, a right that is there already, or
    /// <see cref="MaxAncestors"/>.</summary>
    internal static Guid? NextAncestor(IReadOnlyDictionary<Guid, IpFactRight> rights, Guid? parentId, int read) =>
        read < MaxAncestors && parentId is { } id && !rights.ContainsKey(id) ? id : null;

    /// <summary>The rights whose outgoing links and whose renewals are read: the subject, then its parent.</summary>
    internal static IReadOnlyList<Guid> Owners(IpFactRight subject, IpFactRight? parent) =>
        parent is null ? [subject.Id] : [subject.Id, parent.Id];

    /// <summary>The rights at the ends of <paramref name="links"/> that are not among <paramref name="rights"/> yet.</summary>
    internal static IReadOnlyList<Guid> OtherEnds(IEnumerable<IpFactLink> links, IReadOnlyDictionary<Guid, IpFactRight> rights) =>
        links.SelectMany(l => new[] { l.FromRightId, l.ToRightId }).OfType<Guid>().Where(id => !rights.ContainsKey(id)).Distinct().ToList();

    /// <summary>The reference rows that the rights and links of one document name.</summary>
    internal static IpFactReferences ReferencesOf(IEnumerable<IpFactRight> rights, IEnumerable<IpFactRight> children, IReadOnlyCollection<IpFactLink> links)
    {
        var all = rights.Concat(children).ToList();
        return new IpFactReferences(
            FilingTypes: Named(all.Select(r => r.FilingTypeId)),
            Offices: Named(all.Select(r => r.OfficeId).Concat(links.Select(l => l.OutsideOfficeId))),
            Stages: Named(all.Select(r => r.StageId)),
            ClosedReasons: Named(all.Select(r => r.ClosedReasonId)),
            LinkTypes: Named(links.Select(l => l.LinkTypeId)));
    }

    /// <summary>The parents outside <paramref name="rights"/> by which a filing date among them is judged (<see cref="IpFilingDateFact"/>): those of a right
    /// with a filing date that its route does not make its own.</summary>
    internal static IReadOnlyList<Guid> FilingDateParentIds(
        IReadOnlyDictionary<Guid, IpFactRight> rights, IReadOnlyDictionary<Guid, IpFactFilingType> filingTypes) =>
        rights.Values
            .Where(r => r.FilingDate is not null && r.FilingTypeId is { } typeId
                        && IpInternationalFilingDate.OriginOf(filingTypes.GetValueOrDefault(typeId)?.Route) != IpFilingDateOrigin.Own)
            .Select(r => r.ParentId).OfType<Guid>().Where(id => !rights.ContainsKey(id)).Distinct().ToList();

    /// <summary>
    /// The right that answers whether <paramref name="subject"/> claims priority (contract 1.14.0), by its filing type's route: the right itself; on a phase route its parent, a PCT
    /// application; for a validation and a unitary patent its parent, a European patent, and when that one is on a phase route the PCT application above it. Null when a right on the way
    /// is not named, is of another type or is not among <paramref name="rights"/>. No other right answers in its place.
    /// </summary>
    /// <param name="subject">The document's right.</param>
    /// <param name="rights">The rights that were read for this reader.</param>
    /// <param name="filingTypes">Their filing types.</param>
    internal static Guid? PriorityClaimRight(
        IpFactRight subject, IReadOnlyDictionary<Guid, IpFactRight> rights, IReadOnlyDictionary<Guid, IpFactFilingType> filingTypes)
    {
        var origin = OriginOf(subject);
        if (origin == IpFilingDateOrigin.Own)
            return subject.Id;
        var parent = ParentOf(subject, origin);
        return origin == IpFilingDateOrigin.EuropeanPatent && parent is not null && OriginOf(parent) == IpFilingDateOrigin.PctApplication
            ? ParentOf(parent, IpFilingDateOrigin.PctApplication)?.Id
            : parent?.Id;

        IpFactFilingType? TypeOf(IpFactRight right) => right.FilingTypeId is { } id ? filingTypes.GetValueOrDefault(id) : null;

        IpFilingDateOrigin OriginOf(IpFactRight right) => IpInternationalFilingDate.OriginOf(TypeOf(right)?.Route);

        IpFactRight? ParentOf(IpFactRight right, IpFilingDateOrigin of) =>
            right.ParentId is { } id && rights.GetValueOrDefault(id) is { } above && IpInternationalFilingDate.IsOrigin(of, TypeOf(above)?.Code) ? above : null;
    }

    /// <summary>The links among <paramref name="links"/> by which <paramref name="right"/> claims priority: from that right, claimed, and of one of the two types that claim an earlier
    /// filing date (<see cref="IpFactCodes.IsPriorityClaimLinkType"/>).</summary>
    internal static IReadOnlyList<IpFactLink> PriorityClaimLinks(
        Guid right, IEnumerable<IpFactLink> links, IReadOnlyDictionary<Guid, IpFactLinkType> linkTypes) =>
        links.Where(l => l.FromRightId == right && l.Claimed && l.LinkTypeId is { } typeId
                         && IpFactCodes.IsPriorityClaimLinkType(linkTypes.GetValueOrDefault(typeId)?.Code)).ToList();

    /// <summary>
    /// The right whose wizard run is asked for besides the subject's: the one that answers (<see cref="PriorityClaimRight"/>), when it is another right, nothing is stated on it and no
    /// claimed priority link of it was read. Null when no run changes the answer.
    /// </summary>
    /// <param name="subject">The document's right.</param>
    /// <param name="answering">The right that answers.</param>
    /// <param name="rights">The rights that were read.</param>
    /// <param name="links">The links of the document.</param>
    /// <param name="linkTypes">Their types.</param>
    /// <param name="priorityClaimLinks">The claimed priority links that were read for this answer only (<see cref="IpFactWorld.PriorityClaimLinks"/>).</param>
    internal static IpFactRight? PriorityClaimRunRight(
        IpFactRight subject, Guid? answering, IReadOnlyDictionary<Guid, IpFactRight> rights, IEnumerable<IpFactLink> links,
        IReadOnlyDictionary<Guid, IpFactLinkType> linkTypes, IReadOnlyList<IpFactLink> priorityClaimLinks) =>
        answering is { } id && id != subject.Id && rights[id] is { PriorityClaim: null } right
        && priorityClaimLinks.Count == 0 && PriorityClaimLinks(id, links, linkTypes).Count == 0 ? right : null;

    /// <summary>The filing types that <paramref name="parents"/> name and that are not among <paramref name="filingTypes"/>.</summary>
    internal static IReadOnlyList<Guid> MissingFilingTypes(
        IEnumerable<IpFactRight> parents, IReadOnlyDictionary<Guid, IpFactFilingType> filingTypes) =>
        Named(parents.Select(r => r.FilingTypeId)).Where(id => !filingTypes.ContainsKey(id)).ToList();

    /// <summary>
    /// The judged renewal history of each of <paramref name="owners"/>. One without an entry in <paramref name="reinstatements"/> is
    /// <see cref="IpRenewalHistory.Withheld{T}"/>: only a person's read has such an owner. A background read has an answer for every one, or it fails before.
    /// </summary>
    /// <param name="owners">The rights (<see cref="Owners"/>).</param>
    /// <param name="renewals">Their renewal rows.</param>
    /// <param name="me">The BFF's application user, in every host.</param>
    /// <param name="creators">The kind of every other creator of a row.</param>
    /// <param name="reinstatements">The lasting reinstatement of each right whose history is judged.</param>
    internal static IReadOnlyDictionary<Guid, IpRenewalJudgedHistory<IpFactRenewal>> JudgeHistories(
        IEnumerable<Guid> owners, IReadOnlyCollection<IpFactRenewal> renewals, Guid me, IReadOnlyDictionary<Guid, IpRenewalCreatorKind> creators,
        IReadOnlyDictionary<Guid, IpLastingReinstatement> reinstatements) =>
        owners.ToDictionary(owner => owner, owner => reinstatements.TryGetValue(owner, out var reinstatement)
            ? IpRenewalHistory.Judge(renewals, owner, me, creators, reinstatement.SkippedThroughPeriod)
            : IpRenewalHistory.Withheld<IpFactRenewal>());

    /// <summary>The wizard run that created <paramref name="right"/>: its filing batch id. Null when that is not the id of a run.</summary>
    internal static Guid? WizardRunIdOf(IpFactRight right) =>
        Guid.TryParse(right.FilingBatchId, out var runId) && runId != Guid.Empty ? runId : null;

    /// <summary>
    /// Whether a wizard run that was found (<see cref="WizardRunIdOf"/>) still owes <paramref name="right"/> its links: it has not completed and is a run of the
    /// right's family. A run of another family says nothing about this right (uac-r2 K2-5).
    /// </summary>
    internal static bool LinksPending(IpFactRight right, Guid? runFamilyId, bool runCompleted) =>
        runFamilyId == right.FamilyId && !runCompleted;

    /// <summary>The finished world. Every part is required: one that a reader did not read must not look like one that is empty.</summary>
    internal static IpFactWorld World(
        IpFactRight subject,
        bool readAsApplication,
        IReadOnlyDictionary<Guid, IpFactRight> rights,
        IReadOnlyList<IpFactRight> children,
        IpFactFilingDateParents filingDateParents,
        IReadOnlyDictionary<Guid, IpFactFamily> families,
        IReadOnlyDictionary<Guid, IpFactFilingType> filingTypes,
        IReadOnlyDictionary<Guid, IpFactOffice> offices,
        IReadOnlyDictionary<Guid, IpFactStage> stages,
        IReadOnlyDictionary<Guid, IpFactClosedReason> closedReasons,
        IReadOnlyDictionary<Guid, IpFactLinkType> linkTypes,
        IReadOnlyList<IpFactLink> links,
        IReadOnlyList<IpFactClass> classes,
        IReadOnlyList<IpFactDesignItem> designItems,
        IReadOnlyDictionary<Guid, IpRenewalJudgedHistory<IpFactRenewal>> histories,
        bool nextRenewalUnavailable,
        IReadOnlyDictionary<Guid, IpLastingReinstatement> reinstatements,
        IReadOnlyCollection<IpOwnership.OwnershipRow> ownership,
        bool linksPending,
        IReadOnlyList<IpFactLink> priorityClaimLinks,
        bool priorityClaimLinksPending) => new()
        {
            Subject = subject,
            ReadAsApplication = readAsApplication,
            Rights = rights,
            FilingDateParents = filingDateParents,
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
            RenewalHistories = histories,
            NextRenewalUnavailable = nextRenewalUnavailable,
            Reinstatements = histories.Keys.ToDictionary(owner => owner, owner => reinstatements.GetValueOrDefault(owner) ?? new IpLastingReinstatement.None()),
            FamilyOwnership = ownership.Where(o => o.RightId is null && o.FamilyId is not null && o.FamilyId == subject.FamilyId).ToList(),
            RightOwnership = ownership.Where(o => o.RightId == subject.Id).ToList(),
            LinksPending = linksPending,
            PriorityClaimLinks = priorityClaimLinks,
            PriorityClaimLinksPending = priorityClaimLinksPending,
        };

    private static List<Guid> Named(IEnumerable<Guid?> ids) => ids.OfType<Guid>().ToList();
}

/// <summary>The ids of the reference rows one document names (<see cref="IpFactAssembly.ReferencesOf"/>), as often as they are named.</summary>
internal sealed record IpFactReferences(
    IReadOnlyList<Guid> FilingTypes, IReadOnlyList<Guid> Offices, IReadOnlyList<Guid> Stages, IReadOnlyList<Guid> ClosedReasons, IReadOnlyList<Guid> LinkTypes);
