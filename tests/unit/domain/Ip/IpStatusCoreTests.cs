using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 029d (DEF-24, #4043): the status core in <c>Spaarke.Dataverse</c> as onboarding's registry runs it, and
/// the import's closed-on-landing rule (uac-r2 ruling, design-4043 §7 (a), (c)). The BFF's use of the same core is covered by the
/// unchanged <see cref="IpStatusRulesTests"/> and the stage-change tests.
/// </summary>
public class IpStatusCoreTests
{
    private const long Patent = 659490000;
    private const long Pending = 659490001;
    private const long Closed = IpStatus.ClosedLifecycle;
    private const long StateActive = 1;
    private const long StateNotActive = 2;
    private const long StageFiled = 10;
    private const long StageClosed = 90;

    private static readonly Guid RightId = Guid.Parse("a0290000-0000-4000-8000-0000000000e1");
    private static readonly Guid FiledStage = Guid.Parse("a0290000-0000-4000-8000-0000000000e2");
    private static readonly Guid ClosedStage = Guid.Parse("a0290000-0000-4000-8000-0000000000e3");
    private static readonly Guid Abandoned = Guid.Parse("a0290000-0000-4000-8000-0000000000e4");
    private static readonly Guid Expired = Guid.Parse("a0290000-0000-4000-8000-0000000000e5");
    private static readonly Guid Batch = Guid.Parse("a0290000-0000-4000-8000-0000000000b1");
    private static readonly Guid OtherBatch = Guid.Parse("a0290000-0000-4000-8000-0000000000b2");

    private static readonly InvariantWriteContext Import = new(
        new InvariantPrincipal.Migration("ip-import", Batch, Guid.Parse("a0290000-0000-4000-8000-0000000000a1"), "v1"), "corr-029d");

    private static readonly InvariantWriteContext AsPerson = new(
        new InvariantPrincipal.Person(Guid.Parse("a0290000-0000-4000-8000-0000000000a2"), Guid.Parse("a0290000-0000-4000-8000-0000000000a3")),
        "corr-029d");

    private static readonly IpStageFacts Filed = new(FiledStage, "FILED", Patent, Pending, StateActive, StageFiled);
    private static readonly IpStageFacts ClosedRow = new(ClosedStage, "CLOSED", Patent, Closed, null, StageClosed);
    private static readonly IpClosedReasonFacts AbandonedRow = new(Abandoned, "ABANDONED", NonRoutine: true, StateNotActive, false);
    private static readonly IpClosedReasonFacts ExpiredRow = new(Expired, "EXPIRED", NonRoutine: false, StateNotActive, false);

    private static InvariantRow Right(Guid stage, Guid? reason = null, bool landed = false, Guid? batch = null, params (string Column, object? Value)[] more)
    {
        var entity = new Entity(IpNumbering.RightTable, RightId)
        {
            [IpNumbering.IpTypeColumn] = new OptionSetValue((int)Patent),
            [IpClassification.StageColumn] = new EntityReference(IpStatus.StageTable, stage),
        };
        if (reason is { } r)
            entity[IpStatus.ClosedReasonColumn] = new EntityReference(IpStatus.ClosedReasonTable, r);
        if (landed)
        {
            entity[IpLanding.ImportBatchColumn] = new EntityReference("sprk_importbatch", batch ?? Batch);
            entity[IpLanding.SourceSystemColumn] = "legacy";
            entity[IpLanding.SourceIdColumn] = "R-1";
        }

        foreach (var (column, value) in more)
            entity[column] = value;
        return new InvariantRow(entity, InvariantOperation.Create);
    }

    private static ReferenceSnapshot.Builder Facts(bool? released = true)
    {
        var builder = new ReferenceSnapshot.Builder()
            .AddLoaded(IpRuleFacts.StageStatus, [FiledStage, ClosedStage], new Dictionary<Guid, IpCallerRead<IpStageFacts>>
            {
                [FiledStage] = IpCallerRead<IpStageFacts>.Of(Filed),
                [ClosedStage] = IpCallerRead<IpStageFacts>.Of(ClosedRow),
            })
            .AddLoaded(IpRuleFacts.ClosedReason, [Abandoned, Expired], new Dictionary<Guid, IpCallerRead<IpClosedReasonFacts>>
            {
                [Abandoned] = IpCallerRead<IpClosedReasonFacts>.Of(AbandonedRow),
                [Expired] = IpCallerRead<IpClosedReasonFacts>.Of(ExpiredRow),
            });
        if (released is { } state)
        {
            builder.AddLoaded(IpRuleFacts.ImportBatch, [Batch],
                new Dictionary<Guid, IpImportBatchState> { [Batch] = new IpImportBatchState(state) });
        }

        return builder;
    }

    // ── The status core ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Plan_ReadsTheStageFirst_AndTheClosedReasonOnlyForAClosingStage()
    {
        var open = new IpStatusRow(FiledStage, null, Patent, false, null);
        IpStatus.Plan(open, ReferenceSnapshot.Empty).Should().BeOfType<IpRuleStep.Pending>()
            .Which.Facts.Should().Equal(IpRuleFacts.StageStatus.For(FiledStage));
        IpStatus.Plan(open, Facts().Build()).Should().BeOfType<IpRuleStep.Status>()
            .Which.Outcome.Derived.Should().Be(new IpStatusValues(Pending, StateActive, StageFiled));

        var closing = new IpStatusRow(ClosedStage, Abandoned, Patent, false, null);
        var stageOnly = new ReferenceSnapshot.Builder()
            .AddLoaded(IpRuleFacts.StageStatus, [ClosedStage],
                new Dictionary<Guid, IpCallerRead<IpStageFacts>> { [ClosedStage] = IpCallerRead<IpStageFacts>.Of(ClosedRow) })
            .Build();
        IpStatus.Plan(closing, stageOnly).Should().BeOfType<IpRuleStep.Pending>()
            .Which.Facts.Should().Equal(IpRuleFacts.ClosedReason.For(Abandoned));

        // A cheap refusal (the IP type) decides before the closed reason is read.
        var otherType = closing with { RightIpType = 659490002 };
        IpStatus.Plan(otherType, stageOnly).Should().BeOfType<IpRuleStep.Status>()
            .Which.Outcome.Finding!.Code.Should().Be(IpRefusalCodes.StageIpTypeMismatch);
    }

    [Fact]
    public void StatusDerivation_ProposesTheDerivedColumns_AndRefusesADifferentSuppliedOne_OrAMissingClosedReason()
    {
        var derived = IpStatusDerivation.Instance.Derive(Right(FiledStage), Import, Facts().Build());
        derived.IsRejected.Should().BeFalse();
        // A choice is proposed as an SDK OptionSetValue (the registry row's type), never a raw number (review F2).
        derived.Proposed.Should().Contain(IpStatus.LifecycleColumn, new OptionSetValue((int)Pending))
            .And.Contain(IpStatus.St27StateColumn, new OptionSetValue((int)StateActive));

        IpStatusDerivation.Instance.Derive(Right(FiledStage, more: (IpStatus.St27StateColumn, new OptionSetValue(9))), Import, Facts().Build())
            .Code.Should().Be(IpRefusalCodes.LifecycleWrittenDirectly);
        IpStatusDerivation.Instance.Derive(Right(ClosedStage, landed: true), Import, Facts().Build())
            .Code.Should().Be(IpRefusalCodes.CloseWithoutReason);
        IpStatusDerivation.Instance.Derive(Right(FiledStage), Import, ReferenceSnapshot.Empty)
            .Code.Should().Be(IpRefusalCodes.StatusUndecided, "a stage that was not loaded never passes");
    }

    // ── Closed on import (design-4043 §7 (a)) ────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Import_MayLandARightClosed_RoutineOrNot_OnlyAsAReleasedBatchsOwnLandedRow()
    {
        var right = Right(ClosedStage, Abandoned, landed: true);
        IpStatusDerivation.Instance.FactsNeeded(right, Import).Should().Contain(IpRuleFacts.ImportBatch.For(Batch));

        var landed = IpStatusDerivation.Instance.Derive(right, Import, Facts().Build());
        landed.IsRejected.Should().BeFalse("a Released batch's own row may land closed, with no Decision Record");
        landed.Proposed.Should().Contain(IpStatus.LifecycleColumn, new OptionSetValue((int)Closed));
        IpStatusDerivation.Instance.Derive(Right(ClosedStage, Expired, landed: true), Import, Facts().Build()).IsRejected.Should().BeFalse();

        IpStatusDerivation.Instance.Derive(Right(ClosedStage, Expired, landed: false), Import, Facts().Build())
            .Code.Should().Be(IpRefusalCodes.ImportCloseNotAllowed, "a row without its landing columns is not a landed row");
        IpStatusDerivation.Instance.Derive(Right(ClosedStage, Abandoned, landed: true, batch: OtherBatch), Import, Facts().Build())
            .Code.Should().Be(IpRefusalCodes.ImportCloseNotAllowed, "a row of another batch is not this batch's");
        IpStatusDerivation.Instance.Derive(right, Import, Facts(released: false).Build())
            .Code.Should().Be(IpRefusalCodes.ImportCloseNotAllowed, "only a Released batch lands closed rights");
        IpStatusDerivation.Instance.Derive(right, Import, Facts(released: null).Build())
            .Code.Should().Be(IpRefusalCodes.StatusUndecided, "a batch state that was not loaded never passes");

        IpStatusDerivation.Instance.Derive(Right(FiledStage), Import, Facts(released: null).Build()).IsRejected
            .Should().BeFalse("an open right needs no batch state");
    }

    [Fact]
    public void APerson_NeverGetsTheImportsClose_FromLandingColumns()
    {
        // Must fire (§7 (c)): a person's row carrying every landing column, with a Released batch in the snapshot, still cannot be
        // written closed for a non-routine reason: landing columns are never a permission.
        var forged = Right(ClosedStage, Abandoned, landed: true);
        var refused = IpStatusDerivation.Instance.Derive(forged, AsPerson, Facts().Build());
        refused.Code.Should().Be(IpRefusalCodes.NonRoutineCloseNeedsStageChange);
        IpStatusDerivation.Instance.FactsNeeded(forged, AsPerson).Should().NotContain(IpRuleFacts.ImportBatch.For(Batch));

        // Must not fire: a routine close stays a person's to write, as on the BFF create.
        IpStatusDerivation.Instance.Derive(Right(ClosedStage, Expired), AsPerson, Facts().Build()).IsRejected.Should().BeFalse();
    }

    [Fact]
    public void AnEngineRun_GetsThePersonsAnswer_AndAWriterNobodyDecidedOnIsRefused()
    {
        var run = new InvariantPrincipal.EngineRun("engine", EngineRunKind.DocketBuild, Batch, Batch, null, null, Batch, null);
        var engine = new InvariantWriteContext(run, "corr-029d");
        var closed = Right(ClosedStage, Abandoned, landed: true);

        IpStatusDerivation.Instance.Derive(closed, engine, Facts().Build())
            .Code.Should().Be(IpRefusalCodes.NonRoutineCloseNeedsStageChange, "landing columns give a run no import permission");
        IpStatusDerivation.Instance.FactsNeeded(closed, engine).Should().NotContain(IpRuleFacts.ImportBatch.For(Batch));
        IpStatusDerivation.Instance.Derive(Right(ClosedStage, Expired), engine, Facts().Build()).IsRejected.Should().BeFalse();

        var unknown = new InvariantWriteContext(new UndecidedPrincipal(run), "corr-029d");
        IpStatusDerivation.Instance.Derive(Right(ClosedStage, Expired), unknown, Facts().Build())
            .Code.Should().Be(IpRefusalCodes.StatusUndecided, "the switch ends in a refusing arm");
    }

    /// <summary>A kind of principal no check was written for.</summary>
    private sealed record UndecidedPrincipal : InvariantPrincipal
    {
        public UndecidedPrincipal(InvariantPrincipal source)
            : base(source)
        {
        }
    }
}
