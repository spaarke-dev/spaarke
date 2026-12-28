using System.Text;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using W = Sprk.Bff.Api.Tests.Services.Rules.Recalculation.RecalculationWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Recalculation;

/// <summary>
/// The <c>rules.recalculate</c> job, its release handler and the Recalculation area's registrations (spaarke-rules-engine-r1 task 413a-4;
/// <c>notes/task-413-design-escalation.md</c> decisions 4 to 6, D6; uac-r2 F4-1 and pass 2 F4). Over the real compute
/// (<see cref="RecalculationWorld"/>), the real change-set store (<see cref="ChangeSetStoreRig"/>) and the real rules store with the
/// committed release imported (<see cref="RulesStoreRig"/>).
/// </summary>
public class RecalculationJobHandlerTests
{
    private static readonly LocalDate Due = new(2027, 3, 1);
    private static readonly LocalDate Final = new(2027, 6, 1);
    private static readonly LocalDate NewDue = new(2027, 3, 15);
    private static readonly LocalDate NewFinal = new(2027, 6, 15);
    private static readonly Guid Right = RulesFactTestSupport.RightIdOf("patent-us-continuation");
    private static readonly Guid OtherRight = RulesFactTestSupport.RightIdOf("renewal-due-trademark-us");

    // ── The run ──

    [Fact(DisplayName = "413a-4 (must-not-fire): the job computes the release's change set over the affected Actions and stores it, counts only on the row")]
    public async Task TheJob_ComputesAndStoresTheChangeSet()
    {
        var rig = await JobRig.CreateAsync();
        await rig.DocketAsync();
        rig.Plans = id => id == W.Action ? W.Plan(RulesReleaseFiles.ReleaseId, W.TaskIntent("m1", 1, NewDue, NewFinal)) : null;

        var outcome = await rig.RunAsync();

        outcome.Status.Should().Be(JobStatus.Completed, outcome.ErrorMessage);
        rig.Evaluated.Should().Equal(W.Action);
        var row = rig.Row;
        row.GetAttributeValue<int>("sprk_changedcount").Should().Be(1);
        row.GetAttributeValue<int>("sprk_errorcount").Should().Be(0);
        var loaded = await rig.Store.Store.LoadAsync(rig.RunId, CancellationToken.None);
        loaded.Outcome.Should().Be(ChangeSetLoadOutcome.Found);
        loaded.ChangeSet!.ReleaseId.Should().Be(RulesReleaseFiles.ReleaseId);
        loaded.ChangeSet.Items.Select(i => (i.Column, i.Before, i.After)).Should().BeEquivalentTo(new[]
        {
            (EventStateColumns.DueDate, (DateOnly?)new DateOnly(2027, 3, 1), (DateOnly?)new DateOnly(2027, 3, 15)),
            (EngineEventColumns.FinalDueDate, (DateOnly?)new DateOnly(2027, 6, 1), (DateOnly?)new DateOnly(2027, 6, 15)),
        });
        loaded.ChangeSet.Items.Should().OnlyContain(i => i.ActionRightId == W.Right, "task 411c S2: the stored set carries the Action's trusted run right");
        rig.World.Updates.Should().BeEmpty("the job computes only: no Task is written");
    }

    [Fact(DisplayName = "405n: the job stores the set as a release's, with what the evaluation recorded of its renewal dates")]
    public async Task TheJob_StoresTheOriginAndTheRenewalInputs()
    {
        var rig = await JobRig.CreateAsync();
        (await rig.World.EvaluateAsync(W.Plan(W.Release1, W.TaskIntent("period:4/due", 1, Due, Final)), Guid.Parse("413a4000-0000-4000-8000-0000000e0002"), W.Release1))
            .State.Should().Be(Sprk.Bff.Api.Services.Rules.Evaluation.PlanExecutionState.Executed);
        var plan = W.Plan(RulesReleaseFiles.ReleaseId, W.TaskIntent("period:4/due", 1, NewDue, NewFinal));
        rig.Plans = id => id == W.Action ? plan : null;

        (await rig.RunAsync()).Status.Should().Be(JobStatus.Completed);

        var set = (await rig.Store.Store.LoadAsync(rig.RunId, CancellationToken.None)).ChangeSet!;
        set.Origin.Should().Be(ChangeSetOrigin.Release);
        set.RenewalOf(set.Items[0]).Should().BeEquivalentTo(rig.World.RenewalOf(plan));
    }

    [Fact(DisplayName = "405n must-fire: a stored report with a member this build does not know (what an earlier build meets in a report of a later one) is poisoned with its code, and nothing is written")]
    public async Task AStoredReportWithAnUnknownMember_IsPoisoned_AndNothingIsWritten()
    {
        var rig = await JobRig.CreateAsync();
        await rig.DocketAsync();
        rig.Plans = id => id == W.Action ? W.Plan(RulesReleaseFiles.ReleaseId, W.TaskIntent("m1", 1, NewDue, NewFinal)) : null;
        (await rig.RunAsync()).Status.Should().Be(JobStatus.Completed);
        var (container, name) = rig.Store.Files.Gateway.Names.Single();
        var blob = rig.Store.Files.Gateway.Get(container, name)!;
        blob.Content = System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(blob.Content).Replace("\"origin\":", "\"ofALaterBuild\":1,\"origin\":", StringComparison.Ordinal));
        rig.Store.Files.Dataverse.Rows.Values.Single(r => r.Contains(StoredFileSchema.Sha256))[StoredFileSchema.Sha256] =
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(blob.Content));

        var outcome = await rig.RunAsync();

        (outcome.Status, outcome.ErrorMessage).Should().Be((JobStatus.Poisoned, RecalculationJobHandler.StoredUnreadableCode));
        (await rig.Store.Store.LoadAsync(rig.RunId, CancellationToken.None)).Outcome.Should().Be(ChangeSetLoadOutcome.Invalid);
        rig.World.Updates.Should().BeEmpty();
    }

    [Fact(DisplayName = "Ruling (b) (must-fire): the production evaluator is the shared ActionPlanEvaluator; Actions with no evaluate run are counted unevaluated, by reason, never listed")]
    public async Task WithTheProductionEvaluator_ActionsWithNoRunAreUnevaluated()
    {
        var rig = await JobRig.CreateAsync();
        await rig.DocketAsync();
        rig.Affected = [W.Action, W.OtherAction];

        var outcome = await rig.RunAsync(production: true);

        outcome.Status.Should().Be(JobStatus.Completed, outcome.ErrorMessage);
        rig.Row.GetAttributeValue<int>("sprk_errorcount").Should().Be(2);
        rig.Row.GetAttributeValue<int>("sprk_changedcount").Should().Be(0);
        (await rig.Store.Store.LoadAsync(rig.RunId, CancellationToken.None)).ChangeSet!.Items.Should().BeEmpty();
        rig.World.Log.Text.Should().Contain(RecalculationCodes.ActionUnevaluated).And.Contain($"{ActionEvaluationCodes.RightNoRun}=2");
        rig.RunQueries.Should().HaveCount(2, "the shared evaluator searched each Action's runs");
        rig.Runs.Creates.Should().Be(0, "recalculation never starts an evaluate run");
    }

    [Fact(DisplayName = "Ruling (b) (must-fire): through the job, a PATCHed link with an intact run is counted right_link_mismatch, and nothing is written")]
    public async Task ThroughTheJob_APatchedLinkIsAMismatch()
    {
        var rig = await JobRig.CreateAsync();
        await rig.DocketAsync();
        await rig.EvaluatedForAsync(W.Action, Right);
        rig.Runs.PersonWrite(W.Action, new Dictionary<string, object> { [EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", OtherRight) });
        var creates = rig.Runs.Creates;

        var outcome = await rig.RunAsync(production: true);

        outcome.Status.Should().Be(JobStatus.Completed, outcome.ErrorMessage);
        rig.Row.GetAttributeValue<int>("sprk_errorcount").Should().Be(1);
        rig.World.Log.Text.Should().Contain($"{ActionEvaluationCodes.RightLinkMismatch}=1");
        rig.Runs.Creates.Should().Be(creates, "no evaluate run is started");
        rig.World.Updates.Should().BeEmpty();
    }

    [Fact(DisplayName = "405ad must-fire: through the job, the engine Actions that are not evaluated are counted by their own codes, in the log and in the set, never as nothing to change")]
    public async Task ThroughTheJob_EachReasonOfAnEngineActionHasItsOwnCount()
    {
        var rig = await JobRig.CreateAsync();
        var third = Guid.Parse("413a4000-0000-4000-8000-0000000000a3");
        var fourth = Guid.Parse("413a4000-0000-4000-8000-0000000000a4");
        rig.Affected = [W.Action, W.OtherAction, third, fourth];
        rig.World.IpRights[OtherRight] = new Entity("sprk_ipright", OtherRight) { ["owningteam"] = new EntityReference("team", W.OrdinaryTeam) };
        foreach (var id in rig.Affected)
        {
            var stored = Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events.EventOutcomeTestData.EngineRow(id,
                ("sprk_eventtypecode", "US.PAT.OA.NONFINAL.MAILED"), ("sprk_basedate", new DateTime(2026, 12, 1)), ("createdby", new EntityReference("systemuser", RunRowsFake.AppIdentity)));
            if (id != W.OtherAction)
                stored[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, id == fourth ? OtherRight : Right);
            stored.Sealed();
            rig.Runs.Rows[id] = stored;
            await rig.EvaluatedForAsync(id, Right);
            stored.Attributes.Remove(EngineEventRegardingLock.RightColumn);
            if (id == third)
                stored["createdby"] = new EntityReference("systemuser", Guid.NewGuid());
            else if (id == W.Action)
                stored[EngineEventColumns.RuleVersion] = "9";
            // The set's own reads: the same rows, by the world's application.
            var row = rig.World.Rows[id] = new Entity(stored.LogicalName, id) { Attributes = [.. stored.Attributes], RowVersion = "1" };
            if (id != third)
                row["createdby"] = new EntityReference("systemuser", W.App);
        }

        var outcome = await rig.RunAsync(production: true);

        outcome.Status.Should().Be(JobStatus.Completed, outcome.ErrorMessage);
        rig.World.Log.Text.Should().Contain($"{Sprk.Bff.Api.Services.Rules.Execution.Core.ExecutorCodes.SealRefused}=1")
            .And.Contain($"{EvaluateActionJobHandler.EngineRightMissingCode}=1")
            .And.Contain($"{EvaluateActionJobHandler.EngineActionUntrustedCode}=1")
            .And.Contain($"{ActionEvaluationCodes.RightLinkMismatch}=1");
        var set = (await rig.Store.Store.LoadAsync(rig.RunId, CancellationToken.None)).ChangeSet!;
        (set.UnchangedCount, set.Items.Count).Should().Be((0, 0));
        set.NotCalculated.Select(n => n.Code).Should().BeEquivalentTo(Sprk.Bff.Api.Services.Rules.Execution.Core.ExecutorCodes.SealRefused,
            EvaluateActionJobHandler.EngineRightMissingCode, EvaluateActionJobHandler.EngineActionUntrustedCode, ActionEvaluationCodes.RightLinkMismatch);
        rig.Row.GetAttributeValue<int>("sprk_errorcount").Should().Be(0);
    }

    // ── Task 405ad: corrected completion Actions ──

    private const string Next = "period:4/due";
    private const string PaidAction = Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip.RenewalReleaseTestData.PaidAction;
    private const string NotPayableAction = Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip.RenewalReleaseTestData.NotPayableAction;

    /// <summary>Period 3 has two completion Actions, Paid and Not payable; the first made period 4's Task.</summary>
    private static async Task<JobRig> TwoOutcomesAsync()
    {
        var rig = await JobRig.CreateAsync();
        rig.World.AddCompletion(W.Action, PaidAction, 3);
        rig.World.AddCompletion(W.OtherAction, NotPayableAction, 3);
        (await rig.World.EvaluateAsync(W.Plan(W.Release1, W.TaskIntent(Next, 1, Due, Final)), Guid.Parse("413a4000-0000-4000-8000-0000000e0005"), W.Release1))
            .State.Should().Be(Sprk.Bff.Api.Services.Rules.Evaluation.PlanExecutionState.Executed);
        rig.Plans = id => W.PlanFor(id, RulesReleaseFiles.ReleaseId, W.TaskIntent(Next, 1, NewDue, NewFinal, action: id));
        return rig;
    }

    [Fact(DisplayName = "405ad: the job evaluates the Action that answers, also when it has no Task of its own, and not the corrected one; the stored set names both")]
    public async Task ACorrectedAction_IsNotEvaluated_TheAnsweringOneIs()
    {
        var rig = await TwoOutcomesAsync();
        rig.World.Mistakes.Settle(W.Right, 3, "PAID", "NOT_PAYABLE");

        (await rig.RunAsync()).Status.Should().Be(JobStatus.Completed);

        rig.Evaluated.Should().Equal(W.OtherAction);
        var set = (await rig.Store.Store.LoadAsync(rig.RunId, CancellationToken.None)).ChangeSet!;
        set.Items.Should().HaveCount(2).And.OnlyContain(i => i.Kind == ChangeSetItemKind.Changed && i.Key.SourceActionId == W.Action && i.AnsweringActionId == W.OtherAction);
        set.RenewalOf(set.Items[0])!.ActionId.Should().Be(W.OtherAction);
        string.Join("|", rig.Store.BlobTexts()).Should().Contain("\"answeringAction\":").And.NotContain("\"omitted\"");
    }

    [Fact(DisplayName = "405ad: without a correction the stored report has neither new member, so an earlier build reads it")]
    public async Task WithoutACorrection_TheReportHasNoNewMember()
    {
        var rig = await TwoOutcomesAsync();

        (await rig.RunAsync()).Status.Should().Be(JobStatus.Completed);

        rig.Evaluated.Should().Equal(W.Action);
        string.Join("|", rig.Store.BlobTexts()).Should().Contain("\"changed\"").And.NotContain("answeringAction").And.NotContain("omitted");
    }

    [Fact(DisplayName = "405ad: a read that faults is tried again; the last delivery fails too and nothing is stored; once it can be read, the set is stored")]
    public async Task Recalculation_CannotTell_IsTriedAgain()
    {
        var rig = await TwoOutcomesAsync();
        rig.World.Mistakes.Fault = new InvalidOperationException("ip_mistake_read.query_failed");

        for (var delivery = 1; delivery <= JobContract.MaxDeliveryCount; delivery++)
        {
            var job = RecalculationJobHandler.CreateJob(new RecalculatePayload(RulesStoreRig.RuleSetId), "corr-405ad");
            job.DeliveryCount = delivery;
            var outcome = await rig.Handler().ProcessAsync(job, CancellationToken.None);
            (outcome.Status, outcome.ErrorMessage).Should().Be((JobStatus.Failed, "rules.corrected_action.not_read"));
            rig.Store.NothingStored.Should().BeTrue();
        }

        rig.Evaluated.Should().BeEmpty();
        rig.World.Mistakes.Fault = null;
        (await rig.RunAsync()).Status.Should().Be(JobStatus.Completed);
    }

    [Theory(DisplayName = "405ad must-fire: IP cannot say whether a record has no period, or cannot be read for some of the rights: the job fails with the code, stores nothing, and a later delivery stores the set")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACalculationThatCannotAskIp_IsTriedAgain(bool noCompletion)
    {
        var rig = await TwoOutcomesAsync();
        if (noCompletion)
            rig.World.Rows[W.Action] = new Entity(EngineEventColumns.Table, W.Action) { RowVersion = "1", [EventStateColumns.StateCode] = new OptionSetValue(0) };
        rig.World.Mistakes.Refuses = _ => true;

        var failed = await rig.RunAsync();

        (failed.Status, failed.ErrorMessage).Should().Be((JobStatus.Failed, "rules.corrected_action.not_read"));
        rig.Store.NothingStored.Should().BeTrue();
        rig.World.Mistakes.Refuses = null;
        (await rig.RunAsync()).Status.Should().Be(JobStatus.Completed);
        rig.Store.NothingStored.Should().BeFalse();
    }

    [Theory(DisplayName = "405ad: what cannot be told is left out at the first delivery, for both Actions, with id and code; one that is held as secure is counted as waiting only")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALastingCause_IsStoredAsAnOmission(bool secure)
    {
        var rig = await TwoOutcomesAsync();
        rig.Affected = [W.Action, W.OtherAction];
        rig.World.Mistakes.Settle(W.Right, 3, "PAID", null);
        if (secure)
            rig.World.Rows[W.OtherAction]["sprk_regardingmatter"] = new EntityReference("sprk_matter", W.SecureMatter);

        (await rig.RunAsync()).Status.Should().Be(JobStatus.Completed);

        rig.Evaluated.Should().BeEmpty();
        var set = (await rig.Store.Store.LoadAsync(rig.RunId, CancellationToken.None)).ChangeSet!;
        set.Items.Should().BeEmpty("neither Action says anything about the period");
        Guid[] named = secure ? [W.Action] : [W.Action, W.OtherAction];
        set.Omitted.Should().Equal(named.Select(id => new OmittedAction(id, "rules.corrected_action.answers_differ")));
        rig.Row.GetAttributeValue<int>("sprk_errorcount").Should().Be(named.Length);
        if (secure)
            (string.Join("|", rig.Store.BlobTexts()) + rig.World.Log.Text).Should().NotContain(W.OtherAction.ToString("D"));
    }

    // ── uac-r2 pass 1 F1-1 / F1-3: a passing fault stores nothing ──

    [Fact(DisplayName = "F1-1 (must-fire, seeding proof): settings that cannot be read end the delivery as Failure settings_unavailable, with nothing stored")]
    public async Task UnreadableSettings_AreAFailure_NothingStored()
    {
        var rig = await JobRig.CreateAsync();
        await rig.DocketAsync();
        var unreadable = new Mock<IGenericEntityService>();
        unreadable.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("throttled"));
        rig.Settings = new DocketingRunSettingsLoader(new DocketingSettingsStore(unreadable.Object));

        var outcome = await rig.RunAsync(production: true);

        outcome.Status.Should().Be(JobStatus.Failed);
        outcome.ErrorMessage.Should().Be(ActionEvaluationCodes.SettingsUnavailable);
        rig.Store.NothingStored.Should().BeTrue("a stored set would make every later delivery a no-op");
        rig.RunQueries.Should().BeEmpty("the release is loaded before any Action is read");
    }

    [Fact(DisplayName = "F1-1 (must-fire): a release that cannot be loaded ends the delivery as Failure release_unavailable, with nothing stored")]
    public async Task AnUnloadableRelease_IsAFailure_NothingStored()
    {
        var rig = await JobRig.CreateAsync();
        await rig.DocketAsync();
        foreach (var id in rig.Rules.Files.Dataverse.Rows.Keys.ToList())
            rig.Rules.Files.Dataverse.Rows.TryRemove(id, out _);
        rig.Rules.Cache.Invalidate(Sprk.Bff.Api.Services.Rules.Evaluation.EvaluateActionJobHandler.TenantKey);

        var outcome = await rig.RunAsync(production: true);

        outcome.Status.Should().Be(JobStatus.Failed);
        outcome.ErrorMessage.Should().Be(ActionEvaluationCodes.ReleaseUnavailable);
        rig.Store.NothingStored.Should().BeTrue();
    }

    [Fact(DisplayName = "F1-1 (must-fire): a read that throws while an Action is evaluated ends the delivery as Failure, with nothing stored; the retry then stores")]
    public async Task ATransientReadFault_IsAFailure_NothingStored()
    {
        var rig = await JobRig.CreateAsync();
        await rig.DocketAsync();
        rig.Runs.Mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("throttled"));

        var outcome = await rig.RunAsync(production: true);

        outcome.Status.Should().Be(JobStatus.Failed);
        rig.Store.NothingStored.Should().BeTrue();

        ActionPlanEvaluatorTests.Rig.SupportRunSearch(rig.Runs, rig.RunQueries);
        (await rig.RunAsync(production: true)).Status.Should().Be(JobStatus.Completed, "the blip passed: the retry computes and stores");
        rig.Row.GetAttributeValue<int>("sprk_errorcount").Should().Be(1);
    }

    [Theory(DisplayName = "500b must-fire: through the job, a docket candidate's Action whose candidate is gone is one error of the set, not one of the Actions that need a look at their right; when the candidates cannot be read, nothing is stored")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThroughTheJob_ACandidatesActionIsCompared(bool down)
    {
        var candidate = Guid.NewGuid();
        var action = Sprk.Bff.Api.Services.Rules.Execution.Intake.CandidateActionRecorder.ActionIdOf(candidate, 1);
        var rig = await JobRig.CreateAsync();
        await rig.DocketAsync();
        rig.Affected = [action];
        rig.World.Rows[action] = new Entity(EngineEventColumns.Table, action) { [EventStateColumns.StateCode] = new OptionSetValue(0), RowVersion = "1" };
        rig.Runs.Identity = W.App;
        var row = rig.Runs.AddAction(action, "US.PAT.OA.NONFINAL.MAILED", new DateTime(2026, 12, 1));
        row["createdby"] = new EntityReference("systemuser", W.App);
        row["sprk_source"] = new OptionSetValue(EngineEventRegardingLock.SystemSourceValue);
        row["sprk_intentkey"] = $"cand-action:{candidate:N}";
        await rig.EvaluatedForAsync(action, Right);
        var asked = 0;
        rig.Selection.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_intentkey")), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection([row]));
        rig.Selection.Setup(d => d.GetColumnMetadataAsync("sprk_event", It.IsAny<CancellationToken>())).ReturnsAsync(Execution.Intake.CandidateWorld.Column(true));
        rig.Selection.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.ColumnSet.Columns.Contains("sprk_candidatepayload")), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ++asked > 0 && down ? throw new TimeoutException("down") : new EntityCollection());

        var outcome = await rig.RunAsync(production: true);

        asked.Should().Be(1, "the job reads the candidates once");
        rig.World.Updates.Should().BeEmpty();
        if (down)
        {
            outcome.Status.Should().Be(JobStatus.Failed);
            outcome.ErrorMessage.Should().Contain(ActionEvaluationCodes.CandidateUnavailable);
            rig.Store.NothingStored.Should().BeTrue();
            return;
        }

        outcome.Status.Should().Be(JobStatus.Completed, outcome.ErrorMessage);
        rig.Row.GetAttributeValue<int>("sprk_errorcount").Should().Be(1);
        rig.World.Log.Text.Should().Contain($"{ActionEvaluationCodes.CandidateMismatch}=1");
        (await rig.Store.Store.LoadAsync(rig.RunId, CancellationToken.None)).ChangeSet!.NotCalculated.Should().BeEmpty();
    }

    [Theory(DisplayName = "F1-1 (must-fire): a passing code from the evaluator is a Failure, never a stored count (task 405n: renewal inputs that cannot be read now among them)")]
    [InlineData(ActionEvaluationCodes.ReleaseUnavailable)]
    [InlineData(ActionEvaluationCodes.CandidateUnavailable)]
    [InlineData(Sprk.Bff.Api.Services.Rules.Execution.Core.ExecutorCodes.RenewalInputsUnavailable)]
    public async Task APassingCodeFromTheEvaluator_IsAFailure(string code)
    {
        var rig = await JobRig.CreateAsync();
        await rig.DocketAsync();
        var handler = new RecalculationJobHandler(rig.Provider(), rig.World.Log.For<RecalculationJobHandler>())
        {
            Evaluator = (_, _, _) => Task.FromResult(ActionPlanEvaluation.Unevaluated(code)),
        };

        var outcome = await handler.ProcessAsync(RecalculationJobHandler.CreateJob(new RecalculatePayload(RulesStoreRig.RuleSetId), "corr"), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        rig.Store.NothingStored.Should().BeTrue();
    }

    [Fact(DisplayName = "405ag: a recalculation that meets a right whose family stays unreadable is retried, the last delivery fails with the family's own code, and nothing is stored; once the family is read it stores")]
    public async Task AFamilyThatStaysUnreadable_FailsWithItsOwnCode_NothingStored()
    {
        var rig = await JobRig.CreateAsync();
        await rig.DocketAsync();
        await rig.EvaluatedForAsync(W.Action, W.Right);
        var readable = rig.Facts;
        var reads = 0;
        rig.Facts = () => new StubFactResolver(_ => { reads++; throw new IpFamilyUnreadException(); });

        for (var delivery = 1; delivery <= JobContract.MaxDeliveryCount; delivery++)
        {
            var job = RecalculationJobHandler.CreateJob(new RecalculatePayload(RulesStoreRig.RuleSetId), "corr-405ag");
            job.DeliveryCount = delivery;

            var outcome = await rig.Handler(production: true).ProcessAsync(job, CancellationToken.None);

            (outcome.Status, outcome.ErrorMessage, reads).Should().Be((JobStatus.Failed, "rules.facts.family_unreadable", delivery));
            rig.Store.NothingStored.Should().BeTrue();
        }

        rig.Facts = readable;
        (await rig.RunAsync(production: true)).Status.Should().Be(JobStatus.Completed);
        rig.Store.NothingStored.Should().BeFalse();
    }

    [Fact(DisplayName = "F1-3 (must-fire): a fact resolver that cannot be built here is Poisoned rules.facts.not_configured, with nothing stored")]
    public async Task AnUnbuildableFactResolver_IsPoisoned()
    {
        var rig = await JobRig.CreateAsync();
        await rig.DocketAsync();
        rig.Facts = () => throw new InvalidOperationException("The fixture fact source does not serve Production.");

        var outcome = await rig.RunAsync(production: true);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(RecalculationJobHandler.FactsNotConfiguredCode).And.Be("rules.facts.not_configured");
        rig.Store.NothingStored.Should().BeTrue();
    }

    [Fact(DisplayName = "F1-3: from the real AddRulesModule container in Production, ActionPlanEvaluator is built and runs, and the fact resolver is what cannot be built")]
    public async Task TheRealContainer_BuildsTheEvaluator_AndRefusesTheFactResolverInProduction()
    {
        var runs = new RunRowsFake();
        var runQueries = new List<QueryExpression>();
        ActionPlanEvaluatorTests.Rig.SupportRunSearch(runs, runQueries);
        runs.AddAction(W.Action, "US.PAT.OA.NONFINAL.MAILED", new DateTime(2026, 12, 1));
        var storeRig = new ChangeSetStoreRig();
        var services = new ServiceCollection().AddLogging()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddSingleton<Microsoft.Extensions.Hosting.IHostEnvironment>(RulesFactTestSupport.Environment("Production"))
            .AddRulesModule();
        services.AddSingleton(storeRig.Rows.Mock.Object);
        services.AddSingleton(storeRig.Files.Service);
        services.AddSingleton(storeRig.Files.Owners.Object);
        services.AddSingleton(Jobs(out _).Object);
        services.AddSingleton(runs.Mock.Object);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        var evaluator = scope.ServiceProvider.GetRequiredService<ActionPlanEvaluator>();
        (await evaluator.TrustedRightAsync(W.Action, CancellationToken.None)).Code.Should().Be(ActionEvaluationCodes.RightNoRun);
        runQueries.Should().ContainSingle("the container-built evaluator searched the Action's runs once");
        FluentActions.Invoking(() => scope.ServiceProvider.GetRequiredService<IFactResolver>()).Should().Throw<InvalidOperationException>();
    }

    [Fact(DisplayName = "Ruling (b) (must-not-fire): through the job, an intact run matching the link is evaluated: no Action is counted unevaluated")]
    public async Task ThroughTheJob_AMatchingRunIsEvaluated()
    {
        var rig = await JobRig.CreateAsync();
        await rig.DocketAsync();
        await rig.EvaluatedForAsync(W.Action, Right);

        var outcome = await rig.RunAsync(production: true);

        outcome.Status.Should().Be(JobStatus.Completed, outcome.ErrorMessage);
        rig.World.Log.Text.Should().NotContain("not evaluated, by reason").And.NotContain(RecalculationCodes.ActionUnevaluated);
    }

    [Fact(DisplayName = "413a-4 F4-1 (must-fire, seeding proof): an unevaluated SECURE Action is counted only as waiting: not in the stored error count, its id nowhere stored")]
    public async Task AnUnevaluatedSecureAction_IsNeverInTheStoredCounts()
    {
        var rig = await JobRig.CreateAsync();
        rig.World.Rows[W.OtherAction]["sprk_regardingmatter"] = new EntityReference("sprk_matter", W.SecureMatter);
        rig.Affected = [W.Action, W.OtherAction];

        var outcome = await rig.RunAsync(production: true);

        outcome.Status.Should().Be(JobStatus.Completed, outcome.ErrorMessage);
        rig.Row.GetAttributeValue<int>("sprk_errorcount").Should().Be(1, "only the ordinary Action; the secure one is waiting, never stored");
        var stored = string.Join("|", rig.Row.Attributes.Values.Select(v => v switch { EntityReference r => r.Id.ToString("D"), _ => v?.ToString() }))
                     + string.Join("|", rig.Store.BlobTexts());
        stored.Should().NotContain(W.OtherAction.ToString("D")).And.NotContain(W.SecureMatter.ToString("D"));
    }

    [Fact(DisplayName = "413a-4 (ADR-004): a second delivery finds the change set stored and does nothing (no evaluation, no write)")]
    public async Task ASecondDelivery_DoesNothing()
    {
        var rig = await JobRig.CreateAsync();
        await rig.DocketAsync();
        (await rig.RunAsync(production: true)).Status.Should().Be(JobStatus.Completed);
        var writes = rig.Store.Rows.Writes;
        rig.Evaluated.Clear();
        rig.Queries.Clear();

        var again = await rig.RunAsync();

        again.Status.Should().Be(JobStatus.Completed);
        rig.Store.Rows.Writes.Should().Be(writes);
        rig.Evaluated.Should().BeEmpty();
        rig.Queries.Should().BeEmpty("the stored run is found before the Actions are read");
    }

    [Fact(DisplayName = "413a-4 (must-fire): a release that is no longer the applied one ends the run with nothing read or written")]
    public async Task ASupersededRelease_DoesNothing()
    {
        var rig = await JobRig.CreateAsync();

        var outcome = await rig.RunAsync(payload: new RecalculatePayload(Guid.Parse("413a4000-0000-4000-8000-0000000000e1")));

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.Queries.Should().BeEmpty();
        rig.Store.NothingStored.Should().BeTrue();
    }

    [Fact(DisplayName = "413a-4 (must-fire): no applied release is retried (Failure), nothing written")]
    public async Task NoAppliedRelease_IsRetried()
    {
        var rig = await JobRig.CreateAsync(import: false);

        var outcome = await rig.RunAsync();

        outcome.Status.Should().Be(JobStatus.Failed);
        outcome.ErrorMessage.Should().Be(RecalculationJobHandler.ReleaseUnavailableCode);
        rig.Store.NothingStored.Should().BeTrue();
    }

    [Fact(DisplayName = "413a decision 4 (must-fire): more than 5,000 affected Actions is refused too_large before any evaluation; nothing stored")]
    public async Task TooManyActions_AreRefused()
    {
        var rig = await JobRig.CreateAsync();
        rig.Affected = Enumerable.Range(1, RecalculationChangeSet.MaxItems + 1).Select(i => new Guid($"413a4000-0000-4000-8000-{i:D12}")).ToList();

        var outcome = await rig.RunAsync();

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(ChangeSetStoreCodes.TooLarge);
        rig.Evaluated.Should().BeEmpty();
        rig.Store.NothingStored.Should().BeTrue();
    }

    [Fact(DisplayName = "413a-4 (must-not-fire): no affected Action stores nothing")]
    public async Task NoAffectedAction_StoresNothing()
    {
        var rig = await JobRig.CreateAsync();
        rig.Affected = [];

        (await rig.RunAsync()).Status.Should().Be(JobStatus.Completed);
        rig.Store.NothingStored.Should().BeTrue();
    }

    [Fact(DisplayName = "413a-4: the affected Actions are the source Actions of engine rows this application created under another release")]
    public async Task TheAffectedActionsQuery_IsEngineRowsOfThisApp_UnderAnotherRelease()
    {
        var rig = await JobRig.CreateAsync();
        rig.Affected = [];

        await rig.RunAsync();

        var query = rig.Queries.Single();
        query.EntityName.Should().Be(EngineEventColumns.Table);
        query.Distinct.Should().BeTrue();
        query.TopCount.Should().Be(RecalculationChangeSet.MaxItems + 1);
        query.Criteria.Conditions.Select(c => (c.AttributeName, c.Operator, string.Join(",", c.Values))).Should().BeEquivalentTo(new[]
        {
            (EngineEventColumns.Source, ConditionOperator.Equal, EngineEventColumns.EngineSourceValue.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            (EngineEventColumns.ReleaseId, ConditionOperator.NotEqual, RulesReleaseFiles.ReleaseId),
            (EngineEventColumns.SourceAction, ConditionOperator.NotNull, string.Empty),
            ("createdby", ConditionOperator.Equal, W.App.ToString()),
        });
    }

    // ── The payload: ids only, the run id derived on the server ──

    [Theory(DisplayName = "ADR-015 / pass 2 (must-fire, seeding proof): a payload that is not exactly { ruleSetId } is poisoned; a run id is never taken from it")]
    [InlineData("{}")]
    [InlineData("{\"ruleSetId\":\"00000000-0000-0000-0000-000000000000\"}")]
    [InlineData("{\"ruleSetId\":\"RULESET\",\"runId\":\"413a4000-0000-4000-8000-0000000000f1\"}")]
    [InlineData("{\"ruleSetId\":\"RULESET\",\"rollbackRunId\":\"413a4000-0000-4000-8000-0000000000f2\"}")]
    public async Task APayloadThatIsNotExactlyARuleSet_IsPoisoned(string json)
    {
        var rig = await JobRig.CreateAsync();
        var job = RecalculationJobHandler.CreateJob(new RecalculatePayload(RulesStoreRig.RuleSetId), "corr-413a4");
        job.Payload = JsonDocument.Parse(json.Replace("RULESET", RulesStoreRig.RuleSetId.ToString("D"), StringComparison.Ordinal));

        var outcome = await rig.Handler(production: true).ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(RecalculationJobHandler.PayloadInvalidCode);
        rig.Store.NothingStored.Should().BeTrue();
    }

    [Fact(DisplayName = "ADR-004: the job is keyed on its run (derived from the rule set), carries ids only, and the run id is deterministic")]
    public void TheJob_IsKeyedOnItsRun()
    {
        var a = RecalculationJobHandler.CreateJob(new RecalculatePayload(RulesStoreRig.RuleSetId), "corr-1");
        var b = RecalculationJobHandler.CreateJob(new RecalculatePayload(RulesStoreRig.RuleSetId), "corr-2");
        var runId = RecalculationJobHandler.RunIdFor(RulesStoreRig.RuleSetId);

        a.JobType.Should().Be("rules.recalculate");
        a.IdempotencyKey.Should().Be(b.IdempotencyKey).And.Be($"rules-recalc-{runId:N}");
        a.JobId.Should().NotBe(b.JobId);
        a.Payload!.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal("ruleSetId");
        RecalculationJobHandler.RunIdFor(Guid.Parse("413a4000-0000-4000-8000-0000000000e1")).Should().NotBe(runId);
        FluentActions.Invoking(() => RecalculationJobHandler.RunIdFor(Guid.Empty)).Should().Throw<ArgumentException>();
    }

    // ── The release handler ──

    [Fact(DisplayName = "413a decision 6 (must-fire): applying a release enqueues rules.recalculate with the rule set id only; a re-import enqueues the same run")]
    public async Task ApplyingARelease_EnqueuesItsRecalculation()
    {
        var jobs = Jobs(out var submitted);
        var handler = new RecalculationReleaseHandler(jobs.Object, NullLogger<RecalculationReleaseHandler>.Instance);
        var rules = new RulesStoreRig(handlers: handler);

        (await rules.ImportAsync()).Outcome.Should().Be(ReleaseImportOutcome.Applied);
        await rules.ImportAsync();

        submitted.Should().HaveCount(2);
        submitted.Should().OnlyContain(j => j.JobType == RecalculationJobHandler.JobTypeName
                                            && j.IdempotencyKey == RecalculationJobHandler.KeyFor(RecalculationJobHandler.RunIdFor(RulesStoreRig.RuleSetId)));
        submitted[0].Payload!.RootElement.GetRawText().Should().Be($"{{\"ruleSetId\":\"{RulesStoreRig.RuleSetId:D}\"}}");
    }

    // ── The registrations ──

    [Fact(DisplayName = "413a-4 (413a-2b): the change-set store asks THE registered owner resolver (the app-only singleton), and the job and release handler are registered")]
    public async Task TheRegistrations_UseTheRegisteredSingletonResolver()
    {
        var storeRig = new ChangeSetStoreRig();
        var services = new ServiceCollection().AddLogging()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddRulesModule();
        services.AddSingleton(storeRig.Rows.Mock.Object);
        services.AddSingleton(storeRig.Files.Service);
        services.AddSingleton(storeRig.Files.Owners.Object);
        services.AddSingleton(Jobs(out _).Object);

        services.Should().ContainSingle(d => d.ServiceType == typeof(ChangeSetStore) && d.Lifetime == ServiceLifetime.Scoped && d.ImplementationFactory != null);
        services.Where(d => d.ServiceType == typeof(IJobHandler)).Select(d => d.ImplementationType).Should().Contain(typeof(RecalculationJobHandler));
        services.Where(d => d.ServiceType == typeof(IReleaseImportedHandler)).Select(d => d.ImplementationType).Should().Contain(typeof(RecalculationReleaseHandler));
        services.Should().ContainSingle(d => d.ServiceType == typeof(RecalculationService) && d.Lifetime == ServiceLifetime.Scoped);
        services.Should().ContainSingle(d => d.ServiceType == typeof(RollbackService) && d.Lifetime == ServiceLifetime.Scoped);
        new ServiceCollection().AddRecordOwnershipResolverForTest().Single().Lifetime.Should().Be(ServiceLifetime.Singleton);

        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<ChangeSetStore>();

        (await store.SaveAsync(ChangeSets.Mixed(), null, CancellationToken.None)).Outcome.Should().Be(ChangeSetSaveOutcome.Stored);
        storeRig.Files.OwnerContexts.Select(q => q.ChildEntityLogicalName).Should().Equal("sprk_rulesimulation", StoredFileSchema.Entity);
        storeRig.Files.OwnerContexts.Should().OnlyContain(q => q.RulesChangeSet);
    }

    private static Mock<JobSubmissionService> Jobs(out List<JobContract> submitted)
    {
        var list = new List<JobContract>();
        submitted = list;
        var options = new Mock<IOptions<ServiceBusOptions>>();
        options.Setup(o => o.Value).Returns(new ServiceBusOptions
        {
            QueueName = "test-jobs",
            CommunicationQueueName = "test-comms",
            ConnectionString = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v",
        });
        var jobs = new Mock<JobSubmissionService>(MockBehavior.Strict, options.Object, Mock.Of<ILogger<JobSubmissionService>>(), new Mock<ServiceBusClient>().Object);
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Returns<JobContract, CancellationToken>((job, _) =>
            {
                list.Add(job);
                return Task.CompletedTask;
            });
        return jobs;
    }

    /// <summary>The job over the real compute, store and rules store; the affected-Action read is a recorded fake.</summary>
    private sealed class JobRig
    {
        private JobRig()
        {
            _runOwners.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(RecordOwnerResolution.Owned(Guid.Parse("413a4000-0000-4000-8000-0000000000aa")));
            ActionPlanEvaluatorTests.Rig.SupportRunSearch(Runs, RunQueries);
            foreach (var action in new[] { W.Action, W.OtherAction })
                Runs.AddAction(action, "US.PAT.OA.NONFINAL.MAILED", new DateTime(2026, 12, 1));
            Selection.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(W.App);
            Selection.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Returns<QueryExpression, CancellationToken>((query, _) =>
                {
                    // Task 405ad: the Actions themselves, for whether they were corrected.
                    if (query.Criteria.Conditions.Any(c => c.AttributeName == "sprk_eventid"))
                        return World.Dataverse.RetrieveMultipleAsync(query, CancellationToken.None);
                    Queries.Add(query);
                    return Task.FromResult(new EntityCollection(Affected
                        .Select(id => new Entity(EngineEventColumns.Table, Guid.NewGuid()) { [EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, id) })
                        .ToList()));
                });
        }

        public RecalculationWorld World { get; } = new();

        public ChangeSetStoreRig Store { get; } = new();

        public RulesStoreRig Rules { get; } = new();

        public Mock<IGenericEntityService> Selection { get; } = new(MockBehavior.Strict);

        public List<QueryExpression> Queries { get; } = [];

        public List<Guid> Affected { get; set; } = [W.Action];

        public List<Guid> Evaluated { get; } = [];

        public Func<Guid, OutcomePlan?> Plans { get; set; } = _ => null;

        /// <summary>The production evaluator's rows: the Actions and their runs (separate from the compute world's Task rows).</summary>
        public RunRowsFake Runs { get; } = new();

        public List<QueryExpression> RunQueries { get; } = [];

        private readonly Mock<IRecordOwnershipResolver> _runOwners = new();

        private RunRecorder Recorder => new(Runs.Service, _runOwners.Object, Rules.Time, NullLogger<RunRecorder>.Instance);

        /// <summary>The Action as the evaluate job left it: its link to <paramref name="right"/> and its intact evaluate run for it.</summary>
        public async Task EvaluatedForAsync(Guid actionId, Guid right)
        {
            Runs.Rows[actionId][EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", right);
            var start = await Recorder.StartAsync(new RulesRunState
            {
                RunId = RunRecorder.RunIdFor(actionId, right, ActionPlanEvaluator.TrustedPassKey),
                ActionEventId = actionId,
                RightId = right,
                PassKey = ActionPlanEvaluator.TrustedPassKey,
                ActionTypeCode = "US.PAT.OA.NONFINAL.MAILED",
                AsOf = "2026-12-09",
                EvaluatedAt = "2026-12-09T09:00:00Z",
            }, "corr-413a4", CancellationToken.None);
            start.Created.Should().BeTrue();
        }

        /// <summary>The production evaluator's settings loader (null: no settings service, the unversioned run).</summary>
        public DocketingRunSettingsLoader? Settings { get; set; }

        /// <summary>Builds the fact resolver when the job resolves it (a throw is a resolver that cannot be built in this environment).</summary>
        public Func<IFactResolver> Facts { get; set; } = () => new FixtureFactResolver(RulesFactTestSupport.Options(), RulesFactTestSupport.Environment());

        public Guid RunId => RecalculationJobHandler.RunIdFor(RulesStoreRig.RuleSetId);

        public Entity Row => Store.Rows.Rows[ReleaseManifestRow.RecalculationSimulationIdFor(RunId)];

        public static async Task<JobRig> CreateAsync(bool import = true)
        {
            var rig = new JobRig();
            if (import)
                (await rig.Rules.ImportAsync()).Outcome.Should().Be(ReleaseImportOutcome.Applied);
            return rig;
        }

        /// <summary>One engine Task (member m1) on the Action, created by a v1 evaluation under the earlier release.</summary>
        public async Task DocketAsync() =>
            (await World.EvaluateAsync(W.Plan(W.Release1, W.TaskIntent("m1", 1, Due, Final)), Guid.Parse("413a4000-0000-4000-8000-0000000e0001"), W.Release1))
                .State.Should().Be(Sprk.Bff.Api.Services.Rules.Evaluation.PlanExecutionState.Executed);

        public RecalculationJobHandler Handler(bool production = false)
        {
            var provider = Provider();
            return production
                ? new RecalculationJobHandler(provider, World.Log.For<RecalculationJobHandler>())
                : new RecalculationJobHandler(provider, World.Log.For<RecalculationJobHandler>())
                {
                    Evaluator = (id, release, _) =>
                    {
                        Evaluated.Add(id);
                        return Task.FromResult(Plans(id) is { } plan
                            ? ActionPlanEvaluation.Evaluated(plan, release, RecalculationWorld.Right) with { Renewal = World.RenewalOf(plan) }
                            : ActionPlanEvaluation.Unevaluated(ActionEvaluationCodes.RightNoRun));
                    },
                };
        }

        public IServiceProvider Provider() =>
            new ServiceCollection()
                .AddSingleton(Selection.Object)
                .AddSingleton(Store.Store)
                .AddSingleton(World.Service())
                .AddSingleton(World.Judge())
                .AddSingleton(Rules.Store)
                .AddSingleton(new ActionPlanEvaluator(Runs.Service, Recorder, Rules.Store, Rules.Time, new RenewalInputsDouble(Runs.Service), NullLogger<ActionPlanEvaluator>.Instance, Settings))
                .AddScoped(_ => Facts())
                .BuildServiceProvider();

        public Task<JobOutcome> RunAsync(bool production = false, RecalculatePayload? payload = null) =>
            Handler(production).ProcessAsync(
                RecalculationJobHandler.CreateJob(payload ?? new RecalculatePayload(RulesStoreRig.RuleSetId), "corr-413a4"), CancellationToken.None);
    }
}

internal static class RecalculationRegistrationTestExtensions
{
    /// <summary>The production resolver registration, as the BFF makes it (to read its lifetime).</summary>
    public static IServiceCollection AddRecordOwnershipResolverForTest(this IServiceCollection services) =>
        Sprk.Bff.Api.Services.Dataverse.Extensions.MetadataServiceExtensions.AddRecordOwnershipResolver(services);
}
