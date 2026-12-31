using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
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
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Tests.Finance.Files;
using Sprk.Bff.Api.Tests.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Onboarding;

/// <summary>
/// spaarke-data-onboarding-r1 task 034, slice 10: <see cref="MatchConfirmationService"/> over the REAL batch store, stage runs, staged-file
/// reader and Decision Record writer. Dataverse, the person's own read and the staging container are the doubles.
/// </summary>
public sealed class MatchConfirmationServiceTests
{
    private static readonly Guid Batch = Guid.Parse("00340000-0000-4000-8000-0000000000b1");
    private static readonly Guid Person = Guid.Parse("00340000-0000-4000-8000-0000000000a1");
    private static readonly Guid Creator = Guid.Parse("00340000-0000-4000-8000-0000000000a2");
    private static readonly Guid Stager = Guid.Parse("00340000-0000-4000-8000-0000000000a3");
    private static readonly Guid Validator = Guid.Parse("00340000-0000-4000-8000-0000000000a4");
    private static readonly Guid Record = Guid.Parse("00340000-0000-4000-8000-0000000000c1");
    private static readonly Guid MapRun = ImportBatchStageRuns.RunIdFor(Batch, "map", 1);
    private const string Container = "onboarding-staging";
    private const string Token = "caller-token";

    private static MatchSide Side(string id, string? name = null, bool? secure = false, int? rank = 0) =>
        new() { SourceId = id, Name = name, IsSecure = secure, AccessRank = rank };

    /// <summary>A source contact that would take the record.</summary>
    private static MatchPair RecordPair(string id = "P-1", int? rank = 0, bool? secure = false, Guid? record = null) => new()
    {
        Kinds = [MatchPairs.KindRecord],
        Table = "contact",
        Rule = "email",
        Row = Side(id, secure is false ? "Quill Row" : null, secure, rank),
        RecordId = record ?? Record,
        Columns =
        [
            new() { Column = "emailaddress1", Type = "String", Row = secure is false ? "quill@example.test" : null },
            new() { Column = "sprk_note", Type = "String", Row = null },
        ],
    };

    /// <summary>Two source matters of which one is left out.</summary>
    private static MatchPair RowPair(int? rank = 0, int? standingRank = 0, bool? secure = false, bool? standingSecure = false) => new()
    {
        Kinds = [MatchPairs.KindDiffers],
        Table = "sprk_matter",
        Rule = "number",
        Row = Side("M-2", secure is false ? "Left out" : null, secure, rank),
        StandingRow = Side("M-1", standingSecure is false ? "Standing" : null, standingSecure, standingRank),
        Columns =
        [
            new()
            {
                Column = "sprk_accesspermission", Type = "Picklist", Row = secure is false ? "100000001" : null,
                Standing = standingSecure is false ? "100000002" : null,
            },
        ],
    };

    private sealed class World
    {
        private readonly Mock<IGenericEntityService> _entities = new(MockBehavior.Strict);
        private readonly Mock<IImpersonatedCommunicationQuery> _asPerson = new(MockBehavior.Strict);
        private readonly InMemoryBlobGateway _staging = new();

        public World(params MatchPair[] pairs)
        {
            BatchRow = new Entity("sprk_importbatch", Batch)
            {
                RowVersion = "7",
                ["sprk_batchstatus"] = new OptionSetValue((int)ImportBatchStatus.Staged),
                ["sprk_stagedby"] = new EntityReference("systemuser", Stager),
                [ImportBatchStore.CreatedByPersonColumn] = new EntityReference("systemuser", Creator),
            };
            AddRun("map", Stager);
            ValidateRun = AddRun("validate", Validator);
            Stage(pairs.Length == 0 ? [RecordPair()] : pairs);
            Probe.Grant(StoredFileSchema.ImportBatchEntitySet, Batch, AccessRights.Read);
            People.Add(Contact(Record));

            _entities.Setup(e => e.RetrieveAsync("sprk_importbatch", Batch, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => BatchRow);
            _entities.Setup(e => e.RetrieveAsync("sprk_processingjob", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, Guid id, string[] _, CancellationToken _) => Runs.Single(run => run.Id == id));
            _entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_processingjob"), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression query, CancellationToken _) => RunFault is { } fault
                    ? Task.FromException<EntityCollection>(fault)
                    : Task.FromResult(new EntityCollection(Runs.Where(run => query.Criteria.Conditions
                        .All(c => c.AttributeName != "sprk_currentstage" || Equals(run["sprk_currentstage"], c.Values[0]))).ToList())));
            foreach (var table in new[] { "contact", "sprk_event" })
            {
                _entities.Setup(e => e.GetEntitySetNameAsync(table, It.IsAny<CancellationToken>())).ReturnsAsync(table + "s");
                _entities.Setup(e => e.GetColumnMetadataAsync(table, It.IsAny<CancellationToken>())).ReturnsAsync(() => Columns);
            }

            // The application's read of the level, and of the proof that it may read it.
            _entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "contact"), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression query, CancellationToken _) =>
                {
                    query.ColumnSet.Columns.Should().Equal("sprk_accesspermission");
                    var condition = query.Criteria.Conditions.Should().ContainSingle().Which;
                    (condition.AttributeName, condition.Operator).Should().Be(("contactid", ConditionOperator.In));
                    return new EntityCollection([.. condition.Values.Cast<Guid>().Where(id => !LevelRowIsMissing).Select(id =>
                    {
                        var row = new Entity("contact", id);
                        if (Level is { } level) row["sprk_accesspermission"] = new OptionSetValue(level);
                        return row;
                    })]);
                });
            var application = Guid.Parse("00340000-0000-4000-8000-0000000000f1");
            _entities.Setup(e => e.RetrieveMultipleAsync(
                    It.Is<QueryExpression>(q => q.EntityName == "systemuser" || q.EntityName == "role" || q.EntityName == "fieldpermission"),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression query, CancellationToken _) => query.EntityName switch
                {
                    "systemuser" => new EntityCollection([new Entity("systemuser", application) { ["systemuserid"] = application }]),
                    "fieldpermission" when LevelIsProven => new EntityCollection([new Entity("fieldpermission", Guid.NewGuid())
                    {
                        ["entityname"] = "contact", ["attributelogicalname"] = "sprk_accesspermission",
                    }]),
                    _ => new EntityCollection(),
                });
            _asPerson.Setup(q => q.QueryAsync("sprk_events", It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns(() => Task.FromException<IReadOnlyList<Dictionary<string, JsonElement>>>(EventFault!));
            _asPerson.Setup(q => q.QueryAsync("contacts", It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((string _, string? odata, Guid person, CancellationToken _) =>
                {
                    Asked.Add((odata!, person));
                    return PersonReadFault is { } fault
                        ? Task.FromException<IReadOnlyList<Dictionary<string, JsonElement>>>(fault)
                        : Task.FromResult<IReadOnlyList<Dictionary<string, JsonElement>>>(
                            People.Where(row => odata!.Contains($"contactid eq {row["contactid"].GetString()}", StringComparison.Ordinal))
                                .Select(row => Selected(odata!, row)).ToList());
                });
        }

        /// <summary>The row with what the query selects and nothing else, as Dataverse answers. An unknown name is its 400.</summary>
        private static Dictionary<string, JsonElement> Selected(string odata, Dictionary<string, JsonElement> row)
        {
            var names = odata["$select=".Length..odata.IndexOf('&')].Split(',');
            if (names.FirstOrDefault(name => !Known.Contains(name)) is { } unknown) throw new HttpRequestException($"Could not find a property named '{unknown}'");
            return row.Where(one => names.Contains(one.Key)).ToDictionary();
        }

        private static readonly string[] Known =
            ["contactid", "statecode", "emailaddress1", "sprk_note", "_sprk_company_value", "sprk_since", "sprk_fee"];

        /// <summary>The level of every contact, as it is stored; null: blank.</summary>
        public int? Level { get; set; }
        public bool LevelRowIsMissing { get; set; }
        public bool LevelIsProven { get; set; } = true;
        public Exception? EventFault { get; set; }
        public Entity BatchRow { get; }
        public List<Entity> Runs { get; } = [];
        public Entity ValidateRun { get; }
        public RecordingRightsProbe Probe { get; } = new();
        public DecisionRecordWriterTests.Harness Decisions { get; } = DecisionRecordWriterTests.WithBillingLookups(new DecisionRecordWriterTests.Harness());
        public List<Dictionary<string, JsonElement>> People { get; } = [];
        public List<(string Query, Guid Person)> Asked { get; } = [];
        public bool IsExternal { get; set; }
        public Guid? ResolvedAs { get; set; } = Person;
        public Exception? RunFault { get; set; }
        public Exception? PersonReadFault { get; set; }
        public string File { get; private set; } = "";
        public CapturingLogger Log { get; } = new();

        public Dictionary<string, ColumnMetadata> Columns { get; } = new()
        {
            ["emailaddress1"] = new("emailaddress1", "String", true, false, 100),
            ["sprk_note"] = new("sprk_note", "String", true, false, 100),
            ["sprk_accesspermission"] = new("sprk_accesspermission", "Picklist", true, true, null),
            ["sprk_company"] = new("sprk_company", "Lookup", true, false, null),
            ["sprk_since"] = new("sprk_since", "DateTime", true, false, null, DateTimeBehavior: "UserLocal"),
            ["sprk_fee"] = new("sprk_fee", "Money", true, false, null),
        };

        public static Dictionary<string, JsonElement> Contact(Guid id, object? changes = null)
        {
            var row = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
            {
                ["contactid"] = id,
                ["statecode"] = 0,
                ["emailaddress1"] = "quill@example.test",
                ["sprk_note"] = "kept",
                ["_sprk_company_value"] = "00340000-0000-4000-8000-0000000000d1",
                ["sprk_since"] = "2026-03-01T05:00:00Z",
                ["sprk_fee"] = 12.50,
            }).EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
            foreach (var change in changes is null ? [] : JsonSerializer.SerializeToElement(changes).EnumerateObject().ToList()) row[change.Name] = change.Value;
            return row;
        }

        public void SetContact(object changes)
        {
            People.Clear();
            People.Add(Contact(Record, changes));
        }

        public Entity AddRun(string stage, Guid? person, int status = ImportBatchStageRuns.StatusCompleted)
        {
            var run = new Entity("sprk_processingjob", ImportBatchStageRuns.RunIdFor(Batch, stage, Runs.Count(r => Equals(r["sprk_currentstage"], stage)) + 1))
            {
                ["sprk_currentstage"] = stage,
                ["sprk_status"] = new OptionSetValue(status),
            };
            if (person is { } id) run["sprk_createdbyperson"] = new EntityReference("systemuser", id);
            Runs.Add(run);
            return run;
        }

        public void Stage(IReadOnlyList<MatchPair> pairs, Func<MatchPairsFile, MatchPairsFile>? change = null)
        {
            var file = new MatchPairsFile { BatchId = Batch, MapRunId = MapRun, MappingVersion = 3, MappingHash = new string('a', 64), Pairs = pairs };
            StageText(JsonSerializer.SerializeToUtf8Bytes(change?.Invoke(file) ?? file));
        }

        public void StageText(byte[] content)
        {
            File = Convert.ToHexStringLower(SHA256.HashData(content));
            _staging.Seed(Container, OnboardingStagedReportReader.PairsPathOf(Batch, File), content);
            ValidateRun["sprk_result"] = $$"""{"pairs":"{{File}}"}""";
        }

        public ImportBatchStageRuns StageRuns() => new(_entities.Object, new FakeTimeProvider(), NullLogger<ImportBatchStageRuns>.Instance);

        public MatchConfirmationService Service()
        {
            var callers = new Mock<ICallerSystemUserResolver>();
            callers.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>())).ReturnsAsync(() =>
                ResolvedAs is { } id ? CallerSystemUserResolution.Resolved(id.ToString()) : CallerSystemUserResolution.Unresolved("no-oid-claim"));
            var identities = new Mock<ISystemUserIdentityResolver>();
            identities.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => IsExternal);
            return new MatchConfirmationService(
                new ImportBatchStore(_entities.Object, new FakeTimeProvider(), NullLogger<ImportBatchStore>.Instance), StageRuns(), _entities.Object,
                new OnboardingStagedReportReader(_staging, Container, OnboardingAdminOptions.DefaultMaxReportBytes, NullLogger.Instance),
                Decisions.Writer, Probe, _asPerson.Object, callers.Object, identities.Object, Log);
        }

        public Task<(MatchCallOutcome Outcome, MatchPairsPage? Page)> ListAsync(int skip = 0, Guid? person = null) =>
            Service().ListAsync(Batch, skip, person ?? Person, new ClaimsPrincipal(), Token, CancellationToken.None);

        public async Task<MatchShownPair> ShownAsync() => (await ListAsync()).Page!.Pairs.Should().ContainSingle().Which;

        public Task<(MatchCallOutcome Outcome, IReadOnlyList<MatchConfirmed>? Pairs)> ConfirmAsync(
            IReadOnlyList<MatchToConfirm> asked, string? file = null, Guid? person = null) =>
            Service().ConfirmAsync(Batch, file ?? File, asked, person ?? Person, new ClaimsPrincipal(), Token, CancellationToken.None);

        /// <summary>Confirms every pair that the person can confirm, as shown.</summary>
        public async Task ConfirmShownAsync()
        {
            var page = (await ListAsync()).Page!;
            var (outcome, answers) = await ConfirmAsync([.. page.Pairs.Where(p => p.ShownHash is not null).Select(p => new MatchToConfirm(p.PairId, p.ShownHash!))]);
            outcome.Should().Be(MatchCallOutcome.Ok);
            answers.Should().NotBeEmpty().And.OnlyContain(answer => answer.Confirmed);
        }

        /// <summary>The question as the job asks it: from its own file and the application's read of the record.</summary>
        public static MatchQuestion Question(MatchPair pair, string? note = "kept") => MatchQuestion.Of(
            new MatchPairsFile { BatchId = Batch, MapRunId = MapRun, MappingVersion = 3, MappingHash = new string('a', 64), Pairs = [pair] }, pair,
            pair.RecordId is null ? null : new Dictionary<string, string?> { ["emailaddress1"] = "quill@example.test", ["sprk_note"] = note });

        public async Task<PersonAnswer> AskAsync(MatchQuestion question)
        {
            var entry = new PersonAnswersEntry { Id = Guid.NewGuid(), Match = question };
            var batch = await new ImportBatchStore(_entities.Object, new FakeTimeProvider(), NullLogger<ImportBatchStore>.Instance)
                .ReadAsync(Batch, [ImportBatchStore.CreatedByPersonColumn], CancellationToken.None);
            var items = await Service().AnswerAsync(batch!, [entry], CancellationToken.None);
            return PersonAnswersContract.Read(new PersonAnswersResponse(OwnerAnswersContract.StagedStatus, items), [entry], OwnerAnswerUse.Preview)[entry.Id];
        }

        public async Task<bool> StandsAsync(MatchPair? pair = null)
        {
            var answer = await AskAsync(Question(pair ?? RecordPair()));
            answer.State.Should().Be(PersonAnswerState.Resolved);
            return answer.IsMatchConfirmed;
        }
    }

    private sealed class CapturingLogger : ILogger<MatchConfirmationService>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception) + exception);
    }

    // ── The whole way ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AMatchThatAPersonWasShownAndConfirmed_StandsForTheJob()
    {
        var world = new World();
        (await world.StandsAsync()).Should().BeFalse("nobody confirmed it");

        var shown = await world.ShownAsync();
        shown.Code.Should().BeNull();
        shown.Columns.Should().Equal(
            new MatchShownColumn("emailaddress1", "quill@example.test", "quill@example.test", true), new MatchShownColumn("sprk_note", null, "kept", true));
        world.Asked.Should().OnlyContain(read => read.Person == Person, "the record is read as the person");
        var (outcome, answers) = await world.ConfirmAsync([new(shown.PairId, shown.ShownHash!)]);

        outcome.Should().Be(MatchCallOutcome.Ok);
        answers.Should().Equal(new MatchConfirmed(shown.PairId, true));
        (await world.StandsAsync()).Should().BeTrue();
        world.Decisions.Created.Should().ContainSingle();
        (await world.ConfirmAsync([new(shown.PairId, shown.ShownHash!)])).Pairs.Should().Equal(new MatchConfirmed(shown.PairId, true));
        world.Decisions.Created.Should().ContainSingle("a repeat writes nothing");
    }

    [Fact]
    public async Task TwoRowsOfTheSource_AreShownAndConfirmed_WithoutReadingARecord()
    {
        var world = new World(RowPair());

        var shown = await world.ShownAsync();
        (shown.StandingSourceId, shown.StandingName, shown.RecordId).Should().Be(("M-1", "Standing", null));
        shown.Columns.Should().Equal(new MatchShownColumn("sprk_accesspermission", "100000001", "100000002", true));
        await world.ConfirmShownAsync();

        (await world.StandsAsync(RowPair())).Should().BeTrue();
        world.Asked.Should().BeEmpty();
    }

    // ── Who ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("external")]
    [InlineData("not resolved")]
    [InlineData("somebody else")]
    [InlineData("no Read on the batch")]
    public async Task ACallerWhoMayNotSeeTheBatch_GetsNothing(string caller)
    {
        var world = new World();
        var hash = (await world.ShownAsync()).ShownHash!;
        world.Asked.Clear();
        switch (caller)
        {
            case "external": world.IsExternal = true; break;
            case "not resolved": world.ResolvedAs = null; break;
            case "somebody else": world.ResolvedAs = Creator; break;
            default: world.Probe.Grant(StoredFileSchema.ImportBatchEntitySet, Batch, AccessRights.None); break;
        }

        (await world.ListAsync()).Should().Be((MatchCallOutcome.NotFound, (MatchPairsPage?)null));
        (await world.ConfirmAsync([new(MatchPairs.IdOf(Batch, MapRun, RecordPair()), hash)])).Outcome.Should().Be(MatchCallOutcome.NotFound);
        world.Asked.Should().BeEmpty();
        world.Decisions.Created.Should().BeEmpty();
    }

    [Theory]
    [InlineData("creator", MatchCallOutcome.FourEyesRequired)]
    [InlineData("stager", MatchCallOutcome.FourEyesRequired)]
    [InlineData("stage run", MatchCallOutcome.FourEyesRequired)]
    [InlineData("unknown creator", MatchCallOutcome.StagerUnknown)]
    [InlineData("unknown stager", MatchCallOutcome.StagerUnknown)]
    [InlineData("unknown stage run", MatchCallOutcome.StagerUnknown)]
    public async Task WhoeverHadAPartInTheBatch_CannotConfirm_AndTheirConfirmationStandsNoLonger(string part, MatchCallOutcome expected)
    {
        var world = new World();
        var shown = await world.ShownAsync();
        await world.ConfirmShownAsync();
        (await world.StandsAsync()).Should().BeTrue();
        switch (part)
        {
            case "creator": world.BatchRow[ImportBatchStore.CreatedByPersonColumn] = new EntityReference("systemuser", Person); break;
            case "stager": world.BatchRow["sprk_stagedby"] = new EntityReference("systemuser", Person); break;
            case "stage run": world.AddRun("profile", Person); break;
            case "unknown creator": world.BatchRow.Attributes.Remove(ImportBatchStore.CreatedByPersonColumn); break;
            case "unknown stager": world.BatchRow.Attributes.Remove("sprk_stagedby"); break;
            default: world.AddRun("profile", null); break;
        }

        (await world.StandsAsync()).Should().BeFalse();
        (await world.ConfirmAsync([new(shown.PairId, shown.ShownHash!)])).Outcome.Should().Be(expected);
        world.Decisions.Created.Should().ContainSingle();
    }

    // ── What ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("not Staged", MatchCallOutcome.WrongState)]
    [InlineData("a later map run", MatchCallOutcome.Changed)]
    [InlineData("a later map run that failed", MatchCallOutcome.LastRunFailed)]
    [InlineData("a later extract that failed", MatchCallOutcome.LastRunFailed)]
    [InlineData("a later validation that never started", MatchCallOutcome.Changed)]
    [InlineData("runs that are not clear", MatchCallOutcome.RunsUnclear)]
    [InlineData("an extract that waits", MatchCallOutcome.RunOpen)]
    [InlineData("a later validation without pairs", MatchCallOutcome.Changed)]
    [InlineData("a file of another batch", MatchCallOutcome.Changed)]
    [InlineData("a file of another map run", MatchCallOutcome.Changed)]
    [InlineData("a file that is no JSON", MatchCallOutcome.Changed)]
    [InlineData("a pair that is not whole", MatchCallOutcome.Changed)]
    [InlineData("a pair twice", MatchCallOutcome.Changed)]
    [InlineData("a failed read", MatchCallOutcome.Unavailable)]
    public async Task PairsThatAreNotThoseOfTheBatchNow_AreNeitherShownNorConfirmed(string what, MatchCallOutcome expected)
    {
        var world = new World();
        var shown = await world.ShownAsync();
        switch (what)
        {
            case "not Staged": world.BatchRow["sprk_batchstatus"] = new OptionSetValue((int)ImportBatchStatus.Validated); break;
            case "a later map run": world.AddRun("map", Stager); break;
            case "a later map run that failed": world.AddRun("map", Stager, ImportBatchStageRuns.StatusFailed); break;
            case "a later extract that failed": world.AddRun("extract", Stager, ImportBatchStageRuns.StatusFailed); break;
            case "a later validation that never started": world.AddRun("validate", Validator, ImportBatchStageRuns.StatusFailed); break;
            case "an extract that waits": world.AddRun("extract", Stager, ImportBatchStageRuns.StatusQueued); break;
            case "runs that are not clear": world.AddRun("extract", Stager); world.AddRun("extract", Stager); world.Runs.RemoveAt(world.Runs.Count - 2); break;
            case "a later validation without pairs": world.AddRun("validate", Validator); break;
            case "a file of another batch": world.Stage([RecordPair()], file => file with { BatchId = Record }); break;
            case "a file of another map run": world.Stage([RecordPair()], file => file with { MapRunId = Record }); break;
            case "a file that is no JSON": world.StageText("quill@example.test"u8.ToArray()); break;
            case "a pair that is not whole": world.Stage([RecordPair() with { Rule = "" }]); break;
            case "a pair twice": world.Stage([RecordPair(), RecordPair()]); break;
            default: world.RunFault = new TimeoutException("quill@example.test"); break;
        }

        (await world.ListAsync()).Outcome.Should().Be(expected);
        (await world.ConfirmAsync([new(shown.PairId, shown.ShownHash!)])).Outcome.Should().Be(expected);
        world.Decisions.Created.Should().BeEmpty();
        world.Log.Lines.Should().NotContain(line => line.Contains("quill", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A batch gets its mapping version when it becomes Validated: a new one has none, a re-staged one that of its last validation.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(2)]
    public async Task TheVersionThatAStagedBatchHolds_SaysNothingAboutItsPairs(int? version)
    {
        var world = new World();
        if (version is { } old) world.BatchRow["sprk_mappingversion"] = old;

        await world.ConfirmShownAsync();
        (await world.StandsAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task AFileThatIsTooLarge_IsNotCalledChanged()
    {
        var world = new World();
        world.StageText(new byte[MatchPairs.MaxFileBytes + 1]);

        (await world.ListAsync()).Outcome.Should().Be(MatchCallOutcome.Unavailable);
    }

    [Fact]
    public async Task ARequestThatIsNotWhole_IsSaidToBeSo_OnlyToACallerWhoMaySeeTheBatch()
    {
        var world = new World();
        async Task<MatchCallOutcome[]> OutcomesAsync() =>
        [
            (await world.Service().ListAsync(Batch, null, Person, new ClaimsPrincipal(), Token, CancellationToken.None)).Outcome,
            (await world.Service().ConfirmAsync(Batch, null, null, Person, new ClaimsPrincipal(), Token, CancellationToken.None)).Outcome,
        ];

        (await OutcomesAsync()).Should().OnlyContain(outcome => outcome == MatchCallOutcome.Invalid);
        world.IsExternal = true;
        (await OutcomesAsync()).Should().OnlyContain(outcome => outcome == MatchCallOutcome.NotFound);
    }

    [Fact]
    public async Task AnotherFileThanTheShownOne_IsRefused()
    {
        var world = new World();
        var shown = await world.ShownAsync();

        (await world.ConfirmAsync([new(shown.PairId, shown.ShownHash!)], file: new string('0', 64))).Outcome.Should().Be(MatchCallOutcome.Changed);
        world.Decisions.Created.Should().BeEmpty();
    }

    public static TheoryData<string> Barred() => new()
    {
        "secure row", "row not decided", "secure standing row", "standing row not decided", "stricter row", "row's level not known", "standing level not known",
    };

    [Theory]
    [MemberData(nameof(Barred))]
    public async Task APairNobodyCanConfirm_IsShownWithoutAHash_AndRefused(string bar)
    {
        var pair = bar switch
        {
            "secure row" => RowPair(secure: true),
            "row not decided" => RowPair(secure: null),
            "secure standing row" => RowPair(standingSecure: true),
            "standing row not decided" => RowPair(standingSecure: null),
            "stricter row" => RowPair(rank: 2, standingRank: 1),
            "row's level not known" => RowPair(rank: null),
            _ => RowPair(standingRank: null),
        };
        var world = new World(pair);

        var shown = await world.ShownAsync();

        (shown.ShownHash, shown.Code).Should().Be((null, "not-confirmable"));
        if (bar.Contains("secure") || bar.Contains("not decided"))
        {
            (shown.RowName, shown.StandingName, shown.Columns.Count).Should().Be(((string?)null, (string?)null, 0), "nothing of the pair is shown, the other side neither");
        }

        var (_, answers) = await world.ConfirmAsync([new(shown.PairId, World.Question(pair).Hash)]);
        answers.Should().Equal(new MatchConfirmed(shown.PairId, false, "not-confirmable"));
        world.Decisions.Created.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0, null, true)]
    [InlineData(0, 100000002, true)]
    [InlineData(1, null, false)]
    [InlineData(2, 100000002, true)]
    [InlineData(null, null, false)]
    [InlineData(0, 7, false)]
    public async Task ARowMoreRestrictedThanTheRecord_CannotBeConfirmed(int? row, int? level, bool confirmable)
    {
        var world = new World(RecordPair(rank: row));
        world.Level = level;

        (await world.ShownAsync()).ShownHash.Should().Match<string?>(hash => (hash != null) == confirmable);
    }

    /// <summary>The level is secured: blank is the lowest one when the application's read is proven, and not known otherwise.</summary>
    [Theory]
    [InlineData("not proven, blank", false)]
    [InlineData("not proven, stated", true)]
    [InlineData("not proven, not secured", true)]
    [InlineData("not returned", false)]
    [InlineData("no such column", true)]
    public async Task ALevelThatIsNotKnown_LetsNobodyConfirm(string level, bool confirmable)
    {
        var world = new World { LevelIsProven = !level.StartsWith("not proven", StringComparison.Ordinal), LevelRowIsMissing = level == "not returned" };
        if (level == "not proven, stated") world.Level = 100000002;
        if (level == "not proven, not secured") world.Columns["sprk_accesspermission"] = world.Columns["sprk_accesspermission"] with { IsSecured = false };
        if (level == "no such column") world.Columns.Remove("sprk_accesspermission");

        var shown = await world.ShownAsync();

        (shown.ShownHash is not null, shown.Code).Should().Be((confirmable, confirmable ? null : "not-confirmable"));
    }

    [Fact]
    public async Task ASecureRow_IsNotEvenComparedWithItsRecord()
    {
        var world = new World(RecordPair(secure: true));

        (await world.ShownAsync()).Code.Should().Be("not-confirmable");
        world.Asked.Should().BeEmpty();
    }

    // ── The record as the person reads it ──────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("missing")]
    [InlineData("inactive")]
    [InlineData("without a state")]
    public async Task ARecordThatIsMissingInactiveOrNotReadable_IsOneAnswer(string record)
    {
        var world = new World();
        var hash = (await world.ShownAsync()).ShownHash!;
        if (record == "missing") world.People.Clear();
        else if (record == "inactive") world.SetContact(new { statecode = 1 });
        else world.People[0].Remove("statecode");

        var shown = await world.ShownAsync();

        (shown.ShownHash, shown.Code).Should().Be((null, "record-not-available"));
        shown.Columns.Should().OnlyContain(column => !column.StandingIsReadable && column.Standing == null && column.Row == null);
        (shown.RowName, shown.RecordId, shown.RowSourceId).Should().Be(((string?)null, (Guid?)null, "P-1"), "what the row holds may be what the record holds");
        (await world.ConfirmAsync([new(shown.PairId, hash)])).Pairs.Should().Equal(new MatchConfirmed(shown.PairId, false, "record-not-available"));
    }

    [Theory]
    [InlineData("secured and blank")]
    [InlineData("not said whether secured, and blank")]
    [InlineData("left out")]
    [InlineData("another type")]
    [InlineData("no such column")]
    public async Task AColumnThePersonCannotRead_IsSaidToBeSo_AndNeverBlank(string column)
    {
        var world = new World();
        world.SetContact(new { sprk_note = (string?)null });
        (await world.ShownAsync()).Columns[1].Should().Be(new MatchShownColumn("sprk_note", null, null, true), "a plain blank column is blank");
        switch (column)
        {
            case "secured and blank": world.Columns["sprk_note"] = world.Columns["sprk_note"] with { IsSecured = true }; break;
            case "not said whether secured, and blank": world.Columns["sprk_note"] = world.Columns["sprk_note"] with { IsSecured = null }; break;
            case "left out": world.People[0].Remove("sprk_note"); break;
            case "another type": world.Columns["sprk_note"] = world.Columns["sprk_note"] with { AttributeType = "Memo" }; break;
            default: world.Columns.Remove("sprk_note"); break;
        }

        var shown = await world.ShownAsync();

        shown.Columns[1].Should().Be(new MatchShownColumn("sprk_note", null, null, false));
        shown.Columns[0].StandingIsReadable.Should().BeTrue();
        (shown.ShownHash, shown.Code).Should().Be((null, "record-not-available"));
        (await world.ConfirmAsync([new(shown.PairId, World.Question(RecordPair(), note: null).Hash)])).Pairs!.Single().Code.Should().Be("record-not-available");
        world.Decisions.Created.Should().BeEmpty();
    }

    [Fact]
    public async Task TheRowsValueBesideAColumnThatThePersonCannotRead_IsNotShown()
    {
        var world = new World();
        world.People[0]["emailaddress1"] = JsonSerializer.SerializeToElement((string?)null);
        world.Columns["emailaddress1"] = world.Columns["emailaddress1"] with { IsSecured = true };

        var shown = await world.ShownAsync();

        shown.Columns[0].Should().Be(new MatchShownColumn("emailaddress1", null, null, false));
        shown.Columns[1].Should().Be(new MatchShownColumn("sprk_note", null, "kept", true));
        shown.RowName.Should().BeNull();
    }

    /// <summary>The types whose name or text differs between the two reads of a record.</summary>
    [Fact]
    public async Task ALookup_ADate_AndAnAmount_AreAskedForAndShownInTheirOneForm()
    {
        var world = new World(RecordPair() with
        {
            Columns =
            [
                new() { Column = "sprk_company", Type = "Lookup" }, new() { Column = "sprk_fee", Type = "Money" },
                new() { Column = "sprk_since", Type = "DateTime", DateTimeBehavior = "UserLocal" },
            ],
        });

        var shown = await world.ShownAsync();

        shown.ShownHash.Should().NotBeNull();
        shown.Columns.Select(column => column.Standing).Should().Equal(
            MatchValue.Of(new EntityReference("account", Guid.Parse("00340000-0000-4000-8000-0000000000d1")), "Lookup", null),
            MatchValue.Of(new Money(12.5m), "Money", null),
            MatchValue.Of(new DateTime(2026, 3, 1, 5, 0, 0, DateTimeKind.Utc), "DateTime", "UserLocal"));
        world.Asked.Should().OnlyContain(read => read.Query.StartsWith("$select=_sprk_company_value,sprk_fee,sprk_since,contactid,statecode&", StringComparison.Ordinal));
    }

    /// <summary>Dataverse refuses the whole query of a table that the person has no Read on.</summary>
    [Fact]
    public async Task ATableThatThePersonMayNotRead_LeavesTheOtherPairsAsTheyAre()
    {
        var world = new World(RecordPair(), RecordPair("E-1") with { Table = "sprk_event" })
        {
            EventFault = new DataverseForbiddenException(DataverseWebApiService.AccessCheckDeniedErrorCode,
                $"Principal user (Id={Person}, type=8) is missing prvReadsprk_event privilege"),
        };

        var pairs = (await world.ListAsync()).Page!.Pairs;

        pairs.Select(pair => pair.Code).Should().Equal(null, "record-not-available");
        (await world.ConfirmAsync([new(pairs[1].PairId, new string('0', 64)), new(pairs[0].PairId, pairs[0].ShownHash!)])).Pairs.Should().Equal(
            new MatchConfirmed(pairs[1].PairId, false, "record-not-available"), new MatchConfirmed(pairs[0].PairId, true));
    }

    [Theory]
    [InlineData("throttled")]
    [InlineData("the application's own privilege")]
    [InlineData("another person's")]
    public async Task AnotherFaultOfThePersonsRead_IsNoAnswer(string fault)
    {
        var world = new World
        {
            PersonReadFault = fault switch
            {
                "throttled" => new HttpRequestException("429"),
                "another person's" => new DataverseForbiddenException(DataverseWebApiService.AccessCheckDeniedErrorCode,
                    $"Principal user (Id={Creator}, type=8) is missing prvReadcontact privilege"),
                _ => new DataverseForbiddenException(DataverseWebApiService.AccessCheckDeniedErrorCode,
                    $"Principal user (Id={Person}, type=8) is missing prvActOnBehalfOfAnotherUser privilege"),
            },
        };

        (await world.ListAsync()).Outcome.Should().Be(MatchCallOutcome.Unavailable);
    }

    [Fact]
    public async Task ASecuredColumnThatThePersonReads_IsShown()
    {
        var world = new World();
        world.Columns["sprk_note"] = world.Columns["sprk_note"] with { IsSecured = true };

        (await world.ShownAsync()).ShownHash.Should().NotBeNull();
    }

    [Fact]
    public async Task ARecordThatChangedSinceItWasShown_IsNotConfirmed_AndAConfirmationEndsWithTheChange()
    {
        var world = new World();
        var shown = await world.ShownAsync();
        await world.ConfirmShownAsync();
        world.SetContact(new { sprk_note = "changed" });

        (await world.ConfirmAsync([new(shown.PairId, shown.ShownHash!)])).Pairs.Should().Equal(new MatchConfirmed(shown.PairId, false, "changed"));
        (await world.AskAsync(World.Question(RecordPair(), note: "changed"))).IsMatchConfirmed.Should().BeFalse();
    }

    // ── Several pairs ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task EachPair_IsAnsweredOnItsOwn()
    {
        var gone = Guid.Parse("00340000-0000-4000-8000-0000000000c9");
        var world = new World(RecordPair("P-1"), RecordPair("P-2", record: gone), RowPair(rank: 2));
        var pairs = (await world.ListAsync()).Page!.Pairs;
        var unknown = Guid.NewGuid();
        var other = new string('0', 64);

        var (_, answers) = await world.ConfirmAsync(
            [new(unknown, other), new(pairs[2].PairId, other), new(pairs[1].PairId, other), new(pairs[0].PairId, pairs[0].ShownHash!)]);

        answers.Should().Equal(
            new MatchConfirmed(unknown, false, "pair-unknown"), new MatchConfirmed(pairs[2].PairId, false, "not-confirmable"),
            new MatchConfirmed(pairs[1].PairId, false, "record-not-available"), new MatchConfirmed(pairs[0].PairId, true));
        world.Decisions.Created.Should().ContainSingle();
    }

    [Fact]
    public async Task AWithdrawnConfirmation_StandsNoLonger_AndIsNotTakenForANewOne()
    {
        var world = new World();
        var shown = await world.ShownAsync();
        await world.ConfirmShownAsync();
        world.Decisions.Row["statecode"] = new OptionSetValue(1);

        (await world.StandsAsync()).Should().BeFalse();
        (await world.ConfirmAsync([new(shown.PairId, shown.ShownHash!)])).Pairs.Should().Equal(new MatchConfirmed(shown.PairId, false, "withdrawn"));
    }

    [Fact]
    public async Task ARepeatOfSeveralPairs_ReadsWhatStandsOnce()
    {
        var world = new World(RecordPair("P-1"), RecordPair("P-2"), RowPair());
        await world.ConfirmShownAsync();
        world.Decisions.Lookups.Clear();

        await world.ConfirmShownAsync();

        world.Decisions.Lookups.Count(query => query.Criteria.Conditions.Any(c => c.AttributeName == "sprk_factsnapshot")).Should().Be(1);
        world.Decisions.Created.Should().HaveCount(3);
    }

    [Fact]
    public async Task AWriteThatFails_IsSaidForItsPair()
    {
        var world = new World();
        var shown = await world.ShownAsync();
        world.Decisions.BeforeCreate = _ => throw new TimeoutException("quill@example.test");

        (await world.ConfirmAsync([new(shown.PairId, shown.ShownHash!)])).Pairs.Should().Equal(new MatchConfirmed(shown.PairId, false, "not-recorded"));
        (await world.StandsAsync()).Should().BeFalse();
        world.Log.Lines.Should().NotContain(line => line.Contains("quill", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task APage_HoldsFiftyPairs()
    {
        var world = new World([.. Enumerable.Range(0, 51).Select(i => RowPair() with { Row = Side($"M-{i + 100}") })]);

        var first = (await world.ListAsync()).Page!;
        var second = (await world.ListAsync(skip: 50)).Page!;

        (first.Total, first.Pairs.Count, second.Total, second.Pairs.Count).Should().Be((51, 50, 51, 1));
        first.File.Should().Be(world.File);
        first.Pairs.Concat(second.Pairs).Select(pair => pair.PairId).Should().OnlyHaveUniqueItems();
        (await world.ListAsync(skip: 51)).Page!.Pairs.Should().BeEmpty();
    }

    // ── The job's question ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task OnlyExactlyWhatWasConfirmed_Stands()
    {
        var world = new World();
        await world.ConfirmShownAsync();
        var question = World.Question(RecordPair());
        (await world.AskAsync(question)).IsMatchConfirmed.Should().BeTrue();

        MatchQuestion[] others =
        [
            question with { Hash = new string('0', 64) }, question with { MappingVersion = 4 }, question with { MappingHash = new string('0', 64) },
            question with { Table = "account" }, question with { PairId = Record }, question with { RecordId = Batch }, question with { MapRunId = Record },
        ];
        foreach (var other in others)
            (await world.AskAsync(other)).Should().Be(new PersonAnswer(PersonAnswerState.Resolved));
    }

    [Theory]
    [InlineData(ImportBatchStageRuns.StatusCompleted)]
    [InlineData(ImportBatchStageRuns.StatusRunning)]
    public async Task AnotherMapRun_EndsAConfirmation(int status)
    {
        var world = new World();
        await world.ConfirmShownAsync();
        world.AddRun("map", Stager, status);

        (await world.StandsAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task AFailedRead_IsNoAnswer_AndSaysSo()
    {
        var world = new World();
        await world.ConfirmShownAsync();
        world.Decisions.LookupFault = new TimeoutException("throttled");
        (await world.AskAsync(World.Question(RecordPair()))).Should().Be(PersonAnswer.UndecidedFor("read-failed"));

        world.Decisions.LookupFault = null;
        world.RunFault = new TimeoutException("throttled");
        (await world.AskAsync(World.Question(RecordPair()))).Should().Be(PersonAnswer.UndecidedFor("read-failed"));
    }
}
