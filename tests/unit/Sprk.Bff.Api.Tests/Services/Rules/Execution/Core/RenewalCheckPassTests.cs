using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;

/// <summary>
/// spaarke-rules-engine-r1 task 405n, slice 2e: a check pass (<see cref="PlanExecutionRequest.CheckPeriod"/>) finishes one renewal period and nothing else, and
/// asks IP again when the period's claim stands without its row. The real executor, guards and W3 over one store (<see cref="RenewalWorld"/>).
/// </summary>
public sealed class RenewalCheckPassTests
{
    private const string Raise = "period:3";
    private const string Instruction = "period:3/instruction";
    private const string Due = "period:3/due";
    private const string Grace = "period:3/grace";
    private const string OtherSlot = "EP-PAT-OTHER-SLOT";

    private static readonly Guid Run = Guid.Parse("405e0000-0000-4000-8000-0000000000a1");
    private static readonly Guid Pass = Guid.Parse("405e0000-0000-4000-8000-0000000000a2");
    private static readonly RenewalCheckPeriod Three = new(Raise, [RenewalWorld.RuleKey]);

    private readonly RenewalWorld _world = new();

    // ── One period ──

    [Fact(DisplayName = "405n CheckPeriod: with period:3 the intents of period:3 are applied; period:30, period:4, a period:3 of another slot's rule and an intent of no period are not, each with a stated outcome, and nothing is read or written for them")]
    public async Task ACheckPass_IsForOnePeriodOfOneSlot()
    {
        var three = _world.Make(period: 3);
        var otherSlot = _world.Make(period: 3).Plan.Intents.Select(i => i with { Trace = i.Trace with { Rule = i.Trace.Rule with { RuleKey = OtherSlot } }, IntentId = "other-slot|" + i.IntentId });
        List<PlanIntent> all = [.. _world.Make(period: 30, other: true).Plan.Intents, .. otherSlot, .. three.Plan.Intents, .. _world.Make(period: 4).Plan.Intents];
        var alone = new RenewalWorld();
        await PassAsync(alone, alone.Make(period: 3));

        var result = await PassAsync(_world, three with { Plan = three.Plan with { Intents = all } });

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Should().HaveCount(all.Count);
        result.Intents!.Where(i => i.Code == null).Select(i => (i.IntentId, i.State))
            .Should().Equal(three.Plan.Intents.Select(i => (i.IntentId, nameof(IntentState.Applied))));
        result.Intents!.Where(i => i.Code != null).Should().HaveCount(all.Count - 4)
            .And.OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.NotInThisPass && i.EventId == null);
        _world.Members.Should().Equal(Instruction, Due, Grace);
        _world.Renewals.Should().ContainSingle();
        _world.Log.Should().Equal(alone.Log, "the pass reads and writes what it does for a plan of this period alone");
        _world.Lease.Calls.Should().Equal(alone.Lease.Calls);
    }

    [Fact(DisplayName = "405n CheckPeriod must-not-fire: without it the whole plan is applied")]
    public async Task WithoutACheckPeriod_TheWholePlanIsApplied()
    {
        var result = await _world.RunAsync(_world.Make(period: 3, other: true), Run);

        result.Intents!.Should().HaveCount(5).And.OnlyContain(i => i.State == nameof(IntentState.Applied) && i.Code == null);
    }

    // ── G3 ──

    [Theory(DisplayName = "405n G3: the period's claim is applied, verified and unchanged, another run's, and the period has no row: a check pass asks W3 before any Task of the period, and one row exists; without CheckPeriod it is not asked")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStrandedClaim_IsAskedAboutAgain(bool checkPass)
    {
        var plan = _world.Make(period: 3);
        await StrandAsync(plan);
        var claim = Claim();
        var version = claim.RowVersion;

        var result = checkPass ? await PassAsync(_world, plan) : await _world.RunAsync(plan, Pass);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents![0].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AlreadyApplied) && i.Code == null && i.EventId == claim.Id);
        _world.Renewals.Should().HaveCount(checkPass ? 1 : 0);
        _world.Members.Should().Equal(Instruction, Due, Grace);
        claim.RowVersion.Should().Be(version, "the claim stays the other run's");
        if (checkPass)
            _world.Log.IndexOf("w3 write").Should().BeInRange(0, _world.Log.FindIndex(l => l.StartsWith("create ", StringComparison.Ordinal)));
    }

    [Fact(DisplayName = "405n G3: an earlier delivery of the same pass holds the claim: its redelivery asks W3 again, and one row exists")]
    public async Task AStrandedClaimOfAnEarlierDelivery_IsAskedAboutAgain()
    {
        var plan = _world.Make(period: 3);
        await PassAsync(_world, plan with { Plan = plan.Only(Raise).Plan });
        _world.Renewals.Clear();

        (await PassAsync(_world, plan)).State.Should().Be(PlanExecutionState.Executed);

        _world.Renewals.Should().ContainSingle();
    }

    [Theory(DisplayName = "405n G3 must-not-fire: a claim a person changed, one that is not verified, and one that waits for a person are not asked about; nor is any with a plan whose inputs have changed (G4)")]
    [InlineData("a person changed it", nameof(IntentState.AlreadyApplied), null)]
    [InlineData("it is not verified", nameof(IntentState.Refused), ExecutorCodes.ClaimHolderUnverified)]
    [InlineData("it waits for a person", nameof(IntentState.AlreadyApplied), null)]
    [InlineData("the plan's inputs have changed", nameof(IntentState.NotChosen), ExecutorCodes.RenewalSuperseded)]
    public async Task AClaimThatIsNotToBeAskedAbout_IsLeft(string kind, string state, string? code)
    {
        var plan = _world.Make(period: 3);
        await StrandAsync(plan);
        switch (kind)
        {
            case "a person changed it": _world.Write(Claim(), "sprk_description", "a note", RenewalWorld.Person); break;
            case "it is not verified": _world.Write(Claim(), EngineEventColumns.ReleaseId, "another-release"); break;
            case "it waits for a person": _world.Write(Claim(), EngineEventColumns.ConfirmationState, new OptionSetValue((int)EngineConfirmationState.Pending)); break;
            case "the plan's inputs have changed": _world.Grant = RenewalWorld.NewGrant; break;
        }

        var result = await PassAsync(_world, plan);

        result.Intents![0].Should().Match<IntentOutcome>(i => i.State == state && i.Code == code);
        _world.Renewals.Should().BeEmpty();
    }

    // ── Helpers ──

    private static Task<PlanExecutionResult> PassAsync(RenewalWorld world, RenewalWorld.MadePlan plan, Guid? run = null, bool finalDelivery = false) =>
        world.Executor().ExecuteAsync(world.RequestOf(plan, run ?? Pass, finalDelivery) with { CheckPeriod = Three }, CancellationToken.None);

    /// <summary>Another run raised the period, and the period has no row: its claim stands alone.</summary>
    private async Task StrandAsync(RenewalWorld.MadePlan plan)
    {
        (await _world.RunAsync(plan.Only(Raise), Run)).State.Should().Be(PlanExecutionState.Executed, "the test's premise");
        _world.Renewals.Clear();
        _world.Log.Clear();
    }

    private Entity Claim() => _world.Events.Values.Single(r => r.GetAttributeValue<string>(EngineEventColumns.MemberKey) == Raise);
}
