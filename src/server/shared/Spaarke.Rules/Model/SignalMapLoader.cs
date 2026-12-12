using System.Text.Json;

namespace Spaarke.Rules.Model;

/// <summary>
/// Loads one signal-map file (<c>signal-map.schema.json</c>) into a <see cref="SignalMapDocument"/> and reports every problem
/// found. Pure: JSON text in, document and diagnostics out.
/// </summary>
/// <remarks>
/// Beyond the schema's structure it checks the conditional rules the schema states (a notification-fiction base date names its
/// fiction and nothing else does; a title phrase or template fingerprint is the title-phrase tier, matches exactly or by phrase
/// and earns yellow at most; any other signal kind is a structured or document code that matches exactly or by prefix and has a
/// code-shaped value) and a duplicate entry id. An unknown precedence tier is <c>UNKNOWN-VALUE</c>: the AI signal interpreter has
/// no entries (design 9.0). Whether the target Action type and the extracted facts exist is checked against a catalog by
/// <see cref="SignalMapCatalogCheck"/>.
/// </remarks>
public static class SignalMapLoader
{
    private static readonly ContentPattern EntryId = new("entry id (US-PAT-0001)", @"^[A-Z][A-Z0-9]*(-[A-Z0-9]+)*-[0-9]{4,5}\z");

    private static readonly ContentPattern CodeValue = new("code value", @"^[A-Za-z0-9][A-Za-z0-9_./-]*\z");

    private static readonly ContentPattern FactSource = new(
        "fact source (documentDate, mailDate, notificationDate, transactionDate, documentBody or feedField:name)",
        @"^(documentDate|mailDate|notificationDate|transactionDate|documentBody|feedField:[A-Za-z][A-Za-z0-9_.]*)\z");

    private static readonly ContentPattern FixtureId = new("fixture id", @"^[A-Za-z0-9][A-Za-z0-9_./-]*\z");

    /// <summary>Loads a signal map from JSON text. <paramref name="source"/> names the file in diagnostics (may be empty).</summary>
    public static ContentLoadResult<SignalMapDocument> Load(string json, string source = "")
    {
        var reader = new ContentReader(source);
        using var document = reader.Parse(json);
        SignalMapDocument? map = null;
        if (document is not null && reader.IsObject(document.RootElement, string.Empty))
        {
            map = Read(reader, document.RootElement);
        }

        return new ContentLoadResult<SignalMapDocument>(reader.ErrorCount == 0 ? map : null, reader.Diagnostics);
    }

    private static SignalMapDocument Read(ContentReader reader, JsonElement root)
    {
        reader.Closed(root, string.Empty, "schemaVersion", "signalMapId", "description", "assurance", "gaps", "entries");
        reader.SchemaVersion(root);

        var id = reader.String(root, string.Empty, "signalMapId", ContentPatterns.HyphenCode, 1, 64);
        var description = reader.OptionalString(root, string.Empty, "description", null, 1, 2000);
        var assurance = reader.Assurance(root);
        var gaps = reader.Gaps(root, string.Empty);

        var entries = new List<SignalMapEntry>();
        if (reader.TryArray(root, string.Empty, "entries", required: true, 1, 5000, out var array))
        {
            var firstIndexById = new Dictionary<string, int>(StringComparer.Ordinal);
            var index = 0;
            foreach (var item in array.EnumerateArray())
            {
                var pointer = ContentReader.Child(ContentReader.Child(string.Empty, "entries"), index);
                var entry = ReadEntry(reader, item, pointer);
                entries.Add(entry);
                if (entry.Id.Length > 0)
                {
                    if (firstIndexById.TryGetValue(entry.Id, out var first))
                    {
                        reader.Error(
                            "SIGNALMAP-DUPLICATE-ID",
                            ContentReader.Child(pointer, "id"),
                            "entry id '" + entry.Id + "' is already used at " + ContentReader.Child(ContentReader.Child(ContentReader.Child(string.Empty, "entries"), first), "id"),
                            entry.Id);
                    }
                    else
                    {
                        firstIndexById.Add(entry.Id, index);
                    }
                }

                index++;
            }
        }

        return new SignalMapDocument(id, description, assurance, gaps, entries);
    }

    private static SignalMapEntry ReadEntry(ContentReader reader, JsonElement item, string pointer)
    {
        if (!reader.IsObject(item, pointer))
        {
            return new SignalMapEntry(
                string.Empty, string.Empty, default, default, default, string.Empty, new ContentScope([], [], []), new ContentEffective(default, null),
                string.Empty, default, null, [], default, [], null, []);
        }

        reader.Closed(
            item, pointer, "id", "source", "signalKind", "precedence", "matchMode", "value", "scope", "effective", "actionTypeCode", "baseDate",
            "fiction", "facts", "maxTrust", "fixtures", "citation", "migratedFrom");

        var id = reader.String(item, pointer, "id", EntryId, 1, 64);
        var source = reader.String(item, pointer, "source", ContentPatterns.Code, 1, 64);
        var kind = reader.Enum<SignalMapKind>(item, pointer, "signalKind");
        var precedence = reader.Enum<SignalMapPrecedence>(item, pointer, "precedence");
        var matchMode = reader.Enum<SignalMapMatchMode>(item, pointer, "matchMode");
        var value = reader.String(item, pointer, "value", null, 1, 200);
        var scope = reader.Scope(item, pointer, "scope", allowFilingTypes: true);
        var effective = reader.Effective(item, pointer, "effective");
        var actionTypeCode = reader.String(item, pointer, "actionTypeCode", ContentPatterns.DottedCode, 1, 100);
        var baseDate = reader.Enum<SignalMapBaseDate>(item, pointer, "baseDate");
        var fiction = reader.OptionalString(item, pointer, "fiction", ContentPatterns.DottedCode, 1, 100);
        var maxTrust = reader.Enum<SignalMapTrust>(item, pointer, "maxTrust");

        var facts = ReadFacts(reader, item, pointer, id);
        var fixtures = reader.StringList(item, pointer, "fixtures", FixtureId, 1, 20, unique: true, required: false);
        ContentSourceCitation? citation = item.TryGetProperty("citation", out var citationElement)
            ? reader.Citation(citationElement, ContentReader.Child(pointer, "citation"))
            : null;

        CheckConditionals(reader, item, pointer, id, kind, precedence, matchMode, value, baseDate, fiction, maxTrust);

        return new SignalMapEntry(
            id, source, kind, precedence, matchMode, value, scope, effective, actionTypeCode, baseDate, fiction, facts, maxTrust, fixtures, citation,
            reader.MigratedFrom(item, pointer));
    }

    private static List<SignalMapExtractedFact> ReadFacts(ContentReader reader, JsonElement item, string pointer, string entryId)
    {
        var facts = new List<SignalMapExtractedFact>();
        if (!reader.TryArray(item, pointer, "facts", required: false, 1, 20, out var array))
        {
            return facts;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var element in array.EnumerateArray())
        {
            var factPointer = ContentReader.Child(ContentReader.Child(pointer, "facts"), index);
            if (reader.IsObject(element, factPointer))
            {
                reader.Closed(element, factPointer, "name", "from");
                var fact = new SignalMapExtractedFact(
                    reader.String(element, factPointer, "name", ContentPatterns.FactName, 1, 64),
                    reader.String(element, factPointer, "from", FactSource, 1, 200));
                facts.Add(fact);
                if (fact.Name.Length > 0 && !seen.Add(fact.Name))
                {
                    reader.Error("SIGNALMAP-DUPLICATE-FACT", ContentReader.Child(factPointer, "name"), "fact '" + fact.Name + "' is extracted twice by entry '" + entryId + "'", entryId);
                }
            }

            index++;
        }

        return facts;
    }

    /// <summary>The <c>allOf</c> rules of the entry schema. Each one is reported at the property that has to change.</summary>
    private static void CheckConditionals(
        ContentReader reader,
        JsonElement item,
        string pointer,
        string id,
        SignalMapKind kind,
        SignalMapPrecedence precedence,
        SignalMapMatchMode matchMode,
        string value,
        SignalMapBaseDate baseDate,
        string? fiction,
        SignalMapTrust maxTrust)
    {
        var hasFiction = item.TryGetProperty("fiction", out _);
        if (baseDate == SignalMapBaseDate.NotificationFiction && !hasFiction)
        {
            reader.Error("SIGNALMAP-FICTION-REQUIRED", pointer, "baseDate notificationFiction requires 'fiction' (the notification-fiction code from a calendar)", id);
        }
        else if (baseDate != SignalMapBaseDate.NotificationFiction && hasFiction && fiction is not null)
        {
            reader.Error("SIGNALMAP-FICTION-FORBIDDEN", ContentReader.Child(pointer, "fiction"), "'fiction' is only allowed with baseDate notificationFiction", id);
        }

        if (kind is SignalMapKind.TitlePhrase or SignalMapKind.TemplateFingerprint)
        {
            if (item.TryGetProperty("precedence", out _) && precedence != SignalMapPrecedence.TitlePhrase)
            {
                reader.Error("SIGNALMAP-PRECEDENCE", ContentReader.Child(pointer, "precedence"), "a title phrase or template fingerprint is the titlePhrase tier", id);
            }

            if (item.TryGetProperty("matchMode", out _) && matchMode == SignalMapMatchMode.Prefix)
            {
                reader.Error("SIGNALMAP-MATCH-MODE", ContentReader.Child(pointer, "matchMode"), "a title phrase or template fingerprint matches by exact or phrase, not prefix", id);
            }

            if (item.TryGetProperty("maxTrust", out _) && maxTrust == SignalMapTrust.Green)
            {
                reader.Error("SIGNALMAP-MAX-TRUST", ContentReader.Child(pointer, "maxTrust"), "a title phrase or template fingerprint earns yellow at most (design 9.0)", id);
            }
        }
        else
        {
            if (item.TryGetProperty("precedence", out _) && precedence == SignalMapPrecedence.TitlePhrase)
            {
                reader.Error("SIGNALMAP-PRECEDENCE", ContentReader.Child(pointer, "precedence"), "a code or form number is the structuredCode or documentCode tier, not titlePhrase", id);
            }

            if (item.TryGetProperty("matchMode", out _) && matchMode == SignalMapMatchMode.Phrase)
            {
                reader.Error("SIGNALMAP-MATCH-MODE", ContentReader.Child(pointer, "matchMode"), "a code or form number matches by exact or prefix, not phrase", id);
            }

            if (value.Length > 0 && !CodeValue.IsMatch(value))
            {
                reader.Error("PATTERN", ContentReader.Child(pointer, "value"), "'" + ContentReader.Truncate(value) + "' is not a valid " + CodeValue.Name, id);
            }
        }
    }
}
