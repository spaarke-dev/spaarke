using System.Globalization;
using System.Text.Json;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Evaluation;
using EngineFacts = Spaarke.Rules.Evaluation.FactSnapshot;

namespace Sprk.Bff.Api.Services.Rules.Facts;

/// <summary>The source document is in a contract MAJOR version the engine does not read (<c>ip.contract.versionUnsupported</c>). Escalate; do not adapt.</summary>
public sealed class FactContractVersionException(string? version)
    : InvalidOperationException("ip.contract.versionUnsupported: the IP fact document is in contract version '" + (version ?? "(none)") + "'; the engine reads MAJOR 1.")
{
}

/// <summary>
/// Turns one <c>IpRightFacts</c> document (IP fact contract 1.x) into a <see cref="FactSnapshot"/>. Both sources (the IP facts service and
/// the fixtures) hold the same document shape, so this is the one place the mapping lives.
/// </summary>
/// <remarks>
/// <para>
/// <b>Naming.</b> Engine fact name = <c>asset.</c> + the contract path, camelCase kept (fixtures README "Engine fact names"). Object members
/// flatten with dots. A string that is an ISO date is a date; a list of strings is a code list; a list of objects is not a scalar fact
/// (only <c>links</c> is read, as the snapshot's links). The snapshot metadata (<c>contractVersion</c>, <c>asOf</c>, <c>referenceRelease</c>,
/// <c>rightId</c>) and every key that starts with an underscore (the fixtures' <c>_fixture</c> block) are not facts.
/// </para>
/// <para>
/// <b>Nulls.</b> A member that is null becomes a null fact (<see cref="FactValue.Null"/>) and is listed in
/// <see cref="FactSnapshot.NullFacts"/>. It is never replaced by a default. A member the document does not hold at all stays missing, which the
/// evaluator reports as a missing fact.
/// </para>
/// <para>
/// <b>Links.</b> <c>LinkFact</c> feeds <c>linkDate</c> anchors, which are priority and benefit claims of this right (task 107 hand-off).
/// Only OUTGOING links are passed on. A <c>PRIORITY</c> or <c>US_PROVISIONAL_BENEFIT</c> link also needs <c>claimed: true</c> (a missing member is
/// unclaimed); for every other link type <c>claimed</c> means nothing and is ignored (contract 1.10, ip-module-r1 Q-400-1 answer).
/// </para>
/// </remarks>
internal static class IpFactMapper
{
    private const int SupportedMajorVersion = 1;

    private static readonly HashSet<string> Metadata = new(StringComparer.Ordinal) { "contractVersion", "asOf", "referenceRelease", "rightId" };

    /// <summary>
    /// Maps the document and checks that it answers the request: the right must be the one asked for, and in the named family when the
    /// request names one. A document that does not is not found (it must not leak another right's facts).
    /// </summary>
    public static FactResolution Resolve(JsonElement document, FactRequest request, FactSource source)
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
    /// <exception cref="InvalidOperationException">The document is not an object or has no valid right id.</exception>
    public static FactSnapshot Map(JsonElement document, Instant asOf, string? actionId, FactSource source)
    {
        if (document.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("The IP fact document is not a JSON object.");
        }

        var version = ReadString(document, "contractVersion");
        if (!IsSupported(version))
        {
            throw new FactContractVersionException(version);
        }

        if (!Guid.TryParse(ReadString(document, "rightId"), out var rightId))
        {
            throw new InvalidOperationException("The IP fact document has no valid rightId.");
        }

        var flat = new List<KeyValuePair<string, FactValue>>();
        foreach (var member in document.EnumerateObject())
        {
            if (!member.Name.StartsWith('_') && !Metadata.Contains(member.Name))
            {
                Flatten("asset." + member.Name, member.Value, flat);
            }
        }

        var facts = EngineFacts.Create(flat, ReadClaimedLinks(document));

        var byName = flat.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var nulls = flat
            .Where(pair => pair.Value.Kind == FactKind.Null)
            .Select(pair => new NullFact(pair.Key, Classify(pair.Key, byName)))
            .OrderBy(fact => fact.Name, StringComparer.Ordinal)
            .ToList();

        return new FactSnapshot
        {
            RightId = rightId,
            FamilyId = Guid.TryParse(ReadString(document, "family", "id"), out var familyId) ? familyId : null,
            ContractVersion = version!,
            ReferenceRelease = ReadString(document, "referenceRelease"),
            AsOf = asOf,
            ActionId = actionId,
            Source = source,
            Facts = facts,
            NullFacts = nulls,
        };
    }

    private static bool IsSupported(string? version) =>
        version is not null
        && int.TryParse(version.Split('.')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
        && major == SupportedMajorVersion;

    private static string? ReadString(JsonElement element, string name, string? child = null)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (child is not null)
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(child, out value))
            {
                return null;
            }
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static void Flatten(string name, JsonElement node, List<KeyValuePair<string, FactValue>> facts)
    {
        switch (node.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                facts.Add(new(name, FactValue.Null));
                break;

            case JsonValueKind.Object:
                foreach (var member in node.EnumerateObject())
                {
                    Flatten(name + "." + member.Name, member.Value, facts);
                }

                break;

            case JsonValueKind.Array:
                var items = node.EnumerateArray().ToList();
                if (items.All(item => item.ValueKind == JsonValueKind.String))
                {
                    facts.Add(new(name, FactValue.OfCodes(items.Select(item => item.GetString()!))));
                }

                break;

            case JsonValueKind.String:
                var text = node.GetString()!;
                facts.Add(new(name, ParseDate(text) is { } date ? FactValue.OfDate(date) : FactValue.OfText(text)));
                break;

            case JsonValueKind.Number:
                facts.Add(new(name, node.TryGetInt64(out var whole) ? FactValue.OfInteger(whole) : FactValue.OfText(node.GetRawText())));
                break;

            case JsonValueKind.True:
                facts.Add(new(name, FactValue.OfBoolean(true)));
                break;

            case JsonValueKind.False:
                facts.Add(new(name, FactValue.OfBoolean(false)));
                break;
        }
    }

    private static LocalDate? ParseDate(string text) =>
        LocalDatePattern.Iso.Parse(text) is { Success: true } parsed ? parsed.Value : null;

    private static readonly HashSet<string> ClaimLinkTypes = new(StringComparer.Ordinal) { "PRIORITY", "US_PROVISIONAL_BENEFIT" };

    private static IEnumerable<LinkFact> ReadClaimedLinks(JsonElement document)
    {
        if (!document.TryGetProperty("links", out var links) || links.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var link in links.EnumerateArray())
        {
            if (link.ValueKind != JsonValueKind.Object
                || ReadString(link, "direction") != "OUTGOING"
                || ReadString(link, "linkTypeCode") is not { Length: > 0 } typeCode)
            {
                continue;
            }

            // claimed only means something on priority and benefit claims (ip-module-r1, contract 1.10): there an unclaimed link is not a
            // basis. Every other link type is read on direction and type alone.
            if (ClaimLinkTypes.Contains(typeCode)
                && (!link.TryGetProperty("claimed", out var claimed) || claimed.ValueKind != JsonValueKind.True))
            {
                continue;
            }

            var date = ReadString(link, "date");
            yield return new LinkFact(typeCode, date is null ? null : ParseDate(date));
        }
    }

    // What a null fact means. Only where the contract itself says the fact does not apply to this right is it NotApplicable (section 1.4 closed
    // reasons, 1.5 designation date, 1.6 type-specific facts); everything else is Unknown, because the contract cannot tell "unknown" from
    // "does not apply" (alignment note G-1) and "cannot evaluate" is the safe reading.
    private static NullFactMeaning Classify(string name, IReadOnlyDictionary<string, FactValue> facts)
    {
        string? Text(string key) => facts.TryGetValue(key, out var value) ? value.Text : null;

        static NullFactMeaning Applies(string? actual, params string[] applicable) =>
            actual is not null && !applicable.Contains(actual, StringComparer.Ordinal) ? NullFactMeaning.NotApplicable : NullFactMeaning.Unknown;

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
