using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Sources.Canonical;
using Sprk.Onboarding.Job.Sources;
using Sprk.Onboarding.Job.Stages.Extract;
using Sprk.Onboarding.Job.Staging;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Stages;

/// <summary>
/// The extract stage (task 031, <c>notes/031-stages-design.md</c> sections 1, 3 and 6), run as the job runs it. A refusal leaves staging
/// and the batch as they were and ends the run as Failed with its code; the rows of two extracts never mix.
/// </summary>
public class ExtractStageTests
{
    private const int Queued = 0;
    private const int Running = 1;
    private const int Completed = 2;
    private const int Failed = 3;
    private const string WrongState = "ONBOARDING_BATCH_WRONG_STATE";
    private const string Changed = "ONBOARDING_BATCH_CHANGED";
    private const string NotQueued = "ONBOARDING_STAGE_RUN_NOT_QUEUED";

    /// <summary>Synthetic names and values of the source; none may stand in a log line.</summary>
    private static readonly string[] SourceTexts = ["CASES", "CLIENTS", "CASE_ID", "Zebra", "Walrus", "Vole"];

    private static async Task RefusesAsync(StageFixture fixture, string code, Guid? run = null)
    {
        var id = run ?? fixture.Queue("extract");
        var version = fixture.Tables[OnboardingTables.Batches, StageFixture.BatchId].RowVersion;

        (await fixture.JobAsync("extract", id)).Should().Be(JobExitCodes.Failure);

        fixture.Run(id).Should().Be((Failed, code));
        NothingHappened(fixture, code);
        fixture.Tables[OnboardingTables.Batches, StageFixture.BatchId].RowVersion.Should().Be(version);
    }

    /// <summary>Nothing but the note for people, when the source could not be read.</summary>
    private static void NothingHappened(StageFixture fixture, string code)
    {
        fixture.Staging.Writes.Should().Equal(code == "ONBOARDING_SOURCE_UNREADABLE" ? ["report ExtractRefusal"] : []);
        fixture.Tables.Updates.Should().NotContain(update => update.Table == OnboardingTables.Batches);
        fixture.Logs.Lines.Should().Contain(line => line.Contains("Onboarding job refused") && line.Contains($"Code={code}") && line.Contains("ExitCode=1"));
        NoSourceTextIsLogged(fixture);
    }

    private static void NoSourceTextIsLogged(StageFixture fixture) =>
        fixture.Logs.Lines.Should().NotContain(line => SourceTexts.Any(text => line.Contains(text)));

    // ---- the extract ----

    [Fact]
    public async Task Extract_StagesEveryRowAndColumn_MovesTheBatch_AndCompletesTheRun()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        var run = fixture.Queue("extract");

        (await fixture.JobAsync("extract", run)).Should().Be(JobExitCodes.Success);

        fixture.Status.Should().Be(ImportBatchStatus.Staged);
        fixture.Run(run).Should().Be((Completed, null));
        var summary = (await fixture.SummaryAsync())!;
        summary.RunId.Should().Be(run);
        summary.MappingVersion.Should().Be(1);
        summary.Sets.Select(set => (set.Key, set.Name, set.Rows, set.Errors)).Should().Equal(("set_001", "CASES", 3, 0), ("set_002", "CLIENTS", 2, 1));
        summary.Sets[1].Columns.Should().Equal("CLIENT_ID", "NAME", "UNUSED");

        var rows = await fixture.RowsAsync();
        rows["set_001"].Select(row => row.RowNumber).Should().Equal(1, 2, 3);
        rows["set_002"].Select(row => row.RowNumber).Should().Equal(1, 3);
        rows["set_002"][1].Values.Should().Equal(new Dictionary<string, object?> { ["CLIENT_ID"] = "12", ["NAME"] = "Newt-Name", ["UNUSED"] = "y" });
        var error = (await fixture.Reader.ReadErrorsAsync(StageFixture.BatchId, summary, CancellationToken.None).ToListAsync()).Should().ContainSingle().Subject;
        (error.SetKey, error.RowNumber, error.Code).Should().Be(("set_002", 2, "column-count"));
        error.Reason.Should().NotContain("Vole");
        (await fixture.RawTablesAsync()).Should().Equal($"x{run:N}_errors", $"x{run:N}_set_001", $"x{run:N}_set_002");
    }

    [Fact]
    public async Task Extract_LogsKeysAndCounts_NeverANameOrAValueOfTheSource()
    {
        using var fixture = await StageFixture.WithSourceAsync();

        await fixture.JobAsync("extract", fixture.Queue("extract"));

        fixture.Logs.Lines.Should().Contain(line => line.Contains("Set=set_002") && line.Contains("Rows=2") && line.Contains("Errors=1"));
        NoSourceTextIsLogged(fixture);
    }

    [Fact]
    public async Task Extract_WritesRowsInPartsOfTheConfiguredSize_WithoutAnEmptyOne()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.Settings["Onboarding:ExtractRowsPerPart"] = "2";
        fixture.Files.Add("CASES.csv", "CASE_ID\n1\n2\n3\n4\n5\n");
        var run = fixture.Queue("extract");

        await fixture.JobAsync("extract", run);

        fixture.Staging.Writes.Should().Equal(
            $"rows Raw x{run:N}_set_001 0", $"rows Raw x{run:N}_set_001 1", $"rows Raw x{run:N}_set_001 2",
            $"rows Raw x{run:N}_set_002 0", $"rows Raw x{run:N}_errors 0", "report ExtractSummary");
        (await fixture.RowsAsync())["set_001"].Select(row => row.Values["CASE_ID"]).Should().Equal("1", "2", "3", "4", "5");
    }

    [Fact]
    public async Task Extract_RunsOnAStagedBatch_AndWritesStatusAndTimeOnly()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.SetStatus(ImportBatchStatus.Staged);

        (await fixture.JobAsync("extract", fixture.Queue("extract"))).Should().Be(JobExitCodes.Success);

        fixture.Tables.Updates.Where(update => update.Table == OnboardingTables.Batches).Should().ContainSingle()
            .Which.Fields.Keys.Should().BeEquivalentTo("sprk_batchstatus", "sprk_statuschangedon");
        fixture.Tables.Asked.Should().Contain("sprk_createdbyperson").And.NotContain("sprk_initiatedby");
    }

    // ---- refusals: the run ----

    [Theory]
    [InlineData("no-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("99999999-0000-4000-8000-000000000001")] // names no run
    public async Task Extract_WithoutARun_IsRefused(string correlationId)
    {
        using var fixture = await StageFixture.WithSourceAsync();

        (await fixture.JobAsync("extract", correlationId)).Should().Be(JobExitCodes.Failure);

        NothingHappened(fixture, NotQueued);
    }

    [Theory]
    [InlineData("extract", true, Queued)] // another batch's
    [InlineData("profile", false, Queued)] // another stage's
    [InlineData("extract", false, Running)] // another execution has it
    [InlineData("extract", false, Completed)]
    public async Task Extract_WithARunThatIsNotItsOwn_IsRefused_AndLeavesTheRunAlone(string stage, bool anotherBatch, int status)
    {
        using var fixture = await StageFixture.WithSourceAsync();
        var run = fixture.Queue(stage, anotherBatch ? StageFixture.OtherId : null);
        fixture.Tables.Change(OnboardingTables.Runs, run, ("sprk_status", new OptionSetValue(status)));

        (await fixture.JobAsync("extract", run)).Should().Be(JobExitCodes.Failure);

        NothingHappened(fixture, NotQueued);
        fixture.Run(run).Should().Be((status, null));
    }

    // ---- refusals: the batch ----

    public static IEnumerable<object[]> ClosedStatuses() =>
        Enum.GetValues<ImportBatchStatus>().Except([ImportBatchStatus.Staged]).Select(status => new object[] { status });

    [Theory]
    [MemberData(nameof(ClosedStatuses))]
    public async Task Extract_OnAnyOtherStatus_IsRefused(ImportBatchStatus status)
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.SetStatus(status);

        await RefusesAsync(fixture, WrongState);
    }

    public static IEnumerable<object[]> ApprovalColumns() => ImportBatchStore.ApprovalColumns.Select(column => new object[] { column });

    private static object ApprovalValue(string column) => column switch
    {
        "sprk_approval" => new EntityReference("sprk_decisionrecord", StageFixture.OtherId),
        "sprk_approvedmappingversion" => 1,
        "sprk_approvedfallbackteam" => new EntityReference("team", StageFixture.OtherId),
        _ => "aaaa",
    };

    [Theory]
    [MemberData(nameof(ApprovalColumns))]
    public async Task Extract_OnAStagedBatchThatHoldsAnApprovalValue_IsRefused(string column)
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.SetStatus(ImportBatchStatus.Staged);
        fixture.Tables.Change(OnboardingTables.Batches, StageFixture.BatchId, (column, ApprovalValue(column)));

        await RefusesAsync(fixture, WrongState);
    }

    [Theory]
    [MemberData(nameof(ApprovalColumns))]
    public async Task Extract_WhenNoProfileGrantsTheReadOfAnApprovalColumn_IsRefused_ThoughTheColumnComesBackEmpty(string column)
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.SetStatus(ImportBatchStatus.Staged);
        fixture.Tables.Change(OnboardingTables.Batches, StageFixture.BatchId, (column, ApprovalValue(column)));
        fixture.Tables.Granted.Remove(column);
        fixture.Tables.Hidden.Add(column);

        await RefusesAsync(fixture, WrongState);
    }

    [Fact]
    public async Task Extract_WhenThePermissionQuestionFails_IsRefused()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.Tables.PermissionFault = new TimeoutException("CASES");

        await RefusesAsync(fixture, WrongState);
    }

    [Fact]
    public async Task Extract_WhenTheRunHasNoReadablePerson_IsRefused()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.Tables.Hidden.Add("sprk_createdbyperson");

        await RefusesAsync(fixture, WrongState);
    }

    [Theory]
    [InlineData(false)] // nobody
    [InlineData(true)] // somebody else
    public async Task Extract_WhenTheBatchsStagerIsNotTheRunsPerson_IsRefused(bool somebodyElse)
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.Tables.Change(OnboardingTables.Batches, StageFixture.BatchId,
            ("sprk_stagedby", somebodyElse ? new EntityReference("systemuser", StageFixture.OtherId) : null));

        await RefusesAsync(fixture, WrongState);
    }

    [Fact]
    public async Task Extract_OnABatchItMayNotStage_IsRefusedBeforeTheMappingIsAsked()
    {
        using var fixture = new StageFixture(); // it has no mapping either
        fixture.SetStatus(ImportBatchStatus.Approved);

        await RefusesAsync(fixture, WrongState);
    }

    // ---- refusals: the mapping and the source ----

    [Fact]
    public async Task Extract_WithoutAMapping_IsRefused()
    {
        using var fixture = new StageFixture();
        await RefusesAsync(fixture, "ONBOARDING_MAPPING_MISSING");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Not A Customer Id")]
    public async Task Extract_ForACustomerThatCanHaveNoMapping_IsRefused(string? customer)
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.Tables.Change(OnboardingTables.Batches, StageFixture.BatchId, ("sprk_customerid", customer));

        await RefusesAsync(fixture, "ONBOARDING_MAPPING_MISSING");
    }

    [Fact]
    public async Task Extract_TakesTheNewestMapping_AndRefusesAFormatNoAdapterReads()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        await fixture.SaveMappingAsync("carrier-pigeon");

        await RefusesAsync(fixture, "ONBOARDING_SOURCE_FORMAT_UNKNOWN");
    }

    [Fact]
    public async Task Extract_WithoutASourceFile_IsRefused()
    {
        using var fixture = new StageFixture();
        await fixture.SaveMappingAsync("csv");

        await RefusesAsync(fixture, "ONBOARDING_SOURCE_EMPTY");
    }

    [Fact]
    public async Task Extract_OfASourceThatCannotBeRead_IsRefused_AndLogsTheAdaptersCodeOnly()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.Files.Add("CASES.csv", "CASE_ID,CASE_ID\n1,2\n");

        await RefusesAsync(fixture, "ONBOARDING_SOURCE_UNREADABLE");

        fixture.Logs.Lines.Should().Contain(line => line.Contains("SourceCode=header-repeated"));
    }

    // ---- the note on a refused source ----

    private static async Task<string?> NoteAsync(StageFixture fixture) =>
        (await fixture.Staging.Inner.GetReportAsync(StageFixture.BatchId, StagingReportName.ExtractRefusal))?.ToString();

    [Fact]
    public async Task RefusedSource_LeavesANoteWithTheRunTheCodeAndTheNames_AndNothingElse()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.Files.Add("CASES.csv", "CASE_ID,CASE_ID\nZebra-1,2\n");
        var run = fixture.Queue("extract");

        await RefusesAsync(fixture, "ONBOARDING_SOURCE_UNREADABLE", run);

        (await NoteAsync(fixture)).Should().Be(
            $"{{\"formatVersion\":1,\"batchId\":\"{StageFixture.BatchId:D}\",\"runId\":\"{run:D}\",\"code\":\"header-repeated\",\"files\":[\"CASES.csv\"],"
            + "\"sets\":[],\"columns\":[],\"columnPositions\":[1,2],\"options\":[],\"cut\":false}");
    }

    [Fact]
    public async Task RefusedSource_AgainForAnotherReason_ReplacesTheNote()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.Files.Add("CASES.csv", "CASE_ID,CASE_ID\n1,2\n");
        await fixture.JobAsync("extract", fixture.Queue("extract"));
        fixture.Files.Add("CASES.csv", "CASE_ID,\n1,2\n");
        var second = fixture.Queue("extract");

        await fixture.JobAsync("extract", second);

        (await NoteAsync(fixture)).Should().Contain($"{second:D}").And.Contain("header-empty").And.NotContain("header-repeated");
    }

    [Fact]
    public async Task ExtractThatSucceeds_RemovesTheNote_AfterItsSummary()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.Files.Add("CASES.csv", "CASE_ID,CASE_ID\n1,2\n");
        await fixture.JobAsync("extract", fixture.Queue("extract"));
        fixture.Files.Add("CASES.csv", "CASE_ID\n1\n");

        (await fixture.JobAsync("extract", fixture.Queue("extract"))).Should().Be(JobExitCodes.Success);

        (await NoteAsync(fixture)).Should().BeNull();
        fixture.Staging.Writes.TakeLast(2).Should().Equal("report ExtractSummary", "remove report ExtractRefusal");
    }

    [Fact]
    public async Task NoteThatCannotBeWritten_ChangesNothingAboutTheRefusal()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.Files.Add("CASES.csv", "CASE_ID,CASE_ID\n1,2\n");
        fixture.Staging.Unwritable = StagingReportName.ExtractRefusal;

        await RefusesAsync(fixture, "ONBOARDING_SOURCE_UNREADABLE");

        (await NoteAsync(fixture)).Should().BeNull();
        fixture.Logs.Lines.Should().Contain(line => line.Contains("not written") && line.Contains("ExceptionType=InvalidOperationException"));
    }

    [Fact]
    public async Task NoteThatCannotBeRemoved_ChangesNothingAboutTheExtract()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.Staging.Unwritable = StagingReportName.ExtractRefusal;
        var run = fixture.Queue("extract");

        (await fixture.JobAsync("extract", run)).Should().Be(0);

        fixture.Run(run).Status.Should().Be(ImportBatchStageRuns.StatusCompleted);
        fixture.Logs.Lines.Should().Contain(line => line.Contains("not removed") && line.Contains("ExceptionType=InvalidOperationException"));
    }

    [Theory]
    [InlineData(ImportBatchStatus.Approved)]
    [InlineData(ImportBatchStatus.Loading)]
    public async Task BatchThatMayNotBeStaged_GetsNoNote_AlsoWhenItsSourceIsUnreadable(ImportBatchStatus status)
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.Files.Add("CASES.csv", "CASE_ID,CASE_ID\n1,2\n");
        fixture.SetStatus(status);

        await RefusesAsync(fixture, "ONBOARDING_BATCH_WRONG_STATE");

        (await NoteAsync(fixture)).Should().BeNull();
    }

    [Fact]
    public async Task Note_CutsWhatIsTooMuch_AndSaysSo()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        var name = new string('a', ExtractRefusalNote.MaxNameLength - 1) + "\U0001F600b";
        var refusal = new SourceReadException("columns-differ", "never written", new SourceNames
        {
            Files = [name],
            Columns = [.. Enumerable.Range(1, ExtractRefusalNote.MaxNames + 1).Select(number => $"c{number}")],
        });

        await ExtractRefusalReport.WriteAsync(
            fixture.Staging, StageFixture.BatchId, Guid.NewGuid(), refusal, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, CancellationToken.None);

        var note = System.Text.Json.Nodes.JsonNode.Parse((await NoteAsync(fixture))!)!;
        ((bool)note["cut"]!).Should().BeTrue();
        ((string)note["files"]![0]!).Should().Be(name[..(ExtractRefusalNote.MaxNameLength - 1)]);
        note["columns"]!.AsArray().Should().HaveCount(ExtractRefusalNote.MaxNames);
        note.ToJsonString().Should().NotContain("never written");
    }

    [Fact]
    public async Task Note_FullOfNamesOutsideAscii_IsStillOneThatCanBeRead()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        string[] names = [.. Enumerable.Repeat(new string('\u540D', ExtractRefusalNote.MaxNameLength), ExtractRefusalNote.MaxNames)];
        var refusal = new SourceReadException("columns-differ", "", new SourceNames
        {
            Files = names,
            Sets = names,
            Columns = names,
            Options = names,
            ColumnPositions = [.. Enumerable.Repeat(int.MaxValue, ExtractRefusalNote.MaxNames)],
        });

        await ExtractRefusalReport.WriteAsync(
            fixture.Staging, StageFixture.BatchId, Guid.NewGuid(), refusal, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, CancellationToken.None);

        var bytes = (await fixture.Staging.Inner.GetReportAsync(StageFixture.BatchId, StagingReportName.ExtractRefusal))!.ToArray();
        bytes.Length.Should().BeGreaterThan(128 * 1024).And.BeLessThanOrEqualTo(ExtractRefusalNote.MaxBytes);
        ExtractRefusalNote.Read(bytes)!.Sets.Should().Equal(names);
    }

    [Theory]
    [InlineData("legacy-ipms", true)]
    [InlineData("another-ipms", false)]
    public async Task Extract_OfACanonicalExport_NeedsItsManifestToNameTheBatchsSourceSystem(string system, bool taken)
    {
        using var fixture = new StageFixture();
        await fixture.SaveMappingAsync("canonical");
        var table = new TableDescriptorRegistry(TableDescriptorFile.Embedded(), RecordInvariants.Entries).All[0];
        fixture.Files
            .Add("t.csv", string.Join(',', CanonicalFormatGenerator.Columns(table)) + "\n")
            .Add("manifest.json", $"{{\"formatVersion\":1,\"sourceSystem\":\"{system}\",\"tables\":[{{\"table\":\"{table.Table}\",\"file\":\"t.csv\",\"rows\":0}}]}}");

        if (taken)
        {
            (await fixture.JobAsync("extract", fixture.Queue("extract"))).Should().Be(JobExitCodes.Success);
            return;
        }

        await RefusesAsync(fixture, "ONBOARDING_SOURCE_UNREADABLE");
        fixture.Logs.Lines.Should().Contain(line => line.Contains("SourceCode=source-system-differs"));
    }

    [Theory]
    [InlineData("$row")]
    [InlineData("$ROW")]
    public async Task Extract_OfASourceWithTheReservedColumn_IsRefused(string column)
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.Files.Add("CASES.csv", $"CASE_ID,{column}\n1,2\n");

        await RefusesAsync(fixture, "ONBOARDING_SOURCE_COLUMN_RESERVED");
    }

    // ---- in between ----

    [Fact]
    public async Task Extract_WhenTheBatchIsApprovedBeforeTheMove_StagesNothing_AndTheApprovalStands()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.SetStatus(ImportBatchStatus.Staged);
        var run = fixture.Queue("extract");
        fixture.Staging.OnList = () =>
        {
            fixture.SetStatus(ImportBatchStatus.Approved);
            fixture.Tables.Change(OnboardingTables.Batches, StageFixture.BatchId, ("sprk_approvedmappingversion", 1));
            return Task.CompletedTask;
        };

        (await fixture.JobAsync("extract", run)).Should().Be(JobExitCodes.Failure);

        fixture.Run(run).Should().Be((Failed, Changed));
        fixture.Status.Should().Be(ImportBatchStatus.Approved);
        fixture.Staging.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("csv", "CASES.csv", "CASE_ID,NEW_TITLE\n1,Zebra-Title\n")]
    [InlineData("csv", "CASES.csv", "CASE_ID\n1\n")]
    [InlineData("csv", "CASES.csv", "CASE_ID,TITLE,ADDED\n1,Zebra-Title,x\n")]
    [InlineData("json", "CASES.json", "[{\"CASE_ID\":1,\"NEW_TITLE\":\"Zebra-Title\"}]")]
    public async Task Extract_WhenTheSourcesColumnsChangedAfterTheyWereRead_IsRefused_AndWritesNoSummary(string format, string file, string changed)
    {
        using var fixture = await StageFixture.WithSourceAsync();
        await fixture.SaveMappingAsync(format);
        fixture.Files.Add("CASES.json", "[{\"CASE_ID\":1,\"TITLE\":\"Zebra-Title\"}]");
        var run = fixture.Queue("extract");
        fixture.Staging.OnList = () =>
        {
            fixture.Files.Add(file, changed);
            return Task.CompletedTask;
        };

        (await fixture.JobAsync("extract", run)).Should().Be(JobExitCodes.Failure);

        fixture.Run(run).Should().Be((Failed, "ONBOARDING_SOURCE_CHANGED"));
        (await fixture.SummaryAsync()).Should().BeNull();
        fixture.Logs.Lines.Should().NotContain(line => line.Contains("NEW_TITLE") || line.Contains("ADDED"));
        NoSourceTextIsLogged(fixture);
    }

    [Fact]
    public async Task Extract_OfJsonObjectsThatLackMembers_StagesTheMissingOnesAsEmpty()
    {
        using var fixture = new StageFixture();
        await fixture.SaveMappingAsync("json");
        fixture.Files.Add("CASES.json", "[{\"CASE_ID\":1},{\"TITLE\":\"Yak-Title\",\"CASE_ID\":2},{}]");

        (await fixture.JobAsync("extract", fixture.Queue("extract"))).Should().Be(JobExitCodes.Success);

        (await fixture.RowsAsync())["set_001"].Select(row => (row.Values["CASE_ID"], row.Values["TITLE"]))
            .Should().Equal(("1", null), ("2", "Yak-Title"), (null, null));
    }

    public static TheoryData<string, object> ChangesDuringTheRows() => new()
    {
        { "sprk_batchstatus", new OptionSetValue((int)ImportBatchStatus.Validated) },
        { "sprk_statuschangedon", new DateTime(2026, 12, 26, 9, 30, 16, DateTimeKind.Utc) },
        { "sprk_approvedreporthash", "aaaa" },
    };

    [Theory]
    [MemberData(nameof(ChangesDuringTheRows))]
    public async Task Extract_WhenTheBatchWentOnDuringTheRows_WritesNoSummary(string column, object value)
    {
        using var fixture = await StageFixture.WithSourceAsync();
        var run = fixture.Queue("extract");
        fixture.Staging.OnSecondTable = () =>
        {
            fixture.Tables.Change(OnboardingTables.Batches, StageFixture.BatchId, (column, value));
            return Task.CompletedTask;
        };

        (await fixture.JobAsync("extract", run)).Should().Be(JobExitCodes.Failure);

        fixture.Run(run).Should().Be((Failed, Changed));
        (await fixture.SummaryAsync()).Should().BeNull();
    }

    [Fact]
    public async Task Extract_ThatFailsDuringTheRows_WritesNoSummary_AndEndsTheRunAsFailed()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        var run = fixture.Queue("extract");
        fixture.Staging.OnSecondTable = () => throw new IOException("CASES Zebra-Title");

        (await fixture.JobAsync("extract", run)).Should().Be(JobExitCodes.Failure);

        fixture.Run(run).Should().Be((Failed, "ONBOARDING_STAGE_FAILED"));
        (await fixture.SummaryAsync()).Should().BeNull();
        fixture.Logs.Lines.Should().Contain(line => line.Contains("ExceptionType=IOException"));
        NoSourceTextIsLogged(fixture);
    }

    [Fact]
    public async Task Extract_ThatTheHostStopsDuringTheRows_WritesNoSummary_AndStillEndsTheRunAsFailed()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        var run = fixture.Queue("extract");
        fixture.Staging.OnSecondTable = () =>
        {
            fixture.Staging.StopHost!();
            return Task.CompletedTask;
        };

        (await fixture.JobAsync("extract", run)).Should().Be(JobExitCodes.Failure);

        fixture.Run(run).Should().Be((Failed, "ONBOARDING_STAGE_CANCELLED"));
        (await fixture.SummaryAsync()).Should().BeNull();
    }

    [Theory]
    [InlineData(false)] // a fault
    [InlineData(true)] // somebody else ended the run
    public async Task Extract_WhoseRunCannotBeCompleted_ExitsOne(bool endedByAnother)
    {
        using var fixture = await StageFixture.WithSourceAsync();
        var run = fixture.Queue("extract");
        if (endedByAnother)
        {
            fixture.Staging.AfterReport = () =>
            {
                fixture.Tables.Change(OnboardingTables.Runs, run, ("sprk_status", new OptionSetValue(Failed)));
                return Task.CompletedTask;
            };
        }
        else
        {
            fixture.Tables.UpdateFault = (table, fields) =>
                table == OnboardingTables.Runs && ((OptionSetValue)fields["sprk_status"]).Value == Completed ? new TimeoutException() : null;
        }

        (await fixture.JobAsync("extract", run)).Should().Be(JobExitCodes.Failure);

        (await fixture.SummaryAsync())!.RunId.Should().Be(run);
        fixture.Run(run).Status.Should().NotBe(Completed);
    }

    [Fact]
    public async Task Extract_WhoseFailureCannotBeRecorded_ExitsOne_AndTheLogStillSaysWhyItFailed()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        fixture.SetStatus(ImportBatchStatus.Approved);
        fixture.Tables.UpdateFault = (_, fields) =>
            fields.ContainsKey("sprk_errorcode") ? new TimeoutException() : null;

        (await fixture.JobAsync("extract", fixture.Queue("extract"))).Should().Be(JobExitCodes.Failure);

        fixture.Logs.Lines.Should().Contain(line => line.Contains("Stage run not ended") && line.Contains(WrongState) && line.Contains("TimeoutException"));
        fixture.Logs.Lines.Should().Contain(line => line.Contains("Onboarding job refused") && line.Contains($"Code={WrongState}"));
    }

    // ---- two extracts ----

    [Fact]
    public async Task Extract_ThatGoesOnAfterANewerOne_WritesNoSummary_AndLeavesTheNewerRowsAlone()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        var older = fixture.Queue("extract");
        var newer = fixture.Queue("extract");
        fixture.Staging.OnSecondTable = async () => (await fixture.JobAsync("extract", newer)).Should().Be(JobExitCodes.Success);

        (await fixture.JobAsync("extract", older)).Should().Be(JobExitCodes.Failure);

        fixture.Run(older).Should().Be((Failed, Changed), "both moves fall into one second, and still have two times");
        fixture.Run(newer).Should().Be((Completed, null));
        (await fixture.SummaryAsync())!.RunId.Should().Be(newer);
        (await fixture.RowsAsync()).Values.Sum(rows => rows.Count).Should().Be(5);
    }

    [Fact]
    public async Task Extract_ThatReachesItsRemovalAfterANewerOneStarted_RemovesOnlyWhatStoodBeforeItsMove()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        var first = fixture.Queue("extract");
        await fixture.JobAsync("extract", first);
        var older = fixture.Queue("extract");
        var newer = fixture.Queue("extract");
        fixture.Staging.AfterReport = async () => (await fixture.JobAsync("extract", newer)).Should().Be(JobExitCodes.Success);

        await fixture.JobAsync("extract", older);

        (await fixture.SummaryAsync())!.RunId.Should().Be(newer);
        (await fixture.RowsAsync()).Values.Sum(rows => rows.Count).Should().Be(5);
        fixture.Staging.Writes.Should().Contain($"remove x{first:N}_set_001");
        fixture.Staging.Writes.Should().NotContain(write => write.StartsWith("remove") && write.Contains(newer.ToString("N")));
    }

    [Fact]
    public async Task Extract_ReplacesTheRowsOfAnEarlierOne_AndTouchesNothingElse()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        await fixture.JobAsync("extract", fixture.Queue("extract"));
        var kept = new[] { new Dictionary<string, object?> { ["id"] = 1 } };
        await fixture.Staging.Inner.WriteRowsAsync(StageFixture.BatchId, StagingArea.Mapped, "sprk_matter", 0, kept.ToAsyncEnumerable());
        await fixture.Staging.Inner.WriteRowsAsync(StageFixture.BatchId, StagingArea.Raw, "other", 0, kept.ToAsyncEnumerable());
        var report = await fixture.Staging.Inner.PutValidationReportAsync(StageFixture.BatchId, BinaryData.FromString("{}"));
        fixture.Files.Remove("CLIENTS.csv");
        var second = fixture.Queue("extract");

        (await fixture.JobAsync("extract", second)).Should().Be(JobExitCodes.Success);

        (await fixture.RawTablesAsync()).Should().Equal("other", $"x{second:N}_set_001");
        (await fixture.SummaryAsync())!.Sets.Should().ContainSingle();
        (await fixture.Staging.Inner.ListTablesAsync(StageFixture.BatchId, StagingArea.Mapped)).Should().Equal("sprk_matter");
        fixture.Staging.Inner.Stored(StagingPaths.ValidationReport(StageFixture.BatchId, report)).Should().NotBeNull();
    }

    [Fact]
    public async Task Reader_WhenStagingHoldsAnotherNumberOfRowsThanTheSummary_Refuses()
    {
        using var fixture = await StageFixture.WithSourceAsync();
        await fixture.JobAsync("extract", fixture.Queue("extract"));
        var summary = (await fixture.SummaryAsync())!;
        var set = summary.Sets[0] with { Rows = summary.Sets[0].Rows + 1 };

        var rows = async () => await fixture.Reader.ReadRowsAsync(StageFixture.BatchId, summary, set, CancellationToken.None).ToListAsync();
        var errors = async () => await fixture.Reader.ReadErrorsAsync(
            StageFixture.BatchId, summary with { Sets = [set with { Errors = 5 }] }, CancellationToken.None).ToListAsync();

        (await rows.Should().ThrowAsync<Sprk.Onboarding.Job.Stages.StageRefusedException>()).Which.Code.Should().Be("ONBOARDING_STAGED_ROWS_DIFFER");
        (await errors.Should().ThrowAsync<Sprk.Onboarding.Job.Stages.StageRefusedException>()).Which.Code.Should().Be("ONBOARDING_STAGED_ROWS_DIFFER");
    }
}
