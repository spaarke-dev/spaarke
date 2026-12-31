using System.Globalization;

namespace Spaarke.Rules.Evaluation.Cycles;

/// <summary>A renewal period's member key, read (<see cref="CycleMemberKeys.Read"/>).</summary>
/// <param name="Period">The period's first term.</param>
/// <param name="Mark">The mark of a period that was planned after a closing of its right; null for a period without one.</param>
/// <param name="Part">What follows the first slash (<c>due</c>); null for the period's own key.</param>
public readonly record struct CycleMemberKey(int Period, string? Mark, string? Part);

/// <summary>
/// The member keys of a renewal period and its Tasks (task 405c; task 405ah, D1 and D2): <c>period:{N}</c>, and <c>period:{N}~{mark}</c> for a period that was planned
/// after a closing of its right, each with the same parts behind it (<c>/due</c>). The one place that writes the text and the one that reads it: the CycleSchedule
/// evaluator writes the key, and the server recognises the stored row by it once its intent key binds it.
/// </summary>
/// <remarks>
/// <para><b>Without a mark</b> the key is the one that rows were always stored under, to the letter (tests <c>StoredKeyExamplesTests</c>).</para>
/// <para><b>A mark that is not one</b> (not 32 lower-case hexadecimal digits) makes the whole key unreadable. It is never read as a key without a mark, because that is
/// another period's Task.</para>
/// <para>Enforced by: ArchTest <c>PeriodKeyLiteralGuardTests</c> (the text of the prefix stands here alone).</para>
/// </remarks>
public static class CycleMemberKeys
{
    /// <summary>The start of every period's member key, with a mark or without: <c>period:{N}</c> (N = the period's first term).</summary>
    public const string PeriodPrefix = "period:";

    /// <summary>What stands between the period and its mark.</summary>
    public const char MarkSeparator = '~';

    /// <summary>The number of characters of a mark: the id of the closing, 32 hexadecimal digits.</summary>
    public const int MarkLength = 32;

    /// <summary>The part of a period's instruction Task.</summary>
    public const string InstructionPart = "instruction";

    /// <summary>The part of a period's due Task.</summary>
    public const string DuePart = "due";

    /// <summary>The part of a period's grace Task.</summary>
    public const string GracePart = "grace";

    /// <summary>
    /// The part of a period's do-not-pay record Task: <c>period:{N}/do-not-pay</c>. Under the period's key like its other Tasks, so a period
    /// IP refuses takes it along (task 405a's cascade).
    /// </summary>
    public const string DoNotPayPart = "do-not-pay";

    /// <summary>The member key of the period <paramref name="period"/>, or of its Task <paramref name="part"/>.</summary>
    /// <param name="period">The period's first term.</param>
    /// <param name="part">The Task's part; null for the period's own key.</param>
    /// <param name="mark">The mark; null for none. One that is not a mark is refused.</param>
    public static string Of(int period, string? part = null, string? mark = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(period);
        if (mark is not null && !IsMark(mark))
        {
            throw new ArgumentException("A mark is 32 lower-case hexadecimal digits.", nameof(mark));
        }

        return PeriodPrefix + period.ToString(CultureInfo.InvariantCulture)
            + (mark is null ? null : MarkSeparator + mark)
            + (part is null ? null : "/" + part);
    }

    /// <summary>
    /// Whether <paramref name="memberKey"/> is written as a period's key, also one that <see cref="Read"/> cannot read: for a caller that must never take a renewal
    /// period's Task for another Task.
    /// </summary>
    public static bool IsOfPeriod(string? memberKey) => memberKey is not null && memberKey.StartsWith(PeriodPrefix, StringComparison.Ordinal);

    /// <summary>
    /// The period, mark and part <paramref name="memberKey"/> names; null when it is no period's key, or has a mark that is not one. A marked key has one spelling, so its
    /// period has no leading zero.
    /// </summary>
    public static CycleMemberKey? Read(string? memberKey)
    {
        if (memberKey is null || !IsOfPeriod(memberKey))
        {
            return null;
        }

        var slash = memberKey.IndexOf('/', StringComparison.Ordinal);
        var head = slash < 0 ? memberKey[PeriodPrefix.Length..] : memberKey[PeriodPrefix.Length..slash];
        var part = slash < 0 ? null : memberKey[(slash + 1)..];
        string? mark = null;
        if (head.IndexOf(MarkSeparator, StringComparison.Ordinal) is >= 0 and var at)
        {
            mark = head[(at + 1)..];
            head = head[..at];
            if (!IsMark(mark) || (head.Length > 1 && head[0] == '0'))
            {
                return null;
            }
        }

        return int.TryParse(head, NumberStyles.None, CultureInfo.InvariantCulture, out var period) ? new CycleMemberKey(period, mark, part) : null;
    }

    /// <summary>Whether <paramref name="mark"/> is one: 32 lower-case hexadecimal digits.</summary>
    public static bool IsMark(string? mark) => mark is { Length: MarkLength } && mark.All(char.IsAsciiHexDigitLower);

    /// <summary>The first term of the period <paramref name="memberKey"/> is, or is a Task of; null when it is no period's.</summary>
    internal static int? PeriodOf(string memberKey) => Read(memberKey)?.Period;

    /// <summary>Whether <paramref name="memberKey"/> is exactly the do-not-pay record of a period.</summary>
    public static bool IsDoNotPayRecord(string? memberKey) => Read(memberKey) is { Part: DoNotPayPart };
}
