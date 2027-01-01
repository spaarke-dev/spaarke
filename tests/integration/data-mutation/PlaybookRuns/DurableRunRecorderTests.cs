// spaarke-ai-platform-consolidation-r1 task 063g: what a durable run's recorder writes to sprk_playbookrun, and what it never does.
//
// WHAT IS REAL: DurableRunRecorder, PlaybookRunRecordStore, RunOnBehalfOfResolver, RunInputContext. SUBSTITUTED at the boundaries only: the
// app-only Dataverse seam (row versions, a primary key that refuses a second row, hooks for a second writer) and the per-person access
// evaluator, which has its own tests. KEEP path: data-mutation (the run row's two writes and their races).

using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;
using Xunit;
using Store = Sprk.Bff.Api.Services.Ai.PlaybookRuns.PlaybookRunRecordStore;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.PlaybookRuns;

public sealed class DurableRunRecorderTests
{
    private static readonly Guid RunId = Guid.Parse("1a5e063a-0000-4000-8000-000000000001");
    private static readonly Guid Person = Guid.Parse("5a5e063a-0000-4000-8000-0000000000b0");
    private static readonly PlaybookRunRegarding Request = new("sprk_servicerequest", Guid.Parse("7a5e063a-0000-4000-8000-0000000000e0"));
    private static readonly Guid DocumentA = Guid.Parse("7a5e063a-0000-4000-8000-00000000000a");
    private static readonly Guid DocumentB = Guid.Parse("7a5e063a-0000-4000-8000-00000000000b");
    private static readonly DateTimeOffset Started = new(2026, 12, 31, 9, 0, 0, TimeSpan.Zero);

    // ---- Off ------------------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "063g off: with runs of the source not recorded, neither operation reads, writes or asks the resolver")]
    public async Task Off_NothingIsReadWrittenOrAsked()
    {
        var world = new World(on: false);

        await world.Recorder.RecordRunningAsync(Start());
        await world.Recorder.RecordEndAsync(End());

        world.Rows.Queries.Should().BeEmpty();
        world.Rows.Events.Should().BeEmpty();
        world.Asked.Should().BeEmpty();
    }

    // ---- The start --------------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "063g start: one create of a coded Running row regarding the record, naming the resolver's person at its scope; the scope is asked on the regarding and every document of that row")]
    public async Task Start_CreatesTheRow()
    {
        var world = new World();

        await world.Recorder.RecordRunningAsync(Start());

        world.Rows.Events.Should().Equal("create:sprk_playbookrun");
        var row = world.Run()!;
        row.GetAttributeValue<OptionSetValue>(Store.RunKindColumn).Value.Should().Be((int)PlaybookRunKind.Coded);
        row.GetAttributeValue<OptionSetValue>(Store.TriggerSourceColumn).Value.Should().Be((int)PlaybookRunTriggerSource.Intake);
        StateOf(row).Should().Be(PlaybookRunState.Running);
        row.GetAttributeValue<DateTime>(Store.StartedOnColumn).Should().Be(Started.UtcDateTime);
        row.Contains(Store.CompletedOnColumn).Should().BeFalse();
        row.Contains(Store.TriggeredByColumn).Should().BeFalse("no person started it");
        row.Contains(Store.PlaybookColumn).Should().BeFalse();
        row.GetAttributeValue<EntityReference>(Store.OnBehalfOfColumn).Id.Should().Be(Person);
        row.GetAttributeValue<string>(Store.RegardingEntityTypeColumn).Should().Be(Request.EntityLogicalName);
        row.GetAttributeValue<string>(Store.RegardingRecordIdColumn).Should().Be(Request.RecordId.ToString("D"));

        var input = RunInputContext.Read(InputOf(row));
        input.DocumentIds.Should().Equal(DocumentA, DocumentB);
        input.OnBehalfOfScope.Should().Be(RunOnBehalfOfScope.Full);
        input.Arguments.Keys.Should().Equal("requestType");
        world.Asked.Should().Equal(
            (Person, Request.EntityLogicalName, Request.RecordId), (Person, "sprk_document", DocumentA), (Person, "sprk_document", DocumentB));
    }

    [Theory(DisplayName = "063g start: a refused subject stores the person at status scope; no principal, a team, or a person who is not eligible names nobody at status scope")]
    [InlineData("refused-document", true)]
    [InlineData("no-principal", false)]
    [InlineData("team", false)]
    [InlineData("disabled", false)]
    public async Task Start_PersonAndScope_AreTheResolversAnswer(string kind, bool named)
    {
        var world = new World();
        world.Refused = kind == "refused-document" ? DocumentB : null;
        if (kind == "disabled")
        {
            world.SeedPerson(disabled: true);
        }

        await world.Recorder.RecordRunningAsync(Start() with
        {
            Principal = kind switch
            {
                "no-principal" => null,
                "team" => new EntityReference("team", Person),
                _ => new EntityReference("systemuser", Person),
            },
        });

        var row = world.Run()!;
        (row.GetAttributeValue<EntityReference>(Store.OnBehalfOfColumn)?.Id == Person).Should().Be(named);
        RunInputContext.Read(InputOf(row)).OnBehalfOfScope.Should().Be(RunOnBehalfOfScope.Status);
    }

    [Fact(DisplayName = "063g start, race: a row that appears after the decision and before the create stands as it is: nothing is written over it")]
    public async Task Start_RowAppearsBeforeTheCreate_Stands()
    {
        var world = new World();
        world.Rows.BeforeCreate = _ => world.SeedRun(PlaybookRunState.Completed, RunInputContext.Serialize([], null, onBehalfOfScope: RunOnBehalfOfScope.Status), person: null);

        await world.Recorder.RecordRunningAsync(Start());

        var row = world.Run()!;
        StateOf(row).Should().Be(PlaybookRunState.Completed);
        row.Contains(Store.OnBehalfOfColumn).Should().BeFalse();
        row.GetAttributeValue<long>(ContractRunDataverse.Version).Should().Be(1, "the row was not written");
        world.Log.Should().BeEmpty("a run that is recorded already is not a fault");
    }

    [Fact(DisplayName = "063g start repeated: a second start changes nothing, also when the resolver now answers differently")]
    public async Task Start_Repeated_ChangesNothing()
    {
        var world = new World { Refused = DocumentB };
        await world.Recorder.RecordRunningAsync(Start());
        var first = InputOf(world.Run()!);

        world.Refused = null;
        await world.Recorder.RecordRunningAsync(Start() with { StartedAt = Started.AddHours(1) });

        world.Rows.Events.Should().Equal("create:sprk_playbookrun");
        InputOf(world.Run()!).Should().Be(first).And.Contain("\"onBehalfOfScope\":\"status\"");
    }

    [Fact(DisplayName = "063g late start: a create that times out at the caller and lands after the end changes nothing; the ended row stands")]
    public async Task LateStart_AfterTheEnd_TheEndStands()
    {
        var world = new World();
        var release = new TaskCompletionSource();
        var landed = new TaskCompletionSource();
        world.Create = async entity =>
        {
            // The first create is under way when the caller's limit passes; Dataverse applies it later.
            world.Create = null;
            await release.Task;
            try
            {
                return await world.Rows.CreateAsync(entity);
            }
            finally
            {
                landed.SetResult();
            }
        };

        await world.Within(Store.WriteBudget, world.Recorder.RecordRunningAsync(Start()));
        world.Run().Should().BeNull();
        await world.Recorder.RecordEndAsync(End());
        var ended = world.Run()!;
        StateOf(ended).Should().Be(PlaybookRunState.Completed);

        release.SetResult();
        await landed.Task.WaitAsync(TimeSpan.FromSeconds(15));

        var after = world.Run()!;
        StateOf(after).Should().Be(PlaybookRunState.Completed);
        after.Contains(Store.OnBehalfOfColumn).Should().BeFalse("the row the end created names nobody, and the late start does not add a person");
        after.GetAttributeValue<long>(ContractRunDataverse.Version).Should().Be(ended.GetAttributeValue<long>(ContractRunDataverse.Version));
    }

    // ---- The end, on a row ------------------------------------------------------------------------------------------------------------

    [Theory(DisplayName = "063g end: on the recorded row, one conditional write of the status, the completion time and the code only; the person, the scope, the regarding, the documents and the start stay byte for byte")]
    [InlineData(PlaybookRunState.Completed, null)]
    [InlineData(PlaybookRunState.Failed, "intake.content_invalid")]
    [InlineData(PlaybookRunState.Cancelled, null)]
    public async Task End_WritesTheEndOnly(PlaybookRunState state, string? code)
    {
        var world = new World();
        await world.Recorder.RecordRunningAsync(Start());
        var before = world.Run()!;
        world.Asked.Clear();

        await world.Recorder.RecordEndAsync(End() with
        {
            State = state,
            ErrorCode = code,
            StartedAt = Started.AddHours(5),
            Regarding = new PlaybookRunRegarding("sprk_matter", Guid.NewGuid()),
        });

        world.Rows.Events.Should().Equal("create:sprk_playbookrun", "conditional-update:sprk_playbookrun");
        world.Rows.ConditionalUpdates.Single().Fields.Keys.Should().BeEquivalentTo(Store.StatusColumn, Store.CompletedOnColumn, Store.ErrorCodeColumn);
        var after = world.Run()!;
        StateOf(after).Should().Be(state);
        after.GetAttributeValue<DateTime>(Store.CompletedOnColumn).Should().Be(Started.AddMinutes(7).UtcDateTime);
        after.GetAttributeValue<string>(Store.ErrorCodeColumn).Should().Be(code);
        foreach (var column in before.Attributes.Keys.Except([Store.StatusColumn, ContractRunDataverse.Version]))
        {
            after[column].Should().Be(before[column], column);
        }

        InputOf(after).Should().Contain("\"onBehalfOfScope\":\"full\"");
        world.Asked.Should().BeEmpty("an end never decides the person or the scope again");
    }

    [Fact(DisplayName = "063g end, race: a row that changes between the read and the write is read again, and the end lands on the changed row")]
    public async Task End_RowChangesOnce_IsReadAgain()
    {
        var world = new World();
        await world.Recorder.RecordRunningAsync(Start());
        world.Rows.BeforeConditionalUpdate = (table, id) =>
        {
            world.Rows.BeforeConditionalUpdate = null;
            world.Rows.ChangeBehindTheBack(table, id, new() { [Store.SummaryColumn] = "another writer" });
        };

        await world.Recorder.RecordEndAsync(End());

        world.Rows.Events.Should().Equal("create:sprk_playbookrun", "conflict:sprk_playbookrun", "conditional-update:sprk_playbookrun");
        var row = world.Run()!;
        StateOf(row).Should().Be(PlaybookRunState.Completed);
        row.GetAttributeValue<string>(Store.SummaryColumn).Should().Be("another writer");
    }

    [Fact(DisplayName = "063g end, race: a row that changes before every write is given up after three tries, with nothing written and one log line")]
    public async Task End_RowKeepsChanging_Stops()
    {
        var world = new World();
        await world.Recorder.RecordRunningAsync(Start());
        world.Rows.BeforeConditionalUpdate = (table, id) => world.Rows.ChangeBehindTheBack(table, id, new() { [Store.SummaryColumn] = "another writer" });

        await world.Recorder.RecordEndAsync(End());

        world.Rows.Events.Count(e => e == "conflict:sprk_playbookrun").Should().Be(3);
        world.Rows.ConditionalUpdates.Should().BeEmpty();
        StateOf(world.Run()!).Should().Be(PlaybookRunState.Running);
        world.Log.Should().ContainSingle().Which.Should().Contain(DurableRunRecorder.EndNotRecordedOutcome).And.Contain(RunId.ToString("D"));
    }

    [Fact(DisplayName = "063g end after end: a later end replaces an earlier one, and the code of a replaced failure does not stay")]
    public async Task End_ReplacesAnEarlierEnd()
    {
        var world = new World();
        await world.Recorder.RecordRunningAsync(Start());
        await world.Recorder.RecordEndAsync(End() with { State = PlaybookRunState.Failed, ErrorCode = "intake.enqueue_failed" });

        await world.Recorder.RecordEndAsync(End() with { CompletedAt = Started.AddMinutes(9) });

        var row = world.Run()!;
        StateOf(row).Should().Be(PlaybookRunState.Completed);
        row.GetAttributeValue<DateTime>(Store.CompletedOnColumn).Should().Be(Started.AddMinutes(9).UtcDateTime);
        row.Contains(Store.ErrorCodeColumn).Should().BeFalse();
    }

    // ---- The end and the scope ----------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "063g scope: a document the record does not list takes the scope from full to status in the same write; every other character of the stored text stays")]
    public async Task End_UnlistedDocument_LowersTheScopeOnly()
    {
        // Spacing, an unknown member and an argument with the member's name: none of them is the scope, and none of them changes.
        var stored = $"{{ \"version\": 1, \"documentIds\":[\"{DocumentA:D}\"],\"note\":\"caf\u00e9 full\", "
            + "\"arguments\":{\"onBehalfOfScope\":\"full\"}, \"onBehalfOfScope\" : \"full\" , \"other\":[1, 2] }";
        var world = new World();
        world.SeedRun(PlaybookRunState.Running, stored, Person);

        await world.Recorder.RecordEndAsync(End() with { SubjectDocumentIds = [DocumentA, DocumentB] });

        world.Rows.ConditionalUpdates.Single().Fields.Keys.Should().BeEquivalentTo(
            Store.StatusColumn, Store.CompletedOnColumn, Store.ErrorCodeColumn, Store.InputContextColumn);
        var row = world.Run()!;
        InputOf(row).Should().Be(stored.Replace("\"onBehalfOfScope\" : \"full\"", "\"onBehalfOfScope\" : \"status\""));
        Store.OnBehalfOfScopeOf(row).Should().Be(RunOnBehalfOfScope.Status);
        row.GetAttributeValue<EntityReference>(Store.OnBehalfOfColumn).Id.Should().Be(Person);
    }

    [Theory(DisplayName = "063g scope: a status scope never rises, and a text that cannot be read is left as it is (it reads as status)")]
    [InlineData("{\"version\":1,\"documentIds\":[],\"onBehalfOfScope\":\"status\"}")]
    [InlineData("{\"version\":1,\"documentIds\":[]}")]
    [InlineData("{\"version\":1,\"documentIds\":[],\"onBehalfOfScope\":\"FULL\"}")]
    [InlineData("{\"version\":1,\"onBehalfOfScope\":\"full\"")]
    [InlineData("{\"version\":1,\"documentIds\":[\"not an id\"],\"onBehalfOfScope\":\"full\"}")]
    [InlineData("")]
    public async Task End_UnlistedDocument_NothingToLower_LeavesTheText(string stored)
    {
        var world = new World();
        world.SeedRun(PlaybookRunState.Running, stored, Person);

        await world.Recorder.RecordEndAsync(End() with { SubjectDocumentIds = [DocumentB] });

        world.Rows.ConditionalUpdates.Single().Fields.Should().NotContainKey(Store.InputContextColumn);
        var row = world.Run()!;
        StateOf(row).Should().Be(PlaybookRunState.Completed);
        InputOf(row).Should().Be(stored);
        Store.OnBehalfOfScopeOf(row).Should().Be(RunOnBehalfOfScope.Status);
    }

    [Fact(DisplayName = "063g scope: the documents are compared with the row as written under, so a list that shrank meanwhile still lowers the scope")]
    public async Task End_ScopeIsDecidedOnTheRowItWrites()
    {
        var world = new World();
        await world.Recorder.RecordRunningAsync(Start());
        world.Rows.BeforeConditionalUpdate = (table, id) =>
        {
            world.Rows.BeforeConditionalUpdate = null;
            world.Rows.ChangeBehindTheBack(
                table, id, new() { [Store.InputContextColumn] = RunInputContext.Serialize([DocumentA], null, onBehalfOfScope: RunOnBehalfOfScope.Full) });
        };

        await world.Recorder.RecordEndAsync(End());

        Store.OnBehalfOfScopeOf(world.Run()!).Should().Be(RunOnBehalfOfScope.Status);
    }

    // ---- The end, without a row ----------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "063g end without a row: the created row names nobody, at status scope, lists no documents, and is regarding the record the caller gave")]
    public async Task End_NoRow_CreatesOneThatNamesNobody()
    {
        var world = new World();

        await world.Recorder.RecordEndAsync(End() with { State = PlaybookRunState.Failed, ErrorCode = "intake.retries_exhausted" });

        world.Rows.Events.Should().Equal("create:sprk_playbookrun");
        var row = world.Run()!;
        StateOf(row).Should().Be(PlaybookRunState.Failed);
        row.GetAttributeValue<string>(Store.ErrorCodeColumn).Should().Be("intake.retries_exhausted");
        row.GetAttributeValue<DateTime>(Store.StartedOnColumn).Should().Be(Started.UtcDateTime);
        row.Contains(Store.OnBehalfOfColumn).Should().BeFalse();
        row.Contains(Store.TriggeredByColumn).Should().BeFalse();
        row.GetAttributeValue<string>(Store.RegardingRecordIdColumn).Should().Be(Request.RecordId.ToString("D"));
        var input = RunInputContext.Read(InputOf(row));
        input.DocumentIds.Should().BeEmpty();
        input.OnBehalfOfScope.Should().Be(RunOnBehalfOfScope.Status);
        world.Asked.Should().BeEmpty();
    }

    [Fact(DisplayName = "063g end without a row, race: a start that lands between the read and the create is read again, and the end is written on it with its person kept")]
    public async Task End_StartLandsBeforeTheCreate_EndsThatRow()
    {
        var world = new World();
        world.Rows.BeforeCreate = _ =>
        {
            world.Rows.BeforeCreate = null;
            world.SeedRun(
                PlaybookRunState.Running, RunInputContext.Serialize([DocumentA, DocumentB], null, onBehalfOfScope: RunOnBehalfOfScope.Full), Person);
        };

        await world.Recorder.RecordEndAsync(End());

        world.Rows.Events.Should().Equal("conditional-update:sprk_playbookrun");
        var row = world.Run()!;
        StateOf(row).Should().Be(PlaybookRunState.Completed);
        row.GetAttributeValue<EntityReference>(Store.OnBehalfOfColumn).Id.Should().Be(Person);
        Store.OnBehalfOfScopeOf(row).Should().Be(RunOnBehalfOfScope.Full);
    }

    [Theory(DisplayName = "063g end: a row that cannot be read is not a missing row: nothing is written")]
    [InlineData("fault")]
    [InlineData("no-answer")]
    public async Task End_UnreadableRow_WritesNothing(string kind)
    {
        var world = new World();
        world.Query = query => query.EntityName != Store.RunEntity
            ? null
            : kind == "fault" ? Task.FromException<EntityCollection>(new InvalidOperationException("SECRET-063g")) : Task.FromResult<EntityCollection>(null!);

        await world.Recorder.RecordEndAsync(End());

        world.Rows.Events.Should().BeEmpty();
        world.Run().Should().BeNull();
        world.Log.Should().ContainSingle().Which.Should().Contain(Store.WriteFailedOutcome).And.NotContain("SECRET");
    }

    [Fact(DisplayName = "063g end, only when recorded: with no row nothing is written; with one the end is")]
    public async Task End_OnlyWhenRecorded()
    {
        var world = new World();
        var end = End() with { State = PlaybookRunState.Failed, ErrorCode = "intake.ai_disabled", OnlyWhenRecorded = true };

        await world.Recorder.RecordEndAsync(end);
        world.Rows.Events.Should().BeEmpty();
        world.Log.Should().BeEmpty();

        await world.Recorder.RecordRunningAsync(Start());
        await world.Recorder.RecordEndAsync(end);
        StateOf(world.Run()!).Should().Be(PlaybookRunState.Failed);
    }

    // ---- Nothing comes out --------------------------------------------------------------------------------------------------------------

    [Theory(DisplayName = "063g fail-safe: a Dataverse call that throws never comes out of the recorder; the log has the outcome, the run id and the error type, never the text")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fault_StaysInside(bool end)
    {
        var world = new World { Create = _ => Task.FromException<Guid>(new InvalidOperationException("SECRET-063g row 'Falcon'")) };

        await (end ? world.Recorder.RecordEndAsync(End()) : world.Recorder.RecordRunningAsync(Start()));

        world.Run().Should().BeNull();
        world.Log.Should().ContainSingle().Which.Should().Contain(Store.WriteFailedOutcome).And.Contain(RunId.ToString("D"))
            .And.Contain(nameof(InvalidOperationException)).And.NotContain("SECRET").And.NotContain(Person.ToString("D"));
    }

    [Theory(DisplayName = "063g fail-safe: a Dataverse call that never answers, and ignores its token, is left after the recorder's own 5 s; no cancellation comes out")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Hang_EndsAtTheRecordersOwnLimit(bool end)
    {
        var world = new World { Create = _ => new TaskCompletionSource<Guid>().Task };

        await world.Within(Store.WriteBudget, end ? world.Recorder.RecordEndAsync(End()) : world.Recorder.RecordRunningAsync(Start()));

        world.Log.Should().ContainSingle().Which.Should().Contain(Store.WriteFailedOutcome).And.Contain(nameof(TimeoutException));
    }

    [Fact(DisplayName = "063g fail-safe: a cancellation thrown by the client (its own time limit) does not come out either")]
    public async Task ClientCancellation_StaysInside()
    {
        var world = new World { Create = _ => Task.FromException<Guid>(new TaskCanceledException("SECRET-063g")) };

        await world.Recorder.RecordRunningAsync(Start());

        world.Log.Should().ContainSingle().Which.Should().Contain(nameof(TaskCanceledException)).And.NotContain("SECRET");
    }

    [Theory(DisplayName = "063g input: no run id, no subject record, or a state that is not an end writes nothing and throws nothing")]
    [InlineData("start-no-run")]
    [InlineData("start-no-subject")]
    [InlineData("end-no-subject")]
    [InlineData("end-running")]
    public async Task WrongInput_WritesNothing(string kind)
    {
        var world = new World();

        await (kind switch
        {
            "start-no-run" => world.Recorder.RecordRunningAsync(Start() with { RunId = Guid.Empty }),
            "start-no-subject" => world.Recorder.RecordRunningAsync(Start() with { Regarding = new PlaybookRunRegarding("sprk_servicerequest", Guid.Empty) }),
            "end-no-subject" => world.Recorder.RecordEndAsync(End() with { Regarding = null! }),
            _ => world.Recorder.RecordEndAsync(End() with { State = PlaybookRunState.Running }),
        });

        world.Rows.Events.Should().BeEmpty();
        world.Asked.Should().BeEmpty();
        world.Log.Should().ContainSingle().Which.Should().Contain(Store.WriteFailedOutcome);
    }

    // ---- helpers --------------------------------------------------------------------------------------------------------------------------

    private static DurableRunStart Start() => new()
    {
        RunId = RunId,
        StartedAt = Started,
        TriggerSource = PlaybookRunTriggerSource.Intake,
        Principal = new EntityReference("systemuser", Person),
        Regarding = Request,
        DocumentIds = [DocumentA, DocumentB],
        Arguments = RunArguments.FromStringMap(new Dictionary<string, string> { ["requestType"] = "3" }),
    };

    private static DurableRunEnd End() => new()
    {
        RunId = RunId,
        TriggerSource = PlaybookRunTriggerSource.Intake,
        State = PlaybookRunState.Completed,
        CompletedAt = Started.AddMinutes(7),
        StartedAt = Started,
        Regarding = Request,
        SubjectDocumentIds = [DocumentA, DocumentB],
    };

    private static PlaybookRunState StateOf(Entity row) =>
        Enum.GetValues<PlaybookRunState>().Single(s => Store.ToRunOption(s) == row.GetAttributeValue<OptionSetValue>(Store.StatusColumn).Value);

    private static string? InputOf(Entity row) => row.GetAttributeValue<string>(Store.InputContextColumn);

    private sealed class World
    {
        private readonly FakeTimeProvider _time = new(Started.AddMinutes(7));

        public World(bool on = true)
        {
            SeedPerson(disabled: false);

            var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
            dataverse.Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
                .Returns((Entity e, CancellationToken ct) => Create is { } create ? create(e) : Rows.CreateAsync(e, ct));
            dataverse.Setup(d => d.UpsertAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
                .Returns((Entity e, CancellationToken ct) =>
                {
                    // The same second-writer hook as a create's, so an upsert would meet (and replace) the other writer's row.
                    Rows.BeforeCreate?.Invoke(e);
                    return Rows.UpsertAsync(e, ct);
                });
            dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression q, CancellationToken ct) => Query?.Invoke(q) ?? Rows.RetrieveMultipleAsync(q, ct));
            dataverse.Setup(d => d.UpdateIfRowVersionMatchesAsync(
                    It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string t, Guid id, string v, Dictionary<string, object> f, CancellationToken ct) => Rows.UpdateIfRowVersionMatchesAsync(t, id, v, f, ct));

            var access = new Mock<NotificationRecipientAccess>(MockBehavior.Strict, null!, null!, null!, null!, null!, null!, null!, null!);
            access.Setup(a => a.CheckReadAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((Guid user, string? table, Guid id, CancellationToken _) =>
                {
                    Asked.Add((user, table!, id));
                    return Task.FromResult((id == Refused ? NotificationRecipientDecision.Refused : NotificationRecipientDecision.Allowed, "test_reason"));
                });

            var store = new Store(dataverse.Object, Options.Create(new AnalysisOptions { SystemRunRecordsEnabled = on }), time: _time);
            Recorder = new DurableRunRecorder(store, new RunOnBehalfOfResolver(dataverse.Object, access.Object), new ListLogger(Log), _time);
        }

        public DurableRunRecorder Recorder { get; }

        public ContractRunDataverse Rows { get; } = new();

        public Func<Entity, Task<Guid>>? Create { get; set; }

        public Func<QueryExpression, Task<EntityCollection>?>? Query { get; set; }

        /// <summary>The one subject the person may not read.</summary>
        public Guid? Refused { get; set; }

        public List<(Guid User, string Table, Guid Id)> Asked { get; } = [];

        public List<string> Log { get; } = [];

        public Entity? Run() => Rows.Row(Store.RunEntity, RunId);

        public void SeedPerson(bool disabled) =>
            Rows.Seed(new Entity("systemuser", Person) { ["isdisabled"] = disabled, ["accessmode"] = new OptionSetValue(0) });

        public void SeedRun(PlaybookRunState state, string inputContext, Guid? person)
        {
            var row = new Entity(Store.RunEntity, RunId)
            {
                [Store.StatusColumn] = new OptionSetValue(Store.ToRunOption(state)),
                [Store.TriggerSourceColumn] = new OptionSetValue((int)PlaybookRunTriggerSource.Intake),
                [Store.InputContextColumn] = inputContext,
            };
            if (person is { } id)
            {
                row[Store.OnBehalfOfColumn] = new EntityReference("systemuser", id);
            }

            Rows.Seed(row);
        }

        /// <summary>Waits for a call that is held up, once the fake clock has passed <paramref name="limit"/>; not before.</summary>
        public async Task Within(TimeSpan limit, Task call)
        {
            await Task.Delay(50);
            _time.Advance(limit - TimeSpan.FromMilliseconds(1));
            call.IsCompleted.Should().BeFalse("the limit has not passed");
            _time.Advance(TimeSpan.FromMilliseconds(1));
            await call.WaitAsync(TimeSpan.FromSeconds(15));
        }
    }

    private sealed class ListLogger(List<string> entries) : ILogger<DurableRunRecorder>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (entries)
            {
                entries.Add(formatter(state, exception) + " " + exception);
            }
        }
    }
}
