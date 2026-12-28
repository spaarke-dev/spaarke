using System.Globalization;
using System.Text.Json;
using NodaTime;
using NodaTime.Text;

namespace Spaarke.Rules.Evaluation;

/// <summary>The fact document is in a contract MAJOR version the engine does not read (<c>ip.contract.versionUnsupported</c>). Escalate; do not adapt.</summary>
public sealed class FactContractVersionException(string? version)
    : InvalidOperationException("ip.contract.versionUnsupported: the IP fact document is in contract version '" + (version ?? "(none)") + "'; the engine reads MAJOR 1.")
{
    /// <summary>The version the document declared, or null when it declared none.</summary>
    public string? Version { get; } = version;
}

/// <summary>
/// One <c>IpRightFacts</c> document (IP fact contract 1.x) read into the engine's facts. The one reader of that document: the BFF fact
/// resolver (both sources), the content CLI's golden fact suite and the evaluator tests all read through it (review wave 4a, R4a-4).
/// Pure: the document is an input, nothing is read from a clock, a file or the culture.
/// </summary>
/// <remarks>
/// <para>
/// <b>Naming.</b> Engine fact name = <c>asset.</c> + the contract path, camelCase kept (fixtures README "Engine fact names"). Object members
/// flatten with dots. A string that is an ISO date is a date; an integer is an integer; any other number is text (its JSON text); a list of
/// strings is a code list; a list of objects is not a scalar fact (only <c>links</c> is read, as the snapshot's links). The snapshot metadata
/// (<c>contractVersion</c>, <c>asOf</c>, <c>referenceRelease</c>, <c>rightId</c>) and every key that starts with an underscore (the
/// fixtures' <c>_fixture</c> block) are not facts.
/// </para>
/// <para>
/// <b>Nulls.</b> A member that is null is a null fact (<see cref="FactValue.Null"/>), never a default. A member the document does not hold
/// stays missing. The two objects the contract allows to be null, <c>parent</c> (section 1.9: no procedural parent) and <c>renewal</c>
/// (section 1.12: no renewal row), are read as null together with each child path the contract gives them, so a rule that tests
/// <c>asset.parent.officeSt3Code</c> on a right with no parent reads null, not a missing fact (R4a-2). Only those contract paths are
/// added: a name the contract does not have stays missing, so a misspelt fact is still reported.
/// </para>
/// <para>
/// <b>Ancestors (review wave 4b, R4b-1).</b> <c>parentChain</c> is a list of objects, so it is no scalar fact. The reader derives one fact
/// from it, <see cref="EarliestAncestorFilingDateFact"/> (<c>asset.parentChain.earliestFilingDate</c>): a reader derivation, not a contract
/// field. It is the earliest <c>filingDate</c> of every ancestor in the chain (immediate parent up to the root; the order is not relied on).
/// <c>parent: null</c> (no procedural parent) makes it null. Otherwise it is null unless the chain is a non-empty list in which every ancestor
/// has an ISO <c>filingDate</c>: a missing or empty chain, or one ancestor without a date, never yields a date from part of the chain. The
/// parent's own <c>dates.filing</c> counts too (review K-4c-2: a chain that omits the immediate parent cannot make the date later); it never
/// stands in for a missing or incomplete chain, an absent or null one leaves the chain to decide, and one that is not an ISO date makes the
/// fact null. A
/// document with neither <c>parent</c> nor <c>parentChain</c> leaves it missing. The fact is office-neutral (every ancestor counts): which
/// ancestors a rule may anchor on is rule logic, and an extra earlier ancestor can only make a deadline earlier, never later.
/// </para>
/// <para>
/// <b>The first application (task 405ak).</b> Two more reader derivations, <see cref="FirstApplicationFilingTypeFact"/> and
/// <see cref="FirstApplicationFilingDateFact"/>: the filing type code and the filing date of the last entry of <c>parentChain</c> (it runs from
/// the parent up). They come together or not at all: both are null when there is no parent, when the chain is missing or empty, when any
/// ancestor has no filing type or no ISO filing date, or when the last entry is not the earliest of the dates above and of the right's own
/// filing date (an application is never filed before the one it comes from, so the order or a date is wrong; an own date that is not an ISO date is taken as wrong too). A chain that ends too low cannot be seen here, so the date is used
/// only with a test on the filing type (RV044): the PCT application that is not recorded is then an EP application, not a later date.
/// </para>
/// <para>
/// <b>Links.</b> <see cref="LinkFact"/> feeds <c>linkDate</c> anchors: priority and benefit claims of this right. Only OUTGOING links with a
/// link type are read. A <c>PRIORITY</c> or <c>US_PROVISIONAL_BENEFIT</c> link also needs <c>claimed: true</c> (a missing member is
/// unclaimed); for every other link type <c>claimed</c> is ignored (contract 1.10, ip-module-r1 Q-400-1 answer). A link date that is not an
/// ISO date reads as no date.
/// </para>
/// <para>
/// <b>Refused.</b> A document that is not an object, has no valid <c>rightId</c>, is in a contract MAJOR other than 1
/// (<see cref="FactContractVersionException"/>), or gives one fact path twice (a repeated JSON property, or a dotted key such as
/// <c>"dates.filing"</c> beside a <c>dates</c> object) throws <see cref="InvalidOperationException"/> naming the path, never the value.
/// </para>
/// </remarks>
public sealed class IpFactDocument
{
    /// <summary>The contract MAJOR version the engine reads.</summary>
    public const int SupportedMajorVersion = 1;

    /// <summary>
    /// The earliest filing date of the right's procedural ancestors, derived from <c>parentChain</c> by this reader (not a contract field;
    /// review wave 4b, R4b-1). See the class remarks, "Ancestors".
    /// </summary>
    public const string EarliestAncestorFilingDateFact = "asset.parentChain.earliestFilingDate";

    /// <summary>
    /// The filing type code of the right's first application, the last entry of <c>parentChain</c> (not a contract field; task 405ak). See the class
    /// remarks, "The first application".
    /// </summary>
    public const string FirstApplicationFilingTypeFact = "asset.parentChain.firstApplication.filingTypeCode";

    /// <summary>
    /// The filing date of the right's first application: for a right that came through the PCT the international filing date (not a contract
    /// field; task 405ak). A rule reads it only with a test on <see cref="FirstApplicationFilingTypeFact"/> (RV044).
    /// </summary>
    public const string FirstApplicationFilingDateFact = "asset.parentChain.firstApplication.filingDate";

    /// <summary>
    /// The filing types that are a first filing (task 405al): IP's filing types of the kind original that have no parent and need no link to another right. A
    /// right that came from another one (a national or regional phase, a divisional, a national part) is none; nor is a provisional application, whose date does
    /// not start a term, nor an international trademark registration, which rests on a basic mark. The only list: a rule that counts from the first application
    /// may name these alone (RV044), and a test holds it against IP's reference rows.
    /// </summary>
    public static IReadOnlySet<string> FirstFilingTypes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "BX-TM-APP", "EM-DES-RCD", "EM-TM-EUTM", "EP-PAT-APP", "US-DES-APP", "US-PAT-PLANT", "US-PAT-UTIL", "US-TM-APP", "WO-DES-IR", "WO-PAT-PCT",
        "XX-DES-APP", "XX-PAT-APP", "XX-PAT-REG", "XX-TM-APP", "XX-TM-SERIES", "XX-UM-APP", "XX-UM-REG",
    };

    private const string Prefix = "asset.";

    private static readonly HashSet<string> Metadata = new(StringComparer.Ordinal) { "contractVersion", "asOf", "referenceRelease", "rightId" };

    private static readonly HashSet<string> ClaimLinkTypes = new(StringComparer.Ordinal) { "PRIORITY", "US_PROVISIONAL_BENEFIT" };

    // The contract's nullable objects and their child paths (IP fact contract 1.3.0: section 1.9 parent, sections 1.12 renewal state and
    // parent.lastPaid*; 1.10.0: renewal.lastNotPayablePeriod). When the object is null, each child is a null fact too. Add a path here when the contract adds one.
    private static readonly Dictionary<string, string[]> NullableObjects = new(StringComparer.Ordinal)
    {
        ["asset.parent"] =
        [
            "rightId", "filingTypeCode", "routeCode", "officeSt3Code", "lifecycle", "stageCode",
            "dates.filing", "dates.earliestPriority", "dates.publication", "dates.grant", "dates.registration",
            "lastPaidPeriod", "lastPaidOn",
        ],
        ["asset.renewal"] = ["lastRecordedPeriod", "lastPaidPeriod", "lastPaidOn", "openPeriodNumber", "lastNotPayablePeriod"],
    };

    private IpFactDocument(string contractVersion, Guid rightId, Guid? familyId, string? referenceRelease, Instant? asOf, FactSnapshot facts)
    {
        ContractVersion = contractVersion;
        RightId = rightId;
        FamilyId = familyId;
        ReferenceRelease = referenceRelease;
        AsOf = asOf;
        Facts = facts;
    }

    /// <summary>The document's contract version (<c>1.3.0</c>).</summary>
    public string ContractVersion { get; }

    /// <summary>The right the document is about.</summary>
    public Guid RightId { get; }

    /// <summary>The right's family (<c>family.id</c>), or null when the document gives none.</summary>
    public Guid? FamilyId { get; }

    /// <summary>The reference release the source used, or null.</summary>
    public string? ReferenceRelease { get; }

    /// <summary>
    /// The document's own <c>asOf</c> when it is an ISO instant, else null. A host passes its own as-of; a fixture run (the CLI) may use
    /// this one, so it never reads a clock.
    /// </summary>
    public Instant? AsOf { get; }

    /// <summary>The engine facts (<c>asset.*</c>) and the right's links for <c>linkDate</c> anchors.</summary>
    public FactSnapshot Facts { get; }

    /// <summary>Reads one document.</summary>
    /// <exception cref="FactContractVersionException">The document's MAJOR version is not 1, or it has none.</exception>
    /// <exception cref="InvalidOperationException">The document is not an object, has no valid right id, or gives a fact path twice.</exception>
    public static IpFactDocument Read(JsonElement document)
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

        var facts = new List<KeyValuePair<string, FactValue>>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in document.EnumerateObject())
        {
            if (!member.Name.StartsWith('_') && !Metadata.Contains(member.Name))
            {
                Flatten(Prefix + member.Name, member.Value, facts, names);
            }
        }

        DeriveAncestorFacts(document, facts, names);

        var asOfText = ReadString(document, "asOf");
        var asOf = asOfText is not null && InstantPattern.ExtendedIso.Parse(asOfText) is { Success: true } parsed ? parsed.Value : (Instant?)null;

        return new IpFactDocument(
            version!,
            rightId,
            Guid.TryParse(ReadString(document, "family", "id"), out var familyId) ? familyId : null,
            ReadString(document, "referenceRelease"),
            asOf,
            FactSnapshot.Create(facts, ReadLinks(document)));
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

    private static void Add(string name, FactValue value, List<KeyValuePair<string, FactValue>> facts, HashSet<string> names)
    {
        if (!names.Add(name))
        {
            throw new InvalidOperationException(
                "The IP fact document gives the fact '" + name + "' twice (a repeated JSON property, or a dotted key that collides with a nested path).");
        }

        facts.Add(new(name, value));
    }

    private static void Flatten(string name, JsonElement node, List<KeyValuePair<string, FactValue>> facts, HashSet<string> names)
    {
        switch (node.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                Add(name, FactValue.Null, facts, names);
                if (NullableObjects.TryGetValue(name, out var children))
                {
                    foreach (var child in children)
                    {
                        Add(name + "." + child, FactValue.Null, facts, names);
                    }
                }

                break;

            case JsonValueKind.Object:
                foreach (var member in node.EnumerateObject())
                {
                    Flatten(name + "." + member.Name, member.Value, facts, names);
                }

                break;

            case JsonValueKind.Array:
                var codes = new List<string>();
                foreach (var item in node.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String)
                    {
                        return; // a list of objects (or mixed) is not a scalar fact
                    }

                    codes.Add(item.GetString()!);
                }

                Add(name, FactValue.OfCodes(codes), facts, names);
                break;

            case JsonValueKind.String:
                var text = node.GetString()!;
                Add(name, ParseDate(text) is { } date ? FactValue.OfDate(date) : FactValue.OfText(text), facts, names);
                break;

            case JsonValueKind.Number:
                Add(name, node.TryGetInt64(out var whole) ? FactValue.OfInteger(whole) : FactValue.OfText(node.GetRawText()), facts, names);
                break;

            case JsonValueKind.True:
                Add(name, FactValue.OfBoolean(true), facts, names);
                break;

            case JsonValueKind.False:
                Add(name, FactValue.OfBoolean(false), facts, names);
                break;
        }
    }

    // R4b-1 and task 405ak: the earliest ancestor filing date and the first application (class remarks). Fail safe: never a date from a partial chain.
    private static void DeriveAncestorFacts(JsonElement document, List<KeyValuePair<string, FactValue>> facts, HashSet<string> names)
    {
        var hasParent = document.TryGetProperty("parent", out var parent);
        var hasChain = document.TryGetProperty("parentChain", out var chain);
        if (!hasParent && !hasChain)
        {
            return; // the document holds neither: the facts stay missing
        }

        if (hasParent && parent.ValueKind == JsonValueKind.Null)
        {
            Add(EarliestAncestorFilingDateFact, FactValue.Null, facts, names); // no procedural parent: the facts do not apply
            AddFirstApplication(null);
            return;
        }

        var earliest = hasChain ? EarliestFilingDate(chain) : null;

        // K-4c-2: the immediate parent's own filing date counts too, so a chain that omits the parent cannot make the date later. It never
        // stands in for a missing or incomplete chain; an absent or null one leaves the chain to decide; an unreadable one is null (fail safe).
        if (earliest is { } fromChain && hasParent)
        {
            earliest = FilingDate(parent, out var parentDate)
                ? (parentDate is { } date && date < fromChain ? date : fromChain)
                : null;
        }

        Add(EarliestAncestorFilingDateFact, earliest is { } value ? FactValue.OfDate(value) : FactValue.Null, facts, names);

        // The right's own filing date cannot be before its first application's either (task 405al); an absent or null one leaves the chain to decide.
        var ownIsLater = FilingDate(document, out var own) && (own is not { } ownDate || earliest is not { } start || ownDate >= start);
        AddFirstApplication(ownIsLater && earliest is { } first && FirstApplication(chain) is { } application && application.FilingDate == first ? application : null);

        void AddFirstApplication((string FilingTypeCode, LocalDate FilingDate)? application)
        {
            Add(FirstApplicationFilingTypeFact, application is { } type ? FactValue.OfText(type.FilingTypeCode) : FactValue.Null, facts, names);
            Add(FirstApplicationFilingDateFact, application is { } date ? FactValue.OfDate(date.FilingDate) : FactValue.Null, facts, names);
        }
    }

    // The last entry of a chain in which every ancestor has an ISO filingDate (the caller asked), or null when an ancestor has no filing type.
    private static (string FilingTypeCode, LocalDate FilingDate)? FirstApplication(JsonElement chain)
    {
        (string, LocalDate)? last = null;
        foreach (var ancestor in chain.EnumerateArray())
        {
            if (ReadString(ancestor, "filingTypeCode") is not { } code || string.IsNullOrWhiteSpace(code) || ParseDate(ReadString(ancestor, "filingDate")!) is not { } date)
            {
                return null;
            }

            last = (code, date);
        }

        return last;
    }

    // The dates.filing of the right itself or of its parent: true with the date, or with null when it is absent or null; false when it is there but not an ISO date.
    private static bool FilingDate(JsonElement right, out LocalDate? date)
    {
        date = null;
        if (right.ValueKind != JsonValueKind.Object
            || !right.TryGetProperty("dates", out var dates)
            || dates.ValueKind != JsonValueKind.Object
            || !dates.TryGetProperty("filing", out var filing)
            || filing.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        date = filing.ValueKind == JsonValueKind.String ? ParseDate(filing.GetString()!) : null;
        return date is not null;
    }

    // The earliest filingDate of the chain, or null when the chain is not a non-empty list or any ancestor has no ISO filingDate.
    private static LocalDate? EarliestFilingDate(JsonElement chain)
    {
        if (chain.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        LocalDate? earliest = null;
        foreach (var ancestor in chain.EnumerateArray())
        {
            if (ancestor.ValueKind != JsonValueKind.Object || ReadString(ancestor, "filingDate") is not { } text || ParseDate(text) is not { } date)
            {
                return null;
            }

            earliest = earliest is { } known && known <= date ? known : date;
        }

        return earliest;
    }

    private static LocalDate? ParseDate(string text) =>
        LocalDatePattern.Iso.Parse(text) is { Success: true } parsed ? parsed.Value : null;

    private static List<LinkFact> ReadLinks(JsonElement document)
    {
        var read = new List<LinkFact>();
        if (!document.TryGetProperty("links", out var links) || links.ValueKind != JsonValueKind.Array)
        {
            return read;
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
            read.Add(new LinkFact(typeCode, date is null ? null : ParseDate(date)));
        }

        return read;
    }
}
