using Spaarke.Rules.Migration.Reports;

namespace Spaarke.Rules.Migration.Vocabulary;

/// <summary>
/// <c>vocabulary.json</c>: the name to candidate-code table with a review column (spike plan step 3).
/// It holds the distinct labels and codes the rules use (legacy vocabulary, not rule content), their
/// counts and the ids of the rules that create or test them. Candidate codes are proposals for review.
/// </summary>
public sealed class VocabularyReport(VocabularyResult result)
{
    public const string Unreviewed = "unreviewed";

    public string Render()
    {
        var json = new ReportJson("spaarke.rules.migration.vocabulary/1");
        var w = json.Writer;

        w.WriteStartObject("summary");
        WriteNameSummary(w, "actionNames", result.ActionNames, result.ActionSpelling);
        WriteNameSummary(w, "taskLabels", result.TaskLabels, result.TaskSpelling);
        w.WriteStartObject("outcomeLabels");
        w.WriteNumber("rawDistinct", result.OutcomeLabelSpelling.RawDistinct);
        w.WriteNumber("cleanDistinct", result.OutcomeLabelSpelling.CleanDistinct);
        w.WriteNumber("normalisedDistinct", result.OutcomeLabelSpelling.NormalisedDistinct);
        w.WriteNumber("mergedByWhitespaceOrCase", result.OutcomeLabelSpelling.RawDistinct - result.OutcomeLabelSpelling.NormalisedDistinct);
        w.WriteString("note", "Every outcome type together: new Actions, new tasks, task updates and IP updates.");
        w.WriteEndObject();
        w.WriteStartObject("documentCodes");
        w.WriteNumber("distinct", result.DocumentCodes.Count);
        json.Counts("byOffice", result.DocumentCodesByOffice);
        w.WriteEndObject();
        w.WriteNumber("documentDescriptions", result.DocumentDescriptions.Count);
        w.WriteNumber("codeCollisions", result.Collisions.Count);
        w.WriteString("codes", "Candidate codes are proposals for review. Identity is by code, never by label (design 6.7).");
        w.WriteEndObject();

        w.WriteStartObject("references");
        WriteResolution(w, "taskSubject", result.SubjectReferences);
        WriteResolution(w, "actionType", result.ActionTypeReferences);
        w.WriteEndObject();

        w.WriteStartObject("statuses");
        json.Rows("tested", result.StatusesTested);
        json.Rows("written", result.StatusesWritten);
        w.WriteEndObject();

        w.WriteStartObject("picklists");
        foreach (var (field, values) in result.Picklists)
        {
            w.WriteStartObject(field);
            w.WriteNumber("distinct", values.Count);
            w.WriteNumber("distinctWithNullSpellingsMerged", values.Count(v => !v.NullLiteral) + (values.Any(v => v.NullLiteral) ? 1 : 0));
            w.WriteNumber("testPairsAsStored", result.PicklistPairsAsStored[field]);
            w.WriteNumber("testPairsCleaned", result.PicklistPairsCleaned[field]);
            json.Rows("values", values);
            w.WriteEndObject();
        }

        w.WriteEndObject();

        w.WriteStartObject("docCodeMaster");
        w.WriteNumber("codes", result.DocCodeMasterCount);
        json.Strings("unusedByConditions", result.DocCodeMasterUnused);
        w.WriteEndObject();

        w.WriteStartObject("collisions");
        foreach (var (code, keys) in result.Collisions)
        {
            json.Strings(code, keys);
        }

        w.WriteEndObject();

        json.Rows("actionNames", result.ActionNames.Select(NameRow.From));
        json.Rows("taskLabels", result.TaskLabels.Select(NameRow.From));
        json.Rows("documentCodes", result.DocumentCodes.Select(SignalRow.From));
        json.Rows("documentDescriptions", result.DocumentDescriptions);

        return json.Finish();
    }

    private static void WriteNameSummary(System.Text.Json.Utf8JsonWriter w, string name, IReadOnlyList<NameEntry> entries, SpellingStats stats)
    {
        w.WriteStartObject(name);
        w.WriteNumber("createdDistinct", entries.Count(e => e.CreatedBy.Count > 0));
        w.WriteNumber("referencedButNeverCreated", entries.Count(e => e.CreatedBy.Count == 0));
        w.WriteNumber("rawDistinct", stats.RawDistinct);
        w.WriteNumber("cleanDistinct", stats.CleanDistinct);
        w.WriteNumber("normalisedDistinct", stats.NormalisedDistinct);
        w.WriteNumber("mergedByWhitespaceOrCase", stats.RawDistinct - stats.NormalisedDistinct);
        w.WriteNumber("keysWithSeveralSpellings", stats.KeysWithSeveralSpellings);
        w.WriteEndObject();
    }

    private static void WriteResolution(System.Text.Json.Utf8JsonWriter w, string name, ReferenceResolution r)
    {
        w.WriteStartObject(name);
        w.WriteNumber("total", r.Total);
        w.WriteNumber("resolved", r.Resolved);
        w.WriteNumber("resolvedAmbiguous", r.Ambiguous);
        w.WriteNumber("dangling", r.Dangling);
        w.WriteNumber("distinctDangling", r.DistinctDangling);
        w.WriteNumber("creatorInOtherJurisdiction", r.OtherJurisdiction);
        w.WriteEndObject();
    }

    private sealed record NameRow(string Key, string[] Spellings, string Code, long[]? CreatedBy, long[]? ReferencedBy, string[]? Flags, string Review)
    {
        public static NameRow From(NameEntry e) => new(
            e.Key,
            e.Spellings.ToArray(),
            e.Code,
            e.CreatedBy.Count == 0 ? null : e.CreatedBy.ToArray(),
            e.ReferencedBy.Count == 0 ? null : e.ReferencedBy.ToArray(),
            e.Flags.Count == 0 ? null : e.Flags.ToArray(),
            Unreviewed);
    }

    private sealed record SignalRow(string Value, string Office, string Code, string KindGuess, IReadOnlyDictionary<string, int> Operators, long[] RuleIds, string Review)
    {
        public static SignalRow From(SignalEntry e) => new(e.Value, e.Office, e.Code, e.KindGuess, e.Operators, e.RuleIds.ToArray(), Unreviewed);
    }
}
