using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sprk.Bff.Api.Services.Rules.Recalculation;

/// <summary>
/// The per-line diff of a recalculation change set, as the Stored File (purpose Rules simulation report) holds it (task 413a-2; 413a
/// decision 4): one JSON document naming the run and listing its items. Counts are on the <c>sprk_rulesimulation</c> row, not here. The
/// same bytes for the same change set (fixed member order, no indentation), so a retried store meets its first attempt's blob.
/// Nothing about secure partitions is ever written (<see cref="SecureWaiting"/>).
/// </summary>
internal static class ChangeSetReport
{
    /// <summary>The report's schema marker; a later shape gets a new one.</summary>
    internal const string Schema = "spaarke.rules.recalculation-report/1";

    internal const string ContentType = "application/json";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = false,
    };

    /// <summary>The report bytes of <paramref name="changeSet"/>. The caller has checked it (<see cref="RecalculationChangeSet.Problem"/>).</summary>
    internal static byte[] Write(RecalculationChangeSet changeSet)
    {
        ArgumentNullException.ThrowIfNull(changeSet);
        var document = new ReportDocument(Schema, changeSet.RunId, changeSet.Items.Select(item => (ReportLine?)ToLine(item)).ToList());
        return JsonSerializer.SerializeToUtf8Bytes(document, Options);
    }

    /// <summary>
    /// The items of a stored report for <paramref name="runId"/>, or <see langword="null"/> when the bytes are not a well-formed report of
    /// that run: unknown members, another schema or run, an unknown kind, or an item that fails <see cref="ChangeSetItem.Problem"/>.
    /// Fails closed: a report that cannot be read whole is not read.
    /// </summary>
    internal static IReadOnlyList<ChangeSetItem>? Read(ReadOnlySpan<byte> bytes, Guid runId)
    {
        ReportDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<ReportDocument>(bytes, Options);
        }
        catch (JsonException)
        {
            return null;
        }

        if (document is null || document.Schema != Schema || document.RunId != runId || document.Items is null)
            return null;

        var items = new List<ChangeSetItem>(document.Items.Count);
        foreach (var line in document.Items)
        {
            if (line is null || FromLine(line) is not { } item || item.Problem() is not null)
                return null;
            items.Add(item);
        }

        return items;
    }

    private static ReportLine ToLine(ChangeSetItem item) => new(
        KindName(item.Kind), item.TaskId, item.Column, item.Before, item.After,
        item.Key.SourceActionId, item.Key.RuleKey, item.Key.MemberKey, item.NewIntentId);

    private static ChangeSetItem? FromLine(ReportLine line)
    {
        if (line.SourceAction is not { } action || line.RuleKey is null || line.MemberKey is null)
            return null;

        var key = new ChangeSetMatchKey(action, line.RuleKey, line.MemberKey);
        return line.Kind switch
        {
            "changed" when line.Task is { } task && line.Column is { } column && line.After is { } after && line.NewIntentId is { } intent
                => ChangeSetItem.Changed(task, column, line.Before, after, key, intent),
            "created" when line.Task is null && line.Column is null && line.Before is null && line.NewIntentId is { } intent
                => ChangeSetItem.Created(key, intent, line.After),
            "superseded" when line.Task is { } task && line.Column is null && line.Before is null && line.After is null && line.NewIntentId is null
                => ChangeSetItem.Superseded(task, key),
            _ => null,
        };
    }

    private static string KindName(ChangeSetItemKind kind) => kind switch
    {
        ChangeSetItemKind.Changed => "changed",
        ChangeSetItemKind.Created => "created",
        ChangeSetItemKind.Superseded => "superseded",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a change-set item kind."),
    };

    private sealed record ReportDocument(string? Schema, Guid RunId, List<ReportLine?>? Items);

    private sealed record ReportLine(
        string? Kind, Guid? Task, string? Column, DateOnly? Before, DateOnly? After,
        Guid? SourceAction, string? RuleKey, string? MemberKey, string? NewIntentId);
}
