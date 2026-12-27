using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Services.Rules.Timeline;
using Sprk.Bff.Api.Tests.Services.Rules.Timeline;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>
/// spaarke-rules-engine-r1 task 405ag, slice 6: the family of a right is the one the right has now. A job's payload and a stored run keep the family they
/// name as a record, and the facts are read for the right alone; a family a person names in a request is compared with the right's family now; and a family
/// that cannot be read is tried again. The real job, preview and timeline over IP's own fact source (<see cref="IpFactSource"/>), with doubles only at the
/// Dataverse boundary and for the access question.
/// </summary>
public sealed class RightsFamilyNowTests
{
    private const string Trigger = "US.PAT.OA.NONFINAL.MAILED";
    private static readonly DateTime BaseDate = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Right = IpFactsScenario.Open;
    private static readonly Guid Family = IpFactsScenario.FamilyId;
    private static readonly Guid NewFamily = IpFactsScenario.OtherFamilyId;

    private readonly IpFactsScenario _ip = new();

    private void MoveTheRight() => _ip.World.Row("sprk_ipright", Right)["sprk_familyid"] = new EntityReference("sprk_ipfamily", NewFamily);

    /// <summary>The family's row does not come back, or the query for it fails, until the returned action is run.</summary>
    private Action MakeTheFamilyUnreadable(string how)
    {
        var unreadable = true;
        _ip.World.Entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => unreadable && q.EntityName == "sprk_ipfamily"), It.IsAny<CancellationToken>()))
            .Returns(() => how == "no row" ? Task.FromResult(new EntityCollection()) : Task.FromException<EntityCollection>(new TimeoutException("dataverse")));
        return () => unreadable = false;
    }

    private IFactResolver Facts(CallerRecordAccessProbeDouble? access = null) =>
        new IpFactResolver(IpFactHarness.SourceFor(_ip, s => access ?? s.Insider()).Source, NullLogger<IpFactResolver>.Instance);

    // ── The job ──

    private async Task<EvaluationRig> JobRigAsync(IFactResolver? facts = null)
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, Trigger, BaseDate);
        rig.Facts = facts ?? Facts();
        return rig;
    }

    private static EvaluateActionPayload Payload(Guid? family) => new(EvaluationRig.ActionId, Right, FamilyId: family);

    [Fact(DisplayName = "405ag: a run whose right is in another family than the payload names reads the right's facts and finishes; the run keeps the payload's family as a record")]
    public async Task ARunWhoseRightChangedFamily_ReadsItsFacts()
    {
        MoveTheRight();
        var rig = await JobRigAsync();

        (await rig.RunAsync(Payload(Family))).Status.Should().Be(JobStatus.Completed);

        var state = rig.StoredState(EvaluationRig.RunId(Payload(Family)));
        state.FactSource.Should().Be(nameof(FactSource.Ip), "the facts were read");
        state.PlanHash.Should().NotBeNullOrEmpty();
        (state.Diagnostics ?? []).Should().NotContain(d => d.Kind == RunDiagnostics.FactsUnavailable().Kind);
        state.FamilyId.Should().Be(Family, "the stored family is a record of what the payload named");
    }

    [Fact(DisplayName = "405ag: a run taken up again after its right changed family reads the right's facts and finishes")]
    public async Task ARunTakenUpAgain_WhoseRightChangedFamily_ReadsItsFacts()
    {
        var rig = await JobRigAsync();
        var readable = MakeTheFamilyUnreadable("fault");
        (await rig.RunAsync(Payload(Family))).Status.Should().Be(JobStatus.Failed, "the test's premise: the first delivery stored the run and did not read the facts");
        rig.StoredState(EvaluationRig.RunId(Payload(Family))).FamilyId.Should().Be(Family);
        readable();
        MoveTheRight();

        (await rig.RunAsync(Payload(Family), deliveryCount: 2)).Status.Should().Be(JobStatus.Completed);

        rig.StoredState(EvaluationRig.RunId(Payload(Family))).PlanHash.Should().NotBeNullOrEmpty();
        rig.Rows.Runs.Should().ContainSingle();
    }

    [Fact(DisplayName = "405ag (must not fire): a run whose right is still in the family the payload names has the plan it has with no family named")]
    public async Task ARunWhoseFamilyIsUnchanged_AnswersAsBefore()
    {
        var named = await JobRigAsync();
        var unnamed = await JobRigAsync();

        (await named.RunAsync(Payload(Family))).Status.Should().Be(JobStatus.Completed);
        (await unnamed.RunAsync(Payload(null))).Status.Should().Be(JobStatus.Completed);

        var (one, other) = (named.StoredState(EvaluationRig.RunId(Payload(Family))), unnamed.StoredState(EvaluationRig.RunId(Payload(null))));
        one.PlanHash.Should().NotBeNullOrEmpty().And.Be(other.PlanHash);
        (one.Status, one.FactSource).Should().Be((other.Status, other.FactSource));
    }

    [Theory(DisplayName = "405ag: facts of another right are not found, also when that right is in the family the payload names: nothing is planned")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FactsOfAnotherRight_AreNotFound(bool inTheNamedFamily)
    {
        const string Another = "pct-family-us-national-phase";
        var document = RulesFactTestSupport.Document(Another);
        var family = Guid.Parse(document.GetProperty("family").GetProperty("id").GetString()!);
        var rig = await JobRigAsync(new IpFactResolver(new FakeIpFactSource().Serve(Right, document), NullLogger<IpFactResolver>.Instance));
        var payload = Payload(inTheNamedFamily ? family : null);

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);

        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.Diagnostics.Should().ContainSingle(d => d.Kind == RunDiagnostics.FactsUnavailable().Kind);
        state.PlanHash.Should().BeNullOrEmpty();
        rig.Executor.Requests.Should().BeEmpty();
    }

    [Theory(DisplayName = "405ag: a run whose right names a family that cannot be read is retried: no plan, no \"facts unavailable\"; the next delivery finishes it")]
    [InlineData("no row", false)]
    [InlineData("no row", true)]
    [InlineData("fault", true)]
    public async Task AnUnreadableFamily_IsRetried(string how, bool familyNamed)
    {
        var rig = await JobRigAsync();
        var readable = MakeTheFamilyUnreadable(how);
        var payload = Payload(familyNamed ? Family : null);

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Failed);

        var state = rig.StoredState(EvaluationRig.RunId(payload));
        (state.ErrorCode, state.Status).Should().Be((EvaluateActionJobHandler.FamilyUnreadableCode, RulesRunStatus.InProgress));
        state.PlanHash.Should().BeNullOrEmpty();
        rig.Executor.Requests.Should().BeEmpty();

        readable();
        (await rig.RunAsync(payload, deliveryCount: 2)).Status.Should().Be(JobStatus.Completed);
        rig.StoredState(EvaluationRig.RunId(payload)).PlanHash.Should().NotBeNullOrEmpty();
    }

    [Theory(DisplayName = "405ag: a run whose right's family stays unreadable is retried until its last delivery, which leaves the run Failed with the family's own code: never finished, never \"facts unavailable\"")]
    [InlineData("no row")]
    [InlineData("fault")]
    public async Task AFamilyThatStaysUnreadable_FailsTheRunWithItsOwnCode(string how)
    {
        var rig = await JobRigAsync();
        MakeTheFamilyUnreadable(how);
        var payload = Payload(Family);

        for (var delivery = 1; delivery <= JobContract.MaxDeliveryCount; delivery++)
        {
            var outcome = await rig.RunAsync(payload, deliveryCount: delivery);

            (outcome.Status, outcome.ErrorMessage).Should().Be((JobStatus.Failed, "rules.facts.family_unreadable"));
            var state = rig.StoredState(EvaluationRig.RunId(payload));
            (state.ErrorCode, state.Status).Should().Be(("rules.facts.family_unreadable",
                delivery == JobContract.MaxDeliveryCount ? RulesRunStatus.Failed : RulesRunStatus.InProgress));
            state.PlanHash.Should().BeNullOrEmpty();
            (state.Diagnostics ?? []).Should().NotContain(d => d.Kind == RunDiagnostics.FactsUnavailable().Kind);
        }

        rig.Rows.Runs.Should().ContainSingle().Which.GetAttributeValue<string>(RunRecorder.ErrorCodeColumn).Should().Be("rules.facts.family_unreadable");
        rig.Executor.Requests.Should().BeEmpty();
    }

    [Fact(DisplayName = "405ag (must not fire): another fault of the facts read keeps the general code")]
    public async Task AnotherFaultOfTheFactsRead_KeepsTheGeneralCode()
    {
        var rig = await JobRigAsync(new StubFactResolver(_ => throw new TimeoutException("dataverse")));

        (await rig.RunAsync(Payload(Family), deliveryCount: JobContract.MaxDeliveryCount)).ErrorMessage.Should().Be("rules.facts.fault");
    }

    [Fact(DisplayName = "405ag: the code of an unreadable family fits sprk_errorcode (50), is one a recalculation tries again on, and its text says what to do")]
    public void TheCodeOfAnUnreadableFamily_FitsTheColumn_AndSaysWhatToDo()
    {
        EvaluateActionJobHandler.FamilyUnreadableCode.Length.Should().BeLessThanOrEqualTo(50);
        ActionEvaluationCodes.All.Should().Contain(EvaluateActionJobHandler.FamilyUnreadableCode);
        ActionEvaluationCodes.Final.Should().NotContain(EvaluateActionJobHandler.FamilyUnreadableCode);
        EvaluateActionJobHandler.FamilyUnreadableText.Should().Be("The right's family could not be read. Run the check again.");
    }

    [Fact(DisplayName = "405ag (must not fire): a right that names no family has no family; it is evaluated")]
    public async Task ARightWithoutAFamily_IsEvaluated()
    {
        _ip.World.Row("sprk_ipright", Right).Attributes.Remove("sprk_familyid");
        MakeTheFamilyUnreadable("fault");
        var rig = await JobRigAsync();

        (await rig.RunAsync(Payload(Family))).Status.Should().Be(JobStatus.Completed);

        rig.StoredState(EvaluationRig.RunId(Payload(Family))).PlanHash.Should().NotBeNullOrEmpty();
    }

    // ── A family a person names: the preview and the timeline ──

    /// <summary>What <paramref name="surface"/> answers a person who names <paramref name="family"/>: the refusal's status and code, or null for an answer.</summary>
    private async Task<(int Status, string Code)?> AskAsync(string surface, Guid right, Guid? family, CallerRecordAccessProbeDouble? access = null)
    {
        var person = IpFactHarness.UserPrincipal();
        if (surface == "preview")
        {
            var rig = await JobRigAsync(Facts(access));
            var service = new InteractiveRulesService(rig.Rows.Service, rig.Facts, rig.Store.Store, new RecordingExecutor(), rig.Recorder, rig.Time,
                NullLogger<InteractiveRulesService>.Instance);
            var preview = await service.PreviewAsync(EvaluationRig.ActionId, new InteractivePreviewRequest(right, family), person, CancellationToken.None);
            (preview.Value is null).Should().Be(preview.Refusal is not null);
            return preview.Refusal is { } refusal ? (refusal.Status, refusal.ErrorCode) : null;
        }

        var timeline = await TimelineHarness.CreateAsync();
        timeline.Inner = Facts(access);
        timeline.Families = new FamilySourceFake(FamilyMembersResult.Found([right]));
        var refused = family is { } named
            ? (await timeline.Service().GetFamilyAsync(named, false, person, CancellationToken.None)).Refusal
            : (await timeline.Service().GetRightAsync(right, false, person, CancellationToken.None)).Refusal;
        return refused is null ? null : (refused.Status, refused.ErrorCode);
    }

    private static (int, string) NotFound(string surface) => (404, surface == "preview" ? InteractiveRefusal.NotFound.ErrorCode : TimelineCodes.NotFound);

    [Theory(DisplayName = "405ag: a family a person names that is not the right's family now is not found, the family the right was in before included")]
    [InlineData("preview")]
    [InlineData("timeline")]
    public async Task AFamilyAPersonNames_ThatIsNotTheRightsFamilyNow_IsNotFound(string surface)
    {
        (await AskAsync(surface, Right, NewFamily)).Should().Be(NotFound(surface));

        MoveTheRight();

        (await AskAsync(surface, Right, Family)).Should().Be(NotFound(surface));
    }

    [Theory(DisplayName = "405ag: the right's family now is found when a person names it, and a request that names none is answered")]
    [InlineData("preview")]
    [InlineData("timeline")]
    public async Task TheRightsFamilyNow_IsFound(string surface)
    {
        (await AskAsync(surface, Right, Family)).Should().BeNull();

        MoveTheRight();

        (await AskAsync(surface, Right, NewFamily)).Should().BeNull();
        (await AskAsync(surface, Right, null)).Should().BeNull();
    }

    [Theory(DisplayName = "405ag: a person who may read the right and its family, and whose request needs a family that cannot be read now, is told to try again, whatever family is named")]
    [InlineData("preview", "no row")]
    [InlineData("preview", "fault")]
    [InlineData("timeline", "no row")]
    [InlineData("timeline", "fault")]
    public async Task AnUnreadableFamily_IsTryAgain_ForAPersonWhoMayRead(string surface, string how)
    {
        MakeTheFamilyUnreadable(how);
        var tryAgain = (503, surface == "preview" ? InteractiveCodes.FamilyUnreadable : TimelineCodes.FamilyUnreadable);

        (await AskAsync(surface, Right, Family)).Should().Be(tryAgain);
        (await AskAsync(surface, Right, NewFamily)).Should().Be(tryAgain);
        (await AskAsync(surface, Right, null)).Should().Be(tryAgain);
    }

    [Theory(DisplayName = "405ag: a person who may not read the right, or may not read its family, or whose access is not answered, gets the uniform \"not found\", the family readable or not, exactly as for a right that does not exist")]
    [InlineData("preview")]
    [InlineData("timeline")]
    public async Task APersonWhoMayNotRead_GetsTheUniformNotFound_AlsoWhileTheFamilyIsUnreadable(string surface)
    {
        var readable = (Action)(() => { });
        foreach (var how in new[] { "readable", "no row", "fault" })
        {
            if (how != "readable")
                readable = MakeTheFamilyUnreadable(how);
            foreach (var family in new Guid?[] { Family, null })
            {
                (await AskAsync(surface, IpFactsScenario.Unknown, family)).Should().Be(NotFound(surface));
                foreach (var answer in new AccessRights?[] { AccessRights.None, null })
                {
                    (await AskAsync(surface, Right, family, Without("sprk_iprights", Right, answer))).Should().Be(NotFound(surface), "{0}: the right", how);
                    (await AskAsync(surface, Right, family, Without("sprk_ipfamilies", Family, answer))).Should().Be(NotFound(surface), "{0}: the family", how);
                }
            }

            readable();
        }
    }

    [Theory(DisplayName = "405ag: the access asked about is to the right's family now: Read on the family the right was in before opens nothing, and its absence closes nothing")]
    [InlineData("preview")]
    [InlineData("timeline")]
    public async Task ThePersonsAccess_IsToTheRightsFamilyNow(string surface)
    {
        MoveTheRight();

        (await AskAsync(surface, Right, NewFamily, Without("sprk_ipfamilies", NewFamily, AccessRights.None))).Should().Be(NotFound(surface));
        (await AskAsync(surface, Right, NewFamily, Without("sprk_ipfamilies", Family, AccessRights.None))).Should().BeNull();
    }

    private CallerRecordAccessProbeDouble Without(string entitySet, Guid id, AccessRights? answer) =>
        _ip.Insider().AnswerAppOnly(IpFactsScenario.CallerSystemUser, entitySet, id, answer);
}
