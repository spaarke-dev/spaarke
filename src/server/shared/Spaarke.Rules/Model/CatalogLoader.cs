using System.Text.Json;

namespace Spaarke.Rules.Model;

/// <summary>
/// Loads one catalog file (<c>catalog.schema.json</c>) into a <see cref="CatalogDocument"/> and reports every problem found.
/// Pure: it takes the JSON text, never a path (spec NFR-01); the caller reads the file.
/// </summary>
/// <remarks>
/// <para>Checks beyond the schema's structure (design 6.7, FR-06, FR-07): a code defined twice (<c>CATALOG-DUPLICATE-CODE</c>, with
/// the code and the location of both definitions), a Task outcome listed twice, a milestone without the fact it records (and a
/// non-milestone with one), a Not applicable or Missed outcome that records a completion Action, and a renewal, annuity or
/// maintenance Task type whose Completed outcome records none. A <c>notPayableAction</c> (task 405ad, rule 19) is for those three
/// categories only, and is not the Action of any outcome of the Task type. Codes are case-sensitive ordinal strings.</para>
/// <para>What a single file cannot know (that an Action a Task type records exists in some other catalog of the release) is checked by
/// <see cref="CatalogSet"/>.</para>
/// </remarks>
public static class CatalogLoader
{
    /// <summary>Loads a catalog from JSON text. <paramref name="source"/> names the file in diagnostics (may be empty).</summary>
    public static ContentLoadResult<CatalogDocument> Load(string json, string source = "")
    {
        var reader = new ContentReader(source);
        using var document = reader.Parse(json);
        CatalogDocument? catalog = null;
        if (document is not null && reader.IsObject(document.RootElement, string.Empty))
        {
            catalog = Read(reader, document.RootElement);
        }

        return new ContentLoadResult<CatalogDocument>(reader.ErrorCount == 0 ? catalog : null, reader.Diagnostics);
    }

    private static CatalogDocument Read(ContentReader reader, JsonElement root)
    {
        reader.Closed(root, string.Empty, "schemaVersion", "catalogId", "description", "assurance", "gaps", "actionTypes", "taskTypes", "referenceCodes");
        reader.SchemaVersion(root);

        var catalogId = reader.String(root, string.Empty, "catalogId", ContentPatterns.HyphenCode, 1, 64);
        var description = reader.OptionalString(root, string.Empty, "description", null, 1, 2000);
        var assurance = reader.Assurance(root);
        var gaps = reader.Gaps(root, string.Empty);

        var actionTypes = new List<CatalogActionType>();
        if (reader.TryArray(root, string.Empty, "actionTypes", required: true, 0, 2000, out var actionArray))
        {
            var firstIndexByCode = new Dictionary<string, int>(StringComparer.Ordinal);
            var index = 0;
            foreach (var item in actionArray.EnumerateArray())
            {
                var action = ReadActionType(reader, item, ContentReader.Child(ContentReader.Child(string.Empty, "actionTypes"), index));
                actionTypes.Add(action);
                ReportDuplicate(reader, firstIndexByCode, "actionTypes", index, action.Code, "Action type");
                index++;
            }
        }

        var taskTypes = new List<CatalogTaskType>();
        if (reader.TryArray(root, string.Empty, "taskTypes", required: true, 0, 2000, out var taskArray))
        {
            var firstIndexByCode = new Dictionary<string, int>(StringComparer.Ordinal);
            var index = 0;
            foreach (var item in taskArray.EnumerateArray())
            {
                var task = ReadTaskType(reader, item, ContentReader.Child(ContentReader.Child(string.Empty, "taskTypes"), index));
                taskTypes.Add(task);
                ReportDuplicate(reader, firstIndexByCode, "taskTypes", index, task.Code, "Task type");
                index++;
            }
        }

        CatalogReferenceCodes? referenceCodes = null;
        if (root.TryGetProperty("referenceCodes", out var referenceElement))
        {
            referenceCodes = ReadReferenceCodes(reader, referenceElement, ContentReader.Child(string.Empty, "referenceCodes"));
        }

        return new CatalogDocument(catalogId, description, assurance, gaps, actionTypes, taskTypes, referenceCodes);
    }

    private static void ReportDuplicate(ContentReader reader, Dictionary<string, int> firstIndexByCode, string list, int index, string code, string what)
    {
        if (code.Length == 0)
        {
            return;
        }

        if (firstIndexByCode.TryGetValue(code, out var first))
        {
            var firstPointer = ContentReader.Child(ContentReader.Child(ContentReader.Child(string.Empty, list), first), "code");
            reader.Error(
                "CATALOG-DUPLICATE-CODE",
                ContentReader.Child(ContentReader.Child(ContentReader.Child(string.Empty, list), index), "code"),
                what + " code '" + code + "' is already defined at " + firstPointer + "; a code identifies exactly one entry",
                code);
        }
        else
        {
            firstIndexByCode.Add(code, index);
        }
    }

    private static CatalogActionType ReadActionType(ContentReader reader, JsonElement item, string pointer)
    {
        if (!reader.IsObject(item, pointer))
        {
            return new CatalogActionType(string.Empty, string.Empty, default, new ContentScope([], [], []), null, [], []);
        }

        reader.Closed(item, pointer, "code", "label", "kind", "scope", "recordsFact", "facts", "migratedFrom");
        var code = reader.String(item, pointer, "code", ContentPatterns.DottedCode, 1, 100);
        var label = reader.String(item, pointer, "label", null, 1, 200);
        var kind = reader.Enum<CatalogActionKind>(item, pointer, "kind");
        var scope = reader.Scope(item, pointer, "scope", allowFilingTypes: false);
        var recordsFact = reader.OptionalString(item, pointer, "recordsFact", ContentPatterns.AssetDateFact, 1, 120);

        // A milestone records the asset date it carries (FR-04); no other kind may.
        if (kind == CatalogActionKind.Milestone && recordsFact is null && item.TryGetProperty("kind", out _))
        {
            reader.Error("CATALOG-MILESTONE-FACT", pointer, "a milestone Action type must declare recordsFact (the asset date it records)", code);
        }
        else if (kind != CatalogActionKind.Milestone && recordsFact is not null)
        {
            reader.Error("CATALOG-RECORDS-FACT", ContentReader.Child(pointer, "recordsFact"), "only a milestone Action type may declare recordsFact", code);
        }

        var facts = new List<CatalogDeclaredFact>();
        if (reader.TryArray(item, pointer, "facts", required: false, 1, 20, out var factArray))
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var index = 0;
            foreach (var factElement in factArray.EnumerateArray())
            {
                var factPointer = ContentReader.Child(ContentReader.Child(pointer, "facts"), index);
                if (reader.IsObject(factElement, factPointer))
                {
                    reader.Closed(factElement, factPointer, "name", "type", "required");
                    var fact = new CatalogDeclaredFact(
                        reader.String(factElement, factPointer, "name", ContentPatterns.FactName, 1, 64),
                        reader.Enum<CatalogFactType>(factElement, factPointer, "type"),
                        reader.Boolean(factElement, factPointer, "required"));
                    facts.Add(fact);
                    if (fact.Name.Length > 0 && !seen.Add(fact.Name))
                    {
                        reader.Error("CATALOG-DUPLICATE-FACT", ContentReader.Child(factPointer, "name"), "fact '" + fact.Name + "' is declared twice on Action type '" + code + "'", code);
                    }
                }

                index++;
            }
        }

        return new CatalogActionType(code, label, kind, scope, recordsFact, facts, reader.MigratedFrom(item, pointer));
    }

    private static CatalogTaskType ReadTaskType(ContentReader reader, JsonElement item, string pointer)
    {
        if (!reader.IsObject(item, pointer))
        {
            return new CatalogTaskType(string.Empty, string.Empty, default, [], null, []);
        }

        reader.Closed(item, pointer, "code", "label", "category", "completionOutcomes", "notPayableAction", "migratedFrom");
        var code = reader.String(item, pointer, "code", ContentPatterns.DottedCode, 1, 100);
        var label = reader.String(item, pointer, "label", null, 1, 200);
        var category = reader.Enum<CatalogTaskCategory>(item, pointer, "category");
        var isPeriodFee = category is CatalogTaskCategory.Renewal or CatalogTaskCategory.Annuity or CatalogTaskCategory.Maintenance;

        var outcomes = new List<CatalogCompletionOutcome>();
        var outcomesPointer = ContentReader.Child(pointer, "completionOutcomes");
        if (reader.TryArray(item, pointer, "completionOutcomes", required: true, 1, 6, out var outcomeArray))
        {
            var firstIndexByOutcome = new Dictionary<ContentCompletionOutcome, int>();
            var index = 0;
            foreach (var outcomeElement in outcomeArray.EnumerateArray())
            {
                var outcomePointer = ContentReader.Child(outcomesPointer, index);
                if (reader.IsObject(outcomeElement, outcomePointer))
                {
                    reader.Closed(outcomeElement, outcomePointer, "outcome", "completionAction");
                    var outcome = reader.Enum<ContentCompletionOutcome>(outcomeElement, outcomePointer, "outcome");
                    var completionAction = reader.OptionalString(outcomeElement, outcomePointer, "completionAction", ContentPatterns.DottedCode, 1, 100);
                    outcomes.Add(new CatalogCompletionOutcome(outcome, completionAction));

                    if (firstIndexByOutcome.TryGetValue(outcome, out var first))
                    {
                        reader.Error(
                            "CATALOG-DUPLICATE-OUTCOME",
                            ContentReader.Child(outcomePointer, "outcome"),
                            "outcome '" + ContentEnumNames.ToSchemaName(outcome) + "' is already listed at " + ContentReader.Child(outcomesPointer, first) + " on Task type '" + code + "'",
                            code);
                    }
                    else
                    {
                        firstIndexByOutcome.Add(outcome, index);
                    }

                    // Not applicable records no completion Action (FR-07); a miss is always the system TaskMissed Action (design 8.3).
                    if (completionAction is not null && outcome is ContentCompletionOutcome.NotApplicable or ContentCompletionOutcome.Missed)
                    {
                        reader.Error(
                            "CATALOG-OUTCOME-ACTION-FORBIDDEN",
                            outcomePointer,
                            "outcome '" + ContentEnumNames.ToSchemaName(outcome) + "' records no completion Action (Task type '" + code + "')",
                            code);
                    }
                }

                index++;
            }

            var completed = outcomes.FirstOrDefault(o => o.Outcome == ContentCompletionOutcome.Completed);
            if (completed is null)
            {
                reader.Error("CATALOG-MISSING-COMPLETED", outcomesPointer, "Task type '" + code + "' must list the Completed outcome", code);
            }
            else if (isPeriodFee && completed.CompletionActionCode is null)
            {
                reader.Error(
                    "CATALOG-COMPLETION-ACTION-REQUIRED",
                    outcomesPointer,
                    "a " + ContentEnumNames.ToSchemaName(category) + " Task type must declare the completion Action that Completed records (Task type '" + code + "')",
                    code);
            }
        }

        var notPayable = reader.OptionalString(item, pointer, "notPayableAction", ContentPatterns.DottedCode, 1, 100);
        if (notPayable is not null)
        {
            CheckNotPayable(reader, ContentReader.Child(pointer, "notPayableAction"), code, isPeriodFee, outcomes, notPayable);
        }

        return new CatalogTaskType(code, label, category, outcomes, notPayable, reader.MigratedFrom(item, pointer));
    }

    /// <summary>
    /// The Action that says a fee is not payable (task 405ad, rule 19): on a Task type for the fee of a period only, and another Action than the
    /// ones its outcomes record, so that a recorded Action says which of them it was.
    /// </summary>
    private static void CheckNotPayable(
        ContentReader reader, string pointer, string code, bool isPeriodFee, IReadOnlyList<CatalogCompletionOutcome> outcomes, string notPayable)
    {
        if (!isPeriodFee)
        {
            reader.Error("CATALOG-NOT-PAYABLE-CATEGORY", pointer, "only a renewal, annuity or maintenance Task type may declare notPayableAction (Task type '" + code + "')", code);
        }

        var same = outcomes.FirstOrDefault(o => string.Equals(o.CompletionActionCode, notPayable, StringComparison.Ordinal));
        if (same is not null)
        {
            reader.Error(
                "CATALOG-NOT-PAYABLE-ACTION",
                pointer,
                "notPayableAction '" + notPayable + "' is the Action that " + ContentEnumNames.ToSchemaName(same.Outcome) + " records on Task type '" + code + "'; a fee that is not payable has an Action of its own",
                notPayable);
        }
    }

    private static CatalogReferenceCodes ReadReferenceCodes(ContentReader reader, JsonElement element, string pointer)
    {
        if (!reader.IsObject(element, pointer))
        {
            return new CatalogReferenceCodes(string.Empty, [], []);
        }

        reader.Closed(element, pointer, "referenceRelease", "stages", "closedReasons");
        var release = reader.String(element, pointer, "referenceRelease", ReleasePattern, 1, 64);
        return new CatalogReferenceCodes(
            release,
            ReadReferenceList(reader, element, pointer, "stages"),
            ReadReferenceList(reader, element, pointer, "closedReasons"));
    }

    private static readonly ContentPattern ReleasePattern = new("reference release (name-yyyy.n)", @"^[a-z][a-z0-9-]*-[0-9]{4}\.[0-9]+\z");

    private static List<CatalogReferenceCode> ReadReferenceList(ContentReader reader, JsonElement parent, string pointer, string name)
    {
        var result = new List<CatalogReferenceCode>();
        if (!reader.TryArray(parent, pointer, name, required: false, 1, 200, out var array))
        {
            return result;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            var itemPointer = ContentReader.Child(ContentReader.Child(pointer, name), index);
            if (reader.IsObject(item, itemPointer))
            {
                reader.Closed(item, itemPointer, "code", "label");
                var code = reader.String(item, itemPointer, "code", ContentPatterns.Code, 1, 64);
                result.Add(new CatalogReferenceCode(code, reader.String(item, itemPointer, "label", null, 1, 200)));
                if (code.Length > 0 && !seen.Add(code))
                {
                    reader.Error("CATALOG-DUPLICATE-CODE", ContentReader.Child(itemPointer, "code"), "reference code '" + code + "' is listed twice in " + name, code);
                }
            }

            index++;
        }

        return result;
    }
}
