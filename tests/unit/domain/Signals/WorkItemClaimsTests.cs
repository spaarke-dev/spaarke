using System.Runtime.CompilerServices;
using FluentAssertions;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Signals;

/// <summary>
/// spaarke-intake-pipeline-r1 task 025: the pure rules of the claim fact. Which state a request is in for the caller
/// (<see cref="IntakeWorkItemClaimHandler.ClaimOf"/>), how the plan states it (<see cref="DecisionPlanPrerequisite.ForClaim"/>), and
/// which Work Items have a claim at all (<see cref="WorkItemClaims.HandlerFor"/>: the Decide lane and a handler for the core table).
/// </summary>
public sealed class WorkItemClaimsTests
{
    private static readonly Guid Holder = Guid.Parse("c0250000-0000-4000-8000-000000000101");
    private static readonly Guid Caller = Guid.Parse("c0250000-0000-4000-8000-000000000102");
    private const int AwaitingApproval = IntakeRequestStages.AwaitingApproval;

    [Fact]
    public void ClaimOf_NoIntakeStage_IsNoClaim_WhateverTheClaimer() =>
        IntakeWorkItemClaimHandler.ClaimOf(null, Holder, "Name", Caller).Should().BeNull();

    [Fact]
    public void ClaimOf_NoClaimer_IsUnclaimed_WithNoName() =>
        IntakeWorkItemClaimHandler.ClaimOf(AwaitingApproval, null, "Stale Name", Caller).Should().Be(new WorklistClaim(WorkItemClaimStates.Unclaimed));

    [Theory]
    [InlineData(IntakeRequestStages.AwaitingApproval, true, true)]
    [InlineData(IntakeRequestStages.NeedsTriage, true, true)]
    [InlineData(IntakeRequestStages.AwaitingApproval, false, false)]
    [InlineData(IntakeRequestStages.NeedsTriage, false, false)]
    public void ClaimOf_NoClaimer_AtAClaimableStage_CanBeClaimedOnlyWhenTheCallerPassedTheClaimChecks(int stage, bool passedChecks, bool expectedCanClaim) =>
        IntakeWorkItemClaimHandler.ClaimOf(stage, null, null, Caller, passedChecks).Should().Be(new WorklistClaim(WorkItemClaimStates.Unclaimed, CanClaim: expectedCanClaim));

    [Theory]
    [InlineData(IntakeRequestStages.Submitted)]
    [InlineData(IntakeRequestStages.InReview)]
    [InlineData(IntakeRequestStages.Returned)]
    [InlineData(IntakeRequestStages.Closed)]
    public void ClaimOf_AStageNoClaimIsPossibleIn_IsNoClaim_WhoeverHoldsItAndWhateverTheCallerPassed(int stage)
    {
        // Issue #3449: past approval (or before the run reached it) nothing needs a claim: no Claim, no prerequisite, no holder line.
        IntakeWorkItemClaimHandler.ClaimOf(stage, null, null, Caller, true).Should().BeNull();
        IntakeWorkItemClaimHandler.ClaimOf(stage, Caller, null, Caller, true).Should().BeNull();
        IntakeWorkItemClaimHandler.ClaimOf(stage, Holder, "Team Member B", Caller, true).Should().BeNull();
    }

    [Fact]
    public void IsClaimable_IsAwaitingApprovalAndNeedsTriage_AndNoOtherStage() =>
        new[] { IntakeRequestStages.Submitted, IntakeRequestStages.InReview, IntakeRequestStages.NeedsTriage, IntakeRequestStages.AwaitingApproval, IntakeRequestStages.Returned, IntakeRequestStages.Closed }
            .Where(stage => IntakeRequestStages.IsClaimable(stage)).Should().BeEquivalentTo([IntakeRequestStages.AwaitingApproval, IntakeRequestStages.NeedsTriage]);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ClaimOf_AClaimedRequest_NeverCarriesCanClaim(bool passedChecks)
    {
        IntakeWorkItemClaimHandler.ClaimOf(AwaitingApproval, Caller, null, Caller, passedChecks)!.CanClaim.Should().BeFalse();
        IntakeWorkItemClaimHandler.ClaimOf(AwaitingApproval, Holder, "Team Member B", Caller, passedChecks)!.CanClaim.Should().BeFalse();
    }

    [Fact]
    public void ClaimOf_TheCallersOwnContact_IsMine_WithNoName() =>
        IntakeWorkItemClaimHandler.ClaimOf(AwaitingApproval, Caller, "Own Name", Caller).Should().Be(new WorklistClaim(WorkItemClaimStates.Mine));

    [Theory]
    [InlineData("  Team Member B ", "Team Member B")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void ClaimOf_SomeoneElse_IsOther_NamedOnlyByTrimmedDisplayText(string? display, string? expected) =>
        IntakeWorkItemClaimHandler.ClaimOf(AwaitingApproval, Holder, display, Caller).Should().Be(new WorklistClaim(WorkItemClaimStates.Other, expected));

    [Fact]
    public void ClaimOf_ACallerWithNoOwnContact_NeverSeesMine() =>
        IntakeWorkItemClaimHandler.ClaimOf(AwaitingApproval, Holder, "Team Member B", null)!.State.Should().Be(WorkItemClaimStates.Other);

    [Theory]
    [InlineData(WorkItemClaimStates.Mine, true, null, false)]
    [InlineData(WorkItemClaimStates.Unclaimed, false, null, false)]
    [InlineData(WorkItemClaimStates.Other, false, "Team Member B", true)]
    public void ForClaim_IsSatisfiedOnlyWhenMine_AndNamesOnlyAnotherHolder(string state, bool satisfied, string? name, bool byOther) =>
        DecisionPlanPrerequisite.ForClaim(new WorklistClaim(state, "Team Member B"))
            .Should().Be(new DecisionPlanPrerequisite(DecisionPlanPrerequisite.ClaimKind, satisfied, name, byOther));

    [Theory]
    [InlineData(WorkItemClaimStates.Unclaimed, true, true)]
    [InlineData(WorkItemClaimStates.Unclaimed, false, false)]
    [InlineData(WorkItemClaimStates.Mine, true, false)]
    [InlineData(WorkItemClaimStates.Other, true, false)]
    public void ForClaim_CarriesCanClaimOnlyForAnUnclaimedItemTheCallerCouldClaim(string state, bool canClaim, bool expected) =>
        DecisionPlanPrerequisite.ForClaim(new WorklistClaim(state, CanClaim: canClaim)).CanClaim.Should().Be(expected);

    [Fact]
    public void ForClaim_AnotherHolderWhoseNameTheCallersReadMasked_IsStillHeldByAnother_NeverLooksUnclaimed()
    {
        var masked = DecisionPlanPrerequisite.ForClaim(new WorklistClaim(WorkItemClaimStates.Other));
        var unclaimed = DecisionPlanPrerequisite.ForClaim(new WorklistClaim(WorkItemClaimStates.Unclaimed));

        masked.Should().Be(new DecisionPlanPrerequisite(DecisionPlanPrerequisite.ClaimKind, false, null, ClaimedByOther: true));
        masked.Should().NotBe(unclaimed, "uac-r2 pin 2: a masked holder shows \"Claimed\" with no name, never an offer to claim");
    }

    private class TableOnly(string table) : IWorkItemClaimHandler
    {
        public string CoreTable => table;
        public Task<IReadOnlyDictionary<Guid, WorklistClaim>?> DescribeAsync(Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient caller, IReadOnlyCollection<Guid> coreIds, CancellationToken ct) => throw new NotSupportedException();
        public Task<WorkItemClaimResult> ClaimAsync(Microsoft.AspNetCore.Http.HttpContext http, Guid coreId, CancellationToken ct) => throw new NotSupportedException();
    }

    [Fact]
    public void HandlerFor_TheDecideLaneAndAHandledTable_PicksThatHandler_CaseInsensitively()
    {
        var requests = new TableOnly("sprk_servicerequest");

        WorkItemClaims.HandlerFor([new TableOnly("sprk_matter"), requests], DecisionLane.Decide, "SPRK_ServiceRequest").Should().BeSameAs(requests);
    }

    [Theory]
    [InlineData(DecisionLane.Do, "sprk_servicerequest")]
    [InlineData(DecisionLane.Decide, "sprk_project")]
    [InlineData(DecisionLane.Decide, null)]
    [InlineData(DecisionLane.Decide, " ")]
    public void HandlerFor_AnotherLane_OrATableWithNoHandler_HasNoClaim(DecisionLane lane, string? table) =>
        WorkItemClaims.HandlerFor([new TableOnly("sprk_servicerequest")], lane, table).Should().BeNull();

    private sealed class ReadsEditsWithoutSayingSo() : TableOnly("sprk_servicerequest"), IWorkItemClaimHandler
    {
        public Task<WorkItemRefusedEditsRead> ReadRefusedEditsAsync(Guid coreId, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class ReadsEditsAndSaysNo() : TableOnly("sprk_servicerequest"), IWorkItemClaimHandler
    {
        public Task<WorkItemRefusedEditsRead> ReadRefusedEditsAsync(Guid coreId, CancellationToken ct) => throw new NotSupportedException();
        public bool CanHaveRefusedEdits => false;
    }

    private sealed class ReadsEditsAndSaysSo() : TableOnly("sprk_servicerequest"), IWorkItemClaimHandler
    {
        public Task<WorkItemRefusedEditsRead> ReadRefusedEditsAsync(Guid coreId, CancellationToken ct) => throw new NotSupportedException();
        public bool CanHaveRefusedEdits => true;
    }

    /// <summary>The handler's own <see cref="IWorkItemClaimHandler.ReadRefusedEditsAsync"/>, not the interface's default.</summary>
    private static bool ReadsRefusedEdits(Type handler)
    {
        var map = handler.GetInterfaceMap(typeof(IWorkItemClaimHandler));
        var member = Array.FindIndex(map.InterfaceMethods, m => m.Name == nameof(IWorkItemClaimHandler.ReadRefusedEditsAsync));
        return map.TargetMethods[member].DeclaringType != typeof(IWorkItemClaimHandler);
    }

    /// <summary>#4478: a handler that reads such edits but does not say its kind can have them. The answer is a fact about the handler, so
    /// it is read from an instance whose constructor never ran.</summary>
    private static bool ReadsRefusedEditsWithoutSayingSo(Type handler) =>
        ReadsRefusedEdits(handler) && !((IWorkItemClaimHandler)RuntimeHelpers.GetUninitializedObject(handler)).CanHaveRefusedEdits;

    [Fact]
    public void EveryHandlerThatReadsRefusedEdits_SaysItsKindCanHaveThem()
    {
        var handlers = typeof(IWorkItemClaimHandler).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && t.IsAssignableTo(typeof(IWorkItemClaimHandler))).ToList();

        handlers.Where(ReadsRefusedEdits).Should().Contain(typeof(IntakeWorkItemClaimHandler), "the scan must see the handler that reads them");
        handlers.Where(ReadsRefusedEditsWithoutSayingSo).Should().BeEmpty(
            "the plan tells a narrowed caller that such edits are not listed only when CanHaveRefusedEdits is true");
    }

    [Theory]
    [InlineData(typeof(ReadsEditsWithoutSayingSo), true)]
    [InlineData(typeof(ReadsEditsAndSaysNo), true)]
    [InlineData(typeof(ReadsEditsAndSaysSo), false)]
    [InlineData(typeof(TableOnly), false)]
    public void TheRefusedEditsGuard_FiresOnlyOnAHandlerThatReadsThemWithoutSayingSo(Type handler, bool fires) =>
        ReadsRefusedEditsWithoutSayingSo(handler).Should().Be(fires);

    /// <summary>Owner 2026-12-11: the worklist's "To decide" keeps an item only when the caller can act on it; a claim that could not be
    /// read (no member) keeps it, so a fault never hides an item.</summary>
    [Theory]
    [InlineData(WorkItemClaimStates.Unclaimed, true, false)]
    [InlineData(WorkItemClaimStates.Unclaimed, false, true)]
    [InlineData(WorkItemClaimStates.Mine, false, false)]
    [InlineData(WorkItemClaimStates.Other, false, true)]
    public void IsWaitingOnOthers_OnlyAnItemTheCallerCannotActOn(string state, bool canClaim, bool waiting) =>
        SignalReadService.IsWaitingOnOthers(new WorklistClaim(state, CanClaim: canClaim)).Should().Be(waiting);

    [Fact]
    public void IsWaitingOnOthers_NoClaimMember_NoHandlerOrAFaultedRead_IsNeverWaiting() =>
        SignalReadService.IsWaitingOnOthers(null).Should().BeFalse();
}
