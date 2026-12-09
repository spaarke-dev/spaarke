using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.PlaybookRuns;

/// <summary>
/// The redline summary's use of <see cref="PlaybookRunRecordStore"/> (specialist-legal-agents-contracts-r2 task 021, FR-18): the run records the <c>markup</c> operation in
/// its existing input context; one <c>change:</c> row per substantive change and a closing row, through the existing node-run create path, written only while the run
/// is Running, with derived ids (a repeated or concurrent delivery creates one row per change), readable only once the closing row commits them, and hidden from every
/// playbook-run read by the one exclusion rule (<see cref="EngineNodeRunName.IsEngineRow"/>). In-memory Dataverse (<see cref="ContractRunDataverse"/>).
/// </summary>
public sealed class RedlineRunStoreTests
{
    private const string RunTable = ContractRunDataverse.RunTable;
    private const string NodeTable = ContractRunDataverse.NodeRunTable;
    private const string Hash = "sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";

    private static readonly Guid Owner = Guid.Parse("21000000-0000-4000-8000-00000000001a");
    private static readonly Guid OwnerOid = Guid.Parse("11000000-0000-4000-8000-00000000001a");
    private static readonly Guid Other = Guid.Parse("21000000-0000-4000-8000-00000000001b");
    private static readonly Guid OtherOid = Guid.Parse("11000000-0000-4000-8000-00000000001b");

    private readonly ContractRunDataverse _dataverse = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero));
    private readonly PlaybookRunRecordStore _store;
    private readonly ReviewIdentityService _identity;

    public RedlineRunStoreTests()
    {
        _store = new PlaybookRunRecordStore(_dataverse);
        _identity = new ReviewIdentityService(_store, NullLogger<ReviewIdentityService>.Instance, _time);
        _dataverse.AddUser(Owner, OwnerOid);
        _dataverse.AddUser(Other, OtherOid);
    }

    private async Task<Guid> StartAsync(string? operation = ContractEngineOperations.Markup, Guid? by = null)
    {
        var issue = await _identity.IssueAsync(
            new ReviewRunStart { TriggeredBy = by ?? Owner, ReviewType = "msa", ReviewSide = "customer", ProfileHash = Hash, ReviewOperation = operation }, CancellationToken.None);
        issue.IsIssued.Should().BeTrue();
        return issue.Identity!.RunId;
    }

    private static StoredRedlineSummary Summary(int changes = 3, int formatOnly = 1) =>
        new(
            Enumerable.Range(1, changes)
                .Select(i => new StoredRedlineItem($"c{i}", i == 2 ? null : (i + 1).ToString(), i == 1 ? "msa.term" : null, i == 1 ? "deviates" : "no_position", $"Summary {i}."))
                .ToList(),
            formatOnly,
            Enumerable.Range(1, formatOnly).Select(i => new StoredFormatOnlyChange($"c{changes + i}", "7")).ToList());

    private Task<bool> RecordAsync(Guid runId, StoredRedlineSummary? summary = null) =>
        _store.RecordRedlineSummaryAsync(runId, summary ?? Summary(), _time.GetUtcNow(), CancellationToken.None);

    private async Task<StoredReviewRunDetail?> ReadAsync(Guid runId, Guid? oid = null) =>
        await _store.GetOwnedReviewRunDetailAsync(runId, (oid ?? OwnerOid).ToString("D"), _time.GetUtcNow(), CancellationToken.None);

    // ---------------------------------------------------------------------------------------------------------------------------
    // The row names and the one exclusion rule
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("c1", "deviates")]
    [InlineData("c20", "meets")]
    [InlineData("c999999", "no_position")]
    public void TheChangeRowName_RoundTrips_AndIsHiddenByTheOneExclusionRule(string changeId, string rating)
    {
        var name = RedlineChangeRowName.Build(changeId, rating);

        name.Should().Be($"change:{changeId}@{rating}");
        RedlineChangeRowName.TryParse(name, out var parsedId, out var parsedRating).Should().BeTrue();
        (parsedId, parsedRating).Should().Be((changeId, rating));
        EngineNodeRunName.TryParse(name, out _, out _).Should().BeFalse("a change row is not an engine dispatch row");
        PositionOutcomeRowName.TryParse(name, out _, out _).Should().BeFalse("a change row is not a position row");
        EngineNodeRunName.IsEngineRow(name, hasPlaybookNode: false).Should().BeTrue("the one exclusion rule hides a change row from a playbook run's node view");
        EngineNodeRunName.IsEngineRow(name, hasPlaybookNode: true).Should().BeFalse("a row of a real playbook node is never excluded, whatever it is called");
    }

    [Fact]
    public void TheClosingRowName_RoundTrips_IsNotAChangeRow_AndIsHiddenToo()
    {
        var name = RedlineChangeRowName.BuildEnd(12);

        name.Should().Be("change:end@12");
        RedlineChangeRowName.TryParseEnd(name, out var count).Should().BeTrue();
        count.Should().Be(12);
        RedlineChangeRowName.TryParse(name, out _, out _).Should().BeFalse("the closing row is not a change row");
        EngineNodeRunName.IsEngineRow(name, hasPlaybookNode: false).Should().BeTrue();
    }

    [Theory]
    [InlineData("C1", "meets")]
    [InlineData("c0", "meets")]
    [InlineData("c01", "meets")]
    [InlineData("c1\n", "meets")]
    [InlineData("c1", "Meets")]
    [InlineData("c1", "meets\n")]
    [InlineData("x1", "meets")]
    [InlineData("c1234567", "meets")]
    [InlineData("", "meets")]
    [InlineData("c1", "")]
    public void TheChangeRowName_RefusesAnythingThatIsNotAChangeIdAndAClosedShapeCode(string changeId, string rating)
    {
        var act = () => RedlineChangeRowName.Build(changeId, rating);

        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("change:")]
    [InlineData("change:c1")]
    [InlineData("change:c1@")]
    [InlineData("change:@meets")]
    [InlineData("change:c1@Meets")]
    [InlineData("change:end@")]
    [InlineData("change:end@-1")]
    [InlineData("change:end@012")]
    [InlineData("position:msa.term@meets")]
    [InlineData("engine:review-segment@1")]
    public void TheChangeRowName_ReadsOnlyWhatItWrote(string? name)
    {
        RedlineChangeRowName.TryParse(name, out _, out _).Should().BeFalse();
        RedlineChangeRowName.TryParseEnd(name, out _).Should().BeFalse();
    }

    /// <summary>The must-fire and must-not-fire controls of the exclusion rule: every name an existing writer produces keeps its answer, the new prefix is added, nothing broader is.</summary>
    [Theory]
    [InlineData("engine:review-segment@1", false, true)]
    [InlineData("engine:review-continued@1", false, true)]
    [InlineData("position:msa.term@meets", false, true)]
    [InlineData("change:c1@deviates", false, true)]
    [InlineData("change:end@3", false, true)]
    [InlineData("change:c1@deviates", true, false)]
    [InlineData("Extract entities", false, false)]
    [InlineData("changes", false, false)]
    [InlineData("Change:c1@deviates", false, false)]
    [InlineData("x-change:c1@deviates", false, false)]
    [InlineData("", false, false)]
    [InlineData(null, false, false)]
    public void TheExclusionRule_HidesEveryRowTheContractAgentsWrite_AndNothingElse(string? name, bool hasPlaybookNode, bool hidden)
    {
        EngineNodeRunName.IsEngineRow(name, hasPlaybookNode).Should().Be(hidden);
    }

    [Fact]
    public void TheChangeRowId_DerivesFromTheRunAndTheChangeOnly_NeverTheRating()
    {
        var run = Guid.NewGuid();

        RedlineChangeRowName.RowId(run, "c3").Should().Be(RedlineChangeRowName.RowId(run, "c3"));
        RedlineChangeRowName.RowId(run, "c3").Should().NotBe(RedlineChangeRowName.RowId(run, "c4"));
        RedlineChangeRowName.RowId(run, "c3").Should().NotBe(RedlineChangeRowName.RowId(Guid.NewGuid(), "c3"));
        RedlineChangeRowName.RowId(run, "c3").Should().NotBe(RedlineChangeRowName.EndRowId(run));
        RedlineChangeRowName.RowId(run, "c1").Should().NotBe(PositionOutcomeRowName.RowId(run, "msa.term"));
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The run records the function in its existing input context
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheRunContext_OfARedlineRun_NamesTheMarkupOperation_AndAReviewsHasNone()
    {
        var redline = await StartAsync();
        var review = await StartAsync(operation: null);

        var redlineContext = await _store.ReadReviewRunContextAsync(redline, _time.GetUtcNow(), CancellationToken.None);
        var reviewContext = await _store.ReadReviewRunContextAsync(review, _time.GetUtcNow(), CancellationToken.None);

        redlineContext!.ReviewOperation.Should().Be("markup");
        redlineContext.ContinuesFrom.Should().Be(ContractEngineOperations.Markup);
        reviewContext!.ReviewOperation.Should().BeNull();
        reviewContext.ContinuesFrom.Should().Be(ContractEngineOperations.ReviewSegment);
    }

    [Fact]
    public async Task TheStoredInputContext_OfAGeneralReview_IsByteIdenticalToBefore_NoNewMember()
    {
        var review = await StartAsync(operation: null);
        var redline = await StartAsync();

        var reviewJson = _dataverse.Row(RunTable, review)!.GetAttributeValue<string>("sprk_inputcontextjson");
        var redlineJson = _dataverse.Row(RunTable, redline)!.GetAttributeValue<string>("sprk_inputcontextjson");

        reviewJson.Should().NotContain("reviewOperation", "a review's stored input context is unchanged");
        redlineJson.Should().Contain("\"reviewOperation\":\"markup\"");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Recording: derived ids, existing columns, the closing row last
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Record_WritesOneRowPerChange_InOrder_WithDerivedIds_ThenTheClosingRow_OnExistingColumns()
    {
        var runId = await StartAsync();

        (await RecordAsync(runId)).Should().BeTrue();

        var rows = _dataverse.NodeRows(runId).OrderBy(r => r.GetAttributeValue<int>("sprk_sequence")).ToList();
        rows.Select(r => r.GetAttributeValue<string>("sprk_name")).Should().Equal(
            "change:c1@deviates", "change:c2@no_position", "change:c3@no_position", "change:end@3");
        rows.Select(r => r.GetAttributeValue<int>("sprk_sequence")).Should().Equal(1, 2, 3, 4);
        rows.Select(r => r.Id).Should().Equal(
            RedlineChangeRowName.RowId(runId, "c1"), RedlineChangeRowName.RowId(runId, "c2"), RedlineChangeRowName.RowId(runId, "c3"), RedlineChangeRowName.EndRowId(runId));
        rows.SelectMany(r => r.Attributes.Keys).Distinct().Should().BeSubsetOf(
            ["sprk_name", "sprk_playbookrunid", "sprk_status", "sprk_sequence", "sprk_startedon", "sprk_completedon", "sprk_outputjson", "versionnumber"],
            "only columns the node-run table already has; sprk_outputjson is the existing Memo column");
        _dataverse.Created.Select(e => e.GetAttributeValue<string>("sprk_name")).Last().Should().Be("change:end@3", "the closing row is written last");
    }

    [Fact]
    public async Task Record_KeepsOnlyTheBoundedFields_InTheRow_NeverTheTextOfTheDocument()
    {
        var runId = await StartAsync();
        await RecordAsync(runId);

        var json = _dataverse.NodeRows(runId).Single(r => r.GetAttributeValue<string>("sprk_name") == "change:c1@deviates").GetAttributeValue<string>("sprk_outputjson");

        json.Should().Be("{\"clause\":\"2\",\"topic\":\"msa.term\",\"summary\":\"Summary 1.\"}");
        _dataverse.NodeRows(runId).Single(r => r.GetAttributeValue<string>("sprk_name") == "change:c2@no_position").GetAttributeValue<string>("sprk_outputjson")
            .Should().Be("{\"summary\":\"Summary 2.\"}", "a change with no clause and no topic omits them");
    }

    [Fact]
    public async Task Record_Repeated_CreatesNothingTwice_AndAPartlyWrittenSetIsFinished()
    {
        var runId = await StartAsync();
        var created = 0;
        _dataverse.FailCreateWhen = e => e.LogicalName == NodeTable && ++created == 3;

        var act = () => RecordAsync(runId);
        await act.Should().ThrowAsync<InvalidOperationException>();
        _dataverse.NodeRows(runId).Should().HaveCount(2, "two change rows were written before the fault");
        _dataverse.FailCreateWhen = null;

        (await RecordAsync(runId)).Should().BeTrue();
        (await RecordAsync(runId)).Should().BeTrue();

        _dataverse.NodeRows(runId).Should().HaveCount(4);
        _dataverse.NodeRows(runId).Select(r => r.GetAttributeValue<string>("sprk_name")).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Record_TheFirstAnswerForAChangeWins_ALaterDifferentOneIsNotRecorded()
    {
        var runId = await StartAsync();
        await RecordAsync(runId, new StoredRedlineSummary([new("c1", "2", "msa.term", "deviates", "First.")], 0, []));

        await RecordAsync(runId, new StoredRedlineSummary([new("c1", "2", "msa.term", "meets", "Second.")], 0, []));

        _dataverse.NodeRows(runId).Select(r => r.GetAttributeValue<string>("sprk_name")).Should().BeEquivalentTo("change:c1@deviates", "change:end@1");
    }

    [Fact]
    public async Task Record_TwoDeliveriesThatBothPassedThePreRead_LeaveExactlyOneRowPerChange()
    {
        var runId = await StartAsync();
        var delivery = Summary(changes: 3);
        var inRival = false;
        _dataverse.BeforeCreate = created =>
        {
            if (inRival || created.LogicalName != NodeTable
                || !RedlineChangeRowName.TryParse(created.GetAttributeValue<string>("sprk_name"), out var changeId, out _) || changeId != "c2")
            {
                return;
            }

            inRival = true;
            try
            {
                _store.RecordRedlineSummaryAsync(
                    runId, new StoredRedlineSummary([new("c2", null, null, "meets", "Rival.")], 0, []), _time.GetUtcNow(), CancellationToken.None).GetAwaiter().GetResult();
            }
            finally
            {
                inRival = false;
            }
        };

        var act = () => RecordAsync(runId, delivery);
        await act.Should().NotThrowAsync("a collision means the change is already recorded: the first answer wins and nothing is retried");

        _dataverse.NodeRows(runId).Select(r => r.Id).Should().OnlyHaveUniqueItems();
        _dataverse.NodeRows(runId).Select(r => r.GetAttributeValue<string>("sprk_name")).Where(n => n.StartsWith("change:c2", StringComparison.Ordinal))
            .Should().ContainSingle("one row for c2, whoever wrote it");
    }

    [Fact]
    public async Task Record_ACreateThatFailsForAnyOtherReason_IsStillThrown_SoTheCallerRetries()
    {
        var runId = await StartAsync();
        _dataverse.FailCreateWhen = e => e.LogicalName == NodeTable;

        var act = () => RecordAsync(runId);

        await act.Should().ThrowAsync<InvalidOperationException>("no row exists for the change, so this is not a collision");
        _dataverse.NodeRows(runId).Should().BeEmpty();
    }

    [Fact]
    public async Task Record_ASummaryWithNoSubstantiveChanges_WritesOnlyTheClosingRow_AndReadsBackEmpty()
    {
        var runId = await StartAsync();

        (await RecordAsync(runId, new StoredRedlineSummary([], 2, [new("c1", "4"), new("c2", null)]))).Should().BeTrue();
        await _store.CompleteRunIfRunningAsync(runId, _time.GetUtcNow(), CancellationToken.None);

        _dataverse.NodeRows(runId).Select(r => r.GetAttributeValue<string>("sprk_name")).Should().Equal("change:end@0");
        var detail = await ReadAsync(runId);
        detail!.Redline!.Items.Should().BeEmpty();
        detail.Redline.FormatOnlyCount.Should().Be(2);
        detail.Redline.FormatOnly.Should().Equal(new StoredFormatOnlyChange("c1", "4"), new StoredFormatOnlyChange("c2", null));
    }

    [Fact]
    public async Task Record_TwoItemsForOneChange_OrNoRun_OrAValueOverTheBound_AreRefused_NothingWritten()
    {
        var runId = await StartAsync();

        var twice = () => RecordAsync(runId, new StoredRedlineSummary([new("c1", null, null, "meets", "A."), new("c1", null, null, "deviates", "B.")], 0, []));
        var noRun = () => _store.RecordRedlineSummaryAsync(Guid.Empty, Summary(), _time.GetUtcNow(), CancellationToken.None);
        var badRating = () => RecordAsync(runId, new StoredRedlineSummary([new("c1", null, null, "Meets", "A.")], 0, []));
        var longSummary = () => RecordAsync(runId, new StoredRedlineSummary([new("c1", null, null, "meets", new string('x', 401))], 0, []));
        var badTopic = () => RecordAsync(runId, new StoredRedlineSummary([new("c1", null, "Not A Topic", "meets", "A.")], 0, []));

        await twice.Should().ThrowAsync<ArgumentException>();
        await noRun.Should().ThrowAsync<ArgumentException>();
        await badRating.Should().ThrowAsync<ArgumentException>();
        await longSummary.Should().ThrowAsync<ArgumentException>();
        await badTopic.Should().ThrowAsync<ArgumentException>();
        _dataverse.NodeRows(runId).Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The closing row carries the reader's warning codes, the Action version and the batch count (adversarial review F2, K5)
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Record_TheClosingRow_KeepsTheWarningCodesInTheClosedOrder_TheActionVersionAndTheBatchCount_AndReadsThemBack()
    {
        var runId = await StartAsync();
        var summary = Summary() with
        {
            Warnings = [AgreementRedlineWarnings.HiddenText, AgreementRedlineWarnings.UnpairedMove, AgreementRedlineWarnings.HiddenText],
            ActionVersion = AgreementRedlineSummaryAction.Version,
            Batches = 2,
        };

        (await RecordAsync(runId, summary)).Should().BeTrue();
        await _store.CompleteRunIfRunningAsync(runId, _time.GetUtcNow(), CancellationToken.None);

        var json = _dataverse.NodeRows(runId).Single(r => r.GetAttributeValue<string>("sprk_name") == "change:end@3").GetAttributeValue<string>("sprk_outputjson");
        var end = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        end["warnings"]!.AsArray().Select(w => w!.GetValue<string>()).Should().Equal("unpaired-move", "hidden-text");
        end["actionVersion"]!.GetValue<string>().Should().Be("AGREEMENT-REDLINE-SUMMARY@v1");
        end["batches"]!.GetValue<int>().Should().Be(2);
        end["formatOnlyCount"]!.GetValue<int>().Should().Be(1);
        var detail = await ReadAsync(runId);
        detail!.Redline!.Warnings.Should().Equal("unpaired-move", "hidden-text");
        detail.Redline.ActionVersion.Should().Be("AGREEMENT-REDLINE-SUMMARY@v1");
        detail.Redline.Batches.Should().Be(2);
        detail.Redline.Items.Should().HaveCount(3);
    }

    [Fact]
    public async Task Record_AClosingRowWithNoWarningsAndNothingElse_WritesAnEmptyList_AndOmitsTheOptionalMembers()
    {
        var runId = await StartAsync();

        await RecordAsync(runId);

        var json = _dataverse.NodeRows(runId).Single(r => r.GetAttributeValue<string>("sprk_name") == "change:end@3").GetAttributeValue<string>("sprk_outputjson");
        json.Should().Be("{\"formatOnlyCount\":1,\"formatOnly\":[{\"changeId\":\"c4\",\"clause\":\"7\"}],\"warnings\":[]}");
    }

    [Fact]
    public async Task Read_AClosingRowWrittenBeforeTheseMembersExisted_ReadsWithNoWarnings_NoVersion_AndNoBatches()
    {
        var runId = await StartAsync();
        SeedChangeRow(runId, "change:c1@meets", "{\"summary\":\"Line.\"}", sequence: 1, createdOn: new DateTime(2026, 12, 9, 10, 0, 1, DateTimeKind.Utc));
        SeedChangeRow(runId, "change:end@1", "{\"formatOnlyCount\":0,\"formatOnly\":[]}", sequence: 2, createdOn: new DateTime(2026, 12, 9, 10, 0, 2, DateTimeKind.Utc));
        await _store.CompleteRunIfRunningAsync(runId, _time.GetUtcNow(), CancellationToken.None);

        var redline = (await ReadAsync(runId))!.Redline!;

        redline.Warnings.Should().BeEmpty();
        redline.ActionVersion.Should().BeNull();
        redline.Batches.Should().Be(0);
    }

    [Fact]
    public async Task Read_AClosingRowWithAnUnknownCode_ABadVersionAndAWildBatchCount_ReadsLeniently_AndStaysCommitted()
    {
        var runId = await StartAsync();
        SeedChangeRow(runId, "change:c1@meets", "{\"summary\":\"Line.\"}", sequence: 1, createdOn: new DateTime(2026, 12, 9, 10, 0, 1, DateTimeKind.Utc));
        SeedChangeRow(
            runId, "change:end@1",
            "{\"formatOnlyCount\":0,\"formatOnly\":[],\"warnings\":[\"made-up\",\"hidden-text\",\"hidden-text\",null,\"a message with spaces\"],\"actionVersion\":\"not a version!\",\"batches\":9999}",
            sequence: 2, createdOn: new DateTime(2026, 12, 9, 10, 0, 2, DateTimeKind.Utc));
        await _store.CompleteRunIfRunningAsync(runId, _time.GetUtcNow(), CancellationToken.None);

        var redline = (await ReadAsync(runId))!.Redline!;

        redline.Items.Should().HaveCount(1, "the summary is still committed");
        redline.Warnings.Should().Equal("hidden-text", "other");
        redline.ActionVersion.Should().BeNull();
        redline.Batches.Should().Be(0);
    }

    [Theory]
    [InlineData("a-warning-outside-the-set")]
    [InlineData("Hidden-Text")]
    public void SerializeEnd_RefusesAWarningThatIsNotACodeOfTheClosedSet(string warning)
    {
        var act = () => RedlineChangeRowName.SerializeEnd(Summary() with { Warnings = [warning] });

        act.Should().Throw<ArgumentException>("the continuation maps to the closed set before it stores");
    }

    [Theory]
    [InlineData("agreement-redline-summary")]
    [InlineData("AGREEMENT-REDLINE-SUMMARY")]
    [InlineData("AGREEMENT-REDLINE-SUMMARY@v")]
    [InlineData("AGREEMENT-REDLINE-SUMMARY@v1\nx")]
    public void SerializeEnd_RefusesAnActionVersionThatIsNotNameAtVersion(string version)
    {
        var act = () => RedlineChangeRowName.SerializeEnd(Summary() with { ActionVersion = version });

        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(AgreementRedlineLimits.MaxSubstantiveChanges + 1)]
    public void SerializeEnd_RefusesABatchCountOutsideZeroToTheMostChanges(int batches)
    {
        var act = () => RedlineChangeRowName.SerializeEnd(Summary() with { Batches = batches });

        act.Should().Throw<ArgumentException>();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Written only while Running (the K2 rule): MUST FIRE for each non-Running state, MUST NOT FIRE for a Running one
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Record_ForARunningRun_ReturnsTrue_MustNotFire()
    {
        var runId = await StartAsync();

        (await RecordAsync(runId)).Should().BeTrue();

        _dataverse.NodeRows(runId).Should().HaveCount(4);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Record_ForARunThatIsNotRunning_WritesNothing_ReturnsFalse_MustFire(int state)
    {
        var runId = await StartAsync();
        _dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(state) });

        (await RecordAsync(runId)).Should().BeFalse();

        _dataverse.NodeRows(runId).Should().BeEmpty("no row is created for a run that is Completed, Failed or Cancelled");
        _dataverse.Created.Should().NotContain(e => e.LogicalName == NodeTable);
    }

    [Fact]
    public async Task Record_ForAStaleRunningRun_WritesNothing()
    {
        var runId = await StartAsync();
        var now = _time.GetUtcNow().UtcDateTime;
        _dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["modifiedon"] = now.AddMinutes(-90), ["sprk_startedon"] = now.AddMinutes(-90) });

        (await RecordAsync(runId)).Should().BeFalse();

        _dataverse.NodeRows(runId).Should().BeEmpty();
    }

    [Fact]
    public async Task Record_ForARunThatIsGone_WritesNothing()
    {
        (await RecordAsync(Guid.NewGuid())).Should().BeFalse();

        _dataverse.Created.Should().NotContain(e => e.LogicalName == NodeTable);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Reading: Completed only, committed only, the starter only
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Read_OfACompletedRedlineRun_CarriesTheItemsInSequenceOrder_AndTheFormatOnlyChanges()
    {
        var runId = await StartAsync();
        await RecordAsync(runId, Summary(changes: 3, formatOnly: 2));
        await _store.CompleteRunIfRunningAsync(runId, _time.GetUtcNow(), CancellationToken.None);

        var detail = await ReadAsync(runId);

        detail!.State.Should().Be(PlaybookRunState.Completed);
        detail.ReviewOperation.Should().Be("markup");
        detail.Outcomes.Should().BeEmpty("a redline run has no position outcomes");
        detail.Redline!.Items.Should().Equal(
            new StoredRedlineItem("c1", "2", "msa.term", "deviates", "Summary 1."),
            new StoredRedlineItem("c2", null, null, "no_position", "Summary 2."),
            new StoredRedlineItem("c3", "4", null, "no_position", "Summary 3."));
        detail.Redline.FormatOnlyCount.Should().Be(2);
        detail.Redline.FormatOnly.Should().Equal(new StoredFormatOnlyChange("c4", "7"), new StoredFormatOnlyChange("c5", "7"));
    }

    [Fact]
    public async Task Read_OfARunningRedlineRun_CarriesNoRedline_EvenWhenRowsAreRecorded()
    {
        var runId = await StartAsync();
        await RecordAsync(runId);

        var detail = await ReadAsync(runId);

        detail!.State.Should().Be(PlaybookRunState.Running);
        detail.Redline.Should().BeNull("a summary is shown whole or not at all, and only when the run completed");
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Read_OfAFailedOrCancelledRedlineRun_CarriesNoRedline(int state)
    {
        var runId = await StartAsync();
        await RecordAsync(runId);
        _dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(state) });

        var detail = await ReadAsync(runId);

        detail!.Redline.Should().BeNull();
    }

    [Fact]
    public async Task Read_WhenTheClosingRowIsMissing_IsNotCommitted_NoPartialSummaryIsEverShown()
    {
        var runId = await StartAsync();
        _dataverse.FailCreateWhen = e => e.LogicalName == NodeTable && e.GetAttributeValue<string>("sprk_name").StartsWith("change:end", StringComparison.Ordinal);
        var act = () => RecordAsync(runId);
        await act.Should().ThrowAsync<InvalidOperationException>();
        _dataverse.NodeRows(runId).Should().HaveCount(3, "every change row is there, the closing row is not");
        _dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(2) });

        var detail = await ReadAsync(runId);

        detail!.State.Should().Be(PlaybookRunState.Completed);
        detail.Redline.Should().BeNull("without the closing row the summary is not committed");
    }

    [Fact]
    public async Task Read_WhenAChangeRowIsMissing_FromTheCommittedCount_IsNotCommitted()
    {
        var runId = await StartAsync();
        await RecordAsync(runId);
        var missing = _dataverse.NodeRows(runId).Single(r => r.GetAttributeValue<string>("sprk_name") == "change:c2@no_position");
        _dataverse.ChangeBehindTheBack(NodeTable, missing.Id, new Dictionary<string, object> { ["sprk_name"] = "changed:c2@no_position" });
        _dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(2) });

        var detail = await ReadAsync(runId);

        detail!.Redline.Should().BeNull("the closing row says 3 changes and only 2 can be read");
    }

    [Fact]
    public async Task Read_WhenAChangeRowsContentIsNotWhatTheStoreWrites_ThatRowIsIgnored_AndTheSummaryIsNotCommitted()
    {
        var runId = await StartAsync();
        await RecordAsync(runId);
        var row = _dataverse.NodeRows(runId).Single(r => r.GetAttributeValue<string>("sprk_name") == "change:c1@deviates");
        _dataverse.ChangeBehindTheBack(NodeTable, row.Id, new Dictionary<string, object> { ["sprk_outputjson"] = "not json" });
        _dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(2) });

        (await ReadAsync(runId))!.Redline.Should().BeNull();
    }

    [Fact]
    public async Task Read_WhenAChangeHasTwoRows_ReturnsTheFirstCreatedOne_AndEveryChangeOnce()
    {
        var runId = await StartAsync();
        SeedChangeRow(runId, "change:c1@meets", "{\"summary\":\"Late.\"}", sequence: 1, createdOn: new DateTime(2026, 12, 9, 10, 0, 5, DateTimeKind.Utc));
        SeedChangeRow(runId, "change:c1@deviates", "{\"summary\":\"Early.\"}", sequence: 1, createdOn: new DateTime(2026, 12, 9, 10, 0, 1, DateTimeKind.Utc));
        SeedChangeRow(runId, "change:end@1", "{\"formatOnlyCount\":0,\"formatOnly\":[]}", sequence: 2, createdOn: new DateTime(2026, 12, 9, 10, 0, 9, DateTimeKind.Utc));
        await _store.CompleteRunIfRunningAsync(runId, _time.GetUtcNow(), CancellationToken.None);

        var detail = await ReadAsync(runId);

        detail!.Redline!.Items.Should().Equal(new StoredRedlineItem("c1", null, null, "deviates", "Early."));
    }

    [Fact]
    public async Task Read_ByAnotherCaller_IsNull_TheOwnerRuleIsInTheQuery()
    {
        var runId = await StartAsync();
        await RecordAsync(runId);
        await _store.CompleteRunIfRunningAsync(runId, _time.GetUtcNow(), CancellationToken.None);

        (await ReadAsync(runId, OtherOid)).Should().BeNull("another caller reads nothing: one uniform not-found");
        (await ReadAsync(runId, OwnerOid)).Should().NotBeNull();
    }

    private void SeedChangeRow(Guid runId, string name, string content, int sequence, DateTime createdOn) =>
        _dataverse.Seed(new Entity(NodeTable, Guid.NewGuid())
        {
            ["sprk_name"] = name,
            ["sprk_playbookrunid"] = new EntityReference(RunTable, runId),
            ["sprk_status"] = new OptionSetValue(3),
            ["sprk_sequence"] = sequence,
            ["sprk_outputjson"] = content,
            ["createdon"] = createdOn,
        });
}
