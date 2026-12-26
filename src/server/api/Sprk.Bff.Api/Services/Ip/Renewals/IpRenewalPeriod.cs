using NodaTime;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>
/// spaarke-ip-module-r1 task 063 (contract §3.3, W3 <c>WriteIpRenewalPeriod</c>): the one period the rules engine asks the IP module to write.
/// Every value comes from the engine's own <see cref="RaiseRenewalIntent"/> and its run (uac-r2 ruling 2b); nothing comes from a request.
/// </summary>
/// <remarks>
/// <para><b>One way to build it.</b> The constructor is private and <see cref="FromIntent"/> is the only factory. It is a sealed class, not a
/// record, so no compiler-made copy constructor or <c>with</c> clone exists. <c>IpRenewalPeriodWriterCallerGuardTests</c> pins who calls the
/// factory and who calls <see cref="IpRenewalPeriodWriter.WriteAsync"/>; both lists land empty, and rules task 405's executor method adds
/// itself under uac-r2 review (never <c>InteractiveRulesService.CommitAsync</c>).</para>
/// <para><b>No Task intent ids.</b> The renewal's Tasks are the engine's own CreateTask intents (owner decision 2026-12-17); W3 neither writes
/// nor links them.</para>
/// </remarks>
internal sealed class IpRenewalPeriod
{
    private IpRenewalPeriod()
    {
    }

    /// <summary>The right the period belongs to (the engine run's right).</summary>
    public Guid RightId { get; private init; }

    /// <summary>The design item of a per-design renewal. Always null until rules task 405 resolves the intent's design item key to an id.</summary>
    public Guid? DesignItemId { get; private init; }

    /// <summary>The intent's design item key as the engine gave it. W3 refuses a non-null key (<c>ip_renewal.design_item_unsupported</c>).</summary>
    public string? DesignItemKey { get; private init; }

    /// <summary>The period number (annuity year or renewal term). For a block of terms, its first term.</summary>
    public int PeriodNumber { get; private init; }

    /// <summary>The last term a block pays, when it pays several; null for one term.</summary>
    public int? ThroughPeriodNumber { get; private init; }

    /// <summary>The W3 period kind. The table has no column for it: it names the row only.</summary>
    public ParametersCyclePeriodKind? PeriodKind { get; private init; }

    /// <summary>The date the period is counted from.</summary>
    public DateOnly BasisDate { get; private init; }

    /// <summary>The W3 <c>basisDateKind</c> code (FILING, GRANT, REGISTRATION, IR_DATE, EXPIRY), or null.</summary>
    public string? BasisDateKind { get; private init; }

    /// <summary>The (rolled) due date.</summary>
    public DateOnly DueDate { get; private init; }

    /// <summary>The last day of the grace period, when there is one.</summary>
    public DateOnly? GraceEnd { get; private init; }

    /// <summary>The instruction deadline, when the rule sets one.</summary>
    public DateOnly? InstructionDeadline { get; private init; }

    /// <summary>The right's next renewal date (the engine sets it to the due date). Null: the right's date is left as it is.</summary>
    public DateOnly? NextRenewalDate { get; private init; }

    /// <summary>The period falls before the renewal service start: W3 records it at once as paid by another channel (contract 1.2.0).</summary>
    public bool PaidOtherChannel { get; private init; }

    /// <summary>The engine rule key (<c>sprk_engineruleref</c>).</summary>
    public string RuleKey { get; private init; } = "";

    /// <summary>The engine rule version (<c>sprk_engineruleversion</c>).</summary>
    public int RuleVersion { get; private init; }

    /// <summary>
    /// Task 064h: the IANA time zone id of the office whose calendar the engine planned the period on (<c>sprk_officetimezone</c>), as the
    /// rules engine resolved it from trusted release data; trimmed. Null: the release has no calendar for the office, and W5 then never closes
    /// a move away from Abandon on the lapse date (<c>ip_renewal.lapse_date_no_zone</c>, counted). Not validated as IANA here: an invalid id is
    /// no zone to <see cref="IpOfficeLocalDate"/>.
    /// </summary>
    public string? OfficeZoneId { get; private init; }

    /// <summary>The release the plan was evaluated under. Logged; the table has no column for it.</summary>
    public string ReleaseId { get; private init; } = "";

    /// <summary>The engine run. Logged; the table has no column for it.</summary>
    public Guid RunId { get; private init; }

    /// <summary>The engine's intent id. Logged; not stored (the row id is the idempotency key, see <see cref="IpRenewalRowId.RowIdOf"/>).</summary>
    public string IdempotencyKey { get; private init; } = "";

    /// <summary>How many periods the one payment covers: <c>through − period + 1</c>, or 1.</summary>
    public int PeriodsCovered => ThroughPeriodNumber is { } through && through >= PeriodNumber ? through - PeriodNumber + 1 : 1;

    /// <summary>
    /// THE factory: the period the engine's <paramref name="intent"/> raises for <paramref name="rightId"/>, stamped with the run's
    /// <paramref name="releaseId"/> and <paramref name="runId"/>. Only rules task 405's executor may call it (pinned).
    /// </summary>
    /// <param name="officeZoneId">Task 064h: the office's IANA zone id from the engine's trusted release data, or null when the release has no
    /// calendar for the office. Stored trimmed (<see cref="IpRenewalPeriodRules.OfficeZoneOf"/>): blank, or longer than the column, is null.</param>
    internal static IpRenewalPeriod FromIntent(RaiseRenewalIntent intent, Guid rightId, string releaseId, Guid runId, string? officeZoneId)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentException.ThrowIfNullOrWhiteSpace(releaseId);
        if (rightId == Guid.Empty)
            throw new ArgumentException("The right is required.", nameof(rightId));
        if (runId == Guid.Empty)
            throw new ArgumentException("The run is required.", nameof(runId));

        return new IpRenewalPeriod
        {
            RightId = rightId,
            DesignItemId = null,
            DesignItemKey = intent.DesignItem,
            PeriodNumber = intent.PeriodNumber,
            ThroughPeriodNumber = intent.ThroughPeriodNumber,
            PeriodKind = intent.PeriodKind,
            BasisDate = DateOf(intent.BasisDate),
            BasisDateKind = intent.BasisDateKind,
            DueDate = DateOf(intent.DueDate),
            GraceEnd = intent.GraceEnd is { } grace ? DateOf(grace) : null,
            InstructionDeadline = intent.InstructionDeadline is { } deadline ? DateOf(deadline) : null,
            NextRenewalDate = intent.NextRenewalDate is { } next ? DateOf(next) : null,
            PaidOtherChannel = intent.PaidOtherChannel == true,
            RuleKey = intent.Rule.RuleKey,
            RuleVersion = intent.Rule.Version,
            OfficeZoneId = IpRenewalPeriodRules.OfficeZoneOf(officeZoneId),
            ReleaseId = releaseId,
            RunId = runId,
            IdempotencyKey = intent.IntentId,
        };
    }

    private static DateOnly DateOf(LocalDate date) => new(date.Year, date.Month, date.Day);
}
