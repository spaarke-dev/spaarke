using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Evaluation.Cycles;

namespace Spaarke.Rules.Data;

/// <summary>
/// spaarke-ip-module-r1 task 061 (FR-21, FR-23; contract <c>notes/ip-fact-contract-v1.md</c> 1.14.0): the IP fact read model. Builds the
/// <c>IpRightFacts</c> document of ONE right from rows that were already read, so the same code serves the engine's port
/// (<c>IpFactSource</c>) and <c>GET /api/ip/rights/{id}/facts</c> (<c>IpFactEndpoints</c>).
/// </summary>
/// <remarks>
/// <para><b>Pure.</b> No caller, no reader, no clock and no I/O: <see cref="Build"/> takes a <see cref="IpFactWorld"/> (the right, the rows
/// it needs and the reference rows they name) and returns the document, so every contract rule is a plain unit test over fixtures. WHO may
/// see the right, and which related rights the caller may see, is decided before the world is built (<c>IpFactSource</c>); a right
/// the caller cannot read never reaches this class, so no document with nulled facts exists.</para>
/// <para><b>Contract style.</b> Codes are upper-case (<c>UTILITY_MODEL</c>, <c>IN_FORCE</c>, <c>PCT_NATIONAL_PHASE</c>); a filing-type, office,
/// stage, closed-reason or link-type code is the reference row's own code, unchanged. GUIDs are bare lowercase (ADR-044); dates are
/// <c>yyyy-MM-dd</c>; <c>asOf</c> is UTC. Names, titles, claim text, goods text and inventor facts are never emitted (ADR-015, NFR-04).</para>
/// <para><b>Rules fixed here.</b> <c>dates.earliestPriority</c> is the earliest date over the right's OUTGOING claimed priority and benefit
/// links, null with no claim (never the filing date). <c>dates.nationalPhaseEntry</c> is null on every route except
/// <c>PCT_NATIONAL_PHASE</c> and <c>REGIONAL_PCT_PHASE</c> and never falls back to the filing date (1.4.0). <c>status.closedReasonContinued</c>
/// is null unless the right is Closed. Owners come from the effective rows (<see cref="IpOwnership.CurrentOwners"/>: a right's own rows of a
/// role override the family's). <c>renewalInstruction</c> resolves right, procedural parent, family, then <c>ASK</c> (<c>DEFAULT</c>), by <see cref="IpFactCodes.InstructionChain"/> (1.6.0, task 064c-1: the resolver W5 also uses; <c>belowFromPeriod</c> is what resolves before the from-period; <c>endedBy</c>, 1.13.0, is the parent or family level that ends the look-up). <c>renewalScope</c>
/// (1.5.0, task 064h) resolves right, then family, then <c>ENGINE_MANAGED</c> (<c>DEFAULT</c>), by the helper W3 and W5 use; an unknown value is <c>OFF</c>.</para>
/// <para><b>Filing dates (1.11.0, 1.12.0).</b> Every filing date of the document (<c>dates.filing</c>, <c>parent.dates.filing</c>, <c>parentChain[].filingDate</c>, a
/// link's <c>date</c> and the earliest priority made from it) is the one <see cref="IpFilingDateFact.Judge"/> gives, never the stored column.
/// <c>dates.filingBasis</c> is given for the right itself only, and left out when there is none.</para>
/// <para><b>Priority claim (1.14.0).</b> <c>priorityClaim.code</c> is <c>CLAIMED</c>, <c>NONE</c> or null; the object is always there. One right answers
/// (<see cref="IpFactAssembly.PriorityClaimRight"/>), by what is stated on it and by its claimed priority links (<see cref="IpFactCodes.PriorityClaimOf"/>). Null is "not known", and
/// a missing link is never <c>NONE</c>. It is named in <c>unavailableFacts</c> when the stated value is not known to this code, or when nothing says that priority is claimed while
/// that right's links are not all written.</para>
/// <para><b>Links pending (task 037b run row).</b> A right created by a family-wizard run whose links are not yet written
/// (<see cref="IpFactWorld.LinksPending"/>) answers <c>linksPending: true</c>, an empty <c>links</c>, a null <c>dates.earliestPriority</c> and
/// lists both in <c>unavailableFacts</c>: a half-written link set must never read as "no priority claim". When nothing is pending,
/// <c>linksPending</c> is <c>false</c>.</para>
/// <para><b>Renewal history that cannot be read (1.7.0).</b> The right's (<see cref="IpRenewalHistory"/>): <c>renewal</c> is left out, not null,
/// and named in <c>unavailableFacts</c>. Its parent's: <c>parent.lastPaidPeriod</c> and <c>parent.lastPaidOn</c> are, and the rest of
/// <c>parent</c> stays. <c>renewal: null</c> says one thing only: no row counts, and the right has no reinstatement.</para>
/// <para><b>Reinstatement (1.9.0).</b> <c>renewal.reinstatement</c> is the right's latest reinstatement and the skip limit of them all (<see cref="IpReinstatementReader"/>), left out when
/// there is none; a right with one has a <c>renewal</c> object even when no row counts. One that is not trusted is left out and named in
/// <c>unavailableFacts</c> (<see cref="ReinstatementPath"/>), and the rest of <c>renewal</c> stays. One that cannot be read now gives
/// no document: <c>IpFactSource</c> fails the read.</para>
/// <para><b>Next renewal date.</b> For a person, <c>dates.nextRenewal</c> follows the right's renewal facts (<see cref="IpFactWorld.NextRenewalUnavailable"/>): it is then
/// null and named in <c>unavailableFacts</c>, whether or not the right has a date, beside <c>renewal</c> when that is named.</para>
/// <para><b><c>unavailableFacts</c></b> lists all of these, and is absent when it would be empty.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <see cref="IpOwnership"/> (effective owners, reused) and the engine's
/// <c>IpFactDocument</c> (the one reader, not changed); no producer of the document exists. (2) Extension: neither can build the document
/// from the IP tables. (3) Cost of doing nothing: the rules engine has no facts to evaluate (contract 1.4.0, FR-21).</para>
/// </remarks>
internal static class IpFactReadModel
{
    /// <summary>The contract version this builder emits.</summary>
    internal const string ContractVersion = "1.14.0";

    /// <summary>What <c>unavailableFacts</c> holds when the right's latest reinstatement record is not one to be used.</summary>
    internal const string ReinstatementPath = "renewal.reinstatement";

    private const int MaxChainDepth = 25;

    /// <summary>Builds the document of <see cref="IpFactWorld.Subject"/> as of <paramref name="asOf"/>.</summary>
    internal static JsonObject Build(IpFactWorld world, Instant asOf)
    {
        ArgumentNullException.ThrowIfNull(world);
        var right = world.Subject;
        var filingType = right.FilingTypeId is { } ftId ? world.FilingTypes.GetValueOrDefault(ftId) : null;
        var office = right.OfficeId is { } offId ? world.Offices.GetValueOrDefault(offId) : null;
        var stage = right.StageId is { } stId ? world.Stages.GetValueOrDefault(stId) : null;
        var closedReason = right.ClosedReasonId is { } crId ? world.ClosedReasons.GetValueOrDefault(crId) : null;
        var family = right.FamilyId is { } famId ? world.Families.GetValueOrDefault(famId) : null;
        var route = IpFactCodes.Route(filingType?.Route);
        var lifecycle = IpFactCodes.Lifecycle(right.Lifecycle ?? stage?.Lifecycle);
        var closed = lifecycle == "CLOSED";
        var asOfDate = DateOnly.FromDateTime(asOf.ToDateTimeUtc());

        var links = LinksOf(world);
        var earliestPriority = world.LinksPending ? null : EarliestPriority(world, right.Id);
        var parent = right.ParentId is { } pid ? world.Rights.GetValueOrDefault(pid) : null;
        var nationalPhase = IpInternationalFilingDate.IsPhaseRoute(filingType?.Route);
        var filing = FilingDateOf(world, right);
        var priorityClaim = PriorityClaimOf(world);

        var doc = new JsonObject
        {
            ["contractVersion"] = ContractVersion,
            ["asOf"] = asOf.ToDateTimeUtc().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["referenceRelease"] = ReferenceRelease(world),
            ["rightId"] = Id(right.Id),
            ["ipType"] = IpFactCodes.IpType(filingType?.IpType ?? family?.IpType),
            ["filingType"] = filingType is null ? null : new JsonObject
            {
                ["id"] = Id(filingType.Id),
                ["code"] = filingType.Code,
                ["routeCode"] = route,
                ["filingKindCode"] = IpFactCodes.FilingKind(filingType.FilingKind),
                ["subtypeCode"] = IpFactCodes.Subtype(filingType.Subtype),
            },
            ["office"] = office is null ? null : new JsonObject
            {
                ["id"] = Id(office.Id),
                ["st3Code"] = office.St3Code,
                ["kind"] = IpFactCodes.OfficeKind(office.Kind),
                ["treaties"] = Strings(office.Treaties),
                ["oneClassPerApplication"] = office.OneClassPerApplication,
                ["maxClassesPerApplication"] = office.MaxClassesPerApplication,
                ["oneDesignPerApplication"] = office.OneDesignPerApplication,
            },
            ["status"] = new JsonObject
            {
                ["lifecycle"] = lifecycle,
                ["stageCode"] = stage?.Code,
                ["closedReasonCode"] = closedReason?.Code,
                ["closedReasonContinued"] = closed ? closedReason?.ContinuedInLaterFilings : null,
                ["st27State"] = IpFactCodes.St27State(closed && closedReason?.St27State is not null ? closedReason.St27State : stage?.St27State),
            },
            ["dates"] = new JsonObject
            {
                ["filing"] = Date(filing.Date),
                ["earliestPriority"] = Date(earliestPriority),
                ["publication"] = Date(right.PublicationDate),
                ["grant"] = Date(right.GrantDate),
                ["allowance"] = Date(right.AllowanceDate),
                // 1.4.0: only on the PCT national or regional phase routes, and never a fallback to the filing date.
                ["nationalPhaseEntry"] = Date(nationalPhase ? right.NationalPhaseEntryDate : null),
                ["registration"] = Date(right.RegistrationDate),
                ["designation"] = Date(right.DesignationDate),
                ["expiry"] = Date(right.ExpiryDate),
                ["nextRenewal"] = Date(world.NextRenewalUnavailable ? null : right.NextRenewalDate),
            },
            ["entitySize"] = IpFactCodes.EntitySize(right.EntitySize),
            ["markForm"] = IpFactCodes.MarkForm(right.MarkForm),
            ["kindOfMark"] = IpFactCodes.KindOfMark(right.KindOfMark),
            ["language"] = Text(right.Language),
            ["claimsCount"] = right.ClaimsCount,
            ["classes"] = new JsonArray(world.Classes
                .OrderBy(c => c.NiceClass ?? int.MaxValue).ThenBy(c => c.Id)
                .Select(c => (JsonNode)new JsonObject
                {
                    ["classId"] = Id(c.Id),
                    ["niceClass"] = c.NiceClass,
                    ["niceEdition"] = Text(c.NiceEdition),
                    ["filingBasisCode"] = IpFactCodes.FilingBasis(c.FilingBasis),
                    ["statusCode"] = IpFactCodes.ClassStatus(c.Status),
                    ["firstUseDate"] = Date(c.FirstUseDate),
                    ["firstUseInCommerceDate"] = Date(c.FirstUseInCommerceDate),
                }).ToArray()),
            ["designItems"] = new JsonArray(world.DesignItems
                .OrderBy(d => d.ItemNumber ?? int.MaxValue).ThenBy(d => d.Id)
                .Select(d => (JsonNode)new JsonObject
                {
                    ["designItemId"] = Id(d.Id),
                    ["itemNumber"] = d.ItemNumber,
                    ["locarnoClass"] = Text(d.LocarnoClass),
                    ["statusCode"] = IpFactCodes.DesignItemStatus(d.Status),
                }).ToArray()),
            ["parent"] = parent is null ? null : ParentOf(world, parent),
            ["parentChain"] = ParentChain(world),
            ["designations"] = Designations(world),
            ["links"] = world.LinksPending ? new JsonArray() : links,
            ["parties"] = new JsonObject
            {
                ["currentOwnership"] = Owners(world, asOfDate),
                ["annuityProviderId"] = Id(right.AnnuityProviderId),
            },
            ["family"] = family is null ? null : new JsonObject
            {
                ["id"] = Id(family.Id),
                ["firstFilingRightId"] = Id(family.FirstFilingRightId),
                ["earliestPriorityDate"] = Date(family.EarliestPriorityDate),
                ["clientId"] = Id(family.ClientId),
            },
            ["numbers"] = new JsonObject
            {
                ["applicationNormalised"] = Text(right.ApplicationNumberNorm),
                ["publicationNormalised"] = Text(right.PublicationNumberNorm),
                ["registrationNormalised"] = Text(right.RegistrationNumberNorm),
                ["internationalNormalised"] = Text(right.InternationalNumberNorm),
                ["identityNumber"] = Text(right.IdentityNumberNorm),
                ["identityDiscriminator"] = Text(right.IdentityDiscriminator) ?? "BASE",
            },
            ["planning"] = new JsonObject
            {
                ["approvedByKind"] = right.ApprovedByUserId is not null ? "USER" : right.ApprovedByContactId is not null ? "CONTACT" : null,
                ["approvedById"] = Id(right.ApprovedByUserId ?? right.ApprovedByContactId),
                ["approvedOn"] = Date(right.ApprovedOn),
                ["filingBatchId"] = Text(right.FilingBatchId),
                ["targetFilingDate"] = Date(right.TargetFilingDate),
            },
            ["renewalInstruction"] = InstructionOf(world),
            ["renewalScope"] = RenewalScopeNode(world),
            ["priorityClaim"] = new JsonObject { ["code"] = priorityClaim.Code },
        };

        // Contract 1.11.0: left out when there is none.
        if (filing.Basis is { } basis)
            doc["dates"]!["filingBasis"] = basis;

        var unavailable = new JsonArray();
        if (world.LinksPending)
        {
            unavailable.Add("links");
            unavailable.Add("dates.earliestPriority");
        }

        // Left out, never null: null is "no renewal row", from which a plan is made.
        var reinstatement = world.ReinstatementOf(right.Id);
        if (world.ReadableHistoryOf(right.Id) is { } history)
            doc["renewal"] = Renewal(history, reinstatement as IpLastingReinstatement.Found);
        else
            unavailable.Add("renewal");
        if (world.NextRenewalUnavailable)
            unavailable.Add("dates.nextRenewal");
        if (reinstatement is IpLastingReinstatement.NotTrusted)
            unavailable.Add(ReinstatementPath);
        if (parent is not null && world.ReadableHistoryOf(parent.Id) is null)
        {
            unavailable.Add("parent.lastPaidPeriod");
            unavailable.Add("parent.lastPaidOn");
        }

        if (priorityClaim.Unavailable)
            unavailable.Add("priorityClaim");

        doc["linksPending"] = world.LinksPending;
        if (unavailable.Count > 0)
            doc["unavailableFacts"] = unavailable;

        return doc;
    }

    /// <summary>The document as the immutable JSON element the engine's port answers with.</summary>
    internal static JsonElement ToElement(JsonObject document) => JsonSerializer.SerializeToElement(document);

    // ── Sections ────────────────────────────────────────────────────────────────────────────────

    private static string? ReferenceRelease(IpFactWorld world)
    {
        // The content version of the reference rows the document used, in one stable string; null when none carries a version.
        var versions = world.FilingTypes.Values.Select(r => r.ContentVersion)
            .Concat(world.Stages.Values.Select(r => r.ContentVersion))
            .Concat(world.ClosedReasons.Values.Select(r => r.ContentVersion))
            .Concat(world.LinkTypes.Values.Select(r => r.ContentVersion))
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v!.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(v => v, StringComparer.Ordinal)
            .ToList();
        return versions.Count == 0 ? null : string.Join("+", versions);
    }

    private static JsonObject ParentOf(IpFactWorld world, IpFactRight parent)
    {
        var ft = parent.FilingTypeId is { } ftId ? world.FilingTypes.GetValueOrDefault(ftId) : null;
        var office = parent.OfficeId is { } oId ? world.Offices.GetValueOrDefault(oId) : null;
        var stage = parent.StageId is { } sId ? world.Stages.GetValueOrDefault(sId) : null;
        var facts = new JsonObject
        {
            ["rightId"] = Id(parent.Id),
            ["filingTypeCode"] = ft?.Code,
            ["routeCode"] = IpFactCodes.Route(ft?.Route),
            ["officeSt3Code"] = office?.St3Code,
            ["lifecycle"] = IpFactCodes.Lifecycle(parent.Lifecycle ?? stage?.Lifecycle),
            ["stageCode"] = stage?.Code,
            ["dates"] = new JsonObject
            {
                ["filing"] = Date(FilingDateOf(world, parent).Date),
                ["earliestPriority"] = Date(EarliestPriority(world, parent.Id)),
                ["publication"] = Date(parent.PublicationDate),
                ["grant"] = Date(parent.GrantDate),
                ["registration"] = Date(parent.RegistrationDate),
            },
        };

        // Left out when the parent's history cannot be read (Build names both).
        if (world.ReadableHistoryOf(parent.Id) is { } history)
        {
            var (lastPaidPeriod, lastPaidOn) = LastPaid(history);
            facts["lastPaidPeriod"] = lastPaidPeriod;
            facts["lastPaidOn"] = Date(lastPaidOn);
        }

        return facts;
    }

    /// <summary>The procedural ancestors, nearest first (contract 1.3.0, G-3). A cycle or an unreadable ancestor ends the chain.</summary>
    private static JsonArray ParentChain(IpFactWorld world)
    {
        var chain = new JsonArray();
        var seen = new HashSet<Guid> { world.Subject.Id };
        var next = world.Subject.ParentId;
        while (next is { } id && chain.Count < MaxChainDepth && seen.Add(id) && world.Rights.TryGetValue(id, out var ancestor))
        {
            var ft = ancestor.FilingTypeId is { } ftId ? world.FilingTypes.GetValueOrDefault(ftId) : null;
            var office = ancestor.OfficeId is { } oId ? world.Offices.GetValueOrDefault(oId) : null;
            chain.Add(new JsonObject
            {
                ["rightId"] = Id(ancestor.Id),
                ["filingTypeCode"] = ft?.Code,
                ["officeSt3Code"] = office?.St3Code,
                ["filingDate"] = Date(FilingDateOf(world, ancestor).Date),
            });
            next = ancestor.ParentId;
        }

        return chain;
    }

    /// <summary>The child rights of an international registration: children on a Madrid or Hague designation route.</summary>
    private static JsonArray Designations(IpFactWorld world)
    {
        var rows = new List<(IpFactRight Right, IpFactFilingType? Type)>();
        foreach (var child in world.Children)
        {
            var ft = child.FilingTypeId is { } ftId ? world.FilingTypes.GetValueOrDefault(ftId) : null;
            if (IpFactCodes.Route(ft?.Route) is "MADRID_DESIGNATION" or "HAGUE_DESIGNATION")
                rows.Add((child, ft));
        }

        return new JsonArray(rows
            .OrderBy(r => r.Right.DesignationDate ?? DateOnly.MaxValue).ThenBy(r => r.Right.Id)
            .Select(r =>
            {
                var office = r.Right.OfficeId is { } oId ? world.Offices.GetValueOrDefault(oId) : null;
                var stage = r.Right.StageId is { } sId ? world.Stages.GetValueOrDefault(sId) : null;
                return (JsonNode)new JsonObject
                {
                    ["rightId"] = Id(r.Right.Id),
                    ["officeSt3Code"] = office?.St3Code,
                    ["filingTypeCode"] = r.Type?.Code,
                    ["designationDate"] = Date(r.Right.DesignationDate),
                    ["lifecycle"] = IpFactCodes.Lifecycle(r.Right.Lifecycle ?? stage?.Lifecycle),
                };
            }).ToArray());
    }

    private static JsonArray LinksOf(IpFactWorld world)
    {
        var subject = world.Subject.Id;
        var rows = new List<(string Direction, string? Type, IpFactLink Link, JsonObject Node)>();
        foreach (var link in world.Links.Where(l => l.FromRightId == subject || l.ToRightId == subject))
        {
            var outgoing = link.FromRightId == subject;
            var type = link.LinkTypeId is { } tId ? world.LinkTypes.GetValueOrDefault(tId) : null;
            var otherId = outgoing ? link.ToRightId : link.FromRightId;
            var other = otherId is { } oid ? world.Rights.GetValueOrDefault(oid) : null;
            var otherType = other?.FilingTypeId is { } ftId ? world.FilingTypes.GetValueOrDefault(ftId) : null;
            var hasOutside = outgoing && link.ToRightId is null
                             && (link.OutsideOfficeId is not null || link.OutsideNumberNorm is not null || link.OutsideDate is not null);
            var outsideOffice = link.OutsideOfficeId is { } ooId ? world.Offices.GetValueOrDefault(ooId) : null;
            var node = new JsonObject
            {
                ["linkId"] = Id(link.Id),
                ["direction"] = outgoing ? "OUTGOING" : "INCOMING",
                ["linkTypeCode"] = type?.Code,
                ["flags"] = new JsonObject
                {
                    ["affectsTerm"] = type?.AffectsTerm ?? false,
                    ["affectsFilingDeadline"] = type?.AffectsFilingDeadline ?? false,
                    ["inheritsDatesFromParent"] = type?.InheritsDatesFromParent ?? false,
                    ["renewalHandledAtParent"] = type?.RenewalHandledAtParent ?? false,
                },
                ["otherRightId"] = Id(otherId),
                ["otherFilingTypeCode"] = otherType?.Code,
                ["outside"] = hasOutside
                    ? new JsonObject
                    {
                        ["officeSt3Code"] = outsideOffice?.St3Code,
                        ["applicationNumberNormalised"] = Text(link.OutsideNumberNorm),
                        ["date"] = Date(link.OutsideDate),
                    }
                    : null,
                ["date"] = Date(LinkDate(world, link, outgoing)),
                ["claimed"] = link.Claimed,
            };
            rows.Add((outgoing ? "0" : "1", type?.Code, link, node));
        }

        return new JsonArray(rows
            .OrderBy(r => r.Direction, StringComparer.Ordinal)
            .ThenBy(r => r.Type, StringComparer.Ordinal)
            .ThenBy(r => r.Link.Id)
            .Select(r => (JsonNode)r.Node).ToArray());
    }

    /// <summary>The filing date of a right the document shows, as <see cref="IpFilingDateFact"/> judges it (contract 1.12.0).</summary>
    private static IpFilingDate FilingDateOf(IpFactWorld world, IpFactRight right)
    {
        var parent = right.ParentId is { } id ? world.Rights.GetValueOrDefault(id) ?? world.FilingDateParents.Rights.GetValueOrDefault(id) : null;
        return IpFilingDateFact.Judge(right, TypeOf(right), parent, parent is null ? null : TypeOf(parent), world.ReadAsApplication);

        IpFactFilingType? TypeOf(IpFactRight of) =>
            of.FilingTypeId is { } typeId ? world.FilingTypes.GetValueOrDefault(typeId) ?? world.FilingDateParents.FilingTypes.GetValueOrDefault(typeId) : null;
    }

    /// <summary>The claimed date of a link: the other right's filing date, or the outside target's date (contract 1.10).</summary>
    private static DateOnly? LinkDate(IpFactWorld world, IpFactLink link, bool outgoing)
    {
        var otherId = outgoing ? link.ToRightId : link.FromRightId;
        if (otherId is { } id)
            return world.Rights.GetValueOrDefault(id) is { } other ? FilingDateOf(world, other).Date : null;
        return outgoing ? link.OutsideDate : null;
    }

    /// <summary>
    /// The earliest date over the right's OUTGOING claimed priority and benefit links (contract 1.5), null with no claim. Never falls
    /// back to the filing date.
    /// </summary>
    private static DateOnly? EarliestPriority(IpFactWorld world, Guid rightId)
    {
        DateOnly? earliest = null;
        foreach (var link in IpFactAssembly.PriorityClaimLinks(rightId, world.Links, world.LinkTypes))
        {
            if (LinkDate(world, link, outgoing: true) is { } date && (earliest is null || date < earliest))
                earliest = date;
        }

        return earliest;
    }

    /// <summary>Whether the document's right claims priority (contract 1.14.0), and whether that is named as unavailable. No right that answers is null, not named.</summary>
    private static (string? Code, bool Unavailable) PriorityClaimOf(IpFactWorld world)
    {
        if (IpFactAssembly.PriorityClaimRight(world.Subject, world.Rights, world.FilingTypes) is not { } id)
            return (null, false);
        var ofSubject = id == world.Subject.Id;
        return IpFactCodes.PriorityClaimOf(
            (ofSubject ? world.Subject : world.Rights[id]).PriorityClaim,
            hasClaimedLink: world.PriorityClaimLinks.Count > 0 || IpFactAssembly.PriorityClaimLinks(id, world.Links, world.LinkTypes).Count > 0,
            linksPending: ofSubject ? world.LinksPending : world.PriorityClaimLinksPending);
    }

    private static JsonArray Owners(IpFactWorld world, DateOnly asOf)
    {
        var effective = IpOwnership.CurrentOwners(world.FamilyOwnership, world.RightOwnership, asOf);
        return new JsonArray(effective.Select(e => (JsonNode)new JsonObject
        {
            ["ownershipId"] = Id(e.Row.Id),
            ["role"] = IpFactCodes.OwnershipRole(e.Row.Role),
            ["partyKind"] = e.Row.OrganizationId is not null ? "ORGANIZATION" : e.Row.ContactId is not null ? "CONTACT" : null,
            ["partyId"] = Id(e.Row.OrganizationId ?? e.Row.ContactId),
            ["share"] = e.Row.Share,
            ["fromDate"] = Date(e.Row.FromDate),
            ["recordedAtOfficeDate"] = Date(e.Row.RecordedAtOfficeDate),
            ["inherited"] = e.Inherited,
        }).ToArray());
    }

    /// <summary>
    /// The document's <c>renewalInstruction</c>: the levels as stored (<see cref="InstructionNode"/>) and, on the top object only, <c>endedBy</c>
    /// (contract 1.13.0, §1.12), the parent or family level that ends the look-up. The member is left out when no such level does.
    /// </summary>
    private static JsonObject InstructionOf(IpFactWorld world)
    {
        var levels = InstructionLevelsOf(world);
        var node = InstructionNode(IpFactCodes.InstructionChain(levels));
        if (IpFactCodes.InstructionEnd(levels) is { } end && InstructionWalk.RelatedLevelThatEnds(end.Source, end.FromPeriod) is { } endedBy)
            node["endedBy"] = endedBy;
        return node;
    }

    /// <summary>
    /// Contract 1.6.0, §1.12 (task 064c-1): the standing instruction as <see cref="IpFactCodes.InstructionChain"/> resolves it, the SAME resolver W5 uses.
    /// The top is the first level (right, procedural parent, family) that holds an instruction, as in 1.5.0. <c>belowFromPeriod</c> is what resolves
    /// for the periods before its from-period, nested at most <see cref="IpFactCodes.MaxInstructionDepth"/> levels. Every level has the same members;
    /// <c>serviceStartDate</c> is the date of the level that supplied that <c>code</c>.
    /// </summary>
    private static JsonObject InstructionNode(IpInstructionChain c) => new()
    {
        ["code"] = c.Code,
        ["source"] = c.Source,
        ["fromPeriod"] = c.FromPeriod,
        ["serviceStartDate"] = Date(c.ServiceStartDate),
        ["belowFromPeriod"] = c.BelowFromPeriod is { } below ? InstructionNode(below) : null,
    };

    /// <summary>The instruction levels of the document's right, in resolution order: what the document gives, and what its reader logs about them.</summary>
    internal static IReadOnlyList<IpInstructionLevel> InstructionLevelsOf(IpFactWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        var right = world.Subject;
        var parent = right.ParentId is { } parentId ? world.Rights.GetValueOrDefault(parentId) : null;
        var family = right.FamilyId is { } familyId ? world.Families.GetValueOrDefault(familyId) : null;
        return
        [
            new(IpFactCodes.InstructionSourceRight, right.RenewalInstruction, right.RenewalInstructionFromPeriod, right.RenewalServiceStartDate),
            new(IpFactCodes.InstructionSourceParent, parent?.RenewalInstruction, parent?.RenewalInstructionFromPeriod, parent?.RenewalServiceStartDate),
            new(IpFactCodes.InstructionSourceFamily, family?.RenewalInstruction, family?.RenewalInstructionFromPeriod, family?.RenewalServiceStartDate),
        ];
    }

    /// <summary>
    /// Task 064h (contract 1.5.0, 1.12): the resolved provider scope, <c>{ code, source }</c>, from THE one helper W3 and W5 use
    /// (<see cref="IpFactCodes.ResolveRenewalScope"/>): the right's own value, else its family's, else Engine-managed (<c>DEFAULT</c>). An option
    /// value this code does not know is <c>UNKNOWN</c> (contract 1.8.0), with the level that holds it.
    /// </summary>
    private static JsonObject RenewalScopeNode(IpFactWorld world)
    {
        var (code, source) = RenewalScopeOf(world);
        return new JsonObject { ["code"] = code, ["source"] = source };
    }

    /// <summary>The provider scope of the document's right as resolved: what the document gives, and what its reader logs about it.</summary>
    internal static (string Code, string Source) RenewalScopeOf(IpFactWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        var right = world.Subject.RenewalScope;
        var family = world.Subject.FamilyId is { } familyId ? world.Families.GetValueOrDefault(familyId)?.RenewalScope : null;
        return (IpFactCodes.RenewalScopeCode(IpFactCodes.ResolveRenewalScope(right, family)),
            right is not null ? "RIGHT" : family is not null ? "FAMILY" : "DEFAULT");
    }

    /// <summary>The right's own renewal state (contract 1.3.0), of the series that renews the right as a whole: a design item's rows change nothing
    /// here. Null when no row of it counts and the right has no reinstatement.</summary>
    private static JsonObject? Renewal(IpRenewalJudgedHistory<IpFactRenewal>.Readable history, IpLastingReinstatement.Found? reinstatement)
    {
        if (history.Series(designItemId: null).Count == 0 && reinstatement is null)
            return null;
        // Task 063: a recorded block counts through the periods it covers.
        var (lastPaid, paidOn) = LastPaid(history);
        var facts = new JsonObject
        {
            ["lastRecordedPeriod"] = IpRenewalHistory.LastRecordedPeriod(history, designItemId: null),
            ["lastPaidPeriod"] = lastPaid,
            ["lastPaidOn"] = Date(paidOn),
            ["openPeriodNumber"] = IpRenewalHistory.OpenPeriod(history, designItemId: null),
        };

        // Contract 1.10.0: left out when there is none.
        if (IpRenewalHistory.LastNotPayablePeriod(history, designItemId: null) is { } lastNotPayable)
            facts["lastNotPayablePeriod"] = lastNotPayable;

        // Contract 1.9.0: left out when there is none.
        if (reinstatement is { RecordId: var recordId, Facts: var stated, SkippedThroughPeriod: var limit })
        {
            facts["reinstatement"] = new JsonObject
            {
                ["recordId"] = Id(recordId),
                ["reinstatedOn"] = Date(stated.Answers.ReinstatedOn),
                ["lapsedPeriod"] = stated.Answers.LapsedPeriod,
                ["lapsedPeriodOpen"] = stated.LapsedPeriodOpen,
                ["hasDesignItemRows"] = stated.HasDesignItemRows,
                ["skippedThroughPeriod"] = limit,
            };
        }

        return facts;
    }

    /// <summary>
    /// The highest period a row with outcome paid or paid by another channel covers, and that row's paid date. uac-r2 pass 1 F1 (task 063):
    /// a paid block (periods 3 to 5) is paid through 5, the same count as <c>lastRecordedPeriod</c>, so the planner never reads the block's
    /// first term as "paid below recorded" (an abandon) and stops the series.
    /// </summary>
    private static (int? Period, DateOnly? PaidOn) LastPaid(IpRenewalJudgedHistory<IpFactRenewal>.Readable history) =>
        IpRenewalHistory.LastPaid(history, designItemId: null, r => r.PaidOn) is { } paid ? (paid.Period, paid.Row.PaidOn) : (null, null);

    // ── Wire helpers ────────────────────────────────────────────────────────────────────────────

    private static string? Id(Guid? id) => id is { } g && g != Guid.Empty ? g.ToString("D").ToLowerInvariant() : null;

    private static string? Date(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static JsonArray Strings(IEnumerable<string> values) => new(values.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray());
}

// ── Input rows: the columns the read model reads, by value (no Entity, no caller) ─────────────────────────────────────

/// <summary>The column values of one <c>sprk_ipright</c> row. Choice columns hold the stored option value.</summary>
internal sealed record IpFactRight
{
    public required Guid Id { get; init; }
    public Guid? FamilyId { get; init; }
    public Guid? ParentId { get; init; }
    public Guid? FilingTypeId { get; init; }
    public Guid? OfficeId { get; init; }
    public Guid? StageId { get; init; }
    public Guid? ClosedReasonId { get; init; }
    public long? Lifecycle { get; init; }
    public DateOnly? FilingDate { get; init; }
    public DateOnly? PublicationDate { get; init; }
    public DateOnly? GrantDate { get; init; }
    public DateOnly? AllowanceDate { get; init; }
    public DateOnly? NationalPhaseEntryDate { get; init; }
    public DateOnly? RegistrationDate { get; init; }
    public DateOnly? DesignationDate { get; init; }
    public DateOnly? ExpiryDate { get; init; }
    public DateOnly? NextRenewalDate { get; init; }
    public long? EntitySize { get; init; }
    public long? MarkForm { get; init; }
    public long? KindOfMark { get; init; }
    public string? Language { get; init; }
    public int? ClaimsCount { get; init; }
    public string? ApplicationNumberNorm { get; init; }
    public string? PublicationNumberNorm { get; init; }
    public string? RegistrationNumberNorm { get; init; }
    public string? InternationalNumberNorm { get; init; }
    public string? IdentityNumberNorm { get; init; }
    public string? IdentityDiscriminator { get; init; }
    public Guid? AnnuityProviderId { get; init; }
    public Guid? ApprovedByUserId { get; init; }
    public Guid? ApprovedByContactId { get; init; }
    public DateOnly? ApprovedOn { get; init; }
    public string? FilingBatchId { get; init; }
    public DateOnly? TargetFilingDate { get; init; }
    public long? RenewalInstruction { get; init; }
    public int? RenewalInstructionFromPeriod { get; init; }
    public DateOnly? RenewalServiceStartDate { get; init; }

    /// <summary>Task 064h: <c>sprk_renewalscope</c> (Engine-managed, Monitor only, Off); null when the right sets none.</summary>
    public long? RenewalScope { get; init; }

    /// <summary><c>sprk_priorityclaim</c>: what is stated about a claim to an earlier filing date; null when nothing is.</summary>
    public long? PriorityClaim { get; init; }
}

/// <summary>The columns of one <c>sprk_ipfamily</c> row the document reads.</summary>
internal sealed record IpFactFamily(
    Guid Id, long? IpType, Guid? FirstFilingRightId, DateOnly? EarliestPriorityDate, Guid? ClientId,
    long? RenewalInstruction, int? RenewalInstructionFromPeriod, DateOnly? RenewalServiceStartDate, long? RenewalScope = null);

/// <summary>One level a renewal instruction can sit on (<see cref="IpFactCodes.InstructionFor"/>): its source code, the instruction option value, the
/// from-period and the renewal service start date the level holds (each level has its own).</summary>
internal sealed record IpInstructionLevel(string Source, long? Instruction, int? FromPeriod, DateOnly? ServiceStartDate);

/// <summary>The instruction that resolves for one period: the code, the level that supplied it (<c>DEFAULT</c> when none) and that level's from-period
/// and service start date.</summary>
internal sealed record IpInstructionAt(string Code, string Source, int? FromPeriod, DateOnly? ServiceStartDate);

/// <summary>One node of the fact document's resolution (<see cref="IpFactCodes.InstructionChain"/>): a level (with its own
/// service start date), and what the periods before its from-period resolve to.</summary>
internal sealed record IpInstructionChain(string Code, string Source, int? FromPeriod, DateOnly? ServiceStartDate, IpInstructionChain? BelowFromPeriod);

/// <summary>A <c>sprk_ipfilingtype_ref</c> row: its code and the hidden route, kind and subtype choices.</summary>
internal sealed record IpFactFilingType(Guid Id, string? Code, long? Route, long? FilingKind, long? Subtype, long? IpType, string? ContentVersion);

/// <summary>A <c>sprk_countryregion_ref</c> row. <see cref="Treaties"/> holds the contract codes of the treaty flags that are Yes.</summary>
internal sealed record IpFactOffice(
    Guid Id, string? St3Code, long? Kind, IReadOnlyList<string> Treaties, bool OneClassPerApplication, int? MaxClassesPerApplication,
    bool OneDesignPerApplication);

/// <summary>A <c>sprk_ipstage_ref</c> row.</summary>
internal sealed record IpFactStage(Guid Id, string? Code, long? Lifecycle, long? St27State, string? ContentVersion);

/// <summary>A <c>sprk_ipclosedreason_ref</c> row.</summary>
internal sealed record IpFactClosedReason(Guid Id, string? Code, bool? ContinuedInLaterFilings, long? St27State, string? ContentVersion);

/// <summary>A <c>sprk_iplinktype_ref</c> row with its four flags.</summary>
internal sealed record IpFactLinkType(
    Guid Id, string? Code, bool AffectsTerm, bool AffectsFilingDeadline, bool InheritsDatesFromParent, bool RenewalHandledAtParent,
    string? ContentVersion);

/// <summary>A <c>sprk_iprightlink</c> row: the to-right is empty for an outside target.</summary>
internal sealed record IpFactLink(
    Guid Id, Guid? FromRightId, Guid? ToRightId, Guid? LinkTypeId, bool Claimed, Guid? OutsideOfficeId, string? OutsideNumberNorm,
    DateOnly? OutsideDate);

/// <summary>A <c>sprk_iptrademarkclass</c> row.</summary>
internal sealed record IpFactClass(
    Guid Id, int? NiceClass, string? NiceEdition, long? FilingBasis, long? Status, DateOnly? FirstUseDate, DateOnly? FirstUseInCommerceDate);

/// <summary>A <c>sprk_ipdesignitem</c> row.</summary>
internal sealed record IpFactDesignItem(Guid Id, int? ItemNumber, string? LocarnoClass, long? Status);

/// <summary>
/// A <c>sprk_iprenewal</c> row (period, outcome choice value, paid date and, task 063, <c>sprk_periodscovered</c>: null reads as 1). Task 063
/// (uac-r2 pass 1 F2): the row id, its creator and its stored right, design item and period decide whether it counts (<see cref="IpRenewalHistory"/>).
/// </summary>
internal sealed record IpFactRenewal(Guid? RightId, int? PeriodNumber, long? Outcome, DateOnly? PaidOn, int? PeriodsCovered = null) : IIpRenewalHistoryRow
{
    /// <summary>The row id (<c>sprk_iprenewalid</c>).</summary>
    public Guid Id { get; init; }

    /// <summary><c>sprk_designitemid</c>.</summary>
    public Guid? DesignItemId { get; init; }

    /// <summary><c>createdby</c>.</summary>
    public Guid? CreatedBy { get; init; }

    /// <summary><c>createdonbehalfby</c>.</summary>
    public Guid? CreatedOnBehalfBy { get; init; }
}

/// <summary>
/// The parents read only to judge a filing date (<see cref="IpFilingDateFact"/>), by id, with the filing types only they name. They are not in the document.
/// For a person: only those that person may read.
/// </summary>
internal sealed record IpFactFilingDateParents(IReadOnlyDictionary<Guid, IpFactRight> Rights, IReadOnlyDictionary<Guid, IpFactFilingType> FilingTypes)
{
    internal static readonly IpFactFilingDateParents None = new(new Dictionary<Guid, IpFactRight>(), new Dictionary<Guid, IpFactFilingType>());
}

/// <summary>
/// Everything the document of <see cref="Subject"/> is built from. <see cref="Rights"/> holds the subject, its procedural ancestors and the
/// other ends of its links; <see cref="Children"/> are the rights whose parent is the subject. The reference dictionaries are keyed by row id.
/// </summary>
internal sealed class IpFactWorld
{
    public required IpFactRight Subject { get; init; }

    /// <summary>Whether the application reads (the engine's run); false for a person. It decides what a filing date may say about its parent.</summary>
    public required bool ReadAsApplication { get; init; }

    public IReadOnlyDictionary<Guid, IpFactRight> Rights { get; init; } = new Dictionary<Guid, IpFactRight>();

    public IReadOnlyList<IpFactRight> Children { get; init; } = [];

    /// <summary>The parents of <see cref="Rights"/> that are read only to judge a filing date. Never part of the document.</summary>
    public IpFactFilingDateParents FilingDateParents { get; init; } = IpFactFilingDateParents.None;

    public IReadOnlyDictionary<Guid, IpFactFamily> Families { get; init; } = new Dictionary<Guid, IpFactFamily>();

    public IReadOnlyDictionary<Guid, IpFactFilingType> FilingTypes { get; init; } = new Dictionary<Guid, IpFactFilingType>();

    public IReadOnlyDictionary<Guid, IpFactOffice> Offices { get; init; } = new Dictionary<Guid, IpFactOffice>();

    public IReadOnlyDictionary<Guid, IpFactStage> Stages { get; init; } = new Dictionary<Guid, IpFactStage>();

    public IReadOnlyDictionary<Guid, IpFactClosedReason> ClosedReasons { get; init; } = new Dictionary<Guid, IpFactClosedReason>();

    public IReadOnlyDictionary<Guid, IpFactLinkType> LinkTypes { get; init; } = new Dictionary<Guid, IpFactLinkType>();

    /// <summary>The links the caller may see: every link whose from-end is the subject or its parent, and every link into the subject.</summary>
    public IReadOnlyList<IpFactLink> Links { get; init; } = [];

    public IReadOnlyList<IpFactClass> Classes { get; init; } = [];

    public IReadOnlyList<IpFactDesignItem> DesignItems { get; init; } = [];

    /// <summary>The judged renewal history (<see cref="IpRenewalHistory.Judge{T}"/>) of the subject and of its procedural parent, by right.</summary>
    public required IReadOnlyDictionary<Guid, IpRenewalJudgedHistory<IpFactRenewal>> RenewalHistories { get; init; }

    /// <summary>Whether the subject's next renewal date cannot be given to this reader. Never for a background run.</summary>
    public bool NextRenewalUnavailable { get; init; }

    /// <summary>The lasting reinstatement (<see cref="IpReinstatementReader"/>) of the same rights.</summary>
    public required IReadOnlyDictionary<Guid, IpLastingReinstatement> Reinstatements { get; init; }

    public IReadOnlyList<IpOwnership.OwnershipRow> FamilyOwnership { get; init; } = [];

    public IReadOnlyList<IpOwnership.OwnershipRow> RightOwnership { get; init; } = [];

    /// <summary>Whether the wizard run that created the subject has not completed its links (task 037b run row).</summary>
    public bool LinksPending { get; init; }

    /// <summary>The claimed priority links this reader may see of the right that answers <c>priorityClaim</c>, when that is neither the subject nor its parent. They serve that fact
    /// only: they are not in <see cref="Links"/>, and their other ends are not in <see cref="Rights"/>.</summary>
    public IReadOnlyList<IpFactLink> PriorityClaimLinks { get; init; } = [];

    /// <summary>Whether the links of the right that answers <c>priorityClaim</c>, when that is not the subject, are not all written, by that right's own wizard run. Read only when
    /// it changes the answer (<see cref="IpFactAssembly.PriorityClaimRunRight"/>).</summary>
    public bool PriorityClaimLinksPending { get; init; }

    /// <summary>The lasting reinstatement of <paramref name="rightId"/>. One that was not asked for throws: it is not "none".</summary>
    internal IpLastingReinstatement ReinstatementOf(Guid rightId) =>
        Reinstatements.TryGetValue(rightId, out var reinstatement)
            ? reinstatement
            : throw new InvalidOperationException("The reinstatement of a right in the document was not read.");

    /// <summary>The history of <paramref name="rightId"/>; null when it cannot be read, because of its rows. One that was not asked for throws: it is not
    /// an empty history.</summary>
    internal IpRenewalJudgedHistory<IpFactRenewal>.Readable? ReadableHistoryOf(Guid rightId) =>
        RenewalHistories.TryGetValue(rightId, out var history)
            ? history as IpRenewalJudgedHistory<IpFactRenewal>.Readable
            : throw new InvalidOperationException("The renewal history of a right in the document was not read.");
}

/// <summary>The option-value to contract-code tables. An unknown value answers null: an unmapped choice is "unknown", never a guess.</summary>
internal static class IpFactCodes
{
    internal static string? IpType(long? v) => v switch
    {
        659490000 => "PATENT",
        659490001 => "UTILITY_MODEL",
        659490002 => "DESIGN",
        659490003 => "TRADEMARK",
        659490004 => "SPC",
        _ => null,
    };

    internal static string? Lifecycle(long? v) => v switch
    {
        659490000 => "PLANNED",
        659490001 => "PENDING",
        659490002 => "IN_FORCE",
        659490003 => "CLOSED",
        _ => null,
    };

    internal static string? St27State(long? v) => v switch
    {
        659490000 => "ACTIVE",
        659490001 => "NOT_ACTIVE",
        659490002 => "TERMINATED",
        659490003 => "UNSPECIFIED",
        _ => null,
    };

    internal static string? Route(long? v) => v switch
    {
        659490000 => "NATIONAL",
        659490001 => "PCT_INTL",
        659490002 => "PCT_NATIONAL_PHASE",
        659490003 => "REGIONAL",
        659490004 => "REGIONAL_PCT_PHASE",
        659490005 => "UNITARY",
        659490006 => "VALIDATION",
        659490007 => "MADRID_IR",
        659490008 => "MADRID_DESIGNATION",
        659490009 => "HAGUE_IR",
        659490010 => "HAGUE_DESIGNATION",
        659490011 => "EU_WIDE",
        _ => null,
    };

    internal static string? FilingKind(long? v) => v switch
    {
        659490000 => "ORIGINAL",
        659490001 => "PROVISIONAL",
        659490002 => "CONTINUATION",
        659490003 => "CIP",
        659490004 => "DIVISIONAL",
        659490005 => "REISSUE",
        659490006 => "TRANSFORMATION",
        659490007 => "CONVERSION",
        659490008 => "RE_REGISTRATION",
        659490009 => "BRANCH_OFF",
        _ => null,
    };

    internal static string? Subtype(long? v) => v switch
    {
        659490000 => "UTILITY",
        659490001 => "PLANT",
        659490002 => "DESIGN_PATENT",
        659490003 => "UTILITY_MODEL",
        659490004 => "SPC",
        _ => null,
    };

    internal static string? OfficeKind(long? v) => v switch
    {
        100000000 => "NATIONAL",
        100000001 => "REGIONAL",
        100000002 => "INTERNATIONAL",
        _ => null,
    };

    internal static string? EntitySize(long? v) => v switch { 100000000 => "LARGE", 100000001 => "SMALL", 100000002 => "MICRO", _ => null };

    internal static string? KindOfMark(long? v) => v switch
    {
        100000000 => "INDIVIDUAL",
        100000001 => "COLLECTIVE",
        100000002 => "CERTIFICATION",
        _ => null,
    };

    internal static string? MarkForm(long? v) => v switch
    {
        100000000 => "WORD",
        100000001 => "FIGURATIVE",
        100000002 => "COMBINED",
        100000003 => "SHAPE_3D",
        100000004 => "COLOUR",
        100000005 => "SOUND",
        100000006 => "MOTION",
        100000007 => "MULTIMEDIA",
        100000008 => "HOLOGRAM",
        100000009 => "POSITION",
        100000010 => "PATTERN",
        _ => null,
    };

    internal const string PriorityClaimed = "CLAIMED";
    internal const string PriorityNotClaimed = "NONE";

    internal static string? PriorityClaim(long? v) => v switch { 100000000 => PriorityClaimed, 100000001 => PriorityNotClaimed, _ => null };

    /// <summary>
    /// The answer of the right that is asked whether priority is claimed (contract 1.14.0), and whether it is named as unavailable. A stated claim stands by itself. "None" that is stated
    /// beside a claimed link is not known. With nothing stated a claimed link is a claim, and no link is not known: it is named while the links are not all written.
    /// </summary>
    internal static (string? Code, bool Unavailable) PriorityClaimOf(long? stated, bool hasClaimedLink, bool linksPending) => (stated, PriorityClaim(stated)) switch
    {
        (null, _) => hasClaimedLink ? (PriorityClaimed, false) : (null, linksPending),
        (_, null) => (null, true),
        (_, PriorityNotClaimed) when hasClaimedLink => (null, false),
        (_, var code) => (code, false),
    };

    // The two link types that claim an earlier filing date.
    internal const string PriorityLinkType = "PRIORITY";
    internal const string UsProvisionalBenefitLinkType = "US_PROVISIONAL_BENEFIT";

    /// <summary>Whether a claimed link of this type claims an earlier filing date.</summary>
    internal static bool IsPriorityClaimLinkType(string? code) => code is PriorityLinkType or UsProvisionalBenefitLinkType;

    internal static string? OwnershipRole(long? v) => v switch { 100000000 => "APPLICANT", 100000001 => "OWNER", _ => null };

    internal static string? FilingBasis(long? v) => v switch
    {
        100000000 => "US-1A",
        100000001 => "US-1B",
        100000002 => "US-44D",
        100000003 => "US-44E",
        100000004 => "US-66A",
        _ => null,
    };

    internal static string? ClassStatus(long? v) => v switch
    {
        100000000 => "PENDING",
        100000001 => "REGISTERED",
        100000002 => "REFUSED",
        100000003 => "ABANDONED",
        100000004 => "SURRENDERED",
        100000005 => "CANCELLED",
        100000006 => "EXPIRED",
        _ => null,
    };

    internal static string? DesignItemStatus(long? v) => v switch
    {
        100000000 => "PENDING",
        100000001 => "REGISTERED",
        100000002 => "REFUSED",
        100000003 => "WITHDRAWN",
        100000004 => "SURRENDERED",
        100000005 => "CANCELLED",
        100000006 => "EXPIRED",
        _ => null,
    };

    internal static string? RenewalInstruction(long? v) => v switch
    {
        659490000 => "PAY_AUTO",
        659490001 => "ASK",
        659490002 => "DO_NOT_RENEW",
        659490003 => "PAID_OTHER_CHANNEL",
        _ => null,
    };

    // The three levels a renewal instruction can sit on, in the order they are resolved (contract 1.6.0, §1.12), and the answer when none holds one.
    internal const string InstructionSourceRight = InstructionWalk.Right;
    internal const string InstructionSourceParent = InstructionWalk.Parent;
    internal const string InstructionSourceFamily = InstructionWalk.Family;
    internal const string InstructionSourceDefault = "DEFAULT";

    /// <summary>The instruction a right resolves when no level holds one (<c>ASK</c>, source <c>DEFAULT</c>).</summary>
    internal const string InstructionDefaultCode = "ASK";

    /// <summary>
    /// The instruction of a level that holds an option value this code does not know (contract 1.7.0, §1.12). The level still holds an
    /// instruction and covers its periods; it decides nothing. Not <c>ASK</c>, so a reader can tell it from a real one.
    /// </summary>
    internal const string InstructionUnknownCode = "UNKNOWN";

    /// <summary>What the log says of a level that ends the look-up (<see cref="InstructionEnd"/>). Never a code of the document.</summary>
    internal const string InstructionEndedCode = "LOOKUP_ENDED";

    /// <summary>
    /// The most levels a resolution (and so the fact document's <c>belowFromPeriod</c> nesting) ever holds: right, procedural parent, family. A
    /// longer list is cut here, the same way for <see cref="InstructionFor"/> and <see cref="InstructionChain"/>.
    /// </summary>
    internal const int MaxInstructionDepth = 3;

    /// <summary>
    /// Task 064c-1 (contract 1.6.0, §1.12): THE one resolver of the standing renewal instruction for <paramref name="period"/>. The fact document,
    /// W5's standing derivation, and the governed set and W3's cross-check of the later 064c slices all call it; no other code resolves the levels.
    /// For period N it takes the first level, in the order given (right, procedural parent, family), that holds an instruction whose from-period is
    /// null (it applies to every period) or at most N. A level that holds an instruction with N before its from-period passes the period to
    /// the next level up. A level reached that ends the look-up (<see cref="InstructionWalk.EndsAt"/>, contract 1.13.0) is neither used nor passed. Then,
    /// and when no level qualifies, the answer is <c>ASK</c> (<c>DEFAULT</c>) with no from-period and no service start date. An unknown option value on a level is
    /// <see cref="InstructionUnknownCode"/> with that level's source, from-period and service start date (it holds an instruction; it decides nothing).
    /// </summary>
    internal static IpInstructionAt InstructionFor(IReadOnlyList<IpInstructionLevel> levels, int period)
    {
        return LookUp(levels, period) is { Level: { } level, Ends: false }
            ? new IpInstructionAt(InstructionCodeOf(level.Instruction), level.Source, level.FromPeriod, level.ServiceStartDate)
            : new IpInstructionAt(InstructionDefaultCode, InstructionSourceDefault, null, null);
    }

    /// <summary>
    /// The level that ends the look-up for <paramref name="period"/> (contract 1.13.0, §1.12), as <see cref="InstructionFor"/> walks it; null when none does.
    /// Without a period: the first level that ends it for any period, which is the one that ends it for the first.
    /// </summary>
    internal static IpInstructionLevel? InstructionEnd(IReadOnlyList<IpInstructionLevel> levels, int period = 1) =>
        LookUp(levels, period) is { Ends: true } end ? end.Level : null;

    /// <summary>The level where the look-up for <paramref name="period"/> stops, and whether it ends there or the level covers the period; no level when it
    /// passes them all.</summary>
    private static (IpInstructionLevel? Level, bool Ends) LookUp(IReadOnlyList<IpInstructionLevel> levels, int period)
    {
        foreach (var level in HoldingInstruction(levels))
        {
            if (InstructionWalk.EndsAt(level.Source, level.FromPeriod))
                return (level, true);
            if (level.FromPeriod is not { } from || period >= from)
                return (level, false);
        }

        return (null, false);
    }

    /// <summary>
    /// The fact document's reading of the same rule for every period at once (contract 1.6.0): the first level holding an instruction (whatever its
    /// from-period), and, when that level starts after period 1, <see cref="IpInstructionChain.BelowFromPeriod"/> built the same way from the
    /// levels above it. A level with no from-period, or from-period 1, applies to every period: nothing is below it (nor below a lower one), and the chain
    /// ends. Where the chain ends on a level that starts after period 1, the periods before it resolve <c>ASK</c> (<c>DEFAULT</c>) and the
    /// chain does not say so (the default is not a level). At most <see cref="MaxInstructionDepth"/> levels deep. Reading the chain at period
    /// N (the first node that covers N, unless a node reached before it ends the look-up, <see cref="InstructionWalk.EndsAt"/>; else ASK) is exactly
    /// <see cref="InstructionFor"/>: the chain holds every level as stored, also one that ends the look-up and the levels behind it.
    /// </summary>
    internal static IpInstructionChain InstructionChain(IReadOnlyList<IpInstructionLevel> levels)
    {
        var holders = HoldingInstruction(levels).ToList();
        IpInstructionChain? below = null;
        for (var i = holders.Count - 1; i >= 0; i--)
        {
            var h = holders[i];
            below = new IpInstructionChain(
                InstructionCodeOf(h.Instruction), h.Source, h.FromPeriod, h.ServiceStartDate, h.FromPeriod is > 1 ? below : null);
        }

        return below ?? new IpInstructionChain(InstructionDefaultCode, InstructionSourceDefault, null, null, null);
    }

    /// <summary>
    /// Whether the period <paramref name="at"/> was resolved for is due before the renewal service starts (contract 1.6.0, §1.12). The service start
    /// date is the one of the level that covers the period, which <see cref="InstructionFor"/> put on <paramref name="at"/>; the date itself is in
    /// service. A level with no service start date is never before it. With one and no due date the answer is true: the service is not shown to
    /// have started.
    /// </summary>
    internal static bool IsBeforeServiceStart(IpInstructionAt at, DateOnly? dueDate)
    {
        ArgumentNullException.ThrowIfNull(at);
        return at.ServiceStartDate is { } start && (dueDate is not { } due || due < start);
    }

    private static IEnumerable<IpInstructionLevel> HoldingInstruction(IReadOnlyList<IpInstructionLevel> levels)
    {
        ArgumentNullException.ThrowIfNull(levels);
        return levels.Where(l => l.Instruction is not null).Take(MaxInstructionDepth);
    }

    /// <summary>The code of a level that holds an instruction (<see cref="HoldingInstruction"/>).</summary>
    private static string InstructionCodeOf(long? value) => RenewalInstruction(value) ?? InstructionUnknownCode;

    // Renewal scope (global choice sprk_iprenewalscope, on sprk_ipright and sprk_ipfamily): Engine-managed, Monitor only, Off.
    internal const long RenewalScopeEngineManaged = 659490000;
    internal const long RenewalScopeMonitorOnly = 659490001;
    internal const long RenewalScopeOff = 659490002;

    /// <summary>What <see cref="ResolveRenewalScope"/> answers for an option value this code does not know. Never a stored value.</summary>
    internal const long RenewalScopeUnknown = -1;

    /// <summary>The contract code of <see cref="RenewalScopeUnknown"/> (1.8.0): the engine plans nothing and tells a person.</summary>
    internal const string RenewalScopeUnknownCode = "UNKNOWN";

    /// <summary>
    /// Task 064a (uac-r2 U8(b): ONE resolved value from one helper; owner O4): the renewal scope of a right, its own value over its family's,
    /// then Engine-managed. W5's standing path reads it now (owner O5); task 064c's fact document and W3's Off refusal are to read it here too.
    /// An option value this code does not know, at the level that decides, is <see cref="RenewalScopeUnknown"/>: it never falls through to the
    /// family, and nothing is written or decided on it.
    /// </summary>
    internal static long ResolveRenewalScope(long? right, long? family) => (right ?? family) switch
    {
        null => RenewalScopeEngineManaged,
        RenewalScopeEngineManaged => RenewalScopeEngineManaged,
        RenewalScopeMonitorOnly => RenewalScopeMonitorOnly,
        RenewalScopeOff => RenewalScopeOff,
        _ => RenewalScopeUnknown,
    };

    /// <summary>Task 064h: the contract code of a resolved renewal scope (<see cref="ResolveRenewalScope"/> returns one of the three known values, or unknown).</summary>
    internal static string RenewalScopeCode(long resolved) => resolved switch
    {
        RenewalScopeEngineManaged => "ENGINE_MANAGED",
        RenewalScopeMonitorOnly => "MONITOR_ONLY",
        RenewalScopeOff => "OFF",
        _ => RenewalScopeUnknownCode,
    };

    // Renewal outcome (sprk_iprenewal.sprk_outcome, local choice): Paid, Paid by another channel, Not payable, Abandoned, Cancelled, On hold.
    internal const long OutcomePaid = 100000000;
    internal const long OutcomePaidOtherChannel = 100000001;
    internal const long OutcomeNotPayable = 100000002;
    internal const long OutcomeAbandoned = 100000003;
    internal const long OutcomeCancelled = 100000004;
    internal const long OutcomeOnHold = 100000005;

    /// <summary>Contract code NOT_PAID: not in the schema yet, and <see cref="IsKnownOutcome"/> does not know it until every reader does.</summary>
    internal const long OutcomeNotPaid = 100000006;

    /// <summary>Paid or paid by another channel.</summary>
    internal static bool IsPaidOutcome(long? v) => v is OutcomePaid or OutcomePaidOtherChannel;

    /// <summary>A terminal outcome: the period is recorded (paid, paid by another channel, abandoned).</summary>
    internal static bool IsRecordedOutcome(long? v) => IsPaidOutcome(v) || v == OutcomeAbandoned;

    /// <summary>An open period: no outcome yet, or on hold. Not payable and cancelled periods are dead, not open.</summary>
    internal static bool IsOpenOutcome(long? v) => v is null or OutcomeOnHold;

    /// <summary>No outcome yet, or one of the six option values above that the schema holds (not Not paid). A row that holds any other value makes its right's renewal history
    /// unreadable (<see cref="IpRenewalHistory"/>).</summary>
    internal static bool IsKnownOutcome(long? v) => IsOpenOutcome(v) || IsRecordedOutcome(v) || v is OutcomeNotPayable or OutcomeCancelled;

    /// <summary>
    /// The last period a row covers: <c>period + covered − 1</c>, where covered (<c>sprk_periodscovered</c>) counts at least 1 (task 063: a
    /// block payment records every term it covers). Never past the last period there is (<see cref="IpRenewalRowId.MaxPeriod"/>), whatever is
    /// stored. One count for the read model's <c>lastRecordedPeriod</c> and W3's invariant.
    /// </summary>
    internal static int LastPeriodCovered(int period, int? covered) =>
        (int)Math.Min((long)period + Math.Max(covered ?? 1, 1) - 1, IpRenewalRowId.MaxPeriod);

    /// <summary>The contract treaty codes of the Yes flags, in the contract's order (the flags are the office row's treaty columns).</summary>
    internal static IReadOnlyList<string> Treaties(bool pct, bool epc, bool up, bool madrid, bool hague, bool paris, bool eu)
    {
        var codes = new List<string>();
        if (pct) codes.Add("PCT");
        if (epc) codes.Add("EPC");
        if (up) codes.Add("UP");
        if (madrid) codes.Add("MADRID");
        if (hague) codes.Add("HAGUE");
        if (paris) codes.Add("PARIS");
        if (eu) codes.Add("EU");
        return codes;
    }
}
