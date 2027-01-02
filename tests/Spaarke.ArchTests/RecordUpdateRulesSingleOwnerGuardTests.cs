using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarkeai-mcp-bff-api-r3 task 041 (spec FR-13b, ADR-002 "one server-side owner per invariant"): the rules of a caller's update
/// of an existing record live in ONE place, <c>Services/Records/RecordUpdateService.cs</c>. Its two callers — the Console chat's
/// update tool (<c>DataverseUpdateRecordHandler</c>) and the Copilot record tools (<c>Api/Mcp/LegalOperations/Records/**</c>,
/// tasks 042/043) — call the service and copy none of its checks, and the <c>record.changed</c> reason code (FR-12a, the 412 of a
/// versioned save) is spelled only by the service. The chat tool's unconditional write (<c>RecordUpdateConcurrency.ChatUnconditional</c>,
/// <c>If-Match: *</c>, a lost update on a concurrent edit) is chosen only by the chat tool: a Copilot caller uses
/// <c>CopilotVersioned</c> (fix round 1, F2).
/// </summary>
/// <remarks>
/// <para><b>Signal.</b> A source scan of code text (line comments stripped) of the caller files for the update rules' entry points:
/// <c>RecordTableRules.RefuseFixedAfterCreateColumns</c> / <c>RefuseWriterOnlyTableUpdate</c> / <c>RefuseWriterOnlyColumns</c> /
/// <c>DropSearchIndexFromUpdate</c>, <c>InvoiceFamilyLockedWrite.PatchAsCallerAsync</c>, <c>OwnedChildWrite.RefileAsync</c> /
/// <c>KeepPairInStepAsync</c>, <c>ProjectMatterFiling.FileAsync</c>, <c>InquiryTodoCloseRefusalAsync</c> and any
/// <c>.PatchAsync(</c>; and of all of <c>src/server/**</c> for the literal <c>"record.changed"</c> and (outside the service and the
/// chat handler) for <c>RecordUpdateConcurrency.ChatUnconditional</c>. Non-vacuity: the service
/// itself holds every token, and the chat handler names the service.</para>
/// <para><b>Limits.</b> A check re-implemented under another name (a hand-written column list instead of the
/// <c>RecordTableRules</c> call) is not seen; review owns that (code-review Step 6.6). Other files under <c>Services/Records/</c> are
/// not scanned: they are the project's other services (the field sets, the draft store), not callers of the update rules.</para>
/// <para><b>Maintenance.</b> A new caller of the update rules goes in <see cref="CallerPrefixes"/>. A rule the service gains goes in
/// <see cref="RuleToken"/> (the non-vacuity test then checks the service holds it). Moving the service file is a change to
/// <see cref="OwnerFile"/>. Enforced by: this guard (ArchTests in CI and the Stop hook).</para>
/// </remarks>
public class RecordUpdateRulesSingleOwnerGuardTests
{
    /// <summary>The one owner of the update rules.</summary>
    internal const string OwnerFile = "src/server/api/Sprk.Bff.Api/Services/Records/RecordUpdateService.cs";

    /// <summary>The callers that must delegate: a file path, or a folder prefix ending in '/'.</summary>
    internal static readonly string[] CallerPrefixes =
    [
        "src/server/api/Sprk.Bff.Api/Services/Ai/Handlers/DataverseUpdateRecordHandler.cs",
        "src/server/api/Sprk.Bff.Api/Api/Mcp/LegalOperations/Records/",
    ];

    /// <summary>The update rules' entry points (one alternative each), as calls in code text.</summary>
    internal static readonly Regex RuleToken = new(
        @"\bRecordTableRules\s*\.\s*(?:RefuseFixedAfterCreateColumns|RefuseWriterOnlyTableUpdate|RefuseWriterOnlyColumns|RefuseMessageColumns|DropSearchIndexFromUpdate)\b"
        + @"|\bInvoiceFamilyLockedWrite\s*\.\s*PatchAsCallerAsync\b"
        + @"|\bOwnedChildWrite\s*\.\s*(?:RefileAsync|KeepPairInStepAsync)\b"
        + @"|\bProjectMatterFiling\s*\.\s*FileAsync\b"
        + @"|\bInquiryTodoCloseRefusalAsync\b"
        + @"|\.\s*PatchAsync\s*\(",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>The only files that may name the chat tool's unconditional concurrency: the service (its definition) and the chat handler.</summary>
    internal static readonly string[] ChatUnconditionalAllowed =
    [
        OwnerFile,
        "src/server/api/Sprk.Bff.Api/Services/Ai/Handlers/DataverseUpdateRecordHandler.cs",
    ];

    /// <summary>The unconditional concurrency choice, as code text (a Copilot caller must pick <c>CopilotVersioned</c>).</summary>
    internal static readonly Regex ChatUnconditionalToken = new(
        @"\bRecordUpdateConcurrency\s*\.\s*ChatUnconditional\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>The unconditional-concurrency choices in <paramref name="source"/>'s code (line comments stripped), in order.</summary>
    internal static IReadOnlyList<string> ChatUnconditionalUses(string source) =>
        ChatUnconditionalToken.Matches(SourceScan.CodeText(source.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n')))
            .Select(m => Regex.Replace(m.Value, @"\s+", string.Empty)).ToList();

    private static readonly Regex RecordChangedLiteral = new(@"""record\.changed""", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>The rule tokens in <paramref name="source"/>'s code (line comments stripped), in order.</summary>
    internal static IReadOnlyList<string> RuleTokens(string source) =>
        RuleToken.Matches(SourceScan.CodeText(source.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n')))
            .Select(m => Regex.Replace(m.Value, @"\s+", string.Empty)).ToList();

    private static bool IsCaller(string relative) =>
        CallerPrefixes.Any(p => p.EndsWith('/') ? relative.StartsWith(p, StringComparison.Ordinal) : relative == p);

    [Fact(DisplayName = "FR-13b: the update tools call RecordUpdateService and copy none of its rules or its PATCH")]
    public void TheUpdateCallers_HoldNoUpdateRuleOrPatchOfTheirOwn()
    {
        var problems = new List<string>();
        foreach (var file in SourceScan.ServerSourceFiles())
        {
            var relative = SourceScan.Relative(file).Replace('\\', '/');
            if (!IsCaller(relative))
                continue;

            foreach (var token in RuleTokens(SourceScan.ReadText(file)).Distinct(StringComparer.Ordinal))
                problems.Add($"{relative}: {token} — an update rule or PATCH outside {OwnerFile}; call RecordUpdateService instead");
        }

        Assert.True(problems.Count == 0,
            "The rules of a caller's update have one owner, RecordUpdateService (spec FR-13b, ADR-002):\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "FR-12/13: only the chat tool picks the unconditional (If-Match: *) concurrency")]
    public void OnlyTheChatTool_PicksTheUnconditionalConcurrency()
    {
        var problems = new List<string>();
        foreach (var file in SourceScan.ServerSourceFiles())
        {
            var relative = SourceScan.Relative(file).Replace('\\', '/');
            if (ChatUnconditionalAllowed.Contains(relative, StringComparer.Ordinal))
                continue;

            foreach (var use in ChatUnconditionalUses(SourceScan.ReadText(file)).Distinct(StringComparer.Ordinal))
                problems.Add($"{relative}: {use} — only the chat tool writes unconditionally; a Copilot caller uses RecordUpdateConcurrency.CopilotVersioned(version)");
        }

        Assert.True(problems.Count == 0,
            "A Copilot update is never silently unconditional (spec FR-12/FR-13):\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "FR-12a/13c: only RecordUpdateService spells the record.changed reason code")]
    public void OnlyTheOwner_SpellsRecordChanged()
    {
        var spellers = SourceScan.ServerSourceFiles()
            .Select(f => SourceScan.Relative(f).Replace('\\', '/'))
            .Where(r => RecordChangedLiteral.IsMatch(SourceScan.CodeText(SourceScan.ReadLines(Path.Combine(SourceScan.RepoRoot, r)))))
            .ToList();

        Assert.True(spellers.SequenceEqual([OwnerFile]),
            $"\"record.changed\" must be spelled only in {OwnerFile} (use RecordUpdateService.RecordChangedReasonCode). Found in: "
            + string.Join(", ", spellers));
    }

    [Fact(DisplayName = "FR-13b guard non-vacuity: the owner holds every rule token and the chat tool names the owner")]
    public void NonVacuity_TheOwnerHoldsTheRules_AndTheChatToolDelegates()
    {
        var owner = SourceScan.CodeText(SourceScan.ReadLines(Path.Combine(SourceScan.RepoRoot, OwnerFile)));
        var tokens = RuleTokens(owner);
        foreach (var expected in new[]
                 {
                     "RecordTableRules.RefuseFixedAfterCreateColumns", "RecordTableRules.RefuseWriterOnlyTableUpdate",
                     "RecordTableRules.RefuseWriterOnlyColumns", "RecordTableRules.RefuseMessageColumns", "RecordTableRules.DropSearchIndexFromUpdate",
                     "InvoiceFamilyLockedWrite.PatchAsCallerAsync", "OwnedChildWrite.RefileAsync", "OwnedChildWrite.KeepPairInStepAsync",
                     "ProjectMatterFiling.FileAsync", "InquiryTodoCloseRefusalAsync", ".PatchAsync(",
                 })
        {
            Assert.Contains(expected, tokens);
        }

        var handler = SourceScan.ReadText(Path.Combine(SourceScan.RepoRoot, CallerPrefixes[0]));
        Assert.Contains("_updates.ApplyAsync(", handler, StringComparison.Ordinal);
        Assert.Contains("RecordUpdateService.CheckColumns(", handler, StringComparison.Ordinal);
        Assert.Contains("RecordUpdateConcurrency.ChatUnconditional", handler, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FR-13b guard control (must fire): a copied rule or PATCH in a caller is found")]
    public void Control_ACopiedRuleOrPatch_IsFound()
    {
        Assert.Equal(["RecordTableRules.RefuseWriterOnlyColumns"],
            RuleTokens("if (RecordTableRules.RefuseWriterOnlyColumns(t, cols) is { } r) return r;"));
        Assert.Equal([".PatchAsync("], RuleTokens("var r = await _user\n    .PatchAsync($\"{set}({id:D})\", body, version, ct);"));
        Assert.Equal(["OwnedChildWrite.RefileAsync"], RuleTokens("await OwnedChildWrite . RefileAsync(user, ownership, t, id);"));
        Assert.Matches(RecordChangedLiteral, "return McpToolResults.Error(\"record.changed\");");
        Assert.Equal(["RecordUpdateConcurrency.ChatUnconditional"],
            ChatUnconditionalUses("var outcome = await _updates.ApplyAsync(request, RecordUpdateConcurrency . ChatUnconditional, ct);"));
    }

    [Fact(DisplayName = "FR-13b guard control (must not fire): a delegation, a comment or another member is not a rule")]
    public void Control_ADelegationOrComment_IsNotFound()
    {
        Assert.Empty(RuleTokens("var outcome = await _updates.ApplyAsync(request, RecordUpdateConcurrency.CopilotVersioned(v), ct);"));
        Assert.Empty(RuleTokens("var refusal = RecordUpdateService.CheckColumns(table, item);"));
        Assert.Empty(RuleTokens("// RecordTableRules.RefuseWriterOnlyColumns(t, cols) and _user.PatchAsync(path, body, ct)"));
        Assert.Empty(RuleTokens("var set = RecordTableRules.Find(table); await svc.PatchAsyncWrapper(x);"));
        Assert.DoesNotMatch(RecordChangedLiteral, "return Error(RecordUpdateService.RecordChangedReasonCode);");
        Assert.Empty(ChatUnconditionalUses("await _updates.ApplyAsync(request, RecordUpdateConcurrency.CopilotVersioned(v), ct);"));
        Assert.Empty(ChatUnconditionalUses("// RecordUpdateConcurrency.ChatUnconditional is the chat tool's"));
    }
}
