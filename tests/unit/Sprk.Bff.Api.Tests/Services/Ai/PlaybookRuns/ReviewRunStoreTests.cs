using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.PlaybookRuns;

/// <summary>
/// The general contract review's use of <see cref="PlaybookRunRecordStore"/> (specialist-legal-agents-contracts-r2 task 020): the run's context for the
/// completion, the conditional touch and end (K2: a Cancelled, ended or stale run is never moved), the idempotent position-outcome rows, and the owner read.
/// An in-memory Dataverse that models the row version, the owner join and the <c>isdisabled</c> filter (<see cref="ContractRunDataverse"/>).
/// </summary>
public sealed class ReviewRunStoreTests
{
    private const string RunTable = ContractRunDataverse.RunTable;
    private const string NodeTable = ContractRunDataverse.NodeRunTable;
    private const string Hash = "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private static readonly Guid Owner = Guid.Parse("21000000-0000-4000-8000-00000000000a");
    private static readonly Guid OwnerOid = Guid.Parse("11000000-0000-4000-8000-00000000000a");
    private static readonly Guid Other = Guid.Parse("21000000-0000-4000-8000-00000000000b");
    private static readonly Guid OtherOid = Guid.Parse("11000000-0000-4000-8000-00000000000b");

    private readonly ContractRunDataverse _dataverse = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero));
    private readonly PlaybookRunRecordStore _store;
    private readonly ReviewIdentityService _identity;

    public ReviewRunStoreTests()
    {
        _store = new PlaybookRunRecordStore(_dataverse);
        _identity = new ReviewIdentityService(_store, NullLogger<ReviewIdentityService>.Instance, _time);
        _dataverse.AddUser(Owner, OwnerOid);
        _dataverse.AddUser(Other, OtherOid);
    }

    private async Task<Guid> StartReviewAsync(Guid? by = null, string? type = "msa", string? side = "customer", string? hash = Hash)
    {
        var issue = await _identity.IssueAsync(
            new ReviewRunStart { TriggeredBy = by ?? Owner, ReviewType = type, ReviewSide = side, ProfileHash = hash }, CancellationToken.None);
        issue.IsIssued.Should().BeTrue();
        return issue.Identity!.RunId;
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The row name of an outcome
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("msa.term", "meets")]
    [InlineData("nda.non-solicit", "deviates_edited")]
    [InlineData("dpa.subprocessors", "meets_clause_absent")]
    public void TheOutcomeRowName_RoundTrips_AndIsHiddenByTheOneExclusionRule(string topic, string outcome)
    {
        var name = PositionOutcomeRowName.Build(topic, outcome);

        name.Should().Be($"position:{topic}@{outcome}");
        PositionOutcomeRowName.TryParse(name, out var parsedTopic, out var parsedOutcome).Should().BeTrue();
        (parsedTopic, parsedOutcome).Should().Be((topic, outcome));
        EngineNodeRunName.TryParse(name, out _, out _).Should().BeFalse("a position row is not an engine dispatch row");
        EngineNodeRunName.IsEngineRow(name, hasPlaybookNode: false).Should().BeTrue("the one exclusion rule hides a position row from a playbook run's node view");
        EngineNodeRunName.IsEngineRow(name, hasPlaybookNode: true).Should().BeFalse("a row of a real playbook node is never excluded, whatever it is called");
    }

    [Theory]
    [InlineData("MSA.term", "meets")]
    [InlineData("msa.term\n", "meets")]
    [InlineData("msa.term", "Meets")]
    [InlineData("msa.term", "meets\n")]
    [InlineData("msa term", "meets")]
    [InlineData("", "meets")]
    [InlineData("msa.term", "")]
    public void TheOutcomeRowName_RefusesAnythingThatIsNotATopicAndAClosedShapeCode(string topic, string outcome)
    {
        var act = () => PositionOutcomeRowName.Build(topic, outcome);

        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("engine:review-segment@1")]
    [InlineData("position:")]
    [InlineData("position:msa.term")]
    [InlineData("position:@meets")]
    [InlineData("position:msa.term@Meets")]
    [InlineData(null)]
    public void TheOutcomeRowName_ReadsOnlyWhatItWrote(string? name)
    {
        PositionOutcomeRowName.TryParse(name, out _, out _).Should().BeFalse();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The run's context
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ReadReviewRunContext_ReturnsTheStarter_TheRecordedProfileHash_AndTheTypeAndSide()
    {
        var runId = await StartReviewAsync(type: "services", side: "provider");

        var context = await _store.ReadReviewRunContextAsync(runId, _time.GetUtcNow(), CancellationToken.None);

        context.Should().NotBeNull();
        context!.State.Should().Be(PlaybookRunState.Running);
        context.StartedBy.Should().Be(Owner);
        context.ProfileHash.Should().Be(Hash);
        context.ReviewType.Should().Be("services");
        context.ReviewSide.Should().Be("provider");
    }

    [Fact]
    public async Task ReadReviewRunContext_ForAReviewThatNamesNoTypeOrSide_HasNone_SoItIsNotAGeneralReview()
    {
        var runId = await StartReviewAsync(type: null, side: null);

        var context = await _store.ReadReviewRunContextAsync(runId, _time.GetUtcNow(), CancellationToken.None);

        context.Should().NotBeNull();
        context!.ReviewType.Should().BeNull();
        context.ReviewSide.Should().BeNull();
    }

    [Fact]
    public async Task ReadReviewRunContext_ForARunWithNoReviewRefOrNoRow_IsNull()
    {
        var plain = _dataverse.SeedPlainRun();

        (await _store.ReadReviewRunContextAsync(plain, _time.GetUtcNow(), CancellationToken.None)).Should().BeNull();
        (await _store.ReadReviewRunContextAsync(Guid.NewGuid(), _time.GetUtcNow(), CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task ReadReviewRunContext_ForAStaleRunningRun_ReadsFailed()
    {
        var runId = await StartReviewAsync();
        _time.Advance(PlaybookRunLimits.StaleRunningAfter + TimeSpan.FromMinutes(1));
        _dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object>
        {
            ["modifiedon"] = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc),
            ["sprk_startedon"] = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc),
        });

        var context = await _store.ReadReviewRunContextAsync(runId, _time.GetUtcNow(), CancellationToken.None);

        context!.State.Should().Be(PlaybookRunState.Failed);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The touch and the end: conditional on Running, status columns only
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Touch_OfARunningRun_WritesTheStatusOnly_UnderTheRowVersionRead()
    {
        var runId = await StartReviewAsync();
        var before = _dataverse.VersionOf(RunTable, runId);

        var touched = await _store.TouchRunIfRunningAsync(runId, _time.GetUtcNow(), CancellationToken.None);

        touched.Should().BeTrue();
        _dataverse.VersionOf(RunTable, runId).Should().BeGreaterThan(before, "the write moves the row's version, which moves modifiedon on Dataverse");
        var write = _dataverse.ConditionalUpdates.Single(u => u.Entity == RunTable);
        write.Fields.Keys.Should().BeEquivalentTo(["sprk_status"], "no new column, no other column");
        ((OptionSetValue)write.Fields["sprk_status"]).Value.Should().Be(1);
        _dataverse.UnconditionalUpdates.Should().BeEmpty("the touch is never an unconditional write");
        _dataverse.StatusOf(RunTable, runId).Should().Be(1);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Touch_AndEnd_OfARunThatIsNotRunning_WriteNothing_ANeverMovesItBack_K2(int state)
    {
        var runId = _dataverse.SeedReviewRun(state: state);
        var updates = _dataverse.ConditionalUpdates.Count;

        var touched = await _store.TouchRunIfRunningAsync(runId, _time.GetUtcNow(), CancellationToken.None);
        var ended = await _store.CompleteRunIfRunningAsync(runId, _time.GetUtcNow(), CancellationToken.None);
        var failed = await _store.FailRunIfRunningAsync(runId, "internal_error", _time.GetUtcNow(), CancellationToken.None);

        touched.Should().BeFalse();
        ended.Should().BeFalse();
        failed.Should().BeFalse();
        _dataverse.ConditionalUpdates.Count.Should().Be(updates);
        _dataverse.UnconditionalUpdates.Should().BeEmpty();
        _dataverse.StatusOf(RunTable, runId).Should().Be(state);
    }

    [Fact]
    public async Task Touch_AndEnd_OfAStaleRunningRun_AreRefused_TheRunReadsFailedNotCompleted()
    {
        var runId = await StartReviewAsync();
        _time.Advance(PlaybookRunLimits.StaleRunningAfter + TimeSpan.FromMinutes(1));
        _dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object>
        {
            ["modifiedon"] = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc),
            ["sprk_startedon"] = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc),
        });

        (await _store.TouchRunIfRunningAsync(runId, _time.GetUtcNow(), CancellationToken.None)).Should().BeFalse();
        (await _store.CompleteRunIfRunningAsync(runId, _time.GetUtcNow(), CancellationToken.None)).Should().BeFalse();

        _dataverse.StatusOf(RunTable, runId).Should().Be(1, "nothing was written; the stale rule reads it as timed out");
    }

    [Fact]
    public async Task Complete_OfARunningRun_WritesStatusAndCompletedOnOnly()
    {
        var runId = await StartReviewAsync();
        var at = _time.GetUtcNow().AddMinutes(2);

        var ended = await _store.CompleteRunIfRunningAsync(runId, at, CancellationToken.None);

        ended.Should().BeTrue();
        var write = _dataverse.ConditionalUpdates.Single(u => u.Entity == RunTable);
        write.Fields.Keys.Should().BeEquivalentTo(["sprk_status", "sprk_completedon"]);
        ((OptionSetValue)write.Fields["sprk_status"]).Value.Should().Be(2);
        _dataverse.StatusOf(RunTable, runId).Should().Be(2);
    }

    [Fact]
    public async Task Complete_WhenACancelLandsInTheWindowOfTheWrite_LosesTheRace_AndTheRunStaysCancelled_K2()
    {
        var runId = await StartReviewAsync();
        _dataverse.BeforeConditionalUpdate = (entity, id) =>
        {
            if (entity == RunTable)
            {
                _dataverse.BeforeConditionalUpdate = null;
                _dataverse.ChangeBehindTheBack(RunTable, id, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(4) });
            }
        };

        var ended = await _store.CompleteRunIfRunningAsync(runId, _time.GetUtcNow(), CancellationToken.None);

        ended.Should().BeFalse("the re-read after the lost race sees Cancelled");
        _dataverse.StatusOf(RunTable, runId).Should().Be(4);
    }

    [Fact]
    public async Task Complete_WhenAnUnrelatedWriterKeepsWinningTheRace_ThrowsSoTheDeliveryIsRetried_NotSilentlyDropped()
    {
        var runId = await StartReviewAsync();
        _dataverse.BeforeConditionalUpdate = (entity, id) =>
        {
            if (entity == RunTable)
            {
                // A writer that changes a column other than the status, every time.
                _dataverse.ChangeBehindTheBack(RunTable, id, new Dictionary<string, object> { ["sprk_correlationid"] = Guid.NewGuid().ToString("D") });
            }
        };

        var act = () => _store.CompleteRunIfRunningAsync(runId, _time.GetUtcNow(), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        _dataverse.StatusOf(RunTable, runId).Should().Be(1);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The outcome rows
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task RecordPositionOutcomes_WritesOneRowPerTopic_InOrder_WithDerivedIds_OnExistingColumns()
    {
        var runId = await StartReviewAsync();
        StoredPositionOutcome[] outcomes = [new("msa.term", "meets"), new("msa.liability", "deviates_edited"), new("msa.indemnity", "meets_clause_absent")];

        await _store.RecordPositionOutcomesAsync(runId, outcomes, _time.GetUtcNow(), CancellationToken.None);

        var rows = _dataverse.NodeRows(runId).OrderBy(r => r.GetAttributeValue<int>("sprk_sequence")).ToList();
        rows.Select(r => r.GetAttributeValue<string>("sprk_name")).Should().Equal(
            "position:msa.term@meets", "position:msa.liability@deviates_edited", "position:msa.indemnity@meets_clause_absent");
        rows.Select(r => r.GetAttributeValue<int>("sprk_sequence")).Should().Equal(1, 2, 3);
        rows.Select(r => r.Id).Should().Equal(outcomes.Select(o => PositionOutcomeRowName.RowId(runId, o.TopicId)));
        rows.SelectMany(r => r.Attributes.Keys).Distinct().Should().BeSubsetOf(
            ["sprk_name", "sprk_playbookrunid", "sprk_status", "sprk_sequence", "sprk_startedon", "sprk_completedon", "versionnumber"],
            "only columns the node-run table already has");
    }

    [Fact]
    public async Task RecordPositionOutcomes_Repeated_CreatesNothingTwice_AndAPartlyWrittenSetIsFinished()
    {
        var runId = await StartReviewAsync();
        StoredPositionOutcome[] outcomes = [new("msa.term", "meets"), new("msa.liability", "deviates_edited"), new("msa.indemnity", "meets")];
        var created = 0;
        _dataverse.FailCreateWhen = e => e.LogicalName == NodeTable && ++created == 2;

        var act = () => _store.RecordPositionOutcomesAsync(runId, outcomes, _time.GetUtcNow(), CancellationToken.None);
        await act.Should().ThrowAsync<InvalidOperationException>();
        _dataverse.NodeRows(runId).Should().HaveCount(1, "the first row was written before the fault");
        _dataverse.FailCreateWhen = null;

        await _store.RecordPositionOutcomesAsync(runId, outcomes, _time.GetUtcNow(), CancellationToken.None);
        await _store.RecordPositionOutcomesAsync(runId, outcomes, _time.GetUtcNow(), CancellationToken.None);

        _dataverse.NodeRows(runId).Should().HaveCount(3);
        _dataverse.NodeRows(runId).Select(r => r.GetAttributeValue<string>("sprk_name")).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task RecordPositionOutcomes_FirstOutcomeForATopicWins_ALaterDifferentOneIsNotRecorded()
    {
        var runId = await StartReviewAsync();
        await _store.RecordPositionOutcomesAsync(runId, [new("msa.term", "meets")], _time.GetUtcNow(), CancellationToken.None);

        await _store.RecordPositionOutcomesAsync(runId, [new("msa.term", "deviates_edited")], _time.GetUtcNow(), CancellationToken.None);

        _dataverse.NodeRows(runId).Select(r => r.GetAttributeValue<string>("sprk_name")).Should().Equal("position:msa.term@meets");
    }

    // ---- Task 020: the outcome rows are conditional on the run still reading Running, as the touch and the end are ----

    [Fact]
    public async Task RecordPositionOutcomes_ForARunningRun_ReturnsTrue_MustNotFire()
    {
        var runId = await StartReviewAsync();

        var recorded = await _store.RecordPositionOutcomesAsync(runId, [new("msa.term", "meets")], _time.GetUtcNow(), CancellationToken.None);

        recorded.Should().BeTrue();
        _dataverse.NodeRows(runId).Should().HaveCount(1);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task RecordPositionOutcomes_ForARunThatIsNotRunning_WritesNothing_ReturnsFalse_MustFire(int state)
    {
        var runId = await StartReviewAsync();
        _dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(state) });

        var recorded = await _store.RecordPositionOutcomesAsync(
            runId, [new("msa.term", "meets"), new("msa.liability", "deviates_edited")], _time.GetUtcNow(), CancellationToken.None);

        recorded.Should().BeFalse();
        _dataverse.NodeRows(runId).Should().BeEmpty("no outcome row is created for a run that is Completed, Failed or Cancelled");
        _dataverse.Created.Should().NotContain(e => e.LogicalName == NodeTable);
    }

    [Fact]
    public async Task RecordPositionOutcomes_WhenACancelLandsBeforeTheOutcomeWrite_WritesNothing_AndLeavesTheCancel()
    {
        var runId = await StartReviewAsync();
        (await _store.TouchRunIfRunningAsync(runId, _time.GetUtcNow(), CancellationToken.None)).Should().BeTrue("the run is Running when the model call starts");
        // The cancel lands during the model call: after the touch, before the outcome write.
        _dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(4) });

        var recorded = await _store.RecordPositionOutcomesAsync(runId, [new("msa.term", "meets")], _time.GetUtcNow(), CancellationToken.None);

        recorded.Should().BeFalse();
        _dataverse.NodeRows(runId).Should().BeEmpty();
        _dataverse.StatusOf(RunTable, runId).Should().Be(4, "nothing moved the cancelled run");
    }

    [Fact]
    public async Task RecordPositionOutcomes_ForAStaleRunningRun_WritesNothing()
    {
        var runId = await StartReviewAsync();
        _time.Advance(PlaybookRunLimits.StaleRunningAfter + TimeSpan.FromMinutes(1));
        _dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object>
        {
            ["modifiedon"] = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc),
            ["sprk_startedon"] = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc),
        });

        var recorded = await _store.RecordPositionOutcomesAsync(runId, [new("msa.term", "meets")], _time.GetUtcNow(), CancellationToken.None);

        recorded.Should().BeFalse("the stale rule reads the run as timed out: it is not Running");
        _dataverse.NodeRows(runId).Should().BeEmpty();
    }

    [Fact]
    public async Task RecordPositionOutcomes_ForARunThatIsGone_WritesNothing()
    {
        var recorded = await _store.RecordPositionOutcomesAsync(Guid.NewGuid(), [new("msa.term", "meets")], _time.GetUtcNow(), CancellationToken.None);

        recorded.Should().BeFalse();
        _dataverse.Created.Should().NotContain(e => e.LogicalName == NodeTable);
    }

    [Fact]
    public async Task RecordPositionOutcomes_ARedeliveryAfterTheRunEnded_CreatesNothingMore_AndReturnsFalse()
    {
        var runId = await StartReviewAsync();
        StoredPositionOutcome[] outcomes = [new("msa.term", "meets"), new("msa.liability", "deviates_edited")];
        (await _store.RecordPositionOutcomesAsync(runId, outcomes, _time.GetUtcNow(), CancellationToken.None)).Should().BeTrue();
        (await _store.CompleteRunIfRunningAsync(runId, _time.GetUtcNow(), CancellationToken.None)).Should().BeTrue();
        var created = _dataverse.Created.Count;

        var again = await _store.RecordPositionOutcomesAsync(runId, outcomes, _time.GetUtcNow(), CancellationToken.None);

        again.Should().BeFalse("the run has ended: the first delivery's rows stand and nothing is written again");
        _dataverse.Created.Count.Should().Be(created);
    }

    [Fact]
    public void TheOutcomeRowId_DerivesFromTheRunAndTheTopicOnly_NeverTheOutcome()
    {
        var runId = Guid.NewGuid();

        PositionOutcomeRowName.RowId(runId, "msa.term").Should().Be(PositionOutcomeRowName.RowId(runId, "msa.term"));
        PositionOutcomeRowName.RowId(runId, "msa.term").Should().NotBe(PositionOutcomeRowName.RowId(runId, "msa.liability"));
        PositionOutcomeRowName.RowId(runId, "msa.term").Should().NotBe(PositionOutcomeRowName.RowId(Guid.NewGuid(), "msa.term"));
        PositionOutcomeRowName.RowId(runId, "msa.term").Should().NotBe(
            EngineNodeRunName.RowId(runId, PositionOutcomeRowName.Build("msa.term", "meets")), "the old, outcome-keyed id is not used");
        var bad = () => PositionOutcomeRowName.RowId(runId, "not a topic");
        bad.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task RecordPositionOutcomes_TwoDeliveriesThatBothPassedThePreRead_LeaveExactlyOneOutcomePerTopic()
    {
        // F1: delivery A and delivery B both read "no rows", then write DIFFERENT outcomes for the same topics. For msa.term and
        // msa.indemnity B's create lands first, so A's create meets the existing id; msa.liability is A's alone. Before the fix the
        // row id carried the outcome, so the two creates never collided and the topic got two rows.
        var runId = await StartReviewAsync();
        StoredPositionOutcome[] deliveryA = [new("msa.term", "meets"), new("msa.liability", "deviates_edited"), new("msa.indemnity", "meets")];
        StoredPositionOutcome[] deliveryB = [new("msa.term", "deviates_refused"), new("msa.liability", "meets"), new("msa.indemnity", "deviates_edited")];
        var rivalTopics = new HashSet<string>(["msa.term", "msa.indemnity"]);
        var inRival = false;
        _dataverse.BeforeCreate = created =>
        {
            if (inRival || created.LogicalName != NodeTable
                || !PositionOutcomeRowName.TryParse(created.GetAttributeValue<string>("sprk_name"), out var topic, out _)
                || !rivalTopics.Contains(topic))
            {
                return;
            }

            inRival = true;
            try
            {
                var rival = deliveryB.Single(o => o.TopicId == topic);
                _store.RecordPositionOutcomesAsync(runId, [rival], _time.GetUtcNow(), CancellationToken.None).GetAwaiter().GetResult();
            }
            finally
            {
                inRival = false;
            }
        };

        var act = () => _store.RecordPositionOutcomesAsync(runId, deliveryA, _time.GetUtcNow(), CancellationToken.None);
        await act.Should().NotThrowAsync("a collision means the topic is already recorded: the first outcome wins and nothing is retried");

        var names = _dataverse.NodeRows(runId).Select(r => r.GetAttributeValue<string>("sprk_name")).ToList();
        names.Should().BeEquivalentTo(
            ["position:msa.term@deviates_refused", "position:msa.liability@deviates_edited", "position:msa.indemnity@deviates_edited"]);
        _dataverse.NodeRows(runId).Select(r => r.Id).Should().OnlyHaveUniqueItems();

        // The status read: the count is the number of positions in force, one outcome per topic.
        await _store.CompleteRunIfRunningAsync(runId, _time.GetUtcNow(), CancellationToken.None);
        var detail = await _store.GetOwnedReviewRunDetailAsync(runId, OwnerOid.ToString("D"), _time.GetUtcNow(), CancellationToken.None);
        detail!.Outcomes.Should().HaveCount(3);
        detail.Outcomes.Select(o => o.TopicId).Should().BeEquivalentTo(["msa.term", "msa.liability", "msa.indemnity"]);
        detail.Outcomes.Select(o => o.TopicId).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task RecordPositionOutcomes_ACreateThatFailsForAnyOtherReason_IsStillThrown_SoTheCallerRetries()
    {
        var runId = await StartReviewAsync();
        _dataverse.FailCreateWhen = e => e.LogicalName == NodeTable;

        var act = () => _store.RecordPositionOutcomesAsync(runId, [new("msa.term", "meets")], _time.GetUtcNow(), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>("no row exists for the topic, so this is not a collision");
        _dataverse.NodeRows(runId).Should().BeEmpty();
    }

    [Fact]
    public async Task GetOwnedReviewRunDetail_WhenATopicHasTwoRows_ReturnsTheFirstCreatedOne_AndEveryTopicOnce()
    {
        // Defence in depth: rows an older writer left (outcome-keyed ids, one topic twice) still read as one outcome per topic.
        var runId = await StartReviewAsync();
        SeedOutcomeRow(runId, "position:msa.term@meets", sequence: 1, createdOn: new DateTime(2026, 12, 8, 10, 0, 5, DateTimeKind.Utc));
        SeedOutcomeRow(runId, "position:msa.term@deviates_edited", sequence: 1, createdOn: new DateTime(2026, 12, 8, 10, 0, 1, DateTimeKind.Utc));
        SeedOutcomeRow(runId, "position:msa.liability@meets", sequence: 2, createdOn: new DateTime(2026, 12, 8, 10, 0, 2, DateTimeKind.Utc));
        SeedOutcomeRow(runId, "position:msa.liability@deviates_refused", sequence: 2, createdOn: new DateTime(2026, 12, 8, 10, 0, 9, DateTimeKind.Utc));
        await _store.CompleteRunIfRunningAsync(runId, _time.GetUtcNow(), CancellationToken.None);

        var detail = await _store.GetOwnedReviewRunDetailAsync(runId, OwnerOid.ToString("D"), _time.GetUtcNow(), CancellationToken.None);

        detail!.Outcomes.Should().Equal(new StoredPositionOutcome("msa.term", "deviates_edited"), new StoredPositionOutcome("msa.liability", "meets"));
    }

    private void SeedOutcomeRow(Guid runId, string name, int sequence, DateTime createdOn) =>
        _dataverse.Seed(new Entity(NodeTable, Guid.NewGuid())
        {
            ["sprk_name"] = name,
            ["sprk_playbookrunid"] = new EntityReference(RunTable, runId),
            ["sprk_status"] = new OptionSetValue(3),
            ["sprk_sequence"] = sequence,
            ["createdon"] = createdOn,
        });

    [Fact]
    public async Task RecordPositionOutcomes_TwoOutcomesForOneTopic_OrNoRun_OrABadCode_AreRefused_NothingWritten()
    {
        var runId = await StartReviewAsync();

        var duplicate = () => _store.RecordPositionOutcomesAsync(runId, [new("msa.term", "meets"), new("msa.term", "meets")], _time.GetUtcNow(), CancellationToken.None);
        var noRun = () => _store.RecordPositionOutcomesAsync(Guid.Empty, [new("msa.term", "meets")], _time.GetUtcNow(), CancellationToken.None);
        var badCode = () => _store.RecordPositionOutcomesAsync(runId, [new("msa.term", "Meets it, mostly")], _time.GetUtcNow(), CancellationToken.None);

        await duplicate.Should().ThrowAsync<ArgumentException>();
        await noRun.Should().ThrowAsync<ArgumentException>();
        await badCode.Should().ThrowAsync<ArgumentException>();
        _dataverse.NodeRows(runId).Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The owner read
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task GetOwnedReviewRunDetail_ForACompletedReview_CarriesTheOutcomesInTheirOrder_AndTheIdentity()
    {
        var runId = await StartReviewAsync(type: "licensing", side: "licensor");
        await _store.RecordPositionOutcomesAsync(runId, [new("lic.scope", "meets"), new("lic.term", "deviates_refused")], _time.GetUtcNow(), CancellationToken.None);
        await _store.CompleteRunIfRunningAsync(runId, _time.GetUtcNow(), CancellationToken.None);

        var detail = await _store.GetOwnedReviewRunDetailAsync(runId, OwnerOid.ToString("D"), _time.GetUtcNow(), CancellationToken.None);

        detail.Should().NotBeNull();
        detail!.State.Should().Be(PlaybookRunState.Completed);
        detail.ReviewType.Should().Be("licensing");
        detail.ReviewSide.Should().Be("licensor");
        detail.Run.ReviewRef.Should().Be("spk-rv-" + runId.ToString("N"));
        detail.Run.RouteCode.Should().MatchRegex("^SPK-C-");
        detail.Outcomes.Should().Equal(new StoredPositionOutcome("lic.scope", "meets"), new StoredPositionOutcome("lic.term", "deviates_refused"));
        detail.ErrorCode.Should().BeNull();
    }

    [Fact]
    public async Task GetOwnedReviewRunDetail_ForARunningReview_CarriesNoOutcomes_EvenIfSomeAreRecorded()
    {
        var runId = await StartReviewAsync();
        await _store.RecordPositionOutcomesAsync(runId, [new("msa.term", "meets")], _time.GetUtcNow(), CancellationToken.None);

        var detail = await _store.GetOwnedReviewRunDetailAsync(runId, OwnerOid.ToString("D"), _time.GetUtcNow(), CancellationToken.None);

        detail!.State.Should().Be(PlaybookRunState.Running);
        detail.Outcomes.Should().BeEmpty("a review is shown whole or not at all");
    }

    [Fact]
    public async Task GetOwnedReviewRunDetail_ForAFailedReview_CarriesItsClosedCode()
    {
        var runId = await StartReviewAsync();
        await _store.FailRunIfRunningAsync(runId, "dependency_unavailable", _time.GetUtcNow(), CancellationToken.None);

        var detail = await _store.GetOwnedReviewRunDetailAsync(runId, OwnerOid.ToString("D"), _time.GetUtcNow(), CancellationToken.None);

        detail!.State.Should().Be(PlaybookRunState.Failed);
        detail.ErrorCode.Should().Be("dependency_unavailable");
    }

    [Fact]
    public async Task GetOwnedReviewRunDetail_ForAnotherCaller_ADisabledStarter_OrANonReviewRun_IsNull()
    {
        var runId = await StartReviewAsync();
        var plain = _dataverse.SeedPlainRun();

        (await _store.GetOwnedReviewRunDetailAsync(runId, OtherOid.ToString("D"), _time.GetUtcNow(), CancellationToken.None)).Should().BeNull("not the starter");
        (await _store.GetOwnedReviewRunDetailAsync(plain, OwnerOid.ToString("D"), _time.GetUtcNow(), CancellationToken.None)).Should().BeNull();
        (await _store.GetOwnedReviewRunDetailAsync(runId, "not-a-guid", _time.GetUtcNow(), CancellationToken.None)).Should().BeNull();
        (await _store.GetOwnedReviewRunDetailAsync(runId, string.Empty, _time.GetUtcNow(), CancellationToken.None)).Should().BeNull();
        _dataverse.DisableUser(Owner);
        (await _store.GetOwnedReviewRunDetailAsync(runId, OwnerOid.ToString("D"), _time.GetUtcNow(), CancellationToken.None)).Should().BeNull("a disabled starter (#1576)");
    }

    [Fact]
    public async Task GetOwnedReviewRunDetail_ForAStaleRunningReview_ReadsFailedTimedOut()
    {
        var runId = await StartReviewAsync();
        _time.Advance(PlaybookRunLimits.StaleRunningAfter + TimeSpan.FromMinutes(1));
        _dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object>
        {
            ["modifiedon"] = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc),
            ["sprk_startedon"] = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc),
        });

        var detail = await _store.GetOwnedReviewRunDetailAsync(runId, OwnerOid.ToString("D"), _time.GetUtcNow(), CancellationToken.None);

        detail!.State.Should().Be(PlaybookRunState.Failed);
        detail.ErrorCode.Should().Be(PlaybookRunReasonCodes.TimedOut);
    }
}
