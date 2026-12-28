using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;

/// <summary>
/// spaarke-rules-engine-r1 task 500b-1: the storage contract of a docket candidate that does not depend on the candidate create kind. The
/// intake columns of <c>sprk_event</c> (the five of task 300 and the payload column added here) are writer-only (task 305): every generic
/// writer refuses them, whatever identity it writes as. The payload column is as wide as <see cref="CandidatePayload.MaxLength"/>, and the
/// catalog carries the candidate's type code.
/// </summary>
public sealed class CandidateStorageContractTests
{
    private const string Event = EngineEventColumns.Table;

    /// <summary>The intake columns, named here (not read from the list under test), so dropping one from the list fails.</summary>
    public static TheoryData<string> IntakeColumns()
    {
        var data = new TheoryData<string>();
        foreach (var column in new[]
                 {
                     "sprk_intakechannel", "sprk_confidenceband", "sprk_candidateid", "sprk_sourcedocument", "sprk_confirmationstate",
                     "sprk_candidatepayload", "sprk_candidatefinished",
                 })
        {
            data.Add(column);
        }

        return data;
    }

    [Theory(DisplayName = "500b-1 must-fire: every intake column, the payload included, is refused to every generic writer and every write identity")]
    [MemberData(nameof(IntakeColumns))]
    public void EveryIntakeColumn_IsWriterOnly(string column)
    {
        // Non-null first: `?.RefusalCode.Should()` would skip the assertion on a null refusal (task 411-pre).
        var refusal = RecordTableRules.RefuseWriterOnlyColumns(Event, [column]);
        refusal.Should().NotBeNull(column);
        refusal!.RefusalCode.Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode, column);
        RecordTableRules.RefuseWriterOnlyColumns(Event, [$" {column.ToUpperInvariant()} "])
            .Should().NotBeNull("a writer's key is compared normalised: {0} in another case is the same column", column);

        foreach (var identity in new[]
                 {
                     InheritedAccessPermission.WriteIdentity.AppOnly, InheritedAccessPermission.WriteIdentity.Caller,
                     InheritedAccessPermission.WriteIdentity.Playbook,
                 })
        {
            var asIdentity = InheritedAccessPermission.RefuseAppOnlyWrite(Event, [column], identity);
            asIdentity.Should().NotBeNull($"{column} as {identity}");
            asIdentity!.RefusalCode.Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode, $"{column} as {identity}");
        }
    }

    [Fact(DisplayName = "500b-1 must-not-fire: an ordinary event column, a neighbouring name and the payload name on another table are not refused")]
    public void OtherColumns_AreNotRefused()
    {
        foreach (var column in new[] { "sprk_description", "sprk_candidatepayloads", "xsprk_candidatepayload" })
            RecordTableRules.RefuseWriterOnlyColumns(Event, [column]).Should().BeNull(column);

        RecordTableRules.RefuseWriterOnlyColumns("sprk_todo", [EngineEventColumns.CandidatePayload]).Should().BeNull();
    }

    [Fact(DisplayName = "500b-1: the payload column the schema script adds is Memo and exactly CandidatePayload.MaxLength wide")]
    public void ThePayloadColumn_IsAsWideAsThePayloadLimit()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "rules", "Deploy-RulesEventSchema.ps1"));
        var spec = Regex.Match(script, @"@\{[^\r\n]*Kind = '(?<kind>\w+)'; Column = 'sprk_candidatepayload';[^\r\n]*Max = (?<max>\d+)");

        spec.Success.Should().BeTrue("the schema script declares sprk_candidatepayload in its column list");
        spec.Groups["kind"].Value.Should().Be("Memo");
        int.Parse(spec.Groups["max"].Value, System.Globalization.CultureInfo.InvariantCulture).Should().Be(CandidatePayload.MaxLength);
    }

    [Fact(DisplayName = "500b: the finished column the schema script adds is Yes/No")]
    public void TheFinishedColumn_IsYesNo()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "rules", "Deploy-RulesEventSchema.ps1"));
        Regex.Match(script, @"@\{[^\r\n]*Kind = '(?<kind>\w+)'; Column = 'sprk_candidatefinished';").Groups["kind"].Value.Should().Be("Boolean");
    }

    [Fact(DisplayName = "500b-1: the shared catalog carries the candidate's type code as a review Task type")]
    public void TheCatalog_CarriesTheCandidateType()
    {
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "content", "docketing", "catalog", "GENERIC.json")));
        var entries = catalog.RootElement.GetProperty("taskTypes").EnumerateArray()
            .Where(t => t.GetProperty("code").GetString() == DocketCandidate.TypeCode)
            .ToList();

        entries.Should().ContainSingle(DocketCandidate.TypeCode + " is declared once in catalog/GENERIC.json");
        entries[0].GetProperty("category").GetString().Should().Be("review");
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var git = Path.Combine(dir, ".git");
            if (System.IO.Directory.Exists(git) || File.Exists(git))
                return dir;
            dir = System.IO.Directory.GetParent(dir)?.FullName;
        }

        throw new InvalidOperationException("Repository root (.git) not found above " + AppContext.BaseDirectory);
    }
}
