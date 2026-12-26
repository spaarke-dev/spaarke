using System.Text.RegularExpressions;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Execution.Core;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

/// <summary>
/// spaarke-rules-engine-r1 task 405d: how a person may close a notice of one kind (<see cref="RightNoticeKind"/>). An outcome outside
/// <paramref name="Allowed"/> is refused with the kind's own code and fixed text, and nothing is written. No outcome allowed: a person never closes it here.
/// </summary>
internal sealed record RightNoticeCloseRule(IReadOnlySet<ContentCompletionOutcome> Allowed, string RefusalCode, string RefusalText);

/// <summary>
/// Task 405d: one kind of notice on a right. Everything a person reads is fixed here, so no name, reference or reason can reach a Task of the kind.
/// </summary>
/// <param name="RuleKey">The engine's own rule key of the kind: <see cref="RightNoticeKinds.RuleKeyPrefix"/> and capital letters, digits, dots or hyphens.</param>
/// <param name="Kind">The kind's part of the member key (<c>notice:{kind}:{subject}</c>).</param>
/// <param name="Name">The Task's name.</param>
/// <param name="Description">The Task's description.</param>
/// <param name="Close">How a person may close it.</param>
internal sealed record RightNoticeKind(string RuleKey, string Kind, string Name, string Description, RightNoticeCloseRule Close);

/// <summary>
/// Task 405d: THE closed list of notice kinds, by their exact engine rule keys. The close route, the engine's own end and <see cref="RightNotice"/> act on a
/// kind of this list and on nothing else. A kind that has been declared is never removed: its Tasks stay in the docket.
/// </summary>
/// <remarks>
/// <para><b>Two questions.</b> <see cref="KindOf"/> asks whether a verified row is a notice of a listed kind, for a path that ACTS on it.
/// <see cref="IsNotice(VerifiedEngineRow)"/> and <see cref="IsNoticeMember"/> ask only whether the row has a notice's shape, for a path that must leave it
/// alone or refuse it: those do not depend on the list.</para>
/// <para><b>No release has these keys.</b> A rule key of a release has no dot and a member key of a release has no colon but a renewal period's
/// <c>period:</c> (<c>CatalogReader</c>, <c>CycleMemberKeys</c>), so a notice is never read as a rule's Task.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the release's rules and <see cref="RenewalTaskMember"/>. (2) Extension: a notice
/// comes from code, so no release can hold its close rule. (3) Cost of doing nothing: the close route cannot know how a notice is closed.</para>
/// </remarks>
internal sealed partial class RightNoticeKinds
{
    /// <summary>Every notice's rule key starts with this.</summary>
    internal const string RuleKeyPrefix = "SYS.NOTICE.";

    /// <summary>Every notice's member key starts with this.</summary>
    internal const string MemberPrefix = "notice:";

    /// <summary>The catalog Task type of every notice (<c>content/docketing/catalog/GENERIC.json</c>, label "Notice on a right").</summary>
    internal const string TypeCode = "SYS.RIGHT_NOTICE";

    private const int KindMaxLength = 40;

    private readonly Dictionary<string, RightNoticeKind> _byRuleKey;

    /// <summary>A list of <paramref name="kinds"/>. Throws for a kind that is not whole, or a rule key or kind that is there twice.</summary>
    internal RightNoticeKinds(params RightNoticeKind[] kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        foreach (var kind in kinds)
        {
            if (Problem(kind) is { } problem)
                throw new ArgumentException($"The notice kind {kind?.RuleKey} is not whole: {problem}.", nameof(kinds));
        }

        if (kinds.Select(k => k.Kind).Distinct(StringComparer.Ordinal).Count() != kinds.Length)
            throw new ArgumentException("A notice kind is listed twice.", nameof(kinds));
        _byRuleKey = kinds.ToDictionary(k => k.RuleKey, StringComparer.Ordinal);
    }

    /// <summary>
    /// The kinds production has. None yet: each comes with the slice that makes its Tasks (ArchTest <c>RightNoticeGuardTests</c> pins the list).
    /// </summary>
    internal static RightNoticeKinds Declared { get; } = new();

    /// <summary>Whether the list holds no kind.</summary>
    internal bool IsEmpty => _byRuleKey.Count == 0;

    /// <summary>The rule keys of the list.</summary>
    internal IReadOnlyCollection<string> RuleKeys => _byRuleKey.Keys;

    /// <summary>Whether <paramref name="kind"/> is this list's own.</summary>
    internal bool Contains(RightNoticeKind kind) => kind is not null && _byRuleKey.TryGetValue(kind.RuleKey, out var own) && own == kind;

    /// <summary>
    /// The kind of <paramref name="row"/>, or null when it is no notice of this list. All of it must agree: the exact rule key, the Task type, the member key
    /// of that kind, and no block.
    /// </summary>
    internal RightNoticeKind? KindOf(VerifiedEngineRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return IsNotice(row) && row.BlockId is null && _byRuleKey.TryGetValue(row.RuleKey, out var kind)
               && row.MemberKey!.StartsWith($"{MemberPrefix}{kind.Kind}:", StringComparison.Ordinal)
            ? kind
            : null;
    }

    /// <summary>Whether <paramref name="row"/> is a notice of any kind, listed or not: its Task type and the shape of its member key.</summary>
    internal static bool IsNotice(VerifiedEngineRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return string.Equals(row.TypeCode, TypeCode, StringComparison.Ordinal) && IsNoticeMember(row.MemberKey);
    }

    /// <summary>Whether <paramref name="memberKey"/> is a notice's.</summary>
    internal static bool IsNoticeMember(string? memberKey) => memberKey?.StartsWith(MemberPrefix, StringComparison.Ordinal) == true;

    private static string? Problem(RightNoticeKind? kind) =>
        kind is null ? "there is none"
        : kind.RuleKey is null || kind.RuleKey.Length > EngineEventColumns.RuleKeyMaxLength || !RuleKeyForm().IsMatch(kind.RuleKey) ? "the rule key"
        : kind.Kind is null || kind.Kind.Length > KindMaxLength || !KindForm().IsMatch(kind.Kind) ? "the kind"
        : !IsText(kind.Name, CreateTaskHandler.NameMaxLength) ? "the name"
        : !IsText(kind.Description, PlanExecutor.DescriptionMaxLength) ? "the description"
        : kind.Close?.Allowed is null || string.IsNullOrWhiteSpace(kind.Close.RefusalCode) || !IsText(kind.Close.RefusalText, PlanExecutor.DescriptionMaxLength) ? "the close rule"
        : null;

    /// <summary>A text a person reads: there, short enough, and never calling a passed date missed.</summary>
    private static bool IsText(string? text, int max) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= max && !text.Contains("missed", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\ASYS\.NOTICE\.[A-Z][A-Z0-9]*([.-][A-Z0-9]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex RuleKeyForm();

    [GeneratedRegex(@"\A[a-z][a-z0-9]*(-[a-z0-9]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex KindForm();
}
