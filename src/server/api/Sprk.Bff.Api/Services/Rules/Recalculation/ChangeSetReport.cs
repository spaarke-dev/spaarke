using System.Text.Json;
using System.Text.Json.Serialization;
using Sprk.Bff.Api.Services.Rules.Evaluation;

namespace Sprk.Bff.Api.Services.Rules.Recalculation;

/// <summary>
/// The per-line diff of a recalculation change set, as the Stored File (purpose Rules simulation report) holds it (task 413a-2; 413a
/// decision 4): one JSON document naming the run and its release and listing its items. Counts are on the <c>sprk_rulesimulation</c> row,
/// not here. The same bytes for the same change set (fixed member order, no indentation), so a retried store meets its first attempt's blob
/// and a recompute under the same run id gives the same report (task 413a-3). Nothing about secure partitions is ever written
/// (<see cref="SecureWaiting"/>).
/// </summary>
/// <remarks>Schema <c>/2</c> (task 413a-3, design escalation D8): the set's release, and on each changed line the new rule version and content
/// hash and the Task's stamp before the change (ids and hashes only); D10/D11: claim-only lines and their count (<c>claimOnlyCount</c>), and
/// the engine and calendar versions current at compute on every changed and claim-only line. A <c>/1</c> report is not read. Task 413a-4
/// (413a-3 notes section 12): <c>notSelectedCount</c>, the K3 rows counted under <c>rules.recalc.row_not_selected</c> (a count of non-secure
/// rows; part of the row's error count). A <c>/2</c> report written before it reads as 0. Task 411c S2 (uac-r2 F2 of ruling C): <c>actionRight</c> on
/// each changed and claim-only line, the right of the source Action's trusted evaluate run at compute (an id; absent in an earlier <c>/2</c> report,
/// which apply and rollback then refuse for every Task rather than trust). Task 405n: <c>origin</c> (<c>release</c> or <c>correctedDate</c>) and
/// <c>renewals</c> (<see cref="ActionRenewalInputs"/>), both absent in an earlier <c>/2</c> report, which is read as one that does not say. An earlier build
/// does not know the two members, so it refuses such a report whole (<c>rules.recalc.invalid</c>) and writes nothing. Also task 405n: <c>unchanged</c> lines
/// (<see cref="ChangeSetItemKind.Unchanged"/>), present only where a held change of the date is open. A report without one reads as before; an earlier build does
/// not know the kind and refuses a report that has one, the same way. Slice 2g: a <c>claimOnly</c> line of a renewal period's Task is not written any more, and a
/// report that has one is refused whole (<see cref="ChangeSetItem.IsGuardedPeriodTask"/>); the change set is calculated again. Task 405ad: <c>answeringAction</c> on a
/// date whose plan is another Action's than the Task's source Action, and <c>omitted</c>, the Actions left out with their codes. Both absent when there are none; an
/// earlier build knows neither, so it refuses such a report whole. The same holds for <c>notCalculated</c> (<see cref="NotCalculatedActions"/>: codes and counts, no id), and for <c>leftOutByPerson</c> of task 408b-2
/// (<see cref="LeftOutTaskDate"/>: ids, keys and dates; where the earlier date was from is absent in one that does not say).</remarks>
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
        var document = new ReportDocument(
            Schema, changeSet.RunId, changeSet.ReleaseId, changeSet.ClaimOnlyCount, changeSet.Items.Select(item => (ReportLine?)ToLine(item)).ToList())
        {
            NotSelectedCount = changeSet.NotSelectedCount,
            Origin = changeSet.Origin is { } origin ? OriginName(origin) : null,
            Renewals = changeSet.Renewals.Count == 0 ? null : changeSet.Renewals.OrderBy(r => r.ActionId).ToList<ActionRenewalInputs?>(),
            Omitted = changeSet.Omitted.Count == 0 ? null : changeSet.Omitted.OrderBy(o => o.ActionId).ToList<OmittedAction?>(),
            NotCalculated = changeSet.NotCalculated.Count == 0 ? null : changeSet.NotCalculated.OrderBy(n => n.Code, StringComparer.Ordinal).ToList<NotCalculatedActions?>(),
            LeftOutByPerson = changeSet.LeftOutByPerson.Count == 0 ? null : changeSet.LeftOutByPerson
                .OrderBy(l => l.Key.SourceActionId).ThenBy(l => l.Key.RuleKey, StringComparer.Ordinal).ThenBy(l => l.Key.MemberKey, StringComparer.Ordinal).ToList<LeftOutTaskDate?>(),
        };
        return JsonSerializer.SerializeToUtf8Bytes(document, Options);
    }

    /// <summary>
    /// The release and items of a stored report for <paramref name="runId"/>, or <see langword="null"/> when the bytes are not a well-formed
    /// report of that run: unknown members, another schema or run, no release, an unknown kind, a claim-only count that is not the number of
    /// claim-only lines, a negative not-selected count, an unknown origin, an empty entry of renewal inputs, or an item that fails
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
            || string.IsNullOrWhiteSpace(document.ReleaseId) || document.NotSelectedCount < 0)
            return null;

        ChangeSetOrigin? origin = document.Origin switch
        {
            null => null,
            ReleaseOrigin => ChangeSetOrigin.Release,
            CorrectedDateOrigin => ChangeSetOrigin.CorrectedDate,
            _ => (ChangeSetOrigin)0, // a value this build does not know
        };
        if (origin == 0 || document.Renewals?.Any(r => r is null) == true || document.Omitted?.Any(o => o is null || o.Problem() is not null) == true
            || document.NotCalculated?.Any(n => n is null || n.Problem() is not null) == true
            || document.LeftOutByPerson?.Any(l => l is null || l.Problem() is not null) == true)
            return null;

        var items = new List<ChangeSetItem>(document.Items.Count);
        foreach (var line in document.Items)
        {
            if (line is null || FromLine(line)?.AnsweredBy(line.AnsweringAction) is not { } item || item.Problem() is not null)
                return null;
            items.Add(item);
        }

        if (document.ClaimOnlyCount != items.Count(i => i.Kind == ChangeSetItemKind.ClaimOnly))
            return null;

        return new ChangeSetReportContent(document.ReleaseId, items)
        {
            NotSelectedCount = document.NotSelectedCount,
            Origin = origin,
            Renewals = document.Renewals?.Select(r => r!).ToList() ?? [],
            Omitted = document.Omitted?.Select(o => o!).ToList() ?? [],
            NotCalculated = document.NotCalculated?.Select(n => n!).ToList() ?? [],
            LeftOutByPerson = document.LeftOutByPerson?.Select(l => l!).ToList() ?? [],
        };
    }

    private const string ReleaseOrigin = "release";
    private const string CorrectedDateOrigin = "correctedDate";

    private static string OriginName(ChangeSetOrigin origin) => origin switch
    {
        ChangeSetOrigin.Release => ReleaseOrigin,
        ChangeSetOrigin.CorrectedDate => CorrectedDateOrigin,
        _ => throw new ArgumentOutOfRangeException(nameof(origin), origin, "Not a change-set origin."),
    };

    private static ReportLine ToLine(ChangeSetItem item) => new(
        KindName(item.Kind), item.TaskId, item.Column, item.Before, item.After,
        item.Key.SourceActionId, item.Key.RuleKey, item.Key.MemberKey, item.NewIntentId,
        item.NewRuleVersion, item.NewContentHash, item.NewEngineVersion, item.NewCalendarVersion,
        item.BeforeStamp is { } stamp
            ? new ReportStamp(stamp.RuleVersion, stamp.ReleaseId, stamp.ContentHash, stamp.EngineVersion, stamp.CalendarVersion)
            : null)
    {
        ActionRight = item.ActionRightId,
        AnsweringAction = item.AnsweringActionId,
    };

    private static ChangeSetItem? FromLine(ReportLine line)
    {
        if (line.SourceAction is not { } action || line.RuleKey is null || line.MemberKey is null)
            return null;

        var key = new ChangeSetMatchKey(action, line.RuleKey, line.MemberKey);
        var noStamps = line.NewRuleVersion is null && line.NewContentHash is null && line.BeforeStamp is null && line.ActionRight is null
                       && line.NewEngineVersion is null && line.NewCalendarVersion is null;
        return line.Kind switch
        {
            "changed" when line.Task is { } task && line.Column is { } column && line.After is { } after && line.NewIntentId is { } intent
                           && line.NewRuleVersion is { } version && line.NewContentHash is { } hash
                           && line.BeforeStamp is { RuleVersion: { } v, ReleaseId: { } r, ContentHash: { } h } before
                => ChangeSetItem.Changed(task, column, line.Before, after, key, intent, version, hash,
                    new ChangeSetStamp(v, r, h) { EngineVersion = before.EngineVersion, CalendarVersion = before.CalendarVersion },
                    line.NewEngineVersion, line.NewCalendarVersion, line.ActionRight),
            "claimOnly" when line.Task is { } task && line.Column is null && line.Before is null && line.After is null && line.NewIntentId is { } intent
                             && line.NewRuleVersion is { } version && line.NewContentHash is { } hash && line.BeforeStamp is null
                => ChangeSetItem.ClaimOnly(task, key, intent, version, hash, line.NewEngineVersion, line.NewCalendarVersion, line.ActionRight),
            "unchanged" when line.Task is { } task && line.Column is { } column && line.After is { } date && line.Before == date && line.NewIntentId is null
                             && line.NewRuleVersion is { } version && line.NewContentHash is { } hash && line.BeforeStamp is null
                => ChangeSetItem.Unchanged(task, column, date, key, version, hash, line.NewEngineVersion, line.NewCalendarVersion, line.ActionRight),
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
        ChangeSetItemKind.ClaimOnly => "claimOnly",
        ChangeSetItemKind.Unchanged => "unchanged",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a change-set item kind."),
    };

    private sealed record ReportDocument(string? Schema, Guid RunId, string? ReleaseId, int ClaimOnlyCount, List<ReportLine?>? Items)
    {
        /// <summary>Task 413a-4: the K3 not-selected count; absent in an earlier <c>/2</c> report, read as 0.</summary>
        public int NotSelectedCount { get; init; }

        /// <summary>Task 405n: why the set was computed; absent in an earlier report.</summary>
        public string? Origin { get; init; }

        /// <summary>Task 405n: what the set's renewal dates were made from; absent in an earlier report, and when there are none.</summary>
        public List<ActionRenewalInputs?>? Renewals { get; init; }

        /// <summary>Task 405ad: the Actions left out; absent when there are none.</summary>
        public List<OmittedAction?>? Omitted { get; init; }

        /// <summary>Task 405ad: the Actions not calculated, by reason; absent when there are none, and in an earlier report.</summary>
        public List<NotCalculatedActions?>? NotCalculated { get; init; }

        /// <summary>Task 408b-2: the Tasks a person left out; absent when there are none, and in an earlier report.</summary>
        public List<LeftOutTaskDate?>? LeftOutByPerson { get; init; }
    }

    private sealed record ReportLine(
        string? Kind, Guid? Task, string? Column, DateOnly? Before, DateOnly? After,
        Guid? SourceAction, string? RuleKey, string? MemberKey, string? NewIntentId,
        string? NewRuleVersion, string? NewContentHash, string? NewEngineVersion, string? NewCalendarVersion, ReportStamp? BeforeStamp)
    {
        /// <summary>Task 411c S2: the source Action's trusted run right (changed, claim-only and unchanged lines); absent in an earlier report.</summary>
        public Guid? ActionRight { get; init; }

        /// <summary>Task 405ad: the Action whose plan gives the date (changed and unchanged lines); absent when it is the source Action.</summary>
        public Guid? AnsweringAction { get; init; }
    }

    private sealed record ReportStamp(string? RuleVersion, string? ReleaseId, string? ContentHash, string? EngineVersion, string? CalendarVersion);
}

/// <summary>What a stored report holds: the set's release, its items, its not-selected count, its origin and its renewal inputs (<see cref="ChangeSetReport.Read"/>).</summary>
internal sealed record ChangeSetReportContent(string ReleaseId, IReadOnlyList<ChangeSetItem> Items)
{
    /// <summary>Task 413a-4: <see cref="RecalculationChangeSet.NotSelectedCount"/> as the report carries it.</summary>
    public int NotSelectedCount { get; init; }

    /// <summary>Task 405n: <see cref="RecalculationChangeSet.Origin"/> as the report carries it.</summary>
    public ChangeSetOrigin? Origin { get; init; }

    /// <summary>Task 405n: <see cref="RecalculationChangeSet.Renewals"/> as the report carries them.</summary>
    public IReadOnlyList<ActionRenewalInputs> Renewals { get; init; } = [];

    /// <summary>Task 405ad: <see cref="RecalculationChangeSet.Omitted"/> as the report carries it.</summary>
    public IReadOnlyList<OmittedAction> Omitted { get; init; } = [];

    /// <summary>Task 405ad: <see cref="RecalculationChangeSet.NotCalculated"/> as the report carries it.</summary>
    public IReadOnlyList<NotCalculatedActions> NotCalculated { get; init; } = [];

    /// <summary>Task 408b-2: <see cref="RecalculationChangeSet.LeftOutByPerson"/> as the report carries it.</summary>
    public IReadOnlyList<LeftOutTaskDate> LeftOutByPerson { get; init; } = [];
}
