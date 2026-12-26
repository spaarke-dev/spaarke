using System.Globalization;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Plans;

namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 405b: which engine Task is a renewal period's due or grace Task, and for which period. The one reading of the member
/// keys <c>CycleScheduleEvaluator</c> plans, <c>period:{n}/due</c> and <c>period:{n}/grace</c>; <c>period:{n}/instruction</c> is not one (it asks
/// for a decision, never says a period was paid). Part 2 also reads the period's own key, <c>period:{n}</c> (its claim row), and any of its three
/// Tasks, for the completion intake.
/// </summary>
/// <remarks>
/// <para><b>Trust.</b> A member key is only as good as what binds it. A caller that acts on the period (the close, IP's Task confirmation) asks
/// <c>EngineTaskOrigin</c> first, so the key is the one the Task's intent key was computed from. <see cref="IsDueOrGraceTask"/> reads the stamps
/// alone; its one caller only ever refuses (<see cref="RenewalTaskCloseGuard"/>).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>ClosureRelease.CycleLoneRule</c> parses the same keys for a rule's
/// close mode, and gives no period. (2) Extension: it needs the rule; the confirmation and the event routes have none. (3) Cost of doing nothing:
/// three copies of the parse, and a completion Action, W5 call and refusal that could name different periods.</para>
/// </remarks>
internal static class RenewalTaskMember
{
    private const string Prefix = "period:";

    /// <summary>The <c>LIKE</c> pattern that covers every member key of every period (a query's filter; the exact reading is this class's).</summary>
    internal const string AnyPeriodPattern = Prefix + "%";

    /// <summary>
    /// The period of a due or grace member key, or null for any other key. Exact: digits only, no sign, space or leading zero, period 1 or later,
    /// so one period has one spelling.
    /// </summary>
    internal static int? DueOrGracePeriodOf(string? memberKey) => Read(memberKey) is { Part: "due" or "grace" } key ? key.Period : null;

    /// <summary>The period of any of a period's Tasks (instruction, due, grace), or null for any other key, read as exactly as <see cref="DueOrGracePeriodOf"/>.</summary>
    internal static int? TaskPeriodOf(string? memberKey) => Read(memberKey) is { Part: "instruction" or "due" or "grace" } key ? key.Period : null;

    /// <summary>
    /// Task 405n (slice 2b): the period of a Task's member key, whatever part of the period it names (<c>period:{n}</c> alone included), or null for a key of
    /// another shape. For a caller that is stricter with a renewal period's Task and so must not miss one.
    /// </summary>
    internal static int? AnyPeriodOf(string? memberKey) => Read(memberKey)?.Period;

    /// <summary>The period of the RaiseRenewal intent's own member key, <c>period:{n}</c> (its claim row), or null for any other key, a Task's included.</summary>
    internal static int? ClaimPeriodOf(string? memberKey) => Read(memberKey) is { Part: null } key ? key.Period : null;

    /// <summary>
    /// Task 405n: the renewal period <paramref name="intent"/> is a part of, or null for any other intent: the period a RaiseRenewal intent raises, or the
    /// period of a Task of it (instruction, due, grace, or the do-not-pay record).
    /// </summary>
    internal static int? PeriodOf(PlanIntent intent) => intent switch
    {
        RaiseRenewalIntent raise => raise.PeriodNumber,
        CreateTaskIntent { EventKind: PlanEventKind.Task } task => GuardedTaskPeriodOf(task.MemberKey),
        _ => null,
    };

    /// <summary>
    /// Task 405n (slice 2g): the period of a Task the executor looks up before it creates one (<c>RenewalPeriodTaskGuard.FindAsync</c>), from its member key, or
    /// null for a key it does not ask about: a period's instruction, due and grace Task and its do-not-pay record. The one place that names these members:
    /// <see cref="PeriodOf"/> asks it for the executor, and a recalculation asks it for the Tasks that need no claim-only row
    /// (<c>ChangeSetItem.IsGuardedPeriodTask</c>).
    /// </summary>
    internal static int? GuardedTaskPeriodOf(string? memberKey) =>
        TaskPeriodOf(memberKey) ?? (CycleMemberKeys.IsDoNotPayRecord(memberKey) ? Read(memberKey)?.Period : null);

    private static (int Period, string? Part)? Read(string? memberKey)
    {
        if (memberKey is null || !memberKey.StartsWith(Prefix, StringComparison.Ordinal))
            return null;
        var slash = memberKey.IndexOf('/', StringComparison.Ordinal);
        var digits = slash < 0 ? memberKey[Prefix.Length..] : memberKey[Prefix.Length..slash];
        return digits.Length > 0 && digits[0] != '0' && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var period)
            ? (period, slash < 0 ? null : memberKey[(slash + 1)..])
            : null;
    }

    /// <summary>Whether <paramref name="row"/> (read with <see cref="StampColumns"/>) carries the engine's stamps and a due or grace member key.</summary>
    internal static bool IsDueOrGraceTask(Entity row) =>
        EngineEventColumns.IsEngineStamped(row) && DueOrGracePeriodOf(row.GetAttributeValue<string>(EngineEventColumns.MemberKey)) is not null;

    /// <summary>The columns <see cref="IsDueOrGraceTask"/> reads.</summary>
    internal static readonly string[] StampColumns = [EngineEventColumns.Source, .. EngineEventColumns.RequiredStamps, EngineEventColumns.MemberKey];
}
