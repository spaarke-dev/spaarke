using System.Globalization;
using System.Text.RegularExpressions;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// The pass key of a check pass (spaarke-rules-engine-r1 task 405o): <c>rnwchk{planner}:p{period}:{fingerprint}:{attempt}</c>, an evaluation of one Action for ONE
/// renewal period, made for one fingerprint by one planner. 47 or 48 characters; a pass key holds 48. Pure.
/// </summary>
/// <remarks>
/// <para>One value has one text: what <see cref="TryParse"/> reads, <see cref="ToString"/> writes again letter for letter. Every other text that starts with
/// <see cref="Prefix"/> is no pass key at all.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the evaluate job takes any other pass key and reads nothing from it; from one of this form it reads what the pass is for. (2) Extension: a payload field
/// beside the key would not be in the run id, so two passes could share a run. (3) Cost of doing nothing: a completed run ignores a repeat, so a period that was
/// refused could not be asked for again.</para>
/// </remarks>
internal sealed partial record RenewalCheckPassKey
{
    /// <summary>What a pass key of the renewal check starts with. No other caller may use it.</summary>
    internal const string Prefix = "rnwchk";

    /// <summary>The highest attempt number: it has one digit.</summary>
    internal const int MaxAttempt = 9;

    private const int MaxPlanner = 99;
    private const int MaxPeriod = 999;

    private RenewalCheckPassKey(int planner, int period, string fingerprint, int attempt) =>
        (Planner, Period, Fingerprint, Attempt) = (planner, period, fingerprint, attempt);

    /// <summary>The number of the planner the fingerprint was made with.</summary>
    internal int Planner { get; }

    /// <summary>The period, by its first term.</summary>
    internal int Period { get; }

    /// <summary>The fingerprint of the right's facts for the period's slot.</summary>
    internal string Fingerprint { get; }

    /// <summary>The attempt, 1 to <see cref="MaxAttempt"/>.</summary>
    internal int Attempt { get; }

    /// <summary>The key of these values; null when they cannot be written as one (a period over 999, a tenth attempt), and then there is no check pass for them.</summary>
    internal static RenewalCheckPassKey? Of(int planner, int period, string fingerprint, int attempt)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        return planner is >= 1 and <= MaxPlanner && period is >= 1 and <= MaxPeriod && attempt is >= 1 and <= MaxAttempt && FingerprintPattern().IsMatch(fingerprint)
            ? new RenewalCheckPassKey(planner, period, fingerprint, attempt)
            : null;
    }

    /// <summary>Whether <paramref name="passKey"/> belongs to the renewal check, readable or not (ordinal).</summary>
    internal static bool IsClaimedBy(string? passKey) => passKey?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    /// <summary>The key <paramref name="passKey"/> is; null for every other text.</summary>
    internal static RenewalCheckPassKey? TryParse(string? passKey) =>
        passKey is not null && KeyPattern().Match(passKey) is { Success: true } match
            ? Of(Number(match, 1), Number(match, 2), match.Groups[3].Value, Number(match, 4))
            : null;

    /// <summary>The start of the keys of every attempt with these inputs, without the attempt; null when they cannot be written as a key.</summary>
    internal static string? InputsOf(int planner, int period, string fingerprint) => Of(planner, period, fingerprint, 1)?.ToString()[..^2];

    /// <summary>The pass key.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Prefix}{Planner}:p{Period:D3}:{Fingerprint}:{Attempt}");

    private static int Number(Match match, int group) => int.Parse(match.Groups[group].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture);

    // \z, not $: $ also matches before a line feed at the end.
    [GeneratedRegex(@"\A" + Prefix + @"([1-9][0-9]?):p([0-9]{3}):([0-9a-f]{32}):([1-9])\z", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();

    [GeneratedRegex(@"\A[0-9a-f]{32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex FingerprintPattern();
}
