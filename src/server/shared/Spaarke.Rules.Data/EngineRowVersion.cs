using System.Globalization;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Data;

/// <summary>Which version of a rule created an engine row, told from the row's intent key (spaarke-rules-engine-r1 task 413a-4). Asked of values that were read; it reads nothing and
/// says nothing about whether the row can be trusted.</summary>
/// <remarks>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <c>EngineTaskRow</c> of the BFF, which asks this rule of a verified row. Extension: the rule was that
/// class's own and moved here unchanged (task 414c), because the preview job may not reference the BFF. Cost of doing nothing: the job would need a second copy of it.</para>
/// </remarks>
internal static class EngineRowVersion
{
    /// <summary>The highest stamped rule version <see cref="CreatingVersionOf"/> walks back from (a bound on the per-row hashing, never reached by real content).</summary>
    internal const int MaxRuleVersion = 1000;

    /// <summary>
    /// The version, from <paramref name="version"/> down to 1, whose intent id of (<paramref name="actionId"/>, <paramref name="ruleKey"/>, <paramref name="kind"/>,
    /// <paramref name="memberKey"/>) is <paramref name="intentKey"/>; null for any blank value, a version outside 1 to <see cref="MaxRuleVersion"/>, a value the id cannot be
    /// computed from, or no match. An empty Action id is NOT refused here.
    /// </summary>
    internal static int? CreatingVersionOf(
        string? intentKey, Guid actionId, string? ruleKey, int version, string? memberKey, IntentKind kind)
    {
        if (string.IsNullOrWhiteSpace(intentKey) || string.IsNullOrWhiteSpace(ruleKey) || string.IsNullOrWhiteSpace(memberKey)
            || version < 1 || version > MaxRuleVersion)
        {
            return null;
        }

        try
        {
            var action = actionId.ToString("D", CultureInfo.InvariantCulture);
            for (var v = version; v >= 1; v--)
            {
                if (string.Equals(intentKey,
                        IntentId.Compute(action, ruleKey, v, kind, memberKey), StringComparison.Ordinal))
                {
                    return v;
                }
            }

            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
