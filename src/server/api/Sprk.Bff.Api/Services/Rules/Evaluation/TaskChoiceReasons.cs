using System.Text.Encodings.Web;
using System.Text.Json;
using Spaarke.Rules.Evaluation;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// The text a person gave for leaving out a Task (spaarke-rules-engine-r1 task 408b-2): one field-secured column of the run rows, <see cref="Column"/>, which holds for each such
/// Task its rule key, its member key, its right and the reason. The run document (<see cref="RunRecorder.ResultColumn"/>) says only whether there is one.
/// </summary>
/// <remarks>
/// <para><b>With the choice, or not at all.</b> <see cref="TextOf"/> gives the value for the same create or conditional write that stores the choice; every row that keeps a choice
/// takes it from there. Nothing changes it afterwards, also when the Task is created after all: the entry is marked, and the reason stays as it is, for the same readers. It is in no
/// other row, so it goes when the row goes.</para>
/// <para><b>Read</b> for one person at a time, through <see cref="LeftOutTaskVisibility.ReasonAsync"/> alone (<c>LeftOutTaskOutputGuardTests</c>). A text that is not there or does not
/// match says nothing about the choice, which counts all the same.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="RulesRunState"/>, the run document. (2) Extension: everybody who can read a run row reads that
/// document, and Dataverse secures a column, not a part of its text. (3) Cost of doing nothing: a person's reason is asked for and kept nowhere once the Action is recorded.</para>
/// </remarks>
internal static class TaskChoiceReasons
{
    /// <summary>The column. <c>scripts/rules/Deploy-RulesTaskChoiceReasonColumn.ps1</c> creates it.</summary>
    internal const string Column = "sprk_taskchoicereasons";

    /// <summary>Its width; the same number as in the script. A list that does not fit is refused, never cut.</summary>
    internal const int MaxLength = 50_000;

    private const string SchemaId = "spaarke.rules.task-choice-reasons/1";

    // The text is stored as it was typed: the default encoder writes six characters for one letter outside ASCII. It is never put into a page as it is.
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Whether every reason is short enough, and all of them together fit the column. Asked before anything is stored.</summary>
    internal static bool Fit(IReadOnlyList<TaskChoiceEntry> entries) =>
        entries.All(entry => entry.Reason is not { Length: > TaskChoiceDoor.MaxReasonLength }) && TextOf(entries) is not { Length: > MaxLength };

    /// <summary>The value of the column for <paramref name="entries"/>; null when no Task has a reason, and then the column stays empty.</summary>
    internal static string? TextOf(IReadOnlyList<TaskChoiceEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var reasons = entries.Where(entry => entry.Reason is not null)
            .Select(entry => new Entry { RuleKey = entry.RuleKey, MemberKey = entry.MemberKey, RightId = entry.RightId, Reason = entry.Reason }).ToList();
        return reasons.Count == 0 ? null : JsonSerializer.Serialize(new Document { Schema = SchemaId, Reasons = reasons }, Options);
    }

    /// <summary>The reason of <paramref name="task"/> in <paramref name="text"/>; null when the text cannot be read or has not exactly one reason for that Task.</summary>
    internal static string? ReasonOf(string? text, RunLeftOutTask task)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (string.IsNullOrWhiteSpace(text))
            return null;
        try
        {
            var stored = JsonSerializer.Deserialize<Document>(text, Options);
            var matching = stored is { Schema: SchemaId, Reasons: { } reasons }
                ? reasons.Where(entry => entry is not null && string.Equals(entry.RuleKey, task.RuleKey, StringComparison.Ordinal)
                                         && string.Equals(entry.MemberKey, task.MemberKey, StringComparison.Ordinal)
                                         && Guid.TryParseExact(entry.RightId, "D", out var right) && right == task.RightId).ToList()
                : [];
            return matching is [{ Reason: { } reason }] && !string.IsNullOrWhiteSpace(reason) ? reason : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Classes, not records: nothing prints them.
    private sealed class Document
    {
        public string? Schema { get; init; }

        public IReadOnlyList<Entry>? Reasons { get; init; }
    }

    private sealed class Entry
    {
        public string? RuleKey { get; init; }

        public string? MemberKey { get; init; }

        public string? RightId { get; init; }

        public string? Reason { get; init; }
    }
}
