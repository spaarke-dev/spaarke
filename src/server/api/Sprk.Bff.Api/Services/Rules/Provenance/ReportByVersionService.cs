using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Rules.Catalog;
using Sprk.Bff.Api.Services.Rules.Execution;

namespace Sprk.Bff.Api.Services.Rules.Provenance;

/// <summary>
/// "How many Tasks did each rule version create, and how many are still open" (spaarke-rules-engine-r1 task 419; FR-27, FR-39). Aggregate
/// only: one row per (rule key, version, release) with two counts, never a Task id, name or record.
/// </summary>
/// <remarks>
/// <para><b>Per reader, at read time, after trimming (uac-r2 absent-record rules 1 and 2).</b> The Tasks are read through
/// <see cref="IDataverseUserClient"/>, so every request runs under the CALLER's own Dataverse security context and Dataverse returns only the
/// Tasks that caller may read. The counts are computed from those rows in memory, per request: nothing is stored, cached or shared between
/// callers, and a Task the caller may not read is in no count, no row and no error text. An outsider's report equals an insider's minus the
/// walled Tasks, with nothing that counts them. A report that cannot be read as the caller (no user context, throttled, a fault, too many
/// rows) returns nothing at all, never a partial count.</para>
/// <para><b>Which rows.</b> Rows whose origin is Engine and that carry a rule key, whose event type is a catalog Task type
/// (<c>sprk_catalogkind</c> Task); system Actions the rules create are not Tasks and are not counted, nor are the engine's own <c>SYS.*</c> rows (a held
/// field change is a Task-kind type since release 2027.Q1-draft2, but not a rule's Task: uac-r2 pass 2 decision on F2-1). A row with no readable rule key, whole-number
/// version or release is left out (its stamp is incomplete; the log counts them). "Open" is a status that is not completed, closed, cancelled or transferred (Draft, Open, On Hold and Reassigned); a row whose
/// status cannot be read is created but not open.</para>
/// <para><b>Bound.</b> At most <see cref="MaxRows"/> rows are read; more is <see cref="ReportOutcome.TooLarge"/>, with no partial counts, and the
/// route says to narrow by rule key.</para>
/// <para><b>Logs (ADR-015).</b> Counts of rows and pages, outcomes and codes only.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>GET /api/v1/events</c> (a paged list of events as the caller; it
/// returns rows, filters by none of the stamps, and counts by none of them). (2) Extension: widening that list with stamp filters would put an
/// engine report on a person's list route; this service is the one read of the stamp columns for a count. (3) Cost of doing nothing: "which
/// open Tasks did US-PAT-OA-NONFINAL v6 create" has no answer (FR-27 acceptance).</para>
/// </remarks>
public sealed partial class ReportByVersionService
{
    /// <summary>The most rows one report reads (Dataverse pages of up to 5000).</summary>
    public const int MaxRows = 100_000;

    private const string ApiPrefix = "/api/data/v9.2/";
    private const string EventSet = "sprk_events";
    private const string StatusColumn = "statuscode";
    private const string EventTypeNavigation = "sprk_EventType_Ref";
    private const string TypeCodeColumn = "sprk_eventtypecode";

    private static readonly int TaskKind = (int)EventTypeCatalogKind.Task;

    private static readonly HashSet<int> NotOpenStatuses =
    [
        EventStatusCode.Completed, EventStatusCode.Closed, EventStatusCode.Cancelled, EventStatusCode.Transferred, EventStatusCode.NoFurtherAction,
    ];

    private readonly IDataverseUserClient _user;
    private readonly ILogger<ReportByVersionService> _logger;

    public ReportByVersionService(IDataverseUserClient user, ILogger<ReportByVersionService> logger)
    {
        _user = user;
        _logger = logger;
    }

    /// <summary>Whether <paramref name="ruleKey"/> is a rule key the report may filter by (the rule schema's key pattern).</summary>
    public static bool IsRuleKey(string? ruleKey) =>
        ruleKey is { Length: > 0 and <= 64 } && RuleKeyPattern().IsMatch(ruleKey);

    /// <summary>The report for the caller of the current request, optionally narrowed to one rule key.</summary>
    /// <param name="ruleKey">A valid rule key (<see cref="IsRuleKey"/>), or null for every rule.</param>
    public async Task<ReportResult> ReportAsync(string? ruleKey, CancellationToken ct)
    {
        if (ruleKey is not null && !IsRuleKey(ruleKey))
        {
            throw new ArgumentException("The rule key is not a rule key.", nameof(ruleKey));
        }

        var filter = $"{EngineEventColumns.Source} eq {EngineEventColumns.EngineSourceValue} and {EngineEventColumns.RuleKey} ne null";
        if (ruleKey is not null)
        {
            filter += $" and {EngineEventColumns.RuleKey} eq '{ruleKey}'"; // the key pattern admits no quote or escape character
        }

        var path = $"{EventSet}?$select={EngineEventColumns.RuleKey},{EngineEventColumns.RuleVersion},{EngineEventColumns.ReleaseId},{StatusColumn},{TypeCodeColumn}"
                   + $"&$expand={EventTypeNavigation}($select=sprk_catalogkind)&$filter={filter}";

        var counts = new Dictionary<(string Key, int Version, string Release), (int Created, int Open)>();
        var rows = 0;
        var pages = 0;
        var skipped = 0;
        string? next = path;
        while (next is not null)
        {
            DataverseUserResponse response;
            try
            {
                response = await _user.GetAsync(next, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("By-version report: the caller-scoped read faulted ({ExceptionType}); nothing returned", ex.GetType().Name);
                return new ReportResult(ReportOutcome.Unavailable, ErrorCode: ProvenanceErrors.ReportUnavailable);
            }

            if (!response.IsSuccess || response.Body is not { ValueKind: JsonValueKind.Object } body
                || !body.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
            {
                _logger.LogWarning("By-version report: the caller-scoped read failed ({Code}, status {Status}); nothing returned", response.ErrorCode, response.StatusCode);
                return new ReportResult(ReportOutcome.Unavailable, ErrorCode: ProvenanceErrors.ReportUnavailable);
            }

            pages++;
            foreach (var row in value.EnumerateArray())
            {
                if (++rows > MaxRows)
                {
                    _logger.LogWarning("By-version report: more than {MaxRows} rows are readable; nothing returned (narrow by rule key)", MaxRows);
                    return new ReportResult(ReportOutcome.TooLarge, ErrorCode: ProvenanceErrors.ReportTooLarge);
                }

                if (!IsTask(row) || IsSystemRow(row))
                {
                    continue;
                }

                if (!TryStamp(row, out var key, out var version, out var release))
                {
                    skipped++;
                    continue;
                }

                var slot = (key, version, release);
                counts.TryGetValue(slot, out var current);
                counts[slot] = (current.Created + 1, current.Open + (IsOpen(row) ? 1 : 0));
            }

            next = body.TryGetProperty("@odata.nextLink", out var link) && link.ValueKind == JsonValueKind.String ? RelativeOf(link.GetString()) : null;
            if (next is null && body.TryGetProperty("@odata.nextLink", out _))
            {
                // A next page exists but cannot be addressed: the counts so far are not the whole.
                _logger.LogWarning("By-version report: a next page could not be addressed; nothing returned");
                return new ReportResult(ReportOutcome.Unavailable, ErrorCode: ProvenanceErrors.ReportUnavailable);
            }
        }

        _logger.LogInformation("By-version report: {Rows} rows in {Pages} page(s), {Versions} rule version(s), {Skipped} with an incomplete stamp left out", rows, pages, counts.Count, skipped);
        var versions = counts
            .OrderBy(c => c.Key.Key, StringComparer.Ordinal)
            .ThenBy(c => c.Key.Version)
            .ThenBy(c => c.Key.Release, StringComparer.Ordinal)
            .Select(c => new RuleVersionCount(c.Key.Key, c.Key.Version, c.Key.Release, c.Value.Created, c.Value.Open))
            .ToList();
        return new ReportResult(ReportOutcome.Ok, new ByVersionReportResponse(versions));
    }

    private static bool IsTask(JsonElement row) =>
        row.TryGetProperty(EventTypeNavigation, out var type) && type.ValueKind == JsonValueKind.Object
        && type.TryGetProperty("sprk_catalogkind", out var kind) && kind.ValueKind == JsonValueKind.Number && kind.TryGetInt32(out var value) && value == TaskKind;

    /// <summary>A row of the engine's own <c>SYS.*</c> type (a held field change, a docket candidate), by its own type code, bound or not.</summary>
    private static bool IsSystemRow(JsonElement row) =>
        row.TryGetProperty(TypeCodeColumn, out var code) && code.ValueKind == JsonValueKind.String
        && code.GetString() is { } text && text.StartsWith(EngineEventCreator.SystemTypeCodePrefix, StringComparison.OrdinalIgnoreCase);

    private static bool IsOpen(JsonElement row) =>
        row.TryGetProperty(StatusColumn, out var status) && status.ValueKind == JsonValueKind.Number && status.TryGetInt32(out var value) && !NotOpenStatuses.Contains(value);

    private static bool TryStamp(JsonElement row, out string key, out int version, out string release)
    {
        key = release = string.Empty;
        version = 0;
        if (Text(row, EngineEventColumns.RuleKey) is not { } k || Text(row, EngineEventColumns.ReleaseId) is not { } r
            || !int.TryParse(Text(row, EngineEventColumns.RuleVersion), NumberStyles.None, CultureInfo.InvariantCulture, out version) || version < 1)
        {
            return false;
        }

        key = k;
        release = r;
        return true;
    }

    private static string? Text(JsonElement row, string column) =>
        row.TryGetProperty(column, out var element) && element.ValueKind == JsonValueKind.String && element.GetString() is { Length: > 0 } text && !string.IsNullOrWhiteSpace(text)
            ? text
            : null;

    /// <summary>The part of a next-page link after the Web API root, which is what <see cref="IDataverseUserClient.GetAsync"/> takes; null when it is not a link into this API.</summary>
    private static string? RelativeOf(string? link)
    {
        if (link is null)
        {
            return null;
        }

        var at = link.IndexOf(ApiPrefix, StringComparison.OrdinalIgnoreCase);
        return at < 0 ? null : link[(at + ApiPrefix.Length)..];
    }

    [GeneratedRegex("^[A-Z][A-Z0-9]*(-[A-Z0-9]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex RuleKeyPattern();
}
