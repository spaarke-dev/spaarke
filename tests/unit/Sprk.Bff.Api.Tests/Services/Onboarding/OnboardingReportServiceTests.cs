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
using Spaarke.Dataverse.Invariants;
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
    private static readonly string JobsReport = ReportOf("with-records");

    /// <summary>The job's own reports; <c>ValidateShownReportTests</c> of the job's tests holds the stage to the other three.</summary>
    private static string ReportOf(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Services", "Onboarding", "Fixtures", $"validation-report-{name}.json"));

    private const string Policy = """{"policy":"of the batch"}""";
    private static readonly string PolicyHash = ImportBatchStateMachine.PolicyHashOf(Policy);

    /// <summary>A batch whose last validation wrote the job's report: it blocks and the batch is Staged, or, changed so, does not and it is Validated.</summary>
    private static (World World, Entity Validation) Validated(bool blocks, Action<JsonObject>? change = null, string? jobs = null, bool isMapStopped = false)
    {
        var world = new World(hasNote: false);
        world.Runs.Clear();
        var (extract, map) = (world.AddRun("extract", ImportBatchStageRuns.StatusCompleted), world.AddRun("map", isMapStopped ? ImportBatchStageRuns.StatusFailed : ImportBatchStageRuns.StatusCompleted));
        var validation = world.AddRun("validate", blocks ? ImportBatchStageRuns.StatusFailed : ImportBatchStageRuns.StatusCompleted);
        var report = JsonNode.Parse(jobs ?? JobsReport)!.AsObject();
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

        // The sections that say nothing of a record, a person or the environment's set-up stand as the job wrote them.
        foreach (var section in shown.Report["sections"]!.AsObject().Where(section => section.Key is not ("dedupe" or "environment.role" or "environment.automations")))
        {
            section.Value!.ToJsonString().Should().Be(JsonNode.Parse(JobsReport)!["sections"]![section.Key]!.ToJsonString());
        }

        shown.Report["profile"]!["generic"]!["sets"]!.AsArray().Should().NotBeEmpty();
        shown.Report["profile"]!["generic"]!["sets"]!.AsArray().SelectMany(set => set!["columns"]!.AsArray())
            .Should().NotBeEmpty().And.OnlyContain(column => string.Join(',', column!.AsObject().Select(member => member.Key)) == "name,nulls,nullRate,moreValues");
        text.Should().NotContain("Zebra-Title").And.NotContain("Ibis-Name");
    }

    /// <summary>Every code of the contract that is about a person and not among the reasons that are shown.</summary>
    private static readonly string[] PersonCodes = [.. typeof(PersonAnswersContract).GetFields().Where(field => field.IsLiteral && field.FieldType == typeof(string))
        .Select(field => (string)field.GetRawConstantValue()!).Where(code => code.Contains('-') && !code.Contains(' '))
        .Except([PersonAnswersContract.CauseReadFailed, PersonAnswersContract.CauseReadUnproven])];

    private static async Task<(OnboardingValidationReport Shown, JsonNode Sections, string Text)> ShownAsync(
        string name, Action<JsonObject>? change = null, bool isMapStopped = false)
    {
        var (world, _) = Validated(blocks: true, change, ReportOf(name), isMapStopped);
        var (outcome, shown) = await world.ReadReportAsync();
        outcome.Should().Be(OnboardingReportOutcome.Ok);
        return (shown!, shown!.Report["sections"]!, System.Text.Json.JsonSerializer.Serialize(shown));
    }

    [Fact]
    public async Task TheUsersThatCannotBeUsed_StandInOneGroup_AndNoReasonOfTheirsIsAnywhereInTheAnswer()
    {
        PersonCodes.Should().Contain([PersonAnswersContract.UserDisabled, PersonAnswersContract.ContactLinked, PersonAnswersContract.CauseRecordIncomplete]).And.HaveCountGreaterThan(8);
        var (shown, sections, text) = await ShownAsync("with-people");

        var users = sections["unresolvedUsers"]!;
        users.AsObject().Select(member => member.Key).Should().BeEquivalentTo(["guests", "user-unmapped", "lookAtUserAndContact"]);
        users["guests"]!["entries"]!.ToJsonString().Should().Be("""["Owl-User"]""");
        users["user-unmapped"]!["entries"]!.ToJsonString().Should().Be("""[{"count":1,"user":"Nobody-User"}]""");
        users["lookAtUserAndContact"]!["entries"]!.ToJsonString().Should().Be(
            """[{"user":"Gnu-User","count":1},{"user":"Newt-User","count":1},{"user":"Vole-User","count":1}]""");
        (users["lookAtUserAndContact"]!["total"]!.GetValue<long>(), sections["owners"]!["tables"]!["sprk_matter"]!["noActingUser"]!.ToJsonString()).Should().Be(
            (3, """{"creator-blank":1,"user-unmapped":1,"lookAtUserAndContact":1}"""));
        sections["people"]!["tables"]!["sprk_matter"]!["columns"]!["sprk_assignedattorney1"]!["refused"]!.ToJsonString().Should().Be("""{"lookAtUserAndContact":2}""");
        var findings = sections["schema"]!["tables"]!["sprk_matter"]!["findings"]!;
        findings["entries"]!.AsArray().Select(entry => $"{entry!["code"]} {entry["count"]} {entry["field"]}").Should().BeEquivalentTo(
            ["user-unmapped 1 sprk_assignedattorney2", "code-unmapped 1 statuscode", "lookAtUserAndContact 3 sprk_assignedattorney2"]);
        findings["total"]!.GetValue<long>().Should().Be(3);

        PersonCodes.Where(code => ReportOf("with-people").Contains($"\"{code}\"")).Should().HaveCountGreaterThan(3, "the job's report has them");
        PersonCodes.Where(code => text.Contains(code)).Should().BeEmpty();
        shown.LeftOut.Should().Contain(part => part.StartsWith("sections.unresolvedUsers:")).And.Contain(part => part.StartsWith("sections: under findings"));
    }

    [Fact]
    public async Task ReasonsOfUsersBeyondTheList_AndNewOnes_AreFoldedToo()
    {
        var (_, sections, text) = await ShownAsync("with-people", report =>
        {
            var users = report["sections"]!["unresolvedUsers"]!.AsObject();
            users["sample-new-cause"] = JsonNode.Parse("""{"total":250,"entries":[{"user":"Emu-User","count":2,"shortened":true,"extra":"Quill"}]}""");
            users["leftOut"] = JsonNode.Parse("""{"user-disabled":5,"user-unmapped":4,"sample-new-cause":6}""");
            report["sections"]!["people"]!["causes"] = JsonNode.Parse("""{"record-incomplete":2,"read-failed":1,"tied-by-key":3,"sample-new-cause":1}""");
        });

        sections["unresolvedUsers"]!["leftOut"]!.ToJsonString().Should().Be("""{"user-unmapped":4,"lookAtUserAndContact":11}""");
        sections["unresolvedUsers"]!["lookAtUserAndContact"]!["total"]!.GetValue<long>().Should().Be(253);
        sections["unresolvedUsers"]!["lookAtUserAndContact"]!["entries"]!.AsArray()[0]!.ToJsonString().Should().Be("""{"user":"Emu-User","count":2,"shortened":true}""");
        sections["people"]!["causes"]!.ToJsonString().Should().Be("""{"read-failed":1,"tied-by-key":3,"lookAtUserAndContact":3}""");
        text.Should().NotContain("sample-new-cause").And.NotContain("record-incomplete").And.NotContain("Quill");
    }

    [Fact]
    public async Task EveryUserOfTheGroup_IsNamed_WhenTheListsOfItsReasonsAreLongTogether()
    {
        var (_, sections, _) = await ShownAsync("with-people", report =>
        {
            var users = report["sections"]!["unresolvedUsers"]!.AsObject();
            (users["user-disabled"], users["user-without-contact"]) = (Many("A"), Many("B"));
            users.Remove("user-contact-shared");
        });

        var group = sections["unresolvedUsers"]!["lookAtUserAndContact"]!;
        (group["entries"]!.AsArray().Count, group["total"]!.GetValue<long>()).Should().Be((300, 300));

        static JsonObject Many(string letter) => new()
        {
            ["total"] = 150,
            ["entries"] = new JsonArray([.. Enumerable.Range(0, 150).Select(number => (JsonNode)new JsonObject { ["count"] = 1, ["user"] = $"{letter}{number:D3}" })]),
        };
    }

    [Fact]
    public async Task EveryPersonCodeOfTheContract_IsFoldedInTheFindingsOfATable()
    {
        var (_, sections, text) = await ShownAsync("with-people", report => report["sections"]!["schema"]!["tables"]!["contact"]!["findings"] = new JsonObject
        {
            ["total"] = PersonCodes.Length,
            ["entries"] = new JsonArray([.. PersonCodes.Select(code => (JsonNode)new JsonObject { ["code"] = code, ["count"] = 2, ["field"] = "sprk_sampleperson" })]),
        });

        sections["schema"]!["tables"]!["contact"]!["findings"]!.ToJsonString().Should().Be(
            $$"""{"total":1,"entries":[{"code":"lookAtUserAndContact","count":{{2 * PersonCodes.Length}},"field":"sprk_sampleperson"}]}""");
        PersonCodes.Where(code => text.Contains(code)).Should().BeEmpty();
    }

    [Fact]
    public async Task TheTextOfAPolicyError_IsShownUpToTwoHundredCharacters()
    {
        var (_, sections, _) = await ShownAsync("with-people", report => report["sections"]!["triggerPolicy"]!["errors"] = new JsonObject
        {
            ["total"] = 2,
            ["entries"] = new JsonArray(new JsonObject { ["code"] = "sample", ["reason"] = new string('x', 201) }, new JsonObject { ["code"] = "sample", ["reason"] = "Short." }),
        });

        sections["triggerPolicy"]!["errors"]!["entries"]!.AsArray().Select(error => error!["reason"]!.GetValue<string>()).Should().Equal(new string('x', 200), "Short.");
    }

    [Fact]
    public async Task TheEnvironment_IsShownByStateCodesAndCounts_WithoutANameOrAnId()
    {
        var (_, sections, text) = await ShownAsync("with-people");

        sections["environment.role"]!.ToJsonString().Should().Be(
            """{"state":"could not be checked","gaps":{"total":2,"listedByCode":{"other_team":1,"unplanned_role":1}},"unread":1}""");
        sections["environment.automations"]!.ToJsonString().Should().Be(
            """{"state":"gaps","gaps":{"total":3,"listedByCode":{"cloud_flows_open":1,"no_disposition":2}},"unread":0,"items":2,"notFound":1,"cloudFlows":1,"microsoftSteps":1}""");
        ReportOf("with-people").Should().Contain("Sample unplanned role").And.Contain("Sample step").And.Contain("00000000-0000-0000-0000-000000000f02");
        text.Should().NotContainAny("Sample unplanned role", "Sample step", "Sample process", "Sample flow", "00000000-0000-0000-0000-0000000000", "the privileges of contact", "Same name");
    }

    [Fact]
    public async Task TheValuesOfACodeList_AreShownWithTheirCounts_AndAtMostTwoHundred()
    {
        var (_, sections, _) = await ShownAsync("with-people");
        sections["unmappedCodeValues"]!.ToJsonString().Should().Be(JsonNode.Parse(ReportOf("with-people"))!["sections"]!["unmappedCodeValues"]!.ToJsonString());

        (_, sections, _) = await ShownAsync("with-people", report => report["sections"]!["unmappedCodeValues"]!["status"]!["unmapped"] = new JsonObject
        {
            ["total"] = 300,
            ["entries"] = new JsonArray([.. Enumerable.Range(0, 250).Select(number => (JsonNode)new JsonObject { ["value"] = $"V{number}", ["count"] = 1 })]),
        });
        var unmapped = sections["unmappedCodeValues"]!["status"]!["unmapped"]!;
        (unmapped["entries"]!.AsArray().Count, unmapped["total"]!.GetValue<int>()).Should().Be((200, 300));
    }

    [Theory]
    [InlineData("with-records", false)]
    [InlineData("with-people", false)]
    [InlineData("users-undecided", true)]
    [InlineData("code-lists-invalid", true)]
    public async Task AReportOfTheJob_HasNoPartThatIsNotKnown(string name, bool isMapStopped)
    {
        (await ShownAsync(name, isMapStopped: isMapStopped)).Shown.LeftOut.Should().Equal(OnboardingReportView.AlwaysLeftOut);
    }

    [Fact]
    public async Task APartThatIsNotKnown_IsLeftOut_AndNamed()
    {
        var (shown, _, text) = await ShownAsync("with-people", report =>
        {
            foreach (var part in new[] { report, report["sections"]!.AsObject(), report["profile"]!.AsObject() })
            {
                part["sampleNew"] = "Quill";
            }
        });

        shown.LeftOut.Should().Equal([.. OnboardingReportView.AlwaysLeftOut,
            "sampleNew: not known to this answer", "sections.sampleNew: not known to this answer", "profile.sampleNew: not known to this answer"]);
        text.Should().NotContain("Quill");
    }

    [Fact]
    public async Task AProfileThatWasTooLarge_IsShownAsItsSize()
    {
        var (shown, _, _) = await ShownAsync("with-people", report => report["profile"]!["generic"] = JsonNode.Parse("""{"omitted":true,"bytes":9,"sha256":"ab","values":"Quill"}"""));

        shown.Report["profile"]!["generic"]!.ToJsonString().Should().Be("""{"omitted":true,"bytes":9,"sha256":"ab"}""");
    }

    // ── After a map that stopped ─────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AMapThatStoppedForItsUsers_ShowsThem_AndThatTheOtherChecksDidNotRun()
    {
        var (shown, sections, text) = await ShownAsync("users-undecided", isMapStopped: true);

        shown.CanBeApproved.Should().BeFalse();
        shown.Report["notRun"]!.AsObject().Should().NotBeEmpty().And.OnlyContain(check => check.Value!.GetValue<string>() == "ONBOARDING_USERS_UNDECIDED");
        var users = sections["unresolvedUsers"]!;
        users.AsObject().Select(member => member.Key).Should().BeEquivalentTo(["cause-unknown", "configuration", "read-failed", "lookAtUserAndContact"]);
        users["lookAtUserAndContact"]!["entries"]!.ToJsonString().Should().Be("""[{"user":"Gnu-User"},{"user":"Owl-User"}]""");
        PersonCodes.Where(code => text.Contains(code)).Should().BeEmpty();
    }

    [Fact]
    public async Task AMapThatStoppedForACodeList_ShowsItsErrors()
    {
        var (shown, sections, _) = await ShownAsync("code-lists-invalid", isMapStopped: true);

        shown.CanBeApproved.Should().BeFalse();
        shown.Report["notRun"]!.AsObject().Should().NotBeEmpty().And.OnlyContain(check => check.Value!.GetValue<string>() == "ONBOARDING_CODE_LISTS_INVALID");
        var error = sections["unmappedCodeValues"]!["errors"]!["entries"]!.AsArray().Should().ContainSingle().Subject!;
        (error["list"]!.GetValue<string>(), error["target"]!.GetValue<string>()).Should().Be(("status", "99123"));
    }

    [Theory]
    [InlineData("another code")]
    [InlineData("every check ran")]
    [InlineData("a later map")]
    [InlineData("a later map that was not validated")]
    [InlineData("a later extract that failed")]
    [InlineData("no note")]
    [InlineData("no validation yet")]
    public async Task AFailedMapThatTheReportIsNotAbout_ShowsNone(string what)
    {
        var (world, validation) = Validated(blocks: true, jobs: ReportOf("users-undecided"), isMapStopped: true, change: report =>
        {
            if (what == "another code") report["notRun"]!["dedupe"] = "ONBOARDING_MAPPING_SOURCE_UNKNOWN";
            if (what == "every check ran") report["notRun"] = new JsonObject();
            if (what == "a later map") report["mapRunId"] = Guid.NewGuid().ToString("D");
        });
        if (what == "a later map that was not validated") world.AddRun("map", ImportBatchStageRuns.StatusFailed);
        if (what == "a later extract that failed") world.AddRun("extract", ImportBatchStageRuns.StatusFailed);
        if (what == "no note") validation["sprk_result"] = null;
        if (what == "no validation yet") world.Runs.Remove(validation);

        (await world.ReadReportAsync()).Should().Be((OnboardingReportOutcome.LastRunFailed, (OnboardingValidationReport?)null));
    }

    [Fact]
    public async Task ABatchThatIsNotStaged_ShowsNoReportAfterAFailedMap()
    {
        var (world, _) = Validated(blocks: false, isMapStopped: true);

        (await world.ReadReportAsync()).Outcome.Should().Be(OnboardingReportOutcome.LastRunFailed);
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
        world.BatchRow["sprk_releasedby"] = new EntityReference("systemuser", Guid.NewGuid());

        (await world.ReadReportAsync()).Outcome.Should().Be(OnboardingReportOutcome.Ok);
    }

    [Fact]
    public async Task AReleasedBatchThatNamesNoPerson_CountsAsNotReleased_AndHasNoReport()
    {
        var (world, _) = Validated(blocks: false);
        world.BatchRow["sprk_batchstatus"] = new OptionSetValue((int)ImportBatchStatus.Released);

        (await world.ReadReportAsync()).Outcome.Should().Be(OnboardingReportOutcome.NoReport);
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

    /// <summary>The person who confirms the release reads the report while, and after, the baseline pass runs.</summary>
    [Theory]
    [InlineData(ImportBatchStageRuns.StatusQueued, false, OnboardingReportOutcome.Ok)]
    [InlineData(ImportBatchStageRuns.StatusRunning, false, OnboardingReportOutcome.Ok)]
    [InlineData(ImportBatchStageRuns.StatusFailed, false, OnboardingReportOutcome.Ok)]
    [InlineData(ImportBatchStageRuns.StatusRunning, true, OnboardingReportOutcome.RunOpen)]
    public async Task ABaselineRun_DoesNotHideTheReport_AndAnotherOpenRunBesideItDoes(int status, bool another, OnboardingReportOutcome expected)
    {
        var (world, _) = Validated(blocks: false);
        world.BatchRow["sprk_batchstatus"] = new OptionSetValue((int)ImportBatchStatus.Baselining);
        world.AddRun(ImportBatchStageRuns.BaselineStage, status);
        if (another) world.AddRun("profile", ImportBatchStageRuns.StatusRunning);

        (await world.ReadReportAsync()).Outcome.Should().Be(expected);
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
