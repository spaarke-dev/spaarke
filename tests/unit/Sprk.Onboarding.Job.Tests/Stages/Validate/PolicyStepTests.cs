using FluentAssertions;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Validate;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>Task 034: the operator's request becomes the policy of the batch, or the report says why not.</summary>
public class PolicyStepTests
{
    private const string Matters = "sprk_matter";
    private static readonly TriggerPolicyColumnCatalog Catalog = new(new TableDescriptorRegistry(TableDescriptorFile.Embedded(), RecordInvariants.Entries));
    private static readonly PolicyStep Step = new(Catalog);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void NoRequest_IsMissing(string? stored)
    {
        var outcome = Step.Decide(stored);

        outcome.Policy.Should().BeNull();
        outcome.Content.ToJsonString().Should().Be("""{"code":"ONBOARDING_TRIGGER_POLICY_MISSING"}""");
    }

    [Theory]
    [InlineData("not json", "request")]
    [InlineData("""{"preset":"another"}""", "preset")]
    [InlineData("""{"preset":"initial-import"}""", "recordCutoff")]
    [InlineData("""{"preset":"delta","recordCutoff":"2026-01-01"}""", "recordCutoff")]
    [InlineData("""{"preset":"custom","document":{}}""", "document")]
    public void ARequestThatCannotBeRead_IsInvalid_AndNamesTheField(string stored, string field)
    {
        var outcome = Step.Decide(stored);

        outcome.Policy.Should().BeNull();
        outcome.Content.ToJsonString().Should().Be($$"""{"code":"ONBOARDING_TRIGGER_POLICY_INVALID","invalidField":"{{field}}"}""");
    }

    [Fact]
    public void APreset_IsExpandedOverTheJobsTables()
    {
        var initial = Step.Decide("""{"preset":"initial-import","recordCutoff":"2026-01-01"}""");
        var delta = Step.Decide("""{"preset":"delta"}""");

        initial.Policy!.Hash.Should().Be(TriggerPolicyPresets.InitialImport(new DateOnly(2026, 1, 1), Catalog).Hash);
        initial.Content.ToJsonString().Should().Be("""{"preset":"initial-import","recordCutoff":"2026-01-01"}""");
        delta.Policy!.Hash.Should().Be(TriggerPolicyPresets.Delta(Catalog).Hash);
        delta.Policy.Tables.Keys.Should().BeEquivalentTo(Catalog.Tables);
    }

    [Fact]
    public void ACustomDocument_IsCheckedAgainstTheJobsColumns()
    {
        var document = TriggerPolicyPresets.InitialImport(new DateOnly(2026, 1, 1), Catalog).ToCanonicalJson();

        var valid = Step.Decide($$"""{"preset":"custom","document":{{document}}}""");
        var unknown = Step.Decide($$"""{"preset":"custom","document":{{document.Replace("sprk_openeddate", "sprk_nosuchdate", StringComparison.Ordinal)}}}""");

        valid.Policy!.ToCanonicalJson().Should().Be(document);
        unknown.Policy.Should().BeNull();
        unknown.Content["code"]!.GetValue<string>().Should().Be("ONBOARDING_TRIGGER_POLICY_INVALID");
        unknown.Content["errors"]!.AsArray().Should().NotBeEmpty().And.OnlyContain(error => error!["column"]!.GetValue<string>() == "sprk_nosuchdate");
    }

    [Fact]
    public void ACustomDocumentThatStampsATableWithoutTheStamp_IsReportedWithItsCode()
    {
        var outcome = Step.Decide(
            """{"preset":"custom","document":{"schemaVersion":1,"default":"baseline","columns":{"sprk_document":{}},"tables":{"sprk_document":{"dontMonitorWhen":[{"name":"all","when":[]}]}}}}""");

        outcome.Policy.Should().BeNull();
        outcome.Content["errors"]!.AsArray().Should().ContainSingle().Which!["code"]!.GetValue<string>()
            .Should().Be(TriggerPolicyValidator.UnknownFlagTableCode);
    }

    [Theory]
    [InlineData(1L, "2026-01-01T00:00:00+00:00", false, "Live")]
    [InlineData(1L, "2026-01-01T00:00:00+14:00", false, "Live")] // the day the source shows
    [InlineData(1L, "2025-12-31T23:59:59-12:00", false, "Baselined")]
    [InlineData(1L, null, false, "Baselined")]
    [InlineData(2L, "2026-01-01T00:00:00+00:00", false, "DontMonitor")]
    [InlineData(2L, "2026-01-01T00:00:00+00:00", true, "Baselined")] // an existing record is not stamped
    public void ARow_IsLiveBaselinedOrStamped(long status, string? opened, bool exists, string expected)
    {
        var policy = Step.Decide("""{"preset":"initial-import","recordCutoff":"2026-01-01"}""").Policy!;
        var row = new AcceptedRow(new StagedRowPosition(0, 1), "7", exists ? Guid.NewGuid() : null, exists ? "5" : null,
            new Dictionary<string, object?> { ["statuscode"] = status, ["sprk_openeddate"] = opened });

        PolicyStep.MonitoringOf(policy, Matters, row).ToString().Should().Be(expected);
    }

    [Fact]
    public void ARowUnderDelta_IsLive() =>
        PolicyStep.MonitoringOf(
            Step.Decide("""{"preset":"delta"}""").Policy!, Matters,
            new AcceptedRow(new StagedRowPosition(0, 1), "7", null, null, new Dictionary<string, object?> { ["statuscode"] = 2L }))
            .ToString().Should().Be("Live");
}
