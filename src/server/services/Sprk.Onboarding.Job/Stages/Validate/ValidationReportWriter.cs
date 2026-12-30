using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>
/// Stores a validation report in its canonical form under the hash of its bytes, and a note on this validation in the one place that is
/// replaced. It takes the parts as they are and runs no check.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: none writes a report whose bytes decide its hash. Extension: the
/// summaries' writers serialise as they come. Cost of doing nothing: a batch has no report that can be approved.</remarks>
public sealed class ValidationReportWriter(IStagingStore staging, IOptions<ValidationOptions> options)
{
    /// <summary>The largest profile section that is copied, in canonical bytes.</summary>
    internal const int MaxProfileSectionBytes = 512 * 1024;

    private const int SchemaVersion = 1;

    /// <summary>Stores the report, then the note that the run <paramref name="validateRunId"/> wrote it.</summary>
    /// <returns>The SHA-256 of the stored bytes in lower-case hex: the batch's report hash.</returns>
    /// <exception cref="ArgumentException">The parts contradict each other.</exception>
    /// <exception cref="StageRefusedException">The report is larger than <see cref="ValidationOptions.MaxReportBytes"/>; nothing is stored.</exception>
    public async Task<string> WriteAsync(ValidationReport report, Guid validateRunId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(report);
        Check(report);

        var bytes = CanonicalJson.Write(ToJson(report));
        if (bytes.Length > options.Value.MaxReportBytes)
        {
            throw new StageRefusedException(StageCodes.ReportTooLarge);
        }

        var sha256 = await staging.PutValidationReportAsync(report.BatchId, BinaryData.FromBytes(bytes), ct).ConfigureAwait(false);
        var latest = new JsonObject
        {
            ["blocked"] = report.Blocked,
            ["blockingChecks"] = Names(report.BlockingChecks),
            ["reportHash"] = sha256,
            ["validateRunId"] = validateRunId,
        };
        await staging.PutReportAsync(
            report.BatchId, StagingReportName.ValidationLatest, BinaryData.FromBytes(CanonicalJson.Write(latest)), overwrite: true, ct).ConfigureAwait(false);
        return sha256;
    }

    private static JsonObject ToJson(ValidationReport report) => new()
    {
        ["schemaVersion"] = SchemaVersion,
        ["batchId"] = report.BatchId.ToString("D"),
        ["extractRunId"] = report.ExtractRunId.ToString("D"),
        ["mapRunId"] = report.MapRunId.ToString("D"),
        ["mappingVersion"] = report.MappingVersion,
        ["mappingHash"] = report.MappingHash,
        ["blocked"] = report.Blocked,
        ["blockingChecks"] = Names(report.BlockingChecks),
        ["notBuilt"] = Names(report.NotBuilt),
        ["notRun"] = Members(report.NotRun, reason => reason),
        ["triggerPolicyHash"] = report.TriggerPolicyHash,
        ["fallbackTeam"] = report.FallbackTeam?.ToString("D"),
        ["fallbackTeamPeople"] = report.FallbackTeamPeople,
        ["tables"] = new JsonObject(report.Tables.Select(table => KeyValuePair.Create(table.Key, (JsonNode?)Table(report.MapRunId, table.Key, table.Value)))),
        ["forTheApprover"] = ApproverLines.Of(report.Sections, report.Tables.Keys),
        ["sections"] = Members(report.Sections, ReportList.Bounded),
        ["profile"] = Members(report.Profile, ProfileSection),
        ["checkedAtVerify"] = Names(report.CheckedAtVerify),
        ["rowsCsv"] = new JsonObject
        {
            ["name"] = report.RowsCsv.File.Name,
            ["sha256"] = report.RowsCsv.File.Sha256,
            ["rows"] = report.RowsCsv.Rows,
        },
    };

    private static JsonObject Table(Guid mapRunId, string name, ValidationReportTable table) => new()
    {
        ["in"] = table.In,
        ["filtered"] = table.Filtered,
        ["mapped"] = table.Mapped,
        ["rejected"] = table.Rejected,
        ["dropped"] = table.Dropped,
        ["skipped"] = table.Skipped,
        ["warned"] = table.Warned,
        ["accepted"] = table.Accepted.Rows,
        ["creates"] = table.Creates,
        ["updates"] = table.Updates,
        ["mappedTable"] = StagingPaths.MappedTable(mapRunId, name),
        ["decisionsTable"] = table.Decisions.StagedTable,
        ["decisionsSha256"] = table.Decisions.Sha256,
        ["contentSha256"] = table.Accepted.Sha256,
        ["live"] = table.Live,
        ["baselined"] = table.Baselined,
        ["dontMonitor"] = table.DontMonitor,
    };

    /// <summary>The section, or its size and hash in its place when it is over <see cref="MaxProfileSectionBytes"/>.</summary>
    private static JsonNode? ProfileSection(JsonNode? section)
    {
        var bytes = CanonicalJson.Write(section);
        return bytes.Length <= MaxProfileSectionBytes
            ? section?.DeepClone()
            : new JsonObject { ["omitted"] = true, ["bytes"] = bytes.Length, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)) };
    }

    private static JsonObject Members<T>(IReadOnlyDictionary<string, T> members, Func<T, JsonNode?> node) =>
        new(members.Select(member => KeyValuePair.Create(member.Key, node(member.Value))));

    private static JsonArray Names(IEnumerable<string> names) => new([.. names.Order(StringComparer.Ordinal).Select(name => (JsonNode)name)]);

    /// <summary>Refuses parts that do not belong together: a report that does not block states everything an approval rests on.</summary>
    private static void Check(ValidationReport report)
    {
        Require(report.BatchId != Guid.Empty && report.ExtractRunId != Guid.Empty && report.MapRunId != Guid.Empty, "The batch and its runs need an id.");
        Require(StagingPaths.IsValidSha256(report.MappingHash), "The mapping's hash is not a hash.");
        Require(report.Blocked ? report.BlockingChecks.Count + report.NotBuilt.Count + report.NotRun.Count > 0 : report.BlockingChecks.Count + report.NotRun.Count == 0,
            "A report blocks when, and only when, a check blocks or did not run.");
        Require(report.Blocked ? report.TriggerPolicyHash is null : StagingPaths.IsValidSha256(report.TriggerPolicyHash),
            "A report states the hash of the trigger policy when, and only when, it does not block.");
        Require(report.FallbackTeam != Guid.Empty && (report.FallbackTeam is not null || report.FallbackTeamPeople is null), "Only a team has people.");
        Require(report.Blocked || report.FallbackTeam is null || report.FallbackTeamPeople >= 1, "A report without people in the team blocks.");
        foreach (var (name, table) in report.Tables)
        {
            Require(table.Decisions.Table == name, "A table has the decisions of another one.");
            Require(table.Accepted.Rows == table.Mapped - table.Rejected - table.Dropped - table.Skipped, "The accepted rows are not the mapped ones that are left.");
            Require(report.Blocked || (table is { Creates: not null, Updates: not null, Live: not null, Baselined: not null, DontMonitor: not null }),
                "A report with an unknown count blocks.");
        }

        static void Require(bool holds, string otherwise)
        {
            if (!holds)
            {
                throw new ArgumentException(otherwise, nameof(report));
            }
        }
    }
}
