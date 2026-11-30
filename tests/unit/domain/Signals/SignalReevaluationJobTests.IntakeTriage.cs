using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Signals;

/// <summary>
/// spaarke-intake-pipeline-r1 task 016 (FR-10): the intake triage policy evaluated by the REAL job, evaluator and writer over the
/// <see cref="Harness"/> seams. A request in Needs triage raises exactly one Decide-lane Signal about the request; the trigger re-sent
/// with the same key (a retried run delivery: Service Bus duplicate detection is off) raises no second Signal. Once complete-triage has
/// recorded its review (the Signal Acknowledged and linked to its Decision Record, never Acted) and the request has left Needs triage,
/// the re-evaluation closes the Signal ConditionCleared, and a LATER Needs triage on the same request raises a new episode.
/// </summary>
/// <remarks>Maintain-class (ADR-038, <c>tests/unit/domain/**</c>). The harness's fake does not apply option-set conditions, so the stage
/// moving on is the subject row leaving the query's answer; the stage filter itself (<c>sprk_intakestage eq 100000002</c>) is pinned on
/// the compiled FetchXML in <c>IntakeApprovalPolicyDefinitionTests</c>.</remarks>
public partial class SignalReevaluationJobTests
{
    private const string IntakeTriagePolicyCode = "POL-INTAKE-TRIAGE";
    private const string IntakeTriageBody = """{"type":"Existence","subject":"sprk_servicerequest","when":{"sprk_intakestage":100000002},"all":[]}""";

    private static Harness IntakeTriageHarness()
    {
        var h = new Harness();
        h.Sysadmin.AddPolicy(IntakeTriagePolicyCode, SignalWriter.LaneDecide, true, IntakeTriageBody, "This intake request needs manual triage.");
        SetNeedsTriage(h, true);
        return h;
    }

    private static void SetNeedsTriage(Harness h, bool needsTriage) =>
        h.Sysadmin.SubjectRows["sprk_servicerequest"] = needsTriage
            ? new List<Entity>
            {
                new("sprk_servicerequest", IntakeRequestId)
                {
                    ["sprk_servicerequestid"] = IntakeRequestId,
                    ["sprk_intakestage"] = new OptionSetValue(100000002),
                    ["ownerid"] = new EntityReference("team", IntakeRequestOwningTeamId),
                },
            }
            : new List<Entity>();

    private static string TriageKey(int episode) => $"{IntakeTriagePolicyCode}|sprk_servicerequest|{Lower(IntakeRequestId)}|{episode}";

    [Fact]
    public async Task Run_IntakeTriagePolicy_RaisesOneDecideSignalAboutTheRequest_AndAReSentTriggerRaisesNoSecond_016()
    {
        var h = IntakeTriageHarness();

        var first = await h.RunAsync();

        first.Success.Should().BeTrue();
        var created = h.Org.CreatedPayloads.Should().ContainSingle().Subject;
        created.GetAttributeValue<OptionSetValue>("sprk_lane").Value.Should().Be(SignalWriter.LaneDecide);
        created.GetAttributeValue<EntityReference>("sprk_regardingservicerequest").Id.Should().Be(IntakeRequestId);
        created.GetAttributeValue<string>("sprk_corerecordid").Should().Be(Lower(IntakeRequestId), "the request is its own core record");
        created.GetAttributeValue<EntityReference>("ownerid").Should().BeEquivalentTo(new EntityReference("team", DefaultTeamId),
            "the owner is the ownership resolver's answer");
        created.GetAttributeValue<string>("sprk_dedupekey").Should().Be(TriageKey(1));

        // The run's retry re-sends the same trigger key: the evaluation finds the open Signal by its dedupe key.
        h.Org.ResetCounts();
        var resent = await h.RunAsync();

        resent.Success.Should().BeTrue();
        h.Org.CreateCalls.Should().Be(0, "no second Signal for a re-sent trigger");
        h.Org.WriteCalls.Should().Be(0, "an unchanged result writes nothing");
    }

    [Fact]
    public async Task Run_AReviewedTriageSignal_ClosesConditionCleared_OnceTheRequestLeftNeedsTriage_AndALaterNeedsTriageIsANewEpisode_016()
    {
        var h = IntakeTriageHarness();
        await h.RunAsync();
        var signalId = h.Org.Rows.Single(r => r.Value.GetAttributeValue<string>("sprk_dedupekey") == TriageKey(1)).Key;

        // complete-triage committed: a non-resolving review (ResolvesSignal false) leaves the Signal Acknowledged and linked to its record.
        var reviewRecord = Guid.NewGuid();
        h.Org.Rows[signalId]["sprk_signalstatus"] = new OptionSetValue(SignalWriter.SignalStatusAcknowledged);
        h.Org.Rows[signalId]["sprk_decisionrecord"] = new EntityReference("sprk_decisionrecord", reviewRecord);

        // ...and moved the request to In review: it no longer answers the triage query.
        SetNeedsTriage(h, false);
        h.Org.ResetCounts();
        var closing = await h.RunAsync();

        closing.Success.Should().BeTrue();
        var update = h.Org.ConditionalUpdates.Should().ContainSingle().Subject;
        update.Id.Should().Be(signalId);
        update.Fields["sprk_signalstatus"].Should().BeEquivalentTo(new OptionSetValue(SignalWriter.SignalStatusResolved));
        update.Fields["sprk_resolutiontype"].Should().BeEquivalentTo(new OptionSetValue(SignalWriter.ResolutionConditionCleared),
            "closed by the condition clearing, never Acted");
        update.Fields.Should().NotContainKey("sprk_decisionrecord", "a Decide-lane system closure writes no record; the review's link stays");
        h.Org.CreateCalls.Should().Be(0);
        h.Org.Rows[signalId].GetAttributeValue<EntityReference>("sprk_decisionrecord")!.Id.Should().Be(reviewRecord);

        // The request is triaged again later (a new run): a NEW Work Item, episode 2, not the closed one reopened.
        SetNeedsTriage(h, true);
        h.Org.ResetCounts();
        var again = await h.RunAsync();

        again.Success.Should().BeTrue();
        h.Org.CreatedPayloads.Should().ContainSingle()
            .Which.GetAttributeValue<string>("sprk_dedupekey").Should().Be(TriageKey(2));
        h.Org.Rows[signalId].GetAttributeValue<OptionSetValue>("sprk_resolutiontype")!.Value.Should().Be(SignalWriter.ResolutionConditionCleared);
    }
}
