using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Sprk.Bff.Api.Tests.TestInfrastructure;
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

    /// <summary>The as-of the trusted run recorded: not the rig clock's date (2026-12-09), so a plan evaluated as of "now" is told apart.</summary>
    private const string TrustedAsOf = "2026-11-02";

    // ── Must-not-fire ──

    [Fact(DisplayName = "Ruling (b) (must-not-fire): an intact evaluate run whose right is the Action's link is trusted, and the Action is evaluated for it")]
    public async Task AnIntactRunMatchingTheLink_IsEvaluated()
    {
        var rig = await Rig.CreateAsync(link: Right);
        await rig.RunAsync(Right);
        var writes = rig.Writes;

        var result = await rig.EvaluateAsync();

        result.Code.Should().BeNull();
        result.Plan.Should().NotBeNull();
        result.RightId.Should().Be(Right, "task 411c S2: the evaluation carries the trusted run's right, which recalculation compares each Task's own right with");
        result.ReleaseId.Should().Be(RulesReleaseFiles.ReleaseId);
        result.Plan!.Source.ActionId.Should().Be(EvaluationRig.ActionId.ToString("D"));
        result.Plan.AsOf.Should().Be(new LocalDate(2026, 11, 2), "the plan is evaluated as of the trusted run's own as-of, not the clock (F3)");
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

        var result = await rig.EvaluateAsync();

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

        var result = await rig.EvaluateAsync();

        result.Code.Should().Be(ActionEvaluationCodes.RightLinkMismatch);
    }

    [Fact(DisplayName = "Ruling (b) (must-fire): two intact evaluate runs naming different rights are unevaluated, even when the link names one of them")]
    public async Task TwoRunsNamingDifferentRights_AreUnevaluated()
    {
        var rig = await Rig.CreateAsync(link: Right);
        await rig.RunAsync(Right);
        await rig.RunAsync(OtherRight);

        var result = await rig.EvaluateAsync();

        result.Plan.Should().BeNull();
        result.Code.Should().Be(ActionEvaluationCodes.RightLinkMismatch);
    }

    [Fact(DisplayName = "Ruling (b) (must-fire, seeding proof): a person-modified run is not trusted: unevaluated")]
    public async Task APersonModifiedRun_IsNotTrusted()
    {
        var rig = await Rig.CreateAsync(link: Right);
        var runId = await rig.RunAsync(Right);
        rig.Rows.PersonWrite(runId, new Dictionary<string, object> { ["sprk_progress"] = 50 });

        var result = await rig.EvaluateAsync();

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

        var result = await rig.EvaluateAsync();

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

        var result = await rig.EvaluateAsync();

        result.Code.Should().Be(ActionEvaluationCodes.RightRunUntrusted);
    }

    [Fact(DisplayName = "Ruling (b) (must-fire): no evaluate run is unevaluated, whatever the link says")]
    public async Task NoEvaluateRun_IsUnevaluated()
    {
        var rig = await Rig.CreateAsync(link: Right);

        var result = await rig.EvaluateAsync();

        result.Plan.Should().BeNull();
        result.Code.Should().Be(ActionEvaluationCodes.RightNoRun);
        (await rig.Evaluator.CheckRightAsync(EvaluationRig.ActionId, Right, CancellationToken.None)).Should().Be(ActionRightCheck.Unavailable);
    }

    [Fact(DisplayName = "Ruling (b) (must-fire): the interactive commit's run is not the Action's evaluate run (its right came from a request)")]
    public async Task AnInteractiveRun_IsNotTheEvaluateRun()
    {
        var rig = await Rig.CreateAsync(link: Right);
        await rig.RunAsync(Right, InteractiveRulesService.PassKey);

        var result = await rig.EvaluateAsync();

        result.Code.Should().Be(ActionEvaluationCodes.RightNoRun);
    }

    [Fact(DisplayName = "411c ruling B (must-fire): an Action with only an intact IP member run is unevaluated right_run_ipmember (#4340), a final, counted code")]
    public async Task AnIpMemberRunAlone_IsUntrusted_UntilIp037b()
    {
        var rig = await Rig.CreateAsync(link: Right);
        await rig.RunAsync(Right, ActionPlanEvaluator.IpMemberPassKey);
        var writes = rig.Writes;

        var result = await rig.EvaluateAsync();

        result.Plan.Should().BeNull();
        result.Code.Should().Be(ActionEvaluationCodes.RightRunIpMemberUntrusted);
        ActionEvaluationCodes.Final.Should().Contain(ActionEvaluationCodes.RightRunIpMemberUntrusted, "recalculation counts it");
        ActionEvaluationCodes.All.Should().OnlyContain(c => c.Length <= 50).And.OnlyHaveUniqueItems();
        rig.Writes.Should().Be(writes, "nothing evaluated, nothing written");
    }

    [Fact(DisplayName = "411c ruling B (must-not-fire): an intact evaluate run beside an IP member run is still trusted")]
    public async Task AnIpMemberRun_BesideAnEvaluateRun_LeavesTheEvaluateRunTrusted()
    {
        var rig = await Rig.CreateAsync(link: Right);
        await rig.RunAsync(Right);
        await rig.RunAsync(Right, ActionPlanEvaluator.IpMemberPassKey);

        var result = await rig.EvaluateAsync();

        result.Code.Should().BeNull();
        result.Plan.Should().NotBeNull();
    }

    [Fact(DisplayName = "413a-4: the release loads once with its id; settings that cannot be read are the passing settings_unavailable; a missing Action is not_found")]
    public async Task TheReleaseLoad_AndAMissingAction()
    {
        var rig = await Rig.CreateAsync(link: Right);

        (await rig.Evaluator.LoadReleaseAsync(CancellationToken.None)).ReleaseId.Should().Be(RulesReleaseFiles.ReleaseId);
        var unreadable = new Mock<IGenericEntityService>();
        unreadable.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("throttled"));
        var withSettings = new ActionPlanEvaluator(rig.Rows.Service, rig.Eval.Recorder, rig.Eval.Store.Store, rig.Eval.Time, rig.Renewals,
            NullLogger<ActionPlanEvaluator>.Instance, new DocketingRunSettingsLoader(new DocketingSettingsStore(unreadable.Object)));
        var load = await withSettings.LoadReleaseAsync(CancellationToken.None);
        load.Index.Should().BeNull();
        load.Code.Should().Be(ActionEvaluationCodes.SettingsUnavailable);
        ActionEvaluationCodes.Final.Should().NotContain(ActionEvaluationCodes.SettingsUnavailable);
        (await rig.EvaluateAsync(Guid.Parse("413a4000-0000-4000-8000-00000000a404"))).Code.Should().Be(ActionEvaluationCodes.ActionNotFound);
    }

    [Fact(DisplayName = "F1-2 (must-fire, seeding proof): a type code edited after the trusted run is unevaluated type_mismatch")]
    public async Task ATypeCodeChangedAfterTheRun_IsATypeMismatch()
    {
        var rig = await Rig.CreateAsync(link: Right);
        await rig.RunAsync(Right);
        rig.Rows.PersonWrite(EvaluationRig.ActionId, new Dictionary<string, object> { ["sprk_eventtypecode"] = "US.PAT.NOA.MAILED" });

        var result = await rig.EvaluateAsync();

        result.Plan.Should().BeNull();
        result.Code.Should().Be(ActionEvaluationCodes.TypeMismatch);
    }

    [Fact(DisplayName = "405h must-fire: an engine Action that does not match its seal is unevaluated with the seal code; verified, it is evaluated")]
    public async Task AnEngineActionThatIsNotVerified_IsNotEvaluated()
    {
        var rig = await Rig.CreateAsync(link: Right);
        await rig.RunAsync(Right);
        var action = rig.Rows.Rows[EvaluationRig.ActionId];
        foreach (var (column, value) in Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events.EventOutcomeTestData.EngineRow(action.Id).Attributes)
        {
            if (!action.Contains(column))
                action[column] = value;
        }

        action["createdby"] = new EntityReference("systemuser", RunRowsFake.AppIdentity);
        action[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Right);
        action.Sealed();
        (await rig.EvaluateAsync()).Code.Should().BeNull("the test's premise");

        action["sprk_basedate"] = new DateTime(2027, 1, 2);

        var result = await rig.EvaluateAsync();
        (result.Plan, result.Code).Should().Be((null, Sprk.Bff.Api.Services.Rules.Execution.Core.ExecutorCodes.SealRefused));
    }

    /// <summary>The rig's Action as one the engine recorded: its stamps, its own right <paramref name="sealedRight"/> and the seal over all of it, the link included.</summary>
    private static async Task<Rig> EngineActionAsync(Guid? sealedRight, Guid? link)
    {
        var rig = await Rig.CreateAsync(link);
        await rig.RunAsync(Right);
        var action = rig.Rows.Rows[EvaluationRig.ActionId];
        foreach (var (column, value) in Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events.EventOutcomeTestData.EngineRow(action.Id).Attributes)
        {
            if (!action.Contains(column))
                action[column] = value;
        }

        action["createdby"] = new EntityReference("systemuser", RunRowsFake.AppIdentity);
        if (sealedRight is { } right)
            action[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, right);
        action.Sealed();
        return rig;
    }

    [Theory(DisplayName = "405ad must-not-fire: an engine Action has no link and is evaluated for its sealed right; a link to that same right changes nothing")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnEngineAction_IsEvaluatedForItsSealedRight(bool linked)
    {
        var rig = await EngineActionAsync(Right, linked ? Right : null);

        var result = await rig.EvaluateAsync();

        (result.Code, result.RightId).Should().Be((null, (Guid?)Right));
        result.Plan.Should().NotBeNull();
        (await rig.Evaluator.CheckRightAsync(EvaluationRig.ActionId, Right, CancellationToken.None)).Should().Be(ActionRightCheck.Matches);
    }

    [Theory(DisplayName = "405ad must-fire: an engine Action whose sealed right is not its run's, whatever its link says, or that also has a link to another right, is a mismatch")]
    [InlineData(true, null)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task AnEngineActionWithTwoRights_IsAMismatch(bool sealedIsAnother, bool? linkIsTheRuns)
    {
        var rig = await EngineActionAsync(sealedIsAnother ? OtherRight : Right, linkIsTheRuns is { } same ? same ? Right : OtherRight : null);

        var result = await rig.EvaluateAsync();

        (result.Plan, result.Code).Should().Be((null, ActionEvaluationCodes.RightLinkMismatch));
    }

    [Theory(DisplayName = "405ad must-fire: an engine Action with no right of its own, one that is not the application's, and one that does not match its seal have a code each, never the link's right, and each may be counted")]
    [InlineData("no right", EvaluateActionJobHandler.EngineRightMissingCode)]
    [InlineData("a person's row", EvaluateActionJobHandler.EngineActionUntrustedCode)]
    [InlineData("changed", Sprk.Bff.Api.Services.Rules.Execution.Core.ExecutorCodes.SealRefused)]
    public async Task AnEngineActionWithoutATrustedRight_HasItsOwnCode(string how, string code)
    {
        var rig = await EngineActionAsync(how == "no right" ? null : Right, link: Right);
        if (how == "a person's row")
            rig.Rows.Rows[EvaluationRig.ActionId]["createdby"] = new EntityReference("systemuser", Guid.NewGuid());
        else if (how == "changed")
            rig.Rows.Rows[EvaluationRig.ActionId][EngineEventColumns.RuleVersion] = "9";

        var result = await rig.EvaluateAsync();

        (result.Plan, result.Code).Should().Be((null, code));
        ActionEvaluationCodes.Final.Should().Contain(code);
        new[] { EvaluateActionJobHandler.EngineRightMissingCode, EvaluateActionJobHandler.EngineActionUntrustedCode,
            Sprk.Bff.Api.Services.Rules.Execution.Core.ExecutorCodes.SealRefused, ActionEvaluationCodes.RightLinkMismatch }.Should().OnlyHaveUniqueItems();
    }

    [Fact(DisplayName = "F1-2 (must-not-fire): the same type code with surrounding spaces is not a mismatch (trimmed, ordinal)")]
    public async Task TheSameTypeCodeTrimmed_IsNotAMismatch()
    {
        var rig = await Rig.CreateAsync(link: Right);
        await rig.RunAsync(Right);
        rig.Rows.PersonWrite(EvaluationRig.ActionId, new Dictionary<string, object> { ["sprk_eventtypecode"] = $"  {Trigger} " });

        (await rig.EvaluateAsync()).Code.Should().BeNull();
    }

    [Fact(DisplayName = "F3 (must-fire): more than 50 run rows naming the Action are right_run_untrusted (not judged one by one)")]
    public async Task MoreThanFiftyRuns_AreUntrusted()
    {
        var rig = await Rig.CreateAsync(link: Right);
        for (var i = 0; i <= RunRecorder.MaxRunsOfAction; i++)
            await rig.RunAsync(Guid.Parse($"413a4000-0000-4000-8000-{i + 1:D12}"));

        (await rig.EvaluateAsync()).Code.Should().Be(ActionEvaluationCodes.RightRunUntrusted);
    }

    [Theory(DisplayName = "F3 (must-fire): a person-changed run of ANOTHER pass beside an intact evaluate run fails the Action closed")]
    [InlineData(InteractiveRulesService.PassKey)]
    [InlineData("docket-build-413a4")]
    public async Task APersonChangedRunOfAnotherPass_FailsTheActionClosed(string passKey)
    {
        var rig = await Rig.CreateAsync(link: Right);
        await rig.RunAsync(Right);
        var other = await rig.RunAsync(Right, passKey);
        rig.Rows.PersonWrite(other, new Dictionary<string, object> { ["sprk_progress"] = 50 });

        (await rig.EvaluateAsync()).Code.Should().Be(ActionEvaluationCodes.RightRunUntrusted);
    }

    [Fact(DisplayName = "412 ruling 2 (must-fire): an IP-shaped Action (app-created, unstamped) is re-evaluated on its evaluate run's right; a changed current right is right_link_mismatch")]
    public async Task AnIpShapedAction_IsReEvaluatedOnItsRunsRight_AndAChangedRightIsRefused()
    {
        // The creating Action as IP writes it: app-only for nobody, active, no origin 5, no stamps, no engine right, its right link set.
        var rig = await Rig.CreateAsync(link: Right);
        var action = rig.Rows.Rows[EvaluationRig.ActionId];
        action["sprk_eventtypecode"] = "ASSET.FILING.RECORDED";
        action["createdby"] = new EntityReference("systemuser", RunRowsFake.AppIdentity);
        action["modifiedby"] = new EntityReference("systemuser", RunRowsFake.AppIdentity);
        action[EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.StateActive);
        EvaluateActionJobHandler.ClaimsEngine(action).Should().BeFalse("IP's creating Action is not an engine row");
        rig.AddIpRight(Right, action.GetAttributeValue<DateTime>("sprk_basedate")); // uac-r2 IP 062 F2: the base date is the right's own

        // Its run, as the job IP's raise enqueues makes it (the default pass; no pass key, no as-of).
        var outcome = await rig.Eval.Handler().ProcessAsync(EvaluationRig.Job(new EvaluateActionPayload(EvaluationRig.ActionId, Right)), CancellationToken.None);
        outcome.Status.Should().Be(Sprk.Bff.Api.Services.Jobs.JobStatus.Completed);

        var evaluated = await rig.EvaluateAsync();
        evaluated.Code.Should().BeNull();
        evaluated.RightId.Should().Be(Right, "re-evaluated on the right its trusted run recorded");

        // The Action's current right changes (a re-file through the BFF, the application's own write): never evaluated on the new right.
        rig.Rows.ForeignWrite(EvaluationRig.ActionId, new Dictionary<string, object>
        {
            [EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", OtherRight),
        });
        var writes = rig.Writes;

        var refiled = await rig.EvaluateAsync();

        refiled.Plan.Should().BeNull();
        refiled.RightId.Should().BeNull();
        refiled.Code.Should().Be(ActionEvaluationCodes.RightLinkMismatch);
        (await rig.Evaluator.TrustedRightAsync(EvaluationRig.ActionId, CancellationToken.None)).Code.Should().Be(ActionEvaluationCodes.RightLinkMismatch);
        rig.Writes.Should().Be(writes, "nothing written, no run started");
    }

    [Theory(DisplayName = "uac-r2 IP 062 F2 (must-fire): IP's creating Action whose base date a person edited after its run, or whose right's date changed, is base_date_mismatch (final) and not evaluated")]
    [InlineData("action")]
    [InlineData("right")]
    [InlineData("right-cleared")]
    public async Task AnIpAction_WhoseBaseDateIsNotItsRightsDate_IsNotEvaluated(string edited)
    {
        var rig = await IpShapedRigAsync();
        switch (edited)
        {
            case "action": rig.Rows.Rows[EvaluationRig.ActionId]["sprk_basedate"] = new DateTime(2020, 1, 1); break;
            case "right": rig.Rows.Rows[Right][IpCreatingActionColumns.RightFilingDate] = new DateTime(2020, 1, 1); break;
            default: rig.Rows.Rows[Right].Attributes.Remove(IpCreatingActionColumns.RightFilingDate); break;
        }

        var evaluated = await rig.EvaluateAsync();

        evaluated.Plan.Should().BeNull();
        evaluated.Code.Should().Be(ActionEvaluationCodes.BaseDateMismatch);
        ActionEvaluationCodes.Final.Should().Contain(evaluated.Code!, "recalculation counts it");
    }

    [Theory(DisplayName = "uac-r2 IP 062 F2 review F1 (must-fire): a person who edits the code after the run (unmapped, a case variant, or the other mapped code with the right's date for it) is base_date_mismatch, not accepted on the edited code")]
    [InlineData("ASSET.REGISTRATION.RECORDED", "edited")]
    [InlineData("asset.filing.recorded", "edited")]
    [InlineData("ASSET.NATIONAL_PHASE_ENTRY.RECORDED", "otherColumn")]
    [InlineData("ASSET.REGISTRATION.RECORDED", "unchanged")]
    [InlineData("ASSET.NATIONAL_PHASE_ENTRY.RECORDED", "unchanged")]
    public async Task AnIpAction_WhoseCodeWasEdited_IsNotEvaluated(string editedCode, string date)
    {
        var rig = await IpShapedRigAsync();
        rig.Rows.Rows[Right][IpCreatingActionColumns.RightNationalPhaseEntryDate] = new DateTime(2029, 5, 5);
        var action = rig.Rows.Rows[EvaluationRig.ActionId];
        action["sprk_eventtypecode"] = editedCode;
        action["sprk_basedate"] = date switch
        {
            "otherColumn" => new DateTime(2029, 5, 5),
            "edited" => new DateTime(2020, 1, 1),
            _ => action["sprk_basedate"], // the code alone is edited
        };

        var evaluated = await rig.EvaluateAsync();

        evaluated.Plan.Should().BeNull();
        evaluated.Code.Should().BeOneOf(ActionEvaluationCodes.BaseDateMismatch, ActionEvaluationCodes.TypeMismatch);
        ActionEvaluationCodes.Final.Should().Contain(evaluated.Code!);
    }

    [Fact(DisplayName = "uac-r2 IP 062 F2: a fault reading the right's date is base_date_unavailable (passing: retried, nothing stored), never an evaluation")]
    public async Task AnIpAction_ARightDateReadFault_IsPassing()
    {
        var rig = await IpShapedRigAsync();
        rig.Rows.Mock.Setup(e => e.RetrieveAsync(IpCreatingActionColumns.RightTable, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("down"));

        var evaluated = await rig.EvaluateAsync();

        evaluated.Plan.Should().BeNull();
        evaluated.Code.Should().Be(ActionEvaluationCodes.BaseDateUnavailable);
        ActionEvaluationCodes.Final.Should().NotContain(evaluated.Code!);
        ActionEvaluationCodes.All.Should().Contain(evaluated.Code!);
    }

    [Fact(DisplayName = "uac-r2 IP 062 F2 (must-not-fire): an unchanged IP Action evaluates; an Action this application did not create is not checked")]
    public async Task AnUnchangedIpAction_Evaluates_AndAPersonsActionIsNotChecked()
    {
        var rig = await IpShapedRigAsync();
        (await rig.EvaluateAsync()).Code.Should().BeNull();

        rig.Rows.Rows[EvaluationRig.ActionId]["createdby"] = new EntityReference("systemuser", RunRowsFake.Person);
        rig.Rows.Rows[Right].Attributes.Remove(IpCreatingActionColumns.RightFilingDate);
        (await rig.EvaluateAsync()).Code.Should().BeNull("only IP's creating Action (app-created) is checked");
    }

    /// <summary>An IP-shaped creating Action (app-created, unstamped, ASSET.FILING.RECORDED) with its completed default-pass run and its right's filing date.</summary>
    private static async Task<Rig> IpShapedRigAsync()
    {
        var rig = await Rig.CreateAsync(link: Right);
        var action = rig.Rows.Rows[EvaluationRig.ActionId];
        action["sprk_eventtypecode"] = IpCreatingActionBaseDate.FilingCode;
        action["createdby"] = new EntityReference("systemuser", RunRowsFake.AppIdentity);
        action[EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.StateActive);
        rig.AddIpRight(Right, action.GetAttributeValue<DateTime>("sprk_basedate"));
        (await rig.Eval.Handler().ProcessAsync(EvaluationRig.Job(new EvaluateActionPayload(EvaluationRig.ActionId, Right)), CancellationToken.None))
            .Status.Should().Be(Sprk.Bff.Api.Services.Jobs.JobStatus.Completed);
        (await rig.EvaluateAsync()).Code.Should().BeNull("the precondition: an unchanged IP Action evaluates");
        return rig;
    }

    // ── Task 405n: what a renewal part was made from ──

    [Fact(DisplayName = "405n: a plan with a renewal part comes with what it was made from: the Action, the trusted run's family, the hash of the release and the period's fingerprint, which equals the facts of now")]
    public async Task ARenewalPart_ComesWithItsInputs()
    {
        var rig = await RenewalRigAsync();

        var evaluated = await rig.EvaluateAsync();

        evaluated.Code.Should().BeNull();
        var renewal = evaluated.Renewal!;
        renewal.Problem().Should().BeNull();
        (renewal.ActionId, renewal.FamilyId).Should().Be((EvaluationRig.ActionId, RenewalWorld.Family));
        renewal.ReleaseContentHash.Should().Be((await rig.Evaluator.LoadReleaseAsync(CancellationToken.None)).Index!.Key.ContentHash);
        (renewal.Inputs.ActionTypeCode, renewal.Inputs.ActionBaseDate, renewal.Inputs.ActionRightId).Should().Be((Registered, "2026-01-01", Right));
        renewal.Inputs.Periods.Should().Contain(p => p.RuleKey == RenewalInputsExecutionTests.FilingRule && p.Period == 1 && p.Fingerprint != null);

        RenewalInputsRead Now(int filingYear) => new(Registered, new LocalDate(2026, 1, 1), Right, renewal.ReleaseContentHash,
            RenewalInputsExecutionTests.FilingFacts(new LocalDate(filingYear, 3, 1)), []);
        RenewalInputsAnswer Compare(int filingYear) => RenewalInputsReader.Compare(renewal.Inputs, RenewalInputsExecutionTests.FilingRule, 1, Right, Now(filingYear)).Inputs;
        (Compare(2018), Compare(2019)).Should().Be((RenewalInputsAnswer.Equal, RenewalInputsAnswer.Changed));
    }

    [Theory(DisplayName = "405ag: a recalculation of an Action whose right is in another family than its trusted run names reads the right's facts, and what it keeps of the renewal names the family of now")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARunWhoseRightChangedFamily_ReadsItsFacts(bool switchedOn)
    {
        var newFamily = Guid.Parse("405a6000-0000-4000-8000-0000000000f2");
        var rig = await RenewalRigAsync(switchedOn);
        var unchanged = await rig.EvaluateAsync();
        var facts = new StubFactResolver(request => request.FamilyId is { } named && named != newFamily ? FactResolution.NotFound : FactResolution.Found(RenewalFacts(newFamily)));
        rig.Eval.Facts = facts;

        var evaluated = await rig.EvaluateAsync();

        evaluated.Code.Should().BeNull();
        facts.Requests.Should().ContainSingle().Which.Should().Match<FactRequest>(r => r.RightId == Right && r.FamilyId == null);
        PlanJson.Hash(evaluated.Plan!).Should().Be(PlanJson.Hash(unchanged.Plan!));
        (unchanged.Renewal!.FamilyId, evaluated.Renewal!.FamilyId).Should().Be((RenewalWorld.Family, newFamily));
        (await rig.Evaluator.TrustedRightAsync(EvaluationRig.ActionId, CancellationToken.None)).FamilyId.Should().Be(RenewalWorld.Family, "the trusted run keeps the family it named, as a record");
    }

    [Theory(DisplayName = "405ag: a recalculation whose right's family cannot be read now is not evaluated: it answers the family's own code, which the job tries again on and never stores, whichever way the renewal switch stands")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUnreadableFamily_IsRetried(bool switchedOn)
    {
        var rig = await RenewalRigAsync(switchedOn);
        rig.Eval.Facts = new StubFactResolver(_ => throw new IpFamilyUnreadException());

        var evaluated = await rig.EvaluateAsync();

        (evaluated.Plan, evaluated.Code).Should().Be((null, "rules.facts.family_unreadable"));
        ActionEvaluationCodes.Final.Should().NotContain(evaluated.Code!);
    }

    [Theory(DisplayName = "405n must-fire: the renewal rows cannot be read when the plan is made: with the renewal switch on the Action is not evaluated now (a passing code, so the job stores nothing); off, the plan goes on without its inputs")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InputsThatCannotBeRead_AreRetried_OnlyWhileTheySayAnything(bool switchedOn)
    {
        var rig = await RenewalRigAsync(switchedOn);
        rig.Rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == IpRenewalPeriodWriter.Table), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("throttled"));

        var evaluated = await rig.EvaluateAsync();

        evaluated.Renewal.Should().BeNull();
        evaluated.Code.Should().Be(switchedOn ? ExecutorCodes.RenewalInputsUnavailable : null);
        (evaluated.Plan is null).Should().Be(switchedOn);
        ActionEvaluationCodes.All.Should().Contain(ExecutorCodes.RenewalInputsUnavailable);
        ActionEvaluationCodes.Final.Should().NotContain(ExecutorCodes.RenewalInputsUnavailable);
    }

    [Fact(DisplayName = "405n (must-not-fire): a plan without a renewal part records nothing and does not read the renewal rows")]
    public async Task APlanWithoutARenewalPart_RecordsNothing()
    {
        var rig = await Rig.CreateAsync(link: Right);
        await rig.RunAsync(Right);

        var evaluated = await rig.EvaluateAsync();

        evaluated.Plan.Should().NotBeNull();
        evaluated.Renewal.Should().BeNull();
        rig.Queries.Should().NotContain(q => q.EntityName == IpRenewalPeriodWriter.Table);
    }

    private const string Registered = "ASSET.REGISTRATION.RECORDED";

    /// <summary>The right's facts, with <paramref name="family"/> as its family.</summary>
    private static Sprk.Bff.Api.Services.Rules.Facts.FactSnapshot RenewalFacts(Guid family) => new()
    {
        RightId = Right,
        FamilyId = family,
        ContractVersion = "1.6.0",
        ReferenceRelease = "test",
        AsOf = Instant.FromUtc(2026, 1, 1, 0, 0),
        ActionId = null,
        Source = FactSource.Ip,
        Facts = RenewalInputsExecutionTests.FilingFacts(new LocalDate(2018, 3, 1)),
        NullFacts = [],
    };

    /// <summary>The committed full release, a registration Action whose trusted run is there, and the real reader of the renewal inputs; the right has no renewal row yet.</summary>
    private static async Task<Rig> RenewalRigAsync(bool switchedOn = true)
    {
        var folder = Path.Combine(RulesReleaseFiles.ReleasesFolder, "2027.Q1-full-draft2");
        var rig = await Rig.CreateAsync(link: Right, (File.ReadAllBytes(Path.Combine(folder, "bundle.json")), File.ReadAllBytes(Path.Combine(folder, "manifest.json"))));
        var action = rig.Rows.Rows[EvaluationRig.ActionId];
        action["sprk_eventtypecode"] = Registered;
        action["sprk_basedate"] = new DateTime(2026, 1, 1);
        action["createdby"] = new EntityReference("systemuser", RunRowsFake.Person);
        rig.Eval.Facts = new StubFactResolver(_ => FactResolution.Found(RenewalFacts(RenewalWorld.Family)));
        rig.Rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == IpRenewalPeriodWriter.Table), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection());
        rig.Renewals = new RenewalInputsReader(rig.Rows.Service, new ServiceCollection().BuildServiceProvider(), rig.Eval.Time,
            RenewalGuards.Switch(switchedOn), NullLogger<RenewalInputsReader>.Instance);
        (await rig.Eval.RunAsync(new EvaluateActionPayload(EvaluationRig.ActionId, Right, FamilyId: RenewalWorld.Family))).Status.Should().Be(Sprk.Bff.Api.Services.Jobs.JobStatus.Completed);
        return rig;
    }

    /// <summary>The evaluator over <see cref="EvaluationRig"/>'s rows, recorder, facts and store; the run search answered over the rows.</summary>
    internal sealed class Rig
    {
        private Rig(EvaluationRig eval)
        {
            Eval = eval;
            Renewals = new RenewalInputsDouble(eval.Rows.Service);
            SupportRunSearch(eval.Rows, Queries);
        }

        public EvaluationRig Eval { get; }

        public RunRowsFake Rows => Eval.Rows;

        public List<QueryExpression> Queries { get; } = [];

        /// <summary>The IP right row with its filing date (the base date of <see cref="IpCreatingActionBaseDate.FilingCode"/>).</summary>
        public void AddIpRight(Guid right, DateTime filingDate)
        {
            var filingType = Guid.Parse("f1100000-0000-4000-8000-000000000413");
            Rows.Rows[right] = new Entity(IpCreatingActionColumns.RightTable, right)
            {
                [IpCreatingActionColumns.RightFilingType] = new EntityReference(IpCreatingActionColumns.FilingTypeTable, filingType),
                [IpCreatingActionColumns.RightFilingDate] = filingDate,
            };
            Rows.Rows[filingType] = new Entity(IpCreatingActionColumns.FilingTypeTable, filingType)
            {
                [IpCreatingActionColumns.CreatingActionCode] = IpCreatingActionBaseDate.FilingCode,
            };
        }

        /// <summary>Records what a plan's renewal parts were made from.</summary>
        public RenewalInputsReader Renewals { get; set; }

        public ActionPlanEvaluator Evaluator =>
            new(Rows.Service, Eval.Recorder, Eval.Store.Store, Eval.Time, Renewals, NullLogger<ActionPlanEvaluator>.Instance);

        /// <summary>Loads the release once, as the job does, and evaluates the Action against it as the background caller.</summary>
        public async Task<ActionPlanEvaluation> EvaluateAsync(Guid? actionId = null)
        {
            var evaluator = Evaluator;
            var load = await evaluator.LoadReleaseAsync(CancellationToken.None);
            load.Index.Should().NotBeNull(load.Code);
            return await evaluator.EvaluateAsync(actionId ?? EvaluationRig.ActionId, Eval.Facts, FactCaller.ForBackgroundRun(), load.Index!, CancellationToken.None);
        }

        /// <summary>Creates and updates so far.</summary>
        public int Writes => Rows.Calls.Count(c => c.StartsWith("create", StringComparison.Ordinal) || c.StartsWith("update", StringComparison.Ordinal)
                                                   || c.StartsWith("conditional", StringComparison.Ordinal));

        public static async Task<Rig> CreateAsync(Guid? link, (byte[] Bundle, byte[] Manifest)? release = null)
        {
            var rig = new Rig(await EvaluationRig.CreateAsync(release: release));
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
            AsOf = TrustedAsOf,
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
        /// at most TopCount rows. Any other condition fails the test. Only the run table: the engine open-block reads (task 411c S3) stay with
        /// <see cref="RunRowsFake"/>'s own answer.
        /// </summary>
        internal static void SupportRunSearch(RunRowsFake rows, List<QueryExpression> queries) =>
            rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == RunRecorder.RunEntity), It.IsAny<CancellationToken>()))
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
