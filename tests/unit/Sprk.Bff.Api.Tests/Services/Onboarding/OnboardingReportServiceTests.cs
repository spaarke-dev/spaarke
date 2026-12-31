using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Tests.Finance.Files;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Onboarding;

/// <summary>
/// spaarke-data-onboarding-r1 task 042, slice 4: <see cref="OnboardingReportService"/> over the REAL batch store, stage runs and staged-file
/// reader. Dataverse, the caller's rights and the staging container are the doubles.
/// </summary>
public sealed class OnboardingReportServiceTests
{
    private static readonly Guid Batch = Guid.Parse("00420000-0000-4000-8000-0000000000b1");
    private static readonly Guid Person = Guid.Parse("00420000-0000-4000-8000-0000000000a1");
    private const string Container = "onboarding-staging";
    private const string FileName = "Quill people.csv";

    private sealed class World
    {
        private readonly Mock<IGenericEntityService> _entities = new(MockBehavior.Strict);

        public World(bool hasNote = true)
        {
            Extract = AddRun("extract", ImportBatchStageRuns.StatusFailed);
            Probe.Grant(StoredFileSchema.ImportBatchEntitySet, Batch, AccessRights.Read);
            if (hasNote) Store(Note());
            _entities.Setup(e => e.RetrieveAsync("sprk_importbatch", Batch, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => BatchRow);
            _entities.Setup(e => e.RetrieveAsync("sprk_processingjob", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, Guid id, string[] _, CancellationToken _) => Runs.Single(run => run.Id == id));
            _entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_processingjob"), It.IsAny<CancellationToken>()))
                .Returns(() => RunFault is { } fault ? Task.FromException<EntityCollection>(fault) : Task.FromResult(new EntityCollection(Runs.ToList())));
        }

        public Entity BatchRow { get; } = new("sprk_importbatch", Batch)
        {
            RowVersion = "7",
            ["sprk_batchstatus"] = new OptionSetValue((int)ImportBatchStatus.Staged),
            // The one who asks created and staged the batch: they may look.
            ["sprk_stagedby"] = new EntityReference("systemuser", Person),
            [ImportBatchStore.CreatedByPersonColumn] = new EntityReference("systemuser", Person),
        };
        public List<Entity> Runs { get; } = [];
        public Entity Extract { get; }
        public InMemoryBlobGateway Staging { get; } = new();
        public RecordingRightsProbe Probe { get; } = new();
        public bool IsConfigured { get; set; } = true;
        public bool IsExternal { get; set; }
        public Guid? ResolvedAs { get; set; } = Person;
        public Exception? RunFault { get; set; }
        public CapturingLogger Log { get; } = new();

        public Entity AddRun(string stage, int status)
        {
            var run = new Entity("sprk_processingjob", ImportBatchStageRuns.RunIdFor(Batch, stage, Runs.Count(r => Equals(r["sprk_currentstage"], stage)) + 1))
            {
                ["sprk_currentstage"] = stage,
                ["sprk_status"] = new OptionSetValue(status),
                ["sprk_jobtype"] = new OptionSetValue(ImportBatchStageRuns.JobType),
                ["sprk_importbatch"] = new EntityReference("sprk_importbatch", Batch),
            };
            Runs.Add(run);
            return run;
        }

        public ExtractRefusalNote Note() => new()
        {
            FormatVersion = 1,
            BatchId = Batch,
            RunId = Extract.Id,
            Code = "header-repeated",
            Files = [FileName],
            Sets = ["people"],
            Columns = [],
            ColumnPositions = [2, 5],
            Options = [],
            Cut = false,
        };

        public void Store(ExtractRefusalNote note) => Store(note.ToBytes());

        public void Store(byte[] content) => Staging.Seed(Container, $"{Batch:D}/reports/extract-refusal.json", content);

        public Task<(OnboardingReportOutcome Outcome, OnboardingExtractRefusal? Refusal)> ReadAsync() =>
            Service().ReadExtractRefusalAsync(Batch, Person, new ClaimsPrincipal(), "caller-token", CancellationToken.None);

        public Task<(OnboardingReportOutcome Outcome, OnboardingValidationReport? Report)> ReadReportAsync() =>
            Service().ReadValidationReportAsync(Batch, Person, new ClaimsPrincipal(), "caller-token", CancellationToken.None);

        private OnboardingReportService Service()
        {
            var callers = new Mock<ICallerSystemUserResolver>();
            callers.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>())).ReturnsAsync(() =>
                ResolvedAs is { } id ? CallerSystemUserResolution.Resolved(id.ToString()) : CallerSystemUserResolution.Unresolved("no-oid-claim"));
            var identities = new Mock<ISystemUserIdentityResolver>();
            identities.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => IsExternal);
            return new OnboardingReportService(
                    new ImportBatchStore(_entities.Object, new FakeTimeProvider(), NullLogger<ImportBatchStore>.Instance),
                    new ImportBatchStageRuns(_entities.Object, new FakeTimeProvider(), NullLogger<ImportBatchStageRuns>.Instance),
                    new OnboardingStagedReportReader(IsConfigured ? Staging : null, Container, 65_536, NullLogger.Instance),
                    Probe, callers.Object, identities.Object, Log);
        }
    }

    private sealed class CapturingLogger : ILogger<OnboardingReportService>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception) + exception);
    }

    private static readonly (OnboardingReportOutcome, OnboardingExtractRefusal?) None = (OnboardingReportOutcome.NoReport, null);

    [Fact]
    public async Task TheNoteOfTheLastExtract_IsShown_AlsoToWhoeverStagedTheBatch_AndNoNameIsLogged()
    {
        var world = new World();

        var (outcome, refusal) = await world.ReadAsync();

        outcome.Should().Be(OnboardingReportOutcome.Ok);
        refusal.Should().BeEquivalentTo(new OnboardingExtractRefusal(Batch, world.Extract.Id, "header-repeated", [FileName], ["people"], [], [2, 5], [], false));
        world.Log.Lines.Should().NotContain(line => line.Contains("Quill"));
    }

    [Theory]
    [InlineData("external")]
    [InlineData("not resolved")]
    [InlineData("somebody else")]
    [InlineData("no Read on the batch")]
    public async Task ACallerWhoMayNotSeeTheBatch_GetsNothing_AndStorageIsNotAsked(string caller)
    {
        var world = new World();
        switch (caller)
        {
            case "external": world.IsExternal = true; break;
            case "not resolved": world.ResolvedAs = null; break;
            case "somebody else": world.ResolvedAs = Guid.NewGuid(); break;
            default: world.Probe.Grant(StoredFileSchema.ImportBatchEntitySet, Batch, AccessRights.None); break;
        }

        (await world.ReadAsync()).Should().Be((OnboardingReportOutcome.NotFound, (OnboardingExtractRefusal?)null));

        world.Staging.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("completed")]
    [InlineData("open")]
    [InlineData("another stage is open")]
    [InlineData("unclear")]
    [InlineData("no extract")]
    public async Task WhileTheLastExtractIsNotAFailedOne_ThereIsNoneToShow(string runs)
    {
        var world = new World();
        switch (runs)
        {
            case "completed": world.AddRun("extract", ImportBatchStageRuns.StatusCompleted); break;
            case "open": world.AddRun("extract", ImportBatchStageRuns.StatusRunning); break;
            case "another stage is open": world.AddRun("profile", ImportBatchStageRuns.StatusQueued); break;
            case "unclear":
                world.Runs.AddRange(Enumerable.Range(0, ImportBatchStageRuns.MaxRunsPerStage + 1)
                    .Select(_ => new Entity("sprk_processingjob", Guid.NewGuid()) { ["sprk_currentstage"] = "extract", ["sprk_status"] = new OptionSetValue(3) }));
                break;
            default: world.Runs.Clear(); break;
        }

        (await world.ReadAsync()).Should().Be(None);

        world.Staging.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("another run")]
    [InlineData("another batch")]
    [InlineData("missing")]
    public async Task ANoteThatIsNotAboutThisExtract_IsNotShown(string note)
    {
        var world = new World(hasNote: note != "missing");
        switch (note)
        {
            case "another run": world.AddRun("extract", ImportBatchStageRuns.StatusFailed); break;
            case "another batch": world.Store(world.Note() with { BatchId = Guid.NewGuid() }); break;
        }

        (await world.ReadAsync()).Should().Be(None);
    }

    [Theory]
    [InlineData("not configured")]
    [InlineData("too large")]
    [InlineData("not whole")]
    [InlineData("a code that no source has")]
    [InlineData("runs not readable")]
    public async Task WhatCannotBeRead_IsNotSaidToBeMissing(string fault)
    {
        var world = new World();
        switch (fault)
        {
            case "not configured": world.IsConfigured = false; break;
            case "too large": world.Store([.. world.Note().ToBytes(), .. Encoding.UTF8.GetBytes(new string(' ', ExtractRefusalNote.MaxBytes))]); break;
            case "not whole": world.Store("{\"formatVersion\":1}"u8.ToArray()); break;
            case "a code that no source has":
                world.Store(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(world.Note().ToBytes()).Replace("header-repeated", "Quill")));
                break;
            default: world.RunFault = new TimeoutException("Quill"); break;
        }

        (await world.ReadAsync()).Should().Be((OnboardingReportOutcome.Unavailable, (OnboardingExtractRefusal?)null));

        world.Log.Lines.Should().NotContain(line => line.Contains("Quill"));
    }

    // ── The validation report ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The job's own report of a batch with a record in every list; <c>ValidateDedupeTests</c> of the job's tests holds the stage to it.</summary>
    private static readonly string JobsReport = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Services", "Onboarding", "Fixtures", "validation-report-with-records.json"));

    private const string Policy = """{"policy":"of the batch"}""";
    private static readonly string PolicyHash = ImportBatchStateMachine.PolicyHashOf(Policy);

    /// <summary>A batch whose last validation wrote the job's report: it blocks and the batch is Staged, or, changed so, does not and it is Validated.</summary>
    private static (World World, Entity Validation) Validated(bool blocks, Action<JsonObject>? change = null)
    {
        var world = new World(hasNote: false);
        world.Runs.Clear();
        var (extract, map) = (world.AddRun("extract", ImportBatchStageRuns.StatusCompleted), world.AddRun("map", ImportBatchStageRuns.StatusCompleted));
        var validation = world.AddRun("validate", blocks ? ImportBatchStageRuns.StatusFailed : ImportBatchStageRuns.StatusCompleted);
        var report = JsonNode.Parse(JobsReport)!.AsObject();
        (report["batchId"], report["extractRunId"], report["mapRunId"]) = (Batch.ToString("D"), extract.Id.ToString("D"), map.Id.ToString("D"));
        if (!blocks) (report["blocked"], report["triggerPolicyHash"]) = (false, PolicyHash);
        change?.Invoke(report);
        var content = Encoding.UTF8.GetBytes(report.ToJsonString());
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content));
        world.Staging.Seed(Container, $"{Batch:D}/reports/validation-{hash}.json", content);
        if (blocks)
        {
            (validation["sprk_errorcode"], validation["sprk_result"]) = ("ONBOARDING_VALIDATION_BLOCKED", $$"""{"blockedReport":"{{hash}}"}""");
        }
        else
        {
            world.BatchRow["sprk_batchstatus"] = new OptionSetValue((int)ImportBatchStatus.Validated);
            (world.BatchRow["sprk_reporthash"], world.BatchRow["sprk_mappingversion"], world.BatchRow["sprk_triggerpolicy"]) =
                (hash, JsonNode.Parse(JobsReport)!["mappingVersion"]!.GetValue<int>(), Policy); // the hash column stays empty until an approval
        }

        return (world, validation);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheReport_IsShownWithWhatAnApprovalNames_AndNothingOfASingleExistingRecord(bool blocks)
    {
        var (world, _) = Validated(blocks);

        var (outcome, shown) = await world.ReadReportAsync();

        outcome.Should().Be(OnboardingReportOutcome.Ok);
        (shown!.CanBeApproved, shown.TriggerPolicyHash).Should().Be(blocks ? ((bool?)false, null) : (null, PolicyHash));
        shown.MappingVersion.Should().Be(JsonNode.Parse(JobsReport)!["mappingVersion"]!.GetValue<int>());
        world.Staging.Calls.Should().Contain(call => call.Contains($"validation-{shown.ReportHash}.json"));
        shown.LeftOut.Should().NotBeEmpty();

        // The records of the job's report end in ec1 to ec6.
        JobsReport.Should().Contain("000000000ec2").And.Contain("000000000ec3").And.Contain("secureOrNotDecided");
        var text = System.Text.Json.JsonSerializer.Serialize(shown);
        text.Should().NotContain("000000000ec").And.NotContain("recordId\":").And.NotContain("secureOrNotDecided").And.NotContain("\"action\":\"refused\"");

        MembersBelow(shown.Report["sections"]!["dedupe"]!).Should().NotContain(["recordId", "state"]);
        MembersBelow(JsonNode.Parse(JobsReport)!["sections"]!["dedupe"]!).Should().Contain(["recordId", "state"]);

        var (dedupe, before) = (shown.Report["sections"]!["dedupe"]!, JsonNode.Parse(JobsReport)!["sections"]!["dedupe"]!);
        shown.MatchedNotShown.Should().Be(1);
        dedupe["matched"]!["total"]!.GetValue<int>().Should().Be(before["matched"]!["total"]!.GetValue<int>());
        dedupe["matched"]!["entries"]!.AsArray().Select(entry => entry!["row"]!.GetValue<int>()).Should().Equal(4, 7); // row 5 has the inactive one
        dedupe["droppedWithRecord"]!["entries"]!.AsArray().Should().ContainSingle().Which!.AsObject().Select(member => member.Key).Should().Equal("part", "row", "table");
        dedupe["toConfirm"]!["entries"]!.AsArray().Where(entry => entry!["cannotBeConfirmed"] is not null).Should().NotBeEmpty()
            .And.OnlyContain(entry => entry!["cannotBeConfirmed"]!.GetValueKind() == System.Text.Json.JsonValueKind.True);
        dedupe["unconfirmed"]!.ToJsonString().Should().Be(before["unconfirmed"]!.ToJsonString());

        // Everything outside that section stands as the job wrote it.
        foreach (var section in shown.Report["sections"]!.AsObject().Where(section => section.Key != "dedupe"))
        {
            section.Value!.ToJsonString().Should().Be(JsonNode.Parse(JobsReport)!["sections"]![section.Key]!.ToJsonString());
        }
    }

    private static IEnumerable<string> MembersBelow(JsonNode node) => node switch
    {
        JsonObject members => members.SelectMany(member => member.Value is null ? [member.Key] : MembersBelow(member.Value).Prepend(member.Key)),
        JsonArray items => items.Where(item => item is not null).SelectMany(item => MembersBelow(item!)),
        _ => [],
    };

    [Theory]
    [InlineData(ImportBatchStatus.Approved)]
    [InlineData(ImportBatchStatus.Loading)]
    [InlineData(ImportBatchStatus.Loaded)]
    [InlineData(ImportBatchStatus.Released)]
    public async Task ABatchAfterItsApproval_StillShowsItsReport(ImportBatchStatus status)
    {
        var (world, _) = Validated(blocks: false);
        (world.BatchRow["sprk_batchstatus"], world.BatchRow["sprk_triggerpolicyhash"]) = (new OptionSetValue((int)status), PolicyHash);

        (await world.ReadReportAsync()).Outcome.Should().Be(OnboardingReportOutcome.Ok);
    }

    [Fact]
    public async Task ACallerWhoMayNotSeeTheBatch_GetsNoReport_AndStorageIsNotAsked()
    {
        var (world, _) = Validated(blocks: true);
        world.IsExternal = true;

        (await world.ReadReportAsync()).Outcome.Should().Be(OnboardingReportOutcome.NotFound);

        world.IsExternal = false;
        world.Probe.Grant(StoredFileSchema.ImportBatchEntitySet, Batch, AccessRights.None);
        (await world.ReadReportAsync()).Outcome.Should().Be(OnboardingReportOutcome.NotFound);
        world.Staging.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ImportBatchStatus.Draft)]
    [InlineData(ImportBatchStatus.Failed)]
    [InlineData(ImportBatchStatus.RolledBack)]
    public async Task ABatchOfAnotherStatus_HasNoReportToShow(ImportBatchStatus status)
    {
        var (world, _) = Validated(blocks: false);
        world.BatchRow["sprk_batchstatus"] = new OptionSetValue((int)status);

        (await world.ReadReportAsync()).Outcome.Should().Be(OnboardingReportOutcome.NoReport);
    }

    [Fact]
    public async Task AStagedBatch_NeverShowsTheReportThatItsRowStillNames()
    {
        var (world, validation) = Validated(blocks: false);
        world.BatchRow["sprk_batchstatus"] = new OptionSetValue((int)ImportBatchStatus.Staged);
        (await world.ReadReportAsync()).Outcome.Should().Be(OnboardingReportOutcome.NoReport);

        (validation["sprk_status"], validation["sprk_errorcode"]) = (new OptionSetValue(ImportBatchStageRuns.StatusFailed), "ONBOARDING_VALIDATION_BLOCKED");
        (await world.ReadReportAsync()).Outcome.Should().Be(OnboardingReportOutcome.NoReport, "the blocked run noted none");
        world.Staging.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true, "open", OnboardingReportOutcome.RunOpen)]
    [InlineData(false, "open", OnboardingReportOutcome.RunOpen)]
    [InlineData(true, "extract failed", OnboardingReportOutcome.LastRunFailed)]
    [InlineData(false, "extract failed", OnboardingReportOutcome.LastRunFailed)]
    [InlineData(false, "validate failed", OnboardingReportOutcome.LastRunFailed)]
    [InlineData(true, "validate failed", OnboardingReportOutcome.NoReport)]
    [InlineData(true, "map again", OnboardingReportOutcome.Changed)]
    [InlineData(false, "map again", OnboardingReportOutcome.Changed)]
    [InlineData(true, "extract again", OnboardingReportOutcome.Changed)]
    [InlineData(true, "fault", OnboardingReportOutcome.Unavailable)]
    [InlineData(false, "not configured", OnboardingReportOutcome.Unavailable)]
    public async Task ARunAfterTheReport_OrAFault_HidesIt(bool blocks, string then, OnboardingReportOutcome expected)
    {
        var (world, _) = Validated(blocks);
        switch (then)
        {
            case "open": world.AddRun("profile", ImportBatchStageRuns.StatusRunning); break;
            case "extract failed": world.AddRun("extract", ImportBatchStageRuns.StatusFailed); break;
            case "validate failed": world.AddRun("validate", ImportBatchStageRuns.StatusFailed)["sprk_errorcode"] = "ONBOARDING_REPORT_TOO_LARGE"; break;
            case "map again": world.AddRun("map", ImportBatchStageRuns.StatusCompleted); break;
            case "extract again": world.AddRun("extract", ImportBatchStageRuns.StatusCompleted); break;
            case "fault": world.RunFault = new TimeoutException("Quill"); break;
            default: world.IsConfigured = false; break;
        }

        (await world.ReadReportAsync()).Should().Be((expected, (OnboardingValidationReport?)null));
        world.Log.Lines.Should().NotContain(line => line.Contains("Quill"));
    }

    [Theory]
    [InlineData(true, "batchId")]
    [InlineData(true, "blocked")]
    [InlineData(true, "triggerPolicyHash")]
    [InlineData(false, "blocked")]
    [InlineData(false, "triggerPolicyHash")]
    [InlineData(false, "mappingVersion")]
    public async Task AReportThatStatesSomethingElseThanTheBatch_IsNotShown(bool blocks, string member)
    {
        var (world, _) = Validated(blocks, report => report[member] = member switch
        {
            "batchId" => Guid.NewGuid().ToString("D"),
            "blocked" => !blocks,
            "mappingVersion" => 99,
            _ => new string('d', 64),
        });

        (await world.ReadReportAsync()).Should().Be((OnboardingReportOutcome.Changed, (OnboardingValidationReport?)null));
    }

    [Theory]
    [InlineData("matched")]
    [InlineData("droppedWithRecord")]
    public async Task AReportWhoseSectionHasAnotherForm_IsNotShownAtAll(string list)
    {
        var (world, _) = Validated(blocks: true, report => report["sections"]!["dedupe"]![list] = new JsonArray());

        (await world.ReadReportAsync()).Should().Be((OnboardingReportOutcome.Unavailable, (OnboardingValidationReport?)null));
    }

    [Fact]
    public async Task AReportWithoutTheSection_IsShown()
    {
        var (world, _) = Validated(blocks: true, report => report["sections"]!.AsObject().Remove("dedupe"));

        (await world.ReadReportAsync()).Outcome.Should().Be(OnboardingReportOutcome.Ok);
    }
}
