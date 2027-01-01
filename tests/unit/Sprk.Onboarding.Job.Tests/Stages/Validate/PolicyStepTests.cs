using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Rows;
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
    [InlineData(1L, "2026-01-01T00:00:00+14:00", false, "Live")] // this column keeps the day as written
    [InlineData(1L, "2025-12-31T23:59:59-12:00", false, "Baselined")]
    [InlineData(1L, null, false, "Baselined")]
    [InlineData(2L, "2026-01-01T00:00:00+00:00", false, "DontMonitor")]
    [InlineData(2L, "2026-01-01T00:00:00+00:00", true, "Baselined")] // an existing record is not stamped
    public void ARow_IsLiveBaselinedOrStamped(long status, string? opened, bool exists, string expected)
    {
        var policy = Step.Decide("""{"preset":"initial-import","recordCutoff":"2026-01-01"}""").Policy!;
        var row = new AcceptedRow(new StagedRowPosition(0, 1), "7", exists ? Guid.NewGuid() : null, exists ? "5" : null,
            new Dictionary<string, object?> { ["statuscode"] = status, ["sprk_openeddate"] = opened });

        PolicyStep.MonitoringOf(policy, Matters, row, Columns("TimeZoneIndependent")).ToString().Should().Be(expected);
    }

    [Fact]
    public void ARowUnderDelta_IsLive() =>
        PolicyStep.MonitoringOf(
            Step.Decide("""{"preset":"delta"}""").Policy!, Matters,
            new AcceptedRow(new StagedRowPosition(0, 1), "7", null, null, new Dictionary<string, object?> { ["statuscode"] = 2L }),
            Columns("TimeZoneIndependent")).ToString().Should().Be("Live");

    /// <summary>Validation, the bulk writer and the baseline pass see one day: that of the value the load writes.</summary>
    [Theory]
    [InlineData("DateOnly", "2026-01-01T00:00:00+14:00", "2026-01-01")]
    [InlineData("DateOnly", "2025-12-31T23:59:59-12:00", "2025-12-31")]
    [InlineData("UserLocal", "2026-01-01T00:00:00+14:00", "2025-12-31")]
    [InlineData("UserLocal", "2026-01-01T09:00:00+09:00", "2026-01-01")]
    [InlineData("UserLocal", "2025-12-31T23:59:59-12:00", "2026-01-01")]
    [InlineData("UserLocal", "2025-12-31T23:59:59+00:00", "2025-12-31")]
    [InlineData("TimeZoneIndependent", "2026-01-01T00:00:00+14:00", "2026-01-01")]
    [InlineData("TimeZoneIndependent", "2025-12-31T23:59:59-12:00", "2025-12-31")]
    public void ADate_IsTheSameDayForValidationTheWriterAndTheBaseline(string behaviour, string opened, string day)
    {
        var columns = Columns(behaviour);
        var staged = new Dictionary<string, object?> { ["sprk_openeddate"] = opened };
        var accepted = new AcceptedRow(new StagedRowPosition(0, 1), "7", null, null, staged);
        var bound = RowBinder.Bind(staged, columns, new Dictionary<string, ParentLookup>(), new Dictionary<string, ParentTarget>());
        bound.Refusals.Should().BeEmpty();
        var stored = new Entity(Matters);
        stored.Attributes.AddRange(bound.Columns);

        foreach (var (cutoff, holds) in new[] { (DateOnly.Parse(day), true), (DateOnly.Parse(day).AddDays(1), false) })
        {
            var stamps = OnOrAfter("dontMonitorWhen", cutoff);
            var lives = OnOrAfter("liveWhen", cutoff);

            (PolicyStep.MonitoringOf(stamps, Matters, accepted, columns) is RowMonitoring.DontMonitor).Should().Be(holds);
            DontMonitorStamp.IsDecidedFor(stamps, Matters, bound.Columns!).Should().Be(holds);
            (PolicyStep.MonitoringOf(lives, Matters, accepted, columns) is RowMonitoring.Live).Should().Be(holds);
            lives.IsLive(Matters, RowFacts.FromValues(Matters, lives.Columns, lives.Columns.ColumnsOf(Matters)!,
                stored.GetAttributeValue<object?>, column => new InvalidOperationException(column))).IsLive.Should().Be(holds);
        }
    }

    [Theory]
    [InlineData("DateTime", null, "2026-03-01T00:00:00+00:00")]
    [InlineData("DateTime", "Another", "2026-03-01T00:00:00+00:00")]
    [InlineData("String", "DateOnly", "2026-03-01T00:00:00+00:00")]
    [InlineData("DateTime", "DateOnly", "2026-03-01")]
    public void ADateOfWhichTheStoredValueIsNotKnown_IsUndecided_AndTheLoadRefusesTheRow(string type, string? behaviour, string opened)
    {
        var columns = Columns(behaviour, type);
        var staged = new Dictionary<string, object?> { ["sprk_openeddate"] = opened };

        foreach (var rules in new[] { "dontMonitorWhen", "liveWhen" })
        {
            PolicyStep.MonitoringOf(OnOrAfter(rules, new DateOnly(2026, 1, 1)), Matters, new AcceptedRow(new StagedRowPosition(0, 1), "7", null, null, staged), columns)
                .Should().Be(RowMonitoring.Undecided);
        }

        if (type == "DateTime")
        {
            RowBinder.Bind(staged, columns, new Dictionary<string, ParentLookup>(), new Dictionary<string, ParentTarget>()).Refusals.Should().ContainSingle();
        }
    }

    [Fact]
    public void ARowWithoutTheDate_IsDecided_WhateverTheColumnIs() =>
        PolicyStep.MonitoringOf(OnOrAfter("liveWhen", new DateOnly(2026, 1, 1)), Matters,
            new AcceptedRow(new StagedRowPosition(0, 1), "7", null, null, new Dictionary<string, object?> { ["sprk_openeddate"] = " " }),
            new Dictionary<string, ColumnMetadata>()).Should().Be(RowMonitoring.Baselined);

    private static ImportTriggerPolicy OnOrAfter(string rules, DateOnly cutoff) => ImportTriggerPolicy.Parse(
        $$$$"""{"schemaVersion":1,"default":"baseline","columns":{"sprk_matter":{"sprk_openeddate":"date"}},"tables":{"sprk_matter":{"{{{{rules}}}}":[{"name":"r","when":[{"date":"sprk_openeddate","onOrAfter":"{{{{cutoff:yyyy-MM-dd}}}}"}]}]}}}""");

    private static Dictionary<string, ColumnMetadata> Columns(string? behaviour, string type = "DateTime") => new()
    {
        ["sprk_openeddate"] = new("sprk_openeddate", type, true, false, null, IsValidForCreate: true, DateTimeBehavior: behaviour),
    };
}
