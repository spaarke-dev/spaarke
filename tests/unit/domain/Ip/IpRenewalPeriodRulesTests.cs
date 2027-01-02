using FluentAssertions;
using NodaTime;
using Spaarke.Dataverse.Ip;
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
/// shape refusals and every branch of the one-open-period invariant, over the right's judged history (<see cref="IpRenewalHistoryTests"/>).
/// Domain-logic tests (ADR-038): no mocks, no I/O.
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
        var id = IpRenewalRowId.RowIdOf(Right, null, 4);

        IpRenewalRowId.RowIdOf(Right, null, 4).Should().Be(id);
        IpRenewalRowId.RowIdOf(Right, null, 5).Should().NotBe(id);
        IpRenewalRowId.RowIdOf(Guid.NewGuid(), null, 4).Should().NotBe(id);
        IpRenewalRowId.RowIdOf(Right, Guid.NewGuid(), 4).Should().NotBe(id);
        IpRenewalPeriodRules.PeriodsById(Right, null).Should().HaveCount(IpRenewalRowId.MaxPeriod).And.Contain(id, 4);
    }

    [Theory]
    [InlineData(4, null, "Year 4")]
    [InlineData(4, 6, "Year 4-6")]
    public void TheName_IsReadable(int period, int? through, string expected) =>
        IpRenewalPeriodRules.NameOf(IpRenewalSamples.Period(period, through: through)).Should().Be(expected);

    // =====================================================================================
    // Issue #4860: the title an update writes
    // =====================================================================================

    /// <summary>The stored title follows a change of the number or the count, while it is the one W3 gives for the stored values.</summary>
    [Theory]
    [InlineData(5, 6, "Year 5-6", 5, 7, "Year 5-7")]
    [InlineData(5, null, "Year 5", 5, 6, "Year 5-6")]
    [InlineData(5, 6, "Year 5-6", 5, null, "Year 5")]
    [InlineData(4, null, "Year 4", 5, null, "Year 5")]
    [InlineData(4, 5, "Year 4-5", 6, 7, "Year 6-7")]
    public void TheTitle_FollowsTheNumberAndTheCount_WhileItIsTheWritersOwn(
        int oldPeriod, int? oldThrough, string stored, int period, int? through, string expected)
    {
        var row = IpRenewalSamples.RowFor(IpRenewalSamples.Period(oldPeriod, through: oldThrough)) with { Name = stored };

        IpRenewalPeriodRules.NameFollowing(row, IpRenewalSamples.Period(period, through: through)).Should().Be(expected);
    }

    /// <summary>Compared exactly: nothing trimmed, case kept. An empty title is not one W3 gives. "Term 5-6" is what a row of another kind holds.</summary>
    [Theory]
    [InlineData("Second instalment")]
    [InlineData("Year 5-6 ")]
    [InlineData("year 5-6")]
    [InlineData("Year 5")]
    [InlineData("Term 5-6")]
    [InlineData("")]
    [InlineData(null)]
    public void AnyOtherTitle_IsNotWritten(string? stored)
    {
        var row = IpRenewalSamples.RowFor(IpRenewalSamples.Period(5, through: 6)) with { Name = stored };

        IpRenewalPeriodRules.NameFollowing(row, IpRenewalSamples.Period(5, through: 7)).Should().BeNull();
    }

    [Theory]
    [InlineData("Year 5-6")]
    [InlineData("Year 5")]
    [InlineData("Second instalment")]
    public void WithNoChangeOfNumberOrCount_NoTitleIsWritten_WhateverIsStored(string stored)
    {
        var period = IpRenewalSamples.Period(5, through: 6);
        var row = IpRenewalSamples.RowFor(period) with { Name = stored };

        IpRenewalPeriodRules.NameFollowing(row, IpRenewalSamples.Period(5, through: 6, due: new LocalDate(2026, 7, 1))).Should().BeNull();
    }

    [Fact]
    public void ARowWithoutItsNumberOrCount_GivesNoTitleToCompareWith()
    {
        var row = IpRenewalSamples.RowFor(IpRenewalSamples.Period(5)) with { Name = "Year 5" };
        var period = IpRenewalSamples.Period(5, through: 6);

        IpRenewalPeriodRules.NameFollowing(row with { PeriodNumber = null }, period).Should().BeNull();
        IpRenewalPeriodRules.NameFollowing(row with { PeriodsCovered = null }, period).Should().BeNull();
    }

    [Fact]
    public void ADesignItem_IsRefused_UntilRules405ResolvesItsKey()
    {
        var p = IpRenewalSamples.Period(4, designItem: "D-1");

        p.DesignItemKey.Should().Be("D-1");
        IpRenewalSamples.Decide(p, Me, null, []).Should().Be(
            new IpRenewalDecision(IpRenewalDecisionKind.Refuse, IpRenewalPeriodRules.DesignItemUnsupportedCode));
    }

    [Theory]
    [InlineData(0, null, null)]
    [InlineData(201, null, null)]
    [InlineData(4, 3, null)]
    [InlineData(4, null, "PRIORITY")]
    public void AShapeW3CannotWrite_IsRefused(int period, int? through, string? kind) =>
        IpRenewalSamples.Decide(IpRenewalSamples.Period(period, through: through, kind: kind), Me, null, [])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Refuse, IpRenewalPeriodRules.PayloadInvalidCode));

    // =====================================================================================
    // The row at the period's id
    // =====================================================================================

    [Fact]
    public void NoRow_AndNoOtherPeriod_IsCreated() =>
        IpRenewalSamples.Decide(IpRenewalSamples.Period(4), Me, null, [])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Create, IpRenewalPeriodRules.WrittenCode));

    [Fact]
    public void TheSamePeriod_WithTheEngineValues_IsAlreadyWritten()
    {
        var p = IpRenewalSamples.Period(4);

        IpRenewalSamples.Decide(p, Me, IpRenewalSamples.RowFor(p), [])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.AlreadyWritten, IpRenewalPeriodRules.AlreadyWrittenCode));
    }

    [Fact]
    public void TheSameOpenPeriod_WithChangedEngineDates_IsUpdated_WithoutARestoreWarning()
    {
        var written = IpRenewalSamples.RowFor(IpRenewalSamples.Period(4));
        var recalculated = IpRenewalSamples.Period(4, due: new LocalDate(2026, 7, 1));

        IpRenewalSamples.Decide(recalculated, Me, written, [])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Update, IpRenewalPeriodRules.UpdatedCode, Restored: false));
    }

    [Fact]
    public void AUserEditedDueDate_IsRestored_AndNeverRefusesTheEnginesPeriod()
    {
        // uac-r2 addition (c): a person natively edits the due date of W3's open row, whose identity is intact.
        var p = IpRenewalSamples.Period(4);
        var edited = IpRenewalSamples.RowFor(p) with { DueDate = new DateOnly(2030, 1, 1), ModifiedBy = Person };

        IpRenewalSamples.Decide(p, Me, edited, [edited])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Update, IpRenewalPeriodRules.UpdatedCode, Restored: true));
    }

    [Fact]
    public void ARowAtTheIdThatAPersonCreated_IsRefusedAsForeign_NeverAdopted()
    {
        var p = IpRenewalSamples.Period(4);

        IpRenewalSamples.Decide(p, Me, IpRenewalSamples.RowFor(p) with { CreatedBy = Person }, []).Code
            .Should().Be(IpRenewalPeriodRules.IdForeignCode);
        IpRenewalSamples.Decide(p, Me, IpRenewalSamples.RowFor(p) with { CreatedBy = Person, CreatedOnBehalfBy = IpRenewalSamples.OtherApplication }, []).Code
            .Should().Be(IpRenewalPeriodRules.IdForeignCode, "created by an application acting for the person: still the person's");
    }

    [Fact]
    public void AnUnreadableHistory_RefusesThePeriod_WithARowAtItsIdOrWithout_AfterTheShape()
    {
        // The unreadable row at the id itself, whose stored number names another period: W3 corrects no identity.
        var p = IpRenewalSamples.Period(4);
        var refused = new IpRenewalDecision(IpRenewalDecisionKind.Refuse, "ip_renewal.history_unreadable");
        var renumbered = IpRenewalSamples.RowFor(p) with { PeriodNumber = 9, ModifiedBy = Person };
        IpRenewalPeriodRules.HistoryUnreadableCode.Should().Be("ip_renewal.history_unreadable");

        IpRenewalSamples.Decide(p, Me, renumbered, []).Should().Be(refused);
        IpRenewalSamples.Decide(p, Me, null, [renumbered with { Id = IpRenewalRowId.RowIdOf(Right, null, 3) }]).Should().Be(refused, "no row at the id");
        IpRenewalSamples.Decide(p, Me, IpRenewalSamples.RowFor(p), [renumbered with { Id = IpRenewalRowId.RowIdOf(Right, null, 3) }])
            .Should().Be(refused, "an intact row at the id, and another one unreadable");
        IpRenewalSamples.Decide(p, Me, IpRenewalSamples.RowFor(p) with { CreatedBy = Person }, [renumbered with { Id = IpRenewalRowId.RowIdOf(Right, null, 3) }])
            .Should().Be(refused, "the history comes before the foreign row");
        IpRenewalSamples.Decide(IpRenewalSamples.Period(4, kind: "PRIORITY"), Me, renumbered, []).Code
            .Should().Be(IpRenewalPeriodRules.PayloadInvalidCode, "the shape comes first");
    }

    [Fact]
    public void ARecordedRowAtTheId_IsAlreadyWrittenWithTheSameValues_AndRefusedWithOthers()
    {
        var p = IpRenewalSamples.Period(4);
        var recorded = IpRenewalSamples.RowFor(p) with { Outcome = IpFactCodes.OutcomePaid };

        IpRenewalSamples.Decide(p, Me, recorded, []).Kind.Should().Be(IpRenewalDecisionKind.AlreadyWritten);
        IpRenewalSamples.Decide(IpRenewalSamples.Period(4, due: new LocalDate(2026, 8, 1)), Me, recorded, [])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Refuse, IpRenewalPeriodRules.PeriodRecordedCode));
        IpRenewalSamples.Decide(IpRenewalSamples.Period(4, due: new LocalDate(2026, 8, 1)), Me, recorded with { Outcome = 100000004 }, [])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Refuse, IpRenewalPeriodRules.PeriodNotOpenCode), "a cancelled period is not open");
    }

    /// <summary>A period that ended as not paid is recorded as an abandoned one is: the same values again change nothing, others are refused, no zone is
    /// written to it, and no period is written after it.</summary>
    [Theory]
    [InlineData(IpFactCodes.OutcomeAbandoned)]
    [InlineData(IpFactCodes.OutcomeNotPaid)]
    public void AnAbandonedOrNotPaidPeriod_IsRecorded_AndNoPeriodFollowsIt(long outcome)
    {
        var p = IpRenewalSamples.Period(4);
        var ended = IpRenewalSamples.RowFor(p) with { Outcome = outcome };

        IpRenewalSamples.Decide(p, Me, ended, []).Should().Be(
            new IpRenewalDecision(IpRenewalDecisionKind.AlreadyWritten, IpRenewalPeriodRules.AlreadyWrittenCode), "not a closed period that was planned again");
        // An abandoned period can be opened again and takes the values then; one that was not paid is never opened again.
        IpRenewalSamples.Decide(IpRenewalSamples.Period(4, due: new LocalDate(2026, 8, 1)), Me, ended, []).Should().Be(
            new IpRenewalDecision(IpRenewalDecisionKind.Refuse, IpRenewalPeriodRules.PeriodRecordedCode) { UpdatedOnceOpen = outcome == IpFactCodes.OutcomeAbandoned });
        IpRenewalSamples.Decide(IpRenewalSamples.Period(4, zone: "Europe/London"), Me, ended with { OfficeZoneId = null }, []).Kind
            .Should().Be(IpRenewalDecisionKind.AlreadyWritten, "no zone is written to it");

        IpRenewalSamples.Decide(IpRenewalSamples.Period(3), Me, null, [ended]).Code.Should().Be(IpRenewalPeriodRules.PeriodRecordedCode);
        foreach (var later in new[] { 5, 9 })
            IpRenewalSamples.Decide(IpRenewalSamples.Period(later), Me, null, [ended])
                .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Refuse, IpRenewalPeriodRules.AfterAbandonCode), $"period {later}");

        var history = IpRenewalSamples.Judge([ended], p.RightId, Me).Should().BeOfType<IpRenewalJudgedHistory<IpRenewalRow>.Readable>().Subject;
        IpRenewalHistory.LastRecordedPeriod(history, null).Should().Be(4);
    }

    // =====================================================================================
    // Task 064h: provider scope Off
    // =====================================================================================

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(IpFactCodes.RenewalScopeEngineManaged, null, null)]
    [InlineData(IpFactCodes.RenewalScopeMonitorOnly, null, null)]
    [InlineData(IpFactCodes.RenewalScopeOff, null, "ip_renewal.scope_off")]
    [InlineData(null, IpFactCodes.RenewalScopeOff, "ip_renewal.scope_off")]
    [InlineData(IpFactCodes.RenewalScopeEngineManaged, IpFactCodes.RenewalScopeOff, null)] // the right wins over the family
    [InlineData(IpFactCodes.RenewalScopeMonitorOnly, IpFactCodes.RenewalScopeOff, null)]
    [InlineData(IpFactCodes.RenewalScopeOff, IpFactCodes.RenewalScopeEngineManaged, "ip_renewal.scope_off")]
    [InlineData(123456789L, null, "ip_renewal.scope_unknown")]
    [InlineData(123456789L, IpFactCodes.RenewalScopeEngineManaged, "ip_renewal.scope_unknown")] // it never falls through
    [InlineData(null, 123456789L, "ip_renewal.scope_unknown")]
    [InlineData(IpFactCodes.RenewalScopeEngineManaged, 123456789L, null)]
    [InlineData(IpFactCodes.RenewalScopeUnknown, null, "ip_renewal.scope_unknown")]
    public void TheScope_IsResolvedRightThenFamily_AndOffAndUnknownRefuse_EachWithItsOwnCode(long? right, long? family, string? code)
    {
        IpRenewalPeriodRules.ScopeProblem(right, family).Should().Be(code);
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

        IpRenewalSamples.Decide(withZone, Me, IpRenewalSamples.RowFor(withZone), []).Kind
            .Should().Be(IpRenewalDecisionKind.AlreadyWritten, "the zone is the engine's");
        IpRenewalSamples.Decide(withZone, Me, predates, [])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Update, IpRenewalPeriodRules.UpdatedCode, Restored: false, ZoneOnly: true),
                "a row with no zone is filled in, and nothing else is written");
        IpRenewalSamples.Decide(withZone, Me, predates with { OfficeZoneId = "Europe/London" }, []).Kind
            .Should().Be(IpRenewalDecisionKind.Update, "an undecided row takes the engine's zone");
        IpRenewalSamples.Decide(IpRenewalSamples.Period(4), Me, predates with { OfficeZoneId = "Europe/London" }, []).Kind
            .Should().Be(IpRenewalDecisionKind.AlreadyWritten, "the engine sends no zone: the stored one stays");
        IpRenewalSamples.Decide(IpRenewalSamples.Period(4), Me, IpRenewalSamples.RowFor(IpRenewalSamples.Period(4)) with { OfficeZoneId = "" }, []).Kind
            .Should().Be(IpRenewalDecisionKind.AlreadyWritten, "an empty stored zone is no zone");
    }

    [Fact]
    public void AClosedRow_IsNeverRewrittenForAZone()
    {
        var withZone = IpRenewalSamples.Period(4, zone: "America/New_York");
        var recorded = IpRenewalSamples.RowFor(withZone) with { OfficeZoneId = null, Outcome = IpFactCodes.OutcomePaid };

        IpRenewalSamples.Decide(withZone, Me, recorded, []).Kind
            .Should().Be(IpRenewalDecisionKind.AlreadyWritten, "history is not rewritten; the zone alone is no reason to refuse it either");
    }

    [Fact]
    public void AnAbandonedRow_IsNeverRewrittenForAZone_SoOneWithNoZoneStaysWithNone()
    {
        // uac-r2 K2: Abandoned is a recorded outcome, so the row is history. W5 judges the lapse date on it; with no zone it never closes there.
        var withZone = IpRenewalSamples.Period(4, zone: "America/New_York");
        var abandoned = IpRenewalSamples.RowFor(withZone) with { OfficeZoneId = null, Outcome = IpFactCodes.OutcomeAbandoned };

        IpRenewalSamples.Decide(withZone, Me, abandoned, []).Kind
            .Should().Be(IpRenewalDecisionKind.AlreadyWritten, "an Abandoned row is not rewritten for a zone");
        IpRenewalSamples.Decide(withZone, Me, abandoned with { OfficeZoneId = "Europe/London" }, []).Kind
            .Should().Be(IpRenewalDecisionKind.AlreadyWritten, "nor changed to another one");
    }

    // =====================================================================================
    // The right's other rows
    // =====================================================================================

    [Fact]
    public void ADifferentPeriod_WhileOneIsOpen_IsRefused()
    {
        var open3 = IpRenewalSamples.RowFor(IpRenewalSamples.Period(3));

        IpRenewalSamples.Decide(IpRenewalSamples.Period(4), Me, null, [open3])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Refuse, IpRenewalPeriodRules.PeriodNotOpenCode));
        IpRenewalSamples.Decide(IpRenewalSamples.Period(4), Me, null, [open3 with { Outcome = IpFactCodes.OutcomeOnHold }])
            .Code.Should().Be(IpRenewalPeriodRules.PeriodNotOpenCode, "on hold is open");
    }

    [Fact]
    public void APeriodAtOrBelowTheLastRecorded_IsRefused_CountingThroughThePeriodsCovered()
    {
        // Period 3 recorded as a block of three (3 to 5): the last recorded period is 5.
        var block = IpRenewalSamples.RowFor(IpRenewalSamples.Period(3, through: 5)) with { Outcome = IpFactCodes.OutcomePaid };

        IpRenewalSamples.Decide(IpRenewalSamples.Period(5), Me, null, [block]).Code.Should().Be(IpRenewalPeriodRules.PeriodRecordedCode);
        IpRenewalSamples.Decide(IpRenewalSamples.Period(2), Me, null, [block]).Code.Should().Be(IpRenewalPeriodRules.PeriodRecordedCode);
        IpRenewalSamples.Decide(IpRenewalSamples.Period(6), Me, null, [block]).Kind.Should().Be(IpRenewalDecisionKind.Create);
    }

    [Fact]
    public void APeriodAfterAnAbandonedPeriod_IsRefusedAfterAbandon_AndAPaidPeriodDoesNotBlock()
    {
        // Task 064a (owner 2026-12-19): ABANDON and DO_NOT_RENEW both leave outcome Abandoned; nothing is written after it.
        var abandoned = IpRenewalSamples.RowFor(IpRenewalSamples.Period(4)) with { Outcome = IpFactCodes.OutcomeAbandoned };
        var paid = IpRenewalSamples.RowFor(IpRenewalSamples.Period(4)) with { Outcome = IpFactCodes.OutcomePaid };

        IpRenewalSamples.Decide(IpRenewalSamples.Period(5), Me, null, [abandoned])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Refuse, IpRenewalPeriodRules.AfterAbandonCode));
        IpRenewalSamples.Decide(IpRenewalSamples.Period(9), Me, null, [abandoned]).Code.Should().Be(IpRenewalPeriodRules.AfterAbandonCode);
        IpRenewalSamples.Decide(IpRenewalSamples.Period(5), Me, null, [paid]).Kind.Should().Be(IpRenewalDecisionKind.Create);

        // A row a person created is no evidence either way.
        IpRenewalSamples.Decide(IpRenewalSamples.Period(5), Me, null, [abandoned with { CreatedBy = Person }])
            .Kind.Should().Be(IpRenewalDecisionKind.Create);
    }

    [Fact]
    public void RowsAPersonCreated_AreIgnoredByTheInvariant()
    {
        var foreignOpen = new IpRenewalRow { Id = Guid.NewGuid(), CreatedBy = Person, ModifiedBy = Person, RightId = Right, PeriodNumber = 2 };
        var foreignPaid = foreignOpen with { Id = Guid.NewGuid(), PeriodNumber = 9, Outcome = IpFactCodes.OutcomePaid };

        IpRenewalSamples.Decide(IpRenewalSamples.Period(4), Me, null, [foreignOpen, foreignPaid]).Kind.Should().Be(IpRenewalDecisionKind.Create);
    }

    [Fact]
    public void AnApplicationRowAtAnIdThatIsNotComputed_RefusesEveryPeriod_WhateverItsOutcome()
    {
        var elsewhere = new IpRenewalRow { Id = Guid.NewGuid(), CreatedBy = Me, ModifiedBy = Me, RightId = Right, PeriodNumber = 7, Outcome = IpFactCodes.OutcomePaid };

        foreach (var row in new[] { elsewhere, elsewhere with { Outcome = null }, elsewhere with { Id = IpRenewalRowId.RowIdOf(Guid.NewGuid(), null, 7) } })
        {
            foreach (var period in new[] { 6, 7, 8 })
                IpRenewalSamples.Decide(IpRenewalSamples.Period(period), Me, null, [row]).Code.Should().Be(IpRenewalPeriodRules.HistoryUnreadableCode);
        }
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
        IpRenewalSamples.Decide(IpRenewalSamples.Period(4, ruleKey: new string('K', 101)), Me, null, [])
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

        IpRenewalSamples.Decide(p, Me, dead, []).Should().Be(
            new IpRenewalDecision(IpRenewalDecisionKind.AlreadyWritten, IpRenewalPeriodRules.AlreadyWrittenCode, ClosedReplanned: true));
        IpRenewalSamples.Decide(p, Me, dead with { Outcome = IpFactCodes.OutcomePaid }, []).ClosedReplanned
            .Should().BeFalse("a recorded period's re-send is an ordinary re-send");
        IpRenewalSamples.Judge([dead], p.RightId, Me).Should().BeOfType<IpRenewalJudgedHistory<IpRenewalRow>.Readable>().Which
            .Invoking(h => IpRenewalHistory.LastRecordedPeriod(h, null)).Invoke().Should().BeNull("not counted as recorded");
    }

    /// <summary>Period 5 lapsed and its row is still open. The next period can be written once the right was reinstated; no new row is made for a period
    /// that lapsed, and a row above it still stands in the way.</summary>
    [Theory]
    [InlineData(6, 5, null, IpRenewalPeriodRules.PeriodNotOpenCode)]
    [InlineData(6, 5, 5, IpRenewalPeriodRules.WrittenCode)]
    [InlineData(6, 5, 4, IpRenewalPeriodRules.PeriodNotOpenCode)]
    [InlineData(5, 3, 5, IpRenewalPeriodRules.PeriodNotOpenCode)]
    [InlineData(4, 3, 5, IpRenewalPeriodRules.PeriodNotOpenCode)]
    [InlineData(7, 6, 5, IpRenewalPeriodRules.PeriodNotOpenCode)]
    public void AfterAReinstatement_TheOpenRowOfTheLapsedPeriod_DoesNotStandInTheWayOfTheNext(int period, int openRow, int? lapsedPeriod, string code) =>
        IpRenewalSamples.Decide(IpRenewalSamples.Period(period), Me, null, [IpRenewalSamples.RowFor(IpRenewalSamples.Period(openRow))], lapsedPeriod)
            .Code.Should().Be(code);

    /// <summary>An abandoned period that a reinstatement left behind (its last covered period is at or below the skip limit) does not refuse a later
    /// one; above the limit, and without a reinstatement, it does. Abandoned by either signal.</summary>
    [Theory]
    [InlineData(true, 5, IpRenewalPeriodRules.WrittenCode)]
    [InlineData(false, 5, IpRenewalPeriodRules.WrittenCode)]
    [InlineData(true, 4, IpRenewalPeriodRules.AfterAbandonCode)]
    [InlineData(false, 4, IpRenewalPeriodRules.AfterAbandonCode)]
    [InlineData(true, null, IpRenewalPeriodRules.AfterAbandonCode)]
    [InlineData(false, null, IpRenewalPeriodRules.AfterAbandonCode)]
    public void AfterAReinstatement_AnAbandonedSkippedPeriod_DoesNotRefuseALaterOne(bool byOutcome, int? lapsedPeriod, string code)
    {
        var row = IpRenewalSamples.RowFor(IpRenewalSamples.Period(5));
        row = byOutcome ? row with { Outcome = IpFactCodes.OutcomeAbandoned } : row with { Decision = IpRenewalDecisionRules.DecisionAbandon };

        IpRenewalSamples.Decide(IpRenewalSamples.Period(6), Me, null, [row], lapsedPeriod).Code.Should().Be(code);
    }

    /// <summary>After a reinstatement a right whose period ended as not paid goes on as one whose period was abandoned.</summary>
    [Theory]
    [InlineData(IpFactCodes.OutcomeAbandoned, 5, IpRenewalPeriodRules.WrittenCode)]
    [InlineData(IpFactCodes.OutcomeNotPaid, 5, IpRenewalPeriodRules.WrittenCode)]
    [InlineData(IpFactCodes.OutcomeAbandoned, 4, IpRenewalPeriodRules.AfterAbandonCode)]
    [InlineData(IpFactCodes.OutcomeNotPaid, 4, IpRenewalPeriodRules.AfterAbandonCode)]
    public void AfterAReinstatement_TheNextPeriodIsWritten_AlsoAfterANotPaidOne(long outcome, int lapsedPeriod, string code)
    {
        var row = IpRenewalSamples.RowFor(IpRenewalSamples.Period(5)) with { Outcome = outcome };

        IpRenewalSamples.Decide(IpRenewalSamples.Period(6), Me, null, [row], lapsedPeriod).Code.Should().Be(code);
        IpRenewalSamples.Decide(IpRenewalSamples.Period(5), Me, row, [], lapsedPeriod).Code.Should().Be(IpRenewalPeriodRules.AlreadyWrittenCode, "the period itself is never written again");
    }

    /// <summary>A block is left behind by its LAST covered period, and one abandoned period above the limit still refuses.</summary>
    [Fact]
    public void AfterAReinstatement_AnAbandonedRowThatEndsAboveTheLimit_StillRefuses()
    {
        var block = IpRenewalSamples.RowFor(IpRenewalSamples.Period(4, through: 6)) with { Outcome = IpFactCodes.OutcomeAbandoned };
        IpRenewalSamples.Decide(IpRenewalSamples.Period(7), Me, null, [block], 5).Code.Should().Be(IpRenewalPeriodRules.AfterAbandonCode);
        IpRenewalSamples.Decide(IpRenewalSamples.Period(7), Me, null, [block], 6).Code.Should().Be(IpRenewalPeriodRules.WrittenCode);

        var skipped = IpRenewalSamples.RowFor(IpRenewalSamples.Period(4)) with { Outcome = IpFactCodes.OutcomeAbandoned };
        var above = IpRenewalSamples.RowFor(IpRenewalSamples.Period(6)) with { Outcome = IpFactCodes.OutcomeAbandoned };
        IpRenewalSamples.Decide(IpRenewalSamples.Period(7), Me, null, [skipped, above], 5).Code.Should().Be(IpRenewalPeriodRules.AfterAbandonCode);
    }

    /// <summary>A skipped row with an open outcome is treated like a row that is not open: a re-send with the same values writes nothing, other
    /// values are refused; a row above the limit is updated.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(100000005L)] // On hold.
    public void AfterAReinstatement_ASkippedOpenRowAtTheId_IsNeverUpdated(long? outcome)
    {
        var p = IpRenewalSamples.Period(5);
        var row = IpRenewalSamples.RowFor(p) with { Outcome = outcome };
        var changed = IpRenewalSamples.Period(5, due: new LocalDate(2026, 7, 1));

        IpRenewalSamples.Decide(p, Me, row, [], 5).Should().Be(new IpRenewalDecision(
            IpRenewalDecisionKind.AlreadyWritten, IpRenewalPeriodRules.AlreadyWrittenCode, ClosedReplanned: true, SkippedOpen: true));
        IpRenewalSamples.Decide(IpRenewalSamples.Period(5, zone: "Europe/London"), Me, row, [], 5).Kind
            .Should().Be(IpRenewalDecisionKind.AlreadyWritten, "no office zone is written to it");
        IpRenewalSamples.Decide(changed, Me, row, [], 5).Should().Be(
            new IpRenewalDecision(IpRenewalDecisionKind.Refuse, IpRenewalPeriodRules.PeriodNotOpenCode));

        IpRenewalSamples.Decide(changed, Me, row, [], 4).Kind.Should().Be(IpRenewalDecisionKind.Update);
        IpRenewalSamples.Decide(p, Me, row, [], 4).Should().Be(
            new IpRenewalDecision(IpRenewalDecisionKind.AlreadyWritten, IpRenewalPeriodRules.AlreadyWrittenCode));
    }

    [Fact]
    public void ARowIsSkipped_ByItsLastCoveredPeriod_AndNeverWhenItNamesADesignItem()
    {
        var p = IpRenewalSamples.Period(4, through: 6);
        var block = IpRenewalSamples.RowFor(p);

        IpRenewalHistory.IsSkipped(block, 6).Should().BeTrue();
        IpRenewalHistory.IsSkipped(block, 5).Should().BeFalse("it ends above the limit");
        IpRenewalHistory.IsSkipped(block, null).Should().BeFalse("without a reinstatement nothing is skipped");
        IpRenewalHistory.IsSkipped(block with { DesignItemId = Guid.NewGuid() }, 6).Should().BeFalse("a design item's row");

        var later = new DateOnly(2031, 1, 1);
        IpRenewalPeriodRules.RightDateToRestore(p, block, later, 6).Should().BeFalse("a skipped row is not the current period");
        IpRenewalPeriodRules.RightDateToRestore(p, block, later, 5).Should().BeTrue();
    }

    [Fact]
    public void TheRestoreWarning_FiresWhenOnlyModifiedOnBehalfOfIsSet()
    {
        // U1: the application last modified the row, but on someone's behalf: that is a person's edit too.
        var p = IpRenewalSamples.Period(4);
        var row = IpRenewalSamples.RowFor(p) with { ModifiedBy = Me, ModifiedOnBehalfBy = Person, DueDate = new DateOnly(2030, 1, 1) };

        IpRenewalSamples.Decide(p, Me, row, []).Should().Be(
            new IpRenewalDecision(IpRenewalDecisionKind.Update, IpRenewalPeriodRules.UpdatedCode, Restored: true));
    }

    [Fact]
    public void TheRightsDate_IsReassertedOnlyForTheOpenRow_WhenItDiffers_AndNeverForAPeriodPaidByAnotherChannel()
    {
        var p = IpRenewalSamples.Period(4);
        var open = IpRenewalSamples.RowFor(p);

        IpRenewalPeriodRules.RightDateToRestore(p, open, new DateOnly(2031, 1, 1), null).Should().BeTrue();
        IpRenewalPeriodRules.RightDateToRestore(p, open, null, null).Should().BeTrue();
        IpRenewalPeriodRules.RightDateToRestore(p, open, p.NextRenewalDate, null).Should().BeFalse("nothing differs");
        IpRenewalPeriodRules.RightDateToRestore(p, open with { Outcome = IpFactCodes.OutcomePaid }, new DateOnly(2031, 1, 1), null)
            .Should().BeFalse("a recorded period's re-send never moves the right back to its older date");
        IpRenewalPeriodRules.RightDateToRestore(p, null, new DateOnly(2031, 1, 1), null).Should().BeFalse();
        IpRenewalPeriodRules.RightDateToRestore(IpRenewalSamples.Period(4, paidOtherChannel: true), open, new DateOnly(2031, 1, 1), null)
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

    /// <summary>An application user that is not the BFF's.</summary>
    internal static readonly Guid OtherApplication = Guid.Parse("06300000-0000-4000-8000-0000000000e2");

    /// <summary>A user whose row cannot be read.</summary>
    internal static readonly Guid UnknownUser = Guid.Parse("06300000-0000-4000-8000-0000000000e3");

    /// <summary>A user that does not exist: its read completes and finds none.</summary>
    internal static readonly Guid MissingUser = Guid.Parse("06300000-0000-4000-8000-0000000000e9");

    /// <summary>The <c>systemuser</c> row of <paramref name="id"/>: every user but <see cref="OtherApplication"/> is a person;
    /// <see cref="UnknownUser"/>'s read fails, and <see cref="MissingUser"/>'s is Dataverse's not-found.</summary>
    internal static Microsoft.Xrm.Sdk.Entity UserRow(Guid id)
    {
        if (id == UnknownUser)
            throw new TimeoutException();
        if (id == MissingUser)
            throw Sprk.Bff.Api.Tests.Shared.Ip.InMemoryEntityWorld.NotFound("systemuser", id);
        var row = new Microsoft.Xrm.Sdk.Entity("systemuser", id);
        if (id == OtherApplication)
            row["applicationid"] = Guid.Parse("06300000-0000-4000-8000-0000000000e4");
        return row;
    }

    /// <summary>The history of <paramref name="right"/> as W3 judges it: every other creator but <see cref="OtherApplication"/> is a person,
    /// and <see cref="MissingUser"/> is not found.</summary>
    internal static IpRenewalJudgedHistory<T> Judge<T>(IReadOnlyList<T> rows, Guid right, Guid me, int? lapsedPeriod = null)
        where T : IIpRenewalHistoryRow =>
        IpRenewalHistory.Judge(rows, right, me, rows.SelectMany(r => new[] { r.CreatedBy, r.CreatedOnBehalfBy }).OfType<Guid>().Distinct()
            .ToDictionary(u => u, u => u == OtherApplication ? IpRenewalCreatorKind.Application
                : u == MissingUser ? IpRenewalCreatorKind.NotKnown : IpRenewalCreatorKind.Person), lapsedPeriod);

    /// <summary>W3's decision over stored rows: the row at the period's id (if any) and the right's others, judged together.</summary>
    internal static IpRenewalDecision Decide(
        IpRenewalPeriod period, Guid me, IpRenewalRow? atId, IReadOnlyList<IpRenewalRow> others, int? lapsedPeriod = null) =>
        IpRenewalPeriodRules.Decide(period, me, atId, Judge(others.Where(r => r.Id != atId?.Id).Concat(atId is null ? [] : [atId]).ToList(), period.RightId, me, lapsedPeriod));

    /// <summary>A period as the engine raises it: by default year 4 of an annuity, basis grant date 2022-06-01, due 2026-06-01.</summary>
    internal static IpRenewalPeriod Period(
        int period, int? through = null, string? kind = "GRANT", LocalDate? due = null, string? designItem = null, bool? paidOtherChannel = null,
        Guid? right = null, string ruleKey = "EP-PAT-ANNUITY", string? zone = null, LocalDate? grace = null)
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
            GraceEnd = grace ?? new LocalDate(2026, 12, 1),
            InstructionDeadline = new LocalDate(2026, 4, 1),
            NextRenewalDate = dueDate,
            PaidOtherChannel = paidOtherChannel,
        };
        return IpRenewalPeriod.FromIntent(intent, right ?? Right, "2026.12.1", Run, zone);
    }

    /// <summary>The row W3 writes for <paramref name="p"/>, as stored (open; created and last modified by the application).</summary>
    internal static IpRenewalRow RowFor(IpRenewalPeriod p) => new()
    {
        Id = IpRenewalRowId.RowIdOf(p.RightId, p.DesignItemId, p.PeriodNumber),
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
