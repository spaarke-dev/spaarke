using System.Data;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Staging;
using Xunit;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.ValidateSample;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>
/// The validate stage (task 034, <c>notes/034-validation-design.md</c> section 4), run as the job runs it over rows the job extracted and
/// mapped. <see cref="ValidateSample.ValidateAsync"/> holds every run to its own row and to one move of the batch.
/// </summary>
public class ValidateStageTests
{
    private const string Changed = "ONBOARDING_BATCH_CHANGED";
    private const string Blocked = "ONBOARDING_VALIDATION_BLOCKED";

    /// <summary>The report of the sample's batch, which the test of the BFF's reader in Spaarke.ArchTests takes as it is.</summary>
    private static readonly string GoldenReport = Path.Combine(AppContext.BaseDirectory, "Stages", "Validate", "Fixtures", "validation-report.json");

    private static RowFinding Finding(string table, long row, RowFindingSeverity severity, string code = "sample-code") =>
        new(table, new StagedRowPosition(0, row), $"{row}", severity, code, "Sample reason.");

    private static List<string> Names(JsonNode? list) => [.. list!.AsArray().Select(name => name!.GetValue<string>())];

    // ---- from raw rows to Validated ----

    [Fact]
    public async Task Validate_NothingBlocks_MovesTheBatchOnceWithTheReportsHashAndThePolicy()
    {
        using var sample = await MappedAsync();

        (await sample.ValidateAsync()).Should().BeNull();

        sample.Job.Status.Should().Be(ImportBatchStatus.Validated);
        var (hash, bytes, report) = sample.Report()!.Value;
        hash.Should().Be(Convert.ToHexStringLower(SHA256.HashData(bytes)));
        var batch = sample.Batch;
        (batch["sprk_mappingversion"], batch["sprk_reporthash"]).Should().Be((1, hash));
        ImportBatchStateMachine.PolicyHashOf((string)batch["sprk_triggerpolicy"]).Should().Be((string)report["triggerPolicyHash"]!);
        sample.Job.Tables.Updates.Should().ContainSingle(update => update.Table == OnboardingTables.Batches).Which.Fields.Keys.Should()
            .Contain(["sprk_batchstatus", "sprk_mappingversion", "sprk_reporthash", "sprk_triggerpolicy"]);
        sample.Job.Staging.Writes.TakeLast(3).Should().Equal("text file", "validation report", "report ValidationLatest");
        sample.Job.Staging.Writes.SkipLast(3).Should().Equal(["pairs file"], "no row was rejected, and an empty list has no part");

        ((bool)report["blocked"]!, Names(report["blockingChecks"]).Count).Should().Be((false, 0));
        Names(report["notBuilt"]).Should().Equal("environment.automations", "environment.role");
        report["sections"]!["environment.role"]!.ToJsonString().Should().Be("""{"state":"not checked: the load refuses until this is asked again"}""");
        report["sections"]!["environment.automations"]!.ToJsonString().Should().Be("""{"state":"not checked: the load refuses until this is asked again"}""");
        (report["extractRunId"]!.GetValue<Guid>(), report["mapRunId"]!.GetValue<Guid>()).Should().Be((sample.ExtractRun, sample.MapRun));
        (report["fallbackTeam"]!.GetValue<Guid>(), report["fallbackTeamPeople"]!.GetValue<int>()).Should().Be((Team, 3));
        report["profile"]!["generic"]!["sets"]!.AsArray().Should().HaveCount(3);

        var matters = report["tables"]![Matters]!;
        new[] { "in", "filtered", "mapped", "rejected", "accepted", "creates", "updates", "live", "baselined", "dontMonitor" }
            .Select(count => matters[count]!.GetValue<int>()).Should().Equal(4, 1, 3, 0, 3, 3, 0, 1, 1, 1);
    }

    [Fact]
    public async Task Validate_MattersThatShareANumber_AreRejected_ByTheJobsOwnChecks()
    {
        var definition = Definition.Replace(
            "sprk_mattername: { fn: trim, args: [TITLE] }",
            "sprk_mattername: { fn: trim, args: [TITLE] }\n        sprk_matternumber: { fn: trim, args: [NUMBER] }", StringComparison.Ordinal);
        const string cases = """
            CASE_ID,KIND,TITLE,OPENED,CLIENT,STATE,NUMBER
            1,PAT,Zebra-Title,2026-02-01,10,OPEN,99123-A
            2,PAT,Walrus-Title,2019-01-02,10,OPEN,99123-a
            3,PAT,Lynx-Title,2026-03-01,11,SHUT,99124
            """;
        using var sample = await MappedAsync(cases, definition: definition);
        sample.Schema.Column(Matters, new ColumnMetadata("sprk_matternumber", "String", true, false, 100, IsValidForCreate: true));
        sample.Schema.Column(Matters, new ColumnMetadata("sprk_openeddate", "DateTime", true, false, null, IsValidForCreate: true, DateTimeBehavior: "TimeZoneIndependent"));

        (await sample.ValidateAsync()).Should().BeNull("matters may lose a row");

        var table = sample.Report()!.Value.Json["tables"]![Matters]!;
        (table["rejected"]!.GetValue<int>(), table["accepted"]!.GetValue<int>()).Should().Be((2, 1));
        sample.Rows().Should().HaveCount(2).And.OnlyContain(line => line.Contains("invariant.I-11.number_duplicate_in_batch", StringComparison.Ordinal))
            .And.NotContain(line => line.Contains("99123", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("UserLocal", 1)]
    [InlineData("TimeZoneIndependent", 2)]
    public async Task Validate_CountsALiveRow_ByTheDayTheLoadWrites(string behaviour, int live)
    {
        var definition = Definition.Replace("{ const: UTC }", "{ const: Asia/Tokyo }", StringComparison.Ordinal);
        const string cases = """
            CASE_ID,KIND,TITLE,OPENED,CLIENT,STATE
            1,PAT,Zebra-Title,2026-01-01,10,OPEN
            2,PAT,Walrus-Title,2026-02-01,10,OPEN
            """;
        using var sample = await MappedAsync(cases, definition: definition);
        sample.Schema.Column(Matters, Opened(behaviour));

        (await sample.ValidateAsync()).Should().BeNull();

        var table = sample.Report()!.Value.Json["tables"]![Matters]!;
        (table["live"]!.GetValue<int>(), table["baselined"]!.GetValue<int>()).Should().Be((live, 2 - live));
    }

    /// <summary>The column changes after the schema check has passed its rows.</summary>
    [Fact]
    public async Task Validate_ADateThatCanNoLongerBeTold_BlocksAndGivesNoCount()
    {
        using var sample = await MappedAsync();
        sample.StandIns["invariants"] = new StandInCheck("invariants") { OnCheck = () => sample.Schema.Column(Matters, Opened(null)) };

        (await sample.ValidateAsync()).Should().Be(Blocked);

        var report = sample.Report()!.Value.Json;
        report["blockingChecks"]!.AsArray().Select(check => check!.GetValue<string>()).Should().Equal("triggerPolicy");
        report["sections"]!["triggerPolicy"]!["undecided"]!.ToJsonString().Should().Be("""{"sprk_matter":3}""");
        var table = report["tables"]![Matters]!;
        new[] { "live", "baselined", "dontMonitor" }.Should().OnlyContain(count => table[count] == null);
    }

    private static ColumnMetadata Opened(string? behaviour) =>
        new("sprk_openeddate", "DateTime", true, false, null, IsValidForCreate: true, DateTimeBehavior: behaviour);

    [Fact]
    public async Task Validate_TheReport_IsTheOneTheApprovalIsTestedWith()
    {
        using var sample = await MappedAsync();
        await sample.ValidateAsync();

        var written = sample.Report()!.Value.Bytes;
        // After an intended change of the report: run this test once with the file's path in this variable, then build again.
        if (Environment.GetEnvironmentVariable("SPRK_WRITE_GOLDEN") is { Length: > 0 } path)
        {
            await File.WriteAllBytesAsync(path, written);
        }

        System.Text.Encoding.UTF8.GetString(written).Should().Be(await File.ReadAllTextAsync(GoldenReport));
    }

    [Fact]
    public async Task Validate_TheSameInputsTwice_GiveTheSameBytes()
    {
        using var sample = await MappedAsync();
        await sample.ValidateAsync();
        var first = sample.Report()!.Value;
        sample.Job.SetStatus(ImportBatchStatus.Staged);

        (await sample.ValidateAsync()).Should().BeNull();

        sample.Report()!.Value.Bytes.Should().Equal(first.Bytes);
        sample.Job.Status.Should().Be(ImportBatchStatus.Validated);
    }

    [Fact]
    public async Task Validate_OneValueChanged_ChangesTheHashOfItsTableAndOfTheReport()
    {
        using var first = await MappedAsync();
        await first.ValidateAsync();
        using var second = await MappedAsync(Cases.Replace("Walrus-Title", "Walrus-Tidle", StringComparison.Ordinal));
        await second.ValidateAsync();

        var (before, after) = (first.Report()!.Value, second.Report()!.Value);

        after.Hash.Should().NotBe(before.Hash);
        after.Json["tables"]![Matters]!["contentSha256"]!.GetValue<string>().Should().NotBe(before.Json["tables"]![Matters]!["contentSha256"]!.GetValue<string>());
        after.Json["tables"]![Matters]!["accepted"]!.GetValue<int>().Should().Be(3);
        after.Json["tables"]![People]!.ToJsonString().Should().Be(before.Json["tables"]![People]!.ToJsonString());
    }

    [Fact]
    public async Task Validate_AnotherCutoff_ChangesTheReportHash()
    {
        using var sample = await MappedAsync();
        await sample.ValidateAsync();
        var first = sample.Report()!.Value;
        sample.Job.SetStatus(ImportBatchStatus.Staged);
        sample.Change("sprk_triggerpolicyrequest", """{"preset":"initial-import","recordCutoff":"2019-01-01"}""");

        await sample.ValidateAsync();

        var second = sample.Report()!.Value;
        second.Hash.Should().NotBe(first.Hash);
        second.Json["triggerPolicyHash"]!.GetValue<string>().Should().NotBe(first.Json["triggerPolicyHash"]!.GetValue<string>());
        second.Json["tables"]![Matters]!["live"]!.GetValue<int>().Should().Be(2);
    }

    /// <summary>The rule comes from the job's own registration: nothing here adds it.</summary>
    [Fact]
    public async Task Validate_ADateOrderThatIsBroken_IsWarnedOf()
    {
        var definition = Definition
            .Replace("statuscode: { fn: code_list,", "sprk_closeddate: { fn: parse_date, args: [CLOSED, { const: yyyy-MM-dd }, { const: UTC }] }\n        statuscode: { fn: code_list,", StringComparison.Ordinal)
            .Replace(
                "name_required: { rule: required, args: [sprk_mattername] }",
                "name_required: { rule: required, args: [sprk_mattername] }\n        closed_after_opened: { rule: dateOrder, args: [sprk_openeddate, sprk_closeddate] }",
                StringComparison.Ordinal);
        const string cases = """
            CASE_ID,KIND,TITLE,OPENED,CLIENT,STATE,CLOSED
            1,PAT,Zebra-Title,2026-02-01,10,OPEN,2026-01-31
            2,PAT,Walrus-Title,2026-02-01,10,OPEN,2026-02-01
            """;
        using var sample = await MappedAsync(cases, definition: definition);
        sample.Schema.Column(Matters, new ColumnMetadata("sprk_closeddate", "DateTime", true, false, null, IsValidForCreate: true, DateTimeBehavior: "TimeZoneIndependent"));

        (await sample.ValidateAsync()).Should().BeNull();

        sample.Report()!.Value.Json["sections"]!["plausibility"]!["tables"]![Matters]!["findings"]!.ToJsonString().Should()
            .Be("""{"entries":[{"code":"dateOrder","count":1,"field":"closed_after_opened"}],"total":1}""");
        sample.Rows().Should().ContainSingle().Which.Should().Contain("Rule closed_after_opened: sprk_openeddate is after sprk_closeddate.");
    }

    // ---- refusals before the report ----

    /// <summary>Everything that refuses is broken at once and repaired from the first step on: each step refuses before the next is asked.</summary>
    [Fact]
    public async Task Validate_Refuses_InTheOrderOfTheSteps()
    {
        using var sample = await ExtractedAsync();
        var request = sample.Batch["sprk_triggerpolicyrequest"];
        var extract = sample.Job.Staging.Inner;
        var summary = (await extract.GetReportAsync(StageFixture.BatchId, StagingReportName.ExtractSummary))!;
        var profile = (await extract.GetReportAsync(StageFixture.BatchId, StagingReportName.Profile))!;
        sample.Job.SetStatus(ImportBatchStatus.Validated);
        sample.Change("sprk_triggerpolicyrequest", null);
        sample.Job.Tables.Granted.Remove("sprk_triggerpolicyrequest");
        sample.Job.Tables.Change(OnboardingTables.Runs, sample.ExtractRun, ("sprk_status", new OptionSetValue(1)));
        await PutAsync(StagingReportName.ExtractSummary, Other(summary, "runId"));
        await PutAsync(StagingReportName.Profile, Other(profile, "extractRunId"));

        await RefusesAsync(sample, "ONBOARDING_BATCH_WRONG_STATE");
        sample.Job.SetStatus(ImportBatchStatus.Staged);
        await RefusesAsync(sample, "ONBOARDING_BATCH_COLUMN_UNREADABLE");
        sample.Change("sprk_triggerpolicyrequest", request);
        await RefusesAsync(sample, "ONBOARDING_EXTRACT_NOT_FINISHED");
        sample.Job.Tables.Change(OnboardingTables.Runs, sample.ExtractRun, ("sprk_status", new OptionSetValue(2)));
        await RefusesAsync(sample, "ONBOARDING_MAP_NOT_FINISHED");
        var map = sample.Job.Queue("map");
        sample.Job.Tables.Change(OnboardingTables.Runs, map, ("sprk_status", new OptionSetValue(2)));
        await RefusesAsync(sample, "ONBOARDING_EXTRACT_SUMMARY_MISSING");
        await PutAsync(StagingReportName.ExtractSummary, summary);
        await RefusesAsync(sample, "ONBOARDING_MAP_SUMMARY_MISSING");
        (await sample.MapAsync()).Should().BeNull();
        await RefusesAsync(sample, "ONBOARDING_PROFILE_OUTDATED");
        await PutAsync(StagingReportName.Profile, profile);
        sample.Change("sprk_sourcesystem", "Another System");
        await RefusesAsync(sample, "ONBOARDING_MAPPING_MISSING");
        sample.Routes.OwnerCalls.Should().BeEmpty();
        sample.Change("sprk_sourcesystem", "legacy-ipms");
        sample.Job.Settings["Validation:MaxRowsPerBatch"] = "6";
        await RefusesAsync(sample, "ONBOARDING_BATCH_TOO_LARGE");
        sample.Job.Settings["Validation:MaxRowsPerBatch"] = "7";
        (await sample.ValidateAsync()).Should().BeNull();

        Task PutAsync(StagingReportName name, BinaryData content) => extract.PutReportAsync(StageFixture.BatchId, name, content, overwrite: true);
    }

    [Theory]
    [InlineData("extract", 0, "ONBOARDING_EXTRACT_NOT_FINISHED")]
    [InlineData("extract", 1, "ONBOARDING_EXTRACT_NOT_FINISHED")]
    [InlineData("extract", 3, "ONBOARDING_EXTRACT_NOT_FINISHED")]
    [InlineData("extract", 2, "ONBOARDING_EXTRACT_SUMMARY_MISSING")]
    [InlineData("map", 0, "ONBOARDING_MAP_NOT_FINISHED")]
    [InlineData("map", 1, "ONBOARDING_MAP_NOT_FINISHED")]
    [InlineData("map", 3, "ONBOARDING_MAP_NOT_FINISHED")]
    [InlineData("map", 2, "ONBOARDING_MAP_SUMMARY_MISSING")]
    public async Task Validate_ALaterRunThatWroteNoSummary_Refuses(string stage, int status, string code)
    {
        using var sample = await MappedAsync();
        sample.Job.Tables.Change(OnboardingTables.Runs, sample.Job.Queue(stage), ("sprk_status", new OptionSetValue(status)));

        await RefusesAsync(sample, code);
    }

    [Fact]
    public async Task Validate_AnExtractAfterTheMap_Refuses()
    {
        using var sample = await MappedAsync();
        await sample.ExtractAsync();

        await RefusesAsync(sample, "ONBOARDING_MAP_SUMMARY_MISSING");
    }

    [Theory]
    [InlineData(1, "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", "ONBOARDING_MAPPING_INVALID")] // other content than was applied
    [InlineData(2, "0000000000000000000000000000000000000000000000000000000000000000", "ONBOARDING_MAPPING_INVALID")] // it does not load any more
    [InlineData(3, "0000000000000000000000000000000000000000000000000000000000000000", "ONBOARDING_MAPPING_MISSING")]
    public async Task Validate_AMappingVersionThatIsNotTheOneApplied_Refuses(int version, string hash, string code)
    {
        using var sample = await MappedAsync();
        await sample.Job.StoreVersionAsync(2, Definition.Replace("fn: trim", "fn: withdrawn", StringComparison.Ordinal));
        var mapping = JsonNode.Parse((await sample.Job.Staging.Inner.GetReportAsync(StageFixture.BatchId, StagingReportName.MappingSummary))!)!;
        (mapping["mappingVersion"], mapping["mappingHash"]) = (version, hash);
        await sample.Job.Staging.Inner.PutReportAsync(
            StageFixture.BatchId, StagingReportName.MappingSummary, BinaryData.FromString(mapping.ToJsonString()), overwrite: true);

        await RefusesAsync(sample, code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Not A Customer Id")]
    public async Task Validate_ForACustomerThatCanHaveNoMapping_Refuses(string? customer)
    {
        using var sample = await MappedAsync();
        sample.Change("sprk_customerid", customer);

        await RefusesAsync(sample, "ONBOARDING_MAPPING_MISSING");
    }

    [Theory]
    [InlineData("extract")]
    [InlineData("map")]
    public async Task Validate_WhenTheLastRunCannotBeTold_Refuses(string stage)
    {
        using var sample = await MappedAsync();
        sample.Job.Tables.Add(new Entity(OnboardingTables.Runs, Guid.NewGuid())
        {
            ["sprk_jobtype"] = new OptionSetValue(8),
            ["sprk_status"] = new OptionSetValue(2),
            ["sprk_importbatch"] = new EntityReference(OnboardingTables.Batches, StageFixture.BatchId),
            ["sprk_currentstage"] = stage,
        });

        await RefusesAsync(sample, "ONBOARDING_STAGE_RUNS_UNCLEAR");
    }

    [Theory]
    [InlineData(StagingReportName.ExtractSummary, "ONBOARDING_EXTRACT_SUMMARY_MISSING")]
    [InlineData(StagingReportName.MappingSummary, "ONBOARDING_MAP_SUMMARY_MISSING")]
    [InlineData(StagingReportName.Profile, "ONBOARDING_PROFILE_OUTDATED")]
    public async Task Validate_WithoutAReportOfAnEarlierStage_Refuses(StagingReportName report, string code)
    {
        using var sample = await MappedAsync();
        sample.Job.Staging.Missing = report;

        await RefusesAsync(sample, code);
    }

    [Theory]
    [InlineData("sprk_triggerpolicyrequest")]
    [InlineData("sprk_fallbackteam")]
    public async Task Validate_AnEmptyColumnThatIsNotProvenReadable_IsNotTakenForEmpty(string column)
    {
        using var sample = await MappedAsync();
        sample.Job.Tables.Hidden.Add(column);
        sample.Job.Tables.Granted.Remove(column);
        await RefusesAsync(sample, "ONBOARDING_BATCH_COLUMN_UNREADABLE");

        sample.Job.Tables.Granted.Add(column);
        sample.Job.Tables.PermissionFault = new InvalidOperationException("Zebra-Title");
        await RefusesAsync(sample, "ONBOARDING_BATCH_COLUMN_UNREADABLE");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public async Task Validate_StagedRowsThatAreNotThoseStated_Refuses(int difference)
    {
        using var sample = await MappedAsync();
        var staging = sample.Job.Staging.Inner;
        var name = $"m{sample.MapRun:N}_{Matters}";
        var rows = await staging.ReadRowsAsync(StageFixture.BatchId, StagingArea.Mapped, name, 0).ToListAsync();
        rows = difference < 0 ? rows[1..] : [.. rows, rows[0]];
        await staging.WriteRowsAsync(StageFixture.BatchId, StagingArea.Mapped, name, 0, rows.ToAsyncEnumerable(), overwrite: true);

        (await sample.ValidateAsync()).Should().Be("ONBOARDING_STAGED_ROWS_DIFFER");

        (sample.Report(), sample.Job.Status).Should().Be((null, ImportBatchStatus.Staged));
    }

    /// <summary>The run refuses, writes nothing to staging and leaves the batch as it was.</summary>
    private static async Task RefusesAsync(ValidateSample sample, string code)
    {
        var version = sample.Batch.RowVersion;
        (await sample.ValidateAsync()).Should().Be(code);
        sample.Job.Staging.Writes.Should().BeEmpty();
        sample.Batch.RowVersion.Should().Be(version);
    }

    private static BinaryData Other(BinaryData report, string member)
    {
        var json = JsonNode.Parse(report)!;
        json[member] = StageFixture.OtherId;
        return BinaryData.FromString(json.ToJsonString());
    }

    // ---- a report that blocks ----

    /// <summary>A report is written, says it blocks, and the batch stays Staged as it was.</summary>
    private static async Task<JsonObject> BlocksAsync(ValidateSample sample, params string[] checks)
    {
        var version = sample.Batch.RowVersion;
        (await sample.ValidateAsync()).Should().Be(Blocked);
        (sample.Job.Status, sample.Batch.RowVersion).Should().Be((ImportBatchStatus.Staged, version));
        sample.Batch.Contains("sprk_triggerpolicy").Should().BeFalse();
        var report = sample.Report()!.Value.Json;
        report["blocked"]!.GetValue<bool>().Should().BeTrue();
        report["triggerPolicyHash"].Should().BeNull();
        report.ContainsKey("triggerPolicyHash").Should().BeTrue();
        Names(report["blockingChecks"]).Should().Equal(checks);
        return report;
    }

    [Fact]
    public async Task Validate_ARequiredCheckThatIsNotRegistered_Blocks()
    {
        foreach (var name in NotBuilt)
        {
            using var sample = await MappedAsync();
            sample.StandIns.Remove(name);

            var report = await BlocksAsync(sample);

            Names(report["notBuilt"]).Should().BeEquivalentTo([name, "environment.role", "environment.automations"]);
        }
    }

    [Fact]
    public async Task Validate_WithoutTheCheckOfExistingRecords_CreatesAndUpdatesAreNotKnown()
    {
        using var sample = await MappedAsync();
        sample.HasDedupeCheck = false;

        var matters = (await BlocksAsync(sample))["tables"]![Matters]!.AsObject();

        (matters.ContainsKey("creates"), matters["creates"], matters["updates"], matters["live"]!.GetValue<int>()).Should().Be((true, null, null, 1));
    }

    [Theory]
    [InlineData("another.check")]
    [InlineData("triggerPolicy")]
    public async Task Validate_ARegisteredCheckTheListDoesNotName_Blocks(string name)
    {
        using var sample = await MappedAsync();
        sample.StandIns.Add(name, new StandInCheck(name) { OnCheck = () => throw new InvalidOperationException("not to run") });

        var report = await BlocksAsync(sample, name);

        report["sections"]!["triggerPolicy"]!["preset"]!.GetValue<string>().Should().Be("initial-import", "the section stays the stage's own");
    }

    [Fact]
    public async Task Validate_AnEnvironmentThatCannotBeRead_IsSaidInTheReport_AndHoldsNoBatch()
    {
        using var sample = await MappedAsync();
        sample.HasEnvironmentChecks = true;

        (await sample.ValidateAsync()).Should().BeNull();

        var report = sample.Report()!.Value.Json;
        Names(report["notBuilt"]).Should().BeEmpty();
        report["blocked"]!.GetValue<bool>().Should().BeFalse();
        foreach (var name in new[] { "environment.role", "environment.automations" })
        {
            report["sections"]![name]!["state"]!.GetValue<string>().Should().Be("could not be checked");
        }
    }

    [Theory]
    [InlineData("invariants", false)]
    [InlineData("environment.role", true)]
    public async Task Validate_ACheckThatBlocks_HoldsTheBatch_ExceptOneTheLoadAsksItself(string name, bool isValidated)
    {
        using var sample = await MappedAsync();
        sample.StandIns[name] = new StandInCheck(name, blocks: true);

        if (isValidated)
        {
            (await sample.ValidateAsync()).Should().BeNull();
            Names(sample.Report()!.Value.Json["notBuilt"]).Should().Equal("environment.automations");
        }
        else
        {
            await BlocksAsync(sample, name);
        }
    }

    // ---- rejected and warned rows ----

    [Fact]
    public async Task Validate_ARejectedRowWhereRowsMayBeLeftOut_IsLeftOutAndListed_AndAWarnedOneIsKept()
    {
        using var sample = await MappedAsync();
        sample.StandIns["invariants"] = new StandInCheck("invariants", false,
            Finding(Matters, 2, RowFindingSeverity.Rejected), Finding(Matters, 2, RowFindingSeverity.Rejected, "another-code"),
            Finding(Matters, 3, RowFindingSeverity.Warned), Finding(Matters, 2, RowFindingSeverity.Warned));

        (await sample.ValidateAsync()).Should().BeNull();

        var matters = sample.Report()!.Value.Json["tables"]![Matters]!;
        new[] { "mapped", "rejected", "warned", "accepted", "creates" }.Select(count => matters[count]!.GetValue<int>()).Should().Equal(3, 1, 2, 2, 2);
        sample.Rows().Should().Equal(
            "\"sprk_matter\",\"0\",\"2\",\"2\",\"invariants\",\"rejected\",\"another-code\",\"Sample reason.\"",
            "\"sprk_matter\",\"0\",\"2\",\"2\",\"invariants\",\"warned\",\"sample-code\",\"Sample reason.\"",
            "\"sprk_matter\",\"0\",\"2\",\"2\",\"invariants\",\"rejected\",\"sample-code\",\"Sample reason.\"",
            "\"sprk_matter\",\"0\",\"3\",\"3\",\"invariants\",\"warned\",\"sample-code\",\"Sample reason.\"");

        var staging = sample.Job.Staging.Inner;
        var reader = new Sprk.Onboarding.Job.Stages.Validate.MappedRowReader(staging);
        var accepted = await new Sprk.Onboarding.Job.Stages.Validate.AcceptedRows(reader, new(staging)).ReadAsync(
            StageFixture.BatchId, (await sample.MappingAsync())!, new(Matters, matters["decisionsSha256"]!.GetValue<string>()), CancellationToken.None).ToListAsync();
        accepted.Select(row => row.SourceId).Should().Equal("1", "3");
    }

    [Fact]
    public async Task Validate_ARejectedRowOfAnAllOrNothingTable_BlocksUnderItsCheck_AndAWarnedOneDoesNot()
    {
        using var sample = await MappedAsync();
        sample.StandIns["invariants"] = new StandInCheck("invariants", false, Finding(People, 1, RowFindingSeverity.Warned));
        (await sample.ValidateAsync()).Should().BeNull();

        sample.Job.SetStatus(ImportBatchStatus.Staged);
        sample.Job.Tables.Change(OnboardingTables.Batches, StageFixture.BatchId, ("sprk_triggerpolicy", null));
        sample.StandIns["invariants"] = new StandInCheck("invariants", false, Finding(People, 1, RowFindingSeverity.Rejected));
        (await sample.ValidateAsync()).Should().Be(Blocked);

        Names(sample.Report()!.Value.Json["blockingChecks"]).Should().Equal("invariants");
    }

    [Fact]
    public async Task Validate_ADecisionAboutARowThatIsNotThere_EndsWithoutAReport()
    {
        using var sample = await MappedAsync();
        sample.StandIns["invariants"] = new StandInCheck("invariants", false, Finding(Matters, 9, RowFindingSeverity.Rejected));

        (await sample.ValidateAsync()).Should().Be("ONBOARDING_DECISIONS_INVALID");

        (sample.Report(), sample.Job.Status).Should().Be((null, ImportBatchStatus.Staged));
    }

    [Fact]
    public async Task Validate_AFindingForATableTheMappingSummaryDoesNotHave_EndsWithoutAReport()
    {
        using var sample = await MappedAsync();
        sample.StandIns["invariants"] = new StandInCheck("invariants", false, Finding("sprk_document", 1, RowFindingSeverity.Rejected));

        (await sample.ValidateAsync()).Should().Be("ONBOARDING_STAGE_FAILED");

        (sample.Report(), sample.Job.Status).Should().Be((null, ImportBatchStatus.Staged));
    }

    // ---- one planted defect per check of this slice ----

    [Fact]
    public async Task Validate_ADefectOfTheSchema_RejectsUnderSchema_AndNamesNoValue()
    {
        using var sample = await MappedAsync(
            """
            CASE_ID,KIND,TITLE,OPENED,CLIENT,STATE
            1,PAT,Zebra-Title,2026-02-01,10,OPEN
            2,PAT,Walrus-Title-That-Is-Too-Long,2026-02-01,10,OPEN
            3,PAT,,Gnu-Date,11,OPEN
            """);

        (await sample.ValidateAsync()).Should().BeNull();

        sample.Rows().Should().Equal(
            "\"sprk_matter\",\"0\",\"2\",\"2\",\"schema\",\"rejected\",\"record_repair.mapped_value_too_long\",\"sprk_mattername: the text is longer than the column.\"",
            "\"sprk_matter\",\"0\",\"3\",\"3\",\"schema\",\"rejected\",\"date-invalid\",\"The source gives no usable value for sprk_openeddate.\"",
            "\"sprk_matter\",\"0\",\"3\",\"3\",\"schema\",\"rejected\",\"required\",\"Rule name_required: There is no value for sprk_mattername.\"");
        var matters = sample.Report()!.Value.Json["tables"]![Matters]!;
        (matters["rejected"]!.GetValue<int>(), matters["accepted"]!.GetValue<int>()).Should().Be((2, 1));
    }

    /// <summary>Every case has a hearing, and every hearing a document; the design is no matter of the batch.</summary>
    private static string WithChildren(bool allOrNothing) => Definition.ReplaceLineEndings("\n")
        .Replace("  relationships:\n", """
                hearings:
                  table: sprk_event
                  source: CASES
                  fields:
                    sprk_sourceid: { fn: source_key, args: [HEARING] }
                    sprk_eventnumber: { fn: trim, args: [KIND_NUMBER] }
                papers:
                  table: sprk_document
                  source: CASES
                  fields:
                    sprk_sourceid: { fn: source_key, args: [PAPER] }
              relationships:
                hearings:
                  sprk_regardingmatter: { parent: matters, fn: parent_key, args: [CASE_ID] }
                papers:
                  sprk_relatedevent: { parent: hearings, fn: parent_key, args: [HEARING] }

            """.ReplaceLineEndings("\n"), StringComparison.Ordinal)
        .Replace("    people:\n      allOrNothing: true\n", $"    papers:\n      allOrNothing: {(allOrNothing ? "true" : "false")}\n    people:\n      allOrNothing: true\n", StringComparison.Ordinal);

    private static async Task<ValidateSample> MappedWithChildrenAsync(bool allOrNothing = false, string? rule = null)
    {
        var sample = await MappedAsync(
            """
            CASE_ID,KIND,TITLE,OPENED,CLIENT,STATE,KIND_NUMBER,HEARING,PAPER
            1,PAT,Zebra-Title,2026-02-01,10,OPEN,EV-1,H-1,D-1
            2,PAT,Walrus-Title-That-Is-Too-Long,2026-02-01,10,OPEN,EV-2,H-2,D-2
            3,PAT,Lynx-Title,2026-02-01,12,OPEN,EV-3,H-3,D-3
            4,DES,Otter-Title,2026-02-01,11,OPEN,EV-4,H-4,D-4
            5,PAT,Vole-Title,2026-02-01,11,OPEN,EV-5,H-5,D-5
            6,PAT,Ibis-Title,2026-02-01,11,OPEN,ev-5,H-6,D-6
            7,DES,Gnu-Title,2026-02-01,11,OPEN,EV-7,H-7,D-7
            """, definition: rule is null ? WithChildren(allOrNothing) : WithRule(WithChildren(allOrNothing), "matters", rule));
        foreach (var (table, column, target) in new[] { ("sprk_event", "sprk_regardingmatter", Matters), ("sprk_document", "sprk_relatedevent", "sprk_event") })
        {
            sample.Schema.Column(table, new ColumnMetadata("sprk_sourceid", "String", true, false, 100, IsValidForCreate: true));
            sample.Schema.Column(table, new ColumnMetadata("sprk_eventnumber", "String", true, false, 100, IsValidForCreate: true));
            sample.Schema.Column(table, new ColumnMetadata(column, "Lookup", true, false, null, Targets: [target], IsValidForCreate: true));
        }

        return sample;
    }

    /// <summary>Case 2 falls under the schema, 3 names no client, 4 is no matter anywhere, 5 and 6 share a number, and 7 is a matter of Dataverse.</summary>
    [Fact]
    public async Task Validate_ARejectedRow_TakesItsChildrenAlong_AndEveryCountAgrees()
    {
        using var sample = await MappedWithChildrenAsync();
        var stored = new StoredParents();
        stored.Add(Matters, "7");
        sample.Schema.Reads = stored.Answer;

        (await sample.ValidateAsync()).Should().BeNull();

        var report = sample.Report()!.Value;
        int[] Counts(string table) => [.. new[] { "mapped", "rejected", "accepted" }.Select(count => report.Json["tables"]![table]![count]!.GetValue<int>())];
        Counts(Matters).Should().Equal(5, 2, 3);
        Counts("sprk_event").Should().Equal(7, 5, 2);
        Counts("sprk_document").Should().Equal(7, 5, 2);
        sample.Rows().Select(row => row.Split("\",\"")).Select(cells => (cells[0].Trim('"'), cells[3], cells[4], cells[6])).Should().Equal(
            ("sprk_document", "D-2", "referential", "ONBOARDING_PARENT_REJECTED"),
            ("sprk_document", "D-3", "referential", "ONBOARDING_PARENT_REJECTED"),
            ("sprk_document", "D-4", "referential", "ONBOARDING_PARENT_REJECTED"),
            ("sprk_document", "D-5", "referential", "ONBOARDING_PARENT_REJECTED"),
            ("sprk_document", "D-6", "referential", "ONBOARDING_PARENT_REJECTED"),
            ("sprk_event", "H-2", "referential", "ONBOARDING_PARENT_REJECTED"),
            ("sprk_event", "H-3", "referential", "ONBOARDING_PARENT_REJECTED"),
            ("sprk_event", "H-4", "referential", "ONBOARDING_PARENT_MISSING"),
            ("sprk_event", "H-5", "sourceKeys", "invariant.I-11.number_duplicate_in_batch"),
            ("sprk_event", "H-6", "sourceKeys", "invariant.I-11.number_duplicate_in_batch"),
            ("sprk_matter", "2", "schema", "record_repair.mapped_value_too_long"),
            ("sprk_matter", "3", "referential", "ONBOARDING_PARENT_MISSING"));
        sample.Rows()[0].Should().EndWith("\"sprk_relatedevent: the parent H-2 is rejected.\"");
        report.Json["sections"]!["referential"]!.ToJsonString().Should().NotContain("H-2", "the section counts, and the list names");

        var accepted = new Sprk.Onboarding.Job.Stages.Validate.AcceptedRows(new(sample.Job.Staging.Inner), new(sample.Job.Staging.Inner));
        foreach (var (table, ids) in new[] { (Matters, new[] { "1", "5", "6" }), ("sprk_event", ["H-1", "H-7"]), ("sprk_document", ["D-1", "D-7"]) })
        {
            var stated = report.Json["tables"]![table]!;
            var list = new Sprk.Onboarding.Job.Stages.Validate.StagedDecisionList(table, stated["decisionsSha256"]!.GetValue<string>());
            var rows = await accepted.ReadAsync(StageFixture.BatchId, (await sample.MappingAsync())!, list, CancellationToken.None).ToListAsync();
            rows.Select(row => row.SourceId).Should().Equal(ids);
            (await accepted.HashAsync(StageFixture.BatchId, (await sample.MappingAsync())!, list, null, CancellationToken.None)).Sha256
                .Should().Be(stated["contentSha256"]!.GetValue<string>());
        }

        sample.Job.SetStatus(ImportBatchStatus.Staged);
        (await sample.ValidateAsync()).Should().BeNull();
        sample.Report()!.Value.Bytes.Should().Equal(report.Bytes);
    }

    [Fact]
    public async Task Validate_ARowOfAnAllOrNothingTableThatFallsWithItsParent_BlocksUnderReferential()
    {
        using var sample = await MappedWithChildrenAsync(allOrNothing: true);
        sample.Schema.Reads = new StoredParents().Answer;

        await BlocksAsync(sample, "referential");
    }

    [Fact]
    public async Task Validate_WhenDataverseDoesNotAnswerAboutTheParents_EndsWithoutAReport()
    {
        using var sample = await MappedWithChildrenAsync();
        sample.Schema.Reads = query => query.ColumnSet.Columns.Contains("versionnumber") ? sample.Stored.Answer(query) : throw new TimeoutException("Zebra-Title");

        (await sample.ValidateAsync()).Should().Be("ONBOARDING_PARENTS_UNDECIDED");

        (sample.Report(), sample.Job.Status).Should().Be((null, ImportBatchStatus.Staged));
    }

    /// <summary>The definition with one more quality rule for an entity that has rules.</summary>
    private static string WithRule(string definition, string entity, string rule)
    {
        var text = definition.ReplaceLineEndings("\n");
        var rules = text.IndexOf("      rules:\n", text.LastIndexOf($"    {entity}:\n", StringComparison.Ordinal), StringComparison.Ordinal);
        return text.Insert(rules + "      rules:\n".Length, $"        added: {rule}\n");
    }

    /// <summary>Case 1 breaks a rule and stays, with its hearing and its paper.</summary>
    [Fact]
    public async Task Validate_ARowThatBreaksARule_IsWarnedOf_AndStaysWithItsChildren()
    {
        using var sample = await MappedWithChildrenAsync(
            rule: "{ rule: oneOf, args: [sprk_mattername, Walrus-Title-That-Is-Too-Long, Lynx-Title, Vole-Title, Ibis-Title] }");
        var stored = new StoredParents();
        stored.Add(Matters, "7");
        sample.Schema.Reads = stored.Answer;
        sample.StandIns["invariants"] = new StandInCheck("invariants", false, Finding("sprk_event", 7, RowFindingSeverity.Warned));

        (await sample.ValidateAsync()).Should().BeNull();

        var report = sample.Report()!.Value;
        sample.Rows().Should().Contain([
            "\"sprk_event\",\"0\",\"7\",\"7\",\"invariants\",\"warned\",\"sample-code\",\"Sample reason.\"",
            "\"sprk_matter\",\"0\",\"1\",\"1\",\"plausibility\",\"warned\",\"oneOf\",\"Rule added: sprk_mattername is none of the listed values.\""]);
        string.Join('\n', sample.Rows()).Should().NotContainAny(Planted);
        int[] Counts(string table) => [.. new[] { "mapped", "rejected", "warned", "accepted" }.Select(count => report.Json["tables"]![table]![count]!.GetValue<int>())];
        Counts(Matters).Should().Equal(5, 2, 1, 3);
        Counts("sprk_event").Should().Equal(7, 5, 1, 2);
        Counts("sprk_document").Should().Equal(7, 5, 0, 2);
        report.Json["sections"]!["plausibility"]!["tables"]!.ToJsonString().Should().Be(
            """{"sprk_matter":{"findings":{"entries":[{"code":"oneOf","count":1,"field":"added"}],"total":1},"notCompared":{"entries":[],"total":0},"rejected":0,"rows":5}}""");

        sample.Job.SetStatus(ImportBatchStatus.Staged);
        (await sample.ValidateAsync()).Should().BeNull();
        sample.Report()!.Value.Bytes.Should().Equal(report.Bytes);
    }

    [Fact]
    public async Task Validate_ARowThatBreaksARuleInAnAllOrNothingTable_DoesNotBlock()
    {
        using var sample = await MappedAsync(definition: WithRule(Definition, "people", "{ rule: oneOf, args: [lastname, Ibis-Name] }"));

        (await sample.ValidateAsync()).Should().BeNull();

        var people = sample.Report()!.Value.Json["tables"]![People]!;
        (people["rejected"]!.GetValue<int>(), people["warned"]!.GetValue<int>()).Should().Be((0, 1));
        string.Join('\n', sample.Rows()).Should().NotContainAny(Planted);
    }

    /// <summary>The dates come from the map stage: 2019-01-02 is before the range, and the first day of it is in.</summary>
    [Fact]
    public async Task Validate_ADateOutOfRange_IsWarnedOf_AndTheBoundItselfIsNot()
    {
        using var sample = await MappedAsync(definition: WithRule(Definition, "matters", "{ rule: range, args: [sprk_openeddate, 2026-02-01, 2026-03-01] }"));

        (await sample.ValidateAsync()).Should().BeNull();

        sample.Rows().Should().Equal(
            "\"sprk_matter\",\"0\",\"2\",\"2\",\"plausibility\",\"warned\",\"range\",\"Rule added: sprk_openeddate is below the lowest value.\"");
    }

    [Fact]
    public async Task Validate_ADefectOfTheSchemaInAnAllOrNothingTable_BlocksUnderSchema()
    {
        using var sample = await MappedAsync(persons: "PERSON_ID,LAST_NAME\n21,Ibis-Name\n22,\n");

        await BlocksAsync(sample, "schema");
    }

    [Fact]
    public async Task Validate_AValueNoCodeListHas_BlocksUnderItsSection()
    {
        using var sample = await MappedAsync(Cases.Replace("SHUT", "Newt-Code", StringComparison.Ordinal));

        var report = await BlocksAsync(sample, "unmappedCodeValues");

        report["sections"]!["unmappedCodeValues"]!["status"]!["unmapped"]!["entries"]!.ToJsonString().Should().Be("""[{"count":1,"value":"Newt-Code"}]""");
        report["tables"]![Matters]!["rejected"]!.GetValue<int>().Should().Be(1);
    }

    [Fact]
    public async Task Validate_RowsTheExtractLost_BlockUnderVolume()
    {
        using var sample = await MappedAsync();
        var staging = sample.Job.Staging.Inner;
        var profile = JsonNode.Parse((await staging.GetReportAsync(StageFixture.BatchId, StagingReportName.Profile))!)!;
        profile["sections"]!["generic"]!["sets"]![0]!["rows"] = 5;
        await staging.PutReportAsync(StageFixture.BatchId, StagingReportName.Profile, BinaryData.FromString(profile.ToJsonString()), overwrite: true);

        var report = await BlocksAsync(sample, "volume");

        report["sections"]!["volume"]!["differences"]!["total"]!.GetValue<int>().Should().Be(1);
    }

    // ---- a map run that stopped ----

    [Fact]
    public async Task Validate_AfterAnUndecidedUser_ReportsTheCause_AndSaysOfEachOtherSectionThatItDidNotRun()
    {
        using var sample = await ExtractedAsync();
        sample.Routes.People.Undecided("yak@example.test", "read-failed");
        (await sample.MapAsync()).Should().Be("ONBOARDING_USERS_UNDECIDED");
        sample.StandIns.Remove("fieldMapping");

        var report = await BlocksAsync(sample, "unresolvedUsers");

        report["sections"]!["unresolvedUsers"]!["read-failed"]!["entries"]!.ToJsonString().Should().Be("""[{"user":"Yak-User"}]""");
        var notRun = report["notRun"]!.AsObject();
        notRun.Select(section => section.Key).Should().BeEquivalentTo(["schema", "unmappedCodeValues", "volume", "referential", "sourceKeys", "dedupe", "plausibility", "owners", "people", .. NotBuilt.Except(["fieldMapping"])]);
        notRun.Should().OnlyContain(section => section.Value!.GetValue<string>() == "ONBOARDING_USERS_UNDECIDED");
        Names(report["notBuilt"]).Should().Contain("fieldMapping");
        report["tables"]!.AsObject().Should().BeEmpty();
        report["sections"]!["triggerPolicy"]!["preset"]!.GetValue<string>().Should().Be("initial-import");
        (report["fallbackTeam"]!.GetValue<Guid>(), report["fallbackTeamPeople"]!.GetValue<int>()).Should().Be((Team, 3));
        sample.Rows().Should().BeEmpty();
    }

    [Fact]
    public async Task Validate_AfterACodeListThatIsWrong_ReportsItsErrors()
    {
        using var sample = await ExtractedAsync(definition: Definition.Replace("SHUT: 2", "SHUT: 99123", StringComparison.Ordinal));
        (await sample.MapAsync()).Should().Be("ONBOARDING_CODE_LISTS_INVALID");

        var report = await BlocksAsync(sample, "unmappedCodeValues");

        var error = report["sections"]!["unmappedCodeValues"]!["errors"]!["entries"]!.AsArray().Should().ContainSingle().Subject!;
        (error["list"]!.GetValue<string>(), error["target"]!.GetValue<string>()).Should().Be(("status", "99123"));
        report["notRun"]!["unresolvedUsers"]!.GetValue<string>().Should().Be("ONBOARDING_CODE_LISTS_INVALID");
    }

    [Fact]
    public async Task Validate_AfterAnyOtherStopOfTheMap_WritesNoReport()
    {
        using var sample = await ExtractedAsync(definition: Definition.Replace("source: CLIENTS", "source: NOWHERE", StringComparison.Ordinal));
        (await sample.MapAsync()).Should().Be("ONBOARDING_MAPPING_SOURCE_UNKNOWN");

        await RefusesAsync(sample, "ONBOARDING_MAP_NOT_FINISHED");
    }

    [Fact]
    public async Task Validate_AStopOfAnEarlierMapRun_IsNotTheLastRuns()
    {
        using var sample = await ExtractedAsync();
        sample.Routes.People.Undecided("yak@example.test", "read-failed");
        await sample.MapAsync();
        sample.Job.Tables.Change(OnboardingTables.Runs, sample.Job.Queue("map"), ("sprk_status", new OptionSetValue(3)));

        await RefusesAsync(sample, "ONBOARDING_MAP_NOT_FINISHED");
    }

    // ---- the trigger policy ----

    [Fact]
    public async Task Validate_WithoutARequest_BlocksAndSaysSo()
    {
        using var sample = await MappedAsync();
        sample.Change("sprk_triggerpolicyrequest", null);

        var report = await BlocksAsync(sample, "triggerPolicy");

        report["sections"]!["triggerPolicy"]!.ToJsonString().Should().Be("""{"code":"ONBOARDING_TRIGGER_POLICY_MISSING"}""");
        var matters = report["tables"]![Matters]!.AsObject();
        (matters.ContainsKey("live"), matters["live"], matters["baselined"], matters["dontMonitor"]).Should().Be((true, null, null, null));
    }

    private const string TypeRequest =
        """{"preset":"custom","document":{"schemaVersion":1,"default":"baseline","columns":{"sprk_matter":{"sprk_mattertype":"code"}},"tables":{"sprk_matter":{"dontMonitorWhen":[{"name":"marks","when":[{"code":"sprk_mattertype","in":["TM"]}]}],"liveWhen":[{"name":"patents","when":[{"code":"sprk_mattertype","in":["pat"]}]}]}}}}""";

    /// <summary>A rule that tests a lookup: the codes are those of the rows that the mapping's code list gives, inactive ones too.</summary>
    [Fact]
    public async Task Validate_ARuleOnALookup_CountsByTheTextOfTheRow_AndStoresThePlaceOfTheCodes()
    {
        using var sample = await WithTypesAsync();

        (await sample.ValidateAsync()).Should().BeNull();

        var table = sample.Report()!.Value.Json["tables"]![Matters]!;
        (table["live"]!.GetValue<int>(), table["baselined"]!.GetValue<int>(), table["dontMonitor"]!.GetValue<int>()).Should().Be((1, 1, 1));
        ((string)sample.Batch["sprk_triggerpolicy"]).Should().StartWith(
            """{"codeColumns":{"sprk_matter":{"sprk_mattertype":{"column":"sprk_code","table":"sprk_mattertype_ref"}}},""").And.Contain("\"Pat\"").And.NotContain("\"pat\"");
    }

    /// <summary>The code of a reference row is cleared after the map stage has given its id to a row.</summary>
    [Fact]
    public async Task Validate_ARowWhoseReferenceRowHasNoText_BlocksAndGivesNoCount()
    {
        using var sample = await WithTypesAsync();
        sample.Stored.Find("sprk_mattertype_ref", "sprk_code", "OLD")["sprk_code"] = "  ";

        var report = await BlocksAsync(sample, "triggerPolicy");

        report["sections"]!["triggerPolicy"]!["undecided"]!.ToJsonString().Should().Be("""{"sprk_matter":1}""");
        report["tables"]![Matters]!["live"].Should().BeNull();
    }

    [Fact]
    public async Task Validate_ACodeOfARowThatIsSwitchedOff_Blocks()
    {
        using var sample = await WithTypesAsync();
        sample.Stored.Find("sprk_mattertype_ref", "sprk_code", "TM")["statecode"] = new OptionSetValue(1);

        var report = await BlocksAsync(sample, "triggerPolicy");

        report["sections"]!["triggerPolicy"]!["errors"]!["entries"]!.AsArray().Should().ContainSingle().Which!["code"]!.GetValue<string>()
            .Should().Be("trigger-policy-code-not-found");
    }

    /// <summary>Three matters whose types are an active, another active and an inactive row, and a policy that tests the type.</summary>
    private static async Task<ValidateSample> WithTypesAsync()
    {
        var definition = Definition
            .Replace("        statuscode: {", "        sprk_mattertype: { fn: code_list, args: [STYLE, { const: types }] }\n        statuscode: {", StringComparison.Ordinal)
            .Replace("  codeLists:", "  codeLists:\n    types: { target: { kind: reference, table: sprk_mattertype_ref, matchColumn: sprk_code }, values: { P: Pat, T: TM, O: OLD }, unmapped: reject }", StringComparison.Ordinal);
        const string cases = """
            CASE_ID,KIND,TITLE,OPENED,CLIENT,STATE,STYLE
            1,PAT,Zebra-Title,2026-02-01,10,OPEN,P
            2,PAT,Walrus-Title,2019-01-02,10,OPEN,T
            3,PAT,Lynx-Title,2026-03-01,11,SHUT,O
            """;
        var sample = await ValidateSample.ExtractedAsync(cases, definition: definition);
        sample.Schema.Column(Matters, new ColumnMetadata("sprk_mattertype", "Lookup", true, false, null, Targets: ["sprk_mattertype_ref"], IsValidForCreate: true));
        sample.Schema.Column("sprk_mattertype_ref", new ColumnMetadata("sprk_code", "String", true, false, 100));
        sample.Schema.Column("sprk_mattertype_ref", new ColumnMetadata("statecode", "State", true, false, null));
        foreach (var code in new[] { "Pat", "TM", "OLD" })
        {
            sample.Stored.Add("sprk_mattertype_ref", null, columns: ("sprk_code", code));
        }

        sample.Stored.Find("sprk_mattertype_ref", "sprk_code", "OLD")["statecode"] = new OptionSetValue(1);
        sample.Change("sprk_triggerpolicyrequest", TypeRequest);
        (await sample.MapAsync()).Should().BeNull();
        return sample;
    }

    // ---- the owner route ----

    [Fact]
    public async Task Validate_AsksTheOwnerRouteFirst_OneQuestionPerTableItKnows()
    {
        using var sample = await MappedAsync();

        await sample.ValidateAsync();

        var questions = sample.Routes.OwnerCalls[0].Questions;
        questions.Select(question => question.Table).Should().Equal(People, Matters);
        questions.Should().OnlyContain(question => question.Parents.Count == 0 && question.ActingUserId == null && question.PairTypeId == null);
        sample.Report()!.Value.Json["sections"]!["ownerAnswers"]!["conferringColumns"]!["sprk_matter"]!["entries"]!.ToJsonString()
            .Should().Be("""["sprk_assignedattorney1","sprk_sampleperson"]""");
    }

    [Fact]
    public async Task Validate_ABatchWithoutATeam_StatesNullTwice()
    {
        using var sample = await MappedAsync();
        sample.Change("sprk_fallbackteam", null);
        sample.Routes.Team = null;

        (await sample.ValidateAsync()).Should().BeNull();

        var report = sample.Report()!.Value.Json;
        (report.ContainsKey("fallbackTeam"), report["fallbackTeam"], report.ContainsKey("fallbackTeamPeople"), report["fallbackTeamPeople"])
            .Should().Be((true, null, true, null));
    }

    public static TheoryData<string, bool> TeamsThatDoNotHold => new()
    {
        { "no response", false }, { "loading", false }, { "undecided", true }, { "not stated", true }, { "another", true },
        { "no count", true }, { "nobody", true }, { "stated for none", true }, { "no team reference", true },
    };

    [Theory]
    [MemberData(nameof(TeamsThatDoNotHold))]
    public async Task Validate_ATeamThatIsNotConfirmed_Blocks(string how, bool columnsKnown)
    {
        using var sample = await MappedAsync();
        if (how == "stated for none")
        {
            sample.Change("sprk_fallbackteam", null);
        }
        else if (how == "no team reference")
        {
            sample.Change("sprk_fallbackteam", new EntityReference("systemuser", Team));
        }

        sample.Routes.Owners = response => how switch
        {
            "no response" => null,
            "loading" => response with { BatchStatus = OwnerAnswersContract.LoadingStatus },
            "undecided" => response with { Answers = response.Answers!.Skip(1).ToList() },
            "not stated" => response with { FallbackTeam = null },
            "another" => response with { FallbackTeam = response.FallbackTeam! with { Id = StageFixture.OtherId } },
            "no count" => response with { FallbackTeam = response.FallbackTeam! with { EnabledPeople = null } },
            "nobody" => response with { FallbackTeam = response.FallbackTeam! with { EnabledPeople = 0 } },
            _ => response,
        };

        // A question without an answer blocks the section of the rows' owners too.
        var report = await BlocksAsync(sample, how is "no response" or "undecided" ? ["ownerAnswers", "owners"] : ["ownerAnswers"]);

        var section = report["sections"]!["ownerAnswers"]!;
        section["reason"]!.GetValue<string>().Should().Be("The chosen team is not allowed, has nobody in it, or could not be checked.");
        Names(section["codes"]!["entries"]).Should().Equal(
            columnsKnown ? ["ONBOARDING_FALLBACK_TEAM_UNCHECKED"] : ["ONBOARDING_FALLBACK_TEAM_UNCHECKED", "ONBOARDING_CONFERRING_COLUMNS_UNKNOWN"]);
    }

    [Theory]
    [InlineData("undecided")]
    [InlineData("no response")]
    [InlineData("loading")]
    public async Task Validate_ABatchWithoutATeam_WhoseAnswerIsUndecided_SaysThatTheTeamCouldNotBeChecked(string how)
    {
        using var sample = await MappedAsync();
        sample.Change("sprk_fallbackteam", null);
        sample.Routes.Team = null;
        sample.Routes.Owners = response => how switch
        {
            "undecided" => response with { Answers = response.Answers!.Skip(1).ToList() },
            "loading" => response with { BatchStatus = OwnerAnswersContract.LoadingStatus },
            _ => null,
        };

        var section = (await BlocksAsync(sample, how is "loading" ? ["ownerAnswers"] : ["ownerAnswers", "owners"]))["sections"]!["ownerAnswers"]!;

        section["reason"]!.GetValue<string>().Should().Be("Whether the batch has a fallback team could not be checked.");
        Names(section["codes"]!["entries"]).Should().Contain("ONBOARDING_FALLBACK_TEAM_UNCHECKED");
    }

    [Fact]
    public async Task Validate_ATableWithoutAListOfColumns_Blocks()
    {
        using var sample = await MappedAsync();
        sample.Routes.Owners = response => response with { ConferringColumns = response.ConferringColumns!.Where(table => table.Key != People).ToDictionary() };

        var section = (await BlocksAsync(sample, "ownerAnswers"))["sections"]!["ownerAnswers"]!;

        Names(section["codes"]!["entries"]).Should().Equal("ONBOARDING_CONFERRING_COLUMNS_UNKNOWN");
        section["conferringColumns"]!["contact"]!.GetValue<string>().Should().Be("not known");
    }

    // ---- changes and faults during the run ----

    [Fact]
    public async Task Validate_ABatchChangedDuringTheRun_StaysAsTheOtherWriterLeftIt()
    {
        using var sample = await MappedAsync();
        const string Other = """{"preset":"delta"}""";
        sample.StandIns["fieldMapping"] = new StandInCheck("fieldMapping") { OnCheck = () => sample.Change("sprk_triggerpolicyrequest", Other) };

        (await sample.ValidateAsync()).Should().Be(Changed);

        (sample.Job.Status, sample.Batch["sprk_triggerpolicyrequest"]).Should().Be((ImportBatchStatus.Staged, Other));
        sample.Batch.Contains("sprk_reporthash").Should().BeFalse();
        sample.Report().Should().NotBeNull("the report was written before the move");
    }

    [Theory]
    [InlineData("extract", 0)]
    [InlineData("extract", 2)]
    [InlineData("map", 0)]
    [InlineData("map", 1)]
    public async Task Validate_AnExtractOrMapStartedDuringTheRun_DoesNotMoveTheBatch(string stage, int status)
    {
        using var sample = await MappedAsync();
        sample.StandIns["fieldMapping"] = new StandInCheck("fieldMapping")
        {
            OnCheck = () => sample.Job.Tables.Change(OnboardingTables.Runs, sample.Job.Queue(stage), ("sprk_status", new OptionSetValue(status))),
        };

        (await sample.ValidateAsync()).Should().Be(Changed);

        sample.Job.Status.Should().Be(ImportBatchStatus.Staged);
        sample.Job.Tables.Updates.Should().NotContain(update => update.Table == OnboardingTables.Batches);
    }

    [Theory]
    [InlineData("check")]
    [InlineData("report")]
    [InlineData("move")]
    public async Task Validate_AFault_LeavesTheBatchStaged(string where)
    {
        using var sample = await MappedAsync();
        var fault = new DataException("Zebra-Title");
        switch (where)
        {
            case "check":
                sample.StandIns["invariants"] = new StandInCheck("invariants") { OnCheck = () => throw fault };
                break;
            case "report":
                sample.Job.Staging.AfterReport = () => throw fault;
                break;
            default:
                sample.Job.Tables.UpdateFault = (table, _) => table == OnboardingTables.Batches ? fault : null;
                break;
        }

        (await sample.ValidateAsync()).Should().Be("ONBOARDING_STAGE_FAILED");

        sample.Job.Status.Should().Be(ImportBatchStatus.Staged);
        (sample.Report() is null).Should().Be(where == "check");
    }

    [Fact]
    public async Task Validate_AReportOverTheLimit_IsNotStored()
    {
        using var sample = await MappedAsync();
        sample.Job.Settings["Validation:MaxReportBytes"] = "1000";

        (await sample.ValidateAsync()).Should().Be("ONBOARDING_REPORT_TOO_LARGE");

        (sample.Report(), sample.Job.Status).Should().Be((null, ImportBatchStatus.Staged));
    }
}
