using System.Text.Json.Nodes;

namespace Sprk.Onboarding.Job.Stages.Validate.Checks;

/// <summary>What a check counts of one table: its rows, the rejected ones, and the findings by field and code.</summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="SchemaCheck"/> counts the same in its own loop. Extension:
/// the counts there are locals. Cost of doing nothing: three more copies of one form of the report.</remarks>
/// <param name="rows">How many rows the table has.</param>
internal sealed class FindingCounts(long rows)
{
    private readonly Dictionary<(string Field, string Code), long> _findings = [];
    private long _rejected;
    private bool _isRejected;

    /// <summary>The findings that follow are of the next row.</summary>
    public void NextRow() => _isRejected = false;

    public void Reject(string field, string code)
    {
        _rejected += _isRejected ? 0 : 1;
        _isRejected = true;
        Warn(field, code);
    }

    public void Warn(string field, string code) => _findings[(field, code)] = _findings.GetValueOrDefault((field, code)) + 1;

    /// <summary>The counts, the findings in ordinal order.</summary>
    public JsonObject ToJson() => new()
    {
        ["rows"] = rows,
        ["rejected"] = _rejected,
        ["findings"] = new JsonArray([.. _findings
            .OrderBy(count => count.Key.Field, StringComparer.Ordinal).ThenBy(count => count.Key.Code, StringComparer.Ordinal)
            .Select(count => (JsonNode)new JsonObject { ["field"] = count.Key.Field, ["code"] = count.Key.Code, ["count"] = count.Value })]),
    };
}
