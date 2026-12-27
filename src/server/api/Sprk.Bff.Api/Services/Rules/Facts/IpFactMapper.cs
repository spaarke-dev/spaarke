using System.Text.Json;
using NodaTime;
using Spaarke.Rules.Evaluation;
using EngineFacts = Spaarke.Rules.Evaluation.FactSnapshot;

namespace Sprk.Bff.Api.Services.Rules.Facts;

/// <summary>
/// Turns one <c>IpRightFacts</c> document (IP fact contract 1.x) into a <see cref="FactSnapshot"/>. The document is read by the engine's one
/// reader, <see cref="IpFactDocument"/> (naming, nulls, links, version gate: review wave 4a, R4a-4); this class adds only what the BFF
/// knows and the engine does not: the request's as-of, the source, and what each null fact means (<see cref="NullFactMeaning"/>).
/// </summary>
internal static class IpFactMapper
{
    /// <summary>
    /// Maps the document and checks that it answers the request: the right must be the one asked for, whoever asks; and its family, as the
    /// document gives it now, must be the one a person names when the request names one. A document that does not is not found (it must not
    /// leak another right's facts).
    /// </summary>
    public static FactResolution Resolve(JsonElement document, FactRequest request, FactSource source) =>
        Resolve(IpFactDocument.Read(document), request, source);

    /// <inheritdoc cref="Resolve(JsonElement, FactRequest, FactSource)" />
    public static FactResolution Resolve(IpFactDocument document, FactRequest request, FactSource source)
    {
        var snapshot = Map(document, request.AsOf, request.ActionId, source);
        if (snapshot.RightId != request.RightId)
        {
            return FactResolution.NotFound;
        }

        if (request.FamilyId is { } familyId && snapshot.FamilyId != familyId)
        {
            return FactResolution.NotFound;
        }

        return FactResolution.Found(snapshot);
    }

    /// <summary>Maps one document. <paramref name="asOf"/> is the snapshot instant, an input (the document's own <c>asOf</c> is dropped).</summary>
    /// <exception cref="FactContractVersionException">The document's MAJOR version is not 1, or it has none.</exception>
    /// <exception cref="InvalidOperationException">The document is not an object, has no valid right id, or gives a fact path twice.</exception>
    public static FactSnapshot Map(JsonElement document, Instant asOf, string? actionId, FactSource source) =>
        Map(IpFactDocument.Read(document), asOf, actionId, source);

    /// <inheritdoc cref="Map(JsonElement, Instant, string?, FactSource)" />
    public static FactSnapshot Map(IpFactDocument document, Instant asOf, string? actionId, FactSource source)
    {
        var facts = document.Facts;
        var nulls = facts.Names
            .Where(name => facts.TryGet(name, out var value) && value.Kind == FactKind.Null)
            .Select(name => new NullFact(name, Classify(name, facts)))
            .OrderBy(fact => fact.Name, StringComparer.Ordinal)
            .ToList();

        return new FactSnapshot
        {
            RightId = document.RightId,
            FamilyId = document.FamilyId,
            ContractVersion = document.ContractVersion,
            ReferenceRelease = document.ReferenceRelease,
            AsOf = asOf,
            ActionId = actionId,
            Source = source,
            Facts = facts,
            NullFacts = nulls,
        };
    }

    // What a null fact means. Only where the contract itself says the fact does not apply to this right is it NotApplicable (section 1.4 closed
    // reasons, 1.5 designation date, 1.6 type-specific facts, 1.9 no parent); everything else is Unknown, because the contract cannot tell
    // "unknown" from "does not apply" (alignment note G-1) and "cannot evaluate" is the safe reading.
    private static NullFactMeaning Classify(string name, EngineFacts facts)
    {
        string? Text(string key) => facts.TryGet(key, out var value) ? value.Text : null;

        static NullFactMeaning Applies(string? actual, params string[] applicable) =>
            actual is not null && !applicable.Contains(actual, StringComparer.Ordinal) ? NullFactMeaning.NotApplicable : NullFactMeaning.Unknown;

        // Contract 1.9: parent is null when the right has no procedural parent (parentChain empty), so the parent and every one of its facts
        // do not apply (R4a-2). A null child of a parent that is present stays Unknown (asset.parent is then not a fact). The reader's
        // earliest ancestor filing date and first application (from parentChain, R4b-1 and task 405ak) follow the same rule: null under a
        // present parent means the chain is missing or incomplete, so they are Unknown.
        if (name == "asset.parent" || name.StartsWith("asset.parent.", StringComparison.Ordinal)
            || name is IpFactDocument.EarliestAncestorFilingDateFact or IpFactDocument.FirstApplicationFilingTypeFact or IpFactDocument.FirstApplicationFilingDateFact)
        {
            return facts.TryGet("asset.parent", out var parent) && parent.Kind == FactKind.Null ? NullFactMeaning.NotApplicable : NullFactMeaning.Unknown;
        }

        return name switch
        {
            "asset.entitySize" => Applies(Text("asset.ipType"), "PATENT"),
            "asset.claimsCount" => Applies(Text("asset.ipType"), "PATENT", "UTILITY_MODEL"),
            "asset.markForm" or "asset.kindOfMark" => Applies(Text("asset.ipType"), "TRADEMARK"),
            "asset.status.closedReasonCode" or "asset.status.closedReasonContinued" => Applies(Text("asset.status.lifecycle"), "CLOSED"),
            "asset.dates.designation" => Applies(Text("asset.filingType.routeCode"), "MADRID_DESIGNATION", "HAGUE_DESIGNATION"),

            // Contract 1.4.0: null on every route except the two PCT phase routes, never falling back to dates.filing.
            "asset.dates.nationalPhaseEntry" => Applies(Text("asset.filingType.routeCode"), "PCT_NATIONAL_PHASE", "REGIONAL_PCT_PHASE"),
            _ => NullFactMeaning.Unknown,
        };
    }
}
