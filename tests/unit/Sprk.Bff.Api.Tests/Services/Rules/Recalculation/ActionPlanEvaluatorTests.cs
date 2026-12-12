using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Recalculation;

/// <summary>
/// The shared <see cref="ActionPlanEvaluator"/> (spaarke-rules-engine-r1 task 413a-4; uac-r2 2026-12-12 ruling (b), permanent for
/// recalculation): the right is only the one on the Action's own intact evaluate run (<see cref="RunRecorder.IsTrustedRunOf"/>), the
/// <c>sprk_regardingipright</c> link only has to agree, and every disagreement is unevaluated with its code. Over the real run recorder, fact
/// resolver (golden fixtures) and rules store (the committed release imported).
/// </summary>
public class ActionPlanEvaluatorTests
{
    private static readonly Guid Right = RulesFactTestSupport.RightIdOf("patent-us-continuation");
    private static readonly Guid OtherRight = RulesFactTestSupport.RightIdOf("renewal-due-trademark-us");
    private static readonly LocalDate BaseDate = new(2026, 12, 1);
    private const string Trigger = "US.PAT.OA.NONFINAL.MAILED";

    // ── Must-not-fire ──

    [Fact(DisplayName = "Ruling (b) (must-not-fire): an intact evaluate run whose right is the Action's link is trusted, and the Action is evaluated for it")]
    public async Task AnIntactRunMatchingTheLink_IsEvaluated()
    {
        var rig = await Rig.CreateAsync(link: Right);
        await rig.RunAsync(Right);
        var writes = rig.Writes;

        var result = await rig.Evaluator.EvaluateAsync(EvaluationRig.ActionId, FactCaller.ForBackgroundRun(), RulesReleaseFiles.ReleaseId, CancellationToken.None);

        result.Code.Should().BeNull();
        result.Plan.Should().NotBeNull();
        result.ReleaseId.Should().Be(RulesReleaseFiles.ReleaseId);
        result.Plan!.Source.ActionId.Should().Be(EvaluationRig.ActionId.ToString("D"));
        (await rig.Evaluator.TrustedRightAsync(EvaluationRig.ActionId, CancellationToken.None)).RightId.Should().Be(Right);
        (await rig.Evaluator.CheckRightAsync(EvaluationRig.ActionId, Right, CancellationToken.None)).Should().Be(ActionRightCheck.Matches);
        (await rig.Evaluator.CheckRightAsync(EvaluationRig.ActionId, OtherRight, CancellationToken.None)).Should().Be(ActionRightCheck.Mismatch);
        rig.Writes.Should().Be(writes, "the evaluator writes nothing");
    }

    [Fact(DisplayName = "Ruling (b): the run search asks for rules runs whose payload begins with the Action id (no leading wildcard), at most 51 rows")]
    public async Task TheRunSearch_IsByThePayloadPrefix()
    {
        var rig = await Rig.CreateAsync(link: Right);

        await rig.Evaluator.TrustedRightAsync(EvaluationRig.ActionId, CancellationToken.None);

        var query = rig.Queries.Should().ContainSingle().Subject;
        query.EntityName.Should().Be(RunRecorder.RunEntity);
        query.TopCount.Should().Be(RunRecorder.MaxRunsOfAction + 1);
        query.Criteria.Conditions.Select(c => (c.AttributeName, c.Operator, c.Values.Single())).Should().BeEquivalentTo(new[]
        {
            (RunRecorder.JobTypeColumn, ConditionOperator.Equal, (object)(int)Sprk.Bff.Api.Models.ProcessingJobType.RulesEvaluation),
            (RunRecorder.PayloadColumn, ConditionOperator.BeginsWith, (object)$"{{\"actionEventId\":\"{EvaluationRig.ActionId:D}\""),
        });
    }

    // ── Must-fire ──

    [Fact(DisplayName = "Ruling (b) (must-fire, seeding proof): a PATCHed link with an intact run is a mismatch: unevaluated, nothing written, no run started")]
    public async Task APatchedLinkWithAnIntactRun_IsAMismatch()
    {
        var rig = await Rig.CreateAsync(link: Right);
        await rig.RunAsync(Right);
        rig.PersonPatchesLink(OtherRight);
        var writes = rig.Writes;

        var result = await rig.Evaluator.EvaluateAsync(EvaluationRig.ActionId, FactCaller.ForBackgroundRun(), RulesReleaseFiles.ReleaseId, CancellationToken.None);

        result.Plan.Should().BeNull();
        result.Code.Should().Be(ActionEvaluationCodes.RightLinkMismatch);
        rig.Writes.Should().Be(writes, "no write, and recalculation never starts an evaluate run itself");
        (await rig.Evaluator.CheckRightAsync(EvaluationRig.ActionId, OtherRight, CancellationToken.None)).Should().Be(ActionRightCheck.Unavailable,
            "the PATCHed link is never the trusted right");
    }

    [Fact(DisplayName = "Ruling (b) (must-fire): a cleared link with an intact run is a mismatch")]
    public async Task AClearedLinkWithAnIntactRun_IsAMismatch()
    {
        var rig = await Rig.CreateAsync(link: Right);
        await rig.RunAsync(Right);
        rig.PersonPatchesLink(null);

        var result = await rig.Evaluator.EvaluateAsync(EvaluationRig.ActionId, FactCaller.ForBackgroundRun(), RulesReleaseFiles.ReleaseId, CancellationToken.None);

        result.Code.Should().Be(ActionEvaluationCodes.RightLinkMismatch);
    }

    [Fact(DisplayName = "Ruling (b) (must-fire): two intact evaluate runs naming different rights are unevaluated, even when the link names one of them")]
    public async Task TwoRunsNamingDifferentRights_AreUnevaluated()
    {
        var rig = await Rig.CreateAsync(link: Right);
        await rig.RunAsync(Right);
        await rig.RunAsync(OtherRight);

        var result = await rig.Evaluator.EvaluateAsync(EvaluationRig.ActionId, FactCaller.ForBackgroundRun(), RulesReleaseFiles.ReleaseId, CancellationToken.None);

        result.Plan.Should().BeNull();
        result.Code.Should().Be(ActionEvaluationCodes.RightLinkMismatch);
    }

    [Fact(DisplayName = "Ruling (b) (must-fire, seeding proof): a person-modified run is not trusted: unevaluated")]
    public async Task APersonModifiedRun_IsNotTrusted()
    {
        var rig = await Rig.CreateAsync(link: Right);
        var runId = await rig.RunAsync(Right);
        rig.Rows.PersonWrite(runId, new Dictionary<string, object> { ["sprk_progress"] = 50 });

        var result = await rig.Evaluator.EvaluateAsync(EvaluationRig.ActionId, FactCaller.ForBackgroundRun(), RulesReleaseFiles.ReleaseId, CancellationToken.None);

        result.Plan.Should().BeNull();
        result.Code.Should().Be(ActionEvaluationCodes.RightRunUntrusted);
    }

    [Fact(DisplayName = "Ruling (b) (must-fire): a run a person created is not trusted, and it fails the Action closed even beside an intact run")]
    public async Task APersonCreatedRun_FailsTheActionClosed()
    {
        var rig = await Rig.CreateAsync(link: Right);
        var genuine = await rig.RunAsync(Right);
        var fake = new Entity(RunRecorder.RunEntity, RunRecorder.RunIdFor(EvaluationRig.ActionId, OtherRight, ActionPlanEvaluator.TrustedPassKey));
        foreach (var (column, value) in rig.Rows.Rows[genuine].Attributes.Where(a => a.Key is not ("createdby" or "modifiedby")))
            fake[column] = value;
        rig.Rows.PersonCreate(fake);

        var result = await rig.Evaluator.EvaluateAsync(EvaluationRig.ActionId, FactCaller.ForBackgroundRun(), RulesReleaseFiles.ReleaseId, CancellationToken.None);

        result.Code.Should().Be(ActionEvaluationCodes.RightRunUntrusted);
    }

    [Fact(DisplayName = "Ruling (b) (must-fire): a run this application marked tampered is not trusted")]
    public async Task AMarkedRun_IsNotTrusted()
    {
        var rig = await Rig.CreateAsync(link: Right);
        var runId = await rig.RunAsync(Right);
        (await rig.Eval.Recorder.MarkTamperedAsync(Rig.Seed(Right, ActionPlanEvaluator.TrustedPassKey), CancellationToken.None))
            .Should().Be(RunWriteOutcome.Written);
        rig.Rows.Rows[runId].GetAttributeValue<EntityReference>("modifiedby").Id.Should().Be(RunRowsFake.AppIdentity, "the mark is the app's own write");

        var result = await rig.Evaluator.EvaluateAsync(EvaluationRig.ActionId, FactCaller.ForBackgroundRun(), RulesReleaseFiles.ReleaseId, CancellationToken.None);

        result.Code.Should().Be(ActionEvaluationCodes.RightRunUntrusted);
    }

    [Fact(DisplayName = "Ruling (b) (must-fire): no evaluate run is unevaluated, whatever the link says")]
    public async Task NoEvaluateRun_IsUnevaluated()
    {
        var rig = await Rig.CreateAsync(link: Right);

        var result = await rig.Evaluator.EvaluateAsync(EvaluationRig.ActionId, FactCaller.ForBackgroundRun(), RulesReleaseFiles.ReleaseId, CancellationToken.None);

        result.Plan.Should().BeNull();
        result.Code.Should().Be(ActionEvaluationCodes.RightNoRun);
        (await rig.Evaluator.CheckRightAsync(EvaluationRig.ActionId, Right, CancellationToken.None)).Should().Be(ActionRightCheck.Unavailable);
    }

    [Fact(DisplayName = "Ruling (b) (must-fire): the interactive commit's run is not the Action's evaluate run (its right came from a request)")]
    public async Task AnInteractiveRun_IsNotTheEvaluateRun()
    {
        var rig = await Rig.CreateAsync(link: Right);
        await rig.RunAsync(Right, InteractiveRulesService.PassKey);

        var result = await rig.Evaluator.EvaluateAsync(EvaluationRig.ActionId, FactCaller.ForBackgroundRun(), RulesReleaseFiles.ReleaseId, CancellationToken.None);

        result.Code.Should().Be(ActionEvaluationCodes.RightNoRun);
    }

    [Fact(DisplayName = "413a-4: another applied release than the one asked for is unevaluated (release_changed); a missing Action is not_found")]
    public async Task AnotherRelease_OrNoAction_IsUnevaluated()
    {
        var rig = await Rig.CreateAsync(link: Right);
        await rig.RunAsync(Right);

        (await rig.Evaluator.EvaluateAsync(EvaluationRig.ActionId, FactCaller.ForBackgroundRun(), "docketing/us/other", CancellationToken.None))
            .Code.Should().Be(ActionEvaluationCodes.ReleaseChanged);
        (await rig.Evaluator.EvaluateAsync(Guid.Parse("413a4000-0000-4000-8000-00000000a404"), FactCaller.ForBackgroundRun(), null, CancellationToken.None))
            .Code.Should().Be(ActionEvaluationCodes.ActionNotFound);
    }

    /// <summary>The evaluator over <see cref="EvaluationRig"/>'s rows, recorder, facts and store; the run search answered over the rows.</summary>
    internal sealed class Rig
    {
        private Rig(EvaluationRig eval)
        {
            Eval = eval;
            SupportRunSearch(eval.Rows, Queries);
        }

        public EvaluationRig Eval { get; }

        public RunRowsFake Rows => Eval.Rows;

        public List<QueryExpression> Queries { get; } = [];

        public ActionPlanEvaluator Evaluator =>
            new(Rows.Service, Eval.Recorder, Eval.Facts, Eval.Store.Store, Eval.Time, NullLogger<ActionPlanEvaluator>.Instance);

        /// <summary>Creates and updates so far.</summary>
        public int Writes => Rows.Calls.Count(c => c.StartsWith("create", StringComparison.Ordinal) || c.StartsWith("update", StringComparison.Ordinal)
                                                   || c.StartsWith("conditional", StringComparison.Ordinal));

        public static async Task<Rig> CreateAsync(Guid? link)
        {
            var rig = new Rig(await EvaluationRig.CreateAsync());
            var action = rig.Rows.AddAction(EvaluationRig.ActionId, Trigger, new DateTime(BaseDate.Year, BaseDate.Month, BaseDate.Day));
            if (link is { } right)
                action[EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", right);
            return rig;
        }

        public static RulesRunState Seed(Guid right, string passKey) => new()
        {
            RunId = RunRecorder.RunIdFor(EvaluationRig.ActionId, right, passKey),
            ActionEventId = EvaluationRig.ActionId,
            RightId = right,
            PassKey = passKey,
            ActionTypeCode = Trigger,
            AsOf = "2026-12-09",
            EvaluatedAt = "2026-12-09T09:00:00Z",
        };

        /// <summary>The Action's run for <paramref name="right"/>, created as the evaluate job creates it (the application's own write).</summary>
        public async Task<Guid> RunAsync(Guid right, string passKey = ActionPlanEvaluator.TrustedPassKey)
        {
            var start = await Eval.Recorder.StartAsync(Seed(right, passKey), "corr-413a4", CancellationToken.None);
            start.Created.Should().BeTrue();
            return start.RunId;
        }

        /// <summary>A team member re-points (or clears) the Action's right link directly in Dataverse.</summary>
        public void PersonPatchesLink(Guid? right) =>
            Rows.PersonWrite(EvaluationRig.ActionId, new Dictionary<string, object>
            {
                [EngineEventRegardingLock.RightColumn] = right is { } r ? new EntityReference("sprk_ipright", r) : DBNull.Value,
            });

        /// <summary>
        /// Answers the run search over <paramref name="rows"/> as Dataverse would: Equal on a choice and BeginsWith (case-insensitive) on text,
        /// at most TopCount rows. Any other condition fails the test.
        /// </summary>
        internal static void SupportRunSearch(RunRowsFake rows, List<QueryExpression> queries) =>
            rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression query, CancellationToken _) =>
                {
                    queries.Add(query);
                    var found = rows.Rows.Values
                        .Where(r => r.LogicalName == query.EntityName && query.Criteria.Conditions.All(c => Matches(r, c)))
                        .OrderBy(r => r.Id)
                        .Take(query.TopCount ?? int.MaxValue)
                        .ToList();
                    return Task.FromResult(new EntityCollection(found));
                });

        private static bool Matches(Entity row, ConditionExpression condition)
        {
            var value = row.Attributes.TryGetValue(condition.AttributeName, out var v) ? v : null;
            return condition.Operator switch
            {
                ConditionOperator.Equal => value switch
                {
                    OptionSetValue option => Equals(option.Value, condition.Values[0]),
                    _ => Equals(value, condition.Values[0]),
                },
                ConditionOperator.BeginsWith => value is string text && text.StartsWith((string)condition.Values[0], StringComparison.OrdinalIgnoreCase),
                _ => throw new NotSupportedException($"The run search fake does not answer {condition.Operator}."),
            };
        }
    }
}
