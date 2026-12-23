using System.Globalization;
using System.Security.Cryptography;
using System.Text;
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
/// touched the row since W3 wrote it (the update then restores the engine's values, <see cref="IpRenewalPeriodRules.EngineValueRestoredCode"/>).</summary>
/// <remarks><c>ClosedReplanned</c>: an <see cref="IpRenewalDecisionKind.AlreadyWritten"/> for a period whose row is not payable or
/// cancelled (not recorded, contract 1.3.0 §3.4 step 5): the engine re-planned a dead period, which W3 never reopens (Warning
/// <see cref="IpRenewalPeriodRules.ClosedPeriodReplannedCode"/>).</remarks>
internal sealed record IpRenewalDecision(IpRenewalDecisionKind Kind, string Code, bool Restored = false, bool ClosedReplanned = false);

/// <summary>
/// spaarke-ip-module-r1 task 063 (slice 063a): the pure rules of W3, the one-open-period invariant and the row identity. No I/O.
/// </summary>
/// <remarks>
/// <para><b>What the checks trust</b> (uac-r2 binding addition (a), 2026-12-17). Users hold native Write on <c>sprk_iprenewal</c>, so a stored
/// period number, due date or other engine-only value may have been edited in Dataverse. The checks therefore key on what W3 can verify:</para>
/// <list type="bullet">
/// <item>The row identity is the deterministic id of (right, design item, period) (<see cref="RowIdOf"/>), never the stored period number.</item>
/// <item>A row counts only when the application wrote it (<c>createdby</c> = the BFF identity, <c>createdonbehalfby</c> empty). Rows a person
/// created natively are ignored by the invariant; one at the period's id is refused (<see cref="IdForeignCode"/>), never adopted.</item>
/// <item>The period of a W3 row is the one its id encodes (ids of periods 1 to <see cref="MaxPeriod"/> are recomputed), so a user-edited
/// period number never moves it. An application row at no W3 id (onboarding's import writer, task 070, or a W3 row re-pointed from
/// another right) is ignored: its stored period is user-editable, so it is no evidence until task 070 gives import rows a discriminator users
/// cannot edit (#4395; <see cref="IpRenewalHistory"/>).</item>
/// <item>A W3 row at the period's id whose stored engine values differ from the engine's is overwritten (Updated), never a reason to refuse
/// (addition (b)). Only a recorded row at the id is left as it is (history is not rewritten).</item>
/// </list>
/// <para><b>Known limit.</b> A recorded row's span is its stored <c>sprk_periodscovered</c>: no other evidence of a block payment exists. A
/// native edit of that column on a recorded row moves <c>lastRecordedPeriod</c> (task-063-notes.md, 063a known limits).</para>
/// </remarks>
internal static class IpRenewalPeriodRules
{
    /// <summary>The highest period number the table takes (<c>sprk_periodnumber</c>, 1 to 200).</summary>
    internal const int MaxPeriod = 200;

    internal const string WrittenCode = "ip_renewal.written";
    internal const string UpdatedCode = "ip_renewal.updated";
    internal const string AlreadyWrittenCode = "ip_renewal.already_written";

    /// <summary>The engine's period is at or below the last recorded period (no rewriting history).</summary>
    internal const string PeriodRecordedCode = "ip_renewal.period_recorded";

    /// <summary>Another period of the right is still open (the existing user-path code, one spelling).</summary>
    internal const string PeriodNotOpenCode = IpRefusalCodes.RenewalPeriodNotOpen;

    /// <summary>A row the application did not write holds the period's id: never adopted.</summary>
    internal const string IdForeignCode = "ip_renewal.id_foreign";

    /// <summary>The intent names a design item; until rules task 405 resolves its key to an id, W3 takes none.</summary>
    internal const string DesignItemUnsupportedCode = "ip_renewal.design_item_unsupported";

    /// <summary>A value W3 cannot write (a period out of range, a through period below it, an unknown basis kind).</summary>
    internal const string PayloadInvalidCode = "ip_renewal.payload_invalid";

    /// <summary>Final (task 064h): the right's resolved provider scope is Off, so no period is written. W5's code, one spelling
    /// (<see cref="IpRenewalDecisionRules.ScopeOffCode"/>).</summary>
    internal const string ScopeOffCode = IpRenewalDecisionRules.ScopeOffCode;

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

    /// <summary>Final: the row state handed to the write is another period's row, so nothing can be compared. Nothing was read or written.</summary>
    internal const string RowStateMismatchCode = "ip_renewal.row_state_mismatch";

    /// <summary>Retryable (task 064a, uac-r2 U6): the row is not, or is no longer, in the state read before it (W3: it appeared, went or moved after
    /// the caller's <see cref="IpRenewalRowState"/>, or a create met a row at its id; W3 and W5: a version-conditional update met another version);
    /// the retry reads and judges the row again. An update wrote nothing. W3 can't tell whether its own create landed: a create whose answer was
    /// lost may be stored, with the right's next renewal date.</summary>
    internal const string ChangedCode = "ip_renewal.changed";

    /// <summary>Retryable (task 064a, condition 2): W3 wrote the period, but W5's standing path for it was Unavailable. The engine's re-send
    /// runs the hand-off again, which finds the keyed record (if written) and finishes the row.</summary>
    internal const string StandingPendingCode = "ip_renewal.standing_pending";

    /// <summary>Final (task 064a, owner 2026-12-19): a period after a period whose CURRENT decision is an Abandon (ABANDON or DO_NOT_RENEW) is
    /// never written. The engine plans nothing after it; this is the backstop. Task 064g (D-21a): judged on the prior period's current decision,
    /// not on any past Abandon: a reversed Abandon (now Pay or Hold) no longer blocks the next period. A row with no decision falls back to its
    /// outcome Abandoned (fail closed).</summary>
    internal const string AfterAbandonCode = "ip_renewal.after_abandon";

    /// <summary>Warning on an Update: the row had been touched by someone other than the application, and W3 restored the engine's values.</summary>
    internal const string EngineValueRestoredCode = "ip_renewal.engine_value_restored";

    /// <summary>
    /// Warning on an AlreadyWritten: the engine re-planned a period whose row at the id is not payable or cancelled. Contract 1.3.0 counts only
    /// paid, paid by another channel and abandoned as recorded (§3.4 step 5; §2.4 raises nothing for not payable or cancelled), so the dead row
    /// is not history and W3 does not reopen it: without this Warning the engine would get AlreadyWritten for it forever, silently.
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
    /// Task 064h: <see cref="ScopeOffCode"/> when the right's provider scope resolves to Off, else null. The scope is resolved by THE one helper,
    /// as W5 does (<see cref="IpFactCodes.ResolveRenewalScope"/>): the right's own value, else its family's, else Engine-managed; an unknown
    /// value counts as Off (fail closed). Engine-managed and Monitor only both write: Monitor only still records the period, it only decides
    /// nothing (W5) and plans no instruction Task (the engine).
    /// </summary>
    internal static string? ScopeProblem(long? rightScope, long? familyScope) =>
        IpFactCodes.ResolveRenewalScope(rightScope, familyScope) == IpFactCodes.RenewalScopeOff ? ScopeOffCode : null;

    /// <summary>The refusal code for a payload W3 cannot write, or null.</summary>
    internal static string? ShapeProblem(IpRenewalPeriod period)
    {
        if (period.DesignItemKey is not null || period.DesignItemId is not null)
            return DesignItemUnsupportedCode;
        if (period.PeriodNumber is < 1 or > MaxPeriod)
            return PayloadInvalidCode;
        if (period.ThroughPeriodNumber is { } through && (through < period.PeriodNumber || through > MaxPeriod))
            return PayloadInvalidCode;
        if (period.BasisDateKind is { } kind && !BasisKinds.ContainsKey(kind))
            return PayloadInvalidCode;
        // uac-r2 pass 1 known limit (fixed): a value longer than its column would fail the transaction every time, a retryable fault that
        // never clears. It is refused (final) instead.
        if (period.RuleKey.Length > RuleRefMaxLength || RuleVersionText(period.RuleVersion).Length > RuleVersionMaxLength)
            return PayloadInvalidCode;
        return null;
    }

    /// <summary>
    /// The row id of (right, design item, period): derived, so every delivery of the same period names the same row (version 8, RFC 9562; the
    /// creating-Action writer's derivation, under its own namespace text). Created with Create, never upserted.
    /// </summary>
    internal static Guid RowIdOf(Guid rightId, Guid? designItemId, int periodNumber)
    {
        var design = designItemId is { } d ? d.ToString("D") : "-";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(
            $"ip-renewal-period|{rightId:D}|{design}|{periodNumber.ToString(CultureInfo.InvariantCulture)}"));
        var bytes = hash[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }

    /// <summary>The period each W3 row id of the right encodes (periods 1 to <see cref="MaxPeriod"/>).</summary>
    internal static IReadOnlyDictionary<Guid, int> PeriodsById(Guid rightId, Guid? designItemId) =>
        Enumerable.Range(1, MaxPeriod).ToDictionary(p => RowIdOf(rightId, designItemId, p), p => p);

    /// <summary>Whether the application wrote <paramref name="row"/>: created by <paramref name="me"/>, not on anyone's behalf (the shared
    /// judgement, <see cref="IpRenewalHistory.CreatedByApplication"/>).</summary>
    internal static bool WrittenByApplication(IpRenewalRow row, Guid me) => IpRenewalHistory.CreatedByApplication(row, me);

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
    /// Task 064h: whether the stored office zone of <paramref name="row"/> is the engine's. Judged for an OPEN row only (<see cref="Decide"/>): a
    /// row that is open and matches in everything else but the zone is Updated (so a row written before the column existed is filled in when the
    /// engine resolves its zone); a recorded, not payable or cancelled row is history and is never rewritten for a zone.
    /// </summary>
    internal static bool OfficeZoneMatches(IpRenewalRow row, IpRenewalPeriod period) =>
        string.Equals(row.OfficeZoneId ?? "", period.OfficeZoneId ?? "", StringComparison.Ordinal);

    /// <summary>
    /// The last recorded period of the trusted rows: the highest last period a recorded row covers (period + covered − 1). The fact read
    /// model's <c>lastRecordedPeriod</c> is the same call (<see cref="IpRenewalHistory.LastRecordedPeriod{T}"/>).
    /// </summary>
    internal static int? LastRecordedPeriod(IEnumerable<(int Period, IpRenewalRow Row)> trusted) => IpRenewalHistory.LastRecordedPeriod(trusted);

    /// <summary>
    /// The W3 decision for <paramref name="period"/>, given the row at its id (if any) and the right's other rows, read as the application by
    /// <paramref name="me"/>. Shape is checked first (<see cref="ShapeProblem"/>).
    /// </summary>
    internal static IpRenewalDecision Decide(IpRenewalPeriod period, Guid me, IpRenewalRow? atId, IReadOnlyList<IpRenewalRow> rightRows)
    {
        ArgumentNullException.ThrowIfNull(period);
        ArgumentNullException.ThrowIfNull(rightRows);
        if (ShapeProblem(period) is { } shape)
            return new IpRenewalDecision(IpRenewalDecisionKind.Refuse, shape);

        var id = RowIdOf(period.RightId, period.DesignItemId, period.PeriodNumber);

        // The row at the period's id: W3's own, or refused. Its stored values never refuse the engine's open period.
        if (atId is not null)
        {
            if (!WrittenByApplication(atId, me))
                return new IpRenewalDecision(IpRenewalDecisionKind.Refuse, IdForeignCode);

            var matches = EngineValuesMatch(atId, period);
            if (IpFactCodes.IsOpenOutcome(atId.Outcome))
            {
                return matches && OfficeZoneMatches(atId, period)
                    ? new IpRenewalDecision(IpRenewalDecisionKind.AlreadyWritten, AlreadyWrittenCode)
                    : new IpRenewalDecision(IpRenewalDecisionKind.Update, UpdatedCode, Restored: TouchedByOthers(atId, me));
            }

            // Not open (recorded, not payable, cancelled): history stays. The same values are a re-send; other values are refused. A not
            // payable or cancelled row is not recorded (contract 1.3.0), so a re-send of it is the engine re-planning a dead period: said.
            if (matches)
            {
                return new IpRenewalDecision(IpRenewalDecisionKind.AlreadyWritten, AlreadyWrittenCode,
                    ClosedReplanned: !IpFactCodes.IsRecordedOutcome(atId.Outcome));
            }

            return new IpRenewalDecision(IpRenewalDecisionKind.Refuse,
                IpFactCodes.IsRecordedOutcome(atId.Outcome) ? PeriodRecordedCode : PeriodNotOpenCode);
        }

        // No row at the id: the invariant over the right's trusted rows (the application's), each at its trusted period. The fact read model
        // judges the same history with the same helper (uac-r2 pass 1 F2), so the engine plans from what W3 enforces.
        var trusted = IpRenewalHistory.Trusted(
            rightRows.Where(r => r.Id != id && r.DesignItemId == period.DesignItemId), period.RightId, period.DesignItemId, me);

        if (LastRecordedPeriod(trusted) is { } last && period.PeriodNumber <= last)
            return new IpRenewalDecision(IpRenewalDecisionKind.Refuse, PeriodRecordedCode);

        // Task 064a (owner 2026-12-19, rules-engine reply (c)): nothing follows an abandoned period. Judged on the trusted rows only, at the
        // period their W3 id encodes, and (task 064g, D-21a) on each one's CURRENT decision.
        if (trusted.Any(t => t.Period < period.PeriodNumber && IsCurrentlyAbandoned(t.Row)))
            return new IpRenewalDecision(IpRenewalDecisionKind.Refuse, AfterAbandonCode);
        if (trusted.Any(t => IpFactCodes.IsOpenOutcome(t.Row.Outcome)))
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
    /// stored date differs.
    /// </summary>
    internal static bool RightDateToRestore(IpRenewalPeriod period, IpRenewalRow? atId, DateOnly? storedNextRenewalDate) =>
        atId is not null && IpFactCodes.IsOpenOutcome(atId.Outcome) && !period.PaidOtherChannel
        && period.NextRenewalDate is { } next && storedNextRenewalDate != next;

    /// <summary>The readable title W3 gives a new row (<c>sprk_name</c>): "Year 4", "Term 2", "Maintenance 3", "Period 5".</summary>
    internal static string NameOf(IpRenewalPeriod period)
    {
        var word = period.PeriodKind switch
        {
            ParametersCyclePeriodKind.Annuity => "Year",
            ParametersCyclePeriodKind.RenewalTerm => "Term",
            ParametersCyclePeriodKind.Maintenance => "Maintenance",
            _ => "Period",
        };
        var number = period.PeriodsCovered > 1
            ? $"{period.PeriodNumber.ToString(CultureInfo.InvariantCulture)}-{period.ThroughPeriodNumber!.Value.ToString(CultureInfo.InvariantCulture)}"
            : period.PeriodNumber.ToString(CultureInfo.InvariantCulture);
        return $"{word} {number}";
    }
}
