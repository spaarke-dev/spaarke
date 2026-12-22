using FluentAssertions;
using NodaTime;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution;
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
    // Task 064h: provider scope Off
    // =====================================================================================

    [Theory]
    [InlineData(null, null, false)]
    [InlineData(IpFactCodes.RenewalScopeEngineManaged, null, false)]
    [InlineData(IpFactCodes.RenewalScopeMonitorOnly, null, false)]
    [InlineData(IpFactCodes.RenewalScopeOff, null, true)]
    [InlineData(null, IpFactCodes.RenewalScopeOff, true)]
    [InlineData(IpFactCodes.RenewalScopeEngineManaged, IpFactCodes.RenewalScopeOff, false)] // the right wins over the family
    [InlineData(IpFactCodes.RenewalScopeMonitorOnly, IpFactCodes.RenewalScopeOff, false)]
    [InlineData(IpFactCodes.RenewalScopeOff, IpFactCodes.RenewalScopeEngineManaged, true)]
    [InlineData(123456789L, null, true)] // an unknown value is Off
    [InlineData(null, 123456789L, true)]
    [InlineData(IpFactCodes.RenewalScopeEngineManaged, 123456789L, false)]
    public void TheScope_IsResolvedRightThenFamily_AndOnlyOffRefuses(long? right, long? family, bool refused)
    {
        IpRenewalPeriodRules.ScopeProblem(right, family).Should().Be(refused ? "ip_renewal.scope_off" : null);
    }

    // =====================================================================================
    // Task 064h: the office zone
    // =====================================================================================

    [Theory]
    [InlineData("America/New_York", "America/New_York")]
    [InlineData("  Europe/London \t", "Europe/London")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("Europe/London", "Europe/London")]
    [InlineData("UTC", "UTC")]
    public void FromIntent_StoresTheOfficeZoneTrimmed_AndABlankOneIsNull(string? given, string? stored)
    {
        IpRenewalSamples.Period(4, zone: given).OfficeZoneId.Should().Be(stored);
    }

    [Fact]
    public void FromIntent_NeverStoresAZoneLongerThanTheColumn_NorTruncatesIt()
    {
        var atTheCap = new string('a', IpRenewalPeriodRules.OfficeZoneMaxLength);

        IpRenewalPeriodRules.OfficeZoneMaxLength.Should().Be(64, "sprk_officetimezone is text 64, as the engine Task's stamp");
        IpRenewalPeriodRules.OfficeZoneMaxLength.Should().Be(EngineEventColumns.OfficeTimeZoneMaxLength, "one length for both columns");
        IpRenewalSamples.Period(4, zone: atTheCap + "b").OfficeZoneId.Should().BeNull("a longer id would fail the column; it is no zone, not a cut-off one");
        IpRenewalSamples.Period(4, zone: "America/New_York" + new string(' ', 80)).OfficeZoneId.Should().Be("America/New_York", "the length is judged on the trimmed id");
    }

    // Task 064h (uac-r2 K4): one zone check. W3 stores only an id the engine itself accepts (EngineEventColumns.ZoneIdProblem).
    [Theory]
    [InlineData("Mars/Olympus_Mons")]            // well formed, not a pinned zone
    [InlineData("Eastern Standard Time")]        // a Windows id (a space)
    [InlineData("America/New\u0000York")]        // a control character inside the id
    [InlineData("America/New\tYork")]
    [InlineData("America/New\nYork")]
    [InlineData("America/New_York\u0007")]       // a control character at the end is not whitespace to Trim
    [InlineData("America/New_York\u200B")]       // a zero-width space is no zone character either
    [InlineData("UTC+01")]                       // a fixed offset is not an IANA zone
    [InlineData("america/new_york")]             // ids are exact
    public void FromIntent_StoresNoZone_ForAnIdTheEngineRefuses(string given)
    {
        EngineEventColumns.ZoneIdProblem(given.Trim()).Should().NotBeNull("the case is one the engine refuses");
        IpRenewalSamples.Period(4, zone: given).OfficeZoneId.Should().BeNull();
        IpRenewalPeriodRules.OfficeZoneOf(given).Should().BeNull();
    }

    [Fact]
    public void TheStoredZone_IsExactlyWhatTheEngineAccepts_ForEveryPinnedZone()
    {
        foreach (var id in new[] { "America/New_York", "Europe/London", "Asia/Tokyo", "Australia/Sydney", "UTC", "Etc/GMT+5" })
        {
            EngineEventColumns.ZoneIdProblem(id).Should().BeNull(id);
            IpRenewalPeriodRules.OfficeZoneOf(id).Should().Be(id);
        }
    }

    [Fact]
    public void AnOpenRow_WithTheEnginesValuesButAnotherZone_IsUpdated_AndOneWithTheSameZone_IsAlreadyWritten()
    {
        var withZone = IpRenewalSamples.Period(4, zone: "America/New_York");
        var predates = IpRenewalSamples.RowFor(withZone) with { OfficeZoneId = null };

        IpRenewalPeriodRules.Decide(withZone, Me, IpRenewalSamples.RowFor(withZone), []).Kind
            .Should().Be(IpRenewalDecisionKind.AlreadyWritten, "the zone is the engine's");
        IpRenewalPeriodRules.Decide(withZone, Me, predates, [])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Update, IpRenewalPeriodRules.UpdatedCode, Restored: false),
                "a row written before the column existed is filled in");
        IpRenewalPeriodRules.Decide(withZone, Me, predates with { OfficeZoneId = "Europe/London" }, []).Kind
            .Should().Be(IpRenewalDecisionKind.Update, "a natively edited zone is restored");
        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(4), Me, predates with { OfficeZoneId = "Europe/London" }, []).Kind
            .Should().Be(IpRenewalDecisionKind.Update, "the engine now has no calendar for the office: the zone is cleared");
        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(4), Me, IpRenewalSamples.RowFor(IpRenewalSamples.Period(4)) with { OfficeZoneId = "" }, []).Kind
            .Should().Be(IpRenewalDecisionKind.AlreadyWritten, "an empty stored zone is no zone");
    }

    [Fact]
    public void AClosedRow_IsNeverRewrittenForAZone()
    {
        var withZone = IpRenewalSamples.Period(4, zone: "America/New_York");
        var recorded = IpRenewalSamples.RowFor(withZone) with { OfficeZoneId = null, Outcome = IpFactCodes.OutcomePaid };

        IpRenewalPeriodRules.Decide(withZone, Me, recorded, []).Kind
            .Should().Be(IpRenewalDecisionKind.AlreadyWritten, "history is not rewritten; the zone alone is no reason to refuse it either");
    }

    [Fact]
    public void AnAbandonedRow_IsNeverRewrittenForAZone_SoOneWithNoZoneStaysWithNone()
    {
        // uac-r2 K2: Abandoned is a recorded outcome, so the row is history. W5 judges the lapse date on it; with no zone it never closes there.
        var withZone = IpRenewalSamples.Period(4, zone: "America/New_York");
        var abandoned = IpRenewalSamples.RowFor(withZone) with { OfficeZoneId = null, Outcome = IpFactCodes.OutcomeAbandoned };

        IpRenewalPeriodRules.Decide(withZone, Me, abandoned, []).Kind
            .Should().Be(IpRenewalDecisionKind.AlreadyWritten, "an Abandoned row is not rewritten for a zone");
        IpRenewalPeriodRules.Decide(withZone, Me, abandoned with { OfficeZoneId = "Europe/London" }, []).Kind
            .Should().Be(IpRenewalDecisionKind.AlreadyWritten, "nor changed to another one");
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
    public void APeriodAfterAnAbandonedPeriod_IsRefusedAfterAbandon_AndAPaidPeriodDoesNotBlock()
    {
        // Task 064a (owner 2026-12-19): ABANDON and DO_NOT_RENEW both leave outcome Abandoned; nothing is written after it.
        var abandoned = IpRenewalSamples.RowFor(IpRenewalSamples.Period(4)) with { Outcome = IpFactCodes.OutcomeAbandoned };
        var paid = IpRenewalSamples.RowFor(IpRenewalSamples.Period(4)) with { Outcome = IpFactCodes.OutcomePaid };

        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(5), Me, null, [abandoned])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Refuse, IpRenewalPeriodRules.AfterAbandonCode));
        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(9), Me, null, [abandoned]).Code.Should().Be(IpRenewalPeriodRules.AfterAbandonCode);
        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(5), Me, null, [paid]).Kind.Should().Be(IpRenewalDecisionKind.Create);

        // A row a person created is no evidence either way.
        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(5), Me, null, [abandoned with { CreatedBy = Person }])
            .Kind.Should().Be(IpRenewalDecisionKind.Create);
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
    public void AnApplicationRowAtNoW3Id_IsIgnored_OpenOrRecorded()
    {
        // uac-r2 063a AGREE follow-up 1: an application row at no W3 id (onboarding's import writer, task 070) is no evidence; its stored
        // period number is user-editable. Neither a recorded one (refusing period 6 as recorded) nor an open one (blocking period 8) counts.
        var imported = new IpRenewalRow { Id = Guid.NewGuid(), CreatedBy = Me, ModifiedBy = Me, RightId = Right, PeriodNumber = 7, Outcome = IpFactCodes.OutcomePaid };
        var importedOpen = imported with { Id = Guid.NewGuid(), PeriodNumber = 9, Outcome = null };

        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(6), Me, null, [imported]).Kind.Should().Be(IpRenewalDecisionKind.Create);
        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(8), Me, null, [imported, importedOpen]).Kind.Should().Be(IpRenewalDecisionKind.Create);
    }

    [Fact]
    public void AW3RowRePointedFromAnotherRight_IsIgnored()
    {
        // uac-r2 063a AGREE follow-up 1: another right's W3 row (open, period 3), its sprk_rightid natively re-pointed here, sits at no W3 id
        // of this right, so it does not block this right's period 4.
        var otherRight = Guid.Parse("a0630000-0000-4000-8000-0000000000f2");
        var moved = new IpRenewalRow
        {
            Id = IpRenewalPeriodRules.RowIdOf(otherRight, null, 3),
            CreatedBy = Me,
            ModifiedBy = Person,
            RightId = Right,
            PeriodNumber = 3,
        };

        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(4), Me, null, [moved]).Kind.Should().Be(IpRenewalDecisionKind.Create);
    }
}

/// <summary>Shared samples for the W3 tests (domain and data-mutation).</summary>
public class IpRenewalPeriodRulesPass1Tests
{
    private static readonly Guid Me = IpRenewalSamples.Me;
    private static readonly Guid Person = IpRenewalSamples.Person;
    private const long NotPayable = 100000002;
    private const long Cancelled = 100000004;

    [Fact]
    public void ARuleKeyLongerThanItsColumn_IsRefusedFinal_NotRetried()
    {
        // uac-r2 pass 1 known limit (fixed): sprk_engineruleref holds 100 characters. A longer key would fail every transaction (retryable,
        // never clearing); it is refused as a payload W3 cannot write.
        IpRenewalPeriodRules.Decide(IpRenewalSamples.Period(4, ruleKey: new string('K', 101)), Me, null, [])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Refuse, IpRenewalPeriodRules.PayloadInvalidCode));
        IpRenewalPeriodRules.ShapeProblem(IpRenewalSamples.Period(4, ruleKey: new string('K', IpRenewalPeriodRules.RuleRefMaxLength))).Should().BeNull();
        IpRenewalPeriodRules.RuleVersionText(int.MinValue).Length.Should().BeLessThanOrEqualTo(IpRenewalPeriodRules.RuleVersionMaxLength,
            "an int version always fits its column; the check stays for a future text version");
    }

    [Theory]
    [InlineData(NotPayable)]
    [InlineData(Cancelled)]
    public void AReSendOfANotPayableOrCancelledPeriod_IsAlreadyWritten_AndSaysTheClosedPeriodWasReplanned(long outcome)
    {
        // Contract 1.3.0 §3.4 step 5: recorded = paid, paid by another channel, abandoned. A not payable or cancelled row is dead, not history.
        var p = IpRenewalSamples.Period(4);
        var dead = IpRenewalSamples.RowFor(p) with { Outcome = outcome };

        IpRenewalPeriodRules.Decide(p, Me, dead, []).Should().Be(
            new IpRenewalDecision(IpRenewalDecisionKind.AlreadyWritten, IpRenewalPeriodRules.AlreadyWrittenCode, ClosedReplanned: true));
        IpRenewalPeriodRules.Decide(p, Me, dead with { Outcome = IpFactCodes.OutcomePaid }, []).ClosedReplanned
            .Should().BeFalse("a recorded period's re-send is an ordinary re-send");
        IpRenewalPeriodRules.LastRecordedPeriod([(4, dead)]).Should().BeNull("not counted as recorded");
    }

    [Fact]
    public void TheRestoreWarning_FiresWhenOnlyModifiedOnBehalfOfIsSet()
    {
        // U1: the application last modified the row, but on someone's behalf: that is a person's edit too.
        var p = IpRenewalSamples.Period(4);
        var row = IpRenewalSamples.RowFor(p) with { ModifiedBy = Me, ModifiedOnBehalfBy = Person, PeriodNumber = 9 };

        IpRenewalPeriodRules.Decide(p, Me, row, []).Should().Be(
            new IpRenewalDecision(IpRenewalDecisionKind.Update, IpRenewalPeriodRules.UpdatedCode, Restored: true));
    }

    [Fact]
    public void TheRightsDate_IsReassertedOnlyForTheOpenRow_WhenItDiffers_AndNeverForAPeriodPaidByAnotherChannel()
    {
        var p = IpRenewalSamples.Period(4);
        var open = IpRenewalSamples.RowFor(p);

        IpRenewalPeriodRules.RightDateToRestore(p, open, new DateOnly(2031, 1, 1)).Should().BeTrue();
        IpRenewalPeriodRules.RightDateToRestore(p, open, null).Should().BeTrue();
        IpRenewalPeriodRules.RightDateToRestore(p, open, p.NextRenewalDate).Should().BeFalse("nothing differs");
        IpRenewalPeriodRules.RightDateToRestore(p, open with { Outcome = IpFactCodes.OutcomePaid }, new DateOnly(2031, 1, 1))
            .Should().BeFalse("a recorded period's re-send never moves the right back to its older date");
        IpRenewalPeriodRules.RightDateToRestore(p, null, new DateOnly(2031, 1, 1)).Should().BeFalse();
        IpRenewalPeriodRules.RightDateToRestore(IpRenewalSamples.Period(4, paidOtherChannel: true), open, new DateOnly(2031, 1, 1))
            .Should().BeFalse("a period paid by another channel never writes the right's date");
    }

    [Fact]
    public void TheNextRenewalDate_IsTheWritersAlone_RefusedToEveryGenericWrite_AndNeverMapped()
    {
        // uac-r2 pass 1 F3: the right's sprk_nextrenewaldate is writer-only and mapping-protected.
        Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.RefuseWriterOnlyColumns("sprk_ipright", ["sprk_nextrenewaldate"])
            .Should().NotBeNull();
        Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.RefuseWriterOnlyColumns("sprk_ipright", ["sprk_expirydate"])
            .Should().BeNull("must not fire: an ordinary column");
        Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.Get("sprk_ipright").MappingProtectedColumns.Should().Contain("sprk_nextrenewaldate");
    }
}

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
        Guid? right = null, string ruleKey = "EP-PAT-ANNUITY", string? zone = null)
    {
        var dueDate = due ?? new LocalDate(2026, 6, 1);
        var intent = new RaiseRenewalIntent
        {
            IntentId = $"intent-{period}",
            MemberKey = "renewal",
            Gate = ContentGate.Auto,
            Trace = new DerivationTrace
            {
                Rule = new PlanRuleReference { RuleKey = ruleKey, Version = 3, ContentHash = "sha256:" + new string('0', 64) },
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
        return IpRenewalPeriod.FromIntent(intent, right ?? Right, "2026.12.1", Run, zone);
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
        OfficeZoneId = p.OfficeZoneId,
    };
}
