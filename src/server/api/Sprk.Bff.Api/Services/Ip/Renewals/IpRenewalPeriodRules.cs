using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Model;

namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>The stored values of one <c>sprk_iprenewal</c> row that W3 judges. Read as the application; choices hold the stored option value.</summary>
internal sealed record IpRenewalRow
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
    public DateOnly? BasisDate { get; init; }
    public long? BasisKind { get; init; }
    public DateOnly? DueDate { get; init; }
    public DateOnly? GraceEnd { get; init; }
    public DateOnly? InstructionDeadline { get; init; }
    public string? EngineRuleRef { get; init; }
    public string? EngineRuleVersion { get; init; }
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
internal sealed record IpRenewalDecision(IpRenewalDecisionKind Kind, string Code, bool Restored = false);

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
/// period number never moves it. An application row at no W3 id (onboarding's import writer, task 070) has only its stored period as
/// evidence, and that is used.</item>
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

    /// <summary>The right does not exist, is not active, or is not an IP right (one generic answer).</summary>
    internal const string RightUnavailableCode = "ip_renewal.right_unavailable";

    /// <summary>The resolver gave no owner for the row.</summary>
    internal const string OwnerUnresolvedCode = "ip_renewal.owner_unresolved";

    /// <summary>Retryable: another write of the right's renewals holds the lease.</summary>
    internal const string BusyCode = "ip_renewal.busy";

    /// <summary>Retryable: a read or write faulted (or the lease store could not be reached).</summary>
    internal const string UnavailableCode = "ip_renewal.unavailable";

    /// <summary>Warning on an Update: the row had been touched by someone other than the application, and W3 restored the engine's values.</summary>
    internal const string EngineValueRestoredCode = "ip_renewal.engine_value_restored";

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

    /// <summary>Whether the application wrote <paramref name="row"/>: created by <paramref name="me"/>, not on anyone's behalf.</summary>
    internal static bool WrittenByApplication(IpRenewalRow row, Guid me) =>
        me != Guid.Empty && row.CreatedBy == me && row.CreatedOnBehalfBy is null;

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
    /// The last recorded period of the trusted rows: the highest last period a recorded row covers (period + covered − 1). The same count as
    /// the fact read model's <c>lastRecordedPeriod</c> (<see cref="IpFactCodes.LastPeriodCovered"/>).
    /// </summary>
    internal static int? LastRecordedPeriod(IEnumerable<(int Period, IpRenewalRow Row)> trusted) =>
        trusted.Where(t => IpFactCodes.IsRecordedOutcome(t.Row.Outcome))
            .Select(t => (int?)IpFactCodes.LastPeriodCovered(t.Period, t.Row.PeriodsCovered))
            .Max();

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
                return matches
                    ? new IpRenewalDecision(IpRenewalDecisionKind.AlreadyWritten, AlreadyWrittenCode)
                    : new IpRenewalDecision(IpRenewalDecisionKind.Update, UpdatedCode, Restored: TouchedByOthers(atId, me));
            }

            // Not open (recorded, not payable, cancelled): history stays. The same values are a re-send; other values are refused.
            if (matches)
                return new IpRenewalDecision(IpRenewalDecisionKind.AlreadyWritten, AlreadyWrittenCode);
            return new IpRenewalDecision(IpRenewalDecisionKind.Refuse,
                IpFactCodes.IsRecordedOutcome(atId.Outcome) ? PeriodRecordedCode : PeriodNotOpenCode);
        }

        // No row at the id: the invariant over the right's trusted rows (the application's), each at its trusted period.
        var byId = PeriodsById(period.RightId, period.DesignItemId);
        var trusted = rightRows
            .Where(r => r.Id != id && WrittenByApplication(r, me) && r.DesignItemId == period.DesignItemId)
            .Select(r => byId.TryGetValue(r.Id, out var p) ? (Period: (int?)p, Row: r) : (Period: r.PeriodNumber, Row: r))
            .Where(t => t.Period is not null)
            .Select(t => (Period: t.Period!.Value, t.Row))
            .ToList();

        if (LastRecordedPeriod(trusted) is { } last && period.PeriodNumber <= last)
            return new IpRenewalDecision(IpRenewalDecisionKind.Refuse, PeriodRecordedCode);
        if (trusted.Any(t => IpFactCodes.IsOpenOutcome(t.Row.Outcome)))
            return new IpRenewalDecision(IpRenewalDecisionKind.Refuse, PeriodNotOpenCode);

        return new IpRenewalDecision(IpRenewalDecisionKind.Create, WrittenCode);
    }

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
