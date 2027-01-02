using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064a, the standing path's pure rules (uac-r2 ruling on the 064a stop point, conditions 1, 3 and 4):
/// what the right's stored data decides (<see cref="IpRenewalDecisionRules.StandingDecisionOf"/>), the verdict on the row
/// (<see cref="IpRenewalDecisionRules.DecideStanding"/>), the D-21a change rules (task 064g: any direction until Paid or Lapsed), and the standing record's check
/// (<see cref="IpRenewalDecisionRules.StandingRecordProblem"/>).
/// </summary>
public sealed class IpRenewalStandingRulesTests
{
    private const long PayAuto = 659490000;
    private const long Ask = 659490001;
    private const long DoNotRenew = 659490002;
    private const long PaidOther = 659490003;
    private static readonly Guid Renewal = Guid.Parse("06400000-0000-4000-8000-000000000051");
    private static readonly Guid Right = Guid.Parse("06400000-0000-4000-8000-000000000052");
    private static readonly Guid Writer = Guid.Parse("06400000-0000-4000-8000-000000000053");
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTime PriorOn = new(2026, 12, 1, 9, 30, 5, DateTimeKind.Utc);

    private static IpRenewalStandingFacts Facts(
        long? right = null, int? rightFrom = null, long? rightScope = null, long? parent = null, int? parentFrom = null,
        long? family = null, int? familyFrom = null, long? familyScope = null) =>
        new(right, rightFrom, rightScope, parent, parentFrom, family, familyFrom, familyScope);

    private static IpRenewalDecisionRow Row(long? decision = null, long? actor = null, long? outcome = null) => new()
    {
        Id = Renewal,
        RightId = Right,
        Decision = decision,
        DecisionActor = actor,
        DecidedBy = actor == IpRenewalDecisionRules.ActorUser ? Writer : null, // the person a user row names (F1: a repeat is the same person)
        Outcome = outcome,
        RowVersion = "1",
    };

    // ── What the data decides ───────────────────────────────────────────────────────────────────────────────────────────

    private static readonly Dictionary<string, (IpRenewalStandingFacts Facts, string? Decision, string? Source, string Code)> DerivationCases = new()
    {
        ["right pay"] = (Facts(right: PayAuto), IpRenewalDecisionKey.PayAuto, "RIGHT", IpRenewalDecisionRules.WrittenCode),
        ["right do-not-renew"] = (Facts(right: DoNotRenew), IpRenewalDecisionKey.DoNotRenew, "RIGHT", IpRenewalDecisionRules.WrittenCode),
        ["right beats parent and family"] = (Facts(right: PayAuto, parent: DoNotRenew, family: DoNotRenew), IpRenewalDecisionKey.PayAuto, "RIGHT", IpRenewalDecisionRules.WrittenCode),
        ["parent beats family"] = (Facts(parent: DoNotRenew, family: PayAuto), IpRenewalDecisionKey.DoNotRenew, "PARENT", IpRenewalDecisionRules.WrittenCode),
        ["family"] = (Facts(family: PayAuto), IpRenewalDecisionKey.PayAuto, "FAMILY", IpRenewalDecisionRules.WrittenCode),
        ["the right's ASK stops the family's pay"] = (Facts(right: Ask, family: PayAuto), null, null, IpRenewalDecisionRules.NoStandingDecisionCode),
        ["paid by another channel (O2)"] = (Facts(right: PaidOther), null, null, IpRenewalDecisionRules.NoStandingDecisionCode),
        ["nothing anywhere"] = (Facts(), null, null, IpRenewalDecisionRules.NoStandingDecisionCode),
        ["an unknown instruction"] = (Facts(right: 1), null, null, IpRenewalDecisionRules.NoStandingDecisionCode),
        ["from the period on"] = (Facts(right: PayAuto, rightFrom: 4), IpRenewalDecisionKey.PayAuto, "RIGHT", IpRenewalDecisionRules.WrittenCode),
        ["below the from-period"] = (Facts(right: PayAuto, rightFrom: 5), null, null, IpRenewalDecisionRules.NoStandingDecisionCode),
        ["below the parent's from-period"] = (Facts(parent: DoNotRenew, parentFrom: 5), null, null, IpRenewalDecisionRules.NoStandingDecisionCode),
        ["monitor only (O5)"] = (Facts(right: PayAuto, rightScope: IpFactCodes.RenewalScopeMonitorOnly), null, null, IpRenewalDecisionRules.NoStandingDecisionCode),
        ["family monitor only"] = (Facts(right: PayAuto, familyScope: IpFactCodes.RenewalScopeMonitorOnly), null, null, IpRenewalDecisionRules.NoStandingDecisionCode),
        ["scope off"] = (Facts(right: PayAuto, rightScope: IpFactCodes.RenewalScopeOff), null, null, IpRenewalDecisionRules.ScopeOffCode),
        ["family scope off"] = (Facts(right: PayAuto, familyScope: IpFactCodes.RenewalScopeOff), null, null, IpRenewalDecisionRules.ScopeOffCode),
        ["an unknown scope"] = (Facts(right: PayAuto, rightScope: 7), null, null, IpRenewalDecisionRules.ScopeUnknownCode),
        ["an unknown family scope"] = (Facts(right: PayAuto, familyScope: 7), null, null, IpRenewalDecisionRules.ScopeUnknownCode),
        ["the right's scope beats the family's"] = (Facts(right: PayAuto, rightScope: IpFactCodes.RenewalScopeEngineManaged, familyScope: IpFactCodes.RenewalScopeOff), IpRenewalDecisionKey.PayAuto, "RIGHT", IpRenewalDecisionRules.WrittenCode),
    };

    public static TheoryData<string> Derivations => new(DerivationCases.Keys);

    [Theory]
    [MemberData(nameof(Derivations))]
    public void TheStoredData_DecidesOnlyPayAutoAndDoNotRenew(string why)
    {
        var (facts, decision, source, code) = DerivationCases[why];

        IpRenewalDecisionRules.StandingDecisionOf(facts, 4, null).Should().Be(
            new IpRenewalStandingDerivation(decision, source, code) { EndedBy = why == "below the parent's from-period" ? "PARENT" : null }, why);
    }

    // ── The verdict on the row ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void PayAuto_OnAnUndecidedOpenRow_WritesPay_ActorStanding_NoPerson_TheOutcomeUntouched()
    {
        var verdict = IpRenewalDecisionRules.DecideStanding(Row(), IpRenewalDecisionKey.PayAuto, Now);

        verdict.Kind.Should().Be(IpRenewalDecisionVerdictKind.Write);
        verdict.WillLapse.Should().BeFalse();
        verdict.Columns.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            [IpRenewalDecisionRules.DecisionColumn] = new OptionSetValue((int)IpRenewalDecisionRules.DecisionPay),
            [IpRenewalDecisionRules.DecisionActorColumn] = new OptionSetValue((int)IpRenewalDecisionRules.ActorStanding),
            [IpRenewalDecisionRules.DecidedByColumn] = null,
            [IpRenewalDecisionRules.DecidedOnColumn] = Now.UtcDateTime,
            [IpRenewalDecisionRules.DecisionReasonColumn] = null,
            [IpRenewalDecisionRules.PipelineColumn] = new OptionSetValue((int)IpRenewalDecisionRules.PipelineInstructedToPay),
        });
    }

    [Fact]
    public void DoNotRenew_AbandonsTheOutcome_AndAsksForTheWillLapseMove()
    {
        var verdict = IpRenewalDecisionRules.DecideStanding(Row(), IpRenewalDecisionKey.DoNotRenew, Now);

        verdict.WillLapse.Should().BeTrue();
        verdict.Columns[IpRenewalDecisionRules.OutcomeColumn].Should().Be(new OptionSetValue((int)IpFactCodes.OutcomeAbandoned));
        verdict.Columns[IpRenewalDecisionRules.PipelineColumn].Should().Be(new OptionSetValue((int)IpRenewalDecisionRules.PipelineAbandoned));
    }

    private static IpRenewalDecisionRow OwnPay(long? pipeline) =>
        Row(IpRenewalDecisionRules.DecisionPay, IpRenewalDecisionRules.ActorStanding) with { Pipeline = pipeline };

    private static readonly Dictionary<string, (IpRenewalDecisionRow Row, string Decision, IpRenewalDecisionVerdictKind Kind, string Code)> VerdictCases = new()
    {
        ["its own pay again"] = (Row(IpRenewalDecisionRules.DecisionPay, IpRenewalDecisionRules.ActorStanding), IpRenewalDecisionKey.PayAuto, IpRenewalDecisionVerdictKind.AlreadyWritten, IpRenewalDecisionRules.AlreadyWrittenCode),
        ["its own abandon again"] = (Row(IpRenewalDecisionRules.DecisionAbandon, IpRenewalDecisionRules.ActorStanding, IpFactCodes.OutcomeAbandoned), IpRenewalDecisionKey.DoNotRenew, IpRenewalDecisionVerdictKind.AlreadyWritten, IpRenewalDecisionRules.AlreadyWrittenCode),
        ["its own pay, now do-not-renew"] = (OwnPay(IpRenewalDecisionRules.PipelineInstructedToPay), IpRenewalDecisionKey.DoNotRenew, IpRenewalDecisionVerdictKind.Write, IpRenewalDecisionRules.WrittenCode),
        ["its own pay, paid and awaiting the receipt, now do-not-renew"] = (OwnPay(IpRenewalDecisionRules.PipelinePaidAwaitingReceipt), IpRenewalDecisionKey.DoNotRenew, IpRenewalDecisionVerdictKind.NothingToDecide, IpRenewalDecisionRules.StandingPayKeptCode),
        ["its own pay with a reminder sent, now do-not-renew"] = (OwnPay(IpRenewalDecisionRules.PipelineReminderSent), IpRenewalDecisionKey.DoNotRenew, IpRenewalDecisionVerdictKind.NothingToDecide, IpRenewalDecisionRules.StandingPayKeptCode),
        ["its own pay that names no step, now do-not-renew"] = (OwnPay(null), IpRenewalDecisionKey.DoNotRenew, IpRenewalDecisionVerdictKind.NothingToDecide, IpRenewalDecisionRules.StandingPayKeptCode),
        ["its own pay at a step that is not known, now do-not-renew"] = (OwnPay(987654321), IpRenewalDecisionKey.DoNotRenew, IpRenewalDecisionVerdictKind.NothingToDecide, IpRenewalDecisionRules.StandingPayKeptCode),
        ["its own pay, paid, now do-not-renew"] = (OwnPay(IpRenewalDecisionRules.PipelineReceiptReceived) with { Outcome = IpFactCodes.OutcomePaid }, IpRenewalDecisionKey.DoNotRenew, IpRenewalDecisionVerdictKind.Refuse, IpRenewalDecisionRules.DecisionClosedCode),
        ["its own pay under way, again"] = (OwnPay(IpRenewalDecisionRules.PipelinePaidAwaitingReceipt), IpRenewalDecisionKey.PayAuto, IpRenewalDecisionVerdictKind.AlreadyWritten, IpRenewalDecisionRules.AlreadyWrittenCode),
        ["a closed period"] = (Row(outcome: IpFactCodes.OutcomePaid), IpRenewalDecisionKey.PayAuto, IpRenewalDecisionVerdictKind.Refuse, IpRenewalDecisionRules.DecisionClosedCode),
        ["a user's hold stands"] = (Row(IpRenewalDecisionRules.DecisionHold, IpRenewalDecisionRules.ActorUser), IpRenewalDecisionKey.PayAuto, IpRenewalDecisionVerdictKind.NothingToDecide, IpRenewalDecisionRules.StandingSkipUserDecidedCode),
        ["a user's pay stands"] = (Row(IpRenewalDecisionRules.DecisionPay, IpRenewalDecisionRules.ActorUser), IpRenewalDecisionKey.DoNotRenew, IpRenewalDecisionVerdictKind.NothingToDecide, IpRenewalDecisionRules.StandingSkipUserDecidedCode),
        ["a user's abandon stands"] = (Row(IpRenewalDecisionRules.DecisionAbandon, IpRenewalDecisionRules.ActorUser, IpFactCodes.OutcomeAbandoned), IpRenewalDecisionKey.PayAuto, IpRenewalDecisionVerdictKind.NothingToDecide, IpRenewalDecisionRules.StandingSkipUserDecidedCode),
        ["never back from its abandon"] = (Row(IpRenewalDecisionRules.DecisionAbandon, IpRenewalDecisionRules.ActorStanding, IpFactCodes.OutcomeAbandoned), IpRenewalDecisionKey.PayAuto, IpRenewalDecisionVerdictKind.Refuse, IpRenewalDecisionRules.DecisionClosedCode),
        ["a lapsed pipeline"] = (Row() with { Pipeline = IpRenewalDecisionRules.PipelineLapsed }, IpRenewalDecisionKey.PayAuto, IpRenewalDecisionVerdictKind.Refuse, IpRenewalDecisionRules.DecisionClosedCode),
        ["a lapsed right"] = (Row() with { RightLapsed = true }, IpRenewalDecisionKey.DoNotRenew, IpRenewalDecisionVerdictKind.Refuse, IpRenewalDecisionRules.DecisionClosedCode),
    };

    public static TheoryData<string> Verdicts => new(VerdictCases.Keys);

    [Theory]
    [MemberData(nameof(Verdicts))]
    public void TheVerdict(string why)
    {
        var (row, decision, kind, code) = VerdictCases[why];
        var verdict = IpRenewalDecisionRules.DecideStanding(row, decision, Now);

        (verdict.Kind, verdict.Code).Should().Be((kind, code), why);
    }

    [Fact]
    public void OnlyAStandingDecision_IsAccepted()
    {
        var act = () => IpRenewalDecisionRules.DecideStanding(Row(), IpRenewalDecisionKey.Pay, Now);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    // ── Task 064g (D-21a): any direction until Paid or Lapsed; a move away from Abandon closes at the lapse date ────────────

    private static readonly DateOnly Today = new(2026, 12, 20);
    private static readonly DateTime NowUtc = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
    private const string NewYork = "America/New_York";

    public static TheoryData<long?, long?, string, string> Changes => new()
    {
        { IpRenewalDecisionRules.DecisionPay, null, IpRenewalDecisionKey.Hold, IpRenewalDecisionRules.WrittenCode },
        { IpRenewalDecisionRules.DecisionHold, IpFactCodes.OutcomeOnHold, IpRenewalDecisionKey.Pay, IpRenewalDecisionRules.WrittenCode },
        { IpRenewalDecisionRules.DecisionAbandon, IpFactCodes.OutcomeAbandoned, IpRenewalDecisionKey.Pay, IpRenewalDecisionRules.WrittenCode },
        { IpRenewalDecisionRules.DecisionAbandon, IpFactCodes.OutcomeAbandoned, IpRenewalDecisionKey.Hold, IpRenewalDecisionRules.WrittenCode },
        { IpRenewalDecisionRules.DecisionPay, null, IpRenewalDecisionKey.Pay, IpRenewalDecisionRules.AlreadyWrittenCode },
        { IpRenewalDecisionRules.DecisionAbandon, IpFactCodes.OutcomeAbandoned, IpRenewalDecisionKey.Abandon, IpRenewalDecisionRules.AlreadyWrittenCode },
        { IpRenewalDecisionRules.DecisionPay, IpFactCodes.OutcomePaid, IpRenewalDecisionKey.Hold, IpRenewalDecisionRules.DecisionClosedCode },
        { IpRenewalDecisionRules.DecisionAbandon, IpFactCodes.OutcomePaid, IpRenewalDecisionKey.Pay, IpRenewalDecisionRules.DecisionClosedCode },
        { null, IpFactCodes.OutcomePaidOtherChannel, IpRenewalDecisionKey.Pay, IpRenewalDecisionRules.DecisionClosedCode },
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public void AClosureDecision_ChangesInAnyDirection_UntilPaid(long? current, long? outcome, string next, string code)
    {
        var input = IpRenewalDecisionInput.ForClosure(Renewal, next, IpRenewalDecisionKey.EngineRecordIdOf(Renewal, current, null, next),
            next == IpRenewalDecisionKey.Abandon ? "reason" : null, Now);
        var row = Row(current, current is null ? null : IpRenewalDecisionRules.ActorUser, outcome) with
        {
            GraceEnd = Today,
            OfficeZoneId = NewYork,
            Pipeline = current == IpRenewalDecisionRules.DecisionPay ? IpRenewalDecisionRules.PipelineInstructedToPay : null,
        };

        IpRenewalDecisionRules.Decide(input, row, Writer, NowUtc).Code.Should().Be(code);
    }

    // uac-r2 (final ruling): in a New York office (UTC-5 in December), on the grace-end date, a reversal at 23:30 local is accepted (must not
    // fire: 04:30 UTC the next day, which a UTC reading would close) and one just after local midnight is refused (must fire).
    [Theory]
    [InlineData("2026-12-21T04:30:00Z", false)] // 23:30 EST on 2026-12-20
    [InlineData("2026-12-21T05:00:30Z", true)]  // 00:00:30 EST on 2026-12-21
    public void LeavingAbandon_ClosesAtTheOfficesLocalMidnight_AfterTheGraceEnd_ElseTheDueDate(string now, bool closed)
    {
        var at = DateTime.Parse(now, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal);
        var input = IpRenewalDecisionInput.ForClosure(Renewal, IpRenewalDecisionKey.Pay,
            IpRenewalDecisionKey.EngineRecordIdOf(Renewal, IpRenewalDecisionRules.DecisionAbandon, null, IpRenewalDecisionKey.Pay), null, Now);
        var abandoned = Row(IpRenewalDecisionRules.DecisionAbandon, IpRenewalDecisionRules.ActorUser, IpFactCodes.OutcomeAbandoned) with { OfficeZoneId = NewYork };
        var expected = closed ? IpRenewalDecisionRules.DecisionClosedCode : IpRenewalDecisionRules.WrittenCode;

        var byGrace = IpRenewalDecisionRules.Decide(input, abandoned with { GraceEnd = Today, DueDate = Today.AddDays(-30) }, Writer, at);
        byGrace.Code.Should().Be(expected, "the grace end decides");
        byGrace.LapseDateNoZone.Should().BeFalse("the zone is known");
        IpRenewalDecisionRules.Decide(input, abandoned with { DueDate = Today }, Writer, at).Code.Should().Be(expected, "no grace end: the due date");
        IpRenewalDecisionRules.Decide(input, abandoned, Writer, at).Code.Should().Be(IpRenewalDecisionRules.DecisionClosedCode, "neither date: fail closed");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Mars/Olympus_Mons")]
    [InlineData("Eastern Standard Time")] // a Windows id, not IANA
    public void LeavingAbandon_WithNoUsableZone_IsNeverClosedOnTheLapseDate_AndSaysSo(string? zone)
    {
        var input = IpRenewalDecisionInput.ForClosure(Renewal, IpRenewalDecisionKey.Hold,
            IpRenewalDecisionKey.EngineRecordIdOf(Renewal, IpRenewalDecisionRules.DecisionAbandon, null, IpRenewalDecisionKey.Hold), null, Now);
        var abandoned = Row(IpRenewalDecisionRules.DecisionAbandon, IpRenewalDecisionRules.ActorUser, IpFactCodes.OutcomeAbandoned);
        var row = abandoned with { GraceEnd = Today, OfficeZoneId = zone };

        var verdict = IpRenewalDecisionRules.Decide(input, row, Writer, NowUtc.AddYears(1));

        verdict.Code.Should().Be(IpRenewalDecisionRules.WrittenCode);
        verdict.LapseDateNoZone.Should().BeTrue("coded and counted by the writer");
        IpRenewalDecisionRules.Decide(input, row with { Outcome = IpFactCodes.OutcomePaid }, Writer, NowUtc.AddYears(1)).Code
            .Should().Be(IpRenewalDecisionRules.DecisionClosedCode, "Paid still closes");
    }

    // uac-r2 review 2 of 064g-1, F4: the record's decided-on need only exist and be strictly after the row's, to the stored second.
    [Theory]
    [InlineData(null, "2026-05-02T09:30:00Z", false)]
    [InlineData("2026-05-02T09:30:00Z", "2026-05-02T09:30:00Z", false)]
    [InlineData("2026-05-02T09:30:00Z", "2026-05-02T09:30:00.900Z", false)] // the row's sub-second part is not stored
    [InlineData("2026-05-02T09:29:59Z", "2026-05-02T09:30:00Z", false)]
    [InlineData("2026-05-02T09:30:01Z", "2026-05-02T09:30:00.900Z", true)]
    [InlineData("2026-05-02T10:31:00Z", "2026-05-02T09:30:00Z", true)]
    [InlineData("2026-05-02T09:30:00Z", null, true)]
    public void ARecordsDecidedOn_MayBecomeTheRows_OnlyWhenStrictlyAfterIt(string? recordOn, string? rowOn, bool after)
    {
        static DateTime? At(string? v) => v is null ? null
            : DateTime.Parse(v, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal);
        IpRenewalDecisionRules.IsAfterRow(At(recordOn), Row(null, null, null) with { DecidedOn = At(rowOn) }).Should().Be(after);
    }

    // uac-r2 review 1 of 064g-1, F1: the same decision by ANOTHER person is a change, not a repeat.
    [Fact]
    public void TheSameDecision_ByAnotherPerson_IsWritten_NotAlreadyWritten()
    {
        var input = IpRenewalDecisionInput.ForClosure(Renewal, IpRenewalDecisionKey.Pay,
            IpRenewalDecisionKey.EngineRecordIdOf(Renewal, IpRenewalDecisionRules.DecisionPay, null, IpRenewalDecisionKey.Pay), null, Now);
        var row = Row(IpRenewalDecisionRules.DecisionPay, IpRenewalDecisionRules.ActorUser);

        IpRenewalDecisionRules.Decide(input, row, Writer, NowUtc).Kind.Should().Be(IpRenewalDecisionVerdictKind.AlreadyWritten);
        var other = IpRenewalDecisionRules.Decide(input, row, Guid.NewGuid(), NowUtc);
        other.Code.Should().Be(IpRenewalDecisionRules.WrittenCode);
        other.Columns[IpRenewalDecisionRules.DecidedByColumn].Should().BeOfType<EntityReference>().Which.Id.Should().NotBe(Writer);
    }

    // uac-r2 review 1 of 064g-1, K1: a decided row whose actor was blanked natively fails closed; the standing path never re-decides it.
    [Theory]
    [InlineData(null)]
    [InlineData(IpRenewalDecisionRules.ActorUser)]
    public void AStandingInstruction_NeverReDecides_ADecidedRowNotSetByAStandingInstruction(long? actor)
    {
        foreach (var decision in new[] { IpRenewalDecisionRules.DecisionPay, IpRenewalDecisionRules.DecisionHold, IpRenewalDecisionRules.DecisionAbandon })
        {
            var verdict = IpRenewalDecisionRules.DecideStanding(Row(decision, actor), IpRenewalDecisionKey.DoNotRenew, Now);
            verdict.Code.Should().Be(IpRenewalDecisionRules.StandingSkipUserDecidedCode, $"decision {decision}, actor {actor}");
        }

        IpRenewalDecisionRules.DecideStanding(OwnPay(IpRenewalDecisionRules.PipelineInstructedToPay), IpRenewalDecisionKey.DoNotRenew, Now)
            .Code.Should().Be(IpRenewalDecisionRules.WrittenCode, "must not fire: a standing instruction's own decision may change");
        IpRenewalDecisionRules.DecideStanding(Row(IpRenewalDecisionRules.DecisionUndecided, null), IpRenewalDecisionKey.DoNotRenew, Now)
            .Code.Should().Be(IpRenewalDecisionRules.WrittenCode, "must not fire: undecided");
    }

    [Fact]
    public void TheClosureInstant_IsNextDecidedOnOfThePayloadsTimeAndTheRow()
    {
        var input = IpRenewalDecisionInput.ForClosure(Renewal, IpRenewalDecisionKey.Hold, Guid.NewGuid(), null, new DateTimeOffset(PriorOn));
        var row = Row(IpRenewalDecisionRules.DecisionPay, IpRenewalDecisionRules.ActorUser) with { DecidedOn = PriorOn };

        IpRenewalDecisionRules.ClosureInstant(input, row).Should().Be(PriorOn.AddSeconds(1));
    }

    [Fact]
    public void TheCodes_AreOnePerDecision_AStandingDoNotRenewIsNeverAUsersAbandon()
    {
        IpRenewalDecisionKey.StandingActionCodeOf(IpRenewalDecisionKey.DoNotRenew).Should().Be(DecisionActionCatalog.IpRenewalDoNotRenewCode);
        IpRenewalDecisionKey.StandingActionCodeOf(IpRenewalDecisionKey.PayAuto).Should().Be(DecisionActionCatalog.IpRenewalPayCode);
        IpRenewalDecisionKey.EngineActionCodeOf(IpRenewalDecisionKey.Abandon).Should().Be(DecisionActionCatalog.IpRenewalAbandonCode);
        IpRenewalDecisionKey.EngineActionCodeOf(IpRenewalDecisionKey.Pay).Should().Be(DecisionActionCatalog.IpRenewalPayCode);
        IpRenewalDecisionKey.EngineActionCodeOf(IpRenewalDecisionKey.Hold).Should().Be(DecisionActionCatalog.IpRenewalHoldCode);
        new[] { IpRenewalDecisionKey.StandingActionCodeOf(IpRenewalDecisionKey.PayAuto), IpRenewalDecisionKey.StandingActionCodeOf(IpRenewalDecisionKey.DoNotRenew),
                IpRenewalDecisionKey.EngineActionCodeOf(IpRenewalDecisionKey.Pay), IpRenewalDecisionKey.EngineActionCodeOf(IpRenewalDecisionKey.Abandon),
                IpRenewalDecisionKey.EngineActionCodeOf(IpRenewalDecisionKey.Hold) }
            .Where(c => !DecisionActionCatalog.TryGetIpRenewal(c, out _)).Should().BeEmpty("every code is a catalog entry, no literal");
    }

    public static TheoryData<string, string> EveryKindAndEveryCode()
    {
        var data = new TheoryData<string, string>();
        foreach (var kind in new[] { "standing PAY_AUTO", "standing DO_NOT_RENEW", "user PAY", "user ABANDON", "user HOLD", "withdrawal" })
        {
            foreach (var code in DecisionActionCatalog.IpRenewalActions.Select(a => a.Code))
                data.Add(kind, code);
        }

        return data;
    }

    /// <summary>What is said of the level at which the look-up ends is its kind only; a source this build does not know is one fixed word (task 064c-4).</summary>
    [Theory]
    [InlineData("RIGHT", "RIGHT")]
    [InlineData("PARENT", "PARENT")]
    [InlineData("FAMILY", "FAMILY")]
    [InlineData("parent", "OTHER")]
    [InlineData("GRANDPARENT 123", "OTHER")]
    [InlineData(null, "OTHER")]
    public void TheKindOfALevel_IsOneOfFourWords(string? source, string kind)
    {
        IpRenewalDecisionRules.LevelKindOf(new IpInstructionLevel(source!, 659490000, 3, null)).Should().Be(kind);
        IpRenewalDecisionKey.LevelKinds.Should().Contain(kind).And.HaveCount(4);
    }

    /// <summary>The level that ends the look-up is stated only when that is why nothing is decided: the scope and Monitor only are judged first.</summary>
    [Theory]
    [InlineData(0, null, null, null, "RIGHT")]
    [InlineData(null, 3, null, null, "PARENT")]
    [InlineData(null, null, 3, null, "FAMILY")]
    [InlineData(null, 3, null, IpFactCodes.RenewalScopeOff, null)]
    [InlineData(null, 3, null, IpFactCodes.RenewalScopeMonitorOnly, null)]
    [InlineData(null, 3, null, 1L, null)]
    [InlineData(null, 1, null, null, null)]
    public void TheDerivation_SaysWhichKindOfLevelEndedTheLookUp(int? right, int? parent, int? family, long? scope, string? endedBy)
    {
        const long Pay = 659490000;
        var facts = new IpRenewalStandingFacts(
            right is null ? null : Pay, right, scope, parent is null ? null : Pay, parent, family is null ? null : Pay, family, null);

        IpRenewalDecisionRules.StandingDecisionOf(facts, 4, new DateOnly(2026, 6, 1)).EndedBy.Should().Be(endedBy);
    }

    /// <summary>A decision needs the right's family: while it is not known there is none, whatever the three levels hold and the scope says, and no other reason is
    /// given.</summary>
    [Theory]
    [MemberData(nameof(Derivations))]
    public void WhileTheFamilyIsNotKnown_TheStoredDataDecidesNothing(string why)
    {
        var facts = DerivationCases[why].Facts with { FamilyUnread = true };

        foreach (var parentUnread in new[] { false, true })
        {
            IpRenewalDecisionRules.StandingDecisionOf(facts with { ParentUnread = parentUnread }, 4, null).Should().Be(
                new IpRenewalStandingDerivation(null, null, "ip_renewal.family_unknown"), why);
        }
    }

    /// <summary>uac-r2's check 1 on the catalog commit: W5 accepts each code only for its own decision and actor, every pair both ways.</summary>
    [Theory]
    [MemberData(nameof(EveryKindAndEveryCode))]
    public void W5AcceptsACode_OnlyForItsOwnDecisionAndActor(string kind, string code)
    {
        var own = kind switch
        {
            "standing PAY_AUTO" or "user PAY" => DecisionActionCatalog.IpRenewalPayCode,
            "standing DO_NOT_RENEW" => DecisionActionCatalog.IpRenewalDoNotRenewCode,
            "user ABANDON" => DecisionActionCatalog.IpRenewalAbandonCode,
            "withdrawal" => DecisionActionCatalog.IpRenewalStandingWithdrawnCode,
            _ => DecisionActionCatalog.IpRenewalHoldCode,
        };

        string? problem;
        if (kind == "withdrawal")
        {
            var id = IpRenewalDecisionKey.WithdrawalRecordIdOf(Renewal, IpRenewalDecisionRules.DecisionPay, PriorOn);
            problem = IpRenewalDecisionRules.WithdrawalRecordProblem(
                Renewal, IpRenewalDecisionRules.DecisionPay, PriorOn, new(id, true, Right, code, null), Right);
        }
        else if (kind.StartsWith("standing ", StringComparison.Ordinal))
        {
            var decision = kind["standing ".Length..];
            problem = IpRenewalDecisionRules.StandingRecordProblem(
                Renewal, IpRenewalDecisionRules.DecisionPay, PriorOn, decision, Record(decision, code: code), Right);
        }
        else
        {
            var decision = kind["user ".Length..];
            var row = new IpRenewalDecisionRow { Id = Renewal, RightId = Right, Decision = IpRenewalDecisionRules.DecisionHold, DecidedOn = PriorOn };
            var id = IpRenewalDecisionKey.EngineRecordIdOf(Renewal, IpRenewalDecisionRules.DecisionHold, PriorOn, decision);
            problem = IpRenewalDecisionRules.RecordProblem(
                IpRenewalDecisionInput.ForClosure(Renewal, decision, id, null, Now), row, new(id, true, Right, code, Guid.NewGuid()), Right);
        }

        if (code == own)
            problem.Should().BeNull($"{code} is the {kind} record's own code");
        else
            problem.Should().Be(IpRenewalDecisionRules.DecisionRecordInvalidCode, $"{code} is not the {kind} record's code");
    }

    [Fact]
    public void AnEngineAbandonRecord_CarryingTheStandingDoNotRenewCode_IsRefused()
    {
        var row = new IpRenewalDecisionRow { Id = Renewal, RightId = Right, Decision = IpRenewalDecisionRules.DecisionPay, DecidedOn = PriorOn };
        var id = IpRenewalDecisionKey.EngineRecordIdOf(Renewal, IpRenewalDecisionRules.DecisionPay, PriorOn, IpRenewalDecisionKey.Abandon);
        var input = IpRenewalDecisionInput.ForClosure(Renewal, IpRenewalDecisionKey.Abandon, id, null, Now);
        IpRenewalDecisionRecordFacts EngineRecord(string code) => new(id, true, Right, code, Guid.NewGuid());

        IpRenewalDecisionRules.RecordProblem(input, row, EngineRecord(DecisionActionCatalog.IpRenewalAbandonCode), Right).Should().BeNull();
        IpRenewalDecisionRules.RecordProblem(input, row, EngineRecord(DecisionActionCatalog.IpRenewalDoNotRenewCode), Right)
            .Should().Be(IpRenewalDecisionRules.DecisionRecordInvalidCode);
    }

    // ── Condition 1: the standing record's check ───────────────────────────────────────────────────────────────────────

    private static IpRenewalDecisionRecordFacts Record(
        string decision = IpRenewalDecisionKey.DoNotRenew, Guid? id = null, bool written = true, Guid? right = null,
        string? code = null, Guid? confirmer = null) =>
        new(id ?? IpRenewalDecisionKey.StandingRecordIdOf(Renewal, IpRenewalDecisionRules.DecisionPay, PriorOn, decision), written, right ?? Right,
            code ?? IpRenewalDecisionKey.StandingActionCodeOf(decision), confirmer);

    [Fact]
    public void TheStandingRecord_IsTrustedOnlyWhenEveryFactHolds()
    {
        IpRenewalDecisionRules.StandingRecordProblem(Renewal, IpRenewalDecisionRules.DecisionPay, PriorOn, IpRenewalDecisionKey.DoNotRenew, Record(), Right).Should().BeNull();

        var bad = new[]
        {
            null,
            Record(id: IpRenewalDecisionKey.StandingRecordIdOf(Renewal, IpRenewalDecisionRules.DecisionPay, PriorOn, IpRenewalDecisionKey.PayAuto)),
            Record(id: IpRenewalDecisionKey.EngineRecordIdOf(Renewal, IpRenewalDecisionRules.DecisionPay, PriorOn, IpRenewalDecisionKey.Abandon)),
            Record(id: IpRenewalDecisionKey.StandingRecordIdOf(Renewal, null, null, IpRenewalDecisionKey.DoNotRenew)), // another transition (F1)
            Record(id: IpRenewalDecisionKey.StandingRecordIdOf(Renewal, IpRenewalDecisionRules.DecisionPay, PriorOn.AddSeconds(1), IpRenewalDecisionKey.DoNotRenew)),
            Record(written: false),
            Record(right: Guid.NewGuid()),
            Record(code: "ip-close-abandoned"),
            Record(code: DecisionActionCatalog.IpRenewalAbandonCode), // a user's Abandon code on a standing DO_NOT_RENEW record
            Record(confirmer: Guid.NewGuid()),
        };
        bad.Should().OnlyContain(r =>
            IpRenewalDecisionRules.StandingRecordProblem(Renewal, IpRenewalDecisionRules.DecisionPay, PriorOn, IpRenewalDecisionKey.DoNotRenew, r, Right)
            == IpRenewalDecisionRules.DecisionRecordInvalidCode);
    }
}
