using System.Globalization;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Execution;

namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>The stored values of one <c>sprk_iprenewal</c> row that W3 judges. Read as the application; choices hold the stored option value.</summary>
internal sealed record IpRenewalRow : IIpRenewalHistoryRow
{
    public required Guid Id { get; init; }
    public Guid? CreatedBy { get; init; }
    public Guid? CreatedOnBehalfBy { get; init; }
    public Guid? ModifiedBy { get; init; }
    public Guid? ModifiedOnBehalfBy { get; init; }
    public Guid? RightId { get; init; }
    public Guid? DesignItemId { get; init; }
    public int? PeriodNumber { get; init; }
    public int? PeriodsCovered { get; init; }

    /// <summary>The stored <c>sprk_name</c>: compared with the writer's own title when the period number or periods covered change
    /// (<see cref="IpRenewalPeriodRules.NameFollowing"/>). Never logged.</summary>
    public string? Name { get; init; }

    public long? Outcome { get; init; }

    /// <summary>The stored <c>sprk_decision</c> (W5's; read only): the period's CURRENT decision (task 064g, after_abandon).</summary>
    public long? Decision { get; init; }

    public DateOnly? BasisDate { get; init; }
    public long? BasisKind { get; init; }
    public DateOnly? DueDate { get; init; }
    public DateOnly? GraceEnd { get; init; }
    public DateOnly? InstructionDeadline { get; init; }
    public string? EngineRuleRef { get; init; }
    public string? EngineRuleVersion { get; init; }

    /// <summary>The stored <c>sprk_officetimezone</c> (task 064h): the office's IANA zone id, as W3 wrote it; null when none.</summary>
    public string? OfficeZoneId { get; init; }

    /// <summary>The row version read with the row (<c>versionnumber</c>); every update is conditional on it (task 064a, uac-r2 U6).</summary>
    public string? RowVersion { get; init; }
}

/// <summary>What W3 does with a period.</summary>
internal enum IpRenewalDecisionKind
{
    /// <summary>Create the row at the period's id.</summary>
    Create,

    /// <summary>Overwrite the engine-only columns of the open row at the period's id.</summary>
    Update,

    /// <summary>The row at the period's id already holds the engine's values (or is recorded with them): nothing is written.</summary>
    AlreadyWritten,

    /// <summary>Final: nothing is written and the engine does not retry.</summary>
    Refuse,
}

/// <summary>The decision, its code, and for <see cref="IpRenewalDecisionKind.Update"/> whether someone other than the application had
/// touched the row since W3 wrote it and an engine value differs (the update then restores the engine's values,
/// <see cref="IpRenewalPeriodRules.EngineValueRestoredCode"/>). Filling in a zone the row had none of, or no confirmed one, restores nothing.</summary>
/// <remarks><c>ClosedReplanned</c>: an <see cref="IpRenewalDecisionKind.AlreadyWritten"/> for a period whose row is not open and not recorded (not
/// payable or cancelled, contract 1.3.0 §3.4 step 5; or left behind by a reinstatement): the engine re-planned a dead period, which W3 never reopens
/// (Warning <see cref="IpRenewalPeriodRules.ClosedPeriodReplannedCode"/>). <c>ZoneOnly</c>: an <see cref="IpRenewalDecisionKind.Update"/> of a row
/// that differs in its office zone alone; the row's update then holds that column only. <c>SkippedOpen</c>: an
/// <see cref="IpRenewalDecisionKind.AlreadyWritten"/> for a row that still has an open outcome and that a reinstatement left behind
/// (<see cref="IpRenewalHistory.IsSkipped"/>): the period lapsed, and no standing instruction is applied to it. <c>UpdatedOnceOpen</c>: the row is
/// abandoned, so nothing of it is written, and it would be updated with this same period if it were open.</remarks>
internal sealed record IpRenewalDecision(
    IpRenewalDecisionKind Kind, string Code, bool Restored = false, bool ClosedReplanned = false, bool ZoneOnly = false, bool SkippedOpen = false,
    bool UpdatedOnceOpen = false);

/// <summary>
/// spaarke-ip-module-r1 task 063 (slice 063a): the pure rules of W3, the one-open-period invariant and the row identity. No I/O.
/// </summary>
/// <remarks>
/// <para><b>What the checks trust.</b> The right's history as <see cref="IpRenewalHistory"/> judges it, the one judgement the fact document uses too:</para>
/// <list type="bullet">
/// <item>An unreadable history refuses the period (<see cref="HistoryUnreadableCode"/>), whether or not a row is at its id. W3 corrects no row's
/// right, design item or period number: an administrator does.</item>
/// <item>A row counts only when the application created it, on no one's behalf, at the computed id of its stored right, design item and period
/// (<see cref="IpRenewalRowId.RowIdOf"/>). A row a person created is ignored by the invariant; one at the period's id is refused
/// (<see cref="IdForeignCode"/>), never adopted.</item>
/// <item>The open row at the period's id whose dates or other engine values differ from the engine's is overwritten (Updated), never a reason to
/// refuse. A row at the id that is not open (recorded, not payable, cancelled, or left behind by a reinstatement,
/// <see cref="IpRenewalHistory.IsSkipped"/>) is left as it is (history is not rewritten).</item>
/// </list>
/// <para><b>Known limit.</b> A recorded row's span is its stored <c>sprk_periodscovered</c>: no other evidence of a block payment exists. A
/// native edit of that column on a recorded row moves <c>lastRecordedPeriod</c> (task-063-notes.md, 063a known limits).</para>
/// </remarks>
internal static class IpRenewalPeriodRules
{
    internal const string WrittenCode = "ip_renewal.written";
    internal const string UpdatedCode = "ip_renewal.updated";
    internal const string AlreadyWrittenCode = "ip_renewal.already_written";

    /// <summary>The engine's period is at or below the last recorded period (no rewriting history).</summary>
    internal const string PeriodRecordedCode = "ip_renewal.period_recorded";

    /// <summary>Another period of the right is still open (the existing user-path code, one spelling).</summary>
    internal const string PeriodNotOpenCode = IpRefusalCodes.RenewalPeriodNotOpen;

    /// <summary>A row the application did not write holds the period's id: never adopted.</summary>
    internal const string IdForeignCode = "ip_renewal.id_foreign";

    /// <summary>Final: the right's renewal history cannot be read, because a row of it is not one the judge can place
    /// (<see cref="IpRenewalHistory"/>). Nothing is written, the right's next renewal date included. W5's code for its own row too.</summary>
    internal const string HistoryUnreadableCode = IpRenewalCodes.HistoryUnreadableCode;

    /// <summary>Final: the right's latest reinstatement record is not one to be used (<see cref="IpLastingReinstatement.NotTrusted"/>), so it cannot be
    /// told which periods lapsed. Nothing is written, on every path. The reason is logged.</summary>
    internal const string ReinstatementNotTrustedCode = "ip_renewal.reinstatement_not_trusted";

    /// <summary>Retryable: the right's reinstatement records could not be read or checked now. Nothing was written.</summary>
    internal const string ReinstatementUnavailableCode = IpRenewalCodes.ReinstatementUnavailableCode;

    /// <summary>The intent names a design item; until rules task 405 resolves its key to an id, W3 takes none.</summary>
    internal const string DesignItemUnsupportedCode = "ip_renewal.design_item_unsupported";

    /// <summary>A value W3 cannot write (a period out of range, a through period below it, an unknown basis kind).</summary>
    internal const string PayloadInvalidCode = "ip_renewal.payload_invalid";

    /// <summary>Final (task 064h): the right's resolved provider scope is Off, so no period is written. W5's code, one spelling
    /// (<see cref="IpRenewalDecisionRules.ScopeOffCode"/>).</summary>
    internal const string ScopeOffCode = IpRenewalDecisionRules.ScopeOffCode;

    /// <summary>Final (contract 1.8.0): the right's provider scope is a value this code does not know, so no period is written. W5's code, one
    /// spelling (<see cref="IpRenewalDecisionRules.ScopeUnknownCode"/>).</summary>
    internal const string ScopeUnknownCode = IpRenewalDecisionRules.ScopeUnknownCode;

    /// <summary>The right does not exist, is not active, or is not an IP right (one generic answer).</summary>
    internal const string RightUnavailableCode = "ip_renewal.right_unavailable";

    /// <summary>Final (task 064h, a backstop for rules task 405): the right's lifecycle is Closed, so no period is written, on every path (a new
    /// period, an update, a re-send). The engine does not plan a Closed right; this keeps a stray or late intent from writing one.</summary>
    internal const string RightClosedCode = "ip_renewal.right_closed";

    /// <summary>The resolver gave no owner for the row.</summary>
    internal const string OwnerUnresolvedCode = "ip_renewal.owner_unresolved";

    /// <summary>Retryable: another write of the right's renewals holds the lease.</summary>
    internal const string BusyCode = "ip_renewal.busy";

    /// <summary>Retryable: a read or write faulted (or the lease store could not be reached).</summary>
    internal const string UnavailableCode = "ip_renewal.unavailable";

    /// <summary>Retryable: a renewal decision needs the right's family, and it is not known (<see cref="IpRenewalStandingFacts.FamilyUnread"/>). W3 writes no period
    /// and W5's standing path neither makes, confirms nor takes back a decision, whatever the right itself holds; what is stored stays. A person's own decision does
    /// not ask it. A read that faults is <see cref="UnavailableCode"/>.</summary>
    internal const string FamilyUnknownCode = "ip_renewal.family_unknown";

    /// <summary>Final: the row state handed to the write is another period's row, so nothing can be compared. Nothing was read or written.</summary>
    internal const string RowStateMismatchCode = "ip_renewal.row_state_mismatch";

    /// <summary>Retryable: the right's lease was no longer held when W3 renewed it just before a transaction; that transaction was not sent. W5's
    /// code, one spelling (<see cref="IpRenewalDecisionRules.LeaseLostCode"/>).</summary>
    internal const string LeaseLostCode = IpRenewalDecisionRules.LeaseLostCode;

    /// <summary>Retryable (task 064a, uac-r2 U6): the row is not, or is no longer, in the state read before it (W3: it appeared, went or moved after
    /// the caller's <see cref="IpRenewalExpectedRow"/>, or a create met a row at its id; W3 and W5: a version-conditional update met another version);
    /// the retry reads and judges the row again. An update wrote nothing. W3 can't tell whether its own create landed: a create whose answer was
    /// lost may be stored, with the right's next renewal date.</summary>
    internal const string ChangedCode = "ip_renewal.changed";

    /// <summary>Retryable (task 064a, condition 2): W3 wrote the period, but W5's standing path for it was Unavailable. The engine's re-send
    /// runs the hand-off again, which finds the keyed record (if written) and finishes the row.</summary>
    internal const string StandingPendingCode = "ip_renewal.standing_pending";

    /// <summary>Final (task 064a, owner 2026-12-19): a period after a period whose CURRENT decision is an Abandon (ABANDON or DO_NOT_RENEW) is
    /// never written. The engine plans nothing after it; this is the backstop. Task 064g (D-21a): judged on the prior period's current decision,
    /// not on any past Abandon: a reversed Abandon (now Pay or Hold) no longer blocks the next period. A row with no decision falls back to its
    /// outcome Abandoned (fail closed). Nor does a period follow one whose outcome is Not paid, whatever its decision. An abandoned or
    /// not paid period that a reinstatement left behind (<see cref="IpRenewalHistory.IsSkipped"/>) blocks nothing.</summary>
    internal const string AfterAbandonCode = "ip_renewal.after_abandon";

    /// <summary>Warning on an Update: the row had been touched by someone other than the application, and W3 restored the engine's values.</summary>
    internal const string EngineValueRestoredCode = "ip_renewal.engine_value_restored";

    /// <summary>
    /// Warning on an AlreadyWritten: the engine re-planned a period whose row at the id is not payable or cancelled. Contract 1.3.0 counts only
    /// paid, paid by another channel, abandoned and not paid as recorded (§3.4 step 5; §2.4 raises nothing for not payable or cancelled), so the dead row
    /// is not history and W3 does not reopen it: without this Warning the engine would get AlreadyWritten for it forever, silently. The same for a row
    /// with an open outcome that a reinstatement left behind.
    /// </summary>
    internal const string ClosedPeriodReplannedCode = "ip_renewal.closed_period_replanned";

    /// <summary>The length of <c>sprk_engineruleref</c> (Set-IpRenewalSchema.ps1): a longer rule key is refused, never truncated.</summary>
    internal const int RuleRefMaxLength = 100;

    /// <summary>The length of <c>sprk_engineruleversion</c> (Set-IpRenewalSchema.ps1).</summary>
    internal const int RuleVersionMaxLength = 50;

    /// <summary>The length of <c>sprk_officetimezone</c> (Set-IpRenewalSchema.ps1; the same 64 as the engine Task's stamp).</summary>
    internal const int OfficeZoneMaxLength = 64;

    /// <summary>
    /// Task 064h: the zone id as W3 stores it: trimmed, and only if the engine itself accepts it (<see cref="EngineEventColumns.ZoneIdProblem"/>:
    /// the ONE check of an office zone id, also asked before the engine writes the Task's stamp). Null for a blank id, one longer than the column
    /// (never truncated, which could leave another zone's name), one with a character no IANA id has (a control character inside the id included),
    /// and one the pinned time zone database does not know. W3 therefore stores only zones the engine accepts, and an id W3 never stored is "no
    /// zone" to <see cref="IpOfficeLocalDate"/>, as before.
    /// </summary>
    internal static string? OfficeZoneOf(string? zoneId) =>
        zoneId?.Trim() is { } trimmed && EngineEventColumns.ZoneIdProblem(trimmed) is null ? trimmed : null;

    /// <summary>The basis kind choice (<c>sprk_basiskind</c>, Set-IpRenewalSchema.ps1) by W3 <c>basisDateKind</c> code.</summary>
    private static readonly IReadOnlyDictionary<string, long> BasisKinds = new Dictionary<string, long>(StringComparer.Ordinal)
    {
        ["FILING"] = 100000000,
        ["GRANT"] = 100000001,
        ["REGISTRATION"] = 100000002,
        ["IR_DATE"] = 100000003,
        ["EXPIRY"] = 100000004,
    };

    /// <summary>The <c>sprk_basiskind</c> option of <paramref name="code"/>; null for no code. Throws for an unknown code (see <see cref="ShapeProblem"/>).</summary>
    internal static long? BasisKindOf(string? code) =>
        code is null ? null : BasisKinds.TryGetValue(code, out var value) ? value : throw new ArgumentOutOfRangeException(nameof(code));

    /// <summary>
    /// Task 064h: <see cref="ScopeOffCode"/> when the right's provider scope resolves to Off, <see cref="ScopeUnknownCode"/> when it is a value
    /// this code does not know, else null: W5's one answer (<see cref="IpRenewalDecisionRules.ScopeProblem"/>), over the right's own value, else
    /// its family's, else Engine-managed. Engine-managed and Monitor only both write: Monitor only still records the period, it only decides
    /// nothing (W5) and plans no instruction Task (the engine).
    /// </summary>
    internal static string? ScopeProblem(long? rightScope, long? familyScope) =>
        IpRenewalDecisionRules.ScopeProblem(rightScope, familyScope);

    /// <summary>The refusal code for a payload W3 cannot write, or null.</summary>
    internal static string? ShapeProblem(IpRenewalPeriod period)
    {
        if (period.DesignItemKey is not null || period.DesignItemId is not null)
            return DesignItemUnsupportedCode;
        if (period.PeriodNumber is < 1 or > IpRenewalRowId.MaxPeriod)
            return PayloadInvalidCode;
        if (period.ThroughPeriodNumber is { } through && (through < period.PeriodNumber || through > IpRenewalRowId.MaxPeriod))
            return PayloadInvalidCode;
        if (period.BasisDateKind is { } kind && !BasisKinds.ContainsKey(kind))
            return PayloadInvalidCode;
        // uac-r2 pass 1 known limit (fixed): a value longer than its column would fail the transaction every time, a retryable fault that
        // never clears. It is refused (final) instead.
        if (period.RuleKey.Length > RuleRefMaxLength || RuleVersionText(period.RuleVersion).Length > RuleVersionMaxLength)
            return PayloadInvalidCode;
        return null;
    }

    /// <summary>The period each computed row id of the right encodes (periods 1 to <see cref="IpRenewalRowId.MaxPeriod"/>).</summary>
    internal static IReadOnlyDictionary<Guid, int> PeriodsById(Guid rightId, Guid? designItemId) =>
        IpRenewalPeriodIds.PeriodsById(rightId, designItemId);

    /// <summary>Whether someone other than the application changed <paramref name="row"/> last.</summary>
    internal static bool TouchedByOthers(IpRenewalRow row, Guid me) => row.ModifiedBy != me || row.ModifiedOnBehalfBy is not null;

    /// <summary>The rule version as stored (<c>sprk_engineruleversion</c>).</summary>
    internal static string RuleVersionText(int version) => version.ToString(CultureInfo.InvariantCulture);

    /// <summary>Whether the stored engine-only values of <paramref name="row"/> are the engine's.</summary>
    internal static bool EngineValuesMatch(IpRenewalRow row, IpRenewalPeriod period) =>
        row.RightId == period.RightId
        && row.DesignItemId == period.DesignItemId
        && row.PeriodNumber == period.PeriodNumber
        && row.PeriodsCovered == period.PeriodsCovered
        && row.BasisDate == period.BasisDate
        && row.BasisKind == BasisKindOf(period.BasisDateKind)
        && row.DueDate == period.DueDate
        && row.GraceEnd == period.GraceEnd
        && row.InstructionDeadline == period.InstructionDeadline
        && string.Equals(row.EngineRuleRef, period.RuleKey, StringComparison.Ordinal)
        && string.Equals(row.EngineRuleVersion, RuleVersionText(period.RuleVersion), StringComparison.Ordinal);

    /// <summary>
    /// The office zone an OPEN <paramref name="row"/> holds after <paramref name="period"/> (task 064h; engine task 405w, uac-r2 2026-12-22). A
    /// recorded, not payable or cancelled row is history and is never rewritten for a zone.
    /// <list type="bullet">
    /// <item>The engine sends none: the stored zone stays. A late send of an old run, or a release without the office, never blanks a row.</item>
    /// <item>Undecided: the engine's zone.</item>
    /// <item>Decided: the engine's zone only where the row has no confirmed one (<see cref="IpOfficeLocalDate.HasConfirmedZone"/>); a confirmed
    /// zone is never replaced under a person's decision.</item>
    /// <item>Decided to abandon: never written.</item>
    /// </list>
    /// </summary>
    internal static string? OfficeZoneAfter(IpRenewalRow row, IpRenewalPeriod period)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(period);
        if (period.OfficeZoneId is not { } sent || IsCurrentlyAbandoned(row))
            return row.OfficeZoneId;
        return row.Decision is null || !IpOfficeLocalDate.HasConfirmedZone(row.OfficeZoneId) ? sent : row.OfficeZoneId;
    }

    /// <summary>Whether an OPEN <paramref name="row"/> already holds everything <paramref name="period"/> would write to it. THE comparison that tells a re-send
    /// from an update.</summary>
    internal static bool HoldsWhatIsSent(IpRenewalRow row, IpRenewalPeriod period) =>
        EngineValuesMatch(row, period) && string.Equals(OfficeZoneAfter(row, period), row.OfficeZoneId, StringComparison.Ordinal);

    /// <summary>
    /// The W3 decision for <paramref name="period"/>, given the row at its id (if any) and the right's judged history, which holds that row when it
    /// counts. Both come from one read, as the application (<paramref name="me"/>). Shape is checked first (<see cref="ShapeProblem"/>), then the
    /// history.
    /// </summary>
    internal static IpRenewalDecision Decide(IpRenewalPeriod period, Guid me, IpRenewalRow? atId, IpRenewalJudgedHistory<IpRenewalRow> judged)
    {
        ArgumentNullException.ThrowIfNull(period);
        ArgumentNullException.ThrowIfNull(judged);
        if (ShapeProblem(period) is { } shape)
            return new IpRenewalDecision(IpRenewalDecisionKind.Refuse, shape);
        if (judged is not IpRenewalJudgedHistory<IpRenewalRow>.Readable history)
            return new IpRenewalDecision(IpRenewalDecisionKind.Refuse, HistoryUnreadableCode);

        var series = history.Series(period.DesignItemId);

        // The row at the period's id: one that counts, or refused (a person's). Its stored values never refuse the engine's open period.
        if (atId is not null)
        {
            if (series.All(t => t.Row.Id != atId.Id))
                return new IpRenewalDecision(IpRenewalDecisionKind.Refuse, IdForeignCode);

            var matches = EngineValuesMatch(atId, period);
            var skipped = IpRenewalHistory.IsSkipped(atId, history.SkippedThroughPeriod);
            if (IpFactCodes.IsOpenOutcome(atId.Outcome) && !skipped)
            {
                return HoldsWhatIsSent(atId, period)
                    ? new IpRenewalDecision(IpRenewalDecisionKind.AlreadyWritten, AlreadyWrittenCode)
                    : new IpRenewalDecision(IpRenewalDecisionKind.Update, UpdatedCode,
                        Restored: TouchedByOthers(atId, me) && (!matches || IpOfficeLocalDate.HasConfirmedZone(atId.OfficeZoneId)), ZoneOnly: matches);
            }

            // Not open (recorded, not payable, cancelled, or left behind by a reinstatement): history stays. The same values are a re-send; other
            // values are refused. A row that is not recorded (contract 1.3.0) makes a re-send of it the engine re-planning a dead period: said.
            // An abandoned one can be opened again by the standing hand-off: whether it would then be updated is judged as for an open, undecided row.
            var updatedOnceOpen = atId.Outcome == IpFactCodes.OutcomeAbandoned && !skipped && !HoldsWhatIsSent(atId with { Outcome = null, Decision = null }, period);
            if (matches)
            {
                return new IpRenewalDecision(IpRenewalDecisionKind.AlreadyWritten, AlreadyWrittenCode,
                    ClosedReplanned: !IpFactCodes.IsRecordedOutcome(atId.Outcome), SkippedOpen: skipped && IpFactCodes.IsOpenOutcome(atId.Outcome),
                    UpdatedOnceOpen: updatedOnceOpen);
            }

            return new IpRenewalDecision(IpRenewalDecisionKind.Refuse,
                IpFactCodes.IsRecordedOutcome(atId.Outcome) ? PeriodRecordedCode : PeriodNotOpenCode, UpdatedOnceOpen: updatedOnceOpen);
        }

        // No row at the id: the invariant over the rows that count. The fact document is built from the same judgement, so the engine plans from
        // what W3 enforces.
        if (IpRenewalHistory.LastRecordedPeriod(history, period.DesignItemId) is { } last && period.PeriodNumber <= last)
            return new IpRenewalDecision(IpRenewalDecisionKind.Refuse, PeriodRecordedCode);

        // Task 064a (owner 2026-12-19, rules-engine reply (c)): nothing follows an abandoned period, or one that was not paid. Judged on the rows that count
        // and (task 064g, D-21a) on each one's CURRENT decision. A period a reinstatement left behind is closed history and blocks nothing.
        if (series.Any(t => t.Period < period.PeriodNumber && (IsCurrentlyAbandoned(t.Row) || t.Row.Outcome == IpFactCodes.OutcomeNotPaid)
                            && !IpRenewalHistory.IsSkipped(t.Row, history.SkippedThroughPeriod)))
            return new IpRenewalDecision(IpRenewalDecisionKind.Refuse, AfterAbandonCode);

        // One open period. The period a reinstatement counts as lapsed is not open (IpRenewalHistory.OpenPeriod), but no new row is made at or below
        // it: that row would not count as open either.
        if (IpRenewalHistory.OpenPeriod(history, period.DesignItemId) is not null || period.PeriodNumber <= history.SkippedThroughPeriod)
            return new IpRenewalDecision(IpRenewalDecisionKind.Refuse, PeriodNotOpenCode);

        return new IpRenewalDecision(IpRenewalDecisionKind.Create, WrittenCode);
    }

    /// <summary>Task 064g: whether a row's current decision is an Abandon: EITHER signal, decision Abandon or outcome Abandoned, as W5's
    /// <see cref="IpRenewalDecisionRules.IsAbandoned"/> (uac-r2 review 1 of 064g-1, K2: fail closed on a natively edited row). A reversed Abandon
    /// is not: W5 clears the outcome when a decision leaves Abandon.</summary>
    internal static bool IsCurrentlyAbandoned(IpRenewalRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Decision == IpRenewalDecisionRules.DecisionAbandon || row.Outcome == IpFactCodes.OutcomeAbandoned;
    }

    /// <summary>
    /// Whether an AlreadyWritten re-send must re-assert the right's <c>sprk_nextrenewaldate</c> (uac-r2 pass 1 F3): only for the OPEN row at
    /// the id (the current period; a recorded row's re-send must not move the right back to an older date), only when the engine gives a date
    /// and the period is not paid by another channel (its date is past; task 064's completion raise moves the series on), and only when the
    /// stored date differs. A row a reinstatement left behind (<see cref="IpRenewalHistory.IsSkipped"/> with <paramref name="skippedThroughPeriod"/>)
    /// is not the current period, whatever its outcome: never.
    /// </summary>
    internal static bool RightDateToRestore(
        IpRenewalPeriod period, IpRenewalRow? atId, DateOnly? storedNextRenewalDate, int? skippedThroughPeriod) =>
        atId is not null && IpFactCodes.IsOpenOutcome(atId.Outcome) && !IpRenewalHistory.IsSkipped(atId, skippedThroughPeriod)
        && !period.PaidOtherChannel && period.NextRenewalDate is { } next && storedNextRenewalDate != next;

    /// <summary>
    /// The title an update of the OPEN <paramref name="row"/> writes with <paramref name="period"/> (issue #4860), or null when the title is not
    /// written. It follows only a change of the period number or the periods covered, and only while the stored title is exactly (ordinal, nothing
    /// trimmed) the one W3 gives for the row's STORED number and count: a title a person changed stays. The table has no column for the period
    /// kind, so the stored title is compared with <paramref name="period"/>'s kind; after a change of kind it does not match and stays.
    /// </summary>
    internal static string? NameFollowing(IpRenewalRow row, IpRenewalPeriod period)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(period);
        if (row.PeriodNumber is not { } number || row.PeriodsCovered is not { } covered
            || (number == period.PeriodNumber && covered == period.PeriodsCovered))
        {
            return null;
        }

        return string.Equals(row.Name, NameOf(period.PeriodKind, number, covered), StringComparison.Ordinal) ? NameOf(period) : null;
    }

    /// <summary>The readable title W3 gives a row (<c>sprk_name</c>): "Year 4", "Year 4-6", "Term 2", "Maintenance 3", "Period 5".</summary>
    internal static string NameOf(IpRenewalPeriod period) => NameOf(period.PeriodKind, period.PeriodNumber, period.PeriodsCovered);

    private static string NameOf(ParametersCyclePeriodKind? kind, int periodNumber, int periodsCovered)
    {
        var word = kind switch
        {
            ParametersCyclePeriodKind.Annuity => "Year",
            ParametersCyclePeriodKind.RenewalTerm => "Term",
            ParametersCyclePeriodKind.Maintenance => "Maintenance",
            _ => "Period",
        };
        var number = periodsCovered > 1
            ? $"{periodNumber.ToString(CultureInfo.InvariantCulture)}-{(periodNumber + periodsCovered - 1).ToString(CultureInfo.InvariantCulture)}"
            : periodNumber.ToString(CultureInfo.InvariantCulture);
        return $"{word} {number}";
    }
}
