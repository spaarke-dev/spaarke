using FluentAssertions;
using NodaTime;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 063 (slice 063a; contract §3.3 W3, uac-r2 conditions and binding additions 2026-12-17): the pure rules of the
/// renewal period writer (<see cref="IpRenewalPeriodRules"/>): the payload built only from the engine's intent, the deterministic row id, the
/// shape refusals and every branch of the one-open-period invariant, keyed on the row id and the application's authorship (never on a stored
/// engine value). Domain-logic tests (ADR-038): no mocks, no I/O.
/// </summary>
public class IpRenewalPeriodRulesTests
{
    private static readonly Guid Right = IpRenewalSamples.Right;
    private static readonly Guid Me = IpRenewalSamples.Me;
    private static readonly Guid Person = IpRenewalSamples.Person;

    // =====================================================================================
    // The payload and the row id
    // =====================================================================================

    [Fact]
    public void FromIntent_TakesEveryValueFromTheIntentAndTheRun()
    {
        var p = IpRenewalSamples.Period(4, through: 6, kind: "GRANT");

        p.RightId.Should().Be(Right);
        p.DesignItemId.Should().BeNull();
        p.PeriodNumber.Should().Be(4);
        p.PeriodsCovered.Should().Be(3);
        p.BasisDate.Should().Be(new DateOnly(2022, 6, 1));
        p.BasisDateKind.Should().Be("GRANT");
        p.DueDate.Should().Be(new DateOnly(2026, 6, 1));
        p.GraceEnd.Should().Be(new DateOnly(2026, 12, 1));
        p.InstructionDeadline.Should().Be(new DateOnly(2026, 4, 1));
        p.NextRenewalDate.Should().Be(new DateOnly(2026, 6, 1));
        p.RuleKey.Should().Be("EP-PAT-ANNUITY");
        p.RuleVersion.Should().Be(3);
        p.ReleaseId.Should().Be("2026.12.1");
        p.RunId.Should().Be(IpRenewalSamples.Run);
        p.IdempotencyKey.Should().Be("intent-4");
        p.PaidOtherChannel.Should().BeFalse();
        IpRenewalSamples.Period(4).PeriodsCovered.Should().Be(1, "one term when there is no through period");
    }

    [Fact]
    public void TheRowId_IsDerivedFromRightDesignItemAndPeriod_Only()
    {
        var id = IpRenewalPeriodRules.RowIdOf(Right, null, 4);

        IpRenewalPeriodRules.RowIdOf(Right, null, 4).Should().Be(id);
        IpRenewalPeriodRules.RowIdOf(Right, null, 5).Should().NotBe(id);
        IpRenewalPeriodRules.RowIdOf(Guid.NewGuid(), null, 4).Should().NotBe(id);
        IpRenewalPeriodRules.RowIdOf(Right, Guid.NewGuid(), 4).Should().NotBe(id);
        IpRenewalPeriodRules.PeriodsById(Right, null).Should().HaveCount(IpRenewalPeriodRules.MaxPeriod).And.Contain(id, 4);
    }

    [Theory]
    [InlineData(4, null, "Year 4")]
    [InlineData(4, 6, "Year 4-6")]
    public void TheName_IsReadable(int period, int? through, string expected) =>
        IpRenewalPeriodRules.NameOf(IpRenewalSamples.Period(period, through: through)).Should().Be(expected);

    [Fact]
    public void ADesignItem_IsRefused_UntilRules405ResolvesItsKey()
    {
        var p = IpRenewalSamples.Period(4, designItem: "D-1");

        p.DesignItemKey.Should().Be("D-1");
        IpRenewalPeriodRules.Decide(p, Me, null, []).Should().Be(
            new IpRenewalDecision(IpRenewalDecisionKind.Refuse, IpRenewalPeriodRules.DesignItemUnsupportedCode));
    }

    [Theory]
    [InlineData(0, null, null)]
    [InlineData(201, null, null)]
    [InlineData(4, 3, null)]
    [InlineData(4, null, "PRIORITY")]
    public void AShapeW3CannotWrite_IsRefused(int period, int? through, string? kind) =>
        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(period, through: through, kind: kind), Me, null, [])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Refuse, IpRenewalPeriodRules.PayloadInvalidCode));

    // =====================================================================================
    // The row at the period's id
    // =====================================================================================

    [Fact]
    public void NoRow_AndNoOtherPeriod_IsCreated() =>
        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(4), Me, null, [])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Create, IpRenewalPeriodRules.WrittenCode));

    [Fact]
    public void TheSamePeriod_WithTheEngineValues_IsAlreadyWritten()
    {
        var p = IpRenewalSamples.Period(4);

        IpRenewalPeriodRules.Decide(p, Me, IpRenewalSamples.RowFor(p), [])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.AlreadyWritten, IpRenewalPeriodRules.AlreadyWrittenCode));
    }

    [Fact]
    public void TheSameOpenPeriod_WithChangedEngineDates_IsUpdated_WithoutARestoreWarning()
    {
        var written = IpRenewalSamples.RowFor(IpRenewalSamples.Period(4));
        var recalculated = IpRenewalSamples.Period(4, due: new LocalDate(2026, 7, 1));

        IpRenewalPeriodRules.Decide(recalculated, Me, written, [])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Update, IpRenewalPeriodRules.UpdatedCode, Restored: false));
    }

    [Fact]
    public void AUserEditedPeriodNumberOrDueDate_IsRestored_AndNeverRefusesTheEnginesPeriod()
    {
        // uac-r2 addition (c): a person natively edits the stored period number and due date of W3's open row.
        var p = IpRenewalSamples.Period(4);
        var edited = IpRenewalSamples.RowFor(p) with { PeriodNumber = 9, DueDate = new DateOnly(2030, 1, 1), ModifiedBy = Person };

        IpRenewalPeriodRules.Decide(p, Me, edited, [edited])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Update, IpRenewalPeriodRules.UpdatedCode, Restored: true));
    }

    [Fact]
    public void ARowAtTheIdTheApplicationDidNotWrite_IsRefusedAsForeign_NeverAdopted()
    {
        var p = IpRenewalSamples.Period(4);

        IpRenewalPeriodRules.Decide(p, Me, IpRenewalSamples.RowFor(p) with { CreatedBy = Person }, []).Code
            .Should().Be(IpRenewalPeriodRules.IdForeignCode);
        IpRenewalPeriodRules.Decide(p, Me, IpRenewalSamples.RowFor(p) with { CreatedOnBehalfBy = Person }, []).Code
            .Should().Be(IpRenewalPeriodRules.IdForeignCode, "a row created on a person's behalf is not the application's");
        IpRenewalPeriodRules.Decide(p, Guid.Empty, IpRenewalSamples.RowFor(p) with { CreatedBy = Guid.Empty }, []).Code
            .Should().Be(IpRenewalPeriodRules.IdForeignCode, "an unknown identity never matches");
    }

    [Fact]
    public void ARecordedRowAtTheId_IsAlreadyWrittenWithTheSameValues_AndRefusedWithOthers()
    {
        var p = IpRenewalSamples.Period(4);
        var recorded = IpRenewalSamples.RowFor(p) with { Outcome = IpFactCodes.OutcomePaid };

        IpRenewalPeriodRules.Decide(p, Me, recorded, []).Kind.Should().Be(IpRenewalDecisionKind.AlreadyWritten);
        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(4, due: new LocalDate(2026, 8, 1)), Me, recorded, [])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Refuse, IpRenewalPeriodRules.PeriodRecordedCode));
        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(4, due: new LocalDate(2026, 8, 1)), Me, recorded with { Outcome = 100000004 }, [])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Refuse, IpRenewalPeriodRules.PeriodNotOpenCode), "a cancelled period is not open");
    }

    // =====================================================================================
    // The right's other rows
    // =====================================================================================

    [Fact]
    public void ADifferentPeriod_WhileOneIsOpen_IsRefused()
    {
        var open3 = IpRenewalSamples.RowFor(IpRenewalSamples.Period(3));

        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(4), Me, null, [open3])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Refuse, IpRenewalPeriodRules.PeriodNotOpenCode));
        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(4), Me, null, [open3 with { Outcome = IpFactCodes.OutcomeOnHold }])
            .Code.Should().Be(IpRenewalPeriodRules.PeriodNotOpenCode, "on hold is open");
    }

    [Fact]
    public void APeriodAtOrBelowTheLastRecorded_IsRefused_CountingThroughThePeriodsCovered()
    {
        // Period 3 recorded as a block of three (3 to 5): the last recorded period is 5.
        var block = IpRenewalSamples.RowFor(IpRenewalSamples.Period(3, through: 5)) with { Outcome = IpFactCodes.OutcomePaid };

        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(5), Me, null, [block]).Code.Should().Be(IpRenewalPeriodRules.PeriodRecordedCode);
        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(2), Me, null, [block]).Code.Should().Be(IpRenewalPeriodRules.PeriodRecordedCode);
        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(6), Me, null, [block]).Kind.Should().Be(IpRenewalDecisionKind.Create);
    }

    [Fact]
    public void TheOpenPeriodScan_ReadsAW3RowsPeriodFromItsId_NotFromTheStoredNumber()
    {
        // W3's open row of period 3, its stored number edited to 4: the engine's period 4 is still a second open period.
        var open3 = IpRenewalSamples.RowFor(IpRenewalSamples.Period(3)) with { PeriodNumber = 4, ModifiedBy = Person };
        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(4), Me, null, [open3]).Code.Should().Be(IpRenewalPeriodRules.PeriodNotOpenCode);

        // W3's recorded row of period 3, its stored number edited to 9: the engine's period 4 is not refused as recorded.
        var paid3 = IpRenewalSamples.RowFor(IpRenewalSamples.Period(3)) with { Outcome = IpFactCodes.OutcomePaid, PeriodNumber = 9, ModifiedBy = Person };
        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(4), Me, null, [paid3]).Kind.Should().Be(IpRenewalDecisionKind.Create);
    }

    [Fact]
    public void RowsAPersonCreated_AreIgnoredByTheInvariant()
    {
        var foreignOpen = new IpRenewalRow { Id = Guid.NewGuid(), CreatedBy = Person, ModifiedBy = Person, RightId = Right, PeriodNumber = 2 };
        var foreignPaid = foreignOpen with { Id = Guid.NewGuid(), PeriodNumber = 9, Outcome = IpFactCodes.OutcomePaid };

        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(4), Me, null, [foreignOpen, foreignPaid]).Kind.Should().Be(IpRenewalDecisionKind.Create);
    }

    [Fact]
    public void AnApplicationRowAtNoW3Id_CountsAtItsStoredPeriod()
    {
        // Onboarding's import writer (task 070) writes as the application, at no W3 id: its stored period is the only evidence.
        var imported = new IpRenewalRow { Id = Guid.NewGuid(), CreatedBy = Me, ModifiedBy = Me, RightId = Right, PeriodNumber = 7, Outcome = IpFactCodes.OutcomePaid };

        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(6), Me, null, [imported]).Code.Should().Be(IpRenewalPeriodRules.PeriodRecordedCode);
        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(8), Me, null, [imported]).Kind.Should().Be(IpRenewalDecisionKind.Create);
    }
}

/// <summary>Shared samples for the W3 tests (domain and data-mutation).</summary>
internal static class IpRenewalSamples
{
    internal static readonly Guid Right = Guid.Parse("06300000-0000-4000-8000-0000000000a1");
    internal static readonly Guid Family = Guid.Parse("06300000-0000-4000-8000-0000000000f1");
    internal static readonly Guid Me = Guid.Parse("06300000-0000-4000-8000-0000000000ee");
    internal static readonly Guid Person = Guid.Parse("06300000-0000-4000-8000-0000000000d1");
    internal static readonly Guid Run = Guid.Parse("06300000-0000-4000-8000-0000000000c1");

    /// <summary>A period as the engine raises it: by default year 4 of an annuity, basis grant date 2022-06-01, due 2026-06-01.</summary>
    internal static IpRenewalPeriod Period(
        int period, int? through = null, string? kind = "GRANT", LocalDate? due = null, string? designItem = null, bool? paidOtherChannel = null,
        Guid? right = null)
    {
        var dueDate = due ?? new LocalDate(2026, 6, 1);
        var intent = new RaiseRenewalIntent
        {
            IntentId = $"intent-{period}",
            MemberKey = "renewal",
            Gate = ContentGate.Auto,
            Trace = new DerivationTrace
            {
                Rule = new PlanRuleReference { RuleKey = "EP-PAT-ANNUITY", Version = 3, ContentHash = "sha256:" + new string('0', 64) },
                EffectiveDate = new LocalDate(2026, 1, 1),
                Steps = [],
                Facts = [],
                Authorities = [],
            },
            PeriodNumber = period,
            ThroughPeriodNumber = through,
            PeriodKind = ParametersCyclePeriodKind.Annuity,
            DesignItem = designItem,
            BasisDate = new LocalDate(2022, 6, 1),
            BasisDateKind = kind,
            DueDate = dueDate,
            GraceEnd = new LocalDate(2026, 12, 1),
            InstructionDeadline = new LocalDate(2026, 4, 1),
            NextRenewalDate = dueDate,
            PaidOtherChannel = paidOtherChannel,
        };
        return IpRenewalPeriod.FromIntent(intent, right ?? Right, "2026.12.1", Run);
    }

    /// <summary>The row W3 writes for <paramref name="p"/>, as stored (open; created and last modified by the application).</summary>
    internal static IpRenewalRow RowFor(IpRenewalPeriod p) => new()
    {
        Id = IpRenewalPeriodRules.RowIdOf(p.RightId, p.DesignItemId, p.PeriodNumber),
        CreatedBy = Me,
        ModifiedBy = Me,
        RightId = p.RightId,
        PeriodNumber = p.PeriodNumber,
        PeriodsCovered = p.PeriodsCovered,
        BasisDate = p.BasisDate,
        BasisKind = IpRenewalPeriodRules.BasisKindOf(p.BasisDateKind),
        DueDate = p.DueDate,
        GraceEnd = p.GraceEnd,
        InstructionDeadline = p.InstructionDeadline,
        EngineRuleRef = p.RuleKey,
        EngineRuleVersion = IpRenewalPeriodRules.RuleVersionText(p.RuleVersion),
    };
}
