using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>
/// spaarke-ip-module-r1 task 064a (uac-r2 O-2, rules-engine R1): THE ONE keyed-id helper of a renewal decision's Decision Record. W5's
/// closure entry, rules task 410's engine decision route, W5's standing path and the will-lapse sweep (064f) all compute a renewal decision
/// record's id here, so a record is bound to its renewal row (and so to its period) and its decision through a primary key no person can
/// edit. No other file holds either format string (<c>IpRenewalDecisionKeyGuardTests</c>).
/// </summary>
/// <remarks>
/// <para><b>Two prefixes, one helper.</b> A user's decision, recorded by the engine's keyed entry (rules task 410), is
/// <c>rules-renewal-dr-sprk_iprenewal-{renewalId}-{PRIOR}-{STAMP}-{PAY|ABANDON|HOLD}</c>. A standing instruction's decision, recorded by IP
/// itself (the standing path), is <c>ip-renewal-dr-sprk_iprenewal-{renewalId}-{PRIOR}-{STAMP}-{PAY_AUTO|DO_NOT_RENEW}</c>. The prefixes keep
/// the two writers' ids apart (rules-engine R1 (b)2), and each prefix takes only its own decisions.</para>
/// <para><b>The transition</b> (uac-r2 review 2 of 064a, F1, option (a)). <c>{PRIOR}</c> is the row's decision BEFORE this one
/// (<c>NONE</c>, <c>HOLD</c>, <c>PAY</c>, <c>ABANDON</c>, or <c>OPT{value}</c> for a value W5 does not write) and <c>{STAMP}</c> its stored
/// decided-on, UTC to the second, <c>yyyyMMddTHHmmssZ</c> (<c>0</c> when the row has none). A resume reads the same unchanged row, so it
/// finds the same record; each real transition gets a new one, so a record written for an attempt that never reached the row is never
/// reused, with its out-of-date content, for a later decision.</para>
/// <para><b>A withdrawal</b> of an earlier standing decision, recorded by the standing path as well, is
/// <c>ip-renewal-withdraw-dr-sprk_iprenewal-{renewalId}-{PAY|ABANDON}-{STAMP}</c>: the decision it withdraws is the whole transition, so one decision
/// has one withdrawal.</para>
/// <para><b>A person's close of a period</b> (slice S1) has three keys of its own, each with its prefix: the close
/// (<c>ip-renewal-close-dr-sprk_iprenewal-</c>), the statement that a close was a mistake (<c>ip-renewal-mistake-dr-sprk_iprenewal-</c>) and the true
/// outcome recorded after it (<c>ip-renewal-true-outcome-dr-sprk_decisionrecord-</c>). A close and a true outcome name the person and the hash of the
/// reason, so one person's record that never reached the row does not stand in the way of another person's. The statement names neither: a second
/// person's statement on the same row meets the first. The close and the statement also name when the row was created: a row created again has the same id, and
/// a close of it or a statement about it is another record. The true outcome has that from the statement, whose id it names. No key holds the decided-on that
/// the record states for the row: a repeat finds its record and keeps the first value. The close of a period with a payment under way names the payment's step
/// at the end.</para>
/// <para><b>A person's change of the decision</b> on a period without closing a Task is
/// <c>ip-renewal-decision-dr-sprk_iprenewal-{renewalId}-{CREATED}-{VERSION}-{PRIOR}-{STAMP}-{PAY|HOLD|ABANDON}-{personId}-{REASON}</c>: when the row was created, its
/// version before the change, the transition, the new decision, the person and the hash of the reason (<c>0</c> without one). Only the same request meets the
/// same record.</para>
/// <para><b>The record id.</b> The key text hashes to a <see cref="Guid"/> (its SHA-256's first 16 bytes, as <see cref="IpCloseDecisionKey"/>),
/// and the record's primary id is <see cref="DecisionRecordWriter.DecisionRecordIdOf"/> of it, the derivation every keyed entry uses.</para>
/// <para><b>The action code.</b> A user decision's record carries <see cref="EngineActionCodeOf"/> of its decision. OPEN POINT for rules task
/// 410 (task-064a-notes.md): these codes are IP's proposal; 410's keyed entry writes them, or changes them here under uac-r2 review.</para>
/// </remarks>
internal static class IpRenewalDecisionKey
{
    /// <summary>A user's decision to pay the period.</summary>
    internal const string Pay = "PAY";

    /// <summary>A user's decision to abandon the period (changeable until Paid or Lapsed, and away from it only before the lapse date; D-21a).</summary>
    internal const string Abandon = "ABANDON";

    /// <summary>A user's decision to hold the period (the instruction Task stays open).</summary>
    internal const string Hold = "HOLD";

    /// <summary>A standing instruction to pay automatically (owner O1: the decision only; never the payment).</summary>
    internal const string PayAuto = "PAY_AUTO";

    /// <summary>A standing instruction not to renew.</summary>
    internal const string DoNotRenew = "DO_NOT_RENEW";

    /// <summary>The decisions a user makes through the engine's decision route.</summary>
    internal static readonly IReadOnlyList<string> UserDecisions = [Pay, Abandon, Hold];

    /// <summary>The decisions a standing instruction makes.</summary>
    internal static readonly IReadOnlyList<string> StandingDecisions = [PayAuto, DoNotRenew];

    /// <summary>The row's decisions a withdrawal takes back, as <see cref="PriorText"/> names them.</summary>
    private static readonly IReadOnlyList<string> WithdrawnDecisions = [Pay, Abandon];

    /// <summary>Whether a row with this decision and decided-on holds a decision that a withdrawal can take back and name.</summary>
    internal static bool CanWithdraw(long? priorDecision, DateTime? priorDecidedOn) =>
        priorDecidedOn is not null && WithdrawnDecisions.Contains(PriorText(priorDecision), StringComparer.Ordinal);

    /// <summary>What a withdrawal's record and the log say of the level at which the look-up ends: its kind, never the stored source and never anything of the
    /// record that holds it. <see cref="OtherLevelKind"/> stands for every source this build does not know.</summary>
    internal static readonly IReadOnlyList<string> LevelKinds =
        [IpFactCodes.InstructionSourceRight, IpFactCodes.InstructionSourceParent, IpFactCodes.InstructionSourceFamily, OtherLevelKind];

    internal const string OtherLevelKind = "OTHER";

    private const string EnginePrefix = "rules-renewal-dr-sprk_iprenewal-";
    private const string StandingPrefix = "ip-renewal-dr-sprk_iprenewal-";
    private const string WithdrawalPrefix = "ip-renewal-withdraw-dr-sprk_iprenewal-";
    private const string PersonClosePrefix = "ip-renewal-close-dr-sprk_iprenewal-";
    private const string MistakePrefix = "ip-renewal-mistake-dr-sprk_iprenewal-";
    private const string DecisionChangePrefix = "ip-renewal-decision-dr-sprk_iprenewal-";
    private const string TrueOutcomePrefix = "ip-renewal-true-outcome-dr-sprk_decisionrecord-";

    /// <summary>The outcome "paid", as a record's facts and key name it.</summary>
    internal const string OutcomePaid = "PAID";

    /// <summary>The outcome "paid by another channel".</summary>
    internal const string OutcomePaidOtherChannel = "PAID_OTHER_CHANNEL";

    /// <summary>The outcome "not payable": no fee is due for the period.</summary>
    internal const string OutcomeNotPayable = "NOT_PAYABLE";

    /// <summary>The outcome "abandoned".</summary>
    internal const string OutcomeAbandoned = "ABANDONED";

    /// <summary>The outcome "not paid": the last payable day passed without a payment. No person states it, so it is in none of the lists below.</summary>
    internal const string OutcomeNotPaid = "NOT_PAID";

    /// <summary>What a close by a person can say, and so what can be stated as a mistake.</summary>
    internal static readonly IReadOnlyList<string> PersonCloseOutcomes = [OutcomePaidOtherChannel, OutcomeNotPayable];

    /// <summary>What a person can record as the true outcome of a period that was closed by mistake.</summary>
    internal static readonly IReadOnlyList<string> TrueOutcomes = [OutcomePaid, OutcomePaidOtherChannel, OutcomeNotPayable, OutcomeAbandoned];

    /// <summary>The outcomes an open period can have before a person closes it: none, or on hold.</summary>
    internal static readonly IReadOnlyList<string> OpenOutcomes = ["NONE", "ON_HOLD"];

    /// <summary>The outcomes a period can have before a person changes its decision: an open one, or abandoned.</summary>
    internal static readonly IReadOnlyList<string> ChangeableOutcomes = [.. OpenOutcomes, OutcomeAbandoned];

    /// <summary>The actor of an earlier decision, as a record's facts name it: a person.</summary>
    internal const string ActorPerson = "PERSON";

    /// <summary>The actor of an earlier decision, as a record's facts name it: a standing instruction.</summary>
    internal const string ActorInstruction = "INSTRUCTION";

    /// <summary>The key text of a user's <paramref name="decision"/> on <paramref name="renewalId"/>, made when the row held
    /// <paramref name="priorDecision"/> decided on <paramref name="priorDecidedOn"/> (the row's <c>sprk_decision</c> and <c>sprk_decidedon</c> as
    /// read), as rules task 410's keyed entry writes it.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="decision"/> is not PAY, ABANDON or HOLD.</exception>
    internal static string EngineKeyOf(Guid renewalId, long? priorDecision, DateTime? priorDecidedOn, string decision) =>
        EnginePrefix + RenewalText(renewalId) + "-" + TransitionText(priorDecision, priorDecidedOn) + "-" + Checked(decision, UserDecisions);

    /// <summary>The key text of a standing instruction's <paramref name="decision"/> on <paramref name="renewalId"/>, made when the row held
    /// <paramref name="priorDecision"/> decided on <paramref name="priorDecidedOn"/>, as IP's standing path writes it.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="decision"/> is not PAY_AUTO or DO_NOT_RENEW.</exception>
    internal static string StandingKeyOf(Guid renewalId, long? priorDecision, DateTime? priorDecidedOn, string decision) =>
        StandingPrefix + RenewalText(renewalId) + "-" + TransitionText(priorDecision, priorDecidedOn) + "-" + Checked(decision, StandingDecisions);

    /// <summary>The key text of the withdrawal of the standing <paramref name="priorDecision"/> that the row held, decided on
    /// <paramref name="priorDecidedOn"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="priorDecision"/> is not Pay or Abandon.</exception>
    internal static string WithdrawalKeyOf(Guid renewalId, long? priorDecision, DateTime? priorDecidedOn) =>
        WithdrawalPrefix + RenewalText(renewalId) + "-" + Checked(PriorText(priorDecision), WithdrawnDecisions) + "-" + StampText(priorDecidedOn);

    /// <summary>The key as a <see cref="Guid"/> (the first 16 bytes of its SHA-256).</summary>
    internal static Guid KeyIdOf(string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));

    /// <summary>The Decision Record id of a user's decision on <paramref name="renewalId"/> from the prior state: what W5's closure entry
    /// requires.</summary>
    internal static Guid EngineRecordIdOf(Guid renewalId, long? priorDecision, DateTime? priorDecidedOn, string decision) =>
        DecisionRecordWriter.DecisionRecordIdOf(KeyIdOf(EngineKeyOf(renewalId, priorDecision, priorDecidedOn, decision)));

    /// <summary>The Decision Record id of a standing instruction's decision on <paramref name="renewalId"/> from the prior state.</summary>
    internal static Guid StandingRecordIdOf(Guid renewalId, long? priorDecision, DateTime? priorDecidedOn, string decision) =>
        DecisionRecordWriter.DecisionRecordIdOf(KeyIdOf(StandingKeyOf(renewalId, priorDecision, priorDecidedOn, decision)));

    /// <summary>The Decision Record id of the withdrawal of a standing decision on <paramref name="renewalId"/>.</summary>
    internal static Guid WithdrawalRecordIdOf(Guid renewalId, long? priorDecision, DateTime? priorDecidedOn) =>
        DecisionRecordWriter.DecisionRecordIdOf(KeyIdOf(WithdrawalKeyOf(renewalId, priorDecision, priorDecidedOn)));

    /// <summary>A stored date-time as Dataverse keeps it: UTC, to the whole second (uac-r2 review 2 of 064a, F4). An unspecified kind is
    /// read as UTC (the SDK's answer for a UTC column).</summary>
    internal static DateTime ToStoredSecond(DateTime value)
    {
        var utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
        return new DateTime(utc.Ticks - (utc.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }

    /// <summary>
    /// Task 064g (uac-r2 ruling on 064g's shape: a strictly increasing stamp; coordinator-accepted proposal): THE decided-on of a new decision
    /// on a row whose current decided-on is <paramref name="priorDecidedOn"/>: <paramref name="nowUtc"/> to the second, or the prior + 1 s when
    /// that is not later. Each change therefore has its own <c>{STAMP}</c> in the next key, so Pay, Hold, Pay, Hold within one second give four
    /// records. Rules task 410 calls it for its record's <c>sprk_decidedon</c>; W5's standing path for its own; W5's closure entry recomputes it
    /// from the row it re-reads under the lease and requires the record's to equal it.
    /// </summary>
    internal static DateTime NextDecidedOn(DateTime nowUtc, DateTime? priorDecidedOn)
    {
        var now = ToStoredSecond(nowUtc);
        return priorDecidedOn is { } prior && ToStoredSecond(prior) is var stored && now <= stored ? stored.AddSeconds(1) : now;
    }

    /// <summary>The prior decision's name in a key.</summary>
    internal static string PriorText(long? priorDecision) => priorDecision switch
    {
        null or IpRenewalDecisionRules.DecisionUndecided => "NONE",
        IpRenewalDecisionRules.DecisionHold => Hold,
        IpRenewalDecisionRules.DecisionPay => Pay,
        IpRenewalDecisionRules.DecisionAbandon => Abandon,
        { } other => "OPT" + other.ToString(CultureInfo.InvariantCulture),
    };

    private const string KeyStampFormat = "yyyyMMdd'T'HHmmss'Z'";
    private const string FactStampFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    private static string TransitionText(long? priorDecision, DateTime? priorDecidedOn) =>
        PriorText(priorDecision) + "-" + StampText(priorDecidedOn);

    // ── The record's facts (uac-r2 check of 5785d7d1fd, K): the ONE place that writes the transition into a record's facts and rebuilds the
    // key from them. The facts are <c>renewalId</c> (D), <c>priorDecision</c> (<see cref="PriorText"/>) and <c>priorDecidedOn</c>
    // (UTC to the second, <c>yyyy-MM-ddTHH:mm:ssZ</c>, or absent/null). Rules task 410's engine records carry the same three facts.

    /// <summary>The <c>priorDecidedOn</c> fact of a record keyed on <paramref name="priorDecidedOn"/>; null when the row had none.</summary>
    internal static string? PriorDecidedOnFact(DateTime? priorDecidedOn) =>
        priorDecidedOn is { } on ? ToStoredSecond(on).ToString(FactStampFormat, CultureInfo.InvariantCulture) : null;

    /// <summary>The record id an engine record's facts name for <paramref name="decision"/> on <paramref name="renewalId"/>; null when the facts
    /// are unreadable (an unknown prior, a malformed stamp).</summary>
    internal static Guid? EngineRecordIdOfFacts(Guid renewalId, string? priorDecisionFact, string? priorDecidedOnFact, string decision) =>
        TransitionOfFacts(priorDecisionFact, priorDecidedOnFact) is { } transition
            ? DecisionRecordWriter.DecisionRecordIdOf(KeyIdOf(EnginePrefix + RenewalText(renewalId) + "-" + transition + "-" + Checked(decision, UserDecisions)))
            : null;

    /// <summary>The record id a standing record's facts name for <paramref name="decision"/> on <paramref name="renewalId"/>; null when the
    /// facts are unreadable.</summary>
    internal static Guid? StandingRecordIdOfFacts(Guid renewalId, string? priorDecisionFact, string? priorDecidedOnFact, string decision) =>
        TransitionOfFacts(priorDecisionFact, priorDecidedOnFact) is { } transition
            ? DecisionRecordWriter.DecisionRecordIdOf(KeyIdOf(StandingPrefix + RenewalText(renewalId) + "-" + transition + "-" + Checked(decision, StandingDecisions)))
            : null;

    /// <summary>The record id a withdrawal's facts name on <paramref name="renewalId"/>; null when the facts are unreadable, or name an earlier decision
    /// that a standing instruction does not make.</summary>
    internal static Guid? WithdrawalRecordIdOfFacts(Guid renewalId, string? priorDecisionFact, string? priorDecidedOnFact) =>
        priorDecisionFact is not null && WithdrawnDecisions.Contains(priorDecisionFact, StringComparer.Ordinal)
        && TransitionOfFacts(priorDecisionFact, priorDecidedOnFact) is { } transition
            ? DecisionRecordWriter.DecisionRecordIdOf(KeyIdOf(WithdrawalPrefix + RenewalText(renewalId) + "-" + transition))
            : null;

    private static string? TransitionOfFacts(string? priorDecisionFact, string? priorDecidedOnFact)
    {
        var prior = priorDecisionFact switch
        {
            "NONE" or Hold or Pay or Abandon => priorDecisionFact,
            { Length: > 3 } opt when opt.StartsWith("OPT", StringComparison.Ordinal) && opt[3..].All(char.IsAsciiDigit) => opt,
            _ => null,
        };
        if (prior is null)
            return null;
        if (priorDecidedOnFact is null)
            return prior + "-0";
        return DateTime.TryParseExact(priorDecidedOnFact, FactStampFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var on)
            ? prior + "-" + on.ToString(KeyStampFormat, CultureInfo.InvariantCulture)
            : null;
    }

    // ── A person's close of a period, the statement of a mistake, and the true outcome (slice S1): keys and action codes, from the record's facts.

    /// <summary>The key text of a person's close.</summary>
    /// <exception cref="ArgumentException">The facts do not name a renewal, an earlier decision this helper writes, or an outcome a close can have.</exception>
    internal static string PersonCloseKeyOf(IpPeriodCloseFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var transition = TransitionOfFacts(facts.PriorDecision, PriorDecidedOnFact(facts.PriorDecidedOn))
                         ?? throw new ArgumentException("The earlier decision is not one this key takes.", nameof(facts));
        return PersonClosePrefix + RenewalText(facts.RenewalId) + "-" + StampText(facts.RowCreatedOn) + "-" + Checked(facts.PriorOutcome, OpenOutcomes) + "-"
               + transition + "-" + DateText(facts.DueDate) + "-" + DateText(facts.LastPayableDate) + "-" + Checked(facts.Outcome, PersonCloseOutcomes) + "-"
               + facts.ClosedBy.ToString("D", CultureInfo.InvariantCulture) + "-" + facts.ReasonHash
               // Only a close of a period with a payment under way has this part, so every other key stays as it is.
               + (facts.PriorPaymentStep is { } step ? "-" + step : string.Empty);
    }

    /// <summary>The key text of the statement that a period was closed by mistake: the row, when it was created and what it held. Not the person: there is one
    /// statement.</summary>
    /// <exception cref="ArgumentException">The facts do not name a renewal, or an outcome that can be stated as a mistake.</exception>
    internal static string MistakeKeyOf(IpMistakeStatementFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return MistakePrefix + RenewalText(facts.RenewalId) + "-" + StampText(facts.RowCreatedOn) + "-" + Checked(facts.MistakenOutcome, PersonCloseOutcomes) + "-"
               + StampText(facts.MistakenDecidedOn);
    }

    /// <summary>The key text of the true outcome that answers a statement.</summary>
    /// <exception cref="ArgumentException">The facts do not name a statement, or an outcome that can be recorded.</exception>
    internal static string TrueOutcomeKeyOf(IpTrueOutcomeFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.StatementId == Guid.Empty)
            throw new ArgumentException("The statement is required.", nameof(facts));
        return TrueOutcomePrefix + facts.StatementId.ToString("D", CultureInfo.InvariantCulture) + "-" + Checked(facts.TrueOutcome, TrueOutcomes) + "-"
               + (facts.PaidOn is { } paid ? DateText(paid) : "0") + "-" + (facts.ReferenceHash ?? "0") + "-"
               + facts.RecordedBy.ToString("D", CultureInfo.InvariantCulture) + "-" + facts.ReasonHash
               // Only an administrator's answer to a statement that is not trusted has this part, so every other key stays as it is.
               + (facts.StatementNotTrustedCode is { } code ? "-" + code : string.Empty);
    }

    /// <summary>The key text of a person's change of the decision.</summary>
    /// <exception cref="ArgumentException">The facts do not name a renewal, a row version, an earlier decision this helper writes, or a user's decision.</exception>
    internal static string DecisionChangeKeyOf(IpDecisionChangeFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var transition = TransitionOfFacts(facts.PriorDecision, PriorDecidedOnFact(facts.PriorDecidedOn))
                         ?? throw new ArgumentException("The earlier decision is not one this key takes.", nameof(facts));
        if (!IsRowVersion(facts.RowVersion))
            throw new ArgumentException("The row version is not one this key takes.", nameof(facts));
        return DecisionChangePrefix + RenewalText(facts.RenewalId) + "-" + StampText(facts.RowCreatedOn) + "-" + facts.RowVersion + "-" + transition + "-"
               + Checked(facts.ChangedDecision, UserDecisions) + "-" + facts.ChangedBy.ToString("D", CultureInfo.InvariantCulture) + "-" + (facts.ReasonHash ?? "0");
    }

    /// <summary>Whether <paramref name="version"/> is a row version as Dataverse gives it: digits only.</summary>
    internal static bool IsRowVersion(string? version) => version is { Length: > 0 } && version.All(char.IsAsciiDigit);

    /// <summary>The action code the record of a person's close carries.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="outcome"/> is not one a close can have.</exception>
    internal static string PersonCloseActionCodeOf(string outcome) => Checked(outcome, PersonCloseOutcomes) switch
    {
        OutcomePaidOtherChannel => Signals.Actions.DecisionActionCatalog.IpRenewalClosePaidOtherCode,
        _ => Signals.Actions.DecisionActionCatalog.IpRenewalCloseNotPayableCode,
    };

    /// <summary>The action code of the statement that a period was closed by mistake.</summary>
    internal static string MistakeActionCode() => Signals.Actions.DecisionActionCatalog.IpRenewalClosedByMistakeCode;

    /// <summary>The action code of the true outcome.</summary>
    internal static string TrueOutcomeActionCode() => Signals.Actions.DecisionActionCatalog.IpRenewalTrueOutcomeCode;

    /// <summary>The action code of a person's change of the decision.</summary>
    internal static string DecisionChangeActionCode() => Signals.Actions.DecisionActionCatalog.IpRenewalDecisionChangedCode;

    /// <summary>The name of a stored outcome in a record's facts; a value this helper does not name is <c>OPT{value}</c>, which no record takes.</summary>
    internal static string OutcomeText(long? outcome) => outcome switch
    {
        null => "NONE",
        IpFactCodes.OutcomeOnHold => "ON_HOLD",
        IpFactCodes.OutcomePaid => OutcomePaid,
        IpFactCodes.OutcomePaidOtherChannel => OutcomePaidOtherChannel,
        IpFactCodes.OutcomeNotPayable => OutcomeNotPayable,
        IpFactCodes.OutcomeAbandoned => OutcomeAbandoned,
        IpFactCodes.OutcomeNotPaid => OutcomeNotPaid,
        { } other => "OPT" + other.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>What a record's facts say of a payment under way whose row names no step.</summary>
    internal const string PaymentStepNotStated = NotStated;

    /// <summary>What a record's facts say of a value that the row should name and does not.</summary>
    internal const string NotStated = "NOT_STATED";

    /// <summary>The name of a row's <c>sprk_pipeline</c> as the step of a payment under way (<see cref="IpRenewalDecisionRules.PaymentStepOf"/>):
    /// <see cref="PaymentStepNotStated"/> for none, and <c>OPT{value}</c> for a value this helper does not name.</summary>
    internal static string PaymentStepText(long? pipeline) => pipeline switch
    {
        null => PaymentStepNotStated,
        IpRenewalDecisionRules.PipelineUnprocessed => "UNPROCESSED",
        IpRenewalDecisionRules.PipelineReminderSent => "REMINDER_SENT",
        IpRenewalDecisionRules.PipelineInstructedToAbandon => "INSTRUCTED_TO_ABANDON",
        IpRenewalDecisionRules.PipelinePaidAwaitingReceipt => "PAID_AWAITING_RECEIPT",
        IpRenewalDecisionRules.PipelineReceiptReceived => "RECEIPT_RECEIVED",
        IpRenewalDecisionRules.PipelineClosed => "CLOSED",
        IpRenewalDecisionRules.PipelineAbandoned => "ABANDONED",
        { } other => "OPT" + other.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>Whether <paramref name="step"/> is a name that <see cref="IpRenewalDecisionRules.PaymentStepOf"/> gives.</summary>
    internal static bool IsPaymentStep(string? step) =>
        step is PaymentStepNotStated or "UNPROCESSED" or "REMINDER_SENT" or "INSTRUCTED_TO_ABANDON" or "PAID_AWAITING_RECEIPT" or "RECEIPT_RECEIVED" or "CLOSED"
            or "ABANDONED"
        || (step is { Length: > 3 } && step.StartsWith("OPT", StringComparison.Ordinal) && step[3..].All(char.IsAsciiDigit));

    /// <summary>Whether <paramref name="priorDecisionFact"/> is a name <see cref="PriorText"/> writes.</summary>
    internal static bool IsPriorText(string? priorDecisionFact) => TransitionOfFacts(priorDecisionFact, null) is not null;

    /// <summary>A date-time fact (<see cref="PriorDecidedOnFact"/>) read back; null when it is not one.</summary>
    internal static DateTime? DecidedOnOfFact(string? fact) =>
        DateTime.TryParseExact(fact, FactStampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var on)
            ? on
            : null;

    private static string StampText(DateTime? value) =>
        value is { } on ? ToStoredSecond(on).ToString(KeyStampFormat, CultureInfo.InvariantCulture) : "0";

    private static string DateText(DateOnly date) => date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    /// <summary>The action code (<c>sprk_actioncode</c>) a user decision's record carries (catalog codes, agreed with rules-engine-r1).</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="decision"/> is not PAY, ABANDON or HOLD.</exception>
    internal static string EngineActionCodeOf(string decision) => Checked(decision, UserDecisions) switch
    {
        Pay => Signals.Actions.DecisionActionCatalog.IpRenewalPayCode,
        Abandon => Signals.Actions.DecisionActionCatalog.IpRenewalAbandonCode,
        _ => Signals.Actions.DecisionActionCatalog.IpRenewalHoldCode,
    };

    /// <summary>The action code a standing instruction's record carries: PAY_AUTO is a pay (the code a user's Pay also carries; the record's
    /// id tells them apart), DO_NOT_RENEW its own code, never a user's Abandon (agreed with rules-engine-r1, 2026-12-21).</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="decision"/> is not PAY_AUTO or DO_NOT_RENEW.</exception>
    internal static string StandingActionCodeOf(string decision) => Checked(decision, StandingDecisions) switch
    {
        PayAuto => Signals.Actions.DecisionActionCatalog.IpRenewalPayCode,
        _ => Signals.Actions.DecisionActionCatalog.IpRenewalDoNotRenewCode,
    };

    /// <summary>The action code the record of a withdrawal carries. No other record has it, so a withdrawal never stands for a decision or the
    /// reverse.</summary>
    internal static string WithdrawalActionCode() => Signals.Actions.DecisionActionCatalog.IpRenewalStandingWithdrawnCode;

    private static string RenewalText(Guid renewalId) =>
        renewalId == Guid.Empty
            ? throw new ArgumentException("The renewal is required.", nameof(renewalId))
            : renewalId.ToString("D", CultureInfo.InvariantCulture);

    private static string Checked(string decision, IReadOnlyList<string> allowed) =>
        decision is not null && allowed.Contains(decision, StringComparer.Ordinal)
            ? decision
            : throw new ArgumentOutOfRangeException(nameof(decision), decision, "Not a decision this key takes.");
}
