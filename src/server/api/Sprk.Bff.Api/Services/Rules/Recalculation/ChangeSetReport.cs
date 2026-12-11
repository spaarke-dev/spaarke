using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sprk.Bff.Api.Services.Rules.Recalculation;

/// <summary>
/// The per-line diff of a recalculation change set, as the Stored File (purpose Rules simulation report) holds it (task 413a-2; 413a
/// decision 4): one JSON document naming the run and its release and listing its items. Counts are on the <c>sprk_rulesimulation</c> row,
/// not here. The same bytes for the same change set (fixed member order, no indentation), so a retried store meets its first attempt's blob
/// and a recompute under the same run id gives the same report (task 413a-3). Nothing about secure partitions is ever written
/// (<see cref="SecureWaiting"/>).
/// </summary>
/// <remarks>Schema <c>/2</c> (task 413a-3, design escalation D8): the set's release, and on each changed line the new rule version and content
/// hash and the Task's stamp before the change (ids and hashes only). A <c>/1</c> report is not read.</remarks>
internal static class ChangeSetReport
{
    /// <summary>The report's schema marker; a later shape gets a new one.</summary>
    internal const string Schema = "spaarke.rules.recalculation-report/2";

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
        var document = new ReportDocument(Schema, changeSet.RunId, changeSet.ReleaseId, changeSet.Items.Select(item => (ReportLine?)ToLine(item)).ToList());
        return JsonSerializer.SerializeToUtf8Bytes(document, Options);
    }

    /// <summary>
    /// The release and items of a stored report for <paramref name="runId"/>, or <see langword="null"/> when the bytes are not a well-formed
    /// report of that run: unknown members, another schema or run, no release, an unknown kind, or an item that fails
    /// <see cref="ChangeSetItem.Problem"/>. Fails closed: a report that cannot be read whole is not read.
    /// </summary>
    internal static ChangeSetReportContent? Read(ReadOnlySpan<byte> bytes, Guid runId)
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

        if (document is null || document.Schema != Schema || document.RunId != runId || document.Items is null
            || string.IsNullOrWhiteSpace(document.ReleaseId))
            return null;

        var items = new List<ChangeSetItem>(document.Items.Count);
        foreach (var line in document.Items)
        {
            if (line is null || FromLine(line) is not { } item || item.Problem() is not null)
                return null;
            items.Add(item);
        }

        return new ChangeSetReportContent(document.ReleaseId, items);
    }

    private static ReportLine ToLine(ChangeSetItem item) => new(
        KindName(item.Kind), item.TaskId, item.Column, item.Before, item.After,
        item.Key.SourceActionId, item.Key.RuleKey, item.Key.MemberKey, item.NewIntentId,
        item.NewRuleVersion, item.NewContentHash,
        item.BeforeStamp is { } stamp
            ? new ReportStamp(stamp.RuleVersion, stamp.ReleaseId, stamp.ContentHash, stamp.EngineVersion, stamp.CalendarVersion)
            : null);

    private static ChangeSetItem? FromLine(ReportLine line)
    {
        if (line.SourceAction is not { } action || line.RuleKey is null || line.MemberKey is null)
            return null;

        var key = new ChangeSetMatchKey(action, line.RuleKey, line.MemberKey);
        var noStamps = line.NewRuleVersion is null && line.NewContentHash is null && line.BeforeStamp is null;
        return line.Kind switch
        {
            "changed" when line.Task is { } task && line.Column is { } column && line.After is { } after && line.NewIntentId is { } intent
                           && line.NewRuleVersion is { } version && line.NewContentHash is { } hash
                           && line.BeforeStamp is { RuleVersion: { } v, ReleaseId: { } r, ContentHash: { } h } before
                => ChangeSetItem.Changed(task, column, line.Before, after, key, intent, version, hash,
                    new ChangeSetStamp(v, r, h) { EngineVersion = before.EngineVersion, CalendarVersion = before.CalendarVersion }),
            "created" when line.Task is null && line.Column is null && line.Before is null && line.NewIntentId is { } intent && noStamps
                => ChangeSetItem.Created(key, intent, line.After),
            "superseded" when line.Task is { } task && line.Column is null && line.Before is null && line.After is null && line.NewIntentId is null
                              && noStamps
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

    private sealed record ReportDocument(string? Schema, Guid RunId, string? ReleaseId, List<ReportLine?>? Items);

    private sealed record ReportLine(
        string? Kind, Guid? Task, string? Column, DateOnly? Before, DateOnly? After,
        Guid? SourceAction, string? RuleKey, string? MemberKey, string? NewIntentId,
        string? NewRuleVersion, string? NewContentHash, ReportStamp? BeforeStamp);

    private sealed record ReportStamp(string? RuleVersion, string? ReleaseId, string? ContentHash, string? EngineVersion, string? CalendarVersion);
}

/// <summary>What a stored report holds: the set's release and its items (<see cref="ChangeSetReport.Read"/>).</summary>
internal sealed record ChangeSetReportContent(string ReleaseId, IReadOnlyList<ChangeSetItem> Items);
