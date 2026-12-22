using System.Globalization;
using Microsoft.Xrm.Sdk;

namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 405b: which engine Task is a renewal period's due or grace Task, and for which period. The one reading of the member
/// keys <c>CycleScheduleEvaluator</c> plans, <c>period:{n}/due</c> and <c>period:{n}/grace</c>; <c>period:{n}/instruction</c> is not one (it asks
/// for a decision, never says a period was paid).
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

    /// <summary>
    /// The period of a due or grace member key, or null for any other key. Exact: digits only, no sign, space or leading zero, period 1 or later,
    /// so one period has one spelling.
    /// </summary>
    internal static int? DueOrGracePeriodOf(string? memberKey)
    {
        if (memberKey is null || !memberKey.StartsWith(Prefix, StringComparison.Ordinal))
            return null;
        var slash = memberKey.IndexOf('/', StringComparison.Ordinal);
        if (slash <= Prefix.Length || memberKey[(slash + 1)..] is not ("due" or "grace"))
            return null;
        var digits = memberKey[Prefix.Length..slash];
        return digits[0] != '0' && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var period) ? period : null;
    }

    /// <summary>Whether <paramref name="row"/> (read with <see cref="StampColumns"/>) carries the engine's stamps and a due or grace member key.</summary>
    internal static bool IsDueOrGraceTask(Entity row) =>
        EngineEventColumns.IsEngineStamped(row) && DueOrGracePeriodOf(row.GetAttributeValue<string>(EngineEventColumns.MemberKey)) is not null;

    /// <summary>The columns <see cref="IsDueOrGraceTask"/> reads.</summary>
    internal static readonly string[] StampColumns = [EngineEventColumns.Source, .. EngineEventColumns.RequiredStamps, EngineEventColumns.MemberKey];
}
