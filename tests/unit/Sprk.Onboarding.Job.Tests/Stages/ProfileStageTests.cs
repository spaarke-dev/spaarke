using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Staging;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Stages;

/// <summary>
/// The profile stage (task 031, spec FR-12), run as the job runs it: a section per contributor over the rows the extract summary names, its
/// own report replaced, the batch and the raw rows left as they are.
/// </summary>
public class ProfileStageTests
{
    private static async Task<StageFixture> ExtractedAsync()
    {
        var fixture = await StageFixture.WithSourceAsync();
        (await fixture.JobAsync("extract", fixture.Queue("extract"))).Should().Be(JobExitCodes.Success);
        fixture.Staging.Writes.Clear();
        fixture.Tables.Updates.Clear();
        return fixture;
    }

    private static async Task<JsonNode?> ReportAsync(StageFixture fixture) =>
        await fixture.Staging.Inner.GetReportAsync(StageFixture.BatchId, StagingReportName.Profile) is { } report ? JsonNode.Parse(report.ToString()) : null;

    private static async Task RefusesAsync(StageFixture fixture, string code)
    {
        var run = fixture.Queue("profile");

        (await fixture.JobAsync("profile", run)).Should().Be(JobExitCodes.Failure);

        fixture.Run(run).Should().Be((3, code));
        (await ReportAsync(fixture)).Should().BeNull();
        fixture.Logs.Lines.Should().Contain(line => line.Contains("Onboarding job refused") && line.Contains($"Code={code}"));
    }

    private static JsonNode Column(JsonNode report, int set, string name) =>
        report["sections"]!["generic"]!["sets"]![set]!["columns"]!.AsArray().Single(column => (string)column!["name"]! == name)!;

    [Theory]
    [InlineData(ImportBatchStatus.Staged)]
    [InlineData(ImportBatchStatus.Validated)]
    public async Task Profile_DescribesEachColumn_NamesTheExtract_AndMovesNothing(ImportBatchStatus status)
    {
        using var fixture = await ExtractedAsync();
        fixture.SetStatus(status);
        var raw = await fixture.RowsAsync();
        var run = fixture.Queue("profile");

        (await fixture.JobAsync("profile", run)).Should().Be(JobExitCodes.Success);

        fixture.Run(run).Should().Be((2, null));
        var report = (await ReportAsync(fixture))!;
        ((Guid)report["extractRunId"]!).Should().Be((await fixture.SummaryAsync())!.RunId);
        var cases = report["sections"]!["generic"]!["sets"]![0]!;
        ((string)cases["key"]!, (string)cases["name"]!, (long)cases["rows"]!, (long)cases["errors"]!).Should().Be(("set_001", "CASES", 3, 0));
        var title = Column(report, 0, "TITLE");
        ((long)title["nulls"]!).Should().Be(1);
        ((decimal)title["nullRate"]!).Should().Be(0.3333m);
        title["values"]!.AsArray().Select(value => ((string)value!["value"]!, (long)value["count"]!)).Should().Equal(("Yak-Title", 1), ("Zebra-Title", 1));
        ((bool)title["moreValues"]!).Should().BeFalse();

        fixture.Status.Should().Be(status);
        fixture.Tables.Updates.Should().NotContain(update => update.Table == OnboardingTables.Batches);
        fixture.Staging.Writes.Should().Equal("report Profile");
        (await fixture.RowsAsync()).Should().BeEquivalentTo(raw);
        fixture.Logs.Lines.Should().NotContain(line => line.Contains("Zebra") || line.Contains("CASES") || line.Contains("TITLE"));
    }

    [Fact]
    public async Task Profile_ListsNoMoreValuesThanConfigured_AndNoLongText_AndSaysSo()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.Settings["Onboarding:ProfileDistinctValues"] = "2";
        fixture.Files.Add("CASES.csv", $"KIND,NOTE,EMPTY\nb,{new string('n', 201)},\na,short,\na,short,\nc,,\nb,,\nb,,\n");
        await fixture.JobAsync("extract", fixture.Queue("extract"));

        await fixture.JobAsync("profile", fixture.Queue("profile"));

        var report = (await ReportAsync(fixture))!;
        var kind = Column(report, 0, "KIND");
        kind["values"]!.AsArray().Select(value => ((string)value!["value"]!, (long)value["count"]!)).Should().Equal(("b", 3), ("a", 2));
        ((bool)kind["moreValues"]!).Should().BeTrue();
        var note = Column(report, 0, "NOTE");
        note["values"]!.AsArray().Select(value => (string)value!["value"]!).Should().Equal("short");
        ((bool)note["moreValues"]!).Should().BeTrue();
        ((decimal)Column(report, 0, "EMPTY")["nullRate"]!).Should().Be(1m);
    }

    [Fact]
    public async Task Profile_OfASetWithoutRows_HasNoNullRate()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.Files.Add("CASES.csv", "CASE_ID\n");
        await fixture.JobAsync("extract", fixture.Queue("extract"));

        (await fixture.JobAsync("profile", fixture.Queue("profile"))).Should().Be(JobExitCodes.Success);

        Column((await ReportAsync(fixture))!, 0, "CASE_ID")["nullRate"].Should().BeNull();
    }

    [Fact]
    public async Task Profile_GivesAnAddedContributorItsOwnSection()
    {
        using var fixture = await ExtractedAsync();

        await fixture.JobAsync("profile", fixture.Queue("profile"), services => services.AddSingleton<IProfileContributor, SampleContributor>());

        var sections = (await ReportAsync(fixture))!["sections"]!.AsObject();
        sections.Select(section => section.Key).Should().Equal("generic", "sample");
        ((string)sections["sample"]!["batch"]!).Should().Be(StageFixture.BatchId.ToString());
    }

    [Fact]
    public async Task Profile_RunAgain_ReplacesItsReport()
    {
        using var fixture = await ExtractedAsync();
        await fixture.JobAsync("profile", fixture.Queue("profile"), services => services.AddSingleton<IProfileContributor, SampleContributor>());

        (await fixture.JobAsync("profile", fixture.Queue("profile"))).Should().Be(JobExitCodes.Success);

        (await ReportAsync(fixture))!["sections"]!.AsObject().Should().ContainSingle();
    }

    public static IEnumerable<object[]> ClosedStatuses() =>
        Enum.GetValues<ImportBatchStatus>().Except([ImportBatchStatus.Staged, ImportBatchStatus.Validated]).Select(status => new object[] { status });

    [Theory]
    [MemberData(nameof(ClosedStatuses))]
    public async Task Profile_OnAnyOtherStatus_IsRefused(ImportBatchStatus status)
    {
        using var fixture = await ExtractedAsync();
        fixture.SetStatus(status);

        await RefusesAsync(fixture, "ONBOARDING_BATCH_WRONG_STATE");
    }

    [Fact]
    public async Task Profile_WithoutAnExtract_IsRefused()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.SetStatus(ImportBatchStatus.Staged);

        await RefusesAsync(fixture, "ONBOARDING_EXTRACT_SUMMARY_MISSING");
    }

    [Fact]
    public async Task Profile_WithTheRunOfAnotherStage_IsRefused_AndLeavesTheRunAlone()
    {
        using var fixture = await ExtractedAsync();
        var run = fixture.Queue("extract");

        (await fixture.JobAsync("profile", run)).Should().Be(JobExitCodes.Failure);

        fixture.Run(run).Should().Be((0, null));
        (await ReportAsync(fixture)).Should().BeNull();
    }

    [Fact]
    public async Task Profile_WhenAnExtractEndsMeanwhile_WritesNoReport()
    {
        using var fixture = await ExtractedAsync();
        var profile = fixture.Queue("profile");

        var exit = await fixture.JobAsync("profile", profile, services => services.AddSingleton<IProfileContributor>(new ExtractingContributor(fixture)));

        exit.Should().Be(JobExitCodes.Failure);
        fixture.Run(profile).Should().Be((3, "ONBOARDING_BATCH_CHANGED"));
        (await ReportAsync(fixture)).Should().BeNull();
    }

    private sealed class SampleContributor : IProfileContributor
    {
        public string SectionName => "sample";

        public Task<JsonObject> ProfileAsync(Guid batchId, CancellationToken ct) => Task.FromResult(new JsonObject { ["batch"] = batchId.ToString() });
    }

    /// <summary>A whole extract runs while this contributor does.</summary>
    private sealed class ExtractingContributor(StageFixture fixture) : IProfileContributor
    {
        public string SectionName => "sample";

        public async Task<JsonObject> ProfileAsync(Guid batchId, CancellationToken ct)
        {
            (await fixture.JobAsync("extract", fixture.Queue("extract"))).Should().Be(JobExitCodes.Success);
            return [];
        }
    }
}
