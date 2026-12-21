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

    private const string EnginePrefix = "rules-renewal-dr-sprk_iprenewal-";
    private const string StandingPrefix = "ip-renewal-dr-sprk_iprenewal-";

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

    /// <summary>The key as a <see cref="Guid"/> (the first 16 bytes of its SHA-256).</summary>
    internal static Guid KeyIdOf(string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));

    /// <summary>The Decision Record id of a user's decision on <paramref name="renewalId"/> from the prior state: what W5's closure entry
    /// requires.</summary>
    internal static Guid EngineRecordIdOf(Guid renewalId, long? priorDecision, DateTime? priorDecidedOn, string decision) =>
        DecisionRecordWriter.DecisionRecordIdOf(KeyIdOf(EngineKeyOf(renewalId, priorDecision, priorDecidedOn, decision)));

    /// <summary>The Decision Record id of a standing instruction's decision on <paramref name="renewalId"/> from the prior state.</summary>
    internal static Guid StandingRecordIdOf(Guid renewalId, long? priorDecision, DateTime? priorDecidedOn, string decision) =>
        DecisionRecordWriter.DecisionRecordIdOf(KeyIdOf(StandingKeyOf(renewalId, priorDecision, priorDecidedOn, decision)));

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
        PriorText(priorDecision) + "-"
        + (priorDecidedOn is { } on ? ToStoredSecond(on).ToString(KeyStampFormat, CultureInfo.InvariantCulture) : "0");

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

    private static string RenewalText(Guid renewalId) =>
        renewalId == Guid.Empty
            ? throw new ArgumentException("The renewal is required.", nameof(renewalId))
            : renewalId.ToString("D", CultureInfo.InvariantCulture);

    private static string Checked(string decision, IReadOnlyList<string> allowed) =>
        decision is not null && allowed.Contains(decision, StringComparer.Ordinal)
            ? decision
            : throw new ArgumentOutOfRangeException(nameof(decision), decision, "Not a decision this key takes.");
}
