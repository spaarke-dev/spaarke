using System.Text.Json;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Staging;
using Sprk.Onboarding.Job.Tests.Mapping.CodeLists;
using Sprk.Onboarding.Job.Tests.Mapping.Users;
using Sprk.Onboarding.Job.Tests.Sources;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Stages;

/// <summary>
/// The map stage (task 034, <c>notes/034-validation-design.md</c> sections 2.2 to 2.7 and 4), run as the job runs it over the rows of a real
/// extract. The run row is the only row it may write; mapped rows without the summary of their run count for nothing.
/// </summary>
public class MapStageTests
{
    private const int Queued = 0;
    private const int Running = 1;
    private const int Completed = 2;
    private const int Failed = 3;
    private const string Clients = "sprk_organization";
    private const string People = "contact";
    private const string Matters = "sprk_matter";

    private const string Definition = """
        mapping:
          name: Sample practice
          source: { system: legacy-ipms, format: csv }
          entities:
            trademarks:
              table: sprk_matter
              source: CASES
              order: 2
              filter:
                KIND: { in: [TM] }
              fields:
                sprk_sourceid: { fn: source_key, args: [CASE_ID] }
            patents:
              table: sprk_matter
              source: CASES
              order: 1
              filter:
                KIND: { in: [PAT] }
                TITLE: { notIn: [Skunk-Title] }
              fields:
                sprk_sourceid: { fn: source_key, args: [CASE_ID] }
                sprk_mattername: { fn: trim, args: [TITLE] }
                sprk_openeddate: { fn: parse_date, args: [OPENED, { const: yyyy-MM-dd }, { const: UTC }] }
                statuscode: { fn: code_list, args: [STATE, { const: status }] }
                sprk_assignedparalegal1: { fn: user_ref, args: [LAWYER] }
            people:
              table: contact
              source: PEOPLE
              fields:
                sprk_sourceid: { fn: source_key, args: [PERSON_ID] }
                lastname: { fn: trim, args: [LAST_NAME] }
            clients:
              table: sprk_organization
              source: CLIENTS
              fields:
                sprk_sourceid: { fn: source_key, args: [CLIENT_ID] }
          relationships:
            patents:
              sprk_assignedlawfirm1: { parent: clients, fn: parent_key, args: [CLIENT] }
          codeLists:
            status:
              target: { kind: choice, table: sprk_matter, column: statuscode }
              values: { OPEN: 1, SHUT: 2 }
              unmapped: reject
          users:
            departedPolicy: { kind: contact }
            map:
              Yak-User: { kind: systemuser, upn: yak@example.test }
              Vole-User: { kind: contact, sourceKey: P-1 }
            creators:
              patents: OPENED_BY
        """;

    /// <summary>The second row cannot be read: it counts in the row numbers only.</summary>
    private const string Cases = """
        CASE_ID,KIND,TITLE,OPENED,LAWYER,OPENED_BY,CLIENT,STATE
        1,TM,Zebra-Title,2020-01-02,Yak-User,Yak-User,10,OPEN
        7,PAT
        2, PAT ,Walrus-Title,Gnu-Date,Yak-User,Vole-User,10,Newt-Code
        3,PAT,,2020-01-03,Ibis-User,,11,SHUT
        4,PAT,Lynx-Title,,Vole-User,Yak-User,,
        5,PAT,Skunk-Title,2020-01-04,Yak-User,Yak-User,10,OPEN
        6,DES,Otter-Title,2020-01-05,Yak-User,Yak-User,10,OPEN
        """;

    /// <summary>Synthetic values and names of the source and the map; none may stand in a log line.</summary>
    private static readonly string[] Planted =
        ["Zebra", "Walrus", "Gnu", "Newt", "Ibis", "Lynx", "Skunk", "Otter", "Yak", "Vole", "example.test", "CASES", "CASE_ID", "OPENED_BY", "99123"];

    private static readonly Guid YakContact = Guid.Parse("03400000-0000-4000-8000-0000000000c1");
    private static readonly Guid YakUser = Guid.Parse("03400000-0000-4000-8000-0000000000c2");

    /// <summary>A batch whose extract has run, and the routes and tables the map stage asks.</summary>
    private sealed class Sample : IDisposable
    {
        public StageFixture Job { get; } = new();

        public PersonAnswersRoute People { get; } = new() { BatchStatus = OwnerAnswersContract.StagedStatus };

        public Guid ExtractRun { get; private set; }

        public static async Task<Sample> ExtractedAsync(string definition = Definition, string cases = Cases)
        {
            var sample = new Sample();
            sample.People.Resolved("yak@example.test", YakContact, YakUser);
            sample.Job.Tables.Reference = new ReadOnlyDataverse();
            sample.Job.Tables.Reference.Column(Matters, "statuscode", 1, 2);
            sample.Job.Settings["Onboarding:Bff:BaseUrl"] = "https://bff.example.test";
            sample.Job.Settings["Onboarding:Bff:Scope"] = "api://sample/.default";
            sample.Job.Files.Add("CASES.csv", cases).Add("CLIENTS.csv", "CLIENT_ID\n10\n11\n").Add("PEOPLE.csv", "PERSON_ID,LAST_NAME\n");
            await sample.Job.SaveDefinitionAsync(definition);
            await sample.ExtractAsync();
            return sample;
        }

        public async Task ExtractAsync()
        {
            ExtractRun = Job.Queue("extract");
            (await Job.JobAsync("extract", ExtractRun)).Should().Be(JobExitCodes.Success);
            Job.Staging.Writes.Clear();
        }

        /// <summary>Runs the map stage; it may write its own run row and no other row.</summary>
        public async Task<(Guid Run, string? Code)> MapAsync()
        {
            var run = Job.Queue("map");
            var batch = Job.Tables[OnboardingTables.Batches, StageFixture.BatchId].RowVersion;
            Job.Tables.Updates.Clear();
            Job.Tables.Writable.Remove(OnboardingTables.Batches);

            var exit = await Job.JobAsync("map", run, services => services
                .AddSingleton<IHttpClientFactory>(People)
                .AddSingleton<TokenCredential>(new FakeCredential()));

            Job.Tables.Writable.Add(OnboardingTables.Batches);
            var (status, code) = Job.Run(run);
            (exit, status).Should().Be(code is null ? (JobExitCodes.Success, Completed) : (JobExitCodes.Failure, Failed));
            Job.Tables.Updates.Should().NotBeEmpty().And.OnlyContain(update => update.Table == OnboardingTables.Runs && update.Id == run);
            Job.Tables[OnboardingTables.Batches, StageFixture.BatchId].RowVersion.Should().Be(batch);
            Job.Tables.Reference!.Writes.Should().BeEmpty();
            Job.Logs.Lines.Should().NotContain(line => Planted.Any(text => line.Contains(text, StringComparison.OrdinalIgnoreCase)));
            return (run, code);
        }

        public Task<MappingSummary?> SummaryAsync() => new MappingSummaryReader(Job.Staging.Inner).ReadAsync(StageFixture.BatchId, CancellationToken.None);

        /// <summary>The staged rows of a target table, part by part as the summary counts them.</summary>
        public async Task<List<List<IReadOnlyDictionary<string, object?>>>> PartsAsync(Guid run, string table, int parts)
        {
            var found = new List<List<IReadOnlyDictionary<string, object?>>>();
            for (var part = 0; part < parts; part++)
            {
                found.Add(await Job.Staging.Inner.ReadRowsAsync(StageFixture.BatchId, StagingArea.Mapped, $"m{run:N}_{table}", part).ToListAsync());
            }

            return found;
        }

        /// <summary>The run refuses and leaves staging as it was.</summary>
        public async Task RefusesAsync(string code)
        {
            (await MapAsync()).Code.Should().Be(code);
            Job.Staging.Writes.Should().BeEmpty();
            People.Calls.Should().BeEmpty();
        }

        public void Dispose()
        {
            People.Dispose();
            Job.Dispose();
        }
    }

    // ---- a complete run ----

    [Fact]
    public async Task Map_ACompleteRun_StagesEachTableInLoadOrder_AndTheSummaryLast()
    {
        using var sample = await Sample.ExtractedAsync();

        var (run, code) = await sample.MapAsync();

        code.Should().BeNull();
        sample.Job.Staging.Writes.Should().Equal(
            $"rows Mapped m{run:N}_{Clients} 0", $"rows Mapped m{run:N}_{Matters} 0",
            $"rows Mapped m{run:N}_code_list_values 0", $"rows Mapped m{run:N}_user_ref_values 0", "report MappingSummary");
        var summary = (await sample.SummaryAsync())!;
        summary.IsFinished.Should().BeTrue();
        (summary.MapRunId, summary.ExtractRunId, summary.MappingVersion).Should().Be((run, sample.ExtractRun, 1));
        summary.MappingHash.Should().MatchRegex("^[0-9a-fA-F]{64}$");
        summary.Tables!.Select(table => (table.Table, table.Parts, table.Rows)).Should().BeEquivalentTo(
            [(Clients, 1, 2L), (People, 0, 0L), (Matters, 1, 4L)]);
        summary.Tables![^1].Table.Should().Be(Matters, "its parents load first");
        summary.Tables[^1].Entities.Should().Equal(
            new MappedEntityCounts("patents", "set_001", 6, 3, 3, 2), new MappedEntityCounts("trademarks", "set_001", 6, 5, 1, 0));
        summary.Tables.Single(table => table.Table == People).Entities.Should().Equal(new MappedEntityCounts("people", "set_003", 0, 0, 0, 0));
    }

    [Fact]
    public async Task Map_ARow_HoldsItsColumns_ItsOrigin_AndWhatThePeopleInItWere()
    {
        using var sample = await Sample.ExtractedAsync();

        var (run, _) = await sample.MapAsync();

        var rows = (await sample.PartsAsync(run, Matters, 1)).Single();
        var key = (await sample.PartsAsync(run, Clients, 1)).Single()[0]["sprk_sourceid"];
        rows[0].Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["$entity"] = "patents",
            ["$set"] = "set_001",
            ["$row"] = 3L,
            ["$creator"] = "Vole-User",
            ["$creatorid"] = null, // a contact is no acting user
            ["sprk_sourceid"] = rows[0]["sprk_sourceid"],
            ["sprk_mattername"] = "Walrus-Title",
            ["$error.sprk_openeddate"] = rows[0]["$error.sprk_openeddate"],
            ["$error.statuscode"] = "code-unmapped",
            ["$user.sprk_assignedparalegal1"] = "Yak-User",
            ["$userkind.sprk_assignedparalegal1"] = "contact",
            ["sprk_assignedparalegal1"] = YakContact.ToString("D"),
            ["sprk_assignedlawfirm1"] = key,
        });
        rows[0]["$error.sprk_openeddate"].Should().BeOfType<string>().Which.Should().NotContain("Gnu");

        rows[1].Should().Contain("$user.sprk_assignedparalegal1", "Ibis-User").And.Contain("$error.sprk_assignedparalegal1", "user-unmapped")
            .And.NotContainKeys("sprk_assignedparalegal1", "$userkind.sprk_assignedparalegal1");
        rows[1].Should().Contain("statuscode", 2L).And.Contain("sprk_mattername", null).And.Contain("$creatorid", null);

        rows[2].Should().Contain("$creatorid", YakUser.ToString("D")).And.Contain("$userkind.sprk_assignedparalegal1", "parent");
        rows[2]["sprk_assignedparalegal1"].Should().BeOfType<string>();
        rows[2].Should().Contain("sprk_openeddate", null).And.Contain("statuscode", null).And.Contain("sprk_assignedlawfirm1", null);

        rows[3].Keys.Should().BeEquivalentTo("$entity", "$set", "$row", "sprk_sourceid");
    }

    [Fact]
    public async Task Map_SeveralEntitiesInOneTable_FollowEachOtherInThePlansOrder()
    {
        using var sample = await Sample.ExtractedAsync();

        var (run, _) = await sample.MapAsync();

        (await sample.PartsAsync(run, Matters, 1)).Single().Select(row => (row["$entity"], row["$row"])).Should().Equal(
            ("patents", 3L), ("patents", 4L), ("patents", 5L), ("trademarks", 1L));
    }

    [Theory]
    [InlineData(1, 4)]
    [InlineData(2, 2)] // the last part is full: no empty one follows
    [InlineData(3, 2)]
    [InlineData(5, 1)]
    public async Task Map_WritesPartsOfAtMostTheConfiguredRows_WithoutAnEmptyOne(int rowsPerPart, int parts)
    {
        using var sample = await Sample.ExtractedAsync();
        sample.Job.Settings["Onboarding:ExtractRowsPerPart"] = rowsPerPart.ToString();

        var (run, _) = await sample.MapAsync();

        (await sample.SummaryAsync())!.Tables!.Single(table => table.Table == Matters).Parts.Should().Be(parts);
        sample.Job.Staging.Writes.Where(write => write.Contains(Matters)).Should().Equal(
            Enumerable.Range(0, parts).Select(part => $"rows Mapped m{run:N}_{Matters} {part}"));
        var staged = await sample.PartsAsync(run, Matters, parts);
        staged.Should().OnlyContain(part => part.Count > 0 && part.Count <= rowsPerPart);
        staged.Sum(part => part.Count).Should().Be(4);
    }

    [Fact]
    public async Task Map_TwoRunsOverTheSameRows_GiveEveryRowTheSamePosition_InTablesOfTheirOwn()
    {
        using var sample = await Sample.ExtractedAsync();
        sample.Job.Settings["Onboarding:ExtractRowsPerPart"] = "3";

        var (first, _) = await sample.MapAsync();
        var before = await sample.PartsAsync(first, Matters, 2);
        var (second, _) = await sample.MapAsync();

        second.Should().NotBe(first);
        (await sample.PartsAsync(second, Matters, 2)).Should().BeEquivalentTo(before, options => options.WithStrictOrdering());
        (await sample.PartsAsync(first, Matters, 2)).Should().BeEquivalentTo(before, options => options.WithStrictOrdering());
        (await sample.SummaryAsync())!.MapRunId.Should().Be(second);
    }

    [Fact]
    public async Task Map_WithoutAnUnmappedCodeOrUser_StillWritesTheCounts()
    {
        using var sample = await Sample.ExtractedAsync(cases: "CASE_ID,KIND,TITLE,OPENED,LAWYER,OPENED_BY,CLIENT,STATE\n1,PAT,Zebra-Title,2020-01-02,Yak-User,Yak-User,10,OPEN\n");

        var (run, code) = await sample.MapAsync();

        code.Should().BeNull();
        sample.Job.Staging.Writes.Should().Contain([$"rows Mapped m{run:N}_code_list_values 0", $"rows Mapped m{run:N}_user_ref_values 0"]);
        (await sample.SummaryAsync())!.Tables!.SelectMany(table => table.Entities).Should().OnlyContain(entity => entity.WithFieldError == 0);
    }

    [Fact]
    public async Task Map_TakesTheNewestMappingVersion()
    {
        using var sample = await Sample.ExtractedAsync();
        await sample.Job.SaveDefinitionAsync(Definition.Replace("KIND: { in: [TM] }", "KIND: { in: [TM, DES] }"));

        var (_, code) = await sample.MapAsync();

        code.Should().BeNull();
        var summary = (await sample.SummaryAsync())!;
        summary.MappingVersion.Should().Be(2);
        summary.Tables![^1].Rows.Should().Be(5);
    }

    // ---- refusals: nothing is written ----

    [Theory]
    [InlineData(ImportBatchStatus.Draft)]
    [InlineData(ImportBatchStatus.Validated)]
    [InlineData(ImportBatchStatus.Approved)]
    [InlineData(ImportBatchStatus.Loading)]
    public async Task Map_OfABatchThatIsNotStaged_IsRefused(ImportBatchStatus status)
    {
        using var sample = await Sample.ExtractedAsync();
        sample.Job.SetStatus(status);

        await sample.RefusesAsync("ONBOARDING_BATCH_WRONG_STATE");

        sample.Job.Status.Should().Be(status);
    }

    [Theory]
    [InlineData(Queued)]
    [InlineData(Running)]
    [InlineData(Failed)]
    public async Task Map_WhenTheLastExtractIsNotFinished_IsRefused(int status)
    {
        using var sample = await Sample.ExtractedAsync();
        sample.Job.Tables.Change(OnboardingTables.Runs, sample.Job.Queue("extract"), ("sprk_status", new OptionSetValue(status)));

        await sample.RefusesAsync("ONBOARDING_EXTRACT_NOT_FINISHED");
    }

    [Fact]
    public async Task Map_OfAStagedBatchWithoutAnExtractRun_IsRefused()
    {
        using var sample = new Sample();
        sample.Job.Tables.Reference = new ReadOnlyDataverse();
        sample.Job.SetStatus(ImportBatchStatus.Staged);

        await sample.RefusesAsync("ONBOARDING_EXTRACT_NOT_FINISHED");
    }

    [Fact]
    public async Task Map_WhenTheSummaryIsNotTheLastExtracts_IsRefused()
    {
        using var sample = await Sample.ExtractedAsync();
        sample.Job.Tables.Change(OnboardingTables.Runs, sample.Job.Queue("extract"), ("sprk_status", new OptionSetValue(Completed)));

        await sample.RefusesAsync("ONBOARDING_EXTRACT_SUMMARY_MISSING");
    }

    [Fact]
    public async Task Map_WhenTheExtractRunsDoNotTellTheLastOne_IsRefused()
    {
        using var sample = await Sample.ExtractedAsync();
        sample.Job.Tables.Add(new Entity(OnboardingTables.Runs, Guid.NewGuid())
        {
            ["sprk_jobtype"] = new OptionSetValue(8),
            ["sprk_status"] = new OptionSetValue(Completed),
            ["sprk_importbatch"] = new EntityReference(OnboardingTables.Batches, StageFixture.BatchId),
            ["sprk_currentstage"] = "extract",
        });

        await sample.RefusesAsync("ONBOARDING_STAGE_RUNS_UNCLEAR");
    }

    [Theory]
    [InlineData("source: CLIENTS", "source: Clients")] // a set, by its exact name
    [InlineData("args: [CLIENT_ID]", "args: [CLIENT_NO]")] // a field
    [InlineData("KIND: { in: [TM] }", "SORT: { in: [TM] }")] // a filter
    [InlineData("args: [CLIENT] }", "args: [FIRM] }")] // a relationship
    [InlineData("patents: OPENED_BY", "patents: MADE_BY")] // the creator
    public async Task Map_WhenTheNewestMappingReadsWhatTheExtractDidNotTake_IsRefused(string text, string replacement)
    {
        using var sample = await Sample.ExtractedAsync();
        Definition.Split(text).Should().HaveCount(2);
        await sample.Job.SaveDefinitionAsync(Definition.Replace(text, replacement));

        await sample.RefusesAsync("ONBOARDING_EXTRACT_OUTDATED");
    }

    [Theory]
    [InlineData("another-customer")]
    [InlineData(null)]
    public async Task Map_WithoutAMappingOfTheBatchsCustomer_IsRefused(string? customer)
    {
        using var sample = await Sample.ExtractedAsync();
        sample.Job.Tables.Change(OnboardingTables.Batches, StageFixture.BatchId, ("sprk_customerid", customer));

        await sample.RefusesAsync("ONBOARDING_MAPPING_MISSING");
    }

    // ---- stops: a summary with the cause, and no tables ----

    [Fact]
    public async Task Map_WithACodeListError_StopsBeforeTheFirstRow_AndTheSummaryNamesIt()
    {
        using var sample = await Sample.ExtractedAsync(Definition.Replace("SHUT: 2", "SHUT: 99123"));

        var (run, code) = await sample.MapAsync();

        code.Should().Be("ONBOARDING_CODE_LISTS_INVALID");
        sample.Job.Staging.Writes.Should().Equal("report MappingSummary");
        sample.People.Calls.Should().BeEmpty();
        var summary = (await sample.SummaryAsync())!;
        (summary.IsFinished, summary.Tables, summary.MapRunId, summary.ExtractRunId).Should().Be((false, null, run, sample.ExtractRun));
        summary.Stop!.Code.Should().Be(code);
        summary.Stop.UserCauses.Should().BeEmpty();
        var error = summary.Stop.CodeLists.Should().ContainSingle().Subject;
        (error.List, error.Target).Should().Be(("status", "99123"));
        error.Reason.Should().NotBeEmpty().And.NotContain("99123");
    }

    [Fact]
    public async Task Map_WithUsersNotTold_StopsBeforeTheFirstRow_AndTheSummaryHoldsTheCauses()
    {
        using var sample = await Sample.ExtractedAsync();
        sample.People.Undecided("yak@example.test", "sample-cause");

        var (run, code) = await sample.MapAsync();

        code.Should().Be("ONBOARDING_USERS_UNDECIDED");
        sample.Job.Staging.Writes.Should().Equal($"rows Mapped m{run:N}_user_ref_values 0", "report MappingSummary");
        var summary = (await sample.SummaryAsync())!;
        (summary.IsFinished, summary.Tables, summary.MapRunId).Should().Be((false, null, run));
        summary.Stop!.Code.Should().Be(code);
        summary.Stop.CodeLists.Should().BeEmpty();
        summary.Stop.UserCauses.Values.Should().Equal(1L);
        JsonSerializer.Serialize(summary).Should().NotContain("Yak");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task ReadAsync_ASummaryWithBothOrNeitherOfTablesAndStop_IsNoSummary(bool tables, bool stop)
    {
        using var fixture = new StageFixture();
        var summary = new MappingSummary
        {
            MapRunId = Guid.NewGuid(),
            ExtractRunId = Guid.NewGuid(),
            MappingVersion = 1,
            MappingHash = "00",
            Tables = tables ? [] : null,
            Stop = stop ? new MappingStop("CODE", [], new Dictionary<string, long>()) : null,
        };
        await fixture.Staging.PutReportAsync(StageFixture.BatchId, StagingReportName.MappingSummary, MappingSummaryReader.Write(summary));

        var read = () => new MappingSummaryReader(fixture.Staging).ReadAsync(StageFixture.BatchId, CancellationToken.None);

        await read.Should().ThrowAsync<InvalidDataException>();
    }

    // ---- no summary of a run that did not reach its end ----

    [Fact]
    public async Task Map_WhenStagingHoldsAnotherNumberOfRows_WritesNoSummary()
    {
        using var sample = await Sample.ExtractedAsync();
        var row = new Dictionary<string, object?>((await sample.Job.Staging.Inner
            .ReadRowsAsync(StageFixture.BatchId, StagingArea.Raw, $"x{sample.ExtractRun:N}_set_002").ToListAsync())[0]);
        await sample.Job.Staging.Inner.WriteRowsAsync(
            StageFixture.BatchId, StagingArea.Raw, $"x{sample.ExtractRun:N}_set_002", 1, new[] { row }.ToAsyncEnumerable());

        (await sample.MapAsync()).Code.Should().Be("ONBOARDING_STAGED_ROWS_DIFFER");

        (await sample.SummaryAsync()).Should().BeNull();
    }

    [Fact]
    public async Task Map_ThatBreaksOff_LeavesTheSummaryOfTheRunBefore_AndNoneOfItsOwn()
    {
        using var sample = await Sample.ExtractedAsync();
        var (first, _) = await sample.MapAsync();
        sample.Job.Staging.OnSecondTable = () => throw new InvalidOperationException("Zebra-Title");

        var (second, code) = await sample.MapAsync();

        code.Should().Be("ONBOARDING_STAGE_FAILED");
        second.Should().NotBe(first);
        (await sample.SummaryAsync())!.MapRunId.Should().Be(first);
    }

    [Theory]
    [InlineData(Running)]
    [InlineData(Completed)]
    public async Task Map_WhenAnExtractStartsMeanwhile_WritesNoSummary(int status)
    {
        using var sample = await Sample.ExtractedAsync();
        StartAnExtractDuringTheRun(sample, status);

        (await sample.MapAsync()).Code.Should().Be("ONBOARDING_BATCH_CHANGED");

        sample.Job.Staging.Writes.Should().Contain(write => write.Contains(Matters)).And.NotContain("report MappingSummary");
        (await sample.SummaryAsync()).Should().BeNull();
    }

    [Fact]
    public async Task Map_ThatStops_WhenAnExtractStartedMeanwhile_WritesNoSummary()
    {
        using var sample = await Sample.ExtractedAsync();
        sample.People.Undecided("yak@example.test", "sample-cause");
        StartAnExtractDuringTheRun(sample, Running);

        (await sample.MapAsync()).Code.Should().Be("ONBOARDING_BATCH_CHANGED");

        (await sample.SummaryAsync()).Should().BeNull();
    }

    private static void StartAnExtractDuringTheRun(Sample sample, int status) =>
        sample.Job.Staging.OnSecondTable = () =>
        {
            sample.Job.Tables.Change(OnboardingTables.Runs, sample.Job.Queue("extract"), ("sprk_status", new OptionSetValue(status)));
            return Task.CompletedTask;
        };
}
