using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Playbooks;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.PlaybookRuns;

/// <summary>
/// The engine-dispatch row of <see cref="PlaybookRunRecordStore"/> (specialist-legal-agents-contracts-r2 task 014 part B; conditions A-F of
/// spaarkeai-mcp-bff-api-r2 and consolidation-r1, notes/decisions.md 2026-12-08), over an in-memory Dataverse that models the row version.
/// </summary>
public sealed class EngineNodeRunStoreTests
{
    private const string Operation = "library-grid";
    private static readonly DateTimeOffset Started = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Ended = new(2026, 12, 8, 10, 5, 0, TimeSpan.Zero);

    private readonly ContractRunDataverse _dataverse = new();
    private readonly PlaybookRunRecordStore _store;

    public EngineNodeRunStoreTests()
    {
        _store = new PlaybookRunRecordStore(_dataverse);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The enum: Running is option 1, mapped explicitly everywhere
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Running_MapsToOption1_AndBack()
    {
        PlaybookRunRecordStore.ToNodeOption(PlaybookNodeRunOutcome.Running).Should().Be(1);
        PlaybookRunRecordStore.TryFromNodeOption(1).Should().Be(PlaybookNodeRunOutcome.Running);
    }

    [Fact]
    public void EveryOutcomeIsMappedExplicitly_AndRoundTrips_NoDefaultBranchFallThrough()
    {
        var expected = new Dictionary<PlaybookNodeRunOutcome, int>
        {
            [PlaybookNodeRunOutcome.Running] = 1,
            [PlaybookNodeRunOutcome.Completed] = 2,
            [PlaybookNodeRunOutcome.Failed] = 3,
            [PlaybookNodeRunOutcome.Skipped] = 4,
        };

        // A new member added to the enum without a mapping fails here (and ToNodeOption throws for it), instead of reaching a default branch.
        Enum.GetValues<PlaybookNodeRunOutcome>().Should().BeEquivalentTo(expected.Keys);
        foreach (var (outcome, option) in expected)
        {
            PlaybookRunRecordStore.ToNodeOption(outcome).Should().Be(option, outcome.ToString());
            PlaybookRunRecordStore.TryFromNodeOption(option).Should().Be(outcome);
        }

        PlaybookRunRecordStore.TryFromNodeOption(0).Should().BeNull("Pending is never written");
        PlaybookRunRecordStore.TryFromNodeOption(5).Should().BeNull();
        PlaybookRunRecordStore.TryFromNodeOption(null).Should().BeNull();
        var undefined = () => PlaybookRunRecordStore.ToNodeOption((PlaybookNodeRunOutcome)99);
        undefined.Should().Throw<ArgumentOutOfRangeException>();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The row name: one helper builds and parses it
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("library-grid", 1, "engine:library-grid@1")]
    [InlineData("markup", 12, "engine:markup@12")]
    [InlineData("review-segment", 1000, "engine:review-segment@1000")]
    public void Name_IsBuiltWithAnAsciiAt_AndParsedBack(string operation, int attempt, string expected)
    {
        var name = EngineNodeRunName.Build(operation, attempt);

        name.Should().Be(expected);
        name.Should().Contain("@").And.NotContain("⁠");
        EngineNodeRunName.TryParse(name, out var parsedOperation, out var parsedAttempt).Should().BeTrue();
        (parsedOperation, parsedAttempt).Should().Be((operation, attempt));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("engine:")]
    [InlineData("engine:markup")]
    [InlineData("engine:markup@")]
    [InlineData("engine:markup@0")]
    [InlineData("engine:markup@-1")]
    [InlineData("engine:markup@+1")]
    [InlineData("engine:markup@1 ")]
    [InlineData("engine:markup@01")]
    [InlineData("engine:Markup@1")]
    [InlineData("engine:mark up@1")]
    [InlineData("engine:markup@1@2")]
    [InlineData("engine:ma@rkup@1")]
    [InlineData("Engine:markup@1")]
    [InlineData("markup@1")]
    [InlineData("engine:markup＠" + "1")]
    public void Name_AnythingElseDoesNotParse(string? name)
    {
        EngineNodeRunName.TryParse(name, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void Name_BuildRefusesABadOperationOrAttempt()
    {
        ((Action)(() => EngineNodeRunName.Build("Mark Up", 1))).Should().Throw<ArgumentException>();
        ((Action)(() => EngineNodeRunName.Build("markup", 0))).Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData("engine:markup@1", false, true)]
    [InlineData("engine:library-grid@7", false, true)]
    [InlineData("engine:anything", false, true)]
    [InlineData("engine:markup@1", true, false)] // a row that has a playbook node is a real node, whatever it is called
    [InlineData("Extract parties", true, false)]
    [InlineData("Extract parties", false, false)]
    [InlineData(null, false, false)]
    [InlineData("position:msa.term@meets", false, true)] // task 020: a general review's position-outcome row is excluded by the same rule
    [InlineData("position:msa.term@meets", true, false)]
    [InlineData("engine:review-continued@1", false, true)] // task 020: the review's follow-up marker, an engine-named row
    [InlineData("Position: a node called like one", false, false)]
    [InlineData("change:c1@deviates", false, true)] // task 021: a redline summary's change row, excluded by the same rule
    [InlineData("change:end@3", false, true)] // task 021: its closing row
    [InlineData("change:c1@deviates", true, false)]
    [InlineData("Change: a node called like one", false, false)]
    public void TheOneExclusionRule_IsAContractAgentPrefixAndNoPlaybookNode(string? name, bool hasNode, bool excluded)
    {
        EngineNodeRunName.IsEngineRow(name, hasNode).Should().Be(excluded);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // CreateEngineDispatchRowAsync
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CreateEngineDispatchRow_WritesARunningRow_NamedBySequencedByAttempt_WithNoNodeAndNoAction()
    {
        var runId = _dataverse.SeedReviewRun();

        await _store.CreateEngineDispatchRowAsync(runId, Operation, 3, Started, CancellationToken.None);

        var row = _dataverse.NodeRows(runId).Should().ContainSingle().Which;
        row.GetAttributeValue<string>("sprk_name").Should().Be("engine:library-grid@3");
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(1);
        row.GetAttributeValue<int>("sprk_sequence").Should().Be(3, "Sequence is the attempt");
        row.GetAttributeValue<EntityReference>("sprk_playbookrunid").Id.Should().Be(runId);
        row.GetAttributeValue<DateTime>("sprk_startedon").Should().Be(Started.UtcDateTime);
        row.Contains("sprk_playbooknodeid").Should().BeFalse();
        row.Contains("sprk_analysisactionid").Should().BeFalse();
        row.Contains("sprk_completedon").Should().BeFalse("it has not completed");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // CompleteEngineNodeRunAsync
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Complete_ARunningRowOfARunningParent_BecomesCompleted_ThroughOneConditionalUpdate()
    {
        var (runId, rowId) = Dispatched();

        var result = await _store.CompleteEngineNodeRunAsync(runId, Operation, 1, PlaybookNodeRunOutcome.Completed, "ignored-on-success", Ended, CancellationToken.None);

        result.Should().Be(EngineNodeRunCompletion.Completed);
        var row = _dataverse.Row(ContractRunDataverse.NodeRunTable, rowId)!;
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(2);
        row.GetAttributeValue<DateTime>("sprk_completedon").Should().Be(Ended.UtcDateTime);
        row.GetAttributeValue<int>("sprk_durationms").Should().Be(5 * 60 * 1000);
        row.Contains("sprk_errormessage").Should().BeFalse("a completed row carries no code");
        var update = _dataverse.ConditionalUpdates.Should().ContainSingle().Which;
        update.Entity.Should().Be(ContractRunDataverse.NodeRunTable);
        update.Version.Should().Be("1", "the version read is the version checked");
        _dataverse.UnconditionalUpdates.Should().BeEmpty("never an unconditional write");
    }

    [Fact]
    public async Task Complete_Failed_StoresTheClosedCodeAndFailedStatus()
    {
        var (runId, rowId) = Dispatched();

        var result = await _store.CompleteEngineNodeRunAsync(runId, Operation, 1, PlaybookNodeRunOutcome.Failed, "input_invalid", Ended, CancellationToken.None);

        result.Should().Be(EngineNodeRunCompletion.Completed, "the row moved Running to its end state");
        var row = _dataverse.Row(ContractRunDataverse.NodeRunTable, rowId)!;
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3);
        row.GetAttributeValue<string>("sprk_errormessage").Should().Be("input_invalid");
    }

    [Theory]
    [InlineData(PlaybookNodeRunOutcome.Running)]
    [InlineData(PlaybookNodeRunOutcome.Skipped)]
    public async Task Complete_OnlyCompletedOrFailedIsAnEnd(PlaybookNodeRunOutcome outcome)
    {
        var (runId, _) = Dispatched();

        var act = () => _store.CompleteEngineNodeRunAsync(runId, Operation, 1, outcome, null, Ended, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
        _dataverse.ConditionalUpdates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Complete_ARowThatIsAlreadyTerminal_IsAlreadyTerminal_AndNothingIsWritten(int status)
    {
        var runId = _dataverse.SeedReviewRun();
        var rowId = _dataverse.SeedEngineRow(runId, "engine:library-grid@1", status);

        var result = await _store.CompleteEngineNodeRunAsync(runId, Operation, 1, PlaybookNodeRunOutcome.Completed, null, Ended, CancellationToken.None);

        result.Should().Be(EngineNodeRunCompletion.AlreadyTerminal);
        _dataverse.StatusOf(ContractRunDataverse.NodeRunTable, rowId).Should().Be(status, "a duplicate or late completion never changes a finished row");
        _dataverse.ConditionalUpdates.Should().BeEmpty();
        _dataverse.UnconditionalUpdates.Should().BeEmpty();
    }

    [Fact]
    public async Task Complete_WhenNoDispatchWasRecorded_IsNotFound()
    {
        var runId = _dataverse.SeedReviewRun();

        var result = await _store.CompleteEngineNodeRunAsync(runId, Operation, 1, PlaybookNodeRunOutcome.Completed, null, Ended, CancellationToken.None);

        result.Should().Be(EngineNodeRunCompletion.NotFound);
        _dataverse.ConditionalUpdates.Should().BeEmpty();
    }

    [Fact]
    public async Task Complete_AnotherAttemptOrAnotherOperation_IsNotThisDispatch()
    {
        var (runId, rowId) = Dispatched(attempt: 2);

        (await _store.CompleteEngineNodeRunAsync(runId, Operation, 1, PlaybookNodeRunOutcome.Completed, null, Ended, CancellationToken.None))
            .Should().Be(EngineNodeRunCompletion.NotFound);
        (await _store.CompleteEngineNodeRunAsync(runId, "markup", 2, PlaybookNodeRunOutcome.Completed, null, Ended, CancellationToken.None))
            .Should().Be(EngineNodeRunCompletion.NotFound);

        _dataverse.StatusOf(ContractRunDataverse.NodeRunTable, rowId).Should().Be(1);
    }

    [Fact]
    public async Task Complete_NeverLooksUpByNameAlone_ASameNamedRowOfAnotherRunIsIgnored()
    {
        var mine = _dataverse.SeedReviewRun();
        var other = _dataverse.SeedReviewRun();
        var othersRow = _dataverse.SeedEngineRow(other, "engine:library-grid@1");

        var result = await _store.CompleteEngineNodeRunAsync(mine, Operation, 1, PlaybookNodeRunOutcome.Completed, null, Ended, CancellationToken.None);

        result.Should().Be(EngineNodeRunCompletion.NotFound);
        _dataverse.StatusOf(ContractRunDataverse.NodeRunTable, othersRow).Should().Be(1, "another run's row is untouched");
        _dataverse.ConditionalUpdates.Should().BeEmpty();
        _dataverse.Queries.Where(q => q.EntityName == ContractRunDataverse.NodeRunTable).Should().OnlyContain(
            q => q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_playbookrunid") && q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_name"),
            "every lookup of a dispatch row names the run AND the name");
    }

    [Fact]
    public async Task Complete_LooksTheRunningRowUpInItsOwnQuery_ByRunIdNameAndStatus_AndReadsTheVersion()
    {
        var (runId, _) = Dispatched();

        await _store.CompleteEngineNodeRunAsync(runId, Operation, 1, PlaybookNodeRunOutcome.Completed, null, Ended, CancellationToken.None);

        var nodeQueries = _dataverse.Queries.Where(q => q.EntityName == ContractRunDataverse.NodeRunTable).ToList();
        nodeQueries.Should().HaveCount(1);
        nodeQueries[0].Criteria.Conditions.Select(c => c.AttributeName).Should().BeEquivalentTo("sprk_playbookrunid", "sprk_name", "sprk_status");
        nodeQueries[0].ColumnSet.Columns.Should().Contain("versionnumber");
        _dataverse.Queries.Where(q => q.EntityName == ContractRunDataverse.RunTable).Should().ContainSingle("the parent is read by its own query")
            .Which.ColumnSet.Columns.Should().Contain("versionnumber");
    }

    [Theory]
    [InlineData(0)] // Pending
    [InlineData(2)] // Completed
    [InlineData(3)] // Failed
    [InlineData(4)] // Cancelled
    public async Task Complete_WhenTheParentIsNoLongerRunning_TheRowIsMarkedFailed_NeverCompleted(int parentState)
    {
        var runId = _dataverse.SeedReviewRun(state: parentState);
        var rowId = _dataverse.SeedEngineRow(runId, "engine:library-grid@1");

        var result = await _store.CompleteEngineNodeRunAsync(runId, Operation, 1, PlaybookNodeRunOutcome.Completed, null, Ended, CancellationToken.None);

        result.Should().Be(EngineNodeRunCompletion.ParentNotRunning);
        var row = _dataverse.Row(ContractRunDataverse.NodeRunTable, rowId)!;
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3, "Failed, never Completed");
        row.GetAttributeValue<string>("sprk_errormessage").Should().Be(PlaybookRunRecordStore.ParentNotRunningCode);
        _dataverse.StatusOf(ContractRunDataverse.RunTable, runId).Should().Be(parentState, "the parent run is not touched");
    }

    [Fact]
    public async Task Complete_WhenTheParentRowIsGone_IsParentNotRunning()
    {
        var runId = Guid.NewGuid();
        var rowId = _dataverse.SeedEngineRow(runId, "engine:library-grid@1");

        var result = await _store.CompleteEngineNodeRunAsync(runId, Operation, 1, PlaybookNodeRunOutcome.Completed, null, Ended, CancellationToken.None);

        result.Should().Be(EngineNodeRunCompletion.ParentNotRunning);
        _dataverse.StatusOf(ContractRunDataverse.NodeRunTable, rowId).Should().Be(3);
    }

    [Fact]
    public async Task Complete_LosingTheRowVersionRace_IsAlreadyTerminal_WithNoSecondWriteAndNoException()
    {
        var (runId, rowId) = Dispatched();
        _dataverse.BeforeConditionalUpdate = (entity, id) =>
        {
            // Another completion wins between this one's read and its write.
            _dataverse.BeforeConditionalUpdate = null;
            _dataverse.ChangeBehindTheBack(entity, id, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(2) });
        };

        var result = await _store.CompleteEngineNodeRunAsync(runId, Operation, 1, PlaybookNodeRunOutcome.Failed, "contract_error", Ended, CancellationToken.None);

        result.Should().Be(EngineNodeRunCompletion.AlreadyTerminal);
        _dataverse.StatusOf(ContractRunDataverse.NodeRunTable, rowId).Should().Be(2, "the winner's state stands");
        _dataverse.ConditionalUpdates.Should().BeEmpty("the loser wrote nothing");
        _dataverse.Events.Should().Contain("conflict:sprk_playbooknoderun");
    }

    [Fact]
    public async Task Complete_TwoConcurrentCompletions_ExactlyOneCompletes_TheOtherIsAlreadyTerminal()
    {
        var (runId, rowId) = Dispatched();
        EngineNodeRunCompletion? nested = null;
        _dataverse.BeforeConditionalUpdate = (_, _) =>
        {
            // The second completion runs entirely between the first one's read and its write, and wins.
            _dataverse.BeforeConditionalUpdate = null;
            nested = _store.CompleteEngineNodeRunAsync(runId, Operation, 1, PlaybookNodeRunOutcome.Completed, null, Ended, CancellationToken.None).GetAwaiter().GetResult();
        };

        var first = await _store.CompleteEngineNodeRunAsync(runId, Operation, 1, PlaybookNodeRunOutcome.Completed, null, Ended, CancellationToken.None);

        nested.Should().Be(EngineNodeRunCompletion.Completed);
        first.Should().Be(EngineNodeRunCompletion.AlreadyTerminal);
        _dataverse.ConditionalUpdates.Should().ContainSingle("exactly one write");
        _dataverse.StatusOf(ContractRunDataverse.NodeRunTable, rowId).Should().Be(2);
    }

    [Fact]
    public async Task Complete_ManyParallelCompletions_ExactlyOneWins()
    {
        var (runId, rowId) = Dispatched();

        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(
            () => _store.CompleteEngineNodeRunAsync(runId, Operation, 1, PlaybookNodeRunOutcome.Completed, null, Ended, CancellationToken.None))));

        results.Count(r => r == EngineNodeRunCompletion.Completed).Should().Be(1);
        results.Count(r => r == EngineNodeRunCompletion.AlreadyTerminal).Should().Be(15);
        _dataverse.ConditionalUpdates.Should().ContainSingle();
        _dataverse.StatusOf(ContractRunDataverse.NodeRunTable, rowId).Should().Be(2);
    }

    [Fact]
    public async Task Complete_ARowReadWithoutAVersion_IsRefused_NotWrittenUnconditionally()
    {
        var runId = _dataverse.SeedReviewRun();
        _dataverse.SeedEngineRow(runId, "engine:markup@1");
        var store = new PlaybookRunRecordStore(new NoVersionDataverse(_dataverse));

        var act = () => store.CompleteEngineNodeRunAsync(runId, "markup", 1, PlaybookNodeRunOutcome.Completed, null, Ended, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*row version*");
        _dataverse.ConditionalUpdates.Should().BeEmpty();
        _dataverse.UnconditionalUpdates.Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // GetReviewRunHeaderAsync / FailRunIfRunningAsync
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ReviewRunHeader_IsReturnedOnlyForAReviewRunWithAKnownState()
    {
        var review = _dataverse.SeedReviewRun(state: 1);
        var plain = _dataverse.SeedPlainRun();
        var intakeJob = Guid.NewGuid();
        _dataverse.Seed(new Entity("sprk_processingjob", intakeJob));
        var unknownState = _dataverse.SeedReviewRun(state: 9);

        (await _store.GetReviewRunHeaderAsync(review, Ended, CancellationToken.None)).Should().Be(new ReviewRunHeader(review, PlaybookRunState.Running));
        (await _store.GetReviewRunHeaderAsync(plain, Ended, CancellationToken.None)).Should().BeNull("no review ref: not a contract review run");
        (await _store.GetReviewRunHeaderAsync(intakeJob, Ended, CancellationToken.None)).Should().BeNull("an intake processing job id is no run row");
        (await _store.GetReviewRunHeaderAsync(Guid.NewGuid(), Ended, CancellationToken.None)).Should().BeNull();
        (await _store.GetReviewRunHeaderAsync(unknownState, Ended, CancellationToken.None)).Should().BeNull("fail closed on a state this code does not know");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // F2: the 60-minute staleness rule (#3178, StoredRunStaleness) applies to the run the dispatch row belongs to
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ReviewRunHeader_AFreshRunningRun_IsRunning_AndAStaleOneIsNot()
    {
        var fresh = _dataverse.SeedReviewRun(modifiedOn: Ended.UtcDateTime.AddMinutes(-59));
        var stale = _dataverse.SeedReviewRun(modifiedOn: Ended.UtcDateTime.AddMinutes(-61));
        var staleByStart = _dataverse.SeedReviewRun(startedOn: Ended.UtcDateTime.AddHours(-3));

        (await _store.GetReviewRunHeaderAsync(fresh, Ended, CancellationToken.None))!.State.Should().Be(PlaybookRunState.Running);
        (await _store.GetReviewRunHeaderAsync(stale, Ended, CancellationToken.None))!.State.Should().NotBe(PlaybookRunState.Running, "no activity within the stale limit: the run was lost");
        (await _store.GetReviewRunHeaderAsync(staleByStart, Ended, CancellationToken.None))!.State.Should().NotBe(PlaybookRunState.Running);
    }

    [Fact]
    public async Task Complete_AFreshRunningParent_Completes_AStaleRunningParent_IsParentNotRunning_AndTheRowIsMarkedFailed()
    {
        var fresh = _dataverse.SeedReviewRun(modifiedOn: Ended.UtcDateTime.AddMinutes(-10));
        var freshRow = _dataverse.SeedEngineRow(fresh, "engine:library-grid@1");
        var stale = _dataverse.SeedReviewRun(modifiedOn: Ended.UtcDateTime.AddMinutes(-120));
        var staleRow = _dataverse.SeedEngineRow(stale, "engine:library-grid@1");

        (await _store.CompleteEngineNodeRunAsync(fresh, Operation, 1, PlaybookNodeRunOutcome.Completed, null, Ended, CancellationToken.None))
            .Should().Be(EngineNodeRunCompletion.Completed);
        (await _store.CompleteEngineNodeRunAsync(stale, Operation, 1, PlaybookNodeRunOutcome.Completed, null, Ended, CancellationToken.None))
            .Should().Be(EngineNodeRunCompletion.ParentNotRunning);

        _dataverse.StatusOf(ContractRunDataverse.NodeRunTable, freshRow).Should().Be(2);
        _dataverse.StatusOf(ContractRunDataverse.NodeRunTable, staleRow).Should().Be(3, "Failed, never Completed");
        _dataverse.Row(ContractRunDataverse.NodeRunTable, staleRow)!.GetAttributeValue<string>("sprk_errormessage").Should().Be(PlaybookRunRecordStore.ParentNotRunningCode);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // F1: one row per dispatch
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void RowId_IsDeterministic_PerRunAndName_AndAValidVersion5Guid()
    {
        var run = Guid.NewGuid();

        EngineNodeRunName.RowId(run, "engine:markup@1").Should().Be(EngineNodeRunName.RowId(run, "engine:markup@1"));
        EngineNodeRunName.RowId(run, "engine:markup@1").Should().NotBe(EngineNodeRunName.RowId(run, "engine:markup@2"));
        EngineNodeRunName.RowId(run, "engine:markup@1").Should().NotBe(EngineNodeRunName.RowId(Guid.NewGuid(), "engine:markup@1"));
        EngineNodeRunName.RowId(run, "engine:markup@1").ToString("D")[14].Should().Be('5', "UUID version 5 layout");
    }

    [Fact]
    public async Task CreateEngineDispatchRow_Twice_LeavesExactlyOneRow_TheSecondFindsItRunning()
    {
        var runId = _dataverse.SeedReviewRun();

        var first = await _store.CreateEngineDispatchRowAsync(runId, Operation, 1, Started, CancellationToken.None);
        var second = await _store.CreateEngineDispatchRowAsync(runId, Operation, 1, Started, CancellationToken.None);

        first.Should().Be(EngineDispatchRow.Created);
        second.Should().Be(EngineDispatchRow.AlreadyRunning);
        _dataverse.NodeRows(runId).Should().ContainSingle().Which.Id.Should().Be(EngineNodeRunName.RowId(runId, "engine:library-grid@1"));
        _dataverse.Created.Should().ContainSingle();
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task CreateEngineDispatchRow_ForAnEndedAttempt_CreatesNothing_AndSaysSo(int status)
    {
        var runId = _dataverse.SeedReviewRun();
        _dataverse.SeedEngineRow(runId, "engine:library-grid@1", status);

        var result = await _store.CreateEngineDispatchRowAsync(runId, Operation, 1, Started, CancellationToken.None);

        result.Should().Be(EngineDispatchRow.AlreadyEnded);
        _dataverse.Created.Should().BeEmpty();
        _dataverse.NodeRows(runId).Should().ContainSingle();
    }

    [Fact]
    public async Task CreateEngineDispatchRow_WhenAConcurrentCreateWins_ReadsItAgain_AndAppliesTheSameRules()
    {
        var runId = _dataverse.SeedReviewRun();
        // Another dispatch creates the row between this one's lookup and its create: the create then fails on the id.
        _dataverse.FailCreateWhen = e =>
        {
            _dataverse.FailCreateWhen = null;
            _dataverse.Seed(new Entity(ContractRunDataverse.NodeRunTable, e.Id)
            {
                ["sprk_name"] = "engine:library-grid@1",
                ["sprk_playbookrunid"] = new EntityReference(ContractRunDataverse.RunTable, runId),
                ["sprk_status"] = new OptionSetValue(1),
            });
            return false; // the real create now meets the existing id and throws
        };

        var result = await _store.CreateEngineDispatchRowAsync(runId, Operation, 1, Started, CancellationToken.None);

        result.Should().Be(EngineDispatchRow.AlreadyRunning);
        _dataverse.NodeRows(runId).Should().ContainSingle();
    }

    [Fact]
    public async Task CreateEngineDispatchRow_WhenTheCreateFailsAndNoRowIsThere_Throws()
    {
        var runId = _dataverse.SeedReviewRun();
        _dataverse.FailCreateWhen = _ => true;

        var act = () => _store.CreateEngineDispatchRowAsync(runId, Operation, 1, Started, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task GetEngineRowState_ReturnsTheOutcomeAndTheStoredCode_ByRunIdAndName()
    {
        var (runId, _) = Dispatched();
        var other = _dataverse.SeedReviewRun();
        _dataverse.SeedEngineRow(other, "engine:library-grid@1", status: 2);
        await _store.CompleteEngineNodeRunAsync(runId, Operation, 1, PlaybookNodeRunOutcome.Failed, "contract_error", Ended, CancellationToken.None);

        (await _store.GetEngineRowStateAsync(runId, Operation, 1, CancellationToken.None)).Should().Be(new EngineRowState(PlaybookNodeRunOutcome.Failed, "contract_error"));
        (await _store.GetEngineRowStateAsync(runId, Operation, 2, CancellationToken.None)).Should().BeNull();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // F3a: FailRunIfRunning retries a lost race while the run is still Running
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task FailRunIfRunning_ALostRaceThatLeavesTheRunRunning_IsReadAgainAndRetried_ThenWrites()
    {
        var runId = _dataverse.SeedReviewRun();
        var lost = 0;
        _dataverse.BeforeConditionalUpdate = (entity, id) =>
        {
            if (lost++ < 2)
            {
                // an unrelated writer touches the row (a new version) but leaves it Running
                _dataverse.ChangeBehindTheBack(entity, id, new Dictionary<string, object> { ["sprk_errormessage"] = "x" });
            }
        };

        (await _store.FailRunIfRunningAsync(runId, "DEPENDENCY_UNAVAILABLE", Ended, CancellationToken.None)).Should().BeTrue("the third attempt wrote it");

        _dataverse.StatusOf(ContractRunDataverse.RunTable, runId).Should().Be(3);
        _dataverse.ConditionalUpdates.Should().ContainSingle();
        _dataverse.Events.Count(e => e == "conflict:sprk_playbookrun").Should().Be(2);
    }

    [Fact]
    public async Task FailRunIfRunning_WhenEveryAttemptLosesWhileStillRunning_Throws_SoTheCallerRetries()
    {
        var runId = _dataverse.SeedReviewRun();
        _dataverse.BeforeConditionalUpdate = (entity, id) =>
            _dataverse.ChangeBehindTheBack(entity, id, new Dictionary<string, object> { ["sprk_errormessage"] = "x" });

        var act = () => _store.FailRunIfRunningAsync(runId, "DEPENDENCY_UNAVAILABLE", Ended, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        _dataverse.StatusOf(ContractRunDataverse.RunTable, runId).Should().Be(1);
        _dataverse.Events.Count(e => e == "conflict:sprk_playbookrun").Should().Be(3, "three attempts, no more");
    }

    [Fact]
    public async Task FailRunIfRunning_WritesStatusTimeAndCodeOnly_AndOnlyWhileRunning()
    {
        var runId = _dataverse.SeedReviewRun();
        var done = _dataverse.SeedReviewRun(state: 2);

        (await _store.FailRunIfRunningAsync(runId, "DEPENDENCY_UNAVAILABLE", Ended, CancellationToken.None)).Should().BeTrue();
        (await _store.FailRunIfRunningAsync(done, "DEPENDENCY_UNAVAILABLE", Ended, CancellationToken.None)).Should().BeFalse();

        var row = _dataverse.Row(ContractRunDataverse.RunTable, runId)!;
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3);
        row.GetAttributeValue<string>("sprk_errorcode").Should().Be("DEPENDENCY_UNAVAILABLE");
        row.GetAttributeValue<DateTime>("sprk_completedon").Should().Be(Ended.UtcDateTime);
        row.GetAttributeValue<string>("sprk_reviewref").Should().StartWith("spk-rv-", "the rest of the row is left as it is");
        _dataverse.StatusOf(ContractRunDataverse.RunTable, done).Should().Be(2);
        _dataverse.UnconditionalUpdates.Should().BeEmpty();
    }

    [Fact]
    public async Task FailRunIfRunning_LosingARace_WritesNothing()
    {
        var runId = _dataverse.SeedReviewRun();
        _dataverse.BeforeConditionalUpdate = (entity, id) =>
        {
            _dataverse.BeforeConditionalUpdate = null;
            _dataverse.ChangeBehindTheBack(entity, id, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(2) });
        };

        (await _store.FailRunIfRunningAsync(runId, "DEPENDENCY_UNAVAILABLE", Ended, CancellationToken.None)).Should().BeFalse();

        _dataverse.StatusOf(ContractRunDataverse.RunTable, runId).Should().Be(2);
        _dataverse.ConditionalUpdates.Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Stored-run reads are byte-identical with and without engine rows
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(2)] // Completed
    [InlineData(1)] // Running (a lost or stale run reads timed out; engine rows must not change that)
    [InlineData(3)] // Failed
    [InlineData(4)] // Cancelled
    public Task StoredRunReads_AreByteIdentical_WithEngineRowsInEveryState_RestStatusDetailAndMcpGetRun(int parentState) =>
        AssertStoredRunReadsAreByteIdenticalAsync(parentState, (withRows, runId, late) =>
        {
            // engine rows in EVERY state, in both parents' tables: Running, Completed, Failed, Skipped and Pending; and at attempts that sort
            // before, between and after the real nodes, with the latest start time of the run (it would change last-activity and staleness).
            withRows.SeedEngineRow(runId, "engine:review-segment@1", status: 1, sequence: 1, startedOn: late);
            withRows.SeedEngineRow(runId, "engine:markup@2", status: 2, sequence: 2, startedOn: late);
            withRows.SeedEngineRow(runId, "engine:library-grid@1", status: 3, sequence: 3, startedOn: late);
            withRows.SeedEngineRow(runId, "engine:library-grid@2", status: 4, sequence: 99, startedOn: late);
            withRows.SeedEngineRow(runId, "engine:markup@3", status: 0, sequence: 100, startedOn: late);
        });

    /// <summary>
    /// Task 020, the must-fire control of the one exclusion rule: a playbook run that carries a general review's position-outcome rows (and its
    /// follow-up marker) in every state reads byte-identical to the same run without them, through the node view, the REST status and detail, the
    /// metrics, the staleness rule and the MCP get-run tool. Fails if <see cref="EngineNodeRunName.IsEngineRow"/> stops covering the
    /// <c>position:</c> prefix.
    /// </summary>
    [Theory]
    [InlineData(2)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    public Task StoredRunReads_AreByteIdentical_WithPositionOutcomeRowsAndTheFollowUpMarker_RestStatusDetailAndMcpGetRun(int parentState) =>
        AssertStoredRunReadsAreByteIdenticalAsync(parentState, (withRows, runId, late) =>
        {
            withRows.SeedEngineRow(runId, PositionOutcomeRowName.Build("msa.term", "meets"), status: 2, sequence: 1, startedOn: late);
            withRows.SeedEngineRow(runId, PositionOutcomeRowName.Build("msa.liability", "deviates_edited"), status: 2, sequence: 2, startedOn: late);
            withRows.SeedEngineRow(runId, PositionOutcomeRowName.Build("msa.indemnity", "meets_clause_absent"), status: 2, sequence: 99, startedOn: late);
            withRows.SeedEngineRow(runId, "engine:review-continued@1", status: 2, sequence: 100, startedOn: late);
        });

    /// <summary>
    /// Task 021, the must-fire control of the one exclusion rule for the redline summary's rows: a playbook run that carries <c>change:</c> rows and the closing row
    /// in every state reads byte-identical to the same run without them, through the same reads as the position-outcome control above. Fails if
    /// <see cref="EngineNodeRunName.IsEngineRow"/> stops covering the <c>change:</c> prefix.
    /// </summary>
    [Theory]
    [InlineData(2)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    public Task StoredRunReads_AreByteIdentical_WithRedlineChangeRows_RestStatusDetailAndMcpGetRun(int parentState) =>
        AssertStoredRunReadsAreByteIdenticalAsync(parentState, (withRows, runId, late) =>
        {
            withRows.SeedEngineRow(runId, RedlineChangeRowName.Build("c1", "deviates"), status: 2, sequence: 1, startedOn: late);
            withRows.SeedEngineRow(runId, RedlineChangeRowName.Build("c2", "no_position"), status: 2, sequence: 2, startedOn: late);
            withRows.SeedEngineRow(runId, RedlineChangeRowName.BuildEnd(2), status: 2, sequence: 99, startedOn: late);
        });

    [Fact]
    public async Task StoredRunReads_AChangeNamedRowThatHasAPlaybookNode_IsNotExcluded()
    {
        var oid = Guid.NewGuid();
        var runId = Guid.NewGuid();
        SeedPlaybookRun(_dataverse, runId, oid);
        var nodeId = Guid.NewGuid();
        _dataverse.Seed(new Entity(ContractRunDataverse.NodeRunTable, Guid.NewGuid())
        {
            ["sprk_name"] = "change:c1@deviates",
            ["sprk_playbookrunid"] = new EntityReference(ContractRunDataverse.RunTable, runId),
            ["sprk_playbooknodeid"] = new EntityReference("sprk_playbooknode", nodeId),
            ["sprk_status"] = new OptionSetValue(2),
            ["sprk_sequence"] = 7,
        });

        var run = await _store.GetOwnedRunAsync(runId, CallerOf(oid), CancellationToken.None);

        run!.Nodes.Should().Contain(n => n.NodeId == nodeId, "a row of a real playbook node is never excluded, whatever it is called");
    }

    [Fact]
    public async Task StoredRunReads_APositionNamedRowThatHasAPlaybookNode_IsNotExcluded()
    {
        var oid = Guid.NewGuid();
        var runId = Guid.NewGuid();
        SeedPlaybookRun(_dataverse, runId, oid);
        var nodeId = Guid.NewGuid();
        _dataverse.Seed(new Entity(ContractRunDataverse.NodeRunTable, Guid.NewGuid())
        {
            ["sprk_name"] = "position:msa.term@meets",
            ["sprk_playbookrunid"] = new EntityReference(ContractRunDataverse.RunTable, runId),
            ["sprk_playbooknodeid"] = new EntityReference("sprk_playbooknode", nodeId),
            ["sprk_status"] = new OptionSetValue(2),
            ["sprk_sequence"] = 7,
        });

        var run = await _store.GetOwnedRunAsync(runId, CallerOf(oid), CancellationToken.None);

        run!.Nodes.Should().Contain(n => n.NodeId == nodeId, "a row of a real playbook node is never excluded, whatever it is called");
    }

    private static async Task AssertStoredRunReadsAreByteIdenticalAsync(int parentState, Action<ContractRunDataverse, Guid, DateTime> seedExtraRows)
    {
        var oid = Guid.NewGuid();
        var runId = Guid.NewGuid();
        var plain = new ContractRunDataverse();
        SeedPlaybookRun(plain, runId, oid, parentState);
        var withEngineRows = new ContractRunDataverse();
        SeedPlaybookRun(withEngineRows, runId, oid, parentState);
        var late = new DateTime(2026, 12, 8, 23, 0, 0, DateTimeKind.Utc);
        seedExtraRows(withEngineRows, runId, late);

        var a = await new PlaybookRunRecordStore(plain).GetOwnedRunAsync(runId, CallerOf(oid), CancellationToken.None);
        var b = await new PlaybookRunRecordStore(withEngineRows).GetOwnedRunAsync(runId, CallerOf(oid), CancellationToken.None);

        a.Should().NotBeNull();
        b.Should().NotBeNull();
        b!.Nodes.Should().BeEquivalentTo(a!.Nodes, o => o.WithStrictOrdering(), "no engine row enters the node view");
        b.LastActivityAt.Should().Be(a.LastActivityAt, "no engine row changes the staleness rule's last activity");
        var now = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

        // REST status and detail
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        JsonSerializer.Serialize(b.ToStatus(now), json).Should().Be(JsonSerializer.Serialize(a.ToStatus(now), json));
        JsonSerializer.Serialize(b.ToDetail(now), json).Should().Be(JsonSerializer.Serialize(a.ToDetail(now), json));
        b.ToStatus(now).CurrentNodeId.Should().Be(a.ToStatus(now).CurrentNodeId);
        b.GetMetrics(now).Should().BeEquivalentTo(a.GetMetrics(now));
        b.AsTimedOutIfStale(now, TimeSpan.FromMinutes(60))?.State.Should().Be(a.AsTimedOutIfStale(now, TimeSpan.FromMinutes(60))?.State);

        // The MCP get-run tool's output (a pure function of the view the status read yields)
        var viewA = ViewOf(a.ToStatus(now));
        var viewB = ViewOf(b.ToStatus(now));
        JsonSerializer.Serialize(GetPlaybookRunTool.StatusResult(viewB, now), json)
            .Should().Be(JsonSerializer.Serialize(GetPlaybookRunTool.StatusResult(viewA, now), json));
    }

    [Fact]
    public async Task StoredRunReads_AForeignRunningRow_StaysIgnored_AsBefore()
    {
        var oid = Guid.NewGuid();
        var runId = Guid.NewGuid();
        SeedPlaybookRun(_dataverse, runId, oid);
        var before = await _store.GetOwnedRunAsync(runId, CallerOf(oid), CancellationToken.None);
        // A row with status Running that is NOT an engine row (no engine: name): ignored exactly as before the enum had Running.
        _dataverse.Seed(new Entity(ContractRunDataverse.NodeRunTable, Guid.NewGuid())
        {
            ["sprk_name"] = "Some node",
            ["sprk_playbookrunid"] = new EntityReference(ContractRunDataverse.RunTable, runId),
            ["sprk_playbooknodeid"] = new EntityReference("sprk_playbooknode", Guid.NewGuid()),
            ["sprk_status"] = new OptionSetValue(1),
            ["sprk_sequence"] = 50,
        });

        var after = await _store.GetOwnedRunAsync(runId, CallerOf(oid), CancellationToken.None);

        after!.Nodes.Should().BeEquivalentTo(before!.Nodes, o => o.WithStrictOrdering());
    }

    [Fact]
    public async Task StoredRunReads_ARealNodeNamedLikeAnEngineRow_IsNotExcluded_BecauseItHasANode()
    {
        var oid = Guid.NewGuid();
        var runId = Guid.NewGuid();
        SeedPlaybookRun(_dataverse, runId, oid);
        var nodeId = Guid.NewGuid();
        _dataverse.Seed(new Entity(ContractRunDataverse.NodeRunTable, Guid.NewGuid())
        {
            ["sprk_name"] = "engine:markup@1",
            ["sprk_playbookrunid"] = new EntityReference(ContractRunDataverse.RunTable, runId),
            ["sprk_playbooknodeid"] = new EntityReference("sprk_playbooknode", nodeId),
            ["sprk_status"] = new OptionSetValue(2),
            ["sprk_sequence"] = 7,
        });

        var run = await _store.GetOwnedRunAsync(runId, CallerOf(oid), CancellationToken.None);

        run!.Nodes.Should().Contain(n => n.NodeId == nodeId && n.Name == "engine:markup@1");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------------------------------------

    private (Guid RunId, Guid RowId) Dispatched(int attempt = 1)
    {
        var runId = _dataverse.SeedReviewRun();
        return (runId, _dataverse.SeedEngineRow(runId, $"engine:{Operation}@{attempt}", sequence: attempt));
    }

    /// <summary>A completed engine playbook run with two nodes and its starter, readable by <c>GetOwnedRunAsync</c>.</summary>
    private static void SeedPlaybookRun(ContractRunDataverse dataverse, Guid runId, Guid oid, int state = 2)
    {
        var userId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        dataverse.Seed(new Entity("systemuser", userId) { ["azureactivedirectoryobjectid"] = oid });
        dataverse.Seed(new Entity(ContractRunDataverse.RunTable, runId)
        {
            ["sprk_playbookid"] = new EntityReference("sprk_analysisplaybook", Guid.Parse("11111111-1111-1111-1111-111111111111")),
            ["sprk_status"] = new OptionSetValue(state),
            ["sprk_startedon"] = new DateTime(2026, 12, 8, 9, 0, 0, DateTimeKind.Utc),
            ["sprk_completedon"] = new DateTime(2026, 12, 8, 9, 30, 0, DateTimeKind.Utc),
            ["sprk_triggeredby"] = new EntityReference("systemuser", userId),
            ["sprk_inputcontextjson"] = "{\"documentIds\":[]}",
        });
        for (var i = 1; i <= 2; i++)
        {
            dataverse.Seed(new Entity(ContractRunDataverse.NodeRunTable, Guid.Parse($"33333333-3333-3333-3333-00000000000{i}"))
            {
                ["sprk_name"] = $"Node {i}",
                ["sprk_playbookrunid"] = new EntityReference(ContractRunDataverse.RunTable, runId),
                ["sprk_playbooknodeid"] = new EntityReference("sprk_playbooknode", Guid.Parse($"00000000-0000-0000-0000-00000000000{i}")),
                ["sprk_status"] = new OptionSetValue(2),
                ["sprk_sequence"] = i,
                ["sprk_startedon"] = new DateTime(2026, 12, 8, 9, 5 * i, 0, DateTimeKind.Utc),
                ["sprk_completedon"] = new DateTime(2026, 12, 8, 9, 5 * i + 1, 0, DateTimeKind.Utc),
                ["sprk_tokensin"] = 10 * i,
                ["sprk_tokensout"] = 5 * i,
            });
        }
    }

    private static PlaybookRunView ViewOf(PlaybookRunStatus status) =>
        new(
            status.RunId,
            status.PlaybookId,
            status.State switch
            {
                PlaybookRunState.Completed => PlaybookRunPhase.Completed,
                PlaybookRunState.Failed => PlaybookRunPhase.Failed,
                PlaybookRunState.Cancelled => PlaybookRunPhase.Cancelled,
                _ => PlaybookRunPhase.Running,
            },
            status.State == PlaybookRunState.Completed ? 100 : null,
            status.Metrics?.CompletedNodes ?? 0,
            status.Metrics?.FailedNodes ?? 0,
            status.Metrics?.SkippedNodes ?? 0,
            ReasonCode: null,
            status.StartedAt,
            status.CompletedAt,
            FromDurableRecord: true,
            FailureCategory: status.FailureCategory);

    /// <summary>Hands out rows with the row version dropped (a read that did not carry it).</summary>
    private sealed class NoVersionDataverse(ContractRunDataverse inner) : Spaarke.Dataverse.IGenericEntityService
    {
        public async Task<EntityCollection> RetrieveMultipleAsync(Microsoft.Xrm.Sdk.Query.QueryExpression query, CancellationToken ct = default)
        {
            var rows = await inner.RetrieveMultipleAsync(query, ct);
            foreach (var row in rows.Entities)
            {
                row.Attributes.Remove("versionnumber");
            }

            return rows;
        }

        public Task UpdateIfRowVersionMatchesAsync(string entityLogicalName, Guid id, string rowVersion, Dictionary<string, object> fields, CancellationToken ct = default) =>
            inner.UpdateIfRowVersionMatchesAsync(entityLogicalName, id, rowVersion, fields, ct);

        public Task UpdateAsync(string entityLogicalName, Guid id, Dictionary<string, object> fields, CancellationToken ct = default) => inner.UpdateAsync(entityLogicalName, id, fields, ct);
        public Task<Guid> CreateAsync(Entity entity, CancellationToken ct = default) => inner.CreateAsync(entity, ct);
        public Task<(Guid Id, bool Created)> UpsertAsync(Entity entity, CancellationToken ct = default) => inner.UpsertAsync(entity, ct);
        public Task<Entity> RetrieveAsync(string entityLogicalName, Guid id, string[] columns, CancellationToken ct = default) => throw new NotImplementedException();
        public Task BulkUpdateAsync(string entityLogicalName, List<(Guid id, Dictionary<string, object> fields)> updates, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Entity> RetrieveByAlternateKeyAsync(string entityLogicalName, KeyAttributeCollection alternateKeyValues, string[]? columns = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<string> GetEntitySetNameAsync(string entityLogicalName, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Spaarke.Dataverse.LookupNavigationMetadata> GetLookupNavigationAsync(string childEntityLogicalName, string relationshipSchemaName, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<string> GetCollectionNavigationAsync(string parentEntityLogicalName, string relationshipSchemaName, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EntityCollection> RetrieveMultipleAsync(Microsoft.Xrm.Sdk.Query.FetchExpression fetch, CancellationToken ct = default) => throw new NotImplementedException();
        public Task DeleteAsync(string entityLogicalName, Guid id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task AssociateAsync(string entityLogicalName, Guid entityId, string relationshipName, IEnumerable<EntityReference> relatedEntities, CancellationToken ct = default) => throw new NotImplementedException();
    }

    // The owner reads take the caller's principal (consolidation-r1 task 031, #4086); the store reads its `oid` claim.
    private static ClaimsPrincipal CallerOf(Guid oid) => new(new ClaimsIdentity([new Claim("oid", oid.ToString("D"))], "Test"));
}
