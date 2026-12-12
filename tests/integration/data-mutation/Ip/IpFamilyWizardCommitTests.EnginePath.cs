using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 037b, the engine path of the commit ("stricter form", uac-r2 2026-12-11): the client sends only the engine run,
/// the family and the intent (plus approvals); the server composes the members from the engine's stored proposal exactly as the preview
/// composes a request, runs the full gate fresh on that composition and binds under the engine's derived wizard run id, never the engine run
/// id. Every failure is the one generic refusal with nothing written. A partial of the commit fixture: the same service, gate and stores.
/// </summary>
public sealed partial class IpFamilyWizardCommitTests
{
    private static readonly Guid EngineRun = Guid.Parse("037b2b00-0000-4000-8000-0000000000e1");
    private static readonly Guid IntentOne = Guid.Parse("037b2b00-0000-4000-8000-0000000000c1");
    private static readonly Guid IntentTwo = Guid.Parse("037b2b00-0000-4000-8000-0000000000c2");
    private static readonly Guid OtherFamily = Guid.Parse("037b2b00-0000-4000-8000-0000000000f2");
    private static readonly Guid OtherFamilysPct = Guid.Parse("037b2b00-0000-4000-8000-0000000000b2");

    /// <summary>The engine: Known for <see cref="EngineRun"/> with either open intent, answering what the test set.</summary>
    private sealed class ProposalEngine : IEngineRunConfirmation
    {
        public List<(Guid Run, Guid Family, Guid Intent, Guid Caller)> Asked { get; } = [];

        public Guid RightId { get; set; } = Pct;

        public Func<Guid, Guid, Guid>? WizardRunIdOf { get; set; }

        public EngineWizardProposal Proposal { get; set; } = new(Pct, []);

        public Task<EngineRunConfirmationResult> VerifyAsync(Guid runId, Guid familyId, Guid intentId, Guid callerSystemUserId, CancellationToken ct)
        {
            Asked.Add((runId, familyId, intentId, callerSystemUserId));
            return Task.FromResult(runId == EngineRun && familyId == Family && (intentId == IntentOne || intentId == IntentTwo)
                ? new EngineRunConfirmationResult.Known(runId, Guid.NewGuid(), RightId, familyId, intentId, Action,
                    (WizardRunIdOf ?? EngineWizardRunId.Derive)(runId, intentId), Proposal)
                : EngineRunConfirmationResult.NotKnown);
        }
    }

    /// <summary>The engine with a proposal of the members the preview composes at <paramref name="offices"/> (filing types and keys as composed).</summary>
    private async Task<ProposalEngine> EngineProposingAsync(params string[] offices)
    {
        var (_, _, preview) = await PreviewedAsync([.. offices.Select(o => new IpFamilyWizardMemberRequest(o))]);
        var engine = new ProposalEngine
        {
            Proposal = new EngineWizardProposal(Pct,
                [.. preview.Members.Select(m => new EngineWizardProposalMember(m.Office, m.FilingTypeCode!, m.MemberKey!))]),
        };
        _engine = engine;
        return engine;
    }

    private static IpFamilyWizardRequest EngineRequest(Guid intent, IReadOnlyList<IpFamilyWizardEngineApproval>? approvals = null) =>
        new(null, null, null, RunId: EngineRun.ToString("D"), FamilyId: Family, IntentId: intent, Approvals: approvals);

    // =====================================================================================
    // Must not fire
    // =====================================================================================

    [Fact(DisplayName = "037b engine path must-not-fire: a valid proposal commits its members, bound to the derived wizard run id (never the engine run id)")]
    public async Task EngineCommit_AValidProposal_CommitsItsMembers_UnderTheDerivedRunId()
    {
        var engine = await EngineProposingAsync("XA", "XB");
        var derived = EngineWizardRunId.Derive(EngineRun, IntentOne);

        var result = await CommitAsync(EngineRequest(IntentOne));

        result.Failure.Should().BeNull();
        result.RunId.Should().Be(derived.ToString("D")).And.NotBe(EngineRun.ToString("D"));
        result.FamilyId.Should().Be(Family);
        result.Members.Should().HaveCount(2).And.OnlyContain(m => m.Status == IpWizardCommitMemberStatus.Created);
        _runs.Should().ContainSingle().Which["sprk_runid"].Should().Be(derived.ToString("D"), "the run row is written under the derived id only");
        RunRights(derived.ToString("D")).Should().HaveCount(2);
        RunRights(EngineRun.ToString("D")).Should().BeEmpty("nothing is ever written under the engine run id");
        engine.Asked.Should().ContainSingle().Which.Should().Be((EngineRun, Family, IntentOne, CallerId), "the engine is told the gate's caller");
    }

    [Fact(DisplayName = "037b engine path: two intents of one engine run commit as two distinct wizard runs, neither the engine run id")]
    public async Task EngineCommit_TwoIntentsOfOneEngineRun_AreTwoDistinctRuns()
    {
        await EngineProposingAsync("XA");

        var one = await CommitAsync(EngineRequest(IntentOne));
        var two = await CommitAsync(EngineRequest(IntentTwo));

        one.Failure.Should().BeNull();
        two.Failure.Should().BeNull();
        one.RunId.Should().Be(EngineWizardRunId.Derive(EngineRun, IntentOne).ToString("D"));
        two.RunId.Should().Be(EngineWizardRunId.Derive(EngineRun, IntentTwo).ToString("D"));
        one.RunId.Should().NotBe(two.RunId).And.NotBe(EngineRun.ToString("D"));
        _runs.Select(r => (string)r["sprk_runid"]).Should().BeEquivalentTo(one.RunId, two.RunId);
    }

    [Fact(DisplayName = "037b engine path: an approval for a proposed member is gated as on the wizard path and recorded on that member")]
    public async Task EngineCommit_AnApprovalForAProposedMember_IsCarried()
    {
        var engine = await EngineProposingAsync("XA");
        var approver = Guid.NewGuid();

        var result = await CommitAsync(EngineRequest(IntentOne,
            [new IpFamilyWizardEngineApproval(engine.Proposal.Members[0].MemberKey, approver, new DateOnly(2026, 12, 1))]));

        result.Failure.Should().BeNull();
        _members.Bodies.Should().ContainSingle().Which.GetProperty("sprk_ApprovedByUserId@odata.bind").GetString()
            .Should().Be($"/systemusers({approver:D})");
    }

    // =====================================================================================
    // Must fire: each is the one generic refusal, nothing written
    // =====================================================================================

    public static TheoryData<string> EngineRefusals() =>
    new()
    {
        "an invalid office in the proposal", "a basis right outside the family", "an empty proposal", "a wizard run id that is not the derivation",
        "the engine run id as the wizard run id", "a run right that is not the proposal's basis", "a filing type other than the composed one",
        "a member key other than the composed one", "an approval for a member the proposal does not name", "an intent the engine does not confirm",
    };

    [Theory(DisplayName = "037b engine path must-fire: each failure is the one generic refusal, nothing written")]
    [MemberData(nameof(EngineRefusals))]
    public async Task EngineCommit_AnythingNotComposableOrNotKnown_IsTheGenericRefusal_NothingWritten(string because)
    {
        var engine = await EngineProposingAsync("XA", "XB");
        var proposed = engine.Proposal.Members;
        var request = EngineRequest(IntentOne);
        switch (because)
        {
            case "an invalid office in the proposal":
                engine.Proposal = engine.Proposal with { Members = [proposed[0], proposed[1] with { OfficeCode = "ZZ" }] };
                break;
            case "a basis right outside the family":
                _user.AddRight(OtherFamily, "WO-PAT-PCT", "WO", lifecycle: 659490001, id: OtherFamilysPct);
                _rights[("sprk_iprights", OtherFamilysPct)] = AccessRights.Read | AccessRights.AppendTo;
                engine.RightId = OtherFamilysPct;
                engine.Proposal = engine.Proposal with { BasisRightId = OtherFamilysPct };
                break;
            case "an empty proposal":
                engine.Proposal = engine.Proposal with { Members = [] };
                break;
            case "a wizard run id that is not the derivation":
                engine.WizardRunIdOf = (_, _) => Guid.NewGuid();
                break;
            case "the engine run id as the wizard run id":
                engine.WizardRunIdOf = (run, _) => run;
                break;
            case "a run right that is not the proposal's basis":
                engine.RightId = Guid.NewGuid();
                break;
            case "a filing type other than the composed one":
                engine.Proposal = engine.Proposal with { Members = [proposed[0] with { FilingTypeCode = "XX-PAT-OTHER" }, proposed[1]] };
                break;
            case "a member key other than the composed one":
                engine.Proposal = engine.Proposal with { Members = [proposed[0], proposed[1] with { MemberKey = proposed[1].MemberKey + "|9" }] };
                break;
            case "an approval for a member the proposal does not name":
                request = EngineRequest(IntentOne, [new IpFamilyWizardEngineApproval("-|other|XC", Guid.NewGuid())]);
                break;
            case "an intent the engine does not confirm":
                request = EngineRequest(Guid.NewGuid());
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(because));
        }

        var result = await CommitAsync(request);

        result.Failure.Should().Match<IResult?>(r => IsGateRefusal(r), because);
        NothingWritten();
    }

    [Fact(DisplayName = "037b engine path must-fire: client-sent members are a 400 before the gate and before the engine is asked")]
    public async Task EngineCommit_ClientSentMembers_Are400_BeforeTheGateAndTheEngine()
    {
        var engine = await EngineProposingAsync("XA");
        _rights[("sprk_ipfamilies", Family)] = AccessRights.None; // the gate would refuse: the 400 must come first
        _probe.Invocations.Clear();

        var result = await CommitAsync(EngineRequest(IntentOne) with { Members = [new IpFamilyWizardMemberRequest("XB")] });

        var problem = result.Failure.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(IpErrorCodes.WizardRequestInvalid);
        engine.Asked.Should().BeEmpty();
        _probe.Invocations.Should().BeEmpty("no caller check ran");
        NothingWritten();
    }

    // uac-r2 b2b pass 2 (F3, must fire): the approvers of the composition reach the full gate on the engine path. Mutation-checked: the engine
    // composition's subject built without its members' approvers (SubjectOf(b, null, [])) lets both cases through.
    [Theory(DisplayName = "037b engine path must-fire: an approver the gate does not allow is the generic refusal, nothing written")]
    [InlineData("an approver who may not read the family")]
    [InlineData("an approver who is a disabled user")]
    public async Task EngineCommit_AnApproverTheGateDoesNotAllow_IsTheGenericRefusal_NothingWritten(string because)
    {
        var engine = await EngineProposingAsync("XA");
        var approver = Guid.NewGuid();
        if (because == "an approver who may not read the family")
        {
            _recipients.Setup(r => r.CheckAsync(approver, "sprk_ipfamily", Family, It.IsAny<CancellationToken>()))
                .ReturnsAsync(NotificationRecipientDecision.Refused);
        }
        else
        {
            _app.Setup(a => a.RetrieveAsync("systemuser", approver, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Entity("systemuser", approver)
                {
                    ["isdisabled"] = true,
                    ["accessmode"] = new OptionSetValue(0),
                    ["sprk_isexternal"] = false,
                });
        }

        var result = await CommitAsync(EngineRequest(IntentOne,
            [new IpFamilyWizardEngineApproval(engine.Proposal.Members[0].MemberKey, approver, new DateOnly(2026, 12, 1))]));

        result.Failure.Should().Match<IResult?>(r => IsGateRefusal(r), because);
        engine.Asked.Should().ContainSingle("the family-scope gate passed and the engine answered; the full gate then refused the approver");
        NothingWritten();
    }

    [Fact(DisplayName = "037b engine path must-fire: the full gate runs fresh on the composed subject (no AppendTo on the proposal's basis right refuses)")]
    public async Task EngineCommit_TheFullGate_RunsOnTheComposedSubject()
    {
        var engine = await EngineProposingAsync("XA");
        _rights[("sprk_iprights", Pct)] = AccessRights.Read; // no AppendTo on the proposal's basis right: only the full gate asks it

        var result = await CommitAsync(EngineRequest(IntentOne));

        result.Failure.Should().Match<IResult?>(r => IsGateRefusal(r));
        engine.Asked.Should().ContainSingle("the family-scope gate passed, so the engine was asked; the full gate then refused");
        NothingWritten();
    }
}
