using System.Globalization;

namespace Spaarke.Rules.Evaluation.Cycles;

/// <summary>
/// The member keys of a renewal period's Tasks that code outside the planner must recognise (task 405c). One owner of the text: the
/// CycleSchedule evaluator writes the key, and the server recognises the stored row by it once its intent key binds it.
/// </summary>
public static class CycleMemberKeys
{
    /// <summary>The start of every period's member key: <c>period:{N}</c> (N = the period's first term).</summary>
    public const string PeriodPrefix = "period:";

    /// <summary>
    /// The suffix of a period's do-not-pay record Task: <c>period:{N}/do-not-pay</c>. Under the period's key like its other Tasks, so a period
    /// IP refuses takes it along (task 405a's cascade).
    /// </summary>
    public const string DoNotPaySuffix = "/do-not-pay";

    /// <summary>The first term of the period <paramref name="memberKey"/> is (<c>period:{N}</c>) or is a Task of (<c>period:{N}/...</c>); null when it is no period's.</summary>
    internal static int? PeriodOf(string memberKey)
    {
        if (!memberKey.StartsWith(PeriodPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var slash = memberKey.IndexOf('/');
        var number = memberKey.AsSpan(PeriodPrefix.Length, (slash < 0 ? memberKey.Length : slash) - PeriodPrefix.Length);
        return int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var term) ? term : null;
    }

    /// <summary>Whether <paramref name="memberKey"/> is exactly <c>period:{N}/do-not-pay</c>, N a whole number.</summary>
    public static bool IsDoNotPayRecord(string? memberKey) =>
        memberKey is not null
        && memberKey.StartsWith(PeriodPrefix, StringComparison.Ordinal)
        && memberKey.EndsWith(DoNotPaySuffix, StringComparison.Ordinal)
        && memberKey.Length > PeriodPrefix.Length + DoNotPaySuffix.Length
        && int.TryParse(memberKey.AsSpan(PeriodPrefix.Length, memberKey.Length - PeriodPrefix.Length - DoNotPaySuffix.Length),
            NumberStyles.None, CultureInfo.InvariantCulture, out _);
}
