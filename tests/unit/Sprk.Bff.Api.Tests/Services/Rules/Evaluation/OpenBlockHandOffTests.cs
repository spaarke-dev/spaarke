using Sprk.Bff.Api.Tests.TestInfrastructure;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Recalculation;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>
/// spaarke-rules-engine-r1 task 411c R3 S4 (the task 403 hand-off): the two engine decision sites (the evaluate job, recalculation) now list the
/// right's open blocks from <see cref="EngineOpenBlockReader"/>, and take their refusing branch when it cannot answer (uac-r2 condition 4). The
/// interactive preview and commit, the person's path, evaluate with none (uac-r2 ruling 1, revised to (c)). An open block
/// whose rule is not in the release makes the evaluator report a defect naming the block's rule key: that diagnostic is how these tests see that
/// a block reached the evaluation (and that a left-out one did not).
/// </summary>
public class OpenBlockHandOffTests
{
    private const string AbsentRule = "ZZ.OPEN.BLOCK.RULE";
    private const string UnknownTrigger = "ZZ.NO.SUCH.TRIGGER";
    private static readonly DateTime BaseDate = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Right = RulesFactTestSupport.RightIdOf("patent-us-continuation");
    private static readonly ClaimsPrincipal Caller = new(new ClaimsIdentity([new Claim("oid", "0b7d1f60-9c3a-4d21-8f5e-2a6b7c8d9e01")], "test"));

    private static Entity OpenMember(Guid sourceAction, Guid? createdBy = null, DateTime? createdOn = null) =>
        EngineOpenBlockReaderTests.Member(sourceAction, right: Right, ruleKey: AbsentRule, createdBy: createdBy ?? RunRowsFake.AppIdentity, createdOn: createdOn);

    private static void Add(RunRowsFake rows, Entity row) => rows.Rows[row.Id] = row;

    private static bool NamesTheBlock(OutcomePlan plan) => plan.Diagnostics.Any(d => d.RuleKey == AbsentRule);

    private static bool IsReaderQuery(QueryExpression q) =>
        q.EntityName == EngineEventColumns.Table && q.Criteria.Conditions.Any(c => c.AttributeName == EngineEventColumns.EngineRight);

    private static void FaultTheReader(RunRowsFake rows) =>
        rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsReaderQuery(q)), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("throttled"));

    private static void OverfillTheReader(RunRowsFake rows) =>
        rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsReaderQuery(q)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection(Enumerable.Range(0, EngineOpenBlockReader.MaxRows + 1)
                .Select(_ => new Entity(EngineEventColumns.Table, Guid.NewGuid())).ToList()));

    // ── The evaluate job (EvaluateActionJobHandler) ──

    private static async Task<(EvaluationRig Rig, EvaluateActionPayload Payload)> JobRigAsync()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        return (rig, new EvaluateActionPayload(EvaluationRig.ActionId, Right));
    }

    [Fact(DisplayName = "411c S4 job (must-fire): a trusted open block of the right reaches the evaluation")]
    public async Task Job_EvaluatesWithTheRightsOpenBlocks()
    {
        var (rig, payload) = await JobRigAsync();
        Add(rig.Rows, OpenMember(Guid.NewGuid()));

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);

        var plan = EvaluateActionJobHandler.StoredPlanOf(rig.StoredState(EvaluationRig.RunId(payload)))!;
        NamesTheBlock(plan).Should().BeTrue("the open block was listed to the evaluator");
        rig.Rows.OpenBlockReads.Should().BeGreaterThan(0);
    }

    [Fact(DisplayName = "411c S4 job (must-fire): a block whose open Task recalculation re-stamped to a later rule version still reaches the evaluation")]
    public async Task Job_AReStampedBlock_StillReachesTheEvaluation()
    {
        var (rig, payload) = await JobRigAsync();
        var moved = OpenMember(Guid.NewGuid());
        moved[EngineEventColumns.RuleVersion] = "2";
        moved.Sealed();
        Add(rig.Rows, moved);

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);

        NamesTheBlock(EvaluateActionJobHandler.StoredPlanOf(rig.StoredState(EvaluationRig.RunId(payload)))!).Should().BeTrue();
    }

    [Theory(DisplayName = "411c S4 job (must-not-fire): a person-created row, and a block the Action itself created, are not its open blocks")]
    [InlineData("person")]
    [InlineData("own")]
    public async Task Job_LeavesOutUntrustedAndOwnBlocks(string row)
    {
        var (rig, payload) = await JobRigAsync();
        Add(rig.Rows, row == "person" ? OpenMember(Guid.NewGuid(), createdBy: RunRowsFake.Person) : OpenMember(EvaluationRig.ActionId));

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);

        NamesTheBlock(EvaluateActionJobHandler.StoredPlanOf(rig.StoredState(EvaluationRig.RunId(payload)))!).Should().BeFalse();
    }

    [Fact(DisplayName = "411c S4 job condition 4 (must-fire): a read fault fails the attempt with its code (retried), evaluates and executes nothing; the final delivery fails the run")]
    public async Task Job_AReaderFault_IsRetriedNeverEvaluatedWithNone()
    {
        var (rig, payload) = await JobRigAsync();
        FaultTheReader(rig.Rows);
        var runId = EvaluationRig.RunId(payload);

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Failed);
        var state = rig.StoredState(runId);
        state.ErrorCode.Should().Be(EngineOpenBlockCodes.Unavailable);
        state.Status.Should().Be(RulesRunStatus.InProgress, "a fault is retried");
        state.PlanStored.Should().BeFalse("nothing was evaluated");
        rig.Executor.Requests.Should().BeEmpty();

        (await rig.RunAsync(payload, deliveryCount: JobContract.MaxDeliveryCount)).Status.Should().Be(JobStatus.Failed);
        rig.StoredState(runId).Status.Should().Be(RulesRunStatus.Failed);
    }

    [Fact(DisplayName = "411c S4 job condition 4 (must-fire): too many engine rows fails the run at once with its code; nothing is evaluated or executed")]
    public async Task Job_TooManyRows_FailsTheRun()
    {
        var (rig, payload) = await JobRigAsync();
        OverfillTheReader(rig.Rows);

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Poisoned, "a final failure is not redelivered");

        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.ErrorCode.Should().Be(EngineOpenBlockCodes.TooLarge);
        state.Status.Should().Be(RulesRunStatus.Failed, "the same docket gives the same answer: not retried");
        state.PlanStored.Should().BeFalse();
        rig.Executor.Requests.Should().BeEmpty();
    }

    // ── Recalculation (ActionPlanEvaluator) ──

    private static async Task<ActionPlanEvaluatorTests.Rig> RecalcRigAsync()
    {
        var rig = await ActionPlanEvaluatorTests.Rig.CreateAsync(link: Right);
        await rig.RunAsync(Right); // the trusted run evaluated at 2026-12-09T09:00:00Z
        return rig;
    }

    [Fact(DisplayName = "411c S4 recalculation (must-fire): an open block created before the Action's trusted run reaches the evaluation")]
    public async Task Recalculation_EvaluatesWithTheBlocksOpenAtItsRun()
    {
        var rig = await RecalcRigAsync();
        Add(rig.Rows, OpenMember(Guid.NewGuid(), createdOn: new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)));

        var result = await rig.EvaluateAsync();

        result.Code.Should().BeNull();
        NamesTheBlock(result.Plan!).Should().BeTrue();
    }

    [Fact(DisplayName = "411c S4 recalculation (uac-r2 pass 2): a block held open only by the Action's own remedy, created after its run instant (09:00:01 after 09:00), reaches the evaluation without the remedy")]
    public async Task Recalculation_ABlockHeldOpenByTheOwnRemedyAfterTheRun_ReachesTheEvaluation()
    {
        var rig = await RecalcRigAsync();
        var creating = Guid.NewGuid();
        var block = EngineOpenBlockReaderTests.BlockOf(creating, AbsentRule);
        Add(rig.Rows, EngineOpenBlockReaderTests.Member(creating, "respond", EventStatusCode.Completed, right: Right, ruleKey: AbsentRule,
            createdBy: RunRowsFake.AppIdentity, createdOn: new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)));
        Add(rig.Rows, EngineOpenBlockReaderTests.Member(EvaluationRig.ActionId, BlockKeys.Remedy(block, "extend"), right: Right, ruleKey: AbsentRule,
            blockId: block, createdBy: RunRowsFake.AppIdentity, createdOn: new DateTime(2026, 12, 9, 9, 0, 1, DateTimeKind.Utc)));

        var result = await rig.EvaluateAsync();

        result.Code.Should().BeNull();
        NamesTheBlock(result.Plan!).Should().BeTrue("the block is open (held by the Action's own remedy), so it reaches the evaluation");
    }

    [Theory(DisplayName = "411c S4 recalculation (must-not-fire): the Action's own block, a block created after its run, and a person's row are not listed")]
    [InlineData("own")]
    [InlineData("later")]
    [InlineData("person")]
    public async Task Recalculation_LeavesOutOwnLaterAndUntrustedBlocks(string row)
    {
        var rig = await RecalcRigAsync();
        var early = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        Add(rig.Rows, row switch
        {
            "own" => OpenMember(EvaluationRig.ActionId, createdOn: early),
            "later" => OpenMember(Guid.NewGuid(), createdOn: new DateTime(2026, 12, 9, 9, 0, 1, DateTimeKind.Utc)),
            _ => OpenMember(Guid.NewGuid(), createdBy: RunRowsFake.Person, createdOn: early),
        });

        var result = await rig.EvaluateAsync();

        result.Code.Should().BeNull();
        NamesTheBlock(result.Plan!).Should().BeFalse();
    }

    [Fact(DisplayName = "411c S4 recalculation (must-fire): a trusted-pass run with no readable instant is not trusted; never re-evaluated against blocks created after it")]
    public async Task Recalculation_ARunWithoutItsInstant_IsNotTrusted()
    {
        var rig = await ActionPlanEvaluatorTests.Rig.CreateAsync(link: Right);
        var trusted = ActionPlanEvaluatorTests.Rig.Seed(Right, ActionPlanEvaluator.TrustedPassKey);
        var seed = new RulesRunState
        {
            RunId = trusted.RunId,
            ActionEventId = trusted.ActionEventId,
            RightId = trusted.RightId,
            PassKey = trusted.PassKey,
            ActionTypeCode = trusted.ActionTypeCode,
            AsOf = trusted.AsOf,
            EvaluatedAt = null,
        };
        (await rig.Eval.Recorder.StartAsync(seed, "corr-411c", CancellationToken.None)).Created.Should().BeTrue();
        Add(rig.Rows, OpenMember(Guid.NewGuid(), createdOn: new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc)));

        var result = await rig.EvaluateAsync();

        result.Plan.Should().BeNull();
        result.Code.Should().Be(ActionEvaluationCodes.RightRunUntrusted);
        rig.Rows.OpenBlockReads.Should().Be(0);
    }

    [Fact(DisplayName = "4435 recalculation: an open block whose rule is in the release but not triggered by the Action is evaluated with its rule, not reported as absent")]
    public async Task Recalculation_ABlockOfAnUntriggeredRule_IsEvaluatedWithItsRule()
    {
        var rig = await RecalcRigAsync();
        var index = (await rig.Evaluator.LoadReleaseAsync(CancellationToken.None)).Index!;
        var triggered = index.RulesForAction(ActionPlanEvaluatorTests.Rig.Seed(Right, ActionPlanEvaluator.TrustedPassKey).ActionTypeCode!, []);
        var rule = index.Content.Rules.First(r => r.Document.RuleType == RuleType.DeadlineFamily && triggered.All(t => t.Document.RuleKey != r.Document.RuleKey)).Document;
        var createdOn = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        Add(rig.Rows, EngineOpenBlockReaderTests.Member(Guid.NewGuid(), right: Right, ruleKey: rule.RuleKey, version: rule.Version, createdBy: RunRowsFake.AppIdentity, createdOn: createdOn));
        Add(rig.Rows, OpenMember(Guid.NewGuid(), createdOn: createdOn));

        var result = await rig.EvaluateAsync();

        result.Code.Should().BeNull();
        var absent = result.Plan!.Diagnostics.Where(d => d.Message.Contains("not in the release", StringComparison.Ordinal)).Select(d => d.RuleKey);
        absent.Should().Equal([AbsentRule], "the blocks reached the evaluation (the control: the absent rule is reported), and the release's own rule was found");
    }

    [Fact(DisplayName = "411c S4 recalculation condition 4 (must-fire): a read fault is a passing code (retried, nothing stored), never an evaluation with none")]
    public async Task Recalculation_AReaderFault_IsPassing()
    {
        var rig = await RecalcRigAsync();
        FaultTheReader(rig.Rows);

        var result = await rig.EvaluateAsync();

        result.Plan.Should().BeNull();
        result.Code.Should().Be(ActionEvaluationCodes.OpenBlocksUnavailable);
        ActionEvaluationCodes.Final.Should().NotContain(result.Code!);
        ActionEvaluationCodes.All.Should().Contain(result.Code!);
    }

    [Fact(DisplayName = "411c S4 recalculation condition 4 (must-fire): too many engine rows is a final code, counted, the Action not evaluated")]
    public async Task Recalculation_TooManyRows_IsFinal()
    {
        var rig = await RecalcRigAsync();
        OverfillTheReader(rig.Rows);

        var result = await rig.EvaluateAsync();

        result.Plan.Should().BeNull();
        result.Code.Should().Be(ActionEvaluationCodes.OpenBlocksTooLarge);
        ActionEvaluationCodes.Final.Should().Contain(result.Code!);
    }

    // ── The interactive preview and commit (InteractiveRulesService): uac-r2 ruling 1 revised to (c) ──

    private static async Task<EvaluationRig> InteractiveRigAsync()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        return rig;
    }

    private static InteractiveRulesService Service(EvaluationRig rig, RecordingExecutor executor, bool rightKnown = true) =>
        new(rig.Rows.Service, rig.Facts, rig.Store.Store, executor, rig.Recorder, rig.Time, NullLogger<InteractiveRulesService>.Instance)
        {
            RightSource = rightKnown ? (_, _, _) => Task.FromResult(ActionRightCheck.Matches) : InteractiveRulesService.NoActionRightSource,
        };

    [Fact(DisplayName = "411c condition 3 (must-not-fire): a preview is shown to a person, so it never reads the engine's app-only open blocks")]
    public async Task Preview_NeverReadsTheEngineBlocks()
    {
        var rig = await InteractiveRigAsync();
        Add(rig.Rows, OpenMember(Guid.NewGuid()));

        var preview = await Service(rig, new RecordingExecutor()).PreviewAsync(EvaluationRig.ActionId, new InteractivePreviewRequest(Right), Caller, CancellationToken.None);

        preview.Value.Should().NotBeNull();
        preview.Value!.Diagnostics.Should().NotContain(d => d.RuleKey == AbsentRule);
        rig.Rows.OpenBlockReads.Should().Be(0);
    }

    [Theory(DisplayName = "411c ruling 1 (c): the commit, the person's path too, evaluates with no open blocks exactly as the preview did: no app-only read, the previewed plan applied (closes and remedies are left to the background job)")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Commit_EvaluatesWithNoOpenBlocks_AsThePreviewDid(bool readerWouldFault)
    {
        var rig = await InteractiveRigAsync();
        var executor = new RecordingExecutor();
        var service = Service(rig, executor);
        var preview = (await service.PreviewAsync(EvaluationRig.ActionId, new InteractivePreviewRequest(Right), Caller, CancellationToken.None)).Value!;
        Add(rig.Rows, OpenMember(Guid.NewGuid()));
        if (readerWouldFault)
            FaultTheReader(rig.Rows);

        var commit = await service.CommitAsync(EvaluationRig.ActionId, new InteractiveCommitRequest(Right, preview.PlanHash), Caller, "corr-411c", CancellationToken.None);

        commit.Refusal.Should().BeNull("an open block the person cannot see never makes the commit differ from the preview");
        commit.Value!.PlanHash.Should().Be(preview.PlanHash);
        rig.Rows.OpenBlockReads.Should().Be(0);
    }

    [Fact(DisplayName = "411c: with production's right source (Unavailable) the commit is refused, and no open-block read is made")]
    public async Task Commit_WithTheProductionRightSource_ReadsNoBlocks()
    {
        var rig = await InteractiveRigAsync();
        Add(rig.Rows, OpenMember(Guid.NewGuid()));

        var commit = await Service(rig, new RecordingExecutor(), rightKnown: false)
            .CommitAsync(EvaluationRig.ActionId, new InteractiveCommitRequest(Right, "sha256:" + new string('0', 64)), Caller, "corr-411c", CancellationToken.None);

        commit.Refusal!.ErrorCode.Should().Be(InteractiveCodes.CommitUnavailable);
        rig.Rows.OpenBlockReads.Should().Be(0);
    }
}
